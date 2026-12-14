using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using PiAi;
using PiAi.Streaming;
using PiAi.Types;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Llm.PiAi
{
    /// <summary>
    /// PiAiCs 引擎的 IChatClient 适配器（PiAiCs 集成阶段 B3）。
    ///
    /// 行为对齐老客户端（AgentLoop 无感知切换）：
    ///   - 流式：文本/思考增量即时下发；工具调用在 ToolCallEnd 时整块投递
    ///     （老 OpenAiCompatibleChatClient 同样在流末投递 tool_calls）；
    ///     Done 收尾一条 FinishReason + UsageContent。
    ///   - 错误（PiAiCs 集成说明 B4）：ErrorEvent(StopReason=Error) 抛 PiException
    ///     （ErrorMessage 已含 HTTP 状态+响应体，展示层无需再拼）；Aborted 抛
    ///     OperationCanceledException（调用方取消）。
    ///   - 重试：PiAiCs 的 HTTP 级重试（MaxRetries=6）+ AgentLoop 现有循环兜底。
    ///     老客户端的 StreamRobustness 看门狗不接入（B5）。
    /// </summary>
    public class PiAiChatClient : MEAI.IChatClient
    {
        private readonly ModelConfig _config;

        // ── ServicePoint 连接治理（生产事故 2026-09-11 实锤）──
        // 症状：同一 Excel 进程内小请求成功、间隔数分钟后的会话请求 HttpRequestException
        // 「发送请求时出错」（PiHttp 转输类 PiHttpException，HTTP 级重试用尽）。
        // 根因：PiAiCs 的共享 HttpClient（net472 下 HttpClientHandler 走 HttpWebRequest/
        // ServicePoint 连接池）复用了被网关掐掉的 keep-alive 空闲连接——智谱 CDN 的
        // keep-alive 时长短于 ServicePoint 默认空闲回收（100s），死连接滞留池中。
        // 治理：按 host 设 ConnectionLeaseTimeout=60s——连接最长存活 1 分钟后被轮换，
        // 空闲复用窗口小于网关 keep-alive 时长，从源头杜绝死连接复用。活跃连接
        // （正在流式读 SSE）到期标记、请求结束后才关闭，不受中途掐断影响。
        private static readonly HashSet<string> LeasedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly object LeaseLock = new object();

        static PiAiChatClient()
        {
            // 兜底：缩短全局空闲连接回收（默认 100s → 60s），与租约一致。
            try { ServicePointManager.MaxServicePointIdleTime = 60_000; } catch { }
            ForceTls12();
        }

        /// <summary>
        /// 强制进程级 TLS1.2 可用（合并式 |=，不动别人）。
        /// 生产实锤（2026-09-11 14:23 起）：Excel 进程内 SecurityProtocol 被第三方加载项
        /// 改得不含 Tls12 → bigmodel 强制 TLS1.2 握手失败 → HttpRequestException「发送请求
        /// 时出错」，python/独立 .NET 进程同机同时刻均正常。老客户端（OpenAiClient 等）
        /// 每次请求前都显式设回 Tls12 所以不受影响——Pi 路径此前缺同款保险。
        /// 在静态构造 + 每次请求前各设一遍，防运行中被再次破坏。
        /// </summary>
        private static void ForceTls12()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        }

        private static void TuneServicePoint(string baseUrl)
        {
            ForceTls12();
            try
            {
                if (string.IsNullOrEmpty(baseUrl)) return;
                var uri = new Uri(baseUrl);
                lock (LeaseLock)
                {
                    if (!LeasedHosts.Add(uri.Host)) return;
                    var sp = ServicePointManager.FindServicePoint(uri);
                    sp.ConnectionLeaseTimeout = 60_000;
                }
            }
            catch { /* 非法 URI/宿主受限等：连接治理是尽力而为 */ }
        }

        /// <summary>测试注入缝（PiAiCs 的 295 个测试即用 PiStreamOptions.Fetch 回放 SSE）。
        /// 设置后本客户端发出的所有请求经此委托发送，不触网。internal：仅测试可见。</summary>
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? FetchOverride { get; set; }

        public PiAiChatClient(ModelConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            TuneServicePoint(_config.BaseUrl);
        }

        /// <summary>
        /// 非流式请求。WinAgent 目前不直接用（AgentLoop 始终流式），聚合流式实现，
        /// 错误路径与流式一致（CompleteAsync 对流错误是静默返回 error message，不符合老客户端抛异常语义）。
        /// </summary>
        public async Task<MEAI.ChatResponse> GetResponseAsync(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions? chatOptions = null,
            CancellationToken cancellationToken = default)
        {
            var updates = new List<MEAI.ChatResponseUpdate>();
            await foreach (var update in GetStreamingResponseAsync(messages, chatOptions, cancellationToken))
            {
                updates.Add(update);
            }
            return MEAI.ChatResponseExtensions.ToChatResponse(updates);
        }

        public async IAsyncEnumerable<MEAI.ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions? chatOptions = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            // 每次请求前强制 TLS1.2（进程级 SecurityProtocol 可能被同进程第三方加载项
            // 在运行中改掉，老客户端同款保险；合并式 |= 不覆盖别人的设置）
            ForceTls12();

            // Channel 桥接（与老 OpenAiCompatibleChatClient 同模式）：worker 在 ThreadPool
            // 跑事件循环 + 流中断重试，读侧纯 yield——C# 迭代器内不能 try/catch 包 yield，
            // 重试逻辑必须在 worker 里。
            var channel = System.Threading.Channels.Channel.CreateUnbounded<MEAI.ChatResponseUpdate>();
            var worker = Task.Run(async () =>
            {
                // 流中断重试（2026-09-13 15:31 生产实锤：「远程主机强迫关闭了一个现有的连接」
                // ——SSE 流读取中被网关 RST。PiAiCs 的 MaxRetries 只覆盖 HTTP 发送层，流中途
                // 断开直接以 ErrorEvent 终结不重试）。对齐老客户端 StreamRobustness 的语义：
                // 重试前发 retry 控制事件，AgentLoop 收到后清空本轮已投递的半截内容防重复。
                const int maxStreamRetries = 2;
                for (int attempt = 0; ; attempt++)
                {
                    bool delivered = false;
                    try
                    {
                        var model = PiAiModelFactory.Create(_config);
                        var context = PiAiMapper.ToPiContext(messages, PiAiMapper.ExtractTools(chatOptions));
                        var piOptions = PiAiMapper.ToSimpleOptions(chatOptions, _config, cancellationToken);
                        if (FetchOverride != null) piOptions.Fetch = FetchOverride;

                        var stream = PiModels.StreamSimple(model, context, piOptions);

                        await foreach (var evt in stream.WithCancellation(cancellationToken))
                        {
                            switch (evt)
                            {
                                case TextDeltaEvent t:
                                    if (!string.IsNullOrEmpty(t.Delta))
                                    {
                                        channel.Writer.TryWrite(new MEAI.ChatResponseUpdate
                                        {
                                            Role = MEAI.ChatRole.Assistant,
                                            Contents = { new MEAI.TextContent(t.Delta) },
                                        });
                                        delivered = true;
                                    }
                                    break;

                                case ThinkingDeltaEvent h:
                                    if (!string.IsNullOrEmpty(h.Delta))
                                    {
                                        channel.Writer.TryWrite(new MEAI.ChatResponseUpdate
                                        {
                                            Role = MEAI.ChatRole.Assistant,
                                            Contents = { new MEAI.TextReasoningContent(h.Delta) },
                                        });
                                        delivered = true;
                                    }
                                    break;

                                case ToolCallEndEvent c:
                                    channel.Writer.TryWrite(new MEAI.ChatResponseUpdate
                                    {
                                        Role = MEAI.ChatRole.Assistant,
                                        Contents = { BuildFunctionCall(c.ToolCall) },
                                    });
                                    delivered = true;
                                    break;

                                case DoneEvent done:
                                    var final = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                                    var finishReason = PiAiMapper.ToFinishReason(done.Reason);
                                    if (finishReason != null)
                                        final.FinishReason = new MEAI.ChatFinishReason(finishReason);
                                    var usage = PiAiMapper.ToUsageDetails(done.Message?.Usage, model.Api);
                                    if (usage != null)
                                        final.Contents.Add(new MEAI.UsageContent(usage));
                                    channel.Writer.TryWrite(final);
                                    channel.Writer.TryComplete();
                                    return;

                                case ErrorEvent err:
                                    throw MapError(err);
                            }
                        }

                        // 防御：流耗尽但未收到终态事件（协议实现不完整时的兜底）。
                        // Result 由首个终态事件或 End(result) 解决；异常原样传播。
                        var fallback = await stream.Result;
                        var tail = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                        var tailFinish = PiAiMapper.ToFinishReason(fallback.StopReason);
                        if (tailFinish != null)
                            tail.FinishReason = new MEAI.ChatFinishReason(tailFinish);
                        var tailUsage = PiAiMapper.ToUsageDetails(fallback.Usage, model.Api);
                        if (tailUsage != null)
                            tail.Contents.Add(new MEAI.UsageContent(tailUsage));
                        channel.Writer.TryWrite(tail);
                        channel.Writer.TryComplete();
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        channel.Writer.TryComplete();
                        return;
                    }
                    catch (Exception ex) when (attempt < maxStreamRetries && IsTransientStreamError(ex))
                    {
                        AppLogger.Warn(
                            $"[PiAi] stream interrupted (attempt {attempt + 1}/{maxStreamRetries + 1}), " +
                            $"{(delivered ? "round reset + " : "")}retrying: {ex.Message}");
                        if (delivered)
                        {
                            // AgentLoop 收到 retry 控制事件会清空本轮已聚合的 updates 与 UI 半截内容
                            channel.Writer.TryWrite(new MEAI.ChatResponseUpdate
                            {
                                AdditionalProperties = new MEAI.AdditionalPropertiesDictionary
                                {
                                    [MeaiMapper.ControlEventKey] = "retry",
                                },
                            });
                        }
                        await Task.Delay(400 * (attempt + 1)); // 轻退避，给掐线网关喘息
                    }
                    catch (Exception ex)
                    {
                        channel.Writer.TryComplete(ex);
                        return;
                    }
                }
            }, cancellationToken);

            // 读 channel，yield 给消费者（与老客户端完全一致的桥接方式）
            MEAI.ChatResponseUpdate item;
            while (await channel.Reader.WaitToReadAsync(cancellationToken))
            {
                while (channel.Reader.TryRead(out item))
                {
                    yield return item;
                }
            }

            // 等 worker 结束，传播异常
            try
            {
                await worker;
            }
            catch (OperationCanceledException) { /* 正常取消 */ }
            // 其他异常通过 channel completion 传播，这里不重复抛
        }

        /// <summary>ToolCallEndEvent → FunctionCallContent（2026-10-06 客户机 3 次整轮崩溃的纵深防御点）。
        /// 单条 tool call 的参数映射异常在此就地降级为哨兵参数调用（必走 Missing parameter →
        /// 模型重发自愈），绝不再外溢到 catch-all 的 TryComplete(ex) 杀死整轮流——崩溃轮的
        /// 已流式产出会整体丢失（现场 AweSun/导出两轮收尾总结两次被吞）。
        /// 空参数观测：Name 非空而参数为空，多为模型侧参数序列化缺失（现场 8 次全部自愈），
        /// Debug 留痕供"模型直发空参 vs 增量未达"的源头判定。</summary>
        private static MEAI.FunctionCallContent BuildFunctionCall(ToolCallBlock toolCall)
        {
            var name = toolCall.Name;
            IDictionary<string, object?> args;
            try
            {
                args = PiAiMapper.ToArgumentsDict(toolCall.Arguments);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
            {
                AppLogger.Warn($"[PiAi] tool call 参数映射降级为哨兵参数（{name}）: {ex.GetType().Name}: {ex.Message}");
                args = PiAiMapper.CreateSentinelArguments();
            }
            if (args.Count == 0 && !string.IsNullOrEmpty(name))
                AppLogger.Debug($"[PiAi] tool call 空参数: {name}（模型侧参数缺失或增量未达，预期模型重发）");
            return new MEAI.FunctionCallContent(toolCall.Id, name, args);
        }

        /// <summary>流中断类瞬态错误判定：传输层失败（无 HTTP 状态）一律可重试——
        /// SSE 读取中的 IOException 会被 PiAiCs 包装成 PiException（如「将内容复制到流时出错。」），
        /// 消息文案不可枚举，改按结构判定；带状态的（"429: ..." 形态文本 / PiHttpException.Status）
        /// 已由 PiAiCs HTTP 层的 MaxRetries=6 覆盖，不重复。</summary>
        private static bool IsTransientStreamError(Exception ex)
        {
            if (ex is PiHttpException phe) return phe.Status == null;
            if (ex is System.IO.IOException || ex is System.Net.Sockets.SocketException
                || ex is System.Net.WebException || ex is HttpRequestException)
                return true;
            if (ex is PiException pe)
            {
                var m = pe.Message;
                return !(m.Length > 3 && char.IsDigit(m[0]) && char.IsDigit(m[1])
                         && char.IsDigit(m[2]) && m[3] == ':');
            }
            return false;
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            if (serviceType == typeof(MEAI.ChatClientMetadata))
            {
                return new MEAI.ChatClientMetadata(
                    providerName: "pi",
                    providerUri: string.IsNullOrEmpty(_config.BaseUrl) ? null : new Uri(_config.BaseUrl),
                    defaultModelId: _config.ModelId);
            }
            return null;
        }

        public void Dispose()
        {
            // PiAiCs 用共享静态 HttpClient，客户端自身无状态，无需 Dispose。
        }

        /// <summary>错误语义对齐老客户端（B4）：Error → 异常（消息含 HTTP 状态+响应体）；Aborted → 取消。
        /// 失败时落进程级网络配置快照——ErrorEvent 不带 inner 链，快照是「第三方改配置」
        /// 类根因（如 SecurityProtocol 丢 Tls12）的现场证据。</summary>
        private static Exception MapError(ErrorEvent evt)
        {
            if (evt.Reason == StopReason.Aborted)
                return new OperationCanceledException(evt.Error?.ErrorMessage ?? "request aborted");

            try
            {
                AppLogger.Warn(
                    $"[PiAi] stream failed: SecurityProtocol={ServicePointManager.SecurityProtocol}, " +
                    $"leaseHosts={LeasedHosts.Count}, msg={evt.Error?.ErrorMessage}");
            }
            catch { }
            return new PiException(evt.Error?.ErrorMessage ?? "LLM stream error");
        }
    }
}

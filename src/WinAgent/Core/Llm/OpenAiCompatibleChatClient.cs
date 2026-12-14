using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Llm
{
    /// <summary>
    /// 把现有的同步回调式 OpenAiClient 包装为 IChatClient。
    ///
    /// 设计（审阅第 2.1 点）：
    ///   - 用 System.Threading.Channels 把同步回调转成 IAsyncEnumerable&lt;ChatResponseUpdate&gt;。
    ///   - worker Task.Run 在 ThreadPool 上跑同步 StreamCompletion（内部已有 commit 点重试）。
    ///   - 这是 sync-over-async：ThreadPool 线程阻塞等另一个 ThreadPool 线程。
    ///     现有 ExecuteToolAsync 已证明此模式在 STA+ThreadPool 架构下稳定可行。
    /// </summary>
    public class OpenAiCompatibleChatClient : MEAI.IChatClient
    {
        private readonly OpenAiClient _inner;
        private readonly ModelConfig _config;

        public OpenAiCompatibleChatClient(ModelConfig config) : this(config, null) { }

        /// <summary>带流健壮性设置（看门狗/双重试预算,断流治理批次 B）；null 取默认。</summary>
        public OpenAiCompatibleChatClient(ModelConfig config, StreamRobustnessSettings robustness)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _inner = new OpenAiClient(robustness);
        }

        /// <summary>
        /// 非流式请求。WinAgent 目前不直接用（AgentLoop 始终流式），简单委托给流式后聚合。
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

        /// <summary>
        /// 流式请求。用 Channel 桥接同步回调与 IAsyncEnumerable。
        /// </summary>
        public async IAsyncEnumerable<MEAI.ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions? chatOptions = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var channel = Channel.CreateUnbounded<MEAI.ChatResponseUpdate>();

            // 把 MEAI messages 转回 WinAgent 格式，再用现有 ProviderAdapter 构造请求
            var request = MeaiMapper.FromMeaiMessages(messages, _config);

            // 从 ChatOptions 还原 tools/temperature/thinking（AgentLoop 经 ToMeaiOptions 打包的字段）
            if (chatOptions != null)
                ApplyOptionsToRequest(request, chatOptions);

            // worker 在 ThreadPool 上跑同步 StreamCompletion
            var worker = Task.Run(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // StreamCompletion 的返回值含 tool_calls——它们不在流式回调里（流式只有 text/reasoning delta），
                    // 必须从返回值提取并写入 channel，否则 AgentLoop 收不到工具调用。
                    var response = _inner.StreamCompletion(request, _config, evt =>
                    {
                        if (MeaiMapper.TryMapEvent(evt, out var update))
                        {
                            channel.Writer.TryWrite(update);
                        }
                    }, cancellationToken, _config.EffortLevel);

                    // 流式结束后，把 tool_calls 作为额外的 ChatResponseUpdate 投递
                    if (response?.Choices != null && response.Choices.Count > 0)
                    {
                        var msg = response.Choices[0].Message;
                        if (msg?.ToolCalls != null && msg.ToolCalls.Count > 0)
                        {
                            AppLogger.Info($"[OpenAiCompat] Delivering {msg.ToolCalls.Count} tool_calls from response");
                            var toolUpdate = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                            foreach (var tc in msg.ToolCalls)
                            {
                                toolUpdate.Contents.Add(new MEAI.FunctionCallContent(
                                    tc.Id,
                                    tc.Function?.Name,
                                    MeaiMapper.ParseArgumentsToDict(tc.Function?.Arguments)));
                            }
                            channel.Writer.TryWrite(toolUpdate);
                        }
                    }

                    channel.Writer.TryComplete();
                }
                catch (OperationCanceledException)
                {
                    channel.Writer.TryComplete();
                }
                catch (Exception ex)
                {
                    channel.Writer.TryComplete(ex);
                }
            }, cancellationToken);

            // 读 channel，yield 给消费者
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

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            if (serviceType == typeof(MEAI.ChatClientMetadata))
            {
                return new MEAI.ChatClientMetadata(
                    providerName: "openai-compatible",
                    providerUri: new Uri(_config.BaseUrl),
                    defaultModelId: _config.ModelId);
            }
            return null;
        }

        public void Dispose()
        {
            // OpenAiClient 是无状态的（每次调用新建 state/parser），无需 Dispose
        }

        /// <summary>
        /// 从 MEAI ChatOptions 还原 tools/temperature/thinking/reasoning_effort 到 WinAgent ChatRequest。
        /// AgentLoop 用 ToMeaiOptions 把这些字段打包进 ChatOptions；OpenAiCompatibleChatClient
        /// 在交给 OpenAiClient 前需要还原回来（OpenAiClient 仍走旧的 ChatRequest 结构 + ProviderAdapter）。
        /// </summary>
        private void ApplyOptionsToRequest(ChatRequest request, MEAI.ChatOptions options)
        {
            // Temperature
            if (options.Temperature.HasValue)
                request.Temperature = options.Temperature.Value;

            // MaxTokens
            if (options.MaxOutputTokens.HasValue)
                request.MaxTokens = options.MaxOutputTokens.Value;

            // Tools：从 AdditionalProperties["winagent_tools"] 还原原始 ToolDefinition 列表
            // （MeaiMapper.ToMeaiOptions 把工具放进 AdditionalProperties 而非 ChatOptions.Tools，
            //  因为 WinAgent 工具是 schema-based，不是 MEAI 的可执行 AITool）
            var ap = options.AdditionalProperties;
            if (ap != null && ap.TryGetValue("winagent_tools", out var toolsObj) && toolsObj is List<ToolDefinition> tools)
            {
                request.Tools = tools;
            }

            // NOTE: thinking / reasoning_effort 不在此还原。
            // OpenAiClient.StreamCompletion → ProviderAdapter.PrepareRequest 会用 ReasoningResolver
            // 全权注入 thinking 字段 + DeepSeek reasoning_content 历史回填。这里还原反而会被 PrepareRequest 覆盖。
        }
    }
}

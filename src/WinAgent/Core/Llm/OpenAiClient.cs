using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;

namespace WinAgent.Core.Llm
{
    public class OpenAiClient
    {
        private readonly RetryPolicy _retryPolicy = new RetryPolicy();
        private readonly StreamRobustnessSettings _robustness;

        /// <summary>
        /// 无参构造取默认健壮性设置（90s 看门狗 / pre 6 / post 2），测试直 new 零改动。
        /// </summary>
        public OpenAiClient() : this(null) { }

        public OpenAiClient(StreamRobustnessSettings robustness)
        {
            _robustness = robustness ?? new StreamRobustnessSettings();
        }

        public delegate void StreamHandler(StreamEvent evt);
        public delegate void ErrorHandler(string error);

        /// <summary>
        /// Stream a chat completion. Calls onEvent for each text/tool/reasoning delta.
        /// Runs synchronously (call from background thread).
        /// </summary>
        public ChatResponse StreamCompletion(
            ChatRequest request,
            ModelConfig modelConfig,
            StreamHandler onEvent,
            CancellationToken ct,
            string effortLevel = null)
        {
            var prepared = ProviderAdapter.PrepareRequest(request, modelConfig, effortLevel);
            prepared.Stream = true;

            // retry 循环已下沉到 DoStreamRequest 内部（commit 点模式）。
            try
            {
                return DoStreamRequest(prepared, modelConfig, onEvent, ct);
            }
            catch (LlmException ex) when (IsThinkingParamRejected(ex, prepared))
            {
                // 端点拒收禁思考/力度参数（GLM-5.3 强制思考、GPT-5 不认 none、
                // 严格端点对未知字段 400）：剥掉全部思考相关参数原样重试一次，模型按默认思考行为执行。
                AppLogger.Warn($"Endpoint rejected thinking/effort params, retrying without them: {ex.Message}");
                prepared.Thinking = null;
                prepared.ReasoningEffort = null;
                prepared.EnableThinking = null;
                prepared.ChatTemplateKwargs = null;
                prepared.Reasoning = null;
                return DoStreamRequest(prepared, modelConfig, onEvent, ct);
            }
        }

        /// <summary>
        /// 判断 LlmException 是否为「端点拒收思考参数」的 400：
        /// 请求带了任一思考参数（thinking/reasoning_effort/enable_thinking/chat_template_kwargs/reasoning），
        /// 且错误消息同时含 HTTP 400 与参数名。
        /// </summary>
        private static bool IsThinkingParamRejected(LlmException ex, ChatRequest request)
        {
            if (request.Thinking == null && string.IsNullOrEmpty(request.ReasoningEffort)
                && request.EnableThinking == null && request.ChatTemplateKwargs == null
                && request.Reasoning == null) return false;
            var msg = ex.Message ?? "";
            if (!msg.Contains("HTTP 400")) return false;
            return msg.Contains("thinking", System.StringComparison.OrdinalIgnoreCase)
                || msg.Contains("reasoning", System.StringComparison.OrdinalIgnoreCase)
                || msg.Contains("chat_template_kwargs", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 执行一次完整的流式请求，内部管理 commit 点重试。
        ///
        /// commit 点语义（借鉴 LiveAgent streamRetry.ts）：
        ///   - 首个内容事件（text/reasoning/toolCall delta）到达前，所有 chunk 缓冲在 state 中不向下游透传。
        ///   - commit 前的失败（断流/HTTP 5xx/网络错误）：静默重试，用户零感知，不调 EmitRetry。
        ///   - commit 后的失败：不能静默重试（用户已看到内容），先 EmitRetry 通知 UI 清空再重试。
        ///
        /// 重试预算（断流治理批次 B）：分阶段双预算（RetryBudget）——commit 前失败扣 pre 桶
        /// （默认 6 次，静默零感知）；曾 commit 过（粘性）后扣 post 桶（默认 2 次，整请求重生成
        /// 代价高，快速暴露优于闷头烧完）。预算耗尽抛出原始异常给上层 onError。
        /// </summary>
        private ChatResponse DoStreamRequest(
            ChatRequest request,
            ModelConfig modelConfig,
            StreamHandler onEvent,
            CancellationToken ct)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(request, new System.Text.Json.JsonSerializerOptions
            {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
            });
            // 多模态（2026-10-05）：含图片的 user 消息把 "content" 从字符串改写为 OpenAI vision
            // 数组 [ {type:text}, {type:image_url, image_url:{url:"data:mime;base64,..."}} ]。
            // Images 是 [JsonIgnore] 的，上面的序列化不产出它——这里按 messages 下标对位注入。
            json = RewriteImageContent(json, request);

            var budget = new RetryBudget(_robustness.PreCommitMaxRetries, _robustness.PostCommitMaxRetries);

            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                if (attempt > 0)
                {
                    var backoff = _retryPolicy.GetBackoffMs(budget.TotalFailures);
                    AppLogger.Warn($"Retry #{budget.TotalFailures} ({budget.Phase}), waiting {backoff}ms");
                    // P2-6:用可取消等待替代 Thread.Sleep,取消请求时立即响应而非等满 backoff。
                    if (ct.WaitHandle.WaitOne(backoff))
                        throw new OperationCanceledException(ct);
                }

                // 每次 attempt 都新建 state 和 parser——杜绝上一次残留数据污染（Reset 会漏清）。
                var state = new StreamingState();
                var parser = new SseParser();

                try
                {
                    return DoSingleAttempt(json, request, modelConfig, state, parser, onEvent, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (LlmException) { throw; }   // HTTP 4xx 不可重试
                catch (Exception ex) when (ProviderAdapter.IsContextLimitError(ex.Message)) { throw; }
                catch (Exception ex) when (IsRetryable(ex))
                {
                    // commit 后的失败：不能静默重试——已向下游透传的内容必须通知清空。
                    // EmitRetry 必须先于预算耗尽判定（UI 先清空再报错）。
                    if (state.Committed)
                    {
                        AppLogger.Warn($"Committed stream failed, will retry with UI reset: {ex.Message}");
                        EmitRetry(onEvent);
                    }
                    if (!budget.RecordFailure(state.Committed))
                    {
                        AppLogger.Warn($"Retry budget exhausted ({budget.Phase}, total {budget.TotalFailures} failures): {ex.Message}");
                        throw;   // 预算耗尽：抛原始异常给上层 onError（→ 继续按钮）
                    }
                    continue;
                }
            }
        }

        /// <summary>
        /// 429 响应体是否为永久性配额/余额错误（重试无意义，应快败）。
        /// 智谱「余额不足或无可用资源包」code=1113、OpenAI 系 insufficient_quota 均以 429 返回，
        /// 属于充值前不会自愈的状态。并发/速率超限（如智谱 1302）仍走正常重试。
        /// </summary>
        private static bool IsPermanentQuotaError(string errorBody)
        {
            if (string.IsNullOrEmpty(errorBody)) return false;
            return errorBody.Contains("1113")
                || errorBody.Contains("余额不足")
                || errorBody.Contains("insufficient_quota", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>把含 Images 的消息 content 改写为 OpenAI vision 数组
        /// [ {type:text}, {type:image_url, image_url:{url:"data:mime;base64,..."}} ]；
        /// 请求里没有任何图片时原样返回（零开销路径）。改写失败按纯文本发送并告警（不吞请求）。</summary>
        private static string RewriteImageContent(string json, ChatRequest request)
        {
            try
            {
                if (request?.Messages == null || request.Messages.Count == 0) return json;
                bool any = false;
                for (int i = 0; i < request.Messages.Count; i++)
                    if (request.Messages[i].Images != null && request.Messages[i].Images.Count > 0) { any = true; break; }
                if (!any) return json;

                var root = System.Text.Json.Nodes.JsonNode.Parse(json)?.AsObject();
                var msgs = root?["messages"] as System.Text.Json.Nodes.JsonArray;
                if (msgs == null) return json;

                for (int i = 0; i < request.Messages.Count && i < msgs.Count; i++)
                {
                    var images = request.Messages[i].Images;
                    if (images == null || images.Count == 0) continue;
                    var msgObj = msgs[i] as System.Text.Json.Nodes.JsonObject;
                    if (msgObj == null) continue;

                    var arr = new System.Text.Json.Nodes.JsonArray();
                    var text = msgObj["content"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(text))
                        arr.Add(new System.Text.Json.Nodes.JsonObject { ["type"] = "text", ["text"] = text });
                    foreach (var p in images)
                    {
                        arr.Add(new System.Text.Json.Nodes.JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new System.Text.Json.Nodes.JsonObject
                            {
                                ["url"] = "data:" + (string.IsNullOrEmpty(p.MimeType) ? "image/png" : p.MimeType)
                                          + ";base64," + (p.Base64 ?? "")
                            }
                        });
                    }
                    msgObj["content"] = arr;
                }
                return root.ToJsonString();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[OpenAiClient] 图片 content 改写失败（按纯文本发送）: {ex.Message}");
                return json;
            }
        }

        /// <summary>
        /// 执行单次流式请求尝试。正常完成返回 ChatResponse；异常抛出由调用方决定重试。
        /// </summary>
        private ChatResponse DoSingleAttempt(
            string json,
            ChatRequest request,
            ModelConfig modelConfig,
            StreamingState state,
            SseParser parser,
            StreamHandler onEvent,
            CancellationToken ct)
        {
            var url = modelConfig.BaseUrl.TrimEnd('/') + "/chat/completions";

            AppLogger.Info($"[LLM] POST {url} model={request.Model} thinking={request.Thinking != null} effort={request.ReasoningEffort ?? "none"} tools={request.Tools?.Count ?? 0} msgs={request.Messages?.Count ?? 0}");
            AppLogger.Info($"[LLM] Request body (first 500): {json.Substring(0, Math.Min(json.Length, 500))}");
            // 诊断：确认 tools 是否在 json 里
            if (json.Contains("\"tools\"")) AppLogger.Info($"[LLM] tools field PRESENT in json");
            else AppLogger.Warn($"[LLM] tools field ABSENT in json! toolsCount={request.Tools?.Count ?? 0}");

            ServicePointManager.Expect100Continue = true;
            if (!ProviderAdapter.IsOllama(modelConfig.BaseUrl))
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            var httpReq = (HttpWebRequest)WebRequest.Create(url);
            httpReq.Method = "POST";
            httpReq.ContentType = "application/json";
            httpReq.Headers.Add("Authorization", "Bearer " + modelConfig.ApiKey);
            httpReq.Timeout = 300000; // 5 min overall timeout
            httpReq.ReadWriteTimeout = 300000;
            httpReq.AllowReadStreamBuffering = false;

            var bodyBytes = Encoding.UTF8.GetBytes(json);
            HttpWebResponse httpResp;
            try
            {
                // P2-8:连接/写请求体/等响应头阶段此前不受 ct 控制(读流阶段才有
                // ct.Register(respStream.Close)),该盲窗最长 300s——LLM 网关挂起时
                // 点"中断"无响应,UI 卡运行态直至用户杀进程。注册 Abort 使取消立即
                // 中断整个 HTTP 事务(抛 WebException,由下方转 OCE,不进重试)。
                using (ct.Register(() => { try { httpReq.Abort(); } catch { } }))
                {
                    using (var reqStream = httpReq.GetRequestStream())
                    {
                        reqStream.Write(bodyBytes, 0, bodyBytes.Length);
                    }
                    httpResp = (HttpWebResponse)httpReq.GetResponse();
                }
            }
            catch (WebException wex) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            catch (WebException wex)
            {
                if (wex.Response is HttpWebResponse errorResp)
                {
                    var statusCode = (int)errorResp.StatusCode;
                    var errorBody = ReadStream(errorResp.GetResponseStream());
                    if (_retryPolicy.IsRetryableStatusCode(statusCode))
                    {
                        // 429 中的永久性配额/余额错误重试纯属空转：8 次指数退避要 ~4 分钟
                        // 才把错误暴露给用户（实测智谱把「余额不足」code 1113 也放 429 返回）。
                        if (statusCode == 429 && IsPermanentQuotaError(errorBody))
                            throw new LlmException($"HTTP {statusCode}: {errorBody}");
                        throw new RetryableHttpException(statusCode, errorBody);
                    }

                    throw new LlmException($"HTTP {statusCode}: {errorBody}");
                }
                throw;
            }

            using (var respStream = httpResp.GetResponseStream())
            using (var reader = new StreamReader(respStream, Encoding.UTF8))
            {
                // ── 读空闲看门狗（断流治理批次 B）──
                // .NET Framework 的 ReadWriteTimeout 不约束异步 BeginRead,网关「不发也不关」
                // 的假死流会无限挂起。N 秒无字节即 Close 流,挂起的 EndRead 抛异常进重试机器。
                // 正常完成的流不受影响:FinishReason 已填时 ThrowIfPrematureEnd 直接 return
                //(顺带治好「服务器发 finish_reason 后不发 [DONE] 也不关连接」的无限挂起)。
                var idleMs = _robustness.StreamIdleTimeoutSeconds * 1000L;
                StreamIdleWatchdog watchdog = null;
                if (idleMs > 0)
                {
                    watchdog = new StreamIdleWatchdog(
                        TimeSpan.FromMilliseconds(idleMs),
                        () => { try { respStream.Close(); } catch { } });
                }
                try
                {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();

                    var byteBuffer = new byte[8192];
                    int bytesRead;
                    try
                    {
                        IAsyncResult ar = respStream.BeginRead(byteBuffer, 0, byteBuffer.Length, null, null);
                        using (ct.Register(() =>
                        {
                            try { respStream.Close(); } catch { }
                        }))
                        {
                            bytesRead = respStream.EndRead(ar);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (ObjectDisposedException) when (ct.IsCancellationRequested)
                    {
                        // P2-7:取消时直接抛 OCE,而非 break 落入下面的正常完成路径(会构造伪 stop 响应)。
                        throw new OperationCanceledException(ct);
                    }
                    catch (ObjectDisposedException ex)
                    {
                        // 流在非取消情况下被关闭（看门狗超时触发/连接中断/服务端断开）。
                        ThrowIfPrematureEnd(state, ex);
                        break;
                    }
                    catch (IOException ex)
                    {
                        // 流读取中断（网络抖动/服务端提前关闭连接/网关超时/看门狗主动 Close）。
                        ThrowIfPrematureEnd(state, ex);
                        break;
                    }
                    catch (WebException wex)
                    {
                        // 看门狗/取消把挂起的异步读升级为连接中断时,EndRead 抛 WebException
                        //(RequestCanceled)而非 ODE——不补此 catch 会绕过 ThrowIfPrematureEnd 的
                        // FinishReason 守卫,对已正常完成的流误触发 EmitRetry+整请求重试。
                        ThrowIfPrematureEnd(state, wex);
                        break;
                    }

                    if (bytesRead == 0)
                    {
                        // 连接正常关闭(EOF)。若 FinishReason 仍为 null 却收到过数据 → 异常断流。
                        ThrowIfPrematureEnd(state, new IOException("connection closed (EOF)"));
                        break;
                    }

                    // 字节级活性信号:TCP 收到字节即重置看门狗(SSE 心跳/comment 行是字节不是
                    // 事件,看门狗管传输层活性,不该用应用层事件)。
                    watchdog?.RecordActivity();

                    foreach (var data in parser.Push(SubArray(byteBuffer, bytesRead)))
                    {
                        try
                        {
                            var textDelta = state.Ingest(data);

                            // commit 点：只有 Committed 后才向下游透传事件。
                            // commit 前（!Committed）所有事件缓冲在 state 中不透传——失败时静默重试。
                            if (state.Committed)
                            {
                                if (textDelta != null)
                                {
                                    onEvent?.Invoke(new StreamEvent
                                    {
                                        Type = StreamEventType.TextDelta,
                                        Text = textDelta
                                    });
                                }

                                var reasoningDelta = state.DrainReasoning();
                                if (reasoningDelta != null)
                                {
                                    onEvent?.Invoke(new StreamEvent
                                    {
                                        Type = StreamEventType.ReasoningDelta,
                                        ReasoningDelta = reasoningDelta
                                    });
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            onEvent?.Invoke(new StreamEvent
                            {
                                Type = StreamEventType.Error,
                                Error = ex.Message
                            });
                            throw;
                        }
                    }

                    // P2-8:收到 [DONE] 后退出主读循环,不再 BeginRead 等 EOF。
                    if (parser.DoneReceived) break;
                }

                // Flush remaining
                foreach (var data in parser.Flush())
                {
                    state.Ingest(data);
                }
                }
                finally
                {
                    // 确定性释放:不依赖 GC;Dispose 后迟到回调只 Close 已关流(幂等 no-op)。
                    watchdog?.Dispose();
                }
            }

            // 能走到这里说明流正常结束（收到 finish_reason 或 [DONE]）。
            var finishReason = state.FinishReason ?? "stop";

            // commit 前正常完成（极短回复，首个 chunk 即带 finish_reason）：
            // 把缓冲的内容一次性补发给下游。
            if (!state.Committed)
            {
                var buffered = state.GetFullContent();
                if (!string.IsNullOrEmpty(buffered))
                    onEvent?.Invoke(new StreamEvent { Type = StreamEventType.TextDelta, Text = buffered });
                var bufferedReasoning = state.DrainReasoning();
                if (bufferedReasoning != null)
                    onEvent?.Invoke(new StreamEvent { Type = StreamEventType.ReasoningDelta, ReasoningDelta = bufferedReasoning });
            }
            else
            {
                // commit 后：drain 残留的 reasoning（content 在循环内已逐 chunk 透传）
                var trailingReasoning = state.DrainReasoning();
                if (trailingReasoning != null)
                    onEvent?.Invoke(new StreamEvent { Type = StreamEventType.ReasoningDelta, ReasoningDelta = trailingReasoning });
            }

            onEvent?.Invoke(new StreamEvent
            {
                Type = StreamEventType.Done,
                FinishReason = finishReason,
                Usage = state.Usage
            });

            // Build response
            var message = new ChatMessage
            {
                Role = "assistant",
                Content = state.GetFullContent()
            };

            var reasoningContent = state.ReasoningContent;
            if (!string.IsNullOrEmpty(reasoningContent))
                message.ReasoningContent = reasoningContent;

            var toolCalls = state.BuildToolCalls();
            if (toolCalls.Count > 0)
                message.ToolCalls = toolCalls;

            return new ChatResponse
            {
                Choices = { new Choice { Message = message, FinishReason = finishReason } },
                Usage = state.Usage
            };
        }

        private static byte[] SubArray(byte[] source, int length)
        {
            var result = new byte[length];
            Array.Copy(source, result, length);
            return result;
        }

        /// <summary>
        /// 通知接收方本轮流式内容作废（即将重试）。
        /// 接收方应清空已投递的半截文本/思考内容，避免重试成功后 UI 上出现重复。
        /// </summary>
        private static void EmitRetry(StreamHandler onEvent)
        {
            try
            {
                onEvent?.Invoke(new StreamEvent { Type = StreamEventType.Retry });
            }
            catch { /* 通知失败不影响重试本身 */ }
        }

        /// <summary>
        /// 检测流是否被中途断开（收到过数据却没有 finish_reason）。
        /// 若是，记录日志并抛出 IOException，让外层 StreamCompletion 的重试逻辑接管。
        /// 若流从未收到任何 chunk（ChunkCount==0），也视为可重试的连接失败。
        /// 正常完成的流（FinishReason 已填入）直接返回，不抛异常。
        /// </summary>
        private static void ThrowIfPrematureEnd(StreamingState state, Exception inner)
        {
            // 流正常结束（收到 finish_reason）→ 不是断流，不抛异常
            if (!string.IsNullOrEmpty(state.FinishReason))
                return;

            var chunks = state.ChunkCount;
            var contentLen = state.GetFullContent()?.Length ?? 0;
            var reasonLen = state.ReasoningContent?.Length ?? 0;

            // 未收到任何 chunk：连接建立后立即断开，按重试处理
            if (chunks == 0)
            {
                AppLogger.Warn($"Stream ended before any data (0 chunks). Likely connection failure. Inner: {inner?.Message ?? "(EOF)"}");
                throw new IOException("Stream ended before any data was received", inner);
            }

            // 收到过数据但没有 finish_reason：流被中途掐断（最常见的断流场景）
            var detail = inner == null ? "connection closed (EOF)" : inner.GetType().Name;
            AppLogger.Warn($"Stream ended prematurely after {chunks} chunks without finish_reason (content={contentLen}B, reasoning={reasonLen}B). Cause: {detail}");
            throw new IOException(
                $"Stream ended prematurely after {chunks} chunks without finish_reason (cause: {detail})",
                inner);
        }

        private static string ReadStream(Stream stream)
        {
            if (stream == null) return "";
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        /// <summary>
        /// 判断异常是否可重试。包含 RetryableHttpException（HTTP 408/429/5xx）——
        /// 这是之前 IsTransient 漏掉的 bug：RetryableHttpException 不是 WebException，
        /// 导致可重试的 HTTP 错误直接冒泡给用户而不重试。
        /// </summary>
        private bool IsRetryable(Exception ex)
        {
            return _retryPolicy.IsRetryableException(ex)
                || ex is RetryableHttpException
                || ex is IOException
                || ex is TimeoutException;
        }
    }

    public class LlmException : Exception
    {
        public LlmException(string message) : base(message) { }
    }

    public class RetryableHttpException : Exception
    {
        public int StatusCode { get; }
        public RetryableHttpException(int statusCode, string message) : base($"HTTP {statusCode}: {message}")
        {
            StatusCode = statusCode;
        }
    }
}

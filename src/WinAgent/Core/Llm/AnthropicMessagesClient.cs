using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Llm
{
    /// <summary>
    /// 手写的 Anthropic 原生 Messages API 客户端，实现 IChatClient。
    ///
    /// 走原生协议：POST {baseUrl}/v1/messages + x-api-key + anthropic-version。
    /// 与 OpenAiClient 同风格（手写 HttpWebRequest + SSE），零第三方 SDK 依赖。
    ///
    /// Anthropic SSE 事件流：
    ///   message_start → content_block_start(type:text|tool_use|thinking)
    ///   → content_block_delta(text_delta|input_json_delta|thinking_delta)
    ///   → content_block_stop → message_delta(stop_reason+usage) → message_stop
    ///
    /// tool_use 的 input 通过 input_json_delta.partial_json 增量拼接（与 OpenAI 的 arguments 累积同模式）。
    /// 本客户端把这些事件转成 MEAI ChatResponseUpdate（TextContent / TextReasoningContent / FunctionCallContent）。
    /// </summary>
    public class AnthropicMessagesClient : MEAI.IChatClient, IDisposable
    {
        private readonly ModelConfig _config;
        private readonly RetryPolicy _retryPolicy = new RetryPolicy();

        public AnthropicMessagesClient(ModelConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            if (string.IsNullOrWhiteSpace(_config.ApiKey))
                throw new InvalidOperationException("Anthropic 协议需要 API Key（x-api-key 鉴权）");
        }

        public async Task<MEAI.ChatResponse> GetResponseAsync(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions? chatOptions = null,
            CancellationToken cancellationToken = default)
        {
            var updates = new List<MEAI.ChatResponseUpdate>();
            await foreach (var update in GetStreamingResponseAsync(messages, chatOptions, cancellationToken))
                updates.Add(update);
            return MEAI.ChatResponseExtensions.ToChatResponse(updates);
        }

        /// <summary>
        /// 流式请求。用 Channel 把同步 HTTP+SSE 回调桥接成 IAsyncEnumerable
        ///（与 OpenAiCompatibleChatClient 同模式）。
        /// </summary>
        public async IAsyncEnumerable<MEAI.ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions? chatOptions = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var channel = Channel.CreateUnbounded<MEAI.ChatResponseUpdate>();

            // 从 AdditionalProperties 取回 tools（MeaiMapper.ToMeaiOptions 放入）
            List<ToolDefinition> tools = null;
            if (chatOptions?.AdditionalProperties != null
                && chatOptions.AdditionalProperties.TryGetValue("winagent_tools", out var toolsObj))
                tools = toolsObj as List<ToolDefinition>;

            // worker 在 ThreadPool 上跑同步请求
            var worker = Task.Run(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    StreamMessages(messages, chatOptions, tools, update =>
                    {
                        channel.Writer.TryWrite(update);
                    }, cancellationToken);
                    channel.Writer.TryComplete();
                }
                catch (OperationCanceledException) { channel.Writer.TryComplete(); }
                catch (Exception ex) { channel.Writer.TryComplete(ex); }
            }, cancellationToken);

            MEAI.ChatResponseUpdate item;
            while (await channel.Reader.WaitToReadAsync(cancellationToken))
            {
                while (channel.Reader.TryRead(out item))
                    yield return item;
            }

            try { await worker; }
            catch (OperationCanceledException) { }
        }

        /// <summary>
        /// 执行流式 Messages 请求（同步，跑在 ThreadPool）。
        /// 内部管理 commit 点重试（与 OpenAiClient.DoStreamRequest 同语义）。
        /// </summary>
        private void StreamMessages(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions options,
            List<ToolDefinition> tools,
            Action<MEAI.ChatResponseUpdate> onEvent,
            CancellationToken ct)
        {
            var requestBody = BuildRequestBody(messages, options, tools);
            var json = JsonSerializer.Serialize(requestBody, new JsonSerializerOptions
            {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
            });

            Exception lastError = null;
            for (int attempt = 0; attempt <= _retryPolicy.MaxRetries; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                if (attempt > 0)
                {
                    var backoff = _retryPolicy.GetBackoffMs(attempt);
                    AppLogger.Warn($"[Anthropic] Retry attempt {attempt}/{_retryPolicy.MaxRetries}, waiting {backoff}ms");
                    // P2-6:可取消等待替代 Thread.Sleep。
                    if (ct.WaitHandle.WaitOne(backoff))
                        throw new OperationCanceledException(ct);
                }

                var parser = new SseParser();
                var committed = false;
                try
                {
                    DoSingleAttempt(json, parser, update =>
                    {
                        if (IsContentBearingUpdate(update))
                            committed = true;
                        onEvent(update);
                    }, ct);
                    return; // 正常完成
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (attempt < _retryPolicy.MaxRetries && IsRetryable(ex))
                {
                    lastError = ex;
                    AppLogger.Warn($"[Anthropic] Stream failed (attempt {attempt}): {ex.Message}");
                    if (committed
                        && MeaiMapper.TryMapEvent(
                            new StreamEvent { Type = StreamEventType.Retry },
                            out var retryUpdate))
                    {
                        // 已向 UI 投递内容后重试，必须先让 AgentLoop 清空失败 attempt。
                        onEvent(retryUpdate);
                    }
                    continue;
                }
            }
            throw lastError ?? new Exception("Anthropic request failed after all retries");
        }

        /// <summary>构造 Anthropic Messages API 请求体（Dictionary，snake_case 序列化）。</summary>
        private Dictionary<string, object> BuildRequestBody(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions options,
            List<ToolDefinition> tools)
        {
            var body = new Dictionary<string, object>();
            body["model"] = !string.IsNullOrEmpty(options?.ModelId) ? options.ModelId : _config.ModelId;
            body["max_tokens"] = (options?.MaxOutputTokens ?? _config.MaxTokens) > 0
                ? (options.MaxOutputTokens ?? _config.MaxTokens)
                : 4096;
            body["stream"] = true;

            // Temperature（推理模型不设）
            if (options?.Temperature.HasValue == true
                && !ProviderAdapter.IsReasoningModel(_config.ModelId))
                body["temperature"] = options.Temperature.Value;

            // system：Anthropic 的 system 是顶层字段，从 messages 里提取 role=system 的内容
            var msgList = new List<object>();
            string systemText = null;
            foreach (var msg in messages)
            {
                if (msg.Role == MEAI.ChatRole.System)
                {
                    // 聚合 system 消息
                    var parts = new List<string>();
                    foreach (var c in msg.Contents)
                        if (c is MEAI.TextContent tc) parts.Add(tc.Text);
                    systemText = systemText == null ? string.Join("", parts) : systemText + "\n" + string.Join("", parts);
                }
                else
                {
                    msgList.Add(BuildAnthropicMessage(msg));
                }
            }
            if (systemText != null)
                body["system"] = systemText;
            body["messages"] = msgList;

            // tools：WinAgent ToolDefinition → Anthropic 格式（name/description/input_schema）
            if (tools != null && tools.Count > 0)
            {
                var anthropicTools = new List<object>();
                foreach (var td in tools)
                {
                    if (td?.Function == null) continue;
                    anthropicTools.Add(new Dictionary<string, object>
                    {
                        ["name"] = td.Function.Name,
                        ["description"] = td.Function.Description ?? "",
                        ["input_schema"] = td.Function.Parameters ?? new { type = "object", properties = new { } }
                    });
                }
                if (anthropicTools.Count > 0)
                    body["tools"] = anthropicTools;
            }

            // thinking（extended thinking）：从 AdditionalProperties 读取（MeaiMapper.ToMeaiOptions 放入）
            var ap = options?.AdditionalProperties;
            if (ap != null && ap.TryGetValue("thinking", out var thinkingObj) && thinkingObj != null)
            {
                body["thinking"] = thinkingObj;
                // Anthropic 扩展思考不接受自定义 temperature。
                body.Remove("temperature");

                // P2-4:Anthropic 要求 max_tokens > budget_tokens(否则 HTTP 400)。
                // budget_tokens 默认 16000,而上面 max_tokens 回退到 4096 → 16000 > 4096 报错。
                // 启用 thinking 时把 max_tokens 抬到 budget + 1024(留 1k 给最终回复)。
                if (thinkingObj is IDictionary<string, object> td
                    && td.TryGetValue("budget_tokens", out var budgetObj)
                    && budgetObj is int budget && budget > 0)
                {
                    int currentMax = (int)body["max_tokens"];
                    body["max_tokens"] = Math.Max(currentMax, budget + 1024);
                }
            }

            return body;
        }

        /// <summary>MEAI ChatMessage → Anthropic message 格式（role + content 数组）。</summary>
        private static object BuildAnthropicMessage(MEAI.ChatMessage msg)
        {
            var role = msg.Role == MEAI.ChatRole.Assistant ? "assistant"
                     : msg.Role == MEAI.ChatRole.Tool ? "user"   // Anthropic 无 tool role，tool_result 放 user
                     : "user";

            var contentParts = new List<object>();

            foreach (var c in msg.Contents)
            {
                switch (c)
                {
                    case MEAI.TextContent tc:
                        contentParts.Add(new { type = "text", text = tc.Text });
                        break;
                    case MEAI.UriContent uc:
                        // 多模态（2026-10-05）：data: URI 图片 → Anthropic image 块（base64 source）。
                        // MEAI 10.x GA 图片输入以 UriContent(data: URI) 承载。
                        if (uc.Uri?.AbsoluteUri?.StartsWith("data:", StringComparison.OrdinalIgnoreCase) == true
                            && (uc.MediaType ?? "").StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        {
                            var dataUri = uc.Uri.AbsoluteUri;
                            int commaIdx = dataUri.IndexOf(',');
                            if (commaIdx > 0)
                            {
                                contentParts.Add(new
                                {
                                    type = "image",
                                    source = new
                                    {
                                        type = "base64",
                                        media_type = uc.MediaType,
                                        data = dataUri.Substring(commaIdx + 1)
                                    }
                                });
                            }
                        }
                        break;
                    case MEAI.TextReasoningContent trc:
                        // Anthropic thinking content block（回传给模型时省略，避免重放）
                        // 安全起见：reasoning content 不回传（Anthropic 会拒绝重放的 thinking block）
                        break;
                    case MEAI.FunctionCallContent fcc:
                        // assistant 的 tool_use
                        contentParts.Add(new
                        {
                            type = "tool_use",
                            id = fcc.CallId,
                            name = fcc.Name,
                            input = ParseArguments(fcc.Arguments)
                        });
                        break;
                }
            }

            // tool role（tool_result）：MEAI 用 Tool 角色 + FunctionResultContent
            // 上面的 switch 已处理 TextContent；这里补充 FunctionResultContent
            foreach (var c in msg.Contents)
            {
                if (c is MEAI.FunctionResultContent frc)
                {
                    contentParts.Add(new
                    {
                        type = "tool_result",
                        tool_use_id = frc.CallId,
                        content = frc.Result?.ToString() ?? ""
                    });
                }
            }

            // 单文本时简化为字符串（Anthropic 接受 content 为字符串或数组）
            if (contentParts.Count == 1)
            {
                var single = contentParts[0];
                // 用匿名类型，序列化后是 {type:text,text:...}——保持数组形式更安全
            }

            return new { role, content = contentParts };
        }

        /// <summary>把 tool arguments（IDictionary 或 JSON string）解析为 Dictionary。</summary>
        private static object ParseArguments(object arguments)
        {
            if (arguments == null) return new { };
            if (arguments is string s)
            {
                try { return JsonSerializer.Deserialize<JsonElement>(s); }
                catch { return new { }; }
            }
            return arguments;
        }

        /// <summary>执行单次 HTTP 流式请求尝试。</summary>
        private void DoSingleAttempt(
            string json,
            SseParser parser,
            Action<MEAI.ChatResponseUpdate> onEvent,
            CancellationToken ct)
        {
            var baseUrl = (!string.IsNullOrWhiteSpace(_config.BaseUrl) ? _config.BaseUrl : "https://api.anthropic.com").TrimEnd('/');
            var url = BuildMessagesUrl(baseUrl);

            AppLogger.Info($"[Anthropic] POST {url} model={ExtractModel(json)}");

            ServicePointManager.Expect100Continue = true;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            var httpReq = (HttpWebRequest)WebRequest.Create(url);
            httpReq.Method = "POST";
            httpReq.ContentType = "application/json";
            httpReq.Headers.Add("x-api-key", _config.ApiKey);
            httpReq.Headers.Add("anthropic-version", "2023-06-01");
            httpReq.Timeout = 300000;
            httpReq.ReadWriteTimeout = 300000;
            httpReq.AllowReadStreamBuffering = false;

            var bodyBytes = Encoding.UTF8.GetBytes(json);
            using (var reqStream = httpReq.GetRequestStream())
                reqStream.Write(bodyBytes, 0, bodyBytes.Length);

            HttpWebResponse httpResp;
            try { httpResp = (HttpWebResponse)httpReq.GetResponse(); }
            catch (WebException wex)
            {
                if (wex.Response is HttpWebResponse errorResp)
                {
                    var statusCode = (int)errorResp.StatusCode;
                    var errorBody = ReadStream(errorResp.GetResponseStream());
                    if (_retryPolicy.IsRetryableStatusCode(statusCode))
                        throw new RetryableHttpException(statusCode, errorBody);
                    throw new LlmException($"HTTP {statusCode}: {errorBody}");
                }
                throw;
            }

            // 工具调用 input 累积器：tool_use_id → {name, partial_json StringBuilder}
            var toolInputs = new Dictionary<int, (string id, string name, StringBuilder json)>();
            int currentBlockIndex = -1;
            long inputTokens = 0;
            bool messageStopped = false;

            using (var respStream = httpResp.GetResponseStream())
            using (var reader = new StreamReader(respStream, Encoding.UTF8))
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var byteBuffer = new byte[8192];
                    int bytesRead;
                    try
                    {
                        IAsyncResult ar = respStream.BeginRead(byteBuffer, 0, byteBuffer.Length, null, null);
                        using (ct.Register(() => { try { respStream.Close(); } catch { } }))
                            bytesRead = respStream.EndRead(ar);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (ObjectDisposedException) when (ct.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(ct);
                    }
                    catch (IOException) { throw new IOException("Anthropic stream interrupted"); }

                    if (bytesRead == 0)
                        break;

                    foreach (var data in parser.Push(SubArray(byteBuffer, bytesRead)))
                    {
                        ProcessSseEvent(
                            data,
                            onEvent,
                            toolInputs,
                            ref currentBlockIndex,
                            ref inputTokens,
                            ref messageStopped);
                    }
                }
                foreach (var data in parser.Flush())
                {
                    ProcessSseEvent(
                        data,
                        onEvent,
                        toolInputs,
                        ref currentBlockIndex,
                        ref inputTokens,
                        ref messageStopped);
                }
            }

            if (!messageStopped)
                throw new IOException("Anthropic stream ended before message_stop");

            // flush 残留的 tool calls（正常情况下 content_block_stop 已处理）
            FlushToolCalls(toolInputs, onEvent);
        }

        /// <summary>解析单个 Anthropic SSE data payload 并发事件。</summary>
        private void ProcessSseEvent(
            string data,
            Action<MEAI.ChatResponseUpdate> onEvent,
            Dictionary<int, (string id, string name, StringBuilder json)> toolInputs,
            ref int currentBlockIndex,
            ref long inputTokens,
            ref bool messageStopped)
        {
            JsonElement root;
            try { root = JsonSerializer.Deserialize<JsonElement>(data); }
            catch { return; } // 忽略无法解析的帧（ping 等）

            if (!root.TryGetProperty("type", out var typeProp)) return;
            var type = typeProp.GetString();

            switch (type)
            {
                case "message_start":
                    if (root.TryGetProperty("message", out var message)
                        && message.TryGetProperty("usage", out var startUsage)
                        && startUsage.TryGetProperty("input_tokens", out var startInput))
                    {
                        inputTokens = startInput.GetInt64();
                    }
                    break;

                case "content_block_start":
                    if (root.TryGetProperty("index", out var idxProp))
                        currentBlockIndex = idxProp.GetInt32();
                    if (root.TryGetProperty("content_block", out var block))
                    {
                        var blockType = block.TryGetProperty("type", out var btProp) ? btProp.GetString() : null;
                        if (blockType == "tool_use")
                        {
                            var id = block.TryGetProperty("id", out var idProp) ? idProp.GetString() : "";
                            var name = block.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : "";
                            toolInputs[currentBlockIndex] = (id, name, new StringBuilder());
                        }
                    }
                    break;

                case "content_block_delta":
                    if (!root.TryGetProperty("delta", out var delta)) break;
                    var deltaType = delta.TryGetProperty("type", out var dtProp) ? dtProp.GetString() : null;

                    switch (deltaType)
                    {
                        case "text_delta":
                            if (delta.TryGetProperty("text", out var textProp))
                            {
                                var text = textProp.GetString();
                                if (!string.IsNullOrEmpty(text))
                                {
                                    var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                                    u.Contents.Add(new MEAI.TextContent(text));
                                    onEvent(u);
                                }
                            }
                            break;

                        case "thinking_delta":
                            if (delta.TryGetProperty("thinking", out var thinkProp))
                            {
                                var think = thinkProp.GetString();
                                if (!string.IsNullOrEmpty(think))
                                {
                                    var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                                    u.Contents.Add(new MEAI.TextReasoningContent(think));
                                    onEvent(u);
                                }
                            }
                            break;

                        case "input_json_delta":
                            // tool_use input 增量拼接
                            if (delta.TryGetProperty("partial_json", out var pjProp)
                                && toolInputs.ContainsKey(currentBlockIndex))
                            {
                                toolInputs[currentBlockIndex].json.Append(pjProp.GetString());
                            }
                            break;
                    }
                    break;

                case "content_block_stop":
                    // tool_use block 结束 → 发出 FunctionCallContent
                    var stoppedIndex = root.TryGetProperty("index", out var stopIndexProp)
                        ? stopIndexProp.GetInt32()
                        : currentBlockIndex;
                    if (toolInputs.ContainsKey(stoppedIndex))
                    {
                        var (id, name, json) = toolInputs[stoppedIndex];
                        var args = json.ToString();
                        var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                        u.Contents.Add(new MEAI.FunctionCallContent(id, name, MeaiMapper.ParseArgumentsToDict(args)));
                        onEvent(u);
                        toolInputs.Remove(stoppedIndex);
                    }
                    break;

                case "message_delta":
                    // stop_reason + usage
                    var deltaUpdate = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                    if (root.TryGetProperty("usage", out var usage))
                    {
                        var inputT = usage.TryGetProperty("input_tokens", out var it) ? it.GetInt64() : inputTokens;
                        var outputT = usage.TryGetProperty("output_tokens", out var ot) ? ot.GetInt64() : 0;
                        // cache_read_input_tokens → MEAI 原生 CachedInputTokenCount（与 DeepSeek 的
                        // prompt_cache_hit_tokens 汇入同一字段，统计行的缓存命中指标跨协议可得）。
                        var cacheHitT = usage.TryGetProperty("cache_read_input_tokens", out var ch) ? ch.GetInt64() : 0;
                        deltaUpdate.Contents.Add(new MEAI.UsageContent(new MEAI.UsageDetails
                        {
                            InputTokenCount = inputT,
                            OutputTokenCount = outputT,
                            TotalTokenCount = inputT + outputT,
                            CachedInputTokenCount = cacheHitT
                        }));
                    }
                    if (root.TryGetProperty("delta", out var messageDelta)
                        && messageDelta.TryGetProperty("stop_reason", out var stopReasonProp)
                        && stopReasonProp.ValueKind == JsonValueKind.String)
                    {
                        deltaUpdate.FinishReason = MapFinishReason(stopReasonProp.GetString());
                    }
                    if (deltaUpdate.Contents.Count > 0 || deltaUpdate.FinishReason != null)
                        onEvent(deltaUpdate);
                    break;

                case "message_stop":
                    // 流结束信号
                    messageStopped = true;
                    break;
            }
        }

        private static void FlushToolCalls(
            Dictionary<int, (string id, string name, StringBuilder json)> toolInputs,
            Action<MEAI.ChatResponseUpdate> onEvent)
        {
            foreach (var kv in toolInputs)
            {
                var args = kv.Value.json.ToString();
                var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                u.Contents.Add(new MEAI.FunctionCallContent(kv.Value.id, kv.Value.name, MeaiMapper.ParseArgumentsToDict(args)));
                onEvent(u);
            }
            toolInputs.Clear();
        }

        // ParseArgsToDict / JsonElementToObject 已移至 MeaiMapper.ParseArgumentsToDict（共用）


        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            if (serviceType == typeof(MEAI.ChatClientMetadata))
            {
                return new MEAI.ChatClientMetadata(
                    providerName: "anthropic",
                    providerUri: new Uri(_config.BaseUrl ?? "https://api.anthropic.com"),
                    defaultModelId: _config.ModelId);
            }
            return null;
        }

        public void Dispose() { }

        private bool IsRetryable(Exception ex)
        {
            return _retryPolicy.IsRetryableException(ex)
                || ex is RetryableHttpException
                || ex is IOException
                || ex is TimeoutException;
        }

        private static bool IsContentBearingUpdate(MEAI.ChatResponseUpdate update)
        {
            if (update?.Contents == null) return false;
            foreach (var content in update.Contents)
            {
                if (content is MEAI.TextContent
                    || content is MEAI.TextReasoningContent
                    || content is MEAI.FunctionCallContent)
                    return true;
            }
            return false;
        }

        private static MEAI.ChatFinishReason MapFinishReason(string stopReason)
        {
            switch (stopReason)
            {
                case "max_tokens": return MEAI.ChatFinishReason.Length;
                case "tool_use": return MEAI.ChatFinishReason.ToolCalls;
                case "refusal": return MEAI.ChatFinishReason.ContentFilter;
                case "end_turn":
                case "stop_sequence":
                default:
                    return MEAI.ChatFinishReason.Stop;
            }
        }

        private static string BuildMessagesUrl(string baseUrl)
        {
            if (baseUrl.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase))
                return baseUrl;
            if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                return baseUrl + "/messages";
            return baseUrl + "/v1/messages";
        }

        private static byte[] SubArray(byte[] source, int length)
        {
            var result = new byte[length];
            Array.Copy(source, result, length);
            return result;
        }

        private static string ReadStream(Stream stream)
        {
            if (stream == null) return "";
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private static string ExtractModel(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty("model", out var m) ? m.GetString() ?? "?" : "?";
            }
            catch { return "?"; }
        }
    }
}

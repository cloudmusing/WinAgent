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
    /// 手写的 OpenAI Responses API 客户端，实现 IChatClient。
    ///
    /// 走原生协议：POST {baseUrl}/responses + Authorization: Bearer。
    /// 与 AnthropicMessagesClient 同风格（手写 HttpWebRequest + SSE），零第三方 SDK 依赖。
    ///
    /// Responses API 与 Chat Completions 的关键差异：
    ///   - input 是扁平 item 数组（message/function_call/function_call_output 均为顶级 item）
    ///   - instructions 顶层字段替代 system message
    ///   - tools 扁平：{type:"function",name,description,parameters}（非嵌套 function 对象）
    ///   - SSE 事件类型独立：response.output_text.delta / response.function_call_arguments.delta /
    ///     response.reasoning_summary_text.delta / response.completed 等
    ///   - web_search_preview 是服务端内置工具：OpenAI 自行执行搜索，结果融入后续 output_text，
    ///     不产生需客户端执行的 FunctionCall（对 AgentLoop 透明）
    ///
    /// 不使用 previous_response_id：与 WinAgent session 管理（完整消息列表 + auto-compact）冲突，
    /// 每轮发送完整 input 数组，与会话模型一致。
    /// </summary>
    public class ResponsesClient : MEAI.IChatClient, IDisposable
    {
        private readonly ModelConfig _config;
        private readonly RetryPolicy _retryPolicy = new RetryPolicy();

        public ResponsesClient(ModelConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            if (string.IsNullOrWhiteSpace(_config.ApiKey))
                throw new InvalidOperationException("Responses 协议需要 API Key（Bearer 鉴权）");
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
        ///（与 OpenAiCompatibleChatClient / AnthropicMessagesClient 同模式）。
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
        /// 执行流式 Responses 请求（同步，跑在 ThreadPool）。
        /// 内部管理 commit 点重试（与 OpenAiClient.DoStreamRequest / AnthropicMessagesClient 同语义）。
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
                    AppLogger.Warn($"[Responses] Retry attempt {attempt}/{_retryPolicy.MaxRetries}, waiting {backoff}ms");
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
                    AppLogger.Warn($"[Responses] Stream failed (attempt {attempt}): {ex.Message}");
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
            throw lastError ?? new Exception("Responses request failed after all retries");
        }

        /// <summary>构造 Responses API 请求体（Dictionary，snake_case 序列化）。</summary>
        private Dictionary<string, object> BuildRequestBody(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions options,
            List<ToolDefinition> tools)
        {
            var body = new Dictionary<string, object>();
            body["model"] = !string.IsNullOrEmpty(options?.ModelId) ? options.ModelId : _config.ModelId;
            body["stream"] = true;

            // max_output_tokens：仅当配置 > 0 时发（与 Anthropic 路径一致）
            var maxTokens = options?.MaxOutputTokens ?? _config.MaxTokens;
            if (maxTokens > 0)
                body["max_output_tokens"] = maxTokens;

            // Temperature：推理模型不设
            if (options?.Temperature.HasValue == true
                && !ProviderAdapter.IsReasoningModel(_config.ModelId))
                body["temperature"] = options.Temperature.Value;

            // instructions：Responses 顶层字段，聚合所有 role=system 消息（替代 system message）
            var systemParts = new List<string>();
            var inputItems = new List<object>();
            foreach (var msg in messages)
            {
                if (msg.Role == MEAI.ChatRole.System)
                {
                    foreach (var c in msg.Contents)
                        if (c is MEAI.TextContent tc) systemParts.Add(tc.Text);
                    continue; // system 不进 input
                }
                // P2-9:BuildInputItem 现返回多条(一条 assistant 消息可含多个 function_call,需各产一个 item)。
                foreach (var item in BuildInputItem(msg))
                    inputItems.Add(item);
            }
            if (systemParts.Count > 0)
                body["instructions"] = string.Join("\n", systemParts);
            body["input"] = inputItems;

            // tools：WinAgent ToolDefinition → Responses 扁平格式 + 内置 web_search_preview
            if (tools != null && tools.Count > 0)
            {
                var responsesTools = new List<object>();
                foreach (var td in tools)
                {
                    if (td?.Function == null) continue;
                    responsesTools.Add(new Dictionary<string, object>
                    {
                        ["type"] = "function",
                        ["name"] = td.Function.Name,
                        ["description"] = td.Function.Description ?? "",
                        ["parameters"] = td.Function.Parameters ?? new { type = "object", properties = new { } }
                    });
                }
                // 内置联网搜索工具：服务端执行，结果融入后续 output_text，对 AgentLoop 透明
                responsesTools.Add(new Dictionary<string, object> { ["type"] = "web_search_preview" });
                if (responsesTools.Count > 0)
                    body["tools"] = responsesTools;
            }

            // reasoning effort：low/medium/high/max → Responses reasoning.effort
            var effort = MapEffortLevel(_config.EffortLevel);
            if (effort != null)
                body["reasoning"] = new Dictionary<string, object> { ["effort"] = effort };

            return body;
        }

        /// <summary>MEAI ChatMessage → Responses input item（message / function_call / function_call_output）。
        /// P2-9:返回多条——一条 assistant 消息可能携带多个 FunctionCallContent,每个需独立成 function_call item,
        /// 否则只回放第一个会让后续 tool 的 function_call_output 成为孤儿(API 拒绝)。</summary>
        private static IEnumerable<object> BuildInputItem(MEAI.ChatMessage msg)
        {
            // 优先处理 tool role（function_call_output）：MEAI 用 Tool 角色 + FunctionResultContent
            if (msg.Role == MEAI.ChatRole.Tool)
            {
                bool anyResult = false;
                foreach (var c in msg.Contents)
                {
                    if (c is MEAI.FunctionResultContent frc)
                    {
                        anyResult = true;
                        yield return new Dictionary<string, object>
                        {
                            ["type"] = "function_call_output",
                            ["call_id"] = frc.CallId ?? "",
                            ["output"] = frc.Result?.ToString() ?? ""
                        };
                    }
                }
                // 无 FunctionResultContent 的 tool 消息：空输出兜底
                if (!anyResult)
                {
                    yield return new Dictionary<string, object>
                    {
                        ["type"] = "message",
                        ["role"] = "user",
                        ["content"] = new[] { new { type = "input_text", text = "" } }
                    };
                }
                yield break;
            }

            var role = msg.Role == MEAI.ChatRole.Assistant ? "assistant" : "user";

            // assistant 消息可能携带 FunctionCallContent（上一轮模型发的 function_call，需作为历史 item 回传）
            // function_call 是顶级 item，不能塞进 message.content。
            // 同一条 MEAI 消息若同时含文本和 function_call，需拆成多个 item——但 Responses 要求 function_call
            // 与 message 分离。此处按内容类型分发：纯文本→message item；含 FunctionCall→function_call item。
            var textParts = new List<string>();
            var functionCalls = new List<MEAI.FunctionCallContent>();

            foreach (var c in msg.Contents)
            {
                switch (c)
                {
                    case MEAI.TextContent tc:
                        textParts.Add(tc.Text);
                        break;
                    case MEAI.TextReasoningContent _:
                        // reasoning summary 不回传（Responses 服务端会拒绝重放的 reasoning）
                        break;
                    case MEAI.FunctionCallContent fcc:
                        functionCalls.Add(fcc);
                        break;
                }
            }

            // P2-F 修复:旧条件 `textParts.Count == 0` 在文本+tool_call 并存时丢弃了所有 function_call,
            // 导致 result 成孤儿(API 400)。AgentSession.AddAssistantMessage 确实同条消息存 content+toolCalls,
            // 模型输出"文本+tool_call"时必须两者都产出。
            // 顺序:message item(含文本)在前 → function_call items 在后(符合 Responses API 模型输出顺序)。

            // 1. message item（input_text for user / output_text for assistant）
            if (textParts.Count > 0)
            {
                var contentType = role == "assistant" ? "output_text" : "input_text";
                var contentArray = new List<object>();
                foreach (var t in textParts)
                    contentArray.Add(new { type = contentType, text = t });

                yield return new Dictionary<string, object>
                {
                    ["type"] = "message",
                    ["role"] = role,
                    ["content"] = contentArray
                };
            }

            // 2. function_call items(每个各产一个,旧代码只取 [0] 导致多 call 时其余 result 成孤儿)
            if (functionCalls.Count > 0)
            {
                foreach (var fcc in functionCalls)
                {
                    yield return new Dictionary<string, object>
                    {
                        ["type"] = "function_call",
                        ["call_id"] = fcc.CallId ?? "",
                        ["name"] = fcc.Name ?? "",
                        ["arguments"] = fcc.Arguments != null
                            ? JsonSerializer.Serialize(fcc.Arguments)
                            : "{}"
                    };
                }
            }

            // 3. 既无文本也无 function_call:产空 message item(兜底,避免空输出)
            if (textParts.Count == 0 && functionCalls.Count == 0)
            {
                var contentType = role == "assistant" ? "output_text" : "input_text";
                yield return new Dictionary<string, object>
                {
                    ["type"] = "message",
                    ["role"] = role,
                    ["content"] = new[] { new { type = contentType, text = "" } }
                };
            }
        }

        /// <summary>执行单次 HTTP 流式请求尝试。</summary>
        private void DoSingleAttempt(
            string json,
            SseParser parser,
            Action<MEAI.ChatResponseUpdate> onEvent,
            CancellationToken ct)
        {
            var baseUrl = (!string.IsNullOrWhiteSpace(_config.BaseUrl) ? _config.BaseUrl : "https://api.openai.com/v1").TrimEnd('/');
            var url = BuildResponsesUrl(baseUrl);

            AppLogger.Info($"[Responses] POST {url} model={ExtractModel(json)}");

            ServicePointManager.Expect100Continue = true;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            var httpReq = (HttpWebRequest)WebRequest.Create(url);
            httpReq.Method = "POST";
            httpReq.ContentType = "application/json";
            httpReq.Headers.Add("Authorization", "Bearer " + _config.ApiKey);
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

            // function_call arguments 累积器：output_index → (call_id, name, arguments StringBuilder)
            var toolInputs = new Dictionary<int, (string callId, string name, StringBuilder json)>();
            bool sawToolCall = false;
            bool responseCompleted = false;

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
                    catch (IOException) { throw new IOException("Responses stream interrupted"); }

                    if (bytesRead == 0)
                        break;

                    foreach (var data in parser.Push(SubArray(byteBuffer, bytesRead)))
                    {
                        ProcessSseEvent(
                            data,
                            onEvent,
                            toolInputs,
                            ref sawToolCall,
                            ref responseCompleted);
                    }
                }
                foreach (var data in parser.Flush())
                {
                    ProcessSseEvent(
                        data,
                        onEvent,
                        toolInputs,
                        ref sawToolCall,
                        ref responseCompleted);
                }
            }

            if (!responseCompleted)
                throw new IOException("Responses stream ended before response.completed");
        }

        /// <summary>解析单个 Responses SSE data payload 并发事件。</summary>
        private void ProcessSseEvent(
            string data,
            Action<MEAI.ChatResponseUpdate> onEvent,
            Dictionary<int, (string callId, string name, StringBuilder json)> toolInputs,
            ref bool sawToolCall,
            ref bool responseCompleted)
        {
            JsonElement root;
            try { root = JsonSerializer.Deserialize<JsonElement>(data); }
            catch { return; } // 忽略无法解析的帧（ping 等）

            if (!root.TryGetProperty("type", out var typeProp)) return;
            var type = typeProp.GetString();

            switch (type)
            {
                case "response.output_text.delta":
                    if (root.TryGetProperty("delta", out var textDelta) && textDelta.ValueKind == JsonValueKind.String)
                    {
                        var text = textDelta.GetString();
                        if (!string.IsNullOrEmpty(text))
                        {
                            var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                            u.Contents.Add(new MEAI.TextContent(text));
                            onEvent(u);
                        }
                    }
                    break;

                case "response.reasoning_summary_text.delta":
                    if (root.TryGetProperty("delta", out var reasonDelta) && reasonDelta.ValueKind == JsonValueKind.String)
                    {
                        var think = reasonDelta.GetString();
                        if (!string.IsNullOrEmpty(think))
                        {
                            var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                            u.Contents.Add(new MEAI.TextReasoningContent(think));
                            onEvent(u);
                        }
                    }
                    break;

                case "response.output_item.added":
                    // 注册 function_call item 的 output_index（arguments 将通过后续 delta 增量到达）
                    if (root.TryGetProperty("item", out var addedItem)
                        && addedItem.TryGetProperty("type", out var addedType)
                        && addedType.GetString() == "function_call")
                    {
                        var outputIndex = root.TryGetProperty("output_index", out var oiProp) ? oiProp.GetInt32() : 0;
                        var callId = addedItem.TryGetProperty("call_id", out var cidProp) ? cidProp.GetString() ?? "" : "";
                        var name = addedItem.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? "" : "";
                        // item 可能已带完整 arguments（非流式场景）——预填
                        var argsBuilder = new StringBuilder();
                        if (addedItem.TryGetProperty("arguments", out var argsProp) && argsProp.ValueKind == JsonValueKind.String)
                            argsBuilder.Append(argsProp.GetString() ?? "");
                        toolInputs[outputIndex] = (callId, name, argsBuilder);
                    }
                    break;

                case "response.function_call_arguments.delta":
                    if (root.TryGetProperty("output_index", out var fcdIdx)
                        && root.TryGetProperty("delta", out var fcdDelta)
                        && fcdDelta.ValueKind == JsonValueKind.String
                        && toolInputs.ContainsKey(fcdIdx.GetInt32()))
                    {
                        toolInputs[fcdIdx.GetInt32()].json.Append(fcdDelta.GetString() ?? "");
                    }
                    break;

                case "response.output_item.done":
                    // function_call item 结束 → 发出 FunctionCallContent
                    if (root.TryGetProperty("item", out var doneItem)
                        && doneItem.TryGetProperty("type", out var doneType)
                        && doneType.GetString() == "function_call")
                    {
                        var idx = root.TryGetProperty("output_index", out var diProp) ? diProp.GetInt32() : -1;
                        string callId;
                        string name;
                        string args;

                        if (idx >= 0 && toolInputs.TryGetValue(idx, out var acc))
                        {
                            callId = acc.callId;
                            name = acc.name;
                            args = acc.json.ToString();
                            // 若累积为空，用 item.arguments 兜底
                            if (string.IsNullOrEmpty(args)
                                && doneItem.TryGetProperty("arguments", out var itemArgs)
                                && itemArgs.ValueKind == JsonValueKind.String)
                                args = itemArgs.GetString() ?? "";
                            toolInputs.Remove(idx);
                        }
                        else
                        {
                            callId = doneItem.TryGetProperty("call_id", out var dcid) ? dcid.GetString() ?? "" : "";
                            name = doneItem.TryGetProperty("name", out var dn) ? dn.GetString() ?? "" : "";
                            args = doneItem.TryGetProperty("arguments", out var da) && da.ValueKind == JsonValueKind.String
                                ? da.GetString() ?? "" : "";
                        }

                        var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                        u.Contents.Add(new MEAI.FunctionCallContent(callId, name, MeaiMapper.ParseArgumentsToDict(args)));
                        onEvent(u);
                        sawToolCall = true;
                    }
                    break;

                case "response.completed":
                    responseCompleted = true;
                    var done = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                    if (root.TryGetProperty("response", out var respObj)
                        && respObj.TryGetProperty("usage", out var usage))
                    {
                        var inputT = usage.TryGetProperty("input_tokens", out var it) ? it.GetInt64() : 0;
                        var outputT = usage.TryGetProperty("output_tokens", out var ot) ? ot.GetInt64() : 0;
                        // total_tokens 在 Responses API 里是 input + output + 推理 token 的合计参考值，
                        // 这里用 input+output 重建以与其它路径的 Usage 口径一致。
                        done.Contents.Add(new MEAI.UsageContent(new MEAI.UsageDetails
                        {
                            InputTokenCount = inputT,
                            OutputTokenCount = outputT,
                            TotalTokenCount = inputT + outputT
                        }));
                    }
                    done.FinishReason = sawToolCall ? MEAI.ChatFinishReason.ToolCalls : MEAI.ChatFinishReason.Stop;
                    onEvent(done);
                    break;

                case "response.incomplete":
                    // 达到 max_output_tokens 等原因未完成
                    responseCompleted = true; // 视为流结束（避免触发断流重试）
                    var inc = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                    var reason = root.TryGetProperty("response", out var incResp)
                                 && incResp.TryGetProperty("incomplete_details", out var idet)
                                 && idet.TryGetProperty("reason", out var ireason)
                                 && ireason.ValueKind == JsonValueKind.String
                                 ? ireason.GetString() : "max_output_tokens";
                    inc.FinishReason = reason == "content_filter" ? MEAI.ChatFinishReason.ContentFilter : MEAI.ChatFinishReason.Length;
                    onEvent(inc);
                    break;

                case "response.failed":
                case "response.error":
                    var errMsg = root.TryGetProperty("error", out var errObj)
                                 && errObj.TryGetProperty("message", out var emsg)
                                 ? emsg.GetString() : type;
                    throw new LlmException($"Responses API error: {errMsg}");

                // web_search_preview.* 及其它过程事件忽略：搜索结果会融入后续 output_text
            }
        }

        /// <summary>EffortLevel（off/low/medium/high/max）→ Responses reasoning.effort。</summary>
        private static string MapEffortLevel(string effort)
        {
            if (string.IsNullOrEmpty(effort)) return null;
            switch (effort.ToLowerInvariant())
            {
                case "off": return "none"; // GPT-5.1+ 支持 none 彻底禁思考
                case "low": return "low";
                case "medium": return "medium";
                case "high": return "high";
                case "max": return "high"; // Responses 无 max，映射到 high
                default: return null;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            if (serviceType == typeof(MEAI.ChatClientMetadata))
            {
                return new MEAI.ChatClientMetadata(
                    providerName: "openai-responses",
                    providerUri: new Uri(_config.BaseUrl ?? "https://api.openai.com/v1"),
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

        private static string BuildResponsesUrl(string baseUrl)
        {
            if (baseUrl.EndsWith("/responses", StringComparison.OrdinalIgnoreCase))
                return baseUrl;
            if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                return baseUrl + "/responses";
            return baseUrl + "/responses";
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

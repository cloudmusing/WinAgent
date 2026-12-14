using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Llm
{
    /// <summary>
    /// WinAgent 内部类型与 Microsoft.Extensions.AI (MEAI) 类型之间的双向映射。
    ///
    /// 关键设计决策（审阅第 2.3 点）：
    ///   - 流式增量映射不做——由 StreamingState 累积 arguments string，不经 IDictionary 中转。
    ///   - FunctionCall.Arguments 保留原始 JSON string，不从 IDictionary 重建（避免丢失格式）。
    ///   - 只有最终 ChatResponse 和 StreamEvent→ChatResponseUpdate 做一次性映射。
    /// </summary>
    internal static class MeaiMapper
    {
        // 控制事件协议键：ChatResponseUpdate.AdditionalProperties 携带，流层向 AgentLoop
        // 发信号（retry=本轮半截内容作废重发，Pi 引擎流中断重试复用同款协议）。
        internal const string ControlEventKey = "winagent_control_event";
        internal const string ControlErrorKey = "winagent_control_error";

        // 工具参数序列化必须用宽松编码器：默认 JavaScriptEncoder 会把所有非 ASCII
        // 字符转义成 \uXXXX（如"填"→\u586B），该字符串直接进工具卡参数块显示，
        // 历史上由此导致卡片里满屏 \uXXXX。语义上转义对 LLM 无害（JSON 等价），
        // 但显示层没有反转义，故从源头保持 CJK 原文（与 ChatPane.BlocksJsonOptions 同款）。
        private static readonly JsonSerializerOptions ArgsJsonOptions = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        // ── WinAgent → MEAI（请求方向）──

        /// <summary>
        /// 把 WinAgent ChatMessage 列表转为 MEAI ChatMessage 列表。
        /// 用于通过 IChatClient 发送请求。
        /// </summary>
        public static List<MEAI.ChatMessage> ToMeaiMessages(IEnumerable<ChatMessage> messages)
        {
            var result = new List<MEAI.ChatMessage>();
            foreach (var msg in messages)
            {
                var role = RoleToMeai(msg.Role);

                // tool 角色消息（工具结果）：用 FunctionResultContent 携带 CallId + 结果
                // 普通文本角色：Content 作为 TextContent
                MEAI.ChatMessage meaiMsg;
                if (role == MEAI.ChatRole.Tool && !string.IsNullOrEmpty(msg.ToolCallId))
                {
                    // 不使用 string 构造函数，避免额外生成一个空 TextContent。
                    // Anthropic 会拒绝 tool_result 前的空 text block。
                    meaiMsg = new MEAI.ChatMessage(
                        MEAI.ChatRole.Tool,
                        new List<MEAI.AIContent>());
                    meaiMsg.Contents.Add(new MEAI.FunctionResultContent(msg.ToolCallId, msg.Content ?? ""));
                }
                else
                {
                    meaiMsg = new MEAI.ChatMessage(role, msg.Content ?? "");
                }

                // 图片附件（2026-10-05 多模态）：Images → MEAI UriContent（data: URI + mediaType；
                // MEAI 10.x GA 无 ImageContent，图片输入以 data URI 的 UriContent 承载），
                // 由各 IChatClient 实现转成自家请求格式（OpenAI image_url / Anthropic image 块）。
                if (msg.Images != null && msg.Images.Count > 0)
                {
                    foreach (var img in msg.Images)
                    {
                        try
                        {
                            string mime = string.IsNullOrEmpty(img.MimeType) ? "image/png" : img.MimeType;
                            meaiMsg.Contents.Add(new MEAI.UriContent(
                                new Uri("data:" + mime + ";base64," + (img.Base64 ?? "")), mime));
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Warn($"[MeaiMapper] 图片部分损坏已跳过: {ex.Message}");
                        }
                    }
                }

                // reasoning_content → TextReasoningContent
                if (!string.IsNullOrEmpty(msg.ReasoningContent))
                    meaiMsg.Contents.Add(new MEAI.TextReasoningContent(msg.ReasoningContent));

                // tool_calls → FunctionCallContent
                // arguments 是 JSON string，FunctionCallContent 要求 IDictionary。
                // 用 ParseArgumentsToDict 转换；FromMeaiMessages 会序列化回 string。
                if (msg.ToolCalls != null)
                {
                    foreach (var tc in msg.ToolCalls)
                    {
                        meaiMsg.Contents.Add(new MEAI.FunctionCallContent(
                            tc.Id,
                            tc.Function?.Name,
                            ParseArgumentsToDict(tc.Function?.Arguments)));
                    }
                }

                result.Add(meaiMsg);
            }
            return result;
        }

        /// <summary>
        /// 从 MEAI messages 构建 WinAgent ChatRequest（OpenAiCompatibleChatClient 内部用）。
        /// </summary>
        public static ChatRequest FromMeaiMessages(IEnumerable<MEAI.ChatMessage> messages, ModelConfig config)
        {
            var result = new List<ChatMessage>();
            foreach (var msg in messages)
            {
                var eaMsg = new ChatMessage { Role = RoleFromMeai(msg.Role) };

                var textParts = new List<string>();
                var reasoningParts = new List<string>();
                var toolCalls = new List<ToolCall>();
                List<ImagePart> imageParts = null;

                string toolCallId = null;
                foreach (var content in msg.Contents)
                {
                    switch (content)
                    {
                        case MEAI.TextContent tc:
                            textParts.Add(tc.Text);
                            break;
                        case MEAI.TextReasoningContent trc:
                            reasoningParts.Add(trc.Text);
                            break;
                        case MEAI.UriContent uc:
                            // 图片输入（data: URI 的 UriContent）→ WinAgent ImagePart
                            //（OpenAiClient 发送前把 content 改写为 vision 数组）。
                            if (imageParts == null) imageParts = new List<ImagePart>();
                            var parsed = ParseDataUriImage(uc);
                            if (parsed != null) imageParts.Add(parsed);
                            break;
                        case MEAI.FunctionCallContent fcc:
                            toolCalls.Add(new ToolCall
                            {
                                Id = fcc.CallId,
                                Function = new FunctionCall
                                {
                                    Name = fcc.Name,
                                    // 从 IDictionary 序列化回 JSON string
                                    Arguments = fcc.Arguments != null
                                        ? JsonSerializer.Serialize(fcc.Arguments, ArgsJsonOptions)
                                        : ""
                                }
                            });
                            break;
                        case MEAI.FunctionResultContent frc:
                            // tool 结果：提取 CallId + 结果文本
                            toolCallId = frc.CallId;
                            textParts.Add(frc.Result?.ToString() ?? "");
                            break;
                    }
                }

                eaMsg.Content = textParts.Count > 0 ? string.Join("", textParts) : "";
                if (reasoningParts.Count > 0)
                    eaMsg.ReasoningContent = string.Join("", reasoningParts);
                if (toolCalls.Count > 0)
                    eaMsg.ToolCalls = toolCalls;
                if (toolCallId != null)
                    eaMsg.ToolCallId = toolCallId;
                if (imageParts != null && imageParts.Count > 0)
                    eaMsg.Images = imageParts;

                result.Add(eaMsg);
            }

            return new ChatRequest { Messages = result };
        }

        /// <summary>UriContent(data: URI, image/*) → ImagePart；非 data: 图片 URI 或解析失败返回 null。
        /// base64 字符（+ / =）在 System.Uri 规范化下原样保留，无解码损耗。
        /// internal：PiAiMapper 的 user 消息映射复用同一解析口径。</summary>
        internal static ImagePart ParseDataUriImage(MEAI.UriContent uc)
        {
            try
            {
                var uri = uc?.Uri?.AbsoluteUri;
                if (string.IsNullOrEmpty(uri) || !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
                int comma = uri.IndexOf(',');
                if (comma < 0) return null;
                var header = uri.Substring(5, comma - 5);   // 形如 "image/png;base64"
                if (header.IndexOf("base64", StringComparison.OrdinalIgnoreCase) < 0) return null;
                var mime = header;
                int semi = mime.IndexOf(';');
                if (semi >= 0) mime = mime.Substring(0, semi);
                if (!mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
                return new ImagePart { MimeType = mime, Base64 = uri.Substring(comma + 1) };
            }
            catch { return null; }
        }

        /// <summary>
        /// 把 WinAgent 的 ChatRequest（tools/temperature/thinking 等）映射为 MEAI ChatOptions。
        /// AgentLoop 通过 IChatClient 发请求时用。OpenAiCompatibleChatClient 内部会从 ChatOptions
        /// 还原回 ChatRequest 再交给 OpenAiClient；AnthropicChatClient 直接消费 ChatOptions。
        /// </summary>
        public static MEAI.ChatOptions ToMeaiOptions(
            ChatRequest request,
            ModelConfig config,
            List<ToolDefinition> tools,
            string sessionId = null)
        {
            var options = new MEAI.ChatOptions();
            // 确保 AdditionalProperties 非 null（MEAI 某些版本默认 null）
            if (options.AdditionalProperties == null)
                options.AdditionalProperties = new MEAI.AdditionalPropertiesDictionary();

            // Temperature：非推理模型才设（推理模型设 temperature 会被部分 API 拒绝）
            if (request.Temperature.HasValue)
                options.Temperature = (float?)request.Temperature.Value;
            else if (config != null && config.Temperature > 0
                     && !ProviderAdapter.IsReasoningModel(config?.ModelId))
                options.Temperature = (float?)config.Temperature;

            // MaxOutputTokens：动态预算（两引擎共用，2026-09-13 生产实锤：legacy 路径被
            // 思考吃满输出预算后 length 截断——动态化最初只做在 Pi 侧，中转端点钳制
            // max_tokens 到内部上限时 legacy 无保护）。推导表见 PiAiMapper.ResolveDynamicMaxTokens。
            options.MaxOutputTokens = (int)PiAi.PiAiMapper.ResolveDynamicMaxTokens(config);

            // NOTE: thinking / reasoning_effort 不在此注入。
            // OpenAI 兼容路径由 OpenAiClient.StreamCompletion → ProviderAdapter.PrepareRequest →
            // ReasoningResolverFactory.Create(config).Apply(req, effortLevel, config) 全权负责，
            // 包括 thinking 字段和 DeepSeek 的 reasoning_content 历史回填。
            // 在这里用 tempReq 注入会丢失 reasoning_content 回填副作用（tempReq.Messages 为空）。

            // Tools：WinAgent 的工具是 schema-based（模型返回 tool_call，由 ToolDispatcher 反射执行），
            // 不是 MEAI 假设的可执行 .NET 函数（AITool/AIFunction）。因此不走 ChatOptions.Tools，
            // 而是把原始 ToolDefinition 列表放进 AdditionalProperties，由各 ChatClient 实现各自还原。
            // OpenAiCompatibleChatClient 从 AdditionalProperties["winagent_tools"] 还原到 ChatRequest.Tools。
            // Anthropic SDK 的 IChatClient 通过 ChatOptions.Tools 接收——Anthropic 路径另行处理（见 AnthropicChatClient）。
            // 会话 id（2026-12-14 OpenCode Go 400 MissingSessionID）：OpenCode 端点要求每个对话
            // 带稳定的 x-opencode-session 头才能被高效路由；PiAiCs 仅在调用方给了 SessionId 时
            // 才注入该头。宿主把会话 id 经此键透传，PiAiMapper 落到 PiSimpleStreamOptions.SessionId。
            // 其他域的客户端不读此键，零影响。
            if (!string.IsNullOrEmpty(sessionId))
                options.AdditionalProperties["winagent_session_id"] = sessionId;

            if (tools != null && tools.Count > 0)
            {
                options.AdditionalProperties["winagent_tools"] = tools;

                // 插件通道（Phase 1 蓝图 §7，评审 P0 缺口修复）：同时填充 MEAI 原生 ChatOptions.Tools
                //（AIFunctionDeclaration 声明式 schema 表示）。内置五客户端均不读 Options.Tools（零回归），
                // 插件只认原生表示——消除"宿主类型跨界转型静默失败 = 工具被丢弃"。映射见 PluginToolMapper。
                options.Tools = PluginToolMapper.ToNativeTools(tools);
            }

            // 原生 Anthropic 客户端不会经过 ProviderAdapter.PrepareRequest，必须在这里
            // 携带扩展思考配置。OpenAI 兼容路径仍由 PrepareRequest 负责，避免重复注入。
            if (config != null
                && string.Equals(config.Protocol, "anthropic", StringComparison.OrdinalIgnoreCase))
            {
                var reasoningRequest = new ChatRequest { Messages = request.Messages };
                Reasoning.ReasoningResolverFactory.Create(config)
                    .Apply(reasoningRequest, config.EffortLevel, config);
                if (reasoningRequest.Thinking != null)
                    options.AdditionalProperties["thinking"] = reasoningRequest.Thinking;
                if (!string.IsNullOrEmpty(reasoningRequest.ReasoningEffort))
                    options.AdditionalProperties["reasoning_effort"] = reasoningRequest.ReasoningEffort;
            }

            return options;
        }

        /// <summary>
        /// 把 tool arguments JSON string 解析为 IDictionary（MEAI FunctionCallContent 要求 IDictionary）。
        /// OpenAiCompatibleChatClient 和 AnthropicMessagesClient 共用。
        /// </summary>
        public static IDictionary<string, object?> ParseArgumentsToDict(string json)
        {
            var result = new Dictionary<string, object?>();
            if (string.IsNullOrEmpty(json)) return result;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        result[prop.Name] = JsonElementToObject(prop.Value);
                }
            }
            catch { /* 空对象兜底 */ }
            return result;
        }

        private static object? JsonElementToObject(System.Text.Json.JsonElement el)
        {
            switch (el.ValueKind)
            {
                case System.Text.Json.JsonValueKind.String: return el.GetString();
                case System.Text.Json.JsonValueKind.Number: return el.TryGetInt64(out var l) ? l : (object)el.GetDouble();
                case System.Text.Json.JsonValueKind.True: return true;
                case System.Text.Json.JsonValueKind.False: return false;
                case System.Text.Json.JsonValueKind.Null: return null;
                case System.Text.Json.JsonValueKind.Object:
                    var obj = new Dictionary<string, object?>();
                    foreach (var prop in el.EnumerateObject())
                        obj[prop.Name] = JsonElementToObject(prop.Value);
                    return obj;
                case System.Text.Json.JsonValueKind.Array:
                    var array = new List<object?>();
                    foreach (var item in el.EnumerateArray())
                        array.Add(JsonElementToObject(item));
                    return array;
                default: return null;
            }
        }

        /// <summary>
        /// 从 MEAI ChatResponseUpdate 映射回 WinAgent StreamEvent。
        /// AgentLoop 枚举 IChatClient 流式输出时用——让现有 evt 处理逻辑（batcher/retry）零改动。
        /// </summary>
        public static List<StreamEvent> FromMeaiUpdate(MEAI.ChatResponseUpdate update)
        {
            var events = new List<StreamEvent>();

            if (TryGetControlEvent(update, out var controlEvent))
            {
                events.Add(controlEvent);
                return events;
            }

            Usage usage = null;

            if (update?.Contents != null)
            {
                foreach (var content in update.Contents)
                {
                    switch (content)
                    {
                        case MEAI.TextContent tc:
                            if (!string.IsNullOrEmpty(tc.Text))
                            {
                                events.Add(new StreamEvent
                                {
                                    Type = StreamEventType.TextDelta,
                                    Text = tc.Text
                                });
                            }
                            break;
                        case MEAI.TextReasoningContent trc:
                            if (!string.IsNullOrEmpty(trc.Text))
                            {
                                events.Add(new StreamEvent
                                {
                                    Type = StreamEventType.ReasoningDelta,
                                    ReasoningDelta = trc.Text
                                });
                            }
                            break;
                        case MEAI.UsageContent uc:
                            usage = new Usage
                            {
                                PromptTokens = (int)(uc.Details.InputTokenCount ?? 0),
                                CompletionTokens = (int)(uc.Details.OutputTokenCount ?? 0),
                                TotalTokens = (int)(uc.Details.TotalTokenCount ?? 0)
                            };
                            break;
                    }
                }
            }

            if (usage != null || update?.FinishReason != null || events.Count == 0)
            {
                events.Add(new StreamEvent
                {
                    Type = StreamEventType.Done,
                    Usage = usage,
                    FinishReason = update?.FinishReason?.Value
                });
            }

            return events;
        }

        /// <summary>
        /// 把 MEAI ChatResponse（流式聚合后的完整响应）映射回 WinAgent ChatResponse。
        /// AgentLoop 走 IChatClient 后，用它重建 response 以复用现有的 Usage/Message/Choice 处理逻辑。
        /// </summary>
        public static ChatResponse FromMeaiResponse(MEAI.ChatResponse resp)
        {
            var message = new ChatMessage { Role = "assistant" };

            var textParts = new List<string>();
            var reasoningParts = new List<string>();
            var toolCalls = new List<ToolCall>();
            Usage usage = null;

            if (resp?.Messages != null)
            {
                foreach (var msg in resp.Messages)
                {
                    foreach (var content in msg.Contents)
                    {
                        switch (content)
                        {
                            case MEAI.TextContent tc:
                                textParts.Add(tc.Text);
                                break;
                            case MEAI.TextReasoningContent trc:
                                reasoningParts.Add(trc.Text);
                                break;
                            case MEAI.FunctionCallContent fcc:
                                toolCalls.Add(new ToolCall
                                {
                                    Id = fcc.CallId,
                                    Function = new FunctionCall
                                    {
                                        Name = fcc.Name,
                                        Arguments = fcc.Arguments != null
                                            ? JsonSerializer.Serialize(fcc.Arguments, ArgsJsonOptions)
                                            : ""
                                    }
                                });
                                break;
                            case MEAI.UsageContent uc:
                                usage = new Usage
                                {
                                    PromptTokens = (int)(uc.Details.InputTokenCount ?? 0),
                                    CompletionTokens = (int)(uc.Details.OutputTokenCount ?? 0),
                                    TotalTokens = (int)(uc.Details.TotalTokenCount ?? 0),
                                    PromptCacheHitTokens = (int)(uc.Details.CachedInputTokenCount ?? 0),
                                    ReasoningTokens = (int)(uc.Details.ReasoningTokenCount ?? 0)
                                };
                                break;
                        }
                    }
                }
            }

            message.Content = textParts.Count > 0 ? string.Join("", textParts) : "";
            if (reasoningParts.Count > 0)
                message.ReasoningContent = string.Join("", reasoningParts);
            if (toolCalls.Count > 0)
                message.ToolCalls = toolCalls;

            // ToChatResponse 把 UsageContent 聚合进 resp.Usage 属性（不留在 Messages 里），
            // 仅扫 Messages 会漏——AgentLoop 拿到的 response.Usage 一直为 null，
            // CalibrateFromUsage/RecordInputTokens 从未收到过真实 token 数（存量 bug，
            // 由 UsageExtensionTests.MeaiMapper_PassesThroughCacheAndReasoningTokens 暴露）。
            if (usage == null && resp?.Usage != null)
            {
                usage = new Usage
                {
                    PromptTokens = (int)(resp.Usage.InputTokenCount ?? 0),
                    CompletionTokens = (int)(resp.Usage.OutputTokenCount ?? 0),
                    TotalTokens = (int)(resp.Usage.TotalTokenCount ?? 0),
                    PromptCacheHitTokens = (int)(resp.Usage.CachedInputTokenCount ?? 0),
                    ReasoningTokens = (int)(resp.Usage.ReasoningTokenCount ?? 0)
                };
            }

            var finishReason = resp?.FinishReason != null ? resp.FinishReason.Value.ToString() : "stop";

            return new ChatResponse
            {
                Choices = { new Choice { Message = message, FinishReason = finishReason } },
                Usage = usage
            };
        }


        // ── StreamEvent → ChatResponseUpdate（OpenAiCompatibleChatClient 内部用）──

        /// <summary>
        /// 把 WinAgent 的 StreamEvent 映射为 MEAI 的 ChatResponseUpdate。
        /// 用于 OpenAiCompatibleChatClient 把现有 SSE 回调转成 IAsyncEnumerable。
        /// </summary>
        public static bool TryMapEvent(StreamEvent evt, out MEAI.ChatResponseUpdate update)
        {
            update = new MEAI.ChatResponseUpdate();

            switch (evt.Type)
            {
                case StreamEventType.TextDelta:
                    if (!string.IsNullOrEmpty(evt.Text))
                    {
                        update.Contents.Add(new MEAI.TextContent(evt.Text));
                        return true;
                    }
                    return false;

                case StreamEventType.ReasoningDelta:
                    if (!string.IsNullOrEmpty(evt.ReasoningDelta))
                    {
                        update.Contents.Add(new MEAI.TextReasoningContent(evt.ReasoningDelta));
                        return true;
                    }
                    return false;

                case StreamEventType.Done:
                    if (!string.IsNullOrEmpty(evt.FinishReason))
                        update.FinishReason = new MEAI.ChatFinishReason(evt.FinishReason);
                    if (evt.Usage != null)
                        update.Contents.Add(new MEAI.UsageContent(new MEAI.UsageDetails
                        {
                            InputTokenCount = evt.Usage.PromptTokens,
                            OutputTokenCount = evt.Usage.CompletionTokens,
                            TotalTokenCount = evt.Usage.TotalTokens,
                            CachedInputTokenCount = evt.Usage.PromptCacheHitTokens,
                            ReasoningTokenCount = evt.Usage.ReasoningTokens
                        }));
                    return true;

                case StreamEventType.Retry:
                    update.AdditionalProperties = new MEAI.AdditionalPropertiesDictionary
                    {
                        [ControlEventKey] = "retry"
                    };
                    return true;

                case StreamEventType.Error:
                    update.AdditionalProperties = new MEAI.AdditionalPropertiesDictionary
                    {
                        [ControlEventKey] = "error",
                        [ControlErrorKey] = evt.Error ?? ""
                    };
                    return true;

                default:
                    return false;
            }
        }

        public static bool IsControlUpdate(MEAI.ChatResponseUpdate update)
        {
            return update?.AdditionalProperties != null
                && update.AdditionalProperties.ContainsKey(ControlEventKey);
        }

        private static bool TryGetControlEvent(MEAI.ChatResponseUpdate update, out StreamEvent evt)
        {
            evt = null;
            if (update?.AdditionalProperties == null
                || !update.AdditionalProperties.TryGetValue(ControlEventKey, out var kindObj))
                return false;

            var kind = kindObj?.ToString();
            if (kind == "retry")
            {
                evt = new StreamEvent { Type = StreamEventType.Retry };
                return true;
            }

            if (kind == "error")
            {
                update.AdditionalProperties.TryGetValue(ControlErrorKey, out var errorObj);
                evt = new StreamEvent
                {
                    Type = StreamEventType.Error,
                    Error = errorObj?.ToString() ?? ""
                };
                return true;
            }

            return false;
        }

        // ── Role 映射 ──

        private static MEAI.ChatRole RoleToMeai(string role)
        {
            switch (role)
            {
                case "system": return MEAI.ChatRole.System;
                case "user": return MEAI.ChatRole.User;
                case "assistant": return MEAI.ChatRole.Assistant;
                case "tool": return MEAI.ChatRole.Tool;
                default: return new MEAI.ChatRole(role);
            }
        }

        private static string RoleFromMeai(MEAI.ChatRole role)
        {
            if (role == MEAI.ChatRole.System) return "system";
            if (role == MEAI.ChatRole.User) return "user";
            if (role == MEAI.ChatRole.Assistant) return "assistant";
            if (role == MEAI.ChatRole.Tool) return "tool";
            return role.Value;
        }
    }
}

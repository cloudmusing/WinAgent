using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using PiAi.Types;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Llm.PiAi
{
    /// <summary>
    /// MEAI 类型与 PiAiCs 类型之间的双向映射（PiAiCs 集成阶段 B2）。
    /// 语义与注释参照现有 MeaiMapper.cs：工具参数保留 JSON 语义、CJK 不转义
    /// （PiAiCs 的全局 JsonOptions 同为 UnsafeRelaxedJsonEscaping，两侧约定一致）。
    ///
    /// 请求方向：MEAI ChatMessage/ChatOptions/ToolDefinition → PiContext/PiSimpleStreamOptions/PiTool。
    /// 回程方向：PiStreamEvent 的负载 → MEAI ChatResponseUpdate 内容块。
    /// </summary>
    internal static class PiAiMapper
    {
        // 与 MeaiMapper.ArgsJsonOptions 同款：CJK 原文不转 \uXXXX（显示层无反转义，从源头保持原文）
        private static readonly JsonSerializerOptions NodeJsonOptions = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private const string ToolsKey = "winagent_tools";

        // ── 请求方向：MEAI messages + tools → PiContext ──

        /// <summary>
        /// MEAI 消息列表转 PiContext。system 角色消息（防御：AgentLoop 正常走 SystemPrompt，
        /// 不发 system 消息）并入 SystemPrompt；assistant 的文本/思考/工具调用保序转 content blocks；
        /// tool 结果按 CallId 关联出工具名（MEAI FunctionResultContent 不带名字，
        /// PiToolResultMessage.ToolName 在 RequiresToolResultName 的端点上是必需字段）。
        /// </summary>
        public static PiContext ToPiContext(IEnumerable<MEAI.ChatMessage> messages, List<ToolDefinition> tools)
        {
            var systemParts = new List<string>();
            var piMessages = new List<PiMessage>();

            // 预扫 assistant 工具调用，建 CallId → 工具名映射（tool 结果回填 ToolName 用）
            var callNames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var msg in messages)
            {
                if (msg.Role != MEAI.ChatRole.Assistant) continue;
                foreach (var content in msg.Contents)
                {
                    if (content is MEAI.FunctionCallContent fcc
                        && !string.IsNullOrEmpty(fcc.CallId)
                        && !string.IsNullOrEmpty(fcc.Name))
                    {
                        callNames[fcc.CallId] = fcc.Name;
                    }
                }
            }

            foreach (var msg in messages)
            {
                switch (msg.Role.Value)
                {
                    case "system":
                        foreach (var content in msg.Contents)
                            if (content is MEAI.TextContent tc && !string.IsNullOrEmpty(tc.Text))
                                systemParts.Add(tc.Text);
                        break;

                    case "assistant":
                        piMessages.Add(ToPiAssistantMessage(msg));
                        break;

                    case "tool":
                        // 一条 tool 消息可能携带多个 FunctionResultContent（并行调用结果聚合），
                        // PiToolResultMessage 一条一个调用，逐个展开。
                        foreach (var content in msg.Contents)
                        {
                            if (content is MEAI.FunctionResultContent frc)
                            {
                                piMessages.Add(new PiToolResultMessage(
                                    frc.CallId ?? "",
                                    callNames.TryGetValue(frc.CallId ?? "", out var name) ? name : "",
                                    frc.Result?.ToString() ?? ""));
                            }
                        }
                        break;

                    default:
                        // user 及未知角色按用户消息处理（多 TextContent 拼接）。
                        // 图片（2026-10-05 多模态）：MEAI UriContent(data: URI) → Pi ImageContent 块，
                        // Pi 引擎 openai-completions 层会序列化为 image_url vision 数组
                        // （此前 UriContent 在此被丢弃——图片粘贴只留标记行文本，模型收不到像素）。
                        var text = new List<string>();
                        List<ContentBlock> imageBlocks = null;
                        foreach (var content in msg.Contents)
                        {
                            if (content is MEAI.TextContent tc && !string.IsNullOrEmpty(tc.Text))
                                text.Add(tc.Text);
                            else if (content is MEAI.UriContent uc)
                            {
                                var img = MeaiMapper.ParseDataUriImage(uc);
                                if (img != null)
                                {
                                    if (imageBlocks == null) imageBlocks = new List<ContentBlock>();
                                    imageBlocks.Add(new ImageContent { Data = img.Base64, MimeType = img.MimeType });
                                }
                            }
                        }
                        if (imageBlocks != null)
                        {
                            var blocks = new List<ContentBlock>();
                            var joined = string.Join("", text);
                            if (joined.Length > 0) blocks.Add(new TextContent { Text = joined });
                            blocks.AddRange(imageBlocks);
                            piMessages.Add(new PiUserMessage(new MessageContent(blocks)));
                        }
                        else
                        {
                            piMessages.Add(new PiUserMessage(string.Join("", text)));
                        }
                        break;
                }
            }

            return new PiContext
            {
                SystemPrompt = systemParts.Count > 0 ? string.Join("\n\n", systemParts) : null,
                Messages = piMessages,
                Tools = ToPiTools(tools),
            };
        }

        /// <summary>assistant 消息：Contents 保序映射——文本→TextContent、推理→ThinkingContent、工具调用→ToolCallBlock。</summary>
        private static PiAssistantMessage ToPiAssistantMessage(MEAI.ChatMessage msg)
        {
            var blocks = new List<ContentBlock>();
            foreach (var content in msg.Contents)
            {
                switch (content)
                {
                    case MEAI.TextContent tc:
                        if (!string.IsNullOrEmpty(tc.Text))
                            blocks.Add(new TextContent { Text = tc.Text });
                        break;
                    case MEAI.TextReasoningContent trc:
                        if (!string.IsNullOrEmpty(trc.Text))
                            blocks.Add(new ThinkingContent { Thinking = trc.Text });
                        break;
                    case MEAI.FunctionCallContent fcc:
                        blocks.Add(new ToolCallBlock(
                            fcc.CallId ?? "",
                            fcc.Name ?? "",
                            ToJsonObject(fcc.Arguments)));
                        break;
                }
            }
            return new PiAssistantMessage { Content = blocks };
        }

        /// <summary>WinAgent 工具定义 → PiTool。Parameters 本就是 JSON schema（匿名对象/字典），序列化为 JsonNode。</summary>
        public static List<PiTool>? ToPiTools(List<ToolDefinition> tools)
        {
            if (tools == null || tools.Count == 0) return null;
            var result = new List<PiTool>(tools.Count);
            foreach (var t in tools)
            {
                var fd = t?.Function;
                if (fd == null || string.IsNullOrEmpty(fd.Name)) continue;
                result.Add(new PiTool(
                    fd.Name,
                    fd.Description ?? "",
                    ToJsonNode(fd.Parameters) ?? new JsonObject()));
            }
            return result;
        }

        /// <summary>MEAI ChatOptions（AgentLoop 经 MeaiMapper.ToMeaiOptions 打包）→ PiSimpleStreamOptions。</summary>
        public static PiSimpleStreamOptions ToSimpleOptions(
            MEAI.ChatOptions? options,
            ModelConfig config,
            System.Threading.CancellationToken ct)
        {
            var pi = new PiSimpleStreamOptions
            {
                ApiKey = config?.ApiKey,
                Signal = ct,
                // HTTP 级重试（瞬态网络错误/5xx/429+retry-after）。生产事故校准（2026-09-11
                // app.log 两例「发送请求时出错」：智谱 CDN 掐 keep-alive 空闲连接，2 次重试
                // 用尽仍失败）：对齐老客户端 StreamPreCommitMaxRetries=6 的实战值。
                // 老客户端的 StreamRobustness 看门狗/双重试不接入（语义不同但目标一致）。
                MaxRetries = 6,
                TimeoutMs = 600_000,
                // 输出预算动态化（用户定稿 2026-09-13：不要求用户手配 max_tokens）——
                // 思考档位决定思考预算，思考与正文共享 max_tokens，故按档位推导下限。
                MaxTokens = ResolveDynamicMaxTokens(config),
            };

            if (options != null)
            {
                if (options.Temperature.HasValue) pi.Temperature = options.Temperature.Value;

                // ToolMode → ToolChoice（PiAiCs："auto"/"none"；MEAI 10.x 的 ChatToolMode 只有 Auto/None）
                if (options.ToolMode == MEAI.ChatToolMode.None) pi.ToolChoice = "none";

                // 会话 id（MeaiMapper 打包）→ PiAiCs SessionId：opencode.ai 域由 ApiShared 注入
                // x-opencode-session（缺头即 400 MissingSessionID）；其他域只作 prompt cache 亲和键。
                if (options.AdditionalProperties != null
                    && options.AdditionalProperties.TryGetValue("winagent_session_id", out var sessionIdObj)
                    && sessionIdObj is string sessionId
                    && !string.IsNullOrEmpty(sessionId))
                {
                    pi.SessionId = sessionId;
                }
            }

            // 思考档位透传：WinAgent EffortLevel ∈ off/low/medium/high/max(±minimal)，
            // 与 PiAiCs Reasoning 值域同构；max 由 PiAiCs ClampReasoning 收到 high，
            // 与老 OpenAiReasoningResolver 的 max→high 行为一致。off→禁思考参数由
            // 各协议 ThinkingFormat 接管（thinking.disabled / enable_thinking=false 等）。
            pi.Reasoning = string.IsNullOrEmpty(config?.EffortLevel) ? null : config.EffortLevel;

            return pi;
        }

        /// <summary>
        /// 动态输出预算（Pi 路径私有，legacy 零影响）：思考型模型思考与回答共享 max_tokens，
        /// 档位越高思考越长——按 PiAiCs 的档位预算表（DefaultThinkingBudgets：
        /// minimal 1024 / low 2048 / medium 8192 / high·max 16384）+ 正文预留 16384
        /// 推导下限；config.MaxTokens 作为下限参与（用户配更大值则尊重，如 DeepSeek 128K）。
        /// 最终值由 PiAiCs ClampMaxTokensToContext 再钳到「窗口剩余 - 安全余量」内。
        /// 背景（2026-09-13 生产事故）：config 8192 + effort=max，思考吃满后正文零输出，
        /// finish=length 且无工具调用被静默完成。
        /// 注意：上层 options.MaxOutputTokens 不参与——AgentLoop 链路上它总是
        /// config.MaxTokens 的复制值（MeaiMapper.ToMeaiOptions 无条件填充），无独立语义。
        /// </summary>
        public static long ResolveDynamicMaxTokens(ModelConfig config)
        {
            long configMax = config?.MaxTokens > 0 ? config.MaxTokens : 0;
            var effort = config?.EffortLevel;

            long bodyReserve = 16384; // 正文预留：工具调用 JSON / 长代码场景
            long budget = effort switch
            {
                "minimal" => 1024,
                "low" => 2048,
                "medium" => 8192,
                null => 0,
                "" => 0,
                "off" => 0,
                _ => 16384, // high / max / xhigh
            };

            long floor = budget > 0 ? budget + bodyReserve : 16384;
            long value = Math.Max(configMax, floor);

            // 目录能力顶（2026-09-15 修复：用户实测 65K 输出能力的模型被档位公式 32K 假顶截断——
            // max_tokens 是请求里我们填的上限而非模型自动用满的能力，档位公式只给下限）。
            // 目录收录(limit.output>0)时抬到能力顶——max_tokens 是上限不是目标，抬高不增加正常
            // 完成的成本；封顶 64K：384K 级能力照搬只会喂饱失控输出（失控由截断降档重试兜底）。
            // 仅抬高、绝不压低（用户显式配更大值仍尊重，超窗口由 ClampMaxTokensToContext 钳）；
            // 目录未收录/未就绪维持档位公式（现状）。
            if (ModelsDevCatalog.TryGetModel(config?.ModelId, out var m) && m.Output > 0)
            {
                long capability = Math.Min(m.Output, 65536L);
                if (value < capability) value = capability;
            }
            return value;
        }

        // ── 回程方向：PiAiCs 负载 → MEAI 内容块 ──

        /// <summary>ToolCallBlock.Arguments(JsonObject) → MEAI FunctionCallContent 要求的 IDictionary。
        /// 经 JSON 字符串走 MeaiMapper.ParseArgumentsToDict，与老客户端的参数字典语义完全一致。
        /// 入参 JsonObject 来自 JsonRepair 对流式文本的修复产物，可能含重复键——STJ 8+ JsonObject
        /// 惰性字典：解析不报错，Count/索引器首次物化时抛 ArgumentException（2026-10-06 客户机
        /// 3 次整轮崩溃实锤，炸点即原 args.Count 短路）。因此禁止直接触 Count，序列化走节点列表
        /// （ToJsonString 对重复键不抛、双键保留），重复键由 JsonDocument 消化为 last-wins。</summary>
        public static IDictionary<string, object?> ToArgumentsDict(JsonObject args)
        {
            if (args == null) return new Dictionary<string, object?>();
            try
            {
                var json = args.ToJsonString(NodeJsonOptions);
                var dict = MeaiMapper.ParseArgumentsToDict(json);
                WarnIfDuplicateTopLevelKeys(json, dict);
                return dict;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                // 兜底：物化/序列化异常不允许杀死整轮。降级为哨兵参数——键名不属于任何注册
                // 工具，必然命中 Missing parameter 校验迫使模型重发（空字典会让零参/全默认
                // 参数工具如 git_status 以默认参数真实执行，模型误以为意图达成而不重发）。
                AppLogger.Warn($"[PiAi] ToArgumentsDict 容错降级为哨兵参数: {ex.GetType().Name}: {ex.Message}");
                return CreateSentinelArguments();
            }
        }

        /// <summary>降级哨兵参数（新字典实例，防共享可变状态）：见 ToArgumentsDict catch 说明。</summary>
        internal static IDictionary<string, object?> CreateSentinelArguments() =>
            new Dictionary<string, object?> { ["__args_unparsed"] = true };

        /// <summary>顶层重复键观测（2026-10-06 缺陷 A 溯源）：文本键数 ≠ 字典键数即命中。
        /// 只留痕不影响语义（last-wins 已消化），下次复发可凭日志直接定位模型/网关侧注入。</summary>
        private static void WarnIfDuplicateTopLevelKeys(string json, IDictionary<string, object?> parsed)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                var names = new List<string>();
                foreach (var prop in doc.RootElement.EnumerateObject()) names.Add(prop.Name);
                if (names.Count == parsed.Count) return;
                var dups = new List<string>();
                var seen = new HashSet<string>();
                foreach (var n in names)
                {
                    if (!seen.Add(n) && !dups.Contains(n)) dups.Add(n);
                }
                var preview = json.Length > 200 ? json.Substring(0, 200) + "…" : json;
                AppLogger.Warn($"[PiAi] tool call 参数含重复键（last-wins 已消化）: {string.Join(",", dups)}; 原文: {preview}");
            }
            catch { /* 观测点不允许影响主流程 */ }
        }

        /// <summary>StopReason → OpenAI 风格 finish_reason 字符串（AgentLoop 按 "length" 判截断、
        /// FromMeaiResponse 直接 ToString 透传，值域对齐老客户端：stop/length/tool_calls）。</summary>
        public static string ToFinishReason(StopReason reason)
        {
            switch (reason)
            {
                case StopReason.Stop: return "stop";
                case StopReason.Length: return "length";
                case StopReason.ToolUse: return "tool_calls";
                case StopReason.Deferred: return "stop";
                case StopReason.Error: return "error";
                case StopReason.Aborted: return "aborted";
                default: return null;
            }
        }

        /// <summary>
        /// PiUsage → MEAI UsageDetails。按协议分口径，对齐各老客户端：
        /// OpenAI 系——PiAiCs 把 Input 归一化为净输入（prompt_tokens - cacheRead - cacheWrite），
        /// 合并回 prompt_tokens 口径（OpenAI 协议 prompt_tokens 本就含缓存命中，老客户端如此上报）；
        /// Anthropic——PiAiCs 保持原生 input_tokens（不含 cache_read），与老 AnthropicMessagesClient 一致。
        /// </summary>
        public static MEAI.UsageDetails ToUsageDetails(PiUsage usage, string api)
        {
            if (usage == null) return null;
            var anthropicStyle = api == KnownApi.AnthropicMessages;
            long input = anthropicStyle
                ? usage.Input
                : usage.Input + usage.CacheRead + usage.CacheWrite;
            long output = usage.Output;
            return new MEAI.UsageDetails
            {
                InputTokenCount = input,
                OutputTokenCount = output,
                TotalTokenCount = input + output,
                CachedInputTokenCount = usage.CacheRead,
                ReasoningTokenCount = usage.Reasoning ?? 0,
            };
        }

        /// <summary>从 MEAI ChatOptions.AdditionalProperties 还原宿主工具定义列表（ToMeaiOptions 打包）。</summary>
        public static List<ToolDefinition> ExtractTools(MEAI.ChatOptions? options)
        {
            var ap = options?.AdditionalProperties;
            if (ap != null && ap.TryGetValue(ToolsKey, out var toolsObj) && toolsObj is List<ToolDefinition> tools)
                return tools;
            return null;
        }

        // ── JSON 帮助 ──

        internal static JsonObject? ToJsonObject(IDictionary<string, object?> dict)
        {
            if (dict == null || dict.Count == 0) return new JsonObject();
            return JsonSerializer.SerializeToNode(dict, NodeJsonOptions) as JsonObject;
        }

        internal static JsonNode? ToJsonNode(object schema)
        {
            if (schema == null) return null;
            if (schema is JsonNode node) return node;
            try
            {
                return JsonSerializer.SerializeToNode(schema, NodeJsonOptions);
            }
            catch
            {
                return null;
            }
        }
    }
}

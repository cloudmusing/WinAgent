using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WinAgent.Core.Llm
{
    public class ChatMessage
    {
        public string Role { get; set; }
        public string Content { get; set; }
        [JsonPropertyName("tool_calls")]
        public List<ToolCall> ToolCalls { get; set; }
        [JsonPropertyName("tool_call_id")]
        public string ToolCallId { get; set; }
        public string Name { get; set; }
        [JsonPropertyName("reasoning_content")]
        public string ReasoningContent { get; set; }
        /// <summary>UI 视图内容（未经隐私过滤的原始工具结果）。仅用于双持久化，不参与 API 序列化。</summary>
        [JsonIgnore]
        public string ContentForUi { get; set; }
        /// <summary>
        /// UI 视图思考内容（SYN_N 已还原为真实值）。ReasoningContent 保持含 LABEL 给云端 LLM，
        /// 本字段给本地 UI 流式/持久化用。仅用于双持久化，不参与 API 序列化。
        /// </summary>
        [JsonIgnore]
        public string ReasoningForUi { get; set; }
        /// <summary>本条 tool 结果产生的别名映射 JSON（{"真实值":"SYN_N"}），仅用于持久化 alias_map 列，不参与 API 序列化。</summary>
        [JsonIgnore]
        public string AliasMapJson { get; set; }
        /// <summary>
        /// 本条工具调用的执行耗时 ms（权限通过、渲染屏障之后起表，纯执行口径）。
        /// 仅用于持久化 messages.meta 列，不参与 API 序列化。null = 未执行（权限拒绝/短路）或无记录。
        /// </summary>
        [JsonIgnore]
        public long? ToolDurationMs { get; set; }
        /// <summary>
        /// 本条 tool 结果是否为失败。AgentLoop 按 IsToolFailureResult 三格式（[ERROR] / ERROR: / {"success":false）
        /// 判定后透传，修正落库 is_error 只认 "[ERROR]" 前缀的窄口径。仅用于持久化，不参与 API 序列化。
        /// </summary>
        [JsonIgnore]
        public bool? IsToolError { get; set; }

        /// <summary>图片附件（多模态输入，2026-10-05；仅 user 消息）。
        /// 不参与默认 JSON 序列化——OpenAI 兼容路径在 OpenAiClient 发送前把 content 改写为
        /// [text + image_url] 数组；Anthropic 路径转 image 块；其余客户端暂不支持（文本标记仍在）。
        /// 持久化走 llm_content 里的 "[attached image: 路径]" 标记行（文件存 AppData attachments，
        /// ToChatMessageForLlm 按标记从磁盘重载），无需 DB schema 变更。</summary>
        [JsonIgnore]
        public List<ImagePart> Images { get; set; }
    }

    /// <summary>单张图片附件：base64 + MIME 类型。</summary>
    public sealed class ImagePart
    {
        public string MimeType { get; set; }
        public string Base64 { get; set; }
        /// <summary>来源文件绝对路径（日志/溯源用，可空）。</summary>
        [JsonIgnore]
        public string SourcePath { get; set; }

        public static ImagePart FromBytes(byte[] data, string mimeType, string sourcePath = null)
            => new ImagePart { MimeType = mimeType, Base64 = Convert.ToBase64String(data), SourcePath = sourcePath };

        /// <summary>从磁盘加载图片文件为 ImagePart；文件缺失/超过 10MB/扩展名不支持返回 null。</summary>
        public static ImagePart FromFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;
                var info = new System.IO.FileInfo(path);
                if (info.Length > 10 * 1024 * 1024) return null;
                var mime = MimeForExtension(System.IO.Path.GetExtension(path));
                if (mime == null) return null;
                return FromBytes(System.IO.File.ReadAllBytes(path), mime, path);
            }
            catch { return null; }
        }

        /// <summary>扩展名 → MIME；不支持的图片类型返回 null。</summary>
        public static string MimeForExtension(string ext)
        {
            switch ((ext ?? "").ToLowerInvariant())
            {
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                case ".bmp": return "image/bmp";
                default: return null;
            }
        }
    }

    /// <summary>图片附件的 llm_content 标记行（自包含持久化：路径进文本，重载时从磁盘还原字节）。</summary>
    public static class ImageAttachmentMarker
    {
        public const string Prefix = "[attached image: ";
        public const string Suffix = "]";

        public static string Line(string path) => Prefix + path + Suffix;

        /// <summary>提取文本里的全部图片标记行（保持出现顺序）；不修改原文本。</summary>
        public static List<string> ExtractPaths(string content)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(content)) return result;
            foreach (var rawLine in content.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r').Trim();
                if (line.StartsWith(Prefix, System.StringComparison.Ordinal)
                    && line.EndsWith(Suffix, System.StringComparison.Ordinal)
                    && line.Length > Prefix.Length + Suffix.Length)
                {
                    result.Add(line.Substring(Prefix.Length, line.Length - Prefix.Length - Suffix.Length));
                }
            }
            return result;
        }
    }

    public class ToolCall
    {
        public string Id { get; set; }
        public string Type { get; set; } = "function";
        public FunctionCall Function { get; set; }
    }

    /// <summary>
    /// 模型输出工具名清洗（方案 docs/plans/2026-10-08-search-reliability-fs-grep.md R5；
    /// conv 229 实证 deepseek DSML 流式标记可污染 Function.Name 成
    /// 'grep_placeholder&lt;/｜DSML｜｜ parameter&gt;…' 乱码）。规则：先剥离 &lt;…&gt; 形态的
    /// 标记片段（标记在名字前缀时纯截断会清零，先剥离能救回），再截断到首个不属于
    /// [A-Za-z0-9_.-] 的字符。返回 null 表示无有效内容。
    /// 权限不变式：清洗后的名字必须贯穿"参数管道→权限评估→执行→落库"全链（单一名字）。
    /// 已知残余：剥标记可拼接两侧片段（'gre&lt;｜x｜&gt;p'→'grep'）执行到模型本意
    /// 之外的工具——写类工具照常弹卡可见，只读工具后果有限，接受并留痕。
    /// </summary>
    public static class ToolNameSanitizer
    {
        /// <summary>标记片段最大长度：DSML 类标记均短于此；窗口内无 '&gt;' 视为普通非法字符截断，
        /// 防把超长正文整段吞掉。</summary>
        private const int TagWindow = 64;

        public static string Sanitize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var sb = new System.Text.StringBuilder(raw.Length);
            int i = 0;
            while (i < raw.Length)
            {
                char c = raw[i];
                if (c == '<')
                {
                    int close = raw.IndexOf('>', i);
                    if (close < 0 || close - i > TagWindow) break; // 无闭合/超长：到此截断
                    i = close + 1;                                  // 剥掉 <…> 片段
                    continue;
                }
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '_' || c == '.' || c == '-')
                    sb.Append(c);
                else break; // 首个非法字符即截断
                i++;
            }
            var s = sb.ToString();
            return s.Length == 0 ? null : s;
        }
    }

    public class FunctionCall
    {
        public string Name { get; set; }
        public string Arguments { get; set; }
    }

    public class FunctionDefinition
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public object Parameters { get; set; }
    }

    public class ChatRequest
    {
        public string Model { get; set; }
        public List<ChatMessage> Messages { get; set; } = new List<ChatMessage>();
        public List<ToolDefinition> Tools { get; set; }
        public double? Temperature { get; set; }
        [JsonPropertyName("max_tokens")]
        public int? MaxTokens { get; set; }
        public bool Stream { get; set; }
        [JsonPropertyName("stream_options")]
        public StreamOptions StreamOptions { get; set; }
        /// <summary>
        /// 思考模式参数。Dictionary 强类型替代原 object——消除匿名类型在 STJ 序列化下属性顺序的不确定性。
        /// 常见 key：type("enabled"/"disabled"), budget_tokens(int), effort(string)。
        /// </summary>
        public Dictionary<string, object> Thinking { get; set; }
        [JsonPropertyName("reasoning_effort")]
        public string ReasoningEffort { get; set; }
        /// <summary>Qwen(百炼)/腾讯混元/硅基流动系的思考开关(顶层布尔,非 OpenAI 标准字段):false=关闭思考。</summary>
        [JsonPropertyName("enable_thinking")]
        public bool? EnableThinking { get; set; }
        /// <summary>NVIDIA NIM/vLLM 系思考开关(嵌套对象):enable_thinking=false 关闭思考。</summary>
        [JsonPropertyName("chat_template_kwargs")]
        public Dictionary<string, object> ChatTemplateKwargs { get; set; }
        /// <summary>OpenRouter 专属思考控制(嵌套对象,与 reasoning_effort 字符串不同):enabled=false 关闭思考。</summary>
        [JsonPropertyName("reasoning")]
        public Dictionary<string, object> Reasoning { get; set; }
    }

    public class ToolDefinition
    {
        public string Type { get; set; } = "function";
        public FunctionDefinition Function { get; set; }
    }

    public class StreamOptions
    {
        [JsonPropertyName("include_usage")]
        public bool IncludeUsage { get; set; } = true;
    }

    public class ChatResponse
    {
        public string Id { get; set; }
        public List<Choice> Choices { get; set; } = new List<Choice>();
        public Usage Usage { get; set; }
        public string Model { get; set; }
    }

    public class Choice
    {
        public int Index { get; set; }
        public ChatMessage Message { get; set; }
        [JsonPropertyName("finish_reason")]
        public string FinishReason { get; set; }
        public ChatMessage Delta { get; set; }
    }

    public class Usage
    {
        [JsonPropertyName("prompt_tokens")]
        public int PromptTokens { get; set; }
        [JsonPropertyName("completion_tokens")]
        public int CompletionTokens { get; set; }
        [JsonPropertyName("total_tokens")]
        public int TotalTokens { get; set; }
        /// <summary>缓存命中的输入 token 数（DeepSeek 顶层 prompt_cache_hit_tokens；Anthropic 由 cache_read_input_tokens 映射）。已含在 PromptTokens 内。</summary>
        [JsonPropertyName("prompt_cache_hit_tokens")]
        public int PromptCacheHitTokens { get; set; }
        /// <summary>思考 token 数（completion_tokens_details.reasoning_tokens）。已含在 CompletionTokens 内。</summary>
        public int ReasoningTokens { get; set; }
    }

    public class StreamDeltaToolCall
    {
        public int Index { get; set; }
        public string Id { get; set; }
        public string Type { get; set; }
        public FunctionCall Function { get; set; }
    }

    public enum StreamEventType
    {
        TextDelta,
        ToolCallDelta,
        ReasoningDelta,
        Done,
        Error,
        /// <summary>流被中途断开、即将重试。接收方应清空本轮已投递的半截内容，避免重试成功后内容重复。</summary>
        Retry
    }

    public class StreamEvent
    {
        public StreamEventType Type { get; set; }
        public string Text { get; set; }
        public StreamDeltaToolCall ToolCallDelta { get; set; }
        public string ReasoningDelta { get; set; }
        public string FinishReason { get; set; }
        public Usage Usage { get; set; }
        public string Error { get; set; }
    }
}

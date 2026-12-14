using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using WinAgent.Core.Services;

namespace WinAgent.Core.Llm
{
    /// <summary>
    /// Accumulates incremental SSE deltas into complete content + tool_calls.
    /// Thread-safe for single-producer (background thread writes).
    /// </summary>
    public class StreamingState
    {
        private string _content = "";
        private string _reasoningContent = "";
        private string _finishReason;
        private Usage _usage;
        private readonly Dictionary<int, ToolCallAccumulator> _toolCalls = new Dictionary<int, ToolCallAccumulator>();
        private readonly StringBuilder _pendingText = new StringBuilder();
        private readonly StringBuilder _pendingReasoning = new StringBuilder();
        private readonly object _lock = new object();
        private int _chunkCount;
        private bool _committed;

        public bool HasToolCalls => _toolCalls.Count > 0;
        public bool HasContent => _pendingText.Length > 0 || _content.Length > 0;
        public string FinishReason => _finishReason;
        public Usage Usage => _usage;
        public string ReasoningContent => _reasoningContent;
        /// <summary>已接收的 SSE chunk 数。用于判断流是否中途断开（断开时 FinishReason 为 null）。</summary>
        public int ChunkCount => _chunkCount;

        /// <summary>
        /// 是否已"提交"（commit）：即收到了首个内容事件（text/reasoning/toolCall delta）。
        /// commit 后的断流不能静默重试（用户已看到内容）；commit 前的断流可以静默重试（用户零感知）。
        /// 由 Ingest() 在遇到 content/reasoning_content/tool_calls delta 时自动置 true。
        /// </summary>
        public bool Committed => _committed;

        /// <summary>
        /// 是否已收到任何"内容事件"（text / reasoning / toolCalls delta）。
        /// 用于 commit 点判定：只有内容事件才算"用户已可见"。
        /// usage-only / finish-only chunk 不触发 commit。
        /// </summary>
        public bool HasContentBearingEvent => _committed;

        /// <summary>
        /// Ingest a parsed SSE data payload (one JSON object per call).
        /// Returns incremental text delta (may be null).
        /// </summary>
        public string Ingest(string data)
        {
            JsonElement root;
            try
            {
                root = JsonDocument.Parse(data).RootElement;
            }
            catch
            {
                return null;
            }

            // Check for in-stream error
            if (root.TryGetProperty("error", out var errorEl))
            {
                var msg = errorEl.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : errorEl.ToString();
                throw new Exception($"Stream error: {msg}");
            }

            // Handle usage (may arrive in final chunk)。
            // P0-7 修复:usage-only 末尾 chunk 形如 {choices:[], usage:{...}}。旧代码在下面
            // 「空 choices 提前 return」之后才解析 usage,导致 usage 解析永不执行 → CalibrateFromUsage
            // 拿不到真实 token 数。把 usage 解析移到空 choices 判断之前。
            if (root.TryGetProperty("usage", out var usageEl) && usageEl.ValueKind != JsonValueKind.Null)
            {
                // completion_tokens_details 是嵌套对象，不能裸链 GetPropertySafe（属性缺失时返回
                // default(JsonElement)，其上 TryGetProperty 抛 InvalidOperationException 而非返回 false）。
                int reasoningTokens = 0;
                if (usageEl.TryGetProperty("completion_tokens_details", out var detailsEl)
                    && detailsEl.ValueKind == JsonValueKind.Object)
                {
                    reasoningTokens = detailsEl.GetIntSafe("reasoning_tokens");
                }
                // 缓存命中有两种字段风格：DeepSeek 顶层 prompt_cache_hit_tokens；
                // OpenAI/GLM 嵌套 prompt_tokens_details.cached_tokens（实测智谱 coding plan
                // GLM-5.3-Flash 用后者，漏读导致命中恒 0——2026-09-11 两轮同前缀实测定位）。
                int cacheHit = usageEl.GetIntSafe("prompt_cache_hit_tokens");
                if (cacheHit == 0
                    && usageEl.TryGetProperty("prompt_tokens_details", out var promptDetailsEl)
                    && promptDetailsEl.ValueKind == JsonValueKind.Object)
                {
                    cacheHit = promptDetailsEl.GetIntSafe("cached_tokens");
                }
                _usage = new Usage
                {
                    PromptTokens = usageEl.GetIntSafe("prompt_tokens"),
                    CompletionTokens = usageEl.GetIntSafe("completion_tokens"),
                    TotalTokens = usageEl.GetIntSafe("total_tokens"),
                    PromptCacheHitTokens = cacheHit,
                    ReasoningTokens = reasoningTokens
                };
                // usage chunk 在流末尾（不在前 5 个 chunk 日志里），单独记一行：
                // 诊断统计行"命中"缺失时，据此确认端点是否回报 prompt_cache_hit_tokens。
                AppLogger.Info($"[Stream] usage: prompt={_usage.PromptTokens} completion={_usage.CompletionTokens} cacheHit={_usage.PromptCacheHitTokens} reasoning={_usage.ReasoningTokens}");
            }

            var choices = root.GetPropertySafe("choices");
            if (choices.GetArrayLength() == 0) return null;

            var choice = choices[0];
            var delta = choice.GetPropertySafe("delta");
            var finishReason = choice.GetStringSafe("finish_reason");

            if (finishReason != null)
                _finishReason = finishReason;

            string textDelta = null;
            _chunkCount++;

            // Log first few chunks for debugging
            if (_chunkCount <= 5)
                AppLogger.Info($"[Stream] chunk #{_chunkCount}: {data.Substring(0, Math.Min(data.Length, 300))}");

            // Content delta
            if (delta.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String)
            {
                var content = contentEl.GetString();
                if (!string.IsNullOrEmpty(content))
                {
                    lock (_lock)
                    {
                        _pendingText.Append(content);
                    }
                    textDelta = content;
                    _committed = true;
                }
            }

            // Reasoning content delta (DeepSeek thinking mode)
            if (delta.TryGetProperty("reasoning_content", out var rcEl) && rcEl.ValueKind == JsonValueKind.String)
            {
                var rc = rcEl.GetString();
                if (!string.IsNullOrEmpty(rc))
                {
                    _reasoningContent += rc;
                    lock (_lock) { _pendingReasoning.Append(rc); }
                    _committed = true;
                    if (_reasoningContent.Length < 100)
                        AppLogger.Info($"[Stream] reasoning_content ({rc.Length} chars): {rc.Substring(0, Math.Min(rc.Length, 50))}");
                }
            }

            // Tool calls delta
            if (delta.TryGetProperty("tool_calls", out var tcEl) && tcEl.ValueKind == JsonValueKind.Array)
            {
                // 全量记录 tool_call delta（不受 _chunkCount<=5 限制）：分片覆盖类问题
                // （后续 chunk 带空 id/name 覆盖首值）只能靠完整 chunk 序列诊断。
                AppLogger.Info($"[Stream] tool_call delta: {data}");
                foreach (var tc in tcEl.EnumerateArray())
                {
                    var index = tc.GetIntSafe("index");
                    if (!_toolCalls.TryGetValue(index, out var acc))
                    {
                        acc = new ToolCallAccumulator();
                        _toolCalls[index] = acc;
                    }

                    // 空值守卫：OpenAI/DeepSeek 流式协议下，同一 index 的 tool_call 跨多 chunk 分片。
                    // 部分后端（DeepSeek 思考模式、keeymedia 代理）在后续 chunk 重复带 id/function.name
                    // 但值为空串 ""。无条件赋值会把首 chunk 设的有效值覆盖为空 → tool_call 被丢弃。
                    // 与 opencode go / 官方 Python SDK 对齐：只在非空时赋值，保留首次有效值。
                    if (tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    {
                        var id = idEl.GetString();
                        if (!string.IsNullOrEmpty(id)) acc.Id = id;
                    }

                    var fn = tc.GetPropertySafe("function");
                    if (fn.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                    {
                        var name = nameEl.GetString();
                        if (!string.IsNullOrEmpty(name)) acc.Name = name;
                    }
                    if (fn.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.String)
                        acc.Arguments += argsEl.GetString();
                }
                _committed = true;
            }

            return textDelta;
        }

        /// <summary>
        /// Drain accumulated text since last call. Thread-safe.
        /// </summary>
        public string DrainText()
        {
            lock (_lock)
            {
                if (_pendingText.Length == 0) return null;
                var text = _pendingText.ToString();
                _pendingText.Clear();
                _content += text;
                return text;
            }
        }

        public string DrainReasoning()
        {
            lock (_lock)
            {
                if (_pendingReasoning.Length == 0) return null;
                var text = _pendingReasoning.ToString();
                _pendingReasoning.Clear();
                return text;
            }
        }

        /// <summary>
        /// Get all accumulated content so far.
        /// </summary>
        public string GetFullContent()
        {
            lock (_lock)
            {
                return _content + _pendingText.ToString();
            }
        }

        /// <summary>
        /// Build the final ToolCalls list for the assistant message.
        /// </summary>
        public List<ToolCall> BuildToolCalls()
        {
            var result = new List<ToolCall>();
            // Sort by index to maintain order
            var keys = new List<int>(_toolCalls.Keys);
            keys.Sort();
            foreach (var idx in keys)
            {
                var acc = _toolCalls[idx];
                result.Add(new ToolCall
                {
                    // 兜空字符串：空值守卫漏网时（理论上不会，但双保险），空 id 会破坏
                    // 后续 tool_call_id 关联。生成 call_N 确保下游 tool_call_id 不会断链。
                    Id = string.IsNullOrEmpty(acc.Id) ? $"call_{idx}" : acc.Id,
                    Type = "function",
                    Function = new FunctionCall
                    {
                        Name = string.IsNullOrEmpty(acc.Name) ? "" : acc.Name,
                        Arguments = acc.Arguments ?? ""
                    }
                });
            }
            return result;
        }

        public void Reset()
        {
            lock (_lock)
            {
                _content = "";
                _reasoningContent = "";
                _pendingText.Clear();
                _pendingReasoning.Clear();
                _finishReason = null;
                _usage = null;
                _toolCalls.Clear();
                _chunkCount = 0;
                _committed = false;
            }
        }

        private class ToolCallAccumulator
        {
            public string Id;
            public string Name;
            public string Arguments = "";
        }
    }

    internal static class JsonElementExtensions
    {
        public static JsonElement GetPropertySafe(this JsonElement el, string name)
        {
            return el.TryGetProperty(name, out var child) ? child : default;
        }

        public static int GetArrayLength(this JsonElement el)
        {
            return el.ValueKind == JsonValueKind.Array ? el.GetArrayLength() : 0;
        }

        public static string GetStringSafe(this JsonElement el, string name)
        {
            if (el.TryGetProperty(name, out var child) && child.ValueKind == JsonValueKind.String)
                return child.GetString();
            return null;
        }

        public static int GetIntSafe(this JsonElement el, string name)
        {
            if (el.TryGetProperty(name, out var child) && child.ValueKind == JsonValueKind.Number)
                return child.GetInt32();
            return 0;
        }
    }
}

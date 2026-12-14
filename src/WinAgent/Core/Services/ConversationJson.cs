using System;
using System.Text.Json;
using WinAgent.Core.Agent;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 会话持久化相关的 JSON 单源配置与解析辅助。
    /// BlocksJsonOptions 与 ChatPane 历史私有定义逐字段一致（UnsafeRelaxedJsonEscaping +
    /// WriteIndented=false，无 PropertyNamingPolicy）——序列化属性名 = C# 属性名，与存量
    /// stats 块（TurnStats.metrics）双向兼容。抽到 Core 供 ConversationStore 回填 /
    /// TraceBuilder / ChatPane 共用，防多份定义漂移。
    /// </summary>
    public static class ConversationJson
    {
        public static readonly JsonSerializerOptions BlocksJsonOptions = new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false
        };

        /// <summary>
        /// 从 assistant blocks JSON 解析 stats 块（TurnStats）与 tool_use 块计数。
        /// 非 blocks JSON / 解析失败 / 无 metrics 时 stats=null，容错旧格式。
        /// 返回 tool_use 块计数。供会话聚合列回填与轨迹构建共用。
        /// </summary>
        public static int SummarizeBlocks(string blocksJson, out TurnStats stats)
        {
            stats = null;
            int toolUseCount = 0;
            if (string.IsNullOrEmpty(blocksJson) || !blocksJson.StartsWith("[")) return 0;
            try
            {
                using var doc = JsonDocument.Parse(blocksJson);
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (!el.TryGetProperty("type", out var typeEl)) continue;
                    switch (typeEl.GetString())
                    {
                        case "tool_use":
                            toolUseCount++;
                            break;
                        case "stats":
                            if (el.TryGetProperty("metrics", out var metricsEl))
                            {
                                try { stats = JsonSerializer.Deserialize<TurnStats>(metricsEl.GetRawText(), BlocksJsonOptions); }
                                catch { /* 坏 metrics 容忍跳过 */ }
                            }
                            break;
                    }
                }
            }
            catch { /* 非 blocks JSON（旧格式纯文本）容忍 */ }
            return toolUseCount;
        }

        /// <summary>
        /// tool 结果文本是否为失败。与 AgentLoop.IsToolFailureResult 三格式同源
        /// （[ERROR] / ERROR: / {"success":false），另补权限拒绝的 {"error": 前缀——
        /// 增量侧由 ChatMessage.IsToolError=true 显式透传，回填侧旧数据无该字段，
        /// 靠此字符串匹配补齐口径（增量/回填/轨迹三处同源，防口径漂移）。
        /// </summary>
        public static bool LooksLikeToolFailure(string content)
        {
            if (string.IsNullOrEmpty(content)) return false;
            if (content.StartsWith("[ERROR]")) return true;
            if (content.StartsWith("ERROR:")) return true;
            if (content.Length > 0 && content[0] == '{')
            {
                // 权限拒绝路径的 {"error":...}（AgentLoop SafeJson.Serialize(new { error = ... })）
                int errIdx = content.IndexOf("\"error\"", StringComparison.OrdinalIgnoreCase);
                if (errIdx >= 0) return true;
                // 业务失败 {"success":false（缓紧/缩进两种格式）
                int successIdx = content.IndexOf("\"success\"", StringComparison.OrdinalIgnoreCase);
                if (successIdx >= 0)
                {
                    int colonIdx = content.IndexOf(':', successIdx);
                    if (colonIdx >= 0)
                    {
                        int i = colonIdx + 1;
                        while (i < content.Length && char.IsWhiteSpace(content[i])) i++;
                        if (i + 4 < content.Length &&
                            content[i] == 'f' && content[i + 1] == 'a' && content[i + 2] == 'l' &&
                            content[i + 3] == 's' && content[i + 4] == 'e')
                            return true;
                    }
                }
            }
            return false;
        }
    }
}

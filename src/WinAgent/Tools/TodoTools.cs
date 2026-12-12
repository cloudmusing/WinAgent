using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WinAgent.Core.Models;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent
{
    /// <summary>
    /// todo_write 工具（P2）：替换式共享任务清单（Claude Code 语义——每次传全量列表，非增量）。
    /// NeedsWrite=false：副作用仅会话内块渲染与轮末 blocks 落库，read-only 档也能规划。
    /// 按会话 id 键控（2026-10-05 多会话并发 A 阶段）：每会话一份清单与 dirty 标记，
    /// 工具侧经 ambient SessionConversationId 路由（无 ambient 落共享桶 0——dev 驱动兼容）；
    /// 子代理闭集不含本工具（HarnessToolSet.BuildSubToolSet 排除——防子代理覆写主线用户可见清单）。
    /// </summary>
    public static class TodoTools
    {
        private static readonly object _sync = new object();

        private sealed class SessionState
        {
            public List<TodoItem> Current = new List<TodoItem>();
            public bool DirtyThisTurn;
        }

        /// <summary>会话 id → 清单状态。0 号桶 = 无轮上下文（本地功能/dev 驱动）共享桶。</summary>
        private static readonly Dictionary<long, SessionState> _sessions = new Dictionary<long, SessionState>();

        private static SessionState StateForLocked(long conversationId)
        {
            if (!_sessions.TryGetValue(conversationId, out var st))
            {
                st = new SessionState();
                _sessions[conversationId] = st;
            }
            return st;
        }

        /// <summary>当前工具调用所属会话（ambient；无轮上下文=0 共享桶）。</summary>
        private static long AmbientConversationId =>
            WinAgent.Core.Agent.ToolExecutionContext.SessionConversationId ?? 0;

        /// <summary>UI 更新回调（MainWindow 注入；worker 线程触发，订阅方自行 marshal；
        /// 参数 = (会话 id, 新列表副本)——防 UI 渲染与后续整表替换竞争，订阅方按会话路由）。</summary>
        internal static event Action<long, List<TodoItem>> Changed;

        [AgentTool("todo_write",
            "Replace the shared todo list with the full new state. Pass the ENTIRE list on every call " +
            "(it is a replacement, not a delta). Each item: {\"content\": string, \"status\": \"pending\"|\"in_progress\"|\"completed\", \"priority\": \"high\"|\"medium\"|\"low\" (optional)}. " +
            "Keep exactly one item in_progress at a time. Use this for multi-step tasks; skip it for trivial 1-2 step work.",
            NeedsWrite = false, RunsOffSta = true)]
        public static string WriteTodos(
            [AgentParam(Description = "Full todo list JSON array, e.g. [{\"content\":\"...\",\"status\":\"pending\"}]", Required = true)] string todos)
        {
            if (string.IsNullOrWhiteSpace(todos))
                return Err("todos must be a JSON array (pass [] to clear the list).");

            List<TodoItem> parsed;
            try
            {
                using var doc = JsonDocument.Parse(todos);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return Err("todos must be a JSON ARRAY of {content,status} objects.");
                parsed = new List<TodoItem>();
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (parsed.Count >= 100) break;   // 条目上限 100
                    string content = null, status = "pending", priority = "medium";
                    if (el.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
                        content = c.GetString();
                    if (el.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String)
                        status = s.GetString();
                    if (el.TryGetProperty("priority", out var pr) && pr.ValueKind == JsonValueKind.String)
                        priority = pr.GetString();
                    if (string.IsNullOrEmpty(content)) continue;
                    content = SanitizeTodoText(content);
                    if (content.Length == 0) continue;   // 全控制字符的条目无展示价值
                    if (content.Length > 200) content = content.Substring(0, 200);
                    var norm = status == "completed" || status == "in_progress" ? status : "pending";
                    var normPri = priority == "high" || priority == "low" ? priority : "medium"; // ZCode 对齐:容忍缺失/非法
                    parsed.Add(new TodoItem { Content = content, Status = norm, Priority = normPri });
                }
            }
            catch (JsonException ex)
            {
                return Err("Invalid JSON: " + ex.Message + " — re-send the ENTIRE list as a valid JSON array.");
            }

            var snapshot = parsed.Select(t => new TodoItem { Content = t.Content, Status = t.Status, Priority = t.Priority }).ToList();
            var convId = AmbientConversationId;
            Action<long, List<TodoItem>> handler;
            lock (_sync)
            {
                var st = StateForLocked(convId);
                st.Current = snapshot;
                st.DirtyThisTurn = true;
                handler = Changed;
            }
            if (handler != null)
            {
                try { handler(convId, parsed.Select(t => new TodoItem { Content = t.Content, Status = t.Status }).ToList()); }
                catch (Exception ex) { AppLogger.Warn($"[TodoTools] UI callback error: {ex.Message}"); }
            }
            return SafeJson.Serialize(new
            {
                ok = true,
                total = parsed.Count,
                inProgress = parsed.Count(t => t.Status == "in_progress"),
                completed = parsed.Count(t => t.Status == "completed"),
            });
        }

        /// <summary>todo 展示文本规范化（2026-10-06 客户机 \r 污染落库教训）：剔除 \r 与除
        /// \n、\t 外的全部控制字符（模型流式参数可能夹带；PiAiCs 的 JsonRepair 还会把裸控制
        /// 字符转义后放行，\x03/\x00 同样可能命中）。todo 是纯展示短文本，清洗无损信息量；
        /// 先清洗后截断，200 字符口径以清洗后文本计。</summary>
        internal static string SanitizeTodoText(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            var dirty = false;
            foreach (var ch in s)
            {
                if (ch == '\r' || (ch < ' ' && ch != '\n' && ch != '\t')) { dirty = true; break; }
            }
            if (!dirty) return s;
            AppLogger.Debug("[TodoTools] todo content 清洗控制字符（原文 " + s.Length + " 字符）");
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (var ch in s)
            {
                if (ch == '\n' || ch == '\t' || ch >= ' ') sb.Append(ch);
            }
            return sb.ToString();
        }

        /// <summary>轮开始：清该会话的 dirty 标记（清单本身跨轮保留——当前计划持续可见）。</summary>
        internal static void BeginTurn(long conversationId)        {
            lock (_sync) StateForLocked(conversationId).DirtyThisTurn = false;
        }

        /// <summary>轮末取走 dirty（FinalizeTurnStats 据此决定是否落库）。</summary>
        internal static bool ConsumeDirty(long conversationId)
        {
            lock (_sync)
            {
                if (!_sessions.TryGetValue(conversationId, out var st)) return false;
                var d = st.DirtyThisTurn;
                st.DirtyThisTurn = false;
                return d;
            }
        }

        /// <summary>切会话：清空该会话的清单与标记（在跑会话由调用方守卫跳过）。</summary>
        internal static void ResetForSession(long conversationId)
        {
            lock (_sync)
            {
                _sessions.Remove(conversationId);
            }
        }

        /// <summary>指定会话清单的落库 JSON（items 数组文本；空清单返回 null）。</summary>
        internal static string CurrentItemsJson(long conversationId)
        {
            lock (_sync)
            {
                if (!_sessions.TryGetValue(conversationId, out var st)) return null;
                if (st.Current == null || st.Current.Count == 0) return null;
                return JsonSerializer.Serialize(st.Current.Select(t => new { content = t.Content, status = t.Status }).ToList());
            }
        }

        private static string Err(string msg) => SafeJson.Serialize(new { error = msg });
    }
}

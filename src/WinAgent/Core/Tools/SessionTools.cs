using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;

namespace WinAgent.Core.Tools
{
    /// <summary>
    /// 会话轨迹 P4：跨会话读取工具（ZCode ReadSessionContext 等价）。
    /// 让模型能查"上次/之前这个工作簿怎么处理的"，不凭空猜测。
    ///
    /// 隐私红线（ADR v2.3，评审阻塞项整改）：
    /// ① 视图选择只走 llm_content（tool/assistant 的 LABEL 视图）；content（UI 视图，真实值）
    ///   永不进模型上下文；user 消息用 content（用户原文本就全程进模型上下文，非脱敏对象）。
    /// ② encrypt 档下 llm_content 为空的行输出占位符，不回退 content（模型自主注入任意旧会话
    ///   数据的语义比续聊宽；raw/full 档本就无过滤，回退无泄露面）。
    /// ③ alias 并入必须走 ImportExternalAliases 平移重编号——直灌会触发碰撞机制，当前会话
    ///   自己的 LABEL 从此不还原、裸 SYN_N 可能写入单元格（P0-9 形态复发）。
    /// ④ thinking 块/工具 args 不出现在转录（thinking 是真实值空间；args 含完整参数）。
    /// </summary>
    public static class SessionTools
    {
        [AgentTool("search_sessions",
            "搜索当前工作簿的历史会话（标题与用户消息关键词匹配）。当用户提到'上次/之前/刚才怎么处理'而当前上下文缺失时，先用它定位会话 id。",
            RunsOffSta = true)]  // 纯 SQLite 查询（ConversationStore 全方法持 _dbLock，跨线程安全）——off-STA 避免占住 UI 线程
        public static string SearchSessions(
            [AgentParam(Description = "Search keyword (matches conversation titles and user messages)")] string query,
            [AgentParam(Description = "Max conversations to return (1-50, default 10)")] int limit = 10)
        {
            if (string.IsNullOrWhiteSpace(query))
                return "[ERROR] query 不能为空。";
            if (limit <= 0 || limit > 50) limit = 10;

            string filename = ToolExecutionContext.SessionScopeKey;
            if (string.IsNullOrEmpty(filename) || filename == "(none)")
                return "当前工作簿未保存（无文件路径），无法关联历史会话。请先保存工作簿后再试。";

            List<ConversationHeader> found;
            try { found = ConversationStore.SearchConversations(filename, query.Trim(), limit); }
            catch (Exception ex) { return "[ERROR] 搜索失败: " + ex.Message; }

            if (found.Count == 0)
                return $"未找到匹配'{query.Trim()}'的历史会话。";

            var sb = new StringBuilder();
            sb.AppendLine($"找到 {found.Count} 条匹配的历史会话（当前工作簿）：");
            foreach (var h in found)
            {
                string title = string.IsNullOrEmpty(h.Title) ? "(未命名)" : h.Title;
                sb.AppendLine($"- id={h.Id} [{FormatRelative(h.UpdatedAt)}] {title}"
                    + $" · {h.Turns}轮 · {RunMetricsText.FmtTokensCompact(h.TotalInputTokens + h.TotalCompletionTokens)} tok");
            }
            sb.AppendLine();
            sb.AppendLine("用 read_session(sessionId=<id>) 读取某条的紧凑轨迹。");
            return sb.ToString();
        }

        [AgentTool("read_session",
            "读取一条历史会话的紧凑轨迹（每轮：用户问题 + 助手结论 + 工具序列 + 错误）。先用 search_sessions 定位 id；focus 可只保留含关键词的轮。",
            RunsOffSta = true, TimeoutSeconds = 60)]  // 全量 LoadMessages+ListConversations(200) 查库，长会话数 MB——off-STA 后台执行并放宽到 60s
        public static string ReadSession(
            [AgentParam(Description = "Conversation id from search_sessions, or 'latest' for the most recent")] string sessionId = "latest",
            [AgentParam(Description = "Optional keyword filter: keep only turns whose user text/conclusion/tool name matches")] string focus = null,
            [AgentParam(Description = "Max turns to include, taken from newest (1-30, default 10)")] int max_turns = 10)
        {
            if (max_turns <= 0 || max_turns > 30) max_turns = 10;

            string filename = ToolExecutionContext.SessionScopeKey;
            if (string.IsNullOrEmpty(filename) || filename == "(none)")
                return "当前工作簿未保存（无文件路径），无法关联历史会话。请先保存工作簿后再试。";

            // 定位会话：latest → 该簿最新一条；否则按 id（并校验 filename 归属，防跨簿读）。
            long convId;
            if (string.Equals(sessionId, "latest", StringComparison.OrdinalIgnoreCase))
            {
                var latest = ConversationStore.ListConversations(filename, 1);
                if (latest.Count == 0) return "当前工作簿没有历史会话。";
                convId = latest[0].Id;
            }
            else if (!long.TryParse(sessionId, out convId))
            {
                return "[ERROR] sessionId 格式错误：应为数字 id 或 'latest'。";
            }

            var messages = ConversationStore.LoadMessages(convId);
            if (messages == null || messages.Count == 0)
                return $"[ERROR] 会话 {convId} 不存在或为空。";
            // 归属校验：该会话的消息必须属于当前簿（ListConversations 按 filename 过滤已保证 latest 路径；
            // 显式 id 路径需要自己查——用 SearchConversations 兜底不可靠，直接读 conversations 行）。
            var header = ConversationStore.ListConversations(filename, 200).FirstOrDefault(h => h.Id == convId);
            if (header == null)
                return $"[ERROR] 会话 {convId} 不属于当前工作簿。";

            // 隐私：alias 平移并入（encrypt 档）——必须先于转录组装（平移函数重写 LlmContent 片段）。
            var privacy = ToolExecutionContext.SessionPrivacy;
            Func<string, string> translate = null;
            if (privacy != null && !privacy.IsRawMode)
            {
                translate = privacy.ImportExternalAliases(
                    messages.Where(m => m.Role == "tool" && !string.IsNullOrEmpty(m.AliasMap))
                            .Select(m => m.AliasMap));
            }

            // 轨迹构建（Llm 视图：预览字段强制空；pre-ADR 行标记）
            var trace = ConversationTraceBuilder.Build(convId, messages, Services.TraceView.Llm);
            var turns = trace.TurnList.AsEnumerable().Reverse().Take(max_turns).Reverse().ToList();
            if (!string.IsNullOrEmpty(focus))
            {
                string f = focus.Trim();
                turns = turns.Where(t =>
                    (t.UserPrompt != null && t.UserPrompt.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)
                    || (t.AssistantSummary != null && t.AssistantSummary.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)
                    || t.Tools.Any(s => string.Equals(s.Name, f, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }
            if (turns.Count == 0)
                return "没有匹配的轮次（试试放宽 focus 或增大 max_turns）。";

            bool raw = privacy == null || privacy.IsRawMode;
            var sb = new StringBuilder();
            sb.AppendLine($"# 会话 {convId} 轨迹（{turns.Count} 轮，来自最新往回取）");
            foreach (var t in turns)
            {
                sb.AppendLine($"## #{t.Index} [{t.StartedAt:HH:mm}] 用户: {t.UserPrompt ?? ""}");
                // 红线①②：Llm 视图摘要 + 平移；pre-ADR 行输出占位符（encrypt 档不回退真实值）。
                if (!string.IsNullOrEmpty(t.AssistantSummary))
                    sb.AppendLine("助手结论: " + (translate != null ? translate(t.AssistantSummary) : t.AssistantSummary));
                else if (t.HasUnrecoverableLlmContent && !raw)
                    sb.AppendLine("助手结论: [pre-privacy-era content omitted]");
                if (t.Tools.Count > 0)
                {
                    var tools = string.Join(" ", t.Tools.Select(s =>
                        $"{s.Name}{(s.IsError ? "✗" : "✓")}{(s.DurationMs.HasValue ? "(" + RunMetricsText.FmtSegmentDuration(s.DurationMs.Value) + ")" : "")}"));
                    sb.AppendLine("工具: " + tools);
                }
                sb.AppendLine();
            }
            sb.AppendLine("（工具参数与详细结果未收录；需要细节时可请用户在历史列表打开该会话查看。）");
            return sb.ToString();
        }

        private static string FormatRelative(DateTime utcTime)
        {
            var local = utcTime.ToLocalTime();
            var diff = DateTime.Now - local;
            if (diff.TotalMinutes < 60) return ((int)Math.Max(1, diff.TotalMinutes)) + "m前";
            if (diff.TotalHours < 24) return ((int)diff.TotalHours) + "h前";
            if (diff.TotalDays < 7) return ((int)diff.TotalDays) + "d前";
            return local.ToString("MM-dd");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WinAgent.Core.Agent;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 轨迹视图选择（会话轨迹 P3）。Ui = content 列（真实值，弹窗/导出用）；
    /// Llm = llm_content 列（LABEL 视图，read_session 回喂模型用）——Llm 视图下
    /// ArgsPreview/ResultPreview 强制为 null，防止未来误用把 UI 视图真实值喂给模型。
    /// </summary>
    public enum TraceView
    {
        Ui,
        Llm
    }

    /// <summary>单次工具调用的轨迹步骤。</summary>
    public sealed class ToolStep
    {
        public string Name { get; set; }
        /// <summary>参数预览（Ui 视图，截断 120 字符；Llm 视图强制 null）。</summary>
        public string ArgsPreview { get; set; }
        public bool IsError { get; set; }
        /// <summary>纯执行耗时 ms（messages.meta，P1 起记录；旧数据 null）。</summary>
        public long? DurationMs { get; set; }
        /// <summary>结果预览（Ui 视图，截断 200 字符；Llm 视图强制 null）。</summary>
        public string ResultPreview { get; set; }
    }

    /// <summary>一轮对话（user 消息 → 后续 assistant/tool 消息流）的轨迹。</summary>
    public sealed class TurnTrace
    {
        /// <summary>1-based；会话以非 user 消息开头的旧数据归入隐式第 1 轮（UserPrompt 为空）。</summary>
        public int Index { get; set; }
        /// <summary>本轮 user 消息 created_at（秒级）。</summary>
        public DateTime? StartedAt { get; set; }
        /// <summary>用户输入（截断 200 字符）。</summary>
        public string UserPrompt { get; set; }
        /// <summary>assistant 正文摘要（首个 text 块，截断）。</summary>
        public string AssistantSummary { get; set; }
        public List<ToolStep> Tools { get; } = new List<ToolStep>();
        /// <summary>定稿运行指标（stats 块）。null = 中断轮/旧数据（用 DerivedDurationMs 兜底）。</summary>
        public TurnStats Stats { get; set; }
        /// <summary>Stats 为空时的近似时长（相邻 created_at 差值，秒级精度，展示须标 ≈）。</summary>
        public long? DerivedDurationMs { get; set; }
        public bool HasThinking { get; set; }
        /// <summary>
        /// Llm 视图专用：本轮含 llm_content 为空但 content 非空的消息（pre-ADR 旧数据）。
        /// read_session 对此输出占位符而不回退真实值（隐私审核红线）。
        /// </summary>
        public bool HasUnrecoverableLlmContent { get; set; }
    }

    /// <summary>轨迹步骤种类（对齐 dsh TrajectoryCellKind 七类，2026-09-24 复刻）。</summary>
    public enum TraceStepKind
    {
        System,
        Context,
        Compacted,
        User,
        Message,
        Tool,
        Subtool
    }

    /// <summary>
    /// 轨迹步骤：Steps 流水的一行（消息侧步骤 + 事件侧步骤合并后的全量有序视图）。
    /// Message 步骤 Text 为空时 ThinkingText 作行文本（dsh：无输出仅有思考的消息显示思考预览）。
    /// </summary>
    public sealed class TraceStep
    {
        public TraceStepKind Kind;
        public string Text;
        /// <summary>message 步骤的思考链预览（与 Text 同源消息；Llm 视图强制 null）。</summary>
        public string ThinkingText;
        public string Args;
        public string Result;
        public bool IsError;
        public long? DurationMs;
        public int TurnIndex;
        public bool TurnStart;
        /// <summary>轮末行右对齐尾注（builder 生成："耗时 · tokens"）。</summary>
        public string MetaText;
        /// <summary>发生时间（详情面板显示；合并排序键）。</summary>
        public DateTime? CreatedAt;
        /// <summary>来自 messages 表（vs trajectory_events 表）。</summary>
        internal bool FromMessage;
        // ── 详情面板全文（2026-09-24 左右分栏详情视图）：截断上限 FullLimit（防病态大结果撑爆内存）；
        // UI-only——Llm 视图强制 null（与预览字段同纪律）。
        // FullArgs/FullResult 为显示解码后的可读文本（\r\n、\"、\uXXXX 已还原，见 DecodeForDetail）；
        // 原始存储文本不经本类外发（Llm 视图不产 Full 字段）。
        public string FullText;
        public string FullArgs;
        public string FullResult;
        public string FullThinking;
    }

    /// <summary>整条会话的轨迹（头部聚合 + 逐轮明细 + 全量有序步骤流）。</summary>
    public sealed class ConversationTrace
    {
        public long ConversationId { get; set; }
        public DateTime? FirstAt { get; set; }
        public DateTime? LastAt { get; set; }
        /// <summary>完整轮数（stats 块计数；中断轮不含，口径"仅完整轮"）。</summary>
        public int Turns { get; set; }
        public int ToolCalls { get; set; }
        public int ErrorCount { get; set; }
        public double TotalMs { get; set; }
        public long TotalInputTokens { get; set; }
        public long TotalCompletionTokens { get; set; }
        public long TotalCacheHitTokens { get; set; }
        /// <summary>
        /// 全量有序步骤流（2026-09-24 dsh 复刻）：消息侧步骤（user/message/tool，来自 messages 表
        /// blocks 全量解析——每个 text 块、每次 tool_use 都是独立步骤）与事件侧步骤
        /// （system/context/compacted/subtool，来自 trajectory_events 表）按时间合并。
        /// 轮首 user 步骤带 TurnStart；每轮最后一步带 MetaText 尾注。
        /// </summary>
        public List<TraceStep> Steps { get; } = new List<TraceStep>();
        public List<TurnTrace> TurnList { get; } = new List<TurnTrace>();
    }

    /// <summary>
    /// 轨迹构建器（会话轨迹 P3）：StoredMessage 列表 → ConversationTrace。
    /// blocks 解析与聊天重载（ChatPane.OnLoadConversation）同源语义：
    /// tool 结果经 toolCallId 配对（同 id 取 Last）；相邻同名工具【不】合并（轨迹逐事件）。
    /// 中断轮（无 stats 块）容错：DerivedDurationMs 相邻 created_at 差值兜底。
    /// 断流重跑（ResumeFromError）会重复落 stats/tool_use——聚合可能高估，展示层标注"含重跑"。
    /// </summary>
    public static class ConversationTraceBuilder
    {
        private const int UserPromptLimit = 200;
        private const int SummaryLimit = 400;
        private const int ArgsPreviewLimit = 120;
        private const int ResultPreviewLimit = 200;
        private const int ThinkingPreviewLimit = 300;
        /// <summary>详情面板全文截断上限（隐私管道截断后工具结果可达 256K——上限挡病态值）。</summary>
        private const int FullLimit = 100_000;

        private static string TruncateFull(string s) => Truncate(s, FullLimit);

        /// <summary>
        /// 详情面板显示解码：内容为合法 JSON 时把转义（\r\n、\"、\uXXXX 等）还原成真实字符——
        /// 工具参数/结果存的是 JSON 文本，字符串值里的换行被转义成字面 "\r\n"，不还原则详情
        /// 面板一坨转义符不可读（用户反馈 2026-09-28）。与聊天回放 HistoryMessageBuilder.
        /// UnescapeJsonUnicode 同还原规则；差异仅在守门：非 JSON 纯文本原样返回，防止普通
        /// 文本里的 Windows 路径（如 C:\temp 的 \t、C:\new 的 \n）被误当转义吃掉。
        /// </summary>
        private static string DecodeForDetail(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('\\') < 0) return s;
            try { using (JsonDocument.Parse(s)) { } }
            catch { return s; }
            return HistoryMessageBuilder.UnescapeJsonUnicode(s);
        }

        public static ConversationTrace Build(long conversationId, List<StoredMessage> messages,
            TraceView view = TraceView.Ui, List<TrajectoryEventRecord> events = null)
        {
            var trace = new ConversationTrace { ConversationId = conversationId };
            if (messages == null || messages.Count == 0) return trace;

            trace.FirstAt = messages[0].CreatedAt;
            trace.LastAt = messages[messages.Count - 1].CreatedAt;

            // tool 结果配对表：同 toolCallId 取 Last（与聊天重载同规则——SanitizeOrphans 后重载路径同 id 只剩一条，
            // 此处防御读取未 sanitize 的历史，如重跑产生的同 id 重复）。
            var toolResultsById = new Dictionary<string, StoredMessage>(StringComparer.Ordinal);
            foreach (var m in messages)
            {
                if (m.Role == "tool" && !string.IsNullOrEmpty(m.ToolCallId))
                    toolResultsById[m.ToolCallId] = m;
            }

            TurnTrace current = null;
            foreach (var msg in messages)
            {
                if (msg.Role == "user")
                {
                    current = new TurnTrace
                    {
                        Index = trace.TurnList.Count + 1,
                        StartedAt = msg.CreatedAt,
                        UserPrompt = Truncate(msg.Content, UserPromptLimit)
                    };
                    trace.TurnList.Add(current);
                    trace.Steps.Add(new TraceStep
                    {
                        Kind = TraceStepKind.User,
                        Text = Truncate(msg.Content, UserPromptLimit),
                        FullText = view == TraceView.Ui ? TruncateFull(msg.Content) : null,
                        TurnIndex = current.Index,
                        TurnStart = true,
                        CreatedAt = msg.CreatedAt,
                        FromMessage = true
                    });
                    continue;
                }

                if (msg.Role == "assistant")
                {
                    if (current == null)
                    {
                        // 旧数据：会话以 assistant 开头（无 user 锚点）——归入隐式第 1 轮。
                        current = new TurnTrace { Index = 1 };
                        trace.TurnList.Add(current);
                    }
                    ParseAssistantMessage(msg, current, view, toolResultsById, trace.Steps);
                }
                // tool 消息经配对表在 tool_use 解析时消费；独立孤儿 tool（反向孤儿）不入轨迹。
            }

            FinalizeDurations(trace);
            Summarize(trace);
            MergeEventSteps(trace, events, view);
            AssignTurnMetaText(trace);
            return trace;
        }

        private static void ParseAssistantMessage(StoredMessage msg, TurnTrace turn, TraceView view,
            Dictionary<string, StoredMessage> toolResultsById, List<TraceStep> steps)
        {
            int turnIndex = turn.Index;
            // Llm 视图优先 llm_content（LABEL）；null 且 content 非空 → pre-ADR 旧数据，标记后不取 content。
            string blocksJson;
            if (view == TraceView.Llm)
            {
                blocksJson = msg.LlmContent;
                if (string.IsNullOrEmpty(blocksJson) && !string.IsNullOrEmpty(msg.Content))
                    turn.HasUnrecoverableLlmContent = true;
            }
            else
            {
                blocksJson = msg.Content;
            }

            if (string.IsNullOrEmpty(blocksJson) || !blocksJson.StartsWith("["))
            {
                // 旧格式纯文本 assistant（非 blocks）：Ui 视图当摘要兜底；Llm 视图按不可恢复处理。
                if (view == TraceView.Llm)
                {
                    if (!string.IsNullOrEmpty(msg.Content)) turn.HasUnrecoverableLlmContent = true;
                    return;
                }
                if (string.IsNullOrEmpty(turn.AssistantSummary))
                    turn.AssistantSummary = Truncate(msg.Content, SummaryLimit);
                if (!string.IsNullOrEmpty(msg.Content))
                    steps.Add(new TraceStep
                    {
                        Kind = TraceStepKind.Message,
                        Text = Truncate(msg.Content, SummaryLimit),
                        FullText = TruncateFull(msg.Content),
                        TurnIndex = turnIndex,
                        CreatedAt = msg.CreatedAt,
                        FromMessage = true
                    });
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(blocksJson);
                string pendingThinking = null;
                string pendingThinkingFull = null;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (!el.TryGetProperty("type", out var typeEl)) continue;
                    switch (typeEl.GetString())
                    {
                        case "thinking":
                            turn.HasThinking = true;
                            if (pendingThinking == null && el.TryGetProperty("thinking", out var thinkEl))
                            {
                                pendingThinking = Truncate(thinkEl.GetString(), ThinkingPreviewLimit);
                                if (view == TraceView.Ui)
                                    pendingThinkingFull = TruncateFull(thinkEl.GetString());
                            }
                            break;
                        case "text":
                            if (string.IsNullOrEmpty(turn.AssistantSummary) && el.TryGetProperty("text", out var textEl))
                                turn.AssistantSummary = Truncate(textEl.GetString(), SummaryLimit);
                            if (el.TryGetProperty("text", out var textEl2))
                            {
                                steps.Add(new TraceStep
                                {
                                    Kind = TraceStepKind.Message,
                                    Text = Truncate(textEl2.GetString(), SummaryLimit),
                                    ThinkingText = pendingThinking,
                                    FullText = view == TraceView.Ui ? TruncateFull(textEl2.GetString()) : null,
                                    FullThinking = pendingThinkingFull,
                                    TurnIndex = turnIndex,
                                    CreatedAt = msg.CreatedAt,
                                    FromMessage = true
                                });
                                pendingThinking = null;
                                pendingThinkingFull = null;
                            }
                            break;
                        case "stats":
                            if (el.TryGetProperty("metrics", out var metricsEl))
                            {
                                try { turn.Stats = JsonSerializer.Deserialize<TurnStats>(metricsEl.GetRawText(), ConversationJson.BlocksJsonOptions); }
                                catch { /* 坏 metrics 容忍 */ }
                            }
                            break;
                        case "tool_use":
                            var step = new ToolStep
                            {
                                Name = el.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : "",
                                ArgsPreview = null,
                                ResultPreview = null
                            };
                            string fullArgs = null, fullResult = null;
                            var toolId = el.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                            if (!string.IsNullOrEmpty(toolId) && toolResultsById.TryGetValue(toolId, out var result))
                            {
                                step.IsError = result.IsError || ParseMetaError(result.Meta) == true
                                    || ConversationJson.LooksLikeToolFailure(result.Content);
                                step.DurationMs = ParseMetaMs(result.Meta);
                                if (view == TraceView.Ui)
                                {
                                    step.ResultPreview = Truncate(result.Content, ResultPreviewLimit);
                                    fullResult = TruncateFull(DecodeForDetail(result.Content));
                                }
                            }
                            if (el.TryGetProperty("input", out var inputEl) && view == TraceView.Ui)
                            {
                                // input 块通常是 JSON 字符串（LLM 原始参数文本）——GetString 解一层转义；
                                // 对象/数组形态（防御）用 GetRawText。
                                string argsText = inputEl.ValueKind == JsonValueKind.String
                                    ? inputEl.GetString()
                                    : inputEl.GetRawText();
                                fullArgs = TruncateFull(DecodeForDetail(argsText));
                                step.ArgsPreview = Truncate(argsText, ArgsPreviewLimit);
                            }
                            turn.Tools.Add(step);
                            steps.Add(new TraceStep
                            {
                                Kind = TraceStepKind.Tool,
                                Text = step.Name,
                                Args = step.ArgsPreview,
                                Result = step.ResultPreview,
                                FullArgs = fullArgs,
                                FullResult = fullResult,
                                IsError = step.IsError,
                                DurationMs = step.DurationMs,
                                TurnIndex = turnIndex,
                                CreatedAt = msg.CreatedAt,
                                FromMessage = true
                            });
                            break;
                    }
                }
                // 思考独占消息（无 text 块）：dsh 口径——消息行显示思考预览。
                if (pendingThinking != null)
                    steps.Add(new TraceStep
                    {
                        Kind = TraceStepKind.Message,
                        Text = "",
                        ThinkingText = pendingThinking,
                        FullThinking = pendingThinkingFull,
                        TurnIndex = turnIndex,
                        CreatedAt = msg.CreatedAt,
                        FromMessage = true
                    });
            }
            catch { /* 非 blocks JSON 容忍（与 SummarizeBlocks 同策略） */ }
        }

        /// <summary>
        /// 事件侧步骤合并（2026-09-24 dsh 复刻）：trajectory_events → TraceStep，按 CreatedAt
        /// 双指针并入消息侧步骤流（事件毫秒精度 → 同秒内排在秒精度的消息行之后，与因果序一致：
        /// user 消息先落库，随后才是其附带的注入事件）。首个 system 事件强制置顶（dsh：会话以
        /// SYSTEM 记录开头）。事件随流继承当前轮号；首个 user 前的事件归第 0 轮（无轮徽标）。
        /// Llm 视图不合并事件（read_session 的转录有自己的口径，事件是 UI-only 数据）。
        /// </summary>
        private static void MergeEventSteps(ConversationTrace trace, List<TrajectoryEventRecord> events, TraceView view)
        {
            if (view != TraceView.Ui || events == null || events.Count == 0) return;

            var eventSteps = new List<TraceStep>(events.Count);
            foreach (var ev in events)
            {
                TraceStepKind kind;
                switch (ev.Kind)
                {
                    case "system": kind = TraceStepKind.System; break;
                    case "context": kind = TraceStepKind.Context; break;
                    case "compacted": kind = TraceStepKind.Compacted; break;
                    case "subtool": kind = TraceStepKind.Subtool; break;
                    default: continue;
                }
                long? ms = null;
                bool err = false;
                if (!string.IsNullOrEmpty(ev.Meta))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(ev.Meta);
                        if (doc.RootElement.TryGetProperty("ms", out var msEl) && msEl.ValueKind == JsonValueKind.Number)
                            ms = (long)msEl.GetDouble();
                        if (doc.RootElement.TryGetProperty("err", out var errEl) && errEl.ValueKind == JsonValueKind.True)
                            err = true;
                    }
                    catch { }
                }
                if (kind == TraceStepKind.Subtool)
                {
                    eventSteps.Add(new TraceStep
                    {
                        Kind = kind,
                        Text = ev.Title,
                        Args = ev.Preview,
                        Result = ev.Payload,
                        // 事件侧与消息侧口径对齐：subtool 全文同样过 TruncateFull(100K)
                        // ——此前事件路径未截断，超长 payload 直灌右栏详情（2026-10-01）。
                        FullArgs = TruncateFull(DecodeForDetail(ev.Preview)),
                        FullResult = TruncateFull(DecodeForDetail(ev.Payload)),
                        IsError = err,
                        DurationMs = ms,
                        CreatedAt = ev.CreatedAt,
                        FromMessage = false
                    });
                }
                else
                {
                    string full = ev.Payload ?? ev.Preview;
                    eventSteps.Add(new TraceStep
                    {
                        Kind = kind,
                        Text = string.IsNullOrEmpty(ev.Preview) ? ev.Title : ev.Preview,
                        FullText = TruncateFull(full),
                        CreatedAt = ev.CreatedAt,
                        FromMessage = false
                    });
                }
            }
            if (eventSteps.Count == 0) return;

            var firstSystem = eventSteps.Find(s => s.Kind == TraceStepKind.System);
            var merged = new List<TraceStep>(trace.Steps.Count + eventSteps.Count);
            if (firstSystem != null) merged.Add(firstSystem);

            int i = 0, j = 0;
            var msgSteps = trace.Steps;
            while (i < msgSteps.Count || j < eventSteps.Count)
            {
                if (j < eventSteps.Count && eventSteps[j] == firstSystem && firstSystem != null) { j++; continue; }
                var ms = i < msgSteps.Count ? msgSteps[i] : null;
                var ev = j < eventSteps.Count ? eventSteps[j] : null;
                if (ms == null || (ev != null && (ev.CreatedAt ?? DateTime.MinValue) <= (ms.CreatedAt ?? DateTime.MinValue)))
                {
                    merged.Add(ev);
                    j++;
                }
                else
                {
                    merged.Add(ms);
                    i++;
                }
            }

            // 轮号回填：事件继承合并位置处的当前轮（user 步骤在其 walk 期已带轮号）。
            int curTurn = 0;
            foreach (var s in merged)
            {
                if (s.FromMessage && s.Kind == TraceStepKind.User) curTurn = s.TurnIndex;
                else if (!s.FromMessage) s.TurnIndex = curTurn;
            }

            trace.Steps.Clear();
            trace.Steps.AddRange(merged);
        }

        /// <summary>轮末尾注（builder 侧生成，弹窗只渲染）："耗时（derived 标 ≈）· tokens"。dsh 毫秒/秒格式。</summary>
        private static void AssignTurnMetaText(ConversationTrace trace)
        {
            foreach (var turn in trace.TurnList)
            {
                var parts = new List<string>();
                long? ms = turn.Stats?.DurationMs ?? turn.DerivedDurationMs;
                if (ms.HasValue)
                    parts.Add((turn.Stats == null ? "≈" : "") + FmtDurationMs(ms.Value));
                long tokens = 0;
                if (turn.Stats != null)
                    tokens = (turn.Stats.TotalInputTokens > 0 ? turn.Stats.TotalInputTokens : turn.Stats.PromptTokens)
                             + turn.Stats.CompletionTokens;
                if (tokens > 0)
                    parts.Add(RunMetricsText.FmtTokensCompact(tokens) + " tok");

                TraceStep last = null;
                for (int i = trace.Steps.Count - 1; i >= 0; i--)
                {
                    if (trace.Steps[i].TurnIndex == turn.Index) { last = trace.Steps[i]; break; }
                }
                if (last != null && parts.Count > 0)
                    last.MetaText = string.Join(" · ", parts);
            }
        }

        public static string FmtDurationMs(long ms)
        {
            if (ms < 1000) return ms + " 毫秒";
            decimal sec = ms / 1000m;
            return sec.ToString(sec < 10m ? "F2" : "F1", System.Globalization.CultureInfo.InvariantCulture) + " 秒";
        }

        /// <summary>中断轮兜底：无 Stats 的轮用相邻时间锚差值近似（秒级精度，展示标 ≈）。</summary>
        private static void FinalizeDurations(ConversationTrace trace)
        {
            var turnList = trace.TurnList;
            for (int i = 0; i < turnList.Count; i++)
            {
                var t = turnList[i];
                if (t.Stats != null || !t.StartedAt.HasValue) continue;
                DateTime? end = i + 1 < turnList.Count ? turnList[i + 1].StartedAt : trace.LastAt;
                if (end.HasValue && end.Value >= t.StartedAt.Value)
                    t.DerivedDurationMs = (long)(end.Value - t.StartedAt.Value).TotalMilliseconds;
            }
        }

        private static void Summarize(ConversationTrace trace)
        {
            foreach (var t in trace.TurnList)
            {
                trace.ToolCalls += t.Tools.Count;
                trace.ErrorCount += t.Tools.Count(s => s.IsError); // 错误按步骤计（与聚合列口径一致）
                if (t.Stats == null) continue;
                trace.Turns++;
                trace.TotalMs += t.Stats.DurationMs;
                trace.TotalInputTokens += t.Stats.TotalInputTokens > 0
                    ? t.Stats.TotalInputTokens : t.Stats.PromptTokens;
                trace.TotalCompletionTokens += t.Stats.CompletionTokens;
                trace.TotalCacheHitTokens += t.Stats.TotalCacheHitTokens;
            }
        }

        private static long? ParseMetaMs(string meta)
        {
            if (string.IsNullOrEmpty(meta)) return null;
            try
            {
                using var doc = JsonDocument.Parse(meta);
                if (doc.RootElement.TryGetProperty("ms", out var ms) && ms.ValueKind == JsonValueKind.Number)
                    return (long)ms.GetDouble();
            }
            catch { }
            return null;
        }

        private static bool? ParseMetaError(string meta)
        {
            if (string.IsNullOrEmpty(meta)) return null;
            try
            {
                using var doc = JsonDocument.Parse(meta);
                if (doc.RootElement.TryGetProperty("err", out var err) && err.ValueKind == JsonValueKind.True)
                    return true;
            }
            catch { }
            return null;
        }

        private static string Truncate(string s, int limit)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Length <= limit ? s : s.Substring(0, limit) + "...";
        }
    }
}

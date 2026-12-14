using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WinAgent.Core.Models
{
    public enum MessageRole { User, Assistant, System, Tool }
    public enum TimelineBlockType { Thinking, Tool, Text, Stats, Todo }

    /// <summary>todo_write 清单条目（P2）：status ∈ pending | in_progress | completed；
    /// priority ∈ high | medium | low（2026-10-09 对齐 ZCode TodoWrite，缺失/非法回退 medium）。</summary>
    public class TodoItem
    {
        public string Content { get; set; }
        public string Status { get; set; }
        public string Priority { get; set; } = "medium";
    }

    // ── Legacy types (kept for persistence compat) ──

    public class ToolCallItem
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public string Arguments { get; set; }
        public string Status { get; set; } = "running";
        public string ResultBody { get; set; }
        public bool Expanded { get; set; }
        public int MarkdownOffset { get; set; } = -1;
        public List<string> CachedResultLines { get; set; }
    }

    public class ContentBlock
    {
        public List<LayoutLine> Lines { get; set; } = new List<LayoutLine>();
        public int? ToolCallIndex { get; set; }
        public int? TimelineBlockIndex { get; set; }
        public int TotalHeight { get; set; }
    }

    public class LayoutLine
    {
        public int Y { get; set; }
        public int Height { get; set; }
        public List<LayoutSegment> Segments { get; set; } = new List<LayoutSegment>();
        public Color? BackColor { get; set; }
        public float StrokeWidth { get; set; } = 1f;
        public object Tag { get; set; }
    }

    public class LayoutSegment
    {
        public string Text { get; set; }
        public Font Font { get; set; }
        public Color ForeColor { get; set; }
        public Color? BackColor { get; set; }
        public bool IsLink { get; set; }
        public string LinkUrl { get; set; }
        public RectangleF Bounds { get; set; }
        public object Tag { get; set; }
    }

    // ── Timeline block (primary model for new messages) ──

    /// <summary>
    /// 合并组内单次工具调用的状态（连续同名工具调用合并成一张卡片时，每次调用一节）。
    /// 仅运行时渲染模型，不持久化；历史重载时由相邻同名合并重建。
    /// </summary>
    public class ToolSubCall
    {
        public string Arguments { get; set; }
        public string Status { get; set; } = "running";
        public string Result { get; set; }
    }

    public class TimelineBlock
    {
        public TimelineBlockType Type { get; set; }

        // Thinking
        public string ThinkingContent { get; set; }
        public bool ThinkingExpanded { get; set; } = true;

        // ── 卡片正文换行态（thinking 思考内容 / tool 工具结果共用，运行时标记不持久化）──
        // null=未设置(新卡，取 UI 会话偏好作初值)；用户点卡片头部的「换行」钮后落值，
        // 流式增量更新与 Rebuild 都带着模型走，切换状态不因重建丢失。
        [JsonIgnore] public bool? BodyWrap { get; set; }
        // 思考内容是否正在流式输出（运行时标记，不持久化）：
        // 折叠直播行用它判定标题行显示"当前输出行"还是恢复静态"思考"标题。
        // 由 ChatHostControl 在思考 chunk 到达时置 true、思考阶段结束/定稿时置 false。
        [JsonIgnore] public bool ThinkingStreaming { get; set; }
        // 所属的单次 LLM 流式响应轮（运行时标记，不持久化）。
        // 少数 OpenAI-compatible 服务会在同一响应内交错 content/reasoning_content；
        // 该标记让 UI 只在同轮内复用思考卡，工具调用后的新一轮仍生成独立思考卡。
        [JsonIgnore] public int StreamingResponseRound { get; set; }

        // Tool
        public string ToolName { get; set; }
        /// <summary>对应 LLM tool_call id（运行时标记，不持久化）：子智能体事件按此路由到本卡。</summary>
        [JsonIgnore] public string ToolCallId { get; set; }
        public string ToolDisplayName { get; set; }
        public string ToolArguments { get; set; }
        public string ToolStatus { get; set; } = "running";
        public string ToolResult { get; set; }
        public bool ToolExpanded { get; set; }
        // 用户是否手动切换过该卡片的展开态（运行时标记，不持久化）：
        // tool 展开 auto 模式完成时若已手动切换则跳过自动折叠，尊重用户状态。
        [JsonIgnore] public bool ToolExpandUserToggled { get; set; }

        // ── 子智能体嵌套时间线（方案三 2026-09-14，运行时渲染模型，不持久化——重载后
        //    depute 卡降级为仅报告正文，与"原料用完即弃"一致）──
        // 子块直接复用 TimelineBlock 三型：Thinking=子思考直播预览行 / Tool=子工具紧凑行 /
        // Text=子文本流区（尾部窗口化）。非 null 即视为 depute 卡，正文渲染为嵌套容器+结果框。
        [JsonIgnore] public List<TimelineBlock> SubAgentChildren { get; set; }
        // 嵌套容器头部摘要行（"子智能体 · 第 N 轮…" / 完成后 "✓ 6 轮 · 213s"）。
        [JsonIgnore] public string SubAgentSummary { get; set; }

        // ── 连续同名工具调用合并组（运行时渲染模型，不持久化）──
        // null/空 → 单次调用，ToolArguments/ToolStatus/ToolResult 字段直接生效；
        // 非空 → 连续同名调用合成一张卡片：标题显示 "×N"，正文按次分节展示参数与结果。
        // 由流式路径(上一张同名卡片完成时把新调用并入)和历史重载(相邻同名合并)构建。
        [JsonIgnore] public List<ToolSubCall> ToolSubCalls { get; set; }
        [JsonIgnore] public int ToolCallCount => ToolSubCalls != null ? ToolSubCalls.Count : 1;
        [JsonIgnore] public bool IsToolGroup => ToolSubCalls != null && ToolSubCalls.Count > 0;

        // ── 权限确认卡片（复刻 Claude Code 内嵌权限卡片）──
        // 复用 Tool 类型（权限卡片本质是工具调用的前置确认），用 PermissionStatus != null 区分渲染。
        // 值：null（非权限卡）/ "pending"（等待用户）/ "allowed"（已允许）/ "denied"（已拒绝）。
        // 由 AgentLoop 的 onRequestPermission 回调渲染，用户点按钮后 UpdatePermissionCard 改色。
        public string PermissionStatus { get; set; }
        // 风险说明（如"⚠️ 不可逆操作"），由 PermissionEvaluator 生成，显示在卡片正文。
        public string PermissionReason { get; set; }
        // 权限卡片的工具调用 ID（AgentLoop 传来，按钮点击时回传定位用）。不持久化。
        [JsonIgnore] public string PermissionToolCallId { get; set; }

        // ── 文件编辑条目统计（ZCode 式编辑卡标题 +N −N，2026-10-05；运行时标记，不持久化）──
        // null=未算。富标题构建时算一次写回：块对象跨 Rebuild 存活，流式期间整消息
        // Rebuild（~33-50ms 节流）不重算。参数解析失败不缓存——快速失败重试成本可忽略
        // （贵的是 LineDiff，成功路径必缓存）。参数即真源，回放重建同口径。
        [JsonIgnore] public int? FileEditStatsAdded { get; set; }
        [JsonIgnore] public int? FileEditStatsRemoved { get; set; }

        // ── 思考时长（P1，2026-10-05 用户定稿 live-only；运行时标记，不持久化——
        //    历史 blocks 无块级思考起止时间，回放标题退化为无时长，README v1 边界注明）──
        // 建卡时（首个 reasoning chunk）记起点；CompleteRoundThinking 定稿毫秒差（只记一次）。
        [JsonIgnore] public DateTime? ThinkingStartedUtc { get; set; }
        // 最后一个思考 chunk 的到达时刻（F-D，2026-10-22 自 源工程 同步）：跨轮收尾的
        // 孤儿思考卡用它结算时长，不把等待下一轮 LLM 请求的空闲计入"思考了多久"。
        // 建卡/每次追加时刷新。
        [JsonIgnore] public DateTime? ThinkingLastDeltaUtc { get; set; }
        [JsonIgnore] public int? ThinkingDurationMs { get; set; }

        // Text
        public string TextContent { get; set; }

        // ── Stats（会话统计 P1：轮定稿统计行，仅本轮最终 assistant 消息携带；回放由
        //    HistoryMessageBuilder 从持久化 stats 块重建，live 由 ChatHostControl.AppendTurnStats 追加）──
        /// <summary>统计行文本（Segments 全形态：速度·LLM·工具×N·思考×N·总量·耗时·命中…·模型）。</summary>
        public string StatsText { get; set; }
        /// <summary>结构化定稿指标（ToolTip 明细卡数据源；null=旧会话仅有 text）。</summary>
        public WinAgent.Core.Agent.TurnStats StatsMetrics { get; set; }

        // ── Todo（P2 todo_write 清单块；live 由 ChatHostControl.UpdateTodoBlock 写入，
        //    回放由 HistoryMessageBuilder 从持久化 todo 块重建）──
        public List<TodoItem> TodoItems { get; set; }

        // ── 流式累积缓冲 ──
        // 流式输出期间逐 chunk 追加，避免每次 string += 的 O(n) 拷贝与 GC 压力。
        // 仅在刷新(Rebuild)前一次性 ToString() 写回 TextContent。
        [JsonIgnore] public System.Text.StringBuilder TextBuffer { get; set; }

        // ── Layout cache ──
        [JsonIgnore] public List<LayoutLine> CachedLayout { get; set; }
        [JsonIgnore] public List<string> CachedWrappedLines { get; set; }
        [JsonIgnore] public int MeasuredHeight { get; set; }

        /// <summary>候选块是否可并入名为 toolName 的工具组（同为普通工具卡、同名；权限卡片不参与）。</summary>
        public static bool CanMergeToolBlock(TimelineBlock block, string toolName)
        {
            if (block == null || block.Type != TimelineBlockType.Tool) return false;
            if (!string.IsNullOrEmpty(block.PermissionStatus)) return false;
            return string.Equals(block.ToolName, toolName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>聚合组状态：任一失败 → error；仍有执行中 → running；否则 ok。</summary>
        public static string AggregateToolStatus(IList<ToolSubCall> subCalls)
        {
            if (subCalls == null || subCalls.Count == 0) return "ok";
            bool anyError = false, anyRunning = false;
            for (int i = 0; i < subCalls.Count; i++)
            {
                var s = subCalls[i];
                if (string.Equals(s != null ? s.Status : null, "error", StringComparison.OrdinalIgnoreCase)) anyError = true;
                else if (string.Equals(s != null ? s.Status : null, "running", StringComparison.OrdinalIgnoreCase)) anyRunning = true;
            }
            if (anyError) return "error";
            return anyRunning ? "running" : "ok";
        }

        /// <summary>
        /// 就地合并时间线中相邻的同名工具块：第一块承载组(ToolSubCalls)，其余块移除。
        /// 用于历史重载，与流式路径的"上一张同名卡片完成时并入新调用"保持同一视觉模型。
        /// </summary>
        public static void MergeConsecutiveToolBlocks(List<TimelineBlock> timeline)
        {
            if (timeline == null) return;
            for (int i = 0; i < timeline.Count; )
            {
                var first = timeline[i];
                if (first == null || first.Type != TimelineBlockType.Tool
                    || !string.IsNullOrEmpty(first.PermissionStatus))
                {
                    i++;
                    continue;
                }
                int j = i + 1;
                while (j < timeline.Count && CanMergeToolBlock(timeline[j], first.ToolName))
                    j++;
                if (j - i > 1)
                {
                    var subCalls = new List<ToolSubCall>(j - i);
                    for (int k = i; k < j; k++)
                    {
                        var src = timeline[k];
                        subCalls.Add(new ToolSubCall
                        {
                            Arguments = src.ToolArguments,
                            Status = src.ToolStatus,
                            Result = src.ToolResult
                        });
                    }
                    first.ToolSubCalls = subCalls;
                    first.ToolStatus = AggregateToolStatus(subCalls);
                    first.ToolResult = subCalls[subCalls.Count - 1] != null ? subCalls[subCalls.Count - 1].Result : null;
                    timeline.RemoveRange(i + 1, j - i - 1);
                }
                i++;
            }
        }
    }

    // ── Message ──

    /// <summary>消息附件的展示元数据（2026-11-04 折叠展开标准机制：气泡附件行点击预览用；
    /// 路径持久——引用文件在 spills\quotes（不滚动清理）、图片在 attachments 目录、@文件在原位）。</summary>
    public sealed class MessageAttachment
    {
        /// <summary>显示标题（=芯片 Display，如「引用 · 查询 3 · 算子 X」）。</summary>
        public string Title { get; set; }
        /// <summary>磁盘路径（Skill=空——预览走形态说明）。</summary>
        public string FilePath { get; set; }
        /// <summary>"file" | "image" | "skill"（ComposerAttachmentKind 小写）。</summary>
        public string Kind { get; set; }
    }

    public class MessageItem
    {
        public MessageRole Role { get; set; }
        public string RawMarkdown { get; set; }
        public string ModelName { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.Now;

        // ── 附件展示元数据（2026-11-04 折叠展开标准机制：气泡附件行/点击预览；落库 attachments 列，
        //    回放重建——带此列表时渲染层剥离 RawMarkdown 尾部的 📎/🖼/⚡ 摘要行防重复显示）──
        public List<MessageAttachment> Attachments { get; set; }

        // ── 长消息折叠展开态（运行时浏览姿态，不持久化——回放默认折叠；WorkFoldExpanded 同位先例）──
        [JsonIgnore] public bool LongTextExpanded { get; set; }

        // ── 附件行内联展开态（2026-11-04 用户裁定：面板内展开收缩，非弹浮层；key=FilePath/Title，
        //    运行时记忆不落库——回放默认收起，与 LongTextExpanded 同口径）──
        [JsonIgnore] public System.Collections.Generic.HashSet<string> ExpandedAttachments { get; set; }

        // ── 流式累积缓冲(RawMarkdown + ThinkingContent 各用独立缓冲，避免相互污染) ──
        [JsonIgnore] public System.Text.StringBuilder MarkdownBuffer { get; set; }
        [JsonIgnore] public System.Text.StringBuilder ThinkingBuffer { get; set; }

        // ── Timeline (primary for new messages; null → legacy path) ──
        public List<TimelineBlock> Timeline { get; set; }

        // ── 工作过程折叠（ZCode 式"已工作 X"折叠块，2026-10-04；运行时标记，不持久化）──
        // 定稿/回放渲染时，[0..最后一个工具块]（思考/工具卡/中间文字）折进一个折叠头，
        // 其后只显示轮末最终回答。null=用户从未切换过（默认折叠）；用户点折叠头后记忆
        // 展开偏好，Rebuild（换肤/改宽）不丢。回放重载恢复默认折叠（同 ThinkingExpanded 口径）。
        [JsonIgnore] public bool? WorkFoldExpanded { get; set; }

        // ── Legacy fields (populated alongside Timeline for persistence compat) ──
        public string ThinkingContent { get; set; }
        public bool ThinkingExpanded { get; set; } = true;
        public List<string> CachedThinkingLines { get; set; }

        public List<ToolCallItem> ToolCalls { get; set; }

        // ── Render cache ──
        public List<LayoutLine> CachedLayout { get; set; }
        public List<ContentBlock> CachedBlocks { get; set; }
        public Size MeasuredSize { get; set; }
        public bool LayoutDirty { get; set; } = true;

        public bool IsUser => Role == MessageRole.User;
        public bool IsTool => Role == MessageRole.Tool;

        public string PlainText => StripMarkdown(RawMarkdown);

        private static string StripMarkdown(string md)
        {
            if (string.IsNullOrEmpty(md)) return "";
            var text = Regex.Replace(md, @"#{1,6}\s+", "");
            text = Regex.Replace(text, @"\*\*(.+?)\*\*", "$1");
            text = Regex.Replace(text, @"\*(.+?)\*", "$1");
            text = Regex.Replace(text, @"`(.+?)`", "$1");
            text = Regex.Replace(text, @"\[(.+?)\]\(.+?\)", "$1");
            text = Regex.Replace(text, @"^[\>\|]\s?", "", RegexOptions.Multiline);
            return text.Trim();
        }
    }
}

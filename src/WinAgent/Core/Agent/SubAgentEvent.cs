namespace WinAgent.Core.Agent
{
    /// <summary>子智能体运行事件种类（方案三·嵌套实时时间线，2026-09-14）。</summary>
    public enum SubAgentEventKind
    {
        /// <summary>一轮 LLM 请求开始（每轮各触发一次）。</summary>
        RoundStart,
        /// <summary>子工具调用发起（参数摘要随行）。</summary>
        ToolStart,
        /// <summary>子工具调用完成（含耗时；拒绝执行路径无配对 ToolStart）。</summary>
        ToolDone,
        /// <summary>子正文增量段（经子 StreamingBatcher 50ms 攒批）。</summary>
        TextDelta,
        /// <summary>子思考增量段（攒批同上）。</summary>
        ReasoningDelta,
        /// <summary>子 run 结束（成功/失败/取消统一收口，携带摘要行文本）。</summary>
        Finished,
    }

    /// <summary>
    /// 子智能体运行事件（实时渲染通道）。SubAgentRunner 发射 → SubAgentServices.EventSink →
    /// ChatPane（UI 线程 + 代际守卫）→ ChatHostControl.UpdateSubAgentTimeline → depute 工具卡内
    /// 嵌套时间线。零字节进主会话上下文；sink 异常由发射侧吞掉（渲染失败不影响子 run）。
    /// </summary>
    public sealed class SubAgentEvent
    {
        public SubAgentEventKind Kind;
        /// <summary>发起本次子 run 的主线工具调用 id（AgentLoop 在 EventSink 包装层盖章；
        /// UI 据此把事件路由到对应的 depute 卡——同轮多委派时不得串卡，2026-10-02）。</summary>
        public string CallId;
        public int Round;
        /// <summary>ToolStart/ToolDone：工具名（ToolDone 的拒绝路径可能为 null）。</summary>
        public string ToolName;
        /// <summary>ToolStart：参数 JSON 摘要（≤60 字符）。</summary>
        public string ArgsDigest;
        /// <summary>ToolDone：耗时毫秒。</summary>
        public long ElapsedMs;
        /// <summary>ToolDone：结果摘要（UI 视图，首 ~600 字符 + 总长标注；子工具卡正文用，2026-09-14）。</summary>
        public string ResultDigest;
        /// <summary>ToolDone/Finished：是否出错。</summary>
        public bool IsError;
        /// <summary>Text/Reasoning：本批增量文本。</summary>
        public string Text;
        /// <summary>Finished：摘要行文本（如 "✓ 6 轮 · 213s"）。</summary>
        public string Summary;
    }
}

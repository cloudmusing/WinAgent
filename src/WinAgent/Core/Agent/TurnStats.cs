namespace WinAgent.Core.Agent
{
    /// <summary>
    /// 一次 turn（用户一轮对话）的定稿运行指标，结构化持久化（stats 块的 metrics 字段）。
    /// 当前渲染只用 text 短行；metrics 保留数据完整性（导出/排障/未来明细面板），旧版 stats
    /// 块只有 text 无 metrics → 解析端容忍缺失。
    /// </summary>
    public sealed class TurnStats
    {
        public string Model { get; set; }
        /// <summary>turn 墙钟（用户发送→结束，含工具时间与权限等待）。</summary>
        public long DurationMs { get; set; }
        /// <summary>纯 LLM 时间：Σ(请求发出→流结束)，含各轮 TTFT，不含工具间隙。</summary>
        public double LlmMs { get; set; }
        /// <summary>工具时间：Σ(工具轮开始→结束)，含权限确认等待。</summary>
        public double ToolMs { get; set; }
        /// <summary>Σ生成窗口（速度分母）。</summary>
        public double DecodeMs { get; set; }
        /// <summary>思考时间：Σ(reasoning 阶段时长)。</summary>
        public double ReasoningMs { get; set; }
        /// <summary>首 token 用时（首个有记录的轮）。</summary>
        public long TtftMs { get; set; }
        public bool HasTtft { get; set; }
        /// <summary>平均输出速度（Σ输出token ÷ Σ生成窗口，排除 TTFT 与工具间隙）。</summary>
        public double TokensPerSecond { get; set; }
        public int PromptTokens { get; set; }
        public int CacheHitTokens { get; set; }
        /// <summary>Σ各轮输入/缓存命中（计费口径）。旧持久化数据无此字段=0，
        /// 消费方回退用 PromptTokens/CacheHitTokens（旧口径：最后一轮）。</summary>
        public long TotalPromptTokens { get; set; }
        public long TotalCacheHitTokens { get; set; }
        /// <summary>归一化后的 Σ各轮总输入（含命中部分）。旧数据=0 时回退 TotalPromptTokens。</summary>
        public long TotalInputTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int ReasoningTokens { get; set; }
        public int ToolCalls { get; set; }
        public int ReasoningRounds { get; set; }
        /// <summary>LLM 请求轮数（deepseek-harness 的 steps）。</summary>
        public int RequestCount { get; set; }

        public static TurnStats FromSnapshot(string model, RunMetricsSnapshot s)
        {
            if (s == null) return null;
            return new TurnStats
            {
                Model = model,
                DurationMs = s.ElapsedMs,
                LlmMs = s.LlmMs,
                ToolMs = s.ToolMs,
                DecodeMs = s.DecodeMs,
                ReasoningMs = s.ReasoningMs,
                TtftMs = s.TtftMs,
                HasTtft = s.HasTtft,
                TokensPerSecond = s.AvgTps,
                PromptTokens = s.LastPromptTokens,
                CacheHitTokens = s.LastCacheHitTokens,
                TotalPromptTokens = s.TotalPromptTokens,
                TotalCacheHitTokens = s.TotalCacheHitTokens,
                TotalInputTokens = s.TotalInputTokens,
                CompletionTokens = s.TotalCompletionTokens,
                ReasoningTokens = s.ReasoningTokensTotal,
                ToolCalls = s.ToolCalls,
                ReasoningRounds = s.ReasoningRounds,
                RequestCount = s.RequestCount
            };
        }
    }
}

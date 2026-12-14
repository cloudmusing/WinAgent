using System;
using System.Diagnostics;
using WinAgent.Core.Llm;

namespace WinAgent.Core.Agent
{
    /// <summary>RunMetrics 某一时刻的读数快照（UI 线程每秒读取渲染；在 lock 内构建，出锁后只读）。</summary>
    public sealed class RunMetricsSnapshot
    {
        /// <summary>turn 已开始但首次 LLM 请求未发出（系统提示/工作簿上下文采集期）。</summary>
        public bool IsPreparing;
        /// <summary>本轮请求已发出、尚未收到首个内容事件（typing dots 阶段）。</summary>
        public bool IsWaitingFirstToken;
        /// <summary>本轮流式输出中（已过首 token）。</summary>
        public bool IsStreaming;
        public long PreparingMs;
        public long WaitingMs;
        /// <summary>TTFT——取首个有记录的轮（deepseek-harness 口径：turn 的 lowest-step 读数；
        /// 第一轮反映模型对用户消息的初始响应速度，后续轮 prefill 含工具结果本就更长，混入会失真）。</summary>
        public long TtftMs;
        public bool HasTtft;
        /// <summary>Σ(各轮 请求发出→流结束)——纯 LLM 墙钟（含各轮 TTFT，不含工具间隙）。</summary>
        public double LlmMs;
        /// <summary>Σ(工具轮 开始→结束)——含权限确认等待（deepseek-harness 的 tool/call→tool/result 口径）。</summary>
        public double ToolMs;
        /// <summary>Σ(各轮生成窗口 = 流结束 − 首 token)——速度的分母，已存快照供会话级直接累计。</summary>
        public double DecodeMs;
        /// <summary>思考时间：Σ(reasoning 阶段时长)。阶段 = 首个 reasoning delta → 同轮首个 text delta
        /// （或流结束/重试）；纯思考轮（无正文直奔工具）按 首reasoning→流结束 计。含开放中的阶段。</summary>
        public double ReasoningMs;
        /// <summary>累计内容 chunk 数（OpenAI 流式协议 1 chunk ≈ 1 token，估算；流末被真实 usage 覆盖）。</summary>
        public int EstimatedTokens;
        /// <summary>当前轮 chunk 数 ÷ 当前轮已生成窗口（首 token 起）。</summary>
        public double LiveTps;
        /// <summary>累计平均速率（流式显示用）：(已入账输出 token + 当前轮 chunk 估算) ÷ (已入账生成窗口 + 当前轮已生成时长)。</summary>
        public double RunningTps;
        /// <summary>Σ(各轮 completion_tokens) ÷ Σ(各轮生成窗口)。生成窗口 = 流结束 − 首 token，分母天然排除 TTFT 与工具执行间隙。</summary>
        public double AvgTps;
        public int TotalCompletionTokens;
        /// <summary>最近一轮输入 token（工具循环每轮重发全上下文，累计会重复计数，取最近一轮口径）。</summary>
        public int LastPromptTokens;
        public int LastCacheHitTokens;
        /// <summary>Σ各轮输入 token（计费口径——每轮重发全上下文，各轮输入都计费；
        /// 总Token/命中率/命中/未命中用累计值，LastXxx 仅保留给上下文场景）。</summary>
        public long TotalPromptTokens;
        public long TotalCacheHitTokens;
        /// <summary>归一化后的 Σ各轮总输入（含命中部分）——总Token/命中率/未命中的正确分母。</summary>
        public long TotalInputTokens;
        public int ReasoningTokensTotal;
        public int ReasoningRounds;
        public int ToolCalls;
        public int RequestCount;
        /// <summary>turn 开始至今的总耗时。</summary>
        public long ElapsedMs;
    }

    /// <summary>
    /// 单轮用户对话（turn）的运行指标聚合器：TTFT / token 速度 / 思考轮数 / 工具次数 / token 用量。
    ///
    /// 口径（联网核实 + deepseek-harness 源码对照，见 docs/plans/2026-09-10-run-metrics.md）：
    ///   TTFT = 请求发出 → 首个内容事件（text 或 reasoning delta——思考型模型终点是首个思考 token）；
    ///         轮级取首个有记录的轮（deepseek-harness turn-metrics.ts 的 firstStep 口径）；
    ///   生成速度 = Σ(各轮 completion_tokens) ÷ Σ(各轮生成窗口)，生成窗口 = 流结束 − 首 token 到达，
    ///         分母排除 TTFT；工具执行发生在两轮流式之间，天然不入分母；
    ///   LLM 时间 = Σ(请求发出→流结束)；工具时间 = Σ(工具轮开始→结束，含权限等待)。
    ///
    /// 线程模型：AgentLoop worker 线程单写，UI Timer 读 Snapshot()，内部 lock（临界区仅字段读写）。
    /// 时钟注入：默认 Stopwatch.GetTimestamp()，测试注入假时钟（.NET 4.7.2 无 TimeProvider，
    /// TTFT/生成窗口口径断言必须靠可控时钟，不能真 sleep）。
    /// </summary>
    public sealed class RunMetrics
    {
        private readonly Func<long> _clock;
        private readonly long _startTicks;
        private readonly object _lock = new object();

        // ── 轮内状态（每次 LLM 请求一个"轮"）──
        private long _roundStartTicks;
        private long? _firstTokenTicks;
        private long? _streamEndTicks;
        private int _chunkCount;
        private bool _roundStreaming;
        // 工具轮计时（串行，无嵌套）：foreach 工具调用开始→ToolDone（含权限确认等待）。
        private long? _toolRoundStartTicks;
        // 思考阶段计时：首个 reasoning delta → 同轮首个 text delta / 流结束 / 重试。
        private long? _reasoningPhaseStartTicks;
        private double _reasoningMs;

        // ── turn 级聚合 ──
        private long _totalCompletionTokens;
        private double _totalGenerationMs;
        private long _ttftMs;
        private bool _hasTtft;
        private int _ttftRound;                      // 记录 TTFT 的轮号（0=尚未记录）
        private double _llmMs;
        private double _toolMs;
        private int _lastPromptTokens;
        private int _lastCacheHitTokens;
        private long _totalPromptTokens;
        private long _totalCacheHitTokens;
        private long _totalInputTokens;   // 归一化后的 Σ各轮总输入（含命中部分）
        private int _reasoningTokensTotal;
        private int _reasoningRounds;
        private int _toolCalls;
        private int _requestCount;
        private int _estimatedTokensTotal;

        public RunMetrics(Func<long> clock = null)
        {
            _clock = clock ?? Stopwatch.GetTimestamp;
            _startTicks = _clock();
        }

        /// <summary>一次 LLM 流式请求开始（AgentLoop 的 onResponseStart 处）。</summary>
        public void OnRequestStart()
        {
            lock (_lock)
            {
                _requestCount++;
                _roundStartTicks = _clock();
                _firstTokenTicks = null;
                _streamEndTicks = null;
                _chunkCount = 0;
                _roundStreaming = true;
            }
        }

        /// <summary>
        /// 首个内容事件（text/reasoning delta）。轮内幂等；OnRetry 后重新武装——
        /// retry 后到达的首 token 才是用户感知首字，其 TTFT 含重试等待（用户感知口径）。
        /// 只在首个有记录的轮锁定 TTFT（deepseek-harness firstStep 口径）：记录轮的重试会重录
        /// （重试等待计入），非记录轮的首 token 不覆盖。
        /// </summary>
        public void OnFirstToken()
        {
            lock (_lock) { OnFirstTokenLocked(); }
        }

        /// <summary>每个内容 update（≈1 token 估算）。OnTextChunk/OnReasoningChunk 的公共底座。</summary>
        public void OnStreamChunk()
        {
            lock (_lock) { _chunkCount++; }
        }

        /// <summary>正文 delta：计数 + 关闭思考阶段（若有）。</summary>
        public void OnTextChunk()
        {
            lock (_lock)
            {
                OnFirstTokenLocked();
                _chunkCount++;
                CloseReasoningPhaseLocked();
            }
        }

        /// <summary>思考 delta：计数 + 开启思考阶段（若未开启）。</summary>
        public void OnReasoningChunk()
        {
            lock (_lock)
            {
                OnFirstTokenLocked();
                _chunkCount++;
                if (_reasoningPhaseStartTicks == null)
                    _reasoningPhaseStartTicks = _clock();
            }
        }

        private void CloseReasoningPhaseLocked()
        {
            if (_reasoningPhaseStartTicks.HasValue)
            {
                _reasoningMs += TicksToMs(_clock() - _reasoningPhaseStartTicks.Value);
                _reasoningPhaseStartTicks = null;
            }
        }

        /// <summary>OnFirstToken 的无锁内核（调用方持锁）。</summary>
        private void OnFirstTokenLocked()
        {
            if (!_roundStreaming || _firstTokenTicks != null) return;
            _firstTokenTicks = _clock();
            if (_ttftRound == 0 || _ttftRound == _requestCount)
            {
                _ttftMs = (long)TicksToMs(_firstTokenTicks.Value - _roundStartTicks);
                _ttftRound = _requestCount;
                _hasTtft = true;
            }
        }

        /// <summary>流枚举结束（每轮一次；枚举抛异常路径不触发，由 UI 停表兜底）。LLM 时间在此入账。</summary>
        public void OnStreamEnd()
        {
            lock (_lock)
            {
                if (!_roundStreaming) return;
                _roundStreaming = false;
                _streamEndTicks = _clock();
                // _roundStartTicks 恒有效（_roundStreaming 只在 OnRequestStart 后为 true），
                // 不做正值守卫——假时钟起点为 0 是合法时间戳。
                _llmMs += TicksToMs(_streamEndTicks.Value - _roundStartTicks);
                // 纯思考轮（无正文收尾）：思考阶段到流结束为止。
                CloseReasoningPhaseLocked();
            }
        }

        /// <summary>
        /// 一轮流式请求收尾。usage 可为 null（部分 provider 不发）——该轮仍计轮数/思考，
        /// token 量用 chunk 估算补位，速度聚合不中断。
        /// </summary>
        public void OnRoundComplete(bool hadReasoning, Usage usage)
        {
            lock (_lock)
            {
                if (hadReasoning) _reasoningRounds++;
                if (usage != null)
                {
                    _totalCompletionTokens += usage.CompletionTokens;

                    // ── 口径归一化（GLM coding 实测暴露）──
                    // 两种厂商语义：OpenAI/DeepSeek 式 prompt=总输入（含缓存，hit≤prompt）；
                    // Anthropic/GLM-coding 式 prompt=未缓存输入（hit 可 > prompt）。
                    // 按每轮实测归一：hit>prompt → 输入=prompt+hit；否则输入=prompt。
                    int roundHit = usage.PromptCacheHitTokens;
                    int roundInput = usage.PromptTokens;
                    if (roundHit > roundInput) roundInput += roundHit;
                    _totalInputTokens += roundInput;
                    _totalCacheHitTokens += roundHit;
                    _totalPromptTokens += usage.PromptTokens;
                    _lastPromptTokens = usage.PromptTokens;
                    _lastCacheHitTokens = usage.PromptCacheHitTokens;
                    _reasoningTokensTotal += usage.ReasoningTokens;
                }
                else if (_chunkCount > 0)
                {
                    _totalCompletionTokens += _chunkCount;
                }
                _estimatedTokensTotal += _chunkCount;

                // 生成窗口：首 token → 流结束。两端齐全才计入（缺首 token 的极短流跳过）。
                var end = _streamEndTicks ?? _clock();
                if (_firstTokenTicks.HasValue && end > _firstTokenTicks.Value)
                    _totalGenerationMs += TicksToMs(end - _firstTokenTicks.Value);
            }
        }

        /// <summary>一轮工具处理开始（foreach 每个工具调用入口，含权限确认等待——deepseek 的 call→result 口径）。</summary>
        public void OnToolRoundStart()
        {
            lock (_lock) { _toolRoundStartTicks = _clock(); }
        }

        /// <summary>一轮工具处理结束（ToolDone 处，含权限拒绝/幻觉工具名的短路路径）。工具时间在此入账。</summary>
        public void OnToolRoundEnd()
        {
            lock (_lock)
            {
                if (_toolRoundStartTicks.HasValue)
                {
                    _toolMs += TicksToMs(_clock() - _toolRoundStartTicks.Value);
                    _toolRoundStartTicks = null;
                }
            }
        }

        /// <summary>实际执行了一次工具调用（权限拒绝/幻觉工具名不计——埋点位于权限关卡之后）。</summary>
        public void OnToolExecuted()
        {
            lock (_lock) { _toolCalls++; }
        }

        /// <summary>
        /// 流被中断即将重试：丢弃半截内容估算（chunk 清零），重新武装首 token 标记；
        /// 记录 TTFT 的轮若正是本轮则解锁重录（重试等待计入 TTFT 是用户感知口径）。
        /// </summary>
        public void OnRetry()
        {
            lock (_lock)
            {
                _chunkCount = 0;
                _firstTokenTicks = null;
                _roundStreaming = true;
                // 重试等待不是思考：开放中的思考阶段先收口（已流出的思考时间保留）。
                CloseReasoningPhaseLocked();
                if (_ttftRound == _requestCount)
                {
                    _ttftRound = 0;
                    _hasTtft = false;
                }
            }
        }

        public RunMetricsSnapshot Snapshot()
        {
            lock (_lock)
            {
                var now = _clock();
                bool preparing = _requestCount == 0;
                bool waiting = !preparing && _roundStreaming && _firstTokenTicks == null;
                bool streaming = !preparing && _roundStreaming && _firstTokenTicks != null;

                double liveTps = 0;
                double curWindowMs = 0;
                if (streaming && _firstTokenTicks.HasValue && now > _firstTokenTicks.Value)
                {
                    curWindowMs = TicksToMs(now - _firstTokenTicks.Value);
                    if (_chunkCount > 0)
                        liveTps = _chunkCount * 1000.0 / curWindowMs;
                }
                // 累计平均：已入账 token/窗口 + 当前轮估算/已生成时长（无数据时退化为 0）。
                double runningTps = 0;
                long runTokens = (long)_totalCompletionTokens + (_roundStreaming ? _chunkCount : 0);
                double runMs = _totalGenerationMs + curWindowMs;
                if (runMs > 0 && runTokens > 0)
                    runningTps = runTokens * 1000.0 / runMs;

                // 实时读数：开放中的轮/工具轮/思考阶段一并计入（定稿时全部已收口，值即最终值）。
                double liveLlmMs = _llmMs + (_roundStreaming
                    ? TicksToMs(now - _roundStartTicks)
                    : 0);
                double liveToolMs = _toolMs + (_toolRoundStartTicks.HasValue
                    ? TicksToMs(now - _toolRoundStartTicks.Value)
                    : 0);
                double liveReasoningMs = _reasoningMs + (_reasoningPhaseStartTicks.HasValue
                    ? TicksToMs(now - _reasoningPhaseStartTicks.Value)
                    : 0);

                return new RunMetricsSnapshot
                {
                    IsPreparing = preparing,
                    IsWaitingFirstToken = waiting,
                    IsStreaming = streaming,
                    PreparingMs = preparing ? (long)TicksToMs(now - _startTicks) : 0,
                    WaitingMs = waiting ? (long)TicksToMs(now - _roundStartTicks) : 0,
                    TtftMs = _ttftMs,
                    HasTtft = _hasTtft,
                    LlmMs = liveLlmMs,
                    ToolMs = liveToolMs,
                    ReasoningMs = liveReasoningMs,
                    DecodeMs = _totalGenerationMs,
                    EstimatedTokens = _estimatedTokensTotal + (_roundStreaming ? _chunkCount : 0),
                    LiveTps = liveTps,
                    RunningTps = runningTps,
                    AvgTps = _totalGenerationMs > 0 ? _totalCompletionTokens * 1000.0 / _totalGenerationMs : 0,
                    TotalCompletionTokens = (int)_totalCompletionTokens,
                    LastPromptTokens = _lastPromptTokens,
                    LastCacheHitTokens = _lastCacheHitTokens,
                    TotalPromptTokens = _totalPromptTokens,
                    TotalCacheHitTokens = _totalCacheHitTokens,
                    TotalInputTokens = _totalInputTokens,
                    ReasoningTokensTotal = _reasoningTokensTotal,
                    ReasoningRounds = _reasoningRounds,
                    ToolCalls = _toolCalls,
                    RequestCount = _requestCount,
                    ElapsedMs = (long)TicksToMs(now - _startTicks)
                };
            }
        }

        private static double TicksToMs(long ticks)
        {
            return ticks * 1000.0 / Stopwatch.Frequency;
        }
    }
}

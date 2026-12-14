using System;
using System.Threading;

namespace WinAgent.Core.Llm
{
    /// <summary>
    /// 流式传输健壮性设置（断流治理批次 B）。窄 DTO：OpenAiClient 只依赖这三个数字，
    /// 不耦合整个 AgentConfig。经 ChatClientFactory.Create(modelConfig, agentConfig) →
    /// OpenAiCompatibleChatClient → OpenAiClient 构造注入；无参构造取默认值（测试零改动）。
    /// </summary>
    public class StreamRobustnessSettings
    {
        /// <summary>
        /// 读空闲看门狗阈值（秒）：SSE 流 N 秒未收到任何字节即主动 Close 触发重试。
        /// .NET Framework 的 ReadWriteTimeout 不约束异步 BeginRead——网关「不发也不关」
        /// 的假死流（上游缓冲 thinking、代理静默挂起）会无限挂到用户手点停止。
        /// 默认 90：GLM 类思考期持续流式吐 reasoning delta，正常链路不会静默 90s。
        /// 注意：大上下文 + 慢网关时首 token 前（prefill）可能静默较久，若出字前超时
        /// 报错可调大本值。
        /// </summary>
        public int StreamIdleTimeoutSeconds { get; set; } = 90;

        /// <summary>commit 点之前的重试预算（静默重试，用户零感知）。</summary>
        public int PreCommitMaxRetries { get; set; } = 6;

        /// <summary>
        /// commit 点之后的重试预算。commit 后每次重试都是整请求重生成（长思考模型全额
        /// token），连续失败基本是网关持久故障——快速暴露（配合 UI 继续按钮）优于
        /// 闷头烧完预算。默认 2，总计 6+2=8 与旧行为持平。
        /// </summary>
        public int PostCommitMaxRetries { get; set; } = 2;

        /// <summary>从 AgentConfig 提取（null 安全：null 或非正值回退默认）。</summary>
        public static StreamRobustnessSettings FromAgentConfig(Configuration.AgentConfig cfg)
        {
            var s = new StreamRobustnessSettings();
            if (cfg == null) return s;
            if (cfg.StreamIdleTimeoutSeconds > 0) s.StreamIdleTimeoutSeconds = cfg.StreamIdleTimeoutSeconds;
            if (cfg.StreamPreCommitMaxRetries >= 0) s.PreCommitMaxRetries = cfg.StreamPreCommitMaxRetries;
            if (cfg.StreamPostCommitMaxRetries >= 0) s.PostCommitMaxRetries = cfg.StreamPostCommitMaxRetries;
            return s;
        }
    }

    /// <summary>
    /// 分阶段重试预算状态机（DoStreamRequest 所有，跨 attempt 存活）。
    ///
    /// 独立双预算：每次可重试失败恰从一个桶扣——commit 前（本 attempt 未向下游透传内容）
    /// 扣 pre 桶；曾有任何 attempt commit 过（粘性 everCommitted）扣 post 桶。
    /// 粘性的理由：commit 发生后用户已见过内容、UI 已被 EmitRetry 清空，任何后续失败
    /// （包括后续 attempt 自己的 pre-commit 失败）都属终局阶段，再烧满 pre 桶违背
    /// 「commit 后快速暴露」的意图。pre 桶已扣的次数不迁移，最坏总量 pre+post 与旧
    /// MaxRetries 持平。
    /// </summary>
    internal sealed class RetryBudget
    {
        private readonly int _preMax;
        private readonly int _postMax;
        private int _pre;
        private int _post;
        private bool _everCommitted;

        public RetryBudget(int preCommitMax, int postCommitMax)
        {
            _preMax = Math.Max(0, preCommitMax);
            _postMax = Math.Max(0, postCommitMax);
        }

        /// <summary>累计失败次数（含本次），供退避计算与日志。</summary>
        public int TotalFailures => _pre + _post;

        /// <summary>当前所处阶段描述（日志用）。</summary>
        public string Phase => _everCommitted ? "post-commit" : "pre-commit";

        /// <summary>
        /// 记录一次可重试失败。committedThisAttempt=本次失败 attempt 是否已向下游透传内容
        /// （置位粘性 everCommitted）。返回 false=预算耗尽，调用方应立即抛出原始异常
        /// （EmitRetry 必须在此之前已发出——UI 先清空再报错）。
        /// </summary>
        public bool RecordFailure(bool committedThisAttempt)
        {
            if (committedThisAttempt) _everCommitted = true;
            if (_everCommitted) _post++;
            else _pre++;
            return _everCommitted ? _post <= _postMax : _pre <= _preMax;
        }
    }

    /// <summary>
    /// SSE 读空闲看门狗：内部周期 Timer 检查「距最近一次收到字节」的时长，超阈值即
    /// Close 流（挂起的 BeginRead 会抛 ObjectDisposedException/WebException，被读循环
    /// catch 链转 ThrowIfPrematureEnd → 现有重试机器接管）。
    ///
    /// 线程模型：读线程只做 Interlocked 更新时间戳，不碰 Timer（无 Change() 重置竞态——
    /// 固定周期检查 + 回调内时间戳复检，字节刚到但检查已出队的固有竞态由复检兜底）。
    /// Close 幂等：正常完成后迟到的回调只会 Close 已关闭的流（no-op）；
    /// ThrowIfPrematureEnd 的 FinishReason 守卫保证已完成的流不受影响。
    /// 必须 Dispose（否则 timer 驻留到 GC；8 次重试挂 8 个虽良性但脏）。
    /// 时钟可注入（测试）。
    /// </summary>
    internal sealed class StreamIdleWatchdog : IDisposable
    {
        private readonly long _timeoutTicks;
        private readonly Action _closeStream;
        private readonly Func<DateTime> _utcNow;
        private long _lastActivityTicks;
        private Timer _timer;
        private int _fired;

        public StreamIdleWatchdog(TimeSpan timeout, Action closeStream, Func<DateTime> utcNow = null)
        {
            if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
            _timeoutTicks = timeout.Ticks;
            _closeStream = closeStream ?? throw new ArgumentNullException(nameof(closeStream));
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _lastActivityTicks = _utcNow().Ticks;
            // 周期取 min(阈值, 5s)：检查本身零成本，换来触发延迟稳定在阈值+一个周期内。
            var period = (int)Math.Min(timeout.TotalMilliseconds, 5000);
            _timer = new Timer(_ => CheckOnce(), null, period, period);
        }

        /// <summary>收到字节时调用（读循环 EndRead&gt;0 处；字节级而非事件级——SSE 心跳行是字节不是事件）。</summary>
        public void RecordActivity()
        {
            Interlocked.Exchange(ref _lastActivityTicks, _utcNow().Ticks);
        }

        /// <summary>检查一次空闲并按需触发（Timer 回调；测试直调）。Dispose 后 no-op。</summary>
        internal void CheckOnce()
        {
            if (Volatile.Read(ref _fired) != 0) return;
            var last = Interlocked.Read(ref _lastActivityTicks);
            var idleTicks = _utcNow().Ticks - last;
            if (idleTicks >= _timeoutTicks)
            {
                if (Interlocked.Exchange(ref _fired, 1) == 0)
                {
                    Services.AppLogger.Warn($"Stream idle for {idleTicks / TimeSpan.TicksPerMillisecond}ms (threshold {_timeoutTicks / TimeSpan.TicksPerMillisecond}ms), closing stream to trigger retry");
                    try { _closeStream(); } catch { }
                }
            }
        }

        public void Dispose()
        {
            // 先闩死再释放 timer:Dispose 后在飞/迟到的回调一律 no-op。
            Interlocked.Exchange(ref _fired, 1);
            var t = Interlocked.Exchange(ref _timer, null);
            t?.Dispose();
        }
    }
}

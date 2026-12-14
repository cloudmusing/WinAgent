using System;
using System.Text;
using System.Threading;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 流式 token 合并器：把高频到达的 text / reasoning chunk 攒成一批(默认 50ms)再投递到 UI 线程。
    ///
    /// 为什么需要：
    ///   SSE 流每秒可达几十~上百个 token。若每个 token 都 ui.BeginInvoke 一次，
    ///   UI 线程(AgentLoop 的 worker 经 uiMarshal 向其派发)会被流式回调占满 → UI 消息泵得不到处理 → "界面无响应"。
    ///   合并后，UI 线程的派发频率从 ~每 token 一次 降到 ~每 50ms 一次，
    ///   负载大幅下降，UI 保持响应。
    ///
    /// 关键正确性：
    ///   - text 与 reasoning 分开累积、分开投递(分别进 timeline 的 Text / Thinking 块)。
    ///   - 当"流类型"切换(text→reasoning 或 reasoning→text)时，立即把上一类刷掉，
    ///     保证 timeline 块边界正确(thinking 块与正文块不会混在一起)。
    ///   - tool 调用、完成、停止等结构事件发生前，调用方应先 Flush() 把残留缓冲清空。
    ///
    /// 不丢内容：所有 token 最终都会被投递；只是分批。最终结果完全一致。
    /// </summary>
    public sealed class StreamingBatcher : IDisposable
    {
        private readonly Action<Action> _uiMarshal;
        private readonly Action<string> _onText;
        private readonly Action<string> _onReasoning;
        private readonly int _batchMs;

        private readonly object _gate = new object();
        private readonly StringBuilder _textBuf = new StringBuilder();
        private readonly StringBuilder _reasonBuf = new StringBuilder();
        private readonly Timer _timer;

        /// <param name="uiMarshal">把动作投递到 UI/STA 线程(与 AgentLoop 的 _uiMarshal 相同)。</param>
        /// <param name="onText">UI 线程上接收合并后的正文文本(可能为空串则不调用)。</param>
        /// <param name="onReasoning">UI 线程上接收合并后的思考文本。</param>
        /// <param name="batchMs">合并窗口(毫秒)，默认 50ms。</param>
        public StreamingBatcher(Action<Action> uiMarshal, Action<string> onText, Action<string> onReasoning, int batchMs = 50)
        {
            _uiMarshal = uiMarshal ?? (a => a());
            _onText = onText;
            _onReasoning = onReasoning;
            _batchMs = Math.Max(0, batchMs);
            _timer = new Timer(_ => OnTimerTick(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>累积一个正文 token。若上一类是 reasoning，会先立即把 reasoning 刷掉。</summary>
        public void AppendText(string chunk)
        {
            if (string.IsNullOrEmpty(chunk)) return;
            lock (_gate)
            {
                FlushReasoningLocked();
                _textBuf.Append(chunk);
                if (_batchMs <= 0)
                {
                    FlushTextLocked();
                    return;
                }
                ArmTimerLocked();
            }
        }

        /// <summary>累积一个思考 token。若上一类是 text，会先立即把 text 刷掉。</summary>
        public void AppendReasoning(string chunk)
        {
            if (string.IsNullOrEmpty(chunk)) return;
            lock (_gate)
            {
                FlushTextLocked();
                _reasonBuf.Append(chunk);
                if (_batchMs <= 0)
                {
                    FlushReasoningLocked();
                    return;
                }
                ArmTimerLocked();
            }
        }

        /// <summary>立即把所有残留缓冲投递到 UI 线程(在 tool 调用、完成、停止前调用)。</summary>
        public void Flush()
        {
            string text = null, reason = null;
            lock (_gate)
            {
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
                if (_textBuf.Length > 0) { text = _textBuf.ToString(); _textBuf.Clear(); }
                if (_reasonBuf.Length > 0) { reason = _reasonBuf.ToString(); _reasonBuf.Clear(); }
            }
            Dispatch(text, reason);
        }

        // 计时器到期：合并当前缓冲并投递。回调在 ThreadPool 线程。
        private void OnTimerTick()
        {
            // P0-C:Dispose 后 in-flight tick 仍可能在 ThreadPool 线程触发。
            // _timer.Change 在已 Dispose 的 timer 上抛 ObjectDisposedException,包 try/catch 兜住。
            string text = null, reason = null;
            lock (_gate)
            {
                try { _timer.Change(Timeout.Infinite, Timeout.Infinite); }
                catch (ObjectDisposedException) { return; }
                if (_textBuf.Length > 0) { text = _textBuf.ToString(); _textBuf.Clear(); }
                if (_reasonBuf.Length > 0) { reason = _reasonBuf.ToString(); _reasonBuf.Clear(); }
            }
            Dispatch(text, reason);
        }

        // 切流类型时，把另一类(若有)立即刷掉。调用前已持锁。
        private void FlushTextLocked()
        {
            if (_textBuf.Length == 0) return;
            string text = _textBuf.ToString();
            _textBuf.Clear();
            SafeMarshal(() => _onText?.Invoke(text));
        }

        private void FlushReasoningLocked()
        {
            if (_reasonBuf.Length == 0) return;
            string reason = _reasonBuf.ToString();
            _reasonBuf.Clear();
            SafeMarshal(() => _onReasoning?.Invoke(reason));
        }

        private void Dispatch(string text, string reason)
        {
            if (string.IsNullOrEmpty(text) && string.IsNullOrEmpty(reason)) return;
            // 一次投递，UI 线程上一并处理 text 与 reason(进一步减少 BeginInvoke 次数)。
            SafeMarshal(() =>
            {
                if (!string.IsNullOrEmpty(text)) _onText?.Invoke(text);
                if (!string.IsNullOrEmpty(reason)) _onReasoning?.Invoke(reason);
            });
        }

        /// <summary>
        /// P0-10 守卫:把 _uiMarshal 调用包一层异常过滤。流式过程中关闭工作簿会让 UI 控件 Dispose,
        /// 此后 BeginInvoke 抛 InvalidOperationException/ObjectDisposedException。本方法吞掉这两类,
        /// 防止异常从 OnTimerTick(ThreadPool)/Flush(AgentLoop finally)逃逸导致宿主进程崩溃。
        /// (控件已 Dispose 本就无处渲染,丢弃末尾文本是期望行为。)
        /// </summary>
        private void SafeMarshal(Action a)
        {
            try { _uiMarshal(a); }
            catch (InvalidOperationException) { }  // 含 ObjectDisposedException(其子类)
        }

        private void ArmTimerLocked()
        {
            // 单次触发(one-shot)：到点合并一次。每次有新 chunk 重新计时(节流到本批结束)。
            _timer.Change(_batchMs, Timeout.Infinite);
        }

        public void Dispose()
        {
            // P2-16:Dispose 前先 Flush 残留缓冲,避免末尾 token 丢失。
            // Flush 内走 SafeMarshal,控件已 Dispose 时静默丢弃(期望行为)。
            try { Flush(); } catch { }
            try { _timer.Change(Timeout.Infinite, Timeout.Infinite); _timer.Dispose(); }
            catch { }
        }
    }
}

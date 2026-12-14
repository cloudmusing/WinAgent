using System;
using System.Threading;
using System.Threading.Tasks;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 带取消与超时的有界执行器：把"可能无限期阻塞的工作"限制在有限时间内出结果。
    ///
    /// 为什么需要：
    ///   AgentLoop 的 worker 线程(线程池 MTA)会向 UI/STA 线程派发工作(如读取宿主/UI 状态构建上下文),
    ///   live 上下文采集等)。UI/STA 线程被卡死(不泵消息)时,进程内跨套间调用在代理内排队,
    ///   没有任何应用层超时——worker 连 finally 都到不了,ChatPane 的 UI 复位委托永远不会被投递,
    ///   会话永久停留运行态。此执行器保证:无论底层 COM 挂多久,worker 侧总能在 timeout 内出结果。
    ///
    /// 结果三分类(调用方按各自语义消费,取消与超时绝不可混淆):
    ///   - Completed:工作正常完成,result 为真值;
    ///   - TimedOut :超时放弃(result=fallback)。工作线程仍在后台阻塞,直到底层调用自行返回;
    ///   - Faulted  :工作抛出非取消异常(result=fallback),行为对齐调用点原有的 catch 语义。
    ///   - ct 已取消:抛 OperationCanceledException(用户取消必须走 "[Stopped]" 路径,不得降级续跑)。
    ///
    /// 范式与 AgentLoop 权限等待/工具超时一致:Task.Delay 不绑 ct,WhenAny 后先查取消再判超时,
    /// 取消优先。被放弃的工作不取消、不中断(同步 COM 无法安全中止),只解除等待方的阻塞。
    /// </summary>
    public static class BoundedExecution
    {
        public enum Outcome
        {
            Completed,
            TimedOut,
            Faulted
        }

        /// <summary>
        /// 有界执行 work。成功时 result 为真值并返回 Completed;超时/异常时 result=fallback。
        /// 取消时抛 OperationCanceledException(不返回 fallback)。
        /// </summary>
        public static Outcome Run<T>(Func<T> work, TimeSpan timeout, CancellationToken ct, T fallback, out T result)
        {
            var workTask = Task.Run(work, ct);
                // 等待计时用链接 CTS(超时 OR 取消任一先到就解除等待):等待中用户取消能立即返回,
                // 而非等满超时。分类安全由下方"先查取消、再判超时"的顺序保证——取消触发的
                // Delay 取消不会被误判为超时降级。
            using (var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                delayCts.CancelAfter(timeout);
                var completed = Task.WhenAny(
                    workTask,
                    Task.Delay(Timeout.Infinite, delayCts.Token)).GetAwaiter().GetResult();

                // 取消优先于超时:用户点了停止必须抛 OCE,不得降级续跑。
                ct.ThrowIfCancellationRequested();

                if (completed == workTask)
                {
                    if (workTask.Status == TaskStatus.RanToCompletion)
                    {
                        result = workTask.Result;
                        return Outcome.Completed;
                    }

                    // work 自身抛异常(含 work 内部用了别的 token 的 OCE)。不上抛——调用点原有的
                    // catch 语义就是静默降级,这里保持一致,只留日志。
                    AppLogger.Warn($"[BoundedExecution] 工作异常: {workTask.Exception?.GetBaseException()?.Message}");
                    result = fallback;
                    return Outcome.Faulted;
                }

                // 超时:work 仍阻塞在后台线程(同步 COM 无法安全中止),放弃等待。
                AppLogger.Warn($"[BoundedExecution] 超时({(int)timeout.TotalMilliseconds}ms),放弃等待并降级(工作线程仍在后台阻塞)");
                result = fallback;
                return Outcome.TimedOut;
            }
        }
    }
}

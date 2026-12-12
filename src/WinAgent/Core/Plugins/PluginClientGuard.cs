using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Plugins
{
    /// <summary>
    /// 插件客户端装饰器：流式故障归因 + chunk 间空闲看门狗（Phase 2 §2.1，评审 R2-1 P0 重写）。
    ///
    /// 为什么是手动枚举器而不是 await foreach + try/catch：C# 禁止 catch 块内 yield；
    /// Dispose 无异常上下文，会把用户取消也计成故障。形态：
    /// - MoveNextAsync 挂起超看门狗阈值（PluginGuard.StreamIdleWatchdogMs，默认 120s）
    ///   → PluginStalledException（计一次故障；3 次同样触发自动禁用）
    /// - OperationCanceledException = 用户取消：**不计故障**，原样上抛（测试锚点）
    /// - 其余异常 = 插件故障：RecordFault + 重抛 PluginFaultException
    /// - ct 必须转发（GetAsyncEnumerator(ct) 绑定取消，漏转发切断插件内 ct.Register 关流链）
    /// - DisposeAsync 在 finally，catch-all 防污染原始异常
    ///
    /// 这是"插件客户端挂起"唯一的宿主侧防线（AgentLoop 的 300s 兜底是内置客户端
    /// HttpWebRequest 内部设置，覆盖不到插件）。
    /// </summary>
    public sealed class PluginClientGuard : MEAI.IChatClient, IDisposable
    {
        private readonly PluginLoader _loader;
        private readonly PluginHandle _handle;
        private readonly MEAI.IChatClient _inner;

        public PluginClientGuard(PluginLoader loader, PluginHandle handle, MEAI.IChatClient inner)
        {
            _loader = loader ?? throw new ArgumentNullException(nameof(loader));
            _handle = handle ?? throw new ArgumentNullException(nameof(handle));
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <summary>被包装的插件客户端（测试断言插件程序集来源用）。</summary>
        internal MEAI.IChatClient Inner => _inner;

        public async Task<MEAI.ChatResponse> GetResponseAsync(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions? chatOptions = null,
            CancellationToken cancellationToken = default)
        {
            // 普通方法：直接 try/catch 计数透传（无看门狗——流式语义不适用）
            try
            {
                return await _inner.GetResponseAsync(messages, chatOptions, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }        // 用户取消不计故障
            catch (Exception ex) { throw RecordFaultWrapped(ex, "GetResponseAsync"); }
        }

        public async IAsyncEnumerable<MEAI.ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions? chatOptions = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var e = _inner.GetStreamingResponseAsync(messages, chatOptions, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    MEAI.ChatResponseUpdate u;
                    try
                    {
                        var moveTask = e.MoveNextAsync().AsTask();
                        var watchdog = Task.Delay(PluginGuard.StreamIdleWatchdogMs, cancellationToken);
                        var completed = await Task.WhenAny(moveTask, watchdog);
                        if (completed != moveTask)
                        {
                            // watchdog 率先完成：若因 ct 取消（非超时）走用户取消路径，不计故障
                            if (watchdog.Status == TaskStatus.Canceled || cancellationToken.IsCancellationRequested)
                                cancellationToken.ThrowIfCancellationRequested();
                            throw new PluginStalledException(_handle.Id);
                        }
                        // 注意：此处 watchdog（Task.Delay）仍在计时中，绝不能 Dispose——
                        // 未完成的 Task 调 Dispose 抛 InvalidOperationException（"只有在任务处于
                        // 完成状态才能释放"），2026-10-07 用户首次穿透守卫的真实流式对话实测命中。
                        // Task.Dispose 本就几乎无意义（框架指引：别调）；延迟到期后自然回收。
                        if (moveTask.IsFaulted || moveTask.IsCanceled)
                        {
                            // 经 EDI 抛出保留原始栈；OCE 走"用户取消不计故障"分支
                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(
                                moveTask.Exception?.InnerException ?? new OperationCanceledException(cancellationToken)).Throw();
                        }
                        if (!moveTask.Result)
                        {
                            // 枚举正常结束（EndOfStream）= 一次健康完成 → 清滑动窗
                            //（Matches/CreateClient 等轻量元方法成功不清零——否则流式看门狗三振永远凑不齐，
                            //  见 Phase 2 §2.1/§2.2 的语义取舍：只有"完整跑通一次重活"才证明插件健康）
                            _handle.ClearFaults();
                            yield break;
                        }
                        u = e.Current; // moveTask 成功返回 true，Current 安全
                    }
                    catch (OperationCanceledException) { throw; } // 用户取消：不计故障
                    catch (Exception ex) { throw RecordFaultWrapped(ex, "GetStreamingResponseAsync"); }

                    yield return u;                                // yield 在 try 之外
                }
            }
            finally
            {
                await DisposeWithTimeoutAsync(e);
            }
        }

        /// <summary>限时 Dispose（默认 3s）：挂起插件的 DisposeAsync 可能永远不返回（在途
        /// MoveNextAsync 未完成时迭代器 Dispose 会被卡住）——超时放弃并泄漏该枚举器
        /// （插件已计故障；netfx 无法中止线程，进程存活优先）。</summary>
        private static async System.Threading.Tasks.Task DisposeWithTimeoutAsync(
            IAsyncEnumerator<MEAI.ChatResponseUpdate> e)
        {
            try
            {
                var d = e.DisposeAsync();
                if (d.IsCompletedSuccessfully) return;
                var disposeTask = d.AsTask();
                var winner = await System.Threading.Tasks.Task.WhenAny(disposeTask,
                    System.Threading.Tasks.Task.Delay(3000));
                if (winner != disposeTask)
                    WinAgent.Core.Services.AppLogger.Warn("[PluginClientGuard] 插件流 DisposeAsync 超时（挂起插件，枚举器放弃回收）");
            }
            catch { /* Dispose catch-all：防污染原始异常（Phase 2 §2.1） */ }
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            try
            {
                return _inner.GetService(serviceType, serviceKey);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { throw RecordFaultWrapped(ex, "GetService"); }
        }

        public void Dispose()
        {
            // catch-all 透传语义（AgentLoop 现不调用客户端 Dispose，契约语义仍保留）
            try { (_inner as IDisposable)?.Dispose(); }
            catch { }
        }

        /// <summary>计一次故障（达阈值即自动禁用：摘链 + 异步落盘），返回待抛出的包装异常。</summary>
        private Exception RecordFaultWrapped(Exception ex, string operation)
        {
            var thresholdHit = _handle.RecordFault();
            if (thresholdHit)
            {
                _handle.MarkAutoDisabled();
                _loader.OnGuardAutoDisable(_handle,
                    $"{operation} 故障达到阈值(10 分钟 3 次)自动禁用，最后异常({ex.GetType().Name}): {ex.Message}");
            }
            else
            {
                WinAgent.Core.Services.AppLogger.Warn(
                    $"[plugin:{_handle.Id}] {operation} 故障({_handle.FaultCount}/3): {ex.GetType().Name}: {ex.Message}");
            }
            return new PluginFaultException(_handle.Id, operation, ex);
        }
    }
}

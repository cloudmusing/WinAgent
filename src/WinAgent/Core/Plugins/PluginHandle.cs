using System;
using System.Collections.Generic;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Core.Plugins
{
    /// <summary>
    /// 已激活插件的运行时句柄：单例插件实例 + 故障滑动窗（蓝图 §5.3；滑动窗语义以 Phase 2 §2.2 为准：
    /// 最近 10 分钟内 ≥3 次故障自动禁用，成功清零；faults 计数不落盘，重启清零）。
    /// 线程契约：Plugin 为单例，Matches/CreateClient/GetModelCatalog 可能被并发调用（契约注释）。
    /// </summary>
    public sealed class PluginHandle
    {
        public IHarnessPlugin Plugin { get; }
        public PluginManifest Manifest { get; }
        public string Id => Manifest.Id;
        /// <summary>链内排序权重（plugin.json priority，默认 100；小者先，同值按 Id 字典序——不变量 5）。</summary>
        public int Priority { get; }
        /// <summary>安装目录（data/ sidecar 与凭据声明核对以它为准）。</summary>
        public string SourceDir { get; }
        /// <summary>影子拷贝目录（程序集实际加载位置）。</summary>
        public string ShadowDir { get; }

        private readonly object _gate = new object();
        private readonly List<DateTime> _faults = new List<DateTime>();
        private bool _autoDisabled;

        public PluginHandle(IHarnessPlugin plugin, PluginManifest manifest, int priority, string sourceDir, string shadowDir)
        {
            Plugin = plugin;
            Manifest = manifest;
            Priority = priority;
            SourceDir = sourceDir;
            ShadowDir = shadowDir;
        }

        /// <summary>链上有效（未被自动禁用）。启用态由加载器在挂链时保证；禁用=摘快照断新客，不杀在途。</summary>
        public bool IsActive
        {
            get { lock (_gate) return !_autoDisabled; }
        }

        /// <summary>当前滑动窗内故障数（诊断/测试用）。</summary>
        public int FaultCount { get { lock (_gate) return _faults.Count; } }

        internal void ClearFaults() { lock (_gate) _faults.Clear(); }

        /// <summary>记录一次故障；返回 true = 达到 10 分钟 3 次阈值，应自动禁用。
        /// 时间源经 PluginGuard.Clock（测试注入虚拟时钟驱动滑动窗用例，Phase 2 §2.2）。</summary>
        internal bool RecordFault(DateTime nowUtc)
        {
            lock (_gate)
            {
                _faults.RemoveAll(t => t < nowUtc.AddMinutes(-10));
                _faults.Add(nowUtc);
                return _faults.Count >= 3;
            }
        }

        /// <summary>记录一次故障（当前时钟）；返回 true = 应自动禁用。</summary>
        internal bool RecordFault()
        {
            lock (_gate)
            {
                var nowUtc = PluginGuard.Clock.UtcNow;
                _faults.RemoveAll(t => t < nowUtc.AddMinutes(-10));
                _faults.Add(nowUtc);
                return _faults.Count >= 3;
            }
        }

        internal void MarkAutoDisabled() { lock (_gate) _autoDisabled = true; }

        /// <summary>重新启用：清自动禁用标记与故障窗（TryEnable 路径专用）。</summary>
        internal void ResetAutoDisabled() { lock (_gate) { _autoDisabled = false; _faults.Clear(); } }
    }
}

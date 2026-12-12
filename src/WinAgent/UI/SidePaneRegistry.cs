using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WinAgent.Plugins.Abstractions;
using WpfSettings = WinAgent.UI.Wpf.SettingsTheme;

namespace WinAgent.UI
{
    /// <summary>右栏页签注册项（容器化一期，2026-10-23 裁定：终端/SQL 皆插件方向的第一步——
    /// 内置页签（term/sql）与插件页签（ISidePanePlugin 包装）统一经此注册，入口枚举/生命周期/
    /// 主题广播全部走注册表，MainWindow 不再按 id 硬编码）。</summary>
    public sealed class SidePaneEntry
    {
        public string Id;
        public string Title;
        /// <summary>页签内容工厂（UI 线程调用；OpenSideTab 的 contentFactory）。</summary>
        public Func<UIElement> ContentFactory;
        /// <summary>页签激活回调（焦点归属；宿主已保证 UI 线程，聚焦类可自行 BeginInvoke Input 优先级）。</summary>
        public Action OnActivated;
        /// <summary>页签关闭善后（幂等：断连/停定时器/实例置空由闭包持有字段）。</summary>
        public Action OnClosed;
        /// <summary>主题广播（明暗）。</summary>
        public Action<bool> OnTheme;
        /// <summary>入口排序（内置 0/10，插件 1000+）。</summary>
        public int Order;
        /// <summary>多实例工厂（契约 v1.7）：非空=同一插件可开多个页签，每次打开调用一次，
        /// 返回一个临时注册项（同 Id/Title，只承载该实例的内容工厂与生命周期回调）。
        /// null=单实例（重复打开激活已有页签，既有行为）。</summary>
        public Func<SidePaneEntry> InstanceFactory;
    }

    /// <summary>
    /// 右栏页签注册表（静态；MainWindow 构造注册内置项，DocumentPluginBridge.SidePanePluginRegistered
    /// 事件在 UI 线程追加插件项）。线程安全：注册/查询加锁；回调一律宿主 UI 线程触发。
    /// </summary>
    public static class SidePaneRegistry
    {
        private static readonly object _lock = new object();
        private static readonly List<SidePaneEntry> _entries = new List<SidePaneEntry>();

        /// <summary>注册表变更（Register 后锁外触发；订阅方自行 marshal——宿主 UI 侧动态重建
        /// ＋▾菜单/空态启动器：插件是异步激活的，晚于 MainWindow 构造，一次性枚举会漏）。</summary>
        public static event Action Changed;

        public static void Register(SidePaneEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id)) return;
            lock (_lock)
            {
                _entries.RemoveAll(e => string.Equals(e.Id, entry.Id, StringComparison.Ordinal));
                _entries.Add(entry);
                _entries.Sort((a, b) => a.Order.CompareTo(b.Order));
            }
            var h = Changed;
            try { h?.Invoke(); } catch { }
        }

        public static List<SidePaneEntry> Snapshot()
        {
            lock (_lock) return new List<SidePaneEntry>(_entries);
        }

        public static SidePaneEntry Find(string id)
        {
            lock (_lock) return _entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
        }

        /// <summary>注销（2026-11-06 插件运行时撤出）：从注册表移除并触发 Changed（＋菜单/空态启动器
        /// 动态重建同 Register）。**不调 OnClosed**——已打开页签的关闭善后由宿主 UI 层在关闭页签时
        /// 走（复用 ✕ 同款路径）；此处只撤入口。幂等：未注册 id 静默返回。</summary>
        public static void Unregister(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            bool removed;
            lock (_lock) removed = _entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.Ordinal)) > 0;
            if (!removed) return;
            var h = Changed;
            try { h?.Invoke(); } catch { }
        }

        /// <summary>主题广播（宿主 ApplyTheme 调用，UI 线程）。</summary>
        public static void BroadcastTheme(bool dark)
        {
            foreach (var e in Snapshot())
            {
                try { e.OnTheme?.Invoke(dark); } catch { }
            }
        }

        /// <summary>全量关闭善后（宿主退出调用，UI 线程；幂等由各回调保证）。</summary>
        public static void ShutdownAll()
        {
            foreach (var e in Snapshot())
            {
                try { e.OnClosed?.Invoke(); } catch { }
            }
        }

        /// <summary>插件页签包装：ISidePanePlugin → SidePaneEntry。object 内容跨界面
        /// （WPF UIElement 直挂；WinForms Control 包 WindowsFormsHost）；生命周期/主题走契约回调，
        /// 主题原语从宿主令牌取 hex（插件不可引 SettingsTheme）。异常全吞——插件 UI 故障不波及宿主
        /// （与工具面故障隔离计数分口径：UI 域不计入插件禁用）。
        /// 插件同时实现 ISidePanePluginFactory（契约 v1.7）时挂 InstanceFactory：宿主每次打开
        /// 新建实例，关闭善后只作用于该实例。</summary>
        public static SidePaneEntry WrapPlugin(string pluginId, ISidePanePlugin pane)
        {
            var entry = WrapPane(pluginId, pane);
            var factory = pane as ISidePanePluginFactory;
            if (factory != null)
            {
                entry.InstanceFactory = () => WrapPane(pluginId, factory.CreatePaneInstance());
            }
            return entry;
        }

        private static SidePaneEntry WrapPane(string pluginId, ISidePanePlugin pane)
        {
            if (pane == null) return null;
            UIElement lastContent = null;
            return new SidePaneEntry
            {
                Id = "plugin:" + pluginId,
                Title = string.IsNullOrEmpty(pane.PaneTitle) ? pluginId : pane.PaneTitle,
                Order = 1000,
                ContentFactory = () =>
                {
                    var content = WrapContent(pane.CreatePaneContent());
                    lastContent = content;
                    try { pane.OnThemeChanged(WpfSettings.IsDark, Hex(WpfSettings.Accent), HexBrush(WpfSettings.SubWindowBg), HexBrush(WpfSettings.TextPrimary)); } catch { }
                    return content;
                },
                OnActivated = () =>
                {
                    try
                    {
                        var focusable = lastContent as Control;
                        if (focusable != null) focusable.Focus();
                        else (lastContent as System.Windows.IInputElement)?.Focus();
                    }
                    catch { }
                },
                OnClosed = () =>
                {
                    try { pane.OnPaneClosed(); } catch { }
                    try { (lastContent as IDisposable)?.Dispose(); } catch { }
                    lastContent = null;
                },
                OnTheme = dark =>
                {
                    try { pane.OnThemeChanged(dark, Hex(WpfSettings.Accent), HexBrush(WpfSettings.SubWindowBg), HexBrush(WpfSettings.TextPrimary)); } catch { }
                },
            };
        }

        private static UIElement WrapContent(object content)
        {
            if (content is UIElement u) return u;
            if (content is System.Windows.Forms.Control c)
                return new System.Windows.Forms.Integration.WindowsFormsHost { Child = c };
            return new TextBlock { Text = "插件页签内容类型不受支持（须 WPF UIElement 或 WinForms Control）", Margin = new Thickness(12) };
        }

        private static string Hex(System.Windows.Media.Color c)
        {
            return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        }

        private static string HexBrush(System.Windows.Media.Brush b)
        {
            var s = b as System.Windows.Media.SolidColorBrush;
            return s != null ? Hex(s.Color) : "#FFFFFF";
        }
    }
}

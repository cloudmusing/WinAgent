using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinAgent.Core.Plugins;
using WinAgent.Services;
using WpfSettings = WinAgent.UI.Wpf.SettingsTheme;

namespace WinAgent.UI
{
    /// <summary>
    /// 右栏「插件」页签（2026-11-06 系统维护插件化）：全部插件（内置能力组＋已安装外装插件）
    /// 的列表＋每行一枚 FluentSwitch 启停开关。
    /// ① 内置组开关 → BuiltinPluginCatalog.SetEnabled（落 config.json Agent.Plugins；下一轮
    ///    LLM 请求即生效：工具表/提示词/技能列表全按启停装配）；
    /// ② 外装插件开关 → PluginLoader.TryEnable/Disable（停用即撤桥接面：工具/提示词段/页签
    ///    自下一轮撤走，已开页签关闭；启用走「复用句柄」重桥接，无需重启）；
    /// ③ 状态源与设置 → 插件页同一份（Agent.Plugins + PluginLoader.Installed），双端经
    ///    StateChanged 事件互相同步刷新。
    /// 启停落盘走 ConfigStore.MutateQuiet（不触发 Saved→QueueApplyTheme 全量重刷）。
    /// </summary>
    public sealed class PluginsPane
    {
        /// <summary>直开 设置→插件 页的注入委托（MainWindow.OpenSettings(5)；探针可替换）。</summary>
        private readonly Action _openSettingsPlugins;
        private readonly ScrollViewer _root;
        private readonly StackPanel _list;
        private readonly TextBlock _statusLine;
        /// <summary>程序化拨开关时的抑制标志——WPF 里赋 IsChecked 也会走 Checked/Unchecked 事件，
        /// 不抑制会让「弹回」误触发反向操作。</summary>
        private bool _suppressSwitchEvents;
        private bool _lastThemeDark;
        private bool _shutDown;

        public PluginsPane(Action openSettingsPlugins)
        {
            _openSettingsPlugins = openSettingsPlugins;
            _list = new StackPanel();
            _statusLine = new TextBlock
            {
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = WpfSettings.TextSecondary,
                Margin = new Thickness(4, 10, 4, 4),
                Visibility = Visibility.Collapsed,
            };
            _root = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(14, 12, 14, 12),
                Content = new StackPanel { Children = { _list, _statusLine } },
            };
            _root.Background = PaneBgBrush();

            Rebuild();

            // 双状态源订阅：任一端（本页签/设置页/自动禁用）变更即刷新（事件可能在后台线程，
            // marshal 回 UI；Shutdown 后不再重建）。
            PluginLoader.Instance.StateChanged += OnPluginStateChanged;
            BuiltinPluginCatalog.StateChanged += OnBuiltinStateChanged;
        }

        public UIElement Root => _root;

        /// <summary>页签背景：与右栏/空态启动器同源（Agent.PanelBg，缺省白）。
        /// **必须不透明**——空态启动器（▸ 终端/插件/SQL 入口）是底层常驻设计，靠页签内容的
        /// 不透明背景自然遮盖；透明背景会把启动器按钮透出来（2026-11-06 用户实测截图报告）。
        /// 终端/SQL 等 WinForms 页签天然不透明，WPF 页签须自带。</summary>
        private static Brush PaneBgBrush()
        {
            try
            {
                var hex = Program.Config?.Agent?.PanelBg;
                if (!string.IsNullOrWhiteSpace(hex))
                    return (SolidColorBrush)new BrushConverter().ConvertFromString(hex.Trim());
            }
            catch { /* 非法 hex 回退白 */ }
            return Brushes.White;
        }

        /// <summary>主题广播（SidePaneRegistry.BroadcastTheme → 宿主注册项 OnTheme）：背景刷每次
        /// 都刷新（PanelBg 外观变化经主题广播到达，与明暗无关）；整树仅明暗真变时重建
        ///（每次 ApplyTheme 都会广播，重建会打断开关位移动画）。</summary>
        public void OnTheme(bool dark)
        {
            _root.Background = PaneBgBrush();
            if (_lastThemeDark == dark) return;
            _lastThemeDark = dark;
            Rebuild();
        }

        /// <summary>页签关闭善后（SidePaneEntry.OnClosed）：退订事件。</summary>
        public void Shutdown()
        {
            _shutDown = true;
            PluginLoader.Instance.StateChanged -= OnPluginStateChanged;
            BuiltinPluginCatalog.StateChanged -= OnBuiltinStateChanged;
        }

        private void OnPluginStateChanged(string pluginId) => MarshalRebuild();
        private void OnBuiltinStateChanged(string groupId) => MarshalRebuild();

        private void MarshalRebuild()
        {
            if (_shutDown) return;
            var d = _root.Dispatcher;
            if (d == null || d.CheckAccess()) { if (!_shutDown) Rebuild(); return; }
            d.BeginInvoke(new Action(() => { if (!_shutDown) Rebuild(); }));
        }

        // ── 列表装配 ─────────────────────────────────────────────────────────

        private void Rebuild()
        {
            _list.Children.Clear();
            _lastThemeDark = WpfSettings.IsDark;

            // ① 内置能力组
            _list.Children.Add(MakeSectionHeader(Lang.T("sidepane.plugins.builtinSection")));
            foreach (var d in BuiltinPluginCatalog.All)
                _list.Children.Add(MakeBuiltinRow(d));

            // ② 已安装外装插件（未启用/拒载也列出——与设置→插件页同口径）
            _list.Children.Add(MakeSectionHeader(Lang.T("sidepane.plugins.installedSection")));
            var installed = PluginLoader.EnsureInstanceLoaded().Installed;
            if (installed.Count == 0)
            {
                _list.Children.Add(new TextBlock
                {
                    Text = Lang.T("sidepane.plugins.empty"),
                    FontSize = 12,
                    Foreground = WpfSettings.TextSecondary,
                    Margin = new Thickness(2, 6, 2, 6),
                });
                return;
            }
            foreach (var p in installed.OrderBy(i => i.Id, StringComparer.Ordinal))
                _list.Children.Add(MakeInstalledRow(p));
        }

        private static TextBlock MakeSectionHeader(string text) => new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = WpfSettings.TextSecondary,
            Margin = new Thickness(2, 10, 2, 6),
        };

        private UIElement MakeBuiltinRow(BuiltinPluginDescriptor d)
        {
            var name = new TextBlock
            {
                Text = Lang.T(d.NameKey),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = WpfSettings.TextPrimary,
            };
            var badge = new TextBlock
            {
                Text = BuiltinPluginCatalog.IsEnabled(d)
                    ? Lang.T("settings.plugins.st.enabled")
                    : Lang.T("settings.plugins.st.installed"),
                FontSize = 11,
                Foreground = WpfSettings.TextSecondary,
                Margin = new Thickness(0, 2, 0, 0),
            };
            var desc = new TextBlock
            {
                Text = Lang.T(d.DescriptionKey),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = WpfSettings.TextSecondary,
                Margin = new Thickness(0, 4, 0, 0),
            };
            var left = new StackPanel();
            left.Children.Add(name);
            left.Children.Add(badge);
            left.Children.Add(desc);

            var sw = new SwitchHost { VerticalAlignment = VerticalAlignment.Center };
            var toggle = sw.Switch;
            toggle.IsChecked = BuiltinPluginCatalog.IsEnabled(d);
            toggle.Checked += (s, e) =>
            {
                if (_suppressSwitchEvents) return;
                BuiltinPluginCatalog.SetEnabled(d, true);   // StateChanged → Rebuild（开关态随重建归位）
            };
            toggle.Unchecked += (s, e) =>
            {
                if (_suppressSwitchEvents) return;
                BuiltinPluginCatalog.SetEnabled(d, false);
            };

            return MakeRowCard(left, sw);
        }

        private UIElement MakeInstalledRow(InstalledPluginInfo p)
        {
            var name = new TextBlock
            {
                Text = p.Manifest?.Name ?? p.Id,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = WpfSettings.TextPrimary,
            };
            var ver = string.IsNullOrEmpty(p.Manifest?.Version) ? "" : " v" + p.Manifest.Version;
            var badge = new TextBlock
            {
                Text = StatusText(p) + ver,
                FontSize = 11,
                Foreground = WpfSettings.TextSecondary,
                Margin = new Thickness(0, 2, 0, 0),
            };
            var left = new StackPanel();
            left.Children.Add(name);
            left.Children.Add(badge);
            if (!string.IsNullOrEmpty(p.Manifest?.Description))
                left.Children.Add(new TextBlock
                {
                    Text = p.Manifest.Description,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = WpfSettings.TextSecondary,
                    Margin = new Thickness(0, 4, 0, 0),
                });
            // 供应商接管类插件停用提示（不阻断——提示回落内置路由的后果即可）
            if (p.Manifest?.ProviderHints != null && p.Manifest.ProviderHints.Count > 0)
                left.Children.Add(new TextBlock
                {
                    Text = Lang.T("sidepane.plugins.providerHint"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = WpfSettings.TextSecondary,
                    Opacity = 0.85,
                    Margin = new Thickness(0, 4, 0, 0),
                });

            var isActive = p.Status == PluginLoadStatus.Activated && p.Handle != null && p.Handle.IsActive;
            var sw = new SwitchHost { VerticalAlignment = VerticalAlignment.Center };
            var toggle = sw.Switch;
            toggle.IsChecked = isActive;
            toggle.Checked += (s, e) => { if (!_suppressSwitchEvents) EnableInstalled(p, toggle); };
            toggle.Unchecked += (s, e) => { if (!_suppressSwitchEvents) DisableInstalled(p); };

            return MakeRowCard(left, sw);
        }

        private static Border MakeRowCard(UIElement left, UIElement right)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(left, 0);
            Grid.SetColumn(right, 1);
            grid.Children.Add(left);
            grid.Children.Add(right);
            return new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = WpfSettings.Divider,
                Background = Brushes.Transparent,
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Child = grid,
            };
        }

        // ── 开关动作 ─────────────────────────────────────────────────────────

        /// <summary>启用外装插件：凭据已确认→后台线程 TryEnable（Initialize 预算最长 5s，不卡 UI），
        /// 完成回 UI 线程刷新；未确认→开关弹回＋提示＋直开 设置→插件 页走确认流（对齐
        /// SettingsView.OnPluginEnableClicked 的哈希判定——权限确认不可被开关绕过）。</summary>
        private void EnableInstalled(InstalledPluginInfo p, WinAgent.UI.Wpf.FluentSwitch toggle)
        {
            var loader = PluginLoader.Instance;
            var currentHash = PluginLoader.ComputeCredsHash(p.Manifest?.CredentialFiles);
            PluginStateRecord record = null;
            Program.Config?.Agent?.Plugins?.TryGetValue(p.Id, out record);
            var confirmed = record != null
                && string.Equals(record.ConfirmedCredsHash, currentHash, StringComparison.Ordinal);
            if (!confirmed)
            {
                RevertSwitch(toggle, false);
                SetStatus(Lang.T("sidepane.plugins.needConfirm"));
                try { _openSettingsPlugins?.Invoke(); } catch { }
                return;
            }

            SetStatus(null);
            var pluginId = p.Id;
            Task.Run(() =>
            {
                string err = null;
                try { loader.TryEnable(pluginId, out err); } catch (Exception ex) { err = ex.Message; }
                return err;
            }).ContinueWith(t =>
            {
                if (_shutDown) return;
                var err = t.Result;
                if (!string.IsNullOrEmpty(err))
                {
                    RevertSwitch(toggle, false);
                    SetStatus(Lang.T("sidepane.plugins.toggleFailed", err));
                }
                // 成功：StateChanged → Rebuild 归位（无需手动拨）
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void DisableInstalled(InstalledPluginInfo p)
        {
            try
            {
                PluginLoader.Instance.Disable(p.Id);   // 状态落盘＋撤桥接面＋关已开页签＋StateChanged
                SetStatus(null);
            }
            catch (Exception ex)
            {
                SetStatus(Lang.T("sidepane.plugins.toggleFailed", ex.Message));
            }
        }

        private void RevertSwitch(WinAgent.UI.Wpf.FluentSwitch toggle, bool isChecked)
        {
            _suppressSwitchEvents = true;
            try { toggle.IsChecked = isChecked; }
            finally { _suppressSwitchEvents = false; }
        }

        private void SetStatus(string text)
        {
            if (string.IsNullOrEmpty(text)) { _statusLine.Visibility = Visibility.Collapsed; return; }
            _statusLine.Text = text;
            _statusLine.Visibility = Visibility.Visible;
        }

        /// <summary>状态徽标文案（对齐 SettingsView.PluginStatusText 的取值序）。</summary>
        private static string StatusText(InstalledPluginInfo p)
        {
            if (p.State == PluginStates.Removed) return Lang.T("settings.plugins.st.removed");
            if (p.Status == PluginLoadStatus.Rejected) return Lang.T("settings.plugins.st.rejected");
            if (p.Status == PluginLoadStatus.PendingConfirm) return Lang.T("settings.plugins.st.pending");
            var isActive = p.State == PluginStates.Enabled && p.Handle != null && p.Handle.IsActive;
            if (isActive) return Lang.T("settings.plugins.st.enabled");
            if (p.State == PluginStates.AutoDisabled) return Lang.T("settings.plugins.st.autoDisabled");
            return Lang.T("settings.plugins.st.installed");
        }

        /// <summary>FluentSwitch 的宿主包装（右列右对齐＋与文字列留呼吸位）。</summary>
        private sealed class SwitchHost : Border
        {
            public readonly WinAgent.UI.Wpf.FluentSwitch Switch = new WinAgent.UI.Wpf.FluentSwitch();
            public SwitchHost()
            {
                Child = Switch;
                Margin = new Thickness(12, 0, 0, 0);
            }
        }
    }
}

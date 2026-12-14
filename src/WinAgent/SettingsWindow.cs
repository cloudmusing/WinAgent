using System;
using System.Windows;
using System.Windows.Shell;
using WinAgent.Configuration;
using WinAgent.Services;
using WinAgent.UI;
using WinAgent.UI.Wpf;

namespace WinAgent
{
    /// <summary>
    /// 设置窗（WinAgent SettingsDialog 的纯 WPF 移植宿主）：
    /// 自 旧插件工程 复制的 SettingsView 自带自绘标题栏（拖动/最小/最大/关闭），
    /// 本窗只提供无边框外壳 + WindowChrome 缩放，主题令牌照抄原链路
    /// （SettingsTheme.Apply(ThemeUtils.IsDarkHex(PanelBg)) 先于 SettingsView 构造）。
    /// </summary>
    public class SettingsWindow : Window
    {
        private readonly SettingsView _view;

        /// <summary>GuiTest：转发设置页导航自检（MCP 第 5 页）。</summary>
        internal string GuiTestSwitchMcpPage() => _view != null ? _view.GuiTestSwitchMcpPage() : "fail no-view";

        /// <summary>GuiTest：转发设置页导航自检（插件第 6 页）。</summary>
        internal string GuiTestSwitchPluginsPage() => _view != null ? _view.GuiTestSwitchPluginsPage() : "fail no-view";

        /// <summary>GuiTest：转发模型页供应商中心只读自检（2026-10-12 ZCode 化 P6）。</summary>
        internal string GuiTestProviderPage() => _view != null ? _view.GuiTestProviderPageRead() : "fail no-view";

        /// <summary>程序化切页（模型弹窗「模型管理」重接到设置窗模型页，P6）。</summary>
        internal void NavigateToPage(int index) => _view?.NavigateToPage(index);

        public SettingsWindow(Window owner)
        {
            try
            {
                SettingsTheme.Apply(ThemeUtils.IsDarkHex(
                    ConfigStore.Load()?.PanelBg, System.Drawing.Color.White));
            }
            catch { SettingsTheme.Apply(false); }

            Title = Lang.T("settings.title");
            Owner = owner;
            // 初始尺寸自适应工作区（与主窗同规则）：目标 1000×680，不超工作区 92%/90%，
            // 下限为最小窗尺寸——低分辨率屏上固定 680 高会超出可视区（2026-09-30 用户反馈）。
            var wa = SystemParameters.WorkArea;
            Width = Math.Max(820, Math.Min(1000, Math.Floor(wa.Width * 0.92)));
            Height = Math.Max(580, Math.Min(680, Math.Floor(wa.Height * 0.90)));
            MinWidth = 820; MinHeight = 580;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = SettingsTheme.WindowBg;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;

            var chrome = new WindowChrome
            {
                CaptionHeight = 0,                       // 标题栏区交给视图自绘 caption
                ResizeBorderThickness = new Thickness(6),
                // GlassFrame=1px（2026-10-12 用户需求：设置窗也要模型弹窗同款外阴影）——
                // 无边框窗 GlassFrameThickness=0 时 DWM 不画投影；≥1 即恢复系统标准阴影，
                // 1px 玻璃边视觉不可见，自绘 caption/缩放行为不受影响
                GlassFrameThickness = new Thickness(1),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(this, chrome);

            _view = new SettingsView();
            Content = _view;

            _view.CaptionDragRequested += () => { try { DragMove(); } catch { } };
            _view.CaptionMinimizeRequested += () => WindowState = WindowState.Minimized;
            _view.CaptionMaximizeToggleRequested += () =>
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            _view.CaptionCloseRequested += Close;
            _view.RequestClose += _ => Close();
            StateChanged += (s, e) => _view.OnMaximizeChanged(WindowState == WindowState.Maximized);
            Closing += (s, e) => _view.FlushPendingSave();   // 关闭前把防抖待写落盘（原对话框同款纪律）
        }
    }
}

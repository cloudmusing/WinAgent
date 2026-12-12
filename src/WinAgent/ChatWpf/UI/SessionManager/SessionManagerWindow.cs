using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace WinAgent.ChatWpf.UI.SessionManager
{
    /// <summary>
    /// 会话管理窗启动选项（Tab化 T3）：由 ChatPane（Excel UI 线程）组装，跨线程传给窗口线程。
    /// AppearanceConfig 为 Core 的 AgentConfig（纯数据）——窗口线程内经 ChatAppearanceFactory
    /// 自建实例笔刷（未冻结 Freezable 线程亲和规避，调研坑2 配套）。
    /// </summary>
    public sealed class SessionManagerLaunchOptions
    {
        public bool IsDark;
        /// <summary>锚定区域：Excel 所在屏幕工作区（物理像素）。</summary>
        public Rect Anchor;
        /// <summary>工具显示名/聊天渲染文化（zh-CN/en）。</summary>
        public string Culture = "zh-CN";
        /// <summary>会话回放：thinking 卡初始展开（聊天三态配置的"仅 always 展开历史"口径）。</summary>
        public bool ExpandThinkingHistory;
        /// <summary>会话回放：tool 卡初始展开（"仅 expanded"口径）。</summary>
        public bool ExpandToolHistory;
        /// <summary>聊天外观配置（AgentConfig）。</summary>
        public WinAgent.Core.Configuration.AgentConfig AppearanceConfig;
    }

    /// <summary>
    /// 会话管理窗宿主（2026-09-24 定罪修订：独立 STA 线程）。
    /// 键盘问题三轮排查定案：与 Excel 同线程的 WPF 窗（无论是否挂属主），字符键可达但
    /// BackSpace/方向键被 Excel 的 OLE 就地加速键预翻译消费（用户实测：退格删掉了单元格的值）
    /// ——线程级消息泵行为，撤属主无效。治本：窗口住独立 STA 线程跑自己的 Dispatcher.Run
    /// 消息泵，键盘消息全程不经 Excel。
    /// 单例：线程存活即窗口唯一；再入只 Activate + 导航。Excel 退出经 <see cref="CloseAll"/> 收线程。
    /// </summary>
    public static class SessionManagerWindowHost
    {
        private static readonly object _gate = new object();
        private static Thread _thread;
        private static SessionManagerWindow _window;
        /// <summary>删除回传订阅（多 ChatPane 换簿场景取最新订阅方）。</summary>
        private static Action<IReadOnlyList<long>> _onDeleted;

        /// <summary>窗口是否存活（测试/诊断观测）。</summary>
        public static bool IsOpen
        {
            get { lock (_gate) return _window != null; }
        }

        /// <summary>
        /// 显示或激活。options 只在建窗时生效（重开取最新）。
        /// navigateTo：建窗后立即定位的会话 id（竞态安全——经线程内执行）。
        /// onConversationsDeleted：删除回传（2026-09-26 起窗口不再有"在聊天中打开"，仅保留删除回传）。
        /// </summary>
        public static void ShowOrActivate(SessionManagerLaunchOptions options,
            long? navigateTo = null, Action<IReadOnlyList<long>> onConversationsDeleted = null)
        {
            lock (_gate)
            {
                if (onConversationsDeleted != null) _onDeleted = onConversationsDeleted;
                if (_thread != null && _thread.IsAlive && _window != null)
                {
                    var w = _window;
                    w.Dispatcher.BeginInvoke((Action)(() =>
                    {
                        w.Activate();
                        w.FocusInitialInput();
                        if (navigateTo.HasValue) w.NavigateToConversation(navigateTo.Value);
                    }));
                    return;
                }
                _thread = new Thread(StartWindowThread)
                {
                    IsBackground = true,
                    Name = "WinAgent.SessionManager"
                };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start(new object[] { options, navigateTo });
            }
        }

        /// <summary>导航定位（已开窗口时；未开则忽略——用 ShowOrActivate 的 navigateTo 兜）。</summary>
        public static void NavigateToConversation(long conversationId)
        {
            SessionManagerWindow w;
            lock (_gate) w = _window;
            w?.Dispatcher.BeginInvoke((Action)(() => w.NavigateToConversation(conversationId)));
        }

        /// <summary>ThisAddIn 退出清理：关窗 → Dispatcher 收泵 → 线程自然结束。幂等。</summary>
        public static void CloseAll()
        {
            SessionManagerWindow w;
            lock (_gate) w = _window;
            if (w == null) return;
            try { w.Dispatcher.BeginInvoke((Action)(() => w.Close())); }
            catch (Exception) { /* 退出路径容忍 */ }
        }

        private static void StartWindowThread(object state)
        {
            var args = (object[])state;
            var options = (SessionManagerLaunchOptions)args[0];
            long? navigateTo = (long?)args[1];

            // 进程韧性兜底①（2026-09-24 15:48 崩溃教训）：本线程 Dispatcher 回调内任何未处理
            // 异常默认杀死整个 Excel 进程——查看器窗口值得牺牲自身保 Excel：吞异常 + 落 ERROR。
            System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (s, e) =>
            {
                WinAgent.Core.Services.AppLogger.Error(
                    $"[SessionManager] 窗口线程未处理异常(已吞,窗口保持): {e.Exception}");
                e.Handled = true;
            };
            // 进程韧性兜底②（16:17 教训）：thread.Start 的构造路径异常不经 Dispatcher——
            // 上一版构造期 NRE 正是从这里杀的进程。整体 try/catch：构造失败=窗口不开，Excel 存活。
            try
            {
                RunWindowThread(options, navigateTo);
            }
            catch (Exception ex)
            {
                WinAgent.Core.Services.AppLogger.Error(
                    $"[SessionManager] 窗口线程构造失败(窗口不开,Excel 保持): {ex.GetType().Name}: {ex.Message} @ {ex.StackTrace}");
            }
        }

        private static void RunWindowThread(SessionManagerLaunchOptions options, long? navigateTo)
        {
            // 本窗独立线程：把线程文化设为所选语言，让日期/数字格式（"MMM d"、"HH:mm"）也随之本地化。
            // 放这里（而非窗口 ctor）是为了只影响本线程——测试里窗口建在测试线程上，不该被改文化。
            try
            {
                if (!string.IsNullOrEmpty(options.Culture))
                {
                    var ci = System.Globalization.CultureInfo.GetCultureInfo(options.Culture);
                    Thread.CurrentThread.CurrentCulture = ci;
                    Thread.CurrentThread.CurrentUICulture = ci;
                }
            }
            catch { /* 非法 culture：保持线程默认 */ }

            var window = new SessionManagerWindow(options);
            // 稳定中转：_onDeleted 由 ShowOrActivate 每次刷新（多 ChatPane 换簿场景取最新订阅方）
            window.ConversationsDeleted += ids => { Action<IReadOnlyList<long>> h; lock (_gate) h = _onDeleted; h?.Invoke(ids); };
            window.Closed += (s, e) => window.Dispatcher.InvokeShutdown();
            lock (_gate) _window = window;

            window.ShowOwned(IntPtr.Zero, options.Anchor);
            if (navigateTo.HasValue) window.NavigateToConversation(navigateTo.Value);

            Dispatcher.Run();
            lock (_gate)
            {
                if (ReferenceEquals(_window, window)) _window = null;
                _thread = null;
            }
        }
    }

    /// <summary>
    /// 会话管理综合窗本体。纪律（审核 A + 三轮键盘定罪）：
    /// ① 只允许非模态 Show（ShowDialog 会禁用同线程全部 Win32 顶层窗口）；
    /// ② 住独立 STA 线程（SessionManagerWindowHost）——同 Excel 线程时 BackSpace/方向键
    ///    被 OLE 加速键预翻译吃掉（实测退格删单元格值），属主关系无关；
    /// ③ Excel 退出经 Host.CloseAll 收线程（先于 Store.Shutdown）；
    /// ④ ShowInTaskbar=true（独立窗无属主，需任务栏/Alt-Tab 可找回——决策点 7 修订）。
    /// </summary>
    public class SessionManagerWindow : Window
    {
        /// <summary>已删会话 id 回传（2026-09-25）：若删到当前已加载会话，ChatPane 需重置关联防幽灵续聊。</summary>
        public event Action<IReadOnlyList<long>> ConversationsDeleted = delegate { };

        private readonly SessionManagerView _view;

        /// <summary>主视图（internal：测试驱动搜索浮层开关等交互）。</summary>
        internal SessionManagerView View => _view;

        internal SessionManagerWindow(SessionManagerLaunchOptions options)
        {
            SessionManagerTheme.Init(options.IsDark);
            SessionManagerText.Init(options.Culture);
            Title = SessionManagerText.T("win.title");
            // 自绘窗图标：不设则沿用宿主进程图标（=Excel 的绿色图标），标题栏/任务栏会被当成 Excel（用户反馈 2026-09-26）
            Icon = SessionManagerIcon.Create();
            ShowInTaskbar = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            // 默认 1240×700（2026-09-24 调宽：三列配比 左300/中~/右460 需要更大画布；仍按 Excel 屏工作区居中）
            Width = 1240;
            Height = 700;
            MinWidth = 900;
            MinHeight = 480;
            Background = SessionManagerTheme.Bg;

            _view = new SessionManagerView(options);
            _view.ConversationsDeleted += ids => ConversationsDeleted(ids);
            Content = _view;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    // 先给视图消费（关确认框/行菜单/退出复选模式），再退搜索态，最后关窗
                    if (_view.TryHandleKey(e.Key, Keyboard.Modifiers)) return;
                    if (!_view.TryConsumeEscape()) Close();
                    return;
                }
                // 复选模式其它键（Ctrl+A / Del / Space）
                if (_view.TryHandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
            };
        }

        /// <summary>初始焦点进搜索框（宿主线显示入口调用）。</summary>
        public void FocusInitialInput() => _view.FocusSearchBox();

        /// <summary>
        /// 显示入口（无属主独立窗——2026-09-24 定罪：挂 Excel 属主的非模态 WPF 窗，字符键可达但
        /// BackSpace/方向键被 Office 消息泵预翻译吃掉；同线程无属主同样中招，故窗口住独立线程）。
        /// anchorBounds 为 Excel 所在屏幕工作区（物理像素）。
        ///
        /// 定位 = **一次性**（用户反馈 2026-09-26：原两段式"先按 100% 预定位 → Show → 再跳到正中"会看到
        /// 窗口先出现再移动）：显示前先用 EnsureHandle 建 HWND（不显示）拿到真实 DPI 缩放，再居中并收紧
        /// 尺寸，Show 之后不再移动。Show 后仅当实际缩放与预估不符（多屏异 DPI 等）才纠正一次——正常为 no-op。
        /// 不用 Opacity 技巧（2026-09-24 用户实测黑闪定罪：窗口 Opacity&lt;1 会切分层窗口路径，
        /// Win7 首帧整窗黑然后才显示内容）。
        /// </summary>
        public void ShowOwned(IntPtr ownerHwnd, Rect anchorBounds)
        {
            double dip = 1.0;
            try
            {
                // EnsureHandle：只建 HWND、不显示；再用 HwndSource.FromHwnd 读真实缩放。
                // 注意坑（2026-09-26 实测 125% 屏）：Show 之前 PresentationSource.FromVisual(this) 恒为 null，
                // 只有 HwndSource.FromHwnd(EnsureHandle 得到的 hwnd) 能读到正确值（1.25）；用前者会退化成 1.0
                // → 先定位错、Show 后再被纠正 → 用户看到"先出现再跳到正中"。
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
                var src = System.Windows.Interop.HwndSource.FromHwnd(hwnd);
                if (src?.CompositionTarget != null) dip = src.CompositionTarget.TransformToDevice.M11;
            }
            catch { /* 取不到按 1.0（Show 后的兜底会纠正） */ }
            if (!(dip > 0)) dip = 1.0;

            FitAndCenter(anchorBounds, dip, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            Show();
            try
            {
                var src = PresentationSource.FromVisual(this);
                double dip2 = src?.CompositionTarget?.TransformToDevice.M11 ?? dip;
                if (dip2 > 0 && Math.Abs(dip2 - dip) > 0.001)
                    FitAndCenter(anchorBounds, dip2, ActualWidth, ActualHeight);
            }
            catch { /* 纠正失败保持已定位 */ }
            Activate();
            _view.FocusSearchBox();
        }

        /// <summary>按工作区（物理像素）收紧尺寸并居中：DIP 尺寸 → 物理换算用 dip。</summary>
        private void FitAndCenter(Rect workArea, double dip, double wDip, double hDip)
        {
            if (wDip > workArea.Width / dip - 16) wDip = Math.Max(MinWidth, workArea.Width / dip - 16);
            if (hDip > workArea.Height / dip - 16) hDip = Math.Max(MinHeight, workArea.Height / dip - 16);
            Width = wDip;
            Height = hDip;
            Left = Math.Max(0, (workArea.Left + (workArea.Width - wDip * dip) / 2d) / dip);
            Top = Math.Max(0, (workArea.Top + Math.Max(0, (workArea.Height - hDip * dip) / 2d)) / dip);
        }

        /// <summary>导航定位到某会话（右键"轨迹"入口）：展开所属组、选中，并切到"轨迹"Tab 直接看轨迹。</summary>
        public void NavigateToConversation(long conversationId) => _view.NavigateToConversation(conversationId);
    }
}

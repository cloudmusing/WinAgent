using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WinAgent.UI
{
    /// <summary>
    /// 弹出菜单共享外壳：统一窗体配置、不抢焦点的激活策略、柔和落影 + 圆角裁剪、
    /// ease-out 淡入动画，以及点击外部/Owner 失活关闭的三重防御机制。
    /// 子类只需往 <see cref="Shell"/> 填充内容、设置 <see cref="Shell"/> 尺寸并调用
    /// <see cref="FinishLayout"/> 即可，无需关心外壳绘制与关闭逻辑。
    /// </summary>
    public abstract class ApplePopupBase : Form
    {
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int WM_NCRBUTTONDOWN = 0x00A4;
        private const int WM_NCMBUTTONDOWN = 0x00A7;

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        /// <summary>弹窗四周的阴影留白(px)。ChatPane 定位时需据此补偿，让内容区对齐锚点。</summary>
        public const int ShadowMargin = 7;

        // 默认半径；子类可在调用 FinishLayout 前通过属性覆盖。
        protected int OuterRadius { get; set; } = 14;
        protected int InnerRadius { get; set; } = 11;

        /// <summary>
        /// 暗色主题标志：构造时按面板背景亮度判定（与消息区/输入面板同一口径）。
        /// 子类的颜色字段可据此在浅/暗双套间切换。
        /// </summary>
        protected static bool IsDark { get; private set; }

        /// <summary>弹窗圆角边框色（浅色浅灰 / 暗色深灰）。</summary>
        protected Color PopupBorder { get; set; } = Color.FromArgb(0xDD, 0xDD, 0xE2);
        // 暗色弹窗配套色。
        protected static readonly Color DarkPopupBg = Color.FromArgb(0x26, 0x26, 0x2E);
        protected static readonly Color DarkPopupBorder = Color.FromArgb(0x3A, 0x3A, 0x44);

        /// <summary>内容容器：子类填充并布局它的子控件，再设置其 Width/Height。</summary>
        protected Panel Shell { get; }

        private PopupDismissMessageFilter _dismissFilter;
        private LowLevelMouseProc _mouseHookProc;
        private IntPtr _mouseHook = IntPtr.Zero;
        private Timer _fadeInTimer;
        private int _fadeInStep;

        /// <summary>
        /// 底层 per-pixel alpha 阴影窗体（双窗体方案）。
        /// 本 Form 是纯内容窗（ClientSize = 内容尺寸，四角被 Region 裁掉露出此阴影），
        /// 柔和落影由 ShadowForm 承载——它比本 Form 大一圈 ShadowMargin，透明叠加在桌面上。
        /// </summary>
        private LayeredShadowForm _shadowForm;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOOWNERZORDER = 0x0200;

        /// <summary>
        /// 是否因"点击弹窗外部"而关闭（区别于选中项/Owner 失活等正常关闭）。
        /// 调用方可据此判断：触发按钮的同一轮点击会先被钩子关闭弹窗、再触发按钮 Click，
        /// 此时不应重新打开，否则点同一个按钮永远变成"关闭→重开"。
        /// </summary>
        public bool ClosedByOutsideClick { get; private set; }

        // ── 淡入动画 ──
        // ease-out：开始快、收尾平滑，约 150ms 完成。仅出现时淡入，关闭仍即时，
        // 兼顾"出现顺滑、消失干脆"。消除突现时的晃动感，又不显得拖沓。
        private const int FadeInTotalSteps = 9;
        private const int FadeInIntervalMs = 16;

        protected ApplePopupBase()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;

            // 暗色主题判定：按面板背景亮度。暗色弹窗底色/边框切深色，与消息区统一。
            try
            {
                var cfg = WinAgent.Configuration.ConfigStore.Load();
                IsDark = ThemeUtils.IsDarkHex(cfg?.PanelBg, Color.White);
            }
            catch { IsDark = false; }
            var popupBg = IsDark ? DarkPopupBg : Color.White;
            if (IsDark) PopupBorder = DarkPopupBorder;

            BackColor = popupBg;
            // 双缓冲：覆盖 OnPaint（圆角边框）与背景擦除，消除首次显示时的白闪/晃动。
            DoubleBuffered = true;
            // 创建即透明，保证 Show() 首帧不可见，由 OnShown 启动淡入，避免"先全显再变透明"的闪现。
            Opacity = 0;

            // Shell 贴本 Form 左上角（双窗体后本 Form 即纯内容区，不再为阴影留 ShadowMargin 偏移）。
            Shell = new Panel
            {
                Left = 0,
                Top = 0,
                BackColor = popupBg
            };
            Controls.Add(Shell);
        }

        /// <summary>
        /// 子类完成 Shell 内容构建并设置好 Shell 的 Width/Height 后调用此方法，
        /// 据此把本 Form 的 ClientSize 设为纯内容尺寸、应用圆角 Region（裁四角露出底层阴影）。
        /// 柔和落影由独立的 ShadowForm 承载（OnShown 时创建），不再在本 Form 上绘制。
        /// </summary>
        protected void FinishLayout()
        {
            int contentWidth = Shell.Width;
            int contentHeight = Shell.Height;

            // 本 Form 即纯内容区（不含阴影留白）：阴影留白在底层 ShadowForm 上。
            ClientSize = new Size(contentWidth, contentHeight);
            // 圆角 Region 裁本 Form 四角：裁掉处透出底层 ShadowForm 的阴影，自然过渡无白角。
            Region = System.Drawing.Region.FromHrgn(CreateRoundRectRgn(0, 0, Width, Height, OuterRadius, OuterRadius));
            UpdateShellRegion();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            EnsureShadowForm();

            if (_dismissFilter == null)
            {
                _dismissFilter = new PopupDismissMessageFilter(this);
                Application.AddMessageFilter(_dismissFilter);
            }

            if (Owner != null)
            {
                Owner.Deactivate -= OwnerOnDeactivate;
                Owner.Deactivate += OwnerOnDeactivate;
            }

            EnsureMouseHook();
            StartFadeIn();
        }

        // 创建并显示底层 ShadowForm：尺寸 = 本 Form 内容尺寸 + 四周 ShadowMargin，
        // 位置 = 本 Form 左上角 - ShadowMargin（使其阴影环正好包住本 Form）。
        // 用 SetWindowPos 把 ShadowForm 压到本 Form 正下方，保证阴影在内容之下而不遮挡交互。
        // ShadowForm 用 WS_EX_TRANSPARENT 鼠标穿透，故其 Z 序紧贴本 Form 即可。
        private void EnsureShadowForm()
        {
            if (_shadowForm == null)
            {
                _shadowForm = new LayeredShadowForm();
                _shadowForm.Tag = this; // 标识归属，便于 ThisAddIn 统一关闭时识别
            }

            var total = new Size(ClientSize.Width + 2 * ShadowMargin, ClientSize.Height + 2 * ShadowMargin);
            _shadowForm.StartPosition = FormStartPosition.Manual;
            _shadowForm.Location = new Point(Left - ShadowMargin, Top - ShadowMargin);
            _shadowForm.SetShadow(total, ShadowMargin, InnerRadius);

            // 共享同一 Owner（宿主主窗口）保证 Z 序都在其之上；但不接 Deactivate 关闭（生命周期跟随本 Form）。
            _shadowForm.Show(Owner);

            // 把 ShadowForm 压到本 Form 正下方（hWndInsertAfter = 本 Form Handle）。
            SetWindowPos(_shadowForm.Handle, Handle, 0, 0, 0, 0,
                SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE | SWP_NOOWNERZORDER);
        }

        private void SyncShadowForm()
        {
            if (_shadowForm == null || !Visible) return;
            _shadowForm.SyncLocation(new Point(Left - ShadowMargin, Top - ShadowMargin));
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            SyncShadowForm();
        }

        private void StartFadeIn()
        {
            if (_fadeInTimer != null)
                return;

            _fadeInStep = 0;
            _fadeInTimer = new Timer { Interval = FadeInIntervalMs };
            _fadeInTimer.Tick += (s, ev) =>
            {
                _fadeInStep++;
                // ease-out 曲线：t' = 1 - (1 - t)^2，前几步跨度大、后几步细收。
                float t = _fadeInStep / (float)FadeInTotalSteps;
                float eased = 1f - (1f - t) * (1f - t);
                Opacity = eased;
                // 阴影与内容同步淡入：复用缓存阴影位图，只改整体 alpha（不重画）。
                _shadowForm?.SetAlpha((byte)(eased * 255));

                if (_fadeInStep >= FadeInTotalSteps)
                {
                    Opacity = 1;
                    _shadowForm?.SetAlpha(255);
                    _fadeInTimer.Stop();
                    _fadeInTimer.Dispose();
                    _fadeInTimer = null;
                }
            };
            _fadeInTimer.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ReleaseMouseHook();

            if (_dismissFilter != null)
            {
                Application.RemoveMessageFilter(_dismissFilter);
                _dismissFilter = null;
            }

            if (Owner != null)
                Owner.Deactivate -= OwnerOnDeactivate;

            if (_fadeInTimer != null)
            {
                _fadeInTimer.Stop();
                _fadeInTimer.Dispose();
                _fadeInTimer = null;
            }

            // 关闭底层阴影窗体（生命周期跟随本 Form）。
            if (_shadowForm != null)
            {
                try { _shadowForm.Close(); _shadowForm.Dispose(); } catch { }
                _shadowForm = null;
            }

            base.OnFormClosed(e);
        }

        /// <summary>
        /// Dispose 路径补卸：OnFormClosed 仅在 Close 时触发，Dispose 不一定经过 Close
        /// （外部直接 Dispose 时 OnFormClosed 不会运行），导致低层鼠标 hook、淡入定时器、
        /// 阴影窗体等本地资源泄漏。此重写在 disposing 时幂等释放这些资源。
        /// ReleaseMouseHook 内部判 _mouseHook==IntPtr.Zero 幂等，与 OnFormClosed 重复调用安全。
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseMouseHook();

                if (_dismissFilter != null)
                {
                    try { Application.RemoveMessageFilter(_dismissFilter); } catch { }
                    _dismissFilter = null;
                }

                if (_fadeInTimer != null)
                {
                    try { _fadeInTimer.Stop(); _fadeInTimer.Dispose(); } catch { }
                    _fadeInTimer = null;
                }

                if (_shadowForm != null)
                {
                    try { _shadowForm.Close(); _shadowForm.Dispose(); } catch { }
                    _shadowForm = null;
                }
            }
            base.Dispose(disposing);
        }

        // ── 圆角边框 ──
        // 柔和落影由独立的底层 ShadowForm（per-pixel alpha）承载，不再在此 OnPaint 绘制——
        // 原先在此画多层半透明黑模拟阴影，但叠加在白色 Form 背景上，外围 alpha 衰减处透出白色，
        // 形成阴影外围"白框"和四角"白角"。现在本 Form 是纯内容区，只画 shell 圆角细边框。
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var shellRect = new Rectangle(0, 0, Shell.Width, Shell.Height);

            // shell 内圆角细边框
            using (var shellPath = BuildRoundRectPath(shellRect, InnerRadius))
            using (var pen = new Pen(PopupBorder, 1))
                g.DrawPath(pen, shellPath);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Width > 0 && Height > 0)
                Region = System.Drawing.Region.FromHrgn(CreateRoundRectRgn(0, 0, Width, Height, OuterRadius, OuterRadius));
            UpdateShellRegion();

            // 尺寸变化时同步阴影位图（若 ShadowForm 已创建）。
            if (_shadowForm != null && Visible)
            {
                var total = new Size(ClientSize.Width + 2 * ShadowMargin, ClientSize.Height + 2 * ShadowMargin);
                _shadowForm.Location = new Point(Left - ShadowMargin, Top - ShadowMargin);
                _shadowForm.SetShadow(total, ShadowMargin, InnerRadius);
            }
        }

        /// <summary>
        /// 点击外部关闭的命中区域：包含阴影环（用 ShadowForm.Bounds）。
        /// 本 Form 是纯内容区，其 Bounds 不含阴影；若直接用 Bounds 判断，点在阴影像素会被误判为外部而关闭。
        /// </summary>
        private Rectangle HitTestBounds => _shadowForm != null ? _shadowForm.Bounds : Bounds;

        /// <summary>关闭前的回调点：子类可在此刷新结果属性（如勾选状态变化）。</summary>
        protected virtual void OnBeforeClose() { }

        private void OwnerOnDeactivate(object sender, EventArgs e)
        {
            SafeClose();
        }

        /// <summary>安全关闭：防止在 Dispose/不可见时重复关闭；先回填结果再异步 Close。</summary>
        /// <param name="byOutsideClick">是否因点击弹窗外部触发（用于调用方抑制触发按钮的同一轮重开）。</param>
        protected void SafeClose(bool byOutsideClick = false)
        {
            if (IsDisposed || Disposing || !Visible)
                return;

            ClosedByOutsideClick = byOutsideClick;
            OnBeforeClose();
            BeginInvoke((Action)(() =>
            {
                if (!IsDisposed && !Disposing)
                    Close();
            }));
        }

        private void EnsureMouseHook()
        {
            if (_mouseHook != IntPtr.Zero)
                return;

            _mouseHookProc = MouseHookCallback;
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, IntPtr.Zero, 0);
        }

        private void ReleaseMouseHook()
        {
            if (_mouseHook == IntPtr.Zero)
                return;

            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
            _mouseHookProc = null;
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = unchecked((int)wParam.ToInt64());
                switch (msg)
                {
                    case WM_LBUTTONDOWN:
                    case WM_RBUTTONDOWN:
                    case WM_MBUTTONDOWN:
                    case WM_NCLBUTTONDOWN:
                    case WM_NCRBUTTONDOWN:
                    case WM_NCMBUTTONDOWN:
                    {
                        var mouse = Control.MousePosition;
                        if (!HitTestBounds.Contains(mouse))
                            SafeClose(byOutsideClick: true);
                        break;
                    }
                }
            }

            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        // ── shell 圆角裁剪 ──
        // 必须给 Shell 自身设圆角 Region：Shell 是矩形白底面板，绘制在 Form.OnPaint 之上，
        // 若不裁圆角，它的四个直角会覆盖到 shellRect 圆角弧线之外、本应显示阴影的四角，
        // 把阴影盖成白色，视觉上就是"四角无阴影、无边框的白角"（即历史上反复出现的回归）。
        // 注：CreateRoundRectRgn 的 w/h 是椭圆直径(非半径)，与 BuildRoundRectPath 的 radius 语义不同，
        // 这里传 InnerRadius(=11) 当直径 → 实际裁角半径约 5.5，足够切掉直角又留出阴影环。
        private void UpdateShellRegion()
        {
            if (Shell == null || Shell.Width <= 0 || Shell.Height <= 0)
                return;

            Shell.Region = System.Drawing.Region.FromHrgn(
                CreateRoundRectRgn(0, 0, Shell.Width, Shell.Height, InnerRadius, InnerRadius));
        }

        // internal 以供 LayeredShadowForm 生成阴影位图时复用同一套圆角路径口径。
        internal static GraphicsPath BuildRoundRectPath(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // 顶部两角圆角、底部两角直角的路径。供弹窗 header 顶栏使用：让深色顶栏自绘
        // 顶部圆角弧线、与 Shell.Region 裁角弧线重合，避免被 Region 切成"白角"导致 header 显窄。
        // radius 语义同 BuildRoundRectPath（半径，非直径）。
        internal static GraphicsPath BuildTopRoundPath(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            // 左上圆角
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            // 顶边到右上圆角
            path.AddLine(rect.X + d, rect.Y, rect.Right - d, rect.Y);
            // 右上圆角
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            // 右边直线下到右下角
            path.AddLine(rect.Right, rect.Y + d, rect.Right, rect.Bottom);
            // 底边直线
            path.AddLine(rect.Right, rect.Bottom, rect.X, rect.Bottom);
            // 左边直线上到左上圆角起点
            path.AddLine(rect.X, rect.Bottom, rect.X, rect.Y + d);
            path.CloseFigure();
            return path;
        }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        private sealed class PopupDismissMessageFilter : IMessageFilter
        {
            private readonly ApplePopupBase _popup;

            public PopupDismissMessageFilter(ApplePopupBase popup)
            {
                _popup = popup;
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (_popup.IsDisposed || !_popup.Visible)
                    return false;

                switch (m.Msg)
                {
                    case WM_LBUTTONDOWN:
                    case WM_RBUTTONDOWN:
                    case WM_MBUTTONDOWN:
                    case WM_NCLBUTTONDOWN:
                    case WM_NCRBUTTONDOWN:
                    {
                        var mouse = Control.MousePosition;
                        if (!_popup.HitTestBounds.Contains(mouse))
                            _popup.SafeClose(byOutsideClick: true);
                        break;
                    }
                }

                return false;
            }
        }
    }
}

using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using WinAgent.UI.Wpf;

namespace WinAgent.UI
{
    /// <summary>
    /// 模型新增/编辑窗体的 WinForms 薄壳：无边框圆角卡片 + ElementHost 嵌 WPF ModelEditView。
    /// 模态对话框。WPF 内部触发拖动/最小化/最大化/关闭，通过事件回调到此 Form 执行。
    /// 保留对外契约：ShowDialog() 返回 DialogResult.OK / Cancel。
    /// </summary>
    public class ModelEditDialogWpf : Form
    {
        private const int CornerRadius = 14;

        // ── Win32 ──
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int HTCAPTION = 2;
        private const int SC_MINIMIZE = 0xF020;
        private const int SC_MAXIMIZE = 0xF030;
        private const int SC_RESTORE = 0xF120;
        private const int CS_DROPSHADOW = 0x00020000;
        private const int WS_MAXIMIZEBOX = 0x00010000;
        private const int ResizeBorder = 6; // 不可见缩放命中边框宽度

        private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13;
        private const int HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);

        private readonly ModelEditView _view;
        private Rectangle _restoreBounds = Rectangle.Empty;
        private bool _isPseudoMaximized;
        private bool _initialPositionApplied;

        /// <summary>
        /// 模态打开模型管理窗体。保存/删除已在窗内通过 vm 完成并写盘。
        /// initialKey 指定打开时默认编辑哪个已存在模型（null = 进入第一个供应商的新增态）。
        /// 返回值：窗口内是否发生过增删改（供调用方决定是否刷新设置页）。
        /// </summary>
        public static bool Show(IWin32Window owner, SettingsViewModel vm, string initialKey = null)
        {
            try
            {
                using (var dlg = new ModelEditDialogWpf(vm, initialKey))
                {
                    dlg.ShowDialog(owner);
                    return dlg._view.Dirty;
                }
            }
            catch (Exception ex)
            {
                WinAgent.Core.Services.AppLogger.Error($"ModelEditDialogWpf.Show failed: {ex}");
                MessageBox.Show(
                    "打开模型窗体失败：" + ex.GetType().Name + "\n\n" + ex.Message + "\n\n" + ex.StackTrace,
                    "智格AI助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        public ModelEditDialogWpf(SettingsViewModel vm, string initialKey = null)
        {
            FormBorderStyle = FormBorderStyle.None;
            // 初始尺寸自适应工作区（主窗/设置窗同规则）：目标 1000×920，不超工作区 92%/90%，
            // 下限为最小窗尺寸——低分辨率屏上固定 920 高必然超出可视区（2026-09-30）。
            var wa = Screen.PrimaryScreen.WorkingArea;
            this.Size = new Size(
                Math.Max(820, Math.Min(1000, wa.Width * 92 / 100)),
                Math.Max(580, Math.Min(920, wa.Height * 90 / 100)));
            this.MinimumSize = new Size(820, 580);
            // 先应用设置窗口主题（与 SettingsDialog 同口径，幂等），外壳底色跟随。
            try { SettingsTheme.Apply(ThemeUtils.IsDarkHex(WinAgent.Configuration.ConfigStore.Load()?.PanelBg, Color.White)); }
            catch { SettingsTheme.Apply(false); }
            this.BackColor = SettingsTheme.IsDark ? Color.FromArgb(0x20, 0x20, 0x20) : Color.White; // 兜底，实际被 WPF 铺满
            this.Font = new Font("Segoe UI", 9.5F);
            this.StartPosition = FormStartPosition.Manual;
            this.MaximizeBox = true;        // 允许 NC 命中 + 最大化
            this.MinimizeBox = false;
            this.ShowIcon = false;
            this.DoubleBuffered = true;

            // ElementHost 嵌入 WPF 视图
            var host = new ElementHost
            {
                Dock = DockStyle.Fill,
                BackColorTransparent = true,
                BackColor = SettingsTheme.IsDark ? Color.FromArgb(0x20, 0x20, 0x20) : Color.White
            };
            _view = new ModelEditView(vm, initialKey);
            host.Child = _view;
            this.Controls.Add(host);

            // WPF → WinForms 事件桥接
            _view.CaptionDragRequested += BeginDragMove;
            _view.CaptionMinimizeRequested += () => SendMessage(Handle, 0x0112, (IntPtr)SC_MINIMIZE, IntPtr.Zero); // WM_SYSCOMMAND
            _view.CaptionMaximizeToggleRequested += ToggleMaximize;
            _view.CloseRequested += () => this.Close();

            SizeChanged += (s, e) =>
            {
                ApplyRoundedRegion();
                _view.OnMaximizeChanged(_isPseudoMaximized);
            };
        }

        // CS_DROPSHADOW 给无边框窗口加系统柔和阴影（Win7+）。
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= WS_MAXIMIZEBOX; // 保留，否则 MaximizeBox/WindowState 异常
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        // WM_NCHITTEST：最大化时不缩放；外圈 6px 返回各向缩放命中。
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                var screenPt = DecodeLowWordHighWord(m.LParam);
                var client = PointToClient(screenPt);
                m.Result = (IntPtr)HitTestNc(client);
                return;
            }
            base.WndProc(ref m);
        }

        private int HitTestNc(Point p)
        {
            if (WindowState == FormWindowState.Maximized) return 0; // 最大化不缩放

            if (_isPseudoMaximized) return 0;
            int rb = ResizeBorder;
            bool onLeft = p.X >= 0 && p.X < rb;
            bool onRight = p.X <= Width && p.X > Width - rb;
            bool onTop = p.Y >= 0 && p.Y < rb;
            bool onBottom = p.Y <= Height && p.Y > Height - rb;

            if (onTop && onLeft) return HTTOPLEFT;
            if (onTop && onRight) return HTTOPRIGHT;
            if (onBottom && onLeft) return HTBOTTOMLEFT;
            if (onBottom && onRight) return HTBOTTOMRIGHT;
            if (onLeft) return HTLEFT;
            if (onRight) return HTRIGHT;
            if (onTop) return HTTOP;
            if (onBottom) return HTBOTTOM;

            return 0; // 内部区域：交给 WPF 处理（标题栏拖动 + 按钮）
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            ApplyRoundedRegion();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyRoundedRegion();
        }

        private void BeginDragMove()
        {
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }

        private void ToggleMaximize()
        {
            if (_isPseudoMaximized)
            {
                if (_restoreBounds != Rectangle.Empty)
                {
                    Bounds = _restoreBounds;
                    _restoreBounds = Rectangle.Empty;
                }
                _isPseudoMaximized = false;
            }
            else
            {
                _restoreBounds = Bounds;
                Bounds = GetCurrentScreenWorkingArea();
                _isPseudoMaximized = true;
            }

            ApplyRoundedRegion();
            _view.OnMaximizeChanged(_isPseudoMaximized);
        }

        private void ApplyRoundedRegion()
        {
            // 守卫：关闭时 OnSizeChanged 可能触发，此时不应在已释放句柄上建 Region
            if (IsDisposed || Width <= 0 || Height <= 0) return;
            if (_isPseudoMaximized)
                Region = null; // 最大化铺满，不裁切
            else
                Region = System.Drawing.Region.FromHrgn(
                    CreateRoundRectRgn(0, 0, Width, Height, CornerRadius, CornerRadius));
        }

        private static Point DecodeLowWordHighWord(IntPtr lParam)
        {
            int l = lParam.ToInt32();
            return new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyInitialScreenPosition();
        }

        private void ApplyInitialScreenPosition()
        {
            if (_initialPositionApplied) return;
            _initialPositionApplied = true;

            var workingArea = GetCurrentScreenWorkingArea();
            int x = workingArea.Left + Math.Max(0, (workingArea.Width - Width) / 2);
            int y = workingArea.Top + Math.Max(0, (workingArea.Height - Height) / 2);
            Location = new Point(x, y);
        }

        private Rectangle GetCurrentScreenWorkingArea()
        {
            var screen = Owner != null ? Screen.FromHandle(Owner.Handle) : Screen.FromControl(this);
            return screen.WorkingArea;
        }
    }
}

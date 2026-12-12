using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WinAgent.UI
{
    /// <summary>
    /// 弹窗柔和落影的承载窗体：per-pixel alpha（UpdateLayeredWindow）。
    ///
    /// 为何需要它：<see cref="ApplePopupBase"/> 原先在 Form 的 OnPaint 里画多层半透明黑模拟阴影，
    /// 但半透明黑叠加在 Form 的白色背景上，阴影外围 alpha 衰减到 0 时透出白色，形成一圈"白框"
    /// 和四角"白角"。半透明阴影必须叠加在透明（露出桌面）背景上才能正确呈现。
    ///
    /// 本窗体用 WS_EX_LAYERED + UpdateLayeredWindow 提交一张 32bit ARGB 位图：四周画柔和半透明黑，
    /// 中心内容区 alpha=0（透明，让上层 popup 透出）。系统按每像素 alpha 合成到桌面，阴影真正透明。
    /// 配合 WS_EX_TRANSPARENT 实现鼠标穿透——本窗体只负责"画"，不接收任何输入。
    ///
    /// 注意（重要坑）：UpdateLayeredWindow 要求位图是**预乘 alpha**（premultiplied alpha）格式。
    /// GDI+ Bitmap 默认是直通 alpha，直接喂进去半透明边缘会发亮/出现白边（视觉上和原白框很像）。
    /// 故每次生成位图后必须调 <see cref="PreMultiplyAlpha"/> 做预乘处理。
    /// </summary>
    internal sealed class LayeredShadowForm : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;
        private const uint ULW_ALPHA = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int CX, CY; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, uint dwFlags);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        /// <summary>当前缓存的阴影位图（已预乘 alpha）。淡入时复用，只改 SourceConstantAlpha，不重画。</summary>
        private Bitmap _shadowBmp;
        private byte _currentAlpha = 255;

        internal LayeredShadowForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            // 无可见的 Form 背景：显示完全由提交的 ARGB 位图决定。
            BackColor = Color.Black;
            DoubleBuffered = false; // Layered Window 自带合成，不需要 WinForms 双缓冲
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        /// <summary>
        /// 生成阴影位图并提交给 layered 窗体。应在窗体 Show 之前或尺寸变化后调用。
        /// </summary>
        /// <param name="totalSize">整窗尺寸（= 内容尺寸 + 2*shadowMargin）。</param>
        /// <param name="shadowMargin">四周阴影留白。</param>
        /// <param name="innerRadius">内容区圆角半径（阴影最内层紧贴此圆角向外扩散）。</param>
        internal void SetShadow(Size totalSize, int shadowMargin, int innerRadius)
        {
            if (totalSize.Width <= 0 || totalSize.Height <= 0) return;

            ClientSize = totalSize;

            _shadowBmp?.Dispose();
            _shadowBmp = DrawShadowBitmap(totalSize.Width, totalSize.Height, shadowMargin, innerRadius);
            PreMultiplyAlpha(_shadowBmp);

            Present(currentScreenLocation(), _currentAlpha);
        }

        /// <summary>淡入/淡出：只改整体不透明度，复用缓存的阴影位图（不重画）。</summary>
        internal void SetAlpha(byte alpha)
        {
            if (_shadowBmp == null) return;
            if (alpha == _currentAlpha) return;
            _currentAlpha = alpha;
            Present(currentScreenLocation(), alpha);
        }

        /// <summary>同步位置（上层 popup 移动时调用，使其阴影跟随）。</summary>
        internal void SyncLocation(Point screenLocation)
        {
            if (_shadowBmp == null) return;
            Present(screenLocation, _currentAlpha);
        }

        private Point currentScreenLocation() => new Point(Location.X, Location.Y);

        // 将缓存位图提交给 layered 窗体：选入内存 DC，UpdateLayeredWindow 以 per-pixel alpha 合成。
        private void Present(Point screenPos, byte alpha)
        {
            if (_shadowBmp == null) return;

            IntPtr screenDC = GetDC(IntPtr.Zero);
            IntPtr memDC = CreateCompatibleDC(screenDC);
            IntPtr hBmp = _shadowBmp.GetHbitmap(Color.FromArgb(0));
            IntPtr oldBmp = SelectObject(memDC, hBmp);

            var pos = new POINT { X = screenPos.X, Y = screenPos.Y };
            var size = new SIZE { CX = _shadowBmp.Width, CY = _shadowBmp.Height };
            var ptSrc = new POINT();
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = alpha,
                AlphaFormat = AC_SRC_ALPHA
            };

            UpdateLayeredWindow(Handle, screenDC, ref pos, ref size, memDC, ref ptSrc, 0, ref blend, ULW_ALPHA);

            SelectObject(memDC, oldBmp);
            DeleteObject(hBmp);
            DeleteDC(memDC);
            ReleaseDC(IntPtr.Zero, screenDC);
        }

        // 生成 ARGB 阴影位图：四周画多层半透明黑（从内向外渐淡），中心内容区保持完全透明。
        // 复用 ApplePopupBase 的阴影视觉口径（多层圆角填充），但叠加目标是透明背景而非白底。
        private static Bitmap DrawShadowBitmap(int w, int h, int shadowMargin, int innerRadius)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.FromArgb(0, 0, 0, 0)); // 全透明起点

                // shellRect = 内容区矩形（位于阴影留白内侧）。
                var shellRect = new Rectangle(shadowMargin, shadowMargin, w - 2 * shadowMargin, h - 2 * shadowMargin);

                // 多层半透明黑：i=shadowMargin 最外层（最淡），i=1 最内层（最浓）。
                // 峰值 ~14（与原 ApplePopupBase.OnPaint 一致），保持阴影浓度不变。
                for (int i = shadowMargin; i >= 1; i--)
                {
                    int alphaVal = (int)(14 * (1 - (i - 1) / (float)shadowMargin));
                    if (alphaVal <= 0) continue;
                    var rect = Rectangle.Inflate(shellRect, i, i);
                    using (var path = ApplePopupBase.BuildRoundRectPath(rect, innerRadius + i))
                    using (var brush = new SolidBrush(Color.FromArgb(alphaVal, 0, 0, 0)))
                        g.FillPath(brush, path);
                }

                // 注意：shellRect 内部不画任何东西，保持 alpha=0，让上层 popup 内容透出。
            }
            return bmp;
        }

        // 预乘 alpha：对每个像素 rgb = rgb * a / 255。
        // UpdateLayeredWindow 要求预乘格式，否则半透明阴影边缘会发亮/出现白边。
        private static void PreMultiplyAlpha(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            var rect = new Rectangle(0, 0, w, h);
            var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                byte[] buf = new byte[stride * h];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                for (int p = 0; p < buf.Length; p += 4)
                {
                    byte a = buf[p + 3];
                    if (a == 0)
                    {
                        buf[p] = buf[p + 1] = buf[p + 2] = 0;
                        continue;
                    }
                    buf[p] = (byte)(buf[p] * a / 255);     // B
                    buf[p + 1] = (byte)(buf[p + 1] * a / 255); // G
                    buf[p + 2] = (byte)(buf[p + 2] * a / 255); // R
                    // A 不变
                }
                Marshal.Copy(buf, 0, data.Scan0, buf.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _shadowBmp?.Dispose();
                _shadowBmp = null;
            }
            base.Dispose(disposing);
        }
    }
}

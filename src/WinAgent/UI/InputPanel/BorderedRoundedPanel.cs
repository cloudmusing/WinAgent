using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WinAgent.UI
{
    public class BorderedRoundedPanel : Panel
    {
        private Color _bg;
        private int _radius;

        // 聚焦动画状态：_focusProgress 0=未聚焦, 1=聚焦
        private double _focusProgress;
        private bool _focused;
        private System.Diagnostics.Stopwatch _focusSw;
        private const double FocusDurationMs = 160;

        // 颜色端点(与 WPF 版 SetFocused 一致)
        // 未聚焦边框色：B0B0B0(176)，比原 C8C8C8 加深一档更易辨识(仍属中性灰)。
        private static readonly Color IdleBorder = Color.FromArgb(0xB0, 0xB0, 0xB0);
        private static readonly Color FocusedBorder = Color.FromArgb(0x00, 0x71, 0xE3);
        private static readonly Color FocusGlow = Color.FromArgb(0x00, 0x71, 0xE3);

        public BorderedRoundedPanel(Color bg, Color borderClr, int radius)
        {
            _bg = bg;
            _radius = radius;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            this.Resize += (s, e) =>
            {
                // 用圆角 Region 裁剪控件形状：圆角外的矩形区域彻底不可见，
                // 避免左上/左下角露出灰色矩形背景(透明背景在 WinForms 嵌套控件里不可靠)。
                var path = GetRoundRect(ClientRectangle, _radius);
                Region = new Region(path);
                path.Dispose();
                this.Invalidate();
            };
        }

        public void UpdateAppearance(Color bg, Color borderClr)
        {
            _bg = bg;
            Invalidate();
        }

        /// <summary>运行时更新圆角弧度：重新裁剪 Region 并重绘。</summary>
        public void UpdateRadius(int radius)
        {
            if (_radius == radius) return;
            _radius = radius;
            var path = GetRoundRect(ClientRectangle, _radius);
            var old = Region;
            Region = new Region(path);
            old?.Dispose();
            path.Dispose();
            Invalidate();
        }

        /// <summary>切换聚焦态，启动平滑过渡动画。</summary>
        public void SetFocusState(bool focused)
        {
            if (_focused == focused) return;
            _focused = focused;
            _focusSw = System.Diagnostics.Stopwatch.StartNew();
            var timer = new System.Windows.Forms.Timer { Interval = 16 };
            timer.Tick += (s, e) =>
            {
                var t = Math.Min(1.0, _focusSw.Elapsed.TotalMilliseconds / FocusDurationMs);
                // CubicEase EaseOut: 1 - (1-t)^3
                var eased = 1 - Math.Pow(1 - t, 3);
                _focusProgress = _focused ? eased : 1 - eased;
                Invalidate();
                if (t >= 1.0)
                {
                    _focusProgress = _focused ? 1 : 0;
                    timer.Stop();
                    timer.Dispose();
                }
            };
            timer.Start();
        }

        private static Color Lerp(Color a, Color b, double t)
            => Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            // 向内缩 0.5px 画边框：Pen 中心在路径线上，1px 宽的笔会有一半超出路径。
            // 若直接用 ClientRectangle，边框外侧 0.5px 会被 Region 裁掉，导致蓝色框线
            // 显示不全。改用向内缩的矩形，让边框完整落在 Region 内。
            var r = Rectangle.Inflate(this.ClientRectangle, -1, -1);
            using var path = GetRoundRect(r, _radius);

            var borderClr = Lerp(IdleBorder, FocusedBorder, _focusProgress);

            // 1) 投影/外发光：未聚焦时向下偏移的黑色淡阴影；聚焦时收紧到 0 偏移、染蓝、
            //    加深，形成环绕光晕。用多层渐变描边模拟发光的柔和扩散。
            var shadowAlpha = (int)(0x14 + (0x59 - 0x14) * _focusProgress); // 0x14=20 → 0x59=89
            var shadowColor = Lerp(Color.Black, FocusGlow, _focusProgress);
            var shadowOffset = (int)(2 * (1 - _focusProgress)); // 2 → 0
            using (var shadowBrush = new SolidBrush(Color.FromArgb(shadowAlpha, shadowColor.R, shadowColor.G, shadowColor.B)))
                e.Graphics.FillPath(shadowBrush, GetRoundRect(new Rectangle(r.X, r.Y + shadowOffset, r.Width, r.Height), _radius));

            // 聚焦时画多层向内扩散的蓝色描边模拟外发光光晕(画在边框内侧，避免超出控件
            // 边界被裁切；视觉上呈现为边缘的蓝色光晕渗透)。
            if (_focusProgress > 0.01)
            {
                int glowLayers = 3;
                for (int i = 1; i <= glowLayers; i++)
                {
                    int inset = i;
                    var glowRect = Rectangle.Inflate(r, -inset, -inset);
                    if (glowRect.Width > 0 && glowRect.Height > 0)
                    {
                        int layerAlpha = (int)(0x33 * _focusProgress / (i + 1));
                        using var glowPen = new Pen(Color.FromArgb(layerAlpha, FocusGlow), 1);
                        e.Graphics.DrawPath(glowPen, GetRoundRect(glowRect, Math.Max(2, _radius - inset)));
                    }
                }
            }

            // 2) 背景填充
            using (var bgBrush = new SolidBrush(_bg))
                e.Graphics.FillPath(bgBrush, path);

            // 3) 1px 边框
            using var pen = new Pen(borderClr, 1);
            e.Graphics.DrawPath(pen, path);
        }

        private static GraphicsPath GetRoundRect(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            // radius<=0 退化：直接画直角矩形，避免 AddArc 对 0 尺寸抛 ArgumentException。
            if (radius <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}

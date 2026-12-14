using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinAgent.ChatWpf.UI.SessionManager
{
    /// <summary>
    /// 会话管理窗图标（自绘时钟，与 ribbon「会话管理」按钮同形）。
    /// 不设 <see cref="Window.Icon"/> 的话，窗会沿用宿主进程图标——本窗住在 Excel 进程里，
    /// 于是标题栏与任务栏显示的正是 **Excel 的绿色图标**（用户反馈 2026-09-26："不要跟 Excel 的图标一样"）。
    /// 这里程序化生成 32×32 圆角白底 + 强调色时钟，避免依赖外部 .ico 资源。
    /// </summary>
    internal static class SessionManagerIcon
    {
        private static ImageSource _cached;

        public static ImageSource Create()
        {
            if (_cached != null) return _cached;

            var accent = new SolidColorBrush(Color.FromRgb(0x00, 0x71, 0xE3));
            accent.Freeze();
            var background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            background.Freeze();
            var pen = new Pen(accent, 2.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze();

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRoundedRectangle(background, null, new Rect(0, 0, 32, 32), 7, 7);
                dc.DrawEllipse(null, pen, new Point(16, 16), 10.5, 10.5);      // 表盘
                dc.DrawLine(pen, new Point(16, 10), new Point(16, 16));         // 指针（上）
                dc.DrawLine(pen, new Point(16, 16), new Point(21.3, 18.7));     // 指针（右下）
            }

            var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            _cached = rtb;
            return _cached;
        }
    }
}

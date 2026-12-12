using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 离屏像素取证的环境自检：RenderTargetBitmap 对纯红实心 Border 也应出非透明像素。
    /// 远程会话断开/锁屏等环境态下 WPF 软件栅格化整体返回空帧（全透明）——此时像素断言
    /// 无意义，调用方应 Assert.Ignore 而不是把环境问题记成产品缺陷。
    /// </summary>
    internal static class RenderProbe
    {
        private static bool? _works;

        public static bool RasterizerWorks
        {
            get
            {
                if (!_works.HasValue) _works = Probe();
                return _works.Value;
            }
        }

        private static bool Probe()
        {
            try
            {
                var probe = new Border { Width = 8, Height = 8, Background = Brushes.Red };
                probe.Measure(new Size(8, 8));
                probe.Arrange(new Rect(0, 0, 8, 8));
                var rtb = new RenderTargetBitmap(8, 8, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(probe);
                var px = new byte[8 * 8 * 4];
                rtb.CopyPixels(px, 8 * 4, 0);
                for (int i = 3; i < px.Length; i += 4)
                    if (px[i] != 0) return true;
                return false;
            }
            catch { return false; }
        }
    }
}

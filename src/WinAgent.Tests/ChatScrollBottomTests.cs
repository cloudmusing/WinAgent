using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using NUnit.Framework;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;

namespace WinAgent.Tests
{
    /// <summary>
    /// 「回到底部」浮钮（2026-11-09 用户裁定候选 A「单箭头」+ 发送后回底不显示按钮，
    /// 同日二次裁定 28→24 并下贴底距 8）：视觉口径 = 24px 圆钮、12 网格 Lucide
    /// chevron-down（墨迹 6×3、笔画 1.25、圆头圆角）、投影 blur 9 / depth 1 / op .14；
    /// 行为口径 = EnsureFollowTail 立即收起浮钮并重置贴底门控
    /// （发送路径在 MainWindow.StartTurn 首行调用）。headless 无 Loaded（ScrollChanged 不挂），
    /// 上滚门控/真实渲染由 tmp 驱动（真窗口 + PNG）取证，这里钉可确定的几何与收起契约。
    /// </summary>
    [TestFixture]
    public class ChatScrollBottomTests
    {
        private static List<MessageItem> Items(int count)
        {
            var list = new List<MessageItem>(count);
            for (int i = 0; i < count; i++)
                list.Add(new MessageItem
                {
                    Role = i % 2 == 0 ? MessageRole.User : MessageRole.Assistant,
                    RawMarkdown = $"消息 {i + 1}：回到底部浮钮测试正文，需要足够高度让消息区可滚动。"
                });
            return list;
        }

        private static ChatHostControl BuildHost(double w = 600, double h = 400)
        {
            var host = new ChatHostControl { Width = w, Height = h };
            var size = new Size(w, h);
            host.Measure(size);
            host.Arrange(new Rect(0, 0, w, h));
            host.UpdateLayout();
            return host;
        }

        private static void PumpDispatcher()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void ScrollBottomGlyph_IsApprovedSingleChevron()
        {
            var host = new ChatHostControl();
            var glyph = host.GuiTestScrollBottomGlyph;
            Assert.IsNotNull(glyph, "浮钮字形必须已创建");

            var geo = PathGeometry.CreateFromGeometry(glyph.Data);
            Assert.AreEqual(1, geo.Figures.Count, "候选 A = 单箭头（一个 figure）");
            int pts = 1;   // figure 起点
            foreach (var seg in geo.Figures[0].Segments)
            {
                var poly = seg as PolyLineSegment;
                if (poly != null) { pts += poly.Points.Count; continue; }
                Assert.IsInstanceOf<LineSegment>(seg, "chevron 只由直线构成");
                pts++;
            }
            Assert.AreEqual(3, pts, "三个点 = 单 chevron 两笔（旧双箭头会是五个点）");
            var ink = glyph.Data.Bounds;
            Assert.AreEqual(6.0, ink.Width, 0.001, "12 网格箭头宽 6");
            Assert.AreEqual(3.0, ink.Height, 0.001, "12 网格箭头高 3");
            Assert.AreEqual(0.0, ink.Left - 3.0, 0.001, "水平居中：左留白 3");
            Assert.AreEqual(0.0, ink.Top - 4.5, 0.001, "垂直居中：上留白 4.5");

            Assert.AreEqual(1.25, glyph.StrokeThickness, 0.001, "细线 1.25（旧 1.5 双箭头）");
            Assert.AreEqual(12.0, glyph.Width, 0.001);
            Assert.AreEqual(12.0, glyph.Height, 0.001);
            Assert.AreEqual(PenLineCap.Round, glyph.StrokeStartLineCap);
            Assert.AreEqual(PenLineCap.Round, glyph.StrokeEndLineCap);
            Assert.AreEqual(PenLineJoin.Round, glyph.StrokeLineJoin);

            var btn = host.GuiTestScrollBottomButton;
            Assert.AreEqual(24.0, btn.Width, 0.001, "钮径 24（同日二次裁定 28→24）");
            Assert.AreEqual(24.0, btn.Height, 0.001);
            Assert.AreEqual(new CornerRadius(12), btn.CornerRadius);
            Assert.AreEqual(8.0, btn.Margin.Bottom, 0.001, "下贴：底距 14→8");

            var shadow = btn.Effect as DropShadowEffect;
            Assert.IsNotNull(shadow, "浮钮投影必须在（浅底上分层）");
            Assert.AreEqual(9.0, shadow.BlurRadius, 0.001, "投影减重：blur 12→9");
            Assert.AreEqual(1.0, shadow.ShadowDepth, 0.001, "投影减重：depth 2→1");
            Assert.AreEqual(0.14, shadow.Opacity, 0.001, "投影减重：op .2→.14");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void EnsureFollowTail_ImmediatelyCollapsesButton()
        {
            var host = BuildHost();
            host.SetMessages(Items(6));
            host.UpdateLayout();

            var btn = host.GuiTestScrollBottomButton;
            btn.Visibility = Visibility.Visible;   // 模拟上滚离底后的浮钮态
            host.EnsureFollowTail();

            Assert.AreEqual(Visibility.Collapsed, btn.Visibility,
                "发送/回底信号必须立即收起浮钮（不能等下一次 ScrollChanged）");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void EnsureFollowTail_FromTop_QueuesTailScrollToEnd()
        {
            var host = BuildHost(480, 240);
            host.SetMessages(Items(24));
            host.UpdateLayout();
            PumpDispatcher();   // 冲掉 SetMessages 自己排的尾随滚动

            var viewer = host.GuiTestScrollViewer;
            Assert.IsNotNull(viewer, "headless 布局后应能找到内层 ScrollViewer");
            Assert.Greater(viewer.ScrollableHeight, 0, "夹具必须可滚，否则本用例是空断言");

            viewer.ScrollToTop();
            viewer.UpdateLayout();
            Assert.AreEqual(0.0, viewer.VerticalOffset, 0.001, "起点在顶部");

            host.EnsureFollowTail();
            PumpDispatcher();

            Assert.That(viewer.VerticalOffset, Is.EqualTo(viewer.ScrollableHeight).Within(1.0),
                "EnsureFollowTail 排的尾随滚动应在派发器空闲后落到最底");
        }
    }
}

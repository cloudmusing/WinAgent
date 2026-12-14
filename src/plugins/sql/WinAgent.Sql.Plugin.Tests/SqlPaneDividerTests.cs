using System.Linq;
using NUnit.Framework;
using SW = System.Windows;
using SWM = System.Windows.Media;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 分隔发丝线回归（2026-11-08 用户裁定「为什么程序的有框线没有显示？…我是要恢复两处轻量
    /// 框线」）：2026-10-29 用户一句"框线不要"把左右/上下区域线全撤了，拖动条退化成透明
    /// 3/5px 热区——看不见、抓不住。本组锁恢复口径：竖/横分隔线各 1px 发丝线（竖=贴右缘的
    /// InputBorderStrong、横=居中的 Divider），命中带 3/5→6px，线随所在分隔条显隐（左栏折叠/
    /// 结果区隐藏或最大化时不留孤线），主题切换两线重涂。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPaneDividerTests
    {
        private SqlPaneSettings _origSettings;

        [SetUp]
        public void DeterministicSettings()
        {
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings
            {
                AiSuggestions = false,
                CompletionEnabled = false,
                TreeCollapsed = false,
                TreeWidth = 230,
            });
        }

        [TearDown]
        public void RestoreSettings()
        {
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlTheme.Apply(false, null, null, null);
        }

        private static SqlPane NewPane()
        {
            SqlTheme.Apply(false, null, null, null);
            return new SqlPane();
        }

        private static void Layout(SqlPane pane, double w, double h)
        {
            pane.Measure(new SW.Size(w, h));
            pane.Arrange(new SW.Rect(0, 0, w, h));
            pane.UpdateLayout();
        }

        private static SWM.Color ColorOf(SW.Media.Brush brush)
        {
            var scb = brush as SWM.SolidColorBrush;
            Assert.IsNotNull(scb, "画刷是实色");
            return scb.Color;
        }

        [Test]
        public void VerticalSplitter_BandIs6_AndLineIs1pxAtRightEdge()
        {
            var pane = NewPane();
            pane.GuiTestShowTree();
            Layout(pane, 1000, 700);

            Assert.AreEqual(6, pane.GuiTestTreeSplitterWidth, 0.01, "命中带常量=6px（2026-11-08 3→6）");
            Assert.AreEqual(6, pane.GuiTestVSplit.Width, 0.01, "竖拖条控件宽=6");
            Assert.AreEqual(6, pane.ColumnDefinitions[1].Width.Value, 0.01, "拖动条列宽=6");

            var line = pane.GuiTestVSplitLine;
            Assert.IsNotNull(line, "竖分隔线存在");
            Assert.AreSame(pane, line.Parent, "竖分隔线回到视觉树（2026-10-29 撤线后第一次恢复）");
            Assert.AreEqual(1, line.Width, 0.01, "发丝线宽=1px");
            Assert.AreEqual(SW.HorizontalAlignment.Right, line.HorizontalAlignment, "线贴拖动带右缘（紧邻右侧白卡）");
            Assert.AreEqual(false, line.IsHitTestVisible, "线不抢命中");
            Assert.AreEqual(ColorOf(SqlTheme.InputBorderStrong), ColorOf(line.Background),
                "竖线=InputBorderStrong（比 Divider 深一档，用户当年裁定「不够明显」）");

            double x = line.TranslatePoint(new SW.Point(0, 0), pane).X;
            Assert.AreEqual(235, x, 0.6, "线占 235..236：右缘骑面板分界（树230+带宽6），紧邻右侧白卡");
            Assert.AreEqual(1, line.ActualWidth, 0.01, "布局实宽=1");
            Assert.AreEqual(700, line.ActualHeight, 0.6, "线通高");
        }

        [Test]
        public void VerticalLine_FollowsTreeCollapseExpand()
        {
            var pane = NewPane();
            Layout(pane, 1000, 700);
            pane.GuiTestShowTree();
            Assert.AreEqual(SW.Visibility.Visible, pane.GuiTestVSplitLine.Visibility, "展开态竖线可见");

            pane.GuiTestHideTree();
            Assert.AreEqual(SW.Visibility.Collapsed, pane.GuiTestVSplitLine.Visibility, "左栏折叠=竖线同收（不留孤线）");
            Assert.AreEqual(0, pane.ColumnDefinitions[1].Width.Value, 0.01, "拖动条列归 0");
            Assert.AreEqual(0, pane.GuiTestVSplitLine.ActualWidth, 0.01, "布局后线宽 0");

            pane.GuiTestShowTree();
            Assert.AreEqual(SW.Visibility.Visible, pane.GuiTestVSplitLine.Visibility, "展开=竖线回来");
            Assert.AreEqual(6, pane.ColumnDefinitions[1].Width.Value, 0.01);
        }

        [Test]
        public void HorizontalSplitter_BandIs6_AndLineIsCentered1px()
        {
            var pane = NewPane();
            if (!pane.GuiTestResultVisible) pane.GuiTestToggleResult();
            Layout(pane, 1000, 700);

            Assert.AreEqual(6, pane.GuiTestHSplit.Height, 0.01, "横命中带=6px（2026-11-08 5→6）");
            var line = pane.GuiTestHSplitLine;
            Assert.IsNotNull(line, "横分隔线存在");
            Assert.AreSame(pane.GuiTestRightGrid, line.Parent, "横线挂在右列网格（行 3）");
            Assert.AreEqual(3, SW.Controls.Grid.GetRow(line), "横线行号=分隔行 3");
            Assert.AreEqual(1, line.Height, 0.01, "发丝线高=1px");
            Assert.AreEqual(SW.VerticalAlignment.Center, line.VerticalAlignment, "线居中骑在 6px 拖动带里");
            Assert.AreEqual(false, line.IsHitTestVisible, "线不抢命中");
            Assert.AreEqual(ColorOf(SqlTheme.Divider), ColorOf(line.Background), "横线=Divider 常规发丝色");

            var right = pane.GuiTestRightGrid;
            double bandTop = pane.GuiTestHSplit.TranslatePoint(new SW.Point(0, 0), right).Y;
            double lineTop = line.TranslatePoint(new SW.Point(0, 0), right).Y;
            Assert.AreEqual(2.5, lineTop - bandTop, 0.51, "线顶=带顶+2.5（1px 线居中于 6px 带）");
            Assert.AreEqual(right.ActualWidth, line.ActualWidth, 0.6, "横线横贯右列内容宽");
        }

        [Test]
        public void HorizontalLine_FollowsResultAreaShowHideMaximize()
        {
            var pane = NewPane();
            if (pane.GuiTestResultVisible) pane.GuiTestToggleResult();
            Layout(pane, 1000, 700);
            Assert.AreEqual(SW.Visibility.Collapsed, pane.GuiTestHSplitLine.Visibility,
                "结果区隐藏=横线同收（不留孤线）");

            pane.GuiTestToggleResult();
            Layout(pane, 1000, 700);
            Assert.AreEqual(SW.Visibility.Visible, pane.GuiTestHSplitLine.Visibility, "显示结果区=横线可见");
            Assert.AreEqual(1, pane.GuiTestHSplitLine.ActualHeight, 0.01, "布局实高=1");

            pane.GuiTestToggleResultMax();
            Layout(pane, 1000, 700);
            Assert.AreEqual(SW.Visibility.Collapsed, pane.GuiTestHSplitLine.Visibility,
                "结果区最大化=编辑器行收起，横线与拖动带一起隐藏");

            pane.GuiTestToggleResultMax();
            Layout(pane, 1000, 700);
            Assert.AreEqual(SW.Visibility.Visible, pane.GuiTestHSplitLine.Visibility, "还原=横线回来");
        }

        [Test]
        public void Lines_RetintWithTheme()
        {
            var pane = NewPane();
            Layout(pane, 1000, 700);
            var lightV = ColorOf(pane.GuiTestVSplitLine.Background);
            var lightH = ColorOf(pane.GuiTestHSplitLine.Background);

            SqlTheme.Apply(true, "#3584E4", "#262626", "#E8E8EC");
            pane.ApplyTheme(true);
            var darkV = ColorOf(pane.GuiTestVSplitLine.Background);
            var darkH = ColorOf(pane.GuiTestHSplitLine.Background);
            Assert.AreEqual(ColorOf(SqlTheme.InputBorderStrong), darkV, "暗色竖线=暗色 InputBorderStrong");
            Assert.AreEqual(ColorOf(SqlTheme.Divider), darkH, "暗色横线=暗色 Divider");
            Assert.AreNotEqual(lightV, darkV, "主题切换竖线换色（非残留亮色画刷）");
            Assert.AreNotEqual(lightH, darkH, "主题切换横线换色");
        }

        [Test]
        public void Lines_RenderVisiblePixels()
        {
            // 像素取证：线在布局结果里确实画出来（不是 0 宽/被裁掉）。环境栅格化失效时跳过。
            if (!RenderProbe.RasterizerWorks) Assert.Ignore("WPF 栅格化在本会话不可用（环境问题，非产品缺陷）");
            var pane = NewPane();
            if (!pane.GuiTestResultVisible) pane.GuiTestToggleResult();
            Layout(pane, 1000, 700);

            var rtb = new SWM.Imaging.RenderTargetBitmap(1000, 700, 96, 96, SWM.PixelFormats.Pbgra32);
            rtb.Render(pane);
            var px = new byte[1000 * 700 * 4];
            rtb.CopyPixels(px, 1000 * 4, 0);
            System.Func<int, int, SWM.Color> at = (x, y) =>
            {
                int i = (y * 1000 + x) * 4;
                return SWM.Color.FromArgb(px[i + 3], px[i + 2], px[i + 1], px[i]);
            };

            // 竖线：右缘 x=235（线占 235..236），带内 x=232 是透明底
            var linePx = at(235, 350);
            var bandPx = at(232, 350);
            Assert.Greater(System.Math.Abs(linePx.R - bandPx.R) + System.Math.Abs(linePx.G - bandPx.G)
                + System.Math.Abs(linePx.B - bandPx.B), 6,
                "竖线像素与拖动带底色有可见差（线真的画出来）");

            // 横线：行 3 内 y=带顶+2.5
            var right = pane.GuiTestRightGrid;
            double lineTop = pane.GuiTestHSplitLine.TranslatePoint(new SW.Point(0, 0), pane).Y;
            int yLine = (int)System.Math.Floor(lineTop + 0.5);
            var hPx = at(500, yLine);
            var abovePx = at(500, yLine - 2);
            Assert.Greater(System.Math.Abs(hPx.R - abovePx.R) + System.Math.Abs(hPx.G - abovePx.G)
                + System.Math.Abs(hPx.B - abovePx.B), 6,
                "横线像素与拖动带底色有可见差（线真的画出来）");
        }
    }
}

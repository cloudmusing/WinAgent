using System;
using NUnit.Framework;
using SW = System.Windows;
using SWC = System.Windows.Controls;
using SWI = System.Windows.Input;
using SWM = System.Windows.Media;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 工具条带 + 左栏显隐回归（2026-10-28 条带；2026-11-05 用户裁定「取消自动隐藏」）：
    /// ①页签/执行图标所在长条（工具行）底色须比编辑器区深一档（TabStripBg），激活页签头
    /// 与编辑器同浅（CardBg）——条带里一格亮卡片连进编辑器的层级读法；
    /// ②左栏：头行隐藏钮=树列与 6px 拖动条列一起收 0 宽（不再有 4px 悬停条/驻留展开/
    /// 自动收起/滑出动画；隐藏时编辑器贴面板左缘，不留拖动条死宽）；
    /// 恢复入口=编辑器页签条左端「显示左栏」钮——行号槽正上方、第一个页签头左侧，
    /// 仅隐藏时可见；显隐/宽落盘 settings.json。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]   // 直建 SqlPane（构造要求 STA）
    public class SqlPaneBandTreeTests
    {
        [SetUp]
        public void NormalizeSettings()
        {
            // 补全总闸走真实落盘 settings.json（SqlPane 构造读它）——先备份再归一，防跨测试污染
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { AiSuggestions = false, CompletionEnabled = true });
        }

        [TearDown]
        public void RestoreSettings()
        {
            // 显隐/折叠都是 static（app 会话内口径）——收尾回展开，防污染别的夹具。
            // 先复位再还原备份：复位路径会落盘（2026-11-03 左栏态持久化），后写备份才不被盖
            var p = new SqlPane();
            if (p.TreeCollapsed) p.ExpandTree();
            p.Shutdown();
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlTheme.Apply(false, null, null, null);
        }

        private SqlPaneSettings _origSettings;

        private static SqlPane NewPane()
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            if (pane.TreeCollapsed) pane.ExpandTree();   // 上测残留的隐藏态不带到本测
            pane.Measure(new SW.Size(1000, 700));
            pane.Arrange(new SW.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            return pane;
        }

        private static void Click(SW.FrameworkElement el)
        {
            el.RaiseEvent(new SWI.MouseButtonEventArgs(SWI.Mouse.PrimaryDevice, Environment.TickCount, SWI.MouseButton.Left)
                { RoutedEvent = SW.UIElement.MouseLeftButtonUpEvent });
        }

        private static double X(SW.FrameworkElement el, double offset, SW.FrameworkElement relativeTo)
        {
            return el.TranslatePoint(new SW.Point(offset, 0), relativeTo).X;
        }

        private static double Y(SW.FrameworkElement el, double offset, SW.FrameworkElement relativeTo)
        {
            return el.TranslatePoint(new SW.Point(0, offset), relativeTo).Y;
        }

        private static int Lum(SWM.Brush b)
        {
            var c = ((SWM.SolidColorBrush)b).Color;
            return (int)(0.299 * c.R + 0.587 * c.G + 0.114 * c.B);
        }

        // ── ① 工具条带与激活页签头 ──

        [Test]
        public void ToolStrip_DarkerThanEditor_ActiveTabHeaderMatchesEditor()
        {
            var pane = NewPane();
            var strip = pane.GuiTestToolStrip as SWC.Border;
            Assert.IsNotNull(strip, "工具行应有条带底 Border");
            Assert.AreSame(SqlTheme.TabStripBg, strip.Background, "条带底=TabStripBg（构建时烙）");
            var head = pane.GuiTestActiveTabHeader;
            Assert.IsNotNull(head, "应有活动页签头");
            Assert.AreSame(SqlTheme.CardBg, head.Background, "激活页签头=编辑器同浅色 CardBg（2026-10-28 用户裁定）");
            int stripLum = Lum(strip.Background);
            int editorLum = Lum(SqlTheme.CardBg);
            // 2026-10-29 新配色：条带=灰壳 #F8F8F8 对白卡，差 7 级即一层（弱分层是 VS Code
            // 侧栏/编辑器的设计读法）；旧断言 ≥10 会否掉这套色板
            Assert.Less(stripLum, editorLum - 4, "亮主题条带深于编辑器（一层灰壳）|strip=" + stripLum + " editor=" + editorLum);
        }

        [Test]
        public void ToolStrip_Retheme_RerefreshesStripAndTabHeader()
        {
            var pane = NewPane();
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            pane.ApplyTheme(true);
            var strip = pane.GuiTestToolStrip as SWC.Border;
            Assert.AreSame(SqlTheme.TabStripBg, strip.Background, "条带底须随主题重刷（旧 bug 停在亮预设）");
            Assert.Less(Lum(strip.Background), Lum(SqlTheme.CardBg) - 3, "暗主题条带仍深于编辑器卡片");
            Assert.AreSame(SqlTheme.CardBg, pane.GuiTestActiveTabHeader.Background, "激活页签头随主题仍是编辑器同色");
        }

        // ── ② 左栏：隐藏钮 / 显示钮 / 无自动隐藏 ──

        [Test]
        public void TreeHideButton_CollapsesToZero_ShowButtonRestores()
        {
            var pane = NewPane();
            try
            {
                Assert.IsFalse(pane.TreeCollapsed, "默认展开");
                Assert.AreEqual(230, pane.TreeColumnWidth, 0.1, "展开=常驻 230px");
                Assert.IsFalse(pane.GuiTestTreeShowButtonVisible, "展开态不显示「显示左栏」钮");

                Click(pane.GuiTestTree.HideButton);   // 头行隐藏钮（真实点击路径）
                pane.UpdateLayout();
                Assert.IsTrue(pane.TreeCollapsed, "隐藏钮点击=收起左栏");
                Assert.AreEqual(0, pane.TreeColumnWidth, 0.001, "2026-11-05 取消自动隐藏：收起=0 宽（无 4px 悬停条）");
                Assert.AreEqual(0, pane.TreeSplitterColumnWidth, 0.001, "收起时拖动条列一并归 0（不留死宽）");
                Assert.IsTrue(pane.GuiTestTreeShowButtonVisible, "隐藏后编辑器页签条左端出「显示左栏」钮");

                Click(pane.GuiTestTreeShowButton);   // 页签条左端显示钮（真实点击路径）
                pane.UpdateLayout();
                Assert.IsFalse(pane.TreeCollapsed, "显示钮点击=恢复左栏");
                Assert.GreaterOrEqual(pane.TreeColumnWidth, 160, "恢复记忆宽（≥160）");
                Assert.AreEqual(6, pane.TreeSplitterColumnWidth, 0.001, "展开恢复 6px 拖动条列（2026-11-08 发丝线恢复 3→6）");
                Assert.IsFalse(pane.GuiTestTreeShowButtonVisible, "恢复后显示钮隐藏");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ShowButton_SitsAboveGutter_LeftOfFirstTab()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestHideTree();
                pane.UpdateLayout();

                var show = pane.GuiTestTreeShowButton;
                var head = (SW.FrameworkElement)pane.GuiTestTabHeaderAt(0);
                var host = pane.GuiTestEditorHost;
                var gutter = pane.GuiTestGutter;
                Assert.IsTrue(pane.GuiTestTreeShowButtonVisible, "隐藏态显示钮可见");
                Assert.IsNotNull(gutter, "活动页签应有行号槽");

                double showLeft = X(show, 0, pane);
                double showRight = X(show, show.ActualWidth, pane);
                double headLeft = X(head, 0, pane);
                double hostLeft = X(host, 0, pane);
                double gutterRight = X(gutter, gutter.ActualWidth, pane);
                double showBottom = Y(show, show.ActualHeight, pane);
                double hostTop = Y(host, 0, pane);

                Assert.GreaterOrEqual(showLeft, hostLeft - 0.5, "钮须在编辑器区左缘内（不压左栏/分隔槽）");
                Assert.AreEqual(0, hostLeft, 0.5, "隐藏态编辑器贴面板左缘（拖动条列归 0）");
                Assert.LessOrEqual(showRight, headLeft + 0.5, "钮在第一个页签头左侧，互不重叠");
                Assert.LessOrEqual(showRight, gutterRight + 0.5, "钮落在行号槽宽度内（行号正上方）");
                Assert.LessOrEqual(showBottom, hostTop + 0.5, "钮在编辑器行号槽上方（页签条行内）");
                Assert.Greater(show.ActualWidth, 16, "钮命中区含内边距（16px 图标 + 4/3）");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TreeState_PersistedToggle_WrittenToSettings()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestHideTree();
                var hidden = SqlPaneSettingsStore.Default.Load();
                Assert.IsTrue(hidden.TreeCollapsed, "隐藏即落盘：treeCollapsed=true");

                pane.GuiTestShowTree();
                var shown = SqlPaneSettingsStore.Default.Load();
                Assert.IsFalse(shown.TreeCollapsed, "展开即落盘：treeCollapsed=false");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TreeState_RestoredFromDisk_OnPaneConstruction()
        {
            // 直接改盘（模拟上次会话的两种终态）→ 新面板构造即恢复
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { TreeCollapsed = false, TreeWidth = 300 });
            var expanded = new SqlPane();
            Assert.IsFalse(expanded.TreeCollapsed, "上次展开→展开");
            Assert.AreEqual(300.0, expanded.TreeColumnWidth, 0.001, "上次宽 300 恢复");
            Assert.IsFalse(expanded.GuiTestTreeShowButtonVisible, "展开态无显示钮");
            expanded.Shutdown();

            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { TreeCollapsed = true, TreeWidth = 320 });
            var hidden = new SqlPane();
            Assert.IsTrue(hidden.TreeCollapsed, "上次隐藏→隐藏");
            Assert.AreEqual(0.0, hidden.TreeColumnWidth, 0.001, "隐藏=0 宽（不再收 4px 悬停条）");
            Assert.IsTrue(hidden.GuiTestTreeShowButtonVisible, "隐藏态构造即有「显示左栏」钮");
            hidden.ExpandTree();
            Assert.AreEqual(320.0, hidden.TreeColumnWidth, 0.001, "记忆宽 320 随展开恢复");
            hidden.Shutdown();
        }

        [Test]
        public void TreeHideButton_AfterTreeRebuild_StillCollapsesAndRestores()
        {
            // 连接/切会话会走 RebuildTree（旧实例移除、事件重接）——隐藏/显示入口不得失效
            var pane = NewPane();
            try
            {
                pane.GuiTestRebuildTree();
                pane.UpdateLayout();
                Click(pane.GuiTestTree.HideButton);
                pane.UpdateLayout();
                Assert.IsTrue(pane.TreeCollapsed, "重建后隐藏钮仍生效");
                Assert.AreEqual(0, pane.TreeColumnWidth, 0.001, "仍收 0 宽");
                Click(pane.GuiTestTreeShowButton);
                pane.UpdateLayout();
                Assert.IsFalse(pane.TreeCollapsed, "重建后显示钮仍生效");
            }
            finally { pane.Shutdown(); }
        }
    }
}

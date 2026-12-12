using NUnit.Framework;
using SW = System.Windows;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 结果区显示逻辑各页签间独立（2026-11-05 用户裁定）：显隐/行高占比/最大化/结果区内部
    /// 激活页签四项全按编辑器页签各自记忆——切走写回、切回全量恢复；新页签默认隐藏（执行
    /// 出结果自动重开只影响本页签）；页签全关空态结果区收起。旧实现是 static/实例全局一份
    ///（_lastResultVisible/_lastResultShare static 跨页签保留，最大化/激活页签共用），本组
    /// 测试锁独立行为不回退。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]   // 直建 SqlPane（构造要求 STA）
    public class SqlPaneResultIndependenceTests
    {
        [TearDown]
        public void ResetLightTheme()
        {
            SqlTheme.Apply(false, null, null, null);
        }

        private static SqlPane NewPane()
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            Layout(pane, 1000, 600);
            return pane;
        }

        private static void Layout(SqlPane pane, double w, double h)
        {
            pane.Measure(new SW.Size(w, h));
            pane.Arrange(new SW.Rect(0, 0, w, h));
            pane.UpdateLayout();
        }

        [Test]
        public void Visibility_IsPerTab_NewTabHides_SwitchBackRestores()
        {
            var pane = NewPane();
            Assert.IsFalse(pane.GuiTestResultVisible, "新页签默认隐藏（未定=null 视 false）");
            // A（页签0）执行出结果 → 自动重开（只影响本页签）
            pane.GuiTestShowSampleResult();
            Assert.IsTrue(pane.GuiTestResultVisible, "执行出结果自动重开");
            // 新建 B：默认隐藏，不继承 A 的显示
            pane.GuiTestAddTab();
            Assert.AreEqual(2, pane.GuiTestTabCount);
            Assert.IsFalse(pane.GuiTestResultVisible, "新页签不继承旧页签的显示态");
            // 切回 A：恢复 A 自己的显示
            pane.GuiTestSwitchTab(0);
            Assert.IsTrue(pane.GuiTestResultVisible, "切回 A 恢复显示");
            // A 手动隐藏 → B 出结果显示 → 互不传染
            pane.GuiTestToggleResult();
            Assert.IsFalse(pane.GuiTestResultVisible, "A 手动隐藏");
            pane.GuiTestSwitchTab(1);
            pane.GuiTestShowSampleResult();
            Assert.IsTrue(pane.GuiTestResultVisible, "B 出结果自动重开");
            pane.GuiTestSwitchTab(0);
            Assert.IsFalse(pane.GuiTestResultVisible, "A 保持自己的隐藏");
            pane.GuiTestSwitchTab(1);
            Assert.IsTrue(pane.GuiTestResultVisible, "B 保持自己的显示");
        }

        [Test]
        public void Share_IsPerTab_EachTabRestoresItsOwnRatio()
        {
            var pane = NewPane();
            pane.GuiTestShowSampleResult();   // A 开（默认对半）
            // 模拟用户拖横分隔条：编辑器 700 / 结果区 300（固化像素）——占比 0.3
            var rows = pane.GuiTestRightGrid.RowDefinitions;
            rows[2].Height = new SW.GridLength(700, SW.GridUnitType.Pixel);
            rows[4].Height = new SW.GridLength(300, SW.GridUnitType.Pixel);
            Layout(pane, 1000, 600);   // 实高生效（切走时按 ActualHeight 抓占比，比例不受总高缩放影响）
            pane.GuiTestAddTab();      // 切到 B（A 的 0.3 此刻写回）
            pane.GuiTestShowSampleResult();   // B 自动重开——B 是自己的默认 0.6（2026-11-05 裁定 2:3）
            Layout(pane, 1000, 600);
            Assert.AreEqual(SW.GridUnitType.Star, rows[4].Height.GridUnitType, "B 重开行回 Star");
            Assert.AreEqual(0.6, rows[4].Height.Value, 0.02, "B 用自己的默认占比 0.6（不带走 A 的 0.3）");
            // 切回 A：恢复 0.3
            pane.GuiTestSwitchTab(0);
            Assert.AreEqual(SW.GridUnitType.Star, rows[4].Height.GridUnitType, "A 恢复为 Star 占比行");
            Assert.AreEqual(0.3, rows[4].Height.Value, 0.02, "A 恢复自己的 0.3");
        }

        [Test]
        public void Maximized_IsPerTab_SwitchBackStillMaximized()
        {
            var pane = NewPane();
            pane.GuiTestShowSampleResult();   // A 开
            pane.GuiTestToggleResultMax();    // A ⛶ 最大化
            Layout(pane, 1000, 600);
            Assert.LessOrEqual(pane.GuiTestEditorRowHeight, 1, "前置：A 最大化=编辑器行 0");
            pane.GuiTestAddTab();             // B（默认非最大化）
            pane.GuiTestShowSampleResult();   // B 开
            Layout(pane, 1000, 600);
            Assert.Greater(pane.GuiTestEditorRowHeight, 50, "B 不继承 A 的最大化");
            pane.GuiTestSwitchTab(0);         // 回 A
            Layout(pane, 1000, 600);
            Assert.LessOrEqual(pane.GuiTestEditorRowHeight, 1, "切回 A 仍最大化");
            pane.GuiTestSwitchTab(1);         // 回 B
            Layout(pane, 1000, 600);
            Assert.Greater(pane.GuiTestEditorRowHeight, 50, "切回 B 仍非最大化");
        }

        [Test]
        public void ResultViewActiveTab_IsRemembered_PerEditorTab()
        {
            var pane = NewPane();
            pane.GuiTestShowSampleResult();   // A：结果1 + 消息 两页
            Assert.AreEqual(0, pane.GuiTestResultActiveTab, "默认激活首个结果页");
            pane.GuiTestActivateResultTab(1); // 看消息页
            Assert.AreEqual(1, pane.GuiTestResultActiveTab);
            pane.GuiTestAddTab();             // B：无结果 → 无页签
            Assert.AreEqual(-1, pane.GuiTestResultActiveTab, "B 无结果无激活页");
            pane.GuiTestShowSampleResult();   // B 出结果（默认激活——不带 A 的记忆）
            Assert.AreEqual(0, pane.GuiTestResultActiveTab, "B 默认激活自己的首个结果页");
            pane.GuiTestSwitchTab(0);         // 回 A
            Assert.AreEqual(1, pane.GuiTestResultActiveTab, "A 恢复到离开时看着的消息页");
        }

        [Test]
        public void EmptyState_AfterClosingAllTabs_HidesResultArea()
        {
            var pane = NewPane();
            pane.GuiTestShowSampleResult();   // 开
            Assert.IsTrue(pane.GuiTestResultVisible);
            pane.GuiTestAddTab();             // 两张都关掉
            pane.GuiTestCloseTab(1);
            pane.GuiTestCloseTab(0);
            Assert.AreEqual(0, pane.GuiTestTabCount, "全部关闭=空编辑器态");
            Assert.IsFalse(pane.GuiTestResultVisible, "空态结果区收起");
            // 关闭的是非活动页签不打扰活动页签：A 开、B 隐藏，关 B（非活动）→ A 状态不变
            pane.GuiTestAddTab();             // 页签0=A 激活
            pane.GuiTestShowSampleResult();   // A 开
            pane.GuiTestAddTab();             // B 激活（A 记开）→ B 默认隐藏
            pane.GuiTestSwitchTab(0);         // 回 A（B 记隐藏）
            pane.GuiTestCloseTab(1);          // 关非活动 B
            Assert.IsTrue(pane.GuiTestResultVisible, "关非活动页签不打扰活动页签显示态");
            Layout(pane, 1000, 600);
            Assert.Greater(pane.GuiTestResultRowHeight, 50, "活动页签结果区仍展开");
        }

        [Test]
        public void ClosingActiveTab_DoesNotLeakStateIntoNeighbor()
        {
            // A 隐藏、B 显示；关 B（活动）→ 激活邻位 A：A 仍是隐藏（不被 B 的显示态污染）
            var pane = NewPane();
            pane.GuiTestAddTab();             // B（页签1）激活，默认隐藏
            pane.GuiTestShowSampleResult();   // B 开
            Assert.IsTrue(pane.GuiTestResultVisible);
            pane.GuiTestSwitchTab(0);         // 回 A（隐藏）
            Assert.IsFalse(pane.GuiTestResultVisible);
            pane.GuiTestSwitchTab(1);         // 回 B 开着
            pane.GuiTestCloseTab(1);          // 关活动页签 B → 邻位 A 接替激活
            Assert.AreEqual(1, pane.GuiTestTabCount);
            Assert.IsFalse(pane.GuiTestResultVisible, "接替的 A 保持自己的隐藏（旧实现 static 全局一份会显示）");
        }

        // ── 常驻状态条（2026-11-05 用户裁定「每个页签都有状态栏，一直在显示」）──
        // 旧实现状态条长在结果区内部第三行：结果区隐藏（新页签默认/用户收起）整个消失，
        // 执行状态退回命令栏右端换位显示；新实现提为右列固定行 5——显隐/最大化均常驻，
        // 执行状态按页签记忆（切走再切回恢复各自的），命令栏退路退役。

        [Test]
        public void StatusBar_AlwaysVisible_RegardlessOfResultAreaState()
        {
            var pane = NewPane();
            Layout(pane, 1000, 600);
            Assert.AreEqual(5, pane.GuiTestStatusBarRowInPane, "状态条提为右列第 5 行（结果区之下常驻）");
            Assert.IsFalse(pane.GuiTestResultVisible, "前置：新页签结果区默认隐藏");
            Assert.IsTrue(pane.GuiTestStatusBarVisible, "结果区隐藏状态条仍常驻（旧实现随结果区消失）");
            pane.GuiTestToggleResult();       // 开
            Layout(pane, 1000, 600);
            Assert.IsTrue(pane.GuiTestStatusBarVisible, "显示态常驻");
            pane.GuiTestToggleResultMax();    // 最大化
            Layout(pane, 1000, 600);
            Assert.IsTrue(pane.GuiTestStatusBarVisible, "最大化态常驻（吃满余高的结果区不吞掉状态条行）");
            pane.GuiTestToggleResultMax();    // 还原
            pane.GuiTestToggleResult();       // 隐藏
            Layout(pane, 1000, 600);
            Assert.IsTrue(pane.GuiTestStatusBarVisible, "隐藏后仍常驻");
        }

        [Test]
        public void ExecStatus_PerTab_RememberedOnStatusBar()
        {
            var pane = NewPane();
            pane.GuiTestShowExecStatus("完成 3ms");
            Assert.AreEqual("完成 3ms", pane.GuiTestStatusBarText, "执行状态落常驻条");
            pane.GuiTestAddTab();             // B（A 记状态）
            Assert.AreEqual("", pane.GuiTestStatusBarText, "新页签自己的状态=空");
            pane.GuiTestSwitchTab(0);         // 回 A
            Assert.AreEqual("完成 3ms", pane.GuiTestStatusBarText, "A 的执行状态恢复");
            // A 出结果（自动重开）更新状态 → 切 B（隐藏）→ 状态条仍可见、文本为 B 的
            pane.GuiTestShowSampleResult();
            pane.GuiTestShowExecStatus("完成 42ms");
            Assert.IsTrue(pane.GuiTestResultVisible, "前置：A 结果区开");
            pane.GuiTestSwitchTab(1);
            Assert.IsFalse(pane.GuiTestResultVisible, "前置：B 隐藏");
            Assert.IsTrue(pane.GuiTestStatusBarVisible, "B 隐藏态状态条仍可见（旧实现整个消失退命令栏）");
            Assert.AreEqual("", pane.GuiTestStatusBarText, "B 的状态=空");
            pane.GuiTestSwitchTab(0);
            Assert.AreEqual("完成 42ms", pane.GuiTestStatusBarText, "A 恢复最新状态");
        }

        [Test]
        public void EmptyState_StatusBarStaysVisible_TextCleared()
        {
            var pane = NewPane();
            pane.GuiTestShowExecStatus("失败");
            pane.GuiTestAddTab();
            pane.GuiTestCloseTab(1);
            pane.GuiTestCloseTab(0);
            Assert.AreEqual(0, pane.GuiTestTabCount, "全部关闭=空编辑器态");
            Assert.IsTrue(pane.GuiTestStatusBarVisible, "空态状态条仍常驻");
            Assert.AreEqual("", pane.GuiTestStatusBarText, "空态无页签=状态文本清空");
        }
    }
}

using System.Linq;
using NUnit.Framework;
using SW = System.Windows;
using SWC = System.Windows.Controls;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 面板布局弹性回归（2026-10-25 用户实录：仅右栏下 SQL 页签右侧露 ~356px 卡片底色条，
    /// 亮宿主=#F8F9FA 白条）：WPF GridSplitter 拖动会把相邻 Star 列固化成像素宽——固化后
    /// 面板变宽（如切仅右栏右栏铺满全窗）固化列不再扩展，右侧空出底色带。竖拖条固化右列
    /// （编辑器/结果区）、横拖条固化两条 5* 行。修法=拖完善后 RestoreElasticAfterSplitDrag：
    /// 右列/结果区行回 Star 吃剩余空间，用户拖定的树宽/编辑器高保持像素（宿主侧分隔条同款
    /// 修法）。无窗口 Measure/Arrange 直证三列/四行实宽铺满。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]   // 直建 WPF 控件（SqlPane 构造要求 STA）
    public class SqlPaneLayoutTests
    {
        [TearDown]
        public void ResetLightTheme()
        {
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

        [Test]
        public void Initial_RightColumnIsStar_AndColumnsFillPane()
        {
            var pane = NewPane();
            Layout(pane, 1000, 700);
            Assert.AreEqual(SW.GridUnitType.Star, pane.ColumnDefinitions[2].Width.GridUnitType,
                "初始右列（编辑器/结果区）须为弹性 Star");
            double sum = pane.ColumnDefinitions.Sum(c => c.ActualWidth);
            Assert.LessOrEqual(System.Math.Abs(sum - 1000), 1.5,
                "三列实宽和应铺满面板（右侧不得露卡片底色带）");
        }

        [Test]
        public void FrozenRightColumn_LeavesGap_WhenPaneWidens()
        {
            // 阴性对照：模拟旧缺陷前置（窄面板时拖竖分隔条 → GridSplitter 固化右列像素），
            // 面板变宽后固化列不扩展——本测试锁"缺陷态确实露带"，证明检测口径有效。
            var pane = NewPane();
            Layout(pane, 700, 600);
            pane.ColumnDefinitions[2].Width = new SW.GridLength(pane.ColumnDefinitions[2].ActualWidth, SW.GridUnitType.Pixel);
            Layout(pane, 1200, 600);
            double sum = pane.ColumnDefinitions.Sum(c => c.ActualWidth);
            Assert.Less(sum, 1190, "固化列不扩展：三列和 < 面板宽（右侧露底色带=用户实录白条）");
        }

        [Test]
        public void RestoreElasticAfterSplitDrag_UnfreezesRightColumn()
        {
            var pane = NewPane();
            Layout(pane, 700, 600);
            pane.ColumnDefinitions[0].Width = new SW.GridLength(320, SW.GridUnitType.Pixel);   // 用户拖树宽
            pane.ColumnDefinitions[2].Width = new SW.GridLength(377, SW.GridUnitType.Pixel);   // GridSplitter 固化
            pane.RestoreElasticAfterSplitDrag();
            Layout(pane, 1200, 600);
            Assert.AreEqual(SW.GridUnitType.Star, pane.ColumnDefinitions[2].Width.GridUnitType,
                "拖完右列须回 Star（吃剩余宽）");
            Assert.AreEqual(320, pane.ColumnDefinitions[0].Width.Value, 0.01, "树列保持用户像素宽");
            double sum = pane.ColumnDefinitions.Sum(c => c.ActualWidth);
            Assert.LessOrEqual(System.Math.Abs(sum - 1200), 1.5, "面板变宽后三列和铺满（白条根除）");
        }

        [Test]
        public void RestoreElasticAfterSplitDrag_UnfreezesResultRow()
        {
            // 横拖条同防：两条 5* 行拖后固化像素——结果区行还原 Star 吃剩余高，编辑器保持像素高。
            // 行号 2026-10-25 起：0 工具行 | 1 连接路径栏 | 2 编辑器 | 3 分隔 | 4 结果区。
            // 2026-10-29 起弹性还原只管可见态（隐藏态行 4=0px 是设计态须跳过）——先显式开结果区。
            var pane = NewPane();
            if (!pane.GuiTestResultVisible) pane.GuiTestToggleResult();
            Layout(pane, 1000, 600);
            var rows = pane.GuiTestRightGrid.RowDefinitions;
            rows[2].Height = new SW.GridLength(250, SW.GridUnitType.Pixel);   // 编辑器行固化
            rows[4].Height = new SW.GridLength(250, SW.GridUnitType.Pixel);   // 结果区行固化
            pane.RestoreElasticAfterSplitDrag();
            Assert.AreEqual(SW.GridUnitType.Star, rows[4].Height.GridUnitType, "结果区行须回 Star（吃剩余高）");
            Assert.AreEqual(250, rows[2].Height.Value, 0.01, "编辑器行保持用户像素高");
            Layout(pane, 1000, 900);
            double sum = rows.Sum(r => r.ActualHeight);
            Assert.LessOrEqual(System.Math.Abs(sum - 900), 1.5, "面板变高后各行实高和铺满");
        }

        [Test]
        public void RestoreElasticAfterSplitDrag_IsIdempotent_OnHealthyColumns()
        {
            // 健康态（本就是 Star）调用不改动任何列定义——防误把用户树宽也弹性化。
            // 可见态起跑：隐藏态行 4=0px 本就不该被触碰（另一条回归锁管）。
            var pane = NewPane();
            if (!pane.GuiTestResultVisible) pane.GuiTestToggleResult();
            pane.ColumnDefinitions[0].Width = new SW.GridLength(280, SW.GridUnitType.Pixel);
            pane.RestoreElasticAfterSplitDrag();
            Assert.AreEqual(280, pane.ColumnDefinitions[0].Width.Value, 0.01, "树列不被触碰");
            Assert.AreEqual(SW.GridUnitType.Star, pane.ColumnDefinitions[2].Width.GridUnitType);
            Assert.AreEqual(SW.GridUnitType.Star, pane.GuiTestRightGrid.RowDefinitions[4].Height.GridUnitType,
                "健康行不被重置出抖动（幂等：Star 保持 Star）");
        }

        [Test]
        public void RestoreElasticAfterSplitDrag_KeepsHiddenResultRowAtZero()
        {
            // 2026-10-29 用户实录（编辑器下方露 ~1/6 高空白带）：默认隐藏（10-28 裁定）下拖一次
            // 竖分隔条（DragCompleted→本方法），行 4 的 0px"不是 Star"被误当拖动固化复原成 1*——
            // 行活了、控件仍 Collapsed=面板底色空白带（截图像素实测编辑器:空白=723:145≈5:1，
            // 正是 1* 复活值）。锁：隐藏态调用后行 4 保持 0px，布局实高 0；可见态固化仍回 Star。
            var pane = NewPane();
            if (pane.GuiTestResultVisible) pane.GuiTestToggleResult();   // 显式归位隐藏态（static 跨测试残留）
            Layout(pane, 1000, 700);
            var rows = pane.GuiTestRightGrid.RowDefinitions;
            Assert.AreEqual(SW.GridUnitType.Pixel, rows[4].Height.GridUnitType, "隐藏态行 4=0px（设计态前置）");
            pane.RestoreElasticAfterSplitDrag();   // 模拟竖分隔条 DragCompleted 路径
            Assert.AreEqual(SW.GridUnitType.Pixel, rows[4].Height.GridUnitType,
                "隐藏态不得把结果区行复原成 Star（空白带根因）");
            Assert.AreEqual(0, rows[4].Height.Value, 0.01, "行高定义保持 0");
            Layout(pane, 1000, 700);
            Assert.AreEqual(0, pane.GuiTestResultRowHeight, 0.5, "布局后结果行实高=0（无空白带）");

            pane.GuiTestToggleResult();   // 开结果区——可见态既有行为不回归
            rows[4].Height = new SW.GridLength(140, SW.GridUnitType.Pixel);   // GridSplitter 固化
            pane.RestoreElasticAfterSplitDrag();
            Assert.AreEqual(SW.GridUnitType.Star, rows[4].Height.GridUnitType, "可见态固化行仍回 Star（吃剩余高）");
        }

        // ── 编辑器原生字形透明（C2 覆层前提；2026-10-29 用户实录"右键打开定义，编辑器文字
        // 像加粗"根因：带初始文本的页签（定义 DDL）创建时前景默认黑——原生黑字+覆层彩字双层
        // 叠画观感加粗。透明只有主题切换/IME 收尾两个入口会设，新页签得创建即透明）──

        [Test]
        public void Editor_ForegroundTransparent_OnCreate_And_DefinitionTab()
        {
            var pane = NewPane();
            var ed = typeof(SqlPane).GetField("_editor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(pane) as System.Windows.Controls.TextBox;
            Assert.IsNotNull(ed, "活动编辑器在位");
            Assert.AreEqual(System.Windows.Media.Brushes.Transparent, ed.Foreground,
                "启动空白页签编辑器前景=透明（覆层独占绘制）");

            pane.AddTab("CREATE TABLE dbo.T (Id int);", "dbo.T", null);   // 定义页签同路径（带初始文本）
            var tabs = typeof(SqlPane).GetField("_tabs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(pane) as System.Collections.IEnumerable;
            object last = null;
            foreach (var t in tabs) last = t;
            Assert.IsNotNull(last, "页签集合非空");
            var edFld = last.GetType().GetField("Editor");
            Assert.IsNotNull(edFld, "EditorTab.Editor 字段在位");
            var lastEd = edFld.GetValue(last) as System.Windows.Controls.TextBox;
            Assert.IsNotNull(last, "定义页签已建");
            Assert.AreEqual(System.Windows.Media.Brushes.Transparent, lastEd.Foreground,
                "定义页签（带初始文本）编辑器前景=透明——修前默认黑+覆层叠画=观感加粗");
        }

        // ── 结果区显隐/最大化（2026-10-26 用户需求：工具行开关 + 结果区右上 ⛶/✕） ──

        [Test]
        public void ResultArea_HideShow_Maximize_Restore_RowsFollow()
        {
            // 2026-11-05 显隐/占比改实例字段（各页签独立）：NewPane 每实例默认隐藏+对半，
            // 旧 static 跨测试残留不复存在，反射复位退役
            var pane = NewPane();
            Layout(pane, 1000, 700);
            // 默认隐藏（2026-10-28 用户裁定：编辑器区域默认不显示结果区）——本测流程从"正常态"起跑，先开
            Assert.AreEqual(false, pane.GuiTestResultVisible, "默认结果区不显示");
            pane.GuiTestToggleResult();   // 开（工具行"结果"开关）
            Layout(pane, 1000, 700);
            Assert.Greater(pane.GuiTestResultRowHeight, 100, "正常态结果区应有可观高度");
            double editorH = pane.GuiTestEditorRowHeight;
            Assert.Greater(editorH, 100, "正常态编辑器有高度");

            pane.GuiTestToggleResult();   // 隐藏（工具行"结果"开关 / 右上 ✕ 同路径）
            Layout(pane, 1000, 700);
            Assert.AreEqual(0, pane.GuiTestResultRowHeight, 0.5, "隐藏=结果行 0");
            Assert.Greater(pane.GuiTestEditorRowHeight, editorH, "隐藏后编辑器吃满余高");
            pane.GuiTestToggleResultMax();   // 隐藏态最大化=守卫不动作
            Layout(pane, 1000, 700);
            Assert.AreEqual(0, pane.GuiTestResultRowHeight, 0.5, "隐藏态最大化不得把行撑回");

            pane.GuiTestToggleResult();   // 重开
            Layout(pane, 1000, 700);
            Assert.Greater(pane.GuiTestResultRowHeight, 100, "重开=结果区回来");

            pane.GuiTestToggleResultMax();   // 最大化（⛶）
            Layout(pane, 1000, 700);
            Assert.AreEqual(0, pane.GuiTestEditorRowHeight, 0.5, "最大化=编辑器行收起");
            Assert.Greater(pane.GuiTestResultRowHeight, 300, "最大化=结果区吃满余高");

            pane.GuiTestToggleResultMax();   // 还原（▣）
            Layout(pane, 1000, 700);
            Assert.Greater(pane.GuiTestEditorRowHeight, 100, "还原=编辑器回来");
            Assert.Greater(pane.GuiTestResultRowHeight, 100, "还原=结果区保持可见");
        }

        [Test]
        public void ResultArea_ShowAfterSplitterDrag_GetsUsableHeight()
        {
            // 2026-10-31 用户实录"点显示结果集后只剩状态栏那么高，根本看不到"：横分隔条
            // 拖过一次后编辑器行被固化成像素高（RestoreElastic 只复原结果行），隐藏再显示
            // 时结果行只能拿到编辑器吃剩的几十像素。锁：重开必须回到可用比例，编辑器行回 Star。
            var pane = NewPane();
            Layout(pane, 1000, 700);
            pane.GuiTestToggleResult();   // 开
            Layout(pane, 1000, 700);
            var rows = pane.GuiTestRightGrid.RowDefinitions;
            rows[2].Height = new SW.GridLength(600, SW.GridUnitType.Pixel);   // 拖动固化态（编辑器吃满）
            Layout(pane, 1000, 700);
            pane.GuiTestToggleResult();   // 隐藏
            Layout(pane, 1000, 700);
            Assert.Greater(pane.GuiTestEditorRowHeight, 550, "隐藏后编辑器行吃满余高（不因像素固化留灰带）");
            pane.GuiTestToggleResult();   // 重开 ← 症状点
            Layout(pane, 1000, 700);
            Assert.Greater(pane.GuiTestResultRowHeight, 100,
                "拖动固化后重开=结果区仍须可观高度（不得只剩页签条那么高）");
            Assert.AreEqual(SW.GridUnitType.Star, rows[2].Height.GridUnitType, "编辑器行一并改回 Star（弹性还原）");
        }

        [Test]
        public void ResultArea_EmptyContent_SurfacesOnCardBackground()
        {
            // 2026-10-31 用户实录"结果集区域无结果时填充色和左侧数据连接区域一样、连成一片"：
            // 结果区内容层默认透明，空态露出面板灰底与左树同色。锁：内容层铺卡片白（随主题）。
            SqlTheme.Apply(false, null, null, null);
            var pane = NewPane();
            Layout(pane, 1000, 700);
            var rv = (SqlResultView)typeof(SqlPane)
                .GetField("_resultView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(pane);
            var content = (SWC.Grid)typeof(SqlResultView)
                .GetField("_content", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(rv);
            var light = content.Background as System.Windows.Media.SolidColorBrush;
            var lightCard = SqlTheme.CardBg as System.Windows.Media.SolidColorBrush;
            Assert.IsNotNull(light, "内容层有填充色（空态不得透出面板灰底）");
            Assert.AreEqual(lightCard.Color, light.Color, "空结果区内容层=卡片白");

            SqlTheme.Apply(true, "#3584E4", "#262626", "#E8E8EC");
            pane.ApplyTheme(true);
            var dark = content.Background as System.Windows.Media.SolidColorBrush;
            var darkCard = SqlTheme.CardBg as System.Windows.Media.SolidColorBrush;
            Assert.AreEqual(darkCard.Color, dark.Color, "暗色主题下内容层随卡片色重刷");
        }

        [Test]
        public void ResultArea_CloseWhileMaximized_EditorRowComesBack()
        {
            // 2026-10-29 根因排查连带发现：⛶ 最大化中点 ✕ 关闭——SetResultVisible(false) 先置
            // 隐藏再调 SetResultMaximized(false) 还原行比例，而旧守卫"!_lastResultVisible 即
            // return"连还原一并拦下：行 2 停在最大化归零的 0px、_resultMaximized 卡 true
            // （编辑器消失，重开也不回来）。锁：关闭即还原行比例，重开后双方在位。
            var pane = NewPane();
            if (!pane.GuiTestResultVisible) pane.GuiTestToggleResult();
            Layout(pane, 1000, 700);
            pane.GuiTestToggleResultMax();   // ⛶ 最大化
            Layout(pane, 1000, 700);
            Assert.AreEqual(0, pane.GuiTestEditorRowHeight, 0.5, "最大化=编辑器行收起");
            pane.GuiTestToggleResult();   // ✕ 关闭（最大化中）
            Layout(pane, 1000, 700);
            Assert.AreEqual(false, pane.GuiTestResultVisible, "关闭生效");
            Assert.AreEqual(0, pane.GuiTestResultRowHeight, 0.5, "关闭=结果行 0");
            Assert.Greater(pane.GuiTestEditorRowHeight, 100, "关闭最大化中的结果区=编辑器行须还原（修前卡 0px）");
            pane.GuiTestToggleResult();   // 重开
            Layout(pane, 1000, 700);
            Assert.Greater(pane.GuiTestEditorRowHeight, 100, "重开=编辑器在位");
            Assert.Greater(pane.GuiTestResultRowHeight, 100, "重开=结果区正常比例（最大化态不复残留）");
        }
    }
}

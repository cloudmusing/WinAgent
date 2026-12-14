using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using SW = System.Windows;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 打开脚本文件（2026-10-31 调研结论落地，同日二次裁定改挂数据连接面板）：
    /// 入口=左树头行「新建连接」右侧的 folder-open 图标，Ctrl+O / 编辑器右键 /
    /// 工具行空白右键为辅助；载入=新页签副本，标题=文件名，编码 BOM→UTF-8→GBK(936)，
    /// 不改动原文件。设置（2026-10-31 三次裁定）=底部页脚行打开主程序同款弹窗，
    /// 回显/内置补全/编辑器字体族与字号都在弹窗里。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlOpenScriptTests
    {
        private string _dir;
        private SqlPaneSettings _origSettings;

        [SetUp]
        public void MakeTempDir()
        {
            _dir = Path.Combine(Path.GetTempPath(), "winagent-sql-open-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { AiSuggestions = false, CompletionEnabled = true });
        }

        [TearDown]
        public void Cleanup()
        {
            SqlPaneSettingsStore.Default.Save(_origSettings);
            try { Directory.Delete(_dir, true); } catch { }
            SqlTheme.Apply(false, null, null, null);
        }

        private static SqlPane NewPane()
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            pane.Measure(new SW.Size(1000, 700));
            pane.Arrange(new SW.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            return pane;
        }

        private string Write(string name, byte[] bytes)
        {
            var path = Path.Combine(_dir, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        [Test]
        public void OpenScript_CreatesNewTab_TitleIsFileName()
        {
            var pane = NewPane();
            try
            {
                var path = Write("报表查询.sql", new UTF8Encoding(false).GetBytes("SELECT 1"));
                Assert.IsTrue(pane.OpenScriptFile(path));
                Assert.AreEqual(2, pane.GuiTestTabCount, "打开文件=新建页签");
                Assert.AreEqual("报表查询.sql", pane.GuiTestTabTitleAt(1), "页签标题=文件名");
                Assert.AreEqual("SELECT 1", pane.GuiTestTabTextAt(1), "正文原样进编辑器");
                Assert.AreEqual(1, pane.GuiTestActiveTabIndex, "新页签被激活");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void OpenScript_Utf8Bom_IsStripped()
        {
            var pane = NewPane();
            try
            {
                var body = new UTF8Encoding(false).GetBytes("SELECT '中文'");
                var bytes = new byte[3 + body.Length];
                bytes[0] = 0xEF; bytes[1] = 0xBB; bytes[2] = 0xBF;
                Buffer.BlockCopy(body, 0, bytes, 3, body.Length);
                Assert.IsTrue(pane.OpenScriptFile(Write("bom.sql", bytes)));
                Assert.AreEqual("SELECT '中文'", pane.GuiTestTabTextAt(1), "BOM 不留在编辑器里");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void OpenScript_GbkWithoutBom_FallsBackTo936()
        {
            var pane = NewPane();
            try
            {
                const string sql = "SELECT '中文注释'";
                var bytes = Encoding.GetEncoding(936).GetBytes(sql);
                Assert.IsTrue(pane.OpenScriptFile(Write("gbk.sql", bytes)));
                Assert.AreEqual(sql, pane.GuiTestTabTextAt(1), "无 BOM 的 GBK 脚本按 936 回退，不乱码");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void OpenScript_MissingFile_KeepsTabsAndFlashesError()
        {
            var pane = NewPane();
            try
            {
                Assert.IsFalse(pane.OpenScriptFile(Path.Combine(_dir, "不存在.sql")));
                Assert.AreEqual(1, pane.GuiTestTabCount, "失败不新增页签");
                StringAssert.Contains("打开脚本失败", pane.GuiTestStatusBarText);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void DataPanelHeader_OpenScriptSitsRightAfterAddConnection_Tight()
        {
            var pane = NewPane();
            try
            {
                var tree = pane.GuiTestTree;
                var add = tree.AddConnectionButton;
                var open = tree.OpenScriptButton;
                double addRight = add.TranslatePoint(new SW.Point(add.ActualWidth, 0), tree).X;
                double openLeft = open.TranslatePoint(new SW.Point(0, 0), tree).X;
                double gap = openLeft - addRight;
                Assert.GreaterOrEqual(gap, -0.5, "打开脚本紧贴「新建连接」右侧，不得重叠");
                Assert.LessOrEqual(gap, 1.0, "头行图标紧凑相邻（无 2px 级空隙）");
                double openRight = open.TranslatePoint(new SW.Point(open.ActualWidth, 0), tree).X;
                double hideLeft = tree.HideButton.TranslatePoint(new SW.Point(0, 0), tree).X;
                Assert.LessOrEqual(openRight, hideLeft + 0.5, "打开脚本排在 ＋ 之后、隐藏钮之前（隐藏钮保持最右）");
                StringAssert.Contains("Ctrl+O", pane.GuiTestOpenScriptTip);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void FirstTabHeader_LeftEdgeFlushWithEditorCard()
        {
            var pane = NewPane();
            try
            {
                var head = (SW.FrameworkElement)pane.GuiTestTabHeaderAt(0);
                var host = pane.GuiTestEditorHost;
                double headX = head.TranslatePoint(new SW.Point(0, 0), pane).X;
                double hostX = host.TranslatePoint(new SW.Point(0, 0), pane).X;
                Assert.AreEqual(hostX, headX, 0.5,
                    "首张页签头左缘贴编辑器卡左线（工具行左内边距=0，页签负坐标左翼被条带视口裁掉）");
                pane.GuiTestAddTab();
                pane.UpdateLayout();   // 新页签头入树后先排一次版再量坐标
                var head2 = (SW.FrameworkElement)pane.GuiTestTabHeaderAt(1);
                double headRight = head.TranslatePoint(new SW.Point(head.ActualWidth, 0), pane).X;
                double head2Left = head2.TranslatePoint(new SW.Point(0, 0), pane).X;
                Assert.AreEqual(headRight, head2Left, 0.5, "页签彼此相邻零间距");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void DataPanelFooter_SettingsRowPinnedToBottom()
        {
            var pane = NewPane();
            try
            {
                var tree = pane.GuiTestTree;
                var settings = tree.SettingsButton;
                double top = settings.TranslatePoint(new SW.Point(0, 0), tree).Y;
                double bottom = settings.TranslatePoint(new SW.Point(0, settings.ActualHeight), tree).Y;
                Assert.Greater(top, tree.ActualHeight * 0.6, "设置行在数据面板底部（树体之下）");
                Assert.LessOrEqual(tree.ActualHeight - bottom, 9.0, "页脚距面板底缘=8px 呼吸边距");
                Assert.GreaterOrEqual(bottom, tree.ActualHeight - 9.5);
                Assert.Greater(settings.ActualWidth, tree.ActualWidth - 20, "整行宽度（会话列表设置行同款）");
                StringAssert.Contains("设置", pane.GuiTestSettingsTip);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void SettingsDialog_ShowsEchoCompletionAndFontRows()
        {
            var pane = NewPane();
            try
            {
                var dlg = pane.GuiTestCreateSettingsDialog();
                Assert.AreEqual("SQL 设置", dlg.GuiTestCaption, "无边框自绘标题栏（主程序设置窗同款）");
                Assert.AreEqual(pane.GuiTestCompletionOn, dlg.GuiTestCompletionOn, "补全开关初值=面板总闸");
                Assert.AreEqual("Consolas", dlg.GuiTestFontFamily, "字体类型默认 Consolas");
                Assert.AreEqual(12.5, dlg.GuiTestFontSize, 0.01, "字号默认 12.5");
                StringAssert.Contains("Consolas", dlg.GuiTestPreviewSample, "预览用所选字体");
                StringAssert.Contains("SELECT", dlg.GuiTestPreviewSample, "预览给真实 SQL 样张");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void SettingsDialog_CompletionAndEchoToggles_ApplyToPane()
        {
            var pane = NewPane();
            try
            {
                var dlg = pane.GuiTestCreateSettingsDialog();
                bool initial = pane.GuiTestCompletionOn;
                dlg.GuiTestSetCompletion(!initial);
                Assert.AreEqual(!initial, pane.GuiTestCompletionOn, "弹窗开关即时改总闸");
                dlg.GuiTestSetEcho(true);
                StringAssert.Contains("回显：开", pane.GuiTestSettingsTip, "设置行 tooltip 与开关同步");
                dlg.GuiTestSetCompletion(initial);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void SettingsDialog_FontChange_AppliesToAllTabsAndPersists()
        {
            var pane = NewPane();
            try
            {
                var dlg = pane.GuiTestCreateSettingsDialog();
                dlg.GuiTestSetFont("Courier New", 15);
                Assert.AreEqual("Courier New 15", pane.GuiTestEditorFont, "活动编辑器换成所选字体/字号");
                pane.GuiTestAddTab();
                Assert.AreEqual("Courier New 15", pane.GuiTestEditorFont, "新页签沿用设置");
                var saved = SqlPaneSettingsStore.Default.Load();
                Assert.AreEqual("Courier New", saved.EditorFontFamily, "字体族落盘");
                Assert.AreEqual(15, saved.EditorFontSize, 0.01, "字号落盘");
                StringAssert.Contains("字体：Courier New 15", pane.GuiTestSettingsTip, "设置行 tooltip 带字体");
            }
            finally { pane.Shutdown(); }   // 设置文件由 TearDown 还原
        }

        [Test]
        public void Entries_EditorAndHeaderMenus_ExposeOpenScript()
        {
            var pane = NewPane();
            try
            {
                StringAssert.Contains("打开脚本…=Ctrl+O", pane.GuiTestEditorMenu, "编辑器右键=辅助入口");
                StringAssert.Contains("打开脚本…=Ctrl+O", pane.GuiTestHeaderMenu, "页签条空白处右键=辅助入口");
                StringAssert.Contains("新建查询=Ctrl+T", pane.GuiTestHeaderMenu);
            }
            finally { pane.Shutdown(); }
        }
    }
}

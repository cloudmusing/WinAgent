using System;
using System.IO;
using NUnit.Framework;
using SW = System.Windows;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 执行历史分区 UI（2026-11-06）：SqlServerTree 行结构（树|分隔条|历史|设置页脚——页脚保持
    /// 末行钉底）、服务 Changed→列表刷新（BeginInvoke marshal 需排空）、回填编辑器（整替换单
    /// undo）、空态、删除/清空、布局持久化（settings.json 备份还原——SaveHistoryState 走真实
    /// SqlPaneSettingsStore.Default）。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlExecHistoryUiTests
    {
        private string _dir;
        private SqlPaneSettings _origSettings;
        private SqlHistoryStore _prevStore;

        [SetUp]
        public void MakeTemp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "winagent-sqlhist-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { AiSuggestions = false, CompletionEnabled = true });
            _prevStore = SqlHistoryService.SetStoreForTests(new SqlHistoryStore(Path.Combine(_dir, "h.json")));
        }

        [TearDown]
        public void Cleanup()
        {
            SqlHistoryService.SetStoreForTests(_prevStore);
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

        private static void Pump(SWT.Dispatcher d, int rounds = 4)
        {
            for (int i = 0; i < rounds; i++)
                d.Invoke(new Action(() => { }), SWT.DispatcherPriority.ApplicationIdle);
        }

        private static void Record(string sql, SqlHistorySource source = SqlHistorySource.User)
        {
            SqlHistoryService.RecordBatch(sql, new SqlBatchResult { Ok = true, ElapsedMs = 1500 }, "srvT", "dbT", source);
        }

        [Test]
        public void HistoryPanel_SitsBetweenTreeAndSettingsFooter_FooterStillPinned()
        {
            var pane = NewPane();
            try
            {
                var tree = pane.GuiTestTree;
                Assert.AreEqual(6, tree.RowDefinitions.Count, "行结构：头行|空态|树|分隔条|历史|页脚");
                var hp = tree.HistoryPanel;
                var settings = tree.SettingsButton;
                double hpTop = hp.TranslatePoint(new SW.Point(0, 0), tree).Y;
                double setTop = settings.TranslatePoint(new SW.Point(0, 0), tree).Y;
                Assert.Greater(hpTop, 60, "历史区在头行/树之下");
                Assert.Greater(setTop, hpTop + 100, "页脚在历史区之下（默认高 180）");
                double setBottom = settings.TranslatePoint(new SW.Point(0, settings.ActualHeight), tree).Y;
                Assert.LessOrEqual(tree.ActualHeight - setBottom, 9.0, "页脚仍钉底（底隙 8px）");
                Assert.Greater(pane.GuiTestHistoryRowHeight, 100, "默认像素高生效");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void HistoryService_Changed_RefreshesList()
        {
            var pane = NewPane();
            try
            {
                Assert.AreEqual(0, pane.GuiTestHistoryCount, "干净库开局空列表");
                Assert.IsTrue(pane.GuiTestHistoryPanel.GuiTestEmptyVisible, "空态提示渲染");
                Record("SELECT 1");
                Record("SELECT 'two'", SqlHistorySource.Ai);
                Pump(pane.Dispatcher);
                Assert.AreEqual(2, pane.GuiTestHistoryCount, "Changed→BeginInvoke→列表刷新");
                Assert.AreEqual("SELECT 'two'", pane.GuiTestHistoryPanel.GuiTestEntryAt(0).Sql, "新在前");
                Assert.IsFalse(pane.GuiTestHistoryPanel.GuiTestEmptyVisible, "有条目=空态隐");
                SqlHistoryService.Remove(pane.GuiTestHistoryPanel.GuiTestEntryAt(0).Id);
                Pump(pane.Dispatcher);
                Assert.AreEqual(1, pane.GuiTestHistoryCount, "删除即刷");
                pane.GuiTestHistoryPanel.GuiTestInvokeClear();
                Pump(pane.Dispatcher);
                Assert.AreEqual(0, pane.GuiTestHistoryCount, "清空即刷");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void HistoryApply_ReplacesEditorText()
        {
            var pane = NewPane();
            try
            {
                Record("SELECT 'from history'");
                Pump(pane.Dispatcher);
                pane.GuiTestEditor.Text = "SELECT 'old content'";
                var entry = pane.GuiTestHistoryPanel.GuiTestEntryAt(0);
                pane.GuiTestHistoryPanel.GuiTestInvokeApply(entry);
                Assert.AreEqual("SELECT 'from history'", pane.GuiTestEditor.Text, "回填=整替换编辑器文本");
                Assert.IsTrue(pane.GuiTestEditor.CanUndo, "单 undo 可回退（ApplyToolText 姿势）");
                pane.GuiTestEditor.Undo();
                Assert.AreEqual("SELECT 'old content'", pane.GuiTestEditor.Text, "Ctrl+Z 回到替换前");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void HistoryCollapse_TogglesAndPersists()
        {
            var pane = NewPane();
            try
            {
                Assert.IsFalse(pane.GuiTestHistoryCollapsed, "默认展开");
                pane.GuiTestHistoryPanel.ToggleCollapsed();
                Assert.IsTrue(pane.GuiTestHistoryCollapsed);
                Assert.AreEqual(0, pane.GuiTestHistoryRowHeight, "折叠=行高 Auto（历史行像素高记 0）");
                var persisted = SqlPaneSettingsStore.Default.Load();
                Assert.IsTrue(persisted.HistoryCollapsed, "折叠态落盘 settings.json");
                double collapsedSetTop = pane.GuiTestTree.SettingsButton.TranslatePoint(new SW.Point(0, 0), pane.GuiTestTree).Y;
                Assert.LessOrEqual(pane.GuiTestTree.ActualHeight * 0.6, collapsedSetTop + 0.5, "折叠态页脚仍在下部（历史只剩标题行）");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void HistoryLayout_RestoredFromSettings()
        {
            // 高度恢复：先落盘 123 → 新面板应恢复 123（探针重开等价「重启复原」）
            var pane = NewPane();
            pane.GuiTestTree.ApplyHistoryLayout(123.0, false);
            pane.Shutdown();
            Assert.AreEqual(123, SqlPaneSettingsStore.Default.Load().HistoryHeight, 0.01, "高度经 Shutdown 落盘");

            var pane2 = NewPane();
            try
            {
                Assert.AreEqual(123, pane2.GuiTestHistoryRowHeight, 0.01, "新面板恢复记忆高");
                Assert.IsFalse(pane2.GuiTestHistoryCollapsed);
            }
            finally { pane2.Shutdown(); }
        }

        [Test]
        public void HistoryEntries_SurviveRebuildTree()
        {
            var pane = NewPane();
            try
            {
                Record("SELECT 'rb'");
                Pump(pane.Dispatcher);
                Assert.AreEqual(1, pane.GuiTestHistoryCount);
                pane.GuiTestRebuildTree();
                Pump(pane.Dispatcher);
                Assert.AreEqual(1, pane.GuiTestHistoryCount, "重建树=新历史面板重拉服务快照（不丢条目）");
                pane.GuiTestHistoryPanel.GuiTestInvokeApply(pane.GuiTestHistoryPanel.GuiTestEntryAt(0));
                Assert.AreEqual("SELECT 'rb'", pane.GuiTestEditor.Text, "重建后回填接线仍在");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void HistoryPanel_Cap_ShowsMax500()
        {
            var pane = NewPane();
            try
            {
                var storePath = Path.Combine(_dir, "bulk.json");
                var store = new SqlHistoryStore(storePath);
                for (int i = 1; i <= 505; i++) store.Add(new SqlHistoryEntry { Sql = "SELECT " + i, ExecutedAtUtc = DateTime.UtcNow, Status = SqlHistoryStatus.Ok });
                var bulk = SqlHistoryService.SetStoreForTests(store);
                try
                {
                    Record("SELECT newest");
                    Pump(pane.Dispatcher);
                    Assert.AreEqual(500, pane.GuiTestHistoryCount, "UI 侧同步 500 帽");
                    Assert.AreEqual("SELECT newest", pane.GuiTestHistoryPanel.GuiTestEntryAt(0).Sql);
                    Assert.AreEqual("SELECT 7", pane.GuiTestHistoryPanel.GuiTestEntryAt(499).Sql, "最老 6 条被汰（505+1 条=506 进 500）");
                }
                finally { SqlHistoryService.SetStoreForTests(bulk); }
            }
            finally { pane.Shutdown(); }
        }
    }
}

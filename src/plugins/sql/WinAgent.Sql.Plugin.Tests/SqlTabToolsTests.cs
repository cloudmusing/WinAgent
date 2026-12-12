using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NUnit.Framework;
using WinAgent.Plugins.Abstractions;
using SW = System.Windows;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 页签命令三工具（sql_tab_new / sql_tab_close / sql_tab_save，2026-11-08 用户需求
    /// 「sql 插件，添加页签新增和关闭、保存功能让 ai 可以调用」）：
    /// 后台新建不抢焦点、关页签未保存拒绝（force 才丢弃）、保存 UTF-8 BOM/写回源文件/
    /// 覆盖保护/绝对路径校验，以及 worker 线程经 Dispatcher marshal 的端到端。
    /// 全部走真实描述符 Invoke（含 AddTabScoping 的 tab 解析与作用域）。
    /// </summary>
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class SqlTabToolsTests
    {
        private string _dir;
        private SqlPaneSettings _origSettings;
        private SqlPlugin _plugin;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "winagent-sql-tabtools-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { AiSuggestions = false, CompletionEnabled = true });
            _plugin = new SqlPlugin();
            _plugin.Initialize(null);
        }

        [TearDown]
        public void TearDown()
        {
            try { _plugin.Shutdown(); } catch { }
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlPaneState.Default.Reset();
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

        private DocumentToolDescriptor Tool(string name)
        {
            return _plugin.GetTools().First(t => t.Name == name);
        }

        private static string Invoke(DocumentToolDescriptor tool, string argsJson)
        {
            return tool.Invoke(argsJson, CancellationToken.None, null);
        }

        private static void PumpOnce()
        {
            var frame = new SWT.DispatcherFrame();
            SWT.Dispatcher.CurrentDispatcher.BeginInvoke(SWT.DispatcherPriority.Background,
                new Action(() => { frame.Continue = false; }));
            SWT.Dispatcher.PushFrame(frame);
        }

        private static bool PumpUntil(Func<bool> cond, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!cond())
            {
                if (DateTime.UtcNow > deadline) return false;
                PumpOnce();
                Thread.Sleep(15);
            }
            return true;
        }

        [Test]
        public void TabNew_BackgroundByDefault_KeepsActiveTabAndContent()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestEditor.Text = "SELECT 1;";
                var r = Invoke(Tool("sql_tab_new"), "{\"title\":\"脚本 A\",\"text\":\"SELECT 42;\"}");
                StringAssert.Contains("OK", r);
                StringAssert.Contains("已新建页签 2", r);
                StringAssert.Contains("后台创建", r);
                Assert.AreEqual(2, pane.GuiTestTabCount);
                Assert.AreEqual(0, pane.GuiTestActiveTabIndex, "默认不抢焦点：原页签仍是活动页签");
                Assert.AreEqual("脚本 A", pane.GuiTestTabTitleAt(1));
                Assert.AreEqual("SELECT 42;", pane.GuiTestTabTextAt(1));
                Assert.AreEqual("SELECT 1;", pane.GuiTestEditor.Text, "用户正看的编辑器内容不被打扰");
                Assert.AreEqual("SELECT 42;", pane.GuiTestTabSessionAt(1).Snapshot().EditorText,
                    "后台页签会话快照带初始文本（sql_get_state(tab=2) 可读）");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabNew_ActivateTrue_SwitchesToNewTab()
        {
            var pane = NewPane();
            try
            {
                var r = Invoke(Tool("sql_tab_new"), "{\"text\":\"SELECT 7;\",\"activate\":true}");
                StringAssert.Contains("已激活", r);
                Assert.AreEqual(1, pane.GuiTestActiveTabIndex);
                Assert.AreEqual("查询 2", pane.GuiTestTabTitleAt(1), "未给标题=查询 N");
                Assert.AreEqual("SELECT 7;", pane.GuiTestEditor.Text);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabNew_AfterAllClosed_CreatesFirstTabActivated()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestCloseActiveTab();
                Assert.AreEqual(0, pane.GuiTestTabCount);
                var r = Invoke(Tool("sql_tab_new"), "{\"text\":\"SELECT 9;\"}");
                StringAssert.Contains("OK", r);
                Assert.AreEqual(1, pane.GuiTestTabCount);
                Assert.AreEqual(0, pane.GuiTestActiveTabIndex, "首张页签必须激活（空态占位没有编辑器可留）");
                Assert.AreEqual("SELECT 9;", pane.GuiTestEditor.Text);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabNew_UnknownExplicitTab_Rejected()
        {
            var pane = NewPane();
            try
            {
                var r = Invoke(Tool("sql_tab_new"), "{\"tab\":\"不存在\",\"text\":\"SELECT 1\"}");
                StringAssert.Contains("未找到页签", r);
                Assert.AreEqual(1, pane.GuiTestTabCount, "解析失败不悄悄落到活动页签");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabClose_UnsavedContent_RefusedUntilForce()
        {
            var pane = NewPane();
            try
            {
                Invoke(Tool("sql_tab_new"), "{\"text\":\"SELECT 42;\"}");
                Assert.AreEqual(2, pane.GuiTestTabCount);

                var r1 = Invoke(Tool("sql_tab_close"), "{\"tab\":\"2\"}");
                StringAssert.Contains("未保存内容", r1);
                StringAssert.Contains("force=true", r1);
                Assert.AreEqual(2, pane.GuiTestTabCount, "拒绝=页签原样保留");

                var r2 = Invoke(Tool("sql_tab_close"), "{\"tab\":\"2\",\"force\":true}");
                StringAssert.Contains("OK", r2);
                StringAssert.Contains("丢弃", r2);
                Assert.AreEqual(1, pane.GuiTestTabCount);
                Assert.AreEqual(0, pane.GuiTestActiveTabIndex, "关后台页签不切换活动页签");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabClose_SavedContent_ClosesWithoutForce()
        {
            var pane = NewPane();
            try
            {
                Invoke(Tool("sql_tab_new"), "{\"text\":\"SELECT 42;\"}");
                var path = Path.Combine(_dir, "saved.sql");
                StringAssert.Contains("OK", Invoke(Tool("sql_tab_save"), "{\"tab\":\"2\",\"path\":\"" + JsonPath(path) + "\"}"));
                var r = Invoke(Tool("sql_tab_close"), "{\"tab\":\"2\"}");
                StringAssert.Contains("OK", r);
                StringAssert.Contains("已保存于", r);
                Assert.AreEqual(1, pane.GuiTestTabCount);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabClose_LastTab_LeavesEmptyPlaceholder()
        {
            var pane = NewPane();
            try
            {
                var r = Invoke(Tool("sql_tab_close"), "{}");   // 空页签=无需 force
                StringAssert.Contains("OK", r);
                StringAssert.Contains("面板已无页签", r);
                Assert.AreEqual(0, pane.GuiTestTabCount);
                Assert.AreEqual(-1, pane.GuiTestActiveTabIndex);
                Assert.IsTrue(pane.GuiTestEditorEmptyShown);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabClose_NoPane_ActionableError()
        {
            var pane = NewPane();
            pane.Shutdown();
            var r = Invoke(Tool("sql_tab_close"), "{}");
            StringAssert.Contains("面板未打开", r);
            Assert.IsTrue(r.StartsWith("ERROR", StringComparison.Ordinal), "失败必须是可行动 ERROR 文案");
        }

        [Test]
        public void TabSave_WritesUtf8Bom_ThenWritesBackToSource()
        {
            var pane = NewPane();
            try
            {
                Invoke(Tool("sql_tab_new"), "{\"text\":\"SELECT '中文';\"}");
                var path = Path.Combine(_dir, "查询.sql");
                var r1 = Invoke(Tool("sql_tab_save"), "{\"tab\":\"2\",\"path\":\"" + JsonPath(path) + "\"}");
                StringAssert.Contains("OK", r1);
                StringAssert.Contains("UTF-8 BOM", r1);
                Assert.IsTrue(File.Exists(path));
                var bytes = File.ReadAllBytes(path);
                Assert.GreaterOrEqual(bytes.Length, 3);
                Assert.AreEqual(0xEF, bytes[0]);
                Assert.AreEqual(0xBB, bytes[1]);
                Assert.AreEqual(0xBF, bytes[2]);
                Assert.AreEqual("SELECT '中文';", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));

                // 改文本后不带 path：写回该页签自己的源文件
                pane.GuiTestSwitchTab(1);
                pane.GuiTestEditor.Text = "SELECT '改后';";
                var r2 = Invoke(Tool("sql_tab_save"), "{\"tab\":\"2\"}");
                StringAssert.Contains("OK", r2);
                StringAssert.Contains("写回源文件", r2);
                Assert.AreEqual("SELECT '改后';",
                    new UTF8Encoding(false).GetString(File.ReadAllBytes(path), 3, File.ReadAllBytes(path).Length - 3));
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabSave_WithoutPathOrSource_ActionableError()
        {
            var pane = NewPane();
            try
            {
                var r = Invoke(Tool("sql_tab_save"), "{}");
                StringAssert.Contains("没有源文件路径", r);
                StringAssert.Contains("path", r);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabSave_RelativePath_Rejected()
        {
            var pane = NewPane();
            try
            {
                var r = Invoke(Tool("sql_tab_save"), "{\"path\":\"relative.sql\"}");
                StringAssert.Contains("绝对路径", r);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabSave_MissingDirectory_Rejected()
        {
            var pane = NewPane();
            try
            {
                var r = Invoke(Tool("sql_tab_save"), "{\"path\":\"" + JsonPath(Path.Combine(_dir, "nope", "a.sql")) + "\"}");
                StringAssert.Contains("目标目录不存在", r);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabSave_OverwriteProtection()
        {
            var pane = NewPane();
            try
            {
                Invoke(Tool("sql_tab_new"), "{\"text\":\"SELECT 5;\"}");
                var path = Path.Combine(_dir, "occupied.sql");
                File.WriteAllText(path, "OLD", new UTF8Encoding(false));
                var r1 = Invoke(Tool("sql_tab_save"), "{\"tab\":\"2\",\"path\":\"" + JsonPath(path) + "\"}");
                StringAssert.Contains("文件已存在", r1);
                StringAssert.Contains("overwrite=true", r1);
                Assert.AreEqual("OLD", File.ReadAllText(path), "未批准=原文件一字不动");

                var r2 = Invoke(Tool("sql_tab_save"), "{\"tab\":\"2\",\"path\":\"" + JsonPath(path) + "\",\"overwrite\":true}");
                StringAssert.Contains("OK", r2);
                StringAssert.Contains("SELECT 5;", File.ReadAllText(path));
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabCommands_FromWorkerThread_MarshalToUiThread()
        {
            // 工具以 RunsOffSta 在 worker 线程跑；页签操作必须经 Dispatcher 回 UI 线程。
            var pane = NewPane();
            try
            {
                var tool = Tool("sql_tab_new");
                string result = null;
                var worker = new Thread(() => result = Invoke(tool, "{\"title\":\"后台线程\",\"text\":\"SELECT 11;\"}"))
                {
                    IsBackground = true,
                };
                worker.Start();
                Assert.IsTrue(PumpUntil(() => Volatile.Read(ref result) != null, TimeSpan.FromSeconds(10)),
                    "worker 线程调用应在 UI 线程泵消息后完成（未死锁）");
                Assert.IsTrue(worker.Join(TimeSpan.FromSeconds(2)));
                StringAssert.Contains("OK", result);
                Assert.AreEqual(2, pane.GuiTestTabCount);
                Assert.AreEqual("后台线程", pane.GuiTestTabTitleAt(1));
                Assert.AreEqual(0, pane.GuiTestActiveTabIndex, "跨线程创建同样不抢焦点");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TabCommands_PermissionPreviews_IdentifyTargetAndRisk()
        {
            var pane = NewPane();
            try
            {
                Invoke(Tool("sql_tab_new"), "{\"title\":\"脚本 B\",\"text\":\"SELECT 42;\"}");
                var close = Tool("sql_tab_close").PermissionPreviewBuilder("{\"tab\":\"2\"}");
                StringAssert.Contains("页签 2「脚本 B」", close);
                StringAssert.Contains("未保存", close);
                StringAssert.Contains("force=true", close);

                var path = Path.Combine(_dir, "preview.sql");
                var save = Tool("sql_tab_save").PermissionPreviewBuilder(
                    "{\"tab\":\"2\",\"path\":\"" + JsonPath(path) + "\",\"overwrite\":true}");
                StringAssert.Contains("页签 2「脚本 B」", save);
                StringAssert.Contains(path, save);
                StringAssert.Contains("覆盖", save);
            }
            finally { pane.Shutdown(); }
        }

        /// <summary>JSON 字符串里的 Windows 路径：反斜杠转义（System.Text.Json 不接受裸 \）。</summary>
        private static string JsonPath(string path)
        {
            return path.Replace("\\", "\\\\");
        }
    }
}

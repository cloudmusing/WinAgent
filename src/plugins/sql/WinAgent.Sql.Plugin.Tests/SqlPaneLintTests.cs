using System;
using System.Collections.Generic;
using NUnit.Framework;
using SW = System.Windows;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 静态检查面板装配（F6，2026-11-07）：真实键入 → 防抖直跑 → 异步写回（泵 dispatcher），
    /// 快速修复单 undo、悬停卡片、F8 跳转、总闸清空/恢复、右键菜单入口、严格档 SP002。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPaneLintTests
    {
        private SqlPaneSettings _origSettings;
        private SqlPaneState _origDefault;

        [SetUp]
        public void NormalizeSettings()
        {
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings
            {
                AiSuggestions = false,
                CompletionEnabled = false,   // 检查用例不掺补全弹窗
                HoverInfo = true,
                LintEnabled = true,
                LintStrict = false,
            });
            _origDefault = SqlPaneState.Default;
        }

        [TearDown]
        public void Restore()
        {
            SqlPaneState.SwapDefault(_origDefault);
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlTheme.Apply(false, null, null, null);
        }

        private static SqlPaneState SeededState()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srv", "MyDb", "sa");
            st.Catalog.TestSeedObjects("MyDb", new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Employees" },
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Orders" },
            });
            st.Catalog.TestSeedColumns("MyDb", "dbo", "Employees", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "EmpNo", Type = "int", Identity = true, Pk = true },
                new SqlColumnMeta { Name = "EmpName", Type = "nvarchar(50)" },
            });
            st.Catalog.TestSeedColumns("MyDb", "dbo", "Orders", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "OrderId", Type = "int", Pk = true },
                new SqlColumnMeta { Name = "UserId", Type = "int" },
            });
            return st;
        }

        private static SqlPane Open(string text, out System.Windows.Controls.TextBox editor)
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            pane.Measure(new SW.Size(1000, 700));
            pane.Arrange(new SW.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            pane.GuiTestRebindState(SeededState());
            editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = text;
            editor.CaretIndex = text.Length;
            pane.UpdateLayout();
            return pane;
        }

        /// <summary>泵本线程 dispatcher（PushFrame 一轮）。</summary>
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
                System.Threading.Thread.Sleep(15);
            }
            return true;
        }

        private static void LintAndWait(SqlPane pane)
        {
            pane.GuiTestFlushLintDebounce();
            Assert.IsTrue(PumpUntil(() => pane.GuiTestLintSettled, TimeSpan.FromSeconds(5)), "检查分析结算超时");
        }

        [Test]
        public void TypedSelectStar_SettlesAsInfoAndGutterDot()
        {
            System.Windows.Controls.TextBox editor;
            var pane = Open("SELECT * FROM dbo.Employees", out editor);
            LintAndWait(pane);
            Assert.AreEqual(1, pane.GuiTestLintCount);
            StringAssert.Contains("SP001:", pane.GuiTestLintRanges);
            Assert.AreEqual(1, pane.GuiTestOverlayLintCount, "覆盖层持有发现数据");
            Assert.AreEqual(1, pane.GuiTestGutterLintLines, "Gutter 出问题点");
        }

        [Test]
        public void UpdateWithoutWhere_QuickFixInsertsWhereAndSingleUndoRestores()
        {
            const string sql = "UPDATE dbo.Employees SET EmpName = 'x'";
            System.Windows.Controls.TextBox editor;
            var pane = Open(sql, out editor);
            editor.CaretIndex = sql.IndexOf("Employees", StringComparison.Ordinal) + 1;
            LintAndWait(pane);
            Assert.AreEqual(1, pane.GuiTestLintCount);
            StringAssert.Contains("SP003:", pane.GuiTestLintRanges);
            Assert.IsTrue(pane.GuiTestApplyQuickFix());
            Assert.AreEqual(sql + "\nWHERE ", editor.Text);
            editor.Undo();
            Assert.AreEqual(sql, editor.Text, "一次 undo 还原 WHERE 插入");
        }

        [Test]
        public void SelectStar_QuickFixExpandsColumns()
        {
            const string sql = "SELECT * FROM dbo.Employees";
            System.Windows.Controls.TextBox editor;
            var pane = Open(sql, out editor);
            editor.CaretIndex = sql.IndexOf('*');
            LintAndWait(pane);
            Assert.AreEqual(1, pane.GuiTestLintCount);
            Assert.IsTrue(pane.GuiTestApplyQuickFix());
            Assert.AreEqual("SELECT EmpNo, EmpName FROM dbo.Employees", editor.Text);
        }

        [Test]
        public void DisableLint_ClearsMarksAndStopsAnalysis()
        {
            System.Windows.Controls.TextBox editor;
            var pane = Open("SELECT * FROM dbo.Employees", out editor);
            LintAndWait(pane);
            Assert.AreEqual(1, pane.GuiTestLintCount);

            pane.GuiTestSetLintEnabled(false);
            Assert.AreEqual(0, pane.GuiTestLintCount, "关闸清结果");
            Assert.AreEqual(0, pane.GuiTestOverlayLintCount, "关闸清覆盖层");
            Assert.AreEqual(0, pane.GuiTestGutterLintLines, "关闸清 Gutter 点");
            pane.GuiTestFlushLintDebounce();
            Assert.AreEqual(0, pane.GuiTestLintCount, "关闸后不再分析");

            pane.GuiTestSetLintEnabled(true);
            LintAndWait(pane);
            Assert.AreEqual(1, pane.GuiTestLintCount, "重新开启补跑一次");
        }

        [Test]
        public void DeleteWithoutWhere_ReportedWithFix()
        {
            System.Windows.Controls.TextBox editor;
            var pane = Open("DELETE FROM dbo.Employees", out editor);
            editor.CaretIndex = editor.Text.IndexOf("Employees", StringComparison.Ordinal);
            LintAndWait(pane);
            Assert.AreEqual(1, pane.GuiTestLintCount);
            StringAssert.Contains("SP003:", pane.GuiTestLintRanges);
            Assert.IsTrue(pane.GuiTestApplyQuickFix());
            StringAssert.EndsWith("\nWHERE ", editor.Text);
        }

        [Test]
        public void HoverOverFinding_ShowsMessage()
        {
            const string sql = "UPDATE dbo.Employees SET EmpName = 'x'";
            System.Windows.Controls.TextBox editor;
            var pane = Open(sql, out editor);
            LintAndWait(pane);
            Assert.AreEqual(1, pane.GuiTestLintCount);
            pane.GuiTestShowHoverNow(sql.IndexOf("Employees", StringComparison.Ordinal) + 1);
            Assert.IsTrue(pane.GuiTestHoverOpen, "命中检查区间出卡片");
            StringAssert.Contains("缺少 WHERE", pane.GuiTestHoverTexts);
            StringAssert.Contains("Alt+Enter", pane.GuiTestHoverTexts);
        }

        [Test]
        public void NextIssue_JumpsAcrossFindings()
        {
            const string sql = "SELECT * FROM dbo.Employees;\nUPDATE dbo.Employees SET EmpName = 'x'";
            System.Windows.Controls.TextBox editor;
            var pane = Open(sql, out editor);
            LintAndWait(pane);
            Assert.AreEqual(2, pane.GuiTestLintCount);
            editor.CaretIndex = 0;
            Assert.IsTrue(pane.GuiTestNextLintIssue());
            Assert.AreEqual(sql.IndexOf('*'), editor.SelectionStart, "第一个问题：SELECT *");
            StringAssert.Contains("1/2", pane.GuiTestStatusBarText);
            Assert.IsTrue(pane.GuiTestNextLintIssue());
            Assert.AreEqual(sql.LastIndexOf("dbo.Employees", StringComparison.Ordinal),
                editor.SelectionStart, "第二个问题：整表 UPDATE");
            StringAssert.Contains("2/2", pane.GuiTestStatusBarText);
        }

        [Test]
        public void StrictMode_UnqualifiedColumn_SuggestsAliasFix()
        {
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings
            {
                AiSuggestions = false,
                CompletionEnabled = false,
                HoverInfo = false,
                LintEnabled = true,
                LintStrict = true,
            });
            const string sql = "SELECT EmpName FROM dbo.Employees e JOIN dbo.Orders o ON e.EmpNo = o.UserId";
            System.Windows.Controls.TextBox editor;
            var pane = Open(sql, out editor);
            LintAndWait(pane);
            StringAssert.Contains("SP002:", pane.GuiTestLintRanges);
            editor.CaretIndex = sql.IndexOf("EmpName", StringComparison.Ordinal) + 1;
            Assert.IsTrue(pane.GuiTestApplyQuickFix());
            Assert.AreEqual("SELECT e." + sql.Substring(sql.IndexOf("EmpName", StringComparison.Ordinal)), editor.Text);
        }

        [Test]
        public void EditorMenu_ContainsQuickFixAndNextIssue()
        {
            System.Windows.Controls.TextBox editor;
            var pane = Open("SELECT 1", out editor);
            StringAssert.Contains("快速修复=Alt+Enter", pane.GuiTestEditorMenu);
            StringAssert.Contains("下一问题=F8", pane.GuiTestEditorMenu);
            Assert.IsFalse(pane.GuiTestApplyQuickFix(), "无问题时不修复");
            Assert.IsFalse(pane.GuiTestNextLintIssue(), "无问题时不跳转");
        }
    }
}

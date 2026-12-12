using System;
using System.Collections.Generic;
using NUnit.Framework;
using SW = System.Windows;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 展开/INSERT 列清单面板装配（F4，2026-11-07）：真实编辑器 ApplyEdits 单 undo、状态条
    /// 瞬态文案、右键菜单入口与轻量灰化判定。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPaneExpandTests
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
                CompletionEnabled = false,
                HoverInfo = false,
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
            });
            st.Catalog.TestSeedColumns("MyDb", "dbo", "Employees", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "EmpNo", Type = "int", Identity = true, Pk = true },
                new SqlColumnMeta { Name = "EmpName", Type = "nvarchar(50)" },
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

        [Test]
        public void Expand_AppliesAndSingleUndoRestores()
        {
            System.Windows.Controls.TextBox editor;
            var pane = Open("SELECT * FROM dbo.Employees", out editor);
            Assert.IsTrue(pane.ExpandSelectStarAtCaret());
            Assert.AreEqual("SELECT EmpNo, EmpName FROM dbo.Employees", editor.Text);
            StringAssert.Contains("已展开", pane.GuiTestStatusBarText);
            editor.Undo();
            Assert.AreEqual("SELECT * FROM dbo.Employees", editor.Text, "一次 undo 还原（BeginChange 单单元）");
        }

        [Test]
        public void InsertColumns_AppliesAndSingleUndoRestores()
        {
            System.Windows.Controls.TextBox editor;
            var pane = Open("INSERT INTO dbo.Employees VALUES (1)", out editor);
            Assert.IsTrue(pane.BuildInsertColumnListAtCaret());
            Assert.AreEqual("INSERT INTO dbo.Employees (EmpName) VALUES (1)", editor.Text);
            StringAssert.Contains("INSERT 列清单", pane.GuiTestStatusBarText);
            editor.Undo();
            Assert.AreEqual("INSERT INTO dbo.Employees VALUES (1)", editor.Text);
        }

        [Test]
        public void Expand_NoTable_KeepsTextAndReportsReason()
        {
            System.Windows.Controls.TextBox editor;
            var pane = Open("SELECT 1", out editor);
            Assert.IsFalse(pane.ExpandSelectStarAtCaret());
            Assert.AreEqual("SELECT 1", editor.Text);
            StringAssert.Contains("没有可展开", pane.GuiTestStatusBarText);
        }

        [Test]
        public void Insert_ExistingColumns_KeepsTextAndReportsReason()
        {
            System.Windows.Controls.TextBox editor;
            var sql = "INSERT INTO dbo.Employees (EmpNo) VALUES (1)";
            var pane = Open(sql, out editor);
            Assert.IsFalse(pane.BuildInsertColumnListAtCaret());
            Assert.AreEqual(sql, editor.Text);
            StringAssert.Contains("已有列清单", pane.GuiTestStatusBarText);
        }

        [Test]
        public void EditorMenu_ContainsExpandAndInsertItems()
        {
            System.Windows.Controls.TextBox editor;
            var pane = Open("SELECT * FROM dbo.Employees", out editor);
            StringAssert.Contains("展开 SELECT *=Ctrl+Shift+E", pane.GuiTestEditorMenu);
            StringAssert.Contains("生成 INSERT 列清单=Ctrl+Shift+I", pane.GuiTestEditorMenu);
        }
    }
}

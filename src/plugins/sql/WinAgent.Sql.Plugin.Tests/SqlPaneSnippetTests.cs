using System;
using System.Collections.Generic;
using NUnit.Framework;
using SW = System.Windows;
using SWI = System.Windows.Input;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 片段面板装配（F5，2026-11-07）：真实键入 ssf → 弹窗片段候选 → Tab 接受 → 首个停靠位
    /// 选中 → 输入替换 → Tab 推进 → 末尾结束 → Esc/undo。走候选提交路径（不直调 InsertSnippet）。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPaneSnippetTests
    {
        private SqlPaneSettings _origSettings;
        private SqlPaneState _origDefault;

        private const string SsfText = "SELECT *\r\nFROM dbo.Table\r\nWHERE 1 = 1";

        [SetUp]
        public void NormalizeSettings()
        {
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings
            {
                AiSuggestions = false,
                CompletionEnabled = true,
                SnippetsEnabled = true,
                HoverInfo = false,
                LintEnabled = false,
                RankByUsage = false,   // 不掺历史频度（真实 usage 索引会改变组内顺序）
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

        private static SqlPane NewPane()
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            pane.Measure(new SW.Size(1000, 700));
            pane.Arrange(new SW.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            return pane;
        }

        /// <summary>真实键入路径：逐字符 SelectedText（Live Typing 同路径）+ 防抖到点。</summary>
        private static SqlPane TypeSsf(out System.Windows.Controls.TextBox editor)
        {
            var pane = NewPane();
            editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.CaretIndex = 0;
            pane.GuiTestTypeChar('s');
            pane.GuiTestTypeChar('s');
            pane.GuiTestTypeChar('f');
            pane.GuiTestFlushCompletionDebounce();
            return pane;
        }

        private static System.Windows.Controls.TextBox AcceptSnippet(SqlPane pane, out System.Windows.Controls.TextBox editor)
        {
            pane.GuiTestKey(SWI.Key.Tab, SWI.ModifierKeys.None);
            editor = pane.GuiTestEditor;
            return editor;
        }

        [Test]
        public void TypeSsf_ShowsSnippetCandidate_First()
        {
            System.Windows.Controls.TextBox editor;
            var pane = TypeSsf(out editor);
            Assert.IsTrue(pane.GuiTestCompletionOpen, "ssf 精确前缀应弹候选");
            StringAssert.Contains("ssf", pane.GuiTestCompletionFirstItem);
            StringAssert.Contains("SELECT * FROM", pane.GuiTestCompletionFirstItem, "片段候选置顶");
        }

        [Test]
        public void TabAccept_InsertsTemplate_SelectsFirstStop()
        {
            System.Windows.Controls.TextBox editor;
            var pane = TypeSsf(out editor);
            AcceptSnippet(pane, out editor);
            Assert.AreEqual(SsfText, editor.Text, "模板落盘（换行已归一）");
            Assert.IsTrue(pane.GuiTestSnippetActive, "会话启动");
            Assert.AreEqual("15+9,32+5", pane.GuiTestSnippetStops);
            Assert.AreEqual(15, editor.SelectionStart);
            Assert.AreEqual(9, editor.SelectionLength);
            Assert.AreEqual("dbo.Table", editor.SelectedText, "首个停靠位整段选中");
        }

        [Test]
        public void ReplaceStop_ThenTab_Advances_ThenEndsAtFinalCaret()
        {
            System.Windows.Controls.TextBox editor;
            var pane = TypeSsf(out editor);
            AcceptSnippet(pane, out editor);
            pane.GuiTestTypeChar('M');
            pane.GuiTestTypeChar('y');
            pane.GuiTestTypeChar('T');
            Assert.AreEqual("SELECT *\r\nFROM MyT\r\nWHERE 1 = 1", editor.Text);
            Assert.IsTrue(pane.GuiTestSnippetActive);
            Assert.IsTrue(pane.GuiTestSnippetStops.Contains("16+0x"), "填值后停靠位消费：" + pane.GuiTestSnippetStops);
            Assert.AreEqual(editor.Text.Length, pane.GuiTestSnippetFinalCaret, "最终光标随编辑位移");
            pane.GuiTestKey(SWI.Key.Tab, SWI.ModifierKeys.None);
            Assert.AreEqual("1 = 1", editor.SelectedText, "Tab 推进到第二个停靠位");
            pane.GuiTestKey(SWI.Key.Tab, SWI.ModifierKeys.None);
            Assert.IsFalse(pane.GuiTestSnippetActive, "末尾 Tab 结束会话");
            Assert.AreEqual(editor.Text.Length, editor.CaretIndex, "光标落在 $0（文本末尾）");
        }

        [Test]
        public void ShiftTab_ReturnsToPreviousStop()
        {
            System.Windows.Controls.TextBox editor;
            var pane = TypeSsf(out editor);
            AcceptSnippet(pane, out editor);
            pane.GuiTestKey(SWI.Key.Tab, SWI.ModifierKeys.None);
            Assert.AreEqual("1 = 1", editor.SelectedText);
            pane.GuiTestKey(SWI.Key.Tab, SWI.ModifierKeys.Shift);
            Assert.AreEqual("dbo.Table", editor.SelectedText, "Shift+Tab 回到首个停靠位");
        }

        [Test]
        public void Escape_EndsSession_CollapsesSelection()
        {
            System.Windows.Controls.TextBox editor;
            var pane = TypeSsf(out editor);
            AcceptSnippet(pane, out editor);
            pane.GuiTestKey(SWI.Key.Escape, SWI.ModifierKeys.None);
            Assert.IsFalse(pane.GuiTestSnippetActive, "Esc 结束会话");
            Assert.AreEqual(0, editor.SelectionLength, "选区折叠（不留残余全选）");
            Assert.AreEqual(24, editor.CaretIndex, "折叠到当前停靠位末端");
        }

        [Test]
        public void Undo_RestoresTypedPrefix_AndEndsSession()
        {
            System.Windows.Controls.TextBox editor;
            var pane = TypeSsf(out editor);
            AcceptSnippet(pane, out editor);
            editor.Undo();
            Assert.AreEqual("ssf", editor.Text, "片段插入是单个 undo 单元");
            Assert.IsFalse(pane.GuiTestSnippetActive, "撤销后文本错位→会话结束");
        }

        [Test]
        public void SnippetsDisabled_NoSnippetCandidate()
        {
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings
            {
                AiSuggestions = false,
                CompletionEnabled = true,
                SnippetsEnabled = false,
                HoverInfo = false,
                LintEnabled = false,
            });
            System.Windows.Controls.TextBox editor;
            var pane = TypeSsf(out editor);
            StringAssert.DoesNotContain("ssf  SELECT", pane.GuiTestCompletionFirstItem,
                "片段开关关：ssf 不得出片段候选");
        }
    }
}

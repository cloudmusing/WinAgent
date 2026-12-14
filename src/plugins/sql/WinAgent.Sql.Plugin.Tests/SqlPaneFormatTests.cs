using System;
using System.Linq;
using System.Windows.Controls;
using NUnit.Framework;
using SW = System.Windows;
using SWI = System.Windows.Input;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>Tab=4 空格与 SQL 格式化（2026-11-08 用户需求）的面板接线回归：真实按键路由
    /// （GuiTestKey→HandleShortcut）、多行缩进/反缩进单 undo、Ctrl+Shift+F/右键菜单/工具条入口、
    /// 选区格式化只动选区、空文本不误改。</summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPaneFormatTests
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
                CompletionEnabled = false,   // 不掺补全弹窗（Tab 路由单测）
                SnippetsEnabled = false,
                HoverInfo = false,
                LintEnabled = false,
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

        private static void PumpOnce()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, new Action(() => { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        /// <summary>宿在真窗口（屏外）里：键盘焦点/undo 栈/滚动都需要真 PresentationSource。</summary>
        private static SqlPane OpenInWindow(out SW.Window win, out TextBox editor, string text)
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            win = new SW.Window
            {
                Width = 900, Height = 600, ShowInTaskbar = false, WindowStyle = SW.WindowStyle.None,
                WindowStartupLocation = SW.WindowStartupLocation.Manual, Left = -32000, Top = -32000,
                Content = pane,
            };
            win.Show();
            win.UpdateLayout();
            editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = text;
            editor.CaretIndex = 0;
            editor.Focus();
            PumpOnce();
            return pane;
        }

        [Test]
        public void Tab_InsertsOneRealTab_AndSingleUndoRestores()
        {
            SW.Window win;
            TextBox editor;
            var pane = OpenInWindow(out win, out editor, "SELECT 1");
            try
            {
                Assert.IsTrue(editor.IsKeyboardFocused, "前置：编辑器须持有键盘焦点（Tab 路由门）");
                pane.GuiTestKey(SWI.Key.Tab, SWI.ModifierKeys.None);
                Assert.AreEqual("\tSELECT 1", editor.Text, "Tab 插入真制表符（视觉宽=4 个空格）");
                Assert.IsTrue(editor.Text.Contains("\t"), "文档保留 \\t，不替换成空格");
                Assert.AreEqual(1, editor.CaretIndex, "光标越过 1 个 \\t 字符");
                Assert.IsTrue(editor.CanUndo);
                editor.Undo();
                Assert.AreEqual("SELECT 1", editor.Text, "单次 undo 撤销缩进");
            }
            finally { win.Close(); }
        }

        [Test]
        public void Tab_MultiLineSelection_IndentsEachLine_ShiftTabRestores()
        {
            SW.Window win;
            TextBox editor;
            const string original = "SELECT a,\r\nb\r\nFROM t";
            var pane = OpenInWindow(out win, out editor, original);
            try
            {
                editor.Select(0, original.Length);
                PumpOnce();
                pane.GuiTestKey(SWI.Key.Tab, SWI.ModifierKeys.None);
                Assert.AreEqual("\tSELECT a,\r\n\tb\r\n\tFROM t", editor.Text, "三行各加 1 个 \\t");
                Assert.AreEqual(0, editor.SelectionStart);
                Assert.AreEqual(original.Length + 3, editor.SelectionLength, "选区随缩进同步扩张（+1 字符/行）");

                pane.GuiTestKey(SWI.Key.Tab, SWI.ModifierKeys.Shift);
                Assert.AreEqual(original, editor.Text, "Shift+Tab 整块反缩进回原文");
                Assert.AreEqual(0, editor.SelectionStart);
                Assert.AreEqual(original.Length, editor.SelectionLength, "选区恢复原长");

                editor.Undo();
                Assert.AreEqual("\tSELECT a,\r\n\tb\r\n\tFROM t", editor.Text, "反缩进自身也是单 undo 单元");
                editor.Undo();
                Assert.AreEqual(original, editor.Text, "再 undo 撤销整次缩进");
            }
            finally { win.Close(); }
        }

        [Test]
        public void Tab_VisualGeometry_CaretHitTestAndVerticalColumnUseFourSpaces()
        {
            SW.Window win;
            TextBox editor;
            const string text = "a\tb\nabcdefghijklmnop";
            var pane = OpenInWindow(out win, out editor, text);
            try
            {
                Assert.AreEqual(4 * pane.GuiTestSpaceAdvance, pane.GuiTestTabWidth, 0.05,
                    "视觉 Tab=4×空格步进");
                Assert.Less(pane.GuiTestTabWidth, pane.GuiTestNativeTabWidth,
                    "视觉 Tab 必须比 WPF 原生 4em 窄（用户要的效果）");
                Assert.AreEqual(pane.GuiTestVisualX(1) + pane.GuiTestTabWidth, pane.GuiTestVisualX(2), 0.6,
                    "'b' 左缘=行首+'a' 格+视觉 Tab");
                var center = pane.GuiTestCharCenter(2);
                Assert.AreEqual(2, pane.GuiTestVisualHitTest(center),
                    "视觉命中 'b' 自身（原生同一屏幕点还落在 4em 制表位内）");

                editor.CaretIndex = 3;   // 行 0 末尾（视觉第 6 个空格宽）
                PumpOnce();
                double goal = pane.GuiTestVisualX(3);
                pane.GuiTestVerticalMove(SWI.Key.Down, false);
                Assert.LessOrEqual(Math.Abs(editor.CaretIndex - 10), 1,
                    "Down 按视觉列位落第 1 行第 6 格（offset 10）；原生 4em 会到第 9 格（offset 13）");
                Assert.LessOrEqual(Math.Abs(pane.GuiTestVisualX(editor.CaretIndex) - goal), pane.GuiTestSpaceAdvance,
                    "移动后光标的视觉 X 仍在目标列 ±1 格");
            }
            finally { win.Close(); }
        }

        [Test]
        public void ShiftTab_LineWithoutIndent_ConsumesKeyWithoutInsertingTab()
        {
            SW.Window win;
            TextBox editor;
            var pane = OpenInWindow(out win, out editor, "SELECT 1");
            try
            {
                pane.GuiTestKey(SWI.Key.Tab, SWI.ModifierKeys.Shift);
                Assert.AreEqual("SELECT 1", editor.Text, "行首无缩进=不动文本");
                Assert.IsFalse(editor.Text.Contains("\t"));
            }
            finally { win.Close(); }
        }

        [Test]
        public void CtrlShiftF_FormatsDocument_StatusFeedbackAndUndo()
        {
            SW.Window win;
            TextBox editor;
            var pane = OpenInWindow(out win, out editor, "select a,b from t where a=1 and b=2");
            try
            {
                pane.GuiTestKey(SWI.Key.F, SWI.ModifierKeys.Control | SWI.ModifierKeys.Shift);
                Assert.AreEqual("SELECT a,\r\n    b\r\nFROM t\r\nWHERE a = 1\r\n    AND b = 2", editor.Text,
                    "整篇按子句换行/逗号分行/AND 缩进");
                StringAssert.Contains("已格式化", pane.GuiTestStatusBarText);
                Assert.IsTrue(editor.CanUndo);
                editor.Undo();
                Assert.AreEqual("select a,b from t where a=1 and b=2", editor.Text, "格式化是单 undo 单元");
            }
            finally { win.Close(); }
        }

        [Test]
        public void CtrlShiftF_SelectionOnly_LeavesOtherLinesAlone()
        {
            SW.Window win;
            TextBox editor;
            const string original = "select 1\r\nselect a,b from t\r\nselect 2";
            var pane = OpenInWindow(out win, out editor, original);
            try
            {
                int start = original.IndexOf("select a", StringComparison.Ordinal);
                int len = "select a,b from t".Length;
                editor.Select(start, len);
                PumpOnce();
                pane.GuiTestKey(SWI.Key.F, SWI.ModifierKeys.Control | SWI.ModifierKeys.Shift);
                string formatted = "SELECT a,\r\n    b\r\nFROM t";
                Assert.AreEqual("select 1\r\n" + formatted + "\r\nselect 2", editor.Text,
                    "只重组选区；选区外文本原样");
                Assert.AreEqual(start, editor.SelectionStart);
                Assert.AreEqual(formatted.Length, editor.SelectionLength, "格式化后仍选中该片段");
            }
            finally { win.Close(); }
        }

        [Test]
        public void CtrlShiftF_WhitespaceOnly_NoChangeAndHint()
        {
            SW.Window win;
            TextBox editor;
            var pane = OpenInWindow(out win, out editor, "   \r\n\t");
            try
            {
                pane.GuiTestKey(SWI.Key.F, SWI.ModifierKeys.Control | SWI.ModifierKeys.Shift);
                Assert.AreEqual("   \r\n\t", editor.Text, "没有可格式化内容时不动文本");
                StringAssert.Contains("没有可格式化", pane.GuiTestStatusBarText);
            }
            finally { win.Close(); }
        }

        [Test]
        public void ContextMenu_HasFormatSqlItem_AndFormatsOnClick()
        {
            SW.Window win;
            TextBox editor;
            var pane = OpenInWindow(out win, out editor, "select 1");
            try
            {
                var menu = editor.ContextMenu;
                Assert.IsNotNull(menu, "编辑器右键菜单存在");
                var mi = menu.Items.OfType<MenuItem>()
                    .FirstOrDefault(m => string.Equals(m.Header as string, "格式化 SQL", StringComparison.Ordinal));
                Assert.IsNotNull(mi, "右键菜单含「格式化 SQL」");
                Assert.AreEqual("Ctrl+Shift+F", mi.InputGestureText, "菜单标注快捷键");
                mi.RaiseEvent(new SW.RoutedEventArgs(MenuItem.ClickEvent));
                Assert.AreEqual("SELECT 1", editor.Text, "菜单点击走同一格式化入口");
            }
            finally { win.Close(); }
        }

        [Test]
        public void Toolbar_FormatButton_NextToComment_WithTooltip()
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            try
            {
                pane.Measure(new SW.Size(1000, 700));
                pane.Arrange(new SW.Rect(0, 0, 1000, 700));
                pane.UpdateLayout();
                StringAssert.Contains("格式化 SQL", pane.GuiTestConnBarTooltips, "命令栏有格式化钮提示");
                StringAssert.Contains("注释,格式化,", pane.GuiTestConnBarActionOrder, "格式化紧挨注释、在右端文件簇之前");
            }
            finally { pane.Shutdown(); }
        }
    }
}

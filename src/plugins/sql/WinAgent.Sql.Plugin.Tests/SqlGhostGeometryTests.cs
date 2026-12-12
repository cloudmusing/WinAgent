using System;
using NUnit.Framework;
using SW = System.Windows;
using SWC = System.Windows.Controls;
using System.Windows.Media;

namespace WinAgent.Sql.Plugin
{
    /// <summary>幽灵锚点几何单测（2026-10-26 定稿取证）：GetRectFromCharacterIndex 返回
    /// **零宽插入点矩形**（X=字符左缘、W=0——PowerShell 实测 'a)': idx1 X=10.7 W=0），旧
    /// DrawGhost 取 rect.Right 当"尾字符右缘"实际是左缘→幽灵从尾字符左缘起画、前导空格盖
    /// 在尾字符格子上="显示粘着但 Tab 落盘带空格"跨所有构建的总根因。EndAnchorPoint 修正
    /// 后必须精确落在光标闪烁处（左缘+真实步进宽）。TextBox 必须进真实 Window 才有布局
    /// （否则矩形全 Infinity——取证时踩过）。</summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlGhostGeometryTests
    {
        private static SWC.TextBox NewEditorInWindow(string text, out SW.Window win)
        {
            var tb = new SWC.TextBox
            {
                Text = text,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 14.0,
                AcceptsReturn = true,
            };
            win = new SW.Window { Content = tb, Width = 500, Height = 120 };
            win.Show();
            win.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(delegate { }));
            win.UpdateLayout();
            return tb;
        }

        [Test]
        public void CharAdvance_SpaceMeasuresRealWidth()
        {
            var tf = new Typeface("Consolas");
            // 哨兵法核心断言：纯空格 FormattedText 宽 0（实测），哨兵相减必须量出真实步进
            var rawSpace = new FormattedText(" ", System.Globalization.CultureInfo.InvariantCulture,
                SW.FlowDirection.LeftToRight, tf, 14.0, Brushes.Black);
            Assert.AreEqual(0.0, rawSpace.Width, 0.01, "前置：纯空白串 FormattedText 宽 0（裁剪行为在位）");
            Assert.Greater(SqlEditorOverlay.CharAdvance(" ", tf, 14.0), 5.0, "空格步进必须量得出（>5px）而非 0");
            Assert.Greater(SqlEditorOverlay.CharAdvance(")", tf, 14.0), 5.0, "右括号步进");
        }

        [Test]
        public void EndAnchorPoint_PlainTail_AtCaretPosition()
        {
            SW.Window win;
            var tb = NewEditorInWindow("a)", out win);
            try
            {
                var tf = new Typeface("Consolas");
                var zeroRect = tb.GetRectFromCharacterIndex(1);   // ')' 的零宽矩形：左缘
                var anchor = SqlEditorOverlay.EndAnchorPoint(tb, tf, 14.0);
                // 锚点必须在末字符左缘**右侧一个格宽**（光标处）——旧 bug 恰好返回左缘
                Assert.Greater(anchor.X, zeroRect.X + 5.0,
                    "锚点=左缘+步进宽（旧 bug=rect.Right=左缘→前导空格盖住尾字符=粘着显示）");
                Assert.Less(anchor.X, zeroRect.X + 12.0, "且只前进一个字符格（Consolas 14≈7.7px）");
            }
            finally { win.Close(); }
        }

        [Test]
        public void EndAnchorPoint_TrailingSpace_SpaceCellCounted()
        {
            // 用户主诉形态：文本以空格结尾（…WHERE ），幽灵从空格后起画——旧 bug 把锚点放在
            // 空格左缘，空格格子被幽灵首字符占据=视觉吞掉空格
            SW.Window win;
            var tb = NewEditorInWindow("ab ", out win);
            try
            {
                var tf = new Typeface("Consolas");
                var anchor = SqlEditorOverlay.EndAnchorPoint(tb, tf, 14.0);
                var b0 = tb.GetRectFromCharacterIndex(0).X;   // 'a' 左缘=正文起点
                // "ab " 三个格子：锚点应越过 a、b 和空格三个格子（旧 bug 只到空格左缘=两格）
                Assert.Greater(anchor.X, b0 + 3 * 5.0, "锚点越过三个字符格（含空格格）——空格步进不被吞");
                Assert.Less(anchor.X, b0 + 3 * 7.0 + 6.0, "不超过三格+容差");
            }
            finally { win.Close(); }
        }

        [Test]
        public void EndAnchorPoint_NewlineTail_AtNewLineStart()
        {
            SW.Window win;
            var tb = NewEditorInWindow("a)\r\n", out win);
            try
            {
                var tf = new Typeface("Consolas");
                var anchor = SqlEditorOverlay.EndAnchorPoint(tb, tf, 14.0);
                var line0Top = tb.GetRectFromCharacterIndex(0).Y;
                Assert.Greater(anchor.Y, line0Top + 5.0, "换行结尾：锚点 Y 在新行（下一行）");
                var head = tb.GetRectFromCharacterIndex(0);
                Assert.AreEqual(head.X, anchor.X, 2.0, "X 在新行行首");
            }
            finally { win.Close(); }
        }
    }
}

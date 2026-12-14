using System;
using NUnit.Framework;
using SW = System.Windows;
using SWC = System.Windows.Controls;
using SWM = System.Windows.Media;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>视觉制表位几何（2026-11-08 用户裁定「\t 的距离长度=4 个空格那么长，而不是
    /// 替换」）：WPF TextBox 原生制表位写死 4em（≈7.27 空格），SqlEditorMetrics 给出唯一
    /// 视觉真源（4×空格步进）；覆盖层/命中/弹窗锚点全走它。真窗口才有布局矩形。</summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlEditorMetricsTests
    {
        private static SWC.TextBox NewEditor(string text, out SW.Window win)
        {
            var tb = new SWC.TextBox
            {
                Text = text,
                FontFamily = new SWM.FontFamily("Consolas"),
                FontSize = 12.5,
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = SW.TextWrapping.NoWrap,
                BorderThickness = new SW.Thickness(0),
                Padding = new SW.Thickness(8, 6, 8, 6),
            };
            win = new SW.Window
            {
                Content = tb,
                Width = 700,
                Height = 200,
                ShowInTaskbar = false,
                WindowStyle = SW.WindowStyle.None,
                WindowStartupLocation = SW.WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
            };
            win.Show();
            win.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(delegate { }));
            win.UpdateLayout();
            return tb;
        }

        [Test]
        public void TabWidth_IsFourSpaceAdvances_AndNarrowerThanNativeTabStop()
        {
            SW.Window win;
            var tb = NewEditor("SELECT 1", out win);
            try
            {
                var m = new SqlEditorMetrics(tb);
                Assert.Greater(m.SpaceAdvance, 3.0, "空格步进必须量得出");
                Assert.AreEqual(4 * m.SpaceAdvance, m.TabWidth, 0.05, "视觉 Tab=4×空格步进");
                Assert.AreEqual(4 * tb.FontSize, m.NativeTabWidth, 0.01, "原生制表位=4em（WPF 写死）");
                Assert.Less(m.TabWidth, m.NativeTabWidth,
                    "4 空格步进必须比原生 4em 窄（12.5 号：≈27.5 < 50）——用户要的就是这个效果");
            }
            finally { win.Close(); }
        }

        [Test]
        public void VisualX_Tab_AdvancesExactlyOneTabWidth()
        {
            SW.Window win;
            var tb = NewEditor("a\tb", out win);
            try
            {
                var m = new SqlEditorMetrics(tb);
                double x0 = m.VisualX(0), x1 = m.VisualX(1), x2 = m.VisualX(2), x3 = m.VisualX(3);
                Assert.Greater(x1 - x0, 1.0, "'a' 占一个字符格");
                Assert.AreEqual(m.TabWidth, x2 - x1, 0.5, "\tb' 之前恰好推进一个视觉 Tab 宽");
                Assert.Greater(x3 - x2, 1.0, "'b' 占一个字符格");
                double nativeB = tb.GetRectFromCharacterIndex(2).X;
                Assert.Greater(nativeB, x2 + 5.0,
                    "对照：原生布局把 \\t 后的 'b' 推到 4em 制表位（视觉口径必须更左）");
            }
            finally { win.Close(); }
        }

        [Test]
        public void HitTest_VisualCharCenters_MapToTheirOwnOffsets()
        {
            SW.Window win;
            var tb = NewEditor("\tab", out win);
            try
            {
                var m = new SqlEditorMetrics(tb);
                var ca = m.VisualCharBox(1);
                bool inA;
                int hitA = m.HitTest(new SW.Point(ca.Left + ca.Width / 2, ca.Top + ca.Height / 2), out inA);
                Assert.AreEqual(1, hitA, "'a' 的视觉格中心命中 1");
                Assert.IsTrue(inA);
                var cb = m.VisualCharBox(2);
                bool inB;
                int hitB = m.HitTest(new SW.Point(cb.Left + cb.Width / 2, cb.Top + cb.Height / 2), out inB);
                Assert.AreEqual(2, hitB, "'b' 的视觉格中心命中 2（原生同一屏幕点因 4em 制表位会落到 0/1）");
                Assert.IsTrue(inB);
                int nativeHit = tb.GetCharacterIndexFromPoint(
                    new SW.Point(cb.Left + cb.Width / 2, cb.Top + cb.Height / 2), false);
                Assert.Less(nativeHit, 2, "对照：原生命中在视觉 'b' 位置还在制表位内");
            }
            finally { win.Close(); }
        }

        [Test]
        public void HitTest_TextBeforeTab_RunCharsMapToThemselves()
        {
            SW.Window win;
            var tb = NewEditor("W\tbbbb", out win);
            try
            {
                var m = new SqlEditorMetrics(tb);
                double tabAdvance = tb.GetRectFromCharacterIndex(2).X - tb.GetRectFromCharacterIndex(1).X;
                Assert.Greater(tabAdvance, m.TabWidth + 5.0,
                    "前置文本时原生 \\t 推进到下一个 4em 停靠位（不是视觉宽，也不是固定 50）");
                for (int i = 2; i <= 5; i++)
                {
                    var cell = m.VisualCharBox(i);
                    bool inside;
                    int hit = m.HitTest(new SW.Point(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2), out inside);
                    Assert.AreEqual(i, hit, "\\t 之后第 " + i + " 格的视觉中心必须命中自身（旧 delta×制表符数映射会右偏）");
                    Assert.IsTrue(inside);
                }
            }
            finally { win.Close(); }
        }

        [Test]
        public void HitTest_SecondTabAfterText_RunCharsMapToThemselves()
        {
            SW.Window win;
            var tb = NewEditor("a\tb\tcc", out win);
            try
            {
                var m = new SqlEditorMetrics(tb);
                for (int i = 4; i <= 5; i++)
                {
                    var cell = m.VisualCharBox(i);
                    bool inside;
                    int hit = m.HitTest(new SW.Point(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2), out inside);
                    Assert.AreEqual(i, hit, "第二个 \\t 之后第 " + i + " 格同样命中自身");
                    Assert.IsTrue(inside);
                }
            }
            finally { win.Close(); }
        }

        [Test]
        public void HitTest_RightOfLineEnd_UsesThatLine_BelowTextUsesLastLine()
        {
            SW.Window win;
            var tb = NewEditor("W\tbbbb\r\n\tcc\r\ndddd", out win);
            try
            {
                var m = new SqlEditorMetrics(tb);
                int le1 = m.LineEnd(1);
                var line1 = m.VisualCaretRect(m.LineStart(1));
                var farRight = new SW.Point(tb.ActualWidth - 4, line1.Top + line1.Height / 2);
                Assert.AreEqual(-1, tb.GetCharacterIndexFromPoint(farRight, false),
                    "前提：行末右侧的原生命中返回 -1");
                bool inside;
                int hitRight = m.HitTest(farRight, out inside);
                Assert.AreEqual(le1, hitRight, "行末右侧应落在**该行**行尾，而不是第 0 行");
                Assert.IsFalse(inside, "行末右侧不是真实字符格");

                int len = tb.Text.Length;
                var last = m.VisualCaretRect(len - 1);
                var below = new SW.Point(60, last.Bottom + 24);
                Assert.AreEqual(-1, tb.GetCharacterIndexFromPoint(below, false),
                    "前提：文本区下方的原生命中返回 -1");
                int hitBelow = m.HitTest(below, out inside);
                Assert.AreEqual(len, hitBelow, "文本下方应落在**末行**行尾（拖选越过底部）");
            }
            finally { win.Close(); }
        }

        [Test]
        public void VisualCaretRect_AfterTab_AtVisualCaretX()
        {
            SW.Window win;
            var tb = NewEditor("\tSELECT", out win);
            try
            {
                var m = new SqlEditorMetrics(tb);
                var c0 = m.VisualCaretRect(0);
                var c1 = m.VisualCaretRect(1);
                var c2 = m.VisualCaretRect(2);
                Assert.AreEqual(m.TabWidth, c1.X - c0.X, 0.5, "越过 \\t 的光标在视觉 Tab 宽处");
                Assert.Less(c2.X - c1.X, m.TabWidth * 0.5, "'S' 只推进一个字符格");
                Assert.AreEqual(c0.Height, c1.Height, 0.01, "同一行行高一致");
                var nativeS = tb.GetRectFromCharacterIndex(1).X;
                Assert.Greater(nativeS, c1.X + 5.0, "对照：原生光标在 4em 制表位处");
            }
            finally { win.Close(); }
        }

        [Test]
        public void EndAnchorPoint_TabTail_UsesVisualTabWidth()
        {
            SW.Window win;
            var tb = NewEditor("\tW", out win);
            try
            {
                var tf = new SWM.Typeface("Consolas");
                var anchor = SqlEditorOverlay.EndAnchorPoint(tb, tf, 12.5);
                double lineStart = tb.GetRectFromCharacterIndex(0).X;
                double expected = lineStart + 4 * SqlEditorOverlay.CharAdvance(" ", tf, 12.5)
                    + SqlEditorOverlay.CharAdvance("W", tf, 12.5);
                Assert.AreEqual(expected, anchor.X, 1.0, "幽灵锚点=行首+视觉 Tab+尾字符步进");
                Assert.Less(anchor.X, tb.GetRectFromCharacterIndex(1).X + 0.01,
                    "视觉锚点在原生 4em 制表位之前");
            }
            finally { win.Close(); }
        }

        [Test]
        public void VisualRangeRect_TabLine_SpansVisualWidth()
        {
            SW.Window win;
            var tb = NewEditor("\tab", out win);
            try
            {
                var m = new SqlEditorMetrics(tb);
                var range = m.VisualRangeRect(0, 3);
                var a = m.VisualCharBox(1);
                var b = m.VisualCharBox(2);
                Assert.AreEqual(m.LineStartX(0), range.Left, 0.6, "整行从行首起");
                Assert.AreEqual(m.TabWidth + a.Width + b.Width, range.Width, 0.8,
                    "整行视觉宽=Tab+两字符（不含原生制表位空隙）");
            }
            finally { win.Close(); }
        }

        // ── 覆盖层自绘（字形/选区）指令级断言 ──

        private static void Walk(System.Windows.Media.Drawing d, Action<System.Windows.Media.Drawing> visit)
        {
            visit(d);
            var g = d as System.Windows.Media.DrawingGroup;
            if (g == null) return;
            foreach (var c in g.Children) Walk(c, visit);
        }

        private static System.Windows.Media.DrawingGroup RenderOverlay(SqlEditorOverlay overlay)
        {
            var dg = new System.Windows.Media.DrawingGroup();
            using (var g = dg.Open())
                typeof(SqlEditorOverlay).GetMethod("OnRender",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(overlay, new object[] { g });
            return dg;
        }

        [Test]
        public void Overlay_Composition_DrawsOnlyTailNotYetInDocument()
        {
            SW.Window win;
            var tb = NewEditor("SELECT n", out win);
            try
            {
                var overlay = new SqlEditorOverlay(tb);
                overlay.Measure(new SW.Size(700, 200));
                overlay.Arrange(new SW.Rect(0, 0, 700, 200));
                overlay.UpdateLayout();
                tb.CaretIndex = 7;                    // 组合起点：文档里已有上一次落盘的 "n"
                overlay.SetComposition(true, "ni");
                Assert.IsTrue(overlay.GuiTestComposing);
                RenderOverlay(overlay);
                var ft = new SWM.FormattedText("i", System.Globalization.CultureInfo.InvariantCulture,
                    SW.FlowDirection.LeftToRight, new SWM.Typeface("Consolas"), tb.FontSize,
                    SWM.Brushes.Black, SWM.VisualTreeHelper.GetDpi(tb).PixelsPerDip);
                Assert.AreEqual(ft.WidthIncludingTrailingWhitespace, overlay.GuiTestCompositionWidth, 1.0,
                    "只补画未落盘的尾段（否则会叠成 nni）");

                tb.Text = "SELECT ni";                // 全文已落盘：正文渲染负责，覆盖层不再画
                tb.CaretIndex = 9;
                RenderOverlay(overlay);
                Assert.AreEqual(0, overlay.GuiTestCompositionWidth, 0.01,
                    "组合串全文在文档里时不重复绘制");
                overlay.SetComposition(false);
                Assert.IsFalse(overlay.GuiTestComposing);
            }
            finally { win.Close(); }
        }

        [Test]
        public void Overlay_DrawsTabLineGlyphsAtVisualX_AndSelectionBlockAtVisualWidth()
        {
            SW.Window win;
            var tb = NewEditor("\tab", out win);
            try
            {
                var overlay = new SqlEditorOverlay(tb);
                overlay.Measure(new SW.Size(700, 200));
                overlay.Arrange(new SW.Rect(0, 0, 700, 200));
                overlay.UpdateLayout();
                tb.SelectionStart = 0;
                tb.SelectionLength = 3;
                var m = new SqlEditorMetrics(tb);
                double lineStart = tb.GetRectFromCharacterIndex(0).X;

                var dg = RenderOverlay(overlay);
                var glyphOrigins = new System.Collections.Generic.List<double>();
                var selRects = new System.Collections.Generic.List<SW.Rect>();
                Walk(dg, d =>
                {
                    var gr = d as System.Windows.Media.GlyphRunDrawing;
                    if (gr != null && gr.GlyphRun != null) glyphOrigins.Add(gr.GlyphRun.BaselineOrigin.X);
                    var gd = d as System.Windows.Media.GeometryDrawing;
                    if (gd != null && gd.Geometry != null && ReferenceEquals(gd.Brush, SqlTheme.SelectionBg))
                        selRects.Add(gd.Geometry.Bounds);
                });
                Assert.GreaterOrEqual(glyphOrigins.Count, 1, "覆盖层画出了行字形");
                double visualTabEnd = lineStart + m.TabWidth;
                Assert.AreEqual(visualTabEnd, glyphOrigins[0], 1.2,
                    "\\t 后的字形从视觉 Tab 宽处起画（原生 4em 会更右）");
                Assert.Less(glyphOrigins[0], lineStart + m.NativeTabWidth - 5.0,
                    "字形起点必须明显早于原生 4em 制表位");
                Assert.AreEqual(1, selRects.Count, "选区块=1 个矩形");
                Assert.AreEqual(lineStart, selRects[0].Left, 1.0, "选区从行首开始");
                Assert.AreEqual(m.VisualWidth(0, 3), selRects[0].Width, 1.5,
                    "选区宽=视觉 Tab+两字符（自绘口径，不是原生布局宽）");
            }
            finally { win.Close(); }
        }
    }
}

using System;
using System.Text;
using NUnit.Framework;
using WinAgent.UI.Terminal;

namespace WinAgent.Tests
{
    /// <summary>
    /// Win7 回退终端渲染器（ConsoleFrame → VT）：抓屏快照翻译成 VtScreen 能吃的 ANSI 流。
    /// 这里全是纯函数级用例，不启进程。
    /// </summary>
    [TestFixture]
    public class TerminalConsoleRendererTests
    {
        private static ConsoleFrame Frame(int cols, int rows, string[] lines, int cursorRow = 0)
        {
            var cells = new ConsoleCell[cols * rows];
            for (int y = 0; y < rows; y++)
            {
                string line = lines != null && y < lines.Length ? lines[y] : null;
                for (int x = 0; x < cols; x++)
                {
                    cells[y * cols + x] = new ConsoleCell
                    {
                        Ch = (ushort)(line != null && x < line.Length ? line[x] : ' '),
                        Attr = 0x0007,
                    };
                }
            }
            return new ConsoleFrame
            {
                Cols = cols,
                Rows = rows,
                Cells = cells,
                DefaultAttr = 0x0007,
                CursorVisible = true,
                CursorX = 0,
                CursorY = Math.Min(cursorRow, rows - 1),
            };
        }

        private static string ViewText(VtScreen s, int viewRow)
        {
            var seg = s.GetViewLine(viewRow);
            return CellsToText(seg);
        }

        private static string CellsToText(ArraySegment<TermCell> seg)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < seg.Count; i++)
            {
                var c = seg.Array[seg.Offset + i];
                if (c.IsWideTail) continue;
                if (c.Code == 0) sb.Append(' ');
                else if (c.Code < 0x10000) sb.Append((char)c.Code);
                else sb.Append(char.ConvertFromUtf32(c.Code));
            }
            return sb.ToString().TrimEnd();
        }

        private static string AbsText(VtScreen s, int abs)
        {
            return CellsToText(s.GetLineByAbs(abs));
        }

        [Test]
        public void FirstFrame_PaintsTextAndHidesBlankBackground()
        {
            var r = new ConsolePtyRenderer();
            var res = r.Render(Frame(20, 4, new[] { "PS C:\\>", "hello" }, 1), 4);

            var scr = new VtScreen(20, 4);
            scr.Process(res.Vt);

            Assert.AreEqual("PS C:\\>", ViewText(scr, 0));
            Assert.AreEqual("hello", ViewText(scr, 1));
            Assert.AreEqual(1, scr.CursorY, "光标应落在控制台给的窗口内位置");
        }

        [Test]
        public void ScrollDelta_MovesScrolledRowsIntoScrollback()
        {
            var r = new ConsolePtyRenderer();
            var a = Frame(20, 4, new[] { "L1", "L2", "L3", "L4" }, 3);
            var b = Frame(20, 4, new[] { "L3", "L4", "L5", "L6" }, 3);
            b.ScrollDelta = 2;
            b.ExtraHistory = new System.Collections.Generic.List<ConsoleCell[]>
            {
                Row(20, "L1"), Row(20, "L2"),
            };

            var scr = new VtScreen(20, 4);
            scr.Process(r.Render(a, 4).Vt);
            var res = r.Render(b, 4);
            scr.Process(res.Vt);
            scr.AppendScrollbackLines(res.History);

            Assert.AreEqual(2, scr.ScrollbackCount);
            Assert.AreEqual("L1", AbsText(scr, 0));
            Assert.AreEqual("L2", AbsText(scr, 1));
            Assert.AreEqual("L3", ViewText(scr, 0));
            Assert.AreEqual("L6", ViewText(scr, 3));
        }

        [Test]
        public void BurstScroll_RestoresEveryRowScrolledBetweenPolls()
        {
            // 一屏 5 行，两条命令之间一口气滚 4 行（delta < 窗口高度也不行丢）
            var r = new ConsolePtyRenderer();
            var a = Frame(10, 5, new[] { "P1", "a1", "a2", "a3", "a4" }, 4);
            var b = Frame(10, 5, new[] { "a2", "a3", "a4", "a5", "P2" }, 4);
            b.ScrollDelta = 4;
            b.ExtraHistory = new System.Collections.Generic.List<ConsoleCell[]>
            {
                Row(10, "P1"), Row(10, "a1"), Row(10, "a2"), Row(10, "a3"),
            };

            var scr = new VtScreen(10, 5);
            scr.Process(r.Render(a, 5).Vt);
            var res = r.Render(b, 5);
            scr.Process(res.Vt);
            scr.AppendScrollbackLines(res.History);

            Assert.AreEqual(4, scr.ScrollbackCount);
            Assert.AreEqual("P1", AbsText(scr, 0));
            Assert.AreEqual("a3", AbsText(scr, 3));
            Assert.AreEqual("a2", ViewText(scr, 0));
            Assert.AreEqual("P2", ViewText(scr, 4));
        }

        [Test]
        public void WindowTopFrozen_ShiftDetectedFromPreviousScreen()
        {
            // 缓冲区写满后 conhost 原地滚（窗口顶不动）：上一帧顶行就是滚出的历史
            var r = new ConsolePtyRenderer();
            var a = Frame(10, 4, new[] { "L1", "L2", "L3", "L4" }, 3);
            var b = Frame(10, 4, new[] { "L2", "L3", "L4", "L5" }, 3);
            b.ScrollDelta = 0;

            var scr = new VtScreen(10, 4);
            scr.Process(r.Render(a, 4).Vt);
            var res = r.Render(b, 4);
            scr.Process(res.Vt);
            scr.AppendScrollbackLines(res.History);

            Assert.AreEqual(1, scr.ScrollbackCount);
            Assert.AreEqual("L1", AbsText(scr, 0));
            Assert.AreEqual("L5", ViewText(scr, 3));
        }

        [Test]
        public void ScreenReset_PushesPreviousScreenBeforeRepaint()
        {
            var r = new ConsolePtyRenderer();
            var scr = new VtScreen(20, 4);
            scr.Process(r.Render(Frame(20, 4, new[] { "old1", "old2" }, 1), 4).Vt);

            var reset = Frame(20, 4, new[] { "new1" }, 0);
            reset.Reset = ConsoleFrameReset.ScreenReset;
            var vt = r.Render(reset, 4).Vt;
            scr.Process(vt);

            Assert.IsTrue(scr.ScrollbackCount >= 2, "cls/切缓冲前屏面应进回看");
            Assert.AreEqual("old1", AbsText(scr, 0));
            Assert.AreEqual("new1", ViewText(scr, 0));
        }

        [Test]
        public void Resize_RepaintsWithoutClearingScrollback()
        {
            var r = new ConsolePtyRenderer();
            var scr = new VtScreen(20, 4);
            var a = Frame(20, 4, new[] { "L1", "L2", "L3", "L4" }, 3);
            var b = Frame(20, 4, new[] { "L3", "L4", "L5", "L6" }, 3);
            b.ScrollDelta = 2;
            b.ExtraHistory = new System.Collections.Generic.List<ConsoleCell[]> { Row(20, "L1"), Row(20, "L2") };
            scr.Process(r.Render(a, 4).Vt);
            var rb = r.Render(b, 4);
            scr.Process(rb.Vt);
            scr.AppendScrollbackLines(rb.History);
            Assert.AreEqual(2, scr.ScrollbackCount);

            var resized = Frame(20, 4, new[] { "R1", "R2" }, 1);
            resized.Reset = ConsoleFrameReset.Resize;
            var vt = r.Render(resized, 4).Vt;

            Assert.IsFalse(vt.Contains("\u001b[2J"), "尺寸变化整屏重绘不能发 2J（VtScreen 会把屏面推回看 → 重复历史）");
            scr.Process(vt);
            Assert.AreEqual(2, scr.ScrollbackCount, "重绘不应改变回看");
            Assert.AreEqual("R1", ViewText(scr, 0));
            Assert.AreEqual("", ViewText(scr, 3));
        }

        [Test]
        public void CjkCells_RenderOnceWithWideTail()
        {
            var r = new ConsolePtyRenderer();
            var f = Frame(10, 1, new[] { "" });
            // 控制台双宽字符：前导格/尾格都带同一个字，靠 LEADING/TRAILING 标志区分
            f.Cells[0] = new ConsoleCell { Ch = 0x4E2D, Attr = 0x0107 };
            f.Cells[1] = new ConsoleCell { Ch = 0x4E2D, Attr = 0x0207 };
            f.Cells[2] = new ConsoleCell { Ch = 0x6587, Attr = 0x0107 };
            f.Cells[3] = new ConsoleCell { Ch = 0x6587, Attr = 0x0207 };

            var vt = r.Render(f, 1).Vt;
            Assert.AreEqual(1, CountOf(vt, "中"), "尾格不能把汉字再画一遍");
            Assert.AreEqual(1, CountOf(vt, "文"));

            var scr = new VtScreen(10, 1);
            scr.Process(vt);
            Assert.AreEqual("中文", ViewText(scr, 0));
            Assert.IsTrue(scr.GetViewLine(0).Array[0].IsWideLead);
            Assert.IsTrue(scr.GetViewLine(0).Array[1].IsWideTail);
        }

        [Test]
        public void Colors_MapConsoleIndexToAnsiAndKeepThemeDefault()
        {
            var r = new ConsolePtyRenderer();
            var f = Frame(10, 1, new[] { "" });
            f.Cells[0] = new ConsoleCell { Ch = 'R', Attr = 0x0004 };   // 控制台红(4)
            f.Cells[1] = new ConsoleCell { Ch = 'N', Attr = 0x0007 };   // 默认灰
            var vt = r.Render(f, 1).Vt;

            var scr = new VtScreen(10, 1);
            scr.Process(vt);
            Assert.AreEqual(1, scr.GetViewLine(0).Array[0].Fg, "控制台 4 号红 → ANSI 红(索引 1)");
            Assert.AreEqual(TermColor.Default, scr.GetViewLine(0).Array[1].Fg, "与默认属性相同的分量应落主题默认色");
        }

        [Test]
        public void DetectShift_FindsScrollWhenWindowTopStaysPut()
        {
            var prev = Frame(20, 4, new[] { "L1", "L2", "L3", "L4" }, 3);
            var cur = Frame(20, 4, new[] { "L2", "L3", "L4", "L5" }, 3);
            Assert.AreEqual(1, ConsolePtyRenderer.DetectShift(prev, cur));
            Assert.AreEqual(0, ConsolePtyRenderer.DetectShift(prev, prev));
        }

        [Test]
        public void Factory_ForceLegacyHonoursEnvironment()
        {
            string old = Environment.GetEnvironmentVariable("WINAGENT_TERM_LEGACY");
            try
            {
                Environment.SetEnvironmentVariable("WINAGENT_TERM_LEGACY", "1");
                Assert.IsTrue(TerminalSessionFactory.ForceLegacy);
                Assert.IsFalse(TerminalSessionFactory.UseConPty);
                using (var s = TerminalSessionFactory.Create(80, 24))
                    Assert.IsTrue(s.IsLegacyConsole);
            }
            finally
            {
                Environment.SetEnvironmentVariable("WINAGENT_TERM_LEGACY", old);
            }
        }

        [Test]
        public void Factory_ForceWinptySelectsWinptyBackend()
        {
            string old = Environment.GetEnvironmentVariable("WINAGENT_TERM_BACKEND");
            try
            {
                Environment.SetEnvironmentVariable("WINAGENT_TERM_BACKEND", "winpty");
                Assert.IsTrue(TerminalSessionFactory.ForceWinpty);
                Assert.IsFalse(TerminalSessionFactory.ForceLegacy);
                Assert.IsFalse(TerminalSessionFactory.UseConPty);
                using (var s = TerminalSessionFactory.Create(80, 24))
                {
                    Assert.IsInstanceOf<WinptySession>(s);
                    Assert.IsTrue(s.IsLegacyConsole);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("WINAGENT_TERM_BACKEND", old);
            }
        }

        [Test]
        public void Factory_SimulateWin7PicksWinptyWhenAvailable()
        {
            string old = Environment.GetEnvironmentVariable("WINAGENT_TERM_BACKEND");
            try
            {
                Environment.SetEnvironmentVariable("WINAGENT_TERM_BACKEND", "win7");
                Assert.IsTrue(TerminalSessionFactory.SimulateWin7);
                Assert.IsFalse(TerminalSessionFactory.UseConPty);
                using (var s = TerminalSessionFactory.Create(80, 24))
                {
                    if (WinptySession.IsAvailable) Assert.IsInstanceOf<WinptySession>(s);
                    else Assert.IsInstanceOf<ConsolePtySession>(s);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("WINAGENT_TERM_BACKEND", old);
            }
        }

        [Test]
        public void Factory_BackendConsoleWinsOverLegacyFlag()
        {
            string oldBackend = Environment.GetEnvironmentVariable("WINAGENT_TERM_BACKEND");
            string oldLegacy = Environment.GetEnvironmentVariable("WINAGENT_TERM_LEGACY");
            try
            {
                Environment.SetEnvironmentVariable("WINAGENT_TERM_BACKEND", "console");
                Environment.SetEnvironmentVariable("WINAGENT_TERM_LEGACY", null);
                using (var s = TerminalSessionFactory.Create(80, 24))
                    Assert.IsInstanceOf<ConsolePtySession>(s);
            }
            finally
            {
                Environment.SetEnvironmentVariable("WINAGENT_TERM_BACKEND", oldBackend);
                Environment.SetEnvironmentVariable("WINAGENT_TERM_LEGACY", oldLegacy);
            }
        }

        private static ConsoleCell[] Row(int cols, string text)
        {
            var row = new ConsoleCell[cols];
            for (int x = 0; x < cols; x++)
                row[x] = new ConsoleCell { Ch = (ushort)(x < text.Length ? text[x] : ' '), Attr = 0x0007 };
            return row;
        }

        private static int CountOf(string haystack, string needle)
        {
            int n = 0, i = 0;
            while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
            return n;
        }
    }
}

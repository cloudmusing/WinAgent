using NUnit.Framework;
using WinAgent.UI.Terminal;

namespace WinAgent.Tests
{
    /// <summary>VtScreen（VT 解析 + 屏幕模型）单测：覆盖右栏终端正确性关键路径。</summary>
    [TestFixture]
    public class TerminalVtScreenTests
    {
        private static VtScreen Sc(int cols = 20, int rows = 5)
        {
            return new VtScreen(cols, rows);
        }

        private static string RowText(VtScreen s, int row)
        {
            return LineText(s.GetLineByAbs(row));
        }

        private static string RowView(VtScreen s, int row)
        {
            return LineText(s.GetViewLine(row));
        }

        private static string LineText(System.ArraySegment<TermCell> seg)
        {
            var sb = new System.Text.StringBuilder();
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

        [Test]
        public void PlainText_WritesToGrid()
        {
            var s = Sc();
            s.Process("hello");
            Assert.AreEqual("hello", RowText(s, 0));
            Assert.AreEqual(5, s.CursorX);
        }

        [Test]
        public void CarriageReturnAndLineFeed_MoveCursor()
        {
            var s = Sc();
            s.Process("ab\r\ncd");
            Assert.AreEqual("ab", RowText(s, 0));
            Assert.AreEqual("cd", RowText(s, 1));
            Assert.AreEqual(1, s.CursorY);
            Assert.AreEqual(2, s.CursorX);
        }

        [Test]
        public void Sgr_BasicAnd256AndRgb()
        {
            var s = Sc();
            s.Process("\x1b[31mR\x1b[0m\x1b[38;5;208mO\x1b[38;2;10;20;30mT");
            Assert.AreEqual(1, s.CellAtView(0, 0).Fg);          // 红 = 1
            Assert.AreEqual(208, s.CellAtView(0, 1).Fg);        // 256 色
            Assert.AreEqual(TermColor.Rgb(10, 20, 30), s.CellAtView(0, 2).Fg);
        }

        [Test]
        public void Sgr_BackgroundAndInverse()
        {
            var s = Sc();
            s.Process("\x1b[44m\x1b[7mX");
            var c = s.CellAtView(0, 0);
            Assert.AreEqual(4, c.Bg);
            Assert.IsTrue((c.Attr & TermAttr.Inverse) != 0);
        }

        [Test]
        public void CursorPosition_PositionsOutput()
        {
            var s = Sc();
            s.Process("\x1b[3;5HX");
            Assert.AreEqual(5, s.CursorX);
            Assert.AreEqual(2, s.CursorY);
            Assert.AreEqual('X', (char)s.CellAtView(2, 4).Code);
        }

        [Test]
        public void EraseInLine_ClearsToEnd()
        {
            var s = Sc();
            s.Process("abcdef\x1b[1;4H\x1b[0K");
            Assert.AreEqual("abc", RowText(s, 0));
        }

        [Test]
        public void EraseInDisplay_All_ClearsScreen()
        {
            var s = Sc();
            s.Process("abc\r\ndef\x1b[2J");
            // 2026-10-21 起 2J 清屏前屏面入史（用户裁定：应显示多屏）——断言改视口行；内容去回看找
            Assert.AreEqual("", RowView(s, 0));
            Assert.AreEqual("", RowView(s, 1));
            StringAssert.Contains("abc", ScrollbackText(s));
        }

        [Test]
        public void WideChars_OccupyTwoCells()
        {
            var s = Sc();
            s.Process("中A");
            var lead = s.CellAtView(0, 0);
            Assert.IsTrue(lead.IsWideLead);
            Assert.IsTrue(s.CellAtView(0, 1).IsWideTail);
            Assert.AreEqual('A', (char)s.CellAtView(0, 2).Code);
            Assert.AreEqual(3, s.CursorX);
        }

        [Test]
        public void AutoWrap_MovesToNextLine()
        {
            var s = Sc(cols: 4, rows: 4);
            s.Process("abcde");
            Assert.AreEqual("abcd", RowText(s, 0));
            Assert.AreEqual("e", RowText(s, 1));
        }

        [Test]
        public void Scrollback_AccumulatesOnScrollUp()
        {
            var s = Sc(cols: 10, rows: 3);
            s.Process("l1\r\nl2\r\nl3\r\nl4\r\nl5");
            Assert.AreEqual("l5", RowText(s, 4));              // 网格最后一行
            Assert.AreEqual(2, s.ScrollbackCount);             // l1,l2 滚入回看
            Assert.AreEqual("l1", RowText(s, 0));
            Assert.AreEqual(5, s.TotalLines);
        }

        [Test]
        public void ScrollRegion_KeepsTopLinesFixed()
        {
            var s = Sc(cols: 10, rows: 5);
            s.Process("top\r\n\x1b[2;4r");                     // 滚动区 = 行2..4
            s.Process("\x1b[4;1H\r\n\r\n\r\n");                // 区内滚动
            Assert.AreEqual("top", RowText(s, 0));             // 区外顶行不动
            Assert.AreEqual(0, s.ScrollbackCount);             // 区外未进回看
        }

        [Test]
        public void AltScreen_SwitchesAndRestores()
        {
            var s = Sc();
            s.Process("main");
            s.Process("\x1b[?1049h\x1b[2Jalt");
            Assert.IsTrue(s.IsAltScreen);
            Assert.AreEqual("alt", RowText(s, 0));
            s.Process("\x1b[?1049l");
            Assert.IsFalse(s.IsAltScreen);
            Assert.AreEqual("main", RowText(s, 0));            // 主屏内容完好
        }

        [Test]
        public void CursorVisibility_And_AppKeys_And_BracketedPaste()
        {
            var s = Sc();
            s.Process("\x1b[?25l\x1b[?1h\x1b[?2004h");
            Assert.IsFalse(s.CursorVisible);
            Assert.IsTrue(s.ApplicationCursorKeys);
            Assert.IsTrue(s.BracketedPaste);
            s.Process("\x1b[?25h");
            Assert.IsTrue(s.CursorVisible);
        }

        [Test]
        public void Csi_SplitAcrossChunks_IsBuffered()
        {
            var s = Sc();
            s.Process("\x1b[3");
            s.Process("1m");
            s.Process("X");
            Assert.AreEqual(1, s.CellAtView(0, 0).Fg);
            Assert.AreEqual('X', (char)s.CellAtView(0, 0).Code);
        }

        [Test]
        public void Osc_SetsTitle_AndIsNotPrinted()
        {
            var s = Sc();
            string title = null;
            s.TitleChanged += () => title = s.Title;
            s.Process("\x1b]0;my-title\u0007A");
            Assert.AreEqual("my-title", title);
            Assert.AreEqual('A', (char)s.CellAtView(0, 0).Code);
        }

        [Test]
        public void Dsr_RespondsWithCursorPosition()
        {
            var s = Sc();
            string resp = null;
            s.Response += r => resp = r;
            s.Process("\x1b[2;3H\x1b[6n");
            Assert.AreEqual("\x1b[2;3R", resp);
        }

        [Test]
        public void InsertAndDeleteChars_ShiftLine()
        {
            var s = Sc();
            s.Process("abcdef\x1b[1;3H\x1b[2P");   // 光标第3列删2字符
            Assert.AreEqual("abef", RowText(s, 0));
            s.Process("\x1b[1;3H\x1b[2@");         // 再插入2空
            Assert.AreEqual("ab  ef", RowText(s, 0));
        }

        [Test]
        public void Resize_PreservesContentAndClamps()
        {
            var s = Sc(cols: 10, rows: 4);
            s.Process("abc");
            s.Resize(5, 4);
            Assert.AreEqual(5, s.Cols);
            Assert.AreEqual("abc", RowText(s, 0));
        }

        // ── 宽度自适应重排（reflow，2026-10-19）─────────────────────────────

        [Test]
        public void Resize_Widen_ReflowsSoftWrappedLine()
        {
            // 40 字符在 10 列下折成 4 行（软换行），加宽到 40 应重排回单行
            var s = Sc(cols: 10, rows: 6);
            s.Process("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcd");
            Assert.AreEqual("ABCDEFGHIJ", RowText(s, 0));

            s.Resize(40, 6);
            Assert.AreEqual("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcd", RowText(s, 0));
            Assert.AreEqual("", RowText(s, 1));   // 旧折行残留应被清掉
        }

        [Test]
        public void Resize_Narrow_DoesNotLoseText()
        {
            // 关键回归：旧实现按列裁剪，变窄会丢内容；重排后内容必须完整保留
            var s = Sc(cols: 20, rows: 8);
            s.Process("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcdefghij");
            s.Resize(10, 8);

            var all = string.Empty;
            for (int r = 0; r < s.Rows; r++) all += RowText(s, r);
            Assert.AreEqual("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcdefghij", all);
        }

        [Test]
        public void Resize_KeepsHardLineBreaksSeparate()
        {
            // 硬回车断开的行不得被拼接到一起
            var s = Sc(cols: 10, rows: 6);
            s.Process("aaa\r\nbbb\r\nccc");
            s.Resize(20, 6);
            Assert.AreEqual("aaa", RowText(s, 0));
            Assert.AreEqual("bbb", RowText(s, 1));
            Assert.AreEqual("ccc", RowText(s, 2));
        }

        [Test]
        public void Resize_NarrowingClipsHardLine_InsteadOfSplittingIt()
        {
            // 回归（用户实测否决：只是挤压最后一列）：表格的一条记录是硬行，
            // 变窄后不得拆成几段碎行，否则最后一列被切成碎片、整张表失去对齐。
            var s = Sc(cols: 60, rows: 10);
            s.Process("aaaa bbbb cccc dddd eeee ffff gggg hhhh iiii jjjj kkkk\r\n");
            s.Resize(30, 10);

            Assert.AreEqual("aaaa bbbb cccc dddd eeee ffff", RowText(s, 0), "硬行变窄应裁右端、保持单行");
            Assert.AreEqual("", RowText(s, 1), "不得产生续行碎行");
        }

        [Test]
        public void Resize_NarrowingTable_KeepsRowCountAndAlignment()
        {
            // 表头 + 3 条记录：变窄后仍是 4 行，列起点一致（对齐不塌、不翻倍）
            var s = Sc(cols: 70, rows: 12);
            s.Process("Modified    Size    Name\r\n");
            s.Process("10-19 19:00  2.2 M   WinAgent.exe\r\n");
            s.Process("10-19 18:59  4.0 K   app.config\r\n");
            s.Process("10-19 18:00  <DIR>   plugins\r\n");

            s.Resize(34, 12);

            Assert.AreEqual("Modified    Size    Name", RowText(s, 0));
            const string line1 = "10-19 19:00  2.2 M   WinAgent.exe";
            Assert.AreEqual(line1.Length > 34 ? line1.Substring(0, 34) : line1, RowText(s, 1));
            Assert.AreEqual("", RowText(s, 4), "记录条数不应翻倍（无碎行）");
        }

        [Test]
        public void Resize_ReflowsScrollbackToo()
        {
            // 滚出视口的行也要按新宽度重排（conhost 不会重发回看）
            var s = Sc(cols: 10, rows: 2);
            s.Process("first-long-line-here\r\nx\r\ny");
            int sb = s.ScrollbackCount;
            Assert.IsTrue(sb >= 1);

            s.Resize(30, 2);
            Assert.AreEqual("first-long-line-here", RowText(s, 0));
        }

        // ── 高度变化（2026-10-20「上部空行」回归）────────────────────────────
        // conhost 在 pty 变矮时**不会**把内容上滚（视口裁短，内容仍贴顶）。
        // 旧实现无条件 newSb = total - rows → 内容被整体推进回看、屏上全空，
        // 而 conhost 只发增量重绘 → 两边永久失步，用户看到「上部整片空行、输出挤在底部」。

        [Test]
        public void Resize_Shorter_KeepsContentAtTop()
        {
            var s = Sc(cols: 20, rows: 10);
            s.Process("l1\r\nl2\r\nl3");

            s.Resize(20, 6);

            Assert.AreEqual(0, s.ScrollbackCount, "内容不足一屏时不该滚进回看");
            Assert.AreEqual("l1", RowText(s, 0), "第一行必须还在第 0 行（不得出现顶部空行）");
            Assert.AreEqual("l2", RowText(s, 1));
            Assert.AreEqual("l3", RowText(s, 2));
            Assert.AreEqual("", RowText(s, 3));
        }

        [Test]
        public void Resize_Shorter_ContentOverflow_ShowsTail()
        {
            // 内容真超一屏 → 只把超出的部分推进回看，末尾几行留在屏上
            var s = Sc(cols: 20, rows: 10);
            s.Process("r1\r\nr2\r\nr3\r\nr4\r\nr5\r\nr6\r\nr7\r\nr8");

            s.Resize(20, 5);

            Assert.AreEqual(3, s.ScrollbackCount);
            Assert.AreEqual("r4", RowText(s, 3));
            Assert.AreEqual("r8", RowText(s, 7));
            Assert.AreEqual(8, s.TotalLines);
        }

        [Test]
        public void Resize_Taller_DoesNotInventBlankTop()
        {
            var s = Sc(cols: 20, rows: 4);
            s.Process("a\r\nb");
            s.Resize(20, 10);
            Assert.AreEqual(0, s.ScrollbackCount);
            Assert.AreEqual("a", RowText(s, 0));
            Assert.AreEqual("b", RowText(s, 1));
        }

        [Test]
        public void Resize_PreservesWideCharsIntact()
        {
            // 双宽字符不得被列边界切断
            var s = Sc(cols: 6, rows: 4);
            s.Process("あいうえお");   // 每个 2 列，共 10 列 → 折行
            s.Resize(8, 4);
            var line0 = s.GetLineByAbs(0);
            for (int x = 0; x < line0.Count; x++)
            {
                var c = line0.Array[line0.Offset + x];
                if (c.IsWideLead)
                    Assert.IsTrue(x + 1 < line0.Count && line0.Array[line0.Offset + x + 1].IsWideTail,
                        "双宽前导字符在列 " + x + " 处被切断");
            }
        }

        [Test]
        public void GetText_SoftWrappedRows_JoinWithoutNewline()
        {
            // 终端复制（2026-10-20）：自动折行的续行不能凭空断句，否则复制的长路径/长命令被拆行。
            var s = Sc(cols: 10, rows: 5);
            s.Process(new string('a', 25) + "\r\n");
            Assert.IsTrue(s.IsWrappedRow(0), "第 0 行应标记为软换行");
            Assert.IsFalse(s.IsWrappedRow(2), "末行不应标记软换行");
            Assert.AreEqual(new string('a', 25), s.GetText(0, 0, 2, 10));
        }

        [Test]
        public void ScrollbackTrimmed_FiresAndKeepsAbsoluteRowsConsistent()
        {
            // 回看超上限被丢弃 → 通知渲染层（选区绝对行坐标要左移）
            var s = Sc(cols: 10, rows: 2);
            s.ScrollbackLimit = 5;
            int trimmed = 0;
            s.ScrollbackTrimmed += n => trimmed += n;
            for (int i = 0; i < 12; i++) s.Process("l" + i + "\r\n");
            Assert.Greater(trimmed, 0, "超出上限应触发 ScrollbackTrimmed");
            Assert.AreEqual(5, s.ScrollbackCount, "回看行数应被钳到上限");
        }

        [Test]
        public void GetText_ExtractsSelection()
        {
            var s = Sc();
            s.Process("line1\r\nline2");
            Assert.AreEqual("line1\r\nline2", s.GetText(0, 0, 1, s.Cols));
            Assert.AreEqual("lin", s.GetText(0, 0, 0, 3));        }

        [Test]
        public void ScrollView_DoesNotDisturbLiveGrid()
        {
            var s = Sc(cols: 10, rows: 2);
            s.Process("a\r\nb\r\nc\r\nd");
            int sb = s.ScrollbackCount;
            Assert.IsTrue(sb >= 2);
            s.ScrollBy(sb);
            Assert.AreEqual(sb, s.ViewOffset);
            Assert.AreEqual("a", RowView(s, 0));     // 视口顶部 = 最旧回看行
            s.ScrollBy(-1000);
            Assert.AreEqual(0, s.ViewOffset);
            Assert.AreEqual("c", RowView(s, 0));
        }

        [Test]
        public void ConPty_IsSupported_OnWindows10Plus()
        {
            // 不能用 Environment.OSVersion 判版本（无 Win10 manifest 的进程会谎报 6.2）；
            // 本机为 Win10 19045，导出表探测应为 true。
            Assert.IsTrue(ConPtySession.IsSupported, "本机 kernel32 应导出 CreatePseudoConsole");
        }

        [Test]
        public void AltScreen_FillAndRead_UsesAltBuffer()
        {
            // 回归：GetLineByAbs 曾硬编码 _grid，备用屏（vim/less/htop）读错缓冲区
            var s = Sc(cols: 10, rows: 3);
            s.Process("main");
            s.Process("\x1b[?1049h\x1b[2J\x1b[Halt-content");
            Assert.AreEqual("alt-conten", RowText(s, 0).Substring(0, 10));
            s.Process("\x1b[?1049l");
            Assert.AreEqual("main", RowText(s, 0));   // 退回主屏后内容完好
        }

        [Test]
        public void PrimaryScreen_Unchanged_WhileInAltScreen()
        {
            var s = Sc(cols: 10, rows: 3);
            s.Process("keep-me");
            s.Process("\x1b[?1049h\x1b[2J");
            s.Process("\x1b[?1049l");
            Assert.AreEqual("keep-me", RowText(s, 0));
        }

        [Test]
        public void Scrollback_NotFedByAltScreen()
        {
            var s = Sc(cols: 8, rows: 2);
            s.Process("a\r\nb\r\nc");       // 主屏产生回看
            int before = s.ScrollbackCount;
            s.Process("\x1b[?1049halta\r\naltb\r\naltc\r\naltd");
            Assert.AreEqual(before, s.ScrollbackCount, "备用屏滚动不应进回看");
        }

        [Test]
        public void DeleteAndInsertLines_RespectScrollRegion()
        {
            var s = Sc(cols: 8, rows: 4);
            s.Process("r0\r\nr1\r\nr2\r\nr3");
            s.Process("\x1b[2;3r\x1b[2;1H\x1b[L");   // 区内第2行插入空行
            Assert.AreEqual("r0", RowText(s, 0));
            Assert.AreEqual("", RowText(s, 1));       // 插入的空行
            Assert.AreEqual("r1", RowText(s, 2));
            Assert.AreEqual("r3", RowText(s, 3));
        }

        [Test]
        public void Tab_AdvancesToNextStop()
        {
            var s = Sc(cols: 20, rows: 2);
            s.Process("a\tb");
            Assert.AreEqual('b', (char)s.CellAtView(0, 8).Code);
        }

        [Test]
        public void Backspace_MovesCursorLeft()
        {
            var s = Sc();
            s.Process("abc\x08X");            Assert.AreEqual("abX", RowText(s, 0));
        }

        // ── 整屏走查擦除快照（2026-10-21 用户：滚轮回看应看到「PS …> git lg」等之前内容）──
        // conhost 在 less 崩溃退出等场景发 ESC[H + 逐行 ESC[K+CRLF 把整屏原地擦掉——
        // 命令行被销毁从未进回看。快照机制应在整屏走查完成时把屏面存入回看。

        private static string ScrollbackText(VtScreen s)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < s.ScrollbackCount; i++)
            {
                sb.AppendLine(LineText(s.GetLineByAbs(i)).TrimEnd());
            }
            return sb.ToString();
        }

        [Test]
        public void ClearWalk_FullscreenErase_PushesSnapshotIntoScrollback()
        {
            var s = Sc(30, 5);
            s.Process("PS D:\\proj> git lg\r\n");     // 命令行回声（CRLF 后贴底行）
            s.Process("\x1b[H");                       // conhost 整屏重擦除走查开始
            for (int i = 0; i < 6; i++) s.Process("\x1b[K\r\n");   // 逐行擦满+补滚
            s.Process("output line 1\r\n");           // 新内容开始
            var sbt = ScrollbackText(s);
            StringAssert.Contains("git lg", sbt, "scrollback=[" + sbt.Replace("\r", "\\r").Replace("\n", "\\n") + "]");   // 被擦掉的命令行应在回看里
        }

        [Test]
        public void ClearWalk_PartialErase_DiscardsSnapshot()
        {
            var s = Sc(30, 5);
            s.Process("PS D:\\proj> git lg\r\n");
            s.Process("\x1b[H\x1b[K\r\nvim redraws now");   // 归位后只擦一行就写文本（vim/htop 重绘）
            StringAssert.DoesNotContain("git lg", ScrollbackText(s));
        }

        [Test]
        public void Scrollback_BlankRunCollapsesToOne()
        {
            var s = Sc(20, 3);
            s.Process("a\r\n");
            for (int i = 0; i < 8; i++) s.Process("\r\n");   // 8 个空行滚过
            s.Process("b\r\n");
            var sbt = ScrollbackText(s);
            StringAssert.Contains("a", sbt);
            int blanks = 0, maxRun = 0;
            foreach (var ln in sbt.Split(new[] { '\n' }, System.StringSplitOptions.RemoveEmptyEntries))   // 结尾空元素不算行
            {
                blanks = ln.TrimEnd('\r').Trim().Length == 0 ? blanks + 1 : 0;
                if (blanks > maxRun) maxRun = blanks;
            }
            Assert.LessOrEqual(maxRun, 1, "连续空行应折叠为一行");
        }

        [Test]
        public void EraseDisplay3_KeepsScrollback()
        {
            var s = Sc(20, 3);
            s.Process("hello\r\nworld\r\nmore\r\n");   // 旧内容入回看
            s.Process("\x1b[3J");                        // conhost 清屏链的 3J（历史抹除语义）
            StringAssert.Contains("hello", ScrollbackText(s), "3J 不应清空回看（用户裁定：应显示多屏）");
        }

        [Test]
        public void EraseDisplay2_PushesScreenIntoScrollbackBeforeClearing()
        {
            var s = Sc(20, 3);
            s.Process("keep me\r\nsecond line");   // 屏上有内容（未滚出）
            s.Process("\x1b[2J");                    // PSReadLine Ctrl+L / Clear-Host 的直清
            var sbt = ScrollbackText(s);
            StringAssert.Contains("keep me", sbt, "2J 清屏前屏面应入史");
            StringAssert.Contains("second line", sbt);
            Assert.AreEqual("", LineText(s.GetViewLine(0)).Trim(' ', '\0'), "屏面应已清空");
        }

        [Test]
        public void ClearWalk_ThenDisplayClear_SnapshotStillCommits()
        {
            var s = Sc(30, 5);
            s.Process("PS D:\\proj> git lg\r\n");
            s.Process("\x1b[H");
            for (int i = 0; i < 6; i++) s.Process("\x1b[K\r\n");
            s.Process("\x1b[2J\x1b[3J");                 // 走查后紧跟显式清屏（conhost 收尾常见）
            StringAssert.Contains("git lg", ScrollbackText(s), "满屏走查后的清屏不应吞掉快照");
        }
    }
}

using System;
using System.Text;
using System.Threading;
using NUnit.Framework;
using WinAgent.UI.Terminal;

namespace WinAgent.Tests
{
    /// <summary>
    /// winpty 后端端到端（winpty.dll + winpty-agent.exe，Win7~Win10 通用）。
    /// 默认不跑（要真起 shell）：
    ///   vstest.console WinAgent.Tests.dll /Tests:Winpty_EndToEnd_TextColorsScrollAndResize
    /// 依赖 winpty.dll / winpty-agent.exe 与测试宿主同目录；缺失时 Ignore。
    /// </summary>
    [TestFixture]
    public class TerminalWinptyE2ETests
    {
        private static string PowerShellPath()
        {
            string ps = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
            return System.IO.File.Exists(ps) ? ps : "powershell.exe";
        }

        [Test]
        [Explicit("真起 shell（winpty），默认不跑")]
        public void Winpty_EndToEnd_TextColorsScrollAndResize()
        {
            if (!WinptySession.IsAvailable) Assert.Ignore("winpty.dll / winpty-agent.exe 不在测试输出目录");

            var screen = new VtScreen(80, 24);
            var gate = new object();
            var pending = new StringBuilder();
            int frames = 0;

            using (var s = new WinptySession(80, 24))
            {
                Assert.IsTrue(s.IsLegacyConsole);
                s.Output += t => { lock (gate) { pending.Append(t); frames++; } };

                Assert.IsTrue(s.Start("\"" + PowerShellPath() + "\" -NoLogo -NoProfile",
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), s.LastError);

                Assert.IsTrue(Pump(gate, pending, screen, () => ViewText(screen, screen.CursorY).Contains("PS "), 30000),
                    "未在 30s 内收到 PowerShell 提示符：" + Dump(screen));

                s.Write("Write-Host WINPTY-OK\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("WINPTY-OK"), 20000),
                    "未收到命令输出：" + Dump(screen));

                s.Write("Write-Host REDLINE -ForegroundColor Red\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("REDLINE"), 20000));
                Assert.AreEqual(9, FindLineFg(screen, "REDLINE"), "Write-Host Red 应渲染成 ANSI 亮红(索引 9)");

                // ↑ 调出的是上一条命令（REDLINE），回车重跑 → REDLINE 次数 +2（回显 + 输出）
                int before = Count(Flatten(screen), "REDLINE");
                s.Write("\u001b[A");
                Thread.Sleep(300);
                s.Write("\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Count(Flatten(screen), "REDLINE") >= before + 2, 20000),
                    "↑ 未调出并重跑上一条命令：" + Dump(screen));

                s.Write("1..40 | ForEach-Object { \"L{0:D2}\" -f $_ }\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("L40"), 25000),
                    "未收到 40 行输出：" + Dump(screen));
                Assert.Greater(screen.ScrollbackCount, 10, "滚出视口的行应进回看");

                // 重负载：一次涌出 500 行（远超一屏），逐行计数验证不丢行
                s.Write("1..500 | ForEach-Object { \"B{0:D3}\" -f $_ }\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("B500"), 40000),
                    "未收到 500 行输出：" + Dump(screen));
                int distinct = CountBurstLines(Flatten(screen));
                Console.WriteLine("burst500 lines=" + distinct);
                Assert.AreEqual(500, distinct, "500 行 burst 丢了行");

                s.Resize(40, 20);
                screen.Resize(40, 20);
                Thread.Sleep(600);
                Pump(gate, pending, screen, () => false, 50);
                s.Write("\"(W=)$($Host.UI.RawUI.WindowSize.Width)\"\r");
                Assert.IsTrue(Pump(gate, pending, screen,
                        () => System.Text.RegularExpressions.Regex.IsMatch(Flatten(screen), @"\(W=\)40"), 25000),
                    "resize 后 shell 应看到 40 列：" + Dump(screen));

                s.Write("Write-Host 中文测试\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("中文测试"), 25000),
                    "中文输入/渲染失败：" + Dump(screen));

                Assert.IsTrue(s.IsRunning, "会话应仍在运行");
                Assert.Greater(frames, 0);
            }
        }

        private static int CountBurstLines(string text)
        {
            int n = 0;
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length != 4 || line[0] != 'B') continue;
                if (line[1] >= '0' && line[1] <= '9' && line[2] >= '0' && line[2] <= '9' && line[3] >= '0' && line[3] <= '9')
                    n++;
            }
            return n;
        }

        private static int Count(string haystack, string needle)
        {
            int n = 0, i = 0;
            while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
            return n;
        }

        private static bool Pump(object gate, StringBuilder pending, VtScreen screen, Func<bool> cond, int ms)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                string chunk = null;
                lock (gate)
                {
                    if (pending.Length > 0) { chunk = pending.ToString(); pending.Clear(); }
                }
                if (chunk != null) screen.Process(chunk);
                if (cond()) return true;
                Thread.Sleep(50);
            } while (sw.ElapsedMilliseconds < ms);
            string tail;
            lock (gate) { tail = pending.ToString(); pending.Clear(); }
            if (tail != null) screen.Process(tail);
            return cond();
        }

        private static string ViewText(VtScreen s, int viewRow)
        {
            return CellsToText(s.GetViewLine(viewRow));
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

        private static string Flatten(VtScreen s)
        {
            var sb = new StringBuilder();
            for (int r = 0; r < s.TotalLines; r++)
                sb.Append(CellsToText(s.GetLineByAbs(r))).Append('\n');
            return sb.ToString();
        }

        private static int FindLineFg(VtScreen s, string text)
        {
            for (int r = s.TotalLines - 1; r >= 0; r--)
            {
                var seg = s.GetLineByAbs(r);
                var sb = new StringBuilder();
                for (int i = 0; i < seg.Count; i++)
                {
                    var c = seg.Array[seg.Offset + i];
                    if (c.IsWideTail) continue;
                    if (c.Code == 0) sb.Append(' ');
                    else if (c.Code < 0x10000) sb.Append((char)c.Code);
                    else sb.Append(char.ConvertFromUtf32(c.Code));
                }
                if (!string.Equals(sb.ToString().Trim(), text, StringComparison.Ordinal)) continue;
                for (int i = 0; i < seg.Count; i++)
                {
                    var c = seg.Array[seg.Offset + i];
                    if (c.IsWideTail) continue;
                    if (c.Code != ' ' && c.Code != 0) return c.Fg;
                }
            }
            return TermColor.Default;
        }

        private static string Dump(VtScreen s)
        {
            var sb = new StringBuilder();
            int from = Math.Max(0, s.TotalLines - 26);
            for (int r = from; r < s.TotalLines; r++) sb.Append(r).Append('|').Append(CellsToText(s.GetLineByAbs(r))).Append('\n');
            return sb.ToString();
        }
    }
}

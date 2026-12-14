using System;
using System.Text;
using System.Threading;
using NUnit.Framework;
using WinAgent.UI.Terminal;

namespace WinAgent.Tests
{
    /// <summary>
    /// Win7 回退终端端到端（隐藏控制台代理 + 抓屏渲染）。Windows 7 起可用，Win10 上也走同一条路径。
    /// 默认不跑（要真起 shell）：
    ///   vstest.console WinAgent.Tests.dll /Tests:ConsolePty_EndToEnd_TextColorsScrollAndResize
    /// </summary>
    [TestFixture]
    public class TerminalConsolePtyE2ETests
    {
        private static string PowerShellPath()
        {
            string ps = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
            return System.IO.File.Exists(ps) ? ps : "powershell.exe";
        }

        [Test]
        [Explicit("真起 shell（回退控制台），默认不跑")]
        public void ConsolePty_EndToEnd_TextColorsScrollAndResize()
        {
            var screen = new VtScreen(80, 24);
            var gate = new object();
            var pending = new StringBuilder();
            int frames = 0;
            string lastVt = "";

            using (var s = new ConsolePtySession(80, 24))
            {
                Assert.IsTrue(s.IsLegacyConsole);
                s.Output += t => { lock (gate) { pending.Append(t); frames++; } };
                s.ScrollbackLines += line =>
                {
                    lock (gate) screen.AppendScrollbackLines(new[] { line });
                };

                Assert.IsTrue(s.Start("\"" + PowerShellPath() + "\" -NoLogo -NoProfile",
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), s.LastError);

                Assert.IsTrue(Pump(gate, pending, screen, () => ViewText(screen, screen.CursorY).Contains("PS "), 25000),
                    "未在 25s 内收到 PowerShell 提示符：" + Dump(screen));

                s.Write("Write-Host LEGACY-OK\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("LEGACY-OK"), 20000),
                    "未收到命令输出：" + Dump(screen));

                s.Write("Write-Host REDLINE -ForegroundColor Red\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("REDLINE"), 20000));
                Assert.AreEqual(9, FindLineFg(screen, "REDLINE"), "Write-Host -ForegroundColor Red(12) 应渲染成 ANSI 亮红(索引 9)");

                // 一轮输出 40 行（远超一屏）→ 上半段必须进回看（代理补回 burst 历史）
                s.Write("1..40 | ForEach-Object { \"L{0:D2}\" -f $_ }\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("L40"), 25000),
                    "未收到 40 行输出：" + Dump(screen));
                Assert.Greater(screen.ScrollbackCount, 10, "滚出视口的行应进回看");

                // 重负载：一次涌出 500 行（超过代理单帧 400 行回补上限），逐行计数验证丢行情况
                s.Write("1..500 | ForEach-Object { \"B{0:D3}\" -f $_ }\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("B500"), 40000),
                    "未收到 500 行输出：" + Dump(screen));
                int distinct = CountBurstLines(Flatten(screen));
                Console.WriteLine("burst500 lines=" + distinct);
                Assert.AreEqual(500, distinct, "500 行 burst 丢了行");

                // 尺寸跟随：shell 侧窗口宽度必须变成 40
                s.Resize(40, 20);
                screen.Resize(40, 20);
                Thread.Sleep(600);
                Pump(gate, pending, screen, () => false, 50);
                s.Write("\"(W=)$($Host.UI.RawUI.WindowSize.Width)\"\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => RegexContains(Flatten(screen), @"\(W=\)40"), 25000),
                    "resize 后 shell 应看到 40 列：" + Dump(screen));

                // 中文输入（VK_PACKET 路径）+ 双宽单元格渲染
                s.Write("Write-Host 中文测试\r");
                Assert.IsTrue(Pump(gate, pending, screen, () => Flatten(screen).Contains("中文测试"), 25000),
                    "中文输入/渲染失败：" + Dump(screen));

                lock (gate) lastVt = pending.ToString();
                Assert.IsTrue(s.IsRunning, "会话应仍在运行");
            }
            GC.KeepAlive(lastVt);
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

        private static bool RegexContains(string haystack, string pattern)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(haystack, pattern);
        }

        /// <summary>把累积的 VT 灌进屏幕模型，直到条件成立。</summary>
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
            {
                sb.Append(CellsToText(s.GetLineByAbs(r))).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>从最新行往上找「整行等于 text」的输出行，返回首字符格的前景色（命令回显不算）。</summary>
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

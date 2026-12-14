using System;
using System.Text;
using System.Threading;
using NUnit.Framework;
using WinAgent.UI.Terminal;

namespace WinAgent.Tests
{
    /// <summary>
    /// 真 ConPTY 端到端（需 Win10 1809+）。默认不跑，显式执行：
    ///   vstest.console WinAgent.Tests.dll /Tests:ConPty_EndToEnd_StreamsOutputAndColors
    /// </summary>
    [TestFixture]
    public class TerminalConPtyE2ETests
    {
        [Test]
        [Explicit("真起 shell，需 Win10 1809+；CI 默认不跑")]
        public void ConPty_EndToEnd_StreamsOutputAndColors()
        {
            if (!ConPtySession.IsSupported) Assert.Ignore("当前系统不支持 ConPTY");

            var screen = new VtScreen(100, 30);
            var sb = new StringBuilder();
            var gate = new object();
            string tail = null;
            using (var s = new ConPtySession(100, 30))
            {
                s.Output += t => { lock (gate) sb.Append(t); };

                string ps = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
                Assert.IsTrue(s.Start("\"" + ps + "\" -NoLogo -NoProfile", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                    s.LastError);

                // 等首个提示符（流式：应当很快到达，不必等命令结束）
                Assert.IsTrue(WaitFor(() => { lock (gate) return sb.ToString().Contains("PS "); }, 15000),
                    "未在 15s 内收到提示符（说明不是流式或 shell 没起来）");

                // 跑一个带颜色 + 分行的命令
                s.Write("Write-Host RED -ForegroundColor Red; Write-Host LINE2\r");
                Assert.IsTrue(WaitFor(() => { lock (gate) return sb.ToString().Contains("LINE2"); }, 15000),
                    "未收到命令输出");

                lock (gate) tail = sb.ToString();
            }

            screen.Process(tail);
            var flat = Flatten(screen);
            Assert.IsTrue(flat.Contains("RED"), "输出应含 RED");
            Assert.IsTrue(flat.Contains("LINE2"), "输出应含 LINE2");

            bool sawRedSgr = System.Text.RegularExpressions.Regex.IsMatch(tail, "\u001b\\[[0-9;]*m");
            Assert.IsTrue(sawRedSgr, "ConPTY 应原样透传 ANSI SGR 序列");
        }

        [Test]
        [Explicit("真起 shell，需 Win10 1809+；CI 默认不跑")]
        public void ConPty_Resize_UpdatesShellWidth()
        {
            if (!ConPtySession.IsSupported) Assert.Ignore("当前系统不支持 ConPTY");

            var sb = new StringBuilder();
            var gate = new object();
            using (var s = new ConPtySession(80, 24))
            {
                s.Output += t => { lock (gate) sb.Append(t); };
                string ps = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
                Assert.IsTrue(s.Start("\"" + ps + "\" -NoLogo -NoProfile", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), s.LastError);
                Assert.IsTrue(WaitFor(() => { lock (gate) return sb.ToString().Contains("PS "); }, 15000));

                s.Resize(40, 24);
                Thread.Sleep(300);
                lock (gate) sb.Clear();

                // $Host.UI.RawUI.WindowSize 应反映新的 40 列
                s.Write("\"(W=)$($Host.UI.RawUI.WindowSize.Width)\"\r");
                Assert.IsTrue(WaitFor(() => { lock (gate) return sb.ToString().Contains("(W=)40"); }, 15000),
                    "ResizePseudoConsole 后 shell 应看到 40 列");
            }
        }

        [Test]
        [Explicit("真起 shell，需 Win10 1809+；CI 默认不跑")]
        public void ConPty_ShrinkHeight_KeepsModelAndConhostInSync()
        {
            // 2026-10-20「上部空行」回归（git lg 实测）：内容不足一屏时把 pty 变矮，
            // conhost 与模型都必须「内容仍贴顶、不上滚」。
            // 旧实现无条件上滚 → 模型把整屏推进回看，conhost 只发增量 → 两边永久失步。
            if (!ConPtySession.IsSupported) Assert.Ignore("当前系统不支持 ConPTY");

            var screen = new VtScreen(40, 30);
            var sb = new StringBuilder();
            var gate = new object();
            using (var s = new ConPtySession(40, 30))
            {
                s.Output += t => { lock (gate) sb.Append(t); };
                string ps = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
                Assert.IsTrue(s.Start("\"" + ps + "\" -NoLogo -NoProfile",
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), s.LastError);
                Assert.IsTrue(WaitFor(() => { lock (gate) return sb.ToString().Contains("PS "); }, 20000), "未收到提示符");

                // 8 行输出（远小于 30 行窗口）
                s.Write("1..8 | ForEach-Object { \"L{0:D2}\" -f $_ }\r");
                Assert.IsTrue(WaitFor(() => { lock (gate) return sb.ToString().Contains("L08"); }, 20000), "未收到 8 行输出");
                string chunk; lock (gate) { chunk = sb.ToString(); sb.Clear(); }
                screen.Process(chunk);

                // 变矮到 20 行（内容仍不足一屏）
                s.Resize(40, 20);
                screen.Resize(40, 20);
                Thread.Sleep(700);
                lock (gate) { chunk = sb.ToString(); sb.Clear(); }
                screen.Process(chunk);

                Assert.AreEqual(0, screen.ScrollbackCount, "内容不足一屏，变矮后不该滚进回看");
                StringAssert.StartsWith("PS ", ViewText(screen, 0), "变矮后第一行仍应是提示符（顶部不得出空行）");
                // 命令回显本身会折成多行，所以按内容找行号而不是写死
                int row01 = -1;
                for (int r = 0; r < screen.Rows; r++) { if (ViewText(screen, r).Contains("L01")) { row01 = r; break; } }
                Assert.IsTrue(row01 >= 0 && row01 <= 4, "L01 应贴在靠近顶部的位置（实际行号 " + row01 + "）");
                Assert.AreEqual("L08", ViewText(screen, row01 + 7));

                // 交叉验证（决定性）：conhost 自己读到的第 0 行文本必须与模型第 0 行一致
                // —— 若 conhost 变矮时把内容上滚/下移（即与模型取不同的锚点），这里立刻不一致。
                s.Write("'R0=[' + ((($Host.UI.RawUI.GetBufferContents((New-Object System.Management.Automation.Host.Rectangle 0,0,39,0)) | ForEach-Object { $_.Character }) -join '').TrimEnd()) + '] Y=' + $Host.UI.RawUI.CursorPosition.Y + '#END#'\r");
                Assert.IsTrue(WaitFor(() => { lock (gate) return sb.ToString().Contains("#END#"); }, 20000), "未拿到 conhost 第 0 行文本");
                lock (gate) { chunk = sb.ToString(); sb.Clear(); }
                // 命令回显里也含 "R0=["，先切掉回显（以 '#END#' 结束），只解析真正的输出
                // 回显与输出都会按 40 列硬折行（折行不产生字符），先拍平再解析
                string flatChunk = chunk.Replace("\r", "").Replace("\n", "");
                int echoEnd = flatChunk.LastIndexOf("'#END#'", StringComparison.Ordinal);
                Assert.IsTrue(echoEnd > 0, "找不到回显结尾：" + flatChunk);
                string outOnly = flatChunk.Substring(echoEnd + "'#END#'".Length);
                var ms = System.Text.RegularExpressions.Regex.Matches(outOnly, @"R0=\[(.*?)\] Y=(\d+)#END#",
                    System.Text.RegularExpressions.RegexOptions.Singleline);
                Assert.IsTrue(ms.Count > 0, "解析失败：" + outOnly);
                var m = ms[ms.Count - 1];
                // 输出本身会按 40 列硬折行，折行不产生字符，直接拼回
                string conhostRow0 = m.Groups[1].Value.Replace("\r", "").Replace("\n", "").TrimEnd();
                int conhostY = int.Parse(m.Groups[2].Value);
                string modelRow0 = ViewText(screen, 0).TrimEnd();

                var dump = new StringBuilder();
                for (int r = 0; r < 20; r++) dump.Append(r).Append("|").Append(ViewText(screen, r)).Append('\n');
                TestContext.Out.WriteLine("conhostY=" + conhostY + " modelY=" + screen.CursorY +
                    " scrollback=" + screen.ScrollbackCount + " row01=" + row01);
                TestContext.Out.WriteLine("conhostRow0=[" + conhostRow0 + "] modelRow0=[" + modelRow0 + "]");
                TestContext.Out.WriteLine(dump.ToString());

                Assert.AreEqual(modelRow0, conhostRow0, "conhost 与模型看到的第 0 行必须一致（失步就会看到上部空行）");
            }
        }

        private static bool WaitFor(Func<bool> cond, int ms)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                if (cond()) return true;
                Thread.Sleep(50);
            }
            return false;
        }

        private static string ViewText(VtScreen s, int viewRow)
        {
            var seg = s.GetViewLine(viewRow);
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
                var seg = s.GetLineByAbs(r);
                for (int i = 0; i < seg.Count; i++)
                {
                    var c = seg.Array[seg.Offset + i];
                    if (c.IsWideTail) continue;
                    if (c.Code == 0) sb.Append(' ');
                    else if (c.Code < 0x10000) sb.Append((char)c.Code);
                    else sb.Append(char.ConvertFromUtf32(c.Code));
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }
    }
}

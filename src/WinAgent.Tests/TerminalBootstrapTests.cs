using NUnit.Framework;
using WinAgent.UI.Terminal;

namespace WinAgent.Tests
{
    /// <summary>
    /// shell 启动命令行拼装（2026-11-05 Win7 实测：默认 ExecutionPolicy=Restricted，
    /// 点源 init 脚本被拒 → 终端首屏 PSSecurityException）。
    /// </summary>
    [TestFixture]
    public class TerminalBootstrapTests
    {
        [Test]
        public void BuildCommandLine_InitPath_UsesProcessScopedBypass()
        {
            string cmd = TerminalBootstrap.BuildCommandLine(
                @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", false,
                @"C:\Users\admin\AppData\Local\WinAgent\terminal\winagent.init.console.ps1");
            StringAssert.Contains("-ExecutionPolicy Bypass", cmd);
            StringAssert.Contains("-NoLogo -NoProfile", cmd);
            StringAssert.Contains(
                "-NoExit -Command \". 'C:\\Users\\admin\\AppData\\Local\\WinAgent\\terminal\\winagent.init.console.ps1'\"", cmd);
        }

        [Test]
        public void BuildCommandLine_Pwsh_KeepsProfile_AndBypass()
        {
            string cmd = TerminalBootstrap.BuildCommandLine(
                @"C:\Program Files\PowerShell\7\pwsh.exe", true, @"C:\tmp\winagent.init.ps1");
            StringAssert.Contains("-ExecutionPolicy Bypass", cmd);
            StringAssert.DoesNotContain("-NoProfile", cmd);
            StringAssert.Contains("-NoExit -Command", cmd);
        }

        [Test]
        public void BuildCommandLine_NoInit_BareShell()
        {
            Assert.AreEqual("\"powershell.exe\" -NoLogo -NoProfile",
                TerminalBootstrap.BuildCommandLine("powershell.exe", false, null));
        }

        [Test]
        public void BuildCommandLine_QuoteInPath_EscapedForSingleQuotedLiteral()
        {
            string cmd = TerminalBootstrap.BuildCommandLine("powershell.exe", false, @"C:\it's\init.ps1");
            StringAssert.Contains(@". 'C:\it''s\init.ps1'", cmd);
        }
    }
}

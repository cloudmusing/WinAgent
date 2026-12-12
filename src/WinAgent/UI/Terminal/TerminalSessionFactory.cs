using System;

namespace WinAgent.UI.Terminal
{
    /// <summary>
    /// 终端后端选择（2026-11-05 Win7 支持）：
    ///   Win10 1809+ → ConPTY（流式 + 原生 ANSI）；
    ///   Win7 SP1 及以上（无 ConPTY 导出）→ winpty（成熟第三方，0.4.3）+ 抓屏回退代理（--pty-agent）。
    /// WINAGENT_TERM_BACKEND：winpty / console / conpty 强制指定；win7 = 模拟 Win7 选择（跳过 ConPTY，
    /// 在 Win10 上验证 Win7 形态用，winpty 缺失时自动落到自研代理）。
    /// WINAGENT_TERM_LEGACY=1 等价于 backend=console。
    /// </summary>
    public static class TerminalSessionFactory
    {
        /// <summary>WINAGENT_TERM_BACKEND：winpty / console / conpty / win7（空=按系统能力）。</summary>
        public static string ForcedBackend
        {
            get
            {
                try
                {
                    string v = Environment.GetEnvironmentVariable("WINAGENT_TERM_BACKEND");
                    return string.IsNullOrEmpty(v) ? null : v.Trim().ToLowerInvariant();
                }
                catch { return null; }
            }
        }

        public static bool ForceWinpty { get { return ForcedBackend == "winpty"; } }

        /// <summary>模拟 Win7（无 ConPTY）选择路径。</summary>
        public static bool SimulateWin7 { get { return ForcedBackend == "win7"; } }

        /// <summary>环境变量强制回退控制台（仅用于验证；默认按系统能力选择）。</summary>
        public static bool ForceLegacy
        {
            get
            {
                if (ForceWinpty || SimulateWin7) return false;
                if (ForcedBackend == "console") return true;
                try { return Environment.GetEnvironmentVariable("WINAGENT_TERM_LEGACY") == "1"; }
                catch { return false; }
            }
        }

        public static bool UseConPty
        {
            get
            {
                if (ForceWinpty || ForceLegacy || SimulateWin7) return false;
                if (ForcedBackend == "conpty") return true;
                return ConPtySession.IsSupported;
            }
        }

        public static ITerminalSession Create(int cols, int rows)
        {
            if (UseConPty) return new ConPtySession(cols, rows);
            if (ForceWinpty) return new WinptySession(cols, rows);
            if (ForceLegacy) return new ConsolePtySession(cols, rows);
            // Win7 默认走成熟库；组件缺失（或加载失败由 TerminalPane 兜底）才回自研代理
            return WinptySession.IsAvailable ? (ITerminalSession)new WinptySession(cols, rows) : new ConsolePtySession(cols, rows);
        }
    }
}

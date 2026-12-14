using System;
using System.IO;
using System.Text;

namespace WinAgent.UI.Terminal
{
    /// <summary>
    /// 终端 shell 启动引导（2026-10-19，用户实测「ls 排版把最后一列挤折行 + 不要命令推荐」）。
    ///
    /// 之前 ConPTY 直接起裸 shell（"pwsh" -NoLogo），等于放弃一切初始化 →
    ///   ① ls 用 PowerShell 默认表格视图（Mode/LastWriteTime/Length 固定宽列），窄面板里 Name 被挤成折行；
    ///   ② PSReadLine 的预测（灰字建议）默认开启，终端里出现用户不要的命令推荐。
    ///
    /// 每次启动把两件东西落地到 %LOCALAPPDATA%\WinAgent\terminal\：
        ///   winagent.init.ps1      —— 编码/TERM + 关预测 + 宽度跟随 + 加载格式视图（分页器放行：git log 等经 less 分页，LESS=-R 保留颜色）
    ///   winagent.format.ps1xml —— 目录列表紧凑视图（Modified/Size/Name，Name 弹性占满剩余宽度）
    /// 然后用 -NoExit -Command ". 'init.ps1'" 注入，生成失败时自动退回裸启动。
    /// </summary>
    public static class TerminalBootstrap
    {
        private const string FormatFileName = "winagent.format.ps1xml";
        private const string InitFileName = "winagent.init.ps1";
        private const string LegacyInitFileName = "winagent.init.console.ps1";

        /// <summary>生成到 %LOCALAPPDATA%\WinAgent\terminal\（与宿主其它用户级数据同处）。</summary>
        public static string BootstrapDir
        {
            get
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(root)) return null;
                return Path.Combine(root, "WinAgent", "terminal");
            }
        }

        // 目录列表紧凑视图（2026-10-19 三次修订，截图实测「37 行里 32 行只剩最右 2-3 格有字」）：
        //   ① 前两列定宽收窄（Modified 11 / Size 7），Name 用剩余宽度；
        //   ② Name 由脚本**主动截断**到剩余宽度并加省略号 —— 不能靠 PowerShell 自动折行，
        //      它对超宽单元格会按“硬换行”输出续行，终端里表现为最后一列被挤成几段碎行；
        //   ③ 截断按**显示宽度**算（CJK/全角 = 2 列，宽度区间与 VtScreen.CharWidth 同一张表）——
        //      旧版按 $n.Length 字符数截断：中文文件名实际占宽翻倍，截断形同虚设，照样溢出折行；
        //   ④ [Console]::WindowWidth 拿不到（重定向/句柄无效）时回退 40 而非 80 ——
        //      80 通常比面板宽，等于放弃截断；宁可截狠（40-22=18 列）也不让最后一列挤出屏幕。
        // 表头固定开销 = 1 + 11 + 1 + 7 + 1 = 21 列，故剩余宽度按 w - 22 保守计算。
        private const string FormatXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Configuration>
  <ViewDefinitions>
    <View>
      <Name>WinAgent.FileSystem.List</Name>
      <ViewSelectedBy>
        <TypeName>System.IO.DirectoryInfo</TypeName>
        <TypeName>System.IO.FileInfo</TypeName>
      </ViewSelectedBy>
      <TableControl>
        <TableHeaders>
          <TableColumnHeader><Label>Modified</Label><Width>11</Width></TableColumnHeader>
          <TableColumnHeader><Label>Size</Label><Width>7</Width><Alignment>Right</Alignment></TableColumnHeader>
          <TableColumnHeader><Label>Name</Label></TableColumnHeader>
        </TableHeaders>
        <TableRowEntries>
          <TableRowEntry>
            <TableColumnItems>
              <TableColumnItem><ScriptBlock>$_.LastWriteTime.ToString('MM-dd HH:mm')</ScriptBlock></TableColumnItem>
              <TableColumnItem><ScriptBlock>if ($_.PSIsContainer) { '&lt;DIR&gt;' } else { $l = $_.Length; if ($l -lt 1024) { ""$l B"" } elseif ($l -lt 1048576) { '{0:N1} K' -f ($l / 1024) } elseif ($l -lt 1073741824) { '{0:N1} M' -f ($l / 1048576) } else { '{0:N1} G' -f ($l / 1073741824) } }</ScriptBlock></TableColumnItem>
              <TableColumnItem><ScriptBlock>$n = if ($_.PSIsContainer) { $_.Name + '/' } else { $_.Name }; $w = 0; try { $w = [Console]::WindowWidth } catch { }; if ($w -lt 40) { $w = 40 }; $avail = [Math]::Max(8, $w - 22); $lim = $avail - 3; $out = ''; $used = 0; $cut = $false; foreach ($c in $n.ToCharArray()) { $cp = [int]$c; $cw = 1; if (($cp -ge 0x1100 -and $cp -le 0x115F) -or ($cp -ge 0x2329 -and $cp -le 0x232A) -or ($cp -ge 0x2E80 -and $cp -le 0x303E) -or ($cp -ge 0x3041 -and $cp -le 0x33FF) -or ($cp -ge 0x3400 -and $cp -le 0x4DBF) -or ($cp -ge 0x4E00 -and $cp -le 0x9FFF) -or ($cp -ge 0xA000 -and $cp -le 0xA4CF) -or ($cp -ge 0xAC00 -and $cp -le 0xD7A3) -or ($cp -ge 0xF900 -and $cp -le 0xFAFF) -or ($cp -ge 0xFE30 -and $cp -le 0xFE6F) -or ($cp -ge 0xFF00 -and $cp -le 0xFF60) -or ($cp -ge 0xFFE0 -and $cp -le 0xFFE6)) { $cw = 2 }; if ($used + $cw -gt $lim) { $cut = $true; break }; $out += $c; $used += $cw }; if ($cut) { $out + '...' } else { $out }</ScriptBlock></TableColumnItem>
            </TableColumnItems>
          </TableRowEntry>
        </TableRowEntries>
      </TableControl>
    </View>
  </ViewDefinitions>
</Configuration>";

        /// <summary>初始化脚本模板（纯 ASCII，Windows PowerShell 5.1 也安全；{0} = 格式文件路径）。</summary>
        private const string InitTemplate = @"# WinAgent terminal bootstrap - generated at runtime, do not edit
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }
$env:TERM = 'xterm-256color'
$env:LESS = '-R'
# no command prediction / suggestion text
try { Set-PSReadLineOption -PredictionSource None } catch { }
try { Set-PSReadLineOption -BellStyle None } catch { }
# formatted output width follows the real terminal width (ConPTY updates it on resize)
try {
  $PSDefaultParameterValues['Out-String:Width'] = {
    try { $w = [Console]::WindowWidth } catch { $w = 0 }
    if ($w -lt 40) { 120 } else { $w - 1 }
  }
} catch { }
try { Update-FormatData -PrependPath '{0}' } catch { }
";

        /// <summary>
        /// 把引导文件写到磁盘（幂等，内容变了才重写）。返回 init 脚本完整路径；失败返回 null（调用方退回裸启动）。
        /// legacyConsole=true（Win7 回退控制台）时换用不设 TERM 的变体——原生 conhost 不解析 ANSI，
        /// xterm-256color 只会让 git/ls 之类往屏幕里吐转义串。
        /// </summary>
        public static string EnsureInitFile(bool legacyConsole = false)
        {
            try
            {
                string dir = BootstrapDir;
                if (string.IsNullOrEmpty(dir)) return null;
                Directory.CreateDirectory(dir);

                string fmtPath = Path.Combine(dir, FormatFileName);
                string initPath = Path.Combine(dir, legacyConsole ? LegacyInitFileName : InitFileName);
                WriteIfChanged(fmtPath, FormatXml);
                // 不能用 string.Format：模板里全是 PowerShell 花括号，Format 会把 "{" 当格式项解析
                // 直接抛 FormatException 被下面的 catch 吞掉 → 引导一直静默失败、终端跑裸 shell（2026-10-19 实测定位）。
                string tpl = legacyConsole
                    ? InitTemplate.Replace("$env:TERM = 'xterm-256color'\r\n", "").Replace("$env:TERM = 'xterm-256color'\n", "")
                    : InitTemplate;
                WriteIfChanged(initPath, tpl.Replace("{0}", fmtPath.Replace("'", "''")));
                return File.Exists(initPath) ? initPath : null;
            }
            catch
            {
                return null;
            }
        }

        private static void WriteIfChanged(string path, string content)
        {
            try
            {
                // 带 BOM：Windows PowerShell 5.1 才会按 UTF-8 解析（否则按 ANSI 读，中文注释会坏）。
                var enc = new UTF8Encoding(true);
                if (File.Exists(path))
                {
                    string cur = File.ReadAllText(path, Encoding.UTF8);
                    if (string.Equals(cur, content, StringComparison.Ordinal)) return;
                }
                File.WriteAllText(path, content, enc);
            }
            catch { }
        }

        /// <summary>
        /// 拼 shell 启动命令行。initPath 为空时退回裸启动（保证终端至少能用）。
        /// pwsh 保留用户 profile（用户期望）；Windows PowerShell 走 -NoProfile 避免 profile 干扰。
        /// </summary>
        public static string BuildCommandLine(string shellPath, bool isPwsh, string initPath)
        {
            string head = "\"" + (shellPath ?? "powershell.exe") + "\"";
            string plainArgs = isPwsh ? " -NoLogo" : " -NoLogo -NoProfile";
            if (string.IsNullOrEmpty(initPath)) return head + plainArgs;

            // -NoExit：跑完初始化后留在交互提示符（否则 ConPTY 里 shell 会直接退出）
            // -ExecutionPolicy Bypass：Win7 默认 Restricted（点源脚本被拒 → 首屏 PSSecurityException），
            // 进程级放开只影响这个 shell，不动机器策略。
            string dotSource = "\". '" + initPath.Replace("'", "''") + "'\"";
            return head + " -ExecutionPolicy Bypass" + plainArgs + " -NoExit -Command " + dotSource;
        }
    }
}

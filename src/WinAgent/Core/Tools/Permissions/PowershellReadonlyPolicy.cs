using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace WinAgent.Core.Tools.Permissions
{
    /// <summary>
    /// PowerShell 内层只读分析（2026-10-05 用户定稿补层：只读 PS 脚本直接放行）。
    /// 这是超出 ZCode 的 Windows 适配层——ZCode 对 bash -c/powershell 一律弹窗；
    /// 本项目模型高频发 powershell 包装命令，按用户要求对内层脚本做只读判定。
    ///
    /// 结构沿用同一套口径（失败关闭）：
    /// 1. 外壳 flag 白名单：-NoProfile/-NonInteractive/-NoLogo/-STA/-MTA（无值）、
    ///    -WindowStyle/-OutputFormat/-ExecutionPolicy（带值）、-Command（余下全为脚本）。
    ///    其余 flag 一律拒绝——-EncodedCommand（不可见载荷）、-File（任意脚本文件）等；
    /// 2. 内层脚本整串否决：写入/网络/不可逆特征（PermissionEvaluator 的标签模式表）、
    ///    调用操作符 & 'x'/&amp; $x、Start-Process/.Start(；
    /// 3. PS 引号感知切语句（' 与 " 都是引号；" 内反引号转义）→ 每段必须命中
    ///    只读 cmdlet 白名单或无副作用语法段（赋值/控制流/[pscustomobject]/
    ///    白名单 .NET 注册表只读调用）；任一段不认识 → 弹窗。
    /// 规则记忆不因此放开：powershell 仍是 HighRiskRoot（记住=整条精确）。
    /// </summary>
    public static class PowershellReadonlyPolicy
    {
        private static readonly HashSet<string> WrapperNoValueFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "-NoProfile", "-NonInteractive", "-NoLogo", "-STA", "-MTA" };
        private static readonly HashSet<string> WrapperValueFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "-WindowStyle", "-OutputFormat", "-ExecutionPolicy" };

        private static readonly Regex CallOperatorRegex = new Regex(@"(?<![&>])&(?!&)\s*['""$]",
            RegexOptions.Compiled);
        private static readonly Regex StartProcessRegex = new Regex(@"(start-process|\.start\()\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // 控制流/语法段起点（foreach/if/try… 与 ?/% 别名由 $ 段规则覆盖）
        private static readonly Regex ControlFlowStart = new Regex(
            @"^(foreach|foreach-object|if|elseif|else|try|catch|finally|while|for|do|switch|return|break|continue|function|filter|param|begin|process|end)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex VariableStart = new Regex(@"^[\s{}()\[\],;]*[$%?]",
            RegexOptions.Compiled);
        private static readonly Regex PscustomObject = new Regex(@"^\[pscustomobject\]\s*@",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex RegistryReadDotNet = new Regex(
            @"^\[Microsoft\.Win32\.RegistryKey\]::(OpenBaseKey|OpenSubKey)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex BracesOnly = new Regex(@"^[\s{}();]+$", RegexOptions.Compiled);

        /// <summary>外壳判定：argv[0]=powershell/pwsh 的整条 invocation 是否只读。</summary>
        public static bool WrapperReadonly(System.Collections.Generic.List<string> argv)
        {
            if (argv == null || argv.Count == 0) return false;
            int i = 1;
            while (i < argv.Count)
            {
                var t = argv[i];
                if (!t.StartsWith("-", StringComparison.Ordinal)) break;   // 裸脚本草（位置参数=隐式 -Command）
                if (WrapperNoValueFlags.Contains(t)) { i++; continue; }
                if (string.Equals(t, "-Command", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t, "-c", StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                    return ScriptReadonly(string.Join(" ", argv.GetRange(i, argv.Count - i)));
                }
                if (WrapperValueFlags.Contains(t))
                {
                    if (i + 1 >= argv.Count) return false;   // 缺值
                    i += 2;
                    continue;
                }
                return false;   // 未知 flag（-EncodedCommand/-File/…）→ 弹窗
            }
            return ScriptReadonly(string.Join(" ", argv.GetRange(i, argv.Count - i)));
        }

        /// <summary>内层脚本只读判定：整串否决 + 逐语句白名单，任一失败即 false。</summary>
        public static bool ScriptReadonly(string script)
        {
            if (string.IsNullOrWhiteSpace(script)) return false;
            // $( ) 子表达式在 PS 内执行任意语句（echo $(weird.exe) 即执行）——不可静态
            // 判定的执行载荷，一票否决（cmd 层不管 $，PS 层必须管）
            if (script.IndexOf("$(", StringComparison.Ordinal) >= 0) return false;
            if (script.IndexOf('`') >= 0) return false;   // PS 反引号转义可拼接隐藏 token
            if (AnyMatch(script, PermissionEvaluator.CmdDestructivePatterns)
                || AnyMatch(script, PermissionEvaluator.CmdWritePatterns)
                || AnyMatch(script, PermissionEvaluator.CmdNetworkPatterns)) return false;
            if (CallOperatorRegex.IsMatch(script) || StartProcessRegex.IsMatch(script)) return false;

            bool any = false;
            foreach (var seg in SplitPsStatements(script))
            {
                if (!SegmentReadonly(seg)) return false;
                if (seg.Trim().Length > 0) any = true;
            }
            return any;
        }

        /// <summary>PS 引号感知切语句：' 与 " 均为引号（" 内反引号转义吞两字符）；
        /// 引号外的 ;、|、||、&amp;&amp;、换行切分。单 &amp; 不切（PS 调用操作符已由整串否决拦截）。</summary>
        private static List<string> SplitPsStatements(string script)
        {
            var segments = new List<string>();
            var cur = new StringBuilder();
            char quote = '\0';
            bool inQuote = false;
            for (int i = 0; i < script.Length; i++)
            {
                char c = script[i];
                if (inQuote)
                {
                    if (c == '`' && quote == '"' && i + 1 < script.Length)
                    {
                        cur.Append(c).Append(script[++i]);
                        continue;
                    }
                    if (c == quote) inQuote = false;
                    cur.Append(c);
                    continue;
                }
                if (c == '\'' || c == '"') { inQuote = true; quote = c; cur.Append(c); continue; }
                if (c == ';' || c == '|' || c == '&' || c == '\r' || c == '\n')
                {
                    // && / || / \r\n 记一次分隔
                    if ((c == '&' || c == '|') && i + 1 < script.Length && script[i + 1] == c) i++;
                    if (c == '\r' && i + 1 < script.Length && script[i + 1] == '\n') i++;
                    segments.Add(cur.ToString());
                    cur.Clear();
                    continue;
                }
                cur.Append(c);
            }
            segments.Add(cur.ToString());
            return segments;
        }

        /// <summary>单语句只读：只读 cmdlet（包含式命中）/ 控制流 / 变量赋值与成员访问 /
        /// [pscustomobject] / 白名单 .NET 注册表只读调用；括号残段放行。</summary>
        private static bool SegmentReadonly(string segment)
        {
            var s = segment.Trim().Trim('"', '\'');
            if (s.Length == 0) return true;
            if (BracesOnly.IsMatch(s)) return true;
            if (AnyMatch(s, PermissionEvaluator.CmdReadOnlyPatterns)) return true;
            if (ControlFlowStart.IsMatch(s)) return true;
            if (VariableStart.IsMatch(s)) return true;   // $x=… / $k.Close() / %{…} / ?{…}
            if (PscustomObject.IsMatch(s)) return true;
            if (RegistryReadDotNet.IsMatch(s)) return true;
            return false;
        }

        private static bool AnyMatch(string text, string[] patterns)
        {
            if (string.IsNullOrEmpty(text) || patterns == null) return false;
            foreach (var p in patterns)
            {
                try
                {
                    if (Regex.IsMatch(text, p, RegexOptions.IgnoreCase)) return true;
                }
                catch { /* 坏模式按不命中 */ }
            }
            return false;
        }
    }
}

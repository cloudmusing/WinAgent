using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace WinAgent.Core.Tools.Permissions
{
    /// <summary>cmd.exe 重定向。</summary>
    public sealed class CmdRedirect
    {
        /// <summary>操作符："&lt;" 输入 / "&gt;" 覆盖 / "&gt;&gt;" 追加 / "&gt;&amp;" 流合并（Target 为数字）。</summary>
        public string Op { get; set; }
        public string Target { get; set; }
    }

    /// <summary>一条子命令（分隔符切出的一个执行单元）：argv + 重定向。</summary>
    public sealed class CommandInvocation
    {
        public List<string> Argv { get; } = new List<string>();
        public List<CmdRedirect> Redirects { get; } = new List<CmdRedirect>();
    }

    /// <summary>整条命令的解析结果（ZCode unbash 分析的 cmd.exe 对应物）。</summary>
    public sealed class CommandAnalysis
    {
        public List<CommandInvocation> Invocations { get; } = new List<CommandInvocation>();
        public bool HasParseErrors { get; set; }
        public bool HasUnsupported { get; set; }
        public bool HasDynamicWords { get; set; }
        public bool HasRedirects { get; set; }
        /// <summary>可用于前缀规则/逐段判定的安全前提（ZCode isAnalysisSafeForPrefix 同口径）。</summary>
        public bool SafeForRules => !HasParseErrors && !HasUnsupported && !HasDynamicWords;
    }

    /// <summary>
    /// 纯 cmd.exe 语法解析器（2026-10-05 权限照抄 ZCode，评审 P0 修订）。
    /// 对应 ZCode 的 unbash bash-command-parser，但语法面严格收敛为 cmd：
    /// - 只有 `"` 切换引号态；`'` 与反引号是普通字符（cmd 语义）——把它们当引号
    ///   会把 `&` 藏进"引号内"造成分隔符隐藏注入（评审 P0-1/2）；
    /// - 裸 `^`、`(`、`)`、智能引号、控制字符 → unsupported（弹窗兜底）；
    /// - 任意 `%`/`$`、`!var!` 对 → 动态词（值不可静态知，不放行）；
    /// - `;` `&&` `||` `|` `&` 换行为分隔符；`2>` 的 fd 数字并入重定向不进 argv；
    /// - 超 10000 字符 / 引号不闭合 → 解析错误。
    /// 失败关闭：任何拿不准的形态都落 unsupported/dynamic → 上层不放行。
    /// </summary>
    public static class ShellCommandParser
    {
        private const int MaxParseLength = 10000;
        // 智能引号/全角引号形字符：cmd 只认 ASCII "，出现即按字面词处理会造成解析器与
        // cmd 视角不一致 → unsupported（评审 P1-4）。
        private static readonly char[] QuoteLikeChars = { '\u2018', '\u2019', '\u201C', '\u201D', '\uFF02' };
        // !var! 延迟展开（cmd /d /c 默认关，注册表可开；防御纵深按动态词否决）
        private static readonly Regex DelayedExpansionRegex = new Regex(@"![A-Za-z_][A-Za-z0-9_]*!",
            RegexOptions.Compiled);

        public static CommandAnalysis Parse(string command)
        {
            var analysis = new CommandAnalysis();
            if (string.IsNullOrWhiteSpace(command)) { analysis.HasParseErrors = true; return analysis; }
            if (command.Length > MaxParseLength) { analysis.HasParseErrors = true; return analysis; }

            // ── 第 0 遍：原串全局扫描（与引号无关的形态）──
            // cmd 语义校准（2026-10-05 PS 补层）：$ 与反引号在 cmd 是字面量——不作为动态词；
            // % 展开在引号内也生效 → 全局动态；^ ( ) 是引号外语法的操作符 → 交给分词阶段
            // （引号内出现（如 PS 脚本参数的圆括号）是普通字符）；智能引号/控制字符全局 unsupported。
            foreach (var c in command)
            {
                if (Array.IndexOf(QuoteLikeChars, c) >= 0) analysis.HasUnsupported = true;
                else if (c < 0x20 && c != '\t' && c != '\r' && c != '\n') analysis.HasUnsupported = true;
                if (c == '%') analysis.HasDynamicWords = true;   // cmd 变量展开（值可注入操作符）
            }
            if (DelayedExpansionRegex.IsMatch(command)) analysis.HasDynamicWords = true;
            if (analysis.HasUnsupported || analysis.HasDynamicWords)
            {
                // 仍产出尽力而为的切分（标签/展示用），但 SafeForRules=false 已阻断放行与规则
                Tokenize(command, analysis);
                return analysis;
            }

            // ── 第 1 遍：引号感知切分 ──
            Tokenize(command, analysis);
            return analysis;
        }

        private static void Tokenize(string s, CommandAnalysis analysis)
        {
            var inv = new CommandInvocation();
            var buf = new StringBuilder();
            bool inQuote = false;

            void FlushWord()
            {
                if (buf.Length == 0) return;
                inv.Argv.Add(buf.ToString());
                buf.Clear();
            }
            void EndInvocation()
            {
                FlushWord();
                if (inv.Argv.Count > 0 || inv.Redirects.Count > 0)
                    analysis.Invocations.Add(inv);
                inv = new CommandInvocation();
            }
            string ReadTarget(ref int i)
            {
                // 跳空白；带引号读整段，否则读到空白/分隔符
                while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
                if (i >= s.Length) return "";
                var sb = new StringBuilder();
                if (s[i] == '"')
                {
                    i++;
                    while (i < s.Length && s[i] != '"') sb.Append(s[i++]);
                    if (i >= s.Length) analysis.HasParseErrors = true;   // 目标引号不闭合
                    else i++;
                    return sb.ToString();
                }
                while (i < s.Length)
                {
                    var c = s[i];
                    if (char.IsWhiteSpace(c) || c == ';' || c == '&' || c == '|') break;
                    sb.Append(c); i++;
                }
                return sb.ToString();
            }

            int p = 0;
            while (p < s.Length)
            {
                var c = s[p];
                if (inQuote)
                {
                    if (c == '"') inQuote = false;
                    else buf.Append(c);
                    p++;
                    continue;
                }
                switch (c)
                {
                    case '"':
                        inQuote = true;   // 引号粘在词上（a"b c"d → 一词）
                        p++;
                        break;
                    case ' ':
                    case '\t':
                        FlushWord(); p++;
                        break;
                    case '\r':
                    case '\n':
                        EndInvocation();
                        if (c == '\r' && p + 1 < s.Length && s[p + 1] == '\n') p++;
                        p++;
                        break;
                    case ';':
                        EndInvocation(); p++;
                        break;
                    case '&':
                        FlushWord();
                        if (p + 1 < s.Length && s[p + 1] == '&') p++;
                        EndInvocation();
                        p++;
                        break;
                    case '|':
                        FlushWord();
                        if (p + 1 < s.Length && s[p + 1] == '|') p++;
                        EndInvocation();
                        p++;
                        break;
                    case '<':
                        FlushWord();
                        p++;
                        var inputTarget = ReadTarget(ref p);
                        inv.Redirects.Add(new CmdRedirect { Op = "<", Target = inputTarget });
                        analysis.HasRedirects = true;
                        break;
                    case '>':
                        // `2>` 的 fd 数字直接吸附（缓冲单数字且无空格间隔）——cmd 语义，不进 argv
                        if (buf.Length == 1 && buf[0] >= '0' && buf[0] <= '9') buf.Clear();
                        FlushWord();
                        p++;
                        string op = ">", target;
                        if (p < s.Length && s[p] == '>') { op = ">>"; p++; }
                        if (p < s.Length && s[p] == '&')
                        {
                            op = ">&";   // 流合并（2>&1）
                            p++;
                            var digits = new System.Text.StringBuilder();
                            while (p < s.Length && s[p] >= '0' && s[p] <= '9') digits.Append(s[p++]);
                            target = digits.ToString();
                            if (target.Length == 0) analysis.HasParseErrors = true;   // >& 后无数字：非法
                        }
                        else target = ReadTarget(ref p);
                        inv.Redirects.Add(new CmdRedirect { Op = op, Target = target });
                        analysis.HasRedirects = true;
                        break;
                    case '@':
                        // @ 前缀（@whoami）：命令首词前的回显开关，跳过
                        if (buf.Length == 0 && inv.Argv.Count == 0) p++;
                        else { buf.Append(c); p++; }
                        break;
                    case ',':
                    case '=':
                        // cmd 把 , = 作为参数分隔符；按词边界处理（评审 P2-7，失败关闭方向）
                        FlushWord(); p++;
                        break;
                    case '^':
                    case '(':
                    case ')':
                        // 引号外的 cmd 语法操作符（^ 转义 / 括号组）：解析器不覆盖 → unsupported
                        // （引号内的 ( ) 是普通字符，如 powershell 脚本参数的方法调用）
                        analysis.HasUnsupported = true;
                        buf.Append(c); p++;
                        break;
                    default:
                        buf.Append(c); p++;
                        break;
                }
            }
            if (inQuote) analysis.HasParseErrors = true;   // 引号不闭合
            EndInvocation();
        }
    }
}

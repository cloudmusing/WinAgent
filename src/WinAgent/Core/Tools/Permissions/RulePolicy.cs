using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace WinAgent.Core.Tools.Permissions
{
    /// <summary>
    /// 规则策略：单一分析源 + 规则匹配 + 建议规则生成（ZCode bash-command-permission-policy
    /// + bash-command-rule-evaluator 的对应物，2026-10-05 评审后定稿）。
    ///
    /// RememberPatterns spec 语法（run_command/bg_run 专属，路由顺序消除新旧歧义）：
    ///   1) `pfx:*`     → 前缀（词边界：subject==pfx 或以 pfx+" "/"\t" 开头）
    ///   2) 含 `*`      → 通配（wildcardToRegExp 同款）
    ///   3) `=cmd`      → 精确（新标记；新生成器一律用此形态存整条命令）
    ///   4) 多词无 `*`  → 精确（旧生成器不产多词 spec，天然不撞）
    ///   5) 单 token    → 旧首词语义，仅当：解析安全 + 单一 invocation + 命令名等于该词
    ///                    且不在 HIGH_RISK_ROOTS（存量 powershell 首词通配就此失效，评审 P0-14）
    /// allow 规则须覆盖每个非只读段（只读段本就免规则放行）；deny/ask 规则作用于全部段。
    /// </summary>
    public static class RulePolicy
    {
        public const int MaxSuggestedRules = 5;

        /// <summary>走命令解析的执行类工具（同为 cmd.exe /d /c 执行面）。</summary>
        public static bool IsCommandTool(string toolName)
            => string.Equals(toolName, "run_command", StringComparison.OrdinalIgnoreCase)
            || string.Equals(toolName, "bg_run", StringComparison.OrdinalIgnoreCase);

        /// <summary>高危根命令（ZCode HIGH_RISK_ROOT + Windows 补充）：永不生成前缀规则、
        /// 旧首词通配对其失效——记住只存整条精确（评审 P0-14/P2-17）。</summary>
        public static readonly HashSet<string> HighRiskRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "powershell", "pwsh", "cmd", "bash", "sh", "zsh", "wsl", "cscript", "wscript",
            "mshta", "certutil", "bitsadmin", "rundll32", "regsvr32", "msiexec", "schtasks",
            "installutil", "del", "erase", "rd", "rmdir", "format", "diskpart", "netsh",
            "wmic",   // /format: XSL 面（评审 P2-17）：只存整条精确
        };

        /// <summary>子命令前缀注册表（ZCode 1.9MB 生成 trie 的手写小型替代）：
        /// 命令名 → (argv 起始段) → 稳定前缀；返回 null 表示只存整条精确。</summary>
        private static readonly Dictionary<string, string[]> PrefixRegistry =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["git"] = new[] { "status", "log", "diff", "show", "branch", "tag", "push", "pull",
                "fetch", "clone", "commit", "add", "checkout", "merge", "rebase", "stash",
                "remote", "rev-parse", "ls-files", "blame", "describe", "grep", "config",
                "restore", "switch", "reset", "clean", "cherry-pick", "revert", "init", "apply" },
            ["npm"] = new[] { "run", "install", "test", "ci", "publish", "uninstall", "update", "run-script" },
            ["dotnet"] = new[] { "build", "test", "run", "publish", "restore", "format", "pack" },
            ["pip"] = new[] { "install", "list", "show", "freeze", "uninstall" },
            ["reg"] = new[] { "query", "add", "delete" },
            ["sc"] = new[] { "query", "qc", "queryex", "start", "stop" },
            ["msbuild"] = new string[0],
        };

        // ── 单一分析源（评审 A2：能力/规则/建议三处复用同一次解析）──

        public static CommandAnalysis Analyze(string command) => ShellCommandParser.Parse(command);

        /// <summary>invocation 的归一化 subject（argv join，引号已剥；存取同源，评审 C7）。</summary>
        public static string Subject(CommandInvocation inv) => string.Join(" ", inv.Argv);

        /// <summary>非只读段（allow 规则需覆盖的对象；只读段免规则）。</summary>
        public static List<CommandInvocation> RequiredInvocations(CommandAnalysis a)
        {
            var list = new List<CommandInvocation>();
            if (a == null || !a.SafeForRules) return list;
            foreach (var inv in a.Invocations)
                if (!ReadonlyPolicy.InvocationReadOnly(inv)) list.Add(inv);
            return list;
        }

        // ── 规则匹配（RememberPatterns 对命令工具的判定）──

        /// <summary>allow 语义：解析不安全时仅整条精确可命中；安全时每个非只读段都须命中某条规则。</summary>
        public static bool AllowRulesMatch(List<string> patterns, string command)
        {
            if (patterns == null || patterns.Count == 0 || string.IsNullOrEmpty(command)) return false;
            var raw = command.Trim();
            var a = Analyze(command);
            if (!a.SafeForRules)
            {
                foreach (var rawP in patterns)
                {
                    if (string.IsNullOrEmpty(rawP)) continue;
                    var p = rawP;
                    if (p.StartsWith("=", StringComparison.Ordinal)) p = p.Substring(1);
                    else continue;   // 不安全时只认 =精确（单 token 旧首词对不安全命令不生效，评审 P0-14 门控）
                    if (string.Equals(p, raw, StringComparison.Ordinal)) return true;
                }
                return false;
            }
            var required = RequiredInvocations(a);
            if (required.Count == 0) return false;   // 全只读：由模式分支放行，不消费规则
            foreach (var inv in required)
            {
                var subject = Subject(inv);
                if (!patterns.Any(p => RuleMatchesSubject(p, subject))) return false;
            }
            return true;
        }

        /// <summary>spec 对单个 subject 的匹配（路由顺序见类注释）。</summary>
        public static bool RuleMatchesSubject(string pattern, string subject)
        {
            if (string.IsNullOrEmpty(pattern)) return true;
            if (pattern.StartsWith("=", StringComparison.Ordinal))
                return string.Equals(pattern.Substring(1), subject, StringComparison.Ordinal);
            if (pattern.EndsWith(":*", StringComparison.Ordinal))
            {
                var prefix = pattern.Substring(0, pattern.Length - 2);
                return string.Equals(subject, prefix, StringComparison.Ordinal)
                    || subject.StartsWith(prefix + " ", StringComparison.Ordinal)
                    || subject.StartsWith(prefix + "\t", StringComparison.Ordinal);
            }
            if (pattern.IndexOf('*') >= 0)
                return PermissionEvaluator.WildcardMatch(pattern, subject);
            if (pattern.IndexOfAny(new[] { ' ', '\t' }) >= 0)
                return string.Equals(pattern, subject, StringComparison.Ordinal);
            // 单 token：旧首词语义 + 安全门（单 invocation 由调用上下文保证此处 subject 级即命令名比对）
            return string.Equals(BasenameOf(subject), pattern, StringComparison.OrdinalIgnoreCase)
                && !HighRiskRoots.Contains(pattern);
        }

        /// <summary>subject 首词的归一化命令名（路径限定 → null）。</summary>
        private static string BasenameOf(string subject)
        {
            var first = subject;
            int sp = first.IndexOfAny(new[] { ' ', '\t' });
            if (sp >= 0) first = first.Substring(0, sp);
            if (first.StartsWith("/", StringComparison.Ordinal) || first.StartsWith("-", StringComparison.Ordinal)) return null;
            if (first.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) return null;
            if (first.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || first.EndsWith(".com", StringComparison.OrdinalIgnoreCase))
                first = first.Substring(0, first.Length - 4);
            return first.ToLowerInvariant();
        }

        // ── 建议规则（"允许并记住"沉淀的内容，ZCode buildSuggestedUpdates 同口径）──

        /// <summary>生成"允许并记住"的 pattern 列表（完整形态含工具前缀，直接入 RememberPatterns）：
        /// 命令工具 = ≤5 条 `run_command:pfx:*` 段级前缀 或 `run_command:=整条精确`（不安全/
        /// 含高危根命令时）；非命令工具 = [toolName]（整工具，旧语义）。只读命令返回空表
        /// （永不弹窗，无需沉淀）。</summary>
        public static List<string> BuildSuggestedPatterns(string toolName, string command)
        {
            if (!IsCommandTool(toolName)) return new List<string> { toolName };
            if (string.IsNullOrEmpty(command)) return new List<string> { toolName };
            var raw = command.Trim();
            var a = Analyze(command);
            if (!a.SafeForRules || a.HasRedirects) return Exact(toolName, raw);

            var required = RequiredInvocations(a);
            if (required.Count == 0) return new List<string>();   // 全只读：不弹窗、不沉淀
            if (required.Count > MaxSuggestedRules) return Exact(toolName, raw);

            var rules = new List<string>();
            foreach (var inv in required)
            {
                var pfx = StablePrefix(inv);
                if (pfx == null) return Exact(toolName, raw);   // 任一段不可前缀化（含高危根命令）→ 整条精确
                var rule = toolName + ":" + pfx + ":*";
                if (!rules.Contains(rule)) rules.Add(rule);
            }
            if (rules.Count == 0 || rules.Count > MaxSuggestedRules) return Exact(toolName, raw);
            return rules;
        }

        private static List<string> Exact(string toolName, string raw)
            => new List<string> { toolName + ":=" + raw };

        /// <summary>脚本动作深度特例（ZCode SCRIPT_ACTIONS 同口径）：npm run &lt;脚本&gt; /
        /// python -m &lt;模块&gt; 的第三个 token 是稳定标识，前缀一并纳入。</summary>
        private static readonly Dictionary<string, string[]> ScriptActionDepths =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["npm"] = new[] { "run", "run-script" },
            ["pnpm"] = new[] { "run" },
            ["yarn"] = new[] { "run" },
            ["bun"] = new[] { "run" },
            ["deno"] = new[] { "task" },
        };

        /// <summary>稳定前缀（ZCode resolveStableCommandPrefix）：剥包装无（cmd 无 env 前缀）→
        /// 命令名 ∈ 注册表且子命令 token 稳定 → "cmd sub"；高危根命令 → null（精确）。</summary>
        private static string StablePrefix(CommandInvocation inv)
        {
            if (inv.Argv.Count == 0) return null;
            var name = BasenameOf(Subject(inv));
            if (name == null || HighRiskRoots.Contains(name)) return null;
            string[] subs;
            if (!PrefixRegistry.TryGetValue(name, out subs)) return null;

            // python -m 模块 / python 脚本：-m 深度特例，脚本名不稳定 → 精确
            if (name == "python" || name == "py" || name == "python3")
            {
                if (inv.Argv.Count >= 3 && inv.Argv[1] == "-m" && StableToken(inv.Argv[2]))
                    return name + " -m " + inv.Argv[2];
                return null;
            }
            if (subs.Length == 0) return name;   // msbuild：仅命令名前缀
            if (inv.Argv.Count >= 2)
            {
                var sub = inv.Argv[1];
                if (!subs.Contains(sub, StringComparer.OrdinalIgnoreCase) || !StableToken(sub)) return null;
                // npm run <脚本>：脚本名纳入前缀（放行面=该脚本本身，不含其它脚本）
                string[] scriptActions;
                if (inv.Argv.Count >= 3 && ScriptActionDepths.TryGetValue(name, out scriptActions)
                    && scriptActions.Contains(sub, StringComparer.OrdinalIgnoreCase) && StableToken(inv.Argv[2]))
                    return name + " " + sub + " " + inv.Argv[2];
                return name + " " + sub;
            }
            return null;
        }

        private static bool StableToken(string token)
            => !string.IsNullOrEmpty(token)
            && !token.StartsWith("-", StringComparison.Ordinal) && !token.StartsWith("/", StringComparison.Ordinal)
            && token.IndexOfAny(new[] { ' ', '\t' }) < 0;

        /// <summary>从参数 JSON 取 command 字段（与 PermissionEvaluator.CommandString 同口径的本地副本）。</summary>
        public static string CommandString(string argsJson)
        {
            if (string.IsNullOrEmpty(argsJson)) return null;
            try
            {
                using (var doc = JsonDocument.Parse(argsJson))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                    if (!doc.RootElement.TryGetProperty("command", out var c) || c.ValueKind != JsonValueKind.String)
                        return null;
                    return c.GetString()?.Trim().TrimStart('"', '\'');
                }
            }
            catch { return null; }
        }
    }
}

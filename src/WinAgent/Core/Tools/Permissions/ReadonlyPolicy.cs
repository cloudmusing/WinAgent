using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace WinAgent.Core.Tools.Permissions
{
    /// <summary>
    /// Windows 原生命令只读策略表（ZCode bash-readonly-policy-* 的 cmd.exe 对应物，
    /// 2026-10-05 评审后定稿）。ZCode 模型：flag 白名单（带取值元数）+ 位置参数自由 +
    /// 逐命令专项判定；查不到 → 非只读（失败关闭）。重定向仅放行输入 / 流合并 / &gt; NUL。
    /// </summary>
    public static class ReadonlyPolicy
    {
        // ── 任意参数白名单（无写形态的查询命令；远程/动词型 flag 已在专项收紧）──
        private static readonly HashSet<string> AllowAnyArgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "whoami", "hostname", "ver", "vol", "type", "dir", "findstr", "where", "more",
            "fc", "comp", "echo", "sort", "qwinsta", "qprocess",
        };

        // ── flag 白名单表：token → 取值元数（0=无值，1=吃下一个 token）──
        private static readonly Dictionary<string, Dictionary<string, int>> SafeFlags =
            new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase)
        {
            // 远程/凭据 flag（/S /U /P /SERVER: /NODE:）与动词型（/release 等）一律不在表内 → 拒绝
            ["tasklist"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                { { "/v", 0 }, { "/svc", 0 }, { "/nh", 0 }, { "/fo", 1 }, { "/fi", 1 } },
            ["systeminfo"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                { { "/fo", 1 } },
            ["ipconfig"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                { { "/all", 0 } },
            ["netstat"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                { { "/a", 0 }, { "/n", 0 }, { "/o", 0 }, { "/r", 0 }, { "/s", 0 }, { "/e", 0 }, { "/p", 1 } },
            ["quser"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
            ["tree"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                { { "/f", 0 }, { "/a", 0 } },   // Unix tree -o 写文件形态：'-' 前缀永不入表 → 拒绝
            // powercfg 只读查询族（OS 维护一期，方案 §3）。/energy /sleepstudy /systemsleepdiagnostics
            // 生成 HTML 报告落盘、/h /change /import /export 改配置——写形态，永不入表。
            ["powercfg"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                { { "/query", 0 }, { "/q", 0 }, { "/list", 0 }, { "/l", 0 }, { "/a", 0 },
                  { "/availablesleepstates", 0 }, { "/aliases", 0 }, { "/devicequery", 0 } },
        };

        // ── 精确 argv（版本/环境探测 + OS 维护只读形态）──
        private static readonly List<string[]> ExactArgv = new List<string[]>
        {
            new[] { "node", "-v" }, new[] { "node", "--version" },
            new[] { "python", "-V" }, new[] { "python", "--version" },
            new[] { "git", "--version" },
            new[] { "dotnet", "--info" }, new[] { "dotnet", "--version" },
            new[] { "npm", "-v" }, new[] { "npm", "--version" },
            new[] { "java", "-version" }, new[] { "java", "-V" },
            // OS 维护一期（方案 §3）：sfc 只读校验；裸 net start=列服务（net start <svc> 启动服务
            // argc=3 不匹配 → 拒）。两者均需管理员，失败如实呈现，不是白名单问题。
            new[] { "sfc", "/verifyonly" },
            new[] { "net", "start" },
        };

        // wmic /format: 仅放行内置格式名（评审 P0-3：/format:URL/路径 = XSL 脚本执行 RCE）
        private static readonly HashSet<string> WmicBuiltinFormats = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "csv", "hform", "htable", "list", "rawxml", "table", "vform", "value" };

        // git 危险全局 flag（出现在子命令前 → 拒绝；比 ZCode 多拦 -c/-C 的语义保留）
        private static readonly HashSet<string> GitGlobalDangerous = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "-c", "-C", "--git-dir", "--work-tree", "--exec-path", "--namespace", "--bare",
              "--shallow-file", "--super-prefix", "--attr-source", "--config-env" };

        // git 只读子命令 → flag 白名单（未列 flag 一律拒绝：branch -f / tag -f / grep -O /
        // diff --output / log --format=%G 等全部落网，评审 P1-10）
        private static readonly Dictionary<string, Dictionary<string, int>> GitSubcommands =
            new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase)
        {
            ["status"] = Mk("-s", "-b", "-v", "--porcelain", "--long", "--short", "--branch",
                "--ignored", "-u:1", "--untracked-files:1"),
            ["log"] = Mk("-n:1", "--oneline", "--graph", "--decorate", "--all", "--date:1",
                "--pretty:1", "--format:1", "--stat", "-p", "--name-only", "--name-status",
                "--follow", "--abbrev-commit", "--max-count:1", "--since:1", "--until:1",
                "--author:1", "--grep:1", "-i", "--merges", "--no-merges", "--first-parent",
                "--skip:1", "--topo-order", "--reverse", "-u"),
            ["diff"] = Mk("--stat", "--name-only", "--name-status", "-p", "-u", "--cached",
                "--staged", "-M", "-C", "--numstat", "--shortstat", "--raw", "--summary",
                "--check", "--pretty:1", "--color-words", "--word-diff:1", "--base", "--ours",
                "--theirs", "--quiet"),
            ["show"] = Mk("--stat", "-p", "-s", "--name-only", "--format:1", "--pretty:1",
                "--oneline", "--decorate", "--no-patch"),
            ["branch"] = Mk("-a", "-r", "-v", "-vv", "--all", "--remotes", "--list",
                "--show-current", "--contains:1", "--format:1", "--sort:1"),
            ["tag"] = Mk("-l", "--list", "-n:1", "--sort:1", "--format:1", "--contains"),
            ["rev-parse"] = Mk("--short:1", "--verify", "--git-dir", "--show-toplevel",
                "--abbrev-ref", "--show-cdup", "--is-inside-work-tree", "--absolute-git-dir"),
            ["ls-files"] = Mk("-c", "--cached", "-o", "--others", "-m", "--modified", "--deleted",
                "-s", "--stage", "-u", "--killed", "-i", "--ignored", "--exclude-standard",
                "-z", "--full-name"),
            ["blame"] = Mk("-L:1", "-l", "-f", "--show-name", "-n", "--show-number", "-p",
                "--porcelain", "-w", "-M", "-C", "--date:1"),
            ["describe"] = Mk("--tags", "--all", "--long", "--abbrev:1", "--dirty", "--always"),
            ["grep"] = Mk("-i", "-n", "-w", "-c", "-l", "-h", "-E", "-F", "-P",
                "--fixed-strings", "--ignore-case", "--name-only", "-e:1", "--and", "--or",
                "--not", "-A:1", "-B:1", "-C:1", "--count"),
            ["config"] = Mk("--list", "-l", "--get:1", "--get-all:1", "--get-regexp:1",
                "--show-origin", "--show-scope", "-z", "--global", "--local"),
        };
        // git log/diff 的 -N（-5）与 -U<N> 数字短 flag 允许
        private static readonly Regex GitNumericFlag = new Regex(@"^-(\d+|U\d+)$", RegexOptions.Compiled);
        // git log/show --format/--pretty 里的 %G 签名族会拉起 gpg 进程（ZCode 同款拦截）
        private static readonly Regex GitSignatureFormat = new Regex(@"%G|%\(.\*?signature", RegexOptions.Compiled);

        // UNC 路径（\\server / //server，含 \\?\UNC\、\\.\）：网络目标，不放行（ZCode 同款正则）
        private static readonly Regex UncPath = new Regex(@"^(//|\\\\)[^/\\]", RegexOptions.Compiled);
        // wmic 别名/属性名：标识符形态（禁止 - / 开头的一切开关，除 /format:内置名）
        private static readonly Regex WmicWord = new Regex(@"^[A-Za-z0-9_,.]+$", RegexOptions.Compiled);
        // 粘连形态："ChassisTypes/format:list"（属性名直接跟 /format:内置名，用户实测命令形态）
        private static readonly Regex WmicGluedFormat = new Regex(@"^([A-Za-z0-9_,.]+)/format:(csv|hform|htable|list|rawxml|table|vform|value)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex WmicFormatBuiltin = new Regex(@"^/format:(csv|hform|htable|list|rawxml|table|vform|value)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static Dictionary<string, int> Mk(params string[] flags)
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in flags)
            {
                var sep = f.IndexOf(':');
                if (sep >= 0 && f.Substring(sep) == ":1") d[f.Substring(0, sep)] = 1;
                else d[f] = 0;
            }
            return d;
        }

        /// <summary>整条命令只读判定：解析安全 + 至少一条子命令 + 每条子命令都只读（ZCode 同款 all-段口径）。</summary>
        public static bool IsReadOnly(CommandAnalysis analysis)
        {
            if (analysis == null || !analysis.SafeForRules) return false;
            if (analysis.Invocations.Count == 0) return false;
            foreach (var inv in analysis.Invocations)
                if (!InvocationReadOnly(inv)) return false;
            return true;
        }

        /// <summary>单条子命令只读判定（公开给 RulePolicy 做"非只读段"过滤）。</summary>
        public static bool InvocationReadOnly(CommandInvocation inv)
        {
            if (inv == null || inv.Argv.Count == 0) return false;
            foreach (var r in inv.Redirects)
            {
                if (r.Op == ">&")   // 流合并（目标须为数字，与解析器 op 串一致）
                {
                    if (!IsDigits(r.Target)) return false;
                    continue;
                }
                if (r.Op == "<") { if (IsUnc(r.Target)) return false; continue; }   // 输入重定向
                // > / >>：仅 NUL（整串精确、忽略大小写、不修剪——nul.txt 是真实文件）
                if (r.Op == ">" || r.Op == ">>")
                {
                    if (!string.Equals(r.Target, "NUL", StringComparison.OrdinalIgnoreCase)) return false;
                    continue;
                }
                return false;
            }
            foreach (var a in inv.Argv)
                if (IsUnc(a)) return false;

            var name = Basename(inv.Argv[0]);
            if (name == null) return false;   // 路径限定名（C:\...\x.exe）→ 未知 → 拒绝

            // powershell/pwsh：内层脚本只读分析（2026-10-05 用户定稿补层——Windows 适配，
            // 超出 ZCode：ZCode 对外壳一律弹窗）。规则记忆不放开：仍是 HighRiskRoot=整条精确。
            if (name == "powershell" || name == "pwsh")
                return PowershellReadonlyPolicy.WrapperReadonly(inv.Argv);
            if (name == "git") return GitReadonly(inv.Argv);
            if (name == "wmic") return WmicReadonly(inv.Argv);
            if (name == "reg")
                return inv.Argv.Count >= 2 && string.Equals(inv.Argv[1], "query", StringComparison.OrdinalIgnoreCase)
                    && FlagsAllowed(inv.Argv, 2, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                        { { "/v", 1 }, { "/ve", 0 }, { "/s", 0 }, { "/f", 1 }, { "/k", 0 }, { "/d", 0 },
                          { "/t", 1 }, { "/c", 0 }, { "/e", 0 }, { "/se", 1 }, { "/ie", 0 }, { "/te", 0 } });
            if (name == "sc")
                return inv.Argv.Count >= 2 && IsOneOf(inv.Argv[1], "query", "qc", "queryex", "showsid");
            if (name == "date" || name == "time")
                return inv.Argv.Count == 2 && string.Equals(inv.Argv[1], "/t", StringComparison.OrdinalIgnoreCase);
            if (name == "cd" || name == "chdir")
                return inv.Argv.Count <= 2;   // ZCode cd 口径
            if (MaintenanceReadonly(inv.Argv, name)) return true;   // OS 维护一期专项（方案 §3）

            foreach (var exact in ExactArgv)
            {
                if (exact.Length != inv.Argv.Count) continue;
                // argv[0] 过 Basename 归一：sfc.exe /verifyonly 与 sfc /verifyonly 同放行
                // （原词比较误拒制造摩擦，会诱导模型改走 powershell 包装——安全评审 P2-7）
                bool ok = string.Equals(Basename(inv.Argv[0]), exact[0], StringComparison.OrdinalIgnoreCase);
                for (int i = 1; ok && i < exact.Length; i++)
                    if (!string.Equals(exact[i], inv.Argv[i], StringComparison.OrdinalIgnoreCase)) ok = false;
                if (ok) return true;
            }

            if (AllowAnyArgs.Contains(name)) return true;
            Dictionary<string, int> flags;
            if (SafeFlags.TryGetValue(name, out flags))
                return FlagsAllowed(inv.Argv, 1, flags);
            return false;
        }

        // ── OS 维护一期（方案 §3）：诊断命令专项白名单 ──────────────────
        // 冒号粘连 flag（/fo:csv 形态）只在下列专项内拆分——通用 FlagsAllowed 只按 '=' 拆，
        // 把冒号拆分散进通用层等于给全部命令开 /flag:value 面（安全评审 P1-2 钉死）。
        // 0 元 flag 带粘值一律拒。查不到 → 拒（失败关闭不变）。
        private static readonly Regex DriveLetterArg = new Regex(@"^[A-Za-z]:\\?$", RegexOptions.Compiled);
        private static readonly Regex LocalDrivePath = new Regex(@"^[A-Za-z]:\\", RegexOptions.Compiled);

        private static bool MaintenanceReadonly(List<string> argv, string name)
        {
            switch (name)
            {
                case "schtasks":
                {
                    // 强制子命令 /query；随后仅 /fo（值 csv|list|table）/v /nh；
                    // /create /delete /change 是动词型子命令（argv[1] 闸死）；/s /u /p（远程/凭据）不在表=拒
                    if (argv.Count < 2 || !string.Equals(argv[1], "/query", StringComparison.OrdinalIgnoreCase)) return false;
                    for (int i = 2; i < argv.Count; i++)
                    {
                        string flag, value; SplitColon(argv[i], out flag, out value);
                        if (string.Equals(flag, "/v", StringComparison.OrdinalIgnoreCase) && value == null) continue;
                        if (string.Equals(flag, "/nh", StringComparison.OrdinalIgnoreCase) && value == null) continue;
                        if (string.Equals(flag, "/fo", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!NextValue(ref i, argv, ref value)) return false;
                            if (!IsOneOf(value, "csv", "list", "table")) return false;
                            continue;
                        }
                        return false;
                    }
                    return true;
                }
                case "wevtutil":
                {
                    // 子命令仅 qe|q|query-events（查询）；cl/epl/sl/al/im/um 写形态子命令被 argv[1] 闸死；
                    // /sbm（写书签文件）/bm（读任意路径）/uni/lf/sq 永不入表（安全评审 P2-5）
                    if (argv.Count < 2 || !IsOneOf(argv[1], "qe", "q", "query-events")) return false;
                    int logNames = 0;
                    for (int i = 2; i < argv.Count; i++)
                    {
                        var t = argv[i];
                        if (!t.StartsWith("/", StringComparison.Ordinal)) { if (++logNames > 1) return false; continue; }
                        string flag, value; SplitColon(t, out flag, out value);
                        if (string.Equals(flag, "/f", StringComparison.OrdinalIgnoreCase))
                        { if (!NextValue(ref i, argv, ref value)) return false; if (!IsOneOf(value, "xml", "text", "renderedxml")) return false; continue; }
                        if (string.Equals(flag, "/c", StringComparison.OrdinalIgnoreCase))
                        { if (!NextValue(ref i, argv, ref value)) return false; if (!IsDigits(value)) return false; continue; }
                        if (string.Equals(flag, "/rd", StringComparison.OrdinalIgnoreCase))
                        { if (!NextValue(ref i, argv, ref value)) return false; if (!IsBool(value)) return false; continue; }
                        if (string.Equals(flag, "/e", StringComparison.OrdinalIgnoreCase))
                        { if (value != null && !IsBool(value)) return false; continue; }   // /e[:true|false] 包根元素，只读
                        if (string.Equals(flag, "/q", StringComparison.OrdinalIgnoreCase) ||   // XPath（查询参数是 /q 不是 /e，跨版本评审③）
                            string.Equals(flag, "/l", StringComparison.OrdinalIgnoreCase))
                        { if (value == null && !NextValue(ref i, argv, ref value)) return false; continue; }   // 取值自由（查询串/locale）
                        return false;
                    }
                    return true;
                }
                case "driverquery":
                case "getmac":
                {
                    // 查询型工具；仅 /v /nh /fo（值 csv|table|list；driverquery 另收 text）；
                    // /s /u /p（远程/凭据）不在表=拒；getmac 无 /nh。位置参数保守全拒。
                    for (int i = 1; i < argv.Count; i++)
                    {
                        var t = argv[i];
                        if (!t.StartsWith("/", StringComparison.Ordinal)) return false;
                        string flag, value; SplitColon(t, out flag, out value);
                        if (string.Equals(flag, "/v", StringComparison.OrdinalIgnoreCase) && value == null) continue;
                        if (name == "driverquery" && string.Equals(flag, "/nh", StringComparison.OrdinalIgnoreCase) && value == null) continue;
                        if (string.Equals(flag, "/fo", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!NextValue(ref i, argv, ref value)) return false;
                            if (name == "driverquery" && IsOneOf(value, "csv", "table", "list", "text")) continue;
                            if (IsOneOf(value, "csv", "table", "list")) continue;
                            return false;
                        }
                        return false;
                    }
                    return true;
                }
                case "arp":
                {
                    // 仅 -a/-g（含 / 形态）；最多一个位置参数（IP）；-s/-d（写/删 ARP 项）不在表=拒
                    int pos = 0;
                    for (int i = 1; i < argv.Count; i++)
                    {
                        var t = argv[i];
                        if (!t.StartsWith("-", StringComparison.Ordinal) && !t.StartsWith("/", StringComparison.Ordinal))
                        { if (++pos > 1) return false; continue; }
                        if (!IsOneOf(t, "-a", "-g", "/a", "/g") || t.IndexOf(':') >= 0) return false;
                    }
                    return true;
                }
                case "route":
                    // route print [目的地|-4|-6…]：写动词（add/delete/change）被 argv[1] 闸死
                    return argv.Count >= 2 && string.Equals(argv[1], "print", StringComparison.OrdinalIgnoreCase);
                case "bcdedit":
                {
                    // 仅 /enum（含 /v）；/store /set /deletevalue /import /export 等写形态 flag 全拒；
                    // 位置参数 {current}/{fw}/guid 自由。需管理员（非提权时报错如实呈现）
                    if (argv.Count < 2 || !string.Equals(argv[1], "/enum", StringComparison.OrdinalIgnoreCase)) return false;
                    for (int i = 2; i < argv.Count; i++)
                    {
                        var t = argv[i];
                        if (string.Equals(t, "/v", StringComparison.OrdinalIgnoreCase)) continue;
                        if (t.StartsWith("/", StringComparison.Ordinal) || t.StartsWith("-", StringComparison.Ordinal)) return false;
                    }
                    return true;
                }
                case "chkdsk":
                    // 裸（cwd 盘只读扫描）或恰一个盘符位置参数；/f /r /x /b /spotfix（写/修形态）全拒
                    if (argv.Count == 1) return true;
                    return argv.Count == 2 && DriveLetterArg.IsMatch(argv[1]);
                case "defrag":
                {
                    // /D 碎片整理是默认操作（defrag C: 零 flag=真写，安全评审 P0-1）——强制 /A 在场；
                    // flags ⊆ {/A /U /V}（无值 flag，粘值拒）；恰一个盘符位置参数（/C /E 多盘形态拒）
                    bool hasA = false; int drives = 0;
                    for (int i = 1; i < argv.Count; i++)
                    {
                        var t = argv[i];
                        if (!t.StartsWith("/", StringComparison.Ordinal))
                        { if (!DriveLetterArg.IsMatch(t)) return false; drives++; continue; }
                        if (t.IndexOf(':') >= 0) return false;   // 0 元 flag 粘值拒
                        if (string.Equals(t, "/A", StringComparison.OrdinalIgnoreCase)) { hasA = true; continue; }
                        if (string.Equals(t, "/U", StringComparison.OrdinalIgnoreCase) || string.Equals(t, "/V", StringComparison.OrdinalIgnoreCase)) continue;
                        return false;
                    }
                    return hasA && drives == 1;
                }
                case "dism":
                {
                    // 四组静态只读组合逐 token 精确 + /get-wiminfo 专项（值级校验）；
                    // /apply /commit /cleanup-image /startcomponentcleanup 等写形态组合不在表=拒
                    string[][] allowed =
                    {
                        new[] { "/online", "/cleanup-image", "/analyzecomponentstore" },
                        new[] { "/online", "/get-packages" },
                        new[] { "/online", "/get-features" },
                        new[] { "/online", "/get-currentedition" },
                    };
                    foreach (var combo in allowed)
                    {
                        if (combo.Length != argv.Count - 1) continue;
                        bool ok = true;
                        for (int i = 0; i < combo.Length; i++)
                            if (!string.Equals(argv[i + 1], combo[i], StringComparison.OrdinalIgnoreCase)) { ok = false; break; }
                        if (ok) return true;
                    }
                    // dism /get-wiminfo /wimfile:<本地盘符路径>：UNC 拦截须在值子串级做——
                    // 全局 UncPath 只匹配 token 开头，藏不进冒号 flag 值里（安全评审 P1-2b）
                    if (argv.Count == 3
                        && string.Equals(argv[1], "/get-wiminfo", StringComparison.OrdinalIgnoreCase)
                        && argv[2].StartsWith("/wimfile:", StringComparison.OrdinalIgnoreCase))
                    {
                        var wim = argv[2].Substring("/wimfile:".Length);
                        return wim.Length > 0 && !IsUnc(wim) && LocalDrivePath.IsMatch(wim);
                    }
                    return false;
                }
            }
            return false;
        }

        /// <summary>拆冒号粘连 flag：/fo:csv → ("/fo","csv")；无冒号 → (token,null)。</summary>
        private static void SplitColon(string token, out string flag, out string value)
        {
            int c = token.IndexOf(':');
            if (c >= 0) { flag = token.Substring(0, c); value = token.Substring(c + 1); }
            else { flag = token; value = null; }
        }

        /// <summary>取值 flag 的空格形态吃下一个 token；粘连值已在场则直用。i 走到取值 token。</summary>
        private static bool NextValue(ref int i, List<string> argv, ref string value)
        {
            if (value != null) return true;
            if (i + 1 >= argv.Count) return false;
            i++;
            value = argv[i];
            return true;
        }

        private static bool IsBool(string s)
            => string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(s, "false", StringComparison.OrdinalIgnoreCase);

        private static bool GitReadonly(List<string> argv)
        {
            if (argv.Count < 2) return false;
            // 全局危险 flag（子命令前的 -c/-C 等）
            for (int i = 1; i < argv.Count; i++)
            {
                var t = argv[i];
                if (!t.StartsWith("-", StringComparison.Ordinal)) break;   // 到子命令为止
                if (GitGlobalDangerous.Contains(t)) return false;
            }
            // %G 签名格式族（--format/--pretty 值里）拉起 gpg → 拒绝
            foreach (var t in argv)
                if (GitSignatureFormat.IsMatch(t)) return false;

            var sub = argv[1];
            if (sub == "remote")
                return argv.Count == 2
                    || (argv.Count == 3 && IsOneOf(argv[2], "-v", "--verbose"));
            if (sub == "stash")
                return argv.Count == 2 || IsStashList(argv);   // git stash（列表）| git stash list

            Dictionary<string, int> flags;
            if (!GitSubcommands.TryGetValue(sub, out flags)) return false;
            for (int i = 2; i < argv.Count; i++)
            {
                var t = argv[i];
                if (!t.StartsWith("-", StringComparison.Ordinal)) continue;   // 位置参数自由
                if (GitNumericFlag.IsMatch(t)) continue;                      // log -5 / diff -U3
                int arity;
                if (!flags.TryGetValue(t, out arity)) return false;           // 未列 flag → 拒绝
                if (arity == 1) i++;                                          // 吃掉取值
            }
            return true;
        }

        private static bool IsStashList(List<string> argv)
            => argv.Count == 3 && string.Equals(argv[2], "list", StringComparison.OrdinalIgnoreCase);

        private static bool WmicReadonly(List<string> argv)
        {
            // wmic [全局开关] 别名 动词 …——全局开关（/output: /node: /user: /interactive）全禁：
            // 别名必须是纯标识符；动作=get；其后仅属性名与 /format:内置名（评审 P0-3）
            if (argv.Count < 3) return false;
            if (!WmicWord.IsMatch(argv[1])) return false;
            if (!string.Equals(argv[2], "get", StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = 3; i < argv.Count; i++)
            {
                var t = argv[i];
                if (t.StartsWith("/", StringComparison.Ordinal) || t.StartsWith("-", StringComparison.Ordinal))
                {
                    if (!WmicFormatBuiltin.IsMatch(t)) return false;
                    continue;
                }
                if (!WmicWord.IsMatch(t) && !WmicGluedFormat.IsMatch(t)) return false;
            }
            return true;
        }

        /// <summary>flag 白名单校验：/ 或 - 开头的 token 必须在表内（带元数），位置参数自由。</summary>
        private static bool FlagsAllowed(List<string> argv, int startIndex, Dictionary<string, int> flags)
        {
            for (int i = startIndex; i < argv.Count; i++)
            {
                var t = argv[i];
                if (!t.StartsWith("/", StringComparison.Ordinal) && !t.StartsWith("-", StringComparison.Ordinal))
                    continue;   // 位置参数
                // --flag=value 自包含
                var eq = t.IndexOf('=');
                var flagName = eq >= 0 ? t.Substring(0, eq) : t;
                int arity;
                if (!flags.TryGetValue(flagName, out arity)) return false;
                if (arity == 1 && eq < 0) i++;
            }
            return true;
        }

        private static bool IsOneOf(string value, params string[] set)
        {
            foreach (var s in set)
                if (string.Equals(value, s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var c in s) if (c < '0' || c > '9') return false;
            return true;
        }

        private static bool IsUnc(string value)
            => !string.IsNullOrEmpty(value) && UncPath.IsMatch(value);

        /// <summary>命令名归一：接受裸名与 name.exe/.com（同一二进制）；路径限定名返回 null（未知 → 拒绝）。</summary>
        private static string Basename(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            if (token.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) return null;
            var name = token;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".com", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);
            return name.ToLowerInvariant();
        }
    }
}

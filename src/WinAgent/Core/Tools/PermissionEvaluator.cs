using System;
using System.Linq;
using System.Text.Json;
using WinAgent.Core.Configuration;
using WinAgent.Core.Configuration;
using WinAgent.Core.Tools.Permissions;

namespace WinAgent.Core.Tools
{
    /// <summary>
    /// 权限决策纯逻辑求值器（2026-10-05 照抄 ZCode 定稿，机制见 docs/permission-zcode-port.md）。
    /// 无副作用,可单元测试。输入:工具名 + attribute 元数据 + 配置(+本次调用参数)。
    /// 输出:Allow/Ask/Deny + 原因(供弹窗/日志展示)。
    ///
    /// 决策链（ZCode service.ts 同构；有意偏离：config deny 恒最先，不抄 yolo-先于-deny）：
    ///   deny(config) > AlwaysAsk 门 > read-only 模式（只读能力放行，其余拒绝=ZCode plan）
    ///   > auto 全放行 > Ask(config) > Allow(会话，仅非命令工具) > Allow(config)
    ///   > RememberPatterns（命令工具=段级规则：每个非只读段命中；只读段免规则）
    ///   > 旧配置双开关 | auto-edit > build（只读能力放行，其余弹审批）。
    ///
    /// 能力自报制（ZCode bash.ts 同款）：run_command/bg_run 每次调用经
    /// RulePolicy.Analyze + ReadonlyPolicy 判定是否只读（cmd 原生命令白名单）；
    /// powershell/cmd 等外壳命令永远不自报只读（严格照抄口径）。
    /// 本地功能(IsLocalExecution)在此方法之前由 ToolDispatcher 短路,不进入此处。
    /// </summary>
    public static class PermissionEvaluator
    {
        /// <summary>
        /// 对一次工具调用求权限决策。返回 Allow/Ask/Deny 及原因(reason 仅 Ask/Deny 有意义)。
        /// argsJson：本次调用参数（RememberPatterns 的命令规则匹配用；null=无参数场景）。
        /// sessionPermissions 来自 ToolExecutionContext.GetSessionPermissions(workbookKey)，
        /// 是进程级内存表（不持久化），关闭工作簿时清空。
        /// </summary>
        public static PermissionDecision Evaluate(
            string toolName,
            AgentToolAttribute attr,
            IConfigProvider config,
            out string reason,
            out string actionLabel,
            Configuration.PermissionConfig sessionPermissions = null,
            string argsJson = null)
        {
            reason = "";
            // 人话动作描述（供弹窗标题用，替代裸函数名）。attr 可能为 null（模型幻觉未注册的工具名），防御。
            actionLabel = attr == null ? "执行操作"
                        : (attr.Destructive ? "执行不可逆操作" : (attr.NeedsWrite ? "执行写入操作" : "执行操作"));

            // ── 能力自报（run_command/bg_run）：单一分析源 RulePolicy.Analyze，
            //    能力判定/规则匹配/建议规则三处复用同一次解析（评审 A2）──
            bool isCmdTool = RulePolicy.IsCommandTool(toolName);
            string cmdRisk = null;
            bool cmdReadOnly = false;
            if (isCmdTool)
            {
                var cmd = RulePolicy.CommandString(argsJson);
                var analysis = RulePolicy.Analyze(cmd);
                cmdReadOnly = ReadonlyPolicy.IsReadOnly(analysis);
                var cls = ClassifyCommand(cmd, out var clsRisk);
                if (cmdReadOnly)
                {
                    actionLabel = "执行只读命令";
                }
                else
                {
                    // 标签派生（评审 A5）：ClassifyCommand 判"只读"但策略未放行 → 中性标签，
                    // 不再出现"说是只读却又要确认"的观感矛盾。
                    if (cls == "执行只读命令") cls = "执行命令";
                    if (cls != null) actionLabel = cls;
                    if (analysis != null && !analysis.SafeForRules)
                        cmdRisk = "命令包含变量/命令替换或未支持的语法，无法静态判定影响，请审查后确认。";
                    else if (analysis != null)
                    {
                        var firstUnknown = RulePolicy.RequiredInvocations(analysis).FirstOrDefault();
                        cmdRisk = firstUnknown != null
                            ? "命令段「" + TruncateSubject(RulePolicy.Subject(firstUnknown)) + "」未命中只读策略，需确认。"
                            : (clsRisk ?? "未能静态判定为只读，请审查命令内容后确认。");
                    }
                    else cmdRisk = clsRisk;
                }
            }

            // 0. 全局 config 规则（deny > ask > allow）——必须先于会话级 Allow，
            //    否则会话"允许并记住"会覆盖全局 deny（与类注释"Deny > Ask > Allow"矛盾）。
            var perms = config?.Permissions;
            if (perms != null)
            {
                // deny 优先不可逆(一条 deny 永远不能被 allow 取消)
                if (perms.Deny != null && perms.Deny.Contains(toolName))
                {
                    reason = $"工具 '{toolName}' 在拒绝名单中。";
                    return PermissionDecision.Deny;
                }
            }

            // 0.8 AlwaysAsk 门（ZCode alwaysAsk：ask 压过一切放行分支；唯 config deny（上方）能压住）。
            if (attr != null && attr.AlwaysAsk)
            {
                reason = "⚠️ 高危操作（不可逆且波及面大），每次都必须确认。";
                return PermissionDecision.Ask;
            }

            var agentCfg = config as Configuration.AgentConfig;
            string mode = agentCfg != null ? (agentCfg.PermissionMode ?? "") : "";

            // 0.9 SystemDomain 门（OS 维护 P2，2026-10-06）：系统域写（服务/计划任务/注册表/还原点）。
            // 门在一切放行分支（auto 全放行/Ask(config)/会话 Allow/config Allow/记忆模式——全在下方）
            // 之前：任何档位含 GUI auto 全放行都弹卡；read-only 档不放门、落到只读分支自然 Deny。
            // 唯一开口 = AllowSystemWrites（headless --allow-system 进程内置位，[JsonIgnore] 不入盘，
            // GUI 永无此开关）。配套：MainWindow 对 SystemDomain 工具豁免"允许并记住"（门在前，
            // 记忆永不沉淀——镜像 AlwaysAsk 豁免）；headless 回调另有 SystemDomain 拦截（auto 档
            // 的 AUTO-ALLOW 之前 Deny）。
            if (attr != null && attr.SystemDomain
                && !string.Equals(mode, "read-only", StringComparison.OrdinalIgnoreCase)
                && !(agentCfg != null && agentCfg.AllowSystemWrites))
            {
                reason = "🛡 系统配置写操作（服务/计划任务/注册表/还原点）——执行前会自动留存证文件供回滚，请逐条确认。";
                return PermissionDecision.Ask;
            }

            // 0.95 StrongAsk 门（SQL 工作台 P1，2026-10-23）：外部活资产写（当前=sql_execute 以
            // 用户连接身份写数据库）。与 0.9 SystemDomain 同位机制但**无受控开口**：任何档位
            // （含 auto 全放行、记忆/会话/config 放行——全在下方）都弹卡；read-only 档不放门、
            // 落只读分支自然 Deny。headless 侧回调另有 StrongAsk 拦截（auto 档 AUTO-ALLOW 之前
            // Deny，--allow-system 不覆盖）。配套：MainWindow 对 StrongAsk 豁免"允许并记住"
            // （记忆永不沉淀——镜像 SystemDomain 豁免）。
            if (attr != null && attr.StrongAsk
                && !string.Equals(mode, "read-only", StringComparison.OrdinalIgnoreCase))
            {
                // v4 §4.4 评审安全 P0：按 Category 通用主体（旧文案硬编码"对数据库执行/完整 SQL"——
                // term_send 的"终端输入"类目显示数据库措辞=审批卡语义失真）
                reason = string.IsNullOrEmpty(attr.StrongAskCategory)
                    ? "🛡 外部资产写操作——以用户的身份执行，任何权限档位都需逐条确认。"
                    : "🛡 " + attr.StrongAskCategory + "——以用户的身份执行，任何权限档位都需逐条确认（完整参数见预览）。";
                return PermissionDecision.Ask;
            }

            // 1. 只读模式（=ZCode plan 分支）：只读能力放行——含命令级只读（行为变化 #11：
            //    旧版对 NeedsWrite 工具一票否决，连 git status 都拒）；其余拒绝（ZCode plan=deny）。
            if (string.Equals(mode, "read-only", StringComparison.OrdinalIgnoreCase))
            {
                if ((attr != null && attr.IsReadOnly) || cmdReadOnly)
                {
                    reason = "";
                    return PermissionDecision.Allow;
                }
                reason = "当前为只读权限模式，写入/修改类操作被拒绝（只读命令已放行）。可用输入面板工具栏的权限药丸切换模式。";
                return PermissionDecision.Deny;
            }

            // 2. auto（ZCode yolo）全放行（deny 名单与 AlwaysAsk 已在上方拦截）。
            if (string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase))
            {
                reason = "";
                return PermissionDecision.Allow;
            }

            if (perms != null)
            {
                // ask
                if (perms.Ask != null && perms.Ask.Contains(toolName))
                {
                    reason = cmdRisk ?? RiskDescription(attr);
                    return PermissionDecision.Ask;
                }

                // 1.5 会话级 Allow——仅非命令工具整工具放行（评审 A1/C3：命令工具的
                // "允许并记住"不再整工具免检，否则会话内架空"记住=段级规则/整条精确"）。
                if (!isCmdTool && sessionPermissions?.Allow != null && sessionPermissions.Allow.Contains(toolName))
                    return PermissionDecision.Allow;

                // allow
                if (perms.Allow != null && perms.Allow.Contains(toolName))
                {
                    return PermissionDecision.Allow;
                }

                // 1.8 记住的参数模式（跨会话持久）：命令工具走段级规则（RulePolicy 路由
                // 前缀 :* / 通配 / =精确 / 旧首词（高危根命令已失效）；其余工具维持旧语义。
                if (RememberMatches(perms.RememberPatterns, toolName, argsJson))
                    return PermissionDecision.Allow;
            }

            // 兜底：config 为 null（独立运行/测试）或 perms 整段未命中时，会话 Allow 仍应生效（非命令工具）。
            if (!isCmdTool && sessionPermissions?.Allow != null && sessionPermissions.Allow.Contains(toolName))
                return PermissionDecision.Allow;

            // 2. 权限模式层：null/空 = 旧配置 → 双开关兼容路径（不改变 WinAgent 行为）。
            if (string.IsNullOrEmpty(mode))
                return EvaluateByAttribute(attr, config, cmdRisk, cmdReadOnly, out reason);
            // 自动编辑（ZCode edit 档）：文件编辑类工具放行，其余照「变更前确认」口径问——
            // 自动编辑 ≠ 放开一切，命令执行/删除不在放行之列。
            if (string.Equals(mode, "auto-edit", StringComparison.OrdinalIgnoreCase))
            {
                if (attr != null && attr.FileEdit)
                {
                    reason = "";
                    return PermissionDecision.Allow;
                }
                if (attr != null && attr.IsReadOnly)
                {
                    reason = "";
                    return PermissionDecision.Allow;
                }
                if (cmdReadOnly)
                {
                    reason = "";
                    return PermissionDecision.Allow;   // 命令级只读放行（ZCode acceptEdits 同口径）
                }
                reason = attr != null && attr.Destructive
                    ? "⚠️ 不可逆操作（删除/覆盖等），可能无法撤销。"
                    : "自动编辑模式下，命令执行等非文件编辑操作仍需确认。";
                return PermissionDecision.Ask;
            }
            // workspace-write（默认，ZCode build 档「变更前确认」）：只读放行，写/危险一律弹审批。
            // 只读含两级：工具级（attr.IsReadOnly）+ 命令级（cmdReadOnly——run_command 按命令内容
            // 分段白名单判定，ZCode/Claude Code Bash 同款：读命令不再弹审批）。
            if (attr != null && attr.IsReadOnly)
            {
                reason = "";
                return PermissionDecision.Allow;
            }
            if (cmdReadOnly)
            {
                reason = "";
                return PermissionDecision.Allow;
            }
            reason = cmdRisk ?? (attr != null && attr.Destructive
                ? "⚠️ 不可逆操作（删除/覆盖等），可能无法撤销。"
                : "将写入/修改文件或数据。");
            return PermissionDecision.Ask;
        }

        /// <summary>记忆模式匹配（2026-10-05 照抄定稿）：
        /// 命令工具（run_command/bg_run）→ RulePolicy.AllowRulesMatch（段级规则：每个非只读段
        /// 命中；spec 路由 pfx:* / 通配 / =精确 / 旧首词（高危根命令失效））。
        /// 其余工具维持旧语义：整工具｜工具名通配｜路径通配/等值。</summary>
        public static bool RememberMatches(System.Collections.Generic.List<string> patterns, string toolName, string argsJson)
        {
            if (patterns == null || patterns.Count == 0 || string.IsNullOrEmpty(toolName)) return false;
            if (RulePolicy.IsCommandTool(toolName))
            {
                var specs = new System.Collections.Generic.List<string>();
                foreach (var p in patterns)
                {
                    if (string.IsNullOrEmpty(p)) continue;
                    int sep = p.IndexOf(':');
                    string toolPart = sep < 0 ? p : p.Substring(0, sep);
                    string spec = sep < 0 ? null : p.Substring(sep + 1).Trim();
                    if (!ToolPartMatches(toolPart, toolName)) continue;
                    if (sep < 0 || spec.Length == 0) return true;   // 整工具规则（"run_command"/"tool:"）
                    specs.Add(spec);
                }
                return RulePolicy.AllowRulesMatch(specs, RulePolicy.CommandString(argsJson));
            }
            foreach (var p in patterns)
            {
                if (string.IsNullOrEmpty(p)) continue;
                int sep2 = p.IndexOf(':');
                string toolPart2 = sep2 < 0 ? p : p.Substring(0, sep2);
                string spec2 = sep2 < 0 ? null : p.Substring(sep2 + 1).Trim();
                if (!ToolPartMatches(toolPart2, toolName)) continue;
                if (sep2 < 0 || spec2.Length == 0) return true;   // 整工具（"fs_write"/"tool:"）
                string subject = PathString(argsJson);
                if (subject == null) continue;
                if (spec2.IndexOf('*') >= 0)
                    return WildcardMatch(spec2, subject);   // "src/*"
                if (string.Equals(subject, spec2, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>工具名段匹配：无 * 精确等值；带 * 通配（"fs_*" 命中 fs_write）。</summary>
        private static bool ToolPartMatches(string toolPart, string toolName)
        {
            if (string.IsNullOrEmpty(toolPart)) return false;
            return toolPart.IndexOf('*') >= 0
                ? WildcardMatch(toolPart, toolName)
                : string.Equals(toolPart, toolName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>ZCode wildcardToRegExp 同款：* → .*，整串锚定；其余字符按字面。</summary>
        public static bool WildcardMatch(string pattern, string text)
        {
            if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(text)) return false;
            var sb = new System.Text.StringBuilder("^");
            int start = 0;
            int star;
            while ((star = pattern.IndexOf('*', start)) >= 0)
            {
                sb.Append(System.Text.RegularExpressions.Regex.Escape(pattern.Substring(start, star - start)));
                sb.Append(".*");
                start = star + 1;
            }
            sb.Append(System.Text.RegularExpressions.Regex.Escape(pattern.Substring(start)));
            sb.Append("$");
            try
            {
                return System.Text.RegularExpressions.Regex.IsMatch(text, sb.ToString(),
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>从参数 JSON 取 command 字段原文（整条命令；取不到返回 null）。</summary>
        private static string CommandString(string argsJson)
        {
            return StringProperty(argsJson, "command")?.Trim().TrimStart('"', '\'');
        }

        /// <summary>从参数 JSON 取 path/file/dir/directory/target 里第一个字符串参数（路径类主体）。</summary>
        private static string PathString(string argsJson)
        {
            foreach (var key in new[] { "path", "file", "dir", "directory", "target" })
            {
                var v = StringProperty(argsJson, key);
                if (!string.IsNullOrEmpty(v)) return v.Trim().TrimStart('"', '\'');
            }
            return null;
        }

        private static string StringProperty(string argsJson, string name)
        {
            if (string.IsNullOrEmpty(argsJson)) return null;
            try
            {
                using (var doc = JsonDocument.Parse(argsJson))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                    if (!doc.RootElement.TryGetProperty(name, out var c) || c.ValueKind != JsonValueKind.String)
                        return null;
                    return c.GetString();
                }
            }
            catch { return null; }
        }

        /// <summary>从工具参数 JSON 里取 command 字段首词（BuildRememberPattern 用；取不到返回 null）。</summary>
        private static string FirstCommandToken(string argsJson)
        {
            var s = CommandString(argsJson);
            if (string.IsNullOrEmpty(s)) return null;
            int sp = s.IndexOfAny(new[] { ' ', '\t' });
            return sp < 0 ? s : s.Substring(0, sp);
        }

        /// <summary>「允许并记住」沉淀的模式串（旧接口，非命令工具用）：
        /// 命令工具请改用 RulePolicy.BuildSuggestedPatterns（段级前缀规则/整条精确）。
        /// 这里对命令工具返回整工具名仅为旧调用兜底——MainWindow 已不再走此路径。</summary>
        public static string BuildRememberPattern(string toolName, string argsJson)
        {
            if (string.Equals(toolName, "run_command", StringComparison.OrdinalIgnoreCase))
            {
                var cmd = FirstCommandToken(argsJson);
                if (!string.IsNullOrEmpty(cmd)) return "run_command:" + cmd.ToLowerInvariant();
            }
            return toolName;
        }

        /// <summary>弹窗理由里的命令段截断（48 字符，码点安全由简单 Substring 近似——命令段以 ASCII 为主）。</summary>
        private static string TruncateSubject(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= 48) return s ?? "";
            return s.Substring(0, 45) + "…";
        }

        /// <summary>基于 attribute 三分 + 开关的默认决策（旧配置兼容路径，WinAgent 宿主沿用）。
        /// cmdRisk：命令级风险文案；cmdReadOnly：命令级只读（能力自报），Tier1 放行一并覆盖。</summary>
        private static PermissionDecision EvaluateByAttribute(
            AgentToolAttribute attr, IConfigProvider config, string cmdRisk, bool cmdReadOnly, out string reason)
        {
            // attr == null:模型幻觉了未注册的工具名。保守 Ask,而不是 NRE 或放行。
            if (attr == null)
            {
                reason = "工具未声明安全等级，请确认后执行。";
                return PermissionDecision.Ask;
            }

            // Tier1 只读:永不打扰(无论开关状态)——含命令级只读（ZCode 能力自报同口径）
            if (attr.IsReadOnly || cmdReadOnly)
            {
                reason = "";
                return PermissionDecision.Allow;
            }

            // config 为 null 时(不应发生,但防御):危险/写工具保守 Ask
            bool writeOn = config?.EnableWriteOperations ?? false;
            bool destructiveOn = config?.EnableDestructiveOperations ?? false;

            // Tier3 危险:开关开=Allow(信任开关)/ 关=Ask
            if (attr.Destructive)
            {
                reason = "⚠️ 不可逆操作（删除/覆盖等），可能无法撤销。";
                return destructiveOn ? PermissionDecision.Allow : PermissionDecision.Ask;
            }

            // Tier2 写:开关开=Allow / 关=Ask
            if (attr.NeedsWrite)
            {
                reason = cmdRisk ?? "将写入/修改文件或数据。";
                return writeOn ? PermissionDecision.Allow : PermissionDecision.Ask;
            }

            // 未知分类(工具未标注任何 flag):保守 Ask,而不是放行。
            reason = "工具未声明安全等级，请确认后执行。";
            return PermissionDecision.Ask;
        }

        /// <summary>根据 attribute 生成风险说明文字(供弹窗展示)。</summary>
        private static string RiskDescription(AgentToolAttribute attr)
        {
            if (attr != null && attr.Destructive) return "⚠️ 不可逆操作（删除/覆盖等），可能无法撤销。";
            if (attr != null && attr.NeedsWrite) return "将写入/修改文件或数据。";
            return "";
        }

        // ── run_command 命令级动作分类（2026-10-04 用户反馈：权限提示需细化准确）──
        // 启发式静态识别，只产提示文案（标签/理由），不参与 Allow/Ask/Deny 决策——
        // 识别为"只读"不等于放权，漏判的写动作仍被工具级 Ask 兜底拦下。
        // 优先级：不可逆 > 写入 > 网络 > 只读 > 未知。模式表按需扩展。

        internal static readonly string[] CmdDestructivePatterns =
        {
            @"format\s+[a-z]:", @"\bformat-volume\b", @"\bdiskpart\b",
            @"\brd\s+/s", @"\brmdir\s+/s", @"\bdel\s+/[sq]",
            @"\bremove-item\b", @"\bdel\b", @"\berase\b", @"\brd\b", @"\brmdir\b", @"\brm\b",
            @"\breg\s+delete\b", @"\bdeletevalue\b", @"\bdelete-subkey\b",
            @"git\s+push\b[^;]*--force", @"git\s+reset\s+--hard", @"git\s+clean\s+-",
            @"invoke-expression\b", @"\biex\b",
            @"\bstop-process\b", @"\btaskkill\b", @"\bstop-service\b",
        };
        internal static readonly string[] CmdWritePatterns =
        {
            @"out-file\b", @"set-content\b", @"add-content\b", @"clear-content\b",
            @"new-item\b", @"set-item\b", @"set-itemproperty\b", @"new-itemproperty\b",
            @"copy-item\b", @"move-item\b", @"rename-item\b", @"new-variable\b" ,
            @"createsubkey\b", @"setvalue\b", @"opensubkey\([^)]*,\s*\$?true",
            @"\bset-executionpolicy\b", @"writealltext\b", @"writeallbytes\b", @"appendalltext\b",
            @"\breg\s+add\b", @"\bschtasks\s+/create", @"\bsc\s+create\b", @"new-service\b", @"set-service\b",
            @"::(delete|move|copy|create|writealltext|writeallbytes|appendalltext|deletefile|deletedirectory)\s*\(",
            @"\bcopy\b", @"\bxcopy\b", @"\brobocopy\b", @"\bmove\b", @"\bren\b", @"\bmkdir\b",
            @"\bgit\s+(add|commit|push|checkout|switch|restore|rebase|merge|stash|apply|cherry-pick|tag)\b",
            @"\bnpm\s+(install|ci|uninstall|link|create|update)\b", @"\bpip3?\s+install\b",
            @"\bdotnet\s+(build|publish|pack)\b", @"\bmsbuild\b",
            @"[\s0-9)]>{1,2}\s*[^&\s]",   // > / >> / 2> 重定向写文件（>&1 合并流除外）
        };
        internal static readonly string[] CmdNetworkPatterns =
        {
            @"invoke-webrequest\b", @"\biwr\b", @"invoke-restmethod\b", @"\birm\b",
            @"\bcurl\b", @"\bwget\b", @"\bping\b", @"\bnslookup\b", @"\btracert\b",
            @"test-netconnection\b", @"webclient\b", @"downloadfile\b", @"downloadstring\b",
            @"\bgit\s+(clone|fetch|pull)\b", @"\bdotnet\s+restore\b",
            @"\bssh\b", @"\bscp\b", @"\bftp\b", @"net\s+use\b",
        };
        internal static readonly string[] CmdReadOnlyPatterns =
        {
            @"get-itemproperty\b", @"get-childitem\b", @"get-content\b", @"get-item\b",
            @"get-process\b", @"get-service\b", @"get-command\b", @"get-date\b", @"get-location\b",
            @"get-member\b", @"get-variable\b", @"get-history\b", @"get-psdrive\b", @"get-psprovider\b",
            // 管线常用只读 cmdlet（2026-10-05 补：标签判"只读"却因分段白名单缺项仍弹窗——
            // 轨迹取证 approval"执行只读命令"。ZCode 口径是维护大表，这里对齐常用集）
            @"select-object\b", @"where-object\b", @"compare-object\b", @"group-object\b",
            @"tee-object\b", @"sort-object\b", @"measure-object\b", @"new-object\b",
            @"out-string\b", @"out-null\b", @"out-default\b", @"out-host\b",
            @"select-string\b", @"test-path\b", @"format-table\b", @"format-list\b", @"format-wide\b",
            @"opensubkey\b", @"getvalue\b", @"getsubkeynames\b", @"openbasekey\b",
            @"reg(\.exe)?\s+query\b",
            // wmic 只读查询（alias get = 读属性；call create 等方法执行不匹配本模式 → 弹窗）
            @"wmic\s+\S+\s+get\b",
            // 2026-10-05 用户实测弹窗补缺：PnP/WMI/CIM 设备查询与会话查询，全只读
            @"get-pnpdevice(property)?\b", @"get-wmiobject\b", @"get-ciminstance\b",
            @"qwinsta\b", @"quser\b", @"qprocess\b",
            @"\bdir\b", @"\bls\b", @"\btype\b", @"\bcat\b", @"\bwhere\b", @"\bwhoami\b",
            @"\bsysteminfo\b", @"\bipconfig\b", @"\bhostname\b", @"\btasklist\b", @"\bnetstat\b",
            @"\bfindstr\b", @"\bfind\b", @"\btree\b", @"\bmore\b", @"\becho\b", @"write-host\b", @"write-output\b",
            @"\bgit\s+(status|log|diff|show|branch|rev-parse|ls-files|blame)\b", @"\bgit\s+--version\b",
            // 版本/环境探测（只读）：node/python/dotnet/npm/java
            @"\bnode\s+(-v|--version)\b", @"\bpython\s+(-V|--version)\b", @"\bdotnet\s+--(info|version)\b",
            @"\bnpm\s+(-v|--version)\b", @"\bjava\s+-version\b", @"\bver\b", @"\bvol\b",
        };

        private static bool AnyMatch(string cmd, string[] patterns)
        {
            foreach (var p in patterns)
            {
                try
                {
                    if (System.Text.RegularExpressions.Regex.IsMatch(cmd, p,
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return true;
                }
                catch { /* 坏模式按不命中处理 */ }
            }
            return false;
        }

        /// <summary>按命令内容分类动作（run_command 专用）。返回标签；risk 输出对应风险文案。
        /// command 为空返回 null（调用方保持工具级标签）。优先级见模式区块注释。</summary>
        public static string ClassifyCommand(string command, out string risk)
        {
            risk = null;
            if (string.IsNullOrEmpty(command)) return null;
            if (AnyMatch(command, CmdDestructivePatterns))
            {
                risk = "⚠️ 识别到删除/格式化/强制覆盖或动态执行代码等不可逆动作，可能无法撤销。";
                return "执行不可逆/高危命令";
            }
            bool write = AnyMatch(command, CmdWritePatterns);
            bool net = AnyMatch(command, CmdNetworkPatterns);
            if (write && net)
            {
                risk = "静态识别到写入/修改动作（文件、注册表或系统状态）与网络访问。";
                return "执行写入/网络访问命令";
            }
            if (write)
            {
                risk = "静态识别到写入/修改动作（文件、注册表或系统状态）。";
                return "执行写入命令";
            }
            if (net)
            {
                risk = "静态识别到网络访问动作（下载或请求外部服务）。";
                return "执行网络访问命令";
            }
            if (AnyMatch(command, CmdReadOnlyPatterns))
            {
                risk = "静态识别该命令为只读（仅读取信息，不修改文件或系统状态）；仍请审查命令全文后确认。";
                return "执行只读命令";
            }
            risk = "未能静态判断该命令的影响，请审查命令内容后确认。";
            return "执行命令";
        }

        /// <summary>命令级只读判定（薄壳，2026-10-05 照抄定稿）：决策走
        /// ShellCommandParser（纯 cmd 语法解析）+ ReadonlyPolicy（Windows 白名单策略表）。
        /// 旧的正则切段/分段白名单实现已删（评审 P0：' 引号与 PS 反引号语义与 cmd 不符，
        /// 会造成分隔符隐藏注入）。ClassifyCommand 仅保留作标签文案派生，不参与决策。</summary>
        public static bool IsReadOnlyCommand(string command)
            => ReadonlyPolicy.IsReadOnly(RulePolicy.Analyze(command));
    }
}

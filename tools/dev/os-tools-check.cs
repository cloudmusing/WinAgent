// os-tools-check.cs —— os_* 只读工具族 + ReadonlyPolicy 维护白名单断言（OS 维护一期 P1，C#5 语法；
// 断言只做结构/一致性，不写死机器特定值——Win10 开发机与 Win7 目标机都须 PASS）
// ①os_sysinfo 与驱动内 RtlGetVersion 直读真值一致（机器无关，顺带覆盖"非 6.2 谎报"）；
// ②其余 7 只工具结构断言；③白名单正反例矩阵（方案 §5，安全评审修订版）。
using System;
using System.Collections.Generic;
using System.Linq;
using WinAgent;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;
using WinAgent.Core.Tools.Permissions;

class OsToolsCheck
{
    static int Main()
    {
        int failures = 0;
        Action<bool, string> check = (cond, name) =>
        {
            if (cond) Console.WriteLine("PASS " + name);
            else { Console.WriteLine("FAIL " + name); failures++; }
        };
        // SafeJson 为缩进格式输出（": " 带空格）——断言前压平，与紧凑口径无关
        Func<string, string> F = s => s.Replace(": ", ":").Replace("\n", "").Replace("\r", "");

        // ── os_sysinfo：真值一致性（架构评审 P1-10 修订口径）──
        var v = OsTools.GetTrueVersion();
        var si = F(OsTools.SysInfo());
        check(si.Contains("\"error\"") == false, "sysinfo.no-error");
        check(si.Contains("\"major\":" + v.Major), "sysinfo.major-consistent=" + v.Major);
        check(si.Contains("\"minor\":" + v.Minor), "sysinfo.minor-consistent");
        check(si.Contains("\"build\":" + v.Build), "sysinfo.build-consistent=" + v.Build);
        check(si.Contains("\"elevated\":"), "sysinfo.elevated-field");
        check(si.Contains("\"pendingReboot\":"), "sysinfo.pendingReboot-field");
        check(si.Contains("\"display\":\""), "sysinfo.display-field");
        // 谎报哨兵：Win8.1+ 上 Environment.OSVersion=6.2.9200，真值永不为 6.2（Win8 真机除外——
        // 该组合已由 major/minor 一致断言覆盖，此处只在 build 上防退化）
        check(v.Build != 9200 || v.Minor == 2, "sysinfo.not-osversion-lie");
        check(si.Contains("\"netfx\":"), "sysinfo.netfx-field");

        // ── os_services ──
        var sv = F(OsTools.Services(null));
        check(sv.Contains("\"error\"") == false, "services.no-error");
        check(sv.Contains("\"status\":\"running\""), "services.has-running");
        check(sv.Contains("\"startType\":\"automatic\""), "services.has-automatic");
        check(sv.Contains("\"delayedAutoStart\":"), "services.delayed-field");
        check(F(OsTools.Services("bogus")).Contains("\"error\""), "services.invalid-filter-rejected");
        check(F(OsTools.Services("stopped")).Contains("\"error\"") == false, "services.valid-filter-ok");

        // ── os_drivers_problem ──
        var dp = F(OsTools.DriversProblem());
        check(dp.Contains("\"error\"") == false, "drivers.no-error");
        check(dp.Contains("\"devices\":"), "drivers.devices-field");
        check(dp.Contains("\"ghost\":"), "drivers.ghost-field");

        // ── os_eventlog ──
        var el = F(OsTools.EventLog("System", 2, 1440, 5));
        check(el.Contains("\"error\"") == false, "eventlog.no-error");
        check(el.Contains("\"entries\":["), "eventlog.entries-field");
        check(el.Contains("\"returned\":"), "eventlog.returned-field");
        check(el.Contains("\"source\":"), "eventlog.source-field");
        check(F(OsTools.EventLog("Security", null, 60, 5)).Contains("\"error\""), "eventlog.channel-whitelist");
        // 错误码枚举校验：level 过滤参数是钳制整数，不进任何外部进程命令行（防注入回退，安全评审 P1-4）
        var el2 = F(OsTools.EventLog("Application", 2, 60, 3));
        check(el2.Contains("\"error\"") == false, "eventlog.application-ok");

        // ── os_disks ──
        var dk = F(OsTools.Disks());
        check(dk.Contains("\"error\"") == false, "disks.no-error");
        check(dk.Contains("\"volumes\":["), "disks.volumes-field");
        check(dk.Contains("\"systemRoot\":\""), "disks.systemroot-field");
        check(dk.Contains("\"hiberfil\":"), "disks.hiberfil-field");
        check(dk.Contains("\"requiresElevation\":"), "disks.elevation-note");

        // ── os_hotfixes ──
        var hf = F(OsTools.Hotfixes());
        check(hf.Contains("\"error\"") == false, "hotfixes.no-error");
        check(hf.Contains("\"hotfixes\":"), "hotfixes.field");
        check(hf.Contains("\"hotfixId\":"), "hotfixes.hotfixid-field");

        // ── os_startup ──
        var st = F(OsTools.Startup());
        check(st.Contains("\"error\"") == false, "startup.no-error");
        check(st.Contains("\"items\":["), "startup.items-field");
        // JSON 里反斜杠转义为 \\：字面 CurrentVersion\\Run（C# 源码四反斜杠）
        check(st.Contains("CurrentVersion\\\\Run") || st.Contains("\"kind\":\"task\""), "startup.run-or-task-present");

        // ── os_network ──
        var nw = F(OsTools.Network());
        check(nw.Contains("\"error\"") == false, "network.no-error");
        check(nw.Contains("\"adapters\":["), "network.adapters-field");
        check(nw.Contains("\"status\":\"up\"") || nw.Contains("\"status\":\"down\""), "network.status-field");

        // ── os_processes ──
        var pr = F(OsTools.Processes("memory", 10));
        check(pr.Contains("\"error\"") == false, "processes.no-error");
        check(pr.Contains("\"clusters\":["), "processes.clusters-field");
        check(pr.Contains("\"suspiciousPath\":"), "processes.suspicious-field");
        check(pr.Contains("\"cpuPercent\":"), "processes.cpu-field");
        check(pr.Contains("\"instances\":"), "processes.instances-field");
        check(F(OsTools.Processes("bogus", 10)).Contains("\"error\""), "processes.invalid-sortby-rejected");
        check(F(OsTools.Processes("cpu", 5)).Contains("\"error\"") == false, "processes.cpu-sort-ok");

        // ── os_programs ──
        var pg = F(OsTools.Programs());
        check(pg.Contains("\"error\"") == false, "programs.no-error");
        check(pg.Contains("\"programs\":["), "programs.field");
        check(pg.Contains("\"displayName\":"), "programs.displayname-field");
        check(pg.Contains("\"publisher\":"), "programs.publisher-field");
        check(pg.Contains("\"systemComponent\":"), "programs.systemcomponent-field");

        // ── os_reboot_pending（P2，只读）──
        var rb = F(OsTools.RebootPending());
        check(rb.Contains("\"error\"") == false, "rebootpending.no-error");
        check(rb.Contains("\"pending\":") && rb.Contains("\"probes\":"), "rebootpending.fields");
        check(rb.Contains("updateOrchestrator") && rb.Contains("cbsRebootInProgress"), "rebootpending.seven-probes");

        // ── P2 拒绝面（全部不起真实写）──
        check(F(OsTools.ServiceSet("NoSuchSvc999xyz", "stop")).Contains("\"error\""), "serviceset.unknown-service-rejected");
        check(F(OsTools.ServiceSet("wuauserv", "bogus")).Contains("\"error\""), "serviceset.invalid-action-rejected");
        check(F(OsTools.ServiceSet("wuauserv", "set-startup", "bogus")).Contains("\"error\""), "serviceset.invalid-startup-rejected");
        check(F(OsTools.Task("show", "definitely-not-exist-odc")).Contains("\"error\""), "task.show-missing-rejected");
        check(F(OsTools.Task("create", "bad\\name", "cmd.exe")).Contains("\"error\""), "task.bad-name-rejected");
        check(F(OsTools.Task("create", "na\"me", "cmd.exe")).Contains("\"error\""), "task.quote-name-rejected");
        check(F(OsTools.Task("create", "t1", "cmd.exe", null, "bogus")).Contains("\"error\""), "task.bad-trigger-rejected");
        check(F(OsTools.Task("create", "t1", "cmd.exe", null, "once")).Contains("\"error\""), "task.once-needs-oncetime");
        check(F(OsTools.Task("create", "t1", "C:\\definitely\\not\\exist.exe")).Contains("\"error\""), "task.missing-command-rejected");
        // reg_write 白名单拒绝矩阵（安全评审 P1-3/4、P2-7）
        check(F(OsTools.RegWrite("HKLM\\SOFTWARE\\Microsoft\\.NETFramework\\v4.0.30319", "DbgManagedDebugger", "set", "cmd /c x", "sz")).Contains("\"error\""), "regwrite.dbgmanageddebugger-rejected");
        check(F(OsTools.RegWrite("HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", "Evil", "set", "x.exe", "sz")).Contains("\"error\""), "regwrite.hklm-run-set-rejected");
        check(F(OsTools.RegWrite("HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\RunOnceEx", "x", "delete")).Contains("\"error\""), "regwrite.runonceex-rejected");
        check(F(OsTools.RegWrite("HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Desktop", "Wallpaper", "set", "x", "sz")).Contains("\"error\""), "regwrite.non-whitelist-key-rejected");
        check(F(OsTools.RegWrite("HKLM\\SYSTEM\\CurrentControlSet\\Control\\SecurityProviders\\SCHANNEL\\Protocols\\TLS 9.9\\Client", "Enabled", "set", "1", "dword")).Contains("\"error\""), "regwrite.unknown-protocol-rejected");
        check(F(OsTools.RegWrite("HKLM\\SYSTEM\\CurrentControlSet\\Control\\SecurityProviders\\SCHANNEL\\Protocols\\TLS 1.2\\Client", "Enabled", "set", "1x", "dword")).Contains("\"error\""), "regwrite.bad-dword-rejected");
        check(F(OsTools.RegWrite("HKLM/SOFTWARE/x", "y", "set", "1", "dword")).Contains("\"error\""), "regwrite.slash-path-rejected");

        // ── P2 留证往返（唯一真实写：HKCU Run 白名单键；odccheck- 前缀；try/finally 自清理）──
        var setName = "odccheck-p2";
        try
        {
            var setRes = F(OsTools.RegWrite("HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run", setName, "set", "notepad.exe", "sz"));
            check(setRes.Contains("\"error\"") == false, "regwrite.hkcu-run-set-ok");
            check(setRes.Contains("notepad.exe"), "regwrite.readback-after");
            check(setRes.Contains("evidenceFile"), "regwrite.evidence-path-returned");
            // 留证文件真落盘（键已存在 → reg export 路径）
            check(setRes.Contains(".reg") || setRes.Contains(".txt"), "regwrite.evidence-ext");
        }
        finally
        {
            var delRes = F(OsTools.RegWrite("HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run", setName, "delete"));
            check(delRes.Contains("\"error\"") == false, "regwrite.cleanup-delete-ok");
        }

        // ── SystemDomain 权限门纯逻辑断言（P2，不起进程；评审 P0/P1 修订的语义定桩）──
        {
            var sdAttr = new WinAgent.Core.Tools.AgentToolAttribute("os_x", "test") { SystemDomain = true, NeedsWrite = true };
            var cfg = new WinAgent.Core.Configuration.AgentConfig { PermissionMode = "auto" };
            string reason; string label;   // C#5：out 参数先声明
            // auto + 无旗标 → Ask（headless 回调另有拦截把它变 Deny）
            var d1 = WinAgent.Core.Tools.PermissionEvaluator.Evaluate("os_x", sdAttr, cfg, out reason, out label);
            check(d1 == WinAgent.Core.Tools.PermissionDecision.Ask, "gate.auto-no-flag-asks");
            // auto + AllowSystemWrites → 放行（落 Allow）
            cfg.AllowSystemWrites = true;
            var d2 = WinAgent.Core.Tools.PermissionEvaluator.Evaluate("os_x", sdAttr, cfg, out reason, out label);
            check(d2 == WinAgent.Core.Tools.PermissionDecision.Allow, "gate.auto-with-flag-allows");
            // read-only → Deny（门不放行、落只读分支）
            cfg.AllowSystemWrites = false;
            cfg.PermissionMode = "read-only";
            var d3 = WinAgent.Core.Tools.PermissionEvaluator.Evaluate("os_x", sdAttr, cfg, out reason, out label);
            check(d3 == WinAgent.Core.Tools.PermissionDecision.Deny, "gate.read-only-denies");
            // workspace-write → Ask（默认档也弹卡）
            cfg.PermissionMode = "workspace-write";
            var d4 = WinAgent.Core.Tools.PermissionEvaluator.Evaluate("os_x", sdAttr, cfg, out reason, out label);
            check(d4 == WinAgent.Core.Tools.PermissionDecision.Ask, "gate.workspace-write-asks");
            // 记忆规则绕不过门（Same config + RememberPatterns 命中 → 仍 Ask）
            cfg.Permissions = new WinAgent.Core.Configuration.PermissionConfig
            {
                RememberPatterns = new System.Collections.Generic.List<string> { "os_x", "fs_x" },
            };
            var d5 = WinAgent.Core.Tools.PermissionEvaluator.Evaluate("os_x", sdAttr, cfg, out reason, out label);
            check(d5 == WinAgent.Core.Tools.PermissionDecision.Ask, "gate.remember-pattern-cannot-bypass");
            // 对照组：非 SystemDomain 工具 + 记忆规则 → Allow（证门不误伤既有语义）
            var plainAttr = new WinAgent.Core.Tools.AgentToolAttribute("fs_x", "test") { NeedsWrite = true };
            var d6 = WinAgent.Core.Tools.PermissionEvaluator.Evaluate("fs_x", plainAttr, cfg, out reason, out label);
            check(d6 == WinAgent.Core.Tools.PermissionDecision.Allow, "gate.non-systemdomain-remember-allows");

            // 真工具打标防回归（2026-10-07 实测事故：四只写工具 attribute 漏挂 SystemDomain，
            // 合成 attr 断言全绿但真工具在 auto 档被放行——真工具的标志必须钉死）：
            string[] systemDomainTools = { "os_service_set", "os_task", "os_reg_write", "os_restore_point" };
            foreach (var tn in systemDomainTools)
            {
                var ta = WinAgent.Core.Tools.ToolDispatcher.GetAttribute(tn);
                check(ta != null && ta.SystemDomain, "gate.real-tool-flagged " + tn);
            }
            var roAttr = WinAgent.Core.Tools.ToolDispatcher.GetAttribute("os_reboot_pending");
            check(roAttr != null && !roAttr.SystemDomain && !roAttr.NeedsWrite, "gate.reboot-pending-stays-readonly");
        }

        // ── 安装目录技能分发（csproj Content → .agents\skills；驱动 exe 在 bin\Debug，
        //    BaseDirectory 即安装目录——这才是 App 语境的正确探测位置）──
        var skills = SkillResolver.Discover(null);
        check(skills.Any(s => s.Name == "win-health-check"), "skills.health-check-discovered");
        check(skills.Any(s => s.Name == "win-tls-roots-fix"), "skills.tls-fix-discovered");
        check(skills.Any(s => s.Name == "win-disk-space"), "skills.disk-space-discovered");
        check(skills.Any(s => s.Name == "win-boot-triage"), "skills.boot-triage-discovered");
        check(skills.Any(s => s.Name == "win-event-triage"), "skills.event-triage-discovered");
        check(skills.Any(s => s.Name == "win-junk-audit"), "skills.junk-audit-discovered");
        check(skills.Any(s => s.Name == "win-update-repair"), "skills.update-repair-discovered");
        check(skills.Any(s => s.Name == "win-bsod-analysis"), "skills.bsod-analysis-discovered");
        check(skills.Any(s => s.Name == "win-power-sleep"), "skills.power-sleep-discovered");
        check(skills.Any(s => s.Name == "win-security-check"), "skills.security-check-discovered");
        check(skills.Any(s => s.Name == "win-network-repair"), "skills.network-repair-discovered");
        var whc = skills.FirstOrDefault(s => s.Name == "win-health-check");
        check(whc != null && SkillResolver.SourceLabel(whc) == "install", "skills.install-label");

        // ── ReadonlyPolicy 正反例矩阵（方案 §3 修订版）──
        Func<string, bool> ro = cmd => ReadonlyPolicy.IsReadOnly(ShellCommandParser.Parse(cmd));
        string[] positive = {
            "driverquery /fo csv", "driverquery /fo:csv /v",
            "schtasks /query /fo csv /nh",
            "wevtutil qe System /c:5 /rd:true /f:text",
            "wevtutil qe System /q:\"*[System[Level=2]]\"",  // =号在引号内不拆词（cmd 语义；裸形态按 = 分词被拒是正常行为）
            "wevtutil qe System /c 5 /rd true /f text",
            "bcdedit /enum", "bcdedit /enum {current} /v",
            "chkdsk", "chkdsk C:",
            "sfc /verifyonly", "sfc.exe /verifyonly",
            "powercfg /a", "powercfg /query",
            "route print",
            "defrag C: /A /U /V",
            "dism /online /cleanup-image /analyzecomponentstore",
            "dism /online /get-packages",
            "dism /get-wiminfo /wimfile:C:\\a.wim",
            "net start", "getmac /v /fo csv", "arp -a",
        };
        foreach (var cmd in positive) check(ro(cmd), "readonly+ " + cmd);
        string[] negative = {
            // defrag：/D 是默认操作（安全评审 P0-1）
            "defrag C:", "defrag C: /U /V", "defrag /C /A", "defrag C: /X",
            "schtasks /create /tn x /tr y",
            "bcdedit /set {current} safeboot minimal",
            "chkdsk C: /f",
            "powercfg /h off", "powercfg /energy",
            // wevtutil 写形态子命令/落盘 flag（跨版本评审③ + 安全评审 P2-5）
            "wevtutil cl System", "wevtutil sl System /e:true", "wevtutil epl System out.evtx",
            "wevtutil qe System /sbm:x.xml", "wevtutil qe System /uni:u",
            "dism /online /cleanup-image /startcomponentcleanup",
            "dism /get-wiminfo /wimfile:\\\\srv\\s.wim",
            "route add 198.51.100.4 mask 255.255.255.0 192.0.2.1",
            "arp -s 1.2.3.4 aa-bb-cc-dd-ee-ff",
            // net start <svc>（argc=3 不匹配裸列表形态）与 net stop
            "net start wuauserv", "net stop wuauserv",
            "driverquery /si",
        };
        foreach (var cmd in negative) check(ro(cmd) == false, "readonly- " + cmd);

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return failures == 0 ? 0 : 1;
    }
}

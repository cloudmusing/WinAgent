// toolset-check.cs —— HarnessToolSet.Build() 装配回归断言（P1 §3.3，C#5 语法）
// 断言：闭集含自有 fs_*/run_command/git_*/depute_exploration；无重名；总数符合预期；
// 无任何 excel_/vba_/js_ 前缀残留（2026-10-02 Excel 清理后的防回归哨兵）。
using System;
using System.Collections.Generic;
using System.Linq;
using WinAgent;

class ToolsetCheck
{
    static int Main()
    {
        var tools = HarnessToolSet.Build();
        var names = tools.Select(t =>
        {
            var f = t.GetType().GetProperty("Function").GetValue(t, null);
            return (string)f.GetType().GetProperty("Name").GetValue(f, null);
        }).ToList();

        int failures = 0;
        Action<bool, string> check = (cond, name) =>
        {
            if (cond) Console.WriteLine("PASS " + name);
            else { Console.WriteLine("FAIL " + name); failures++; }
        };

        string[] expect = {
            "fs_read_file","fs_list_dir","fs_write_file","fs_edit_file","fs_mkdir","fs_delete","fs_glob","fs_grep",
            "run_command", "git_status","git_diff","git_log","todo_write",
            "bg_run","bg_read","bg_kill","build_probe","memory_write",
            "read_skill_text","web_search","web_fetch","search_sessions","read_session",
            "depute_exploration",
            // OS 维护一期 P1a：os_* 只读工具族
            "os_sysinfo","os_services","os_drivers_problem","os_eventlog",
            "os_disks","os_hotfixes","os_startup","os_network",
            "os_processes","os_programs",
            // OS 维护二期 P2：os_reboot_pending（只读）+ 系统域写 ×4
            "os_reboot_pending","os_service_set","os_task","os_reg_write","os_restore_point",
        };
        foreach (var n in expect) check(names.Contains(n), "contains " + n);

        var dup = names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        check(dup.Count == 0, "no-duplicates " + (dup.Count == 0 ? "" : string.Join(",", dup.ToArray())));

        var legacy = names.Where(n => n.StartsWith("excel_") || n.StartsWith("vba_") || n.StartsWith("js_")).ToList();
        check(legacy.Count == 0, "no-legacy-prefix " + (legacy.Count == 0 ? "" : string.Join(",", legacy.ToArray())));

        // 子代理闭集（OS 维护 P2）：系统域写四只不进子代理（持久化原语），只读 os_reboot_pending 保留
        var sub = HarnessToolSet.BuildSubToolSet();
        var subNames = sub.Select(t =>
        {
            var f2 = t.GetType().GetProperty("Function").GetValue(t, null);
            return (string)f2.GetType().GetProperty("Name").GetValue(f2, null);
        }).ToList();
        check(!subNames.Contains("os_service_set"), "subagent-excludes os_service_set");
        check(!subNames.Contains("os_task"), "subagent-excludes os_task");
        check(!subNames.Contains("os_reg_write"), "subagent-excludes os_reg_write");
        check(!subNames.Contains("os_restore_point"), "subagent-excludes os_restore_point");
        check(subNames.Contains("os_reboot_pending"), "subagent-keeps os_reboot_pending");
        check(subNames.Contains("os_sysinfo"), "subagent-keeps os_sysinfo");

        // 总数 = 预期并集（MCP 未配置时无 mcp__ 追加；todo_write 属 P2，落地后此数 +1）
        var expectedCount = expect.Distinct().Count();
        check(names.Count == expectedCount, "total " + names.Count + " (expected " + expectedCount + " incl. P4 bg_*/build_probe/memory_write)");

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return failures == 0 ? 0 : 1;
    }
}

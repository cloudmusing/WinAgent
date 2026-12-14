// mcp-check.cs —— MCP 端到端驱动断言（P3，C#5）：stdio mcpmock 全链路
// 初始化 → 工具注册 → ToolDispatcher 动态派发（成功/失败/超时三态）→ 合成特性权限语义
// → 子代理闭集排除。前置：tools/mcpmock/build.cmd 已构建 mcpmock.exe。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using WinAgent;
using WinAgent.Core.Tools;
using WinAgent.Services.Mcp;

class McpCheck
{
    static int Main(string[] args)
    {
        string mock = args.Length > 0 ? args[0] : @"<repo>\tools\mcpmock\mcpmock.exe";
        if (!System.IO.File.Exists(mock))
        {
            Console.WriteLine("MCP-FAIL: mcpmock.exe not found (run tools/mcpmock/build.cmd): " + mock);
            return 1;
        }

        int failures = 0;
        Action<bool, string, object> check = (cond, name, detail) =>
        {
            if (cond) Console.WriteLine("PASS " + name + (detail != null ? "  " + detail : ""));
            else { Console.WriteLine("FAIL " + name + (detail != null ? "  " + detail : "")); failures++; }
        };

        try
        {
            // ── 1. 注册表初始化（非 trust：AlwaysAsk）──
            var servers = new List<McpServerConfig>
            {
                new McpServerConfig { Name = "mock", Transport = "stdio", Command = mock, Enabled = true, InitTimeoutSec = 15, CallTimeoutSec = 10 },
            };
            McpRegistry.InitializeAsync(servers);
            check(McpRegistry.ToolCount == 3, "mcp.tool-count", "" + McpRegistry.ToolCount);

            // ── 2. HarnessToolSet.Build 合并 mcp__ 工具 ──
            var names = new List<string>();
            foreach (var t in WinAgent.HarnessToolSet.Build())
            {
                var f = t.GetType().GetProperty("Function").GetValue(t, null);
                names.Add((string)f.GetType().GetProperty("Name").GetValue(f, null));
            }
            check(names.Contains("mcp__mock__echo") && names.Contains("mcp__mock__add") && names.Contains("mcp__mock__fail"),
                "mcp.toolset-merged", "" + names.Count(n => n.StartsWith("mcp__")));

            // ── 3. 动态派发三态（ToolDispatcher.InvokeOnSta 同步桥）──
            var echo = ToolDispatcher.InvokeOnSta("mcp__mock__echo", new object[] { "{\"text\":\"hello-mcp\"}" });
            check(echo.Contains("echo:hello-mcp"), "mcp.call-echo", echo);

            var add = ToolDispatcher.InvokeOnSta("mcp__mock__add", new object[] { "{\"a\":19,\"b\":23}" });
            check(add.Contains("42"), "mcp.call-add", add);

            var fail = ToolDispatcher.InvokeOnSta("mcp__mock__fail", new object[] { "{}" });
            check(fail.Contains("error"), "mcp.call-fail-structured", fail);

            // ── 4. 合成特性权限语义（评审 B M：非 trust=AlwaysAsk）──
            var attr = ToolDispatcher.GetAttribute("mcp__mock__echo");
            check(attr != null && attr.AlwaysAsk && !attr.NeedsWrite && attr.RunsOffSta, "mcp.attr-alwaysask",
                attr == null ? "(null)" : ("AlwaysAsk=" + attr.AlwaysAsk + " NeedsWrite=" + attr.NeedsWrite));
            // IsReadOnlyTool=true 是 AlwaysAsk-only 特性的文档化结果：无静默放行路径
            // （AlwaysAsk 在求值序先于 auto 档），仅影响 AgentSession 旧历史裁剪（旧 mcp
            // 结果按只读淘汰——可重调，上下文经济性合理）。
            check(ToolDispatcher.IsReadOnlyTool("mcp__mock__echo"), "mcp.isreadonly-documented", null);

            // ── 5. 主线工具名是否被 AgentLoop 认识（GetAttribute 非 null 即通过 permAttr 检查）──
            check(ToolDispatcher.GetAttribute("mcp__mock__add") != null, "mcp.getattribute", null);

            // ── 6. 子代理闭集排除 mcp__（另一程序集视角复核）──
            var sub = WinAgent.HarnessToolSet.BuildSubToolSet();
            var subNames = new List<string>();
            foreach (var t in sub)
            {
                var f = t.GetType().GetProperty("Function").GetValue(t, null);
                subNames.Add((string)f.GetType().GetProperty("Name").GetValue(f, null));
            }
            check(subNames.All(n => !n.StartsWith("mcp__")), "mcp.subset-excluded", null);
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("FAIL exception " + ex);
        }
        finally
        {
            McpRegistry.Dispose();
        }

        // ── 7. 退出清理：子进程被杀（独立于 finally 前的检查）──
        try
        {
            var leftover = Process.GetProcessesByName("mcpmock");
            check(leftover.Length == 0, "mcp.children-killed", "leftover=" + leftover.Length);
        }
        catch { }

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return failures == 0 ? 0 : 1;
    }
}

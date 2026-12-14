// mcp-http-check.cs —— MCP HTTP 传输 + SSE 解析端到端（P3 补课，C#5）
// 前置：tools/mcpmock/build.cmd 已构建。流程：起 mcpmock --http（随机高端口）→ 等
// MCPMOCK-HTTP-LISTENING → McpRegistry.InitializeAsync（http 型 server）→ ToolDispatcher
// 派发 echo/add/fail 三态（走 McpClient 的 SSE 分支：text/event-stream + ": ping" 注释行
// + data: 帧）→ 断言 → 收尾杀进程。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using WinAgent;
using WinAgent.Core.Tools;
using WinAgent.Services.Mcp;

class McpHttpCheck
{
    static int Main(string[] args)
    {
        string mock = args.Length > 0 ? args[0] : @"<repo>\tools\mcpmock\mcpmock.exe";
        if (!System.IO.File.Exists(mock))
        {
            Console.WriteLine("MCP-FAIL: mcpmock.exe not found (run tools/mcpmock/build.cmd): " + mock);
            return 1;
        }

        int port = 18765;
        var psi = new ProcessStartInfo
        {
            FileName = mock,
            Arguments = "--http " + port,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        var proc = Process.Start(psi);

        int failures = 0;
        Action<bool, string, object> check = (cond, name, detail) =>
        {
            if (cond) Console.WriteLine("PASS " + name + (detail != null ? "  " + detail : ""));
            else { Console.WriteLine("FAIL " + name + (detail != null ? "  " + detail : "")); failures++; }
        };

        try
        {
            // 等 mock 监听就绪（最多 10s）
            bool listening = false;
            var sw = Stopwatch.StartNew();
            string firstLine = null;
            while (sw.ElapsedMilliseconds < 10000 && !listening)
            {
                firstLine = proc.StandardOutput.ReadLine();
                if (firstLine != null && firstLine.StartsWith("MCPMOCK-HTTP-LISTENING", StringComparison.Ordinal)) listening = true;
                else if (firstLine == null) Thread.Sleep(200);
                if (firstLine != null && firstLine.Contains("FAIL")) break;
            }
            check(listening, "http.mock-listening", firstLine);
            if (!listening) { Console.WriteLine("RESULT=FAIL"); return 1; }

            // HTTP 型 server 注册（SSE 解析路径）
            var servers = new List<McpServerConfig>
            {
                new McpServerConfig
                {
                    Name = "mockhttp",
                    Transport = "http",
                    Url = "http://127.0.0.1:" + port + "/mcp",
                    Enabled = true,
                    InitTimeoutSec = 15,
                    CallTimeoutSec = 10,
                },
            };
            McpRegistry.InitializeAsync(servers);
            check(McpRegistry.ToolCount == 3, "http.tool-count", "" + McpRegistry.ToolCount);

            var echo = ToolDispatcher.InvokeOnSta("mcp__mockhttp__echo", new object[] { "{\"text\":\"sse-hello\"}" });
            check(echo.Contains("echo:sse-hello"), "http.call-echo-sse", echo);

            var add = ToolDispatcher.InvokeOnSta("mcp__mockhttp__add", new object[] { "{\"a\":7,\"b\":35}" });
            check(add.Contains("42"), "http.call-add-sse", add);

            var fail = ToolDispatcher.InvokeOnSta("mcp__mockhttp__fail", new object[] { "{}" });
            check(fail.Contains("error"), "http.call-fail-sse", fail);

            var attr = ToolDispatcher.GetAttribute("mcp__mockhttp__echo");
            check(attr != null && attr.AlwaysAsk, "http.attr-alwaysask", attr == null ? "(null)" : "ok");
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("FAIL exception " + ex);
        }
        finally
        {
            McpRegistry.Dispose();   // http 型无子进程可杀，mock 进程由本驱动管理
            try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
        }

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return failures == 0 ? 0 : 1;
    }
}

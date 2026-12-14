// p4-check.cs —— P4 三件驱动断言（C#5）：bg_run/bg_read/bg_kill 生命周期、
// build_probe 结构化解析（成功/失败夹具）、memory_write 全链（写入/注入/8KB 截断）。
// 夹具全部走临时目录，不碰真实仓库。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using WinAgent;
using WinAgent.Core.Tools;

class P4Check
{
    static int Main()
    {
        int failures = 0;
        Action<bool, string, object> check = (cond, name, detail) =>
        {
            if (cond) Console.WriteLine("PASS " + name + (detail != null ? "  " + detail : ""));
            else { Console.WriteLine("FAIL " + name + (detail != null ? "  " + detail : "")); failures++; }
        };

        var fx = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "winagent-p4-fx");
        try { System.IO.Directory.Delete(fx, true); } catch { }
        System.IO.Directory.CreateDirectory(fx);
        var prevRoot = CodeTools.WorkingRoot;
        CodeTools.WorkingRoot = fx;

        try
        {
            // ── 1. bg_run / bg_read / bg_kill 生命周期 ──
            var start = BgTools.Run("echo hello-bg & echo err-bg 1>&2", null);
            check(start.Contains("\"shellId\"") && start.Contains("\"pid\""), "bg.run-started", start);
            var shellId = ExtractValue(start, "shellId");
            check(shellId != null && shellId.StartsWith("bg"), "bg.run-id", shellId);
            // 等输出落缓冲
            var sw = Stopwatch.StartNew();
            string read1 = "";
            while (sw.ElapsedMilliseconds < 8000)
            {
                read1 = BgTools.Read(shellId, 4000);
                if (read1.Contains("hello-bg")) break;
                Thread.Sleep(300);
            }
            check(read1.Contains("hello-bg") && read1.Contains("err-bg"), "bg.read-merged-output",
                read1.Replace("\r", " ").Replace("\n", " "));
            check(read1.Contains("\"running\"") && read1.Contains("false"), "bg.read-exited", null);
            // 再读一次：增量语义（无新输出 → output 为空串）
            var read2 = BgTools.Read(shellId, 4000);
            check(read2.Contains("\"output\": \"\"") || read2.Contains("\"output\":\"\""), "bg.read-incremental", read2);
            // kill 一个长跑进程
            var start2 = BgTools.Run("ping -n 30 127.0.0.1 > nul", null);
            var shellId2 = ExtractValue(start2, "shellId");
            Thread.Sleep(600);
            var kill = BgTools.Kill(shellId2);
            check(kill.Contains("\"killed\": true"), "bg.kill", kill);
            var unknown = BgTools.Read("bg999", 100);
            check(unknown.Contains("error"), "bg.unknown-id", null);

            // ── 2. build_probe：成功/失败夹具（classic csproj，老 MSBuild 即可构建）──
            var projDir = System.IO.Path.Combine(fx, "probe-ok");
            System.IO.Directory.CreateDirectory(projDir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(projDir, "ok.cs"),
                "using System;\nclass Ok { static int Main() { Console.WriteLine(\"ok\"); return 0; } }\n");
            System.IO.File.WriteAllText(System.IO.Path.Combine(projDir, "ok.csproj"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Project ToolsVersion=\"4.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n" +
                "  <PropertyGroup><OutputType>Exe</OutputType><AssemblyName>ok</AssemblyName><TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion></PropertyGroup>\n" +
                "  <ItemGroup><Compile Include=\"ok.cs\" /></ItemGroup>\n" +
                "  <Import Project=\"$(MSBuildToolsPath)\\Microsoft.CSharp.targets\" />\n</Project>\n");
            CodeTools.WorkingRoot = projDir;
            var okProbe = BuildProbeTools.Probe(null, "Debug", null);
            check(okProbe.Contains("\"errorCount\": 0") || okProbe.Contains("\"errorCount\":0"), "probe.ok-build",
                okProbe.Length > 160 ? "(built)" : okProbe);

            var badDir = System.IO.Path.Combine(fx, "probe-bad");
            System.IO.Directory.CreateDirectory(badDir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(badDir, "bad.cs"),
                "using System;\nclass Bad { static int Main() { Console.NotAMethod(); return 0; } }\n");
            System.IO.File.WriteAllText(System.IO.Path.Combine(badDir, "bad.csproj"),
                System.IO.File.ReadAllText(System.IO.Path.Combine(projDir, "ok.csproj")).Replace("ok.cs", "bad.cs").Replace("ok", "bad"));
            CodeTools.WorkingRoot = badDir;
            var badProbe = BuildProbeTools.Probe(null, "Debug", null);
            bool hasCs0117 = badProbe.Contains("CS0117");
            bool structured = badProbe.Contains("\"file\"") && badProbe.Contains("\"line\"");
            check(hasCs0117 && structured, "probe.error-parsed",
                "CS0117=" + hasCs0117 + " structured=" + structured);

            // ── 3. memory_write 全链 ──
            CodeTools.WorkingRoot = fx;
            var memWrite = MemoryTools.Write("构建配方：VS18 MSBuild；测试驱动在 tools/dev；勿动 Core/ 通配。");
            check(memWrite.Contains("\"ok\"") && memWrite.Contains("\"truncated\": false"), "mem.write", memWrite);
            var memPath = System.IO.Path.Combine(fx, ".winagent", "memory.md");
            check(System.IO.File.Exists(memPath), "mem.file-exists", memPath);
            // 注入：CodingSystemPrompt.Build 含 "## Project Memory" 与内容
            var prompt = WinAgent.CodingSystemPrompt.Build(fx, null);
            check(prompt.Contains("## Project Memory") && prompt.Contains("VS18 MSBuild"), "mem.injected", null);
            // 8KB 截断
            var big = new string('M', 9000);
            var memBig = MemoryTools.Write(big);
            check(memBig.Contains("\"truncated\": true"), "mem.truncated-8kb", memBig);
            // 旧值清理（还原 fx 根目录下的 memory 文件，避免影响后续）
            System.IO.File.Delete(memPath);

            // ── 4. 子代理闭集排除 bg_run/bg_kill/memory_write，保留 bg_read/build_probe ──
            var sub = WinAgent.HarnessToolSet.BuildSubToolSet();
            var subNames = new List<string>();
            foreach (var t in sub)
            {
                var f = t.GetType().GetProperty("Function").GetValue(t, null);
                subNames.Add((string)f.GetType().GetProperty("Name").GetValue(f, null));
            }
            check(!subNames.Contains("bg_run") && !subNames.Contains("bg_kill") && !subNames.Contains("memory_write"),
                "subset.excludes-p4-writers", null);
            check(subNames.Contains("bg_read") && subNames.Contains("build_probe"), "subset.keeps-p4-readers", null);
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("FAIL exception " + ex);
        }
        finally
        {
            typeof(BgTools).GetMethod("KillAll", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public).Invoke(null, null);   // internal——反射（§4.1 驱动规约）
            CodeTools.WorkingRoot = prevRoot;
            try { System.IO.Directory.Delete(fx, true); } catch { }
        }

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return failures == 0 ? 0 : 1;
    }

    // SafeJson 默认缩进（"key": value 带空格）——按 "key" 定位后取下一个引号对
    static string ExtractValue(string json, string key)
    {
        int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
        if (i < 0) return null;
        int q1 = json.IndexOf('"', i + key.Length + 2);
        if (q1 < 0) return null;
        int q2 = json.IndexOf('"', q1 + 1);
        return q2 > q1 ? json.Substring(q1 + 1, q2 - q1 - 1) : null;
    }
}

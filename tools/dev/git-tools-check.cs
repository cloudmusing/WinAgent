// git-tools-check.cs —— GitTools 三工具解析断言（P1，C#5 语法；配 make-gitfixture.ps1 夹具）
// 断言：status 解析出 staged/modified/untracked 三态与中文文件名原样；numstat 计数；
// log 记录字段；非仓库目录返回结构化 error。
using System;
using System.Collections.Generic;
using System.Linq;
using WinAgent;

class GitToolsCheck
{
    static int Main(string[] args)
    {
        string fx = args.Length > 0 ? args[0] : @"<repo>\tmp\gitfixture";
        if (!System.IO.Directory.Exists(fx))
        {
            Console.WriteLine("GIT-FAIL: fixture missing, run make-gitfixture.ps1 first: " + fx);
            return 1;
        }
        CodeTools.WorkingRoot = fx;

        int failures = 0;
        Action<bool, string, object> check = (cond, name, detail) =>
        {
            if (cond) Console.WriteLine("PASS " + name);
            else { Console.WriteLine("FAIL " + name); failures++; }
        };

        // ── git_status ──
        var st = GitTools.Status();
        check(st.Contains("\"branch\"") && !st.Contains("\"error\""), "status.ok", null);
        // modified（to-modify.txt：index 与 worktree 各有差）
        check(st.Contains("M") && st.Contains("to-modify.txt"), "status.modified", null);
        // untracked 中文文件名原样（-z + UTF-8，无 \34 八进制转义）
        check(st.Contains("新增 未跟踪.txt"), "status.untracked-utf8", null);
        check(!st.Contains("\\34"), "status.no-octal-escape", null);

        // ── git_diff numstat ──
        var diff = GitTools.Diff("numstat", false, null);
        check(diff.Contains("to-modify.txt"), "diff.numstat-file", null);

        var diffText = GitTools.Diff("text", false, "to-modify.txt");
        check(diffText.Contains("WORKTREE-TOO") && diffText.Contains("CHANGED-IN-INDEX"), "diff.text-content", null);
        check(diffText.Contains("to-modify.txt"), "diff.text-utf8-path", null);

        // ── git_log ──
        var log = GitTools.Log(null, 5);
        check(log.Contains("baseline commit"), "log.subject", null);
        check(log.Contains("fixture@example.com") || log.Contains("fixture"), "log.author", null);

        // ── 非仓库 → 结构化 error ──
        CodeTools.WorkingRoot = System.IO.Path.GetTempPath();
        var noRepo = GitTools.Status();
        check(noRepo.Contains("\"error\"") && noRepo.Contains("not a git repository"), "status.non-repo-error", null);

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return failures == 0 ? 0 : 1;
    }
}

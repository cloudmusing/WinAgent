using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent
{
    /// <summary>
    /// git 结构化只读工具（P1）：直调 git.exe（不经 cmd.exe——run_command 的 cmd+GBK 管道会把
    /// 中文路径双重转码，直调 + UTF-8 输出编码消歧）。三只均 NeedsWrite=false / RunsOffSta。
    /// 不设 git_commit：保持"仅用户明确要求才提交"的提示词纪律，届时走 run_command。
    /// 内部等待 = 特性声明值 − 5s 余量（run_command 615=600+15 同口径），超时 taskkill /T /F 杀树。
    /// </summary>
    public static class GitTools
    {
        private sealed class GitRun
        {
            public bool Started;
            public int ExitCode;
            public bool TimedOut;
            public string Stdout;
            public string Stderr;
        }

        /// <summary>执行 git 子命令（UTF-8 解码，quotepath=false 让非 ASCII 路径原样输出）。</summary>
        private static GitRun RunGit(string subArgs, int internalTimeoutSec)
        {
            var r = new GitRun();
            var so = new StringBuilder();
            var se = new StringBuilder();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git.exe",
                    Arguments = "-c core.quotepath=false --no-optional-locks " + subArgs,
                    WorkingDirectory = CodeTools.EffectiveRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = new UTF8Encoding(false),
                    StandardErrorEncoding = new UTF8Encoding(false),
                };
                using (var p = new Process { StartInfo = psi })
                {
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (so) so.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (se) se.AppendLine(e.Data); };
                    p.Start();
                    r.Started = true;
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(internalTimeoutSec * 1000))
                    {
                        r.TimedOut = true;
                        try { KillTree(p.Id); } catch { }
                        try { p.WaitForExit(5000); } catch { }
                    }
                    try { p.WaitForExit(); } catch { }
                    r.ExitCode = p.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // git.exe 不在 PATH： native error 2（系统找不到指定的文件）
                r.Stderr = "git not found on PATH: " + ex.Message;
            }
            catch (Exception ex)
            {
                r.Stderr = ex.Message;
            }
            r.Stdout = so.ToString();
            r.Stderr = (r.Stderr ?? "") + se.ToString();
            return r;
        }

        private static void KillTree(int pid)
        {
            using (var tk = Process.Start(new ProcessStartInfo
            {
                FileName = "taskkill",
                Arguments = "/pid " + pid + " /T /F",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }))
            {
                tk?.WaitForExit(5000);
            }
        }

        private static string Err(string msg, string hint = null, string stderrDigest = null) =>
            SafeJson.Serialize(new { error = msg, hint, stderr = stderrDigest });

        private static string StderrDigest(string stderr) =>
            string.IsNullOrEmpty(stderr) ? null : (stderr.Length > 300 ? stderr.Substring(0, 300) + "…" : stderr);

        private static bool IsNotARepo(string stderr) =>
            stderr != null && (stderr.IndexOf("not a git repository", StringComparison.OrdinalIgnoreCase) >= 0
                            || stderr.IndexOf("does not have a commit checked out", StringComparison.OrdinalIgnoreCase) >= 0);

        // ── git_status ─────────────────────────────────────────────

        [AgentTool("git_status",
            "Show the working tree status as structured JSON: {branch, upstream, ahead, behind, entries:[{staged, worktree, path}]}. " +
            "Read-only, safe to call anytime.",
            NeedsWrite = false, RunsOffSta = true, TimeoutSeconds = 30)]
        public static string Status()
        {
            var r = RunGit("status --porcelain=v1 -z -b", 25);
            if (!r.Started) return Err("git is not available on PATH", "Install git or use run_command fallback", StderrDigest(r.Stderr));
            if (r.TimedOut) return Err("git status timed out");
            if (r.ExitCode != 0)
                return Err(IsNotARepo(r.Stderr) ? "not a git repository (or any parent)" : "git status failed",
                    IsNotARepo(r.Stderr) ? "This directory is not inside a git repository." : null, StderrDigest(r.Stderr));

            string branch = null, upstream = null; int? ahead = null, behind = null;
            var entries = new List<object>();
            var parts = r.Stdout.Split('\0');
            int i = 0;
            // 首段（-b）：## <branch>...<upstream> [ahead N, behind M]（detached: ## HEAD (no branch)）
            if (i < parts.Length && parts[i].StartsWith("## ", StringComparison.Ordinal))
            {
                var header = parts[i].Substring(3).Trim();
                i++;
                int br = header.IndexOf("...", StringComparison.Ordinal);
                if (br >= 0)
                {
                    branch = header.Substring(0, br);
                    var rest = header.Substring(br + 3);
                    int sp = rest.IndexOf(' ');
                    upstream = sp >= 0 ? rest.Substring(0, sp) : rest;
                    var lb = rest.IndexOf('[');
                    if (lb >= 0)
                    {
                        var inner = rest.Substring(lb + 1).TrimEnd(']');
                        foreach (var tok in inner.Split(','))
                        {
                            var t = tok.Trim();
                            if (t.StartsWith("ahead ", StringComparison.Ordinal) && int.TryParse(t.Substring(6), out var a)) ahead = a;
                            else if (t.StartsWith("behind ", StringComparison.Ordinal) && int.TryParse(t.Substring(7), out var b)) behind = b;
                        }
                    }
                }
                else branch = header;
            }
            while (i < parts.Length)
            {
                var e = parts[i];
                if (string.IsNullOrEmpty(e)) { i++; continue; }
                if (e.Length < 4) { i++; continue; }
                var xy = e.Substring(0, 2);
                var path = e.Substring(3);
                i++;
                // R/C 重命名条目：下一 NUL 段是旧路径——消费之（不解码回显，只防错位）
                if (xy[0] == 'R' || xy[0] == 'C') i++;
                entries.Add(new { staged = xy[0] == '?' ? "?" : (xy[0] == ' ' ? null : xy[0].ToString()), worktree = xy[1] == ' ' ? null : xy[1].ToString(), path });
            }
            return SafeJson.Serialize(new { branch, upstream, ahead, behind, count = entries.Count, entries });
        }

        // ── git_diff ───────────────────────────────────────────────

        [AgentTool("git_diff",
            "Show changes as structured data. mode=numstat (default): {files:[{path, add, del}]} (add/del are ints, binary files are \"-\"). " +
            "mode=text: unified diff raw text (200KB cap, truncated flag). staged=true to diff the index instead of the worktree. " +
            "Optional path filter.",
            NeedsWrite = false, RunsOffSta = true, TimeoutSeconds = 60)]
        public static string Diff(
            [AgentParam(Description = "numstat (default, compact per-file counts) | text (unified diff)")] string mode = "numstat",
            [AgentParam(Description = "Diff staged (index) changes instead of worktree (default false)")] bool staged = false,
            [AgentParam(Description = "Optional path filter (relative)")] string path = null)
        {
            var pathArg = string.IsNullOrEmpty(path) ? "" : " -- " + Quote(path);
            if (string.Equals(mode, "text", StringComparison.OrdinalIgnoreCase))
            {
                var r = RunGit("diff " + (staged ? "--cached " : "") + "--no-color" + pathArg, 55);
                if (!r.Started) return Err("git is not available on PATH", null, StderrDigest(r.Stderr));
                if (r.TimedOut) return Err("git diff timed out");
                if (r.ExitCode != 0)
                    return Err(IsNotARepo(r.Stderr) ? "not a git repository" : "git diff failed", null, StderrDigest(r.Stderr));
                const int cap = 200 * 1024;
                var text = r.Stdout;
                bool truncated = false;
                if (text.Length > cap) { text = text.Substring(0, cap); truncated = true; }
                return SafeJson.Serialize(new { mode = "text", truncated, chars = text.Length, diff = text });
            }

            var rn = RunGit("diff " + (staged ? "--cached " : "") + "--numstat" + pathArg, 55);
            if (!rn.Started) return Err("git is not available on PATH", null, StderrDigest(rn.Stderr));
            if (rn.TimedOut) return Err("git diff timed out");
            if (rn.ExitCode != 0)
                return Err(IsNotARepo(rn.Stderr) ? "not a git repository" : "git diff failed", null, StderrDigest(rn.Stderr));
            var files = new List<object>();
            foreach (var raw in rn.Stdout.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (string.IsNullOrEmpty(line)) continue;
                var tabs = line.Split('\t');
                if (tabs.Length < 3) continue;
                files.Add(new { add = tabs[0], del = tabs[1], path = string.Join("\t", tabs.Skip(2)) });
            }
            return SafeJson.Serialize(new { mode = "numstat", files, count = files.Count });
        }

        // ── git_log ────────────────────────────────────────────────

        [AgentTool("git_log",
            "Show commit log: [{hash, author, date, subject}]. Optional path filter limits to commits touching that path. " +
            "Dates are ISO. Read-only.",
            NeedsWrite = false, RunsOffSta = true, TimeoutSeconds = 30)]
        public static string Log(
            [AgentParam(Description = "Optional path filter (relative)")] string path = null,
            [AgentParam(Description = "Max commits (default 20)")] int n = 20)
        {
            var count = Math.Max(1, Math.Min(n, 100));
            var pathArg = string.IsNullOrEmpty(path) ? "" : " -- " + Quote(path);
            var r = RunGit("log -n " + count + " --date=iso --pretty=format:%H%x1f%an%x1f%ad%x1f%s" + pathArg, 25);
            if (!r.Started) return Err("git is not available on PATH", null, StderrDigest(r.Stderr));
            if (r.TimedOut) return Err("git log timed out");
            if (r.ExitCode != 0)
                return Err(IsNotARepo(r.Stderr) ? "not a git repository" : "git log failed", null, StderrDigest(r.Stderr));
            var commits = new List<object>();
            foreach (var raw in r.Stdout.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (string.IsNullOrEmpty(line)) continue;
                var f = line.Split('\x1f');
                if (f.Length < 4) continue;
                commits.Add(new { hash = f[0], author = f[1], date = f[2], subject = string.Join("\x1f", f.Skip(3)) });
            }
            return SafeJson.Serialize(new { count = commits.Count, commits });
        }

        /// <summary>路径含空格/特殊字符时的引用（git 侧不需要 shell 引号，但防参数注入——拒绝控制字符）。</summary>
        private static string Quote(string p)
        {
            if (p.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) throw new ArgumentException("invalid path");
            return p.Trim();
        }
    }
}

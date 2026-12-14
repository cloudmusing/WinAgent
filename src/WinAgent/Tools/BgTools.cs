using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent
{
    /// <summary>
    /// 后台进程工具（P4）：bg_run 立即返回 shellId（长任务不占住对话轮），bg_read 增量读
    /// 输出，bg_kill 杀树（taskkill /T /F——Win7 无嵌套 Job，本进程若已被沙箱置入 Job，
    /// AssignProcessToJobObject 会失败，杀树兜底是唯一可靠清理，roadmap §6 口径）。
    /// 输出环形缓冲每进程 200KB；应用退出 KillAll 收尾（MainWindow Closed / headless finally）。
    /// 边界（明示给模型与用户）：后台命令写盘**不受轮快照保护**——工具描述与 README 同口径。
    /// 注册表为进程内共享静态——子代理闭集排除 bg_run/bg_kill（防子代理污染主线 shell 表），
    /// bg_read 只读保留。
    /// </summary>
    public static class BgTools
    {
        private sealed class BgProc
        {
            public Process Process;
            public StringBuilder Output = new StringBuilder();
            public int ReadCursor;               // 已被 bg_read 消费的字符位
            public DateTime StartedAt;
            /// <summary>归属会话（多会话并发 D 阶段，2026-10-05）：bg_run 启动时从 ambient 打标；
            /// 0 = 无轮上下文（本地功能/dev 驱动）不设防。注册表跨会话共享（容量/回收口径不变）。</summary>
            public long OwnerConversationId;
        }

        private static readonly object _sync = new object();
        private static readonly Dictionary<string, BgProc> _procs = new Dictionary<string, BgProc>(StringComparer.Ordinal);
        private static int _nextId;

        private const int MaxBufferChars = 200 * 1024;   // 环形缓冲上限（超出掐头，游标随之前移）

        [AgentTool("bg_run",
            "Start a LONG-RUNNING command in the background and return immediately with a shellId. " +
            "Poll new output with bg_read(shellId); stop with bg_kill(shellId). Runs via cmd.exe /d /c, output (stdout+stderr, merged) buffered to 200KB per shell. " +
            "Use for dev servers, watchers, long builds that would block the conversation. " +
            "NOTE: files written by background commands are NOT covered by turn checkpoints.",
            NeedsWrite = true, RunsOffSta = true)]
        public static string Run(
            [AgentParam(Description = "Command line to execute (interpreted by cmd.exe)", Required = true)] string command,
            [AgentParam(Description = "Working directory (default = working directory)")] string workingDir = null)
        {
            if (string.IsNullOrWhiteSpace(command)) return Err("command is required");
            try
            {
                var dir = string.IsNullOrEmpty(workingDir)
                    ? CodeTools.EffectiveRoot
                    : System.IO.Path.GetFullPath(System.IO.Path.Combine(CodeTools.EffectiveRoot, workingDir));
                if (!System.IO.Directory.Exists(dir)) return Err($"Working directory not found: {dir}");

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/d /c " + command,
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Default,   // cmd 输出=控制台码页（中文 Windows=GBK），与 run_command 同口径
                    StandardErrorEncoding = Encoding.Default,
                };

                var p = new Process { StartInfo = psi };
                var bg = new BgProc
                {
                    Process = p,
                    StartedAt = DateTime.Now,
                    OwnerConversationId = WinAgent.Core.Agent.ToolExecutionContext.SessionConversationId ?? 0,
                };
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (_sync) AppendLocked(bg, e.Data + "\n"); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (_sync) AppendLocked(bg, e.Data + "\n"); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                string id;
                lock (_sync)
                {
                    // 清掉已退出且读空的旧进程，防表无限增长（保留未读完的最近 8 个）
                    var dead = _procs.Where(kv => kv.Value.Process.HasExited && kv.Value.ReadCursor >= kv.Value.Output.Length).ToList();
                    foreach (var kv in dead) _procs.Remove(kv.Key);
                    if (_procs.Count > 8)
                        foreach (var kv in _procs.OrderBy(kv => kv.Value.StartedAt).Take(_procs.Count - 8).ToList())
                            _procs.Remove(kv.Key);
                    id = "bg" + (++_nextId);
                    _procs[id] = bg;
                }
                return SafeJson.Serialize(new { shellId = id, started = true, pid = p.Id, workingDir = dir });
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        [AgentTool("bg_read",
            "Read NEW output since your last bg_read call for a background shell. Returns {shellId, running, exitCode, output, pendingChars}. " +
            "exitCode is present once the process exits; output may be empty when nothing new happened.",
            NeedsWrite = false, RunsOffSta = true)]
        public static string Read(
            [AgentParam(Description = "shellId returned by bg_run", Required = true)] string shellId,
            [AgentParam(Description = "Max chars to return (default 8000, cap 60000)")] int maxChars = 8000)
        {
            lock (_sync)
            {
                if (!_procs.TryGetValue(shellId ?? "", out var bg))
                    return Err($"Unknown shellId: {shellId}. Shells already fully read are reaped — start a new one with bg_run.");
                var take = Math.Max(200, Math.Min(maxChars, 60000));
                var available = bg.Output.Length - bg.ReadCursor;
                var chunk = available > 0 ? bg.Output.ToString(bg.ReadCursor, Math.Min(available, take)) : "";
                bg.ReadCursor += chunk.Length;
                var running = false;
                int? exit = null;
                try { running = !bg.Process.HasExited; if (!running) exit = bg.Process.ExitCode; }
                catch { }
                return SafeJson.Serialize(new
                {
                    shellId,
                    running,
                    exitCode = exit,
                    output = chunk,
                    pendingChars = Math.Max(0, bg.Output.Length - bg.ReadCursor),
                });
            }
        }

        [AgentTool("bg_kill",
            "Kill a background shell's process tree (taskkill /T /F). Buffered output stays readable via bg_read until fully consumed.",
            NeedsWrite = true, RunsOffSta = true)]
        public static string Kill(
            [AgentParam(Description = "shellId returned by bg_run", Required = true)] string shellId)
        {
            lock (_sync)
            {
                if (!_procs.TryGetValue(shellId ?? "", out var bg))
                    return Err($"Unknown shellId: {shellId}");
                // 归属校验（多会话并发 D 阶段）：bg_kill 只允许会话自己的轮或无主 shell；
                // bg_read 保持开放（只读）。无 ambient（本地功能/dev 驱动）放行（旧行为）。
                var caller = WinAgent.Core.Agent.ToolExecutionContext.SessionConversationId ?? 0;
                if (caller != 0 && bg.OwnerConversationId != 0 && bg.OwnerConversationId != caller)
                    return Err("shellId belongs to another conversation (bg_kill is restricted to the conversation that started the shell).");
                try
                {
                    if (!bg.Process.HasExited) KillTree(bg.Process.Id);
                    try { bg.Process.WaitForExit(5000); } catch { }
                    return SafeJson.Serialize(new { shellId, killed = true, running = !bg.Process.HasExited });
                }
                catch (Exception ex) { return Err(ex.Message); }
            }
        }

        /// <summary>应用退出收尾：杀掉全部仍在跑的后台进程树（MainWindow Closed / headless finally）。</summary>
        internal static void KillAll()
        {
            lock (_sync)
            {
                foreach (var bg in _procs.Values)
                {
                    try { if (!bg.Process.HasExited) KillTree(bg.Process.Id); } catch { }
                }
                _procs.Clear();
            }
        }

        /// <summary>当前活动 shell 数（GuiTest/诊断）。</summary>
        internal static int ActiveCount
        {
            get { lock (_sync) return _procs.Values.Count(bg => { try { return !bg.Process.HasExited; } catch { return false; } }); }
        }

        private static void AppendLocked(BgProc bg, string text)
        {
            // 调用方已持锁；超限掐头并同步前移游标（已读位不回退）
            bg.Output.Append(text);
            if (bg.Output.Length > MaxBufferChars)
            {
                var overflow = bg.Output.Length - MaxBufferChars;
                bg.Output.Remove(0, overflow);
                bg.ReadCursor = Math.Max(0, bg.ReadCursor - overflow);
            }
        }

        private static void KillTree(int pid)
        {
            // net472 无 Process.Kill(entireProcessTree)；taskkill /T /F 是 Win7 起就有的等价物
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

        private static string Err(string msg) => SafeJson.Serialize(new { error = msg });
    }
}

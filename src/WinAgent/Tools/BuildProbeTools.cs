using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent
{
    /// <summary>
    /// build_probe（P4 LSP 一期）：封装 MSBuild 构建并结构化解析 error/warning——
    /// 相比 run_command 的裸文本，模型拿到的是 {errors:[{file,line,col,code,message}],...}
    /// 可直接定位修复。MSBuild 探测链：环境变量 WINAGENT_MSBUILD → VS18/VS2022/VS17 各布局
    /// （Community/BuildTools/Professional）→ Framework64 v4.0.30319 兜底（classic 无包引用
    /// 工程可用）。诊断行格式兼容中英文 MSBuild（error/错误、warning/警告）。
    /// NeedsWrite=true（构建写 obj/bin）；子代理闭集保留（委托审计构建失败是正当场景，
    /// 写边界由权限卡透传）。
    /// </summary>
    public static class BuildProbeTools
    {
        [AgentTool("build_probe",
            "Build a solution/project with MSBuild and return STRUCTURED results: {errors:[{file,line,col,code,message}], warnings:[...], exitCode, durationMs, tail}. " +
            "Target defaults to the first .sln (then .csproj) in the working directory. " +
            "configuration default Debug. nodeReuse:false so no MSBuild worker lingers.",
            NeedsWrite = true, RunsOffSta = true, TimeoutSeconds = 915)]
        public static string Probe(
            [AgentParam(Description = "Solution/project path (default: first .sln/.csproj in working directory)")] string target = null,
            [AgentParam(Description = "Build configuration (default Debug)")] string configuration = "Debug",
            [AgentParam(Description = "Explicit MSBuild.exe path override (default: auto-detect)")] string msbuildPath = null)
        {
            try
            {
                var msbuild = ResolveMsbuild(msbuildPath);
                if (msbuild == null)
                    return Err("MSBuild not found. Set the WINAGENT_MSBUILD environment variable to a full path, or pass msbuildPath.",
                        "probed: VS18/VS2022/VS17 install roots + Framework64 v4.0.30319");

                var targetPath = ResolveTarget(target);
                if (targetPath == null)
                    return Err("No .sln/.csproj found in working directory: " + CodeTools.EffectiveRoot);
                if (!File.Exists(targetPath)) return Err($"Target not found: {targetPath}");

                var config = string.IsNullOrWhiteSpace(configuration) ? "Debug" : configuration;
                var psi = new ProcessStartInfo
                {
                    FileName = msbuild,
                    Arguments = "\"" + targetPath + "\" -t:Build -p:Configuration=" + config +
                                " -verbosity:minimal -nologo -nodeReuse:false",
                    WorkingDirectory = Path.GetDirectoryName(targetPath) ?? CodeTools.EffectiveRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Default,   // MSBuild 本地化输出=控制台码页
                    StandardErrorEncoding = Encoding.Default,
                };

                var sw = Stopwatch.StartNew();
                var so = new StringBuilder();
                var se = new StringBuilder();
                using (var p = new Process { StartInfo = psi })
                {
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (so) so.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (se) se.AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    // 内部预算 900s + 杀树排空 5s，外层特性 915s（run_command 615=600+15 同口径）
                    if (!p.WaitForExit(900_000))
                    {
                        try { KillTree(p.Id); } catch { }
                        try { p.WaitForExit(5000); } catch { }
                        return Err("MSBuild timed out after 900s (killed). Narrow the target or fix an infinite build step.");
                    }
                    try { p.WaitForExit(); } catch { }

                    var fullText = so.ToString() + se.ToString();
                    var errors = new List<object>();
                    var warnings = new List<object>();
                    foreach (var raw in fullText.Split('\n'))
                    {
                        var m = DiagRx.Match(raw.TrimEnd('\r'));
                        if (!m.Success) continue;
                        var level = m.Groups["level"].Value;
                        var isErr = level.Equals("error", StringComparison.OrdinalIgnoreCase)
                                 || level == "错误";
                        var item = new
                        {
                            file = m.Groups["file"].Value,
                            line = int.TryParse(m.Groups["line"].Value, out var ln) ? ln : 0,
                            col = m.Groups["col"].Success && int.TryParse(m.Groups["col"].Value, out var cl) ? cl : 0,
                            code = m.Groups["code"].Value,
                            message = m.Groups["msg"].Value.Trim(),
                        };
                        if (isErr) errors.Add(item);
                        else warnings.Add(item);
                    }

                    var tail = fullText.Length > 2048 ? fullText.Substring(fullText.Length - 2048) : fullText;
                    return SafeJson.Serialize(new
                    {
                        msbuild = Path.GetFileName(msbuild),
                        target = targetPath,
                        configuration = config,
                        exitCode = p.ExitCode,
                        durationMs = sw.ElapsedMilliseconds,
                        errorCount = errors.Count,
                        warningCount = warnings.Count,
                        errors = errors.Take(50).ToList(),
                        warnings = warnings.Take(50).ToList(),
                        tail,
                    });
                }
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        // MSBuild/CSC 诊断行：file(line,col): error CS0117: msg 或中文 "错误 CS0117"
        private static readonly Regex DiagRx = new Regex(
            @"^(?<file>[^(\r\n]+?)\((?<line>\d+)(?:,(?<col>\d+)\))?:\s+(?<level>error|warning|错误|警告)\s+(?<code>[A-Z]+\d+):\s*(?<msg>.*)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        internal static string ResolveMsbuild(string explicitPath)
        {
            if (!string.IsNullOrEmpty(explicitPath) && File.Exists(explicitPath)) return explicitPath;
            var env = Environment.GetEnvironmentVariable("WINAGENT_MSBUILD");
            if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;

            var candidates = new List<string>();
            foreach (var vsRoot in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft Visual Studio"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio"),
            })
            {
                if (!Directory.Exists(vsRoot)) continue;
                foreach (var ver in new[] { "18", "17", "16" })
                foreach (var sku in new[] { "Community", "BuildTools", "Professional", "Enterprise" })
                    candidates.Add(Path.Combine(vsRoot, ver, sku, "MSBuild", "Current", "Bin", "MSBuild.exe"));
            }
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"));
            return candidates.FirstOrDefault(File.Exists);
        }

        private static string ResolveTarget(string target)
        {
            if (!string.IsNullOrEmpty(target))
            {
                var full = Path.IsPathRooted(target) ? target : Path.Combine(CodeTools.EffectiveRoot, target);
                return full;
            }
            var root = CodeTools.EffectiveRoot;
            var sln = Directory.GetFiles(root, "*.sln").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (sln != null) return sln;
            var csproj = Directory.GetFiles(root, "*.csproj").FirstOrDefault();
            return csproj;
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

        private static string Err(string msg, string hint = null) => SafeJson.Serialize(new { error = msg, hint });
    }
}

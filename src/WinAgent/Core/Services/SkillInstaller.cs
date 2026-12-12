using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WinAgent.Core.Agent;

namespace WinAgent.Core.Services
{
    /// <summary>/skills install|uninstall 的实现（2026-10-06）。
    /// 安装单元识别——「39 条 vs 1 条」的教训：路由型合集必须整包装成一个技能目录，
    /// 平铺会把路由文件丢掉、把 39 个子模块全部顶到列表上。识别规则（按序）：
    ///   1) 目录本身有 SKILL.md      → 一个安装单元（单技能或路由合集，子模块随包走，按需读取）
    ///   2) 有 skills\ 子目录        → 对 skills\ 递归同样规则（reverse-skill 这类仓库形态）
    ///   3) 直接子目录含 SKILL.md    → 散装合集，每个子目录各装一个技能
    /// 目标根由调用方传入：默认 %AppData%\WinAgent\skills（用户全局，跨项目、不随构建清理），
    /// --project 时为 <项目>\.agents\skills（会进项目技能选择器）。copy 为快照语义；
    /// 目标同名目录已存在 → 整目录覆盖（=更新）。.git / node_modules 不随包拷贝。
    /// </summary>
    public static class SkillInstaller
    {
        private static readonly string[] ExcludedDirNames = { ".git", "node_modules" };
        private const int MaxDetectDepth = 5;

        /// <summary>用户全局技能根（与 SkillResolver 的全局发现根同口径）。</summary>
        public static string GlobalRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "WinAgent", "skills");

        /// <summary>项目技能根（--project 安装目标，即项目级 .agents\skills 发现根）。</summary>
        public static string ProjectRoot(string projectDir)
            => string.IsNullOrEmpty(projectDir) ? null : Path.Combine(projectDir, ".agents", "skills");

        public sealed class InstallUnit
        {
            public string Dir { get; set; }
            public string SkillName { get; set; }
            /// <summary>单元本身是"目录含 SKILL.md 且子目录里还有 SKILL.md"的路由/合集形态。</summary>
            public bool IsRouter { get; set; }
        }

        public sealed class InstallEntry
        {
            public string SkillName { get; set; }
            public string TargetDir { get; set; }
            public bool IsRouter { get; set; }
            /// <summary>目标同名目录已存在，本次为覆盖更新。</summary>
            public bool Updated { get; set; }
        }

        public sealed class InstallResult
        {
            public List<InstallEntry> Entries { get; } = new List<InstallEntry>();
            public List<string> Errors { get; } = new List<string>();
            public long FileCount { get; set; }
            public long ByteCount { get; set; }
            public bool Success => Errors.Count == 0 && Entries.Count > 0;
        }

        /// <summary>识别源目录里的安装单元（规则见类注释）。无技能返回空列表。</summary>
        public static List<InstallUnit> DetectUnits(string sourceDir)
            => DetectUnitsCore(sourceDir, 0);

        private static List<InstallUnit> DetectUnitsCore(string dir, int depth)
        {
            var none = new List<InstallUnit>();
            if (depth > MaxDetectDepth || !Directory.Exists(dir))
                return none;

            // 规则 1：目录本身就是一个技能（单技能或路由合集）
            if (File.Exists(Path.Combine(dir, "SKILL.md")))
            {
                var name = SkillNameOf(dir);
                return new List<InstallUnit>
                {
                    new InstallUnit
                    {
                        Dir = dir,
                        SkillName = name,
                        IsRouter = Directory.EnumerateDirectories(dir)
                            .Any(sub => File.Exists(Path.Combine(sub, "SKILL.md")))
                    }
                };
            }

            // 规则 2：仓库形态——skills\ 子目录里才是技能
            var inner = Path.Combine(dir, "skills");
            if (Directory.Exists(inner))
            {
                var units = DetectUnitsCore(inner, depth + 1);
                if (units.Count > 0) return units;
            }

            // 规则 3：散装合集——直接子目录各是一个技能
            return Directory.EnumerateDirectories(dir)
                .Where(sub => File.Exists(Path.Combine(sub, "SKILL.md")))
                .Select(sub => new InstallUnit { Dir = sub, SkillName = SkillNameOf(sub) })
                .ToList();
        }

        /// <summary>把 sourcePath 处的技能安装/更新到 targetRoot。解析环境变量与引号；结果含逐单元明细。</summary>
        public static InstallResult Install(string sourcePath, string targetRoot)
        {
            var result = new InstallResult();
            try
            {
                var src = Path.GetFullPath(
                    Environment.ExpandEnvironmentVariables(sourcePath.Trim().Trim('"').Trim()));
                if (!Directory.Exists(src))
                {
                    result.Errors.Add($"源目录不存在: {src}");
                    return result;
                }

                var units = DetectUnits(src);
                if (units.Count == 0)
                {
                    result.Errors.Add("未识别到技能：目录里没有 SKILL.md，也没有含 SKILL.md 的子目录或 skills\\ 子目录");
                    return result;
                }

                Directory.CreateDirectory(targetRoot);
                foreach (var unit in units)
                {
                    // dirName 经消毒不含路径分隔符，target 必然落在 targetRoot 之内；同名先删=更新
                    var dirName = SanitizeDirName(unit.SkillName);
                    var target = Path.Combine(targetRoot, dirName);
                    var updated = Directory.Exists(target);
                    if (updated)
                        Directory.Delete(target, true);
                    CopyTree(unit.Dir, target, result);
                    result.Entries.Add(new InstallEntry
                    {
                        SkillName = unit.SkillName,
                        TargetDir = target,
                        IsRouter = unit.IsRouter,
                        Updated = updated
                    });
                }
            }
            catch (Exception ex)
            {
                result.Errors.Add($"安装失败: {ex.Message}");
            }

            if (result.Success)
                SkillResolver.InvalidateCache();
            return result;
        }

        /// <summary>删除一个已安装技能的目录（调用方负责校验路径位于可管理的技能根之内）。</summary>
        public static void Uninstall(string skillDir)
        {
            if (Directory.Exists(skillDir))
                Directory.Delete(skillDir, true);
            SkillResolver.InvalidateCache();
        }

        /// <summary>读单元 SKILL.md 的 frontmatter name（复用 SkillResolver 解析；缺 name 回退目录名）。</summary>
        private static string SkillNameOf(string unitDir)
        {
            try { return SkillResolver.ParseSkillMd(Path.Combine(unitDir, "SKILL.md"), 0).Name; }
            catch { return new DirectoryInfo(unitDir).Name; }
        }

        /// <summary>技能目录名消毒：只留字母数字与 - _ .，其余替换为 '-'；结果为空回退 "skill"。</summary>
        internal static string SanitizeDirName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "skill";
            var chars = name.Trim().Select(c =>
                char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '-').ToArray();
            var s = new string(chars).Trim('.', '-', '_');
            return s.Length == 0 ? "skill" : s;
        }

        private static void CopyTree(string sourceDir, string targetDir, InstallResult result)
        {
            Directory.CreateDirectory(targetDir);
            foreach (var file in Directory.EnumerateFiles(sourceDir))
            {
                try
                {
                    var dest = Path.Combine(targetDir, Path.GetFileName(file));
                    File.Copy(file, dest, overwrite: true);
                    result.FileCount++;
                    result.ByteCount += new FileInfo(file).Length;
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"跳过文件 {file}: {ex.Message}");
                }
            }
            foreach (var sub in Directory.EnumerateDirectories(sourceDir))
            {
                if (ExcludedDirNames.Contains(new DirectoryInfo(sub).Name, StringComparer.OrdinalIgnoreCase))
                    continue;
                CopyTree(sub, Path.Combine(targetDir, new DirectoryInfo(sub).Name), result);
            }
        }
    }
}

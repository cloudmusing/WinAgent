using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;

namespace WinAgent.Core.Agent
{
    public class PreprocessResult
    {
        public bool Handled { get; set; }
        public string DisplayText { get; set; }
        public string ModifiedInput { get; set; }
        public string SkillContext { get; set; }
        /// <summary>SkillContext 对应的技能名（2026-10-05：注入块标注用）。</summary>
        public string SkillName { get; set; }
        public bool ClearConversation { get; set; }
    }

    public static class MessagePreprocessor
    {
        /// <param name="includeBareSkill">裸技能名检测（首词命中技能即隐式注入正文）。
        /// GUI 不启用（2026-10-05）：正常句子撞上技能名的误触发面大；技能只经 / 前缀或芯片附着。</param>
        public static PreprocessResult Process(string input, string workbookPath, ModelConfig currentModel = null, bool includeBareSkill = false)
        {
            if (string.IsNullOrWhiteSpace(input))
                return new PreprocessResult { ModifiedInput = input };

            var trimmed = input.Trim();

            // Stage 1: Slash commands
            if (trimmed.StartsWith("/"))
                return HandleSlashCommand(trimmed, workbookPath, currentModel);

            // Stage 2: Bare skill detection（可选，默认关）
            if (includeBareSkill)
            {
                var firstWord = ExtractFirstWord(trimmed);
                if (!string.IsNullOrEmpty(firstWord) && LooksLikeSkillName(firstWord))
                {
                    var nameMap = SkillResolver.BuildNameMap(workbookPath);
                    if (nameMap.TryGetValue(firstWord.ToLowerInvariant(), out var skill))
                    {
                        return new PreprocessResult
                        {
                            ModifiedInput = trimmed,
                            SkillContext = skill.Body,
                            SkillName = skill.Name
                        };
                    }
                }
            }

            // Stage 3: Regular message passthrough
            return new PreprocessResult { ModifiedInput = trimmed };
        }

        private static PreprocessResult HandleSlashCommand(string input, string workbookPath, ModelConfig currentModel)
        {
            var parts = input.Substring(1).Split(new[] { ' ' }, 3);
            var cmd = parts[0].ToLowerInvariant();
            var args = parts.Length > 1 ? parts[1] : null;
            var rest = parts.Length > 2 ? parts[2] : null;

            switch (cmd)
            {
                case "help":
                    return HelpCommand();

                case "skills":
                case "skill":
                    return SkillsCommand(args, rest, workbookPath);

                case "init":
                    return InitCommand(workbookPath);

                case "clear":
                    return new PreprocessResult
                    {
                        Handled = true,
                        ClearConversation = true,
                        DisplayText = "Conversation cleared."
                    };

                case "model":
                    return ModelCommand(currentModel);

                case "reload":
                    return ReloadCommand(workbookPath);

                case "memory":
                    return MemoryCommand(workbookPath);

                default:
                    return new PreprocessResult { ModifiedInput = input };
            }
        }

        private static PreprocessResult HelpCommand()
        {
            var text = "## Available Commands\n\n"
                + "- `/help` — Show this help\n"
                + "- `/skills [list]` — List available skills\n"
                + "- `/skills <name> [args]` — Invoke a skill\n"
                + "- `/skills install <path> [--project]` — Install a skill pack (router packs install as one skill)\n"
                + "- `/skills uninstall <name>` — Remove an installed skill\n"
                + "- `/init` — Create CLAUDE.md template in workbook directory\n"
                + "- `/clear` — Clear current conversation\n"
                + "- `/model` — Show current model info\n"
                + "- `/reload` — Reload CLAUDE.md and skills cache\n"
                + "- `/memory` — Show loaded instruction files\n\n"
                + "You can also invoke skills by typing the skill name as the first word.";
            return new PreprocessResult { Handled = true, DisplayText = text };
        }

        private static PreprocessResult SkillsCommand(string args, string rest, string workbookPath)
        {
            // install/uninstall 是子命令而非技能名（真实技能叫这名字的概率可忽略）
            var sub = args?.ToLowerInvariant();
            if (sub == "install") return SkillsInstallCommand(rest, workbookPath);
            if (sub == "uninstall") return SkillsUninstallCommand(rest, workbookPath);

            if (args == null || args == "list")
            {
                SkillResolver.InvalidateCache();
                var skills = SkillResolver.Discover(workbookPath);
                if (skills.Count == 0)
                    return new PreprocessResult { Handled = true, DisplayText = "No skills found." };

                var text = "## Available Skills\n\n";
                foreach (var s in skills)
                {
                    var src = s.Distance == SkillResolver.EmbeddedDistance ? "embedded"
                        : s.Distance == SkillResolver.InstallDistance ? "install"
                        : s.Distance == SkillResolver.GlobalDistance ? "global"
                        : $"distance={s.Distance}";
                    text += $"- **{s.Name}** — {s.Description} ({src})\n";
                }
                return new PreprocessResult { Handled = true, DisplayText = text };
            }

            var skillName = args.ToLowerInvariant();
            var nameMap = SkillResolver.BuildNameMap(workbookPath);
            if (!nameMap.TryGetValue(skillName, out var skill))
                return new PreprocessResult { Handled = true, DisplayText = $"Skill '{args}' not found. Use /skills list to see available skills." };

            var fullInput = rest != null ? $"{args} {rest}" : args;
            return new PreprocessResult { ModifiedInput = fullInput, SkillContext = skill.Body, SkillName = skill.Name };
        }

        /// <summary>/skills install &lt;路径&gt; [--project]：装到用户全局根（默认）或当前项目 .agents\skills。
        /// 形状识别在 SkillInstaller（路由合集整包装、仓库取 skills\ 内层、散装平铺）；同名覆盖=更新。</summary>
        private static PreprocessResult SkillsInstallCommand(string rest, string workbookPath)
        {
            if (string.IsNullOrWhiteSpace(rest))
                return new PreprocessResult { Handled = true, DisplayText =
                    "用法: /skills install <路径> [--project]\n" +
                    "  默认装到用户全局 %AppData%\\WinAgent\\skills（跨项目可用）；\n" +
                    "  --project 装到当前项目 .agents\\skills（会进技能选择器）。\n" +
                    "  自动识别: 目录含 SKILL.md=整包一个技能(路由合集也如此)；\n" +
                    "  有 skills\\ 子目录=仓库形态取内层；子目录散装=逐个平铺。同名已装则覆盖更新。" };

            // 剥离 --project 标志（兼容路径带引号和空格：标志只认末尾独立 token）
            var path = rest.Trim();
            bool toProject = false;
            if (path.EndsWith("--project", StringComparison.OrdinalIgnoreCase))
            {
                toProject = true;
                path = path.Substring(0, path.Length - "--project".Length);
            }
            else
            {
                var idx = path.LastIndexOf(" --project", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    toProject = true;
                    path = path.Substring(0, idx);
                }
            }
            path = path.Trim().Trim('"').Trim();

            string root;
            if (toProject)
            {
                var projectDir = PathHelper.NormalizeWorkbookPath(workbookPath);
                if (projectDir == null)
                    return new PreprocessResult { Handled = true, DisplayText = "当前未打开项目：--project 安装需要先打开/保存项目目录。" };
                root = SkillInstaller.ProjectRoot(projectDir);
            }
            else
            {
                root = SkillInstaller.GlobalRoot;
            }

            var result = SkillInstaller.Install(path, root);
            if (!result.Success)
                return new PreprocessResult { Handled = true, DisplayText = "安装失败:\n- " + string.Join("\n- ", result.Errors) };

            var text = $"已安装 {result.Entries.Count} 个技能 → {root}\n";
            foreach (var e in result.Entries)
                text += $"- **{e.SkillName}**（{(e.IsRouter ? "路由合集·整包" : "单技能")}）{(e.Updated ? "·覆盖更新" : "")} ← {e.TargetDir}\n";
            text += $"\n共 {result.FileCount} 个文件（{result.ByteCount / 1024} KB）。";
            text += "\n注意: 系统提示词里的技能列表从新会话开始生效；本会话立即可用 /skills <名称> 或 read_skill_text 调用。";
            return new PreprocessResult { Handled = true, DisplayText = text };
        }

        /// <summary>/skills uninstall &lt;名称&gt;：按当前发现结果定位技能目录并删除。
        /// 只允许删用户全局根与当前项目内的磁盘技能；内嵌/安装目录技能拒绝（后者随程序分发，手动处理）。</summary>
        private static PreprocessResult SkillsUninstallCommand(string rest, string workbookPath)
        {
            if (string.IsNullOrWhiteSpace(rest))
                return new PreprocessResult { Handled = true, DisplayText =
                    "用法: /skills uninstall <名称>\n删除用户全局或当前项目内已安装的技能（内嵌技能不可卸载）。" };

            var nameMap = SkillResolver.BuildNameMap(workbookPath);
            if (!nameMap.TryGetValue(rest.Trim().ToLowerInvariant(), out var skill))
                return new PreprocessResult { Handled = true, DisplayText = $"Skill '{rest}' not found. Use /skills list to see available skills." };

            if (string.IsNullOrEmpty(skill.SourcePath))
                return new PreprocessResult { Handled = true, DisplayText = $"技能 '{skill.Name}' 无磁盘目录，无法卸载。" };
            if (skill.SourcePath.StartsWith("embedded:"))
                return new PreprocessResult { Handled = true, DisplayText = $"技能 '{skill.Name}' 是程序内嵌的，不可卸载。" };

            string dir;
            try { dir = Path.GetFullPath(skill.SourcePath); }
            catch (Exception ex) { return new PreprocessResult { Handled = true, DisplayText = $"路径无效: {ex.Message}" }; }

            // 只放行两个用户可管理根：全局根、当前项目树（项目 .claude/.agents 发现根都在其中）
            var allowed = new List<string> { SkillInstaller.GlobalRoot };
            var projectDir = PathHelper.NormalizeWorkbookPath(workbookPath);
            if (projectDir != null) allowed.Add(projectDir);
            var root = allowed.FirstOrDefault(r =>
                dir.StartsWith(Path.GetFullPath(r).TrimEnd('\\', '/') + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase));
            if (root == null || !Directory.Exists(dir))
                return new PreprocessResult { Handled = true, DisplayText =
                    $"技能 '{skill.Name}' 不在可卸载范围（{dir}）。\n安装目录(exe 同级)技能随程序分发，请手动删除该目录。" };

            SkillInstaller.Uninstall(dir);
            return new PreprocessResult { Handled = true, DisplayText = $"已卸载 {skill.Name}\n{dir}" };
        }

        private static PreprocessResult InitCommand(string workbookPath)
        {
            var dir = PathHelper.NormalizeWorkbookPath(workbookPath);
            if (dir == null)
                return new PreprocessResult { Handled = true, DisplayText = "Please save the workbook first. /init requires a saved file location." };

            var claudeMdPath = Path.Combine(dir, "CLAUDE.md");
            if (File.Exists(claudeMdPath))
                return new PreprocessResult { Handled = true, DisplayText = $"CLAUDE.md already exists at:\n{claudeMdPath}" };

            var template = "# Project Instructions\n\n"
                + "Describe your project context here. This file is automatically loaded when you open this workbook.\n\n"
                + "## Conventions\n\n"
                + "## Data Notes\n\n";
            File.WriteAllText(claudeMdPath, template, System.Text.Encoding.UTF8);

            SkillResolver.InvalidateCache();
            return new PreprocessResult { Handled = true, DisplayText = $"CLAUDE.md created at:\n{claudeMdPath}\n\nUse /reload to apply it to the current conversation." };
        }

        private static PreprocessResult ModelCommand(ModelConfig currentModel)
        {
            if (currentModel == null)
                return new PreprocessResult { Handled = true, DisplayText = "No model configured." };
            var text = $"## Current Model\n\n- **Model ID**: {currentModel.ModelId}\n"
                + $"- **Base URL**: {currentModel.BaseUrl}\n- **Context Window**: {currentModel.GetContextWindow(currentModel.ModelId)}\n"
                + $"- **Temperature**: {currentModel.Temperature}";
            return new PreprocessResult { Handled = true, DisplayText = text };
        }

        private static PreprocessResult ReloadCommand(string workbookPath)
        {
            SkillResolver.InvalidateCache();
            var skills = SkillResolver.Discover(workbookPath);
            return new PreprocessResult
            {
                Handled = true,
                DisplayText = $"Cache reloaded. Found {skills.Count} skill(s).\n\nNote: CLAUDE.md changes take effect in new conversations (loaded into system prompt at conversation start)."
            };
        }

        private static PreprocessResult MemoryCommand(string workbookPath)
        {
            var searchDir = PathHelper.NormalizeWorkbookPath(workbookPath);
            var found = new List<string>();

            if (searchDir != null)
            {
                var current = searchDir;
                int depth = 0;
                while (current != null && depth <= 10)
                {
                    CheckFile(found, Path.Combine(current, "CLAUDE.md"));
                    CheckFile(found, Path.Combine(current, "AGENTS.md"));
                    CheckFile(found, Path.Combine(current, ".claude", "CLAUDE.md"));
                    CheckFile(found, Path.Combine(current, ".claude", "memory.md"));
                    current = PathHelper.GetParentPath(current);
                    depth++;
                }
            }
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            // 2026-10-05 WinAgent 化：旧数据目录改为本应用数据目录。
            CheckFile(found, Path.Combine(appData, "WinAgent", "CLAUDE.md"));
            CheckFile(found, Path.Combine(appData, "WinAgent", "AGENTS.md"));
            CheckFile(found, Path.Combine(appData, "WinAgent", "memory.md"));

            if (found.Count == 0)
                return new PreprocessResult { Handled = true, DisplayText = "No instruction files found." };

            var text = "## Loaded Instruction Files\n\n";
            foreach (var f in found)
                text += $"- {f}\n";
            text += "\nThese files are injected into the system prompt at conversation start.";
            return new PreprocessResult { Handled = true, DisplayText = text };
        }

        private static void CheckFile(List<string> found, string path)
        {
            if (File.Exists(path))
            {
                try
                {
                    var info = new FileInfo(path);
                    found.Add($"{path} ({info.Length} bytes, {info.LastWriteTime:yyyy-MM-dd})");
                }
                catch { found.Add(path); }
            }
        }

        private static string ExtractFirstWord(string input)
        {
            var idx = input.IndexOf(' ');
            return idx > 0 ? input.Substring(0, idx) : input;
        }

        private static bool LooksLikeSkillName(string word)
        {
            if (word.Length < 2) return false;
            foreach (var c in word)
                if (!char.IsLetterOrDigit(c) && c != '-' && c != '_') return false;
            if (word.All(char.IsDigit)) return false;
            return true;
        }
    }
}

using System;
using System.IO;
using System.Linq;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;

namespace WinAgent.Core.Tools
{
    public static class SkillTools
    {
        /// <summary>读取指定 skill 的完整正文，或其 references 下的参考文档。只读工具，不触碰宿主 UI。
        /// 模型在 system prompt 的 "Available Skills" 列表中看到 skill 后，按需调用本工具读取正文。
        /// skill 正文里若提到 references/xxx.md（如踩坑总结、API 速查），用 reference_name 参数读取。
        /// 技能发现根 = 会话范围键（本宿主 = 激活项目目录），经 ToolExecutionContext.SessionScopeKey 注入。</summary>
        [AgentTool("read_skill_text",
            "Read the full instructions of a skill by name, or one of its reference docs. " +
            "Use this when you see a skill in the Available Skills list that matches the user's task. " +
            "Without reference_name: returns the skill's complete body + a list of readable reference docs. " +
            "With reference_name (e.g. 'js-patterns'): returns that reference doc's full content. " +
            "Only call this for skills relevant to the current task.")]
        public static string ReadSkillText(
            [AgentParam(Description = "The skill name to read, e.g. 'win-health-check' or 'composer-guide'")] string skill_name,
            [AgentParam(Description = "Optional reference doc name (without .md), e.g. 'js-patterns'. Omit to read the skill body.")] string reference_name = null)
        {
            try
            {
                // 技能发现根 = 会话范围键（本宿主 = 激活项目目录；null/测试 = 只发现内置/全局 skill）
                string workbookPath = ToolExecutionContext.SessionScopeKey;

                var nameMap = SkillResolver.BuildNameMap(workbookPath);
                if (!nameMap.TryGetValue(skill_name.ToLowerInvariant(), out var skill))
                    return SafeJson.Serialize(new { error = $"Skill '{skill_name}' not found. Use /skills list to see available skills." });

                // ── 读取 references/ 下的参考文档 ──
                // 磁盘 skill: references 目录 = skill 目录下的 references 子目录（SourcePath = SKILL.md 所在目录）。
                // 嵌入式 skill: SourcePath = "embedded:<prefix><skill>"，按资源名约定拼出
                //   <prefix><skill>.references.<refname>.md，从程序集取流读取。
                if (!string.IsNullOrEmpty(reference_name))
                {
                    string safeName = Path.GetFileName(reference_name); // 防路径穿越
                    bool isEmbedded = !string.IsNullOrEmpty(skill.SourcePath) && skill.SourcePath.StartsWith("embedded:");

                    if (isEmbedded)
                    {
                        // 嵌入式 skill：先校验 refname 是否在 manifest 声明的 ReferenceNames 内
                        if (!skill.ReferenceNames.Contains(safeName, StringComparer.OrdinalIgnoreCase))
                        {
                            return SafeJson.Serialize(new
                            {
                                error = $"Reference '{reference_name}' not found in skill '{skill_name}'.",
                                available = skill.ReferenceNames.ToArray()
                            });
                        }
                        // 拼资源名：<prefix><skill>.references.<refname>.md
                        // SourcePath 形如 "embedded:WinAgent.Core.Resources.skills.win-health-check"
                        string resName = skill.SourcePath.Substring("embedded:".Length)
                            + ".references." + safeName + ".md";
                        try
                        {
                            var assembly = typeof(SkillResolver).Assembly;
                            using (var stream = assembly.GetManifestResourceStream(resName))
                            {
                                if (stream == null)
                                    return SafeJson.Serialize(new
                                    {
                                        // 不回显 resName（含程序集资源前缀，会暴露客户端身份）
                                        error = $"Embedded reference missing for skill '{skill_name}'.",
                                        available = skill.ReferenceNames.ToArray()
                                    });
                                using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8))
                                {
                                    string refBody = reader.ReadToEnd();
                                    return SafeJson.Serialize(new
                                    {
                                        name = skill.Name,
                                        reference_name = safeName,
                                        body = refBody
                                    });
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            return SafeJson.Serialize(new { error = $"Failed to read embedded reference: {ex.Message}" });
                        }
                    }

                    // 磁盘 skill 分支
                    string refDir = Path.Combine(skill.SourcePath, "references");
                    string refFile = Path.Combine(refDir, safeName + ".md");

                    if (!File.Exists(refFile))
                    {
                        // 列出实际可用的 reference，帮模型纠正名称
                        var available = ListReferenceDocs(refDir);
                        return SafeJson.Serialize(new
                        {
                            error = $"Reference '{reference_name}' not found in skill '{skill_name}'.",
                            available = available
                        });
                    }

                    string diskRefBody = File.ReadAllText(refFile, System.Text.Encoding.UTF8);
                    return SafeJson.Serialize(new
                    {
                        name = skill.Name,
                        reference_name = safeName,
                        body = diskRefBody
                    });
                }

                // ── 读取 skill 正文，附带可读的 reference 列表 ──
                // 磁盘 skill 扫描 SourcePath/references/ 目录；嵌入式 skill 用 manifest 里记录的 ReferenceNames。
                string[] references;
                if (!string.IsNullOrEmpty(skill.SourcePath) && skill.SourcePath.StartsWith("embedded:"))
                    references = skill.ReferenceNames.OrderBy(n => n).ToArray();
                else
                    references = ListReferenceDocs(
                        !string.IsNullOrEmpty(skill.SourcePath)
                            ? Path.Combine(skill.SourcePath, "references") : null);

                return SafeJson.Serialize(new
                {
                    name = skill.Name,
                    description = skill.Description,
                    body = skill.Body,
                    references = references
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error($"read_skill_text FAILED: {ex.Message}");
                return SafeJson.Serialize(new { error = ex.Message });
            }
        }

        /// <summary>列出 references 目录下的 .md 文件名（不含扩展名），无目录时返回空数组。</summary>
        private static string[] ListReferenceDocs(string refDir)
        {
            if (string.IsNullOrEmpty(refDir) || !Directory.Exists(refDir))
                return Array.Empty<string>();
            try
            {
                return Directory.GetFiles(refDir, "*.md")
                    .Select(f => Path.GetFileNameWithoutExtension(f))
                    .OrderBy(n => n)
                    .ToArray();
            }
            catch { return Array.Empty<string>(); }
        }

        /// <summary>从 GetActiveWorkbook 的 JSON 结果中解析 path 字段（与 SystemPromptBuilder.ExtractValue 同样的简单解析）。</summary>
        private static string ExtractPath(string json)
        {
            var pattern = "\"path\":\"";
            var idx = json.IndexOf(pattern);
            if (idx < 0) return null;
            var start = idx + pattern.Length;
            var end = json.IndexOf("\"", start);
            return end < 0 ? null : json.Substring(start, end - start);
        }
    }
}

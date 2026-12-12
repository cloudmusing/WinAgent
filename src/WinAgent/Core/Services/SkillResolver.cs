using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using WinAgent.Core.Agent;

namespace WinAgent.Core.Services
{
    public static class SkillResolver
    {
        private const int MaxTraversalDepth = 10;
        private const int MaxSkillBodyLength = 8000;

        // 嵌入式内置 skill 的资源名前缀；Distance 设为 int.MaxValue,作为最低优先级 fallback。
        // P1-2 修复:旧值 int.MaxValue - 1 < 全局 int.MaxValue,OrderBy(Distance).First() 取小者 → 内置赢,
        // 与注释「用户全局同名 skill 可覆盖内置」相反。现内置 MaxValue(最大),全局/安装目录均小于它,内置才真最低。
        // 资源命名约定（MSBuild 把目录分隔符替换成 .）：
        //   SKILL.md      → WinAgent.Core.Resources.skills.<skill>.SKILL.md
        //   reference 文档 → WinAgent.Core.Resources.skills.<skill>.references.<refname>.md
        // refname 不含点号（用连字符分隔），便于第二遍扫描用 ".references." token 反解。
        private static readonly string EmbeddedResourcePrefix = typeof(SkillResolver).Assembly.GetName().Name + ".Resources.skills.";
        private const string EmbeddedSkillSuffix = ".SKILL.md";
        private const string EmbeddedReferenceToken = ".references.";
        private const string EmbeddedReferenceSuffix = ".md";
        // 优先级（Distance 越小越优先，同名去重取小者）：项目内向上遍历(0..MaxTraversalDepth) >
        // 用户全局(GlobalDistance) > 安装目录(InstallDistance) > 内嵌(EmbeddedDistance)。
        // 对齐 ZCode 口径：用户显式装进 %AppData% 的全局技能，压过随程序目录分发的安装目录技能包。
        public const int EmbeddedDistance = int.MaxValue;
        public const int GlobalDistance = int.MaxValue - 2;
        public const int InstallDistance = int.MaxValue - 1;

        // P2-15:去掉单槽 _cacheKey(双工作簿交替时互相驱逐),改用 dict key;
        // 加锁防并发竞态(Dictionary 读改写非线程安全)。
        private static readonly object _cacheLock = new object();
        private static Dictionary<string, List<SkillManifest>> _cache
            = new Dictionary<string, List<SkillManifest>>();

        // ── 内置能力组门控钩子（2026-11-06 系统维护插件化）──────────────────────────
        // Core 中性钩子：宿主启动时注入（Program.InitCommon → BuiltinPluginCatalog.IsSkillHidden），
        // 默认 null＝零过滤。仅对**安装目录源**（InstallDistance）生效——用户全局/项目内同名技能是
        // 用户显式安装的，不随内置组开关隐藏。
        public static Func<string, bool> BuiltinSkillHidden;

        /// <summary>门控纪元：内置组启停翻转时递增（BuiltinPluginCatalog.SetEnabled）——参与缓存
        /// key 使旧纪元缓存条目自然失效（win-* 显隐即刻生效，无需清缓存 API）。</summary>
        public static int CacheEpoch;

        public static List<SkillManifest> Discover(string workbookPath)
            => Discover(workbookPath, includeGlobal: true);

        /// <summary>
        /// 测试隔离入口：可跳过机器级技能根（%AppData%\WinAgent\skills 用户全局 + exe 同级安装目录），
        /// 或用 globalDirOverride 注入临时全局目录夹具（2026-10-06 ZCode 多源口径对齐——
        /// 全局发现/同名遮蔽断言不碰真实 %AppData%）。
        /// </summary>
        internal static List<SkillManifest> Discover(string workbookPath, bool includeGlobal, string globalDirOverride = null)
        {
            string searchDir = PathHelper.NormalizeWorkbookPath(workbookPath);
            string key = (searchDir ?? "__global__") + (includeGlobal ? "|g" : "|nog")
                       + (globalDirOverride != null ? "|o" + globalDirOverride.ToLowerInvariant() : "")
                       + "|e" + CacheEpoch;   // 门控纪元（见上）：启停翻转后旧缓存条目整体让位
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(key, out var cached))
                    return cached;
            }

            var skills = new List<SkillManifest>();

            if (searchDir != null)
            {
                int distance = 0;
                var current = searchDir;
                while (current != null && distance <= MaxTraversalDepth)
                {
                    // 同级先扫 .claude\skills 再扫 .agents\skills（对齐 ZCode：.zcode 先于 .agents）。
                    // 同名去重按 Distance 再按加入顺序（OrderBy 稳定排序），同级同名 .claude 副本胜出；
                    // 跨层级仍是更近一层（distance 更小）者胜。
                    foreach (var skillsDir in new[]
                    {
                        Path.Combine(current, ".claude", "skills"),
                        Path.Combine(current, ".agents", "skills")
                    })
                    {
                        if (Directory.Exists(skillsDir))
                            LoadSkillsFromDir(skillsDir, distance, skills);
                    }
                    current = PathHelper.GetParentPath(current);
                    distance++;
                }
            }

            if (includeGlobal)
            {
                // 安装目录技能（2026-10-06）：exe 同级 .claude\skills / .agents\skills——便携分发/调试
                // 构建场景，技能包随程序目录走。优先级低于用户全局（用户显式安装可覆盖随包自带）；
                // 同级先 .claude 后 .agents，与项目内遍历同序。
                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                foreach (var skillsDir in new[]
                {
                    Path.Combine(baseDir, ".claude", "skills"),
                    Path.Combine(baseDir, ".agents", "skills")
                })
                {
                    if (Directory.Exists(skillsDir))
                        LoadSkillsFromDir(skillsDir, InstallDistance, skills);
                }

                // 全局技能目录（2026-10-05 WinAgent 化：旧数据目录改为本应用数据目录，
                // 与 config.json/conversations.db 的隔离口径一致）。
                var globalDir = globalDirOverride ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "WinAgent", "skills");
                if (Directory.Exists(globalDir))
                    LoadSkillsFromDir(globalDir, GlobalDistance, skills);
            }

            // 从程序集嵌入资源加载内置 skill（最低优先级 fallback）
            LoadEmbeddedSkills(skills);

            // 内置能力组门控（2026-11-06）：停用组隐藏其随宿主分发的技能包（仅 install 源——
            // 用户自装同名技能不藏）。模型侧（系统提示词 ## Skills 列表/read_skill_text）与
            // 用户侧（/skills、技能芯片、输入面板选择器）同走 Discover——停用＝双隐藏。
            var hideSkill = BuiltinSkillHidden;
            if (hideSkill != null && skills.Count > 0)
                skills.RemoveAll(s => s.Distance == InstallDistance && hideSkill(s.Name));

            var deduped = skills.GroupBy(s => s.Name.ToLowerInvariant())
                .Select(g => g.OrderBy(s => s.Distance).First())
                .ToList();

            lock (_cacheLock)
            {
                _cache[key] = deduped;
            }
            return deduped;
        }

        public static Dictionary<string, SkillManifest> BuildNameMap(string workbookPath)
        {
            return Discover(workbookPath)
                .ToDictionary(s => s.Name.ToLowerInvariant(), s => s);
        }

        /// <summary>来源标签（2026-10-06 ZCode 多源口径对齐；OS 维护一期拆分）：项目目录链返回 null
        /// （不加标），用户全局 "global"、安装目录 "install"、内嵌 "builtin"。安装目录与全局同为
        /// 用户可写位置——拆标签防"厂商内置"权威洗白（便携部署下任何用户态进程可植入）。</summary>
        public static string SourceLabel(SkillManifest s)
        {
            if (s == null) return null;
            if (s.Distance == GlobalDistance) return "global";
            if (s.Distance == InstallDistance) return "install";
            if (s.Distance == EmbeddedDistance) return "builtin";
            return null;
        }

        public static void InvalidateCache()
        {
            lock (_cacheLock) { _cache.Clear(); }
        }

        private static void LoadSkillsFromDir(string dir, int distance, List<SkillManifest> result)
        {
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var skillFile = Path.Combine(sub, "SKILL.md");
                    if (File.Exists(skillFile))
                    {
                        try { result.Add(ParseSkillMd(skillFile, distance)); }
                        catch (Exception ex) { AppLogger.Warn($"Failed to parse {skillFile}: {ex.Message}"); }
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                AppLogger.Warn($"Cannot access skills dir {dir}: {ex.Message}");
            }
        }

        internal static SkillManifest ParseSkillMd(string filePath, int distance)
        {
            var content = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
            var fallbackName = Path.GetFileName(Path.GetDirectoryName(filePath));
            var manifest = ParseSkillContent(content, fallbackName, distance);
            manifest.SourcePath = Path.GetDirectoryName(filePath);
            return manifest;
        }

        /// <summary>解析 SKILL.md 文本内容（frontmatter + 正文），供磁盘式与嵌入式共用。</summary>
        /// <param name="content">SKILL.md 的原始文本。</param>
        /// <param name="fallbackName">frontmatter 缺 name 时用的回退名。</param>
        /// <param name="distance">来源距离（越小越优先）。</param>
        /// <remarks>注意：返回的 SourcePath 为 null，由调用方按来源自行设置。</remarks>
        internal static SkillManifest ParseSkillContent(string content, string fallbackName, int distance)
        {
            string name = null, description = null, descriptionZh = null, descriptionEn = null, body = content;

            if (content.StartsWith("---"))
            {
                var endIdx = content.IndexOf("\n---", 3, StringComparison.Ordinal);
                if (endIdx > 0)
                {
                    var frontmatter = content.Substring(3, endIdx - 3);
                    body = content.Substring(endIdx + 4).TrimStart('\n', '\r');
                    foreach (var line in frontmatter.Split('\n'))
                    {
                        var colonIdx = line.IndexOf(':');
                        if (colonIdx < 0) continue;
                        var key = line.Substring(0, colonIdx).Trim();
                        var val = line.Substring(colonIdx + 1).Trim().Trim('"', '\'');
                        if (key == "name") name = val;
                        else if (key == "description") description = val;
                        else if (key == "description-zh") descriptionZh = val;
                        else if (key == "description-en") descriptionEn = val;
                    }
                }
            }

            if (body.Length > MaxSkillBodyLength)
                body = body.Substring(0, MaxSkillBodyLength) + "\n\n[Skill content truncated]";

            return new SkillManifest
            {
                Name = name ?? fallbackName,
                Description = description ?? "",
                DescriptionZh = descriptionZh,
                DescriptionEn = descriptionEn,
                Body = body,
                Distance = distance
            };
        }

        /// <summary>UI 渲染用本地化描述：culture 以 zh 开头 → DescriptionZh 回退 Description；
        /// 其余 → DescriptionEn 回退 Description。系统提示词/LLM 路由不用此方法（恒用基础 Description）。</summary>
        public static string LocalizedDescription(SkillManifest s, string culture)
        {
            if (s == null) return "";
            if (culture != null && culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrEmpty(s.DescriptionZh) ? (s.Description ?? "") : s.DescriptionZh;
            return string.IsNullOrEmpty(s.DescriptionEn) ? (s.Description ?? "") : s.DescriptionEn;
        }

        /// <summary>从程序集嵌入资源加载内置 skill（最低优先级 fallback）。
        /// 双段扫描：第一遍加载 .SKILL.md 建立各 skill 的 manifest；
        /// 第二遍识别 .references.&lt;refname&gt;.md 把 refname 挂到对应 manifest 的 ReferenceNames。
        /// 约定 refname 不含点号（文件名用连字符分隔），避免反解歧义。</summary>
        private static void LoadEmbeddedSkills(List<SkillManifest> result)
        {
            try
            {
                var assembly = typeof(SkillResolver).Assembly;
                var resourceNames = assembly.GetManifestResourceNames();

                // 第一遍：识别 SKILL.md，建立 manifest。SourcePath 编码为 "embedded:<prefix><skill>"（不含后缀），
                // 后续 SkillTools 拼 references 资源名只需追加 ".references.<refname>.md"。
                for (int i = 0; i < resourceNames.Length; i++)
                {
                    var resourceName = resourceNames[i];
                    if (!resourceName.StartsWith(EmbeddedResourcePrefix, StringComparison.Ordinal) ||
                        !resourceName.EndsWith(EmbeddedSkillSuffix, StringComparison.Ordinal))
                        continue;

                    try
                    {
                        using (var stream = assembly.GetManifestResourceStream(resourceName))
                        {
                            if (stream == null) continue;
                            using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8))
                            {
                                var content = reader.ReadToEnd();
                                // 从资源名反解 skill 名：去掉前缀和 ".SKILL.md" 后缀
                                var nameLen = resourceName.Length - EmbeddedResourcePrefix.Length - EmbeddedSkillSuffix.Length;
                                var fallbackName = nameLen > 0
                                    ? resourceName.Substring(EmbeddedResourcePrefix.Length, nameLen)
                                    : "unknown";
                                var manifest = ParseSkillContent(content, fallbackName, EmbeddedDistance);
                                // SourcePath 去掉 ".SKILL.md" 后缀，只留资源命名空间根 "embedded:<prefix><skill>"。
                                // 这样 SkillTools 拼 references 资源名时直接 append ".references.<refname>.md"。
                                manifest.SourcePath = "embedded:" + resourceName.Substring(0, nameLen > 0
                                    ? resourceName.Length - EmbeddedSkillSuffix.Length
                                    : resourceName.Length);
                                result.Add(manifest);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"Failed to load embedded skill '{resourceName}': {ex.Message}");
                    }
                }

                // 第二遍：识别 references.<refname>.md 资源，挂到对应 skill 的 ReferenceNames。
                // 资源名形如 <prefix><skill>.references.<refname>.md，其中 refname 不含点号。
                for (int i = 0; i < resourceNames.Length; i++)
                {
                    var resourceName = resourceNames[i];
                    if (!resourceName.StartsWith(EmbeddedResourcePrefix, StringComparison.Ordinal) ||
                        !resourceName.EndsWith(EmbeddedReferenceSuffix, StringComparison.Ordinal) ||
                        resourceName.EndsWith(EmbeddedSkillSuffix, StringComparison.Ordinal))
                        continue; // 跳过非 .md 资源与已处理的 SKILL.md

                    var tokenIdx = resourceName.IndexOf(EmbeddedReferenceToken, EmbeddedResourcePrefix.Length, StringComparison.Ordinal);
                    if (tokenIdx < 0) continue; // 不是 references 资源

                    // 切出 skill 名（prefix 之后到 token 之前）和 refname（token 之后到 .md 之前）
                    // 注意：MSBuild 嵌入资源把目录路径里的连字符替换成下划线
                    //（如目录 app-tool → 资源名段 app_tool），但文件名部分保留连字符。
                    // 因此这里切出的 skillName 含下划线，不能直接与 manifest.Name（frontmatter 原样）匹配，
                    // 必须按 SourcePath（同样从资源名派生，含下划线）匹配。
                    var skillName = resourceName.Substring(
                        EmbeddedResourcePrefix.Length,
                        tokenIdx - EmbeddedResourcePrefix.Length);
                    var refStart = tokenIdx + EmbeddedReferenceToken.Length;
                    var refName = resourceName.Substring(refStart,
                        resourceName.Length - refStart - EmbeddedReferenceSuffix.Length);
                    if (string.IsNullOrEmpty(skillName) || string.IsNullOrEmpty(refName)) continue;

                    // refname 来自文件名，保留原字符；不允许含点号（约定：用连字符），防歧义
                    if (refName.IndexOf('.') >= 0)
                    {
                        AppLogger.Warn($"Embedded reference '{resourceName}' has dots in refname, skipped");
                        continue;
                    }

                    // 按 SourcePath 匹配：第一遍 SourcePath = "embedded:" + <prefix><skill段>，
                    // 这里构造同样的键去查找，两端都从资源名派生，连字符→下划线规则一致。
                    var embeddedKey = "embedded:" + EmbeddedResourcePrefix + skillName;
                    var manifest = result.FirstOrDefault(s =>
                        s.Distance == EmbeddedDistance &&
                        string.Equals(s.SourcePath, embeddedKey, StringComparison.OrdinalIgnoreCase));
                    if (manifest != null)
                        manifest.ReferenceNames.Add(refName);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"LoadEmbeddedSkills failed: {ex.Message}");
            }
        }
    }
}

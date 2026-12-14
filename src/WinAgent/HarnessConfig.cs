using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using WinAgent.Core.Configuration;

namespace WinAgent
{
    /// <summary>
    /// harness 配置：%AppData%\WinAgent\config.json。
    /// Agent 段直接复用 Core 的 AgentConfig（模型表/开关全套语义不变）；
    /// WorkingDir 是 harness 特有项（代码 agent 的工作目录，同时是会话分组键）。
    /// </summary>
    public class HarnessConfig
    {
        public AgentConfig Agent { get; set; } = new AgentConfig();
        public string WorkingDir { get; set; }
        /// <summary>项目（目录）列表：会话按目录组织，侧栏项目组的来源之一（另一来源是会话库里的分组）。</summary>
        public List<string> Projects { get; set; } = new List<string>();
        /// <summary>当前激活项目：新会话/工具工作目录/会话分组键。</summary>
        public string ActiveProject { get; set; }
        public bool DarkTheme { get; set; } = false;

        /// <summary>MCP server 列表（P3 v1.0 仅配置文件；null/缺省容错）。类型在
        /// Services/Mcp/McpRegistry.cs（WinAgent.Services.Mcp 命名空间）。</summary>
        public List<WinAgent.Services.Mcp.McpServerConfig> McpServers { get; set; }

        // ── 侧栏视图选项（dsh ui-workspace 的持久化 store 同构） ──
        /// <summary>分组方式：workspace（按工作区，默认）| flat（单列表）。</summary>
        public string SidebarGroupBy { get; set; }
        /// <summary>排序方式：updated（最近更新，默认）| manual（手动排序 = 冻结切换时的位置）。</summary>
        public string SidebarOrderBy { get; set; }
        /// <summary>「手动排序」冻结的每工作区会话顺序（目录 → 会话 id 列表）。</summary>
        public Dictionary<string, List<long>> SidebarSessionOrder { get; set; }
        /// <summary>侧栏已移除的工作区（行内 ×）：Projects 登记与库分组补足都被它压住不显示；
        /// 会话记录本身保留在库里，重新「添加工作区」该目录即恢复显示。</summary>
        public List<string> SidebarHiddenProjects { get; set; }

        // ── 栏位布局记忆（2026-11-04 用户需求：分栏模式与各模式的栏宽比例跨启动保留）──
        /// <summary>上次退出时的栏位组合："左/中/右" 三连 1/0（"111"=三栏全开、"110"=左+中、
        /// "011"=中+右、"010"=仅中、"001"=仅右）。null=旧配置，按默认三栏启动。</summary>
        public string LayoutMode { get; set; }
        /// <summary>各栏位组合各记一套栏宽比例（键=LayoutMode；切换组合时各回各的，
        /// 不继承别的组合调过的宽）。</summary>
        public Dictionary<string, LayoutWidthMemory> LayoutWidths { get; set; }

        /// <summary>单个栏位组合的宽度记忆：都是占当前可用宽的比例，窗口尺寸变了也照比例还原。</summary>
        public sealed class LayoutWidthMemory
        {
            /// <summary>侧栏宽/窗口宽（null=该组合没调过，用默认 280）。</summary>
            public double? SidebarRatio { get; set; }
            /// <summary>文档栏宽/主区槽宽（null=该组合没调过，用 42% 公式宽）。</summary>
            public double? DocRatio { get; set; }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public string ConfigPath { get; private set; }

        public static HarnessConfig Load()
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent");
            return Load(Path.Combine(dir, "config.json"));
        }

        /// <summary>指定路径加载（--selftest T5 的注缝；与 Load() 同一套默认值补齐逻辑）。</summary>
        internal static HarnessConfig Load(string path)
        {
            HarnessConfig cfg = null;
            try
            {
                if (File.Exists(path))
                    cfg = JsonSerializer.Deserialize<HarnessConfig>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                System.Console.Error.WriteLine("config.json 解析失败，使用默认配置: " + ex.Message);
            }
            if (cfg == null) cfg = new HarnessConfig();
            cfg.ConfigPath = path;
            cfg.ApplyDefaults(fresh: !File.Exists(path));
            return cfg;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
                File.WriteAllText(ConfigPath,
                    JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                WinAgent.Core.Services.AppLogger.Error($"[HarnessConfig] 保存失败: {ex.Message}");
            }
        }

        /// <summary>首启补 harness 口径的开关与目录迁移（模型列表留空，见 ApplyDefaults）；已有配置只补缺。</summary>
        private void ApplyDefaults(bool fresh)
        {
            bool changed = fresh;

            if (string.IsNullOrWhiteSpace(WorkingDir))
            {
                WorkingDir = Environment.CurrentDirectory;
                changed = true;
            }
            if (Agent == null) { Agent = new AgentConfig(); changed = true; }

            // 发布版默认禁用 sql 插件（2026-12-12 定稿）：外装插件「无记录 = disabled」，
            // 这里显式落一条，保证首启状态在配置里可见、不被将来的默认口径变化影响；
            // 用户手动启用后记录为 enabled，本处不覆盖。
            if (Agent.Plugins == null)
            {
                Agent.Plugins = new Dictionary<string, Core.Plugins.PluginStateRecord>();
                changed = true;
            }
            if (!Agent.Plugins.ContainsKey("sql"))
            {
                Agent.Plugins["sql"] = new Core.Plugins.PluginStateRecord
                {
                    State = Core.Plugins.PluginStates.Disabled
                };
                changed = true;
            }

            // 项目化：老配置只有 WorkingDir 时迁移为首个项目并激活
            if (Projects == null) { Projects = new List<string>(); changed = true; }
            if (!string.IsNullOrWhiteSpace(WorkingDir) && !Projects.Contains(WorkingDir))
            {
                Projects.Insert(0, WorkingDir);
                changed = true;
            }
            if (SidebarHiddenProjects == null) { SidebarHiddenProjects = new List<string>(); changed = true; }
            if (string.IsNullOrWhiteSpace(ActiveProject)
                || !Directory.Exists(ActiveProject)
                || !Projects.Contains(ActiveProject))
            {
                ActiveProject = Projects.FirstOrDefault(Directory.Exists) ?? WorkingDir;
                changed = true;
            }

            // 2026-10-06 定稿：首启模型列表为空——不带任何预置条目（模型/ApiKey 经
            // ⚙ 设置 → 模型 自行添加；开发机存量配置不随发行版带走）。仅保留 null 容错。
            if (Agent.Models == null)
            {
                Agent.Models = new Dictionary<string, ModelConfig>();
                changed = true;
            }

            // ActiveModelId 只在已有条目时回落指向首个；空表保持空（ResolveActiveModel
            // 返回 null，发送门槛与模型菜单/模型胶囊都有空态口径）。
            if (string.IsNullOrWhiteSpace(Agent.ActiveModelId) && Agent.Models.Count > 0)
            {
                foreach (var kv in Agent.Models) { Agent.ActiveModelId = kv.Key; break; }
                changed = true;
            }

            // 首启 harness 口径：不脱敏（要原样读写本机代码）。
            // 权限模式（2026-10-02）：WinAgent 统一走模式层——旧配置/首启一律补齐 workspace-write
            // （只读放行、写与危险弹审批）；null 兼容路径只留给 WinAgent 宿主。
            if (string.IsNullOrEmpty(Agent.PermissionMode))
            {
                Agent.PermissionMode = "workspace-write";
                changed = true;
            }
            if (Agent.Permissions == null) { Agent.Permissions = new PermissionConfig(); changed = true; }
            if (Agent.Permissions.RememberPatterns == null)
            {
                Agent.Permissions.RememberPatterns = new List<string>();
                changed = true;
            }
            if (fresh)
            {
                Agent.PrivacyLevel = "full";
                Agent.EnableWriteOperations = true;
                Agent.EnableDestructiveOperations = false;
                Agent.WebSearchEnabled = true;
            }

            if (changed) Save();
        }

        /// <summary>会话内净化（2026-10-06 客户机配置携带教训）：内存里剔除不存在的项目路径，
        /// 不落盘——移动盘/网络盘暂时掉线不应被永久删出配置；持久化清理只搭车用户显式保存
        /// （Save 由显式动作触发，此处绝不自动调用）。ActiveProject 落在死路径上时重选首个存活项。</summary>
        public void DropMissingProjectsForSession()
        {
            if (Projects == null) return;
            List<string> dead = null;
            foreach (var p in Projects)
            {
                if (!Directory.Exists(p)) (dead ??= new List<string>()).Add(p);
            }
            if (dead == null) return;
            foreach (var p in dead)
            {
                Projects.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
                WinAgent.Core.Services.AppLogger.Warn(
                    $"[HarnessConfig] 项目路径不存在，本次会话不显示（配置文件保留）: {p}");
            }
            if (!string.IsNullOrWhiteSpace(ActiveProject)
                && dead.Contains(ActiveProject))
            {
                ActiveProject = Projects.FirstOrDefault() ?? WorkingDir;
            }
        }

        /// <summary>当前激活模型（ActiveModelId 失效时回落首个可用条目；全空返回 null）。</summary>
        public ModelConfig ResolveActiveModel()
        {
            if (Agent?.Models != null)
            {
                if (!string.IsNullOrEmpty(Agent.ActiveModelId)
                    && Agent.Models.TryGetValue(Agent.ActiveModelId, out var m) && m != null)
                    return m;
                foreach (var kv in Agent.Models)
                    if (kv.Value != null && kv.Value.Enabled)
                        return kv.Value;
            }
            return null;
        }
    }
}

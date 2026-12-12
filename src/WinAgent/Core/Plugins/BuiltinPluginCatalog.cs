using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent.Core.Plugins
{
    /// <summary>
    /// 内置能力组描述符（2026-11-06 系统维护插件化）：宿主静态编译的能力域（工具+技能+提示词句）
    /// 以「内置插件」形态暴露启停开关——代码留宿主（SystemDomain 权限语义/headless --allow-system
    /// 开口零变化），状态走与外装插件同一份 AgentConfig.Plugins 存储，停用后下一轮请求即从
    /// 工具表（HarnessToolSet.Build 过滤）/技能列表（SkillResolver 过滤）/系统提示词（os_* 策略句）
    /// 中消失；派发层另有停用门（AgentLoop 权限卡之前）拦历史记忆调用。
    /// </summary>
    public sealed class BuiltinPluginDescriptor
    {
        public string Id { get; }
        /// <summary>显示名 Lang.T 键（UI 层解析；与外装插件 Manifest.Name 平行）。</summary>
        public string NameKey { get; }
        public string DescriptionKey { get; }
        /// <summary>config 无记录时的默认态。内置组默认启用（与外装插件「无记录=disabled」相反：
        /// 内置能力随版本分发即开，老用户升级零行为变化；用户显式关一次即落盘持久化）。</summary>
        public bool DefaultEnabled { get; }
        /// <summary>门控工具名集合（反射宿主工具类 [AgentTool] 派生——新增 os_* 工具自动入册，防名单写死漏挂）。</summary>
        public IReadOnlyCollection<string> ToolNames { get; }
        /// <summary>门控技能名精确白名单（不用 win- 前缀通配——防误藏用户自放进安装目录的同前缀技能）。</summary>
        public IReadOnlyCollection<string> SkillNames { get; }

        /// <summary>volatile 三态缓存：0=未读，1=启用，2=停用（bool? 不允许 volatile——CS0677）。
        /// 热路径读（AgentLoop 每工具调用/HarnessToolSet 每轮装配）命中即返回，不碰
        /// Config.Agent.Plugins 普通 Dictionary（与写入并发不安全）。</summary>
        private volatile int _cachedEnabled;

        internal BuiltinPluginDescriptor(string id, string nameKey, string descriptionKey,
            bool defaultEnabled, IReadOnlyCollection<string> toolNames, IReadOnlyCollection<string> skillNames)
        {
            Id = id; NameKey = nameKey; DescriptionKey = descriptionKey;
            DefaultEnabled = defaultEnabled; ToolNames = toolNames; SkillNames = skillNames;
        }

        /// <summary>热路径读（见 _cachedEnabled 注释）。未缓存时读状态源一次并回填（竞态下
        /// 多线程同时回填同值，无害）。</summary>
        internal bool IsEnabled(IPluginStateStore store)
        {
            var cached = _cachedEnabled;
            if (cached != 0) return cached == 1;
            bool enabled = ReadEnabled(store);
            _cachedEnabled = enabled ? 1 : 2;
            return enabled;
        }

        private bool ReadEnabled(IPluginStateStore store)
        {
            try
            {
                var rec = store?.Get(Id);
                // 仅显式 disabled 视为停用（pending-confirm 等非标准态保持启用——内置组无凭据面）
                return !(rec != null && string.Equals(rec.State, PluginStates.Disabled, StringComparison.Ordinal));
            }
            catch { return DefaultEnabled; }
        }

        internal void InvalidateCache() { _cachedEnabled = 0; }
        internal void SetCached(bool v) { _cachedEnabled = v ? 1 : 2; }
    }

    /// <summary>
    /// 内置能力组目录＋启停门控（2026-11-06 系统维护插件化）。
    /// 语义总览：
    /// ① 状态落 AgentConfig.Plugins[&lt;id&gt;]（config.json，PluginStateRecord 同形——id 前向兼容
    ///    日后真插件搬迁：同一记录可直接被外装插件继承）；
    /// ② 写入经 ConfigStore.MutateQuiet（不触发 Saved→QueueApplyTheme 全量重刷）；
    /// ③ IsToolBlocked/IsSkillHidden 是 Core 钩子（ToolDispatcher.BuiltinToolGate/
    ///    SkillResolver.BuiltinSkillHidden）的实现目标——Core 层不直接依赖本类，由 Program 启动接线；
    /// ④ 变更通知 StateChanged（右栏「插件」页签/设置页订阅刷新）＋ SkillResolver.CacheEpoch
    ///    递增（技能发现缓存失效）。
    /// </summary>
    public static class BuiltinPluginCatalog
    {
        /// <summary>系统维护组：OsTools 15 只（11 读 + 4 系统域写）＋ win-* 11 个技能＋提示词 os_* 策略句。</summary>
        public static readonly BuiltinPluginDescriptor OsMaintenance = new BuiltinPluginDescriptor(
            "os-maintenance",
            "builtinPlugins.osMaintenance.name",
            "builtinPlugins.osMaintenance.desc",
            defaultEnabled: true,
            toolNames: CollectToolNames(typeof(OsTools)),
            skillNames: new[]
            {
                // 与 WinAgent.csproj Resources\skills 拷贝清单一致（安装目录 .agents\skills 的 win-* 包）
                "win-health-check", "win-tls-roots-fix", "win-disk-space", "win-boot-triage",
                "win-event-triage", "win-junk-audit", "win-update-repair", "win-bsod-analysis",
                "win-power-sleep", "win-security-check", "win-network-repair",
            });

        public static readonly IReadOnlyList<BuiltinPluginDescriptor> All =
            new[] { OsMaintenance };

        /// <summary>外装插件目录名/清单 id 不得占用的保留 id（PluginLoader.ScanDirectory 拒载 reserved-id）。</summary>
        public static bool IsReservedId(string pluginId) =>
            All.Any(d => string.Equals(d.Id, pluginId, StringComparison.Ordinal));

        // ── 可注入状态源（测试隔离）：默认生产实现（config.json）──────────────────────
        private static IPluginStateStore _store = new ConfigPluginStateStore();

        /// <summary>测试注入内存源用（用例毕复位）；注入即失效全部缓存。</summary>
        internal static IPluginStateStore Store
        {
            get { return _store; }
            set
            {
                _store = value;
                foreach (var d in All) d.InvalidateCache();
            }
        }

        /// <summary>启停变更通知（参数=组 Id）。UI 订阅方自行 marshal 到 UI 线程。</summary>
        public static event Action<string> StateChanged;

        public static bool IsEnabled(BuiltinPluginDescriptor descriptor)
        {
            if (descriptor == null) return true;
            return descriptor.IsEnabled(_store);
        }

        /// <summary>Core 钩子实现：canonical 工具名是否被停用的内置组门控（AgentLoop 停用门/
        /// ToolDispatcher 兜底/未知工具引导清单过滤共用）。</summary>
        public static bool IsToolBlocked(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return false;
            foreach (var d in All)
            {
                if (d.IsEnabled(_store)) continue;
                if (d.ToolNames.Contains(toolName)) return true;
            }
            return false;
        }

        /// <summary>Core 钩子实现：技能名是否被停用的内置组隐藏（SkillResolver 仅对 install 源套用）。</summary>
        public static bool IsSkillHidden(string skillName)
        {
            if (string.IsNullOrEmpty(skillName)) return false;
            foreach (var d in All)
            {
                if (d.IsEnabled(_store)) continue;
                if (d.SkillNames.Contains(skillName)) return true;
            }
            return false;
        }

        /// <summary>切换启停（UI 开关调用）：落盘（保留记录内其余字段）＋失效缓存＋通知。
        /// 同值幂等（不落盘不发事件）。</summary>
        public static void SetEnabled(BuiltinPluginDescriptor descriptor, bool enabled)
        {
            if (descriptor == null) return;
            if (IsEnabled(descriptor) == enabled) return;

            try
            {
                var rec = _store.Get(descriptor.Id) ?? new PluginStateRecord();
                rec.State = enabled ? PluginStates.Enabled : PluginStates.Disabled;
                rec.DisabledReason = "";
                _store.Set(descriptor.Id, rec);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[BuiltinPluginCatalog] {descriptor.Id}: 状态落盘失败: {ex.Message}");
            }
            descriptor.SetCached(enabled);

            // 技能发现缓存失效（Discover 结果按 epoch 分桶——本组技能显隐即刻翻转）
            SkillResolver.CacheEpoch++;
            AppLogger.Info($"[BuiltinPluginCatalog] {descriptor.Id}: {(enabled ? "已启用" : "已停用")}");
            var h = StateChanged;
            if (h != null) { try { h(descriptor.Id); } catch (Exception ex) { AppLogger.Warn($"[BuiltinPluginCatalog] StateChanged 订阅方异常: {ex.Message}"); } }
        }

        /// <summary>反射宿主工具类的 [AgentTool] 静态方法收集工具名（ToolDispatcher 静态扫描的同源子集）。</summary>
        private static IReadOnlyCollection<string> CollectToolNames(Type hostToolsType)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in hostToolsType.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                var attr = m.GetCustomAttribute<AgentToolAttribute>();
                if (attr != null && !string.IsNullOrEmpty(attr.Name)) names.Add(attr.Name);
            }
            return names;
        }
    }
}

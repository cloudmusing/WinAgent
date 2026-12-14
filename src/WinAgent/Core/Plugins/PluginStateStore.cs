using System;
using System.Collections.Generic;
using System.Linq;
using WinAgent.Core.Services;

namespace WinAgent.Core.Plugins
{
    /// <summary>插件状态存取抽象（Phase 2 §4.3 存储模型）。测试用内存实现，生产走 config.json。</summary>
    public interface IPluginStateStore
    {
        PluginStateRecord Get(string pluginId);
        void Set(string pluginId, PluginStateRecord record);
        /// <summary>全量枚举（启动清理序需要遍历 removed 标记，Phase 2 §4.2）。</summary>
        IEnumerable<KeyValuePair<string, PluginStateRecord>> GetAll();
    }

    /// <summary>
    /// 生产实现：AgentConfig.Plugins（经 ConfigStore 落 %AppData%\WinAgent\config.json）。
    /// 宿主 GUI 进程里 Program.Config 总是先于插件加载就绪（Program.Main → PluginLoader.Instance.LoadAll）。
    /// 读-改-写合并由加载器侧完成（PersistState），Set 只做整记录替换 + 落盘。
    /// </summary>
    public sealed class ConfigPluginStateStore : IPluginStateStore
    {
        public PluginStateRecord Get(string pluginId)
        {
            var plugins = Program.Config?.Agent?.Plugins;
            if (plugins != null && plugins.TryGetValue(pluginId, out var rec)) return rec;
            return null;
        }

        public IEnumerable<KeyValuePair<string, PluginStateRecord>> GetAll() =>
            Program.Config?.Agent?.Plugins ?? Enumerable.Empty<KeyValuePair<string, PluginStateRecord>>();

        public void Set(string pluginId, PluginStateRecord record)
        {
            if (Program.Config?.Agent == null)
            {
                AppLogger.Warn($"[PluginLoader] 配置未就绪，插件状态未持久化: {pluginId}={record?.State}");
                return;
            }
            // 锁内读-改-写（ConfigStore.MutateQuiet）：防与设置 UI 保存并发丢更新（Phase 2 §2.2）；
            // 2026-11-06 改静默变体——插件状态是纯 Agent.Plugins 字典写，非外观配置，不触发
            // Saved→QueueApplyTheme 全量重刷（右栏「插件」页签切换开关每次都重刷界面不可接受）
            WinAgent.Configuration.ConfigStore.MutateQuiet(agent =>
            {
                if (agent.Plugins == null) agent.Plugins = new Dictionary<string, PluginStateRecord>();
                agent.Plugins[pluginId] = record;
            });
        }
    }

    /// <summary>测试/工具用内存实现。</summary>
    public sealed class InMemoryPluginStateStore : IPluginStateStore
    {
        private readonly Dictionary<string, PluginStateRecord> _map =
            new Dictionary<string, PluginStateRecord>(StringComparer.Ordinal);

        public PluginStateRecord Get(string pluginId) =>
            _map.TryGetValue(pluginId, out var rec) ? rec : null;

        public void Set(string pluginId, PluginStateRecord record) =>
            _map[pluginId] = record;

        public IEnumerable<KeyValuePair<string, PluginStateRecord>> GetAll() => _map;
    }
}

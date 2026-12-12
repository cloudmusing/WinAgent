using System;
using System.Collections.Generic;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Core.Plugins
{
    /// <summary>
    /// 插件持久化状态记录。存储模型 = Phase 2 §4.3（单一 state 字段派生 enabled，
    /// 消灭 enabled/state 双源矛盾）；Phase 1 先行落地同一形状。
    /// 存于 config.json 的 AgentConfig.Plugins（键 = 插件 Id）。
    /// </summary>
    public class PluginStateRecord
    {
        /// <summary>enabled|disabled|auto-disabled|pending-confirm（PluginStates 常量）。</summary>
        public string State { get; set; }
        /// <summary>禁用原因（auto-disabled = 最后一次异常摘要；手动禁用 = 空）。</summary>
        public string DisabledReason { get; set; }
        /// <summary>启用时确认过的 CredentialFiles 哈希；清单变化 → 不匹配 → 强制重新确认（蓝图 R1-2）。
        /// 自动禁用时清空（Phase 2 §4.2：重启用必须重新过权限确认）。</summary>
        public string ConfirmedCredsHash { get; set; }
        /// <summary>卸载时刻（UTC ticks；0=未卸载）。启动清理序据它与目录文件创建时间区分
        /// "待删旧目录"与"卸载后重装的新目录"（Phase 2 §4.2：重装同 id 清除标记）。</summary>
        public long UninstalledAtUtcTicks { get; set; }
    }

    /// <summary>state 字段取值（Phase 2 §4.3；Removed 为卸载标记，仅宿主内部流转）。</summary>
    public static class PluginStates
    {
        public const string Enabled = "enabled";
        public const string Disabled = "disabled";
        public const string AutoDisabled = "auto-disabled";
        public const string PendingConfirm = "pending-confirm";
        /// <summary>已卸载标记：停路由 + 记录卸载时间，重启后启动序最前清理目录（Phase 2 §4.2）。</summary>
        public const string Removed = "removed";
    }

    /// <summary>加载期发现状态（Installed 列表每一项）。</summary>
    public enum PluginLoadStatus
    {
        /// <summary>已激活，在插件链上。</summary>
        Activated,
        /// <summary>已安装未启用（默认态）——TryActivate 零调用，插件代码零执行（§9 安全模型锚点）。</summary>
        InstalledDisabled,
        /// <summary>启用过但清单 CredentialFiles 已变化，等待重新确认。</summary>
        PendingConfirm,
        /// <summary>拒载：bad-json / id-mismatch / contract-incompatible / invalid-credential-declaration /
        /// assembly-missing / load-failed / meai-major-mismatch / manifest-drift / no-entry-point /
        /// reserved-id（2026-11-06：占用内置能力组保留 id，如 os-maintenance）。</summary>
        Rejected
    }

    /// <summary>plugins/ 下发现的一个插件（无论是否激活）。</summary>
    public sealed class InstalledPluginInfo
    {
        /// <summary>插件 Id（plugin.json 可解析时以清单为准，否则为目录名）。</summary>
        public string Id { get; set; }
        /// <summary>安装目录（绝对路径）。</summary>
        public string Directory { get; set; }
        /// <summary>plugin.json 解析出的清单；JSON 坏时为 null。</summary>
        public PluginManifest Manifest { get; set; }
        /// <summary>插件程序集文件名（plugin.json assembly 字段，宿主品牌无关）。</summary>
        public string Assembly { get; set; }
        /// <summary>链内排序权重（plugin.json priority，默认 100；小者先）。</summary>
        public int Priority { get; set; }
        public PluginLoadStatus Status { get; set; }
        /// <summary>拒载/未激活原因码。</summary>
        public string Issue { get; set; }
        /// <summary>持久化 state 透传（enabled/disabled/auto-disabled/pending-confirm）。</summary>
        public string State { get; set; }
        /// <summary>激活成功时的运行时句柄（否则 null）。</summary>
        public PluginHandle Handle { get; set; }
    }

    /// <summary>
    /// 插件元方法故障（Guarded 包装抛出，蓝图 §5.3）。宿主调用方捕获降级，
    /// 绝不放任插件异常穿透 AgentLoop。10 分钟滑动窗内 3 次故障 → 宿主自动禁用该插件。
    /// </summary>
    public class PluginFaultException : Exception
    {
        public string PluginId { get; }
        /// <summary>故障发生的元方法名（Matches/CreateClient/GetModelCatalog）。</summary>
        public string Operation { get; }

        public PluginFaultException(string pluginId, string operation, Exception inner)
            : base($"[plugin:{pluginId}] {operation} 故障: {inner?.Message}", inner)
        {
            PluginId = pluginId;
            Operation = operation;
        }
    }

    /// <summary>
    /// 模型目录路由结果：Handle 非空 = 有插件认领该供应商；
    /// Catalog 为 null = 该插件不提供目录（宿主报"该插件不提供模型目录"，不回落通用 GET /models）。
    /// </summary>
    public sealed class PluginCatalogResult
    {
        public PluginHandle Handle { get; set; }
        public IReadOnlyList<PluginModelInfo> Catalog { get; set; }
    }
}

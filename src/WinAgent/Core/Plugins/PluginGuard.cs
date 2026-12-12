using System;

namespace WinAgent.Core.Plugins
{
    // ─────────────────────────────────────────────────────────────────────────────
    // Phase 2 护栏基建（蓝图 §7 工作量分解第 1 项）：时间与阈值注入。
    // 没有它，滑动窗/看门狗/超时用例在自动化里跑不了（真实 10 分钟窗口等不起）。
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 插件时间源。生产走系统时钟；单测注入虚拟时钟驱动 10 分钟滑动窗语义
    ///（Phase 2 §2.2：0/9/18 分钟三次故障不禁用 vs 窗口内 3 次禁用）。
    /// </summary>
    public interface IPluginClock
    {
        DateTime UtcNow { get; }
    }

    internal sealed class SystemPluginClock : IPluginClock
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    /// <summary>
    /// 插件时间源与护栏阈值的进程级访问点（house style：静态注入钩，参照 CodeTools.WorkingRoot）。
    /// 测试改写后必须在 finally 恢复，防串味。
    /// </summary>
    public static class PluginGuard
    {
        private static IPluginClock _clock = new SystemPluginClock();

        public static IPluginClock Clock => _clock;

        /// <summary>测试注入虚拟时钟（传 null 恢复系统时钟）。</summary>
        internal static void SetClockForTest(IPluginClock clock)
        {
            _clock = clock ?? new SystemPluginClock();
        }

        // ── 阈值（Phase 2 §2.1/§2.3；测试可临时改小）──
        // 元方法：Initialize/Matches/CreateClient 5s；GetModelCatalog 单列 15s
        //（在线型目录内部超时（如 8s）必须显著小于宿主预算——派生约束已写入契约注释）。
        public static int MetaTimeoutMs { get; set; } = 5000;
        public static int CatalogTimeoutMs { get; set; } = 15000;
        /// <summary>流式 chunk 间空闲看门狗（默认 120s，复用 StreamRobustness 语义；只看 chunk 间隙，
        /// 服务端 keepalive/SSE 注释也会喂狗，慢模型首 token 不误伤）。</summary>
        public static int StreamIdleWatchdogMs { get; set; } = 120000;
        /// <summary>凭据文件读取上限（字节；Phase 2 §3.2 超限抛 CredentialFileTooLargeException）。</summary>
        public static int CredentialFileMaxBytes { get; set; } = 64 * 1024;
    }

    /// <summary>插件客户端流式挂起（chunk 间隙超看门狗阈值）。计一次故障（Phase 2 §2.1）。</summary>
    public class PluginStalledException : Exception
    {
        public string PluginId { get; }
        public PluginStalledException(string pluginId)
            : base($"[plugin:{pluginId}] 流式空闲超过 {PluginGuard.StreamIdleWatchdogMs}ms（看门狗触发）")
        {
            PluginId = pluginId;
        }
    }

    /// <summary>插件元方法超时（Initialize/Matches/CreateClient 5s / GetModelCatalog 15s）。计一次故障；
    /// 迟到完成一律丢弃并记 late-completion 日志（Phase 2 §2.3）。</summary>
    public class PluginTimeoutException : Exception
    {
        public string PluginId { get; }
        public string Operation { get; }
        public PluginTimeoutException(string pluginId, string operation, int timeoutMs)
            : base($"[plugin:{pluginId}] {operation} 超过 {timeoutMs}ms 预算（元方法超时）")
        {
            PluginId = pluginId;
            Operation = operation;
        }
    }

    /// <summary>凭据文件超限（默认 64KB）。显式抛出而非截断返回半截 JSON（Phase 2 §3.2 评审修正）。</summary>
    public class CredentialFileTooLargeException : Exception
    {
        public string PluginId { get; }
        public string Path { get; }
        public long SizeBytes { get; }
        public CredentialFileTooLargeException(string pluginId, string path, long sizeBytes)
            : base($"[plugin:{pluginId}] 凭据文件超过 {PluginGuard.CredentialFileMaxBytes} 字节上限: {path}（{sizeBytes} 字节）")
        {
            PluginId = pluginId;
            Path = path;
            SizeBytes = sizeBytes;
        }
    }
}

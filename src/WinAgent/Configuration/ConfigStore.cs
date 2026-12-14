using System;
using System.IO;
using WinAgent.Core.Configuration;

namespace WinAgent.Configuration
{
    /// <summary>
    /// WinAgent ConfigStore 的移植垫片：设置 UI（自 旧插件工程 复制的 SettingsViewModel/SettingsView）
    /// 按 旧插件工程.Configuration.ConfigStore 的 Load/Save 语义调用；WinAgent 底层经
    /// HarnessConfig 落 %AppData%\WinAgent\config.json。保存成功即触发 Saved（MainWindow 重套主题）。
    /// </summary>
    public static class ConfigStore
    {
        /// <summary>设置保存后触发。</summary>
        public static event Action Saved;

        /// <summary>
        /// 全局保存锁（Phase 2 §2.2 评审修正）：静态 Save 原无锁，设置 UI 保存与插件自动禁用
        /// 异步落盘并发时会读改写竞争（备份覆盖/事件重复）。所有保存路径经此串行化。
        /// </summary>
        private static readonly object SaveLock = new object();

        public static AgentConfig Load() => Program.Config?.Agent ?? new AgentConfig();

        public static void Save(AgentConfig config)
        {
            if (config == null) return;
            lock (SaveLock)
            {
                BackupBeforeSave();
                Program.Config.Agent = config;
                Program.Config.Save();
            }
            try { Saved?.Invoke(); } catch { }
        }

        /// <summary>锁内读-改-写 + 保存（Phase 2：插件状态并发落盘用——外部先读后写再 Save 会丢更新）。</summary>
        public static void Mutate(Action<AgentConfig> mutate)
        {
            var agent = Program.Config?.Agent;
            if (agent == null) return;
            lock (SaveLock)
            {
                mutate(agent);
                BackupBeforeSave();
                Program.Config.Save();
            }
            try { Saved?.Invoke(); } catch { }
        }

        /// <summary>
        /// 同 Mutate 但**不触发 Saved**（2026-11-06 系统维护插件化）：Saved → MainWindow.OnConfigSaved →
        /// QueueApplyTheme 会全量重刷保活会话视图/侧栏/页签主题——插件启停这类**非外观**状态写入
        /// （Agent.Plugins 字典）不该每点一次开关就重刷一次界面（流式输出期间同样触发）。
        /// 落盘（含备份快照）语义与 Mutate 完全一致。
        /// </summary>
        public static void MutateQuiet(Action<AgentConfig> mutate)
        {
            var agent = Program.Config?.Agent;
            if (agent == null) return;
            lock (SaveLock)
            {
                mutate(agent);
                BackupBeforeSave();
                Program.Config.Save();
            }
        }

        /// <summary>每次保存前把现有 config.json 快照为 .bak-prevsave（滚动单份）——
        /// 明暗预设 ApplyTo 会整套覆盖聊天显示字段（2026-10-01 用户误覆盖后要求可还原），
        /// 任何一次保存失误都可从上一版快照退回。
        /// 节流（2026-10-12 方案 R7）：设置页字段级防抖即时生效（600ms 级连发保存）会把单份
        /// 滚动备份在数秒内打穿成半成品快照，回滚能力名存实亡——距上次备份 ≥60s 才滚动一次。</summary>
        private static DateTime _lastBackupAtUtc = DateTime.MinValue;
        private static readonly TimeSpan BackupThrottle = TimeSpan.FromSeconds(60);

        private static void BackupBeforeSave()
        {
            try
            {
                if (DateTime.UtcNow - _lastBackupAtUtc < BackupThrottle) return;
                var dir = Program.DataDir;
                if (string.IsNullOrEmpty(dir)) return;
                var cur = Path.Combine(dir, "config.json");
                if (!File.Exists(cur)) return;
                File.Copy(cur, Path.Combine(dir, "config.json.bak-prevsave"), overwrite: true);
                _lastBackupAtUtc = DateTime.UtcNow;
            }
            catch { /* 备份失败不阻塞保存 */ }
        }

        public static void InvalidateCache() { }
    }
}

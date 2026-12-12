using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WinAgent.Core.Services;

namespace WinAgent.Core.Plugins
{
    /// <summary>插件夹具校验状态（Phase 3 §3.4 安装期校验）。</summary>
    public sealed class PluginValidationStatus
    {
        public static readonly PluginValidationStatus None = new PluginValidationStatus { State = ValidationState.None };
        public ValidationState State { get; set; }
        /// <summary>如 "4/4 通过" / "1/3 失败：basic-text: …"。</summary>
        public string Summary { get; set; }
        public IReadOnlyList<WinAgent.PluginFixtures.FixtureResult> Details { get; set; }
        public DateTime CheckedAtUtc { get; set; }
    }

    public enum ValidationState
    {
        /// <summary>无夹具/未校验（不显示）。</summary>
        None,
        Running,
        Passed,
        Failed,
    }

    /// <summary>
    /// 安装期夹具校验（Phase 3 §3.4）：后台线程跑插件包内 fixtures/（FixtureRunner 回环回放），
    /// 结果缓存；插件文件变更（目录指纹变化）时重跑；启动路径绝不同步跑。
    /// 失败=警告级不禁用（§3.4），管理页红字 + 该插件供应商对话报错附"夹具校验未通过"提示。
    /// </summary>
    public static class PluginValidation
    {
        private static readonly ConcurrentDictionary<string, Entry> Cache =
            new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);

        private sealed class Entry
        {
            public string Fingerprint;
            public PluginValidationStatus Status = PluginValidationStatus.None;
            /// <summary>单调序号：仅最新一轮校验允许回写结果（防"目录已删/上一轮迟到"的脏覆盖）。</summary>
            public long Sequence;
        }

        /// <summary>取某插件的最新校验状态（无记录/无夹具 → None）。</summary>
        public static PluginValidationStatus Get(string pluginId) =>
            Cache.TryGetValue(pluginId ?? "", out var e) ? e.Status : PluginValidationStatus.None;

        /// <summary>后台校验（目录指纹未变则复用缓存；宿主在插件激活后调用）。</summary>
        public static void ValidateInBackground(PluginHandle handle)
        {
            if (handle?.Plugin == null || string.IsNullOrEmpty(handle.SourceDir)) return;
            var pluginId = handle.Id;
            // 指纹 = 内容指纹 + 安装路径：同路径内容变 → 重跑（生产语义）；
            // 不同路径（测试临时目录/换目录重装）即使内容相同也不复用旧结论
            var fingerprint = PluginLoader.DirFingerprint(handle.SourceDir) + "@" + handle.SourceDir.ToLowerInvariant();

            var entry = Cache.GetOrAdd(pluginId, _ => new Entry());
            lock (entry)
            {
                if (string.Equals(entry.Fingerprint, fingerprint, StringComparison.Ordinal)
                    && entry.Status.State != ValidationState.None
                    && entry.Status.State != ValidationState.Running)
                    return; // 缓存命中（插件文件未变）

                entry.Fingerprint = fingerprint;
                entry.Status = new PluginValidationStatus { State = ValidationState.Running };
                var seq = ++entry.Sequence;
                var capturedDir = handle.SourceDir;

                Task.Run(() =>
                {
                    var status = new PluginValidationStatus { CheckedAtUtc = DateTime.UtcNow };
                    try
                    {
                        if (!Directory.Exists(capturedDir))
                        {
                            status.State = ValidationState.None; // 目录已删（卸载/清理竞态）：本轮作废
                            status.Summary = "目录已不可用";
                        }
                        else
                        {
                            var results = WinAgent.PluginFixtures.FixtureRunner.RunAllDetailed(capturedDir, handle.Plugin);
                            if (results.Count == 0)
                            {
                                status.State = ValidationState.None; // 无夹具：不显示（§3.4 缓存含"无夹具"结论）
                                status.Summary = "无夹具";
                            }
                            else
                            {
                                var passed = results.Count(r => r.Passed);
                                var failed = results.Where(r => !r.Passed && !r.Skipped).ToList();
                                status.Details = results;
                                if (failed.Count == 0)
                                {
                                    status.State = ValidationState.Passed;
                                    status.Summary = $"{passed}/{results.Count} 夹具通过";
                                }
                                else
                                {
                                    status.State = ValidationState.Failed;
                                    status.Summary = $"{failed.Count}/{results.Count} 夹具失败：" +
                                        string.Join("; ", failed.Select(f => $"{f.Package}: {(f.TimedOut ? "超时" : f.Error)}"));
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        status.State = ValidationState.Failed;
                        status.Summary = "夹具运行异常: " + ex.Message;
                    }
                    lock (entry)
                    {
                        if (seq != entry.Sequence)
                        {
                            AppLogger.Info($"[plugin:{pluginId}] 夹具校验结果过期丢弃（序号 {seq} < {entry.Sequence}）");
                            return;
                        }
                        entry.Status = status; // 仅最新一轮回写
                    }
                    AppLogger.Info($"[plugin:{pluginId}] 夹具校验: {status.State} {status.Summary}");
                });
            }
        }
    }
}

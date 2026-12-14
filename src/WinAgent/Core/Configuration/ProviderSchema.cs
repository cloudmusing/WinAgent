using System;
using System.Collections.Generic;
using System.Linq;

namespace WinAgent.Core.Configuration
{
    /// <summary>
    /// 供应商中心化磁盘 schema（2026-09-15 方案 B，用户定稿）：
    /// config.json 以 "Providers" 字典为主（键=供应商组键，同供应商结构上不可能两条），
    /// 模型为供应商的子对象 {"模型id": {Effort, ContextWindow}}。
    /// 内存侧 AgentConfig.Models（键=组键）保持既有形态——下游（AgentLoop/子代理/ProviderAdapter）零改动，
    /// 本类承担磁盘↔内存的纯函数映射与旧 schema 的一次性迁移聚合（可单测）。
    /// 组键判定由调用方注入（AddIn 侧 = ModelGrouping.GroupKey，含 Provider/预设URL/模型id 三级推断）。
    /// </summary>
    public static class ProviderSchema
    {
        /// <summary>模型子项（磁盘形态）：档位 + 按模型上下文窗口。</summary>
        public sealed class ModelDisk
        {
            public string Effort { get; set; }
            public int ContextWindow { get; set; }
        }

        /// <summary>供应商磁盘记录：供应商级字段 + 模型子对象。ModelId 字段=该供应商当前选中的模型。</summary>
        public sealed class ProviderDiskRecord
        {
            public string Name { get; set; }
            public string ModelId { get; set; }
            public string BaseUrl { get; set; }
            public string ApiKey { get; set; }
            public string Provider { get; set; }
            public string Protocol { get; set; }
            public string Engine { get; set; }
            public string EffortLevel { get; set; }
            public int ContextWindow { get; set; }
            public int MaxTokens { get; set; }
            public double Temperature { get; set; }
            public bool Enabled { get; set; }
            public Dictionary<string, ModelDisk> Models { get; set; }
        }

        /// <summary>
        /// 内存 Models → 磁盘 Providers 视图。键 = groupKeyOf(entry)；同组多条时后者并入前者
        /// （防御性：正常状态一组一条，OnSave 已保证；此处兜底防脏数据再次落盘）。
        /// </summary>
        public static Dictionary<string, ProviderDiskRecord> ToDisk(
            Dictionary<string, ModelConfig> models, Func<ModelConfig, string> groupKeyOf)
        {
            var result = new Dictionary<string, ProviderDiskRecord>();
            if (models == null) return result;
            foreach (var kv in models)
            {
                var m = kv.Value;
                if (m == null) continue;
                var gk = groupKeyOf(m) ?? "custom";
                if (result.TryGetValue(gk, out var existing))
                {
                    MergeInto(existing, m);
                    continue;
                }
                result[gk] = ToRecord(m);
            }
            return result;
        }

        /// <summary>磁盘 Providers → 内存 Models（键=组键）。子对象展开回 ModelIds/EffortLevels/ContextWindows。</summary>
        public static Dictionary<string, ModelConfig> FromDisk(Dictionary<string, ProviderDiskRecord> providers)
        {
            var result = new Dictionary<string, ModelConfig>();
            if (providers == null) return result;
            foreach (var kv in providers)
            {
                if (kv.Value == null) continue;
                result[kv.Key] = FromRecord(kv.Value);
            }
            return result;
        }

        /// <summary>
        /// 旧 schema 迁移聚合：任意键的 Models → 键=组键的合并 Models。
        /// 同组多条：主体取首个 Enabled 条（否则首条），供应商级字段取主体；模型并集去重保序（主体在前）；
        /// 按模型参数合并（主体优先）；组内含 activeKey 条目时 ModelId 取该条（当前选中模型不漂移）。
        /// keyMap 输出 旧键→组键 映射（调用方重映射 ActiveModelId 用）。
        /// 返回是否发生了实际变化（组数减少或任一键≠组键）。
        /// </summary>
        public static bool MergeLegacy(
            Dictionary<string, ModelConfig> legacy,
            Func<ModelConfig, string> groupKeyOf,
            string activeKey,
            out Dictionary<string, ModelConfig> merged,
            out Dictionary<string, string> keyMap)
        {
            merged = new Dictionary<string, ModelConfig>();
            keyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (legacy == null) return false;

            var groups = new Dictionary<string, List<KeyValuePair<string, ModelConfig>>>();
            var order = new List<string>();
            foreach (var kv in legacy)
            {
                if (kv.Value == null) continue;
                var gk = groupKeyOf(kv.Value) ?? "custom";
                if (!groups.TryGetValue(gk, out var list))
                {
                    list = new List<KeyValuePair<string, ModelConfig>>();
                    groups[gk] = list;
                    order.Add(gk);
                }
                list.Add(kv);
                keyMap[kv.Key] = gk;
            }

            foreach (var gk in order)
            {
                var list = groups[gk];
                var primary = (list.FirstOrDefault(x => x.Value.Enabled).Value) ?? list[0].Value;
                var record = ToRecord(primary);
                foreach (var kv in list)
                {
                    if (ReferenceEquals(kv.Value, primary)) continue;
                    MergeInto(record, kv.Value);
                }
                // 组内含当前活动条目 → 该供应商的"当前模型"取活动条目的（防切换漂移）
                var activeEntry = list.FirstOrDefault(x =>
                    string.Equals(x.Key, activeKey, StringComparison.OrdinalIgnoreCase)).Value;
                if (activeEntry != null && !string.IsNullOrWhiteSpace(activeEntry.ModelId)
                    && record.Models != null && record.Models.ContainsKey(activeEntry.ModelId.Trim()))
                {
                    record.ModelId = activeEntry.ModelId.Trim();
                }
                merged[gk] = FromRecord(record);
            }

            bool changed = merged.Count != legacy.Count;
            if (!changed)
            {
                foreach (var kv in legacy)
                {
                    string gk;
                    if (kv.Value == null || !keyMap.TryGetValue(kv.Key, out gk)
                        || !string.Equals(kv.Key, gk, StringComparison.OrdinalIgnoreCase))
                    {
                        changed = true;
                        break;
                    }
                }
            }
            return changed;
        }

        private static ProviderDiskRecord ToRecord(ModelConfig m)
        {
            var rec = new ProviderDiskRecord
            {
                Name = m.Name,
                ModelId = m.ModelId,
                BaseUrl = m.BaseUrl,
                ApiKey = m.ApiKey,
                Provider = m.Provider,
                Protocol = m.Protocol,
                Engine = m.Engine,
                EffortLevel = m.EffortLevel,
                ContextWindow = m.ContextWindow,
                MaxTokens = m.MaxTokens,
                Temperature = m.Temperature,
                Enabled = m.Enabled,
                Models = new Dictionary<string, ModelDisk>()
            };
            var ids = (m.ModelIds != null && m.ModelIds.Count > 0)
                ? m.ModelIds
                : new List<string> { m.ModelId ?? "" };
            foreach (var mid in ids)
            {
                if (string.IsNullOrWhiteSpace(mid)) continue;
                var key = mid.Trim();
                if (rec.Models.ContainsKey(key)) continue;
                rec.Models[key] = new ModelDisk
                {
                    Effort = ResolveEffort(m, key),
                    ContextWindow = m.ContextWindows != null && m.ContextWindows.TryGetValue(key, out var cw) ? cw : 0
                };
            }
            return rec;
        }

        private static string ResolveEffort(ModelConfig m, string mid)
        {
            if (m.EffortLevels != null && m.EffortLevels.TryGetValue(mid, out var e) && !string.IsNullOrEmpty(e))
                return e;
            return string.IsNullOrEmpty(m.EffortLevel) ? "low" : m.EffortLevel;
        }

        private static ModelConfig FromRecord(ProviderDiskRecord r)
        {
            var m = new ModelConfig
            {
                Name = r.Name,
                BaseUrl = r.BaseUrl,
                ApiKey = r.ApiKey,
                Provider = r.Provider,
                Protocol = r.Protocol,
                Engine = r.Engine,
                EffortLevel = string.IsNullOrEmpty(r.EffortLevel) ? "low" : r.EffortLevel,
                ContextWindow = r.ContextWindow,
                MaxTokens = r.MaxTokens,
                Temperature = r.Temperature,
                Enabled = r.Enabled,
                ModelIds = new List<string>(),
                ContextWindows = new Dictionary<string, int>(),
                EffortLevels = new Dictionary<string, string>()
            };
            var defaultEffort = m.EffortLevel;
            if (r.Models != null)
            {
                foreach (var mk in r.Models)
                {
                    if (string.IsNullOrWhiteSpace(mk.Key)) continue;
                    var mid = mk.Key.Trim();
                    if (m.ModelIds.Contains(mid)) continue;
                    m.ModelIds.Add(mid);
                    var sub = mk.Value;
                    if (sub == null) continue;
                    if (!string.IsNullOrEmpty(sub.Effort) && sub.Effort != defaultEffort)
                        m.EffortLevels[mid] = sub.Effort;
                    if (sub.ContextWindow > 0)
                        m.ContextWindows[mid] = sub.ContextWindow;
                }
            }
            m.ModelId = !string.IsNullOrWhiteSpace(r.ModelId) ? r.ModelId
                : (m.ModelIds.Count > 0 ? m.ModelIds[0] : "");
            return m;
        }

        /// <summary>把 src 的模型并集与按模型参数并入 rec（rec 优先，src 补缺）。</summary>
        private static void MergeInto(ProviderDiskRecord rec, ModelConfig src)
        {
            if (rec.Models == null) rec.Models = new Dictionary<string, ModelDisk>();
            var ids = (src.ModelIds != null && src.ModelIds.Count > 0)
                ? src.ModelIds
                : new List<string> { src.ModelId ?? "" };
            foreach (var mid in ids)
            {
                if (string.IsNullOrWhiteSpace(mid)) continue;
                var key = mid.Trim();
                if (rec.Models.ContainsKey(key)) continue;
                rec.Models[key] = new ModelDisk
                {
                    Effort = ResolveEffort(src, key),
                    ContextWindow = src.ContextWindows != null && src.ContextWindows.TryGetValue(key, out var cw) ? cw : 0
                };
            }
            if (string.IsNullOrEmpty(rec.ModelId) && !string.IsNullOrEmpty(src.ModelId))
                rec.ModelId = src.ModelId;
        }
    }
}

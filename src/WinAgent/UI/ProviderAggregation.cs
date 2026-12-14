using System;
using System.Collections.Generic;
using System.Linq;
using WinAgent.Core.Configuration;

namespace WinAgent.UI
{
    /// <summary>Models 字典条目引用（键 + 配置）。</summary>
    public sealed class ProviderEntryRef
    {
        public string Key { get; set; }
        public ModelConfig Model { get; set; }
    }

    /// <summary>
    /// 供应商行（设置页模型页左栏一行 = 一个供应商，ZCode 供应商中心 2026-10-12 方案 §三 D4）。
    /// 纯数据、无 WPF 依赖——设置页与 NUnit 用例共用同一聚合口径。
    /// 行标识（Id）：预设组 = 组键；自定义供应商 = "custom:" 前缀 + 二级键——
    /// GroupKey 对嗅探不到的条目一律返回裸 "custom"，不同自定义供应商必须靠二级键
    /// （用户 Provider 名 / BaseUrl host）区分，否则塌缩成一行（评审 P0-4）。
    /// </summary>
    public sealed class ProviderRow
    {
        /// <summary>行唯一标识（见类注释的构成规则）。</summary>
        public string Id { get; set; }
        /// <summary>GroupKey 口径的组键（自定义行可能为 "custom" 或用户命名）。</summary>
        public string GroupKey { get; set; }
        /// <summary>true = 自定义供应商（「自定义供应商」大分组下的独立行，无内置预设）。</summary>
        public bool IsCustom { get; set; }
        /// <summary>左栏显示名：预设组=预设 DisplayName；自定义=用户 Provider 名/BaseUrl host。</summary>
        public string DisplayName { get; set; }
        /// <summary>承载条目键：连接字段（BaseUrl/ApiKey/Protocol）唯一载体。
        /// 选择顺序（评审 P0-3，不信任字典枚举序）：ActiveModelId 指向条 > 首个 Enabled 条 > 首条。</summary>
        public string CarrierKey { get; set; }
        public ModelConfig Carrier { get; set; }
        /// <summary>ActiveModelId 指向本组某条目（该供应商持有当前激活模型）。</summary>
        public bool IsActiveProvider { get; set; }
        /// <summary>Entry 级 Enabled（=承载条目的 Enabled；组无独立开关字段）。</summary>
        public bool Enabled { get; set; }
        public List<ProviderEntryRef> Entries { get; } = new List<ProviderEntryRef>();
        /// <summary>同组多 Entry：进入详情即合并（方案 D4），合并前为 true。</summary>
        public bool NeedsMerge => Entries.Count > 1;
    }

    /// <summary>
    /// 供应商聚合/合并/激活回退的纯逻辑（方案 §四 P1）。无 IO、无 UI——
    /// SettingsViewModel 只是薄壳接线，全部语义在此可测。
    /// </summary>
    public static class ProviderAggregator
    {
        /// <summary>
        /// 把平面 Models 字典聚合为供应商行列表。
        /// 排序：预设组按 ModelGrouping.Order；自定义行集中末尾按显示名排序（不区分大小写，稳定）。
        /// </summary>
        public static List<ProviderRow> Build(AgentConfig cfg)
        {
            if (cfg == null) return new List<ProviderRow>();
            var byId = new Dictionary<string, ProviderRow>(StringComparer.OrdinalIgnoreCase);
            var rows = new List<ProviderRow>();
            foreach (var kv in cfg.Models)
            {
                if (kv.Value == null) continue;
                var gk = ModelGrouping.GroupKey(kv.Value) ?? "custom";
                bool isPreset = gk != "custom" && ModelGrouping.FirstPresetOfGroup(gk) != null;
                bool isCustom = !isPreset && gk != "ollama";   // ollama 虽无外置预设目录语义但属内置组（Order 含之）
                // ollama 在 ModelPresets 有条目（FirstPresetOfGroup 命中），上一行对 ollama 实际不会走到——防御保留。
                string id = isCustom ? "custom:" + CustomSecondaryKey(kv.Value) : gk;
                if (!byId.TryGetValue(id, out var row))
                {
                    row = new ProviderRow { Id = id, GroupKey = gk, IsCustom = isCustom };
                    byId.Add(id, row);
                    rows.Add(row);
                }
                row.Entries.Add(new ProviderEntryRef { Key = kv.Key, Model = kv.Value });
            }

            foreach (var row in rows)
            {
                // 承载条目：ActiveModelId 指向条 > 首个 Enabled 条 > 首条
                var carrier = row.Entries.FirstOrDefault(e => e.Key == cfg.ActiveModelId)
                    ?? row.Entries.FirstOrDefault(e => e.Model.Enabled)
                    ?? row.Entries[0];
                row.CarrierKey = carrier.Key;
                row.Carrier = carrier.Model;
                row.IsActiveProvider = row.Entries.Any(e => e.Key == cfg.ActiveModelId);
                row.Enabled = carrier.Model.Enabled;
                row.DisplayName = ResolveDisplayName(row);
            }

            var orderIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ModelGrouping.Order.Length; i++) orderIndex[ModelGrouping.Order[i]] = i;
            return rows
                .OrderBy(r => r.IsCustom ? 1 : 0)
                .ThenBy(r => r.IsCustom
                    ? 0
                    : (orderIndex.TryGetValue(r.GroupKey, out var oi) ? oi : int.MaxValue))
                .ThenBy(r => r.IsCustom ? (r.DisplayName ?? "") : "")
                .ToList();
        }

        /// <summary>自定义供应商二级键：用户 Provider 名（归一）优先，兜底 BaseUrl host，再兜底 "unnamed"。
        /// 裸 "custom"（Provider 空）与用户显式命名 "other"/"custom" 都会走到这里——按 host 分行。</summary>
        public static string CustomSecondaryKey(ModelConfig m)
        {
            if (!string.IsNullOrWhiteSpace(m.Provider))
            {
                var norm = ModelGrouping.NormalizeGroupKey(m.Provider);
                // 归一后仍是自由命名（非预设/非 ollama）→ 用它当二级键
                if (norm != "custom") return norm;
            }
            var host = HostOf(m.BaseUrl);
            return host ?? "unnamed";
        }

        /// <summary>BaseUrl → host（scheme 剥离、端口保留、小写；解析失败返回 null）。</summary>
        public static string HostOf(string baseUrl)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;
            var s = baseUrl.Trim();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s.Substring(scheme + 3);
            int slash = s.IndexOfAny(new[] { '/', '\\', '?' });
            if (slash >= 0) s = s.Substring(0, slash);
            s = s.TrimEnd('/');
            return string.IsNullOrEmpty(s) ? null : s.ToLowerInvariant();
        }

        private static string ResolveDisplayName(ProviderRow row)
        {
            if (row.IsCustom)
            {
                // 优先用户命名的 Provider 原文，其次 host，再兜底
                var named = row.Entries.Select(e => e.Model.Provider).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
                if (!string.IsNullOrWhiteSpace(named)) return named.Trim();
                var host = HostOf(row.Carrier.BaseUrl);
                if (!string.IsNullOrEmpty(host)) return host;
                return "未命名供应商";
            }
            return ModelGrouping.Label(row.GroupKey);
        }

        /// <summary>
        /// 进入详情即合并（方案 D4，评审 P0-3）：把组内其余条目并入承载条目后删除，
        /// ActiveModelId 若指向被删条目则重映射到承载键。返回承载键；单条目组原样返回。
        /// 合并口径 = ModelEditView.EditMode.MergeIntoExistingProvider 同款「既有优先，新条目补缺」：
        /// 连接字段（BaseUrl/Protocol/ApiKey 非 null 时）/ModelIds/按模型字典只补缺失键。
        /// custom 组内部的多条目同样合并（二级键已保证它们确属同一供应商）。
        /// </summary>
        public static string MergeGroup(AgentConfig cfg, ProviderRow row)
        {
            if (cfg == null || row == null || row.Carrier == null || !row.NeedsMerge) return row?.CarrierKey;
            var carrier = row.Carrier;
            var carrierIds = carrier.ModelIds ?? (carrier.ModelIds = new List<string>());
            if (!string.IsNullOrEmpty(carrier.ModelId) && !carrierIds.Contains(carrier.ModelId))
                carrierIds.Insert(0, carrier.ModelId);
            carrier.EffortLevels = carrier.EffortLevels ?? new Dictionary<string, string>();
            carrier.ContextWindows = carrier.ContextWindows ?? new Dictionary<string, int>();

            foreach (var e in row.Entries)
            {
                if (e.Key == row.CarrierKey) continue;
                if (!string.IsNullOrEmpty(e.Model.ModelId) && !carrierIds.Contains(e.Model.ModelId))
                    carrierIds.Add(e.Model.ModelId);
                foreach (var mid in e.Model.ModelIds ?? new List<string>())
                    if (!string.IsNullOrWhiteSpace(mid) && !carrierIds.Contains(mid))
                        carrierIds.Add(mid);
                foreach (var kv in e.Model.EffortLevels ?? new Dictionary<string, string>())
                    if (!carrier.EffortLevels.ContainsKey(kv.Key))
                        carrier.EffortLevels[kv.Key] = kv.Value;
                foreach (var kv in e.Model.ContextWindows ?? new Dictionary<string, int>())
                    if (!carrier.ContextWindows.ContainsKey(kv.Key))
                        carrier.ContextWindows[kv.Key] = kv.Value;
                if (string.IsNullOrEmpty(carrier.ApiKey) && !string.IsNullOrEmpty(e.Model.ApiKey))
                    carrier.ApiKey = e.Model.ApiKey;
                if (string.IsNullOrEmpty(carrier.BaseUrl) && !string.IsNullOrEmpty(e.Model.BaseUrl))
                    carrier.BaseUrl = e.Model.BaseUrl;
                cfg.Models.Remove(e.Key);
                if (cfg.ActiveModelId == e.Key)
                    cfg.ActiveModelId = row.CarrierKey;
            }
            return row.CarrierKey;
        }

        /// <summary>
        /// 删除条目后的激活回退（SettingsViewModel.DeleteModel L993-1003 原语义的纯函数化）：
        /// 当前激活键不是被删键 → 原样返回；是 → 按字典插入序取首个 Enabled 条目，无则 null。
        /// </summary>
        public static string PickActiveAfterRemoval(
            Dictionary<string, ModelConfig> models, string removedKey, string currentActive)
        {
            if (!string.Equals(currentActive, removedKey, StringComparison.Ordinal)) return currentActive;
            foreach (var kv in models)
                if (kv.Value != null && kv.Value.Enabled) return kv.Key;
            return null;
        }

        /// <summary>
        /// 整行删除的键集合（内嵌详情「移除供应商」）：聚合出承载键所属供应商行，返回该行全部条目键。
        /// 只删承载键会换下一条继续顶着行（确认框承诺的是"移除此供应商及其全部模型"）——
        /// 2026-10-13 用户实测：多个空白草稿聚成的行逐次点删始终存在，表现为"无法删除"。
        /// 承载键未命中任何行（聚合前已被并走等）→ 兜底返回仅含承载键的列表。
        /// </summary>
        public static List<string> KeysOfProviderRow(AgentConfig cfg, string carrierKey)
        {
            if (string.IsNullOrEmpty(carrierKey)) return new List<string>();
            var row = Build(cfg).FirstOrDefault(r => r.Entries.Any(e => string.Equals(e.Key, carrierKey, StringComparison.Ordinal)));
            if (row == null) return new List<string> { carrierKey };
            return row.Entries.Select(e => e.Key).ToList();
        }
    }
}

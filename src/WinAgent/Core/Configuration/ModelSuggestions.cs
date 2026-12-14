using System;
using System.Collections.Generic;
using System.Linq;

namespace WinAgent.Core.Configuration
{
    /// <summary>
    /// 模型 ID 下拉的一条建议：目录富项（有元数据）或纯存在性项（预设/端点拉取的裸 id）。
    /// Id 为回写编辑框的最终 id——目录命中用 ShortId 裸键形态（运行时匹配双形态容差）。
    /// </summary>
    public sealed class ModelSuggestion
    {
        public string Id { get; }
        public CatalogModel Catalog { get; }   // 可空：纯存在性项无目录元数据
        public bool FromCatalog { get; }
        public bool EndpointVerified { get; }  // 端点 /v1/models 已证实存在（存在性比目录元数据更可信的信号）
        public bool FromPreset { get; }        // 预设目录含此 id

        public ModelSuggestion(string id, CatalogModel catalog, bool fromCatalog,
            bool endpointVerified, bool fromPreset)
        {
            Id = id ?? "";
            Catalog = catalog;
            FromCatalog = fromCatalog;
            EndpointVerified = endpointVerified;
            FromPreset = fromPreset;
        }
    }

    /// <summary>
    /// 建议合并纯函数（2026-09-14 审核裁定：UI 交互逻辑下沉 Core 变为可测）：
    /// 目录命中在前（有元数据），同 id 双源命中合并为一项并标 EndpointVerified，
    /// 纯存在性项按 query 过滤后缀在后。query 空/null 时存在性项不过滤。
    /// 2026-09-15 供应商硬过滤（用户定稿，推翻此前软引导）：providerId 非空时，
    /// 目录命中里**只保留该供应商实际供应的模型**——URL 已把端点钉死，其他供应商的
    /// 模型出现在下拉里是噪音；存在性项（端点拉取/预设）本身即本端点供给，不受过滤。
    /// </summary>
    public static class ModelSuggestions
    {
        public static List<ModelSuggestion> Build(
            string query,
            IReadOnlyList<CatalogModel> catalogHits,
            IEnumerable<string> presetIds,
            IEnumerable<string> fetchedIds,
            int topN = 10,
            string providerId = null)
        {
            var result = new List<ModelSuggestion>();
            if (topN <= 0) return result;

            var fetched = ToIdSet(fetchedIds);
            var preset = ToIdSet(presetIds);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hasProviderFilter = !string.IsNullOrEmpty(providerId);

            foreach (var m in catalogHits ?? new List<CatalogModel>())
            {
                if (m == null) continue;
                if (hasProviderFilter && !m.HasProvider(providerId))
                    continue; // 端点已识别：其他供应商的模型不出现在建议里
                var id = string.IsNullOrEmpty(m.ShortId) ? m.Id : m.ShortId;
                if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
                var endpointVerified = fetched.Contains(id) || fetched.Contains(m.Id);
                var fromPreset = preset.Contains(id) || preset.Contains(m.Id);
                result.Add(new ModelSuggestion(id, m, true, endpointVerified, fromPreset));
                if (result.Count >= topN) return result;
            }

            var q = query?.Trim();
            foreach (var raw in fetched.Concat(preset))
            {
                var id = raw?.Trim();
                if (string.IsNullOrEmpty(id)) continue;
                if (!string.IsNullOrEmpty(q) && id.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!seen.Add(id)) continue;
                result.Add(new ModelSuggestion(id, null, false, fetched.Contains(id), preset.Contains(id)));
                if (result.Count >= topN) return result;
            }
            return result;
        }

        private static HashSet<string> ToIdSet(IEnumerable<string> ids)
            => new HashSet<string>(
                ids?.Where(i => !string.IsNullOrWhiteSpace(i)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
    }
}

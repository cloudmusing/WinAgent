using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using WinAgent.Core.Configuration;
using WinAgent.Services;

namespace WinAgent.UI
{
    /// <summary>
    /// 模型按「供应商/预设」分组的共享逻辑。
    /// 供 ModelPopupPanel（输入栏弹出菜单）与 ModelEditView（设置页模型编辑）共用，
    /// 保证两处分组口径一致。原逻辑抽取自 ModelEditView。
    /// </summary>
    public static class ModelGrouping
    {
        /// <summary>分组渲染顺序（未知分组追加在末尾，custom 始终最后）。</summary>
        public static readonly string[] Order =
            { "deepseek", "zhipu-glm", "qianfan-coding", "bailian", "kimi", "stepfun", "minimax", "xiaomi-mimo", "siliconflow", "openai-official", "anthropic", "openai", "google", "xai", "openrouter", "opencode", "ollama", "custom" };

        /// <summary>
        /// 计算模型所属分组 key。
        /// 优先级：用户自定义 Provider → 按 BaseUrl 匹配预设 → 按 ModelId 匹配预设目录 → "custom"。
        /// </summary>
        public static string GroupKey(ModelConfig m)
        {
            if (!string.IsNullOrWhiteSpace(m.Provider))
                return NormalizeGroupKey(m.Provider);
            if (!string.IsNullOrWhiteSpace(m.BaseUrl))
            {
                var presetByUrl = ModelPresets.All.FirstOrDefault(p =>
                    string.Equals((p.BaseUrl ?? string.Empty).TrimEnd('/'), (m.BaseUrl ?? string.Empty).TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
                if (presetByUrl != null) return PresetGroupKey(presetByUrl);
            }

            var ids = (m.ModelIds != null && m.ModelIds.Count > 0) ? m.ModelIds : new List<string> { m.ModelId ?? string.Empty };
            foreach (var id in ids)
            {
                // 空/空白 id 不参与目录匹配：ModelId 为空的预设（如 ollama 兜底 ""）会在目录里
                // 生成空 Id 项，空白草稿（Provider/BaseUrl/ModelIds 全空）的 ids 回退成 [""]，
                // 空字符串撞空字符串即命中 ollama 预设——三个空白草稿凭空聚成"Local Ollama"
                // 供应商行且逐条删不净（2026-10-13 用户实测"无法删除"的根因）。
                if (string.IsNullOrWhiteSpace(id)) continue;
                var presetByModel = ModelPresets.All.FirstOrDefault(p =>
                    p.ModelCatalog != null && p.ModelCatalog.Any(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)));
                if (presetByModel != null) return PresetGroupKey(presetByModel);
            }

            return "custom";
        }

        /// <summary>把用户填写的 provider 名归一为分组 key：命中预设用预设 key，ollama/local/other/custom 做特殊归一，否则小写去空格。</summary>
        public static string NormalizeGroupKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "custom";
            var norm = NormalizeToken(raw);
            foreach (var preset in ModelPresets.All)
            {
                if (norm == NormalizeToken(preset.GroupKey) || norm == NormalizeToken(preset.DisplayName))
                    return PresetGroupKey(preset);
            }
            if (norm == "ollama" || norm == "local") return "ollama";
            if (norm == "other" || norm == "custom") return "custom";
            return raw.Trim().ToLowerInvariant().Replace(" ", "-");
        }

        /// <summary>预设的分组 key：优先 GroupKey，为空回退 Id。</summary>
        public static string PresetGroupKey(ModelPresets.Preset p)
        {
            return string.IsNullOrWhiteSpace(p.GroupKey) ? p.Id : p.GroupKey;
        }

        /// <summary>归一化比较用 token：去空白、小写、去掉空格/连字符/下划线/点。</summary>
        public static string NormalizeToken(string raw)
        {
            return (raw ?? string.Empty)
                .Trim()
                .ToLowerInvariant()
                .Replace(" ", "")
                .Replace("-", "")
                .Replace("_", "")
                .Replace(".", "");
        }

        /// <summary>分组显示名：命中预设返回预设 DisplayName，否则查 lang(modelEdit.group.{key})，再不行直接返回 key。</summary>
        /// <summary>
        /// 模型 ID → 展示名：deepseek-v4-pro → Deepseek V4 Pro（供弹窗列表行使用；
        /// ChatInputPanel.ShortenModelName 的同款逻辑，独立成公共助手并放宽截断到 28 字符）。
        /// </summary>
        public static string DisplayModelName(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return id ?? string.Empty;
            var s = id.Trim();
            var colon = s.IndexOf(':');
            if (colon > 0) s = s.Substring(0, colon);
            s = Regex.Replace(s, @"-\d{4}-\d{2}-\d{2}$", "");
            s = Regex.Replace(s, @"-\d{8}$", "");
            s = s.Replace('-', ' ').Replace('_', ' ');
            s = Regex.Replace(s.ToLowerInvariant(), @"\b\w", m => m.Value.ToUpper());
            return s.Length > 28 ? s.Substring(0, 27) + "…" : s;
        }

        public static string Label(string gk)
        {
            var preset = FirstPresetOfGroup(gk);
            if (preset != null) return preset.DisplayName;
            string key = "modelEdit.group." + gk;
            var label = Lang.T(key);
            return label == key ? gk : label;
        }

        /// <summary>取某分组下的第一个预设（用于回填默认 BaseUrl/ModelId 等）。</summary>
        public static ModelPresets.Preset FirstPresetOfGroup(string groupKey)
        {
            return ModelPresets.All.FirstOrDefault(p => PresetGroupKey(p) == groupKey);
        }
    }
}

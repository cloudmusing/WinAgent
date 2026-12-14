using System;
using System.IO;

namespace WinAgent.Sql.Plugin
{
    /// <summary>SQL 工作台设置（C4 + 2026-10-25 内置补全总闸 + 2026-10-26 AI 建议强化）：
    /// AI 建议开关（默认关——数据出境与成本显式 opt-in 留痕）；内置补全开关（默认开——补全
    /// 是本地零成本功能）；AI 建议专用模型（配置键+具体型号，空=跟随会话活动模型——清单
    /// 与输入栏模型选择弹窗同口径）；AI 建议禁思考（默认开——思考模型思考期吃光超时预算，
    /// 2026-10-26 用户实录：GLM-5.3 禁不了思考，ok 但 out=0 全是 reasoning）。切换即写盘。</summary>
    public sealed class SqlPaneSettings
    {
        /// <summary>AI 行内续写开关（打字停顿后的幽灵建议；默认关=数据出境显式 opt-in）。
        /// 2026-11-07 用户裁定取消手动生成/修复后，这是唯一 AI 入口。</summary>
        public bool AiSuggestions;
        public bool CompletionEnabled = true;
        /// <summary>AI 建议专用模型配置键（null=跟随会话活动模型）。</summary>
        public string GhostModelKey;
        /// <summary>AI 建议具体型号 id（null=该配置默认型号；多型号配置逐 id 选择）。</summary>
        public string GhostModelVariant;
        /// <summary>true=请求带 DisableThinking（宿主按端点路由禁思考参数）。</summary>
        public bool GhostDisableThinking = true;
        /// <summary>编辑器字体族（null/空=Consolas；2026-10-31 设置弹窗「字体类型」）。</summary>
        public string EditorFontFamily = "Consolas";
        /// <summary>编辑器字号（DIP；默认 12.5，设置弹窗 clamp 8–32）。</summary>
        public double EditorFontSize = 12.5;
        /// <summary>左栏上次隐藏态（2026-11-05 用户裁定：取消自动隐藏——隐藏=列宽 0，
        /// 恢复入口在编辑器页签条左端；默认展开）。</summary>
        public bool TreeCollapsed;
        /// <summary>左栏上次宽（≥160）。</summary>
        public double TreeWidth = 230;
        /// <summary>执行历史分区折叠态（2026-11-06：折叠=仅标题行；默认展开）。</summary>
        public bool HistoryCollapsed;
        /// <summary>执行历史分区像素高（默认 180；Load 钳 80..600，运行期另有随面板高的动态钳制）。</summary>
        public double HistoryHeight = 180;
        /// <summary>补全候选按历史使用频率排序（补全增强 F2，默认开；关=行为与旧版完全一致）。</summary>
        public bool RankByUsage = true;
        /// <summary>编辑器悬停信息（补全增强 F3，默认开）。</summary>
        public bool HoverInfo = true;
        /// <summary>代码片段 + Tab 停靠位（补全增强 F5，默认开）。</summary>
        public bool SnippetsEnabled = true;
        /// <summary>静态检查（补全增强 F6，默认开——仅 SP001 Info + SP003 Warning）。</summary>
        public bool LintEnabled = true;
        /// <summary>严格检查模式（SP002 未限定列 / SP004 歧义列；默认关）。</summary>
        public bool LintStrict;
    }

    /// <summary>
    /// 设置存取（C4，用户裁定 2026-10-23 三批）：与连接档案同目录 settings.json；
    /// 启动读上次设置；切换即写盘。坏 JSON 容错回落默认。可注入目录（单测临时目录）。
    /// </summary>
    public sealed class SqlPaneSettingsStore
    {
        public static SqlPaneSettingsStore Default { get; } = new SqlPaneSettingsStore();

        private readonly string _path;

        /// <summary>功能开关变更广播（补全增强 P0，2026-11-07）：只在**功能开关真变化**时发——
        /// 分栏拖动等布局写盘不广播，否则 A 面板拖分栏会把 B 面板的 Tree/History 尺寸改掉。
        /// 实例事件（不是静态）：多面板各订各的；订阅方用 _applyingSettings 防回写循环。</summary>
        public event Action<SqlPaneSettings> FeatureChanged;

        private string _lastFeatureSignature;

        public SqlPaneSettingsStore()
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent");
            _path = Path.Combine(root, "sqlpane", "settings.json");
        }

        public SqlPaneSettingsStore(string filePath) { _path = filePath; }

        /// <summary>功能开关签名（只含六类开关 + AI 模型选择；尺寸/字体等布局字段不入）。</summary>
        private static string FeatureSignature(SqlPaneSettings s)
        {
            if (s == null) return "";
            return (s.CompletionEnabled ? "1" : "0")
                + "|" + (s.RankByUsage ? "1" : "0")
                + "|" + (s.HoverInfo ? "1" : "0")
                + "|" + (s.SnippetsEnabled ? "1" : "0")
                + "|" + (s.LintEnabled ? "1" : "0")
                + "|" + (s.LintStrict ? "1" : "0")
                + "|" + (s.AiSuggestions ? "1" : "0")
                + "|" + (s.GhostDisableThinking ? "1" : "0")
                + "|" + (s.GhostModelKey ?? "") + "|" + (s.GhostModelVariant ?? "");
        }

        /// <summary>从 JSON 文本里抠 "key":true/false（手写解析不引 JSON 库）；键缺失=dflt。</summary>
        private static bool ParseBool(string json, string key, bool dflt)
        {
            try
            {
                int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
                if (i < 0) return dflt;
                int colon = json.IndexOf(':', i);
                if (colon < 0) return dflt;
                int vTrue = json.IndexOf("true", colon, StringComparison.OrdinalIgnoreCase);
                int vFalse = json.IndexOf("false", colon, StringComparison.OrdinalIgnoreCase);
                int semi = json.IndexOfAny(new[] { ',', '}', '\n' }, colon);
                bool Has(int v) { return v > 0 && (semi < 0 || v < semi); }
                if (Has(vTrue) && (!Has(vFalse) || vTrue < vFalse)) return true;
                if (Has(vFalse)) return false;
                return dflt;
            }
            catch { return dflt; }
        }

        /// <summary>从 JSON 文本里抠 "key":"value"（手写解析；缺失/空返回 null=跟随会话）。</summary>
        private static string ParseString(string json, string key)
        {
            try
            {
                int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
                if (i < 0) return null;
                int colon = json.IndexOf(':', i);
                if (colon < 0) return null;
                int open = json.IndexOf('"', colon);
                if (open < 0) return null;
                int close = json.IndexOf('"', open + 1);
                if (close < 0) return null;
                var v = json.Substring(open + 1, close - open - 1).Replace("\\\"", "\"");
                return v.Length == 0 ? null : v;
            }
            catch { return null; }
        }

        /// <summary>从 JSON 文本里抠 "key":数字（手写解析；缺失/坏值返回 dflt）。</summary>
        private static double ParseDouble(string json, string key, double dflt)
        {
            try
            {
                int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
                if (i < 0) return dflt;
                int colon = json.IndexOf(':', i);
                if (colon < 0) return dflt;
                int start = colon + 1;
                while (start < json.Length && char.IsWhiteSpace(json[start])) start++;
                int end = start;
                while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '.' || json[end] == '-' || json[end] == '+')) end++;
                double v;
                if (end > start && double.TryParse(json.Substring(start, end - start),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v))
                    return v;
                return dflt;
            }
            catch { return dflt; }
        }

        public SqlPaneSettings Load()
        {
            var s = new SqlPaneSettings();   // 默认：AI 关、补全开、AI 禁思考开、模型跟随会话
            try
            {
                if (File.Exists(_path))
                {
                    var json = File.ReadAllText(_path);
                    if (!string.IsNullOrEmpty(json))
                    {
                        s.AiSuggestions = ParseBool(json, "aiSuggestions", false);
                        s.CompletionEnabled = ParseBool(json, "completionEnabled", true);
                        s.GhostModelKey = ParseString(json, "ghostModelKey");
                        s.GhostModelVariant = ParseString(json, "ghostModelVariant");
                        s.GhostDisableThinking = ParseBool(json, "ghostDisableThinking", true);
                        var fam = ParseString(json, "editorFontFamily");
                        if (!string.IsNullOrWhiteSpace(fam)) s.EditorFontFamily = fam;
                        s.EditorFontSize = ParseDouble(json, "editorFontSize", s.EditorFontSize);
                        s.TreeCollapsed = ParseBool(json, "treeCollapsed", false);
                        var tw = ParseDouble(json, "treeWidth", s.TreeWidth);
                        if (tw >= 160 && tw <= 1000) s.TreeWidth = tw;
                        s.HistoryCollapsed = ParseBool(json, "historyCollapsed", false);
                        var hh = ParseDouble(json, "historyHeight", s.HistoryHeight);
                        if (hh >= 80 && hh <= 600) s.HistoryHeight = hh;   // 值域钳制（照 treeWidth 先例）
                        s.RankByUsage = ParseBool(json, "rankByUsage", true);
                        s.HoverInfo = ParseBool(json, "hoverInfo", true);
                        s.SnippetsEnabled = ParseBool(json, "snippetsEnabled", true);
                        s.LintEnabled = ParseBool(json, "lintEnabled", true);
                        s.LintStrict = ParseBool(json, "lintStrict", false);
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save(SqlPaneSettings settings)
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                Func<string, string> Esc = v => string.IsNullOrEmpty(v) ? "" : v.Replace("\"", "\\\"");
                File.WriteAllText(_path, "{\"aiSuggestions\":" + (settings != null && settings.AiSuggestions ? "true" : "false")
                    + ",\"completionEnabled\":" + (settings == null || settings.CompletionEnabled ? "true" : "false")
                    + ",\"ghostDisableThinking\":" + (settings == null || settings.GhostDisableThinking ? "true" : "false")
                    + ",\"ghostModelKey\":\"" + (settings != null ? Esc(settings.GhostModelKey) : "") + "\""
                    + ",\"ghostModelVariant\":\"" + (settings != null ? Esc(settings.GhostModelVariant) : "") + "\""
                    + ",\"editorFontFamily\":\"" + Esc(settings != null ? settings.EditorFontFamily : null) + "\""
                    + ",\"editorFontSize\":" + (settings != null && settings.EditorFontSize > 0
                        ? settings.EditorFontSize.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "12.5")
                    + ",\"treeCollapsed\":" + (settings != null && settings.TreeCollapsed ? "true" : "false")
                    + ",\"treeWidth\":" + (settings != null && settings.TreeWidth >= 160
                        ? settings.TreeWidth.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "230")
                    + ",\"historyCollapsed\":" + (settings != null && settings.HistoryCollapsed ? "true" : "false")
                    + ",\"historyHeight\":" + (settings != null && settings.HistoryHeight >= 80
                        ? settings.HistoryHeight.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "180")
                    + ",\"rankByUsage\":" + (settings == null || settings.RankByUsage ? "true" : "false")
                    + ",\"hoverInfo\":" + (settings == null || settings.HoverInfo ? "true" : "false")
                    + ",\"snippetsEnabled\":" + (settings == null || settings.SnippetsEnabled ? "true" : "false")
                    + ",\"lintEnabled\":" + (settings == null || settings.LintEnabled ? "true" : "false")
                    + ",\"lintStrict\":" + (settings != null && settings.LintStrict ? "true" : "false")
                    + "}");
            }
            catch { }   // 写盘失败静默（内存态照常生效——设置丢失不致命）
            // 功能开关广播（布局写盘不广播）：首写只记基线，之后真变化才发——多面板同步。
            var sig = FeatureSignature(settings);
            if (_lastFeatureSignature != null && !string.Equals(sig, _lastFeatureSignature, StringComparison.Ordinal))
            {
                var h = FeatureChanged;
                if (h != null)
                {
                    var copy = new SqlPaneSettings
                    {
                        CompletionEnabled = settings == null || settings.CompletionEnabled,
                        RankByUsage = settings == null || settings.RankByUsage,
                        HoverInfo = settings == null || settings.HoverInfo,
                        SnippetsEnabled = settings == null || settings.SnippetsEnabled,
                        LintEnabled = settings == null || settings.LintEnabled,
                        LintStrict = settings != null && settings.LintStrict,
                        AiSuggestions = settings != null && settings.AiSuggestions,
                        GhostModelKey = settings != null ? settings.GhostModelKey : null,
                        GhostModelVariant = settings != null ? settings.GhostModelVariant : null,
                        GhostDisableThinking = settings == null || settings.GhostDisableThinking,
                    };
                    try { h(copy); } catch { }
                }
            }
            _lastFeatureSignature = sig;
        }

        /// <summary>测试专用：重置功能签名基线（避免上一用例的签名让本用例首写误广播）。</summary>
        internal void ResetFeatureSignatureForTests() { _lastFeatureSignature = null; }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using WinAgent.Core.Services;
using WinAgent.Configuration;

namespace WinAgent.Services
{
    public static class Lang
    {
        private static Dictionary<string, string> _strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static string _loadedCulture;
        private static bool _initialized;
        private static readonly string LangDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "WinAgent", "lang");

        private static readonly string[] SupportedCultures = { "", "en", "zh-CN" };

        /// <summary>语言版本键：嵌入与外置 json 都用它做升级门控，见 IsExternalFileCurrent。</summary>
        private const string VersionKey = "_langVersion";

        /// <summary>
        /// 生效语言。读取即保证已初始化：此前只有 Program.InitCommon 显式调用一次 Initialize()，
        /// 任何先于它的 CurrentCulture 读取都会静默拿到 "en"（"en" 不是配置值，只是未初始化时的兜底），
        /// 由此把英文 culture 灌进聊天外观，实时工具卡标题被固化成英文且不自愈。
        /// </summary>
        public static string CurrentCulture
        {
            get
            {
                if (!_initialized) SyncWithConfig();
                return _loadedCulture ?? "en";
            }
        }

        public static void Initialize()
        {
            if (_initialized) return;
            SyncWithConfig();
        }

        /// <summary>
        /// 以配置为唯一真源：按 UI 语言（空 = 跟随系统 UI 语言）确保字典已加载，并返回生效 culture。
        /// 幂等——设置页保存语言时 SetLanguage 已先 LoadLanguage，这里不会重复加载。
        /// 调用方（主窗 ApplyTheme / 会话回放 / 轨迹面板）不再依赖 "谁先初始化" 这个隐式前提。
        /// </summary>
        public static string SyncWithConfig()
        {
            var configured = ConfigStore.Load()?.UICulture;
            var target = string.IsNullOrWhiteSpace(configured)
                ? ResolveCulture(CultureInfo.CurrentUICulture.Name)
                : ResolveCulture(configured);

            if (!_initialized)
            {
                _initialized = true;
                LoadLanguage(target);
            }
            else if (!string.Equals(_loadedCulture, target, StringComparison.OrdinalIgnoreCase))
            {
                LoadLanguage(target);
            }

            return _loadedCulture ?? target;
        }

        public static string ResolveCulture(string cultureName)
        {
            if (string.IsNullOrEmpty(cultureName)) return "en";
            if (cultureName.ToLowerInvariant().StartsWith("zh")) return "zh-CN";
            return "en";
        }

        public static void LoadLanguage(string culture)
        {
            var normalizedCulture = string.IsNullOrWhiteSpace(culture) ? "en" : culture;

            var filePath = Path.Combine(LangDir, normalizedCulture + ".json");
            if (File.Exists(filePath))
            {
                try
                {
                    var json = File.ReadAllText(filePath, Encoding.UTF8);
                    var dict = DeserializeLanguageMap(json);
                    if (dict.Count > 0 && IsExternalFileCurrent(dict, normalizedCulture))
                    {
                        _strings = dict;
                        _loadedCulture = normalizedCulture;
                        return;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Failed to load language file '{filePath}': {ex.Message}");
                }
            }

            var embedded = LoadEmbedded(normalizedCulture);
            if (embedded.Count > 0)
            {
                _strings = embedded;
                _loadedCulture = normalizedCulture;
                return;
            }

            if (!string.Equals(normalizedCulture, "en", StringComparison.OrdinalIgnoreCase))
            {
                var enEmbedded = LoadEmbedded("en");
                if (enEmbedded.Count > 0)
                {
                    _strings = enEmbedded;
                    _loadedCulture = "en";
                    return;
                }
            }

            AppLogger.Warn($"No language entries loaded for culture '{normalizedCulture}'.");
        }

        public static string T(string key)
        {
            if (!_initialized) Initialize();
            if (_strings.TryGetValue(key, out var value))
                return value;
            return key;
        }

        public static string T(string key, params object[] args)
        {
            var template = T(key);
            try { return string.Format(template, args); }
            catch { return template; }
        }

        public static string[] GetSupportedCultures() => SupportedCultures;

        public static string GetDisplayName(string culture)
        {
            return culture switch
            {
                "" => "System Default",
                "en" => "English",
                "zh-CN" => "中文（简体）",
                _ => culture
            };
        }

        /// <summary>
        /// 外置语言文件版本门控：仅当其 _langVersion 与嵌入资源一致时才采用。
        /// 背景：老版本迁移（MigrateLegacyAppData）会在 %AppData%\WinAgent\lang 留下旧语言文件，
        /// 而外置文件存在时会整体替换嵌入资源（无逐键回退）——不门控的话，升级后新增的键
        /// 在这些机器上显示原始键名、改过的文案也永远不生效。
        /// 维护规则：凡修改嵌入 json 的键值或新增键，必须同步 bump 两份嵌入 json 的 _langVersion，
        /// 否则留有旧外置文件的用户看不到更新（旧文件被忽略、回落嵌入资源）。
        /// </summary>
        private static bool IsExternalFileCurrent(Dictionary<string, string> external, string culture)
        {
            var embedded = LoadEmbedded(culture);
            if (embedded.Count == 0)
                return true; // 嵌入资源缺失（异常场景）时维持旧行为：采用外置，避免语言整体丢失
            external.TryGetValue(VersionKey, out var externalVersion);
            embedded.TryGetValue(VersionKey, out var embeddedVersion);
            return string.Equals(externalVersion, embeddedVersion, StringComparison.Ordinal);
        }

        private static Dictionary<string, string> LoadEmbedded(string culture)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var assembly = typeof(Lang).Assembly;
            var resourceName = $"WinAgent.Resources.lang.{culture}.json";

            try
            {
                using (var stream = assembly.GetManifestResourceStream(resourceName))
                {
                    if (stream == null)
                    {
                        AppLogger.Warn($"Embedded language resource not found: {resourceName}");
                        return result;
                    }

                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        var json = reader.ReadToEnd();
                        return DeserializeLanguageMap(json);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to load embedded language '{resourceName}': {ex.Message}");
                return result;
            }
        }

        private static Dictionary<string, string> DeserializeLanguageMap(string json)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(json))
                return result;

            var serializer = new JavaScriptSerializer();
            var raw = serializer.Deserialize<Dictionary<string, object>>(json);
            if (raw == null)
                return result;

            foreach (var kv in raw)
            {
                if (kv.Value == null)
                    continue;

                result[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            return result;
        }
    }
}

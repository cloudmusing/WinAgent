using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace WinAgent.CommandCode.Plugin
{
    /// <summary>协议常量（蓝图 §7：CliVersion 等外化到 data/protocol.json，版本漂移只换 JSON）。</summary>
    internal sealed class ProtocolConfig
    {
        public string ApiUrl { get; set; }
        public string ApiBase { get; set; }
        public string CliVersion { get; set; }
    }

    /// <summary>
    /// data/ sidecar 读取（蓝图 §7）：优先安装包 data/ 文件，失败回落 DLL 内嵌同源末版快照
    ///（R2-6：同一份 JSON 双用 Content/EmbeddedResource，非空），再失败回落代码内常量
    ///（协议常量）——任何情况不向上抛异常（GetModelCatalog 契约纪律：不得抛异常）。
    /// 数据规范（不变量 7 + Phase 3 §2.3）：UTF-8 无 BOM 为准，读侧剥 BOM 容错；
    /// UTF-16/GBK 特征给明确错误文案（定位文件与原因）而非静默回落。
    /// 热更新（Phase 3 使命"改 JSON 即生效"）：protocol/models 每次访问现读不缓存。
    /// </summary>
    internal static class PluginData
    {
        private const string DefaultApiUrl = "https://api.commandcode.ai/alpha/generate";
        private const string DefaultApiBase = "https://api.commandcode.ai";
        private const string DefaultCliVersion = "1.74.3";

        private static string _dataDir;
        private static readonly object _gate = new object();

        /// <summary>宿主在 Initialize 时注入 DataDirectory（安装包内 data/ 的绝对路径）。</summary>
        public static void Init(string dataDirectory)
        {
            lock (_gate) _dataDir = dataDirectory;
        }

        /// <summary>协议常量（现读 sidecar：改 protocol.json 后新建的客户端即生效）。</summary>
        public static ProtocolConfig Protocol
        {
            get
            {
                lock (_gate) { return LoadProtocol(); }
            }
        }

        private static ProtocolConfig LoadProtocol()
        {
            // 1) sidecar
            var sidecar = TryReadJson(Path.Combine(_dataDir ?? "", "protocol.json"));
            if (sidecar != null)
            {
                var p = new ProtocolConfig
                {
                    ApiUrl = GetString(sidecar.Value, "api_url") ?? DefaultApiUrl,
                    ApiBase = GetString(sidecar.Value, "api_base") ?? DefaultApiBase,
                    CliVersion = GetString(sidecar.Value, "cli_version") ?? DefaultCliVersion,
                };
                if (sidecar.Value.TryGetProperty("cli_version", out var v) && v.ValueKind == JsonValueKind.String)
                    return p;
                PluginLog.Warn("[CommandCode] protocol.json 缺 cli_version，回落默认常量");
                return p;
            }
            // 2) 内嵌快照
            var embedded = TryReadEmbedded("protocol.json");
            if (embedded != null)
            {
                PluginLog.Warn("[CommandCode] data/protocol.json 不可用，使用内嵌快照");
                return new ProtocolConfig
                {
                    ApiUrl = GetString(embedded.Value, "api_url") ?? DefaultApiUrl,
                    ApiBase = GetString(embedded.Value, "api_base") ?? DefaultApiBase,
                    CliVersion = GetString(embedded.Value, "cli_version") ?? DefaultCliVersion,
                };
            }
            // 3) 代码常量兜底
            PluginLog.Warn("[CommandCode] protocol sidecar 与内嵌快照均不可用，使用内置常量");
            return new ProtocolConfig { ApiUrl = DefaultApiUrl, ApiBase = DefaultApiBase, CliVersion = DefaultCliVersion };
        }

        /// <summary>
        /// 模型目录：sidecar → 内嵌快照 → null（= 不提供目录，宿主报"该插件不提供模型目录"）。
        /// 任何情况不抛异常（契约纪律，评审 R1-4）。
        /// </summary>
        public static IReadOnlyList<Plugins.Abstractions.PluginModelInfo> LoadModels()
        {
            var source = TryReadJson(Path.Combine(_dataDir ?? "", "models.json"))
                         ?? TryReadEmbedded("models.json");
            if (source == null)
            {
                PluginLog.Error("[CommandCode] models.json（sidecar 与内嵌快照）均不可用——不提供模型目录");
                return null;
            }
            var root = source.Value;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("models", out var arr))
                root = arr;
            if (root.ValueKind != JsonValueKind.Array)
            {
                PluginLog.Error("[CommandCode] models.json 形状异常（非 models 数组）——不提供模型目录");
                return null;
            }
            var result = new List<Plugins.Abstractions.PluginModelInfo>();
            foreach (var item in root.EnumerateArray())
            {
                var id = GetString(item, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                result.Add(new Plugins.Abstractions.PluginModelInfo
                {
                    Id = id,
                    OwnedBy = GetString(item, "owned_by"),
                });
            }
            if (result.Count == 0)
            {
                PluginLog.Error("[CommandCode] models.json 为空——不提供模型目录");
                return null;
            }
            return result;
        }

        private static JsonElement? TryReadJson(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(_dataDir) || !File.Exists(path)) return null;
                var raw = File.ReadAllText(path).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                using var doc = JsonDocument.Parse(raw);
                return doc.RootElement.Clone();
            }
            catch (Exception ex)
            {
                PluginLog.Warn($"[CommandCode] 读取 {Path.GetFileName(path)} 失败: {ex.Message}");
                return null;
            }
        }

        private static JsonElement? TryReadEmbedded(string fileName)
        {
            try
            {
                var asm = typeof(PluginData).Assembly;
                using var stream = asm.GetManifestResourceStream(
                    "WinAgent.CommandCode.Plugin.data." + fileName);
                if (stream == null) return null;
                using var doc = JsonDocument.Parse(stream);
                return doc.RootElement.Clone();
            }
            catch (Exception ex)
            {
                PluginLog.Warn($"[CommandCode] 内嵌快照 {fileName} 读取失败: {ex.Message}");
                return null;
            }
        }

        private static string GetString(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.String
                ? el.GetString()
                : null;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Core.Plugins
{
    /// <summary>plugin.json 解析/校验错误。Kind 为原因码，调用方记录跳过（不崩宿主）。</summary>
    public sealed class PluginJsonException : Exception
    {
        public string Kind { get; }
        public PluginJsonException(string kind, string message) : base(message) { Kind = kind; }
    }

    /// <summary>plugin.json 解析结果：契约清单 + 两个仅存在于 plugin.json 的安装期字段（assembly/priority）。</summary>
    public sealed class PluginManifestParseResult
    {
        public PluginManifest Manifest { get; set; }
        public string Assembly { get; set; }
        public int Priority { get; set; } = 100;
    }

    /// <summary>
    /// plugin.json（安装清单，snake_case 字段与契约 PluginManifest 一一对应）解析与校验。
    /// 加载 DLL 前就能读（蓝图 §3.2）。数据规范：UTF-8 无 BOM 为准，读侧剥 BOM 容错（不变量 7）。
    /// </summary>
    public static class PluginJson
    {
        public const string FileName = "plugin.json";

        /// <summary>解析失败抛 PluginJsonException。</summary>
        public static PluginManifestParseResult Parse(string path)
        {
            string raw;
            try { raw = File.ReadAllText(path); }
            catch (Exception ex) { throw new PluginJsonException("read-failed", ex.Message); }
            raw = raw.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');

            JsonDocument doc;
            try { doc = JsonDocument.Parse(raw); }
            catch (Exception ex) { throw new PluginJsonException("bad-json", ex.Message); }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new PluginJsonException("bad-json", "根元素必须是 JSON 对象");

                var m = new PluginManifest
                {
                    Id = ReqString(root, "id"),
                    Name = ReqString(root, "name"),
                    Version = ReqString(root, "version"),
                    Author = OptString(root, "author"),
                    Description = OptString(root, "description"),
                    Homepage = OptString(root, "homepage"),
                    CredentialFiles = StrArray(root, "credential_files"),
                    ProviderHints = StrArray(root, "provider_hints"),
                };
                if (!root.TryGetProperty("contract_major", out var cmEl) || !cmEl.TryGetInt32(out var contractMajor))
                    throw new PluginJsonException("missing-field", "contract_major 必填(int)");
                m.ContractMajor = contractMajor;

                var assembly = ReqString(root, "assembly");
                if (assembly.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || assembly.IndexOf("..", StringComparison.Ordinal) >= 0
                    || !assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    throw new PluginJsonException("invalid-assembly-field", "assembly 必须是纯文件名(*.dll，禁路径分隔符): " + assembly);

                var priority = 100;
                if (root.TryGetProperty("priority", out var prEl)
                    && (!prEl.TryGetInt32(out priority) || priority < 0 || priority > 1000000))
                    throw new PluginJsonException("invalid-priority", "priority 必须是 0~1000000 的整数");

                // 凭据声明校验（拒载级，蓝图 §4：仅 ~/ 开头相对路径；绝对路径/..//UNC 拒载）
                foreach (var p in m.CredentialFiles)
                    if (NormalizeDeclaredPath(p) == null)
                        throw new PluginJsonException("invalid-credential-declaration",
                            "凭据路径仅支持 ~/ 开头的相对路径(拒绝绝对路径/../UNC/盘符): " + p);

                return new PluginManifestParseResult { Manifest = m, Assembly = assembly, Priority = priority };
            }
        }

        /// <summary>
        /// 凭据声明路径归一（声明与请求两侧同一函数；Phase 2 §3.1 canonicalize）：
        /// 仅接受 "~/" 开头；统一斜杠、压缩重复分隔符、去尾斜杠；段内折叠 "."、裁剪尾随空格/点
        /// （WinFS 等价形态）、禁 ".." 与 ":"（盘符/ADS/备用流）；返回小写（WinFS 大小写不敏感）。
        /// 非法返回 null。
        /// </summary>
        public static string NormalizeDeclaredPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var t = path.Trim().Replace('\\', '/');
            while (t.Contains("//")) t = t.Replace("//", "/");
            t = t.TrimEnd('/');
            if (t.Length < 3 || !t.StartsWith("~/", StringComparison.Ordinal)) return null;
            var rel = t.Substring(2);
            if (rel.Length == 0) return null;
            var kept = new List<string>();
            foreach (var rawSeg in rel.Split('/'))
            {
                if (rawSeg == ".") continue;          // "." 段折叠（先于尾随裁剪——TrimEnd 会把 "." 吃成空段）
                var seg = rawSeg.TrimEnd(' ', '.');   // WinFS：尾随空格/点在文件名里不成立，等价折叠
                if (seg.Length == 0) return null;     // 空段（含整段皆为点/空格、"." 变体的折叠残余）
                if (seg == "..") return null;         // 禁穿越
                if (seg.IndexOf(':') >= 0) return null; // 盘符 / ADS 分隔符
                kept.Add(seg);
            }
            if (kept.Count == 0) return null;
            return "~/" + string.Join("/", kept).ToLowerInvariant();
        }

        private static string ReqString(JsonElement root, string name)
        {
            if (root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
            throw new PluginJsonException("missing-field", name + " 必填(非空字符串)");
        }

        private static string OptString(JsonElement root, string name)
        {
            if (root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
                return el.GetString();
            return null;
        }

        private static List<string> StrArray(JsonElement root, string name)
        {
            var list = new List<string>();
            if (root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Array)
                foreach (var item in el.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var s = item.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
                    }
            return list;
        }
    }
}

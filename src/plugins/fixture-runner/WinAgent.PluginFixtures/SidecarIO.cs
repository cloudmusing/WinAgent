using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace WinAgent.PluginFixtures
{
    /// <summary>
    /// sidecar/夹具 JSON 读写纪律（Phase 3 §2.3）：
    /// - 写侧原子：temp + File.Replace（读者永远见完整文件）
    /// - 一律 UTF-8 无 BOM（写侧 Utf8Encoding(false)；本仓 PowerShell BOM 前科，评审 R2-风5）
    /// - 读侧剥 BOM 容错；检测 UTF-16/GBK 特征给明确错误（定位文件与原因）而非静默回落
    /// - schema 校验只断言必需键，容忍未知字段（向前兼容）
    /// </summary>
    public static class SidecarIO
    {
        /// <summary>读 UTF-8 无 BOM JSON（剥 BOM 容错；UTF-16/GBK 特征 → 明确异常定位文件）。</summary>
        public static JsonDocument ReadJson(string path)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception ex) { throw new InvalidOperationException($"读取失败 {path}: {ex.Message}", ex); }
            DetectBadEncoding(path, bytes);

            var raw = new UTF8Encoding(false).GetString(bytes);
            raw = raw.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');

            try { return JsonDocument.Parse(raw); }
            catch (JsonException ex)
            {
                throw new InvalidOperationException(
                    $"{path} 不是有效 JSON（PowerShell 5.1 Out-File 默认 UTF-16/GBK？请用 UTF-8 无 BOM 重写）: {ex.Message}", ex);
            }
        }

        /// <summary>UTF-16（BOM/NUL 字节特征）与非 UTF-8（GBK 高位字节→U+FFFD 替换符）字节级检测——
        /// 命中即明确报错（UTF-8 解码吞 NUL 的字符级检查检不出来，评审 Phase 3 §2.3）。</summary>
        private static void DetectBadEncoding(string path, byte[] bytes)
        {
            if (bytes.Length == 0) return;

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF)
                throw BadEncoding(path, "UTF-16（检测到 BOM FF FE / FE FF）");

            // UTF-16 无 BOM：偶发大量 NUL 字节（ASCII 字符的高位字节）
            var probeLen = Math.Min(bytes.Length, 1024);
            var nul = 0;
            for (int i = 0; i < probeLen; i++) if (bytes[i] == 0) nul++;
            if (nul > probeLen / 8)
                throw BadEncoding(path, "疑似 UTF-16 无 BOM（检测到大量 NUL 字节）");

            // GBK/ANSI：合法 UTF-8 里不会出现的字节序列 → 解码产生 U+FFFD
            var decoded = new UTF8Encoding(false, throwOnInvalidBytes: false).GetString(bytes, 0, probeLen);
            var replacementCount = 0;
            for (int i = 0; i < decoded.Length; i++) if (decoded[i] == '\uFFFD') replacementCount++;
            if (replacementCount > 2)
                throw BadEncoding(path, $"疑似非 UTF-8 编码（GBK/ANSI？检测到 {replacementCount} 处非法 UTF-8 字节）");
        }

        private static InvalidOperationException BadEncoding(string path, string what) =>
            new InvalidOperationException(
                $"{path} 是{what}——请以 UTF-8 无 BOM 保存" +
                "（PowerShell 用 [IO.File]::WriteAllText($p, $s)（默认无 BOM）而非 Out-File）");

        /// <summary>原子写 UTF-8 无 BOM JSON（temp + File.Replace；Phase 3 §2.3 写侧规范）。</summary>
        public static void WriteJsonAtomic(string path, string jsonContent)
        {
            var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                File.WriteAllText(tmp, jsonContent, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        public static string GetTimeString(JsonElement el, string name, string fallback = null) =>
            el.ValueKind == JsonValueKind.Object
            && el.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : fallback;

        public static int GetInt(JsonElement el, string name, int fallback)
        {
            if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v))
            {
                if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
                if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var s)) return s;
            }
            return fallback;
        }
    }

    /// <summary>
    /// 匹配器词汇与比较语义（Phase 3 §3.5）：
    /// 字面值=eq；{"re": 正则}；"&lt;any&gt;"=跳过；"${key}"=从 sidecar 引用（${cli_version} 等）
    /// ——改 sidecar 后旧夹具仍绿（消灭"改 JSON 后跟着改 N 个夹具"回退）。
    /// 匹配=字段子集+白名单：matcher 未列出的字段不比对；对象递归子集，数组等长逐项。
    /// </summary>
    public static class Matcher
    {
        /// <summary>matcher 节点（任意 JsonElement 形态）对 actual 的子集匹配。
        /// refs = sidecar 引用解析表（每次运行自加载传入——static 表在多插件并发校验时互相污染，
        /// 实测触发过 commandcode 的 ${cli_version} 被 zen 的引用表覆盖 → 假红）。</summary>
        public static bool Matches(JsonElement expected, JsonElement actual, List<string> mismatches, string path,
            IReadOnlyDictionary<string, string> refs)
        {
            // 匹配器特殊形态（仅标量位置）
            if (expected.ValueKind == JsonValueKind.String)
            {
                var s = expected.GetString();
                if (s == "<any>") return true;
                if (s != null && s.StartsWith("${", StringComparison.Ordinal) && s.EndsWith("}", StringComparison.Ordinal))
                {
                    var key = s.Substring(2, s.Length - 3);
                    if (refs != null && refs.TryGetValue(key, out var refValue))
                        return string.Equals(refValue, actual.ToString(), StringComparison.Ordinal)
                            ? true : Fail(mismatches, path, s + "(=" + refValue + ")", actual);
                    return Fail(mismatches, path,
                        "sidecar 引用 " + s + " 无法解析（data/ 下侧车文件缺失该键或文件未拷完整——" +
                        "插件正在安装/恢复中？稍后重开设置页重验）", actual);
                }
                if (actual.ValueKind == JsonValueKind.String)
                    return string.Equals(s, actual.GetString(), StringComparison.Ordinal)
                        ? true : Fail(mismatches, path, s, actual);
                return Fail(mismatches, path, s, actual);
            }
            if (expected.ValueKind == JsonValueKind.Object)
            {
                // {"re": "..."} 正则匹配器
                if (expected.TryGetProperty("re", out var reProp) && reProp.ValueKind == JsonValueKind.String)
                {
                    var pattern = reProp.GetString();
                    var target = actual.ValueKind == JsonValueKind.String ? actual.GetString() : actual.ToString();
                    try
                    {
                        return System.Text.RegularExpressions.Regex.IsMatch(target ?? "", pattern)
                            ? true : Fail(mismatches, path, "/" + pattern + "/", actual);
                    }
                    catch (ArgumentException ex)
                    {
                        return Fail(mismatches, path, "无效正则 " + pattern + "（" + ex.Message + "）", actual);
                    }
                }
                if (actual.ValueKind != JsonValueKind.Object)
                    return Fail(mismatches, path, "对象", actual);
                foreach (var prop in expected.EnumerateObject())
                {
                    if (!actual.TryGetProperty(prop.Name, out var child))
                        return Fail(mismatches, path + "." + prop.Name, "存在", JsonDocument.Parse("\"<缺失>\"").RootElement);
                    if (!Matches(prop.Value, child, mismatches, path + "." + prop.Name, refs)) return false;
                }
                return true;
            }
            // 其余标量/数组：JSON 原生相等（数值按原始文本比，bool/number/null）
            if (expected.ValueKind == JsonValueKind.Number && actual.ValueKind == JsonValueKind.Number)
                return string.Equals(expected.GetRawText(), actual.GetRawText(), StringComparison.Ordinal)
                    ? true : Fail(mismatches, path, expected.GetRawText(), actual);
            if (expected.ValueKind == JsonValueKind.True || expected.ValueKind == JsonValueKind.False)
                return expected.ValueKind == actual.ValueKind
                    ? true : Fail(mismatches, path, expected.GetRawText(), actual);
            if (expected.ValueKind == JsonValueKind.Array)
            {
                if (actual.ValueKind != JsonValueKind.Array || actual.GetArrayLength() != expected.GetArrayLength())
                    return Fail(mismatches, path, "数组长度 " + expected.GetArrayLength(), actual);
                var i = 0;
                foreach (var expItem in expected.EnumerateArray())
                {
                    if (!Matches(expItem, actual[i], mismatches, path + "[" + i + "]", refs)) return false;
                    i++;
                }
                return true;
            }
            if (expected.ValueKind == JsonValueKind.Null)
                return actual.ValueKind == JsonValueKind.Null ? true : Fail(mismatches, path, "null", actual);
            return Fail(mismatches, path, expected.ToString(), actual);
        }

        private static bool Fail(List<string> mismatches, string path, string expectedText, JsonElement actual)
        {
            mismatches.Add($"{path}: 期望 {expectedText}，实得 {Truncate(actual)}");
            return false;
        }

        private static string Truncate(JsonElement el)
        {
            var s = el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
            if (s == null) s = "<null>";
            return s.Length > 80 ? s.Substring(0, 80) + "…" : s;
        }
    }
}

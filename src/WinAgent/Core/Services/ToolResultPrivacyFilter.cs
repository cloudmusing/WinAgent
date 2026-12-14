using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 隐私过滤引擎（ADR v4 两档架构：full / encrypt）。
    /// 在工具结果回传给 LLM 前，根据隐私级别脱敏。本地视图（UI）不受影响。
    ///
    /// 两档语义：
    ///   full    → raw（原样回传，不过滤）
    ///   encrypt → 全加密：非数字非日期文字 → SYN_N；PII（手机/身份证/银行卡）也 SYN 化；
    ///             列名/结构字段保留；行数不缩水。所有旧值(schema/anonymous/standard)自动兼容映射到 encrypt。
    ///
    /// 两个处理位置：
    ///   - 执行工具(JS)：脱敏已在工具层由 ValueAnonymizer + ReportCapture 完成（对象层）。
    ///     本过滤器只负责提取 report.aliases → out aliasMapJson（本地通道），并从 LLM 视图剥离 aliases。
    ///   - 读取工具(read_range 等)：在本过滤器用 ValueAnonymizer 做文本层脱敏（JSON/Markdown）。
    ///
    /// 关键不变量：
    ///   真实值→SYN_N 的别名映射表本身是敏感数据，绝不出现在 LLM 视图里。
    ///   report.aliases 必须在返回 LLM 视图前剥离；映射通过 out aliasMapJson 走本地通道。
    /// </summary>
    public static class ToolResultPrivacyFilter
    {
        // ── 读取类工具集合：返回值中含单元格原始数据，需要文本层脱敏 ──
        private static readonly HashSet<string> ReadTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "excel_read_range", "excel_read_range_data",
            "excel_get_cell", "excel_get_used_range",
            "excel_get_comments",
            "excel_describe_sheet", "excel_get_validation",
            "excel_get_unique_values", "excel_search", "excel_find_last_cell",
            "excel_get_merged_cells",
            // WS2：被抑制弹窗文本可能拼入单元格值（用户宏 MsgBox 显示数据），走读取类脱敏管道
            "excel_get_suppressed_dialogs",
            // run_javascript 的 console.log 输出原文（ExcelMcpGui 版无 ReportCapture 预脱敏）
            // 按读取类处理而非执行类
        };

        // ── 执行类工具集合：输出由模型代码决定，脱敏已在工具层完成 ──
        private static readonly HashSet<string> ExecutionTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "excel_run_javascript", "excel_eval", "excel_run_vba", "excel_eval_vba",
        };

        // 读取工具 JSON 结果中承载单元格值的数据字段（这些字段内的字符串值需 LABEL 化）。
        // headers/columnTypes 等结构字段不在其中——列名保留。
        private static readonly string[] JsonDataFields =
        {
            "data",          // read_range(format=json) / read_range_data(values|formulas)
            "sampleData",    // describe_sheet 样本
            "columnSamples",
            "preview",       // get_used_range 预览
            "uniqueValues",  // get_unique_values
            "matches",       // find
            "comments",      // get_comments 文本
            "mergedCells",   // get_merged_cells（含合并值）
            "dialogs"        // get_suppressed_dialogs 弹窗文本（title/text/origin 均可能含单元格值）
        };

        /// <summary>
        /// 过滤工具结果，生成 LLM 安全的字符串（无别名映射，仅去标识文本）。
        /// 兼容旧调用方；不需要别名映射时使用。
        /// </summary>
        public static string Filter(string toolName, string rawResult, string privacyLevel, bool isError)
        {
            return FilterCore(toolName, rawResult, privacyLevel, isError, out _, null).text;
        }

        /// <summary>
        /// 过滤工具结果，同时返回去标识文本（LLM 视图）和别名映射 JSON（仅本地还原用）。
        /// aliasMapJson 形如 {"真实值":"SYN_1",...}，为空时返回 null。
        /// 调用方（AgentLoop）应把 aliasMapJson 只写入本地 UI 通道，永不写入 LLM 通道。
        /// </summary>
        public static string Filter(string toolName, string rawResult, string privacyLevel,
            bool isError, out string aliasMapJson)
        {
            var r = FilterCore(toolName, rawResult, privacyLevel, isError, out var map, null);
            aliasMapJson = map != null && map.Count > 0 ? BuildAliasesJson(map) : null;
            return r.text;
        }

        /// <summary>
        /// P0-9 重载:接受会话级单例 anonymizer,使跨工具调用的 SYN_N 编号连续。
        /// anonymizer=null 时回退到 per-call new(兼容旧行为,旧调用方与单测无需改)。
        /// </summary>
        public static string Filter(string toolName, string rawResult, string privacyLevel,
            bool isError, out string aliasMapJson, ValueAnonymizer anonymizer)
        {
            var r = FilterCore(toolName, rawResult, privacyLevel, isError, out var map, anonymizer);
            aliasMapJson = map != null && map.Count > 0 ? BuildAliasesJson(map) : null;
            return r.text;
        }

        // ── 内部统一入口：返回 (去标识文本, 别名映射表) ──
        private static (string text, Dictionary<string, string> aliasMap) FilterCore(
            string toolName, string rawResult, string privacyLevel, bool isError,
            out Dictionary<string, string> aliasMap, ValueAnonymizer sessionAnonymizer)
        {
            aliasMap = null;

            // raw 模式（full）：不做任何过滤
            if (IsRawMode(privacyLevel))
                return (rawResult, null);

            // 错误结果也需要过滤（错误信息中可能包含工作簿内容）
            if (isError)
                return (FilterError(rawResult), null);

            string action;
            string result;

            if (ReadTools.Contains(toolName))
            {
                result = FilterReadTool(toolName, rawResult, out action, out aliasMap, sessionAnonymizer);
            }
            else if (ExecutionTools.Contains(toolName))
            {
                result = FilterExecutionTool(toolName, rawResult, out action, out aliasMap, sessionAnonymizer);
            }
            else
            {
                // 非读取/执行类工具（如 list_workbooks, get_selection, write_range 等）：
                // 写入类工具的返回通常是操作确认，不含原始数据值，原样返回
                result = rawResult;
                action = "passthrough";
            }

            AppLogger.Info($"[ToolResultFilter] {toolName} mode={(IsRawMode(privacyLevel) ? "raw" : "encrypt")} action={action}");
            return (result, aliasMap);
        }

        /// <summary>full 为 raw 模式；其他全部(schema/anonymous/standard/encrypt)为 encrypt 模式。</summary>
        public static bool IsRawMode(string privacyLevel)
        {
            return privacyLevel == "full" || string.IsNullOrEmpty(privacyLevel);
        }

        /// <summary>
        /// 判断执行工具结果是否需要在截断前过滤（encrypt 需要：提取 report.aliases 必须在完整文本上）。
        /// </summary>
        public static bool RequiresRawExecutionFiltering(string toolName, string privacyLevel)
        {
            return ExecutionTools.Contains(toolName) && !IsRawMode(privacyLevel);
        }

        /// <summary>
        /// 读取工具在 encrypt 模式下需在完整 raw 上脱敏（保留结构字段、避免截断破坏 JSON）。
        /// </summary>
        public static bool RequiresRawReadFiltering(string toolName, string privacyLevel)
        {
            return ReadTools.Contains(toolName) && !IsRawMode(privacyLevel);
        }

        // ── 还原类工具集合（2026-09-14 子智能体一期）──
        // 结果是 LLM 生成文本（子智能体报告），SYN_N 已按会话视图内嵌其中：
        // 不需要正向脱敏（不是原始 Excel 数据），需要反向还原 UI 视图 + 输出子 run
        // 别名增量（PrivacyPipeline.TakeAliasMapDelta）。见 ApplyToToolResult 还原分支。
        // 2026-10-02 P2 补 "depute_exploration"——改名时此处漏改，新名调用不进还原分支
        // （encrypt 模式下 UI 视图不还原 SYN_N、不输出别名增量）。旧名条目保留供历史会话。
        private static readonly HashSet<string> RestoreTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "excel_depute_exploration",
            "depute_exploration"
        };

        /// <summary>该工具的结果走"还原分支"：截断透传 LLM 视图 + RestoreText 还原 UI 视图 + 别名增量输出。</summary>
        public static bool RequiresRestoreBranch(string toolName)
        {
            return RestoreTools.Contains(toolName);
        }

        // ═══════════════════════════════════════════════════════════════
        // 读取工具过滤（encrypt：文本层全加密，行数不缩水）
        // ═══════════════════════════════════════════════════════════════

        private static string FilterReadTool(string toolName, string rawResult,
            out string action, out Dictionary<string, string> aliasMap, ValueAnonymizer sessionAnonymizer)
        {
            aliasMap = null;
            // P0-9:优先用会话级单例(编号跨调用连续);无则 per-call new(兼容旧行为/单测)。
            var anonymizer = sessionAnonymizer ?? new ValueAnonymizer(true);

            // JSON 格式的工具结果（read_range, read_range_data, get_cell 等）
            string jsonFiltered = anonymizer.AnonymizeJsonValues(rawResult, JsonDataFields);

            // Markdown 格式的工具结果（read_range 返回的 Markdown 表格）
            // 仅当不像 JSON 时才走 Markdown（避免 JSON 被误判为 Markdown）
            string trimmed = rawResult.TrimStart();
            bool looksLikeJson = trimmed.StartsWith("{") || trimmed.StartsWith("[");
            string result;
            if (looksLikeJson)
            {
                result = jsonFiltered;
                action = "encrypted-json";
            }
            else if (rawResult.Contains("// Sheet:") || rawResult.Contains("|"))
            {
                result = anonymizer.AnonymizeMarkdown(rawResult);
                action = "encrypted-markdown";
            }
            else
            {
                // 纯文本：自由文本加密
                result = anonymizer.AnonymizeFreeText(rawResult);
                action = "encrypted-text";
            }

            aliasMap = ExtractMap(anonymizer);
            return result;
        }

        // ═══════════════════════════════════════════════════════════════
        // 执行工具过滤（encrypt：提取 report.aliases，剥离后返回 LLM 视图）
        // ═══════════════════════════════════════════════════════════════

        private static string FilterExecutionTool(string toolName, string rawResult,
            out string action, out Dictionary<string, string> aliasMap, ValueAnonymizer sessionAnonymizer)
        {
            aliasMap = null;
            action = "passthrough";

            // excel_run_javascript：脱敏已在工具层（ReportCapture + console.log）完成。
            // 这里只负责提取 report.aliases → aliasMap，并从 LLM 视图剥离 aliases 字段。
            if (toolName == "excel_run_javascript")
            {
                string extracted = ExtractAndStripAliases(rawResult, out aliasMap);
                if (extracted != rawResult)
                    action = "aliases-stripped";
                return extracted;
            }

            // 业务失败 JSON（success:false）携带的是 VBA 运行时错误描述
            // （如"类型不匹配|13"、"下标越界"），属 VBA 语言/系统的技术信息而非工作簿数据，
            // 透传给 LLM 用于诊断。
            if (LooksLikeFailedResultJson(rawResult))
            {
                action = "passthrough-error";
                return rawResult;
            }

            // eval/eval_vba/run_vba 成功路径:按调用方显式声明的 privacyHint 分流(显式契约,不再靠形态猜测)。
            //   diagnostic:AI 声明本次是读对象模型属性/布尔/地址用于诊断 → passthrough(明文,便于 AI 看清)
            //   data(默认):AI 声明本次是读单元格值 → result 走结构化脱敏(像 ReadTools,人名/手机号等 PII LABEL 化)
            // run_vba 成功返回 {"success":true} 无 result 字段,privacyHint=diagnostic 时也直接 passthrough。
            // 旧方案曾用"形态白名单"(布尔/地址/诊断串正则)猜测内容,有 4 个漏洞(手机号放行/伪地址/=号绕过/中文技术词),
            // 现改为显式契约:AI 声明意图,过滤器不再猜测。默认 data 保守脱敏——宁可误加密也不漏密。
            if (TryGetPrivacyHint(rawResult, out bool isDiagnostic) && isDiagnostic)
            {
                action = "passthrough-diagnostic";
                // 剥离 privacyHint 字段(它是内部协议字段,不应进 LLM 视图)。
                return StripPrivacyHint(rawResult);
            }

            // data 路径:对 result 做结构化脱敏(成功 result 是单元格值或数组)。
            string dataFiltered = FilterVbaDataResult(rawResult, sessionAnonymizer, out aliasMap);
            if (dataFiltered != null)
            {
                action = aliasMap != null && aliasMap.Count > 0 ? "encrypted-data" : "passthrough-data";
                return dataFiltered;
            }

            // run_vba 成功路径:返回 {"success":true}(无 result 字段) → FilterVbaDataResult 返回 null。
            // 此时走兜底 AnonymizeFreeText 会把 success/true 当文字片段 LABEL 化成 {"SYN_1":SYN_2},
            // LLM 无法判断成功与否且浪费 label。run_vba 成功无数据,直接 passthrough。
            if (toolName == "excel_run_vba" && LooksLikeSuccessOnlyJson(rawResult))
            {
                action = "passthrough-success";
                return rawResult;
            }

            // 兜底:无法解析(JSON 异常/非对象)回退到保守盲脱敏,保证不漏 PII。
            var fallbackAnon = sessionAnonymizer ?? new ValueAnonymizer(true);
            string fallbackResult = fallbackAnon.AnonymizeFreeText(rawResult);
            var fallbackMap = ExtractMap(fallbackAnon);
            action = fallbackMap != null ? "encrypted-fallback" : "passthrough-fallback";
            aliasMap = fallbackMap;
            return fallbackResult;
        }

        /// <summary>检测是否为纯成功确认 JSON(只有 success:true,无 result 等数据字段)。run_vba 成功路径。</summary>
        private static bool LooksLikeSuccessOnlyJson(string rawResult)
        {
            if (string.IsNullOrEmpty(rawResult) || rawResult[0] != '{') return false;
            try
            {
                using var doc = JsonDocument.Parse(rawResult);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!root.TryGetProperty("success", out var s) || s.ValueKind != JsonValueKind.True) return false;
                // 仅含 success(可能含 sheetName,但绝不含 result/data 等数据字段)
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Name == "success" || prop.Name == "sheetName") continue;
                    return false;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>解析 rawResult 的 privacyHint 字段。返回 false 表示非合法 JSON 或无该字段。</summary>
        private static bool TryGetPrivacyHint(string rawResult, out bool isDiagnostic)
        {
            isDiagnostic = false;
            if (string.IsNullOrEmpty(rawResult) || rawResult[0] != '{') return false;
            try
            {
                using var doc = JsonDocument.Parse(rawResult);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                if (!doc.RootElement.TryGetProperty("privacyHint", out var hint)) return false;
                if (hint.ValueKind != JsonValueKind.String) return false;
                isDiagnostic = string.Equals(hint.GetString(), "diagnostic", StringComparison.OrdinalIgnoreCase);
                return true;
            }
            catch { return false; }
        }

        /// <summary>剥离 privacyHint 字段(内部协议字段,不进 LLM 视图)。解析失败则原样返回。</summary>
        private static string StripPrivacyHint(string rawResult)
        {
            try
            {
                using var doc = JsonDocument.Parse(rawResult);
                using var ms = new System.IO.MemoryStream();
                using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Name == "privacyHint") continue;  // 剥离
                        prop.WriteTo(writer);
                    }
                    writer.WriteEndObject();
                }
                return System.Text.Encoding.UTF8.GetString(ms.ToArray());
            }
            catch { return rawResult; }
        }

        /// <summary>
        /// data 路径:对 eval/eval_vba 成功 result 做结构化脱敏(单元格值视为 PII)。
        /// result 可能是标量(字符串单元格值)或数组 {"isArray":true,"data":[...]}。
        /// 字符串值走 AnonymizeStringValue(含 PII 号码优先识别),数字/布尔/null 保留。
        /// 返回 null 表示无法处理(调用方回退到盲脱敏)。
        /// </summary>
        private static string FilterVbaDataResult(string rawResult, ValueAnonymizer sessionAnonymizer,
            out Dictionary<string, string> aliasMap)
        {
            aliasMap = null;
            if (string.IsNullOrEmpty(rawResult) || rawResult[0] != '{') return null;
            try
            {
                using var doc = JsonDocument.Parse(rawResult);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                if (!root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
                    return null;
                if (!root.TryGetProperty("result", out var resultEl))
                    return null;  // 无 result(run_vba),交给上游处理

                var anonymizer = sessionAnonymizer ?? new ValueAnonymizer(true);
                object anonymized = AnonymizeDataElement(resultEl, anonymizer);
                aliasMap = ExtractMap(anonymizer);
                return RebuildResultJson(root, anonymized);
            }
            catch { return null; }
        }

        /// <summary>data 路径的递归脱敏:字符串→AnonymizeStringValue,数字/布尔/null 保留,数组/对象递归。</summary>
        private static object AnonymizeDataElement(JsonElement el, ValueAnonymizer anonymizer)
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.Null: return null;
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Number: return el.GetRawText();  // 原始字面量避免精度丢失
                case JsonValueKind.String: return anonymizer.AnonymizeStringValue(el.GetString());
                case JsonValueKind.Array:
                    var arr = new List<object>();
                    foreach (var item in el.EnumerateArray())
                        arr.Add(AnonymizeDataElement(item, anonymizer));
                    return arr;
                case JsonValueKind.Object:
                    // 数组结果 {"isArray":true,"rows":N,"columns":M,"data":[...]}:递归处理每个字段,
                    // data 内的字符串值会被脱敏,结构字段(isArray/rows/columns)原样。
                    var dict = new Dictionary<string, object>();
                    foreach (var prop in el.EnumerateObject())
                        dict[prop.Name] = AnonymizeDataElement(prop.Value, anonymizer);
                    return dict;
                default: return el.ToString();
            }
        }

        /// <summary>重建 JSON:result 替换为脱敏值,其余字段原样(剥 privacyHint)。</summary>
        private static string RebuildResultJson(JsonElement root, object anonymizedResult)
        {
            using var ms = new System.IO.MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Name == "privacyHint") continue;  // 剥离内部字段
                    if (prop.Name == "result")
                    {
                        writer.WritePropertyName("result");
                        WriteJsonValue(writer, anonymizedResult);
                    }
                    else
                    {
                        prop.WriteTo(writer);
                    }
                }
                writer.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(ms.ToArray());
        }

        /// <summary>把 .NET 对象(string/int/bool/null/dict/list)写成 JSON 值。</summary>
        private static void WriteJsonValue(Utf8JsonWriter writer, object value)
        {
            switch (value)
            {
                case null: writer.WriteNullValue(); break;
                case bool b: writer.WriteBooleanValue(b); break;
                case int i: writer.WriteNumberValue(i); break;
                case double d: writer.WriteNumberValue(d); break;
                case string s: writer.WriteStringValue(s); break;
                case System.Collections.IList list:
                    writer.WriteStartArray();
                    foreach (var item in list) WriteJsonValue(writer, item);
                    writer.WriteEndArray();
                    break;
                case System.Collections.IDictionary dict:
                    writer.WriteStartObject();
                    foreach (System.Collections.DictionaryEntry kv in dict)
                    {
                        writer.WritePropertyName(kv.Key?.ToString() ?? "");
                        WriteJsonValue(writer, kv.Value);
                    }
                    writer.WriteEndObject();
                    break;
                default:
                    writer.WriteStartObject();
                    foreach (var pi in value.GetType().GetProperties())
                    {
                        writer.WritePropertyName(pi.Name);
                        WriteJsonValue(writer, pi.GetValue(value));
                    }
                    writer.WriteEndObject();
                    break;
            }
        }

        /// <summary>
        /// 检测是否为 VBA 执行工具的业务失败 JSON（形如 {"success": false, "error": "..."}）。
        /// 仅匹配 JSON 结构里的 success:false（引号包住 key + 冒号分隔），
        /// 兼容 SafeJson 默认缩进格式（"success": false）与紧凑格式（"success":false），
        /// 不会误匹配 value 文字里的同名片段。
        /// </summary>
        private static readonly Regex FailedSuccessJsonRegex = new Regex(
            @"""success""\s*:\s*false", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static bool LooksLikeFailedResultJson(string rawResult)
        {
            if (string.IsNullOrEmpty(rawResult)) return false;
            // 快速短路：JSON 失败结果必以 { 开头（SafeJson 缩进格式首字符就是 {）
            if (rawResult[0] != '{') return false;
            return FailedSuccessJsonRegex.IsMatch(rawResult);
        }

        // ═══════════════════════════════════════════════════════════════
        // report.aliases 提取与剥离
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// 从执行工具返回 JSON 的 report.aliases 字段提取映射，并从文本中剥离该字段。
        /// 返回剥离后的文本（LLM 视图不含 aliases）；映射通过 out 返回（本地通道）。
        /// 若无 report 或无 aliases，原样返回。
        /// </summary>
        private static string ExtractAndStripAliases(string rawResult, out Dictionary<string, string> aliasMap)
        {
            aliasMap = null;
            string trimmed = rawResult.TrimStart();
            if (!trimmed.StartsWith("{"))
                return rawResult; // 不是 JSON 对象

            // 定位 "aliases": 字段（可能在 report 内）
            int aliasIdx = rawResult.IndexOf("\"aliases\"", StringComparison.Ordinal);
            if (aliasIdx < 0)
                return rawResult;

            // 找到 aliases 后的 { ... } 对象
            int braceStart = rawResult.IndexOf('{', aliasIdx);
            if (braceStart < 0) return rawResult;

            int depth = 0;
            int braceEnd = -1;
            bool inString = false;
            bool escape = false;
            for (int i = braceStart; i < rawResult.Length; i++)
            {
                char c = rawResult[i];
                if (escape) { escape = false; continue; }
                if (c == '\\') { escape = true; continue; }
                if (c == '"') { inString = !inString; continue; }
                if (inString) continue;
                if (c == '{') depth++;
                else if (c == '}') { depth--; if (depth == 0) { braceEnd = i; break; } }
            }
            if (braceEnd < 0) return rawResult;

            // 解析 aliases 对象内容
            string content = rawResult.Substring(braceStart + 1, braceEnd - braceStart - 1);
            var map = ParseAliasesContent(content);
            if (map == null || map.Count == 0)
                return rawResult;

            aliasMap = map;

            // 从 rawResult 剥离 aliases 字段（连同前导逗号或尾随逗号）
            // 向前找逗号，向后找逗号/闭合
            int stripStart = aliasIdx;
            int stripEnd = braceEnd;

            // 向前吞噬前导逗号和空白
            int p = stripStart - 1;
            while (p >= 0 && (rawResult[p] == ' ' || rawResult[p] == '\t' || rawResult[p] == '\n' || rawResult[p] == '\r'))
                p--;
            if (p >= 0 && rawResult[p] == ',')
                stripStart = p;

            // 向后吞噬尾随逗号
            int q = stripEnd + 1;
            while (q < rawResult.Length && (rawResult[q] == ' ' || rawResult[q] == '\t'))
                q++;
            if (q < rawResult.Length && rawResult[q] == ',')
                stripEnd = q;

            return rawResult.Substring(0, stripStart) + rawResult.Substring(stripEnd + 1);
        }

        /// <summary>解析 aliases 对象内容（"真实值":"SYN_N", ...）为 Dictionary&lt;真实值, LABEL&gt;。</summary>
        private static Dictionary<string, string> ParseAliasesContent(string content)
        {
            var result = new Dictionary<string, string>();
            int pos = 0;
            while (pos < content.Length)
            {
                int keyStart = content.IndexOf('"', pos);
                if (keyStart < 0) break;
                int keyEnd = FindJsonStringEnd(content, keyStart);
                if (keyEnd < 0) break;
                string key = DecodeJsonString(content, keyStart, keyEnd);

                int colon = content.IndexOf(':', keyEnd);
                if (colon < 0) break;
                int valStart = content.IndexOf('"', colon + 1);
                if (valStart < 0) break;
                int valEnd = FindJsonStringEnd(content, valStart);
                if (valEnd < 0) break;
                string val = DecodeJsonString(content, valStart, valEnd);

                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(val))
                    result[key] = val;

                pos = valEnd + 1;
            }
            return result.Count > 0 ? result : null;
        }

        // ═══════════════════════════════════════════════════════════════
        // 错误过滤
        // ═══════════════════════════════════════════════════════════════

        private static string FilterError(string rawResult)
        {
            // raw 模式不会走到这里（已在 FilterCore 提前返回）。
            // encrypt 模式：检查错误信息是否可能包含工作簿内容

            // VBA 技术错误信息（运行时错误描述、编译错误、[break] 模块:行号 代码行等）
            // 是 VBA 语言/系统的技术诊断信息，不含工作簿单元格数据，必须透传给 LLM 用于调试。
            // 旧逻辑仅凭"含一个汉字"就判为可能含数据，会把"类型不匹配""下标越界"等中文 VBA
            // 错误描述连同 [break] 模块名/代码行一起抹成通用文案，让 AI 无法诊断——这正是
            // 此前会话调试 VBA 错误漫长的根因之一。
            if (LooksLikeVbaTechnicalError(rawResult))
            {
                AppLogger.Info($"[ToolResultFilter] VBA technical error passthrough ({rawResult.Length} chars)");
                return rawResult;
            }

            // 工具系统自产错误（dispatcher 参数校验/工具层预检）：文本由参数名/工具名/固定文案
            // 拼装，不含工作簿单元格数据。不透传则 100 字符以上的纠错指引在 encrypt 档被抹成
            // 通用文案，模型收不到"缺什么参数/下一步做什么"陷入重试循环。
            if (LooksLikeToolSystemError(rawResult))
            {
                AppLogger.Info($"[ToolResultFilter] tool-system error passthrough ({rawResult.Length} chars)");
                return rawResult;
            }

            string content = rawResult.StartsWith("[ERROR]") ? rawResult.Substring(7).Trim() : rawResult;

            // 短错误信息通常是系统级的（如 "timeout"），保留
            if (content.Length <= 100 && !ContainsPossibleData(content))
            {
                AppLogger.Info($"[ToolResultFilter] error passthrough ({content.Length} chars)");
                return rawResult;
            }

            // 长/含可疑内容的错误信息：脱敏内容
            AppLogger.Info($"[ToolResultFilter] error filtered (contained possible data)");
            return "[ERROR] Tool execution failed. Error details filtered by privacy policy.";
        }

        /// <summary>
        /// VBA 运行时错误码与中文描述（来自 VBA 语言/Office 本地化，属系统技术信息而非工作簿数据）。
        /// 命中其一即视为 VBA 技术错误，整条错误透传不脱敏。
        /// </summary>
        private static readonly string[] VbaErrorSignatures = new[]
        {
            "类型不匹配", "下标越界", "溢出", "除数为零", "类型不匹配",
            "类型不匹配", "对象变量或 With 块变量没有设置", "对象不支持此属性或方法",
            "未找到方法或数据成员", "变量未定义", "子过程、函数或属性未定义",
            "参数不可选", "文件未找到", "路径未找到", "权限被拒绝",
            "Type mismatch", "Subscript out of range", "Overflow", "Division by zero",
            "Object variable or With block variable not set", "Object doesn't support this property or method",
            "Method or data member not found", "Variable not defined", "Sub or Function not defined",
            "File not found", "Path not found", "Permission denied"
        };

        /// <summary>
        /// 工具系统自产错误签名（dispatcher 参数校验 / VBA 工具层预检的固定文案片段）。
        /// 这些错误由参数名/工具名/常量文本拼装，不含工作簿数据；命中即整条透传。
        /// 改动对应文案时必须同步这里与 ToolResultPrivacyFilterTests 的钉子用例。
        /// </summary>
        private static readonly string[] ToolSystemErrorSignatures = new[]
        {
            "Missing required parameter",        // ToolDispatcher.ParseArgs
            "already exists in workbook",        // excel_create_vba_module 存在性预检
            "cannot be auto-created",            // excel_create_vba_module moduleType 拒绝
            "unknown moduleType",                // excel_create_vba_module moduleType 未知值
            "not found (COM:",                   // VstoExcelProxy 模块不存在翻译
        };

        private static bool LooksLikeToolSystemError(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (var sig in ToolSystemErrorSignatures)
                if (text.IndexOf(sig, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        /// <summary>
        /// 识别 VBA 技术错误信息（运行时错误描述 / 编译错误 / [break] 中断捕获）。
        /// 这类错误是 VBA 语言与 Office 本地化的系统技术信息，不含工作簿单元格数据，
        /// 必须原样透传给 LLM 用于调试诊断。
        /// </summary>
        private static bool LooksLikeVbaTechnicalError(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            // [break] 模块:行号 代码行 —— RunMacro 点 Debug 进中断捕获的格式
            if (text.IndexOf("[break]", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            // AGENT_ERR: 描述|错误号 —— ExecuteVbaCore 注入模板的错误格式
            if (text.IndexOf("AGENT_ERR:", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            // [模块:行号] 前缀 —— RunMacro catch 块 ActiveCodePane 兜底格式
            if (text.Contains(":") && LooksLikeModuleLinePrefix(text)) return true;
            // VBA 运行时错误描述关键词（中英文）
            foreach (var sig in VbaErrorSignatures)
            {
                if (text.IndexOf(sig, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            // 运行时错误 'NN' 格式（VBA 错误对话框原文）
            if (System.Text.RegularExpressions.Regex.IsMatch(text,
                @"运行时错误\s*'?\d+", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return true;
            return false;
        }

        // 粗略识别 "[ModuleName:123]" 或 "AGENT_ERR:...|[0-9]+" 这类技术前缀。
        private static bool LooksLikeModuleLinePrefix(string text)
        {
            // 形如 [xxx:数字] 的模块:行号前缀（RunMacro ActiveCodePane 兜底）
            int br1 = text.IndexOf('[');
            if (br1 >= 0)
            {
                int br2 = text.IndexOf(']', br1);
                if (br2 > br1)
                {
                    string inner = text.Substring(br1 + 1, br2 - br1 - 1);
                    int colon = inner.LastIndexOf(':');
                    if (colon > 0 && colon < inner.Length - 1)
                    {
                        string afterColon = inner.Substring(colon + 1).Trim();
                        if (afterColon.Length > 0 && char.IsDigit(afterColon[0])) return true;
                    }
                }
            }
            return false;
        }

        private static bool ContainsPossibleData(string text)
        {
            foreach (char c in text)
            {
                if (c >= '\u4E00' && c <= '\u9FFF')
                    return true;
            }
            return false;
        }

        // ═══════════════════════════════════════════════════════════════
        // 共享工具方法
        // ═══════════════════════════════════════════════════════════════

        /// <summary>从 ValueAnonymizer 提取映射表（返回 真实值→LABEL 字典，或 null）。</summary>
        private static Dictionary<string, string> ExtractMap(ValueAnonymizer anonymizer)
        {
            if (anonymizer == null || !anonymizer.HasAliases) return null;
            string json = anonymizer.GetAliasMapJson();
            if (string.IsNullOrEmpty(json)) return null;
            return ParseAliasesContent(json.Substring(1, json.Length - 2));
        }

        /// <summary>构建 aliases JSON 对象（格式：{"真实值":"SYN_N",...}）。</summary>
        private static string BuildAliasesJson(Dictionary<string, string> aliasMap)
        {
            var sb = new StringBuilder();
            sb.Append("{");
            bool first = true;
            foreach (var entry in aliasMap)
            {
                if (!first) sb.Append(",");
                first = false;
                sb.Append("\"" + EncodeJsonString(entry.Key) + "\":");
                sb.Append("\"" + EncodeJsonString(entry.Value) + "\"");
            }
            sb.Append("}");
            return sb.ToString();
        }

        private static string EncodeJsonString(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u" + ((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string DecodeJsonString(string s, int strStart, int strEnd)
        {
            if (strEnd <= strStart + 1) return "";
            string body = s.Substring(strStart + 1, strEnd - strStart - 1);
            var sb = new StringBuilder();
            int i = 0;
            while (i < body.Length)
            {
                if (body[i] == '\\' && i + 1 < body.Length)
                {
                    char next = body[i + 1];
                    switch (next)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 5 < body.Length)
                            {
                                string hex = body.Substring(i + 2, 4);
                                if (int.TryParse(hex, NumberStyles.HexNumber,
                                    CultureInfo.InvariantCulture, out int code))
                                    sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(next); break;
                    }
                    i += 2; continue;
                }
                sb.Append(body[i]); i++;
            }
            return sb.ToString();
        }

        private static int FindJsonStringEnd(string s, int start)
        {
            if (start >= s.Length || s[start] != '"') return -1;
            int i = start + 1;
            while (i < s.Length)
            {
                if (s[i] == '\\' && i + 1 < s.Length) { i += 2; continue; }
                if (s[i] == '"') return i;
                i++;
            }
            return -1;
        }
    }
}

using System.Collections.Generic;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 别名还原器：将工具结果中的别名（如 "person1"/"SYN_1"）还原为真实标识（如 "刘玉"）。
    ///
    /// 两条还原路径：
    /// 1. <see cref="Restore(string)"/> —— 别名映射内嵌在结果 JSON 的 "aliases" 字段里。
    ///    用于 schema 模式下模型通过 report.alias() 手动注册别名的情况（映射本就在 raw report 内）。
    /// 2. <see cref="RestoreFromMap(string, string)"/> —— 别名映射通过独立 JSON 字符串传入。
    ///    用于 v3 重构后的 anonymous/strict 自动别名化：ToolResultPrivacyFilter 把映射通过
    ///    out 参数单独返回（绝不进 LLM 视图），AgentLoop 在本地通道调用本方法还原。
    ///
    /// 还原点在 AgentLoop 中 resultForUi 产生之后，覆盖三条路径：
    /// - 实时 UI（onToolResult 回调）
    /// - 持久化（onMessage 的 ContentForUi → content 列）
    /// - 对话恢复（读 content 列自动正确）
    ///
    /// 纯字符串解析，零 JSON 依赖，COM 安全。
    /// </summary>
    public static class AliasRestorer
    {
        /// <summary>
        /// 用独立的别名映射 JSON 还原去标识文本。
        /// aliasMapJson 形如 {"刘玉":"SYN_1","陈娟":"SYN_2"}（键=真实值，值=别名）。
        /// 把 aliasedText 中的别名替换回真实值。映射为空或解析失败时原样返回。
        /// </summary>
        public static string RestoreFromMap(string aliasedText, string aliasMapJson)
        {
            if (string.IsNullOrEmpty(aliasedText) || string.IsNullOrEmpty(aliasMapJson))
                return aliasedText;

            var aliases = ParseAliasesJson(aliasMapJson);
            if (aliases == null || aliases.Count == 0)
                return aliasedText;

            return ApplyRestore(aliasedText, aliases);
        }
        /// <summary>
        /// 在工具结果字符串中，将所有别名替换为真实标识。
        /// 如果结果不含 aliases 或不是 JSON，原样返回。
        /// </summary>
        public static string Restore(string result)
        {
            if (string.IsNullOrEmpty(result))
                return result;

            string trimmed = result.TrimStart();
            if (!trimmed.StartsWith("{"))
                return result; // 不是 JSON 对象

            // 提取 aliases 对象
            var aliases = ExtractAliases(result);
            if (aliases == null || aliases.Count == 0)
                return result; // 没有 aliases

            return ApplyRestore(result, aliases);
        }

        /// <summary>
        /// 在整个结果字符串中替换：别名值 → 真实标识键。
        /// 注意：按别名长度降序替换，避免短别名是长别名前缀的问题
        /// （如 person1 和 person11，先替换长的）。
        /// aliases 键=真实标识（"刘玉"），值=别名（"SYN_1"）。
        ///
        /// 合成 token 兼底（2026-07-21）：若文本含 SYN_N~X 这种「SYN_N + 延续符」的合成 token
        /// （LLM 违规改写产生），先暂存隔离，再做正常替换，最后还原。否则部分替换会留下
        /// 残缺的 tG~2 误导用户。与 PrivacyPipeline.RestoreText 保持对称逻辑。
        /// </summary>
        private static string ApplyRestore(string text, Dictionary<string, string> aliases)
        {
            var sortedAliases = new List<KeyValuePair<string, string>>(aliases);
            sortedAliases.Sort((a, b) => b.Value.Length.CompareTo(a.Value.Length));

            // 兼底：先把合成 token（SYN_N~X、SYN_N-X、SYN_N.X、SYN_N/X）暂存为私有占位符，
            // 隔离它们，避免被正常别名替换误伤。
            var compositePlaceholders = new List<string>();
            string workText = ValueAnonymizer.CompositeLabelRegex.Replace(text, m =>
            {
                compositePlaceholders.Add(m.Value);
                return "\u0001" + (compositePlaceholders.Count - 1) + "\u0001";
            });

            var sb = new System.Text.StringBuilder(workText);
            foreach (var entry in sortedAliases)
            {
                // entry.Key = 真实标识（"刘玉"），entry.Value = 别名（"SYN_1"）
                // 把结果中的别名替换为真实标识
                sb.Replace(entry.Value, entry.Key);
            }

            // 还原占位符（合成 token 原样保留）
            string result = sb.ToString();
            if (compositePlaceholders.Count > 0 && result.IndexOf('\u0001') >= 0)
            {
                var resultSb = new System.Text.StringBuilder(result);
                for (int i = 0; i < compositePlaceholders.Count; i++)
                    resultSb.Replace("\u0001" + i + "\u0001", compositePlaceholders[i]);
                result = resultSb.ToString();
            }

            AppLogger.Info($"[AliasRestorer] Restored {aliases.Count} aliases");
            return result;
        }

        /// <summary>
        /// 解析独立的别名映射 JSON（形如 {"刘玉":"SYN_1"}，键=真实值，值=别名）。
        /// 解析失败或为空时返回 null。
        /// </summary>
        private static Dictionary<string, string> ParseAliasesJson(string aliasMapJson)
        {
            string trimmed = aliasMapJson.Trim();
            if (!trimmed.StartsWith("{") || !trimmed.EndsWith("}"))
                return null;
            // 去掉外层 { }，复用键值对解析
            string content = trimmed.Substring(1, trimmed.Length - 2);
            return ParseKeyValuePairs(content);
        }

        /// <summary>
        /// 从工具结果 JSON 中提取 aliases 映射。
        /// aliases JSON 格式（SafeJson 输出）：
        ///   "aliases": {
        ///     "刘玉": "person1",
        ///     "产品A": "item1"
        ///   }
        /// 键=真实标识，值=别名。
        /// 返回 Dictionary&lt;真实标识, 别名&gt;，无则 null。
        /// </summary>
        private static Dictionary<string, string> ExtractAliases(string json)
        {
            int aliasIdx = json.IndexOf("\"aliases\"", System.StringComparison.Ordinal);
            if (aliasIdx < 0)
                return null;

            // 找到 aliases 后面的 { 开始位置
            int braceStart = json.IndexOf('{', aliasIdx);
            if (braceStart < 0)
                return null;

            // 找到匹配的闭合 }（考虑嵌套）
            int depth = 0;
            int braceEnd = -1;
            bool inString = false;
            bool escape = false;

            for (int i = braceStart; i < json.Length; i++)
            {
                char c = json[i];

                if (escape)
                {
                    escape = false;
                    continue;
                }
                if (c == '\\')
                {
                    escape = true;
                    continue;
                }
                if (c == '"')
                {
                    inString = !inString;
                    continue;
                }
                if (inString)
                    continue;

                if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0) { braceEnd = i; break; }
                }
            }

            if (braceEnd < 0)
                return null;

            // 解析 aliases 对象内容：提取键值对
            string content = json.Substring(braceStart + 1, braceEnd - braceStart - 1);
            return ParseKeyValuePairs(content);
        }

        /// <summary>
        /// 解析 JSON 对象内容的键值对（格式如 "key": "value", ...）。
        /// </summary>
        private static Dictionary<string, string> ParseKeyValuePairs(string content)
        {
            var result = new Dictionary<string, string>();
            int pos = 0;

            while (pos < content.Length)
            {
                // 找到键的起始引号
                int keyStart = content.IndexOf('"', pos);
                if (keyStart < 0) break;

                // 读取键（处理转义引号）
                int keyEnd = ReadJsonString(content, keyStart, out string key);
                if (keyEnd < 0) break;

                // 找到冒号
                int colon = content.IndexOf(':', keyEnd);
                if (colon < 0) break;

                // 找到值的起始引号
                int valStart = content.IndexOf('"', colon + 1);
                if (valStart < 0) break;

                // 读取值
                int valEnd = ReadJsonString(content, valStart, out string value);
                if (valEnd < 0) break;

                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(value))
                    result[key] = value;

                pos = valEnd + 1;
            }

            return result.Count > 0 ? result : null;
        }

        /// <summary>
        /// 从 startPos（指向起始引号）读取 JSON 字符串，返回结束引号位置 + 解码后的值。
        /// </summary>
        private static int ReadJsonString(string s, int startPos, out string value)
        {
            value = null;
            if (startPos >= s.Length || s[startPos] != '"')
                return -1;

            var sb = new System.Text.StringBuilder();
            int i = startPos + 1;

            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char next = s[i + 1];
                    switch (next)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 5 < s.Length)
                            {
                                string hex = s.Substring(i + 2, 4);
                                if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                                    System.Globalization.CultureInfo.InvariantCulture, out int code))
                                    sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(next); break;
                    }
                    i += 2;
                    continue;
                }
                if (c == '"')
                {
                    value = sb.ToString();
                    return i;
                }
                sb.Append(c);
                i++;
            }

            return -1;
        }
    }
}

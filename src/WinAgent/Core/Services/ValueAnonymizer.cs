using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 统一值/文本脱敏器（两档隐私架构：full / encrypt）。
    ///
    /// 持有 per-conversation 的「真实值 → SYN_N」映射，供对象层（ReportCapture）和
    /// 文本层（读取工具 JSON/Markdown、console.log 自由文本）共享，保证同一真实值在一条
    /// 工具结果内、乃至跨工具调用（同一 PrivacyPipeline 生命周期）始终映射到同一 LABEL。
    ///
    /// encrypt 规则（ADR v4）：
    ///   - 字符串值：非数字、非日期 → SYN_N（中英文统一）
    ///   - 数字 / 日期：原样保留（AI 靠数字算账）
    ///   - PII 特例：手机/身份证/银行卡额外SYN 化（它们是数字，不会被 LABEL，单独识别）
    ///   - 列名(headers/columns)、结构字段名：由调用方决定保留（对象层天然区分；文本层靠字段白名单）
    ///   - 行数不缩水：只换文字不删行
    ///
    /// 映射表本身是敏感数据，通过 <see cref="GetAliasMapJson"/> 走本地带外通道，绝不进 LLM 视图。
    /// </summary>
    public class ValueAnonymizer
    {
        private readonly bool _encrypt;
        private readonly Dictionary<string, string> _realToLabel =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private int _counter;

        // ── PII 正则（encrypt 模式额外SYN 化，因这些是数字不会被 LABEL）──

        private static readonly Regex PhoneRegex =
            new Regex(@"(?<!\d)1[3-9]\d{9}(?!\d)", RegexOptions.Compiled);

        private static readonly Regex IdCardRegex =
            new Regex(@"(?<!\d)[1-9]\d{16}[\dXx](?!\d)", RegexOptions.Compiled);

        private static readonly Regex BankCardRegex =
            new Regex(@"(?<!\d)\d{16,19}(?!\d)", RegexOptions.Compiled);

        /// <summary>
        /// 自由文本里匹配「文字/复合标识符片段」用于 LABEL 化：
        /// 字母或 CJK 汉字开头，其后可接字母/数字/CJK/连字符/点，整体视为一个片段。
        ///
        /// 为什么允许连字符/点/数字延续（2026-07-21 修复）：
        /// 旧规则 [A-Za-z\u4e00-\u9fff]+ 只匹配连续字母/中文，会把复合单元格值（如品名
        /// "tG2k-a1-b"）切成 tG/k/a/b 四个独立 LABEL，LLM 在表格里看到一串难读的合成标记
        /// 后违规自行简写（SYN_49~2），本地还原器只认完整 SYN_N 导致残缺乱码（tG~2）。
        /// 新规则把 "tG2k-a1-b" 整体匹配为单个片段，打单标。
        ///
        /// 边界（不误伤）：
        /// - 必须字母/CJK 开头：纯数字（42131）、日期（2026-06-07）不匹配，仍原样保留。
        /// - 空格不纳入延续：自然语言 "John 负责 NY" 保持三个独立片段，语义正确。
        /// - 下划线不纳入：避免误伤 SYN_N 标记本身（SYN_1 不被当文字片段重新打标）。
        /// - 连字符/点纳入：产品型号（WD-5013、tG2k-a1-b）、版本号（v1.2.3）整体打标。
        /// </summary>
        private static readonly Regex WordSegmentRegex =
            new Regex(@"[A-Za-z\u4e00-\u9fff][A-Za-z0-9\u4e00-\u9fff.\-]*", RegexOptions.Compiled);

        // Markdown 表头分隔行：严格匹配 |---|---| 形态（复用 ToolResultPrivacyFilter 原规则）。
        private static readonly Regex MarkdownSeparatorRegex =
            new Regex(@"^\|[\s:\-|]+\|$", RegexOptions.Compiled);

        public ValueAnonymizer(bool encrypt)
        {
            _encrypt = encrypt;
        }

        /// <summary>
        /// P0-9 修复:带种子的构造重载。供 PrivacyPipeline 注入会话级单例 anonymizer,
        /// 把既有的 real→label 映射灌入,使跨工具调用的 SYN_N 编号连续(不再每次从 1 重置)。
        /// </summary>
        /// <param name="realToLabelSeed">真实值→LABEL 的种子映射(real 在前)。null 时等同单参构造。</param>
        public ValueAnonymizer(bool encrypt, Dictionary<string, string> realToLabelSeed) : this(encrypt)
        {
            if (realToLabelSeed != null && realToLabelSeed.Count > 0)
            {
                foreach (var kv in realToLabelSeed)
                {
                    if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                        _realToLabel[kv.Key] = kv.Value;
                }
                // 续接计数器:取种子中最大 SYN 编号 + 1,避免后续 LABEL 与种子碰撞。
                int max = 0;
                foreach (var label in realToLabelSeed.Values)
                {
                    int n = ParseLabelIndex(label);
                    if (n > max) max = n;
                }
                _counter = max;
            }
        }

        /// <summary>从 "SYN_N" 形式的 LABEL 解析出整数 N;非该格式返回 0。</summary>
        private static int ParseLabelIndex(string label)
        {
            if (label != null
                && label.StartsWith(LabelPrefix, StringComparison.Ordinal)
                && int.TryParse(label.Substring(LabelPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                return n;
            return 0;
        }

        /// <summary>
        /// 碰撞根治(修复2):强制把 counter 抬到 ≥ floor。
        /// PrivacyPipeline.GetOrCreateAnonymizer 在创建会话级单例后调用此方法,
        /// 把 counter 设为 max(当前 counter, 历史 SYN_N 最大编号),
        /// 保证后续新工具调用分配的 SYN_N 严格大于历史任何编号,绝不与历史冲突。
        /// 注:只在会话级单例创建时调一次(快照 _maxHistoricalLabelIndex),之后字段变化不影响已建单例。
        /// </summary>
        internal void EnsureCounterAtLeast(int floor)
        {
            if (floor > _counter) _counter = floor;
        }

        public bool IsEncrypt => _encrypt;

        public bool HasAliases => _realToLabel.Count > 0;

        // ═══════════════════════════════════════════════════════════════
        // 对象层：单个单元格值（供 ReportCapture.table/series/metric 调用）
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// 对单个单元格值做脱敏。返回值可直接放入 report 结构（数字/日期原样，字符串 LABEL）。
        /// null/DBNull 原样返回。
        /// </summary>
        public object AnonymizeValue(object value)
        {
            if (!_encrypt) return value;
            if (value == null || value is DBNull) return value;

            // 数字类型原样
            if (value is double || value is float || value is decimal ||
                value is int || value is long || value is short || value is byte ||
                value is uint || value is ulong)
                return value;

            if (value is bool b) return b;
            if (value is DateTime) return value;

            if (value is string s)
                return AnonymizeStringValue(s);

            // 其他类型（CLR 对象等）：转字符串后按字符串处理
            return AnonymizeStringValue(value.ToString());
        }

        /// <summary>
        /// 对字符串值脱敏：PII 号码（手机/身份证/银行卡）→ LABEL（统一加密，不再SYN 化）；
        /// 其余非数字非日期文字 → LABEL；纯数字/日期（非 PII）→ 保留。
        ///
        /// 注意 PII 号码本身是纯数字（如 13812345678），会被 IsNumericOrDate 当数字放行，
        /// 所以必须在数字判断之前先识别 PII 并 LABEL 化。
        /// </summary>
        // 注:internal 以供 ToolResultPrivacyFilter.FilterVbaResultField 调用(eval/eval_vba 智能区分脱敏)。
        internal string AnonymizeStringValue(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;

            // Step 0: CVErr 错误标记(#REF!/#N/A/#VALUE!/#DIV/0!/#NAME?/#NULL!/#NUM!)及公式形态(=#REF!)
            // 是电子表格错误值语义信息(错误状态),不是用户隐私数据。脱敏会让 AI 无法诊断公式错误。
            if (IsExcelErrorValue(s)) return s;

            // Step 1: 整串就是 PII 号码（单元格值如 "13812345678"）→ 直接 LABEL
            if (IsPiiNumber(s))
                return Labelize(s);

            // Step 2: 纯数字/日期（非 PII，如 4936.07、2026-06）→ 保留
            if (IsNumericOrDate(s)) return s;

            // Step 3: 非数字非日期文字 → LABEL
            return Labelize(s);
        }

        // ═══════════════════════════════════════════════════════════════
        // 文本层·自由文本（console.log）
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// 对自由文本（console.log 输出）做全加密：
        /// 连续文字片段 + PII 号码（手机/身份证/银行卡）→ LABEL；普通数字/日期/标点保留。
        /// PII 统一 LABEL 化（不再SYN 化），与文字标识符规则一致。
        /// </summary>
        public string AnonymizeFreeText(string text)
        {
            if (!_encrypt || string.IsNullOrEmpty(text)) return text;

            // Step 1: PII 号码（混在文本里的手机/身份证/银行卡）→ LABEL
            // 用 MatchEvaluator 对每个 PII 号码做 Labelize（同一号码始终映射同一 LABEL）。
            string afterPii = ReplacePiiNumbers(text);

            // Step 2: 连续文字片段 → LABEL。
            // 科学计数法保护：1.5e10 里的 e10 会被复合正则（字母开头+数字延续）误匹配打标，
            // 故先暂存独立数字 token（含科学计数法），打标后还原。
            var numericTokens = new List<string>();
            string afterNumeric = ProtectNumericTokens(afterPii, numericTokens);

            string labeled = WordSegmentRegex.Replace(afterNumeric, m =>
                IsPlainCellAddress(m.Value) ? m.Value : Labelize(m.Value));

            // Step 3: 还原数字 token 占位符
            return RestoreNumericTokens(labeled, numericTokens);
        }

        /// <summary>
        /// 匹配独立的数字 token：整数/小数/千分位/科学计数法（1.5e10、3.14E-5、1,000、-100）。
        /// 用于在文字片段打标前暂存保护，避免科学计数法里的 e/E 被当字母段误打标。
        /// 前后用负向断言排除紧邻的字母/数字（避免误匹配 iPhone15 里的 15、WD-5013 里的 5013）。
        /// </summary>
        private static readonly Regex NumericTokenRegex = new Regex(
            @"(?<![A-Za-z0-9_])[-+]?\d[\d,]*\.?\d*(?:[eE][-+]?\d+)?%?(?![A-Za-z0-9_])",
            RegexOptions.Compiled);

        private static readonly char NumericPlaceholder = '\u0002';

        /// <summary>
        /// 把独立数字 token 暂存为 \u0002N\u0002 占位符，保护其不被后续文字片段正则误伤。
        /// 仅当文本含 e/E 时启用（纯数字本就不会被文字正则匹配，跳过暂存以省开销）。
        /// 暂存的 token 列表写入 numericTokens 供配对的 RestoreNumericTokens 使用。
        /// </summary>
        private static string ProtectNumericTokens(string text, List<string> numericTokens)
        {
            if (string.IsNullOrEmpty(text)) return text;
            // 只对含 e/E 的科学计数法真正需要保护（纯数字不会被文字正则匹配）。
            // 注：e/E 可能也出现在普通单词里（如 iPhone、hello），此时 NumericTokenRegex
            // 因负向断言不会误匹配，numericTokens 保持空，还原时直接返回。
            bool hasExp = text.IndexOf('e') >= 0 || text.IndexOf('E') >= 0;
            if (!hasExp) return text;

            return NumericTokenRegex.Replace(text, m =>
            {
                string num = m.Value;
                // 双重确认：确实可解析为数字才保护（排除 1.2.3 这种伪数字）
                if (!IsParsableNumber(num)) return num;
                numericTokens.Add(num);
                return NumericPlaceholder.ToString() + (numericTokens.Count - 1) + NumericPlaceholder.ToString();
            });
        }

        /// <summary>还原 \u0002N\u0002 占位符回原始数字 token。</summary>
        private static string RestoreNumericTokens(string text, List<string> numericTokens)
        {
            if (numericTokens == null || numericTokens.Count == 0) return text;
            if (text.IndexOf(NumericPlaceholder) < 0) return text;
            var sb = new StringBuilder(text);
            for (int i = 0; i < numericTokens.Count; i++)
                sb.Replace(NumericPlaceholder.ToString() + i + NumericPlaceholder.ToString(), numericTokens[i]);
            return sb.ToString();
        }

        /// <summary>判断字符串是否可解析为数字（含科学计数法、千分位、百分比、负号）。</summary>
        private static bool IsParsableNumber(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            string trimmed = s.Trim();
            if (string.IsNullOrEmpty(trimmed)) return false;
            // 去掉百分号后尝试解析
            if (trimmed.EndsWith("%")) trimmed = trimmed.TrimEnd('%');
            return decimal.TryParse(trimmed, NumberStyles.Any, CultureInfo.InvariantCulture, out _);
        }

        /// <summary>把文本中的 PII 号码（手机/身份证/银行卡）替换为 SYN_N。</summary>
        private string ReplacePiiNumbers(string text)
        {
            // 身份证优先于手机（身份证 18 位含手机号前 11 位子串的风险，按长度降序）。
            // 注意：PII 号码作为整体映射到一个 LABEL，与文字标识符共享计数器。
            string result = text;
            result = IdCardRegex.Replace(result, m => Labelize(m.Value));
            result = PhoneRegex.Replace(result, m => Labelize(m.Value));
            result = BankCardRegex.Replace(result, m =>
            {
                if (m.Value.Length < 16) return m.Value; // 短数字不当银行卡
                return Labelize(m.Value);
            });
            return result;
        }

        /// <summary>判断整串是否是一个 PII 号码（手机/身份证/银行卡）。</summary>
        private static bool IsPiiNumber(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            string trimmed = s.Trim();
            // 整串精确匹配 PII 正则
            if (PhoneRegex.IsMatch(trimmed) && PhoneRegex.Match(trimmed).Value == trimmed) return true;
            if (IdCardRegex.IsMatch(trimmed) && IdCardRegex.Match(trimmed).Value == trimmed) return true;
            if (trimmed.Length >= 16 && BankCardRegex.IsMatch(trimmed) && BankCardRegex.Match(trimmed).Value == trimmed) return true;
            return false;
        }

        // ═══════════════════════════════════════════════════════════════
        // 文本层·JSON 工具结果（读取工具返回的 data/preview 等数组字段）
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// 对 JSON 格式工具结果中的「数据数组字段」做全加密：
        /// 遍历指定字段名（如 data/preview/sampleData）内的字符串值 → LABEL，
        /// 保留 headers/columnTypes/rowCount 等结构字段，行数不缩水。
        ///
        /// 实现：用括号配平定位每个目标数组字段的范围，对其内的字符串字面量做 LABEL 替换。
        /// 比 ReplaceJsonArrayField→清空 更精细：保留数组结构，只换字符串值。
        /// </summary>
        public string AnonymizeJsonValues(string json, string[] valueFieldKeys)
        {
            if (!_encrypt || string.IsNullOrEmpty(json) || valueFieldKeys == null || valueFieldKeys.Length == 0)
                return json;

            var sb = new StringBuilder(json);

            // 对每个目标字段，循环处理所有同名出现（describe_sheet 多 area 结构）
            foreach (string rawKey in valueFieldKeys)
            {
                string fieldKey = "\"" + rawKey + "\"";
                // 结构性 key 白名单: 某些数组字段的对象里含"坐标/标识"类 key, 其 value 不是隐私数据, 应保留明文。
                // 事故教训 (2026-07-19): mergedCells.address 被 LABEL 成 SYN_N 后, LLM 拿到 2 个合并却不知道第二个在哪, 含糊其辞。
                // 事故教训 (2026-07-20): excel_search 的 matches.address 同构问题 —— 搜索结果地址被加密, LLM 不知道匹配在哪。
                HashSet<string> structuralKeys = null;
                if (string.Equals(rawKey, "mergedCells", StringComparison.Ordinal)
                    || string.Equals(rawKey, "matches", StringComparison.Ordinal))
                    structuralKeys = new HashSet<string> { "address" };

                int searchFrom = 0;
                while (searchFrom < sb.Length)
                {
                    string current = sb.ToString();
                    int keyIdx = current.IndexOf(fieldKey + ":", searchFrom, StringComparison.Ordinal);
                    if (keyIdx < 0) break;

                    int bracketStart = current.IndexOf('[', keyIdx + fieldKey.Length);
                    if (bracketStart < 0) break;

                    // 找到匹配的闭合 ]
                    // P0-8 修复:必须跟踪字符串字面量,否则单元格值里的 '[' ']' (如 "[待办]") 会被
                    // 误计入 depth → 提前配平或泄露剩余内容。套用 ToolResultPrivacyFilter:261-274 的成熟模式。
                    int depth = 0;
                    int bracketEnd = -1;
                    bool inString = false;
                    bool escaped = false;
                    for (int i = bracketStart; i < sb.Length; i++)
                    {
                        char c = sb[i];
                        if (inString)
                        {
                            if (escaped) escaped = false;
                            else if (c == '\\') escaped = true;
                            else if (c == '"') inString = false;
                            continue;
                        }
                        if (c == '"') inString = true;
                        else if (c == '[') depth++;
                        else if (c == ']')
                        {
                            depth--;
                            if (depth == 0) { bracketEnd = i; break; }
                        }
                    }
                    if (bracketEnd < 0) break;

                    // 在 [bracketStart, bracketEnd] 范围内替换字符串字面量
                    ReplaceStringLiteralsInRange(sb, bracketStart, bracketEnd, structuralKeys);

                    searchFrom = bracketEnd + 1;
                }
            }

            // 标量数据字段（value/displayText/formula）也 LABEL 化
            sb = ReplaceScalarDataFields(sb);

            return sb.ToString();
        }

        /// <summary>对 JSON 数组字段范围内的字符串字面量做 LABEL 替换（保留数字/日期/bool/null）。</summary>
        /// <param name="structuralKeys">结构性的 key 名 (其 value 是坐标/标识而非隐私数据, 应保留明文)。
        /// 如 mergedCells 数组里的 "address" (A1 区域坐标)。null 或空表示不做 key 白名单过滤。</param>
        private void ReplaceStringLiteralsInRange(StringBuilder sb, int start, int end, HashSet<string> structuralKeys = null)
        {
            // 从后往前替换，避免索引偏移
            var replacements = new List<KeyValuePair<int, int>>(); // (引号起始, 引号结束)
            // 跟踪"上一个被识别为 key 的字面量值", 用于判断当前 value 是否属于结构性 key (如 address)。
            // 事故教训 (2026-07-19): 曾用字符串形态正则判断 A1 地址, 误把 "WGAA0942..." / "WD5013"
            // 这类 PII/编号当地址放过。改成 key 级白名单: 只有 "address" key 的 value 才跳过, 精准无副作用。
            string lastKey = null;
            int i = start + 1;
            while (i < end)
            {
                if (sb[i] == '"')
                {
                    int strStart = i;
                    i++;
                    bool escaped = false;
                    while (i < end)
                    {
                        char c = sb[i];
                        if (escaped) { escaped = false; i++; continue; }
                        if (c == '\\') { escaped = true; i++; continue; }
                        if (c == '"') break;
                        i++;
                    }
                    // i 指向结束引号（或 end）
                    // 区分 JSON key vs value：key 后面（跳过空白）跟 ':'。
                    // 对象数组如 uniqueValues:[{"value":"刘玉","count":5}] 中，
                    // "value"/"count" 是 key 不能替换，"刘玉" 是 value 要替换。
                    int peek = i + 1;
                    while (peek < end && (sb[peek] == ' ' || sb[peek] == '\t'))
                        peek++;
                    bool isKey = peek < end && sb[peek] == ':';
                    if (isKey)
                    {
                        // 记录 key 名 (解码后的原始字面量, 去引号)
                        lastKey = DecodeJsonLiteral(sb.ToString(), strStart, i);
                    }
                    else
                    {
                        // 是 value: 如果它属于结构性 key (如 address), 跳过不加密。
                        bool isStructural = structuralKeys != null && lastKey != null && structuralKeys.Contains(lastKey);
                        if (!isStructural)
                            replacements.Add(new KeyValuePair<int, int>(strStart, i));
                        // value 处理完后, lastKey 不再适用 (下一个 value 必须先经过新的 key)。
                        // 但 JSON 里一个 key 后只跟一个 value, 所以重置不影响; 保守起见保留 lastKey 直到下次 key。
                    }
                    i++;
                }
                else i++;
            }

            // 从后往前应用替换
            for (int r = replacements.Count - 1; r >= 0; r--)
            {
                int strStart = replacements[r].Key;
                int strEnd = replacements[r].Value;
                // 提取原始字符串值（解码 JSON 转义）
                string raw = DecodeJsonLiteral(sb.ToString(), strStart, strEnd);
                string anon = AnonymizeStringValue(raw);
                if (anon != raw)
                {
                    // P2-E:Remove 删掉的是含两端引号的片段(strStart..strEnd 含引号),
                    // Insert 必须加回引号包裹编码后的值,否则产出 {"data":[[SYN_1,1]]} 无效 JSON。
                    string encoded = "\"" + EncodeJsonString(anon) + "\"";
                    sb.Remove(strStart, strEnd - strStart + 1);
                    sb.Insert(strStart, encoded);
                }
            }
        }

        /// <summary>对承载单个单元格值的标量字段（value/displayText/formula）做 LABEL 化。</summary>
        private StringBuilder ReplaceScalarDataFields(StringBuilder sb)
        {
            string[] scalarKeys = { "\"value\"", "\"displayText\"", "\"formula\"" };
            foreach (string key in scalarKeys)
            {
                // P2-11:循环处理该 key 的所有出现(旧代码只处理首个,多行结果中重复的 "value" 字段不脱敏)。
                int searchFrom = 0;
                while (searchFrom < sb.Length)
                {
                    string full = sb.ToString();
                    int keyIdx = full.IndexOf(key + ":", searchFrom, StringComparison.Ordinal);
                    if (keyIdx < 0) break;

                    int valueStart = keyIdx + key.Length + 1; // skip ":"
                    while (valueStart < sb.Length && sb[valueStart] == ' ') valueStart++;
                    if (valueStart >= sb.Length || sb[valueStart] != '"') { searchFrom = keyIdx + key.Length; continue; }

                    // 找字符串结束引号
                    int valueEnd = valueStart + 1;
                    while (valueEnd < sb.Length)
                    {
                        if (sb[valueEnd] == '\\' && valueEnd + 1 < sb.Length) { valueEnd += 2; continue; }
                        if (sb[valueEnd] == '"') break;
                        valueEnd++;
                    }

                    string raw = DecodeJsonLiteral(sb.ToString(), valueStart, valueEnd);
                    string anon = AnonymizeStringValue(raw);
                    int replacedLen;
                    if (anon != raw)
                    {
                        // P2-E:同上,Remove 含引号,Insert 需加回引号。
                        string encoded = "\"" + EncodeJsonString(anon) + "\"";
                        sb.Remove(valueStart, valueEnd - valueStart + 1);
                        sb.Insert(valueStart, encoded);
                        replacedLen = encoded.Length;
                    }
                    else
                    {
                        replacedLen = valueEnd - valueStart + 1;
                    }
                    // 替换后 sb 长度变化,从替换点之后继续扫(推进避免死循环)。
                    searchFrom = valueStart + replacedLen + 1;
                }
            }
            return sb;
        }

        // ═══════════════════════════════════════════════════════════════
        // 文本层·Markdown 工具结果（read_range 返回的 Markdown 表格）
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// 对 Markdown 表格做全加密：保留注释头/表头行/分隔行，数据行单元格文字 → LABEL。
        /// 行数不缩水（数据行保留，只换单元格文字）。
        /// </summary>
        public string AnonymizeMarkdown(string md)
        {
            if (!_encrypt || string.IsNullOrEmpty(md)) return md;
            if (!md.Contains("// Sheet:") && !md.Contains("|")) return md;

            var lines = md.Split('\n');
            var sb = new StringBuilder();
            bool headerPassed = false;

            foreach (string line in lines)
            {
                string trimmed = line.Trim();

                // 注释头行：保留
                if (trimmed.StartsWith("//"))
                {
                    sb.AppendLine(line);
                    continue;
                }

                // 空行：保留
                if (string.IsNullOrEmpty(trimmed))
                {
                    sb.AppendLine(line);
                    continue;
                }

                // 第一个 |...| 行（表头）：保留
                if (trimmed.StartsWith("|") && !headerPassed)
                {
                    sb.AppendLine(line);
                    headerPassed = true;
                    continue;
                }

                // 表头分隔行 |---|---|：严格匹配保留
                if (headerPassed && trimmed.StartsWith("|") && MarkdownSeparatorRegex.IsMatch(trimmed))
                {
                    sb.AppendLine(line);
                    continue;
                }

                // 数据行：对每个单元格的文字部分 LABEL 化，保留数字/日期/结构
                if (trimmed.StartsWith("|"))
                {
                    sb.AppendLine(AnonymizeMarkdownDataRow(line));
                    continue;
                }

                // 其他行：自由文本加密
                sb.AppendLine(AnonymizeFreeText(line));
            }

            return sb.ToString().TrimEnd('\n');
        }

        /// <summary>对 Markdown 数据行的每个单元格做脱敏，保留 | 分隔和数字。</summary>
        private string AnonymizeMarkdownDataRow(string line)
        {
            // 按 | 拆分（首尾可能有空段）
            string trimmed = line.Trim();
            // 去掉首尾 | 后按 | 分割，再重新拼装
            string inner = trimmed.Trim('|');
            string[] cells = inner.Split('|');
            for (int i = 0; i < cells.Length; i++)
            {
                string cell = cells[i].Trim();
                if (string.IsNullOrEmpty(cell)) continue;
                string anon = AnonymizeStringValue(cell);
                // 保持单元格原前后空格量（简单处理：两侧各留一空格）
                cells[i] = " " + anon + " ";
            }
            return "| " + string.Join("|", cells).Trim() + " |";
        }

        // ═══════════════════════════════════════════════════════════════
        // 共享工具方法
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// 占位标记前缀。选用 "SYN_"（Synthetic，合成的）：
        /// - 语义自明：SYN 直接点明「这是合成的占位符，不是真实值」，AI 看 system prompt 解释后易于正确处理。
        /// - 与工作表真实值碰撞概率极低（SYN 是生僻缩写，产品代号/编码体系极少用「SYN_数字」格式），
        ///   避免标记与工作表既有值同形导致还原错误/数据损坏。
        /// - 3 字母满足 IncrementalLabelRestorer.TrailingLabelPrefix 的流式阈值（≥3 字母才视为标记前缀）。
        /// - 保持「前缀+下划线+数字」结构，AI 易于识别为占位符。
        /// </summary>
        public const string LabelPrefix = "SYN_";

        /// <summary>
        /// 匹配占位标记 SYN_N（N 为 1 位以上数字）。
        /// 2026-08-16 修复注：正则本身不锚定边界，但作为整体段出现时总是完整 token。
        /// </summary>
        public static readonly Regex LabelRegex = new Regex(LabelPrefix + @"\d+", RegexOptions.Compiled);

        /// <summary>
        /// 自由文本层的 A1 地址白名单快筛（2026-08-16 方案A）：整段恰为
        /// 「大写字母1-3 + 数字1-7」（L11 / AB12），再经 CellHeuristics.TryParseA1Address
        /// 终审（列≤XFD、行≤1048576，剪掉 A9999999/ZZZ9999 等最像流水号的非法形态）。
        ///
        /// 为什么只豁免自由文本（console.log）层：JS 诊断输出单元格位置（"L11:#REF!"）是高频
        /// 刚需，地址是结构信息不是隐私；单元格值层（AnonymizeStringValue）【不豁免】——
        /// 单元格内容恰为 "WD5013" 这类编号时是业务数据，必须继续打标。
        ///
        /// 知情决策（docs/plans/2026-08-16-js-diag-fixes-plan.md 方案①）：本豁免同时放行
        /// 形状相同的业务短码（WD5013/A12345 型明文过云），用户已选方案A接受；
        /// 与 2026-07-19"结构层废除形态猜测"决策的张力已在方案文档登记。
        /// 已知不豁免：$A$1（$ 不在分词延续类，切成 "A" 段照常打标）、小写 l11、
        /// 复合段（C15R11/SKU-L11/#REF! 的 REF 段）。
        /// </summary>
        private static readonly Regex PlainCellAddressQuickRegex =
            new Regex(@"^[A-Z]{1,3}\d{1,7}$", RegexOptions.Compiled);

        private static bool IsPlainCellAddress(string segment)
        {
            if (string.IsNullOrEmpty(segment) || !PlainCellAddressQuickRegex.IsMatch(segment))
                return false;
            // 列字母→序号与行号均须在常规网格范围内（原 CellHeuristics.TryParseA1Address 语义内联）。
            int col = 0, rowStart = -1;
            for (int i = 0; i < segment.Length; i++)
            {
                char c = segment[i];
                if (c >= 'A' && c <= 'Z') { col = col * 26 + (c - 'A' + 1); continue; }
                rowStart = i;
                break;
            }
            if (rowStart <= 0 || !int.TryParse(segment.Substring(rowStart), out int rowNo))
                return false;
            return col >= 1 && col <= 16384 && rowNo >= 1 && rowNo <= 1048576;
        }

        /// <summary>
        /// 匹配「合成 token」：SYN_N 后紧跟 ~ 延续符。
        /// 这是 LLM 违规改写产生的伪标记（如把多个 LABEL 合并简写成 SYN_49~2）。
        /// 还原器遇到这类 token 应整体跳过——它们不在真实映射表里，
        /// 若按 sb.Replace 部分还原（SYN_49→tG），会留下残缺的 tG~2 误导用户。
        /// 正确做法是原样保留 SYN_49~2，让用户看到明显的占位符形态而非假名。
        ///
        /// 延续符只识别 ~ 的原因（2026-07-21）：
        /// DB 回溯显示 LLM 的违规简写统一用 ~（SYN_49~2、SYN_55~4）。
        /// ~ 在正常 LABEL 后不会出现，零误伤。
        /// 不识别 - . / ：它们既是 LLM 违规拼接符（SYN_98-SYN_41），也是正常文本标点
        /// （SYN_1. 工资、SYN_1-based），且用 sb.Replace 各自还原后虽不完美但每个 SYN 都还原了，
        /// 不会留下裸 SYN。只识别 ~ 保证零误伤。
        /// </summary>
        public static readonly Regex CompositeLabelRegex =
            new Regex(LabelPrefix + @"\d+~", RegexOptions.Compiled);

        /// <summary>真实值 → SYN_N（同一真实值始终映射同一 SYN_N）。</summary>
        private string Labelize(string realValue)
        {
            if (string.IsNullOrEmpty(realValue)) return realValue;
            if (!_realToLabel.TryGetValue(realValue, out string label))
            {
                _counter++;
                label = LabelPrefix + _counter;
                _realToLabel[realValue] = label;
            }
            return label;
        }

        /// <summary>
        /// 判断字符串是否是数字或日期格式（不需要 LABEL 化）。
        /// 复用原 ToolResultPrivacyFilter.IsNumericOrDate 逻辑。
        /// </summary>
        /// <summary>
        /// 检测是否为电子表格 CVErr 错误标记。这些是程序语义信息(单元格错误状态),
        /// 不是用户隐私数据,应在脱敏时原样保留。
        /// 支持:显示形态(#REF!/#N/A/#VALUE!/#DIV/0!/#NAME?/#NULL!/#NUM!)和公式形态(=#REF!)。
        /// </summary>
        private static readonly HashSet<string> ExcelErrorValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "#REF!", "#N/A", "#VALUE!", "#DIV/0!", "#NAME?", "#NULL!", "#NUM!",
            "#GETTING_DATA", "#SPILL!", "#BLOCKED!", "#UNKNOWN!", "#FIELD!", "#CALC!"
        };

        public static bool IsExcelErrorValue(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string trimmed = value.Trim();
            if (trimmed.StartsWith("=", StringComparison.Ordinal))
                trimmed = trimmed.Substring(1).Trim();
            return ExcelErrorValues.Contains(trimmed);
        }

        public static bool IsNumericOrDate(string value)
        {
            if (string.IsNullOrEmpty(value)) return true;
            string trimmed = value.Trim();

            // CVErr 错误标记原样保留(技术信息,非隐私)。
            if (IsExcelErrorValue(trimmed)) return true;

            // 纯数字（含小数、千分位、负号、科学计数）
            if (decimal.TryParse(trimmed, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                return true;

            // 日期格式 yyyy-mm-dd / yyyy/mm/dd / yyyy-mm
            if (Regex.IsMatch(trimmed, @"^\d{4}[-/]\d{1,2}([-/]\d{1,2})?$"))
                return true;

            // 百分比
            if (trimmed.EndsWith("%") && decimal.TryParse(trimmed.TrimEnd('%'),
                NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                return true;

            return false;
        }

        /// <summary>构建别名映射 JSON（格式：{"真实值":"SYN_N",...}）。</summary>
        public string GetAliasMapJson()
        {
            if (_realToLabel.Count == 0) return null;
            var sb = new StringBuilder();
            sb.Append("{");
            bool first = true;
            foreach (var entry in _realToLabel)
            {
                if (!first) sb.Append(",");
                first = false;
                sb.Append("\"" + EncodeJsonString(entry.Key) + "\":");
                sb.Append("\"" + EncodeJsonString(entry.Value) + "\"");
            }
            sb.Append("}");
            return sb.ToString();
        }

        /// <summary>从另一份别名映射 JSON 合并（用于读取工具/console.log 与 report 映射合并）。</summary>
        public void MergeAliasMap(string aliasMapJson)
        {
            if (string.IsNullOrEmpty(aliasMapJson)) return;
            foreach (var kv in ParseAliasMap(aliasMapJson))
            {
                if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                {
                    if (!_realToLabel.ContainsKey(kv.Key))
                        _realToLabel[kv.Key] = kv.Value;
                }
            }
        }

        // ── JSON 字符串编解码（与 PrivacyPipeline.ParseAliasMap 一致的轻量实现）──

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

        /// <summary>解码 JSON 字符串字面量（strStart/strEnd 指向首尾引号，含引号）。</summary>
        private static string DecodeJsonLiteral(string full, int strStart, int strEnd)
        {
            // strStart..strEnd 含引号；取引号内部
            if (strEnd <= strStart + 1) return "";
            string body = full.Substring(strStart + 1, strEnd - strStart - 1);
            var sb = new StringBuilder();
            int i = 0;
            while (i < body.Length)
            {
                char c = body[i];
                if (c == '\\' && i + 1 < body.Length)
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
                    i += 2;
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        private static List<KeyValuePair<string, string>> ParseAliasMap(string aliasMapJson)
        {
            var result = new List<KeyValuePair<string, string>>();
            string trimmed = aliasMapJson.Trim();
            if (!trimmed.StartsWith("{") || !trimmed.EndsWith("}")) return result;
            string body = trimmed.Substring(1, trimmed.Length - 2);
            int pos = 0;
            while (pos < body.Length)
            {
                int keyStart = body.IndexOf('"', pos);
                if (keyStart < 0) break;
                int keyEnd = FindJsonStringEnd(body, keyStart);
                if (keyEnd < 0) break;
                string key = DecodeJsonLiteral(body, keyStart, keyEnd);

                int colon = body.IndexOf(':', keyEnd);
                if (colon < 0) break;
                int valStart = body.IndexOf('"', colon + 1);
                if (valStart < 0) break;
                int valEnd = FindJsonStringEnd(body, valStart);
                if (valEnd < 0) break;
                string val = DecodeJsonLiteral(body, valStart, valEnd);

                result.Add(new KeyValuePair<string, string>(key, val));
                pos = valEnd + 1;
            }
            return result;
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

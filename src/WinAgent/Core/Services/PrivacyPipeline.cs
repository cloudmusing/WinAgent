using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinAgent.Core.Configuration;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 统一隐私管道（ADR v4 两档：full / encrypt）：把"正向脱敏 + 反向还原 + 别名映射状态"
    /// 收敛进一个 per-conversation 实例。所有工具数据流的双向通道。
    ///
    /// 数据流（双向对称）：
    ///   出方向：本机数据 → 工具原始结果 → ApplyToToolResult → (llmView 给云端含LABEL, uiView 给本地含真实值)
    ///                            └─ 内部完成：完整 raw 脱敏 → 累积 LABEL→真实值 → 截断 → 反向还原
    ///   入方向：LLM → 工具调用参数 → ApplyToToolArguments → 本地执行（还原 LABEL 为真实值）
    ///   assistant 文本(含LABEL) → RestoreText → uiView（用同一份累积映射）
    ///
    /// 关键不变量：
    ///   - "脱敏必须在完整 raw、截断在后"由本管道内部保证（曾因拆分而回归过）。
    ///   - 别名映射表（真实值↔LABEL）本身是敏感数据，仅存于本对象内存 + 本地 DB 的 alias_map 列，
    ///     永不进 llmView / llm_content / 云端。
    ///   - llmView 永远只含 SYN_N，uiView 含真实值。
    ///   - 档位判断在管道内部（full 直通 / encrypt 双向转换），调用方不感知档位。
    /// </summary>
    public class PrivacyPipeline
    {
        // 并发门（方案 C2，2026-10-02 并行子 run）：别名表/顺序表/匿名器是可变共享状态，
        // 并行委派的参数还原/结果过滤/别名导入必须互斥。粗粒度按调用次数（每工具调用一次），
        // 非热路径，锁开销可忽略。
        private readonly object _sync = new object();
        private readonly string _privacyLevel;
        private readonly int _maxToolResultRows;
        private readonly int _maxToolResultSize;

        // SYN_N → 真实值。跨工具调用累积；per-conversation 生命周期，切换对话由调用方重置。
        private readonly Dictionary<string, string> _labelToReal =
            new Dictionary<string, string>(StringComparer.Ordinal);

        // ── 子智能体别名增量导出（2026-09-14 子智能体一期，审核 H1 修复）──
        // LABEL 首次添加顺序（MergeAliasMap 追加，永不删除）：TakeAliasMapDelta 按此切
        // "上次导出之后新增"的增量。子 run 的工具结果不落库（转录用完即弃），其产生的
        // 别名映射没有随消息持久化的出口——depute 报告消息的 alias_map 列由此方法供给，
        // 重载会话后 LoadAliasMaps 才能重建（否则报告里的 SYN_N 还原失败 + ApplyToToolArguments
        // 把裸 SYN_N 写进单元格，P0-9 形态回归）。主线读工具自己的 aliasMapJson 仍随各自
        // 消息落库，增量里可能重复含它们——重载合并幂等，多导不伤。
        private readonly List<string> _labelOrder = new List<string>();
        private int _aliasDeltaBaseline;

        // P0-9 修复:会话级单例 anonymizer,使跨工具调用的 SYN_N 编号连续。
        // 旧逻辑每次工具调用在 ToolResultPrivacyFilter 里 new 一个 ValueAnonymizer,_counter 从 0 起 →
        // SYN_1 跨调用复用 → 回填串数据。现在懒初始化一次,把已有 _labelToReal 反转为 real→label 种子灌入。
        // 懒初始化:必须等首次 ApplyToToolResult 调用时 _labelToReal 已被 LoadAliasMaps 灌好(重载场景)。
        private ValueAnonymizer _sessionAnonymizer;

        // 碰撞根治:历史 alias_map 里出现过"同 SYN_N 指不同 real"的 LABEL 集合。
        // RestoreText 对这些 LABEL 保留裸 SYN_N(不还原),避免用 last-write-wins 的错 map 把张三还原成李四。
        // 只有重载旧(修复前)碰撞历史时才非空;新会话永远空。HashSet 幂等(硬约束2)。
        private readonly HashSet<string> _collidingLabels = new HashSet<string>(StringComparer.Ordinal);

        // 碰撞根治:所有历史 alias_map 里出现过的 SYN_N 的最大编号。
        // GetOrCreateAnonymizer 用它作为 counter 下限,保证新分配的 SYN_N 严格大于历史任何编号,
        // 绝不与历史冲突。必须在 MergeAliasMap 解析 kv 时取 max(硬约束1:不能从最终 _labelToReal 取,
        // 因为 last-write-wins 会把大编号 real 丢掉导致 max 偏小)。
        private int _maxHistoricalLabelIndex;

        // 复用 ValueAnonymizer.LabelRegex（SYN_\d+），保证生成端与还原端格式一致。
        private static readonly Regex LabelRegex = ValueAnonymizer.LabelRegex;

        public bool IsRawMode => _privacyLevel == "full" || string.IsNullOrEmpty(_privacyLevel);

        public PrivacyPipeline(AgentConfig config, int contextWindow = 0)
        {
            _privacyLevel = config?.PrivacyLevel ?? "anonymous";
            int size = config?.MaxToolResultSize ?? 262144;
            int rows = config?.MaxToolResultRows ?? 2000;
            ApplyAdaptiveLimits(contextWindow, ref size, ref rows);
            _maxToolResultSize = size;
            _maxToolResultRows = rows;
        }

        // 兼容：直接指定档位与阈值（测试用）。
        public PrivacyPipeline(string privacyLevel, int maxToolResultRows = 2000, int maxToolResultSize = 262144, int contextWindow = 0)
        {
            _privacyLevel = privacyLevel ?? "anonymous";
            int size = maxToolResultSize;
            int rows = maxToolResultRows;
            ApplyAdaptiveLimits(contextWindow, ref size, ref rows);
            _maxToolResultSize = size;
            _maxToolResultRows = rows;
        }

        /// <summary>
        /// 阶段4:阈值随当前模型 context window 自适应(只放大不缩小显式配置)。
        /// 大窗口模型(1M)允许更大工具结果,避免基于旧小窗口模型设的低阈值过度截断;
        /// 小窗口模型保持显式配置不变。用 ref 是因 _maxToolResultSize/_maxToolResultRows 是 readonly,
        /// 只能在构造函数赋值——故以局部变量算好后回传。
        /// ★红线:本逻辑只在 PrivacyPipeline,绝不进 AgentSession 的 budget 公式(后者独立管理消息级压缩)。
        /// </summary>
        private static void ApplyAdaptiveLimits(int contextWindow, ref int size, ref int rows)
        {
            if (contextWindow <= 0) return;
            // contextWindow 是 token 数;工具结果阈值是 char 数。保守估算:0.5 char 预算 / token-window。
            // 1M token → ~500K chars(500KB);200K → ~100K(100KB)。只放大不缩小。
            //
            // 抬升天花板(2026-09-13 修订,WS0 生产实锤):天花板=AgentConfig 现行默认(262144/2000,
            // 对齐 Claude Code ~2000行/256KB)。原实现 1M 窗口 → adaptive 500K chars/8333 行,超过
            // 现行默认,等于变相无上限——conv1940 实测 describe 单条结果 305,535 字符(占该会话
            // 工具结果字节 79%),用户 config 的 51200/200 在主力模型上从未生效。自适应初衷只是
            // 把旧版小默认抬到现代默认(旧值 200 行会把千行 VBA 模块拦腰截断),不是解除上限。
            // 字面量与 AgentConfig.MaxToolResultSize/MaxToolResultRows 默认值保持同步。
            long adaptiveSize = Math.Min((long)(contextWindow * 0.5), 262144);
            if (adaptiveSize > size) size = (int)Math.Min(adaptiveSize, int.MaxValue);
            int adaptiveRows = Math.Min((int)(adaptiveSize / 60), 2000);  // 估算平均行长 60 chars
            if (adaptiveRows > rows) rows = adaptiveRows;
        }

        /// <summary>
        /// P0-A:供工具层(ScriptTools)复用会话级单例 anonymizer 的公开入口。
        /// 返回 encrypt 模式的会话 anonymizer;非 encrypt 或独立运行返回 null。
        /// </summary>
        public ValueAnonymizer GetSessionAnonymizerForTools() => GetOrCreateAnonymizer();

        /// <summary>
        /// P0-9:获取或创建会话级单例 ValueAnonymizer。把当前 _labelToReal(LABEL→real)
        /// 反转为 real→label 种子灌入,使后续工具调用的 SYN_N 编号续接而非从 1 重置。
        /// 仅在 encrypt 模式下有意义;其他模式返回 null(调用方按 null 回退到旧 new 逻辑)。
        ///
        /// 碰撞根治(修复2,硬约束4):创建单例时快照 _maxHistoricalLabelIndex 作 counter 下限。
        /// 必须保证 LoadAliasMaps(灌历史、算 _maxHistoricalLabelIndex)早于首次 ApplyToToolResult(触发本方法)。
        /// 当前调用链:ChatPane OnLoadConversation/续聊 先 LoadAliasMaps,用户发消息才 AgentLoop→ApplyToToolResult。满足。
        /// 单例创建后 _maxHistoricalLabelIndex 变化不影响已建单例(counter 已固化)。
        /// </summary>
        private ValueAnonymizer GetOrCreateAnonymizer()
        {
            lock (_sync)
            {
                if (_sessionAnonymizer != null) return _sessionAnonymizer;
                // 仅 encrypt 档需要单例;非 encrypt 走旧 per-call new 逻辑即可(测试兼容)。
                if (!string.Equals(_privacyLevel, "encrypt", StringComparison.OrdinalIgnoreCase))
                    return null;

                var seed = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in _labelToReal)
                {
                    // _labelToReal: LABEL → real; 反转为 real → LABEL
                    if (!seed.ContainsKey(kv.Value))
                        seed[kv.Value] = kv.Key;
                }
                _sessionAnonymizer = new ValueAnonymizer(true, seed);
                // 修复2:counter 下限取 max(seed 自算的最大编号, 历史 SYN_N 最大编号)。
                // seed 自算 max 可能 < _maxHistoricalLabelIndex(碰撞丢了大编号 real),
                // 故用历史最大编号兜底,保证新 SYN_N > 历史任何编号。
                _sessionAnonymizer.EnsureCounterAtLeast(_maxHistoricalLabelIndex);
                return _sessionAnonymizer;
        
            }
}

        /// <summary>
        /// 处理工具结果，返回 (llmView, uiView, aliasMapJson)。
        /// 内部保证：读取/执行工具在【完整 raw】上过滤，再截断；其余路径先截断再过滤。
        /// 对执行工具产生的别名映射会累积进 _labelToReal，供后续 RestoreText 使用；
        /// 同时通过 aliasMapJson 返回本次调用产生的映射，供调用方持久化（重载时精确重建）。
        /// </summary>
        public (string llmView, string uiView, string aliasMapJson) ApplyToToolResult(string toolName, string rawResult, bool isError)
        {
            lock (_sync)
            {
                bool requiresRawReadFiltering = !isError &&
                    ToolResultPrivacyFilter.RequiresRawReadFiltering(toolName, _privacyLevel);
                bool requiresRawExecutionFiltering = !isError &&
                    ToolResultPrivacyFilter.RequiresRawExecutionFiltering(toolName, _privacyLevel);

                string resultForLlm;
                string resultForUi;
                string aliasMapJson = null;

                if (requiresRawReadFiltering || requiresRawExecutionFiltering)
                {
                    // 读取/执行工具（encrypt）：必须在【截断前的完整 raw】上做脱敏
                    // （JSON 结构解析、report.aliases 提取、字段保留都需要完整文本）
                    // P0-9:传入会话级单例 anonymizer,使 SYN_N 编号跨工具调用连续。
                    resultForLlm = ToolResultPrivacyFilter.Filter(
                        toolName, rawResult, _privacyLevel, false, out aliasMapJson, GetOrCreateAnonymizer());
                    resultForLlm = Truncate(toolName, resultForLlm);

                    if (!string.IsNullOrEmpty(aliasMapJson))
                    {
                        // 累积 LABEL→真实值映射（供后续 assistant 文本还原用）
                        MergeAliasMap(aliasMapJson);
                        // UI 从「加密视图 + 映射」还原真实值
                        resultForUi = AliasRestorer.RestoreFromMap(resultForLlm, aliasMapJson);
                    }
                    else
                    {
                        // 无别名产生：UI 显示原始真实值（截断后）
                        resultForUi = Truncate(toolName, rawResult);
                    }
                }
                else if (ToolResultPrivacyFilter.RequiresRestoreBranch(toolName) && !isError)
                {
                    // 子智能体报告（depute_exploration，2026-09-14 一期；2026-10-02 改名）：结果是 LLM 生成文本，
                    // SYN_N 已按会话视图内嵌——llmView 截断透传（云端读 SYN_N 与主线一致）；
                    // uiView 用共享映射还原真实值（工具卡不裸 SYN_N）；aliasMapJson 输出子 run
                    // 期间新增的映射增量（随报告消息落库，重载后还原/写参数回填都靠它）。
                    resultForLlm = Truncate(toolName, rawResult);
                    resultForUi = RestoreText(resultForLlm);
                    aliasMapJson = TakeAliasMapDelta();
                }
                else
                {
                    // raw 模式(full) / 非读非执行工具 / 错误：先截断再（对错误）按隐私过滤
                    string truncated = Truncate(toolName, rawResult);
                    // 外部网络工具（encrypt，用户裁定 2026-10-15）：入方向已把查询/URL 还原成真实值外发
                    // （发 SYN_N 占位符=搜索无意义）；出方向的 query 回显/网页内容须重新匿名化，
                    // 云端 LLM 仍只见 SYN_N。本地 uiView 保持真实值。
                    var forLlm = truncated;
                    if (!isError && !IsRawMode && (toolName == "web_search" || toolName == "web_fetch"))
                        forLlm = AnonymizeKnownValues(forLlm);
                    resultForLlm = ToolResultPrivacyFilter.Filter(
                        toolName, forLlm, _privacyLevel, isError);
                    resultForUi = truncated; // 本地 UI 显示真实值（与其他工具 uiView 口径一致）
                }

                return (resultForLlm, resultForUi, aliasMapJson);
        
            }
}

        /// <summary>
        /// 处理工具调用【入方向】参数（LLM → 本地执行），与出方向 ApplyToToolResult 对称。
        ///
        /// LLM 在 encrypt 模式下只看到 SYN_N（它在加密工具结果里看到的别名直接抄进写入参数），
        /// 若不还原，SYN_N 会被原样写入本机数据（如单元格）。
        /// 管道按档位决定是否转换：
        ///   - full(raw) → 直通，零转换（与出方向的 raw 分支一致）
        ///   - encrypt   → 复用 RestoreText 把参数里的 SYN_N 还原为真实值
        ///
        /// 调用方（AgentLoop）应：用返回值做本地执行 + UI 显示；
        /// 原始 tc.Function.Arguments 不动，进 LLM 会话历史保持 LABEL（不泄露真实值给云端）。
        ///
        /// 安全性：RestoreText 在无 SYN_\d+ 匹配时提前 return 零开销（读取工具的参数是地址，
        /// 无 LABEL）；对 JSON 结构无损——LABEL 只出现在字符串值里，键/结构不含该模式。
        /// </summary>
        public string ApplyToToolArguments(string toolName, string argsJson)
        {
            lock (_sync)
            {
                if (IsRawMode) return argsJson;
                if (string.IsNullOrEmpty(argsJson)) return argsJson;
                return RestoreText(argsJson);
        
            }
}

        /// <summary>
        /// read_session 专用（会话轨迹 P4）：把外部（历史）会话的别名映射【平移重编号】后并入当前管道，
        /// 并返回文本平移函数（旧 SYN_N → 新 SYN_(base+N)）。
        ///
        /// 为什么不能直灌（LoadAliasMaps）：中途并入会让当前会话自己的低编号 LABEL 进
        /// _collidingLabels（同 SYN_N 指不同 real）→ RestoreText/ApplyToToolArguments 不再还原
        /// → 裸 SYN_N 可能写入单元格（P0-9 形态复发）；且"单例创建后 counter 固化"（见
        /// GetOrCreateAnonymizers 注释）会让并入后新分配的标签继续与并入标签撞号。
        /// 平移方案：base = 当前 _maxHistoricalLabelIndex，外部 SYN_N → SYN_(base+N)——新编号
        /// 严格大于当前任何编号，零碰撞；并入后对现存单例补 EnsureCounterAtLeast 续编。
        /// 调用方须先用返回的平移函数重写外部 LlmContent 片段再回喂模型（模型看到的新 LABEL
        /// 可被写参还原，与当前会话自有 LABEL 零冲突）。无可并入映射时返回 null（平移恒等）。
        /// </summary>
        public Func<string, string> ImportExternalAliases(IEnumerable<string> aliasMapJsons)
        {
            lock (_sync)
            {
                if (aliasMapJsons == null) return null;

                // 收集外部 label→real（按序首见；同 label 不同 real 的坏数据跳过，与 MergeAliasMap 保守语义一致）
                var external = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var json in aliasMapJsons)
                {
                    if (string.IsNullOrEmpty(json)) continue;
                    foreach (var kv in ParseAliasMap(json))
                    {
                        if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value)
                            && !external.ContainsKey(kv.Value))
                        {
                            external[kv.Value] = kv.Key;
                        }
                    }
                }
                if (external.Count == 0) return null;

                int maxIndex = _maxHistoricalLabelIndex;
                var translate = new Dictionary<string, string>(StringComparer.Ordinal);
                var shifted = new Dictionary<string, string>(StringComparer.Ordinal); // real → 新LABEL（MergeAliasMap 入参形态）
                foreach (var kv in external)
                {
                    int n = ParseLabelIndexSafe(kv.Key);
                    if (n <= 0) continue; // 非 SYN_N 形态（理论不可达，防御）
                    string newLabel = "SYN_" + (maxIndex + n);
                    translate[kv.Key] = newLabel;
                    if (!shifted.ContainsKey(kv.Value))
                        shifted[kv.Value] = newLabel;
                }
                if (translate.Count == 0) return null;

                // 并入（平移后编号 > 当前 max：MergeAliasMap 零碰撞，_maxHistoricalLabelIndex 抬至 base+maxN）
                MergeAliasMap(SafeJson.Serialize(shifted, indent: false));
                // 已存在的会话单例 counter 补抬——否则后续新分配从旧 counter 起步会与并入标签撞号。
                _sessionAnonymizer?.EnsureCounterAtLeast(_maxHistoricalLabelIndex);

                // 单趟正则求值器平移：逐词 sb.Replace 会连环误替换
                //（SYN_1→SYN_6 后，SYN_6→SYN_11 会把刚平移出来的编号再改一次）。
                return text =>
                {
                    if (string.IsNullOrEmpty(text) || !LabelRegex.IsMatch(text)) return text;
                    return LabelRegex.Replace(text, m => translate.TryGetValue(m.Value, out var nl) ? nl : m.Value);
                };
        
            }
}

        /// <summary>
        /// 把 assistant 文本中的 SYN_N 还原为真实值（UI 视图）。
        /// 按 LABEL 长度降序替换，避免 SYN_1 误伤 SYN_10。
        ///
        /// 合成 token 兼底（2026-07-21）：若文本含 SYN_N~X 这种「SYN_N + 延续符」的
        /// 合成 token（LLM 违规把多个 LABEL 简写合并产生），先暂存保护，再做正常替换，
        /// 最后还原。否则 sb.Replace("SYN_49","tG") 会把 SYN_49~2 部分替换成残缺的 tG~2。
        /// </summary>
        public string RestoreText(string text)
        {
            lock (_sync)
            {
                if (string.IsNullOrEmpty(text) || _labelToReal.Count == 0) return text;
                if (!LabelRegex.IsMatch(text)) return text;

                // 兼底：先把合成 token（SYN_N~X、SYN_N-X、SYN_N.X、SYN_N/X）暂存为私有占位符，
                // 隔离它们，避免被正常 SYN_N 替换误伤。占位符用 \u0001（控制字符，正常文本不会出现）。
                var compositePlaceholders = new List<string>();
                string workText = ValueAnonymizer.CompositeLabelRegex.Replace(text, m =>
                {
                    // 把整个合成 token（如 SYN_49~2，但 regex 只匹配到 SYN_49~，后续 2 要一起保护）
                    // 实际上 regex 匹配 SYN_N+一个延续符，但合成 token 可能更长（SYN_49~2、SYN_49-abc）。
                    // 这里只暂存 regex 命中的部分（SYN_49~），其余延续字符（2）作为普通文本留着，
                    // 它们不含 SYN_N 模式，不会被误替换，安全。
                    compositePlaceholders.Add(m.Value);
                    return "\u0001" + (compositePlaceholders.Count - 1) + "\u0001";
                });

                // 检查暂存后是否还有 LABEL 需要还原（合成 token 已剥离，可能剩下的都是正常 LABEL）
                if (!LabelRegex.IsMatch(workText))
                {
                    // 没有正常 LABEL 了，直接还原占位符返回
                    return RestorePlaceholders(workText, compositePlaceholders);
                }

                var sorted = _labelToReal
                    // 碰撞根治(修复3,硬约束3):排除碰撞 LABEL(用 Where,非循环判断)。
                    // 碰撞 LABEL 的映射是 last-write-wins 的"保留第一次",不可信——还原会把历史文本里
                    // 的 SYN_N 错还原成第一个 real(可能本指另一个 real)。保留裸 SYN_N 更安全(丑但不骗 LLM)。
                    // 合成 token SYN_N~X 已在前面用 CompositeLabelRegex 暂存,碰撞 LABEL 的合成形态天然保留裸,无需额外处理。
                    .Where(kv => !_collidingLabels.Contains(kv.Key))
                    .OrderByDescending(kv => kv.Key.Length)
                    .ToList();
                var sb = new StringBuilder(workText);
                foreach (var entry in sorted)
                    sb.Replace(entry.Key, entry.Value);

                return RestorePlaceholders(sb.ToString(), compositePlaceholders);
        
            }
}

        /// <summary>把 \u0001N\u0001 占位符还原回原始合成 token 文本。</summary>
        private static string RestorePlaceholders(string text, List<string> placeholders)
        {
            if (placeholders == null || placeholders.Count == 0) return text;
            if (text.IndexOf('\u0001') < 0) return text;
            var sb = new StringBuilder(text);
            for (int i = 0; i < placeholders.Count; i++)
                sb.Replace("\u0001" + i + "\u0001", placeholders[i]);
            return sb.ToString();
        }

        /// <summary>
        /// 把文本中【已知别名映射的真实值】替换回 SYN_N（encrypt 档 web_search/web_fetch 结果回程专用，
        /// 用户裁定 2026-10-15：出站必须发真实值否则搜索无意义；「云端只见 SYN_N」不变量改由本方法保住——
        /// 查询回显/网页内容里出现的已知真实值在送 LLM 前重匿名化，本地 UI 仍显示真实值）。
        /// 按真实值长度降序替换防前缀遮蔽（"张三"不遮蔽"张三丰"）；raw 档直通；无已知映射零开销。
        /// 与 ApplyToToolArguments 同款 lock（本管道有 _sync）。
        /// </summary>
        public string AnonymizeKnownValues(string text)
        {
            if (IsRawMode || string.IsNullOrEmpty(text)) return text;
            lock (_sync)
            {
                if (_labelToReal.Count == 0) return text;
                foreach (var kv in _labelToReal.OrderByDescending(k => k.Value.Length))
                {
                    if (string.IsNullOrEmpty(kv.Value)) continue;
                    if (text.IndexOf(kv.Value, StringComparison.Ordinal) >= 0)
                        text = text.Replace(kv.Value, kv.Key);
                }
                return text;
            }
        }

        /// <summary>
        /// 从持久化的别名映射 JSON（每条形如 {"真实值":"SYN_N"}）精确重建 LABEL→真实值。
        /// 用于重载对话时恢复映射，零猜测（替代定界符反推）。
        /// </summary>
        public void LoadAliasMaps(IEnumerable<string> aliasMapJsons)
        {
            lock (_sync)
            {
                if (aliasMapJsons == null) return;
                foreach (var json in aliasMapJsons)
                    MergeAliasMap(json);
        
            }
}

        /// <summary>
        /// 导出上次调用之后新增的别名映射增量（{"真实值":"SYN_N"} JSON，紧凑形态；无新增返回 null），
        /// 并推进基线。供 depute 报告消息的 alias_map 列持久化（见字段 _labelOrder 注释）。
        /// 仅 AgentLoop 线程调用（主线 worker 串行），无需加锁。
        /// </summary>
        public string TakeAliasMapDelta()
        {
            lock (_sync)
            {
                if (_labelOrder.Count <= _aliasDeltaBaseline)
                {
                    _aliasDeltaBaseline = _labelOrder.Count;
                    return null;
                }
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = _aliasDeltaBaseline; i < _labelOrder.Count; i++)
                {
                    var label = _labelOrder[i];
                    // 碰撞 LABEL 不可信，不导出（重载侧 MergeAliasMap 同样会标记，保持一致语义）
                    if (_labelToReal.TryGetValue(label, out var real) && !_collidingLabels.Contains(label))
                        map[real] = label;
                }
                _aliasDeltaBaseline = _labelOrder.Count;
                return map.Count > 0 ? SafeJson.Serialize(map, indent: false) : null;
        
            }
}

        /// <summary>合并单条别名映射 JSON {"真实值":"SYN_N"} 进 _labelToReal（反转为 LABEL→真实值）。</summary>
        private void MergeAliasMap(string aliasMapJson)
        {
            if (string.IsNullOrEmpty(aliasMapJson)) return;
            foreach (var kv in ParseAliasMap(aliasMapJson))
            {
                if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                {
                    // 碰撞根治(硬约束1):先扫 kv.Value(SYN_N)取 max,必须在此处取,不能从最终 _labelToReal 取。
                    // 因为碰撞 last-write-wins 会把大编号 real 丢掉,导致 _maxHistoricalLabelIndex 偏小,
                    // 后续新工具调用分到 ≤ 历史的编号,重新碰撞。
                    int n = ParseLabelIndexSafe(kv.Value);
                    if (n > _maxHistoricalLabelIndex) _maxHistoricalLabelIndex = n;

                    if (_labelToReal.TryGetValue(kv.Value, out string existing))
                    {
                        if (existing != kv.Key)
                        {
                            // 碰撞根治(修复1):同 SYN_N 指向不同 real。旧逻辑 last-write-wins 覆盖 → seed 损坏 +
                            // RestoreText 用错 map 还原历史文本 → 串数据。改为:标记该 LABEL 为不可信(加入
                            // _collidingLabels,HashSet 幂等),且不覆盖(保留第一次,_labelToReal 仍指 existing)。
                            // RestoreText 对不可信 LABEL 保留裸 SYN_N 不还原(修复3)。
                            // "保留第一次" deterministic:LoadAliasMaps 按 ORDER BY seq 遍历,seq 最小的先入。
                            _collidingLabels.Add(kv.Value);
                            AppLogger.Warn($"别名碰撞(标记不可信,保留首次映射): {kv.Value} 保留 '{existing}', 跳过 '{kv.Key}'");
                        }
                        // existing == kv.Key:同 real 同 LABEL 重复灌入(纯重复),no-op。
                    }
                    else
                    {
                        // 首次见到该 LABEL,正常建立。（子智能体增量导出按此追加顺序切基线）
                        _labelToReal[kv.Value] = kv.Key;
                        _labelOrder.Add(kv.Value);
                    }
                }
            }
        }

        /// <summary>从 "SYN_N" 解析编号;非该格式返回 0。与 ValueAnonymizer.ParseLabelIndex 同义(这里独立实现避免可见性问题)。</summary>
        private static int ParseLabelIndexSafe(string label)
        {
            const string prefix = "SYN_";
            if (label != null
                && label.StartsWith(prefix, StringComparison.Ordinal)
                && int.TryParse(label.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                return n;
            return 0;
        }

        /// <summary>解析别名映射 JSON {"真实值":"SYN_N"} 为键值对列表。</summary>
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
                if (!TryReadJsonString(body, keyStart, out int keyEnd, out string key)) break;
                int colon = body.IndexOf(':', keyEnd);
                if (colon < 0) break;
                int valStart = body.IndexOf('"', colon + 1);
                if (valStart < 0) break;
                if (!TryReadJsonString(body, valStart, out int valEnd, out string val)) break;
                result.Add(new KeyValuePair<string, string>(key, val));
                pos = valEnd + 1;
            }
            return result;
        }

        private static bool TryReadJsonString(string s, int start, out int end, out string value)
        {
            end = -1; value = null;
            if (start >= s.Length || s[start] != '"') return false;
            var sb = new StringBuilder();
            int i = start + 1;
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
                if (c == '"') { value = sb.ToString(); end = i; return true; }
                sb.Append(c); i++;
            }
            return false;
        }

        // ── 结构感知截断 ──
        // 原 Truncate 用 Split('\n') 按物理行硬切,对 indented JSON 会切在数组/对象中间产出残缺 JSON。
        // 新版:JSON 结果按 JsonValueKind 识别"主导载体"(数组/字符串化数组/单大字符串),
        // 按完整元素或 head/tail 截断,保留所有非主体标量元数据(count/totalMatches/rowCount 等),
        // 用 JsonElement.WriteTo 做 raw-token 拷贝保数字精度(1.00/4936.07 不漂移)。
        // 非 JSON(markdown/纯文本)走 head 文本截断;Parse 失败 fallback 文本截断(绝不抛给调用方)。
        // 线程安全:本方法在 AgentLoop 线程调用(非 COM STA),JsonDocument/Utf8JsonWriter 不触发反射 emit。
        private static readonly JsonWriterOptions SJsonOpts =
            // WS2（2026-09-14 改紧凑）：截断重写此前固定 Indented=true——上游紧凑化后截断路径会把
            // 结果重新缩进化（白 compact），且 keep=budget/avg 按输入 avg 估算、输出按缩进写，
            // 产物可超上限 40-80%。改紧凑输出后：输入 pretty 时 avg ≥ 紧凑输出单元素体积，
            // keep 估算落在保守方向（安全）。
            new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private string Truncate(string toolName, string result)
        {
            if (string.IsNullOrEmpty(result)) return result;
            // 错误信息豁免(顺带对齐:框架级异常用 [ERROR],工具业务错误用 ERROR:)
            if (result.StartsWith("[ERROR]") || result.StartsWith("ERROR:")) return result;

            bool overSize = result.Length > _maxToolResultSize;
            bool overRows = false;
            int lineCount = 0;
            // 仅当可能超行(长度 > 行限*2)或已超尺寸时才数行,避免小结果也 Split
            if (overSize || result.Length > _maxToolResultRows * 2)
            {
                lineCount = CountLines(result);
                overRows = lineCount > _maxToolResultRows;
            }
            if (!overSize && !overRows) return result;  // 热路径:未超阈值原样返回

            // 非 JSON(markdown 表格/纯文本)→ head 文本截断
            string trimmed = result.TrimStart();
            if (trimmed.Length == 0 || trimmed[0] != '{')
                return TruncateTextHead(result, lineCount);

            // JSON → 结构感知截断;任何异常 fallback 到文本截断
            try { return TruncateJson(result); }
            catch { return TruncateTextHead(result, lineCount); }
        }

        private static int CountLines(string s)
        {
            int n = 1;
            for (int i = 0; i < s.Length; i++) if (s[i] == '\n') n++;
            return n;
        }

        // 非 JSON / fallback:head 文本截断(保留原行为)+ 单行长文本的尺寸兜底
        private string TruncateTextHead(string result, int lineCount)
        {
            if (lineCount > _maxToolResultRows)
            {
                var lines = result.Split('\n');
                int shown = lines.Length > _maxToolResultRows + 5 ? _maxToolResultRows : lines.Length;
                return string.Join("\n", lines, 0, shown)
                     + $"\n\n[Showing {shown} of {lines.Length} rows. Use a more specific range query.]";
            }
            return TruncateBySize(result);
        }

        // 尺寸兜底硬切(最后手段):尽量在 } 或 ] 边界切,保持可解析
        private string TruncateBySize(string result)
        {
            int cut = -1;
            for (int i = _maxToolResultSize; i >= _maxToolResultSize / 2; i--)
            {
                if (i >= result.Length) continue;
                char c = result[i];
                if (c == '}' || c == ']') { cut = i + 1; break; }
            }
            if (cut < 0 || cut > result.Length) cut = Math.Min(_maxToolResultSize, result.Length);
            return result.Substring(0, cut) + "\n\n[Result truncated. Data may be incomplete.]";
        }

        // JSON 结构感知截断:识别主导载体并按类型截断
        private string TruncateJson(string result)
        {
            using var doc = JsonDocument.Parse(result);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return TruncateBySize(result);

            // 识别主导载体:占 rawText 最大的 Array 或 String 属性
            string mainField = null;
            long mainLen = 0;
            JsonValueKind mainKind = JsonValueKind.Undefined;
            long nonMainLen = 0;

            foreach (var prop in root.EnumerateObject())
            {
                long len;
                try { len = prop.Value.GetRawText().Length; }
                catch { len = 0; }
                var kind = prop.Value.ValueKind;
                bool candidate = (kind == JsonValueKind.Array) || (kind == JsonValueKind.String);
                if (candidate && len > mainLen)
                {
                    if (mainField != null) nonMainLen += mainLen;  // 前任主导降级为非主体
                    mainField = prop.Name; mainLen = len; mainKind = kind;
                }
                else nonMainLen += len;
            }

            // 无明显主体(最大字段 < 总量30%)→ 多个小字段平分,无法结构化,fallback
            if (mainField == null || mainLen < result.Length * 0.3)
                return TruncateBySize(result);

            // 主体预算 = 总预算*0.65 - 非主体字段;保底 20%
            long budget = (long)(_maxToolResultSize * 0.65) - nonMainLen;
            if (budget < _maxToolResultSize * 0.2) budget = (long)(_maxToolResultSize * 0.2);

            if (mainKind == JsonValueKind.Array)
                return RewriteArrayField(root, mainField, budget);

            // String:可能是字符串化数组(read_range format=json 的 data)或单大字符串(vba code/js output)
            string s;
            try { s = root.GetProperty(mainField).GetString(); }
            catch { s = null; }
            if (!string.IsNullOrEmpty(s) && s.Length > 1 && s[0] == '[')
            {
                try
                {
                    using var inner = JsonDocument.Parse(s);
                    if (inner.RootElement.ValueKind == JsonValueKind.Array)
                        return RewriteStringArrayField(root, mainField, inner.RootElement, budget);
                }
                catch { /* 不是合法数组,走单字符串分支 */ }
            }
            return RewriteLongStringField(root, mainField, s, budget);
        }

        // (a) 数组字段按完整元素截断
        private string RewriteArrayField(JsonElement root, string fieldName, long budget)
        {
            var items = new List<JsonElement>();
            long elemLenSum = 0;
            foreach (var item in root.GetProperty(fieldName).EnumerateArray())
            {
                items.Add(item);
                try { elemLenSum += item.GetRawText().Length; } catch { }
            }
            int total = items.Count;
            if (total == 0) return TruncateBySize(root.GetRawText());
            double avg = (double)elemLenSum / total;
            int keep = Math.Max(1, Math.Min(total, (int)(budget / Math.Max(avg, 1))));
            bool truncated = keep < total;

            // 阶段验证修复(林氏表 9036 合并实测发现):当工具层(ToolResultPaginator 或 proxy 子范围)已注入
            // 分页字段,而本层又把主体数组从 total 砍到 keep 时,必须协调这些字段——否则外层 shown=total
            // (声称给了 N 个)但实际只保留 keep 个,LLM 按 nextOffset=offset+total 翻页会跳过 keep..total-1
            // 的数据(每页丢失 total-keep 个,林氏表场景每页丢 ~700 个,10 页丢 6000+)。
            // 协调:shown=keep(实际), nextOffset=offset+keep(连续不跳), hasMore=offset+keep<数据总数。
            int pageOffset = root.TryGetProperty("offset", out var po) && po.ValueKind == JsonValueKind.Number ? po.GetInt32() : 0;
            int pageTotal = 0;
            if (root.TryGetProperty("total", out var pt) && pt.ValueKind == JsonValueKind.Number) pageTotal = pt.GetInt32();
            else if (root.TryGetProperty("totalRows", out var tr) && tr.ValueKind == JsonValueKind.Number) pageTotal = tr.GetInt32();

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, SJsonOpts))
            {
                writer.WriteStartObject();
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Name == fieldName)
                    {
                        writer.WritePropertyName(fieldName);
                        writer.WriteStartArray();
                        for (int i = 0; i < keep; i++) items[i].WriteTo(writer);
                        writer.WriteEndArray();
                    }
                    else if (truncated && pageTotal > 0 && prop.Name == "shown")
                    {
                        writer.WritePropertyName("shown"); writer.WriteNumberValue(keep);
                    }
                    else if (truncated && pageTotal > 0 && prop.Name == "nextOffset")
                    {
                        writer.WritePropertyName("nextOffset"); writer.WriteNumberValue(pageOffset + keep);
                    }
                    else if (truncated && pageTotal > 0 && prop.Name == "hasMore")
                    {
                        writer.WritePropertyName("hasMore"); writer.WriteBooleanValue(pageOffset + keep < pageTotal);
                    }
                    else prop.WriteTo(writer);
                }
                if (truncated) WriteTruncationFields(writer, keep, total,
                    $"Showing {keep} of {total} elements in '{fieldName}'. Refine query (smaller range / offset+limit) for the rest.");
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        // (b) 字符串化数组字段:截断内层数组,重新序列化为字符串值
        private string RewriteStringArrayField(JsonElement root, string fieldName, JsonElement innerArray, long budget)
        {
            var items = new List<JsonElement>();
            long elemLenSum = 0;
            foreach (var item in innerArray.EnumerateArray())
            {
                items.Add(item);
                try { elemLenSum += item.GetRawText().Length; } catch { }
            }
            int total = items.Count;
            if (total == 0) return TruncateBySize(root.GetRawText());
            double avg = (double)elemLenSum / total;
            int keep = Math.Max(1, Math.Min(total, (int)(budget / Math.Max(avg, 1))));
            bool truncated = keep < total;

            // 内层截断后的紧凑数组字符串(raw-token 保真)
            string innerStr;
            using (var ims = new MemoryStream())
            {
                using (var iw = new Utf8JsonWriter(ims,
                    new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                {
                    iw.WriteStartArray();
                    for (int i = 0; i < keep; i++) items[i].WriteTo(iw);
                    iw.WriteEndArray();
                }
                innerStr = Encoding.UTF8.GetString(ims.ToArray());
            }

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, SJsonOpts))
            {
                writer.WriteStartObject();
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Name == fieldName)
                    {
                        writer.WritePropertyName(fieldName);
                        writer.WriteStringValue(innerStr);
                    }
                    else prop.WriteTo(writer);
                }
                if (truncated) WriteTruncationFields(writer, keep, total,
                    $"Showing {keep} of {total} elements in string field '{fieldName}'. Refine query for the rest.");
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        // (c) 单大字符串 head/tail
        private string RewriteLongStringField(JsonElement root, string fieldName, string s, long budget)
        {
            if (string.IsNullOrEmpty(s))
            {
                using var ms0 = new MemoryStream();
                using (var w0 = new Utf8JsonWriter(ms0, SJsonOpts)) { root.WriteTo(w0); }
                return Encoding.UTF8.GetString(ms0.ToArray());
            }
            int head = (int)Math.Min(budget * 0.45, int.MaxValue / 2);
            int tail = (int)Math.Min(budget * 0.45, int.MaxValue / 2);
            if (head < 1) head = 1;
            if (tail < 1) tail = 1;
            if (head + tail >= s.Length)
            {
                // 字符串本身在预算内 → 不截断,原样重写(超阈值原因在别处,交给上层 fallback)
                using var ms1 = new MemoryStream();
                using (var w1 = new Utf8JsonWriter(ms1, SJsonOpts)) { root.WriteTo(w1); }
                return Encoding.UTF8.GetString(ms1.ToArray());
            }
            string note = $"...[truncated {s.Length - head - tail} chars in '{fieldName}']...";
            string cut = s.Substring(0, head) + "\n" + note + "\n" + s.Substring(s.Length - tail);

            int omitted = s.Length - head - tail;
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, SJsonOpts))
            {
                writer.WriteStartObject();
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Name == fieldName)
                    {
                        writer.WritePropertyName(fieldName);
                        writer.WriteStringValue(cut);
                    }
                    else prop.WriteTo(writer);
                }
                writer.WritePropertyName("_truncated"); writer.WriteBooleanValue(true);
                writer.WritePropertyName("_truncationNote");
                writer.WriteStringValue($"Field '{fieldName}' head+tail truncated: {omitted} of {s.Length} chars omitted. Use startLine/lineCount or smaller batch for full content.");
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        // 注入截断元数据字段(下划线前缀=引擎注入,不与工具字段冲突;整个结果仍是合法 JSON,模型可结构化读取)
        private static void WriteTruncationFields(Utf8JsonWriter writer, int shown, int total, string note)
        {
            writer.WritePropertyName("_truncated"); writer.WriteBooleanValue(true);
            writer.WritePropertyName("_shown"); writer.WriteNumberValue(shown);
            writer.WritePropertyName("_total"); writer.WriteNumberValue(total);
            writer.WritePropertyName("_truncationNote"); writer.WriteStringValue(note);
        }
    }
}

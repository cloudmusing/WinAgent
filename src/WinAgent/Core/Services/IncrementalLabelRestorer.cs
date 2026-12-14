using System;
using System.Text;
using System.Text.RegularExpressions;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 流式增量 LABEL 还原器：在流式 token 逐个到达时，对累积文本做增量还原，
    /// 让 UI 流式过程就显示真实值而非裸 SYN_N。
    ///
    /// 核心难点：SYN_N 会被拆成多个 token（如 "S"、"YN_"、"1"），单个 token 无法还原。
    /// 解决：维护累积文本，每次追加后对「除尾部可能截断的 SYN_ 片段外」的内容做完整还原。
    /// 尾部若处于 SYN_ 的中途（如 "工资 SYN_"，数字还没来），暂时不还原这一段，
    /// 下一个 token 到了补全 "SYN_1" 再还原——瞬间延迟，用户几乎无感。
    ///
    /// 线程安全：本类不持锁，调用方（ChatPane.onText）需保证单线程访问（UI 线程）。
    /// 实际 onText 经 StreamingBatcher 合并后投递到 UI 线程，天然串行。
    /// </summary>
    public class IncrementalLabelRestorer
    {
        private readonly StringBuilder _accumulated = new StringBuilder();
        private readonly Func<string, string> _restoreFull;

        // 匹配 SYN_N（完整标记）。用于检测尾部是否处于标记的中途。
        private static readonly Regex LabelPattern = ValueAnonymizer.LabelRegex;
        // 匹配 SYN_ 标记的不完整前缀（如 "SYN"、"SYN_"、"SYN_1"），位于文本尾部。
        // 保守策略：至少要有 "SYN" 三连才算标记前缀（单独的 S/SY 太常见，不截断）。
        // 这样流式时 "S"、"SY" 单独到达不会被误当标记前缀截断正常文本；
        // 只有 "SYN" 出现后才进入"等待补全"状态。
        private static readonly Regex TrailingLabelPrefix =
            new Regex(@"SYN(?:_(?:\d*)?)?$", RegexOptions.Compiled);

        /// <param name="restoreFull">完整文本还原函数（通常是 PrivacyPipeline.RestoreText）。
        /// 传入完整文本，返回 SYN_N 全部还原为真实值的文本。</param>
        public IncrementalLabelRestorer(Func<string, string> restoreFull)
        {
            _restoreFull = restoreFull ?? (s => s);
        }

        /// <summary>
        /// 追加一个流式 chunk，返回可安全显示的「已还原完整文本」。
        /// 调用方应把返回值作为 SetLastTextContent 的参数全量覆盖 UI。
        /// </summary>
        public string AppendAndGetRestored(string chunk)
        {
            if (!string.IsNullOrEmpty(chunk))
                _accumulated.Append(chunk);

            string full = _accumulated.ToString();

            // 情况 1：没有 LABEL 映射或映射为空 → restoreFull 原样返回，直接显示。
            // 情况 2：尾部没有 LABEL 前缀 → 整个文本可安全还原。
            // 情况 3：尾部有 LABEL 前缀（可能正在流入 SYN_N）→
            //         截断尾部前缀段，只还原前面的部分 + 原样保留尾部前缀。
            //         这样避免把不完整的 "SYN_" 误还原（restoreFull 对不完整 LABEL 不动，安全），
            //         更重要的是避免 restoreFull 在"SYN_1"和"SYN_10"流到一半时误判。

            int safeEnd = full.Length;
            var trailingMatch = TrailingLabelPrefix.Match(full);
            if (trailingMatch.Success)
            {
                // 尾部有 LABEL 前缀。检查它是不是完整的 SYN_N（如 SYN_1）。
                // 如果完整（如 "SYN_12" 后跟空格），不截断；如果不完整，截断。
                // 判断"完整"：trailingMatch 捕获的片段能被 LabelPattern 完整匹配，
                // 且其后没有更多数字在流入。但流式下无法知道后面还有没有数字，
                // 保守做法：trailing 段一律保留原样不还原（哪怕它是 SYN_1 已完整），
                // 因为 SYN_1 后面可能还在流入 SYN_10 的 "0"。
                // 但这样会让最后一个 LABEL 始终延迟显示——可接受（下个 chunk 即补全）。
                // 更精确：若 trailing 段后面紧跟着非数字字符（如空格、中文、标点），
                // 说明 SYN_N 已结束，可安全还原。full 末尾就是 trailing，没有后续字符可判断。
                // 因此：trailing 段保留原样，只还原它之前的部分。
                safeEnd = trailingMatch.Index;
                if (safeEnd == 0)
                    return full; // 整个文本就是 LABEL 前缀（极少见），原样返回
            }

            // 还原安全部分
            string safePart = full.Substring(0, safeEnd);
            string restoredSafe = _restoreFull(safePart);
            // 拼上未还原的尾部
            if (safeEnd < full.Length)
                return restoredSafe + full.Substring(safeEnd);
            return restoredSafe;
        }

        /// <summary>重置累积缓冲（新一轮流式开始时调用）。</summary>
        public void Reset()
        {
            _accumulated.Clear();
        }

        /// <summary>累积缓冲非空（用于判断本阶段是否流过内容，决定是否需要收尾冲刷）。</summary>
        public bool HasContent => _accumulated.Length > 0;

        /// <summary>
        /// 收尾冲刷：对完整累积文本（含尾部）做一次完整还原。
        /// AppendAndGetRestored 为防 "SYN_1"/"SYN_10" 流到一半误还原，尾部 LABEL 前缀一律挂起；
        /// 若流恰好终结在 LABEL 上（如思考末句是 "…SYN_12"），该尾部永远不会被后续 chunk 补全，
        /// 需在阶段结束（正文首 token / 工具卡 / 流结束）时调用本方法做最终还原。
        /// </summary>
        public string FlushAndGetRestored()
        {
            return _restoreFull(_accumulated.ToString());
        }
    }
}

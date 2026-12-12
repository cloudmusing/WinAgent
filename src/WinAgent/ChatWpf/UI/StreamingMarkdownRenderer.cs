using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinAgent.ChatWpf.UI
{
    /// <summary>
    /// 增量 markdown 渲染器，用于流式输出期间。
    ///
    /// 关键设计：**完全弃用 FlowDocument/RichTextBox**，改用 StackPanel + TextBlock + Inlines。
    /// 原因(经社区/MSDN 调研确认)：RichTextBox/FlowDocument 每次改文档都要做整篇
    /// pagination + line breaking，是流式卡顿的根因；TextBlock 只重布局自身一个控件，
    /// 增量更新尾部是真正的 O(末段)。这是 ChatGPT 类网页在 WPF 里的等价做法。
    ///
    /// 增量模型(对齐 ChatGPT)：
    ///   - markdown 按行解析成块(段落/标题/列表/引用/表格/代码块)；
    ///   - 已"定稿"的块只渲染一次，缓存为 FrameworkElement 复用；
    ///   - 每 token 只重新渲染"当前未闭合的最后一块"(活跃段)，前面的定稿块直接复用；
    ///   - 流式结束(由 ChatMessageView 触发 Rebuild)时改用定稿渲染器收尾。
    ///
    /// "定稿"边界(保守安全)：只在最后一个空行 / 闭合代码围栏之后才定稿，
    /// 正在增长的段落/列表/代码块都留在活跃段 → 与全量渲染结果完全一致。
    /// </summary>
    internal sealed class StreamingMarkdownRenderer
    {
        private static readonly bool PerfDiagnosticsEnabled = false;
        private readonly Action<string> _openLink;
        private readonly Brush _emojiBrush;
        private readonly bool _showEmoji;
        private readonly ChatAppearanceSettings _appearance;
        private readonly double _availableWidth;

        // 宿主：垂直 StackPanel，挂一串 TextBlock/卡片(每块一个)。比 FlowDocument 轻得多。
        private readonly StackPanel _host;

        // 已定稿并挂进 _host 的元素(按顺序)。后续 token 直接复用，不再重建。
        private readonly List<FrameworkElement> _committedElements = new List<FrameworkElement>();
        // 当前活跃段(未定稿)的元素，每次 Update 重建后替换。
        private readonly List<FrameworkElement> _activeElements = new List<FrameworkElement>();
        // 已定稿的行数(到第 _committedLineCount 行，不含当前未闭合块)。
        private int _committedLineCount;
        // 已定稿行内容的指纹(逐行缓存，Ordinal 比较)。行数相同但内容被改写(如加密流分段校正、
        // SetLastTextContent 用完整正文覆盖)时，仅靠 newCommitted 与 _committedLineCount 比较
        // 无法发现变化——Update 的行数不前进分支不会 AppendCommitted →
        // _committedElements 一直显示旧文本。此处缓存定稿行本体，内容变化也触发 RebuildFromScratch。
        // 2026-10-01 由"整段 string.Join 拼指纹"改为逐行缓存+逐行 Ordinal 比较：
        // 检测语义完全等价（能发现任意一行被改写），但稳态（内容未变）零字符串分配——
        // 此前每 tick(33ms) Join 全部已定稿行，长回复每秒 MB 级 UI 线程垃圾。
        private readonly List<string> _committedFingerprintLines = new List<string>();
        // 上一次 Update 的全部文本，用于判断是否真的变化(避免空更新)。
        private string _lastFullText = string.Empty;
        // ── 诊断：统计 Update 调用次数与单次耗时，1s 打一条汇总 ──
        private int _diagUpdateCalls;
        private int _diagActiveLinesMax;
        private long _diagUpdateMsTotal;
        private int _diagActiveRebuilds;
        private int _diagCommittedLines;
        private string _diagLastSample = string.Empty;
        private static readonly System.Diagnostics.Stopwatch _diagSession = System.Diagnostics.Stopwatch.StartNew();
        private double _diagLastReportMs;

        public StreamingMarkdownRenderer(Action<string> openLink, Brush emojiBrush, bool showEmoji,
            ChatAppearanceSettings appearance, double availableWidth)
        {
            _openLink = openLink;
            _emojiBrush = emojiBrush;
            _showEmoji = showEmoji;
            _appearance = appearance ?? new ChatAppearanceSettings();
            _availableWidth = Math.Max(0, availableWidth);
            _host = new StackPanel { Margin = new Thickness(0) };
        }

        /// <summary>返回承载内容的 StackPanel(单例，跨 token 复用)。</summary>
        public StackPanel EnsureHost() => _host;

        /// <summary>用最新的全部 markdown 文本增量刷新。O(末段) 而非 O(整篇)。</summary>
        public void Update(string fullMarkdown)
        {
            var sw = PerfDiagnosticsEnabled ? System.Diagnostics.Stopwatch.StartNew() : null;
            if (fullMarkdown == _lastFullText) return;
            _lastFullText = fullMarkdown ?? string.Empty;

            var lines = SplitLines(_lastFullText);
            int newCommitted = ComputeCommittedLineCount(lines);

            if (newCommitted < _committedLineCount)
            {
                // 文本被改写(回退)：定稿边界后退，清空重建。
                RebuildFromScratch(lines);
                _diagActiveRebuilds++;
                DiagReport(sw?.ElapsedMilliseconds ?? 0, lines.Count, newCommitted);
                return;
            }

            if (newCommitted > _committedLineCount)
            {
                var newlyCommittedLines = lines.GetRange(_committedLineCount, newCommitted - _committedLineCount);
                AppendCommitted(newlyCommittedLines);
                _committedLineCount = newCommitted;
                _committedFingerprintLines.AddRange(newlyCommittedLines);
            }
            else if (newCommitted == _committedLineCount)
            {
                // 行数不变但内容可能被改写(如加密流 SetLastTextContent 用完整正文覆盖、
                // 或服务端对已定稿段做了修正)。仅靠行数比较发现不了——原实现跳过 AppendCommitted，
                // _committedElements 不重渲染 → 显示旧文本。这里逐行 Ordinal 比对检测内容变化，
                // 内容变了就 RebuildFromScratch 把已定稿块一并重建（首个差异行即短路）。
                bool rewritten = newCommitted != _committedFingerprintLines.Count;   // 防御：正常不会发生
                if (!rewritten)
                {
                    for (int i = 0; i < newCommitted; i++)
                    {
                        if (!string.Equals(lines[i], _committedFingerprintLines[i], StringComparison.Ordinal))
                        {
                            rewritten = true;
                            break;
                        }
                    }
                }
                if (rewritten)
                {
                    RebuildFromScratch(lines);
                    _diagActiveRebuilds++;
                    DiagReport(sw?.ElapsedMilliseconds ?? 0, lines.Count, newCommitted);
                    return;
                }
            }

            RefreshActive(lines);
            _diagActiveRebuilds++;
            DiagReport(sw?.ElapsedMilliseconds ?? 0, lines.Count, newCommitted);
        }

        // ── 诊断汇总：每 1s 打一条，看 Update 的真实开销 ──
        private void DiagReport(long msThisCall, int totalLines, int committed)
        {
            if (!PerfDiagnosticsEnabled) return;
            _diagUpdateCalls++;
            _diagUpdateMsTotal += msThisCall;
            _diagActiveLinesMax = Math.Max(_diagActiveLinesMax, totalLines - committed);
            _diagCommittedLines = committed;
            double now = _diagSession.ElapsedMilliseconds;
            if (now - _diagLastReportMs < 1000) return;
            _diagLastReportMs = now;
            int avgMs = _diagUpdateCalls == 0 ? 0 : (int)(_diagUpdateMsTotal / _diagUpdateCalls);
            string fullText = _lastFullText ?? string.Empty;
            string sample = fullText.Length <= 40 ? fullText : fullText.Substring(0, 40);
            WinAgent.Core.Services.AppLogger.Info(
                $"[SMR] calls={_diagUpdateCalls} avgMs={avgMs} maxActiveLines={_diagActiveLinesMax} committed={_diagCommittedLines} totalChars={fullText.Length} rebuilds={_diagActiveRebuilds} sample={sample}");
            _diagUpdateCalls = 0;
            _diagUpdateMsTotal = 0;
            _diagActiveRebuilds = 0;
            _diagActiveLinesMax = 0;
        }

        // ── 定稿边界计算(保守安全) ──
        // 只在空行 / 闭合代码围栏之后定稿；正在增长的段落/列表/代码块留在活跃段。
        private static int ComputeCommittedLineCount(List<string> lines)
        {
            if (lines.Count <= 1) return 0;

            int safe = 0;
            bool inCode = false;
            for (int i = 0; i < lines.Count - 1; i++)
            {
                string line = lines[i] ?? string.Empty;
                if (line.StartsWith("```"))
                {
                    if (inCode) { inCode = false; safe = i + 1; }
                    else inCode = true;
                    continue;
                }
                if (inCode) continue;
                if (string.IsNullOrWhiteSpace(line)) { safe = i + 1; continue; }
            }
            return safe;
        }

        // 把新定稿行渲染成元素并挂入 _host。
        private void AppendCommitted(List<string> newlyCommittedLines)
        {
            var generated = MarkdownFlowDocumentBuilder.BuildLightweightElements(
                string.Join("\n", newlyCommittedLines), _openLink, _emojiBrush, _showEmoji, _appearance, _availableWidth);
            foreach (var el in generated)
            {
                _host.Children.Add(el);
                _committedElements.Add(el);
            }
        }

        // 活跃段(未定稿)渲染：每次 Update 重建。
        private void RefreshActive(List<string> lines)
        {
            foreach (var el in _activeElements) _host.Children.Remove(el);
            _activeElements.Clear();

            if (_committedLineCount >= lines.Count) return;

            var activeLines = lines.GetRange(_committedLineCount, lines.Count - _committedLineCount);
            var generated = MarkdownFlowDocumentBuilder.BuildLightweightElements(
                string.Join("\n", activeLines), _openLink, _emojiBrush, _showEmoji, _appearance, _availableWidth);
            foreach (var el in generated)
            {
                _host.Children.Add(el);
                _activeElements.Add(el);
            }
        }

        private void RebuildFromScratch(List<string> lines)
        {
            foreach (var el in _committedElements) _host.Children.Remove(el);
            foreach (var el in _activeElements) _host.Children.Remove(el);
            _committedElements.Clear();
            _activeElements.Clear();
            _committedLineCount = 0;
            _committedFingerprintLines.Clear();

            int committed = ComputeCommittedLineCount(lines);
            if (committed > 0)
            {
                var committedLines = lines.GetRange(0, committed);
                var generated = MarkdownFlowDocumentBuilder.BuildLightweightElements(
                    string.Join("\n", committedLines), _openLink, _emojiBrush, _showEmoji, _appearance, _availableWidth);
                foreach (var el in generated)
                {
                    _host.Children.Add(el);
                    _committedElements.Add(el);
                }
                _committedLineCount = committed;
                _committedFingerprintLines.AddRange(committedLines);
            }
            RefreshActive(lines);
        }

        // （2026-10-01 移除 ComputeCommittedFingerprint：整段 string.Join 指纹被
        //  _committedFingerprintLines 逐行缓存 + Ordinal 比较取代，语义等价、稳态零分配。）

        private static List<string> SplitLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return new List<string>();
            var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            return new List<string>(normalized.Split('\n'));
        }
    }
}

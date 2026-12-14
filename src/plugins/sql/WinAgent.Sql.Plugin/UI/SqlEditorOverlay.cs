using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 编辑器覆盖层（2026-11-08 用户裁定「自绘（SSMS 效果）」）：WPF TextBox 的制表位写死
    /// 4em（12.5 号 ≈ 7.27 个空格）且无任何受支持的改法，故 \t 原样留在文档里、由本层按
    /// 「4 个空格步进」重绘。TextBox 仍负责编辑模型（Undo/剪贴板/输入法/滚动），但**字形、
    /// 光标、选区、IME 组合串全部自绘**——原生 Foreground/CaretBrush/SelectionBrush 全透明。
    /// 布局铁律：一切坐标问 SqlEditorMetrics（行首 X/Y 问 TextBox 原生 API，段宽自测，
    /// \t 记 4×空格步进），自己不算整行像素。
    /// 防线（沿用 C2 审核）：PushClip 裁剪；着色异常按默认前景兜底（"文字消失零容忍"）；
    /// FormattedText 按 (行,版本) 缓存；双组保留帧防打字闪断；滚动钩 + LayoutUpdated 兜底。
    /// </summary>
    public sealed class SqlEditorOverlay : FrameworkElement
    {
        private readonly TextBox _editor;
        private readonly ColorizerDocument _doc = new ColorizerDocument();
        private readonly SqlEditorMetrics _metrics;
        private readonly Dictionary<int, LineRender> _lineCache = new Dictionary<int, LineRender>();
        private int _lineCacheVersion = -1;
        private ScrollViewer _scroll;
        private Vector _lastScrollOffset;

        // IME 组合（自绘：原生前景常驻透明，组合串不能再交给 TextBox 画）
        private bool _composing;
        private string _compositionText = "";
        private int _compositionAnchor = -1;
        private double _compositionWidth;

        // 光标自绘（原生 CaretBrush=Transparent）
        private DispatcherTimer _caretTimer;
        private bool _caretOn = true;

        internal string _diagLastRender = "never";
        private string _ghostText = "";
        private int _ghostAnchor = -1;   // 光标偏移（幽灵起点）
        private List<SqlLintFinding> _lintIssues = new List<SqlLintFinding>();   // F6 检查结果（Warning 画线）

        public SqlEditorOverlay(TextBox editor)
        {
            _editor = editor;
            _metrics = new SqlEditorMetrics(editor);
            _doc.ApplyText(editor.Text);
            Focusable = false;
            IsHitTestVisible = false;
            SnapsToDevicePixels = true;
            editor.TextChanged += (s, e) =>
            {
                _doc.ApplyText(editor.Text);
                _metrics.ApplyText(editor.Text);
                _lineCache.Clear();
                RestartCaretBlink();
            };
            editor.SelectionChanged += (s, e) => { RestartCaretBlink(); };
            editor.SizeChanged += (s, e) => InvalidateVisual();
            editor.Loaded += (s, e) => HookScroll();
            editor.LayoutUpdated += OnLayoutMaybeScrolled;
            editor.GotKeyboardFocus += (s, e) => { RestartCaretBlink(); };
            editor.LostKeyboardFocus += (s, e) => { ResetComposition(); StopCaretBlink(); InvalidateVisual(); };
            editor.Unloaded += (s, e) => StopCaretBlink();
            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) { ResetComposition(); StopCaretBlink(); }
                else RestartCaretBlink();
            };
            InitCaretTimer();
        }

        /// <summary>视觉几何真源（供 SqlPane 命中/弹窗锚点共用）。</summary>
        internal SqlEditorMetrics Metrics { get { return _metrics; } }

        private void InitCaretTimer()
        {
            _caretTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(530) };
            _caretTimer.Tick += (s, e) => { _caretOn = !_caretOn; InvalidateVisual(); };
        }

        /// <summary>光标闪烁复位（光标移动/键入/焦点到达=常亮起点；失焦停表）。</summary>
        private void RestartCaretBlink()
        {
            _caretOn = true;
            if (_caretTimer != null)
            {
                _caretTimer.Stop();
                if (_editor.IsKeyboardFocused) _caretTimer.Start();
            }
            InvalidateVisual();
        }

        private void StopCaretBlink()
        {
            _caretOn = false;
            if (_caretTimer != null) _caretTimer.Stop();
        }

        /// <summary>IME 组合门（审核 R1-P1 自绘化）：组合期不再把原生前景切回来（那会让原生
        /// 制表位重新参与布局=整行跳动）；组合串由本层按视觉坐标画在锚点处。
        /// 2026-10-24 用户实测"文字可见但无高亮"根因仍适用：Esc 取消组合不触发 TextInput，
        /// 三重收尾（LostKeyboardFocus / IsVisibleChanged / 宿主 Esc）保留。</summary>
        public void SetComposition(bool composing, string text = null)
        {
            if (composing)
            {
                bool starting = !_composing;
                _composing = true;
                if (starting)
                {
                    _compositionAnchor = _editor.CaretIndex;
                    _compositionText = text ?? "";
                }
                else if (text != null) _compositionText = text;
                RestartCaretBlink();
            }
            else
            {
                if (!_composing) return;
                _composing = false;
                _compositionText = "";
                _compositionAnchor = -1;
                _compositionWidth = 0;
                RestartCaretBlink();
            }
            InvalidateVisual();
        }

        /// <summary>组合态强复位（Esc 取消/失焦/页签隐藏兜底——TextComposition 无公开 Completed
        /// 事件，取消路径靠宿主侧 Esc 预览键+失焦+可见性三重复位）。</summary>
        public void ResetComposition()
        {
            SetComposition(false);
        }

        /// <summary>组合串已落进文档的前缀长度（WPF 组合期 TextChanged 会带半成品，更新事件
        /// 常早于新一轮落盘——文档可能只到上一次的串）。全文已落=整串长度。</summary>
        private int CompositionPrefixInDocument()
        {
            string doc = _editor.Text ?? "";
            int a = _compositionAnchor, n = _compositionText.Length;
            if (a < 0 || n == 0 || a > doc.Length) return 0;
            int k = 0;
            while (k < n && a + k < doc.Length && doc[a + k] == _compositionText[k]) k++;
            if (k > 0 && k < n && char.IsHighSurrogate(_compositionText[k - 1])) k--;   // 别画半个代理对
            return k;
        }

        /// <summary>组合串是否已被 TextBox 写进文档——在文档里就由正文渲染负责，避免双重绘制。</summary>
        private bool CompositionInDocument()
        {
            return _compositionText.Length > 0 && CompositionPrefixInDocument() == _compositionText.Length;
        }

        /// <summary>幽灵建议（C4）：从光标锚点画灰色续写文本；空串=清除。</summary>
        public void ShowGhost(string text, int caretOffset)
        {
            _ghostText = text ?? "";
            _ghostAnchor = caretOffset;
            InvalidateVisual();
        }

        public void ClearGhost()
        {
            if (_ghostText.Length == 0) return;
            _ghostText = "";
            InvalidateVisual();
        }

        /// <summary>静态检查可视化（F6）：SP001 Info 不画线（只在 Gutter 出点/悬停），
        /// Warning 画虚线下划线。只画可视行，字符区间转行内区间。</summary>
        public void SetLintIssues(List<SqlLintFinding> issues)
        {
            _lintIssues = issues ?? new List<SqlLintFinding>();
            InvalidateVisual();
        }

        private void HookScroll()
        {
            var sv = FindScrollViewer(_editor);
            if (sv == null || ReferenceEquals(sv, _scroll)) return;
            if (_scroll != null) _scroll.ScrollChanged -= OnScroll;
            _scroll = sv;
            _scroll.ScrollChanged += OnScroll;
        }

        private static ScrollViewer FindScrollViewer(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is ScrollViewer sv) return sv;
                var r = FindScrollViewer(c);
                if (r != null) return r;
            }
            return null;
        }

        private void OnScroll(object s, ScrollChangedEventArgs e) { InvalidateVisual(); }

        /// <summary>模板重应用换 ScrollViewer 实例的兜底（审核 R1#13）：比对 offset 变化即重画。</summary>
        private void OnLayoutMaybeScrolled(object sender, EventArgs e)
        {
            if (_scroll == null && _editor.IsLoaded)
            {
                HookScroll();
                return;
            }
            if (_scroll != null)
            {
                var off = new Vector(_scroll.HorizontalOffset, _scroll.VerticalOffset);
                if (off != _lastScrollOffset)
                {
                    _lastScrollOffset = off;
                    InvalidateVisual();
                }
            }
        }

        // 双组乒乓保留帧（2026-10-24 用户实测"录入字符时文字震荡"根因修·二定稿）：TextBoxView
        // 行布局有一帧滞后缝隙——打字时每键一次"0 行绘制空帧→下帧自愈"=文字闪断震荡。
        // 关键坑：DrawingGroup.Open() 一打开就废弃组内旧内容——"保留"必须画进后台组，
        // 画成（drawn&gt;0）才换到前台；画不出时前台组未被触碰、原样顶住，下帧 ScheduleRetry 补画。
        private readonly DrawingGroup _bufA = new DrawingGroup();
        private readonly DrawingGroup _bufB = new DrawingGroup();
        private DrawingGroup _front;

        protected override void OnRender(DrawingContext dc)
        {
            string text = _editor.Text ?? "";
            // 空文本且无焦点/无组合：清前台（删除到空不得残影上一帧）；有焦点要画光标
            if (text.Length == 0 && !_composing && !_editor.IsKeyboardFocused)
            {
                _front = null;
                return;
            }
            var clip = new Rect(0, 0, ActualWidth, ActualHeight);
            dc.PushClip(new RectangleGeometry(clip));   // NoWrap 长行不糊出去（审核 R1-P1）
            try
            {
                var back = ReferenceEquals(_front, _bufA) ? _bufB : _bufA;
                int drawn;
                using (var g = back.Open())
                    drawn = RenderFrame(g);
                if (drawn > 0)
                    _front = back;   // 画成才上屏；画不出前台组保持原样（Open 的是后台组，没动它）
                else
                {
                    // TextBoxView 行布局未跟上本轮重排（first>last 等）——前台组顶住不空帧，
                    // 下帧自愈补画（"文字消失零容忍"升级为"文字闪断零容忍"）
                    ScheduleRetry();
                    if (_front == null) return;
                }
                dc.DrawDrawing(_front);
            }
            finally { dc.Pop(); }
        }

        /// <summary>画一帧进给定上下文（保留帧），返回画出的行数。</summary>
        private int RenderFrame(DrawingContext dc)
        {
            try
            {
                // IsLoaded 不作硬门（宿主探针的页签树可未走 Loaded——RenderTargetBitmap 独立
                // 渲染不要求；GetFirstVisibleLineIndex 未就绪返回 0 无害）
                int first = Math.Max(0, SafeFirstVisible());
                int last = Math.Min(_metrics.LineCount - 1, SafeLastVisible());
                int drawn = 0;
                var why = new StringBuilder();
                DrawSelection(dc);
                for (int line = first; line <= last; line++)
                {
                    if (RenderLine(dc, line, why)) drawn++;
                }
                _diagLastRender = "drew=" + drawn + " clip=" + (int)ActualWidth + "x" + (int)ActualHeight
                    + " tabs=" + _metrics.HasTabs + " tabW=" + _metrics.TabWidth.ToString("0.##", CultureInfo.InvariantCulture)
                    + " nativeTabW=" + _metrics.NativeTabWidth.ToString("0.##", CultureInfo.InvariantCulture)
                    + (why.Length > 0 ? " why=[" + why + "]" : "");
                DrawLintUnderlines(dc);
                DrawGhost(dc);
                DrawComposition(dc);
                DrawCaret(dc);
                return drawn;
            }
            catch (Exception rex)
            {
                _diagLastRender = "ex:" + rex.GetType().Name;
                // 兜底（审核 R1#4）：整层异常时按默认前景画可视行原文，绝不留空
                int drawn = 0;
                try
                {
                    int first = Math.Max(0, SafeFirstVisible());
                    int last = Math.Min(_metrics.LineCount - 1, SafeLastVisible());
                    for (int line = first; line <= last; line++)
                    {
                        if (RenderPlainLine(dc, line)) drawn++;
                    }
                    DrawCaret(dc);
                }
                catch { }
                return drawn;
            }
        }

        private bool RenderLine(DrawingContext dc, int line, StringBuilder why)
        {
            Rect box;
            if (!_metrics.TryLineBox(line, out box)) { why.Append("L").Append(line).Append(":nobox "); return false; }
            if (box.Bottom < -50 || box.Top > ActualHeight + 50)
            {
                why.Append("L").Append(line).Append(":offscreen y=").Append((int)box.Top).Append(" ");
                return false;
            }
            try
            {
                var lr = GetLineRender(line);
                double x0 = _metrics.LineStartX(line);
                foreach (var seg in lr.Segments)
                    dc.DrawText(seg.Text, new Point(x0 + seg.X, box.Top));
                return true;
            }
            catch (Exception ex)
            {
                why.Append("L").Append(line).Append(":ex ").Append(ex.GetType().Name).Append(" ");
                return false;
            }
        }

        private bool RenderPlainLine(DrawingContext dc, int line)
        {
            Rect box;
            if (!_metrics.TryLineBox(line, out box)) return false;
            if (box.Bottom < -50 || box.Top > ActualHeight + 50) return false;
            string text = _doc.GetLine(line) ?? "";
            double x0 = _metrics.LineStartX(line);
            double x = x0;
            int pos = 0;
            while (pos < text.Length)
            {
                int tab = text.IndexOf('\t', pos);
                int end = tab < 0 ? text.Length : tab;
                if (end > pos)
                {
                    var ft = NewText(text.Substring(pos, end - pos), SqlTheme.TextPrimary);
                    dc.DrawText(ft, new Point(x, box.Top));
                    x += ft.WidthIncludingTrailingWhitespace;
                }
                if (tab < 0) break;
                x += _metrics.TabWidth;
                pos = tab + 1;
            }
            return true;
        }

        private bool _retryQueued;

        /// <summary>下帧强制重画（自愈）：文本已在但本轮 0 行绘出——布局时序缝隙
        /// 不追因（TextBoxView 内部状态非公开契约），下帧补画保证"文字消失零容忍"。</summary>
        private void ScheduleRetry()
        {
            if (_retryQueued) return;
            _retryQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => { _retryQueued = false; InvalidateVisual(); }));
        }

        private int SafeFirstVisible() { try { return _editor.GetFirstVisibleLineIndex(); } catch { return 0; } }
        private int SafeLastVisible() { try { return _editor.GetLastVisibleLineIndex(); } catch { return 0; } }

        private double PixelsPerDip
        {
            get
            {
                try { return VisualTreeHelper.GetDpi(this).PixelsPerDip; }
                catch { return 1.0; }
            }
        }

        private FormattedText NewText(string s, Brush brush)
        {
            return new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                _metrics.Typeface, _metrics.FontSize, brush, PixelsPerDip);
        }

        private sealed class LineSegment
        {
            public int Start;      // 行内起点
            public int Length;
            public double X;       // 行内视觉偏移
            public FormattedText Text;
        }

        private sealed class LineRender
        {
            public readonly List<LineSegment> Segments = new List<LineSegment>();
            public double Width;
        }

        /// <summary>行渲染缓存：按 \t 切段，每段一个 FormattedText；段间推进 = 段宽 or TabWidth。
        /// 这样 \t 只影响后续段落的起点，不改文档、不改 TextBox 原生布局。</summary>
        private LineRender GetLineRender(int line)
        {
            if (_lineCacheVersion != _doc.Version)
            {
                _lineCache.Clear();
                _lineCacheVersion = _doc.Version;
            }
            LineRender lr;
            if (_lineCache.TryGetValue(line, out lr)) return lr;
            lr = new LineRender();
            _lineCache[line] = lr;
            try
            {
                string text = _doc.GetLine(line) ?? "";
                var spans = _doc.GetSpans(line);
                double x = 0;
                int pos = 0;
                while (pos < text.Length)
                {
                    int tab = text.IndexOf('\t', pos);
                    int end = tab < 0 ? text.Length : tab;
                    if (end > pos)
                    {
                        var ft = NewText(text.Substring(pos, end - pos), SqlTheme.TextPrimary);
                        ApplySpans(ft, spans, pos, end);
                        lr.Segments.Add(new LineSegment { Start = pos, Length = end - pos, X = x, Text = ft });
                        x += ft.WidthIncludingTrailingWhitespace;
                    }
                    if (tab < 0) break;
                    x += _metrics.TabWidth;
                    pos = tab + 1;
                }
                lr.Width = x;
            }
            catch { }
            return lr;
        }

        private static void ApplySpans(FormattedText ft, List<ColorSpan> spans, int runStart, int runEnd)
        {
            if (spans == null) return;
            foreach (var span in spans)
            {
                int s = Math.Max(span.Start, runStart);
                int e = Math.Min(span.Start + span.Length, runEnd);
                if (e <= s) continue;
                var brush = BrushOf(span.Kind);
                if (!ReferenceEquals(brush, SqlTheme.TextPrimary))
                    ft.SetForegroundBrush(brush, s - runStart, e - s);
            }
        }

        /// <summary>自绘选区（原生 SelectionBrush=Transparent）：按视觉列宽填块；选中换行
        /// 时行尾补 4px 窄条，空行选中的细条也可见。</summary>
        private void DrawSelection(DrawingContext dc)
        {
            int selStart = _editor.SelectionStart;
            int selLen = _editor.SelectionLength;
            if (selLen <= 0) return;
            int textLen = _editor.Text.Length;
            if (selStart < 0) selStart = 0;
            if (selStart > textLen) selStart = textLen;
            int selEnd = Math.Min(textLen, selStart + selLen);
            if (selEnd <= selStart) return;
            int first = Math.Max(0, SafeFirstVisible());
            int last = Math.Min(_metrics.LineCount - 1, SafeLastVisible());
            for (int line = first; line <= last; line++)
            {
                int ls = _metrics.LineStart(line);
                int le = _metrics.LineEnd(line);
                if (selEnd <= ls && selStart < ls) continue;   // 选区在上一行（含其换行）结束
                if (le < selStart || ls > selEnd) continue;
                int s = Math.Max(selStart, ls);
                int e = Math.Min(selEnd, le);
                Rect box;
                if (!_metrics.TryLineBox(line, out box)) continue;
                double x0 = _metrics.LineStartX(line);
                double x1 = x0 + _metrics.VisualWidth(ls, s);
                double x2 = e > s ? x0 + _metrics.VisualWidth(ls, e) : x1;
                if (selEnd > le && e >= le) x2 += 4;   // 换行符被选中：行尾窄条
                if (x2 - x1 < 1) x2 = x1 + 1;
                dc.DrawRectangle(SqlTheme.SelectionBg, null, new Rect(x1, box.Top, x2 - x1, box.Height));
            }
        }

        /// <summary>自绘 IME 组合串：已落进正文的前缀由正文渲染负责，只补画未落盘的尾段
        /// （更新事件常早于本轮落盘，否则会叠出「nni」），下划强调线标示组合中。</summary>
        private void DrawComposition(DrawingContext dc)
        {
            _compositionWidth = 0;
            if (!_composing || _compositionText.Length == 0) return;
            try
            {
                int drawn = CompositionPrefixInDocument();
                if (drawn >= _compositionText.Length) return;
                string tail = _compositionText.Substring(drawn);
                int anchor = _metrics.ClampOffset(_compositionAnchor + drawn);
                var caret = _metrics.VisualCaretRect(anchor);
                var ft = NewText(ExpandTabs(tail), SqlTheme.TextPrimary);
                dc.DrawText(ft, new Point(caret.X, caret.Y));
                _compositionWidth = ft.WidthIncludingTrailingWhitespace;
                var pen = new Pen(SqlTheme.AccentBrush, 1.0);
                dc.DrawLine(pen, new Point(caret.X, caret.Y + caret.Height - 1.5),
                    new Point(caret.X + _compositionWidth, caret.Y + caret.Height - 1.5));
            }
            catch { }
        }

        /// <summary>自绘光标（原生 CaretBrush=Transparent）：聚焦才画；有选区不画（除组合期），
        /// 530ms 闪烁由 DispatcherTimer 驱动（移动/键入复位为常亮）。</summary>
        private void DrawCaret(DrawingContext dc)
        {
            if (!_editor.IsKeyboardFocused) return;
            if (!_composing && _editor.SelectionLength > 0) return;
            if (!_caretOn && !_composing) return;
            try
            {
                int caret = _metrics.ClampOffset(_editor.CaretIndex);
                var r = _metrics.VisualCaretRect(caret);
                double x = r.X;
                if (_composing && !CompositionInDocument()) x += _compositionWidth;
                dc.DrawRectangle(SqlTheme.AccentBrush, null,
                    new Rect(x, r.Top + 1, 1.2, Math.Max(1, r.Height - 2)));
            }
            catch { }
        }

        /// <summary>检查虚线下划线（F6）：可视坐标口径（\t 记 4 空格），多行发现按行切段。</summary>
        private void DrawLintUnderlines(DrawingContext dc)
        {
            if (_lintIssues == null || _lintIssues.Count == 0) return;
            int first = Math.Max(0, SafeFirstVisible());
            int last = Math.Min(_metrics.LineCount - 1, SafeLastVisible());
            if (last < first) return;
            int textLen = _editor.Text.Length;
            var pen = new Pen(SqlTheme.Warning, 1.2)
            {
                DashStyle = new DashStyle(new double[] { 3, 2 }, 0),
                DashCap = PenLineCap.Round,
            };
            pen.Freeze();
            foreach (var f in _lintIssues)
            {
                if (f == null || f.Severity == SqlLintSeverity.Info) continue;   // SP001 Info 不画线
                int fStart = Math.Max(0, Math.Min(f.Start, textLen));
                int fEnd = Math.Max(fStart, Math.Min(fStart + Math.Max(0, f.Length), textLen));
                if (fEnd <= fStart) continue;
                for (int line = first; line <= last; line++)
                {
                    int ls = _metrics.LineStart(line);
                    int le = _metrics.LineEnd(line);
                    if (le < fStart || ls > fEnd) continue;
                    int s = Math.Max(fStart, ls);
                    int e = Math.Min(fEnd, le);
                    if (e <= s) continue;
                    Rect box;
                    if (!_metrics.TryLineBox(line, out box)) continue;
                    double x0 = _metrics.LineStartX(line);
                    double x1 = x0 + _metrics.VisualWidth(ls, s);
                    double x2 = x0 + _metrics.VisualWidth(ls, e);
                    if (x2 <= x1) x2 = x1 + 3;
                    dc.DrawLine(pen, new Point(x1, box.Top + box.Height - 1.5),
                        new Point(x2, box.Top + box.Height - 1.5));
                }
            }
        }

        /// <summary>幽灵建议：锚点=文末视觉光标处（\t 已是视觉宽），续行按行首视觉坐标。</summary>
        private void DrawGhost(DrawingContext dc)
        {
            if (_ghostText.Length == 0 || _ghostAnchor < 0) return;
            try
            {
                if (_editor.Text.Length == 0) return;
                // 幽灵恒为光标的右缀：锚点≠文末=过期帧（文本已长过锚点），拒画（防旧锚错位渲染）
                if (_ghostAnchor != _editor.Text.Length) return;
                var anchor = _metrics.VisualCaretRect(_ghostAnchor);
                double x = anchor.X, y = anchor.Y;
                var ghost = _ghostText.Replace("\r\n", "\n").Replace('\r', '\n');
                var parts = ghost.Split('\n');
                int anchorLine = _metrics.LineOfOffset(_ghostAnchor);
                for (int p = 0; p < parts.Length; p++)
                {
                    string part = ExpandTabs(parts[p]);
                    if (part.Length > 0)
                    {
                        var ft = NewText(part, SqlTheme.GhostGray);
                        dc.DrawText(ft, new Point(x, y));
                    }
                    if (p + 1 >= parts.Length) break;
                    int nextLine = anchorLine + p + 1;
                    if (nextLine >= _metrics.LineCount) break;
                    Rect nb;
                    if (!_metrics.TryLineBox(nextLine, out nb)) break;
                    x = _metrics.LineStartX(nextLine);
                    y = nb.Top;
                }
            }
            catch { }
        }

        private static string ExpandTabs(string s)
        {
            return string.IsNullOrEmpty(s) ? "" : s.Replace("\t", new string(' ', SqlEditorMetrics.VisualTabSpaces));
        }

        /// <summary>文末幽灵锚点（2026-10-26 几何取证定稿 + 2026-11-08 视觉制表位）：原生
        /// GetRectFromCharacterIndex 返回**零宽插入点矩形**（X=字符左缘）；锚点必须=左缘+
        /// 尾字符真实步进宽（=光标闪烁处）。含 \t 的行不能用原生 X（那里制表位是 4em），
        /// 改按「行首 X + 行内视觉宽」重算。文本以换行结尾：锚到新空行行首。</summary>
        internal static Point EndAnchorPoint(TextBox editor, Typeface typeface, double size)
        {
            string text = editor.Text ?? "";
            int tailIdx = text.Length - 1;
            if (tailIdx < 0) return new Point(0, 0);
            var rect = editor.GetRectFromCharacterIndex(tailIdx);   // 零宽矩形：X=尾字符左缘
            char lastCh = text[tailIdx];
            if (lastCh == '\n' || lastCh == '\r')
            {
                int line = editor.GetLineIndexFromCharacterIndex(tailIdx) + 1;
                if (line >= 0 && line <= editor.LineCount - 1)
                {
                    try
                    {
                        int li = editor.GetCharacterIndexFromLineIndex(line);
                        if (li >= 0)
                        {
                            var lr = editor.GetRectFromCharacterIndex(li);
                            return new Point(lr.X, lr.Y);
                        }
                    }
                    catch { }
                }
                return new Point(rect.X, rect.Y);   // 兜底：上一行行尾
            }
            string tail = lastCh.ToString();
            if (char.IsLowSurrogate(lastCh) && tailIdx > 0 && char.IsHighSurrogate(text[tailIdx - 1]))
                tail = text.Substring(tailIdx - 1, 2);   // 完整代理对一起量（CJK 扩展区）
            else if (char.IsSurrogate(lastCh)) return new Point(rect.X, rect.Y);   // 悬挂代理
            int tailLine = editor.GetLineIndexFromCharacterIndex(tailIdx);
            int lineStart = tailLine >= 0 ? editor.GetCharacterIndexFromLineIndex(tailLine) : 0;
            if (lineStart < 0) lineStart = 0;
            double x;
            try { x = editor.GetRectFromCharacterIndex(lineStart).X; }
            catch { x = rect.X; }
            x += VisualWidthStatic(text, lineStart, tailIdx, typeface, size);
            return new Point(x + CharAdvance(tail, typeface, size), rect.Y);
        }

        /// <summary>单标量字符步进宽（哨兵法：FormattedText 纯空白串宽 0、尾随空白裁剪——
        /// 目标前置+哨兵后垫相减才量得真步进，空格也量得出）。</summary>
        internal static double CharAdvance(string scalar, Typeface typeface, double size)
        {
            if (string.IsNullOrEmpty(scalar)) return 0;
            var withS = NewStatic(scalar + "W", typeface, size);
            var sOnly = NewStatic("W", typeface, size);
            double adv = withS.Width - sOnly.Width;
            return adv > 0 ? adv : 0;
        }

        private static FormattedText NewStatic(string s, Typeface typeface, double size)
        {
            return new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, size, SqlTheme.GhostGray);
        }

        /// <summary>[start,end) 的视觉宽（\t 记 4×空格步进；不跨行）。静态版供幽灵锚点/单测。</summary>
        internal static double VisualWidthStatic(string text, int start, int end, Typeface typeface, double size)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            start = Math.Max(0, Math.Min(start, text.Length));
            end = Math.Max(start, Math.Min(end, text.Length));
            if (end <= start) return 0;
            double tabWidth = SqlEditorMetrics.VisualTabSpaces * CharAdvance(" ", typeface, size);
            double x = 0;
            int run = start;
            for (int i = start; i < end; i++)
            {
                if (text[i] != '\t') continue;
                if (i > run) x += NewStatic(text.Substring(run, i - run), typeface, size).WidthIncludingTrailingWhitespace;
                x += tabWidth;
                run = i + 1;
            }
            if (end > run) x += NewStatic(text.Substring(run, end - run), typeface, size).WidthIncludingTrailingWhitespace;
            return x;
        }

        private static Brush BrushOf(SqlTokenKind kind)
        {
            switch (kind)
            {
                case SqlTokenKind.Keyword: return SqlTheme.HighlightKeyword;
                case SqlTokenKind.Comment: return SqlTheme.HighlightComment;
                case SqlTokenKind.String: return SqlTheme.HighlightString;
                case SqlTokenKind.SysFunc: return SqlTheme.HighlightSysFunc;
                case SqlTokenKind.SysObject: return SqlTheme.HighlightSysObject;
                case SqlTokenKind.SysProc: return SqlTheme.HighlightSysProc;
                case SqlTokenKind.Op: return SqlTheme.HighlightOp;
                case SqlTokenKind.Number: return SqlTheme.HighlightNumber;
                case SqlTokenKind.BracketId: return SqlTheme.HighlightBracketId;
                case SqlTokenKind.Type: return SqlTheme.HighlightType;
                default: return SqlTheme.TextPrimary;
            }
        }

        /// <summary>主题应用（着色缓存重建——模板里的绑定色是冻结画刷）。</summary>
        public void ApplyTheme()
        {
            _lineCache.Clear();
            InvalidateVisual();
        }

        /// <summary>字体族/字号变更后清着色缓存（FormattedText 已烙入字体，仅清版本缓存不够）。</summary>
        public void InvalidateFontCache()
        {
            _lineCache.Clear();
            _lineCacheVersion = -1;
            InvalidateVisual();
        }

        /// <summary>探针：覆盖层持有的检查条数（下划线数据面同步断言）。</summary>
        internal int GuiTestLintCount { get { return _lintIssues != null ? _lintIssues.Count : 0; } }

        /// <summary>探针：文档版本（增量断言用）。</summary>
        internal int GuiTestDocVersion { get { return _doc.Version; } }

        /// <summary>探针：渲染诊断（尺寸/文本版本/行数/可视行窗/制表位宽）。</summary>
        internal string GuiTestDiag
        {
            get
            {
                return (int)ActualWidth + "x" + (int)ActualHeight + " v=" + _doc.Version + " lines=" + _doc.LineCount
                    + " vis=" + SafeFirstVisible() + ".." + SafeLastVisible() + " loaded=" + _editor.IsLoaded
                    + " textLen=" + _editor.Text.Length + " composing=" + _composing + " lastRender=" + _diagLastRender;
            }
        }

        /// <summary>探针：某行 span 串接是否覆盖整行（性质断言）。</summary>
        internal bool GuiTestLineCovered(int line)
        {
            if (line < 0 || line >= _doc.LineCount) return false;
            int len = 0;
            foreach (var s in _doc.GetSpans(line)) len += s.Length;
            return len == (_doc.GetLine(line) ?? "").Length;
        }

        // ── 探针缝（自绘制表位几何；与 Metrics 同源）──

        internal double GuiTestTabWidth { get { return _metrics.TabWidth; } }
        internal double GuiTestNativeTabWidth { get { return _metrics.NativeTabWidth; } }
        internal double GuiTestSpaceAdvance { get { return _metrics.SpaceAdvance; } }
        internal double GuiTestVisualX(int offset) { return _metrics.VisualX(offset); }
        internal Rect GuiTestVisualCaretRect(int offset) { return _metrics.VisualCaretRect(offset); }
        internal int GuiTestHitTest(Point p) { bool inside; return _metrics.HitTest(p, out inside); }
        internal double GuiTestCompositionWidth { get { return _compositionWidth; } }
        internal bool GuiTestComposing { get { return _composing; } }
    }
}

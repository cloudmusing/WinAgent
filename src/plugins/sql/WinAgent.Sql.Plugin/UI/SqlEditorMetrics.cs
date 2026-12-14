using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 编辑器视觉几何（2026-11-08 用户裁定「自绘（SSMS 效果）」）：TextBox 原生制表位是
    /// **4×FontSize**（12.5 号 = 50 DIP，实测约 7.27 个空格），WPF 不提供任何受支持的改法
    /// （TextParagraphProperties/LineProperties 的 Tab 全是只读内部虚成员，TextBoxView 无注入
    /// 点）。故 \t 原样留在文档里，覆盖层按「4 个空格步进」自绘；本类给出**唯一真源**的
    /// 视觉坐标：x(offset) = 行首原生 X + 该行到 offset 之间的段宽之和（\t 记 4×空格步进）。
    ///
    /// 命中测试：WPF 的制表位是「行首起每 4em 一个停靠位」，同一个 \t 的推进量取决于它
    /// 前面的文本（"W\t" 推 43.1，"SELECT a\t" 推 45.0），**不是固定 50**。故按 \t 切段
    /// 映射：段内字形推进不受制表位影响，把鼠标 X 平移到该段原生的段首 X 上，再交给
    /// GetCharacterIndexFromPoint——CJK 等非等宽字符也照样精确。
    /// </summary>
    internal sealed class SqlEditorMetrics
    {
        public const int VisualTabSpaces = 4;

        private readonly TextBox _editor;
        private int[] _lineStarts = { 0 };
        private string _text = "";
        private double _spaceAdvance = -1;
        private string _spaceKey;

        public SqlEditorMetrics(TextBox editor)
        {
            _editor = editor;
            ApplyText(editor != null ? editor.Text : "");
        }

        public TextBox Editor { get { return _editor; } }
        public string Text { get { return _text; } }
        public bool HasTabs { get { return _text.IndexOf('\t') >= 0; } }
        public int LineCount { get { return _lineStarts.Length; } }
        public double FontSize { get { return _editor != null ? _editor.FontSize : 12.5; } }
        public Typeface Typeface
        {
            get
            {
                return new Typeface(_editor.FontFamily, _editor.FontStyle, _editor.FontWeight, _editor.FontStretch);
            }
        }

        private double PixelsPerDip
        {
            get
            {
                try { return VisualTreeHelper.GetDpi(_editor).PixelsPerDip; } catch { return 1.0; }
            }
        }

        /// <summary>文本换行表（只认 \n，与 ColorizerDocument.SplitLines 同口径）。</summary>
        public void ApplyText(string text)
        {
            _text = text ?? "";
            var starts = new List<int> { 0 };
            for (int i = 0; i < _text.Length; i++)
                if (_text[i] == '\n') starts.Add(i + 1);
            _lineStarts = starts.ToArray();
        }

        /// <summary>TextBox 原生制表位宽（WPF 写死 4em）。</summary>
        public double NativeTabWidth { get { return 4.0 * FontSize; } }

        /// <summary>一个空格的前进量（哨兵法：FormattedText 对纯空白串宽 0，必须前置目标+哨兵相减）。</summary>
        public double SpaceAdvance
        {
            get
            {
                string key = _editor.FontFamily.Source + "|" + FontSize.ToString("R", CultureInfo.InvariantCulture)
                    + "|" + _editor.FontStyle + "|" + _editor.FontWeight + "|" + _editor.FontStretch;
                if (_spaceAdvance >= 0 && string.Equals(_spaceKey, key, StringComparison.Ordinal)) return _spaceAdvance;
                _spaceKey = key;
                try { _spaceAdvance = MeasureString(" W") - MeasureString("W"); }
                catch { _spaceAdvance = FontSize * 0.55; }
                if (_spaceAdvance < 0.5) _spaceAdvance = FontSize * 0.55;
                return _spaceAdvance;
            }
        }

        /// <summary>需求口径：一个 \t 在编辑器里占 4 个空格那么长。</summary>
        public double TabWidth { get { return VisualTabSpaces * SpaceAdvance; } }

        private FormattedText NewFormatted(string s, Brush brush)
        {
            return new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Typeface, FontSize, brush, PixelsPerDip);
        }

        private double MeasureString(string s)
        {
            return NewFormatted(s, Brushes.Black).WidthIncludingTrailingWhitespace;
        }

        public int LineStart(int line)
        {
            if (_lineStarts.Length == 0) return 0;
            if (line < 0) line = 0;
            if (line >= _lineStarts.Length) line = _lineStarts.Length - 1;
            return _lineStarts[line];
        }

        /// <summary>行内容末尾（不含换行符）。</summary>
        public int LineEnd(int line)
        {
            int start = LineStart(line);
            int next = line + 1 < _lineStarts.Length ? _lineStarts[line + 1] : _text.Length;
            int end = Math.Max(start, Math.Min(next, _text.Length));
            if (end > start && _text[end - 1] == '\n') end--;
            if (end > start && end <= _text.Length && _text[end - 1] == '\r') end--;
            return Math.Max(start, end);
        }

        public int ClampOffset(int offset)
        {
            if (offset < 0) return 0;
            return offset > _text.Length ? _text.Length : offset;
        }

        public int LineOfOffset(int offset)
        {
            offset = ClampOffset(offset);
            int lo = 0, hi = _lineStarts.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (_lineStarts[mid] <= offset) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        /// <summary>行首 X：即使行首是空行/文末空行也给出内容左缘（只受水平滚动影响）。</summary>
        public double LineStartX(int line)
        {
            int start = LineStart(line);
            try
            {
                if (start < _text.Length) return _editor.GetRectFromCharacterIndex(start).X;
                if (line > 0)
                {
                    int prev = LineStart(line - 1);
                    if (prev < _text.Length) return _editor.GetRectFromCharacterIndex(prev).X;
                }
            }
            catch { }
            return _editor.Padding.Left;
        }

        /// <summary>行盒（Y/高取原生；文末空行按上一行行尾推算，布局未就绪按字号兜底）。</summary>
        public bool TryLineBox(int line, out Rect box)
        {
            box = Rect.Empty;
            int start = LineStart(line);
            try
            {
                if (start < _text.Length)
                {
                    var r = _editor.GetRectFromCharacterIndex(start);
                    if (r.Height > 0 && !double.IsInfinity(r.Top))
                    {
                        box = new Rect(LineStartX(line), r.Top, 0, r.Height);
                        return true;
                    }
                }
                if (_text.Length > 0)
                {
                    var pr = _editor.GetRectFromCharacterIndex(_text.Length - 1);
                    if (pr.Height > 0 && !double.IsInfinity(pr.Top))
                    {
                        box = new Rect(LineStartX(line), pr.Top + pr.Height, 0, pr.Height);
                        return true;
                    }
                }
            }
            catch { }
            double h = FontSize * 1.4;
            double top = _editor.Padding.Top;
            try
            {
                int first = _editor.GetFirstVisibleLineIndex();
                if (first >= 0 && first < _lineStarts.Length)
                {
                    int fs = _lineStarts[first];
                    if (fs < _text.Length)
                    {
                        var fr = _editor.GetRectFromCharacterIndex(fs);
                        if (!double.IsInfinity(fr.Top)) top = fr.Top + (line - first) * h;
                    }
                    else top = _editor.Padding.Top + (line - first) * h;
                }
            }
            catch { top = _editor.Padding.Top + line * h; }
            box = new Rect(LineStartX(line), top, 0, h);
            return true;
        }

        /// <summary>行内 [start,end) 的视觉宽（制表符记 4 空格；不跨行）。</summary>
        public double VisualWidth(int start, int end)
        {
            start = ClampOffset(start);
            end = ClampOffset(end);
            if (end <= start) return 0;
            double x = 0;
            int run = start;
            for (int i = start; i < end; i++)
            {
                if (_text[i] != '\t') continue;
                if (i > run) x += MeasureString(_text.Substring(run, i - run));
                x += TabWidth;
                run = i + 1;
            }
            if (end > run) x += MeasureString(_text.Substring(run, end - run));
            return x;
        }

        /// <summary>偏移的视觉 X（插入点左缘）。</summary>
        public double VisualX(int offset)
        {
            offset = ClampOffset(offset);
            int line = LineOfOffset(offset);
            return LineStartX(line) + VisualWidth(LineStart(line), offset);
        }

        /// <summary>插入点矩形（零宽，X=光标闪烁处；Y/高取所在行）。</summary>
        public Rect VisualCaretRect(int offset)
        {
            offset = ClampOffset(offset);
            int line = LineOfOffset(offset);
            Rect box;
            TryLineBox(line, out box);
            double x = LineStartX(line) + VisualWidth(LineStart(line), offset);
            return new Rect(x, box.Top, 0, box.Height);
        }

        /// <summary>字符格矩形（制表符格=视觉 Tab 宽；换行符退化成 1px）。</summary>
        public Rect VisualCharBox(int index)
        {
            if (_text.Length == 0) return Rect.Empty;
            index = ClampOffset(index);
            if (index >= _text.Length) index = _text.Length - 1;
            int line = LineOfOffset(index);
            Rect box;
            TryLineBox(line, out box);
            int ls = LineStart(line), le = LineEnd(line);
            double left = LineStartX(line) + VisualWidth(ls, index);
            double right;
            if (_text[index] == '\t') right = left + TabWidth;
            else if (index < le) right = LineStartX(line) + VisualWidth(ls, index + 1);
            else right = left + 1;
            if (right - left < 1) right = left + 1;
            return new Rect(left, box.Top, right - left, box.Height);
        }

        /// <summary>[start,endExclusive) 的视觉矩形（词首/词尾锚；跨行取起始行）。</summary>
        public Rect VisualRangeRect(int start, int endExclusive)
        {
            start = ClampOffset(start);
            endExclusive = ClampOffset(endExclusive);
            if (endExclusive < start) { int t = start; start = endExclusive; endExclusive = t; }
            int line = LineOfOffset(start);
            Rect box;
            TryLineBox(line, out box);
            int ls = LineStart(line), le = LineEnd(line);
            double left = LineStartX(line) + VisualWidth(ls, start);
            double right = LineStartX(line) + VisualWidth(ls, Math.Min(endExclusive, le));
            if (right - left < 1) right = left + 1;
            return new Rect(left, box.Top, right - left, box.Height);
        }

        /// <summary>鼠标点所在行：优先原生判行；点在行末右侧/文本区外时原生返回 -1，
        /// 按 Y 二分最近行（否则拖选越过行尾会跳回第 0 行）。</summary>
        private int LineOfPoint(Point p)
        {
            if (_text.Length == 0) return 0;
            try
            {
                int idx = _editor.GetCharacterIndexFromPoint(p, false);
                if (idx >= 0)
                {
                    int line = _editor.GetLineIndexFromCharacterIndex(Math.Min(idx, _text.Length - 1));
                    if (line >= 0) return Math.Min(line, _lineStarts.Length - 1);
                }
            }
            catch { }
            return LineAtY(p.Y);
        }

        /// <summary>Y → 行号：行顶随行号单调，二分最后一个 Top≤Y 的行（落在文末下方即末行）。</summary>
        private int LineAtY(double y)
        {
            int lo = 0, hi = _lineStarts.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                Rect box;
                TryLineBox(mid, out box);
                if (box.Top <= y) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        /// <summary>点 → 偏移（inside=落在真实字符格上；制表符格/空白区 inside=false）。
        /// 编辑定位也用返回值（越界按最近行端点夹取，与原生一致）。</summary>
        public int HitTest(Point p, out bool inside)
        {
            inside = false;
            int len = _text.Length;
            if (len == 0) return 0;
            int line = LineOfPoint(p);
            int ls = LineStart(line), le = LineEnd(line);
            double left = LineStartX(line);
            Rect box;
            TryLineBox(line, out box);
            bool insideY = p.Y >= box.Top - 0.5 && p.Y <= box.Bottom + 0.5;
            if (p.X <= left) return ls;
            double x = left;
            int i = ls;
            while (i < le)
            {
                if (_text[i] == '\t')
                {
                    if (p.X < x + TabWidth * 0.5) return i;
                    if (p.X < x + TabWidth) return i + 1;
                    x += TabWidth;
                    i++;
                    continue;
                }
                int runStart = i;
                while (i < le && _text[i] != '\t') i++;
                double w = VisualWidth(runStart, i);
                if (p.X < x + w)
                {
                    // 段内无制表位：原生字形推进与视觉一致，只需把点平移到该段原生段首
                    // （不能用固定 TabDelta×制表符数——原生推进取决于前置文本）。
                    int idx;
                    try
                    {
                        double nativeRunX = _editor.GetRectFromCharacterIndex(runStart).X;
                        idx = _editor.GetCharacterIndexFromPoint(new Point(nativeRunX + (p.X - x), p.Y), false);
                    }
                    catch { idx = runStart; }
                    if (idx < runStart || idx > i) idx = runStart;
                    var cell = VisualCharBox(idx);
                    inside = insideY && cell.Width > 0.5 && cell.Height > 0.5
                        && cell.Contains(new Point(p.X, p.Y));
                    return idx;
                }
                x += w;
            }
            return le;
        }

        /// <summary>指定行的视觉 X → 插入偏移（上下键保持列位）。</summary>
        public int OffsetAtVisualX(int line, double x)
        {
            line = Math.Max(0, Math.Min(line, _lineStarts.Length - 1));
            Rect box;
            TryLineBox(line, out box);
            return HitTest(new Point(x, box.Top + box.Height / 2), out _);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 编辑器行号槽（2026-10-25 用户需求：参考 VS Code mssql——编辑器代码左侧显示行号）。
    /// 挂编辑器左侧（DockPanel Dock.Left），一切矩形问 TextBox API（GetRectFromCharacterIndex /
    /// GetFirstVisibleLineIndex，与 SqlEditorOverlay 同一条布局铁律，自己不算像素）：滚动经
    /// ScrollViewer.ScrollChanged 同步重画，当前光标行号用强调色（VS Code 当前行高亮同款）。
    /// 槽宽随总行数位数自适应（TextChanged 重算），底色随主题（CardBg 与编辑器同卡），
    /// 右缘 1px Divider 分隔线。
    /// </summary>
    public sealed class SqlEditorGutter : FrameworkElement
    {
        private const double LeftPad = 8;
        private const double RightPad = 8;
        private static readonly Typeface Font = new Typeface("Consolas");
        private Typeface _typeface = Font;           // 当前编辑器字体族对应的字形（设置弹窗可换）
        private string _typefaceFamily = "Consolas"; // 缓存键（族名不变不重建 Typeface）

        private readonly TextBox _editor;
        private ScrollViewer _scroll;
        private Brush _bg = WpfSettings.CardBg;   // 槽底（与编辑器同卡；ApplyTheme 随主题换）
        private bool _pendingRelayoutRender;      // 大文本变更后：布局轮到齐再补一帧（见 ctor 注）
        private readonly Dictionary<int, SqlLintSeverity> _lintLines = new Dictionary<int, SqlLintSeverity>();

        public SqlEditorGutter(TextBox editor)
        {
            _editor = editor;
            IsHitTestVisible = false;   // 纯视觉层：点击穿到下方（拖选等不挡）
            ClipToBounds = true;
            editor.TextChanged += (s, e) => { UpdateWidth(); _pendingRelayoutRender = true; InvalidateVisual(); };
            editor.SelectionChanged += (s, e) => InvalidateVisual();   // 当前行高亮随光标
            editor.SizeChanged += (s, e) => InvalidateVisual();
            // LineCount 在未布局的 TextBox 上恒 1——布局后按实际行数补算槽宽。重算同时挂
            // 槽与编辑器的 LayoutUpdated（编辑器先于槽布局时，槽的再布局不触发，漏补算）。
            // 性能铁律：LayoutUpdated 每轮布局都触发，构造 FormattedText（字体整形）毫秒级
            // 开销——必须先比对行数位数（纯整数），位数没变直接跳过（2026-10-25 用户实录
            // "右键菜单反应缓慢"：每键 3 次 FormattedText 的无谓churn 拖慢整条 UI 线程）。
            EventHandler recheck = (s, e) =>
            {
                if (_scroll == null && _editor.IsLoaded) HookScroll();
                UpdateWidth();
                // 大粘贴补渲染（2026-10-28 用户实录"行号不全，后面不显示"）：TextChanged 的
                // 首次重画可能落在编辑器自身布局完成之前，届时矩形/首行不可靠——布局轮到齐
                // 后再补一帧（一次性旗标防 LayoutUpdated×InvalidateVisual 死循环）。
                if (_pendingRelayoutRender)
                {
                    _pendingRelayoutRender = false;
                    InvalidateVisual();
                }
            };
            LayoutUpdated += recheck;
            editor.LayoutUpdated += recheck;
            UpdateWidth();
        }

        /// <summary>逻辑行数 = 换行符数 + 1（NoWrap 下恒等于 LineCount，但不依赖 TextBox
        /// 内部布局状态——未入树的编辑器 LineCount 恒 1，槽宽会算错）。</summary>
        private int SafeLineCount()
        {
            var t = _editor.Text;
            if (string.IsNullOrEmpty(t)) return 1;
            int n = 1;
            for (int i = 0; i < t.Length; i++)
                if (t[i] == '\n') n++;
            return n;
        }

        /// <summary>槽宽 = 左右余白 + 最大行号位数 × 数字宽（等宽字体 FormattedText 实测）。</summary>
        internal static double ComputeWidth(int totalLines, double fontSize)
        {
            return ComputeWidth(totalLines, fontSize, Font);
        }

        private static double ComputeWidth(int totalLines, double fontSize, Typeface font)
        {
            int digits = Math.Max(1, Math.Max(1, totalLines).ToString().Length);
            var ft = new FormattedText(new string('0', digits), CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, font, fontSize - 1.5, Brushes.Black, 1.0);
            return LeftPad + ft.Width + RightPad;
        }

        private int _lastDigits = -1;    // 位数缓存：LayoutUpdated 每轮触发，位数/字体没变不重算宽
        private double _lastFontSize = -1;
        private string _lastFamily;

        /// <summary>按编辑器当前字体族取字形（设置弹窗换族后首次取用即重建）。</summary>
        private Typeface CurrentFont()
        {
            var fam = _editor != null && _editor.FontFamily != null ? _editor.FontFamily.Source : null;
            if (string.IsNullOrWhiteSpace(fam)) fam = "Consolas";
            if (string.Equals(fam, _typefaceFamily, StringComparison.OrdinalIgnoreCase)) return _typeface;
            _typefaceFamily = fam;
            _typeface = new Typeface(new FontFamily(fam), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            return _typeface;
        }

        /// <summary>字体族/字号变更：清宽缓存按新字体重算（+ 重画行号）。</summary>
        internal void InvalidateFont()
        {
            _lastDigits = -1;
            _lastFontSize = -1;
            _lastFamily = null;
            _typefaceFamily = null;   // 强制重建 Typeface
            UpdateWidth();
            InvalidateVisual();
        }

        private void UpdateWidth()
        {
            int digits = DigitCount(SafeLineCount());
            double size = _editor != null ? _editor.FontSize : 12.5;
            var fam = _editor != null && _editor.FontFamily != null ? _editor.FontFamily.Source : "Consolas";
            if (digits == _lastDigits && Math.Abs(size - _lastFontSize) < 0.01
                && string.Equals(fam, _lastFamily, StringComparison.OrdinalIgnoreCase)) return;   // 每轮布局的快速路径
            _lastDigits = digits;
            _lastFontSize = size;
            _lastFamily = fam;
            try { Width = ComputeWidth(SafeLineCount(), size, CurrentFont()); }
            catch { Width = 30; }
        }

        private static int DigitCount(int n)
        {
            if (n < 1) n = 1;
            int d = 1;
            while (n >= 10) { n /= 10; d++; }
            return d;
        }

        internal void ApplyTheme()
        {
            _bg = WpfSettings.CardBg;   // 与编辑器同卡（白卡视觉连续）
            InvalidateVisual();
        }

        /// <summary>问题行圆点（F6）：Info/Warning 都出点（SP001 只在此可见；不做 tooltip——
        /// 本槽 IsHitTestVisible=false，悬停说明由编辑器卡片负责）。</summary>
        internal void SetLintIssues(List<SqlLintFinding> issues)
        {
            _lintLines.Clear();
            if (issues != null && issues.Count > 0)
            {
                string text = _editor != null ? _editor.Text : null;
                foreach (var f in issues)
                {
                    if (f == null) continue;
                    int line = LineOfOffset(text, f.Start);
                    SqlLintSeverity cur;
                    if (!_lintLines.TryGetValue(line, out cur) || f.Severity > cur)
                        _lintLines[line] = f.Severity;
                }
            }
            InvalidateVisual();
        }

        private static int LineOfOffset(string text, int offset)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int max = Math.Max(0, Math.Min(offset, text.Length));
            int n = 0;
            for (int i = 0; i < max; i++) if (text[i] == '\n') n++;
            return n;
        }

        /// <summary>探针：有检查标记的行数（圆点数据面同步断言）。</summary>
        internal int GuiTestLintLineCount { get { return _lintLines.Count; } }

        private void HookScroll()
        {
            var sv = FindScrollViewer(_editor);
            if (sv == null || ReferenceEquals(sv, _scroll)) return;
            _scroll = sv;
            _scroll.ScrollChanged += (s, e) => InvalidateVisual();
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

        protected override void OnRender(DrawingContext dc)
        {
            if (_editor == null) return;
            dc.DrawRectangle(_bg, null, new Rect(0, 0, ActualWidth, ActualHeight));   // 槽底
            if (_scroll == null && _editor.IsLoaded) HookScroll();

            int lineCount = SafeLineCount();   // 文本实测行数（2026-10-28 用户实录"行号不全"根因：
            // TextBox.LineCount 是内部 TextBlock 布局态的派生值——大粘贴后 TextChanged 先于
            // 布局结算，LineCount 停在旧值（未布局时恒 1），行号画到旧行数就断尾；SafeLineCount
            // 只扫文本，永不陈旧。行位置仍逐行问 TextBox 矩形（拿不到退均匀推算）。
            if (lineCount < 1) lineCount = 1;

            // 行高问 TextBox（首行 rect；空文本 rect 为空 → 字号推算兜底）
            double lineH = 0;
            if (_editor.Text.Length > 0)
            {
                try
                {
                    var r0 = _editor.GetRectFromCharacterIndex(Math.Max(0, Math.Min(_editor.CaretIndex, _editor.Text.Length - 1)));
                    lineH = r0.Height;
                }
                catch { }
            }
            if (lineH <= 0) lineH = _editor.FontSize * 1.4;

            int caretLine;
            try { caretLine = _editor.GetLineIndexFromCharacterIndex(_editor.SelectionStart); } catch { caretLine = 0; }

            int first;
            try { first = _editor.GetFirstVisibleLineIndex(); } catch { first = 0; }
            if (first < 0) first = 0;
            int visible = (int)Math.Ceiling(ActualHeight / Math.Max(1, lineH)) + 2;   // +2 冗余：行高推算偏大时末几行不缺号

            var font = CurrentFont();
            var numFt = new FormattedText("0", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                font, _editor.FontSize - 1.5, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            double digitH = numFt.Height;

            // 坐标约定（2026-10-29 用户实录"从某一行起不显示行号"根因，探针取证）：GetRectFrom
            // CharacterIndex 返回的是**视口坐标**（已扣滚动量——vOff=1800 时行 125 的 top=30.6=
            // 内容位 1831−1800），与 SqlEditorOverlay 同一条约定（其 off 仅作变更检测不参与
            // 画位）。旧代码再减一次 VerticalOffset=双重扣减，滚动越深 y 越负，行号整段被
            // 视口裁掉。改：rect.Top 直接用；推算兜底同口径 (i-first)×行高。
            for (int i = first; i < Math.Min(lineCount, first + visible); i++)
            {
                double y;
                try
                {
                    int charIdx = _editor.GetCharacterIndexFromLineIndex(i);
                    var rect = _editor.Text.Length > 0 && charIdx < _editor.Text.Length
                        ? _editor.GetRectFromCharacterIndex(charIdx)
                        : Rect.Empty;
                    y = rect.IsEmpty ? (i - first) * lineH + _editor.Padding.Top : rect.Top;
                }
                catch { y = (i - first) * lineH + _editor.Padding.Top; }
                if (y + lineH < 0 || y > ActualHeight) continue;

                bool current = i == caretLine;
                var ft = new FormattedText((i + 1).ToString(), CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, font, _editor.FontSize - 1.5,
                    // 行号色（2026-10-29 新配色，VS Code editorLineNumber 同款）：常规低对比灰、
                    // 当前行深靛蓝——强调蓝只留给操作，行号用电位置提示色
                    current ? WpfSettings.LineNumberActive : WpfSettings.LineNumber,
                    VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(ft, new Point(Width - RightPad - ft.Width, y + (lineH - digitH) / 2.0));

                // 问题行圆点（F6）：4px 直径，Info=强调蓝 / Warning=警告橙（悬停说明走编辑器卡片）
                SqlLintSeverity sev;
                if (_lintLines.TryGetValue(i, out sev))
                {
                    var dot = sev == SqlLintSeverity.Info ? WpfSettings.AccentBrush : WpfSettings.Warning;
                    dc.DrawEllipse(dot, null, new Point(4, y + lineH / 2.0), 2, 2);
                }
            }

            // 右缘分隔线退役（2026-10-29 用户裁定：区域不再用框线）
        }
    }
}

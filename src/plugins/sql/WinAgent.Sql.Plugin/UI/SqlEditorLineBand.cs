using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 编辑器当前行高亮带（2026-10-29 新配色，VS Code editor.lineHighlightBackground 同款）：
    /// 铺在文字下层的一条整行灰带，标出光标所在行。位置一律问 TextBox API
    /// （GetLineIndexFromCharacterIndex / GetCharacterIndexFromLineIndex /
    /// GetRectFromCharacterIndex），与 SqlEditorGutter / SqlEditorOverlay 同一条布局铁律。
    /// 可见前提：编辑器 TextBox 背景须透明（宿主卡白由 _editorBorder 承担），否则整条被自身
    /// 不透明底盖住。
    /// </summary>
    internal sealed class SqlEditorLineBand : FrameworkElement
    {
        private readonly TextBox _editor;
        private ScrollViewer _scroll;
        private Vector _lastOffset = new Vector(-1, -1);

        public SqlEditorLineBand(TextBox editor)
        {
            _editor = editor;
            IsHitTestVisible = false;   // 纯视觉层：点击穿到下层编辑器
            ClipToBounds = true;
            editor.SelectionChanged += (s, e) => InvalidateVisual();   // 光标行随光标
            editor.TextChanged += (s, e) => InvalidateVisual();
            editor.SizeChanged += (s, e) => InvalidateVisual();
            editor.LayoutUpdated += (s, e) =>
            {
                if (_scroll == null && editor.IsLoaded) HookScroll();
                if (_scroll == null) return;
                var off = new Vector(_scroll.HorizontalOffset, _scroll.VerticalOffset);
                if (off != _lastOffset) { _lastOffset = off; InvalidateVisual(); }   // 滚动=行带跟走
            };
        }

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
            if (_editor == null || string.IsNullOrEmpty(_editor.Text)) return;
            double top, h;
            try
            {
                int line = _editor.GetLineIndexFromCharacterIndex(Math.Min(_editor.CaretIndex, _editor.Text.Length));
                if (line < 0) return;
                int idx = _editor.GetCharacterIndexFromLineIndex(line);
                if (idx < 0) return;
                var r = _editor.GetRectFromCharacterIndex(idx);
                if (r.IsEmpty) return;
                // GetRectFromCharacterIndex 返回**视口坐标**（见 SqlEditorGutter 取证注），
                // 直接当画位用；不再叠加滚动量（叠加=双重扣减，越滚越偏）
                top = r.Top;
                h = r.Height;
            }
            catch { return; }
            if (h <= 0) h = _editor.FontSize * 1.4;
            var rect = new Rect(0, top, ActualWidth, h);
            if (rect.Bottom < 0 || rect.Top > ActualHeight) return;
            dc.DrawRectangle(WpfSettings.LineHighlight, null, rect);
        }
    }
}

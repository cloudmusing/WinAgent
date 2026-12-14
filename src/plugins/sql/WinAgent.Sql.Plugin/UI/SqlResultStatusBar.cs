using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 结果区底部固定状态条（2026-11-03 用户裁定「把状态条固定」「结果页才显示筛选所有列」
    /// 「完成毫秒放状态条」）：常驻 SqlResultView 第三行，切消息/计划页不消失；快速筛选框/行数/
    /// 清除全部/chips 只在绑定结果网格时显示，右侧执行状态（完成 Xms/失败/已取消）+ CSV/XLSX
    /// 同归此条。过滤逻辑仍全部由 SqlResultGrid 持有。
    /// </summary>
    internal sealed class SqlResultStatusBar : Border
    {
        private const string GeoSearch = "M9.5,5.5 A4,4 0 1,1 1.5,5.5 A4,4 0 1,1 9.5,5.5 M8.3,8.3 L10.8,10.8";
        private const string GeoClose = "M3.5,3.5 L8.5,8.5 M8.5,3.5 L3.5,8.5";

        private SqlResultGrid _grid;
        private Action _csvAction;
        private Action _xlsxAction;

        private readonly StackPanel _topRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly Border _quickHost;
        private readonly TextBox _quickBox;
        private readonly TextBlock _quickHint;
        private readonly Border _quickClear;
        private readonly StackPanel _chipPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly ScrollViewer _chipScroll;
        private readonly TextBlock _rowCount;
        private readonly Border _clearAll;
        private readonly TextBlock _statusText;

        internal SqlResultStatusBar()
        {
            // 竖直 Padding 必须为 0（2026-11-05 四轮修「筛选框下框线被裁」）：Height 20 里顶部
            // 边框线 1px + 上下 Padding 各 1px 吃掉 3px=内容可用 17px，18px 筛选框底部溢出条外
            // 1px 被外层行高裁掉——下框线（含焦点蓝）看不见。归零后可用 19px，框完整在条内。
            Padding = new Thickness(8, 0, 8, 0);
            BorderThickness = new Thickness(0, 1, 0, 0);
            Height = 20;   // 固定条高：非结果页只余状态文本时也不塌陷（用户裁定「固定」；2026-11-05 二轮再收 22→20）

            _quickBox = new TextBox
            {
                Name = "QuickFilterBox",
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = WpfSettings.TextPrimary,
                CaretBrush = WpfSettings.TextPrimary,
                FontSize = 11.5,
                Padding = new Thickness(20, 1, 18, 1),
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "在所有列中筛选（空格分隔多个关键词 = 同时满足）；Ctrl+Shift+L 聚焦",
            };
            _quickHint = new TextBlock
            {
                Text = "筛选所有列…",
                Foreground = WpfSettings.TextTertiary,
                FontSize = 11.5,
                Margin = new Thickness(22, 0, 18, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            var magnifier = new Path
            {
                Data = Geometry.Parse(GeoSearch),
                Stroke = WpfSettings.TextTertiary,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.None,
                Width = 12,
                Height = 12,
                Margin = new Thickness(7, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
            };
            _quickClear = BuildIconButton(GeoClose, WpfSettings.TextTertiary, "清除快速筛选", () =>
            {
                _quickBox.Text = "";
                if (_grid != null) _grid.SetQuickFilter("", true);
                _quickBox.Focus();
            });
            _quickClear.HorizontalAlignment = HorizontalAlignment.Right;
            _quickClear.Margin = new Thickness(0, 0, 4, 0);
            _quickClear.Visibility = Visibility.Collapsed;
            var quickInner = new Grid();
            quickInner.Children.Add(_quickBox);
            quickInner.Children.Add(_quickHint);
            quickInner.Children.Add(magnifier);
            quickInner.Children.Add(_quickClear);
            _quickHost = new Border
            {
                Background = WpfSettings.InputBg,
                BorderBrush = WpfSettings.InputBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Height = 18,   // 框高不随条缩（2026-11-05 三轮：20px 条内放 18px 框余 2px 正合适——
                                // 二轮把框跟条压到 16 显得过矮；条薄与框饱满可以兼得）
                MinWidth = 190,
                MaxWidth = 300,
                Margin = new Thickness(0, 0, 10, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = quickInner,
                ToolTip = _quickBox.ToolTip,
            };
            _quickBox.GotKeyboardFocus += (s, e) => _quickHost.BorderBrush = WpfSettings.AccentBrush;
            _quickBox.LostKeyboardFocus += (s, e) => _quickHost.BorderBrush = WpfSettings.InputBorder;
            _quickBox.TextChanged += (s, e) =>
            {
                bool has = _quickBox.Text.Length > 0;
                _quickHint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
                _quickClear.Visibility = has ? Visibility.Visible : Visibility.Hidden;
                if (_grid != null) _grid.SetQuickFilter(_quickBox.Text, false);
            };
            _quickBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { if (_grid != null) _grid.SetQuickFilter(_quickBox.Text, true); e.Handled = true; }
                else if (e.Key == Key.Escape && _quickBox.Text.Length > 0)
                {
                    _quickBox.Text = "";
                    if (_grid != null) _grid.SetQuickFilter("", true);
                    e.Handled = true;
                }
            };

            _rowCount = new TextBlock
            {
                FontSize = 11,
                Foreground = WpfSettings.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0),
            };
            _chipScroll = new ScrollViewer
            {
                Content = _chipPanel,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalAlignment = VerticalAlignment.Center,
                Focusable = false,
            };
            _clearAll = BuildLinkButton("清除全部", () => { if (_grid != null) _grid.ClearAllFilters(); });
            _clearAll.Visibility = Visibility.Collapsed;

            // 右端：执行状态（完成 Xms/失败/已取消——2026-11-03 从命令栏结果图标右侧迁来），
            // 再右才是 CSV/XLSX；导出钮只在结果页可见。
            _statusText = new TextBlock
            {
                FontSize = 11,
                Foreground = WpfSettings.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                MaxWidth = 280,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var csvBtn = BuildBarButton("CSV", "导出当前结果集为 CSV（UTF-8 BOM；公式注入未消毒——见导出后提示）");
            csvBtn.MouseLeftButtonUp += (s, e) => { var a = _csvAction; if (a != null) a(); };
            var xlsxBtn = BuildBarButton("XLSX", "导出当前结果集为 Excel 工作簿（表头冻结/可筛选；文本单元格不会被当作公式）");
            xlsxBtn.MouseLeftButtonUp += (s, e) => { var a = _xlsxAction; if (a != null) a(); };
            _topRight.Margin = new Thickness(0, 0, 4, 0);
            _topRight.Children.Add(csvBtn);
            _topRight.Children.Add(xlsxBtn);

            // 单行：[快速筛选框] [行数] [清除全部] [chips …] … [执行状态] [CSV/XLSX]
            var bottom = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_topRight, Dock.Right);
            DockPanel.SetDock(_statusText, Dock.Right);
            DockPanel.SetDock(_quickHost, Dock.Left);
            DockPanel.SetDock(_rowCount, Dock.Left);
            DockPanel.SetDock(_clearAll, Dock.Left);
            bottom.Children.Add(_topRight);
            bottom.Children.Add(_statusText);
            bottom.Children.Add(_quickHost);
            bottom.Children.Add(_rowCount);
            bottom.Children.Add(_clearAll);
            bottom.Children.Add(_chipScroll);
            Child = bottom;

            PreviewKeyDown += OnBarPreviewKeyDown;
            ApplyTheme();
            Unbind();
        }

        /// <summary>绑定活动结果页网格（快速筛选/行数/清除全部/chips/导出随页签切换；null=非结果页）。</summary>
        internal void Bind(SqlResultGrid grid, Action exportCsv, Action exportXlsx)
        {
            if (!ReferenceEquals(_grid, grid))
            {
                if (_grid != null) _grid.FilterStateChanged -= OnGridFilterStateChanged;
                _grid = grid;
                if (_grid != null) _grid.FilterStateChanged += OnGridFilterStateChanged;
            }
            _csvAction = exportCsv;
            _xlsxAction = exportXlsx;
            bool bound = _grid != null;
            var vis = bound ? Visibility.Visible : Visibility.Collapsed;
            _quickHost.Visibility = vis;
            _rowCount.Visibility = vis;
            _chipScroll.Visibility = vis;
            _topRight.Visibility = vis;
            if (!bound)
            {
                _clearAll.Visibility = Visibility.Collapsed;
                return;
            }
            if (_quickBox.Text != _grid.QuickFilterText) _quickBox.Text = _grid.QuickFilterText;
            Refresh();
        }

        internal void Unbind() { Bind(null, null, null); }

        /// <summary>执行收尾状态（SqlPane 执行路径写入；跨页签保留，不随快速筛选显隐）。</summary>
        internal void SetStatusText(string text) { _statusText.Text = text ?? ""; }

        internal string StatusText { get { return _statusText.Text ?? ""; } }

        /// <summary>Ctrl+Shift+L 在状态条内也生效（焦点不在网格上时网格收不到）。</summary>
        private void OnBarPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_grid == null || !_grid.IsFilterShortcut(e)) return;
            _grid.RunFilterShortcut();
            e.Handled = true;
        }

        internal void FocusQuickBox()
        {
            if (_grid == null) return;
            _quickBox.Focus();
            Keyboard.Focus(_quickBox);
            _quickBox.SelectAll();
        }

        /// <summary>主题刷新（SqlResultView.ApplyTheme 与网格 ApplyTheme 转发）。</summary>
        internal void ApplyTheme()
        {
            Background = WpfSettings.SubWindowBg;
            BorderBrush = WpfSettings.Divider;
            _quickHost.Background = WpfSettings.InputBg;
            _quickHost.BorderBrush = _quickBox.IsKeyboardFocused ? WpfSettings.AccentBrush : WpfSettings.InputBorder;
            _quickBox.Foreground = WpfSettings.TextPrimary;
            _quickBox.CaretBrush = WpfSettings.TextPrimary;
            _quickHint.Foreground = WpfSettings.TextTertiary;
            _rowCount.Foreground = WpfSettings.TextTertiary;
            _statusText.Foreground = WpfSettings.TextTertiary;
            var clearLabel = _clearAll.Child as TextBlock;
            if (clearLabel != null) clearLabel.Foreground = WpfSettings.AccentBrush;
            ThemeTopRight();
            Refresh();
        }

        /// <summary>状态条右端导出钮随主题换色（MakeHeaderButton 初值同款）。</summary>
        private void ThemeTopRight()
        {
            foreach (FrameworkElement el in _topRight.Children)
            {
                var b = el as Border;
                if (b == null) continue;
                b.BorderBrush = WpfSettings.CardBorder;
                var t = b.Child as TextBlock;
                if (t != null) t.Foreground = WpfSettings.TextSecondary;
            }
        }

        private void OnGridFilterStateChanged()
        {
            if (_grid == null) return;
            if (_quickBox.Text != _grid.QuickFilterText)
                _quickBox.Text = _grid.QuickFilterText;   // 快捷键/状态条清空时回写输入框
            Refresh();
        }

        internal void Refresh()
        {
            if (_grid == null) return;
            int total = _grid.TotalRows;
            int visible = _grid.Items.Count;
            _rowCount.Text = visible == total ? total + " 行" : visible + " / " + total + " 行";
            _rowCount.Foreground = visible == total ? WpfSettings.TextTertiary : WpfSettings.TextSecondary;

            _chipPanel.Children.Clear();
            foreach (var chip in _grid.ActiveFilterChips())
                _chipPanel.Children.Add(BuildChip(chip.Text, chip.Clear));
            bool any = _chipPanel.Children.Count > 0 || _grid.QuickFilterText.Length > 0;
            _clearAll.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            _quickClear.Visibility = _quickBox.Text.Length > 0 ? Visibility.Visible : Visibility.Hidden;
            _quickHint.Visibility = _quickBox.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private Border BuildChip(string text, Action clear)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = WpfSettings.AccentBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var close = BuildIconButton(GeoClose, WpfSettings.AccentBrush, "清除该筛选", clear);
            close.Width = 12;
            close.Height = 12;
            close.Margin = new Thickness(3, 0, 0, 0);
            var inner = new StackPanel { Orientation = Orientation.Horizontal };
            inner.Children.Add(label);
            inner.Children.Add(close);
            return new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = AccentSoftBrush(),
                Padding = new Thickness(8, 1, 4, 1),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = inner,
                ToolTip = "生效中的筛选——点 × 只清这一列",
            };
        }

        private static Brush AccentSoftBrush()
        {
            var b = new SolidColorBrush(WpfSettings.AccentSoft);
            b.Freeze();
            return b;
        }

        private static Border BuildBarButton(string text, string tip)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(2, 0, 0, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                BorderBrush = WpfSettings.CardBorder,
                Cursor = Cursors.Hand,
                ToolTip = tip,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text, FontSize = 11, Foreground = WpfSettings.TextSecondary },
            };
            b.MouseEnter += (s, e) => b.Background = WpfSettings.ListHover;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            return b;
        }

        private static Border BuildIconButton(string geometry, Brush stroke, string tip, Action onClick)
        {
            var icon = new Path
            {
                Data = Geometry.Parse(geometry),
                Stroke = stroke,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.None,
                Width = 12,
                Height = 12,
                SnapsToDevicePixels = true,
            };
            var btn = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(3),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = tip,
                VerticalAlignment = VerticalAlignment.Center,
                Child = icon,
            };
            btn.MouseEnter += (s, e) => btn.Background = WpfSettings.ListHover;
            btn.MouseLeave += (s, e) => btn.Background = Brushes.Transparent;
            btn.PreviewMouseLeftButtonDown += (s, e) => e.Handled = true;
            btn.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return btn;
        }

        private static Border BuildLinkButton(string text, Action onClick)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = WpfSettings.AccentBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var btn = new Border
            {
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 1, 6, 1),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = label,
            };
            btn.MouseEnter += (s, e) => btn.Background = WpfSettings.ListHover;
            btn.MouseLeave += (s, e) => btn.Background = Brushes.Transparent;
            btn.PreviewMouseLeftButtonDown += (s, e) => e.Handled = true;
            btn.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return btn;
        }

        // ── GuiTest 探针 ──

        internal TextBox GuiTestQuickBox { get { return _quickBox; } }

        internal Border GuiTestQuickHost { get { return _quickHost; } }

        internal string GuiTestRowCountText { get { return _rowCount.Text; } }

        internal List<string> GuiTestChipTexts()
        {
            return _grid != null ? _grid.ActiveFilterChips().Select(c => c.Text).ToList() : new List<string>();
        }

        internal int GuiTestChipVisualCount { get { return _chipPanel.Children.Count; } }

        internal bool GuiTestClearAllVisible { get { return _clearAll.Visibility == Visibility.Visible; } }

        internal void GuiTestClickClearAll() { if (_grid != null) _grid.ClearAllFilters(); }

        internal Border GuiTestBottomBar { get { return this; } }

        internal Border GuiTestClearAllButton { get { return _clearAll; } }

        internal TextBlock GuiTestRowCountBlock { get { return _rowCount; } }

        internal StackPanel GuiTestChipPanel { get { return _chipPanel; } }

        internal StackPanel GuiTestTopRightHost { get { return _topRight; } }

        internal TextBlock GuiTestStatusTextBlock { get { return _statusText; } }

        internal string GuiTestStatusText { get { return _statusText.Text; } }

        internal bool GuiTestBoundTo(SqlResultGrid grid) { return ReferenceEquals(_grid, grid); }

        internal void GuiTestFocusQuickBox() { FocusQuickBox(); }
    }
}

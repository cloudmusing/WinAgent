using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 编辑器悬停卡片（F3，2026-11-07）：标题/副标题固定，正文行区封顶高度内滚动
    /// （异步行数回填后顶边不跳动）。骨架照抄 SqlParamHintPopup 防坑（StaysOpen=true、
    /// Focusable=false、AllowsTransparency、关闭全由宿主驱动），另补两项参数提示没有的：
    /// **水平 clamp 到屏幕工作区**（RelativePoint 对屏幕右缘是贴边溢出）与**可点击壳体**
    /// （Background 非空，点击弹窗被吞不穿透）。
    /// 2026-11-08 排版重做：标题行药丸（表/列/警告）+ 发丝线分区 + 字段两列对齐 +
    /// 列行三列（名/类型/徽章/备注）+ 外键箭头配色 + ChatPanel 同款细滚动条。
    /// </summary>
    public sealed class SqlHoverPopup
    {
        internal const double MaxWidth = 520;
        internal const double MaxLinesHeight = 320;   // ≈16 行：表卡列清单可见度与屏幕占位折中（超出滚动）
        private const double PadX = 12;
        private const double PadY = 10;
        private const double MinWidthBody = 224;      // 有列/参数/外键分组的卡：窄表也不缩成一条
        private const double MinWidthPlain = 200;

        private static readonly FontFamily UiFont = new FontFamily("Segoe UI, Microsoft YaHei UI");
        private static readonly FontFamily MonoFont = new FontFamily("Consolas, Microsoft YaHei UI");

        private readonly System.Windows.Controls.Primitives.Popup _popup = new System.Windows.Controls.Primitives.Popup
        {
            StaysOpen = true,
            Focusable = false,
            AllowsTransparency = true,
            Placement = PlacementMode.RelativePoint,
            PopupAnimation = PopupAnimation.Fade,
        };
        private readonly Border _shell;
        private readonly StackPanel _header = new StackPanel { Focusable = false };
        private readonly DockPanel _titleRow = new DockPanel { Focusable = false, LastChildFill = true };
        private readonly TextBlock _title = new TextBlock { Focusable = false, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _subRest = new TextBlock { Focusable = false, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        private readonly Border _kindPill = new Border { Focusable = false, CornerRadius = new CornerRadius(3), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        private readonly TextBlock _kindPillText = new TextBlock { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _headerRule = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        private readonly StackPanel _lines = new StackPanel { Focusable = false };
        private readonly ScrollViewer _scroll;

        private SqlHoverCard _card;
        private UIElement _target;
        private Rect _anchor;
        private bool _pointerInside;

        /// <summary>指针进入卡片（宿主据此撤销「离开词元」的宽限关窗并冻结换词）。</summary>
        public event EventHandler PointerEntered;

        /// <summary>指针离开卡片（宿主据此重新开始宽限关窗）。</summary>
        public event EventHandler PointerLeft;

        public SqlHoverPopup()
        {
            _title.FontFamily = MonoFont;
            _title.FontSize = 13;
            _title.FontWeight = FontWeights.SemiBold;
            _title.MaxWidth = MaxWidth - 120;

            _kindPillText.FontFamily = UiFont;
            _kindPillText.FontSize = 10;
            _kindPill.Child = _kindPillText;

            _subRest.FontFamily = UiFont;
            _subRest.FontSize = 10.5;

            DockPanel.SetDock(_title, Dock.Left);
            DockPanel.SetDock(_kindPill, Dock.Left);
            _titleRow.Children.Add(_title);
            _titleRow.Children.Add(_kindPill);
            _titleRow.Children.Add(_subRest);
            _header.Children.Add(_titleRow);
            _header.Children.Add(_headerRule);

            _scroll = new ScrollViewer
            {
                Focusable = false,
                MaxHeight = MaxLinesHeight,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 4, 0, 0),
                Background = Brushes.Transparent,   // 非 null：滚轮/点击落在空白处也算卡片内（null 背景不参与命中）
                Content = _lines,
            };
            _lines.Background = Brushes.Transparent;
            _shell = new Border
            {
                Focusable = false,
                MaxWidth = MaxWidth,
                MinWidth = MinWidthPlain,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Background = Brushes.White,       // 必须非空：不透明底吃点击（防穿透到编辑器）
                BorderBrush = Brushes.Black,
                Padding = new Thickness(PadX, PadY, PadX, 9),
                Margin = new Thickness(0, 0, 4, 6),   // 自绘双描边近似阴影（Popup AllowsTransparency 免 DropShadow 命中区坑——候选弹窗同款）
                Child = new StackPanel
                {
                    Focusable = false,
                    Children = { _header, _scroll },
                },
            };
            _popup.Child = _shell;
            _shell.MouseEnter += OnShellMouseEnter;
            _shell.MouseLeave += OnShellMouseLeave;
            SqlSubtleScrollBar.InstallVertical(_shell);
            ApplyTheme();
        }

        private void OnShellMouseEnter(object s, MouseEventArgs e)
        {
            _pointerInside = true;
            var h = PointerEntered;
            if (h != null) h(this, EventArgs.Empty);
        }

        private void OnShellMouseLeave(object s, MouseEventArgs e)
        {
            _pointerInside = false;
            var h = PointerLeft;
            if (h != null) h(this, EventArgs.Empty);
        }

        /// <summary>探针：指针进/出卡片（走真实事件处理器，宿主订阅一并触发）。</summary>
        internal void GuiTestPointerEnter() { OnShellMouseEnter(null, null); }

        internal void GuiTestPointerLeave() { OnShellMouseLeave(null, null); }

        /// <summary>探针：在正文首行发真实滚轮事件（=真实指针命中路径：行→StackPanel→ScrollViewer）。</summary>
        internal void GuiTestWheel(int delta)
        {
            var dev = Mouse.PrimaryDevice ?? InputManager.Current.PrimaryMouseDevice;
            if (dev == null) return;
            var target = (_lines.Children.Count > 0 ? _lines.Children[0] as UIElement : null) ?? (UIElement)_scroll;
            target.RaiseEvent(new MouseWheelEventArgs(dev, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent });
        }

        internal double GuiTestScrollOffset { get { return _scroll.VerticalOffset; } }

        internal double GuiTestScrollableHeight
        {
            get
            {
                try { _scroll.UpdateLayout(); } catch { }
                return _scroll.ScrollableHeight;
            }
        }

        /// <summary>探针：正文行结构（Field,Section,Column…——排版分组断言）。</summary>
        internal string GuiTestRowKinds
        {
            get
            {
                if (_card == null || _card.Rows == null) return "";
                var sb = new StringBuilder();
                foreach (var r in _card.Rows)
                {
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(r.Kind.ToString());
                }
                return sb.ToString();
            }
        }

        /// <summary>探针：字段行投影（label=value；结构行与纯文本 Lines 同步断言用）。</summary>
        internal string GuiTestRowLabels
        {
            get
            {
                if (_card == null || _card.Rows == null) return "";
                var sb = new StringBuilder();
                foreach (var r in _card.Rows)
                {
                    if (r.Kind != SqlHoverRowKind.Field) continue;
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(r.Label).Append('=').Append(r.Value);
                }
                return sb.ToString();
            }
        }

        internal double GuiTestMinWidth { get { return _shell.MinWidth; } }

        /// <summary>探针：卡片实际宽度（窄字段表的最小宽度生效断言）。</summary>
        internal double GuiTestShellWidth
        {
            get
            {
                try { _shell.UpdateLayout(); } catch { }
                return _shell.ActualWidth > 0 ? _shell.ActualWidth : _shell.DesiredSize.Width;
            }
        }

        /// <summary>探针：正文竖滚动条实际宽度（细滚动条 16px 轨道生效断言；无条=0）。</summary>
        internal double GuiTestVerticalBarWidth
        {
            get
            {
                try { _scroll.UpdateLayout(); } catch { }
                var bar = FindDescendant<ScrollBar>(_scroll);
                return bar != null ? bar.ActualWidth : 0;
            }
        }

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                var hit = c as T;
                if (hit != null) return hit;
                hit = FindDescendant<T>(c);
                if (hit != null) return hit;
            }
            return null;
        }

        public bool IsOpen { get { return _popup.IsOpen; } }

        /// <summary>探针：当前卡片（异步回填判同一性用）。</summary>
        internal SqlHoverCard GuiTestCard { get { return _card; } }

        /// <summary>显示/更新（锚=词矩形，控件坐标）。先排后开：约束宽=封顶宽取 h，再定偏移。</summary>
        public void Show(UIElement placementTarget, Rect anchor, SqlHoverCard card)
        {
            _target = placementTarget;
            _anchor = anchor;
            _popup.PlacementTarget = placementTarget;
            _popup.Placement = PlacementMode.RelativePoint;
            SetCard(card);
            Place(force: true);
            _popup.IsOpen = true;
        }

        /// <summary>重设卡片（异步补行/元数据回填后重绘；仍按原锚重排，长得更高也不出屏）。
        /// 指针已在卡片内滚读时**不重排**——弹窗从光标下移走会让滚轮落空。</summary>
        public void SetCard(SqlHoverCard card)
        {
            _card = card;
            _shell.MinWidth = HasGroupedBody(card) ? MinWidthBody : MinWidthPlain;
            RebuildLines();
            if (_popup.IsOpen) Place();
        }

        private static bool HasGroupedBody(SqlHoverCard card)
        {
            if (card == null || card.Rows == null) return false;
            foreach (var r in card.Rows)
                if (r.Kind == SqlHoverRowKind.Section || r.Kind == SqlHoverRowKind.Column || r.Kind == SqlHoverRowKind.ForeignKey)
                    return true;
            return false;
        }

        /// <summary>按当前卡片尺寸重排（水平 clamp + 下方不够翻到词上方）。</summary>
        private void Place(bool force = false)
        {
            if (_target == null) return;
            if (_pointerInside && !force) return;   // 指针在卡片里：位置冻结，否则重排把卡片从光标下挪走
            _shell.Measure(new Size(MaxWidth, double.PositiveInfinity));
            double w = Math.Min(Math.Max(80, _shell.DesiredSize.Width), MaxWidth);
            double h = Math.Max(40, _shell.DesiredSize.Height);
            double x = _anchor.X;
            double y = _anchor.Bottom + 2;
            try
            {
                var src = PresentationSource.FromVisual(_target);
                if (src != null && src.CompositionTarget != null)
                {
                    var toDip = src.CompositionTarget.TransformFromDevice;
                    var work = SystemParameters.WorkArea;
                    var pTop = _target.PointToScreen(new Point(_anchor.Left, _anchor.Top));
                    var pBottom = _target.PointToScreen(new Point(_anchor.Left, _anchor.Bottom));
                    var pOrigin = _target.PointToScreen(new Point(0, 0));
                    double ax = toDip.Transform(pTop).X;
                    double ayTop = toDip.Transform(pTop).Y;
                    double ayBottom = toDip.Transform(pBottom).Y;
                    double ox = toDip.Transform(pOrigin).X;
                    double oy = toDip.Transform(pOrigin).Y;
                    // 水平 clamp（参数提示没做）：右缘不够就左移，左缘不够贴左
                    double left = ax;
                    if (left + w > work.Right - 2) left = work.Right - 2 - w;
                    if (left < work.Left + 2) left = work.Left + 2;
                    double top = ayBottom + 2;
                    if (top + h > work.Bottom - 2)
                    {
                        double above = ayTop - 2 - h;
                        top = above >= work.Top + 2 ? above : Math.Max(work.Top + 2, work.Bottom - 2 - h);
                    }
                    x = left - ox;
                    y = top - oy;
                }
            }
            catch { }
            _popup.HorizontalOffset = x;
            _popup.VerticalOffset = y;
        }

        public void Close()
        {
            _popup.IsOpen = false;
            _card = null;
            _target = null;
            _pointerInside = false;
            RebuildLines();
        }

        /// <summary>主题应用（SqlPane.ApplyTheme 顺带刷）。行内 Run 前景=构建时快照——重建而非遍历改色。</summary>
        public void ApplyTheme()
        {
            _shell.Background = SqlTheme.CardBg;
            _shell.BorderBrush = SqlTheme.IsDark ? SqlTheme.InputBorderStrong : SqlTheme.InputBorder;
            _headerRule.Background = SqlTheme.Divider;
            _title.Foreground = SqlTheme.TextPrimary;
            _subRest.Foreground = SqlTheme.TextTertiary;
            SqlSubtleScrollBar.Refresh(_shell);
            RebuildLines();
        }

        // ── 正文排版 ──

        private void RebuildLines()
        {
            _lines.Children.Clear();
            UpdateHeader();
            if (_card != null)
            {
                var rows = _card.Rows;
                if (rows == null || rows.Count == 0)
                {
                    if (_card.Lines != null)
                        foreach (var line in _card.Lines) _lines.Children.Add(NewPlainText(line, SqlHoverRowKind.Text));
                }
                else
                {
                    int i = 0;
                    while (i < rows.Count)
                    {
                        if (rows[i].Kind == SqlHoverRowKind.Field)
                        {
                            int j = i + 1;
                            while (j < rows.Count && rows[j].Kind == SqlHoverRowKind.Field) j++;
                            _lines.Children.Add(BuildFieldGroup(rows, i, j));
                            i = j;
                        }
                        else if (rows[i].Kind == SqlHoverRowKind.Column)
                        {
                            int j = i + 1;
                            while (j < rows.Count && rows[j].Kind == SqlHoverRowKind.Column) j++;
                            _lines.Children.Add(BuildColumnGroup(rows, i, j));
                            i = j;
                        }
                        else
                        {
                            _lines.Children.Add(BuildRow(rows[i]));
                            i++;
                        }
                    }
                }
            }
            _scroll.Visibility = _lines.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateHeader()
        {
            _title.Text = _card != null ? _card.Title ?? "" : "";
            string sub = _card != null ? _card.Subtitle ?? "" : "";
            string pill = null, rest = null;
            if (!string.IsNullOrEmpty(sub))
            {
                int sep = sub.IndexOf(" · ", StringComparison.Ordinal);
                if (sep > 0)
                {
                    pill = sub.Substring(0, sep).Trim();
                    rest = sub.Substring(sep + 3).Trim();
                }
                else if (sub.Length <= 6 && sub.IndexOf(' ') < 0) pill = sub;
                else rest = sub;
            }
            bool hasPill = !string.IsNullOrEmpty(pill);
            _kindPill.Visibility = hasPill ? Visibility.Visible : Visibility.Collapsed;
            _kindPillText.Text = pill ?? "";
            if (hasPill)
            {
                bool warn = string.Equals(pill, "警告", StringComparison.Ordinal);
                _kindPill.Background = warn ? Tint(SqlTheme.Warning, 0x24) : SqlTheme.TableHeaderBg;
                _kindPillText.Foreground = warn ? SqlTheme.Warning : SqlTheme.TextTertiary;
            }
            _subRest.Text = rest ?? "";
            _subRest.Visibility = string.IsNullOrEmpty(rest) ? Visibility.Collapsed : Visibility.Visible;
            _headerRule.Visibility = _card != null
                && ((_card.Rows != null && _card.Rows.Count > 0) || (_card.Lines != null && _card.Lines.Count > 0))
                ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>字段两列：标签（三级灰 UI 字）与值（等宽正文色）按组内最宽标签对齐。</summary>
        private static FrameworkElement BuildFieldGroup(List<SqlHoverRow> rows, int from, int to)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = from; i < to; i++)
            {
                var r = rows[i];
                int gi = i - from;
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = new TextBlock
                {
                    Text = r.Label ?? "",
                    FontFamily = UiFont,
                    FontSize = 11.5,
                    Foreground = SqlTheme.TextTertiary,
                    Margin = new Thickness(0, 1.5, 16, 1.5),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var value = new TextBlock
                {
                    Text = r.Value ?? "",
                    FontFamily = MonoFont,
                    FontSize = 11.5,
                    Foreground = SqlTheme.TextPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 1.5, 0, 1.5),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetRow(label, gi);
                Grid.SetColumn(label, 0);
                Grid.SetRow(value, gi);
                Grid.SetColumn(value, 1);
                g.Children.Add(label);
                g.Children.Add(value);
            }
            return g;
        }

        /// <summary>列/参数行三列：名（正文色）/类型（二级灰）/徽章+备注（自动对齐 + 尾省略）。</summary>
        private static FrameworkElement BuildColumnGroup(List<SqlHoverRow> rows, int from, int to)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = from; i < to; i++)
            {
                var r = rows[i];
                int gi = i - from;
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var name = new TextBlock
                {
                    Text = r.Name ?? "",
                    FontFamily = MonoFont,
                    FontSize = 11.5,
                    Foreground = SqlTheme.TextPrimary,
                    Margin = new Thickness(2, 1, 12, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var type = new TextBlock
                {
                    Text = r.Type ?? "",
                    FontFamily = MonoFont,
                    FontSize = 11.5,
                    Foreground = SqlTheme.TextSecondary,
                    Margin = new Thickness(0, 1, 12, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var tail = BuildColumnTail(r);
                Grid.SetRow(name, gi);
                Grid.SetColumn(name, 0);
                Grid.SetRow(type, gi);
                Grid.SetColumn(type, 1);
                Grid.SetRow(tail, gi);
                Grid.SetColumn(tail, 2);
                g.Children.Add(name);
                g.Children.Add(type);
                g.Children.Add(tail);
            }
            return g;
        }

        private static FrameworkElement BuildColumnTail(SqlHoverRow r)
        {
            var dp = new DockPanel { Focusable = false, LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
            bool hasBadges = r.Badges != null && r.Badges.Count > 0;
            if (hasBadges)
            {
                var strip = new StackPanel { Orientation = Orientation.Horizontal, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
                foreach (var b in r.Badges) strip.Children.Add(BuildBadge(b));
                DockPanel.SetDock(strip, Dock.Left);
                dp.Children.Add(strip);
            }
            if (!string.IsNullOrEmpty(r.Note))
            {
                dp.Children.Add(new TextBlock
                {
                    Text = r.Note,
                    FontFamily = UiFont,
                    FontSize = 10.5,
                    Foreground = SqlTheme.TextTertiary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(hasBadges ? 6 : 0, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            return dp;
        }

        private static FrameworkElement BuildBadge(string text)
        {
            bool pk = string.Equals(text, "PK", StringComparison.Ordinal);
            return new Border
            {
                Focusable = false,
                Background = pk ? Tint(SqlTheme.AccentBrush, 0x1F) : SqlTheme.TableHeaderBg,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 0, 5, 1),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = text ?? "",
                    FontFamily = UiFont,
                    FontSize = 10,
                    Foreground = pk ? SqlTheme.AccentBrush : SqlTheme.TextTertiary,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }

        private static FrameworkElement BuildRow(SqlHoverRow r)
        {
            switch (r.Kind)
            {
                case SqlHoverRowKind.Section:
                    {
                        var dp = new DockPanel { Focusable = false, LastChildFill = true, Margin = new Thickness(0, 10, 0, 3) };
                        var label = new TextBlock
                        {
                            Text = r.Label ?? "",
                            FontFamily = UiFont,
                            FontSize = 10.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = SqlTheme.TextTertiary,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 8, 0),
                        };
                        DockPanel.SetDock(label, Dock.Left);
                        dp.Children.Add(label);
                        dp.Children.Add(new Border { Height = 1, Background = SqlTheme.Divider, VerticalAlignment = VerticalAlignment.Center });
                        return dp;
                    }
                case SqlHoverRowKind.ForeignKey:
                    {
                        var tb = new TextBlock
                        {
                            FontFamily = MonoFont,
                            FontSize = 11.5,
                            Margin = new Thickness(2, 1, 0, 1),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        tb.Inlines.Add(new Run(r.Name ?? "") { Foreground = SqlTheme.TextPrimary });
                        tb.Inlines.Add(new Run("  " + (r.Arrow ?? "") + "  ") { Foreground = SqlTheme.AccentBrush });
                        tb.Inlines.Add(new Run(r.Value ?? "") { Foreground = SqlTheme.TextSecondary });
                        return tb;
                    }
                case SqlHoverRowKind.Note:
                    return new TextBlock
                    {
                        Text = r.Value ?? "",
                        FontFamily = UiFont,
                        FontSize = 10.5,
                        Foreground = SqlTheme.TextTertiary,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(2, 1, 0, 1),
                    };
                case SqlHoverRowKind.Code:
                    return new TextBlock
                    {
                        Text = r.Value ?? "",
                        FontFamily = MonoFont,
                        FontSize = 11.5,
                        Foreground = SqlTheme.TextPrimary,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 1, 0, 1),
                    };
                case SqlHoverRowKind.Hint:
                    return new TextBlock
                    {
                        Text = r.Value ?? "",
                        FontFamily = UiFont,
                        FontSize = 10.5,
                        Foreground = SqlTheme.AccentBrush,
                        Margin = new Thickness(0, 3, 0, 1),
                    };
                default:
                    return NewPlainText(r.Value, r.Kind);
            }
        }

        private static TextBlock NewPlainText(string text, SqlHoverRowKind kind)
        {
            return new TextBlock
            {
                Text = text ?? "",
                FontFamily = kind == SqlHoverRowKind.Code ? MonoFont : UiFont,
                FontSize = 11.5,
                Foreground = kind == SqlHoverRowKind.Code ? SqlTheme.TextPrimary : SqlTheme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 1),
            };
        }

        private static Brush Tint(Brush brush, byte alpha)
        {
            var scb = brush as SolidColorBrush;
            if (scb == null) return brush;
            var c = scb.Color;
            var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        // ── 探针（无窗数据模型级）──

        /// <summary>探针：标题｜副标题｜正文行（"|" 连接）。</summary>
        internal string GuiTestTexts
        {
            get
            {
                if (_card == null) return null;
                var sb = new StringBuilder();
                sb.Append(_card.Title ?? "").Append('|').Append(_card.Subtitle ?? "");
                foreach (var l in _card.Lines) sb.Append('|').Append(l);
                return sb.ToString();
            }
        }

        /// <summary>探针：正文行列表。</summary>
        internal List<string> GuiTestLines { get { return _card != null ? _card.Lines : new List<string>(); } }
    }
}

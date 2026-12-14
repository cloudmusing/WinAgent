using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace WinAgent.Sql.Plugin
{
    /// <summary>补全列表条目（弹窗展示形；由 CompletionCandidate 映射而来）。
    /// **必须是属性不能是字段**——DataTemplate 的 {Binding Title} 只认属性，字段绑定静默
    /// 失败=整行文字空白（2026-10-24 用户实测"框架可见文字不见"根因）。</summary>
    public sealed class SqlCompletionItem
    {
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string Kind { get; set; }
        public string InsertText { get; set; }
        public bool IsHint { get; set; }
        /// <summary>悬停完整提示（多行；null/空=不出）——列项全量属性（SQL Prompt 悬停式）。</summary>
        public string TooltipText { get; set; }
        /// <summary>片段会话 id（F5；null=普通候选）。</summary>
        public string SnippetId { get; set; }
        /// <summary>过滤键（F5 片段：触发词前缀；null=按 Title 过滤）。</summary>
        public string MatchKey { get; set; }
    }

    /// <summary>
    /// SQL 编辑器补全弹窗（C1，WPF Popup——不抢焦点版）。键盘由 SqlPane 根路由转发；
    /// 视觉语言对齐宿主 @ 补全（CompletionListPopup）：徽标+名称+副标题、选中左缘强调条、
    /// 悬停即选中、单击提交。审核 R1-P1 防御：不用 StaysOpen=false（外击吞击+net472 重入坑），
    /// 关窗全部由宿主（编辑器外击/窗口失活挪动/失焦）手动驱动；Focusable=false 全链。
    /// </summary>
    public sealed class SqlCompletionPopup
    {
        private const int MaxVisibleRows = 8;

        private readonly System.Windows.Controls.Primitives.Popup _popup = new System.Windows.Controls.Primitives.Popup
        {
            StaysOpen = true,
            Focusable = false,
            AllowsTransparency = true,
            Placement = PlacementMode.RelativePoint,
            PopupAnimation = PopupAnimation.Fade,
        };
        private readonly ListBox _list = new ListBox
        {
            Focusable = false,
            BorderThickness = new Thickness(1),
            MaxHeight = 34 * MaxVisibleRows,
        };
        private List<SqlCompletionItem> _all = new List<SqlCompletionItem>();
        private string _prefix = "";

        /// <summary>条目被提交（点击或 Tab/Enter 转发）。提示行不触发。</summary>
        public event Action<SqlCompletionItem> ItemChosen;

        public bool IsOpen { get { return _popup.IsOpen; } }
        public bool HasSelectable { get { return _filtered.Any(i => !i.IsHint); } }

        /// <summary>当前弹的是否含**目录项**（表/列/视图/函数等非关键字——2026-10-26 用户
        /// 裁定："只要不是弹出内置目录补全，都应该 AI 补全"：弹真名归目录、AI 让位；
        /// 只弹关键字（如 WITH）不拦 AI）。</summary>
        public bool HasCatalogItems { get; private set; }

        private List<SqlCompletionItem> _filtered = new List<SqlCompletionItem>();

        public SqlCompletionPopup()
        {
            _list.SelectionMode = SelectionMode.Single;
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            _list.ItemTemplate = MakeTemplate();
            _list.PreviewMouseLeftButtonUp += (s, e) =>
            {
                // 单击提交（命中行）；先取命中项再提交（列表在提交路径会被关）
                if (e.OriginalSource is DependencyObject d && ItemsControlFromItemContainerOrChild(_list, d) is SqlCompletionItem item)
                    Commit(item);
            };
            _list.MouseEnter += (s, e) => SelectUnderMouse();
            _list.MouseMove += (s, e) => SelectUnderMouse();
            _popup.Child = new Border
            {
                Focusable = false,
                Child = _list,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Background = Brushes.White,
                BorderBrush = Brushes.Black,
                Padding = new Thickness(0, 4, 0, 4),
                // 阴影：Popup AllowsTransparency 下自绘双描边近似（免 DropShadow 命中区坑）
                Margin = new Thickness(0, 0, 4, 6),
            };
        }

        private static object ItemsControlFromItemContainerOrChild(ListBox list, DependencyObject d)
        {
            while (d != null)
            {
                var item = list.ItemContainerGenerator.ItemFromContainer(d);
                if (item != null && item != DependencyProperty.UnsetValue) return item;
                d = System.Windows.Media.VisualTreeHelper.GetParent(d);
            }
            return null;
        }

        /// <summary>显示/更新列表（anchor 为光标矩形，控件坐标）。重置选中到首个可选条目。</summary>
        public void Show(UIElement placementTarget, Rect caretRect, List<SqlCompletionItem> items, string prefix)
        {
            _all = items ?? new List<SqlCompletionItem>();
            // 片段项不算目录项（F5 审核：否则会压掉 AI ghost）；关键字/片段以外的真名才算
            HasCatalogItems = _all.Any(i => !i.IsHint
                && !string.Equals(i.Kind, "keyword", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(i.Kind, "snippet", StringComparison.OrdinalIgnoreCase));
            ApplyPrefix(prefix);
            _popup.PlacementTarget = placementTarget;
            _popup.Placement = PlacementMode.RelativePoint;
            _popup.HorizontalOffset = caretRect.X;
            _popup.VerticalOffset = caretRect.Bottom + 2;
            _popup.IsOpen = true;
        }

        /// <summary>边输边滤（同前缀幂等）。无可选条目由调用方决定关/留提示行。</summary>
        public void Refilter(string prefix)
        {
            if (string.Equals(prefix, _prefix, StringComparison.Ordinal)) return;
            ApplyPrefix(prefix);
        }

        private void ApplyPrefix(string prefix)
        {
            _prefix = prefix ?? "";
            var p = _prefix.StartsWith("[", StringComparison.Ordinal) ? _prefix.Substring(1) : "";
            // 与引擎同款匹配口径（2026-10-24：分隔符透明模糊——tpse 命中 TPS_Employee；
            // 单一实现防两处口径漂移）
            // 选中保持（2026-10-25 用户实录"弹窗闪动"）：过滤后同一条目仍在列表时保持选中，
            // 不每键重置回 0 行（列表视觉跳动=体感晃动的一部分）。按 Title 匹配——每次评估
            // 条目都是新实例（候选→展示形重建），引用比较恒 miss。
            var keep = _list.SelectedItem as SqlCompletionItem;
            string keepTitle = keep != null && !keep.IsHint ? keep.Title : null;
            _filtered = _all.Where(i => i.IsHint || string.IsNullOrEmpty(p)
                || SqlCompletionEngine.Match(i.MatchKey ?? i.Title, p)).ToList();
            _list.ItemsSource = _filtered;   // 不先置 null——空帧会让列表闪一帧空白（同实录）
            int idx = keepTitle != null ? _filtered.FindIndex(i => !i.IsHint && string.Equals(i.Title, keepTitle, StringComparison.Ordinal)) : -1;
            _list.SelectedIndex = idx >= 0 ? idx : (_filtered.Count > 0 ? 0 : -1);
            if (_filtered.Count > 0 && _list.SelectedIndex >= 0) _list.ScrollIntoView(_filtered[_list.SelectedIndex]);
        }

        /// <summary>键盘上下移动（头尾循环；调用方已判 HasSelectable）。</summary>
        public void MoveSelection(int delta)
        {
            int n = _filtered.Count;
            if (n == 0) return;
            int i = _list.SelectedIndex;
            i = (i + delta + n) % n;
            _list.SelectedIndex = i;
            _list.ScrollIntoView(_filtered[i]);
        }

        /// <summary>提交当前选中（Tab/Enter 转发）。返回 null=无可选。</summary>
        public SqlCompletionItem CommitSelected()
        {
            var item = _list.SelectedItem as SqlCompletionItem;
            if (item == null || item.IsHint) return null;
            Close();
            var h = ItemChosen;
            if (h != null) h(item);
            return item;
        }

        public void Close()
        {
            _popup.IsOpen = false;
            _all = new List<SqlCompletionItem>();
            _filtered = new List<SqlCompletionItem>();
            _list.ItemsSource = null;
        }

        private void Commit(SqlCompletionItem item)
        {
            if (item == null || item.IsHint) return;
            Close();
            var h = ItemChosen;
            if (h != null) h(item);
        }

        /// <summary>探针：当前选中条目标题（无选中/未开="(none)"——选中保持回归用）。</summary>
        internal string GuiTestSelectedTitle
        {
            get { var it = _list.SelectedItem as SqlCompletionItem; return it != null ? it.Title : "(none)"; }
        }

        /// <summary>探针：过滤后首条目标题（数据模型级——无窗测试 ListBox 容器不生成，
        /// 渲染级 GuiTestFirstRowText 只在真窗口探针用）。</summary>
        internal string GuiTestFirstItemTitle
        {
            get { return _filtered.Count > 0 ? (_filtered[0].Title ?? "") : "(empty)"; }
        }

        /// <summary>探针：键盘移动选中（宿主 Tab/Enter 转发等价路径）。</summary>
        internal void GuiTestMoveSelection(int delta) { MoveSelection(delta); }

        /// <summary>探针：首行实际渲染出的文字（布局后取 ListBoxItem 可视树里的 TextBlock 文本，
        /// 串联返回——空串=绑定失败/无行。闭环 DataTemplate 字段绑定坑）。</summary>
        internal string GuiTestFirstRowText
        {
            get
            {
                try
                {
                    _list.UpdateLayout();
                    var lbi = _list.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
                    if (lbi == null) return "";
                    var texts = new System.Text.StringBuilder();
                    CollectText(lbi, texts);
                    return texts.ToString();
                }
                catch { return ""; }
            }
        }

        private static void CollectText(DependencyObject d, System.Text.StringBuilder sb)
        {
            if (d is TextBlock tb) sb.Append(tb.Text ?? "");
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                CollectText(VisualTreeHelper.GetChild(d, i), sb);
        }

        private void SelectUnderMouse()
        {
            // 悬停即选中（宿主 @ 补全同款交互）
            try
            {
                var pos = Mouse.GetPosition(_list);
                var hit = VisualTreeHelper.HitTest(_list, pos)?.VisualHit;
                while (hit != null)
                {
                    var item = _list.ItemContainerGenerator.ItemFromContainer(hit);
                    if (item is SqlCompletionItem si && !si.IsHint)
                    {
                        _list.SelectedItem = si;
                        return;
                    }
                    hit = VisualTreeHelper.GetParent(hit);
                }
            }
            catch { }
        }

        /// <summary>主题应用（SqlPane.ApplyTheme 顺带刷）。</summary>
        public void ApplyTheme(bool dark)
        {
            var shell = (Border)_popup.Child;
            shell.Background = SqlTheme.CardBg;
            shell.BorderBrush = SqlTheme.InputBorderStrong;
            _list.Background = SqlTheme.CardBg;
            _list.Foreground = SqlTheme.TextPrimary;
            _list.BorderBrush = Brushes.Transparent;
            _list.ItemTemplate = MakeTemplate();   // 模板里的绑定色是冻结画刷，重建换色
            _list.ItemContainerStyle = MakeItemStyle();   // 行底色同为令牌刷，随主题重建
        }

        /// <summary>条目容器样式（2026-10-29 新配色）：悬停浅灰/选中实心灰+主文字——
        /// 旧版走系统高亮蓝，和浅色主题打架。行底画在容器上（模板内容全透明）。</summary>
        private static Style MakeItemStyle()
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(ListBoxItem.FocusableProperty, false));
            style.Setters.Add(new Setter(ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            style.Setters.Add(new Setter(ListBoxItem.BackgroundProperty, Brushes.Transparent));
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(ListBoxItem.BackgroundProperty, SqlTheme.ListHover));
            style.Triggers.Add(hover);
            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(ListBoxItem.BackgroundProperty, SqlTheme.ListSelected));
            sel.Setters.Add(new Setter(ListBoxItem.ForegroundProperty, SqlTheme.TextPrimary));
            style.Triggers.Add(sel);
            return style;
        }

        private DataTemplate MakeTemplate()
        {
            // 徽标色板（宿主补全列表彩色类型图标的常量值复制，不引宿主类型）
            var template = new DataTemplate(typeof(SqlCompletionItem));
            var panel = new FrameworkElementFactory(typeof(DockPanel));
            panel.SetValue(DockPanel.MarginProperty, new Thickness(10, 3, 10, 3));
            // 悬停完整提示（2026-10-24：列项全量属性——类型/可空/默认/IDENTITY/主键/表；空=自然不出）
            panel.SetValue(System.Windows.Controls.ToolTipService.ToolTipProperty, new System.Windows.Data.Binding("TooltipText"));

            var badge = new FrameworkElementFactory(typeof(TextBlock));
            badge.SetValue(TextBlock.TextProperty, new System.Windows.Data.Binding("Kind") { Converter = new KindBadgeConverter() });
            badge.SetValue(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Kind") { Converter = new KindBadgeColorConverter() });
            badge.SetValue(TextBlock.FontSizeProperty, 10.5);
            badge.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
            badge.SetValue(TextBlock.WidthProperty, 22.0);
            badge.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            badge.SetValue(DockPanel.DockProperty, Dock.Left);

            var title = new FrameworkElementFactory(typeof(TextBlock));
            title.SetValue(TextBlock.TextProperty, new System.Windows.Data.Binding("Title"));
            title.SetValue(TextBlock.FontSizeProperty, 12.5);
            title.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Consolas"));
            title.SetValue(TextBlock.ForegroundProperty, SqlTheme.TextPrimary);
            title.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            title.SetValue(DockPanel.DockProperty, Dock.Left);

            var sub = new FrameworkElementFactory(typeof(TextBlock));
            sub.SetValue(TextBlock.TextProperty, new System.Windows.Data.Binding("Subtitle"));
            sub.SetValue(TextBlock.FontSizeProperty, 10.5);
            sub.SetValue(TextBlock.ForegroundProperty, SqlTheme.TextTertiary);
            sub.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            sub.SetValue(TextBlock.MarginProperty, new Thickness(12, 0, 0, 0));
            sub.SetValue(DockPanel.DockProperty, Dock.Right);   // 视觉顺序：徽标|标题（左）……副标题（右）
            sub.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
            sub.SetValue(TextBlock.MaxWidthProperty, 200.0);   // F5 片段副标题过长不顶掉标题
            sub.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);

            panel.AppendChild(badge);
            panel.AppendChild(sub);
            panel.AppendChild(title);
            template.VisualTree = panel;
            return template;
        }

        private sealed class KindBadgeConverter : System.Windows.Data.IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                switch (value as string)
                {
                    case "table": return "表";
                    case "view": return "视";
                    case "synonym": return "同";
                    case "proc": return "过";
                    case "func": return "函";
                    case "tvf": return "函";
                    case "seq": return "序";
                    case "column": return "列";
                    case "schema": return "架";
                    case "keyword": return "键";
                    case "join": return "连";
                    case "snippet": return "片";
                    default: return "·";
                }
            }
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) { throw new NotSupportedException(); }
        }

        private sealed class KindBadgeColorConverter : System.Windows.Data.IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                bool dark = SqlTheme.IsDark;
                switch (value as string)
                {
                    case "table": return new SolidColorBrush(dark ? Color.FromRgb(0x60, 0xA5, 0xFA) : Color.FromRgb(0x1D, 0x4E, 0xD8));
                    case "view": return new SolidColorBrush(dark ? Color.FromRgb(0x4A, 0xDE, 0x80) : Color.FromRgb(0x1E, 0x6B, 0x52));
                    case "column": return new SolidColorBrush(dark ? Color.FromRgb(0x94, 0xA3, 0xB8) : Color.FromRgb(0x64, 0x72, 0x8B));
                    case "proc": return new SolidColorBrush(dark ? Color.FromRgb(0xC0, 0x84, 0xFC) : Color.FromRgb(0x7C, 0x3A, 0xED));
                    case "func":
                    case "tvf": return new SolidColorBrush(dark ? Color.FromRgb(0xF5, 0x9E, 0x0B) : Color.FromRgb(0xB4, 0x53, 0x09));
                    case "keyword": return new SolidColorBrush(dark ? Color.FromRgb(0x8A, 0x88, 0x86) : Color.FromRgb(0x8A, 0x88, 0x86));
                    case "join": return new SolidColorBrush(dark ? Color.FromRgb(0x22, 0xD3, 0xEE) : Color.FromRgb(0x0E, 0x74, 0x90));
                    case "snippet": return new SolidColorBrush(dark ? Color.FromRgb(0xF4, 0x72, 0xB6) : Color.FromRgb(0xBE, 0x18, 0x5D));
                    default: return SqlTheme.TextSecondary;
                }
            }
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) { throw new NotSupportedException(); }
        }
    }
}

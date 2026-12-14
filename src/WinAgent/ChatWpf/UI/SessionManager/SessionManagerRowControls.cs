using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;
using WinAgent.ChatWpf.UI;

namespace WinAgent.ChatWpf.UI.SessionManager
{
    // ── 会话管理窗行控件集（P2/P3）。房内范式：控件在 DataContextChanged 时自建视觉（ChatMessageView 同款），
    // 零 XAML；颜色取 SessionManagerTheme 令牌。

    /// <summary>文件分组头行：文件夹图标（折叠灰/展开蓝，兼作展开指示——用户定稿：箭头+文件图标合一为简约文件夹）+ 文件名 + 纯数字计数 + 短时间；单行省略。</summary>
    internal sealed class FileGroupHeaderControl : Border
    {
        public static readonly RoutedEvent CheckChangedEvent = EventManager.RegisterRoutedEvent(
            "CheckChanged", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(FileGroupHeaderControl));
        public static readonly RoutedEvent ContextMenuRequestedEvent = EventManager.RegisterRoutedEvent(
            "ContextMenuRequested", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(FileGroupHeaderControl));

        private readonly System.Windows.Shapes.Path _icon = new System.Windows.Shapes.Path();
        private readonly TextBlock _name = new TextBlock();
        private readonly TextBlock _count = new TextBlock();
        private readonly TextBlock _time = new TextBlock();
        private readonly Border _check = CheckBoxVisual.Create();
        private bool _selectMode;

        public FileGroupHeaderControl()
        {
            Padding = new Thickness(8, 6, 10, 6);
            Background = SessionManagerTheme.Bg;
            BorderBrush = SessionManagerTheme.RowBorder;
            BorderThickness = new Thickness(0, 0, 0, 1);
            _check.VerticalAlignment = VerticalAlignment.Center;
            _check.Margin = new Thickness(0, 0, 7, 0);
            _check.Visibility = Visibility.Collapsed;
            _check.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;   // 勾选不触发展开/折叠
                RaiseEvent(new RoutedEventArgs(CheckChangedEvent, this));
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                    // 复选框
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                    // 文件夹图标
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 文件名
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                    // 计数/时间
            // 极简"文件"图标（折角 + 细描边）：用户 2026-09-26 从 design-demos/session-file-icon 的
            // 16 个备选中选定 15 号。原来是填充式文件夹；改为线性描边后 Fill 置空、靠 Stroke 换色表示展开/折叠。
            _icon.Data = Geometry.Parse("M2.8,1.6 H9.8 L13.6,5.4 V14.4 H2.8 Z M9.8,1.6 V5.4 H13.6");
            _icon.Width = 14;
            _icon.Height = 11;
            _icon.Stretch = Stretch.Uniform;
            _icon.VerticalAlignment = VerticalAlignment.Center;
            _icon.Margin = new Thickness(2, 1, 7, 1);
            _icon.Fill = null;
            _icon.StrokeThickness = 1.1;
            _icon.StrokeStartLineCap = PenLineCap.Round;
            _icon.StrokeEndLineCap = PenLineCap.Round;
            _icon.StrokeLineJoin = PenLineJoin.Round;
            Grid.SetColumn(_check, 0);
            Grid.SetColumn(_icon, 1);
            _name.FontSize = 12.5;
            _name.FontWeight = FontWeights.SemiBold;
            _name.Foreground = SessionManagerTheme.Text1;
            _name.VerticalAlignment = VerticalAlignment.Center;
            _name.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(_name, 2);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _count.FontSize = 11;
            _count.Foreground = SessionManagerTheme.Text3;
            _time.FontSize = 11;
            _time.Foreground = SessionManagerTheme.Text3;
            _time.Margin = new Thickness(6, 0, 0, 0);
            right.Children.Add(_count);
            right.Children.Add(_time);
            Grid.SetColumn(right, 3);
            grid.Children.Add(_check);
            grid.Children.Add(_icon);
            grid.Children.Add(_name);
            grid.Children.Add(right);
            Child = grid;
            DataContextChanged += (s, e) =>
            {
                if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
                _vm = DataContext as FileGroupVm;
                if (_vm != null) _vm.PropertyChanged += OnVmChanged;
                Render(_vm);
            };
            MouseLeftButtonUp += (s, e) =>
            {
                if (DataContext is FileGroupVm g) g.IsExpanded = !g.IsExpanded;
            };
            MouseRightButtonUp += (s, e) => RaiseEvent(new RoutedEventArgs(ContextMenuRequestedEvent, this));
            Cursor = Cursors.Hand;
        }

        /// <summary>复选模式：显示组头三态复选框（勾选=级联整组）。</summary>
        public bool SelectMode
        {
            get => _selectMode;
            set { _selectMode = value; _check.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
        }

        private FileGroupVm _vm;
        private void OnVmChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(FileGroupVm.IsExpanded)
                || e.PropertyName == nameof(FileGroupVm.CheckState)) Render(_vm);
        }

        private void Render(FileGroupVm g)
        {
            if (g == null) return;
            // 展开指示折叠进图标颜色：灰=折叠 / 蓝=展开（线性图标靠描边换色，不再是填充）
            _icon.Stroke = g.IsExpanded ? SessionManagerTheme.Accent : SessionManagerTheme.Text3;
            _name.Text = g.DisplayName + (g.Disambiguator ?? "");
            _count.Text = g.CountText;
            _time.Text = g.LastText;
            CheckBoxVisual.SetState(_check, g.CheckState);
            ToolTip = g.FullPath;
        }
    }

    /// <summary>会话行：标题 + 相对时间，36px 单行省略（用户定稿：主信息不换行）。单击=选中，双击=在聊天中打开。
    /// 复选模式（2026-09-25）额外在最左显示复选框；右键=行菜单（删除）。</summary>
    internal sealed class SessionRowControl : Border
    {
        public static readonly RoutedEvent SelectedEvent = EventManager.RegisterRoutedEvent(
            "Selected", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SessionRowControl));
        public static readonly RoutedEvent OpenRequestedEvent = EventManager.RegisterRoutedEvent(
            "OpenRequested", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SessionRowControl));
        public static readonly RoutedEvent CheckChangedEvent = EventManager.RegisterRoutedEvent(
            "CheckChanged", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SessionRowControl));
        public static readonly RoutedEvent ContextMenuRequestedEvent = EventManager.RegisterRoutedEvent(
            "ContextMenuRequested", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SessionRowControl));

        private readonly TextBlock _title = new TextBlock();
        private readonly TextBlock _time = new TextBlock();
        private readonly Border _check = CheckBoxVisual.Create();
        private bool _lastSelected;
        private bool _checkedRow;
        private bool _selectMode;

        /// <summary>复选框与标题之间的间距（15px 框 + 7px 间距 = 标题相对复选框右移 22px）。</summary>
        private const double CheckToTitleGap = 7;

        public SessionRowControl()
        {
            // 左距 30 = 组头"文件图标"所在列（组头内边距8 + 复选框15 + 间隔7）。
            // 普通模式：标题就从这里开始（与组头文件名 31 对齐）；复选模式：复选框占这一列、
            // 标题随之右移一个复选框位 —— 于是复选框与文件图标对齐，且**两态缩进完全一致**（用户定稿 2026-09-26）。
            Padding = new Thickness(30, 7, 10, 7);
            MinHeight = 36;
            _check.VerticalAlignment = VerticalAlignment.Center;
            _check.Margin = new Thickness(0, 0, CheckToTitleGap, 0);
            _check.Visibility = Visibility.Collapsed;
            _check.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;   // 勾选不触发行选中
                RaiseEvent(new RoutedEventArgs(CheckChangedEvent, this));
            };
            _time.FontSize = 11;
            _time.Foreground = SessionManagerTheme.Text3;
            _time.Margin = new Thickness(8, 0, 0, 0);
            _time.VerticalAlignment = VerticalAlignment.Center;
            _title.FontSize = 12.5;
            _title.Foreground = SessionManagerTheme.Text1;
            _title.VerticalAlignment = VerticalAlignment.Center;
            _title.TextTrimming = TextTrimming.CharacterEllipsis;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_check, 0);
            Grid.SetColumn(_title, 1);
            Grid.SetColumn(_time, 2);
            grid.Children.Add(_check);
            grid.Children.Add(_title);
            grid.Children.Add(_time);
            Child = grid;

            DataContextChanged += (s, e) => Render();
            MouseLeftButtonUp += (s, e) => RaiseEvent(new RoutedEventArgs(SelectedEvent, this));
            MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount >= 2) RaiseEvent(new RoutedEventArgs(OpenRequestedEvent, this));
            };
            MouseRightButtonUp += (s, e) => RaiseEvent(new RoutedEventArgs(ContextMenuRequestedEvent, this));
        }

        public bool IsSelectedRow
        {
            get => _lastSelected;
            set { _lastSelected = value; Render(); }
        }

        /// <summary>勾选态（复选模式可视化；真值源在 SessionRowVm.IsChecked）。</summary>
        public bool IsCheckedRow
        {
            get => _checkedRow;
            set { _checkedRow = value; CheckBoxVisual.SetState(_check, value); }
        }

        /// <summary>复选模式：只是把复选框显示出来——缩进不变，故复选框落在文件图标列、标题右移一个框位。</summary>
        public bool SelectMode
        {
            get => _selectMode;
            set
            {
                _selectMode = value;
                _check.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void Render()
        {
            if (DataContext is SessionRowVm vm)
            {
                _title.Text = vm.Title;
                _time.Text = vm.TimeText;
                ToolTip = vm.Title;
            }
            Background = _lastSelected ? SessionManagerTheme.HoverBg : Brushes.Transparent;
            BorderBrush = SessionManagerTheme.RowBorder;
            BorderThickness = new Thickness(0, 0, 0, 1);
        }
    }

    /// <summary>自绘圆角复选框（复选模式用；三态：勾选/部分/未选）。与全局圆角语言一致，避免 Aero 默认方形外观。</summary>
    internal static class CheckBoxVisual
    {
        public static Border Create()
        {
            var box = new Border
            {
                Width = 15,
                Height = 15,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                BorderBrush = SessionManagerTheme.Border,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            var tick = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 2,6.4 L 4.9,9.3 L 10,3.4"),
                Stroke = Brushes.White,
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Visibility = Visibility.Collapsed
            };
            var dash = new Border
            {
                Width = 7,
                Height = 2,
                CornerRadius = new CornerRadius(1),
                Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var content = new Grid();
            content.Children.Add(tick);
            content.Children.Add(dash);
            box.Child = content;
            return box;
        }

        /// <summary>true=勾选 / false=未选 / null=部分。</summary>
        public static void SetState(Border box, bool? state)
        {
            if (box == null) return;
            bool filled = state == true || state == null;
            box.Background = filled ? SessionManagerTheme.Accent : Brushes.Transparent;
            box.BorderBrush = filled ? SessionManagerTheme.Accent : SessionManagerTheme.Border;
            if (box.Child is Grid content && content.Children.Count == 2)
            {
                ((UIElement)content.Children[0]).Visibility = state == true ? Visibility.Visible : Visibility.Collapsed;
                ((UIElement)content.Children[1]).Visibility = state == null ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    /// <summary>搜索结果行：两行制（审核 C P0-3）——首行标题+文件+时间（不换行），次行摘要单行省略。</summary>
    internal sealed class SearchHitRowControl : Border
    {
        public static readonly RoutedEvent SelectedEvent = EventManager.RegisterRoutedEvent(
            "Selected", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SearchHitRowControl));
        public static readonly RoutedEvent OpenRequestedEvent = EventManager.RegisterRoutedEvent(
            "OpenRequested", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SearchHitRowControl));

        public SearchHitRowControl()
        {
            Padding = new Thickness(10, 6, 10, 6);
            MinHeight = 44;
            var stack = new StackPanel();
            var line1 = new DockPanel();
            var meta = new StackPanel { Orientation = Orientation.Horizontal };
            var file = new TextBlock { FontSize = 10.5, Foreground = SessionManagerTheme.Accent, Margin = new Thickness(8, 0, 0, 0) };
            var time = new TextBlock { FontSize = 10.5, Foreground = SessionManagerTheme.Text3, Margin = new Thickness(8, 0, 0, 0) };
            meta.Children.Add(file);
            meta.Children.Add(time);
            DockPanel.SetDock(meta, Dock.Right);
            var title = new TextBlock { FontSize = 12.5, Foreground = SessionManagerTheme.Text1, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            line1.Children.Add(meta);
            line1.Children.Add(title);
            var snippet = new TextBlock { FontSize = 11, Foreground = SessionManagerTheme.Text2, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            stack.Children.Add(line1);
            stack.Children.Add(snippet);
            Child = stack;
            DataContextChanged += (s, e) =>
            {
                if (DataContext is SearchHitVm vm)
                {
                    title.Text = vm.Title;
                    file.Text = vm.FileName;
                    time.Text = vm.TimeText;
                    // Gmail 式命中加粗：摘要按当前搜索词分段，命中片段加粗提亮
                    snippet.Inlines.Clear();
                    var text = vm.Snippet ?? "";
                    var term = SessionManagerVm.HighlightTerm;
                    if (!string.IsNullOrEmpty(term) && !string.IsNullOrEmpty(text))
                    {
                        int idx = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                        if (idx < 0)
                        {
                            snippet.Inlines.Add(new Run(text));
                        }
                        else
                        {
                            int pos = 0;
                            while (idx >= 0 && snippet.Inlines.Count < 12)
                            {
                                if (idx > pos)
                                    snippet.Inlines.Add(new Run(text.Substring(pos, idx - pos)));
                                snippet.Inlines.Add(new Run(text.Substring(idx, term.Length))
                                {
                                    FontWeight = FontWeights.Bold,
                                    Foreground = SessionManagerTheme.Text1
                                });
                                pos = idx + term.Length;
                                idx = text.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase);
                            }
                            if (pos < text.Length)
                                snippet.Inlines.Add(new Run(text.Substring(pos)));
                        }
                    }
                    else
                    {
                        snippet.Inlines.Add(new Run(text));
                    }
                    ToolTip = vm.Title;
                }
            };
            MouseLeftButtonUp += (s, e) => RaiseEvent(new RoutedEventArgs(SelectedEvent, this));
            MouseLeftButtonDown += (s, e) => { if (e.ClickCount >= 2) RaiseEvent(new RoutedEventArgs(OpenRequestedEvent, this)); };
        }
    }

    /// <summary>
    /// 轨迹表行（P3a，dsh TrajectoryTable 复刻+用户定稿 2026-09-24 紧凑版）：30px 单行行；
    /// 布局 = [轮数列(固定52px占位)][kind 胶囊][内容…][尾注(右)]——徽标仅轮首行显示但列宽恒占位，
    /// 所有条目的胶囊+内容统一从轮数右侧开始、纵向对齐（用户定稿：所有条目信息在轮数右侧）；
    /// 全部文本单行化（换行折叠空格+CharacterEllipsis 截断，悬停 tooltip 保留多行原文）；
    /// 工具/子工具行等宽多色 Runs "名称 参数 → 结果"（错误红；subtool 缩进）；轮首行顶 2px 分隔线。
    /// </summary>
    public sealed class TraceStepRowControl : Border
    {
        public static readonly RoutedEvent SelectedEvent = EventManager.RegisterRoutedEvent(
            "Selected", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(TraceStepRowControl));

        private readonly Grid _grid = new Grid();
        private readonly Border _badge = new Border();
        private readonly TextBlock _badgeText = new TextBlock();
        private readonly Border _capsule = new Border();
        private readonly TextBlock _capsuleText = new TextBlock();
        private readonly TextBlock _meta = new TextBlock();
        private readonly TextBlock _content = new TextBlock();
        private bool _selected;

        public TraceStepRowControl()
        {
            MinHeight = 30;
            Padding = new Thickness(4, 0, 8, 0);
            BorderBrush = SessionManagerTheme.RowBorder;
            BorderThickness = new Thickness(0, 0, 0, 1);
            VerticalAlignment = VerticalAlignment.Top;

            // 列 0：轮数列——窄占位（24px，够放 3 位数），徽标仅轮首行显示，保证所有行内容统一从轮次右侧开始。
            // 原来是 52px 且显示"第 N 轮"（等宽字体 8.5px 在列内放不下，挤得发花，还白吃 13% 表宽）；
            // 用户定稿 2026-09-27：改窄列 + 只放数字，完整"第 N 轮"移到胶囊 hover 提示。
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _badge.Background = SessionManagerTheme.TurnBadgeBg;
            _badge.Padding = new Thickness(4, 1, 4, 1);
            _badge.HorizontalAlignment = HorizontalAlignment.Left;
            _badge.VerticalAlignment = VerticalAlignment.Center;
            _badgeText.FontSize = 8.5;
            _badgeText.FontFamily = ChatFonts.Code;
            _badgeText.FontWeight = FontWeights.SemiBold;
            _badgeText.Foreground = SessionManagerTheme.Text3;
            _badge.Child = _badgeText;
            Grid.SetColumn(_badge, 0);

            _capsule.CornerRadius = new CornerRadius(4);
            _capsule.Height = 19;
            _capsule.Padding = new Thickness(5, 0, 5, 0);
            _capsule.VerticalAlignment = VerticalAlignment.Center;
            _capsuleText.FontSize = 10;
            _capsuleText.FontWeight = FontWeights.SemiBold;
            _capsuleText.HorizontalAlignment = HorizontalAlignment.Center;
            _capsuleText.VerticalAlignment = VerticalAlignment.Center;
            _capsule.Child = _capsuleText;
            Grid.SetColumn(_capsule, 1);

            _content.VerticalAlignment = VerticalAlignment.Center;
            _content.TextTrimming = TextTrimming.CharacterEllipsis;
            _content.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(_content, 2);

            _meta.FontSize = 10.5;
            _meta.Foreground = SessionManagerTheme.Text3;
            _meta.Margin = new Thickness(10, 0, 0, 0);
            _meta.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_meta, 3);

            _grid.Children.Add(_badge);
            _grid.Children.Add(_capsule);
            _grid.Children.Add(_content);
            _grid.Children.Add(_meta);
            Child = _grid;
            DataContextChanged += (s, e) => Render();
            MouseLeftButtonUp += (s, e) => RaiseEvent(new RoutedEventArgs(SelectedEvent, this));
        }

        public bool IsSelectedRow
        {
            get => _selected;
            set { _selected = value; Render(); }
        }

        // GuiTest 换肤断言口：Init 会替换 Brush 实例，构造期捕获的旧实例不重生成不会自愈
        internal Border GuiTestBadge => _badge;
        internal Border GuiTestCapsule => _capsule;

        private void Render()
        {
            if (!(DataContext is TraceStepRowVm vm)) return;
            var m = vm.Model;
            _badge.Visibility = vm.TurnNumber != null ? Visibility.Visible : Visibility.Collapsed;
            _badgeText.Text = vm.TurnNumber ?? "";
            _badge.ToolTip = vm.TurnBadge;   // 窄列只放数字，完整"第 N 轮"给 hover
            _capsule.Background = SessionManagerTheme.KindBg(m.Kind);
            _capsuleText.Text = vm.KindLabel;
            _capsuleText.Foreground = SessionManagerTheme.KindFg(m.Kind);
            _meta.Text = vm.MetaText ?? "";
            _meta.Visibility = string.IsNullOrEmpty(vm.MetaText) ? Visibility.Collapsed : Visibility.Visible;
            BorderThickness = m.TurnStart
                ? new Thickness(0, 2, 0, 1)
                : new Thickness(0, 0, 0, 1);

            _content.Margin = new Thickness((m.Kind == TraceStepKind.Subtool ? 16 : 0) + 6, 0, 0, 0);
            string name = TraceStepRowVm.OneLine(m.Text) ?? "";
            string args = TraceStepRowVm.OneLine(m.Args);
            string result = TraceStepRowVm.OneLine(m.Result);
            _content.Inlines.Clear();
            if (vm.IsToolRow)
            {
                _content.FontFamily = ChatFonts.Code;
                _content.FontSize = 12;
                _content.Inlines.Add(new Run(name) { Foreground = SessionManagerTheme.Text1 });
                if (!string.IsNullOrEmpty(args))
                    _content.Inlines.Add(new Run(" " + args) { Foreground = SessionManagerTheme.Text3 });
                if (!string.IsNullOrEmpty(result))
                {
                    _content.Inlines.Add(new Run(" → ") { Foreground = SessionManagerTheme.Text3 });
                    _content.Inlines.Add(new Run(result)
                    {
                        Foreground = m.IsError ? SessionManagerTheme.Error : SessionManagerTheme.Text2
                    });
                }
                // tooltip 保留多行原文（行内只显示单行省略）
                ToolTip = (m.Text ?? "") + " " + (m.Args ?? "")
                    + (string.IsNullOrEmpty(m.Result) ? "" : " → " + m.Result);
            }
            else
            {
                _content.FontFamily = ChatFonts.Body;
                _content.FontSize = 12.5;
                _content.Inlines.Add(new Run(vm.DisplayText) { Foreground = SessionManagerTheme.Text1 });
                ToolTip = m.Kind == TraceStepKind.Message && string.IsNullOrEmpty(m.Text) ? m.ThinkingText : m.Text;
            }
            Background = _selected ? SessionManagerTheme.HoverBg : Brushes.Transparent;
        }
    }

    /// <summary>步骤详情面板（P3b）：选中步骤的全文分区（标签 + 内容；参数/结果等宽；错误红；可换行）。</summary>
    public sealed class StepDetailControl : StackPanel
    {
        public StepDetailControl()
        {
            DataContextChanged += (s, e) => Render();
        }

        private void Render()
        {
            Children.Clear();
            var vm = DataContext as TraceStepRowVm;
            if (vm == null)
            {
                Children.Add(new TextBlock
                {
                    Text = SessionManagerText.T("detail.pick"),
                    FontSize = 12,
                    Foreground = SessionManagerTheme.Text3,
                    Margin = new Thickness(14, 16, 14, 0)
                });
                return;
            }
            var m = vm.Model;

            // 头部：kind 胶囊（左）+ 轮次/时间/状态（同一行右端）。
            // 用户定稿 2026-09-27：元信息从胶囊下一行挪到胶囊右侧（与窗口头部窄带同一套摆法）。
            var capsule = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = SessionManagerTheme.KindBg(m.Kind),
                Padding = new Thickness(6, 2, 6, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            capsule.Child = new TextBlock
            {
                Text = vm.KindLabel,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = SessionManagerTheme.KindFg(m.Kind)
            };
            var metaLine = new TextBlock
            {
                Text = DetailMetaLine(vm),
                FontSize = 11,
                Foreground = SessionManagerTheme.Text3,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(12, 0, 0, 0)
            };
            var head = new Grid { Margin = new Thickness(14, 12, 14, 8) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                      // 胶囊
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 元信息（右对齐）
            Grid.SetColumn(capsule, 0);
            Grid.SetColumn(metaLine, 1);
            head.Children.Add(capsule);
            head.Children.Add(metaLine);
            Children.Add(head);
            Children.Add(new Border
            {
                Height = 1,
                Background = SessionManagerTheme.RowBorder,
                Margin = new Thickness(10, 0, 10, 0)
            });

            foreach (var section in BuildSections(vm))
                AddSection(section);
        }

        private static string DetailMetaLine(TraceStepRowVm vm)
        {
            var m = vm.Model;
            var parts = new List<string>();
            parts.Add(m.TurnIndex > 0 ? SessionManagerText.F("trace.turn", m.TurnIndex) : SessionManagerText.T("trace.head"));
            if (m.CreatedAt.HasValue) parts.Add(m.CreatedAt.Value.ToString("yyyy-MM-dd HH:mm:ss"));
            if (m.DurationMs.HasValue) parts.Add(ConversationTraceBuilder.FmtDurationMs(m.DurationMs.Value));
            parts.Add(m.IsError ? SessionManagerText.T("trace.fail") : SessionManagerText.T("trace.ok"));
            return string.Join(" · ", parts);
        }

        private static IEnumerable<StepSectionVm> BuildSections(TraceStepRowVm vm)
        {
            var m = vm.Model;
            switch (m.Kind)
            {
                case TraceStepKind.User:
                    yield return new StepSectionVm { Label = SessionManagerText.T("sec.user"), Content = m.FullText ?? m.Text };
                    break;
                case TraceStepKind.Message:
                    if (!string.IsNullOrEmpty(m.FullThinking ?? m.ThinkingText))
                        yield return new StepSectionVm { Label = SessionManagerText.T("sec.thinking"), Content = m.FullThinking ?? m.ThinkingText };
                    if (!string.IsNullOrEmpty(m.FullText ?? m.Text))
                        yield return new StepSectionVm { Label = SessionManagerText.T("sec.answer"), Content = m.FullText ?? m.Text };
                    break;
                case TraceStepKind.Tool:
                case TraceStepKind.Subtool:
                    yield return new StepSectionVm { Label = SessionManagerText.T("sec.tool"), Content = m.Text, Mono = true };
                    if (!string.IsNullOrEmpty(m.FullArgs ?? m.Args))
                        yield return new StepSectionVm { Label = SessionManagerText.T("sec.args"), Content = m.FullArgs ?? m.Args, Mono = true };
                    if (!string.IsNullOrEmpty(m.FullResult ?? m.Result))
                        yield return new StepSectionVm
                        {
                            Label = m.IsError ? SessionManagerText.T("sec.resultFail") : SessionManagerText.T("sec.result"),
                            Content = m.FullResult ?? m.Result,
                            Mono = true,
                            Error = m.IsError
                        };
                    break;
                default:
                    yield return new StepSectionVm { Label = SessionManagerText.T("sec.content"), Content = m.FullText ?? m.Text };
                    break;
            }
        }

        private void AddSection(StepSectionVm section)
        {
            var labelBrush = section.Error ? SessionManagerTheme.Error : SessionManagerTheme.Accent;
            Children.Add(new TextBlock
            {
                Text = "【" + section.Label + "】",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = labelBrush,
                Margin = new Thickness(14, 10, 14, 3)
            });
            // 正文用只读 TextBox（用户定稿 2026-09-24：详情文字可选中复制）——
            // WPF TextBlock 不支持选择；只读 TextBox 原生选中+Ctrl+C+右键复制菜单。
            var body = new TextBox
            {
                Text = string.IsNullOrEmpty(section.Content) ? SessionManagerText.T("detail.empty") : section.Content,
                IsReadOnly = true,
                IsReadOnlyCaretVisible = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                Margin = new Thickness(14, 0, 14, 4),
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                FontSize = section.Mono ? 11.5 : 12.5,
                FontFamily = section.Mono ? ChatFonts.Code : ChatFonts.Body,
                Foreground = section.Error ? SessionManagerTheme.Error : SessionManagerTheme.Text1
            };
            Children.Add(body);
        }
    }
}

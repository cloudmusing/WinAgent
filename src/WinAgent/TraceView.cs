using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using WinAgent.ChatWpf.UI;
using WinAgent.ChatWpf.UI.SessionManager;
using WinAgent.Core.Services;

namespace WinAgent
{
    /// <summary>
    /// 轨迹视图（复刻会话管理窗"轨迹"页签的结构与控件）：
    /// 左=步骤列表（TraceStepRowControl：轮次徽标/类型胶囊/内容/元信息，原版控件），
    /// 右=步骤详情（StepDetailControl：用户输入/思考/回答/参数/结果，原版控件）。
    /// 双数据源：历史回填（ConversationTraceBuilder.Steps）+ 运行时实时追加。
    /// </summary>
    public sealed class TraceView : UserControl
    {
        private readonly ObservableCollection<TraceStepRowVm> _rows = new ObservableCollection<TraceStepRowVm>();
        private readonly ListBox _stepList;
        private ListBox _detailList;
        private readonly TextBlock _emptyHint = new TextBlock();
        private Border _rightBorder;
        private int _liveTurn;

        public TraceView()
        {
            // 令牌/文案就地初始化——必须先于任何 SessionManagerTheme.* 取值
            // （Brush 是 Init 才赋值的静态属性，不 Init 全是 null：分隔线不可见也不可命中，2026-09-29 实证）
            // 语言跟宿主走（原为硬编码 "zh-CN"：选英文时轨迹面板不会跟着变）。
            SessionManagerText.Init(WinAgent.Services.Lang.CurrentCulture);
            SessionManagerTheme.Init(false);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Pixel) });   // 拖动区（透明，视觉线在右栏左边框）
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(560, GridUnitType.Pixel), MinWidth = 280 });

            // 左：步骤列表（原版模板：轮次徽标 + 类型胶囊 + 内容 + 右侧元信息）
            _stepList = new ListBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontSize = 12
            };
            VirtualizingStackPanel.SetIsVirtualizing(_stepList, true);
            ScrollViewer.SetHorizontalScrollBarVisibility(_stepList, ScrollBarVisibility.Disabled);
            ChatHostControl.InstallSubtleScrollBarStyle(_stepList, SessionManagerTheme.Bg);
            _stepList.ItemTemplate = MakeRowTemplate();
            _stepList.AddHandler(TraceStepRowControl.SelectedEvent, new RoutedEventHandler(OnStepSelected));
            _stepList.SelectionChanged += (s, e) =>
            {
                if (_suppressSelect) return;   // 修复 2026-10-01：该守卫此前只写不读——行控件点击设 SelectedItem
                if (_stepList.SelectedItem is TraceStepRowVm vm)   // 会同步触发 SelectionChanged，与
                    JumpTo(vm);                                     // OnStepSelected 的 JumpTo 叠成双跳转×双全量布局
            };
            grid.Children.Add(_stepList);

            // 中|右 拖动区：透明（可命中），1px 视觉线由右栏左边框承担
            var splitter = new GridSplitter
            {
                Width = 6,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ShowsPreview = false
            };
            Grid.SetColumn(splitter, 1);
            grid.Children.Add(splitter);

            // 右：全量轨迹文档——每个步骤一块（头部 + 紧凑详情分节），
            // 点击中栏摘要行 → 滚动定位到对应块（HTML 页内跳转语义）。
            // 2026-10-01 改虚拟化：此前外层 ScrollViewer 包非虚拟化 ItemsControl（无限可用高度
            // → 全部容器生成），数百步骤 × 数万字符全文 TextBox 一次性材料化，且每次点击
            // UpdateLayout 都是整栏 measure/arrange（点摘要卡一下的直接根因）。只布局视口内
            // 的几个面板需要 VSP 真正接管 IScrollInfo——**ScrollViewer 必须在控件模板内部**
            // （ListBox 默认模板即是；纯 ItemsControl 默认模板只有 Border+ItemsPresenter，
            // 外挂 ScrollViewer 时 VSP 拿不到 scroll owner、虚拟化静默失效——2026-10-04
            // 用户实测"点摘要不联动"的直接根因：右栏曾用纯 ItemsControl，模板里根本没有
            // ScrollViewer，JumpTo 找宿主得到 null 直接 return，右栏同时也不可滚动）。
            // 滚动单位用 Pixel 而非默认 Item：条目单位下整块高度视为 1，8000 字符封顶的
            // 超高块底部永远滚不到（offset 被钳到条目边界），滚轮也是一次 3 块。
            _detailList = new ListBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                ItemsSource = _rows,
                ItemTemplate = MakeDetailBlockTemplate(),
                Margin = new Thickness(10, 8, 10, 16)
            };
            VirtualizingStackPanel.SetIsVirtualizing(_detailList, true);
            VirtualizingStackPanel.SetVirtualizationMode(_detailList, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(_detailList, ScrollUnit.Pixel);
            ScrollViewer.SetHorizontalScrollBarVisibility(_detailList, ScrollBarVisibility.Disabled);
            _detailList.ItemsPanel = new ItemsPanelTemplate(
                new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            // ListBoxItem 去壳：默认模板自带内边距/悬停/选中底色——右栏是只读文档，
            // 不应有点选高亮（平模板 = 裸 ContentPresenter，观感与原 ItemsControl 一致）。
            var flatPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
            var flatItem = new Style(typeof(ListBoxItem));
            flatItem.Setters.Add(new Setter(ListBoxItem.FocusableProperty, false));
            flatItem.Setters.Add(new Setter(ListBoxItem.PaddingProperty, new Thickness(0)));
            flatItem.Setters.Add(new Setter(ListBoxItem.MarginProperty, new Thickness(0)));
            flatItem.Setters.Add(new Setter(ListBoxItem.BackgroundProperty, Brushes.Transparent));
            flatItem.Setters.Add(new Setter(ListBoxItem.BorderThicknessProperty, new Thickness(0)));
            flatItem.Setters.Add(new Setter(ListBoxItem.HorizontalContentAlignmentProperty,
                HorizontalAlignment.Stretch));
            flatItem.Setters.Add(new Setter(ListBoxItem.TemplateProperty,
                new ControlTemplate(typeof(ListBoxItem)) { VisualTree = flatPresenter }));
            _detailList.ItemContainerStyle = flatItem;
            ChatHostControl.InstallSubtleScrollBarStyle(_detailList, SessionManagerTheme.Bg);
            _rightBorder = new Border
            {
                Child = _detailList,
                // 2026-10-08 用户反馈：摘要列|详情列加 1px 竖分隔线（此前"靠底色分隔"）——
                // 拖动区 6px 透明带仍在该线左侧；刷子随主题换（RefreshTheme 重刷）
                BorderThickness = new Thickness(1, 0, 0, 0),
                BorderBrush = SessionManagerTheme.Border
            };
            Grid.SetColumn(_rightBorder, 2);
            grid.Children.Add(_rightBorder);

            _emptyHint.Text = SessionManagerText.T("trace.pick");
            _emptyHint.FontSize = 12.5;
            _emptyHint.Foreground = SessionManagerTheme.Text3;
            _emptyHint.Margin = new Thickness(16, 18, 16, 0);
            _emptyHint.VerticalAlignment = VerticalAlignment.Top;
            grid.Children.Add(_emptyHint);

            _stepList.ItemsSource = _rows;
            _rows.CollectionChanged += (s, e) => UpdateEmptyHint();
            Content = grid;

            // 窗体缩放时保持 步骤栏|详情栏 宽度比例（拖动分隔线后的新比例同样保留）
            grid.SizeChanged += (s, e) => GridProportions.NormalizeColumnStars(grid, 0, 2);
        }

        private static DataTemplate MakeRowTemplate()
        {
            var factory = new FrameworkElementFactory(typeof(TraceStepRowControl));
            factory.SetBinding(FrameworkElement.DataContextProperty, new Binding("."));
            return new DataTemplate { VisualTree = factory };
        }

        private void UpdateEmptyHint()
        {
            var has = _rows.Count > 0;
            _stepList.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            _emptyHint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnStepSelected(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is TraceStepRowControl row && row.DataContext is TraceStepRowVm vm)
            {
                _suppressSelect = true;
                _stepList.SelectedItem = vm;
                _suppressSelect = false;
                JumpTo(vm);
            }
        }

        private bool _suppressSelect;

        /// <summary>详情块模板：自绘紧凑详情（头部一行 + 分节），分节语义镜像原版 StepDetailControl。</summary>
        private static DataTemplate MakeDetailBlockTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.PaddingProperty, new Thickness(2, 2, 2, 4));
            border.SetValue(Border.MarginProperty, new Thickness(0, 0, 0, 4));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            border.SetValue(Border.BorderBrushProperty, SessionManagerTheme.RowBorder);
            border.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));

            var detail = new FrameworkElementFactory(typeof(CompactDetailPanel));
            detail.SetBinding(FrameworkElement.DataContextProperty, new System.Windows.Data.Binding("."));
            border.AppendChild(detail);
            return new DataTemplate { VisualTree = border };
        }

        /// <summary>
        /// 紧凑步骤详情（本工程自有实现，不动 源工程）：头部（类型胶囊+元信息，一行）
        /// + 分节（【用户输入】/【思考】/【回答】/【工具】/【参数】/【结果】，规则镜像 WinAgent
        /// StepDetailControl.BuildSections），边距按全量流式文档收紧。
        /// </summary>
        /// <summary>「查看本轮改动」入口（P0）：User 轮首步骤详情头部显示；MainWindow 接线
        /// （闭包提供 convId），回调内自行用 CheckpointStore.FindTurn 定位 manifest。
        /// static：CompactDetailPanel 经 DataTemplate 工厂实例化拿不到外部实例引用
        /// （SubToolSetFactory 同模式）。</summary>
        internal static Action<WinAgent.Core.Services.TraceStep> OpenTurnDiffRequested;

        private sealed class CompactDetailPanel : StackPanel
        {
            public CompactDetailPanel()
            {
                DataContextChanged += (s, e) => Render();
            }

            private void Render()
            {
                Children.Clear();
                if (!(DataContext is TraceStepRowVm vm)) return;
                var m = vm.Model;

                // 头部一行：类型胶囊（左）+ 元信息（右）
                var capsule = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Background = SessionManagerTheme.KindBg(m.Kind),
                    Padding = new Thickness(6, 1, 6, 1),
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
                    Text = MetaLine(vm),
                    FontSize = 10.5,
                    Foreground = SessionManagerTheme.Text3,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                var head = new Grid { Margin = new Thickness(4, 2, 4, 2) };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(capsule, 0);
                Grid.SetColumn(metaLine, 1);
                head.Children.Add(capsule);
                head.Children.Add(metaLine);
                if (m.Kind == TraceStepKind.User && OpenTurnDiffRequested != null)
                {
                    var diffLink = new TextBlock
                    {
                        Text = "查看本轮改动 ▸",
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = SessionManagerTheme.Accent,
                        Cursor = System.Windows.Input.Cursors.Hand,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 0, 0),
                        ToolTip = "查看/回滚本轮文件改动（checkpoint 快照）",
                    };
                    diffLink.MouseLeftButtonUp += (s2, e2) => OpenTurnDiffRequested(m);
                    Grid.SetColumn(diffLink, 2);
                    head.Children.Add(diffLink);
                }
                Children.Add(head);

                foreach (var sec in BuildSections(m))
                    AddSection(sec.label, sec.content, sec.mono, sec.error);
            }

            private static string MetaLine(TraceStepRowVm vm)
            {
                var m = vm.Model;
                var parts = new System.Collections.Generic.List<string>();
                parts.Add(m.TurnIndex > 0 ? SessionManagerText.F("trace.turn", m.TurnIndex) : SessionManagerText.T("trace.head"));
                if (m.CreatedAt.HasValue) parts.Add(m.CreatedAt.Value.ToString("HH:mm:ss"));
                if (m.DurationMs.HasValue) parts.Add(ConversationTraceBuilder.FmtDurationMs(m.DurationMs.Value));
                parts.Add(m.IsError ? SessionManagerText.T("trace.fail") : SessionManagerText.T("trace.ok"));
                return string.Join(" · ", parts);
            }

            private static System.Collections.Generic.List<(string label, string content, bool mono, bool error)> BuildSections(
                WinAgent.Core.Services.TraceStep m)
            {
                var list = new System.Collections.Generic.List<(string, string, bool, bool)>();
                switch (m.Kind)
                {
                    case TraceStepKind.User:
                        list.Add((SessionManagerText.T("sec.user"), m.FullText ?? m.Text, false, false));
                        break;
                    case TraceStepKind.Message:
                        if (!string.IsNullOrEmpty(m.FullThinking ?? m.ThinkingText))
                            list.Add((SessionManagerText.T("sec.thinking"), m.FullThinking ?? m.ThinkingText, false, false));
                        if (!string.IsNullOrEmpty(m.FullText ?? m.Text))
                            list.Add((SessionManagerText.T("sec.answer"), m.FullText ?? m.Text, false, false));
                        break;
                    case TraceStepKind.Tool:
                    case TraceStepKind.Subtool:
                        list.Add((SessionManagerText.T("sec.tool"), m.Text, true, false));
                        if (!string.IsNullOrEmpty(m.FullArgs ?? m.Args))
                            list.Add((SessionManagerText.T("sec.args"), m.FullArgs ?? m.Args, true, false));
                        if (!string.IsNullOrEmpty(m.FullResult ?? m.Result))
                            list.Add((
                                m.IsError ? SessionManagerText.T("sec.resultFail") : SessionManagerText.T("sec.result"),
                                m.FullResult ?? m.Result, true, m.IsError));
                        break;
                    default:
                        list.Add((SessionManagerText.T("sec.content"), m.FullText ?? m.Text, false, false));
                        break;
                }
                return list;
            }

            // 单节展示上限：右栏已虚拟化，但单个 100K 字符字段全文排版仍是几十 ms 级 +
            // 数 MB 文本对象常驻；截到 8K + 展开按钮兜底（实时侧 TruncateFull 32K、
            // 历史侧 100K 是数据层上限，这里是展示层第二道闸）。
            private const int SectionShowCap = 8000;

            private void AddSection(string label, string content, bool mono, bool error)
            {
                Children.Add(new TextBlock
                {
                    Text = "【" + label + "】",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = error ? SessionManagerTheme.Error : SessionManagerTheme.Accent,
                    Margin = new Thickness(4, 4, 4, 1)
                });
                string body = string.IsNullOrEmpty(content) ? SessionManagerText.T("detail.empty") : content;
                if (body.Length > SectionShowCap)
                {
                    var tb = MakeSectionTextBox(
                        body.Substring(0, SectionShowCap) + $"\n…[已截断，原文共 {body.Length:N0} 字符]", mono, error);
                    Children.Add(tb);
                    string full = body;
                    var expander = new TextBlock
                    {
                        Text = "展开全文 ▸",
                        FontSize = 11,
                        Foreground = SessionManagerTheme.Accent,
                        Cursor = System.Windows.Input.Cursors.Hand,
                        Margin = new Thickness(4, 0, 4, 4)
                    };
                    expander.MouseLeftButtonUp += (s, e) =>
                    {
                        tb.Text = full;
                        expander.Visibility = Visibility.Collapsed;
                    };
                    Children.Add(expander);
                    return;
                }
                Children.Add(MakeSectionTextBox(body, mono, error));
            }

            private static TextBox MakeSectionTextBox(string text, bool mono, bool error)
            {
                return new TextBox
                {
                    Text = text,
                    IsReadOnly = true,
                    IsReadOnlyCaretVisible = true,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Padding = new Thickness(0),
                    Margin = new Thickness(4, 0, 4, 2),
                    TextWrapping = TextWrapping.Wrap,
                    AcceptsReturn = true,
                    FontSize = mono ? 11 : 12,
                    FontFamily = mono ? new FontFamily("Consolas") : new FontFamily("Microsoft YaHei"),
                    Foreground = error ? SessionManagerTheme.Error : SessionManagerTheme.Text1
                };
            }
        }

        /// <summary>页内跳转：右栏滚动定位到该步骤的详情块，短暂高亮。
        /// ScrollIntoView（VSP.BringIndexIntoView 官方路径）粗定位 + 延迟一拍的精化循环
        /// （对虚拟化列表容器生成是异步的，同拍 ContainerFromItem 取不到，2026-10-04
        /// guitest 实证）。坐标系关键：TranslatePoint(→VSP) 是**视口相对**坐标（VSP 以
        /// childY−offset 的 ArrangeRect 实现滚动），内容绝对位 = 视口相对 y + 当前 offset；
        /// 每轮滚动后重读视口相对 y 自校正——Pixel 单位下 extent 是估算值、钳制会随
        /// 实例化增长，真读数反馈 2-3 轮内精确收敛（探针实证），每轮只布局视口内几个块。</summary>
        private void JumpTo(TraceStepRowVm vm)
        {
            try
            {
                if (!IsVisible) return;   // 轨迹页隐藏期（回填触发选中）：未排列，跳过本次
                var sv = FindDetailScrollViewer();
                if (sv == null) return;
                var panel = FindItemsPanel();
                if (panel == null) return;
                _lastJumpError = null;
                _detailList.ScrollIntoView(vm);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        _detailList.UpdateLayout();   // 促生成：BringIndexIntoView 的容器在这拍就绪
                        var container = _detailList.ItemContainerGenerator.ContainerFromItem(vm) as FrameworkElement;
                        if (container == null) return;   // 仍未生成（异常态）：本次只保证滚入视野
                        double yContent = container.TranslatePoint(new System.Windows.Point(0, 0), panel).Y + sv.VerticalOffset;
                        double lastOff = -1, lastExt = -1;
                        int stalled = 0;
                        _lastJumpSteps = 0;
                        for (int step = 0; step < 16; step++)
                        {
                            _lastJumpSteps = step;
                            sv.ScrollToVerticalOffset(Math.Max(0, Math.Min(yContent, sv.ScrollableHeight)));
                            _detailList.UpdateLayout();
                            container = _detailList.ItemContainerGenerator.ContainerFromItem(vm) as FrameworkElement;
                            double yv = container == null
                                ? double.NaN
                                : container.TranslatePoint(new System.Windows.Point(0, 0), panel).Y;
                            if (!double.IsNaN(yv) && Math.Abs(yv) <= 2)
                            {
                                FlashHighlight(container);   // 顶部对齐到位
                                return;
                            }
                            if (!double.IsNaN(yv)) yContent += yv;   // 真读数自校正
                            // 无进展耐心 3 拍：extent 估算增长可能滞后一两个布局拍
                            if (Math.Abs(sv.VerticalOffset - lastOff) < 0.5
                                && Math.Abs(sv.ExtentHeight - lastExt) < 0.5)
                            {
                                if (++stalled >= 3) return;
                            }
                            else stalled = 0;
                            lastOff = sv.VerticalOffset;
                            lastExt = sv.ExtentHeight;
                        }
                    }
                    catch (Exception ex) { _lastJumpError = ex.GetType().Name + ": " + ex.Message; }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
            catch (Exception ex) { _lastJumpError = ex.GetType().Name + ": " + ex.Message; }
        }

        private ScrollViewer _detailScrollViewer;
        private VirtualizingStackPanel _itemsPanel;
        private int _lastJumpSteps;   // GuiTest 诊断：JumpTo 步进轮数
        private string _lastJumpError;   // GuiTest 诊断：JumpTo 异常（空=无）

        /// <summary>右栏 ListBox 模板内的 ScrollViewer（模板应用后才有；缓存）。</summary>
        private ScrollViewer FindDetailScrollViewer()
        {
            if (_detailScrollViewer != null) return _detailScrollViewer;
            _detailScrollViewer = FindVisualDescendant<ScrollViewer>(_detailList);
            return _detailScrollViewer;
        }

        /// <summary>右栏 ItemsPanel 的 VSP 实例（块坐标换算基准；缓存）。</summary>
        private VirtualizingStackPanel FindItemsPanel()
        {
            if (_itemsPanel != null) return _itemsPanel;
            _itemsPanel = FindVisualDescendant<VirtualizingStackPanel>(_detailList);
            return _itemsPanel;
        }

        private static T FindVisualDescendant<T>(System.Windows.Media.Visual root) where T : class
        {
            if (root == null) return null;
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                if (!(System.Windows.Media.VisualTreeHelper.GetChild(root, i) is System.Windows.Media.Visual child)) continue;
                if (child is T typed) return typed;
                var hit = FindVisualDescendant<T>(child);
                if (hit != null) return hit;
            }
            return null;
        }

        private System.Windows.Threading.DispatcherTimer _flashTimer;

        private void FlashHighlight(FrameworkElement container)
        {
            // 容器是去壳 ListBoxItem（平模板）→ ContentPresenter → 数据模板根 Border
            if (System.Windows.Media.VisualTreeHelper.GetChildrenCount(container) == 0) return;
            if (!(System.Windows.Media.VisualTreeHelper.GetChild(container, 0) is System.Windows.Controls.ContentPresenter cp)) return;
            if (System.Windows.Media.VisualTreeHelper.GetChildrenCount(cp) == 0) return;
            if (!(System.Windows.Media.VisualTreeHelper.GetChild(cp, 0) is Border block)) return;
            block.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x33, 0x53, 0x9A, 0xF0));
            _flashTimer?.Stop();
            _flashTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _flashTimer.Tick += (s, e) =>
            {
                _flashTimer.Stop();
                block.Background = Brushes.Transparent;
            };
            _flashTimer.Start();
        }

        // ── 历史回填 ──

        public void LoadSteps(System.Collections.Generic.IEnumerable<TraceStep> steps)
        {
            _rows.Clear();
            _liveTurn = 0;
            _lastTool = null;
            _liveMsg = null;
            _subPending.Clear();
            foreach (var s in ReorderThinkingBeforeTools(steps))
            {
                if (s.TurnStart) _liveTurn = s.TurnIndex;
                _rows.Add(new TraceStepRowVm(s));
            }
            if (_rows.Count > 0) _stepList.SelectedIndex = 0;
            ScrollTo(_rows.Count - 1);
        }

        /// <summary>回填序纠正：源工程 生成器把"无 text 块消息"的思考行补发在消息末尾
        /// （tool 行之后），与真实时间序（思考→工具调用）相反——真实会话里两者夹着命令执行。
        /// 此处把纯思考行移回同消息（同轮次+同时间戳）连续工具行之前；生成器在 WinAgent 侧，不动。</summary>
        private static System.Collections.Generic.List<TraceStep> ReorderThinkingBeforeTools(
            System.Collections.Generic.IEnumerable<TraceStep> steps)
        {
            var list = new System.Collections.Generic.List<TraceStep>(steps);
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                bool thinkOnly = m.Kind == TraceStepKind.Message
                                 && string.IsNullOrEmpty(m.Text)
                                 && !string.IsNullOrEmpty(m.ThinkingText);
                if (!thinkOnly) continue;
                int j = i - 1, first = i;
                while (j >= 0
                       && list[j].Kind == TraceStepKind.Tool
                       && list[j].TurnIndex == m.TurnIndex
                       && (list[j].CreatedAt ?? DateTime.MinValue) == (m.CreatedAt ?? DateTime.MinValue))
                {
                    first = j;
                    j--;
                }
                if (first == i) continue;
                list.RemoveAt(i);
                list.Insert(first, m);
            }
            return list;
        }

        public void ClearAll()
        {
            _rows.Clear();
            _liveTurn = 0;
            _lastTool = null;
            _liveMsg = null;
            _subPending.Clear();
        }

        public int Count => _rows.Count;

        /// <summary>--snap(trace) 消费：选中最后一步走真实 SelectionChanged → JumpTo 路径。</summary>
        internal void GuiTestSelectLast()
        {
            if (_rows.Count == 0) return;
            var last = _rows[_rows.Count - 1];
            _stepList.SelectedItem = last;
            _stepList.ScrollIntoView(last);
        }

        /// <summary>GuiTest：轨迹摘要→详情联动探针（2026-10-04 修复固化）。合成异构高度的
        /// 步骤流（含多个近 8000 字符封顶的超高块），选中后段工具行走真实 OnStepSelected
        /// 同款路径，断言右栏定位收敛（块内容绝对坐标与视口偏移差 ≤2px 即联动有效）。</summary>
        internal string GuiTestTraceJumpProbe()
        {
            ClearAll();
            BeginTurn("探针输入：验证摘要→详情联动");
            Thinking(new string('思', 400));
            AssistantMessage("探针回答");
            for (int i = 0; i < 18; i++)
            {
                ToolStart("read_file", "{\"path\":\"p" + i + ".cs\",\"hint\":\"" + new string('a', 120 + i * 10) + "\"}");
                ToolDone(new string('r', i % 3 == 0 ? 7500 : 300), false, 12);
                if (i % 4 == 0) Thinking(new string('考', 200));
            }
            Note("探针备注", "detail", false);
            UpdateLayout();   // 列表模板/首屏布局就绪
            var sv = FindDetailScrollViewer();
            if (sv == null) { ClearAll(); return "fail no-scrollviewer"; }
            var panel = FindItemsPanel();
            if (panel == null) { ClearAll(); return "fail no-items-panel"; }
            var target = _rows[_rows.Count - 3];
            _suppressSelect = true;
            _stepList.SelectedItem = target;
            _suppressSelect = false;
            JumpTo(target);
            // JumpTo 主体是 Loaded 优先级的延迟一拍：用更低优先级的空调度等它落地再测量
            Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.Background);
            var container = _detailList.ItemContainerGenerator.ContainerFromItem(target) as FrameworkElement;
            int rows = _rows.Count;
            if (container == null)
            {
                ClearAll();
                return "fail no-container rows=" + rows + " offset=" + sv.VerticalOffset.ToString("0.#")
                    + " extent=" + sv.ExtentHeight.ToString("0.#");
            }
            // 断言口径：目标块顶部落在视口上部（≤2px=精确顶齐；末尾块受 extent 估算钳制时
            // 允许低至视口 60%——联动有效性看"点击后目标块可见"，探针数据实证钳制幅度）
            double yv = container.TranslatePoint(new System.Windows.Point(0, 0), panel).Y;
            bool pass = yv >= -2 && yv <= sv.ViewportHeight * 0.6;
            double err = Math.Abs(yv);
            string r = (pass ? "ok " : "fail ") + "rows=" + rows
                + " errPx=" + err.ToString("0.#") + " offset=" + sv.VerticalOffset.ToString("0.#")
                + " vp=" + sv.ViewportHeight.ToString("0.#") + " ext=" + sv.ExtentHeight.ToString("0.#")
                + " listH=" + _detailList.ActualHeight.ToString("0.#") + " vis=" + IsVisible
                + " steps=" + _lastJumpSteps + " err2=" + (_lastJumpError ?? "-");
            ClearAll();
            return r;
        }

        /// <summary>GuiTest：轨迹换肤探针（2026-10-04 修复固化）。暗→亮各刷一次，断言重生成的
        /// 行容器捕获的是当前主题画刷**实例**（Init 每次替换实例，引用相等=无旧主题残留）：
        /// 左栏轮次徽标底（用户实测"第几步前的☑️配色暗黑"即此徽标）、类型胶囊底，以及右栏
        /// 详情块头部的类型胶囊底。结束时按 restoreDark 恢复真实主题。</summary>
        internal string GuiTestTraceThemeProbe(bool restoreDark)
        {
            ClearAll();
            BeginTurn("换肤探针输入");   // row0=System（无徽标），row1=User（轮次徽标）
            Thinking("换肤探针思考");
            ToolStart("read_file", "{\"path\":\"a.cs\"}");
            ToolDone("ok", false, 5);
            try
            {
                RefreshTheme(true);
                UpdateLayout();
                string dark = SampleRowBrushes("dark");
                RefreshTheme(false);
                UpdateLayout();
                string light = SampleRowBrushes("light");
                bool ok = dark.StartsWith("ok") && light.StartsWith("ok");
                RefreshTheme(restoreDark);
                return (ok ? "ok " : "fail ") + "dark[" + dark + "] light[" + light + "]";
            }
            finally
            {
                ClearAll();
                RefreshTheme(restoreDark);
            }
        }

        /// <summary>采样当前重生成容器的画刷引用并与 SessionManagerTheme 现值比对。
        /// row0=User 行：轮次徽标+类型胶囊齐备；右栏详情块 0 同步断言头部胶囊。</summary>
        private string SampleRowBrushes(string tag)
        {
            var row0 = RealizedRowControl(0);
            if (row0 == null) return tag + ":no-row";
            bool badge = ReferenceEquals(row0.GuiTestBadge.Background, SessionManagerTheme.TurnBadgeBg);
            bool badgeFg = ReferenceEquals((row0.GuiTestBadge.Child as TextBlock)?.Foreground, SessionManagerTheme.Text3);
            bool capsule = ReferenceEquals(row0.GuiTestCapsule.Background,
                SessionManagerTheme.KindBg(_rows[0].Model.Kind));
            bool blockCapsule = false;
            if (_detailList.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement block)
                blockCapsule = HasDescendantBrush(block, SessionManagerTheme.KindBg(_rows[0].Model.Kind));
            return (badge && badgeFg && capsule && blockCapsule
                ? "ok" : "fail")
                + ":" + tag + " badge=" + badge + " badgeFg=" + badgeFg
                + " capsule=" + capsule + " blockCapsule=" + blockCapsule;
        }

        private TraceStepRowControl RealizedRowControl(int index)
        {
            if (_stepList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement fe)
                return FindVisualDescendant<TraceStepRowControl>(fe);
            return null;
        }

        private static bool HasDescendantBrush(DependencyObject root, Brush brush)
        {
            if (brush == null) return false;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var ch = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (ch is Border b && ReferenceEquals(b.Background, brush)) return true;
                if (HasDescendantBrush(ch, brush)) return true;
            }
            return false;
        }

        /// <summary>明暗重刷。Init 会替换 Brush 实例，而两处捕获不会自愈：
        /// 1) TraceStepRowControl 构造期捕获（轮次徽标底色/徽标与元信息文字/行分隔线）
        ///    及左右两栏 Render 期捕获（类型胶囊等）——旧容器读的是旧实例；
        /// 2) VSP 回收池里的旧容器会被一直复用，永无重建机会。
        /// 故换新 DataTemplate 实例强制两个列表丢弃全部旧容器（含回收池）重新生成，
        /// 新容器（构造+Render）读到的就是新画刷；右栏块模板的 RowBorder 同步换新。
        /// 滚动条样式挂 _detailList 的 Resources（模板内 ScrollViewer 沿树向上查找）。</summary>
        public void RefreshTheme(bool isDark)
        {
            SessionManagerTheme.Init(isDark);
            _emptyHint.Foreground = SessionManagerTheme.Text3;
            _rightBorder.BorderBrush = SessionManagerTheme.Border;   // 摘要|详情竖分隔线随主题（Init 重建刷子实例，2026-10-08）
            ChatHostControl.InstallSubtleScrollBarStyle(_stepList, SessionManagerTheme.Bg);
            ChatHostControl.InstallSubtleScrollBarStyle(_detailList, SessionManagerTheme.Bg);
            _stepList.ItemTemplate = MakeRowTemplate();
            _detailList.ItemTemplate = MakeDetailBlockTemplate();
        }

        // ── 实时喂入（运行轮内追加；TraceStep 字段公开，构造即定稿） ──
        // 双字段口径：Text/Args/Result/ThinkingText = 中栏摘要（截断）；
        // FullText/FullArgs/FullResult/FullThinking = 右栏全量文档（CapFull 封顶）。
        // 历史回填（ConversationTraceBuilder）本就填 Full*——实时侧此前只填预览字段，
        // 导致运行中右栏详情被 80/400/120 字符截断（2026-09-29 用户实测反馈）。

        public void BeginTurn(string userInput, string systemPreview = null, string systemFull = null)
        {
            // 会话首轮：实时补一条 System 行（与落库的 system 事件对应；后续轮不重复=hash 去重口径，
            // 重开会话时由 MergeEventSteps 从事件表回填同款行）
            if (_liveTurn == 0 && !string.IsNullOrEmpty(systemPreview))
                Add(new TraceStepRowVm(new TraceStep
                {
                    Kind = TraceStepKind.System,
                    Text = systemPreview,
                    FullText = CapFull(!string.IsNullOrEmpty(systemFull) ? systemFull : systemPreview),
                    CreatedAt = DateTime.Now
                }));
            _liveTurn++;
            _liveMsg = null;
            Add(new TraceStepRowVm(new TraceStep
            {
                Kind = TraceStepKind.User,
                Text = Truncate(userInput, 80),
                FullText = CapFull(userInput),
                TurnIndex = _liveTurn,
                TurnStart = true,
                CreatedAt = DateTime.Now
            }));
        }

        public TraceStep ToolStart(string name, string argsJson)
        {
            _liveMsg = null; // 工具隔断消息流：下一段思考/回答另起新行
            var step = new TraceStep
            {
                Kind = TraceStepKind.Tool,
                Text = name,
                TurnIndex = _liveTurn,
                Args = Truncate(argsJson, 400),
                FullArgs = CapFull(argsJson),
                CreatedAt = DateTime.Now
            };
            Add(new TraceStepRowVm(step));
            _lastTool = step;
            return step;
        }

        public void ToolDone(string result, bool isError, long durationMs)
        {
            var s = _lastTool;
            if (s == null) return;
            s.Result = Truncate(result, 400);
            s.FullResult = CapFull(result);
            s.IsError = isError;
            s.DurationMs = durationMs;
            ReplaceRow(s);
            _lastTool = null;
        }

        /// <summary>实时思考（增量累积口径）：onReasoning 是分片流，同一助手消息内
        /// 反复调用为更新同一行，不再每分片/仅首片加行。</summary>
        public void Thinking(string full)
        {
            if (_liveMsg != null)
            {
                _liveMsg.ThinkingText = Truncate(full, 120);
                _liveMsg.FullThinking = CapFull(full);
                ReplaceRow(_liveMsg);
                return;
            }
            _liveMsg = new TraceStep
            {
                Kind = TraceStepKind.Message,
                ThinkingText = Truncate(full, 120),
                FullThinking = CapFull(full),
                TurnIndex = _liveTurn,
                CreatedAt = DateTime.Now
            };
            Add(new TraceStepRowVm(_liveMsg));
        }

        /// <summary>助手回答定稿：合入当前消息行（思考+回答同块，与回放口径一致），
        /// 无在途行则补一行。之后在途行关闭，后续思考另起新行。</summary>
        public void AssistantMessage(string content)
        {
            if (_liveMsg == null)
            {
                _liveMsg = new TraceStep
                {
                    Kind = TraceStepKind.Message,
                    TurnIndex = _liveTurn,
                    CreatedAt = DateTime.Now
                };
                Add(new TraceStepRowVm(_liveMsg));
            }
            _liveMsg.Text = Truncate(content, 120);
            _liveMsg.FullText = CapFull(content);
            ReplaceRow(_liveMsg);
            _liveMsg = null;
        }

        public void Note(string title, string detail, bool isError)
        {
            Add(new TraceStepRowVm(new TraceStep
            {
                Kind = TraceStepKind.Context,
                Text = title,
                Args = detail,
                FullArgs = CapFull(detail),
                IsError = isError,
                TurnIndex = _liveTurn,
                CreatedAt = DateTime.Now
            }));
        }

        // ── 实时喂入：子智能体步骤（2026-10-09，用户反馈"子智能体详细信息没有在轨迹中体现"）──
        // 事件源与落库（MainWindow.RecordSubAgentTrajectory → trajectory_events.subtool）、
        // 回填（ConversationTraceBuilder.MergeEventSteps）同一条链：运行中轨迹页原本只看到
        // 一行挂起的 depute_exploration，子 run 内部明细要重开会话才由事件表长出来——
        // 现在实时同步长出。口径与历史回填同构：只记每支子工具定稿行 + "子智能体结束"
        // 收口行（Subtool 种类，左栏缩进 16px）；RoundStart/文本/思考增量不记（历史无此行，
        // 实时/回放必须长得一样，聊天流 depute 卡保留增量时间线不动）。
        // pending 键控 CallId：单个子 run 内工具串行，并行委派时 CallId 不同不串槽
        // （与 MainWindow._subAgentPending 同款纪律）；且独立于主线 _lastTool/_liveMsg——
        // depute 本身就是主线工具调用，子事件不得覆盖主线工具/消息的配对槽。
        private readonly System.Collections.Generic.Dictionary<string, TraceStep> _subPending =
            new System.Collections.Generic.Dictionary<string, TraceStep>(StringComparer.Ordinal);

        /// <summary>子工具发起：挂一行待定稿的 Subtool 行（参数摘要 300 字符已由 DigestArgs 截好）。</summary>
        public void SubToolStart(string callId, string toolName, string argsDigest)
        {
            var step = new TraceStep
            {
                Kind = TraceStepKind.Subtool,
                Text = toolName,
                Args = Truncate(argsDigest, 400),
                FullArgs = CapFull(argsDigest),
                TurnIndex = _liveTurn,
                CreatedAt = DateTime.Now
            };
            Add(new TraceStepRowVm(step));
            _subPending[callId ?? ""] = step;
        }

        /// <summary>子工具定稿：补结果/耗时/错误并原位更新。拒绝执行路径无配对 ToolStart
        /// （与主线同款）——无待定行时直接落一行定稿行，工具名取事件携带值。</summary>
        public void SubToolDone(string callId, string toolName, string resultDigest, bool isError, long elapsedMs)
        {
            TraceStep s;
            if (!_subPending.TryGetValue(callId ?? "", out s))
            {
                s = new TraceStep
                {
                    Kind = TraceStepKind.Subtool,
                    Text = toolName,
                    TurnIndex = _liveTurn,
                    CreatedAt = DateTime.Now
                };
                Add(new TraceStepRowVm(s));
            }
            else if (!string.IsNullOrEmpty(toolName) && toolName != s.Text)
            {
                s.Text = toolName;   // 拒绝路径 ToolName 取最近一次工具，可能与挂起行不同——以定稿为准
            }
            _subPending.Remove(callId ?? "");
            s.Result = Truncate(resultDigest, 400);
            s.FullResult = CapFull(resultDigest);
            s.IsError = isError;
            s.DurationMs = elapsedMs;
            ReplaceRow(s);
        }

        /// <summary>子 run 收口：一行"子智能体结束"摘要（✓/✓时长·用量，与落库行同构）；
        /// 顺带清该 callId 的孤儿待定行（取消路径 ToolStart 无 ToolDone）。</summary>
        public void SubFinished(string callId, string summary, bool isError)
        {
            _subPending.Remove(callId ?? "");
            Add(new TraceStepRowVm(new TraceStep
            {
                Kind = TraceStepKind.Subtool,
                Text = "子智能体结束",
                Args = Truncate(summary, 400),
                FullArgs = CapFull(summary),
                IsError = isError,
                TurnIndex = _liveTurn,
                CreatedAt = DateTime.Now
            }));
        }

        private TraceStep _lastTool;
        private TraceStep _liveMsg;

        /// <summary>GuiTest：子智能体轨迹实时同步探针（2026-10-09 修复固化）。子 run 明细此前
        /// 只进 depute 聊天卡与事件表落库，运行中轨迹页仅见挂起的 depute 行——重开会话才由
        /// MergeEventSteps 回填。喂入接线后以本门禁钉住：模拟主线 depute + 并行双子 run
        /// （callId 交错）+ 拒绝路径（无 ToolStart 的 ToolDone）+ Finished 收口，断言
        /// ①子工具实时长出 Subtool 行且定稿带结果/耗时/错误位 ②并行 callId 键控不串槽
        /// ③主线 _lastTool 不被子事件覆盖（主线 ToolDone 定稿的是 depute 行）④拒绝路径
        /// 直接落定稿行 ⑤结束行与历史回填同构（标题"子智能体结束"/摘要入 Args）。</summary>
        internal string GuiTestSubAgentTraceProbe()
        {
            ClearAll();
            BeginTurn("子智能体轨迹探针");
            ToolStart("depute_exploration", "{\"task\":\"扫一遍\"}");
            SubToolStart("callA", "read", "{\"path\":\"a.cs\"}");
            SubToolStart("callB", "run_command", "{\"cmd\":\"git log\"}");
            SubToolDone("callA", "read", "A 的结果", false, 120);
            SubToolDone("callB", "run_command", "B 的结果", true, 340);
            SubToolDone("callB", "write", "[ERROR] 白名单拒绝", true, 0);   // 拒绝路径：无配对 ToolStart
            ToolDone("子智能体报告：完成", false, 8000);                              // 主线 depute 收口
            SubFinished("callA", "✓ 3s · 子1K入·0K出", false);
            SubFinished("callB", "✗ 1s", true);

            var fails = new System.Collections.Generic.List<string>();
            if (_rows.Count != 7) fails.Add("rows=" + _rows.Count);

            var depute = _rows[1].Model;   // row0=User row1=depute：主线槽不被子事件覆盖
            if (depute.Kind != TraceStepKind.Tool || depute.Text != "depute_exploration"
                || depute.Result != "子智能体报告：完成" || depute.DurationMs != 8000)
                fails.Add("depute=" + depute.Kind + "/" + depute.Text + "/" + depute.Result + "/" + depute.DurationMs);

            var a = _rows[2].Model;        // callA 定稿：参数摘要 + 结果 + 耗时，无错误
            if (a.Kind != TraceStepKind.Subtool || a.Text != "read" || a.Args != "{\"path\":\"a.cs\"}"
                || a.Result != "A 的结果" || a.IsError || a.DurationMs != 120 || a.TurnIndex != 1)
                fails.Add("subA=" + a.Text + "/" + a.Result + "/" + a.IsError + "/" + a.DurationMs);

            var b = _rows[3].Model;        // callB 定稿：错误位 + 耗时——与 A 不串槽
            if (b.Text != "run_command" || b.Result != "B 的结果" || !b.IsError || b.DurationMs != 340)
                fails.Add("subB=" + b.Text + "/" + b.Result + "/" + b.IsError + "/" + b.DurationMs);

            var denied = _rows[4].Model;   // 拒绝路径：直接落定稿行
            if (denied.Kind != TraceStepKind.Subtool || denied.Text != "write"
                || !denied.IsError || denied.Result != "[ERROR] 白名单拒绝")
                fails.Add("denied=" + denied.Text + "/" + denied.Result + "/" + denied.IsError);

            var finA = _rows[5].Model;     // 结束行：与历史回填同构（MergeEventSteps subtool：Text=标题/Args=预览）
            var finB = _rows[6].Model;
            if (finA.Text != "子智能体结束" || finA.Args != "✓ 3s · 子1K入·0K出" || finA.IsError)
                fails.Add("finA=" + finA.Text + "/" + finA.Args);
            if (finB.Text != "子智能体结束" || finB.Args != "✗ 1s" || !finB.IsError)
                fails.Add("finB=" + finB.Text + "/" + finB.Args);

            // Finished 清孤儿待定：ToolStart 后取消（无 ToolDone）→ Finished 收口 → 同 callId
            // 再来 ToolDone 不得挂到已清掉的待定行（直接新落一行）
            SubToolStart("callC", "fs_search", "{\"q\":\"x\"}");
            SubFinished("callC", "✗ 取消", true);
            int before = _rows.Count;
            SubToolDone("callC", "fs_search", "迟到结果", false, 5);
            if (_rows.Count != before + 1 || _rows[_rows.Count - 1].Model.Result != "迟到结果")
                fails.Add("orphan rows=" + _rows.Count);

            string r = (fails.Count == 0 ? "ok rows=" + _rows.Count
                : "fail " + string.Join(";", fails.ToArray()));
            ClearAll();
            return r;
        }

        private void Add(TraceStep step) => Add(new TraceStepRowVm(step));

        private void Add(TraceStepRowVm vm)
        {
            _rows.Add(vm);
            if (_rows.Count > 800) _rows.RemoveAt(0);
            ScrollTo(_rows.Count - 1);
        }

        /// <summary>行内容更新定稿（工具结果/思考累积/回答合入）：同位替换
        /// （TraceStepRowVm 无通知，重设 DataContext 触发行重渲染）。</summary>
        private void ReplaceRow(TraceStep step)
        {
            for (int i = _rows.Count - 1; i >= 0; i--)
            {
                if (_rows[i].Model == step)
                {
                    var fresh = new TraceStepRowVm(step);
                    bool wasSelected = ReferenceEquals(_stepList.SelectedItem, _rows[i]);
                    _rows[i] = fresh;
                    if (wasSelected) { _suppressSelect = true; _stepList.SelectedItem = fresh; _suppressSelect = false; JumpTo(fresh); }
                    ScrollTo(i);
                    return;
                }
            }
        }

        private void ScrollTo(int index)
        {
            if (index >= 0 && index < _rows.Count)
                _stepList.ScrollIntoView(_rows[index]);
        }

        private static string Truncate(string s, int max)
            => string.IsNullOrEmpty(s) ? s : (s.Length <= max ? s : s.Substring(0, max) + "…");

        private const int FullCap = 32 * 1024; // 右栏单字段上限：防超长输出拖垮非虚拟化文档面板

        /// <summary>右栏全量内容封顶：超出加显式标记（与摘要截断的"…"区分）。</summary>
        private static string CapFull(string s)
            => string.IsNullOrEmpty(s) || s.Length <= FullCap
                ? s
                : s.Substring(0, FullCap) + $"\n…[已截断，原文共 {s.Length} 字符]";
    }
}

namespace WinAgent
{
    /// <summary>非空字符串→Visible，null/空→Collapsed（详情块头部绑定用）。</summary>
    public sealed class NonEmptyToVisibleConverter : System.Windows.Data.IValueConverter
    {
        public static readonly NonEmptyToVisibleConverter Instance = new NonEmptyToVisibleConverter();
        public object Convert(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;
        public object ConvertBack(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => System.Windows.DependencyProperty.UnsetValue;
    }
}

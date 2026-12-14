using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WinAgent.Core.Models;
using WinAgent.Core.Services;

namespace WinAgent.ChatWpf.UI
{
    public sealed class ChatHostControl : UserControl
    {
        private static readonly bool PerfDiagnosticsEnabled = false;
        private readonly ObservableCollection<ChatMessageViewModel> _messages = new ObservableCollection<ChatMessageViewModel>();
        private readonly DispatcherTimer _streamTimer;
        private readonly DispatcherTimer _incrementalTimer;
        private readonly DispatcherTimer _widthReflowTimer;
        private readonly HashSet<ChatMessageViewModel> _pendingRefresh = new HashSet<ChatMessageViewModel>();
        private ChatMessageViewModel? _pendingIncrementalVm;
        private bool _pendingIncrementalThinking;
        // ── 诊断：流式 flush 频率与单次耗时，1s 打一条汇总 ──
        private int _diagFlushCount;
        private long _diagFlushMs;
        private long _diagFlushMaxMs;
        private static readonly System.Diagnostics.Stopwatch _diagSession = System.Diagnostics.Stopwatch.StartNew();
        private double _diagLastReportMs;
        private readonly ListBox _listBox;
        private readonly RowDefinition _bottomSpacerRow;
        private readonly Border _bottomSpacer;
        private ChatAppearanceSettings _appearance = new ChatAppearanceSettings();

        // ── 卡片展开三态(thinking/tool)，镜像 AgentConfig 取值，非法值回落默认行为 ──
        /// <summary>thinking 流式输出时是否展开：auto/always 展开，collapsed 折叠。</summary>
        private bool ThinkingStartsExpanded =>
            !string.Equals(_appearance?.ThinkingCardExpandMode, "collapsed", StringComparison.OrdinalIgnoreCase);
        /// <summary>thinking 思考阶段结束时是否保持展开（跳过自动折叠）：仅 always。</summary>
        private bool ThinkingStaysExpanded =>
            string.Equals(_appearance?.ThinkingCardExpandMode, "always", StringComparison.OrdinalIgnoreCase);
        /// <summary>tool 卡片创建时是否展开：expanded/auto(执行时) 展开，collapsed 折叠。</summary>
        private bool ToolStartsExpanded =>
            string.Equals(_appearance?.ToolCardExpandMode, "expanded", StringComparison.OrdinalIgnoreCase)
            || string.Equals(_appearance?.ToolCardExpandMode, "auto", StringComparison.OrdinalIgnoreCase);
        /// <summary>tool 完成时是否自动折叠（执行时展开的卡片收起）：仅 auto。</summary>
        private bool ToolCollapsesOnDone =>
            string.Equals(_appearance?.ToolCardExpandMode, "auto", StringComparison.OrdinalIgnoreCase);

        private double _zoomLevel = 1.0;
        private bool _shouldFollowTail = true;

        // ── 消息列表虚拟化（2026-10-08 P0，docs/plans/2026-10-08-msg-list-virtualization-p0.md）──
        // ≤阈值保持原路径（CanContentScroll=false 像素滚动，零行为变化）；>阈值翻转为
        // VSP 像素虚拟化（ScrollUnit=Pixel + Recycling），屏外 ChatMessageView 回收——
        // 重会话的 UI 树常驻内存从 O(全部消息) 降为 O(可见消息)。
        // 阈值按 item（MessageItem/轮聚合视图）计，非存储行：实测 _messages 单条对应
        // 一整轮（conv 229：1328 存储行=28 item，单 item 可达数十张工具卡+若干
        // FlowDocument，560px+ 高），视口仅容 1-2 item——内存收益起点≈撑出视口
        // （评审A）。10 = 快速问答（≤5 轮往返）保持旧路径，工作会话进虚拟化；
        // 全库轮数分布实测（83 会话）仅 1 个 >10 轮，原方案 50 在真实使用中永不触发。
        // 当年禁用虚拟化的两理由分别被阈值切换（小会话不进虚拟化路径）与
        // ScrollUnit=Pixel（像素滚轮，非 item 跳滚）消解。
        // 阈值置 int.MaxValue（2026-10-08 终版）：虚拟化整体退役——容器回收与"先轻后重"
        // 都因可见变化被否决；内存由历史分页（TurnPageSize）封顶，滚动靠"每条只建一次、
        // 永不回收"的增量布局。翻转机制保留为死代码+回退杠杆（调回 10 即重新启用）。
        private const int VirtualizationThreshold = int.MaxValue;
        private bool _virtualizationOn;
        private bool _suppressScrollDuringFlip;
        // 流式中跨阈值记下的待执行翻转（null=无；true/false=目标态），流式收尾冲刷。
        private bool? _pendingVirtualizationFlip;
        // 停滚升级 timer —— 已退役（2026-10-08 终版：升级机制拆除，滚动零变化由
        // 视觉树缓存+空闲预建承担，见 KickPrefetch/PrefetchOne）
        private bool _prefetchQueued;
        // 缓存 LRU 序（尾=最新）；容量上限防大会话全量缓存的内存回涨
        private readonly List<ChatMessageViewModel> _cacheOrder = new List<ChatMessageViewModel>();
        private const int VisualCacheCap = 60;

        // ── 历史分页（2026-10-08，docs/plans/2026-10-08-history-pagination.md）──
        // UI 只持最近 TurnPageSize 轮；滚到顶自动前插更早一页（锚定恢复视口）。
        // LLM 恢复/轨迹/统计仍全量读库，不经此窗。
        private bool _hasMoreOlder;                 // 窗之上还有更早轮次
        private bool _loadingOlder;                 // 前插装载中（防重入；异常路径 AbortOlderLoad 复位）
        private long? _oldestUserSeq;               // 当前窗最老 user 行 seq（下一页游标）
        /// <summary>滚动到距顶 ≤PreloadTriggerPx 且还有更早页时触发（MainWindow 装页）。</summary>
        public event Action? OlderMessagesRequested;
        private const double PreloadTriggerPx = 120;
        // 前插锚定自测（评审C：锚定 Δ 在探针外不可对拍——插前/校正后由本控件自测落此）
        internal double? GuiTestLastPrependAnchorDelta;
        /// <summary>
        /// 是否挂贴底折叠浮钮（默认 true）。StickyCollapseButton 是进程级单槽 static——
        /// 第二实例（会话管理窗只读回放）必须置 false：两 UI 线程并存时互相抢占 viewer
        /// 且注册表跨线程并发（Tab化调研坑1，T4 实例化后解除）。
        /// </summary>
        public bool AttachStickyCollapse { get; set; } = true;

        /// <summary>内容列宽（=输入列宽基准，NaN=旧形态）。旧形态：控件自身宽即内容列，
        /// 滚动条占内容右缘 16px 独立列；设值后控件铺满聊天栏，正文列按此宽居中，
        /// 滚动条脱离正文、贴聊天栏右缘（2026-11-05 用户裁定「把滚动条贴中栏 chatpanel
        /// 边框的左侧，不要紧贴内容右侧」）。</summary>
        public static readonly DependencyProperty ContentWidthProperty =
            DependencyProperty.Register(nameof(ContentWidth), typeof(double), typeof(ChatHostControl),
                new PropertyMetadata(double.NaN, (d, __) => ((ChatHostControl)d).OnContentWidthChanged()));

        public double ContentWidth
        {
            get => (double)GetValue(ContentWidthProperty);
            set => SetValue(ContentWidthProperty, value);
        }

        /// <summary>多宿主场景（2026-10-05 多会话并发 C 阶段）：运行时转移 sticky 单槽所有权。
        /// 宿主管理方换显时调用——旧宿主 SetStickyActive(false)（仅持有者会真正 Detach），
        /// 新宿主 SetStickyActive(true)（viewer 已就绪立即挂载；未就绪由 Loaded 兜底——标志已翻转）。
        /// 单宿主进程内（初始宿主构造即 true）行为与原来一致。</summary>
        public void SetStickyActive(bool active)
        {
            AttachStickyCollapse = active;
            if (!active)
            {
                StickyCollapseButton.Detach();
            }
            else
            {
                var viewer = FindScrollViewer(_listBox);
                if (viewer != null) StickyCollapseButton.Attach(viewer);
            }
        }
        /// <summary>卡片展开/折叠时临时抑制尾随滚动，让卡片自己的锚定逻辑生效。</summary>
        private bool _suppressTailScroll;
        private double _lastMeasuredListWidth = -1;
        private const double VerticalScrollBarGutterWidth = 16.0;
        // 贴边滚动条宽度（2026-11-05 用户裁定）：与窄档内容列外侧留白同宽——中栏 <864 时
        // 留白=(中栏−(中栏−24))/2=12，整条滚动条恰好落在留白带内，不压正文；常规档留白≥48，
        // 条形仍贴栏右缘、与正文隔开。窄档若用 16 会侵入正文 4px（命中区吃选择/点击）。
        private const double EdgeScrollBarWidth = 12.0;
        private ScrollViewer? _listViewer;       // 消息列表内层 ScrollViewer（Loaded 后缓存）
        private bool? _appliedEdgeScrollMode;    // 已套用的滚动条形态（null=尚未套用）
        private double _contentInset;            // 内容列左右对称内缩（贴边模式下 >0）

        // 最后一条消息是否已定稿(FinalizeLastMessage 已执行)。
        // StreamingBatcher 用 ThreadPool Timer 异步投递 text/reasoning chunk，Flush() 取消计时器后，
        // 仍可能有已在 ThreadPool 上执行的 OnTimerTick 把 chunk 通过 uiMarshal 投递到 UI 队列。
        // 若该回调在 Finalize 之后到达，会把 IsStreaming 翻回 true → Rebuild 把定稿的 RichTextBox
        // 退化成不可选的 TextBlock(用户"选不中文字"的根因)。用此标志拦截迟到的流式回调。
        private bool _lastMessageFinalized;
        // 当前 LLM 流式响应轮编号。0=历史/非流式块；每轮递增，只作运行时分组，不持久化。
        private int _streamingResponseRound;

        // 流式"代次"计数器：每次重试 ResetLastStreamingContent 自增。
        // _streamTimer 的 Tick(FlushPendingRefresh) 在重试 reset 后仍可能触发(仅停了 _incrementalTimer，
        // 没停 _streamTimer)，此时 _pendingRefresh 里残留的是上一轮缓冲，渲染出来就是旧的半截内容。
        // Tick 回调捕获当时的 generation，若与当前 _streamingGeneration 不符(说明期间发生过 reset)则跳过。
        private int _streamingGeneration;
        // _streamTimer 启动(arm)时记录的代次，供 Tick 回调与本轮 _streamingGeneration 比对。
        private int _streamTimerArmedGeneration;

        // ── 滚动到最新浮钮（2026-10-06，ZCode 同款）──
        // 上滚离底后出现于消息区底部正中（2026-10-07 用户定稿：原右下角改居中）；
        // 点击回底并恢复贴底跟随（EnsureFollowTail）。
        // 显隐由 OnScrollChanged 按贴底门控驱动；主题刷随 ApplyAppearance 换。
        private readonly Border _scrollBottomBtn;
        private readonly Path _scrollBottomGlyph;
        private Brush _scrollBottomBg;
        private Brush _scrollBottomHoverBg;
        private Brush _scrollBottomGlyphRest;
        private Brush _scrollBottomGlyphHover;

        public event Action<double>? ZoomChanged;
        /// <summary>Forwarded from ChatInputBar when the user submits text.</summary>
        public event Action<string>? SendRequested;
        /// <summary>Forwarded from ChatInputBar when the user clicks stop.</summary>
        public event Action? StopRequested;
        /// <summary>Forwarded from ChatInputBar when expand/collapse toggles.</summary>
        public event Action<bool>? InputExpandedChanged;
        public event Action? NewChatRequested;
        public event Action? HistoryRequested;
        public event Action? VbeToggleRequested;
        public event Action? SettingsRequested;
        public event Action? ModelMenuRequested;

        public ChatHostControl()
        {
            _listBox = new ListBox
            {
                BorderThickness = new Thickness(0),
                Background = _appearance.PanelBrush,
                ClipToBounds = true,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                SelectionMode = SelectionMode.Single
            };
            _listBox.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            _listBox.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            // 回退虚拟化：实测在消息数少(2-3条)时，虚拟化容器回收/再生反而引入
            // 比 CanContentScroll=false 更大的开销(单次 flush 从 5ms 暴增到 52-105ms)。
            // 虚拟化只在消息很多(几十条)时才有收益；聊天场景消息数通常很少，不虚拟化更稳。
            // 像素滚动(CanContentScroll=false)对文本选择也更友好(item-based 滚动会吞选中事件)。
            _listBox.SetValue(ScrollViewer.CanContentScrollProperty, false);
            VirtualizingStackPanel.SetIsVirtualizing(_listBox, false);
            // VirtualizationMode/ScrollUnit 构造期一次性预置（虚拟化方案 2026-10-08）：
            // WPF 硬限制——ItemsHost 面板 Measure 过之后改 VirtualizationMode 附加属性
            // 抛 InvalidOperationException（运行中第 N 条消息跨阈值翻转必炸，NUnit
            // 门控测试实测捕获；两评审均未预判）。预置无副作用：IsVirtualizing=false
            // 时 Recycling 不生效，CanContentScroll=false 时 ScrollUnit 无意义；
            // 运行时翻转只动 IsVirtualizing + CanContentScroll（两者允许动态改）。
            VirtualizingStackPanel.SetVirtualizationMode(_listBox, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(_listBox, ScrollUnit.Pixel);
            // 不设 CacheLength（实测 1.5 页无效且 -40MB 内存）：缓存不推迟构建，只是把
            // 更多同步构建塞进同一次布局；滚动流畅由 CompactRealize 先轻后重解决。
            InstallSubtleScrollBarStyle(_listBox, _appearance.PanelBrush);
            _listBox.Loaded += (_, __) =>
            {
                var viewer = FindScrollViewer(_listBox);
                if (viewer != null)
                {
                    _listViewer = viewer;
                    // 两种形态按 ContentWidth 选择（贴边=正文居中/滚动条贴栏右缘；
                    // 旧列=内容与滚动条分列——会话管理只读回放与无宿主单测用）。
                    ApplyScrollChrome(force: true);
                    // 先解绑再绑：Loaded 在 ElementHost 重父容器/重入时会多次触发，
                    // 不先 -= 会累积订阅，每次 ScrollChanged 触发多遍(滚动跟随计算重复、性能退化)。
                    viewer.ScrollChanged -= OnScrollChanged;
                    viewer.ScrollChanged += OnScrollChanged;
                    // 卡片折叠按钮做成 sticky-bottom 浮层，装饰此 ScrollViewer。
                    // 进程级单槽 static：第二实例（会话管理窗只读回放）必须置 false，
                    // 否则两 UI 线程并存时互相抢占 viewer 且注册表跨线程并发（Tab化调研坑1）。
                    if (AttachStickyCollapse)
                        StickyCollapseButton.Attach(viewer);
                }
            };
            _listBox.Unloaded += (_, __) =>
            {
                // 卸载时停掉三个流式/宽度 timer：控件脱离可视树后 timer 仍可能 Tick，
                // 回调访问已卸载的 _listBox/可视元素会抛异常或无谓占 CPU。
                _streamTimer.Stop();
                _incrementalTimer.Stop();
                _widthReflowTimer.Stop();
                _prefetchQueued = false;   // 预建队列停排（重新 Loaded 后由滚动/装配再触发）
                _listViewer = null;        // 重新 Loaded 时重找并重套形态/内缩
                if (AttachStickyCollapse)
                    StickyCollapseButton.Detach();
            };

            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(ListBoxItem.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(ListBoxItem.BackgroundProperty, System.Windows.Media.Brushes.Transparent));
            style.Setters.Add(new Setter(ListBoxItem.FocusableProperty, false));
            style.Setters.Add(new Setter(ListBoxItem.PaddingProperty, new Thickness(0)));
            style.Setters.Add(new Setter(ListBoxItem.MarginProperty, new Thickness(0)));
            style.Setters.Add(new Setter(ListBoxItem.TemplateProperty, CreateListBoxItemTemplate()));
            _listBox.ItemContainerStyle = style;

            // 首条消息顶部留白（2026-10-05 用户反馈：第一条用户消息太贴顶）：
            // 给 items 面板加顶边距。面板在 ScrollViewer 内容区内，留白计入滚动
            // 范围、随内容自然滚走；不能用 ListBox.Padding——那作用在滚动区外，
            // 滚动后顶部仍空一条固定条带。
            var itemsPanel = new FrameworkElementFactory(typeof(VirtualizingStackPanel));
            itemsPanel.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 16, 0, 0));
            _listBox.ItemsPanel = new ItemsPanelTemplate(itemsPanel);

            var template = new DataTemplate(typeof(ChatMessageViewModel));
            var factory = new FrameworkElementFactory(typeof(ChatMessageView));
            factory.SetBinding(FrameworkElement.DataContextProperty, new Binding("."));
            template.VisualTree = factory;
            _listBox.ItemTemplate = template;
            _listBox.ItemsSource = _messages;

            // ── Compose message list into a single panel ──
            // 输入区已迁移到 WinForms (ChatInputPanel)，本控件只负责消息列表显示。

            var root = new Grid
            {
                Background = _appearance.PanelBrush,
                ClipToBounds = true
            };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _bottomSpacerRow = new RowDefinition { Height = GridLength.Auto };
            root.RowDefinitions.Add(_bottomSpacerRow);

            Grid.SetRow(_listBox, 0);
            root.Children.Add(_listBox);

            _bottomSpacer = new Border
            {
                Background = _appearance.PanelBrush,
                IsHitTestVisible = false
            };
            Grid.SetRow(_bottomSpacer, 1);
            root.Children.Add(_bottomSpacer);

            // 滚动到最新浮钮：与消息列表同格叠加（Grid 同格后加者在上），初始隐藏。
            // 恒居中（2026-11-05 起滚动条贴聊天栏右缘、不占正文列，浮钮不再需要避让滚动条）。
            // 字形（2026-11-09 用户裁定候选 A）：Lucide chevron-down 单箭头，12 网格里
            // 箭头墨迹 6×3（24px 圆钮的一半），笔画 1.25 —— 单笔细线与本族
            // 工具栏（注释/格式化 1.2）同语言；24 钮比 28 更贴合面板密度（2026-11-09 用户裁定）。
            _scrollBottomGlyph = new Path
            {
                Data = Geometry.Parse("M 3 4.5 L 6 7.5 L 9 4.5"),   // 单下箭头
                StrokeThickness = 1.25,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 12,
                Height = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _scrollBottomBtn = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = "滚动到最新内容",
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8),
                Visibility = Visibility.Collapsed,
                // 投影同步减重（用户同日「更精致」）：blur 12→9、depth 2→1、op.2→.14；
                // 旧参数在浅底上把圆钮压成一枚厚片。
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 9, ShadowDepth = 1, Direction = 270, Opacity = 0.14, Color = Colors.Black
                },
                Child = _scrollBottomGlyph
            };
            _scrollBottomBtn.MouseEnter += (s, e) => ApplyScrollBottomHover(true);
            _scrollBottomBtn.MouseLeave += (s, e) => ApplyScrollBottomHover(false);
            _scrollBottomBtn.MouseLeftButtonUp += (s, e) =>
            {
                // 立即收起：回底滚动排在一帧 Render 之后，先隐藏避免按钮多闪一拍
                _scrollBottomBtn.Visibility = Visibility.Collapsed;
                EnsureFollowTail();   // 重置贴底门控 + 排尾随滚动（"我要看新回复"信号）
            };
            ApplyScrollBottomTheme();
            Grid.SetRow(_scrollBottomBtn, 0);
            root.Children.Add(_scrollBottomBtn);
            Content = root;

            _streamTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                // ~30fps: batches incoming SSE chunks but stays smooth enough to
                // read as live typing rather than chunked blocks.
                Interval = TimeSpan.FromMilliseconds(GetStreamingRefreshIntervalMs(_appearance))
            };
            _streamTimer.Tick += (_, __) =>
            {
                _streamTimer.Stop();
                // late-chunk 守卫：若 arm 之后发生过 ResetLastStreamingContent(代次已变)，
                // 说明 _pendingRefresh 里是上一轮已被清空的旧缓冲，丢弃本次 flush 避免渲染半截旧内容。
                if (_streamTimerArmedGeneration != _streamingGeneration)
                {
                    _pendingRefresh.Clear();
                    return;
                }
                FlushPendingRefresh();
            };

            _incrementalTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(GetStreamingRefreshIntervalMs(_appearance))
            };
            _incrementalTimer.Tick += (_, __) =>
            {
                _incrementalTimer.Stop();
                FlushPendingIncrementalRefresh();
            };

            _widthReflowTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(60)
            };
            _widthReflowTimer.Tick += (_, __) =>
            {
                _widthReflowTimer.Stop();
                ReflowMessagesForWidthChange();
            };

            SizeChanged += OnHostSizeChanged;
            _listBox.SizeChanged += OnHostSizeChanged;

            PreviewMouseWheel += OnPreviewMouseWheel;

            // ── 诊断：鼠标命中测试探针 ──
            // 只在流式期间采样(空闲时不打)，确认鼠标事件能否到达 WPF 文本元素。
            if (PerfDiagnosticsEnabled)
            {
                _listBox.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    bool streaming = _messages.Count > 0 && _messages[_messages.Count - 1].IsStreaming;
                    if (!streaming) return;
                    WinAgent.Core.Services.AppLogger.Info(
                        $"[MOUSE] source={e.OriginalSource?.GetType().Name} handled={e.Handled}");
                };

                // ── 诊断：layout pass 计数探针 ──
                // LayoutUpdated 在每次 WPF layout pass 完成后触发。流式期间若每秒触发
                // 几百次，说明 layout 风暴正在发生 → UI 线程被 measure/arrange 占满。
                // 注意：用 Normal 优先级(而非 ApplicationIdle)，否则风暴期间被饿死打不出来。
                _listBox.LayoutUpdated += OnLayoutUpdated;
                _diagIdleTimer = new DispatcherTimer(DispatcherPriority.Normal)
                {
                    Interval = TimeSpan.FromSeconds(1)
                };
                _diagIdleTimer.Tick += (_, __) =>
                {
                    // 空 host(warmup 残留 / 未使用实例)不打诊断日志，避免多实例并发刷屏。
                    // 也避免它清零 static 的 ChatMessageView._diagRebuildCount，让有消息的实例独占诊断。
                    if (_messages.Count == 0) return;
                    int layouts = _diagLayoutCount;
                    int rebuilds = ChatMessageView._diagRebuildCount;
                    bool streaming = _messages.Count > 0 && _messages[_messages.Count - 1].IsStreaming;
                    _diagLayoutCount = 0;
                    ChatMessageView._diagRebuildCount = 0;
                    // 流式期间每秒打一条，空闲态每 3 秒打一条(减噪)
                    if (!streaming && layouts == 0 && rebuilds == 0 && (_diagIdleTickCount++ % 3) != 0)
                        return;
                    WinAgent.Core.Services.AppLogger.Info(
                        $"[UI] streaming={streaming} layoutPasses/s={layouts} rebuilds/s={rebuilds} msgCount={_messages.Count} flushes/s={_diagFlushCount} streamTimerOn={_streamTimer.IsEnabled}");
                    _diagFlushCount = 0;
                };
                _diagIdleTimer.Start();
            }
        }

        private int _diagLayoutCount;
        private int _diagTouchBuilds;
        private int _diagIdleTickCount;
        private int _diagMouseDown;
        private int _diagChunkCount;
        private DispatcherTimer? _diagIdleTimer;
        private void OnLayoutUpdated(object sender, EventArgs e) { _diagLayoutCount++; }

        private void OnPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            double delta = e.Delta > 0 ? 0.1 : -0.1;
            double newZoom = Math.Max(0.5, Math.Min(3.0, _zoomLevel + delta));
            if (Math.Abs(newZoom - _zoomLevel) < 0.001) { e.Handled = true; return; }
            _zoomLevel = newZoom;
            ApplyZoom();
            ZoomChanged?.Invoke(_zoomLevel);
            e.Handled = true;
        }

        public void SetZoom(double zoom)
        {
            _zoomLevel = Math.Max(0.5, Math.Min(3.0, zoom));
            ApplyZoom();
            UpdateBottomSpacerHeight();
        }

        private void ApplyZoom()
        {
            _listBox.LayoutTransform = new ScaleTransform(_zoomLevel, _zoomLevel);
        }

        /// <summary>Resize the invisible bottom row. 输入区已迁移到 WinForms，无占位。</summary>
        private void UpdateBottomSpacerHeight()
        {
            _bottomSpacer.Height = 0;
            _bottomSpacerRow.Height = new GridLength(0);
        }

        public event Action<string> LinkClicked;

        public IReadOnlyList<MessageItem> Messages => _messages.Select(x => x.Message).ToList();

        public void ApplyAppearance(ChatAppearanceSettings appearance)
        {
            _appearance = appearance ?? new ChatAppearanceSettings();
            _streamTimer.Interval = TimeSpan.FromMilliseconds(GetStreamingRefreshIntervalMs(_appearance));
            _incrementalTimer.Interval = TimeSpan.FromMilliseconds(GetStreamingRefreshIntervalMs(_appearance));
            _listBox.Background = _appearance.PanelBrush;
            if (Content is Panel root)
                root.Background = _appearance.PanelBrush;
            _bottomSpacer.Background = _appearance.PanelBrush;
            InstallSubtleScrollBarStyle(_listBox, _appearance.PanelBrush,
                IsEdgeScrollMode ? EdgeScrollBarWidth : VerticalScrollBarGutterWidth);
            ApplyScrollBottomTheme();
            foreach (var vm in _messages)
            {
                // Appearance setter 必发 PropertyChanged → View 白名单内触发重建。
                // 不再补 Touch()（2026-10-01）：此前 Appearance+Touch 双事件 = 每条消息重建两遍。
                vm.Appearance = _appearance;
            }
        }

        private static int GetStreamingRefreshIntervalMs(ChatAppearanceSettings appearance)
        {
            int interval = appearance?.ChatStreamRefreshIntervalMs ?? 33;
            return Math.Max(0, Math.Min(500, interval));
        }

        private void OnHostSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateContentInset();   // 栏宽变了 → 两侧留白重算（贴边模式）
            TrackContentWidth();
        }

        private bool IsEdgeScrollMode => !double.IsNaN(ContentWidth);

        /// <summary>内容列左右内缩：贴边模式按 (栏宽−内容列宽)/2 对称留白；旧形态 0。</summary>
        internal static double ComputeContentInset(double paneWidth, double contentWidth)
        {
            if (double.IsNaN(contentWidth) || contentWidth <= 0 || paneWidth <= 0) return 0;
            return Math.Max(0, (paneWidth - contentWidth) / 2.0);
        }

        internal double GuiTestContentInset => ComputeContentInset(ActualWidth, ContentWidth);
        internal bool GuiTestEdgeScrollMode => IsEdgeScrollMode;

        private void OnContentWidthChanged()
        {
            ApplyScrollChrome(force: false);   // 形态翻转（NaN⇄数值）时重套模板/条宽
            // 聊天宿主铺满中栏后外框宽不随内容列变（旧形态 ListBox 宽=内容列），
            // 内容列宽变化不再触发 SizeChanged——这里补一次宽变检测走 60ms 防抖重排。
            TrackContentWidth();
        }

        private void UpdateContentInset()
        {
            _contentInset = ComputeContentInset(ActualWidth, ContentWidth);
            var viewer = _listViewer;
            if (viewer == null) return;
            var pad = new Thickness(_contentInset, 0, _contentInset, 0);
            if (viewer.Padding != pad) viewer.Padding = pad;
        }

        /// <summary>消息正文可视宽（宿主宽减两侧留白）——宽变重排的判据。
        /// 旧形态内缩恒 0，口径与原先 ListBox.ActualWidth 一致。</summary>
        private void TrackContentWidth()
        {
            double width = _listBox.ActualWidth - 2 * _contentInset;
            if (width <= 0) return;
            if (Math.Abs(width - _lastMeasuredListWidth) <= 1) return;
            _lastMeasuredListWidth = width;
            _widthReflowTimer.Stop();
            _widthReflowTimer.Start();
        }

        /// <summary>套用滚动条形态：贴边=正文列居中、滚动条悬浮贴栏右缘（不占列宽）；
        /// 旧列=内容列 + 右侧独立滚动条列（会话管理只读回放/无宿主单测）。
        /// force=true 供 Loaded 首次套用（每次都要重设模板）。</summary>
        private void ApplyScrollChrome(bool force)
        {
            bool edge = IsEdgeScrollMode;
            if (force || _appliedEdgeScrollMode != edge)
            {
                InstallSubtleScrollBarStyle(_listBox, _appearance.PanelBrush,
                    edge ? EdgeScrollBarWidth : VerticalScrollBarGutterWidth);
                _appliedEdgeScrollMode = edge;
                if (_listViewer != null)
                    _listViewer.Style = edge
                        ? CreateEdgeMessageListScrollViewerStyle()
                        : CreateMessageListScrollViewerStyle();
            }
            UpdateContentInset();
        }

        private void ReflowMessagesForWidthChange()
        {
            if (_messages.Count == 0) return;
            // 改宽重建分批调度（2026-10-08 拖窗/最大化卡顿修复）：无回收架构下全部
            // 条目在树，Touch-all = 28×(70-500ms) 一次冻 2-4s。改为入 _widthReflowPending
            // 集合，WidthReflowStep 按离视口距离分批（视口内先建——正看的内容立刻正确，
            // 视口外看不见的后建），每批锚定补偿防跳动。
            foreach (var vm in _messages)
                _widthReflowPending.Add(vm);
            KickWidthReflow();
        }

        // ── 改宽 Refit 中央队列（2026-10-08 弹性化终版：零重建）──
        // 视图宽度变化的处理从"重建"改为"重设"（ChatMessageView.RefitWidth：
        // 根宽/气泡上限/表格列宽按构建期注册的重设器统一更新，文档 WPF 原生重排）。
        // Refit 为毫秒级 → 全量一批一次完成，无带切片/停滚触发（旧机制已退役）。
        private readonly HashSet<ChatMessageViewModel> _widthReflowPending = new HashSet<ChatMessageViewModel>();
        private bool _widthReflowQueued;

        /// <summary>视图自身 OnSizeChanged（宽度变化）入队入口（detached/测试无宿主时
        /// 视图走自身 80ms 防抖全量重建回退）。</summary>
        internal void EnqueueWidthReflow(ChatMessageViewModel vm)
        {
            if (vm == null) return;
            _widthReflowPending.Add(vm);
            KickWidthReflow();
        }

        /// <summary>是否还有待 Refit 项——探针等待改宽收敛用。</summary>
        internal bool GuiTestWidthReflowPending => _widthReflowPending.Count > 0;

        private void KickWidthReflow()
        {
            if (_widthReflowQueued || _widthReflowPending.Count == 0) return;
            _widthReflowQueued = true;
            Dispatcher.BeginInvoke(new Action(WidthReflowStep), DispatcherPriority.Background);
        }

        /// <summary>全量 Refit 一批完成：foreach 待处理项 → RefitWidth（重设器毫秒级）
        /// → 单次 UpdateLayout → 锚定补偿一次（表格重排改高，非贴底态防视口跳变，
        /// 评审B-5：锚=第一个视口内条目，Refit 不换树不扰锚对象）。</summary>
        private void WidthReflowStep()
        {
            _widthReflowQueued = false;
            if (_widthReflowPending.Count == 0 || _messages.Count == 0) return;
            var viewer = FindScrollViewer(_listBox);

            // 锚捕获（非贴底态）
            ChatMessageViewModel anchorVm = null;
            double oldTop = 0;
            if (viewer != null && !_shouldFollowTail && viewer.ScrollableHeight > 0)
            {
                var views = new List<ChatMessageView>();
                CollectViews(this, views);
                foreach (var v in views)
                {
                    double top;
                    try { top = v.TranslatePoint(new System.Windows.Point(0, 0), viewer).Y; }
                    catch { continue; }
                    if (top + v.ActualHeight > 0 && v.DataContext is ChatMessageViewModel avm)
                    {
                        anchorVm = avm; oldTop = top; break;
                    }
                }
            }

            foreach (var vm in _widthReflowPending)
                GetLiveView(vm)?.RefitWidth();
            _widthReflowPending.Clear();
            UpdateLayoutSafe();

            if (anchorVm != null)
            {
                var anchorView = GetLiveView(anchorVm);
                if (anchorView != null)
                {
                    try
                    {
                        double newTop = anchorView.TranslatePoint(new System.Windows.Point(0, 0), viewer).Y;
                        viewer.ScrollToVerticalOffset(viewer.VerticalOffset + (newTop - oldTop));
                    }
                    catch { }
                }
            }
        }

        // ── 输入相关方法已迁移到 WinForms ChatInputPanel，以下保留为空/默认实现
        // 以维持接口兼容(ChatPane 已不再调用 WPF 版的输入方法)。 ──
        public void SetRunning(bool running) { }
        public void FocusInput() { }
        public void SetPlaceholder(string text) { }
        public void SetModelName(string? name, Color tierColor) { }
        public void SetVbeSuppression(bool enabled) { }

        public Rect GetHistoryButtonBounds() => new Rect(0, 0, 0, 0);
        public Rect GetSettingsButtonBounds() => new Rect(0, 0, 0, 0);
        public Rect GetModelButtonBounds() => new Rect(0, 0, 0, 0);

        // ── 消息区选区复制（2026-10-27，右键菜单「复制」项的数据源）──

        /// <summary>取消息区当前选中文本（正文 RichTextBox 与代码卡 TextBox 统一口径）。
        /// 键盘焦点所在编辑器优先——最近一次拖选目标（ElementHost 焦点互操作下
        /// AttachClickToFocus 保证拖选后 WPF 焦点落在该编辑器上）；无则回退到可视树内
        /// 第一个有选区的编辑器；都没有返回 null。已缓存（离树）的消息不可选也不参与。</summary>
        public string GetSelectedText()
        {
            if (Keyboard.FocusedElement is TextBoxBase focused && _listBox.IsAncestorOf(focused)
                && ChatMessageView.HasSelection(focused))
                return ChatMessageView.GetSelectedText(focused);
            foreach (var tb in EnumerateTextBoxBasesVisual(_listBox))
            {
                if (ChatMessageView.HasSelection(tb))
                    return ChatMessageView.GetSelectedText(tb);
            }
            return null;
        }

        /// <summary>把消息区当前选中文本写入剪贴板（与编辑器内置复制同一条 Win32 快通道）。
        /// 无选区返回 false 不动作。</summary>
        public bool CopySelectionToClipboard()
        {
            string text = GetSelectedText();
            if (string.IsNullOrEmpty(text)) return false;
            SelectionClipboardWriter(text);
            return true;
        }

        /// <summary>剪贴板写入接缝（同 CardIconButtons.ClipboardWriter 惯例）：生产默认
        /// ChatMessageView.FastClipboardSetText；UI 测试注入桩防污染真实剪贴板。</summary>
        internal Action<string> SelectionClipboardWriter = ChatMessageView.FastClipboardSetText;

        private static IEnumerable<TextBoxBase> EnumerateTextBoxBasesVisual(DependencyObject node)
        {
            if (node == null) yield break;
            if (node is TextBoxBase tb) yield return tb;
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                foreach (var x in EnumerateTextBoxBasesVisual(VisualTreeHelper.GetChild(node, i)))
                    yield return x;
            }
        }

        public void AddMessage(MessageItem msg)
        {
            // 新消息从新轮开始，避免与上一条消息的运行时轮编号撞号。
            _streamingResponseRound++;
            _messages.Add(CreateViewModel(msg));
            // 新消息加入：旧消息的定稿标志不再适用，清除以允许新消息的流式追加。
            _lastMessageFinalized = false;
            UpdateVirtualization();
            ScrollToEnd();
        }

        /// <summary>按当前消息数切换列表虚拟化。消息集合变更点
        /// （SetMessages/AddMessage/ClearMessages）统一调用；幂等（未跨阈值零动作）。
        /// 流式中跨阈值不就地翻转——VSP 重建 offset 从 0 起算 + CanContentScroll 语义
        /// 突变，重排会打断贴底跟随/顶部闪跳一帧（评审A-3）——记 pending，延迟到流式
        /// 收尾（SetLastStreaming(false)）的空闲冲刷执行。</summary>
        private void UpdateVirtualization()
        {
            bool want = _messages.Count > VirtualizationThreshold;
            if (want == _virtualizationOn) return;
            if (IsStreamingActive()) { _pendingVirtualizationFlip = want; return; }
            PerformVirtualizationFlip(want);
        }

        /// <summary>pending 翻转的空闲冲刷（SetLastStreaming(false) 时调用）。</summary>
        private void FlushPendingVirtualizationFlip()
        {
            var want = _pendingVirtualizationFlip;
            if (!want.HasValue || IsStreamingActive()) return;
            _pendingVirtualizationFlip = null;
            if (want.Value != _virtualizationOn) PerformVirtualizationFlip(want.Value);
        }

        private bool IsStreamingActive() =>
            _pendingRefresh.Count > 0 || _pendingIncrementalVm != null ||
            _streamTimer.IsEnabled || _incrementalTimer.IsEnabled ||
            GetLastViewModel()?.IsStreaming == true;

        // ── --memprobe 探针（P0 虚拟化验收，docs/plans/2026-10-08-msg-list-virtualization-p0.md
        //    §度量协议）：只读，供 Program.RunMemProbe/NUnit 断言消费，产品路径零引用。──
        /// <summary>当前虚拟化开关实际状态（跨阈值翻转后为 true）。</summary>
        internal bool GuiTestVirtualizationOn => _virtualizationOn;
        /// <summary>消息集合条数。</summary>
        internal int GuiTestMessageCount => _messages.Count;
        /// <summary>内层消息列表 ScrollViewer（未布局完成时为 null）。</summary>
        internal ScrollViewer GuiTestScrollViewer => FindScrollViewer(_listBox);
        /// <summary>「回到底部」浮钮与字形（2026-11-09 单箭头口径的只读钩子）。</summary>
        internal Border GuiTestScrollBottomButton => _scrollBottomBtn;
        internal Path GuiTestScrollBottomGlyph => _scrollBottomGlyph;
        /// <summary>历史分页窗状态：窗之上是否还有更早轮次。</summary>
        internal bool GuiTestHasMoreOlder => _hasMoreOlder;
        /// <summary>历史分页窗状态：是否正在装载更早一页。</summary>
        internal bool GuiTestLoadingOlder => _loadingOlder;
        /// <summary>当前窗最老 user 行 seq（下一页游标）。</summary>
        internal long? GuiTestOldestUserSeq => _oldestUserSeq;
        /// <summary>可视树中已实现的 ChatMessageView 数（虚拟化下 ≈ 视口+回收池缓存，
        /// 非虚拟化恒等于消息条数）——验收"滚全程不回落"的确定性断言口径。</summary>
        internal int GuiTestRealizedViewCount
        {
            get
            {
                int views = 0;
                CountViews(this, ref views);
                return views;
            }
        }
        private static void CountViews(System.Windows.DependencyObject node, ref int sink)
        {
            if (node == null) return;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
                if (child is ChatMessageView) sink++;
                CountViews(child, ref sink);
            }
        }

        private static void CollectViews(System.Windows.DependencyObject node, List<ChatMessageView> sink)
        {
            if (node == null) return;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
                if (child is ChatMessageView v) sink.Add(v);
                CollectViews(child, sink);
            }
        }

        // ── 空闲预建（2026-10-08 终版架构：滚动零变化）──
        // 升级机制已退役。滚动流畅 + 零变化由"视觉树缓存 + 预建"承担：
        // 滚出视口 → ChatMessageView 把整棵渲染树摘进 VM.CachedChild；
        // 滚回实现 → 直接挂回缓存树（~10ms、同一棵树零变化）；
        // 空闲期（Background 优先级，滚动/输入随时抢占）按底向上把未缓存消息
        // 离屏全量构建进缓存——正常滚轮永远追不上预建，实现全命中缓存。

        /// <summary>触发预建队列（幂等）。装载/停滚后调用。</summary>
        private void KickPrefetch()
        {
            if (_prefetchQueued) return;
            _prefetchQueued = true;
            Dispatcher.BeginInvoke(new Action(PrefetchOne), DispatcherPriority.Background);
        }

        private System.Windows.Threading.DispatcherTimer _prefetchSettleTimer;   // 休眠（预建已退役，留字段防漏引用）

        /// <summary>渐进装载是否还有待插入条目——探针等待装载完成用。</summary>
        internal bool GuiTestPrefetchPending => _pendingFill != null && _pendingFill.Count > 0;

        /// <summary>每 dispatcher turn 预建一条（70-170ms/条，Background 优先级
        /// 让输入/渲染帧插队）。顺序：**从视口双向向外**（实测教训：纯底向上时顶部
        /// 内容要等全部建完才轮到，自顶向下的滚动/扫读一路 miss；双向从当前视口
        /// 扩散，先建马上要滚到的）。末条跳过（可能正在流式）。全部缓存后停排。
        /// 缓存 LRU 超 VisualCacheCap 淘汰最旧（CachedChild 非空 ⇔ 不在屏上，清即安全）。</summary>
        private void PrefetchOne()
        {
            _prefetchQueued = false;
            if (_messages.Count == 0 || !IsLoaded) return;

            // 视口锚 index：第一个底边越过视口顶的已实现视图
            int anchorIdx = -1;
            var viewer = FindScrollViewer(_listBox);
            if (viewer != null)
            {
                var views = new List<ChatMessageView>();
                CollectViews(this, views);
                foreach (var v in views)
                {
                    double top;
                    try { top = v.TranslatePoint(new System.Windows.Point(0, 0), viewer).Y; }
                    catch { continue; }
                    if (top + v.ActualHeight > 0 && v.DataContext is ChatMessageViewModel avm)
                    {
                        anchorIdx = _messages.IndexOf(avm);
                        break;
                    }
                }
            }
            if (anchorIdx < 0) anchorIdx = _messages.Count - 1;

            // 双向向外找第一个未缓存项（优先向上：历史回看主方向）。
            // 必须排除"已实现"项：屏上项 CachedChild 恒 null（树挂在容器上），不排除会
            // 给屏上项建重复树——破坏"非空⇔离屏"不变量（回收时真树无法入缓存被丢、
            // 下次实现又 miss），实测扫描期同条目反复重建 5-9 次的死循环根因。
            ChatMessageViewModel target = null;
            for (int dist = 1; dist <= _messages.Count; dist++)
            {
                int up = anchorIdx - dist;
                if (up >= 0 && _messages[up].CachedChild == null && !_messages[up].IsStreaming
                    && GetLiveView(_messages[up]) == null)
                { target = _messages[up]; break; }
                int down = anchorIdx + dist;
                if (down < _messages.Count && _messages[down].CachedChild == null && !_messages[down].IsStreaming
                    && GetLiveView(_messages[down]) == null)
                { target = _messages[down]; break; }
            }
            if (target == null) return;   // 全部已缓存/在屏（或仅剩流式末条）

            try
            {
                // 宽度必须取 Viewer 的 ViewportWidth（= 内容区，不含滚动条列）——
                // 用 ListBox.ActualWidth 会宽 ~14px，挂回时 OnSizeChanged 判宽变 →
                // 80ms 防抖后全量重建（缓存白建 + 可见变化，2026-10-08 实测踩坑）
                var pv = FindScrollViewer(_listBox);
                double w = Math.Max(200, pv != null && pv.ViewportWidth > 0
                    ? pv.ViewportWidth
                    : (_listBox.ActualWidth > 0 ? _listBox.ActualWidth : 420));
                var detached = new ChatMessageView { Width = w };
                detached.DataContext = target;   // 全量构建（CompactRealize 恒 false）
                var size = new Size(w, double.PositiveInfinity);
                detached.Measure(size);
                detached.Arrange(new Rect(0, 0, w, detached.DesiredSize.Height));
                if (detached.Child != null && target.CachedChild == null)
                {
                    target.CachedChild = detached.Child;
                    detached.Child = null;
                    _cacheOrder.Add(target);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[Prefetch] build failed: {ex.Message}");
            }

            // LRU 淘汰（从最旧清起；在屏项 CachedChild 恒 null 不会被误清）
            while (_cacheOrder.Count > VisualCacheCap)
            {
                var oldest = _cacheOrder[0];
                _cacheOrder.RemoveAt(0);
                oldest.CachedChild = null;
            }

            KickPrefetch();   // 还有未缓存的 → 下一 turn 继续
        }

        private void UpdateLayoutSafe()
        {
            try { _listBox.UpdateLayout(); } catch { }
        }

        /// <summary>跨 VirtualizationThreshold 时翻转 VSP 虚拟化（附属性运行时可改）。
        /// 翻转触发整列表重排且 CanContentScroll 语义突变——期间到来的 ScrollChanged
        /// 用 _suppressScrollDuringFlip 挡住（offset/extent 未收敛，正常处理会把贴底
        /// 门控 _shouldFollowTail 误翻 false、断流式跟随）；同步 UpdateLayout 让重排在
        /// 同一 UI 帧内走完（本方法只从消息事件/setter 调用，不在布局期间），绘制之前
        /// 恢复滚动：翻转前贴底→滚底并复位门控；离底→尽量回原像素偏移（VSP 平均高度
        /// 估计下允许小误差）。</summary>
        private void PerformVirtualizationFlip(bool want)
        {
            _virtualizationOn = want;
            var viewer = FindScrollViewer(_listBox);
            bool wasAtBottom = _shouldFollowTail;
            double oldOffset = viewer?.VerticalOffset ?? 0;
            _suppressScrollDuringFlip = true;
            try
            {
                // 只翻转 IsVirtualizing + CanContentScroll（VirtualizationMode/ScrollUnit
                // 已构造期预置，见 ctor 注释——Measure 后改 VirtualizationMode 会抛）
                _listBox.SetValue(ScrollViewer.CanContentScrollProperty, want);
                VirtualizingStackPanel.SetIsVirtualizing(_listBox, want);
                _listBox.UpdateLayout();

                var v = FindScrollViewer(_listBox);
                if (v != null)
                {
                    if (wasAtBottom || _shouldFollowTail)
                    {
                        _shouldFollowTail = true;
                        v.ScrollToEnd();
                    }
                    else
                    {
                        v.ScrollToVerticalOffset(Math.Min(oldOffset, v.ScrollableHeight));
                    }
                }
            }
            finally { _suppressScrollDuringFlip = false; }
        }

        /// <summary>Mark the last assistant message as streaming (shows the
        /// typing-dots indicator until text arrives). Safe to call before any
        /// chunk has been appended.</summary>
        public void SetLastStreaming(bool streaming)
        {
            var vm = GetLastViewModel();
            if (vm != null)
                vm.IsStreaming = streaming;
            // 新一轮流式开始：清除定稿标志，允许后续 chunk 正常追加。
            if (streaming) _lastMessageFinalized = false;
            // 流式收尾＝空闲信号：冲刷延迟到此时的跨阈值虚拟化翻转（见 UpdateVirtualization）。
            if (!streaming) FlushPendingVirtualizationFlip();
            WinAgent.Core.Services.AppLogger.Info(
                $"[STREAM] {(streaming ? ">>> START" : "<<< END")} msgCount={_messages.Count}");
        }

        /// <summary>
        /// AgentLoop 每发起一次 LLM 流式请求前调用。工具结果回喂后的新请求会递增轮号，
        /// 因此同轮内 content/reasoning_content 交错时可复用同一思考卡；跨工具轮不会合并。
        /// </summary>
        public void BeginStreamingResponseRound()
        {
            // 先推进再收尾：让 CompleteRoundThinking 把旧轮块判为"跨轮收尾"，
            // F-D 用 ThinkingLastDeltaUtc 结算时长（不把本轮空闲计入）。
            _streamingResponseRound++;
            // F-A（2026-10-22 自 源工程 同步，多思考卡同呼吸根因）：工具调用被短路的
            // 轮次（权限 Deny/工具名未注册等——AgentLoop 不触发 onToolStart）没有任何思考卡
            // 熄灭信号；不在此收尾，轮号一推进它就成了 ThinkingStreaming 永真的孤儿卡，
            // 持续呼吸到整轮会话结束（FinalizeLastMessage），多个短路轮累积出多张"同时思考"
            // 的卡片。正常轮在 text/tool 边界已收尾，探测无流式块时零动作。
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg?.Timeline != null && HasStreamingThinking(msg.Timeline))
            {
                CompleteRoundThinking(msg.Timeline);
                GetLiveView(vm)?.RefreshThinkingTitles();
                ScheduleRefresh(vm, false);
            }
        }

        /// <summary>
        /// 清空最后一条(assistant)消息本轮已累积的流式正文与思考内容，回到"等待首个 token"状态。
        /// 用于流被中途断开、即将重试时，丢弃半截内容避免重试成功后 UI 重复。
        /// 已完成的 tool 卡块(上一轮真实执行的工具调用)保留不动。
        /// </summary>
        public void ResetLastStreamingContent()
        {
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;

            // 取消所有 pending 刷新，避免半截内容被渲染出来。
            CancelPendingIncrementalRefresh();

            // 停 _streamTimer：原实现只停了 _incrementalTimer(CancelPendingIncrementalRefresh)，
            // 但 ScheduleRefresh(immediate=false) 路径 arm 的是 _streamTimer。重试 reset 后该 timer
            // 仍 armed，Tick(FlushPendingRefresh) 会基于已清空的旧缓冲渲染。这里一并停掉。
            _streamTimer.Stop();
            _pendingRefresh.Clear();
            // 代次自增：让此前 armed 的 timer Tick 在真正回调时通过 generation 不匹配而跳过，
            // 作为停止 timer 的兜底(DispatcherTimer.Stop 后不会再 Tick，但保留防御)。
            _streamingGeneration++;

            // 清空正文/思考缓冲与已 flush 的字符串属性。
            msg.MarkdownBuffer = null;
            msg.ThinkingBuffer = null;
            msg.RawMarkdown = "";
            msg.ThinkingContent = "";

            // 移除 Timeline 中本轮新增的 thinking/text 块（断流重试只会产生这两种），
            // 保留 tool 块（那是已真实执行完成的工具调用，重试不应清除其记录）。
            if (msg.Timeline != null)
            {
                for (int i = msg.Timeline.Count - 1; i >= 0; i--)
                {
                    var block = msg.Timeline[i];
                    if (block.Type == TimelineBlockType.Thinking || block.Type == TimelineBlockType.Text)
                    {
                        msg.Timeline.RemoveAt(i);
                    }
                    else
                    {
                        // 遇到 tool 块就停止回溯——它前面的 thinking/text 属于更早的轮次。
                        break;
                    }
                }
            }

            // 恢复 streaming 标志，让重试的 token 能正常追加。
            _lastMessageFinalized = false;
            vm.IsStreaming = true;
            vm.Touch();
            WinAgent.Core.Services.AppLogger.Info(
                $"[STREAM] --- RESET (retry) msgCount={_messages.Count} timelineBlocks={msg.Timeline?.Count ?? 0}");
        }

        /// <summary>
        /// 用完整正文校正最后一条(assistant)消息当前 Text 块的内容；若尚无 Text 块则创建之。
        /// 在 tool 卡片追加前调用，确保卡片前的正文完整，不被卡片从中间切开。
        /// 加密模式下 onText / onFinalContent 走本方法（而非 AppendStreamingChar），
        /// 因此首次到达时 Timeline 可能为空——必须在此创建 Text 块，否则正文永不渲染。
        /// </summary>
        public void SetLastTextContent(string fullContent)
        {
            if (string.IsNullOrEmpty(fullContent)) return;
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;

            if (msg.Timeline == null) msg.Timeline = new List<TimelineBlock>();

            TimelineBlock textBlock = null;
            if (msg.Timeline.Count > 0)
            {
                var last = msg.Timeline[msg.Timeline.Count - 1];
                if (last?.Type == TimelineBlockType.Text)
                {
                    textBlock = last; // 校正已有 Text 块
                }
            }
            // thinking → 正文：兼容同轮 content/reasoning/content 交错。思考卡可能不在
            // Timeline 末尾（中间已有 Text），但仍属当前响应轮，需要停止直播并折叠。
            CompleteRoundThinking(msg.Timeline);
            GetLiveView(vm)?.RefreshThinkingTitles();   // 思考时长定稿后就地补「· 持续了 N 秒」（P1）

            if (textBlock == null)
            {
                // 首次正文到达：没有可校正的 Text 块（Timeline 为空、或末尾是已折叠的
                // Thinking / 已追加的 Tool 卡片）。创建新的 Text 块。
                // 此前加密模式下 onText 走本方法但 Timeline 为空时 early-return，
                // 致整段正文被丢弃、UI 不显示 AI 消息正文（仅 tool 卡片可见）。
                textBlock = new TimelineBlock
                {
                    Type = TimelineBlockType.Text,
                    TextContent = fullContent,
                    TextBuffer = new System.Text.StringBuilder(fullContent),
                    StreamingResponseRound = _streamingResponseRound
                };
                msg.Timeline.Add(textBlock);
            }
            else
            {
                // 校正：用完整正文覆盖流式逐字累积的内容。
                // 同时更新 TextContent/TextBuffer(增量渲染读 TextContent) 和
                // RawMarkdown/MarkdownBuffer(定稿 Rebuild 读 RawMarkdown)。
                textBlock.TextContent = fullContent;
                textBlock.TextBuffer = new System.Text.StringBuilder(fullContent);
            }
            msg.RawMarkdown = fullContent;
            msg.MarkdownBuffer = new System.Text.StringBuilder(fullContent);

            // 取消 pending 增量刷新，直接触发一次刷新让 UI 显示校正后的完整正文。
            CancelPendingIncrementalRefresh();
            FlushStreamingBuffers(msg);
            if (!TryIncrementalRefresh(vm, thinking: false))
                ScheduleRefresh(vm, false);

            WinAgent.Core.Services.AppLogger.Info(
                $"[STREAM] --- SETLASTTEXT len={fullContent.Length} timelineBlocks={msg.Timeline.Count}");
        }

        /// <summary>
        /// 用完整思考内容校正最后一条(assistant)消息当前 Thinking 块；若尚无 Thinking 块则创建之。
        /// 加密模式下 onReasoning 走本方法（而非 AppendThinking）：流式增量还原 SYN_N 后需
        /// 全量覆盖（还原会改写前文，不能纯追加），语义与 SetLastTextContent 对称。
        /// </summary>
        public void SetLastThinkingContent(string fullContent)
        {
            if (string.IsNullOrEmpty(fullContent)) return;
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;

            if (msg.Timeline == null) msg.Timeline = new List<TimelineBlock>();

            // 只在同一次 LLM 响应轮内复用 Thinking 卡。少数模型会在同一响应内
            // reasoning → content → reasoning 交错；此时不能因为中间出现 Text 就新建卡。
            TimelineBlock thinkingBlock = FindRoundThinkingBlock(msg.Timeline);

            if (thinkingBlock == null)
            {
                // 当前响应轮还没有 Thinking。若该轮已先输出 Text，则把 Thinking 插到轮首，
                // 与持久化/历史重载的 thinking → text 规范顺序保持一致。
                thinkingBlock = new TimelineBlock
                {
                    Type = TimelineBlockType.Thinking,
                    ThinkingContent = fullContent,
                    ThinkingExpanded = ThinkingStartsExpanded,
                    ThinkingStreaming = true,
                    TextBuffer = new System.Text.StringBuilder(fullContent),
                    StreamingResponseRound = _streamingResponseRound,
                    // 思考时长（P1 live-only，2026-10-05）：建卡记起点，CompleteRoundThinking 定稿差值
                    ThinkingStartedUtc = DateTime.UtcNow,
                    ThinkingLastDeltaUtc = DateTime.UtcNow
                };
                msg.Timeline.Insert(GetResponseRoundInsertIndex(msg.Timeline), thinkingBlock);
            }
            else
            {
                thinkingBlock.ThinkingContent = fullContent;
                thinkingBlock.TextBuffer = new System.Text.StringBuilder(fullContent);
                thinkingBlock.ThinkingLastDeltaUtc = DateTime.UtcNow;
                // 折叠直播行：思考流式进行中。
                // F-B 防复活（2026-10-22 自 源工程 同步）：同轮 Tool 块已存在 = 本轮思考
                // 阶段已越界（StreamingBatcher 迟到批等异常路径），内容照收但不再点亮——
                // 否则已定稿的卡会重新呼吸且再无熄灭信号；同轮只有 Text 块时仍点亮，
                // 那是真实的 reasoning→content→reasoning 交错。
                if (!RoundHasToolBlock(msg.Timeline))
                    thinkingBlock.ThinkingStreaming = true;
            }
            msg.ThinkingContent = fullContent;
            msg.ThinkingBuffer = new System.Text.StringBuilder(fullContent);

            CancelPendingIncrementalRefresh();
            FlushStreamingBuffers(msg);
            if (!TryIncrementalRefresh(vm, thinking: true))
                ScheduleRefresh(vm, false);
        }

        public void AppendStreamingChar(string chunk)
        {
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;

            // 拦截迟到 chunk：Finalize 之后 StreamingBatcher 仍可能投递残留 token(异步竞态)，
            // 这些 chunk 若被处理会把 IsStreaming 翻回 true，退化定稿的 RichTextBox。直接丢弃。
            if (_lastMessageFinalized) return;

            vm.IsStreaming = true;
            if (msg.Timeline == null) msg.Timeline = new List<TimelineBlock>();
            var last = msg.Timeline.Count > 0 ? msg.Timeline[msg.Timeline.Count - 1] : null;
            if (last?.Type == TimelineBlockType.Text)
            {
                // 继续累积答案正文。用 StringBuilder，避免每 chunk 的 string += 拷贝(O(n²))。
                if (msg.MarkdownBuffer == null)
                    msg.MarkdownBuffer = new System.Text.StringBuilder(msg.RawMarkdown ?? string.Empty);
                msg.MarkdownBuffer.Append(chunk);
                if (last.TextBuffer == null)
                    last.TextBuffer = new System.Text.StringBuilder(last.TextContent ?? string.Empty);
                last.TextBuffer.Append(chunk);
            }
            else
            {
                // Transitioning away from a Thinking block (thinking phase just
                // finished) → stop the live title line, then auto-collapse the
                // card so the live stream that was visible during reasoning
                // folds away once the answer begins. 思考卡可能位于同轮 Text 前，
                // 因此按响应轮查找而不是只看 Timeline 末尾。
                CompleteRoundThinking(msg.Timeline);
                GetLiveView(vm)?.RefreshThinkingTitles();   // 思考时长定稿后就地补「· 持续了 N 秒」（P1）
                // 答案正文阶段开始：RawMarkdown 只跟踪答案(不含思考)，缓冲需重置为新阶段起点，
                // 不能复用 thinking 阶段累积的 MarkdownBuffer。
                msg.MarkdownBuffer = new System.Text.StringBuilder(chunk);
                msg.Timeline.Add(new TimelineBlock
                {
                    Type = TimelineBlockType.Text,
                    TextContent = chunk,
                    TextBuffer = new System.Text.StringBuilder(chunk),
                    StreamingResponseRound = _streamingResponseRound
                });
            }

            // Respect ChatStreamRefreshIntervalMs on the main text path: keep
            // accumulating chunks, then flush and render once per timer tick.
            if (ScheduleIncrementalRefresh(vm, thinking: false))
                return;
            FlushStreamingBuffers(msg);
            // 诊断：测量正文 chunk 同步处理总耗时(含 TryIncrementalRefresh + ScrollToEnd)
            long _diagChunkStart = PerfDiagnosticsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            // 增量路径：TryIncrementalRefresh 内部判断结构是否变化——
            // 只是最后一块增长 → 增量；结构变化或无法增量 → 触发 Rebuild。
            if (TryIncrementalRefresh(vm, thinking: false))
            {
                long _diagMs = PerfDiagnosticsEnabled ? (System.Diagnostics.Stopwatch.GetTimestamp() - _diagChunkStart) * 1000 / System.Diagnostics.Stopwatch.Frequency : 0;
                if (PerfDiagnosticsEnabled && _diagMs >= 8 && (_diagChunkCount++ % 10) == 0)
                    WinAgent.Core.Services.AppLogger.Info($"[ChunkMs] 同步处理耗时={_diagMs}ms chunkLen={chunk?.Length ?? 0}");
                return;
            }

            ScheduleRefresh(vm, false);
        }

        public void AppendThinking(string chunk)
        {
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;

            // 拦截迟到 reasoning chunk(同 AppendStreamingChar 原理)。
            if (_lastMessageFinalized) return;

            vm.IsStreaming = true;
            // 思考内容用独立的 StringBuilder 累积(与正文缓冲分开，避免相互污染)。
            if (msg.ThinkingBuffer == null)
                msg.ThinkingBuffer = new System.Text.StringBuilder(msg.ThinkingContent ?? string.Empty);
            msg.ThinkingBuffer.Append(chunk);

            if (msg.Timeline == null) msg.Timeline = new List<TimelineBlock>();
            var thinkingBlock = FindRoundThinkingBlock(msg.Timeline);
            if (thinkingBlock != null)
            {
                if (thinkingBlock.TextBuffer == null)
                    thinkingBlock.TextBuffer = new System.Text.StringBuilder(thinkingBlock.ThinkingContent ?? string.Empty);
                thinkingBlock.TextBuffer.Append(chunk);
                thinkingBlock.ThinkingLastDeltaUtc = DateTime.UtcNow;
                // 折叠直播行：思考流式进行中（标题行实时显示当前输出行）。
                // F-B 防复活（2026-10-22 自 源工程 同步）：同轮 Tool 块已存在 = 本轮思考
                // 阶段已越界（StreamingBatcher 迟到批等异常路径），内容照收但不再点亮——
                // 否则已定稿的卡会重新呼吸且再无熄灭信号；同轮只有 Text 块时仍点亮，
                // 那是真实的 reasoning→content→reasoning 交错。
                if (!RoundHasToolBlock(msg.Timeline))
                    thinkingBlock.ThinkingStreaming = true;
            }
            else
            {
                var newBlock = new TimelineBlock
                {
                    Type = TimelineBlockType.Thinking,
                    ThinkingContent = chunk,
                    ThinkingExpanded = ThinkingStartsExpanded,
                    ThinkingStreaming = true,
                    TextBuffer = new System.Text.StringBuilder(chunk),
                    StreamingResponseRound = _streamingResponseRound,
                    // 思考时长（P1 live-only，2026-10-05）：建卡记起点，CompleteRoundThinking 定稿差值
                    ThinkingStartedUtc = DateTime.UtcNow,
                    ThinkingLastDeltaUtc = DateTime.UtcNow
                };
                msg.Timeline.Insert(GetResponseRoundInsertIndex(msg.Timeline), newBlock);
            }
            // Thinking uses the same host-level gate before the inner TextBox
            // throttler, so both sliders have visible effect under load.
            if (ScheduleIncrementalRefresh(vm, thinking: true))
                return;
            FlushStreamingBuffers(msg);
            if (TryIncrementalRefresh(vm, thinking: true))
                return;

            ScheduleRefresh(vm, false);
        }

        // P0 增量刷新：找到当前可见的 ChatMessageView，进入流式模式并增量更新。
        // 由 ChatMessageView 用结构指纹判断：结构未变 → 增量返回 true；结构变化/首帧/无法增量 → 返回 false，
        // 调用方据此触发 Rebuild。这样"新增卡片/正文"不会被增量路径吞掉。
        private bool ScheduleIncrementalRefresh(ChatMessageViewModel vm, bool thinking)
        {
            if (vm == null) return false;

            if (_pendingIncrementalVm != null &&
                ReferenceEquals(_pendingIncrementalVm, vm) &&
                _pendingIncrementalThinking == thinking)
            {
                return true;
            }

            if (_pendingIncrementalVm != null)
                FlushPendingIncrementalRefresh();

            int interval = GetStreamingRefreshIntervalMs(_appearance);
            var view = GetLiveView(vm);
            if (interval <= 0 || view == null || !view.IsStreamingActive)
            {
                FlushIncrementalRefresh(vm, thinking);
                return true;
            }

            _pendingIncrementalVm = vm;
            _pendingIncrementalThinking = thinking;
            _incrementalTimer.Interval = TimeSpan.FromMilliseconds(interval);
            if (!_incrementalTimer.IsEnabled)
                _incrementalTimer.Start();
            return true;
        }

        private void FlushPendingIncrementalRefresh()
        {
            var vm = _pendingIncrementalVm;
            bool thinking = _pendingIncrementalThinking;
            _pendingIncrementalVm = null;
            _pendingIncrementalThinking = false;
            if (vm != null)
                FlushIncrementalRefresh(vm, thinking);
        }

        private void CancelPendingIncrementalRefresh()
        {
            _incrementalTimer.Stop();
            _pendingIncrementalVm = null;
            _pendingIncrementalThinking = false;
        }

        private void FlushIncrementalRefresh(ChatMessageViewModel vm, bool thinking)
        {
            if (vm?.Message == null) return;

            FlushStreamingBuffers(vm.Message);
            long _diagChunkStart = PerfDiagnosticsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            if (TryIncrementalRefresh(vm, thinking))
            {
                long _diagMs = PerfDiagnosticsEnabled ? (System.Diagnostics.Stopwatch.GetTimestamp() - _diagChunkStart) * 1000 / System.Diagnostics.Stopwatch.Frequency : 0;
                if (PerfDiagnosticsEnabled && _diagMs >= 8 && (_diagChunkCount++ % 10) == 0)
                    WinAgent.Core.Services.AppLogger.Info($"[ChunkMs] sync={_diagMs}ms");
                return;
            }

            ScheduleRefresh(vm, false);
        }

        private bool TryIncrementalRefresh(ChatMessageViewModel vm, bool thinking)
        {
            var view = GetLiveView(vm);
            if (view == null)
            {
                if (PerfDiagnosticsEnabled)
                    WinAgent.Core.Services.AppLogger.Info("[Incr] GetLiveView returned null");
                return false;
            }
            if (!view.IsStreamingActive)
            {
                // 首次进入：进入流式模式并触发一次 Rebuild 构建增量渲染器/登记 TextBox。
                view.SetStreamingMode(true);
                FlushStreamingBuffers(vm.Message);
                vm.Touch();
                ScrollToEnd();
                return true;
            }
            bool handled = view.TryApplyStreamingIncrement(thinking);
            if (handled) ScrollToEnd();
            return handled;
        }

        // 通过 ItemContainerGenerator 取得某 ViewModel 对应的已生成 ChatMessageView。
        private ChatMessageView GetLiveView(ChatMessageViewModel vm)
        {
            if (vm == null || _messages.Count == 0) return null;
            int idx = _messages.IndexOf(vm);
            if (idx < 0) return null;
            var container = _listBox.ItemContainerGenerator.ContainerFromIndex(idx) as System.Windows.Controls.ListBoxItem;
            if (container == null) return null;
            // DataTemplate 根是 ChatMessageView(Border)；ContentPresenter 在 template 下。
            var presenter = FindVisualChild<System.Windows.Controls.ContentPresenter>(container);
            if (presenter == null) return null;
            return VisualTreeHelper.GetChild(presenter, 0) as ChatMessageView;
        }

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed) return typed;
                var result = FindVisualChild<T>(child);
                if (result != null) return result;
            }
            return null;
        }

        // 把流式 StringBuilder 缓冲一次性 ToString() 写回字符串属性，供 Rebuild 读取。
        // 只在刷新前调用一次，而不是每 chunk 都拷贝。
        // 2026-10-01 长度守卫：流式缓冲是 append-only（权威覆盖路径 SetLastTextContent/
        // SetLastThinkingContent 均成对替换 buffer 实例并直接写回字符串属性，无原地改写），
        // 长度未变 = 内容未变 → 跳过 ToString。此前每 tick 对全文/全部 Timeline 块无差别物化，
        // 长回复每秒数 MB 的 UI 线程 Gen0 垃圾（GC 停顿=周期性顿挫的主源）。
        private static void FlushStreamingBuffers(MessageItem msg)
        {
            if (msg == null) return;
            // MarkdownBuffer → RawMarkdown，ThinkingBuffer → ThinkingContent，各自独立写回。
            if (msg.MarkdownBuffer != null && msg.MarkdownBuffer.Length != (msg.RawMarkdown?.Length ?? -1))
                msg.RawMarkdown = msg.MarkdownBuffer.ToString();
            if (msg.ThinkingBuffer != null && msg.ThinkingBuffer.Length != (msg.ThinkingContent?.Length ?? -1))
                msg.ThinkingContent = msg.ThinkingBuffer.ToString();
            if (msg.Timeline != null)
            {
                foreach (var block in msg.Timeline)
                {
                    if (block.TextBuffer == null) continue;
                    if (block.Type == TimelineBlockType.Thinking)
                    {
                        if (block.TextBuffer.Length != (block.ThinkingContent?.Length ?? -1))
                            block.ThinkingContent = block.TextBuffer.ToString();
                    }
                    else
                    {
                        if (block.TextBuffer.Length != (block.TextContent?.Length ?? -1))
                            block.TextContent = block.TextBuffer.ToString();
                    }
                }
            }
        }

        public void AppendTimelineTool(string callId, string name, string arguments = null)
        {
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;

            // 拦截 Finalize 之后迟到的 tool 事件(理论上不会发生，但防御性拦截保持状态一致)。
            if (_lastMessageFinalized) return;

            string culture = _appearance?.UiCulture ?? "en";
            string displayName = ToolDisplayResolver.ResolveToolTitle(name, culture);

            if (msg.Timeline == null) msg.Timeline = new List<TimelineBlock>();
            // If a Thinking block was streaming just before this tool call, the
            // reasoning phase is done → stop the live title line, then
            // auto-collapse the card (unless the "always" expand mode keeps it
            // open; "collapsed" blocks are already folded, so the write is a
            // no-op).
            var last = msg.Timeline.Count > 0 ? msg.Timeline[msg.Timeline.Count - 1] : null;
            CompleteRoundThinking(msg.Timeline);
            GetLiveView(vm)?.RefreshThinkingTitles();   // 思考时长定稿后就地补「· 持续了 N 秒」（P1）

            // 连续同名工具调用不再合并（2026-09-30 用户定稿：不显示 ×N，各次调用独立成卡）——
            // 原逻辑把相邻同名调用并入上一张卡追加"第 N 次"，已整体移除。

            msg.Timeline.Add(new TimelineBlock
            {
                Type = TimelineBlockType.Tool,
                ToolName = name,
                ToolCallId = callId,
                ToolDisplayName = displayName,
                ToolArguments = arguments,
                ToolStatus = "running",
                ToolExpanded = ToolStartsExpanded,
                StreamingResponseRound = _streamingResponseRound
            });

            if (msg.ToolCalls == null) msg.ToolCalls = new List<ToolCallItem>();
            msg.ToolCalls.Add(new ToolCallItem
            {
                Name = name,
                DisplayName = displayName,
                Arguments = arguments,
                Status = "running",
                Expanded = false,
                MarkdownOffset = msg.RawMarkdown?.Length ?? 0
            });

            // 优先增量追加：tool 卡片是纯新增 block，已有块不变。
            // 走 TryIncrementalRefresh → CanAppendNewBlocks → AppendNewBlocks，
            // 只把新 tool 卡片 append 进 body StackPanel，避免全量 Rebuild。
            // 增量失败（结构变化/首帧/thinking 折叠等）才走 ScheduleRefresh 兜底。
            CancelPendingIncrementalRefresh();
            FlushStreamingBuffers(msg);
            vm.IsStreaming = true;
            if (!TryIncrementalRefresh(vm, thinking: false))
                ScheduleRefresh(vm, true);
        }

        public void NotifyAfterRenderPasses(Action callback, int frameCount = 2)
        {
            if (callback == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => NotifyAfterRenderPasses(callback, frameCount)),
                    DispatcherPriority.Render);
                return;
            }

            int remainingFrames = Math.Max(1, frameCount);
            bool completed = false;
            EventHandler? renderingHandler = null;
            DispatcherTimer? fallbackTimer = null;

            Action complete = () =>
            {
                if (completed) return;
                completed = true;
                if (renderingHandler != null)
                    CompositionTarget.Rendering -= renderingHandler;
                if (fallbackTimer != null)
                    fallbackTimer.Stop();
                callback();
            };

            renderingHandler = (s, e) =>
            {
                remainingFrames--;
                if (remainingFrames <= 0)
                    Dispatcher.BeginInvoke(complete, DispatcherPriority.ApplicationIdle);
            };

            fallbackTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };
            fallbackTimer.Tick += (s, e) => complete();

            CompositionTarget.Rendering += renderingHandler;
            fallbackTimer.Start();
            InvalidateVisual();
        }

        public void UpdateLastTimelineTool(string result, bool isError)
        {
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;

            // 拦截 Finalize 之后迟到的 tool 结果更新(防御性，保持已定稿消息状态稳定)。
            if (_lastMessageFinalized) return;

            var tb = msg.Timeline?.LastOrDefault(b => b.Type == TimelineBlockType.Tool);
            ApplyToolResultToBlock(vm, msg, tb, result, isError, -1);
        }

        /// <summary>
        /// 按 CallId 把工具结果路由到对应的卡（并行工具调用的完成路径，方案 C4）：
        /// 并行段乱序完成时"最后一张工具卡"不再是本调用——必须按 id 定位。
        /// 无 id / 找不到块时退回 UpdateLastTimelineTool 的旧行为。
        /// </summary>
        public void UpdateTimelineTool(string callId, string result, bool isError)
        {
            if (string.IsNullOrEmpty(callId)) { UpdateLastTimelineTool(result, isError); return; }
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;
            if (_lastMessageFinalized) return;

            TimelineBlock tb = null;
            var toolBlocks = new List<TimelineBlock>();
            if (msg.Timeline != null)
                foreach (var b in msg.Timeline)
                    if (b.Type == TimelineBlockType.Tool) toolBlocks.Add(b);
            foreach (var b in toolBlocks)
                if (string.Equals(b.ToolCallId, callId, StringComparison.OrdinalIgnoreCase)) { tb = b; break; }
            if (tb == null) { UpdateLastTimelineTool(result, isError); return; }
            // ToolCalls 镜像与工具块按序对齐时更新对应项，否则只更新时间线卡（镜像留旧值无害）。
            int idx = -1;
            if (msg.ToolCalls != null && msg.ToolCalls.Count == toolBlocks.Count)
                idx = toolBlocks.IndexOf(tb);
            ApplyToolResultToBlock(vm, msg, tb, result, isError, idx);
        }

        private void ApplyToolResultToBlock(ChatMessageViewModel vm, MessageItem msg, TimelineBlock tb, string result, bool isError, int toolCallIndex)
        {
            ToolSubCall activeSub = null;
            if (tb != null)
            {
                if (tb.IsToolGroup)
                {
                    // 合并组：结果写入组内最后一次仍在执行的调用（工具顺序执行 → 即当前调用）。
                    for (int i = tb.ToolSubCalls.Count - 1; i >= 0; i--)
                    {
                        if (string.Equals(tb.ToolSubCalls[i].Status, "running", StringComparison.OrdinalIgnoreCase))
                        {
                            activeSub = tb.ToolSubCalls[i];
                            break;
                        }
                    }
                    if (activeSub == null)
                        activeSub = tb.ToolSubCalls[tb.ToolSubCalls.Count - 1];
                    activeSub.Status = isError ? "error" : "ok";
                    activeSub.Result = TrimToolResult(result);
                    // 聚合组状态：任一 error → error；仍有执行中 → running；全部完成 → ok。
                    // ToolResult 镜像最新一次调用的结果，进度路径(TryUpdateToolResult)沿用该字段。
                    tb.ToolStatus = TimelineBlock.AggregateToolStatus(tb.ToolSubCalls);
                    tb.ToolResult = activeSub.Result;
                }
                else
                {
                    tb.ToolStatus = isError ? "error" : "ok";
                    tb.ToolResult = TrimToolResult(result);
                }
                // auto 模式：执行时展开的卡片完成后自动折叠（用户手动切换过展开态则尊重用户）。
                if (ToolCollapsesOnDone && tb.ToolExpanded && !tb.ToolExpandUserToggled)
                    tb.ToolExpanded = false;
            }

            if (msg.ToolCalls != null && msg.ToolCalls.Count > 0)
            {
                var idx = toolCallIndex >= 0 && toolCallIndex < msg.ToolCalls.Count ? toolCallIndex : msg.ToolCalls.Count - 1;
                var tool = msg.ToolCalls[idx];
                tool.Status = isError ? "error" : "ok";
                tool.ResultBody = TrimToolResult(result);
            }

            // 增量更新：直接写回已登记的 tool 结果 TextBox，不触发全量 Rebuild。
            // 多工具调用时(如13个工具)，每个结果都全量 Rebuild 会重建所有卡片+重置正文渲染器，
            // 累计开销巨大且导致正文停顿。增量更新只改一个 TextBox 的 Text，O(1)。
            var view = GetLiveView(vm);
            // depute 卡：报告落地前先收掉与报告重复的尾帧文本子行（同一内容的残缺复读，
            // 2026-10-04 用户反馈"内容/结论被结论遮挡"）；数据+UI 同步，避免 Rebuild 复活。
            if (tb != null && tb.SubAgentChildren != null)
                view?.TryCollapseSubAgentReportEcho(tb, tb.ToolResult);
            bool updated = tb != null && tb.IsToolGroup
                ? view != null && view.TryCompleteToolSubCall(tb, activeSub, activeSub != null ? activeSub.Result : null, isError)
                : view != null && view.TryUpdateToolResult(tb, tb?.ToolResult);
            // auto 完成折叠的视觉同步：卡片已渲染时用注册的展开 setter 就地收起
            // （内部含视口锚定，与手动点击同路径）；未渲染或注册失效则退回全量 Rebuild 兜底。
            if (updated && ToolCollapsesOnDone && !tb.ToolExpandUserToggled && !tb.ToolExpanded)
                updated = TryProgrammaticExpand(view, tb, false);
            if (updated)
            {
                ScrollToEnd();
                return;
            }

            // 兜底：tool 卡片尚未渲染(首帧/字典里没有)，全量 Rebuild。
            ScheduleRefresh(vm, true);
        }

        /// <summary>
        /// 程序化切换卡片展开态（与手动点击同路径，含视口锚定），并把 ToolExpandUserToggled
        /// 回置 false：展开 setter 的回调会把它置 true，而 auto 模式的"执行时展开/完成时折叠"
        /// 周期全靠程序化切换驱动——合并组卡片跨多次调用复用，该标记必须只反映真实用户点击。
        /// </summary>
        private static bool TryProgrammaticExpand(ChatMessageView view, TimelineBlock block, bool expanded)
        {
            if (view == null || block == null) return false;
            if (!view.TrySetBlockExpanded(block, expanded)) return false;
            block.ToolExpandUserToggled = false;
            return true;
        }

        // ── 方案三：子智能体嵌套实时时间线（2026-09-14）──
        // 事件 → 定位最后一条消息中的 depute 工具卡 → 变更 SubAgentChildren/Summary →
        // view 增量接口就地更新（未渲染则全量刷新兜底）。红线：子事件只进 depute 卡内部，
        // 绝不进主时间线顶层；迟到/找不到目标卡即丢弃。
        public void UpdateSubAgentTimeline(Core.Agent.SubAgentEvent evt)
        {
            if (evt == null) return;
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant || _lastMessageFinalized) return;
            // 事件路由（2026-10-02 修复）：按 CallId 精确路由到发起本次子 run 的 depute 卡——
            // 同一轮消息里连发多个委派时，LastOrDefault-by-name 会把所有子的事件灌进最后一张卡
            // （会话 113 实测：4 委派串卡）。无 CallId 时退回旧行为（兼容理论上的迟到/老事件）。
            TimelineBlock block = null;
            if (!string.IsNullOrEmpty(evt.CallId))
                block = msg.Timeline?.LastOrDefault(b => b.Type == TimelineBlockType.Tool
                    && string.Equals(b.ToolCallId, evt.CallId, StringComparison.OrdinalIgnoreCase));
            if (block == null)
                block = msg.Timeline?.LastOrDefault(b => b.Type == TimelineBlockType.Tool
                    && WinAgent.Core.Tools.SubAgentTools.IsDeputeTool(b.ToolName));
            if (block == null) return;   // 迟到事件/卡片已不在：安全丢弃

            // 首个事件初始化嵌套区；默认折叠成一行直播（用户定稿 2026-09-14：同思考卡折叠直播行，
            // 手动展开后才是子会话面板）。用户此前手动切换过展开态则尊重。
            if (block.SubAgentChildren == null)
            {
                block.SubAgentChildren = new List<TimelineBlock>();
                block.SubAgentSummary = "子智能体探索中…";
                if (!block.ToolExpandUserToggled) block.ToolExpanded = false;
            }

            TimelineBlock target = null;
            bool appendTarget = false;
            string live = null;
            switch (evt.Kind)
            {
                case Core.Agent.SubAgentEventKind.RoundStart:
                    // 用户定稿（2026-09-14）：不播"思考中…"占位文案——直播行/摘要保留上一活动状态，
                    // 思考内容到达后由 ReasoningDelta 的尾行直播接管。
                    break;

                case Core.Agent.SubAgentEventKind.ToolStart:
                    target = new TimelineBlock
                    {
                        Type = TimelineBlockType.Tool,
                        ToolName = evt.ToolName,
                        ToolDisplayName = SubAgentToolTitle(evt.ToolName),
                        ToolArguments = evt.ArgsDigest,
                        ToolStatus = "running",
                    };
                    block.SubAgentChildren.Add(target);
                    appendTarget = true;
                    live = SubAgentToolTitle(evt.ToolName);
                    block.SubAgentSummary = live + "…";
                    break;

                case Core.Agent.SubAgentEventKind.ToolDone:
                    target = FindSubAgentRunningTool(block.SubAgentChildren, evt.ToolName);
                    if (target != null)
                    {
                        target.ToolStatus = evt.IsError ? "error" : "ok";
                        // 用户反馈（2026-09-14）：子工具卡正文与正常工具卡同形——放结果摘要（UI 视图
                        // 已还原 SYN_N），无内容时才退回纯耗时。
                        target.ToolResult = !string.IsNullOrEmpty(evt.ResultDigest)
                            ? evt.ResultDigest
                            : evt.ElapsedMs + "ms";
                    }
                    // 用户定稿（2026-09-14）：直播行不播报轮次，直接内嵌当前活动（本地化显示名）
                    live = SubAgentToolTitle(evt.ToolName)
                         + (evt.IsError ? " ✗" : " ✓") + evt.ElapsedMs + "ms";
                    block.SubAgentSummary = live;
                    break;

                case Core.Agent.SubAgentEventKind.TextDelta:
                    target = AppendSubAgentStreamChild(block.SubAgentChildren, evt.Text, false, out appendTarget);
                    live = "输出 …" + SubAgentLiveTail(target.TextContent);
                    break;

                case Core.Agent.SubAgentEventKind.ReasoningDelta:
                    target = AppendSubAgentStreamChild(block.SubAgentChildren, evt.Text, true, out appendTarget);
                    live = "思考 …" + SubAgentLiveTail(target.ThinkingContent);
                    break;

                case Core.Agent.SubAgentEventKind.Finished:
                    block.SubAgentSummary = evt.Summary ?? "子智能体结束";
                    foreach (var c in block.SubAgentChildren)
                        if (c.Type == TimelineBlockType.Tool && string.Equals(c.ToolStatus, "running", StringComparison.OrdinalIgnoreCase))
                            c.ToolStatus = "ok";   // 防御性定格
                    live = block.SubAgentSummary;
                    break;
            }

            var view = GetLiveView(vm);
            // 折叠直播行：记录并按需显示（卡片展开时 view 内部自动不显示）；
            // live 为 null（RoundStart 不产占位文案）时跳过——否则会把上一活动行隐藏。
            if (live != null)
                view?.UpdateSubAgentLiveLine(block, live);

            bool updated;
            if (evt.Kind == Core.Agent.SubAgentEventKind.RoundStart || evt.Kind == Core.Agent.SubAgentEventKind.Finished)
                updated = view != null && view.TrySetSubAgentSummary(block, block.SubAgentSummary);
            else if (target == null)
                updated = false;
            else if (appendTarget)
                updated = view != null && view.TryAppendSubAgentChild(block, target);
            else if (target.Type == TimelineBlockType.Tool)
                updated = view != null && view.TryUpdateToolResult(target, target.ToolResult);   // 复用工具卡增量路径
            else
                updated = view != null && view.TryUpdateSubAgentChild(target);

            if (updated) { ScrollToEnd(); return; }
            ScheduleRefresh(vm, true);
        }

        /// <summary>子智能体直播行/摘要的工具名：本地化显示名（与正常工具卡同源），解析失败回落去前缀短名。</summary>
        private string SubAgentToolTitle(string name)
        {
            var title = ToolDisplayResolver.ResolveToolTitle(name, _appearance?.UiCulture ?? "en");
            return string.IsNullOrEmpty(title) ? ChatMessageView.SubAgentShortToolName(name) : title;
        }

        /// <summary>直播行尾部片段（去换行，取末 40 字符，码点安全）。</summary>
        private static string SubAgentLiveTail(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var t = s.Replace("\r", " ").Replace("\n", " ");
            if (t.Length <= 40) return t;
            int start = t.Length - 40;
            if (char.IsHighSurrogate(t[start])) start++;
            return t.Substring(start);
        }

        /// <summary>找子时间线中该工具名最后一个仍在执行的行（找不到回退最后一个同名行）。</summary>
        private static TimelineBlock FindSubAgentRunningTool(List<TimelineBlock> children, string toolName)
        {
            if (children == null) return null;
            TimelineBlock fallback = null;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                var c = children[i];
                if (c.Type != TimelineBlockType.Tool) continue;
                if (!string.Equals(c.ToolName, toolName, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(c.ToolStatus, "running", StringComparison.OrdinalIgnoreCase)) return c;
                if (fallback == null) fallback = c;
            }
            return fallback;
        }

        /// <summary>
        /// 文本/思考增量：末块类型匹配则续接，否则新建子块。isNew 指示是否新建（决定走追加还是就地更新）。
        /// </summary>
        private static TimelineBlock AppendSubAgentStreamChild(List<TimelineBlock> children, string text, bool isThinking, out bool isNew)
        {
            isNew = false;
            var want = isThinking ? TimelineBlockType.Thinking : TimelineBlockType.Text;
            var last = children.Count > 0 ? children[children.Count - 1] : null;
            if (last == null || last.Type != want)
            {
                last = new TimelineBlock { Type = want };
                children.Add(last);
                isNew = true;
            }
            if (isThinking) last.ThinkingContent = (last.ThinkingContent ?? "") + (text ?? "");
            else last.TextContent = (last.TextContent ?? "") + (text ?? "");
            return last;
        }

        public void UpdateLastTimelineToolProgress(string progress)
        {
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant || _lastMessageFinalized) return;

            var tb = msg.Timeline?.LastOrDefault(b => b.Type == TimelineBlockType.Tool);
            if (tb == null) return;
            if (tb.IsToolGroup)
            {
                // 合并组：进度落到组内最新一次调用（当前正在执行的那次）。
                var sub = tb.ToolSubCalls[tb.ToolSubCalls.Count - 1];
                if (sub != null) sub.Result = progress ?? "";
            }
            tb.ToolResult = progress ?? "";

            if (msg.ToolCalls != null && msg.ToolCalls.Count > 0)
                msg.ToolCalls[msg.ToolCalls.Count - 1].ResultBody = tb.ToolResult;

            var view = GetLiveView(vm);
            if (view != null && view.TryUpdateToolResult(tb, tb.ToolResult))
            {
                ScrollToEnd();
                return;
            }
            ScheduleRefresh(vm, true);
        }

        /// <summary>轮定稿统计行（会话统计 P1）：给当前最后一条 assistant 消息卡追加 Stats 块。
        /// 在 FinalizeLastMessage 之后调用——不能用流式追加路径的 _lastMessageFinalized 早退守卫
        ///（那是拦迟到 chunk 的，此处恰在定稿后），直接改模型走 ScheduleRefresh 全量重建。
        /// 与回放同构：HistoryMessageBuilder 从持久化 stats 块重建同样的 Stats 块。</summary>
        public void AppendTurnStats(string text, WinAgent.Core.Agent.TurnStats metrics)
        {
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;
            if (msg.Timeline == null) msg.Timeline = new List<TimelineBlock>();
            msg.Timeline.Add(new TimelineBlock
            {
                Type = TimelineBlockType.Stats,
                StatsText = text,
                StatsMetrics = metrics
            });
            ScheduleRefresh(vm, true);
            ScrollToEnd();
        }

        /// <summary>todo_write 清单块（P2）：最后一条 assistant 消息里每轮至多一块——
        /// 已有 Todo 块则原位替换 TodoItems，无则追加。刷新一律走 ScheduleRefresh(vm, true)
        /// 全量重建（原位替换不改块引用，纯追加判定的增量刷新会静默 no-op——评审 A）；
        /// todo_write 低频，全量重建代价可接受。</summary>
        public void UpdateTodoBlock(List<TodoItem> items)
        {
            var vm = GetLastViewModel();
            var msg = vm?.Message;
            if (msg == null || msg.Role != MessageRole.Assistant) return;
            if (msg.Timeline == null) msg.Timeline = new List<TimelineBlock>();
            TimelineBlock existing = null;
            for (int i = msg.Timeline.Count - 1; i >= 0; i--)
                if (msg.Timeline[i].Type == TimelineBlockType.Todo) { existing = msg.Timeline[i]; break; }
            if (existing != null) existing.TodoItems = items;
            else msg.Timeline.Add(new TimelineBlock { Type = TimelineBlockType.Todo, TodoItems = items });
            ScheduleRefresh(vm, true);
            ScrollToEnd();
        }

        public void FinalizeLastMessage()
        {
            var vm = GetLastViewModel();
            if (vm == null) return;
            vm.IsStreaming = false;
            // 标记已定稿：拦截 StreamingBatcher 迟到投递的 chunk(它们会在 Finalize 之后到达，
            // 把 IsStreaming 翻回 true → Rebuild 把 RichTextBox 退化成 TextBlock → 文字选不中)。
            _lastMessageFinalized = true;
            CancelPendingIncrementalRefresh();
            // 流式结束：先把缓冲写回字符串属性(ScheduleRefresh 内部会做)，再清空缓冲，
            // 之后这条消息回归纯字符串模型(持久化/重渲染都只看字符串属性)。
            FlushStreamingBuffers(vm.Message);
            // 定稿：所有 thinking 直播行停止(标题恢复"思考")。
            // 覆盖"消息以 thinking 结尾、无正文/工具触发阶段切换"的边缘情况。
            if (vm.Message?.Timeline != null)
            {
                foreach (var b in vm.Message.Timeline)
                {
                    if (b?.Type == TimelineBlockType.Thinking)
                        b.ThinkingStreaming = false;
                }
            }
            ClearStreamingBuffers(vm.Message);
            // 退出增量流式路径 → 触发 Rebuild 用全量 markdown 渲染定稿(代码块/表格等最终格式)。
            var view = GetLiveView(vm);
            if (view != null) view.SetStreamingMode(false);
            vm.Touch();
            ScrollToEnd();
            ScrollToEndAfterFinalize();
        }

        private TimelineBlock FindRoundThinkingBlock(List<TimelineBlock> timeline)
        {
            if (timeline == null) return null;
            for (int i = 0; i < timeline.Count; i++)
            {
                var block = timeline[i];
                if (block?.Type == TimelineBlockType.Thinking
                    && block.StreamingResponseRound == _streamingResponseRound)
                {
                    return block;
                }
            }
            return null;
        }

        private int GetResponseRoundInsertIndex(List<TimelineBlock> timeline)
        {
            if (timeline == null || timeline.Count == 0) return 0;
            for (int i = 0; i < timeline.Count; i++)
            {
                if (timeline[i]?.StreamingResponseRound == _streamingResponseRound)
                    return i;
            }
            return timeline.Count;
        }

        private void CompleteRoundThinking(List<TimelineBlock> timeline)
        {
            if (timeline == null) return;
            for (int i = 0; i < timeline.Count; i++)
            {
                var block = timeline[i];
                // F-C（2026-10-22 自 源工程 同步）：收尾所有 ≤ 当前轮的流式思考块（原仅 == 当前轮）。
                // 兜底清扫跨轮遗留的孤儿卡/被迟到批复活的卡——正常路径不会出现轮号
                // ≤ 当前且仍在流式的块，多扫零成本。已完成(ThinkingStreaming=false)的块
                // 跳过：不重算时长、不二次折叠（用户可能在两次调用间手动展开过）。
                if (block?.Type != TimelineBlockType.Thinking
                    || block.StreamingResponseRound > _streamingResponseRound
                    || !block.ThinkingStreaming)
                {
                    continue;
                }
                block.ThinkingStreaming = false;
                // 思考时长定稿（P1 live-only，2026-10-05）：只记一次（同轮 content/reasoning
                // 交错时 CompleteRoundThinking 可被多次调用，以首考为准）。
                if (block.ThinkingStartedUtc != null && block.ThinkingDurationMs == null)
                {
                    // F-D（2026-10-22）跨轮收尾时长保真：孤儿卡被拖到后续轮才收尾时，
                    // 用最后一个思考 chunk 的到达时刻结算——不把中间等待下一轮 LLM
                    // 请求的空闲计入"思考时长"。当前轮收尾仍用 now（与旧行为一致）。
                    var end = block.StreamingResponseRound < _streamingResponseRound
                        && block.ThinkingLastDeltaUtc != null
                            ? block.ThinkingLastDeltaUtc.Value
                            : DateTime.UtcNow;
                    block.ThinkingDurationMs = Math.Max(0,
                        (int)(end - block.ThinkingStartedUtc.Value).TotalMilliseconds);
                }
                if (block.ThinkingExpanded && !ThinkingStaysExpanded)
                    block.ThinkingExpanded = false;
            }
        }

        /// <summary>timeline 中是否仍有流式中的思考块（F-A：轮号推进前探测孤儿卡，
        /// 正常轮已收尾时零动作）。</summary>
        private static bool HasStreamingThinking(List<TimelineBlock> timeline)
        {
            if (timeline == null) return false;
            for (int i = 0; i < timeline.Count; i++)
            {
                var b = timeline[i];
                if (b != null && b.Type == TimelineBlockType.Thinking && b.ThinkingStreaming)
                    return true;
            }
            return false;
        }

        /// <summary>当前响应轮是否已出现 Tool 块（F-B 防复活判定）。思考卡插在轮首、
        /// 工具卡按时间顺序追加——同轮 Tool 块存在即意味着思考阶段已越界，其后到达的
        /// reasoning 只能是 StreamingBatcher 迟到批等异常路径。</summary>
        private bool RoundHasToolBlock(List<TimelineBlock> timeline)
        {
            if (timeline == null) return false;
            for (int i = 0; i < timeline.Count; i++)
            {
                var b = timeline[i];
                if (b != null && b.Type == TimelineBlockType.Tool
                    && b.StreamingResponseRound == _streamingResponseRound)
                    return true;
            }
            return false;
        }

        private static void ClearStreamingBuffers(MessageItem msg)
        {
            if (msg == null) return;
            msg.MarkdownBuffer = null;
            msg.ThinkingBuffer = null;
            if (msg.Timeline != null)
            {
                foreach (var block in msg.Timeline)
                    block.TextBuffer = null;
            }
        }

        public void ClearMessages()
        {
            _pendingRefresh.Clear();
            _streamTimer.Stop();
            CancelPendingIncrementalRefresh();
            _messages.Clear();
            UpdateVirtualization();   // 空列表回落非虚拟化原路径
            _hasMoreOlder = false;    // 历史分页窗状态整体复位（评审B-6：含游标）
            _loadingOlder = false;
            _oldestUserSeq = null;
            _pendingFill = null;      // 渐进装载队列一并清（FillBatch 见空即停）
            _widthReflowPending.Clear();   // 改宽重建队列一并清
            _lastMessageFinalized = false;
            _shouldFollowTail = true;
            _scrollBottomBtn.Visibility = Visibility.Collapsed;   // 清空即贴底，浮钮无意义
        }

        public void ScrollToEnd()
        {
            if (_messages.Count == 0) return;
            if (!_shouldFollowTail) return;

            // 流式期间每个 chunk 都会进来，必须轻量：
            //   - 通过 ScheduleTailScroll 去重，合并多个 chunk 的请求到一帧 Render 回调；
            //   - 不调用同步 UpdateLayout（那是全量排版的元凶之一）。
            ScheduleTailScroll();
        }

        /// <summary>用户主动发送消息时调用:无条件重新启用跟随并立即排一次滚动。
        /// _shouldFollowTail 一旦因用户上滚阅读被翻成 false 就只在 ClearMessages 时重置,
        /// 导致"用户曾上滚看历史 → 重新发送消息"时新内容堆在底部视口却不动。发送是明确的
        /// "我要看新回复"信号,应强制回到贴底状态。与 ScrollToEnd 的差异:本方法重置门控,后者遵守门控。</summary>
        public void EnsureFollowTail()
        {
            // 立即收起浮钮（2026-11-09 用户需求：发送后停在最尽头且不显示按钮）。
            // 不能只靠 OnScrollChanged 复判：贴底跟随分支（ExtentHeightChange>0）提前
            // return，不复写可见性，上滚后发送时按钮会残留到回底滚动落地那一拍。
            _scrollBottomBtn.Visibility = Visibility.Collapsed;
            if (_messages.Count == 0)
            {
                _shouldFollowTail = true;
                return;
            }
            _shouldFollowTail = true;
            ScheduleTailScroll();
        }

        /// <summary>卡片展开/折叠时调用：临时抑制下一轮尾随滚动，让卡片自身的锚定逻辑生效。</summary>
        public void SuppressTailScrollOnce()
        {
            _suppressTailScroll = true;
            // 复位必须排在布局传递之后：展开把正文加入可视树 → 布局在 Render(7) 优先级执行 →
            // ScrollChanged(ExtentHeightChange>0) 在布局里同步触发。原先复位排 DataBind(8)——
            // 高于 Render，复位先于布局执行，OnScrollChanged 检查时标志恒为 false，防护窗口为 0，
            // 贴底时点击卡片仍被尾随滚到底(多路审核实测复现)。Background(4) 低于 Render/Loaded、
            // 高于 ContextIdle(锚定回滚)，既覆盖整个布局段又不拖累后续路径；极端迟到布局漏防
            // 由 RestoreViewportAnchor 修正后的方向兜底。
            Dispatcher.BeginInvoke(new Action(() => _suppressTailScroll = false),
                System.Windows.Threading.DispatcherPriority.Background);
        }

        private void ScrollToEndAfterFinalize()
        {
            if (_messages.Count == 0) return;
            if (!_shouldFollowTail) return;

            // Streaming finalization swaps the lightweight renderer for the
            // full markdown renderer. Tables/lists can increase final height
            // one more time after the first ScrollToEnd, so follow with a
            // second deferred tail-scroll after layout settles.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var viewer = FindScrollViewer(_listBox);
                viewer?.ScrollToEnd();

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var settledViewer = FindScrollViewer(_listBox);
                    settledViewer?.ScrollToEnd();
                }), DispatcherPriority.ApplicationIdle);
            }), DispatcherPriority.Loaded);
        }

        public MessageItem GetLastMessage()
        {
            return GetLastViewModel()?.Message;
        }

        /// <summary>整体替换消息窗。hasMoreOlder=true 表示窗之上还有更早轮次
        /// （历史分页：MainWindow 首屏传页数据；不传 = 全量语义，既有调用点零变化）。
        /// oldestUserSeq = 本窗最老 user 行 seq（下一页游标，分页数据才有）。</summary>
        public void SetMessages(List<MessageItem> messages, bool hasMoreOlder = false, long? oldestUserSeq = null)
        {
            // 2026-10-03 十六轮修复：换会话（条目集整体替换）时若沿用 Clear+Add 的增量容器更新，
            // ChatMessageView 会保留上一会话内容形态的过期测量（实测：富会话@422 重排正常 →
            // 切换到另一会话@422 全部视图塌成 0x0 内容壳，仅此路径复现，同会话重排不复现）。
            // 断开重挂 ItemsSource 强制 ListBox 丢弃全部旧容器、重新生成——慢于增量但正确。
            _listBox.ItemsSource = null;
            _messages.Clear();
            _lastMessageFinalized = false;
            _scrollBottomBtn.Visibility = Visibility.Collapsed;   // 换会话重置：显隐等回放滚动的 ScrollChanged 重判
            // 渐进装载（2026-10-08 终版，无虚拟化架构）：先绑页尾 FillInitialCount 条
            //（秒开），页首剩余条目存 _pendingFill，空闲期分批锚定插入顶部——视口内容
            // 纹丝不动（offset 随 extent 增量补偿），每条只建一次、永不回收、零变化。
            var page = messages ?? new List<MessageItem>();
            _pendingFill = null;
            int initial = Math.Min(page.Count, FillInitialCount);
            for (int i = page.Count - initial; i < page.Count; i++)
                _messages.Add(CreateViewModel(page[i]));
            if (page.Count > initial)
            {
                _pendingFill = new List<MessageItem>(page.GetRange(0, page.Count - initial));
                KickFill();
            }
            _listBox.ItemsSource = _messages;
            _hasMoreOlder = hasMoreOlder;      // 历史分页窗状态（全量调用点恒默认 false）
            _oldestUserSeq = oldestUserSeq;
            _loadingOlder = false;
            _widthReflowPending.Clear();       // 换会话：旧 VM 的改宽队列作废
            UpdateVirtualization();   // 换会话是批量翻转点（重挂 ItemsSource 已丢弃全部容器，翻转无额外容器代价）
            ScrollToEnd();
        }

        // ── 渐进装载（无虚拟化终版的"秒开+零变化"路径）──
        private List<MessageItem> _pendingFill;
        private bool _fillQueued;
        /// <summary>首批直绑条数：约一屏强一点的量——秒开（≤6 条 × ~100ms 构建在线），
        /// 其余走空闲分批。</summary>
        private const int FillInitialCount = 6;
        private const int FillBatchSize = 3;

        private void KickFill()
        {
            if (_fillQueued) return;
            _fillQueued = true;
            Dispatcher.BeginInvoke(new Action(FillBatch), DispatcherPriority.Background);
        }

        /// <summary>空闲分批补齐页首条目（锚定插入，视口不动）。每批 ≤FillBatchSize 条，
        /// Background 优先级让输入/渲染帧插队；批间让出 UI 线程。</summary>
        private void FillBatch()
        {
            _fillQueued = false;
            if (_pendingFill == null || _pendingFill.Count == 0 || _messages.Count == 0) return;
            int take = Math.Min(FillBatchSize, _pendingFill.Count);
            var batch = _pendingFill.GetRange(0, take);
            _pendingFill.RemoveRange(0, take);
            // 走 Core（不带排空）：排空逻辑会把本队列剩余项当成"待排空页"递归插掉
            // 并置 _pendingFill=null，外层再访问即 NRE（2026-10-08 实测）。
            PrependMessagesCore(batch, _hasMoreOlder, _oldestUserSeq);
            if (_pendingFill != null && _pendingFill.Count > 0) KickFill();
        }

        /// <summary>历史分页：把更早一页前插到窗顶（UI 线程）。锚定两级方案（评审B）：
        /// ①捕获在落地时同步做（触发→落地的异步窗口内用户滚动不影响——落地捕获即
        /// 用户当前视口，天然无"拽回"）；记锚 VM 引用 + oldTop + oldExtent；
        /// ②倒序 Insert(0)×N + UpdateLayout；③GetLiveView(锚VM) 重解析容器——命中则
        /// TranslatePoint 精确校正；未命中（大页常态：页高≫视口，锚被推出已实现范围、
        /// 容器被回收）回退 offset += extent 差（新插内容高度，VSP 估高参与）。
        /// Δ 落 GuiTestLastPrependAnchorDelta 供探针断言。</summary>
        public void PrependMessages(List<MessageItem> older, bool hasMoreOlder, long? oldestUserSeq)
        {
            // 排空渐进装载队列：队列条目比传入页新，先入列保持时间正序
            //（递归一层：队列已置 null 不会重入；两次插入各自锚定，视口稳定）
            if (_pendingFill != null && _pendingFill.Count > 0)
            {
                var queued = _pendingFill;
                _pendingFill = null;
                PrependMessagesCore(queued, _hasMoreOlder, _oldestUserSeq);
            }
            PrependMessagesCore(older, hasMoreOlder, oldestUserSeq);
        }

        private void PrependMessagesCore(List<MessageItem> older, bool hasMoreOlder, long? oldestUserSeq)
        {
            try
            {
                if (older == null || older.Count == 0) return;
                var viewer = FindScrollViewer(_listBox);

                // 短页/高视口下"前插必离底"为假（评审B-4b）：置离底态，防前插后尾随滚动拽回底
                _shouldFollowTail = false;

                // ①锚捕获（落地时同步）：第一个底边越过视口顶的已实现视图
                ChatMessageViewModel anchorVm = null;
                double oldTop = 0, oldExtent = viewer?.ExtentHeight ?? 0;
                if (viewer != null)
                {
                    var views = new List<ChatMessageView>();
                    CollectViews(this, views);
                    foreach (var v in views)
                    {
                        double top;
                        try { top = v.TranslatePoint(new System.Windows.Point(0, 0), viewer).Y; }
                        catch { continue; }
                        if (top + v.ActualHeight > 0 && v.DataContext is ChatMessageViewModel vm)
                        {
                            anchorVm = vm; oldTop = top; break;
                        }
                    }
                }

                _suppressScrollDuringFlip = true;   // 复用守卫：挡中间态 ScrollChanged（贴底跟随/门控重算）
                try
                {
                    // ②倒序 Insert(0)：older 为时间正序，逆着插保证终序时间正序
                    for (int i = older.Count - 1; i >= 0; i--)
                        _messages.Insert(0, CreateViewModel(older[i]));
                    UpdateVirtualization();          // 集合变更点统一约定（评审B-6；幂等）
                    _listBox.UpdateLayout();

                    // ③锚定恢复（两级）
                    var v2 = FindScrollViewer(_listBox);
                    if (v2 != null && anchorVm != null)
                    {
                        double target = v2.VerticalOffset;
                        bool precise = false;
                        var anchorView = GetLiveView(anchorVm);
                        if (anchorView != null)
                        {
                            try
                            {
                                double newTop = anchorView.TranslatePoint(new System.Windows.Point(0, 0), v2).Y;
                                target = v2.VerticalOffset + (newTop - oldTop);
                                precise = true;
                            }
                            catch { /* 锚容器脱树：走兜底 */ }
                        }
                        if (!precise)
                            target = v2.VerticalOffset + (v2.ExtentHeight - oldExtent);
                        v2.ScrollToVerticalOffset(Math.Max(0, target));
                        try { _listBox.UpdateLayout(); } catch { }
                        // 自测（评审C：探针外不可对拍）：校正+布局后锚条目相对视口位置 vs 插前。
                        // 精确路径记 |Δ|（验收口径）；兜底路径记 null（估高参与，无精确断言意义）。
                        GuiTestLastPrependAnchorDelta = null;
                        if (precise)
                        {
                            var settled = GetLiveView(anchorVm);
                            if (settled != null)
                            {
                                try
                                {
                                    double settledTop = settled.TranslatePoint(new System.Windows.Point(0, 0), v2).Y;
                                    GuiTestLastPrependAnchorDelta = Math.Abs(settledTop - oldTop);
                                }
                                catch { }
                            }
                        }
                    }
                    _hasMoreOlder = hasMoreOlder;
                    _oldestUserSeq = oldestUserSeq;
                }
                finally { _suppressScrollDuringFlip = false; }
            }
            finally { _loadingOlder = false; }
        }

        /// <summary>前插装载异常/丢弃路径的复位（评审B-3）：MainWindow 的 catch 与
        /// UiMarshal 丢弃分支必须调用——PrependMessages 可能永不执行（装载 Task 抛/
        /// host 已切走），不复位则 _loadingOlder 永久 true、分页静默失效。</summary>
        internal void AbortOlderLoad()
        {
            _loadingOlder = false;
        }

        public void RefreshAppearance()
        {
            var viewer = FindScrollViewer(_listBox);
            double offset = viewer?.VerticalOffset ?? 0;
            var snapshot = _messages.ToList();
            _messages.Clear();
            foreach (var vm in snapshot)
            {
                vm.Appearance = _appearance;
                _messages.Add(vm);
            }
            if (viewer != null && offset > 0)
                viewer.ScrollToVerticalOffset(offset);
        }

        private ChatMessageViewModel CreateViewModel(MessageItem msg)
        {
            return new ChatMessageViewModel(msg)
            {
                Appearance = _appearance,
                IsStreaming = false,
                OpenLink = url => LinkClicked?.Invoke(url)
            };
        }

        private ChatMessageViewModel GetLastViewModel()
        {
            return _messages.Count == 0 ? null : _messages[_messages.Count - 1];
        }

        private void ScheduleRefresh(ChatMessageViewModel vm, bool immediate)
        {
            if (vm == null) return;
            // immediate=true：工具开始/工具结果等结构性事件，直接全量 Rebuild 重建可视树。
            // 注意：immediate 路径不走 TryIncrementalRefresh——增量路径只刷新正文/thinking，
            // 不会更新 tool 卡片的 ToolResult(它的 bodyCard 是闭包变量，捕获构建时的快照)。
            // 工具结果是低频事件，直接 Rebuild 是正确且必要的。
            if (immediate || GetStreamingRefreshIntervalMs(_appearance) <= 0)
            {
                FlushStreamingBuffers(vm.Message);
                vm.Touch();
                ScrollToEnd();
                return;
            }

            _pendingRefresh.Add(vm);
            if (!_streamTimer.IsEnabled)
            {
                _streamTimerArmedGeneration = _streamingGeneration;  // 记录 arm 时的代次，供 Tick 守卫比对
                _streamTimer.Start();
            }
        }

        private void FlushPendingRefresh()
        {
            foreach (var vm in _pendingRefresh)
            {
                try
                {
                    FlushStreamingBuffers(vm.Message);  // 先把缓冲写回字符串属性，再触发 Rebuild
                    vm.Touch();
                }
                catch (Exception ex) { WinAgent.Core.Services.AppLogger.Warn($"FlushPendingRefresh failed: {ex.Message}"); }
            }
            _pendingRefresh.Clear();
            ScrollToEnd();
        }

        // ── 滚动到最新浮钮：主题刷与 hover 态 ──
        // 卡面用 AssistantBubbleBrush（明暗随 AiBg 配置），hover 深一档用 BorderBrush；
        // 箭头静止 MetaBrush（ZCode 深灰观感）、hover 提亮到 TextBrush。
        private void ApplyScrollBottomTheme()
        {
            _scrollBottomBg = _appearance.AssistantBubbleBrush;
            _scrollBottomHoverBg = _appearance.BorderBrush;
            _scrollBottomGlyphRest = _appearance.MetaBrush;
            _scrollBottomGlyphHover = _appearance.TextBrush;
            _scrollBottomBtn.Background = _scrollBottomBg;
            _scrollBottomBtn.BorderBrush = _appearance.BorderBrush;
            _scrollBottomGlyph.Stroke = _scrollBottomGlyphRest;
        }

        private void ApplyScrollBottomHover(bool on)
        {
            _scrollBottomBtn.Background = on ? _scrollBottomHoverBg : _scrollBottomBg;
            _scrollBottomGlyph.Stroke = on ? _scrollBottomGlyphHover : _scrollBottomGlyphRest;
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {


            // 历史分页前插触发（评审B-2：位置=升级装填之后、翻转 guard 之前）：
            // VerticalChange != 0 排除 extent-only 事件（停滚升级改高/VSP 估高细化），
            // 断"锚定失败→offset 仍≤阈值→无输入自动级联装载"路径；_loadingOlder
            // 防重入（装载落地/Abort 复位）。
            var sv = (ScrollViewer)sender;
            if (_hasMoreOlder && !_loadingOlder && e.VerticalChange != 0
                && sv.VerticalOffset <= PreloadTriggerPx)
            {
                _loadingOlder = true;
                OlderMessagesRequested?.Invoke();
            }

            // 虚拟化翻转的中间态重排（见 ApplyVirtualizationForCount）：语义切换瞬间
            // offset/extent 尚未收敛，按正常逻辑处理会把贴底门控误翻 false、断流式跟随。
            if (_suppressScrollDuringFlip) return;

            // 流式期间正文增长 → ExtentHeightChange > 0。若贴底则跟随滚动。
            // 关键：不能在这里同步 ScrollToEnd——它会在 ScrollChanged 回调里触发一次
            // 同步 layout pass(尤其 CanContentScroll=false 时)，每个 chunk 都走一遍，
            // 直接占满 UI 线程导致鼠标/键盘无响应("选不中文字"的根因)。
            // 改为排队到 Render 优先级，合并多个 chunk 的滚动到一帧。
            if (e.ExtentHeightChange > 0 && _shouldFollowTail)
            {
                // 卡片展开/折叠也会触发 ExtentHeightChange，此时不尾随滚动，
                // 让卡片自己的锚定逻辑（RestoreViewportAnchor）生效。
                if (_suppressTailScroll) return;
                ScheduleTailScroll();
                return;   // 贴底跟随中：浮钮保持隐藏（回底滚动有一帧延迟，按门控判、不按瞬时偏移判，防每 chunk 闪一下）
            }

            var viewer = (ScrollViewer)sender;
            _shouldFollowTail = viewer.VerticalOffset >= viewer.ScrollableHeight - 4;
            // 滚动到最新浮钮：上滚离底（未在跟随）→ 出现；回贴底/内容不可滚 → 收起
            _scrollBottomBtn.Visibility = !_shouldFollowTail && viewer.ScrollableHeight > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        // 合并到一帧的尾随滚动：多个 ScrollChanged/ScrollToEnd 请求只排一个 Render 回调。
        private bool _tailScrollQueued;
        private void ScheduleTailScroll()
        {
            if (_tailScrollQueued) return;
            _tailScrollQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _tailScrollQueued = false;
                if (!_shouldFollowTail) return;
                var viewer = FindScrollViewer(_listBox);
                viewer?.ScrollToEnd();
            }), DispatcherPriority.Render);
        }

        public static void InstallSubtleScrollBarStyle(FrameworkElement owner, Brush panelBrush, double gutter = VerticalScrollBarGutterWidth)
        {
            owner.Resources[typeof(ScrollBar)] = CreateSubtleScrollBarStyle(panelBrush, gutter);
            // 抬高 Track 的最小滑块高（机制见 ScrollThumbMinHeight 注释）。
            // 放 owner.Resources：Track.ArrangeOverride 里 TryFindResource 沿元素树向上必经此处。
            owner.Resources[SystemParameters.VerticalScrollBarButtonHeightKey] = ScrollThumbMinHeight * 2.0;
        }

        /// <summary>
        /// 覆层滚动条：在 subtle 滚动条样式之上，把 ScrollViewer 换成"滚动条与内容同格叠放"的模板——
        /// 滚动条悬浮于内容之上、不预留列宽（会话管理左栏列表用）。
        /// 注意与聊天面板区分：那边用预留列的 CreateMessageListScrollViewerStyle（表格要按可见宽度布局）。
        /// </summary>
        public static void InstallOverlayScrollBarStyle(FrameworkElement owner, Brush panelBrush)
        {
            InstallSubtleScrollBarStyle(owner, panelBrush);
            var template = CreateOverlayScrollViewerTemplate();
            if (owner is ScrollViewer sv)
            {
                // owner 本身就是 ScrollViewer：直接套模板（不依赖隐式样式是否回查自身资源）。
                sv.Template = template;
                return;
            }
            var style = new Style(typeof(ScrollViewer));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            owner.Resources[typeof(ScrollViewer)] = style;
        }

        /// <summary>ScrollViewer 覆层模板：内容与滚动条同格（单列），滚动条贴右悬浮、不占位。</summary>
        internal static ControlTemplate CreateOverlayScrollViewerTemplate()
        {
            const string templateXaml =
                "<ControlTemplate TargetType=\"{x:Type ScrollViewer}\" " +
                "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
                  "<Grid ClipToBounds=\"True\">" +
                    "<ScrollContentPresenter ClipToBounds=\"True\" />" +
                    "<ScrollBar Name=\"PART_VerticalScrollBar\" " +
                               "Orientation=\"Vertical\" HorizontalAlignment=\"Right\" " +
                               "Value=\"{TemplateBinding VerticalOffset}\" " +
                               "Maximum=\"{TemplateBinding ScrollableHeight}\" " +
                               "ViewportSize=\"{TemplateBinding ViewportHeight}\" " +
                               "Visibility=\"{TemplateBinding ComputedVerticalScrollBarVisibility}\" />" +
                  "</Grid>" +
                "</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(templateXaml);
        }

        // 滚动条两档宽度（2026-10-21 对齐 源工程 现行 ZCode 式：idle 10px 常显药丸，hover/drag 12px——
        // gutter 16、滑块视觉 10-11px；"hover 变亮变大"= 色阶跃升为主、宽度 +2 为辅）。
        private const double ScrollThumbWidthIdle = 10.0;
        private const double ScrollThumbWidthHot = 12.0;

        // WPF 的 Track 按 视口/内容总高 比例计算滑块高，长会话里会缩成一条线。
        // 它不读 Thumb.MinHeight（ArrangeOverride 显式按比例排布，Arrange 尺寸可小于 MinHeight），
        // 最小滑块高 = TryFindResource(VerticalScrollBarButtonHeightKey) * 0.5，系统默认按钮高17→最小仅8px。
        // WPF 留的官方钩子：覆盖该系统参数资源键即可抬高最小滑块高（见 InstallSubtleScrollBarStyle）。
        private const double ScrollThumbMinHeight = 80.0;

        private static Style CreateSubtleScrollBarStyle(Brush panelBrush, double gutter)
        {
            var thumbIdle = CreateScrollThumbBrush(panelBrush, ScrollThumbState.Idle);
            var thumbHover = CreateScrollThumbBrush(panelBrush, ScrollThumbState.Hover);
            var thumbDragging = CreateScrollThumbBrush(panelBrush, ScrollThumbState.Drag);

            // 可见滑块由 template 内名为 PART_ThumbVisual 的 Border 承担；
            // hover/drag 时改它的 Width（变粗）+ Background（变亮）。
            // ZCode 式（2026-10-21 对齐 源工程）：idle 即常显淡色药丸（10% 前景 tint），无淡入门槛；
            // Thumb 宽度恒 = gutter 承担整列命中区，鼠标不必精确瞄准。
            var thumbStyle = new Style(typeof(Thumb));
            thumbStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, gutter));
            // Thumb.Background 既作 idle 色，也供 template Border 绑定。三态由下面 trigger 覆盖。
            thumbStyle.Setters.Add(new Setter(Control.BackgroundProperty, thumbIdle));
            thumbStyle.Setters.Add(new Setter(Control.TemplateProperty, BuildScrollThumbTemplate()));
            // 默认（idle）：滑块细 + 淡色常显。
            thumbStyle.Setters.Add(new Setter(Thumb.TagProperty, ScrollThumbWidthIdle));
            // ScrollBar.IsMouseOver = true（鼠标进入滚动条轨道列）→ 变粗 + hover 色（更亮）。
            thumbStyle.Triggers.Add(new DataTrigger
            {
                Binding = new Binding(nameof(UIElement.IsMouseOver))
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ScrollBar), 1)
                },
                Value = true,
                Setters =
                {
                    new Setter(Thumb.TagProperty, ScrollThumbWidthHot),
                    new Setter(Control.BackgroundProperty, thumbHover)
                }
            });
            // Thumb 自身 hover（更精准：指针在滑块本体上）。
            thumbStyle.Triggers.Add(new Trigger
            {
                Property = UIElement.IsMouseOverProperty,
                Value = true,
                Setters =
                {
                    new Setter(Thumb.TagProperty, ScrollThumbWidthHot),
                    new Setter(Control.BackgroundProperty, thumbHover)
                }
            });
            // 拖动：最粗 + 最深色。
            thumbStyle.Triggers.Add(new Trigger
            {
                Property = Thumb.IsDraggingProperty,
                Value = true,
                Setters =
                {
                    new Setter(Thumb.TagProperty, ScrollThumbWidthHot),
                    new Setter(Control.BackgroundProperty, thumbDragging)
                }
            });
            // 无可滚动内容（Maximum=0）→ 滑块恒隐形（本样式里唯一的 Opacity 写入者）。
            // 聊天滚动条列常驻可见后，短内容时轨道仍在——若不压掉，会出现
            // 一根全高滑块的幽灵提示（2026-10-04 宽度抖动修复的配套）。
            thumbStyle.Triggers.Add(new DataTrigger
            {
                Binding = new Binding(nameof(System.Windows.Controls.Primitives.RangeBase.Maximum))
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ScrollBar), 1)
                },
                Value = 0.0,
                Setters = { new Setter(UIElement.OpacityProperty, 0.0) }
            });

            var scrollBarStyle = new Style(typeof(ScrollBar));
            scrollBarStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, gutter));
            scrollBarStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, gutter));
            scrollBarStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, gutter));
            scrollBarStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            scrollBarStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            scrollBarStyle.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0));
            scrollBarStyle.Setters.Add(new Setter(Control.TemplateProperty, BuildScrollBarTemplate()));
            scrollBarStyle.Resources.Add(typeof(Thumb), thumbStyle);
            // 轨道两端的 PageUp/PageDown RepeatButton 必须套空模板：
            // 系统默认 RepeatButton 模板在 IsMouseOver 时会渲染青蓝色 hover 高亮（即“轨道条变蓝”的来源），
            // 仅设 Background=Transparent 覆盖不了默认 ControlTemplate 内部画的高亮层。
            // 换成纯透明 Border 模板后，命中与 Command 照常工作，视觉上完全透明。
            scrollBarStyle.Resources.Add(typeof(RepeatButton), CreateInvisibleRepeatButtonStyle());
            return scrollBarStyle;
        }

        /// <summary>RepeatButton 的全透明样式：只保留命中区用于翻页，不渲染任何 hover/背景。</summary>
        private static Style CreateInvisibleRepeatButtonStyle()
        {
            var style = new Style(typeof(RepeatButton));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.FocusableProperty, false));
            style.Setters.Add(new Setter(Control.TemplateProperty, BuildInvisibleRepeatButtonTemplate()));
            return style;
        }

        private static ControlTemplate BuildInvisibleRepeatButtonTemplate()
        {
            // 一个透明 Border 充当命中区：不画任何 hover/背景，彻底替换系统蓝色按钮模板。
            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            return new ControlTemplate(typeof(RepeatButton)) { VisualTree = root };
        }

        private enum ScrollThumbState { Idle, Hover, Drag }

        private static Brush CreateScrollThumbBrush(Brush panelBrush, ScrollThumbState state)
        {
            // 三态透明度（2026-10-21 对齐 源工程 ZCode 化）：idle 10% 常显 / hover 45% / drag 62%——
            // idle 起步即低透明度常显（不隐藏），hover 一档亮色跃升让人眼立刻找到滑块，drag 最深。
            byte alpha;
            switch (state)
            {
                case ScrollThumbState.Hover: alpha = 0x73; break;
                case ScrollThumbState.Drag: alpha = 0x9E; break;
                default: alpha = 0x1A; break;
            }

            if (panelBrush is SolidColorBrush solid)
            {
                var luminance = (solid.Color.R * 0.299) + (solid.Color.G * 0.587) + (solid.Color.B * 0.114);
                var tint = luminance < 128 ? Colors.White : Colors.Black;
                var brush = new SolidColorBrush(Color.FromArgb(alpha, tint.R, tint.G, tint.B));
                brush.Freeze();
                return brush;
            }

            var fallback = new SolidColorBrush(Color.FromArgb(alpha, 0x00, 0x00, 0x00));
            fallback.Freeze();
            return fallback;
        }

        private static ControlTemplate BuildScrollThumbTemplate()
        {
            // 可见滑块：靠右贴边、全圆药丸（半径 6 = hover 宽 12 的一半）、宽度绑定 TemplatedParent.Tag（idle 10 / hot 12），
            // 背景绑定 TemplatedParent.Background（三态色）。Thumb 控件本身宽度 = gutter，承担整列命中区，故向左
            // 有一段透明抓握热区，鼠标不必精确瞄准细滑块即可拖动（对齐 180f2b1 的 ThumbHitWidth 设计）。
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 1, 2));
            border.SetBinding(Border.WidthProperty, new Binding(nameof(Thumb.Tag))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BackgroundProperty, new Binding(nameof(Control.Background))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            return new ControlTemplate(typeof(Thumb)) { VisualTree = border };
        }

        private static ControlTemplate BuildScrollBarTemplate()
        {
            // 关键：DecreaseRepeatButton / IncreaseRepeatButton 保持命中可见（不再 IsHitTestVisible=False），
            // 点击 thumb 上方/下方的轨道空白即触发 PageUp/PageDown 翻页 —— 与系统标准滚动条一致（180f2b1 的核心改进）。
            const string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' " +
                                 "TargetType='{x:Type ScrollBar}'>" +
                    "<Grid Width='{TemplateBinding Width}' SnapsToDevicePixels='True' Background='Transparent'>" +
                        "<Track x:Name='PART_Track' IsDirectionReversed='True' Focusable='False' Margin='0,2,0,2'>" +
                            "<Track.DecreaseRepeatButton>" +
                                "<RepeatButton Command='ScrollBar.PageUpCommand' " +
                                              "Focusable='False' Background='Transparent' BorderBrush='Transparent' " +
                                              "Delay='0' Interval='250'/>" +
                            "</Track.DecreaseRepeatButton>" +
                            "<Track.Thumb>" +
                                "<Thumb HorizontalAlignment='Stretch' />" +
                            "</Track.Thumb>" +
                            "<Track.IncreaseRepeatButton>" +
                                "<RepeatButton Command='ScrollBar.PageDownCommand' " +
                                              "Focusable='False' Background='Transparent' BorderBrush='Transparent' " +
                                              "Delay='0' Interval='250'/>" +
                            "</Track.IncreaseRepeatButton>" +
                        "</Track>" +
                    "</Grid>" +
                "</ControlTemplate>";

            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        /// <summary>旧列形态：内容 + 右侧预留滚动条列（会话管理只读回放/无宿主单测）。
        /// 主聊天栏走 CreateEdgeMessageListScrollViewerStyle（2026-11-05 起）。</summary>
        private static Style CreateMessageListScrollViewerStyle()
        {
            // 滚动条列常驻（2026-10-04 用户反馈：展开子智能体卡等高内容时"主面板内容变一下"）：
            // 内容高度首次超过视口（或展开/折叠高卡）会让纵向滚动条出现/消失——Auto 列宽度
            // 随之 0↔gutter 切换，内容列宽抖动 ~16px，每条消息走 80ms 宽度防抖后全量 Rebuild
            // 重排（短会话实测：展开后 view 793→777、rebuild 4→6）。滚动条常驻可见即列宽恒定，
            // 换行宽度不再随滚动条翻转变化。视觉零成本：subtle 样式轨道/翻页钮全透明、
            // 滑块 idle 常显淡色药丸（Maximum=0 无可滚动内容时恒隐形，见 CreateSubtleScrollBarStyle 触发器）。
            const string templateXaml =
                "<ControlTemplate TargetType=\"{x:Type ScrollViewer}\" " +
                "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
                  "<Grid ClipToBounds=\"True\">" +
                    "<Grid.ColumnDefinitions>" +
                      "<ColumnDefinition Width=\"*\" />" +
                      "<ColumnDefinition Width=\"Auto\" />" +
                    "</Grid.ColumnDefinitions>" +
                    // CanContentScroll 必须显式 TemplateBinding（对齐 WPF 默认模板）：
                    // ScrollViewer→内容滚动的委托链由 ScrollContentPresenter 自身的
                    // CanContentScroll DP 决定——自定义模板漏掉它则恒 false，VSP 永远
                    // 不成为 ScrollInfo、按无限高测量全部条目，虚拟化静默失效
                    // （2026-10-08 虚拟化方案评审 A 发现的致命前提）。
                    "<ScrollContentPresenter Grid.Column=\"0\" ClipToBounds=\"True\" " +
                        "CanContentScroll=\"{TemplateBinding CanContentScroll}\" />" +
                    "<ScrollBar Name=\"PART_VerticalScrollBar\" Grid.Column=\"1\" " +
                               "Orientation=\"Vertical\" " +
                               "Value=\"{TemplateBinding VerticalOffset}\" " +
                               "Maximum=\"{TemplateBinding ScrollableHeight}\" " +
                               "ViewportSize=\"{TemplateBinding ViewportHeight}\" " +
                               "Visibility=\"Visible\" />" +
                  "</Grid>" +
                "</ControlTemplate>";

            var template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(templateXaml);
            var style = new Style(typeof(ScrollViewer));
            style.Setters.Add(new Setter(ScrollViewer.TemplateProperty, template));
            return style;
        }

        /// <summary>贴边滚动条模板（2026-11-05 用户裁定「滚动条贴中栏 chatpanel 边框的
        /// 左侧，不要紧贴内容右侧」）：正文列由控件对称内缩（Padding → ScrollContentPresenter
        /// Margin），滚动条与内容同格叠在右缘留白带内、不占列宽——正文列恒居中且与输入卡等宽，
        /// 滚动条贴聊天栏右缘。留白 ≥ 条宽（窄档 12/常规 ≥48），条形不压正文；列宽不随
        /// 滚动条显隐抖动（条恒 Visible，无滚动时滑块由 Maximum=0 触发器隐去）。</summary>
        private static Style CreateEdgeMessageListScrollViewerStyle()
        {
            const string templateXaml =
                "<ControlTemplate TargetType=\"{x:Type ScrollViewer}\" " +
                "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
                  "<Grid ClipToBounds=\"True\">" +
                    // CanContentScroll 必须显式 TemplateBinding（同旧列模板注释）：漏掉则
                    // ScrollInfo 链断、VSP 虚拟化静默失效。
                    "<ScrollContentPresenter ClipToBounds=\"True\" " +
                        "Margin=\"{TemplateBinding Padding}\" " +
                        "CanContentScroll=\"{TemplateBinding CanContentScroll}\" />" +
                    "<ScrollBar Name=\"PART_VerticalScrollBar\" " +
                               "Orientation=\"Vertical\" HorizontalAlignment=\"Right\" " +
                               "Value=\"{TemplateBinding VerticalOffset}\" " +
                               "Maximum=\"{TemplateBinding ScrollableHeight}\" " +
                               "ViewportSize=\"{TemplateBinding ViewportHeight}\" " +
                               "Visibility=\"Visible\" />" +
                  "</Grid>" +
                "</ControlTemplate>";

            var template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(templateXaml);
            var style = new Style(typeof(ScrollViewer));
            style.Setters.Add(new Setter(ScrollViewer.TemplateProperty, template));
            return style;
        }

        /// <summary>GuiTest：滚动条几何（--layoutprobe 贴边门）——条形右缘须=宿主右缘、
        /// 条宽=EdgeScrollBarWidth、正文视口宽=内容列宽且两侧留白对称。</summary>
        internal string GuiTestScrollBarGeometry()
        {
            var viewer = _listViewer ?? FindScrollViewer(_listBox);
            ScrollBar? bar = null;
            try { bar = viewer?.Template?.FindName("PART_VerticalScrollBar", viewer) as ScrollBar; }
            catch (InvalidOperationException) { /* 模板未套用：按缺失报 */ }
            double barX = -1, barW = 0;
            if (bar != null)
            {
                try
                {
                    barX = bar.TranslatePoint(new Point(0, 0), this).X;
                    barW = bar.ActualWidth;
                }
                catch (InvalidOperationException) { /* 离树：按缺失报 */ }
            }
            double inset = GuiTestContentInset;
            return "mode=" + (IsEdgeScrollMode ? "edge" : "column")
                + " hostW=" + (int)Math.Round(ActualWidth)
                + " barX=" + (int)Math.Round(barX)
                + " barW=" + (int)Math.Round(barW)
                + " inset=" + (int)Math.Round(inset)
                + " view=" + (int)Math.Round(Math.Max(0, ActualWidth - 2 * inset));
        }

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            if (root is ScrollViewer viewer) return viewer;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var result = FindScrollViewer(child);
                if (result != null) return result;
            }

            return null;
        }

        // JSON 转义符反转义正则：匹配 \uXXXX（含代理对）、\n \r \t \b \f \" \\
        // 工具返回的结果是 JSON 字符串，\r\n 等转义符以字面 4 字符存在；
        // 反转义后 TextBox 才能正确换行显示。
        private static readonly Regex JsonEscapeRegex = new Regex(
            @"\\u(D[89ABab][0-9A-Fa-f]{2})\\u(D[C-Fc-f][0-9A-Fa-f]{2})" +  // 代理对
            @"|\\u([0-9A-Fa-f]{4})" +                                       // 单个 \uXXXX
            @"|\\([nrtbf""\\])",                                            // 常见转义 \n \r \t \b \f \" \\
            RegexOptions.Compiled);

        private static string TrimToolResult(string result)
        {
            if (string.IsNullOrEmpty(result)) return string.Empty;
            // 反转义 JSON 转义符：\r\n → 真实换行，\" → 引号，\uXXXX → Unicode 字符等。
            // 没有 \ 的字符串直接返回，跳过正则开销。
            if (result.IndexOf("\\", StringComparison.Ordinal) < 0) return result;
            return JsonEscapeRegex.Replace(result, m =>
            {
                if (m.Groups[1].Success && m.Groups[2].Success)
                {
                    int hi = int.Parse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
                    int lo = int.Parse(m.Groups[2].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
                    int codepoint = 0x10000 + ((hi - 0xD800) << 10) + (lo - 0xDC00);
                    try { return char.ConvertFromUtf32(codepoint); } catch { return m.Value; }
                }
                if (m.Groups[3].Success)
                {
                    if (int.TryParse(m.Groups[3].Value, System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out int code)
                        && (code < 0xD800 || code > 0xDFFF))
                    {
                        try { return char.ConvertFromUtf32(code); } catch { return m.Value; }
                    }
                    return m.Value;
                }
                if (m.Groups[4].Success)
                {
                    switch (m.Groups[4].Value)
                    {
                        case "n":  return "\n";
                        case "r":  return "\r";
                        case "t":  return "\t";
                        case "b":  return "\b";
                        case "f":  return "\f";
                        case "\"": return "\"";
                        case "\\": return "\\";
                    }
                }
                return m.Value;
            });
        }

        private static ControlTemplate CreateListBoxItemTemplate()
        {
            var template = new ControlTemplate(typeof(ListBoxItem));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            presenter.SetValue(ContentPresenter.MarginProperty, new Thickness(0));
            template.VisualTree = presenter;
            return template;
        }
    }
}

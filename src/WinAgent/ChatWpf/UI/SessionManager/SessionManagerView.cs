using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinAgent.Core.Services;

namespace WinAgent.ChatWpf.UI.SessionManager
{
    /// <summary>
    /// 会话管理主视图（P2/P3 + Tab化 T3）：左栏（浏览树⇄搜索结果二态 + 顶部过滤条）+
    /// 右侧内容区 = 会话头部窄带（两 Tab 共用）+ TabControl（"会话"Tab=聊天面板同款
    /// ChatHostControl 只读回放；"轨迹"Tab=轨迹表+步骤详情两列）。GridSplitter 可拖。
    /// 交互：单击会话行=选中（后台线程+序号守卫防串代，同时构建回放项）；双击=在本窗"会话"Tab 打开回放
    /// （2026-09-26 用户定稿：不再联动聊天面板）；搜索 250ms 防抖 + 后台查询；Tab 懒加载（切到"会话"才回放）；
    /// Tab 选择进程内记忆。
    /// </summary>
    internal sealed class SessionManagerView : UserControl
    {
        private readonly SessionManagerVm _vm = new SessionManagerVm();
        private readonly TextBox _searchBox = new TextBox();
        private readonly TextBlock _statusText = new TextBlock();
        private readonly ContentControl _browseList = new ContentControl();
        private readonly TextBlock _middleEmpty = new TextBlock();
        private readonly TextBlock _headerTitle = new TextBlock();
        private readonly TextBlock _headerMeta = new TextBlock();
        private readonly ListBox _stepList = new ListBox();
        private readonly ContentControl _detailHost = new ContentControl();
        private int _traceLoadSeq;
        private int _searchSeq;
        // 卡顿治理（2026-09-24）：行实例登记表（选中只翻高亮用）+ 组订阅一次性护栏。
        private readonly Dictionary<FileGroupVm, List<SessionRowControl>> _sessionRowsByGroup =
            new Dictionary<FileGroupVm, List<SessionRowControl>>();
        private readonly HashSet<FileGroupVm> _wiredGroups = new HashSet<FileGroupVm>();

        // ── Tab化 T3 ──
        private const int TabChat = 0;   // "会话"：聊天面板同款只读回放（默认 Tab）
        private const int TabTrace = 1;  // "轨迹"：轨迹表 + 步骤详情
        private readonly TabControl _tabs = new TabControl();
        private ChatHostControl _chatHost;
        private HistoryMessageBuilder.Options _chatOpts;
        /// <summary>待回放项（后台已构建）——懒加载：切到"会话"Tab 或新选中时应用。</summary>
        private List<WinAgent.Core.Models.MessageItem> _pendingChatItems;
        private long _pendingChatConvId;
        private long _lastChatConvId;
        /// <summary>Tab 选择进程内记忆（窗口随线程重建，static 跨实例存续）。</summary>
        internal static int LastTabIndex = TabChat;

        public SessionManagerView(SessionManagerLaunchOptions options = null)
        {
            Background = SessionManagerTheme.Bg;
            // "会话"Tab 的聊天渲染宿主：与聊天面板同款控件，只读回放（AttachStickyCollapse=false，
            // 调研坑1：进程级单槽 static，与 Excel 面板实例并存必须禁用）。
            _chatHost = new ChatHostControl { AttachStickyCollapse = false };
            _chatOpts = new HistoryMessageBuilder.Options
            {
                Culture = options?.Culture ?? "zh-CN",
                ExpandThinkingHistory = options?.ExpandThinkingHistory ?? false,
                ExpandToolHistory = options?.ExpandToolHistory ?? false
            };
            try
            {
                var cfg = options?.AppearanceConfig;
                if (cfg != null)
                    _chatHost.ApplyAppearance(ChatAppearanceFactory.Create(cfg, options.Culture, options.IsDark));
            }
            catch (Exception ex)
            {
                WinAgent.Core.Services.AppLogger.Warn($"[SessionManager] 聊天外观组装失败，用默认主题: {ex.Message}");
            }

            // 用户定稿（2026-09-24）：过滤条放左栏顶部（它过滤的就是左栏列表），不再占全局工具行。
            var root = new Grid();
            var main = BuildMainColumns();
            root.Children.Add(main);
            // 覆盖层（2026-09-25 删除功能）：行菜单 + 确认框。用窗口内覆盖层而非 Popup——
            // 本项目已定罪 Popup 在无属主独立 STA 线程窗上坐标乱跑（见 _filterFlyout 注释）。
            _overlayLayer = new Grid { Visibility = Visibility.Collapsed };
            _rowMenu = BuildRowMenu();
            _overlayLayer.Children.Add(_rowMenu);
            _confirmLayer = new Grid { Visibility = Visibility.Collapsed };
            _overlayLayer.Children.Add(_confirmLayer);
            root.Children.Add(_overlayLayer);
            Content = root;

            // 点击他处收起搜索浮层（handledEventsToo=true：行内控件吞掉按下也要能收到）
            AddHandler(Mouse.PreviewMouseDownEvent,
                new MouseButtonEventHandler(OnPreviewMouseDown), true);

            _vm.SelectionChangedByNavigation += row => ScrollToSession(row);
            _searchBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; _searchBox.Clear(); }
            };
            // 焦点旧疾防护（用户反馈 2026-09-24；项目史：WPF 键盘焦点会被 Excel 抢走——
            // 聊天输入区当年为此整体迁 WinForms，ChatInputPanel.cs:15 注释）：
            // ① 打开即把初始焦点放进搜索框（免首击）；
            // ② 搜索框失焦时若焦点落在本窗之外而窗口仍激活（=被外部抢走，非用户主动点击 Excel），
            //    立即夺回 + 定罪日志（照 40f035ab 管线日志纪律，复发可一行定位）。
            _searchBox.LostKeyboardFocus += (s, e) =>
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)(() =>
                {
                    var hostWindow = Window.GetWindow(this);
                    if (hostWindow == null || !hostWindow.IsActive || _searchBox.IsKeyboardFocused) return;
                    var fe = Keyboard.FocusedElement as System.Windows.Media.Visual;
                    bool inside = false;
                    while (fe != null)
                    {
                        if (ReferenceEquals(fe, this)) { inside = true; break; }
                        fe = System.Windows.Media.VisualTreeHelper.GetParent(fe) as System.Windows.Media.Visual;
                    }
                    if (!inside)
                    {
                        WinAgent.Core.Services.AppLogger.Warn("[SessionManager] 键盘焦点被窗口外夺走（Excel 抢焦点旧疾），已夺回搜索框");
                        _searchBox.Focus();
                    }
                }));
            };
            Loaded += (s, e) => { ReloadTree(); FocusSearchBox(); };
        }

        /// <summary>Esc 两段语义（审核 A P3）：搜索态先清搜索返回浏览态，返回 true 表示已消费。</summary>
        public bool TryConsumeEscape()
        {
            if (_vm.SearchMode)
            {
                _searchBox.Clear();
                return true;
            }
            return false;
        }

        /// <summary>初始焦点进搜索框（打开即可直接输入）。</summary>
        public void FocusSearchBox()
        {
            _searchBox.Focus();
            _searchBox.CaretIndex = _searchBox.Text?.Length ?? 0;
            Keyboard.Focus(_searchBox);
        }

        /// <summary>
        /// 导航定位（历史弹窗右键"轨迹"入口）：展开所属组、选中该会话，并**切到"轨迹" Tab**
        /// 直接显示它的轨迹（用户定稿 2026-09-26：该入口语义就是"看轨迹"，不该停在"会话"页）。
        /// </summary>
        public void NavigateToConversation(long conversationId)
        {
            _searchBox.Clear();
            if (_vm.NavigateToConversation(conversationId))
                _tabs.SelectedIndex = TabTrace;
        }

        private void ReloadTree()
        {
            _vm.ReloadGroups();
            RebuildBrowseList(scrollHome: true);
        }

        // ── 左栏过滤条（成熟范式版，2026-09-24 调研落地：Gmail/Notion 单选 chips 取代下拉——
        // 常用相对区间免额外点击[EvolvingWeb/NNg 混合范式]；搜索框内嵌 ✕ 清除钮[Algolia/UXPin]；
        // 结果态显示计数+清除筛选+空态引导）──


        private Button _clearButton;
        private TextBlock _emptyHint;
        private TextBlock _clearAllLink;
        // ── 方案 G（用户定稿 2026-09-24）：ZCode 式搜索入口（图标+"搜索"），
        // 点击弹浮层——文字输入 + 时间预设/自定义一体。条件生效时入口显示徽标。 ──
        private Border _searchEntry;
        private TextBlock _entryBadge;
        private Border _filterFlyout;      // 方案G 浮层卡（窗口内覆盖层，不用 Popup——独立 HWND 坐标在无属主独立线程窗上乱跑）
        private Border _flyoutShadow;      // 阴影层（空 Border，单独承载 DropShadowEffect；与文字分层防抗锯齿退化）
        private System.Windows.Controls.Panel _flyoutHost;  // 覆盖层宿主（左栏 Grid）

        // ── 删除 / 批量删除（2026-09-25）──
        private Grid _overlayLayer;          // 行菜单 + 确认框的窗口内覆盖层
        private Border _rowMenu;             // 行菜单卡（右键弹出，单条删除）
        private TextBlock _menuItemText;
        private Grid _confirmLayer;          // 确认框层（含遮罩）
        private long _menuTargetId;          // 行菜单命中：会话 id（组菜单时=0）
        private FileGroupVm _menuTargetGroup;// 行菜单命中：文件组（会话菜单时=null）
        private Border _selectToggle;        // 过滤条"选择"入口
        private TextBlock _selectToggleText;
        private Border _batchBar;            // 左栏底部批量条
        private TextBlock _batchCountText;
        private TextBlock _selectAllLink;    // 批量条内「全选/取消全选」（"删除"左侧）

        /// <summary>已删会话 id 回传（当前已加载会话被删时 ChatPane 需重置，防"幽灵续聊"）。</summary>
        public event Action<IReadOnlyList<long>> ConversationsDeleted = delegate { };

        private UIElement BuildLeftFilterBar()
        {
            // 方案 G（用户定稿 2026-09-24，ZCode 同款）：左栏顶只放一个搜索入口
            // （🔍 图标 + "搜索"文字），点击弹出过滤浮层——文字输入 + 时间预设/自定义一体。
            // 条件生效中：入口右侧显示徽标（时间缩写或"已筛选"），浮层内可改/清除。
            _statusText.FontSize = 11;
            _statusText.Foreground = SessionManagerTheme.Text3;
            _statusText.VerticalAlignment = VerticalAlignment.Center;
            _statusText.TextTrimming = TextTrimming.CharacterEllipsis;

            _emptyHint = new TextBlock
            {
                FontSize = 11.5,
                Foreground = SessionManagerTheme.Text3,
                Text = SessionManagerText.T("search.empty"),
                Margin = new Thickness(12, 14, 12, 0),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };

            _clearAllLink = new TextBlock
            {
                FontSize = 11,
                Foreground = SessionManagerTheme.Accent,
                Cursor = Cursors.Hand,
                Text = SessionManagerText.T("search.clearFilter"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            _clearAllLink.MouseLeftButtonUp += (s, e) => ClearAllFilters();

            // 过滤浮层（Popup，锚定入口下方）：文字框 + 时间预设网格 + 自定义 + 应用/清除
            BuildFilterPopup();

            // 入口：🔍 + "搜索"（条件生效中追加徽标）
            _entryBadge = new TextBlock
            {
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = SessionManagerTheme.Accent,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var entryInner = new StackPanel { Orientation = Orientation.Horizontal };
            entryInner.Children.Add(MakeIcon(SearchIcon(), SessionManagerTheme.Text2));
            entryInner.Children.Add(new TextBlock
            {
                Text = SessionManagerText.T("search.entry"),
                FontSize = 12.5,
                Foreground = SessionManagerTheme.Text2,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, 0, 0)
            });
            entryInner.Children.Add(_entryBadge);
            _searchEntry = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 6, 12, 6),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = SessionManagerText.T("search.entryTip"),
                Child = entryInner
            };
            _searchEntry.MouseLeftButtonUp += (s, e) => ToggleFilterFlyout();

            var bar = new Border
            {
                Background = SessionManagerTheme.Panel,
                BorderBrush = SessionManagerTheme.RowBorder,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(6, 5, 6, 5)
            };
            var barDock = new DockPanel();
            // 复选批量模式入口（2026-09-25 删除功能）：进入后每行出现复选框 + 左栏底部批量条
            _selectToggleText = new TextBlock
            {
                Text = SessionManagerText.T("select.entry"),
                FontSize = 12.5,
                Foreground = SessionManagerTheme.Text2,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, 0, 0)
            };
            var selectInner = new StackPanel { Orientation = Orientation.Horizontal };
            selectInner.Children.Add(MakeIcon(ListIcon(), SessionManagerTheme.Text2));
            selectInner.Children.Add(_selectToggleText);
            _selectToggle = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 6, 12, 6),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = SessionManagerText.T("select.tip"),
                Child = selectInner
            };
            _selectToggle.MouseLeftButtonUp += (s, e) => ToggleSelectMode();
            // 条件生效中：入口右侧放"✕ 清除筛选"
            DockPanel.SetDock(_clearAllLink, Dock.Right);
            DockPanel.SetDock(_selectToggle, Dock.Right);
            barDock.Children.Add(_clearAllLink);
            barDock.Children.Add(_selectToggle);
            barDock.Children.Add(_searchEntry);
            bar.Child = barDock;
            return bar;
        }

        private static System.Windows.Shapes.Path MakeIcon(System.Windows.Media.Geometry data, System.Windows.Media.Brush stroke)
        {
            return new System.Windows.Shapes.Path
            {
                Data = data,
                Stroke = stroke,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        /// <summary>过滤浮层：文字输入 + 时间预设（点选即生效）+ 自定义双日期 + 应用/清除。</summary>
        private void BuildFilterPopup()
        {
            _searchBox.FontSize = 12.5;
            _searchBox.Padding = new Thickness(8, 6, 28, 6);
            _searchBox.VerticalContentAlignment = VerticalAlignment.Center;
            _searchBox.BorderThickness = new Thickness(0);
            _searchBox.Background = Brushes.Transparent;
            _searchBox.MinWidth = 220;

            _clearButton = new Button
            {
                Content = "✕",
                FontSize = 10,
                Width = 18,
                Height = 18,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = SessionManagerTheme.Text3,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Visibility = Visibility.Collapsed,
                ToolTip = SessionManagerText.T("search.clearTip")
            };
            _clearButton.Click += (s, e) => _searchBox.Clear();
            _searchBox.TextChanged += (s, e) =>
                _clearButton.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Collapsed : Visibility.Visible;

            var searchBorder = new Border
            {
                CornerRadius = new CornerRadius(7),
                BorderBrush = SessionManagerTheme.Border,
                BorderThickness = new Thickness(1),
                Background = SessionManagerTheme.Bg
            };
            var searchWrap = new Grid();
            searchWrap.Children.Add(_searchBox);
            searchWrap.Children.Add(_clearButton);
            searchBorder.Child = searchWrap;
            _searchBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; RunFilter(); }
                if (e.Key == Key.Escape) { e.Handled = true; CloseFilterFlyout(); }
            };

            _customFromDate = MakeCompactDatePicker();
            _customToDate = MakeCompactDatePicker();
            var applyBtn = new Button
            {
                Content = SessionManagerText.T("time.apply"),
                FontSize = 11.5,
                Padding = new Thickness(16, 4, 16, 4),
                Cursor = Cursors.Hand
            };
            applyBtn.Template = MakeRoundedButtonTemplate(6, Color.FromRgb(0x41, 0x76, 0xE6), Colors.White);
            var clearBtn = new Button
            {
                Content = SessionManagerText.T("time.clear"),
                FontSize = 11.5,
                Padding = new Thickness(16, 4, 16, 4),
                Cursor = Cursors.Hand
            };
            clearBtn.Template = MakeRoundedButtonTemplate(6,
                SessionManagerTheme.IsDark ? Color.FromRgb(0x2E, 0x2E, 0x38) : Color.FromRgb(0xEE, 0xF0, 0xF4),
                SessionManagerTheme.IsDark ? Colors.White : Color.FromRgb(0x1D, 0x1D, 0x1F));
            applyBtn.Click += (s, e) =>
            {
                if (_customFromDate.SelectedDate.HasValue || _customToDate.SelectedDate.HasValue)
                {
                    _customFrom = _customFromDate.SelectedDate;
                    _customTo = _customToDate.SelectedDate;
                    _activeChipIndex = ChipCustom;
                }
                // 无日期但有文字：应用=执行文字过滤并关闭（此前直接 return 显得"无效"）
                CloseFilterFlyout();
                RunFilter();
                RefreshTimeState();
                UpdateStatusLine();
            };
            clearBtn.Click += (s, e) => ClearAllFilters();

            var customLab = new TextBlock
            {
                Text = SessionManagerText.T("time.custom"),
                FontSize = 11,
                Foreground = SessionManagerTheme.Text3,
                Margin = new Thickness(0, 12, 0, 6)
            };
            // 日期行用星列自适应：固定 128+128 在左栏（240~300px）必然溢出，右日期被右侧内容区遮住=“显示不完整”
            var dateRow = new Grid();
            dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tilde = new TextBlock
            {
                Text = "~",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            Grid.SetColumn(_customFromDate, 0);
            Grid.SetColumn(tilde, 1);
            Grid.SetColumn(_customToDate, 2);
            dateRow.Children.Add(_customFromDate);
            dateRow.Children.Add(tilde);
            dateRow.Children.Add(_customToDate);
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            clearBtn.Margin = new Thickness(8, 0, 0, 0);
            btnRow.Children.Add(applyBtn);
            btnRow.Children.Add(clearBtn);

            // 浮层自带 Padding，内层 panel 不再重复 Margin（曾双重 12=两侧白吃 24px，本就拥挤的左栏更放不下日期行）
            var panel = new StackPanel();
            panel.Children.Add(searchBorder);
            panel.Children.Add(customLab);
            panel.Children.Add(dateRow);
            panel.Children.Add(btnRow);

            // 阴影与内容分层：DropShadowEffect 会让承载它的可视子树退化为灰度抗锯齿（ClearType 失效）
            // ——文字因此“模糊发虚”。空 Border 单独扛特效，文字放无特效的上层 Border 保持 ClearType。
            _flyoutShadow = new Border
            {
                Background = SessionManagerTheme.Bg,
                BorderBrush = SessionManagerTheme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(6, 2, 6, 6),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 16,
                    ShadowDepth = 2,
                    Opacity = 0.28
                },
                Visibility = Visibility.Collapsed
            };

            _filterFlyout = new Border
            {
                Background = SessionManagerTheme.Bg,
                BorderBrush = SessionManagerTheme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(6, 2, 6, 6),
                Padding = new Thickness(12),
                Visibility = Visibility.Collapsed,
                Child = panel
            };
        }

        internal void ToggleFilterFlyout()
        {
            bool open = _filterFlyout.Visibility != Visibility.Visible;
            _filterFlyout.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _flyoutShadow.Visibility = _filterFlyout.Visibility;
            if (open)
            {
                // 浮层卡插到左栏（过滤条下方、覆盖列表上方——ZIndex 压列表）；阴影层在同格垫底
                if (_flyoutHost != null)
                {
                    if (!_flyoutHost.Children.Contains(_flyoutShadow))
                    {
                        _flyoutHost.Children.Add(_flyoutShadow);
                        System.Windows.Controls.Panel.SetZIndex(_flyoutShadow, 99);
                    }
                    if (!_flyoutHost.Children.Contains(_filterFlyout))
                    {
                        _flyoutHost.Children.Add(_filterFlyout);
                        System.Windows.Controls.Panel.SetZIndex(_filterFlyout, 100);
                    }
                }
                _searchBox.Focus();
            }
        }

        private void CloseFilterFlyout()
        {
            if (_filterFlyout != null) _filterFlyout.Visibility = Visibility.Collapsed;
            if (_flyoutShadow != null) _flyoutShadow.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// 点击浮层/搜索入口之外收起浮层（用户要求 2026-09-25）。
        /// 挂在视图根的 PreviewMouseDown（不置 Handled=外部点击仍照常生效）。
        /// 落在 Popup（DatePicker 日历、月份下拉）内的点击其原源不在本视图可视树，
        /// 不当作“外部点击”，否则选日期会把浮层关掉。
        /// </summary>
        private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_filterFlyout == null) return;
            var src = e.OriginalSource as DependencyObject;
            if (!IsDescendantOf(this, src)) return;
            // 行菜单：点其外收起（确认框有遮罩，不在此处理）
            if (_rowMenu != null && _rowMenu.Visibility == Visibility.Visible && !IsDescendantOf(_rowMenu, src))
                CloseRowMenu();
            if (_filterFlyout.Visibility != Visibility.Visible) return;
            if (IsDescendantOf(_filterFlyout, src)) return;
            if (_searchEntry != null && IsDescendantOf(_searchEntry, src)) return;
            CloseFilterFlyout();
        }

        private void ClearAllFilters()
        {
            _searchBox.Clear();
            _customFrom = _customTo = null;
            if (_customFromDate != null) _customFromDate.SelectedDate = null;
            if (_customToDate != null) _customToDate.SelectedDate = null;
            SelectTimeChip(0);
        }

        private System.Windows.Controls.Panel _statusRow;

        /// <summary>圆角按钮模板（纯色底+hover/按下加深；CornerRadius 与输入框一致）。</summary>
        private static ControlTemplate MakeRoundedButtonTemplate(double radius, Color baseColor, Color foreground)
        {
            var tpl = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "root";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetValue(Border.BackgroundProperty, new SolidColorBrush(baseColor));
            border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            // 缺 ContentPresenter = Button.Content 不渲染（"搜索按钮看不到"根因）；
            // 文字前景要挂在 presenter 上（TextElement.Foreground），挂 Border 不影响内容。
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            presenter.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, new SolidColorBrush(foreground));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            var triggerHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            triggerHover.Setters.Add(new Setter(Border.BackgroundProperty,
                new SolidColorBrush(Color.FromRgb(
                    (byte)(baseColor.R * 88 / 100), (byte)(baseColor.G * 88 / 100), (byte)(baseColor.B * 88 / 100))),
                "root"));
            var triggerPress = new Trigger { Property = Button.IsPressedProperty, Value = true };
            triggerPress.Setters.Add(new Setter(Border.BackgroundProperty,
                new SolidColorBrush(Color.FromRgb(
                    (byte)(baseColor.R * 76 / 100), (byte)(baseColor.G * 76 / 100), (byte)(baseColor.B * 76 / 100))),
                "root"));
            tpl.Triggers.Add(triggerHover);
            tpl.Triggers.Add(triggerPress);
            // 禁用态（如确认框"删除"按钮未过门槛）：灰底，避免"看起来可点却点不动"
            var triggerDisabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            triggerDisabled.Setters.Add(new Setter(Border.BackgroundProperty,
                new SolidColorBrush(SessionManagerTheme.IsDark ? Color.FromRgb(0x3A, 0x3A, 0x44) : Color.FromRgb(0xC9, 0xC9, 0xCF)), "root"));
            tpl.Triggers.Add(triggerDisabled);
            tpl.VisualTree = border;
            return tpl;
        }

        /// <summary>紧凑 DatePicker（浮层内视觉统一：宽度收紧、深浅主题字色）。</summary>
        private DatePicker MakeCompactDatePicker()
        {
            bool dark = SessionManagerTheme.IsDark;
            var dp = new DatePicker
            {
                FontSize = 11.5,
                Padding = new Thickness(6, 3, 2, 3),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                MinWidth = 88,
                Background = new SolidColorBrush(dark ? Color.FromRgb(0x1C, 0x1C, 0x24) : Colors.White),
                Foreground = SessionManagerTheme.Text1,
                BorderBrush = SessionManagerTheme.Border,
                BorderThickness = new Thickness(1)
            };
            return dp;
        }

        /// <summary>WPF 可视树后代判定（Popup 内容守卫用）。</summary>
        private static bool IsDescendantOf(System.Windows.DependencyObject ancestor, System.Windows.DependencyObject node)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, ancestor)) return true;
                node = System.Windows.Media.VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        private static System.Windows.Media.Geometry SearchIcon()
        {
            return System.Windows.Media.Geometry.Parse("M10.5,3.5 A7,7 0 1 1 3.5,10.5 A7,7 0 1 1 10.5,3.5 Z M15.8,15.8 L20,20");
        }

        /// <summary>"选择"入口图标（两行清单，多选语义）。</summary>
        private static System.Windows.Media.Geometry ListIcon()
        {
            return System.Windows.Media.Geometry.Parse("M2,5 L18,5 M2,12 L18,12");
        }

        /// <summary>时间状态 → 入口徽标（预设网格已移除，仅保留自定义区间）。SelectTimeChip/应用/清除后统一走此。</summary>
        private void RefreshTimeState()
        {
            bool hasFilter = _activeChipIndex > 0 || !string.IsNullOrEmpty(_searchBox.Text);
            if (hasFilter)
            {
                _entryBadge.Text = _activeChipIndex > 0 ? TimeShortLabel() : SessionManagerText.T("filter.active");
                _entryBadge.Visibility = Visibility.Visible;
            }
            else
            {
                _entryBadge.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>当前时间条件短标签（胶囊与结果条共用）。</summary>
        private string TimeShortLabel()
        {
            if (_activeChipIndex == ChipCustom)
            {
                string f = _customFrom?.ToString("MM.dd") ?? "…";
                string t = _customTo?.ToString("MM.dd") ?? "…";
                return f + "-" + t;
            }
            return SessionManagerText.T("time.all");
        }

        private int _activeChipIndex;
        private DateTime? _customFrom;
        private DateTime? _customTo;
        private Popup _customRangePopup;
        private DatePicker _customFromDate;
        private DatePicker _customToDate;

        private const int ChipCustom = 4;

        private void SelectTimeChip(int index)
        {
            _activeChipIndex = index;
            if (_customRangePopup != null) _customRangePopup.IsOpen = false;
            RunFilter();
            RefreshTimeState();
            UpdateStatusLine();
        }



        // ── 主布局（Tab化 T3）：左栏 + 内容区（头部窄带两Tab共用 + TabControl）──

        private UIElement BuildMainColumns()
        {
            var grid = new Grid();
            // 三列配比 = 75 : 115 : 156（用户定稿 2026-09-27）：左栏 : 轨迹表 : 步骤详情，
            // 两条分隔条各固定 5px、不参与比例。故主网格左栏 75★、内容区 115+156=271★；
            // 轨迹 Tab 内部再按 115★:156★ 切（会话 Tab 是全宽，不受影响）。
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(75, GridUnitType.Star), MinWidth = 240 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(271, GridUnitType.Star), MinWidth = 620 });

            grid.Children.Add(BuildLeftColumn());
            Grid.SetColumn(grid.Children[grid.Children.Count - 1], 0);
            var split1 = new GridSplitter { Width = 5, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = SessionManagerTheme.Panel };
            grid.Children.Add(split1);
            Grid.SetColumn(split1, 1);
            grid.Children.Add(BuildContentArea());
            Grid.SetColumn(grid.Children[grid.Children.Count - 1], 2);
            return grid;
        }

        /// <summary>内容区：会话头部窄带（两 Tab 共用）+ TabControl（会话/轨迹）。</summary>
        private UIElement BuildContentArea()
        {
            var grid = new Grid();
            // 内容区底色取 Panel：TabControl/云母缝隙处不得露出窗口白底（否则左右列之间出现细白线）
            grid.Background = SessionManagerTheme.Panel;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            grid.Children.Add(BuildHeaderBand());
            Grid.SetRow(grid.Children[grid.Children.Count - 1], 0);

            // Tab 头样式：极简下划线式
            _tabs.Background = Brushes.Transparent;
            _tabs.BorderThickness = new Thickness(0);
            _tabs.Margin = new Thickness(0, 6, 0, 0);
            var tabChat = new TabItem { Header = SessionManagerText.T("tab.chat"), Content = BuildChatTab() };
            var tabTrace = new TabItem { Header = SessionManagerText.T("tab.trace"), Content = BuildTrajectoryTab() };
            StyleTabItem(tabChat);
            StyleTabItem(tabTrace);
            _tabs.Items.Add(tabChat);
            _tabs.Items.Add(tabTrace);
            _tabs.SelectionChanged += (s, e) =>
            {
                LastTabIndex = _tabs.SelectedIndex;
                if (_tabs.SelectedIndex == TabChat) ApplyPendingChat();
            };
            _tabs.SelectedIndex = LastTabIndex;
            grid.Children.Add(_tabs);
            Grid.SetRow(_tabs, 1);
            return grid;
        }

        private void StyleTabItem(TabItem item)
        {
            item.FontSize = 12.5;
            item.Padding = new Thickness(14, 5, 14, 5);
            item.Foreground = SessionManagerTheme.Text2;
            // 覆盖默认 Aero TabItem 的凸起按钮外观：扁平圆角胶囊（hover 浅底 / 选中柔色底+强调字），与全局圆角柔色语言一致
            item.Template = BuildSoftTabItemTemplate();
        }

        /// <summary>会话/轨迹 Tab 头模板：透明底 + 圆角胶囊；hover=HoverBg，选中=强调色浅底 + 强调字 SemiBold（柔和、与整体一致）。</summary>
        private static ControlTemplate BuildSoftTabItemTemplate()
        {
            bool dark = SessionManagerTheme.IsDark;
            var hoverBg = new SolidColorBrush(dark ? Color.FromRgb(0x31, 0x31, 0x3B) : Color.FromRgb(0xF0, 0xF2, 0xF6));
            var selectedBg = new SolidColorBrush(dark ? Color.FromRgb(0x23, 0x2C, 0x42) : Color.FromRgb(0xE4, 0xED, 0xFD));
            hoverBg.Freeze();
            selectedBg.Freeze();

            var tpl = new ControlTemplate(typeof(TabItem));
            var bg = new FrameworkElementFactory(typeof(Border));
            bg.Name = "bg";
            bg.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            bg.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bg.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));
            bg.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding")
            { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.Name = "header";
            presenter.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetBinding(System.Windows.Documents.TextElement.ForegroundProperty, new System.Windows.Data.Binding("Foreground")
            { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            bg.AppendChild(presenter);
            tpl.VisualTree = bg;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "bg"));
            var selected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Border.BackgroundProperty, selectedBg, "bg"));
            // ⚠ 选中态的字重/字色只许打在表头(header)上：直接设在 TabItem 上会经属性继承把**整个 Tab 内容**
            // 变成半粗/强调色（思考卡、工具卡、轨迹行、详情正文全部被“加粗”——用户反馈 2026-09-26 的根因）。
            selected.Setters.Add(new Setter(System.Windows.Documents.TextElement.FontWeightProperty, FontWeights.SemiBold, "header"));
            selected.Setters.Add(new Setter(System.Windows.Documents.TextElement.ForegroundProperty, SessionManagerTheme.Accent, "header"));
            tpl.Triggers.Add(hover);
            tpl.Triggers.Add(selected);   // 后声明的 selected 覆盖 hover
            return tpl;
        }

        /// <summary>"会话"Tab：聊天面板同款只读回放（全宽）。顶部 1px 分隔线与"轨迹"Tab 保持一致。</summary>
        private UIElement BuildChatTab()
        {
            var border = new Border
            {
                Background = SessionManagerTheme.Panel,
                BorderBrush = SessionManagerTheme.RowBorder,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(6, 4, 4, 0),
                Child = _chatHost
            };
            return border;
        }

        /// <summary>会话头部窄带：标题（左）+ 统计（同一行右端；两 Tab 共用）。
        /// "在聊天中打开"按钮已移除——打开路径保留双击行手势，2026-09-24 用户定稿。
        /// 元信息原在标题下一行，2026-09-26 用户定稿移到标题行右上角，头部由两行收成一行。</summary>
        private UIElement BuildHeaderBand()
        {
            var header = new Border
            {
                Background = SessionManagerTheme.Panel,
                BorderBrush = SessionManagerTheme.RowBorder,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(14, 8, 14, 8)
            };
            _headerTitle.FontSize = 13.5;
            _headerTitle.FontWeight = FontWeights.SemiBold;
            _headerTitle.Foreground = SessionManagerTheme.Text1;
            _headerTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            _headerTitle.VerticalAlignment = VerticalAlignment.Center;
            _headerMeta.FontSize = 11;
            _headerMeta.Foreground = SessionManagerTheme.Text3;
            _headerMeta.TextTrimming = TextTrimming.CharacterEllipsis;
            _headerMeta.VerticalAlignment = VerticalAlignment.Center;
            // 标题占星列、元信息用 Auto 列贴右端（同一行）：Auto 列不拉伸，自然贴到右上角
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _headerMeta.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(_headerTitle, 0);
            Grid.SetColumn(_headerMeta, 1);
            row.Children.Add(_headerTitle);
            row.Children.Add(_headerMeta);
            header.Child = row;
            return header;
        }

        private UIElement BuildLeftColumn()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 批量条（复选模式）

            // 过滤条（用户定稿 2026-09-24：过滤功能放左侧栏位顶部）
            var filterBar = BuildLeftFilterBar();

            // 方案G 浮层卡：窗口内覆盖层（不用 Popup——独立 HWND 坐标在无属主独立线程窗上乱跑）。
            // 放 Row0 内的嵌套 Grid：过滤条 + 浮层卡同格叠放，展开时浮层卡把过滤条下推、覆盖列表上方。
            var topCell = new Grid();
            topCell.Children.Add(filterBar);
            grid.Children.Add(topCell);
            Grid.SetRow(topCell, 0);
            _flyoutHost = topCell;

            // 列表区（浏览/搜索同款 UI——用户定稿 2026-09-24：搜索结果按浏览态显示，只是数据被过滤）
            var lists = new Grid();
            var browseScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            ChatHostControl.InstallOverlayScrollBarStyle(browseScroll, SessionManagerTheme.Bg);
            browseScroll.Content = _browseList;
            lists.Children.Add(browseScroll);
            lists.Children.Add(_emptyHint);
            grid.Children.Add(lists);
            Grid.SetRow(lists, 1);

            grid.Children.Add(BuildBatchBar());
            Grid.SetRow(_batchBar, 2);

            UpdateLeftVisibility();
            _vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(SessionManagerVm.SearchMode)) UpdateLeftVisibility();
            };
            return grid;
        }

        private void UpdateLeftVisibility()
        {
            // 浏览/搜索同款列表（用户定稿）——数据源切换：全量 ⇄ 命中伪分组，整树重建
            RebuildBrowseList(scrollHome: true);
            UpdateStatusLine();
        }

        /// <summary>左栏底部批量条（复选模式可见）：已选计数 + 删除 + 取消。</summary>
        private UIElement BuildBatchBar()
        {
            _batchCountText = new TextBlock
            {
                FontSize = 12,
                Foreground = SessionManagerTheme.Text2,
                VerticalAlignment = VerticalAlignment.Center
            };
            var deleteBtn = new Button
            {
                Content = SessionManagerText.T("btn.delete"),
                FontSize = 11.5,
                Padding = new Thickness(16, 4, 16, 4),
                Cursor = Cursors.Hand
            };
            deleteBtn.Template = MakeRoundedButtonTemplate(6, Color.FromRgb(0xE0, 0x3B, 0x3B), Colors.White);
            deleteBtn.Click += (s, e) => DeleteCheckedWithConfirm();
            var cancelBtn = new Button
            {
                Content = SessionManagerText.T("btn.cancel"),
                FontSize = 11.5,
                Padding = new Thickness(16, 4, 16, 4),
                Cursor = Cursors.Hand,
                Margin = new Thickness(8, 0, 0, 0)
            };
            cancelBtn.Template = MakeRoundedButtonTemplate(6,
                SessionManagerTheme.IsDark ? Color.FromRgb(0x2E, 0x2E, 0x38) : Color.FromRgb(0xEE, 0xF0, 0xF4),
                SessionManagerTheme.IsDark ? Colors.White : Color.FromRgb(0x1D, 0x1D, 0x1F));
            cancelBtn.Click += (s, e) => ToggleSelectMode(false);
            // 全选/取消全选（用户 2026-09-26 提出：放在"删除"左侧；Ctrl+A 太隐蔽，几百条会话需要一键全选）
            _selectAllLink = new TextBlock
            {
                FontSize = 12,
                Foreground = SessionManagerTheme.Accent,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            _selectAllLink.MouseLeftButtonUp += (s, e) => ToggleAllChecked();
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
            btnRow.Children.Add(_selectAllLink);
            btnRow.Children.Add(deleteBtn);
            btnRow.Children.Add(cancelBtn);
            var dock = new DockPanel();
            DockPanel.SetDock(btnRow, Dock.Right);
            dock.Children.Add(btnRow);
            dock.Children.Add(_batchCountText);
            _batchBar = new Border
            {
                Background = SessionManagerTheme.Panel,
                BorderBrush = SessionManagerTheme.RowBorder,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(10, 7, 10, 7),
                Visibility = Visibility.Collapsed,
                Child = dock
            };
            return _batchBar;
        }

        /// <summary>状态行/空态/清除筛选 的可见性与文案（搜索态=N 条结果+时间筛选；空态给引导）。</summary>
        private void UpdateStatusLine()
        {
            string TimeLabel()
            {
                var label = TimeShortLabel();
                return _activeChipIndex > 0 ? " · " + label : "";
            }
            bool filtering = _vm.SearchMode || _activeChipIndex > 0;
            if (_statusRow != null)
                _statusRow.Visibility = filtering ? Visibility.Visible : Visibility.Collapsed;
            if (_vm.SearchMode)
            {
                _statusText.Text = SessionManagerText.F("search.results", _vm.SearchHits.Count) + TimeLabel();
                _emptyHint.Visibility = _vm.SearchHits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                _clearAllLink.Visibility = Visibility.Visible;
            }
            else
            {
                // 纯时间过滤（无文字）：结果条显示"N 条结果 · 时间"
                _statusText.Text = filtering ? SessionManagerText.F("search.results", _vm.SearchHits.Count) + TimeLabel() : "";
                _emptyHint.Visibility = Visibility.Collapsed;
                _clearAllLink.Visibility = filtering ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void RebuildBrowseList(bool scrollHome = false)
        {
            // 卡顿治理（2026-09-24 用户实测"所有操作都卡顿"）：树只在打开/搜索态返回时重建；
            // 选中变化走 UpdateSelectionVisuals 只翻行高亮，不再整树重建（此前每次点选都重建
            // 全部分组行=几百个控件实例化）。组 PropertyChanged 订阅只挂一次（此前每次重建
            // 重复订阅，闭包引用旧面板泄漏且回调翻倍）。
            _sessionRowsByGroup.Clear();
            _wiredGroups.Clear();
            var panel = new StackPanel();
            // 会话行事件经路由冒泡到容器统一接（各组的行共享）
            panel.AddHandler(SessionRowControl.SelectedEvent, new RoutedEventHandler(OnSessionSelected));
            panel.AddHandler(SessionRowControl.OpenRequestedEvent, new RoutedEventHandler(OnSessionOpen));
            foreach (var g in _vm.ActiveGroups)
            {
                var groupStack = new StackPanel();
                var groupHeader = new FileGroupHeaderControl { DataContext = g, SelectMode = _vm.SelectMode };
                groupHeader.AddHandler(FileGroupHeaderControl.CheckChangedEvent, new RoutedEventHandler(OnGroupCheckChanged));
                groupHeader.AddHandler(FileGroupHeaderControl.ContextMenuRequestedEvent, new RoutedEventHandler(OnGroupContextMenu));
                groupStack.Children.Add(groupHeader);
                var sp = new StackPanel();
                void RefreshSessions()
                {
                    sp.Children.Clear();
                    var rows = new List<SessionRowControl>();
                    foreach (var s in g.VisibleSessions)
                    {
                        var row = new SessionRowControl { DataContext = s };
                        row.IsSelectedRow = ReferenceEquals(_vm.SelectedSession, s);
                        row.SelectMode = _vm.SelectMode;
                        row.IsCheckedRow = s.IsChecked;
                        row.AddHandler(SessionRowControl.CheckChangedEvent, new RoutedEventHandler(OnRowCheckChanged));
                        row.AddHandler(SessionRowControl.ContextMenuRequestedEvent, new RoutedEventHandler(OnRowContextMenu));
                        rows.Add(row);
                        sp.Children.Add(row);
                    }
                    if (g.OverflowText != null)
                    {
                        // 溢出行（用户 2026-09-25：文案"显示全部"，做成居中胶囊 + 展开箭头 + hover 反馈）
                        var chevron = new System.Windows.Shapes.Path
                        {
                            Data = System.Windows.Media.Geometry.Parse("M1,1 L5,5 L9,1"),
                            Stroke = SessionManagerTheme.Accent,
                            StrokeThickness = 1.6,
                            StrokeStartLineCap = PenLineCap.Round,
                            StrokeEndLineCap = PenLineCap.Round,
                            Width = 10,
                            Height = 6,
                            Stretch = Stretch.Uniform,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 6, 0)
                        };
                        var label = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            HorizontalAlignment = HorizontalAlignment.Center
                        };
                        label.Children.Add(chevron);
                        label.Children.Add(new TextBlock
                        {
                            Text = g.OverflowText,
                            FontSize = 12,
                            Foreground = SessionManagerTheme.Accent,
                            VerticalAlignment = VerticalAlignment.Center
                        });
                        var more = new Border
                        {
                            CornerRadius = new CornerRadius(7),
                            Background = Brushes.Transparent,
                            Margin = new Thickness(30, 3, 10, 5),
                            Padding = new Thickness(10, 6, 10, 6),
                            Cursor = Cursors.Hand,
                            Child = label
                        };
                        more.MouseEnter += (s2, e2) => more.Background = SessionManagerTheme.HoverBg;
                        more.MouseLeave += (s2, e2) => more.Background = Brushes.Transparent;
                        more.MouseLeftButtonUp += (s2, e2) => g.ShowAll = true;
                        sp.Children.Add(more);
                    }
                    _sessionRowsByGroup[g] = rows;
                }
                if (_wiredGroups.Add(g))
                {
                    g.PropertyChanged += (s, e) =>
                    {
                        if (e.PropertyName == nameof(FileGroupVm.VisibleSessions) || e.PropertyName == nameof(FileGroupVm.OverflowText))
                            Dispatcher.BeginInvoke((Action)RefreshSessions);
                    };
                }
                RefreshSessions();
                groupStack.Children.Add(sp);
                panel.Children.Add(groupStack);
            }
            _browseList.Content = panel;
            if (scrollHome)
                FindBrowseScroll()?.ScrollToHome();
        }

        /// <summary>选中变化只翻行高亮（不重建树——卡顿治理主刀）。</summary>
        private void UpdateSelectionVisuals()
        {
            foreach (var rows in _sessionRowsByGroup.Values)
            {
                foreach (var row in rows)
                {
                    var sel = row.DataContext is SessionRowVm vm && ReferenceEquals(_vm.SelectedSession, vm);
                    if (row.IsSelectedRow != sel) row.IsSelectedRow = sel;
                }
            }
        }

        private ScrollViewer FindBrowseScroll() => _browseList.Parent as ScrollViewer;

        private static DataTemplate MakeRowTemplate<TRow>() where TRow : FrameworkElement, new()
        {
            var factory = new FrameworkElementFactory(typeof(TRow));
            factory.SetBinding(FrameworkElement.DataContextProperty, new System.Windows.Data.Binding("."));
            // 显式 ItemTemplate 场景无需 DataType（typeof(object) 会抛 ArgumentException）
            return new DataTemplate { VisualTree = factory };
        }

        // ── "轨迹"Tab：轨迹表 + 步骤详情 ──

        /// <summary>"轨迹"Tab：轨迹表（左）+ 步骤详情（右）两列（Tab化 T3 平移自原中/右栏）。
        /// 列宽比 115:156（用户定稿 2026-09-27，与左栏合起来即三列 75:115:156）。</summary>
        private UIElement BuildTrajectoryTab()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(115, GridUnitType.Star), MinWidth = 340 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(156, GridUnitType.Star), MinWidth = 360 });

            grid.Children.Add(BuildTrajectoryListColumn());
            Grid.SetColumn(grid.Children[grid.Children.Count - 1], 0);
            var split = new GridSplitter { Width = 5, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Brushes.Transparent };
            grid.Children.Add(split);
            Grid.SetColumn(split, 1);
            grid.Children.Add(BuildRightColumn());
            Grid.SetColumn(grid.Children[grid.Children.Count - 1], 2);
            // 顶部 1px 分隔线：与"会话"Tab 的外壳一致（用户 2026-09-26 指出两 Tab 不一致——
            // 少了这条线，切到"轨迹"时 Tab 头下方就没有分隔，看着像断了）
            return new Border
            {
                BorderBrush = SessionManagerTheme.RowBorder,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = grid
            };
        }

        private UIElement BuildTrajectoryListColumn()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _middleEmpty.Text = SessionManagerText.T("trace.pick");
            _middleEmpty.FontSize = 12.5;
            _middleEmpty.Foreground = SessionManagerTheme.Text3;
            _middleEmpty.Margin = new Thickness(16, 18, 16, 0);
            grid.Children.Add(_middleEmpty);
            Grid.SetRow(_middleEmpty, 0);

            _stepList.SetValue(VirtualizingStackPanel.IsVirtualizingProperty, true);
            ScrollViewer.SetHorizontalScrollBarVisibility(_stepList, ScrollBarVisibility.Disabled);
            _stepList.BorderThickness = new Thickness(0);
            _stepList.Background = Brushes.Transparent;
            ChatHostControl.InstallSubtleScrollBarStyle(_stepList, SessionManagerTheme.Bg);
            _stepList.ItemTemplate = MakeRowTemplate<TraceStepRowControl>();
            _stepList.AddHandler(TraceStepRowControl.SelectedEvent, new RoutedEventHandler(OnStepSelected));
            _stepList.SelectionChanged += (s, e) =>
            {
                if (_stepList.SelectedItem is TraceStepRowVm vm)
                {
                    _vm.SelectedStep = vm;
                    _detailHost.DataContext = vm;
                }
            };
            grid.Children.Add(_stepList);
            Grid.SetRow(_stepList, 1);

            _vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(SessionManagerVm.Trace)) Dispatcher.BeginInvoke((Action)(() =>
                {
                    _stepList.ItemsSource = _vm.StepRows;
                    var has = _vm.StepRows.Count > 0;
                    _stepList.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
                    _middleEmpty.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
                    if (has) _stepList.SelectedIndex = 0;
                    _detailHost.DataContext = _vm.SelectedStep;
                }));
                if (e.PropertyName == nameof(SessionManagerVm.SelectedSession)) Dispatcher.BeginInvoke((Action)(() =>
                {
                    var row = _vm.SelectedSession;
                    if (row == null) return;
                    _headerTitle.Text = row.Title;
                    var t = row.Model;
                    _headerMeta.Text = SessionManagerText.F("hdr.meta", row.TimeText, t.Turns, t.ToolCalls)
                        + (t.ErrorCount > 0 ? SessionManagerText.F("hdr.errors", t.ErrorCount) : "")
                        + SessionManagerText.F("hdr.tokens",
                            WinAgent.Core.Agent.RunMetricsText.FmtTokensCompact(t.TotalInputTokens + t.TotalCompletionTokens));
                    UpdateSelectionVisuals();  // 卡顿治理：只翻高亮，不重建树
                }));
            };
            return grid;
        }

        private UIElement BuildRightColumn()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            ChatHostControl.InstallSubtleScrollBarStyle(scroll, SessionManagerTheme.Bg);
            var detail = new StepDetailControl();
            _detailHost.Content = detail;
            // ContentControl 的 DataContext 变化透传给 detail
            _detailHost.DataContextChanged += (s, e) => detail.DataContext = _detailHost.DataContext;
            scroll.Content = detail;
            var border = new Border
            {
                BorderBrush = SessionManagerTheme.RowBorder,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Child = scroll
            };
            return border;
        }

        // ── 事件处理 ──

        private void OnSessionSelected(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as SessionRowControl)?.DataContext is SessionRowVm row && !ReferenceEquals(_vm.SelectedSession, row))
                BeginLoadTrace(row);
        }

        private void OnSessionOpen(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as SessionRowControl)?.DataContext is SessionRowVm row)
            {
                // 双击 = 在本窗"打开"该会话（切到"会话"Tab 看回放）。
                // 用户定稿 2026-09-26：不再打开聊天面板——会话管理窗自带回放，双击只影响本窗。
                // 注意双击的 MouseDown 先于该行的 MouseUp(选中) 到达，故这里自己选中并加载。
                if (!ReferenceEquals(_vm.SelectedSession, row)) BeginLoadTrace(row);
                _tabs.SelectedIndex = TabChat;   // 切页会触发 ApplyPendingChat；未加载完则由加载回调补
            }
        }

        private void OnSearchHitSelected(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as SearchHitRowControl)?.DataContext is SearchHitVm hit)
            {
                _vm.SelectedSession = null;
                BeginLoadTraceForSearchHit(hit);
            }
        }

        private void OnStepSelected(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as TraceStepRowControl)?.DataContext is TraceStepRowVm vm)
            {
                _stepList.SelectedItem = vm;
                _vm.SelectedStep = vm;
                _detailHost.DataContext = vm;
            }
        }

        /// <summary>后台加载轨迹+回放项（审核 A P2-6：序号守卫防串代 + IsLoaded 存活检查——WPF Dispatcher 迟到不抛）。
        /// 同一趟后台任务里顺带构建"会话"Tab 的聊天回放项（HistoryMessageBuilder 共享转换）。</summary>
        private void BeginLoadTrace(SessionRowVm row)
        {
            _vm.SelectedSession = row;
            BeginLoadConversationData(row.Id, null);
        }

        private void BeginLoadTraceForSearchHit(SearchHitVm hit)
        {
            _vm.SelectedSession = null;
            BeginLoadConversationData(hit.Id, hit);
        }

        private void BeginLoadConversationData(long id, SearchHitVm hitHeader)
        {
            int seq = ++_traceLoadSeq;
            var chatOpts = _chatOpts;
            Task.Run(() =>
            {
                try
                {
                    var messages = _vm.Store.LoadMessages(id);
                    var events = _vm.Store.LoadEvents(id);
                    var chatItems = HistoryMessageBuilder.Build(messages, chatOpts);
                    Dispatcher.BeginInvoke((Action)(() =>
                    {
                        if (!IsLoaded || seq != _traceLoadSeq) return;
                        _vm.LoadTraceFrom(id, messages, events);
                        _pendingChatItems = chatItems.Items;
                        _pendingChatConvId = id;
                        // 卡顿治理：回放渲染（可能几百条消息全量实例化）降 Background 优先级，
                        // 让点选的即时反馈（高亮/轨迹表）先上屏。
                        if (_tabs.SelectedIndex == TabChat)
                            Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)ApplyPendingChat);
                        if (hitHeader != null)
                        {
                            _headerTitle.Text = hitHeader.Title;
                            _headerMeta.Text = hitHeader.FileName + " · " + hitHeader.TimeText +
                                (string.IsNullOrEmpty(hitHeader.Snippet) ? "" : " · " + hitHeader.Snippet);
                        }
                    }));
                }
                catch (Exception ex)
                {
                    WinAgent.Core.Services.AppLogger.Error($"[SessionManager] 会话数据加载失败(#{id}): {ex.Message}");
                }
            });
        }

        /// <summary>应用待回放项到"会话"Tab（懒加载：仅当有新会话待放时）。</summary>
        private void ApplyPendingChat()
        {
            if (_pendingChatItems == null || _pendingChatConvId == _lastChatConvId) return;
            _lastChatConvId = _pendingChatConvId;
            _chatHost.SetMessages(_pendingChatItems);
            _chatHost.ScrollToEnd();
        }

        // ── 搜索 ──

        /// <summary>显式过滤（用户定稿 2026-09-24：点【搜索】/切 chip 触发）。
        /// 空文字+时间=纯时间过滤；文字时间全默认=回浏览树。</summary>
        private void RunFilter()
        {
            string query = _searchBox.Text.Trim();
            var range = ResolveTimeRange(_activeChipIndex);
            bool hasRange = range != null && (range.Item1 != null || range.Item2 != null);
            int seq = ++_searchSeq;
            if (query.Length == 0 && !hasRange)
            {
                _vm.ApplySearch(null, null, null);
                UpdateLeftVisibility();
                return;
            }
            _statusText.Text = SessionManagerText.T("search.searching");
            var from = range?.Item1;
            var to = range?.Item2;
            Task.Run(() =>
            {
                try
                {
                    var hits = _vm.Store.Search(query, from, to, 100);
                    Dispatcher.BeginInvoke((Action)(() =>
                    {
                        if (!IsLoaded || seq != _searchSeq) return;
                        if (query.Length == 0) _vm.ApplySearchResults("", hits);
                        else _vm.ApplySearchResults(query, hits);
                        UpdateLeftVisibility();
                    }));
                }
                catch (Exception ex)
                {
                    WinAgent.Core.Services.AppLogger.Error($"[SessionManager] 过滤失败: {ex.Message}");
                }
            });
        }

        /// <summary>时间过滤 → UTC 范围（本地时区换算）。仅自定义区间：闭区间转 [起 00:00, 止+1天)
        /// 半开区间（SQL 约定 >= from AND &lt; to）；可只填一端。</summary>
        private Tuple<DateTime?, DateTime?> ResolveTimeRange(int selectedIndex)
        {
            if (selectedIndex != ChipCustom) return null;
            DateTime? from = _customFrom?.ToUniversalTime();
            DateTime? to = _customTo?.AddDays(1).ToUniversalTime();
            return Tuple.Create(from, to);
        }

        // ── 删除 / 批量删除（2026-09-25）──
        // 决策（用户 2026-09-25）：入口=右键菜单+复选批量模式；不做回收兜底；哨兵组允许整组删但特别警示；
        // 文件层删除覆盖"当前已加载会话所属文件"；运行中会话按全进程登记表剔除；删除后焦点移到最近存活行。

        /// <summary>过滤条"选择"入口：进入/退出复选批量模式（internal：测试驱动）。</summary>
        internal void ToggleSelectMode() => ToggleSelectMode(!_vm.SelectMode);

        private void ToggleSelectMode(bool on)
        {
            if (_vm.SelectMode == on) return;
            if (!on) _vm.ClearChecked();
            _vm.SelectMode = on;
            if (_selectToggleText != null) _selectToggleText.Text = SessionManagerText.T(on ? "select.exit" : "select.entry");
            if (_batchBar != null) _batchBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            UpdateBatchCount();
            RebuildBrowseList();   // 行/组头重建以显示或隐藏复选框
        }

        /// <summary>批量条计数 + 全选/取消全选标签（随勾选状态刷新）。</summary>
        private void UpdateBatchCount()
        {
            if (_batchCountText != null)
                _batchCountText.Text = SessionManagerText.F("batch.count", _vm.CheckedCount);
            if (_selectAllLink != null)
            {
                // 可见性看"有没有分组"而不是"有没有已加载的会话"——全部折叠时也要能全选（用户 2026-09-26）
                _selectAllLink.Visibility = _vm.ActiveFileCount > 0 ? Visibility.Visible : Visibility.Collapsed;
                _selectAllLink.Text = SessionManagerText.T(_vm.AllChecked ? "batch.unselectAll" : "batch.selectAll");
            }
        }

        /// <summary>全选 ⇄ 取消全选：全选=所有文件的全部会话（未展开的组会先懒加载；与 Ctrl+A 同一套 SetAllChecked）。</summary>
        private void ToggleAllChecked()
        {
            if (_vm.ActiveFileCount == 0) return;
            _vm.SetAllChecked(!_vm.AllChecked);
            RefreshCheckVisuals();
        }

        private void OnRowCheckChanged(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as SessionRowControl)?.DataContext is SessionRowVm vm)
            {
                _vm.ToggleChecked(vm);
                RefreshCheckVisuals();
            }
        }

        private void OnGroupCheckChanged(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as FileGroupHeaderControl)?.DataContext is FileGroupVm g)
            {
                _vm.SetGroupChecked(g, g.CheckState != true);   // 未全选→全选；已全选→全不选
                RefreshCheckVisuals();
            }
        }

        /// <summary>勾选变化后刷新各行复选框 + 批量条计数（组头三态由 VM 的 CheckState 通知自刷）。</summary>
        private void RefreshCheckVisuals()
        {
            foreach (var rows in _sessionRowsByGroup.Values)
                foreach (var row in rows)
                    row.IsCheckedRow = row.DataContext is SessionRowVm s && s.IsChecked;
            UpdateBatchCount();
        }

        private void OnRowContextMenu(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as SessionRowControl)?.DataContext is SessionRowVm row)
                OpenRowMenu(row, null, Mouse.GetPosition(this));
        }

        private void OnGroupContextMenu(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as FileGroupHeaderControl)?.DataContext is FileGroupVm g)
                OpenRowMenu(null, g, Mouse.GetPosition(this));
        }

        /// <summary>行菜单卡（单条删除项；文本按会话/文件组切换）。</summary>
        private Border BuildRowMenu()
        {
            _menuItemText = new TextBlock
            {
                FontSize = 12.5,
                Foreground = SessionManagerTheme.Error,
                VerticalAlignment = VerticalAlignment.Center
            };
            var item = new Border
            {
                Padding = new Thickness(12, 7, 18, 7),
                CornerRadius = new CornerRadius(7),
                Cursor = Cursors.Hand,
                Child = _menuItemText
            };
            item.MouseEnter += (s, e) => item.Background = SessionManagerTheme.HoverBg;
            item.MouseLeave += (s, e) => item.Background = Brushes.Transparent;
            item.MouseLeftButtonUp += (s, e) => { e.Handled = true; RequestDeleteFromMenu(); };
            return new Border
            {
                Background = SessionManagerTheme.Bg,
                BorderBrush = SessionManagerTheme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Visibility = Visibility.Collapsed,
                Child = item
            };
        }

        private void OpenRowMenu(SessionRowVm row, FileGroupVm group, Point p)
        {
            _menuTargetId = row?.Id ?? 0;
            _menuTargetGroup = group;
            _menuItemText.Text = group != null
                ? SessionManagerText.F("menu.deleteFile", group.Model.ConversationCount)
                : SessionManagerText.T("menu.deleteSession");
            _rowMenu.Margin = new Thickness(Math.Max(4, p.X - 4), Math.Max(4, p.Y - 4), 0, 0);
            _rowMenu.Visibility = Visibility.Visible;
            _overlayLayer.Visibility = Visibility.Visible;
        }

        private void CloseRowMenu()
        {
            if (_rowMenu == null) return;
            _rowMenu.Visibility = Visibility.Collapsed;
            _menuTargetId = 0;
            _menuTargetGroup = null;
            if (_confirmLayer == null || _confirmLayer.Visibility != Visibility.Visible)
                _overlayLayer.Visibility = Visibility.Collapsed;
        }

        private void RequestDeleteFromMenu()
        {
            var group = _menuTargetGroup;
            long id = _menuTargetId;
            CloseRowMenu();
            if (group != null)
            {
                // 文件层：整组删除。先列出该簿会话 id——无运行中会话时走文件层一次 DELETE（无 limit 上限），
                // 有运行中则退化为按 id 逐条剔除（StoreFuncs.ListConversations 的 limit 上限内）。
                List<long> ids;
                try { ids = _vm.Store.ListConversations(group.Model.Filename).Select(h => h.Id).Distinct().ToList(); }
                catch (Exception ex) { WinAgent.Core.Services.AppLogger.Error($"[SessionManager] 读取待删文件会话失败: {ex.Message}"); return; }
                if (ids.Count == 0) { ReloadTreePreservingState(null); return; }
                string fn = group.Model.Filename;
                DeleteWithConfirm(ids, new List<FileGroupVm> { group }, () => _vm.Store.DeleteByFile(fn));
                return;
            }
            if (id > 0) DeleteWithConfirm(new List<long> { id }, new List<FileGroupVm>());
        }

        private void DeleteCheckedWithConfirm()
        {
            var ids = _vm.GetCheckedIds();
            if (ids.Count == 0) { UpdateBatchCount(); return; }
            DeleteWithConfirm(ids, _vm.GetFullyCheckedGroups());
        }

        /// <summary>删除主流程：运行中守卫 → 确认框 → 落库 → 反向通知 → 焦点恢复 + 刷新。
        /// executor：文件层整组删除入口（无运行中会话时用它，避开按 id 的 limit 上限）。</summary>
        private void DeleteWithConfirm(List<long> ids, List<FileGroupVm> wholeGroups, Func<int> executor = null)
        {
            var active = ActiveRunRegistry.Snapshot();
            var running = ids.Where(active.Contains).ToList();
            bool fileWide = executor != null && running.Count == 0;
            if (running.Count > 0) ids = ids.Where(id => !active.Contains(id)).ToList();
            if (ids.Count == 0)
            {
                _statusText.Text = SessionManagerText.T("del.blocked");
                return;
            }

            ShowConfirmDelete(ids, wholeGroups, running.Count, () =>
            {
                int deleted;
                try { deleted = fileWide ? executor() : _vm.Store.DeleteConversations(ids); }
                catch (Exception ex)
                {
                    WinAgent.Core.Services.AppLogger.Error($"[SessionManager] 删除会话失败: {ex.Message}");
                    _statusText.Text = SessionManagerText.T("del.failed");
                    return;
                }
                WinAgent.Core.Services.AppLogger.Info($"[SessionManager] 已删除 {deleted} 条会话（含消息与轨迹级联）");

                // 反向通知：删到"当前已加载会话"→ ChatPane 重置（防幽灵续聊）
                ConversationsDeleted(ids);

                // 焦点锚点（删除前的显示顺序）→ 刷新 → 恢复
                var anchor = _vm.FindFocusAnchorAfterRemove(ids);
                long anchorId = anchor?.Id ?? 0;
                string anchorFile = anchor?.Group?.Model?.Filename;
                _vm.ClearChecked();
                RefreshAfterDelete(anchorId, anchorFile);
                UpdateBatchCount();
            });
        }

        /// <summary>刷新（浏览态重建树并保持展开；搜索态重跑过滤），随后尽量恢复选中到锚点。</summary>
        private void RefreshAfterDelete(long anchorId, string anchorFile)
        {
            if (_vm.SearchMode)
            {
                RunFilter();
                if (anchorId > 0) _vm.TrySelectById(anchorId);
                else { _vm.SelectedSession = null; UpdateSelectionVisuals(); }
                return;
            }
            ReloadTreePreservingState(anchorFile);
            if (anchorId > 0 && !_vm.TrySelectById(anchorId))
            {
                // 锚点所在组未展开/未加载 → 展开并加载后再定位
                var g = _vm.Groups.FirstOrDefault(x => x.Model.Filename == anchorFile);
                if (g != null) { g.IsExpanded = true; RebuildBrowseList(); _vm.TrySelectById(anchorId); }
            }
            if (!_vm.HasSelection) UpdateSelectionVisuals();
        }

        /// <summary>重建树但保持展开/展开全部状态（删除后不应把树整体折叠）。</summary>
        private void ReloadTreePreservingState(string alsoExpandFile)
        {
            var expanded = _vm.Groups.Where(g => g.IsExpanded || g.ShowAll)
                .Select(g => new { g.Model.Filename, g.ShowAll }).ToList();
            _vm.ReloadGroups();
            foreach (var g in _vm.Groups)
            {
                var keep = expanded.FirstOrDefault(x => x.Filename == g.Model.Filename);
                if (keep != null) { g.IsExpanded = true; g.ShowAll = keep.ShowAll; }
                else if (!string.IsNullOrEmpty(alsoExpandFile) && g.Model.Filename == alsoExpandFile) g.IsExpanded = true;
            }
            RebuildBrowseList();
        }

        /// <summary>确认框（自绘覆盖层，非 Popup/WinForms——独立 STA 线程窗上 Z 序与焦点可控）。</summary>
        private void ShowConfirmDelete(List<long> ids, List<FileGroupVm> wholeGroups, int skippedRunning, Action onConfirm)
        {
            var card = new StackPanel { Width = 400 };
            card.Children.Add(new TextBlock
            {
                Text = SessionManagerText.T("dlg.title"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = SessionManagerTheme.Error
            });
            card.Children.Add(new TextBlock
            {
                Margin = new Thickness(0, 8, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5,
                Foreground = SessionManagerTheme.Text1,
                Text = SessionManagerText.F("dlg.body", ids.Count)
            });

            var detail = new List<string>();
            foreach (var g in wholeGroups)
                detail.Add(SessionManagerText.F("dlg.group", g.DisplayName, g.Model.ConversationCount));
            if (detail.Count == 0) detail.Add(SessionManagerText.F("dlg.checked", ids.Count));
            card.Children.Add(new TextBlock
            {
                Margin = new Thickness(0, 8, 0, 0),
                FontSize = 11.5,
                Foreground = SessionManagerTheme.Text3,
                TextWrapping = TextWrapping.Wrap,
                Text = string.Join("\n", detail)
            });

            var sentinels = wholeGroups.Where(g => g.IsSentinel).ToList();
            if (sentinels.Count > 0)
            {
                card.Children.Add(new TextBlock
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    FontSize = 11.5,
                    Foreground = SessionManagerTheme.Error,
                    TextWrapping = TextWrapping.Wrap,
                    Text = SessionManagerText.F("dlg.sentinel", sentinels.Sum(g => g.Model.ConversationCount))
                });
            }
            if (skippedRunning > 0)
            {
                card.Children.Add(new TextBlock
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    FontSize = 11.5,
                    Foreground = SessionManagerTheme.Text3,
                    TextWrapping = TextWrapping.Wrap,
                    Text = SessionManagerText.F("dlg.skipped", skippedRunning)
                });
            }

            Button deleteBtn = null;
            bool gated = wholeGroups.Count > 0 || ids.Count >= 20;
            if (gated)
            {
                var box = CheckBoxVisual.Create();
                var gateRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0), Cursor = Cursors.Hand };
                gateRow.Children.Add(box);
                gateRow.Children.Add(new TextBlock
                {
                    Text = SessionManagerText.F("dlg.confirm", ids.Count),
                    FontSize = 12,
                    Foreground = SessionManagerTheme.Text1,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                });
                bool gate = false;
                gateRow.MouseLeftButtonUp += (s, e) =>
                {
                    gate = !gate;
                    CheckBoxVisual.SetState(box, gate);
                    if (deleteBtn != null) deleteBtn.IsEnabled = gate;
                };
                card.Children.Add(gateRow);
            }

            deleteBtn = new Button
            {
                Content = SessionManagerText.T("btn.delete"),
                FontSize = 11.5,
                Padding = new Thickness(18, 5, 18, 5),
                Cursor = Cursors.Hand,
                IsEnabled = !gated
            };
            deleteBtn.Template = MakeRoundedButtonTemplate(6, Color.FromRgb(0xE0, 0x3B, 0x3B), Colors.White);
            deleteBtn.Click += (s, e) => { CloseConfirm(); onConfirm(); };
            var cancelBtn = new Button
            {
                Content = SessionManagerText.T("btn.cancel"),
                FontSize = 11.5,
                Padding = new Thickness(18, 5, 18, 5),
                Cursor = Cursors.Hand,
                Margin = new Thickness(8, 0, 0, 0)
            };
            cancelBtn.Template = MakeRoundedButtonTemplate(6,
                SessionManagerTheme.IsDark ? Color.FromRgb(0x2E, 0x2E, 0x38) : Color.FromRgb(0xEE, 0xF0, 0xF4),
                SessionManagerTheme.IsDark ? Colors.White : Color.FromRgb(0x1D, 0x1D, 0x1F));
            cancelBtn.Click += (s, e) => CloseConfirm();
            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0)
            };
            btnRow.Children.Add(deleteBtn);
            btnRow.Children.Add(cancelBtn);
            card.Children.Add(btnRow);

            var cardBorder = new Border
            {
                Background = SessionManagerTheme.Bg,
                BorderBrush = SessionManagerTheme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = card
            };
            var scrim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x5A, 0x00, 0x00, 0x00)) };
            scrim.MouseLeftButtonUp += (s, e) => e.Handled = true;   // 吞掉遮罩点击（点外不误关，必须显式取消）
            _confirmLayer.Children.Clear();
            _confirmLayer.Children.Add(scrim);
            _confirmLayer.Children.Add(cardBorder);
            _confirmLayer.Visibility = Visibility.Visible;
            _overlayLayer.Visibility = Visibility.Visible;
        }

        private void CloseConfirm()
        {
            if (_confirmLayer == null) return;
            _confirmLayer.Visibility = Visibility.Collapsed;
            _confirmLayer.Children.Clear();
            if (_rowMenu == null || _rowMenu.Visibility != Visibility.Visible)
                _overlayLayer.Visibility = Visibility.Collapsed;
        }

        /// <summary>键盘（窗口 PreviewKeyDown 转发）。返回 true=已消费。</summary>
        public bool TryHandleKey(Key key, ModifierKeys mods)
        {
            if (_confirmLayer != null && _confirmLayer.Visibility == Visibility.Visible)
            {
                if (key == Key.Escape) { CloseConfirm(); return true; }
                return false;
            }
            if (_rowMenu != null && _rowMenu.Visibility == Visibility.Visible)
            {
                if (key == Key.Escape) { CloseRowMenu(); return true; }
                return false;
            }
            if (!_vm.SelectMode) return false;
            if (key == Key.Escape) { ToggleSelectMode(false); return true; }
            if (key == Key.A && (mods & ModifierKeys.Control) != 0)
            {
                _vm.SetAllChecked(true);
                RefreshCheckVisuals();
                return true;
            }
            if (key == Key.Delete && _vm.CheckedCount > 0) { DeleteCheckedWithConfirm(); return true; }
            if (key == Key.Space && _vm.SelectedSession != null)
            {
                _vm.ToggleChecked(_vm.SelectedSession);
                RefreshCheckVisuals();
                return true;
            }
            return false;
        }

        private void ScrollToSession(SessionRowVm row)
        {
            if (row == null) return;
            var scroll = FindBrowseScroll();
            scroll?.ScrollToHome();
        }
    }
}

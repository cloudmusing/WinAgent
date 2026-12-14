using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using WinAgent.Core.Configuration;
using WinAgent.Services;

namespace WinAgent.UI.Wpf
{
    /// <summary>
    /// Microsoft Fluent 11 椋庢牸璁剧疆绐楀彛涓讳綋锛圵PF UserControl锛屽祵鍏?WinForms Form 鐨?ElementHost锛夈€?
    /// 娓愬彉 Mica 鑳屾櫙 + 鍗婇€忕櫧渚ф爮锛堢传鑹?accent 绔栨潯閫変腑锛? 鍗婇€忕櫧鍗＄墖銆?
    /// 宸︿晶渚ф爮锛? 瀵艰埅锛? 鍙充晶鍐呭鍖猴紙鎸夐〉鍒囨崲锛夈€?
    /// </summary>
    public class SettingsView : UserControl
    {
        // ── Fluent 配色 ── 全部转发到 SettingsTheme 令牌（构造时按聊天配色亮度 Apply 明暗）。
        private static Brush SelectedAccent => SettingsTheme.AccentBrush;             // 紫色（选中描边）
        private static Brush AccentSoftBg => new SolidColorBrush(SettingsTheme.AccentSoft); // 12% 紫底（选中）
        private static Brush TextPrimary => SettingsTheme.TextPrimary;
        private static Brush TextSecondary => SettingsTheme.TextSecondary;
        private static Brush TextTertiary => SettingsTheme.TextTertiary;
        private static Brush PlaceholderBrush => SettingsTheme.PlaceholderBrush;
        private static Brush SuccessGreen => SettingsTheme.SuccessGreen;
        private const double StandardRowHeight = 42;
        // 窗口整体背景（明亮 #FAFAFA / 暗黑 #202020）。
        private static Brush MicaBg => SettingsTheme.WindowBg;

        private readonly SettingsViewModel _vm;
        private readonly List<Border> _navItems = new List<Border>();
        private Grid _contentHost;
        private int _activeNav = 0;
        // 显示模式切换走 Retry 关窗重建，重开时应回到切换前所在页。
        // 页索引需跨窗口实例传递，用静态字段；构造时一次性消费，正常打开仍回默认页。
        private static int _pendingRestoreNav = -1;
        private System.Windows.Shapes.Path _maxIcon;
        private TextBlock _rightTitle;
        // Tab 页面缓存：首次构建后复用，避免来回切换反复重建数百个 WPF 控件。
        // Models 页（index 1）在增删改后由 RefreshModelsPage 置 null 强制重建。
        private readonly UIElement[] _pageCache = new UIElement[7];
        // 高级页「宏安全环境」组：WinAgent 移植裁剪——无 Excel 宿主，整组删除（原 AccessVBOM 直读/代写）。
        // 高级页「联网搜索」组引用（页面缓存复用；行可见性随服务商选择就地刷新）。
        private ComboBox _webSearchProviderBox;
        private PasswordBox _webSearchKeyBox;
        private ComboBox _webSearchEngineBox;
        private FluentRow _webSearchKeyRow;
        private FluentRow _webSearchEngineRow;
        // 「网页抓取方式」两行（2026-10-07 Jina 双层路径）：方式下拉 + 可选 Reader Key 行（仅 auto 可见）。
        private ComboBox _webFetchModeBox;
        private PasswordBox _webFetchKeyBox;
        // 程序化选中恢复期间抑制 SelectionChanged 写回 VM——防存量未知 provider 值打开设置页
        // 即被回退选中项（现为 auto 置顶）静默改写并落盘（与 WinAgent 池化方案 §2.5 同款）。
        private bool _suppressWebSearchSelection;
        private FluentRow _webFetchKeyRow;

        /// <summary>璇锋眰鍏抽棴绐楀彛锛屽弬鏁颁负 WinForms DialogResult锛堣瑷€鍒囨崲浼?Retry锛夈€?/summary>
        public event Action<System.Windows.Forms.DialogResult> RequestClose;

        /// <summary>宿主在构造窗前指定初始页（P6：模型弹窗「模型管理」→ 设置窗模型页）。
        /// 复用 _pendingRestoreNav 通道（构造时一次性消费）。</summary>
        internal static void SetPendingNav(int nav) => _pendingRestoreNav = nav;

        /// <summary>程序化切页（宿主/门禁用；与 GuiTestSwitchMcpPage 同口径）。</summary>
        internal void NavigateToPage(int index) => NavigateTo(index);

        /// <summary>--guitest 门禁（方案 P6）：模型页（供应商中心）只读自检。断言：页缓存命中、
        /// 右标题、供应商分组数、默认选中行（激活模型所在组）、内嵌详情已构建；Models 空时断言空态。
        /// 只读红线：本探针不得触发任何 Mutate/Save（guitest 跑在真实配置上）。</summary>
        internal string GuiTestProviderPageRead()
        {
            try
            {
                NavigateTo(1);
                var sb = new System.Text.StringBuilder("ok");
                sb.Append(" cache=").Append(_pageCache[1] != null);
                sb.Append(" title=").Append(_rightTitle?.Text ?? "(null)");
                sb.Append(" groups=").Append(_vm.Providers.Count);
                if (_vm.Providers.Count == 0)
                {
                    sb.Append(" empty=true");
                }
                else
                {
                    var act = _vm.Providers.FirstOrDefault(p => p.IsActiveProvider);
                    sb.Append(" empty=false");
                    sb.Append(" selected=").Append(_selectedProviderId ?? "(null)");
                    sb.Append(" activeGroupOk=").Append(act == null || string.Equals(act.Id, _selectedProviderId, StringComparison.OrdinalIgnoreCase));
                    sb.Append(" detailBuilt=").Append(_modelDetail != null);
                }
                return sb.ToString();
            }
            catch (Exception ex) { return "fail " + ex.Message; }
        }

        // 鈹€鈹€ 鑷粯鏍囬鐢ㄦ寜閽€氱煡锛堢敱 WinForms Form 璐熭矗鎵ц锛?鈹€鈹€
        public event Action CaptionDragRequested;
        public event Action CaptionMinimizeRequested;
        public event Action CaptionMaximizeToggleRequested;
        public event Action CaptionCloseRequested;

        public SettingsView()
        {
            _vm = new SettingsViewModel();
            _vm.OnLanguageChanged += _ => RequestClose?.Invoke(System.Windows.Forms.DialogResult.Retry);
            // 显示模式（明亮/暗黑）切换：设置窗与聊天面板主题在构造时读取，需关窗
            // 重建（Retry）才能换肤，重开机制与语言切换共用同一条链；
            // 重开后回到切换前所在页（如「聊天显示」），不回默认页。
            _vm.OnAppearanceChanged += () =>
            {
                _pendingRestoreNav = _activeNav;
                RequestClose?.Invoke(System.Windows.Forms.DialogResult.Retry);
            };

            // 插件启停双状态源订阅（2026-11-06 系统维护插件化）：右栏「插件」页签/自动禁用等
            // 别处的启停操作也要刷新本页插件区（设置窗非模态，可与右栏同时开着）。事件可能在
            // 后台线程触发——marshal 回 UI；仅插件页可见时才重建（RefreshPluginsPage 自带判断）。
            Core.Plugins.PluginLoader.Instance.StateChanged += OnPluginStateChangedExternal;
            Core.Plugins.BuiltinPluginCatalog.StateChanged += OnPluginStateChangedExternal;
            Unloaded += (s, e) =>
            {
                Core.Plugins.PluginLoader.Instance.StateChanged -= OnPluginStateChangedExternal;
                Core.Plugins.BuiltinPluginCatalog.StateChanged -= OnPluginStateChangedExternal;
            };

            // 按聊天配色(PanelBg)亮度应用设置窗口明暗主题，与消息区/输入面板/弹窗同一口径。
            try
            {
                var cfg = WinAgent.Configuration.ConfigStore.Load();
                SettingsTheme.Apply(ThemeUtils.IsDarkHex(cfg?.PanelBg, System.Drawing.Color.White));
            }
            catch { SettingsTheme.Apply(false); }

            Background = MicaBg;
            // 根 Foreground 设主题文字色：未显式设色的子控件（RadioButton/CheckBox/Label 等）继承，
            // 暗黑模式下不再是默认黑色不可读。
            Foreground = TextPrimary;
            // 绾竴瀛椾綋锛氫腑鑻辨枃閮借蛋寰(绗斾繚绮楃粏涓€鑷达紝閬垮厤 Segoe UI 涓庨箍榛戞贩鎺掔殑鍘氬急涓嶄竴)锛?            // 鍒楄〃鍙婃媺涓佸瓧绗︿笅娌夊埌 Segoe UI銆?
            // 字体链补 Win7 回退（2026-11-28，与 源工程 同修）：Win7 没有 "Microsoft YaHei UI"
            // （Win8 起才有），缺它时中文会落到系统默认宋体；显式并列 "Microsoft YaHei" 让 Win7 仍走雅黑。
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
            // 鍍忕礌瀵归綈淇濇寲鍦堥锛涗腑鏂囨覆鏌撳垯鏀瑰洖 Ideal锛堥箍榛?hinting 鍦?Display 妯″紡涓嬬瑳鐢绘湅涓嶅潎锛屾槸鈥滅矖缁嗕笉涓€鈥濈殑涓昏鍘熷洜涔嬩竴)銆?
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            var root = new Grid();
            // 两列：左侧整体（196px）+ 右侧整体，中间靠左 Border 右边框分隔
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // 左侧整体：#F2F2F4 背景，顶部"设置"标题 + 导航，从顶到底连贯
            var leftPanel = BuildLeftPanel();
            Grid.SetColumn(leftPanel, 0);
            root.Children.Add(leftPanel);

            // 右侧整体：#FAFAFA 背景，内容区 + 右上角窗口按钮
            var rightPanel = BuildRightPanel();
            Grid.SetColumn(rightPanel, 1);
            root.Children.Add(rightPanel);

            Content = root;
            int restoreNav = _pendingRestoreNav;
            _pendingRestoreNav = -1;
            NavigateTo(restoreNav >= 0 && restoreNav < _pageCache.Length ? restoreNav : 0);
            // ctor 期 Window.GetWindow 为 null（窗口未挂载）——挂载后按当前页补一次 MinWidth 联动
            Loaded += (s, e) => ApplyWindowMinWidth(_activeNav);
        }

        // ── 左侧整体（标题 + 导航）──

        private UIElement BuildLeftPanel()
        {
            var panel = new Border
            {
                Background = SettingsTheme.LeftPanelBg,
                BorderBrush = SettingsTheme.LeftPanelBorder,
                BorderThickness = new Thickness(0, 0, 1, 0) // 右边框作为与右侧的分隔线
            };

            var stack = new StackPanel();
            // 顶部"设置"标题，水平居中（与右侧标题行同高 36px）
            stack.Children.Add(new TextBlock
            {
                Text = Lang.T("settings.title"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 12)
            });

            // 导航项：(标签, SVG Path 数据)
            // 用 WPF Path 矢量图标，统一 16x16，不依赖任何字体，跨系统一致
            var navDefs = new (string label, string pathData)[]
            {
                // 齿轮（通用）
                (Lang.T("settings.general"), "M12,8A4,4 0 0,1 12,16A4,4 0 0,1 12,8M12,2L13.5,4.5L16.3,3.8L16.5,6.7L19.2,7.8L17.8,10.2L19.2,12.6L16.5,13.7L16.3,16.6L13.5,15.9L12,18.4L10.5,15.9L7.7,16.6L7.5,13.7L4.8,12.6L6.2,10.2L4.8,7.8L7.5,6.7L7.7,3.8L10.5,4.5L12,2Z"),
                // 四角星 sparkle（模型）
                (Lang.T("settings.models"), "M12,2L14,9L21,11L14,13L12,20L10,13L3,11L10,9L12,2Z"),
                // 聊天气泡（聊天显示）
                (Lang.T("settings.chatDisplay.title"), "M3,4H21A2,2 0 0,1 23,6V16A2,2 0 0,1 21,18H8L3,22V6A2,2 0 0,1 3,4Z"),
                // 滑块/调节（高级）
                (Lang.T("settings.advanced"), "M4,7H20M4,12H20M4,17H20M9,4V10M15,11V17"),
                // 电源插头（MCP 服务器——外部工具协议接入）
                ("MCP 服务器", "M9,3V7M15,3V7M7,7H17V11A5,5 0 0,1 7,11V7ZM12,16V21"),
                // 拼图块（插件——Phase 1 蓝图 §10 步骤 5 最小管理页）
                (Lang.T("settings.plugins"), "M20.5,11H19V7C19,5.9 18.1,5 17,5H13V3.5C13,2.1 11.9,1 10.5,1C9.1,1 8,2.1 8,3.5V5H4C2.9,5 2,5.9 2,7V10.8H3.5C5,10.8 6.2,12 6.2,13.5C6.2,15 5,16.2 3.5,16.2H2V20C2,21.1 2.9,22 4,22H7.8V20.5C7.8,19 9,17.8 10.5,17.8C12,17.8 13.2,19 13.2,20.5V22H17C18.1,22 19,21.1 19,20V16H20.5C21.9,16 23,14.9 23,13.5C23,12.1 21.9,11 20.5,11Z"),
                // 圆圈 i（关于——项目信息与地址）
                (Lang.T("settings.about"), "M12,2A10,10 0 1,0 12,22A10,10 0 1,0 12,2M12,8V9M12,11V17"),
            };

            for (int i = 0; i < navDefs.Length; i++)
            {
                var item = CreateNavItem(navDefs[i].label, navDefs[i].pathData, i);
                _navItems.Add(item);
                stack.Children.Add(item);
            }

            panel.Child = stack;

            // 左侧支持拖动窗口：只在点击落在 panel 空白处或标题文字时触发，
            // 点击导航项不拦截（导航项有自己的 MouseLeftButtonUp 处理）
            panel.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;
                // 遍历可视树，若点击落在导航项（Tag 为 int 的 Border）内则不拖动
                var src = e.OriginalSource as DependencyObject;
                while (src != null)
                {
                    if (src is Border b && b.Tag is int) return; // 导航项，不处理
                    if (ReferenceEquals(src, panel)) break; // 到达 panel 本身
                    src = VisualTreeHelper.GetParent(src);
                }
                if (e.ClickCount >= 2) CaptionMaximizeToggleRequested?.Invoke();
                else CaptionDragRequested?.Invoke();
                e.Handled = true;
            };
            return panel;
        }

        // ── 右侧整体（窗口按钮 + 内容区）──

        private UIElement BuildRightPanel()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) }); // 标题行
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.Background = SettingsTheme.WindowBg;

            // 标题行：右侧标题居中显示，窗口按钮浮在右上角
            // Background=Transparent（非 null）使空白处参与命中测试，支持拖动
            var titleRow = new Grid { Background = Brushes.Transparent };
            // 右侧标题文字（水平居中）
            _rightTitle = new TextBlock
            {
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(_rightTitle);

            // 右上角窗口按钮（min / max / close），右对齐浮层
            var btnHost = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 12, 0)
            };
            btnHost.Children.Add(BuildCaptionButton(CaptionGlyph(CaptionMinGlyph), false, () => CaptionMinimizeRequested?.Invoke()));
            _maxIcon = CaptionGlyph(CaptionMaxGlyph);
            btnHost.Children.Add(BuildCaptionButton(_maxIcon, () => CaptionMaximizeToggleRequested?.Invoke()));
            btnHost.Children.Add(BuildCaptionButton(CaptionGlyph(CaptionCloseGlyph), true, () => CaptionCloseRequested?.Invoke()));
            titleRow.Children.Add(btnHost);

            Grid.SetRow(titleRow, 0);
            grid.Children.Add(titleRow);

            // 内容区：卡片列统一宽度上限（与模型编辑窗口共用 SettingsTheme.CardColumnWidth）。
            // Center+MaxWidth 会收缩到"本页最宽内容"→五页五样宽（探针实证 485/533/571/821/371）；
            // Stretch+MaxWidth 在可用宽超上限时按左对齐排列→卡片偏左（用户截图实证）。
            // 正解 = Center + MinWidth 动态=min(右栏宽, 上限)：期望宽被 MinWidth 顶到可用宽/上限，
            // 窄窗口撑满、宽窗口封顶且严格居中。右栏 grid.SizeChanged 里更新 MinWidth（见下）。
            _contentHost = new Grid
            {
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = SettingsTheme.CardColumnWidth
            };
            Grid.SetRow(_contentHost, 1);
            grid.Children.Add(_contentHost);
            // LayoutUpdated 而非 SizeChanged：后者依赖渲染步时序（探针实测首帧前不触发→MinWidth 迟到）。
            // 防抖：值不变不写，MinWidth 稳定后本 handler 零写入，无布局循环。
            grid.LayoutUpdated += (s, e) =>
            {
                if (grid.ActualWidth <= 0) return; // 最小化/隐藏等零尺寸态不写 0，恢复后自然修正
                double w = Math.Min(grid.ActualWidth, SettingsTheme.CardColumnWidth);
                if (double.IsNaN(_contentHost.MinWidth) || Math.Abs(_contentHost.MinWidth - w) > 0.5)
                    _contentHost.MinWidth = w;
            };

            // 右侧标题行支持拖动窗口（点击标题文字或空白处均可，排除按钮）
            titleRow.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;
                // 沿可视树向上找，若点击落在按钮内则不拖动
                var src = e.OriginalSource as DependencyObject;
                while (src != null && !(src is Border b && b.Tag is string tag && tag == "btn"))
                    src = VisualTreeHelper.GetParent(src);
                if (src != null) return; // 点中了按钮
                if (e.ClickCount >= 2) CaptionMaximizeToggleRequested?.Invoke();
                else CaptionDragRequested?.Invoke();
                e.Handled = true;
            };
            return grid;
        }

        // ── 窗口按钮矢量字形：10×10 纯 Path，字体无关（与 MainWindow.MkGlyph 同款方案）。──
        // Win7 无 "Segoe MDL2 Assets"，原字体图标（\uE921/\uE922/\uE923/\uE8BB）在 Win7 上
        // 渲染成缺字方块/空白（2026-10-06），改用矢量描边。

        private const string CaptionMinGlyph = "M 0.5,5 H 9.5";
        private const string CaptionMaxGlyph = "M 0.5,0.5 H 9.5 V 9.5 H 0.5 Z";
        private const string CaptionRestoreGlyph = "M 2.5,0.5 H 9.5 V 7.5 H 2.5 Z M 0.5,2.5 H 7.5 V 9.5 H 0.5 Z";
        private const string CaptionCloseGlyph = "M 0,0 L 10,10 M 10,0 L 0,10";

        private static System.Windows.Shapes.Path CaptionGlyph(string data)
        {
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Stroke = TextPrimary,
                StrokeThickness = 1.3,   // 与 MainWindow 同：100% DPI 下 1px 过细发虚
                // 显式 10×10 布局盒（2026-11-28，与 源工程 同修）：不设高时 Path 按几何包围盒
                // 测量——最小化横线包围盒高=0，元素被顶到按钮下半部（离屏实测横线中心比方块低 4px，
                // 看起来像"沉底"）。三枚字形同盒才同心。
                Width = 10,
                Height = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private Border BuildCaptionButton(System.Windows.Shapes.Path icon, Action onClick)
            => BuildCaptionButton(icon, false, onClick);

        private Border BuildCaptionButton(System.Windows.Shapes.Path icon, bool isClose, Action onClick)
        {
            var normal = Brushes.Transparent;
            var hover = isClose
                ? SettingsTheme.CloseHoverBg   // 关闭红
                : SettingsTheme.WindowBtnHover; // 其他浅灰 hover
            var hoverFg = isClose ? Brushes.White : TextPrimary;

            var btn = new Border
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(11),
                Background = normal,
                Cursor = Cursors.Hand,
                Tag = "btn",
                Child = icon
            };
            btn.MouseEnter += (s, e) => { btn.Background = hover; icon.Stroke = hoverFg; };
            btn.MouseLeave += (s, e) => { btn.Background = normal; icon.Stroke = TextPrimary; };
            btn.MouseLeftButtonDown += (s, e) => e.Handled = true; // 阻止冒泡到标题栏触发拖动，否则 Up 被系统拖动循环吞掉
            btn.MouseLeftButtonUp += (s, e) => onClick();
            return btn;
        }

        internal void OnMaximizeChanged(bool maximized)
        {
            if (_maxIcon != null)
                _maxIcon.Data = Geometry.Parse(maximized ? CaptionRestoreGlyph : CaptionMaxGlyph); // 双联(恢复) / 方块(最大)
        }

        // 鈹€鈹€ 涓讳綋锛堟灇杈规爮 + 鍐呭鍖癸級鈹€鈹€

        private Border CreateNavItem(string label, string pathData, int index)
        {
            // ZCode 风格（2026-10-12 整窗换肤）：紧凑行 + 卡片式选中（灰底+1px 边框+粗体，
            // 与模型页供应商栏同一套选中语法）；预置 1px 透明边框防选中态加边时布局跳动
            var item = new Border
            {
                Height = 34,
                Margin = new Thickness(8, 1, 8, 1),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Tag = index
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // 图标（SVG Path 矢量，统一 16x16）+ 文字
            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            content.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Stroke = SettingsTheme.NavIconInactive,
                StrokeThickness = 1.5,
                Fill = Brushes.Transparent,
                Width = 12,
                Height = 12,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            content.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13.5,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(content, 0);
            grid.Children.Add(content);

            item.Child = grid;
            item.MouseLeftButtonUp += (s, e) => NavigateTo(index);
            item.MouseEnter += (s, e) => { if ((int)item.Tag != _activeNav) item.Background = SettingsTheme.HoverOverlay; };
            item.MouseLeave += (s, e) => { if ((int)item.Tag != _activeNav) item.Background = Brushes.Transparent; };
            return item;
        }

        /// <summary>GuiTest：切到 MCP 页（第 5 个导航项）并返回页面构建状态。</summary>
        internal string GuiTestSwitchMcpPage()
        {
            try
            {
                NavigateTo(4);
                var built = _pageCache[4] != null && _rightTitle != null && (_rightTitle.Text ?? "").Contains("MCP");
                return (built ? "ok " : "fail ") + "cache=" + (_pageCache[4] != null) + " title=" + _rightTitle?.Text + " nav=" + _navItems.Count;
            }
            catch (Exception ex) { return "fail " + ex.Message; }
        }

        /// <summary>GuiTest：切到插件页（第 6 个导航项）并返回页面构建状态与插件计数。</summary>
        internal string GuiTestSwitchPluginsPage()
        {
            try
            {
                NavigateTo(5);
                var loader = Core.Plugins.PluginLoader.Instance;
                var title = _rightTitle?.Text ?? "";
                var built = _pageCache[5] != null && title == Lang.T("settings.plugins");
                return (built ? "ok " : "fail ")
                    + "cache=" + (_pageCache[5] != null)
                    + " title=" + title
                    + " nav=" + _navItems.Count
                    + " installed=" + loader.Installed.Count
                    + " active=" + loader.ActivePlugins.Count;
            }
            catch (Exception ex) { return "fail " + ex.Message; }
        }

        /// <summary>模型页 MinWidth 联动（方案 §一）：230px 供应商栏 + 模型行最小宽需要 980；
        /// 其余页维持 SettingsWindow 构造时的 820。窗口未挂载时跳过，Loaded 补一次。</summary>
        private void ApplyWindowMinWidth(int navIndex)
        {
            try
            {
                var win = Window.GetWindow(this);
                if (win != null) win.MinWidth = navIndex == 1 ? 980 : 820;
            }
            catch { /* 未挂载：Loaded 钩子兜底 */ }
        }

        private void NavigateTo(int index)
        {
            _activeNav = index;
            // 模型页两栏需要更宽详情区（方案 §一 MinWidth 定稿）：进模型页 980、其余页还原 820。
            // ctor 期 NavigateTo 时窗口尚未挂载（GetWindow=null），Loaded 后由补丁再套一次。
            ApplyWindowMinWidth(index);
            // 模型页脱离居中卡片列（2026-10-12 用户反馈"放大效果有问题"）：_contentHost 的
            // MaxWidth=794+Center 是为其余五页的表单卡片设计的——两栏布局被压在屏幕中央、
            // 两侧留大片空白。模型页改为 Stretch 撑满：供应商栏贴窗口导航、详情占满右侧；
            // 其余页在 NavigateTo 时还原 794 居中。
            if (index == 1)
            {
                _contentHost.MaxWidth = double.PositiveInfinity;
                _contentHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            else
            {
                _contentHost.MaxWidth = SettingsTheme.CardColumnWidth;
                _contentHost.HorizontalAlignment = HorizontalAlignment.Center;
            }
            // 选中底色（明亮 #E8E8E8 / 暗黑 #3A3A3A）
            var selectedBg = SettingsTheme.NavSelectedBg;
            var iconInactive = SettingsTheme.NavIconInactive;

            var selectedBorder = SettingsTheme.NavSelectedBorder;
            foreach (var nav in _navItems)
            {
                bool active = ((int)nav.Tag == index);
                // ZCode 卡片式选中：灰底 + 1px 边框 + 粗体 + 单色图标（整窗换肤 2026-10-12）
                nav.Background = active ? selectedBg : Brushes.Transparent;
                nav.BorderBrush = active ? selectedBorder : Brushes.Transparent;
                if (nav.Child is Grid g && g.Children.Count >= 1 && g.Children[0] is StackPanel sp && sp.Children.Count >= 2)
                {
                    if (sp.Children[0] is System.Windows.Shapes.Path ico)
                        ico.Stroke = active ? TextPrimary : iconInactive;
                    if (sp.Children[1] is TextBlock lbl)
                        lbl.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                }
            }

            _contentHost.Children.Clear();
            // 右侧标题显示当前页名
            string[] pageTitles = {
                Lang.T("settings.general"),
                Lang.T("settings.models"),
                Lang.T("settings.chatDisplay.title"),
                Lang.T("settings.advanced"),
                "MCP 服务器",
                Lang.T("settings.plugins"),
                Lang.T("settings.about"),
            };
            if (_rightTitle != null && index >= 0 && index < pageTitles.Length)
                _rightTitle.Text = pageTitles[index];

            // 缓存命中则复用，未命中则构建并存入。Children.Clear 已把旧 page 从逻辑树
            // 移除（Parent=null），缓存实例可安全重新 Add，不会抛 "already has a parent"。
            var page = _pageCache[index];
            if (page == null)
            {
                page = index switch
                {
                    0 => BuildGeneralPage(),
                    1 => BuildModelsPage(),
                    2 => BuildChatDisplayPage(),
                    3 => BuildAdvancedPage(),
                    4 => BuildMcpPage(),
                    5 => BuildPluginsPage(),
                    6 => BuildAboutPage(),
                    _ => BuildGeneralPage()
                };
                _pageCache[index] = page;
            }
            _contentHost.Children.Add(page);
        }

        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?
        //  椤甸潰鏋勫缓杈呭姪
        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?

        private ScrollViewer MakeScrollPage(out StackPanel stack)
        {
            stack = new StackPanel { Margin = new Thickness(32, 20, 32, 20) }; // 左右 32：卡片框线外留白（用户定稿：卡片收窄换更大外留白）；右 32 同时容纳悬浮滚动条(14px 区)
            var viewer = new ScrollViewer
            {
                // overlay 滚动条不占布局宽：Auto 即可，出现/消失不影响卡片宽度（同 MakeScrollPage）
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                // Disabled=水平方向按视口宽约束内容：页面 StackPanel 撑满视口、卡片同宽。
                // 默认 Hidden 会按无限宽测量内容→各页内容宿主收缩到"最宽内容"，五页五样宽（探针实证）。
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = stack,
                Background = Brushes.Transparent
            };
            ApplySubtleScrollBarStyle(viewer);
            return viewer;
        }

        private TextBlock MakePageTitle(string text) => new TextBlock
        {
            Text = text,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
            Margin = new Thickness(0, 0, 0, 18)
        };

        private FluentRow MakeSwitchRow(string label, bool initial, Action<bool> onChange)
        {
            var row = new FluentRow { LabelText = label, Height = StandardRowHeight };
            var sw = new FluentSwitch { IsChecked = initial, VerticalAlignment = VerticalAlignment.Center };
            sw.Checked += (s, e) => onChange(true);
            sw.Unchecked += (s, e) => onChange(false);
            row.SetRightContent(sw);
            return row;
        }

        // ── 对齐选择 Segmented（靠左/靠右）──
        private UIElement BuildAlignmentSegment(bool isRight, Action<int> onChange)
        {
            var seg = new FluentSegmented
            {
                Options = new[] { Lang.T("align.left"), Lang.T("align.right") },
                SelectedIndex = isRight ? 1 : 0,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            seg.SelectionChanged += onChange;
            return BuildRightAlignedSlot(seg);
        }

        // ── 头卡片宽度（自然长度/占满）──
        private UIElement BuildToolHeaderWidthSegment(bool isFull, Action<int> onChange)
        {
            var seg = new FluentSegmented
            {
                Options = new[] { Lang.T("toolHeader.natural"), Lang.T("toolHeader.full") },
                SelectedIndex = isFull ? 1 : 0,
                SegmentWidth = 104,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            seg.SelectionChanged += onChange;
            return BuildRightAlignedSlot(seg);
        }

        // ── 标题行字重三段（变淡/常规/加粗，2026-09-30 用户定稿替代布尔加粗开关）
        private UIElement BuildFontWeightSegment(string current, Action<string> onChange)
        {
            var values = new[] { "light", "normal", "bold" };
            var labels = new[]
            {
                Lang.T("settings.chatDisplay.weightLight"),
                Lang.T("settings.chatDisplay.weightRegular"),
                Lang.T("settings.chatDisplay.weightBold")
            };
            int sel = Array.IndexOf(values, string.IsNullOrEmpty(current) ? "normal" : current);
            if (sel < 0) sel = 1;
            var seg = new FluentSegmented
            {
                Options = labels,
                SelectedIndex = sel,
                SegmentWidth = 64,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            seg.SelectionChanged += idx => onChange(values[idx]);
            return BuildRightAlignedSlot(seg);
        }

        // ── 显示模式（明亮/暗黑）：segmented 按钮，选中态由当前配置匹配的方案决定。
        //    切换时写 SelectedPreset（ApplyTo 把整套方案配色写入 config）。
        private UIElement BuildDisplayModeSegment()
        {
            // 取方案名作为选项文本；SelectedPreset 为 -1（自定义配色不匹配任一方案）时默认高亮明亮。
            var names = SettingsViewModel.AppearancePresets.Select(p => p.Name).ToArray();
            int cur = _vm.SelectedPreset >= 0 ? _vm.SelectedPreset : 0;
            var seg = new FluentSegmented
            {
                Options = names,
                SelectedIndex = cur,
                SegmentWidth = 96,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            seg.SelectionChanged += idx => _vm.SelectedPreset = idx;
            return BuildRightAlignedSlot(seg);
        }

        // ── 卡片展开三态（thinking/tool 共用）：按钮组（三选一）。
        //    特意不用 FluentSegmented：设置页现有 segmented 按钮在部分环境（缩放显示）
        //    存在点击失灵问题，原生 Button 走 ButtonBase 标准点击路径与该问题完全隔离；
        //    页面不新增任何 FluentSegmented 实例。选中项蓝底白字，未选中灰底常态字；
        //    两行统一排序：始终展开 / 输出(执行)时展开 / 始终折叠；
        //    配置值非法时高亮 defaultValue 指定的默认态（与 ChatHostControl 渲染层回落一致）。
        private UIElement BuildExpandModeButtons(string[] options, string[] modes, string current, Action<string> onChange, string defaultValue)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            int cur = Array.IndexOf(modes, current);
            if (cur < 0) cur = Array.IndexOf(modes, defaultValue); // 非法配置值回落默认态
            if (cur < 0) cur = 0;

            var template = MakePillButtonTemplate();
            var buttons = new System.Collections.Generic.List<Button>();
            Action<int, bool> select = null;
            for (int i = 0; i < modes.Length; i++)
            {
                var btn = new Button
                {
                    Content = options[i],
                    Template = template,
                    FontSize = 13,
                    Height = 30,                        // 与 segmented 按钮同高
                    MinWidth = 80,                      // 与其他按钮排面一致，内容居中
                    Padding = new Thickness(14, 0, 14, 0),
                    Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    FocusVisualStyle = null
                };
                int idx = i;
                btn.Click += (s, e) => select(idx, true);
                buttons.Add(btn);
                panel.Children.Add(btn);
            }
            select = (i, notify) =>
            {
                for (int j = 0; j < buttons.Count; j++)
                {
                    buttons[j].Background = j == i ? SettingsTheme.AccentBrush : SettingsTheme.SegNormalBg;
                    buttons[j].BorderBrush = SettingsTheme.SegBorder;
                    buttons[j].Foreground = j == i ? Brushes.White : SettingsTheme.TextPrimary;
                }
                if (notify) onChange(modes[i]);
            };
            select(cur, false); // 初始态不触发写配置
            return BuildRightAlignedSlot(panel);
        }

        // 药丸形平面按钮模板：圆角 Border + 居中内容，底色/描边/文字色全部由控件属性控制。
        private static ControlTemplate MakePillButtonTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new Binding("Background")
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush")
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            // 模板必须显式绑定 Padding（否则模板忽略控件内边距，按钮会缩成纯文字大小）
            presenter.SetBinding(FrameworkElement.MarginProperty, new Binding("Padding")
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.AppendChild(presenter);
            return new ControlTemplate(typeof(Button)) { VisualTree = border };
        }

        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?
        //  閫氱敤椤?
        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?

        private UIElement BuildGeneralPage()
        {
            var sv = MakeScrollPage(out var stack);

            var langRow = new FluentRow
            {
                LabelText = Lang.T("settings.language.title"),
                Height = StandardRowHeight,
                ShowSeparator = false
            };

            var cultures = Lang.GetSupportedCultures();
            var options = cultures.Select(c => c == "" ? Lang.T("settings.language.system") : Lang.GetDisplayName(c)).ToArray();
            int curIdx = Array.IndexOf(cultures, _vm.UICulture);
            if (curIdx < 0) curIdx = Array.IndexOf(cultures, "");
            if (curIdx < 0) curIdx = 0;

            var seg = new FluentSegmented
            {
                Options = options,
                SelectedIndex = curIdx,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            seg.SelectionChanged += idx => _vm.SetLanguage(cultures[idx]);
            langRow.SetRightContent(BuildRightAlignedSlot(seg));

            // 主题色（原属外观页，移入通用页与语言并列）
            var themeRow = new FluentRow
            {
                LabelText = Lang.T("settings.appearance.themeColor"),
                Height = StandardRowHeight,
                ShowSeparator = true
            };
            themeRow.SetRightContent(BuildRightAlignedSlot(BuildColorSwatches(_vm.EmojiColor)));

            // 显示模式：segmented 按钮（明亮/暗黑），原属聊天显示页，移入通用页与语言/主题色并列
            var modeRow = new FluentRow
            {
                LabelText = Lang.T("settings.appearance.preset"),
                Height = StandardRowHeight,
                ShowSeparator = false
            };
            modeRow.SetRightContent(BuildDisplayModeSegment());

            // 语言 + 主题色 + 显示模式合并到同一个圆角卡片
            langRow.ShowSeparator = true;
            stack.Children.Add(MakeGroupCard(langRow, themeRow, modeRow));
            return sv;
        }

        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?
        //  鑱婂ぉ鏄剧ず椤?
        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?

        private UIElement BuildChatDisplayPage()
        {
            var sv = MakeScrollPage(out var stack);

            // 第一个卡片：显示开关 + 流式间隔 + UI 缩放（合并；显示模式已移至通用页）
            var r1 = MakeSwitchRow(Lang.T("settings.chatDisplay.thinking"), _vm.ShowThinkingCards, v => _vm.ShowThinkingCards = v); r1.ShowSeparator = true;
            var r1e = new FluentRow { LabelText = Lang.T("settings.chatDisplay.thinkingExpandMode"), Height = StandardRowHeight, ShowSeparator = true };
            r1e.SetRightContent(BuildExpandModeButtons(
                new[] { Lang.T("settings.chatDisplay.thinkingExpand.always"), Lang.T("settings.chatDisplay.thinkingExpand.auto"), Lang.T("settings.chatDisplay.thinkingExpand.collapsed") },
                new[] { "always", "auto", "collapsed" },
                _vm.ThinkingCardExpandMode,
                v => _vm.ThinkingCardExpandMode = v,
                "auto"));
            var r2 = MakeSwitchRow(Lang.T("settings.chatDisplay.tool"), _vm.ShowToolCards, v => _vm.ShowToolCards = v); r2.ShowSeparator = true;
            var r2e = new FluentRow { LabelText = Lang.T("settings.chatDisplay.toolExpandMode"), Height = StandardRowHeight, ShowSeparator = true };
            r2e.SetRightContent(BuildExpandModeButtons(
                new[] { Lang.T("settings.chatDisplay.toolExpand.expanded"), Lang.T("settings.chatDisplay.toolExpand.auto"), Lang.T("settings.chatDisplay.toolExpand.collapsed") },
                new[] { "expanded", "auto", "collapsed" },
                _vm.ToolCardExpandMode,
                v => _vm.ToolCardExpandMode = v,
                "collapsed"));
            var r3 = MakeSwitchRow(Lang.T("settings.chatDisplay.suppressEmoji"), _vm.SuppressEmoji, v => _vm.SuppressEmoji = v); r3.ShowSeparator = true;
            // 工作过程折叠（ZCode 式"已工作 X"，2026-10-04）：定稿后把本轮工具/思考/中间文字
            // 收进折叠块，只展开显示最终回答；流式过程不受影响。
            var r2f = MakeSwitchRow(Lang.T("settings.chatDisplay.workFold"), _vm.CollapseWorkProcess, v => _vm.CollapseWorkProcess = v); r2f.ShowSeparator = true;
            var streamRefreshRow = new FluentRow { LabelText = Lang.T("settings.chatDisplay.streamRefreshInterval"), Height = StandardRowHeight, ShowSeparator = true };
            streamRefreshRow.SetRightContent(BuildRightAlignedSlot(BuildStreamRefreshSlider(v => _vm.ChatStreamRefreshIntervalMs = v, _vm.ChatStreamRefreshIntervalMs)));
            var streamBatchRow = new FluentRow { LabelText = Lang.T("settings.chatDisplay.streamBatchInterval"), Height = StandardRowHeight, ShowSeparator = true };
            streamBatchRow.SetRightContent(BuildRightAlignedSlot(BuildStreamBatchSlider(v => _vm.ChatStreamBatchIntervalMs = v, _vm.ChatStreamBatchIntervalMs)));
            // 行间距（2026-10-04）：正文段落行高倍数，1.0=字体默认；工具/结果框的
            // 中文行距由内嵌组合字体（LineSpacing 1.32）单独修复，不走这个倍数。
            var lineHeightRow = new FluentRow { LabelText = Lang.T("settings.chatDisplay.lineHeight"), Height = StandardRowHeight, ShowSeparator = true };
            lineHeightRow.SetRightContent(BuildRightAlignedSlot(BuildLineHeightSlider()));
            var scaleRow = new FluentRow
            {
                LabelText = Lang.T("settings.appearance.uiScale"),
                Height = StandardRowHeight,
                ShowSeparator = false
            };
            scaleRow.SetRightContent(BuildRightAlignedSlot(BuildScaleSlider()));

            stack.Children.Add(MakeGroupCard(r1, r1e, r2, r2e, r2f, r3, streamRefreshRow, streamBatchRow, lineHeightRow, scaleRow));

            // ── 布局：头部显隐 + 对齐 + 头卡片宽度 ──
            stack.Children.Add(MakeGroupLabel(Lang.T("settings.chatDisplay.layout")));

            var headerRow = MakeSwitchRow(
                Lang.T("settings.chatDisplay.messageHeader"),
                _vm.ShowMessageHeader,
                v => _vm.ShowMessageHeader = v);
            headerRow.ShowSeparator = true;

            var runStatsRow = MakeSwitchRow(
                Lang.T("settings.chatDisplay.runStats"),
                _vm.ShowRunStats,
                v => _vm.ShowRunStats = v);
            runStatsRow.ShowSeparator = true;

            var userAlignRow = new FluentRow
            {
                LabelText = Lang.T("settings.chatDisplay.userAlign"),
                Height = StandardRowHeight,
                ShowSeparator = true
            };
            userAlignRow.SetRightContent(BuildAlignmentSegment(
                _vm.UserMessageRight, idx => _vm.UserMessageRight = idx == 1));

            var aiAlignRow = new FluentRow
            {
                LabelText = Lang.T("settings.chatDisplay.aiAlign"),
                Height = StandardRowHeight,
                ShowSeparator = true
            };
            aiAlignRow.SetRightContent(BuildAlignmentSegment(
                _vm.AiMessageRight, idx => _vm.AiMessageRight = idx == 1));

            var toolWidthRow = new FluentRow
            {
                LabelText = Lang.T("settings.chatDisplay.toolHeaderWidth"),
                Height = StandardRowHeight,
                ShowSeparator = true
            };
            toolWidthRow.SetRightContent(BuildToolHeaderWidthSegment(
                _vm.FullWidthToolHeaders, idx => _vm.FullWidthToolHeaders = idx == 1));

            var gapRow1 = new FluentRow { LabelText = Lang.T("settings.appearance.cardGap"), Height = StandardRowHeight };
            gapRow1.SetRightContent(BuildRightAlignedSlot(BuildSpacingSlider(v => _vm.CardGapPx = v, _vm.CardGapPx))); gapRow1.ShowSeparator = true;
            var gapRow2 = new FluentRow { LabelText = Lang.T("settings.appearance.headerContentGap"), Height = StandardRowHeight };
            gapRow2.SetRightContent(BuildRightAlignedSlot(BuildSpacingSlider(v => _vm.HeaderContentGapPx = v, _vm.HeaderContentGapPx))); gapRow2.ShowSeparator = true;
            var gapRow3 = new FluentRow { LabelText = Lang.T("settings.appearance.cardTextGap"), Height = StandardRowHeight };
            gapRow3.SetRightContent(BuildRightAlignedSlot(BuildSpacingSlider(v => _vm.CardTextGapPx = v, _vm.CardTextGapPx))); gapRow3.ShowSeparator = false;

            stack.Children.Add(MakeGroupCard(headerRow, userAlignRow, aiAlignRow, toolWidthRow, gapRow1, gapRow2, gapRow3));

            stack.Children.Add(MakeGroupLabel(Lang.T("settings.chatDisplay.style.panel")));
            var panelBgRow = new FluentRow
            {
                LabelText = Lang.T("settings.chatDisplay.panelBackground"),
                Height = StandardRowHeight,
                ShowSeparator = true
            };
            panelBgRow.SetRightContent(BuildRightAlignedSlot(BuildColorEditor(_vm.PanelBg, v => _vm.PanelBg = v)));
            var inputRadiusRow = new FluentRow
            {
                LabelText = Lang.T("settings.chatDisplay.inputCornerRadius"),
                Height = StandardRowHeight,
                ShowSeparator = false
            };
            inputRadiusRow.SetRightContent(BuildRightAlignedSlot(BuildPxSlider(0, 24, _vm.InputCardCornerRadius, v => _vm.InputCardCornerRadius = v)));
            stack.Children.Add(MakeGroupCard(panelBgRow, inputRadiusRow));

            // ── 卡片样式：用户气泡 / AI 气泡 / AI 正文 / thinking-tool 卡片 / 标题行 ──
            AddStyleGroup(stack,
                Lang.T("settings.chatDisplay.style.userBubble"),
                Lang.T("settings.chatDisplay.fillColor"), _vm.UserBubbleFillColor, v => _vm.UserBubbleFillColor = v,
                Lang.T("settings.chatDisplay.borderColor"), _vm.UserBubbleBorderColor, v => _vm.UserBubbleBorderColor = v,
                Lang.T("settings.chatDisplay.borderWidth"), 0, 6, _vm.UserBubbleBorderWidth, v => _vm.UserBubbleBorderWidth = v,
                Lang.T("settings.chatDisplay.cornerRadius"), 0, 24, _vm.UserBubbleCornerRadius, v => _vm.UserBubbleCornerRadius = v);

            AddStyleGroup(stack,
                Lang.T("settings.chatDisplay.style.aiBubble"),
                Lang.T("settings.chatDisplay.fillColor"), _vm.AiBubbleFillColor, v => _vm.AiBubbleFillColor = v,
                Lang.T("settings.chatDisplay.borderColor"), _vm.AiBubbleBorderColor, v => _vm.AiBubbleBorderColor = v,
                Lang.T("settings.chatDisplay.borderWidth"), 0, 6, _vm.AiBubbleBorderWidth, v => _vm.AiBubbleBorderWidth = v,
                Lang.T("settings.chatDisplay.cornerRadius"), 0, 24, _vm.AiBubbleCornerRadius, v => _vm.AiBubbleCornerRadius = v);

            AddStyleGroup(stack,
                Lang.T("settings.chatDisplay.style.aiMainText"),
                Lang.T("settings.chatDisplay.fillColor"), _vm.AiMainTextFillColor, v => _vm.AiMainTextFillColor = v,
                Lang.T("settings.chatDisplay.borderColor"), _vm.AiMainTextBorderColor, v => _vm.AiMainTextBorderColor = v,
                Lang.T("settings.chatDisplay.borderWidth"), 0, 6, _vm.AiMainTextBorderWidth, v => _vm.AiMainTextBorderWidth = v,
                Lang.T("settings.chatDisplay.cornerRadius"), 0, 24, _vm.AiMainTextCornerRadius, v => _vm.AiMainTextCornerRadius = v);

            AddStyleGroup(stack,
                Lang.T("settings.chatDisplay.style.toolCard"),
                Lang.T("settings.chatDisplay.fillColor"), _vm.ToolCardFillColor, v => _vm.ToolCardFillColor = v,
                Lang.T("settings.chatDisplay.borderColor"), _vm.ToolCardBorderColor, v => _vm.ToolCardBorderColor = v,
                Lang.T("settings.chatDisplay.borderWidth"), 0, 6, _vm.ToolCardBorderWidth, v => _vm.ToolCardBorderWidth = v,
                Lang.T("settings.chatDisplay.cornerRadius"), 0, 24, _vm.ToolCardCornerRadius, v => _vm.ToolCardCornerRadius = v,
                fontFamilyLabel: Lang.T("settings.chatDisplay.fontFamily"),
                currentFontFamily: _vm.ToolCardFontFamily,
                onFontFamily: v => _vm.ToolCardFontFamily = v,
                fontSizeLabel: Lang.T("settings.chatDisplay.fontSize"),
                currentFontSize: _vm.ToolCardFontSize,
                onFontSize: v => _vm.ToolCardFontSize = v,
                weight2Label: Lang.T("settings.chatDisplay.fontWeight"),
                currentWeight2: _vm.ToolContentFontWeight,
                onWeight2: v => _vm.ToolContentFontWeight = v);

            AddStyleGroup(stack,
                Lang.T("settings.chatDisplay.style.toolHeader"),
                Lang.T("settings.chatDisplay.fillColor"), _vm.ToolHeaderFillColor, v => _vm.ToolHeaderFillColor = v,
                Lang.T("settings.chatDisplay.borderColor"), _vm.ToolHeaderBorderColor, v => _vm.ToolHeaderBorderColor = v,
                Lang.T("settings.chatDisplay.borderWidth"), 0, 6, _vm.ToolHeaderBorderWidth, v => _vm.ToolHeaderBorderWidth = v,
                Lang.T("settings.chatDisplay.cornerRadius"), 0, 24, _vm.ToolHeaderCornerRadius, v => _vm.ToolHeaderCornerRadius = v,
                textColorLabel: Lang.T("settings.chatDisplay.textColor"),
                currentTextColor: _vm.ToolHeaderTextColor,
                onTextColor: v => _vm.ToolHeaderTextColor = v,
                weightLabel: Lang.T("settings.chatDisplay.fontWeight"),
                currentWeight: _vm.ToolHeaderFontWeight,
                onWeight: v => _vm.ToolHeaderFontWeight = v,
                fontFamilyLabel: Lang.T("settings.chatDisplay.fontFamily"),
                currentFontFamily: _vm.ToolHeaderFontFamily,
                onFontFamily: v => _vm.ToolHeaderFontFamily = v,
                fontSizeLabel: Lang.T("settings.chatDisplay.fontSize"),
                currentFontSize: _vm.ToolHeaderFontSize,
                onFontSize: v => _vm.ToolHeaderFontSize = v,
                switch2Label: Lang.T("settings.chatDisplay.collapseLeft"),
                currentSwitch2: _vm.ToolHeaderCollapseLeft,
                onSwitch2: v => _vm.ToolHeaderCollapseLeft = v,
                switch3Label: Lang.T("settings.chatDisplay.showEmoji"),
                currentSwitch3: _vm.ToolHeaderShowEmoji,
                onSwitch3: v => _vm.ToolHeaderShowEmoji = v,
                collapseThresholdLabel: Lang.T("settings.chatDisplay.collapseLineThreshold"),
                currentCollapseThreshold: _vm.ToolCollapseButtonLineThreshold,
                onCollapseThreshold: v => _vm.ToolCollapseButtonLineThreshold = v);

            AddTableStyleGroup(stack);

            return sv;
        }

        private TextBlock MakeGroupLabel(string text) => new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
            Margin = new Thickness(4, 6, 0, 8)
        };

        private FluentGroupCard MakeRowCard(UIElement row) => new FluentGroupCard
        {
            Child = row,
            Margin = new Thickness(0, 0, 0, 10)
        };

        /// <summary>
        /// 把多行作为各自独立的小卡片（白底、圆角、卡片间留白），外层再包一个大卡片组。
        /// 每个小卡片明确独立，高度各自分明，互不影响。
        /// </summary>
        private Border MakeGroupCard(params FluentRow[] rows)
        {
            var sp = new StackPanel();
            for (int i = 0; i < rows.Length; i++)
            {
                // 组内行不显示自带分隔线（用卡片间的细灰线分隔）
                rows[i].ShowSeparator = false;
                // 每行一个小卡片：卡片底、圆角
                sp.Children.Add(new Border
                {
                    Background = SettingsTheme.CardBg,
                    CornerRadius = new CornerRadius(8),
                    Child = rows[i]
                });
                // 卡片之间插一条细分隔线（最后一项后不加）
                if (i < rows.Length - 1)
                {
                    sp.Children.Add(new Border
                    {
                        Height = 1,
                        Background = SettingsTheme.Divider,
                        Margin = new Thickness(8, 0, 8, 0)
                    });
                }
            }
            // 外层大卡片组：卡片底（和小卡片一致，间隙不露灰）+ 圆角 + 边框
            return new Border
            {
                Background = SettingsTheme.CardBg,
                BorderBrush = SettingsTheme.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(4),
                Child = sp,
                Margin = new Thickness(0, 0, 0, 10)
            };
        }

        private FrameworkElement BuildRightAlignedSlot(UIElement content)
        {
            var slot = new Grid
            {
                Width = 340,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            if (content is FrameworkElement fe)
                fe.HorizontalAlignment = HorizontalAlignment.Right;

            slot.Children.Add(content);
            return slot;
        }

        private UIElement BuildColorSwatches(string selectedHex)
        {
            var swatches = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var hexes = SettingsViewModel.PresetHexColors;
            for (int i = 0; i < hexes.Length; i++)
            {
                bool isLast = i == hexes.Length - 1;
                var swatch = new Border
                {
                    Width = 30, Height = 30,
                    CornerRadius = new CornerRadius(15), // 圆形（Fluent 风格）
                    Margin = new Thickness(0, 0, isLast ? 0 : 8, 0),
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hexes[i])),
                    Cursor = Cursors.Hand,
                    Tag = hexes[i]
                };
                bool sel = string.Equals(selectedHex, hexes[i], StringComparison.OrdinalIgnoreCase);
                if (sel)
                {
                    swatch.BorderBrush = SelectedAccent;
                    swatch.BorderThickness = new Thickness(2.5);
                    swatch.Margin = new Thickness(-1, -1, isLast ? 0 : 7, -1);
                }
                swatch.MouseLeftButtonUp += (s, e) =>
                {
                    var h = (string)((Border)s).Tag;
                    _vm.EmojiColor = h;
                    var slot = swatches.Parent as Panel;
                    if (slot == null)
                        return;
                    slot.Children.Clear();
                    slot.Children.Add(BuildColorSwatches(h));
                };
                swatches.Children.Add(swatch);
            }
            return swatches;
        }

        // 统一滑块控件：左边 - 按钮 + 滑块 + 右边 + 按钮 + 数值标签。
        private UIElement BuildStepperSlider(double min, double max, double current, double step,
            string format, Action<double> onChange, Func<double, string> formatter = null, double valueWidth = 68)
        {
            // 固定宽度容器(与 BuildRightAlignedSlot 的 340 一致) + 右对齐：所有滑块行
            // 的 − 号起点、滑块、+ 号、值标签均垂直对齐，不因外层包裹差异而错位。
            var wrapper = new Grid
            {
                Width = 340,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var host = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var minusLbl = new TextBlock
            {
                Text = "−", FontSize = 14, FontWeight = FontWeights.Bold,
                Foreground = TextSecondary, Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Width = 16
            };
            var plusLbl = new TextBlock
            {
                Text = "+", FontSize = 14, FontWeight = FontWeights.Bold,
                Foreground = TextSecondary, Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Width = 16
            };

            var slider = new Slider
            {
                Minimum = min, Maximum = max, Value = current,
                Width = 140, TickFrequency = step,
                IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center
            };

            var valLbl = new TextBlock
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12, Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right,
                Width = valueWidth,
                Text = FormatValue(current)
            };

            string FormatValue(double v) => formatter != null ? formatter(v) : string.Format(format, v);

            void Apply(double v)
            {
                v = Math.Max(min, Math.Min(max, v));
                v = Math.Round(v / step) * step;
                slider.Value = v;
                valLbl.Text = FormatValue(v);
                onChange(v);
            }

            minusLbl.MouseLeftButtonDown += (_, __) => Apply(slider.Value - step);
            plusLbl.MouseLeftButtonDown += (_, __) => Apply(slider.Value + step);
            slider.ValueChanged += (_, __) =>
            {
                var v = Math.Round(slider.Value / step) * step;
                valLbl.Text = FormatValue(v);
                onChange(v);
            };

            host.Children.Add(minusLbl);
            host.Children.Add(slider);
            host.Children.Add(plusLbl);
            host.Children.Add(valLbl);
            wrapper.Children.Add(host);
            return wrapper;
        }

        private UIElement BuildScaleSlider()
        {
            return BuildStepperSlider(0.5, 3.0, _vm.UiScale, 0.1, "{0:F1}x",
                v => _vm.UiScale = (float)Math.Round(v, 1));
        }

        private UIElement BuildSpacingSlider(Action<int> onChange, int current)
        {
            return BuildStepperSlider(0, 40, current, 1, "{0} px",
                v => onChange((int)v));
        }

        private UIElement BuildStreamRefreshSlider(Action<int> onChange, int current)
        {
            return BuildStepperSlider(0, 500, current, 5, "{0} ms",
                v => onChange((int)v),
                v => v <= 0
                    ? Lang.T("settings.chatDisplay.streamRefreshImmediate")
                    : Lang.T("settings.chatDisplay.streamRefreshValue", (int)v),
                68);
        }

        private UIElement BuildStreamBatchSlider(Action<int> onChange, int current)
        {
            return BuildStepperSlider(0, 500, current, 5, "{0} ms",
                v => onChange((int)v),
                v => v <= 0
                    ? Lang.T("settings.chatDisplay.streamRefreshImmediate")
                    : Lang.T("settings.chatDisplay.streamRefreshValue", (int)v),
                68);
        }

        private UIElement BuildLineHeightSlider()
        {
            return BuildStepperSlider(1.0, 2.0, _vm.ChatLineHeight, 0.05, "{0:F2}x",
                v => _vm.ChatLineHeight = v);
        }

        private UIElement BuildCollapseThresholdSlider(Action<int> onChange, int current)
        {
            return BuildStepperSlider(0, 40, current, 1, "{0}",
                v => onChange((int)v),
                v => v <= 0
                    ? Lang.T("settings.chatDisplay.collapseAlways")
                    : Lang.T("settings.chatDisplay.collapseLineValue", (int)v),
                60);
        }

        // 粗细/圆角/字号滑块（带自定义范围与回调）。用于卡片样式调节。
        private UIElement BuildPxSlider(int min, int max, int current, Action<int> onChange)
        {
            return BuildStepperSlider(min, max, current, 1, "{0} px",
                v => onChange((int)v));
        }

        private UIElement BuildHalfPxSlider(double min, double max, double current, Action<double> onChange)
        {
            return BuildStepperSlider(min, max, current, 0.5, "{0:F1} px",
                v => onChange(Math.Round(v * 2, MidpointRounding.AwayFromZero) / 2.0));
        }

        // 颜色行：预览色块(可点击调色板) + hex 文本框，回车/失焦时回写。
        // currentHex 为空("")表示"自动/默认"：文本框显示占位提示，预览显示斜线纹理。
        private UIElement BuildColorEditor(string currentHex, Action<string> onChange)
        {
            var host = new StackPanel { Orientation = Orientation.Horizontal };
            bool isAuto = string.IsNullOrWhiteSpace(currentHex);
            var swatch = new Border
            {
                Width = 24, Height = 24,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = isAuto ? MakeAutoBrush() : TryParseBrush(currentHex),
                Cursor = Cursors.Hand,
                BorderBrush = SettingsTheme.InputBorderStrong,
                BorderThickness = new Thickness(1)
            };

            var box = new TextBox
            {
                Text = isAuto ? "" : currentHex,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Width = 92,
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(1),
                BorderBrush = SettingsTheme.InputBorderStrong,
                Foreground = TextPrimary,
                // 必须设不透明背景：WPF TextBox 默认透明背景，在嵌套容器里点击会穿透、拿不到焦点无法编辑。
                Background = SettingsTheme.InputBg,
                CaretBrush = TextPrimary,
                Padding = new Thickness(6, 2, 6, 2)
            };
            SetPlaceholder(box, isAuto ? Lang.T("settings.chatDisplay.fillAuto") : null);

            // 用户输入时实时恢复前景色，避免浅灰 placeholder 色导致看不见输入
            box.TextChanged += (_, __) =>
            {
                box.Foreground = string.IsNullOrEmpty(box.Text) ? PlaceholderBrush : TextPrimary;
            };

            // 颜色回写 + swatch/box 同步更新
            void ApplyHex(string v)
            {
                if (!string.IsNullOrEmpty(v))
                {
                    if (!v.StartsWith("#")) v = "#" + v;
                    box.Text = v;
                    swatch.Background = TryParseBrush(v);
                    SetPlaceholder(box, null);
                }
                else
                {
                    box.Text = "";
                    swatch.Background = MakeAutoBrush();
                    SetPlaceholder(box, Lang.T("settings.chatDisplay.fillAuto"));
                }
                onChange(v);
            }

            // 调色板 Popup（绑定到 swatch，点击色块打开）
            Popup palette = null;
            swatch.MouseLeftButtonUp += (_, __) =>
            {
                if (palette == null)
                    palette = BuildColorPalette(ApplyHex, () => palette.IsOpen = false);
                // 重新定位到色块下方
                palette.PlacementTarget = swatch;
                palette.Placement = PlacementMode.Bottom;
                palette.HorizontalOffset = 0;
                palette.VerticalOffset = 4;
                palette.IsOpen = true;
            };

            void Commit()
            {
                var v = (box.Text ?? "").Trim();
                ApplyHex(v);
            }
            box.LostFocus += (_, __) => Commit();
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Commit();
                    e.Handled = true;
                    Keyboard.Focus(null);
                    box.Focusable = false;
                    box.Focusable = true;
                }
            };
            host.Children.Add(swatch);
            host.Children.Add(box);
            return host;
        }

        // 构建调色板 Popup：预设色格子 + "自动" + "更多颜色"(原生 ColorDialog)。
        private Popup BuildColorPalette(Action<string> applyHex, Action close)
        {
            // 预设色板（覆盖常用中性色/主题色，含黑/白）
            var presets = new[]
            {
                "#FFFFFF","#F5F5F5","#EEEEEE","#E0E0E0","#C8C8C8","#9E9E9E","#616161","#424242","#000000",
                "#E3F2FD","#BBDEFB","#90CAF9","#64B5F6","#2196F3","#1976D2","#0D47A1",
                "#E8F5E9","#C8E6C9","#A5D6A7","#81C784","#66BB6A","#43A047","#1B5E20",
                "#FFF3E0","#FFE0B2","#FFCC80","#FFB74D","#FF9800","#F57C00","#E65100",
                "#FFEBEE","#FFCDD2","#EF9A9A","#E57373","#EF5350","#E53935","#C62828",
                "#F3E5F5","#E1BEE7","#CE93D8","#BA68C8","#AB47BC","#8E24AA","#4A148C",
                "#ECEFF1","#CFD8DC","#B0BEC5","#78909C","#546E7A","#37474F","#263238"
            };

            // 色块网格（每行 9 个）
            var grid = new UniformGrid { Columns = 9, Rows = 0, Margin = new Thickness(8) };
            foreach (var hex in presets)
            {
                var cell = new Border
                {
                    Width = 18, Height = 18,
                    Margin = new Thickness(1),
                    Background = TryParseBrush(hex),
                    BorderBrush = SettingsTheme.Divider,
                    BorderThickness = new Thickness(0.5),
                    Cursor = Cursors.Hand
                };
                var captured = hex;
                cell.MouseLeftButtonUp += (_, __) => { applyHex(captured); close(); };
                grid.Children.Add(cell);
            }

            var autoBtn = BuildPaletteActionButton(
                Lang.T("settings.chatDisplay.fillAuto"),
                48,
                () => { applyHex(""); close(); });

            var moreBtn = BuildPaletteActionButton(
                Lang.T("settings.chatDisplay.moreColors"),
                104,
                () =>
                {
                    close();
                    try
                    {
                        using (var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true })
                        {
                            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                            {
                                var c = dlg.Color;
                                applyHex($"#{c.R:X2}{c.G:X2}{c.B:X2}");
                            }
                        }
                    }
                    catch { }
                });

            var panel = new StackPanel { Orientation = Orientation.Vertical };
            panel.Children.Add(grid);
            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(12, 4, 12, 10),
                VerticalAlignment = VerticalAlignment.Center
            };
            btnRow.Children.Add(autoBtn);
            moreBtn.Margin = new Thickness(8, 0, 0, 0);
            btnRow.Children.Add(moreBtn);
            panel.Children.Add(btnRow);

            var container = new Border
            {
                Background = SettingsTheme.CardBg,
                BorderBrush = SettingsTheme.InputBorderStrong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2),
                Child = panel
            };

            var popup = new Popup
            {
                Child = container,
                StaysOpen = false,        // 点外部自动关闭
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade
            };
            return popup;
        }

        private static Border BuildPaletteActionButton(string text, double width, Action onClick)
        {
            var normalBg = SettingsTheme.WindowBg;
            var hoverBg = SettingsTheme.HoverOverlayStrong;
            var pressedBg = SettingsTheme.HoverOverlay;
            var borderBrush = SettingsTheme.InputBorderStrong;

            var label = new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.None
            };

            var button = new Border
            {
                Width = width,
                Height = 28,
                Padding = new Thickness(8, 0, 8, 0),
                Background = normalBg,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Cursor = Cursors.Hand,
                Child = label
            };
            button.MouseEnter += (_, __) => button.Background = hoverBg;
            button.MouseLeave += (_, __) => button.Background = normalBg;
            button.MouseLeftButtonDown += (_, e) =>
            {
                button.Background = pressedBg;
                e.Handled = true;
            };
            button.MouseLeftButtonUp += (_, e) =>
            {
                button.Background = hoverBg;
                onClick?.Invoke();
                e.Handled = true;
            };

            return button;
        }

        // "自动"填充色的斜线纹理预览（表示用默认派生色）。
        // 用 DrawingBrush + Geometry 实现，不依赖 System.Windows.Shapes（WinForms 项目未引用）。
        private static Brush MakeAutoBrush()
        {
            // 斜线（从左下到右上），8x8 平铺
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(0, 8), false, false);
                ctx.LineTo(new Point(8, 0), true, false);
            }
            // 斜线纹理底色跟随主题（明亮浅灰 / 暗黑深灰）。
            var bg = SettingsTheme.IsDark ? Color.FromRgb(0x33, 0x33, 0x33) : Color.FromRgb(0xF0, 0xF0, 0xF0);
            var line = SettingsTheme.IsDark ? Color.FromRgb(0x5A, 0x5A, 0x5A) : Color.FromRgb(0xC8, 0xC8, 0xC8);
            var db = new DrawingBrush
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 8, 8),
                ViewboxUnits = BrushMappingMode.Absolute,
                ViewportUnits = BrushMappingMode.Absolute,
                Drawing = new DrawingGroup
                {
                    Children =
                    {
                        new GeometryDrawing { Brush = new SolidColorBrush(bg), Geometry = new RectangleGeometry(new Rect(0,0,8,8)) },
                        new GeometryDrawing { Pen = new Pen(new SolidColorBrush(line), 1.5), Geometry = geo }
                    }
                }
            };
            return db;
        }

        // 简易 placeholder：用 Tag 传递提示文本（WPF TextBox 无原生 placeholder，这里用浅灰前景模拟）。
        private static void SetPlaceholder(TextBox box, string hint)
        {
            // 仅在无文本时显示提示色，有文本时恢复。
            if (!string.IsNullOrEmpty(hint) && string.IsNullOrEmpty(box.Text))
            {
                box.Foreground = PlaceholderBrush;
                box.Tag = hint;
            }
            else if (string.IsNullOrEmpty(box.Text) && box.Tag is string)
            {
                box.Foreground = PlaceholderBrush;
            }
            else
            {
                box.Foreground = TextPrimary;
                box.Tag = hint;
            }
        }

        private static Brush TryParseBrush(string hex)
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { return new SolidColorBrush(Color.FromRgb(0xE5, 0xE5, 0xE5)); }
        }

        // 一组卡片样式：填充色 + 框线颜色 + 粗细 + 圆角 四行。
        // currentFill 为空("")表示"自动/默认"，编辑器显示占位提示。
        private void AddStyleGroup(
            StackPanel stack,
            string groupLabel,
            string fillLabel, string currentFill, Action<string> onFill,
            string colorLabel, string currentColor, Action<string> onColor,
            string widthLabel, int minW, int maxW, int currentW, Action<int> onWidth,
            string radiusLabel, int minR, int maxR, int currentR, Action<int> onRadius,
            string textColorLabel = null, string currentTextColor = null, Action<string> onTextColor = null,
            string switchLabel = null, bool currentSwitch = false, Action<bool> onSwitch = null,
            string weightLabel = null, string currentWeight = null, Action<string> onWeight = null,
            string weight2Label = null, string currentWeight2 = null, Action<string> onWeight2 = null,
            string switch2Label = null, bool currentSwitch2 = false, Action<bool> onSwitch2 = null,
            string switch3Label = null, bool currentSwitch3 = false, Action<bool> onSwitch3 = null,
            string collapseThresholdLabel = null, int currentCollapseThreshold = 10, Action<int> onCollapseThreshold = null,
            string fontFamilyLabel = null, string currentFontFamily = null, Action<string> onFontFamily = null,
            string fontSizeLabel = null, int currentFontSize = 12, Action<int> onFontSize = null)
        {
            stack.Children.Add(MakeGroupLabel(groupLabel));

            var rows = new List<FluentRow>();

            var fillRow = new FluentRow { LabelText = fillLabel, Height = StandardRowHeight, ShowSeparator = true };
            fillRow.SetRightContent(BuildRightAlignedSlot(BuildColorEditor(currentFill, onFill)));
            rows.Add(fillRow);

            if (textColorLabel != null)
            {
                var textRow = new FluentRow { LabelText = textColorLabel, Height = StandardRowHeight, ShowSeparator = true };
                textRow.SetRightContent(BuildRightAlignedSlot(BuildColorEditor(currentTextColor, onTextColor)));
                rows.Add(textRow);
            }

            if (weightLabel != null && onWeight != null)
            {
                var weightRow = new FluentRow { LabelText = weightLabel, Height = StandardRowHeight, ShowSeparator = true };
                weightRow.SetRightContent(BuildRightAlignedSlot(BuildFontWeightSegment(currentWeight, onWeight)));
                rows.Add(weightRow);
            }
            if (weight2Label != null && onWeight2 != null)
            {
                var weight2Row = new FluentRow { LabelText = weight2Label, Height = StandardRowHeight, ShowSeparator = true };
                weight2Row.SetRightContent(BuildRightAlignedSlot(BuildFontWeightSegment(currentWeight2, onWeight2)));
                rows.Add(weight2Row);
            }

            var colorRow = new FluentRow { LabelText = colorLabel, Height = StandardRowHeight, ShowSeparator = true };
            colorRow.SetRightContent(BuildRightAlignedSlot(BuildColorEditor(currentColor, onColor)));
            rows.Add(colorRow);

            var widthRow = new FluentRow { LabelText = widthLabel, Height = StandardRowHeight, ShowSeparator = true };
            widthRow.SetRightContent(BuildRightAlignedSlot(BuildPxSlider(minW, maxW, currentW, onWidth)));
            rows.Add(widthRow);

            var radiusRow = new FluentRow { LabelText = radiusLabel, Height = StandardRowHeight };
            radiusRow.SetRightContent(BuildRightAlignedSlot(BuildPxSlider(minR, maxR, currentR, onRadius)));
            rows.Add(radiusRow);

            if (switchLabel != null)
            {
                var swRow = MakeSwitchRow(switchLabel, currentSwitch, onSwitch);
                rows.Add(swRow);
            }

            if (switch2Label != null)
            {
                var sw2Row = MakeSwitchRow(switch2Label, currentSwitch2, onSwitch2);
                rows.Add(sw2Row);
            }

            if (switch3Label != null)
            {
                var sw3Row = MakeSwitchRow(switch3Label, currentSwitch3, onSwitch3);
                rows.Add(sw3Row);
            }

            if (collapseThresholdLabel != null)
            {
                var thresholdRow = new FluentRow { LabelText = collapseThresholdLabel, Height = StandardRowHeight, ShowSeparator = true };
                thresholdRow.SetRightContent(BuildRightAlignedSlot(BuildCollapseThresholdSlider(onCollapseThreshold, currentCollapseThreshold)));
                rows.Add(thresholdRow);
            }

            if (fontFamilyLabel != null)
            {
                var ffRow = new FluentRow { LabelText = fontFamilyLabel, Height = StandardRowHeight, ShowSeparator = true };
                ffRow.SetRightContent(BuildRightAlignedSlot(BuildFontFamilyCombo(currentFontFamily, onFontFamily)));
                rows.Add(ffRow);
            }

            if (fontSizeLabel != null)
            {
                var fsRow = new FluentRow { LabelText = fontSizeLabel, Height = StandardRowHeight };
                fsRow.SetRightContent(BuildRightAlignedSlot(BuildPxSlider(9, 24, currentFontSize, onFontSize)));
                rows.Add(fsRow);
            }

            stack.Children.Add(MakeGroupCard(rows.ToArray()));
        }

        private void AddTableStyleGroup(StackPanel stack)
        {
            stack.Children.Add(MakeGroupLabel(Lang.T("settings.chatDisplay.style.table")));

            var headerFillRow = new FluentRow { LabelText = Lang.T("settings.chatDisplay.fillColor"), Height = StandardRowHeight, ShowSeparator = true };
            headerFillRow.SetRightContent(BuildRightAlignedSlot(BuildColorEditor(_vm.TableHeaderFillColor, v => _vm.TableHeaderFillColor = v)));

            var borderColorRow = new FluentRow { LabelText = Lang.T("settings.chatDisplay.borderColor"), Height = StandardRowHeight, ShowSeparator = true };
            borderColorRow.SetRightContent(BuildRightAlignedSlot(BuildColorEditor(_vm.TableBorderColor, v => _vm.TableBorderColor = v)));

            var borderWidthRow = new FluentRow { LabelText = Lang.T("settings.chatDisplay.borderWidth"), Height = StandardRowHeight };
            borderWidthRow.SetRightContent(BuildRightAlignedSlot(BuildHalfPxSlider(0.5, 3.0, _vm.TableBorderWidth, v => _vm.TableBorderWidth = v)));

            stack.Children.Add(MakeGroupCard(headerFillRow, borderColorRow, borderWidthRow));
        }

        private static readonly string[] FontFamilyPresets =
        {
            "", "微软雅黑", "宋体", "黑体", "楷体", "仿宋", "Arial", "Segoe UI", "Consolas",
            "Times New Roman", "Courier New", "Verdana", "Tahoma", "Georgia"
        };

        private static ComboBox BuildFontFamilyCombo(string current, Action<string> onChange)
        {
            var combo = new ComboBox
            {
                Width = 160,
                Height = 28,
                VerticalAlignment = VerticalAlignment.Center,
                IsEditable = true,
                FontSize = 12
            };
            foreach (var name in FontFamilyPresets)
                combo.Items.Add(string.IsNullOrEmpty(name) ? Lang.T("settings.chatDisplay.fontDefault") : name);
            var idx = string.IsNullOrEmpty(current) ? 0 : Math.Max(0, Array.IndexOf(FontFamilyPresets, current));
            if (idx < 0) { combo.Items.Insert(0, current); idx = 0; }
            combo.SelectedIndex = idx;
            combo.SelectionChanged += (s, e) =>
            {
                if (combo.SelectedIndex < 0) return;
                var selected = combo.SelectedItem?.ToString();
                if (selected == Lang.T("settings.chatDisplay.fontDefault")) selected = "";
                onChange?.Invoke(selected ?? "");
            };
            return combo;
        }

        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?
        //  楂樼骇椤?
        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?

        // ── MCP 服务器页（P3 v1.1 → 2026-10-03 提升为第 5 个一级导航页）：服务器列表
        //    （添加/编辑表单 + 启用/信任开关 + 移除 + 打开配置）+ 使用说明卡。
        //    开关直写 Program.Config 并 Save()（与 seed-mcp.ps1 同一真源）；改后重启生效
        //    （McpRegistry 启动时一次性初始化）。──
        private UIElement BuildMcpPage()
        {
            var sv = MakeScrollPage(out var stack);

            stack.Children.Add(MakeGroupLabel("服务器"));
            stack.Children.Add(BuildMcpGroup());

            stack.Children.Add(MakeGroupLabel("使用说明"));
            stack.Children.Add(MakeMcpInfoCard());

            return sv;
        }

        /// <summary>使用说明卡：iOS 设置风格的分组说明文案（工具命名/权限语义/生效时机/Win7 边界）。</summary>
        private UIElement MakeMcpInfoCard()
        {
            var lines = new[]
            {
                "工具名格式 mcp__{服务器}__{工具}：注册成功后的下一个新会话轮次可用，聊天流会提示接入数量。",
                "权限：未信任的服务器在任何模式下每次调用都请求确认（推荐）；信任后按写工具语义随档放行（auto-edit 档仍会询问）。",
                "本页改动保存后需重启应用生效——MCP 连接在应用启动时后台建立。",
                "stdio 型启动本地子进程（命令+参数+环境变量）；http 型直连 streamable HTTP 端点（URL+请求头）。",
                "Win7 边界：Node 系 server 不可用；HTTP 型与兼容版 Python（≤3.8）系 server 是现实路径；TLS 依赖系统根证书。",
                "协议层自检：tools/mcpmock + tools/dev/run-driver.ps1 tools/dev/mcp-check.cs（stdio）与 mcp-http-check.cs（HTTP/SSE）。",
            };
            var panel = new StackPanel();
            foreach (var line in lines)
                panel.Children.Add(new TextBlock
                {
                    Text = "·  " + line,
                    FontSize = 12,
                    Foreground = TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 3),
                });
            var card = new FluentGroupCard
            {
                Child = panel,
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(14, 10, 14, 12),
            };
            return card;
        }

        private Border _mcpGroupHost;

        private UIElement BuildMcpGroup()
        {
            _mcpGroupHost = new Border();
            RebuildMcpGroupContent();
            return _mcpGroupHost;
        }

        private void RebuildMcpGroupContent()
        {
            var panel = new StackPanel();
            var servers = Program.Config?.McpServers ?? new List<WinAgent.Services.Mcp.McpServerConfig>();
            var running = WinAgent.Services.Mcp.McpRegistry.ToolCount;

            if (servers.Count == 0)
            {
                var emptyRow = new FluentRow
                {
                    LabelText = "未配置服务器",
                    Height = StandardRowHeight,
                    ShowSeparator = false,
                };
                emptyRow.SetRightContent(new TextBlock
                {
                    Text = "本会话已接入 " + running + " 个 MCP 工具" + (running > 0 ? "（旧配置）" : ""),
                    FontSize = 12,
                    Foreground = TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                panel.Children.Add(MakeGroupCard(emptyRow));
            }
            else
            {
                var rows = new List<FluentRow>();
                for (int i = 0; i < servers.Count; i++)
                {
                    var idx = i;
                    var srv = servers[i];
                    var row = new FluentRow
                    {
                        LabelText = srv.Name + "（" + (srv.Transport == "http" ? "HTTP" : "stdio") + "）" +
                                    (srv.Trust ? " · 受信" : ""),
                        Height = 44,
                        ShowSeparator = i < servers.Count - 1,
                    };
                    var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var enabledBox = new CheckBox
                    {
                        Content = "启用",
                        IsChecked = srv.Enabled,
                        Margin = new Thickness(0, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    enabledBox.Checked += (s, e) => MutateMcpServer(idx, c => c.Enabled = true);
                    enabledBox.Unchecked += (s, e) => MutateMcpServer(idx, c => c.Enabled = false);
                    right.Children.Add(enabledBox);
                    var trustBox = new CheckBox
                    {
                        Content = "信任（免逐次确认）",
                        IsChecked = srv.Trust,
                        Margin = new Thickness(0, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = "信任=按写工具语义随权限档放行（auto-edit 档仍会询问）；未信任=任何模式下每次调用都请求确认",
                    };
                    trustBox.Checked += (s, e) => MutateMcpServer(idx, c => c.Trust = true);
                    trustBox.Unchecked += (s, e) => MutateMcpServer(idx, c => c.Trust = false);
                    right.Children.Add(trustBox);
                    var edit = new Button
                    {
                        Content = "编辑",
                        Padding = new Thickness(10, 3, 10, 3),
                        FontSize = 12,
                        Margin = new Thickness(0, 0, 8, 0),
                        Cursor = Cursors.Hand,
                    };
                    edit.Click += (s, e) =>
                    {
                        var host = FindHostForm();
                        // 管理器窗口（2026-10-06 图一/模型编辑同构）：窗内完成编辑/新增/删除并持久化
                        if (WinAgent.UI.McpServerDialog.Show(host, Program.Config.McpServers, SaveMcpConfig, srv.Name))
                            RebuildMcpGroupContent();
                    };
                    right.Children.Add(edit);
                    var remove = new Button
                    {
                        Content = "移除",
                        Padding = new Thickness(10, 3, 10, 3),
                        FontSize = 12,
                        Cursor = Cursors.Hand,
                    };
                    remove.Click += (s, e) =>
                    {
                        if (MessageBox.Show("移除 MCP 服务器 " + srv.Name + "？（重启后生效）", "确认",
                                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                        Program.Config.McpServers.RemoveAt(idx);
                        SaveMcpConfig();
                        RebuildMcpGroupContent();
                    };
                    right.Children.Add(remove);
                    row.SetRightContent(right);
                    rows.Add(row);
                }
                panel.Children.Add(MakeGroupCard(rows.ToArray()));
            }

            // 添加（GUI 表单）+ 打开配置 + 生效说明
            var actionRow = new FluentRow
            {
                LabelText = "新增/编辑服务器（高级字段仍可直编 config.json，示例 tools/dev/seed-mcp.ps1）",
                Height = StandardRowHeight,
                ShowSeparator = false,
            };
            var actionRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var addBtn = new Button
            {
                Content = "添加服务器…",
                Padding = new Thickness(12, 3, 12, 3),
                FontSize = 12,
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand,
            };
            addBtn.Click += (s, e) =>
            {
                if (Program.Config.McpServers == null)
                    Program.Config.McpServers = new List<WinAgent.Services.Mcp.McpServerConfig>();
                var host = FindHostForm();
                if (WinAgent.UI.McpServerDialog.Show(host, Program.Config.McpServers, SaveMcpConfig))
                    RebuildMcpGroupContent();
            };
            actionRight.Children.Add(addBtn);
            var openBtn = new Button
            {
                Content = "打开 config.json",
                Padding = new Thickness(12, 3, 12, 3),
                FontSize = 12,
                Cursor = Cursors.Hand,
            };
            openBtn.Click += (s, e) =>
            {
                try { System.Diagnostics.Process.Start("notepad.exe", Program.Config.ConfigPath); }
                catch (Exception ex) { MessageBox.Show("打开失败：" + ex.Message); }
            };
            actionRight.Children.Add(openBtn);
            actionRow.SetRightContent(actionRight);
            panel.Children.Add(MakeRowCard(actionRow));
            panel.Children.Add(new TextBlock
            {
                Text = "MCP 在应用启动时连接（后台初始化，聊天流会提示接入数量）；此处改动保存后重启应用生效。",
                FontSize = 11.5,
                Foreground = TextTertiary,
                Margin = new Thickness(4, 6, 4, 0),
                TextWrapping = TextWrapping.Wrap,
            });

            _mcpGroupHost.Child = panel;
        }

        private static void MutateMcpServer(int index, Action<WinAgent.Services.Mcp.McpServerConfig> mutate)
        {
            var list = Program.Config?.McpServers;
            if (list == null || index < 0 || index >= list.Count) return;
            mutate(list[index]);
            SaveMcpConfig();
        }

        private static void SaveMcpConfig()
        {
            try { Program.Config?.Save(); }
            catch (Exception ex) { MessageBox.Show("保存失败：" + ex.Message); }
        }

        /// <summary>取承载本 WPF 视图的 WinForms 窗体（设置窗/ElementHost 链）作模态
        /// 对话框的 Owner——WPF Window.ShowDialog 对 WinForms 宿主无法模态，MCP 表单
        /// 对话框是 WinForms 薄壳（ModelEditDialogWpf 同款承载模式）。</summary>
        private System.Windows.Forms.Form FindHostForm()
        {
            try
            {
                var src = System.Windows.PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
                if (src != null)
                {
                    var ctl = System.Windows.Forms.Control.FromChildHandle(src.Handle);
                    if (ctl != null) return ctl.FindForm();
                }
            }
            catch { }
            return null;
        }

        private UIElement BuildAdvancedPage()
        {
            var sv = MakeScrollPage(out var stack);

            var debugRow = MakeSwitchRow(Lang.T("settings.advanced.debugLog"), _vm.DebugMode, v => _vm.DebugMode = v);
            debugRow.Height = StandardRowHeight; debugRow.ShowSeparator = false;
            stack.Children.Add(MakeRowCard(debugRow));

            // 安全权限开关:控制 AI 写/危险操作是否需弹窗确认
            stack.Children.Add(MakeGroupLabel("安全权限"));
            var writeRow = MakeSwitchRow("允许 AI 写入操作", _vm.EnableWriteOperations, v => _vm.EnableWriteOperations = v);
            writeRow.Height = StandardRowHeight; writeRow.ShowSeparator = true;
            var destructiveRow = MakeSwitchRow("允许 AI 危险操作", _vm.EnableDestructiveOperations, v => _vm.EnableDestructiveOperations = v);
            destructiveRow.Height = StandardRowHeight; destructiveRow.ShowSeparator = false;
            stack.Children.Add(MakeGroupCard(writeRow, destructiveRow));

            // 联网搜索：插件侧 web_search/web_fetch 工具的后端配置（任何模型商可用，与模型协议无关）。
            stack.Children.Add(MakeGroupLabel("联网搜索"));
            var webSwitchRow = MakeSwitchRow("启用联网搜索（web_search / web_fetch 工具）", _vm.WebSearchEnabled,
                v => { _vm.WebSearchEnabled = v; });
            webSwitchRow.Height = StandardRowHeight; webSwitchRow.ShowSeparator = true;

            var providerRow = new FluentRow { LabelText = "搜索引擎", Height = StandardRowHeight, ShowSeparator = true };
            _webSearchProviderBox = new ComboBox
            {
                MinWidth = 190, Height = 30, FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _webSearchProviderBox.Items.Add(new ComboBoxItem { Content = "自动轮换（推荐）", Tag = "auto" });
            _webSearchProviderBox.Items.Add(new ComboBoxItem { Content = "Bing（网页抓取，不稳定）", Tag = "bing" });
            _webSearchProviderBox.Items.Add(new ComboBoxItem { Content = "智谱搜索（需Key，¥0.01起/次）", Tag = "zhipu" });
            _webSearchProviderBox.Items.Add(new ComboBoxItem { Content = "Tavily（可Key）", Tag = "tavily" });
            _webSearchProviderBox.Items.Add(new ComboBoxItem { Content = "Exa（免Key）", Tag = "exa" });
            _webSearchProviderBox.Items.Add(new ComboBoxItem { Content = "Parallel（免Key）", Tag = "parallel" });
            _webSearchProviderBox.Items.Add(new ComboBoxItem { Content = "Firecrawl（免Key）", Tag = "firecrawl" });
            _webSearchProviderBox.Items.Add(new ComboBoxItem { Content = "TinyFish（免Key，自用）", Tag = "tinyfish" });
            _webSearchProviderBox.SelectionChanged += (s, e) =>
            {
                if (_suppressWebSearchSelection) return; // 程序化恢复期间不写回 VM（见字段注释）
                var tag = (_webSearchProviderBox.SelectedItem as ComboBoxItem)?.Tag as string;
                if (!string.IsNullOrEmpty(tag) && tag != _vm.WebSearchProvider) _vm.WebSearchProvider = tag;
                UpdateWebSearchUi();
            };
            SelectWebSearchProvider(_vm.WebSearchProvider);
            providerRow.SetRightContent(_webSearchProviderBox);

            _webSearchKeyRow = new FluentRow { LabelText = "API 密钥", Height = StandardRowHeight, ShowSeparator = true };
            _webSearchKeyBox = new PasswordBox { MinWidth = 220, Height = 30, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center };
            _webSearchKeyBox.Password = _vm.WebSearchApiKey;
            _webSearchKeyBox.PasswordChanged += (s, e) => _vm.WebSearchApiKey = _webSearchKeyBox.Password;
            _webSearchKeyRow.SetRightContent(_webSearchKeyBox);

            _webSearchEngineRow = new FluentRow { LabelText = "智谱搜索引擎", Height = StandardRowHeight, ShowSeparator = true };
            _webSearchEngineBox = new ComboBox
            {
                MinWidth = 190, Height = 30, FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _webSearchEngineBox.Items.Add(new ComboBoxItem { Content = "标准（¥0.01/次）", Tag = "search_std" });
            _webSearchEngineBox.Items.Add(new ComboBoxItem { Content = "高级（¥0.03/次）", Tag = "search_pro" });
            _webSearchEngineBox.SelectionChanged += (s, e) =>
            {
                var tag = (_webSearchEngineBox.SelectedItem as ComboBoxItem)?.Tag as string;
                if (!string.IsNullOrEmpty(tag) && tag != _vm.WebSearchEngine) _vm.WebSearchEngine = tag;
            };
            SelectWebSearchEngine(_vm.WebSearchEngine);
            _webSearchEngineRow.SetRightContent(_webSearchEngineBox);

            // 网页抓取方式（2026-10-07 Jina 双层路径，v3 定稿）：默认 auto=智能抓取，direct 为隐私逃生舱。
            var webFetchModeRow = new FluentRow { LabelText = "网页抓取方式", Height = StandardRowHeight, ShowSeparator = true };
            _webFetchModeBox = new ComboBox
            {
                MinWidth = 190, Height = 30, FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _webFetchModeBox.Items.Add(new ComboBoxItem { Content = "智能抓取（默认，Jina 转 Markdown，失败自动直连）", Tag = "auto" });
            _webFetchModeBox.Items.Add(new ComboBoxItem { Content = "仅本机直连（不经第三方）", Tag = "direct" });
            _webFetchModeBox.SelectionChanged += (s, e) =>
            {
                var tag = (_webFetchModeBox.SelectedItem as ComboBoxItem)?.Tag as string;
                if (!string.IsNullOrEmpty(tag) && tag != _vm.WebFetchMode) _vm.WebFetchMode = tag;
                UpdateWebSearchUi();
            };
            SelectWebFetchMode(_vm.WebFetchMode);
            webFetchModeRow.SetRightContent(_webFetchModeBox);

            _webFetchKeyRow = new FluentRow { LabelText = "抓取 API 密钥", Height = StandardRowHeight, ShowSeparator = false };
            _webFetchKeyBox = new PasswordBox { MinWidth = 220, Height = 30, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center };
            _webFetchKeyBox.Password = _vm.WebFetchApiKey;
            _webFetchKeyBox.PasswordChanged += (s, e) => _vm.WebFetchApiKey = _webFetchKeyBox.Password;
            _webFetchKeyRow.SetRightContent(_webFetchKeyBox);

            stack.Children.Add(MakeGroupCard(webSwitchRow, providerRow, _webSearchKeyRow, _webSearchEngineRow,
                webFetchModeRow, _webFetchKeyRow));
            UpdateWebSearchUi();
            stack.Children.Add(new TextBlock
            {
                Text = "说明：联网搜索由插件本地执行，任何模型可用。「自动轮换」在免 Key 免费引擎池（mcp.exa.ai / search.parallel.ai / api.tavily.com / mcp.firecrawl.dev，均为官方免费档、不保证可用）间顺序轮换，单家限流自动切换下一家；查询会发送至池内多家海外搜索服务——AI 已被明确禁止在搜索词中携带工作簿敏感数据；已保存的 Tavily Key 在自动轮换命中 Tavily 时也会使用。「搜索引擎」仅作用于 web_search；「网页抓取方式」仅作用于 web_fetch：默认智能抓取——URL 经境外服务 r.jina.ai 中转换取 Markdown 正文（失败自动回落直连；免 Key 每分钟 20 次，填密钥可提额）；注重隐私可切「仅本机直连」（URL 仅发往目标主机）。",
                FontSize = 11.5, Foreground = TextTertiary, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 2, 8, 8)
            });

            stack.Children.Add(MakeGroupLabel(Lang.T("settings.advanced.dataLimits")));
            var limitRow0 = MakeStepperRow(Lang.T("settings.advanced.maxIterations"),
                1, 200, _vm.MaxToolIterations, 1, "{0}",
                v => _vm.MaxToolIterations = v,
                separator: true);
            var limitRow1 = MakeInfoRow(Lang.T("settings.advanced.maxToolResult"), $"{_vm.MaxToolResultKB} KB", true);
            var limitRow2 = MakeInfoRow(Lang.T("settings.advanced.maxReadRows"), _vm.MaxReadRows.ToString(), true);
            var limitRow3 = MakeInfoRow(Lang.T("settings.advanced.toolTimeout"), $"{_vm.ToolTimeout}s", false);
            stack.Children.Add(MakeGroupCard(limitRow0, limitRow1, limitRow2, limitRow3));

            return sv;
        }

        // ── 联网搜索（高级页）：服务商相关行可见性就地刷新 ──

        /// <summary>按后端标识选中搜索引擎下拉项，未命中回退 Bing。</summary>
        private void SelectWebSearchProvider(string provider)
        {
            if (string.IsNullOrWhiteSpace(provider)) provider = "auto";
            _suppressWebSearchSelection = true;
            try
            {
                for (int i = 0; i < _webSearchProviderBox.Items.Count; i++)
                {
                    if (_webSearchProviderBox.Items[i] is ComboBoxItem ci && (ci.Tag as string) == provider)
                    { _webSearchProviderBox.SelectedIndex = i; return; }
                }
                _webSearchProviderBox.SelectedIndex = 0; // 未命中回退首项 auto，suppress 防静默改写 VM
            }
            finally { _suppressWebSearchSelection = false; }
        }

        /// <summary>按引擎标识选中智谱引擎下拉项，未命中回退标准版。</summary>
        private void SelectWebSearchEngine(string engine)
        {
            if (string.IsNullOrWhiteSpace(engine)) engine = "search_std";
            for (int i = 0; i < _webSearchEngineBox.Items.Count; i++)
            {
                if (_webSearchEngineBox.Items[i] is ComboBoxItem ci && (ci.Tag as string) == engine)
                { _webSearchEngineBox.SelectedIndex = i; return; }
            }
            _webSearchEngineBox.SelectedIndex = 0;
        }

        /// <summary>按模式标识选中网页抓取方式下拉项，未命中回退智能抓取（与默认同向）。</summary>
        private void SelectWebFetchMode(string mode)
        {
            if (string.IsNullOrWhiteSpace(mode)) mode = "auto";
            for (int i = 0; i < _webFetchModeBox.Items.Count; i++)
            {
                if (_webFetchModeBox.Items[i] is ComboBoxItem ci && (ci.Tag as string) == mode)
                { _webFetchModeBox.SelectedIndex = i; return; }
            }
            _webFetchModeBox.SelectedIndex = 0;
        }

        /// <summary>API 密钥行仅智谱/Tavily 显示；智谱引擎行仅智谱显示。Bing 免Key两项皆藏。
        /// 抓取密钥行仅智能抓取（auto）模式显示——direct 不经第三方无需 Key。</summary>
        private void UpdateWebSearchUi()
        {
            if (_webSearchProviderBox == null) return; // 高级页尚未构建
            var tag = (_webSearchProviderBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
            if (_webSearchKeyRow != null)
                _webSearchKeyRow.Visibility = (tag == "zhipu" || tag == "tavily") ? Visibility.Visible : Visibility.Collapsed;
            if (_webSearchEngineRow != null)
                _webSearchEngineRow.Visibility = tag == "zhipu" ? Visibility.Visible : Visibility.Collapsed;
            var mode = (_webFetchModeBox?.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
            if (_webFetchKeyRow != null)
                _webFetchKeyRow.Visibility = mode == "auto" ? Visibility.Visible : Visibility.Collapsed;
        }


        private FluentRow MakeInfoRow(string label, string value, bool separator)
        {
            var row = new FluentRow { LabelText = label, Height = StandardRowHeight, ShowSeparator = separator };
            row.SetRightContent(new TextBlock { Text = value, FontFamily = new FontFamily("Consolas"), FontSize = 12, Foreground = TextSecondary, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        // 可编辑数值行：复用 BuildStepperSlider（− / 滑块 / + / 数值标签），样式与 UiScale/间距等一致。
        private FluentRow MakeStepperRow(string label, int min, int max, int current, int step,
            string format, Action<int> onChange, Func<double, string> formatter = null, bool separator = true)
        {
            var row = new FluentRow { LabelText = label, Height = StandardRowHeight, ShowSeparator = separator };
            row.SetRightContent(BuildStepperSlider(min, max, current, step, format, v => onChange((int)v), formatter));
            return row;
        }

        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?
        //  妯″瀷椤?
        // 鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺愨晲鈺?

        // ── 模型页：供应商中心两栏（ZCode 供应商中心 2026-10-12 方案 P2）──
        // 左栏=供应商列表（固定 230px，ProviderRailBg+hairline，与窗口级导航分层）；
        // 右栏=P2 过渡期暂留旧模型卡片列表（方案 R8：P3a 起替换为供应商详情）。
        private string _selectedProviderId;
        private readonly List<Border> _providerRailRows = new List<Border>();
        private StackPanel _providerRailStack;
        private ModelEditView _modelDetail;   // 右栏内嵌详情（P3a 原样挂载）
        private string _lastDrivenCarrierKey; // 最近驱动详情的承载键（P4 重驱动守卫）

        private UIElement BuildModelsPage()
        {
            var outer = new Grid();
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var rail = BuildProviderRail();
            Grid.SetColumn(rail, 0);
            outer.Children.Add(rail);

            // ── 右栏：内嵌 ModelEditView（P3a「原样挂载」，方案 R3 缓解：卡片/Suggest/保存流
            //    零迁移复用；P3b 起就地做 ZCode 行样式与即时生效改造）──
            var detailHost = new Grid();
            Grid.SetColumn(detailHost, 1);
            _modelDetail = new ModelEditView(_vm, embedded: true);
            detailHost.Children.Add(_modelDetail);
            // 初始选中：栏已定默认行（激活模型所在组），驱动详情加载承载条目
            var initialRow = _vm.Providers.FirstOrDefault(p => p.Id == _selectedProviderId)
                ?? _vm.Providers.FirstOrDefault();
            if (initialRow != null)
            {
                _lastDrivenCarrierKey = initialRow.CarrierKey;
                _modelDetail.SelectModelNode(initialRow.CarrierKey);
            }
            // 栏随模型数据联动（内嵌视图保存/删除 → SaveAndReload → CollectionChanged → 栏重建）。
            // Unloaded 解绑：RefreshModelsPage 会整页重建，防止共享 _vm 上 handler 叠加。
            _vm.Models.CollectionChanged += OnModelsChangedRefreshRail;
            outer.Unloaded += (s, e) => _vm.Models.CollectionChanged -= OnModelsChangedRefreshRail;
            outer.Children.Add(detailHost);
            return outer;
        }

        private void OnModelsChangedRefreshRail(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            // 栏选中先重解析：行 Id 失效（改名换组/合并/删除）时跟随最近编辑的承载条目
            // 找到新行——否则跳回默认行，正在编辑的表单会被 LoadModel 抢走
            var row = _vm.Providers.FirstOrDefault(p => p.Id == _selectedProviderId)
                ?? _vm.Providers.FirstOrDefault(p => p.Entries.Any(en => en.Key == _lastDrivenCarrierKey));
            if (row != null) _selectedProviderId = row.Id;
            // SaveAndReload 会清空再重灌 Models（Reset 事件），栏重建为幂等操作
            RenderProviderRail();
            // 重驱动守卫：承载键没变就不重载表单（即时生效写回触发的 Reload 会清换全部行实例，
            // 若无条件重驱动，LoadModel 会把用户正在输入的框程序化覆写、抢走光标）
            if (row != null && _modelDetail != null && !string.Equals(row.CarrierKey, _lastDrivenCarrierKey, StringComparison.Ordinal))
            {
                _lastDrivenCarrierKey = row.CarrierKey;
                _modelDetail.SelectModelNode(row.CarrierKey);
            }
        }

        /// <summary>左栏供应商列表：分组标题（预设组平铺 + 「自定义供应商」节）+ 供应商行 + 添加行。
        /// 视觉语法与窗口级导航分层（方案 §一）：栏底 ProviderRailBg+右缘 hairline、行高 30、
        /// 选中=灰底圆角卡+1px 边框+粗体（窗口导航是药丸不加粗——两套语法不混淆）。</summary>
        private UIElement BuildProviderRail()
        {
            _providerRailStack = new StackPanel { Margin = new Thickness(0, 10, 0, 8) };
            RenderProviderRail();
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _providerRailStack
            };
            ApplySubtleScrollBarStyle(scroll);
            return new Border
            {
                Background = SettingsTheme.ProviderRailBg,
                BorderBrush = SettingsTheme.ProviderRailHairline,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = scroll
            };
        }

        private void RenderProviderRail()
        {
            if (_providerRailStack == null) return;
            _providerRailStack.Children.Clear();
            _providerRailRows.Clear();

            if (_vm.Providers.Count == 0)
            {
                // 空态（D9）：首启无任何条目（ApplyDefaults 刻意留空）——只引导添加。
                _providerRailStack.Children.Add(new TextBlock
                {
                    Text = Lang.T("settings.noModels"),
                    FontSize = 11.5,
                    Foreground = TextTertiary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12, 10, 12, 0)
                });
                _providerRailStack.Children.Add(BuildAddProviderRow());
                return;
            }

            // 默认选中：激活模型所在供应商行；无激活取首行。字段已有值（RefreshModelsPage 重建）时优先保持。
            if (_selectedProviderId == null || _vm.Providers.All(p => p.Id != _selectedProviderId))
                _selectedProviderId = (_vm.Providers.FirstOrDefault(p => p.IsActiveProvider) ?? _vm.Providers[0]).Id;

            bool customHeaderAdded = false;
            foreach (var p in _vm.Providers)
            {
                if (p.IsCustom && !customHeaderAdded)
                {
                    customHeaderAdded = true;
                    _providerRailStack.Children.Add(new TextBlock
                    {
                        Text = Lang.T("modelEdit.group.custom") == "modelEdit.group.custom" ? "自定义供应商" : Lang.T("modelEdit.group.custom"),
                        FontSize = 11,
                        Foreground = TextTertiary,
                        Margin = new Thickness(14, 10, 12, 3)
                    });
                }
                _providerRailStack.Children.Add(BuildProviderRowControl(p));
            }
            _providerRailStack.Children.Add(BuildAddProviderRow());
            ApplyProviderRailSelection();   // 初始选中态（默认行）样式
        }

        /// <summary>供应商行：图标块（显示名首字符）+ 名称 + 状态点（P2 恒灰=未检测，P5 接真实检测）。
        /// 点行=选中（P3a 起右栏重建详情）。</summary>
        private Border BuildProviderRowControl(ProviderRow p)
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(6),
                Height = 30,
                Margin = new Thickness(8, 1, 8, 1),
                Padding = new Thickness(8, 0, 8, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Tag = p.Id
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });    // 图标块
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 名称
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });    // 状态点

            var iconChar = string.IsNullOrEmpty(p.DisplayName) ? "◆" : p.DisplayName.Substring(0, 1).ToUpperInvariant();
            var icon = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(5),
                Background = SettingsTheme.InputBg,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = iconChar,
                    FontSize = 10,
                    Foreground = TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(icon, 0);
            var name = new TextBlock
            {
                Text = p.DisplayName,
                FontSize = 12.5,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(8, 0, 6, 0)
            };
            Grid.SetColumn(name, 1);
            // 状态点：P2 恒灰（未检测）——D5 定稿手动检测为主，不做懒探测，灰点不是故障信号。
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = SettingsTheme.TextTertiary,
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dot, 2);
            g.Children.Add(icon);
            g.Children.Add(name);
            g.Children.Add(dot);
            row.Child = g;

            row.MouseLeftButtonUp += (s, e) => SelectProvider(p.Id);
            row.MouseEnter += (s, e) => { if (_selectedProviderId != p.Id) row.Background = SettingsTheme.HoverOverlayStrong; };
            row.MouseLeave += (s, e) => { if (_selectedProviderId != p.Id) row.Background = Brushes.Transparent; };
            _providerRailRows.Add(row);
            return row;
        }

        /// <summary>「＋ 添加供应商」行（D9）：P2 过渡期走现存添加弹窗；P3b 起改左栏就地草稿行+详情命名。</summary>
        private UIElement BuildAddProviderRow()
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(6),
                Height = 28,
                Margin = new Thickness(8, 4, 8, 2),
                Padding = new Thickness(9, 0, 8, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var plus = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 4,0 V 8 M 0,4 H 8"),
                Stroke = TextTertiary,
                StrokeThickness = 1.2,
                VerticalAlignment = VerticalAlignment.Center
            };
            plus.Margin = new Thickness(0, 0, 8, 0);
            sp.Children.Add(plus);
            sp.Children.Add(new TextBlock
            {
                Text = "添加供应商",
                FontSize = 12,
                Foreground = TextTertiary,
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Child = sp;
            row.MouseEnter += (s, e) => row.Background = SettingsTheme.HoverOverlayStrong;
            row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (s, e) => AddProviderInline();
            return row;
        }

        /// <summary>就地添加供应商（2026-10-12 用户定稿：不弹窗）：右栏直接进入草稿表单——
        /// 创建默认启用的草稿条目 → 选中其栏行 → 驱动详情加载并聚焦供应商命名框；
        /// 后续命名/URL/Key/模型行全部走既有即时生效，填完即完成（无需再拨启用开关）。</summary>
        private void AddProviderInline()
        {
            try
            {
                var key = _vm.CreateDraftProvider();
                var row = _vm.Providers.FirstOrDefault(p => p.Entries.Any(e => e.Key == key));
                if (row != null) _selectedProviderId = row.Id;
                RenderProviderRail();
                if (row != null && _modelDetail != null)
                {
                    _lastDrivenCarrierKey = row.CarrierKey;
                    _modelDetail.SelectModelNode(row.CarrierKey);
                    _modelDetail.FocusProviderBox();
                }
            }
            catch (Exception ex)
            {
                try { WinAgent.Core.Services.AppLogger.Error("[SettingsView] 就地添加供应商失败: " + ex.Message); } catch { }
            }
        }

        /// <summary>选中供应商行：刷新行样式（选中=NavSelectedBg 灰底圆角+1px 边框+粗体），
        /// 并驱动右栏内嵌详情加载该供应商的承载条目（P3a）。</summary>
        private void SelectProvider(string rowId)
        {
            _selectedProviderId = rowId;
            ApplyProviderRailSelection();
            var row = _vm.Providers.FirstOrDefault(p => string.Equals(p.Id, rowId, StringComparison.OrdinalIgnoreCase));
            if (row != null && _modelDetail != null)
            {
                _lastDrivenCarrierKey = row.CarrierKey;
                _modelDetail.SelectModelNode(row.CarrierKey);
            }
        }

        private void ApplyProviderRailSelection()
        {
            foreach (var r in _providerRailRows)
            {
                bool sel = string.Equals((string)r.Tag, _selectedProviderId, StringComparison.OrdinalIgnoreCase);
                r.Background = sel ? SettingsTheme.NavSelectedBg : Brushes.Transparent;
                r.BorderBrush = sel ? SettingsTheme.InputBorder : Brushes.Transparent;
                if (r.Child is Grid g && g.Children.Count == 3 && g.Children[1] is TextBlock lbl)
                    lbl.FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void RenderModelCards(StackPanel stack)
        {
            stack.Children.Clear();
            if (_vm.Models.Count == 0)
            {
                stack.Children.Add(new TextBlock { Text = Lang.T("settings.noModels"), FontSize = 13, Foreground = TextTertiary, Margin = new Thickness(0, 24, 0, 0) });
                return;
            }
            // 各模型各自独立卡片
            foreach (var row in _vm.Models) stack.Children.Add(BuildModelCard(row));
        }

        private UIElement BuildModelCard(ModelRow row)
        {
            // 模型卡片：独立卡片底圆角卡片，hover 时显浅灰背景
            var card = new Border
            {
                Background = SettingsTheme.CardBg,
                CornerRadius = new CornerRadius(12),
                BorderBrush = SettingsTheme.CardBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var hoverBg = SettingsTheme.HoverOverlay;
            var normalBg = SettingsTheme.CardBg;

            var headGrid = new Grid { Margin = new Thickness(18, 14, 16, 14) };
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 名称
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // 按钮组

            // 标题：供应商名（对齐 ZCode/OpenCode 的 provider→models 组织，供应商是一级实体）
            var providerLabel = ModelGrouping.Label(ModelGrouping.GroupKey(row.Model));
            var name = new TextBlock
            {
                Text = providerLabel,
                FontSize = 13.5,
                FontWeight = FontWeights.Normal,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            // 副行：模型 ID（同一供应商下可区分具体模型）
            var modelIdLine = new TextBlock
            {
                Text = row.Name,
                FontSize = 11.5,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 3, 0, 0)
            };
            var titleStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            titleStack.Children.Add(name);
            titleStack.Children.Add(modelIdLine);
            headGrid.Children.Add(titleStack);

            // 按钮组顺序：编辑 → 移除 → 激活 → 启用。
            // 用 Opacity 控制显隐（非 Visibility.Collapsed），避免 hover 时高度跳动
            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                Opacity = 0
            };

            // 编辑
            btnRow.Children.Add(MakeGhostBtn(Lang.T("settings.edit"), () => ShowEditModelDialog(row)));

            // 移除：已激活时禁用（红色文字）。
            var delBtn = MakeGhostBtn(Lang.T("settings.remove"), () => ConfirmDeleteModel(row), !row.IsActive);
            if (delBtn.IsEnabled) delBtn.Foreground = SettingsTheme.DangerRed;
            delBtn.Margin = new Thickness(6, 0, 0, 0);
            btnRow.Children.Add(delBtn);

            // 激活：已激活时显示“已激活”并禁用。
            var actBtn = MakeGhostBtn(row.IsActive ? Lang.T("settings.active") : Lang.T("settings.activate"), () => { _vm.ActivateModel(row.Key); RefreshModelsPage(); }, !row.IsActive);
            actBtn.Margin = new Thickness(6, 0, 0, 0);
            btnRow.Children.Add(actBtn);

            // 启用/禁用：点击切换，文字随当前状态显示。
            var enBtn = MakeGhostBtn(row.StatusText, () => { row.ToggleEnabled(); RefreshModelsPage(); });
            enBtn.Foreground = row.StatusPositive ? SuccessGreen : TextSecondary;
            enBtn.Margin = new Thickness(6, 0, 0, 0);
            btnRow.Children.Add(enBtn);

            Grid.SetColumn(btnRow, 1);
            headGrid.Children.Add(btnRow);

            card.Child = headGrid;
            card.MouseEnter += (s, e) =>
            {
                card.Background = hoverBg;
                btnRow.Opacity = 1;
            };
            card.MouseLeave += (s, e) =>
            {
                card.Background = normalBg;
                btnRow.Opacity = 0;
            };
            return card;
        }

        private Button MakeGhostBtn(string text, Action onClick) => MakeGhostBtn(text, onClick, true);

        private Button MakeGhostBtn(string text, Action onClick, bool enabled)
        {
            var btn = new Button
            {
                Content = text, Height = 28, MinWidth = 64, Padding = new Thickness(14, 0, 14, 0),
                Background = SettingsTheme.GhostBtnBg,
                Foreground = enabled ? TextPrimary : SettingsTheme.TextTertiary,
                BorderBrush = enabled ? SettingsTheme.InputBorder : SettingsTheme.DividerSoft,
                BorderThickness = new Thickness(1),
                FontSize = 12.5, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = enabled
            };
            ApplyRoundedButtonChrome(btn, new CornerRadius(7));
            if (enabled) btn.Click += (s, e) => onClick();
            return btn;
        }

        private static void ApplyRoundedButtonChrome(Button button, CornerRadius cornerRadius)
        {
            button.FocusVisualStyle = null;

            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Control.Background))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding(nameof(Control.BorderBrush))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding(nameof(Control.BorderThickness))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetValue(Border.CornerRadiusProperty, cornerRadius);

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetBinding(MarginProperty, new System.Windows.Data.Binding(nameof(Control.Padding))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.AppendChild(presenter);

            button.Template = new ControlTemplate(typeof(ButtonBase))
            {
                VisualTree = border
            };
        }

        private static void ApplySubtleScrollBarStyle(ScrollViewer viewer)
        {
            // 历史会话同款滚动条（2026-10-12 用户定稿）：样式统一收口 SettingsTheme——
            // 旧版只设了 Thumb 样式、ScrollBar 本体走系统默认模板（上下箭头+轨道）
            SettingsTheme.ApplyHistoryScrollBarStyle(viewer);
        }

        private void RefreshModelsPage()
        {
            // 模型增删改/激活/启用后必须重建模型卡片。置 null 使下次 NavigateTo 强制重建，
            // 否则页面缓存命中会停在首次构建的快照，列表不刷新。
            _pageCache[1] = null;
            if (_activeNav == 1) NavigateTo(1);
        }

        /// <summary>转发给 ViewModel：窗口关闭前强制把待写落盘（防抖防丢数据）。</summary>
        public void FlushPendingSave() => _vm.FlushPendingSave();

        // 鈹€鈹€ 妯″瀷 CRUD 瀵硅瘽妗嗭紙WinForms ModelEditDialog锛?鈹€鈹€

        private void ShowAddModelDialog()
        {
            // 保存/删除已在窗内通过 vm 完成并写盘；返回 dirty 时刷新设置页模型列表
            if (ModelEditDialogWpf.Show(GetOwnerForm(), _vm, null))
                RefreshModelsPage();
        }

        private void ShowEditModelDialog(ModelRow row)
        {
            if (ModelEditDialogWpf.Show(GetOwnerForm(), _vm, row.Key))
                RefreshModelsPage();
        }

        private void ConfirmDeleteModel(ModelRow row)
        {
            if (System.Windows.Forms.MessageBox.Show(
                Lang.T("settings.deleteConfirm", row.Name), Lang.T("settings.confirm"),
                System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question) == System.Windows.Forms.DialogResult.Yes)
            {
                _vm.DeleteModel(row.Key);
                RefreshModelsPage();
            }
        }

        private System.Windows.Forms.IWin32Window GetOwnerForm()
        {
            var hwndSource = System.Windows.PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
            return hwndSource != null ? new Win32WindowWrapper(hwndSource.Handle) : null;
        }

        // ─────────────────────────────────────────────────────────────────────────────
        //  插件页（Phase 1 蓝图 §10 步骤 5：最小管理闭环——已安装列表/启用确认/禁用提示）
        //  启用确认是行内展开面板（确认页）：逐条列出凭据声明 + 固定披露句（Phase 2 §4.2 文案前移）。
        // ─────────────────────────────────────────────────────────────────────────────

        private Border _pluginsGroupHost;

        private UIElement BuildPluginsPage()
        {
            var sv = MakeScrollPage(out var stack);

            // 内置能力组（2026-11-06 系统维护插件化）：与外装插件同页呈现——右栏「插件」页签
            // 的同款开关（同一状态源 BuiltinPluginCatalog，双端经 StateChanged 互相同步）。
            stack.Children.Add(MakeGroupLabel(Lang.T("sidepane.plugins.builtinSection")));
            stack.Children.Add(BuildBuiltinPluginsCard());

            stack.Children.Add(MakeGroupLabel(Lang.T("settings.plugins.installed")));
            _pluginsGroupHost = new Border();
            RebuildPluginsGroup();
            stack.Children.Add(_pluginsGroupHost);

            stack.Children.Add(MakeGroupLabel(Lang.T("settings.plugins.usage")));
            stack.Children.Add(MakePluginsInfoCard());

            return sv;
        }

        /// <summary>关于页（2026-12-14 用户需求）：项目简介、版本、作者与项目地址。</summary>
        private UIElement BuildAboutPage()
        {
            var sv = MakeScrollPage(out var stack);

            // 产品名片：名称 + 一句话简介
            var hero = new FluentGroupCard { Padding = new Thickness(18, 16, 18, 16) };
            var heroPanel = new StackPanel();
            heroPanel.Children.Add(new TextBlock
            {
                Text = "WinAgent",
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
            });
            heroPanel.Children.Add(new TextBlock
            {
                Text = Lang.T("settings.about.description"),
                FontSize = 12.5,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
                Margin = new Thickness(0, 6, 0, 0),
            });
            hero.Child = heroPanel;
            stack.Children.Add(hero);

            // 版本 / 作者 / 项目地址
            var versionRow = new FluentRow
            {
                LabelText = Lang.T("settings.about.version"),
                Height = StandardRowHeight,
            };
            versionRow.SetRightContent(new TextBlock
            {
                Text = GetAppVersion(),
                FontSize = 12,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var authorRow = new FluentRow
            {
                LabelText = Lang.T("settings.about.author"),
                Height = StandardRowHeight,
            };
            authorRow.SetRightContent(new TextBlock
            {
                Text = "cloudmusing",
                FontSize = 12,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var urlRow = new FluentRow
            {
                LabelText = Lang.T("settings.about.projectUrl"),
                Height = StandardRowHeight,
            };
            const string projectUrl = "https://github.com/cloudmusing/WinAgent";
            var link = new TextBlock
            {
                Text = projectUrl,
                FontSize = 12,
                Foreground = SelectedAccent,
                TextDecorations = TextDecorations.Underline,
                Cursor = Cursors.Hand,
                ToolTip = projectUrl,
                VerticalAlignment = VerticalAlignment.Center,
            };
            link.MouseLeftButtonUp += (s, e) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = projectUrl,
                        UseShellExecute = true,
                    });
                }
                catch { /* 无默认浏览器时静默失败，地址仍可见可手动复制 */ }
            };
            urlRow.SetRightContent(link);

            // 配置路径（原高级页「关于」组：独立关于页后归并到此，避免两处「关于」）
            var configRow = new FluentRow
            {
                LabelText = Lang.T("settings.advanced.configPath"),
                Height = StandardRowHeight,
            };
            configRow.SetRightContent(new TextBlock
            {
                Text = _vm.ConfigPath,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Foreground = TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });

            stack.Children.Add(MakeGroupCard(versionRow, authorRow, urlRow, configRow));
            return sv;
        }

        /// <summary>关于页展示的程序版本：优先 AssemblyInformationalVersion（v1.0），
        /// 缺失时回落 AssemblyVersion。</summary>
        private static string GetAppVersion()
        {
            try
            {
                var asm = typeof(SettingsView).Assembly;
                var info = (System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                    asm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
                if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion))
                    return info.InformationalVersion.Trim();
                var v = asm.GetName().Version;
                return v == null ? "" : v.ToString();
            }
            catch { return ""; }
        }

        /// <summary>内置能力组卡（os-maintenance 等）：名称+说明+FluentSwitch 开关。
        /// 开关拨动走 BuiltinPluginCatalog.SetEnabled（落 config.json；下一轮 LLM 请求即
        /// 生效——工具表/提示词/技能列表按启停装配）；右栏页签经 StateChanged 同步刷新。</summary>
        private UIElement BuildBuiltinPluginsCard()
        {
            var card = new FluentGroupCard
            {
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(14, 10, 14, 12),
            };
            var panel = new StackPanel();
            foreach (var d in Core.Plugins.BuiltinPluginCatalog.All)
            {
                var header = new StackPanel { Orientation = Orientation.Horizontal };
                header.Children.Add(new TextBlock
                {
                    Text = Lang.T(d.NameKey),
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var badge = new TextBlock
                {
                    Text = Core.Plugins.BuiltinPluginCatalog.IsEnabled(d)
                        ? Lang.T("settings.plugins.st.enabled")
                        : Lang.T("settings.plugins.st.installed"),
                    FontSize = 11,
                    Foreground = TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                };
                header.Children.Add(badge);
                var sw = new FluentSwitch
                {
                    IsChecked = Core.Plugins.BuiltinPluginCatalog.IsEnabled(d),
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                // 先赋初值再挂事件（WPF 程序化赋 IsChecked 也走 Checked/Unchecked——防构造期误触发）
                var group = d;
                sw.Checked += (s, e) => Core.Plugins.BuiltinPluginCatalog.SetEnabled(group, true);
                sw.Unchecked += (s, e) => Core.Plugins.BuiltinPluginCatalog.SetEnabled(group, false);
                var headerRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0), LastChildFill = true };
                DockPanel.SetDock(sw, Dock.Right);
                headerRow.Children.Add(sw);
                headerRow.Children.Add(header);
                panel.Children.Add(headerRow);
                panel.Children.Add(new TextBlock
                {
                    Text = Lang.T(d.DescriptionKey),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = TextSecondary,
                    Margin = new Thickness(0, 4, 0, 8),
                });
            }
            card.Child = panel;
            return card;
        }

        private void RefreshPluginsPage()
        {
            _pageCache[5] = null;
            if (_activeNav == 5) NavigateTo(5);
        }

        /// <summary>外部（右栏插件页签/自动禁用）启停插件 → 刷新本页插件区（可能后台线程，
        /// marshal 回 UI；仅窗在树上（IsLoaded）时重建）。Unloaded 时退订——静态事件 × 实例订阅
        /// 会钉住已关窗的整棵 UI 树（语言/外观切换的 Retry 重开流也会走 Unloaded，新实例自会重订）。</summary>
        private void OnPluginStateChangedExternal(string pluginId)
        {
            var d = Dispatcher;
            if (d == null || !IsLoaded) return;
            if (d.CheckAccess()) { if (IsLoaded) RefreshPluginsPage(); return; }
            d.BeginInvoke(new Action(() => { if (IsLoaded) RefreshPluginsPage(); }));
        }

        /// <summary>重新扫描并重建插件列表（每次进页/操作后刷新）。</summary>
        private void RebuildPluginsGroup()
        {
            var loader = Core.Plugins.PluginLoader.EnsureInstanceLoaded();
            loader.LoadAll(); // 幂等：已在链上的复用句柄，不重复 Initialize
            var plugins = loader.Installed;

            var panel = new StackPanel();
            if (plugins.Count == 0)
            {
                var emptyRow = new FluentRow
                {
                    LabelText = Lang.T("settings.plugins.empty"),
                    Height = StandardRowHeight,
                    ShowSeparator = false,
                };
                emptyRow.SetRightContent(new TextBlock
                {
                    Text = Lang.T("settings.plugins.emptyHint"),
                    FontSize = 12,
                    Foreground = TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                panel.Children.Add(MakeGroupCard(emptyRow));
            }
            else
            {
                var cards = new List<UIElement>();
                foreach (var p in plugins)
                    cards.Add(BuildPluginCard(p));
                foreach (var c in cards) panel.Children.Add(c);
            }
            _pluginsGroupHost.Child = panel;
        }

        private UIElement BuildPluginCard(Core.Plugins.InstalledPluginInfo p)
        {
            var card = new FluentGroupCard
            {
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(14, 10, 14, 12),
            };
            var panel = new StackPanel();

            // 标题行：名称 + 版本/作者 + 状态徽标
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock
            {
                Text = p.Manifest?.Name ?? p.Id,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            });
            header.Children.Add(new TextBlock
            {
                Text = "  " + p.Id + " · v" + (p.Manifest?.Version ?? "?") +
                       (string.IsNullOrEmpty(p.Manifest?.Author) ? "" : " · " + p.Manifest.Author),
                FontSize = 12,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var badge = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = SettingsTheme.NavSelectedBg,
                Child = new TextBlock
                {
                    Text = PluginStatusText(p),
                    FontSize = 11,
                    Foreground = TextPrimary,
                },
            };
            header.Children.Add(badge);
            panel.Children.Add(header);

            if (p.Status == Core.Plugins.PluginLoadStatus.Rejected && !string.IsNullOrEmpty(p.Issue))
                panel.Children.Add(new TextBlock
                {
                    Text = Lang.T("settings.plugins.rejected") + "：" + p.Issue,
                    FontSize = 12,
                    Foreground = TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0),
                });

            var stateRecord = Program.Config?.Agent?.Plugins != null && Program.Config.Agent.Plugins.TryGetValue(p.Id, out var rec)
                ? rec : null;
            if (!string.IsNullOrEmpty(stateRecord?.DisabledReason))
                panel.Children.Add(new TextBlock
                {
                    Text = Lang.T("settings.plugins.disabledReason") + "：" + stateRecord.DisabledReason,
                    FontSize = 12,
                    Foreground = TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0),
                });

            if (!string.IsNullOrEmpty(p.Manifest?.Description))
                panel.Children.Add(new TextBlock
                {
                    Text = p.Manifest.Description,
                    FontSize = 12,
                    Foreground = TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0),
                });

            // 调用方式（2026-10-07 用户反馈：不写明 provider 名，用户不知道怎么触发本插件）——
            // 从 manifest.ProviderHints 派生（含 . 或 / 的按"接口地址含"展示，其余按供应商名）
            {
                var invokeHint = BuildInvokeHint(p);
                if (invokeHint != null)
                {
                    var hintBlock = new TextBlock
                    {
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 0),
                    };
                    hintBlock.Inlines.Add(new System.Windows.Documents.Run
                    {
                        Text = Lang.T("settings.plugins.invokeHint.label") + "  ",
                        Foreground = TextSecondary,
                    });
                    hintBlock.Inlines.Add(new System.Windows.Documents.Run
                    {
                        Text = invokeHint,
                        Foreground = TextPrimary,
                        FontWeight = FontWeights.Medium,
                    });
                    panel.Children.Add(hintBlock);
                }
            }

            // 夹具校验结果（Phase 3 §3.4：后台校验，失败=红字警告级不禁用）
            var validation = Core.Plugins.PluginValidation.Get(p.Id);
            if (validation.State == Core.Plugins.ValidationState.Passed
                || validation.State == Core.Plugins.ValidationState.Failed)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = (validation.State == Core.Plugins.ValidationState.Passed ? "✓ " : "✗ ")
                           + Lang.T("settings.plugins.fixtures") + ": " + validation.Summary,
                    FontSize = 11,
                    Foreground = validation.State == Core.Plugins.ValidationState.Passed
                        ? TextSecondary
                        : new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB4, 0x24, 0x24)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0),
                });
            }

            // 操作行 + 展开的确认区
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 8, 0, 0),
            };
            var confirmHost = new StackPanel { Margin = new Thickness(0, 0, 0, 0) };
            var isActive = p.Handle != null && p.Handle.IsActive;
            var stateEnabled = p.State == Core.Plugins.PluginStates.Enabled && isActive;

            if (p.Status != Core.Plugins.PluginLoadStatus.Rejected
                && p.State != Core.Plugins.PluginStates.Removed)
            {
                if (!stateEnabled)
                {
                    var enableBtn = new Button
                    {
                        Content = p.State == Core.Plugins.PluginStates.AutoDisabled
                            ? Lang.T("settings.plugins.reenable")
                            : Lang.T("settings.plugins.enable"),
                        Padding = new Thickness(12, 4, 12, 4),
                        Margin = new Thickness(0, 0, 8, 0),
                    };
                    enableBtn.Click += (s, e) => OnPluginEnableClicked(p, confirmHost);
                    actions.Children.Add(enableBtn);
                }
                if (p.State == Core.Plugins.PluginStates.Enabled || p.Handle != null)
                {
                    var disableBtn = new Button
                    {
                        Content = Lang.T("settings.plugins.disable"),
                        Padding = new Thickness(12, 4, 12, 4),
                        Margin = new Thickness(0, 0, 8, 0),
                    };
                    disableBtn.Click += (s, e) =>
                    {
                        Core.Plugins.PluginLoader.Instance.Disable(p.Id);
                        RefreshPluginsPage();
                    };
                    actions.Children.Add(disableBtn);
                }
                var uninstallBtn = new Button
                {
                    Content = Lang.T("settings.plugins.uninstall"),
                    Padding = new Thickness(12, 4, 12, 4),
                };
                uninstallBtn.Click += (s, e) =>
                {
                    // 卸载二次确认（Phase 2 §4.2）：禁用+标记 removed，目录留待重启清理序
                    if (System.Windows.Forms.MessageBox.Show(
                            Lang.T("settings.plugins.uninstallConfirm", p.Manifest?.Name ?? p.Id),
                            Lang.T("settings.plugins.title"),
                            System.Windows.Forms.MessageBoxButtons.YesNo,
                            System.Windows.Forms.MessageBoxIcon.Question)
                        == System.Windows.Forms.DialogResult.Yes)
                    {
                        Core.Plugins.PluginLoader.Instance.Uninstall(p.Id);
                        RefreshPluginsPage();
                    }
                };
                actions.Children.Add(uninstallBtn);
            }
            else if (p.State == Core.Plugins.PluginStates.Removed)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = Lang.T("settings.plugins.removedHint"),
                    FontSize = 11,
                    Foreground = TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0),
                });
            }
            panel.Children.Add(actions);
            panel.Children.Add(confirmHost);
            card.Child = panel;
            return card;
        }

        /// <summary>启用点击：凭据声明未变且已确认过 → 直接启用；否则展开确认页（逐条列声明 + 披露句）。</summary>
        private void OnPluginEnableClicked(Core.Plugins.InstalledPluginInfo p, StackPanel confirmHost)
        {
            var loader = Core.Plugins.PluginLoader.Instance;
            var currentHash = Core.Plugins.PluginLoader.ComputeCredsHash(p.Manifest?.CredentialFiles);
            var record = Program.Config?.Agent?.Plugins != null && Program.Config.Agent.Plugins.TryGetValue(p.Id, out var rec)
                ? rec : null;
            var alreadyConfirmed = record != null
                && string.Equals(record.ConfirmedCredsHash, currentHash, StringComparison.Ordinal);

            if (alreadyConfirmed)
            {
                if (loader.TryEnable(p.Id, out var err)) RefreshPluginsPage();
                else System.Windows.Forms.MessageBox.Show(
                    Lang.T("settings.plugins.enableFailed", err ?? "?"),
                    Lang.T("settings.plugins.title"), System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning);
                return;
            }

            // 确认页（行内展开）：权限声明逐条展示 + 固定披露句（Phase 2 §4.2 诚实文案前移）
            confirmHost.Children.Clear();
            var stateRecord2 = Program.Config?.Agent?.Plugins != null && Program.Config.Agent.Plugins.TryGetValue(p.Id, out var rec2)
                ? rec2 : null;
            var card = new FluentGroupCard
            {
                Margin = new Thickness(0, 8, 0, 4),
                Padding = new Thickness(12, 10, 12, 12),
                Background = SettingsTheme.NavSelectedBg,
            };
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = Lang.T("settings.plugins.confirmTitle", p.Manifest?.Name ?? p.Id),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(new TextBlock
            {
                Text = Lang.T("settings.plugins.confirmReads"),
                FontSize = 12,
                Foreground = TextPrimary,
                Margin = new Thickness(0, 8, 0, 2),
            });
            var creds = p.Manifest?.CredentialFiles;
            if (creds != null && creds.Count > 0)
            {
                foreach (var c in creds)
                    panel.Children.Add(new TextBlock
                    {
                        Text = "·  " + c,
                        FontSize = 12,
                        Foreground = TextPrimary,
                        FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                        Margin = new Thickness(8, 2, 0, 0),
                    });
            }
            else
                panel.Children.Add(new TextBlock
                {
                    Text = Lang.T("settings.plugins.confirmNoCreds"),
                    FontSize = 12,
                    Foreground = TextSecondary,
                    Margin = new Thickness(8, 2, 0, 0),
                });
            panel.Children.Add(new TextBlock
            {
                Text = Lang.T("settings.plugins.disclosure"),
                FontSize = 11,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            });

            // 启用后怎么用（确认页也提示一次——用户实测反馈：不知道 provider 名填什么）
            var enableHint = BuildInvokeHint(p);
            if (enableHint != null)
                panel.Children.Add(new TextBlock
                {
                    Text = Lang.T("settings.plugins.invokeHint.afterEnable") + enableHint,
                    FontSize = 12,
                    Foreground = TextPrimary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 6, 0, 0),
                });

            var btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 10, 0, 0),
            };
            var ok = new Button
            {
                Content = Lang.T("settings.plugins.confirmEnable"),
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(0, 0, 8, 0),
                FontWeight = FontWeights.SemiBold,
            };

            // 重启用升级警示（Phase 2 §4.2）：last fault 为 SecurityException → 醒目标注 + 3 秒延迟按钮防误点
            var securityEscalation = p.State == Core.Plugins.PluginStates.AutoDisabled
                && (stateRecord2?.DisabledReason ?? "").Contains("SecurityException");
            if (securityEscalation)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = Lang.T("settings.plugins.securityEscalation"),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB4, 0x24, 0x24)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 6, 0, 0),
                });
                ok.IsEnabled = false;
                var secondsLeft = 3;
                ok.Content = Lang.T("settings.plugins.confirmEnable") + " (" + secondsLeft + ")";
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                timer.Tick += (s3, e3) =>
                {
                    secondsLeft--;
                    if (secondsLeft <= 0)
                    {
                        timer.Stop();
                        ok.IsEnabled = true;
                        ok.Content = Lang.T("settings.plugins.confirmEnable");
                    }
                    else ok.Content = Lang.T("settings.plugins.confirmEnable") + " (" + secondsLeft + ")";
                };
                timer.Start();
                confirmHost.Unloaded += (s3, e3) => timer.Stop();
            }

            ok.Click += (s2, e2) =>
            {
                // 启用 async 化（Phase 2 §2.4）：激活可能吃满 Initialize 5s 预算，UI 不卡
                ok.IsEnabled = false;
                System.Threading.Tasks.Task.Run(() =>
                {
                    loader.MarkConfirmed(p.Id);
                    string enableErr = null;
                    var success = loader.TryEnable(p.Id, out enableErr);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (success) RefreshPluginsPage();
                        else
                        {
                            System.Windows.Forms.MessageBox.Show(
                                Lang.T("settings.plugins.enableFailed", enableErr ?? "?"),
                                Lang.T("settings.plugins.title"), System.Windows.Forms.MessageBoxButtons.OK,
                                System.Windows.Forms.MessageBoxIcon.Warning);
                            RefreshPluginsPage();
                        }
                    }));
                });
            };
            btns.Children.Add(ok);
            var cancel = new Button
            {
                Content = Lang.T("settings.plugins.confirmCancel"),
                Padding = new Thickness(12, 4, 12, 4),
            };
            cancel.Click += (s2, e2) => confirmHost.Children.Clear();
            btns.Children.Add(cancel);
            panel.Children.Add(btns);

            card.Child = panel;
            confirmHost.Children.Add(card);
        }

        private static string PluginStatusText(Core.Plugins.InstalledPluginInfo p)
        {
            if (p.State == Core.Plugins.PluginStates.Removed) return Lang.T("settings.plugins.st.removed");
            if (p.Status == Core.Plugins.PluginLoadStatus.Rejected) return Lang.T("settings.plugins.st.rejected");
            if (p.Status == Core.Plugins.PluginLoadStatus.PendingConfirm) return Lang.T("settings.plugins.st.pending");
            var isActive = p.Handle != null && p.Handle.IsActive;
            if (p.State == Core.Plugins.PluginStates.Enabled && isActive) return Lang.T("settings.plugins.st.enabled");
            if (p.State == Core.Plugins.PluginStates.AutoDisabled) return Lang.T("settings.plugins.st.autoDisabled");
            return Lang.T("settings.plugins.st.installed");
        }

        /// <summary>从 manifest.ProviderHints 派生"调用方式"提示：供应商名 hints 直列；
        /// 含 . 或 / 的（如 commandcode.ai）按"接口地址含"展示。无 hints 返回 null。</summary>
        private static string BuildInvokeHint(Core.Plugins.InstalledPluginInfo p)
        {
            var hints = p.Manifest?.ProviderHints;
            if (hints == null || hints.Count == 0) return null;
            var names = new List<string>();
            var urls = new List<string>();
            foreach (var h in hints)
            {
                if (string.IsNullOrWhiteSpace(h)) continue;
                if (h.IndexOf('.') >= 0 || h.IndexOf('/') >= 0) urls.Add(h.Trim());
                else names.Add(h.Trim());
            }
            var sb = new System.Text.StringBuilder();
            if (names.Count > 0)
            {
                sb.Append(Lang.T("settings.plugins.invokeHint.provider")).Append(string.Join(" / ", names));
            }
            if (urls.Count > 0)
            {
                if (sb.Length > 0) sb.Append("，");
                sb.Append(Lang.T("settings.plugins.invokeHint.url")).Append(string.Join(" / ", urls));
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }

        private UIElement MakePluginsInfoCard()
        {
            var lines = new[]
            {
                Lang.T("settings.plugins.hint1", Core.Plugins.PluginLoader.DefaultRootDir()),
                Lang.T("settings.plugins.hint2"),
                Lang.T("settings.plugins.hint3"),
                Lang.T("settings.plugins.hint4"),
            };
            var panel = new StackPanel();
            foreach (var line in lines)
                panel.Children.Add(new TextBlock
                {
                    Text = "·  " + line,
                    FontSize = 12,
                    Foreground = TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 3),
                });
            return new FluentGroupCard
            {
                Child = panel,
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(14, 10, 14, 12),
            };
        }
    }

    internal class Win32WindowWrapper : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle { get; }
        public Win32WindowWrapper(IntPtr handle) { Handle = handle; }
    }
}


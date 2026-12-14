using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace WinAgent.UI.Wpf
{
    public static class FluentPalette
    {
        // GNOME/Adwaita 蓝（#3584E4）。读 SettingsTheme，跟随明暗主题（暗色下略调亮）。
        public static Color Accent => SettingsTheme.Accent;
        public static Brush AccentBrush => SettingsTheme.AccentBrush;
        // 同色 12% alpha（选中态软背景）
        public static Color AccentSoft => SettingsTheme.AccentSoft;
    }

    /// <summary>
    /// 设置窗口主题令牌：集中承载所有语义颜色，Apply(bool dark) 按明暗一次性重算。
    /// 替代散落的 static readonly 字段和就地 new SolidColorBrush，让设置窗口/模型编辑窗
    /// 的卡片/文字/边框/hover/分隔等统一跟随聊天配色（PanelBg 亮度）切换明暗。
    /// 用静态属性(非 readonly)以便运行时切换；Brush Freeze 提升性能。
    /// </summary>
    public static class SettingsTheme
    {
        public static bool IsDark { get; private set; }

        // ── 版式常量 ──
        // 卡片容器统一宽度（设置窗口五页 + 模型编辑窗口共用）：794 = 模型编辑窗口 1280(物理px)
        // ÷ 1.25(用户屏缩放) − 侧栏 230，即"编辑模型"界面右栏的实际容器宽，其卡片 = 794−36 = 758。
        // 两窗口容器都钉死 794 → 卡片在任何屏缩放下恒为 758 DIP、严格相等（用户基准 = 模型编辑
        // 界面卡片的现有观感）。Center+动态 MinWidth 配方（见 SettingsView/_contentHost）：
        // 窗口右栏 ≥794 时卡片恒 758 居中，<794 时按可用宽收缩不裁剪。
        public const double CardColumnWidth = 794;

        // ── 强调/状态色 ──
        public static Color Accent { get; private set; } = Color.FromRgb(0x35, 0x84, 0xE4);
        public static Brush AccentBrush { get; private set; } = new SolidColorBrush(Color.FromRgb(0x35, 0x84, 0xE4));
        public static Color AccentSoft { get; private set; } = Color.FromArgb(0x20, 0x35, 0x84, 0xE4);
        public static Brush SuccessGreen { get; private set; } = new SolidColorBrush(Color.FromRgb(0x10, 0x7C, 0x10));
        public static Brush DangerRed { get; private set; } = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
        public static Brush CloseHoverBg { get; private set; } = new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23));

        // ── 文字 ──
        public static Brush TextPrimary { get; private set; } = new SolidColorBrush(Color.FromRgb(0x20, 0x1F, 0x1F));
        public static Brush TextSecondary { get; private set; } = new SolidColorBrush(Color.FromRgb(0x60, 0x5E, 0x5C));
        public static Brush TextTertiary { get; private set; } = new SolidColorBrush(Color.FromRgb(0x8A, 0x88, 0x86));
        public static Brush PlaceholderBrush { get; private set; } = new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA));
        public static Brush NavIconInactive { get; private set; } = new SolidColorBrush(Color.FromRgb(0x5E, 0x5C, 0x5C));

        // ── 背景层 ──
        public static Brush WindowBg { get; private set; } = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
        public static Brush LeftPanelBg { get; private set; } = new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA));
        public static Brush CardBg { get; private set; } = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
        public static Brush NavSelectedBg { get; private set; } = new SolidColorBrush(Color.FromRgb(0xEB, 0xEB, 0xEB));
        /// <summary>导航/列表选中卡的描边（ZCode 卡片式选中：灰底+1px 边框，2026-10-12 整窗换肤）。</summary>
        public static Brush NavSelectedBorder { get; private set; } = new SolidColorBrush(Color.FromRgb(0xDC, 0xDC, 0xDC));
        public static Brush GhostBtnBg { get; private set; } = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
        public static Brush InputBg { get; private set; } = new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7));
        public static Brush SubWindowBg { get; private set; } = new SolidColorBrush(Color.FromRgb(0xF7, 0xF7, 0xF9));

        // ── hover/分隔/描边（半透明）──
        public static Brush HoverOverlay { get; private set; } = new SolidColorBrush(Color.FromArgb(0x08, 0, 0, 0));   // 导航/卡片 hover
        public static Brush HoverOverlayStrong { get; private set; } = new SolidColorBrush(Color.FromArgb(0x0C, 0, 0, 0)); // 加号按钮 hover
        public static Brush WindowBtnHover { get; private set; } = new SolidColorBrush(Color.FromArgb(0x0D, 0, 0, 0)); // min/max hover
        public static Brush Divider { get; private set; } = new SolidColorBrush(Color.FromArgb(0x14, 0, 0, 0));   // 分隔线
        public static Brush DividerSoft { get; private set; } = new SolidColorBrush(Color.FromArgb(0x0F, 0, 0, 0)); // 行分隔线
        public static Brush CardBorder { get; private set; } = new SolidColorBrush(Color.FromArgb(0x1A, 0, 0, 0));  // 卡片描边
        public static Brush InputBorder { get; private set; } = new SolidColorBrush(Color.FromArgb(0x1A, 0, 0, 0));
        public static Brush InputBorderStrong { get; private set; } = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)); // 颜色编辑器描边
        public static Brush LeftPanelBorder { get; private set; } = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));

        // ── 模型页供应商栏（ZCode 供应商中心 2026-10-12 方案 §一）──
        // 页内栏与窗口级导航(LeftPanelBg)分层：亮色下栏底≈窗底但靠实心 hairline 分隔（ZCode 口径，
        // 右栏内容落白卡形成对比）；暗色下栏略深于窗底形成层次。hairline 用实心色——
        // Divider 系半透明在 #FAFAFA 上远浅于 ZCode 截图的 #E8E8E8。
        public static Brush ProviderRailBg { get; private set; } = new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA));
        public static Brush ProviderRailHairline { get; private set; } = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));

        // ── 控件库专用 ──
        public static Brush SegNormalBg { get; private set; } = new SolidColorBrush(Color.FromArgb(0x0A, 0, 0, 0));
        public static Brush SegHoverBg { get; private set; } = new SolidColorBrush(Color.FromArgb(0x14, 0, 0, 0));
        public static Brush SegBorder { get; private set; } = new SolidColorBrush(Color.FromArgb(0x14, 0, 0, 0));
        public static Brush SwitchTrackOff { get; private set; } = new SolidColorBrush(Color.FromRgb(0x9A, 0x99, 0x96));

        // ── 滚动条 ──
        public static Brush ScrollThumb { get; private set; } = new SolidColorBrush(Color.FromArgb(0x32, 0x60, 0x5E, 0x5C));

        /// <summary>按明暗重算全部令牌。设置窗口/模型编辑窗构造时调用一次。</summary>
        public static void Apply(bool dark)
        {
            IsDark = dark;
            Accent = dark ? Color.FromRgb(0x53, 0x9A, 0xF0) : Color.FromRgb(0x35, 0x84, 0xE4);
            AccentBrush = Freeze(new SolidColorBrush(Accent));
            AccentSoft = dark ? Color.FromArgb(0x30, 0x53, 0x9A, 0xF0) : Color.FromArgb(0x20, 0x35, 0x84, 0xE4);
            SuccessGreen = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x6B, 0xBB, 0x6B) : Color.FromRgb(0x10, 0x7C, 0x10)));
            DangerRed = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0xFF, 0x8A, 0x7A) : Color.FromRgb(0xC4, 0x2B, 0x1C)));
            CloseHoverBg = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23))); // 关闭红保持

            TextPrimary = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0xE8, 0xE8, 0xEC) : Color.FromRgb(0x20, 0x1F, 0x1F)));
            TextSecondary = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0xA0, 0xA0, 0xA8) : Color.FromRgb(0x60, 0x5E, 0x5C)));
            TextTertiary = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x8A, 0x8A, 0x92) : Color.FromRgb(0x8A, 0x88, 0x86)));
            PlaceholderBrush = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x6A, 0x6A, 0x72) : Color.FromRgb(0xAA, 0xAA, 0xAA)));
            NavIconInactive = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0xC8, 0xC6, 0xC4) : Color.FromRgb(0x5E, 0x5C, 0x5C)));

            WindowBg = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x17, 0x17, 0x17) : Color.FromRgb(0xFF, 0xFF, 0xFF)));
            LeftPanelBg = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x1D, 0x1D, 0x1D) : Color.FromRgb(0xFA, 0xFA, 0xFA)));
            CardBg = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x2A, 0x2A, 0x2A) : Color.FromRgb(0xFF, 0xFF, 0xFF)));
            NavSelectedBg = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x2C, 0x2C, 0x2C) : Color.FromRgb(0xEB, 0xEB, 0xEB)));
            NavSelectedBorder = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x3D, 0x3D, 0x3D) : Color.FromRgb(0xDC, 0xDC, 0xDC)));
            GhostBtnBg = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0xB8, 0x2A, 0x2A, 0x2A) : Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)));
            InputBg = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x33, 0x33, 0x33) : Color.FromRgb(0xF5, 0xF5, 0xF7)));
            SubWindowBg = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x26, 0x26, 0x26) : Color.FromRgb(0xF7, 0xF7, 0xF9)));

            // hover/分隔/描边：暗色反转为白半透明，alpha 提高保证可见。
            HoverOverlay = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x08, 0, 0, 0)));
            HoverOverlayStrong = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0C, 0, 0, 0)));
            WindowBtnHover = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0D, 0, 0, 0)));
            Divider = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0, 0, 0)));
            DividerSoft = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0, 0, 0)));
            CardBorder = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0, 0, 0)));
            InputBorder = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0, 0, 0)));
            InputBorderStrong = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x33, 0, 0, 0)));
            LeftPanelBorder = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x2E, 0x2E, 0x2E) : Color.FromRgb(0xE8, 0xE8, 0xE8)));
            ProviderRailBg = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x1B, 0x1B, 0x1B) : Color.FromRgb(0xFA, 0xFA, 0xFA)));
            ProviderRailHairline = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x2E, 0x2E, 0x2E) : Color.FromRgb(0xE8, 0xE8, 0xE8)));

            SegNormalBg = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0A, 0, 0, 0)));
            SegHoverBg = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0, 0, 0)));
            SegBorder = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0, 0, 0)));
            SwitchTrackOff = Freeze(new SolidColorBrush(dark ? Color.FromRgb(0x4A, 0x4A, 0x4A) : Color.FromRgb(0x9A, 0x99, 0x96)));

            ScrollThumb = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x32, 0x60, 0x5E, 0x5C)));
        }

        // ── overlay 滚动视图模板 ──
        // 垂直滚动条悬浮在内容上方（不占布局宽）：默认模板里滚动条独占一列，出现/消失会让内容宽
        // 跳动约 15px——这是设置页各页卡片左右不对称（左 18 右 20+滚动条）与页间宽度差的根源。
        private static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

        // ── 历史会话同款滚动条（2026-10-12 用户定稿，设置窗全页统一）──
        // 2026-10-21 统一收口到 ChatHostControl 的 ZCode 式常显药丸滚动条（对齐 源工程 现行方案）：
        // idle 淡色常显 / hover 色阶跃升 + 10→12px / 拖动最深 / 最小滑块高 80 / 底色亮度自适应 tint。
        // 旧私有实现（8→12px 无色阶、固定灰、min 40）废止。设置页/模型编辑页均为覆层式页面。
        public static void ApplyHistoryScrollBarStyle(System.Windows.Controls.ScrollViewer viewer)
        {
            WinAgent.ChatWpf.UI.ChatHostControl.InstallOverlayScrollBarStyle(viewer, WindowBg);
        }
    }

    public class FluentSwitch : ToggleButton
    {
        public static readonly DependencyProperty SwitchWidthProperty =
            DependencyProperty.Register(nameof(SwitchWidth), typeof(double), typeof(FluentSwitch),
                new PropertyMetadata(44.0));

        public static readonly DependencyProperty SwitchHeightProperty =
            DependencyProperty.Register(nameof(SwitchHeight), typeof(double), typeof(FluentSwitch),
                new PropertyMetadata(26.0));

        public double SwitchWidth { get => (double)GetValue(SwitchWidthProperty); set => SetValue(SwitchWidthProperty, value); }
        public double SwitchHeight { get => (double)GetValue(SwitchHeightProperty); set => SetValue(SwitchHeightProperty, value); }

        private readonly Border _track;
        private readonly Border _trackGlow;
        private readonly Border _knob;
        private readonly TranslateTransform _knobTransform;

        public FluentSwitch()
        {
            FocusVisualStyle = null;
            Background = Brushes.Transparent;
            BorderThickness = new Thickness(0);
            Template = BuildTemplate();
            // GNOME 宽开关：44×26，正圆端
            Width = 44;
            Height = 26;

            _track = new Border
            {
                Width = 44,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BorderThickness = new Thickness(0)
            };
            _trackGlow = new Border
            {
                Width = 44,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                IsHitTestVisible = false
            };
            _knobTransform = new TranslateTransform();
            _knob = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10), // 正圆
                Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0),
                RenderTransform = _knobTransform,
                Effect = new DropShadowEffect
                {
                    BlurRadius = 3,
                    ShadowDepth = 1,
                    Opacity = 0.25,
                    Color = Colors.Black,
                    Direction = 270
                }
            };

            var grid = new Grid();
            grid.Children.Add(_trackGlow);
            grid.Children.Add(_track);
            grid.Children.Add(_knob);
            base.Content = grid;

            Checked += (s, e) => UpdateVisual();
            Unchecked += (s, e) => UpdateVisual();
            Loaded += (s, e) => UpdateVisual();
        }

        private static ControlTemplate BuildTemplate()
        {
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Stretch);

            return new ControlTemplate(typeof(ToggleButton))
            {
                VisualTree = presenter
            };
        }

        private void UpdateVisual()
        {
            bool on = IsChecked == true;
            // 开关轨道恢复蓝色 Accent（2026-10-12 用户定稿：整窗 ZCode 换肤保留，开关用回原蓝）
            _track.Background = on
                ? SettingsTheme.AccentBrush
                : SettingsTheme.SwitchTrackOff;
            _trackGlow.Background = Brushes.Transparent;

            double travel = Math.Max(0, SwitchWidth - _knob.Width - 6);
            double target = on ? travel : 0;
            var anim = new DoubleAnimation
            {
                To = target,
                Duration = TimeSpan.FromMilliseconds(100),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            _knobTransform.BeginAnimation(TranslateTransform.XProperty, anim);
        }

        protected override Size MeasureOverride(Size constraint) => new Size(SwitchWidth, SwitchHeight);
        protected override Size ArrangeOverride(Size arrangeBounds) => base.ArrangeOverride(new Size(SwitchWidth, SwitchHeight));
    }

    public class FluentSegmented : Control
    {
        private readonly Grid _root = new Grid();
        private readonly List<TextBlock> _labels = new List<TextBlock>();
        private readonly List<Border> _segments = new List<Border>();
        private readonly Border _background;
        private Border _selectedBlock;

        public static readonly DependencyProperty OptionsProperty =
            DependencyProperty.Register(nameof(Options), typeof(IList<string>), typeof(FluentSegmented),
                new PropertyMetadata(null, (d, e) => ((FluentSegmented)d).Rebuild()));

        public static readonly DependencyProperty SelectedIndexProperty =
            DependencyProperty.Register(nameof(SelectedIndex), typeof(int), typeof(FluentSegmented),
                new PropertyMetadata(-1, (d, e) =>
                {
                    var c = (FluentSegmented)d;
                    c.UpdateSelection();
                    c.SelectionChanged?.Invoke(c.SelectedIndex);
                }));

        public static readonly DependencyProperty SegmentWidthProperty =
            DependencyProperty.Register(nameof(SegmentWidth), typeof(double), typeof(FluentSegmented),
                new PropertyMetadata(double.NaN, (d, e) => ((FluentSegmented)d).Rebuild()));

        public IList<string> Options { get => (IList<string>)GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }
        public int SelectedIndex { get => (int)GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
        public double SegmentWidth { get => (double)GetValue(SegmentWidthProperty); set => SetValue(SegmentWidthProperty, value); }
        public event Action<int> SelectionChanged;

        public FluentSegmented()
        {
            _background = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                IsHitTestVisible = false
            };
            _root.Children.Add(_background);
            AddVisualChild(_root);
            AddLogicalChild(_root);
        }

        private void Rebuild()
        {
            _root.Children.Clear();
            _root.Children.Add(_background);
            _root.ColumnDefinitions.Clear();
            _labels.Clear();
            _segments.Clear();
            var opts = Options;
            if (opts == null || opts.Count == 0) return;

            var hasFixedSegmentWidth = !double.IsNaN(SegmentWidth) && SegmentWidth > 0;
            for (int i = 0; i < opts.Count; i++)
            {
                _root.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = hasFixedSegmentWidth ? new GridLength(SegmentWidth) : GridLength.Auto
                });
                var seg = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Background = SettingsTheme.SegNormalBg,
                    BorderBrush = SettingsTheme.SegBorder,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Tag = i,
                    Padding = new Thickness(14, 6, 14, 6),
                    Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0)
                };
                seg.MouseEnter += (s, e) => { if ((int)seg.Tag != SelectedIndex) seg.Background = SettingsTheme.SegHoverBg; };
                seg.MouseLeave += (s, e) => { if ((int)seg.Tag != SelectedIndex) seg.Background = SettingsTheme.SegNormalBg; };
                seg.MouseLeftButtonUp += (s, e) => SelectedIndex = (int)((Border)s).Tag;
                Grid.SetColumn(seg, i);
                _root.Children.Add(seg);
                _segments.Add(seg);

                var lbl = new TextBlock
                {
                    Text = opts[i],
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    Margin = new Thickness(14, 6, 14, 6),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    ToolTip = opts[i],
                    Foreground = SettingsTheme.TextPrimary
                };
                Grid.SetColumn(lbl, i);
                _root.Children.Add(lbl);
                _labels.Add(lbl);
            }

            _selectedBlock = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = SettingsTheme.AccentBrush,
                IsHitTestVisible = false
            };
            _root.Children.Add(_selectedBlock);
            Panel.SetZIndex(_selectedBlock, 1);
            foreach (var lbl in _labels)
                Panel.SetZIndex(lbl, 2);
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            if (_selectedBlock == null || _labels.Count == 0) return;
            if (SelectedIndex < 0 || SelectedIndex >= _labels.Count) return;
            Grid.SetColumn(_selectedBlock, SelectedIndex);
            _selectedBlock.Margin = _segments[SelectedIndex].Margin;
            for (int i = 0; i < _labels.Count; i++)
                _labels[i].Foreground = i == SelectedIndex ? Brushes.White : SettingsTheme.TextPrimary;
        }

        protected override Size ArrangeOverride(Size s) { _root.Measure(s); _root.Arrange(new Rect(s)); return s; }
        protected override Size MeasureOverride(Size c) { _root.Measure(c); return _root.DesiredSize; }
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int i) { if (i != 0) throw new ArgumentOutOfRangeException(); return _root; }
    }

    public class FluentGroupCard : Border
    {
        public FluentGroupCard()
        {
            // GNOME 风格：每个分组独立圆角卡片
            Background = SettingsTheme.CardBg;
            CornerRadius = new CornerRadius(12);
            BorderBrush = SettingsTheme.CardBorder;
            BorderThickness = new Thickness(1);
            Padding = new Thickness(0);
            Margin = new Thickness(0, 0, 0, 12);
        }
    }

    public class FluentRow : Border
    {
        public static readonly DependencyProperty ShowSeparatorProperty =
            DependencyProperty.Register(nameof(ShowSeparator), typeof(bool), typeof(FluentRow), new PropertyMetadata(true));

        public bool ShowSeparator { get => (bool)GetValue(ShowSeparatorProperty); set => SetValue(ShowSeparatorProperty, value); }

        private readonly TextBlock _label;
        private readonly TextBlock _subLabel;
        private readonly Border _sep;
        private readonly ContentControl _rightHost;
        private readonly Grid _grid;
        private readonly Grid _left;

        public string LabelText { get => _label.Text; set => _label.Text = value; }
        public string SubText { get => _subLabel.Text; set { _subLabel.Text = value; _subLabel.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible; } }

        /// <summary>行的垂直内边距（像素），默认 6 与设置页一致；紧凑场景（如功能对话框）可设更小值。仅改 top/bottom，保留当前左右 padding。</summary>
        public double VerticalPadding
        {
            get => Padding.Top;
            set => Padding = new Thickness(Padding.Left, value, Padding.Right, value);
        }

        /// <summary>左标签列固定宽度（像素）；默认 NaN=自适应，设值后第一列固定宽以便与其他区域行对齐。</summary>
        public double LabelColumnWidth
        {
            get => _grid.ColumnDefinitions[0].Width.GridUnitType == GridUnitType.Pixel
                ? _grid.ColumnDefinitions[0].Width.Value
                : double.NaN;
            set => _grid.ColumnDefinitions[0].Width = double.IsNaN(value)
                ? GridLength.Auto
                : new GridLength(value);
        }

        /// <summary>右栏内容相对左标签列的左间距（像素）；默认 24，设 0 可让右栏内容紧贴标签列与其他区域行对齐。</summary>
        public double RightHostLeftMargin
        {
            get => _rightHost.Margin.Left;
            set => _rightHost.Margin = new Thickness(value, 0, 0, 0);
        }

        /// <summary>右栏内容的水平对齐方式；默认 Right（靠右，设置页风格），可设 Left 让内容紧贴标签列。</summary>
        public HorizontalAlignment RightHostAlignment
        {
            get => _rightHost.HorizontalAlignment;
            set => _rightHost.HorizontalAlignment = value;
        }

        /// <summary>右栏内容的最大宽度；默认 480。需要更宽右栏的场景（如列配对表格）可设大值。</summary>
        public double RightHostMaxWidth
        {
            get => _rightHost.MaxWidth;
            set => _rightHost.MaxWidth = value;
        }

        /// <summary>右栏拉伸占满剩余宽度（保留标签列）：右栏内容（如输出行图例）可贴到内容区右缘。
        /// 由 FeatureView.AssembleRows 统一应用（同时解除 MaxWidth 上限）。</summary>
        public bool StretchRight { get; set; }

        /// <summary>整行通栏（v4）：标签列宽归零 + 右栏拉伸满宽。用于无标签行（如列配对表，
        /// mockup 中表格横贯整个内容区宽度）。隐含 StretchRight。</summary>
        public bool FullBleed { get; set; }

        /// <summary>左标签列容器的垂直对齐方式；默认 Center（随右栏内容整体垂直居中）。
        /// 当右栏内容高度会动态变化（如聚合行列表）时，可设为 Top，使标签固定在顶部、与右栏首行对齐。</summary>
        public VerticalAlignment LabelVerticalAlignment
        {
            get => _left.VerticalAlignment;
            set => _left.VerticalAlignment = value;
        }

        /// <summary>左标签文本的外边距；默认 0。配合 LabelVerticalAlignment=Top 使用，
        /// 微调使标签文本中心与右侧某个控件（如删除按钮）中心对齐。</summary>
        public Thickness LabelMargin
        {
            get => _label.Margin;
            set => _label.Margin = value;
        }

        public FluentRow()
        {
            Background = Brushes.Transparent;
            Padding = new Thickness(18, 6, 18, 6);

            _grid = new Grid();
            // 两列：左标签 Auto + 右内容 Star，控件右对齐到面板右边。
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _left = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center
            };
            _left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _label = new TextBlock
            {
                FontSize = 12,
                Foreground = SettingsTheme.TextPrimary,
                TextWrapping = TextWrapping.Wrap
            };
            _subLabel = new TextBlock
            {
                FontSize = 12,
                Foreground = SettingsTheme.TextSecondary,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            _left.Children.Add(_label);
            Grid.SetRow(_subLabel, 1);
            _left.Children.Add(_subLabel);
            Grid.SetColumn(_left, 0);
            _grid.Children.Add(_left);

            _rightHost = new ContentControl
            {
                VerticalAlignment = VerticalAlignment.Center,
                // 默认 Right+24px 是设置页风格（开关等裸控件右对齐到面板右边），依赖此默认的行不能改 Left。
                // FeatureView/Operations 的行由 AssembleRows 逐行显式改 Left+0（其行内输入框须紧贴标签列）；
                // 该处行边框消失的真凶是行内容槽垂直溢出（VerticalPadding=2），与这里的对齐无关。
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(24, 0, 0, 0),
                MaxWidth = 480
            };
            Grid.SetColumn(_rightHost, 1);
            _grid.Children.Add(_rightHost);

            _sep = new Border
            {
                Height = 1,
                Background = SettingsTheme.DividerSoft,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(16, 0, 0, 0)
            };

            var outer = new Grid();
            outer.Children.Add(_grid);
            outer.Children.Add(_sep);
            Child = outer;
        }

        public void SetRightContent(UIElement content) { _rightHost.Content = content; }

        /// <summary>
        /// 将右栏内容包进固定宽度、靠右对齐的 Grid（复刻 SettingsView.BuildRightAlignedSlot）。
        /// 用于"输入框+按钮"等多控件组合，保证固定宽度且按钮不被裁切。
        /// </summary>
        public static FrameworkElement WrapRight(UIElement content, double width)
        {
            var slot = new Grid
            {
                Width = width,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            if (content is FrameworkElement fe)
                fe.HorizontalAlignment = HorizontalAlignment.Right;
            slot.Children.Add(content);
            return slot;
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == ShowSeparatorProperty)
                _sep.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// 带复选框的下拉多选控件：基于 WPF ComboBox，下拉项是 CheckBox，选中项文本通过事件外部显示。
    /// 仿 Excel 筛选：下拉首项为「全选」开关，点击即勾选/清空所有列，并随单列勾选自动联动。
    /// 用于分组列等多列选择场景。
    /// </summary>
    public class MultiSelectComboBox : ComboBox
    {
        /// <summary>全选项的哨兵 Tag（列索引均 ≥1，-1 不与任何真列冲突）。</summary>
        private const int SelectAllTag = -1;

        /// <summary>已选中的列索引集合。</summary>
        private readonly HashSet<int> _selected = new HashSet<int>();
        /// <summary>当前选项列表（供刷新显示用）。</summary>
        private List<(string text, int col)> _options = new List<(string, int)>();
        /// <summary>全选项 CheckBox 引用（无列时为 null）。</summary>
        private CheckBox _selectAllCheckBox;

        /// <summary>选中项变化时触发（参数=选中项的显示文本逗号分隔）。</summary>
        public event Action<string> SelectedTextChanged;

        public MultiSelectComboBox()
        {
            IsEditable = false;
            IsTextSearchEnabled = false;
            Width = 160;  // 整数设备像素宽：159×1.25=198.75小数→右边框被AA掉（用户实测右角有线右边无线），160×1.25=200整数
            Height = 26;  // 与操作区其他下拉框高度一致
            // v4：FeatureView 注册了本类型专用自绘样式（Resources[typeof(MultiSelectComboBox)]），
            // 框体与普通下拉同款描边、收起区显示 Placeholder 文本；不再置空 Style 走系统灰 chrome。
            // 不设 UseLayoutRounding/SnapsToDevicePixels：均会触发圆角边框直边消失（探针实测）
        }

        /// <summary>未选中任何项时显示的提示文字。</summary>
        public string Placeholder { get; set; } = "";

        /// <summary>设置可选列（显示文本 + 列索引）。</summary>
        public void SetOptions(IEnumerable<(string text, int col)> options)
            => SetOptions(options?.Select(o => (o.text, o.col, (string)null)));

        /// <summary>设置可选列（显示文本 + 列索引 + 悬停说明）。</summary>
        public void SetOptions(IEnumerable<(string text, int col, string tip)> options)
        {
            _options = options?.Select(o => (o.text, o.col)).ToList() ?? new List<(string, int)>();
            Items.Clear();
            _selectAllCheckBox = null;

            // 至少有一列才显示「全选」（无列时空下拉无意义）
            bool hasCols = _options.Count > 0;
            if (hasCols)
            {
                _selectAllCheckBox = new CheckBox
                {
                    Content = WinAgent.Services.Lang.T("common.selectAll"),
                    Tag = SelectAllTag,
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(0, 2, 0, 2),
                    FontWeight = FontWeights.SemiBold
                };
                _selectAllCheckBox.IsChecked = IsAllSelected();
                _selectAllCheckBox.Click += (s, e) =>
                {
                    // 全选开关：勾上→选全部；取消→清空。直接改 _selected 后同步所有列项状态。
                    bool target = _selectAllCheckBox.IsChecked == true;
                    _selected.Clear();
                    if (target) foreach (var o in _options) _selected.Add(o.col);
                    SyncColumnCheckBoxes();
                    RaiseChanged();
                };
                Items.Add(_selectAllCheckBox);
                // 全选项与首列之间加一条分隔（与 Excel 筛选观感一致）：发丝线+左右收边，随圆角浮层不突兀
                Items.Add(new Separator
                {
                    Background = DialogTheme.Hairline,
                    Height = 1,
                    Margin = new Thickness(4, 1, 4, 1)
                });
            }

            foreach (var o in options ?? Enumerable.Empty<(string, int, string)>())
            {
                int col = o.col;
                var cb = new CheckBox
                {
                    Content = o.text,
                    Tag = col,
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(0, 2, 0, 2),
                    ToolTip = string.IsNullOrEmpty(o.tip) ? null : o.tip
                };
                cb.IsChecked = _selected.Contains(col);
                cb.Click += (s, e) =>
                {
                    if (cb.IsChecked == true) _selected.Add(col);
                    else _selected.Remove(col);
                    // 单列变动后联动全选项勾选状态
                    if (_selectAllCheckBox != null) _selectAllCheckBox.IsChecked = IsAllSelected();
                    RaiseChanged();
                };
                Items.Add(cb);
            }
            // 保留有效选中
            _selected.RemoveWhere(c => !_options.Any(o => o.col == c));
            if (_selectAllCheckBox != null) _selectAllCheckBox.IsChecked = IsAllSelected();
            RaiseChanged();
        }

        /// <summary>获取选中的列索引升序列表。</summary>
        public List<int> GetSelectedColumns() => _selected.OrderBy(x => x).ToList();

        /// <summary>当前是否所有列都被选中（无列时视为 true，使全选项默认勾上不误导）。</summary>
        private bool IsAllSelected() => _options.Count > 0 && _selected.Count >= _options.Count;

        /// <summary>把所有列项 CheckBox 的勾选状态同步到 _selected（不触发各自 Click）。</summary>
        private void SyncColumnCheckBoxes()
        {
            foreach (var item in Items)
            {
                var cb = item as CheckBox;
                if (cb != null && cb.Tag is int col && col != SelectAllTag)
                    cb.IsChecked = _selected.Contains(col);
            }
        }

        private void RaiseChanged()
        {
            // 框内始终显示提示文字（选中项在框后的外部 TextBlock 显示）
            Text = Placeholder;
            var texts = _options.Where(o => _selected.Contains(o.col)).Select(o => o.text);
            SelectedTextChanged?.Invoke(string.Join(", ", texts));
        }
    }

    /// <summary>
    /// 浮层滚动条：滑块叠在内容右侧，不占布局宽度、不挤内容。
    /// 有可滚动内容时滑块始终可见；hover/拖动时略变粗、加深。
    /// </summary>
    public static class OverlayScrollBar
    {
        private const double GutterWidth = 14.0;
        private const double ThumbWidthIdle = 6.0;
        private const double ThumbWidthHot = 10.0;
        // Track 不读 Thumb.MinHeight，最小滑块高由资源键 VerticalScrollBarButtonHeightKey*0.5 决定（默认仅8px）；
        // 在 Apply 里覆盖该键抬高最小滑块高（同 ChatHostControl，机制见其注释）。
        private const double ThumbMinHeight = 40.0;

        /// <summary>给 ScrollViewer 安装浮层竖向滚动条样式（可重复调用，幂等）。
        /// gutterReserve：ScrollBar 整体右移的预留宽度（像素），用于避开内容右缘控件（如聚合行「+」按钮）。</summary>
        public static void Apply(ScrollViewer viewer, Brush panelBrush = null, double gutterReserve = 0)
        {
            if (viewer == null) return;
            if (viewer.Resources.Contains(typeof(ScrollBar))) return;

            if (panelBrush == null)
                panelBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0));

            viewer.Resources[typeof(ScrollBar)] = CreateScrollBarStyle(panelBrush);
            // 抬高 Track 的最小滑块高：Track.ArrangeOverride 的 TryFindResource 沿元素树向上必经 viewer.Resources。
            viewer.Resources[SystemParameters.VerticalScrollBarButtonHeightKey] = ThumbMinHeight * 2.0;
            // gutterReserve：让 ScrollBar（含命中区）整体右移，避免压住右缘控件。
            // 通过 ScrollViewer 模板里 ScrollBar 的 Margin 实现。
            if (viewer.Template == null || viewer.Style == null)
                viewer.Style = CreateOverlayScrollViewerStyle(gutterReserve);
            else if (gutterReserve > 0)
                viewer.Style = CreateOverlayScrollViewerStyle(gutterReserve);
        }

        private static Style CreateOverlayScrollViewerStyle(double gutterReserve = 0)
        {
            // 内容与竖向 ScrollBar 同格叠加：内容仍按全宽测量；条漂浮在右缘。
            // ComputedVerticalScrollBarVisibility：仅内容超高时显示，一旦显示则常显滑块。
            // gutterReserve：让 ScrollBar 整体左移该宽度，避开右缘控件（如聚合行「+」按钮）。
            // 正 Margin right：HorizontalAlignment=Right 时，正值把 ScrollBar 往左推。
            string marginAttr = gutterReserve > 0
                ? $" Margin=\"0,0,{gutterReserve},0\""
                : "";
            string templateXaml =
                "<ControlTemplate TargetType=\"{x:Type ScrollViewer}\" " +
                "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
                  "<Grid ClipToBounds=\"True\">" +
                    "<ScrollContentPresenter ClipToBounds=\"True\" />" +
                    $"<ScrollBar Name=\"PART_VerticalScrollBar\"" +
                               " HorizontalAlignment=\"Right\"" +
                               " Orientation=\"Vertical\"" +
                               " Value=\"{TemplateBinding VerticalOffset}\"" +
                               " Maximum=\"{TemplateBinding ScrollableHeight}\"" +
                               " ViewportSize=\"{TemplateBinding ViewportHeight}\"" +
                               " Visibility=\"{TemplateBinding ComputedVerticalScrollBarVisibility}\"" +
                               marginAttr + " />" +
                  "</Grid>" +
                "</ControlTemplate>";

            var template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(templateXaml);
            var style = new Style(typeof(ScrollViewer));
            style.Setters.Add(new Setter(ScrollViewer.TemplateProperty, template));
            return style;
        }

        private static Style CreateScrollBarStyle(Brush panelBrush)
        {
            // 常显：idle 也足够看得见；hover/drag 加深
            var thumbIdle = CreateThumbBrush(panelBrush, 0x55);
            var thumbHover = CreateThumbBrush(panelBrush, 0x78);
            var thumbDrag = CreateThumbBrush(panelBrush, 0x90);

            var thumbStyle = new Style(typeof(Thumb));
            thumbStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, GutterWidth));
            thumbStyle.Setters.Add(new Setter(Control.BackgroundProperty, thumbIdle));
            thumbStyle.Setters.Add(new Setter(Control.TemplateProperty, BuildThumbTemplate()));
            thumbStyle.Setters.Add(new Setter(FrameworkElement.TagProperty, ThumbWidthIdle));
            // 有滚动条时始终可见（不再 idle 隐藏）
            thumbStyle.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0));

            // 鼠标进入整条轨道列：略变粗 + 加深
            thumbStyle.Triggers.Add(new DataTrigger
            {
                Binding = new System.Windows.Data.Binding(nameof(UIElement.IsMouseOver))
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ScrollBar), 1)
                },
                Value = true,
                Setters =
                {
                    new Setter(FrameworkElement.TagProperty, ThumbWidthHot),
                    new Setter(Control.BackgroundProperty, thumbHover)
                }
            });
            // 滑块本体 hover
            thumbStyle.Triggers.Add(new Trigger
            {
                Property = UIElement.IsMouseOverProperty,
                Value = true,
                Setters =
                {
                    new Setter(FrameworkElement.TagProperty, ThumbWidthHot),
                    new Setter(Control.BackgroundProperty, thumbHover)
                }
            });
            // 拖动中最深
            thumbStyle.Triggers.Add(new Trigger
            {
                Property = Thumb.IsDraggingProperty,
                Value = true,
                Setters =
                {
                    new Setter(FrameworkElement.TagProperty, ThumbWidthHot),
                    new Setter(Control.BackgroundProperty, thumbDrag)
                }
            });

            var scrollBarStyle = new Style(typeof(ScrollBar));
            scrollBarStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, GutterWidth));
            scrollBarStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, GutterWidth));
            scrollBarStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, GutterWidth));
            scrollBarStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            scrollBarStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            scrollBarStyle.Setters.Add(new Setter(Control.TemplateProperty, BuildScrollBarTemplate()));
            scrollBarStyle.Resources.Add(typeof(Thumb), thumbStyle);
            scrollBarStyle.Resources.Add(typeof(RepeatButton), CreateInvisibleRepeatButtonStyle());
            return scrollBarStyle;
        }

        private static Brush CreateThumbBrush(Brush panelBrush, byte alpha)
        {
            if (panelBrush is SolidColorBrush solid)
            {
                double lum = solid.Color.R * 0.299 + solid.Color.G * 0.587 + solid.Color.B * 0.114;
                var tint = lum < 128 ? Colors.White : Colors.Black;
                var b = new SolidColorBrush(Color.FromArgb(alpha, tint.R, tint.G, tint.B));
                b.Freeze();
                return b;
            }
            var fb = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
            fb.Freeze();
            return fb;
        }

        private static ControlTemplate BuildThumbTemplate()
        {
            // 可见滑块靠右；Thumb 控件本身宽=Gutter 作命中热区。宽度由 Tag 控制（idle/hot）。
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 3, 2));
            border.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding(nameof(FrameworkElement.Tag))
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Control.Background))
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
            });
            return new ControlTemplate(typeof(Thumb)) { VisualTree = border };
        }

        private static ControlTemplate BuildScrollBarTemplate()
        {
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

        private static Style CreateInvisibleRepeatButtonStyle()
        {
            var style = new Style(typeof(RepeatButton));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.FocusableProperty, false));
            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            style.Setters.Add(new Setter(Control.TemplateProperty,
                new ControlTemplate(typeof(RepeatButton)) { VisualTree = root }));
            return style;
        }
    }
}

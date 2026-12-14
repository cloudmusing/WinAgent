using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 工作台设置弹窗（2026-10-31 用户裁定：参考主程序设置窗的弹出窗体形态——无边框自绘
    /// 标题栏 + 分组圆角卡片行；旧设置 ContextMenu 退役）。内容=编辑器字体族/字号（选择即预览、
    /// 即生效，作用于全部页签的编辑器与行号槽）+ 回显/内置补全两个开关。非模态（Owner=主窗），
    /// 所有改动即时落盘由 SqlPane 的 SettingsSnapshot 承担。
    /// </summary>
    internal sealed class SqlSettingsDialog : Window
    {
        private string _fontFamily;
        private double _fontSize;

        private readonly Action<bool> _echoChanged;
        private readonly Action<bool> _completionChanged;
        private readonly Action<string, double> _fontChanged;

        private readonly SqlSwitch _echoSwitch;
        private readonly SqlSwitch _completionSwitch;
        private readonly SqlSwitch _rankSwitch;
        private readonly SqlSwitch _hoverSwitch;
        private readonly SqlSwitch _snippetSwitch;
        private readonly SqlSwitch _lintSwitch;
        private readonly SqlSwitch _strictSwitch;
        private SqlSwitch _aiSwitch;          // AI 行内续写开关（默认关；无通道=整卡禁用）
        private SqlSwitch _aiThinkSwitch;     // 禁思考（仅作用于自动续写）
        private Border _aiCard;               // AI 卡容器（无可用通道时整卡 IsEnabled=false + 半透明）
        private TextBlock _aiModelLabel;      // 模型选择显示（跟随会话 / 清单项）
        private Border _aiModelPicker;        // 模型选择框（点击弹菜单）
        private List<SqlAiModelChoice> _aiChoices;
        private string _aiModelKey;
        private string _aiModelVariant;
        private SqlAiSettingsCard _aiCardInfo;
        private TextBox _fontBox;   // 字体名输入框（可编辑；▾ 弹预设菜单——系统 ComboBox 暗色下白底浅字不可读）
        private readonly Slider _sizeSlider;
        private readonly TextBlock _previewText;
        private readonly TextBlock _captionTitle;

        private static readonly string[] FontPresets =
        {
            "Consolas", "Cascadia Mono", "Courier New", "Lucida Console",
            "新宋体", "宋体", "微软雅黑", "Segoe UI", "Arial",
        };

        internal SqlSettingsDialog(bool echo, bool completion, string fontFamily, double fontSize,
            Action<bool> echoChanged, Action<bool> completionChanged, Action<string, double> fontChanged,
            bool rankByUsage = true, bool hoverInfo = true, bool snippetsEnabled = true,
            bool lintEnabled = true, bool lintStrict = false,
            Action<bool> rankChanged = null, Action<bool> hoverChanged = null,
            Action<bool> snippetsChanged = null, Action<bool> lintChanged = null,
            Action<bool> lintStrictChanged = null,
            SqlAiSettingsCard ai = null)
        {
            _echoChanged = echoChanged;
            _completionChanged = completionChanged;
            _fontChanged = fontChanged;
            _fontFamily = NormalizeFamily(fontFamily);
            _fontSize = ClampSize(fontSize);

            Title = "SQL 设置";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            Background = WpfSettings.SubWindowBg;

            var chrome = new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(0),
                GlassFrameThickness = new Thickness(1),   // 无边框窗也要系统投影（主程序设置窗同款）
                UseAeroCaptionButtons = false,
            };
            WindowChrome.SetWindowChrome(this, chrome);

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _captionTitle = new TextBlock
            {
                Text = "SQL 设置",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = WpfSettings.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var caption = new Grid { Background = Brushes.Transparent };
            caption.Children.Add(_captionTitle);
            var closeBtn = MakeCaptionCloseButton();
            closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
            closeBtn.VerticalAlignment = VerticalAlignment.Center;
            closeBtn.Margin = new Thickness(0, 0, 10, 0);
            caption.Children.Add(closeBtn);
            caption.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;
                if (closeBtn.IsMouseOver) return;   // 关闭钮上的按下留给它自己（DragMove 模态环会吞掉点击）
                try { DragMove(); } catch { }
            };
            Grid.SetRow(caption, 0);
            root.Children.Add(caption);

            // ── 内容：编辑器卡片（字体族/字号/预览）+ 行为卡片（回显/内置补全）──
            var content = new StackPanel { Margin = new Thickness(18, 2, 18, 0) };

            content.Children.Add(MakeSectionLabel("编辑器", top: 0));

            var fontPicker = BuildFontPicker();
            var sizeStepper = BuildSizeStepper(out _sizeSlider);

            var editorCard = MakeCard(
                MakeRow("字体类型", fontPicker, separator: true),
                MakeRow("字号", sizeStepper, separator: false));

            _previewText = new TextBlock
            {
                Text = "SELECT TOP (100) *\nFROM dbo.Orders\nWHERE Status = N'open'",
                FontFamily = new FontFamily(_fontFamily),
                FontSize = _fontSize,
                Foreground = WpfSettings.TextPrimary,
                TextWrapping = TextWrapping.NoWrap,
                IsHitTestVisible = false,
            };
            var preview = new Border
            {
                Background = WpfSettings.SubWindowBg,
                BorderBrush = WpfSettings.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(16, 2, 16, 14),
                Child = _previewText,
            };
            ((StackPanel)editorCard.Child).Children.Add(preview);
            content.Children.Add(editorCard);

            content.Children.Add(MakeSectionLabel("行为", top: 4));
            _echoSwitch = new SqlSwitch(echo);
            _echoSwitch.Toggled += on => { var h = _echoChanged; if (h != null) h(on); };
            _completionSwitch = new SqlSwitch(completion);
            _completionSwitch.Toggled += on => { var h = _completionChanged; if (h != null) h(on); };
            content.Children.Add(MakeCard(
                MakeRow("回显", _echoSwitch, separator: true),
                MakeRow("内置补全", _completionSwitch, separator: false)));

            // 补全增强（2026-11-07）：逐项开关，默认全开但静态检查只跑 SP001 Info + SP003 Warning
            content.Children.Add(MakeSectionLabel("补全增强", top: 4));
            var rankSwitch = new SqlSwitch(rankByUsage);
            rankSwitch.Toggled += on => { var h = rankChanged; if (h != null) h(on); };
            _rankSwitch = rankSwitch;
            var hoverSwitch = new SqlSwitch(hoverInfo);
            hoverSwitch.Toggled += on => { var h = hoverChanged; if (h != null) h(on); };
            _hoverSwitch = hoverSwitch;
            var snippetSwitch = new SqlSwitch(snippetsEnabled);
            snippetSwitch.Toggled += on => { var h = snippetsChanged; if (h != null) h(on); };
            _snippetSwitch = snippetSwitch;
            var lintSwitch = new SqlSwitch(lintEnabled);
            lintSwitch.Toggled += on => { var h = lintChanged; if (h != null) h(on); };
            _lintSwitch = lintSwitch;
            var strictSwitch = new SqlSwitch(lintStrict);
            strictSwitch.Toggled += on => { var h = lintStrictChanged; if (h != null) h(on); };
            _strictSwitch = strictSwitch;
            content.Children.Add(MakeCard(
                MakeRow("常用对象优先", rankSwitch, separator: true),
                MakeRow("悬停信息", hoverSwitch, separator: true),
                MakeRow("代码片段", snippetSwitch, separator: true),
                MakeRow("静态检查", lintSwitch, separator: true),
                MakeRow("严格检查（未限定列/歧义列）", strictSwitch, separator: false)));

            // AI 增强（F7，2026-11-07）：默认关；宿主无可用模型通道=整卡禁用并提示
            if (ai != null)
            {
                _aiCardInfo = ai;
                content.Children.Add(MakeSectionLabel("AI 增强", top: 4));
                _aiChoices = ai.Models ?? new List<SqlAiModelChoice>();
                _aiModelKey = ai.ModelKey;
                _aiModelVariant = ai.ModelVariant;
                _aiSwitch = new SqlSwitch(ai.Enabled);
                _aiSwitch.Toggled += on => { var h = ai.EnabledChanged; if (h != null) h(on); };
                _aiThinkSwitch = new SqlSwitch(ai.DisableThinking);
                _aiThinkSwitch.Toggled += on => { var h = ai.ThinkingChanged; if (h != null) h(on); };
                _aiModelPicker = BuildAiModelPicker(ai);
                var aiRows = new List<FrameworkElement>
                {
                    MakeRow("自动行内续写（打字停顿后）", _aiSwitch, separator: true),
                    MakeRow("续写模型", _aiModelPicker, separator: true),
                    MakeRow("禁思考", _aiThinkSwitch, separator: true),
                    MakeNoteRow(ai.Available
                        ? "开启后打字停顿会把 SQL 文本与对象名发送到模型端点（不含连接串 / 密码）；建议只作为幽灵提示，执行前请自行确认"
                        : "⚠ 宿主没有可用的模型通道——AI 功能不可用", ai.Available),
                };
                if (!string.IsNullOrEmpty(ai.FallbackHint))
                    aiRows.Add(MakeNoteRow(ai.FallbackHint, false));
                _aiCard = MakeCard(aiRows.ToArray());
                _aiCard.IsEnabled = ai.Available;
                _aiCard.Opacity = ai.Available ? 1.0 : 0.55;
                content.Children.Add(_aiCard);
            }

            // 小屏防溢出：内容区可滚动（固定宽 560 + 多卡片在低分辨率下会超出工作区）
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 620,
                Content = content,
            };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            var hint = new TextBlock
            {
                Text = "更改即时生效",
                FontSize = 11,
                Foreground = WpfSettings.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(18, 2, 18, 12),
            };
            Grid.SetRow(hint, 2);
            root.Children.Add(hint);

            Content = root;

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        }

        /// <summary>跨面板设置同步（FeatureChanged 广播来源）：静默置位，不触发回调/回写。</summary>
        internal void SyncFeatures(bool completion, bool rank, bool hover, bool snippets, bool lint, bool strict)
        {
            _completionSwitch.SetOnSilent(completion);
            _rankSwitch.SetOnSilent(rank);
            _hoverSwitch.SetOnSilent(hover);
            _snippetSwitch.SetOnSilent(snippets);
            _lintSwitch.SetOnSilent(lint);
            _strictSwitch.SetOnSilent(strict);
        }

        /// <summary>AI 设置跨面板同步（开关/模型/禁思考；静默不回写）。</summary>
        internal void SyncAi(bool enabled, string modelKey, string modelVariant, bool disableThinking)
        {
            if (_aiSwitch != null) _aiSwitch.SetOnSilent(enabled);
            if (_aiThinkSwitch != null) _aiThinkSwitch.SetOnSilent(disableThinking);
            _aiModelKey = modelKey;
            _aiModelVariant = modelVariant;
            RefreshAiModelLabel();
        }

        // ── AI 模型选择（可点击框 + 菜单；不用系统 ComboBox——暗色下白底浅字不可读）──

        private Border BuildAiModelPicker(SqlAiSettingsCard ai)
        {
            _aiModelLabel = new TextBlock
            {
                FontSize = 12,
                Foreground = WpfSettings.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 210,
            };
            var chevron = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 1,1 L 4,4.5 L 7,1"),
                Stroke = WpfSettings.TextSecondary,
                StrokeThickness = 1.3,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _aiModelLabel.Margin = new Thickness(6, 0, 2, 0);
            grid.Children.Add(_aiModelLabel);
            var arrow = new Border
            {
                Width = 22,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = chevron,
            };
            arrow.MouseEnter += (s, e) => arrow.Background = WpfSettings.ListHover;
            arrow.MouseLeave += (s, e) => arrow.Background = Brushes.Transparent;
            Grid.SetColumn(arrow, 1);
            grid.Children.Add(arrow);
            var host = new Border
            {
                Width = 240,
                Height = 26,
                Background = WpfSettings.InputBg,
                BorderBrush = WpfSettings.InputBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = grid,
            };
            host.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                var menu = new ContextMenu();
                var follow = new MenuItem { Header = "跟随会话" };
                follow.Click += (s2, e2) => SetAiModel(null, null, ai);
                menu.Items.Add(follow);
                if (_aiChoices != null)
                {
                    foreach (var c in _aiChoices)
                    {
                        var item = new MenuItem { Header = c.Label };
                        var picked = c;
                        item.Click += (s2, e2) => SetAiModel(picked.Key, picked.Variant, ai);
                        menu.Items.Add(item);
                    }
                }
                menu.PlacementTarget = host;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            };
            RefreshAiModelLabel();
            return host;
        }

        private void SetAiModel(string key, string variant, SqlAiSettingsCard ai)
        {
            _aiModelKey = key;
            _aiModelVariant = variant;
            RefreshAiModelLabel();
            var h = ai != null ? ai.ModelChanged : null;
            if (h != null) h(key, variant);
        }

        private void RefreshAiModelLabel()
        {
            if (_aiModelLabel == null) return;
            if (string.IsNullOrEmpty(_aiModelKey)) { _aiModelLabel.Text = "跟随会话"; return; }
            SqlAiModelChoice hit = null;
            if (_aiChoices != null)
            {
                foreach (var c in _aiChoices)
                {
                    if (string.Equals(c.Key, _aiModelKey, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(c.Variant ?? "", _aiModelVariant ?? "", StringComparison.OrdinalIgnoreCase))
                    { hit = c; break; }
                }
            }
            _aiModelLabel.Text = hit != null ? hit.Label : _aiModelKey;
        }

        // ── 卡片/行构件（主程序设置窗 FluentGroupCard/FluentRow 的插件侧等价面）──

        private static TextBlock MakeSectionLabel(string text, double top)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = WpfSettings.TextSecondary,
                Margin = new Thickness(2, top, 2, 8),
            };
        }

        private static Border MakeCard(params FrameworkElement[] rows)
        {
            var stack = new StackPanel();
            foreach (var row in rows) stack.Children.Add(row);
            return new Border
            {
                Background = WpfSettings.CardBg,
                BorderBrush = WpfSettings.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 0, 12),
                Child = stack,
            };
        }

        /// <summary>整宽提示行（卡片内；warn=false 用次级文字色）。</summary>
        private static TextBlock MakeNoteRow(string text, bool normal)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = normal ? WpfSettings.TextTertiary : WpfSettings.Warning,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(16, 2, 16, 10),
            };
        }

        private static Grid MakeRow(string label, UIElement right, bool separator)
        {
            var grid = new Grid { MinHeight = 44 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var text = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = WpfSettings.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 16, 0),
            };
            var host = new ContentControl
            {
                Content = right,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 6, 16, 6),
            };
            Grid.SetColumn(host, 1);
            grid.Children.Add(text);
            grid.Children.Add(host);
            if (separator)
            {
                grid.Children.Add(new Border
                {
                    Height = 1,
                    Background = WpfSettings.Divider,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(16, 0, 0, 0),
                });
            }
            return grid;
        }

        private static Border MakeCaptionCloseButton()
        {
            var icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 0,0 L 10,10 M 10,0 L 0,10"),
                Stroke = WpfSettings.TextPrimary,
                StrokeThickness = 1.3,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var btn = new Border
            {
                Width = 28,
                Height = 24,
                CornerRadius = new CornerRadius(4),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = icon,
            };
            btn.MouseEnter += (s, e) => { btn.Background = WpfSettings.DangerRed; icon.Stroke = Brushes.White; };
            btn.MouseLeave += (s, e) => { btn.Background = Brushes.Transparent; icon.Stroke = WpfSettings.TextPrimary; };
            btn.MouseLeftButtonUp += (s, e) => { e.Handled = true; Window.GetWindow(btn)?.Close(); };
            return btn;
        }

        // ── 字体选择（可编辑输入框 + ▾ 预设菜单）：不用系统 ComboBox——暗色主题下其白底浅字不可读 ──

        private FrameworkElement BuildFontPicker()
        {
            var host = new Border
            {
                Width = 240,
                Height = 26,
                Background = WpfSettings.InputBg,
                BorderBrush = WpfSettings.InputBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _fontBox = new TextBox
            {
                Text = _fontFamily,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = WpfSettings.TextPrimary,
                CaretBrush = WpfSettings.AccentBrush,
                SelectionBrush = WpfSettings.SelectionBg,
                FontSize = 12,
                Padding = new Thickness(6, 0, 2, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "编辑器字体（可输入已安装字体名）",
            };
            _fontBox.LostKeyboardFocus += (s, e) => CommitFont();
            _fontBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; CommitFont(); }
                else if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            };
            var chevron = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 1,1 L 4,4.5 L 7,1"),
                Stroke = WpfSettings.TextSecondary,
                StrokeThickness = 1.3,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var arrowBtn = new Border
            {
                Width = 22,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = chevron,
            };
            arrowBtn.MouseEnter += (s, e) => arrowBtn.Background = WpfSettings.ListHover;
            arrowBtn.MouseLeave += (s, e) => arrowBtn.Background = Brushes.Transparent;
            var menu = new ContextMenu();
            foreach (var name in FontPresets)
            {
                var item = new MenuItem { Header = name };
                item.Click += (s, e) => { var picked = (string)((MenuItem)s).Header; _fontBox.Text = picked; _fontBox.CaretIndex = picked.Length; CommitFont(); };
                menu.Items.Add(item);
            }
            arrowBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                menu.PlacementTarget = host;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            };
            Grid.SetColumn(arrowBtn, 1);
            grid.Children.Add(_fontBox);
            grid.Children.Add(arrowBtn);
            host.Child = grid;
            return host;
        }

        // ── 字号步进条（主程序设置页滑块同款：− 滑杆 + 数值）──

        private FrameworkElement BuildSizeStepper(out Slider slider)
        {
            var host = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var minus = new TextBlock
            {
                Text = "−", FontSize = 14, FontWeight = FontWeights.Bold, Width = 18,
                Foreground = WpfSettings.TextSecondary, Cursor = Cursors.Hand,
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var localSlider = new Slider
            {
                Minimum = 9, Maximum = 28, Value = _fontSize,
                Width = 150, TickFrequency = 0.5, IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0),
            };
            var plus = new TextBlock
            {
                Text = "+", FontSize = 14, FontWeight = FontWeights.Bold, Width = 18,
                Foreground = WpfSettings.TextSecondary, Cursor = Cursors.Hand,
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var localValue = new TextBlock
            {
                FontFamily = new FontFamily("Consolas"), FontSize = 12,
                Foreground = WpfSettings.TextPrimary, Width = 40,
                TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Text = FormatSize(_fontSize),
            };
            minus.MouseLeftButtonDown += (s, e) => localSlider.Value = Math.Max(localSlider.Minimum, localSlider.Value - 0.5);
            plus.MouseLeftButtonDown += (s, e) => localSlider.Value = Math.Min(localSlider.Maximum, localSlider.Value + 0.5);
            localSlider.ValueChanged += (s, e) =>
            {
                localValue.Text = FormatSize(localSlider.Value);
                _fontSize = localSlider.Value;
                ApplyPreview();
                var h = _fontChanged;
                if (h != null) h(_fontFamily, _fontSize);
            };
            host.Children.Add(minus);
            host.Children.Add(localSlider);
            host.Children.Add(plus);
            host.Children.Add(localValue);
            slider = localSlider;
            return host;
        }

        private static string FormatSize(double v) { return v.ToString("0.#"); }

        private static string NormalizeFamily(string family)
        {
            return string.IsNullOrWhiteSpace(family) ? "Consolas" : family.Trim();
        }

        private static double ClampSize(double size)
        {
            if (double.IsNaN(size) || size < 9) return 9;
            return size > 28 ? 28 : size;
        }

        private void CommitFont()
        {
            var typed = _fontBox.Text;
            if (string.IsNullOrWhiteSpace(typed)) { _fontBox.Text = _fontFamily; return; }
            typed = typed.Trim();
            if (string.Equals(typed, _fontFamily, StringComparison.Ordinal)) return;
            _fontFamily = typed;
            ApplyPreview();
            var h = _fontChanged;
            if (h != null) h(_fontFamily, _fontSize);
        }

        private void ApplyPreview()
        {
            if (_previewText == null) return;
            try { _previewText.FontFamily = new FontFamily(_fontFamily); } catch { }
            _previewText.FontSize = _fontSize;
        }

        // ── 探针（--sqlpaneprobe / NUnit）：不依赖显示路径即可读写各行状态 ──

        internal bool GuiTestEchoOn { get { return _echoSwitch.IsOn; } }
        internal bool GuiTestCompletionOn { get { return _completionSwitch.IsOn; } }
        internal string GuiTestFontFamily { get { return _fontFamily; } }
        internal double GuiTestFontSize { get { return _fontSize; } }
        internal string GuiTestCaption { get { return _captionTitle.Text; } }
        internal string GuiTestPreviewSample
        {
            get { return _previewText.Text + "|" + _previewText.FontFamily.Source + "|" + FormatSize(_previewText.FontSize); }
        }

        internal void GuiTestSetEcho(bool on) { _echoSwitch.SetOn(on); }
        internal void GuiTestSetCompletion(bool on) { _completionSwitch.SetOn(on); }
        internal void GuiTestSetFont(string family, double size)
        {
            _fontBox.Text = family;
            _sizeSlider.Value = ClampSize(size);
            CommitFont();
        }

        // AI 卡（F7）：存在性/开关态/可用性/模型显示/操作
        internal bool GuiTestHasAiCard { get { return _aiCard != null; } }
        internal bool GuiTestAiOn { get { return _aiSwitch != null && _aiSwitch.IsOn; } }
        internal bool GuiTestAiAvailable { get { return _aiCard != null && _aiCard.IsEnabled; } }
        internal bool GuiTestAiThinking { get { return _aiThinkSwitch != null && _aiThinkSwitch.IsOn; } }
        internal string GuiTestAiModelLabel { get { return _aiModelLabel != null ? _aiModelLabel.Text : ""; } }
        internal void GuiTestSetAi(bool on) { if (_aiSwitch != null) _aiSwitch.SetOn(on); }
        internal void GuiTestSetAiThinking(bool on) { if (_aiThinkSwitch != null) _aiThinkSwitch.SetOn(on); }
        internal void GuiTestPickAiModel(string key, string variant) { SetAiModel(key, variant, _aiCardInfo); }
    }

    /// <summary>AI 模型清单项（F7；纯字符串——宿主契约类型只出现在 SqlPane 的隔离方法里）。</summary>
    internal sealed class SqlAiModelChoice
    {
        internal string Label;
        internal string Key;
        internal string Variant;
    }

    /// <summary>AI 设置卡数据与回调（SqlPane 组装；弹窗不接触宿主 LLM 契约类型）。</summary>
    internal sealed class SqlAiSettingsCard
    {
        internal bool Enabled;
        internal bool Available;
        internal List<SqlAiModelChoice> Models;
        internal string ModelKey;
        internal string ModelVariant;
        internal bool DisableThinking = true;
        internal string FallbackHint;
        internal Action<bool> EnabledChanged;
        internal Action<string, string> ModelChanged;
        internal Action<bool> ThinkingChanged;
    }

    /// <summary>设置弹窗开关（主程序 FluentSwitch 的插件侧等价面）：40×22 圆端轨道+白圆钮，
    /// 开=强调蓝；点击即翻，翻完回调。</summary>
    internal sealed class SqlSwitch : Border
    {
        private const double TrackWidth = 40;
        private const double TrackHeight = 22;
        private const double KnobSize = 16;
        private static readonly Brush TrackOff = Freeze(Color.FromRgb(0x9A, 0x99, 0x96));

        private readonly Border _track;
        private readonly TranslateTransform _knobShift = new TranslateTransform();
        private bool _on;

        public event Action<bool> Toggled;

        public SqlSwitch(bool on)
        {
            Width = TrackWidth;
            Height = TrackHeight;
            CornerRadius = new CornerRadius(TrackHeight / 2);
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;
            _track = new Border
            {
                Width = TrackWidth,
                Height = TrackHeight,
                CornerRadius = new CornerRadius(TrackHeight / 2),
            };
            var knob = new Border
            {
                Width = KnobSize,
                Height = KnobSize,
                CornerRadius = new CornerRadius(KnobSize / 2),
                Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0),
                RenderTransform = _knobShift,
                Effect = new DropShadowEffect
                {
                    BlurRadius = 3, ShadowDepth = 1, Opacity = 0.25,
                    Color = Colors.Black, Direction = 270,
                },
            };
            var grid = new Grid();
            grid.Children.Add(_track);
            grid.Children.Add(knob);
            Child = grid;
            _on = on;
            Paint(animate: false);
            MouseLeftButtonUp += (s, e) => { e.Handled = true; SetOn(!_on); };
        }

        public bool IsOn { get { return _on; } }

        public void SetOn(bool on, bool animate = true)
        {
            if (on == _on) return;
            _on = on;
            Paint(animate);
            var h = Toggled;
            if (h != null) h(on);
        }

        /// <summary>静默置位（跨面板同步用）：只改视觉不发 Toggled，防回写循环。</summary>
        public void SetOnSilent(bool on)
        {
            if (on == _on) return;
            _on = on;
            Paint(animate: false);
        }

        private void Paint(bool animate)
        {
            _track.Background = _on ? WpfSettings.AccentBrush : TrackOff;
            double target = _on ? TrackWidth - KnobSize - 6 : 0;
            if (!animate)
            {
                _knobShift.BeginAnimation(TranslateTransform.XProperty, null);
                _knobShift.X = target;
                return;
            }
            _knobShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation
            {
                To = target,
                Duration = TimeSpan.FromMilliseconds(90),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }

        private static Brush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }
}

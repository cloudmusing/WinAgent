using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace WinAgent.ChatWpf.UI
{
    public sealed class ChatInputBar : UserControl
    {
        private static readonly Brush AccentBrush =
            new SolidColorBrush(Color.FromRgb(0x00, 0x71, 0xE3));
        private static readonly Brush StopBrush =
            new SolidColorBrush(Color.FromRgb(0xE1, 0x3D, 0x3D));
        private static readonly Brush PlaceholderBrush =
            new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93));
        private static readonly Brush TextBrush =
            new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F));
        private static readonly Brush CardBorderBrush =
            new SolidColorBrush(Color.FromRgb(0xE5, 0xE5, 0xE5));
        private static readonly Brush SeparatorBrush =
            new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0));
        private static readonly Brush IconGrey =
            new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55));
        private static readonly Brush ToolButtonFill = Brushes.Transparent;
        private static readonly Brush ToolButtonHoverFill =
            new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xED));
        private static readonly Brush LensButtonFill =
            new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF5));
        private static readonly Brush LensButtonHoverFill =
            new SolidColorBrush(Color.FromRgb(0xE1, 0xE3, 0xE8));

        private const string PlaceholderText = "输入消息...";

        private readonly TextBox _textBox;
        private readonly Path _sendGlyph;
        private readonly Button _sendButton;
        private readonly Border _inputCard;
        private readonly Grid _root;
        private readonly Grid _floatPanel;
        private readonly Button _lensRing;
        private readonly Path _lensRingGlyph;
        private readonly Button _newConvBtn;
        private readonly Button _historyBtn;
        private readonly Button _vbeBtn;
        private readonly Button _settingsBtn;
        private readonly Button _modelPill;
        private readonly Path _modelIcon;

        private bool _isRunning;
        private bool _hasPlaceholder = true;
        private bool _isExpanded = true;
        private bool _isFocused;

        // Per-instance brush/effect so we can animate them on focus. Must not
        // reuse the static CardBorderBrush (animating a frozen/shared instance
        // would mutate it globally).
        private static readonly Color IdleBorderColor = Color.FromRgb(0xE5, 0xE5, 0xE5);
        private readonly SolidColorBrush _cardBorder = new SolidColorBrush(IdleBorderColor);
        private readonly DropShadowEffect _cardShadow = new DropShadowEffect
        {
            Color = Colors.Black,
            Direction = 270,
            ShadowDepth = 2,
            BlurRadius = 12,
            Opacity = 0.10
        };

        /// <summary>Whether the input card is currently expanded.</summary>
        public bool IsExpanded => _isExpanded;

        public event Action<string>? SendRequested;
        public event Action? StopRequested;
        public event Action<bool>? ExpandedChanged;
        public event Action? NewChatRequested;
        public event Action? HistoryRequested;
        public event Action? VbeToggleRequested;
        public event Action? SettingsRequested;
        public event Action? ModelMenuRequested;
        public event Action? ReservedBottomSpaceChanged;

        public ChatInputBar()
        {
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            _textBox = new TextBox
            {
                AcceptsReturn = false,
                TextWrapping = TextWrapping.Wrap,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = PlaceholderBrush,
                FontSize = 13.5,
                FontFamily = new FontFamily("Microsoft YaHei"),
                Padding = new Thickness(2, 4, 2, 2),
                MinHeight = 24,
                MaxLines = 6,
                CaretBrush = TextBrush,
                Text = PlaceholderText,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            TextOptions.SetTextFormattingMode(_textBox, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(_textBox, TextRenderingMode.ClearType);
            _textBox.GotFocus += (_, __) => { ClearPlaceholder(); SetFocused(true); };
            _textBox.LostFocus += (_, __) => { SetPlaceholder(); SetFocused(false); };
            _textBox.PreviewKeyDown += OnPreviewKeyDown;

            _sendGlyph = new Path
            {
                Stroke = Brushes.White,
                StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.None,
                Width = 9,
                Height = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Data = Geometry.Parse("M 1.5 5 L 5 1.5 L 8.5 5 M 5 1.5 L 5 8.5")
            };

            _sendButton = new Button
            {
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 5),
                BorderThickness = new Thickness(0),
                Background = AccentBrush,
                Cursor = Cursors.Hand,
                Focusable = false,
                FocusVisualStyle = null,
                VerticalAlignment = VerticalAlignment.Bottom,
                Content = _sendGlyph
            };
            ApplyRoundButtonTemplate(_sendButton);
            _sendButton.Click += (_, __) => OnSendOrStop();

            var leftIcons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            // Icon geometry sourced from Lucide (ISC license), 24x24 coordinate space.
            _newConvBtn = MakeIconButton("M3 8h10 M8 3v10", Stretch.None); // �?新建对话 (16坐标，不缩放)
            _historyBtn = MakeIconButton("M12 4a8 8 0 1 1 0 16a8 8 0 1 1 0-16z M12 12V7 M12 12l3.5 2"); // 历史(4点整时钟)
            _vbeBtn = MakeIconButton("M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z M9.5 11l2.5 4 2.5-4"); // 盾牌+V VBA压制
            _settingsBtn = MakeIconButton("M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z M12 15a3 3 0 1 1 0-6 3 3 0 0 1 0 6z"); // 齿轮 设置
            _newConvBtn.Click += (_, __) => NewChatRequested?.Invoke();
            _historyBtn.Click += (_, __) => HistoryRequested?.Invoke();
            _vbeBtn.Click += (_, __) => VbeToggleRequested?.Invoke();
            _settingsBtn.Click += (_, __) => SettingsRequested?.Invoke();

            // Tooltips (shown on hover) �?plain strings, Chinese to match the
            // rest of the chat UI (ChatWpf doesn't use the Lang service).
            _newConvBtn.ToolTip = MakeTip("新建对话");
            _historyBtn.ToolTip = MakeTip("历史会话");
            _vbeBtn.ToolTip = MakeTip("VBA弹窗压制");
            _settingsBtn.ToolTip = MakeTip("设置");

            foreach (var button in new[] { _newConvBtn, _historyBtn, _vbeBtn, _settingsBtn })
            {
                button.Margin = new Thickness(1, 0, 1, 0);
                leftIcons.Children.Add(button);
            }

            // Compact model selector icon �?a "sparkle" (�?, the de-facto
            // industry symbol for an AI/model entry point (Apple Intelligence,
            // Notion AI, Gemini, etc.). Uniform grey to match the other toolbar
            // icon buttons. The model name is shown only in the popup.
            _modelIcon = new Path
            {
                // Lucide "sparkle": a 4-point star, stroked outline style.
                Data = Geometry.Parse("M 12 3 L 13.6 10.4 L 21 12 L 13.6 13.6 L 12 21 L 10.4 13.6 L 3 12 L 10.4 10.4 Z"),
                Fill = Brushes.Transparent,
                Stroke = IconGrey,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.Uniform,
                Width = 14,
                Height = 14,
                VerticalAlignment = VerticalAlignment.Center
            };
            // Compact model selector: just the sparkle icon, no chevron �?keeps it
            // a plain icon button identical to the other toolbar icon buttons.
            _modelPill = new Button
            {
                Width = 25,
                Height = 25,
                Padding = new Thickness(0),
                Margin = new Thickness(1, 0, 1, 0),
                BorderThickness = new Thickness(0),
                Background = ToolButtonFill,
                Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
                Content = _modelIcon,
                Cursor = Cursors.Hand,
                Focusable = false,
                FocusVisualStyle = null,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            TextOptions.SetTextFormattingMode(_modelPill, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(_modelPill, TextRenderingMode.ClearType);
            ApplyIconButtonTemplate(_modelPill);
            _modelPill.Click += (_, __) => ModelMenuRequested?.Invoke();
            _modelPill.ToolTip = "大模型";
            ToolTipService.SetPlacement(_modelPill, PlacementMode.Top);
            ToolTipService.SetInitialShowDelay(_modelPill, 200);
            leftIcons.Children.Add(_modelPill);

            var toolbar = new Grid { Height = 31 };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(leftIcons, 0);
            leftIcons.Margin = new Thickness(2, 0, 0, 0);
            toolbar.Children.Add(leftIcons);

            var cardGrid = new Grid();
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.Margin = new Thickness(12, 7, 12, 0);

            Grid.SetRow(_textBox, 0);
            cardGrid.Children.Add(_textBox);

            var sep = new Border
            {
                Background = SeparatorBrush,
                Margin = new Thickness(0, 6, 0, 0),
                Height = 1
            };
            Grid.SetRow(sep, 1);
            cardGrid.Children.Add(sep);

            Grid.SetRow(toolbar, 2);
            cardGrid.Children.Add(toolbar);

            _inputCard = new Border
            {
                Background = Brushes.White,
                BorderBrush = _cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(17),
                Effect = _cardShadow,
                Child = cardGrid
            };

            _lensRingGlyph = new Path
            {
                Stroke = IconGrey,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.None,
                Width = 12,
                Height = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Data = Geometry.Parse("M 3 4 L 6 8 L 9 4"),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(180)
            };
            _lensRing = new Button
            {
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 5, 0, 0),
                BorderThickness = new Thickness(0),
                Background = LensButtonFill,
                Cursor = Cursors.Hand,
                Focusable = false,
                FocusVisualStyle = null,
                VerticalAlignment = VerticalAlignment.Top,
                Content = _lensRingGlyph
            };
            ApplyLensButtonTemplate(_lensRing);
            _lensRing.Click += (_, __) => ToggleExpanded();

            // Float panel as a Grid that stretches over the whole card height:
            // lens ring anchored 6px below the top edge, send button 6px above
            // the bottom edge �?symmetric. Two rows with a flexible spacer keep
            // them from overlapping when the card collapses (panel shrinks).
            _floatPanel = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 0, 4, 0)
            };
            _floatPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });       // lens ring (top)
            _floatPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // spacer
            _floatPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });       // send (bottom)
            Grid.SetRow(_lensRing, 0);
            Grid.SetRow(_sendButton, 2);
            _floatPanel.Children.Add(_lensRing);
            _floatPanel.Children.Add(_sendButton);

            _root = new Grid();
            _root.Children.Add(_inputCard);
            _root.Children.Add(_floatPanel);

            Content = _root;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Bottom;
            Loaded += (_, __) => ReservedBottomSpaceChanged?.Invoke();
            SizeChanged += (_, __) => ReservedBottomSpaceChanged?.Invoke();

            UpdateActionButtonVisibility();
        }

        public void SetRunning(bool running)
        {
            if (_isRunning == running) return;
            _isRunning = running;
            UpdateSendGlyph();
            UpdateActionButtonVisibility();
            if (running && _isExpanded)
                SetExpanded(false);
            ReservedBottomSpaceChanged?.Invoke();
        }

        public new void Focus()
        {
            _textBox.Focus();
            Keyboard.Focus(_textBox);
        }

        public void SetPlaceholder(string text)
        {
            if (_hasPlaceholder)
                _textBox.Text = text;
        }

        public void SetModelName(string? name, Color tierColor)
        {
            // The pill only shows a uniform-grey icon; the tooltip carries the
            // current model name so the selection is discoverable on hover.
            var display = string.IsNullOrEmpty(name) ? "妯″瀷" : ShortenModelName(name);
            _modelPill.ToolTip = MakeTip(display);
        }

        /// <summary>把长模型 ID 压缩成简短显示名，适配有限�?pill 宽度�?/summary>
        private static string ShortenModelName(string id)
        {
            var s = id.Trim();

            // 1) 去掉 Ollama 参数量后缀 ":671b" / ":latest" �?
            var colon = s.IndexOf(':');
            if (colon > 0) s = s.Substring(0, colon);

            // 2) 去掉日期后缀 -20241022 / -2024-05-13
            s = Regex.Replace(s, @"-\d{4}-\d{2}-\d{2}$", "");
            s = Regex.Replace(s, @"-\d{8}$", "");

            // 3) 常见厂商规范化：deepseek-v4-flash -> DeepSeek V4 Flash
            s = Regex.Replace(s, @"^deepseek[-_]?v?(\d)", "DeepSeek V$1", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^glm[-_]?", "GLM ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^gpt[-_]?", "GPT ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^claude[-_]?", "Claude ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^qwen[-_]?", "Qwen ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^o1[-_]?", "o1 ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^o3[-_]?", "o3 ", RegexOptions.IgnoreCase);

            // 4) 分隔符规整，首字母大�?
            s = s.Replace('-', ' ').Replace('_', ' ');
            s = Regex.Replace(s.ToLowerInvariant(), @"\b\w", m => m.Value.ToUpper());
            // 保留厂商名连写：DeepSeek / GLM / GPT
            s = Regex.Replace(s, @"\bDeepseek\b", "DeepSeek");
            s = Regex.Replace(s, @"\bGlm\b", "GLM");
            s = Regex.Replace(s, @"\bGpt\b", "GPT");

            // 5) 兜底：仍过长则尾部省�?
            return s.Length > 20 ? s.Substring(0, 19) + "..." : s;
        }

        public void SetVbeSuppression(bool enabled)
        {
            var icon = (Path)_vbeBtn.Content;
            icon.Stroke = enabled ? AccentBrush : IconGrey;
            _vbeBtn.Background = ToolButtonFill;
        }

        public void HandleHostEnter(bool insertLineBreak)
        {
            if (insertLineBreak)
            {
                InsertLineBreak();
                return;
            }

            if (_isRunning) return;
            OnSendOrStop();
        }

        public Rect GetHistoryButtonBounds() => GetElementBounds(_historyBtn);
        public Rect GetSettingsButtonBounds() => GetElementBounds(_settingsBtn);
        public Rect GetModelButtonBounds() => GetElementBounds(_modelPill);

        public double GetReservedBottomSpace()
        {
            if (!_isExpanded)
                return 0;

            return _inputCard.ActualHeight > 0 ? _inputCard.ActualHeight : 96;
        }

        private void OnSendOrStop()
        {
            if (_isRunning)
            {
                StopRequested?.Invoke();
                return;
            }

            ClearPlaceholder();
            var text = _textBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(text)) return;
            _textBox.Clear();
            SendRequested?.Invoke(text);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            HandleSendKey(e);
        }

        private void InsertLineBreak()
        {
            ClearPlaceholder();
            var selectionStart = _textBox.SelectionStart;
            _textBox.SelectedText = Environment.NewLine;
            _textBox.SelectionStart = selectionStart + Environment.NewLine.Length;
            _textBox.SelectionLength = 0;
        }

        private void HandleSendKey(KeyEventArgs e)
        {
            if (e.Handled) return;

            if (!IsSendKey(e)) return;

            e.Handled = true;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                InsertLineBreak();
                return;
            }

            if (_isRunning) return;

            OnSendOrStop();
        }

        private static bool IsSendKey(KeyEventArgs e)
        {
            var key = e.Key;
            if (key == Key.System)
                key = e.SystemKey;
            else if (key == Key.ImeProcessed)
                key = e.ImeProcessedKey;
            else if (key == Key.DeadCharProcessed)
                key = e.DeadCharProcessedKey;

            return key == Key.Enter || key == Key.Return || key == Key.LineFeed;
        }

        private void SetPlaceholder()
        {
            if (string.IsNullOrEmpty(_textBox.Text))
            {
                _textBox.Text = PlaceholderText;
                _textBox.Foreground = PlaceholderBrush;
                _hasPlaceholder = true;
            }
        }

        private void ClearPlaceholder()
        {
            if (_hasPlaceholder)
            {
                _textBox.Text = string.Empty;
                _textBox.Foreground = TextBrush;
                _hasPlaceholder = false;
            }
        }

        private void UpdateSendGlyph()
        {
            if (_isRunning)
            {
                _sendGlyph.Width = 7;
                _sendGlyph.Height = 7;
                _sendGlyph.Data = Geometry.Parse("M 1 1 L 1 7 L 7 7 L 7 1 Z");
                _sendGlyph.Fill = Brushes.White;
                _sendButton.Background = StopBrush;
            }
            else
            {
                _sendGlyph.Width = 9;
                _sendGlyph.Height = 9;
                _sendGlyph.Data = Geometry.Parse("M 1.5 5 L 5 1.5 L 8.5 5 M 5 1.5 L 5 8.5");
                _sendGlyph.Fill = null;
                _sendButton.Background = AccentBrush;
            }
        }

        /// <summary>
        /// 聚焦视觉：点击输入框后，输入卡片边框淡入为蓝色，并叠加一圈柔和的蓝色
        /// 外发光阴影，营造"线框聚焦"反馈（类似 macOS 搜索框 / ChatGPT 输入框）。
        /// 离焦时平滑回到默认的浅灰边框 + 黑色淡阴影。
        /// </summary>
        private void SetFocused(bool focused)
        {
            if (_isFocused == focused) return;
            _isFocused = focused;

            var duration = TimeSpan.FromMilliseconds(160);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            // 边框颜色平滑过渡：浅灰 ⇄ Accent 蓝
            var borderColor = focused ? Color.FromRgb(0x00, 0x71, 0xE3) : IdleBorderColor;
            _cardBorder.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(borderColor, duration) { EasingFunction = ease });

            // 阴影：聚焦时收紧到 0 偏移、加深不透明度并染成蓝色 → 环绕光晕；
            // 离焦时回到默认的向下投影。
            var shadowColor = focused ? Color.FromRgb(0x00, 0x71, 0xE3) : Colors.Black;
            _cardShadow.BeginAnimation(DropShadowEffect.ColorProperty,
                new ColorAnimation(shadowColor, duration) { EasingFunction = ease });
            _cardShadow.BeginAnimation(DropShadowEffect.ShadowDepthProperty,
                new DoubleAnimation(focused ? 0 : 2, duration) { EasingFunction = ease });
            _cardShadow.BeginAnimation(DropShadowEffect.OpacityProperty,
                new DoubleAnimation(focused ? 0.35 : 0.10, duration) { EasingFunction = ease });
            _cardShadow.BeginAnimation(DropShadowEffect.BlurRadiusProperty,
                new DoubleAnimation(focused ? 10 : 12, duration) { EasingFunction = ease });
        }

        private void ToggleExpanded() => SetExpanded(!_isExpanded);

        public void SetExpanded(bool expanded)
        {
            if (_isExpanded == expanded) return;
            _isExpanded = expanded;
            AnimateExpand(expanded);
            UpdateLensRingGlyph();
            UpdateActionButtonVisibility();
            ExpandedChanged?.Invoke(expanded);
            ReservedBottomSpaceChanged?.Invoke();
            if (expanded) Focus();
        }

        private void UpdateActionButtonVisibility()
        {
            // Hidden (not Collapsed): keep occupying layout space so the lens
            // ring above it stays put and the float panel keeps its full height
            // �?no blank strip over the chat tail.
            _sendButton.Visibility = (_isExpanded || _isRunning)
                ? Visibility.Visible
                : Visibility.Hidden;
        }

        private void AnimateExpand(bool expand)
        {
            if (expand)
            {
                _inputCard.Visibility = Visibility.Visible;
                _inputCard.Height = double.NaN;
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                _inputCard.BeginAnimation(OpacityProperty, fade);
            }
            else
            {
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                };
                fade.Completed += (_, __) =>
                {
                    // Hidden (not Collapsed): keep the card's layout slot so the
                    // float panel keeps its full height and the lens ring stays
                    // anchored �?+ and �?land at the same spot. The card itself
                    // isn't drawn, so the chat shows through.
                    if (!_isExpanded) _inputCard.Visibility = Visibility.Hidden;
                    ReservedBottomSpaceChanged?.Invoke();
                };
                _inputCard.BeginAnimation(OpacityProperty, fade);
            }
        }

        private void UpdateLensRingGlyph()
        {
            if (_lensRingGlyph.RenderTransform is RotateTransform rotate)
                rotate.Angle = _isExpanded ? 180 : 90;
        }

        private Rect GetElementBounds(FrameworkElement element)
        {
            element.UpdateLayout();
            UpdateLayout();
            var topLeft = element.TranslatePoint(new Point(0, 0), this);
            return new Rect(topLeft.X, topLeft.Y, element.ActualWidth, element.ActualHeight);
        }

        /// <summary>Build a borderless, white-background ToolTip (no frame, no
        /// system chrome) for the toolbar icon buttons.</summary>
        private static ToolTip MakeTip(string text)
        {
            // Use an explicit TextBlock so FontSize is applied directly to the
            // rendered text (setting FontSize on the ToolTip itself doesn't
            // reliably flow into the default ContentPresenter TextBlock, which
            // made the tooltips render at inconsistent sizes).
            var label = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontFamily = new FontFamily("Microsoft YaHei"),
                Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F))
            };
            TextOptions.SetTextFormattingMode(label, TextFormattingMode.Display);
            var tip = new ToolTip
            {
                Content = label,
                Background = Brushes.White,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(7, 4, 7, 4),
                HasDropShadow = false,
                Placement = PlacementMode.Top
            };
            tip.Opened += (_, __) =>
            {
                if (tip.PlacementTarget is FrameworkElement target)
                {
                    tip.HorizontalOffset = (target.ActualWidth - tip.ActualWidth) / 2d;
                }
            };
            return tip;
        }
        private static Button MakeIconButton(string pathData, Stretch stretch = Stretch.Uniform)
        {
            var icon = new Path
            {
                Data = Geometry.Parse(pathData),
                Stroke = IconGrey,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = stretch,   // geometry is 24x24 (Lucide), scaled to render box
                Width = 14,
                Height = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var btn = new Button
            {
                Width = 25,
                Height = 25,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = ToolButtonFill,
                Cursor = Cursors.Hand,
                Focusable = false,
                FocusVisualStyle = null,
                Content = icon
            };
            ApplyIconButtonTemplate(btn);
            ToolTipService.SetPlacement(btn, PlacementMode.Top);
            ToolTipService.SetInitialShowDelay(btn, 200);
            return btn;
        }

        private static void ApplyIconButtonTemplate(Button button)
        {
            var template = new ControlTemplate(typeof(Button));
            var plate = new FrameworkElementFactory(typeof(Border));
            plate.SetValue(Border.CornerRadiusProperty, new CornerRadius(6.5));
            plate.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            plate.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            plate.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            plate.Name = "PART_Plate";

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            plate.AppendChild(presenter);
            template.VisualTree = plate;

            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, ToolButtonHoverFill) { TargetName = "PART_Plate" });
            template.Triggers.Add(hover);

            button.Template = template;
        }

        private static void ApplyRoundButtonTemplate(Button button)
        {
            var template = new ControlTemplate(typeof(Button));
            var plate = new FrameworkElementFactory(typeof(Border));
            plate.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            plate.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            plate.SetValue(UIElement.RenderTransformProperty, new ScaleTransform(1, 1));
            plate.SetValue(UIElement.RenderTransformOriginProperty, new Point(0.5, 0.5));
            plate.Name = "PART_Plate";

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            plate.AppendChild(presenter);
            template.VisualTree = plate;

            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(UIElement.RenderTransformProperty,
                new ScaleTransform(1.08, 1.08)) { TargetName = "PART_Plate" });
            hover.Setters.Add(new Setter(UIElement.EffectProperty,
                new DropShadowEffect
                {
                    Color = Colors.Black,
                    Direction = 270,
                    ShadowDepth = 2,
                    BlurRadius = 6,
                    Opacity = 0.16
                }) { TargetName = "PART_Plate" });
            template.Triggers.Add(hover);

            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(UIElement.RenderTransformProperty,
                new ScaleTransform(0.92, 0.92)) { TargetName = "PART_Plate" });
            template.Triggers.Add(pressed);
            button.Template = template;
        }

        private static void ApplyLensButtonTemplate(Button button)
        {
            var template = new ControlTemplate(typeof(Button));
            var plate = new FrameworkElementFactory(typeof(Border));
            plate.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            plate.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            plate.SetValue(UIElement.RenderTransformProperty, new ScaleTransform(1, 1));
            plate.SetValue(UIElement.RenderTransformOriginProperty, new Point(0.5, 0.5));
            plate.Name = "PART_Plate";

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            plate.AppendChild(presenter);
            template.VisualTree = plate;

            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, LensButtonHoverFill) { TargetName = "PART_Plate" });
            hover.Setters.Add(new Setter(UIElement.RenderTransformProperty,
                new ScaleTransform(1.08, 1.08)) { TargetName = "PART_Plate" });
            hover.Setters.Add(new Setter(UIElement.EffectProperty,
                new DropShadowEffect
                {
                    Color = Colors.Black,
                    Direction = 270,
                    ShadowDepth = 2,
                    BlurRadius = 6,
                    Opacity = 0.16
                }) { TargetName = "PART_Plate" });
            template.Triggers.Add(hover);

            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(UIElement.RenderTransformProperty,
                new ScaleTransform(0.94, 0.94)) { TargetName = "PART_Plate" });
            template.Triggers.Add(pressed);
            button.Template = template;
        }

        private static void ApplyToolPillTemplate(Button button)
        {
            var template = new ControlTemplate(typeof(Button));
            var plate = new FrameworkElementFactory(typeof(Border));
            plate.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            plate.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            plate.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            plate.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            plate.Name = "PART_Plate";

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            plate.AppendChild(presenter);
            template.VisualTree = plate;

            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, ToolButtonHoverFill) { TargetName = "PART_Plate" });
            template.Triggers.Add(hover);

            button.Template = template;
        }

        private static void ApplyFlatControlTemplate(Button button)
        {
            var template = new ControlTemplate(typeof(Button));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            template.VisualTree = presenter;

            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Button.OpacityProperty, 0.7));
            template.Triggers.Add(hover);
            button.Template = template;
        }
    }
}

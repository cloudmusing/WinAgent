using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WinAgent.ChatWpf.UI
{
    /// <summary>
    /// 代码/思考/工具卡片共用的图标按钮基建：ZCode(lucide)同款矢量图标、无边框三态模板
    /// (hover 浮现圆角方形衬底、按下更深)、复制对勾反馈、代码卡同款横向浮层滚动条样式。
    /// 由 MarkdownFlowDocumentBuilder(代码卡)与 ChatMessageView(思考/工具卡)共用，
    /// 保证三类卡片交互语言一致。
    /// </summary>
    internal static class CardIconButtons
    {
        // ── 会话级换行偏好：记录用户最近一次切换，未在模型上显式设置过的新卡片继承。
        // 代码卡默认自动换行，思考/工具卡正文默认换行。 ──
        public static bool CodeWrapChoice { get; set; } = true;
        public static bool ProseWrapChoice { get; set; } = true;

        /// <summary>代码卡动作区：「换行」+「复制」，初始态取会话偏好 CodeWrapChoice。</summary>
        public static StackPanel CreateCodeActions(string codeText, ChatAppearanceSettings appearance,
            Action<bool> applyWrap)
        {
            return CreateActions(appearance, () => codeText, "复制代码", applyWrap,
                CodeWrapChoice, on => CodeWrapChoice = on);
        }

        /// <summary>思考/工具卡动作区：「换行」+「复制」。modelWrap 为模型(TimelineBlock.BodyWrap)
        /// 上记录的换行态，null=未设置→取会话偏好 ProseWrapChoice；点击时写回会话偏好，
        /// 模型回写由调用方的 applyWrap 完成。</summary>
        public static StackPanel CreateCardActions(ChatAppearanceSettings appearance,
            Func<string> getCopyText, string copyToolTip, Action<bool> applyWrap, bool? modelWrap)
        {
            bool initial = modelWrap ?? ProseWrapChoice;
            return CreateActions(appearance, getCopyText, copyToolTip, applyWrap,
                initial, on => ProseWrapChoice = on);
        }

        private static StackPanel CreateActions(ChatAppearanceSettings appearance,
            Func<string> getCopyText, string copyToolTip, Action<bool> applyWrap,
            bool initialWrap, Action<bool> setSessionPref)
        {
            bool wrapOn = initialWrap;
            var wrapButton = CreateHeaderButton(null, appearance, "切换自动换行");
            wrapButton.Content = CreateHeaderIcon(WrapTextIcon, wrapButton);
            wrapButton.Margin = new Thickness(0, 0, 3, 0);
            wrapButton.Click += (_, __) =>
            {
                wrapOn = !wrapOn;
                setSessionPref(wrapOn);
                SetWrapState(wrapButton, wrapOn);
                applyWrap(wrapOn);
            };
            if (wrapOn) SetWrapState(wrapButton, true);

            Button copyButton = null;
            copyButton = CreateHeaderButton(null, appearance, copyToolTip);
            copyButton.Content = CreateHeaderIcon(CopyIcon, copyButton);
            copyButton.Click += (_, __) =>
            {
                if (ClipboardWriter(getCopyText() ?? string.Empty))
                    FlashCopied(copyButton);
            };

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            actions.Children.Add(wrapButton);
            actions.Children.Add(copyButton);
            return actions;
        }

        /// <summary>换行切换两态：Tag=on/off 驱动模板触发器换衬底（激活=持续浅填充方形，
        /// 图标颜色不变——深底反白方案视觉太重，已弃用）。</summary>
        public static void SetWrapState(Button button, bool on)
        {
            button.Tag = on ? "on" : "off";
        }

        /// <summary>
        /// 剪贴板写入接缝：生产默认 TrySetClipboardText（带占用重试）；UI 测试注入桩替代，
        /// 使反馈态断言不依赖机器剪贴板健康（2026-09-10 实测：本机某进程 OLE 剪贴板僵死，
        /// WPF SetText 20/20 失败而 Win32 裸 OpenClipboard 100/100 成功——测试被环境打死）。
        /// </summary>
        public static Func<string, bool> ClipboardWriter = TrySetClipboardText;

        /// <summary>
        /// 剪贴板写入带短重试（10×50ms）。CLIPBRD_E_CANT_OPEN(0x800401D0) 在 Excel 环境是常态——
        /// 剪贴板管理器/其他进程短暂持有剪贴板时，WPF SetText 内部的 Flush 直接抛 COMException
        /// （2026-09-10 实测：本机后台进程高频占用剪贴板，复制卡测试连续多轮失败）。
        /// 返回是否成功；失败时调用方不应给"已复制"反馈。
        /// </summary>
        public static bool TrySetClipboardText(string text)
        {
            for (int i = 0; ; i++)
            {
                try { Clipboard.SetText(text); return true; }
                catch (System.Runtime.InteropServices.COMException ex)
                    when (i < 9 && unchecked((uint)ex.HResult) == 0x800401D0)
                {
                    System.Threading.Thread.Sleep(50);
                }
                catch (System.Runtime.InteropServices.COMException) { return false; }
            }
        }

        private static Button CreateHeaderButton(object content, ChatAppearanceSettings appearance = null, string toolTip = null)
        {
            // 无边框图标钮：平时只有图标；hover 浮现圆角方形衬底（下沉感），按下更深；
            // 换行激活/复制反馈态常显填充方形。三态都由模板触发器按 Tag(on/off) 分支管理。
            var button = new Button
            {
                Content = content,
                Padding = new Thickness(2, 2, 2, 2),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = ThemeBrush(appearance, Color.FromRgb(0x37, 0x41, 0x51), Color.FromRgb(0xE8, 0xE8, 0xEC)),
                Cursor = System.Windows.Input.Cursors.Hand,
                Focusable = false,
                Tag = "off",
                Template = CreateIconButtonTemplate(appearance != null && appearance.IsDark)
            };
            if (!string.IsNullOrEmpty(toolTip)) button.ToolTip = toolTip;
            return button;
        }

        // 图标钮模板：圆角方形衬底（CornerRadius 6），Tag=on 常显激活填充（浅灰系，
        // 图标保持原色）；hover 出现衬底（下沉感），按下再深一档；激活态 hover/按下用
        // 配套深浅变体。条件互斥，不依赖触发器顺序。
        private static ControlTemplate CreateIconButtonTemplate(bool isDark)
        {
            string hover = isDark ? "#34343D" : "#E7E9ED";
            string pressed = isDark ? "#42424C" : "#D8DCE2";
            string active = isDark ? "#484853" : "#CFD5DD";
            string activeHover = isDark ? "#53535F" : "#C4CBD5";
            string activePressed = isDark ? "#5E5E6B" : "#B9C1CD";
            string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' " +
                                 "TargetType='{x:Type Button}'>" +
                    "<Border x:Name='bg' CornerRadius='4' Background='Transparent' Padding='{TemplateBinding Padding}'>" +
                        "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>" +
                    "</Border>" +
                    "<ControlTemplate.Triggers>" +
                        "<Trigger Property='Tag' Value='on'>" +
                            $"<Setter TargetName='bg' Property='Background' Value='{active}'/>" +
                        "</Trigger>" +
                        "<MultiTrigger>" +
                            "<MultiTrigger.Conditions>" +
                                "<Condition Property='Tag' Value='on'/>" +
                                "<Condition Property='IsMouseOver' Value='True'/>" +
                            "</MultiTrigger.Conditions>" +
                            $"<Setter TargetName='bg' Property='Background' Value='{activeHover}'/>" +
                        "</MultiTrigger>" +
                        "<MultiTrigger>" +
                            "<MultiTrigger.Conditions>" +
                                "<Condition Property='Tag' Value='off'/>" +
                                "<Condition Property='IsMouseOver' Value='True'/>" +
                            "</MultiTrigger.Conditions>" +
                            $"<Setter TargetName='bg' Property='Background' Value='{hover}'/>" +
                        "</MultiTrigger>" +
                        "<MultiTrigger>" +
                            "<MultiTrigger.Conditions>" +
                                "<Condition Property='Tag' Value='off'/>" +
                                "<Condition Property='IsPressed' Value='True'/>" +
                            "</MultiTrigger.Conditions>" +
                            $"<Setter TargetName='bg' Property='Background' Value='{pressed}'/>" +
                        "</MultiTrigger>" +
                    "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        // 复制反馈（VSCode/ZCode 同款语言）：图标换成对勾 + 借用 Tag=on 衬底填充，
        // 1.2s 后自动还原。期间连点安全：旧定时器还原成当时的原始图标（幂等）。
        private static void FlashCopied(Button copyButton)
        {
            var original = copyButton.Content;
            copyButton.Content = CreateHeaderIcon(CheckIcon, copyButton);
            copyButton.Tag = "on";
            var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(1200)
            };
            timer.Tick += (_, __) =>
            {
                timer.Stop();
                copyButton.Content = original;
                copyButton.Tag = "off";
            };
            timer.Start();
        }

        // ── 图标几何：ZCode 同款（lucide）矢量，24 视窗 / 2px 圆头圆角描边 / 无填充。
        // copy = 双叠圆角矩形；wrap-text = 三条横线 + 圆 + 右下小箭头；check = 对勾。
        // 路径数据取自 ZCode 前端 bundle 内的 lucide 图标定义，保证形状一致。 ──

        private static readonly Geometry CopyIcon = CreateCopyIconGeometry();
        private static readonly Geometry WrapTextIcon = CreateWrapTextIconGeometry();
        private static readonly Geometry CheckIcon = Geometry.Parse("M20 6 9 17l-5-5");

        private static Geometry CreateCopyIconGeometry()
        {
            var group = new GeometryGroup
            {
                Children = new GeometryCollection
                {
                    new RectangleGeometry(new Rect(8, 8, 14, 14), 2, 2),
                    Geometry.Parse("M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2")
                }
            };
            group.Freeze();
            return group;
        }

        private static Geometry CreateWrapTextIconGeometry()
        {
            var group = new GeometryGroup
            {
                Children = new GeometryCollection
                {
                    Geometry.Parse("M21 5H3"),
                    Geometry.Parse("M10 12H3"),
                    Geometry.Parse("M10 19H3"),
                    new EllipseGeometry(new Point(17, 15), 3, 3),
                    Geometry.Parse("M21 19L19.1 17.1")
                }
            };
            group.Freeze();
            return group;
        }

        // 描边色绑定按钮 Foreground：状态切换前景色时图标自动跟随。lucide 原版 2px 描边
        // 在此字号下偏粗，调细到 1.5（显示约 1px）。
        private static Path CreateHeaderIcon(Geometry geometry, Button owner)
        {
            var icon = new Path
            {
                Data = geometry,
                Stretch = Stretch.Uniform,
                Width = 12,
                Height = 12,
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            icon.SetBinding(Shape.StrokeProperty, new Binding(nameof(Control.Foreground)) { Source = owner });
            return icon;
        }

        private static Brush ThemeBrush(ChatAppearanceSettings appearance, Color light, Color dark)
        {
            return new SolidColorBrush(appearance != null && appearance.IsDark ? dark : light);
        }

        // ── 横向浮层滚动条（两表对比 OverlayScrollBar 的横向版）：
        // 供代码卡与思考/工具卡"不换行"模式共用。背景：宿主消息列表安装的竖向 overlay
        // 样式(ChatHostControl.InstallSubtleScrollBarStyle)按竖向设计(宽度钉死/竖向 Track/
        // 滑块 idle 全透明)，套到横向滚动条上会渲染成不可见竖条；在 TextBox 资源里就近放
        // 横向专用样式(同时屏蔽外层隐式样式)：细圆角滑块idle全透明，鼠标移入滚动条区域才显示并变粗
        // (10px)加深，轨道与翻页区全透明。 ──

        private static readonly Style LightHScrollBarStyle = CreateHScrollBarStyle(isDark: false);
        private static readonly Style DarkHScrollBarStyle = CreateHScrollBarStyle(isDark: true);
        // 滚动条通道高与滑块三档宽度（对齐 OverlayScrollBar 的 GutterWidth/ThumbWidthIdle/ThumbWidthHot）。
        private const double HScrollGutterHeight = 14.0;
        private const double HScrollThumbIdle = 6.0;
        private const double HScrollThumbHot = 10.0;
        // Track 不读 Thumb.MinWidth，最小滑块宽由资源键 HorizontalScrollBarButtonWidthKey*0.5
        // 决定（竖向样式的 VerticalScrollBarButtonHeightKey 同机制），覆盖为 40*2 防缩成一条线。
        private const double HScrollThumbMinWidth = 40.0;

        /// <summary>给 TextBox 应用横向浮层滚动条样式（并屏蔽外层竖向隐式样式）。
        /// 仅在 TextWrapping=NoWrap 时有意义；Wrap 模式下滚动条自动不显示，样式可留可清。</summary>
        public static void ApplyHorizontalScrollBar(TextBox box, bool isDark)
        {
            box.Resources[typeof(ScrollBar)] = isDark ? DarkHScrollBarStyle : LightHScrollBarStyle;
            box.Resources[SystemParameters.HorizontalScrollBarButtonWidthKey] = HScrollThumbMinWidth * 2.0;
        }

        private static Style CreateHScrollBarStyle(bool isDark)
        {
            var thumbIdle = CreateHThumbBrush(isDark, 0x55);
            var thumbHover = CreateHThumbBrush(isDark, 0x78);
            var thumbDrag = CreateHThumbBrush(isDark, 0x90);

            // Thumb 控件本身高 = 通道高（整条命中热区，鼠标不必精确瞄准细滑块）；
            // 可见滑块由模板内 Border 承担：贴底、圆角、高绑定 Tag（idle 6 / hot 10）。
            var thumbStyle = new Style(typeof(Thumb));
            thumbStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, HScrollGutterHeight));
            thumbStyle.Setters.Add(new Setter(Control.BackgroundProperty, thumbIdle));
            thumbStyle.Setters.Add(new Setter(Control.TemplateProperty, BuildHThumbTemplate()));
            thumbStyle.Setters.Add(new Setter(FrameworkElement.TagProperty, HScrollThumbIdle));
            // idle 全透明（用户指定）：平时看不到滚动条，鼠标移到滚动条区域
            // (文本框底部 14px 通道条，透明也命中)即显示；拖动中保持可见——
            // 即使鼠标拖出通道也不消失。
            thumbStyle.Setters.Add(new Setter(UIElement.OpacityProperty, 0.0));
            thumbStyle.Triggers.Add(new DataTrigger
            {
                Binding = new Binding(nameof(UIElement.IsMouseOver))
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ScrollBar), 1)
                },
                Value = true,
                Setters =
                {
                    new Setter(UIElement.OpacityProperty, 1.0),
                    new Setter(FrameworkElement.TagProperty, HScrollThumbHot),
                    new Setter(Control.BackgroundProperty, thumbHover)
                }
            });
            thumbStyle.Triggers.Add(new Trigger
            {
                Property = UIElement.IsMouseOverProperty,
                Value = true,
                Setters =
                {
                    new Setter(UIElement.OpacityProperty, 1.0),
                    new Setter(FrameworkElement.TagProperty, HScrollThumbHot),
                    new Setter(Control.BackgroundProperty, thumbHover)
                }
            });
            thumbStyle.Triggers.Add(new Trigger
            {
                Property = Thumb.IsDraggingProperty,
                Value = true,
                Setters =
                {
                    new Setter(UIElement.OpacityProperty, 1.0),
                    new Setter(FrameworkElement.TagProperty, HScrollThumbHot),
                    new Setter(Control.BackgroundProperty, thumbDrag)
                }
            });

            // 横向模板：高度钉死通道高（宽度随视口拉伸），Track 水平排布，翻页命令用
            // PageLeft/PageRight（外层竖向样式的 PageUp/PageDown 命令对横向无效）。
            const string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' " +
                                 "TargetType='{x:Type ScrollBar}'>" +
                    "<Grid Height='{TemplateBinding Height}' SnapsToDevicePixels='True' Background='Transparent'>" +
                        "<Track x:Name='PART_Track' Focusable='False' Margin='2,0,2,0'>" +
                            "<Track.DecreaseRepeatButton>" +
                                "<RepeatButton Command='ScrollBar.PageLeftCommand' Focusable='False' " +
                                              "Background='Transparent' BorderBrush='Transparent' Delay='0' Interval='250'/>" +
                            "</Track.DecreaseRepeatButton>" +
                            "<Track.Thumb><Thumb /></Track.Thumb>" +
                            "<Track.IncreaseRepeatButton>" +
                                "<RepeatButton Command='ScrollBar.PageRightCommand' Focusable='False' " +
                                              "Background='Transparent' BorderBrush='Transparent' Delay='0' Interval='250'/>" +
                            "</Track.IncreaseRepeatButton>" +
                        "</Track>" +
                    "</Grid>" +
                "</ControlTemplate>";

            var scrollBarStyle = new Style(typeof(ScrollBar));
            // 竖向样式钉宽度，横向镜像：钉高度、宽度自由拉伸。
            scrollBarStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, HScrollGutterHeight));
            scrollBarStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, HScrollGutterHeight));
            scrollBarStyle.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, HScrollGutterHeight));
            scrollBarStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            scrollBarStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            scrollBarStyle.Setters.Add(new Setter(Control.TemplateProperty,
                (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml)));
            scrollBarStyle.Resources.Add(typeof(Thumb), thumbStyle);
            // 轨道两端的翻页 RepeatButton 套空模板：系统默认模板 hover 会渲青蓝色高亮，
            // 仅设透明 Background 覆盖不了模板内部画的高亮层（同 ChatHostControl 的处理）。
            scrollBarStyle.Resources.Add(typeof(RepeatButton), CreateInvisibleRepeatButtonStyle());
            return scrollBarStyle;
        }

        private static Brush CreateHThumbBrush(bool isDark, byte alpha)
        {
            // 深色主题用白滑块、浅色用黑滑块（对齐 OverlayScrollBar 按底色亮度选 tint 的结果）。
            var tint = isDark ? Colors.White : Colors.Black;
            var brush = new SolidColorBrush(Color.FromArgb(alpha, tint.R, tint.G, tint.B));
            brush.Freeze();
            return brush;
        }

        private static ControlTemplate BuildHThumbTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(Border.MarginProperty, new Thickness(2, 0, 2, 3));
            border.SetBinding(Border.HeightProperty, new Binding(nameof(FrameworkElement.Tag))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BackgroundProperty, new Binding(nameof(Control.Background))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            return new ControlTemplate(typeof(Thumb)) { VisualTree = border };
        }

        private static Style CreateInvisibleRepeatButtonStyle()
        {
            var style = new Style(typeof(RepeatButton));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.FocusableProperty, false));
            var template = new ControlTemplate(typeof(RepeatButton));
            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            template.VisualTree = root;
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            return style;
        }
    }
}

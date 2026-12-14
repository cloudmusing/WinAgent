using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// ChatPanel 同款覆层细滚动条（2026-10-28 用户裁定：插件滚动条参考项目 ChatPanel 方式）。
    /// 复刻宿主 ChatHostControl.CreateSubtleScrollBarStyle 全套机制（插件程序集引不到宿主，
    /// 按同参数重写）：16px 轨道列常驻、滑块 idle 10px 淡色药丸常显（alpha 0x1A）/hover·drag
    /// 12px 三档加粗加深（0x73/0x9E）、翻页 RepeatButton 全透明模板（灭系统青蓝 hover）、
    /// 无可滚内容滑块隐形（Maximum=0 触发器）、最小滑块 80（系统参数资源键×2 抬高，横竖各一份，
    /// 防长内容滑块缩成线）。隐式样式一份按走向自适应（竖=16px 宽、横=16px 高）；模板里带
    /// 本地 Style 的条（DataGrid）Loaded 后仍逐一显式套。
    /// </summary>
    internal static class SqlSubtleScrollBar
    {
        private const double Gutter = 16.0;          // 轨道列宽/高（Thumb 命中区=整列）
        private const double ThumbIdle = 10.0;       // 药丸宽（竖）/高（横）idle
        private const double ThumbHot = 12.0;        // hover/drag
        private const double ThumbMinMain = 80.0;    // 最小滑块长（沿滚动向）

        /// <summary>细滚动条（隐式样式，作用于 owner 子树全部 ScrollBar）。样式按走向自适应，
        /// 横条晚于遍历出现也不会中竖条几何（2026-11-06 用户实录"水平滚动条也有问题"）。</summary>
        public static void InstallVertical(FrameworkElement owner)
        {
            owner.Resources[typeof(ScrollBar)] = CreateStyle();
            InstallThumbMinResources(owner);
        }

        /// <summary>最小滑块长：系统参数键×2（WPF Track 取半）——横竖各一份，长内容
        /// 才不会缩成几像素的点。</summary>
        private static void InstallThumbMinResources(FrameworkElement owner)
        {
            owner.Resources[SystemParameters.VerticalScrollBarButtonHeightKey] = ThumbMinMain * 2.0;
            owner.Resources[SystemParameters.HorizontalScrollBarButtonWidthKey] = ThumbMinMain * 2.0;
        }

        /// <summary>编辑器用：隐式自适应样式 + 横向条在 Loaded 后遍历显式套样。
        /// 【浮层覆层模板不可用——2026-10-29 A/B 定案】ScrollViewer 换自定义模板（哪怕
        /// 无条的裸 presenter）后大文本光标/选区每步 9.4ms→38ms（4 倍，性能门 20ms 红线）：
        /// TextBoxView 只在系统模板部件布局下走增量快速路径。编辑器滚动条维持预留式细样式，
        /// 底部横条在有横向溢出时可见（ChatPanel 药丸观感不变）。</summary>
        public static void InstallEditor(TextBox editor)
        {
            InstallVertical(editor);
            RoutedEventHandler onLoaded = null;
            onLoaded = (s, e) =>
            {
                editor.Loaded -= onLoaded;
                WalkHorizontalBars(editor);
            };
            editor.Loaded += onLoaded;
        }

        /// <summary>结果网格/消息页用（2026-10-29 用户裁定：结果区滚动条同编辑器款）。
        /// DataGrid 模板里的 ScrollBar 自带模板本地 Style，隐式样式压不住——Loaded 后
        /// 逐一显式覆盖；遍历之后才展开的条（Collapsed 挂树、显形才测布局）由隐式样式的
        /// 走向触发器兜住。</summary>
        public static void InstallGrid(FrameworkElement owner)
        {
            InstallVertical(owner);
            RoutedEventHandler onLoaded = null;
            onLoaded = (s, e) =>
            {
                owner.Loaded -= onLoaded;
                WalkAllBars(owner);
            };
            owner.Loaded += onLoaded;
        }

        /// <summary>主题切换后重刷药丸色调：tint 在 CreateStyle 创建时按当时明暗烙定，
        /// 不重建样式则暗↔亮后药丸与底色同色（明底白药丸/暗底黑药丸=滚动条隐身）。
        /// 隐式资源重装给后续新建的条，既有条逐一显式重套（隐式样式不会自动重解析）。</summary>
        public static void Refresh(FrameworkElement owner)
        {
            var style = CreateStyle();
            owner.Resources[typeof(ScrollBar)] = style;
            InstallThumbMinResources(owner);
            WalkBars(owner, style);
        }

        private static void WalkAllBars(DependencyObject root)
        {
            WalkBars(root, CreateStyle());
        }

        private static void WalkBars(DependencyObject root, Style style, bool horizontalOnly = false)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var bar = child as ScrollBar;
                if (bar != null && (!horizontalOnly || bar.Orientation == Orientation.Horizontal))
                    bar.Style = style;
                WalkBars(child, style, horizontalOnly);
            }
        }

        /// <summary>树用覆层 ScrollViewer 模板（V-only）：条浮在行内容右缘、不预留 16px
        /// 条带（2026-10-29 用户红框指认"框线"=预留槽）。具名 PART_* 交 ScrollViewer 接线；
        /// ItemsPresenter 滚动（非 TextBoxView），无编辑器增量布局性能约束。</summary>
        internal static ControlTemplate BuildTreeOverlayTemplate()
        {
            const string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollViewer'>" +
                    "<Grid ClipToBounds='True'>" +
                        "<ScrollContentPresenter x:Name='PART_ScrollContentPresenter' ClipToBounds='True'/>" +
                        "<ScrollBar x:Name='PART_VerticalScrollBar' Orientation='Vertical' HorizontalAlignment='Right' " +
                                   "Value='{TemplateBinding VerticalOffset}' Maximum='{TemplateBinding ScrollableHeight}' " +
                                   "ViewportSize='{TemplateBinding ViewportHeight}' " +
                                   "Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}'/>" +
                    "</Grid>" +
                "</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        private static void WalkHorizontalBars(DependencyObject root)
        {
            WalkBars(root, CreateStyle(), horizontalOnly: true);
        }

        private static Style CreateStyle()
        {
            // tint 按主题明暗取黑/白（ChatPanel 按面板刷子亮度判——插件面板底即卡底，等价）
            var tint = WpfSettings.IsDark ? Colors.White : Colors.Black;
            Func<byte, Brush> shade = a => { var b = new SolidColorBrush(Color.FromArgb(a, tint.R, tint.G, tint.B)); b.Freeze(); return b; };
            var thumbIdle = shade(0x1A);
            var thumbHover = shade(0x73);
            var thumbDrag = shade(0x9E);

            var thumbStyle = new Style(typeof(Thumb));
            thumbStyle.Setters.Add(new Setter(Control.BackgroundProperty, thumbIdle));
            thumbStyle.Setters.Add(new Setter(Control.TemplateProperty, BuildThumbTemplate()));
            thumbStyle.Setters.Add(new Setter(Thumb.TagProperty, ThumbIdle));
            // 指针进轨道列 / 滑块本体 / 拖动 —— 三档加粗加深
            thumbStyle.Triggers.Add(new DataTrigger
            {
                Binding = new Binding("IsMouseOver") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ScrollBar), 1) },
                Value = true,
                Setters = { new Setter(Thumb.TagProperty, ThumbHot), new Setter(Control.BackgroundProperty, thumbHover) }
            });
            thumbStyle.Triggers.Add(new Trigger
            {
                Property = UIElement.IsMouseOverProperty,
                Value = true,
                Setters = { new Setter(Thumb.TagProperty, ThumbHot), new Setter(Control.BackgroundProperty, thumbHover) }
            });
            thumbStyle.Triggers.Add(new Trigger
            {
                Property = Thumb.IsDraggingProperty,
                Value = true,
                Setters = { new Setter(Thumb.TagProperty, ThumbHot), new Setter(Control.BackgroundProperty, thumbDrag) }
            });
            // 无可滚内容（Maximum=0）→ 滑块恒隐形（短内容不出幽灵全高滑块）
            thumbStyle.Triggers.Add(new DataTrigger
            {
                Binding = new Binding("Maximum") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ScrollBar), 1) },
                Value = 0.0,
                Setters = { new Setter(UIElement.OpacityProperty, 0.0) }
            });

            var barStyle = new Style(typeof(ScrollBar));
            // ScrollBar 默认 Orientation=Vertical：先按竖条钉 16px 轨道列
            barStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, Gutter));
            barStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, Gutter));
            barStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, Gutter));
            barStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            barStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            barStyle.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0));
            barStyle.Setters.Add(new Setter(Control.TemplateProperty, BuildBarTemplate(vertical: true)));
            barStyle.Resources.Add(typeof(Thumb), thumbStyle);
            // 翻页 RepeatButton 套全透明模板（系统默认模板 hover 画青蓝高亮——轨道变蓝的来源）
            var repeatStyle = new Style(typeof(RepeatButton));
            repeatStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            repeatStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            repeatStyle.Setters.Add(new Setter(Control.FocusableProperty, false));
            var repeatRoot = new FrameworkElementFactory(typeof(Border));
            repeatRoot.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            repeatStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(RepeatButton)) { VisualTree = repeatRoot }));
            barStyle.Resources.Add(typeof(RepeatButton), repeatStyle);
            // 隐式样式只有一份、横竖两种条都拿它：布局晚于 Loaded 遍历才展开的横条
            //（结果区先 Collapsed 挂树、后显形——宿主页签时序）若吃竖条几何，宽被钉 16px、
            //滑块沿轨道压成圆点（2026-11-06 用户实录"水平滚动条也有问题"像素实证：
            //16px 宽横条居中、8×13px 圆点）。横条触发器复位竖约束、改钉 16px 轨高并换横向模板。
            var horizontal = new DataTrigger
            {
                Binding = new Binding("Orientation") { RelativeSource = new RelativeSource(RelativeSourceMode.Self) },
                Value = Orientation.Horizontal,
            };
            horizontal.Setters.Add(new Setter(FrameworkElement.WidthProperty, double.NaN));
            horizontal.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
            horizontal.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, double.PositiveInfinity));
            horizontal.Setters.Add(new Setter(FrameworkElement.HeightProperty, Gutter));
            horizontal.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, Gutter));
            horizontal.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, Gutter));
            horizontal.Setters.Add(new Setter(Control.TemplateProperty, BuildBarTemplate(vertical: false)));
            barStyle.Triggers.Add(horizontal);
            return barStyle;
        }

        private static ControlTemplate BuildThumbTemplate()
        {
            // 竖=右贴边药丸（宽绑 Tag）、横=下贴边药丸（高绑 Tag）——两枚 Border 由模板触发器
            // 按宿主 ScrollBar 走向切换可见；背景绑三态 Background
            const string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Thumb'>" +
                    "<Grid>" +
                        "<Border x:Name='V' HorizontalAlignment='Right' CornerRadius='6' Margin='0,2,1,2' " +
                                "Width='{TemplateBinding Tag}' Background='{TemplateBinding Background}' Visibility='Collapsed'/>" +
                        "<Border x:Name='H' VerticalAlignment='Bottom' CornerRadius='6' Margin='2,0,1,2' " +
                                "Height='{TemplateBinding Tag}' Background='{TemplateBinding Background}' Visibility='Collapsed'/>" +
                    "</Grid>" +
                    "<ControlTemplate.Triggers>" +
                        "<DataTrigger Binding='{Binding Orientation, RelativeSource={RelativeSource AncestorType=ScrollBar}}' Value='Vertical'>" +
                            "<Setter TargetName='V' Property='Visibility' Value='Visible'/>" +
                        "</DataTrigger>" +
                        "<DataTrigger Binding='{Binding Orientation, RelativeSource={RelativeSource AncestorType=ScrollBar}}' Value='Horizontal'>" +
                            "<Setter TargetName='H' Property='Visibility' Value='Visible'/>" +
                        "</DataTrigger>" +
                    "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        private static ControlTemplate BuildBarTemplate(bool vertical)
        {
            // 翻页钮保持命中（点滑块前/后的轨道空白=翻页，与系统滚动条一致）
            stringDecreaseIncrease(vertical, out var decCmd, out var incCmd);
            var xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                    "<Grid SnapsToDevicePixels='True' Background='Transparent'>" +
                        "<Track x:Name='PART_Track' Focusable='False' Margin='0,2,0,2' " +
                               "IsDirectionReversed='" + (vertical ? "True" : "False") + "'>" +
                            "<Track.DecreaseRepeatButton>" +
                                "<RepeatButton Command='" + decCmd + "' Focusable='False' " +
                                              "Background='Transparent' BorderBrush='Transparent' Delay='0' Interval='250'/>" +
                            "</Track.DecreaseRepeatButton>" +
                            "<Track.Thumb>" +
                                "<Thumb HorizontalAlignment='Stretch'/>" +
                            "</Track.Thumb>" +
                            "<Track.IncreaseRepeatButton>" +
                                "<RepeatButton Command='" + incCmd + "' Focusable='False' " +
                                              "Background='Transparent' BorderBrush='Transparent' Delay='0' Interval='250'/>" +
                            "</Track.IncreaseRepeatButton>" +
                        "</Track>" +
                    "</Grid>" +
                "</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        private static void stringDecreaseIncrease(bool vertical, out string dec, out string inc)
        {
            if (vertical) { dec = "ScrollBar.PageUpCommand"; inc = "ScrollBar.PageDownCommand"; }
            else { dec = "ScrollBar.PageLeftCommand"; inc = "ScrollBar.PageRightCommand"; }
        }
    }
}

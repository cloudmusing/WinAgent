using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace WinAgent.UI.Wpf
{
    /// <summary>
    /// 功能对话框专用视觉令牌与控件模板（v4 现代化改版，源自 design-demos/compare-dialog/v4-merged.html，
    /// 用户拍板「v2-fluent 的结构 + v3-linear 的配色」，后经用户反馈两轮调色：Linear 紫 #5E6AD2 →
    /// 淡蓝 → 最终定 v2-fluent.html 的 Windows 11 系统强调蓝 #0067C0）：四级灰阶（窗体底/卡片白/
    /// 发丝线/三级文字灰）+ 唯一 accent 只出现在选中态与主按钮。仅 FeatureView 系功能弹窗消费；
    /// 主聊天/设置页仍走 SettingsTheme，两套互不影响。明暗两套，FeatureView 构造时按
    /// SettingsTheme.IsDark 调 Init 一次（对话框生命周期内令牌不变）。
    /// </summary>
    internal static class DialogTheme
    {
        private const string Ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        private const string Xn = "http://schemas.microsoft.com/winfx/2006/xaml";

        public static bool IsDark { get; private set; }

        // ── 面 ──
        /// <summary>窗体/内容区底色（浅 #FAFAFB / 暗 #202024）。</summary>
        public static Brush WindowBg { get; private set; }
        /// <summary>卡片、输入框白底（浅 #FFFFFF / 暗 #2A2A2E）。</summary>
        public static Brush CardBg { get; private set; }
        /// <summary>发丝线：卡片描边、分区/按钮栏分隔（浅 #ECEEF2 / 暗 白 10%）。</summary>
        public static Brush Hairline { get; private set; }
        /// <summary>表格行分隔线（比发丝线更浅一档）。</summary>
        public static Brush RowLine { get; private set; }
        /// <summary>行/控件 hover 底（浅 #F5F6F8 / 暗 #2E2E33）。</summary>
        public static Brush RowHover { get; private set; }
        /// <summary>分段控件轨道底与描边。</summary>
        public static Brush SegTrack { get; private set; }
        public static Brush SegTrackBorder { get; private set; }

        // ── 描边 ──
        public static Brush InputStroke { get; private set; }
        public static Brush InputStrokeHover { get; private set; }
        /// <summary>图例色块描边（深一档，让浅色块在白底上立得住）。</summary>
        public static Brush LegendStroke { get; private set; }
        /// <summary>窗体外缘描边（Win10 圆角 Region + DWM 投影互斥，无投影时靠描边定界）。</summary>
        public static Brush WindowStroke { get; private set; }

        // ── 文字 ──
        public static Brush Text1 { get; private set; }
        public static Brush Text2 { get; private set; }
        public static Brush Text3 { get; private set; }
        public static Brush Placeholder { get; private set; }

        // ── 强调 ──
        public static Brush Accent { get; private set; }
        public static Brush AccentHover { get; private set; }
        public static Brush AccentActive { get; private set; }
        /// <summary>focus 环（accent 低透明度）。</summary>
        public static Brush Ring { get; private set; }

        private static Color _accentC;
        private static Color _cardC;
        private static Color _strokeC;
        private static Color _strokeHoverC;
        private static Color _ringC;
        private static Color _rowHoverC;
        private static Color _text2C;
        private static Color _text3C;
        private static Color _selectedSegBorderC;
        private static Color _pressedC;

        /// <summary>按明暗初始化全部令牌（FeatureView 构造时调用，先于任何取值）。</summary>
        public static void Init(bool dark)
        {
            IsDark = dark;
            if (dark)
            {
                WindowBg = F(0xFF, 0x20, 0x20, 0x24);
                CardBg = F(0xFF, 0x2A, 0x2A, 0x2E);
                Hairline = F(0x1A, 0xFF, 0xFF, 0xFF);
                RowLine = F(0x12, 0xFF, 0xFF, 0xFF);
                RowHover = F(0xFF, 0x2E, 0x2E, 0x33);
                SegTrack = F(0xFF, 0x33, 0x33, 0x38);
                SegTrackBorder = F(0xFF, 0x3E, 0x3E, 0x44);
                InputStroke = F(0xFF, 0x4A, 0x4A, 0x52);
                InputStrokeHover = F(0xFF, 0x6A, 0x6A, 0x74);
                LegendStroke = F(0x38, 0xFF, 0xFF, 0xFF);
                WindowStroke = F(0x44, 0xFF, 0xFF, 0xFF);
                Text1 = F(0xFF, 0xE8, 0xE8, 0xEC);
                Text2 = F(0xFF, 0xA0, 0xA0, 0xA8);
                Text3 = F(0xFF, 0x8A, 0x8A, 0x92);
                Placeholder = F(0xFF, 0x6A, 0x6A, 0x72);
                _accentC = Color.FromRgb(0x4C, 0x9F, 0xE6);   // 暗色用更亮的 Fluent 蓝（浅底上白字对比不足，暗底需提亮）
                AccentHover = F(0xFF, 0x5F, 0xAF, 0xEC);
                AccentActive = F(0xFF, 0x00, 0x67, 0xC0);
                _ringC = Color.FromArgb(0x30, 0x4C, 0x9F, 0xE6);
                _selectedSegBorderC = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
                _pressedC = Color.FromRgb(0x26, 0x26, 0x2A);
                _text3C = Color.FromRgb(0x8A, 0x8A, 0x92);
            }
            else
            {
                WindowBg = F(0xFF, 0xF6, 0xF6, 0xF6);   // 窗体灰 #F6F6F6（用户指定，曾用 #FAFAFB）
                CardBg = F(0xFF, 0xFF, 0xFF, 0xFF);
                Hairline = F(0xFF, 0xEC, 0xEE, 0xF2);
                RowLine = F(0xFF, 0xF1, 0xF2, 0xF5);
                RowHover = F(0xFF, 0xF5, 0xF6, 0xF8);
                SegTrack = F(0xFF, 0xED, 0xEE, 0xF2);
                SegTrackBorder = F(0xFF, 0xE0, 0xE2, 0xE8);
                InputStroke = F(0xFF, 0xD3, 0xD7, 0xDF);
                InputStrokeHover = F(0xFF, 0xB7, 0xBD, 0xC9);
                LegendStroke = F(0x24, 0x00, 0x00, 0x00);
                WindowStroke = F(0xFF, 0xC6, 0xCA, 0xD3);   // 框线加深：原 #E0E2E8 过浅（用户反馈不够明显）
                Text1 = F(0xFF, 0x1B, 0x1E, 0x26);
                Text2 = F(0xFF, 0x56, 0x5E, 0x6D);
                Text3 = F(0xFF, 0x6A, 0x72, 0x82);
                Placeholder = F(0xFF, 0x98, 0xA0, 0xAE);
                _accentC = Color.FromRgb(0x00, 0x67, 0xC0);   // v2-fluent.html 的蓝＝Windows 11 系统强调色
                AccentHover = F(0xFF, 0x19, 0x79, 0xCF);      // hover #1979CF
                AccentActive = F(0xFF, 0x00, 0x5B, 0xA6);     // press #005BA6
                _ringC = Color.FromArgb(0x38, 0x00, 0x67, 0xC0);
                _selectedSegBorderC = Color.FromArgb(0x14, 0x00, 0x00, 0x00);
                _pressedC = Color.FromRgb(0xEC, 0xEE, 0xF2);
                _text3C = Color.FromRgb(0x6A, 0x72, 0x82);
            }
            Accent = F(0xFF, _accentC.R, _accentC.G, _accentC.B);
            _cardC = ((SolidColorBrush)CardBg).Color;
            _strokeC = ((SolidColorBrush)InputStroke).Color;
            _strokeHoverC = ((SolidColorBrush)InputStrokeHover).Color;
            _rowHoverC = ((SolidColorBrush)RowHover).Color;
            _text2C = ((SolidColorBrush)Text2).Color;
        }

        private static SolidColorBrush F(byte a, byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        private static string Hex(Color c) => c.ToString();   // #AARRGGBB

        // ════════════════════════════════════════
        //  控件模板（XamlReader 解析，颜色按当前主题在构造期写死）
        // ════════════════════════════════════════

        /// <summary>文本框：圆角 5 + 3px accent focus 环 + hover 描边加深。单行，高 28。</summary>
        public static Style MakeTextBoxStyle()
        {
            string xaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""TextBox"">
  <Grid>
    <Border x:Name=""Ring"" Background=""{Hex(_ringC)}"" CornerRadius=""7"" Margin=""-3"" Opacity=""0"" IsHitTestVisible=""False""/>
    <Border x:Name=""Box"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}"" BorderThickness=""1"" CornerRadius=""5"">
      <ScrollViewer x:Name=""PART_ContentHost"" Margin=""{{TemplateBinding Padding}}"" VerticalAlignment=""Center"" Focusable=""False"" HorizontalScrollBarVisibility=""Hidden"" VerticalScrollBarVisibility=""Hidden""/>
    </Border>
  </Grid>
  <ControlTemplate.Triggers>
    <MultiTrigger>
      <MultiTrigger.Conditions>
        <Condition Property=""IsMouseOver"" Value=""True""/>
        <Condition Property=""IsKeyboardFocusWithin"" Value=""False""/>
      </MultiTrigger.Conditions>
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_strokeHoverC)}""/>
    </MultiTrigger>
    <Trigger Property=""IsKeyboardFocusWithin"" Value=""True"">
      <Setter TargetName=""Ring"" Property=""Opacity"" Value=""1""/>
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_accentC)}""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            var s = new Style(typeof(System.Windows.Controls.TextBox));
            s.Setters.Add(new Setter(Control.HeightProperty, 28.0));
            s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 0, 8, 0)));
            s.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            // 区域地址是坐标数据：走等宽字（中文表名自动回退中文字体），贴 mockup 的数据感
            s.Setters.Add(new Setter(Control.FontFamilyProperty, new FontFamily("Consolas")));
            s.Setters.Add(new Setter(Control.BackgroundProperty, CardBg));
            s.Setters.Add(new Setter(Control.BorderBrushProperty, InputStroke));
            s.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            s.Setters.Add(new Setter(Control.ForegroundProperty, Text1));
            s.Setters.Add(new Setter(System.Windows.Controls.TextBox.CaretBrushProperty, Text1));
            s.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            s.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(xaml)));
            return s;
        }

        /// <summary>勾选框：15px 圆角 4 自绘方块，选中实心 accent + 白勾；三态中态 accent 短横条。</summary>
        public static Style MakeCheckBoxStyle()
        {
            string xaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""CheckBox"">
  <StackPanel Orientation=""Horizontal"" Background=""Transparent"">
    <Border x:Name=""Box"" Width=""15"" Height=""15"" CornerRadius=""4"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}"" BorderThickness=""1"" VerticalAlignment=""Center"">
      <Grid>
        <Path x:Name=""Check"" Data=""M3,7.6 L6.4,10.8 L12,4.4"" Stroke=""White"" StrokeThickness=""1.6"" StrokeStartLineCap=""Round"" StrokeEndLineCap=""Round"" StrokeLineJoin=""Round"" Visibility=""Collapsed"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
        <Rectangle x:Name=""Ind"" Width=""7"" Height=""2"" RadiusX=""1"" RadiusY=""1"" Fill=""{Hex(_accentC)}"" Visibility=""Collapsed"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
      </Grid>
    </Border>
    <ContentPresenter Margin=""6,0,0,0"" VerticalAlignment=""Center"" RecognizesAccessKey=""True""/>
  </StackPanel>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsChecked"" Value=""True"">
      <Setter TargetName=""Box"" Property=""Background"" Value=""{Hex(_accentC)}""/>
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_accentC)}""/>
      <Setter TargetName=""Check"" Property=""Visibility"" Value=""Visible""/>
    </Trigger>
    <Trigger Property=""IsChecked"" Value=""{{x:Null}}"">
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_accentC)}""/>
      <Setter TargetName=""Ind"" Property=""Visibility"" Value=""Visible""/>
    </Trigger>
    <MultiTrigger>
      <MultiTrigger.Conditions>
        <Condition Property=""IsMouseOver"" Value=""True""/>
        <Condition Property=""IsChecked"" Value=""False""/>
      </MultiTrigger.Conditions>
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_strokeHoverC)}""/>
    </MultiTrigger>
    <Trigger Property=""IsKeyboardFocused"" Value=""True"">
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_accentC)}""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            var s = new Style(typeof(System.Windows.Controls.CheckBox));
            s.Setters.Add(new Setter(Control.ForegroundProperty, Text1));
            s.Setters.Add(new Setter(Control.BackgroundProperty, CardBg));
            s.Setters.Add(new Setter(Control.BorderBrushProperty, InputStroke));
            s.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            s.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));   // 默认黑虚线框与新视觉不符，焦点态由模板 accent 描边承担
            s.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(xaml)));
            return s;
        }

        /// <summary>单选钮：15px 圆环 + accent 实心圆点（供各功能的模式单选；两表对比的分段控件用 MakeSegmentTemplate）。</summary>
        public static Style MakeRadioStyle()
        {
            string xaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""RadioButton"">
  <StackPanel Orientation=""Horizontal"" Background=""Transparent"">
    <Grid Width=""15"" Height=""15"" VerticalAlignment=""Center"">
      <Ellipse x:Name=""Circle"" Fill=""{{TemplateBinding Background}}"" Stroke=""{{TemplateBinding BorderBrush}}"" StrokeThickness=""1""/>
      <Ellipse x:Name=""Dot"" Width=""7"" Height=""7"" Fill=""{Hex(_accentC)}"" Visibility=""Collapsed""/>
    </Grid>
    <ContentPresenter Margin=""6,0,0,0"" VerticalAlignment=""Center"" RecognizesAccessKey=""True""/>
  </StackPanel>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsChecked"" Value=""True"">
      <Setter TargetName=""Dot"" Property=""Visibility"" Value=""Visible""/>
      <Setter TargetName=""Circle"" Property=""Stroke"" Value=""{Hex(_accentC)}""/>
    </Trigger>
    <MultiTrigger>
      <MultiTrigger.Conditions>
        <Condition Property=""IsMouseOver"" Value=""True""/>
        <Condition Property=""IsChecked"" Value=""False""/>
      </MultiTrigger.Conditions>
      <Setter TargetName=""Circle"" Property=""Stroke"" Value=""{Hex(_strokeHoverC)}""/>
    </MultiTrigger>
    <Trigger Property=""IsKeyboardFocused"" Value=""True"">
      <Setter TargetName=""Circle"" Property=""Stroke"" Value=""{Hex(_accentC)}""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            var s = new Style(typeof(System.Windows.Controls.RadioButton));
            s.Setters.Add(new Setter(Control.ForegroundProperty, Text1));
            s.Setters.Add(new Setter(Control.BackgroundProperty, CardBg));
            s.Setters.Add(new Setter(Control.BorderBrushProperty, InputStroke));
            s.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            s.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
            s.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(xaml)));
            return s;
        }

        /// <summary>分段控件的单段模板（两表对比「对比方式」专用）：透明底，选中白底浮起 + accent 字。</summary>
        public static ControlTemplate MakeSegmentTemplate()
        {
            string xaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""RadioButton"">
  <Border x:Name=""Seg"" Background=""Transparent"" BorderBrush=""Transparent"" BorderThickness=""1"" CornerRadius=""4"" Padding=""14,3,14,3"">
    <ContentPresenter x:Name=""P"" VerticalAlignment=""Center""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsChecked"" Value=""True"">
      <Setter TargetName=""Seg"" Property=""Background"" Value=""{Hex(_cardC)}""/>
      <Setter TargetName=""Seg"" Property=""BorderBrush"" Value=""{Hex(_selectedSegBorderC)}""/>
      <Setter TargetName=""Seg"" Property=""TextElement.Foreground"" Value=""{Hex(_accentC)}""/>
      <Setter TargetName=""Seg"" Property=""TextElement.FontWeight"" Value=""SemiBold""/>
    </Trigger>
    <MultiTrigger>
      <MultiTrigger.Conditions>
        <Condition Property=""IsMouseOver"" Value=""True""/>
        <Condition Property=""IsChecked"" Value=""False""/>
      </MultiTrigger.Conditions>
      <Setter TargetName=""Seg"" Property=""Background"" Value=""{Hex(_rowHoverC)}""/>
    </MultiTrigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            return (ControlTemplate)XamlReader.Parse(xaml);
        }

        /// <summary>次级按钮（白底描边：取消/选择区域/选择单元格等）。隐式 Button 样式。</summary>
        public static Style MakeSecondaryButtonStyle()
        {
            string xaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""Button"">
  <Border x:Name=""Bd"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}"" BorderThickness=""1"" CornerRadius=""5"">
    <ContentPresenter Margin=""{{TemplateBinding Padding}}"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""Bd"" Property=""Background"" Value=""{Hex(_rowHoverC)}""/>
      <Setter TargetName=""Bd"" Property=""BorderBrush"" Value=""{Hex(_strokeHoverC)}""/>
    </Trigger>
    <Trigger Property=""IsPressed"" Value=""True"">
      <Setter TargetName=""Bd"" Property=""Background"" Value=""{Hex(_pressedC)}""/>
    </Trigger>
    <Trigger Property=""IsKeyboardFocused"" Value=""True"">
      <Setter TargetName=""Bd"" Property=""BorderBrush"" Value=""{Hex(_accentC)}""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            var s = new Style(typeof(Button));
            s.Setters.Add(new Setter(Control.ForegroundProperty, Text1));
            s.Setters.Add(new Setter(Control.BackgroundProperty, CardBg));
            s.Setters.Add(new Setter(Control.BorderBrushProperty, InputStroke));
            s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 0, 12, 0)));
            s.Setters.Add(new Setter(Control.HeightProperty, 28.0));
            s.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            s.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            s.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
            s.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(xaml)));
            return s;
        }

        /// <summary>主按钮（accent 实心白字：确定）。资源键 "DialogPrimaryButton"，由确定按钮显式引用。</summary>
        public static Style MakePrimaryButtonStyle()
        {
            string xaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""Button"">
  <Border x:Name=""Bd"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}"" BorderThickness=""1"" CornerRadius=""5"">
    <ContentPresenter Margin=""{{TemplateBinding Padding}}"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""Bd"" Property=""Background"" Value=""{Hex(((SolidColorBrush)AccentHover).Color)}""/>
      <Setter TargetName=""Bd"" Property=""BorderBrush"" Value=""{Hex(((SolidColorBrush)AccentHover).Color)}""/>
    </Trigger>
    <Trigger Property=""IsPressed"" Value=""True"">
      <Setter TargetName=""Bd"" Property=""Background"" Value=""{Hex(((SolidColorBrush)AccentActive).Color)}""/>
      <Setter TargetName=""Bd"" Property=""BorderBrush"" Value=""{Hex(((SolidColorBrush)AccentActive).Color)}""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            var s = new Style(typeof(Button));
            s.Setters.Add(new Setter(Control.ForegroundProperty, F(0xFF, 0xFF, 0xFF, 0xFF)));
            s.Setters.Add(new Setter(Control.BackgroundProperty, Accent));
            s.Setters.Add(new Setter(Control.BorderBrushProperty, Accent));
            s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(16, 0, 16, 0)));
            s.Setters.Add(new Setter(Control.HeightProperty, 30.0));
            s.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));
            s.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            s.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            s.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
            s.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(xaml)));
            return s;
        }

        /// <summary>不可编辑 ComboBox（v4，如列配对表的表B下拉）：白底圆角5描边 + 自绘 chevron +
        /// 浮层 Popup（圆角6 阴影），条目 hover/selected 走 DialogTheme 令牌。替代系统 Aero 样式。
        /// 仅用于 IsEditable=false 的下拉；可编辑框仍走系统模板（避免破坏输入契约）。</summary>
        public static Style MakeComboBoxStyle()
        {
            string chevron = Hex(_text3C);
            string xaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""ComboBox"">
  <Grid>
    <Border x:Name=""Box"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}"" BorderThickness=""1"" CornerRadius=""5"">
      <Grid>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width=""*""/>
          <ColumnDefinition Width=""Auto""/>
        </Grid.ColumnDefinitions>
        <ContentPresenter Margin=""8,0,4,0"" VerticalAlignment=""Center"" HorizontalAlignment=""Stretch""
                          Content=""{{TemplateBinding SelectionBoxItem}}"" ContentTemplate=""{{TemplateBinding SelectionBoxItemTemplate}}""/>
        <Path Grid.Column=""1"" Data=""M1.5,2.75 L4,5.25 L6.5,2.75"" Stroke=""{chevron}"" StrokeThickness=""1.3""
              StrokeStartLineCap=""Round"" StrokeEndLineCap=""Round"" StrokeLineJoin=""Round""
              Margin=""0,0,8,0"" VerticalAlignment=""Center"" HorizontalAlignment=""Right""/>
      </Grid>
    </Border>
    <Popup x:Name=""PART_Popup"" IsOpen=""{{TemplateBinding IsDropDownOpen}}"" Placement=""Bottom""
           AllowsTransparency=""True"" Focusable=""False"" PopupAnimation=""Fade"">
      <Border Background=""{Hex(_cardC)}"" BorderBrush=""{Hex(((SolidColorBrush)Hairline).Color)}"" BorderThickness=""1""
              CornerRadius=""6"" Margin=""8,2,8,8"" Padding=""3""
              Width=""{{Binding ActualWidth, RelativeSource={{RelativeSource TemplatedParent}}}}"">
        <Border.Effect>
          <DropShadowEffect BlurRadius=""12"" ShadowDepth=""2"" Opacity=""0.18""/>
        </Border.Effect>
        <ScrollViewer MaxHeight=""260"" VerticalScrollBarVisibility=""Auto"">
          <ItemsPresenter/>
        </ScrollViewer>
      </Border>
    </Popup>
    <ToggleButton Focusable=""False"" ClickMode=""Press"" Background=""Transparent"" BorderThickness=""0""
                  IsChecked=""{{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={{RelativeSource TemplatedParent}}}}"">
      <ToggleButton.Template>
        <ControlTemplate TargetType=""ToggleButton"">
          <Border Background=""Transparent"" CornerRadius=""5""/>
        </ControlTemplate>
      </ToggleButton.Template>
    </ToggleButton>
  </Grid>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_strokeHoverC)}""/>
    </Trigger>
    <Trigger Property=""IsDropDownOpen"" Value=""True"">
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_accentC)}""/>
    </Trigger>
    <Trigger Property=""IsEnabled"" Value=""False"">
      <Setter TargetName=""Box"" Property=""Opacity"" Value=""0.45""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";

            // 条目模板：圆角行，hover 浅灰底、selected accent 浅底（替代系统高亮蓝）
            string itemXaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""ComboBoxItem"">
  <Border x:Name=""Bd"" Background=""Transparent"" CornerRadius=""4"" Padding=""7,3,7,3"" Margin=""0,1,0,0"">
    <ContentPresenter VerticalAlignment=""Center""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""Bd"" Property=""Background"" Value=""{Hex(_rowHoverC)}""/>
    </Trigger>
    <Trigger Property=""IsSelected"" Value=""True"">
      <Setter TargetName=""Bd"" Property=""Background"" Value=""{Hex(_ringC)}""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            var itemStyle = new Style(typeof(System.Windows.Controls.ComboBoxItem));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Text1));
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(itemXaml)));

            var s = new Style(typeof(System.Windows.Controls.ComboBox));
            s.Setters.Add(new Setter(Control.ForegroundProperty, Text1));
            s.Setters.Add(new Setter(Control.BackgroundProperty, CardBg));
            s.Setters.Add(new Setter(Control.BorderBrushProperty, InputStroke));
            s.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            s.Setters.Add(new Setter(Control.HeightProperty, 26.0));
            s.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            s.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            s.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
            s.Setters.Add(new Setter(ItemsControl.ItemContainerStyleProperty, itemStyle));
            s.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(xaml)));
            return s;
        }

        /// <summary>MultiSelectComboBox（多选下拉，条目为 CheckBox）专用自绘模板：框体与普通下拉同款
        /// （圆角5描边+chevron+Popup 阴影），收起区显示 Text（该控件把 Placeholder 写入 Text 作占位），
        /// 条目走同款 hover/selected 圆角样式。替代系统浅灰 chrome（在灰底上无框线，用户反馈）。</summary>
        public static Style MakeMultiSelectComboBoxStyle()
        {
            string chevron = Hex(_text3C);
            string xaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""ComboBox"">
  <Grid>
    <Border x:Name=""Box"" Background=""{{TemplateBinding Background}}"" BorderBrush=""{{TemplateBinding BorderBrush}}"" BorderThickness=""1"" CornerRadius=""5"">
      <Grid>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width=""*""/>
          <ColumnDefinition Width=""Auto""/>
        </Grid.ColumnDefinitions>
        <ContentPresenter Margin=""8,0,4,0"" VerticalAlignment=""Center"" HorizontalAlignment=""Stretch""
                          Content=""{{TemplateBinding Text}}""/>
        <Path Grid.Column=""1"" Data=""M1.5,2.75 L4,5.25 L6.5,2.75"" Stroke=""{chevron}"" StrokeThickness=""1.3""
              StrokeStartLineCap=""Round"" StrokeEndLineCap=""Round"" StrokeLineJoin=""Round""
              Margin=""0,0,8,0"" VerticalAlignment=""Center"" HorizontalAlignment=""Right""/>
      </Grid>
    </Border>
    <Popup x:Name=""PART_Popup"" IsOpen=""{{TemplateBinding IsDropDownOpen}}"" Placement=""Bottom""
           AllowsTransparency=""True"" Focusable=""False"" PopupAnimation=""Fade"">
      <Border Background=""{Hex(_cardC)}"" BorderBrush=""{Hex(((SolidColorBrush)Hairline).Color)}"" BorderThickness=""1""
              CornerRadius=""6"" Margin=""8,2,8,8"" Padding=""3""
              Width=""{{Binding ActualWidth, RelativeSource={{RelativeSource TemplatedParent}}}}"">
        <Border.Effect>
          <DropShadowEffect BlurRadius=""12"" ShadowDepth=""2"" Opacity=""0.18""/>
        </Border.Effect>
        <ScrollViewer MaxHeight=""260"" VerticalScrollBarVisibility=""Auto"">
          <ItemsPresenter/>
        </ScrollViewer>
      </Border>
    </Popup>
    <ToggleButton Focusable=""False"" ClickMode=""Press"" Background=""Transparent"" BorderThickness=""0""
                  IsChecked=""{{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={{RelativeSource TemplatedParent}}}}"">
      <ToggleButton.Template>
        <ControlTemplate TargetType=""ToggleButton"">
          <Border Background=""Transparent"" CornerRadius=""5""/>
        </ControlTemplate>
      </ToggleButton.Template>
    </ToggleButton>
  </Grid>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_strokeHoverC)}""/>
    </Trigger>
    <Trigger Property=""IsDropDownOpen"" Value=""True"">
      <Setter TargetName=""Box"" Property=""BorderBrush"" Value=""{Hex(_accentC)}""/>
    </Trigger>
    <Trigger Property=""IsEnabled"" Value=""False"">
      <Setter TargetName=""Box"" Property=""Opacity"" Value=""0.45""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";

            string itemXaml = $@"<ControlTemplate xmlns=""{Ns}"" xmlns:x=""{Xn}"" TargetType=""ComboBoxItem"">
  <Border x:Name=""Bd"" Background=""Transparent"" CornerRadius=""4"" Padding=""4,2,4,2"" Margin=""0,1,0,0"">
    <ContentPresenter VerticalAlignment=""Center""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""Bd"" Property=""Background"" Value=""{Hex(_rowHoverC)}""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            var itemStyle = new Style(typeof(System.Windows.Controls.ComboBoxItem));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Text1));
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(itemXaml)));

            var s = new Style(typeof(System.Windows.Controls.ComboBox));
            s.Setters.Add(new Setter(Control.ForegroundProperty, Text1));
            s.Setters.Add(new Setter(Control.BackgroundProperty, CardBg));
            s.Setters.Add(new Setter(Control.BorderBrushProperty, InputStroke));
            s.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            s.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            s.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            s.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
            s.Setters.Add(new Setter(ItemsControl.ItemContainerStyleProperty, itemStyle));
            s.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(xaml)));
            return s;
        }
    }
}

using System.Windows.Media;

namespace WinAgent.ChatWpf.UI
{
    public sealed class ChatAppearanceSettings
    {
        public Brush UserBubbleBrush { get; set; } = Brushes.LightBlue;
        public Brush AssistantBubbleBrush { get; set; } = Brushes.WhiteSmoke;
        public Brush ThinkingBrush { get; set; } = Brushes.Gainsboro;
        public Brush ToolBrush { get; set; } = Brushes.Gainsboro;
        public Brush ToolErrorBrush { get; set; } = Brushes.MistyRose;
        public Brush PanelBrush { get; set; } = Brushes.WhiteSmoke;
        public Brush BorderBrush { get; set; } = Brushes.LightGray;
        public Brush MetaBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93));
        public Brush TextBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F));
        // ── 编辑条目统计前景（ZCode 式编辑卡标题 +N −N，2026-10-05）：Factory 按明暗双套
        //    （浅色压暗变体保对比度）；默认值给暗色档。与 DiffPane 行背景（16% alpha）同色相、
        //    不同用法——此处是标题行文字前景。──
        public Brush EditStatAddedBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
        public Brush EditStatRemovedBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0xE5, 0x73, 0x73));
        /// <summary>
        /// 暗色主题标志：由调用方按面板背景亮度计算。
        /// true 时渲染层（正文/代码块/引用/表格/按钮）使用暗色配套色，保证文字可读。
        /// </summary>
        public bool IsDark { get; set; }
        public Brush EmojiBrush { get; set; } = ChatFonts.EmojiBrush;
        public string UiCulture { get; set; } = "en";
        /// <summary>
        /// Mirrors <c>AgentConfig.ShowEmoji</c>. When false, emoji/symbol
        /// characters render as plain text (no tint, no Segoe UI Emoji font
        /// swap) — matching the legacy WinForms behaviour where
        /// <c>GetEmojiColor</c> returns <c>Color.Empty</c>.
        /// </summary>
        public bool ShowEmoji { get; set; } = true;
        public bool ShowThinkingCards { get; set; } = true;
        public bool ShowToolCards { get; set; } = true;
        /// <summary>Mirrors <c>AgentConfig.CollapseWorkProcess</c>: 定稿后把本轮
        /// 工具/思考/中间文字折进"已工作 X"折叠块，仅显示轮末最终回答。</summary>
        public bool CollapseWorkProcess { get; set; } = true;
        /// <summary>Mirrors <c>AgentConfig.ThinkingCardExpandMode</c>: auto /
        /// always / collapsed. Controls the thinking card expansion behaviour
        /// during streaming, at phase end, and on history reload.</summary>
        public string ThinkingCardExpandMode { get; set; } = "auto";
        /// <summary>Mirrors <c>AgentConfig.ToolCardExpandMode</c>: collapsed /
        /// auto (expand while running, collapse on completion) / expanded.</summary>
        public string ToolCardExpandMode { get; set; } = "collapsed";
        // ── 聊天显示布局（镜像 AgentConfig）──
        /// <summary>是否显示每条消息的头部（头像 + 时间戳）。</summary>
        public bool ShowMessageHeader { get; set; } = true;
        /// <summary>是否显示 assistant 消息底部的运行统计行
        /// （模型ID·耗时·token·速度·工具次数·思考轮数）。Mirrors
        /// <c>AgentConfig.ShowRunStats</c>.</summary>
        public bool ShowRunStats { get; set; } = true;
        /// <summary>用户消息靠右（气泡形态）；false=靠左满宽。</summary>
        public bool UserMessageRight { get; set; } = false;
        /// <summary>AI 与工具消息靠右（气泡形态）；false=靠左满宽。</summary>
        public bool AiMessageRight { get; set; } = false;
        /// <summary>thinking/tool 头卡片占满面板宽度；false=按实际长度。</summary>
        public bool FullWidthToolHeaders { get; set; } = false;
        /// <summary>Vertical gap (px) between sibling chat cards. Mirrors
        /// <c>AgentConfig.CardGapPx</c>.</summary>
        public int CardGapPx { get; set; } = 8;
        /// <summary>Gap (px) between a collapsible card's title chip and its
        /// expanded body. Mirrors <c>AgentConfig.HeaderContentGapPx</c>.</summary>
        public int HeaderContentGapPx { get; set; } = 6;
        /// <summary>Gap (px) between a thinking/tool card and its adjacent text
        /// block. Mirrors <c>AgentConfig.CardTextGapPx</c>.</summary>
        public int CardTextGapPx { get; set; } = 8;
        public int ChatStreamRefreshIntervalMs { get; set; } = 33;
        /// <summary>正文行间距倍数（1.0=字体默认行高）。Mirrors
        /// <c>AgentConfig.ChatLineHeight</c>。以 MaxHeight 策略落地
        /// （Paragraph.LineHeight = 字号×1.32×倍数）：只放宽不收紧。</summary>
        public double LineHeightMultiplier { get; set; } = 1.0;

        // ── 卡片样式：框线颜色/粗细/圆角 + 填充色（镜像 AgentConfig，四组）──
        // 填充色为 null 时回退到原有派生色（向后兼容）。
        public Brush UserBubbleFillBrush { get; set; } = null;
        public Brush UserBubbleBorderBrush { get; set; } = Brushes.LightGray;
        public int   UserBubbleBorderWidth { get; set; } = 0;
        public int   UserBubbleCornerRadius { get; set; } = 18;
        public Brush AiBubbleFillBrush { get; set; } = null;
        public Brush AiBubbleBorderBrush { get; set; } = Brushes.LightGray;
        public int   AiBubbleBorderWidth { get; set; } = 0;
        public int   AiBubbleCornerRadius { get; set; } = 18;
        public Brush AiMainTextFillBrush { get; set; } = null;
        public Brush AiMainTextBorderBrush { get; set; } = Brushes.LightGray;
        public int   AiMainTextBorderWidth { get; set; } = 0;
        public int   AiMainTextCornerRadius { get; set; } = 0;
        public Brush ToolCardFillBrush { get; set; } = null;
        public string ToolCardFontFamily { get; set; } = null;
        public int    ToolCardFontSize { get; set; } = 13;
        public Brush ToolCardBorderBrush { get; set; } = Brushes.LightGray;
        public int   ToolCardBorderWidth { get; set; } = 0;
        public int   ToolCardCornerRadius { get; set; } = 12;
        public Brush ToolHeaderFillBrush { get; set; } = null;
        public Brush ToolHeaderTextBrush { get; set; } = null;
        public bool  ToolHeaderTextBold { get; set; } = true;
        public string ToolHeaderFontWeight { get; set; } = "";   // light/normal/bold；空=回退 Bold 布尔
        public string ToolContentFontWeight { get; set; } = "";   // 卡片内容字重三态；空=常规
        public string ToolHeaderFontFamily { get; set; } = null;
        public int    ToolHeaderFontSize { get; set; } = 12;
        public bool   ToolHeaderCollapseLeft { get; set; } = false;
        public bool   ToolHeaderShowEmoji { get; set; } = false;
        public int    ToolCollapseButtonLineThreshold { get; set; } = 10;
        public Brush ToolHeaderBorderBrush { get; set; } = Brushes.LightGray;
        public int   ToolHeaderBorderWidth { get; set; } = 0;
        public int   ToolHeaderCornerRadius { get; set; } = 11;
        public Brush TableHeaderFillBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0xE2, 0xEA, 0xFC));
        // 分隔线对齐 Excel 默认网格线风格：颜色 #BFBFBF(中灰，白底上清晰)、宽度 0.5px(细线)。
        public Brush TableBorderBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0xBF, 0xBF, 0xBF));
        public double TableBorderWidth { get; set; } = 0.5;
    }
}

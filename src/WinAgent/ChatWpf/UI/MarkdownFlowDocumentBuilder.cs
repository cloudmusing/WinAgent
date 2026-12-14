using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using WinAgent.Core.Services;

namespace WinAgent.ChatWpf.UI
{
    internal static class MarkdownFlowDocumentBuilder
    {
        private static readonly Regex LinkRegex = new Regex(@"\[([^\]]+)\]\(([^)]+)\)", RegexOptions.Compiled);

        /// <summary>
        /// 文本是否含 markdown 链接语法 [text](url)。ChatMessageView 的 System 消息分支
        /// 默认纯文本渲染(不解析 markdown),含链接的 sys 消息(断流治理的错误卡片
        /// winagent-resume:// 继续链接)须改走 markdown 渲染才能点击。
        /// </summary>
        public static bool HasMarkdownLinks(string text)
        {
            return !string.IsNullOrEmpty(text) && LinkRegex.IsMatch(text);
        }
        // 列宽下限：保证短数字/短词列(如"行数"/"Qty"/"2"/"166")不被压扁，又不至于过宽裕。
        // 40px 约容下 4 位数字 + 单元格内边距；真正宽的内容列由测量值决定，不受此限。
        private const double TableReadableMinColWidth = 40;

        /// <summary>
        /// 轻量级 markdown 渲染：把 markdown 解析成一串 UI 元素(TextBlock + 代码块 Border)，
        /// 用于流式输出。**完全不走 FlowDocument/RichTextBox**——后者每次改文档都要做
        /// 整篇 pagination + line breaking，是流式卡顿的根因(MSDN: TextBlock 远比 FlowDocument 快)。
        /// TextBlock 只重布局自己一个控件，增量更新尾部是真正的 O(末段)。
        /// 行内格式(粗体/斜体/行内代码/链接)用 TextBlock.Inlines 表达；块级(段落/列表/引用/标题/代码块/表格)
        /// 每个对应一个 TextBlock 或小卡片。与 Build() 的最终视觉效果保持一致。
        /// </summary>
        public static List<FrameworkElement> BuildLightweightElements(
            string markdown, Action<string> openLink, Brush emojiBrush, bool showEmoji,
            ChatAppearanceSettings appearance = null, double availableWidth = 0)
        {
            var elements = new List<FrameworkElement>();
            Brush tint = emojiBrush ?? ChatFonts.EmojiBrush;
            appearance ??= new ChatAppearanceSettings();

            var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var paragraphLines = new List<string>();
            var listItems = new List<string>();
            var codeLines = new List<string>();
            var quoteLines = new List<string>();
            var tableLines = new List<string>();
            bool inCodeBlock = false;
            bool inTableBlock = false;
            string codeLanguage = string.Empty;

            TextBlock MakeParagraphElement(string text, int headingLevel, FontWeight weight, Thickness margin)
            {
                double fontSize = 13.5;
                if (headingLevel == 1) fontSize = 22;
                else if (headingLevel == 2) fontSize = 18;
                else if (headingLevel == 3) fontSize = 16;
                else if (headingLevel >= 4) fontSize = 14;

                var tb = new TextBlock
                {
                    FontSize = fontSize,
                    FontWeight = weight,
                    Margin = margin,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Left,
                    // 正文文字色跟随主题：浅色默认黑，暗色主题下由调用方传入的 TextBrush 已切换为浅色。
                    Foreground = appearance.TextBrush,
                    FontFamily = ChatFonts.Body
                };
                foreach (var inline in ParseInlines(text, openLink, emojiBrush, showEmoji, appearance))
                    tb.Inlines.Add(inline);
                return tb;
            }

            void FlushParagraph()
            {
                if (paragraphLines.Count == 0) return;
                var text = string.Join("\n", paragraphLines).Trim();
                if (text.Length > 0)
                    elements.Add(MakeParagraphElement(text, 0, FontWeights.Normal, new Thickness(0, 0, 0, 8)));
                paragraphLines.Clear();
            }

            void FlushList()
            {
                if (listItems.Count == 0) return;
                // 列表用一整段 TextBlock，每条目前加 "•  " 前缀，换行分隔——比 WPF List 轻得多。
                var sb = new System.Text.StringBuilder();
                foreach (var item in listItems)
                {
                    var tb = MakeParagraphElement("•  " + item, 0, FontWeights.Normal, new Thickness(0, 0, 0, 2));
                    tb.Margin = new Thickness(14, 0, 0, 0);
                    elements.Add(tb);
                }
                if (listItems.Count > 0)
                    elements[elements.Count - 1].Margin = new Thickness(14, 0, 0, 8);
                listItems.Clear();
            }

            void FlushCode()
            {
                if (codeLines.Count == 0) return;
                string codeText = string.Join("\n", codeLines);

                // 代码用 TextBlock(换行态跟随 CodeWrapChoice)而非 TextBox，避免文档排版开销。
                // 顶部预留 28px 给浮层的语言标签+按钮（不再占独立标题行）。
                var codeBox = new TextBlock
                {
                    FontFamily = ChatFonts.Code,
                    FontSize = 12.5,
                    Foreground = ThemeBrush(appearance, Color.FromRgb(0x1F, 0x29, 0x37), Color.FromRgb(0xE8, 0xE8, 0xEC)),
                    Text = codeText,
                    TextWrapping = CardIconButtons.CodeWrapChoice ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    Margin = new Thickness(0, 28, 0, 0)
                };

                // 浮层动作区：常显的「换行」切换 + 「复制」，叠在代码区顶部右上角。
                var actions = CardIconButtons.CreateCodeActions(codeText, appearance,
                    on => codeBox.TextWrapping = on ? TextWrapping.Wrap : TextWrapping.NoWrap);
                actions.HorizontalAlignment = HorizontalAlignment.Right;
                actions.VerticalAlignment = VerticalAlignment.Top;
                actions.Margin = new Thickness(0, 2, 2, 0);

                var title = CreateCodeLanguageLabel(codeLanguage, appearance);

                var grid = new Grid();
                grid.Children.Add(codeBox);
                grid.Children.Add(title);
                grid.Children.Add(actions);

                var border = new Border
                {
                    Margin = new Thickness(0, 0, 0, 8),
                    Padding = new Thickness(12, 10, 12, 10),
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1),
                    BorderBrush = ThemeBrush(appearance, Color.FromRgb(0xD7, 0xDE, 0xE7), Color.FromRgb(0x3A, 0x3A, 0x44)),
                    Background = ThemeBrush(appearance, Color.FromRgb(0xF8, 0xFA, 0xFC), Color.FromRgb(0x26, 0x26, 0x2E)),
                    Child = grid
                };
                elements.Add(border);
                codeLines.Clear();
                codeLanguage = string.Empty;
            }

            void FlushQuotes()
            {
                if (quoteLines.Count == 0) return;
                var tb = MakeParagraphElement(string.Join("\n", quoteLines), 0, FontWeights.Normal, new Thickness(0));
                tb.Margin = new Thickness(8, 0, 0, 8);
                tb.Padding = new Thickness(8, 2, 0, 2);
                tb.Foreground = ThemeBrush(appearance, Color.FromRgb(0x56, 0x5A, 0x5E), Color.FromRgb(0xC0, 0xC0, 0xC8));
                tb.Background = ThemeBrush(appearance, Color.FromRgb(0xF8, 0xF8, 0xFA), Color.FromRgb(0x23, 0x23, 0x29));
                elements.Add(tb);
                quoteLines.Clear();
            }

            void FlushTable()
            {
                if (tableLines.Count == 0) return;
                var parsed = TryParseTable(tableLines);
                if (parsed == null)
                {
                    foreach (var line in tableLines)
                        elements.Add(MakeParagraphElement(line, 0, FontWeights.Normal, new Thickness(0, 0, 0, 8)));
                    tableLines.Clear();
                    return;
                }
                // 表格用 Grid(TextBlock 单元格)——比 WPF Table 轻得多。
                // 真 Grid 的 Star 权重严格生效，所以用归一化权重即可(无需像素/无需 pageWidth)。
                elements.Add(BuildTableElement(parsed, openLink, tint, showEmoji, appearance, availableWidth));
                tableLines.Clear();
            }

            foreach (var rawLine in lines)
            {
                var line = rawLine ?? string.Empty;
                if (line.StartsWith("```"))
                {
                    FlushParagraph(); FlushList(); FlushQuotes(); FlushTable();
                    if (inCodeBlock) { FlushCode(); inCodeBlock = false; }
                    else { inCodeBlock = true; codeLanguage = line.Substring(3).Trim(); }
                    continue;
                }
                if (inCodeBlock) { codeLines.Add(line); continue; }
                bool looksLikeTable = line.Contains("|") && line.Trim().Length > 0;
                if (looksLikeTable)
                {
                    FlushParagraph(); FlushList(); FlushQuotes();
                    inTableBlock = true; tableLines.Add(line); continue;
                }
                if (inTableBlock) { FlushTable(); inTableBlock = false; }
                if (string.IsNullOrWhiteSpace(line))
                {
                    FlushParagraph(); FlushList(); FlushQuotes(); continue;
                }
                if (line.StartsWith("#"))
                {
                    FlushParagraph(); FlushList(); FlushQuotes();
                    int level = 0;
                    while (level < line.Length && line[level] == '#') level++;
                    var text = line.Substring(level).Trim();
                    elements.Add(MakeParagraphElement(text, level, FontWeights.SemiBold, new Thickness(0, 4, 0, 8)));
                    continue;
                }
                if (line.StartsWith("- ") || line.StartsWith("* "))
                {
                    FlushParagraph(); FlushQuotes();
                    listItems.Add(line.Substring(2).Trim());
                    continue;
                }
                if (line.StartsWith(">"))
                {
                    FlushParagraph(); FlushList();
                    quoteLines.Add(line.TrimStart('>', ' '));
                    continue;
                }
                paragraphLines.Add(line);
            }
            FlushParagraph(); FlushList(); FlushQuotes(); FlushTable(); FlushCode();
            return elements;
        }

        private static TextBlock MakeTableTextBlock(string text, TextAlignment alignment, bool isHeader,
            Brush tint, bool showEmoji, Action<string> openLink, ChatAppearanceSettings appearance)
        {
            var tb = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = alignment,
                Padding = new Thickness(2),
                // 单元格文字跟随主题文字色（暗色主题下为浅色，保证深色表头/底上可读）。
                Foreground = appearance?.TextBrush
            };
            tb.FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal;
            foreach (var inline in ParseInlines(text ?? string.Empty, openLink, tint, showEmoji, appearance))
                tb.Inlines.Add(inline);
            return tb;
        }

        private static Border WrapCellBorder(FrameworkElement child, Thickness borderThickness, Brush borderBrush)
        {
            return new Border
            {
                Padding = new Thickness(6, 3, 6, 3),
                BorderThickness = borderThickness,
                BorderBrush = borderBrush,
                SnapsToDevicePixels = true,  // 像素对齐，消除亚像素模糊
                Child = child
            };
        }

        /// <summary>计算单元格应绘制的边框厚度。采用"每条线唯一归属"画法：
        /// 每条网格线由唯一一个单元格负责，避免重叠变粗，且每条线都在其所属单元格的
        /// OnRender 内绘制(背景先画、边框线在上)，不受不透明表头背景遮盖。
        /// 右、下：所有单元格都画(内部竖/横分隔线 + 表格右/下外边框)。
        /// 左：仅首列画(表格左外边框)。其余列的左分隔线由左邻列的"右"提供。
        /// 上：仅首行画(表格上外边框)。其余行的上分隔线由上一行的"下"提供。</summary>
        private static Thickness GetCellBorderThickness(int col, int row, int columnCount, int rowCount, double bw)
        {
            double left = col == 0 ? bw : 0;
            double top = row == 0 ? bw : 0;
            return new Thickness(left, top, bw, bw);
        }

        /// <summary>构建表格元素(共用)：流式路径直接 add 到 StackPanel，定稿路径用
        /// BlockUIContainer 包进 FlowDocument。采用"外层 Border 外框 + 内部 Grid 分隔线"画法：
        /// 外层 Border 负责完整四边外框，是确定性四边渲染，根治定稿路径(FlowDocument/BlockUIContainer)
        /// 最右列右边框被文本格式化器/父容器 clip 切掉的历史问题。内部单元格只画分隔线(右+下，
        /// 末列/末行除外)，每条分隔线只画一次避免重叠变粗。Grid 的 Star 列宽权重严格生效。</summary>
        private static FrameworkElement BuildTableElement(ParsedTable parsed, Action<string> openLink, Brush tint, bool showEmoji,
            ChatAppearanceSettings appearance, double availableWidth)
        {
            double bw = GetTableBorderWidth(appearance);
            Brush borderBrush = GetTableBorderBrush(appearance);
            double minimumReadableWidth = parsed.ColumnCount * TableReadableMinColWidth;
            // 内容自适应列宽：窄表格不撑满面板，靠左显示，右边留白。
            // 用(可用宽度 - 左右外框)作为内容区供列宽规划，保证压缩后的总宽不超面板。
            double contentWidth = availableWidth > 0 ? Math.Max(1, availableWidth - 2 * bw) : 0;
            // 列太多连最小可读宽度都放不下：内容用最小可读宽度(会超面板宽)，外层套 ScrollViewer 横向滚动。
            bool tooManyColumns = availableWidth > 0 && minimumReadableWidth > availableWidth + 1;
            if (tooManyColumns)
                contentWidth = minimumReadableWidth;  // 让每列保持 TableReadableMinColWidth 不被压扁

            var grid = BuildTableGrid(parsed, openLink, tint, showEmoji, appearance, contentWidth, bw, borderBrush);

            // 外层容器：不画边框。所有表格边框线(含外边框)都由各单元格 Border 在自身
            // OnRender 中绘制(背景先、边框线后)，确保不透明表头背景无法遮盖右边框。
            // 容器仅负责定位/裁剪与 MaxWidth 约束。
            var outer = new Border
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = grid
            };

            if (tooManyColumns)
            {
                // 内容宽 = 最小可读宽度(超面板)，套 ScrollViewer 把可视宽度裁到可用宽。
                outer.Width = Math.Max(1, minimumReadableWidth + 2 * bw);
                return new ScrollViewer
                {
                    Margin = new Thickness(0, 0, 0, 10),
                    MaxWidth = Math.Max(120, availableWidth),
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    CanContentScroll = false,
                    Content = outer
                };
            }

            if (availableWidth > 0)
                outer.MaxWidth = Math.Max(1, availableWidth);

            outer.Margin = new Thickness(0, 0, 0, 10);
            return outer;
        }

        private static Grid BuildTableGrid(ParsedTable parsed, Action<string> openLink, Brush tint, bool showEmoji,
            ChatAppearanceSettings appearance, double availableWidth, double bw, Brush borderBrush)
        {
            var grid = new Grid
            {
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                // 表格按内容自然宽度(各列绝对像素列宽之和)，不撑满父容器。
                HorizontalAlignment = HorizontalAlignment.Left
            };
            // 内容自适应列宽(绝对像素)：窄表格总宽小于可用宽度，靠左显示；仅内容超出时压缩。
            double[] colWidths = ComputeTableColumnWidths(parsed, availableWidth);
            for (int i = 0; i < parsed.ColumnCount; i++)
            {
                double w = i < colWidths.Length ? Math.Max(1, colWidths[i]) : TableReadableMinColWidth;
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(w, GridUnitType.Pixel),
                    MinWidth = 1
                });
            }

            int rowCount = (parsed.Header.Count > 0 ? 1 : 0) + parsed.Rows.Count;
            for (int i = 0; i < rowCount; i++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            int r = 0;
            if (parsed.Header.Count > 0)
            {
                for (int c = 0; c < parsed.ColumnCount; c++)
                {
                    string cellText = c < parsed.Header.Count ? parsed.Header[c] : string.Empty;
                    var cell = MakeTableTextBlock(cellText, parsed.Alignments[c], true, tint, showEmoji, openLink, appearance);
                    Border b = WrapCellBorder(cell, GetCellBorderThickness(c, r, parsed.ColumnCount, rowCount, bw), borderBrush);
                    b.Background = appearance?.TableHeaderFillBrush ?? ThemeBrush(appearance, Color.FromRgb(0xE2, 0xEA, 0xFC), Color.FromRgb(0x2F, 0x3B, 0x52));
                    Grid.SetRow(b, r); Grid.SetColumn(b, c);
                    grid.Children.Add(b);
                }
                r++;
            }
            for (int rowIndex = 0; rowIndex < parsed.Rows.Count; rowIndex++)
            {
                var cells = parsed.Rows[rowIndex];
                for (int c = 0; c < parsed.ColumnCount; c++)
                {
                    string cellText = c < cells.Count ? cells[c] : string.Empty;
                    var cell = MakeTableTextBlock(cellText, parsed.Alignments[c], false, tint, showEmoji, openLink, appearance);
                    int cellRow = r + rowIndex;
                    Border b = WrapCellBorder(cell, GetCellBorderThickness(c, cellRow, parsed.ColumnCount, rowCount, bw), borderBrush);
                    Grid.SetRow(b, cellRow); Grid.SetColumn(b, c);
                    grid.Children.Add(b);
                }
            }
            return grid;
        }

        public static FlowDocument Build(string markdown, double pageWidth, Action<string> openLink, Brush emojiBrush, bool showEmoji = true, ChatAppearanceSettings appearance = null)
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                TextAlignment = TextAlignment.Left,
                // 宽度弹性化（2026-10-08，docs/plans/2026-10-08-elastic-markdown.md）：
                // 不设 PageWidth（Auto）——文档随宿主 RichTextBox 宽度原生重排（浏览器
                /// reflow 对位）；pageWidth 参数仅作表格初始列宽的适配基准。改宽走
                /// RefitTables 增量重设列宽，零重建零重解析。
                // 整篇默认文字色跟随主题（暗色主题下为浅色，兜底段落继承链）。
                Foreground = appearance?.TextBrush,
                // Composite font: Microsoft YaHei for CJK/Latin, Segoe UI Emoji for
                // colour emoji glyphs, Segoe UI Symbol for arrows/symbols. Without
                // the fallback, emoji render black-and-white and symbols become boxes.
                FontFamily = ChatFonts.Body,
                FontSize = 13.5
            };

            foreach (var block in BuildBlocks(markdown, pageWidth, openLink, emojiBrush, showEmoji, appearance))
                doc.Blocks.Add(block);
            return doc;
        }

        /// <summary>把 markdown 解析成块列表(Paragraph/List/代码块/表格/引用等)，不创建 FlowDocument。
        /// 供增量渲染器(StreamingMarkdownRenderer)复用：定稿块只生成一次，活跃块每 token 重生成。</summary>
        public static List<Block> BuildBlocks(string markdown, double pageWidth, Action<string> openLink, Brush emojiBrush, bool showEmoji, ChatAppearanceSettings appearance = null)
        {
            var blocks = new List<Block>();
            // Tint brush for emoji/symbol glyphs. Independent of showEmoji:
            // showEmoji controls *whether* emoji appear at all, the brush only
            // controls their colour (Theme Color in Settings).
            Brush tint = emojiBrush ?? ChatFonts.EmojiBrush;
            appearance ??= new ChatAppearanceSettings();

            var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var paragraphLines = new List<string>();
            var listItems = new List<string>();
            var codeLines = new List<string>();
            var quoteLines = new List<string>();
            var tableLines = new List<string>();
            bool inCodeBlock = false;
            bool inTableBlock = false;
            string codeLanguage = string.Empty;

            void FlushParagraph()
            {
                if (paragraphLines.Count == 0) return;
                var text = string.Join("\n", paragraphLines).Trim();
                if (text.Length > 0)
                {
                    var p = CreateParagraph(text, openLink, 0, FontWeights.Normal, tint, showEmoji, appearance);
                    p.Margin = new Thickness(0, 0, 0, 8);
                    blocks.Add(p);
                }
                paragraphLines.Clear();
            }

            void FlushList()
            {
                if (listItems.Count == 0) return;
                var list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(6, 0, 0, 8) };
                foreach (var item in listItems)
                {
                    var p = CreateParagraph(item, openLink, 0, FontWeights.Normal, tint, showEmoji, appearance);
                    p.Margin = new Thickness(0);
                    list.ListItems.Add(new ListItem(p));
                }
                blocks.Add(list);
                listItems.Clear();
            }

            void FlushCode()
            {
                if (codeLines.Count == 0) return;
                string codeText = string.Join("\n", codeLines);

                var codeBox = new TextBox
                {
                    Text = codeText,
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    // 对齐其余只读编辑器（CreateReadOnlyTextBox/RichTextBox 均 IsTabStop=false）：
                    // 消息根已吞内容发起的 BringIntoView，Tab 聚焦到裁切中的代码卡将不再自动
                    // 滚入——直接不参与 Tab 序，鼠标点击聚焦/拖选不受影响。
                    IsTabStop = false,
                    TextWrapping = CardIconButtons.CodeWrapChoice ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Foreground = ThemeBrush(appearance, Color.FromRgb(0x1F, 0x29, 0x37), Color.FromRgb(0xE8, 0xE8, 0xEC)),
                    FontFamily = ChatFonts.Code,
                    FontSize = 12.5,
                    // 顶部预留带：给浮层的语言标签+按钮让位（不再占独立标题行）。
                    Padding = new Thickness(0, 28, 0, 0),
                    Margin = new Thickness(0),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
                };
                // 屏蔽列表级竖向细滚动条隐式样式，换上两表对比同款的横向浮层样式
                // （样式与思考/工具卡共用，见 CardIconButtons）。
                CardIconButtons.ApplyHorizontalScrollBar(codeBox, appearance != null && appearance.IsDark);

                // 浮层动作区：常显的「换行」切换 + 「复制」，叠在代码区顶部右上角。
                var actions = CardIconButtons.CreateCodeActions(codeText, appearance,
                    on => codeBox.TextWrapping = on ? TextWrapping.Wrap : TextWrapping.NoWrap);
                actions.HorizontalAlignment = HorizontalAlignment.Right;
                actions.VerticalAlignment = VerticalAlignment.Top;
                actions.Margin = new Thickness(0, 2, 2, 0);

                var title = CreateCodeLanguageLabel(codeLanguage, appearance);

                var grid = new Grid();
                grid.Children.Add(codeBox);
                grid.Children.Add(title);
                grid.Children.Add(actions);

                var border = new Border
                {
                    Margin = new Thickness(0, 0, 0, 8),
                    Padding = new Thickness(12, 10, 12, 10),
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1),
                    BorderBrush = ThemeBrush(appearance, Color.FromRgb(0xD7, 0xDE, 0xE7), Color.FromRgb(0x3A, 0x3A, 0x44)),
                    Background = ThemeBrush(appearance, Color.FromRgb(0xF8, 0xFA, 0xFC), Color.FromRgb(0x26, 0x26, 0x2E)),
                    Child = grid
                };

                blocks.Add(new BlockUIContainer(border));
                codeLines.Clear();
                codeLanguage = string.Empty;
            }

            void FlushQuotes()
            {
                if (quoteLines.Count == 0) return;
                var p = CreateParagraph(string.Join("\n", quoteLines), openLink, 0, FontWeights.Normal, tint, showEmoji, appearance);
                p.Margin = new Thickness(8, 0, 0, 8);
                p.Padding = new Thickness(8, 2, 0, 2);
                p.Foreground = ThemeBrush(appearance, Color.FromRgb(0x56, 0x5A, 0x5E), Color.FromRgb(0xC0, 0xC0, 0xC8));
                p.Background = ThemeBrush(appearance, Color.FromRgb(0xF8, 0xF8, 0xFA), Color.FromRgb(0x23, 0x23, 0x29));
                blocks.Add(p);
                quoteLines.Clear();
            }

            void FlushTable()
            {
                if (tableLines.Count == 0) return;

                var parsed = TryParseTable(tableLines);
                if (parsed == null)
                {
                    foreach (var line in tableLines)
                    {
                        var p = CreateParagraph(line, openLink, 0, FontWeights.Normal, tint, showEmoji, appearance);
                        p.Margin = new Thickness(0, 0, 0, 8);
                        blocks.Add(p);
                    }
                    tableLines.Clear();
                    return;
                }

                blocks.Add(CreateTableBlock(parsed, pageWidth, openLink, tint, showEmoji, appearance));
                tableLines.Clear();
            }

            foreach (var rawLine in lines)
            {
                var line = rawLine ?? string.Empty;

                if (line.StartsWith("```"))
                {
                    FlushParagraph();
                    FlushList();
                    FlushQuotes();
                    FlushTable();
                    if (inCodeBlock)
                    {
                        FlushCode();
                        inCodeBlock = false;
                    }
                    else
                    {
                        inCodeBlock = true;
                        codeLanguage = line.Substring(3).Trim();
                    }
                    continue;
                }

                if (inCodeBlock)
                {
                    codeLines.Add(line);
                    continue;
                }

                bool looksLikeTable = line.Contains("|") && line.Trim().Length > 0;
                if (looksLikeTable)
                {
                    FlushParagraph();
                    FlushList();
                    FlushQuotes();
                    inTableBlock = true;
                    tableLines.Add(line);
                    continue;
                }
                if (inTableBlock)
                {
                    FlushTable();
                    inTableBlock = false;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    FlushParagraph();
                    FlushList();
                    FlushQuotes();
                    continue;
                }

                if (line.StartsWith("#"))
                {
                    FlushParagraph();
                    FlushList();
                    FlushQuotes();
                    int level = 0;
                    while (level < line.Length && line[level] == '#') level++;
                    var text = line.Substring(level).Trim();
                    var p = CreateParagraph(text, openLink, level, FontWeights.SemiBold, tint, showEmoji, appearance);
                    p.Margin = new Thickness(0, 4, 0, 8);
                    blocks.Add(p);
                    continue;
                }

                if (line.StartsWith("- ") || line.StartsWith("* "))
                {
                    FlushParagraph();
                    FlushQuotes();
                    listItems.Add(line.Substring(2).Trim());
                    continue;
                }

                if (line.StartsWith(">"))
                {
                    FlushParagraph();
                    FlushList();
                    quoteLines.Add(line.TrimStart('>', ' '));
                    continue;
                }

                paragraphLines.Add(line);
            }

            FlushParagraph();
            FlushList();
            FlushQuotes();
            FlushTable();
            FlushCode();
            return blocks;
        }

        /// <summary>定稿表格块：用原生 FlowDocument <see cref="Table"/>(而非 BlockUIContainer+Grid)。
        /// 关键原因：原生 Table 的 TableCell 文本属于主 RichTextBox 文档，可被鼠标选中复制；
        /// 而 BlockUIContainer 内嵌的 TextBlock 文本 RichTextBox 选择不延伸进去，无法复制。
        /// 右边框问题：FlowDocument Table 的 TableCell 最右列右边框有已知渲染 bug(被文本格式化器吞)。
        /// 定稿表格块：用原生 FlowDocument <see cref="Table"/>(而非 BlockUIContainer+Grid)。
        /// 关键原因：原生 Table 的 TableCell 文本属于主 RichTextBox 文档，可被鼠标选中复制；
        /// 而 BlockUIContainer 内嵌的 TextBlock 文本 RichTextBox 选择不延伸进去，无法复制。
        /// 边框画法：采用"每条线唯一归属"——每个 TableCell 画自己的右、下边框(含表格右/下
        /// 外边框)，首列加画左、首行加画上。Table 级不画边框(BorderThickness=0)。
        /// 这样每条线都在 TableCell 自身 OnRender 内绘制(背景先、边框线后)，不透明表头背景
        /// 无法遮盖右边框；且无重叠变粗。</summary>
        private static Table CreateTableBlock(ParsedTable tableData, double availableWidth, Action<string> openLink, Brush emojiBrush, bool showEmoji, ChatAppearanceSettings appearance)
        {
            double bw = GetTableBorderWidth(appearance);
            Brush borderBrush = GetTableBorderBrush(appearance);
            Brush headerFill = appearance?.TableHeaderFillBrush ?? ThemeBrush(appearance, Color.FromRgb(0xE2, 0xEA, 0xFC), Color.FromRgb(0x2F, 0x3B, 0x52));

            var table = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 0, 0, 10),
                // 不画 Table 级边框：所有边框线由 TableCell 自身负责，避免被 Cell Background 遮盖。
                BorderThickness = new Thickness(0)
            };

            // 列宽：按理想宽度比例缩放到可用宽度。原生 Table 严格尊重绝对像素 TableColumn.Width。
            double contentWidth = Math.Max(1, availableWidth);
            double[] colWidths = ComputeNativeColumnPixelWidths(tableData, contentWidth);
            for (int c = 0; c < tableData.ColumnCount; c++)
                table.Columns.Add(new TableColumn { Width = new GridLength(colWidths[c], GridUnitType.Pixel) });

            var rowGroup = new TableRowGroup();
            table.RowGroups.Add(rowGroup);

            int rowCount = (tableData.Header.Count > 0 ? 1 : 0) + tableData.Rows.Count;

            int r = 0;
            if (tableData.Header.Count > 0)
            {
                var headerRow = new TableRow();
                for (int c = 0; c < tableData.ColumnCount; c++)
                {
                    string cellText = c < tableData.Header.Count ? tableData.Header[c] : string.Empty;
                    headerRow.Cells.Add(CreateNativeTableCell(cellText, tableData.Alignments[c], openLink, emojiBrush, showEmoji,
                        c, r, tableData.ColumnCount, rowCount, bw, borderBrush, appearance));
                    // 表头底色：每格单独填(TableRow.Background 不够可靠)。
                    headerRow.Cells[c].Background = headerFill;
                }
                rowGroup.Rows.Add(headerRow);
                r++;
            }
            for (int rowIndex = 0; rowIndex < tableData.Rows.Count; rowIndex++)
            {
                var row = new TableRow();
                var cells = tableData.Rows[rowIndex];
                for (int c = 0; c < tableData.ColumnCount; c++)
                {
                    string cellText = c < cells.Count ? cells[c] : string.Empty;
                    row.Cells.Add(CreateNativeTableCell(cellText, tableData.Alignments[c], openLink, emojiBrush, showEmoji,
                        c, r + rowIndex, tableData.ColumnCount, rowCount, bw, borderBrush, appearance));
                }
                rowGroup.Rows.Add(row);
            }
            // 弹性化注册：ParsedTable 挂弱表——改宽时 RefitTables 据此增量重设列宽
            // （不重解析 markdown；构建后 parsed 无 mutate，复用安全，评审A-6）
            _tableData.Add(table, tableData);
            return table;
        }

        // ── 宽度弹性化：表格数据注册与增量重设 ──
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Table, ParsedTable> _tableData
            = new System.Runtime.CompilerServices.ConditionalWeakTable<Table, ParsedTable>();

        /// <summary>宽度变化后增量重设文档内全部表格列宽：只改 TableColumn.Width DP，
        /// WPF 增量重排该表（行/单元格不重建、markdown 不重解析）。变宽方向多数表
        /// 列宽不变（未超宽时算法返回与宽度无关的理想值）→ 零排版成本。</summary>
        public static void RefitTables(FlowDocument doc, double newAvailableWidth)
        {
            if (doc == null || newAvailableWidth <= 0) return;
            foreach (var block in doc.Blocks)
                if (block is Table t && _tableData.TryGetValue(t, out var parsed))
                {
                    var widths = ComputeTableColumnWidths(parsed, Math.Max(1, newAvailableWidth));
                    for (int c = 0; c < t.Columns.Count && c < widths.Length; c++)
                        t.Columns[c].Width = new GridLength(widths[c], GridUnitType.Pixel);
                }
        }

        /// <summary>定稿原生 Table 的单元格：每条边框线唯一归属，避免重叠。
        /// 右、下：所有单元格都画(内部分隔线 + 表格外边框)。
        /// 左：仅首列画(表格左外边框)；其余列左分隔线由左邻列"右"提供。
        /// 上：仅首行画(表格上外边框)；其余行上分隔线由上一行"下"提供。
        /// 边框线在 Cell 自身 OnRender 内绘制(背景先、边框后)，不被表头 Background 遮盖。</summary>
        private static TableCell CreateNativeTableCell(string text, TextAlignment alignment, Action<string> openLink,
            Brush emojiBrush, bool showEmoji, int col, int row, int columnCount, int rowCount, double bw, Brush borderBrush,
            ChatAppearanceSettings appearance = null)
        {
            var paragraph = CreateParagraph(text ?? string.Empty, openLink, 0, FontWeights.Normal, emojiBrush, showEmoji, appearance);
            paragraph.Margin = new Thickness(0);
            paragraph.TextAlignment = alignment;

            double left = col == 0 ? bw : 0;
            double top = row == 0 ? bw : 0;

            return new TableCell(paragraph)
            {
                Padding = new Thickness(6, 3, 6, 3),
                BorderThickness = new Thickness(left, top, bw, bw),
                BorderBrush = borderBrush
            };
        }

        /// <summary>定稿原生 Table 的列宽(绝对像素)：内容自适应策略，委托 ComputeTableColumnWidths。
        /// availableWidth 为已扣除左右外框后的内容宽度；列宽之和可能小于它(窄表格自然宽，靠左)，
        /// 仅当内容超出时才压缩到该宽度。</summary>
        private static double[] ComputeNativeColumnPixelWidths(ParsedTable tableData, double availableWidth)
            => ComputeTableColumnWidths(tableData, availableWidth);

        // ── 列宽测量与分配 ──
        // 内容自适应策略：列宽取各列内容所需最大宽度(理想宽度)，表格总宽=各列之和，
        // 内容少时表格窄、靠左显示、右边留白(类似 GitHub/VSCode markdown 表格)；
        // 只有总宽超出可用宽度时才贪心压缩——窄列保持可读宽度，超出额由宽列换行承担。

        private static double[] ComputeIdealColumnWidths(ParsedTable tableData)
        {
            const double minColWidth = 30;   // 最小列宽，保证窄列可读可点
            // 单元格内容水平开销：单元格 Border 左右 padding 各 6px(12) + TextBlock 自身 padding 左右各 2px(4)，
            // 再加 2px 抗字体/DPI 差异余量。测量值必须覆盖全部内边距，否则接近边界的文字会被迫换行。
            const double cellPadding = 18;

            int cols = tableData.ColumnCount;
            var ideals = new double[cols];
            for (int c = 0; c < cols; c++) ideals[c] = minColWidth;

            // 表头参与测量(加粗，略宽)。注意：用原始文本测量，不调 StripMarkdown——
            // StripMarkdown 会删掉 _ 等字符(如 PL_Result→PLResult)，导致测量低估、
            // 实际渲染时带下划线的文字溢出换行。直接测原始文本最准确(且只会略高估含
            // *bold*/`code` 的单元格，让列稍宽，更安全不会换行)。
            for (int c = 0; c < cols && c < tableData.Header.Count; c++)
                ideals[c] = Math.Max(ideals[c], MeasureTextPixels(tableData.Header[c], true) + cellPadding);
            foreach (var row in tableData.Rows)
                for (int c = 0; c < cols && c < row.Count; c++)
                    ideals[c] = Math.Max(ideals[c], MeasureTextPixels(row[c], false) + cellPadding);

            return ideals;
        }

        /// <summary>内容自适应列宽(绝对像素)，定稿与流式路径共用。
        /// 策略：先用各列内容最大测量宽度(理想宽度，下限 TableReadableMinColWidth)。
        /// 若总和 ≤ 可用宽度 → 直接用理想宽度(表格自然宽度，靠左，右边留白)。
        /// 若总和 > 可用宽度 → 贪心压缩：先保证每列可读下限，剩余空间按各列
        /// (理想-下限)的超出额比例分配，让窄列保持可读、宽列换行承担压缩，
        /// 总和收敛到可用宽度。availableWidth<=0 时回退理想宽度。</summary>
        private static double[] ComputeTableColumnWidths(ParsedTable tableData, double availableWidth)
        {
            double min = TableReadableMinColWidth;
            var ideals = ComputeIdealColumnWidths(tableData);
            int cols = ideals.Length;
            for (int c = 0; c < cols; c++)
                ideals[c] = Math.Max(min, ideals[c]);

            if (availableWidth <= 0)
                return ideals;

            double total = 0;
            for (int c = 0; c < cols; c++) total += ideals[c];
            if (total <= availableWidth + 0.5)
                return ideals;  // 自然宽度，未超可用宽度。

            // 贪心压缩：先保证每列可读下限，剩余可用空间按各列超出额比例分配。
            double minTotal = cols * min;
            double widths;
            var result = new double[cols];
            if (availableWidth <= minTotal + 0.5)
            {
                // 可用宽度连最小可读宽度都放不下：均分，保证不超宽(牺牲可读性)。
                double even = availableWidth / cols;
                for (int c = 0; c < cols; c++) result[c] = even;
                return result;
            }

            double spare = availableWidth - minTotal;           // 满足所有下限后的剩余空间
            double excess = 0;                                  // 各列超出下限的总额
            for (int c = 0; c < cols; c++) excess += (ideals[c] - min);
            for (int c = 0; c < cols; c++)
            {
                double share = excess > 0 ? (ideals[c] - min) / excess * spare : 0;
                result[c] = min + share;
            }
            return result;
        }

        /// <summary>用 FormattedText 测量文本的真实渲染像素宽度。字号 13.5(与 CreateParagraph
        /// 默认一致)，字体 ChatFonts.Body。isHeader=true 时按加粗测(表头略宽)。
        /// 测量失败(字体/DPI 异常)时回退到字符数估算，保证不崩。</summary>
        private static double MeasureTextPixels(string text, bool isHeader)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                double pixelsPerDip = GetPixelsPerDip();
                var ft = new FormattedText(
                    text,
                    System.Globalization.CultureInfo.CurrentCulture,
                    System.Windows.FlowDirection.LeftToRight,
                    new Typeface(ChatFonts.Body, FontStyles.Normal,
                        isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                        FontStretches.Normal),
                    13.5,
                    Brushes.Black,
                    pixelsPerDip);
                return ft.Width;
            }
            catch
            {
                // 回退：CJK/全角算 2，其余算 1，按 7.5px/单位估算。
                double w = 0;
                foreach (var ch in text) w += IsWide(ch) ? 2 : 1;
                return w * 7.5;
            }
        }

        /// <summary>当前 DPI 因子(FormattedText 的 pixelsPerDip 参数需要)。从
        /// PresentationSource 取设备变换矩阵；取不到(无活动视觉树)时兜底 1.0(96dpi)。</summary>
        private static double GetPixelsPerDip()
        {
            try
            {
                var src = PresentationSource.FromVisual(Application.Current?.MainWindow);
                if (src != null && src.CompositionTarget != null)
                {
                    double dpi = src.CompositionTarget.TransformToDevice.M11;
                    if (dpi > 0) return dpi;
                }
            }
            catch { }
            return 1.0;
        }

        private static bool IsWide(char ch)
        {
            // CJK Unified, Hiragana, Katakana, Hangul, CJK punctuation, full-width forms.
            if (ch >= 0x1100 && ch <= 0x115F) return true;       // Hangul Jamo
            if (ch >= 0x2E80 && ch <= 0x303E) return true;       // CJK radicals / punctuation
            if (ch >= 0x3040 && ch <= 0x33FF) return true;       // Hiragana/Katakana/CJK sym
            if (ch >= 0x3400 && ch <= 0x4DBF) return true;       // CJK Ext A
            if (ch >= 0x4E00 && ch <= 0x9FFF) return true;       // CJK Unified
            if (ch >= 0xA000 && ch <= 0xA4CF) return true;       // Yi
            if (ch >= 0xAC00 && ch <= 0xD7A3) return true;       // Hangul Syllables
            if (ch >= 0xF900 && ch <= 0xFAFF) return true;       // CJK Compat
            if (ch >= 0xFE30 && ch <= 0xFE4F) return true;       // CJK Compat Forms
            if (ch >= 0xFF00 && ch <= 0xFF60) return true;       // Fullwidth Forms
            if (ch >= 0xFFE0 && ch <= 0xFFE6) return true;       // Fullwidth signs
            if (ch >= 0x20000 && ch <= 0x2FFFD) return true;     // CJK Ext B-F
            return false;
        }

        private static double GetTableBorderWidth(ChatAppearanceSettings appearance)
        {
            // 强制整像素(≥1)：WPF 亚像素边框(如 0.5px)在不同行高/列宽下落点不同，
            // 抗锯齿使同一表格内线条粗细不均(表头行因加粗行高不同尤其明显)。
            // 整数像素 + UseLayoutRounding/SnapsToDevicePixels 保证所有线条粗细一致。
            double configured = Math.Max(0.5, appearance?.TableBorderWidth ?? 0.5);
            return Math.Max(1, Math.Ceiling(configured));
        }

        /// <summary>按主题选择颜色：暗色主题(IsDark)用 dark，否则用 light。
        /// 渲染层各处硬编码色统一经此切换，保证暗黑方案下文字/边框可读。</summary>
        private static SolidColorBrush ThemeBrush(ChatAppearanceSettings appearance, Color light, Color dark)
            => new SolidColorBrush(appearance != null && appearance.IsDark ? dark : light);

        /// <summary>渲染用边框画笔。配置宽度小于渲染整像素宽度时(如 0.5→渲染1px)，
        /// 按比例降低不透明度补偿，保持视觉细线感；物理整像素线渲染清晰、粗细一致。
        /// Frozen 以提升性能(表格可能含大量单元格)。</summary>
        private static Brush GetTableBorderBrush(ChatAppearanceSettings appearance)
        {
            double configured = Math.Max(0.5, appearance?.TableBorderWidth ?? 0.5);
            double renderW = Math.Max(1, Math.Ceiling(configured));
            double opacity = Math.Min(1, configured / renderW);
            Color color = (appearance?.TableBorderBrush as SolidColorBrush)?.Color
                          ?? (appearance != null && appearance.IsDark
                              ? Color.FromRgb(0x4A, 0x4A, 0x55)
                              : Color.FromRgb(0xC8, 0xC8, 0xC8));
            var brush = new SolidColorBrush(color) { Opacity = opacity };
            brush.Freeze();
            return brush;
        }

        private static ParsedTable? TryParseTable(List<string> lines)
        {
            if (lines == null || lines.Count < 2)
                return null;

            var header = SplitTableRow(lines[0]);
            var separator = SplitTableRow(lines[1]);
            if (header.Count == 0 || separator.Count == 0 || header.Count != separator.Count)
                return null;

            var alignments = new List<TextAlignment>();
            foreach (var cell in separator)
            {
                if (!IsTableSeparatorCell(cell))
                    return null;

                alignments.Add(ParseAlignment(cell));
            }

            var rows = new List<List<string>>();
            for (int i = 2; i < lines.Count; i++)
            {
                var row = SplitTableRow(lines[i]);
                if (row.Count == 0)
                    continue;

                while (row.Count < header.Count)
                    row.Add(string.Empty);

                if (row.Count > header.Count)
                    row = row.Take(header.Count).ToList();

                rows.Add(row);
            }

            return new ParsedTable(header, rows, alignments);
        }

        private static List<string> SplitTableRow(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return new List<string>();

            string trimmed = line.Trim();
            if (trimmed.StartsWith("|", StringComparison.Ordinal))
                trimmed = trimmed.Substring(1);
            if (trimmed.EndsWith("|", StringComparison.Ordinal))
                trimmed = trimmed.Substring(0, trimmed.Length - 1);

            return trimmed
                .Split(new[] { '|' }, StringSplitOptions.None)
                .Select(cell => cell.Trim())
                .ToList();
        }

        private static bool IsTableSeparatorCell(string cell)
        {
            if (string.IsNullOrWhiteSpace(cell))
                return false;

            bool hasDash = false;
            foreach (char ch in cell)
            {
                if (ch == '-')
                {
                    hasDash = true;
                    continue;
                }

                if (ch != ':' && ch != ' ')
                    return false;
            }

            return hasDash;
        }

        private static TextAlignment ParseAlignment(string cell)
        {
            string trimmed = (cell ?? string.Empty).Trim();
            bool left = trimmed.StartsWith(":", StringComparison.Ordinal);
            bool right = trimmed.EndsWith(":", StringComparison.Ordinal);

            if (left && right) return TextAlignment.Center;
            if (right) return TextAlignment.Right;
            return TextAlignment.Left;
        }

        private static Paragraph CreateParagraph(string text, Action<string> openLink, int headingLevel, FontWeight weight, Brush emojiBrush, bool showEmoji,
            ChatAppearanceSettings appearance = null)
        {
            double fontSize = 13.5;
            if (headingLevel == 1) fontSize = 22;
            else if (headingLevel == 2) fontSize = 18;
            else if (headingLevel == 3) fontSize = 16;
            else if (headingLevel >= 4) fontSize = 14;

            var paragraph = new Paragraph
            {
                FontSize = fontSize,
                FontWeight = weight,
                Margin = new Thickness(0),
                // 正文文字色跟随主题（暗色主题下为浅色）。
                Foreground = appearance?.TextBrush
            };

            // 行间距倍数（2026-10-04 用户反馈"行文字贴太紧"）：MaxHeight 策略下
            // LineHeight 是行高下限——1.0 倍时等于自然行高（无变化），>1 只放宽
            // 不收紧，高字形回退（emoji/符号）不会被裁切。
            double lineMult = appearance?.LineHeightMultiplier ?? 1.0;
            if (lineMult > 1.001)
            {
                paragraph.LineHeight = fontSize * 1.32 * lineMult;
                paragraph.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            }

            foreach (var inline in ParseInlines(text, openLink, emojiBrush, showEmoji, appearance))
                paragraph.Inlines.Add(inline);

            return paragraph;
        }

        private static IEnumerable<Inline> ParseInlines(string text, Action<string> openLink, Brush emojiBrush, bool showEmoji,
            ChatAppearanceSettings appearance = null)
        {
            int idx = 0;
            while (idx < text.Length)
            {
                var linkMatch = LinkRegex.Match(text, idx);
                int nextSpecial = FindNextSpecial(text, idx);

                if (linkMatch.Success && linkMatch.Index == idx)
                {
                    var link = new Hyperlink(new Run(linkMatch.Groups[1].Value))
                    {
                        Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0x71, 0xE3))
                    };
                    string url = linkMatch.Groups[2].Value;
                    link.Click += (_, __) => openLink?.Invoke(url);
                    yield return link;
                    idx += linkMatch.Length;
                    continue;
                }

                if (text[idx] == '`')
                {
                    int end = text.IndexOf('`', idx + 1);
                    if (end > idx)
                    {
                    yield return new Run(text.Substring(idx + 1, end - idx - 1))
                    {
                        FontFamily = ChatFonts.Code,
                        Background = ThemeBrush(appearance, Color.FromRgb(0xF3, 0xF4, 0xF6), Color.FromRgb(0x30, 0x30, 0x3A))
                    };
                        idx = end + 1;
                        continue;
                    }
                }

                if (idx + 1 < text.Length && text[idx] == '*' && text[idx + 1] == '*')
                {
                    int end = text.IndexOf("**", idx + 2, StringComparison.Ordinal);
                    if (end > idx)
                    {
                        string boldText = text.Substring(idx + 2, end - idx - 2);
                        var bold = new Bold();
                        foreach (var r in MakeEmojiAwareRuns(boldText, emojiBrush, showEmoji)) bold.Inlines.Add(r);
                        yield return bold;
                        idx = end + 2;
                        continue;
                    }
                }

                if (text[idx] == '*')
                {
                    int end = text.IndexOf('*', idx + 1);
                    if (end > idx)
                    {
                        string italicText = text.Substring(idx + 1, end - idx - 1);
                        var italic = new Italic();
                        foreach (var r in MakeEmojiAwareRuns(italicText, emojiBrush, showEmoji)) italic.Inlines.Add(r);
                        yield return italic;
                        idx = end + 1;
                        continue;
                    }
                }

                int plainEnd = text.Length;
                if (nextSpecial >= idx) plainEnd = Math.Min(plainEnd, nextSpecial);
                if (linkMatch.Success && linkMatch.Index > idx) plainEnd = Math.Min(plainEnd, linkMatch.Index);
                if (plainEnd <= idx) plainEnd = idx + 1;
                foreach (var r in MakeEmojiAwareRuns(text.Substring(idx, plainEnd - idx), emojiBrush, showEmoji))
                    yield return r;
                idx = plainEnd;
            }
        }

        /// <summary>
        /// Split a plain-text fragment into Runs, tinting emoji/symbol characters
        /// with <paramref name="emojiBrush"/> so they render as a deliberate
        /// monochrome glyph rather than washed-out grey/black. The brush comes
        /// from <c>ChatAppearanceSettings.EmojiBrush</c> (Theme Color in Settings).
        /// When <paramref name="showEmoji"/> is false, emoji/symbol characters
        /// are stripped entirely (matching the legacy WinForms behaviour where
        /// <c>GetEmojiColor</c> returns <c>Color.Empty</c>).
        /// </summary>
        private static IEnumerable<Run> MakeEmojiAwareRuns(string text, Brush emojiBrush, bool showEmoji)
        {
            if (string.IsNullOrEmpty(text))
            {
                yield return new Run(text ?? string.Empty);
                yield break;
            }

            // ShowEmoji off: drop emoji/symbol characters, keep plain text.
            if (!showEmoji)
            {
                var filtered = new System.Text.StringBuilder();
                for (int i = 0; i < text.Length; i++)
                {
                    if (char.IsHighSurrogate(text, i)) { i++; continue; } // skip surrogate pair
                    char c = text[i];
                    if (MarkdownToLayout.IsBmpEmoji(c, text, i)) continue; // BMP emoji/symbol
                    if (c == '\uFE0F' || c == '\u200D') continue;          // VS16 / ZWJ
                    filtered.Append(c);
                }
                if (filtered.Length > 0)
                    yield return new Run(filtered.ToString());
                yield break;
            }

            var sb = new System.Text.StringBuilder();
            bool curEmoji = false;

            for (int i = 0; i < text.Length; i++)
            {
                bool isHighSurrogate = char.IsHighSurrogate(text, i);
                bool isEmoji = isHighSurrogate || MarkdownToLayout.IsBmpEmoji(text[i], text, i);

                // Keycap sequence: base + FE0F + 20E3 (e.g. 1️⃣) — treat base as emoji too
                if (!isEmoji && i + 2 < text.Length
                    && text[i + 1] == '\uFE0F' && text[i + 2] == '\u20E3')
                {
                    isEmoji = true;
                }

                if (isEmoji != curEmoji && sb.Length > 0)
                {
                    yield return MakeRun(sb.ToString(), curEmoji, emojiBrush);
                    sb.Clear();
                }

                curEmoji = isEmoji;
                sb.Append(text[i]);
                if (isHighSurrogate && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    sb.Append(text[++i]); // consume low surrogate as one unit
            }

            if (sb.Length > 0)
                yield return MakeRun(sb.ToString(), curEmoji, emojiBrush);
        }

        private static Run MakeRun(string text, bool emoji, Brush emojiBrush)
        {
            return emoji
                ? new Run(text)
                {
                    Foreground = emojiBrush ?? ChatFonts.EmojiBrush,
                    FontFamily = ChatFonts.EmojiRun
                }
                : new Run(text);
        }

        private static int FindNextSpecial(string text, int start)
        {
            int next = text.Length;
            int code = text.IndexOf('`', start);
            if (code >= 0) next = Math.Min(next, code);
            int strong = text.IndexOf("**", start, StringComparison.Ordinal);
            if (strong >= 0) next = Math.Min(next, strong);
            int italic = text.IndexOf('*', start);
            if (italic >= 0) next = Math.Min(next, italic);
            int link = text.IndexOf('[', start);
            if (link >= 0) next = Math.Min(next, link);
            return next;
        }

        // 代码卡浮层语言标签：叠在代码区顶部预留带的左上角，非交互（不挡文本选择/点击）。
        private static TextBlock CreateCodeLanguageLabel(string codeLanguage, ChatAppearanceSettings appearance)
        {
            return new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(codeLanguage) ? "Code" : codeLanguage,
                Foreground = ThemeBrush(appearance, Color.FromRgb(0x6B, 0x72, 0x80), Color.FromRgb(0xA0, 0xA0, 0xA8)),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(2, 4, 0, 0)
            };
        }


        private sealed class ParsedTable
        {
            public ParsedTable(List<string> header, List<List<string>> rows, List<TextAlignment> alignments)
            {
                Header = header;
                Rows = rows;
                Alignments = alignments;
                ColumnCount = header.Count;
            }

            public List<string> Header { get; private set; }
            public List<List<string>> Rows { get; private set; }
            public List<TextAlignment> Alignments { get; private set; }
            public int ColumnCount { get; private set; }
        }
    }
}

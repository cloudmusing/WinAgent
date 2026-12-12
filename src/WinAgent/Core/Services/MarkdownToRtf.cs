using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using System.Text;

namespace WinAgent.Core.Services
{
    public static class MarkdownToRtf
    {
        private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder().UsePipeTables().Build();
        private static bool _inHeading;
        private static int _headingFontSize;

        // Color table: 1=code bg(#F5F5F5) 2=inline code text(#C7254E) 3=blockquote(#6A737D)
        private const string FontYaHei = "Microsoft YaHei";
        private const string FontConsolas = "Consolas";
        private const string FontEmoji = "Segoe UI Emoji";

        // Markdig requires a space after ### to recognize ATX headings.
        // LLMs sometimes emit ###📋 without space — insert one.
        private static string FixHeaderSpacing(string md)
        {
            return System.Text.RegularExpressions.Regex.Replace(
                md, @"^(#{1,6})([^#\s\r\n])", "$1 $2",
                System.Text.RegularExpressions.RegexOptions.Multiline);
        }

        // Markdig fails to parse **text：**more as bold when the bold content
        // ends with punctuation and closing ** is immediately followed by text.
        // Insert a space so Markdig can recognize the emphasis delimiter.
        // Lookbehind ensures we match from an opener (preceded by WS/punct/start),
        // not from a closer (preceded by letter/digit) which would span pairs.
        private static string FixBoldClosing(string md)
        {
            return System.Text.RegularExpressions.Regex.Replace(
                md, @"(?<=[\s\p{P}]|^)(\*\*[^*\n]+?\p{P}\*\*)(?=\S)", "$1 ",
                System.Text.RegularExpressions.RegexOptions.Multiline);
        }

        // "** text" (space after **) makes it right-flanking-only (closer, not opener).
        // Remove the space when preceded by punctuation or start of line so it can open.
        private static string FixBoldOpening(string md)
        {
            return System.Text.RegularExpressions.Regex.Replace(
                md, @"(?<=\p{P}|^)\*\* +(?=\S)", "**",
                System.Text.RegularExpressions.RegexOptions.Multiline);
        }

        private static string EnsureBlankLinesBeforeTables(string md)
        {
            var lines = md.Split('\n');
            var result = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                // Detect pipe table header: starts with | and next line is a separator
                if (i + 1 < lines.Length
                    && lines[i].TrimStart().StartsWith("|")
                    && IsTableSeparator(lines[i + 1]))
                {
                    // Insert blank line before if previous line is not blank
                    if (result.Length > 0 && !result.ToString().EndsWith("\n\n") && !result.ToString().EndsWith("\r\n\r\n"))
                        result.AppendLine();
                }
                result.AppendLine(lines[i]);
            }
            return result.ToString();
        }

        private static bool IsTableSeparator(string line)
        {
            var t = line.Trim();
            if (!t.StartsWith("|") || t.Length < 3) return false;
            foreach (char c in t)
                if (c != '|' && c != '-' && c != ':' && c != ' ') return false;
            return true;
        }

        public static string Convert(string markdown)
        {
            markdown = FixHeaderSpacing(markdown);
            markdown = FixBoldOpening(markdown);
            markdown = FixBoldClosing(markdown);
            markdown = EnsureBlankLinesBeforeTables(markdown);
            var document = Markdig.Markdown.Parse(markdown, _pipeline);
            var sb = new StringBuilder();

            // RTF header
            sb.AppendLine(@"{\rtf1\ansi\deff0\uc1");
            sb.AppendLine(@"{\fonttbl{\f0 " + FontYaHei + @";}{\f1 " + FontConsolas + @";}{\f2 " + FontEmoji + @";}}");
            sb.AppendLine(@"{\colortbl;\red245\green245\blue245;\red199\green37\blue78;\red106\green115\blue125;\red0\green122\blue255;\red211\green211\blue211;\red232\green240\blue254;}");
            sb.AppendLine(@"\f0\fs20");

            foreach (var block in document)
                ConvertBlock(sb, block);

            sb.AppendLine("}");
            return sb.ToString();
        }

        // ── Block dispatch ──

        private static void ConvertBlock(StringBuilder sb, Block block)
        {
            switch (block)
            {
                case HeadingBlock h: ConvertHeading(sb, h); break;
                case ParagraphBlock p: ConvertParagraph(sb, p); break;
                case ListBlock l: ConvertList(sb, l); break;
                case QuoteBlock q: ConvertQuote(sb, q); break;
                case ThematicBreakBlock _: ConvertHr(sb); break;
                case FencedCodeBlock c: ConvertCodeBlock(sb, c); break;
                case CodeBlock c: ConvertCodeBlock(sb, c); break;
                case ContainerBlock cb when cb.Count > 0 && cb[0] is TableRow:
                    ConvertTable(sb, cb); break;
            }
        }

        private static void ConvertHeading(StringBuilder sb, HeadingBlock h)
        {
            int[] sizes = { 32, 28, 24, 22, 20, 20 };
            int fs = sizes[System.Math.Min(h.Level, sizes.Length) - 1];
            sb.Append($@"\pard\sa120\b\fs{fs} ");
            _inHeading = true;
            _headingFontSize = fs;
            ConvertInline(sb, h.Inline);
            _inHeading = false;
            sb.AppendLine(@"\b0\fs20\par");
        }

        private static void ConvertParagraph(StringBuilder sb, ParagraphBlock p)
        {
            sb.Append(@"\pard\sa100\fs20 ");
            ConvertInline(sb, p.Inline);
            sb.AppendLine(@"\par");
        }

        private static void ConvertList(StringBuilder sb, ListBlock list)
        {
            foreach (var item in list)
            {
                if (item is ListItemBlock li)
                {
                    string prefix = list.IsOrdered
                        ? li.Order + @". "
                        : @"\bullet ";

                    sb.Append(@"\pard\sa60\li360\fi-180\fs20 ");
                    sb.Append(prefix);

                    foreach (var sub in li)
                    {
                        if (sub is ParagraphBlock sp)
                            ConvertInline(sb, sp.Inline);
                        else
                            ConvertBlock(sb, sub);
                    }
                    sb.AppendLine(@"\par");
                }
            }
        }

        private static void ConvertQuote(StringBuilder sb, QuoteBlock q)
        {
            foreach (var sub in q)
            {
                if (sub is ParagraphBlock p)
                {
                    sb.Append(@"\pard\li400\cf3\fs20 ");
                    ConvertInline(sb, p.Inline);
                    sb.AppendLine(@"\cf0\par");
                }
                else
                {
                    ConvertBlock(sb, sub);
                }
            }
        }

        private static void ConvertHr(StringBuilder sb)
        {
            sb.AppendLine(@"\pard\brdrb\brdrs\brdrw10\brsp20\par");
        }

        private static void ConvertCodeBlock(StringBuilder sb, CodeBlock code)
        {
            sb.AppendLine(@"\pard\li120\sa60\highlight1\f1\fs18");
            foreach (var line in code.Lines)
            {
                EscapeAndAppend(sb, line.ToString());
                sb.AppendLine(@"\line");
            }
            sb.AppendLine(@"\highlight0\f0\fs20\par");
        }

        private static void ConvertTable(StringBuilder sb, ContainerBlock table)
        {
            // Determine column count from first row
            int colCount = 0;
            if (table[0] is TableRow firstRow)
                colCount = firstRow.Count;
            if (colCount == 0) return;

            const int totalWidth = 7000;
            int cellWidth = totalWidth / colCount;

            int rowIndex = 0;
            foreach (var row in table)
            {
                if (row is not TableRow tr) continue;
                bool isHeader = rowIndex == 0;
                bool isOddData = !isHeader && rowIndex % 2 == 0;

                // Row definition
                sb.Append(@"\trowd\trgaph80\trleft0");

                // Per-cell definitions (borders + shading + position)
                for (int i = 0; i < colCount; i++)
                {
                    sb.Append(@"\clbrdrt\brdrs\brdrw10\brdrcf5");
                    sb.Append(@"\clbrdrb\brdrs\brdrw10\brdrcf5");
                    sb.Append(@"\clbrdrl\brdrs\brdrw10\brdrcf5");
                    sb.Append(@"\clbrdrr\brdrs\brdrw10\brdrcf5");

                    if (isHeader)
                        sb.Append(@"\clcbpat6");
                    else if (isOddData)
                        sb.Append(@"\clcbpat1");

                    sb.Append(@"\cellx" + (cellWidth * (i + 1)));
                }

                // Per-cell contents
                for (int i = 0; i < tr.Count && i < colCount; i++)
                {
                    sb.Append(@"\intbl\fs18 ");
                    if (isHeader) sb.Append(@"\b ");

                    var cell = tr[i] as TableCell;
                    if (cell != null)
                    {
                        foreach (var block in cell)
                        {
                            if (block is ParagraphBlock p)
                                ConvertInline(sb, p.Inline);
                        }
                    }

                    sb.Append(@"\cell");
                    if (isHeader) sb.Append(@"\b0");
                }

                sb.AppendLine(@"\row");
                rowIndex++;
            }

            sb.AppendLine(@"\pard\fs20\par");
        }

        // ── Inline dispatch ──

        private static void ConvertInline(StringBuilder sb, ContainerInline? container)
        {
            if (container == null) return;
            foreach (var inline in container)
            {
                switch (inline)
                {
                    case EmphasisInline em:
                        HandleEmphasis(sb, em);
                        break;
                    case CodeInline code:
                        sb.Append(@"\highlight1\f1\fs18\cf2 ");
                        EscapeAndAppend(sb, code.Content);
                        sb.Append(@" \cf0\highlight0\f0\fs20");
                        break;
                    case LineBreakInline _:
                        sb.AppendLine(@"\line ");
                        break;
                    case LinkInline link:
                        sb.Append(@"\ul ");
                        EscapeAndAppend(sb, link.Title ?? link.Url ?? "");
                        sb.Append(@"\ulnone ");
                        break;
                    case LiteralInline lit:
                        EscapeAndAppend(sb, lit.Content.ToString());
                        break;
                }
            }
        }

        private static void HandleEmphasis(StringBuilder sb, EmphasisInline em)
        {
            bool isBold = em.DelimiterCount == 2;
            bool isItalic = em.DelimiterCount == 1;

            if (isBold) sb.Append(@"\b ");
            if (isItalic) sb.Append(@"\i ");

            ConvertInline(sb, em);

            if (isItalic) sb.Append(@"\i0 ");
            if (isBold) sb.Append(@"\b0 ");
        }

        // ── RTF escape ──

        private static void EscapeAndAppend(StringBuilder sb, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\' || c == '{' || c == '}')
                {
                    sb.Append('\\').Append(c);
                }
                else if (char.IsSurrogatePair(text, i))
                {
                    // P2-17:RTF \u 转义要 16 位有符号 short(代理项码点 0xD800-0xDFFF 超出有符号范围,
                    // 需转成 (short) 得到负数)。旧代码用 (int) 输出正值,部分 RTF reader 当 BMP 码点渲染乱码。
                    // 改用 (short) 强制得到负值(如 0xD83D → -9395),符合 RTF 规范,现代 reader 兼容。
                    EmitEmojiChar(sb, $"\\u{(short)text[i]}?\\u{(short)text[i + 1]}?");
                    i++;
                }
                else if (IsBmpEmoji(c, text, i))
                {
                    // BMP emoji 同理用 (short) 保持一致性(>0x7FFF 的 BMP 字符需负值)。
                    EmitEmojiChar(sb, $"\\u{(short)c}?");
                }
                else if (c > 127)
                {
                    sb.Append($"\\u{(int)c}?");
                }
                else
                {
                    // ASCII char — but check if it starts a keycap emoji (e.g. 1;)
                    if (char.IsDigit(c) && i + 2 < text.Length
                        && text[i + 1] == 0xFE0F && text[i + 2] == 0x20E3)
                    {
                        // Render keycap as blue circled number ①②③ with emoji font
                        char circled = (char)(0x2460 + (c - '1'));
                        if (_inHeading)
                            sb.Append($@"\cf4\f2\fs24 \u{(int)circled}?\f0\cf0\fs{_headingFontSize} ");
                        else
                            sb.Append($@"\b\cf4\f2\fs24 \u{(int)circled}?\b0\cf0\f0\fs20 ");
                        i += 2;
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
            }
        }

        private static void EmitEmojiChar(StringBuilder sb, string rtfContent)
        {
            sb.Append(@"\cf4\f2 ");
            sb.Append(rtfContent);
            sb.Append(@"\f0\cf0 ");
        }

        private static bool IsBmpEmoji(char c, string text, int idx)
        {
            int cp = c;
            // Emoji glue characters
            if (cp == 0xFE0F || cp == 0x20E3 || cp == 0x200D) return true;
            // BMP emoji ranges (miscellaneous symbols, dingbats, arrows, etc.)
            if (cp >= 0x2194 && cp <= 0x21AA) return true;
            if (cp >= 0x231A && cp <= 0x231B) return true;
            if (cp == 0x2328 || cp == 0x23CF) return true;
            if (cp >= 0x23E9 && cp <= 0x23F3) return true;
            if (cp >= 0x23F8 && cp <= 0x23FA) return true;
            if (cp == 0x24C2) return true;
            if (cp >= 0x25AA && cp <= 0x25AB) return true;
            if (cp == 0x25B6 || cp == 0x25C0) return true;
            if (cp >= 0x25FB && cp <= 0x25FE) return true;
            if (cp >= 0x2600 && cp <= 0x27BF) return true;
            if (cp >= 0x2934 && cp <= 0x2935) return true;
            if (cp >= 0x2B05 && cp <= 0x2B07) return true;
            if (cp >= 0x2B1B && cp <= 0x2B1C) return true;
            if (cp == 0x2B50 || cp == 0x2B55) return true;
            if (cp == 0x3030 || cp == 0x303D) return true;
            if (cp == 0x3297 || cp == 0x3299) return true;
            return false;
        }
    }
}

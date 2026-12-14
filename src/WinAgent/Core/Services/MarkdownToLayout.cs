using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using WinAgent.Core.Models;

namespace WinAgent.Core.Services
{
    public static class MarkdownToLayout
    {
        private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder().UsePipeTables().Build();

        private const string FontYaHei = "Microsoft YaHei";
        private const string FontConsolas = "Consolas";
        private const string FontEmoji = "Segoe UI Emoji";
        private const int TableCellInset = 4;
        private const int TableCellHorizontalPadding = TableCellInset * 2;
        private const int TableReadableMinColWidth = 48;
        private const int TableAbsoluteMinColWidth = 28;
        private const int TableMaxPracticalMinColWidth = 180;
        private const int TableReadableCjkChars = 3;

        // ── Preprocessing (same as MarkdownToRtf) ──

        private static string FixHeaderSpacing(string md) =>
            Regex.Replace(md, @"^(#{1,6})([^#\s\r\n])", "$1 $2", RegexOptions.Multiline);

        private static string EnsureHeadingsOnNewLine(string md)
        {
            // (?<!\|.*) prevents breaking table cells like | # | or | ### heading |
            md = Regex.Replace(md, @"(?<!\|.*)([^\n])(#{1,6})([^#\s\r\n])", "$1\n$2 $3");
            md = Regex.Replace(md, @"(?<!\|.*)([^\n])(#{1,6}\s)", "$1\n$2");
            return md;
        }

        private static string FixBoldClosing(string md) =>
            Regex.Replace(md, @"(?<=[\s\p{P}]|^)(\*\*[^*\n]+?\p{P}\*\*)(?=\S)", "$1 ", RegexOptions.Multiline);

        private static string FixBoldOpening(string md) =>
            Regex.Replace(md, @"(?<=\p{P}|^)\*\* +(?=\S)", "**", RegexOptions.Multiline);

        private static string EnsureBlankLinesBeforeTables(string md)
        {
            var lines = md.Split('\n');
            var result = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                if (i + 1 < lines.Length
                    && lines[i].TrimStart().StartsWith("|")
                    && IsTableSeparator(lines[i + 1]))
                {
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

        // ── Main entry ──

        public static List<LayoutLine> Convert(string markdown, int contentWidth, Graphics g, Color emojiColor, out int totalHeight,
            Color? tableHeaderColor = null, Color? tableBorderColor = null, float tableBorderWidth = 1f)
        {
            var lines = new List<LayoutLine>();
            if (string.IsNullOrWhiteSpace(markdown))
            {
                totalHeight = 0;
                return lines;
            }

            using (PerfLogger.Scope($"Convert len={markdown.Length} w={contentWidth}"))
            {
                markdown = EnsureHeadingsOnNewLine(markdown);
                markdown = FixHeaderSpacing(markdown);
                markdown = FixBoldOpening(markdown);
                markdown = FixBoldClosing(markdown);
                markdown = EnsureBlankLinesBeforeTables(markdown);

                var document = Markdig.Markdown.Parse(markdown, _pipeline);
                int currentY = 0;

                foreach (var block in document)
                {
                    int prevY = currentY;
                    currentY = ConvertBlock(lines, block, contentWidth, g, currentY, emojiColor, tableHeaderColor, tableBorderColor, tableBorderWidth);
                    int blockH = currentY - prevY;
                    PerfLogger.Write($"  block[{block.GetType().Name}] dy={blockH} y={currentY} \"{block.ToString()?.Substring(0, Math.Min(50, block.ToString()?.Length ?? 0))?.Replace("\n", "\\n")}\"");
                }

                totalHeight = currentY;
                return lines;
            }
        }

        // ── Plain text (user messages, no markdown parsing) ──

        public static List<LayoutLine> ConvertPlain(string text, int contentWidth, Graphics g, out int totalHeight)
        {
            var lines = new List<LayoutLine>();
            if (string.IsNullOrWhiteSpace(text))
            {
                totalHeight = 0;
                return lines;
            }

            var font = FontCache.Get(FontYaHei, 10f);
            int y = 0;
            var rawLines = text.Split('\n');

            foreach (var rawLine in rawLines)
            {
                var lineText = rawLine.TrimEnd('\r');
                if (string.IsNullOrEmpty(lineText))
                {
                    y += Sp(20, g);
                    continue;
                }

                var segs = new List<LayoutSegment>
                {
                    new LayoutSegment
                    {
                        Text = lineText,
                        Font = font,
                        ForeColor = Color.FromArgb(0x1D, 0x1D, 0x1F)
                    }
                };

                var wrapped = WrapSegmentsToLines(segs, contentWidth, g);
                foreach (var wl in wrapped)
                {
                    lines.Add(new LayoutLine { Y = y, Height = wl.Height, Segments = wl.Segments });
                    y += wl.Height;
                }
            }

            totalHeight = y;
            return lines;
        }

        // ── Block dispatch ──

        private static int ConvertBlock(List<LayoutLine> lines, Block block, int cw, Graphics g, int y, Color emojiColor,
            Color? tableHeaderColor, Color? tableBorderColor, float tableBorderWidth)
        {
            switch (block)
            {
                case HeadingBlock h:   return ConvertHeading(lines, h, cw, g, y, emojiColor);
                case ParagraphBlock p: return ConvertParagraph(lines, p, cw, g, y, emojiColor);
                case ListBlock l:      return ConvertList(lines, l, cw, g, y, emojiColor);
                case QuoteBlock q:     return ConvertQuote(lines, q, cw, g, y, emojiColor);
                case ThematicBreakBlock _: return ConvertHr(lines, y);
                case FencedCodeBlock c:  return ConvertCodeBlock(lines, c, cw, g, y);
                case CodeBlock c:        return ConvertCodeBlock(lines, c, cw, g, y);
                case ContainerBlock cb when cb.Count > 0 && cb[0] is TableRow:
                    return ConvertTable(lines, cb, cw, g, y, emojiColor, tableHeaderColor, tableBorderColor, tableBorderWidth);
                default:
                    return y;
            }
        }

        // ── Headings ──

        private static readonly float[] HeadingSizes = { 12f, 11f, 10.5f, 10f, 10f, 10f };

        private static int ConvertHeading(List<LayoutLine> lines, HeadingBlock h, int cw, Graphics g, int y, Color emojiColor)
        {
            int startY = y; // capture start so we can skip empty headings

            y += Sp(6, g); // spacing before
            float fs = HeadingSizes[Math.Min(h.Level, HeadingSizes.Length) - 1];
            var font = FontCache.Get(FontYaHei, fs, FontStyle.Bold);
            int lineY = y;

            var segments = new List<LayoutSegment>();
            CollectInline(segments, h.Inline, g, font, Color.FromArgb(0x1D, 0x1D, 0x1F), emojiColor, fs);
            var wrapped = WrapSegmentsToLines(segments, cw, g);
            foreach (var wl in wrapped)
            {
                lines.Add(new LayoutLine { Y = lineY, Height = wl.Height, Segments = wl.Segments });
                lineY += wl.Height;
            }

            if (wrapped.Count == 0)
                return startY; // empty heading — skip entirely, no spacing

            y = lineY + Sp(6, g); // spacing after
            return y;
        }

        // ── Paragraph ──

        private static int ConvertParagraph(List<LayoutLine> lines, ParagraphBlock p, int cw, Graphics g, int y, Color emojiColor)
        {
            var font = FontCache.Get(FontYaHei, 10f);
            var segments = new List<LayoutSegment>();
            CollectInline(segments, p.Inline, g, font, Color.FromArgb(0x1D, 0x1D, 0x1F), emojiColor);
            var wrapped = WrapSegmentsToLines(segments, cw, g);
            foreach (var wl in wrapped)
            {
                lines.Add(new LayoutLine { Y = y, Height = wl.Height, Segments = wl.Segments });
                y += wl.Height;
            }
            y += Sp(3, g); // paragraph spacing
            return y;
        }

        // ── List ──

        private static int ConvertList(List<LayoutLine> lines, ListBlock list, int cw, Graphics g, int y, Color emojiColor)
        {
            int order = 0;
            foreach (var item in list)
            {
                if (item is ListItemBlock li)
                {
                    order++;
                    string prefix = list.IsOrdered
                        ? $"{order}. "
                        : "• ";

                    var prefixFont = FontCache.Get(FontYaHei, 10f, FontStyle.Bold);
                    var prefixSeg = new LayoutSegment
                    {
                        Text = prefix,
                        Font = prefixFont,
                        ForeColor = Color.FromArgb(0x1D, 0x1D, 0x1F)
                    };

                    var liSegments = new List<LayoutSegment> { prefixSeg };
                    var subBlocks = new List<Block>();
                    int indent = (int)g.MeasureString(prefix, prefixFont).Width;

                    foreach (var sub in li)
                    {
                        if (sub is ParagraphBlock sp)
                        {
                            var contentFont = FontCache.Get(FontYaHei, 10f);
                            var contentSegs = new List<LayoutSegment>();
                            CollectInline(contentSegs, sp.Inline, g, contentFont, Color.FromArgb(0x1D, 0x1D, 0x1F), emojiColor);
                            liSegments.AddRange(contentSegs);
                        }
                        else
                        {
                            subBlocks.Add(sub);
                        }
                    }

                    // Render paragraph text first
                    var wrapped = WrapSegmentsToLines(liSegments, cw - 16, g);
                    for (int i = 0; i < wrapped.Count; i++)
                    {
                        var wl = wrapped[i];
                        if (i > 0)
                        {
                            var indentSeg = new LayoutSegment
                            {
                                Text = new string(' ', indent / 2),
                                Font = prefixFont,
                                ForeColor = Color.FromArgb(0x1D, 0x1D, 0x1F)
                            };
                            wl.Segments.Insert(0, indentSeg);
                        }
                        lines.Add(new LayoutLine { Y = y, Height = wl.Height, Segments = wl.Segments });
                        y += wl.Height;
                    }

                    // Then render sub-blocks (sub-lists, code blocks, etc.)
                    foreach (var sub in subBlocks)
                        y = ConvertBlock(lines, sub, cw - 16, g, y, emojiColor, null, null, 1f);
                }
            }
            y += Sp(3, g);
            return y;
        }

        // ── Quote ──

        private static int ConvertQuote(List<LayoutLine> lines, QuoteBlock q, int cw, Graphics g, int y, Color emojiColor)
        {
            foreach (var sub in q)
            {
                if (sub is ParagraphBlock p)
                {
                    var font = FontCache.Get(FontYaHei, 10f);
                    var segments = new List<LayoutSegment>();
                    CollectInline(segments, p.Inline, g, font, Color.FromArgb(0x6A, 0x73, 0x7D), emojiColor);
                    var wrapped = WrapSegmentsToLines(segments, cw - 16, g);
                    foreach (var wl in wrapped)
                    {
                        wl.Segments.Insert(0, new LayoutSegment
                        {
                            Text = "  ",
                            Font = font,
                            ForeColor = Color.FromArgb(0x6A, 0x73, 0x7D)
                        });
                        lines.Add(new LayoutLine { Y = y, Height = wl.Height, Segments = wl.Segments, Tag = "quote-bar" });
                        y += wl.Height;
                    }
                }
                else
                {
                    y = ConvertBlock(lines, sub, cw - 16, g, y, emojiColor, null, null, 1f);
                }
            }
            y += Sp(3, g);
            return y;
        }

        // ── Horizontal rule ──

        private static int ConvertHr(List<LayoutLine> lines, int y)
        {
            lines.Add(new LayoutLine { Y = y + 8, Height = 1, Tag = "hr" });
            return y + 18;
        }

        // ── Code block ──

        private static int ConvertCodeBlock(List<LayoutLine> lines, CodeBlock code, int cw, Graphics g, int y)
        {
            y += Sp(4, g);
            var font = FontCache.Get(FontConsolas, 9f);
            int indent = 12;

            // Count non-empty lines first
            int nonEmpty = 0;
            foreach (var line in code.Lines)
            {
                var text = line.ToString();
                if (string.IsNullOrEmpty(text) && nonEmpty == 0) continue;
                nonEmpty++;
            }

            if (nonEmpty == 0) return y;

            // Measure max width for background rect
            int maxTextWidth = 0;
            foreach (var line in code.Lines)
            {
                var text = line.ToString();
                if (string.IsNullOrEmpty(text)) text = " ";
                var tw = (int)g.MeasureString(text, font).Width;
                if (tw > maxTextWidth) maxTextWidth = tw;
            }
            int codeWidth = Math.Min(maxTextWidth + indent + 12, cw);

            // Background dummy segment holds the code block bg color
            var bgDummy = new LayoutSegment
            {
                Text = "",
                Font = font,
                ForeColor = Color.Transparent,
                Bounds = new RectangleF(0, y, codeWidth, nonEmpty * 20 + 8)
            };

            int lineY = y + 4;
            foreach (var line in code.Lines)
            {
                var text = line.ToString();
                if (string.IsNullOrEmpty(text) && lines.Count == 0) continue;
                if (string.IsNullOrEmpty(text)) text = " ";

                var seg = new LayoutSegment
                {
                    Text = text,
                    Font = font,
                    ForeColor = Color.FromArgb(0x33, 0x33, 0x33),
                    BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0),
                    Bounds = new RectangleF(indent, lineY, cw - indent - 8, 20)
                };
                lines.Add(new LayoutLine
                {
                    Y = lineY,
                    Height = 20,
                    Segments = new List<LayoutSegment> { seg },
                    BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0)
                });
                lineY += 20;
            }
            lines.Insert(lines.Count - nonEmpty, new LayoutLine
            {
                Y = y,
                Height = 4,
                BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0)
            });

            return lineY + 4;
        }

        // ── Table ──

        private static int ConvertTable(List<LayoutLine> lines, ContainerBlock table, int cw, Graphics g, int y, Color emojiColor,
            Color? tableHeaderColor, Color? tableBorderColor, float tableBorderWidth)
        {
            int colCount = 0;
            if (table[0] is TableRow firstRow)
                colCount = firstRow.Count;
            if (colCount == 0) return y;

            var headerColor = tableHeaderColor ?? Color.FromArgb(0xE2, 0xEA, 0xFC);
            var borderColor = tableBorderColor ?? Color.FromArgb(0xC8, 0xC8, 0xC8);
            var borderWidth = Math.Max(0.5f, tableBorderWidth);

            int colGap = 2;  // inter-column gap
            int[] colWidths = CalculateColumnWidths(table, cw, colGap, g, emojiColor);

            int rowIndex = 0;
            foreach (var row in table)
            {
                if (row is not TableRow tr) continue;
                bool isHeader = rowIndex == 0;
                Color rowBg = isHeader
                    ? headerColor
                    : (rowIndex % 2 == 0 ? Color.FromArgb(0xF5, 0xF5, 0xF5) : Color.Transparent);

                // For each cell, compute wrapped lines and track max height
                var cellWrappedLines = new List<List<WrappedLine>>();
                int maxRowHeight = 0;

                for (int i = 0; i < tr.Count && i < colCount; i++)
                {
                    var cell = tr[i] as TableCell;
                    if (cell == null) { cellWrappedLines.Add(new List<WrappedLine>()); continue; }

                    var cellSegs = new List<LayoutSegment>();
                    foreach (var block in cell)
                    {
                        if (block is ParagraphBlock p)
                        {
                            var font = isHeader
                                ? FontCache.Get(FontYaHei, 9f, FontStyle.Bold)
                                : FontCache.Get(FontYaHei, 9f);
                            CollectInline(cellSegs, p.Inline, g, font,
                                isHeader ? Color.FromArgb(0x1D, 0x1D, 0x1F) : Color.FromArgb(0x33, 0x33, 0x33), emojiColor, 9f);
                        }
                    }

                    var wrapped = WrapSegmentsToLines(cellSegs, Math.Max(1, colWidths[i] - TableCellHorizontalPadding), g);
                    cellWrappedLines.Add(wrapped);

                    int cellH = wrapped.Sum(wl => wl.Height);
                    if (cellH > maxRowHeight) maxRowHeight = cellH;
                }

                if (maxRowHeight < 18) maxRowHeight = 18; // minimum row height

                // Background for entire row
                int rowH = maxRowHeight + 6;
                lines.Add(new LayoutLine
                {
                    Y = y,
                    Height = rowH,
                    BackColor = rowBg,
                    Tag = "table-row"
                });

                // Top border for first row (drawn on top of background)
                if (rowIndex == 0)
                {
                    lines.Add(new LayoutLine
                    {
                        Y = y,
                        Height = 1,
                        BackColor = borderColor,
                        StrokeWidth = borderWidth,
                        Tag = "table-border"
                    });
                }

                // Column separators for this row (through border + inter-row gap)
                // Left border at 0, right border at total width, column boundaries in between
                int totalTableWidth = colWidths.Sum() + colGap * (colCount - 1);
                float colSepX = 0f;
                for (int ci = 0; ci <= colCount; ci++)
                {
                    if (ci > 0)
                        colSepX += colWidths[ci - 1] + colGap;

                    lines.Add(new LayoutLine
                    {
                        Y = y,
                        Height = rowH + Sp(3, g),
                        BackColor = borderColor,
                        StrokeWidth = borderWidth,
                        Tag = "table-col-sep",
                        Segments = new List<LayoutSegment>
                        {
                            new LayoutSegment
                            {
                                Text = "",
                                Bounds = new RectangleF(
                                    ci == 0 ? 0f : (ci == colCount ? totalTableWidth : colSepX - colGap / 2f),
                                    0, 1, rowH + Sp(3, g))
                            }
                        }
                    });
                }

                // Content: iterate line-by-line across all cells
                int maxLines = cellWrappedLines.Max(wl => wl.Count);
                int lineY = y + Sp(3, g); // vertical padding
                for (int li = 0; li < maxLines; li++)
                {
                    var lineSegs = new List<LayoutSegment>();
                    int colX = 0;
                    for (int ci = 0; ci < colCount && ci < cellWrappedLines.Count; ci++)
                    {
                        var wl = cellWrappedLines[ci];
                        if (li < wl.Count)
                        {
                            foreach (var seg in wl[li].Segments)
                            {
                                var cloneSeg = new LayoutSegment
                                {
                                    Text = seg.Text,
                                    Font = seg.Font,
                                    ForeColor = seg.ForeColor,
                                    BackColor = seg.BackColor,
                                    IsLink = seg.IsLink,
                                    LinkUrl = seg.LinkUrl
                                };
                                cloneSeg.Bounds = new RectangleF(
                                    colX + TableCellInset + seg.Bounds.X,
                                    0,
                                    seg.Bounds.Width,
                                    seg.Bounds.Height);
                                lineSegs.Add(cloneSeg);
                            }
                        }
                        colX += colWidths[ci] + colGap;
                    }

                    if (lineSegs.Count > 0)
                    {
                        lines.Add(new LayoutLine
                        {
                            Y = lineY,
                            Height = cellWrappedLines.Max(wl => li < wl.Count ? wl[li].Height : 0),
                            Segments = lineSegs,
                            Tag = "table-row"
                        });
                    }
                    lineY += cellWrappedLines.Max(wl => li < wl.Count ? wl[li].Height : 16);
                }

                // Bottom border
                y = lineY + Sp(2, g);
                lines.Add(new LayoutLine
                {
                    Y = y,
                    Height = 1,
                    BackColor = borderColor,
                    StrokeWidth = borderWidth,
                    Tag = "table-border"
                });
                y += Sp(3, g);
                rowIndex++;
            }

            y += Sp(3, g);
            return y;
        }

        // ── Column width calculation ──

        private static int[] CalculateColumnWidths(ContainerBlock table, int availableWidth, int colGap, Graphics g, Color emojiColor)
        {
            int colCount = 0;
            if (table[0] is TableRow firstRow)
                colCount = firstRow.Count;
            if (colCount == 0) return Array.Empty<int>();

            int totalGap = colGap * (colCount - 1);
            int avail = availableWidth - totalGap;

            float[] minWidths = new float[colCount];
            float[] preferredWidths = new float[colCount];
            int rowIdx = 0;

            // Simplified CSS auto-table layout: collect min-content and max-content
            // widths, then interpolate inside the available space.
            foreach (var row in table)
            {
                if (row is not TableRow tr) continue;
                bool isHeader = rowIdx == 0;

                for (int c = 0; c < tr.Count && c < colCount; c++)
                {
                    if (tr[c] is not TableCell cell) continue;
                    var cellMeasure = MeasureCellContent(cell, g, isHeader, emojiColor);
                    if (cellMeasure.Minimum > minWidths[c])
                        minWidths[c] = cellMeasure.Minimum;
                    if (cellMeasure.Preferred > preferredWidths[c])
                        preferredWidths[c] = cellMeasure.Preferred;
                }
                rowIdx++;
            }

            for (int i = 0; i < colCount; i++)
            {
                minWidths[i] = Math.Max(TableReadableMinColWidth, minWidths[i] + TableCellHorizontalPadding);
                preferredWidths[i] = Math.Max(minWidths[i], preferredWidths[i] + TableCellHorizontalPadding);
                minWidths[i] = Math.Min(minWidths[i], Math.Min(preferredWidths[i], TableMaxPracticalMinColWidth));
            }

            return AllocateColumnWidths(minWidths, preferredWidths, avail);
        }

        private static int[] AllocateColumnWidths(float[] minWidths, float[] preferredWidths, int availableWidth)
        {
            int colCount = minWidths.Length;
            var raw = new float[colCount];
            float totalMin = minWidths.Sum();

            if (totalMin > availableWidth)
                return CompressColumnWidths(minWidths, availableWidth);

            float totalPreferred = preferredWidths.Sum();

            if (totalPreferred <= availableWidth)
            {
                Array.Copy(preferredWidths, raw, colCount);
                DistributeExtra(raw, preferredWidths, availableWidth - totalPreferred);
                return RoundWidthsToTotal(raw, availableWidth);
            }

            Array.Copy(minWidths, raw, colCount);
            float[] flex = new float[colCount];
            for (int i = 0; i < colCount; i++)
                flex[i] = Math.Max(0, preferredWidths[i] - minWidths[i]);
            DistributeExtra(raw, flex, availableWidth - totalMin);
            return RoundWidthsToTotal(raw, availableWidth);
        }

        private static int[] CompressColumnWidths(float[] minWidths, int availableWidth)
        {
            int colCount = minWidths.Length;
            int absoluteMin = Math.Min(TableAbsoluteMinColWidth, Math.Max(1, availableWidth / colCount));
            if (absoluteMin * colCount > availableWidth)
                return DivideEvenly(colCount, availableWidth);

            var raw = Enumerable.Repeat((float)absoluteMin, colCount).ToArray();
            float[] capacity = new float[colCount];
            for (int i = 0; i < colCount; i++)
                capacity[i] = Math.Max(0, minWidths[i] - absoluteMin);

            DistributeExtra(raw, capacity, availableWidth - absoluteMin * colCount);
            return RoundWidthsToTotal(raw, availableWidth);
        }

        private static int[] DivideEvenly(int colCount, int availableWidth)
        {
            int[] widths = new int[colCount];
            int each = Math.Max(1, availableWidth / colCount);
            int allocated = 0;
            for (int i = 0; i < colCount; i++)
            {
                widths[i] = each;
                allocated += each;
            }

            for (int i = 0; allocated < availableWidth && i < colCount; i++, allocated++)
                widths[i]++;
            return widths;
        }

        private static void DistributeExtra(float[] widths, float[] weights, float extra)
        {
            if (extra <= 0 || widths.Length == 0) return;

            float totalWeight = weights.Sum(w => Math.Max(0, w));
            if (totalWeight <= 0)
            {
                float each = extra / widths.Length;
                for (int i = 0; i < widths.Length; i++)
                    widths[i] += each;
                return;
            }

            for (int i = 0; i < widths.Length; i++)
            {
                float weight = Math.Max(0, weights[i]);
                widths[i] += extra * weight / totalWeight;
            }
        }

        private static int[] RoundWidthsToTotal(float[] widths, int targetTotal)
        {
            int[] rounded = new int[widths.Length];
            float[] fractions = new float[widths.Length];
            int total = 0;

            for (int i = 0; i < widths.Length; i++)
            {
                float width = Math.Max(1, widths[i]);
                rounded[i] = (int)Math.Floor(width);
                fractions[i] = width - rounded[i];
                total += rounded[i];
            }

            int diff = targetTotal - total;
            if (diff > 0)
            {
                foreach (int i in Enumerable.Range(0, widths.Length).OrderByDescending(i => fractions[i]))
                {
                    if (diff == 0) break;
                    rounded[i]++;
                    diff--;
                }
            }
            else if (diff < 0)
            {
                foreach (int i in Enumerable.Range(0, widths.Length).OrderBy(i => fractions[i]))
                {
                    if (diff == 0) break;
                    if (rounded[i] <= 1) continue;
                    rounded[i]--;
                    diff++;
                }
            }

            return rounded;
        }

        private struct CellMeasure
        {
            public float Minimum { get; set; }
            public float Preferred { get; set; }
        }

        private static CellMeasure MeasureCellContent(TableCell cell, Graphics g, bool isHeader, Color emojiColor)
        {
            float preferred = 0;
            float minimum = 0;

            foreach (var block in cell)
            {
                if (block is ParagraphBlock p)
                {
                    var font = isHeader
                        ? FontCache.Get(FontYaHei, 9f, FontStyle.Bold)
                        : FontCache.Get(FontYaHei, 9f);
                    var segs = new List<LayoutSegment>();
                    CollectInline(segs, p.Inline, g, font,
                        isHeader ? Color.FromArgb(0x1D, 0x1D, 0x1F) : Color.FromArgb(0x33, 0x33, 0x33), emojiColor, 9f);

                    float lineWidth = 0;
                    foreach (var seg in segs)
                    {
                        if (seg.Text == "\n")
                        {
                            preferred = Math.Max(preferred, lineWidth);
                            lineWidth = 0;
                            continue;
                        }

                        float segW = MeasureTextWidth(seg.Text, seg.Font, g);
                        lineWidth += segW;
                        minimum = Math.Max(minimum, isHeader ? segW : MeasureReadableChunkWidth(seg.Text, seg.Font, g));
                    }
                    preferred = Math.Max(preferred, lineWidth);
                }
            }

            return new CellMeasure { Minimum = minimum, Preferred = preferred };
        }

        private static float MeasureTextWidth(string text, Font font, Graphics g)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return g.MeasureString(text, font, new SizeF(9999, 100), StringFormat.GenericTypographic).Width;
        }

        private static float MeasureReadableChunkWidth(string text, Font font, Graphics g)
        {
            if (string.IsNullOrEmpty(text)) return 0;

            float maxWidth = 0;
            var chunk = new StringBuilder();
            bool chunkIsCjk = false;
            int cjkCount = 0;

            void FlushChunk()
            {
                if (chunk.Length == 0) return;
                maxWidth = Math.Max(maxWidth, MeasureTextWidth(chunk.ToString(), font, g));
                chunk.Clear();
                chunkIsCjk = false;
                cjkCount = 0;
            }

            foreach (char ch in text)
            {
                if (char.IsWhiteSpace(ch) || IsTableBreakOpportunity(ch))
                {
                    FlushChunk();
                    continue;
                }

                bool isCjk = IsCjk(ch);
                if (chunk.Length > 0 && chunkIsCjk != isCjk)
                    FlushChunk();

                chunkIsCjk = isCjk;
                chunk.Append(ch);

                if (isCjk)
                {
                    cjkCount++;
                    if (cjkCount >= TableReadableCjkChars)
                        FlushChunk();
                }
            }

            FlushChunk();
            return maxWidth;
        }

        private static bool IsTableBreakOpportunity(char ch)
        {
            switch (ch)
            {
                case ',':
                case '.':
                case ';':
                case ':':
                case '/':
                case '\\':
                case '|':
                case '-':
                case '+':
                case '(':
                case ')':
                case '[':
                case ']':
                case '{':
                case '}':
                case '<':
                case '>':
                case '，':
                case '。':
                case '、':
                case '；':
                case '：':
                case '！':
                case '？':
                case '（':
                case '）':
                case '【':
                case '】':
                case '《':
                case '》':
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsCjk(char ch)
        {
            return (ch >= '\u3400' && ch <= '\u4DBF')
                || (ch >= '\u4E00' && ch <= '\u9FFF')
                || (ch >= '\uF900' && ch <= '\uFAFF');
        }

        // ── Inline collection ──

        private static void AddTextWithEmoji(List<LayoutSegment> segments, string text, Font font, Color color, Color emojiColor)
        {
            if (string.IsNullOrEmpty(text)) return;

            if (emojiColor.IsEmpty)
            {
                var filtered = new System.Text.StringBuilder();
                for (int i = 0; i < text.Length; i++)
                {
                    if (char.IsHighSurrogate(text, i)) { i++; continue; }
                    if (IsBmpEmoji(text[i], text, i)) continue;
                    if (text[i] == '️' || text[i] == '‍') continue;
                    filtered.Append(text[i]);
                }
                if (filtered.Length > 0)
                    segments.Add(new LayoutSegment { Text = filtered.ToString(), Font = font, ForeColor = color });
                return;
            }

            // Check if text contains any emoji or surrogate pair characters
            bool hasEmoji = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsSurrogate(text, i) || IsBmpEmoji(text[i], text, i))
                { hasEmoji = true; break; }
            }

            if (!hasEmoji)
            {
                segments.Add(new LayoutSegment { Text = text, Font = font, ForeColor = color });
                return;
            }

            // Split text into runs of normal / emoji characters
            var sb = new System.Text.StringBuilder();
            bool curEmoji = false;

            for (int i = 0; i < text.Length; i++)
            {
                bool isHighSurrogate = char.IsHighSurrogate(text, i);
                bool isEmoji = isHighSurrogate || IsBmpEmoji(text[i], text, i);

                // Keycap sequence: base char + optional FE0F + 20E3 (e.g. 1️⃣ = '1' + U+FE0F + U+20E3)
                // Include base character in the emoji run so the keycap renders as one glyph
                if (!isEmoji && !isHighSurrogate
                    && i + 2 < text.Length
                    && text[i + 1] == '️'
                    && text[i + 2] == '⃣')
                {
                    isEmoji = true;
                }

                if (isEmoji != curEmoji && sb.Length > 0)
                {
                    segments.Add(new LayoutSegment
                    {
                        Text = sb.ToString(),
                        Font = curEmoji ? FontCache.Get(FontEmoji, font.Size / FontCache.ScaleMultiplier, font.Style) : font,
                        ForeColor = curEmoji ? emojiColor : color
                    });
                    sb.Clear();
                }

                curEmoji = isEmoji;
                sb.Append(text[i]);
                if (isHighSurrogate && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    sb.Append(text[++i]); // include low surrogate
            }

            if (sb.Length > 0)
            {
                segments.Add(new LayoutSegment
                {
                    Text = sb.ToString(),
                    Font = curEmoji ? FontCache.Get(FontEmoji, font.Size, font.Style) : font,
                    ForeColor = curEmoji ? emojiColor : color
                });
            }
        }

        private static void CollectInline(List<LayoutSegment> segments, ContainerInline container,
            Graphics g, Font defaultFont, Color defaultColor, Color emojiColor, float emphasisSize = 10f)
        {
            if (container == null) return;
            foreach (var inline in container)
            {
                switch (inline)
                {
                    case EmphasisInline em:
                        CollectEmphasis(segments, em, g, defaultColor, emojiColor, emphasisSize);
                        break;
                    case CodeInline code:
                        segments.Add(new LayoutSegment
                        {
                            Text = code.Content,
                            Font = FontCache.Get(FontConsolas, 9f),
                            ForeColor = Color.FromArgb(0xC7, 0x25, 0x4E),
                            BackColor = Color.FromArgb(0xF5, 0xF5, 0xF5)
                        });
                        segments.Add(new LayoutSegment
                        {
                            Text = " ",
                            Font = defaultFont,
                            ForeColor = defaultColor
                        });
                        break;
                    case LineBreakInline _:
                        segments.Add(new LayoutSegment
                        {
                            Text = "\n",
                            Font = defaultFont,
                            ForeColor = defaultColor
                        });
                        break;
                    case LinkInline link:
                        var url = link.Url ?? "";
                        var linkText = link.Title ?? url;
                        segments.Add(new LayoutSegment
                        {
                            Text = linkText,
                            Font = defaultFont,
                            ForeColor = Color.FromArgb(0x00, 0x71, 0xE3),
                            IsLink = true,
                            LinkUrl = url
                        });
                        break;
                    case LiteralInline lit:
                        AddTextWithEmoji(segments, lit.Content.ToString(), defaultFont, defaultColor, emojiColor);
                        break;
                }
            }
        }

        private static void CollectEmphasis(List<LayoutSegment> segments, EmphasisInline em, Graphics g, Color defaultColor, Color emojiColor, float emphasisSize = 10f)
        {
            bool isBold = em.DelimiterCount == 2;
            bool isItalic = em.DelimiterCount == 1;

            FontStyle fs = FontStyle.Regular;
            if (isBold) fs |= FontStyle.Bold;
            if (isItalic) fs |= FontStyle.Italic;

            var font = FontCache.Get(FontYaHei, emphasisSize, fs);

            foreach (var child in em)
            {
                switch (child)
                {
                    case LiteralInline lit:
                        AddTextWithEmoji(segments, lit.Content.ToString(), font, defaultColor, emojiColor);
                        break;
                    case CodeInline code:
                        segments.Add(new LayoutSegment
                        {
                            Text = code.Content,
                            Font = FontCache.Get(FontConsolas, 9f),
                            ForeColor = Color.FromArgb(0xC7, 0x25, 0x4E),
                            BackColor = Color.FromArgb(0xF5, 0xF5, 0xF5)
                        });
                        break;
                    case LinkInline link:
                        segments.Add(new LayoutSegment
                        {
                            Text = link.Title ?? link.Url ?? "",
                            Font = font,
                            ForeColor = Color.FromArgb(0x00, 0x71, 0xE3),
                            IsLink = true,
                            LinkUrl = link.Url ?? ""
                        });
                        break;
                    case EmphasisInline nested:
                        CollectEmphasis(segments, nested, g, defaultColor, emojiColor, emphasisSize);
                        break;
                }
            }
        }

        // ── Text wrapping ──

        private class WrappedLine
        {
            public List<LayoutSegment> Segments { get; set; } = new List<LayoutSegment>();
            public int Height { get; set; }
        }

        private static List<WrappedLine> WrapSegmentsToLines(List<LayoutSegment> segments, int maxWidth, Graphics g)
        {
            var result = new List<WrappedLine>();
            if (segments.Count == 0) return result;

            // First pass: split any segment whose full width exceeds maxWidth.
            var working = new List<LayoutSegment>();
            foreach (var seg in segments)
            {
                if (string.IsNullOrEmpty(seg.Text) || seg.Text == "\n")
                {
                    working.Add(seg);
                    continue;
                }
                float segW = g.MeasureString(seg.Text, seg.Font,
                    new SizeF(9999, 100), StringFormat.GenericTypographic).Width;
                if (segW > maxWidth)
                    working.AddRange(SplitSegment(seg, maxWidth, g));
                else
                {
                    seg.Bounds = new RectangleF(0, 0, segW, seg.Font.GetHeight(g));
                    working.Add(seg);
                }
            }

            // Second pass: flow segments into lines
            var currentLine = new WrappedLine();
            float currentX = 0;
            float lineHeight = 0;

            foreach (var seg in working)
            {
                if (seg.Text == "\n")
                {
                    if (currentLine.Segments.Count > 0)
                    {
                        currentLine.Height = (int)Math.Ceiling(lineHeight) + 6;
                        result.Add(currentLine);
                    }
                    currentLine = new WrappedLine();
                    currentX = 0;
                    lineHeight = 0;
                    continue;
                }

                float segW = seg.Bounds.Width > 0 ? seg.Bounds.Width
                    : g.MeasureString(seg.Text, seg.Font,
                        new SizeF(9999, 100), StringFormat.GenericTypographic).Width;
                float segH = seg.Bounds.Height > 0 ? seg.Bounds.Height : seg.Font.GetHeight(g);

                if (currentX + segW > maxWidth && currentLine.Segments.Count > 0)
                {
                    currentLine.Height = (int)Math.Ceiling(lineHeight) + 6;
                    result.Add(currentLine);
                    currentLine = new WrappedLine();
                    currentX = 0;
                    lineHeight = 0;
                }

                seg.Bounds = new RectangleF(currentX, 0, segW, segH);
                currentLine.Segments.Add(seg);
                currentX += segW;
                lineHeight = Math.Max(lineHeight, segH);
            }

            // Commit last line
            if (currentLine.Segments.Count > 0)
            {
                currentLine.Height = (int)Math.Ceiling(lineHeight) + 6;
                result.Add(currentLine);
            }

            return result;
        }

        /// <summary>Split a segment into chunks that each fit within maxWidth.
        /// Uses binary search with unconstrained MeasureString for accurate widths.</summary>
        private static List<LayoutSegment> SplitSegment(LayoutSegment seg, int maxWidth, Graphics g)
        {
            var result = new List<LayoutSegment>();
            var text = seg.Text;
            int pos = 0;
            int splits = 0;
            var splitSw = Stopwatch.StartNew();
            while (pos < text.Length)
            {
                int take = MaxCharsInWidth(text, pos, seg.Font, maxWidth, g);
                if (take == 0) take = 1;
                var sub = text.Substring(pos, take);
                float segW = g.MeasureString(sub, seg.Font,
                    new SizeF(9999, 100), StringFormat.GenericTypographic).Width;
                result.Add(new LayoutSegment
                {
                    Text = sub,
                    Font = seg.Font,
                    ForeColor = seg.ForeColor,
                    BackColor = seg.BackColor,
                    IsLink = seg.IsLink,
                    LinkUrl = seg.LinkUrl,
                    Tag = seg.Tag,
                    Bounds = new RectangleF(0, 0, segW, seg.Font.GetHeight(g))
                });
                pos += take;
                splits++;
            }
            splitSw.Stop();
            if (splits > 4 || splitSw.Elapsed.TotalMilliseconds > 5)
                PerfLogger.Write($"  SplitSegment len={text.Length} w={maxWidth} pieces={splits} took={splitSw.Elapsed.TotalMilliseconds:F2}ms");
            return result;
        }

        /// <summary>Binary search: how many chars from start fit within maxWidth on one line?</summary>
        private static int MaxCharsInWidth(string text, int start, Font font, int maxWidth, Graphics g)
        {
            int lo = 1, hi = text.Length - start, best = 0;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                float w = g.MeasureString(text.Substring(start, mid), font,
                    new SizeF(9999, 100), StringFormat.GenericTypographic).Width;
                if (w <= maxWidth) { best = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return best;
        }


        private static int Sp(int pixels, Graphics g) => Math.Max(1, (int)(pixels * g.DpiX / 96f + 0.5f));

        // ── Emoji detection (from MarkdownToRtf) ──

        public static bool IsBmpEmoji(char c, string text, int idx)
        {
            int cp = c;
            if (cp == 0xFE0F || cp == 0x20E3 || cp == 0x200D) return true;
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

    // ── Font cache ──

    public static class FontCache
    {
        public static float ScaleMultiplier { get; set; } = 1f;
        private static readonly Dictionary<string, Font> _fonts = new Dictionary<string, Font>();

        public static Font Get(string family, float size, FontStyle style = FontStyle.Regular)
        {
            float scaled = size * ScaleMultiplier;
            string key = $"{family}|{scaled}|{(int)style}";
            if (!_fonts.TryGetValue(key, out var font))
            {
                font = new Font(family, scaled, style, GraphicsUnit.Point);
                _fonts[key] = font;
            }
            return font;
        }

        public static void Clear()
        {
            foreach (var f in _fonts.Values)
                f.Dispose();
            _fonts.Clear();
        }
    }
}

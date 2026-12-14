using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace WinAgent.Sql.Plugin
{
    /// <summary>XLSX 导出回报（UI 据此在消息页如实告白，不静默吞截断）。</summary>
    public sealed class SqlXlsxInfo
    {
        /// <summary>写入的数据行数（不含表头）。</summary>
        public int DataRows;
        /// <summary>写入的列数（触 Excel 列上限时为截后值）。</summary>
        public int Columns;
        /// <summary>结果集报告的全量行数（物化帽截断时 &gt; DataRows）。</summary>
        public long TotalRows;
        /// <summary>结果集本身已被物化帽截断（内存里就没有全量行）。</summary>
        public bool RowsTruncated;
        /// <summary>触 Excel 单表行上限（1048576 含表头），超出部分未写。</summary>
        public bool RowLimitHit;
        /// <summary>触 Excel 单表列上限（16384），超出部分未写。</summary>
        public bool ColumnLimitHit;
        /// <summary>超过单格 32767 字符被削的单元格数。</summary>
        public int CellsClamped;
    }

    /// <summary>
    /// XLSX 导出（结果区「XLSX」钮）：不引第三方库，手写最小 OOXML 包（ContentTypes/rels/
    /// workbook/styles/worksheet + 内联字符串），直写目标流——面板查询不限行，百万行也不能
    /// 先生成整份 XML 字符串。所有单元格一律 inlineStr 文本：OOXML 的公式只存在于 &lt;f&gt;
    /// 元素，文本以 = + - @ 开头也不会被 Excel 当公式执行——xlsx 天然免疫 CSV 的公式注入，
    /// 无需警示句。Excel 硬上限如实执行并回报（行 1048576 含表头 / 列 16384 / 单格 32767
    /// 字符）；NULL 哨兵（"NULL"）与 CSV 同口径导成空单元格。
    /// </summary>
    public static class SqlXlsx
    {
        /// <summary>Excel 单表最大行数（含表头行）。</summary>
        public const int MaxRows = 1048576;
        /// <summary>Excel 单表最大列数。</summary>
        public const int MaxColumns = 16384;
        /// <summary>Excel 单格最大字符数。</summary>
        public const int MaxCellChars = 32767;

        private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
        private const string XmlNs = "http://www.w3.org/XML/1998/namespace";

        /// <summary>结果集 → .xlsx 写入 stream（调用方负责打开/关闭，本方法不关闭流）。</summary>
        public static SqlXlsxInfo Write(SqlResultSet set, Stream stream)
        {
            return Write(set, stream, MaxRows, MaxColumns, MaxCellChars);
        }

        /// <summary>帽值可注入版（单测用小帽验证上限分支，不必真写百万行）。</summary>
        internal static SqlXlsxInfo Write(SqlResultSet set, Stream stream, int maxRows, int maxCols, int maxCellChars)
        {
            if (set == null) throw new ArgumentNullException("set");
            if (stream == null) throw new ArgumentNullException("stream");

            int cols = Math.Min(set.Columns.Count, maxCols);
            int dataRows = Math.Min(set.Rows.Count, Math.Max(0, maxRows - 1));
            var info = new SqlXlsxInfo
            {
                Columns = cols,
                DataRows = dataRows,
                TotalRows = Math.Max(set.TotalRows, set.Rows.Count),
                RowsTruncated = set.Truncated || set.TotalRows > set.Rows.Count,
                RowLimitHit = set.Rows.Count > dataRows,
                ColumnLimitHit = set.Columns.Count > cols,
            };

            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                WritePart(zip, "[Content_Types].xml", w => WriteContentTypes(w));
                WritePart(zip, "_rels/.rels", w => WriteRootRels(w));
                WritePart(zip, "xl/workbook.xml", w => WriteWorkbook(w));
                WritePart(zip, "xl/_rels/workbook.xml.rels", w => WriteWorkbookRels(w));
                WritePart(zip, "xl/styles.xml", w => WriteStyles(w));
                WritePart(zip, "xl/worksheets/sheet1.xml", w => WriteSheet(w, set, cols, dataRows, maxCellChars, info));
            }
            return info;
        }

        // ── 包结构 ──

        private static void WriteContentTypes(XmlWriter w)
        {
            w.WriteStartElement("Types", ContentTypesNs);
            w.WriteStartElement("Default", ContentTypesNs);
            w.WriteAttributeString("Extension", "rels");
            w.WriteAttributeString("ContentType", "application/vnd.openxmlformats-package.relationships+xml");
            w.WriteEndElement();
            w.WriteStartElement("Default", ContentTypesNs);
            w.WriteAttributeString("Extension", "xml");
            w.WriteAttributeString("ContentType", "application/xml");
            w.WriteEndElement();
            WriteOverride(w, "/xl/workbook.xml",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
            WriteOverride(w, "/xl/worksheets/sheet1.xml",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
            WriteOverride(w, "/xl/styles.xml",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
            w.WriteEndElement();
        }

        private static void WriteOverride(XmlWriter w, string part, string contentType)
        {
            w.WriteStartElement("Override", ContentTypesNs);
            w.WriteAttributeString("PartName", part);
            w.WriteAttributeString("ContentType", contentType);
            w.WriteEndElement();
        }

        private static void WriteRootRels(XmlWriter w)
        {
            w.WriteStartElement("Relationships", PackageRelNs);
            WriteRelationship(w, "rId1", RelNs + "/officeDocument", "xl/workbook.xml");
            w.WriteEndElement();
        }

        private static void WriteWorkbookRels(XmlWriter w)
        {
            w.WriteStartElement("Relationships", PackageRelNs);
            WriteRelationship(w, "rId1", RelNs + "/worksheet", "worksheets/sheet1.xml");
            WriteRelationship(w, "rId2", RelNs + "/styles", "styles.xml");
            w.WriteEndElement();
        }

        private static void WriteRelationship(XmlWriter w, string id, string type, string target)
        {
            w.WriteStartElement("Relationship", PackageRelNs);
            w.WriteAttributeString("Id", id);
            w.WriteAttributeString("Type", type);
            w.WriteAttributeString("Target", target);
            w.WriteEndElement();
        }

        private static void WriteWorkbook(XmlWriter w)
        {
            w.WriteStartElement("workbook", MainNs);
            w.WriteAttributeString("xmlns", "r", null, RelNs);
            w.WriteStartElement("bookViews", MainNs);
            w.WriteStartElement("workbookView", MainNs);
            w.WriteAttributeString("activeTab", "0");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("sheets", MainNs);
            w.WriteStartElement("sheet", MainNs);
            w.WriteAttributeString("name", "结果");
            w.WriteAttributeString("sheetId", "1");
            w.WriteAttributeString("id", RelNs, "rId1");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }

        /// <summary>样式表：0=正文；1=表头（加粗 + 浅灰底 + 底缘发丝线 + 垂直居中）。</summary>
        private static void WriteStyles(XmlWriter w)
        {
            w.WriteStartElement("styleSheet", MainNs);

            E(w, "fonts");
            w.WriteAttributeString("count", "2");
            WriteFont(w, false);
            WriteFont(w, true);
            w.WriteEndElement();

            E(w, "fills");
            w.WriteAttributeString("count", "3");
            WritePatternFill(w, "none", null);
            WritePatternFill(w, "gray125", null);
            WritePatternFill(w, "solid", "FFF2F2F2");
            w.WriteEndElement();

            E(w, "borders");
            w.WriteAttributeString("count", "2");
            E(w, "border");
            WriteBorderSides(w, null);
            w.WriteEndElement();
            E(w, "border");
            WriteBorderSides(w, "FFD9D9D9");
            w.WriteEndElement();
            w.WriteEndElement();

            E(w, "cellStyleXfs");
            w.WriteAttributeString("count", "1");
            WriteXf(w, 0, 0, 0);
            w.WriteEndElement();

            E(w, "cellXfs");
            w.WriteAttributeString("count", "2");
            WriteXf(w, 0, 0, 0);
            E(w, "xf");
            w.WriteAttributeString("numFmtId", "0");
            w.WriteAttributeString("fontId", "1");
            w.WriteAttributeString("fillId", "2");
            w.WriteAttributeString("borderId", "1");
            w.WriteAttributeString("xfId", "0");
            w.WriteAttributeString("applyFont", "1");
            w.WriteAttributeString("applyFill", "1");
            w.WriteAttributeString("applyBorder", "1");
            w.WriteAttributeString("applyAlignment", "1");
            E(w, "alignment");
            w.WriteAttributeString("vertical", "center");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();

            E(w, "cellStyles");
            w.WriteAttributeString("count", "1");
            E(w, "cellStyle");
            w.WriteAttributeString("name", "Normal");
            w.WriteAttributeString("xfId", "0");
            w.WriteAttributeString("builtinId", "0");
            w.WriteEndElement();
            w.WriteEndElement();

            w.WriteEndElement();
        }

        private static void WriteFont(XmlWriter w, bool bold)
        {
            E(w, "font");
            if (bold)
            {
                E(w, "b");
                w.WriteEndElement();
            }
            E(w, "sz");
            w.WriteAttributeString("val", "11");
            w.WriteEndElement();
            E(w, "name");
            w.WriteAttributeString("val", "Calibri");
            w.WriteEndElement();
            E(w, "family");
            w.WriteAttributeString("val", "2");
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WritePatternFill(XmlWriter w, string patternType, string rgb)
        {
            E(w, "fill");
            E(w, "patternFill");
            w.WriteAttributeString("patternType", patternType);
            if (rgb != null)
            {
                E(w, "fgColor");
                w.WriteAttributeString("rgb", rgb);
                w.WriteEndElement();
                E(w, "bgColor");
                w.WriteAttributeString("indexed", "64");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteBorderSides(XmlWriter w, string bottomRgb)
        {
            E(w, "left");
            w.WriteEndElement();
            E(w, "right");
            w.WriteEndElement();
            E(w, "top");
            w.WriteEndElement();
            E(w, "bottom");
            if (bottomRgb != null)
            {
                w.WriteAttributeString("style", "thin");
                E(w, "color");
                w.WriteAttributeString("rgb", bottomRgb);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            E(w, "diagonal");
            w.WriteEndElement();
        }

        private static void WriteXf(XmlWriter w, int fontId, int fillId, int borderId)
        {
            E(w, "xf");
            w.WriteAttributeString("numFmtId", "0");
            w.WriteAttributeString("fontId", fontId.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("fillId", fillId.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("borderId", borderId.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("xfId", "0");
            w.WriteEndElement();
        }

        // ── 工作表 ──

        private static void WriteSheet(XmlWriter w, SqlResultSet set, int cols, int dataRows, int maxCellChars, SqlXlsxInfo info)
        {
            int totalRows = 1 + dataRows;   // 含表头
            var colNames = new string[cols];
            for (int i = 0; i < cols; i++) colNames[i] = ColumnName(i + 1);
            string lastCol = cols > 0 ? colNames[cols - 1] : "A";
            string range = "A1:" + lastCol + Math.Max(1, totalRows).ToString(CultureInfo.InvariantCulture);

            w.WriteStartElement("worksheet", MainNs);
            E(w, "dimension");
            w.WriteAttributeString("ref", cols > 0 ? range : "A1");
            w.WriteEndElement();

            E(w, "sheetViews");
            E(w, "sheetView");
            w.WriteAttributeString("tabSelected", "1");
            w.WriteAttributeString("workbookViewId", "0");
            if (cols > 0 && dataRows > 0)
            {
                // 冻结表头：滚动时列名常驻（Excel「冻结首行」同款）
                E(w, "pane");
                w.WriteAttributeString("ySplit", "1");
                w.WriteAttributeString("topLeftCell", "A2");
                w.WriteAttributeString("activePane", "bottomLeft");
                w.WriteAttributeString("state", "frozen");
                w.WriteEndElement();
                E(w, "selection");
                w.WriteAttributeString("pane", "bottomLeft");
                w.WriteAttributeString("activeCell", "A2");
                w.WriteAttributeString("sqref", "A2");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();

            E(w, "sheetFormatPr");
            w.WriteAttributeString("defaultRowHeight", "15");
            w.WriteEndElement();

            if (cols > 0) WriteColumnWidths(w, set, cols);

            E(w, "sheetData");
            if (cols > 0)
                WriteRow(w, 1, set.Columns, cols, colNames, true, maxCellChars, info);
            for (int r = 0; r < dataRows; r++)
                WriteRow(w, r + 2, set.Rows[r], cols, colNames, false, maxCellChars, info);
            w.WriteEndElement();

            if (cols > 0)
            {
                E(w, "autoFilter");
                w.WriteAttributeString("ref", range);
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        /// <summary>列宽：前 100 行采样（与网格同口径），末宽 clamp [10, 60] 字符。</summary>
        private static void WriteColumnWidths(XmlWriter w, SqlResultSet set, int cols)
        {
            E(w, "cols");
            int sample = Math.Min(100, set.Rows.Count);
            for (int c = 0; c < cols; c++)
            {
                int maxLen = VisualLength(set.Columns[c]);
                for (int r = 0; r < sample; r++)
                {
                    var row = set.Rows[r];
                    if (c >= row.Count) continue;
                    var v = row[c];
                    if (string.IsNullOrEmpty(v) || v == "NULL") continue;
                    int len = VisualLength(v);
                    if (len > maxLen) maxLen = len;
                }
                int width = Math.Min(60, Math.Max(10, maxLen + 2));
                E(w, "col");
                w.WriteAttributeString("min", (c + 1).ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("max", (c + 1).ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("width", width.ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("customWidth", "1");
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        private static void WriteRow(XmlWriter w, int rowNumber, List<string> cells,
            int cols, string[] colNames, bool header, int maxCellChars, SqlXlsxInfo info)
        {
            string rowRef = rowNumber.ToString(CultureInfo.InvariantCulture);
            E(w, "row");
            w.WriteAttributeString("r", rowRef);
            for (int j = 0; j < cols; j++)
            {
                string raw = j < cells.Count ? cells[j] : null;
                if (!header && (string.IsNullOrEmpty(raw) || raw == "NULL")) continue;   // 空=不写单元格
                bool clamped;
                string text = PrepareCell(raw ?? "", maxCellChars, out clamped);
                if (clamped) info.CellsClamped++;
                E(w, "c");
                w.WriteAttributeString("r", colNames[j] + rowRef);
                if (header) w.WriteAttributeString("s", "1");
                w.WriteAttributeString("t", "inlineStr");
                E(w, "is");
                E(w, "t");
                w.WriteAttributeString("xml", "space", XmlNs, "preserve");
                w.WriteString(text);
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        /// <summary>单元格文本：先剔 XML 非法字符（Excel 会判包损坏），再按 32767 字符帽截断。</summary>
        internal static string PrepareCell(string raw, int maxChars, out bool clamped)
        {
            var s = Sanitize(raw);
            clamped = s.Length > maxChars;
            if (!clamped) return s;
            s = s.Substring(0, maxChars);
            // 截断点落在代理对中间会留孤立高位代理——XmlWriter 拒写且 Excel 不认
            if (s.Length > 0 && char.IsHighSurrogate(s[s.Length - 1])) s = s.Substring(0, s.Length - 1);
            return s;
        }

        /// <summary>XML 1.0 不允许的控制字符/孤立代理/U+FFFE·FFFF 剔除（\t \r \n 保留）。</summary>
        internal static string Sanitize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok;
                if (char.IsSurrogate(c))
                {
                    if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        if (sb != null) { sb.Append(c); sb.Append(s[i + 1]); }
                        i++;
                        continue;
                    }
                    ok = false;   // 孤立代理
                }
                else
                {
                    ok = c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c != '\uFFFE' && c != '\uFFFF');
                }
                if (!ok)
                {
                    if (sb == null)
                    {
                        sb = new StringBuilder(s.Length);
                        sb.Append(s, 0, i);
                    }
                    continue;
                }
                if (sb != null) sb.Append(c);
            }
            return sb == null ? s : sb.ToString();
        }

        /// <summary>1 起列号 → A..Z, AA..XFD（Excel 列名）。</summary>
        internal static string ColumnName(int index)
        {
            if (index < 1) return "";
            var sb = new StringBuilder(3);
            while (index > 0)
            {
                int rem = (index - 1) % 26;
                sb.Insert(0, (char)('A' + rem));
                index = (index - 1) / 26;
            }
            return sb.ToString();
        }

        /// <summary>显示宽（CJK/全角按 2 列算，Excel 列宽单位是半角字符）。</summary>
        internal static int VisualLength(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    n += 2;
                    i++;
                    continue;
                }
                n += c > 0x2E7F ? 2 : 1;   // CJK 统一表意文字起点附近（含全角标点）
            }
            return n;
        }

        /// <summary>元素起笔（spreadsheetml 主命名空间；子元素不带 ns 会被 XmlWriter 写成 xmlns=""）。</summary>
        private static void E(XmlWriter w, string name)
        {
            w.WriteStartElement(name, MainNs);
        }

        private static void WritePart(ZipArchive zip, string name, Action<XmlWriter> body)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var stream = entry.Open())
            {
                var settings = new XmlWriterSettings
                {
                    Encoding = new UTF8Encoding(false),
                    Indent = false,
                    CloseOutput = false,
                    CheckCharacters = true,
                };
                using (var w = XmlWriter.Create(stream, settings))
                {
                    w.WriteStartDocument(true);
                    body(w);
                    w.WriteEndDocument();
                }
            }
        }
    }
}

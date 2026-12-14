using System;
using System.Globalization;
using System.Text;

namespace WinAgent.Core.Services;

public static class MarkdownTableFormatter
{
    // 错误值映射统一走 ErrorValueDecoder（单一事实源；int 与整值 double 双命中，
    // Value2/dynamic 路径的错误码以 double 到达时同样解码为 "#REF!" 等）。

    public static string FormatToMarkdown(object[,] data, bool includeRowNumbers, int maxRows, int maxCols,
        int originRow = 1, int originCol = 1)
    {
        int rows = Math.Min(data.GetLength(0), maxRows);
        int cols = Math.Min(data.GetLength(1), maxCols);

        if (rows == 0 || cols == 0)
            return "*empty range*";

        // 表头用工作表真实列字母、行号列用真实工作表行号（origin 偏移）。
        // 旧形态 "Col1/Col2 + 1-based 索引行号" 要求模型自己换算偏移——返回集内索引 ≠ 工作表坐标，
        // 2026-09-14 实测（S14/nemotron）：模型读 A1:O20 时列错位一格，编造出"单价列被人名占用"、
        // "vEmpName=#REF!" 两条与快照矛盾的错误事实。绝对坐标从根上消掉这类错位。
        var sb = new StringBuilder();

        if (includeRowNumbers)
        {
            sb.Append("| 行\\列 |");
            for (int c = 1; c <= cols; c++)
                sb.Append($" {ColLetter(originCol + c - 1)} |");
            sb.AppendLine();
            sb.Append("|---|");
            for (int c = 1; c <= cols; c++)
                sb.Append("-----|");
            sb.AppendLine();
        }
        else
        {
            sb.Append('|');
            for (int c = 1; c <= cols; c++)
                sb.Append($" {ColLetter(originCol + c - 1)} |");
            sb.AppendLine();
            sb.Append('|');
            for (int c = 1; c <= cols; c++)
                sb.Append("-----|");
            sb.AppendLine();
        }

        // Build body
        for (int r = 1; r <= rows; r++)
        {
            if (includeRowNumbers)
                sb.Append($"| {originRow + r - 1} |");
            else
                sb.Append('|');

            for (int c = 1; c <= cols; c++)
            {
                var formatted = FormatCellValue(data[r, c]);
                sb.Append($" {formatted} |");
            }
            sb.AppendLine();
        }

        // 阶段5b:废除 MarkdownTableFormatter 的二次截断标注——read_range 头部注释行
        // 已含原始维度(N rows x M cols),截断声明统一由 PrivacyPipeline.Truncate 的
        // [Showing X of Y rows] 负责,避免双重标注(*... truncated* + [Showing])并存混淆模型。
        // 数据仍按 maxRows 截断(避免读太多),只是不再在表格尾部声明。
        return sb.ToString();
    }

    private static string ColLetter(int col)
    {
        string s = "";
        while (col > 0)
        {
            int rem = (col - 1) % 26;
            s = (char)('A' + rem) + s;
            col = (col - 1) / 26;
        }
        return s;
    }

    public static string FormatCellValue(object? value)
    {
        if (value == null || value is DBNull || value.Equals(Type.Missing))
            return "";


        if (value is int intVal)
            return intVal.ToString(CultureInfo.InvariantCulture);

        if (value is double dbl)
            return dbl.ToString("G", CultureInfo.InvariantCulture);

        if (value is DateTime dt)
            return dt.ToString("yyyy-MM-dd HH:mm:ss");

        if (value is decimal dec)
            return dec.ToString("G", CultureInfo.InvariantCulture);

        if (value is float f)
            return f.ToString("G", CultureInfo.InvariantCulture);

        // Escape pipe characters in text
        return value.ToString()!
            .Replace("|", "\\|")
            .Replace("\r", "")
            .Replace("\n", " ");
    }

        public static string FormatCellJson(object? value)
        {
            if (value == null || value is DBNull || value.Equals(Type.Missing))
                return "null";


        if (value is int intVal)
            return intVal.ToString(CultureInfo.InvariantCulture);

        if (value is double dbl)
            return dbl.ToString("G", CultureInfo.InvariantCulture);

        if (value is DateTime dt)
            return $"\"{dt:yyyy-MM-dd HH:mm:ss}\"";

        if (value is decimal dec)
            return dec.ToString("G", CultureInfo.InvariantCulture);

        if (value is float f)
            return f.ToString("G", CultureInfo.InvariantCulture);

        // Escape for JSON
        var escaped = value.ToString()!
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "\\r")
            .Replace("\t", "\\t");
        return $"\"{escaped}\"";
    }

    /// <summary>
    /// Format 2D data as a JSON-like structure suitable for inline display.
    /// </summary>
    public static string FormatDataToJson(object[,] data, int maxRows, int maxCols)
    {
        int rows = Math.Min(data.GetLength(0), maxRows);
        int cols = Math.Min(data.GetLength(1), maxCols);

        var sb = new StringBuilder();
        sb.Append("[");

        for (int r = 1; r <= rows; r++)
        {
            if (r > 1) sb.Append(",");
            sb.Append("\n  [");
            for (int c = 1; c <= cols; c++)
            {
                if (c > 1) sb.Append(", ");
                sb.Append(FormatCellJson(data[r, c]));
            }
            sb.Append(']');
        }

        if (data.GetLength(0) > maxRows)
            sb.Append($"\n  /* {data.GetLength(0) - maxRows} more rows truncated */");

        sb.AppendLine().Append(']');
        return sb.ToString();
    }
}

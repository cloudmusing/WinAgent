using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// CSV 导出纯逻辑（v4 §4.1，S4）：转义=含 `, " \n \r` 引号包裹+内部 `"`→`""`；NULL=空格空串；
    /// 物化截断时文件尾 `# truncated` 注释行。**公式注入口径=披露不消毒**（`= + - @` 开头单元格
    /// Excel 可解析为公式——SSMS/DBeaver 业界一致不消毒；导出成功提示附警示句，v4 §8.5 裁定）。
    /// BOM 由落盘方（SqlResultView）用 UTF8Encoding(true) 写入——Excel 双击中文不乱码。
    /// </summary>
    public static class SqlCsv
    {
        /// <summary>导出成功提示附的公式注入警示句（诚实口径——不改数据）。</summary>
        public const string InjectionWarning =
            "⚠ CSV 未做公式消毒：以 = + - @ 开头的单元格在 Excel 可被解析为公式——打开来源不明的导出文件时请谨慎";

        /// <summary>结果集 → CSV 文本（无 BOM——BOM 落盘时加）。</summary>
        public static string Export(SqlResultSet set)
        {
            if (set == null) return "";
            var sb = new StringBuilder();
            AppendRow(sb, set.Columns);
            foreach (var row in set.Rows)
                AppendRow(sb, row.Select(c => c == "NULL" ? "" : (c ?? "")));
            if (set.Truncated || set.TotalRows > set.Rows.Count)
                sb.Append("# truncated: ").Append(set.Rows.Count).Append(" of ").Append(set.TotalRows)
                  .Append(" rows (pane materialization cap — full result is on the server)\n");
            return sb.ToString();
        }

        private static void AppendRow(StringBuilder sb, IEnumerable<string> cells)
        {
            var first = true;
            foreach (var c in cells)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(Escape(c ?? ""));
            }
            sb.Append('\n');
        }

        /// <summary>单元格转义：含逗号/引号/换行 → 引号包裹+内部引号翻倍（RFC 4180）。</summary>
        public static string Escape(string v)
        {
            if (v.Length == 0) return "";
            if (v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return v;
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }
    }
}

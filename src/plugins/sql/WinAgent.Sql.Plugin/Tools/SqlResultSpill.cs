using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 大结果集泄洪（2026-10-27，成熟 harness 同构：大结果不进上下文，进"仓"）：
    /// 工具路径（sql_query/sql_execute）物化结果集时**单遍**全量落盘 CSV——内存仍只保留
    /// 预览帽（MaxRows 行 × MaxCellChars 格），CSV 收全量行（格帽放宽到 64KB）；小结果
    /// （未超预览帽且无格被截）落盘文件即删不留痕；工具输出=元数据+预览+文件句柄；
    /// 配套 sql_result_page 按页读回。目录 %AppData%\WinAgent\sqlpane\spills\，滚动保留最新 20 个文件。
    /// 转义与 SqlCsv.Export 同律（RFC 4180：含 , " \n \r 引号包裹+引号翻倍；NULL=空串）；
    /// 读取器为对偶状态机解析（引号内换行/逗号/翻倍引号全兼容）。公式注入同款披露不消毒。
    /// </summary>
    public static class SqlResultSpill
    {
        /// <summary>落盘单元格字符帽（比预览格帽宽——全量保真优先，仅防 varbinary(max) 级怪兽）。</summary>
        public const int SpillCellMaxChars = 64 * 1024;
        /// <summary>目录滚动保留数（新落盘触发修剪，防无限堆积）。</summary>
        public const int KeepFiles = 20;

        private static readonly object _gate = new object();

        /// <summary>落盘目录（懒建）。测试可注入（SetDir）。</summary>
        private static string _dir;
        public static string Dir
        {
            get
            {
                if (_dir == null)
                {
                    var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent");
                    _dir = Path.Combine(root, "sqlpane", "spills");
                }
                return _dir;
            }
        }

        /// <summary>测试缝：改写目录（传 null 复原默认）。</summary>
        internal static void SetDir(string dir) { _dir = dir; }

        /// <summary>新落盘文件路径（目录懒建；调用方保证在锁内串行）。ext 不带点
        /// （"csv"=结果集仓；"sql"=定义全文仓——原始换行，供读文件工具整读）。</summary>
        public static string NewPath(string tag, string ext = "csv")
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Dir);
                return Path.Combine(Dir, "q_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)
                    + "_" + (tag ?? "s") + "_" + Path.GetRandomFileName().Replace(".", "") + "." + ext);
            }
        }

        /// <summary>滚动修剪：保留最新 KeepFiles 个 *.csv / *.sql（新落盘触发修剪，防无限堆积）。</summary>
        public static void PruneOld()
        {
            try
            {
                lock (_gate)
                {
                    var dir = Dir;
                    if (!Directory.Exists(dir)) return;
                    var stale = new DirectoryInfo(dir)
                        .EnumerateFiles("*.csv")
                        .Concat(new DirectoryInfo(dir).EnumerateFiles("*.sql"))
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .Skip(KeepFiles);
                    foreach (var f in stale) { try { f.Delete(); } catch { } }
                }
            }
            catch { }   // 修剪失败不致命（最坏多占几个文件）
        }

        /// <summary>路径围栏：规范化后必须落在落盘目录内（sql_result_page 只读自家产物）。</summary>
        public static bool IsInSpillDir(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                var full = Path.GetFullPath(path);
                var dir = Path.GetFullPath(Dir);
                if (!dir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    dir += Path.DirectorySeparatorChar;
                return full.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // ── 写侧（Materialize 单遍消费）──

        /// <summary>流式落盘写器。WriteRow 每行即写（全量）；Close(keep:false) 删档（小结果不留痕）。</summary>
        public sealed class Writer : IDisposable
        {
            private readonly string _path;
            private StreamWriter _w;
            private bool _headerDone;

            public Writer(string path)
            {
                _path = path;
                _w = new StreamWriter(path, false, new UTF8Encoding(true));   // BOM——Excel 双击不乱码
            }

            public string Path_ { get { return _path; } }

            public void WriteHeader(List<string> columns)
            {
                if (_headerDone || _w == null) return;
                AppendRow(columns);
                _headerDone = true;
            }

            /// <summary>写一行（DBNull 已由调用方转 ""；格帽 SpillCellMaxChars+标注）。</summary>
            public void WriteRow(IList<string> cells)
            {
                if (_w == null) return;
                AppendRow(cells);
            }

            private void AppendRow(IList<string> cells)
            {
                var sb = new StringBuilder();
                for (int i = 0; i < cells.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    var v = cells[i] ?? "";
                    if (v.Length > SpillCellMaxChars) v = v.Substring(0, SpillCellMaxChars) + "…[spill cell cap]";
                    sb.Append(SqlCsv.Escape(v));
                }
                sb.Append('\n');
                _w.Write(sb.ToString());
            }

            /// <summary>收尾：keep=false 删档（未超预览帽的小结果）。异常路径经 Dispose 兜底删。</summary>
            public void Close(bool keep)
            {
                if (_w != null)
                {
                    try { _w.Dispose(); } catch { }
                    _w = null;
                }
                if (keep) PruneOld();
                else { try { File.Delete(_path); } catch { } }
            }

            public void Dispose() { Close(false); }
        }

        // ── 读侧（sql_result_page 消费）──

        /// <summary>一页数据（列名+行+全量行数——行数需扫到文件尾，页请求 O(文件) 换无索引 CSV 的简单性）。</summary>
        public sealed class Page
        {
            public List<string> Columns = new List<string>();
            public List<List<string>> Rows = new List<List<string>>();
            public long TotalRows;
        }

        /// <summary>分页读：offset 0 起含；limit 钳 [1,500]；文件不存在/越围栏由调用方先验。</summary>
        public static Page ReadPage(string path, long offset, int limit)
        {
            if (limit <= 0) limit = 50;
            if (limit > 500) limit = 500;
            if (offset < 0) offset = 0;
            var page = new Page();
            using (var sr = new StreamReader(path, new UTF8Encoding(true), detectEncodingFromByteOrderMarks: true))
            {
                List<string> row;
                var rowIndex = -1L;   // -1=header 行
                while ((row = ReadRecord(sr)) != null)
                {
                    if (rowIndex < 0)
                    {
                        page.Columns = row;
                        rowIndex = 0;
                        continue;
                    }
                    var n = rowIndex;
                    rowIndex++;
                    if (n >= offset && n < offset + limit) page.Rows.Add(row);
                }
                page.TotalRows = rowIndex;
            }
            return page;
        }

        /// <summary>RFC 4180 记录读取状态机（SqlCsv.Escape 的对偶：引号包裹、引号翻倍、内嵌 , \n \r 全兼容；\r\n 与 \n 行尾同收）。</summary>
        internal static List<string> ReadRecord(StreamReader sr)
        {
            if (sr.EndOfStream) return null;
            var cells = new List<string>();
            var sb = new StringBuilder();
            var inQuotes = false;
            var cellStarted = false;   // 空字段（""）与行尾区分
            int ci;
            while ((ci = sr.Read()) >= 0)
            {
                var c = (char)ci;
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (sr.Peek() == (int)'"') { sb.Append('"'); sr.Read(); }
                        else inQuotes = false;
                    }
                    else sb.Append(c);
                }
                else if (c == '"' && !cellStarted && sb.Length == 0)
                {
                    inQuotes = true;
                    cellStarted = true;
                }
                else if (c == ',')
                {
                    cells.Add(sb.ToString());
                    sb.Length = 0;
                    cellStarted = false;
                }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && sr.Peek() == (int)'\n') sr.Read();
                    break;
                }
                else
                {
                    sb.Append(c);
                    cellStarted = true;
                }
            }
            cells.Add(sb.ToString());
            return cells;
        }

        /// <summary>纯文本分页读（.sql 定义仓专用，2026-10-28：sql_result_page 曾把它当 CSV 解析——
        /// 逗号被拆成列、首行被当表头，定义不可复原，用户实录实锤）。不拆逗号/不剥引号/不并
        /// markdown 表；offset 0 起含；limit 钳 [1,5000]（文本行短，页深放宽）。</summary>
        public static Page ReadTextPage(string path, long offset, int limit)
        {
            if (limit <= 0) limit = 500;
            if (limit > 5000) limit = 5000;
            if (offset < 0) offset = 0;
            var page = new Page();
            var lines = File.ReadAllLines(path);   // \r\n/\n 通吃，BOM 自动剥
            page.TotalRows = lines.LongLength;
            for (long i = offset; i < lines.LongLength && page.Rows.Count < limit; i++)
                page.Rows.Add(new List<string> { lines[i] });
            return page;
        }
    }
}

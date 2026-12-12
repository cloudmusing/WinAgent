using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Text;

namespace WinAgent.Sql.Plugin
{
    /// <summary>计划节点 tooltip 的索引定义（2026-11-04 用户需求「tooltips 中的 index 显示它的定义，
    /// secondary tooltips 中显示」）：按 plan Object 的 (db, schema, table, index) 查 sys.indexes/
    /// sys.index_columns，拼 CREATE INDEX / ALTER TABLE ADD CONSTRAINT 定义。只在节点 tooltip
    /// 构建时预取（未连接不查，由 UI 层挂「未连接」说明），短 TTL 缓存 + 同键在途合并；
    /// 2026-11-04 用户反馈「悬停什么都没看见」：取不到不再静默——回调带回原因
    /// （未找到/查询失败+简讯），UI 层如实显示。</summary>
    internal static class SqlIndexDefinitionService
    {
        /// <summary>目录里查不到该索引（已删除或权限不足）时的说明。</summary>
        internal const string NotFoundNote = "目录中未找到该索引（可能已被删除，或缺少相应权限）";

        /// <summary>测试缝（无库回放）：非 null 时按 (sql, pars) 同步回放 SqlBatchResult。</summary>
        internal static Func<string, List<SqlParameter>, SqlBatchResult> TestQuery;

        private const int CacheMs = 120000;
        private sealed class Entry { public string Definition; public DateTime ExpiresUtc; }
        private static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, List<Action<string, string>>> Waiting = new Dictionary<string, List<Action<string, string>>>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Gate = new object();

        /// <summary>有连接（或测试缝）才允许起查询——无连接时 UI 层挂「未连接」说明而非查询。</summary>
        internal static bool CanResolve
        {
            get
            {
                if (TestQuery != null) return true;
                var snap = SqlPaneState.Default.Snapshot();
                return snap.Connected && !snap.ConnectionBroken;
            }
        }

        internal static void ResetForTests()
        {
            lock (Gate) { Cache.Clear(); Waiting.Clear(); }
        }

        /// <summary>开始取定义：缓存命中同步回调；否则起一次后台查询，完成后在调用线程（UI）回调。
        /// done 恒被调用一次：definition 非空=定义脚本；否则 note=原因（未找到/查询失败简讯）。</summary>
        internal static void BeginLoad(string server, string db, string schema, string table, string index, Action<string, string> done)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(table) || string.IsNullOrEmpty(index)) { done(null, null); return; }
            var key = (server ?? "") + "|" + db + "|" + (schema ?? "") + "|" + table + "|" + index;
            var cached = TryGetCached(key);
            if (cached != null) { done(cached, null); return; }
            lock (Gate)
            {
                List<Action<string, string>> list;
                if (Waiting.TryGetValue(key, out list)) { list.Add(done); return; }
                Waiting[key] = new List<Action<string, string>> { done };
            }
            if (TestQuery != null)
            {
                string definition = null, note = null;
                try { definition = Fetch(db, schema, table, index); }
                catch (Exception ex) { note = "查询失败：" + Brief(ex.Message); }
                if (definition == null && note == null) note = NotFoundNote;
                Complete(key, definition, note);
                return;
            }
            RunAsync(key, db, schema, table, index);
        }

        private static string TryGetCached(string key)
        {
            lock (Gate)
            {
                Entry e;
                if (!Cache.TryGetValue(key, out e)) return null;
                if (e.ExpiresUtc <= DateTime.UtcNow) { Cache.Remove(key); return null; }
                return e.Definition;
            }
        }

        private static async void RunAsync(string key, string db, string schema, string table, string index)
        {
            var session = SqlPaneState.Default;   // 捕获发起时的会话（等首查期间切页签不串库）
            string definition = null, note = null;
            try
            {
                var main = await session
                    .QueryAsync(SqlMetaTools.IndexDefinitionSql(db), 10, 50, Pars(table, schema, index))
                    .ConfigureAwait(true);
                SqlBatchResult filter = null;
                if (FirstRow(main) != null)
                    filter = await session
                        .QueryAsync(SqlMetaTools.IndexFilterByNameSql(db), 10, 50, Pars(table, schema, index))
                        .ConfigureAwait(true);
                definition = FormatFrom(main, filter, schema, table, index);
                if (definition == null) note = NotFoundNote;
            }
            catch (Exception ex) { definition = null; note = "查询失败：" + Brief(ex.Message); }
            Complete(key, definition, note);
        }

        private static string Fetch(string db, string schema, string table, string index)
        {
            var main = TestQuery(SqlMetaTools.IndexDefinitionSql(db), Pars(table, schema, index));
            SqlBatchResult filter = null;
            if (FirstRow(main) != null)
                filter = TestQuery(SqlMetaTools.IndexFilterByNameSql(db), Pars(table, schema, index));
            return FormatFrom(main, filter, schema, table, index);
        }

        private static List<SqlParameter> Pars(string table, string schema, string index)
        {
            return new List<SqlParameter>
            {
                new SqlParameter("@p0", table),
                new SqlParameter("@p1", (object)schema ?? DBNull.Value),
                new SqlParameter("@p2", index),
            };
        }

        private static List<string> FirstRow(SqlBatchResult res)
        {
            if (res == null || !res.Ok) return null;
            return res.Sets.SelectMany(s => s.Rows).FirstOrDefault(r => r != null && r.Count >= 7);
        }

        private static string FormatFrom(SqlBatchResult main, SqlBatchResult filter, string schema, string table, string index)
        {
            var row = FirstRow(main);
            if (row == null) return null;
            var fr = filter != null && filter.Ok
                ? filter.Sets.SelectMany(s => s.Rows).FirstOrDefault(r => r != null && r.Count > 0)
                : null;
            var filterText = fr != null && !string.IsNullOrEmpty(fr[0]) ? fr[0] : null;
            return Format(schema, table, index, Cell(row, 0), Cell(row, 1) == "1", Cell(row, 2) == "1",
                Cell(row, 3) == "1", Cell(row, 4) == "1", Cell(row, 5), Cell(row, 6), filterText);
        }

        private static string Cell(List<string> row, int i) { return i < row.Count && row[i] != null ? row[i] : ""; }

        /// <summary>定义脚本（测试可直调）：PK/UQ 约束索引→ALTER TABLE ADD CONSTRAINT（短，单行）；
        /// 普通索引→CREATE INDEX 多行排版（CREATE 行 / ON 行 / INCLUDE 行 / WHERE 行，2026-11-04
        /// 用户「弹出的 index 定义格式化一下更好看」）；键列/INCLUDE/过滤谓词按目录原值拼；
        /// 已禁用尾注行。</summary>
        internal static string Format(string schema, string table, string index, string typeDesc,
            bool unique, bool primaryKey, bool uniqueConstraint, bool disabled,
            string keyColumns, string includeColumns, string filter)
        {
            var qualified = string.IsNullOrEmpty(schema)
                ? SqlPaneState.QuoteId(table)
                : SqlPaneState.QuoteId(schema) + "." + SqlPaneState.QuoteId(table);
            var kind = string.IsNullOrEmpty(typeDesc) ? "NONCLUSTERED" : typeDesc;
            var keys = keyColumns ?? "";
            var sb = new StringBuilder();
            if (primaryKey || uniqueConstraint)
            {
                sb.Append("ALTER TABLE ").Append(qualified)
                  .Append(" ADD CONSTRAINT ").Append(SqlPaneState.QuoteId(index))
                  .Append(primaryKey ? " PRIMARY KEY " : " UNIQUE ").Append(kind);
                if (keys.Length > 0) sb.Append(" (").Append(keys).Append(')');
            }
            else
            {
                sb.Append("CREATE ");
                if (unique) sb.Append("UNIQUE ");
                sb.Append(kind).Append(" INDEX ").Append(SqlPaneState.QuoteId(index));
                sb.Append("\nON ").Append(qualified);
                if (keys.Length > 0) sb.Append(" (").Append(keys).Append(')');
                if (!string.IsNullOrEmpty(includeColumns)) sb.Append("\nINCLUDE (").Append(includeColumns).Append(')');
                if (!string.IsNullOrEmpty(filter)) sb.Append("\nWHERE ").Append(filter);
            }
            if (disabled) sb.Append("\n-- 已禁用（当前态）");
            return sb.ToString();
        }

        private static void Complete(string key, string definition, string note)
        {
            List<Action<string, string>> waiters;
            lock (Gate)
            {
                if (!string.IsNullOrEmpty(definition))
                    Cache[key] = new Entry { Definition = definition, ExpiresUtc = DateTime.UtcNow.AddMilliseconds(CacheMs) };
                Waiting.TryGetValue(key, out waiters);
                Waiting.Remove(key);
            }
            if (waiters == null) return;
            foreach (var cb in waiters)
            {
                try { cb(definition, note); } catch { }
            }
        }

        /// <summary>异常简讯：首行 + 100 字封顶（浮层里够定位即可）。</summary>
        private static string Brief(string message)
        {
            if (string.IsNullOrEmpty(message)) return "未知错误";
            var firstLine = message.Split('\n')[0].Trim();
            return firstLine.Length > 100 ? firstLine.Substring(0, 100) + "…" : firstLine;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SELECT * 展开 / INSERT 列清单（F4，2026-11-07）：ScriptDom 解析 + 作用域列缓存，
    /// 纯函数返回文本编辑集（应用层 SqlPane.ApplyEdits 单 undo）。失败一律不改文本，
    /// reason 供状态栏文案：parse/loading/unresolved/none/has-columns/no-insertable。
    /// </summary>
    public static class SqlExpandService
    {
        /// <summary>展开光标所在语句内的全部 SelectStarExpression（COUNT(*) 天然不是该节点）。
        /// 列缓存未就绪=loading（调用方应 Prefetch）；对象/别名解析不出=unresolved。</summary>
        public static List<SqlTextEdit> ExpandSelectStar(string text, int caret, ScopeModel scope, string db,
            Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit, out string reason)
        {
            reason = null;
            if (string.IsNullOrEmpty(text)) { reason = "parse"; return null; }
            caret = Math.Max(0, Math.Min(caret, text.Length));
            TSqlFragment frag = Parse(text);
            if (frag == null) { reason = "parse"; return null; }
            var stmt = FindStatement(frag as TSqlScript, caret);
            if (stmt == null) { reason = "none"; return null; }
            var collector = new Collector();
            try { frag.Accept(collector); } catch { reason = "parse"; return null; }
            var stars = collector.Stars
                .Where(s => s.StartOffset >= stmt.StartOffset
                    && s.StartOffset + s.FragmentLength <= stmt.StartOffset + stmt.FragmentLength)
                .ToList();
            if (stars.Count == 0) { reason = "none"; return null; }

            var edits = new List<SqlTextEdit>();
            foreach (var node in stars)
            {
                int star = FindStar(text, node);
                if (star < 0) continue;
                if (IsCountStar(text, star)) continue;   // 防御：COUNT(*) 若被解析成列星也不展开
                int start = FindReplacementStart(text, star);
                string qualifier = node.Qualifier != null ? LastIdentifier(node.Qualifier) : null;
                string kind;
                List<string> names = ResolveColumns(scope, db, qualifier, columnsProvider, catalogHit, out kind);
                if (names == null) { reason = kind; return null; }
                if (names.Count == 0) { reason = "unresolved"; return null; }
                edits.Add(new SqlTextEdit
                {
                    Start = start,
                    Length = star - start + 1,
                    Text = string.Join(", ", names),
                });
            }
            return edits.Count > 0 ? edits : null;
        }

        /// <summary>INSERT 目标表列清单：排除 IDENTITY/计算列/timestamp/rowversion；已有空 ()
        /// 替换，无列清单插在表名后，已有列清单=has-columns 不动。</summary>
        public static List<SqlTextEdit> BuildInsertColumnList(string text, int caret, ScopeModel scope, string db,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas, out string reason,
            Func<string, string, bool> catalogHit = null)
        {
            reason = null;
            if (string.IsNullOrEmpty(text)) { reason = "parse"; return null; }
            caret = Math.Max(0, Math.Min(caret, text.Length));
            TSqlFragment frag = Parse(text);
            if (frag == null) { reason = "parse"; return null; }
            var collector = new Collector();
            try { frag.Accept(collector); } catch { reason = "parse"; return null; }
            InsertStatement insert = null;
            foreach (var i in collector.Inserts)
                if (caret >= i.StartOffset && caret <= i.StartOffset + i.FragmentLength)
                { if (insert == null || i.FragmentLength < insert.FragmentLength) insert = i; }
            if (insert == null) { reason = "none"; return null; }

            var spec = insert.InsertSpecification;
            // 空列清单 INSERT INTO t () ...：ScriptDom 把 t 解析成零参表函数引用——同为
            // 目标表（Parameters 非空才是真 TVF，不猜）。后面统一按 SchemaObject 区间定位。
            SchemaObjectName targetName = null;
            if (spec != null)
            {
                var named = spec.Target as NamedTableReference;
                if (named != null) targetName = named.SchemaObject;
                else
                {
                    var fn = spec.Target as SchemaObjectFunctionTableReference;
                    if (fn != null && (fn.Parameters == null || fn.Parameters.Count == 0))
                        targetName = fn.SchemaObject;
                }
            }
            if (targetName == null || targetName.Identifiers.Count == 0)
            { reason = "unresolved"; return null; }
            var ids = targetName.Identifiers;
            string name = ids[ids.Count - 1].Value;
            string schema = ids.Count >= 2 ? ids[ids.Count - 2].Value : null;
            if (string.IsNullOrEmpty(schema))
            {
                var t = SqlCompletionEngine.FindByAliasOrName(scope, name);
                if (t != null) schema = t.Schema;
            }

            var metas = SafeMetas(columnMetas, db, schema, name);
            if (metas == null)
            {
                reason = catalogHit != null && !catalogHit(schema, name) ? "unresolved" : "loading";
                return null;
            }
            var cols = metas
                .Where(m => m != null && !string.IsNullOrEmpty(m.Name))
                .Where(m => !m.Identity && !m.Computed)
                .Where(m => !IsRowVersion(m.Type))
                .Select(m => m.Name)
                .ToList();
            if (cols.Count == 0) { reason = "no-insertable"; return null; }
            string list = "(" + string.Join(", ", cols) + ")";

            int end = targetName.StartOffset + targetName.FragmentLength;
            while (end > targetName.StartOffset && end - 1 < text.Length && char.IsWhiteSpace(text[end - 1])) end--;
            int p = end;
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            if (p < text.Length && text[p] == '(')
            {
                int close = FindMatchingParen(text, p);
                if (close > 0)
                {
                    string inner = text.Substring(p + 1, close - p - 1);
                    if (inner.Trim().Length > 0) { reason = "has-columns"; return null; }
                    return new List<SqlTextEdit> { new SqlTextEdit { Start = p, Length = close - p + 1, Text = list } };
                }
            }
            return new List<SqlTextEdit> { new SqlTextEdit { Start = end, Length = 0, Text = " " + list } };
        }

        /// <summary>右键菜单可用性的轻量判定（Opened 里不得跑 ScriptDom——方案 F4 UI）。</summary>
        public static bool MightHaveSelectStar(string text)
        {
            return !string.IsNullOrEmpty(text) && text.IndexOf('*') >= 0;
        }

        /// <summary>光标前（当前分号段内）是否出现 INSERT INTO（轻量扫描，不解析）。</summary>
        public static bool HasInsertIntoBefore(string text, int caret)
        {
            if (string.IsNullOrEmpty(text)) return false;
            int end = Math.Max(0, Math.Min(caret, text.Length));
            int start = end > 0 ? text.LastIndexOf(';', end - 1) : -1;
            var seg = text.Substring(start + 1, end - start - 1);
            return seg.IndexOf("INSERT", StringComparison.OrdinalIgnoreCase) >= 0
                && seg.IndexOf("INTO", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ── 解析/节点收集 ──

        private static TSqlFragment Parse(string text)
        {
            try
            {
                IList<ParseError> errors;
                var frag = new TSql160Parser(true).Parse(new StringReader(text), out errors);
                if (frag == null || (errors != null && errors.Count > 0)) return null;
                return frag;
            }
            catch { return null; }
        }

        /// <summary>光标所在顶层语句（嵌套按最短片段取；光标落在语句间空白取最近前语句）。</summary>
        private static TSqlStatement FindStatement(TSqlScript script, int caret)
        {
            if (script == null) return null;
            TSqlStatement best = null;
            TSqlStatement nearest = null;
            foreach (var b in script.Batches)
            {
                foreach (var s in b.Statements)
                {
                    int end = s.StartOffset + s.FragmentLength;
                    if (caret >= s.StartOffset && caret <= end)
                    {
                        if (best == null || s.FragmentLength < best.FragmentLength) best = s;
                    }
                    if (s.StartOffset <= caret && (nearest == null || s.StartOffset > nearest.StartOffset)) nearest = s;
                }
            }
            return best ?? nearest;
        }

        private sealed class Collector : TSqlFragmentVisitor
        {
            public readonly List<SelectStarExpression> Stars = new List<SelectStarExpression>();
            public readonly List<InsertStatement> Inserts = new List<InsertStatement>();

            public override void ExplicitVisit(SelectStarExpression node)
            {
                Stars.Add(node);
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(InsertStatement node)
            {
                Inserts.Add(node);
                base.ExplicitVisit(node);
            }
        }

        // ── 列解析 ──

        /// <summary>限定星（alias.* / table.*）或裸星（单表裸列/多表带别名）→ 列名列表。
        /// 返回 null 时 kind=loading/unresolved（调用方原样回传给 reason）。</summary>
        private static List<string> ResolveColumns(ScopeModel scope, string db, string qualifier,
            Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit, out string kind)
        {
            kind = null;
            if (scope == null) { kind = "unresolved"; return null; }
            if (!string.IsNullOrEmpty(qualifier))
            {
                var t = SqlCompletionEngine.FindByAliasOrName(scope, qualifier);
                if (t == null) { kind = "unresolved"; return null; }
                var cols = ColumnsOf(t, scope, db, columnsProvider, catalogHit, out kind);
                if (cols == null) return null;
                var prefix = SqlCompletionEngine.DisplayName(t);
                return cols.Select(c => prefix + "." + c).ToList();
            }
            var tables = new List<ScopeTable>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in scope.Tables)
            {
                if (t == null || SqlCompletionEngine.IsShadowedCteDef(scope, t)) continue;
                var key = (t.Schema ?? "") + "\u0001" + (t.Name ?? "") + "\u0001" + (t.Alias ?? "");
                if (seen.Add(key)) tables.Add(t);
            }
            if (tables.Count == 0) { kind = "unresolved"; return null; }
            bool qualify = tables.Count > 1;
            var result = new List<string>();
            foreach (var t in tables)
            {
                var cols = ColumnsOf(t, scope, db, columnsProvider, catalogHit, out kind);
                if (cols == null) return null;
                var prefix = qualify ? SqlCompletionEngine.DisplayName(t) + "." : "";
                foreach (var c in cols) result.Add(prefix + c);
            }
            return result;
        }

        private static List<string> ColumnsOf(ScopeTable t, ScopeModel scope, string db,
            Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit, out string kind)
        {
            kind = null;
            var cols = SqlCompletionEngine.ColumnsForPair(t, scope, db, columnsProvider, catalogHit);
            if (cols != null) return cols;
            kind = catalogHit != null && !catalogHit(t.Schema, t.Name) ? "unresolved" : "loading";
            return null;
        }

        private static List<SqlColumnMeta> SafeMetas(Func<string, string, string, List<SqlColumnMeta>> f,
            string db, string schema, string name)
        {
            if (f == null) return null;
            try { return f(db, schema, name); } catch { return null; }
        }

        private static bool IsRowVersion(string type)
        {
            if (string.IsNullOrEmpty(type)) return false;
            return type.Trim().StartsWith("timestamp", StringComparison.OrdinalIgnoreCase)
                || type.Trim().StartsWith("rowversion", StringComparison.OrdinalIgnoreCase);
        }

        // ── 文本定位 ──

        private static int FindStar(string text, SelectStarExpression node)
        {
            int start = Math.Max(0, Math.Min(node.StartOffset, text.Length));
            int len = Math.Min(node.FragmentLength, text.Length - start);
            if (len <= 0) return -1;
            return text.IndexOf('*', start, len);
        }

        /// <summary>替换起点：星号紧前（隔空白）是 "." 时回溯限定词（a.* 整体替换，防拼出 a.col1, col2）。</summary>
        private static int FindReplacementStart(string text, int star)
        {
            int p = star - 1;
            while (p >= 0 && char.IsWhiteSpace(text[p])) p--;
            if (p < 0 || text[p] != '.') return star;
            int qEnd = p;
            p--;
            while (p >= 0 && char.IsWhiteSpace(text[p])) p--;
            while (p >= 0 && IsIdentChar(text[p])) p--;
            int qStart = p + 1;
            return qStart < qEnd ? qStart : star;
        }

        private static bool IsIdentChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$' || c == '[' || c == ']';
        }

        /// <summary>COUNT(*)/COUNT_BIG(*) 防御判定：星号前依次是 "(" 与函数名。</summary>
        private static bool IsCountStar(string text, int star)
        {
            int p = star - 1;
            while (p >= 0 && char.IsWhiteSpace(text[p])) p--;
            if (p < 0 || text[p] != '(') return false;
            int wordEnd = p;
            p--;
            while (p >= 0 && char.IsWhiteSpace(text[p])) p--;
            int wordStart = p + 1;
            if (wordStart >= wordEnd) return false;
            while (p >= 0 && (char.IsLetterOrDigit(text[p]) || text[p] == '_')) p--;
            wordStart = p + 1;
            string name = text.Substring(wordStart, wordEnd - wordStart);
            return string.Equals(name, "COUNT", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "COUNT_BIG", StringComparison.OrdinalIgnoreCase);
        }

        private static string LastIdentifier(MultiPartIdentifier q)
        {
            if (q == null || q.Identifiers == null || q.Identifiers.Count == 0) return null;
            var id = q.Identifiers[q.Identifiers.Count - 1];
            return id != null ? id.Value : null;
        }

        private static int FindMatchingParen(string text, int open)
        {
            int depth = 0;
            for (int i = open; i < text.Length; i++)
            {
                if (text[i] == '(') depth++;
                else if (text[i] == ')')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }
    }
}

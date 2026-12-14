using System;
using System.Collections.Generic;
using System.Linq;

namespace WinAgent.Sql.Plugin
{
    /// <summary>悬停卡正文行的结构类别（弹窗据此排版；Lines 仍是纯文本投影供测试/探针）。</summary>
    public enum SqlHoverRowKind { Text, Code, Hint, Field, Section, Column, ForeignKey, Note }

    /// <summary>结构化正文行：字段=标签/值，列=名/类型/徽章/备注，外键=名/箭头/目标。</summary>
    public sealed class SqlHoverRow
    {
        public SqlHoverRowKind Kind;
        public string Label;
        public string Name;
        public string Type;
        public string Arrow;
        public string Value;
        public List<string> Badges = new List<string>();
        public string Note;
    }

    /// <summary>悬停卡片模型（纯数据；弹窗只管展示）。</summary>
    public sealed class SqlHoverCard
    {
        public string Kind;          // table/column/alias/proc/var/lint
        public string Title;
        public string Subtitle;
        public List<string> Lines = new List<string>();
        /// <summary>与 Lines 同序的结构化行（排版用；Lines 保持原文本口径）。</summary>
        public List<SqlHoverRow> Rows = new List<SqlHoverRow>();
        /// <summary>命中词区间（弹窗锚定矩形用；lint 卡=发现区间）。</summary>
        public int Start, End;
        /// <summary>行数估算/元数据预取定位（表/别名/列卡；null=不适用）。</summary>
        public string Db, Schema, Table;
        /// <summary>来源对象种类（table/view/proc/func/tvf/synonym…；预取参数/列时区分）。</summary>
        public string ObjectKind;

        public void AddText(string text)
        {
            text = text ?? "";
            Lines.Add(text);
            Rows.Add(new SqlHoverRow { Kind = SqlHoverRowKind.Text, Value = text });
        }

        public void AddCode(string text)
        {
            text = text ?? "";
            Lines.Add(text);
            Rows.Add(new SqlHoverRow { Kind = SqlHoverRowKind.Code, Value = text });
        }

        public void AddHint(string text)
        {
            text = text ?? "";
            Lines.Add(text);
            Rows.Add(new SqlHoverRow { Kind = SqlHoverRowKind.Hint, Value = text });
        }

        public void AddField(string label, string value)
        {
            label = label ?? "";
            value = value ?? "";
            Lines.Add(label + " : " + value);
            Rows.Add(new SqlHoverRow { Kind = SqlHoverRowKind.Field, Label = label, Value = value });
        }

        public void AddSection(string label)
        {
            label = label ?? "";
            Lines.Add(label + " :");
            Rows.Add(new SqlHoverRow { Kind = SqlHoverRowKind.Section, Label = label });
        }

        public void AddNote(string text)
        {
            text = text ?? "";
            Lines.Add("  " + text);
            Rows.Add(new SqlHoverRow { Kind = SqlHoverRowKind.Note, Value = text });
        }

        public void AddColumn(string name, string type, IList<string> badges = null, string note = null)
        {
            name = name ?? "";
            var line = "  " + name;
            if (!string.IsNullOrEmpty(type)) line += "  " + type;
            var marks = badges != null ? new List<string>(badges) : new List<string>();
            if (marks.Count > 0) line += "  " + string.Join(" · ", marks);
            if (!string.IsNullOrEmpty(note)) line += "  — " + note;
            Lines.Add(line);
            Rows.Add(new SqlHoverRow { Kind = SqlHoverRowKind.Column, Name = name, Type = type, Badges = marks, Note = note });
        }

        public void AddForeignKey(string name, string arrow, string target)
        {
            name = name ?? "";
            arrow = arrow ?? "";
            target = target ?? "";
            Lines.Add("  " + name + " " + arrow + " " + target);
            Rows.Add(new SqlHoverRow { Kind = SqlHoverRowKind.ForeignKey, Name = name, Arrow = arrow, Value = target });
        }
    }

    /// <summary>
    /// 编辑器悬停模型（2026-11-07 F3，纯函数）：光标偏移 → 词 → 表/列/别名/过程/变量卡片。
    /// 元数据从缓存窥视（columns/metas/parameters 委托可空——未就绪只显示已有字段，不显示加载中）。
    /// 串/注释内不产卡片；lint 命中优先（P3 接入）。
    /// </summary>
    public static class SqlHoverModel
    {
        public static SqlHoverCard Build(string text, int offset, ScopeModel scope, string db,
            List<CatalogObject> catalog,
            Func<string, string, string, List<string>> columnsProvider = null,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas = null,
            Func<string, string, string, List<SqlParameterMeta>> parameters = null,
            IReadOnlyList<SqlForeignKeyMeta> fks = null,
            IReadOnlyList<SqlLintFinding> lintFindings = null)
        {
            if (string.IsNullOrEmpty(text) || offset < 0 || offset > text.Length) return null;
            if (offset == text.Length && offset > 0) offset--;
            if (SqlCompletionEngine.InsideStringOrComment(text, offset)) return null;

            // lint 命中优先（首行「检查 · 规则」+ 消息；有修复时提示 Alt+Enter）
            if (lintFindings != null)
            {
                foreach (var f in lintFindings)
                {
                    if (f == null || offset < f.Start || offset > f.Start + Math.Max(1, f.Length)) continue;
                    var card = new SqlHoverCard
                    {
                        Kind = "lint",
                        Title = "检查 · " + f.RuleId,
                        Subtitle = f.Severity == SqlLintSeverity.Warning ? "警告" : "提示",
                    };
                    card.AddText(f.Message);
                    if (f.HasFix) card.AddHint("Alt+Enter 快速修复");
                    card.Start = f.Start;
                    card.End = f.Start + Math.Max(1, f.Length);
                    return card;
                }
            }

            int start, end;
            if (!TryTokenAt(text, offset, out start, out end)) return null;
            string name = Unbracket(text.Substring(start, end - start));
            if (string.IsNullOrEmpty(name)) return null;
            string qualifier = null;
            if (start > 0 && text[start - 1] == '.')
            {
                int qEnd = start - 1;
                int qStart = qEnd;
                while (qStart > 0 && IsTokenChar(text[qStart - 1])) qStart--;
                qualifier = Unbracket(text.Substring(qStart, qEnd - qStart));
                if (qualifier.Length == 0) qualifier = null;
            }

            // @变量：同脚本 DECLARE 扫描
            if (name.StartsWith("@", StringComparison.Ordinal))
            {
                var type = FindDeclaredType(text, name);
                if (type == null) return null;
                var card = new SqlHoverCard { Kind = "var", Title = name, Subtitle = "变量", Start = start, End = end };
                card.AddCode("DECLARE " + name + " " + type);
                return card;
            }

            if (string.IsNullOrEmpty(db)) return null;

            SqlHoverCard result = null;
            // 限定词路径：别名/表名 → 列；schema → 对象
            if (qualifier != null)
            {
                var t = SqlCompletionEngine.FindByAliasOrName(scope, qualifier);
                if (t != null) result = ColumnCard(t, name, db, columnMetas);
                else
                {
                    var obj = FindCatalog(catalog, qualifier, name);
                    if (obj != null) result = ObjectCard(obj, db, catalog, columnsProvider, columnMetas, parameters, fks);
                }
            }
            else
            {
                // 裸词：别名 → 别名卡；目录对象 → 对象卡；单表作用域列 → 列卡
                var aliasTable = FindByAlias(scope, name);
                if (aliasTable != null) result = AliasCard(aliasTable, db, columnsProvider, columnMetas, parameters, fks);
                else
                {
                    var hit = FindCatalogByName(catalog, name);
                    if (hit != null) result = ObjectCard(hit, db, catalog, columnsProvider, columnMetas, parameters, fks);
                    else if (scope != null && scope.Tables.Count == 1)
                    {
                        var only = scope.Tables[0];
                        var cols = ColumnsOf(only, db, columnsProvider);
                        if (cols != null && cols.Any(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)))
                            result = ColumnCard(only, name, db, columnMetas);
                    }
                }
            }
            if (result == null) return null;
            result.Start = start;
            result.End = end;
            return result;
        }

        // ── 卡片构造 ──

        private static SqlHoverCard ColumnCard(ScopeTable t, string column, string db,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas)
        {
            var src = string.IsNullOrEmpty(t.Schema) ? t.Name : t.Schema + "." + t.Name;
            var card = new SqlHoverCard
            {
                Kind = "column", Title = column, Subtitle = "列 · " + src,
                ObjectKind = t.Kind ?? "table",
            };
            // 来源是真实对象才登记定位（派生表/CTE/VALUES 无库表列可预取；行数估算按 Kind 过滤不受影响）
            if (!t.ColumnsKnown && t.Kind != "derived" && t.Kind != "cte" && t.Kind != "values")
            {
                card.Db = db;
                card.Schema = t.Schema;
                card.Table = t.Name;
            }
            var metas = SafeMetas(columnMetas, db, t);
            SqlColumnMeta m = null;
            if (metas != null)
                m = metas.FirstOrDefault(x => string.Equals(x.Name, column, StringComparison.OrdinalIgnoreCase));
            if (m != null)
            {
                if (!string.IsNullOrEmpty(m.Type)) card.AddField("类型", m.Type);
                if (!string.IsNullOrEmpty(m.Null)) card.AddField("可空", m.Null);
                var def = SqlCompletionEngine.TrimDefault(m.Default);
                if (def != null) card.AddField("默认", def);
                if (m.Identity) card.AddText("IDENTITY 自增列");
                if (m.Computed) card.AddText("计算列");
                if (m.Pk) card.AddText("主键");
                if (!string.IsNullOrEmpty(m.Remarks)) card.AddField("说明", m.Remarks);
            }
            if (!string.IsNullOrEmpty(t.Alias) && !string.Equals(t.Alias, t.Name, StringComparison.OrdinalIgnoreCase))
                card.AddField("别名", t.Alias);
            return card;
        }

        private static SqlHoverCard AliasCard(ScopeTable t, string db,
            Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas,
            Func<string, string, string, List<SqlParameterMeta>> parameters,
            IReadOnlyList<SqlForeignKeyMeta> fks)
        {
            var src = string.IsNullOrEmpty(t.Schema) ? t.Name : t.Schema + "." + t.Name;
            var obj = new CatalogObject { Kind = t.Kind ?? "table", Schema = t.Schema, Name = t.Name };
            var card = ObjectCard(obj, db, null, columnsProvider, columnMetas, parameters, fks);
            card.Kind = "alias";
            card.Title = SqlCompletionEngine.DisplayName(t) + " → " + src;
            card.Subtitle = "表别名";
            return card;
        }

        private static SqlHoverCard ObjectCard(CatalogObject o, string db, List<CatalogObject> catalog,
            Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas,
            Func<string, string, string, List<SqlParameterMeta>> parameters,
            IReadOnlyList<SqlForeignKeyMeta> fks)
        {
            var full = string.IsNullOrEmpty(o.Schema) ? o.Name : o.Schema + "." + o.Name;
            var card = new SqlHoverCard
            {
                Kind = "table",
                ObjectKind = o.Kind,
                Title = full,
                Subtitle = SqlCompletionEngine.KindZh(o.Kind),
                Db = db,
                Schema = o.Schema,
                Table = o.Name,
            };
            bool isRoutine = o.Kind == "proc" || o.Kind == "func";
            var cols = isRoutine ? null : SafeColumns(columnsProvider, db, o.Schema ?? "dbo", o.Name);
            if (cols != null) card.AddField("列数", cols.Count.ToString());
            var metas = isRoutine ? null : SafeMetas(columnMetas, db, new ScopeTable { Schema = o.Schema, Name = o.Name });
            if (metas != null)
            {
                var pk = metas.Where(m => m.Pk).Select(m => m.Name).ToList();
                if (pk.Count > 0) card.AddField("主键", string.Join(", ", pk));
            }
            AppendColumnList(card, cols, metas);
            if (fks != null)
            {
                var related = fks.Where(f => !f.Disabled && Matches(f, o)).ToList();
                if (related.Count > 0)
                {
                    card.AddField("外键", related.Count + " 个");
                    foreach (var f in related.Take(3))
                        card.AddForeignKey(f.Name,
                            string.Equals(f.Schema, o.Schema, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(f.Table, o.Name, StringComparison.OrdinalIgnoreCase) ? "→" : "←",
                            string.Equals(f.Schema, o.Schema, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(f.Table, o.Name, StringComparison.OrdinalIgnoreCase)
                                ? f.RefSchema + "." + f.RefTable
                                : f.Schema + "." + f.Table);
                }
            }
            if (o.Kind == "proc" || o.Kind == "func" || o.Kind == "tvf")
            {
                var pars = SafeParameters(parameters, db, o.Schema, o.Name);
                if (pars != null)
                {
                    var ins = pars.Where(p => !p.IsReturn).ToList();
                    var ret = pars.FirstOrDefault(p => p.IsReturn);
                    card.AddSection("参数（" + ins.Count + "）");
                    if (ins.Count == 0) card.AddNote("（无）");
                    else foreach (var p in ins)
                        card.AddColumn(p.Name, p.Type, p.Out == "OUT" ? new[] { "OUT" } : null);
                    if (ret != null && !string.IsNullOrEmpty(ret.Type)) card.AddField("返回", ret.Type);
                }
            }
            return card;
        }

        /// <summary>列清单行上限：弹窗正文区可滚动，但千列表全铺给 WPF 无意义——超出注明余数。</summary>
        internal const int MaxColumnListLines = 80;

        /// <summary>表卡列清单（悬停主信息面）：名字序取列，元数据按名合并出类型/键/自增/计算/注释。</summary>
        private static void AppendColumnList(SqlHoverCard card, List<string> names, List<SqlColumnMeta> metas)
        {
            if (names == null && metas == null) return;   // 元数据未就绪：不写「列」段（预取回填后整卡重绘）
            List<string> ordered;
            if (names != null) ordered = names;
            else
            {
                ordered = new List<string>(metas.Count);
                foreach (var m in metas) ordered.Add(m.Name);
            }
            card.AddSection("列（" + ordered.Count + "）");
            if (ordered.Count == 0) { card.AddNote("（无）"); return; }
            int shown = Math.Min(ordered.Count, MaxColumnListLines);
            for (int i = 0; i < shown; i++)
            {
                string name = ordered[i];
                SqlColumnMeta m = null;
                if (metas != null)
                    m = metas.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                var type = m != null && !string.IsNullOrEmpty(m.Type) ? m.Type : null;
                var flags = new List<string>();
                if (m != null)
                {
                    if (m.Pk) flags.Add("PK");
                    if (m.Identity) flags.Add("IDENTITY");
                    if (m.Computed) flags.Add("计算列");
                }
                string remark = null;
                if (m != null && !string.IsNullOrEmpty(m.Remarks))
                {
                    remark = m.Remarks.Replace("\r", " ").Replace("\n", " ").Trim();
                    if (remark.Length > 30) remark = remark.Substring(0, 29) + "…";   // 卡片宽 520：名字+类型后仍留得下注释
                    if (remark.Length == 0) remark = null;
                }
                card.AddColumn(name, type, flags, remark);
            }
            if (ordered.Count > shown)
                card.AddNote("… 其余 " + (ordered.Count - shown) + " 列未列出（共 " + ordered.Count + " 列）");
        }

        // ── 词/元数据辅助 ──

        internal static bool IsTokenChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$' || c == '[' || c == ']';
        }

        internal static bool TryTokenAt(string text, int offset, out int start, out int end)
        {
            start = end = -1;
            if (string.IsNullOrEmpty(text) || offset < 0 || offset >= text.Length) return false;
            int pos = offset;
            if (!IsTokenChar(text[pos]))
            {
                if (pos > 0 && IsTokenChar(text[pos - 1])) pos--;
                else return false;
            }
            int s = pos;
            while (s > 0 && IsTokenChar(text[s - 1])) s--;
            int e = pos;
            while (e < text.Length && IsTokenChar(text[e])) e++;
            // 括号名内含空格（[My Col]）：向左找回 '['，向右补齐 ']'
            if (text[s] != '[')
            {
                int lb = text.LastIndexOf('[', s);
                if (lb >= 0 && (lb == 0 || !IsTokenChar(text[lb - 1]))
                    && text.IndexOf(']', lb) >= offset) s = lb;
            }
            if (s < text.Length && text[s] == '[')
            {
                int rb = text.IndexOf(']', Math.Max(e, pos));
                if (rb >= 0) e = rb + 1;
            }
            start = s;
            end = e;
            return true;
        }

        private static string Unbracket(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (s.Length >= 2 && s[0] == '[' && s[s.Length - 1] == ']')
                return s.Substring(1, s.Length - 2).Replace("]]", "]");
            return s;
        }

        private static string FindDeclaredType(string text, string name)
        {
            // 轻量扫描 DECLARE @var type（不跑 ScriptDom；同脚本变量悬停够用）
            int i = 0;
            while (i < text.Length)
            {
                int at = text.IndexOf("DECLARE", i, StringComparison.OrdinalIgnoreCase);
                if (at < 0) return null;
                int j = at + 7;
                while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                int vStart = j;
                while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_' || text[j] == '@')) j++;
                string v = text.Substring(vStart, j - vStart);
                if (string.Equals(v, name, StringComparison.OrdinalIgnoreCase))
                {
                    while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                    int tStart = j;
                    while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_' || text[j] == '(' || text[j] == ')' || text[j] == ',' || text[j] == '.')) j++;
                    var type = text.Substring(tStart, j - tStart);
                    return type.Length == 0 ? null : type;
                }
                i = at + 7;
            }
            return null;
        }

        private static ScopeTable FindByAlias(ScopeModel scope, string name)
        {
            if (scope == null) return null;
            foreach (var t in scope.Tables)
                if (!string.IsNullOrEmpty(t.Alias)
                    && !string.Equals(t.Alias, t.Name, StringComparison.OrdinalIgnoreCase)   // 无别名时解析器把 Alias 填成表名——按表卡显示
                    && string.Equals(t.Alias, name, StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }

        private static CatalogObject FindCatalog(List<CatalogObject> catalog, string schema, string name)
        {
            if (catalog == null) return null;
            foreach (var o in catalog)
                if (string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(o.Schema, schema, StringComparison.OrdinalIgnoreCase)) return o;
            return null;
        }

        private static CatalogObject FindCatalogByName(List<CatalogObject> catalog, string name)
        {
            if (catalog == null) return null;
            CatalogObject hit = null;
            foreach (var o in catalog)
            {
                if (!string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (hit == null) hit = o;
                if (o.Kind == "table" || o.Kind == "view") return o;
            }
            return hit;
        }

        private static List<string> ColumnsOf(ScopeTable t, string db,
            Func<string, string, string, List<string>> columnsProvider)
        {
            if (t.ColumnsKnown || t.Kind == "derived" || t.Kind == "cte" || t.Kind == "values") return t.Columns;
            return SafeColumns(columnsProvider, db, t.Schema, t.Name);
        }

        private static List<string> SafeColumns(Func<string, string, string, List<string>> f, string db, string schema, string table)
        {
            if (f == null) return null;
            try { return f(db, schema, table); } catch { return null; }
        }

        private static List<SqlColumnMeta> SafeMetas(Func<string, string, string, List<SqlColumnMeta>> f,
            string db, ScopeTable t)
        {
            if (f == null || t == null) return null;
            try { return f(db, t.Schema, t.Name); } catch { return null; }
        }

        private static List<SqlParameterMeta> SafeParameters(Func<string, string, string, List<SqlParameterMeta>> f,
            string db, string schema, string name)
        {
            if (f == null) return null;
            try { return f(db, schema, name); } catch { return null; }
        }

        private static bool Matches(SqlForeignKeyMeta f, CatalogObject o)
        {
            return (string.Equals(f.Schema, o.Schema, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(f.Table, o.Name, StringComparison.OrdinalIgnoreCase))
                || (string.Equals(f.RefSchema, o.Schema, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(f.RefTable, o.Name, StringComparison.OrdinalIgnoreCase));
        }
    }
}

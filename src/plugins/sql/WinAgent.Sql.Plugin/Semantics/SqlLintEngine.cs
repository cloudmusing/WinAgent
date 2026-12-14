using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 静态检查引擎（F6，2026-11-07）：ScriptDom 解析 + 保守规则 SP001/SP003（默认档）与
    /// SP002/SP004（严格档）。纯逻辑无 UI；语法错误一律返回空（不刷噪音）。SP001 的修复文本
    /// 依赖目录缓存，由面板按下标调用 SqlExpandService 生成；其余修复编辑在分析期算好。
    /// </summary>
    public static class SqlLintEngine
    {
        public const string RuleSelectStar = "SP001";
        public const string RuleUnqualifiedColumn = "SP002";
        public const string RuleMissingWhere = "SP003";
        public const string RuleAmbiguousColumn = "SP004";

        public static List<SqlLintFinding> Analyze(string text, ScopeModel scope, bool strict,
            string db = null, Func<string, string, string, List<string>> columnsProvider = null)
        {
            var findings = new List<SqlLintFinding>();
            if (string.IsNullOrEmpty(text)) return findings;
            TSqlFragment frag;
            if (!TryParse(text, out frag)) return findings;   // 语法错误=不检查（方案 F6）

            var collector = new Collector();
            try { frag.Accept(collector); } catch { return findings; }

            foreach (var star in collector.Stars)
            {
                int len = Math.Max(1, star.FragmentLength);
                findings.Add(new SqlLintFinding
                {
                    RuleId = RuleSelectStar,
                    Severity = SqlLintSeverity.Info,
                    Message = "SELECT * 会返回全部列：建议显式列出所需列",
                    Start = Clamp(star.StartOffset, text.Length),
                    Length = Math.Min(len, Math.Max(0, text.Length - star.StartOffset)),
                    HasFix = true,
                    FixTitle = "展开列清单",
                });
            }

            foreach (var stmt in collector.Statements)
            {
                bool ok = false;
                string verb = null;
                var upd = stmt as UpdateStatement;
                if (upd != null)
                {
                    ok = upd.UpdateSpecification != null && upd.UpdateSpecification.WhereClause == null;
                    verb = "UPDATE";
                }
                else
                {
                    var del = stmt as DeleteStatement;
                    if (del != null)
                    {
                        ok = del.DeleteSpecification != null && del.DeleteSpecification.WhereClause == null;
                        verb = "DELETE";
                    }
                }
                if (!ok) continue;
                int start, len;
                TargetRange(stmt, out start, out len);
                int insertAt = InsertWherePosition(text, stmt);
                findings.Add(new SqlLintFinding
                {
                    RuleId = RuleMissingWhere,
                    Severity = SqlLintSeverity.Warning,
                    Message = verb + " 语句缺少 WHERE，将影响整表",
                    Start = Clamp(start, text.Length),
                    Length = Math.Min(len, Math.Max(0, text.Length - start)),
                    HasFix = true,
                    FixTitle = "插入 WHERE",
                    FixEdits = new List<SqlTextEdit> { new SqlTextEdit(insertAt, 0, "\nWHERE ") },
                });
            }

            if (strict) AnalyzeColumns(text, scope, db, columnsProvider, collector.ColRefs, collector.Selects, findings);

            findings.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start)
                : string.CompareOrdinal(a.RuleId, b.RuleId));
            return findings;
        }

        /// <summary>严格档：SELECT 内的未限定列——唯一归属=SP002（加别名），多表都存在=SP004。</summary>
        private static void AnalyzeColumns(string text, ScopeModel scope, string db,
            Func<string, string, string, List<string>> columnsProvider,
            List<ColumnReferenceExpression> colRefs, List<SelectStatement> selects,
            List<SqlLintFinding> findings)
        {
            if (scope == null || colRefs.Count == 0) return;
            var tables = new List<ScopeTable>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in scope.Tables)
            {
                if (t == null || SqlCompletionEngine.IsShadowedCteDef(scope, t)) continue;
                var key = (t.Schema ?? "") + "\u0001" + (t.Name ?? "") + "\u0001" + (t.Alias ?? "");
                if (seen.Add(key)) tables.Add(t);
            }
            if (tables.Count < 2) return;   // 单表不需要限定

            foreach (var cr in colRefs)
            {
                if (cr.ColumnType != ColumnType.Regular) continue;
                if (!InsideSelect(cr, selects)) continue;
                var ids = cr.MultiPartIdentifier != null ? cr.MultiPartIdentifier.Identifiers : null;
                if (ids == null || ids.Count != 1 || string.IsNullOrEmpty(ids[0].Value)) continue;
                string name = ids[0].Value;

                var matches = new List<ScopeTable>();
                bool unknown = false;
                foreach (var t in tables)
                {
                    var cols = ColumnsOf(t, db, columnsProvider);
                    if (cols == null) { unknown = true; continue; }
                    if (cols.Any(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)))
                        matches.Add(t);
                }
                if (matches.Count >= 2)
                {
                    findings.Add(new SqlLintFinding
                    {
                        RuleId = RuleAmbiguousColumn,
                        Severity = SqlLintSeverity.Warning,
                        Message = "列 " + name + " 在多个表中存在，请加表别名限定",
                        Start = Clamp(cr.StartOffset, text.Length),
                        Length = Math.Max(1, cr.FragmentLength),
                    });
                }
                else if (matches.Count == 1 && !unknown)
                {
                    var t = matches[0];
                    string prefix = (string.IsNullOrEmpty(t.Alias) ? t.Name : t.Alias) + ".";
                    findings.Add(new SqlLintFinding
                    {
                        RuleId = RuleUnqualifiedColumn,
                        Severity = SqlLintSeverity.Warning,
                        Message = "列 " + name + " 未加表别名限定",
                        Start = Clamp(cr.StartOffset, text.Length),
                        Length = Math.Max(1, cr.FragmentLength),
                        HasFix = true,
                        FixTitle = "加限定 " + prefix,
                        FixEdits = new List<SqlTextEdit>
                        {
                            new SqlTextEdit(Clamp(cr.StartOffset, text.Length), 0, prefix),
                        },
                    });
                }
            }
        }

        private static bool InsideSelect(TSqlFragment node, List<SelectStatement> selects)
        {
            int at = node.StartOffset;
            foreach (var s in selects)
                if (at >= s.StartOffset && at + node.FragmentLength <= s.StartOffset + s.FragmentLength)
                    return true;
            return false;
        }

        private static List<string> ColumnsOf(ScopeTable t, string db,
            Func<string, string, string, List<string>> columnsProvider)
        {
            if (t.ColumnsKnown && t.Columns != null) return t.Columns;
            if (columnsProvider == null) return null;
            try { return columnsProvider(string.IsNullOrEmpty(t.Db) ? db : t.Db, t.Schema, t.Name); }
            catch { return null; }
        }

        private static void TargetRange(TSqlStatement stmt, out int start, out int len)
        {
            TSqlFragment target = null;
            var upd = stmt as UpdateStatement;
            if (upd != null && upd.UpdateSpecification != null)
                target = upd.UpdateSpecification.Target as TSqlFragment;
            var del = stmt as DeleteStatement;
            if (del != null && del.DeleteSpecification != null)
                target = del.DeleteSpecification.Target as TSqlFragment;
            if (target != null)
            {
                start = target.StartOffset;
                len = Math.Max(1, target.FragmentLength);
                return;
            }
            start = stmt.StartOffset;
            len = Math.Max(1, Math.Min(stmt.FragmentLength, 40));
        }

        /// <summary>WHERE 插入点：语句末尾、跳过空白与尾分号（`UPDATE t SET c=1;` → 分号前）。</summary>
        private static int InsertWherePosition(string text, TSqlStatement stmt)
        {
            int end = Math.Min(text.Length, stmt.StartOffset + stmt.FragmentLength);
            int p = end;
            while (p > stmt.StartOffset && char.IsWhiteSpace(text[p - 1])) p--;
            if (p > stmt.StartOffset && text[p - 1] == ';') p--;
            while (p > stmt.StartOffset && char.IsWhiteSpace(text[p - 1])) p--;
            return p;
        }

        private static int Clamp(int v, int len)
        {
            return v < 0 ? 0 : (v > len ? len : v);
        }

        private static bool TryParse(string text, out TSqlFragment frag)
        {
            frag = null;
            try
            {
                IList<ParseError> errors;
                frag = new TSql160Parser(true).Parse(new StringReader(text), out errors);
                if (frag == null || (errors != null && errors.Count > 0)) { frag = null; return false; }
                return true;
            }
            catch { frag = null; return false; }
        }

        private sealed class Collector : TSqlFragmentVisitor
        {
            public readonly List<SelectStarExpression> Stars = new List<SelectStarExpression>();
            public readonly List<TSqlStatement> Statements = new List<TSqlStatement>();
            public readonly List<ColumnReferenceExpression> ColRefs = new List<ColumnReferenceExpression>();
            public readonly List<SelectStatement> Selects = new List<SelectStatement>();

            public override void ExplicitVisit(SelectStarExpression node)
            {
                Stars.Add(node);
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(UpdateStatement node)
            {
                Statements.Add(node);
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(DeleteStatement node)
            {
                Statements.Add(node);
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(ColumnReferenceExpression node)
            {
                ColRefs.Add(node);
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(SelectStatement node)
            {
                Selects.Add(node);
                base.ExplicitVisit(node);
            }
        }
    }
}

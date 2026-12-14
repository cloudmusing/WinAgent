using System;
using System.Collections.Generic;
using System.Linq;

namespace WinAgent.Sql.Plugin
{
    /// <summary>外键连接条件建议（引擎排序管道前的中间模型）。</summary>
    public sealed class JoinSuggestion
    {
        public string Title;
        public string InsertText;
        public string Subtitle;
        public string Tooltip;
        public bool KeyFirst;
    }

    /// <summary>
    /// FK 驱动 JOIN 补全（2026-11-07 F1，纯函数）：在 ON 条件位按作用域表对匹配整库外键，
    /// 生成「子列 = 父列」（复合键按 Pairs 顺序 AND 连接）。方向规则＝显示左表在前：
    /// 左表是子表出 left.child = right.parent，否则出 left.parent = right.child。
    /// 与同名列候选的去重由调用方按规范化条件文本完成（FK 版恒置顶）。
    /// </summary>
    public static class SqlJoinPlanner
    {
        /// <summary>构建 FK 连接条件。fixedLeft 非空=成员位形态（on a./on a.Em）：该表固定为
        /// 显示左表、插入文本省掉已打出的左限定词；对侧=刚 JOIN 表（限定词即刚 JOIN 表时=其余各表）。
        /// 无 FK/未就绪/两端不在作用域 → 空清单（完全回退同名列现状）。</summary>
        public static List<JoinSuggestion> BuildOnConditions(
            SqlCompletionEngine.Context ctx, ScopeModel scope, string db,
            Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas,
            IReadOnlyList<SqlForeignKeyMeta> foreignKeys,
            Func<string, string, string> resolveSchema = null,
            ScopeTable fixedLeft = null)
        {
            var list = new List<JoinSuggestion>();
            if (ctx == null || scope == null || foreignKeys == null || foreignKeys.Count == 0) return list;
            var right = SqlCompletionEngine.JustJoinedTable(ctx, scope);
            if (right == null) return list;

            if (fixedLeft != null)
            {
                if (ReferenceEquals(fixedLeft, right))
                {
                    foreach (var t in scope.Tables)
                    {
                        if (ReferenceEquals(t, fixedLeft)) continue;
                        if (SqlCompletionEngine.IsShadowedCteDef(scope, t)) continue;
                        Emit(list, ctx, fixedLeft, t, db, columnsProvider, catalogHit, columnMetas,
                            foreignKeys, resolveSchema, leftAlreadyTyped: true);
                    }
                }
                else
                    Emit(list, ctx, fixedLeft, right, db, columnsProvider, catalogHit, columnMetas,
                        foreignKeys, resolveSchema, leftAlreadyTyped: true);
                return list;
            }

            foreach (var t in scope.Tables)
            {
                if (ReferenceEquals(t, right)) continue;
                if (SqlCompletionEngine.IsShadowedCteDef(scope, t)) continue;
                Emit(list, ctx, t, right, db, columnsProvider, catalogHit, columnMetas,
                    foreignKeys, resolveSchema, leftAlreadyTyped: false);
            }
            return list;
        }

        private static void Emit(List<JoinSuggestion> list, SqlCompletionEngine.Context ctx,
            ScopeTable left, ScopeTable right, string db,
            Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas,
            IReadOnlyList<SqlForeignKeyMeta> foreignKeys, Func<string, string, string> resolveSchema,
            bool leftAlreadyTyped)
        {
            if (left == null || right == null || ReferenceEquals(left, right)) return;
            if (!string.IsNullOrEmpty(left.Db) || !string.IsNullOrEmpty(right.Db)) return;   // 不做跨库 FK
            bool leftIsChild, rightIsChild;
            foreach (var fk in foreignKeys)
            {
                if (fk == null || fk.Disabled || fk.Pairs == null || fk.Pairs.Count == 0) continue;
                leftIsChild = MatchesTable(left, fk.Schema, fk.Table, db, resolveSchema);
                rightIsChild = MatchesTable(right, fk.Schema, fk.Table, db, resolveSchema);
                bool leftIsParent = MatchesTable(left, fk.RefSchema, fk.RefTable, db, resolveSchema);
                bool rightIsParent = MatchesTable(right, fk.RefSchema, fk.RefTable, db, resolveSchema);
                bool childFirst;
                if (leftIsChild && rightIsParent) childFirst = true;        // 左子右父
                else if (leftIsParent && rightIsChild) childFirst = false;  // 左父右子（取反）
                else continue;

                string lName = SqlCompletionEngine.DisplayName(left);
                string rName = SqlCompletionEngine.DisplayName(right);
                var lMetas = SqlCompletionEngine.MetasFor(columnMetas, db, left);
                var rMetas = SqlCompletionEngine.MetasFor(columnMetas, db, right);
                var conds = new List<string>();
                var inserts = new List<string>();
                var tips = new List<string>();
                foreach (var p in fk.Pairs)
                {
                    string lc = childFirst ? p.Column : p.RefColumn;
                    string rc = childFirst ? p.RefColumn : p.Column;
                    if (string.IsNullOrEmpty(lc) || string.IsNullOrEmpty(rc)) continue;
                    conds.Add(lName + "." + lc + " = " + rName + "." + rc);
                    // 成员位：首段省已打出的左限定词（替换区间在点后），后续段仍带全限定
                    inserts.Add(inserts.Count == 0 && leftAlreadyTyped
                        ? lc + " = " + rName + "." + rc
                        : lName + "." + lc + " = " + rName + "." + rc);
                    tips.Add(SqlCompletionEngine.JoinCondTooltip(lName, lc,
                        SqlCompletionEngine.MetaByName(lMetas, lc), rName, rc,
                        SqlCompletionEngine.MetaByName(rMetas, rc)));
                }
                if (conds.Count == 0) continue;
                string title = string.Join(" AND ", conds);
                if (!SqlCompletionEngine.Match(title, ctx.Prefix)) continue;
                var tip = string.Join("\n", tips) + "\n外键 : " + fk.Name;
                if (!string.IsNullOrEmpty(fk.OnDelete) && !string.Equals(fk.OnDelete, "NO_ACTION", StringComparison.OrdinalIgnoreCase))
                    tip += "\nON DELETE " + fk.OnDelete;
                if (!string.IsNullOrEmpty(fk.OnUpdate) && !string.Equals(fk.OnUpdate, "NO_ACTION", StringComparison.OrdinalIgnoreCase))
                    tip += "\nON UPDATE " + fk.OnUpdate;
                list.Add(new JoinSuggestion
                {
                    Title = title,
                    Subtitle = "外键 · " + fk.Name,
                    InsertText = string.Join(" AND ", inserts),
                    Tooltip = tip,
                    KeyFirst = true,
                });
            }
        }

        /// <summary>作用域表与 FK 端点匹配（名字必等；schema 空时经 resolveSchema 反查，查不到
        /// 按名匹配——降级口径同 plan）。</summary>
        private static bool MatchesTable(ScopeTable t, string schema, string table, string db,
            Func<string, string, string> resolveSchema)
        {
            if (t == null || string.IsNullOrEmpty(t.Name) || string.IsNullOrEmpty(table)) return false;
            if (!string.Equals(t.Name, table, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(t.Schema)) return string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase);
            string resolved = null;
            if (resolveSchema != null)
            {
                try { resolved = resolveSchema(db, t.Name); } catch { resolved = null; }
            }
            return string.IsNullOrEmpty(resolved) || string.Equals(resolved, schema, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>条件文本规范化（去空白/小写——FK 与同名列去重判据）。</summary>
        public static string Normalize(string condition)
        {
            if (string.IsNullOrEmpty(condition)) return "";
            var sb = new System.Text.StringBuilder(condition.Length);
            foreach (var c in condition)
                if (!char.IsWhiteSpace(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }
    }
}

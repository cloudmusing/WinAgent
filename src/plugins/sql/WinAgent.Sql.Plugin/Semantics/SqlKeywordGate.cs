using System;
using System.Collections.Generic;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 子句位置关键字门（2026-10-24 用户需求：`FROM TPS_Employee a w` 只该出 WHERE 不该出 WHEN——
    /// 关键字按 T-SQL 语法位置过滤）。SSMS/SQL Prompt 同款折中：不建完整文法自动机（ScriptDom 不
    /// 暴露增量解析状态），倒扫 token 流（同括号深度——子查询天然隔离）找最近的子句锚词定位置。
    /// AllowedAt 返回 null=不过滤（保守兜底，任何识别不了的位置绝不比无门更差）。
    /// </summary>
    public static class SqlKeywordGate
    {
        /// <summary>语句起点（空文本/分号后）。</summary>
        public static readonly HashSet<string> Statement = New(
            "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "WITH", "DECLARE", "EXEC", "EXECUTE",
            "CREATE", "ALTER", "DROP", "TRUNCATE", "SET", "USE", "GO", "IF", "ELSE", "WHILE",
            "BEGIN", "PRINT", "RETURN", "WAITFOR", "THROW", "GOTO", "BREAK", "CONTINUE");

        /// <summary>FROM/JOIN 表源刚结束（FROM t [AS] a / JOIN t b）——连接子句位（含表提示 WITH）。</summary>
        public static readonly HashSet<string> AfterTableSource = New(
            "WHERE", "GROUP", "ORDER", "HAVING", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS",
            "OUTER", "UNION", "ALL", "EXCEPT", "INTERSECT", "OPTION", "ON", "APPLY", "PIVOT", "UNPIVOT",
            "AS", "WITH");

        /// <summary>表源已带 WITH( 提示——第二个 WITH( 不合法（多提示写同一括号内），去掉 WITH。</summary>
        public static readonly HashSet<string> AfterTableSourceNoWith = Except(AfterTableSource, "WITH");

        /// <summary>谓词/表达式区（WHERE/ON/HAVING/AND/OR/NOT 之后）。</summary>
        public static readonly HashSet<string> PredicateExpr = Union(New(
            "AND", "OR", "NOT", "IN", "LIKE", "BETWEEN", "IS", "NULL", "EXISTS", "CASE"),
            TSqlKeywords.Functions);

        /// <summary>ON 谓词区（2026-10-24 用户实录：多 JOIN 的 ON 谓词完成后敲 w 要 WHERE）：
        /// 谓词词 ∪ 连接子句——JOIN 链可续、WHERE/GROUP 等可起（不含 WITH/ON/APPLY——
        /// 那些只在表源紧跟位合法）。</summary>
        public static readonly HashSet<string> AfterOnExpr = Union(PredicateExpr, New(
            "WHERE", "GROUP", "ORDER", "HAVING", "JOIN", "INNER", "LEFT", "RIGHT", "FULL",
            "CROSS", "OUTER", "UNION", "ALL", "EXCEPT", "INTERSECT", "OPTION"));

        /// <summary>WHERE/HAVING 谓词区：谓词词 ∪ 尾部子句（GROUP/ORDER/HAVING/UNION/OPTION——
        /// 无 JOIN 家族/WHERE：JOIN 只在表源后合法，WHERE 不可重述）。</summary>
        public static readonly HashSet<string> AfterWhereExpr = Union(PredicateExpr, New(
            "GROUP", "ORDER", "HAVING", "UNION", "ALL", "EXCEPT", "INTERSECT", "OPTION"));

        /// <summary>SELECT 列表区。</summary>
        public static readonly HashSet<string> SelectExpr = Union(New(
            "FROM", "TOP", "DISTINCT", "AS", "CASE", "NOT", "NULL"),
            TSqlKeywords.Functions);

        /// <summary>CASE 分支区（CASE/WHEN/THEN/ELSE 之后）。</summary>
        public static readonly HashSet<string> CaseExpr = Union(New(
            "WHEN", "THEN", "ELSE", "END", "AND", "OR", "NOT", "IS", "NULL", "IN", "LIKE", "BETWEEN"),
            TSqlKeywords.Functions);

        /// <summary>CASE 之后首个分支。</summary>
        public static readonly HashSet<string> CaseStart = Union(New("WHEN"), TSqlKeywords.Functions);

        /// <summary>GROUP/ORDER 之后（该出 BY）。</summary>
        public static readonly HashSet<string> AfterGroupOrder = New("BY");

        /// <summary>pos（WITH 词起点）是否处于 FROM/JOIN 表源刚结束的位置——表提示 WITH 判定用
        ///（与语句起点的 CTE WITH 区分：后者返回 Statement 不相等）。</summary>
        public static bool IsAfterTableSourceAt(string text, int wordStart)
        {
            return AllowedAt(text, wordStart) == AfterTableSource;
        }

        private static HashSet<string> New(params string[] words)
        {
            return new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);
        }

        private static HashSet<string> Union(HashSet<string> a, HashSet<string> b)
        {
            var s = new HashSet<string>(a, StringComparer.OrdinalIgnoreCase);
            s.UnionWith(b);
            return s;
        }

        private static HashSet<string> Except(HashSet<string> a, params string[] drop)
        {
            var s = new HashSet<string>(a, StringComparer.OrdinalIgnoreCase);
            foreach (var d in drop) s.Remove(d);
            return s;
        }

        /// <summary>词根（起点 wordStart）处的关键字白名单；null=不过滤。</summary>
        public static HashSet<string> AllowedAt(string text, int wordStart)
        {
            if (string.IsNullOrEmpty(text) || wordStart <= 0) return Statement;
            // 空行=语句边界（2026-10-24 用户实录：上一条写完空行后敲 se 想要 SELECT——无分号的
            // 编辑习惯里空行是天然语句分隔；上一条语句的 WHERE 等锚词不得跨空行泄漏进新语句）
            if (BlankLineBefore(text, Math.Min(wordStart, text.Length))) return Statement;
            var toks = SqlReadOnlyGate.Tokenize(text.Substring(0, Math.Min(wordStart, text.Length)));
            if (toks.Count == 0) return Statement;
            int last = toks.Count - 1;
            if (toks[last].U == ";") return Statement;   // 分号=语句边界
            // 光标深度按文本扫描（2026-10-24 用户实录：`WITH(NOLOCK)` 后光标在深度 0，
            // 最后 token NOLOCK 却在深度 1——拿 token 深度当光标深度会扫不到 FROM 锚词→门失效）
            int depth = DepthAt(text, Math.Min(wordStart, text.Length));
            for (int i = last; i >= 0; i--)
            {
                var t = toks[i];
                // 分号=语句边界（深度 0 固定、跨深度生效——2026-10-24 用户实录：双 CTE 分号后第二条
                // 体内 sel，光标在 CTE 括号深度 1，若按深度过滤会跳过分号撞回上一条的 WHERE 锚词）
                if (t.U == ";") return Statement;
                if (t.Depth != depth) continue;
                switch (t.U)
                {
                    case "GO":
                        return Statement;   // 批次分隔符=语句边界
                    case "FROM": case "JOIN": case "INNER": case "LEFT": case "RIGHT":
                    case "FULL": case "CROSS": case "OUTER": case "APPLY":
                        return ClassifyFromRegion(toks, i, depth);
                    case "ON":
                        return AfterOnExpr;   // ON 谓词完成后可续 JOIN/WHERE/GROUP…（JOIN 链）
                    case "WHERE": case "HAVING":
                        return AfterWhereExpr;
                    case "AND": case "OR": case "NOT":
                        return ConnectiveOwner(toks, i, depth);   // 归属最近的子句锚：ON 区可续 JOIN，WHERE 区只续尾部子句
                    case "WHEN": case "THEN": case "ELSE":
                        return CaseExpr;
                    case "CASE":
                        return CaseStart;
                    case "SELECT":
                        return SelectExpr;
                    case "GROUP": case "ORDER":
                        return AfterGroupOrder;
                    default:   // 标识符（列名/表名/别名/函数名/WITH）——继续向前找锚词
                        continue;
                }
            }
            return null;   // 没找到锚词（UPDATE t …等未覆盖形态）——不过滤兜底
        }

        /// <summary>词根前、上一段内容与词根之间是否隔空行（两个换行夹空白）。
        /// 词根紧贴上一行内容（单换行续行）不算——语句内换行续写是常态。</summary>
        private static bool BlankLineBefore(string text, int pos)
        {
            int i = pos - 1;
            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            int newlines = 0;
            for (int j = i + 1; j < pos; j++)
                if (text[j] == '\n') newlines++;
            return newlines >= 2;
        }

        /// <summary>pos 处的括号深度（跳过串/注释/括号名——与 UnmatchedParenDepth 同口径的
        /// 前缀深度）。光标深度 ≠ 最后 token 深度：tokenize 丢括号本身，闭括号后的光标
        /// 拿到的最后 token 还在旧深度里。</summary>
        private static int DepthAt(string text, int pos)
        {
            int depth = 0, i = 0, n = Math.Min(pos, text.Length);
            while (i < n)
            {
                char c = text[i];
                if (c == '-' && i + 1 < n && text[i + 1] == '-') { while (i < n && text[i] != '\n') i++; }
                else if (c == '/' && i + 1 < n && text[i + 1] == '*')
                {
                    i += 2; int cd = 1;
                    while (i < n && cd > 0)
                    {
                        if (text[i] == '/' && i + 1 < n && text[i + 1] == '*') { cd++; i += 2; }
                        else if (text[i] == '*' && i + 1 < n && text[i + 1] == '/') { cd--; i += 2; }
                        else i++;
                    }
                }
                else if (c == '\'') { i++; while (i < n) { if (text[i] == '\'') { if (i + 1 < n && text[i + 1] == '\'') i += 2; else { i++; break; } } else i++; } }
                else if (c == '[') { i++; while (i < n) { if (text[i] == ']') { if (i + 1 < n && text[i + 1] == ']') i += 2; else { i++; break; } } else i++; } }
                else if (c == '(') { depth++; i++; }
                else if (c == ')') { if (depth > 0) depth--; i++; }
                else i++;
            }
            return depth;
        }

        /// <summary>FROM/JOIN 区细判：锚词后同深度连续标识符 1~3 个（表[.架构][ 别名]）= 表源完整
        /// → 连接子句位；0 个=对象位（objectAfterFrom 模式另有处理）；>3=逗号多表等（tokenize 丢
        /// 逗号）识别不了 → 不过滤。表源已带 WITH( 提示 → 去 WITH（第二个 WITH( 不合法）。</summary>
        private static HashSet<string> ClassifyFromRegion(List<SqlReadOnlyGate.Tok> toks, int anchorIdx, int depth)
        {
            int ids = 0;
            bool hasHint = false;
            for (int j = anchorIdx + 1; j < toks.Count; j++)
            {
                var t = toks[j];
                if (t.Depth != depth) continue;   // 函数实参/子查询内容/提示括号内容跳过
                if (t.U == "AS") continue;
                if (IsClauseStarter(t.U)) return null;   // 已进入别的子句（倒扫防御式，通常轮不到）
                if (t.U == "WITH" && j + 1 < toks.Count && toks[j + 1].Depth > depth) hasHint = true;   // WITH( 提示已存在
                ids++;
            }
            if (ids < 1 || ids > 3) return null;
            return hasHint ? AfterTableSourceNoWith : AfterTableSource;
        }

        /// <summary>AND/OR/NOT 的归属：向前找最近的子句锚（跳过标识符与并列连接词）——
        /// ON 区 → AfterOnExpr（JOIN 链可续）；WHERE/HAVING 区 → AfterWhereExpr；兜底谓词集。</summary>
        private static HashSet<string> ConnectiveOwner(List<SqlReadOnlyGate.Tok> toks, int fromIdx, int depth)
        {
            for (int k = fromIdx - 1; k >= 0; k--)
            {
                var t = toks[k];
                if (t.Depth != depth) continue;
                switch (t.U)
                {
                    case "ON":
                        return AfterOnExpr;
                    case "WHERE": case "HAVING":
                        return AfterWhereExpr;
                    case "AND": case "OR": case "NOT":
                        continue;   // 并列连接词——继续向前找子句锚
                    case "WHEN": case "THEN": case "ELSE": case "CASE":
                        return CaseExpr;   // CASE 分支里的 AND——分支集
                    default:
                        continue;   // 标识符（列名等）——继续
                }
            }
            return PredicateExpr;
        }

        private static bool IsClauseStarter(string u)
        {
            switch (u)
            {
                case "WHERE": case "GROUP": case "ORDER": case "HAVING": case "SELECT":
                case "UNION": case "EXCEPT": case "INTERSECT": case "OPTION":
                case "JOIN": case "INNER": case "LEFT": case "RIGHT": case "FULL":
                case "CROSS": case "OUTER": case "APPLY": case "ON": case "PIVOT": case "UNPIVOT":
                    return true;
                default:
                    return false;
            }
        }
    }
}

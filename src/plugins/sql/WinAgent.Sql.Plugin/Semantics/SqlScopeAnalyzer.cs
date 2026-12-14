using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace WinAgent.Sql.Plugin
{
    /// <summary>作用域里的一个行源（表/视图/TVF/派生表/CTE/VALUES）。列清单可能未知（ColumnsKnown=false）。</summary>
    public sealed class ScopeTable
    {
        /// <summary>别名（无别名=表名本身，供"裸表名"成员位）。</summary>
        public string Alias;
        public string Schema;
        /// <summary>三段名（db.schema.table）的库名段（2026-10-26：跨库表列元数据按此库取——
        /// 二段/一段名=null=当前库）。Tok 降级路径不辨点号，恒 null。</summary>
        public string Db;
        public string Name;
        /// <summary>table|view|tvf|derived|cte|values|synonym</summary>
        public string Kind;
        /// <summary>输出列（派生表/CTE/VALUES 的内层列名；表/视图列由目录缓存按需补——分析器不查库）。</summary>
        public List<string> Columns = new List<string>();
        public bool ColumnsKnown;
    }

    /// <summary>光标处语句的作用域模型（内→外作用域链展平，别名优先级内层高）。</summary>
    public sealed class ScopeModel
    {
        public List<ScopeTable> Tables = new List<ScopeTable>();
        /// <summary>ast（ScriptDom 修复阶梯成功）| tok（降级轻解析）| none</summary>
        public string Source = "none";
        /// <summary>修复阶梯级（-1=raw 即成功；诊断/测试用）。</summary>
        public int RepairIndex = -1;
        /// <summary>解析错误数（0=完整合法批次；-1=未知。候选竞争择优用）。</summary>
        public int Errors = -1;
        /// <summary>光标是否被作用域帧包含（候选竞争择优用）。</summary>
        public bool CaretInFrame;
    }

    /// <summary>
    /// L1 语义分析器（C1，实施方案 §1/§2 + §11.0/§11.3）：ScriptDom TSql160Parser + 修复阶梯 +
    /// 语句祖先栈作用域链 + Tok 轻解析降级。纯逻辑无 UI/无库——目录校验滤垃圾由引擎层做。
    /// 半截语句实证：尾点时刻 raw 解析 AST 全空 → 修复阶梯（补丁插在光标断点处；光标在句尾
    /// 即句尾追加，光标在句中修复断点本身——2026-10-24 用户实录 SELECT 列表先于 FROM 场景）。
    /// 注：包 161+/180 是 OSS 重构 AST（SelectScalarExpression/InlineDerivedTable/ExpressionName），
    /// API 形状已按 180.140.0 本机实证（tmp/scriptdom-probe）。
    /// </summary>
    public static class SqlScopeAnalyzer
    {
        /// <summary>分析 text 中光标处语句的作用域。线程安全；补全/AI 触发时调用并按文本缓存（不逐键）。</summary>
        public static ScopeModel Analyze(string text, int caret)
        {
            if (string.IsNullOrEmpty(text)) return new ScopeModel();
            if (caret < 0 || caret > text.Length) caret = text.Length;
            // 前缀/整文双通道 + 容错通道 + 候选竞争择优（2026-10-24 用户"不停找补"之问的根治；
            // 2026-10-25 路线 B 切换：MS SqlParser 容错 AST 作首候选——残缺点不整树丢弃，零修复
            // 直读光标帧；贫瘠/异常时 ScriptDom 修复阶梯/Tok 兜底经竞争接管，天然灰度）。
            // 不再"谁先拼出合法批次谁赢"——某条通道可能拼出语法合法但作用域贫瘠的批次
            //（用户实录：前缀修复 `WITH abc AS (SELECT a.x) SELECT 1` 零错误，但丢了光标
            //  后真实的 FROM/JOIN）。全部跑完按质量排序：零错误 > 光标在帧内 > 去重表数最多。
            // 整文天然含光标后上下文，同质量下整文胜。
            ScopeModel best = null;
            int bestScore = int.MinValue;
            var tol = SqlTolerantScope.TryAnalyze(text, caret);
            if (tol != null) { best = tol; bestScore = Score(tol); }
            void Consider(ScopeModel cand)
            {
                if (cand == null || cand.Tables.Count == 0) return;
                int s = Score(cand);
                if (best == null || s > bestScore) { best = cand; bestScore = s; }
            }
            // 词中光标守卫（2026-10-25 巡检实证）必须在**整文**视角判定：前缀通道拿到的 caret
            // 是前缀末尾（前缀视角=词尾），但整文里劈在词中间——插入补丁劈词（TP|S→TPxS）还能
            // 拼出零错误假批次压过容错真实模型。词中位整体让位容错通道。
            bool midWord = caret > 0 && caret < text.Length && IsWordChar(text[caret - 1]) && IsWordChar(text[caret]);
            if (!midWord)
            {
                if (caret > 0 && caret < text.Length)
                    Consider(TryAst(text.Substring(0, caret), caret));
                Consider(TryAst(text, caret));
            }
            if (best != null) return best;
            if (caret > 0 && caret < text.Length)
            {
                var ptok = FromTokFallback(text.Substring(0, caret), caret);
                if (ptok.Tables.Count > 0) { ptok.Source = "tok"; return ptok; }
            }
            var tok = FromTokFallback(text, caret);
            if (tok.Tables.Count > 0) { tok.Source = "tok"; return tok; }
            return new ScopeModel();
        }

        /// <summary>模型质量分：零错误 4 分（仅当光标帧有非 CTE 表——零错误但切掉真实 FROM 的
        /// 贫瘠前缀修复不配，2026-10-25 巡检实证：悬空 and 的 CTE 体内前缀拼 `x) SELECT 1`
        /// 合法批次压过容错真实表）> 光标在帧内 2 分 > 去重表数（富上下文胜）。</summary>
        private static int Score(ScopeModel m)
        {
            bool zeroErr = m.Errors == 0 && m.Tables.Any(t => t.Kind != "cte");
            return (zeroErr ? 4 : 0) + (m.CaretInFrame ? 2 : 0) + Math.Min(DistinctTables(m), 3);
        }

        // ── ScriptDom 路径（修复阶梯，§11.0 实证定型）──

        private static ScopeModel TryAst(string text, int caret)
        {
            // 词中光标守卫（2026-10-25 巡检实证）：光标劈在标识符内部（两侧皆词字符）时，
            // 断点插入任何补丁都会把词劈成畸形 token（TP|S → TxPS）还可能拼出零错误假批次；
            // 该形态让位容错通道/整文 raw。
            if (caret > 0 && caret < text.Length && IsWordChar(text[caret - 1]) && IsWordChar(text[caret]))
                return null;
            int depth = UnmatchedParenDepth(text);
            string close = depth > 0 ? new string(')', depth) : "";
            var repairs = new List<string> { "" };   // raw（占位，i=0 不追加）
            repairs.Add("x = 1");                     // 补全谓词（WHERE 尾点/CTE/派生表/嵌套 IN）
            repairs.Add("x");                         // 表达式位（ORDER BY/GROUP BY 尾点、半截标识符）
            if (depth > 0)
            {
                repairs.Add("x = 1" + close);         // 嵌套 IN（实证救回）
                repairs.Add("x = 1" + close + " SELECT 1");   // CTE/派生表体内谓词+闭合+后随语句
                                                              //（2026-10-24 用户实录：CTE 无后随语句
                                                              //  是硬错误，错误恢复会整树丢弃——必须补全）
                repairs.Add("x" + close);
                repairs.Add("x" + close + " SELECT 1");   // INSERT 列清单
            }
            var parser = new TSql160Parser(true);
            ScopeModel firstAny = null;
            ScopeModel bestInFrame = null;
            ScopeModel bestZero = null;
            int bestCount = -1;
            int bestZeroCount = -1;
            for (int i = 0; i < repairs.Count; i++)
            {
                // 补丁插在光标断点处（caret==len 退化为句尾追加=原 append-only 语义）。句中光标
                // 若仍追加到句尾，会把最后一个 token 粘坏（2026-10-24 用户实录：`select a.\nFROM
                // TPS_Employee a` + x → 别名 a 变 ax→成员位失配）——插入不移动光标前任何 offset，
                // 帧只按 Start/End 包含判定，插入点后的 End 平移不影响光标落帧。
                // 粘连防护（2026-10-25 巡检实证）：补丁以词字符开头且光标前也是词字符（词尾位，
                // 如别名后）→ 直接粘接会把别名劈成新 token（a+x=ax），补丁前置空格隔开。
                string ins = repairs[i];
                if (ins.Length > 0 && IsWordChar(ins[0]) && caret > 0 && caret <= text.Length && IsWordChar(text[caret - 1]))
                    ins = " " + ins;
                string candidate = text.Insert(caret, ins);
                IList<ParseError> errors;
                TSqlFragment frag;
                try { frag = parser.Parse(new StringReader(candidate), out errors); }
                catch { return null; }
                if (frag == null) continue;
                var visitor = new ScopeVisitor();
                try { frag.Accept(visitor); } catch { continue; }
                bool caretInFrame;
                var model = visitor.BuildScope(caret, out caretInFrame);
                if (model.Tables.Count > 0)
                {
                    // raw 解析可能丢弃残缺的尾语句只留前语句（帧不含光标）——
                    // 优先取"光标被帧包含"的候选，防前语句表冒充光标作用域。
                    if (caretInFrame)
                    {
                        model.RepairIndex = i;
                        model.CaretInFrame = true;
                        model.Errors = errors == null ? 0 : errors.Count;
                        // 零错误候选也可能作用域贫瘠（拼合法但丢了光标后 FROM——前缀通道的
                        // 天花板），不早收：跑完阶梯按 零错误>表数 择优（错误恢复吞半句时
                        // 后面的补丁能补回来）。
                        int cnt = DistinctTables(model);
                        bool zeroErr = errors == null || errors.Count == 0;
                        if (zeroErr && (bestZero == null || cnt > bestZeroCount)) { bestZero = model; bestZeroCount = cnt; }
                        else if (!zeroErr && cnt > bestCount) { bestCount = cnt; bestInFrame = model; }
                    }
                    else if (firstAny == null) { firstAny = model; firstAny.RepairIndex = i; }
                }
            }
            if (bestZero != null) { bestZero.Source = "ast"; return bestZero; }
            if (bestInFrame != null) { bestInFrame.Source = "ast"; return bestInFrame; }
            if (firstAny != null) { firstAny.Source = "ast"; return firstAny; }
            return null;
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';
        }

        /// <summary>作用域表去重计数（比表数取最优恢复模型用；错误恢复可能重复登记）。</summary>
        private static int DistinctTables(ScopeModel m)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in m.Tables)
                seen.Add((t.Alias ?? "") + "\u0001" + (t.Schema ?? "") + "\u0001" + (t.Name ?? ""));
            return seen.Count;
        }

        /// <summary>未配平括号深度（跳过字符串/块注释/括号名——与 Tok 同口径）。</summary>
        internal static int UnmatchedParenDepth(string sql)
        {
            int depth = 0, i = 0, n = sql == null ? 0 : sql.Length;
            while (i < n)
            {
                char c = sql[i];
                if (c == '-' && i + 1 < n && sql[i + 1] == '-') { while (i < n && sql[i] != '\n') i++; }
                else if (c == '/' && i + 1 < n && sql[i + 1] == '*')
                {
                    i += 2; int cd = 1;
                    while (i < n && cd > 0)
                    {
                        if (sql[i] == '/' && i + 1 < n && sql[i + 1] == '*') { cd++; i += 2; }
                        else if (sql[i] == '*' && i + 1 < n && sql[i + 1] == '/') { cd--; i += 2; }
                        else i++;
                    }
                }
                else if (c == '\'') { i++; while (i < n) { if (sql[i] == '\'') { if (i + 1 < n && sql[i + 1] == '\'') i += 2; else { i++; break; } } else i++; } }
                else if (c == '[') { i++; while (i < n) { if (sql[i] == ']') { if (i + 1 < n && sql[i + 1] == ']') i += 2; else { i++; break; } } else i++; } }
                else if (c == '(') { depth++; i++; }
                else if (c == ')') { if (depth > 0) depth--; i++; }
                else i++;
            }
            return depth;
        }

        /// <summary>AST visitor：QuerySpecification 为作用域帧（祖先栈），行源登记进"进入子查询前"的当前帧。</summary>
        private sealed class ScopeVisitor : TSqlFragmentVisitor
        {
            private sealed class Frame
            {
                public int Start, End;
                public Frame Parent;
                public List<ScopeTable> Tables = new List<ScopeTable>();
            }

            private readonly List<Frame> _frames = new List<Frame>();
            private readonly List<ScopeTable> _ctes = new List<ScopeTable>();
            private Frame _current;

            public override void ExplicitVisit(QuerySpecification node)
            {
                var f = new Frame { Start = node.StartOffset, End = node.StartOffset + node.FragmentLength, Parent = _current };
                _frames.Add(f);
                var prev = _current; _current = f;
                base.ExplicitVisit(node);
                _current = prev;
            }

            public override void ExplicitVisit(SelectStatement node)
            {
                base.ExplicitVisit(node);
                if (node.WithCtesAndXmlNamespaces != null)
                    foreach (var cte in node.WithCtesAndXmlNamespaces.CommonTableExpressions)
                        _ctes.Add(MakeCte(cte));
            }

            public override void Visit(NamedTableReference node)
            {
                // 无帧上下文也采集（INSERT 目标等语句顶层行源——孤儿表，无帧时兜底可见）
                if (_current != null) _current.Tables.Add(MakeNamed(node));
                else _orphans.Add(MakeNamed(node));
            }

            private readonly List<ScopeTable> _orphans = new List<ScopeTable>();

            public override void Visit(SchemaObjectFunctionTableReference node)
            {
                if (_current == null) return;
                var ids = node.SchemaObject != null ? node.SchemaObject.Identifiers : null;
                var name = ids != null && ids.Count > 0 ? ids[ids.Count - 1].Value : "?";
                _current.Tables.Add(new ScopeTable
                {
                    Db = ids != null && ids.Count >= 3 ? ids[ids.Count - 3].Value : null,
                    Schema = ids != null && ids.Count >= 2 ? ids[ids.Count - 2].Value : null,
                    Name = name,
                    Alias = node.Alias != null ? node.Alias.Value : name,
                    Kind = "tvf",
                });
            }

            public override void ExplicitVisit(QueryDerivedTable node)
            {
                if (_current != null)
                {
                    var cols = node.Columns != null ? node.Columns.Select(c => c.Value).ToList() : new List<string>();
                    bool known = cols.Count > 0;
                    if (!known) { cols = OutputColumns(node.QueryExpression as QuerySpecification); known = cols.Count > 0; }
                    _current.Tables.Add(new ScopeTable
                    {
                        Name = node.Alias != null ? node.Alias.Value : "?",
                        Alias = node.Alias != null ? node.Alias.Value : null,
                        Kind = "derived",
                        Columns = cols,
                        ColumnsKnown = known,
                    });
                }
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(InlineDerivedTable node)
            {
                if (_current != null)
                {
                    var cols = node.Columns != null ? node.Columns.Select(c => c.Value).ToList() : new List<string>();
                    _current.Tables.Add(new ScopeTable
                    {
                        Name = node.Alias != null ? node.Alias.Value : "?",
                        Alias = node.Alias != null ? node.Alias.Value : null,
                        Kind = "values",
                        Columns = cols,
                        ColumnsKnown = cols.Count > 0,
                    });
                }
                base.ExplicitVisit(node);
            }

            public ScopeModel BuildScope(int caret, out bool caretInFrame)
            {
                // 最深包含光标的帧（子查询优先）；都不包含 → 取 Start<=caret 的最后一帧（语句间取前一条）。
                Frame best = null;
                foreach (var f in _frames)
                    if (caret >= f.Start && caret <= f.End && (best == null || Depth(f) > Depth(best)))
                        best = f;
                caretInFrame = best != null && caret <= best.End;
                if (best == null)
                    foreach (var f in _frames)
                        if (f.Start <= caret && (best == null || f.Start > best.Start)) best = f;
                var model = new ScopeModel();
                if (best == null && _ctes.Count == 0 && _orphans.Count == 0) return model;
                for (var f = best; f != null; f = f.Parent) model.Tables.AddRange(f.Tables);
                model.Tables.AddRange(_ctes);   // CTE 批次级兜底可见（一期简化）
                if (best == null) model.Tables.AddRange(_orphans);   // 无帧语句（INSERT 等）的顶层行源
                return model;
            }

            private static int Depth(Frame f)
            {
                int d = 0; for (var x = f.Parent; x != null; x = x.Parent) d++;
                return d;
            }

            private static ScopeTable MakeNamed(NamedTableReference node)
            {
                var ids = node.SchemaObject.Identifiers;
                string db = null, schema = null, name;
                if (ids.Count >= 3) { db = ids[ids.Count - 3].Value; schema = ids[ids.Count - 2].Value; name = ids[ids.Count - 1].Value; }
                else if (ids.Count == 2) { schema = ids[0].Value; name = ids[1].Value; }
                else name = ids.Count == 1 ? ids[0].Value : "?";
                return new ScopeTable { Db = db, Schema = schema, Name = name, Alias = node.Alias != null ? node.Alias.Value : name, Kind = "table" };
            }

            private static ScopeTable MakeCte(CommonTableExpression cte)
            {
                var cols = cte.Columns != null ? cte.Columns.Select(c => c.Value).ToList() : new List<string>();
                bool known = cols.Count > 0;
                if (!known) { cols = OutputColumns(cte.QueryExpression as QuerySpecification); known = cols.Count > 0; }
                var name = cte.ExpressionName != null ? cte.ExpressionName.Value : "?";
                return new ScopeTable { Name = name, Alias = name, Kind = "cte", Columns = cols, ColumnsKnown = known };
            }

            /// <summary>SELECT 输出列名（`*` 展不开=未知；表达式取 ColumnReference 末段标识符）。</summary>
            private static List<string> OutputColumns(QuerySpecification q)
            {
                var cols = new List<string>();
                if (q == null || q.SelectElements == null) return cols;
                foreach (var el in q.SelectElements)
                {
                    var star = el as SelectStarExpression;
                    if (star != null) continue;
                    var scalar = el as SelectScalarExpression;
                    if (scalar == null) continue;
                    var col = scalar.Expression as ColumnReferenceExpression;
                    if (col != null && col.MultiPartIdentifier != null && col.MultiPartIdentifier.Identifiers.Count > 0)
                        cols.Add(col.MultiPartIdentifier.Identifiers[col.MultiPartIdentifier.Identifiers.Count - 1].Value);
                }
                return cols;
            }
        }

        // ── Tok 轻解析降级（FROM/JOIN 抓 表[.名] + 可选别名；函数行源靠引擎层目录校验滤掉）──

        /// <summary>WITH name [AS] (…) 的 CTE 行源扫描（Tok 丢点口径）。无 AS 手误形态
        /// ScriptDom/MS SqlParser 都不建 CTE 节点（实证 tmp/cteprobe）——token 扫描宽容采集。
        /// 防表提示误判：WITH 前一个 token 是标识词（表名/别名）= WITH(NOLOCK) 表提示，跳过。</summary>
        internal static List<ScopeTable> ScanCtes(string text)
        {
            var list = new List<ScopeTable>();
            var toks = SqlReadOnlyGate.Tokenize(text);
            for (int i = 0; i + 1 < toks.Count; i++)
            {
                if (toks[i].U != "WITH") continue;
                if (i > 0 && !IsClauseWord(toks[i - 1].U) && toks[i - 1].U != ";") continue;   // 前邻标识词=表提示
                string name = toks[i + 1].U;
                if (IsClauseWord(name) || name == "," || name == ";") continue;
                if (name == "NOLOCK" || name == "ROWLOCK" || name == "UPDLOCK" || name == "HOLDLOCK"
                    || name == "TABLOCK" || name == "TABLOCKX" || name == "XLOCK" || name == "READPAST") continue;
                list.Add(new ScopeTable { Name = name, Alias = name, Kind = "cte" });
                i += (i + 2 < toks.Count && toks[i + 2].U == "AS") ? 2 : 1;
            }
            return list;
        }

        private static ScopeModel FromTokFallback(string text, int caret)
        {
            var model = new ScopeModel();
            model.Tables.AddRange(ScanCtes(text));
            var toks = SqlReadOnlyGate.Tokenize(text);
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i].U != "FROM" && toks[i].U != "JOIN") continue;
                int j = i + 1;
                while (j < toks.Count && toks[j].U == ",") j++;
                if (j >= toks.Count) break;
                string schema = null, name = toks[j].U;
                if (j + 1 < toks.Count && !IsClauseWord(toks[j + 1].U) && toks[j + 1].U != ",")
                {
                    schema = toks[j].U; name = toks[j + 1].U; j += 2;   // 两连标识符 = schema.name（Tok 丢点）
                }
                else j++;
                string alias = name;
                if (j < toks.Count && toks[j].U == "AS" && j + 1 < toks.Count) { alias = toks[j + 1].U; }
                else if (j < toks.Count && !IsClauseWord(toks[j].U) && toks[j].U != "," && toks[j].U != ";") alias = toks[j].U;
                model.Tables.Add(new ScopeTable { Schema = schema, Name = name, Alias = alias, Kind = "table" });
            }
            return model;
        }

        private static bool IsClauseWord(string u)
        {
            switch (u)
            {
                case "WHERE": case "GROUP": case "ORDER": case "JOIN": case "INNER": case "LEFT":
                case "RIGHT": case "FULL": case "CROSS": case "ON": case "UNION": case "OPTION":
                case "SELECT": case "HAVING": case "AS": case "WITH": case "OUTER": case "APPLY":
                case "AND": case "OR": case "NOT": case "EXCEPT": case "INTERSECT": case "TOP":
                case "INSERT": case "UPDATE": case "DELETE": case "SET": case "VALUES":
                    return true;
                default: return false;
            }
        }
    }
}

using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// L1 语义分析器（C1）：半截语句 golden 组（防 ScriptDom 包升级静默漂移——审核 R3-P1）、
    /// 作用域链（子查询外层别名）、UNION 不串、VALUES/TVF 行源、GO 第二批、修复阶梯、Tok 降级。
    /// </summary>
    [TestFixture]
    public class SqlScopeAnalyzerTests
    {
        private static ScopeTable Find(ScopeModel m, string aliasOrName)
        {
            return m.Tables.FirstOrDefault(t =>
                string.Equals(t.Alias, aliasOrName, System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t.Name, aliasOrName, System.StringComparison.OrdinalIgnoreCase));
        }

        // ── golden 半截语句组（修复阶梯实证回归）──

        [Test]
        public void UserReplay_TpsEmployeeAlias_LowercaseMultiLine()
        {
            // 2026-10-24 用户实录：小写关键字/多行/无架构限定表名/无 AS 别名——a. 应解析到 TPS_Employee
            var sql = "select *\nfrom TPS_Employee a \nwhere a.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.AreEqual("ast", m.Source);
            var a = Find(m, "a");
            Assert.NotNull(a, "别名 a 应经修复阶梯解析");
            Assert.AreEqual("TPS_Employee", a.Name);
            Assert.Null(a.Schema, "无架构限定——列拉取侧由目录反查（ResolveSchema）");
        }

        [Test]
        public void UserReplay_MidTextJoinDot_TrailingClausesStillResolveAlias()
        {
            // 2026-10-23 用户实录：光标在文本中间（c. 后还有完整 WHERE）——句尾追补救不了中间断点，
            // 前缀解析接管：断点天然在前缀末尾，修复阶梯恢复设计初衷
            var sql = "select * from TPS_Employee a INNER JOIN TKQ_CardData b on b.EmpAutoID=a.EmpAutoID "
                    + "INNER JOIN TPS_Employee c  on c. WHERE a.EmpNo='00030' and b.YYMMDD='20261023'";
            int caret = sql.IndexOf("c. WHERE") + 2;   // c. 之后（句中光标）
            var m = SqlScopeAnalyzer.Analyze(sql, caret);
            Assert.AreEqual("ast", m.Source, "前缀修复应解析成功（不降级 Tok）");
            var c = Find(m, "c");
            Assert.NotNull(c, "句中光标 c. 应解析别名 c");
            Assert.AreEqual("TPS_Employee", c.Name);
            Assert.Null(c.Schema);
            Assert.NotNull(Find(m, "b"), "同句其它别名不丢");
            Assert.NotNull(Find(m, "a"));
        }

        [Test]
        public void Tolerant_Direct_SecondCte_ModelComplete()
        {
            var sql = ";WITH abc(empno) as (\n\tSELECT a.EmpNo\n\tFROM TPS_Employee a\n\tINNER JOIN TKQ_CardData b on b.EmpAutoID = a.EmpAutoID\n\tWHERE a.EmpNo='00030' and a.EmpName='李海泉' and\n)\nSELECT *\nFROM abc\n;\nWITH xyz(a,b,c) as (\nSELECT x.\nFROM TPS_Employee x";
            int caret = sql.LastIndexOf("x.") + 2;
            var m = SqlTolerantScope.TryAnalyze(sql, caret);
            Assert.NotNull(m, "容错通道应产出模型（caret=" + caret + " len=" + sql.Length + "）");
            CollectionAssert.AreEquivalent(new[] { "x=TPS_Employee", "abc=abc", "xyz=xyz" },
                m.Tables.Select(t => t.Alias + "=" + t.Name).ToArray(),
                "容错模型应含 x 与双 CTE，实际：" + string.Join(";", m.Tables.Select(t => t.Alias + "=" + t.Name)));
        }

        [Test]
        public void UserReplay_SecondCte_SelectListDot_DanglingAnd()
        {
            // 2026-10-25 用户实录：双 CTE（第一条 WHERE 尾悬空 and）+ 分号 + 第二条体内
            // SELECT 列表 x. 先于 FROM——x 应解析到 TPS_Employee
            var sql = ";WITH abc(empno) as (\n\tSELECT a.EmpNo\n\tFROM TPS_Employee a\n\tINNER JOIN TKQ_CardData b on b.EmpAutoID = a.EmpAutoID\n\tWHERE a.EmpNo='00030' and a.EmpName='李海泉' and\n)\nSELECT *\nFROM abc\n;\nWITH xyz(a,b,c) as (\nSELECT x.\nFROM TPS_Employee x";
            int caret = sql.LastIndexOf("x.") + 2;
            var m = SqlScopeAnalyzer.Analyze(sql, caret);
            var x = Find(m, "x");
            Assert.NotNull(x, "第二条 CTE 内 SELECT 列表 x. 应解析（Source=" + m.Source + " scope="
                + string.Join(";", m.Tables.Select(t => t.Alias + "=" + t.Name)) + "）");
            Assert.AreEqual("TPS_Employee", x.Name);
        }

        // ── 容错解析通道黄金矩阵（路线 B 切换，2026-10-25；矩阵与 sqlparser-trial Stage2 同源：
        //    历史用户实录 10 + 极限断法 2——容错 AST 与既有链经竞争择优共同达标）──

        [TestCase("replay1-where-trailing-dot", "select *\nfrom TPS_Employee a \nwhere a.", null, new[] { "a=TPS_Employee" })]
        [TestCase("replay2-midjoin-on-dot", "select * from TPS_Employee a INNER JOIN TKQ_CardData b on b.EmpAutoID=a.EmpAutoID INNER JOIN TPS_Employee c  on c. WHERE a.EmpNo='00030' and b.YYMMDD='20261023'", "on c.", new[] { "a=TPS_Employee", "b=TKQ_CardData", "c=TPS_Employee" })]
        [TestCase("replay3-selectlist-before-from", "select a.\nFROM TPS_Employee a", "select a.", new[] { "a=TPS_Employee" })]
        [TestCase("replay4-cte-body-where-dot", ";WITH xyz AS \n(\n\tselect *\n\tfrom TPS_Employee a\n\tWHERE a.\n)", "WHERE a.", new[] { "a=TPS_Employee" })]
        [TestCase("replay5-cte-selectlist-cjk", ";WITH abc as (\n\tSELECT a.\n\tFROM  TPS_Employee a\n\tINNER JOIN TKQ_CardData b on b.EmpAutoID=a.EmpAutoID\n\tWHERE a.EmpNo ='00030' AND a.EmpName ='李海泉'\n)\nSELECT *\nFROM abc ", "SELECT a.", new[] { "a=TPS_Employee", "b=TKQ_CardData" })]
        [TestCase("replay10-bare-column-where", "select *\nfrom TPS_Employee \nWHERE emp", null, new[] { "TPS_Employee=TPS_Employee|a=TPS_Employee" })]
        [TestCase("extreme12-subquery-in", "SELECT * FROM dbo.Big WHERE id IN (SELECT ref_id FROM dbo.Ref r WHERE r.", null, new[] { "r=Ref" })]
        public void TolerantMatrix_AliasScopeResolves(string name, string sql, string caretMarker, string[] expect)
        {
            int caret = caretMarker == null ? sql.Length : sql.IndexOf(caretMarker) + caretMarker.Length;
            var m = SqlScopeAnalyzer.Analyze(sql, caret);
            foreach (var exp in expect)
            {
                bool hit = exp.Split('|').Any(a =>
                {
                    var seg = a.Split('=');
                    return m.Tables.Any(t => string.Equals(t.Alias, seg[0], System.StringComparison.OrdinalIgnoreCase)
                        && string.Equals(t.Name, seg[1], System.StringComparison.OrdinalIgnoreCase));
                });
                Assert.IsTrue(hit, name + ": 期望 " + exp + "（scope=" + string.Join(";", m.Tables.Select(t => t.Alias + "=" + t.Name)) + "）");
            }
        }

        [Test]
        public void UserReplay_DoubleCte_Semicolon_SelStatementStart()
        {
            // 2026-10-24 用户实录：双 CTE 分号后第二条体内 sel——倒扫途中撞分号=语句边界，SELECT 应出且排第一
            var sql = ";WITH abc(empno) as (\n\tSELECT a.EmpNo\n\tFROM TPS_Employee a\n)\nSELECT *\nFROM abc\n;\nWITH xyz(a,b,c) as (\nsel";
            var gate = SqlKeywordGate.AllowedAt(sql, sql.Length - "sel".Length);
            Assert.IsTrue(gate.Contains("SELECT"), "语句边界后应出语句词");
            Assert.IsFalse(gate.Contains("WHEN"), "不得被上一条 CTE 的谓词区污染");
        }

        [Test]
        public void UserReplay_CteSelectListDot_MultiJoin_Cjk()
        {
            // 2026-10-24 用户实录：CTE 体内 SELECT 列表 a.（FROM 在后）+ 多 JOIN + 中文字面量
            var sql = ";WITH abc as (\n\tSELECT a.\n\tFROM  TPS_Employee a\n\tINNER JOIN TKQ_CardData b on b.EmpAutoID=a.EmpAutoID\n\tWHERE a.EmpNo ='00030' AND a.EmpName ='李海泉'\n)\nSELECT *\nFROM abc ";
            int caret = sql.IndexOf("a.\n") + 2;
            var m = SqlScopeAnalyzer.Analyze(sql, caret);
            var a = Find(m, "a");
            Assert.NotNull(a, "CTE 内 SELECT 列表 a. 应解析（Source=" + m.Source + "）");
            Assert.AreEqual("TPS_Employee", a.Name);
            Assert.NotNull(Find(m, "b"), "JOIN 的 b 别名不丢");
        }

        [Test]
        public void UserReplay_CteBodyWhereDot_InsideParen()
        {
            // 2026-10-24 用户实录：;WITH xyz AS ( select * from TPS_Employee a WHERE a. )
            // ——光标在 CTE 体内（前缀缺右括号），a. 应解析 TPS_Employee
            var sql = ";WITH xyz AS \n(\n\tselect *\n\tfrom TPS_Employee a\n\tWHERE a.\n)";
            int caret = sql.IndexOf("a.\n") + 2;
            var m = SqlScopeAnalyzer.Analyze(sql, caret);
            var a = Find(m, "a");
            Assert.NotNull(a, "CTE 体内 WHERE a. 应解析别名 a（Source=" + m.Source + "）");
            Assert.AreEqual("TPS_Employee", a.Name);
        }

        [Test]
        public void MidTextSelectListDot_BeforeFrom_StillResolvesLaterAlias()
        {
            // 句中光标但前缀无 FROM（SELECT 列表先于 FROM）：前缀解析无表 → 退整文/Tok 兜底
            var sql = "select x. from dbo.T x";
            var m = SqlScopeAnalyzer.Analyze(sql, "select x.".Length);
            Assert.NotNull(Find(m, "x"), "SELECT 列表先于 FROM——后置别名仍应可见（整文兜底）");
            Assert.AreEqual("T", Find(m, "x").Name);
        }

        [Test]
        public void UserReplay_SelectListDotOwnLine_BeforeFrom_AliasResolved()
        {
            // 2026-10-24 用户实录：select a. 换行 FROM TPS_Employee a——SELECT 列表先于 FROM 且
            // 表无架构限定带别名：句尾追补把别名 a 粘成 ax（TPS_Employee a + x）→ 断点处插入修复
            var sql = "select a.\nFROM TPS_Employee a";
            var m = SqlScopeAnalyzer.Analyze(sql, "select a.".Length);
            Assert.AreEqual("ast", m.Source, "断点插入修复应解析成功（不降级 Tok）");
            var a = Find(m, "a");
            Assert.NotNull(a, "a. 应解析到后置 FROM 的别名 a");
            Assert.AreEqual("TPS_Employee", a.Name);
            Assert.Null(a.Schema);
        }

        [Test]
        public void WhereTrailingDot_RepairsToPredicate_BothAliasesResolved()
        {
            var sql = "SELECT * FROM dbo.Orders AS o JOIN dbo.Customers c ON o.CustomerId = c.Id WHERE o.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.AreEqual("ast", m.Source);
            Assert.AreEqual(1, m.RepairIndex, "应走 x = 1 修复级");
            var o = Find(m, "o");
            Assert.NotNull(o, "别名 o 应解析");
            Assert.AreEqual("Orders", o.Name);
            Assert.AreEqual("dbo", o.Schema);
            var c = Find(m, "c");
            Assert.NotNull(c);
            Assert.AreEqual("Customers", c.Name);
        }

        [Test]
        public void CteTrailingDot_CteAndBaseTableResolved()
        {
            var sql = "WITH t AS (SELECT * FROM dbo.Big WHERE x > 1) SELECT * FROM t WHERE t.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            var cte = m.Tables.FirstOrDefault(t => t.Kind == "cte");
            Assert.NotNull(cte, "CTE 应入作用域");
            Assert.AreEqual("t", cte.Name);
            Assert.IsFalse(m.Tables.Any(t => t.Name == "Big"), "CTE 内层 FROM 表不得泄到外层作用域（语义正确性）");
        }

        [Test]
        public void CteExplicitColumns_CarriedIntoScope()
        {
            var sql = "WITH t (a, b) AS (SELECT 1, 2) SELECT * FROM t WHERE t.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            var cte = m.Tables.First(t => t.Kind == "cte");
            Assert.IsTrue(new[] { "a", "b" }.SequenceEqual(cte.Columns), "显式列清单应带出");
        }

        [Test]
        public void DerivedTableTrailingDot_InnerTableAndAliasResolved()
        {
            var sql = "SELECT * FROM (SELECT OrderId, CustomerId FROM dbo.Orders) d WHERE d.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            var d = m.Tables.FirstOrDefault(t => t.Kind == "derived");
            Assert.NotNull(d);
            CollectionAssert.AreEqual(new[] { "OrderId", "CustomerId" }, d.Columns);
            Assert.IsTrue(d.ColumnsKnown);
            Assert.IsFalse(m.Tables.Any(t => t.Name == "Orders"), "派生表内层 FROM 不得泄到外层作用域");
        }

        [Test]
        public void NestedInSubquery_ParenBalancedRepair()
        {
            var sql = "SELECT * FROM dbo.Big WHERE id IN (SELECT ref_id FROM dbo.Ref r WHERE r.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.AreEqual("ast", m.Source);
            Assert.NotNull(m.Tables.FirstOrDefault(t => t.Name == "Big"));
            var r = Find(m, "r");
            Assert.NotNull(r, "嵌套 IN 内层别名 r 应解析（括号配平修复）");
            Assert.AreEqual("Ref", r.Name);
        }

        [Test]
        public void OrderByTrailingDot_ExpressionRepair()
        {
            var sql = "SELECT * FROM dbo.Orders o ORDER BY o.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.AreEqual("ast", m.Source);
            Assert.AreEqual("Orders", Find(m, "o").Name);
        }

        [Test]
        public void InsertColumnList_RepairedWithSelect1()
        {
            var sql = "INSERT INTO dbo.Orders (CustomerId, OrderDa";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.AreEqual("ast", m.Source);
            Assert.NotNull(m.Tables.FirstOrDefault(t => string.Equals(t.Name, "Orders", System.StringComparison.OrdinalIgnoreCase)), "INSERT 目标表应入作用域（孤儿采集）");
        }

        // ── 行源种类 ──

        [Test]
        public void ValuesDerivedTable_ColumnsCarried()
        {
            var sql = "SELECT * FROM (VALUES (1, 2)) v(a, b) WHERE v.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            var v = m.Tables.FirstOrDefault(t => t.Kind == "values");
            Assert.NotNull(v, "VALUES 行源应采集（InlineDerivedTable）");
            CollectionAssert.AreEqual(new[] { "a", "b" }, v.Columns);
        }

        [Test]
        public void CrossApplyTvf_CollectedAsFunctionTableReference()
        {
            var sql = "SELECT * FROM dbo.A a CROSS APPLY dbo.Fn(a.id) f WHERE f.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            var f = m.Tables.FirstOrDefault(t => t.Kind == "tvf");
            Assert.NotNull(f, "APPLY 的 TVF 行源应采集（SchemaObjectFunctionTableReference）");
            Assert.AreEqual("Fn", f.Name);
        }

        // ── 作用域链 ──

        [Test]
        public void SubquerySeesOuterAlias_ScopeChainInnerFirst()
        {
            var sql = "SELECT * FROM dbo.Orders o WHERE EXISTS (SELECT COUNT(*) FROM dbo.Items i WHERE i.OrderId = o.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            var i = Find(m, "i");
            Assert.NotNull(i, "内层别名在前");
            var o = Find(m, "o");
            Assert.NotNull(o, "外层别名经作用域链可见（审核 R3-P1）");
        }

        [Test]
        public void UnionSides_NotMergedIntoOneScope()
        {
            var sql = "SELECT x FROM dbo.A a UNION SELECT y FROM dbo.B b WHERE b.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.NotNull(Find(m, "b"));
            Assert.Null(m.Tables.FirstOrDefault(t => t.Name == "A"), "UNION 左半的表不得串进右半作用域");
        }

        // ── 多语句/批次 ──

        [Test]
        public void GoSecondBatch_CaretInSecondStatement()
        {
            var sql = "SELECT 1\nGO\nSELECT * FROM dbo.B b WHERE b.";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.AreEqual("B", Find(m, "b").Name);
        }

        [Test]
        public void CaretBetweenStatements_TakesPrecedingStatement()
        {
            var sql = "SELECT * FROM dbo.A a WHERE x = 1\nSELECT * FROM dbo.B b WHERE ";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.AreEqual("B", Find(m, "b").Name, "语句间光标取前一条（Start<=caret 最后一帧）");
        }

        // ── 降级链 ──

        [Test]
        public void UnparseableText_FallsBackToTokScan()
        {
            // 深度残缺：容错通道（2026-10-25 路线 B）或 Tok 轻解析仍应抓到 FROM 表——
            // 语义断言是 Orders 可见，来源不设限（容错通道对垃圾文本也能建树，行为更好）
            var sql = "garbage %% SELECT * FROM dbo.Orders WHERE x IN (SELECT 1 FROM";
            var m = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.IsTrue(m.Source == "ast" || m.Source == "tok", "来源应为容错/降级通道：实际 " + m.Source);
            Assert.IsTrue(m.Tables.Any(t => string.Equals(t.Name, "Orders", System.StringComparison.OrdinalIgnoreCase)), "Orders 应可见");
        }

        [Test]
        public void EmptyText_EmptyScope()
        {
            var m = SqlScopeAnalyzer.Analyze("", 0);
            Assert.AreEqual(0, m.Tables.Count);
            Assert.AreEqual("none", m.Source);
        }

        [Test]
        public void UnmatchedParenDepth_SkipsStringsAndComments()
        {
            Assert.AreEqual(0, SqlScopeAnalyzer.UnmatchedParenDepth("SELECT '(' FROM t -- (("));
            Assert.AreEqual(1, SqlScopeAnalyzer.UnmatchedParenDepth("SELECT * FROM t WHERE x IN (SELECT 1"));
            Assert.AreEqual(0, SqlScopeAnalyzer.UnmatchedParenDepth("/* ( */ SELECT 1"));
        }

        [Test]
        public void CrossDb_ThreePartName_DbExtracted()
        {
            // 2026-10-26 用户实录：tpsDemoHr.dbo.Employee 三段名——Db 段提取（AI 续写列元数据按表属库取）
            var m = SqlScopeAnalyzer.Analyze("select * from tpsDemoHr.dbo.Employee e", 36);
            var t = m.Tables.FirstOrDefault(x => x.Name == "Employee");
            Assert.IsNotNull(t, "ScriptDom 阶梯应提取到表");
            Assert.AreEqual("tpsDemoHr", t.Db, "三段名 Db 段");
            Assert.AreEqual("dbo", t.Schema);
            var t2 = SqlTolerantScope.TryAnalyze("select * from tpsDemoHr.dbo.Employee e", 36);
            var tt = t2 != null ? t2.Tables.FirstOrDefault(x => x.Name == "Employee") : null;
            if (tt != null) Assert.AreEqual("tpsDemoHr", tt.Db, "容错通道同样提取 Db");
        }
    }
}

using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// SELECT * 展开 / INSERT 列清单（F4，2026-11-07）：ScriptDom 语句定位、限定/裸星列解析、
    /// COUNT(*) 排除、CTE/派生表已知列、列缓存 loading/unresolved 区分、INSERT 排除规则。
    /// </summary>
    [TestFixture]
    public class SqlExpandServiceTests
    {
        private static readonly Dictionary<string, List<string>> Columns =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
            {
                { "Employees", new List<string> { "EmpNo", "EmpName" } },
                { "Orders", new List<string> { "OrderNo", "Amount" } },
                { "vEmp", new List<string> { "EmpNo", "EmpName", "DeptName" } },
            };

        private static readonly Dictionary<string, List<SqlColumnMeta>> Metas =
            new Dictionary<string, List<SqlColumnMeta>>(StringComparer.OrdinalIgnoreCase)
            {
                {
                    "Employees", new List<SqlColumnMeta>
                    {
                        new SqlColumnMeta { Name = "EmpNo", Type = "int", Identity = true, Pk = true },
                        new SqlColumnMeta { Name = "EmpName", Type = "nvarchar(50)" },
                        new SqlColumnMeta { Name = "DeptCode", Type = "int", Computed = true },
                        new SqlColumnMeta { Name = "RowVer", Type = "timestamp" },
                    }
                },
                {
                    "Orders", new List<SqlColumnMeta>
                    {
                        new SqlColumnMeta { Name = "OrderNo", Type = "int" },
                    }
                },
            };

        private static List<string> Cols(string db, string schema, string table)
        {
            List<string> cols;
            return Columns.TryGetValue(table ?? "", out cols) ? cols : null;
        }

        private static List<SqlColumnMeta> MetaLookup(string db, string schema, string table)
        {
            List<SqlColumnMeta> m;
            return Metas.TryGetValue(table ?? "", out m) ? m : null;
        }

        private static Func<string, string, bool> Hit(params string[] names)
        {
            return (schema, name) =>
            {
                foreach (var n in names)
                    if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            };
        }

        private static List<SqlTextEdit> Expand(string sql, int? caret,
            Func<string, string, string, List<string>> cols,
            Func<string, string, bool> hit, out string reason)
        {
            int at = caret ?? sql.Length;
            var scope = SqlScopeAnalyzer.Analyze(sql, at);
            return SqlExpandService.ExpandSelectStar(sql, at, scope, "MyDb",
                cols ?? Cols, hit, out reason);
        }

        private static string Apply(string sql, List<SqlTextEdit> edits)
        {
            var list = new List<SqlTextEdit>(edits);
            list.Sort((a, b) => b.Start.CompareTo(a.Start));
            foreach (var e in list)
                sql = sql.Substring(0, e.Start) + (e.Text ?? "") + sql.Substring(e.Start + e.Length);
            return sql;
        }

        [Test]
        public void Expand_SingleTable_Unqualified()
        {
            string reason;
            var edits = Expand("SELECT * FROM dbo.Employees", null, null, Hit("Employees"), out reason);
            Assert.IsNull(reason);
            Assert.AreEqual(1, edits.Count);
            Assert.AreEqual("SELECT EmpNo, EmpName FROM dbo.Employees", Apply("SELECT * FROM dbo.Employees", edits));
        }

        [Test]
        public void Expand_MultiTable_BareStar_QualifiedByAlias()
        {
            var sql = "SELECT * FROM dbo.Employees e JOIN dbo.Orders o ON o.OrderNo = e.EmpNo";
            string reason;
            var edits = Expand(sql, null, null, Hit("Employees", "Orders"), out reason);
            Assert.IsNull(reason);
            StringAssert.Contains("e.EmpNo, e.EmpName", edits[0].Text);
            StringAssert.Contains("o.OrderNo, o.Amount", edits[0].Text);
        }

        [Test]
        public void Expand_QualifiedStar_ReplacesWholeQualifier()
        {
            var sql = "SELECT e.* FROM dbo.Employees e";
            string reason;
            var edits = Expand(sql, null, null, Hit("Employees"), out reason);
            Assert.IsNull(reason);
            Assert.AreEqual(1, edits.Count);
            Assert.AreEqual(3, edits[0].Length, "e.* 整体替换（不留 e. 前缀）");
            Assert.AreEqual("SELECT e.EmpNo, e.EmpName FROM dbo.Employees e", Apply(sql, edits));
        }

        [Test]
        public void Expand_CountStar_NotCollected()
        {
            string reason;
            var edits = Expand("SELECT COUNT(*) FROM dbo.Employees", null, null, Hit("Employees"), out reason);
            Assert.IsNull(edits);
            Assert.AreEqual("none", reason);
        }

        [Test]
        public void Expand_View_WorksLikeTable()
        {
            string reason;
            var edits = Expand("SELECT * FROM dbo.vEmp", null, null, Hit("vEmp"), out reason);
            Assert.IsNull(reason);
            StringAssert.Contains("DeptName", edits[0].Text);
        }

        [Test]
        public void Expand_CteReference_UsesKnownColumns()
        {
            var sql = "WITH c AS (SELECT EmpNo FROM dbo.Employees)\nSELECT * FROM c";
            string reason;
            var edits = Expand(sql, null, null, Hit("Employees"), out reason);
            Assert.IsNull(reason, "CTE 引用项不在目录→回退 CTE 定义项已知列");
            StringAssert.Contains("EmpNo", edits[0].Text);
        }

        [Test]
        public void Expand_DerivedTable_UsesKnownColumns()
        {
            var sql = "SELECT * FROM (SELECT EmpNo, EmpName FROM dbo.Employees) x";
            string reason;
            var edits = Expand(sql, null, null, Hit("Employees"), out reason);
            Assert.IsNull(reason);
            Assert.AreEqual(1, edits.Count);
            StringAssert.Contains("EmpNo", edits[0].Text);
        }

        [Test]
        public void Expand_CaretInSecondStatement_OnlyThatStatement()
        {
            var sql = "SELECT * FROM dbo.Employees;\nSELECT * FROM dbo.Orders";
            string reason;
            var edits = Expand(sql, sql.Length, null, Hit("Employees", "Orders"), out reason);
            Assert.IsNull(reason);
            Assert.AreEqual(1, edits.Count);
            Assert.AreEqual(sql.LastIndexOf('*'), edits[0].Start, "只展开光标所在第二条语句");
            StringAssert.Contains("OrderNo", edits[0].Text);
        }

        [Test]
        public void Expand_NoCache_ReportsLoading()
        {
            string reason;
            var edits = Expand("SELECT * FROM dbo.Employees", null, (d, s, t) => null, Hit("Employees"), out reason);
            Assert.IsNull(edits);
            Assert.AreEqual("loading", reason);
        }

        [Test]
        public void Expand_UnknownTable_ReportsUnresolved()
        {
            string reason;
            var edits = Expand("SELECT * FROM dbo.Missing", null, (d, s, t) => null, Hit("Employees"), out reason);
            Assert.IsNull(edits);
            Assert.AreEqual("unresolved", reason);
        }

        [Test]
        public void Expand_SyntaxError_ReportsParse()
        {
            string reason;
            var edits = Expand("SELECT * FROM", null, Cols, Hit("Employees"), out reason);
            Assert.IsNull(edits);
            Assert.AreEqual("parse", reason);
        }

        [Test]
        public void Insert_InsertsColumnListAfterTarget()
        {
            var sql = "INSERT INTO dbo.Employees VALUES (1, 'a')";
            var scope = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            string reason;
            var edits = SqlExpandService.BuildInsertColumnList(sql, sql.Length, scope, "MyDb",
                MetaLookup, out reason, Hit("Employees"));
            Assert.IsNull(reason);
            Assert.AreEqual(1, edits.Count);
            Assert.AreEqual("INSERT INTO dbo.Employees (EmpName) VALUES (1, 'a')", Apply(sql, edits),
                "IDENTITY/计算列/timestamp 全排除");
        }

        [Test]
        public void Insert_ExistingEmptyParens_Replaced()
        {
            var sql = "INSERT INTO dbo.Employees () VALUES (1)";
            var scope = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            string reason;
            var edits = SqlExpandService.BuildInsertColumnList(sql, sql.Length, scope, "MyDb",
                MetaLookup, out reason, Hit("Employees"));
            Assert.IsNull(reason);
            Assert.AreEqual("INSERT INTO dbo.Employees (EmpName) VALUES (1)", Apply(sql, edits));
        }

        [Test]
        public void Insert_ExistingColumnList_NoChange()
        {
            var sql = "INSERT INTO dbo.Employees (EmpTop) VALUES (1)";
            var scope = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            string reason;
            var edits = SqlExpandService.BuildInsertColumnList(sql, sql.Length, scope, "MyDb",
                MetaLookup, out reason, Hit("Employees"));
            Assert.IsNull(edits);
            Assert.AreEqual("has-columns", reason);
        }

        [Test]
        public void Insert_AllExcluded_ReportsNoInsertable()
        {
            var sql = "INSERT INTO dbo.OnlyKeys VALUES (1)";
            var scope = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            string reason;
            var edits = SqlExpandService.BuildInsertColumnList(sql, sql.Length, scope, "MyDb",
                (d, s, t) => new List<SqlColumnMeta>
                {
                    new SqlColumnMeta { Name = "Id", Identity = true },
                    new SqlColumnMeta { Name = "Calc", Computed = true },
                    new SqlColumnMeta { Name = "Rv", Type = "rowversion" },
                }, out reason, Hit("OnlyKeys"));
            Assert.IsNull(edits);
            Assert.AreEqual("no-insertable", reason);
        }

        [Test]
        public void Insert_NoCache_LoadingVsUnresolved()
        {
            var sql = "INSERT INTO dbo.Employees VALUES (1)";
            var scope = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            string reason;
            var edits = SqlExpandService.BuildInsertColumnList(sql, sql.Length, scope, "MyDb",
                (d, s, t) => null, out reason, Hit("Employees"));
            Assert.IsNull(edits);
            Assert.AreEqual("loading", reason);

            edits = SqlExpandService.BuildInsertColumnList(sql, sql.Length, scope, "MyDb",
                (d, s, t) => null, out reason, Hit("Orders"));
            Assert.IsNull(edits);
            Assert.AreEqual("unresolved", reason, "目录已就绪但表不存在=unresolved");
        }

        [Test]
        public void Insert_NoInsertStatement_ReportsNone()
        {
            var sql = "SELECT 1";
            var scope = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            string reason;
            var edits = SqlExpandService.BuildInsertColumnList(sql, sql.Length, scope, "MyDb",
                MetaLookup, out reason, Hit("Employees"));
            Assert.IsNull(edits);
            Assert.AreEqual("none", reason);
        }

        [Test]
        public void LightweightChecks_ForMenuEnablement()
        {
            Assert.IsTrue(SqlExpandService.MightHaveSelectStar("SELECT * FROM t"));
            Assert.IsFalse(SqlExpandService.MightHaveSelectStar("SELECT a.b FROM t"));
            Assert.IsFalse(SqlExpandService.MightHaveSelectStar(null));

            var sql = "SELECT 1;\nINSERT INTO t VALUES (1)";
            Assert.IsTrue(SqlExpandService.HasInsertIntoBefore(sql, sql.Length));
            Assert.IsFalse(SqlExpandService.HasInsertIntoBefore(sql, sql.IndexOf("INSERT", StringComparison.Ordinal)),
                "INSERT 之前（第一条语句内）不可用");
            Assert.IsFalse(SqlExpandService.HasInsertIntoBefore("SELECT 1", 8));
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 静态检查引擎（F6，2026-11-07）：SP001 SELECT * / SP003 整表 UPDATE·DELETE 默认档，
    /// SP002 未限定列 / SP004 歧义列严格档；COUNT(*)/串注释/语法错误不报，修复编辑位置正确。
    /// </summary>
    [TestFixture]
    public class SqlLintEngineTests
    {
        private static ScopeModel Scope(params ScopeTable[] tables)
        {
            var m = new ScopeModel { Source = "ast" };
            m.Tables.AddRange(tables);
            return m;
        }

        private static ScopeTable Table(string alias, string name, params string[] cols)
        {
            return new ScopeTable
            {
                Alias = alias,
                Schema = "dbo",
                Name = name,
                Kind = "table",
                ColumnsKnown = true,
                Columns = cols.ToList(),
            };
        }

        private static List<SqlLintFinding> Default(string text)
        {
            return SqlLintEngine.Analyze(text, Scope(Table("u", "Users", "Id", "Name")), false);
        }

        [Test]
        public void SelectStar_ReportedAsInfoWithFix()
        {
            const string sql = "SELECT * FROM dbo.Users";
            var found = Default(sql);
            Assert.AreEqual(1, found.Count);
            Assert.AreEqual("SP001", found[0].RuleId);
            Assert.AreEqual(SqlLintSeverity.Info, found[0].Severity);
            Assert.AreEqual(sql.IndexOf('*'), found[0].Start);
            Assert.AreEqual(1, found[0].Length);
            Assert.IsTrue(found[0].HasFix, "可展开列清单");
        }

        [Test]
        public void QualifierStar_Reported()
        {
            var found = Default("SELECT u.* FROM dbo.Users u");
            Assert.AreEqual(1, found.Count);
            Assert.AreEqual("SP001", found[0].RuleId);
        }

        [Test]
        public void CountStar_NotReported()
        {
            CollectionAssert.IsEmpty(Default("SELECT COUNT(*) FROM dbo.Users"));
            CollectionAssert.IsEmpty(Default("SELECT COUNT_BIG( * ) FROM dbo.Users"));
        }

        [Test]
        public void StarInStringOrComment_NotReported()
        {
            CollectionAssert.IsEmpty(Default("SELECT '*' AS c FROM dbo.Users"));
            CollectionAssert.IsEmpty(Default("-- SELECT * FROM dbo.Users"));
            CollectionAssert.IsEmpty(Default("/* SELECT * FROM dbo.Users */"));
        }

        [Test]
        public void UpdateWithoutWhere_WarningWithInsertFixBeforeSemicolon()
        {
            const string sql = "UPDATE dbo.Users SET Name = 'x';";
            var found = Default(sql);
            Assert.AreEqual(1, found.Count);
            Assert.AreEqual("SP003", found[0].RuleId);
            Assert.AreEqual(SqlLintSeverity.Warning, found[0].Severity);
            Assert.IsTrue(found[0].HasFix);
            Assert.AreEqual(1, found[0].FixEdits.Count);
            Assert.AreEqual(sql.IndexOf(';'), found[0].FixEdits[0].Start, "插在尾分号前");
            Assert.AreEqual("\nWHERE ", found[0].FixEdits[0].Text);
        }

        [Test]
        public void UpdateWithWhere_NoFinding()
        {
            CollectionAssert.IsEmpty(Default("UPDATE dbo.Users SET Name = 'x' WHERE Id = 1"));
        }

        [Test]
        public void DeleteWithoutWhere_Reported()
        {
            var found = Default("DELETE FROM dbo.Users");
            Assert.AreEqual(1, found.Count);
            Assert.AreEqual("SP003", found[0].RuleId);
            StringAssert.Contains("DELETE", found[0].Message);
            Assert.AreEqual("DELETE FROM dbo.Users".Length, found[0].FixEdits[0].Start, "无分号=文末插入");
        }

        [Test]
        public void DeleteWithWhere_NoFinding()
        {
            CollectionAssert.IsEmpty(Default("DELETE FROM dbo.Users WHERE Id = 1"));
        }

        [Test]
        public void SyntaxError_ReturnsEmpty()
        {
            CollectionAssert.IsEmpty(Default("SELECT * FROM ("));
            CollectionAssert.IsEmpty(Default("SELEC * FROM dbo.Users"));
        }

        [Test]
        public void EmptyText_ReturnsEmpty()
        {
            CollectionAssert.IsEmpty(SqlLintEngine.Analyze("", null, false));
            CollectionAssert.IsEmpty(SqlLintEngine.Analyze(null, null, true));
        }

        [Test]
        public void Strict_UnqualifiedColumn_UniqueOwnerGetsAliasFix()
        {
            var scope = Scope(
                Table("u", "Users", "Id", "Name"),
                Table("o", "Orders", "OrderId", "UserId"));
            const string sql = "SELECT Name FROM dbo.Users u JOIN dbo.Orders o ON u.Id = o.UserId";
            var found = SqlLintEngine.Analyze(sql, scope, true);
            var sp002 = found.Where(f => f.RuleId == "SP002").ToList();
            Assert.AreEqual(1, sp002.Count);
            Assert.AreEqual(sql.IndexOf("Name"), sp002[0].Start);
            Assert.AreEqual("u.", sp002[0].FixEdits[0].Text);
            Assert.AreEqual(sql.IndexOf("Name"), sp002[0].FixEdits[0].Start);
        }

        [Test]
        public void Strict_Off_NoColumnRules()
        {
            var scope = Scope(
                Table("u", "Users", "Id", "Name"),
                Table("o", "Orders", "OrderId", "UserId"));
            const string sql = "SELECT Name FROM dbo.Users u JOIN dbo.Orders o ON u.Id = o.UserId";
            CollectionAssert.IsEmpty(SqlLintEngine.Analyze(sql, scope, false));
        }

        [Test]
        public void Strict_AmbiguousColumn_Sp004NoFix()
        {
            var scope = Scope(
                Table("u", "Users", "Id", "Name"),
                Table("o", "Orders", "Id", "UserId"));
            const string sql = "SELECT Id FROM dbo.Users u JOIN dbo.Orders o ON u.Name = o.UserId";
            var found = SqlLintEngine.Analyze(sql, scope, true);
            var sp004 = found.Where(f => f.RuleId == "SP004").ToList();
            Assert.AreEqual(1, sp004.Count);
            Assert.IsFalse(sp004[0].HasFix, "歧义列无自动修复");
            StringAssert.Contains("Id", sp004[0].Message);
        }

        [Test]
        public void Strict_SingleTable_NoUnqualifiedFinding()
        {
            var scope = Scope(Table("u", "Users", "Id", "Name"));
            CollectionAssert.IsEmpty(SqlLintEngine.Analyze("SELECT Name FROM dbo.Users u", scope, true));
        }

        [Test]
        public void Strict_UnknownColumns_NoFalseOwner()
        {
            var a = Table("u", "Users", "Id", "Name");
            var b = new ScopeTable { Alias = "o", Schema = "dbo", Name = "Orders", ColumnsKnown = false };
            var found = SqlLintEngine.Analyze(
                "SELECT Name FROM dbo.Users u JOIN dbo.Orders o ON u.Id = o.UserId",
                Scope(a, b), true, null, null);
            Assert.IsFalse(found.Any(f => f.RuleId == "SP002" || f.RuleId == "SP004"),
                "列未知时不猜归属");
        }

        [Test]
        public void Findings_SortedByStart()
        {
            const string sql = "SELECT * FROM dbo.Users;\nUPDATE dbo.Users SET Name = 'x';";
            var found = Default(sql);
            Assert.AreEqual(2, found.Count);
            Assert.Less(found[0].Start, found[1].Start);
            Assert.AreEqual("SP001", found[0].RuleId);
            Assert.AreEqual("SP003", found[1].RuleId);
        }
    }
}

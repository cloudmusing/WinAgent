using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>SQL 格式化（2026-11-08 用户需求「添加代码格式化功能」）：子句换行/列表分行/
    /// AND-OR 缩进/子查询/BEGIN-END/CASE/CTE/MERGE/GO、字符串与注释保真、幂等、CRLF 保留、
    /// 非法输入不抛异常。</summary>
    [TestFixture]
    public class SqlFormatServiceTests
    {
        private static string F(string sql)
        {
            return SqlFormatService.Format(sql).Text;
        }

        [Test]
        public void Format_SimpleSelect_ClauseLinesAndCommaBreaks()
        {
            Assert.AreEqual(
                "SELECT a,\n    b\nFROM t\nWHERE a = 1\n    AND b <> 2\nORDER BY a DESC",
                F("select a,b from t where a=1 and b<>2 order by a desc"));
        }

        [Test]
        public void Format_Join_OnIndentedAndOuterKeptTogether()
        {
            Assert.AreEqual(
                "SELECT e.EmpNo,\n    e.EmpName,\n    d.DeptName\n"
                + "FROM dbo.Employees e\n"
                + "LEFT OUTER JOIN dbo.Departments d\n"
                + "    ON e.DeptNo = d.DeptNo\n"
                + "WHERE e.EmpNo > 0",
                F("select e.EmpNo,e.EmpName,d.DeptName from dbo.Employees e "
                  + "left outer join dbo.Departments d on e.DeptNo=d.DeptNo where e.EmpNo>0"));
        }

        [Test]
        public void Format_Subquery_ParensOwnLinesInnerIndented()
        {
            Assert.AreEqual(
                "SELECT *\nFROM t\nWHERE id IN (\n    SELECT id\n    FROM u\n    WHERE x = 1\n        AND y = 2\n)",
                F("select * from t where id in (select id from u where x=1 and y=2)"));
        }

        [Test]
        public void Format_CaseExpression_WhenElseEndIndented()
        {
            Assert.AreEqual(
                "SELECT CASE\n        WHEN a = 1 THEN 'x'\n        ELSE 'y'\n    END AS k\nFROM t",
                F("select case when a=1 then 'x' else 'y' end as k from t"));
        }

        [Test]
        public void Format_BeginEnd_BlockBodyIndented()
        {
            Assert.AreEqual(
                "BEGIN\n    SELECT 1\n    SELECT 2\nEND",
                F("begin select 1 select 2 end"));
        }

        [Test]
        public void Format_Cte_SubqueryAndFollowingSelect()
        {
            Assert.AreEqual(
                "WITH cte AS (\n    SELECT id\n    FROM t\n)\nSELECT *\nFROM cte",
                F("with cte as (select id from t) select * from cte"));
        }

        [Test]
        public void Format_InsertUpdateDelete_Clauses()
        {
            Assert.AreEqual("INSERT INTO t (a, b)\nVALUES (1, 2)", F("insert into t(a,b) values(1,2)"));
            Assert.AreEqual("UPDATE t\nSET a = 1,\n    b = 2\nWHERE id = 3", F("update t set a=1,b=2 where id=3"));
            Assert.AreEqual("DELETE FROM t\nWHERE id = 3", F("delete from t where id=3"));
        }

        [Test]
        public void Format_StringsAndComments_PreservedVerbatim()
        {
            const string sql = "select 'a,b -- not comment' as x -- real comment\r\nfrom t /* block */ where x=1";
            Assert.AreEqual(
                "SELECT 'a,b -- not comment' AS x -- real comment\r\nFROM t /* block */\r\nWHERE x = 1",
                F(sql), "字符串里的 -- 不当注释；行注释/块注释原文保留");
        }

        [Test]
        public void Format_Go_OnOwnLineAndResetsIndent()
        {
            Assert.AreEqual("SELECT 1\nGO\nSELECT 2", F("select 1\ngo\nselect 2"));
        }

        [Test]
        public void Format_Merge_WhenActionsIndented()
        {
            Assert.AreEqual(
                "MERGE INTO t\nUSING s\n    ON t.id = s.id\n"
                + "WHEN matched THEN\n    UPDATE SET t.a = s.a\n"
                + "WHEN NOT matched THEN\n    INSERT (a)\n    VALUES (s.a);",
                F("merge into t using s on t.id=s.id when matched then update set t.a=s.a "
                  + "when not matched then insert(a) values(s.a);"));
        }

        [Test]
        public void Format_BetweenAnd_NotSplitAsCondition()
        {
            Assert.AreEqual(
                "SELECT *\nFROM t\nWHERE a BETWEEN 1 AND 2\n    AND b = 3",
                F("select * from t where a between 1 and 2 and b=3"),
                "BETWEEN 的 AND 不换行，后续条件 AND 才换行");
        }

        [Test]
        public void Format_KeywordsUppercase_IdentifiersPreserved()
        {
            Assert.AreEqual(
                "SELECT MyCol,\n    MiXeD\nFROM MyTable\nWHERE MyCol = 1",
                F("SeLeCt MyCol, MiXeD from MyTable where MyCol=1"));
        }

        [Test]
        public void Format_CrlfSource_KeepsCrlf()
        {
            string text = F("select a from t\r\nwhere a=1");
            Assert.IsTrue(text.Contains("\r\n"), "CRLF 源保留 CRLF");
            Assert.AreEqual(-1, text.Replace("\r\n", "").IndexOf('\n'), "不混入裸 LF");
        }

        [Test]
        public void Format_AlreadyFormatted_IsIdempotent()
        {
            const string sql = "with a as (select id from t where x=1), b as (select id from u)\r\n"
                + "select case when a.id=b.id then 1 else 0 end as k, a.id\r\n"
                + "from a join b on a.id=b.id\r\n"
                + "where a.id in (select id from v where y=2) and z=3\r\n"
                + "order by a.id desc";
            string once = F(sql);
            Assert.AreEqual(once, F(once), "格式化结果再格式化必须不变");
        }

        [Test]
        public void Format_InvalidSql_DoesNotThrow()
        {
            var r = SqlFormatService.Format("select from where (");
            Assert.IsNotNull(r.Text);
            StringAssert.Contains("SELECT", r.Text);
        }

        [Test]
        public void Format_WhitespaceOnly_ReturnsInputUnchanged()
        {
            Assert.AreEqual("   \r\n\t", F("   \r\n\t"));
            Assert.AreEqual("", F(""));
        }
    }
}

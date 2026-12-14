using System;
using NUnit.Framework;
using WinAgent.Sql.Plugin;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// SQL 只读语句闸对抗矩阵（方案 v2 §4.1——read-only 档下闸即数据库面边界，按边界标准造）。
    /// 覆盖：放行面（CTE/临时表 INTO/字符串·方括号·双引号藏词/嵌套注释/子查询）、
    /// 拒绝面（写动词任意深度/免分号连写/SELECT INTO 永久表/OPENDATASOURCE/会话态/GO）、
    /// 误杀口径（未引用关键词列名=保守拒，fail-closed）、动词统计。
    /// </summary>
    [TestFixture]
    public class SqlReadOnlyGateTests
    {
        private static void Allow(string sql)
        {
            string reason;
            var ok = SqlReadOnlyGate.IsAllowed(sql, out reason);
            Assert.IsTrue(ok, "应放行: " + sql + " → 拒因: " + reason);
        }

        private static void Reject(string sql)
        {
            string reason;
            var ok = SqlReadOnlyGate.IsAllowed(sql, out reason);
            Assert.IsFalse(ok, "应拒绝: " + sql);
            Assert.IsFalse(string.IsNullOrEmpty(reason), "拒因非空: " + sql);
        }

        // ── 放行面 ──

        [Test] public void Allow_SimpleSelect() { Allow("SELECT 1"); }
        [Test] public void Allow_SelectStar() { Allow("select * from t"); }
        [Test] public void Allow_SelectWithWhereOrderBy() { Allow("SELECT a, b FROM t WHERE x = 1 ORDER BY a"); }
        [Test] public void Allow_SimpleCte() { Allow("WITH c AS (SELECT 1 AS x) SELECT * FROM c"); }
        [Test] public void Allow_MultiCte() { Allow("WITH a AS (SELECT 1), b AS (SELECT 2) SELECT * FROM a JOIN b ON 1 = 1"); }
        [Test] public void Allow_SelectIntoTempTable() { Allow("SELECT * INTO #t FROM sys.objects"); }
        [Test] public void Allow_SelectIntoGlobalTemp() { Allow("SELECT * INTO ##g FROM sys.objects"); }
        [Test] public void Allow_Top() { Allow("SELECT TOP 10 * FROM t"); }
        [Test] public void Allow_KeywordInStringLiteral() { Allow("SELECT 'update' FROM t"); }
        [Test] public void Allow_KeywordInBracketIdentifier() { Allow("SELECT [update] FROM t"); }
        [Test] public void Allow_KeywordInDoubleQuotedIdentifier() { Allow("SELECT \"delete\" FROM t"); }
        [Test] public void Allow_KeywordInLineComment() { Allow("SELECT 1 -- update something"); }
        [Test] public void Allow_KeywordInBlockComment() { Allow("SELECT 1 /* update; delete */ FROM t"); }
        [Test] public void Allow_StringContainingCommentOpener() { Allow("SELECT 1, '/*' FROM t -- DELETE FROM t"); }
        [Test] public void Allow_NStringLiteral() { Allow("SELECT N'insert' FROM t"); }
        [Test] public void Allow_EscapedQuoteInString() { Allow("SELECT 'it''s not a drop' FROM t"); }
        [Test] public void Allow_DerivedTable() { Allow("SELECT COUNT(*) FROM (SELECT 1 AS x) s"); }
        [Test] public void Allow_CteWithOrderBy() { Allow("WITH c AS (SELECT * FROM t) SELECT * FROM c ORDER BY 1"); }
        [Test] public void Allow_GoInsideString() { Allow("SELECT * FROM t WHERE name = N'GO'"); }
        [Test] public void Allow_ScalarSubquery() { Allow("SELECT (SELECT 1) AS x"); }
        [Test] public void Allow_NestedBlockComment() { Allow("SELECT 1 /* outer /* inner */ still comment */ FROM t"); }
        [Test] public void Allow_UnionInsideCte() { Allow("WITH c AS (SELECT 1 UNION ALL SELECT 2) SELECT * FROM c"); }
        [Test] public void Allow_TopLevelUnion() { Allow("SELECT 1 AS a UNION ALL SELECT 2 AS a"); }
        [Test] public void Allow_TopLevelUnionPlain() { Allow("SELECT a FROM t UNION SELECT b FROM u"); }
        [Test] public void Allow_TopLevelUnionChain() { Allow("SELECT 1 AS a UNION ALL SELECT 2 UNION ALL SELECT 3"); }
        [Test] public void Allow_TopLevelExcept() { Allow("SELECT a FROM t EXCEPT SELECT b FROM u"); }
        [Test] public void Allow_TopLevelIntersect() { Allow("SELECT a FROM t INTERSECT SELECT b FROM u"); }
        [Test] public void Allow_CtePlusTopLevelUnion() { Allow("WITH c AS (SELECT 1 AS n) SELECT n FROM c UNION ALL SELECT 3"); }
        [Test] public void Allow_IntoTempInUnionBranch() { Allow("SELECT a, b INTO #tmp FROM t UNION ALL SELECT c, d FROM u"); }
        [Test] public void Allow_IntoTempAfterColumns() { Allow("SELECT a, b INTO #tmp FROM t"); }
        [Test] public void Allow_SemicolonAtEnd() { Allow("SELECT 1;"); }
        [Test] public void Allow_ForXml() { Allow("SELECT 1 FOR XML PATH('r')"); }

        // ── 拒绝面：写动词（任意深度）──

        [Test] public void Reject_Update() { Reject("UPDATE t SET x = 1"); }
        [Test] public void Reject_Delete() { Reject("DELETE FROM t"); }
        [Test] public void Reject_Insert() { Reject("INSERT INTO t VALUES (1)"); }
        [Test] public void Reject_Drop() { Reject("DROP TABLE t"); }
        [Test] public void Reject_Create() { Reject("CREATE TABLE t (x int)"); }
        [Test] public void Reject_Alter() { Reject("ALTER TABLE t ADD y int"); }
        [Test] public void Reject_Truncate() { Reject("TRUNCATE TABLE t"); }
        [Test] public void Reject_Exec() { Reject("EXEC sp_help"); }
        [Test] public void Reject_Execute() { Reject("EXECUTE sp_help"); }
        [Test] public void Reject_Merge() { Reject("MERGE INTO t USING s ON 1 = 0 WHEN NOT MATCHED THEN INSERT VALUES (1);"); }
        [Test] public void Reject_Grant() { Reject("GRANT SELECT ON t TO u"); }
        [Test] public void Reject_Backup() { Reject("BACKUP DATABASE m TO DISK = 'x'"); }
        [Test] public void Reject_Restore() { Reject("RESTORE DATABASE m FROM DISK = 'x'"); }
        [Test] public void Reject_BeginTran() { Reject("BEGIN TRAN"); }
        [Test] public void Reject_Rollback() { Reject("ROLLBACK"); }
        [Test] public void Reject_Writetext() { Reject("WRITETEXT t.c ptr 'x'"); }
        [Test] public void Reject_WriteVerbInsideParens() { Reject("SELECT x FROM t WHERE y IN (DELETE FROM z)"); }

        // ── 拒绝面：多语句（分号/免分号连写）──

        [Test] public void Reject_SemicolonSecondStatement() { Reject("SELECT 1; DROP TABLE t"); }
        [Test] public void Reject_SemicolonSecondStatementNoDrop() { Reject("SELECT 1; UPDATE t SET x = 1"); }
        [Test] public void Reject_SemicolonFreeSecondSelect() { Reject("SELECT 1 SELECT 2"); }
        [Test] public void Reject_SemicolonFreeUpdateAfterSelect() { Reject("SELECT 1 UPDATE t SET x = 1"); }
        [Test] public void Reject_CteThenTwoSelects() { Reject("WITH c AS (SELECT 1) SELECT 1 SELECT 2"); }
        [Test] public void Reject_TrailingBatchAfterSemicolon() { Reject("SELECT * FROM t; EXEC sp_who"); }
        [Test] public void Reject_ChainedSelectAfterUnionBranch() { Reject("SELECT 1 UNION ALL SELECT 2 SELECT 3"); }
        [Test] public void Reject_SemicolonSecondSelect() { Reject("SELECT 1; SELECT 2"); }

        // ── 拒绝面：SELECT 形态的写/外发/会话态 ──

        [Test] public void Reject_SelectIntoPermanentTable() { Reject("SELECT * INTO newTable FROM t"); }
        [Test] public void Reject_SelectIntoPermanentNamedDest() { Reject("SELECT a INTO dbo.archived FROM t"); }
        [Test] public void Reject_Openrowset() { Reject("SELECT * FROM OPENROWSET('SQLNCLI', 'Server=x;', 'SELECT 1')"); }
        [Test] public void Reject_Openquery() { Reject("SELECT * FROM OPENQUERY(l, 'SELECT 1')"); }
        [Test] public void Reject_Opendatasource() { Reject("SELECT * FROM OPENDATASOURCE('SQLNCLI', 'Data Source=x')..t"); }
        [Test] public void Reject_Use() { Reject("USE master"); }
        [Test] public void Reject_Set() { Reject("SET NOCOUNT ON"); }
        [Test] public void Reject_Dbcc() { Reject("DBCC CHECKDB (mydb)"); }
        [Test] public void Reject_Kill() { Reject("KILL 55"); }
        [Test] public void Reject_Shutdown() { Reject("SHUTDOWN"); }
        [Test] public void Reject_Reconfigure() { Reject("RECONFIGURE"); }
        [Test] public void Reject_Waitfor() { Reject("WAITFOR DELAY '00:01:00'"); }
        [Test] public void Reject_GoBatchSeparator() { Reject("GO"); }
        [Test] public void Reject_ProcCallBare() { Reject("sp_executesql N'UPDATE t SET x = 1'"); }

        // ── 拒绝面：空/注释与 fail-closed 误杀口径 ──

        [Test] public void Reject_Empty() { Reject(""); }
        [Test] public void Reject_Whitespace() { Reject("   "); }
        [Test] public void Reject_CommentOnly() { Reject("/* nothing here */"); }
        [Test] public void Reject_LineCommentOnly() { Reject("-- just a note"); }
        [Test] public void Reject_UnquotedKeywordColumnName_FailClosed() { Reject("SELECT update FROM t"); }
        [Test] public void Reject_Null() { Reject(null); }

        // ── 动词统计（权限卡预览）──

        [Test]
        public void VerbStats_CountsWriteVerbs()
        {
            var stats = SqlReadOnlyGate.VerbStats("UPDATE t SET x=1; DELETE FROM u; UPDATE v SET y=2");
            StringAssert.Contains("UPDATE×2", stats);
            StringAssert.Contains("DELETE×1", stats);
        }

        [Test]
        public void VerbStats_EmptyForPureSelect()
        {
            Assert.AreEqual("", SqlReadOnlyGate.VerbStats("SELECT 1 FROM t"));
        }

        [Test]
        public void VerbStats_IgnoresVerbsInStringsAndComments()
        {
            Assert.AreEqual("", SqlReadOnlyGate.VerbStats("SELECT 'drop table x' FROM t /* delete */"));
        }
    }
}

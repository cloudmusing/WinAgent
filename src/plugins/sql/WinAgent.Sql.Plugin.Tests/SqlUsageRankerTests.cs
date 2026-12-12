using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 执行历史频度索引（2026-11-07 F2）：轻量扫描（FROM/JOIN/UPDATE/INSERT INTO/EXEC）、
    /// 排除串/注释/临时表/变量/系统架构/CTE、衰减与归一化、User 来源与非取消过滤、Reset。
    /// </summary>
    [TestFixture]
    public class SqlUsageRankerTests
    {
        private SqlUsageIndex _idx;

        [SetUp]
        public void SetUp()
        {
            _idx = new SqlUsageIndex();
            _idx.ResetForTests();
        }

        private static string[] Names(string sql)
        {
            return SqlUsageIndex.ScanObjectRefs(sql).Select(r => r[0] + "." + r[1]).ToArray();
        }

        [Test]
        public void Scan_MainObjectPositions()
        {
            var names = Names("SELECT * FROM dbo.Orders o JOIN dbo.OrderLines l ON o.Id=l.OrderId " +
                              "WHERE EXISTS (SELECT 1 FROM dbo.Audit a); " +
                              "UPDATE dbo.Customers SET x=1; INSERT INTO dbo.Log(x) VALUES(1); EXEC dbo.pLoad");
            CollectionAssert.Contains(names, "dbo.Orders");
            CollectionAssert.Contains(names, "dbo.OrderLines");
            CollectionAssert.Contains(names, "dbo.Audit");
            CollectionAssert.Contains(names, "dbo.Customers");
            CollectionAssert.Contains(names, "dbo.Log");
            CollectionAssert.Contains(names, "dbo.pLoad");
        }

        [Test]
        public void Scan_SkipsStringsCommentsTempVarsSysAndCte()
        {
            var names = Names("SELECT 'FROM dbo.Fake' -- FROM dbo.Fake2\n" +
                              "FROM #tmp JOIN @var v ON 1=1 JOIN sys.objects s ON 1=1 " +
                              "WITH x AS (SELECT * FROM dbo.Real) SELECT * FROM x");
            CollectionAssert.DoesNotContain(names, "dbo.Fake");
            CollectionAssert.DoesNotContain(names, "dbo.Fake2");
            CollectionAssert.DoesNotContain(names, "#tmp");
            CollectionAssert.DoesNotContain(names, "@var");
            CollectionAssert.DoesNotContain(names, "sys.objects");
            CollectionAssert.DoesNotContain(names, ".x");
            CollectionAssert.Contains(names, "dbo.Real", "CTE 定义内的真实表照记");
        }

        [Test]
        public void Scan_BracketedAndThreePartNames()
        {
            var names = Names("SELECT * FROM [My Db].[dbo].[Order Table] JOIN OtherDb.dbo.T2 ON 1=1");
            CollectionAssert.Contains(names, "dbo.Order Table");
            CollectionAssert.Contains(names, "dbo.T2");
        }

        [Test]
        public void Score_NormalizedTo1000()
        {
            _idx.Observe("SELECT * FROM dbo.Hot", "srv", "db", true);
            _idx.Observe("SELECT * FROM dbo.Hot", "srv", "db", true);
            _idx.Observe("SELECT * FROM dbo.Hot", "srv", "db", true);
            _idx.Observe("SELECT * FROM dbo.Cold", "srv", "db", true);
            Assert.AreEqual(1000, _idx.Score("srv", "db", "dbo", "Hot"));
            Assert.AreEqual(333, _idx.Score("srv", "db", "dbo", "Cold"));
            Assert.AreEqual(0, _idx.Score("srv", "db", "dbo", "Absent"));
            Assert.AreEqual(0, _idx.Score("other", "db", "dbo", "Hot"), "server 参与 key");
        }

        [Test]
        public void Score_FailureWeight()
        {
            _idx.Observe("SELECT * FROM dbo.Ok", "srv", "db", true);
            _idx.Observe("SELECT * FROM dbo.Fail", "srv", "db", false);
            Assert.AreEqual(400, _idx.Score("srv", "db", "dbo", "Fail"), "失败权重 0.4");
        }

        [Test]
        public void Score_DecaysWithAge()
        {
            _idx.ObserveAt("SELECT * FROM dbo.Old", "srv", "db", true, DateTime.UtcNow.AddDays(-14));
            _idx.Observe("SELECT * FROM dbo.New", "srv", "db", true);
            int old = _idx.Score("srv", "db", "dbo", "Old");
            Assert.That(old, Is.InRange(490, 510), "14 天半衰=0.5（归一化后约 500）");
        }

        [Test]
        public void Rebuild_UserOnly_NonCancelled()
        {
            _idx.LoadForTests(new[]
            {
                new SqlHistoryEntry { Sql = "SELECT * FROM dbo.Ok", Server = "srv", Database = "db", Source = SqlHistorySource.User, Status = SqlHistoryStatus.Ok, ExecutedAtUtc = DateTime.UtcNow },
                new SqlHistoryEntry { Sql = "SELECT * FROM dbo.AiOnly", Server = "srv", Database = "db", Source = SqlHistorySource.Ai, Status = SqlHistoryStatus.Ok, ExecutedAtUtc = DateTime.UtcNow },
                new SqlHistoryEntry { Sql = "SELECT * FROM dbo.Cancelled", Server = "srv", Database = "db", Source = SqlHistorySource.User, Status = SqlHistoryStatus.Cancelled, ExecutedAtUtc = DateTime.UtcNow },
                new SqlHistoryEntry { Sql = "SELECT * FROM dbo.Failed", Server = "srv", Database = "db", Source = SqlHistorySource.User, Status = SqlHistoryStatus.Fail, ExecutedAtUtc = DateTime.UtcNow },
            });
            Assert.AreEqual(1000, _idx.Score("srv", "db", "dbo", "Ok"));
            Assert.AreEqual(0, _idx.Score("srv", "db", "dbo", "AiOnly"), "Ai 来源不计");
            Assert.AreEqual(0, _idx.Score("srv", "db", "dbo", "Cancelled"), "取消不计");
            Assert.AreEqual(400, _idx.Score("srv", "db", "dbo", "Failed"));
        }

        [Test]
        public void Reset_ClearsEverything()
        {
            _idx.Observe("SELECT * FROM dbo.T", "srv", "db", true);
            Assert.AreNotEqual(0, _idx.Score("srv", "db", "dbo", "T"));
            _idx.ResetForTests();
            Assert.AreEqual(0, _idx.Score("srv", "db", "dbo", "T"));
        }

        [Test]
        public void Scan_LongSqlCappedAt4000Chars()
        {
            var filler = new string('x', 4200);
            var names = Names("SELECT '" + filler + "' FROM dbo.AfterCap");
            CollectionAssert.DoesNotContain(names, "dbo.AfterCap", "4K 帽外不扫描");
        }
    }
}

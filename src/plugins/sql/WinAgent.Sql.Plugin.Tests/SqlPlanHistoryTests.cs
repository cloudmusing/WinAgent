using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// S3（v4 §2.5）回归：QS 主查询 golden（按 query_id+plan_id 出行/微秒/UTC/@参数化）、
    /// 正常路径（树复用 SqlPlanFormatter）、2016- 降级、权限降级（库级 GRANT）、空结果三解释、
    /// 数据面透明行、十工具描述符。
    /// </summary>
    [TestFixture]
    public class SqlPlanHistoryTests
    {
        [SetUp]
        public void SetUp()
        {
            SqlPaneState.Default.Reset();
            SqlPaneState.Default.TestMarkConnected("srv", "db", "user");
            SqlMetaTools.TestQuery = null;
        }

        [TearDown]
        public void TearDown()
        {
            SqlMetaTools.TestQuery = null;
            SqlPaneState.Default.Reset();
        }

        private static SqlBatchResult Rows(params string[][] rows)
        {
            var set = new SqlResultSet();
            if (rows.Length > 0) set.Columns = Enumerable.Range(0, rows[0].Length).Select(i => "c" + i).ToList();
            foreach (var r in rows) set.Rows.Add(r.ToList());
            return new SqlBatchResult { Ok = true, Sets = new List<SqlResultSet> { set } };
        }

        [Test]
        public void QsTopSql_Golden_GroupByQueryPlanPair_Parameterized()
        {
            var sql = SqlPlanTools.QsTopSql(5);
            StringAssert.Contains("GROUP BY q.query_id, p.plan_id, t.query_sql_text", sql, "按 (query_id, plan_id) 出行（评审安全 P2）");
            StringAssert.Contains("SYSUTCDATETIME()", sql, "interval.start_time 为 UTC");
            StringAssert.Contains("@p1", sql, "hoursBack 参数化");
            StringAssert.Contains("TOP (5)", sql);
            Assert.IsFalse(sql.Contains("N'"), "无手拼字面量");
        }

        [Test]
        public void PlanHistory_OkPath_TreeAndDataFaceHeader()
        {
            SqlMetaTools.TestQuery = (sql, pars) =>
            {
                if (sql.Contains("GROUP BY q.query_id"))
                    return Rows(new[] { "10", "77", "SELECT * FROM dbo.t WHERE x=@a", "42", "250000", "2026-10-26 10:00:00" });
                if (sql.Contains("sys.query_store_plan"))
                    return Rows(new[] { "77",
                        "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
                        "<StmtSimple StatementText=\"SELECT 1\" StatementType=\"SELECT\" StatementSubTreeCost=\"0.5\">" +
                        "<QueryPlan><RelOp PhysicalOp=\"Clustered Index Seek\" EstimateRows=\"9\" TotalSubtreeCost=\"0.5\"><IndexScan/></RelOp>" +
                        "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>" });
                return new SqlBatchResult { Ok = true };
            };
            var outp = SqlPlanTools.PlanHistory(5, 24, 30, CancellationToken.None);
            StringAssert.Contains("query_id=10 plan_id=77", outp);
            StringAssert.Contains("exec×42", outp);
            StringAssert.Contains("avg=250.0ms", outp, "微秒→毫秒换算");
            StringAssert.Contains("全部会话的查询文本", outp, "数据面透明行（评审安全 P2）");
            StringAssert.Contains("Clustered Index Seek rows=9 cost=0.5 (100.0%)", outp, "计划树复用 formatter");
        }

        [Test]
        public void PlanHistory_2016Minus_Degrade()
        {
            SqlMetaTools.TestQuery = (sql, pars) =>
                new SqlBatchResult { Ok = false, Error = "SQL 错误 208: 对象名 'sys.query_store_query' 无效" };
            var outp = SqlPlanTools.PlanHistory(5, 24, 30, CancellationToken.None);
            StringAssert.Contains("不支持 Query Store", outp);
            StringAssert.Contains("sql_explain_plan", outp, "替代路径");
        }

        [Test]
        public void PlanHistory_PermissionDegrade_DatabaseLevelGrant()
        {
            SqlMetaTools.TestQuery = (sql, pars) =>
                new SqlBatchResult { Ok = false, Error = "SQL 错误 300: VIEW DATABASE STATE 权限被拒绝" };
            var outp = SqlPlanTools.PlanHistory(5, 24, 30, CancellationToken.None);
            StringAssert.Contains("GRANT VIEW DATABASE STATE ON DATABASE::db", outp, "库级精确 GRANT");
        }

        [Test]
        public void PlanHistory_Empty_TrifoldExplanation()
        {
            SqlMetaTools.TestQuery = (sql, pars) => new SqlBatchResult { Ok = true };
            var outp = SqlPlanTools.PlanHistory(5, 24, 30, CancellationToken.None);
            StringAssert.Contains("三种解释", outp);
            StringAssert.Contains("QUERY_STORE", outp);
            StringAssert.Contains("写操作留给用户", outp, "不替用户 ALTER DATABASE");
        }

        [Test]
        public void Plugin_TenTools_PlanHistoryPresent()
        {
            var p = new SqlPlugin();
            p.Initialize(null);
            var tools = p.GetTools();
            Assert.AreEqual(18, tools.Count, "八+S3 plan_history+result_page=十，+2026-10-28 编辑器行级两只=十二，+2026-11-04 面板所见读取两只=十四，+2026-11-08 页签命令三只=十七，+2026-11-11 断线重连=十八");
            var h = tools.First(t => t.Name == "sql_plan_history");
            Assert.IsFalse(h.NeedsWrite);
            Assert.IsTrue(h.RunsOffSta);
            Assert.IsFalse(h.ExcludeFromSubAgents);
            Assert.AreEqual(60, h.TimeoutSeconds);
            StringAssert.Contains("hoursBack", h.ParametersSchemaJson);
        }
    }
}

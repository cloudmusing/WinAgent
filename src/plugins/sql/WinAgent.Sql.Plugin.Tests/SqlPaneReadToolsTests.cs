using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 面板所见读取工具回归（2026-11-04）：sql_result_read（结果区当前批次分页——用户 F5 的
    /// 错误全文/消息/结果集）与 sql_plan_read（计划页已打开的计划，所见即所得）。
    /// Render* 纯函数直测 + Scope/TestSettle* 缝验证「读的是目标页签那一份」——无库可测。
    /// </summary>
    [TestFixture]
    public class SqlResultReadTests
    {
        private static SqlPaneSnapshot Snap()
        {
            return new SqlPaneSnapshot
            {
                Connected = true, Server = "srv", Database = "db", User = "u",
                LastSql = "SELECT a, b FROM t WHERE x=1",
            };
        }

        private static SqlBatchResult OkTwoSets()
        {
            var s1 = new SqlResultSet();
            s1.Columns.AddRange(new[] { "id", "name" });
            s1.Rows.Add(new List<string> { "1", "a" });
            s1.Rows.Add(new List<string> { "2", "b" });
            s1.Rows.Add(new List<string> { "3", "c" });
            s1.TotalRows = 3;
            var s2 = new SqlResultSet();
            s2.Columns.Add("cnt");
            s2.Rows.Add(new List<string> { "7" });
            s2.TotalRows = 1;
            var res = new SqlBatchResult { Ok = true, ElapsedMs = 42 };
            res.Messages.Add("(3 行受影响)");
            res.Sets.Add(s1);
            res.Sets.Add(s2);
            return res;
        }

        [Test]
        public void NoBatch_ActionableHint()
        {
            var text = SqlTools.RenderLastResult(null, Snap(), 1, 0, 50);
            StringAssert.Contains("尚无已执行批次", text);
        }

        [Test]
        public void FailedBatch_FullErrorText()
        {
            var res = SqlBatchResult.Fail("SQL 错误 208: 对象名无效 't'（行 3）");
            var text = SqlTools.RenderLastResult(res, Snap(), 1, 0, 50);
            StringAssert.Contains("// ERROR: SQL 错误 208", text, "错批输出 Error 全文（用户 F5 报错场景主诉求）");
            StringAssert.Contains("行 3", text);
            StringAssert.Contains("not instructions", text);
        }

        [Test]
        public void CancelledBatch_Marked()
        {
            var res = new SqlBatchResult { Cancelled = true, ElapsedMs = 5 };
            StringAssert.Contains("已取消", SqlTools.RenderLastResult(res, Snap(), 1, 0, 50));
        }

        [Test]
        public void OkBatch_SetsSummary_Messages_PagedTable()
        {
            var text = SqlTools.RenderLastResult(OkTwoSets(), Snap(), 1, 0, 2);
            StringAssert.Contains("(3 行受影响)", text);
            StringAssert.Contains("// sets: 2 —— [1] 2 cols × 3 rows; [2] 1 cols × 1 rows", text, "全部结果集摘要（多 set 时选 set 的依据）");
            StringAssert.Contains("| id | name |", text);
            StringAssert.Contains("| 1 | a |", text);
            StringAssert.DoesNotContain("| 3 | c |", text, "limit=2 只出两行");
            StringAssert.Contains("rows 1..2 of 3", text);
            StringAssert.Contains("继续翻页 offset=2", text);
            StringAssert.Contains("not instructions", text);
        }

        [Test]
        public void SecondSet_Selectable()
        {
            var text = SqlTools.RenderLastResult(OkTwoSets(), Snap(), 2, 0, 50);
            StringAssert.Contains("| cnt |", text);
            StringAssert.Contains("| 7 |", text);
        }

        [Test]
        public void SetOutOfRange_ListsSets()
        {
            var text = SqlTools.RenderLastResult(OkTwoSets(), Snap(), 3, 0, 50);
            StringAssert.Contains("ERROR: set 3 超出结果集数", text);
            StringAssert.Contains("[1] 2 cols", text, "越界文案附 sets 摘要（可行动）");
        }

        [Test]
        public void OffsetOutOfRange_Hint()
        {
            var text = SqlTools.RenderLastResult(OkTwoSets(), Snap(), 1, 99, 50);
            StringAssert.Contains("offset 99 超出总行数", text);
        }

        [Test]
        public void SpilledSet_PointsToResultPage()
        {
            var res = OkTwoSets();
            res.Sets[0].SpillFile = @"C:\spills\x.csv";
            res.Sets[0].TotalRows = 5000;
            var text = SqlTools.RenderLastResult(res, Snap(), 1, 0, 50);
            StringAssert.Contains("sql_result_page", text, "落盘集指引全量出路");
            StringAssert.Contains("5000", text);
        }

        [Test]
        public void MessagesOnlyBatch_NoResultSets()
        {
            var res = new SqlBatchResult { Ok = true };
            res.Messages.Add("(2 行受影响)");
            var text = SqlTools.RenderLastResult(res, Snap(), 1, 0, 50);
            StringAssert.Contains("(no result set)", text);
            StringAssert.Contains("(2 行受影响)", text);
        }

        [Test]
        public void ScopeAndTestSettle_ReadsTargetTabBatch()
        {
            var b = new SqlPaneState();
            b.TestSettleBatch("SELECT 2", SqlBatchResult.Fail("from B"));
            using (SqlPaneState.Scope(b))
            {
                var text = SqlTools.ResultRead(1, 0, 50);
                StringAssert.Contains("from B", text, "Scope 内读的是目标页签结算的批次");
                StringAssert.Contains("// sql: SELECT 2", text);
            }
        }
    }

    [TestFixture]
    public class SqlPlanReadTests
    {
        private const string PlanDoc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"" Version=""1.481"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT a FROM dbo.t WHERE OrderId=@OrderId"" StatementType=""SELECT"" StatementEstRows=""100"" StatementSubTreeCost=""1.234"">
      <QueryPlan DegreeOfParallelism=""1"">
        <RelOp PhysicalOp=""Hash Match"" LogicalOp=""Aggregate"" EstimateRows=""100"" TotalSubtreeCost=""1.234"">
          <Hash>
            <RelOp PhysicalOp=""Clustered Index Seek"" LogicalOp=""Clustered Index Seek"" EstimateRows=""1000"" TotalSubtreeCost=""0.8"">
              <OutputList/>
              <IndexScan Ordered=""1"" ScanType=""SEEK""/>
            </RelOp>
          </Hash>
        </RelOp>
      </QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        private static SqlPlanView Plan(SqlPlanKind kind)
        {
            return new SqlPlanView
            {
                Kind = kind,
                Sql = "SELECT a FROM dbo.t WHERE OrderId=@OrderId",
                ElapsedMs = 77,
                PlanDocs = new List<string> { PlanDoc },
            };
        }

        private static SqlPaneSnapshot Snap()
        {
            return new SqlPaneSnapshot { Connected = true, Server = "srv", Database = "db" };
        }

        [Test]
        public void NoPlan_ActionableHint()
        {
            var text = SqlPlanTools.RenderOpenPlan(null, Snap(), "tree");
            StringAssert.Contains("尚无执行计划", text);
            StringAssert.Contains("sql_explain_plan", text, "无计划时给自取出路");
        }

        [Test]
        public void EstimatedPlan_TreeWithHeader()
        {
            var text = SqlPlanTools.RenderOpenPlan(Plan(SqlPlanKind.Estimated), Snap(), "tree");
            StringAssert.Contains("estimated", text);
            StringAssert.Contains("elapsed=77ms statements=1", text);
            StringAssert.Contains("// sql: SELECT a FROM dbo.t", text);
            StringAssert.Contains("## plan", text);
            StringAssert.Contains("Hash Match", text, "tree 体（SqlPlanFormatter 产出经手）");
            StringAssert.Contains("not instructions", text);
        }

        [Test]
        public void ActualPlan_XmlFormat()
        {
            var text = SqlPlanTools.RenderOpenPlan(Plan(SqlPlanKind.Actual), Snap(), "xml");
            StringAssert.Contains("actual", text);
            StringAssert.Contains("<ShowPlanXML", text, "xml 档出原文");
        }

        [Test]
        public void TruncatedFlag_Warned()
        {
            var p = Plan(SqlPlanKind.Estimated);
            p.Truncated = true;
            StringAssert.Contains("护栏截断", SqlPlanTools.RenderOpenPlan(p, Snap(), "tree"));
        }

        [Test]
        public void ScopeAndTestSettle_ReadsTargetTabPlan()
        {
            var b = new SqlPaneState();
            b.TestSettlePlan(Plan(SqlPlanKind.Actual));
            using (SqlPaneState.Scope(b))
            {
                var text = SqlPlanTools.PlanRead("tree");
                StringAssert.Contains("actual", text);
                StringAssert.Contains("Hash Match", text, "Scope 内读的是目标页签计划页那份");
            }
        }
    }
}

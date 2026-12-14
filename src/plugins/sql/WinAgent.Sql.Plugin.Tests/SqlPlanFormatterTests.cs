using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// ShowPlanXML 解析与树格式化回归（三期 v3 §6/§9）：手造最小样本（预估含 MissingIndexes+
    /// 参数嗅探、实际含 act 行+多文档、病态非 XML、算子帽砍枝、命名空间前缀漂移、字符帽）。
    /// 样本以 learn 文档样例为蓝本手造，不落仓文件（评审 UI P2：无文件型测试资源先例）。
    /// </summary>
    [TestFixture]
    public class SqlPlanFormatterTests
    {
        private const string EstimatedDoc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"" Version=""1.481"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT a FROM dbo.t WHERE OrderId=@OrderId AND Qty&gt;@Qty"" StatementType=""SELECT"" StatementEstRows=""100"" StatementSubTreeCost=""1.234"">
      <QueryPlan DegreeOfParallelism=""1"">
        <MemoryGrantInfo GrantedMemory=""1024""/>
        <MissingIndexes>
          <MissingIndexGroup Impact=""95.53"">
            <MissingIndex Database=""[db]"" Schema=""[dbo]"" Table=""[t]"">
              <ColumnGroup Usage=""EQUALITY""><Column Name=""[OrderId]""/></ColumnGroup>
              <ColumnGroup Usage=""INEQUALITY""><Column Name=""[Qty]""/></ColumnGroup>
              <ColumnGroup Usage=""INCLUDE""><Column Name=""[a]""/></ColumnGroup>
            </MissingIndex>
          </MissingIndexGroup>
        </MissingIndexes>
        <ParameterList>
          <ColumnReference Column=""@OrderId"" ParameterCompiledValue=""(123)"" ParameterRuntimeValue=""(456)""/>
        </ParameterList>
        <RelOp PhysicalOp=""Hash Match"" LogicalOp=""Aggregate"" EstimateRows=""100"" EstimateExecutions=""1"" TotalSubtreeCost=""1.234"" AvgRowSize=""26"">
          <OutputList/>
          <Hash>
            <RelOp PhysicalOp=""Clustered Index Seek"" LogicalOp=""Clustered Index Seek"" EstimateRows=""1000"" EstimateExecutions=""1"" TotalSubtreeCost=""0.8"" AvgRowSize=""20"">
              <OutputList/>
              <IndexScan Ordered=""1"" ScanType=""SEEK""/>
            </RelOp>
            <RelOp PhysicalOp=""Table Scan"" LogicalOp=""Table Scan"" EstimateRows=""50"" TotalSubtreeCost=""0.1"" AvgRowSize=""15"">
              <OutputList/>
              <TableScan>
                <Warnings><ColumnsWithNoStatistics><ColumnReference Column=""[b]""/></ColumnsWithNoStatistics></Warnings>
              </TableScan>
            </RelOp>
          </Hash>
        </RelOp>
      </QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        private const string ActualDoc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"" Version=""1.481"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT 1 AS probe"" StatementType=""SELECT"" StatementEstRows=""1"" StatementSubTreeCost=""0.003"">
      <QueryPlan>
        <RelOp PhysicalOp=""Compute Scalar"" LogicalOp=""Compute Scalar"" EstimateRows=""1"" TotalSubtreeCost=""0.003"">
          <ComputeScalar>
            <RelOp PhysicalOp=""Constant Scan"" LogicalOp=""Constant Scan"" EstimateRows=""1"" TotalSubtreeCost=""0.003"">
              <ConstantScan>
                <RunTimeInformation>
                  <RunTimeCountersPerThread Thread=""0"" ActualRows=""1"" ActualExecutions=""1""/>
                </RunTimeInformation>
              </ConstantScan>
            </RelOp>
          </ComputeScalar>
        </RelOp>
      </QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        [Test]
        public void Estimated_Tree_Operators_CostPct_MissingIndex_ParamSniff()
        {
            var text = SqlPlanFormatter.Format(new[] { EstimatedDoc }, actual: false);

            StringAssert.Contains("stmt 1 SELECT", text);
            StringAssert.Contains("est_rows=100", text);
            StringAssert.Contains("text: SELECT a FROM dbo.t WHERE", text);
            StringAssert.Contains("Hash Match rows=100 cost=1.234 (100.0%)", text, "根算子成本=100%");
            StringAssert.Contains("Clustered Index Seek rows=1000 cost=0.8 (64.8%)", text, "子算子按根成本算百分比");
            StringAssert.Contains("Table Scan rows=50 cost=0.1 (8.1%)", text);
            StringAssert.Contains("missing index (impact 95.53)", text, "MissingIndexes 提炼");
            StringAssert.Contains("equality: OrderId", text);
            StringAssert.Contains("include: a", text);
            StringAssert.Contains("param @OrderId compiled=(123) runtime=(456)", text, "参数嗅探证据");
            StringAssert.Contains("memory grant: 1024 KB", text);
            StringAssert.Contains("ColumnsWithNoStatistics", text, "警告元素名上树");
            // 砍枝保贵：贵的 Clustered Index Seek 先于便宜的 Table Scan 出现
            Assert.Less(text.IndexOf("Clustered Index Seek"), text.IndexOf("Table Scan"), "子算子按子树成本降序");
        }

        [Test]
        public void Estimated_WarningOnNestedOperator_Present()
        {
            var text = SqlPlanFormatter.Format(new[] { EstimatedDoc }, actual: false);
            StringAssert.Contains("⚠", text);
        }

        [Test]
        public void Actual_ActRows_Shown()
        {
            var text = SqlPlanFormatter.Format(new[] { ActualDoc }, actual: true);
            StringAssert.Contains("Constant Scan rows=1 act=1", text, "实际计划带 act= 实际行数");
        }

        [Test]
        public void MultiDoc_EachStatementNumbered()
        {
            var text = SqlPlanFormatter.Format(new[] { EstimatedDoc, ActualDoc }, actual: true);
            StringAssert.Contains("stmt 1 SELECT", text);
            StringAssert.Contains("stmt 2 SELECT", text, "多文档逐语句连续编号");
        }

        [Test]
        public void GarbageDoc_FallsBackToRawExcerpt()
        {
            var text = SqlPlanFormatter.Format(new[] { "<<<not xml at all>>>" }, actual: false);
            StringAssert.Contains("解析失败", text);
            StringAssert.Contains("<<<not xml at all>>>", text, "降级原文前 2KB");
        }

        [Test]
        public void NamespacePrefixDrift_StillParsesByLocalName()
        {
            // 同结构换前缀+换命名空间 URI（版本间前缀漂移防御——LocalName 匹配）
            var doc = EstimatedDoc.Replace("xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"",
                "xmlns:sp=\"http://schemas.microsoft.com/sqlserver/2012/07/showplan\"")
                .Replace("<ShowPlanXML ", "<sp:ShowPlanXML ")
                .Replace("</ShowPlanXML>", "</sp:ShowPlanXML>");
            // 其余元素留在默认 ns —— 构造一个最小化双前缀样本更稳：
            var minimal = "<sp:ShowPlanXML xmlns:sp=\"http://x/2012\"><BatchSequence><Batch><Statements>" +
                "<StmtSimple StatementText=\"SELECT 1\" StatementType=\"SELECT\" StatementSubTreeCost=\"0.5\">" +
                "<QueryPlan><RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"1\" TotalSubtreeCost=\"0.5\"><TableScan/></RelOp>" +
                "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></sp:ShowPlanXML>";
            var text = SqlPlanFormatter.Format(new[] { minimal }, actual: false);
            StringAssert.Contains("Table Scan rows=1 cost=0.5 (100.0%)", text);
        }

        [Test]
        public void OperatorCap_SkipsCheap_CountsSkipped()
        {
            var doc = MakeWideDoc(100);
            var text = SqlPlanFormatter.Format(new[] { doc }, actual: false, maxChars: 100 * 1024, maxOperators: 60);
            StringAssert.Contains("算子因预算截断", text);
            var opLines = CountOperatorLines(text);
            Assert.LessOrEqual(opLines, 60, "算子行数不得超帽");
        }

        [Test]
        public void CharCap_TruncatesHonestly()
        {
            var doc = MakeWideDoc(50);
            var text = SqlPlanFormatter.Format(new[] { doc }, actual: false, maxChars: 2000, maxOperators: 60);
            Assert.LessOrEqual(text.Length, 2600, "字符帽生效（含截断标注余量）");
            StringAssert.Contains("已截断", text);
        }

        [Test]
        public void DefaultBudgets_RealPlanSized()
        {
            // 2026-10-27 用户实录：真实 ERP 并行计划数百算子——默认 60/20KB 太小仍被截断；
            // 防回退钉：默认帽 ≥400 算子 / ≥40KB（显式传参的用例不受影响）。
            Assert.GreaterOrEqual(SqlPlanFormatter.TreeMaxOperators, 400, "默认算子帽 ≥400");
            Assert.GreaterOrEqual(SqlPlanFormatter.TreeMaxChars, 40 * 1024, "默认字符帽 ≥40KB");
        }

        [Test]
        public void FormatXml_CapsAtLimit_Precise()
        {
            var big = new string('x', SqlPlanFormatter.XmlMaxChars + 5000);
            var text = SqlPlanFormatter.FormatXml(new[] { big }, maxChars: SqlPlanFormatter.XmlMaxChars);
            Assert.LessOrEqual(text.Length, SqlPlanFormatter.XmlMaxChars + 200, "60KB 帽+截断标注");
            StringAssert.Contains("已截断", text);
        }

        // ── 样本工厂 ──

        private static string MakeWideDoc(int leaves)
        {
            var sb = new StringBuilder();
            sb.Append("<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>");
            sb.Append("<StmtSimple StatementText=\"SELECT wide\" StatementType=\"SELECT\" StatementSubTreeCost=\"100\">");
            sb.Append("<QueryPlan><RelOp PhysicalOp=\"Hash Match\" EstimateRows=\"1\" TotalSubtreeCost=\"100\"><Hash>");
            for (int i = 0; i < leaves; i++)
            {
                sb.Append("<RelOp PhysicalOp=\"Table Scan").Append(i).Append("\" EstimateRows=\"1\" TotalSubtreeCost=\"")
                  .Append((i + 1).ToString("0.0")).Append("\"><TableScan/></RelOp>");
            }
            sb.Append("</Hash></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>");
            return sb.ToString();
        }

        private static int CountOperatorLines(string text)
        {
            return text.Split('\n').Count(l => l.TrimStart().StartsWith("Table Scan", StringComparison.Ordinal));
        }

        // ── MemoryGrantInfo 兄弟元数据回归（2026-10-27 用户实录：树只剩 Parallelism→Sort）──
        // 2014+ showplan 给内存密集算子（Sort/Hash）的 RelOp 加 <MemoryGrantInfo> 子元素，
        // 位置在算子元素之前——OperatorElement 若不跳过会把它误当算子元素→子树断头。

        private const string ParallelSortDoc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT a FROM dbo.t ORDER BY a"" StatementType=""SELECT"">
      <QueryPlan>
        <RelOp PhysicalOp=""Parallelism"" LogicalOp=""Gather Streams"" EstimateRows=""100"" TotalSubtreeCost=""3"">
          <RunTimeInformation><RunTimeCountersPerThread Thread=""0"" ActualRows=""100"" ActualExecutions=""1""/></RunTimeInformation>
          <Parallel>
            <RelOp PhysicalOp=""Sort"" LogicalOp=""Sort"" EstimateRows=""100"" TotalSubtreeCost=""2.8"">
              <OutputList><ColumnReference Column=""a""/></OutputList>
              <MemoryGrantInfo SerialDesiredMemory=""4096"" SerialRequiredMemory=""2048""/>
              <RunTimeInformation><RunTimeCountersPerThread Thread=""0"" ActualRows=""100"" ActualExecutions=""1""/></RunTimeInformation>
              <Sort Distinct=""false"">
                <RelOp PhysicalOp=""Clustered Index Scan"" EstimateRows=""100"" TotalSubtreeCost=""1.2"">
                  <IndexScan><Object Database=""[db]"" Schema=""[dbo]"" Table=""[t]"" Index=""[PK_t]""/></IndexScan>
                </RelOp>
              </Sort>
            </RelOp>
          </Parallel>
        </RelOp>
      </QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        [Test]
        public void MemoryGrantInfoSibling_TreeNotSevered()
        {
            var text = SqlPlanFormatter.Format(new[] { ParallelSortDoc }, true);
            StringAssert.Contains("Parallelism", text);
            StringAssert.Contains("Sort", text);
            StringAssert.Contains("Clustered Index Scan", text, "Sort 前的 MemoryGrantInfo 不得断头——孙子算子必须在场");
            StringAssert.Contains("act=100", text, "RunTimeInformation 在 MemoryGrantInfo 之后仍要跳过");
        }
    }
}

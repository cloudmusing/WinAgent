using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 图形计划回归（2026-11-02 用户裁定：按 VS Code mssql 插件源码完全复刻——推翻同日早前
    /// SSMS 裁定）：布局=azdataGraph 移植（根=SELECT 语句节点在最左、子向右、frontier 纵向堆叠、
    /// 兄弟按文档序）、成本口径（Cost=subtree−Σ子）、行数串、警告徽章、帽砍枝、控件 STA 冒烟。
    /// </summary>
    [TestFixture]
    public class SqlPlanGraphTests
    {
        private const string Doc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT a FROM t JOIN u ON t.id=u.id WHERE u.x&gt;1"" StatementType=""SELECT"" StatementSubTreeCost=""2.0"">
      <QueryPlan>
        <RelOp PhysicalOp=""Hash Match"" EstimateRows=""100"" TotalSubtreeCost=""2.0"">
          <Hash>
            <RelOp PhysicalOp=""Clustered Index Scan cheap"" EstimateRows=""10"" TotalSubtreeCost=""0.3"">
              <IndexScan><RunTimeInformation><RunTimeCountersPerThread Thread=""0"" ActualRows=""9""/></RunTimeInformation></IndexScan>
            </RelOp>
            <RelOp PhysicalOp=""Table Scan expensive"" EstimateRows=""5"" TotalSubtreeCost=""1.2"">
              <TableScan>
                <Warnings><ColumnsWithNoStatistics/></Warnings>
                <RunTimeInformation><RunTimeCountersPerThread Thread=""0"" ActualRows=""50""/></RunTimeInformation>
              </TableScan>
            </RelOp>
          </Hash>
        </RelOp>
      </QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        private static SqlPlanGraphModel Build() { return SqlPlanGraphModel.Build(new List<string> { Doc }); }

        [Test]
        public void Layout_StatementRootLeftmost_MssqlDirection()
        {
            var m = Build();
            Assert.AreEqual(4, m.Nodes.Count, "SELECT 语句根节点 + Hash + 两扫描");
            var root = m.Nodes.Single(n => n.Label == "SELECT");
            // mssql：语句根节点在最左（X=GraphPadding=25），所有算子在其右
            Assert.AreEqual(25.0, root.X, 0.001, "根 X=GRAPH_PADDING 25（setX(root, 25, 0)）");
            Assert.IsTrue(m.Nodes.All(o => o.X >= root.X - 0.001), "语句根最左（mssql 左→右布局）");
            Assert.AreEqual(SqlPlanOpIcon.Result, root.Icon, "语句根=result 图标（Statements 表）");
            var hash = m.Nodes.Single(n => n.Label == "Hash Match");
            Assert.AreEqual(1, root.ChildIds.Count, "语句根唯一子=顶层算子");
            Assert.AreEqual(hash.Id, root.ChildIds[0]);
            Assert.Greater(hash.X, root.X, "算子在语句根右侧");
            // 文档序堆叠：XML 里 cheap 在前=在上（frontier 按子序推进）
            var kids = hash.ChildIds.Select(id => m.Nodes[id]).ToList();
            Assert.AreEqual(2, kids.Count);
            var exp = kids.Single(k => k.Label.Contains("expensive"));
            var cheap = kids.Single(k => k.Label.Contains("cheap"));
            Assert.Less(cheap.Y, exp.Y, "XML 文档序：cheap 在上");
            Assert.GreaterOrEqual(exp.Y - cheap.Y, 105 - 0.01, "兄弟间距 ≥ MIN_ROW_SPACING 105");
            Assert.Greater(m.Width, 0);
            Assert.Greater(m.Height, 0);
        }

        [Test]
        public void Layout_DeepSiblingSubtrees_NoOverlap()
        {
            // 两棵深子树作兄弟：frontier 保证后放子树整体在前一棵占用之下
            var doc = "<ShowPlanXML xmlns=\"http://x\"><BatchSequence><Batch><Statements><StmtSimple StatementType=\"SELECT\"><QueryPlan>" +
                "<RelOp PhysicalOp=\"Nested Loops\" EstimateRows=\"1\" TotalSubtreeCost=\"10\"><NestedLoops>" +
                "<RelOp PhysicalOp=\"Sort A1\" EstimateRows=\"1\" TotalSubtreeCost=\"5\"><Sort>" +
                "<RelOp PhysicalOp=\"Table Scan A1a\" EstimateRows=\"1\" TotalSubtreeCost=\"1\"><TableScan/></RelOp>" +
                "<RelOp PhysicalOp=\"Table Scan A1b\" EstimateRows=\"1\" TotalSubtreeCost=\"1\"><TableScan/></RelOp>" +
                "</Sort></RelOp>" +
                "<RelOp PhysicalOp=\"Sort B1\" EstimateRows=\"1\" TotalSubtreeCost=\"5\"><Sort>" +
                "<RelOp PhysicalOp=\"Table Scan B1a\" EstimateRows=\"1\" TotalSubtreeCost=\"1\"><TableScan/></RelOp>" +
                "<RelOp PhysicalOp=\"Table Scan B1b\" EstimateRows=\"1\" TotalSubtreeCost=\"1\"><TableScan/></RelOp>" +
                "</Sort></RelOp>" +
                "</NestedLoops></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
            var m = SqlPlanGraphModel.Build(new List<string> { doc });
            var byName = m.Nodes.ToDictionary(n => n.Label, n => n);
            Assert.Less(byName["Table Scan A1a"].Y, byName["Table Scan A1b"].Y, "A 层内文档序");
            Assert.GreaterOrEqual(byName["Sort B1"].Y, byName["Table Scan A1b"].Y,
                "B 子树顶不低于 A 子树末子（frontier.getY(最深子层) 保证跨子树不叠）");
            Assert.Less(byName["Table Scan B1a"].Y, byName["Table Scan B1b"].Y, "B 层内文档序");
            Assert.Greater(byName["Sort B1"].X, byName["SELECT"].X, "子向右展开");
        }

        [Test]
        public void Costs_StsFormula()
        {
            var m = Build();
            var root = m.Nodes.Single(n => n.Label == "SELECT");
            Assert.AreEqual(2.0, root.SubtreeCost, 0.0001, "语句根 subtree=StatementSubTreeCost");
            var hash = m.Nodes.Single(n => n.Label == "Hash Match");
            Assert.AreEqual(0.5, hash.Cost, 0.0001, "Hash Cost=2.0−(0.3+1.2)（subtree−Σ子）");
            var exp = m.Nodes.Single(n => n.Label.Contains("expensive"));
            Assert.AreEqual(1.2, exp.Cost, 0.0001, "叶子 Cost=subtree");
            // RelativeCost 相对语句根 subtree（Hash 0.5/2.0=25%；expensive 1.2/2.0=60%）
            Assert.AreEqual(0.25, hash.RelativeCost, 0.001);
            Assert.AreEqual(0.60, exp.RelativeCost, 0.001);
        }

        [Test]
        public void RowCountDisplayString_ActualWins_EstTimesExecs()
        {
            var m = Build();
            // 有实际值：直接用实际（9 / 50）
            Assert.AreEqual("9", m.Nodes.Single(n => n.Label.Contains("cheap")).RowCountDisplayString);
            Assert.AreEqual("50", m.Nodes.Single(n => n.Label.Contains("expensive")).RowCountDisplayString);
            // 无实际值：est（execs 缺省不乘）；有 execs 乘后取整
            var doc = "<ShowPlanXML xmlns=\"http://x\"><BatchSequence><Batch><Statements><StmtSimple StatementType=\"SELECT\"><QueryPlan>" +
                "<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"2.4\" EstimateRebinds=\"2\" EstimateRewinds=\"1\" TotalSubtreeCost=\"1\"><TableScan/></RelOp>" +
                "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
            var m2 = SqlPlanGraphModel.Build(new List<string> { doc });
            var scan = m2.Nodes.Single(n => n.Label == "Table Scan");
            Assert.AreEqual(4.0, scan.EstimateExecutions.Value, 0.001, "execs=rebinds(2)+rewinds(1)+1");
            Assert.AreEqual("10", scan.RowCountDisplayString, "round(2.4×4)=10");
        }

        [Test]
        public void WarningsBadge_Carried()
        {
            var m = Build();
            var exp = m.Nodes.Single(n => n.Label.Contains("expensive"));
            Assert.IsTrue(exp.HasWarnings);
            Assert.AreEqual(1, exp.Badges.Count);
            Assert.AreEqual(SqlPlanBadgeType.Warning, exp.Badges[0].Type);
            Assert.AreEqual("Warnings", exp.Badges[0].Tooltip, "mssql 徽章 tooltip 原文");
            Assert.AreEqual(0, m.Nodes.Single(n => n.Label == "Hash Match").Badges.Count);
        }

        [Test]
        public void GarbageDoc_EmptyModelNotThrow()
        {
            var m = SqlPlanGraphModel.Build(new List<string> { "<<<" });
            Assert.AreEqual(0, m.Nodes.Count);
        }

        [Test]
        public void MemoryGrantInfoSibling_GraphNotSevered()
        {
            // 2014+ showplan：内存密集算子 RelOp 下 <MemoryGrantInfo> 先于算子元素——OpEl 跳过防断头
            var doc = "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
                "<StmtSimple StatementType=\"SELECT\"><QueryPlan>" +
                "<RelOp PhysicalOp=\"Parallelism\" EstimateRows=\"100\" TotalSubtreeCost=\"3\">" +
                "<Parallel>" +
                "<RelOp PhysicalOp=\"Sort\" EstimateRows=\"100\" TotalSubtreeCost=\"2.8\">" +
                "<OutputList/>" +
                "<MemoryGrantInfo SerialDesiredMemory=\"4096\"/>" +
                "<Sort>" +
                "<RelOp PhysicalOp=\"Clustered Index Scan\" EstimateRows=\"100\" TotalSubtreeCost=\"1.2\">" +
                "<IndexScan><Object Database=\"[db]\" Schema=\"[dbo]\" Table=\"[t]\" Index=\"[PK_t]\"/></IndexScan>" +
                "</RelOp></Sort></RelOp>" +
                "</Parallel></RelOp>" +
                "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
            var m = SqlPlanGraphModel.Build(new List<string> { doc });
            Assert.AreEqual(4, m.Nodes.Count, "SELECT+Parallelism+Sort+Scan 四节点");
            Assert.AreEqual(3, m.Edges.Count);
            var scan = m.Nodes.Single(n => n.Label == "Clustered Index Scan");
            Assert.AreEqual(1, scan.NameLines.Count(n2 => n2.Contains("PK_t")), "对象行在场");
            StringAssert.Contains("[t].[PK_t]", scan.NameLines[1], "对象行=[表].[索引]（mssql 不带库/模式/别名）");
        }

        [Test]
        public void MemoryFractionsSibling_SortSubtreeNotSevered()
        {
            // 2026-11-09 用户 Query 4 实录「sort 节点之前的树没有显示」：真实 showplan 里 Sort 的
            // RelOp 下 <MemoryFractions> 位于算子元素之前（xsd RelOpType 序列 OutputList/Warnings/
            // MemoryFractions/算子）——OpEl 若把它当算子元素，Sort 被判成叶子，下游整棵子树不建，
            // 图里只剩到 Sort 为止的一条链（截图 Sort 之后全空、连折叠钮都没有）
            var doc = "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
                "<StmtSimple StatementText=\"select a.fGoodsID into #t from t\" StatementType=\"SELECT\" StatementSubTreeCost=\"4\"><QueryPlan>" +
                "<RelOp PhysicalOp=\"Parallelism\" EstimateRows=\"44700\" TotalSubtreeCost=\"4\"><Parallel>" +
                "<RelOp PhysicalOp=\"Sort\" EstimateRows=\"44700\" TotalSubtreeCost=\"3.5\">" +
                "<OutputList/>" +
                "<MemoryFractions Input=\"1\" Output=\"1\"/>" +
                "<Sort Distinct=\"false\">" +
                "<RelOp PhysicalOp=\"Nested Loops\" EstimateRows=\"44700\" TotalSubtreeCost=\"3\"><NestedLoops>" +
                "<RelOp PhysicalOp=\"Clustered Index Scan\" EstimateRows=\"1000\" TotalSubtreeCost=\"1\">" +
                "<IndexScan><Object Database=\"[db]\" Schema=\"[dbo]\" Table=\"[t_BOMM_GoodsMst]\" Index=\"[PK_GoodsMst]\"/></IndexScan>" +
                "</RelOp>" +
                "<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"44700\" TotalSubtreeCost=\"2\"><TableScan/></RelOp>" +
                "</NestedLoops></RelOp>" +
                "</Sort></RelOp>" +
                "</Parallel></RelOp>" +
                "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
            var m = SqlPlanGraphModel.Build(new List<string> { doc });
            Assert.AreEqual(6, m.Nodes.Count, "SELECT+Parallelism+Sort+Nested Loops+两扫描六节点（断树时只剩 3）");
            Assert.AreEqual(5, m.Edges.Count);
            var sort = m.Nodes.Single(n => n.Label == "Sort");
            Assert.IsTrue(sort.HasChildren, "Sort 不是叶子——MemoryFractions 是 RelOp 级子元素，不是算子元素");
            var loops = m.Nodes.Single(n => n.Label == "Nested Loops");
            Assert.IsTrue(sort.ChildIds.Contains(loops.Id), "Nested Loops 挂在 Sort 下");
            var scan = m.Nodes.Single(n => n.Label == "Clustered Index Scan");
            StringAssert.Contains("[t_BOMM_GoodsMst].[PK_GoodsMst]", scan.NameLines[1], "下游对象行照常");
            Assert.IsTrue(sort.Properties.Any(p => p.Name == "Distinct"), "算子元素属性（Distinct）取自 <Sort>，不是 <MemoryFractions>");
            Assert.IsTrue(sort.Properties.Any(p => p.Name == "Memory Fractions"), "MemoryFractions 仍作为 RelOp 级属性入袋");
        }

        [Test]
        public void NodeCap_Truncated()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("<ShowPlanXML xmlns=\"http://x\"><BatchSequence><Batch><Statements><StmtSimple StatementType=\"SELECT\"><QueryPlan>");
            sb.Append("<RelOp PhysicalOp=\"Root\" EstimateRows=\"1\" TotalSubtreeCost=\"1000\"><Hash>");
            for (int i = 0; i < 300; i++)
                sb.Append("<RelOp PhysicalOp=\"N").Append(i).Append("\" EstimateRows=\"1\" TotalSubtreeCost=\"1\"><TableScan/></RelOp>");
            sb.Append("</Hash></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>");
            var m = SqlPlanGraphModel.Build(new List<string> { sb.ToString() });
            Assert.LessOrEqual(m.Nodes.Count, SqlPlanGraphModel.NodeCap + 1, "帽内（根+帽子节点）");
            Assert.IsTrue(m.Truncated, "砍枝如实标注");
        }
    }

    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPlanGraphUiTests
    {
        private const string SmokeDoc =
            "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
            "<StmtSimple StatementText=\"SELECT t.id FROM t WHERE t.x &gt; 1\" StatementType=\"SELECT\"><QueryPlan><RelOp PhysicalOp=\"Hash Match\" EstimateRows=\"10\" TotalSubtreeCost=\"2\">" +
            "<Hash><RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"5\" TotalSubtreeCost=\"0.5\"><TableScan/></RelOp>" +
            "<RelOp PhysicalOp=\"Index Seek\" EstimateRows=\"8\" TotalSubtreeCost=\"1.0\"><IndexScan/></RelOp>" +
            "</Hash></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";

        /// <summary>多行语句原文 + 空算子：头部卡片测试用。</summary>
        private const string MultiLineQueryDoc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT a FROM t&#xD;&#xA;WHERE a = 'x'"" StatementType=""SELECT"" StatementSubTreeCost=""1.0"">
      <QueryPlan>
        <RelOp PhysicalOp=""Table Scan"" EstimateRows=""5"" TotalSubtreeCost=""1.0"" NodeId=""0"">
          <TableScan><Object Database=""[db]"" Schema=""[dbo]"" Table=""[t]""/></TableScan>
        </RelOp>
      </QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        /// <summary>长表名/索引名 + 分叉：节点排版与列距对齐 mssql 用（同用户实际计划的形状）。</summary>
        private const string WideDoc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT 1"" StatementType=""SELECT"" StatementSubTreeCost=""2.0"">
      <QueryPlan>
        <RelOp PhysicalOp=""Nested Loops"" LogicalOp=""Inner Join"" EstimateRows=""100"" TotalSubtreeCost=""2.0"" NodeId=""0"">
          <NestedLoops>
            <RelOp PhysicalOp=""Nested Loops"" LogicalOp=""Inner Join"" EstimateRows=""100"" TotalSubtreeCost=""1.6"" NodeId=""1"">
              <NestedLoops>
                <RelOp PhysicalOp=""Clustered Index Seek"" LogicalOp=""Clustered Index Seek"" EstimateRows=""10"" TotalSubtreeCost=""0.3"" NodeId=""3"">
                  <IndexScan Ordered=""1"" ScanType=""SEEK"">
                    <Object Database=""[db]"" Schema=""[dbo]"" Table=""[TPS_Employee]"" Index=""[PK_TPS_Employee]"" Alias=""[a]""/>
                  </IndexScan>
                </RelOp>
                <RelOp PhysicalOp=""Index Seek"" LogicalOp=""Index Seek"" EstimateRows=""10"" TotalSubtreeCost=""0.3"" NodeId=""4"">
                  <IndexScan Ordered=""1"" ScanType=""SEEK"">
                    <Object Database=""[db]"" Schema=""[dbo]"" Table=""[TKQ_CardData]"" Index=""[IX_CardData]"" Alias=""[b]""/>
                  </IndexScan>
                </RelOp>
              </NestedLoops>
            </RelOp>
            <RelOp PhysicalOp=""Clustered Index Seek"" LogicalOp=""Clustered Index Seek"" EstimateRows=""10"" TotalSubtreeCost=""0.3"" NodeId=""5"">
              <IndexScan Ordered=""1"" ScanType=""SEEK"">
                <Object Database=""[db]"" Schema=""[dbo]"" Table=""[TKQ_CardData]"" Index=""[PK_KQ_CardData]"" Alias=""[b]""/>
              </IndexScan>
            </RelOp>
          </NestedLoops>
        </RelOp>
      </QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        /// <summary>10 层深链（布局宽 ≈1500px）——适配值远低于 95% 上限，用于验证尺寸变化重适配。</summary>
        private static string WideChainDoc()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("<ShowPlanXML xmlns=\"http://x\"><BatchSequence><Batch><Statements><StmtSimple StatementText=\"SELECT * FROM t\" StatementType=\"SELECT\"><QueryPlan>");
            sb.Append("<RelOp PhysicalOp=\"Root\" EstimateRows=\"1\" TotalSubtreeCost=\"1\"><NestedLoops>");
            for (int i = 0; i < 8; i++)
                sb.Append("<RelOp PhysicalOp=\"Filter\" EstimateRows=\"1\" TotalSubtreeCost=\"1\"><Filter>");
            sb.Append("<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"1\" TotalSubtreeCost=\"1\"><TableScan/></RelOp>");
            for (int i = 0; i < 8; i++)
                sb.Append("</Filter></RelOp>");
            sb.Append("</NestedLoops></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>");
            return sb.ToString();
        }

        [Test]
        public void ControlSmoke_NodesEdgesLabelsRendered()
        {
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));
            // 4 节点（SELECT+Hash+2 子）+3 边（语句根→Hash 也算）×(箭头+折线+命中层+行数胶囊=4件)+初始选中圈 2 件
            Assert.AreEqual(4 + 3 * 4 + 2, control.GuiTestChildCount,
                "SELECT+Hash+2 子节点；边含语句根→顶层算子；每边=箭头+折线+命中层+行数胶囊（两档都显）；语句根初始选中圈");
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }, true));
            Assert.AreEqual(4 + 3 * 4 + 2, control.GuiTestChildCount, "实际档同构（行数标签不随档位消失）");
            control.SetModel(null);
            Assert.AreEqual(0, control.GuiTestChildCount, "清模型清画布");
        }

        [Test]
        public void SortWithMemoryFractions_RendersWholeDownstreamSubtree()
        {
            // 2026-11-09 用户 Query 4 截图：Sort 之后整棵子树没画出来、Sort 上也没有折叠钮——
            // <MemoryFractions> 在算子元素之前，旧 OpEl 把它当算子元素，Sort 被判成叶子
            var doc = "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
                "<StmtSimple StatementText=\"SELECT * INTO #t FROM t\" StatementType=\"SELECT\"><QueryPlan>" +
                "<RelOp PhysicalOp=\"Sort\" EstimateRows=\"100\" TotalSubtreeCost=\"3\" NodeId=\"1\">" +
                "<OutputList/>" +
                "<MemoryFractions Input=\"1\" Output=\"1\"/>" +
                "<Sort><RelOp PhysicalOp=\"Nested Loops\" EstimateRows=\"100\" TotalSubtreeCost=\"2.5\" NodeId=\"2\"><NestedLoops>" +
                "<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"10\" TotalSubtreeCost=\"1\" NodeId=\"3\"><TableScan/></RelOp>" +
                "<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"10\" TotalSubtreeCost=\"1\" NodeId=\"4\"><TableScan/></RelOp>" +
                "</NestedLoops></RelOp></Sort></RelOp>" +
                "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { doc }));
            var size = new Size(900, 520);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            // SELECT+Sort+Nested Loops+两扫描 = 5 节点；4 边每条 4 件；语句根初始选中圈 2 件
            Assert.AreEqual(5 + 4 * 4 + 2, control.GuiTestChildCount, "Sort 下游子树全部渲染（断树时只剩 SELECT+Sort 两节点）");
            Assert.IsTrue(control.GuiTestCollapseIcon(1).StartsWith("path|"), "Sort 有子节点→显示折叠钮（用户截图里没有）");
        }

        [Test]
        public void ControlSmoke_ZoomClamp()
        {
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));
            Assert.AreEqual(1.0, control.GuiTestZoom, 0.0001, "默认 100%");
        }

        [Test]
        public void Graph_FillsHost_LastStatementViewStretches()
        {
            // 2026-11-03「把结果区本身占满」：StackPanel 自然高让计划悬在上半截——末位语句视图应填充剩余高度
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));   // 单语句
            var size = new Size(700, 520);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();
            Assert.GreaterOrEqual(control.GuiTestViewHeight(0), 500, "单语句：语句视图铺满整个控件高度（非 300 自然高悬空）");
            // 双语句：首个自然高、末位填充剩余
            var control2 = new SqlPlanGraphControl();
            control2.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc, SmokeDoc }));
            control2.Measure(size);
            control2.Arrange(new Rect(new Point(0, 0), size));
            control2.UpdateLayout();
            Assert.GreaterOrEqual(control2.GuiTestViewHeight(0) + control2.GuiTestViewHeight(1), 500,
                "双语句：首+末视图合计铺满（末位 DockPanel 填充）");
        }

        /// <summary>深树批：5 个兄弟算子把语句树纵向堆到 ~560（同批浅语句不应被它撑高）。</summary>
        private static string TallBranchDoc()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("<ShowPlanXML xmlns=\"http://x\"><BatchSequence><Batch><Statements><StmtSimple StatementText=\"SELECT 2\" StatementType=\"SELECT\">");
            sb.Append("<QueryPlan><RelOp PhysicalOp=\"Nested Loops\" EstimateRows=\"10\" TotalSubtreeCost=\"5\" NodeId=\"10\"><NestedLoops>");
            for (int i = 1; i <= 5; i++)
                sb.Append("<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"1\" TotalSubtreeCost=\"1\" NodeId=\"").Append(10 + i)
                  .Append("\"><TableScan><Object Database=\"[db]\" Schema=\"[dbo]\" Table=\"[t").Append(i).Append("]\"/></TableScan></RelOp>");
            sb.Append("</NestedLoops></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>");
            return sb.ToString();
        }

        /// <summary>宽且高的计划（10 列主链 + 纵向三处分叉行，画布天然高≈346、批高 326）：宽度受限的
        /// 自适应会缩到 &lt;1（2026-11-09 用户 Query 6「SELECT INTO #tmpGoodsIdList」形状）。</summary>
        private static string WideTallDoc()
        {
            string chain = "<RelOp PhysicalOp=\"Index Seek\" EstimateRows=\"1\" TotalSubtreeCost=\"1\" NodeId=\"1\"><IndexScan/></RelOp>";
            for (int i = 0; i < 9; i++)
                chain = "<RelOp PhysicalOp=\"Compute Scalar\" EstimateRows=\"1\" TotalSubtreeCost=\"1\" NodeId=\"" + (10 + i)
                    + "\"><ComputeScalar>" + chain + "</ComputeScalar></RelOp>";
            string loops = "<RelOp PhysicalOp=\"Nested Loops\" EstimateRows=\"1\" TotalSubtreeCost=\"1\" NodeId=\"30\"><NestedLoops>"
                + chain
                + "<RelOp PhysicalOp=\"Sort\" EstimateRows=\"1\" TotalSubtreeCost=\"1\" NodeId=\"31\"><Sort>"
                + "<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"1\" TotalSubtreeCost=\"1\" NodeId=\"32\"><TableScan/></RelOp>"
                + "</Sort></RelOp></NestedLoops></RelOp>";
            var sb = new System.Text.StringBuilder();
            sb.Append("<ShowPlanXML xmlns=\"http://x\"><BatchSequence><Batch><Statements><StmtSimple StatementText=\"SELECT * INTO #t FROM t\" StatementType=\"SELECT\">");
            sb.Append("<QueryPlan><RelOp PhysicalOp=\"Nested Loops\" EstimateRows=\"1\" TotalSubtreeCost=\"1\" NodeId=\"40\"><NestedLoops>");
            sb.Append(loops);
            sb.Append("<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"1\" TotalSubtreeCost=\"1\" NodeId=\"41\"><TableScan/></RelOp>");
            sb.Append("</NestedLoops></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>");
            return sb.ToString();
        }

        [Test]
        public void ShortStatement_FollowsOwnTreeHeight_NotTallestSibling_ToolbarFullSize()
        {
            // 2026-11-09 用户实录「执行计划，红框这么大的空间是否浪费」：画布旧取 model.Width/Height
            // （全批最高），同批一条深计划就把浅语句的图区一起撑高——图区须按本语句自己的树定高；
            // 且右侧图标条（11×32+2 分隔=362）必须原尺寸完整显示（用户「至少要满足右侧图标的高度显示」）：
            // 语句视图最小高=362+上下边距，图标条缩放系数恒为 1
            var model = SqlPlanGraphModel.Build(new List<string> { SmokeDoc, TallBranchDoc() });
            var control = new SqlPlanGraphControl();
            control.SetModel(model);
            var size = new Size(1200, 620);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            Assert.Greater(model.Height, 500, "基线：本批确有一条 ~560 高的深计划");
            var shortHost = control.GuiTestHostSize(0);
            Assert.Less(shortHost.Height, 400, "浅语句图区不再按整批最高树预留（旧版=model.Height≈560）");
            Assert.GreaterOrEqual(control.GuiTestViewHeight(0), 366, "语句视图至少容纳图标条自然高 362+边距");
            // 图标条不跨两行测量：跨行时 Grid 把它的期望高整份压到图区行上，视图=头部+366（实拍 424）
            Assert.Less(control.GuiTestViewHeight(0), 380, "视图高度就是图标条自然高，不再多付一个头部高");
            Assert.AreEqual(362, control.GuiTestToolbarItemsHeight(0), 0.5, "图标条自然高 362（11 钮+2 分隔）");
            Assert.AreEqual(1.0, control.GuiTestToolbarScale(0), 0.001, "右侧图标条按原尺寸完整显示（不缩）");
            Assert.Greater(control.GuiTestHostSize(1).Height, shortHost.Height + 100, "深语句仍按自己的树留足高度");
        }

        [Test]
        public void WidePlan_FitShrinksGraphArea_NotUnscaledCanvasHeight()
        {
            // 2026-11-09 用户 Query 6「这样对吗？」：树横向撑满、自适应缩到 <1 后，图区旧按未缩放的
            // 画布高预留（视图=头部+自然高≈404，树下方 ~130px 空带）。图区须跟着缩放后的树高收窄，
            // 视图只保留图标条兜底高 366（用户「至少要满足右侧图标的高度显示」）——
            // 树下方的剩余留白只能是图标条下限的富余，不再随天然树高增长。
            var model = SqlPlanGraphModel.Build(new List<string> { WideTallDoc(), SmokeDoc });
            var control = new SqlPlanGraphControl();
            control.SetModel(model);
            var size = new Size(980, 620);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            Assert.Greater(model.Height, 300, "基线：宽计划批高 ≈326（含三处分叉行）");
            Assert.Less(control.GuiTestZoom, 1.0, "宽度受限：整图缩到 <1（用例前提）");
            var host = control.GuiTestHostSize(0);
            Assert.Less(host.Height, model.Height, "图区不按未缩放的画布高预留（旧版=model.Height，相等）");
            Assert.That(control.GuiTestViewHeight(0), Is.InRange(366.0, 380.0),
                "视图只剩图标条兜底高 366（旧版=头部+自然高≈404）");
            var plan = control.GuiTestPlanRectInHost(0);
            Assert.LessOrEqual(plan.Height, host.Height + 0.5, "缩放后的树完整落在图区内");
            Assert.Greater(plan.Bottom, host.Height - 200, "树占满图区主体（空带不再是整块未缩放高度）");
            Assert.AreEqual(362, control.GuiTestToolbarItemsHeight(0), 0.5, "图标条自然高 362（11 钮+2 分隔）");
            Assert.AreEqual(1.0, control.GuiTestToolbarScale(0), 0.001, "图标条仍按原尺寸完整显示");
        }

        [Test]
        public void FitOnLoad_WidePlan_ScalesIntoView()
        {
            // 10 层深链：布局宽 ≈1500px，600px 视口装不下——mssql fitView({padding:0.1}) 语义整图适配
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { WideChainDoc() }));
            var size = new Size(600, 400);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();
            double z = control.GuiTestZoom;
            Assert.GreaterOrEqual(z, 0.01, "minZoom=0.01（mssql 同款）");
            Assert.LessOrEqual(z, 2.0, "maxZoom=2（mssql 同款）");
            Assert.Less(z, 1.0, "宽图首次布局整图缩进视口，不再 100% 溢出被属性面板裁掉");
        }

        [Test]
        public void Fit_DefaultCapsAt95Percent_WhenHostWouldFitLarger()
        {
            // 2026-11-03 用户反馈「默认的树太大了」上限从 100% 降到 75%；2026-11-04
            // 「子树默认大一点点」两轮回调：先 85%，再 95%（节点 10px 等宽后观感变小）——
            // 宿主远大于计划时停在 95% 自然尺寸；手动缩放仍可到 200%
            // （ControlSmoke_ZoomClamp / StickyFit 用例覆盖）
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));
            var size = new Size(1600, 1200);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();
            Assert.AreEqual(0.95, control.GuiTestZoom, 0.0001, "宿主够大时自动适配停在 95%");
        }

        [Test]
        public void Header_StatementLineRestored_AtTopLeft_Compact()
        {
            // 2026-11-03 用户「执行计划对应的语句为什么不在执行计划树的左上方了（以前有的）」：
            // 恢复查询原文行（成本行下方、左对齐），复制/打开小钮仍留成本行右侧；两行合计保持紧凑
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));
            var size = new Size(900, 520);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            StringAssert.StartsWith("Query 1:  Query cost", control.GuiTestHeaders[0], "成本行保留");
            Assert.AreEqual("SELECT t.id FROM t WHERE t.x > 1", control.GuiTestHeaderQuery(0), "语句原文在头部第二行");
            double headerH = control.GuiTestViewHeight(0) - control.GuiTestHostSize(0).Height;
            Assert.Less(headerH, 60, "两行头部紧凑（<60 DIP）");
        }

        [Test]
        public void Header_Card_GrayStrip_AndSyntaxHighlightedSingleLine()
        {
            // 2026-11-04 用户「学习红框框住的 Query cost 和代码，用类似卡片」：灰底卡片 + 发丝线 +
            // 单行语法高亮查询（关键词蓝/字符串红/换行显示 ↵）
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { MultiLineQueryDoc }));
            var size = new Size(900, 520);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            var card = control.GuiTestHeaderCard(0).Split('|');
            Assert.AreEqual(((SolidColorBrush)WpfToken.SubWindowBg).Color.ToString(), card[0], "卡片底=灰壳（mssql colorNeutralBackground2）");
            Assert.AreEqual(((SolidColorBrush)WpfToken.Divider).Color.ToString(), card[1], "卡片下边线=发丝线");
            Assert.AreEqual("1", card[2], "底边 1px");
            var runs = control.GuiTestHeaderQueryRuns(0);
            Assert.IsTrue(runs.Any(r => r.StartsWith("SELECT\t") &&
                r.EndsWith(((SolidColorBrush)WpfToken.HighlightKeyword).Color.ToString())), "SELECT 关键词高亮");
            Assert.IsTrue(runs.Any(r => r.StartsWith("'x'\t") &&
                r.EndsWith(((SolidColorBrush)WpfToken.HighlightString).Color.ToString())), "字符串高亮");
            Assert.IsTrue(runs.Any(r => r.StartsWith("\u21B5\t")), "原文换行显示 ↵ 字形");
            Assert.AreEqual(1, runs.Count(r => r.StartsWith("\u21B5\t")), "一处换行一个 ↵");
            Assert.IsFalse(runs.Any(r => r.Contains("\n")), "查询行单行显示（换行已折叠）");
            Assert.AreEqual("SELECT a FROM t WHERE a = 'x'", control.GuiTestHeaderQuery(0), "探针原文保留（换行=空格）");
        }

        [Test]
        public void Node_Typography_MssqlMono10_LabelWidthNatural()
        {
            // mssql reactFlowExecutionPlan.css：节点字体=编辑器等宽 10px；label max-width 200
            // （旧版 12px UI 字体 + SelectionW 反推宽度，长索引名过早出现省略号）
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { WideDoc }));
            var size = new Size(900, 520);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            var cost = control.GuiTestNodeTypography(0).Split(';').Single(p => p.StartsWith("cost|")).Split('|');
            Assert.AreEqual("Consolas, Courier New", cost[1], "cost=等宽字体");
            Assert.AreEqual("10", cost[2], "cost 10px（mssql font-size:10px）");
            var longLabel = control.GuiTestNodeTypography(3).Split(';')
                .Where(p => p.StartsWith("label|")).Select(p => p.Split('|')).Single(p => p[4].StartsWith("["));
            Assert.AreEqual("Consolas, Courier New", longLabel[1], "label=等宽字体");
            Assert.AreEqual("10", longLabel[2], "label 10px");
            Assert.AreEqual("200", longLabel[3], "长索引名封顶 200（mssql max-width:200px）");

            var shortLabel = control.GuiTestNodeTypography(1).Split(';')
                .Where(p => p.StartsWith("label|")).Select(p => p.Split('|')).First();
            double expected = Math.Min(200, Math.Max(80, Math.Ceiling(SqlPlanGraphModel.MeasureMono(shortLabel[4])) + 2));
            Assert.AreEqual(expected.ToString("0"), shortLabel[3], "短标签按 mono 实测宽（居中不影响）");
        }

        [Test]
        public void Node_CollapseIcon_IsMssqlBoxedSvgPath()
        {
            // mssql collapse_light.svg（方框减号）/expand_light.svg（方框加号）12×12；
            // 旧版是「－/＋」文字字形（无方框、不居中）
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { WideDoc }));
            var size = new Size(900, 520);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            var icon = control.GuiTestCollapseIcon(0).Split('|');
            Assert.AreEqual("path", icon[0], "折叠钮=mssql SVG 路径（非文字字形）");
            Assert.AreEqual("12", icon[1], "图标 12×12（按钮 14×14，mssql css）");
            Assert.AreEqual(((SolidColorBrush)WpfToken.TextSecondary).Color.ToString(), icon[2], "图标用正文次级灰");
        }

        [Test]
        public void Layout_CanvasSumOfLines_WidensBranchRanks()
        {
            // 2026-11-04 用户「子树形状包括枝干、叶子长度都必须学习 mssql；右上角图标压住支线」：
            // mssql 列距用 canvas "10px sans-serif" 的 measureText——"\n" 算空格宽、多行标签宽
            // ≈各行宽之和；旧版 WPF 只取最宽行，分叉列距明显偏窄。本用例钉住新的测量语义。
            var m = SqlPlanGraphModel.Build(new List<string> { WideDoc });
            var root = m.Nodes.Single(n => n.Label == "SELECT");
            var nls = m.Nodes.Where(n => n.Label == "Nested Loops").OrderBy(n => n.X).ToList();
            Assert.AreEqual(2, nls.Count);
            Assert.AreEqual(120.0, nls[0].X - root.X, 0.01, "根→首级=MIN_RANK_WIDTH 80 + RANK_PADDING 40（短标签）");
            Assert.That(nls[1].X - nls[0].X, Is.InRange(290.0, 330.0), "分叉列距按逐行求和测量（旧版只看最宽行≈180）");
            var leaves = m.Nodes.Where(n => n.X > nls[1].X + 0.1).ToList();
            Assert.That(leaves.Min(n => n.X) - nls[1].X, Is.InRange(300.0, 340.0), "长索引标签整行计入列距（旧版≈184）");
            Assert.AreEqual(200, m.Nodes.Single(n => n.NameLines.Contains("[TKQ_CardData].[PK_KQ_CardData] [b]")).SelectionW,
                "选中圈宽=mono 每行最大宽+8，封顶 200");
            const string line1 = "Clustered Index Seek";
            const string line2 = "[TKQ_CardData].[PK_KQ_CardData] [b]";
            Assert.Greater(SqlPlanGraphModel.MeasureSans(line1 + "\n" + line2),
                SqlPlanGraphModel.MeasureSans(line1) + SqlPlanGraphModel.MeasureSans(line2),
                "多行=各行求和+换行空格（不是旧版的最长行）");
        }

        [Test]
        public void Toolbar_KeepsOriginal32_WhenNaturalHeightFits()
        {
            // 2026-11-03 用户裁定「图标条大小应该跟原始的图标条一样大小」：11 钮自然高
            // 11×32+2×5=362。2026-11-04 图标条纵跨头部+图区（灰色竖带），可用高=整条带高，
            // 430 高视图足够容下 362，不应被等比缩小。
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));
            var size = new Size(980, 430);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            var host = control.GuiTestHostSize(0);
            Assert.GreaterOrEqual(host.Height, 362, "宿主容得下自然高（用例前提）");
            Assert.Less(host.Height, 394, "确在旧版会误缩的区间");
            Assert.AreEqual(1.0, control.GuiTestToolbarScale(0), 0.0001, "容得下时保持原始 32×32");
            Assert.AreEqual(362, control.GuiTestToolbarItemsHeight(0), 1.0, "图标按钮列=原始自然高");
        }

        [Test]
        public void Toolbar_StartsAtHeaderTop_BesideGrayStrip_OrderMatchesMssql()
        {
            // 2026-11-04 用户「把右侧的图标竖条往上移动位置到那两条灰色条顶端开始；各图标的顺序
            // 按 vscode mssql 插件中的一样」：mssql iconStack 是 planContainer 右列 height:100%，
            // 头部/图区宽度=100%-35px；顺序=Save/OpenXML/OpenQuery/(Compare 无功能不设)/Zoom×4/Find/Props/Highlight/Tooltip
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));
            var size = new Size(980, 620);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            var bar = control.GuiTestToolbarRectInView(0);
            Assert.AreEqual(0.0, bar.Top, 0.5, "图标条从灰色头部条顶端（y=0）开始");
            Assert.AreEqual(35.0, bar.Width, 0.5, "竖带宽 35（mssql css）");
            Assert.AreEqual(size.Width, bar.Right, 0.5, "贴视图最右缘");
            Assert.AreEqual(control.GuiTestViewHeight(0), bar.Bottom, 1.0, "竖带纵跨整条（含头部）");

            var items = control.GuiTestToolbarItems(0);
            CollectionAssert.AreEqual(new[]
            {
                "Save Plan", "Open XML", "Open Query", "divider",
                "Zoom In", "Zoom Out", "Zoom to Fit", "Custom Zoom", "divider",
                "Find Node", "Properties", "Highlight Expensive Operation", "Toggle Tooltips",
            }, items, "图标顺序=reactFlowIconMenu.tsx（Compare 无对比功能不设）");
        }

        [Test]
        public void PropsPane_OpensLeftOfToolbarStrip()
        {
            // 2026-11-03 用户裁定「结果区的属性框应该在竖条图标的左侧」：图标条固定最右列，
            // 属性框展开后右缘不得越过图标条左缘（旧版图标条浮在图区右缘、属性框反而在它右边）
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));
            control.GuiTestOpenProps(0);
            var size = new Size(980, 620);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            var props = control.GuiTestPropsPaneRect(0);
            var bar = control.GuiTestToolbarRect(0);
            Assert.Greater(props.Width, 0, "属性面板已展开");
            Assert.Greater(bar.Width, 0, "图标条已布局");
            Assert.Less(props.Left, bar.Left, "属性框在图标条左侧");
            Assert.LessOrEqual(props.Right, bar.Left + 0.5, "属性框右缘不越过图标条左缘");
            Assert.AreEqual(size.Width, bar.Right, 1.0, "图标条贴最右缘");
        }

        [Test]
        public void TooltipPopup_Fill_SsmsPaleYellow()
        {
            // 2026-11-03 用户澄清「我要的是弹出的 tooltips 改填充色」：节点提示浮层底色=SSMS/经典
            // Windows 提示淡黄 #FFFFE1；暗色主题沿用卡片底（浅字压浅底会不可读）
            SqlTheme.Apply(false, null, null, null);
            try
            {
                var control = new SqlPlanGraphControl();
                control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));

                var fill = (System.Windows.Media.SolidColorBrush)control.GuiTestTooltipFill(0);
                Assert.AreEqual(0xFF, fill.Color.R);
                Assert.AreEqual(0xFF, fill.Color.G);
                Assert.AreEqual(0xE1, fill.Color.B, "提示浮层底=SSMS 淡黄 #FFFFE1");

                SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
                Assert.AreSame(SqlTheme.CardBg, control.GuiTestTooltipFill(0), "暗色沿用卡片底（正文浅色仍可读）");
            }
            finally { SqlTheme.Apply(false, null, null, null); }
        }

        [Test]
        public void Fit_HorizontallyCentered_TopGapHalved()
        {
            // 2026-11-03 用户实拍「执行计划树没有在区域中居中（水平）」：头部自诊断 pan 数值正确
            // （viewport 1143 / plan 859 / pan 248）但画面右偏——固定尺寸 Canvas 在 Border 里被 WPF
            // 隐式水平居中（+(1143-859)/2≈142），与 _pan 的适配居中叠加。画布须锚定左上、fit 以
            // _bounds 原点校正，水平留白才对称。
            // 同日用户「红框中的高度留一半就够了」：竖向不再居中——树顶留白=旧居中留白的一半
            // （富余的 1/4 + GraphPadding/2），树更靠上。
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));
            var size = new Size(1143, 520);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            var host = control.GuiTestHostSize(0);
            var plan = control.GuiTestPlanRectInHost(0);
            double z = control.GuiTestZoom;
            Assert.Greater(host.Width, 0, "宿主已完成布局");
            Assert.Greater(plan.Width, 0, "内容外框有效");
            Assert.AreEqual(plan.Left, host.Width - plan.Right, 1.0,
                "水平留白对称（画布不被 Border 隐式居中叠加 pan）");
            double leftover = host.Height - plan.Height;
            double treeTopGap = plan.Top + SqlPlanGraphModel.GraphPadding * z;   // 视口顶部→树顶
            Assert.AreEqual(leftover / 4 + SqlPlanGraphModel.GraphPadding * z / 2, treeTopGap, 1.0,
                "树顶留白=旧居中留白的一半");
            Assert.Less(treeTopGap, leftover / 2 + SqlPlanGraphModel.GraphPadding * z, "明显比居中更靠上");
        }

        [Test]
        public void StickyFit_UntilUserMoves_RepaintsOnPropsPaneOpen()
        {
            // 开属性面板只改内部列宽（视图整体尺寸不变）——宿主 SizeChanged 也要触发重适配，
            // 且用户手动缩放后停用吸附（2026-11-03「还是被遮挡」）。
            // 用宽计划：适配值低于 95% 默认上限，开面板收窄宿主后必须继续变小
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { WideChainDoc() }));
            var size = new Size(800, 500);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();
            double zWide = control.GuiTestZoom;
            Assert.Greater(zWide, 0.01, "基线");
            // 开属性面板（400px 列）→ 宿主变窄 → 未动过视口 ⇒ 自动重适配（zoom 变小）
            control.GuiTestOpenProps(1);
            control.UpdateLayout();
            double zProps = control.GuiTestZoom;
            Assert.Less(zProps, zWide - 0.001, "开面板后整图重新适配到更窄宿主，不再被面板裁掉");
            // 用户手动缩放（反射调 SetZoom）后 ⇒ 吸附停用，再变尺寸也不重置用户视图
            var view = control.GetType().GetField("_views", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(control) as System.Collections.IList;
            var setZoom = view[0].GetType().GetMethod("SetZoom", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            setZoom.Invoke(view[0], new object[] { 1.5 });
            var size2 = new Size(900, 500);
            control.Measure(size2);
            control.Arrange(new Rect(new Point(0, 0), size2));
            control.UpdateLayout();
            Assert.AreEqual(1.5, control.GuiTestZoom, 0.001, "用户手动缩放后不再强制适配");
        }

        [Test]
        public void ZoomIn_GrowsViewExtent_NoVerticalClip()
        {
            // 2026-11-03 用户「放大图标后，红框的高度不会增长，会导致计划树图标被遮挡」：
            // 图区旧为固定布局高（图标条自然高 362），手动放大后内容（≈482@200%）被
            // ClipToBounds 裁掉——图区须随缩放撑高，交给外层页滚动看全图。
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc, SmokeDoc }));
            var size = new Size(980, 620);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            double fitHostH = control.GuiTestHostSize(0).Height;
            double fitViewH = control.GuiTestViewHeight(0);
            var view = control.GetType().GetField("_views", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(control) as System.Collections.IList;
            var setZoom = view[0].GetType().GetMethod("SetZoom", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            setZoom.Invoke(view[0], new object[] { 2.0 });
            control.UpdateLayout();

            var host = control.GuiTestHostSize(0);
            var plan = control.GuiTestPlanRectInHost(0);
            Assert.AreEqual(2.0, control.GuiTestZoom, 0.001, "手动放大到 200%");
            Assert.Greater(host.Height, fitHostH + 1, "图区随缩放撑高（不再固定 362 裁切）");
            Assert.Greater(control.GuiTestViewHeight(0), fitViewH + 1, "语句视图随之增高");
            Assert.GreaterOrEqual(host.Height + 0.5, plan.Height, "图区高度容得下整棵放大后的计划树");
            Assert.AreEqual(0.0, plan.Top, 1.0, "内容顶端对齐（自上而下完整可见）");
            Assert.LessOrEqual(plan.Bottom, host.Height + 0.5, "底端不被 ClipToBounds 裁掉");

            var fit = view[0].GetType().GetMethod("ZoomToFit", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            fit.Invoke(view[0], null);
            control.UpdateLayout();
            Assert.AreEqual(fitHostH, control.GuiTestHostSize(0).Height, 1.0, "点「适应」复位撑高的图区");
            Assert.AreEqual(fitViewH, control.GuiTestViewHeight(0), 1.0, "视图回到适配尺寸");
        }

        [Test]
        public void ZoomOut_ShrinksGraphArea_BackToIconStripFloor()
        {
            // 2026-11-09 图区高跟随缩放：手动缩小后图区收回图标条兜底高 366——
            // 旧版 MinHeight 只在「适应」时复位，缩小后仍按上一次撑高的基线留出整块空带。
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { TallBranchDoc(), SmokeDoc }));
            var size = new Size(980, 620);
            control.Measure(size);
            control.Arrange(new Rect(new Point(0, 0), size));
            control.UpdateLayout();

            double fitViewH = control.GuiTestViewHeight(0);
            Assert.Greater(fitViewH, 500, "基线：深树适配后视图按自己的树留高");
            var view = control.GetType().GetField("_views", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(control) as System.Collections.IList;
            var setZoom = view[0].GetType().GetMethod("SetZoom", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            setZoom.Invoke(view[0], new object[] { 0.5 });
            control.UpdateLayout();

            Assert.AreEqual(0.5, control.GuiTestZoom, 0.001, "手动缩小到 50%");
            var host = control.GuiTestHostSize(0);
            var plan = control.GuiTestPlanRectInHost(0);
            Assert.That(control.GuiTestViewHeight(0), Is.InRange(366.0, 380.0), "视图回到图标条兜底高 366");
            Assert.Less(host.Height, fitViewH - 100, "图区随缩放收窄（旧版缩到 50% 仍留自然高 ~557 基线）");
            Assert.GreaterOrEqual(plan.Top, -0.5, "内容顶端不被裁");
            Assert.LessOrEqual(plan.Bottom, host.Height + 0.5, "内容底端落在图区内");
        }

        [Test]
        public void ClickNode_OpensTooltip_AtFiniteAnchor_TogglesOnSecondClick()
        {
            // mssql activate(id, bounds(event))：点击瞬间先取 bounds 再 selectNode 重渲染；
            // 修复前锚点在重渲染后取，元素已脱树 → 定位 NaN = 点击无提示
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { SmokeDoc }));
            var result = control.GuiTestClickTooltip(1);   // 1=Hash Match，与 MouseLeftButtonUp 同路径
            StringAssert.StartsWith("open;", result, "点击节点打开提示浮层（tooltip 默认开）");
            var parts = result.Split(';');
            var x = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            var y = double.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
            Assert.IsFalse(double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y),
                "锚点坐标有效（节点盒右下+8）");
            Assert.GreaterOrEqual(x, 8.0);
            Assert.GreaterOrEqual(y, 8.0);
            Assert.AreEqual("closed", control.GuiTestClickTooltip(1), "同节点再点=关（mssql toggle）");
            StringAssert.StartsWith("open;", control.GuiTestClickTooltip(2), "点另一节点=切换提示");
        }
    }
}

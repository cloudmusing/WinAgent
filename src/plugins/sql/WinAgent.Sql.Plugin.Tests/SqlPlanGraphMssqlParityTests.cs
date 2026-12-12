using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 图形计划 mssql 对齐回归（2026-11-02 用户裁定：按 VS Code mssql 插件源码完全复刻——
    /// 推翻同日早前 SSMS 裁定）：边粗 log10 刻度/行数紧凑标签/头部成本标签（双空格+两位小数）/
    /// 缺失索引（STS 模板脚本+caption）/属性条目表（PropertyFactory 模板名+顺序+tooltip+长串）/
    /// 边属性=子节点拷贝/KeyLookup 特判/tooltip skipFirst 截断（截断项悬停看全文）/图标映射 camelCase 规则。
    /// </summary>
    [TestFixture]
    public class SqlPlanGraphMssqlParityTests
    {
        private const string Doc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT o.a FROM dbo.t o JOIN dbo.u ON o.id=u.id WHERE u.x&gt;@p"" StatementType=""SELECT"" StatementSubTreeCost=""2.0"">
      <QueryPlan>
        <MissingIndexes>
          <MissingIndexGroup Impact=""0.9553"">
            <MissingIndex Database=""[db]"" Schema=""[dbo]"" Table=""[t]"">
              <ColumnGroup Usage=""EQUALITY""><Column Name=""[id]""/></ColumnGroup>
              <ColumnGroup Usage=""INEQUALITY""><Column Name=""[x]""/></ColumnGroup>
              <ColumnGroup Usage=""INCLUDE""><Column Name=""[a]""/></ColumnGroup>
            </MissingIndex>
          </MissingIndexGroup>
        </MissingIndexes>
        <RelOp PhysicalOp=""Hash Match"" LogicalOp=""Inner Join"" EstimateRows=""100"" EstimateCPU=""0.1"" EstimateIO=""1.8"" TotalSubtreeCost=""2.0"" NodeId=""0"">
          <Hash>
            <RelOp PhysicalOp=""Clustered Index Seek"" LogicalOp=""Clustered Index Seek"" Lookup=""0"" EstimateRows=""10"" EstimateExecutions=""1"" EstimateCPU=""0.03"" EstimateIO=""0.27"" TotalSubtreeCost=""0.3"" NodeId=""1"">
              <IndexScan Ordered=""1"" ScanType=""SEEK"">
                <Object Database=""[db]"" Schema=""[dbo]"" Table=""[t]"" Index=""[PK_t]"" Alias=""[o]""/>
                <SeekPredicates>
                  <SeekPredicateNew><PrefixKeys><RangeColumns><ColumnReference Column=""id""/></RangeColumns></PrefixKeys></SeekPredicateNew>
                </SeekPredicates>
                <RunTimeInformation>
                  <RunTimeCountersPerThread Thread=""0"" ActualRows=""9"" ActualExecutions=""4"" ActualRowsRead=""40"" ActualRebinds=""1"" ActualRewinds=""0"" ActualElapsedms=""12"" ActualCPUms=""7""/>
                </RunTimeInformation>
              </IndexScan>
            </RelOp>
            <RelOp PhysicalOp=""Table Scan"" EstimateRows=""5"" EstimateCPU=""0.5"" EstimateIO=""0.7"" TotalSubtreeCost=""1.2"" NodeId=""2"">
              <TableScan>
                <Object Database=""[db]"" Schema=""[dbo]"" Table=""[u]""/>
                <Warnings><ColumnsWithNoStatistics><ColumnReference Column=""[x]""/></ColumnsWithNoStatistics></Warnings>
                <RunTimeInformation>
                  <RunTimeCountersPerThread Thread=""0"" ActualRows=""50"" ActualExecutions=""1"" ActualElapsedms=""30"" ActualCPUms=""20""/>
                </RunTimeInformation>
              </TableScan>
            </RelOp>
          </Hash>
        </RelOp>
      </QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        private static SqlPlanGraphModel Build() { return SqlPlanGraphModel.Build(new List<string> { Doc }); }

        private static SqlPlanGraphNode Node(SqlPlanGraphModel m, string label)
        {
            return m.Nodes.Single(n => n.Label == label);
        }

        // ── 边粗与行数标签（executionPlanModel.ts 公式级对齐）──

        [Test]
        public void EdgeWeight_Log10Scale()
        {
            Assert.AreEqual(0.5, SqlPlanGraphModel.EdgeWeight(0), 1e-9, "0 行=下限 0.5");
            Assert.AreEqual(0.5, SqlPlanGraphModel.EdgeWeight(-1), 1e-9, "负值=下限 0.5");
            Assert.AreEqual(0.5, SqlPlanGraphModel.EdgeWeight(1), 1e-9, "1 行=0.5+0.75×0=0.5");
            Assert.AreEqual(1.25, SqlPlanGraphModel.EdgeWeight(10), 1e-9, "10 行=0.5+0.75×1");
            Assert.AreEqual(2.0, SqlPlanGraphModel.EdgeWeight(100), 1e-9);
            Assert.AreEqual(5.0, SqlPlanGraphModel.EdgeWeight(1e6), 1e-9);
            Assert.AreEqual(6.0, SqlPlanGraphModel.EdgeWeight(1e12), 1e-9, "上限 6");
        }

        [Test]
        public void FormatRowCount_CompactOverThreshold()
        {
            Assert.AreEqual("1", SqlPlanGraphModel.FormatRowCount(1));
            Assert.AreEqual("9,999", SqlPlanGraphModel.FormatRowCount(9999), "万以下千分位全量");
            Assert.AreEqual("10K", SqlPlanGraphModel.FormatRowCount(10000), "≥1 万走紧凑记法");
            Assert.AreEqual("12.3K", SqlPlanGraphModel.FormatRowCount(12345));
            Assert.AreEqual("5M", SqlPlanGraphModel.FormatRowCount(5000000));
            Assert.AreEqual("6.2B", SqlPlanGraphModel.FormatRowCount(6154000000));
            Assert.AreEqual("1,234", SqlPlanGraphModel.FormatRowCount(1234.0));
        }

        // ── 头部（"Query {0}:  Query cost (relative to the script):  {1}%"——双空格+toFixed(2)）──

        [Test]
        public void Header_CostPctTwoDecimals()
        {
            var m = Build();
            Assert.AreEqual(1, m.Statements.Count);
            Assert.AreEqual(100.0, m.Statements[0].CostPctOfBatch, 0.001, "单语句=100%");
        }

        [Test]
        public void Header_MultiStatement_CostSplit()
        {
            var doc2 = Doc.Replace("StatementText=\"SELECT o.a", "StatementText=\"SELECT zz");
            var m = SqlPlanGraphModel.Build(new List<string> { Doc, doc2 });
            Assert.AreEqual(2, m.Statements.Count, "多语句=多图多头部");
            Assert.AreEqual(50.0, m.Statements[0].CostPctOfBatch, 0.01, "同成本对半分");
            Assert.AreEqual(50.0, m.Statements[1].CostPctOfBatch, 0.01);
        }

        // ── 缺失索引（STS XmlPlanNodeBuilder 模板原文）──

        [Test]
        public void MissingIndex_StsScriptTemplate()
        {
            var m = Build();
            var mi = m.Statements[0].MissingIndexes.Single();
            Assert.AreEqual(95.53, mi.ImpactPercent, 0.01, "Impact 0.9553 → 95.53%");
            Assert.AreEqual("[db]", mi.Database);
            Assert.AreEqual("[id]", mi.EqualityColumns[0]);
            Assert.AreEqual("[a]", mi.IncludeColumns[0]);
            var script = mi.Script();
            StringAssert.StartsWith("CREATE NONCLUSTERED INDEX [<Name of Missing Index, sysname,>]", script, "STS 模板占位索引名");
            StringAssert.Contains("ON [dbo].[t] ([id],[x])", script, "ON {schema}.{table} ({cols})——列逗号无空格");
            StringAssert.Contains("INCLUDE ([a])", script);
            StringAssert.StartsWith("Missing Index (Impact 0.9553):", mi.Caption(), "caption=SR.MissingIndexFormat 原文");
            StringAssert.Contains("USE [db]", mi.QueryWithDescription("q.sql"), "queryWithDescription 含 USE 库+GO 包裹");
        }

        // ── 节点命名与显示串（STS DisplayName/GetNodeCostDisplayString）──

        [Test]
        public void NodeName_TwoLines_PhysicalThenObject()
        {
            var m = Build();
            var seek = Node(m, "Clustered Index Seek");
            Assert.AreEqual("Clustered Index Seek", seek.NameLines[0], "物理显示名（SR 名，无 (Clustered) 后缀）");
            Assert.AreEqual("[t].[PK_t] [o]", seek.NameLines[1], "对象行=[表].[索引] [别名]（不带库/模式）");
            Assert.AreEqual("Clustered Index Seek\n[t].[PK_t] [o]", seek.Name);
            // 逻辑名≠物理名时第二行=(逻辑名)
            var hash = Node(m, "Hash Match");
            Assert.AreEqual("(Inner Join)", hash.NameLines[1], "Hash Match 的 LogicalOp=Inner Join");
        }

        [Test]
        public void KeyLookup_SpecialCase()
        {
            var doc = "<ShowPlanXML xmlns=\"http://x\"><BatchSequence><Batch><Statements><StmtSimple StatementType=\"SELECT\"><QueryPlan>" +
                "<RelOp PhysicalOp=\"Clustered Index Seek\" Lookup=\"1\" EstimateRows=\"1\" TotalSubtreeCost=\"1\">" +
                "<IndexScan><Object Table=\"[t]\" Index=\"[clst]\"/></IndexScan></RelOp>" +
                "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
            var m = SqlPlanGraphModel.Build(new List<string> { doc });
            var node = Node(m, "Key Lookup");
            Assert.AreEqual("keyLookup", node.Type, "图标键=keyLookup（SQLBU#434739 特判）");
        }

        [Test]
        public void CostDisplayString_RoundedUnder20Nodes()
        {
            var m = Build();
            Assert.AreEqual("", Node(m, "SELECT").CostDisplayString, "语句根节点不显成本");
            var scan = Node(m, "Table Scan");
            Assert.AreEqual("60%", scan.CostDisplayString, "1.2/2.0=60%（<20 节点图取整，0.##%）");
        }

        // ── 属性条目表（PropertyFactory 模板：名称/顺序/入 tooltip/长串）──

        [Test]
        public void NodeProperties_MssqlTemplateNames()
        {
            var m = Build();
            var seek = Node(m, "Clustered Index Seek");
            var props = string.Join("\n", seek.Properties.Select(p => p.Name + "=" + p.Value));
            // Actual 全家（mssql 显示名）
            StringAssert.Contains("Actual Number of Rows for All Executions=9", props, "ActualRows 显示名");
            StringAssert.Contains("Number of Executions=4", props);
            StringAssert.Contains("Number of Rows Read=40", props, "ActualRowsRead 显示名");
            StringAssert.Contains("Actual Rebinds=1", props);
            // Estimated 组
            StringAssert.Contains("Estimated Number of Rows Per Execution=10", props, "EstimateRows 显示名");
            StringAssert.Contains("Estimated CPU Cost=0.03", props);
            StringAssert.Contains("Estimated I/O Cost=0.27", props);
            StringAssert.Contains("Node ID=1", props);
            // 模板属性：Ordered 入 tooltip（PropertyFactory 原表）；模板外属性不进 tooltip 且排序垫底
            StringAssert.Contains("Ordered=True", props, "xsd:boolean 归一化（1/true→True）");
            Assert.IsTrue(seek.Properties.Single(p => p.Name == "Ordered").ShowInTooltip, "Ordered 是模板属性（ShowInToolTip）");
            StringAssert.Contains("Scan Type=SEEK", props, "ScanType 模板显示名拆词");
            var scanType = seek.Properties.Single(p => p.Name == "Scan Type");
            Assert.IsFalse(scanType.ShowInTooltip, "ScanType 模板 tooltip=false");
            var unknown = seek.Properties.First(p => p.Name == "Lookup" || p.DisplayOrder == int.MaxValue);
            Assert.AreEqual(int.MaxValue, unknown.DisplayOrder, "模板外属性排序垫底");
            // 对象组（嵌套：显示值点连+子项）
            var obj = seek.Properties.FirstOrDefault(p => p.Name == "Object");
            Assert.IsNotNull(obj, "Object 组在场");
            StringAssert.Contains("[db].[dbo].[t].[PK_t]", obj.Value);
            Assert.IsTrue(obj.Children.Any(c => c.Name == "Alias" && c.Value == "[o]"), "Object 子项含 Alias");
            // Seek Predicates 长串组
            var seekPred = seek.Properties.FirstOrDefault(p => p.Name == "Seek Predicates");
            Assert.IsNotNull(seekPred, "Seek Predicates 长串组在场");
            Assert.IsTrue(seekPred.Long, "positionAtBottom——tooltip 排底部");
            // Actual Time Statistics 组（Elapsed=Max 其余 Total 语义在组内）
            var timeStats = seek.Properties.FirstOrDefault(p => p.Name == "Actual Time Statistics");
            Assert.IsNotNull(timeStats, "ActualTimeStatistics 组在场");
            StringAssert.Contains("12", timeStats.Children.First(c => c.Name == "Actual Elapsed Time (ms)").Value);
        }

        [Test]
        public void ActualTime_ElapsedMax_CpuTotal()
        {
            var m = Build();
            var scan = Node(m, "Table Scan");
            Assert.AreEqual(30.0, scan.ElapsedMs, 0.001, "ActualElapsedms 跨线程取 Max");
            Assert.AreEqual(20.0, scan.ElapsedCpuMs, 0.001, "ActualCPUms 跨线程求和");
        }

        [Test]
        public void EdgeProperties_CopiedFromChild()
        {
            var m = Build();
            var edge = m.Edges.Single(e => m.Nodes[e.ChildId].Label == "Clustered Index Seek");
            var names = string.Join(";", edge.Properties.Select(p => p.Name + "=" + p.Value));
            // 边行数=max(ActualRowsRead, ActualRows)（40>9 → 40）
            Assert.AreEqual(40.0, edge.RowCount, 0.001, "STS Edge.RowCount=max(read, rows)");
            Assert.AreEqual(EdgeWeightShould(40), edge.Weight, 1e-9);
            StringAssert.Contains("Actual Number of Rows for All Executions=9", names);
            StringAssert.Contains("Number of Rows Read=40", names);
            StringAssert.Contains("Estimated Data Size", names, "EstimatedDataSize=RowSize×est 在场");
        }

        private static double EdgeWeightShould(double rows) { return SqlPlanGraphModel.EdgeWeight(rows); }

        [Test]
        public void EstimatedEdgeRows_WhenNoActual()
        {
            var est = SqlPlanGraphModel.Build(new List<string> { Doc.Replace("<RunTimeInformation>", "<RunTimeInformationX>").Replace("</RunTimeInformation>", "</RunTimeInformationX>") });
            var edge = est.Edges.Single(e => est.Nodes[e.ChildId].Label == "Table Scan");
            Assert.AreEqual(5.0, edge.RowCount, 0.001, "无实际值回退 EstimateRows");
        }

        // ── tooltip（executionPlanTooltip.ts：skipFirst/截断/长串 footer）──

        [Test]
        public void Tooltip_SkipsFirstOrdersByDisplayOrder()
        {
            var m = Build();
            var seek = Node(m, "Clustered Index Seek");
            var visible = seek.Properties.Where(p => p.ShowInTooltip).OrderBy(p => p.DisplayOrder).ToList();
            Assert.AreEqual("Physical Operation", visible[0].Name, "排序后首个=Physical Operation（tooltip skipFirst 掐掉）");
            StringAssert.DoesNotContain("Physical Operation:", DumpTooltip(seek), "tooltip 不重复首行名");
            StringAssert.Contains("Logical Operation: Clustered Index Seek", DumpTooltip(seek).Replace("\n", "|"));
            StringAssert.Contains("Estimated Number of Rows Per Execution: 10", DumpTooltip(seek).Replace("\n", "|"));
            StringAssert.Contains("Seek Predicates:", DumpTooltip(seek), "长串进 footer");
            StringAssert.DoesNotContain("Scan Type:", DumpTooltip(seek), "tooltip=false 的模板属性不进 tooltip");
        }

        private static string DumpTooltip(SqlPlanGraphNode n)
        {
            string Val(SqlPlanProp p)
            {
                return p.Children.Count > 0 && (string.IsNullOrEmpty(p.Value) || p.FlattenChildren)
                    ? string.Join(", ", p.Children.Select(c => c.Name + ": " + Val(c)))
                    : (p.Value ?? "");
            }
            var sb = new System.Text.StringBuilder();
            var ordered = n.Properties.Where(p => p.ShowInTooltip).OrderBy(p => p.DisplayOrder).ToList();
            foreach (var m2 in ordered.Skip(1).Where(p => !p.Long)) sb.Append(m2.Name).Append(": ").Append(Val(m2)).Append('\n');
            foreach (var f in ordered.Where(p => p.Long)) sb.Append(f.Name).Append(": ").Append(Val(f)).Append('\n');
            return sb.ToString();
        }

        // ── 谓词完整性（2026-11-04 用户「predicates 的谓词信息不全」）──

        [Test]
        public void Predicate_SeekRanges_IncludeScalarStringValues()
        {
            var doc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan""><BatchSequence><Batch><Statements>
  <StmtSimple StatementText=""SELECT 1"" StatementType=""SELECT"" StatementSubTreeCost=""1""><QueryPlan>
    <RelOp PhysicalOp=""Clustered Index Seek"" LogicalOp=""Clustered Index Seek"" EstimateRows=""1"" EstimateExecutions=""1"" TotalSubtreeCost=""1"" NodeId=""0"">
      <IndexScan Ordered=""1"" ScanType=""SEEK"">
        <Object Database=""[db]"" Schema=""[dbo]"" Table=""[t]"" Index=""[PK_t]""/>
        <SeekPredicates><SeekPredicateNew><SeekKeys>
          <Prefix ScanType=""EQ"">
            <RangeColumns><ColumnReference Database=""[db]"" Schema=""[dbo]"" Table=""[t]"" Column=""[a]""/></RangeColumns>
            <RangeExpressions><ScalarOperator ScalarString=""(8694)""/></RangeExpressions>
          </Prefix>
          <StartRange ScanType=""GT"">
            <RangeColumns><ColumnReference Database=""[db]"" Schema=""[dbo]"" Table=""[t]"" Column=""[b]""/></RangeColumns>
            <RangeExpressions><ScalarOperator ScalarString=""(100)""/></RangeExpressions>
          </StartRange>
          <EndRange ScanType=""LT"">
            <RangeColumns><ColumnReference Database=""[db]"" Schema=""[dbo]"" Table=""[t]"" Column=""[b]""/></RangeColumns>
            <RangeExpressions><ScalarOperator ScalarString=""(200)""/></RangeExpressions>
          </EndRange>
        </SeekKeys></SeekPredicateNew></SeekPredicates>
      </IndexScan>
    </RelOp>
  </QueryPlan></StmtSimple>
</Statements></Batch></BatchSequence></ShowPlanXML>";
            var m = SqlPlanGraphModel.Build(new List<string> { doc });
            var seek = m.Nodes.Single(n => n.Label == "Clustered Index Seek");
            var pred = seek.Properties.Single(p => p.Name == "Seek Predicates");
            StringAssert.Contains("Prefix: [db].[dbo].[t].[a] = (8694)", pred.Value, "真实计划的值在 ScalarOperator@ScalarString（旧实现只剩列名）");
            StringAssert.Contains("Start: [db].[dbo].[t].[b] > (100)", pred.Value);
            StringAssert.Contains("End: [db].[dbo].[t].[b] < (200)", pred.Value);
        }

        [Test]
        public void Predicate_ScalarStringOnly_ShownNotDropped_NoDuplicateColumns()
        {
            var doc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan""><BatchSequence><Batch><Statements>
  <StmtSimple StatementText=""SELECT 1"" StatementType=""SELECT"" StatementSubTreeCost=""1""><QueryPlan>
    <RelOp PhysicalOp=""Table Scan"" LogicalOp=""Table Scan"" EstimateRows=""5"" TotalSubtreeCost=""1"" NodeId=""0"">
      <TableScan>
        <Object Database=""[db]"" Schema=""[dbo]"" Table=""[u]""/>
        <Predicate><ScalarOperator ScalarString=""[db].[dbo].[u].[flag]=(1)""><Compare CompareOp=""EQ""><ScalarOperator><Identifier><ColumnReference Database=""[db]"" Schema=""[dbo]"" Table=""[u]"" Column=""[flag]""/></Identifier></ScalarOperator><ScalarOperator><Const ConstValue=""(1)""/></ScalarOperator></Compare></ScalarOperator></Predicate>
      </TableScan>
    </RelOp>
  </QueryPlan></StmtSimple>
</Statements></Batch></BatchSequence></ShowPlanXML>";
            var m = SqlPlanGraphModel.Build(new List<string> { doc });
            var scan = m.Nodes.Single(n => n.Label == "Table Scan");
            var pred = scan.Properties.Single(p => p.Name == "Predicate");
            Assert.AreEqual("[db].[dbo].[u].[flag]=(1)", pred.Value, "过滤谓词整条显示（旧实现元素文本为空→直接丢）；表达式内列不重复");
        }

        [Test]
        public void Tooltip_ComputedCostProps_RuntimeFlatten()
        {
            var m = Build();
            // Node 级成本属性（STS Node.cs DisplayCost "0.####### (N%)" / SubtreeCost）
            var hash = Node(m, "Hash Match");
            StringAssert.Contains("Estimated Operator Cost: 0.5 (25%)", DumpTooltip(hash), "算子成本=子树-子树和，百分比取整");
            StringAssert.Contains("Estimated Subtree Cost: 2", DumpTooltip(hash));
            var seek = Node(m, "Clustered Index Seek");
            StringAssert.Contains("Estimated Operator Cost: 0.3 (15%)", DumpTooltip(seek));
            // STS 计算属性：execs 缺省 1；All Executions=rows×execs
            StringAssert.Contains("Estimated Number of Rows Per Execution: 10", DumpTooltip(seek));
            StringAssert.Contains("Estimated Number of Rows for All Executions: 10", DumpTooltip(seek));
            var scan = Node(m, "Table Scan");
            StringAssert.Contains("Estimated Number of Executions: 1", DumpTooltip(scan), "XML 无 EstimateExecutions→rebinds+rewinds+1=1");
            StringAssert.Contains("Estimated Number of Rows for All Executions: 5", DumpTooltip(scan), "5×1");
            // 运行时行（RelOpTypeParser：Total/Max）
            StringAssert.Contains("Actual Number of Rows for All Executions: 9", DumpTooltip(seek));
            StringAssert.Contains("Number of Executions: 4", DumpTooltip(seek));
            StringAssert.Contains("Number of Rows Read: 40", DumpTooltip(seek));
            // 嵌套组拍平（flattenPropertyValue：子项「名: 值」逗号连）
            StringAssert.Contains("Actual Time Statistics: Actual Elapsed Time (ms): 12, Actual Elapsed CPU Time (ms): 7",
                DumpTooltip(seek).Replace("\n", "|"), "时间组 Elapsed=Max/CPU=Total 拍平进 tooltip");
            // 警告 footer 拍平
            StringAssert.Contains("Warnings: Columns With No Statistics: [x]", DumpTooltip(scan).Replace("\n", "|"), "警告组子项拍平");
        }

        // ── 2026-11-03 用户两图对比：真实形态单算子预估计划（Storage 双写/ExecMode 序/尺寸 KB/布尔/[N] 数组）──

        private const string RealDoc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"" Version=""1.544"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT fGoodsID FROM dbo.t_BOMM_GoodsMst WHERE fGoodsID=@1"" StatementType=""SELECT"" StatementSubTreeCost=""0.0032831"" StatementEstRows=""1"">
      <QueryPlan DegreeOfParallelism=""1"" CachedPlanSize=""8"" MemoryGrant=""1024"">
        <RelOp PhysicalOp=""Clustered Index Seek"" LogicalOp=""Clustered Index Seek"" EstimateRows=""1"" EstimateExecutions=""1"" EstimateCPU=""0.0001581"" EstimateIO=""0.003125"" EstimatedExecutionMode=""Row"" EstimatedRowsRead=""1"" AvgRowSize=""42254"" Storage=""RowStore"" TotalSubtreeCost=""0.0032831"" NodeId=""0"">
          <OutputList>
            <ColumnReference Database=""[DemoTst]"" Schema=""[dbo]"" Table=""[t_BOMM_GoodsMst]"" Column=""fGoodsID""/>
            <ColumnReference Column=""Expr1002""/>
          </OutputList>
          <IndexScan Ordered=""1"" ScanType=""SEEK"" Storage=""RowStore"">
            <Object Database=""[DemoTst]"" Schema=""[dbo]"" Table=""[t_BOMM_GoodsMst]"" Index=""[PK_t_BOMM_GoodsMst]"" IndexKind=""PrimaryKey""/>
            <SeekPredicates><SeekPredicateNew><PrefixKeys><RangeColumns><ColumnReference Column=""fGoodsID""/></RangeColumns></PrefixKeys></SeekPredicateNew></SeekPredicates>
          </IndexScan>
        </RelOp>
      </QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        [Test]
        public void Tooltip_RealSeekCard_MatchesMssqlRowByRow()
        {
            var m = SqlPlanGraphModel.Build(new List<string> { RealDoc });
            var seek = m.Nodes.Single(n => n.Label == "Clustered Index Seek");
            var tip = DumpTooltip(seek);
            var flat = tip.Replace("\n", "|");
            // 同名去重（RelOp@Storage + IndexScan@Storage 只剩一条）
            Assert.AreEqual(1, RegexCount(tip, @"^Storage: RowStore$", System.Text.RegularExpressions.RegexOptions.Multiline), "Storage 双写去重");
            // 组内次序（STS 袋插入序：Node 成本先行；ExecMode(2) 先于 Storage(3)）
            AssertOrder(tip, "Estimated Execution Mode: Row", "Storage: RowStore");
            AssertOrder(tip, "Estimated Operator Cost", "Estimated I/O Cost");
            AssertOrder(tip, "Estimated I/O Cost", "Estimated Subtree Cost");
            AssertOrder(tip, "Estimated Subtree Cost", "Estimated CPU Cost");
            AssertOrder(tip, "Estimated Number of Rows Per Execution", "Estimated Number of Rows to be Read");
            AssertOrder(tip, "Estimated Number of Rows to be Read", "Estimated Number of Rows for All Executions");
            // 值口径
            StringAssert.Contains("Estimated Operator Cost: 0.0032831 (100%)", tip);
            StringAssert.Contains("Estimated Subtree Cost: 0.0032831", tip);
            StringAssert.Contains("Estimated Row Size: 41 KB", tip, "DataSizeTypeConverter：42254B→41 KB");
            StringAssert.Contains("Ordered: True", tip, "xsd:boolean 归一化");
            // footer：Object 拍平含 Index Kind；Output List [N] 数组形态（正文截 100，截断项悬停看全文）
            StringAssert.Contains("Object: Database: [DemoTst], Schema: [dbo], Table: [t_BOMM_GoodsMst], Index: [PK_t_BOMM_GoodsMst], Index Kind: PrimaryKey", flat);
            StringAssert.Contains("[1]: Database: [DemoTst], Schema: [dbo], Table: [t_BOMM_GoodsMst], Column: fGoodsID", flat,
                "OutputList 是 RelOp 级子元素（xsd RelOpType 序列），非算子元素子级");
            StringAssert.Contains("[2]: Column: Expr1002", flat, "数组项子部件缺省时回退列名");
            // 语句节点：QueryPlan 级属性（CachedPlanSize/MemoryGrant KB 化 + DOP）
            var stmt = m.Nodes.Single(n => n.Label == "SELECT");
            var stmtTip = DumpTooltip(stmt);
            StringAssert.Contains("Cached plan size: 8 KB", stmtTip, "KBSizeTypeConverter（KB 入参）");
            StringAssert.Contains("Memory Grant: 1024 KB", stmtTip, "1024KB 未过 10000 阈值保持 KB");
            StringAssert.Contains("Degree of Parallelism: 1", stmtTip);
        }

        // ── 图标（executionPlanOperatorIcons.tsx 原版矢量整体移植）──

        [Test]
        public void IconData_AllLayersParse_CommonOpsCovered()
        {
            int layers = 0, parsed = 0;
            foreach (var kv in SqlPlanIconData.Entries)
            {
                Assert.IsTrue(kv.Value.ViewBox == 32 || kv.Value.ViewBox == 64 || kv.Value.ViewBox == 128,
                    kv.Key + " viewBox 应为 32/64/128");
                foreach (var layer in kv.Value.Layers)
                {
                    layers++;
                    try { System.Windows.Media.Geometry.Parse(layer.Path); parsed++; }
                    catch { Assert.Fail(kv.Key + "/" + layer.Kind + " 路径无法被 WPF Geometry.Parse 解析"); }
                }
            }
            Assert.GreaterOrEqual(layers, 200, "113 枚图标 ≥200 图层");
            Assert.AreEqual(layers, parsed);
            // 常用算子键（camelCase 经 SnakeKey 归一后命中数据表）
            foreach (var k in new[] { "clusteredIndexSeek", "clusteredIndexScan", "tableScan", "indexSeek", "hashMatch",
                "mergeJoin", "nestedLoops", "sort", "filter", "computeScalar", "result", "ifOperator", "keyLookup",
                "iteratorCatchAll", "columnstoreIndexScan", "tableSpool", "parallelism", "streamAggregate",
                "clusteredIndexUpdate", "split", "mergeInterval", "rank", "print", "tableMerge", "rowCountSpool" })
                Assert.IsTrue(SqlPlanIconData.Entries.ContainsKey(SqlPlanIcons.SnakeKey(k)), k + " 应有 mssql 原版矢量");
        }

        private static int RegexCount(string text, string pattern, System.Text.RegularExpressions.RegexOptions options)
        {
            return System.Text.RegularExpressions.Regex.Matches(text, pattern, options).Count;
        }

        private static void AssertOrder(string text, string first, string second)
        {
            int a = text.IndexOf(first, StringComparison.Ordinal);
            int b = text.IndexOf(second, StringComparison.Ordinal);
            Assert.IsTrue(a >= 0 && b >= 0 && a < b, "顺序应为 [" + first + "] 在 [" + second + "] 之前；实际 dump:\n" + text);
        }

        [Test]
        public void Prettify_CamelCase()
        {
            Assert.AreEqual("No Execute Hint", SqlPlanGraphModel.Prettify("NoExecuteHint"));
            Assert.AreEqual("Scan Type", SqlPlanGraphModel.Prettify("ScanType"));
        }

        // ── 图标映射（executionPlanOperatorIcons：camelCase→snake；别名表；缺省 catch-all）──

        [Test]
        public void MapIconKey_CamelCaseAndAliases()
        {
            Assert.AreEqual(SqlPlanOpIcon.ClusteredIndexSeek, SqlPlanIcons.MapIconKey("clusteredIndexSeek"));
            Assert.AreEqual(SqlPlanOpIcon.KeyLookup, SqlPlanIcons.MapIconKey("keyLookup"));
            Assert.AreEqual(SqlPlanOpIcon.KeyLookup, SqlPlanIcons.MapIconKey("bookmarkLookup"), "别名 keyLookup→bookmark_lookup");
            Assert.AreEqual(SqlPlanOpIcon.Spool, SqlPlanIcons.MapIconKey("windowSpool"), "别名 windowSpool→table_spool");
            Assert.AreEqual(SqlPlanOpIcon.Result, SqlPlanIcons.MapIconKey("result"));
            Assert.AreEqual(SqlPlanOpIcon.CatchAll, SqlPlanIcons.MapIconKey("somethingBrandNew"), "缺省 iterator_catch_all");
            Assert.AreEqual(SqlPlanOpIcon.ColumnstoreIndexScan, SqlPlanIcons.MapIconKey("columnstoreIndexScan"));
            Assert.AreEqual(SqlPlanOpIcon.Parallelism, SqlPlanIcons.MapIconKey("parallelism"));
            var m = Build();
            Assert.AreEqual(SqlPlanOpIcon.TableScan, Node(m, "Table Scan").Icon);
            Assert.AreEqual(SqlPlanOpIcon.Result, Node(m, "SELECT").Icon, "语句根=result 图标");
        }

        [Test]
        public void OpKey_StripsSpacesAndHyphens()
        {
            Assert.AreEqual("ClusteredIndexSeek", SqlPlanGraphModel.OpKey("Clustered Index Seek"));
            Assert.AreEqual("HashMatch", SqlPlanGraphModel.OpKey("Hash Match"));
        }

        // ── 索引定义（tooltip Index 悬停；2026-11-04 用户需求）──

        [Test]
        public void IndexDefinition_ConstraintIndexes_UseAlterTable()
        {
            Assert.AreEqual(
                "ALTER TABLE [dbo].[t] ADD CONSTRAINT [PK_t] PRIMARY KEY CLUSTERED ([id] ASC)",
                SqlIndexDefinitionService.Format("dbo", "t", "PK_t", "CLUSTERED", false, true, false, false, "[id] ASC", null, null),
                "主键索引=ALTER TABLE ADD CONSTRAINT PRIMARY KEY");
            Assert.AreEqual(
                "ALTER TABLE [dbo].[t] ADD CONSTRAINT [UQ_t_a] UNIQUE NONCLUSTERED ([a] ASC)",
                SqlIndexDefinitionService.Format("dbo", "t", "UQ_t_a", "NONCLUSTERED", true, false, true, false, "[a] ASC", null, null),
                "唯一约束索引=ALTER TABLE ADD CONSTRAINT UNIQUE");
        }

        [Test]
        public void IndexDefinition_PlainIndex_IncludeAndFilter()
        {
            // 2026-11-04 用户「弹出的 index 定义格式化一下更好看」：普通索引多行排版
            // （CREATE 行 / ON 行 / INCLUDE 行 / WHERE 行）
            Assert.AreEqual(
                "CREATE UNIQUE NONCLUSTERED INDEX [IX_t_a]\nON [dbo].[t] ([a] ASC, [b] DESC)\nINCLUDE ([c], [d])\nWHERE ([flag]=(1))",
                SqlIndexDefinitionService.Format("dbo", "t", "IX_t_a", "NONCLUSTERED", true, false, false, false,
                    "[a] ASC, [b] DESC", "[c], [d]", "([flag]=(1))"),
                "普通索引=多行 CREATE INDEX（唯一标记/键列方向/INCLUDE/过滤谓词）");
            Assert.AreEqual(
                "CREATE CLUSTERED COLUMNSTORE INDEX [CCI_t]\nON [dbo].[t]",
                SqlIndexDefinitionService.Format("dbo", "t", "CCI_t", "CLUSTERED COLUMNSTORE", false, false, false, false, null, null, null),
                "列存索引无键列时不补空括号");
        }

        // ── 折线几何（smooth-step r8：先横后纵再横；等高退化直线）──

        [Test]
        public void SmoothStepPath_OrthogonalRounded()
        {
            var geo = SqlPlanStatementView.SmoothStepPath(100, 0, 300, 60, 8);
            var fig = geo.Figures.First();
            Assert.AreEqual(new System.Windows.Point(100, 0), fig.StartPoint);
            var last = fig.Segments.OfType<System.Windows.Media.LineSegment>().Last();
            Assert.AreEqual(new System.Windows.Point(300, 60), last.Point);
            Assert.Greater(fig.Segments.Count, 2, "先横后纵再横（直角折线带圆角）");
            var flat = SqlPlanStatementView.SmoothStepPath(0, 10, 100, 10, 8);
            Assert.AreEqual(1, flat.Figures.First().Segments.Count, "等高边=单段直线");
        }
    }

    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPlanGraphMssqlUiTests
    {
        [SetUp]
        public void ResetIndexDefinitionState()
        {
            SqlIndexDefinitionService.TestQuery = null;
            SqlIndexDefinitionService.ResetForTests();
        }

        private const string IndexDoc =
            "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
            "<StmtSimple StatementText=\"SELECT 1\" StatementType=\"SELECT\" StatementSubTreeCost=\"1\">" +
            "<QueryPlan><RelOp PhysicalOp=\"Index Seek\" LogicalOp=\"Index Seek\" EstimateRows=\"1\" EstimateExecutions=\"1\" TotalSubtreeCost=\"1\" NodeId=\"0\">" +
            "<IndexScan Ordered=\"1\" ScanType=\"SEEK\"><Object Database=\"[db]\" Schema=\"[dbo]\" Table=\"[t]\" Index=\"[IX_t_b]\" Alias=\"[i]\"/>" +
            "<SeekPredicates><SeekPredicateNew><PrefixKeys><RangeColumns><ColumnReference Column=\"b\"/></RangeColumns></PrefixKeys></SeekPredicateNew></SeekPredicates>" +
            "</IndexScan></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";

        [Test]
        public void Tooltip_IndexEntry_HoverShowsDefinition()
        {
            // 2026-11-04 用户需求「tooltips 中的 index 是否可以显示它的定义，secondary tooltips 中显示」：
            // Object footer 的 Index 段挂悬停定义（CREATE INDEX/ALTER TABLE），正文截断/全文提示保持原样。
            SqlIndexDefinitionService.TestQuery = (sql, pars) =>
            {
                var res = new SqlBatchResult { Ok = true };
                var set = new SqlResultSet();
                if (sql.Contains("filter_definition"))
                    set.Rows.Add(new List<string> { "([flag]=(1))" });
                else
                    set.Rows.Add(new List<string> { "NONCLUSTERED", "0", "0", "0", "0", "[b] ASC", "[c]" });
                res.Sets.Add(set);
                return res;
            };
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { IndexDoc }));
            Assert.AreEqual(
                "CREATE NONCLUSTERED INDEX [IX_t_b]\nON [dbo].[t] ([b] ASC)\nINCLUDE ([c])\nWHERE ([flag]=(1))",
                control.GuiTestTooltipIndexDefinitionOf(1), "Index 悬停定义（多行格式化+过滤谓词合并）");
            Assert.AreEqual(
                control.GuiTestTooltipIndexDefinitionOf(1), control.GuiTestTooltipTitleIndexDefinitionOf(1),
                "标题标识行 [t].[IX_t_b] 的索引名段同一悬停定义（2026-11-04 用户反馈红框处无提示）");
            var seg = control.GuiTestTooltipIndexSegmentOf(1).Split('|');
            Assert.AreEqual("Run", seg[0], "Index 段是普通 Run——不做 Hyperlink 样式/链接交互，仅悬停热区");
            Assert.AreEqual(
                ((System.Windows.Media.SolidColorBrush)WpfToken.TooltipSecondaryBg).Color.ToString(), seg[1],
                "二级浮层底色比主浮层压一档");
            Assert.AreNotEqual(
                ((System.Windows.Media.SolidColorBrush)WpfToken.TooltipBg).Color.ToString(), seg[1]);
            StringAssert.StartsWith("Index: [IX_t_b]", seg[2], "段文本与原 footer 逐字一致");
            var objRow = control.GuiTestTooltipAuditOf(1).First(r => r.Split('\t')[0].Contains("Index: [IX_t_b]"));
            StringAssert.Contains("Database: [db], Schema: [dbo], Table: [t]", objRow.Split('\t')[0], "footer 显示串不变（段仅承载提示）");
            StringAssert.Contains(", Alias: [i]", objRow.Split('\t')[0], "Index 段后的文本仍完整");
        }

        [Test]
        public void Tooltip_IndexEntry_NoConnection_ShowsOfflineNote()
        {
            // 2026-11-04 用户反馈「鼠标悬于 Index 上什么都没看见」：旧版无连接压根不挂、
            // 取不到定义即静默卸下——两级失败全无声。现恒挂提示：无连接=说明原因
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { IndexDoc }));
            StringAssert.Contains("未连接", control.GuiTestTooltipIndexDefinitionOf(1),
                "无连接（打开 .sqlplan 文件场景）也挂提示并说明原因");
            StringAssert.Contains("未连接", control.GuiTestTooltipTitleIndexDefinitionOf(1),
                "标题索引名段同样给出未连接说明");
            var seg = control.GuiTestTooltipIndexSegmentOf(1).Split('|');
            Assert.AreEqual("Run", seg[0], "未连接时 Index 段仍是普通 Run");
            Assert.AreEqual(
                ((System.Windows.Media.SolidColorBrush)WpfToken.TooltipSecondaryBg).Color.ToString(), seg[1],
                "未连接时二级浮层仍挂（内容=未连接说明）");
        }

        [Test]
        public void Tooltip_IndexEntry_NotFound_ShowsNote()
        {
            SqlIndexDefinitionService.TestQuery = (sql, pars) => new SqlBatchResult { Ok = true };
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { IndexDoc }));
            StringAssert.Contains("未找到", control.GuiTestTooltipIndexDefinitionOf(1),
                "目录查不到（空结果集）不再静默卸下——给出未找到说明");
        }

        [Test]
        public void Tooltip_IndexEntry_QueryThrows_ShowsErrorNote()
        {
            SqlIndexDefinitionService.TestQuery = (sql, pars) => { throw new InvalidOperationException("boom-连接被占"); };
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { IndexDoc }));
            var text = control.GuiTestTooltipIndexDefinitionOf(1);
            StringAssert.Contains("查询失败", text, "查询异常给出失败说明");
            StringAssert.Contains("boom-连接被占", text, "失败说明带异常简讯");
        }

        [Test]
        public void Tooltip_FooterFullTextTip_InlineIndexDefinition()
        {
            // 2026-11-04 用户「二次 tooltips（截断详情）中有 index——弹出定义更合理」：
            // footer 全文悬停浮层内嵌「索引定义」块（分隔线+小标题+格式化脚本；三级 ToolTip
            // 嵌套行为不稳，内嵌所见即所得）
            SqlIndexDefinitionService.TestQuery = (sql, pars) =>
            {
                var res = new SqlBatchResult { Ok = true };
                var set = new SqlResultSet();
                if (!sql.Contains("filter_definition"))
                    set.Rows.Add(new List<string> { "NONCLUSTERED", "0", "0", "0", "0", "[b] ASC", null });
                res.Sets.Add(set);
                return res;
            };
            var doc = IndexDoc
                .Replace("[t]", "[t_long_table_name_xxxxxxxxxx]")
                .Replace("[IX_t_b]", "[IX_long_index_name_yyyyyyyyyy]");
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { doc }));
            var parts = control.GuiTestTooltipFullTextIndexDefinitionOf(1).Split('\t');
            Assert.AreEqual(2, parts.Length, "全文浮层返回=全文+内嵌定义两块");
            StringAssert.Contains("Database: [db], Schema: [dbo], Table: [t_long_table_name_xxxxxxxxxx]", parts[0], "全文完整呈现");
            StringAssert.Contains("Index: [IX_long_index_name_yyyyyyyyyy]", parts[0], "全文含索引名");
            Assert.AreEqual(
                "CREATE NONCLUSTERED INDEX [IX_long_index_name_yyyyyyyyyy]\nON [dbo].[t_long_table_name_xxxxxxxxxx] ([b] ASC)",
                parts[1], "内嵌定义=多行格式化脚本");
        }

        [Test]
        public void HeaderTooltipProps_Render()
        {
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> {
                "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
                "<StmtSimple StatementText=\"SELECT 1\" StatementType=\"SELECT\" StatementSubTreeCost=\"1\">" +
                "<QueryPlan><RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"5\" TotalSubtreeCost=\"1\" NodeId=\"0\"><TableScan>" +
                "<Object Database=\"[db]\" Table=\"[t]\"/>" +
                "<RunTimeInformation><RunTimeCountersPerThread Thread=\"0\" ActualRows=\"7\" ActualExecutions=\"1\"/></RunTimeInformation>" +
                "</TableScan></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>" }));
            var headers = control.GuiTestHeaders;
            Assert.AreEqual(1, headers.Count);
            StringAssert.StartsWith("Query 1:  Query cost (relative to the script):  100.00%", headers[0],
                "mssql 头部原文（双空格+两位小数）");
            // 节点 id：0=SELECT、1=Table Scan
            var props = control.GuiTestOpenProps(1);
            StringAssert.Contains("Table Scan", props);
            StringAssert.Contains("Actual Number of Rows for All Executions: 7", props, "属性面板（mssql 模板名）");
            var tip = control.GuiTestTooltipOf(1);
            StringAssert.Contains("Actual Number of Rows for All Executions: 7", tip, "点击 tooltip 同口径");
            StringAssert.DoesNotContain("Physical Operation:", tip, "skipFirst：首行名不重复");
        }

        [Test]
        public void Tooltip_LongText_KeepsEllipsis_HoverTipShowsFull()
        {
            // 2026-11-04 用户二次裁定「还是显示原来的截断信息，但鼠标置于其上时再显示一个 tips
            // 用来显示完整的信息」：正文恢复标题截 50/footer 截 100/指标列省略号；仅被截断项
            // 挂悬停全文提示（短值不弹重复提示）。
            const string LongTable = "[t_very_long_table_name_for_tooltip_full_text_check_0123456789]";
            const string LongIndex = "[IX_very_long_index_name_for_tooltip_full_text_check_0123456789]";
            const string LongColumn = "[c_very_long_column_name_for_output_list_full_text_check_0123456789]";
            var doc =
                "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
                "<StmtSimple StatementText=\"SELECT 1\" StatementType=\"SELECT\" StatementSubTreeCost=\"1\">" +
                "<QueryPlan><RelOp PhysicalOp=\"Clustered Index Seek\" LogicalOp=\"Clustered Index Seek\" EstimateRows=\"1\" EstimateExecutions=\"1\" TotalSubtreeCost=\"1\" NodeId=\"0\">" +
                "<OutputList>" +
                "<ColumnReference Database=\"[db]\" Schema=\"[dbo]\" Table=\"" + LongTable + "\" Column=\"" + LongColumn + "\"/>" +
                "<ColumnReference Database=\"[db]\" Schema=\"[dbo]\" Table=\"" + LongTable + "\" Column=\"" + LongColumn + "2\"/>" +
                "</OutputList>" +
                "<IndexScan Ordered=\"1\" ScanType=\"SEEK\"><Object Database=\"[db]\" Schema=\"[dbo]\" Table=\"" + LongTable + "\" Index=\"" + LongIndex + "\"/>" +
                "<SeekPredicates><SeekPredicateNew><PrefixKeys><RangeColumns><ColumnReference Column=\"" + LongColumn + "\"/></RangeColumns></PrefixKeys></SeekPredicateNew></SeekPredicates>" +
                "</IndexScan></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { doc }));
            var audit = control.GuiTestTooltipAuditOf(1);
            Assert.IsNotNull(audit, "RelOp 节点 id=1");
            // 行格式：Text \t TextTrimming \t TextWrapping \t 悬停全文提示
            var titleFull = LongTable + "." + LongIndex;
            var titleRow = audit.First(r => r.Split('\t')[3] == titleFull);
            var titleDisplay = titleRow.Split('\t')[0];
            StringAssert.EndsWith("...", titleDisplay, "标题恢复截断省略号（旧 50 字符）");
            Assert.LessOrEqual(titleDisplay.Length, 53, "标题显示长度=50+...");
            var footRow = audit.First(r => r.Split('\t')[3].Contains(LongColumn) && r.Split('\t')[0].StartsWith("[1]:"));
            var footDisplay = footRow.Split('\t')[0];
            StringAssert.EndsWith("...", footDisplay, "footer 恢复截断省略号（旧 100 字符）");
            Assert.LessOrEqual(footDisplay.Length, 103, "footer 显示长度=100+...");
            Assert.Greater(footRow.Split('\t')[3].Length, 300, "悬停提示携带全文（371 字符）");
            var shortVal = audit.First(r => r.Split('\t')[0] == "1");
            Assert.AreEqual("", shortVal.Split('\t')[3], "未截断的短值不弹重复提示");
            foreach (var row in audit.Where(r => r.Split('\t')[0].EndsWith("...")))
                Assert.AreNotEqual("", row.Split('\t')[3], "任何截断项都必须有悬停全文提示：" + row.Split('\t')[0]);
        }

        [Test]
        public void ScrollBars_PlanPageAndProps_UseSubtleStyle()
        {
            // 2026-11-04 用户实录「编辑器和结果区的右侧还有那么宽的东西」：计划页原来用系统
            // 滚动条（箭头钮+灰轨常显），是结果区右缘唯一残留的原生样式——统一成编辑器同款
            // 细条（16px 轨道/空闲 10px 淡药丸/无系统箭头钮）。
            var control = new SqlPlanGraphControl();
            control.SetModel(SqlPlanGraphModel.Build(new List<string> { IndexDoc }));
            Assert.AreEqual("page=subtle props=subtle", control.GuiTestScrollBarStyles,
                "计划页与属性面板滚动条都装细条样式");
        }
    }
}

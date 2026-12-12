using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfPath = System.Windows.Shapes.Path;
using static WinAgent.Sql.Plugin.SqlPlanGraphModel;
using System.Xml;
using System.Xml.Linq;

namespace WinAgent.Sql.Plugin
{
    // ── 图形执行计划（2026-11-02 用户裁定：按 VS Code mssql 插件源码完全复刻——推翻同日早前
    //    「跟 SSMS 中的一样」裁定；10-26 首次复刻的形态亦以本轮逐文件核对为准）──
    // 权威来源（逐文件比对移植）：
    // · microsoft/vscode-mssql  extensions/mssql/src/webviews/pages/ExecutionPlan/
    //   executionPlanModel.ts（布局=azdataGraph 移植：setX 递归列距 + LayoutFrontier 纵向堆叠、
    //     边粗=log10 行数、行数标签紧凑格式）、reactFlowExecutionPlan.tsx/.css（节点 80×80、
    //     图标(25,17)30×30、cost 顶部居中、label top49 行高14、折叠钮 14×14、把手(23/57,32)、
    //     smooth-step r8、箭头父端指左、行数胶囊右对齐贴子端、选中/高亮圈、tooltip 520px）、
    //     executionPlanEdgeGeometry.ts（箭头 8×9）、executionPlanTooltip.ts（标题/描述/指标/footer、
    //     skipFirst、截断 50/100）、findNodes.tsx（属性+比较符查找）、highlightExpensiveOperations.tsx
    //     （7 指标）、properties.tsx（属性面板：排序/展开全部/筛选/全值）、reactFlowIconMenu.tsx
    //     （右侧图标条 12 钮）、executionPlanHeader.tsx（成本头+查询行+缺失索引推荐条）、
    //     executionPlanOperatorIcons.tsx（camelCase→snake_case 图标映射，缺省 iterator_catch_all）、
    //     executionPlanViewport.ts（缩放锚点/滚轮平移边界 clamp）
    // · microsoft/sqltoolsservice  src/Microsoft.SqlTools.ServiceLayer/ExecutionPlan/
    //   ExecutionPlanGraphUtils.cs + ShowPlan/{Node,PropertyFactory,OperationTable,Edge,
    //   RunTimeCounters,RelOpTypeParser,XmlPlanNodeBuilder,ObjectWrapperTypeConverter}.cs：
    //     节点数据口径（Cost=subtree−Σ子、RelativeCost 相对语句根、cost 串 "0.##%"、行数串
    //     ActualRows??round(est×execs)、DisplayName=物理名\n[表].[索引] [别名] 或 (逻辑名)、
    //     语句根节点（SELECT/result 图标）、属性模板表（显示名/顺序/入 tooltip/长串）、
    //     RunTimeInformation→Actual 全家嵌套（ActualElapsedms 取 Max 其余取 Total）、
    //     边属性=子节点 6 属性拷贝+EstimatedDataSize、KeyLookup/Columnstore 特判、徽章）
    // 与 SSMS 形态的可见差异（本轮裁定的落点）：根在左、子向右；算子名无 "(Clustered)" 后缀；
    // 行数标签预估/实际两档都显示（紧凑格式）；边粗 log 刻度；节点无卡片底。

    /// <summary>属性条目（mssql ExecutionPlanGraphElementProperty 对应物：显示名/顺序/入 tooltip/长串）。</summary>
    public sealed class SqlPlanProp
    {
        public string Name;
        public string Value;
        public List<SqlPlanProp> Children = new List<SqlPlanProp>();
        /// <summary>长值（谓词/输出列表）——tooltip 排底部、面板可展开（mssql positionAtBottom）。</summary>
        public bool Long;
        /// <summary>进悬停/点击 tooltip（mssql showInTooltip——模板外的属性默认 false）。</summary>
        public bool ShowInTooltip;
        /// <summary>显示顺序（mssql displayOrder——模板外的属性默认 int.MaxValue 垫底）。</summary>
        public int DisplayOrder = int.MaxValue;
        /// <summary>同 DisplayOrder 内的次序（STS 属性袋插入序=模型声明序；List.Sort 不稳定须显式定序）。</summary>
        public int Tie;
        /// <summary>tooltip 按子项拍平（STS ExpandableObjectWrapper/数组嵌套：Object/Output List 等；谓词是 string 不拍）。</summary>
        public bool FlattenChildren;
    }

    /// <summary>徽章（mssql BadgeType：Warning/CriticalWarning/Parallelism；tooltip="Warnings"/"Parallel Execution"）。</summary>
    public enum SqlPlanBadgeType { Warning, CriticalWarning, Parallelism }

    public sealed class SqlPlanBadge
    {
        public SqlPlanBadgeType Type;
        public string Tooltip;
    }

    /// <summary>缺失索引推荐（mssql ExecutionPlanRecommendation 对应物：caption+脚本+说明头）。</summary>
    public sealed class SqlPlanMissingIndex
    {
        public string ImpactRaw;                 // XML 原文（"0.9553"）
        public double ImpactPercent;             // ×100（显示 "Impact 95.5%"）
        public string Database, Schema, Table;
        public List<string> EqualityColumns = new List<string>();
        public List<string> InequalityColumns = new List<string>();
        public List<string> IncludeColumns = new List<string>();

        /// <summary>CREATE 脚本（STS XmlPlanNodeBuilder 模板原文——占位索引名，列逗号无空格）。</summary>
        public string Script()
        {
            var cols = string.Join(",", EqualityColumns.Concat(InequalityColumns).ToArray());
            var sb = new StringBuilder();
            sb.Append("CREATE NONCLUSTERED INDEX [<Name of Missing Index, sysname,>]").Append('\n')
              .Append("ON ").Append(Schema).Append('.').Append(Table).Append(" (").Append(cols).Append(")").Append('\n');
            if (IncludeColumns.Count > 0) sb.Append("INCLUDE (").Append(string.Join(",", IncludeColumns.ToArray())).Append(")");
            return sb.ToString();
        }

        /// <summary>caption（STS SR.MissingIndexFormat："Missing Index (Impact {0}): {1}"）。</summary>
        public string Caption()
        {
            return "Missing Index (Impact " + ImpactRaw + "): " + Script().Replace("\n", " ");
        }

        /// <summary>带说明头的完整文本（STS ParseMissingIndexQueryText 同款语义——USE 库+GO 包裹）。</summary>
        public string QueryWithDescription(string sourceName)
        {
            return "/*\nMissing Index Details from " + sourceName + "\n" +
                   "The Query Processor estimates that implementing the following index could improve the query cost by " +
                   ImpactRaw + "%.\n*/\n\nUSE " + Database + "\nGO\n" + Script() + "\nGO\n";
        }
    }

    /// <summary>图形计划节点+边+布局（纯逻辑，无库可测；测量函数带 canvas 不可用回退）。</summary>
    public sealed class SqlPlanGraphNode
    {
        public int Id;
        public string Type;                // mssql 图标键（camelCase，如 clusteredIndexSeek——Operation.Image）
        public SqlPlanOpIcon Icon;
        public string Name;                // 完整显示名（可两行，\n 连接）
        public List<string> NameLines = new List<string>();   // 图标下文字行=Name 拆行（mssql subtext）
        public string Label { get { return NameLines.Count > 0 ? NameLines[0] : Name; } }   // 兼容旧测试面
        public string Description;         // 算子描述（tooltip 描述行）
        public double Cost;                // 算子成本 = subtree − Σ子 subtree（≥0）
        public double SubtreeCost;
        public double RelativeCost;        // Cost / 语句根 subtree
        public string CostDisplayString;   // "0.##%"（<20 节点图取整）
        public string RowCountDisplayString;   // ActualRows ?? round(EstimateRows×EstimateExecutions)
        public double? ActualRows;         // Σ线程
        public double? ActualRowsRead;
        public double? EstimateRows;
        public double? EstimateExecutions;
        public double EstimateRowsAllExecs;
        public double? AvgRowSize;
        public double? EstimatedRowsRead;
        public double ElapsedMs;           // ActualTimeStatistics.ActualElapsedms —— 跨线程取 Max
        public double ElapsedCpuMs;        // ActualCPUms —— 跨线程求和
        public bool HasWarnings, HasCriticalWarnings, IsParallel;
        public bool HasActual;
        public int Depth;
        public double X, Y;                // 80×80 节点盒左上角（mssql：根在左，子向右）
        public double SelectionW, SelectionH;   // 选中圈尺寸（label 宽高外溢 80×80 的部分）
        public List<int> ChildIds = new List<int>();
        public bool HasChildren { get { return ChildIds.Count > 0; } }
        public List<SqlPlanProp> Properties = new List<SqlPlanProp>();
        public List<SqlPlanBadge> Badges = new List<SqlPlanBadge>();
        public override string ToString() { return Label + " " + CostDisplayString; }
    }

    public sealed class SqlPlanGraphEdge
    {
        public int ParentId, ChildId;
        /// <summary>行数=子节点 max(ActualRowsRead, ActualRows) ?? est（STS Edge.RowCount）。</summary>
        public double RowCount;
        public double RowSize;             // 子节点 AvgRowSize
        public double Weight;              // 线宽=0.5+0.75·log10(行数)，夹 [0.5,6]
        public List<SqlPlanProp> Properties = new List<SqlPlanProp>();   // 边 tooltip（子节点 6 属性拷贝+EstimatedDataSize）
    }

    /// <summary>单语句图（mssql ExecutionPlanGraph 对应物：根=语句节点（SELECT）+缺失索引+总成本）。</summary>
    public sealed class SqlPlanStatementGraph
    {
        public string QueryText;
        public int Index;                          // Query N
        /// <summary>本语句的源计划 XML 文档（「引用到会话」右键 Format 同源用，2026-11-04；
        /// 与 QueryText/Index 同在 Build 逐语句挂）。</summary>
        public string SourceDoc;
        /// <summary>本语句在所属 doc 内的 1 基序号（多语句批混在一个 doc 时单语句过滤用，
        /// 2026-11-04；Index 是跨 doc 拍平序，与 Format 的 stmt N 同口径）。</summary>
        public int DocOrdinal;
        public double TotalCost;                   // 根.cost+根.subtree（头部百分比分子）
        public double CostPctOfBatch;              // 相对整批（"Query N:  Query cost (relative to the script):  X.XX%"）
        public int RootNodeId;
        public List<int> RootIds = new List<int>();    // 语句节点 id（兼容旧面；并行计划单语句节点多算子子）
        public List<int> NodeIds = new List<int>();
        public List<SqlPlanMissingIndex> MissingIndexes = new List<SqlPlanMissingIndex>();
    }

    public sealed class SqlPlanGraphModel
    {
        public const int NodeCap = 200;
        // mssql 布局常量（executionPlanModel.ts 原值）
        public const double NodeW = 80, NodeH = 80;
        public const double MinRankWidth = 80;
        public const double MaxLabelWidth = 200;
        public const double RankPadding = 40;
        public const double MinRowSpacing = 105;
        public const double GraphPadding = 25;
        public const double LabelTop = 49;          // reactFlow css：label top=49px
        public const double LabelLineHeight = 14;   // 行高 14px
        public const double EdgeCornerRadius = 8;   // smooth-step 圆角
        public const double ArrowLen = 8, ArrowHalfHeight = 4.5;   // 箭头 8×9（edgeGeometry.ts）
        public const double RowCountLabelGap = 6;   // 行数标签与子算子间距

        public List<SqlPlanGraphNode> Nodes = new List<SqlPlanGraphNode>();
        public List<SqlPlanGraphEdge> Edges = new List<SqlPlanGraphEdge>();
        public List<SqlPlanStatementGraph> Statements = new List<SqlPlanStatementGraph>();
        /// <summary>全部源文档浅拷贝（「引用到会话」全部计划 Format 同源用，2026-11-04）。</summary>
        public List<string> SourceDocs = new List<string>();
        public double Width, Height;
        public bool Truncated;
        /// <summary>档位存档（mssql 无档位差异：行数一律「有实际用实际」——字段仅供宿主标注）。</summary>
        public bool ActualPlan;

        // ── 构建 ──

        public static SqlPlanGraphModel Build(List<string> docs) { return Build(docs, false); }

        public static SqlPlanGraphModel Build(List<string> docs, bool actualPlan)
        {
            var m = new SqlPlanGraphModel { ActualPlan = actualPlan };
            if (docs == null) return m;
            m.SourceDocs = new List<string>(docs);   // 源文档全量存档（引用-全部计划用；解析失败的 doc 同存——Format 对坏 doc 有降级）
            foreach (var doc in docs)
            {
                XDocument x;
                try
                {
                    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                    using (var rd = XmlReader.Create(new StringReader(doc), settings)) x = XDocument.Load(rd);
                }
                catch { continue; }
                int docOrdinal = 0;
                foreach (var st in Desc(x.Root, "StmtSimple"))
                {
                    if (m.Nodes.Count >= NodeCap) { m.Truncated = true; break; }
                    docOrdinal++;
                    var sg = new SqlPlanStatementGraph
                    {
                        QueryText = Attr(st, "StatementText") ?? "",
                        Index = m.Statements.Count + 1,
                        SourceDoc = doc,
                        DocOrdinal = docOrdinal,
                    };
                    // 语句根节点（mssql 图形根=SELECT 语句节点，result 图标，挂着全部顶层算子）
                    if (m.Nodes.Count < NodeCap)
                    {
                        var stmtNode = m.AddStatementNode(st, sg);
                        foreach (var relRoot in Desc(st, "QueryPlan").SelectMany(qp => Kids(qp, "RelOp")).Where(r => !IsNested(r)))
                        {
                            if (m.Nodes.Count >= NodeCap) { m.Truncated = true; break; }
                            var childId = m.AddSubtree(relRoot, sg, stmtNode);
                            if (childId >= 0) m.Link(stmtNode, childId);
                        }
                        sg.TotalCost = m.Nodes[sg.RootNodeId].Cost + m.Nodes[sg.RootNodeId].SubtreeCost;
                    }
                    foreach (var g in Desc(st, "MissingIndexGroup"))
                    {
                        var mi = g.Elements().FirstOrDefault(e => e.Name.LocalName == "MissingIndex");
                        if (mi == null) continue;
                        double impact;
                        double.TryParse(Attr(g, "Impact"), NumberStyles.Float, CultureInfo.InvariantCulture, out impact);
                        sg.MissingIndexes.Add(new SqlPlanMissingIndex
                        {
                            ImpactRaw = Attr(g, "Impact"),
                            ImpactPercent = impact <= 1 ? impact * 100 : impact,
                            Database = Attr(mi, "Database"),
                            Schema = Attr(mi, "Schema"),
                            Table = Attr(mi, "Table"),
                            EqualityColumns = Cols(mi, "EQUALITY"),
                            InequalityColumns = Cols(mi, "INEQUALITY"),
                            IncludeColumns = Cols(mi, "INCLUDE"),
                        });
                    }
                    if (sg.NodeIds.Count > 0) m.Statements.Add(sg);
                }
                if (m.Nodes.Count >= NodeCap) { m.Truncated = true; break; }
            }
            // 头部成本百分比：语句总成本 / 整批 Σ（mssql getQueryCostPercentage：toFixed(2)）
            var total = m.Statements.Sum(s => s.TotalCost);
            foreach (var s in m.Statements)
                s.CostPctOfBatch = total > 0 ? s.TotalCost / total * 100.0 : 0;
            // 事后遍历：Cost/RelativeCost 依赖完整子树 + 语句根 subtree（先建树再算成本）
            foreach (var sg in m.Statements)
                m.ComputeCosts(sg);
            m.Layout();
            return m;
        }

        private static List<string> Cols(XElement missingIndex, string usage)
        {
            var list = new List<string>();
            foreach (var cg in missingIndex.Elements().Where(e => e.Name.LocalName == "ColumnGroup" && Attr(e, "Usage") == usage))
                foreach (var c in cg.Elements().Where(e => e.Name.LocalName == "Column"))
                    list.Add(Attr(c, "Name"));
            return list;
        }

        /// <summary>语句根节点（StatementParser：StatementType→Statements 表；属性=语句级条目）。</summary>
        private SqlPlanGraphNode AddStatementNode(XElement st, SqlPlanStatementGraph sg)
        {
            var stmtType = Attr(st, "StatementType") ?? "SELECT";
            var n = new SqlPlanGraphNode
            {
                Id = Nodes.Count,
                Type = stmtType == "COND" ? "ifOperator" : "result",
                Name = stmtType,
                NameLines = { stmtType },
                Description = null,   // 语句无描述（Statements 表 description=null）
                SubtreeCost = D(Attr(st, "StatementSubTreeCost")),
                Depth = 0,
            };
            n.Icon = SqlPlanIcons.MapIconKey(n.Type);
            n.CostDisplayString = "";
            Nodes.Add(n);
            sg.NodeIds.Add(n.Id);
            sg.RootNodeId = n.Id;
            sg.RootIds.Add(n.Id);
            BuildStatementProperties(n, st);
            return n;
        }

        private void Link(SqlPlanGraphNode parent, int childId)
        {
            parent.ChildIds.Add(childId);
            var child = Nodes[childId];
            var rowCount = child.ActualRowsRead.HasValue && child.ActualRows.HasValue
                ? Math.Max(child.ActualRowsRead.Value, child.ActualRows.Value)
                : child.ActualRowsRead ?? child.ActualRows
                  ?? child.EstimateRows ?? 0;   // StatementEstRows 兜底在 AddSubtree 已并入 EstimateRows 语义
            var e = new SqlPlanGraphEdge
            {
                ParentId = parent.Id,
                ChildId = childId,
                RowCount = rowCount,
                RowSize = child.AvgRowSize ?? 0,
            };
            e.Weight = EdgeWeight(e.RowCount);
            BuildEdgeProperties(e, child);
            Edges.Add(e);
        }

        /// <summary>RelOp 子树 → 节点（STS 口径：显示名两行/cost 串/行数串/徽章/属性包）。</summary>
        private int AddSubtree(XElement relOp, SqlPlanStatementGraph sg, SqlPlanGraphNode parent)
        {
            var opEl = OpEl(relOp);
            string physicalRaw = Attr(relOp, "PhysicalOp") ?? "";
            string logicalRaw = Attr(relOp, "LogicalOp") ?? "";
            string physicalKey = OpKey(physicalRaw);
            string logicalKey = OpKey(logicalRaw);
            // KeyLookup 特判（SQLBU#434739：Lookup=true 的 ClusteredIndexSeek 显示为 Key Lookup）
            if (Attr(relOp, "Lookup") == "1" || string.Equals(Attr(relOp, "Lookup"), "true", StringComparison.OrdinalIgnoreCase))
            {
                if (physicalKey == "ClusteredIndexSeek") physicalKey = "KeyLookup";
                if (logicalKey == "ClusteredIndexSeek") logicalKey = "KeyLookup";
            }
            // Columnstore 特判（扫描看本节点 Storage；DML 看 Object Storage）
            if (physicalKey == "IndexScan" || physicalKey == "ClusteredIndexScan")
            {
                if (Attr(relOp, "Storage") == "ColumnStore") physicalKey = "ColumnstoreIndexScan";
            }
            else
            {
                var objStorage = opEl == null ? null : opEl.Elements().Where(e2 => e2.Name.LocalName == "Object")
                    .Select(o => Attr(o, "Storage")).FirstOrDefault(s2 => s2 != null);
                if (objStorage == "ColumnStore" && physicalKey.EndsWith("Delete", StringComparison.Ordinal))
                    physicalKey = "ColumnstoreIndexDelete";
                else if (objStorage == "ColumnStore" && physicalKey.EndsWith("Insert", StringComparison.Ordinal))
                    physicalKey = "ColumnstoreIndexInsert";
                else if (objStorage == "ColumnStore" && physicalKey.EndsWith("Merge", StringComparison.Ordinal))
                    physicalKey = "ColumnstoreIndexMerge";
                else if (objStorage == "ColumnStore" && physicalKey.EndsWith("Update", StringComparison.Ordinal))
                    physicalKey = "ColumnstoreIndexUpdate";
            }
            string physicalName = SqlPlanOpCatalog.DisplayName(physicalKey) ?? physicalRaw;
            string logicalName = SqlPlanOpCatalog.DisplayName(logicalKey) ?? logicalRaw;
            string image = SqlPlanOpCatalog.Image(physicalKey, logicalKey) ?? "iteratorCatchAll";

            var n = new SqlPlanGraphNode
            {
                Id = Nodes.Count,
                Type = image,
                SubtreeCost = D(Attr(relOp, "TotalSubtreeCost")),
                Description = SqlPlanOpCatalog.Description(physicalKey) ?? SqlPlanOpCatalog.Description(logicalKey),
                EstimateRows = DOrNull(Attr(relOp, "EstimateRows")) ?? DOrNull(Attr(relOp, "StatementEstRows")),
                EstimateExecutions = DOrNull(Attr(relOp, "EstimateExecutions")),
                AvgRowSize = DOrNull(Attr(relOp, "AvgRowSize")),
                EstimatedRowsRead = DOrNull(Attr(relOp, "EstimatedRowsRead")),
            };
            if (n.EstimateExecutions == null)
            {
                var reb = DOrNull(Attr(relOp, "EstimateRebinds"));
                var rwd = DOrNull(Attr(relOp, "EstimateRewinds"));
                if (reb.HasValue && rwd.HasValue) n.EstimateExecutions = reb.Value + rwd.Value + 1;   // STS：rebinds+rewinds+1
            }
            n.EstimateRowsAllExecs = (n.EstimateRows ?? 0) * (n.EstimateExecutions ?? 0);
            n.Icon = SqlPlanIcons.MapIconKey(n.Type);
            n.NameLines.Add(physicalName);
            // 第二行：对象 → [Table].[Index] [Alias]（STS GetObjectNameForDisplay——不带库/模式）；否则逻辑名≠物理名时 (逻辑名)
            var objEl = opEl == null ? null : opEl.Elements().FirstOrDefault(e2 => e2.Name.LocalName == "Object");
            if (objEl != null)
            {
                var line = MergeString(".", Attr(objEl, "Table"), Attr(objEl, "Index"));
                line = MergeString(" ", line, Attr(objEl, "Alias"));
                if (line.Length > 0) n.NameLines.Add(line);
            }
            else if (logicalRaw.Length > 0 && logicalName != physicalName)
            {
                n.NameLines.Add("(" + logicalName + ")");
            }
            n.Name = string.Join("\n", n.NameLines.ToArray());
            Nodes.Add(n);
            sg.NodeIds.Add(n.Id);
            n.Depth = parent.Depth + 1;

            // 运行时计数（RelOpTypeParser：Actual 全家 + ActualTimeStatistics(Max)/IO/MemGrant 组）
            var rti = relOp.Elements().Concat(opEl == null ? new XElement[0] : opEl.Elements())
                .Where(e2 => e2.Name.LocalName == "RunTimeInformation").ToList();
            n.HasActual = rti.Count > 0;
            double rows = 0, rowsRead = 0;
            var elapsed = new List<double>();
            var cpu = new List<double>();
            foreach (var rtc in rti.SelectMany(r => r.Elements()).Where(e2 => e2.Name.LocalName == "RunTimeCountersPerThread"))
            {
                rows += D(Attr(rtc, "ActualRows"));
                rowsRead += D(Attr(rtc, "ActualRowsRead"));
                if (Attr(rtc, "ActualElapsedms") != null) elapsed.Add(D(Attr(rtc, "ActualElapsedms")));
                if (Attr(rtc, "ActualCPUms") != null) cpu.Add(D(Attr(rtc, "ActualCPUms")));
            }
            if (rti.Count > 0)
            {
                n.ActualRows = rows;
                if (rowsRead > 0) n.ActualRowsRead = rowsRead;
                n.ElapsedMs = elapsed.Count > 0 ? elapsed.Max() : 0;   // ActualElapsedms=Max（DisplayTotalCounters=false）
                n.ElapsedCpuMs = cpu.Sum();
            }
            // 行数串（STS GetRowCountDisplayString：有实际用实际；否则 est（有 execs 才乘）四舍五入）
            if (n.ActualRows.HasValue)
                n.RowCountDisplayString = n.ActualRows.Value.ToString("0", CultureInfo.InvariantCulture);
            else
            {
                double rowsEst = n.EstimateRows ?? 0;
                if (n.EstimateExecutions.HasValue) rowsEst *= n.EstimateExecutions.Value;
                n.RowCountDisplayString = Math.Round(rowsEst).ToString("0", CultureInfo.InvariantCulture);
            }

            // 警告/并行徽章（ExecutionPlanGraphUtils.GenerateNodeOverlay）
            var warnEl = (opEl == null ? null : opEl.Elements().FirstOrDefault(e2 => e2.Name.LocalName == "Warnings"))
                ?? relOp.Elements().FirstOrDefault(e2 => e2.Name.LocalName == "Warnings");
            n.HasWarnings = warnEl != null;
            n.HasCriticalWarnings = warnEl != null && warnEl.Elements().Any(w => w.Name.LocalName == "NoJoinPredicate" && Attr(w, "NoJoinPredicate") != "0");
            n.IsParallel = opEl != null && opEl.Elements().Any(e2 => e2.Name.LocalName == "Parallel");
            if (n.HasWarnings)
                n.Badges.Add(new SqlPlanBadge { Type = n.HasCriticalWarnings ? SqlPlanBadgeType.CriticalWarning : SqlPlanBadgeType.Warning, Tooltip = "Warnings" });
            if (n.IsParallel)
                n.Badges.Add(new SqlPlanBadge { Type = SqlPlanBadgeType.Parallelism, Tooltip = "Parallel Execution" });

            // 属性包（模板名/顺序/tooltip/长串 + 运行时分解 + 对象/谓词嵌套 + 未知回退）
            BuildRelOpProperties(n, relOp, opEl, objEl);

            // 子算子（XML 文档序——mssql 不排序）
            var kids = ChildRelOps(relOp).ToList();
            foreach (var k in kids)
            {
                if (Nodes.Count >= NodeCap) { Truncated = true; break; }
                var childId = AddSubtree(k, sg, n);
                if (childId >= 0) Link(n, childId);
            }
            return n.Id;
        }

        private void ComputeCosts(SqlPlanStatementGraph sg)
        {
            var root = Nodes[sg.RootNodeId];
            foreach (var id in sg.NodeIds)
            {
                var n = Nodes[id];
                var childSub = n.ChildIds.Sum(c => Nodes[c].SubtreeCost);
                n.Cost = Math.Max(0, n.SubtreeCost - childSub);
                n.RelativeCost = root.SubtreeCost > 0 ? n.Cost / root.SubtreeCost : 0;
                // Node 级成本属性（STS Node.cs DisplayCost/SubtreeCost：SR.OperatorDisplayCost "{0:0.#######} ({1}%}"；
                // Node 自有属性先入属性袋——同 DisplayOrder 组内排前，插到列表头）
                n.Properties.Insert(0, MakeProp("EstimatedSubtreeCost",
                    n.SubtreeCost.ToString("0.#######", CultureInfo.InvariantCulture)));
                n.Properties.Insert(0, MakeProp("EstimatedOperatorCost",
                    n.Cost.ToString("0.#######", CultureInfo.InvariantCulture)
                    + " (" + (int)Math.Round(n.RelativeCost * 100) + "%)"));
                // cost 串（STS GetNodeCostDisplayString：<20 节点图取整，"0.##%"；语句节点恒空）
                double pct = n.RelativeCost * 100;
                if (n.Type != "result" && n.Type != "ifOperator")
                {
                    if (sg.NodeIds.Count < 20) pct = Math.Round(pct);
                    n.CostDisplayString = pct.ToString("0.##", CultureInfo.InvariantCulture) + "%";
                }
                else n.CostDisplayString = "";
            }
        }

        // ── 属性模板表（PropertyFactory 移植：xml 名 → 显示名/顺序/入 tooltip/长串）──

        private sealed class PropTemplate
        {
            public string Name;
            public int Order;
            public bool Tooltip;
            public bool Long;
            public PropTemplate(string name, int order, bool tooltip, bool longText)
            {
                Name = name; Order = order; Tooltip = tooltip; Long = longText;
            }
        }

        private static readonly Dictionary<string, PropTemplate> PropTemplates = new Dictionary<string, PropTemplate>(StringComparer.Ordinal)
        {
            { "PhysicalOp", new PropTemplate("Physical Operation", 0, true, false) },
            { "LogicalOp", new PropTemplate("Logical Operation", 1, true, false) },
            { "EstimatedExecutionMode", new PropTemplate("Estimated Execution Mode", 2, true, false) },
            { "ActualExecutionMode", new PropTemplate("Actual Execution Mode", 2, true, false) },
            { "Storage", new PropTemplate("Storage", 3, true, false) },
            { "IsGraphDBTransitiveClosure", new PropTemplate("Is GraphDB Transitive Closure", 2, true, false) },
            { "IsInterleavedExecuted", new PropTemplate("IsInterleavedExecuted", 2, true, false) },
            { "IsAdaptive", new PropTemplate("Is Adaptive", 2, true, false) },
            { "AdaptiveThresholdRows", new PropTemplate("Adaptive Threshold Rows", 2, true, false) },
            { "EstimatedJoinType", new PropTemplate("Estimated Join Type", 2, true, false) },
            { "ActualJoinType", new PropTemplate("Actual Join Type", 2, true, false) },
            { "ActualRows", new PropTemplate("Actual Number of Rows for All Executions", 4, true, false) },
            { "ActualRowsRead", new PropTemplate("Number of Rows Read", 4, true, false) },
            { "ActualBatches", new PropTemplate("Actual Number of Batches", 5, true, false) },
            { "StatementText", new PropTemplate("Statement", 6, true, true) },
            { "Predicate", new PropTemplate("Predicate", 6, true, true) },
            { "Values", new PropTemplate("Values", 5, true, true) },
            { "WhereJoinColumns", new PropTemplate("Where (join columns)", 6, true, true) },
            { "ProcName", new PropTemplate("Procedure Name", 6, true, true) },
            { "HighestLevel", new PropTemplate("Highest Level", 6, false, false) },
            { "RollupLevel", new PropTemplate("Rollup Levels", 6, false, false) },
            { "Level", new PropTemplate("Level", 6, false, false) },
            { "Optimized", new PropTemplate("Optimized", 6, false, false) },
            { "WithPrefetch", new PropTemplate("With Prefetch", 6, false, false) },
            { "Prefix", new PropTemplate("Prefix", 6, false, false) },
            { "StartRange", new PropTemplate("Start", 7, false, false) },
            { "EndRange", new PropTemplate("End", 8, false, false) },
            { "RangeColumns", new PropTemplate("Range Columns", 6, false, false) },
            { "RangeExpressions", new PropTemplate("Range Expressions", 6, false, false) },
            { "ScanType", new PropTemplate("Scan Type", 6, false, false) },
            { "ColumnReference", new PropTemplate("Column Reference", 6, false, false) },
            { "Server", new PropTemplate("Server", 6, false, false) },
            { "Database", new PropTemplate("Database", 6, false, false) },
            { "Index", new PropTemplate("Index", 6, false, false) },
            { "Schema", new PropTemplate("Schema", 6, false, false) },
            { "Table", new PropTemplate("Table", 6, false, false) },
            { "Alias", new PropTemplate("Alias", 6, false, false) },
            { "Column", new PropTemplate("Column", 6, false, false) },
            { "ComputedColumn", new PropTemplate("Computed Column", 6, false, false) },
            { "ParameterDataType", new PropTemplate("Parameter Data Type", 6, false, false) },
            { "ParameterCompiledValue", new PropTemplate("Parameter Compiled Value", 6, false, false) },
            { "ParameterRuntimeValue", new PropTemplate("Parameter Runtime Value", 6, false, false) },
            { "CachedPlanSize", new PropTemplate("Cached plan size", 7, true, false) },
            { "UsePlan", new PropTemplate("Use plan", 7, true, false) },
            { "ContainsInlineScalarTsqlUdfs", new PropTemplate("Contains Inline Scalar Tsql Udfs", 7, true, false) },
            { "EstimateIO", new PropTemplate("Estimated I/O Cost", 8, true, false) },
            { "EstimatedOperatorCost", new PropTemplate("Estimated Operator Cost", 8, true, false) },
            { "DegreeOfParallelism", new PropTemplate("Degree of Parallelism", 8, true, false) },
            { "EffectiveDegreeOfParallelism", new PropTemplate("Effective Degree of Parallelism", 8, true, false) },
            { "EstimateCPU", new PropTemplate("Estimated CPU Cost", 9, true, false) },
            { "EstimatedSubtreeCost", new PropTemplate("Estimated Subtree Cost", 9, true, false) },
            { "MemoryGrant", new PropTemplate("Memory Grant", 9, true, false) },
            { "ParameterList", new PropTemplate("Parameter List", 10, false, true) },
            { "ActualExecutions", new PropTemplate("Number of Executions", 10, true, false) },
            { "EstimateExecutions", new PropTemplate("Estimated Number of Executions", 10, true, false) },
            { "Object", new PropTemplate("Object", 12, true, true) },
            { "Argument", new PropTemplate("Argument", 12, false, false) },
            { "IndexKind", new PropTemplate("Index Kind", 203, false, false) },
            { "ActualRebinds", new PropTemplate("Actual Rebinds", 111, true, false) },
            { "ActualRewinds", new PropTemplate("Actual Rewinds", 112, true, false) },
            { "ActualLocallyAggregatedRows", new PropTemplate("Actual Number of Locally Aggregated Rows", 221, true, false) },
            { "ActualElapsedms", new PropTemplate("Actual Elapsed Time (ms)", 221, true, false) },
            { "ActualCPUms", new PropTemplate("Actual Elapsed CPU Time (ms)", 221, true, false) },
            { "ActualScans", new PropTemplate("Actual Scans", 221, true, false) },
            { "ActualLogicalReads", new PropTemplate("Actual Logical Reads", 221, true, false) },
            { "ActualPhysicalReads", new PropTemplate("Actual Physical Reads", 221, true, false) },
            { "ActualPageServerReads", new PropTemplate("Actual Page Server Reads", 221, true, false) },
            { "ActualReadAheads", new PropTemplate("Actual Read Aheads", 221, true, false) },
            { "ActualPageServerReadAheads", new PropTemplate("Actual Page Server Read Aheads", 221, true, false) },
            { "ActualLobLogicalReads", new PropTemplate("Actual Lob Logical Reads", 221, true, false) },
            { "ActualLobPhysicalReads", new PropTemplate("Actual Lob Physical Reads", 221, true, false) },
            { "ActualLobPageServerReads", new PropTemplate("Actual Lob Page Server Reads", 221, true, false) },
            { "ActualLobReadAheads", new PropTemplate("Actual Lob Read Aheads", 221, true, false) },
            { "ActualLobPageServerReadAheads", new PropTemplate("Actual Lob Page Server Read Aheads", 221, true, false) },
            { "ActualIOStatistics", new PropTemplate("Actual I/O Statistics", 221, true, false) },
            { "ActualTimeStatistics", new PropTemplate("Actual Time Statistics", 221, true, false) },
            { "ActualMemoryGrantStats", new PropTemplate("Memory Usage", 221, false, false) },
            { "HpcRowCount", new PropTemplate("HpcRowCount", 221, true, false) },
            { "HpcKernelElapsedUs", new PropTemplate("HpcKernelElapsedUs", 221, true, false) },
            { "HpcHostToDeviceBytes", new PropTemplate("HpcHostToDeviceBytes", 221, true, false) },
            { "HpcDeviceToHostBytes", new PropTemplate("HpcDeviceToHostBytes", 221, true, false) },
            { "InputMemoryGrant", new PropTemplate("Input Memory Grant", 221, false, false) },
            { "OutputMemoryGrant", new PropTemplate("Output Memory Grant", 221, false, false) },
            { "UsedMemoryGrant", new PropTemplate("Used Memory Grant", 221, false, false) },
            { "EstimateRows", new PropTemplate("Estimated Number of Rows Per Execution", 100, true, false) },
            { "StatementEstRows", new PropTemplate("Estimated Number of Rows Per Execution", 100, true, false) },
            { "EstimateRowsAllExecs", new PropTemplate("Estimated Number of Rows for All Executions", 100, true, false) },
            { "StatementEstRowsAllExecs", new PropTemplate("Estimated Number of Rows for All Executions", 100, true, false) },
            { "EstimatedRowsRead", new PropTemplate("Estimated Number of Rows to be Read", 100, true, false) },
            { "EstimateRebinds", new PropTemplate("Estimated Rebinds", 101, false, false) },
            { "EstimateRewinds", new PropTemplate("Estimated Rewinds", 102, false, false) },
            { "AvgRowSize", new PropTemplate("Estimated Row Size", 101, true, false) },
            { "EstimatedDataSize", new PropTemplate("Estimated Data Size", 102, true, false) },
            { "DefinedValues", new PropTemplate("Defined Values", 200, false, false) },
            { "OutputList", new PropTemplate("Output List", 201, true, true) },
            { "Warnings", new PropTemplate("Warnings", 202, true, true) },
            { "Parallel", new PropTemplate("Parallel", 203, false, false) },
            { "StatementSetOptions", new PropTemplate("Set Options", 204, false, false) },
            { "StatementOptmLevel", new PropTemplate("Optimization Level", 205, false, false) },
            { "StatementOptmEarlyAbortReason", new PropTemplate("Reason For Early Termination Of Statement Optimization", 206, false, false) },
            { "MemoryFractions", new PropTemplate("Memory Fractions", 211, false, false) },
            { "Input", new PropTemplate("Memory Fractions Input", 211, false, false) },
            { "Output", new PropTemplate("Memory Fractions Output", 212, false, false) },
            { "RemoteDestination", new PropTemplate("Remote Destination", 203, true, true) },
            { "RemoteObject", new PropTemplate("Remote Object", 203, true, true) },
            { "RemoteSource", new PropTemplate("Remote Source", 203, true, true) },
            { "RemoteQuery", new PropTemplate("Remote Query", 203, true, true) },
            { "UsedUDXColumns", new PropTemplate("Used UDX Columns", 203, false, false) },
            { "UDXName", new PropTemplate("Name", 204, true, false) },
            { "InnerSideJoinColumns", new PropTemplate("Inner Side Join columns", 203, true, true) },
            { "OuterSideJoinColumns", new PropTemplate("Outer Side Join columns", 204, true, true) },
            { "Residual", new PropTemplate("Residual", 205, false, false) },
            { "PassThru", new PropTemplate("Pass Through", 206, true, true) },
            { "ManyToMany", new PropTemplate("Many to Many", 207, true, false) },
            { "PartitionColumns", new PropTemplate("Partition Columns", 203, true, true) },
            { "OrderBy", new PropTemplate("Order By", 204, true, true) },
            { "HashKeys", new PropTemplate("Hash Keys", 205, true, true) },
            { "HashKeysBuild", new PropTemplate("Hash Keys Build", 203, true, true) },
            { "HashKeysProbe", new PropTemplate("Hash Keys Probe", 203, true, true) },
            { "ProbeColumn", new PropTemplate("Probe Column", 206, true, false) },
            { "PartitioningType", new PropTemplate("Partitioning Type", 207, true, false) },
            { "GroupBy", new PropTemplate("Group By", 203, true, true) },
            { "GroupingSets", new PropTemplate("Grouping Sets", 203, true, true) },
            { "RollupInfo", new PropTemplate("Rollup Information", 200, false, false) },
            { "SegmentColumn", new PropTemplate("Segment Column", 203, true, false) },
            { "BuildResidual", new PropTemplate("Build Residual", 203, true, true) },
            { "ProbeResidual", new PropTemplate("Probe Residual", 203, true, true) },
            { "SetPredicate", new PropTemplate("Predicate", 203, true, true) },
            { "RankColumns", new PropTemplate("Rank Columns", 203, false, false) },
            { "ActionColumn", new PropTemplate("Action Column", 203, true, false) },
            { "OriginalActionColumn", new PropTemplate("Original Action Column", 203, true, false) },
            { "Rows", new PropTemplate("Top Rows", 203, false, false) },
            { "Partitioned", new PropTemplate("Partitioned", 150, true, false) },
            { "PartitionsAccessed", new PropTemplate("Actual Partitions Accessed", 156, false, false) },
            { "PartitionCount", new PropTemplate("Actual Partition Count", 152, true, false) },
            { "TieColumns", new PropTemplate("Tie Columns", 203, true, true) },
            { "IsPercent", new PropTemplate("Is Percent", 203, true, false) },
            { "WithTies", new PropTemplate("With Ties", 203, false, false) },
            { "TopExpression", new PropTemplate("Top Expression", 203, true, true) },
            { "Distinct", new PropTemplate("Distinct", 203, false, false) },
            { "OuterReferences", new PropTemplate("Outer References", 205, true, true) },
            { "PartitionId", new PropTemplate("Partition ID", 203, true, false) },
            { "Ordered", new PropTemplate("Ordered", 203, true, false) },
            { "ScanDirection", new PropTemplate("Scan Direction", 203, false, false) },
            { "SeekPredicate", new PropTemplate("Seek Predicate", 203, true, true) },
            { "SeekPredicateNew", new PropTemplate("Seek Predicate", 203, true, true) },
            { "SeekPredicateNewDisplay", new PropTemplate("Seek Predicate", 203, true, true) },
            { "SeekPredicatePart", new PropTemplate("Seek Predicate", 203, true, true) },
            { "SeekPredicates", new PropTemplate("Seek Predicates", 205, true, true) },
            { "ForcedIndex", new PropTemplate("Forced Index", 203, false, false) },
            { "ColumnsWithNoStatistics", new PropTemplate("Columns With No Statistics", 203, false, false) },
            { "NoJoinPredicate", new PropTemplate("No Join Predicate", 203, false, false) },
            { "SpillToTempDb", new PropTemplate("SpillToTempDb", 203, false, false) },
            { "StartupExpression", new PropTemplate("Startup Expression", 203, false, false) },
            { "Query", new PropTemplate("Query", 203, false, false) },
            { "Stack", new PropTemplate("With Stack", 203, false, false) },
            { "RowCountCheck", new PropTemplate("Is Row Count", 203, true, false) },
            { "NodeId", new PropTemplate("Node ID", 300, true, false) },
            { "PrimaryNodeId", new PropTemplate("Primary Node ID", 301, true, false) },
            { "ForeignKeyReferencesCount", new PropTemplate("ForeignKeyReferencesCount", 302, true, false) },
            { "NoMatchingIndexCount", new PropTemplate("NoMatchingIndexCount", 303, true, false) },
            { "PartialMatchingIndexCount", new PropTemplate("PartialMatchingIndexCount", 304, true, false) },
            { "RemoteDataAccess", new PropTemplate("Remote Data Access", 220, true, false) },
            { "CloneAccessScope", new PropTemplate("CloneAccessScope", 220, false, false) },
            { "Remoting", new PropTemplate("Remoting", 220, true, false) },
            { "Activation", new PropTemplate("Activation", 201, false, false) },
            { "BrickRouting", new PropTemplate("BrickRouting", 201, false, false) },
            { "FragmentIdColumn", new PropTemplate("FragmentIdColumn", 201, false, false) },
            { "InternalInfo", new PropTemplate("Internal Debugging Information", 400, false, false) },
        };

        // STS 隐藏表（Browsable(false)——不出现）
        private static readonly HashSet<string> HiddenProps = new HashSet<string>(StringComparer.Ordinal)
        {
            "PhysicalOperationKind", "EstimatedTotalSubtreeCost", "StatementSubTreeCost", "TotalSubtreeCost",
            "Parent", "StatementId", "StatementCompId", "RunTimeInformation", "StatementType",
            "RunTimePartitionSummary", "SkeletonNode", "SkeletonHasMatch",
        };

        // 同 DisplayOrder 组内次序（STS 属性袋插入序：Node 自有属性先于元素属性；PropertyFactory 声明序）
        private static readonly Dictionary<string, int> TieRanks = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "EstimatedOperatorCost", 0 }, { "DegreeOfParallelism", 1 }, { "EffectiveDegreeOfParallelism", 2 }, { "EstimateIO", 3 },
            { "EstimatedSubtreeCost", 0 }, { "EstimateCPU", 1 }, { "MemoryGrant", 2 },
            { "CachedPlanSize", 0 }, { "UsePlan", 1 }, { "ContainsInlineScalarTsqlUdfs", 2 },
            { "ActualExecutions", 0 }, { "EstimateExecutions", 1 },
            { "EstimateRows", 0 }, { "StatementEstRows", 0 }, { "EstimatedRowsRead", 1 },
            { "EstimateRowsAllExecs", 2 }, { "StatementEstRowsAllExecs", 2 },
        };

        // xsd 布尔属性集（showplanxml.xsd type="xsd:boolean"）：值归一化 True/False（STS 反序列化 xsd:boolean）
        private static readonly HashSet<string> BoolProps = new HashSet<string>(StringComparer.Ordinal)
        {
            "ANSI_NULLS", "ANSI_PADDING", "ANSI_WARNINGS", "ARITHABORT", "Ascending", "BatchModeOnRowStoreUsed",
            "BitmapCreator", "CONCAT_NULL_YIELDS_NULL", "ClusteredMode", "ComputeSequence", "ComputedColumn",
            "ContainsInlineScalarTsqlUdfs", "ContainsInterleavedExecutionCandidates", "DMLRequestSort", "Detail",
            "Distinct", "DynamicSeek", "Filtered", "ForceScan", "ForceSeek", "ForcedIndex", "ForwardOnly",
            "FullUpdateForOnlineIndexBuild", "GroupExecuted", "Implicit", "InRow", "IsAdaptive", "IsClrFunction",
            "IsCompileTime", "IsDistributed", "IsExternal", "IsExternallyComputed", "IsFull", "IsGraphDBTransitiveClosure",
            "IsHashDistributed", "IsInterleavedExecuted", "IsNativelyCompiled", "IsNoOp", "IsPercent", "IsReplicated",
            "IsRoundRobin", "IsScalar", "LocalParallelism", "Lookup", "ManyToMany", "NUMERIC_ROUNDABORT",
            "NoExpandHint", "NoJoinPredicate", "Optimized", "Ordered", "Parallel", "Partitioned", "QUOTED_IDENTIFIER",
            "RemoteDataAccess", "Remoting", "Root", "RowCount", "SecurityPolicyApplied", "SpatialGuess", "Stack",
            "StartupExpression", "UnmatchedIndexes", "UsePlan", "WithOrderedPrefetch", "WithTies", "WithUnorderedPrefetch",
        };

        /// <summary>DataSizeTypeConverter（STS）：字节值 ≥10000 逐级 /1024，四档单位 B/KB/MB/GB/TB、四舍五入。</summary>
        private static string FormatDataSize(string raw, int startIndex)
        {
            double v;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v < 0) return raw;
            int i = startIndex;
            while (i < 4 && Math.Round(v) >= 10000) { v /= 1024; i++; }
            return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
                + (i == 0 ? " B" : i == 1 ? " KB" : i == 2 ? " MB" : i == 3 ? " GB" : " TB");
        }

        private static SqlPlanProp MakeProp(string xmlName, string value)
        {
            if (value == null || value.Length == 0) return null;
            PropTemplate t;
            PropTemplates.TryGetValue(xmlName, out t);
            if (HiddenProps.Contains(xmlName)) return null;
            if (BoolProps.Contains(xmlName))
            {
                var lower = value.ToLowerInvariant();
                if (lower == "1" || lower == "true") value = "True";
                else if (lower == "0" || lower == "false") value = "False";
            }
            if (xmlName == "AvgRowSize") value = FormatDataSize(value, 0);          // DataSizeTypeConverter（字节）
            else if (xmlName == "CachedPlanSize" || xmlName == "MemoryGrant") value = FormatDataSize(value, 1);   // KBSizeTypeConverter（KB 入参）
            int tie;
            TieRanks.TryGetValue(xmlName, out tie);
            return new SqlPlanProp
            {
                Name = t != null ? t.Name : Prettify(xmlName),
                Value = value,
                ShowInTooltip = t != null && t.Tooltip,
                DisplayOrder = t != null ? t.Order : int.MaxValue,
                Long = t != null && t.Long,
                Tie = tie,
            };
        }

        /// <summary>加属性（MakeProp 空值返回 null——这里跳过，防属性列表出 null 项）。</summary>
        private static void AddProp(List<SqlPlanProp> list, string xmlName, string value)
        {
            var prop = MakeProp(xmlName, value);
            if (prop != null) list.Add(prop);
        }

        /// <summary>RelOp 属性包：RelOp 属性 + 算子元素属性 + 对象/输出/谓词嵌套 + 运行时分解。</summary>
        private void BuildRelOpProperties(SqlPlanGraphNode n, XElement relOp, XElement opEl, XElement objEl)
        {
            var p = n.Properties;
            AddProp(p, "PhysicalOp", SqlPlanOpCatalog.DisplayName(OpKey(Attr(relOp, "PhysicalOp") ?? "")) ?? Attr(relOp, "PhysicalOp"));
            AddProp(p, "LogicalOp", SqlPlanOpCatalog.DisplayName(OpKey(Attr(relOp, "LogicalOp") ?? "")) ?? Attr(relOp, "LogicalOp"));
            foreach (var a in relOp.Attributes())
                if (a.Name.LocalName != "PhysicalOp" && a.Name.LocalName != "LogicalOp")
                    AddProp(p, a.Name.LocalName, a.Value);
            // RelOp 级子元素（xsd RelOpType 序列：OutputList/Warnings/MemoryFractions 在算子元素之外！）
            foreach (var el in relOp.Elements())
                if (el.Name.LocalName == "OutputList" || el.Name.LocalName == "Warnings" || el.Name.LocalName == "MemoryFractions")
                    BuildNestedElementProps(p, el, objEl);
            // STS 计算属性：EstimateExecutions=rebinds+rewinds+1（全缺省=1）；
            // EstimateRowsAllExecs=rows×execs（PropertyFactory 两行都恒在场）
            if (Attr(relOp, "EstimateExecutions") == null)
                AddProp(p, "EstimateExecutions", F(n.EstimateExecutions ?? 1));
            if (n.EstimateRows.HasValue)
                AddProp(p, "EstimateRowsAllExecs", F(n.EstimateRows.Value * (n.EstimateExecutions ?? 1)));
            // 运行时计数分解（先于算子元素属性——STS 在 ParseProperties 尾部追加，顺序只影响未排序面板，排序后无差）
            if (n.HasActual) BuildRunTimeProps(n, relOp, opEl, p);
            if (opEl != null)
            {
                foreach (var a in opEl.Attributes())
                    AddProp(p, a.Name.LocalName, a.Value);
                foreach (var el in opEl.Elements())
                    BuildNestedElementProps(p, el, objEl);
            }
            // 同名去重（STS PropertyDescriptorCollection 不容重复：RelOp 级先入、算子元素级同名丢弃）
            for (int i = p.Count - 1; i >= 0; i--)
                if (p.Take(i).Any(q => string.Equals(q.Name, p[i].Name, StringComparison.Ordinal)))
                    p.RemoveAt(i);
        }

        /// <summary>RunTimeInformation → Actual 全家（RelOpTypeParser：Total/Max + Actual Time/IO/MemGrant 组）。</summary>
        private void BuildRunTimeProps(SqlPlanGraphNode n, XElement relOp, XElement opEl, List<SqlPlanProp> p)
        {
            var counters = relOp.Elements().Concat(opEl == null ? new XElement[0] : opEl.Elements())
                .Where(e => e.Name.LocalName == "RunTimeInformation")
                .SelectMany(r => r.Elements()).Where(e => e.Name.LocalName == "RunTimeCountersPerThread").ToList();
            if (counters.Count == 0) return;
            Func<string, List<double>> vals = name => counters.Where(c => Attr(c, name) != null).Select(c => D(Attr(c, name))).ToList();
            Func<string, double> total = name => vals(name).Sum();
            AddProp(p, "ActualRows", F(n.ActualRows ?? 0));
            var batches = total("Batches");
            if (batches > 0) AddProp(p, "ActualBatches", F(batches));
            AddProp(p, "ActualRebinds", F(total("ActualRebinds")));
            AddProp(p, "ActualRewinds", F(total("ActualRewinds")));
            AddProp(p, "ActualExecutions", F(total("ActualExecutions")));
            if (n.ActualRowsRead.HasValue && n.ActualRowsRead.Value > 0) AddProp(p, "ActualRowsRead", F(n.ActualRowsRead.Value));
            var locally = total("ActualLocallyAggregatedRows");
            if (locally > 0) AddProp(p, "ActualLocallyAggregatedRows", F(locally));
            var mode = counters.Where(c => D(Attr(c, "ActualExecutions")) > 0).Select(c => Attr(c, "ActualExecutionMode")).FirstOrDefault(v => v != null);
            if (mode != null) AddProp(p, "ActualExecutionMode", mode);
            var joinType = counters.Select(c => Attr(c, "ActualJoinType")).FirstOrDefault(v => v != null);
            if (joinType != null) AddProp(p, "ActualJoinType", joinType);
            // Actual Time Statistics（Elapsed=Max、CPU=Total）
            var elapsed = vals("ActualElapsedms");
            var cpu = vals("ActualCPUms");
            if (elapsed.Count > 0 || cpu.Count > 0)
            {
                var g = MakeGroup("ActualTimeStatistics");
                if (elapsed.Count > 0) AddProp(g.Children, "ActualElapsedms", F(elapsed.Max()));
                if (cpu.Count > 0) AddProp(g.Children, "ActualCPUms", F(cpu.Sum()));
                p.Add(g);
            }
            // Actual I/O Statistics
            var ioNames = new[] { "ActualScans", "ActualLogicalReads", "ActualPhysicalReads", "ActualPageServerReads",
                "ActualReadAheads", "ActualPageServerReadAheads", "ActualLobLogicalReads", "ActualLobPhysicalReads",
                "ActualLobPageServerReads", "ActualLobReadAheads", "ActualLobPageServerReadAheads" };
            var ioGroup = MakeGroup("ActualIOStatistics");
            foreach (var ion in ioNames)
            {
                var v = vals(ion);
                if (v.Count > 0) AddProp(ioGroup.Children, ion, F(v.Sum()));
            }
            if (ioGroup.Children.Count > 0) p.Add(ioGroup);
            // Memory Usage（MemGrant：Total − 线程0（多线程时））
            var mgGroup = MakeGroup("ActualMemoryGrantStats");
            foreach (var mg in new[] { "InputMemoryGrant", "OutputMemoryGrant", "UsedMemoryGrant" })
            {
                var v = vals(mg);
                if (v.Count == 0) continue;
                double sum = v.Sum();
                if (v.Count > 1 && counters.Select(c => D(Attr(c, "Thread"))).Any(t => t == 0))
                {
                    double t0 = 0;
                    for (int i = 0; i < counters.Count; i++)
                        if (D(Attr(counters[i], "Thread")) == 0 && Attr(counters[i], mg) != null) { t0 = D(Attr(counters[i], mg)); break; }
                    if (mg != "UsedMemoryGrant") sum -= t0;
                }
                AddProp(mgGroup.Children, mg, F(sum));
            }
            if (mgGroup.Children.Count > 0) p.Add(mgGroup);
        }

        private static SqlPlanProp MakeGroup(string xmlName)
        {
            PropTemplate t;
            PropTemplates.TryGetValue(xmlName, out t);
            return new SqlPlanProp
            {
                Name = t != null ? t.Name : Prettify(xmlName),
                Value = "",
                ShowInTooltip = t == null || t.Tooltip,
                DisplayOrder = t != null ? t.Order : int.MaxValue,
                Long = t != null && t.Long,
            };
        }

        /// <summary>算子元素子条目 → 属性（Object/OutputList/谓词/警告 等嵌套组或标量）。</summary>
        private static void BuildNestedElementProps(List<SqlPlanProp> p, XElement el, XElement objEl)
        {
            var nm = el.Name.LocalName;
            switch (nm)
            {
                case "Object":
                {
                    var t = PropTemplates["Object"];
                    var disp = MergeString(".", Attr(el, "Server"), Attr(el, "Database"), Attr(el, "Schema"), Attr(el, "Table"), Attr(el, "Index"));
                    disp = MergeString(" ", disp, Attr(el, "Alias"));
                    // STS=ExpandableObjectWrapper 嵌套：tooltip 拍平子项（Database: …, …, Index Kind: …），面板行值=括点串
                    var g = new SqlPlanProp { Name = t.Name, Value = disp, ShowInTooltip = t.Tooltip, DisplayOrder = t.Order, Long = t.Long, FlattenChildren = true };
                    foreach (var part in new[] { "Server", "Database", "Schema", "Table", "Index", "Alias" })
                    {
                        var v = Attr(el, part);
                        if (!string.IsNullOrEmpty(v))
                        {
                            var pt = PropTemplates[part];
                            g.Children.Add(new SqlPlanProp { Name = pt.Name, Value = v, ShowInTooltip = false, DisplayOrder = pt.Order });
                        }
                    }
                    var ik = Attr(el, "IndexKind");
                    if (!string.IsNullOrEmpty(ik))
                        g.Children.Add(new SqlPlanProp { Name = "Index Kind", Value = ik, ShowInTooltip = false, DisplayOrder = 203 });
                    p.Add(g);
                    return;
                }
                case "OutputList":
                {
                    var t = PropTemplates["OutputList"];
                    // 数组包装：子项名 "[N]"（STS ExpandableArrayWrapper），每项再嵌 Database/Schema/Table/Column 部件
                    var refs = el.Descendants().Where(d => d.Name.LocalName == "ColumnReference").ToList();
                    if (refs.Count == 0) return;
                    var cols = refs.Select(ColumnRefDisplay).Where(s2 => s2.Length > 0).ToList();
                    var g = new SqlPlanProp
                    {
                        Name = t.Name, Value = string.Join(", ", cols.ToArray()),
                        ShowInTooltip = t.Tooltip, DisplayOrder = t.Order, Long = t.Long, FlattenChildren = true,
                    };
                    for (int i = 0; i < refs.Count; i++)
                    {
                        var item = new SqlPlanProp { Name = "[" + (i + 1) + "]", Value = "", DisplayOrder = 6, Long = true };
                        foreach (var part in new[] { "Database", "Schema", "Table", "Column", "Alias" })
                        {
                            var v = Attr(refs[i], part);
                            if (!string.IsNullOrEmpty(v))
                            {
                                var pt = PropTemplates[part];
                                item.Children.Add(new SqlPlanProp { Name = pt.Name, Value = v, ShowInTooltip = false, DisplayOrder = pt.Order });
                            }
                        }
                        if (item.Children.Count == 0)
                            item.Value = ColumnRefDisplay(refs[i]);
                        g.Children.Add(item);
                    }
                    p.Add(g);
                    return;
                }
                case "RunTimeInformation":
                case "MemoryGrantInfo":
                case "ThreadStat":
                case "Parallel":
                    return;   // Parallel 徽章已表意；其余元数据组不入面板（STS 走层次解析不落属性）
                case "Warnings":
                {
                    var t = PropTemplates["Warnings"];
                    var g = new SqlPlanProp { Name = t.Name, Value = "", ShowInTooltip = t.Tooltip, DisplayOrder = t.Order, Long = t.Long };
                    foreach (var w in el.Elements())
                        g.Children.Add(new SqlPlanProp
                        {
                            Name = Prettify(w.Name.LocalName),
                            Value = WarningDisplay(w),
                            ShowInTooltip = false,
                            DisplayOrder = 203,
                            Long = true,
                        });
                    if (g.Children.Count > 0) p.Add(g);
                    return;
                }
                case "Predicate":
                case "Residual":
                case "BuildResidual":
                case "ProbeResidual":
                case "SetPredicate":
                case "RemoteQuery":
                case "PassThru":
                case "TopExpression":
                case "SeekPredicate":
                case "SeekPredicates":
                case "SeekPredicateNew":
                case "OrderBy":
                case "GroupBy":
                case "HashKeysBuild":
                case "HashKeysProbe":
                case "OuterReferences":
                case "PartitionColumns":
                case "DefinedValues":
                {
                    PropTemplate t;
                    PropTemplates.TryGetValue(nm, out t);
                    if (t == null) break;
                    var text = PredicateText(el);
                    if (text.Length == 0) return;
                    var g = new SqlPlanProp { Name = t.Name, Value = text, ShowInTooltip = t.Tooltip, DisplayOrder = t.Order, Long = t.Long };
                    g.Children.Add(new SqlPlanProp { Name = "Expression", Value = text, ShowInTooltip = false, DisplayOrder = 6, Long = true });
                    p.Add(g);
                    return;
                }
            }
            // 其余子元素：有 ColumnReference 后代→列组；有属性→标量组；纯文本→标量
            var cols2 = el.Descendants().Where(d => d.Name.LocalName == "ColumnReference").Select(ColumnRefDisplay).ToList();
            if (cols2.Count > 0)
            {
                var g2 = MakeGroup(nm);
                g2.Value = string.Join(", ", cols2.ToArray());
                g2.Long = true;
                foreach (var c in cols2)
                    g2.Children.Add(new SqlPlanProp { Name = "Column", Value = c, ShowInTooltip = false, DisplayOrder = 6, Long = true });
                p.Add(g2);
                return;
            }
            if (el.HasElements || el.Attributes().Any())
            {
                var inner = new List<string>();
                foreach (var a in el.Attributes()) inner.Add(Prettify(a.Name.LocalName) + ": " + a.Value);
                foreach (var d in el.Descendants().Where(d => !d.HasElements)) inner.Add(Prettify(d.Name.LocalName) + ": " + d.Value.Trim());
                if (inner.Count > 0)
                {
                    var g3 = MakeGroup(nm);
                    g3.Value = string.Join("; ", inner.ToArray());
                    g3.Long = true;
                    p.Add(g3);
                }
                return;
            }
            var text2 = el.Value.Trim();
            if (text2.Length > 0) AddProp(p, nm, text2);
        }

        /// <summary>列引用显示名（ObjectWrapperTypeConverter：[db].[sch].[tbl].[col] 点连）。</summary>
        private static string ColumnRefDisplay(XElement c)
        {
            return MergeString(".", Attr(c, "Database"), Attr(c, "Schema"), Attr(c, "Table"), Attr(c, "Column"));
        }

        /// <summary>谓词表达式文本（ObjectWrapperTypeConverter 的简化对应：列 op 值 / 列表）。
        /// 真实 ShowPlan 的完整表达式在 ScalarOperator@ScalarString（元素文本为空），旧实现只读
        /// 元素文本导致「谓词信息不全」——只剩列名、过滤谓词整条丢失（2026-11-04 用户实拍）。</summary>
        private static string PredicateText(XElement el)
        {
            var parts = new List<string>();
            if (TrySeekRangeText(el, parts)) return string.Join(", ", parts.ToArray());
            // 最外层标量算子承载完整表达式；其内部列引用已含在表达式里，不再重复列
            var scalarRoots = el.Descendants()
                .Where(d => d.Name.LocalName == "ScalarOperator" && !HasScalarAncestor(d, el))
                .Select(d => new KeyValuePair<XElement, string>(d, ScalarText(d)))
                .Where(kv => kv.Value.Length > 0).ToList();
            foreach (var d in el.Descendants())
            {
                var nm = d.Name.LocalName;
                if (nm == "ScalarOperator")
                {
                    foreach (var kv in scalarRoots)
                        if (kv.Key == d) { parts.Add(kv.Value); break; }
                }
                else if (nm == "ColumnReference")
                {
                    if (scalarRoots.Any(kv => d.Ancestors().TakeWhile(a => a != el).Contains(kv.Key))) continue;
                    var col = ColumnRefDisplay(d);
                    if (col.Length > 0) parts.Add(col);
                }
            }
            if (parts.Count > 0) return string.Join(", ", parts.ToArray());
            var raw = el.Value.Trim();
            if (raw.Length > 0) return raw;
            return string.Join(", ", el.Descendants()
                .Select(d2 => (Attr(d2, "ScalarString") ?? d2.Value).Trim())
                .Where(v => v.Length > 0).ToArray());
        }

        /// <summary>Seek 区间（Prefix/Start/End = 列 + 运算符 + 值）结构化文本；命中即完成。</summary>
        private static bool TrySeekRangeText(XElement el, List<string> parts)
        {
            bool any = false;
            foreach (var range in el.Descendants().Where(d =>
                d.Elements().Any(c => c.Name.LocalName == "RangeColumns")
                && d.Elements().Any(c => c.Name.LocalName == "RangeExpressions")))
            {
                var nm = range.Name.LocalName;
                var label = nm == "Prefix" || nm == "PrefixKeys" ? "Prefix"
                    : nm == "StartRange" || nm == "StartRangeKeys" ? "Start"
                    : nm == "EndRange" || nm == "EndRangeKeys" ? "End" : Prettify(nm);
                var cols = range.Elements().Where(c => c.Name.LocalName == "RangeColumns")
                    .SelectMany(c => c.Descendants().Where(x => x.Name.LocalName == "ColumnReference"))
                    .Select(ColumnRefDisplay).Where(s => s.Length > 0).ToList();
                var exprs = range.Elements().Where(c => c.Name.LocalName == "RangeExpressions")
                    .SelectMany(c => c.Descendants().Where(x => x.Name.LocalName == "ScalarOperator"))
                    .Select(ScalarText).Where(s => s.Length > 0).ToList();
                var op = ScanTypeSymbol(Attr(range, "ScanType"));
                var line = label + ":";
                if (cols.Count > 0) line += " " + string.Join(", ", cols.ToArray());
                if (op != null) line += " " + op;
                if (exprs.Count > 0) line += " " + string.Join(", ", exprs.ToArray());
                parts.Add(line);
                any = true;
            }
            return any;
        }

        private static bool HasScalarAncestor(XElement d, XElement stop)
        {
            return d.Ancestors().TakeWhile(a => a != stop).Any(a => a.Name.LocalName == "ScalarOperator");
        }

        /// <summary>标量算子文本：优先 ScalarString 属性（真实计划完整表达式），否则叶子元素文本。</summary>
        private static string ScalarText(XElement d)
        {
            var s = Attr(d, "ScalarString");
            if (s != null) return s.Trim();
            return d.HasElements ? "" : d.Value.Trim();
        }

        private static string ScanTypeSymbol(string scanType)
        {
            switch ((scanType ?? "").ToUpperInvariant())
            {
                case "EQ": return "=";
                case "NE": return "<>";
                case "GT": return ">";
                case "GE": return ">=";
                case "LT": return "<";
                case "LE": return "<=";
                default: return null;
            }
        }

        private static string WarningDisplay(XElement w)
        {
            var nm = w.Name.LocalName;
            if (nm == "SpillToTempDb")
            {
                var level = Attr(w, "SpillLevel") ?? "";
                var threads = Attr(w, "SpilledThreadCount");
                return "Operator used tempdb to spill data during execution with spill level " + level +
                       " and " + threads + " spilled thread(s)";
            }
            var cols = string.Join(", ", w.Descendants().Where(d => d.Name.LocalName == "ColumnReference").Select(ColumnRefDisplay).ToArray());
            return cols.Length > 0 ? cols : w.Value.Trim();
        }

        /// <summary>边属性（STS Edge.Initialize：子节点 6 属性拷贝 + EstimatedDataSize=RowSize×est）。</summary>
        private static void BuildEdgeProperties(SqlPlanGraphEdge e, SqlPlanGraphNode child)
        {
            void Add(string xmlName, string value)
            {
                var prop = MakeProp(xmlName, value);
                if (prop != null) e.Properties.Add(prop);
            }
            if (child.ActualRows.HasValue) Add("ActualRows", F(child.ActualRows.Value));
            if (child.ActualRowsRead.HasValue) Add("ActualRowsRead", F(child.ActualRowsRead.Value));
            if (child.AvgRowSize.HasValue) Add("AvgRowSize", F(child.AvgRowSize.Value) + " B");
            if (child.EstimateRows.HasValue) Add("EstimateRows", F(child.EstimateRows.Value));
            if (child.EstimateRowsAllExecs > 0) Add("EstimateRowsAllExecs", F(child.EstimateRowsAllExecs));
            Add("EstimatedDataSize", F((child.AvgRowSize ?? 0) * (child.EstimateRows ?? 0)) + " B");
        }

        /// <summary>语句节点属性（语句级模板：StatementText/SetOptions/OptimizationLevel 等）。</summary>
        private static void BuildStatementProperties(SqlPlanGraphNode n, XElement st)
        {
            foreach (var a in st.Attributes())
            {
                var prop = MakeProp(a.Name.LocalName, a.Value);
                if (prop != null) n.Properties.Add(prop);
            }
            foreach (var el in st.Elements().Where(e2 => e2.Name.LocalName == "StatementSetOptions" || e2.Name.LocalName == "QueryPlan"))
            {
                if (el.Name.LocalName == "QueryPlan")
                {
                    // 语句级 QueryPlan 属性（CachedPlanSize/DegreeOfParallelism 等）挂语句节点（STS 层次解析同款）
                    foreach (var a in el.Attributes())
                    {
                        var prop = MakeProp(a.Name.LocalName, a.Value);
                        if (prop != null) n.Properties.Add(prop);
                    }
                    var cfg = el.Elements().FirstOrDefault(e2 => e2.Name.LocalName == "MemoryGrantInfo");
                    if (cfg != null)
                        foreach (var a in cfg.Attributes())
                        {
                            var prop = MakeProp(a.Name.LocalName, a.Value);
                            if (prop != null) n.Properties.Add(prop);
                        }
                }
            }
        }

        // ── 布局（executionPlanModel.ts layoutExecutionPlan——azdataGraph 移植）──

        private readonly Dictionary<int, List<int>> _childrenOf = new Dictionary<int, List<int>>();
        private double _rowSpacing = MinRowSpacing;

        private void Layout()
        {
            if (Nodes.Count == 0) { Width = Height = 0; return; }
            _childrenOf.Clear();
            foreach (var e in Edges)
            {
                List<int> list;
                if (!_childrenOf.TryGetValue(e.ParentId, out list)) { list = new List<int>(); _childrenOf[e.ParentId] = list; }
                list.Add(e.ChildId);
            }
            var byId = Nodes.ToDictionary(n2 => n2.Id);
            // SelectionW/H（getNodeSelectionWidth/Height：mono 10px 最长行 +8，夹 [80,200]；高=max(86, 49+lines*14+10)）
            foreach (var n2 in Nodes)
            {
                var longest = n2.NameLines.Count == 0 ? 0 : n2.NameLines.Max(l => MeasureMono(l));
                n2.SelectionW = Math.Min(MaxLabelWidth, Math.Max(NodeW, Math.Ceiling(longest) + 8));
                n2.SelectionH = Math.Max(NodeH + 6, LabelTop + Math.Max(1, n2.NameLines.Count) * LabelLineHeight + 10);
            }
            Width = Height = 0;
            foreach (var sg in Statements)
            {
                foreach (var id in sg.NodeIds) SetDepth(byId[id], 0);
                _rowSpacing = MinRowSpacing;
                foreach (var id in sg.NodeIds)
                    _rowSpacing = Math.Max(_rowSpacing, 45 + Math.Max(1, byId[id].NameLines.Count) * 10);
                var maxLevels = new Dictionary<int, int>();
                SetX(byId[sg.RootNodeId], GraphPadding, 0, maxLevels);
                var frontier = new LayoutFrontier();
                SetY(byId[sg.RootNodeId], 5, frontier, maxLevels);
                foreach (var id in sg.NodeIds)
                {
                    var n2 = byId[id];
                    Width = Math.Max(Width, n2.X + Math.Max(NodeW, n2.SelectionW) - (n2.SelectionW - NodeW) / 2);
                    Height = Math.Max(Height, n2.Y + n2.SelectionH);
                }
            }
            Width += GraphPadding;
            Height += GraphPadding;
        }

        private void SetDepth(SqlPlanGraphNode node, int level)
        {
            node.Depth = level;
            List<int> kidIds;
            if (_childrenOf.TryGetValue(node.Id, out kidIds))
                foreach (var kidId in kidIds) SetDepth(Nodes[kidId], level + 1);
        }

        /// <summary>setX：DFS 定列（子永远在父右）；列距=标签宽/2+最宽子标签/2，多子且有分叉祖先时加宽，下限 80，再加 40 走廊。</summary>
        private int SetX(SqlPlanGraphNode node, double x, int level, Dictionary<int, int> maxLevels)
        {
            node.X = x;
            var label = string.Join("\n", node.NameLines.ToArray());
            var curW = MeasureSans(label);
            var kidIds = _childrenOf.TryGetValue(node.Id, out var k) ? k : new List<int>();
            var maxChildW = kidIds.Count == 0 ? 0 : kidIds.Max(id2 => MeasureSans(string.Join("\n", Nodes[id2].NameLines.ToArray())));
            double spacing = curW / 2 + maxChildW / 2;
            if (kidIds.Count > 1 && HasBranchingAncestor(node))
                spacing += Math.Max(0, maxChildW - MaxLabelWidth);
            spacing = Math.Max(spacing, MinRankWidth);
            int maxChildLevel = level;
            foreach (var kidId in kidIds)
                maxChildLevel = Math.Max(maxChildLevel, SetX(Nodes[kidId], x + spacing + RankPadding, level + 1, maxLevels));
            maxLevels[node.Id] = maxChildLevel;
            return maxChildLevel;
        }

        private bool HasBranchingAncestor(SqlPlanGraphNode node)
        {
            // 自身或任一祖先有两个以上子节点（mssql hasBranchingAncestor 含自身）
            foreach (var n2 in AncestorsAndSelf(node))
                if (n2.ChildIds.Count >= 2) return true;
            return false;
        }

        private IEnumerable<SqlPlanGraphNode> AncestorsAndSelf(SqlPlanGraphNode node)
        {
            yield return node;
            var cur = node;
            while (true)
            {
                SqlPlanGraphNode parent = null;
                foreach (var e in Edges)
                    if (e.ChildId == cur.Id) { parent = Nodes[e.ParentId]; break; }
                if (parent == null) yield break;
                yield return parent;
                cur = parent;
            }
        }

        /// <summary>setY：frontier 堆叠（y=max(请求, frontier.getY(最深子层))；子自上而下按 rowSpacing 推进）。</summary>
        private void SetY(SqlPlanGraphNode node, double requestedY, LayoutFrontier frontier, Dictionary<int, int> maxLevels)
        {
            int maxChildLevel;
            if (!maxLevels.TryGetValue(node.Id, out maxChildLevel)) maxChildLevel = node.Depth;
            double y = Math.Max(requestedY, frontier.GetY(maxChildLevel));
            node.Y = y;
            double cy = y;
            foreach (var kidId in node.ChildIds)
            {
                SetY(Nodes[kidId], cy, frontier, maxLevels);
                cy += _rowSpacing;
            }
            frontier.Update(node.Depth, y + _rowSpacing);
        }

        /// <summary>mssql LayoutFrontier：getY(level)=level'≤level 的最大 y；update 插入取 max 并删被支配点。</summary>
        private sealed class LayoutFrontier
        {
            private readonly List<KeyValuePair<int, double>> _points = new List<KeyValuePair<int, double>>();

            public double GetY(int level)
            {
                double y = 0;
                foreach (var p in _points)
                {
                    if (level < p.Key) break;
                    y = Math.Max(y, p.Value);
                }
                return y;
            }

            public void Update(int level, double y)
            {
                int idx = _points.FindIndex(p => p.Key >= level);
                if (idx == -1) { _points.Add(new KeyValuePair<int, double>(level, y)); }
                else if (_points[idx].Key == level)
                {
                    _points[idx] = new KeyValuePair<int, double>(level, Math.Max(_points[idx].Value, y));
                }
                else _points.Insert(idx, new KeyValuePair<int, double>(level, y));
                int insertIdx = _points.FindIndex(p => p.Key == level);
                double insertY = _points[insertIdx].Value;
                int end = insertIdx + 1;
                while (end < _points.Count && _points[end].Value <= insertY) end++;
                _points.RemoveRange(insertIdx + 1, end - insertIdx - 1);
            }
        }

        // ── 文本测量（executionPlanModel 默认 canvas "10px sans-serif" / getNodeSelectionWidth mono）──

        /// <summary>sans 10px 宽（布局列距口径）。mssql 用浏览器 canvas `10px sans-serif` 的
        /// measureText：它把 "\n" 当普通空格（≈0.22em），多行标签宽≈各行宽之和。WPF
        /// FormattedText 把 "\n" 当硬换行只返回最宽行——直接照搬会让分叉树列距明显偏窄
        /// （2026-11-04 用户「右上角图标压住支线」的根因：邻居列靠得太近）。这里按行拆分
        /// 求和、行间补一个空格宽；无渲染环境回退 length*6（与 TS document undefined 同款）。</summary>
        internal static double MeasureSans(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var lines = text.Split('\n');
                double w = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (i > 0) w += SansSpaceWidth;
                    var line = lines[i].TrimEnd('\r');
                    if (line.Length > 0) w += MeasureSansLine(line);
                }
                return w;
            }
            catch { return text.Length * 6.0; }
        }

        private static readonly Typeface SansTypeface =
            new Typeface(new FontFamily("Arial"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        private static double MeasureSansLine(string text)
        {
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                SansTypeface, 10.0, Brushes.Black);
            return ft.Width;
        }

        private static double _sansSpaceWidth = -1;
        private static double SansSpaceWidth
        {
            get
            {
                // FormattedText 会裁掉行尾空白，单独量 " " 得 0——用 "x x"-"xx" 反推空格宽
                if (_sansSpaceWidth < 0)
                    _sansSpaceWidth = Math.Max(0.5, MeasureSansLine("x x") - MeasureSansLine("xx"));
                return _sansSpaceWidth;
            }
        }

        /// <summary>mono 10px 宽（选中圈宽口径：Consolas 族）。</summary>
        internal static double MeasureMono(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Consolas, Courier New"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    10.0, Brushes.Black);
                return ft.Width;
            }
            catch { return text.Length * 6.0; }
        }

        // ── mssql 显示格式 ──

        /// <summary>边线宽（getExecutionPlanEdgeWeight：0.5+0.75·log10(rows)，夹 [0.5,6]；rows≤0→0.5）。</summary>
        public static double EdgeWeight(double rows)
        {
            if (rows <= 0) return 0.5;
            return Math.Max(0.5, Math.Min(0.5 + 0.75 * Math.Log10(rows), 6));
        }

        /// <summary>行数标签（formatExecutionPlanRowCount：&lt;10000 千分位取整；≥10000 紧凑记法 1 位小数 K/M/B/T）。</summary>
        public static string FormatRowCount(double rows)
        {
            if (rows < 10000)
            {
                var v = Math.Round(rows);
                return v.ToString("#,##0", CultureInfo.InvariantCulture);
            }
            return Compact(rows);
        }

        /// <summary>精确行数（tooltip：千分位，最多 3 位小数）。</summary>
        public static string FormatRowsExact(double rows)
        {
            return rows.ToString("#,##0.###", CultureInfo.InvariantCulture);
        }

        private static string Compact(double v)
        {
            string[] units = { "T", "B", "M", "K" };
            double[] sizes = { 1e12, 1e9, 1e6, 1e3 };
            for (int i = 0; i < units.Length; i++)
            {
                if (v >= sizes[i])
                    return (v / sizes[i]).ToString("0.#", CultureInfo.InvariantCulture) + units[i];
            }
            return v.ToString("0.#", CultureInfo.InvariantCulture);
        }

        /// <summary>camelCase 拆词（模板外属性名→显示名）："NoExecuteHint"→"No Execute Hint"。</summary>
        internal static string Prettify(string name)
        {
            var sb = new StringBuilder();
            foreach (var c in name)
            {
                if (char.IsUpper(c) && sb.Length > 0) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>XML PhysicalOp/LogicalOp 原文 → 枚举键（STS：去空格与连字符；枚举键=表键）。</summary>
        internal static string OpKey(string raw)
        {
            var sb = new StringBuilder();
            foreach (var c in raw ?? "")
                if (c != ' ' && c != '-') sb.Append(c);
            return sb.ToString();
        }

        /// <summary>MergeString（ObjectWrapperTypeConverter：非空段以分隔符连）。</summary>
        internal static string MergeString(string separator, params string[] items)
        {
            var sb = new StringBuilder();
            foreach (var item in items)
            {
                if (string.IsNullOrEmpty(item)) continue;
                if (sb.Length > 0) sb.Append(separator);
                sb.Append(item);
            }
            return sb.ToString();
        }

        private static string F(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "";
            return v.ToString(v == Math.Floor(v) ? "#,##0" : "#,##0.###", CultureInfo.InvariantCulture);
        }

        private static double D(string s) { double v; return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0; }
        private static double? DOrNull(string s)
        {
            double v;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            return null;
        }
        private static string Attr(XElement e, string n) { var a = e == null ? null : e.Attribute(n); return a == null ? null : a.Value; }
        private static IEnumerable<XElement> Desc(XElement e, string local)
        {
            return e == null ? Enumerable.Empty<XElement>() : e.Descendants().Where(d => d.Name.LocalName == local);
        }
        private static IEnumerable<XElement> Kids(XElement e, string local)
        {
            return e == null ? Enumerable.Empty<XElement>() : e.Elements().Where(d => d.Name.LocalName == local);
        }
        private static bool IsNested(XElement relOp)
        {
            for (var a = relOp.Parent; a != null; a = a.Parent)
                if (a.Name.LocalName == "RelOp") return true;
            return false;
        }
        private static XElement OpEl(XElement relOp)
        {
            // MemoryFractions 在算子元素之前（xsd RelOpType 序列：OutputList/Warnings/MemoryFractions/
            // 算子元素）——不跳过会把 Sort/Hash 的算子元素当成它，ChildRelOps 找不到下游子树，
            // 图里整棵子树消失（2026-11-09 用户 Query 4「sort 节点之前的树没有显示」）
            foreach (var ch in relOp.Elements())
            {
                var n = ch.Name.LocalName;
                if (n == "OutputList" || n == "Warnings" || n == "MemoryFractions" || n == "RunTimeInformation"
                    || n == "MemoryGrantInfo" || n == "ThreadStat") continue;
                return ch;
            }
            return null;
        }
        private static IEnumerable<XElement> ChildRelOps(XElement relOp)
        {
            var op = OpEl(relOp);
            if (op == null) yield break;
            foreach (var d in op.Descendants())
            {
                if (d.Name.LocalName != "RelOp") continue;
                var a = d.Parent;
                while (a != null && a.Name.LocalName != "RelOp") a = a.Parent;
                if (a != null && ReferenceEquals(a, relOp)) yield return d;
            }
        }
    }

    // ── 算子目录（OperationTable 移植：枚举键→显示名/描述/图标键）──

    internal static class SqlPlanOpCatalog
    {
        private sealed class Op
        {
            public string Name, Description, Image;
        }

        private static readonly Dictionary<string, Op> Table = new Dictionary<string, Op>(StringComparer.Ordinal)
        {
            // 物理算子（SR 英文显示名+描述）
            { "AdaptiveJoin", new Op{ Name="Adaptive Join", Description="Chooses dynamically between hash join and nested loops.", Image="adaptiveJoin" } },
            { "Assert", new Op{ Name="Assert", Description="Used to verify that a specified condition exists.", Image="assert" } },
            { "Bitmap", new Op{ Name="Bitmap", Description="Bitmap.", Image="bitmap" } },
            { "ClusteredIndexDelete", new Op{ Name="Clustered Index Delete", Description="Delete rows from a clustered index.", Image="clusteredIndexDelete" } },
            { "ClusteredIndexInsert", new Op{ Name="Clustered Index Insert", Description="Insert rows in a clustered index.", Image="clusteredIndexInsert" } },
            { "ClusteredIndexScan", new Op{ Name="Clustered Index Scan", Description="Scanning a clustered index, entirely or only a range.", Image="clusteredIndexScan" } },
            { "ClusteredIndexSeek", new Op{ Name="Clustered Index Seek", Description="Scanning a particular range of rows from a clustered index.", Image="clusteredIndexSeek" } },
            { "ClusteredIndexUpdate", new Op{ Name="Clustered Index Update", Description="Update rows in a clustered index.", Image="clusteredIndexUpdate" } },
            { "ClusteredIndexMerge", new Op{ Name="Clustered Index Merge", Description="Clustered Index Merge.", Image="clusteredIndexMerge" } },
            { "ClusteredUpdate", new Op{ Name="Clustered Update", Description="Clustered Update.", Image="clusteredUpdate" } },
            { "Collapse", new Op{ Name="Collapse", Description="Collapse.", Image="collapse" } },
            { "ComputeScalar", new Op{ Name="Compute Scalar", Description="Compute new values from existing values in a row.", Image="computeScalar" } },
            { "Concatenation", new Op{ Name="Concatenation", Description="Append multiple input tables to form the output table.", Image="concatenation" } },
            { "ConstantScan", new Op{ Name="Constant Scan", Description="Scan an internal table of constants.", Image="constantScan" } },
            { "DeletedScan", new Op{ Name="Deleted Scan", Description="Deleted Scan.", Image="deletedScan" } },
            { "Filter", new Op{ Name="Filter", Description="Restricting the set of rows based on a predicate.", Image="filter" } },
            { "HashMatch", new Op{ Name="Hash Match", Description="Use each row from the top input to build a hash table, and each row from the bottom input to probe into the hash table, outputting all matching rows.", Image="hashMatch" } },
            { "IndexDelete", new Op{ Name="Index Delete", Description="Delete rows from index.", Image="indexDelete" } },
            { "IndexInsert", new Op{ Name="Index Insert", Description="Insert rows into an index.", Image="indexInsert" } },
            { "IndexScan", new Op{ Name="Index Scan", Description="Scan a nonclustered index, entirely or only a range.", Image="indexScan" } },
            { "ColumnstoreIndexDelete", new Op{ Name="Columnstore Index Delete", Description="Columnstore Index Delete.", Image="columnstoreIndexDelete" } },
            { "ColumnstoreIndexInsert", new Op{ Name="Columnstore Index Insert", Description="Columnstore Index Insert.", Image="columnstoreIndexInsert" } },
            { "ColumnstoreIndexMerge", new Op{ Name="Columnstore Index Merge", Description="Columnstore Index Merge.", Image="columnstoreIndexMerge" } },
            { "ColumnstoreIndexScan", new Op{ Name="Columnstore Index Scan", Description="Columnstore Index Scan.", Image="columnstoreIndexScan" } },
            { "ColumnstoreIndexUpdate", new Op{ Name="Columnstore Index Update", Description="Columnstore Index Update.", Image="columnstoreIndexUpdate" } },
            { "IndexSeek", new Op{ Name="Index Seek", Description="Scan a particular range of rows from a nonclustered index.", Image="indexSeek" } },
            { "IndexSpool", new Op{ Name="Index Spool", Description="Reformats the data from the input into a temporary index, which is then used for seeking with the supplied seek predicate.", Image="indexSpool" } },
            { "IndexUpdate", new Op{ Name="Index Update", Description="Update rows in an index.", Image="indexUpdate" } },
            { "InsertedScan", new Op{ Name="Inserted Scan", Description="Inserted Scan.", Image="insertedScan" } },
            { "LogRowScan", new Op{ Name="Log Row Scan", Description="Scan the rows in the log.", Image="logRowScan" } },
            { "MergeInterval", new Op{ Name="Merge Interval", Description="Merge Interval.", Image="mergeInterval" } },
            { "MergeJoin", new Op{ Name="Merge Join", Description="Match rows from two suitably sorted input tables exploiting their sort order.", Image="mergeJoin" } },
            { "NestedLoops", new Op{ Name="Nested Loops", Description="For each row in the top (outer) input, scan the bottom (inner) input, and output matching rows.", Image="nestedLoops" } },
            { "Parallelism", new Op{ Name="Parallelism", Description="An operation involving parallelism.", Image="parallelism" } },
            { "ParameterTableScan", new Op{ Name="Parameter Table Scan", Description="Parameter Table Scan.", Image="parameterTableScan" } },
            { "Print", new Op{ Name="Print", Description="Print.", Image="print" } },
            { "Put", new Op{ Name="Put", Description="Put.", Image="put" } },
            { "Rank", new Op{ Name="Rank", Description="Rank.", Image="rank" } },
            { "ForeignKeyReferencesCheck", new Op{ Name="Foreign Key References Check", Description="Foreign Key References Check.", Image="foreignKeyReferencesCheck" } },
            { "RemoteDelete", new Op{ Name="Remote Delete", Description="Remote Delete.", Image="remoteDelete" } },
            { "RemoteIndexScan", new Op{ Name="Remote Index Scan", Description="Remote Index Scan.", Image="remoteIndexScan" } },
            { "RemoteIndexSeek", new Op{ Name="Remote Index Seek", Description="Remote Index Seek.", Image="remoteIndexSeek" } },
            { "RemoteInsert", new Op{ Name="Remote Insert", Description="Remote Insert.", Image="remoteInsert" } },
            { "RemoteQuery", new Op{ Name="Remote Query", Description="Send a SQL query to another than the current SQL Server.", Image="remoteQuery" } },
            { "RemoteScan", new Op{ Name="Remote Scan", Description="Scan rows in a table stored in a database or file other than the current database server.", Image="remoteScan" } },
            { "RemoteUpdate", new Op{ Name="Remote Update", Description="Remote Update.", Image="remoteUpdate" } },
            { "RIDLookup", new Op{ Name="RID Lookup", Description="RID Lookup", Image="ridLookup" } },
            { "RowCountSpool", new Op{ Name="Row Count Spool", Description="Stores the data from the input into a temporary table in order to optimize rewinds.", Image="rowCountSpool" } },
            { "Segment", new Op{ Name="Segment", Description="Segment.", Image="segment" } },
            { "Sequence", new Op{ Name="Sequence", Description="Process each input, in sequence from top to bottom.", Image="sequence" } },
            { "SequenceProject", new Op{ Name="Sequence Project", Description="Adds columns to perform computations over an ordered set.", Image="sequenceProject" } },
            { "Sort", new Op{ Name="Sort", Description="Sort the input.", Image="sort" } },
            { "Split", new Op{ Name="Split", Description="Split.", Image="split" } },
            { "StreamAggregate", new Op{ Name="Stream Aggregate", Description="Compute summary values for groups of rows in a suitably sorted stream.", Image="streamAggregate" } },
            { "Switch", new Op{ Name="Switch", Description="Switch.", Image="switchStatement" } },
            { "Tablevaluedfunction", new Op{ Name="Table Valued Function", Description="Table valued function.", Image="tableValuedFunction" } },
            { "TableDelete", new Op{ Name="Table Delete", Description="Table Delete.", Image="tableDelete" } },
            { "TableInsert", new Op{ Name="Table Insert", Description="Table Insert.", Image="tableInsert" } },
            { "TableScan", new Op{ Name="Table Scan", Description="Scan rows from a table.", Image="tableScan" } },
            { "TableSpool", new Op{ Name="Table Spool", Description="Stores the data from the input into a temporary table in order to optimize rewinds.", Image="tableSpool" } },
            { "TableUpdate", new Op{ Name="Table Update", Description="Table Update.", Image="tableUpdate" } },
            { "TableMerge", new Op{ Name="Table Merge", Description="Table Merge.", Image="tableMerge" } },
            { "TFP", new Op{ Name="TFP", Description="TFP.", Image="tfp" } },
            { "Top", new Op{ Name="Top", Description="Select the first few rows based on a sort order.", Image="top" } },
            { "UDX", new Op{ Name="UDX", Description="UDX.", Image="udx" } },
            { "BatchHashTableBuild", new Op{ Name="Batch Hash Table Build", Description="Batch Hash Table Build.", Image="batchHashTableBuild" } },
            { "WindowSpool", new Op{ Name="Window Spool", Description="Expands each row into the set of rows that represent the window associated with it.", Image="windowSpool" } },
            { "WindowAggregate", new Op{ Name="Window Aggregate", Description="Computes values of functions across the windows defined by the OVER clause. Input rowset is suitably sorted stream.", Image="windowAggregate" } },
            { "FetchQuery", new Op{ Name="Fetch Query", Description="Fetch Query.", Image="fetchQuery" } },
            { "PopulateQuery", new Op{ Name="Population Query", Description="Population Query.", Image="populateQuery" } },
            { "RefreshQuery", new Op{ Name="Refresh Query", Description="Refresh Query.", Image="refreshQuery" } },
            { "Result", new Op{ Name="Result", Description="Result.", Image="result" } },
            { "Aggregate", new Op{ Name="Aggregate", Description="Aggregate.", Image="aggregate" } },
            { "Assign", new Op{ Name="Assign", Description="Assign.", Image="assign" } },
            { "ArithmeticExpression", new Op{ Name="Arithmetic Expression", Description="Arithmetic Expression.", Image="arithmeticExpression" } },
            { "BookmarkLookup", new Op{ Name="Bookmark Lookup", Description="Bookmark Lookup.", Image="bookmarkLookup" } },
            { "Convert", new Op{ Name="Convert", Description="Convert.", Image="convert" } },
            { "Declare", new Op{ Name="Declare", Description="Declare.", Image="declare" } },
            { "Delete", new Op{ Name="Delete", Description="Removes the specified rows from the specified table.", Image="deleteOperator" } },
            { "Dynamic", new Op{ Name="Dynamic", Description="Dynamic.", Image="dynamic" } },
            { "HashMatchRoot", new Op{ Name="Hash Match Root", Description="Hash Match Root.", Image="hashMatchRoot" } },
            { "HashMatchTeam", new Op{ Name="Hash Match Team", Description="Hash Match Team.", Image="hashMatchTeam" } },
            { "If", new Op{ Name="If", Description="If.", Image="ifOperator" } },
            { "Insert", new Op{ Name="Insert", Description="Adds a row to table.", Image="insert" } },
            { "Intrinsic", new Op{ Name="Intrinsic", Description="Intrinsic.", Image="intrinsic" } },
            { "Keyset", new Op{ Name="Keyset", Description="Keyset.", Image="keyset" } },
            { "Locate", new Op{ Name="Locate", Description="Locate.", Image="locate" } },
            { "PopulationQuery", new Op{ Name="Population Query", Description="Population Query.", Image="populationQuery" } },
            { "SetFunction", new Op{ Name="Set Function", Description="Set Function.", Image="setFunction" } },
            { "Snapshot", new Op{ Name="Snapshot", Description="Snapshot.", Image="snapshot" } },
            { "Spool", new Op{ Name="Spool", Description="Saving temporarily an intermediate query result.", Image="spool" } },
            { "TSQL", new Op{ Name="SQL", Description="SQL.", Image="tsql" } },
            { "Update", new Op{ Name="Update", Description="Modify the values in the specified table.", Image="update" } },
            { "KeyLookup", new Op{ Name="Key Lookup", Description="Uses a supplied clustering key to lookup on a table that has a clustered index.", Image="keyLookup" } },
            { "Apply", new Op{ Name="Apply", Description="Apply.", Image="apply" } },
            { "Broadcast", new Op{ Name="Broadcast", Description="Broadcast.", Image="broadcast" } },
            { "ComputeToControlNode", new Op{ Name="Compute To Control Node", Description="Compute To Control Node.", Image="computeToControlNode" } },
            { "ConstTableGet", new Op{ Name="Constant Table Get", Description="Constant Table Get.", Image="constTableGet" } },
            { "ControlToComputeNodes", new Op{ Name="Control To Compute Nodes", Description="Control To Compute Nodes.", Image="controlToComputeNodes" } },
            { "ExternalBroadcast", new Op{ Name="External Broadcast", Description="External Broadcast.", Image="externalBroadcast" } },
            { "ExternalExport", new Op{ Name="External Export", Description="External Export.", Image="externalExport" } },
            { "ExternalLocalStreaming", new Op{ Name="External Local Streaming", Description="External Local Streaming.", Image="externalLocalStreaming" } },
            { "ExternalRoundRobin", new Op{ Name="External Round Robin", Description="External Round Robin.", Image="externalRoundRobin" } },
            { "ExternalShuffle", new Op{ Name="External Shuffle", Description="External Shuffle.", Image="externalShuffle" } },
            { "Get", new Op{ Name="Get", Description="Get.", Image="get" } },
            { "GbApply", new Op{ Name="GbApply", Description="GbApply.", Image="groupByApply" } },
            { "GbAgg", new Op{ Name="GbAgg", Description="GbAgg.", Image="groupByAggregate" } },
            { "Join", new Op{ Name="Join", Description="Join.", Image="join" } },
            { "LocalCube", new Op{ Name="LocalCube", Description="LocalCube.", Image="localCube" } },
            { "Project", new Op{ Name="Project", Description="Project.", Image="project" } },
            { "Shuffle", new Op{ Name="Shuffle", Description="Shuffle.", Image="shuffle" } },
            { "SingleSourceRoundRobin", new Op{ Name="Single Source Round Robin", Description="Single Source Round Robin.", Image="singleSourceRoundRobin" } },
            { "SingleSourceShuffle", new Op{ Name="Single Source Shuffle", Description="Single Source Shuffle.", Image="singleSourceShuffle" } },
            { "Trim", new Op{ Name="Trim", Description="Trim.", Image="trim" } },
            { "Union", new Op{ Name="Union", Description="Union.", Image="union" } },
            { "UnionAll", new Op{ Name="Union All", Description="Union All.", Image="unionAll" } },
            // 语句
            { "SELECT", new Op{ Name="SELECT", Description=null, Image="result" } },
            { "COND", new Op{ Name="COND", Description=null, Image="ifOperator" } },
        };

        // 逻辑算子显示名（LogicalOperations 表：仅名字参与第二行 "(逻辑名)"）
        private static readonly Dictionary<string, string> LogicalNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "Aggregate", "Aggregate" }, { "Assert", "Assert" }, { "ClusteredIndexScan", "Clustered Index Scan" },
            { "ClusteredIndexSeek", "Clustered Index Seek" }, { "ClusteredUpdate", "Clustered Update" },
            { "Collapse", "Collapse" }, { "ComputeScalar", "Compute Scalar" }, { "Concatenation", "Concatenation" },
            { "ConstantScan", "Constant Scan" }, { "Delete", "Delete" }, { "DeletedScan", "Deleted Scan" },
            { "DistinctSort", "Distinct Sort" }, { "Distinct", "Distinct" }, { "EagerSpool", "Eager Spool" },
            { "Filter", "Filter" }, { "FlowDistinct", "Flow Distinct" }, { "FullOuterJoin", "Full Outer Join" },
            { "GatherStreams", "Gather Streams" }, { "IndexScan", "Index Scan" }, { "IndexSeek", "Index Seek" },
            { "InnerApply", "Inner Apply" }, { "InnerJoin", "Inner Join" }, { "Insert", "Insert" },
            { "InsertedScan", "Inserted Scan" }, { "IntersectAll", "Intersect All" }, { "Intersect", "Intersect" },
            { "KeyLookup", "Key Lookup" }, { "LazySpool", "Lazy Spool" }, { "LeftAntiSemiApply", "Left Anti Semi Apply" },
            { "LeftAntiSemiJoin", "Left Anti Semi Join" }, { "LeftOuterApply", "Left Outer Apply" },
            { "LeftOuterJoin", "Left Outer Join" }, { "LeftSemiApply", "Left Semi Apply" }, { "LeftSemiJoin", "Left Semi Join" },
            { "LogRowScan", "Log Row Scan" }, { "MergeInterval", "Merge Interval" }, { "ParameterTableScan", "Parameter Table Scan" },
            { "PartialAggregate", "Partial Aggregate" }, { "Print", "Print" }, { "Put", "Put" }, { "Rank", "Rank" },
            { "ForeignKeyReferencesCheck", "Foreign Key References Check" }, { "RemoteDelete", "Remote Delete" },
            { "RemoteIndexScan", "Remote Index Scan" }, { "RemoteIndexSeek", "Remote Index Seek" },
            { "RemoteInsert", "Remote Insert" }, { "RemoteQuery", "Remote Query" }, { "RemoteScan", "Remote Scan" },
            { "RemoteUpdate", "Remote Update" }, { "RepartitionStreams", "Repartition Streams" },
            { "RIDLookup", "RID Lookup" }, { "RightAntiSemiJoin", "Right Anti Semi Join" },
            { "RightOuterJoin", "Right Outer Join" }, { "RightSemiJoin", "Right Semi Join" }, { "Segment", "Segment" },
            { "Sequence", "Sequence" }, { "Sort", "Sort" }, { "Split", "Split" }, { "Switch", "Switch" },
            { "Tablevaluedfunction", "Table Valued Function" }, { "TableScan", "Table Scan" }, { "Top", "Top" },
            { "TopNSort", "TopN Sort" }, { "UDX", "UDX" }, { "Union", "Union" }, { "Update", "Update" },
            { "Merge", "Merge" }, { "BatchHashTableBuild", "Batch Hash Table Build" }, { "WindowSpool", "Window Spool" },
            { "DistributeStreams", "Distribute Streams" }, { "AntiDiff", "Anti Diff" }, { "BitmapCreate", "Bitmap Create" },
            { "CrossJoin", "Cross Join" }, { "MergeStats", "Merge Stats" }, { "LocalStats", "Local Stats" },
        };

        public static string DisplayName(string key)
        {
            Op op;
            if (Table.TryGetValue(key ?? "", out op)) return op.Name;
            string ln;
            if (LogicalNames.TryGetValue(key ?? "", out ln)) return ln;
            return null;
        }

        public static string Description(string key)
        {
            Op op;
            return Table.TryGetValue(key ?? "", out op) ? op.Description : null;
        }

        /// <summary>图标键（RelOpTypeParser：逻辑算子有图标的优先——Gather/Repartition Streams 走 parallelism 系；否则物理算子）。</summary>
        public static string Image(string physicalKey, string logicalKey)
        {
            if (logicalKey == "GatherStreams") return "parallelism";
            if (logicalKey == "RepartitionStreams") return "parallelismRepartition";
            if (logicalKey == "DistributeStreams") return "parallelismDistribute";
            Op op;
            if (Table.TryGetValue(physicalKey ?? "", out op) && op.Image != null) return op.Image;
            return logicalKey != null && Table.TryGetValue(logicalKey, out op) && op.Image != null ? op.Image : "iteratorCatchAll";
        }
    }

    // ── 控件（reactFlowExecutionPlan.tsx/.css + 周边浮层/面板的 WPF 移植）──

    /// <summary>
    /// 图形计划控件（mssql 复刻）：页面=多语句纵排（各=成本头+查询行+缺失索引推荐条+图区）；
    /// 图区=根左子右的 80×80 图标节点（cost 顶部居中、label 下垂、可折叠、徽章右下）+
    /// smooth-step 边（箭头父端指左、粗细=log10 行数、行数胶囊右对齐贴子端）；
    /// 查看方法=右侧图标条 12 钮（保存/XML/查询/缩放×4/查找/属性/最贵/tooltip 开关）+
    /// 点击 tooltip(520px 指标网格)+属性面板(树/排序/筛选/全值)+查找节点(属性+比较符)+
    /// 高亮最贵(7 指标)+滚轮平移(边界放行)/Ctrl+滚轮缩放(1%–200%)+适应。
    /// </summary>
    public sealed class SqlPlanGraphControl : UserControl
    {
        /// <summary>推荐脚本送编辑器请求（缺失索引 queryWithDescription——mssql onShowQuery 同款）。</summary>
        public event Action<string> OpenScriptRequested;
        /// <summary>保存计划请求（图标条 Save Plan——宿主走已有 .sqlplan 导出）。</summary>
        public event Action SavePlanRequested;
        /// <summary>查看计划 XML 请求（图标条 Open XML——宿主切回树文本页）。</summary>
        public event Action ShowXmlRequested;
        /// <summary>在新编辑器打开查询文本请求（图标条 Open Query / 头部打开钮）。</summary>
        public event Action<string> ShowQueryRequested;

        private readonly DockPanel _stack = new DockPanel();
        private readonly ScrollViewer _page;
        private SqlPlanGraphModel _model;
        private readonly List<SqlPlanStatementView> _views = new List<SqlPlanStatementView>();

        // ──「引用到会话」（2026-11-04 契约 v1.6）：语句视图右键菜单构造+触发集中在本控件 ──
        // （语句视图持 owner 引用；菜单项点击→SqlSessionQuote.Send；flash 经 QuoteFlash 上浮）。

        /// <summary>引用回告落点（宿主 SqlResultView 注入计划页状态行；null=吞——测试/无宿主场景）。</summary>
        internal Action<string> QuoteFlash;
        /// <summary>最近一次 SetModel 的页签名（引用 Title 前缀；可缺省保留旧值）。</summary>
        private string _tabTitle;

        public SqlPlanGraphControl()
        {
            _page = new ScrollViewer
            {
                Content = _stack,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = Brushes.Transparent,   // mssql 计划画布透明叠在页面底上（不用卡片色打底）
            };
            // 2026-11-04 用户实录「结果区右侧还有那么宽的东西」：系统滚动条（箭头钮+灰轨）
            // 是结果区右缘唯一残留的原生件，换编辑器同款细条（16px 轨道/空闲 10px 药丸）
            SqlSubtleScrollBar.InstallVertical(_page);
            // 内容不满视口时撑满（StackPanel 自然高会让计划悬在结果区上半截——末位语句视图填充剩余）
            _page.SizeChanged += (s, e) => _stack.MinHeight = e.NewSize.Height;
            Content = _page;
        }

        public void SetModel(SqlPlanGraphModel model) { SetModel(model, null); }

        /// <summary>喂模型（tabTitle 可缺省=保留上次；「引用到会话」Title 前缀用）。</summary>
        public void SetModel(SqlPlanGraphModel model, string tabTitle)
        {
            _model = model;
            if (tabTitle != null) _tabTitle = tabTitle;
            _stack.Children.Clear();
            _views.Clear();
            if (model != null)
            {
                var byId = model.Nodes.ToDictionary(n => n.Id);
                foreach (var sg in model.Statements)
                {
                    var view = new SqlPlanStatementView(model, sg, byId, this);
                    _views.Add(view);
                }
                // 除末位外全部 Dock=Top 依序堆叠；末位语句视图不设 Dock=LastChildFill 填充剩余
                for (int i = 0; i < _views.Count; i++)
                {
                    if (i < _views.Count - 1) DockPanel.SetDock(_views[i], Dock.Top);
                    _stack.Children.Add(_views[i]);
                }
                if (model.Truncated)
                {
                    var cap = new TextBlock
                    {
                        Text = "…[节点帽 " + NodeCap + " 截断——按文档序保序]",
                        FontSize = 11, Foreground = Brushes.DimGray, Margin = new Thickness(8, 4, 8, 8),
                    };
                    DockPanel.SetDock(cap, Dock.Top);
                    _stack.Children.Insert(Math.Max(0, _stack.Children.Count - 1), cap);   // 插在填充视图之前
                }
            }
        }

        // ── 事件出口（语句视图 → 宿主）──
        internal void OnScript(string script) { var h = OpenScriptRequested; if (h != null) h(script); }
        internal void OnSavePlan() { var h = SavePlanRequested; if (h != null) h(); }
        internal void OnShowXml() { var h = ShowXmlRequested; if (h != null) h(); }
        internal void OnShowQuery(string q) { var h = ShowQueryRequested; if (h != null) h(q); }

        // ──「引用到会话」菜单构造与触发（2026-11-04 契约 v1.6；语句视图右键挂接调）──

        /// <summary>节点右键菜单：①此算子及所在语句计划（一个动作带三样——算子上下文+整个语句
        /// SQL+整个语句执行计划树，2026-11-04 用户规格澄清）②本语句计划。</summary>
        internal ContextMenu BuildNodeQuoteMenu(SqlPlanGraphNode n, SqlPlanStatementGraph sg)
        {
            bool actual = _model != null && _model.ActualPlan;
            var menu = new ContextMenu();
            menu.Items.Add(MkQuoteItem("引用此算子及所在语句计划到会话", () =>
                DoQuote(SqlSessionQuote.BuildPlanNode(_tabTitle, sg, n, _model, actual))));
            menu.Items.Add(MkQuoteItem("引用本语句执行计划到会话", () =>
                DoQuote(SqlSessionQuote.BuildPlanStatement(_tabTitle, sg, actual))));
            return menu;
        }

        /// <summary>空白右键菜单：单语句=本语句一项；多语句=逐语句（带首行摘要）+全部
        /// （多语句批"本语句"无指代——逐项列出消歧，方案 §5.2）。</summary>
        internal ContextMenu BuildBlankQuoteMenu()
        {
            var menu = new ContextMenu();
            var model = _model;
            if (model == null || model.Statements.Count == 0) return menu;
            bool actual = model.ActualPlan;
            if (model.Statements.Count == 1)
            {
                var sg = model.Statements[0];
                menu.Items.Add(MkQuoteItem("引用本语句执行计划到会话", () =>
                    DoQuote(SqlSessionQuote.BuildPlanStatement(_tabTitle, sg, actual))));
                return menu;
            }
            foreach (var sg in model.Statements)
            {
                var head = QuoteHeadLine(sg.QueryText, 24);
                menu.Items.Add(MkQuoteItem("引用语句 " + sg.Index + " 执行计划到会话" + head, () =>
                    DoQuote(SqlSessionQuote.BuildPlanStatement(_tabTitle, sg, actual))));
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(MkQuoteItem("引用全部执行计划到会话", () =>
                DoQuote(SqlSessionQuote.BuildPlanAll(_tabTitle, model.SourceDocs, actual))));
            return menu;
        }

        /// <summary>发送引用（flash 经 QuoteFlash 上浮宿主计划页状态行；null=吞）。</summary>
        internal void DoQuote(SqlSessionQuote.QuoteDraft d)
        {
            SqlSessionQuote.Send(d, QuoteFlash);
        }

        private static MenuItem MkQuoteItem(string header, Action onClick)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (s, e) => onClick();
            return mi;
        }

        /// <summary>语句首行摘要（菜单项括注；空=空串）。</summary>
        private static string QuoteHeadLine(string s, int max)
        {
            var t = (s ?? "").Trim();
            var nl = t.IndexOfAny(new[] { '\r', '\n' });
            if (nl >= 0) t = t.Substring(0, nl);
            if (t.Length > max) t = t.Substring(0, max) + "…";
            return t.Length == 0 ? "" : "（" + t + "）";
        }

        /// <summary>探针：节点右键引用菜单项文本（钉菜单在场；viewIdx 经 GuiTestNode 路由）。</summary>
        internal List<string> GuiTestQuoteNodeMenuItems(int nodeId)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n != null) return QuoteMenuTexts(v.GuiTestNodeContextMenu(n));
            }
            return new List<string>();
        }

        /// <summary>探针：第 i 语句视图空白右键菜单项文本（单语句=1 项；多语句=N+全部）。</summary>
        internal List<string> GuiTestQuoteBlankMenuItems(int viewIdx)
        {
            return 0 <= viewIdx && viewIdx < _views.Count
                ? QuoteMenuTexts(_views[viewIdx].GuiTestBlankContextMenu())
                : new List<string>();
        }

        /// <summary>探针：模拟点击节点引用菜单第 itemIdx 项（0 基；RaiseEvent Click——
        /// 与真实点击同一处理器，冒烟「菜单闭包→DoQuote→Send→Raise」全链）。返回 ok/no-item。</summary>
        internal string GuiTestInvokeNodeQuote(int nodeId, int itemIdx)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n == null) continue;
                var menu = v.GuiTestNodeContextMenu(n);
                var mi = menu != null ? menu.Items.OfType<MenuItem>().Skip(itemIdx).FirstOrDefault() : null;
                if (mi == null) return "no-item";
                mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                return "ok";
            }
            return "no-node";
        }

        private static List<string> QuoteMenuTexts(ContextMenu menu)
        {
            var list = new List<string>();
            if (menu == null) return list;
            foreach (var it in menu.Items)
            {
                var mi = it as MenuItem;
                list.Add(mi != null ? Convert.ToString(mi.Header) : "-");
            }
            return list;
        }

        // ── GuiTest 探针（兼容旧面）──

        internal int GuiTestChildCount { get { return _views.Sum(v => v.GuiTestCanvasChildCount); } }
        internal double GuiTestZoom { get { return _views.Count > 0 ? _views[0].GuiTestZoom : 1.0; } }

        /// <summary>探针：滚动条样式口径（2026-11-04 用户实录"结果区右侧那么宽的东西"——
        /// 计划页/属性面板须装编辑器同款细条，不得残留系统箭头滚动条）。</summary>
        internal string GuiTestScrollBarStyles
        {
            get
            {
                bool pageStyled = _page.Resources[typeof(ScrollBar)] is Style;
                bool propsStyled = _views.Count > 0 && _views[0].GuiTestPropsScrollBarStyled;
                return "page=" + (pageStyled ? "subtle" : "native") + " props=" + (propsStyled ? "subtle" : "native");
            }
        }

        /// <summary>探针：第 i 个语句视图实际高度（结果区占满回归——末位视图应填充剩余高度）。</summary>
        internal double GuiTestViewHeight(int i) { return 0 <= i && i < _views.Count ? _views[i].ActualHeight : 0; }

        /// <summary>探针：第 i 个语句视图的图区宿主实际尺寸（居中回归用）。</summary>
        internal Size GuiTestHostSize(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestHostSize : new Size(0, 0); }

        /// <summary>探针：第 i 个语句视图的内容外框相对图区宿主的实际矩形（含画布布局偏移）。</summary>
        internal Rect GuiTestPlanRectInHost(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestPlanRectInHost : Rect.Empty; }

        /// <summary>探针：第 i 个语句视图的属性面板矩形（_body 坐标；收起=Empty）。</summary>
        internal Rect GuiTestPropsPaneRect(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestPropsPaneRectInBody : Rect.Empty; }

        /// <summary>探针：第 i 个语句视图的右侧图标条矩形（_body 坐标）。</summary>
        internal Rect GuiTestToolbarRect(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestToolbarRectInBody : Rect.Empty; }

        /// <summary>探针：第 i 个语句视图的图标条竖带矩形（语句视图坐标；顶端应与头部齐平为 0）。</summary>
        internal Rect GuiTestToolbarRectInView(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestToolbarRectInView : Rect.Empty; }

        /// <summary>探针：第 i 个语句视图的图标条按钮顺序（分隔="divider"）。</summary>
        internal List<string> GuiTestToolbarItems(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestToolbarItems : new List<string>(); }

        /// <summary>探针：第 i 个语句视图的图标按钮列自然高（362=11×32+2 分隔）。</summary>
        internal double GuiTestToolbarItemsHeight(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestToolbarItemsHeight : 0; }

        /// <summary>探针：第 i 个语句视图的图标条缩放系数（1=原始 32×32）。</summary>
        internal double GuiTestToolbarScale(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestToolbarScale : 1; }

        internal List<string> GuiTestHeaders
        {
            get { return _views.Select(v => v.GuiTestHeaderText).ToList(); }
        }

        /// <summary>探针：第 i 个语句视图头部的查询原文行。</summary>
        internal string GuiTestHeaderQuery(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestHeaderQueryText : ""; }

        /// <summary>探针：第 i 个语句视图头部卡片外观（底色|下边线|线宽）。</summary>
        internal string GuiTestHeaderCard(int i) { return 0 <= i && i < _views.Count ? _views[i].GuiTestHeaderCard : ""; }

        /// <summary>探针：第 i 个语句视图头部查询行的逐 Run（文本\t颜色）。</summary>
        internal List<string> GuiTestHeaderQueryRuns(int i)
        {
            return 0 <= i && i < _views.Count ? _views[i].GuiTestHeaderQueryRuns : new List<string>();
        }

        /// <summary>探针：节点排版（cost/label：种类|字体|字号|宽|文本）。</summary>
        internal string GuiTestNodeTypography(int nodeId)
        {
            foreach (var v in _views)
                if (v.GuiTestNode(nodeId) != null) return v.GuiTestNodeTypography(nodeId);
            return "";
        }

        /// <summary>探针：折叠钮图标（path|12|#颜色；无子节点/文字字形=空串）。</summary>
        internal string GuiTestCollapseIcon(int nodeId)
        {
            foreach (var v in _views)
                if (v.GuiTestNode(nodeId) != null) return v.GuiTestCollapseIcon(nodeId);
            return "";
        }

        /// <summary>探针：点选节点开属性面板（返回面板文本）。</summary>
        internal string GuiTestOpenProps(int nodeId)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n != null) return v.GuiTestOpenProps(n);
            }
            return null;
        }

        /// <summary>探针：构建节点 tooltip 文本（不真开浮层）。</summary>
        internal string GuiTestTooltipOf(int nodeId)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n != null) return v.GuiTestTooltipText(n);
            }
            return null;
        }

        /// <summary>探针：节点 tooltip 全文审计（真实构建路径逐 TextBlock：文本\t裁剪\t换行\t悬停全文）。</summary>
        internal List<string> GuiTestTooltipAuditOf(int nodeId)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n != null) return v.GuiTestTooltipAudit(n);
            }
            return null;
        }

        /// <summary>探针：节点 tooltip 的 Index 悬停定义（无索引=空串；含失败原因文本）。</summary>
        internal string GuiTestTooltipIndexDefinitionOf(int nodeId)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n != null) return v.GuiTestTooltipIndexDefinition(n);
            }
            return null;
        }

        /// <summary>探针：标题标识行索引名段的悬停定义（无段=空串）。</summary>
        internal string GuiTestTooltipTitleIndexDefinitionOf(int nodeId)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n != null) return v.GuiTestTooltipTitleIndexDefinition(n);
            }
            return null;
        }

        /// <summary>探针：footer 全文浮层的内嵌索引定义（"全文⇥定义"，无=空串）。</summary>
        internal string GuiTestTooltipFullTextIndexDefinitionOf(int nodeId)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n != null) return v.GuiTestTooltipFullTextIndexDefinition(n);
            }
            return null;
        }

        /// <summary>探针：Index 段承载元素（"类型|二级浮层底|段文本"，无段=空串）。</summary>
        internal string GuiTestTooltipIndexSegmentOf(int nodeId)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n != null) return v.GuiTestTooltipIndexSegment(n);
            }
            return null;
        }

        internal System.Windows.Media.Brush GuiTestTooltipFill(int nodeId)
        {
            foreach (var v in _views)
                if (v.GuiTestNode(nodeId) != null) return v.GuiTestTooltipFill(nodeId);
            return null;
        }

        /// <summary>探针：模拟点击节点弹提示——走与 MouseLeftButtonUp 完全相同的 ActivateNode 路径，
        /// 返回 "open;x;y"（浮层坐标，NaN/∞ 即定位失效）/ "closed" / "no-elem"。</summary>
        internal string GuiTestClickTooltip(int nodeId)
        {
            foreach (var v in _views)
            {
                var n = v.GuiTestNode(nodeId);
                if (n != null) return v.GuiTestClickTooltip(n);
            }
            return null;
        }
    }

    /// <summary>单语句视图：成本头+图区+右侧图标条+浮层（缩放/查找/最贵）+属性面板列。</summary>
    internal sealed class SqlPlanStatementView : Grid
    {
        private const double ToolbarW = 35;   // mssql 原版宽（2026-11-03 二次裁定「图标改回 32×32」；按钮 32 无间距贴右缘）
        private const double PropsDefaultW = 400, PropsMinW = 295;
        private const double MinHostH = 260;
        private const double ToolbarNaturalH = 11 * 32 + 2 * 5;   // 11 钮 + 2 分隔 = 362
        private const double ToolbarPadH = 4;                      // 图标条上下各 2px

        private readonly SqlPlanGraphModel _model;
        private readonly SqlPlanStatementGraph _sg;
        private readonly Dictionary<int, SqlPlanGraphNode> _byId;
        private readonly SqlPlanGraphControl _owner;

        // 图区与视口
        private readonly Border _host;
        private readonly Canvas _canvas = new Canvas();
        private readonly ScaleTransform _scale = new ScaleTransform(1, 1);
        private readonly TranslateTransform _pan = new TranslateTransform(0, 0);
        private bool _userMovedView;   // 用户手动缩放/平移后停用吸附适配
        private double _zoom = 1;
        private double _contentNaturalH;   // 本语句整棵树的自然高（未乘缩放；折叠不缩）——图区布局基线
        private double _appliedExtentH;    // 上次同步的图区布局高（=max(MinHostH, 自然高×zoom)）——识别父级撑高用
        private Rect _bounds;                       // 可见算子范围（flow 坐标，含 25 padding）
        private double _planW, _planH;
        private readonly List<UIElement> _rings = new List<UIElement>();   // 选中/高亮圈（重画先清）

        // 视图态
        private readonly HashSet<int> _collapsed = new HashSet<int>();
        private readonly HashSet<int> _hidden = new HashSet<int>();
        private int _selectedId;
        private int _highlightId = -1;
        private bool _tooltipsEnabled = true;
        private readonly Popup _tip = new Popup { AllowsTransparency = true };
        private int _tipNodeId = -1;
        private SqlPlanGraphEdge _tipEdge;
        private readonly Dictionary<int, Border> _nodeElems = new Dictionary<int, Border>();

        // 浮层/面板
        private readonly Grid _body;
        private readonly ColumnDefinition _propsCol;
        private FrameworkElement _zoomPanel, _findPanel, _highlightPanel;
        private Border _findBtn, _propsBtn, _highlightBtn, _tooltipBtn, _zoomCustomBtn;
        private FrameworkElement _toolbar;
        private StackPanel _toolbarBar;      // 图标按钮列（自然高 362，等比缩放在外层）
        private ScaleTransform _toolbarScale;
        private readonly SqlPlanPropsPane _propsPane;
        private GridSplitter _propsSplitter;

        internal SqlPlanStatementView(SqlPlanGraphModel model, SqlPlanStatementGraph sg,
            Dictionary<int, SqlPlanGraphNode> byId, SqlPlanGraphControl owner)
        {
            _model = model; _sg = sg; _byId = byId; _owner = owner;
            // 根：单行 × 两列。左列=头部/图区两行；右列=图标条（mssql：图标条是 planContainer
            // 的绝对右列 height:100%，从灰色头部顶端开始，头部/图区宽度=100%-35px；2026-11-04
            // 用户「图标竖条往上移到那两条灰色条顶端开始」）。
            // 图标条不再跨两行测量：跨行时 WPF Grid 把图标条期望高 366 整份加到图区行上
            // （视图比需要的高一个头部），单行根下 366 只约束整条视图，头部已占的部分不再重复计
            MinHeight = ToolbarNaturalH + ToolbarPadH;
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ToolbarW, GridUnitType.Pixel) });
            var left = new Grid();
            left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
            left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var header = BuildHeader();
            left.Children.Add(header);
            _body = new Grid();
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Pixel) });
            // 属性列：初始收起=0 宽（图区占满；打开时 ToggleProps 置 400/用户上次宽）
            _propsCol = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Pixel), MinWidth = 0 };
            _body.ColumnDefinitions.Add(_propsCol);
            // 图区宿主（ClipToBounds：视口外裁掉；透明底=页面底直通，同 mssql 画布）
            _host = new Border
            {
                Child = _canvas,
                Background = Brushes.Transparent,
                ClipToBounds = true,
                MinHeight = MinHostH,
            };
            // 固定尺寸 Canvas 放 Border 里会被隐式居中（偏移=(视口−画布)/2），与 _pan 的适配居中叠加
            // 导致整图右偏（2026-11-03 实拍自诊断 pan 正确但画面不居中）；锚定左上，位置只由 _pan 决定
            _canvas.HorizontalAlignment = HorizontalAlignment.Left;
            _canvas.VerticalAlignment = VerticalAlignment.Top;
            var tg = new TransformGroup();
            tg.Children.Add(_scale);
            tg.Children.Add(_pan);
            _canvas.RenderTransform = tg;
            _canvas.Background = Brushes.Transparent;   // 空白处可命中（平移起点/点空白关 tooltip）
            Grid.SetColumn(_host, 0);
            _body.Children.Add(_host);
            // 属性面板（默认收起）
            _propsPane = new SqlPlanPropsPane();
            _propsPane.Visibility = Visibility.Collapsed;
            _propsPane.CloseRequested += ToggleProps;   // 面板内 ✕ 与 ☰ 同路（列宽归零）
            Grid.SetColumn(_propsPane, 2);
            _body.Children.Add(_propsPane);
            _propsSplitter = new GridSplitter
            {
                Width = 5, Background = Brushes.Transparent, Cursor = Cursors.SizeWE,
                Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            Grid.SetColumn(_propsSplitter, 1);
            _body.Children.Add(_propsSplitter);
            Grid.SetRow(_body, 1);
            left.Children.Add(_body);
            Grid.SetColumn(left, 0);
            Children.Add(left);
            // 右侧图标条：最右独立列、纵跨整条视图（属性框展开时位于其左侧）
            var toolbar = BuildToolbar();
            _toolbar = toolbar;
            Grid.SetColumn(toolbar, 1);
            Children.Add(toolbar);
            // 浮层（挂根 Grid，右上角）
            AttachFloatingPanels();

            // 视口交互：滚轮平移（边界放行页面）/Ctrl+滚轮缩放（锚=画布原点）/拖拽平移
            _host.PreviewMouseWheel += OnHostWheel;
            // 空白平移起点：画布按本语句自己的树定尺寸，树比视口矮或缩放<1 时覆盖不到整块图区——
            // 图区宿主与画布两处都要接（MouseLeftButtonDown 是 Direct 事件，不会从画布冒泡到宿主）
            _canvas.MouseLeftButtonDown += OnCanvasDown;
            _host.MouseLeftButtonDown += OnCanvasDown;
            _host.MouseMove += OnCanvasMove;
            _host.MouseLeftButtonUp += OnCanvasUp;
            // 引用到会话（2026-11-04）：空白右键（命中宿主/画布自身=空白——与左键 OnCanvasDown
            // 同口径）弹语句/全部引用菜单；Opening 先关节点 tooltip（Popup 与菜单同屏打架）。
            // 挂宿主：画布之外的空白同样可弹；节点命中时自带的菜单更近，路由优先取节点菜单。
            _host.ContextMenu = _owner.BuildBlankQuoteMenu();
            _host.ContextMenuOpening += (s, e) => CloseTooltip();
            SizeChanged += (s, e) => ApplyViewport();
            // 开属性面板/拖分割条只改内部列宽（视图整体尺寸不变）——宿主自身也要挂
            _host.SizeChanged += (s, e) => ApplyViewport();

            // tooltip 浮层（520px 指标网格）
            _tip.AllowsTransparency = true;
            _tip.StaysOpen = false;   // 点击别处自动关

            _selectedId = _sg.RootNodeId;
            SelectStatementPropsTarget();
            RenderGraph();
            // 兜底：真实宿主里 SizeChanged 链路可能被吞（延迟挂树/尺寸一步到位等）——Loaded 与
            // 应用空闲各补一次适配（幂等：用户动过视口即静默），保证任何环境下默认居中+自适应
            Loaded += (s, e) => { if (!_userMovedView) ApplyViewport(); };
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_userMovedView && _host.ActualWidth > 0) ApplyViewport();
            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            // 终极兜底：LayoutUpdated（任何布局 pass 完成必发，不依赖尺寸变化）→ 空闲补适配。
            // 防抖走 idle+queued，用户动过视口即静默
            _host.LayoutUpdated += (s, e) =>
            {
                if (_userMovedView || _layoutSyncQueued || _host.ActualWidth <= 0 || _planW <= 0) return;
                _layoutSyncQueued = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _layoutSyncQueued = false;
                    if (!_userMovedView) ApplyViewport();
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };
        }

        private bool _layoutSyncQueued;

        // ── 头部（mssql executionPlanHeader.tsx：灰底卡片=成本摘要行 + 发丝线 + 单行语法高亮查询行；
        //    查询行尾=复制/打开小钮；缺失索引推荐条同卡片内。2026-11-04 用户「学习红框框住的
        //    Query cost 和代码，用类似卡片」）──

        private TextBlock _headerCost;
        private TextBlock _headerQuery;
        private string _headerQueryPlain = "";
        private Border _headerCard;

        private FrameworkElement BuildHeader()
        {
            var content = new StackPanel { Margin = new Thickness(8, 6, 8, 7) };
            _headerCost = new TextBlock
            {
                Text = "Query " + _sg.Index + ":  Query cost (relative to the script):  " +
                       _sg.CostPctOfBatch.ToString("0.00", CultureInfo.InvariantCulture) + "%",
                FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = WpfToken.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4),
            };
            content.Children.Add(_headerCost);
            // mssql normalizeExecutionPlanQuery：去掉前导分号组再 trimStart
            var query = (_sg.QueryText ?? "").TrimStart();
            while (query.Length > 0 && query[0] == ';') query = query.Substring(1).TrimStart();
            query = query.TrimEnd();
            _headerQueryPlain = query.Replace("\r", "").Replace("\n", " ");
            if (query.Length > 0)
            {
                _headerQuery = BuildHeaderQueryLine(query);
                _headerQuery.ToolTip = _sg.QueryText;
                var queryRow = new Border
                {
                    BorderBrush = WpfToken.Divider,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(0, 4, 0, 0),
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(_headerQuery);
                var actions = new StackPanel
                {
                    Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 0, 0),
                };
                var copy = MakeQueryActionButton("⧉", "Copy Query");
                var open = MakeQueryActionButton("↗", "Open Query");
                copy.MouseLeftButtonUp += (s, e) => { try { Clipboard.SetText(_sg.QueryText ?? ""); } catch { } };
                open.MouseLeftButtonUp += (s, e) => _owner.OnShowQuery(_sg.QueryText);
                actions.Children.Add(copy);
                actions.Children.Add(open);
                Grid.SetColumn(actions, 1);
                grid.Children.Add(actions);
                queryRow.Child = grid;
                content.Children.Add(queryRow);
            }
            foreach (var mi in _sg.MissingIndexes)
            {
                var script = mi.Script();
                var scriptLine = string.Join(" ", script.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).ToArray());
                var row = new Border
                {
                    Background = WpfToken.RecommendBg,
                    BorderBrush = WpfToken.RecommendBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(0, 4, 0, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = mi.Caption() + "\n\nOpen the recommended index script in a new query editor",
                    Child = new StackPanel { Orientation = Orientation.Horizontal },
                };
                var inner = (StackPanel)row.Child;
                inner.Children.Add(new TextBlock { Text = "💡", FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
                inner.Children.Add(new TextBlock
                {
                    Text = "Missing index", FontSize = 12, FontWeight = FontWeights.SemiBold,
                    Foreground = WpfToken.TextPrimary, Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                });
                inner.Children.Add(new Border
                {
                    Background = WpfToken.ImpactBg,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 0, 4, 0),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "Impact " + mi.ImpactPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                        FontSize = 11, Foreground = Brushes.Green,
                    },
                });
                inner.Children.Add(new TextBlock
                {
                    Text = scriptLine, FontSize = 11.5, Foreground = WpfToken.TextSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520, VerticalAlignment = VerticalAlignment.Center,
                });
                var full = mi.QueryWithDescription("query editor");
                row.MouseLeftButtonUp += (s, e) => _owner.OnScript(full);
                content.Children.Add(row);
            }
            _headerCard = new Border
            {
                Background = WpfToken.SubWindowBg,
                BorderBrush = WpfToken.Divider,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = content,
            };
            return _headerCard;
        }

        /// <summary>头部查询单行（mssql SqlText singleLine showLineBreaks）：12px 等宽 + T-SQL 语法
        /// 着色；原文换行显示为「 ↵ 」（空格包夹，避免行首吞字）；超宽尾部省略，悬停看原文。</summary>
        private static TextBlock BuildHeaderQueryLine(string query)
        {
            var tb = new TextBlock
            {
                FontFamily = MonoFont, FontSize = 12,
                Foreground = WpfToken.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                LineHeight = 17, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var lines = query.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var state = LineState.None;
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    tb.Inlines.Add(new Run(" "));
                    tb.Inlines.Add(new Run("\u21B5") { Foreground = WpfToken.TextTertiary });
                    tb.Inlines.Add(new Run(" "));
                }
                foreach (var span in TSqlColorizer.TokenizeLine(lines[i], ref state))
                {
                    var run = new Run(lines[i].Substring(span.Start, span.Length));
                    StyleRun(run, span.Kind);
                    tb.Inlines.Add(run);
                }
            }
            return tb;
        }

        // ── 右侧图标条（reactFlowIconMenu.tsx 12 钮——Compare 无对比功能不设）──

        private FrameworkElement BuildToolbar()
        {
            var bar = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Background = Brushes.Transparent,   // 参考图：条带背景=页面底（无独立色带）
                Width = ToolbarW,
            };
            bar.Children.Add(MakeToolButton("💾", "Save Plan", _owner.OnSavePlan));
            bar.Children.Add(MakeToolButton("</>", "Open XML", _owner.OnShowXml));
            bar.Children.Add(MakeToolButton("⎋", "Open Query", () => _owner.OnShowQuery(_sg.QueryText)));
            bar.Children.Add(MakeDivider());
            bar.Children.Add(MakeToolButton("＋", "Zoom In", ZoomIn));
            bar.Children.Add(MakeToolButton("－", "Zoom Out", ZoomOut));
            bar.Children.Add(MakeToolButton("⛶", "Zoom to Fit", ZoomToFit));
            _zoomCustomBtn = MakeToolButton("％", "Custom Zoom", () => TogglePanel(ref _zoomPanel, BuildZoomPanel));
            bar.Children.Add(_zoomCustomBtn);
            bar.Children.Add(MakeDivider());
            _findBtn = MakeToolButton("🔎", "Find Node", () => TogglePanel(ref _findPanel, BuildFindPanel));
            bar.Children.Add(_findBtn);
            _propsBtn = MakeToolButton("☰", "Properties", ToggleProps);
            bar.Children.Add(_propsBtn);
            _highlightBtn = MakeToolButton("⚡", "Highlight Expensive Operation", () => TogglePanel(ref _highlightPanel, BuildHighlightPanel));
            bar.Children.Add(_highlightBtn);
            _tooltipBtn = MakeToolButton("💬", "Toggle Tooltips", () =>
            {
                _tooltipsEnabled = !_tooltipsEnabled;
                if (!_tooltipsEnabled) CloseTooltip();
                RefreshToggleLooks();
            });
            bar.Children.Add(_tooltipBtn);
            RefreshToggleLooks();
            // 「默认作为高度，不出现滚动条」：条自然高 362（11×32+2 分隔；Compare 无对比功能不设），
            // 可用高更矮时整条等比缩（LayoutTransform——命中区随缩放有效），绝不出现滚动条/裁底；
            // 够高时保持 32×32 原尺寸。可用高=整条灰色竖带高度（mssql iconStack height:100%，
            // 纵跨头部+图区；padding 上下各 2px 同 mssql）——语句视图 MinHeight 已按自然高兜底，
            // 正常布局下缩放系数恒为 1
            const double naturalH = ToolbarNaturalH;
            _toolbarBar = bar;
            var scale = new ScaleTransform(1, 1);
            _toolbarScale = scale;
            var inner = new Border
            {
                Child = bar, LayoutTransform = scale, Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 2),
            };
            var band = new Border
            {
                Child = inner,
                Background = WpfToken.SubWindowBg,   // mssql iconStack backgroundColor=colorNeutralBackground2
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            Action sync = () =>
            {
                double avail = band.ActualHeight - ToolbarPadH;
                double s = band.ActualHeight > 0 ? Math.Min(1, avail / naturalH) : 1;
                scale.ScaleX = scale.ScaleY = Math.Max(0.4, s);
            };
            band.SizeChanged += (s2, e2) => sync();
            sync();
            return band;
        }

        private void RefreshToggleLooks()
        {
            SetToggled(_findBtn, _findPanel != null && _findPanel.Visibility == Visibility.Visible);
            SetToggled(_propsBtn, _propsPane.Visibility == Visibility.Visible);
            SetToggled(_highlightBtn, _highlightPanel != null && _highlightPanel.Visibility == Visibility.Visible);
            SetToggled(_tooltipBtn, _tooltipsEnabled);
            SetToggled(_zoomCustomBtn, _zoomPanel != null && _zoomPanel.Visibility == Visibility.Visible);
        }

        private static void SetToggled(Border b, bool on)
        {
            if (b == null) return;
            b.Background = on ? WpfToken.ToggleOnBg : Brushes.Transparent;
        }

        private Border MakeToolButton(string glyph, string tip, Action onClick)
        {
            var b = new Border
            {
                Width = 32, Height = 32, Margin = new Thickness(0, 0, 0, 0),
                Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip,
                Child = new TextBlock
                {
                    Text = glyph, FontSize = 14, Foreground = WpfToken.TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            b.MouseLeftButtonUp += (s, e) => onClick();
            b.MouseEnter += (s, e) => { if (b.Background == Brushes.Transparent) b.Background = WpfToken.HoverBg; };
            b.MouseLeave += (s, e) => { if (ReferenceEquals(b.Background, WpfToken.HoverBg)) b.Background = Brushes.Transparent; };
            return b;
        }

        private FrameworkElement MakeDivider()
        {
            return new Border { Height = 1, Margin = new Thickness(3, 2, 3, 2), Background = WpfToken.Divider };
        }

        /// <summary>头部查询行尾的 20×20 无边框图标钮（mssql header queryAction 同款）。</summary>
        private Border MakeQueryActionButton(string glyph, string tip)
        {
            var b = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(4),
                Margin = new Thickness(2, 0, 0, 0), Background = Brushes.Transparent,
                Cursor = Cursors.Hand, ToolTip = tip,
                Child = new TextBlock
                {
                    Text = glyph, FontSize = 12, Foreground = WpfToken.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            b.MouseEnter += (s, e) => b.Background = WpfToken.HoverBg;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            return b;
        }

        private Border MakeHeaderButton(string glyph, string tip)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(2, 0, 0, 0), Background = Brushes.Transparent,
                BorderThickness = new Thickness(1), BorderBrush = WpfToken.CardBorder,
                Cursor = Cursors.Hand, ToolTip = tip,
                Child = new TextBlock { Text = glyph, FontSize = 11, Foreground = WpfToken.TextSecondary },
            };
            b.MouseEnter += (s, e) => b.Background = WpfToken.HoverBg;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            return b;
        }

        // ── 浮层（zoom 输入 / 查找节点 / 高亮最贵）──

        private void AttachFloatingPanels()
        {
            _zoomPanel = BuildZoomPanel(); _zoomPanel.Visibility = Visibility.Collapsed;
            _findPanel = BuildFindPanel(); _findPanel.Visibility = Visibility.Collapsed;
            _highlightPanel = BuildHighlightPanel(); _highlightPanel.Visibility = Visibility.Collapsed;
            foreach (var p in new[] { _zoomPanel, _findPanel, _highlightPanel })
            {
                Grid.SetRow(p, 1);
                p.HorizontalAlignment = HorizontalAlignment.Right;
                p.VerticalAlignment = VerticalAlignment.Top;
                p.Margin = new Thickness(0, 4, ToolbarW + 4, 0);
                Children.Add(p);
            }
        }

        private void TogglePanel(ref FrameworkElement panel, Func<FrameworkElement> build)
        {
            if (panel == null) { panel = build(); }
            bool show = panel.Visibility != Visibility.Visible;
            foreach (var p in new[] { _zoomPanel, _findPanel, _highlightPanel })
                if (p != null) p.Visibility = Visibility.Collapsed;
            panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            RefreshToggleLooks();
        }

        private FrameworkElement BuildZoomPanel()
        {
            var box = new TextBox { Width = 60, FontSize = 12, Padding = new Thickness(3, 1, 3, 1) };
            box.Text = ((int)Math.Floor(_zoom * 100)).ToString(CultureInfo.InvariantCulture);
            var dock = new DockPanel();
            var host = new Border { Background = WpfToken.CardBg, BorderBrush = WpfToken.CardBorder, BorderThickness = new Thickness(1), Padding = new Thickness(3), Child = dock };
            DockPanel.SetDock(box, Dock.Left);
            var suffix = new TextBlock { Text = "%", FontSize = 12, Foreground = WpfToken.TextSecondary, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(suffix, Dock.Left);
            var ok = MakeHeaderButton("✓", "Apply");
            ok.MouseLeftButtonUp += (s, e) =>
            {
                double v;
                if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                    SetZoomLevel(Math.Min(200, Math.Max(1, v)) / 100.0);
                panel_Close(ref _zoomPanel);
            };
            var close = MakeHeaderButton("✕", "Close");
            close.MouseLeftButtonUp += (s, e) => panel_Close(ref _zoomPanel);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            btns.Children.Add(ok); btns.Children.Add(close);
            dock.Children.Add(btns); dock.Children.Add(suffix); dock.Children.Add(box);
            box.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    double v;
                    if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                        SetZoomLevel(Math.Min(200, Math.Max(1, v)) / 100.0);
                    panel_Close(ref _zoomPanel);
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape) { panel_Close(ref _zoomPanel); e.Handled = true; }
            };
            return host;
        }

        private void panel_Close(ref FrameworkElement panel)
        {
            if (panel != null) panel.Visibility = Visibility.Collapsed;
            RefreshToggleLooks();
        }

        /// <summary>查找节点（findNodes.tsx：属性下拉+比较符+值+计数+前后跳转；字符串比较语义）。</summary>
        private FrameworkElement BuildFindPanel()
        {
            var dock = new DockPanel();
            var host = new Border { Background = WpfToken.CardBg, BorderBrush = WpfToken.CardBorder, BorderThickness = new Thickness(1), Padding = new Thickness(3), MaxWidth = 560, Child = dock };
            var prop = new ComboBox { Width = 200, FontSize = 11.5, IsEditable = true };
            foreach (var name in GetUniqueElementProperties()) prop.Items.Add(name);
            if (prop.Items.Count > 0) prop.SelectedIndex = 0;
            var cmp = new ComboBox { Width = 88, FontSize = 11.5 };
            foreach (var c in new[] { "Equals", "Contains", ">", "<", ">=", "<=", "<>" }) cmp.Items.Add(c);
            cmp.SelectedIndex = 0;
            var value = new TextBox { Width = 120, FontSize = 11.5, Padding = new Thickness(3, 1, 3, 1) };
            var count = new TextBlock { FontSize = 11, Foreground = WpfToken.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
            List<SqlPlanGraphNode> results = null; int idx = -1;
            Action<string> reset = _ => { results = null; idx = -1; count.Text = ""; };
            value.TextChanged += (s, e) => reset(null);
            prop.SelectionChanged += (s, e) => reset(null);
            cmp.SelectionChanged += (s, e) => reset(null);
            Action<int> go = dir =>
            {
                if (results == null)
                {
                    results = SearchNodes(
                        (prop.SelectedItem ?? prop.Text ?? "").ToString(),
                        (cmp.SelectedItem ?? "").ToString(),
                        value.Text ?? "");
                    idx = dir < 0 && results.Count > 0 ? results.Count - 1 : 0;
                    count.Text = results.Count > 0 ? (idx + 1) + " of " + results.Count : "No results";
                    if (results.Count == 0) return;
                }
                else if (results.Count > 0)
                {
                    idx = (idx + dir + results.Count) % results.Count;
                    count.Text = (idx + 1) + " of " + results.Count;
                }
                if (results.Count > 0) SelectNode(results[idx].Id, bringToCenter: true, expandAncestors: true);
            };
            value.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { go(e.KeyboardDevice.Modifiers == ModifierKeys.Shift ? -1 : 1); e.Handled = true; }
                else if (e.Key == Key.Escape) { panel_Close(ref _findPanel); e.Handled = true; }
            };
            var prev = MakeHeaderButton("↑", "Previous"); prev.MouseLeftButtonUp += (s, e) => go(-1);
            var next = MakeHeaderButton("↓", "Next"); next.MouseLeftButtonUp += (s, e) => go(1);
            var close = MakeHeaderButton("✕", "Close"); close.MouseLeftButtonUp += (s, e) => panel_Close(ref _findPanel);
            DockPanel.SetDock(prev, Dock.Right); DockPanel.SetDock(next, Dock.Right); DockPanel.SetDock(close, Dock.Right);
            dock.Children.Add(prev); dock.Children.Add(next); dock.Children.Add(close);
            dock.Children.Add(count);
            var inputs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            inputs.Children.Add(prop); inputs.Children.Add(cmp); inputs.Children.Add(value);
            dock.Children.Add(inputs);
            return host;
        }

        /// <summary>高亮最贵算子（highlightExpensiveOperations.tsx：7 指标+Apply+Close；红圈+居中）。</summary>
        private FrameworkElement BuildHighlightPanel()
        {
            var dock = new DockPanel();
            var host = new Border { Background = WpfToken.CardBg, BorderBrush = WpfToken.CardBorder, BorderThickness = new Thickness(1), Padding = new Thickness(3), Child = dock };
            var label = new TextBlock { Text = "Metric", FontSize = 11.5, Foreground = WpfToken.TextPrimary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            var metric = new ComboBox { Width = 220, FontSize = 11.5, IsEditable = true };
            foreach (var m in new[]
            {
                "Actual Elapsed Time", "Actual Elapsed CPU Time", "Cost", "Subtree Cost",
                "Actual Number of Rows For All Executions", "Number of Rows Read", "Off",
            }) metric.Items.Add(m);
            var ok = MakeHeaderButton("✓", "Apply");
            ok.MouseLeftButtonUp += (s, e) => ApplyHighlight((metric.SelectedItem ?? metric.Text ?? "").ToString());
            var close = MakeHeaderButton("✕", "Close");
            close.MouseLeftButtonUp += (s, e) => { _highlightId = -1; RenderGraph(); panel_Close(ref _highlightPanel); };
            DockPanel.SetDock(ok, Dock.Right); DockPanel.SetDock(close, Dock.Right);
            dock.Children.Add(ok); dock.Children.Add(close);
            var inputs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            inputs.Children.Add(label); inputs.Children.Add(metric);
            dock.Children.Add(inputs);
            metric.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { ApplyHighlight((metric.SelectedItem ?? metric.Text ?? "").ToString()); e.Handled = true; }
                else if (e.Key == Key.Escape) { _highlightId = -1; RenderGraph(); panel_Close(ref _highlightPanel); e.Handled = true; }
            };
            return host;
        }

        private void ApplyHighlight(string metricName)
        {
            _highlightId = -1;
            double best = double.NegativeInfinity;
            SqlPlanGraphNode bestNode = null;
            foreach (var id in _sg.NodeIds)
            {
                var v = MetricValue(_byId[id], metricName);
                if (v.HasValue && v.Value >= 0 && v.Value > best) { best = v.Value; bestNode = _byId[id]; }
            }
            if (bestNode != null)
            {
                _highlightId = bestNode.Id;
                ExpandAncestors(bestNode.Id);
                CenterAt(bestNode);
            }
            RenderGraph();
        }

        /// <summary>最贵指标取值（getExpensiveMetricValue：Actual→缺省回退 Est 系）。</summary>
        private static double? MetricValue(SqlPlanGraphNode n, string metric)
        {
            switch (metric)
            {
                case "Actual Elapsed Time": return n.HasActual ? (double?)n.ElapsedMs : null;
                case "Actual Elapsed CPU Time": return n.HasActual ? (double?)n.ElapsedCpuMs : null;
                case "Cost": return n.Cost;
                case "Subtree Cost": return n.SubtreeCost;
                case "Actual Number of Rows For All Executions":
                    return n.ActualRows ?? (n.HasActual || n.EstimateRowsAllExecs > 0 ? (double?)n.EstimateRowsAllExecs : null);
                case "Number of Rows Read":
                    return n.ActualRowsRead ?? n.EstimatedRowsRead;
                default: return null;
            }
        }

        internal List<string> GetUniqueElementProperties()
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var id in _sg.NodeIds)
                foreach (var p in _byId[id].Properties)
                    names.Add(p.Name);
            return names.ToList();
        }

        /// <summary>按属性查找（searchNodes：Name 全等 + 值字符串比较——含 &gt;/&lt; 亦为字符串序）。</summary>
        internal List<SqlPlanGraphNode> SearchNodes(string propertyName, string comparison, string value)
        {
            var list = new List<SqlPlanGraphNode>();
            foreach (var id in _sg.NodeIds)
            {
                var prop = _byId[id].Properties.FirstOrDefault(p => p.Name == propertyName && p.Children.Count == 0);
                if (prop == null) continue;
                bool hit;
                int c = string.CompareOrdinal(prop.Value ?? "", value ?? "");
                switch (comparison)
                {
                    case "Equals": hit = c == 0; break;
                    case "Contains": hit = (prop.Value ?? "").IndexOf(value ?? "", StringComparison.Ordinal) >= 0; break;
                    case ">": hit = c > 0; break;
                    case "<": hit = c < 0; break;
                    case ">=": hit = c >= 0; break;
                    case "<=": hit = c <= 0; break;
                    case "<>": hit = c != 0; break;
                    default: hit = false; break;
                }
                if (hit) list.Add(_byId[id]);
            }
            return list;
        }

        // ── 属性面板开关 ──

        private void ToggleProps()
        {
            bool show = _propsPane.Visibility != Visibility.Visible;
            _propsPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _propsSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _propsCol.MinWidth = show ? PropsMinW : 0;
            // 关=列宽 0（图区占满，mssql calc(100% - 35px)）；开=恢复上次宽度（记分割条拖动值）
            if (show) _propsCol.Width = _propsOpenWidth;
            else { _propsOpenWidth = _propsCol.Width; _propsCol.Width = new GridLength(0, GridUnitType.Pixel); }
            if (show) SelectStatementPropsTarget();
            RefreshToggleLooks();
        }

        private GridLength _propsOpenWidth = new GridLength(PropsDefaultW, GridUnitType.Pixel);

        private void SelectStatementPropsTarget()
        {
            _propsPane.ShowProps(_byId[_selectedId >= 0 ? _selectedId : _sg.RootNodeId]);
        }

        // ── 图渲染 ──

        private void RenderGraph()
        {
            _canvas.Children.Clear();
            _nodeElems.Clear();
            _hidden.Clear();
            foreach (var c in _collapsed)
                HideDescendants(c);
            // 画布尺寸=本语句自己的整棵树（折叠不缩画布，视口照旧平移）。旧版取 model.Width/Height
            // （全批最高），同批里只要有一条深计划，浅语句的图区也被撑到同高、下方留出一大块空白
            // （2026-11-09 用户「红框这么大的空间是否浪费」实录）
            double fullLeft = double.PositiveInfinity, fullTop = double.PositiveInfinity;
            double fullRight = double.NegativeInfinity, fullBottom = double.NegativeInfinity;
            foreach (var id in _sg.NodeIds)
            {
                var n = _byId[id];
                double nodeLeft = n.X + (NodeW - Math.Max(NodeW, n.SelectionW)) / 2;
                fullLeft = Math.Min(fullLeft, nodeLeft);
                fullRight = Math.Max(fullRight, nodeLeft + Math.Max(NodeW, n.SelectionW));
                fullTop = Math.Min(fullTop, n.Y);
                fullBottom = Math.Max(fullBottom, n.Y + n.SelectionH);
            }
            if (double.IsInfinity(fullLeft)) { fullLeft = fullTop = 0; fullRight = fullBottom = 0; }
            _canvas.Width = Math.Max(fullRight - fullLeft + 2 * GraphPadding, 10);
            _canvas.Height = Math.Max(fullBottom - fullTop + 2 * GraphPadding, 10);
            // 图区布局高按缩放后的树高算（2026-11-09 用户 Query 6「这样对吗」实录）：旧版按未缩放的
            // 画布高预留，宽计划被自适应缩到 <1 后多出来的高度全堆在树下方（405 高视图里空 ~130px）
            _contentNaturalH = _canvas.Height;
            UpdateExtentHeight();
            double left = double.PositiveInfinity, top = double.PositiveInfinity, right = double.NegativeInfinity, bottom = double.NegativeInfinity;
            foreach (var id in _sg.NodeIds)
            {
                var n = _byId[id];
                if (_hidden.Contains(id)) continue;
                double nodeLeft = n.X + (NodeW - Math.Max(NodeW, n.SelectionW)) / 2;
                left = Math.Min(left, nodeLeft);
                right = Math.Max(right, nodeLeft + Math.Max(NodeW, n.SelectionW));
                top = Math.Min(top, n.Y);
                bottom = Math.Max(bottom, n.Y + n.SelectionH);
            }
            if (double.IsInfinity(left)) { left = top = 0; right = bottom = 0; }
            _bounds = new Rect(left - GraphPadding, top - GraphPadding, (right - left) + 2 * GraphPadding, (bottom - top) + 2 * GraphPadding);
            _planW = _bounds.Width; _planH = _bounds.Height;
            // 边（先画在下层）
            foreach (var e in _model.Edges)
            {
                if (!_sg.NodeIds.Contains(e.ParentId) || !_sg.NodeIds.Contains(e.ChildId)) continue;
                if (_hidden.Contains(e.ChildId)) continue;   // 隐藏=子被折叠
                BuildEdge(e);
            }
            foreach (var id in _sg.NodeIds)
            {
                if (_hidden.Contains(id)) continue;
                var node = BuildNode(_byId[id]);
                Canvas.SetLeft(node, _byId[id].X);
                Canvas.SetTop(node, _byId[id].Y);
                _canvas.Children.Add(node);
                _nodeElems[id] = node;
            }
            ApplyViewport();
        }

        private void HideDescendants(int nodeId)
        {
            foreach (var kid in _byId[nodeId].ChildIds)
            {
                _hidden.Add(kid);
                HideDescendants(kid);
            }
        }

        // mssql 折叠钮图标原路径（dist/views/collapse_light-D5H5T65E.svg / expand_light-7B73YNON.svg，
        // viewBox 0 0 2048 2048）：方框内减号/加号，12×12。旧版用「－/＋」文字——字形不居中、
        // 笔画粗细和方框都没有，跟参考图明显不同（2026-11-04 用户要求子树形状对齐 mssql）
        private const string CollapseIconPath =
            "M504 1792q-75 0-143-30t-120-82-82-120-31-144V504q0-75 30-143t82-120 120-82 144-31h912q75 0 143 30t120 82 82 120 31 144v912q0 75-30 143t-82 120-120 82-144 31H504zm909-128q50 0 95-20t80-55 55-80 21-96V507q0-50-20-95t-55-80-80-55-96-21H507q-50 0-95 20t-80 55-55 80-21 96v906q0 50 20 95t55 80 80 55 96 21h906zm-837-640q-26 0-45-19t-19-45q0-26 19-45t45-19h768q26 0 45 19t19 45q0 26-19 45t-45 19H576z";
        private const string ExpandIconPath =
            "M504 1792q-75 0-143-30t-120-82-82-120-31-144V504q0-75 30-143t82-120 120-82 144-31h912q75 0 143 30t120 82 82 120 31 144v912q0 75-30 143t-82 120-120 82-144 31H504zm909-128q50 0 95-20t80-55 55-80 21-96V507q0-50-20-95t-55-80-80-55-96-21H507q-50 0-95 20t-80 55-55 80-21 96v906q0 50 20 95t55 80 80 55 96 21h906zm-517-640H576q-26 0-45-19t-19-45q0-26 19-45t45-19h320V576q0-26 19-45t45-19q26 0 45 19t19 45v320h320q26 0 45 19t19 45q0 26-19 45t-45 19h-320v320q0 26-19 45t-45 19q-26 0-45-19t-19-45v-320z";

        private static Geometry _collapseIconGeometry, _expandIconGeometry;
        private static Geometry CollapseIconGeometry
        {
            get { return _collapseIconGeometry ?? (_collapseIconGeometry = Geometry.Parse(CollapseIconPath)); }
        }
        private static Geometry ExpandIconGeometry
        {
            get { return _expandIconGeometry ?? (_expandIconGeometry = Geometry.Parse(ExpandIconPath)); }
        }

        /// <summary>节点（reactFlowExecutionPlan.css 定位原文）：80×80 透明盒；图标 30×30@(25,17)；
        /// cost 顶部居中 max76；label top49 行高14；折叠钮 14×14 右上；徽章 12×12 图标右下。</summary>
        private Border BuildNode(SqlPlanGraphNode n)
        {
            var body = new Canvas { Width = NodeW, Height = NodeH };

            // 图标容器（hover 圆角 4 灰底——只亮图标，不亮整盒）
            var iconHost = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent };
            var icon = new SqlPlanIconElement { Icon = n.Icon, IconKey = n.Type };
            iconHost.Child = icon;
            Canvas.SetLeft(iconHost, 25);
            Canvas.SetTop(iconHost, 17);
            body.Children.Add(iconHost);

            // cost 串（顶部居中；mssql 节点字体=编辑器等宽 10px）
            var cost = new TextBlock
            {
                Text = n.CostDisplayString,
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = WpfToken.TextPrimary,
                MaxWidth = 76, TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Padding = new Thickness(8, 1, 8, 0),
            };
            Canvas.SetLeft(cost, 0);
            Canvas.SetTop(cost, 0);
            cost.Width = NodeW;
            body.Children.Add(cost);

            // label 行（top=49，行高 14，居中，单行省略，宽上限 200；mssql 编辑器等宽 10px）
            for (int i = 0; i < n.NameLines.Count; i++)
            {
                var line = new TextBlock
                {
                    Text = n.NameLines[i],
                    FontFamily = MonoFont,
                    FontSize = 10,
                    Foreground = WpfToken.TextPrimary,
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Width = Math.Min(MaxLabelWidth, Math.Max(NodeW, Math.Ceiling(MeasureMono(n.NameLines[i])) + 2)),
                };
                Canvas.SetLeft(line, (NodeW - line.Width) / 2);
                Canvas.SetTop(line, LabelTop + i * LabelLineHeight);
                body.Children.Add(line);
            }

            // 徽章（图标容器右下，多枚向左排开保证可见）
            var badgeGlyphs = n.Badges.Select(b => new
            {
                Glyph = b.Type == SqlPlanBadgeType.Warning ? "⚠"
                    : b.Type == SqlPlanBadgeType.CriticalWarning ? "❗" : "⇉",
                Color = b.Type == SqlPlanBadgeType.Warning ? BadgeWarnColor
                    : b.Type == SqlPlanBadgeType.CriticalWarning ? BadgeCritColor : BadgeParColor,
                b.Tooltip,
            }).ToList();
            for (int i = 0; i < badgeGlyphs.Count; i++)
            {
                var b = badgeGlyphs[i];
                var badge = new TextBlock
                {
                    Text = b.Glyph, FontSize = 11, Foreground = b.Color, ToolTip = b.Tooltip,
                    Width = 12, Height = 12, TextAlignment = TextAlignment.Center,
                };
                Canvas.SetLeft(badge, 48 - i * 13);
                Canvas.SetTop(badge, 35);
                body.Children.Add(badge);
            }

            // 折叠钮（14×14 右上；折叠态=方框加号（展开），展开态=方框减号（折叠）；12×12 图标）
            if (n.HasChildren)
            {
                var collapsed = _collapsed.Contains(n.Id);
                var btn = new Border
                {
                    Width = 14, Height = 14, Background = Brushes.Transparent, Cursor = Cursors.Hand,
                    ToolTip = (collapsed ? "Expand " : "Collapse ") + n.Label,
                    Child = new WpfPath
                    {
                        Data = collapsed ? ExpandIconGeometry : CollapseIconGeometry,
                        Width = 12, Height = 12,
                        Stretch = Stretch.Uniform,
                        Fill = WpfToken.TextSecondary,
                        IsHitTestVisible = false,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                btn.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (_collapsed.Contains(n.Id)) _collapsed.Remove(n.Id); else _collapsed.Add(n.Id);
                    CloseTooltip();
                    RenderGraph();
                };
                Canvas.SetLeft(btn, NodeW - 14);
                Canvas.SetTop(btn, 0);
                body.Children.Add(btn);
            }

            var border = new Border
            {
                Width = NodeW, Height = NodeH,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Tag = n,
                Child = body,
                Focusable = true,
            };
            iconHost.MouseEnter += (s, e) => iconHost.Background = WpfToken.HoverBg;
            iconHost.MouseLeave += (s, e) => iconHost.Background = Brushes.Transparent;
            border.MouseLeftButtonUp += (s, e) => ActivateNode(n, border);
            border.PreviewKeyDown += (s, e) => NavigateNode(n, e);
            // 引用到会话（2026-11-04）：右键节点弹引用菜单——ContextMenuService 自动开；
            // 命中节点先于 canvas 菜单（路由自命中元素向上找第一个非 null ContextMenu）。
            border.ContextMenu = _owner.BuildNodeQuoteMenu(n, _sg);
            return border;
        }

        /// <summary>探针：节点右键引用菜单（GuiTestQuoteNodeMenuItems 用）。</summary>
        internal ContextMenu GuiTestNodeContextMenu(SqlPlanGraphNode n)
        {
            Border b;
            return _nodeElems.TryGetValue(n.Id, out b) ? b.ContextMenu : null;
        }

        /// <summary>探针：空白右键引用菜单（GuiTestQuoteBlankMenuItems 用）。</summary>
        internal ContextMenu GuiTestBlankContextMenu() { return _host.ContextMenu; }

        /// <summary>选中/高亮圈（selection-outline：宽=SelectionW 高=SelectionH，绕节点盒居中；
        /// 选中=accent 1px+外圈 1px（≈focusBorder+shadow）；最贵=红 1px+外圈 2px（errorBorder+shadow 2px））。</summary>
        private void DrawOutlines()
        {
            foreach (var r in _rings) _canvas.Children.Remove(r);
            _rings.Clear();
            foreach (var kv in _nodeElems)
            {
                var n = _byId[kv.Key];
                bool sel = kv.Key == _selectedId;
                bool hl = kv.Key == _highlightId;
                if (!sel && !hl) continue;
                var ringColor = hl ? WpfToken.DangerRed : WpfToken.AccentBrush;
                double outer = hl ? 2 : 1;
                var outerBorder = new Border
                {
                    Width = n.SelectionW + 2 * outer, Height = n.SelectionH + 2 * outer,
                    BorderBrush = ringColor, BorderThickness = new Thickness(1),
                    Opacity = 0.45,
                    IsHitTestVisible = false,
                };
                var innerBorder = new Border
                {
                    Width = n.SelectionW, Height = n.SelectionH,
                    BorderBrush = ringColor, BorderThickness = new Thickness(1),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(outerBorder, n.X + NodeW / 2 - n.SelectionW / 2 - outer);
                Canvas.SetTop(outerBorder, n.Y - 1 - outer);
                Canvas.SetLeft(innerBorder, n.X + NodeW / 2 - n.SelectionW / 2);
                Canvas.SetTop(innerBorder, n.Y - 1);
                _canvas.Children.Add(outerBorder);
                _canvas.Children.Add(innerBorder);
                _rings.Add(outerBorder);
                _rings.Add(innerBorder);
            }
        }

        /// <summary>边（reactFlowExecutionPlan.tsx）：smooth-step r8 从父右把手(57,32)到子左把手(23,32)；
        /// 箭头画在父端指向父（数据右→左流入消费方）；线宽=Weight；行数胶囊右对齐贴子端 6px。</summary>
        private void BuildEdge(SqlPlanGraphEdge e)
        {
            var p = _byId[e.ParentId];
            var c = _byId[e.ChildId];
            double sx = p.X + 57, sy = p.Y + 32;     // 父右把手
            double tx = c.X + 23, ty = c.Y + 32;     // 子左把手
            // 箭头（父端，尖在 sx 指左）
            var arrow = new Polygon
            {
                Fill = WpfToken.EdgeBrush,
                Points = new PointCollection
                {
                    new Point(sx, sy),
                    new Point(sx + ArrowLen, sy - ArrowHalfHeight),
                    new Point(sx + ArrowLen, sy + ArrowHalfHeight),
                },
            };
            _canvas.Children.Add(arrow);
            // 折线（箭头底 −1 起）
            var path = new WpfPath
            {
                Data = SmoothStepPath(sx + ArrowLen - 1, sy, tx, ty, EdgeCornerRadius),
                Stroke = WpfToken.EdgeBrush,
                StrokeThickness = e.Weight,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            };
            _canvas.Children.Add(path);
            // 命中层（20px 透明——hover 提亮/点击开边 tooltip）
            var hit = new WpfPath
            {
                Data = SmoothStepPath(sx, sy, tx, ty, EdgeCornerRadius),
                Stroke = Brushes.Transparent, StrokeThickness = 20,
                Cursor = Cursors.Hand,
                Tag = e,
            };
            _canvas.Children.Add(hit);
            hit.MouseEnter += (s2, e2) => { path.Stroke = WpfToken.TextPrimary; arrow.Fill = WpfToken.TextPrimary; };
            hit.MouseLeave += (s2, e2) => { path.Stroke = WpfToken.EdgeBrush; arrow.Fill = WpfToken.EdgeBrush; };
            hit.MouseLeftButtonUp += (s2, e2) => ShowEdgeTooltip(e, e2.GetPosition(_host));
            // 行数标签（有值才显示；右对齐贴子端，胶囊样式，tooltip=精确值）
            double rc;
            if (double.TryParse(c.RowCountDisplayString, NumberStyles.Float, CultureInfo.InvariantCulture, out rc))
            {
                var text = FormatRowCount(rc);
                var lbl = new Border
                {
                    Background = WpfToken.CardBg,
                    BorderBrush = WpfToken.CardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(5, 0, 5, 0),
                    MinWidth = 36,
                    Child = new TextBlock
                    {
                        Text = text, FontFamily = MonoFont, FontSize = 10,
                        Foreground = WpfToken.TextPrimary, TextAlignment = TextAlignment.Center,
                    },
                    ToolTip = FormatRowsExact(rc),
                    Cursor = Cursors.Hand,
                };
                lbl.Loaded += (s2, e2) =>
                {
                    double w = lbl.ActualWidth, h = lbl.ActualHeight;
                    Canvas.SetLeft(lbl, tx - RowCountLabelGap - w);
                    Canvas.SetTop(lbl, ty - h / 2);
                };
                lbl.SizeChanged += (s2, e2) =>
                {
                    Canvas.SetLeft(lbl, tx - RowCountLabelGap - lbl.ActualWidth);
                    Canvas.SetTop(lbl, ty - lbl.ActualHeight / 2);
                };
                _canvas.Children.Add(lbl);
            }
        }

        internal static PathGeometry SmoothStepPath(double sx, double sy, double tx, double ty, double radius)
        {
            var fig = new PathFigure { StartPoint = new Point(sx, sy) };
            double dx = tx - sx, dy = ty - sy;
            if (Math.Abs(dy) < 0.5 || Math.Abs(dx) < 2 * radius)
            {
                fig.Segments.Add(new LineSegment(new Point(tx, ty), true));
            }
            else
            {
                double midX = sx + dx / 2;
                double sign = Math.Sign(dy);
                double r = Math.Min(radius, Math.Min(Math.Abs(dy) / 2, Math.Min(Math.Abs(midX - sx), Math.Abs(tx - midX)) - 1));
                if (r < 0) r = 0;
                fig.Segments.Add(new LineSegment(new Point(midX - r, sy), true));
                fig.Segments.Add(new QuadraticBezierSegment(new Point(midX, sy), new Point(midX, sy + sign * r), true));
                fig.Segments.Add(new LineSegment(new Point(midX, ty - sign * r), true));
                fig.Segments.Add(new QuadraticBezierSegment(new Point(midX, ty), new Point(midX + r, ty), true));
                fig.Segments.Add(new LineSegment(new Point(tx, ty), true));
            }
            var geo = new PathGeometry(new[] { fig });
            geo.Freeze();
            return geo;
        }

        // ── 选中/键盘导航/tooltip ──

        private void ActivateNode(SqlPlanGraphNode n, Border elem)
        {
            // mssql activate(id, bounds(event))：点击瞬间先取节点 bounds，selectNode 才触发重渲染——
            // 锚点必须在 RenderGraph 把 elem 摘下视觉树之前算好
            Point anchor = NodeAnchor(elem);
            SelectNode(n.Id, bringToCenter: false, expandAncestors: false);
            if (_tooltipsEnabled) ShowNodeTooltip(n, anchor);
        }

        /// <summary>节点 tooltip 锚点：节点盒右下角 +8（mssql bounds.right+8 / bounds.bottom+8）。</summary>
        private Point NodeAnchor(Border elem)
        {
            var tl = elem.TranslatePoint(new Point(0, 0), _host);
            return new Point(tl.X + NodeW * _zoom + 8, tl.Y + elem.ActualHeight * _zoom + 8);
        }

        internal void SelectNode(int id, bool bringToCenter, bool expandAncestors)
        {
            if (expandAncestors) ExpandAncestors(id);
            _selectedId = id;
            RenderGraph();
            Border elem;
            if (_nodeElems.TryGetValue(id, out elem)) elem.Focus();
            if (bringToCenter)
            {
                var n = _byId[id];
                CenterAt(n);
            }
            if (_propsPane != null && _propsPane.Visibility == Visibility.Visible)
                _propsPane.ShowProps(_byId[id]);
        }

        private void ExpandAncestors(int id)
        {
            foreach (var anc in AncestorIds(id)) _collapsed.Remove(anc);
            if (_collapsed.Count > 0 || _hidden.Count > 0) RenderGraph();
        }

        private IEnumerable<int> AncestorIds(int id)
        {
            var cur = id;
            while (true)
            {
                int? parent = null;
                foreach (var e in _model.Edges)
                    if (e.ChildId == cur) { parent = e.ParentId; break; }
                if (parent == null) yield break;
                yield return parent.Value;
                cur = parent.Value;
            }
        }

        private void NavigateNode(SqlPlanGraphNode n, KeyEventArgs e)
        {
            int? target = null;
            switch (e.Key)
            {
                case Key.Right: if (!_collapsed.Contains(n.Id) && n.ChildIds.Count > 0) target = n.ChildIds[0]; break;
                case Key.Left:
                    foreach (var a in AncestorIds(n.Id)) { target = a; break; }
                    break;
                case Key.Up:
                case Key.Down:
                    int? parent = null;
                    foreach (var a in AncestorIds(n.Id)) { parent = a; break; }
                    var siblings = parent.HasValue ? _byId[parent.Value].ChildIds : new List<int> { _sg.RootNodeId };
                    int i = siblings.IndexOf(n.Id);
                    if (e.Key == Key.Up && i > 0) target = siblings[i - 1];
                    if (e.Key == Key.Down && i >= 0 && i < siblings.Count - 1) target = siblings[i + 1];
                    break;
                case Key.Enter: SelectNode(n.Id, false, false); if (_tooltipsEnabled) { Border el; if (_nodeElems.TryGetValue(n.Id, out el)) ShowNodeTooltip(n, NodeAnchor(el)); } e.Handled = true; return;
                case Key.Escape: CloseTooltip(); e.Handled = true; return;
                default: return;
            }
            e.Handled = true;
            CloseTooltip();
            if (target.HasValue) SelectNode(target.Value, bringToCenter: true, expandAncestors: true);
        }

        // ── tooltip（executionPlanTooltip.ts：标题截50/描述/指标网格(skipFirst)/footer 截100）──

        private void ShowNodeTooltip(SqlPlanGraphNode n, Point anchor)
        {
            // 同节点再点=关（mssql toggle）
            if (_tip.IsOpen && _tipNodeId == n.Id) { CloseTooltip(); return; }
            _tipNodeId = n.Id;
            _tipEdge = null;
            OpenTooltip(BuildTooltipContent(
                n.NameLines.ToList(),   // 截断在 BuildTooltipContent 内做，全文留给悬停提示
                n.Description,
                n.Properties, skipFirst: true, includeFooter: true), anchor);
        }

        private void ShowEdgeTooltip(SqlPlanGraphEdge e, Point mousePos)
        {
            if (!_tooltipsEnabled) return;
            // mssql onEdgeClick：同边再点=关，定位=鼠标位置+8（event.clientX+8 / clientY+8）
            if (_tip.IsOpen && ReferenceEquals(_tipEdge, e)) { CloseTooltip(); return; }
            _tipEdge = e;
            _tipNodeId = -1;
            OpenTooltip(BuildTooltipContent(
                new List<string> { "Execution plan details" },
                null,
                e.Properties, skipFirst: false, includeFooter: false),
                new Point(mousePos.X + 8, mousePos.Y + 8));
        }

        private static string Truncate(string v, int max)
        {
            if (string.IsNullOrEmpty(v) || v.Length <= max) return v;
            return v.Substring(0, max).TrimEnd() + "...";
        }

        /// <summary>被截断条目的悬停全文提示（2026-11-04 用户：省略号保留，鼠标置于其上再显示完整信息）。
        /// 二级浮层比主浮层压一档底色（2026-11-04 用户「二级 tooltips 的填充色要有一点区别」），
        /// 内容换行不限高（滚动条在悬停浮层里不可操作）。
        /// 2026-11-04 用户「二次 tooltips 中有 index——弹出定义更合理」：全文含索引名且能定位
        /// 索引对象时，正文下方内嵌「索引定义」块（三级 ToolTip 嵌套行为不稳，内嵌所见即所得）。</summary>
        private static ToolTip MakeFullTextTip(string text, bool mono, SqlPlanProp indexObj)
        {
            var tb = new TextBlock
            {
                Text = text, FontSize = 11.5, Foreground = WpfToken.TextPrimary,
                TextWrapping = TextWrapping.Wrap, MaxWidth = 540,
            };
            if (mono) tb.FontFamily = MonoFont;
            FrameworkElement content = tb;
            var raw = IndexRawValue(indexObj);
            if (raw != null && text.IndexOf(raw, StringComparison.Ordinal) >= 0)
            {
                var body = MakeNoteBlock("正在读取索引定义…");
                var sp = new StackPanel();
                sp.Children.Add(tb);
                sp.Children.Add(new Border { Height = 1, Background = WpfToken.Divider, Margin = new Thickness(0, 5, 0, 4) });
                sp.Children.Add(new TextBlock { Text = "索引定义", FontSize = 10.5, Foreground = WpfToken.TextTertiary, Margin = new Thickness(0, 0, 0, 2) });
                sp.Children.Add(body);
                TryBeginIndexDefinition(indexObj, (definition, note) => FillDefinitionBody(body, definition, note));
                content = sp;
            }
            var tip = new ToolTip
            {
                Content = content, Background = WpfToken.TooltipSecondaryBg, BorderBrush = WpfToken.CardBorder,
                BorderThickness = new Thickness(1), Padding = new Thickness(6, 3, 6, 3),
            };
            ToolTipService.SetShowDuration(tip, 60000);
            return tip;
        }

        private sealed class FullTextTag
        {
            public string Full;
            public bool Mono;
            public bool SourceTruncated;
            public SqlPlanProp IndexObj;
        }

        /// <summary>索引定义悬停提示（2026-11-04 用户需求：tooltip 里的 Index 悬停看定义）。
        /// 二级浮层压一档底色；text=加载占位，定义到位后整块换成等宽脚本。</summary>
        private static ToolTip MakeIndexDefinitionTip(string text)
        {
            var tip = new ToolTip
            {
                Content = MakeNoteBlock(text), Background = WpfToken.TooltipSecondaryBg,
                BorderBrush = WpfToken.CardBorder, BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 3, 6, 3),
            };
            ToolTipService.SetShowDuration(tip, 60000);
            return tip;
        }

        /// <summary>说明文字块（加载占位/未连接/失败原因——灰字非等宽）。</summary>
        private static TextBlock MakeNoteBlock(string note)
        {
            return new TextBlock
            {
                Text = note, FontSize = 11.5, Foreground = WpfToken.TextSecondary,
                TextWrapping = TextWrapping.Wrap, MaxWidth = 540,
            };
        }

        /// <summary>定义脚本块（等宽 + TSqlColorizer 语法上色 + 多行排版，与头部查询行同款观感；
        /// 2026-11-04 用户「弹出的 index 定义格式化一下更好看」）。</summary>
        private static TextBlock MakeScriptBlock(string script)
        {
            var tb = new TextBlock
            {
                FontSize = 11, FontFamily = MonoFont, Foreground = WpfToken.TextPrimary,
                TextWrapping = TextWrapping.Wrap, MaxWidth = 540,
            };
            FillScript(tb, script);
            return tb;
        }

        /// <summary>脚本按行分词上色填入（换行保留为 \n Run；跨行状态机传递）。
        /// 先清 Text 态再走 Inlines——Text 与 Inlines 互斥，不清则 Text 残留占位旧值
        /// （渲染走 Inlines 但 .Text 仍读出「正在读取…」，审计/探针全读错）。</summary>
        private static void FillScript(TextBlock tb, string script)
        {
            tb.Text = string.Empty;   // 清占位文本（连带清空既有内容）
            var lines = script.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var state = LineState.None;
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) tb.Inlines.Add(new Run("\n"));
                foreach (var span in TSqlColorizer.TokenizeLine(lines[i], ref state))
                {
                    var run = new Run(lines[i].Substring(span.Start, span.Length));
                    StyleRun(run, span.Kind);
                    tb.Inlines.Add(run);
                }
            }
        }

        /// <summary>语法着色运行样式（头部查询行与索引定义块共用）。</summary>
        private static void StyleRun(Run run, SqlTokenKind kind)
        {
            switch (kind)
            {
                case SqlTokenKind.Keyword:
                    run.Foreground = WpfToken.HighlightKeyword;
                    run.FontWeight = FontWeights.SemiBold;
                    break;
                case SqlTokenKind.Comment:
                    run.Foreground = WpfToken.HighlightComment;
                    run.FontStyle = FontStyles.Italic;
                    break;
                case SqlTokenKind.String: run.Foreground = WpfToken.HighlightString; break;
                case SqlTokenKind.Number: run.Foreground = WpfToken.HighlightNumber; break;
                case SqlTokenKind.BracketId: run.Foreground = WpfToken.HighlightBracketId; break;
                case SqlTokenKind.SysFunc: run.Foreground = WpfToken.HighlightSysFunc; break;
                case SqlTokenKind.SysObject: run.Foreground = WpfToken.HighlightSysObject; break;
                case SqlTokenKind.SysProc: run.Foreground = WpfToken.HighlightSysProc; break;
                case SqlTokenKind.Op: run.Foreground = WpfToken.HighlightOp; break;
            }
        }

        /// <summary>定义/说明二选一填充正文块。</summary>
        private static void FillDefinitionBody(TextBlock body, string definition, string note)
        {
            if (!string.IsNullOrEmpty(definition)) FillScript(body, definition);
            else body.Text = note ?? "未能读取索引定义";
        }

        /// <summary>定位并异步取索引定义，结果交 apply(definition, note)。false=无法定位（缺
        /// db/table/index）；无连接不查询、直接回「未连接」说明。</summary>
        private static bool TryBeginIndexDefinition(SqlPlanProp obj, Action<string, string> apply)
        {
            var snap = SqlPaneState.Default.Snapshot();
            var db = BareName(ChildValue(obj, "Database"));
            if (string.IsNullOrEmpty(db)) db = BareName(snap.Database);
            var schema = BareName(ChildValue(obj, "Schema"));
            var table = BareName(ChildValue(obj, "Table"));
            var index = BareName(ChildValue(obj, "Index"));
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(table) || string.IsNullOrEmpty(index)) return false;
            var server = BareName(ChildValue(obj, "Server")) ?? snap.Server ?? "";
            if (!SqlIndexDefinitionService.CanResolve)
            {
                apply(null, "未连接数据库，无法读取索引定义（连接后重新悬停即可）");
                return true;
            }
            SqlIndexDefinitionService.BeginLoad(server, db, schema, table, index, apply);
            return true;
        }

        /// <summary>Object footer / 标题行的 Index 段挂定义提示。恒挂 ToolTip（2026-11-04 用户反馈
        /// 「鼠标悬于其上没有看见定义」：旧版取不到定义即卸下提示、无连接压根不挂——失败完全
        /// 静默）：有连接=先「正在读取…」再换定义脚本或失败原因；无连接=「未连接」说明。
        /// 普通 Run 承载（2026-11-04 用户「不用做成 Hyperlink，鼠标悬于其上显示就行」）——
        /// 字色/下划线/光标全不改，只有悬停热区。</summary>
        private static void AttachIndexDefinitionTip(Run segment, SqlPlanProp obj)
        {
            var tip = MakeIndexDefinitionTip("正在读取索引定义…");
            if (!TryBeginIndexDefinition(obj, (definition, note) =>
            {
                tip.Content = !string.IsNullOrEmpty(definition)
                    ? (FrameworkElement)MakeScriptBlock(definition)
                    : MakeNoteBlock(note ?? "未能读取索引定义");
            })) return;
            segment.ToolTip = tip;
        }

        /// <summary>Object 组的索引名原值（带括号，如 "[IX_t_b]"；无=null）。</summary>
        private static string IndexRawValue(SqlPlanProp indexObj)
        {
            var child = indexObj == null
                ? null
                : indexObj.Children.FirstOrDefault(c => c.Name == "Index" && !string.IsNullOrEmpty(c.Value));
            return child == null ? null : child.Value;
        }

        private static string ChildValue(SqlPlanProp obj, string name)
        {
            var child = obj.Children.FirstOrDefault(c => c.Name == name);
            return child == null ? null : TooltipValue(child);
        }

        /// <summary>带 Index 子项的 Object 组（标题行与 footer 共用同一悬停定义源）。</summary>
        private static SqlPlanProp TooltipIndexObject(IEnumerable<SqlPlanProp> properties)
        {
            if (properties == null) return null;
            foreach (var p in properties)
                if (p.Name == "Object" && p.Children.Any(c => c.Name == "Index" && !string.IsNullOrEmpty(c.Value)))
                    return p;
            return null;
        }

        /// <summary>计划 Object 名带方括号（[db]/[dbo]/[t]）——查目录前剥括号还原裸名。</summary>
        private static string BareName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            var s = raw.Trim();
            if (s.Length >= 2 && s[0] == '[' && s[s.Length - 1] == ']')
                return s.Substring(1, s.Length - 2).Replace("]]", "]");
            return s;
        }

        /// <summary>Object footer 值：Index 段成为悬停热区（普通 Run，外观与其余文本一致；
        /// 其余保持原文/截断不变）。段偏移按 TooltipValue 的「名: 值」逗号拼接计算，
        /// 显示串仍走 Truncate(full, 100)。</summary>
        private static TextBlock BuildFooterValue(SqlPlanProp f, string full)
        {
            var tb = new TextBlock
            {
                FontFamily = MonoFont, FontSize = 11, Foreground = WpfToken.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            };
            var shown = Truncate(full, 100);
            var indexChild = f.FlattenChildren
                ? f.Children.FirstOrDefault(c => c.Name == "Index" && !string.IsNullOrEmpty(c.Value))
                : null;
            if (indexChild == null)
            {
                tb.Text = shown;
            }
            else
            {
                int start = 0;
                foreach (var c in f.Children)
                {
                    if (ReferenceEquals(c, indexChild)) break;
                    start += (c.Name + ": " + TooltipValue(c)).Length + 2;   // ", "
                }
                var segLen = ("Index: " + TooltipValue(indexChild)).Length;
                if (start >= shown.Length)
                {
                    tb.Text = shown;   // Index 段被截断吃掉——保持原样，全文悬停仍可看名
                }
                else
                {
                    if (start > 0) tb.Inlines.Add(new Run(shown.Substring(0, start)));
                    var len = Math.Min(segLen, shown.Length - start);
                    var segment = new Run(shown.Substring(start, len));
                    AttachIndexDefinitionTip(segment, f);
                    tb.Inlines.Add(segment);
                    if (start + len < shown.Length) tb.Inlines.Add(new Run(shown.Substring(start + len)));
                }
            }
            AttachFullTextTip(tb, full, true, full.Length > 100, f);
            return tb;
        }

        /// <summary>TextBlock 文本（Inlines 内容 Text 返回空——用 TextRange 取拼接串）。</summary>
        private static string TextBlockText(TextBlock tb)
        {
            if (!string.IsNullOrEmpty(tb.Text)) return tb.Text;
            if (tb.Inlines.Count == 0) return "";
            return new TextRange(tb.ContentStart, tb.ContentEnd).Text;
        }

        /// <summary>登记全文提示：实际被省略时（源串已截 or 布局放不下）才挂 ToolTip，
        /// 未截断的短值不弹重复提示。布局完成（Loaded）后判定一次。
        /// indexObj 非空且全文含索引名时，全文浮层内嵌「索引定义」块。</summary>
        private static void AttachFullTextTip(TextBlock tb, string fullText, bool mono, bool sourceTruncated, SqlPlanProp indexObj = null)
        {
            if (string.IsNullOrEmpty(fullText)) return;
            tb.Tag = new FullTextTag { Full = fullText, Mono = mono, SourceTruncated = sourceTruncated, IndexObj = indexObj };
            tb.Loaded += (s, e) => UpdateFullTextTip(tb);
        }

        /// <summary>判定并挂载全文提示（探针也走这里，与产品同一路径）。</summary>
        internal static void UpdateFullTextTip(TextBlock tb)
        {
            var tag = tb.Tag as FullTextTag;
            if (tag == null) return;
            if (!tag.SourceTruncated && !IsTextTrimmed(tb))
            {
                tb.ToolTip = null;
                return;
            }
            if (tb.ToolTip == null) tb.ToolTip = MakeFullTextTip(tag.Full, tag.Mono, tag.IndexObj);
        }

        /// <summary>文本是否放不下（NoWrap=横向超出；Wrap+MaxHeight=折行总高超出实高）。</summary>
        private static bool IsTextTrimmed(TextBlock tb)
        {
            var text = TextBlockText(tb);
            if (string.IsNullOrEmpty(text) || tb.ActualWidth <= 0) return false;
            var dpi = VisualTreeHelper.GetDpi(tb);
            var ft = new FormattedText(
                text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch),
                tb.FontSize, Brushes.Black, dpi.PixelsPerDip);
            if (tb.TextWrapping == TextWrapping.NoWrap)
                return ft.WidthIncludingTrailingWhitespace > tb.ActualWidth + 0.5;
            ft.MaxTextWidth = tb.ActualWidth;
            return ft.Height > tb.ActualHeight + 0.5;
        }

        private static bool IsSqlProp(string name)
        {
            var lower = (name ?? "").ToLowerInvariant();
            return lower.Contains("statement") || lower.Contains("predicate") || lower.Contains("residual")
                || lower.Contains("defined values") || lower.Contains("output list") || lower.Contains("scalar string");
        }

        internal FrameworkElement BuildTooltipContent(List<string> titleLines, string description,
            List<SqlPlanProp> properties, bool skipFirst, bool includeFooter)
        {
            var root = new Border
            {
                Width = 520, MaxHeight = 620,
                Background = WpfToken.TooltipBg,
                BorderBrush = WpfToken.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
            };
            var outer = new StackPanel();
            // header（标题居中粗体 + ✕）
            var head = new DockPanel { Margin = new Thickness(6, 3, 6, 3), LastChildFill = true };
            var close = new Button { Content = "✕", Width = 22, Height = 20, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right };
            close.Click += (s, e) => CloseTooltip();
            DockPanel.SetDock(close, Dock.Right);
            var titleSp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            // 标题行（节点标识行 [Table].[Index] [Alias]）的索引名段也接同一悬停定义
            // （2026-11-04 用户反馈红框处悬停无提示）；截断吃掉索引名时跳过（全文悬停仍可看名）
            var indexObj = TooltipIndexObject(properties);
            var indexRaw = indexObj == null
                ? null
                : indexObj.Children.First(c => c.Name == "Index" && !string.IsNullOrEmpty(c.Value)).Value;
            foreach (var line in titleLines)
            {
                var shown = Truncate(line, 50);
                var titleTb = new TextBlock
                {
                    FontFamily = MonoFont, FontSize = 12, FontWeight = FontWeights.SemiBold,
                    Foreground = WpfToken.TextPrimary, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                };
                var hit = string.IsNullOrEmpty(indexRaw) ? -1 : shown.IndexOf(indexRaw, StringComparison.Ordinal);
                if (hit < 0)
                {
                    titleTb.Text = shown;
                }
                else
                {
                    if (hit > 0) titleTb.Inlines.Add(new Run(shown.Substring(0, hit)));
                    var segment = new Run(indexRaw);
                    AttachIndexDefinitionTip(segment, indexObj);
                    titleTb.Inlines.Add(segment);
                    if (hit + indexRaw.Length < shown.Length) titleTb.Inlines.Add(new Run(shown.Substring(hit + indexRaw.Length)));
                }
                AttachFullTextTip(titleTb, line, true, !string.IsNullOrEmpty(line) && line.Length > 50, indexObj);
                titleSp.Children.Add(titleTb);
            }
            head.Children.Add(close);
            head.Children.Add(titleSp);
            outer.Children.Add(head);
            var body = new StackPanel { Margin = new Thickness(6, 0, 6, 4) };
            if (!string.IsNullOrEmpty(description))
            {
                var descTb = new TextBlock
                {
                    Text = description, FontSize = 11.5, Foreground = WpfToken.TextSecondary,
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3),
                    MaxHeight = 60, TextTrimming = TextTrimming.CharacterEllipsis,
                };
                AttachFullTextTip(descTb, description, false, false);
                body.Children.Add(descTb);
            }
            // 指标（ShowInTooltip 排序；skipFirst=跳 Physical Operation——已在标题）；
            // OrderBy 稳定 + Tie 次序（STS 袋插入序），List.Sort 不稳定不可用
            var ordered = properties.Where(q => q.ShowInTooltip).OrderBy(q => q.DisplayOrder).ThenBy(q => q.Tie).ToList();
            var metrics = ordered.Skip(skipFirst ? 1 : 0).Where(p => !p.Long || !includeFooter).ToList();
            foreach (var m in metrics)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.6, GridUnitType.Star), MinWidth = 225 });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.4, GridUnitType.Star) });
                var name = new TextBlock
                {
                    Text = m.Name, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                    Foreground = WpfToken.TextPrimary, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 8, 1),
                };
                AttachFullTextTip(name, m.Name, false, false);
                var isSql = IsSqlProp(m.Name);
                var valueText = isSql ? TooltipValue(m).Trim() : CollapseSpaces(TooltipValue(m));
                // FontFamily=null 在 net472 WPF 会抛 ArgumentException（""不是有效值）——只在 SQL 文本时设
                var val = new TextBlock
                {
                    Text = valueText, FontSize = 11.5, Foreground = WpfToken.TextPrimary,
                    TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis,
                };
                if (isSql) val.FontFamily = MonoFont;
                AttachFullTextTip(val, TooltipValue(m), isSql, false);
                Grid.SetColumn(name, 0); Grid.SetColumn(val, 1);
                row.Children.Add(name); row.Children.Add(val);
                body.Children.Add(row);
                body.Children.Add(new Border { Height = 1, Background = WpfToken.Divider, Opacity = 0.6 });
            }
            if (includeFooter)
            {
                foreach (var f in ordered.Where(p => p.Long))
                {
                    var footer = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
                    footer.Children.Add(new TextBlock
                    {
                        Text = f.Name, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = WpfToken.TextPrimary,
                    });
                    var full = TooltipValue(f).Trim();
                    var footTb = BuildFooterValue(f, full);
                    footer.Children.Add(footTb);
                    body.Children.Add(footer);
                }
            }
            outer.Children.Add(body);
            root.Child = outer;
            return root;
        }

        /// <summary>tooltip 取值（flattenPropertyValue：空值组或包装组（Object/Output List）=子项「名: 值」递归逗号连）。</summary>
        private static string TooltipValue(SqlPlanProp p)
        {
            if (p.Children.Count > 0 && (string.IsNullOrEmpty(p.Value) || p.FlattenChildren))
                return string.Join(", ", p.Children.Select(c => c.Name + ": " + TooltipValue(c)).ToArray());
            return p.Value ?? "";
        }

        private static string CollapseSpaces(string v)
        {
            if (string.IsNullOrEmpty(v)) return v;
            return string.Join(" ", v.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        }

        private void OpenTooltip(FrameworkElement content, Point p)
        {
            _tip.Child = content;
            _tip.Placement = PlacementMode.Relative;
            _tip.PlacementTarget = _host;
            _tip.HorizontalOffset = p.X;
            _tip.VerticalOffset = p.Y;
            _tip.IsOpen = true;
        }

        internal void CloseTooltip()
        {
            _tip.IsOpen = false;
            _tipNodeId = -1;
            _tipEdge = null;
        }

        // ── 视口（executionPlanViewport.ts：缩放锚=原点；滚轮平移边界放行）──

        private void OnHostWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                SetZoom(_zoom * (e.Delta > 0 ? 1.2 : 1 / 1.2));
                e.Handled = true;
                return;
            }
            // 滚轮平移（像滚动区一样在图边放行给页面滚动；Shift=横向）
            double step = 100.0;   // 约 mssql 一格 deltaY
            double dx = 0, dy = 0;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) dx = -e.Delta / 120.0 * step;
            else dy = -e.Delta / 120.0 * step;
            double nx = ScrollAxis(_pan.X, dx, _bounds.Left, _bounds.Right, _host.ActualWidth, _zoom);
            double ny = ScrollAxis(_pan.Y, dy, _bounds.Top, _bounds.Bottom, _host.ActualHeight, _zoom);
            bool moved = Math.Abs(nx - _pan.X) > 0.01 || Math.Abs(ny - _pan.Y) > 0.01;
            if (!moved) return;   // 不动=不拦（页面滚动接管）
            _pan.X = nx; _pan.Y = ny;
            _userMovedView = true;   // 用户手动平移后停用吸附适配
            e.Handled = true;
        }

        /// <summary>滚轮轴 clamp（scrollExecutionPlanAxis 原式：只在 delta 方向移动，贴边即止；整图放得下则不动）。</summary>
        private static double ScrollAxis(double offset, double delta, double planStart, double planEnd, double viewSize, double zoom)
        {
            double far = viewSize - planEnd * zoom;
            double near = -planStart * zoom;
            if (far >= near) return offset;
            if (delta > 0) return offset <= far ? offset : Math.Max(offset - delta, far);
            if (delta < 0) return offset >= near ? offset : Math.Min(offset - delta, near);
            return offset;
        }

        private bool _dragging;
        private Point _dragStart;
        private Vector _dragPanStart;

        private void OnCanvasDown(object sender, MouseButtonEventArgs e)
        {
            // 空白处按下=拖拽平移起点（mssql panOnDrag）+关提示（onPaneClick）；命中节点/标签时由各自 handler 处理
            // 空白=画布自身或图区宿主的命中（宿主透明的背景只在不被画布覆盖处命中）
            if (!ReferenceEquals(e.OriginalSource, _canvas) && !ReferenceEquals(e.OriginalSource, _host)) return;
            CloseTooltip();
            _dragging = true;
            _dragStart = e.GetPosition(_host);
            _dragPanStart = new Vector(_pan.X, _pan.Y);
            _host.CaptureMouse();
            CloseTooltip();
        }

        private void OnCanvasMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            var pos = e.GetPosition(_host);
            _pan.X = _dragPanStart.X + (pos.X - _dragStart.X);
            _pan.Y = _dragPanStart.Y + (pos.Y - _dragStart.Y);
            _userMovedView = true;   // 用户手动拖拽平移后停用吸附适配
            ApplyViewport();
        }

        private void OnCanvasUp(object sender, MouseButtonEventArgs e)
        {
            _dragging = false;
            _host.ReleaseMouseCapture();
        }

        private void SetZoom(double z)
        {
            z = Math.Max(0.01, Math.Min(2.0, z));
            // 锚=视口中心对应的内容点（旧版锚画布原点+适配居中 pan 一起放大，会把图推出视口；
            // 2026-11-03 用户「放大图标后计划树被遮挡」一并修正）
            double cx = _host.ActualWidth > 0 ? (_host.ActualWidth / 2 - _pan.X) / _zoom : 0;
            _zoom = z;
            if (_host.ActualWidth > 0) _pan.X = _host.ActualWidth / 2 - cx * _zoom;
            _userMovedView = true;   // 用户手动缩放后停用吸附适配
            SyncExtent();
            ApplyViewport();
        }

        /// <summary>图区随缩放定高（2026-11-03 用户「放大图标后红框高度不增长，计划树图标被遮挡」）：
        /// 图区/画布布局高 = 本语句树缩放后的高度（不低于 MinHostH）——手动放大撑高交给外层页滚动；
        /// 自适应缩小（宽计划）时图区同步收窄，不再按未缩放的画布高留出整块空带（2026-11-09 Query 6）。</summary>
        private void SyncExtent()
        {
            if (_contentNaturalH <= 0) return;
            double prevH = _appliedExtentH;
            UpdateExtentHeight();
            PlaceVertically(ExtentHostH(prevH));
        }

        private void UpdateExtentHeight()
        {
            if (_contentNaturalH <= 0) return;
            double scaledH = _contentNaturalH * _zoom;
            if (Math.Abs(_canvas.Height - scaledH) > 0.01) _canvas.Height = scaledH;
            _appliedExtentH = Math.Max(MinHostH, scaledH);
        }

        /// <summary>图区布局后的实际高度：父级会把图区撑到图标条下限（视图 366 − 头部）或末位填充高；
        /// 比上次布局高还大=被撑高，按撑高值排树（图标条下限的富余也要参与留白分配）。</summary>
        private double ExtentHostH(double prevLayoutH)
        {
            double floorH = _headerCard != null && _headerCard.ActualHeight > 0
                ? Math.Max(0, MinHeight - _headerCard.ActualHeight)
                : 0;
            double stretched = _host.ActualHeight > prevLayoutH + 0.5 ? _host.ActualHeight : 0;
            return Math.Max(_appliedExtentH, Math.Max(floorH, stretched));
        }

        private void SetZoomLevel(double z) { SetZoom(z); }

        private void ZoomIn() { SetZoom(_zoom * 1.2); }
        private void ZoomOut() { SetZoom(_zoom / 1.2); }

        private void ZoomToFit()
        {
            if (_host.ActualWidth <= 0 || _planW <= 0) return;
            // mssql zoomToFit=instance.fitView({ padding: 0.1 })：视口各留 10% 边距，整图缩进视口（夹 [0.01,2]=minZoom/maxZoom）
            // 点「适应」=要自动居中：重开吸附适配（此后尺寸变化继续自动整图居中，直到再次手动缩放/平移）
            _userMovedView = false;
            FitCore();
            ApplyViewport();
        }

        private void CenterAt(SqlPlanGraphNode n)
        {
            if (_host.ActualWidth <= 0) return;
            _pan.X = _host.ActualWidth / 2 - (n.X + NodeW / 2) * _zoom;
            _pan.Y = _host.ActualHeight / 2 - (n.Y + NodeH / 2) * _zoom;
            ApplyViewport();
        }

        private void ApplyViewport()
        {
            // 吸附适配（fitView 语义）：用户手动缩放/平移前，宿主尺寸每次变化（开属性面板/拖窗口）都整图重适配，
            // 内容永不缩在视口外被裁；用户动过视口后即停用，尊重手动视图
            if (!_userMovedView && _host.ActualWidth > 0 && _planW > 0)
            {
                FitCore();
            }
            _scale.ScaleX = _zoom;
            _scale.ScaleY = _zoom;
            _pan.X = _pan.X; _pan.Y = _pan.Y;
            DrawOutlines();
        }

        private const double AutoFitMaxZoom = 0.95;

        /// <summary>fitView 核心算式（横向 padding 0.03；纵向不留白=2026-11-03「垂直紧凑」裁定）。
        /// 自动适配只缩小、且上限 95%（2026-11-03 用户「默认的树太大了」定 75%，2026-11-04
        /// 「子树默认大一点点」两次回调：节点改 10px 等宽后观感变小，先 0.85/留白 0.06，
        /// 再 0.95/留白 0.03——宽度受限时 z≈+6.8%，宿主富余时停在 95%≈+11.8%）；
        /// 手动缩放（Ctrl+滚轮/＋/－/自定义）仍可到 2.0。</summary>
        private void FitCore()
        {
            const double padX = 0.03;
            // 图区高度=内容高（自适应时会同步收窄），能限制缩放的只有父级撑高的可视高度（末位填充/图标条下限）
            double hostH = _host.ActualHeight > 0 ? _host.ActualHeight : Math.Max(MinHostH, _planH);
            double z = Math.Min(
                _host.ActualWidth * (1 - 2 * padX) / _planW,
                hostH / _planH);
            z = Math.Max(0.01, Math.Min(AutoFitMaxZoom, z));
            if (Math.Abs(z - _zoom) < 0.0005) z = _zoom;   // 图区高随缩放变（布局回环）时停在同一个适配值
            _zoom = z;
            // pan 位移的是画布原点，而内容外框 _bounds 的原点不一定是 (0,0)（如顶部 padding=-20）：
            // 把外框中心对到视口中心，否则横向会偏 _bounds.X*zoom
            _pan.X = (_host.ActualWidth - _planW * _zoom) / 2 - _bounds.X * _zoom;
            SyncExtent();
        }

        /// <summary>纵向定位：视口顶部到树顶的留白 = 竖向富余的 1/4 + GraphPadding/2（即旧居中留白的一半，
        /// 2026-11-03 用户「红框中的高度留一半就够了」）；内容撑满/超出时只留 GraphPadding 自身边距（顶端对齐）。</summary>
        private void PlaceVertically(double hostH)
        {
            double leftover = hostH - _planH * _zoom;
            double gap = leftover > 0
                ? leftover / 4 + GraphPadding * _zoom / 2
                : GraphPadding * _zoom;
            _pan.Y = gap - (_bounds.Y + GraphPadding) * _zoom;   // bounds 顶=树顶-GraphPadding
        }

        // ── GuiTest 探针 ──

        internal int GuiTestCanvasChildCount { get { return _canvas.Children.Count; } }
        internal double GuiTestZoom { get { return _zoom; } }

        /// <summary>探针：属性面板滚动条是否已装细条样式。</summary>
        internal bool GuiTestPropsScrollBarStyled { get { return _propsPane.GuiTestScrollBarStyled; } }

        /// <summary>探针：图区宿主实际尺寸。</summary>
        internal Size GuiTestHostSize { get { return new Size(_host.ActualWidth, _host.ActualHeight); } }

        /// <summary>探针：缩放/平移后的内容外框在图区宿主坐标中的矩形。画布布局偏移用 VisualTreeHelper 取
        /// （不含 RenderTransform）——WPF 对固定尺寸子元素的隐式居中必须在这里体现，否则测不出真实画面偏移。</summary>
        internal Rect GuiTestPlanRectInHost
        {
            get
            {
                var off = VisualTreeHelper.GetOffset(_canvas);
                return new Rect(
                    off.X + _pan.X + _bounds.X * _zoom,
                    off.Y + _pan.Y + _bounds.Y * _zoom,
                    _planW * _zoom, _planH * _zoom);
            }
        }
        /// <summary>探针：属性面板在 _body 坐标中的矩形（收起=Empty）——须在图标条左侧。</summary>
        internal Rect GuiTestPropsPaneRectInBody
        {
            get
            {
                if (_propsPane == null || _propsPane.Visibility != Visibility.Visible) return Rect.Empty;
                var p = _propsPane.TranslatePoint(new Point(0, 0), _body);
                return new Rect(p.X, p.Y, _propsPane.ActualWidth, _propsPane.ActualHeight);
            }
        }

        /// <summary>探针：右侧图标条竖带在 _body 坐标中的矩形（纵跨头部+图区；水平位置=最右列）。</summary>
        internal Rect GuiTestToolbarRectInBody
        {
            get
            {
                if (_toolbar == null) return Rect.Empty;
                var p = _toolbar.TranslatePoint(new Point(0, 0), _body);
                return new Rect(p.X, p.Y, _toolbar.ActualWidth, _toolbar.ActualHeight);
            }
        }

        /// <summary>探针：右侧图标条竖带在语句视图坐标中的矩形（顶端应=0，和灰色头部条齐平）。</summary>
        internal Rect GuiTestToolbarRectInView
        {
            get
            {
                if (_toolbar == null) return Rect.Empty;
                var p = _toolbar.TranslatePoint(new Point(0, 0), this);
                return new Rect(p.X, p.Y, _toolbar.ActualWidth, _toolbar.ActualHeight);
            }
        }

        /// <summary>探针：图标按钮列自然高（32×11+分隔 10=362；缩放系数单独查 GuiTestToolbarScale）。</summary>
        internal double GuiTestToolbarItemsHeight
        {
            get { return _toolbarBar != null ? _toolbarBar.ActualHeight : 0; }
        }

        /// <summary>探针：图标条顺序（按钮=提示语，分隔="divider"；与 reactFlowIconMenu.tsx 对拍）。</summary>
        internal List<string> GuiTestToolbarItems
        {
            get
            {
                var list = new List<string>();
                if (_toolbarBar == null) return list;
                foreach (var child in _toolbarBar.Children)
                {
                    var b = child as Border;
                    if (b == null) continue;
                    list.Add(b.ToolTip != null ? b.ToolTip.ToString() : "divider");
                }
                return list;
            }
        }

        /// <summary>探针：图标条等比缩放系数（1=原始 32×32，竖带过矮才 &lt;1）。</summary>
        internal double GuiTestToolbarScale
        {
            get { return _toolbarScale != null ? _toolbarScale.ScaleY : 1; }
        }

        internal string GuiTestHeaderText { get { return _headerCost != null ? _headerCost.Text : ""; } }

        /// <summary>探针：头部查询原文行（计划对应语句；无 StatementText 时为空）。</summary>
        internal string GuiTestHeaderQueryText { get { return _headerQueryPlain; } }

        /// <summary>探针：头部卡片外观（"底色|下边线色|下边线粗"）。</summary>
        internal string GuiTestHeaderCard
        {
            get
            {
                if (_headerCard == null) return "";
                var bg = _headerCard.Background as SolidColorBrush;
                var bd = _headerCard.BorderBrush as SolidColorBrush;
                return (bg != null ? bg.Color.ToString() : "") + "|" +
                       (bd != null ? bd.Color.ToString() : "") + "|" +
                       _headerCard.BorderThickness.Bottom.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>探针：头部查询行逐 Run（"文本\t#颜色"，空格/↵ 也在内）——语法着色回归用。</summary>
        internal List<string> GuiTestHeaderQueryRuns
        {
            get
            {
                var list = new List<string>();
                if (_headerQuery == null) return list;
                foreach (var inline in _headerQuery.Inlines)
                {
                    var run = inline as Run;
                    if (run == null) continue;
                    var text = new TextRange(run.ContentStart, run.ContentEnd).Text;
                    var fg = run.Foreground as SolidColorBrush;
                    list.Add(text + "\t" + (fg != null ? fg.Color.ToString() : ""));
                }
                return list;
            }
        }

        /// <summary>探针：节点文字排版（cost/label 各 "种类|字体|字号|宽|文本"）。</summary>
        internal string GuiTestNodeTypography(int id)
        {
            Border elem;
            if (!_nodeElems.TryGetValue(id, out elem)) return "";
            var parts = new List<string>();
            foreach (var child in ((Canvas)elem.Child).Children)
            {
                var tb = child as TextBlock;
                if (tb == null) continue;
                double top = Canvas.GetTop(tb);
                string desc = tb.FontFamily.Source + "|" + tb.FontSize.ToString(CultureInfo.InvariantCulture)
                    + "|" + tb.Width.ToString(CultureInfo.InvariantCulture) + "|" + tb.Text;
                if (top >= LabelTop - 0.5) parts.Add("label|" + desc);
                else if (Math.Abs(top) < 0.5 && Math.Abs(tb.Width - NodeW) < 0.5) parts.Add("cost|" + desc);
            }
            return string.Join(";", parts.ToArray());
        }

        /// <summary>探针：折叠钮图标（"path|12|#颜色"；无子节点/旧版文字字形=空串）。</summary>
        internal string GuiTestCollapseIcon(int id)
        {
            Border elem;
            if (!_nodeElems.TryGetValue(id, out elem)) return "";
            foreach (var child in ((Canvas)elem.Child).Children)
            {
                var btn = child as Border;
                if (btn == null) continue;
                var p = btn.Child as WpfPath;
                if (p == null) continue;
                var fill = p.Fill as SolidColorBrush;
                return "path|" + p.Width.ToString(CultureInfo.InvariantCulture) + "|" +
                       (fill != null ? fill.Color.ToString() : "");
            }
            return "";
        }

        internal SqlPlanGraphNode GuiTestNode(int id) { return _byId.ContainsKey(id) ? _byId[id] : null; }

        /// <summary>探针：节点提示浮层底色（与 ShowNodeTooltip 同一构建路径）。</summary>
        internal Brush GuiTestTooltipFill(int nodeId)
        {
            var n = GuiTestNode(nodeId);
            if (n == null) return null;
            var root = (Border)BuildTooltipContent(
                n.NameLines.ToList(),
                n.Description, n.Properties, skipFirst: true, includeFooter: true);
            return root.Background;
        }

        /// <summary>探针：tooltip 逐 TextBlock 审计（Text\tTextTrimming\tTextWrapping\t悬停全文），
        /// 走成品逻辑树；先按 520 宽实排一次，让布局截断判定与线上一致。</summary>
        internal List<string> GuiTestTooltipAudit(SqlPlanGraphNode n)
        {
            var root = BuildTooltipContent(
                n.NameLines.ToList(), n.Description, n.Properties, skipFirst: true, includeFooter: true);
            root.Measure(new Size(520, 620));
            var h = Math.Min(620, root.DesiredSize.Height);
            root.Arrange(new Rect(0, 0, 520, h));
            var sink = new List<string>();
            CollectTooltipText(root, sink);
            return sink;
        }

        private static void CollectTooltipText(DependencyObject root, List<string> sink)
        {
            var tb = root as TextBlock;
            if (tb != null)
            {
                UpdateFullTextTip(tb);
                var tip = tb.ToolTip as ToolTip;
                // 全文浮层内容可能是 StackPanel（含内嵌索引定义块）——取首个 TextBlock=全文
                TextBlock tipTb = null;
                if (tip != null)
                {
                    tipTb = tip.Content as TextBlock;
                    if (tipTb == null)
                    {
                        var sp = tip.Content as StackPanel;
                        if (sp != null) tipTb = sp.Children.OfType<TextBlock>().FirstOrDefault();
                    }
                }
                sink.Add(TextBlockText(tb) + "\t" + tb.TextTrimming + "\t" + tb.TextWrapping + "\t" + (tipTb == null ? "" : TextBlockText(tipTb)));
            }
            foreach (var child in LogicalTreeHelper.GetChildren(root))
            {
                var d = child as DependencyObject;
                if (d != null) CollectTooltipText(d, sink);
            }
        }

        /// <summary>探针：Object footer 的 Index 悬停定义（无索引段=空串；含失败原因文本）。</summary>
        internal string GuiTestTooltipIndexDefinition(SqlPlanGraphNode n)
        {
            var inline = FindIndexInline(BuildTooltipRoot(n), requireTip: true);
            var tip = inline == null ? null : inline.ToolTip as ToolTip;
            var tb = tip == null ? null : tip.Content as TextBlock;
            return tb == null ? "" : TextBlockText(tb);
        }

        /// <summary>探针：footer 全文悬停浮层（截断详情二级提示）的内嵌索引定义，返回
        /// "全文⇥定义"（无全文提示/无定义块=空串）。</summary>
        internal string GuiTestTooltipFullTextIndexDefinition(SqlPlanGraphNode n)
        {
            var root = BuildTooltipRoot(n);
            var tb = FindTextBlockContaining(root, "Index: ");
            if (tb == null) return "";
            UpdateFullTextTip(tb);
            var tip = tb.ToolTip as ToolTip;
            var sp = tip == null ? null : tip.Content as StackPanel;
            if (sp == null) return "";
            var blocks = sp.Children.OfType<TextBlock>().ToList();
            var full = blocks.FirstOrDefault();
            var def = blocks.LastOrDefault();
            return (full == null ? "" : TextBlockText(full)) + "\t" + (def == null || ReferenceEquals(full, def) ? "" : TextBlockText(def));
        }

        /// <summary>文本含给定串的 TextBlock（footer Object 行定位）。</summary>
        private static TextBlock FindTextBlockContaining(DependencyObject root, string needle)
        {
            var tb = root as TextBlock;
            if (tb != null && TextBlockText(tb).Contains(needle)) return tb;
            foreach (var child in LogicalTreeHelper.GetChildren(root))
            {
                var d = child as DependencyObject;
                if (d == null) continue;
                var found = FindTextBlockContaining(d, needle);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>探针：标题标识行的索引名段悬停定义（无段=空串；与 footer 同一内容源）。</summary>
        internal string GuiTestTooltipTitleIndexDefinition(SqlPlanGraphNode n)
        {
            var root = BuildTooltipRoot(n);
            var indexObj = TooltipIndexObject(n.Properties);
            if (indexObj == null) return "";
            var indexRaw = indexObj.Children.First(c => c.Name == "Index" && !string.IsNullOrEmpty(c.Value)).Value;
            var inline = FindInlineWithTipText(root, indexRaw);
            var tip = inline == null ? null : inline.ToolTip as ToolTip;
            var tb = tip == null ? null : tip.Content as TextBlock;
            return tb == null ? "" : TextBlockText(tb);
        }

        /// <summary>带提示的 inline 中找文本恰等于给定串的（标题索引名段）。</summary>
        private static Inline FindInlineWithTipText(DependencyObject root, string text)
        {
            var tb = root as TextBlock;
            if (tb != null)
                foreach (var inline in tb.Inlines)
                {
                    if (inline.ToolTip == null) continue;
                    if (new TextRange(inline.ContentStart, inline.ContentEnd).Text == text) return inline;
                }
            foreach (var child in LogicalTreeHelper.GetChildren(root))
            {
                var d = child as DependencyObject;
                if (d == null) continue;
                var found = FindInlineWithTipText(d, text);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>探针：Index 段的元素类型/二级浮层底/段文本（"Run|#FFFFF7CC|Index: [IX_t_b]"）。</summary>
        internal string GuiTestTooltipIndexSegment(SqlPlanGraphNode n)
        {
            var inline = FindIndexInline(BuildTooltipRoot(n), requireTip: false);
            if (inline == null) return "";
            var tip = inline.ToolTip as ToolTip;
            var bg = tip == null ? "" : ((SolidColorBrush)tip.Background).Color.ToString();
            var text = new TextRange(inline.ContentStart, inline.ContentEnd).Text;
            return inline.GetType().Name + "|" + bg + "|" + text;
        }

        private FrameworkElement BuildTooltipRoot(SqlPlanGraphNode n)
        {
            var root = BuildTooltipContent(
                n.NameLines.ToList(), n.Description, n.Properties, skipFirst: true, includeFooter: true);
            root.Measure(new Size(520, 620));
            root.Arrange(new Rect(0, 0, 520, Math.Min(620, root.DesiredSize.Height)));
            return root;
        }

        /// <summary>Index 段 = 文本以「Index: 」开头的 inline（普通 Run；无索引时不存在）。</summary>
        private static Inline FindIndexInline(DependencyObject root, bool requireTip)
        {
            var tb = root as TextBlock;
            if (tb != null)
                foreach (var inline in tb.Inlines)
                {
                    if (requireTip && inline.ToolTip == null) continue;
                    var text = new TextRange(inline.ContentStart, inline.ContentEnd).Text;
                    if (text.StartsWith("Index: ", StringComparison.Ordinal)) return inline;
                }
            foreach (var child in LogicalTreeHelper.GetChildren(root))
            {
                var d = child as DependencyObject;
                if (d == null) continue;
                var found = FindIndexInline(d, requireTip);
                if (found != null) return found;
            }
            return null;
        }

        internal string GuiTestOpenProps(SqlPlanGraphNode n)
        {
            ToggleProps();
            _propsPane.ShowProps(n);
            return _propsPane.GuiTestDump();
        }

        internal string GuiTestTooltipText(SqlPlanGraphNode n)
        {
            return DumpTooltip(n);
        }

        /// <summary>探针：真实点击路径（ActivateNode=SelectNode 重渲染后开提示），返回 open;x;y / closed / no-elem。</summary>
        internal string GuiTestClickTooltip(SqlPlanGraphNode n)
        {
            Border elem;
            if (!_nodeElems.TryGetValue(n.Id, out elem)) return "no-elem";
            ActivateNode(n, elem);
            if (!_tip.IsOpen) return "closed";
            return "open;"
                + _tip.HorizontalOffset.ToString("0.##", CultureInfo.InvariantCulture) + ";"
                + _tip.VerticalOffset.ToString("0.##", CultureInfo.InvariantCulture);
        }

        internal string DumpTooltip(SqlPlanGraphNode n)
        {
            var sb = new StringBuilder();
            foreach (var line in n.NameLines) sb.AppendLine(Truncate(line, 50));
            if (!string.IsNullOrEmpty(n.Description)) sb.AppendLine(n.Description);
            var ordered = n.Properties.Where(q => q.ShowInTooltip).OrderBy(q => q.DisplayOrder).ThenBy(q => q.Tie).ToList();
            foreach (var m in ordered.Skip(1).Where(p => !p.Long))
                sb.Append(m.Name).Append(": ").AppendLine(CollapseSpaces(TooltipValue(m)));
            foreach (var f in ordered.Where(p => p.Long))
                sb.Append(f.Name).Append(": ").AppendLine(Truncate(TooltipValue(f).Trim(), 100));
            return sb.ToString();
        }

        private static readonly Brush BadgeWarnColor = MakeBrush(0xE0, 0xA8, 0x00);
        private static readonly Brush BadgeCritColor = MakeBrush(0xE0, 0x40, 0x40);
        private static readonly Brush BadgeParColor = MakeBrush(0x4A, 0x5C, 0xB7);
        private static Brush MakeBrush(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }
        internal static readonly FontFamily MonoFont = new FontFamily("Consolas, Courier New");
    }

    /// <summary>主题令牌桥（SqlTheme 静态属性构建时取值——WpfSettings 同源）。</summary>
    internal static class WpfToken
    {
        internal static Brush CardBg { get { return SqlTheme.CardBg; } }
        internal static Brush TextPrimary { get { return SqlTheme.TextPrimary; } }
        internal static Brush TextSecondary { get { return SqlTheme.TextSecondary; } }
        internal static Brush AccentBrush { get { return SqlTheme.AccentBrush; } }
        internal static Brush DangerRed { get { return SqlTheme.DangerRed; } }
        internal static Brush Divider { get { return SqlTheme.Divider; } }
        internal static Brush CardBorder { get { return SqlTheme.CardBorder; } }
        internal static Brush ListHover { get { return SqlTheme.ListHover; } }
        internal static Brush SubWindowBg { get { return SqlTheme.SubWindowBg; } }
        internal static Brush HoverBg { get { return SqlTheme.ListHover; } }
        internal static Brush ToggleOnBg = MakeSoftBrush();
        private static Brush MakeSoftBrush() { var b = new SolidColorBrush(SqlTheme.AccentSoft); b.Freeze(); return b; }
        /// <summary>SSMS/经典 Windows 提示浮层淡黄 #FFFFE1；暗色沿用卡片底保证正文对比。</summary>
        internal static Brush TooltipBg
        {
            get { return SqlTheme.IsDark ? SqlTheme.CardBg : TooltipLightBg; }
        }
        private static Brush TooltipLightBg = MakeBrush(0xFF, 0xFF, 0xE1);
        /// <summary>二级浮层底（悬停全文/索引定义）：比主浮层压一档，层级一眼可辨
        /// （2026-11-04 用户「二级 tooltips 的填充色应该跟一级的有一点区别」）。
        /// 亮=#FFF7CC；暗=宿主面板底（卡片再压半档，正文浅色仍可读）。</summary>
        internal static Brush TooltipSecondaryBg
        {
            get { return SqlTheme.IsDark ? SqlTheme.SubWindowBg : TooltipSecondaryLightBg; }
        }
        private static Brush TooltipSecondaryLightBg = MakeBrush(0xFF, 0xF7, 0xCC);
        internal static Brush EdgeBrush { get { return SqlTheme.TextSecondary; } }
        internal static Brush TextTertiary { get { return SqlTheme.TextTertiary; } }
        internal static Brush HighlightKeyword { get { return SqlTheme.HighlightKeyword; } }
        internal static Brush HighlightComment { get { return SqlTheme.HighlightComment; } }
        internal static Brush HighlightString { get { return SqlTheme.HighlightString; } }
        internal static Brush HighlightNumber { get { return SqlTheme.HighlightNumber; } }
        internal static Brush HighlightBracketId { get { return SqlTheme.HighlightBracketId; } }
        internal static Brush HighlightSysFunc { get { return SqlTheme.HighlightSysFunc; } }
        internal static Brush HighlightSysObject { get { return SqlTheme.HighlightSysObject; } }
        internal static Brush HighlightSysProc { get { return SqlTheme.HighlightSysProc; } }
        internal static Brush HighlightOp { get { return SqlTheme.HighlightOp; } }
        internal static Brush RecommendBg = MakeBrush(0xF4, 0xF4, 0xF4);
        internal static Brush RecommendBorder = MakeBrush(0xDD, 0xDD, 0xDD);
        internal static Brush ImpactBg = MakeBrush(0xE6, 0xF4, 0xE6);
        private static Brush MakeBrush(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }
    }

    /// <summary>属性面板（properties.tsx：树行+排序+展开全部/折叠全部+筛选+全值查看）。</summary>
    internal sealed class SqlPlanPropsPane : Grid
    {
        private sealed class Item
        {
            public int Id;
            public string Name, Value;
            public int Parent;
            public List<int> Children = new List<int>();
            public int DisplayOrder;
            public int Tie;
            public int Level;
            public bool IsChild;
        }

        private readonly TextBlock _nameRow = new TextBlock();
        private readonly ItemsControl _list = new ItemsControl();
        private readonly ScrollViewer _sv;
        private readonly TextBox _filter = new TextBox();
        private List<Item> _items = new List<Item>();
        private readonly HashSet<int> _expanded = new HashSet<int>();
        private List<Item> _full = new List<Item>();
        private int _sortMode;   // 0=Importance 1=A-Z 2=Z-A
        private Popup _valuePopup;

        /// <summary>面板内 ✕ 关闭请求（宿主走统一 ToggleProps——列宽归零，不留隐形死区）。</summary>
        internal event Action CloseRequested;

        internal SqlPlanPropsPane()
        {
            Background = WpfToken.CardBg;
            var dock = new DockPanel();
            // 标题行
            var head = new DockPanel { Margin = new Thickness(6, 3, 4, 3), LastChildFill = true };
            var close = new Button { Content = "✕", Width = 22, Height = 20, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right };
            close.Click += (s, e) => { var h = CloseRequested; if (h != null) h(); };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(new TextBlock
            {
                Text = "Properties", FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = WpfToken.TextPrimary, HorizontalAlignment = HorizontalAlignment.Center,
            });
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);
            // 节点名行（mono 12 粗体）
            _nameRow.FontFamily = SqlPlanStatementView.MonoFont;
            _nameRow.FontSize = 12;
            _nameRow.FontWeight = FontWeights.SemiBold;
            _nameRow.Foreground = WpfToken.TextSecondary;
            _nameRow.Margin = new Thickness(10, 2, 10, 2);
            _nameRow.TextTrimming = TextTrimming.CharacterEllipsis;
            DockPanel.SetDock(_nameRow, Dock.Top);
            dock.Children.Add(_nameRow);
            // 工具条（Importance/A-Z/Z-A/展开全部/折叠全部/筛选）
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 2, 4, 2) };
            Action<string, string, Action> mk = (glyph, tip, act) =>
            {
                var b = new Border
                {
                    Width = 24, Height = 22, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip,
                    Child = new TextBlock { Text = glyph, FontSize = 11, Foreground = WpfToken.TextPrimary, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                b.MouseLeftButtonUp += (s, e) => act();
                b.MouseEnter += (s, e) => b.Background = WpfToken.HoverBg;
                b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
                tools.Children.Add(b);
            };
            mk("⇊", "Importance", () => { _sortMode = 0; Refilter(); });
            mk("A↓", "Alphabetical", () => { _sortMode = 1; Refilter(); });
            mk("A↑", "Reverse Alphabetical", () => { _sortMode = 2; Refilter(); });
            mk("⊞", "Expand All", () => { foreach (var i in _full) if (i.Children.Count > 0) _expanded.Add(i.Id); Refilter(); });
            mk("⊟", "Collapse All", () => { _expanded.Clear(); Refilter(); });
            _filter.MinWidth = 110;
            _filter.FontSize = 11;
            _filter.ToolTip = "Filter for any field...";
            tools.Children.Add(_filter);
            DockPanel.SetDock(tools, Dock.Top);
            dock.Children.Add(tools);
            // 表头
            var headerRow = new Grid();
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var h1 = new TextBlock { Text = "Name", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = WpfToken.TextSecondary, Margin = new Thickness(8, 2, 4, 2) };
            var h2 = new TextBlock { Text = "Value", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = WpfToken.TextSecondary, Margin = new Thickness(4, 2, 8, 2) };
            Grid.SetColumn(h1, 0); Grid.SetColumn(h2, 1);
            headerRow.Children.Add(h1); headerRow.Children.Add(h2);
            DockPanel.SetDock(headerRow, Dock.Top);
            dock.Children.Add(headerRow);
            _sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            SqlSubtleScrollBar.InstallVertical(_sv);   // 属性面板滚动条同编辑器款（2026-11-04）
            _sv.Content = _list;
            dock.Children.Add(_sv);
            Children.Add(dock);
            _filter.TextChanged += (s, e) => Refilter();
            _valuePopup = new Popup { AllowsTransparency = true, StaysOpen = false, Placement = PlacementMode.Center, PlacementTarget = this };
        }

        internal void ShowProps(SqlPlanGraphNode n)
        {
            _nameRow.Text = n.Name != null ? n.Name.Replace("\n", " ") : n.Label;
            _nameRow.ToolTip = n.Name;
            _expanded.Clear();
            _full = BuildItems(n.Properties);
            Refilter();
        }

        private static List<Item> BuildItems(List<SqlPlanProp> props)
        {
            var items = new List<Item>();
            int next = 0;
            Action<List<SqlPlanProp>, int, int, bool> add = null;
            add = (list, parent, level, isChild) =>
            {
                foreach (var p in list)
                {
                    if (string.IsNullOrEmpty(p.Value) && p.Children.Count == 0) continue;
                    var item = new Item
                    {
                        Id = next++, Name = p.Name ?? "", Value = p.Value ?? "", Parent = parent,
                        DisplayOrder = p.DisplayOrder, Tie = p.Tie, Level = level, IsChild = isChild,
                    };
                    items.Add(item);
                    int selfId = item.Id;
                    foreach (var c in p.Children)
                        add(new List<SqlPlanProp> { c }, selfId, level + 1, true);
                }
            };
            add(props, -1, 0, false);
            // 直系子项收集
            foreach (var i in items) i.Children = items.Where(x => x.Parent == i.Id).Select(x => x.Id).ToList();
            return items;
        }

        private void Refilter()
        {
            var src = new List<Item>(_full);
            // 排序（recursiveSort 语义：父级排序后子项跟随）
            Func<Item, Item> parentOf = i => i.Parent >= 0 ? src.FirstOrDefault(x => x.Id == i.Parent) : null;
            var roots = src.Where(i => i.Parent == -1).ToList();
            Comparison<Item> cmp = (a, b) =>
            {
                if (_sortMode == 1) return string.CompareOrdinal(a.Name, b.Name);
                if (_sortMode == 2) return string.CompareOrdinal(b.Name, a.Name);
                if (a.DisplayOrder != b.DisplayOrder) return a.DisplayOrder.CompareTo(b.DisplayOrder);
                return a.Tie.CompareTo(b.Tie);   // 稳定等价：Tie 次序=STS 袋插入序（arr.Sort 前已按插入序构建，Tie 相同即保持原序）
            };
            var sorted = new List<Item>();
            Action<List<Item>> rec = null;
            rec = list =>
            {
                var arr = new List<Item>(list);
                arr.Sort(cmp);
                foreach (var i in arr)
                {
                    sorted.Add(i);
                    rec(src.Where(x => x.Parent == i.Id).ToList());
                }
            };
            rec(roots);
            // 筛选（命中+父链保留）
            string q = (_filter.Text ?? "").Trim();
            if (q.Length > 0)
            {
                var keep = new HashSet<int>();
                foreach (var i in sorted)
                    if ((i.Name ?? "").IndexOf(q, StringComparison.Ordinal) >= 0 || (i.Value ?? "").IndexOf(q, StringComparison.Ordinal) >= 0)
                        keep.Add(i.Id);
                var keepWithParents = new HashSet<int>(keep);
                foreach (var id in keep)
                {
                    var cur = src.FirstOrDefault(x => x.Id == id);
                    while (cur != null && cur.Parent >= 0)
                    {
                        keepWithParents.Add(cur.Parent);
                        cur = src.FirstOrDefault(x => x.Id == cur.Parent);
                    }
                }
                sorted = sorted.Where(i => keepWithParents.Contains(i.Id)).ToList();
                foreach (var i in sorted) if (i.Children.Count > 0) _expanded.Add(i.Id);
            }
            _items = sorted;
            RenderRows();
        }

        private void RenderRows()
        {
            _list.Items.Clear();
            var byId = _items.ToDictionary(i => i.Id);
            var visible = new HashSet<int>();
            foreach (var i in _items)
            {
                bool show = true;
                var cur = i;
                while (cur.Parent >= 0)
                {
                    var par = byId.TryGetValue(cur.Parent, out var p) ? p : null;
                    if (par == null || !_expanded.Contains(par.Id)) { show = false; break; }
                    cur = par;
                }
                if (show) visible.Add(i.Id);
            }
            foreach (var i in _items.Where(x => visible.Contains(x.Id)))
            {
                var isGroup = i.Children.Count > 0;
                bool open = _expanded.Contains(i.Id);
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var nameHost = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8 + i.Level * 16, 1, 4, 1) };
                if (isGroup)
                {
                    var chev = new TextBlock
                    {
                        Text = open ? "▾" : "▸", FontSize = 10, Width = 16, Foreground = WpfToken.TextPrimary,
                        Cursor = Cursors.Hand,
                    };
                    int id = i.Id;
                    chev.MouseLeftButtonUp += (s, e) =>
                    {
                        if (_expanded.Contains(id)) _expanded.Remove(id); else _expanded.Add(id);
                        Refilter();
                    };
                    nameHost.Children.Add(chev);
                }
                else if (i.Level > 0) nameHost.Children.Add(new Border { Width = 16 });
                nameHost.Children.Add(new TextBlock
                {
                    Text = i.Name, FontSize = 11.5, Foreground = WpfToken.TextPrimary,
                    FontWeight = isGroup ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = i.Name,
                });
                var valHost = new DockPanel { Margin = new Thickness(4, 1, 8, 1), LastChildFill = true };
                if (!string.IsNullOrEmpty(i.Value))
                {
                    var more = new Border
                    {
                        Width = 18, Height = 16, Background = Brushes.Transparent, Cursor = Cursors.Hand,
                        ToolTip = "View full value of " + i.Name, Opacity = 0,
                        Child = new TextBlock { Text = "…", FontSize = 11, Foreground = WpfToken.TextSecondary, HorizontalAlignment = HorizontalAlignment.Center },
                    };
                    string captured = i.Value, capturedName = i.Name;
                    more.MouseLeftButtonUp += (s, e) => ShowFullValue(capturedName, captured);
                    DockPanel.SetDock(more, Dock.Right);
                    valHost.Children.Add(more);
                    row.MouseEnter += (s, e) => more.Opacity = 1;
                    row.MouseLeave += (s, e) => more.Opacity = 0;
                }
                valHost.Children.Add(new TextBlock
                {
                    Text = i.Value, FontFamily = SqlPlanStatementView.MonoFont, FontSize = 11,
                    Foreground = WpfToken.TextPrimary, TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = i.Value,
                });
                Grid.SetColumn(nameHost, 0); Grid.SetColumn(valHost, 1);
                row.Children.Add(nameHost); row.Children.Add(valHost);
                row.Background = Brushes.Transparent;
                if (isGroup) row.Background = WpfToken.RecommendBg;
                _list.Items.Add(row);
            }
        }

        private void ShowFullValue(string name, string value)
        {
            var box = new TextBox
            {
                Text = value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                FontFamily = SqlPlanStatementView.MonoFont, FontSize = 11.5,
                MaxWidth = 560, MaxHeight = 420,
            };
            var host = new Border
            {
                Child = box, Background = WpfToken.CardBg, BorderBrush = WpfToken.CardBorder,
                BorderThickness = new Thickness(1), Padding = new Thickness(8),
            };
            _valuePopup.Child = host;
            _valuePopup.IsOpen = true;
        }

        internal bool GuiTestScrollBarStyled
        {
            get { return _sv.Resources[typeof(ScrollBar)] is Style; }
        }

        internal string GuiTestDump()
        {
            var sb = new StringBuilder();
            sb.AppendLine(_nameRow.Text);
            var byId = _items.ToDictionary(i => i.Id);
            foreach (var i in _items)
            {
                bool show = true;
                var cur = i;
                while (cur.Parent >= 0)
                {
                    if (!byId.TryGetValue(cur.Parent, out var p) || !_expanded.Contains(p.Id)) { show = false; break; }
                    cur = p;
                }
                if (show) sb.Append(new string(' ', i.Level * 2)).Append(i.Name).Append(": ").AppendLine(i.Value);
            }
            return sb.ToString();
        }
    }
}

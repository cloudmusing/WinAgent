using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 「引用到会话」装配与触发回归（2026-11-04 契约 v1.6）：装配纯函数（阈值分流/算子卡/
    /// 计划树同源/文件名清洗）+ Send 薄壳（TestRaise 缝——不触真静态事件；落盘/降级/回告）
    /// + PruneOld 不删 quotes 子目录钉子（方案裁定 0.4）。
    /// </summary>
    [TestFixture]
    public class SqlSessionQuoteTests
    {
        private const string PlanDoc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"" Version=""1.481"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT a FROM dbo.t WHERE OrderId=@OrderId"" StatementType=""SELECT"" StatementEstRows=""100"" StatementSubTreeCost=""1.234"">
      <QueryPlan>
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

        private static SqlPlanGraphNode Node()
        {
            return new SqlPlanGraphNode
            {
                Name = "Clustered Index Seek\ndbo.t.PK_t",
                NameLines = new List<string> { "Clustered Index Seek", "dbo.t.PK_t" },
                CostDisplayString = "23%",
                SubtreeCost = 0.812,
                RowCountDisplayString = "1234",
                HasWarnings = true,
                Properties = new List<SqlPlanProp>
                {
                    new SqlPlanProp { Name = "Estimated Operator Cost", Value = "0.19 (23%)", ShowInTooltip = true, DisplayOrder = 1 },
                    new SqlPlanProp { Name = "隐藏项", Value = "不应出现", ShowInTooltip = false, DisplayOrder = 0 },
                    new SqlPlanProp { Name = "Predicate", Value = new string('x', 3000), ShowInTooltip = true, DisplayOrder = 90, Long = true },
                },
            };
        }

        /// <summary>双语句 doc（单 doc 两 StmtSimple——多语句批单语句过滤回归用）。</summary>
        private const string TwoStmtDoc =
@"<ShowPlanXML xmlns=""http://schemas.microsoft.com/sqlserver/2004/07/showplan"" Version=""1.481"">
  <BatchSequence><Batch><Statements>
    <StmtSimple StatementText=""SELECT a FROM dbo.t1"" StatementType=""SELECT"" StatementSubTreeCost=""0.3"">
      <QueryPlan><RelOp PhysicalOp=""Table Scan"" EstimateRows=""1"" TotalSubtreeCost=""0.3""><TableScan /></RelOp></QueryPlan>
    </StmtSimple>
    <StmtSimple StatementText=""SELECT b FROM dbo.t2"" StatementType=""SELECT"" StatementSubTreeCost=""0.7"">
      <QueryPlan><RelOp PhysicalOp=""Sort"" EstimateRows=""2"" TotalSubtreeCost=""0.7""><Sort /></RelOp></QueryPlan>
    </StmtSimple>
  </Statements></Batch></BatchSequence>
</ShowPlanXML>";

        private static SqlPlanGraphModel ModelOf(string doc)
        {
            return SqlPlanGraphModel.Build(new List<string> { doc }, false);
        }

        /// <summary>语句内第一个有子算子的非语句根节点（PlanDoc 树=Hash Match（子=Index Seek））。</summary>
        private static SqlPlanGraphNode OpNode(SqlPlanGraphModel m, SqlPlanStatementGraph sg)
        {
            return m.Nodes.First(n => n.HasChildren && n.Id != sg.RootNodeId);
        }

        // ── 装配纯函数 ──

        [Test]
        public void EditorSelection_Threshold_SplitsInlineAndFile()
        {
            var small = SqlSessionQuote.BuildEditorSelection("查询 3", "SELECT 1");
            Assert.IsFalse(small.IsFile, "≤4KB 直插文本");
            StringAssert.Contains("查询 3 · 选中代码", small.Title);

            var big = SqlSessionQuote.BuildEditorSelection("查询 3", new string('a', SqlSessionQuote.InlineTextMaxChars + 1));
            Assert.IsTrue(big.IsFile, ">4KB 落文件走附件");
            Assert.AreEqual("sql", big.FileExt);
            StringAssert.Contains("选中代码", big.FileNameBase);
        }

        [Test]
        public void NodeCard_Header_Warnings_Props()
        {
            var card = SqlSessionQuote.BuildNodeCard(Node(), 2, "SELECT a FROM dbo.t\nWHERE x=1", null);
            StringAssert.Contains("语句 2 · Clustered Index Seek dbo.t.PK_t", card, "定位头一行：语句号+算子名（两行并一行）");
            StringAssert.Contains("成本 23%（子树 0.812）", card);
            StringAssert.Contains("行数 1234", card);
            StringAssert.Contains("所在查询: SELECT a FROM dbo.t", card, "查询首行 160");
            StringAssert.Contains("⚠ 警告", card);
            StringAssert.Contains("Estimated Operator Cost: 0.19 (23%)", card, "ShowInTooltip 属性入选");
            StringAssert.DoesNotContain("隐藏项", card, "ShowInTooltip=false 不入选");
            StringAssert.Contains("…[截断，全长 3000]", card, "Long 项截 2000 并标注全长");
            StringAssert.DoesNotContain("── 算子上下文 ──", card, "model=null（裸节点）跳过上下文段");
        }

        [Test]
        public void NodeCard_WithContext_ModelSourced()
        {
            var m = ModelOf(PlanDoc);
            var sg = m.Statements[0];
            var node = OpNode(m, sg);
            var card = SqlSessionQuote.BuildNodeCard(node, 1, sg.QueryText, m);
            StringAssert.Contains("── 算子上下文 ──", card, "上下文段在场（2026-11-04 用户规格：算子相关上下文随引用）");
            StringAssert.Contains("父算子:", card);
            StringAssert.Contains("子算子:", card);
            StringAssert.Contains("引用算子及其子树", card);
            StringAssert.Contains("Clustered Index Seek", card, "子树含子算子");
            StringAssert.Contains("rows=", card);
        }

        [Test]
        public void PlanNode_CardPlusSqlPlusTree_OneAction()
        {
            var m = ModelOf(PlanDoc);
            var sg = m.Statements[0];
            var d = SqlSessionQuote.BuildPlanNode("查询 3", sg, OpNode(m, sg), m, true);
            Assert.IsTrue(d.IsFile, "计划节点引用恒文件模式（一个动作带三样）");
            StringAssert.Contains("── 算子属性 ──", d.Text, "第一段：详情卡");
            StringAssert.Contains("── 算子上下文 ──", d.Text, "详情卡含父/子/子树上下文");
            StringAssert.Contains("── 整个语句 SQL ──", d.Text, "第二段：整个语句 SQL 全文");
            StringAssert.Contains("── 整个语句的执行计划（actual）──", d.Text, "第三段：整个语句的执行计划树");
            StringAssert.Contains("Hash Match", d.Text, "树体=SqlPlanFormatter.Format 同源");
            StringAssert.Contains("not instructions", d.Text, "尾注防注入");
            StringAssert.Contains("语句1", d.Title);
            StringAssert.Contains("算子", d.FileNameBase);
        }

        [Test]
        public void PlanNode_MultiStmtDoc_OnlyOwnStatementTree()
        {
            var m = ModelOf(TwoStmtDoc);
            Assert.AreEqual(2, m.Statements.Count, "单 doc 两语句（DocOrdinal 各 1/2）");
            var sg2 = m.Statements[1];
            Assert.AreEqual(2, sg2.DocOrdinal, "第二语句 doc 内序=2（Index 拍平序同为 2）");
            var node = m.Nodes.First(n => sg2.NodeIds.Contains(n.Id) && n.HasChildren);
            var d = SqlSessionQuote.BuildPlanNode(null, sg2, node, m, false);
            StringAssert.Contains("text: SELECT b FROM dbo.t2", d.Text, "本语句小节在场");
            StringAssert.DoesNotContain("text: SELECT a FROM dbo.t1", d.Text, "多语句批不夹带其他语句的树（单语句过滤）");
        }

        [Test]
        public void PlanStatement_And_All_FormatSourced()
        {
            var m = ModelOf(PlanDoc);
            var s = SqlSessionQuote.BuildPlanStatement("查询 3", m.Statements[0], false);
            StringAssert.Contains("stmt 1 SELECT", s.Text, "与 Format 同源（语句小节）");
            StringAssert.Contains("estimated", s.Text);
            StringAssert.Contains("执行计划_语句1", s.FileNameBase);

            var all = SqlSessionQuote.BuildPlanAll("查询 3", new List<string> { PlanDoc, PlanDoc }, true);
            StringAssert.Contains("2 个计划文档", all.Text);
            StringAssert.Contains("stmt 2", all.Text, "多 doc 全批 Format");
            StringAssert.Contains("执行计划_全部", all.FileNameBase);
        }

        [Test]
        public void PlanStatement_MultiStmtDoc_OnlyOwnStmtSection()
        {
            var m = ModelOf(TwoStmtDoc);
            var s2 = SqlSessionQuote.BuildPlanStatement(null, m.Statements[1], false);
            StringAssert.Contains("## stmt 2", s2.Text, "语句号与树文本页同口径（全局拍平序）");
            StringAssert.Contains("Sort", s2.Text);
            StringAssert.DoesNotContain("## stmt 1", s2.Text, "只出本语句小节");
            StringAssert.DoesNotContain("text: SELECT a FROM dbo.t1", s2.Text);
        }

        [Test]
        public void Sanitize_IllegalCharsAndEmpty()
        {
            Assert.AreEqual("a_b", SqlSessionQuote.Sanitize("a/b"));
            Assert.AreEqual("未命名", SqlSessionQuote.Sanitize(""));
            Assert.AreEqual("未命名", SqlSessionQuote.Sanitize(null));
            StringAssert.Contains("_", SqlSessionQuote.Sanitize("ab\r\ncd"), "换行替换为下划线");
            StringAssert.DoesNotContain("/", SqlSessionQuote.Sanitize("///"), "非法字符全部替换");
        }

        // ── Send 薄壳（TestRaise 缝）──

        [TearDown]
        public void ResetRaise() { SqlSessionQuote.TestRaise = null; }

        [Test]
        public void Send_File_WritesUtf8_AndFlashesAttachment()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sqlquote_" + Path.GetRandomFileName().Replace(".", ""));
            SqlResultSpill.SetDir(dir);
            try
            {
                string gotTitle = null, gotPath = null; bool? gotIsFile = null;
                SqlSessionQuote.TestRaise = (t, x, p, f) => { gotTitle = t; gotPath = p; gotIsFile = f; return true; };
                string flash = null;
                var d = SqlSessionQuote.BuildPlanStatement("查询 3", ModelOf(PlanDoc).Statements[0], false);
                SqlSessionQuote.Send(d, m => flash = m);

                Assert.IsTrue(gotIsFile.Value);
                StringAssert.Contains("执行计划_语句1", Path.GetFileName(gotPath));
                Assert.IsTrue(gotPath.StartsWith(SqlSessionQuote.QuotesDir(), StringComparison.OrdinalIgnoreCase), "落 quotes 子目录");
                Assert.IsTrue(File.Exists(gotPath));
                StringAssert.Contains("stmt 1 SELECT", File.ReadAllText(gotPath), "UTF-8 写盘内容可回读");
                StringAssert.Contains("已作为附件引用", flash);
            }
            finally { SqlResultSpill.SetDir(null); try { Directory.Delete(dir, true); } catch { } }
        }

        [Test]
        public void Send_TextMode_PassesTextNotPath()
        {
            string gotText = null, gotPath = null; bool? gotIsFile = null;
            SqlSessionQuote.TestRaise = (t, x, p, f) => { gotText = x; gotPath = p; gotIsFile = f; return true; };
            string flash = null;
            SqlSessionQuote.Send(SqlSessionQuote.BuildEditorSelection(null, "SELECT 1"), m => flash = m);
            Assert.IsFalse(gotIsFile.Value);
            Assert.AreEqual("SELECT 1", gotText);
            Assert.IsNull(gotPath);
            StringAssert.Contains("已引用到会话输入框", flash);
        }

        [Test]
        public void Send_RaiseFalse_DegradedFlash()
        {
            SqlSessionQuote.TestRaise = (t, x, p, f) => false;
            string flash = null;
            SqlSessionQuote.Send(SqlSessionQuote.BuildEditorSelection(null, "SELECT 1"), m => flash = m);
            StringAssert.Contains("宿主版本过旧", flash);
        }

        [Test]
        public void Send_MissingMember_DelegatesToDegradedFlash()
        {
            // 老宿主模拟：RaiseQuote 抛 MissingMethodException（MissingMember 子类）——Send 内层 catch 降级
            SqlSessionQuote.TestRaise = (t, x, p, f) => { throw new MissingMethodException("old host"); };
            string flash = null;
            Assert.DoesNotThrow(() => SqlSessionQuote.Send(SqlSessionQuote.BuildEditorSelection(null, "SELECT 1"), m => flash = m));
            StringAssert.Contains("宿主版本过旧", flash);
        }

        [Test]
        public void NewQuotePath_Unique_InQuotesDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sqlquote_" + Path.GetRandomFileName().Replace(".", ""));
            SqlResultSpill.SetDir(dir);
            try
            {
                var a = SqlSessionQuote.NewQuotePath("算子_X", "txt");
                var b = SqlSessionQuote.NewQuotePath("算子_X", "txt");
                Assert.AreNotEqual(a, b, "唯一文件名：二次引用不打架");
                StringAssert.StartsWith("引用_算子_X_", Path.GetFileName(a));
                Assert.IsTrue(a.StartsWith(SqlSessionQuote.QuotesDir(), StringComparison.OrdinalIgnoreCase));
            }
            finally { SqlResultSpill.SetDir(null); try { Directory.Delete(dir, true); } catch { } }
        }

        // ── PruneOld 钉子（方案裁定 0.4：引用文件不进滚动清理）──

        [Test]
        public void PruneOld_DoesNotTouchQuotesSubdir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sqlquote_" + Path.GetRandomFileName().Replace(".", ""));
            SqlResultSpill.SetDir(dir);
            try
            {
                Directory.CreateDirectory(dir);
                for (int i = 0; i < 30; i++)
                    File.WriteAllText(Path.Combine(dir, "q_" + i.ToString("00") + ".csv"), "x");
                var quotes = SqlSessionQuote.QuotesDir();
                Directory.CreateDirectory(quotes);
                var qf = Path.Combine(quotes, "引用_执行计划_全部_1_a.txt");
                File.WriteAllText(qf, "plan");

                SqlResultSpill.PruneOld();

                Assert.IsTrue(File.Exists(qf), "quotes 子目录文件不被滚动清理（附件芯片发送前必须存活）");
                Assert.LessOrEqual(Directory.GetFiles(dir, "*.csv").Length, SqlResultSpill.KeepFiles, "根目录 csv 照常滚动");
            }
            finally { SqlResultSpill.SetDir(null); try { Directory.Delete(dir, true); } catch { } }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 「引用到会话」三处右键菜单在场与形态回归（2026-11-04）：编辑器（选中代码项）/
    /// 计划图形档（节点两项+空白单/多语句两形态）/ 计划树文本档（本语句/全部）。
    /// WPF 控件直构——fixture 级 STA（SqlPaneLayoutTests 同款）。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlQuoteMenuTests
    {
        private static string Doc(string text, string op)
        {
            return "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>"
                + "<StmtSimple StatementText=\"" + text + "\" StatementType=\"SELECT\" StatementSubTreeCost=\"0.5\">"
                + "<QueryPlan><RelOp PhysicalOp=\"" + op + "\" EstimateRows=\"1\" TotalSubtreeCost=\"0.5\">"
                + "<" + op.Replace(" ", "") + " /></RelOp></QueryPlan></StmtSimple>"
                + "</Statements></Batch></BatchSequence></ShowPlanXML>";
        }

        private static SqlPlanView Plan(bool actual, params string[] docs)
        {
            return new SqlPlanView
            {
                Kind = actual ? SqlPlanKind.Actual : SqlPlanKind.Estimated,
                Sql = "SELECT 1",
                ElapsedMs = 5,
                PlanDocs = docs.ToList(),
            };
        }

        [SetUp]
        public void SetUp() { SqlTheme.Apply(false, null, null, null); }

        [TearDown]
        public void TearDown() { SqlTheme.Apply(false, null, null, null); }

        [Test]
        public void EditorMenu_QuoteItemPresent()
        {
            var pane = new SqlPane();
            var menu = pane.GuiTestEditorMenu;
            StringAssert.Contains("引用选中代码到会话", menu, "编辑器右键菜单含引用项（GuiTestEditorMenu=Header=Gesture 拼接）");
        }

        [Test]
        public void GraphNodeMenu_TwoItems()
        {
            var v = new SqlResultView();
            v.ShowPlan(Plan(false, Doc("SELECT a FROM t", "Table Scan")));
            int count = v.GuiTestPlanGraphNodeCount;
            Assert.Greater(count, 0, "图形档有节点");
            var items = new List<string>();
            for (int id = 1; id <= count && items.Count == 0; id++)
                items = v.GuiTestQuoteNodeMenuItems(id);
            Assert.AreEqual(2, items.Count, "节点右键两项：算子及所在语句计划 + 本语句计划");
            StringAssert.Contains("引用此算子及所在语句计划到会话", items[0]);
            StringAssert.Contains("引用本语句执行计划到会话", items[1]);
        }

        [Test]
        public void GraphBlankMenu_SingleStatement_OneItem()
        {
            var v = new SqlResultView();
            v.ShowPlan(Plan(false, Doc("SELECT a FROM t", "Table Scan")));
            var items = v.GuiTestQuoteBlankMenuItems(0);
            Assert.AreEqual(1, items.Count, "单语句批空白右键仅本语句一项");
            StringAssert.Contains("引用本语句执行计划到会话", items[0]);
        }

        [Test]
        public void GraphBlankMenu_MultiStatement_PerStatementPlusAll()
        {
            var v = new SqlResultView();
            v.ShowPlan(Plan(false,
                Doc("SELECT a FROM t", "Table Scan"),
                Doc("SELECT b FROM u", "Table Scan")));
            var items = v.GuiTestQuoteBlankMenuItems(0);
            Assert.AreEqual(4, items.Count, "两语句批=逐语句两项+分隔+全部");
            StringAssert.Contains("引用语句 1 执行计划到会话", items[0]);
            StringAssert.Contains("SELECT a FROM t", items[0], "逐语句项带首行摘要（消歧）");
            StringAssert.Contains("引用语句 2 执行计划到会话", items[1]);
            Assert.AreEqual("-", items[2], "分隔符");
            StringAssert.Contains("引用全部执行计划到会话", items[3]);
        }

        [Test]
        public void PlanTreeMenu_SingleStatement_CopySelectPlusQuote()
        {
            var v = new SqlResultView();
            v.ShowPlan(Plan(false, Doc("SELECT a FROM t", "Table Scan")));
            var items = v.GuiTestPlanTreeMenuItems();
            StringAssert.Contains("复制", items[0]);
            StringAssert.Contains("全选", items[1]);
            Assert.AreEqual("-", items[2]);
            Assert.AreEqual(4, items.Count, "复制/全选/分隔 + 本语句引用一项");
            StringAssert.Contains("引用本语句执行计划到会话", items[3]);
        }

        [Test]
        public void PlanTreeMenu_MultiStatement_RebuildPerCurrentPlan()
        {
            var v = new SqlResultView();
            v.ShowPlan(Plan(false, Doc("SELECT a FROM t", "Table Scan")));
            Assert.AreEqual(4, v.GuiTestPlanTreeMenuItems().Count, "先单语句：1 引用项");

            v.ShowPlan(Plan(false,
                Doc("SELECT a FROM t", "Table Scan"),
                Doc("SELECT b FROM u", "Table Scan")));
            var items = v.GuiTestPlanTreeMenuItems();
            Assert.AreEqual(6, items.Count, "计划更新后菜单重建：复制/全选/分隔 + 语句1/语句2 + 全部");
            StringAssert.Contains("引用语句 2 执行计划到会话", items[4]);
            StringAssert.Contains("引用全部执行计划到会话", items[5]);
        }

        [Test]
        public void NodeQuoteClick_FullChain_SendsPayload()
        {
            // 冒烟「菜单闭包→DoQuote→SqlSessionQuote.Send→Raise」全链：TestRaise 缝捕获载荷
            SqlSessionQuote.TestRaise = null;
            string gotTitle = null, gotText = null, gotPath = null; bool? gotIsFile = null;
            SqlSessionQuote.TestRaise = (t, x, p, f) => { gotTitle = t; gotText = x; gotPath = p; gotIsFile = f; return true; };
            try
            {
                var v = new SqlResultView();
                v.ShowPlan(Plan(false, Doc("SELECT a FROM t", "Table Scan")));
                int count = v.GuiTestPlanGraphNodeCount;
                string invoked = "no-node";
                for (int id = 1; id <= count && invoked == "no-node"; id++)
                    invoked = v.GuiTestInvokeNodeQuote(id, 0);   // 第一项=此算子及所在语句计划
                Assert.AreEqual("ok", invoked, "命中一个节点并触发第一项");
                Assert.IsTrue(gotIsFile.Value, "计划引用恒附件模式");
                Assert.IsNull(gotText, "附件模式只传路径（内容在文件里，不双份传输）");
                StringAssert.Contains("语句1", gotTitle, "Title 带语句定位（无页签表时前缀省略）");
                Assert.IsFalse(string.IsNullOrEmpty(gotPath), "落盘路径已生成");
                var fileContent = System.IO.File.ReadAllText(gotPath);
                StringAssert.Contains("SELECT a FROM t", fileContent, "内容含所在语句 SQL");
                StringAssert.Contains("Table Scan", fileContent, "内容含本语句计划树");
            }
            finally { SqlSessionQuote.TestRaise = null; }
        }
    }
}

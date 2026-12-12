using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// S2（v4 §2）回归：计划通道（专用 _planVersion 键+版本闸——评审架构 P1 防僵尸计划）、
    /// 计划页存续（Show 全量重建后重挂——评审 UI P0 裁定=保留）、导出拆文件纯逻辑、主题。
    /// </summary>
    [TestFixture]
    public class SqlPlanViewTests
    {
        [SetUp]
        public void SetUp()
        {
            SqlPaneState.Default.Reset();
            SqlPaneState.Default.TestMarkConnected("srv", "db", "user");
        }

        [TearDown]
        public void TearDown()
        {
            SqlPaneState.Default.TestPlanBatch = null;
            SqlPaneState.Default.Reset();
        }

        private static PlanBatchOutcome Ok() { return new PlanBatchOutcome { Ok = true }; }
        private static PlanBatchOutcome EstProbe() { return new PlanBatchOutcome { Ok = true, SawPlanSet = true }; }

        private static PlanBatchOutcome UserWithDoc()
        {
            var u = EstProbe();
            u.PlanDocs.Add("<ShowPlanXML><a/></ShowPlanXML>");
            return u;
        }

        [Test]
        public async Task PlanChannel_BumpsPlanVersion_RegardlessOfQuiet()
        {
            // 循环剧本：ON→probe→user(带文档)→OFF，重复供多次抓取
            int i = 0;
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) =>
            {
                var k = i++ % 4;
                return k == 0 ? Ok() : k == 1 ? EstProbe() : k == 2 ? UserWithDoc() : Ok();
            };
            var st = SqlPaneState.Default;

            int pv0 = st.PlanVersion;
            await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.AreEqual(pv0 + 1, st.PlanVersion, "quiet 抓取也写计划通道（专用键与 quiet 正交）");
            var plan = st.LastPlan;
            Assert.IsNotNull(plan);
            Assert.AreEqual(SqlPlanKind.Estimated, plan.Kind);
            Assert.AreEqual(1, plan.PlanDocs.Count);

            int pv1 = st.PlanVersion;
            await st.CapturePlanAsync("SELECT 2", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: false);
            Assert.AreEqual(pv1 + 1, st.PlanVersion, "quiet:false 同样推进");
        }

        [Test]
        public async Task PlanChannel_NoDocNoSuspect_NoWrite()
        {
            var seq = new List<Func<PlanBatchOutcome>> { () => Ok(), () => EstProbe(),
                () => new PlanBatchOutcome { Ok = true, SawPlanSet = true }, () => Ok() };   // 用户批无文档无绊线
            int i = 0;
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) => seq[i++]();
            var st = SqlPaneState.Default;
            int pv0 = st.PlanVersion;
            await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.AreEqual(pv0, st.PlanVersion, "无计划无绊线不写（防空计划页闪现）");
            Assert.IsNull(st.LastPlan);
        }

        [Test]
        public async Task PlanChannel_ResetClearsAndBumps()
        {
            var seq = new List<Func<PlanBatchOutcome>> { () => Ok(), () => EstProbe(), () => UserWithDoc(), () => Ok() };
            int i = 0;
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) => seq[i++]();
            var st = SqlPaneState.Default;
            await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.IsNotNull(st.LastPlan);

            int pv = st.PlanVersion;
            st.Reset();
            Assert.AreEqual(pv + 1, st.PlanVersion, "Reset 推进计划版本（防僵尸计划刷进重开面板）");
            Assert.IsNull(st.LastPlan);
        }

        [Test]
        public async Task PlanChannel_MidCaptureReset_NoZombiePlan()
        {
            var st = SqlPaneState.Default;
            var seq = new List<Func<PlanBatchOutcome>>
            {
                () => Ok(),
                () => EstProbe(),
                () => { st.TestBumpVersion(); return UserWithDoc(); },   // 用户批返回瞬间 Reset 发生
                () => Ok(),
            };
            int i = 0;
            st.TestPlanBatch = (sql, t, ct) => seq[i++]();
            await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.IsNull(st.LastPlan, "版本闸：Reset 在途发生→不回写僵尸计划（评审架构 P1）");
        }

        [Test]
        public async Task SnapshotCarriesPlanVersion()
        {
            var seq = new List<Func<PlanBatchOutcome>> { () => Ok(), () => EstProbe(), () => UserWithDoc(), () => Ok() };
            int i = 0;
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) => seq[i++]();
            var st = SqlPaneState.Default;
            int pv0 = st.Snapshot().PlanVersion;
            await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.AreEqual(pv0 + 1, st.Snapshot().PlanVersion, "快照携带 PlanVersion（面板拉模型判变化）");
        }

        // ── 导出拆文件纯逻辑 ──

        [Test]
        public void ExportFiles_SingleDoc_OriginalPath()
        {
            var files = SqlResultView.BuildPlanExportFiles(@"C:\tmp\plan.sqlplan", new List<string> { "<a/>" });
            Assert.AreEqual(1, files.Count);
            Assert.AreEqual(@"C:\tmp\plan.sqlplan", files[0].Key);
            Assert.AreEqual("<a/>", files[0].Value);
        }

        [Test]
        public void ExportFiles_MultiDocs_SplitNumbered()
        {
            var files = SqlResultView.BuildPlanExportFiles(@"C:\tmp\plan.sqlplan", new List<string> { "<a/>", "<b/>", "<c/>" });
            Assert.AreEqual(3, files.Count);
            Assert.AreEqual(@"C:\tmp\plan_1.sqlplan", files[0].Key, "SSMS 单文件单根——不拼接，逐文档");
            Assert.AreEqual(@"C:\tmp\plan_2.sqlplan", files[1].Key);
            Assert.AreEqual(@"C:\tmp\plan_3.sqlplan", files[2].Key);
            Assert.AreEqual("<b/>", files[1].Value);
        }
    }

    /// <summary>S2 UI 面（STA）：计划页存续裁定（Show 重建后重挂）+主题接入+内容填充。</summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPlanViewUiTests
    {
        private static SqlBatchResult OkResult()
        {
            var set = new SqlResultSet { Columns = new List<string> { "a" }, Rows = new List<List<string>> { new List<string> { "1" } } };
            return new SqlBatchResult { Ok = true, Sets = new List<SqlResultSet> { set }, ElapsedMs = 5 };
        }

        private static SqlPlanView SamplePlan()
        {
            return new SqlPlanView
            {
                Kind = SqlPlanKind.Actual,
                Sql = "SELECT 1",
                ElapsedMs = 12,
                PlanDocs = new List<string>
                {
                    "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
                    "<StmtSimple StatementText=\"SELECT 1\" StatementType=\"SELECT\" StatementSubTreeCost=\"0.5\">" +
                    "<QueryPlan><RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"1\" TotalSubtreeCost=\"0.5\"><TableScan/></RelOp>" +
                    "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>",
                },
            };
        }

        [Test]
        public void PlanTab_SurvivesShowRebuild_AndThemeApplies()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            v.ShowPlan(SamplePlan());
            AssertPlanTab(v);

            v.Show(OkResult(), "SELECT 1");   // F5：Show 全量重建——计划页必须重挂存活（评审 UI P0）
            AssertPlanTab(v);

            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            v.ApplyTheme(true);
            AssertPlanTab(v);
        }

        private static void AssertPlanTab(SqlResultView v)
        {
            // 经 GuiTest 探针口径：计划页文本框存在且内容含树行
            var box = FindPlanBox(v);
            Assert.IsNotNull(box, "计划页在场");
            StringAssert.Contains("Table Scan rows=1 cost=0.5 (100.0%)", box.Text);
            StringAssert.Contains("// plan actual", box.Text);
        }

        // ── 2026-11-03「实际执行计划默认也要显示图形视图，当前实际视图无法正确显示」──

        [Test]
        public void ActualPlan_DefaultsGraph_AndRebuildReattachesGraph()
        {
            SqlTheme.Apply(false, null, null, null);
            try
            {
                var v = new SqlResultView();
                v.ShowPlan(ActualPlan());
                AssertGraphDefault(v, "首次实际计划");

                // 含实际计划执行（SqlPane.ExecuteWithPlanAsync）：Show 全量重建页签后 ShowPlan 重挂
                v.Show(OkResult(), "SELECT 1");
                v.ShowPlan(ActualPlan());
                AssertGraphDefault(v, "Show 重建后重挂");

                // 预估→实际档位切换（计划页存续，不重建）：此前用户手动切到树文本也要回到图形默认
                var est = SamplePlan();
                est.Kind = SqlPlanKind.Estimated;
                v.ShowPlan(est);
                v.GuiTestSetPlanGraphMode(false);
                Assert.IsTrue(v.GuiTestPlanTreeVisible, "手动切到树文本");
                v.ShowPlan(ActualPlan());
                AssertGraphDefault(v, "预估→实际档位切换");
            }
            finally { SqlTheme.Apply(false, null, null, null); }
        }

        private static SqlPlanView ActualPlan()
        {
            return new SqlPlanView
            {
                Kind = SqlPlanKind.Actual,
                Sql = "SELECT 1",
                ElapsedMs = 12,
                PlanDocs = new List<string>
                {
                    "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
                    "<StmtSimple StatementText=\"SELECT 1\" StatementType=\"SELECT\" StatementSubTreeCost=\"0.5\">" +
                    "<QueryPlan><RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"1\" TotalSubtreeCost=\"0.5\">" +
                    "<RunTimeInformation><RunTimeCountersPerThread Thread=\"0\" ActualRows=\"3\" ActualRowsRead=\"3\" ActualElapsedms=\"1\" ActualCPUms=\"0\" /></RunTimeInformation>" +
                    "<TableScan /></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>",
                },
            };
        }

        private static void AssertGraphDefault(SqlResultView v, string phase)
        {
            Assert.IsTrue(v.GuiTestPlanGraphVisible, phase + "：图形档可见");
            Assert.IsFalse(v.GuiTestPlanTreeVisible, phase + "：树文本档收起");
            Assert.AreEqual("▤ 树", v.GuiTestPlanToggleText, phase + "：切换钮指向树");
            Assert.IsTrue(v.GuiTestPlanGraphAttached, phase + "：图形控件挂在当前计划页");
            Assert.Greater(v.GuiTestPlanGraphNodeCount, 0, phase + "：图形有节点");
        }

        private static System.Windows.Controls.TextBox FindPlanBox(System.Windows.Controls.Grid root)
        {
            return FindTextBox(root);
        }

        private static System.Windows.Controls.TextBox FindTextBox(System.Windows.DependencyObject o)
        {
            if (o is System.Windows.Controls.TextBox tb)
            {
                var t = tb.Text ?? "";
                if (t.Contains("// plan ")) return tb;
            }
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(o);
            for (int i = 0; i < n; i++)
            {
                var r = FindTextBox(System.Windows.Media.VisualTreeHelper.GetChild(o, i));
                if (r != null) return r;
            }
            return null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 实际计划同批组合回退回归（2026-10-26 用户实录二连：标准跨批探针观测列名=[probe]=计划集
    /// 未随批返回——组合模式把 SET 与用户语句拼单批，绕开跨批附着差异）。
    /// </summary>
    [TestFixture]
    public class SqlPlanCombinedFallbackTests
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

        /// <summary>用户实录形态：标准探针只见 [probe]（无计划集）→ 组合探针（同批 SET+SELECT）成功 → 用户批走组合单批。</summary>
        [Test]
        public async Task StandardProbeFails_CombinedProbeRescues_UserBatchCombined()
        {
            var sent = new List<string>();
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) =>
            {
                sent.Add(sql);
                if (sql == "SET STATISTICS XML ON") return Ok();                       // ① 独立 ON
                if (sql == SqlPaneState.ProbeSql)                                      // ② 标准探针：实录形态（只有语句集）
                    return new PlanBatchOutcome
                    {
                        Ok = true,
                        SawPlanSet = false,
                        SawProbeColumn = true,
                        ObservedColumns = new List<string> { "probe" },
                    };
                if (sql.Contains("SET STATISTICS XML ON") && sql.Contains(SqlPaneState.ProbeSql))   // ③ 组合探针：双形态 ✓
                    return new PlanBatchOutcome
                    {
                        Ok = true,
                        SawPlanSet = true,
                        SawProbeColumn = true,
                        LearnedPlanColumn = "Microsoft SQL Server 2005 XML Showplan",
                    };
                if (sql.Contains("SET STATISTICS XML ON") && sql.Contains("UPDATE t"))  // ④ 用户批=组合单批
                {
                    var u = new PlanBatchOutcome { Ok = true, SawPlanSet = true };
                    u.PlanDocs.Add("<ShowPlanXML>actual</ShowPlanXML>");
                    return u;
                }
                return Ok();                                                           // ⑤ OFF
            };

            var res = await SqlPaneState.Default.CapturePlanAsync("UPDATE t SET x=1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);

            Assert.IsTrue(res.Ok, "组合回退救回——不再被实录形态拦下");
            Assert.AreEqual(1, res.PlanDocs.Count);
            Assert.AreEqual(5, sent.Count, "①独立ON ②标准探针 ③组合探针 ④组合用户批 ⑤OFF");
            StringAssert.StartsWith("SET STATISTICS XML ON;", sent[3], "用户批=SET 与语句拼单批（组合模式）");
            StringAssert.Contains("UPDATE t SET x=1", sent[3]);
            Assert.AreEqual("SET STATISTICS XML OFF", sent[4], "OFF 照发（若 ON 本未跨批生效则无害空操作）");
        }

        /// <summary>标准探针成功（正常环境）——零行为变化：组合模式不触发，用户批独立。</summary>
        [Test]
        public async Task StandardProbeOk_NoCombinedPath()
        {
            var sent = new List<string>();
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) =>
            {
                sent.Add(sql);
                if (sql == SqlPaneState.ProbeSql)
                    return new PlanBatchOutcome { Ok = true, SawPlanSet = true, SawProbeColumn = true };
                if (sql == "UPDATE t SET x=1")
                {
                    var u = new PlanBatchOutcome { Ok = true, SawPlanSet = true };
                    u.PlanDocs.Add("<ShowPlanXML/>");
                    return u;
                }
                return Ok();
            };
            var res = await SqlPaneState.Default.CapturePlanAsync("UPDATE t SET x=1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);
            Assert.IsTrue(res.Ok);
            Assert.AreEqual(4, sent.Count, "①ON ②探针 ③用户批（独立，无 SET 前缀）④OFF");
            Assert.AreEqual("UPDATE t SET x=1", sent[2]);
        }

        /// <summary>2026-11-03 实库实录：SQL Server 2019 对纯常量 "SELECT 1 AS probe" 不产出
        /// STATISTICS XML 计划集（同批/跨批皆然，SHOWPLAN_XML 正常）——探针必须带 TOP 1 才能逼出计划。
        /// 本用例模拟该服务器：只有含 TOP 的探针批才回“语句集+计划集”双形态。</summary>
        [Test]
        public async Task Probe_UsesTop1_ConstantOnlyProbeDoesNotEmitPlan()
        {
            var sent = new List<string>();
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) =>
            {
                sent.Add(sql);
                if (sql.Contains("probe"))
                {
                    bool emits = sql.IndexOf("TOP 1", StringComparison.OrdinalIgnoreCase) >= 0;
                    return new PlanBatchOutcome
                    {
                        Ok = true,
                        SawPlanSet = emits,
                        SawProbeColumn = true,
                        ObservedColumns = new List<string> { "probe" },
                    };
                }
                if (sql == "UPDATE t SET x=1")
                {
                    var u = new PlanBatchOutcome { Ok = true, SawPlanSet = true };
                    u.PlanDocs.Add("<ShowPlanXML/>");
                    return u;
                }
                return Ok();
            };

            var res = await SqlPaneState.Default.CapturePlanAsync("UPDATE t SET x=1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);

            Assert.IsTrue(res.Ok, "TOP 1 探针在“常量语句不出计划”的服务器上也须通过");
            Assert.AreEqual(4, sent.Count, "①ON ②探针 ③用户批（独立）④OFF——无需组合回退");
            StringAssert.Contains("TOP 1", sent[1], "标准探针必须带 TOP 1");
        }

        /// <summary>两路探针全失败——完整诊断文案（两路观测列名+自诊断指引+预估不受影响）。</summary>
        [Test]
        public async Task BothProbesFail_DiagnosticText()
        {
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) =>
            {
                if (sql == "SET STATISTICS XML ON") return Ok();
                return new PlanBatchOutcome
                {
                    Ok = true,
                    SawPlanSet = false,
                    SawProbeColumn = true,
                    ObservedColumns = new List<string> { "probe" },
                };
            };
            var res = await SqlPaneState.Default.CapturePlanAsync("SELECT 1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);
            Assert.IsFalse(res.Ok);
            StringAssert.Contains("两路探针均未观察到计划结果集", res.Error);
            StringAssert.Contains("标准跨批: 观测列名=[probe]", res.Error);
            StringAssert.Contains("同批组合: 观测列名=[probe]", res.Error);
            StringAssert.Contains("F5 执行", res.Error, "面板自诊断指引");
            StringAssert.Contains("Ctrl+L", res.Error, "预估不受影响出口");
        }

        /// <summary>Estimated 不走组合回退（SHOWPLAN 必须 SET 独占批次=1067）——失败文案为标准态。</summary>
        [Test]
        public async Task Estimated_NeverCombined()
        {
            var sent = new List<string>();
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) =>
            {
                sent.Add(sql);
                if (sql == SqlPaneState.ProbeSql)
                    return new PlanBatchOutcome
                    {
                        Ok = true,
                        SawPlanSet = false,
                        SawProbeColumn = true,          // Estimated 失败形态：探针集带着 probe 列（ON 未生效）
                        ObservedColumns = new List<string> { "probe" },
                    };
                return Ok();
            };
            var res = await SqlPaneState.Default.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.IsFalse(res.Ok);
            StringAssert.Contains("未返回计划形态结果集", res.Error);
            Assert.AreEqual(3, sent.Count, "①ON ②探针 ③OFF——无组合批（1067 禁同批）");
            Assert.IsFalse(sent.Any(x => x.Contains("ON;")), "Estimated 永不拼批");
        }
    }
}

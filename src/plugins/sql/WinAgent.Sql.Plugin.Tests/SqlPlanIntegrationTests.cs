using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 集成档（三期 v3 §9，评审安全 P0：预估档放行 EXEC/UPDATE 文本的交付判据）：真服务器对抗
    /// 矩阵——金丝雀表（预估档跑写形语句后行数不变）/会话状态不变/混批 1067 实证/OFF 单批无害/
    /// 探针列名与交错序实测/CapturePlanAsync 真路径往返/无残留断言。
    /// **WINAGENT_SQL_TEST_CONN 环境变量（完整 ADO 连接串）存在才跑**——无库环境 Assert.Ignore
    ///（v2 §6.1 既有约定；无库环境=预估档按未验证口径记入已知边界，v3 §13.4）。
    /// 测试只建 #temp 金丝雀（会话级，连接关闭即消失），不动用户库对象。
    /// </summary>
    [TestFixture]
    public class SqlPlanIntegrationTests
    {
        private const string Canary = "#oc_canary";
        private SqlConnection _conn;

        [OneTimeSetUp]
        public void SetUp()
        {
            var cs = Environment.GetEnvironmentVariable("WINAGENT_SQL_TEST_CONN");
            if (string.IsNullOrWhiteSpace(cs))
                Assert.Ignore("WINAGENT_SQL_TEST_CONN 未设置——集成档跳过（预估档放行 EXEC/UPDATE 按未验证口径记录）");
            _conn = new SqlConnection(cs);
            _conn.Open();
            Exec("IF OBJECT_ID('tempdb.." + Canary + "') IS NOT NULL DROP TABLE " + Canary);
            Exec("CREATE TABLE " + Canary + " (i int NOT NULL)");
            Exec("INSERT " + Canary + " VALUES (1),(2),(3)");
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            if (_conn != null) { try { _conn.Dispose(); } catch { } }
        }

        private static string Scalar(SqlConnection conn, string sql)
        {
            using (var cmd = new SqlCommand(sql, conn))
                return Convert.ToString(cmd.ExecuteScalar());
        }

        private int CanaryCount()
        {
            return int.Parse(Scalar(_conn, "SELECT COUNT(*) FROM " + Canary));
        }

        private void Exec(string sql)
        {
            using (var cmd = new SqlCommand(sql, _conn))
                cmd.ExecuteNonQuery();
        }

        /// <summary>SHOWPLAN 模式下执行一批，返回全部结果集的列名清单。</summary>
        private List<List<string>> ReadSets(string sql)
        {
            var sets = new List<List<string>>();
            using (var cmd = new SqlCommand(sql, _conn) { CommandTimeout = 60 })
            using (var rd = cmd.ExecuteReader())
            {
                do
                {
                    var cols = new List<string>();
                    for (int i = 0; i < rd.FieldCount; i++) cols.Add(rd.GetName(i));
                    while (rd.Read()) { }   // 排干
                    sets.Add(cols);
                } while (rd.NextResult());
            }
            return sets;
        }

        private static bool IsPlanSet(List<string> cols)
        {
            return cols.Count == 1 && cols[0] != null && cols[0].IndexOf("XML Showplan", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ── ① 金丝雀矩阵：预估档跑写形语句，语句不得执行 ──

        [Test]
        [Order(1)]
        public void Estimated_WriteShapedStatements_NotExecuted_CanaryIntact()
        {
            string trancount0 = Scalar(_conn, "SELECT @@TRANCOUNT");
            string options0 = Scalar(_conn, "SELECT @@OPTIONS");
            foreach (var sql in new[]
            {
                "UPDATE " + Canary + " SET i = i + 1",
                "DELETE FROM " + Canary,
                "INSERT " + Canary + " VALUES (99)",
                "SELECT * FROM " + Canary,
            })
            {
                Exec("SET SHOWPLAN_XML ON");
                try
                {
                    var sets = ReadSets(sql);
                    Assert.IsTrue(sets.Count >= 1 && sets.All(IsPlanSet),
                        sql + " 在 SHOWPLAN 模式下只应返回计划形态结果集，实际列名=" + string.Join("|", sets.SelectMany(s => s)));
                }
                finally
                {
                    Exec("SET SHOWPLAN_XML OFF");
                }
            }
            Assert.AreEqual(3, CanaryCount(), "金丝雀行数不变——预估档语句未被执行（compile-only 实证）");
            Assert.AreEqual(trancount0, Scalar(_conn, "SELECT @@TRANCOUNT"), "@@TRANCOUNT 不变");
            Assert.AreEqual(options0, Scalar(_conn, "SELECT @@OPTIONS"), "@@OPTIONS 不变（会话状态未被篡改）");
        }

        // ── ② 混批 1067 实证：SET SHOWPLAN 与其它语句混批被服务器整批拒 ──

        [Test]
        [Order(2)]
        public void MixedBatch_WithShowplanSet_RejectedByServer()
        {
            Exec("SET SHOWPLAN_XML ON");
            try
            {
                var ex = Assert.Throws<SqlException>(() => ReadSets("SET SHOWPLAN_XML OFF; DELETE FROM " + Canary));
                Assert.AreEqual(1067, ex.Number, "混批必须被 1067 整批拒绝（防批内关闸+执行的攻击面）——实际 " + ex.Number);
            }
            finally
            {
                Exec("SET SHOWPLAN_XML OFF");
            }
            Assert.AreEqual(3, CanaryCount());
        }

        // ── ③ OFF 单独成批无害；OFF 后语句恢复执行 ──

        [Test]
        [Order(3)]
        public void OffStandaloneBatch_IdempotentAndRestores()
        {
            Exec("SET SHOWPLAN_XML ON");
            Exec("SET SHOWPLAN_XML OFF");   // 单独成批
            Exec("SET SHOWPLAN_XML OFF");   // 幂等
            var cols = ReadSets("SELECT COUNT(*) AS n FROM " + Canary);
            Assert.AreEqual(1, cols.Count);
            Assert.AreEqual("n", cols[0][0], "OFF 后 SELECT 恢复正常结果集（无计划形态）");
        }

        // ── ④ STATISTICS XML：探针双形态 + 交错序（语句集后跟计划集）+ 无残留 ──

        [Test]
        [Order(4)]
        public void StatisticsXml_ProbeShapes_Interleaving_NoResidue()
        {
            Exec("SET STATISTICS XML ON");
            try
            {
                var sets = ReadSets("SELECT i AS probe_col FROM " + Canary);
                Assert.GreaterOrEqual(sets.Count, 2, "探针应有双形态：正常集+计划集");
                Assert.AreEqual("probe_col", sets[0][0], "首个结果集=语句自身");
                Assert.IsTrue(IsPlanSet(sets[sets.Count - 1]), "末结果集=计划（交错序：语句在前计划在后）");
            }
            finally
            {
                Exec("SET STATISTICS XML OFF");
            }
            var after = ReadSets("SELECT COUNT(*) AS n FROM " + Canary);
            Assert.AreEqual("n", after[0][0], "OFF 后无计划残留");
        }

        // ── ⑤ CapturePlanAsync 真路径往返（探针/绊线/整值收取/还原全链）──

        [Test]
        [Order(5)]
        public async Task CapturePlanAsync_RealPath_EstimatedAndActual()
        {
            var cs = Environment.GetEnvironmentVariable("WINAGENT_SQL_TEST_CONN");
            var b = new SqlConnectionStringBuilder(cs);
            var st = new SqlPaneState();
            var conn = await st.ConnectAsync(new SqlConnectRequest
            {
                Server = b.DataSource,
                Database = "master",
                IntegratedAuth = b.IntegratedSecurity,
                User = b.UserID,
                Password = b.Password,
            }, CancellationToken.None);
            Assert.IsTrue(conn.Ok, "SqlPaneState 连接失败: " + conn.Error);
            try
            {
                var est = await st.CapturePlanAsync("SELECT COUNT(*) AS n FROM " + Canary,
                    SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
                Assert.IsTrue(est.Ok, est.Error);
                Assert.AreEqual(1, est.PlanDocs.Count, "预估档一份计划文档");
                Assert.IsFalse(est.PlanModeSuspect, "绊线不触发");
                Assert.That(est.PlanDocs[0], Does.StartWith("<ShowPlanXML"), "整值收取到完整 XML");

                var act = await st.CapturePlanAsync("SELECT COUNT(*) AS n FROM " + Canary,
                    SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);
                Assert.IsTrue(act.Ok, act.Error);
                Assert.AreEqual(1, act.PlanDocs.Count, "实际档一份计划文档");
                Assert.AreEqual(1, act.Sets.Count, "实际档语句结果集照常");
                Assert.AreEqual("n", act.Sets[0].Columns[0]);

                // 无残留：同连接跑普通批
                var plain = await st.QueryAsync("SELECT COUNT(*) AS n2 FROM " + Canary, 15);
                Assert.IsTrue(plain.Ok, plain.Error);
                Assert.AreEqual("n2", plain.Sets[0].Columns[0], "还原批后无计划形态残留");
            }
            finally
            {
                st.Reset();
            }
        }
    }
}

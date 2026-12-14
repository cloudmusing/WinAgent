using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 计划探针学习制回归（2026-10-26 用户实录：实际计划探针被列名假设拦下——
    /// "SELECT 1 未返回「结果集+计划」双形态"）：非标准列名/空列名/学习标记传递/诊断文案。
    /// </summary>
    [TestFixture]
    public class SqlPlanProbeFixTests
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

        // ── IsPlanResultSet：空列名/学习标记 ──

        private sealed class OneColReader : IDataReader
        {
            private readonly string _name;
            public OneColReader(string name) { _name = name; }
            public int FieldCount { get { return 1; } }
            public bool Read() { return false; }
            public string GetName(int i) { return _name; }
            public object GetValue(int i) { return ""; }
            public bool IsDBNull(int i) { return true; }
            public int Depth { get { return 0; } }
            public bool IsClosed { get { return false; } }
            public int RecordsAffected { get { return -1; } }
            public bool NextResult() { return false; }
            public DataTable GetSchemaTable() { throw new NotSupportedException(); }
            public void Close() { }
            public void Dispose() { }
            public object this[int i] { get { throw new NotSupportedException(); } }
            public object this[string name] { get { throw new NotSupportedException(); } }
            public bool GetBoolean(int i) { throw new NotSupportedException(); }
            public byte GetByte(int i) { throw new NotSupportedException(); }
            public long GetBytes(int i, long fieldOffset, byte[] buffer, int bufferOffset, int length) { throw new NotSupportedException(); }
            public char GetChar(int i) { throw new NotSupportedException(); }
            public long GetChars(int i, long fieldOffset, char[] buffer, int bufferOffset, int length) { throw new NotSupportedException(); }
            public IDataReader GetData(int i) { throw new NotSupportedException(); }
            public string GetDataTypeName(int i) { throw new NotSupportedException(); }
            public DateTime GetDateTime(int i) { throw new NotSupportedException(); }
            public decimal GetDecimal(int i) { throw new NotSupportedException(); }
            public double GetDouble(int i) { throw new NotSupportedException(); }
            public Type GetFieldType(int i) { throw new NotSupportedException(); }
            public float GetFloat(int i) { throw new NotSupportedException(); }
            public Guid GetGuid(int i) { throw new NotSupportedException(); }
            public short GetInt16(int i) { throw new NotSupportedException(); }
            public int GetInt32(int i) { throw new NotSupportedException(); }
            public long GetInt64(int i) { throw new NotSupportedException(); }
            public int GetOrdinal(string name) { throw new NotSupportedException(); }
            public string GetString(int i) { throw new NotSupportedException(); }
            public int GetValues(object[] values) { throw new NotSupportedException(); }
        }

        [Test]
        public void IsPlanResultSet_ColumnNameVariants()
        {
            // 官方长名与短变体：常量包含匹配全兼容
            Assert.IsTrue(SqlPaneState.IsPlanResultSet(new OneColReader("Microsoft SQL Server 2005 XML Showplan")));
            Assert.IsTrue(SqlPaneState.IsPlanResultSet(new OneColReader("XML Showplan")));
            // 非标准名：学习标记精确/包含匹配
            Assert.IsTrue(SqlPlanIsPlan(new OneColReader("StmtPlan"), "StmtPlan"));
            Assert.IsTrue(SqlPlanIsPlan(new OneColReader("SomeStmtPlanCol"), "StmtPlan"), "学习值包含匹配");
            // 空列名：仅学习到空列名时匹配（常量路径不认空名——防误判语句单列集）
            Assert.IsFalse(SqlPlanIsPlan(new OneColReader(""), null), "空列名在未学习时不算计划集");
            Assert.IsTrue(SqlPlanIsPlan(new OneColReader(""), ""), "学习到空列名=匹配空名列");
            Assert.IsFalse(SqlPlanIsPlan(new OneColReader("probe"), ""), "probe 列集永不判计划");
        }

        private static bool SqlPlanIsPlan(IDataReader rd, string marker)
        {
            // 经反射不便——直接调用 internal 方法（InternalsVisibleTo）
            return SqlPaneState.IsPlanResultSet(rd, marker);
        }

        // ── 探针学习制（seam 模拟学习态探针 + 用户批按学习标记分类）──

        private static PlanBatchOutcome Ok() { return new PlanBatchOutcome { Ok = true }; }

        [Test]
        public async Task ProbeLearned_ActualMode_NonStandardColumn()
        {
            // 用户实录形态（模拟）：探针学到非标准计划列名——seam 直接构造学习态
            int i = 0;
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) =>
            {
                var k = i++ % 4;
                if (k == 0) return Ok();
                if (k == 1)
                    return new PlanBatchOutcome
                    {
                        Ok = true,
                        SawPlanSet = true,                    // 学习态：单列非 probe 集=计划形
                        SawProbeColumn = true,                // 语句集在场
                        LearnedPlanColumn = "StmtPlan",       // 学到的列名
                    };
                if (k == 2)
                {
                    var u = new PlanBatchOutcome { Ok = true, SawPlanSet = true };
                    u.PlanDocs.Add("<ShowPlanXML>learned</ShowPlanXML>");
                    return u;
                }
                return Ok();
            };
            var res = await SqlPaneState.Default.CapturePlanAsync("SELECT 1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);
            Assert.IsTrue(res.Ok, "学习态探针（非标准列名）合格——不再被列名假设拦下");
            Assert.AreEqual(1, res.PlanDocs.Count);
        }

        [Test]
        public async Task ProbeFail_DiagnosticColumnsInError()
        {
            int i = 0;
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) =>
            {
                var k = i++;
                if (k == 0) return Ok();
                if (k == 1)
                    return new PlanBatchOutcome
                    {
                        Ok = true,
                        SawPlanSet = false,
                        SawProbeColumn = true,                 // ON 未生效形态：只有语句集
                        ObservedColumns = new List<string> { "probe" },
                    };
                return Ok();
            };
            var res = await SqlPaneState.Default.CapturePlanAsync("SELECT 1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);
            Assert.IsFalse(res.Ok);
            StringAssert.Contains("观测列名=[probe]", res.Error, "失败文案附观测列名（现场可诊断）");
            StringAssert.Contains("还原批", res.Error);
        }

        [Test]
        public async Task ProbeLearned_EstimatedMode_EmptyColumnShape()
        {
            int i = 0;
            SqlPaneState.Default.TestPlanBatch = (sql, t, ct) =>
            {
                var k = i++ % 4;
                if (k == 0) return Ok();
                if (k == 1)
                    return new PlanBatchOutcome
                    {
                        Ok = true,
                        SawPlanSet = true,
                        SawProbeColumn = false,
                        LearnedPlanColumn = "",               // 学到空列名（部分驱动形态）
                    };
                if (k == 2)
                {
                    var u = new PlanBatchOutcome { Ok = true, SawPlanSet = true };
                    u.PlanDocs.Add("<ShowPlanXML/>");
                    return u;
                }
                return Ok();
            };
            var res = await SqlPaneState.Default.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.IsTrue(res.Ok, "空列名学习态合格");
        }
    }
}

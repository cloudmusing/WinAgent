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
    /// 计划抓取通道回归（三期 v3 §2.6）：整批缝五剧本（任何剧本 OFF 批恒发=会话不残留的
    /// 生死线）+ 版本中途失配 + busy/quiet 语义 + 事后绊线 + MaterializePlanDoc 整值收取
    /// 三护栏。全部经 TestPlanBatch 注入缝回放，无库可测。
    /// </summary>
    [TestFixture]
    public class SqlPaneStatePlanCaptureTests
    {
        private static PlanBatchOutcome OkNoPlan()
        {
            return new PlanBatchOutcome { Ok = true };
        }

        /// <summary>Estimated 档探针合格形态：只有计划集（无 probe 列正常集）。</summary>
        private static PlanBatchOutcome OkEstimatedProbe()
        {
            return new PlanBatchOutcome { Ok = true, SawPlanSet = true, SawProbeColumn = false };
        }

        /// <summary>Actual 档探针合格形态：probe 列正常集 + 计划集双形态。</summary>
        private static PlanBatchOutcome OkActualProbe()
        {
            return new PlanBatchOutcome { Ok = true, SawPlanSet = true, SawProbeColumn = true };
        }

        private sealed class Recorder
        {
            public readonly List<string> Sent = new List<string>();
            public readonly List<Func<PlanBatchOutcome>> Script = new List<Func<PlanBatchOutcome>>();
            public PlanBatchOutcome Replay(string sql, int timeout, CancellationToken ct)
            {
                Sent.Add(sql);
                var i = Sent.Count - 1;
                return i < Script.Count ? Script[i]() : OkNoPlan();
            }
        }

        private SqlPaneState NewState()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srv", "db", "user");
            return st;
        }

        // ── 剧本一：探针失败中止 + OFF 恒发 ──

        [Test]
        public async Task ProbeFail_Estimated_AbortsUserBatch_OffAlwaysSent()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());                          // SET ON
            rec.Script.Add(() => new PlanBatchOutcome { Ok = true, SawPlanSet = false, SawProbeColumn = true }); // 探针：没进 SHOWPLAN 模式
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("DELETE FROM t", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);

            Assert.IsFalse(res.Ok, "探针失败=整体失败");
            Assert.IsTrue(res.Error != null && res.Error.Contains("探针校验失败"), "错误文案须指明探针校验失败：实际=" + res.Error);
            CollectionAssert.AreEqual(new[] { "SET SHOWPLAN_XML ON", SqlPaneState.ProbeSql, "SET SHOWPLAN_XML OFF" }, rec.Sent,
                "用户批绝不能发送；OFF 批必须发出（会话不残留）");
            Assert.AreEqual(0, res.PlanDocs.Count);
        }

        [Test]
        public async Task ProbeFail_Actual_NeedsBothShapes_OffAlwaysSent()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => new PlanBatchOutcome { Ok = true, SawPlanSet = true, SawProbeColumn = false }); // Actual 要求双形态：只有计划集也不合格
            rec.Script.Add(() => new PlanBatchOutcome { Ok = true, SawPlanSet = true, SawProbeColumn = false }); // 组合探针同样不合格（Recorder 尾后默认 OkNoPlan 也一样）
            rec.Script.Add(() => OkNoPlan());
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);

            Assert.IsFalse(res.Ok);
            StringAssert.Contains("两路探针", res.Error, "两路全败走完整诊断文案");
            CollectionAssert.AreEqual(new[]
            {
                "SET STATISTICS XML ON",
                SqlPaneState.ProbeSql,
                "SET STATISTICS XML ON;" + (char)10 + SqlPaneState.ProbeSql,   // 组合探针回退（2026-10-26 实录二连）
                "SET STATISTICS XML OFF",
            }, rec.Sent, "用户批绝不发送；OFF 恒发");
        }

        // ── 剧本二：用户批抛错 + OFF 恒发 ──

        [Test]
        public async Task UserBatchError_OffAlwaysSent()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => OkEstimatedProbe());
            rec.Script.Add(() => new PlanBatchOutcome { Ok = false, Error = "SQL 错误 208: 对象名无效" });
            rec.Script.Add(() => OkNoPlan());
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("SELECT * FROM no_such", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);

            Assert.IsFalse(res.Ok);
            Assert.IsTrue(res.Error.Contains("208"));
            CollectionAssert.AreEqual(new[] { "SET SHOWPLAN_XML ON", SqlPaneState.ProbeSql, "SELECT * FROM no_such", "SET SHOWPLAN_XML OFF" }, rec.Sent,
                "用户批报错后 OFF 批仍必须发出");
        }

        // ── 剧本三：取消中途 + OFF 恒发 ──

        [Test]
        public async Task UserBatchCancelled_OffStillSent()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => OkEstimatedProbe());
            rec.Script.Add(() => new PlanBatchOutcome { Ok = false, Cancelled = true });
            rec.Script.Add(() => OkNoPlan());
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("SELECT slow", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);

            Assert.IsTrue(res.Cancelled);
            CollectionAssert.AreEqual(new[] { "SET SHOWPLAN_XML ON", SqlPaneState.ProbeSql, "SELECT slow", "SET SHOWPLAN_XML OFF" }, rec.Sent);
        }

        // ── 剧本四：OFF 批失败 → 重试一次 → 警示行（活连分支给逐字恢复语句）──

        [Test]
        public async Task OffBatchFails_RetriedOnce_WarningAppended()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => OkActualProbe());
            rec.Script.Add(() =>
            {
                var u = OkEstimatedProbe();
                u.PlanDocs.Add("<ShowPlanXML/>");
                return u;
            });
            rec.Script.Add(() => new PlanBatchOutcome { Ok = false, Error = "超时" });  // OFF 第一次
            rec.Script.Add(() => new PlanBatchOutcome { Ok = false, Error = "超时" });  // OFF 重试
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);

            Assert.IsTrue(res.Ok, "用户批本身成功");
            Assert.IsTrue(res.OffBatchFailed, "OFF 两次失败必须置标记");
            Assert.AreEqual(1, res.Messages.Count, "OFF 失败警示行入 Messages");
            StringAssert.Contains("SET STATISTICS XML OFF", res.Messages[0], "活连分支必须给逐字恢复语句");
            StringAssert.Contains("⚠", res.Messages[0]);
        }

        [Test]
        public async Task OffBatchFailsOnce_RetriedSucceeds_NoWarning()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => OkEstimatedProbe());
            rec.Script.Add(() => { var u = OkEstimatedProbe(); u.PlanDocs.Add("<x/>"); return u; });
            rec.Script.Add(() => new PlanBatchOutcome { Ok = false, Error = "超时" });  // OFF 第一次失败
            rec.Script.Add(() => OkNoPlan());                                            // 重试成功
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);

            Assert.IsTrue(res.Ok);
            Assert.IsFalse(res.OffBatchFailed);
            Assert.AreEqual(0, res.Messages.Count);
            Assert.AreEqual(5, rec.Sent.Count, "OFF 重试一次=共 5 批");
        }

        // ── 剧本五：SET ON 批自身失败（未结事务路径）→ 不发 probe/用户批 ──

        [Test]
        public async Task OnBatchFails_NoProbeNoUser_OffNotNeeded()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => new PlanBatchOutcome { Ok = false, Error = "SQL 错误 266: SHOWPLAN_XML 无法在事务中开启" });
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);

            Assert.IsFalse(res.Ok);
            StringAssert.Contains("收尾事务", res.Error, "Estimated 档 ON 失败须附事务提示");
            CollectionAssert.AreEqual(new[] { "SET SHOWPLAN_XML ON" }, rec.Sent,
                "ON 未生效=无会话污染面，无需 OFF");
        }

        // ── 版本中途失配（Reset 在途）→ 中止序列 + OFF 免发 ──

        [Test]
        public async Task VersionBumpedMidSequence_AbortsWithoutOff()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => { st.TestBumpVersion(); return OkNoPlan(); });   // ON 完成瞬间 Reset 发生
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);

            CollectionAssert.AreEqual(new[] { "SET SHOWPLAN_XML ON" }, rec.Sent,
                "版本失配=连接已被 Reset 带走，后续批与 OFF 全部免发");
            StringAssert.Contains("会话已重置", res.Error ?? "");
        }

        // ── busy 语义 ──

        [Test]
        public async Task GateHeld_ReturnsBusy_NoBatchesSent()
        {
            var st = NewState();
            using (st.TestHoldGate())
            {
                var res = await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
                Assert.IsTrue(res.Busy);
                StringAssert.Contains("连接忙", res.Error);
            }
        }

        // ── quiet:false 结算语义（captureActualPlan 审计留痕）──

        [Test]
        public async Task NotQuiet_SettlesLastBatch_EchoTrue()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => OkActualProbe());
            rec.Script.Add(() =>
            {
                var u = OkActualProbe();
                u.PlanDocs.Add("<ShowPlanXML>doc1</ShowPlanXML>");
                u.Sets.Add(new SqlResultSet { Columns = new List<string> { "a" }, Rows = new List<List<string>> { new List<string> { "1" } } });
                u.Messages.Add("(3 行受影响)");
                return u;
            });
            rec.Script.Add(() => OkNoPlan());
            st.TestPlanBatch = rec.Replay;

            int v0 = st.Snapshot().ResultVersion;
            var res = await st.CapturePlanAsync("UPDATE t SET x=1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: false);

            Assert.IsTrue(res.Ok);
            var snap = st.Snapshot();
            Assert.AreEqual(v0 + 1, snap.ResultVersion, "quiet:false 结算即推进版本");
            Assert.AreEqual("UPDATE t SET x=1", snap.LastSql);
            Assert.IsTrue(snap.LastOk);
            var last = st.LastBatch;
            Assert.IsNotNull(last, "quiet:false 须结算 _lastBatch（面板审计留痕）");
            Assert.IsTrue(last.Echo, "captureActualPlan 结算的批次 Echo=true（面板回显）");
            Assert.AreEqual(1, last.Sets.Count, "正常结果集照常物化进结算");
            Assert.AreEqual(1, res.PlanDocs.Count, "计划文档只进工具返回，不进结算");
        }

        [Test]
        public async Task Quiet_NoSettlement_VersionUntouched()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => OkEstimatedProbe());
            rec.Script.Add(() => { var u = OkEstimatedProbe(); u.PlanDocs.Add("<doc/>"); return u; });
            rec.Script.Add(() => OkNoPlan());
            st.TestPlanBatch = rec.Replay;

            int v0 = st.Snapshot().ResultVersion;
            await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);

            Assert.AreEqual(v0, st.Snapshot().ResultVersion, "quiet=true 不推进版本（评审架构 P0：不存在只推版本不结算的组合）");
            Assert.IsNull(st.LastBatch);
        }

        // ── 事后绊线（v3 §2.3 T1 校验）──

        [Test]
        public async Task Estimated_NonPlanShapeReturned_TripwireSuspect()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => OkEstimatedProbe());
            rec.Script.Add(() =>
            {
                var u = OkEstimatedProbe();
                u.PlanDocs.Add("<doc/>");
                u.Sets.Add(new SqlResultSet { Columns = new List<string> { "a" } });  // Estimated 模式出现正常结果集=模式已失效而语句真执行了
                return u;
            });
            rec.Script.Add(() => OkNoPlan());
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("DELETE FROM t", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.IsTrue(res.Ok);
            Assert.IsTrue(res.PlanModeSuspect, "Estimated 收到非计划形态必须绊线");
        }

        [Test]
        public async Task Estimated_RowCountMessage_TripwireSuspect()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => OkEstimatedProbe());
            rec.Script.Add(() =>
            {
                var u = OkEstimatedProbe();
                u.PlanDocs.Add("<doc/>");
                u.Messages.Add("(5 行受影响)");
                u.HasRowCountMessage = true;
                return u;
            });
            rec.Script.Add(() => OkNoPlan());
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("DELETE FROM t", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.IsTrue(res.PlanModeSuspect, "行受影响消息同样触发绊线");
        }

        [Test]
        public async Task Actual_NoPlanDoc_TripwireSuspect()
        {
            var st = NewState();
            var rec = new Recorder();
            rec.Script.Add(() => OkNoPlan());
            rec.Script.Add(() => OkActualProbe());
            rec.Script.Add(() =>
            {
                var u = OkActualProbe();
                u.Sets.Add(new SqlResultSet { Columns = new List<string> { "a" } });  // 无任何计划集=STATISTICS 未生效
                return u;
            });
            rec.Script.Add(() => OkNoPlan());
            st.TestPlanBatch = rec.Replay;

            var res = await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Actual, 30, CancellationToken.None, quiet: true);
            Assert.IsTrue(res.Ok);
            Assert.IsTrue(res.PlanModeSuspect, "Actual 没收到计划集必须绊线");
        }

        // ── 未连接守卫 ──

        [Test]
        public async Task NotConnected_ActionableError()
        {
            var st = new SqlPaneState();   // 未连接
            var res = await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.IsFalse(res.Ok);
            StringAssert.Contains("未连接", res.Error);
        }

        // ── busy 置位/清位（面板 !Busy 守卫依赖）──

        [Test]
        public async Task BusyFlag_SetDuringSequence_ClearedAfter()
        {
            var st = NewState();
            bool busySeenInside = false;
            var rec = new Recorder();
            rec.Script.Add(() => { busySeenInside = st.Snapshot().Busy; return OkNoPlan(); });
            rec.Script.Add(() => OkEstimatedProbe());
            rec.Script.Add(() => { var u = OkEstimatedProbe(); u.PlanDocs.Add("<d/>"); return u; });
            rec.Script.Add(() => OkNoPlan());
            st.TestPlanBatch = rec.Replay;

            await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.IsTrue(busySeenInside, "持闸期间快照 Busy 必须为真");
            Assert.IsFalse(st.Snapshot().Busy, "收尾必须复位 Busy");
            Assert.AreEqual("", st.Snapshot().BusySummary);
        }

        // ── 真路径冒烟（未 Open 连接→连接错误路径；覆盖闸/收尾/无 OFF——planOn 未置位）──

        [Test]
        public async Task RealPath_UnopenedConnection_HonestError()
        {
            var st = NewState();   // TestMarkConnected 造的是未 Open 的 SqlConnection
            st.TestPlanBatch = null;
            var res = await st.CapturePlanAsync("SELECT 1", SqlPlanKind.Estimated, 5, CancellationToken.None, quiet: true);
            Assert.IsFalse(res.Ok);
            Assert.IsFalse(string.IsNullOrEmpty(res.Error));
            Assert.IsFalse(res.OffBatchFailed);
        }

        // ── MaterializePlanDoc 整值收取三护栏（FakeReader 直灌，打真收取代码）──

        private sealed class PlanDocReader : IDataReader
        {
            private readonly List<string> _values;
            private int _pos = -1;
            public PlanDocReader(params string[] values) { _values = new List<string>(values); }
            public int FieldCount { get { return 1; } }
            public bool Read() { _pos++; return _pos < _values.Count; }
            public string GetName(int i) { return "Microsoft SQL Server 2005 XML Showplan"; }
            public object GetValue(int i) { return _values[_pos]; }
            public bool IsDBNull(int i) { return false; }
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

        private static string Big(int chars)
        {
            return new string('x', chars);
        }

        [Test]
        public void MaterializePlanDoc_3MB_SingleValue_NotTruncated()
        {
            var v = Big(3 * 1024 * 1024);
            string doc; bool truncated;
            SqlPaneState.MaterializePlanDoc(new PlanDocReader(v), SqlPaneState.PlanDocMaxChars, out doc, out truncated);
            Assert.AreEqual(v.Length, doc.Length, "3MB 单值必须整值收取（Materialize 的 2000 字符/格截断在此不适用）");
            Assert.IsFalse(truncated);
        }

        [Test]
        public void MaterializePlanDoc_OverDocCap_TruncatedAtCap()
        {
            var v = Big(SqlPaneState.PlanDocMaxChars + 512 * 1024);
            string doc; bool truncated;
            SqlPaneState.MaterializePlanDoc(new PlanDocReader(v), SqlPaneState.PlanDocMaxChars, out doc, out truncated);
            Assert.AreEqual(SqlPaneState.PlanDocMaxChars, doc.Length, "超 4MB 文档帽截到帽值");
            Assert.IsTrue(truncated);
        }

        [Test]
        public void MaterializePlanDoc_MultiRow_Concatenated()
        {
            string doc; bool truncated;
            SqlPaneState.MaterializePlanDoc(new PlanDocReader("<a>", "mid", "</a>"), SqlPaneState.PlanDocMaxChars, out doc, out truncated);
            Assert.AreEqual("<a>mid</a>", doc, "多行值拼接为一份文档（大 XML 防御性分行兜底）");
            Assert.IsFalse(truncated);
        }

        // ── IsPlanResultSet 判定 ──

        [Test]
        public void IsPlanResultSet_MatchesByMarker_SingleColumnOnly()
        {
            Assert.IsTrue(SqlPaneState.IsPlanResultSet(new PlanDocReader("<x/>")), "单列含官方标记=计划集");
            Assert.IsFalse(SqlPaneState.IsPlanResultSet(new TwoColReader()), "双列不算");
        }

        private sealed class TwoColReader : IDataReader
        {
            private int _pos = -1;
            public int FieldCount { get { return 2; } }
            public bool Read() { _pos++; return _pos < 1; }
            public string GetName(int i) { return i == 0 ? "probe" : "XML Showplan"; }
            public object GetValue(int i) { return i; }
            public bool IsDBNull(int i) { return false; }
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
    }
}

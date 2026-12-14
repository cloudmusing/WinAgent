using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 执行历史（2026-11-06 用户需求：SQL 页签左栏下部「执行历史」）——存储与采集层单测。
    /// Store：往返/特殊字符/坏档/上限淘汰/写盘失败静默；采集：RunBatchAsync 结算埋点（无库直测
    /// ——TestMarkConnected 走未开连接异常路径即真实结算）、来源标记、负例、Actual 计划判据。
    /// 每用例自换临时库（还原到装配库）；GuiTestSettleBatch 不记历史钉成文档化负例。
    /// </summary>
    [TestFixture]
    public class SqlExecHistoryTests
    {
        private string _dir;
        private SqlHistoryStore _prevStore;

        [SetUp]
        public void MakeTempStore()
        {
            _dir = Path.Combine(Path.GetTempPath(), "winagent-sqlhist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _prevStore = SqlHistoryService.SetStoreForTests(new SqlHistoryStore(Path.Combine(_dir, "h.json")));
        }

        [TearDown]
        public void RestoreStore()
        {
            SqlHistoryService.SetStoreForTests(_prevStore);
            try { Directory.Delete(_dir, true); } catch { }
        }

        private static SqlHistoryEntry Mk(string sql, SqlHistoryStatus status = SqlHistoryStatus.Ok,
            SqlHistorySource source = SqlHistorySource.User)
        {
            return new SqlHistoryEntry
            {
                Sql = sql,
                ExecutedAtUtc = DateTime.UtcNow,
                Status = status,
                ElapsedMs = 123,
                ErrorSummary = status == SqlHistoryStatus.Fail ? "boom" : "",
                Server = "srvA",
                Database = "db1",
                Source = source,
                RecordsAffected = 7,
            };
        }

        // ── Store ──

        [Test]
        public void Store_Roundtrip_AllFields()
        {
            var path = Path.Combine(_dir, "rt.json");
            var store = new SqlHistoryStore(path);
            var e = Mk("SELECT 1", SqlHistoryStatus.Fail, SqlHistorySource.Ai);
            e.ErrorSummary = "SQL 错误 208 (行 1): 对象名无效";
            store.Add(e);
            var back = new SqlHistoryStore(path).Snapshot();
            Assert.AreEqual(1, back.Count);
            Assert.AreEqual(e.Sql, back[0].Sql);
            Assert.AreEqual(SqlHistoryStatus.Fail, back[0].Status);
            Assert.AreEqual(SqlHistorySource.Ai, back[0].Source);
            Assert.AreEqual("srvA", back[0].Server);
            Assert.AreEqual("db1", back[0].Database);
            Assert.AreEqual(123, back[0].ElapsedMs);
            Assert.AreEqual(7, back[0].RecordsAffected);
            StringAssert.Contains("对象名无效", back[0].ErrorSummary);
            Assert.AreEqual(DateTimeKind.Utc, back[0].ExecutedAtUtc.Kind, "UTC Kind 经序列化保留（Z 后缀）");
        }

        [Test]
        public void Store_SpecialChars_Roundtrip()
        {
            var path = Path.Combine(_dir, "sp.json");
            var sql = "SELECT 'a\"b\\c\nd' AS [\u884c\u540d], N'\U0001F600' -- \u6ce8\u91ca\u00d7";
            var store = new SqlHistoryStore(path);
            store.Add(Mk(sql));
            Assert.AreEqual(sql, new SqlHistoryStore(path).Snapshot()[0].Sql, "换行/引号/反斜杠/emoji/中文经真解析器往返无损");
        }

        [Test]
        public void Store_BadFile_FallsBackEmpty_AndTmpIgnored()
        {
            var path = Path.Combine(_dir, "bad.json");
            File.WriteAllText(path, "{ not json !!!");
            File.WriteAllText(path + ".tmp", "{\"Version\":1,\"NextId\":99,\"Entries\":[]}");
            Assert.AreEqual(0, new SqlHistoryStore(path).Snapshot().Count, "坏档回落空；.tmp 残留不读");
            var store = new SqlHistoryStore(path);
            store.Add(Mk("SELECT 1"));
            Assert.AreEqual(1, new SqlHistoryStore(path).Snapshot().Count, "坏档后 Add 覆写修复");
            Assert.IsFalse(File.Exists(path + ".tmp"), "原子写不留 .tmp 残留");
        }

        [Test]
        public void Store_Cap_EvictsOldestBeyond500()
        {
            var store = new SqlHistoryStore(Path.Combine(_dir, "cap.json"));
            for (int i = 1; i <= 600; i++) store.Add(Mk("SELECT " + i));
            var snap = new SqlHistoryStore(Path.Combine(_dir, "cap.json")).Snapshot();
            Assert.AreEqual(500, snap.Count);
            Assert.AreEqual("SELECT 600", snap[0].Sql, "新在前");
            Assert.AreEqual("SELECT 101", snap[499].Sql, "最旧 100 条被滚动淘汰");
        }

        [Test]
        public void Store_Add_Concurrent_ThreadSafe()
        {
            var store = new SqlHistoryStore(Path.Combine(_dir, "cc.json"));
            var tasks = new List<Task>();
            for (int t = 0; t < 8; t++)
            {
                tasks.Add(Task.Run(() =>
                {
                    for (int i = 0; i < 80; i++) store.Add(Mk("SELECT cc"));
                }));
            }
            Task.WaitAll(tasks.ToArray());
            Assert.AreEqual(500, store.Snapshot().Count, "并发 Add 无异常且总数被帽");
            var reloaded = new SqlHistoryStore(Path.Combine(_dir, "cc.json")).Snapshot();
            Assert.AreEqual(500, reloaded.Count, "落盘与内存一致");
        }

        [Test]
        public void Store_WriteFailure_SilentAndSnapshotStillWorks()
        {
            // 路径指向已存在目录 → File.WriteAllText 抛 IOException → 静默降级（历史是尽力而为）
            var dirAsFile = Path.Combine(_dir, "occupied");
            Directory.CreateDirectory(dirAsFile);
            var store = new SqlHistoryStore(dirAsFile);
            Assert.DoesNotThrow(() => store.Add(Mk("SELECT 1")));
            Assert.AreEqual(1, store.Snapshot().Count, "写盘失败内存态照常");
        }

        [Test]
        public void Service_RemoveAndClear_FireChanged()
        {
            int fired = 0;
            Action onChange = () => fired++;
            SqlHistoryService.Changed += onChange;
            try
            {
                SqlHistoryService.RecordBatch("SELECT 1", new SqlBatchResult { Ok = true, ElapsedMs = 5 }, "s", "d", SqlHistorySource.User);
                Assert.AreEqual(1, fired, "Add 触发 Changed");
                var id = SqlHistoryService.Snapshot()[0].Id;
                SqlHistoryService.Remove(id);
                Assert.AreEqual(2, fired);
                SqlHistoryService.RecordBatch("SELECT 2", new SqlBatchResult { Ok = true }, "s", "d", SqlHistorySource.User);
                SqlHistoryService.Clear();
                Assert.AreEqual(4, fired);
                Assert.AreEqual(0, SqlHistoryService.Snapshot().Count);
            }
            finally { SqlHistoryService.Changed -= onChange; }
        }

        // ── BuildEntry 纯函数 ──

        [Test]
        public void BuildEntry_Mapping_And_Truncation()
        {
            var ok = SqlHistoryService.BuildEntry("SELECT 1", true, false, 42, null, "s", "d", SqlHistorySource.User, 3);
            Assert.AreEqual(SqlHistoryStatus.Ok, ok.Status);
            Assert.AreEqual(3, ok.RecordsAffected);
            var fail = SqlHistoryService.BuildEntry("DELETE x", false, false, 42, "err", "s", "d", SqlHistorySource.Ai, -1);
            Assert.AreEqual(SqlHistoryStatus.Fail, fail.Status);
            Assert.AreEqual(SqlHistorySource.Ai, fail.Source);
            Assert.AreEqual(-1, fail.RecordsAffected, "-1=无 DML 原样保留（UI 层显示—）");
            var cancel = SqlHistoryService.BuildEntry("SELECT 1", false, true, 42, "err", "s", "d", SqlHistorySource.User, 0);
            Assert.AreEqual(SqlHistoryStatus.Cancelled, cancel.Status);
            Assert.AreEqual("", cancel.ErrorSummary, "取消不记错误摘要");
            var longSql = new string('X', 4001);
            var e = SqlHistoryService.BuildEntry(longSql, true, false, 0, null, null, null, SqlHistorySource.User, 0);
            Assert.AreEqual(4000 + "…(截断)".Length, e.Sql.Length, "SQL 截断 4000＋标记");
            var e2 = SqlHistoryService.BuildEntry("s", true, false, 0, new string('E', 201), null, null, SqlHistorySource.User, 0);
            Assert.AreEqual(200 + 1, e2.ErrorSummary.Length, "错误摘要截断 200＋…");
        }

        // ── 采集：RunBatchAsync 结算埋点（无库直测——TestMarkConnected 走未开连接异常路径）──

        [Test]
        public async Task RunBatch_UnopenedConnection_RecordsFailEntry_UserSource()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srvX", "dbY", "me");
            var res = await st.RunBatchAsync("SELECT 1", 5, CancellationToken.None);
            Assert.IsFalse(res.Ok, "未开连接=失败路径（真实结算）");
            var snap = SqlHistoryService.Snapshot();
            Assert.AreEqual(1, snap.Count, "结算即入史");
            Assert.AreEqual("SELECT 1", snap[0].Sql);
            Assert.AreEqual(SqlHistoryStatus.Fail, snap[0].Status);
            Assert.AreEqual(SqlHistorySource.User, snap[0].Source, "面板默认 User");
            Assert.AreEqual("srvX", snap[0].Server);
            Assert.AreEqual("dbY", snap[0].Database);
            Assert.IsFalse(string.IsNullOrEmpty(snap[0].ErrorSummary), "失败条目带错误摘要");
        }

        [Test]
        public async Task RunBatch_ToolSource_RecordsAi()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srv", "db", "u");
            await st.RunBatchAsync("EXEC p", 5, CancellationToken.None, historySource: SqlHistorySource.Ai);
            Assert.AreEqual(SqlHistorySource.Ai, SqlHistoryService.Snapshot()[0].Source, "工具路径显式传 Ai");
        }

        [Test]
        public async Task RunBatch_CancelledToken_RecordsCancelledEntry()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srv", "db", "u");
            var cts = new CancellationTokenSource();
            cts.Cancel();
            await st.RunBatchAsync("SELECT 1", 5, cts.Token);
            var e = SqlHistoryService.Snapshot()[0];
            Assert.AreEqual(SqlHistoryStatus.Cancelled, e.Status, "预取消令牌按用户取消收尾入史");
            Assert.AreEqual("", e.ErrorSummary);
        }

        [Test]
        public async Task RunBatch_Negatives_DoNotRecord()
        {
            // ① 未连接早退（try 之前 return）
            var st = new SqlPaneState();
            await st.RunBatchAsync("SELECT 1", 5, CancellationToken.None);
            Assert.AreEqual(0, SqlHistoryService.Snapshot().Count, "未连接不记");
            // ② 闸忙早退
            st.TestMarkConnected("srv", "db", "u");
            using (st.TestHoldGate())
            {
                await st.RunBatchAsync("SELECT 1", 5, CancellationToken.None);
                Assert.AreEqual(0, SqlHistoryService.Snapshot().Count, "闸忙不记");
            }
            // ③ quiet=true：走同一执行但结算分支跳过（树懒加载/元数据查询口径）
            await st.RunBatchAsync("SELECT 1", 5, CancellationToken.None, quiet: true);
            Assert.AreEqual(0, SqlHistoryService.Snapshot().Count, "quiet 不记");
            // ④ 空语句本地预检
            await st.RunBatchAsync("   ", 5, CancellationToken.None);
            Assert.AreEqual(0, SqlHistoryService.Snapshot().Count, "空语句不记");
        }

        [Test]
        public async Task GuiTestSettleBatch_DoesNotRecord()
        {
            var st = new SqlPaneState();
            st.GuiTestSettleBatch(new SqlBatchResult { Ok = true, ElapsedMs = 1 }, "SELECT t");
            Assert.AreEqual(0, SqlHistoryService.Snapshot().Count,
                "渲染注入缝不记历史（防测试注入污染——钉死防后人补全成 bug）");
        }

        // ── 采集：实际计划判据（TestPlanBatch 缝——探针失败路径也入史，Estimated 永不入史）──

        [Test]
        public async Task CapturePlan_Actual_Records_EvenWhenQuiet()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srvP", "dbP", "u");
            st.TestPlanBatch = (sql, to, ct) => new PlanBatchOutcome { Ok = true };   // 探针不合格 → 用户批未发但真路径全走
            await st.CapturePlanAsync("SELECT 'plan'", SqlPlanKind.Actual, 30, CancellationToken.None,
                quiet: true, historySource: SqlHistorySource.Ai);
            var snap = SqlHistoryService.Snapshot();
            Assert.AreEqual(1, snap.Count, "Actual=真执行（含 explain_plan actual 的 quiet:true 路径）→ 入史");
            Assert.AreEqual("SELECT 'plan'", snap[0].Sql);
            Assert.AreEqual(SqlHistorySource.Ai, snap[0].Source);
        }

        [Test]
        public async Task CapturePlan_Estimated_NeverRecords()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srvP", "dbP", "u");
            st.TestPlanBatch = (sql, to, ct) => new PlanBatchOutcome { Ok = true };
            await st.CapturePlanAsync("SELECT 'est'", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: false);
            await st.CapturePlanAsync("SELECT 'est2'", SqlPlanKind.Estimated, 30, CancellationToken.None, quiet: true);
            Assert.AreEqual(0, SqlHistoryService.Snapshot().Count, "Estimated 只编译不执行——永不入史（文档化负例）");
        }

        // ── settings.json 新键 ──

        [Test]
        public void Settings_HistoryFields_Roundtrip_And_OldFileDefaults()
        {
            var path = Path.Combine(_dir, "s.json");
            var store = new SqlPaneSettingsStore(path);
            store.Save(new SqlPaneSettings { HistoryCollapsed = true, HistoryHeight = 260 });
            var loaded = store.Load();
            Assert.IsTrue(loaded.HistoryCollapsed);
            Assert.AreEqual(260, loaded.HistoryHeight);
            // 旧档（无新键）=默认
            var old = Path.Combine(_dir, "old.json");
            File.WriteAllText(old, "{\"treeCollapsed\":true,\"treeWidth\":300}");
            var l2 = new SqlPaneSettingsStore(old).Load();
            Assert.IsFalse(l2.HistoryCollapsed, "缺键回落默认 false");
            Assert.AreEqual(180, l2.HistoryHeight, "缺键回落默认 180");
            // 越界钳制
            var bad = Path.Combine(_dir, "bad2.json");
            File.WriteAllText(bad, "{\"historyHeight\":9999}");
            Assert.AreEqual(180, new SqlPaneSettingsStore(bad).Load().HistoryHeight, "超 600 钳回默认档");
        }

        // ── 展示格式化纯函数 ──

        [Test]
        public void FormatHelpers()
        {
            Assert.AreEqual("", SqlHistoryPanel.FormatElapsed(999), "<1s 不显");
            Assert.AreEqual("1.2s", SqlHistoryPanel.FormatElapsed(1234));
            Assert.AreEqual("2m05s", SqlHistoryPanel.FormatElapsed(125000));
            Assert.AreEqual("1h03m", SqlHistoryPanel.FormatElapsed(3780000));
            var now = DateTime.UtcNow;
            Assert.AreEqual(8, SqlHistoryPanel.FormatClock(now).Length, "当日 HH:mm:ss");
            Assert.AreEqual(11, SqlHistoryPanel.FormatClock(now.AddDays(-2)).Length, "跨日 MM-dd HH:mm");
        }
    }
}

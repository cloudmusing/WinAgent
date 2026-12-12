using System;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using WinAgent.Sql.Plugin;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// SqlProfileStore 档案存取与 DPAPI 往返（无库）。覆盖：临时文件+Replace 覆盖写、
    /// 同名去重、密码字段可选（默认不含）、DPAPI 加解密往返（CryptographicException
    //  环境按"往返不可用即跳过"口径——无用户 profile 的服务账号）。
    /// </summary>
    [TestFixture]
    public class SqlProfileStoreTests
    {
        private static string TempFile()
        {
            return Path.Combine(Path.GetTempPath(), "winagent-sqlprofiles-test-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
        }

        [TearDown]
        public void Cleanup()
        {
            // 每个测试自建自删；TearDown 兜底由测试自身 finally 处理（见用例内 try/finally）
        }

        [Test]
        public void SaveLoad_RoundtripsFields()
        {
            var file = TempFile();
            try
            {
                var store = new SqlProfileStore(file);
                store.Save(new[]
                {
                    new SqlProfile { Name = "dev", Server = @"localhost\sqlexpress", Database = "master", IntegratedAuth = true },
                    new SqlProfile { Name = "prod", Server = "db.corp,1433", Database = "appdb", IntegratedAuth = false, User = "sa" },
                });
                var loaded = store.Load();
                Assert.AreEqual(2, loaded.Count);
                Assert.AreEqual("dev", loaded[0].Name);
                Assert.AreEqual(@"localhost\sqlexpress", loaded[0].Server);
                Assert.IsTrue(loaded[0].IntegratedAuth);
                Assert.AreEqual("prod", loaded[1].Name);
                Assert.AreEqual("db.corp,1433", loaded[1].Server);
                Assert.AreEqual("sa", loaded[1].User);
                Assert.IsFalse(loaded[1].HasPassword, "未存密码的档案 HasPassword=false");
            }
            finally { try { File.Delete(file); } catch { } }
        }

        [Test]
        public void Load_MissingFile_ReturnsEmpty()
        {
            var store = new SqlProfileStore(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N") + ".json"));
            Assert.AreEqual(0, store.Load().Count);
        }

        [Test]
        public void Load_CorruptFile_ReturnsEmpty()
        {
            var file = TempFile();
            try
            {
                File.WriteAllText(file, "{ this is not json ]]");
                var store = new SqlProfileStore(file);
                Assert.AreEqual(0, store.Load().Count);
            }
            finally { try { File.Delete(file); } catch { } }
        }

        [Test]
        public void Overwrite_SameName_ReplacesNotDuplicates()
        {
            var file = TempFile();
            try
            {
                var store = new SqlProfileStore(file);
                store.Save(new[] { new SqlProfile { Name = "a", Server = "s1" } });
                var second = store.Load().ToList();
                second.RemoveAll(p => p.Name == "a");
                second.Add(new SqlProfile { Name = "a", Server = "s2" });
                store.Save(second);
                var loaded = store.Load();
                Assert.AreEqual(1, loaded.Count);
                Assert.AreEqual("s2", loaded[0].Server);
            }
            finally { try { File.Delete(file); } catch { } }
        }

        [Test]
        public void Dpapi_Roundtrip_OrUnavailable()
        {
            var salt = SqlProfileStore.NewSalt();
            var cipher = SqlProfileStore.ProtectPassword("p@ss w0rd!", salt);
            if (cipher == null)
            {
                Assert.Inconclusive("DPAPI 在此环境不可用（无用户 profile 的服务账号）——往返跳过");
                return;
            }
            StringAssert.DoesNotContain("p@ss", cipher, "密文不含明文");
            Assert.AreEqual("p@ss w0rd!", SqlProfileStore.UnprotectPassword(cipher, salt));
        }

        [Test]
        public void Dpapi_SaltIsNotSecret_DifferentSaltsDifferentCiphers()
        {
            var s1 = SqlProfileStore.NewSalt();
            var s2 = SqlProfileStore.NewSalt();
            Assert.AreNotEqual(s1, s2, "盐随机");
            var c1 = SqlProfileStore.ProtectPassword("x", s1);
            var c2 = SqlProfileStore.ProtectPassword("x", s2);
            if (c1 != null && c2 != null) Assert.AreNotEqual(c1, c2, "不同盐不同密文");
        }

        [Test]
        public void Dpapi_WrongSaltReturnsNull()
        {
            var salt = SqlProfileStore.NewSalt();
            var cipher = SqlProfileStore.ProtectPassword("secret", salt);
            if (cipher == null) { Assert.Inconclusive("DPAPI 不可用，跳过"); return; }
            Assert.IsNull(SqlProfileStore.UnprotectPassword(cipher, SqlProfileStore.NewSalt()), "错盐解不开（返回 null 不抛）");
        }

        [Test]
        public void Protect_EmptyPassword_ReturnsNull()
        {
            Assert.IsNull(SqlProfileStore.ProtectPassword("", SqlProfileStore.NewSalt()));
            Assert.IsNull(SqlProfileStore.ProtectPassword(null, SqlProfileStore.NewSalt()));
        }
    }

    /// <summary>
    /// SqlPaneState 并发/版本/事件语义（无库—— SqlConnection 仅构造不 Open；执行路径
    /// 走到"连接未打开"异常即真实覆盖闸获取/释放/结算链）。
    /// </summary>
    [TestFixture]
    public class SqlPaneStateTests
    {
        [Test]
        public void Initial_Snapshot_NotConnected()
        {
            var st = new SqlPaneState();
            var s = st.Snapshot();
            Assert.IsFalse(s.PanelOpen);
            Assert.IsFalse(s.Connected);
            Assert.AreEqual(0, s.ResultVersion);
        }

        [Test]
        public void SetEditor_FromUiAndTool_SnapshotsAndEvent()
        {
            var st = new SqlPaneState();
            st.SetEditor("SELECT 1", 3, 2);
            var s = st.Snapshot();
            Assert.AreEqual("SELECT 1", s.EditorText);
            Assert.AreEqual(3, s.SelStart);
            Assert.AreEqual(2, s.SelLength);

            string got = null;
            st.EditorChanged += t => got = t;
            st.SetEditorFromTool("SELECT 2");
            s = st.Snapshot();
            Assert.AreEqual("SELECT 2", s.EditorText);
            Assert.AreEqual(0, s.SelStart, "工具写回归零选区");
            Assert.AreEqual("SELECT 2", got, "EditorChanged 锁外触发且带新文");
        }

        [Test]
        public void EditEditor_FromTool_SnapshotsSelectionAndEvent()
        {
            // 2026-10-28 sql_edit_editor 写回路径：与 SetEditorFromTool 同构，选区落改动区
            var st = new SqlPaneState();
            string got = null;
            st.EditorChanged += t => got = t;
            st.EditEditorFromTool("aaa\nBBB\nccc", 4, 3);
            var s = st.Snapshot();
            Assert.AreEqual("aaa\nBBB\nccc", s.EditorText);
            Assert.AreEqual(4, s.SelStart, "选区=改动行行首偏移");
            Assert.AreEqual(3, s.SelLength, "选区长=改动区长度");
            Assert.AreEqual("aaa\nBBB\nccc", got, "EditorChanged 锁外触发且带新文");
        }

        [Test]
        public void FormatSqlException_WithBatch_QuotesSourceLine()
        {
            // 2026-10-28："(行 N)" 后附该行内容——"行 229 列名无效"直接看到行 229 是什么
            var batch = "CREATE PROC p\nAS\n  SET a.rightGO3 = NULL";
            var ex = NewSqlExceptionNumber(207, 3);
            var text = SqlPaneState.FormatSqlException(ex, batch);
            StringAssert.Contains("(行 3)", text);
            StringAssert.Contains("[3| SET a.rightGO3 = NULL]", text, "行摘录=去缩进的该行内容");
            // 无批文本（旧调用面）行为不变；行号越界不摘
            var noBatch = SqlPaneState.FormatSqlException(ex);
            StringAssert.Contains("(行 3)", noBatch);
            Assert.IsFalse(noBatch.Contains("[3|"), "无批文本不摘录");
            var oob = SqlPaneState.FormatSqlException(ex, "one line");
            Assert.IsFalse(oob.Contains("[3|"), "行号超出批文本行数不摘录");
        }

        [Test]
        public void RunBatch_NotConnected_ReturnsActionableError()
        {
            var st = new SqlPaneState();
            var res = st.RunBatchAsync("SELECT 1", 10, CancellationToken.None).GetAwaiter().GetResult();
            Assert.IsFalse(res.Ok);
            StringAssert.Contains("未连接", res.Error);
        }

        [Test]
        public async System.Threading.Tasks.Task ConnectAsync_SqlAuth_EmptyPasswordAllowed()
        {
            // 2026-10-23 用户裁定：数据库可能真没有密码——空密码登录合法，不得被参数校验拦下。
            // 断言口径：错误不再是"需要用户名与密码"的校验文案，而是走到了真实连接尝试
            //（127.0.0.1,1 回环毫秒级拒绝——确定性、不碰 DNS/外网）。
            var st = new SqlPaneState();
            var res = await st.ConnectAsync(new SqlConnectRequest
            {
                Server = "127.0.0.1,1",
                IntegratedAuth = false,
                User = "sa",
                Password = "",
            }, CancellationToken.None);
            Assert.IsFalse(res.Ok, "回环拒绝必然失败");
            StringAssert.DoesNotContain("用户名与密码", res.Error, "空密码不得被参数校验拦截");
        }

        [Test]
        public async System.Threading.Tasks.Task ConnectAsync_SqlAuth_MissingUserStillRejected()
        {
            var st = new SqlPaneState();
            var res = await st.ConnectAsync(new SqlConnectRequest
            {
                Server = "127.0.0.1,1",
                IntegratedAuth = false,
                User = "",
                Password = "x",
            }, CancellationToken.None);
            Assert.IsFalse(res.Ok);
            StringAssert.Contains("用户名", res.Error);
        }

        [Test]
        public void RunBatch_GateHeld_ReturnsBusyImmediately()
        {
            var st = new SqlPaneState();
            using (var hold = st.TestHoldGate())
            {
                Assert.IsNotNull(hold, "闸可占");
                var res = st.RunBatchAsync("SELECT 1", 10, CancellationToken.None).GetAwaiter().GetResult();
                Assert.IsFalse(res.Ok);
                StringAssert.Contains("连接忙", res.Error);
            }
            // 释放后可再进（未连接错误=闸已可用）
            var res2 = st.RunBatchAsync("SELECT 1", 10, CancellationToken.None).GetAwaiter().GetResult();
            StringAssert.Contains("未连接", res2.Error);
        }

        [Test]
        public void RunBatch_UnopenedConnection_SettlesLastBatchAndClearsBusy()
        {
            var st = new SqlPaneState();
            // 伪装已连接但连接未 Open：ExecuteCore 真实走到 SqlDataReader → InvalidOperationException
            st.TestMarkConnected("srv", "db", "user");
            int changed = 0;
            st.Changed += _ => changed++;
            var res = st.RunBatchAsync("SELECT 1", 5, CancellationToken.None).GetAwaiter().GetResult();
            Assert.IsFalse(res.Ok, "未打开连接执行失败");
            Assert.IsNotNull(res.Error);
            var s = st.Snapshot();
            Assert.IsFalse(s.Busy, "忙标志复位");
            Assert.AreEqual("SELECT 1", s.LastSql, "结算 LastSql");
            Assert.IsFalse(s.LastOk);
            Assert.IsFalse(string.IsNullOrEmpty(s.LastErrorSummary));
            Assert.IsNotNull(st.LastBatch, "LastBatch 面板渲染可用");
            Assert.GreaterOrEqual(changed, 1, "Changed 事件触发");
        }

        [Test]
        public void RunBatchSettle_BumpsResultVersion_QuietDoesNot()
        {
            // 2026-10-24 修回归：结算即推进版本（面板版本键控重渲染依赖它——此前工具执行结果
            // 从未真正同步进面板）；quiet（树懒加载）不打扰版本。
            var st = new SqlPaneState();
            st.TestMarkConnected("srv", "db", "u");
            int v0 = st.Snapshot().ResultVersion;
            var res = st.RunBatchAsync("SELECT 1", 5, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert.Greater(st.Snapshot().ResultVersion, v0, "非 quiet 批次结算推进版本");
            Assert.IsNotNull(st.LastBatch);
            int v1 = st.Snapshot().ResultVersion;
            var res2 = st.RunBatchAsync("SELECT 2", 5, System.Threading.CancellationToken.None, quiet: true).GetAwaiter().GetResult();
            Assert.AreEqual(v1, st.Snapshot().ResultVersion, "quiet 批次不推进版本（树懒加载不打扰）");
        }

        [Test]
        public void RunBatch_EchoFalse_SettlesButMarksNoEcho()
        {
            // 回显=面板总闸∧调用参数（2026-10-24 双控裁定）：echo:false 照常结算（get_state 可见）
            // 但批次 Echo=false——面板渲染闸据此跳过；默认 echo=true。
            var st = new SqlPaneState();
            st.TestMarkConnected("srv", "db", "u");
            var res = st.RunBatchAsync("SELECT 1", 5, System.Threading.CancellationToken.None, echo: false).GetAwaiter().GetResult();
            Assert.IsNotNull(st.LastBatch, "echo:false 仍结算");
            Assert.IsFalse(st.LastBatch.Echo, "批次标记不回显");
            var res2 = st.RunBatchAsync("SELECT 2", 5, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert.IsTrue(st.LastBatch.Echo, "默认回显");
        }

        [Test]
        public void Reset_ClearsConnectionAndBumpsVersion_KeepsDraft()
        {
            var st = new SqlPaneState();
            st.SetEditorFromTool("SELECT keepme");
            st.TestMarkConnected("srv", "db", "user");
            var v1 = st.Snapshot().ResultVersion;
            st.Reset();
            var s = st.Snapshot();
            Assert.Greater(s.ResultVersion, v1, "版本推进（在途回写作废）");
            Assert.IsFalse(s.Connected);
            Assert.IsNull(st.LastBatch);
            Assert.AreEqual("SELECT keepme", s.EditorText, "编辑器草稿跨 Reset 保留");
        }

        [Test]
        public void Disconnect_WhileExecuting_Refuses()
        {
            var st = new SqlPaneState();
            using (var hold = st.TestHoldGate())
            {
                Assert.IsNotNull(hold);
                var err = st.Disconnect();
                StringAssert.Contains("先取消", err);
            }
        }

        [Test]
        public void FatalDetection_ClassAndNetworkNumbers()
        {
            // 不打真库：语义函数直测（编号清单=方案 v2 §2.3 致命错误清单 + 2026-11-11
            // VPN/网卡切换实录补 64/121/10060）
            var fatal = new[] { 232, 233, 10053, 10054, 10060, 64, 121, -2, 18456, 4060 };
            foreach (var n in fatal)
            {
                var ex = NewSqlExceptionNumber(n);
                Assert.IsTrue(SqlPaneState.IsFatal(ex), "Number " + n + " 应判致命");
            }
            Assert.IsFalse(SqlPaneState.IsFatal(NewSqlExceptionNumber(208)), "普通对象错误不判致命");
        }

        [Test]
        public void MarksConnectionBroken_StateAuthoritative_TimeoutDoesNotBreak()
        {
            // 2026-11-11 根因实录：一次 -2 命令超时把整个页签打成"已断开"，此后所有工具拒跑
            // 且无自愈路径（只能手动重连）。断线判据以连接对象 State 为准——超时后连接仍
            // Open=语句失败；只有网络断族在 State 未及刷新时仍按致命处理。
            Assert.IsFalse(SqlPaneState.MarksConnectionBroken(NewSqlExceptionNumber(-2), System.Data.ConnectionState.Open),
                "命令超时 + 连接仍 Open = 语句失败，不是会话断");
            Assert.IsTrue(SqlPaneState.MarksConnectionBroken(NewSqlExceptionNumber(-2), System.Data.ConnectionState.Broken),
                "连接对象自己已 Broken 才算断线");
            Assert.IsTrue(SqlPaneState.MarksConnectionBroken(NewSqlExceptionNumber(-2), System.Data.ConnectionState.Closed),
                "State=Closed 同样断线");
            Assert.IsFalse(SqlPaneState.MarksConnectionBroken(NewSqlExceptionNumber(208), System.Data.ConnectionState.Open),
                "普通 T-SQL 错误（无效对象）不断线");
            Assert.IsTrue(SqlPaneState.MarksConnectionBroken(NewSqlExceptionNumber(10054), System.Data.ConnectionState.Open),
                "网络断错误号在 State 未刷新时仍置断线");
            Assert.IsTrue(SqlPaneState.MarksConnectionBroken(new InvalidOperationException("boom"), System.Data.ConnectionState.Closed),
                "任何异常伴随 Closed/Broken 都算断线");
            Assert.IsFalse(SqlPaneState.MarksConnectionBroken(new InvalidOperationException("boom"), System.Data.ConnectionState.Open),
                "非 SqlException 且连接健康 = 不断线");
        }

        [Test]
        public void ReconnectWithoutRecoverableSession_ReturnsActionableMessage()
        {
            var st = new SqlPaneState();
            var res = st.ReconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.IsFalse(res.Ok);
            StringAssert.Contains("没有可恢复的连接", res.Error);

            // TestMarkConnected 只伪装连接态、无留存连接串 → 同样不猜凭据，给可行动文案
            st.TestMarkConnected("srv", "db", "u");
            var res2 = st.ReconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.IsFalse(res2.Ok);
            StringAssert.Contains("请用户在右栏 SQL 页签", res2.Error);
        }

        [Test]
        public void FormatSqlException_IncludesNumberAndMessage()
        {
            var ex = NewSqlExceptionNumber(208);
            var text = SqlPaneState.FormatSqlException(ex);
            StringAssert.Contains("208", text);
            Assert.IsFalse(text.Contains("ConnectionString"), "永不回显连接串");
        }

        [Test]
        public void TreeSqlBuilders_ObjectLists_QuoteDbAndUseThreePartNaming()
        {
            var db = "my]db";
            StringAssert.Contains("[my]]db].sys.tables", SqlPaneState.TablesSql(db));
            StringAssert.Contains("t.type = 'U'", SqlPaneState.TablesSql(db));
            StringAssert.Contains("[my]]db].sys.views", SqlPaneState.ViewsSql(db));
            StringAssert.Contains("[my]]db].sys.synonyms", SqlPaneState.SynonymsSql(db));
            StringAssert.Contains("base_object_name", SqlPaneState.SynonymsSql(db));
            StringAssert.Contains("[my]]db].sys.objects", SqlPaneState.ProcsSql(db));
            StringAssert.Contains("('P','PC')", SqlPaneState.ProcsSql(db));
            StringAssert.Contains("('FN','FS')", SqlPaneState.ScalarFuncsSql(db));
            StringAssert.Contains("('IF','TF','FT')", SqlPaneState.TableFuncsSql(db));
            StringAssert.Contains("[my]]db].sys.sequences", SqlPaneState.SequencesSql(db));
        }

        [Test]
        public void TreeSqlBuilders_TableScoped_EscapeObjectId()
        {
            var cols = SqlPaneState.ColumnsSql("a]b", "sch]", "t]1");
            StringAssert.Contains("OBJECT_ID(N'[a]]b].[sch]]].[t]]1]')", cols);
            // 2026-10-24 用户需求（列提示显示数据类型+NULL性/默认值/IDENTITY/主键）：
            // 行 = {name, type, null, default, identity, pk} 六列（视图全 2005+ 兼容——2008 实测库安全）
            StringAssert.Contains("sys.types", cols);
            StringAssert.Contains("c.max_length = -1 THEN 'max'", cols);
            StringAssert.Contains("c.max_length / 2", cols, "nvarchar/nchar 字节数折半成字符数");
            StringAssert.Contains("c.precision) + ',' + CONVERT(varchar(10), c.scale)", cols, "decimal(p,s) 双参");
            StringAssert.Contains("c.is_nullable = 1 THEN 'NULL' ELSE 'NOT NULL'", cols);
            StringAssert.Contains("sys.default_constraints", cols, "默认值定义（LEFT JOIN 无默认不丢行）");
            StringAssert.Contains("c.is_identity = 1 THEN 'IDENTITY'", cols);
            StringAssert.Contains("kc.type = 'PK'", cols, "主键列标记（key_constraints+index_columns EXISTS）");
            var keys = SqlPaneState.KeysSql("a]b", "s", "t");
            StringAssert.Contains("key_constraints", keys);
            StringAssert.Contains("foreign_keys", keys);
            StringAssert.Contains("('PK','UQ')", keys);
            var idx = SqlPaneState.IndexesSql("a", "s", "t");
            StringAssert.Contains("sys.indexes", idx);
            StringAssert.Contains("i.name IS NOT NULL", idx);
            StringAssert.Contains("sys.triggers", SqlPaneState.TriggersSql("a", "s", "t"));
        }

        /// <summary>SqlException 构造带 Number（仅格式化/判定路径用，不触网）。</summary>
        private static SqlException NewSqlExceptionNumber(int number, int lineNumber = 0)
        {
            try
            {
                var ctor = typeof(SqlException).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0];
                var errorCtor = typeof(SqlError).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .OrderBy(c => c.GetParameters().Length).First();
                // SqlError(int infoNumber, byte errorState, byte errorClass, string server, string errorMessage, string procedure, int lineNumber)
                var error = errorCtor.Invoke(new object[] { number, (byte)1, (byte)16, "srv", "test error", "proc", lineNumber });
                var collection = typeof(SqlErrorCollection).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0].Invoke(null);
                typeof(SqlErrorCollection).GetMethod("Add", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(collection, new[] { error });
                return (SqlException)ctor.Invoke(new[] { "test", collection, null });
            }
            catch
            {
                Assert.Inconclusive("SqlException 私有构造在此运行时不可反射（net472 版本差异）");
                return null;
            }
        }
    }

    /// <summary>SqlResultFormatter 截断与格式口径（无库纯数据）。</summary>
    [TestFixture]
    public class SqlResultFormatterTests
    {
        [Test]
        public void ErrorResult_RendersErrorLine()
        {
            var res = SqlBatchResult.Fail("boom");
            var text = SqlResultFormatter.Format(res, "srv", "db");
            StringAssert.Contains("ERROR", text);
            StringAssert.Contains("boom", text);
        }

        [Test]
        public void CancelledResult_RendersCancelled()
        {
            var res = new SqlBatchResult { Cancelled = true, ElapsedMs = 12 };
            StringAssert.Contains("已取消", SqlResultFormatter.Format(res, "s", "d"));
        }

        [Test]
        public void Rows_TruncatedAt500()
        {
            var set = new SqlResultSet();
            set.Columns.Add("id");
            for (int i = 0; i < 600; i++) set.Rows.Add(new System.Collections.Generic.List<string> { i.ToString() });
            set.TotalRows = 600;
            var res = new SqlBatchResult { Ok = true };
            res.Sets.Add(set);
            var text = SqlResultFormatter.Format(res, "s", "d");
            StringAssert.Contains("前 500 行", text);
            StringAssert.DoesNotContain("| 599 |", text);
        }

        [Test]
        public void Cell_PipeAndNewline_Escaped()
        {
            var set = new SqlResultSet();
            set.Columns.Add("v");
            set.Rows.Add(new System.Collections.Generic.List<string> { "a|b\nc" });
            var res = new SqlBatchResult { Ok = true };
            res.Sets.Add(set);
            var text = SqlResultFormatter.Format(res, "s", "d");
            StringAssert.DoesNotContain("a|b", text.TrimEnd());   // 管道被转义
            StringAssert.Contains("a\\|b", text);
        }

        [Test]
        public void Messages_AndMetadataHeader_Present()
        {
            var res = new SqlBatchResult { Ok = true, ElapsedMs = 42 };
            res.Messages.Add("(3 行受影响)");
            var text = SqlResultFormatter.Format(res, "srv1", "db1");
            StringAssert.Contains("(3 行受影响)", text);
            StringAssert.Contains("server=srv1", text);
            StringAssert.Contains("database=db1", text);
            StringAssert.Contains("elapsed=42ms", text);
        }
    }
}

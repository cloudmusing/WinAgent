using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 多连接回归（2026-10-29 每页签独立连接，VS Code mssql 模型）：
    /// SwapDefault/Scope 工具跟随、目录缓存随会话（两实例同名库不串——评审 P0 修订）、
    /// 页签独占会话、左树浏览连接独立、页签注册表解析（AI 指定 tab）。
    /// </summary>
    [TestFixture]
    public class SqlMultiSessionTests
    {
        [SetUp]
        public void SetUp()
        {
            SqlPaneState.Default.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            SqlPaneState.Default.Reset();
            // 恢复单连接语义：Default 回到自身（测试里 swap 过的话）
            SqlPaneState.SwapDefault(SqlPaneState.Default);
        }

        [Test]
        public void SwapDefault_ToolsFollowActiveSession()
        {
            var a = new SqlPaneState();
            var b = new SqlPaneState();
            SqlPaneState.SwapDefault(a);
            Assert.AreSame(a, SqlPaneState.Default);
            Assert.AreSame(a.Catalog, SqlCatalogCache.Default, "SqlCatalogCache.Default 转发到活动会话缓存");

            SqlPaneState.SwapDefault(b);
            Assert.AreSame(b, SqlPaneState.Default);
            Assert.AreSame(b.Catalog, SqlCatalogCache.Default);
            SqlPaneState.SwapDefault(null);   // null 拒绝
            Assert.AreSame(b, SqlPaneState.Default);
        }

        [Test]
        public void Scope_OverridesDefault_OnlyWithinUsing()
        {
            // AI 指定页签的执行作用域：Enter(tab) 期间 Default=该页签会话，退出还原（可嵌套）
            var a = new SqlPaneState();
            var b = new SqlPaneState();
            SqlPaneState.SwapDefault(a);
            using (SqlPaneState.Scope(b))
            {
                Assert.AreSame(b, SqlPaneState.Default, "作用域内 Default=目标页签会话");
                using (SqlPaneState.Scope(a)) Assert.AreSame(a, SqlPaneState.Default, "嵌套作用域内层优先");
                Assert.AreSame(b, SqlPaneState.Default, "内层退出回外层");
            }
            Assert.AreSame(a, SqlPaneState.Default, "作用域退出还原全局活动页签");
        }

        [Test]
        public void Scope_Null_IsNoOp()
        {
            var a = new SqlPaneState();
            SqlPaneState.SwapDefault(a);
            using (SqlPaneState.Scope(null))
                Assert.AreSame(a, SqlPaneState.Default, "解析失败=不改 Default（不悄悄落到别页签）");
            Assert.AreSame(a, SqlPaneState.Default);
        }

        [Test]
        public void TabRegistry_ResolveIndexTitleAndActive()
        {
            var s1 = new SqlPaneState();
            var s2 = new SqlPaneState();
            var owner = new object();
            SqlTabRegistry.Publish(owner, new[]
            {
                new SqlTabInfo { Title = "查询 1", State = s1 },
                new SqlTabInfo { Title = "dbo.T", State = s2 },
            }, 1);
            try
            {
                string err;
                Assert.AreSame(s2, SqlTabRegistry.Active.State, "Active=活动页签（发布方指定）");
                Assert.AreSame(s2, SqlTabRegistry.Resolve("", out err).State, "空=活动页签");
                Assert.IsNull(err);
                Assert.AreSame(s2, SqlTabRegistry.Resolve("active", out err).State);
                Assert.AreSame(s1, SqlTabRegistry.Resolve("1", out err).State, "纯数字=1 基序号");
                Assert.AreSame(s2, SqlTabRegistry.Resolve("dbo.T", out err).State, "标题精确匹配");
                Assert.IsNull(SqlTabRegistry.Resolve("9", out err), "越界=解析失败");
                Assert.IsNotNull(err, "失败必须给可行动文案");
                Assert.AreEqual(2, SqlTabRegistry.Tabs.Count);

                using (SqlTabRegistry.Enter("1", out err))
                {
                    Assert.IsNull(err);
                    Assert.AreSame(s1, SqlPaneState.Default, "Enter=Default 指向目标页签");
                }
                Assert.AreNotSame(s1, SqlPaneState.Default, "退出还原（回到原来的全局 Default）");
            }
            finally { SqlTabRegistry.Clear(owner); }
        }

        /// <summary>2026-10-31 用户实录：活动页签=「查询 3」，模型传 tab="3"（1 基序号命中
        /// 3 号页签「查询 4」），sql_get_state 却把 target tab 写成 UI 活动页签，用户看到
        /// 别页签的代码被当成「查询 3」的内容。目标标注必须跟随实际命中的页签。</summary>
        [Test]
        public void TabRegistry_Target_ReportsExplicitTab_NotUiActive()
        {
            var s1 = new SqlPaneState();
            var s2 = new SqlPaneState();
            var s3 = new SqlPaneState();
            s2.SetEditor("SELECT 222;", 0, 0);
            s3.SetEditor("SELECT 333;", 0, 0);
            var owner = new object();
            SqlTabRegistry.Publish(owner, new[]
            {
                new SqlTabInfo { Title = "查询 2", State = s1 },
                new SqlTabInfo { Title = "查询 3", State = s2 },
                new SqlTabInfo { Title = "查询 4", State = s3 },
            }, 1);
            try
            {
                string err;
                Assert.AreEqual("查询 3", SqlTabRegistry.Target.Title, "无作用域=目标即活动页签");

                using (SqlTabRegistry.Enter("3", out err))
                {
                    Assert.IsNull(err);
                    Assert.AreEqual(3, SqlTabRegistry.Target.Index, "纯数字=1 基序号");
                    Assert.AreEqual("查询 4", SqlTabRegistry.Target.Title);
                    Assert.AreEqual("3", SqlTabRegistry.TargetArgument);
                    Assert.AreSame(s3, SqlPaneState.Default);

                    var state = SqlTools.GetState();
                    StringAssert.Contains("target tab: 页签 3「查询 4」", state, "目标必须是实际命中的页签");
                    StringAssert.Contains("not the UI active tab", state, "非活动目标要显式点明（防目标漂移）");
                    StringAssert.Contains("SELECT 333;", state);
                    Assert.IsFalse(state.Contains("SELECT 222;"), "编辑器 dump 只能是被命中页签的代码");
                }
                Assert.AreEqual("查询 3", SqlTabRegistry.Target.Title, "退出还原为活动页签");
                Assert.IsNull(SqlTabRegistry.TargetArgument);
            }
            finally { SqlTabRegistry.Clear(owner); }
        }

        [Test]
        public void TabRegistry_ClearOnlyByOwner_AndTabArg()        {
            var owner = new object();
            var other = new object();
            SqlTabRegistry.Publish(owner, new[] { new SqlTabInfo { Title = "查询 1", State = new SqlPaneState() } }, 0);
            SqlTabRegistry.Clear(other);
            Assert.AreEqual(1, SqlTabRegistry.Tabs.Count, "非属主 Clear 不撤表（旧面板 Shutdown 不砸新面板）");
            SqlTabRegistry.Clear(owner);
            Assert.AreEqual(0, SqlTabRegistry.Tabs.Count);
            string err;
            Assert.IsNull(SqlTabRegistry.Resolve("", out err), "无页签=解析失败");
            StringAssert.Contains("ERROR", err);

            Assert.AreEqual("2", SqlTabRegistry.TabArg("{\"tab\":2}"));
            Assert.AreEqual("dbo.T", SqlTabRegistry.TabArg("{\"tab\":\"dbo.T\"}"));
            Assert.IsNull(SqlTabRegistry.TabArg("{}"));
            Assert.IsNull(SqlTabRegistry.TabArg(null));
        }

        [Test]
        public void Catalog_PerInstance_SameDbNoCrossContamination()
        {
            var a = new SqlPaneState();
            var b = new SqlPaneState();
            Assert.AreNotSame(a.Catalog, b.Catalog, "每会话自持缓存（评审 P0：static 绑死初始实例的旧实现）");

            a.Catalog.TestSeedObjects("master", new List<CatalogObject> { new CatalogObject { Kind = "table", Schema = "dbo", Name = "from_server_A" } });
            b.Catalog.TestSeedObjects("master", new List<CatalogObject> { new CatalogObject { Kind = "table", Schema = "dbo", Name = "from_server_B" } });

            SqlPaneState.SwapDefault(a);
            var namesA = SqlCatalogCache.Default.GetObjects("master").Select(o => o.Name).ToList();
            SqlPaneState.SwapDefault(b);
            var namesB = SqlCatalogCache.Default.GetObjects("master").Select(o => o.Name).ToList();

            CollectionAssert.AreEqual(new[] { "from_server_A" }, namesA, "会话 A 只见自己的目录");
            CollectionAssert.AreEqual(new[] { "from_server_B" }, namesB, "同名库不串数据（评审 P0 场景）");
        }

        [Test]
        public void IndependentGates_SessionsParallel()
        {
            var a = new SqlPaneState();
            var b = new SqlPaneState();
            using (a.TestHoldGate())
            {
                var releaser = b.TestHoldGate();
                Assert.IsNotNull(releaser, "会话 B 的闸独立可用（A 持闸不影响 B——每实例自持闸）");
                releaser.Dispose();
            }
        }

        // ── 会话身份（2026-10-27 用户实录：连接新库把旧连接顶掉——旧判定只比服务器+用户）──

        private static SqlPaneSnapshot SnapOf(string server, string db, string user)
        {
            return new SqlPaneSnapshot { Connected = true, Server = server, Database = db, User = user };
        }

        [Test]
        public void MatchesProfile_DatabaseInIdentity_SameServerUserDifferentDbNotSame()
        {
            var p = new SqlProfile { Server = "srv", Database = "db2", User = "sa" };
            Assert.IsFalse(SqlPaneState.MatchesProfile(SnapOf("srv", "db1", "sa"), p),
                "同服务器同用户连不同库 ≠ 同一会话——旧判定漏比库，重连把旧连接 Dispose 顶掉（单连接退化根因）");
            Assert.IsTrue(SqlPaneState.MatchesProfile(SnapOf("srv", "db2", "sa"), p), "同目标命中（断线重连复用原实例）");
            Assert.IsFalse(SqlPaneState.MatchesProfile(SnapOf("srvX", "db2", "sa"), p), "不同服务器 ≠ 同一会话");
            Assert.IsFalse(SqlPaneState.MatchesProfile(SnapOf("srv", "db2", "sa2"), p), "SQL 认证用户不同 ≠ 同一会话");
        }

        [Test]
        public void MatchesProfile_IntegratedAuthByFlag_NotUserString()
        {
            var p = new SqlProfile { Server = "srv", Database = "db", IntegratedAuth = true };   // Windows 认证档案无 User
            var winSnap = new SqlPaneSnapshot { Connected = true, Server = "srv", Database = "db", IntegratedAuth = true, User = "DOMAIN\\me" };
            Assert.IsTrue(SqlPaneState.MatchesProfile(winSnap, p),
                "Windows 认证比 IntegratedAuth 标志——快照 User=DOMAIN\\me 与档案空 User 直接比对恒不中（旧✓标记/复用全失效）");
            Assert.IsFalse(SqlPaneState.MatchesProfile(SnapOf("srv", "db", "sa"), p), "认证方式不同（快照 SQL/档案 Windows）≠ 同一会话");
        }

        [Test]
        public void MatchesProfile_EmptyProfileDbWildcard_BrokenStillMatches()
        {
            var noDb = new SqlProfile { Server = "srv", User = "sa" };   // 不指定初始目录=连服务器默认库，无库身份
            Assert.IsTrue(SqlPaneState.MatchesProfile(SnapOf("srv", "master", "sa"), noDb),
                "空库档案通配——重复连同一档案不堆新会话");
            var broken = new SqlPaneSnapshot { Connected = true, ConnectionBroken = true, Server = "srv", Database = "db", User = "sa" };
            var p = new SqlProfile { Server = "srv", Database = "db", User = "sa" };
            Assert.IsTrue(SqlPaneState.MatchesProfile(broken, p), "断线会话仍按身份命中——原实例重连恢复，不另开新会话");
            Assert.IsFalse(SqlPaneState.MatchesProfile(new SqlPaneSnapshot { Server = "srv", Database = "db", User = "sa" }, p),
                "未连接的快照不命中（谈不上身份）");
        }

        // ── sql_reconnect（2026-11-11：AI 断线自愈）──

        [Test]
        public void ReconnectTool_NoSession_ActionableError_NeverAutoConnects()
        {
            var msg = SqlTools.Reconnect(CancellationToken.None).GetAwaiter().GetResult();
            StringAssert.Contains("SQL 面板未连接", msg);
            Assert.IsFalse(SqlPaneState.Default.Snapshot().Connected, "工具永不自动连接（硬不变式）");
        }

        [Test]
        public void ReconnectTool_ConnectedWithoutRetainedString_DoesNotGuessCredentials()
        {
            SqlPaneState.Default.TestMarkConnected("srv", "db", "u");
            var msg = SqlTools.Reconnect(CancellationToken.None).GetAwaiter().GetResult();
            StringAssert.Contains("没有可恢复的连接", msg);
            StringAssert.Contains("请用户在右栏 SQL 页签", msg);
        }

        [Test]
        public void ReconnectPreview_DisclosesSameTargetAndNewSessionSemantics()
        {
            SqlPaneState.Default.TestMarkConnected("srv", "db", "u");
            var text = SqlTools.BuildReconnectPreview("{}");
            StringAssert.Contains("重连 SQL 会话", text);
            StringAssert.Contains("已连接 srv/db", text);
            StringAssert.Contains("无需重连", text, "健康连接显式劝退");
            StringAssert.Contains("不读档案", text);
            StringAssert.Contains("#temp", text);
            Assert.IsFalse(text.Contains("ConnectionString"), "永不回显连接串");
        }
    }

    /// <summary>
    /// 面板侧多连接（2026-10-29 用户裁定）：页签独占连接可并发、左树=独立浏览连接、
    /// AI 经页签注册表指定目标（不抢焦点）。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlMultiSessionPaneTests
    {
        [SetUp]
        public void SetUp()
        {
            SqlPaneState.Default.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            SqlPaneState.Default.Reset();
            SqlPaneState.SwapDefault(SqlPaneState.Default);
        }

        private static SqlPane NewPane()
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            pane.Measure(new System.Windows.Size(1000, 700));
            pane.Arrange(new System.Windows.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            return pane;
        }

        private static void Pump()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        private static bool PumpUntil(Func<bool> cond, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (cond()) return true;
                Pump();
                Thread.Sleep(10);
            }
            return cond();
        }

        [Test]
        public void Tabs_OwnIndependentSessions()
        {
            // 2026-10-29 用户裁定：每页签独立连接——三张页签=三个 SqlPaneState（闸/目录/连接互不共享）
            var pane = NewPane();
            try
            {
                pane.GuiTestAddTab();
                pane.GuiTestAddTab();
                Assert.AreEqual(3, pane.GuiTestTabCount);
                var s0 = pane.GuiTestTabSessionAt(0);
                var s1 = pane.GuiTestTabSessionAt(1);
                var s2 = pane.GuiTestTabSessionAt(2);
                Assert.AreNotSame(s0, s1, "页签 1 独占连接");
                Assert.AreNotSame(s1, s2, "页签 2 独占连接");
                Assert.AreNotSame(s0.Catalog, s2.Catalog, "目录缓存随页签会话隔离");
                Assert.AreSame(s2, pane.GuiTestState, "活动页签（最后新建）的会话即面板当前会话");
                Assert.AreSame(s2, SqlPaneState.Default, "AI 默认共享活动页签连接");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ActivateTab_SwitchesDefault_KeepsEachDocument()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestEditor.Text = "SELECT 'tab0'";
                pane.GuiTestAddTab();
                pane.GuiTestEditor.Text = "SELECT 'tab1'";
                pane.GuiTestSwitchTab(0);
                Assert.AreEqual("SELECT 'tab0'", pane.GuiTestEditor.Text, "切页签取回自己的文档");
                Assert.AreSame(pane.GuiTestTabSessionAt(0), pane.GuiTestState);
                Assert.AreSame(pane.GuiTestTabSessionAt(0), SqlPaneState.Default, "Default 随活动页签切换");
                pane.GuiTestSwitchTab(1);
                Assert.AreEqual("SELECT 'tab1'", pane.GuiTestEditor.Text);
                Assert.AreSame(pane.GuiTestTabSessionAt(1), SqlPaneState.Default);
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void NewTab_InheritsActiveTarget_WithoutStealingConnection()
        {
            // 新页签复制活动页签的目标并自动连接（缺密码=保持未连接待 F5 提示）；连接实例不共享
            var pane = NewPane();
            try
            {
                var target = new SqlTabRestore { Server = "srvA", Database = "dbA", User = "sa" };
                pane.AddTab("SELECT 1", null, target);
                var t = pane.GuiTestTabTargetAt(1);
                Assert.IsNotNull(t, "新页签记下目标");
                Assert.AreEqual("srvA", t.Server);
                Assert.AreEqual("dbA", t.Database);

                pane.GuiTestAddTab();   // 无 target 参数=继承活动页签目标
                var t2 = pane.GuiTestTabTargetAt(2);
                Assert.IsNotNull(t2, "继承目标");
                Assert.AreEqual("srvA", t2.Server, "复制活动页签目标（不共享连接实例）");
                Assert.AreNotSame(pane.GuiTestTabSessionAt(1), pane.GuiTestTabSessionAt(2));
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void BackgroundTabResult_MarksUnread_NoFocusSteal()
        {
            // 2026-10-29 用户裁定「AI 不抢焦点」：后台页签执行完成=页签头亮未读点，活动页签不动
            var pane = NewPane();
            try
            {
                pane.GuiTestEditor.Text = "SELECT 'active'";
                pane.GuiTestAddTab();
                pane.GuiTestEditor.Text = "SELECT 'background'";
                pane.GuiTestSwitchTab(0);

                var bg = pane.GuiTestTabSessionAt(1);
                bg.TestMarkConnected("srvB", "dbB", "sa");
                bg.RunBatchAsync("SELECT 1", 5, CancellationToken.None).GetAwaiter().GetResult();
                Assert.IsTrue(PumpUntil(() => pane.GuiTestTabUnreadAt(1), 3000), "后台页签完成 → 未读点亮");
                Assert.IsFalse(pane.GuiTestTabUnreadAt(0), "活动页签不亮未读");
                Assert.AreEqual("SELECT 'active'", pane.GuiTestEditor.Text, "不抢焦点：活动页签文档不动");
                Assert.AreSame(pane.GuiTestTabSessionAt(0), pane.GuiTestState, "活动页签未切换");
                Assert.AreEqual(2, pane.GuiTestTabCount, "后台完成不新建页签");

                pane.GuiTestSwitchTab(1);
                Assert.IsFalse(pane.GuiTestTabUnreadAt(1), "切过去即消未读点");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void DisconnectCurrent_OnlyResetsActiveTabSession()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestAddTab();
                var s0 = pane.GuiTestTabSessionAt(0);
                var s1 = pane.GuiTestTabSessionAt(1);
                s0.TestMarkConnected("srvA", "dbA", "sa");
                s1.TestMarkConnected("srvB", "dbB", "sa");
                var t = (System.Threading.Tasks.Task)typeof(SqlPane)
                    .GetMethod("DisconnectCurrentAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(pane, null);
                t.Wait(5000);
                Pump();
                Assert.IsFalse(s1.Snapshot().Connected, "活动页签（1）断开");
                Assert.IsTrue(s0.Snapshot().Connected, "非活动页签（0）连接毫发无损");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void BrowseSession_SeparateFromTabs_LiveStateOnlyTwo()
        {
            // 左树连接=独立浏览连接：树行在线态只由浏览连接决定（2），页签连接不上树（0）
            var pane = NewPane();
            try
            {
                var tabState = pane.GuiTestTabSessionAt(0);
                tabState.TestMarkConnected("srvT", "dbT", "sa");
                var tabProfile = new SqlProfile { Name = "tab-profile", Server = "srvT", Database = "dbT", User = "sa" };
                Assert.AreEqual(0, pane.GetProfileLiveState(tabProfile), "页签连接不算树在线（浏览连接独立）");

                var browse = new SqlPaneState();
                browse.TestMarkConnected("srvB", "dbB", "sa");
                var dict = (Dictionary<string, SqlPaneState>)typeof(SqlPane)
                    .GetField("_browse", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .GetValue(pane);
                dict["browse-profile"] = browse;
                var browseProfile = new SqlProfile { Name = "browse-profile", Server = "srvB", Database = "dbB", User = "sa" };
                Assert.AreEqual(2, pane.GetProfileLiveState(browseProfile), "浏览连接在线=2（树绿点）");
                Assert.AreSame(browse, pane.GuiTestBrowseSessionAt("browse-profile"));
                var resolve = pane.GuiTestTreeResolveProfileSession;
                Assert.IsNotNull(resolve, "树已接浏览连接解析");
                Assert.AreSame(browse, resolve(browseProfile), "树行懒加载走它自己的浏览连接");
                Assert.IsNull(resolve(new SqlProfile { Name = "none", Server = "srvX" }), "无浏览连接=null");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void DisconnectProfile_OnlyResetsBrowseSession()
        {
            var pane = NewPane();
            try
            {
                var tabState = pane.GuiTestTabSessionAt(0);
                tabState.TestMarkConnected("srvT", "dbT", "sa");
                var browse = new SqlPaneState();
                browse.TestMarkConnected("srvB", "dbB", "sa");
                var dict = (Dictionary<string, SqlPaneState>)typeof(SqlPane)
                    .GetField("_browse", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .GetValue(pane);
                dict["p-browse"] = browse;
                var p = new SqlProfile { Name = "p-browse", Server = "srvB", Database = "dbB", User = "sa" };

                typeof(SqlPane).GetMethod("DisconnectProfile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(pane, new object[] { p });

                Assert.IsFalse(browse.Snapshot().Connected, "浏览连接断开");
                Assert.IsFalse(dict.ContainsKey("p-browse"), "浏览连接出表（下次右键重连新实例）");
                Assert.IsTrue(tabState.Snapshot().Connected, "页签连接毫发无损（树断开不动页签）");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void RebuildTree_RefilledAndRewired()
        {
            // RebuildTree 重建实例必须重接事件+重灌档案（历史回归：重建后左栏空白/双击哑）
            var pane = NewPane();
            try
            {
                pane.GuiTestRebuildTree();
                var tree = typeof(SqlPane).GetField("_tree", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .GetValue(pane);
                foreach (var name in new[] { "AddConnectionRequested", "EditProfileRequested",
                    "ConnectProfileRequested", "DisconnectProfileRequested", "QueryTextRequested" })
                {
                    var dlg = typeof(SqlServerTree).GetField(name,
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                        .GetValue(tree) as Delegate;
                    Assert.IsNotNull(dlg, name + " 有订阅（重建后重接）");
                }
                var tv = typeof(SqlServerTree).GetField("_tree", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .GetValue(tree) as System.Windows.Controls.TreeView;
                int expect = SqlProfileStore.Default.Load().Count;
                Assert.AreEqual(expect, tv == null ? -1 : tv.Items.Count, "重建后的树必须重灌档案（漏灌=左栏空白）");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void TreeDoubleClick_GatedByBrowseLiveState_MenuMatches()
        {
            // 树消费口径（2026-10-29 浏览连接）：未连行双击=连接；在线行双击=展开不重连；
            // 右键菜单：未连[连接/新建查询/编辑/删除] 在线[新建查询/刷新/断开/编辑]
            var tree = new SqlServerTree(new SqlPaneState());
            var profiles = SqlProfileStore.Default.Load();
            if (profiles.Count < 2) Assert.Ignore("本机档案不足 2 条（在线态门控需两行）");
            var liveMap = new Dictionary<string, int>
            {
                { profiles[0].Name, 0 },
                { profiles[1].Name, 2 },
            };
            tree.ProfileLiveState = p =>
            {
                int v;
                return liveMap.TryGetValue(p.Name ?? "", out v) ? v : 0;
            };
            tree.Refresh();

            int fired = 0;
            tree.ConnectProfileRequested += p => fired++;
            var servers = typeof(SqlServerTree).GetField("_servers",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(tree) as System.Collections.IEnumerable;
            var list = servers.Cast<object>().ToList();
            var fldItem = list[0].GetType().GetField("Item");
            var raiseDbl = new Action<object>(entry =>
            {
                var it = (System.Windows.Controls.TreeViewItem)fldItem.GetValue(entry);
                it.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = System.Windows.Controls.Control.MouseDoubleClickEvent });
            });
            raiseDbl(list[1]);   // LiveState=2 浏览在线
            Assert.AreEqual(0, fired, "在线行双击不重连（不丢 #temp）");
            raiseDbl(list[0]);   // LiveState=0 未连
            Assert.AreEqual(1, fired, "未连行双击=建浏览连接");

            var build = typeof(SqlServerTree).GetMethod("BuildServerMenu",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var entryType = typeof(SqlServerTree).GetNestedType("ServerEntry",
                System.Reflection.BindingFlags.NonPublic);
            var fldLive = entryType.GetField("LiveState");
            var fldProfile = entryType.GetField("Profile");
            var hdrsOf = new Func<object, string[]>(menuObj =>
            {
                var menu = menuObj as System.Windows.Controls.ContextMenu;
                return menu.Items.OfType<System.Windows.Controls.MenuItem>()
                    .Select(m => m.Header as string).ToArray();
            });
            object MkEntry(int live)
            {
                var e = System.Activator.CreateInstance(entryType);
                fldLive.SetValue(e, live);
                fldProfile.SetValue(e, new SqlProfile { Name = "p" + live });
                return e;
            }
            CollectionAssert.AreEqual(new[] { "新建查询", "刷新", "断开", "编辑连接…" },
                hdrsOf(build.Invoke(tree, new[] { MkEntry(2) })), "浏览在线菜单");
            CollectionAssert.AreEqual(new[] { "连接", "新建查询", "编辑连接…", "删除" },
                hdrsOf(build.Invoke(tree, new[] { MkEntry(0) })), "未连菜单");
        }

        // ── 连接管理（2026-10-30 用户裁定：菜单去页签段；九次裁定入口=端点菜单「连接管理…」；
        //    2026-11-06 十四次裁定：连接管理并入端点胶囊卡片，独立入口与弹层退役）──

        private static Dictionary<string, SqlPaneState> BrowseTable(SqlPane pane)
        {
            return (Dictionary<string, SqlPaneState>)typeof(SqlPane)
                .GetField("_browse", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(pane);
        }

        [Test]
        public void ConnMenu_TabSection_InlinedIntoEndpointCard()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestAddTab();
                pane.GuiTestAddTab();
                string title2 = pane.GuiTestTabTitleAt(1);
                pane.GuiTestSetConnProfiles(new SqlProfile { Name = "档案A", Server = "srvA" });
                var menuText = pane.GuiTestEndpointMenuText;
                StringAssert.Contains("档案A", menuText, "卡片一级列出档案端点");
                StringAssert.Contains("查询页签", menuText, "连接管理段并入卡片（不再单开弹层）");
                StringAssert.Contains(title2, menuText, "全部页签都列在卡片里");
                StringAssert.DoesNotContain("连接管理…", menuText, "独立入口退役（内容已内嵌）");

                pane.GuiTestConnectActiveTab(new SqlProfile { Server = "srvC", Database = "dbC", User = "sa" }, pane.GuiTestTabSessionAt(2));
                pane.GuiTestToggleConnManager();
                Assert.IsTrue(pane.GuiTestConnManagerOpen, "端点胶囊卡片打开=管理段可见");
                StringAssert.Contains("查询页签", pane.GuiTestConnManagerText);
                StringAssert.Contains(title2, pane.GuiTestConnManagerText, "全部页签都列在管理段");
                StringAssert.Contains("srvC/dbC", pane.GuiTestConnManagerText, "连接态随行");
                StringAssert.Contains("左侧树", pane.GuiTestConnManagerText);
                StringAssert.Contains("全部断开", pane.GuiTestConnManagerText);
                pane.GuiTestToggleConnManager();
                Assert.IsFalse(pane.GuiTestConnManagerOpen, "再点关闭");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ConnBar_DisconnectIcon_VisibleWhenConnected_DisconnectsOnlyActiveTab()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestAddTab();
                var s0 = pane.GuiTestTabSessionAt(0);
                var s1 = pane.GuiTestTabSessionAt(1);
                pane.GuiTestSwitchTab(0);
                pane.GuiTestConnectActiveTab(new SqlProfile { Name = "端点A", Server = "srvA", Database = "dbA", User = "sa" }, s0);
                Assert.IsTrue(pane.GuiTestConnDisconnectVisible, "活动页签已连接=断链图标现身");
                Assert.LessOrEqual(pane.GuiTestConnDisconnectIconSize, 13, "断链图标改小（16 网格撑满整条路径栏）");
                Assert.AreSame(SqlTheme.AccentBrush, pane.GuiTestConnDbBrush, "数据库名着色（强调色）");
                // 2026-10-30 用户裁定：连接文字=端点名称（档案显示名），不再裸 IP
                StringAssert.Contains("端点A", pane.GuiTestConnBarText, "端点段显示档案名");
                StringAssert.DoesNotContain("srvA", pane.GuiTestConnBarText, "档案名在场时服务器地址不占路径栏");
                pane.GuiTestSwitchTab(1);
                Assert.IsFalse(pane.GuiTestConnDisconnectVisible, "活动页签未连接=图标藏起（各页签各看各的）");
                pane.GuiTestConnectActiveTab(new SqlProfile { Server = "srvB", Database = "dbB", User = "sa" }, s1);
                Assert.IsTrue(pane.GuiTestConnDisconnectVisible);

                pane.GuiTestClickConnDisconnect();
                Pump();
                Assert.IsFalse(s1.Snapshot().Connected, "点断链图标=断开活动页签");
                Assert.IsTrue(s0.Snapshot().Connected, "别的页签连接毫发无损");
                Assert.IsFalse(pane.GuiTestConnDisconnectVisible, "断开后图标藏起");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ConnBar_StateIcon_PlugWhenIdle_SolidStarWhenConnected()
        {
            var pane = NewPane();
            try
            {
                Assert.AreEqual("plug", pane.GuiTestConnStateGlyph, "未连接=插头图标");
                Assert.IsFalse(pane.GuiTestConnStateIconFilled, "插头=线稿（不填充）");
                Assert.AreSame(SqlTheme.TextTertiary, pane.GuiTestConnStateIconBrush, "未连接插头=三级字色");

                var s0 = pane.GuiTestTabSessionAt(0);
                pane.GuiTestConnectActiveTab(new SqlProfile { Server = "srvA", Database = "dbA", User = "sa" }, s0);
                Assert.AreEqual("star", pane.GuiTestConnStateGlyph, "已连接=实心五角星");
                Assert.IsTrue(pane.GuiTestConnStateIconFilled, "五角星=实心填充");
                Assert.AreSame(SqlTheme.SuccessGreen, pane.GuiTestConnStateIconBrush, "已连接星=在线绿");

                pane.GuiTestClickConnDisconnect();
                Pump();
                Assert.AreEqual("plug", pane.GuiTestConnStateGlyph, "断开后回插头图标");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ConnManager_DisconnectSingleTab_KeepsOthersAndFocus()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestAddTab();
                var s0 = pane.GuiTestTabSessionAt(0);
                var s1 = pane.GuiTestTabSessionAt(1);
                pane.GuiTestSwitchTab(0);
                pane.GuiTestConnectActiveTab(new SqlProfile { Server = "srvA", Database = "dbA", User = "sa" }, s0);
                pane.GuiTestSwitchTab(1);
                pane.GuiTestConnectActiveTab(new SqlProfile { Server = "srvB", Database = "dbB", User = "sa" }, s1);

                pane.GuiTestToggleConnManager();
                StringAssert.Contains("srvA/dbA", pane.GuiTestConnManagerText, "页签 1 连接在清单里");
                StringAssert.Contains("srvB/dbB", pane.GuiTestConnManagerText, "页签 2 连接在清单里");

                pane.GuiTestConnManagerDisconnectTab(0);
                Assert.IsFalse(s0.Snapshot().Connected, "清单里断开页签 1");
                Assert.IsTrue(s1.Snapshot().Connected, "别的页签不受影响");
                Assert.AreEqual(1, pane.GuiTestActiveTabIndex, "管理弹层不抢焦点（活动页签不变）");
                Assert.IsTrue(pane.GuiTestConnManagerOpen, "弹层原地刷新不关");
                StringAssert.Contains("未连接", pane.GuiTestConnManagerText, "行状态即刷新");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ConnManager_DisconnectAll_SkipsExecuting()
        {
            var pane = NewPane();
            try
            {
                pane.GuiTestAddTab();
                var s0 = pane.GuiTestTabSessionAt(0);
                var s1 = pane.GuiTestTabSessionAt(1);
                s0.TestMarkConnected("srvA", "dbA", "sa");
                s1.TestMarkConnected("srvB", "dbB", "sa");
                pane.GuiTestSetTabExecuting(1, true);   // 执行中的页签=连接在用，跳过

                pane.GuiTestConnManagerDisconnectAllTabs();
                Assert.IsFalse(s0.Snapshot().Connected, "空闲页签断开");
                Assert.IsTrue(s1.Snapshot().Connected, "执行中页签跳过");
                StringAssert.Contains("执行中已跳过", pane.GuiTestStatusBarText);

                pane.GuiTestSetTabExecuting(1, false);
                pane.GuiTestConnManagerDisconnectAllTabs();
                Assert.IsFalse(s1.Snapshot().Connected, "全部断开（无执行中=一张不剩）");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ConnManager_DisconnectTreeBrowse_OnlyBrowse()
        {
            var pane = NewPane();
            try
            {
                var tabState = pane.GuiTestTabSessionAt(0);
                tabState.TestMarkConnected("srvT", "dbT", "sa");
                var b1 = new SqlPaneState(); b1.TestMarkConnected("srvB1", "dbB1", "sa");
                var b2 = new SqlPaneState(); b2.TestMarkConnected("srvB2", "dbB2", "sa");
                var dict = BrowseTable(pane);
                dict["p1"] = b1;
                dict["p2"] = b2;

                pane.GuiTestToggleConnManager();
                StringAssert.Contains("p1", pane.GuiTestConnManagerText, "浏览连接在清单里");
                StringAssert.Contains("p2", pane.GuiTestConnManagerText);

                pane.GuiTestConnManagerDisconnectBrowse("p1");
                Assert.IsFalse(b1.Snapshot().Connected, "单条浏览连接断开");
                Assert.IsFalse(dict.ContainsKey("p1"), "断开的浏览连接出表");
                Assert.IsTrue(b2.Snapshot().Connected, "别的浏览连接不受影响");
                Assert.IsTrue(tabState.Snapshot().Connected, "页签连接毫发无损");

                pane.GuiTestConnManagerDisconnectAllBrowse();
                Assert.IsFalse(b2.Snapshot().Connected, "树连接全部断开");
                Assert.IsTrue(tabState.Snapshot().Connected, "页签连接仍毫发无损");
            }
            finally { pane.Shutdown(); }
        }
    }
}

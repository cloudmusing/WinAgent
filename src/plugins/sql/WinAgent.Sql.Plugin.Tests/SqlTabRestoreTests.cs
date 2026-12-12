using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 页签持久化回归（2026-10-27 用户需求：未关闭的编辑器页签重启后原样回来——文本+光标+
    /// 连接记忆）。opt-in 语义：RestoreTabs() 设存储并启用持久化；测试构造不调=完全不触盘。
    /// 全部用临时路径注入，不碰用户真实 tabs.json。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlTabRestoreTests
    {
        private static string TempStore()
        {
            return Path.Combine(Path.GetTempPath(), "winagent-sqltabs-test-" + Guid.NewGuid().ToString("N") + ".json");
        }

        [Test]
        public void Store_Roundtrip_TextAndIdentitySurvive()
        {
            var path = TempStore();
            try
            {
                var store = new SqlTabsStore(path);
                store.Save(new SqlTabsDoc
                {
                    Active = 1,
                    Tabs =
                    {
                        new SqlTabRestore { Text = "SELECT\r\n  1 -- '引号\"与换行'", SelStart = 5, Server = "srv", Database = "db", User = "sa" },
                        new SqlTabRestore { Text = "", Server = "" },
                    },
                });
                var doc = store.Load();
                Assert.AreEqual(2, doc.Tabs.Count, "两条页签");
                Assert.AreEqual(1, doc.Active, "活动下标");
                Assert.AreEqual("SELECT\r\n  1 -- '引号\"与换行'", doc.Tabs[0].Text, "文本含换行/引号/unicode 原样往返");
                Assert.AreEqual(5, doc.Tabs[0].SelStart);
                Assert.AreEqual("srv", doc.Tabs[0].Server, "连接身份随行");
            }
            finally { try { File.Delete(path); } catch { } }
        }

        [Test]
        public void Store_BadFile_FallsBackEmpty()
        {
            var path = TempStore();
            try
            {
                File.WriteAllText(path, "{ 不是合法 json");
                Assert.AreEqual(0, new SqlTabsStore(path).Load().Tabs.Count, "坏档=空文档回落");
            }
            finally { try { File.Delete(path); } catch { } }
        }

        [Test]
        public void RestoreTabs_RebuildsTabs_TextAndActiveIndex()
        {
            SqlTheme.Apply(false, null, null, null);
            var path = TempStore();
            try
            {
                var store = new SqlTabsStore(path);
                store.Save(new SqlTabsDoc
                {
                    Active = 1,
                    Tabs =
                    {
                        new SqlTabRestore { Text = "SELECT 'tab-a'", SelStart = 8, Server = "srvA", Database = "dbA", User = "sa" },
                        new SqlTabRestore { Text = "SELECT 'tab-b'", Server = "" },
                        new SqlTabRestore { Text = "SELECT 'tab-c'", Server = "srvA", Database = "dbA", User = "sa" },
                    },
                });

                var pane = new SqlPane();          // 构造=单空白页签（不触盘）
                pane.RestoreTabs(store);           // 恢复：3 页签替换空白种子
                try
                {
                    Assert.AreEqual("SELECT 'tab-b'", pane.GuiTestEditor.Text, "活动下标=1（恢复的不只页签还有位置）");
                    pane.ActivateTab(0);
                    Assert.AreEqual("SELECT 'tab-a'", pane.GuiTestEditor.Text, "文本原样回来");
                    Assert.AreEqual(8, pane.GuiTestEditor.CaretIndex, "光标位置恢复");
                    pane.ActivateTab(2);
                    Assert.AreEqual("SELECT 'tab-c'", pane.GuiTestEditor.Text);

                    // 关掉 tab-b（真实路径）：退出落盘=只剩 a/c，b 不再来
                    var closeTab = typeof(SqlPane).GetMethod("CloseTab",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    closeTab.Invoke(pane, new[] { TabObj(pane, 1) });
                    Assert.AreEqual(2, CountTabs(pane), "关闭即减");
                }
                finally { pane.Shutdown(); }

                var doc = store.Load();
                Assert.AreEqual(2, doc.Tabs.Count, "退出落盘=当前未关闭页签（tab-b 已关不回来）");
                Assert.AreEqual("SELECT 'tab-a'", doc.Tabs[0].Text);
                Assert.AreEqual("SELECT 'tab-c'", doc.Tabs[1].Text);
            }
            finally { try { File.Delete(path); } catch { } }
        }

        [Test]
        public void RestoreTabs_EmptyDoc_KeepsSingleBlankTab()
        {
            SqlTheme.Apply(false, null, null, null);
            var path = TempStore();
            try
            {
                var pane = new SqlPane();
                pane.RestoreTabs(new SqlTabsStore(path));   // 无档=空文档
                Assert.AreEqual(1, CountTabs(pane), "空文档保持单空白页签");
                pane.Shutdown();
            }
            finally { try { File.Delete(path); } catch { } }
        }

        [Test]
        public void RestoredTabs_KeepOwnTargetsAndOwnSessions()
        {
            // 2026-10-29 每页签独立连接：恢复页签=目标(连接记忆)归位 + 各持自己的会话；
            // 连接只落在发起页签，别页签目标/会话毫发无损（不再有「会话归位重绑」）。
            SqlTheme.Apply(false, null, null, null);
            var path = TempStore();
            try
            {
                var store = new SqlTabsStore(path);
                store.Save(new SqlTabsDoc
                {
                    Active = 1,
                    Tabs =
                    {
                        new SqlTabRestore { Text = "SELECT 'here'", Server = "srvA", Database = "dbA", User = "sa" },
                        new SqlTabRestore { Text = "SELECT 'away'", Server = "srvB", Database = "dbB", User = "sa" },
                    },
                });
                var pane = new SqlPane();
                pane.RestoreTabs(store);
                try
                {
                    Assert.AreEqual("srvA", pane.GuiTestTabTargetAt(0).Server, "页签 0 的连接记忆归位");
                    Assert.AreEqual("dbA", pane.GuiTestTabTargetAt(0).Database);
                    Assert.AreEqual("srvB", pane.GuiTestTabTargetAt(1).Server, "页签 1（活动）的连接记忆归位");
                    Assert.AreNotSame(pane.GuiTestTabSessionAt(0), pane.GuiTestTabSessionAt(1),
                        "每页签独占会话（不共享一条连接）");
                    Assert.AreSame(pane.GuiTestTabSessionAt(1), pane.GuiTestState, "活动页签=恢复时的活动下标");
                    Assert.AreEqual("SELECT 'away'", pane.GuiTestEditor.Text);

                    // 活动页签（1）连接成功（模拟，不接网）：只改本页签会话与目标
                    var b = new SqlPaneState();
                    pane.GuiTestConnectActiveTab(new SqlProfile { Server = "srvB", Database = "dbB", User = "sa" }, b);
                    Assert.AreSame(b, pane.GuiTestTabSessionAt(1), "连接落在活动页签自己的会话");
                    Assert.AreEqual("srvB", pane.GuiTestTabTargetAt(1).Server, "目标结算=实际连接身份");
                    Assert.AreNotSame(b, pane.GuiTestTabSessionAt(0), "别页签连接实例不变（不共享）");
                    Assert.AreEqual("srvA", pane.GuiTestTabTargetAt(0).Server, "别页签目标不被改");
                    Assert.AreEqual("SELECT 'here'", TabText(pane, 0), "文本一直在");

                    // AI 可按页签定位（工具 tab 参数）：两张恢复页签都在册
                    var tabs = SqlTabRegistry.Tabs;
                    Assert.AreEqual(2, tabs.Count, "恢复页签已发布到页签表");
                    Assert.IsTrue(tabs.Any(t => t.Active));
                }
                finally { pane.Shutdown(); }
            }
            finally { try { File.Delete(path); } catch { } }
        }

        [Test]
        public void RestoredTabs_DoNotAutoConnectOnStartup()
        {
            // 2026-11-06 用户需求「打开软件后，各页签不要自动连接数据库」：恢复页签保留
            // 连接记忆（目标）但不触发自动连接——执行/端点胶囊/重连时再按目标连。
            SqlTheme.Apply(false, null, null, null);
            var path = TempStore();
            try
            {
                var store = new SqlTabsStore(path);
                store.Save(new SqlTabsDoc
                {
                    Active = 0,
                    Tabs =
                    {
                        new SqlTabRestore { Text = "SELECT 'a'", Server = "srvA", Database = "dbA", User = "sa" },
                        new SqlTabRestore { Text = "SELECT 'b'", Server = "srvB", Database = "dbB", User = "sa" },
                    },
                });
                var pane = new SqlPane();
                int before = pane.GuiTestAutoConnectCalls;
                pane.RestoreTabs(store);
                try
                {
                    Assert.AreEqual(before, pane.GuiTestAutoConnectCalls,
                        "恢复页签不触发自动连接入口（启动即连已取消）");
                    Assert.AreEqual("srvA", pane.GuiTestTabTargetAt(0).Server, "连接记忆保留（F5 仍可按目标连）");
                    Assert.AreEqual("srvB", pane.GuiTestTabTargetAt(1).Server);
                    Assert.IsFalse(pane.GuiTestTabSessionAt(0).Snapshot().Connected, "页签 0 保持未连接");
                    Assert.IsFalse(pane.GuiTestTabSessionAt(1).Snapshot().Connected, "页签 1 保持未连接");
                    Assert.IsFalse(pane.GuiTestTabAutoConnectTriedAt(0), "自动连接标记未被消耗");
                    Assert.IsFalse(pane.GuiTestTabAutoConnectTriedAt(1));
                }
                finally { pane.Shutdown(); }
            }
            finally { try { File.Delete(path); } catch { } }
        }

        // ── 反射辅助 ──

        private static System.Collections.IList TabsOf(SqlPane pane)
        {
            return (System.Collections.IList)typeof(SqlPane).GetField("_tabs",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(pane);
        }

        private static int CountTabs(SqlPane pane) { return TabsOf(pane).Count; }

        private static object TabObj(SqlPane pane, int i) { return TabsOf(pane)[i]; }

        private static string TabText(SqlPane pane, int i)
        {
            return ((System.Windows.Controls.TextBox)TabObj(pane, i).GetType()
                .GetField("Editor", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(TabObj(pane, i))).Text;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WinAgent;
using WinAgent.Core.Plugins;
using WinAgent.Core.Tools;

namespace WinAgent.Tests
{
    /// <summary>
    /// 内置能力组门控单测（2026-11-06 系统维护插件化）：
    /// - 默认态（config 无记录＝启用，与外装插件相反语义）：os_* 全量在工具表/提示词
    /// - SetEnabled(false)（注入内存状态源）：15 只 os_* 出工具表（read/run_command 仍在）、
    ///   run_command 描述剥 os_* 建议句、提示词无 os_* 两句、keepToolNames ghost 例外保留、
    ///   派发门（IsToolBlockedByPlugin/兜底 [ERROR]）、状态落 store 且仅 disabled 视为停用
    /// - 恢复启用后全部复原；null-config（Program.Config 未就绪）安全
    /// 反挂验证：临时移除 HarnessToolSet.Build 的 os_* 过滤 → Build_* 断言红（见各用例注释）。
    /// </summary>
    [TestFixture]
    public class BuiltinPluginCatalogTests
    {
        private InMemoryPluginStateStore _store;

        [OneTimeSetUp]
        public void OneTimeSetUp() => WinAgent.Core.Services.AppLogger.UseIsolatedTestLog();

        [SetUp]
        public void SetUp()
        {
            _store = new InMemoryPluginStateStore();
            BuiltinPluginCatalog.Store = _store;   // 注入即失效全部缓存
        }

        [TearDown]
        public void TearDown()
        {
            BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, true);   // 复位（含 CacheEpoch 回稳）
            BuiltinPluginCatalog.Store = new ConfigPluginStateStore();                  // 恢复生产状态源
        }

        private static string ToolNamesCsv() =>
            string.Join(",", HarnessToolSet.Build().Select(t => t.Function?.Name).OrderBy(n => n));

        // ───────────────────── 默认态：无记录＝启用 ─────────────────────

        [Test]
        public void Default_NoRecord_Enabled()
        {
            Assert.IsTrue(BuiltinPluginCatalog.IsEnabled(BuiltinPluginCatalog.OsMaintenance));
        }

        [Test]
        public void Default_NullConfigStore_SafeAndEnabled()
        {
            // Program.Config 在测试进程为 null——生产状态源直读不得抛、按默认启用
            var prod = new ConfigPluginStateStore();
            bool enabled = false;
            Assert.DoesNotThrow(() => enabled = BuiltinPluginCatalog.OsMaintenance.IsEnabled(prod));
            Assert.IsTrue(enabled);
        }

        [Test]
        public void Default_Build_ContainsOsTools()
        {
            var names = HarnessToolSet.Build().Select(t => t.Function?.Name).ToList();
            Assert.Contains("os_sysinfo", names);
            Assert.Contains("os_restore_point", names);
        }

        [Test]
        public void Default_Prompt_ContainsOsLines()
        {
            var prompt = CodingSystemPrompt.Build(TestContext.CurrentContext.TestDirectory, null, null);
            StringAssert.Contains("os_* tools", prompt);
            StringAssert.Contains("SYSTEM-DOMAIN WRITES", prompt);
        }

        [Test]
        public void ToolList_DerivedFromOsToolsReflection_Count15()
        {
            // 名单反射派生（防写死漏挂）：当前 OsTools 15 只（11 读 + 4 系统域写）
            Assert.AreEqual(15, BuiltinPluginCatalog.OsMaintenance.ToolNames.Count, "工具数：" +
                string.Join(",", BuiltinPluginCatalog.OsMaintenance.ToolNames));
            Assert.AreEqual(11, BuiltinPluginCatalog.OsMaintenance.SkillNames.Count, "win-* 技能白名单 11 个");
        }

        // ───────────────────── 停用态：整面撤出 ─────────────────────

        [Test]
        public void Disabled_Build_DropsOsTools_KeepsCore()
        {
            BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, false);

            var tools = HarnessToolSet.Build();
            var names = tools.Select(t => t.Function?.Name).ToList();
            // 反挂点：移除 HarnessToolSet.Build 的 blocked 过滤 → 下两行红
            Assert.IsFalse(names.Any(n => n != null && n.StartsWith("os_", StringComparison.Ordinal)),
                "os_* 仍残留: " + string.Join(",", names.Where(n => n != null && n.StartsWith("os_", StringComparison.Ordinal))));
            Assert.Contains("read", names, "read 误伤");
            Assert.Contains("run_command", names, "run_command 误伤");
        }

        [Test]
        public void Disabled_Build_RunCommandDescription_StripsOsHint()
        {
            var enabledDesc = HarnessToolSet.Build()
                .First(t => t.Function?.Name == "run_command").Function.Description;
            StringAssert.Contains("structured os_* tools", enabledDesc, "启用态描述应含建议句（句源 CodeTools.OsToolsHintSentence）");

            BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, false);
            var disabledDesc = HarnessToolSet.Build()
                .First(t => t.Function?.Name == "run_command").Function.Description;
            StringAssert.DoesNotContain("os_* tools", disabledDesc, "停用态描述未剥句");
        }

        [Test]
        public void Disabled_Build_KeepToolNames_GhostKeepsReferencedTool()
        {
            BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, false);

            // ghost：历史引用过的 os_sysinfo 保留定义（Anthropic 校验历史 tool_use 名；执行侧另由门拦）
            var keep = new HashSet<string>(StringComparer.Ordinal) { "os_sysinfo" };
            var kept = HarnessToolSet.Build(keep).Select(t => t.Function?.Name).ToList();
            Assert.Contains("os_sysinfo", kept);
            Assert.IsFalse(kept.Any(n => n != null && n.StartsWith("os_", StringComparison.Ordinal) && n != "os_sysinfo"),
                "未引用的 os_* 不该保留: " + string.Join(",", kept.Where(n => n != null && n.StartsWith("os_"))));
        }

        [Test]
        public void Disabled_Prompt_DropsOsLines()
        {
            BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, false);
            var prompt = CodingSystemPrompt.Build(TestContext.CurrentContext.TestDirectory, null, null);
            StringAssert.DoesNotContain("os_* tools", prompt);
            StringAssert.DoesNotContain("SYSTEM-DOMAIN WRITES", prompt);
            StringAssert.Contains("## Tool Use Policy", prompt, "策略段整体仍在（只剔 os_* 两句）");
        }

        [Test]
        public void Disabled_DispatchGate_BlocksAndReturnsErrorPrefix()
        {
            // 钩子挂接（生产由 Program.InitCommon 接线；测试自行挂/退，防串扰其他用例）
            var prevGate = ToolDispatcher.BuiltinToolGate;
            ToolDispatcher.BuiltinToolGate = BuiltinPluginCatalog.IsToolBlocked;
            try
            {
                Assert.IsFalse(ToolDispatcher.IsToolBlockedByPlugin("os_sysinfo"), "启用态不拦");
                BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, false);
                Assert.IsTrue(ToolDispatcher.IsToolBlockedByPlugin("os_sysinfo"), "停用态拦 os_*");
                Assert.IsFalse(ToolDispatcher.IsToolBlockedByPlugin("read"), "非组内工具不拦");
                var result = ToolDispatcher.InvokeOnSta("os_sysinfo", new object[0]);
                StringAssert.StartsWith("[ERROR]", result, "兜底门返回须 [ERROR] 前缀（AgentLoop 失败判定依赖）");
                StringAssert.Contains("disabled", result);
            }
            finally
            {
                ToolDispatcher.BuiltinToolGate = prevGate;
            }
        }

        [Test]
        public void SetEnabled_PersistsStateRecord_OnlyDisabledCountsAsOff()
        {
            BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, false);
            var rec = _store.Get("os-maintenance");
            Assert.IsNotNull(rec, "状态未落 store");
            Assert.AreEqual(PluginStates.Disabled, rec.State);

            // 非标准态（pending-confirm 等）不算停用——内置组无凭据面
            _store.Set("os-maintenance", new PluginStateRecord { State = PluginStates.PendingConfirm });
            BuiltinPluginCatalog.Store = _store;   // 重注入失效缓存
            Assert.IsTrue(BuiltinPluginCatalog.IsEnabled(BuiltinPluginCatalog.OsMaintenance),
                "pending-confirm 不应视为停用");
        }

        [Test]
        public void SetEnabled_SameValue_Idempotent_NoEvent()
        {
            int fired = 0;
            BuiltinPluginCatalog.StateChanged += CountFire;
            try
            {
                BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, true);   // 已是启用态
                Assert.AreEqual(0, fired, "同值不应发事件");
                BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, false);
                Assert.AreEqual(1, fired, "真切换应发一次");
            }
            finally { BuiltinPluginCatalog.StateChanged -= CountFire; }
            void CountFire(string id) => fired++;
        }

        [Test]
        public void ReEnable_RestoresEverything()
        {
            BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, false);
            BuiltinPluginCatalog.SetEnabled(BuiltinPluginCatalog.OsMaintenance, true);
            var names = HarnessToolSet.Build().Select(t => t.Function?.Name).ToList();
            Assert.Contains("os_sysinfo", names);
            var prompt = CodingSystemPrompt.Build(TestContext.CurrentContext.TestDirectory, null, null);
            StringAssert.Contains("os_* tools", prompt);
        }

        [Test]
        public void ReservedId_GuardsBuiltinGroupIds()
        {
            Assert.IsTrue(BuiltinPluginCatalog.IsReservedId("os-maintenance"));
            Assert.IsFalse(BuiltinPluginCatalog.IsReservedId("sql"));
            Assert.IsFalse(BuiltinPluginCatalog.IsReservedId(null));
        }
    }
}

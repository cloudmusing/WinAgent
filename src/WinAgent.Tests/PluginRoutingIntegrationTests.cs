using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using WinAgent.Core.Configuration;
using WinAgent.Core.Llm;
using WinAgent.Core.Plugins;

namespace WinAgent.Tests
{
    /// <summary>
    /// 工厂/模型拉取的插件链接入回归测试（蓝图 §5.5）：
    /// 插件链先于内置分派；插件禁用/缺失回落内置 CommandCode；插件认领供应商即遮蔽内置同域通道。
    /// </summary>
    [TestFixture]
    public class PluginRoutingIntegrationTests
    {
        private string _root;
        private InMemoryPluginStateStore _store;
        private PluginLoader _loader;

        [OneTimeSetUp]
        public void OneTimeSetUp() => FixturePlugin.Init(TestContext.CurrentContext.TestDirectory);

        [OneTimeTearDown]
        public void OneTimeTearDown() => FixturePlugin.Cleanup();

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(FixturePlugin.TempRoot, "routing", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _store = new InMemoryPluginStateStore();
            _loader = new PluginLoader(_root, _store);
        }

        [TearDown]
        public void TearDown() => PluginLoader.SetInstanceForTest(null); // 恢复生产单例

        private void InstallAndEnable(string id)
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = id });
            _store.Set(id, new PluginStateRecord
            {
                State = PluginStates.Enabled,
                ConfirmedCredsHash = PluginLoader.ComputeCredsHash(new string[0]),
            });
            _loader.LoadAll();
            PluginLoader.SetInstanceForTest(_loader);
        }

        // ───────────────────── ChatClientFactory：插件链优先 ─────────────────────

        [Test]
        public void Factory_PluginClaimed_PluginClientReturned()
        {
            InstallAndEnable("r1-probe");

            var config = new ModelConfig { Provider = "r1-probe-provider", ModelId = "m" };
            var client = ChatClientFactory.Create(config);
            Assert.IsNotNull(client);
            // Phase 2 §2.1：工厂返回的插件客户端一律包 PluginClientGuard（流式归因+看门狗）
            var guard = client as PluginClientGuard;
            Assert.IsNotNull(guard, "应包 PluginClientGuard");
            Assert.AreEqual("StubChatClient", guard.Inner.GetType().Name, "内层为插件创建的客户端");
        }

        [Test]
        public void Factory_PluginShadowsBuiltinCommandCode()
        {
            // 插件认领 CommandCode 名 → 遮蔽内置同域通道（不变量 5 双命中遮蔽语义的最小验证）
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "r2-shadow",
                MatchesBody = "return context != null && context.Provider == \"CommandCode\";",
            });
            _store.Set("r2-shadow", new PluginStateRecord
            {
                State = PluginStates.Enabled,
                ConfirmedCredsHash = PluginLoader.ComputeCredsHash(new string[0]),
            });
            _loader.LoadAll();
            PluginLoader.SetInstanceForTest(_loader);

            var config = new ModelConfig { Provider = "CommandCode", ModelId = "m" };
            var guard = ChatClientFactory.Create(config) as PluginClientGuard;
            Assert.IsNotNull(guard);
            Assert.AreEqual("StubChatClient", guard.Inner.GetType().Name,
                "插件命中即接管该供应商（内置 CommandCode 被遮蔽）");
        }

        [Test]
        public void Factory_NoClaim_FallsToGenericEngine()
        {
            InstallAndEnable("r3-off"); // 已启用但只认领 r3-off-provider

            // 2026-10-07 用户裁定：CommandCode 内置兜底已注释禁用——无人认领回落通用 pi 引擎
            // （cmdc 协议正确性完全依赖 commandcode 插件启用；恢复内置=取消工厂里注释）
            var config = new ModelConfig { Provider = "cmdc", ModelId = "m" };
            var client = ChatClientFactory.Create(config);
            Assert.AreEqual("PiAiChatClient", client.GetType().Name,
                "内置兜底已禁用：无人认领回落通用 pi 引擎");
        }

        [Test]
        public void Factory_PluginDisabled_FallsToGenericEngine()
        {
            InstallAndEnable("r4-then-off");
            _loader.Disable("r4-then-off");

            // 内置兜底已注释禁用（2026-10-07）：禁用插件=该供应商回落通用引擎（非 cmdc 协议）
            var config = new ModelConfig { Provider = "commandcode", ModelId = "m" };
            Assert.AreEqual("PiAiChatClient", ChatClientFactory.Create(config).GetType().Name,
                "禁用=断新客：无人认领回落通用引擎，无残留路由");
        }

        // ───────────────────── ModelFetcher：目录路由 ─────────────────────

        [Test]
        public void ModelFetcher_PluginCatalog_NoNetwork()
        {
            InstallAndEnable("r5-cat");

            // baseUrl 是假的也无妨：插件认领后不触网
            var models = ModelFetcher.Fetch("r5-cat-provider", "http://invalid.invalid", "k");
            Assert.AreEqual(1, models.Count);
            Assert.AreEqual("fixture-model", models[0].Id);
            Assert.AreEqual("fixture", models[0].OwnedBy);
        }

        [Test]
        public void ModelFetcher_PluginClaimedNoCatalog_ThrowsNoFallback()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "r6-nocat",
                CatalogBody = "return null;",
            });
            _store.Set("r6-nocat", new PluginStateRecord
            {
                State = PluginStates.Enabled,
                ConfirmedCredsHash = PluginLoader.ComputeCredsHash(new string[0]),
            });
            _loader.LoadAll();
            PluginLoader.SetInstanceForTest(_loader);

            var ex = Assert.Throws<ModelFetchException>(
                () => ModelFetcher.Fetch("r6-nocat-provider", "http://invalid.invalid", null));
            Assert.AreEqual("pluginNoCatalog", ex.Message);
        }

        [Test]
        public void ModelFetcher_NoClaim_ZeroRegression()
        {
            InstallAndEnable("r7-off");

            // 无插件认领 → 原内置逻辑（baseUrl 空 → noBaseUrl，与接入前行为一致）
            var ex = Assert.Throws<ModelFetchException>(() => ModelFetcher.Fetch("whoever", "", null));
            Assert.AreEqual("noBaseUrl", ex.Message);
        }
    }
}

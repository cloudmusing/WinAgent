using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using WinAgent.Core.Plugins;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Tests
{
    /// <summary>
    /// CommandCode 真插件端到端激活测试（Phase 1 蓝图 §7 验证闭环的自动化部分）：
    /// 分发包（dist/commandcode）→ 复制进临时 plugins 根 → 确认 → 启用 → 激活 →
    /// 检测路由（cmdc）→ 客户端来自插件程序集 → 85 条目录 → 影子拷贝生效。
    /// 真网对话（流内错误重试等）留人工冒烟，确定性断言移交 Phase 3 夹具（§9 口径）。
    /// 插件工程未构建时（dist 缺失）自动忽略——宿主测试套件保持独立可跑。
    /// </summary>
    [TestFixture]
    public class CommandCodePluginE2eTests
    {
        private static string DistDir => Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..",
            "plugins", "commandcode", "WinAgent.CommandCode.Plugin",
            "bin", "Release", "net472", "dist", "commandcode"));

        private string _root;
        private InMemoryPluginStateStore _store;
        private PluginLoader _loader;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            WinAgent.Core.Services.AppLogger.UseIsolatedTestLog();
            if (!Directory.Exists(DistDir)) return;
            FixturePlugin.Init(TestContext.CurrentContext.TestDirectory);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            if (Directory.Exists(DistDir)) FixturePlugin.Cleanup();
        }

        [SetUp]
        public void SetUp()
        {
            if (!Directory.Exists(DistDir)) Assert.Ignore("插件分发包未构建（先 msbuild 插件工程 Release）: " + DistDir);

            _root = Path.Combine(Path.GetTempPath(), "winagent-e2e-" + Guid.NewGuid().ToString("N"), "plugins");
            Directory.CreateDirectory(_root);
            // 安装 = 放目录（蓝图 §6：放入 plugins/<id>/ 即已安装，默认未启用）
            foreach (var file in Directory.GetFiles(DistDir, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(DistDir.Length).TrimStart('\\', '/');
                var dst = Path.Combine(_root, "commandcode", rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(file, dst, true);
            }

            _store = new InMemoryPluginStateStore();
            _loader = new PluginLoader(_root, _store);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                var dir = Path.GetDirectoryName(_root);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                var cache = Path.Combine(PluginLoader.ShadowCacheRoot(), "commandcode");
                if (Directory.Exists(cache)) Directory.Delete(cache, true); // 测试影子缓存清理（真实宿主不受影响）
            }
            catch { }
        }

        [Test]
        public void RealPlugin_InstallEnableActivate_RouteAndCatalog()
        {
            // 安装未启用 → 零执行
            _loader.LoadAll();
            var info = _loader.Installed.Single();
            Assert.AreEqual("commandcode", info.Id);
            Assert.AreEqual(PluginLoadStatus.InstalledDisabled, info.Status);
            Assert.AreEqual(0, _loader.ActivePlugins.Count);

            // 确认 + 启用 → 激活
            _loader.MarkConfirmed("commandcode");
            string err;
            Assert.IsTrue(_loader.TryEnable("commandcode", out err), err ?? "");
            var handle = _loader.FindActive("commandcode");
            Assert.IsNotNull(handle);
            Assert.AreEqual("1.74.3", handle.Manifest.Version);

            // 程序集来自插件本体，类型实现宿主侧契约（类型同一性）
            Assert.AreEqual("WinAgent.CommandCode.Plugin", handle.Plugin.GetType().Assembly.GetName().Name);
            Assert.IsTrue(typeof(IHarnessPlugin).IsInstanceOfType(handle.Plugin));

            // 检测路由：cmdc 供应商 → 插件客户端接管
            var ctx = new HarnessProviderContext
            {
                Provider = "cmdc",
                ModelId = "zai-org/GLM-5.3",
                ApiKey = "user_dummy",
                Properties = new Dictionary<string, string> { ["sessionWorkDir"] = @"D:\proj" },
            };
            var client = _loader.TryCreateClient(ctx);
            Assert.IsNotNull(client);
            // Phase 2 §2.1：工厂返回 guard 包装；内层才是插件客户端
            var guard = client as PluginClientGuard;
            Assert.IsNotNull(guard, "应包 PluginClientGuard（流式归因+看门狗）");
            Assert.AreEqual("CommandCodeChatClient", guard.Inner.GetType().Name);
            Assert.AreEqual("WinAgent.CommandCode.Plugin", guard.Inner.GetType().Assembly.GetName().Name,
                "应来自插件程序集而非宿主内置实现");

            // 影子拷贝生效：加载自 %LOCALAPPDATA% 缓存
            StringAssert.StartsWith(PluginLoader.ShadowCacheRoot(), handle.ShadowDir);

            // 安装期夹具校验（Phase 3 §3.4）：激活触发后台校验 → 4 包全绿
            System.Threading.Thread.Sleep(300); // 后台任务起步
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                var st = PluginValidation.Get("commandcode");
                if (st.State == ValidationState.Passed || st.State == ValidationState.Failed) break;
                System.Threading.Thread.Sleep(200);
            }
            var validation = PluginValidation.Get("commandcode");
            Assert.AreEqual(ValidationState.Passed, validation.State,
                "真插件安装期校验应 4 包全绿: " + validation.Summary);
            StringAssert.Contains("4/4", validation.Summary);

            // 模型目录：85 条 sidecar
            var catalog = _loader.TryGetModelCatalog(ctx);
            Assert.IsNotNull(catalog);
            Assert.AreEqual(handle.Id, catalog.Handle.Id);
            Assert.AreEqual(85, catalog.Catalog.Count);
            Assert.AreEqual("deepseek/deepseek-v4-pro", catalog.Catalog[0].Id);

            // 不认领的供应商：无插件命中
            Assert.IsNull(_loader.TryCreateClient(new HarnessProviderContext
            {
                Provider = "deepseek",
                Properties = new Dictionary<string, string>(),
            }));
        }

        [Test]
        public void RealPlugin_Disable_FallsBackToBuiltin()
        {
            _loader.LoadAll();
            _loader.MarkConfirmed("commandcode");
            Assert.IsTrue(_loader.TryEnable("commandcode", out _));
            _loader.Disable("commandcode");

            // 禁用 → 无人认领 → 内置兜底已删除（2026-11-05 用户裁定，伪装体系退场）→ 回落通用 pi 引擎
            // （cmdc 协议正确性完全依赖插件启用）
            PluginLoader.SetInstanceForTest(_loader);
            try
            {
                var config = new WinAgent.Core.Configuration.ModelConfig { Provider = "cmdc", ModelId = "m" };
                var client = WinAgent.Core.Llm.ChatClientFactory.Create(config);
                Assert.AreEqual("PiAiChatClient", client.GetType().Name,
                    "内置兜底已禁用：回落通用 pi 引擎");
            }
            finally
            {
                PluginLoader.SetInstanceForTest(null);
            }
        }
    }
}

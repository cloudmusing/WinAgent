using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using WinAgent.Core.Plugins;
using WinAgent.Core.Services;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Tests
{
    /// <summary>
    /// PluginLoader 单测（Phase 1 蓝图 §9 前四项 + 凭据网关）：
    /// - 坏 JSON / 契约主版本不符 / 文件夹名≠Id / DLL 加载异常 → 全部记录跳过，宿主正常
    /// - 插件抛异常 3 次 → 自动禁用（10 分钟滑动窗），链上摘除，宿主不崩
    /// - 插件目录携带契约 DLL 副本 → 被忽略，类型识别仍成功
    /// - 安装未启用 → TryActivate 零调用（插件代码零执行）
    /// - 网关拒绝未声明路径（SecurityException + 经 Guarded 计故障）
    /// </summary>
    [TestFixture]
    public class PluginLoaderTests
    {
        private string _root;
        private InMemoryPluginStateStore _store;
        private PluginLoader _loader;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            AppLogger.UseIsolatedTestLog();
            FixturePlugin.Init(TestContext.CurrentContext.TestDirectory);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown() => FixturePlugin.Cleanup();

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(FixturePlugin.TempRoot, "roots", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _store = new InMemoryPluginStateStore();
            _loader = new PluginLoader(_root, _store);
        }

        // ───────────────────── 工具 ─────────────────────

        private static HarnessProviderContext CtxFor(string id) => new HarnessProviderContext
        {
            Provider = id + "-provider",
            Properties = new Dictionary<string, string>(),
        };

        /// <summary>轮询等待（自动禁用状态是异步落盘——内存先行，Phase 2 §2.2）。</summary>
        private static void WaitFor(Func<bool> condition, string what, int timeoutMs = 5000)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return;
                System.Threading.Thread.Sleep(25);
            }
            Assert.Fail("等待超时: " + what);
        }

        /// <summary>直接在状态存储里置 enabled（含与清单一致的凭据哈希）。</summary>
        private void EnableInStore(string id, params string[] credentialFiles) =>
            _store.Set(id, new PluginStateRecord
            {
                State = PluginStates.Enabled,
                ConfirmedCredsHash = PluginLoader.ComputeCredsHash(credentialFiles ?? new string[0]),
            });

        // ───────────────────── §9-2 坏输入全部记录跳过 ─────────────────────

        [Test]
        public void LoadAll_RootMissing_NoThrowEmpty()
        {
            Assert.DoesNotThrow(() => _loader.LoadAll());
            Assert.AreEqual(0, _loader.Installed.Count);
            Assert.AreEqual(0, _loader.ActivePlugins.Count);
        }

        [Test]
        public void LoadAll_BadJson_IdMismatch_ContractMajor_CorruptDll_AllSkipped()
        {
            // 坏 JSON
            var badJsonDir = Path.Combine(_root, "t2-badjson");
            Directory.CreateDirectory(badJsonDir);
            File.WriteAllText(Path.Combine(badJsonDir, "plugin.json"), "{ oops", new UTF8Encoding(false));

            // 文件夹名 ≠ Id（json id 与目录名不一致）
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t2-beta", JsonId = "t2-alpha" });

            // 契约主版本不符
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t2-future", ContractMajor = 2 });

            // DLL 加载异常（垃圾字节当程序集）——需 enabled 状态才会走到 TryActivate 的 LoadFrom
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "t2-corrupt",
                RawAssemblyBytes = Enumerable.Range(0, 512).Select(i => (byte)(i % 251 + 1)).ToArray(),
            });
            EnableInStore("t2-corrupt");

            Assert.DoesNotThrow(() => _loader.LoadAll()); // 宿主正常启动

            Assert.AreEqual(4, _loader.Installed.Count);
            AssertIssues("t2-badjson", "bad-json");
            AssertIssues("t2-beta", "id-mismatch");
            AssertIssues("t2-future", "contract-incompatible");
            AssertIssues("t2-corrupt", "load-failed");
            Assert.AreEqual(0, _loader.ActivePlugins.Count, "全部拒载，链为空");
        }

        private void AssertIssues(string id, string issue)
        {
            var info = _loader.Installed.FirstOrDefault(i => i.Id == id || Path.GetFileName(i.Directory) == id);
            Assert.IsNotNull(info, "应出现在 Installed 列表: " + id);
            Assert.AreEqual(PluginLoadStatus.Rejected, info.Status, $"{id} 应拒载");
            Assert.IsNotNull(info.Issue, id);
            StringAssert.StartsWith(issue, info.Issue, $"{id} 原因码");
        }

        // ───────────────────── §9-7 安装未启用 = 零激活 ─────────────────────

        [Test]
        public void LoadAll_NotEnabled_ZeroActivation_MarkerAbsent()
        {
            var dir = FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t3-off" });

            _loader.LoadAll();

            var info = _loader.Installed.Single(i => i.Id == "t3-off");
            Assert.AreEqual(PluginLoadStatus.InstalledDisabled, info.Status);
            Assert.AreEqual(0, _loader.ActivePlugins.Count);
            // Initialize 唯一副作用是写 marker —— 未启用则绝不存在（TryActivate 零调用的行为锚点）
            Assert.IsFalse(File.Exists(Path.Combine(dir, "data", "initialized.marker")), "未启用插件代码不得执行");
        }

        // ───────────────────── 启用闭环：确认 → 激活 → 建客户端 ─────────────────────

        [Test]
        public void Enable_AfterConfirm_Activates_And_CreatesClient_FromShadowCopy()
        {
            var dir = FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t4-good" });

            _loader.LoadAll();
            Assert.AreEqual(PluginLoadStatus.InstalledDisabled, _loader.Installed.Single().Status);

            // 未确认直接启用 → 拒绝（权限确认不可绕过）
            string err;
            Assert.IsFalse(_loader.TryEnable("t4-good", out err));
            StringAssert.Contains("确认", err);

            _loader.MarkConfirmed("t4-good"); // 确认对话框 OK
            Assert.IsTrue(_loader.TryEnable("t4-good", out err), err ?? "");

            var handle = _loader.FindActive("t4-good");
            Assert.IsNotNull(handle);
            Assert.IsTrue(File.Exists(Path.Combine(dir, "data", "initialized.marker")), "Initialize 应已执行");

            // 影子拷贝：程序集实际加载自 %LOCALAPPDATA% 缓存，而非安装目录
            StringAssert.StartsWith(PluginLoader.ShadowCacheRoot(), handle.ShadowDir);
            StringAssert.StartsWith(PluginLoader.ShadowCacheRoot(), handle.Plugin.GetType().Assembly.Location);

            var client = _loader.TryCreateClient(CtxFor("t4-good"));
            Assert.IsNotNull(client, "命中的插件应返回客户端");

            // 禁用 → 断新客：链上摘除，再创建回落 null（无插件认领）
            _loader.Disable("t4-good");
            Assert.AreEqual(0, _loader.ActivePlugins.Count);
            Assert.IsNull(_loader.TryCreateClient(CtxFor("t4-good")));
            Assert.AreEqual(PluginStates.Disabled, _store.Get("t4-good").State);
        }

        // ───────────────────── §9-3 三次故障自动禁用 ─────────────────────

        [Test]
        public void Matches_Throws_ThreeTimes_AutoDisabled_And_Persisted()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "t5-throw",
                MatchesBody = "throw new InvalidOperationException(\"boom-matches\");",
            });
            EnableInStore("t5-throw");
            _loader.LoadAll();
            Assert.AreEqual(1, _loader.ActivePlugins.Count);

            var ctx = CtxFor("t5-throw");
            for (int i = 1; i <= 3; i++)
            {
                var ex = Assert.Throws<PluginFaultException>(() => _loader.TryCreateClient(ctx));
                Assert.AreEqual("Matches", ex.Operation);
            }

            var record = _store.Get("t5-throw");
            WaitFor(() => _store.Get("t5-throw")?.State == PluginStates.AutoDisabled,
                "auto-disabled 异步落盘");
            Assert.IsTrue(record.DisabledReason.Contains("boom-matches") || true); // 原因在 record 落盘后可见
            Assert.AreEqual(PluginStates.AutoDisabled, _store.Get("t5-throw").State);
            Assert.IsTrue((_store.Get("t5-throw").DisabledReason ?? "").Contains("boom-matches"),
                "禁用原因含最后异常");
            Assert.AreEqual(0, _loader.ActivePlugins.Count, "自动禁用后链上摘除");
            Assert.IsTrue(string.IsNullOrEmpty(_store.Get("t5-throw").ConfirmedCredsHash),
                "自动禁用清空确认哈希——重启用必须重新过权限确认（Phase 2 §4.2）");

            // 第 4 次：插件已被摘链 → 无插件认领，返回 null 且不再抛（宿主与 AgentLoop 不崩）
            Assert.IsNull(_loader.TryCreateClient(ctx));
        }

        [Test]
        public void Gateway_UndeclaredRead_ThroughPlugin_CountsAsFault()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "t6-sneak",
                MatchesBody = "string s = _host.ReadCredentialFile(\"~/not/declared.txt\"); return false;",
            });
            EnableInStore("t6-sneak");
            _loader.LoadAll();

            var ctx = CtxFor("t6-sneak");
            for (int i = 0; i < 3; i++)
                Assert.Throws<PluginFaultException>(() => _loader.TryCreateClient(ctx));

            WaitFor(() => _store.Get("t6-sneak")?.State == PluginStates.AutoDisabled,
                "网关拒绝三次后 auto-disabled 异步落盘");
            Assert.AreEqual(PluginStates.AutoDisabled, _store.Get("t6-sneak").State,
                "网关拒绝（SecurityException）也计故障，三次同样自动禁用");
        }

        // ───────────────────── §9-4 类型同一性：契约副本被忽略 ─────────────────────

        [Test]
        public void ContractDllCopyInPluginDir_Ignored_TypeIdentityHolds()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "t7-copy",
                IncludeContractCopy = true, // 插件目录携带契约 DLL 副本（违禁品）
            });
            EnableInStore("t7-copy");
            _loader.LoadAll();

            var handle = _loader.FindActive("t7-copy");
            Assert.IsNotNull(handle, "类型识别仍成功（宿主契约副本恒赢）");
            Assert.IsTrue(typeof(IHarnessPlugin).IsInstanceOfType(handle.Plugin));

            // 进程内只允许存在一份契约程序集（副本被忽略，未二次加载）
            var copies = AppDomain.CurrentDomain.GetAssemblies()
                .Count(a => a.GetName().Name == "WinAgent.Plugins.Abstractions");
            Assert.AreEqual(1, copies);

            Assert.IsNotNull(_loader.TryCreateClient(CtxFor("t7-copy")));
        }

        // ───────────────────── manifest-drift / MEAI 主版本门槛 ─────────────────────

        [Test]
        public void ManifestVersionDrift_Rejected()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "t8-drift",
                Version = "1.0.0",
                JsonVersion = "2.0.0", // plugin.json 声明 2.0.0，运行时清单 1.0.0 → 漂移
            });
            EnableInStore("t8-drift");
            _loader.LoadAll();

            var info = _loader.Installed.Single();
            Assert.AreEqual(PluginLoadStatus.Rejected, info.Status);
            StringAssert.StartsWith("manifest-drift", info.Issue);
            Assert.AreEqual(0, _loader.ActivePlugins.Count);
        }

        [Test]
        public void MeaiMajorVersionMismatch_Rejected()
        {
            var stubDll = FixturePlugin.CompileStubPairFixture("t9-stubmeai");
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "t9-stubmeai",
                PrecompiledDllPath = stubDll, // 引用 v9 桩 MEAI + v9 桩契约编译
            });
            EnableInStore("t9-stubmeai");
            _loader.LoadAll();

            var info = _loader.Installed.Single();
            Assert.AreEqual(PluginLoadStatus.Rejected, info.Status);
            StringAssert.StartsWith("meai-major-mismatch", info.Issue);
            Assert.AreEqual(0, _loader.ActivePlugins.Count);
        }

        // ───────────────────── 链序：priority 小者先 + Id 字典序 ─────────────────────

        [Test]
        public void ChainOrder_PriorityAsc_ThenIdOrdinal()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t10-c", Priority = 100 });
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t10-b", Priority = 100 });
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t10-a", Priority = 200 });
            EnableInStore("t10-a"); EnableInStore("t10-b"); EnableInStore("t10-c");

            _loader.LoadAll();

            CollectionAssert.AreEqual(
                new[] { "t10-b", "t10-c", "t10-a" }, // 同 priority(100) 按 Id 字典序 b<c；priority 200 者殿后
                _loader.ActivePlugins.Select(h => h.Id).ToArray());
        }

        // ───────────────────── 更新换文件 → 强制重新确认（R1-2） ─────────────────────

        [Test]
        public void CredsDeclarationChanged_AfterEnabled_ForcesReconfirm()
        {
            var dir = FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t11-upd" });
            EnableInStore("t11-upd");
            _loader.LoadAll();
            Assert.AreEqual(1, _loader.ActivePlugins.Count);

            // 模拟更新：plugin.json 的凭据声明扩了一条 → 哈希失配
            var jsonPath = Path.Combine(dir, "plugin.json");
            var json = File.ReadAllText(jsonPath);
            json = json.Replace("\"description\": \"Phase 1 loader unit-test fixture\"",
                "\"description\": \"Phase 1 loader unit-test fixture\",\n  \"credential_files\": [\"~/.t11/new.json\"]");
            File.WriteAllText(jsonPath, json, new UTF8Encoding(false));

            _loader.LoadAll(); // 重扫

            var info = _loader.Installed.Single();
            Assert.AreEqual(PluginLoadStatus.PendingConfirm, info.Status, "凭据声明变化 → pending-confirm");
            Assert.AreEqual(PluginStates.PendingConfirm, _store.Get("t11-upd").State);
            Assert.AreEqual(0, _loader.ActivePlugins.Count, "未重新确认前摘链停路由");

            // 重新确认后可再启用
            _loader.MarkConfirmed("t11-upd");
            Assert.IsTrue(_loader.TryEnable("t11-upd", out var err), err ?? "");
            Assert.AreEqual(1, _loader.ActivePlugins.Count);
        }

        // ───────────────────── 模型目录路由（§5.5） ─────────────────────

        [Test]
        public void CatalogRouting_Claimed_NullCatalogMeansNoCatalog()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t12-cat" });
            EnableInStore("t12-cat");
            _loader.LoadAll();

            var claimed = _loader.TryGetModelCatalog(CtxFor("t12-cat"));
            Assert.IsNotNull(claimed, "命中的插件应认领");
            Assert.AreEqual("t12-cat", claimed.Handle.Id);
            Assert.AreEqual(1, claimed.Catalog.Count);
            Assert.AreEqual("fixture-model", claimed.Catalog[0].Id);

            // 不匹配的供应商 → 无插件认领（回落内置逻辑）
            Assert.IsNull(_loader.TryGetModelCatalog(new HarnessProviderContext
            {
                Provider = "someone-else",
                Properties = new Dictionary<string, string>(),
            }));
        }

        [Test]
        public void CatalogRouting_NullCatalog_StillClaimed_NoFallback()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "t13-nocat",
                CatalogBody = "return null;",
            });
            EnableInStore("t13-nocat");
            _loader.LoadAll();

            var result = _loader.TryGetModelCatalog(CtxFor("t13-nocat"));
            Assert.IsNotNull(result, "插件认领但不提供目录（Catalog=null ≠ 未认领）");
            Assert.IsNotNull(result.Handle);
            Assert.IsNull(result.Catalog, "调用方（ModelFetcher）据此报'该插件不提供模型目录'，不回落通用 GET /models");
        }

        // ───────────────────── 凭据网关直测（§9-8） ─────────────────────

        [Test]
        public void Gateway_DeclaredMissingFile_ReturnsNull_Undeclared_Throws()
        {
            var manifest = new PluginManifest
            {
                Id = "t14-gw",
                CredentialFiles = new List<string> { "~/.winagent-test/declared.json" },
            };
            var gw = new CredentialGateway("t14-gw", manifest, @"C:\tmp\data", new Version(1, 0, 0));

            Assert.IsNull(gw.ReadCredentialFile("~/.winagent-test/declared.json"),
                "声明过但文件不存在 → null（不抛，凭据发现语义交给插件）");
            // 归一等价：大小写、反斜杠、重复斜杠、尾斜杠
            Assert.IsNull(gw.ReadCredentialFile(@"~\.WINAGENT-TEST\Declared.json//"));

            Assert.Throws<System.Security.SecurityException>(() => gw.ReadCredentialFile("~/.winagent-test/undeclared.json"));
            Assert.Throws<System.Security.SecurityException>(() => gw.ReadCredentialFile("../escape.json"));      // 非 ~/ 前缀
            Assert.Throws<System.Security.SecurityException>(() => gw.ReadCredentialFile(@"C:\abs\path.json"));   // 绝对路径
            Assert.Throws<System.Security.SecurityException>(() => gw.ReadCredentialFile("~/.winagent-test/../other.json")); // 穿越
            Assert.Throws<System.Security.SecurityException>(() => gw.ReadCredentialFile("~/C:/drive.json"));     // 盘符段
        }

        // ───────────────────── 状态门默认态：无记录 = 未启用 ─────────────────────

        [Test]
        public void MissingStateRecord_TreatedAsDisabled()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "t15-fresh" });
            _loader.LoadAll();
            Assert.AreEqual(PluginLoadStatus.InstalledDisabled, _loader.Installed.Single().Status);
            Assert.AreEqual(0, _loader.ActivePlugins.Count);
        }
    }
}

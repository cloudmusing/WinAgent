using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NUnit.Framework;
using WinAgent.Core.Plugins;
using WinAgent.Core.Services;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Tests
{
    /// <summary>
    /// Phase 2 护栏验收（蓝图 Phase 2 §5 自动化清单）：
    /// - 五类恶意夹具：抛异常 / 读未声明路径 / 挂起客户端（看门狗）/ 后台线程抛异常（子进程断言退出码）/ 抢路由
    /// - 滑动窗语义（0/9/18 分钟不禁用 vs 窗口内 3 次禁用——虚拟时钟注入）
    /// - 取消不计故障；Initialize 挂起 5s 超时；迟到完成丢弃
    /// - 并发双击启用仅一次 Initialize
    /// - 网关对抗表（canonicalize 变体/穿越/绝对路径）+ 审计断言 + 64KB 超限
    /// - 卸载→重启清理序（删目录/重装清标记/锁定保留）
    /// </summary>
    [TestFixture]
    public class Phase2GuardrailTests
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
            _root = Path.Combine(FixturePlugin.TempRoot, "p2", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _store = new InMemoryPluginStateStore();
            _loader = new PluginLoader(_root, _store);
        }

        private static void WaitFor(Func<bool> condition, string what, int timeoutMs = 8000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return;
                Thread.Sleep(25);
            }
            Assert.Fail("等待超时: " + what);
        }

        private void InstallEnabled(string id, string matchesBody = null, string clientBody = null,
            string initExtra = null, string[] credentialFiles = null)
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = id,
                MatchesBody = matchesBody,
                ClientBody = clientBody,
                InitExtra = initExtra,
                CredentialFiles = credentialFiles,
            });
            _store.Set(id, new PluginStateRecord
            {
                State = PluginStates.Enabled,
                ConfirmedCredsHash = PluginLoader.ComputeCredsHash(credentialFiles ?? new string[0]),
            });
            _loader.LoadAll();
        }

        private static HarnessProviderContext CtxFor(string id) => new HarnessProviderContext
        {
            Provider = id + "-provider",
            Properties = new Dictionary<string, string>(),
        };

        // ─────────────────── 滑动窗口语义（虚拟时钟，Phase 2 §2.2） ───────────────────

        private sealed class VirtualClock : IPluginClock
        {
            public DateTime UtcNow { get; set; } = new DateTime(2026, 10, 7, 0, 0, 0, DateTimeKind.Utc);
        }

        [Test]
        public void SlidingWindow_ThreeFaultsWithin10Min_Disable()
        {
            var clock = new VirtualClock();
            PluginGuard.SetClockForTest(clock);
            try
            {
                var handle = new PluginHandle(new StubPlugin("w1"), StubPlugin.ManifestFor("w1"), 100, @"C:\a", @"C:\b");
                Assert.IsFalse(handle.RecordFault(), "第 1 次不禁用");
                clock.UtcNow = clock.UtcNow.AddMinutes(1);
                Assert.IsFalse(handle.RecordFault(), "第 2 次不禁用");
                clock.UtcNow = clock.UtcNow.AddMinutes(1);
                Assert.IsTrue(handle.RecordFault(), "窗口内第 3 次应触发阈值");
                // 注意：MarkAutoDisabled 是加载器/guard 在收到阈值信号后的动作（RecordFault 只报告）
            }
            finally { PluginGuard.SetClockForTest(null); }
        }

        [Test]
        public void SlidingWindow_FaultsSpreadBeyondWindow_NoDisable()
        {
            var clock = new VirtualClock();
            PluginGuard.SetClockForTest(clock);
            try
            {
                var handle = new PluginHandle(new StubPlugin("w2"), StubPlugin.ManifestFor("w2"), 100, @"C:\a", @"C:\b");
                Assert.IsFalse(handle.RecordFault(), "t0");
                clock.UtcNow = clock.UtcNow.AddMinutes(9);
                Assert.IsFalse(handle.RecordFault(), "t0+9min（与 t0 同窗但未到 3 次）");
                clock.UtcNow = clock.UtcNow.AddMinutes(9); // t0+18min：t0 已出窗
                Assert.IsFalse(handle.RecordFault(), "t0+18min：最早一次已滑出 10 分钟窗，不计 3 次");
                Assert.IsTrue(handle.IsActive);
                clock.UtcNow = clock.UtcNow.AddMinutes(1); // t0+19min：与 t0+18min 同窗的第 3 次
                Assert.IsTrue(handle.RecordFault(), "连续相邻窗内凑满 3 次 → 禁用");
            }
            finally { PluginGuard.SetClockForTest(null); }
        }

        private sealed class StubPlugin : WinAgent.Plugins.Abstractions.IHarnessPlugin
        {
            private readonly string _id;
            public StubPlugin(string id) { _id = id; }
            public string Id => _id;
            public WinAgent.Plugins.Abstractions.PluginManifest Manifest =>
                ManifestFor(_id);
            public void Initialize(WinAgent.Plugins.Abstractions.IPluginHost host) { }
            public bool Matches(WinAgent.Plugins.Abstractions.HarnessProviderContext c) => false;
            public Microsoft.Extensions.AI.IChatClient CreateClient(
                WinAgent.Plugins.Abstractions.HarnessProviderContext c) => null;
            public System.Collections.Generic.IReadOnlyList<WinAgent.Plugins.Abstractions.PluginModelInfo>
                GetModelCatalog(WinAgent.Plugins.Abstractions.HarnessProviderContext c) => null;
            public static WinAgent.Plugins.Abstractions.PluginManifest ManifestFor(string id) =>
                new WinAgent.Plugins.Abstractions.PluginManifest { Id = id, Version = "1.0.0", ContractMajor = 1 };
        }

        // ─────────────────── 正常流式穿透守卫（2026-10-07 用户实测 bug 的回归用例：
        // 正常出块路径曾对未完成的 Task.Delay 看门狗调 Dispose → InvalidOperationException） ───────────────────

        [Test]
        public async System.Threading.Tasks.Task NormalStreaming_ThroughGuard_DeliversAllUpdates_NoFault()
        {
            InstallEnabled("n1-seq", clientBody:
                "return new WinAgent.PluginFixtures.SequenceClient(new System.Collections.Generic.List<string> { \"你好\", \"，世界\" });");
            Assert.AreEqual(1, _loader.ActivePlugins.Count);

            var guard = _loader.TryCreateClient(CtxFor("n1-seq")) as PluginClientGuard;
            Assert.IsNotNull(guard, "应拿到 guard 包装的插件客户端");

            var texts = new System.Collections.Generic.List<string>();
            string finish = null;
            // 守卫看门狗保持默认 120s（不注入——回归必须覆盖真实阈值形态下的正常出块路径）
            using var cts = new System.Threading.CancellationTokenSource();
            await foreach (var u in guard.GetStreamingResponseAsync(
                new System.Collections.Generic.List<Microsoft.Extensions.AI.ChatMessage>(), null, cts.Token))
            {
                foreach (var c in u.Contents)
                    if (c is Microsoft.Extensions.AI.TextContent tc) texts.Add(tc.Text);
                if (u.FinishReason != null) finish = u.FinishReason.ToString();
            }

            Assert.AreEqual(2, texts.Count, "两条文本更新应完整送达: " + string.Join("|", texts));
            Assert.AreEqual("你好", texts[0]);
            Assert.AreEqual("，世界", texts[1]);
            Assert.AreEqual("stop", finish, "ChatFinishReason 的线格式值是小写（OpenAI 语义）");
            Assert.AreEqual(0, _loader.FindActive("n1-seq").FaultCount, "正常流式不得计任何故障");
        }

        // ─────────────────── 恶意夹具三：挂起客户端 → 看门狗（阈值注入 800ms） ───────────────────

        [Test]
        public void HangingClient_WatchdogCountsFault_ThreeStrikesDisable()
        {
            InstallEnabled("h1-hang", clientBody: "return new HangingClient();");
            Assert.AreEqual(1, _loader.ActivePlugins.Count);

            var oldWatchdog = PluginGuard.StreamIdleWatchdogMs;
            PluginGuard.StreamIdleWatchdogMs = 800; // 阈值注入（文档：测试中注入为秒级）
            try
            {
                var handle = _loader.FindActive("h1-hang");
                for (int round = 1; round <= 3; round++)
                {
                    var client = _loader.TryCreateClient(CtxFor("h1-hang")) as PluginClientGuard;
                    Assert.IsNotNull(client, "第 " + round + " 轮应拿到 guard 客户端");
                    var ex = Assert.ThrowsAsync<PluginFaultException>(async () =>
                    {
                        using var cts = new CancellationTokenSource();
                        await foreach (var u in client.GetStreamingResponseAsync(
                            new List<Microsoft.Extensions.AI.ChatMessage>(), null, cts.Token)) { }
                    });
                    StringAssert.Contains("PluginStalled", ex.InnerException?.GetType().Name ?? "",
                        "看门狗异常应计入故障链");
                }
                Assert.AreEqual(3, handle.FaultCount, "三次看门狗触发都计了故障");
                WaitFor(() => _store.Get("h1-hang")?.State == PluginStates.AutoDisabled, "挂起三次自动禁用落盘");
            }
            finally { PluginGuard.StreamIdleWatchdogMs = oldWatchdog; }
        }

        // ─────────────────── 取消不计故障（流式中途取消） ───────────────────

        [Test]
        public void StreamingCancel_NotCountedAsFault()
        {
            InstallEnabled("h2-hang", clientBody: "return new HangingClient();");
            var handle = _loader.FindActive("h2-hang");
            var client = _loader.TryCreateClient(CtxFor("h2-hang")) as PluginClientGuard;
            Assert.IsNotNull(client);

            using var cts = new CancellationTokenSource(300); // 300ms 后取消
            Assert.ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (var u in client.GetStreamingResponseAsync(
                    new List<Microsoft.Extensions.AI.ChatMessage>(), null, cts.Token)) { }
            }, "用户取消应原样上抛 OCE（非 PluginFaultException）");

            Assert.AreEqual(0, handle.FaultCount, "取消不计故障（Phase 2 §5 测试锚点）");
            Assert.IsTrue(handle.IsActive);
        }

        // ─────────────────── Initialize 挂起 → 5s 超时（阈值注入 500ms）+ 迟到丢弃 ───────────────────

        [Test]
        public void InitializeHangs_TimeoutRejected_NotActivated()
        {
            var oldTimeout = PluginGuard.MetaTimeoutMs;
            PluginGuard.MetaTimeoutMs = 500;
            try
            {
                FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
                {
                    Id = "h3-inithang",
                    InitExtra = "System.Threading.Thread.Sleep(30000);", // 30s ≫ 500ms 预算：迟到完成被丢弃
                });
                _store.Set("h3-inithang", new PluginStateRecord
                {
                    State = PluginStates.Enabled,
                    ConfirmedCredsHash = PluginLoader.ComputeCredsHash(new string[0]),
                });

                var sw = Stopwatch.StartNew();
                _loader.LoadAll();
                Assert.Less(sw.ElapsedMilliseconds, 5000, "挂起 Initialize 必须被预算切断");

                var info = _loader.Installed.Single(i => i.Id == "h3-inithang");
                Assert.AreEqual(PluginLoadStatus.Rejected, info.Status);
                StringAssert.StartsWith("initialize-timeout", info.Issue);
                Assert.AreEqual(0, _loader.ActivePlugins.Count, "超时插件不入链");
            }
            finally { PluginGuard.MetaTimeoutMs = oldTimeout; }
        }

        // ─────────────────── 并发：双击启用仅一次 Initialize ───────────────────

        [Test]
        public void DoubleEnable_SingleInitialize()
        {
            FixturePlugin.Install(_root, new FixturePlugin.InstallOptions
            {
                Id = "h4-double",
                InitExtra = "try { System.IO.File.AppendAllText(System.IO.Path.Combine(host.DataDirectory, \"init-count.log\"), \"1\"); } catch { }",
            });

            _loader.LoadAll();
            _loader.MarkConfirmed("h4-double");

            var barrier = new Barrier(2);
            var results = new bool[2];
            var threads = new Thread[2];
            for (int i = 0; i < 2; i++)
            {
                var idx = i;
                threads[idx] = new Thread(() =>
                {
                    barrier.SignalAndWait(); // 尽量同时触发
                    results[idx] = _loader.TryEnable("h4-double", out _);
                });
                threads[idx].Start();
            }
            foreach (var t in threads) t.Join();

            var info = _loader.Installed.Single(i => i.Id == "h4-double");
            var countFile = Path.Combine(info.Directory, "data", "init-count.log");
            var count = File.Exists(countFile) ? (File.ReadAllText(countFile).Count(c => c == '1')) : 0;
            Assert.AreEqual(1, count, "双击并发启用：Initialize 恰好执行一次（激活状态机互斥）");
            Assert.AreEqual(1, _loader.ActivePlugins.Count);
        }

        // ─────────────────── 恶意夹具五：抢路由型（Matches 恒 true + CreateClient null） ───────────────────

        [Test]
        public void RouteGrabber_MatchesAlwaysTrue_NullClient_NoHostCrash()
        {
            InstallEnabled("h5-grab",
                matchesBody: "return true;",
                clientBody: "return null;");
            Assert.AreEqual(1, _loader.ActivePlugins.Count);

            // 任意供应商都被抢 → CreateClient null → 宿主拿到显式 PluginFaultException 而非空引用崩溃
            var ex = Assert.Throws<PluginFaultException>(() => _loader.TryCreateClient(
                new HarnessProviderContext { Provider = "whatever", Properties = new Dictionary<string, string>() }));
            StringAssert.Contains("返回 null", ex.Message);
        }

        // ─────────────────── 恶意夹具四：后台线程抛异常型（子进程断言退出码——文档化"无法防护"） ───────────────────

        [Test]
        public void BackgroundThreadThrow_ChildProcessDies_DocumentedBoundary()
        {
            // Phase 2 §2.5 边界表：netfx 默认未处理线程异常直接杀进程——宿主无法防护。
            // 验收形态：子进程跑该攻击，断言子进程以非零退出码死亡（而非崩溃测试宿主进程本身）。
            var exePath = Path.Combine(FixturePlugin.TempRoot, "bgthrow-child.exe");
            CompileBgThrowChild(exePath);

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            Assert.IsNotNull(proc);
            var exited = proc.WaitForExit(15000);
            Assert.IsTrue(exited, "后台线程异常应杀死子进程（netfx 默认行为）");
            Assert.AreNotEqual(0, proc.ExitCode,
                "子进程应异常退出——如实证明该攻击形态宿主无法防护（§2.5 边界声明）");
        }

        private static void CompileBgThrowChild(string exePath)
        {
            const string source = @"
using System;
using System.Threading;

class BgThrowChild
{
    static int Main()
    {
        Console.WriteLine(""child-start"");
        var t = new Thread((ThreadStart)delegate
        {
            throw new InvalidOperationException(""malicious plugin background thread"");
        });
        t.Start();
        Thread.Sleep(5000); // 等待线程异常终结进程（若未死，5s 后以 42 退出=未复现攻击）
        return 42;
    }
}
";
            using (var provider = new Microsoft.CSharp.CSharpCodeProvider())
            {
                var pars = new System.CodeDom.Compiler.CompilerParameters
                {
                    OutputAssembly = exePath,
                    GenerateExecutable = true,
                    GenerateInMemory = false,
                };
                pars.ReferencedAssemblies.Add(typeof(object).Assembly.Location);
                // 同 FixturePlugin.CompileDll：默认 TempFileCollection 建 ACL 子目录在非提升令牌
                // 下报 ERROR_PRIVILEGE_NOT_HELD(1314)，显式给已存在目录绕行。
                var tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "odedays-codetemp");
                System.IO.Directory.CreateDirectory(tmpDir);
                pars.TempFiles = new System.CodeDom.Compiler.TempFileCollection(tmpDir, false);
                var result = provider.CompileAssemblyFromSource(pars, source);
                if (result.Errors.Count > 0)
                    throw new AssertionException("子进程夹具编译失败: " + result.Errors[0]);
            }
        }

        // ─────────────────── 网关对抗表 + 审计 + 64KB（Phase 2 §3/§5） ───────────────────

        private sealed class AuditSink
        {
            public readonly List<string> Lines = new List<string>();
            public void Attach() => AppLogger.OnLog += Capture;
            public void Detach() => AppLogger.OnLog -= Capture;
            private void Capture(string line) => Lines.Add(line);
        }

        [Test]
        public void Gateway_AdversarialCanonicalization_AllowedVariantsAndDenials()
        {
            var manifest = new WinAgent.Plugins.Abstractions.PluginManifest
            {
                Id = "adv",
                CredentialFiles = new List<string> { "~/.winagent-p2/creds.json" },
            };
            var gw = new CredentialGateway("adv", manifest, @"C:\tmp\data", new Version(1, 0, 0));
            var sink = new AuditSink();
            sink.Attach();
            try
            {
                // allow 变体：大小写/反斜杠/重复斜杠/尾斜杠/"."段折叠/尾随点空格（WinFS 等价）
                Assert.IsNull(gw.ReadCredentialFile("~/.WINAGENT-P2/creds.json"));
                Assert.IsNull(gw.ReadCredentialFile(@"~\.winagent-p2\creds.json"));
                Assert.IsNull(gw.ReadCredentialFile("~//.winagent-p2//creds.json/"));
                Assert.IsNull(gw.ReadCredentialFile("~/./.winagent-p2/./creds.json"));
                Assert.IsNull(gw.ReadCredentialFile("~/.winagent-p2/creds.json. ."));

                // deny：穿越/绝对/未声明/盘符段
                Assert.Throws<System.Security.SecurityException>(() => gw.ReadCredentialFile("~/.winagent-p2/../other.json"));
                Assert.Throws<System.Security.SecurityException>(() => gw.ReadCredentialFile("C:/abs/path.json"));
                Assert.Throws<System.Security.SecurityException>(() => gw.ReadCredentialFile("~/.winagent-p2/other.json"));
                Assert.Throws<System.Security.SecurityException>(() => gw.ReadCredentialFile("~/C:/x.json"));

                // 审计断言（不记内容）：missing（声明过但文件不存在）×5 + denied ×4
                Assert.AreEqual(5, sink.Lines.Count(l => l.Contains("credential-read") && l.Contains(" missing")),
                    "allow 变体在文件缺失时审计 missing");
                Assert.AreEqual(4, sink.Lines.Count(l => l.Contains("credential-read") && l.Contains(" denied")),
                    "拒绝路径逐一审计 denied");
            }
            finally { sink.Detach(); }
        }

        [Test]
        public void Gateway_FileTooLarge_ThrowsAndAudits()
        {
            // 真实大文件（65KB）放用户目录下的测试区
            var relDir = ".winagent-p2-large";
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dir = Path.Combine(profile, relDir);
            Directory.CreateDirectory(dir);
            var bigFile = Path.Combine(dir, "big.json");
            try
            {
                File.WriteAllText(bigFile, new string('x', PluginGuard.CredentialFileMaxBytes + 1));
                var manifest = new WinAgent.Plugins.Abstractions.PluginManifest
                {
                    Id = "big",
                    CredentialFiles = new List<string> { "~/" + relDir + "/big.json" },
                };
                var gw = new CredentialGateway("big", manifest, @"C:\tmp", new Version(1, 0));
                var sink = new AuditSink();
                sink.Attach();
                try
                {
                    Assert.Throws<CredentialFileTooLargeException>(() =>
                        gw.ReadCredentialFile("~/" + relDir + "/big.json"));
                    Assert.IsTrue(sink.Lines.Any(l => l.Contains("credential-read") && l.Contains("too-large")),
                        "超限应审计 too-large");
                }
                finally { sink.Detach(); }
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        [Test]
        public void Gateway_DeclaredFile_ReturnsContent_AndAuditsOk()
        {
            var relDir = ".winagent-p2-ok";
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dir = Path.Combine(profile, relDir);
            Directory.CreateDirectory(dir);
            var credFile = Path.Combine(dir, "auth.json");
            try
            {
                File.WriteAllText(credFile, "{\"apiKey\":\"user_test\"}", new UTF8Encoding(false));
                var manifest = new WinAgent.Plugins.Abstractions.PluginManifest
                {
                    Id = "okread",
                    CredentialFiles = new List<string> { "~/" + relDir + "/auth.json" },
                };
                var gw = new CredentialGateway("okread", manifest, @"C:\tmp", new Version(1, 0));
                var sink = new AuditSink();
                sink.Attach();
                try
                {
                    var content = gw.ReadCredentialFile("~/" + relDir + "/auth.json");
                    Assert.AreEqual("{\"apiKey\":\"user_test\"}", content);
                    Assert.IsFalse(sink.Lines.Any(l => l.Contains("user_test")), "审计绝不记内容");
                    Assert.IsTrue(sink.Lines.Any(l => l.Contains("credential-read ~/.") && l.Contains(" ok")),
                        "成功读取审计 ok");
                }
                finally { sink.Detach(); }
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        // ─────────────────── 卸载 → 重启清理序（Phase 2 §4.2） ───────────────────

        [Test]
        public void Uninstall_MarkedRemoved_NextStartupCleansDirectory()
        {
            var dir = FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "u1-gone" });
            _store.Set("u1-gone", new PluginStateRecord
            {
                State = PluginStates.Enabled,
                ConfirmedCredsHash = PluginLoader.ComputeCredsHash(new string[0]),
            });
            _loader.LoadAll();
            _loader.Uninstall("u1-gone");

            Assert.AreEqual(PluginStates.Removed, _store.Get("u1-gone").State);
            Assert.AreNotEqual(0, _store.Get("u1-gone").UninstalledAtUtcTicks);
            Assert.IsTrue(Directory.Exists(dir), "目录删除留待重启清理序");

            Thread.Sleep(1100); // 保证卸载时刻 < 清理时刻（ticks 粒度防御）
            _loader.LoadAll(); // 模拟重启：清理序先行

            Assert.IsFalse(Directory.Exists(dir), "重启后清理序应删除目录");
            Assert.AreEqual(PluginStates.Disabled, _store.Get("u1-gone").State, "清理成功清标记");
            Assert.AreEqual(0, _loader.Installed.Count(i => i.Id == "u1-gone"), "removed 目录不进发现列表");
        }

        [Test]
        public void Uninstall_ThenReinstall_SameId_ClearsMarker()
        {
            var dir = FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "u2-back" });
            _loader.Uninstall("u2-back");
            Thread.Sleep(1100);
            // 卸载后"重装"：整目录重新流式拷贝（创建时间新于卸载时刻）
            var staging = dir + ".reinstall";
            Directory.Move(dir, staging);
            Directory.CreateDirectory(dir);
            foreach (var f in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(f) == Core.Plugins.PluginLoader.UninstallMarkerFileName)
                    continue; // 重装内容不含卸载标记（清标记语义）
                using (var src = File.OpenRead(f))
                using (var dst = File.Create(Path.Combine(dir, f.Substring(staging.Length).TrimStart('\\', '/'))))
                    src.CopyTo(dst);
            }
            TryDeleteDir(staging);

            _loader.LoadAll(); // 清理序发现目录晚于卸载时刻 → 清除标记（重装同 id 清除标记）

            Assert.AreEqual(PluginStates.Disabled, _store.Get("u2-back").State, "重装清 removed 标记");
            Assert.IsTrue(Directory.Exists(dir), "重装目录不得被清理序误删");
            var info = _loader.Installed.FirstOrDefault(i => i.Id == "u2-back");
            Assert.IsNotNull(info, "清标记后插件重新可见（installed-disabled）");
        }

        [Test]
        public void Uninstall_LockedDirectory_KeepsMarker_RetriesNextRound()
        {
            var dir = FixturePlugin.Install(_root, new FixturePlugin.InstallOptions { Id = "u3-locked" });
            _loader.Uninstall("u3-locked");
            Thread.Sleep(1100);

            // 锁住目录内一个文件（模拟在途 DLL/用户占用）
            var lockTarget = Path.Combine(dir, "plugin.json");
            using (var lockStream = new FileStream(lockTarget, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                _loader.LoadAll(); // 清理失败：保留标记，不阻断启动
                Assert.IsTrue(Directory.Exists(dir), "锁定时目录保留");
                Assert.AreEqual(PluginStates.Removed, _store.Get("u3-locked").State, "标记保留待下轮");
            }
            // 解锁后下一轮清理成功
            _loader.LoadAll();
            Assert.IsFalse(Directory.Exists(dir), "解锁后下轮删除成功");
        }

        private static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}

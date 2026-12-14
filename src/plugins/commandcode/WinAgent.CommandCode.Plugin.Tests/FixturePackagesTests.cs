using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using WinAgent.CommandCode.Plugin;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.CommandCode.Plugin.Tests
{
    /// <summary>
    /// 夹具自测（Phase 3 §3.4 作者一行自测的实证 + §5 验收）：
    /// FixtureRunner.RunAll(pluginDir, plugin) 空结果=全绿。
    /// 封闭性：apiBase 注入回环 + skipWarmup + 占位 ApiKey——断网环境同样全绿
    /// （预热被禁用，任何真网外泄都会表现为超时/连接失败红）。
    /// </summary>
    [TestFixture]
    public class FixturePackagesTests
    {
        private static string PluginSourceDir => Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "WinAgent.CommandCode.Plugin"));

        private CommandCodePlugin _plugin;

        [SetUp]
        public void SetUp()
        {
            _plugin = new CommandCodePlugin();
            _plugin.Initialize(new FakeHost { DataDirectory = Path.Combine(PluginSourceDir, "data") });
        }

        private sealed class FakeHost : IPluginHost
        {
            public string DataDirectory { get; set; }
            public Version HostVersion => new Version(1, 0);
            public string ReadCredentialFile(string p) => null;
            public void Log(PluginLogLevel l, string m) { }
        }

        [Test]
        public void FixtureRunner_AllPackages_Green()
        {
            var results = WinAgent.PluginFixtures.FixtureRunner.RunAll(PluginSourceDir, _plugin);
            Assert.That(results, Is.Empty,
                "夹具应全绿: " + string.Join("; ", results.Select(r => r.ToString())));
        }

        [Test]
        public void FixtureRunner_StreamErrorRetry_CompletesFast_WithBackoffInjection()
        {
            var dir = Path.Combine(PluginSourceDir, "fixtures", "stream-error-retry");
            var sw = Stopwatch.StartNew();
            var result = WinAgent.PluginFixtures.FixtureRunner.RunPackage(dir, _plugin);
            sw.Stop();
            Assert.IsTrue(result.Passed, result.ToString());
            Assert.Less(sw.ElapsedMilliseconds, 2000,
                "注入 retryBackoffMs=100 后，两次失败+一次成功的完整重试链应 <2s（实测 " + sw.ElapsedMilliseconds + "ms）");
        }

        [Test]
        public void FixtureRunner_CatalogFallback_Still85_WithoutSidecarFile()
        {
            // 目录型夹具的"红→绿验证回落路径"：临时把 data/models.json 挪走 → GetModelCatalog 应回落内嵌快照仍 85
            var dataDir = Path.Combine(PluginSourceDir, "data");
            var modelsPath = Path.Combine(dataDir, "models.json");
            var moved = modelsPath + ".moved";
            var pluginNoSidecar = new CommandCodePlugin();
            try
            {
                if (File.Exists(modelsPath))
                {
                    File.Move(modelsPath, moved);
                    pluginNoSidecar.Initialize(new FakeHost { DataDirectory = dataDir });
                }
                else
                {
                    pluginNoSidecar = _plugin; // 测试环境本来就没有（已挪走）——直接用
                }

                var dir = Path.Combine(PluginSourceDir, "fixtures", "catalog-fallback");
                var result = WinAgent.PluginFixtures.FixtureRunner.RunPackage(dir, pluginNoSidecar);
                Assert.IsTrue(result.Passed, "sidecar 缺失时应回落内嵌快照仍 85: " + result);
            }
            finally
            {
                if (File.Exists(moved)) File.Move(moved, modelsPath);
            }
        }

        [Test]
        public void FixtureRunner_CliVersionRef_ChangedSidecar_StillGreen()
        {
            // §5 验收：改 protocol.json 的 cli_version → 全部夹具仍绿（${cli_version} 引用生效，
            // 消灭"改 JSON 后跟着改 N 个夹具"回退）。真网请求头变化由人工冒烟确认。
            var dataDir = Path.Combine(PluginSourceDir, "data");
            var protocolPath = Path.Combine(dataDir, "protocol.json");
            var backup = File.ReadAllText(protocolPath);
            try
            {
                // 原子写改版本（写侧规范：temp+Replace；UTF-8 无 BOM）
                var modified = backup.Replace("\"cli_version\": \"1.74.3\"", "\"cli_version\": \"9.99.99\"");
                Assert.AreNotEqual(backup, modified, "测试前提：能定位 cli_version 字段");
                WinAgent.PluginFixtures.SidecarIO.WriteJsonAtomic(protocolPath, modified);

                var results = WinAgent.PluginFixtures.FixtureRunner.RunAll(PluginSourceDir, _plugin);
                Assert.That(results, Is.Empty, "改 cli_version 后夹具应仍绿（${ref} 生效）: "
                    + string.Join("; ", results.Select(r => r.ToString())));
            }
            finally
            {
                WinAgent.PluginFixtures.SidecarIO.WriteJsonAtomic(protocolPath, backup);
            }
        }

        [Test]
        public void SidecarIO_Utf16File_ExplicitError_NotSilentFallback()
        {
            // §5 验收：PowerShell 5.1 Out-File（UTF-16）产物 → 明确报错不静默回落
            var tmpDir = Path.Combine(Path.GetTempPath(), "winagent-p3-badenc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                var badPath = Path.Combine(tmpDir, "protocol.json");
                File.WriteAllText(badPath, "{\"cli_version\":\"1.74.3\"}", Encoding.Unicode); // UTF-16 LE
                var ex = Assert.Throws<InvalidOperationException>(() =>
                    WinAgent.PluginFixtures.SidecarIO.ReadJson(badPath));
                StringAssert.Contains("UTF-16", ex.Message);
                StringAssert.Contains(badPath, ex.Message, "错误文案需定位文件");
            }
            finally { try { Directory.Delete(tmpDir, true); } catch { } }
        }
    }
}

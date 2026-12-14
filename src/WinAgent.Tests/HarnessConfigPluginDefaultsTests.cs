using System;
using System.IO;
using NUnit.Framework;
using WinAgent.Core.Plugins;

namespace WinAgent.Tests
{
    /// <summary>
    /// 发布版插件默认态（2026-12-12 定稿）：sql 插件首启显式落 disabled，
    /// 用户手动启用后的记录不被默认补齐覆盖。
    /// </summary>
    [TestFixture]
    public class HarnessConfigPluginDefaultsTests
    {
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "winagent-cfg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Test]
        public void FreshConfig_SeedsSqlPluginDisabled()
        {
            var path = Path.Combine(_dir, "config.json");
            var cfg = HarnessConfig.Load(path);

            Assert.IsTrue(cfg.Agent.Plugins.ContainsKey("sql"), "首启配置应显式包含 sql 记录");
            Assert.AreEqual(PluginStates.Disabled, cfg.Agent.Plugins["sql"].State,
                "发布版首启 sql 插件应为 disabled");
        }

        [Test]
        public void ExistingEnabledState_IsNotOverwritten()
        {
            var path = Path.Combine(_dir, "config.json");
            var cfg = HarnessConfig.Load(path);
            cfg.Agent.Plugins["sql"] = new PluginStateRecord { State = PluginStates.Enabled };
            cfg.Save();

            var loaded = HarnessConfig.Load(path);

            Assert.AreEqual(PluginStates.Enabled, loaded.Agent.Plugins["sql"].State,
                "用户启用后，默认补齐不得覆盖为 disabled");
        }
    }
}

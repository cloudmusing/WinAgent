using System;
using System.IO;
using NUnit.Framework;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.PluginTemplate.Tests
{
    /// <summary>模板一行自测：夹具全绿（空结果=全绿）。作者后续在此追加插件单测。</summary>
    [TestFixture]
    public class EchoPluginTests
    {
        private static string PluginDir => Path.GetFullPath(Path.Combine(
            TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "WinAgent.PluginTemplate"));

        private sealed class FakeHost : IPluginHost
        {
            public string DataDirectory { get; set; }
            public Version HostVersion => new Version(1, 0);
            public string ReadCredentialFile(string p) => null;
            public void Log(PluginLogLevel l, string m) { }
        }

        [Test]
        public void Fixtures_AllGreen()
        {
            var plugin = new EchoPlugin();
            plugin.Initialize(new FakeHost { DataDirectory = Path.Combine(PluginDir, "data") });
            var failures = WinAgent.PluginFixtures.FixtureRunner.RunAll(PluginDir, plugin);
            Assert.That(failures, Is.Empty, "夹具应全绿: " + string.Join("; ", failures));
        }
    }
}

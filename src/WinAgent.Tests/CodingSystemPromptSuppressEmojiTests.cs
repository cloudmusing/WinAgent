using NUnit.Framework;
using WinAgent;
using WinAgent.Core.Configuration;

namespace WinAgent.Tests
{
    /// <summary>
    /// SuppressEmoji 提示词半截（2026-11-10 源工程 移植）：开关开→Communication 段
    /// 注入纯文本句；关/null agentCfg→不注入（默认提示词逐字节不变）。渲染剥除半截由
    /// ChatAppearanceFactory→MakeEmojiAwareRuns 承担，不在本测范围。
    /// </summary>
    [TestFixture]
    public class CodingSystemPromptSuppressEmojiTests
    {
        private const string Rule = "Do not use emoji or decorative symbol characters";

        [OneTimeSetUp]
        public void OneTimeSetUp() => WinAgent.Core.Services.AppLogger.UseIsolatedTestLog();

        [Test]
        public void SuppressEmoji_On_InjectsRule()
        {
            var prompt = CodingSystemPrompt.Build(TestContext.CurrentContext.TestDirectory, null,
                new AgentConfig { SuppressEmoji = true });
            StringAssert.Contains(Rule, prompt);
        }

        [Test]
        public void SuppressEmoji_Off_NoRule()
        {
            var prompt = CodingSystemPrompt.Build(TestContext.CurrentContext.TestDirectory, null,
                new AgentConfig { SuppressEmoji = false });
            StringAssert.DoesNotContain(Rule, prompt);
        }

        [Test]
        public void AgentCfg_Null_NoRule()
        {
            // CLI 旧调用路径与 GUI 自检探针（Program.cs --selftest）传 null——必须安全且不注入
            var prompt = CodingSystemPrompt.Build(TestContext.CurrentContext.TestDirectory, null, null);
            StringAssert.DoesNotContain(Rule, prompt);
        }
    }
}

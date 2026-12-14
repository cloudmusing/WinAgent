using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using WinAgent.Core.Services;

namespace WinAgent.Tests
{
    /// <summary>
    /// ChatMarkdownBuilder（聊天面板右键「复制对话/导出对话」，2026-10-27，
    /// 参考 源工程 ChatPane.BuildChatMarkdown 模板）：
    /// blocks 会话 → ## User / ## Assistant / ### Tool（Arguments + 配对 Result）结构；
    /// thinking 不导出；工具结果全文导出不二次截断（2026-10-28，落库已过隐私管道上限）；
    /// 错误结果标 ❌；老格式（ToolCallsJson）兼容；孤立 tool_use / 空输入不崩；空会话返回 ""。
    /// </summary>
    [TestFixture]
    public class ChatMarkdownBuilderTests
    {
        private static StoredMessage User(string text) =>
            new StoredMessage { Role = "user", Content = text };

        private static StoredMessage ToolResult(string callId, string content, bool error = false) =>
            new StoredMessage { Role = "tool", ToolCallId = callId, Content = content, IsError = error };

        [Test]
        public void BlocksConversation_FullMarkdown_ThinkingExcluded()
        {
            var blocks = "[{\"type\":\"thinking\",\"thinking\":\"内心独白不该外泄\"}," +
                         "{\"type\":\"text\",\"text\":\"好的，已处理\"}," +
                         "{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"fs_read\",\"input\":\"{\\\"path\\\":\\\"a.txt\\\"}\"}]";
            var md = ChatMarkdownBuilder.Build(new List<StoredMessage>
            {
                User("帮我看下 a.txt"),
                new StoredMessage { Role = "assistant", Content = blocks },
                ToolResult("t1", "line1\nline2"),
            });

            StringAssert.Contains("## User", md);
            StringAssert.Contains("帮我看下 a.txt", md);
            StringAssert.Contains("## Assistant", md);
            StringAssert.Contains("好的，已处理", md);
            StringAssert.Contains("### Tool: `fs_read`", md);
            StringAssert.Contains("**Arguments:**", md);
            StringAssert.Contains("{\"path\":\"a.txt\"}", md, "参数保持合法 JSON 展示");
            StringAssert.Contains("**Result:** ✅ OK", md);
            StringAssert.Contains("line1\nline2", md);
            Assert.That(md, Does.Not.Contain("内心独白不该外泄"), "thinking 不导出");
            // tool 行只在配对 ### Tool 节里出现，不单独成节
            Assert.That(md.Split('\n').Count(l => l.Trim() == "## Tool"), Is.EqualTo(0));
        }

        [Test]
        public void ErrorToolResult_MarkedWithError()
        {
            var blocks = "[{\"type\":\"text\",\"text\":\"出错了\"}," +
                         "{\"type\":\"tool_use\",\"id\":\"e1\",\"name\":\"fs_write\",\"input\":\"{}\"}]";
            var md = ChatMarkdownBuilder.Build(new List<StoredMessage>
            {
                User("写一下"),
                new StoredMessage { Role = "assistant", Content = blocks },
                ToolResult("e1", "disk full", error: true),
            });
            StringAssert.Contains("**Result:** ❌ Error", md);
        }

        [Test]
        public void LongToolResult_ExportedInFull()
        {
            // 2026-10-28 根因修复：旧 500 字截断让"复制对话"拿去复盘只见 "... (truncated)"，
            // 排障证据被导出层切没；落库内容已过隐私管道 256KB/2000 行上限，导出全文
            var blocks = "[{\"type\":\"tool_use\",\"id\":\"big\",\"name\":\"fs_read\",\"input\":\"{}\"}]";
            string big = new string('x', 600) + "|TAIL|";
            var md = ChatMarkdownBuilder.Build(new List<StoredMessage>
            {
                new StoredMessage { Role = "assistant", Content = blocks },
                ToolResult("big", big),
            });
            Assert.That(md, Does.Not.Contain("... (truncated)"), "导出层不二次截断");
            StringAssert.Contains("|TAIL|", md, "600+ 字结果全文导出（含尾部）");
            StringAssert.Contains(big, md);
        }

        [Test]
        public void OldFormatAssistant_ToolCallsJson_AlsoExported()
        {
            // 老格式（blocks 化之前）：content 纯文本 + tool_calls_json 列
            var md = ChatMarkdownBuilder.Build(new List<StoredMessage>
            {
                new StoredMessage
                {
                    Role = "assistant",
                    Content = "老格式回复",
                    ToolCallsJson = "[{\"id\":\"t9\",\"function\":{\"name\":\"fs_write\",\"arguments\":\"{\\\"k\\\":1}\"}}]"
                },
                ToolResult("t9", "written"),
            });
            StringAssert.Contains("## Assistant", md);
            StringAssert.Contains("老格式回复", md);
            StringAssert.Contains("### Tool: `fs_write`", md);
            StringAssert.Contains("written", md);
        }

        [Test]
        public void ToolUseWithoutResult_SectionEmitted_NoCrash()
        {
            var blocks = "[{\"type\":\"tool_use\",\"id\":\"orphan\",\"name\":\"fs_read\",\"input\":\"{}\"}]";
            var md = ChatMarkdownBuilder.Build(new List<StoredMessage>
            {
                new StoredMessage { Role = "assistant", Content = blocks },
            });
            StringAssert.Contains("### Tool: `fs_read`", md);
            Assert.That(md, Does.Not.Contain("**Result:**"), "无配对结果行不给 Result 节");
        }

        [Test]
        public void EmptyOrNull_ReturnsEmpty()
        {
            Assert.AreEqual("", ChatMarkdownBuilder.Build(null));
            Assert.AreEqual("", ChatMarkdownBuilder.Build(new List<StoredMessage>()));
        }
    }
}

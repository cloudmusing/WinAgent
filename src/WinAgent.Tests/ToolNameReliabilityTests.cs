using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using WinAgent.Core.Llm;
using WinAgent.Core.Tools;

namespace WinAgent.Tests
{
    /// <summary>
    /// 工具名可靠性回归（批 1，docs/plans/2026-10-08-search-reliability-fs-grep.md R4/R5）：
    /// R5 ToolNameSanitizer——conv 229 实证 deepseek DSML 流式标记污染 Function.Name
    /// （'grep_placeholder&lt;/｜DSML｜｜ parameter&gt;…' 乱码名两次被拒、各废一轮）；
    /// R4 RegisteredToolNames——幻觉工具名错误消息附清单引导，动态名（MCP 外部可控）
    /// 一律按 [A-Za-z0-9_.-] 过滤防注入。
    /// </summary>
    [TestFixture]
    public class ToolNameReliabilityTests
    {
        // ── R5：Sanitize ────────────────────────────────────────────────

        [Test]
        public void Sanitize_Conv229DsmlPollutedName_TruncatesToCleanName()
        {
            // conv 229 seq 149 实况样本（\n 分隔的多段 DSML 标记 + 半截 invoke 片段）
            var raw = "grep_placeholder</｜DSML｜｜ parameter>\n</｜DSML｜｜ invoke>\n<｜DSML｜｜ invoke name=";
            Assert.AreEqual("grep_placeholder", ToolNameSanitizer.Sanitize(raw));
        }

        [Test]
        public void Sanitize_CleanRegisteredName_Unchanged()
        {
            foreach (var name in new[] { "grep", "read", "run_command", "os_sysinfo", "mcp__server__tool" })
                Assert.AreEqual(name, ToolNameSanitizer.Sanitize(name), name);
        }

        [Test]
        public void Sanitize_TagStraddle_JoinsFragments()
        {
            // 已知并接受的残余语义：剥标记拼接两侧片段（写类工具照常弹卡，方案 R5 留痕）
            Assert.AreEqual("fs_grep", ToolNameSanitizer.Sanitize("fs_<｜x｜>grep"));
        }

        [Test]
        public void Sanitize_UnclosedTag_TruncatesAtOpen()
        {
            Assert.AreEqual("fs_grep", ToolNameSanitizer.Sanitize("fs_grep<junk"));
        }

        [Test]
        public void Sanitize_OverlongUnclosedTag_Truncates()
        {
            // 窗口 64 内无 '>'：视普通非法字符截断，防把超长正文整段吞掉
            Assert.AreEqual("ab", ToolNameSanitizer.Sanitize("ab<" + new string('x', 200)));
        }

        [Test]
        public void Sanitize_EmptyOrGarbage_ReturnsNull()
        {
            Assert.IsNull(ToolNameSanitizer.Sanitize(null));
            Assert.IsNull(ToolNameSanitizer.Sanitize("   "));
            Assert.IsNull(ToolNameSanitizer.Sanitize("</｜DSML｜｜ parameter>"));
            Assert.IsNull(ToolNameSanitizer.Sanitize("｜｜"));
        }

        [Test]
        public void Sanitize_AllRegisteredNames_AreFixedPoints()
        {
            // 方案 R5 字符集断言：全部已注册工具名必须已是 Sanitize 的不动点
            //（若未来出现含其他字符的注册名，应扩字符集而非让它被截断）。
            var names = ToolDispatcher.RegisteredToolNames();
            Assert.IsNotEmpty(names);
            foreach (var n in names)
                Assert.AreEqual(n, ToolNameSanitizer.Sanitize(n), $"registered name is not a fixed point: {n}");
        }

        // ── R4：RegisteredToolNames ─────────────────────────────────────

        [Test]
        public void RegisteredToolNames_ContainsCoreSearchTools_Sorted()
        {
            var names = ToolDispatcher.RegisteredToolNames();
            // 命名对齐(2026-10-09):五件套在引导清单中按正名输出,旧名仍有效但不引导
            CollectionAssert.Contains(names, "grep");
            CollectionAssert.Contains(names, "read");
            CollectionAssert.IsOrdered(names);
            // 稳定：两次调用序列一致（动态表 copy-on-write 快照下无竞态差异）
            CollectionAssert.AreEqual(names, ToolDispatcher.RegisteredToolNames());
        }

        [Test]
        public void RegisteredToolNames_FiltersInvalidDynamicName()
        {
            // 动态名来自 MCP 服务器 tools/list（外部可控）——非法字符名不得进清单（审核 S-M2）
            ToolDispatcher.RegisterDynamic("tests__bad name\r\n[ERROR]",
                new AgentToolAttribute("tests__bad name\r\n[ERROR]", "test fixture: invalid dynamic name") { NeedsWrite = true },
                (args, ct, progress) => "{}");
            try
            {
                var names = ToolDispatcher.RegisteredToolNames();
                CollectionAssert.DoesNotContain(names, "tests__bad name\r\n[ERROR]");
            }
            finally
            {
                // 2026-11-06 起有注销面（UnregisterDynamic）：真清理，不再残留全局表
                ToolDispatcher.UnregisterDynamic("tests__bad name\r\n[ERROR]");
            }
        }
    }
}

using System;
using System.Linq;
using NUnit.Framework;
using WinAgent.UI.Terminal;

namespace WinAgent.Tests
{
    /// <summary>
    /// S7（v4 §4.4）终端桥回归：VtScreen.TailLines 快照（裁剪/tail 帽）、term_read/term_send
    /// 无终端页签的可行动文案、term_send 8KB 帽、子代理闭集排除、StrongAsk 文案参数化
    ///（评审安全 P0：不再硬编码数据库措辞）。
    /// </summary>
    [TestFixture]
    public class TermBridgeToolsTests
    {
        [Test]
        public void TailLines_TailAndTrim()
        {
            var screen = new VtScreen(40, 5);
            for (int i = 1; i <= 12; i++)
                screen.Process("line-" + i + (i < 12 ? "\r\n" : ""));
            var tail = screen.TailLines(5);
            Assert.AreEqual(5, tail.Length, "tail=末 5 行");
            StringAssert.StartsWith("line-8", tail[0]);
            Assert.AreEqual("line-12", tail[4]);
            Assert.IsFalse(tail.Any(l => l != l.TrimEnd()), "行尾空白裁剪");
        }

        [Test]
        public void TailLines_ZeroAndOne()
        {
            var screen = new VtScreen(20, 3);
            screen.Process("abc");
            Assert.AreEqual(0, screen.TailLines(0).Length);
            var three = screen.TailLines(3);   // 全屏 3 行（内容在第 0 行——tail=N 相对屏底）
            Assert.AreEqual(3, three.Length);
            StringAssert.Contains("abc", three[0]);
        }

        [Test]
        public void TermRead_NoPane_ActionableText()
        {
            // 测试进程无终端页签——ActiveInstance 为 null（若 guitest 探针进程并发跑同套件，此断言
            // 依赖 null 前置；宿主测试均为独立进程安全）
            if (WinAgent.UI.TerminalPane.ActiveInstance != null) Assert.Ignore("宿主进程内有活动终端（探针态）——跳过 null 路径");
            var outp = WinAgent.TermTools.Read(10, true);
            StringAssert.Contains("终端页签未打开", outp);
            StringAssert.Contains("终端", outp);
        }

        [Test]
        public void TermSend_NoPane_AndSizeCap()
        {
            if (WinAgent.UI.TerminalPane.ActiveInstance != null) Assert.Ignore("宿主进程内有活动终端（探针态）——跳过 null 路径");
            StringAssert.Contains("终端页签未打开", WinAgent.TermTools.Send("dir", true));
            StringAssert.Contains("ERROR", WinAgent.TermTools.Send("", true), "空文本拒");
            var big = new string('x', 9 * 1024);
            StringAssert.Contains("8KB 上限", WinAgent.TermTools.Send(big, false), "8KB 帽（评审安全 P2）");
        }

        [Test]
        public void SubToolSet_ExcludesTermSend_NotTermRead()
        {
            var sub = WinAgent.HarnessToolSet.BuildSubToolSet();
            var names = sub.Select(t => t.Function.Name).ToList();
            Assert.IsFalse(names.Contains("term_send"), "term_send 子代理排除（os_task 同哲学——任意命令执行原语不进子代理）");
            Assert.IsTrue(names.Contains("term_read"), "term_read 只读放行");
        }

        [Test]
        public void MainToolSet_ContainsTermTools()
        {
            var main = WinAgent.HarnessToolSet.Build();
            var names = main.Select(t => t.Function.Name).ToList();
            Assert.IsTrue(names.Contains("term_read"));
            Assert.IsTrue(names.Contains("term_send"));
        }

        [Test]
        public void StrongAskText_NotHardcodedSql()
        {
            var attr = new WinAgent.Core.Tools.AgentToolAttribute("term_send", "x")
            {
                NeedsWrite = true,
                StrongAsk = true,
                StrongAskCategory = "终端输入",
            };
            var cfg = new WinAgent.Core.Configuration.AgentConfig { PermissionMode = "auto" };
            string reason, label;
            var decision = WinAgent.Core.Tools.PermissionEvaluator.Evaluate("term_send", attr, cfg, out reason, out label);
            Assert.AreEqual(WinAgent.Core.Tools.PermissionDecision.Ask, decision);
            StringAssert.Contains("终端输入", reason);
            StringAssert.DoesNotContain("数据库", reason, "评审安全 P0：StrongAsk 文案不再硬编码数据库措辞");
            StringAssert.DoesNotContain("SQL", reason);
        }
    }
}

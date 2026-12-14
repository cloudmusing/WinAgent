using System;
using System.Linq;
using System.Threading;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;
using NUnit.Framework;

namespace WinAgent.Tests
{
    /// <summary>
    /// 思考卡孤儿轮治理（2026-10-22 自 源工程 同步，源工程 docs/plans/2026-10-22-multi-thinking-cards.md）：
    /// 工具调用被短路的轮次（权限 Deny/工具名未注册——AgentLoop 不触发 onToolStart）没有
    /// 任何思考卡熄灭信号；若轮号推进不收尾旧轮，孤儿卡 ThinkingStreaming 永真，多个短路轮
    /// 累积出多张"同时思考"的卡片。
    /// F-A 轮号推进时收尾 / F-B 迟到批防复活 / F-C 跨轮清扫 / F-D 跨轮收尾时长保真。
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
    public class ThinkingOrphanCardTests
    {
        [Test]
        public void OrphanRound_ThinkingExtinguishedAtNextRoundBegin()
        {
            var host = new ChatHostControl();
            host.AddMessage(new MessageItem { Role = MessageRole.Assistant });
            host.BeginStreamingResponseRound();
            host.AppendThinking("短路轮思考(无正文无工具)");
            var first = host.GetLastMessage().Timeline[0];
            Assert.IsTrue(first.ThinkingStreaming, "短路轮思考进行中应呼吸");

            host.BeginStreamingResponseRound();   // F-A：推进时收尾上一轮孤儿卡
            host.AppendThinking("第二轮思考");

            var msg = host.GetLastMessage();
            Assert.AreEqual(2, msg.Timeline.Count(x => x?.Type == TimelineBlockType.Thinking),
                "新一轮思考必须是独立卡片");
            Assert.IsFalse(msg.Timeline[0].ThinkingStreaming, "孤儿卡在新一轮开始时必须熄灭(F-A)");
            Assert.IsTrue(msg.Timeline[1].ThinkingStreaming, "新一轮思考卡正常呼吸");
            Assert.IsNotNull(msg.Timeline[0].ThinkingDurationMs, "孤儿卡收尾时应定稿时长");
        }

        [Test]
        public void LateReasoningAfterToolCard_DoesNotResurrect()
        {
            var host = new ChatHostControl();
            host.AddMessage(new MessageItem { Role = MessageRole.Assistant });
            host.BeginStreamingResponseRound();
            host.AppendThinking("思考");
            host.AppendTimelineTool(null, "read", "{}");
            var block = host.GetLastMessage().Timeline[0];
            Assert.IsFalse(block.ThinkingStreaming, "工具卡出现即收尾思考");

            host.AppendThinking("迟到批");   // StreamingBatcher 竞态迟到的同轮 reasoning

            Assert.IsFalse(block.ThinkingStreaming, "迟到批不得复活已定稿卡(F-B)");
            StringAssert.Contains("迟到批", block.ThinkingContent, "迟到内容仍要落卡不丢失");
        }

        [Test]
        public void LateRestoredThinkingAfterToolCard_DoesNotResurrect()
        {
            var host = new ChatHostControl();
            host.AddMessage(new MessageItem { Role = MessageRole.Assistant });
            host.BeginStreamingResponseRound();
            host.SetLastThinkingContent("思考");
            host.AppendTimelineTool(null, "read", "{}");
            host.SetLastThinkingContent("思考+迟到");   // 加密模式权威覆盖路径的迟到批

            var block = host.GetLastMessage().Timeline[0];
            Assert.IsFalse(block.ThinkingStreaming, "权威覆盖路径同样不得复活(F-B)");
            StringAssert.Contains("迟到", block.ThinkingContent);
        }

        [Test]
        public void StaleOldRoundStreamingBlock_SweptOnNextBoundary()
        {
            var host = new ChatHostControl();
            host.AddMessage(new MessageItem { Role = MessageRole.Assistant });
            host.BeginStreamingResponseRound();
            host.AppendThinking("当前轮思考");
            host.AppendTimelineTool(null, "read", "{}");
            // 伪造历史轮遗留的流式卡（模拟绕过 F-A/F-B 的未知路径，验证 F-C 兜底）
            var stale = new TimelineBlock
            {
                Type = TimelineBlockType.Thinking,
                ThinkingStreaming = true,
                StreamingResponseRound = 1   // 小于当前轮
            };
            host.GetLastMessage().Timeline.Insert(0, stale);

            host.AppendStreamingChar("当前轮正文");   // 触发 CompleteRoundThinking

            Assert.IsFalse(stale.ThinkingStreaming, "跨轮清扫必须熄灭历史遗留流式卡(F-C)");
        }

        [Test]
        public void OrphanDuration_UsesLastDeltaNotSweepTime()
        {
            var host = new ChatHostControl();
            host.AddMessage(new MessageItem { Role = MessageRole.Assistant });
            host.BeginStreamingResponseRound();
            host.AppendThinking("思考");
            var block = host.GetLastMessage().Timeline[0];
            var now = DateTime.UtcNow;
            block.ThinkingStartedUtc = now.AddSeconds(-30);      // 起点 30s 前
            block.ThinkingLastDeltaUtc = now.AddSeconds(-28);    // 最后 chunk 28s 前（思考 2s）

            host.BeginStreamingResponseRound();   // 孤儿卡跨轮收尾

            Assert.AreEqual(2000, block.ThinkingDurationMs,
                "跨轮收尾时长 = lastDelta - started，不含等待下一轮请求的空闲(F-D)");
        }

        [Test]
        public void InterleavedReasoningWithoutTool_StillRelights()
        {
            var host = new ChatHostControl();
            host.AddMessage(new MessageItem { Role = MessageRole.Assistant });
            host.BeginStreamingResponseRound();
            host.AppendThinking("第一段");
            var block = host.GetLastMessage().Timeline[0];
            host.AppendStreamingChar("中间正文");
            Assert.IsFalse(block.ThinkingStreaming, "进入正文阶段即收尾思考");

            host.AppendThinking("第二段");   // 同轮仅有 Text 块 → 合法交错

            Assert.IsTrue(block.ThinkingStreaming,
                "同轮 reasoning→content→reasoning 交错第二次思考应重新呼吸(回归保护)");
            StringAssert.Contains("第二段", block.ThinkingContent);
        }
    }
}

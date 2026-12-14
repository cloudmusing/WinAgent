using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using WinAgent;
using SvTraceView = WinAgent.Core.Services.TraceView;   // 枚举与 WinAgent.TraceView 控件同名，别名隔离

namespace WinAgent.Tests
{
    /// <summary>
    /// 子智能体轨迹实时同步回归（2026-10-09，用户反馈"子智能体详细信息没有在轨迹中体现"）：
    /// MainWindow.onSubAgentEvent 此前只落库（trajectory_events.subtool）+ 喂 depute 聊天卡，
    /// 不喂实时轨迹面板——运行中轨迹页只有挂起的 depute_exploration 一行，重开会话才由
    /// MergeEventSteps 回填出 subtool 明细。修复 = FeedSubAgentTrace 喂 turn.Trace。覆盖：
    /// ① TraceView 控件层探针（GuiTestSubAgentTraceProbe）：并行 callId 键控不串槽 /
    ///    主线 _lastTool 不被子事件覆盖 / 拒绝路径（无 ToolStart 的 ToolDone 直接落定稿行）/
    ///    "子智能体结束"收口行 / Finished 后孤儿待定清理；
    /// ② 实时/回放同构：与 MainWindow.RecordSubAgentTrajectory 落库行同构的事件经
    ///    ConversationTraceBuilder.Build 回放，Subtool 步骤的 Text/Args/Result/DurationMs/
    ///    IsError/轮号与实时喂入的定稿行字面一致（两端口径漂移即红）。
    /// </summary>
    [TestFixture]
    public class SubAgentTraceFeedTests
    {
        [Test, Apartment(ApartmentState.STA)]
        public void LiveProbe_SubAgentRowsFeedIntoTraceView()
        {
            var tv = new TraceView();
            string r = tv.GuiTestSubAgentTraceProbe();
            Assert.IsTrue(r.StartsWith("ok"), "探针失败: " + r);
        }

        [Test]
        public void Replay_SubToolStepsMatchLiveFeedShape()
        {
            // 夹具镜像 RecordSubAgentTrajectory 落库行结构：ToolDone=标题工具名/预览参数摘要/
            // 载荷结果摘要/meta{ms,err,callId}；Finished=标题"子智能体结束"/预览摘要行。
            // messages：user → assistant(tool_use depute callA) → tool(结果)；事件毫秒精度落在
            // assistant 秒精度之后（MergeEventSteps 双指针因果序）。
            var base0 = DateTime.Now.AddMinutes(-3);
            var msgs = new List<Core.Services.StoredMessage>
            {
                new Core.Services.StoredMessage { Role = "user", Content = "委派探针", CreatedAt = base0 },
                new Core.Services.StoredMessage
                {
                    Role = "assistant",
                    CreatedAt = base0.AddSeconds(5),
                    Content = "[{\"type\":\"tool_use\",\"id\":\"callA\",\"name\":\"depute_exploration\","
                             + "\"input\":\"{\\\"task\\\":\\\"扫一遍\\\"}\"}]"
                },
                new Core.Services.StoredMessage
                { Role = "tool", ToolCallId = "callA", Content = "子智能体报告：完成", CreatedAt = base0.AddSeconds(9) }
            };
            var events = new List<Core.Services.TrajectoryEventRecord>
            {
                new Core.Services.TrajectoryEventRecord
                {
                    Kind = "subtool", Title = "fs_read_file", Preview = "{\"path\":\"a.cs\"}",
                    Payload = "A 的结果", Meta = "{\"ms\":120,\"err\":false,\"callId\":\"callA\"}",
                    CreatedAt = base0.AddSeconds(6)
                },
                new Core.Services.TrajectoryEventRecord
                {
                    Kind = "subtool", Title = "run_command", Preview = "{\"cmd\":\"git log\"}",
                    Payload = "B 的结果", Meta = "{\"ms\":340,\"err\":true,\"callId\":\"callA\"}",
                    CreatedAt = base0.AddSeconds(7)
                },
                new Core.Services.TrajectoryEventRecord
                {
                    Kind = "subtool", Title = "子智能体结束", Preview = "✓ 3s · 子1K入·0K出",
                    Meta = "{\"err\":false,\"callId\":\"callA\"}", CreatedAt = base0.AddSeconds(8)
                }
            };

            var trace = Core.Services.ConversationTraceBuilder.Build(1, msgs, SvTraceView.Ui, events);

            var subs = new List<Core.Services.TraceStep>();
            Core.Services.TraceStep depute = null;
            foreach (var s in trace.Steps)
            {
                if (s.Kind == Core.Services.TraceStepKind.Subtool) subs.Add(s);
                if (s.Kind == Core.Services.TraceStepKind.Tool && s.Text == "depute_exploration") depute = s;
            }

            // 字面与实时探针（LiveProbe）钉的同批数据一致 —— 实时/回放同构
            Assert.AreEqual(3, subs.Count, "回放应有 3 行 subtool（两支工具 + 结束行）");
            Assert.IsNotNull(depute, "depute 主线工具行应存在");
            Assert.AreEqual("子智能体报告：完成", depute.Result, "depute 行应配对到主线 tool 结果");

            Assert.AreEqual("fs_read_file", subs[0].Text);
            Assert.AreEqual("{\"path\":\"a.cs\"}", subs[0].Args);
            Assert.AreEqual("A 的结果", subs[0].Result);
            Assert.IsFalse(subs[0].IsError);
            Assert.AreEqual(120, subs[0].DurationMs);

            Assert.AreEqual("run_command", subs[1].Text);
            Assert.AreEqual("B 的结果", subs[1].Result);
            Assert.IsTrue(subs[1].IsError);
            Assert.AreEqual(340, subs[1].DurationMs);

            Assert.AreEqual("子智能体结束", subs[2].Text);
            Assert.AreEqual("✓ 3s · 子1K入·0K出", subs[2].Args);
            Assert.IsFalse(subs[2].IsError);

            // 事件侧步骤继承轮号（MergeEventSteps 轮号回填），与实时喂入 TurnIndex=_liveTurn 同口径
            Assert.AreEqual(1, subs[0].TurnIndex, "subtool 行应归入第 1 轮");
            Assert.AreEqual(1, subs[2].TurnIndex, "结束行应归入第 1 轮");
        }
    }
}

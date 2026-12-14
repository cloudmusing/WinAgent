using System.Collections.Generic;
using System.Text;
using System.Windows;
using NUnit.Framework;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;

namespace WinAgent.Tests
{
    /// <summary>
    /// 流式三点占位回归（2026-11-04 用户报：模型已输出思考、"思考"行已在直播时，
    /// 其上方仍在播三点动画——截图见会话 338 断流重试场景）：
    /// 根因 = 断流重试 ResetLastStreamingContent 清空 timeline 后 Touch 重建，
    /// 此时视图仍处流式增量态（_streamingActive=true），空 timeline 渲染出 TypingDots
    /// 占位并登记 body；重试后的首个思考块经"纯追加"增量路径落进同一 body，
    /// 增量路径不重建 body，占位残留在内容顶上。
    /// 断言首个可见块（思考/正文）落地后占位被摘除。
    /// </summary>
    [TestFixture]
    public class ChatMessageViewTypingDotsTests
    {
        private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : class
        {
            var found = new List<T>();
            void Walk(DependencyObject node)
            {
                if (node == null) return;
                if (node is T hit) found.Add(hit);
                foreach (var child in LogicalTreeHelper.GetChildren(node))
                    if (child is DependencyObject d) Walk(d);
            }
            Walk(root);
            return found;
        }

        // 复刻断流重试后的现场：视图已进入流式增量态，assistant 消息 timeline 为空
        // 且 IsStreaming=true → Rebuild 渲染三点占位并登记 body（_renderedBlockCount=0）。
        private static ChatMessageView BuildRetryStateView(MessageItem msg, out ChatMessageViewModel vm)
        {
            var view = new ChatMessageView { Width = 600, Height = 900 };
            view.Measure(new Size(600, 900));
            view.Arrange(new Rect(0, 0, 600, 900));
            vm = new ChatMessageViewModel(msg);
            view.DataContext = vm;          // 首绑（OnDataContextChanged 会复位流式态）
            view.SetStreamingMode(true);    // 此前一轮已进入增量路径，重试 reset 不退出该态
            vm.IsStreaming = true;          // ResetLastStreamingContent 末尾 Touch 同路径
            return view;
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void TypingDots_RemovedWhenThinkingBlockAppended()
        {
            var msg = new MessageItem { Role = MessageRole.Assistant, RawMarkdown = "" };
            var view = BuildRetryStateView(msg, out _);
            Assert.That(FindDescendants<TypingDots>(view), Is.Not.Empty,
                "空正文流式期（等首 token）应显示三点占位");

            msg.Timeline = new List<TimelineBlock>
            {
                new TimelineBlock
                {
                    Type = TimelineBlockType.Thinking,
                    ThinkingContent = "only [DemoTst].[dbo].[t_COP]",
                    ThinkingStreaming = true,
                    TextBuffer = new StringBuilder("only [DemoTst].[dbo].[t_COP]")
                }
            };

            Assert.That(view.TryApplyStreamingIncrement(thinking: true), Is.True,
                "首个思考块应走纯追加增量路径");
            Assert.That(FindDescendants<TypingDots>(view), Is.Empty,
                "思考已开始输出，三点占位必须消失");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void TypingDots_RemovedWhenTextBlockAppended()
        {
            var msg = new MessageItem { Role = MessageRole.Assistant, RawMarkdown = "" };
            var view = BuildRetryStateView(msg, out _);
            Assert.That(FindDescendants<TypingDots>(view), Is.Not.Empty,
                "空正文流式期（等首 token）应显示三点占位");

            msg.Timeline = new List<TimelineBlock>
            {
                new TimelineBlock
                {
                    Type = TimelineBlockType.Text,
                    TextContent = "Nested Loops 表示外层行驱动内层查找。",
                    TextBuffer = new StringBuilder("Nested Loops 表示外层行驱动内层查找。")
                }
            };
            msg.RawMarkdown = "Nested Loops 表示外层行驱动内层查找。";

            Assert.That(view.TryApplyStreamingIncrement(thinking: false), Is.True,
                "首个正文块应走纯追加增量路径");
            Assert.That(FindDescendants<TypingDots>(view), Is.Empty,
                "正文已开始输出，三点占位必须消失");
        }
    }
}

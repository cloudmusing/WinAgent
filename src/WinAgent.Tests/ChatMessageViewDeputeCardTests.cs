using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;

namespace WinAgent.Tests
{
    /// <summary>
    /// ChatMessageView depute 卡回归（app.log 2026-10-07 刷屏根因）：
    /// 参数摘要行（10-04）与子智能体嵌套时间线（10-02）曾在 BuildToolBlock 各建
    /// body 且都 Add(text)——depute 卡（有参数摘要 + SubAgentChildren 非空）同一
    /// 结果框被加进两个逻辑父，Rebuild 抛「指定的元素已经是另一个元素的逻辑子元素」，
    /// 轮末收尾（FinalizeLastMessage）与尺寸重建全部中断：会话停在"工作中"，
    /// 子智能体卡无状态。本用例按会话 228 的真实形态构造数据，断言：
    /// 1) Rebuild 不再抛 InvalidOperationException（修复前首建即炸）；
    /// 2) 卡片正文三件齐备：参数摘要行 + 嵌套时间线 + 报告结果框；
    /// 3) Touch 二次重建同口径（尺寸变化/轮末收尾同路径）不炸不丢件。
    /// </summary>
    [TestFixture]
    public class ChatMessageViewDeputeCardTests
    {
        private static MessageItem BuildDeputeMessage()
        {
            // 会话 228 形态：assistant 定稿消息 = depute 工具块（带参数摘要可生成 +
            // 子时间线两块）+ 轮末最终回答文本块（触发工作过程折叠路径，与线上栈一致）。
            return new MessageItem
            {
                Role = MessageRole.Assistant,
                // 展开"工作过程折叠"：默认折叠态下过程块不进树，断言走用户展开后的完整正文
                WorkFoldExpanded = true,
                Timeline = new List<TimelineBlock>
                {
                    new TimelineBlock
                    {
                        Type = TimelineBlockType.Tool,
                        ToolName = "depute_exploration",
                        ToolCallId = "call_depute_1",
                        // 展开态：折叠卡的正文延迟装配不挂逻辑树，断言需在展开态找三件套
                        ToolExpanded = true,
                        ToolArguments = "{\"task\":\"探索 D:\\\\Projects\\\\Zcode-CE 的网络指纹\",\"effort\":\"high\"}",
                        ToolStatus = "ok",
                        ToolResult = "[结论] 报告正文：客户端身份是纯 HTTP 指纹。",
                        SubAgentSummary = "✓ 3m4s · 子717K入(命中83%)·8K出",
                        SubAgentChildren = new List<TimelineBlock>
                        {
                            new TimelineBlock { Type = TimelineBlockType.Thinking, ThinkingContent = "子思考：先看 headers。" },
                            new TimelineBlock
                            {
                                Type = TimelineBlockType.Tool,
                                ToolName = "fs_grep",
                                ToolArguments = "{\"query\":\"anthropic-version\"}",
                                ToolStatus = "ok",
                                ToolResult = "packages/shared/src/zcode-source-headers.ts:1"
                            }
                        }
                    },
                    new TimelineBlock { Type = TimelineBlockType.Text, TextContent = "调研完成。以下是完整结论。" }
                }
            };
        }

        // ChatMessageView : Border，正文经 Child 挂逻辑树（未套模板前可视树不完整）——
        // 按逻辑树递归最稳：UIElementCollection.Add 即建立逻辑父子（正是本 bug 的异常来源）。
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

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void DeputeCard_WithArgsDigestAndTimeline_RebuildDoesNotThrowAndBodyComplete()
        {
            var view = new ChatMessageView { Width = 600, Height = 900 };
            view.Measure(new Size(600, 900));
            view.Arrange(new Rect(0, 0, 600, 900));

            var vm = new ChatMessageViewModel(BuildDeputeMessage());
            Assert.DoesNotThrow(() => view.DataContext = vm, "Rebuild 不应抛逻辑子元素异常");

            // 虚拟化先轻后重（2026-10-08 卡顿修复）：首绑/回收绑定为轻量折叠壳
            // （正文三件套不构建）。本断言的"完整正文"对应升级后的全量渲染——
            // 与生产 UpgradeCompactViews 同路径：复位标志 + Touch 触发全量 Rebuild。
            view.CompactRealize = false;
            vm.Touch();
            AssertBodyComplete(view);

            // 二次重建（Touch=强制整树重建，同尺寸变化/轮末收尾路径）
            Assert.DoesNotThrow(vm.Touch);
            AssertBodyComplete(view);
        }

        private static string DumpTree(DependencyObject root)
        {
            var sb = new System.Text.StringBuilder();
            void Walk(DependencyObject node, int depth)
            {
                if (node == null || depth > 14) return;
                sb.Append(new string(' ', depth * 2)).Append(node.GetType().Name);
                if (node is TextBlock t && !string.IsNullOrEmpty(t.Text)) sb.Append("  «").Append(t.Text, 0, Math.Min(40, t.Text.Length)).Append('»');
                if (node is TextBox x && !string.IsNullOrEmpty(x.Text)) sb.Append("  «").Append(x.Text, 0, Math.Min(40, x.Text.Length)).Append('»');
                sb.AppendLine();
                foreach (var child in LogicalTreeHelper.GetChildren(node))
                    if (child is DependencyObject d) Walk(d, depth + 1);
            }
            Walk(root, 0);
            return sb.ToString();
        }

        private static void AssertBodyComplete(ChatMessageView view)
        {
            view.Measure(new Size(600, 900));
            view.Arrange(new Rect(0, 0, 600, 900));
            var dump = DumpTree(view);

            // 报告结果框（CreateReadOnlyTextBox 的只读 TextBox）
            TextBox result = null;
            foreach (var tb in FindDescendants<TextBox>(view))
                if ((tb.Text ?? "").Contains("[结论] 报告正文")) { result = tb; break; }
            Assert.IsNotNull(result, "depute 卡应包含报告结果框。逻辑树：\n" + dump);

            // 嵌套子时间线头部摘要行（BuildSubAgentTimeline 的 summary TextBlock）
            TextBlock summary = null;
            foreach (var tb in FindDescendants<TextBlock>(view))
                if ((tb.Text ?? "").Contains("✓ 3m4s")) { summary = tb; break; }
            Assert.IsNotNull(summary, "depute 卡应包含子智能体时间线摘要行");

            // 命令行块（2026-10-09 起为可选中复制的只读 TextBox,ToolTip 挂完整原始参数是它的指纹）
            System.Windows.Controls.TextBox digest = null;
            foreach (var tb in FindDescendants<System.Windows.Controls.TextBox>(view))
                if ((tb.ToolTip as string ?? "").Contains("Zcode-CE")) { digest = tb; break; }
            Assert.IsNotNull(digest, "depute 卡应包含命令行块(TextBox)");

            // 三件必须同属一个逻辑父链：结果框的唯一逻辑父是正文 StackPanel
            var parent = result.Parent;
            Assert.IsInstanceOf<StackPanel>(parent, "结果框逻辑父应为正文 StackPanel");
        }
    }
}

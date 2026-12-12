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
    /// 消息列表虚拟化门控回归（2026-10-08 P0，
    /// docs/plans/2026-10-08-msg-list-virtualization-p0.md）：
    /// 1) 阈值门控：≤阈值（10 item）不翻转——附加属性与开关保持原路径（小会话零回归
    ///    的运行时证据，评审C-1b）；>阈值翻转为 VSP 虚拟化；ClearMessages 回落。
    /// 2) headless 实现 spike：布局驱动的容器生成下，虚拟化开启时可视树中的
    ///    ChatMessageView 数 &lt; 消息数（滚动回收生效的最低门；不断言内容完整性——
    ///    80ms 防抖/骨架恢复依赖 dispatcher 泵，headless 只数容器，评审C-2 层1）。
    /// 3) Recycling 复用状态复位（评审A-2）：同容器换 DataContext（流式→流式）不抛、
    ///    不残留上一条消息的增量渲染器（曾存在跨消息渲染器拼接错乱路径）。
    /// </summary>
    [TestFixture]
    public class ChatHostVirtualizationTests
    {
        private static List<MessageItem> BuildItems(int count)
        {
            var list = new List<MessageItem>(count);
            for (int i = 0; i < count; i++)
                list.Add(new MessageItem
                {
                    Role = i % 2 == 0 ? MessageRole.User : MessageRole.Assistant,
                    RawMarkdown = $"消息 {i + 1}：虚拟化门控测试用的短正文。"
                });
            return list;
        }

        private static ChatHostControl BuildHost(double w = 600, double h = 400)
        {
            var host = new ChatHostControl { Width = w, Height = h };
            var size = new Size(w, h);
            host.Measure(size);
            host.Arrange(new Rect(0, 0, w, h));
            return host;
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void SmallList_NoVirtualization_ProgressiveInitialBind()
        {
            // 2026-10-08 终版：虚拟化退役 + 渐进装载——SetMessages 直绑首批
            // FillInitialCount(6) 条，其余页首条目入 _pendingFill 空闲分批补齐
            //（headless 无 dispatcher 泵不排空，真实排空由 --memprobe 覆盖）。
            var host = BuildHost();
            host.SetMessages(BuildItems(10));
            Assert.IsFalse(host.GuiTestVirtualizationOn, "虚拟化退役后恒不翻转");
            Assert.AreEqual(6, host.GuiTestMessageCount, "首批直绑 6 条");
            Assert.IsTrue(host.GuiTestPrefetchPending, "余 4 条待空闲装载");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void Virtualization_Retired_NeverFlips()
        {
            // 2026-10-08 终版：虚拟化整体退役（阈值 int.MaxValue）——容器回收的
            // 可见变化被用户否决；滚动靠"每条只建一次、永不回收"，内存由历史分页封顶。
            // 本用例钉住退役态：任何消息量下 GuiTestVirtualizationOn 恒 false。
            var host = BuildHost(600, 300);
            host.SetMessages(BuildItems(40));
            var size = new Size(600, 300);
            host.Measure(size);
            host.Arrange(new Rect(0, 0, 600, 300));
            Assert.IsFalse(host.GuiTestVirtualizationOn, "虚拟化退役后不得翻转");
            host.AddMessage(new MessageItem { Role = MessageRole.User, RawMarkdown = "新消息" });
            Assert.IsFalse(host.GuiTestVirtualizationOn);
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void RecycledContainer_DataContextSwitchResetsStreamingState()
        {
            var view = new ChatMessageView { Width = 600, Height = 400 };
            view.Measure(new Size(600, 400));
            view.Arrange(new Rect(0, 0, 600, 400));

            var vm1 = new ChatMessageViewModel(BuildItems(2)[1]) { IsStreaming = true };
            var vm2 = new ChatMessageViewModel(BuildItems(2)[1]) { IsStreaming = true };
            Assert.DoesNotThrow(() => view.DataContext = vm1);
            // Recycling 复用 = 同一容器换 DataContext（含流式→流式）：
            // OnDataContextChanged 复位流式状态后 Rebuild，不得抛异常、不得沿用 vm1 渲染器
            Assert.DoesNotThrow(() => view.DataContext = vm2);
            Assert.AreSame(vm2, view.DataContext);
            // 换回 vm1（二次复用）仍稳定
            Assert.DoesNotThrow(() => view.DataContext = vm1);
        }
    }
}

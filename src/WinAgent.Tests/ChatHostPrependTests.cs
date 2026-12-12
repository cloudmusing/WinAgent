using System;
using System.Collections.Generic;
using System.Windows;
using System.Linq;
using NUnit.Framework;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;

namespace WinAgent.Tests
{
    /// <summary>
    /// 历史分页前插状态机（2026-10-08，docs/plans/2026-10-08-history-pagination.md §3.2
    /// + 评审C-4）：集合顺序（倒序 Insert(0) 保时间正序）、hasMoreOlder 状态流转、
    /// ClearMessages/AbortOlderLoad 复位、前插跨虚拟化阈值的门控一致性。
    /// 锚定像素校正 headless 不可测，由 --memprobe 的 GuiTestLastPrependAnchorDelta 断言。
    /// </summary>
    [TestFixture]
    public class ChatHostPrependTests
    {
        private static List<MessageItem> Items(int from, int count)
        {
            var list = new List<MessageItem>(count);
            for (int i = 0; i < count; i++)
                list.Add(new MessageItem
                {
                    Role = i % 2 == 0 ? MessageRole.User : MessageRole.Assistant,
                    RawMarkdown = $"消息 {from + i}"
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
        public void Prepend_OlderItemsLandInFrontInChronologicalOrder()
        {
            var host = BuildHost();
            host.SetMessages(Items(20, 4), hasMoreOlder: true, oldestUserSeq: 20);
            host.PrependMessages(Items(10, 10), hasMoreOlder: false, oldestUserSeq: 10);

            Assert.AreEqual(14, host.GuiTestMessageCount);
            var first12 = string.Join(",",
                Enumerable.Range(0, 12).Select(i => host.Messages[i].PlainText).ToArray());
            // 前插的 older（消息 10..19）时间正序排在窗前，原窗（20..23）在后
            StringAssert.StartsWith("消息 10,消息 11", first12);
            StringAssert.DoesNotContain("消息 24", string.Join(",",
                Enumerable.Range(0, 14).Select(i => host.Messages[i].PlainText).ToArray()));
            Assert.IsFalse(host.GuiTestHasMoreOlder, "hasMoreOlder 随前插更新");
            Assert.AreEqual(10, host.GuiTestOldestUserSeq, "游标随前插更新");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void ClearMessages_ResetsPaginationState()
        {
            var host = BuildHost();
            host.SetMessages(Items(0, 4), hasMoreOlder: true, oldestUserSeq: 3);
            host.ClearMessages();
            Assert.IsFalse(host.GuiTestHasMoreOlder);
            Assert.IsFalse(host.GuiTestLoadingOlder);
            Assert.IsNull(host.GuiTestOldestUserSeq);
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void AbortOlderLoad_ResetsLoadingFlag()
        {
            var host = BuildHost();
            host.SetMessages(Items(0, 4), hasMoreOlder: true, oldestUserSeq: 3);
            // 模拟装载抛异常路径（MainWindow catch 分支）：不复位则分页永久失效（评审B-3）
            host.AbortOlderLoad();
            Assert.IsFalse(host.GuiTestLoadingOlder);
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void Prepend_AcrossFormerThreshold_GateStaysRetired()
        {
            // 2026-10-08 终版：虚拟化退役（阈值 int.MaxValue）——前插跨旧阈值（10）
            // 也不得翻转；集合变更点仍统一走 UpdateVirtualization（幂等 no-op）。
            var host = BuildHost(600, 300);
            host.SetMessages(Items(0, 8), hasMoreOlder: true, oldestUserSeq: 0);
            Assert.IsFalse(host.GuiTestVirtualizationOn);
            host.PrependMessages(Items(100, 8), hasMoreOlder: false, oldestUserSeq: 100);
            Assert.IsFalse(host.GuiTestVirtualizationOn, "虚拟化退役后前插不得触发翻转");
        }
    }
}

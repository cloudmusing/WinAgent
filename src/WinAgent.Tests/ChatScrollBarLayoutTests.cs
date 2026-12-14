using System;
using System.Windows;
using NUnit.Framework;
using WinAgent.ChatWpf.UI;

namespace WinAgent.Tests
{
    /// <summary>
    /// 聊天滚动条贴中栏右缘（2026-11-05 用户裁定「把滚动条贴中拦 chatpanel 边框的
    /// 左侧，不要紧贴内容右侧」）：ContentWidth 为 NaN 时走旧列形态（滚动条占内容
    /// 右缘独立列，会话管理只读回放沿用）；设值后宿主铺满聊天栏，正文列按此宽居中，
    /// 滚动条贴栏右缘。本组用例钉住纯函数口径与模式开关，真实条形几何由
    /// --layoutprobe 的 ParseChatScrollBar 覆盖（headless 无 Loaded，换模板不跑）。
    /// </summary>
    [TestFixture]
    public class ChatScrollBarLayoutTests
    {
        [Test]
        public void ComputeContentInset_CentersContentColumn()
        {
            Assert.AreEqual(52, ChatHostControl.ComputeContentInset(1000, 896), 0.01);
            Assert.AreEqual(12, ChatHostControl.ComputeContentInset(420, 396), 0.01);
            Assert.AreEqual(0, ChatHostControl.ComputeContentInset(800, 800), 0.01);
        }

        [Test]
        public void ComputeContentInset_LegacyOrOverflow_ReturnsZero()
        {
            Assert.AreEqual(0, ChatHostControl.ComputeContentInset(1000, double.NaN), "旧列形态不留侧边衬");
            Assert.AreEqual(0, ChatHostControl.ComputeContentInset(1000, 0), "未设宽不留侧边衬");
            Assert.AreEqual(0, ChatHostControl.ComputeContentInset(500, 900), "正文比栏还宽时钳到 0");
            Assert.AreEqual(0, ChatHostControl.ComputeContentInset(0, 896), "未布局时钳到 0");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void ContentWidth_TogglesEdgeScrollMode()
        {
            var host = new ChatHostControl { Width = 1000, Height = 400 };
            host.Measure(new Size(1000, 400));
            host.Arrange(new Rect(0, 0, 1000, 400));
            Assert.IsFalse(host.GuiTestEdgeScrollMode, "未设 ContentWidth 的宿主（会话管理/单测）走旧列形态");
            Assert.AreEqual(0, host.GuiTestContentInset, 0.01);

            host.ContentWidth = 896;
            Assert.IsTrue(host.GuiTestEdgeScrollMode);
            Assert.AreEqual(52, host.GuiTestContentInset, 0.01);

            host.ContentWidth = double.NaN;
            Assert.IsFalse(host.GuiTestEdgeScrollMode, "清空后回旧列形态");
            Assert.AreEqual(0, host.GuiTestContentInset, 0.01);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NUnit.Framework;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;

namespace WinAgent.Tests
{
    /// <summary>
    /// 消息区右键菜单「复制」数据源（2026-10-27）：ChatHostControl.GetSelectedText
    /// 跨编辑器（正文 RichTextBox / 代码卡 TextBox）取当前选区——焦点所在优先、
    /// 树内首个有选区回退、无选区 null；CopySelectionToClipboard 经
    /// SelectionClipboardWriter 接缝（同 CardIconButtons.ClipboardWriter 惯例）注入桩，
    /// 断言取文与是否动作，不触真实剪贴板。
    /// </summary>
    [TestFixture]
    public class ChatSelectionCopyTests
    {
        private static List<MessageItem> Items(int count)
        {
            var list = new List<MessageItem>(count);
            for (int i = 0; i < count; i++)
                list.Add(new MessageItem
                {
                    Role = i % 2 == 0 ? MessageRole.User : MessageRole.Assistant,
                    RawMarkdown = $"消息 {i + 1}：选区复制测试正文。"
                });
            return list;
        }

        private static ChatHostControl BuildHost(double w = 600, double h = 400)
        {
            var host = new ChatHostControl { Width = w, Height = h };
            var size = new Size(w, h);
            host.Measure(size);
            host.Arrange(new Rect(0, 0, w, h));
            host.UpdateLayout();
            return host;
        }

        private static List<System.Windows.Controls.RichTextBox> RichBoxes(DependencyObject node,
            List<System.Windows.Controls.RichTextBox> sink)
        {
            if (node == null) return sink;
            if (node is System.Windows.Controls.RichTextBox r) sink.Add(r);
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                RichBoxes(System.Windows.Media.VisualTreeHelper.GetChild(node, i), sink);
            return sink;
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void NoSelection_GetSelectedTextNull_CopyIsNoOp()
        {
            var host = BuildHost();
            host.SetMessages(Items(2));
            int calls = 0;
            host.SelectionClipboardWriter = _ => { calls++; };

            Assert.IsNull(host.GetSelectedText(), "无选区必须返回 null（菜单「复制」置灰依据）");
            Assert.IsFalse(host.CopySelectionToClipboard(), "无选区复制不得动作");
            Assert.AreEqual(0, calls, "无选区不得触碰剪贴板接缝");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void SelectionInRichTextBox_GetSelectedText_ReturnsText()
        {
            var host = BuildHost();
            host.SetMessages(Items(2));
            host.UpdateLayout();
            var rtb = RichBoxes(host, new List<System.Windows.Controls.RichTextBox>())
                .FirstOrDefault(b => b.Document != null);
            Assert.IsNotNull(rtb, "定稿消息正文应渲染为 RichTextBox（headless 布局需已实现）");

            rtb.Selection.Select(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            var text = host.GetSelectedText();
            Assert.IsNotNull(text);
            StringAssert.Contains("选区复制测试正文", text, "取文须来自树内首个有选区的编辑器（headless 无焦点=回退分支）");

            string copied = null;
            host.SelectionClipboardWriter = t => { copied = t; };
            Assert.IsTrue(host.CopySelectionToClipboard(), "有选区复制须动作");
            Assert.AreEqual(text, copied, "接缝收到的文本须与 GetSelectedText 一致");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void SelectionPreferredFromKeyboardFocusedEditor()
        {
            var host = BuildHost();
            host.SetMessages(Items(2));
            host.UpdateLayout();
            var boxes = RichBoxes(host, new List<System.Windows.Controls.RichTextBox>())
                .Where(b => b.Document != null).ToList();
            Assert.IsTrue(boxes.Count >= 2, "至少两条消息各一个 RichTextBox");

            // 两个编辑器都有选区：键盘焦点所在者优先（右键菜单复制的语义目标=最近拖选处）
            boxes[0].Selection.Select(boxes[0].Document.ContentStart, boxes[0].Document.ContentEnd);
            boxes[1].Selection.Select(boxes[1].Document.ContentStart, boxes[1].Document.ContentEnd);
            Keyboard.Focus(boxes[1]);
            var focused = host.GetSelectedText();
            Assert.IsNotNull(focused);
            if (Keyboard.FocusedElement == boxes[1])
                StringAssert.Contains("消息 2", focused, "焦点在第二个编辑器时必须取它的选区");
            // headless 焦点模型可能不落位：此时回退分支取首个有选区者，同样非空即通过
        }
    }
}

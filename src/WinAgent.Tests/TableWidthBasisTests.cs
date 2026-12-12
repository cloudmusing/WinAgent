using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using NUnit.Framework;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;

namespace WinAgent.Tests
{
    /// <summary>表格宽度基准回归（2026-10-08 数值诊断修复）：压缩档列宽和 ≤ RTB 实测宽。
    /// 气泡内衬使 RTB 真宽比视图宽小 ~16px——Refit 基准必须取实测值，否则压缩表
    /// 溢出文档（右框裁切/横向滚动条）。</summary>
    [TestFixture]
    public class TableWidthBasisTests
    {
        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void CompressedTable_FitsRealRtbWidth_NoOverflow()
        {
            var msg = new MessageItem
            {
                Role = MessageRole.Assistant,
                RawMarkdown = "前置段落。\n\n| 名称说明列内容比较长一些 | 数值 | 状态列 |\n|---|---|---|\n| 第一行说明文字较长用于撑宽列 | 100 | ok |\n| 第二行说明文字更长一些用于撑出超宽表格列 | 200 | ok |\n\n后置段落。"
            };
            var view = new ChatMessageView { Width = 600 };
            var size = new Size(600, 2000);
            view.Measure(size);
            view.Arrange(new Rect(0, 0, 600, 2000));
            var vm = new ChatMessageViewModel(msg);
            view.DataContext = vm;
            view.UpdateLayout();

            // 遍历找 RichTextBox 与 Table
            var rtbs = new System.Collections.Generic.List<RichTextBox>();
            Visit(view, rtbs);
            TestContext.Progress.WriteLine($"VIEW ActualWidth={view.ActualWidth} ActualHeight={view.ActualHeight}");
            foreach (var rtb in rtbs)
            {
                TestContext.Progress.WriteLine($"RTB ActualWidth={rtb.ActualWidth} ViewportWidth={rtb.ViewportWidth} ExtentWidth={rtb.ExtentWidth}");
                foreach (var t in rtb.Document.Blocks.OfType<Table>())
                {
                    double sum = t.Columns.Sum(c => c.Width.Value);
                    TestContext.Progress.WriteLine($"  TABLE cols={t.Columns.Count} colSum={sum:F1} widths=[{string.Join(",", t.Columns.Select(c => c.Width.Value.ToString("F0")))}]");
                    TestContext.Progress.WriteLine($"  doc.PageWidth={rtb.Document.PageWidth}");
                }
            }

            // 改宽到压缩档 + Refit：列宽和必须 ≤ RTB 实测宽（基准修正断言）
            view.Width = 300;
            view.Measure(new Size(300, 2000));
            view.Arrange(new Rect(0, 0, 300, 2000));
            view.UpdateLayout();
            view.RefitWidth();
            view.UpdateLayout();
            foreach (var rtb in rtbs)
            {
                foreach (var t in rtb.Document.Blocks.OfType<Table>())
                {
                    double sum = t.Columns.Sum(c => c.Width.Value);
                    TestContext.Progress.WriteLine($"COMPRESSED RTB={rtb.ActualWidth:F0} colSum={sum:F1}");
                    Assert.LessOrEqual(sum, rtb.ActualWidth + 0.5,
                        $"压缩档列宽和 {sum:F1} 不得超过 RTB 实测宽 {rtb.ActualWidth:F1}（溢出=右框裁切/横向滚动条）");
                }
                Assert.LessOrEqual(rtb.ExtentWidth, rtb.ViewportWidth + 0.5, "文档不得超视口（无横向滚动条）");
            }
        }

        private static void Visit(System.Windows.DependencyObject node, System.Collections.Generic.List<RichTextBox> sink)
        {
            if (node == null) return;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
                if (c is RichTextBox r) sink.Add(r);
                Visit(c, sink);
            }
        }
    }
}

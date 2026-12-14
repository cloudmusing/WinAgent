using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;
using WinAgent.Core.Services;

namespace WinAgent.Tests
{
    /// <summary>
    /// 折叠展开标准机制回归（2026-11-04）：长消息折叠（user 纯文本路 / AI markdown 单 text 块闸，
    /// 前缀+切换行+展开收起双向）+ 附件行（N 附件 N 行、摘要行剥离、点击预览复用 BuildPreviewText）
    /// + 数据层（attachments JSON 回放重建、坏 JSON 容错）。ChatMessageViewDeputeCardTests 同款 STA 直建控件树。
    /// </summary>
    [TestFixture]
    public class ChatFoldTests
    {
        private static ChatMessageView BuildView(MessageItem msg)
        {
            var view = new ChatMessageView { Width = 600, Height = 900 };
            view.Measure(new Size(600, 900));
            view.Arrange(new Rect(0, 0, 600, 900));
            var vm = new ChatMessageViewModel(msg);
            view.DataContext = vm;
            view.CompactRealize = false;
            vm.Touch();
            return view;
        }

        private static string LongText(int chars)
        {
            return new string('x', chars);
        }

        private static string LongLines(int lines)
        {
            return string.Join("\n", Enumerable.Range(0, lines).Select(i => "line " + i));
        }

        // ── 阈值与前缀纯函数 ──

        [Test]
        public void FoldThreshold_CharsOrLines()
        {
            Assert.IsFalse(ChatMessageView.ExceedsFoldThreshold("short"));
            Assert.IsTrue(ChatMessageView.ExceedsFoldThreshold(LongText(ChatMessageView.FoldTextThresholdChars + 1)), "字符超阈值");
            Assert.IsTrue(ChatMessageView.ExceedsFoldThreshold(LongLines(ChatMessageView.FoldTextThresholdLines + 1)), "行数超阈值（短字符）");
            Assert.IsFalse(ChatMessageView.ExceedsFoldThreshold(LongLines(ChatMessageView.FoldTextThresholdLines)), "行数恰在上限不折叠");
        }

        // ── 摘要行剥离（纯函数）──

        [Test]
        public void StripAttachmentSummary_TailOnly()
        {
            Assert.AreEqual("正文", ChatMessageView.StripAttachmentSummaryLines("正文\n\n📎 引用 · A · B\n🖼 截图.png"));
            Assert.AreEqual("📎 开头\n正文", ChatMessageView.StripAttachmentSummaryLines("📎 开头\n正文\n📎 尾"), "只剥尾部——开头/正文中间的 📎 行不动");
            Assert.AreEqual("无摘要原样", ChatMessageView.StripAttachmentSummaryLines("无摘要原样"));
            Assert.AreEqual("", ChatMessageView.StripAttachmentSummaryLines("📎 只有附件"), "纯附件消息剥空");
            Assert.AreEqual("", ChatMessageView.StripAttachmentSummaryLines("⚡ 技能"), "技能摘要行同剥");
        }

        // ── user 长消息折叠（纯文本路）──

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void UserLongMessage_FoldedByDefault_ExpandCollapse()
        {
            var msg = new MessageItem { Role = MessageRole.User, RawMarkdown = LongText(1300) + "ENDMARK" };
            var view = BuildView(msg);
            Assert.AreEqual("folded", view.GuiTestFoldInfo, "超阈值默认折叠");
            StringAssert.DoesNotContain("ENDMARK", string.Join("", FindTexts(view)),
                "懒建钉：折叠态不建全量元素（拖宽 Rebuild 零全量成本——2026-11-04 卡顿修复）");

            Assert.DoesNotThrow(() => view.GuiTestFoldToggle(), "展开切换不抛");
            Assert.AreEqual("expanded", view.GuiTestFoldInfo);
            Assert.IsTrue(msg.LongTextExpanded, "展开态记忆在消息上");
            StringAssert.Contains("ENDMARK", string.Join("", FindTexts(view)), "展开后全量元素构建可见");

            Assert.DoesNotThrow(() => view.GuiTestFoldToggle(), "再点收起（双向）");
            Assert.AreEqual("folded", view.GuiTestFoldInfo);
            Assert.IsFalse(msg.LongTextExpanded);
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void UserShortMessage_NoFold()
        {
            var view = BuildView(new MessageItem { Role = MessageRole.User, RawMarkdown = "SELECT 1" });
            Assert.AreEqual("none", view.GuiTestFoldInfo, "短消息零变化");
            Assert.IsNull(view.GuiTestFoldToggle);
        }

        // ── AI 定稿 markdown 路（单 text 块闸）──

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void AiMessages_NeverFolded_UserOnly()
        {
            // 2026-11-05 用户裁定：长消息折叠仅用户消息——AI 定稿（单/多 text 块）全量显示
            var single = new MessageItem
            {
                Role = MessageRole.Assistant,
                Timeline = new List<TimelineBlock>
                {
                    new TimelineBlock { Type = TimelineBlockType.Text, TextContent = "结论：\n" + LongText(1300) },
                },
            };
            var view = BuildView(single);
            Assert.AreEqual("none", view.GuiTestFoldInfo, "AI 定稿唯一 text 块不折叠（仅用户消息折叠）");
            Assert.IsNull(view.GuiTestFoldToggle);
            StringAssert.Contains("结论", string.Join("", FindTexts(view)), "AI 正文全量可见");

            var multi = new MessageItem
            {
                Role = MessageRole.Assistant,
                Timeline = new List<TimelineBlock>
                {
                    new TimelineBlock { Type = TimelineBlockType.Text, TextContent = LongText(600) },
                    new TimelineBlock { Type = TimelineBlockType.Tool, ToolName = "t", ToolStatus = "ok" },
                    new TimelineBlock { Type = TimelineBlockType.Text, TextContent = LongText(700) },
                },
            };
            var view2 = BuildView(multi);
            Assert.AreEqual("none", view2.GuiTestFoldInfo, "多 text 块同样不折叠");
        }

        // ── 附件行 + 内联展开 ──

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void AttachmentRows_InlineExpandCollapse_SummaryStripped()
        {
            var f = Path.Combine(Path.GetTempPath(), "fold_" + Path.GetRandomFileName().Replace(".", "") + ".txt");
            File.WriteAllText(f, "stmt 1 SELECT a FROM t\n" + string.Join("\n", Enumerable.Range(0, 40).Select(i => "op line " + i)) + "\nTAILMARK");
            try
            {
                var msg = new MessageItem
                {
                    Role = MessageRole.User,
                    RawMarkdown = "帮我看这个计划\n\n📎 引用 · 执行计划 · 语句 1",
                    Attachments = new List<MessageAttachment>
                    {
                        new MessageAttachment { Title = "引用 · 执行计划 · 语句 1", FilePath = f, Kind = "file" },
                        new MessageAttachment { Title = "引用 · 选中代码", FilePath = f, Kind = "file" },
                    },
                };
                var view = BuildView(msg);
                var rows = view.GuiTestAttachmentRows();
                Assert.AreEqual(2, rows.Count, "逐附件一块");
                StringAssert.Contains("引用 · 执行计划 · 语句 1", rows[0]);

                // 默认收起（ZCode 形态）：露出内容开头片段、无全文尾部；点折叠区任意处展开全文
                Assert.AreEqual(new[] { "folded", "folded" }, view.GuiTestAttachmentStates(), "附件默认收起");
                var foldedTexts = string.Join("\n", FindTexts(view));
                StringAssert.Contains("stmt 1 SELECT a FROM t", foldedTexts, "折叠态露出引用内容开头片段（不点开也能瞄到）");
                StringAssert.DoesNotContain("TAILMARK", foldedTexts,
                    "懒建钉：收起态不建全文面板（拖宽 Rebuild 零全量成本——2026-11-04 卡顿修复保持）");
                Assert.AreEqual("expanded", view.GuiTestToggleAttachment(0), "点击展开");
                StringAssert.Contains("TAILMARK", string.Join("\n", FindTexts(view)), "展开后全文可见");
                Assert.AreEqual("folded", view.GuiTestToggleAttachment(0), "再点收起（双向）");
                Assert.AreEqual("expanded", view.GuiTestToggleAttachment(1), "第二块独立展开");

                // 摘要行剥离：正文不含 📎 摘要行（附件块标题本身含 📎——按整行摘要文本排除）
                var summaryLine = "📎 引用 · 执行计划 · 语句 1";
                foreach (var tb in FindTexts(view).Where(t => t != summaryLine))
                    StringAssert.DoesNotContain("帮我看这个计划\n\n📎", tb.Replace("\r", ""), "摘要行被附件块替代（裁定 0.10）");
            }
            finally { try { File.Delete(f); } catch { } }
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void PureAttachmentMessage_NoEmptyBodyCrash()
        {
            var msg = new MessageItem
            {
                Role = MessageRole.User,
                RawMarkdown = "📎 引用 · 全部执行计划",
                Attachments = new List<MessageAttachment>
                {
                    new MessageAttachment { Title = "引用 · 全部执行计划", FilePath = Path.Combine(Path.GetTempPath(), "no_such_fold.txt"), Kind = "file" },
                },
            };
            var view = BuildView(msg);   // 剥空正文不炸、不建空正文块
            Assert.AreEqual(1, view.GuiTestAttachmentRows().Count);
            StringAssert.Contains("文件不存在", string.Join("\n", FindTexts(view)), "缺失文件片段即给清理文案");
            view.GuiTestToggleAttachment(0);
            Assert.AreEqual("expanded", view.GuiTestAttachmentStates()[0]);
        }

        /// <summary>树内可读文本（TextBlock.Text/Inlines、TextBox.Text、RichTextBox→FlowDocument TextRange）
        ///——user 左对齐（类默认）正文走 markdown FlowDocument，内容在 Run 里不在 TextBlock.Text。</summary>
        private static IEnumerable<string> FindTexts(DependencyObject root)
        {
            var found = new List<string>();
            void Walk(DependencyObject node)
            {
                if (node == null) return;
                if (node is TextBlock t)
                {
                    var s = t.Text;
                    if (string.IsNullOrEmpty(s) && t.Inlines != null)
                        s = string.Join("", t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
                    if (!string.IsNullOrEmpty(s)) found.Add(s);
                }
                if (node is System.Windows.Controls.TextBox tb && !string.IsNullOrEmpty(tb.Text)) found.Add(tb.Text);
                if (node is System.Windows.Controls.RichTextBox rt && rt.Document != null)
                {
                    var s = new System.Windows.Documents.TextRange(rt.Document.ContentStart, rt.Document.ContentEnd).Text;
                    if (!string.IsNullOrEmpty(s)) found.Add(s);
                }
                foreach (var child in LogicalTreeHelper.GetChildren(node))
                    if (child is DependencyObject d) Walk(d);
            }
            Walk(root);
            return found;
        }

        // ── 数据层：回放重建 ──

        [Test]
        public void HistoryBuild_RebuildsAttachments_AndBadJsonTolerated()
        {
            var good = System.Text.Json.JsonSerializer.Serialize(new List<MessageAttachment>
            {
                new MessageAttachment { Title = "引用 · A", FilePath = @"C:\spills\quotes\a.txt", Kind = "file" },
            });
            var r = HistoryMessageBuilder.Build(new List<StoredMessage>
            {
                new StoredMessage { Role = "user", Content = "正文", Attachments = good },
                new StoredMessage { Role = "user", Content = "坏数据", Attachments = "{not json" },
                new StoredMessage { Role = "user", Content = "无附件", Attachments = null },
            }, new HistoryMessageBuilder.Options());
            Assert.AreEqual(3, r.Items.Count);
            Assert.AreEqual(1, r.Items[0].Attachments.Count, "好 JSON 重建附件列表");
            Assert.AreEqual(@"C:\spills\quotes\a.txt", r.Items[0].Attachments[0].FilePath);
            Assert.IsNull(r.Items[1].Attachments, "坏 JSON 容错 null（回放不失败）");
            Assert.IsNull(r.Items[2].Attachments);
        }
    }
}

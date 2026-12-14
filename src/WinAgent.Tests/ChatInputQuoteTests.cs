using System.IO;
using NUnit.Framework;
using WinAgent.UI;

namespace WinAgent.Tests
{
    /// <summary>
    /// ChatInputPanel.QuoteToInput 回归（2026-11-04 契约 v1.6「引用到会话」宿主落点）：
    /// 文本模式先清占位符+围栏块插入；附件模式挂 File 芯片+每次引用（唯一路径）各自成芯片。
    /// WinForms 控件直构（STA），经 internal 测试缝读快照断言。
    /// </summary>
    [TestFixture]
    public class ChatInputQuoteTests
    {
        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void TextMode_ClearsPlaceholder_InsertsFencedBlock()
        {
            var p = new ChatInputPanel();
            Assert.IsTrue(p.TestHasPlaceholder, "初始为占位符态（占位符写在 _inputBox.Text 里）");

            p.QuoteToInput("查询 3 · 选中代码", "SELECT 1", null);

            Assert.IsFalse(p.TestHasPlaceholder, "文本模式先清占位符（不拼进占位符文本）");
            var t = p.TestInputText;
            StringAssert.Contains("引用 查询 3 · 选中代码:", t);
            StringAssert.Contains("```", t);
            StringAssert.Contains("SELECT 1", t);
            StringAssert.DoesNotContain(p.GetType().Name, t);   // 无关内容混入哨兵（占位符清理的副证）
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void TextMode_ExistingContent_GetsLeadingBlankLine_NoLeadingBlankWhenEmpty()
        {
            var p = new ChatInputPanel();
            p.QuoteToInput(null, "第一条", null);
            StringAssert.StartsWith("引用", p.TestInputText.TrimStart('\r', '\n'), "空框引用开头无空行");

            p.QuoteToInput(null, "第二条", null);
            var t = p.TestInputText;
            StringAssert.Contains("第一条", t);
            StringAssert.Contains("第二条", t);
            Assert.Greater(t.IndexOf("引用", 1), 0, "有既有内容时后续引用与前文空行分隔");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void FileMode_AddsChipWithDisplayPrefix()
        {
            var p = new ChatInputPanel();
            var f1 = Path.Combine(Path.GetTempPath(), "q1_" + Path.GetRandomFileName() + ".txt");
            File.WriteAllText(f1, "x");
            var f2 = Path.Combine(Path.GetTempPath(), "q2_" + Path.GetRandomFileName() + ".txt");
            File.WriteAllText(f2, "y");
            try
            {
                p.QuoteToInput("执行计划 · 语句 1", null, f1);
                p.QuoteToInput("执行计划 · 语句 2", null, f2);
                Assert.AreEqual(2, p.TestAttachments.Count, "唯一文件名=每次引用各自成芯片（路径去重不打架）");
                StringAssert.StartsWith("引用 · ", p.TestAttachments[0].Display);
                StringAssert.Contains("执行计划 · 语句 1", p.TestAttachments[0].Display);
                Assert.AreEqual(f1, p.TestAttachments[0].FullPath);
            }
            finally { try { File.Delete(f1); } catch { } try { File.Delete(f2); } catch { } }
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void TextMode_EmptyText_Noop()
        {
            var p = new ChatInputPanel();
            p.QuoteToInput("t", "", null);
            Assert.IsTrue(p.TestHasPlaceholder, "空文本不动输入框（保持占位符态）");
        }

        // ── 附件芯片内容预览（2026-11-04「引用到会话」配套：发送前可展开确认）──

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void ChipClick_OpensPreview_ChainRecordsTitleAndBody()
        {
            var p = new ChatInputPanel();
            p.TestSuppressPreviewForm = true;   // STA 无消息循环——不弹真窗，只走记录/内容构造链
            var f = Path.Combine(Path.GetTempPath(), "pv_" + Path.GetRandomFileName().Replace(".", "") + ".txt");
            File.WriteAllText(f, "stmt 1 SELECT a FROM t");
            try
            {
                p.QuoteToInput("执行计划 · 语句 1", null, f);
                Assert.AreEqual("ok", p.TestChipPreview(0), "芯片主体点击→PreviewRequested→预览内容构造全链");
                StringAssert.Contains("执行计划 · 语句 1", p.GuiTestLastPreview);
                StringAssert.Contains("stmt 1 SELECT a FROM t", p.GuiTestLastPreview, "正文含文件内容");
                StringAssert.Contains(Path.GetFileName(f), p.GuiTestLastPreview, "正文含路径头");
            }
            finally { try { File.Delete(f); } catch { } }
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void BuildPreviewText_FileStates()
        {
            var f = Path.Combine(Path.GetTempPath(), "pv_" + Path.GetRandomFileName().Replace(".", "") + ".txt");
            File.WriteAllText(f, "hello");
            try
            {
                var text = ChatInputPanel.BuildPreviewText(ComposerAttachment.File(f, "引用 · 测试"));
                StringAssert.Contains("// " + f, text, "路径头");
                StringAssert.Contains("hello", text);
                StringAssert.Contains("共 5 字节", text, "小文件给大小标注（无截断）");

                var missing = ChatInputPanel.BuildPreviewText(ComposerAttachment.File(
                    Path.Combine(Path.GetTempPath(), "no_such_" + System.Guid.NewGuid() + ".txt"), "x"));
                StringAssert.Contains("文件不存在", missing);

                var big = Path.Combine(Path.GetTempPath(), "pv_" + Path.GetRandomFileName().Replace(".", "") + ".txt");
                File.WriteAllText(big, new string('x', 33 * 1024));
                try
                {
                    var trunc = ChatInputPanel.BuildPreviewText(ComposerAttachment.File(big, "big"));
                    StringAssert.Contains("预览截断", trunc, "超 32K 字符给截断标注");
                    StringAssert.Contains("发送时按附件注入上限", trunc, "给出注入出路说明");
                }
                finally { try { File.Delete(big); } catch { } }
            }
            finally { try { File.Delete(f); } catch { } }
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void BuildPreviewText_SkillAndImage_KindSpecific()
        {
            var skill = ChatInputPanel.BuildPreviewText(ComposerAttachment.Skill("my-skill"));
            StringAssert.Contains("技能附件: my-skill", skill);
            StringAssert.Contains("发送时", skill, "技能正文发送时才注入——预览给形态说明");

            var img = Path.Combine(Path.GetTempPath(), "img_" + Path.GetRandomFileName().Replace(".", "") + ".png");
            File.WriteAllBytes(img, new byte[] { 1, 2, 3, 4 });
            try
            {
                var ip = ChatInputPanel.BuildPreviewText(ComposerAttachment.Image(img, "截图.png"));
                StringAssert.Contains("图片附件", ip);
                StringAssert.Contains("4 字节", ip);
            }
            finally { try { File.Delete(img); } catch { } }
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void PreviewPopup_HoldsBodyText()
        {
            var popup = new AttachmentPreviewPopup("引用 · 执行计划", "// head\nbody", false,
                System.Drawing.Color.Black, System.Drawing.Color.White, System.Drawing.Color.Gray);
            Assert.AreEqual("// head\nbody", popup.TestBodyText, "预览窗正文原样承载（不弹窗断言）");
        }
    }
}

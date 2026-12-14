using System;
using System.Linq;
using System.Windows.Documents;
using NUnit.Framework;
using WinAgent.ChatWpf.UI;

namespace WinAgent.Tests
{
    /// <summary>
    /// markdown 管线宽度弹性化（2026-10-08，docs/plans/2026-10-08-elastic-markdown.md）：
    /// Build 不设 PageWidth（Auto，随宿主重排）；表格列宽经 RefitTables 增量重设
    /// （压缩/自然宽两档语义保持，结构不重建）。断言用不等式（字体环境差异会抖动
    /// 具体像素值，评审C）。
    /// </summary>
    [TestFixture]
    public class MarkdownElasticWidthTests
    {
        // 长单元格保证 300px 档必触发贪心压缩分支（minCol 30×2 + cellPadding 18×2）
        private static readonly string TableMd =
            "| 指标名称说明列 | 数值列 |\n|---|---|\n"
            + string.Join("\n", Enumerable.Range(0, 4).Select(i =>
                $"| 第{i}项指标的关键说明文字比较长会触发压缩分支 | {i * 111} |"));

        private static FlowDocument BuildDoc(double w) =>
            MarkdownFlowDocumentBuilder.Build(TableMd, w, _ => { }, null, false, new ChatAppearanceSettings());

        private static Table FirstTable(FlowDocument doc) => doc.Blocks.OfType<Table>().First();
        private static double ColSum(Table t) => t.Columns.Sum(c => c.Width.Value);

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void Build_HasNoPageWidth_AutoByHost()
        {
            Assert.IsTrue(double.IsNaN(BuildDoc(600).PageWidth),
                "PageWidth 应为 Auto(NaN)，文档宽度交给宿主 RichTextBox 原生重排");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void RefitTables_NarrowerWidth_CompressesAndKeepsStructure()
        {
            var doc = BuildDoc(800);
            var t = FirstTable(doc);
            double before = ColSum(t);
            int rows = t.RowGroups[0].Rows.Count;
            int cells = t.RowGroups[0].Rows.Sum(r => r.Cells.Count);

            MarkdownFlowDocumentBuilder.RefitTables(doc, 300);

            Assert.LessOrEqual(ColSum(t), 300.5, "压缩档：列宽总和 ≤ 新可用宽");
            Assert.Less(ColSum(t), before - 1, "列宽应实际收紧");
            Assert.AreEqual(rows, t.RowGroups[0].Rows.Count, "行不重建");
            Assert.AreEqual(cells, t.RowGroups[0].Rows.Sum(r => r.Cells.Count), "单元格不重建");
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void RefitTables_WiderThanContent_KeepsNaturalWidth_NotStretched()
        {
            var doc = BuildDoc(320);   // 构建即压缩档
            MarkdownFlowDocumentBuilder.RefitTables(doc, 900);
            double sum = ColSum(FirstTable(doc));
            Assert.Less(sum, 900, "窄表自然宽靠左：不拉伸到全宽（GitHub 语义保持）");
            Assert.Greater(sum, 0);
        }

        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void RefitTables_Guards_NoThrow()
        {
            Assert.DoesNotThrow(() => MarkdownFlowDocumentBuilder.RefitTables(null, 300));
            Assert.DoesNotThrow(() => MarkdownFlowDocumentBuilder.RefitTables(BuildDoc(600), 0));
        }
    }
}

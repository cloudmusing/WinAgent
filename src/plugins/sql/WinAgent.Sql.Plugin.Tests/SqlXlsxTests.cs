using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>XLSX 导出回归：手写最小 OOXML 包的合法性（部件/命名空间/内联字符串）、
    /// NULL 空单元格、公式样文本不当公式、XML 非法字符剔除、Excel 硬上限（行/列/格帽）
    /// 与物化帽截断的如实回报。</summary>
    [TestFixture]
    public class SqlXlsxTests
    {
        private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        private static SqlResultSet Set(List<string> cols, params string[][] rows)
        {
            var set = new SqlResultSet { Columns = cols };
            foreach (var r in rows) set.Rows.Add(r.ToList());
            set.TotalRows = set.Rows.Count;
            return set;
        }

        private static MemoryStream Build(SqlResultSet set, out SqlXlsxInfo info)
        {
            var ms = new MemoryStream();
            info = SqlXlsx.Write(set, ms);
            ms.Position = 0;
            return ms;
        }

        private static MemoryStream Build(SqlResultSet set, int maxRows, int maxCols, int maxCellChars, out SqlXlsxInfo info)
        {
            var ms = new MemoryStream();
            info = SqlXlsx.Write(set, ms, maxRows, maxCols, maxCellChars);
            ms.Position = 0;
            return ms;
        }

        private static XDocument Part(MemoryStream ms, string name)
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, true))
            using (var s = zip.GetEntry(name).Open())
                return XDocument.Load(s);
        }

        private static List<string> EntryNames(MemoryStream ms)
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, true))
                return zip.Entries.Select(e => e.FullName).OrderBy(n => n).ToList();
        }

        private static List<XElement> Rows(XDocument sheet)
        {
            return sheet.Root.Element(Ns + "sheetData").Elements(Ns + "row").ToList();
        }

        private static XElement Cell(XDocument sheet, string reference)
        {
            return Rows(sheet).SelectMany(r => r.Elements(Ns + "c"))
                .FirstOrDefault(c => (string)c.Attribute("r") == reference);
        }

        private static string CellText(XDocument sheet, string reference)
        {
            var c = Cell(sheet, reference);
            if (c == null) return null;
            var isEl = c.Element(Ns + "is");
            return isEl == null ? null : isEl.Element(Ns + "t").Value;
        }

        [Test]
        public void Parts_MinimalPackageComplete()
        {
            SqlXlsxInfo info;
            var ms = Build(Set(new List<string> { "a" }, new[] { "1" }), out info);
            var names = EntryNames(ms);
            CollectionAssert.AreEquivalent(new[]
            {
                "[Content_Types].xml",
                "_rels/.rels",
                "xl/workbook.xml",
                "xl/_rels/workbook.xml.rels",
                "xl/styles.xml",
                "xl/worksheets/sheet1.xml",
            }, names);
            Assert.AreEqual(1, info.DataRows);
            Assert.AreEqual(1, info.Columns);
            Assert.IsFalse(info.RowsTruncated);
            Assert.IsFalse(info.RowLimitHit);
            Assert.IsFalse(info.ColumnLimitHit);
        }

        [Test]
        public void Package_XmlParts_AllWellFormedWithExpectedRoots()
        {
            SqlXlsxInfo info;
            var ms = Build(Set(new List<string> { "a" }, new[] { "1" }), out info);
            var contentTypes = Part(ms, "[Content_Types].xml");
            XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
            Assert.IsTrue(contentTypes.Root.Elements(ct + "Override")
                .Any(o => (string)o.Attribute("PartName") == "/xl/worksheets/sheet1.xml"), "sheet 部件已登记");
            var workbook = Part(ms, "xl/workbook.xml");
            var sheet = workbook.Root.Element(Ns + "sheets").Element(Ns + "sheet");
            Assert.AreEqual("结果", (string)sheet.Attribute("name"));
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            Assert.AreEqual("rId1", (string)sheet.Attribute(rel + "id"), "r:id 落在 officeDocument 关系命名空间");
            var rels = Part(ms, "xl/_rels/workbook.xml.rels");
            XNamespace pkgRel = "http://schemas.openxmlformats.org/package/2006/relationships";
            var targets = rels.Root.Elements(pkgRel + "Relationship").Select(r => (string)r.Attribute("Target")).ToList();
            CollectionAssert.Contains(targets, "worksheets/sheet1.xml");
            CollectionAssert.Contains(targets, "styles.xml");
            Part(ms, "xl/styles.xml");
        }

        [Test]
        public void Styles_FontTreeWellNested_HeaderFontBold()
        {
            SqlXlsxInfo info;
            var ms = Build(Set(new List<string> { "a" }, new[] { "1" }), out info);
            var styles = Part(ms, "xl/styles.xml");
            var fonts = styles.Root.Element(Ns + "fonts");
            var fontList = fonts.Elements(Ns + "font").ToList();
            Assert.AreEqual(2, fontList.Count);
            Assert.AreEqual(0, fonts.Elements(Ns + "sz").Count(), "字体子元素必须在 <font> 内（曾漏闭合 <b>）");
            Assert.AreEqual(0, fontList[0].Elements(Ns + "b").Count());
            Assert.AreEqual(1, fontList[1].Elements(Ns + "b").Count(), "表头字体加粗");
            Assert.AreEqual("11", (string)fontList[1].Element(Ns + "sz").Attribute("val"));
            var cellXfs = styles.Root.Element(Ns + "cellXfs").Elements(Ns + "xf").ToList();
            Assert.AreEqual(2, cellXfs.Count);
            Assert.AreEqual("1", (string)cellXfs[1].Attribute("fontId"), "样式索引 1 指向加粗字体");
            Assert.AreEqual("2", (string)cellXfs[1].Attribute("fillId"));
        }

        [Test]
        public void HeaderRow_Styled_DataRows_PlainInlineStrings()
        {
            SqlXlsxInfo info;
            var ms = Build(Set(new List<string> { "id", "名称" }, new[] { "1", "甲" }), out info);
            var sheet = Part(ms, "xl/worksheets/sheet1.xml");
            var h = Cell(sheet, "A1");
            Assert.AreEqual("1", (string)h.Attribute("s"), "表头样式索引 1（加粗+灰底）");
            Assert.AreEqual("inlineStr", (string)h.Attribute("t"));
            Assert.AreEqual("id", CellText(sheet, "A1"));
            var d = Cell(sheet, "B2");
            Assert.IsNull(d.Attribute("s"), "数据单元无表头样式");
            Assert.AreEqual("inlineStr", (string)d.Attribute("t"));
            Assert.AreEqual("甲", CellText(sheet, "B2"));
            Assert.IsFalse(sheet.Descendants(Ns + "f").Any(), "任何单元格都不含公式元素");
        }

        [Test]
        public void NullCells_ExportedAsMissingCells()
        {
            SqlXlsxInfo info;
            var set = Set(new List<string> { "a", "b", "c" }, new[] { "1", "NULL", "" });
            var ms = Build(set, out info);
            var sheet = Part(ms, "xl/worksheets/sheet1.xml");
            Assert.AreEqual("1", CellText(sheet, "A2"));
            Assert.IsNull(Cell(sheet, "B2"), "NULL 哨兵不写单元格（与 CSV 同口径）");
            Assert.IsNull(Cell(sheet, "C2"), "空串不写单元格");
        }

        [Test]
        public void FormulaLikeText_StaysText_NoInjection()
        {
            SqlXlsxInfo info;
            var ms = Build(Set(new List<string> { "v" }, new[] { "=HYPERLINK(\"http://x\",\"y\")" }), out info);
            var sheet = Part(ms, "xl/worksheets/sheet1.xml");
            Assert.AreEqual("=HYPERLINK(\"http://x\",\"y\")", CellText(sheet, "A2"));
            Assert.AreEqual("inlineStr", (string)Cell(sheet, "A2").Attribute("t"));
            Assert.IsFalse(sheet.Descendants(Ns + "f").Any());
        }

        [Test]
        public void EscapesMarkup_AndStripsXmlInvalidChars()
        {
            Assert.AreEqual("a<b>&\"c\"", SqlXlsx.Sanitize("a<b>&\"c\""), "标记字符保留（序列化时转义）");
            Assert.AreEqual("ab\tc\rd\ne", SqlXlsx.Sanitize("a\u0001b\tc\rd\ne"), "非法控制字符剔除、空白保留");
            Assert.AreEqual("x", SqlXlsx.Sanitize("\uD800x"), "孤立高位代理剔除");
            Assert.AreEqual("y", SqlXlsx.Sanitize("y\uDC00"), "孤立低位代理剔除");
            Assert.AreEqual("😀", SqlXlsx.Sanitize("😀"), "成对代理保留");

            SqlXlsxInfo info;
            var ms = Build(Set(new List<string> { "v" }, new[] { "a<b>&\"c\"\u0002" }), out info);
            var sheet = Part(ms, "xl/worksheets/sheet1.xml");
            Assert.AreEqual("a<b>&\"c\"", CellText(sheet, "A2"));
        }

        [Test]
        public void CellText_ClampedAtExcelLimit()
        {
            bool clamped;
            Assert.AreEqual("abcde", SqlXlsx.PrepareCell("abcdefgh", 5, out clamped));
            Assert.IsTrue(clamped);
            Assert.AreEqual("a", SqlXlsx.PrepareCell("a😀", 2, out clamped), "截断点落在代理对中间时削掉半个");
            Assert.IsTrue(clamped);

            SqlXlsxInfo info;
            var ms = Build(Set(new List<string> { "v" }, new[] { "123456789" }), 1048576, 16384, 5, out info);
            Assert.AreEqual(1, info.CellsClamped);
            Assert.AreEqual("12345", CellText(Part(ms, "xl/worksheets/sheet1.xml"), "A2"));
        }

        [Test]
        public void ExcelRowAndColumnCaps_EnforcedAndReported()
        {
            var set = Set(new List<string> { "a", "b", "c", "d" }, new[] { "1", "2", "3", "4" },
                new[] { "5", "6", "7", "8" }, new[] { "9", "10", "11", "12" });
            SqlXlsxInfo info;
            var ms = Build(set, 3, 2, 32767, out info);   // 最多 3 行（含表头）、2 列
            Assert.AreEqual(2, info.DataRows);
            Assert.AreEqual(2, info.Columns);
            Assert.IsTrue(info.RowLimitHit);
            Assert.IsTrue(info.ColumnLimitHit);
            var sheet = Part(ms, "xl/worksheets/sheet1.xml");
            Assert.AreEqual(3, Rows(sheet).Count, "表头 + 2 行");
            Assert.AreEqual("A1:B3", (string)sheet.Root.Element(Ns + "dimension").Attribute("ref"));
            Assert.IsNull(Cell(sheet, "C2"), "第 3 列未写");
        }

        [Test]
        public void MaterializationTruncation_ReportedHonestly()
        {
            var set = Set(new List<string> { "a" }, new[] { "1" }, new[] { "2" });
            set.Truncated = true;
            set.TotalRows = 5000;
            SqlXlsxInfo info;
            var ms = Build(set, out info);
            Assert.IsTrue(info.RowsTruncated);
            Assert.AreEqual(2, info.DataRows);
            Assert.AreEqual(5000, info.TotalRows);
            Assert.IsFalse(info.RowLimitHit, "物化帽 ≠ Excel 行上限");
        }

        [Test]
        public void SheetMeta_FrozenHeader_AutoFilter_ColumnWidths()
        {
            SqlXlsxInfo info;
            var ms = Build(Set(new List<string> { "short", "中文列名" },
                new[] { "1", "一二三四五六七八九十" }), out info);
            var sheet = Part(ms, "xl/worksheets/sheet1.xml");
            var pane = sheet.Root.Element(Ns + "sheetViews").Element(Ns + "sheetView").Element(Ns + "pane");
            Assert.IsNotNull(pane);
            Assert.AreEqual("1", (string)pane.Attribute("ySplit"));
            Assert.AreEqual("frozen", (string)pane.Attribute("state"));
            Assert.AreEqual("A1:B2", (string)sheet.Root.Element(Ns + "autoFilter").Attribute("ref"));
            var cols = sheet.Root.Element(Ns + "cols").Elements(Ns + "col").ToList();
            Assert.AreEqual(2, cols.Count);
            int shortWidth = int.Parse((string)cols[0].Attribute("width"));
            int wideWidth = int.Parse((string)cols[1].Attribute("width"));
            Assert.Greater(wideWidth, shortWidth, "中文列宽按双宽估算");
            Assert.LessOrEqual(wideWidth, 60);
        }

        [Test]
        public void HeaderOnlySheet_NoFreeze_StillFilterable()
        {
            SqlXlsxInfo info;
            var ms = Build(Set(new List<string> { "a" }), out info);
            var sheet = Part(ms, "xl/worksheets/sheet1.xml");
            Assert.IsNull(sheet.Root.Element(Ns + "sheetViews").Element(Ns + "sheetView").Element(Ns + "pane"),
                "无数据行不冻结");
            Assert.AreEqual("A1:A1", (string)sheet.Root.Element(Ns + "autoFilter").Attribute("ref"));
            Assert.AreEqual("A1:A1", (string)sheet.Root.Element(Ns + "dimension").Attribute("ref"));
            Assert.AreEqual(0, info.DataRows);
        }

        [Test]
        public void EmptySet_WritesPackageWithoutRows()
        {
            SqlXlsxInfo info;
            var ms = Build(new SqlResultSet(), out info);
            var sheet = Part(ms, "xl/worksheets/sheet1.xml");
            Assert.AreEqual(0, Rows(sheet).Count);
            Assert.AreEqual("A1", (string)sheet.Root.Element(Ns + "dimension").Attribute("ref"));
            Assert.IsNull(sheet.Root.Element(Ns + "autoFilter"));
            Assert.AreEqual(0, info.Columns);
        }

        [Test]
        public void ColumnName_ExcelXfdSequence()
        {
            Assert.AreEqual("A", SqlXlsx.ColumnName(1));
            Assert.AreEqual("Z", SqlXlsx.ColumnName(26));
            Assert.AreEqual("AA", SqlXlsx.ColumnName(27));
            Assert.AreEqual("AZ", SqlXlsx.ColumnName(52));
            Assert.AreEqual("BA", SqlXlsx.ColumnName(53));
            Assert.AreEqual("ZZ", SqlXlsx.ColumnName(702));
            Assert.AreEqual("AAA", SqlXlsx.ColumnName(703));
            Assert.AreEqual("XFD", SqlXlsx.ColumnName(16384), "Excel 最大列");
        }
    }

    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlXlsxUiTests
    {
        [Test]
        public void ResultPage_HasXlsxButton_NextToCsv()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            var set = new SqlResultSet { Columns = new List<string> { "a" }, Rows = new List<List<string>> { new List<string> { "1" } } };
            v.Show(new SqlBatchResult { Ok = true, Sets = new List<SqlResultSet> { set } }, "SELECT 1");
            Assert.IsNotNull(FindByTooltip(v, "导出当前结果集为 Excel 工作簿"), "结果页 XLSX 导出按钮在场");
            Assert.IsNotNull(FindByTooltip(v, "导出当前结果集为 CSV"), "CSV 按钮仍在（并列）");
        }

        [Test]
        public void ExportButtons_RethemeOnDarkSwitch()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            var set = new SqlResultSet { Columns = new List<string> { "a" }, Rows = new List<List<string>> { new List<string> { "1" } } };
            v.Show(new SqlBatchResult { Ok = true, Sets = new List<SqlResultSet> { set } }, "SELECT 1");
            var btn = (System.Windows.Controls.Border)FindByTooltip(v, "导出当前结果集为 Excel 工作簿");
            Assert.AreSame(SqlTheme.CardBorder, btn.BorderBrush, "亮色构建时取亮色令牌");

            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            v.ApplyTheme(true);
            Assert.AreSame(SqlTheme.CardBorder, btn.BorderBrush, "暗色切换后导出钮边框须刷到暗色令牌（曾停在亮色）");
            Assert.AreSame(SqlTheme.TextSecondary, ((System.Windows.Controls.TextBlock)btn.Child).Foreground);
            SqlTheme.Apply(false, null, null, null);
        }

        private static System.Windows.DependencyObject FindByTooltip(System.Windows.DependencyObject o, string tip)
        {
            var fe = o as System.Windows.FrameworkElement;
            if (fe != null)
            {
                var t = fe.ToolTip as string;
                if (t != null && t.Contains(tip)) return fe;
            }
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(o);
            for (int i = 0; i < n; i++)
            {
                var r = FindByTooltip(System.Windows.Media.VisualTreeHelper.GetChild(o, i), tip);
                if (r != null) return r;
            }
            return null;
        }

        // ── 保存完毕提示浮层（2026-10-30 用户需求：CSV/XLSX 落盘后必须弹提示）──

        [Test]
        public void Toast_ShowSuccess_VisibleThemed()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            Assert.IsFalse(v.GuiTestToastVisible, "初始不显示");
            v.ShowToast("已保存 CSV：C:\\x\\a.csv（1 行）", false);
            Assert.IsTrue(v.GuiTestToastVisible);
            StringAssert.Contains("已保存 CSV", v.GuiTestToastText);
            Assert.AreSame(SqlTheme.TextPrimary, v.GuiTestToastBackground, "成功=反色胶囊底（正文色）");
            Assert.AreSame(SqlTheme.CardBg, v.GuiTestToastForeground, "成功=卡片色字");
            Assert.IsFalse(v.GuiTestToast.IsHitTestVisible, "浮层不吃命中");
        }

        [Test]
        public void Toast_ErrorUsesDangerRed()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            v.ShowToast("CSV 保存失败：拒绝访问", true);
            Assert.AreSame(SqlTheme.DangerRed, v.GuiTestToastBackground);
            Assert.AreSame(System.Windows.Media.Brushes.White, v.GuiTestToastForeground);
        }

        [Test]
        public void Toast_RethemeWhileVisible()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            v.ShowToast("已保存 Excel：a.xlsx（1 行 × 2 列）", false);
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            v.ApplyTheme(true);
            Assert.AreSame(SqlTheme.TextPrimary, v.GuiTestToastBackground, "暗色下浮层底须换新主题令牌");
            Assert.AreSame(SqlTheme.CardBg, v.GuiTestToastForeground);
            SqlTheme.Apply(false, null, null, null);
        }

        [Test]
        public void Toast_AutoFadesOut()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            int old = SqlResultView.ToastHoldMs;
            SqlResultView.ToastHoldMs = 40;
            try
            {
                v.ShowToast("已保存 CSV：a.csv（1 行）", false);
                Assert.IsTrue(v.GuiTestToastVisible);
                Assert.IsTrue(PumpUntil(() => !v.GuiTestToastVisible, TimeSpan.FromSeconds(4)),
                    "ToastHoldMs 过后自动淡出收起");
            }
            finally
            {
                SqlResultView.ToastHoldMs = old;
            }
        }

        [Test]
        public void Toast_ReShowDuringFade_NotHiddenByOldAnimation()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            int old = SqlResultView.ToastHoldMs;
            try
            {
                SqlResultView.ToastHoldMs = 30;
                v.ShowToast("第一次", false);
                Assert.IsTrue(PumpUntil(() => v.GuiTestToast.Opacity < 1, TimeSpan.FromSeconds(4)),
                    "旧提示已进入淡出");
                SqlResultView.ToastHoldMs = 2600;
                v.ShowToast("第二次", false);
                Assert.AreEqual("第二次", v.GuiTestToastText);
                Assert.AreEqual(1.0, v.GuiTestToast.Opacity, 0.001, "重弹须立回不透明");
                PumpUntil(() => false, TimeSpan.FromMilliseconds(450));   // 跨过旧淡出余程（220ms）
                Assert.IsTrue(v.GuiTestToastVisible, "淡出途中重弹的新提示不得被旧动画藏掉");
            }
            finally
            {
                SqlResultView.ToastHoldMs = old;
            }
        }

        [Test]
        public void ShortPath_HeadEllipsis_KeepsFileName()
        {
            Assert.AreEqual("short.csv", SqlResultView.ShortPath("short.csv", 20));
            var p = @"C:\very\long\directory\nested\deeper\result_20261030_120000.xlsx";
            var s = SqlResultView.ShortPath(p, 30);
            Assert.AreEqual(30, s.Length);
            StringAssert.StartsWith("…", s);
            StringAssert.EndsWith("result_20261030_120000.xlsx", s);
        }

        private static void PumpOnce()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        private static bool PumpUntil(Func<bool> cond, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!cond())
            {
                if (DateTime.UtcNow > deadline) return false;
                PumpOnce();
                System.Threading.Thread.Sleep(15);
            }
            return true;
        }
    }
}

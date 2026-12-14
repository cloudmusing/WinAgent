using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>Tab / Shift+Tab 缩进（2026-11-08 用户裁定「\t 的距离长度在编辑器里=4 个空格
    /// 那么长，而不是替换」）：纯文本变换回归——Tab 插 1 个真制表符、跨行逐行缩进/反缩进、
    /// 空行不碰、选区映射、CRLF 保留；Shift+Tab 兼容删 4 空格或 1 tab。</summary>
    [TestFixture]
    public class SqlTabIndentTests
    {
        private static string Apply(string text, SqlTabIndent.Result r)
        {
            return SqlTabIndent.Apply(text, r.Edits);
        }

        [Test]
        public void Indent_NoSelection_InsertsOneRealTab()
        {
            var r = SqlTabIndent.Indent("SELECT 1", 0, 0);
            Assert.AreEqual("\tSELECT 1", Apply("SELECT 1", r), "Tab 插制表符（视觉宽由覆盖层画成 4 空格）");
            Assert.AreEqual(1, r.SelStart, "光标越过 1 个 \\t 字符");
            Assert.AreEqual(0, r.SelLength);
            Assert.IsTrue(Apply("SELECT 1", r).Contains("\t"), "文档里保留 \\t，不替换成空格");
        }

        [Test]
        public void Indent_SelectionWithinOneLine_ReplacesWithTab()
        {
            var r = SqlTabIndent.Indent("SELECT abc FROM t", 7, 3);
            Assert.AreEqual("SELECT \t FROM t", Apply("SELECT abc FROM t", r));
            Assert.AreEqual(8, r.SelStart, "Tab 后光标落在新缩进之后（+1 字符）");
            Assert.AreEqual(0, r.SelLength);
        }

        [Test]
        public void Indent_MultiLine_IndentsEachLine_AndSkipsBlankLine()
        {
            const string text = "SELECT a,\r\nb\r\n\r\nFROM t";
            var r = SqlTabIndent.Indent(text, 0, text.Length);
            Assert.AreEqual("\tSELECT a,\r\n\tb\r\n\r\n\tFROM t", Apply(text, r), "空行不插尾随空白");
            Assert.AreEqual(0, r.SelStart, "选区起点在行首时包含新缩进");
            Assert.AreEqual(text.Length + 3, r.SelLength, "三行各 +1 字符，选区终点同步后移");
        }

        [Test]
        public void Outdent_MultiLine_RemovesFourSpacesOrOneTab()
        {
            const string text = "    SELECT a,\r\n        b\r\n\tc";
            var r = SqlTabIndent.Outdent(text, 0, text.Length);
            Assert.AreEqual("SELECT a,\r\n    b\r\nc", Apply(text, r));
            Assert.AreEqual(0, r.SelStart);
            Assert.AreEqual(text.Length - 9, r.SelLength);
        }

        [Test]
        public void Outdent_CaretLine_RemovesUpToFourSpaces()
        {
            var r = SqlTabIndent.Outdent("  SELECT 1", 5, 0);
            Assert.AreEqual("SELECT 1", Apply("  SELECT 1", r));
            Assert.AreEqual(3, r.SelStart, "光标跟着缩进删除左移");
        }

        [Test]
        public void Outdent_NoIndent_ReturnsNull()
        {
            Assert.IsNull(SqlTabIndent.Outdent("SELECT 1", 0, 0), "行首无缩进=不产生编辑");
            Assert.IsNull(SqlTabIndent.Outdent("", 0, 0));
        }

        [Test]
        public void Indent_BlankOnlySelection_ReturnsNull()
        {
            Assert.IsNull(SqlTabIndent.Indent("  \r\n\t\r\n", 0, 6), "全空行不缩进");
        }

        [Test]
        public void RoundTrip_IndentThenOutdent_RestoresIndentation()
        {
            const string text = "  SELECT a,\r\n\tb,\r\n        c";
            var ind = SqlTabIndent.Indent(text, 0, text.Length);
            string indented = Apply(text, ind);
            var outd = SqlTabIndent.Outdent(indented, ind.SelStart, ind.SelLength);
            Assert.AreEqual(text, Apply(indented, outd));
        }
    }
}

using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>Ctrl+/ 行注释切换（2026-10-31 用户需求）：纯文本变换回归——光标行/选区整行、
    /// 全部已注释=反注释、空行不碰、选区与光标还原、CRLF 保留。</summary>
    [TestFixture]
    public class SqlLineCommentTests
    {
        private static string Apply(string text, SqlLineComments.Result r)
        {
            return SqlLineComments.Apply(text, r.Edits);
        }

        [Test]
        public void Toggle_CaretLine_InsertsAfterIndent_AndMovesCaret()
        {
            var r = SqlLineComments.Toggle("    SELECT 1;\r\nSELECT 2;", 10, 0);
            Assert.AreEqual("    --SELECT 1;\r\nSELECT 2;", Apply("    SELECT 1;\r\nSELECT 2;", r), "只在光标行、缩进之后插 --");
            Assert.AreEqual(12, r.SelStart);
            Assert.AreEqual(0, r.SelLength);
        }

        [Test]
        public void Toggle_Twice_RestoresTextAndCaret()
        {
            var once = SqlLineComments.Toggle("\tSELECT 1;", 5, 0);
            string onceText = Apply("\tSELECT 1;", once);
            Assert.AreEqual("\t--SELECT 1;", onceText);
            Assert.AreEqual(7, once.SelStart);

            var twice = SqlLineComments.Toggle(onceText, once.SelStart, once.SelLength);
            Assert.AreEqual("\tSELECT 1;", Apply(onceText, twice));
            Assert.AreEqual(5, twice.SelStart, "反注释还原光标");
        }

        [Test]
        public void Toggle_Selection_CommentsEveryNonEmptyLine_LeavesBlankLines()
        {
            var r = SqlLineComments.Toggle("SELECT 1;\r\n\r\n  SELECT 2;", 0, 27);
            Assert.AreEqual("--SELECT 1;\r\n\r\n  --SELECT 2;", Apply("SELECT 1;\r\n\r\n  SELECT 2;", r));
        }

        [Test]
        public void Toggle_SelectionPreserved_AcrossEditedLines()
        {
            var r = SqlLineComments.Toggle("SELECT 1;\r\nSELECT 2;", 3, 17);
            Assert.AreEqual("--SELECT 1;\r\n--SELECT 2;", Apply("SELECT 1;\r\nSELECT 2;", r));
            Assert.AreEqual(5, r.SelStart, "选区起点随插入右移");
            Assert.AreEqual(19, r.SelLength, "选区终点同样右移，长度不变");
        }

        [Test]
        public void Toggle_AllCommented_Uncomments_AndEatsOneSpace()
        {
            var r = SqlLineComments.Toggle("-- SELECT 1;\r\n--SELECT 2;", 0, 25);
            Assert.AreEqual("SELECT 1;\r\nSELECT 2;", Apply("-- SELECT 1;\r\n--SELECT 2;", r), "-- 后一个空格一并去掉");
        }

        [Test]
        public void Toggle_MixedCommented_CommentsAll()
        {
            var r = SqlLineComments.Toggle("--SELECT 1;\r\nSELECT 2;", 0, 23);
            Assert.AreEqual("----SELECT 1;\r\n--SELECT 2;", Apply("--SELECT 1;\r\nSELECT 2;", r), "混排=全当未注释，逐行补 --");
        }

        [Test]
        public void Toggle_SelectionEndingAtLineStart_DoesNotTouchNextLine()
        {
            var r = SqlLineComments.Toggle("SELECT 1;\r\nSELECT 2;", 0, 11);
            Assert.AreEqual("--SELECT 1;\r\nSELECT 2;", Apply("SELECT 1;\r\nSELECT 2;", r), "终点恰在行首=该行不在选区");
        }

        [Test]
        public void Toggle_AllBlank_ReturnsNull()
        {
            Assert.IsNull(SqlLineComments.Toggle("  \r\n\t\r\n", 0, 0), "全空行无可注释内容");
            Assert.IsNull(SqlLineComments.Toggle("", 0, 0));
            Assert.IsNull(SqlLineComments.Toggle("   ", 1, 0));
        }

        [Test]
        public void Toggle_LfOnlyText_KeepsLineBreaks()
        {
            var r = SqlLineComments.Toggle("SELECT 1;\nSELECT 2;", 0, 19);
            Assert.AreEqual("--SELECT 1;\n--SELECT 2;", Apply("SELECT 1;\nSELECT 2;", r));
        }
    }
}

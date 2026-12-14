using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 语法高亮分词器 + 增量文档（C2，审核 R3-P1/P2 用例组）：spans 覆盖整行性质、
    /// 跨行延续（串/括号名/双引号名/嵌套块注释带深度）、转义不切、N 行尾不前瞻、
    /// 删 */ 脏区延伸、未变更前缀行缓存沿用；2026-11-04 起 SSMS 复刻分层（系统函数品红/
    /// 系统对象绿/系统存储过程栗/逻辑词灰/类型归正文色）。
    /// </summary>
    [TestFixture]
    public class TSqlColorizerTests
    {
        private static System.Collections.Generic.List<ColorSpan> Tok(string line, LineState stateIn, out LineState stateOut)
        {
            var st = stateIn;
            var spans = TSqlColorizer.TokenizeLine(line, ref st);
            stateOut = st;
            return spans;
        }

        private static string Kinds(System.Collections.Generic.List<ColorSpan> spans)
        {
            return string.Join("|", spans.Select(s => s.Kind.ToString()));
        }

        // ── 覆盖性质：长度和=行长度（吞字符零容忍）──

        [TestCase("SELECT * FROM dbo.Orders", TestName = "普通行")]
        [TestCase("", TestName = "空行")]
        [TestCase("/* a /* b", TestName = "未闭合嵌套注释行")]
        [TestCase("'it''s", TestName = "未闭合转义串行")]
        [TestCase("[Order]]Detail", TestName = "未闭合括号名行")]
        [TestCase("-- 注释 中文 CJK，；", TestName = "行注释含全角")]
        [TestCase("N'abc' + 1.5e-3", TestName = "N串与科学计数")]
        [TestCase("SELECT COUNT(*) FROM sys.dm_exec_query_stats WHERE x NOT LIKE N's'", TestName = "SSMS 分层混合行")]
        public void Spans_CoverWholeLine(string line)
        {
            var spans = Tok(line, LineState.None, out _);
            Assert.AreEqual(line.Length, spans.Sum(s => s.Length), "span 串接必须等于原文（吞字符零容忍）");
            int pos = 0;
            foreach (var s in spans) { Assert.AreEqual(pos, s.Start, "span 连续无重叠"); pos += s.Length; }
        }

        // ── 着色种类 ──

        [Test]
        public void KeywordCommentStringNumber()
        {
            var spans = Tok("SELECT x -- note", LineState.None, out var st);
            Assert.AreEqual(SqlTokenKind.Keyword, spans[0].Kind);
            StringAssert.StartsWith("Comment", spans.Select(s => s.Kind).Last().ToString());
            Assert.AreEqual(LineKind.None, st.Kind);
            var s2 = Tok("'abc'", LineState.None, out _);
            Assert.AreEqual(SqlTokenKind.String, s2[0].Kind);
            var s3 = Tok("ORDER BY 1.5", LineState.None, out _);
            Assert.IsTrue(s3.Any(s => s.Kind == SqlTokenKind.Number && s.Length == 3), "数字 1.5 一整块");
        }

        // ── SSMS 复刻分层（2026-11-04；色值口径见 SqlThemeTests 色板测试）──

        [Test]
        public void SystemFunctions_And_AtAtVariables_AreSysFunc()
        {
            var line = "SELECT COUNT(*), GETDATE(), @@ROWCOUNT, @local";
            var spans = Tok(line, LineState.None, out _);
            Assert.AreEqual(SqlTokenKind.SysFunc, spans.First(s => Tok2(s, line) == "COUNT").Kind, "COUNT=系统函数");
            Assert.AreEqual(SqlTokenKind.SysFunc, spans.First(s => Tok2(s, line) == "GETDATE").Kind, "GETDATE=系统函数");
            Assert.AreEqual(SqlTokenKind.SysFunc, spans.First(s => Tok2(s, line) == "@@ROWCOUNT").Kind, "@@系统变量=系统函数");
            Assert.AreEqual(SqlTokenKind.Ident, spans.First(s => Tok2(s, line) == "@local").Kind, "@局部变量=默认色");
        }

        [Test]
        public void LogicalOperatorWords_AreOpKind()
        {
            var line = "a AND b OR NOT c BETWEEN 1 AND 2 EXISTS ANY SOME ALL";
            var spans = Tok(line, LineState.None, out _);
            foreach (var w in new[] { "AND", "OR", "NOT", "BETWEEN", "EXISTS", "ANY", "SOME", "ALL" })
                Assert.AreEqual(SqlTokenKind.Op, spans.First(s => Tok2(s, line) == w).Kind,
                    w + " 走运算符灰（SSMS SQL Operator 显示项，非关键字蓝）");
        }

        [Test]
        public void PredicateKeywords_StayKeyword()
        {
            var line = "a IN (1) AND b LIKE 'x' AND c IS NULL AND CASE WHEN d THEN 1 ELSE 2 END";
            var spans = Tok(line, LineState.None, out _);
            foreach (var w in new[] { "IN", "LIKE", "IS", "NULL", "CASE", "WHEN", "THEN", "ELSE", "END" })
                Assert.AreEqual(SqlTokenKind.Keyword, spans.First(s => Tok2(s, line) == w).Kind, w + " 仍是关键字蓝");
        }

        [Test]
        public void SystemSchemaChain_IsSysObject()
        {
            var line = "FROM sys.databases, INFORMATION_SCHEMA.TABLES, dbo.Orders";
            var spans = Tok(line, LineState.None, out _);
            Assert.AreEqual(SqlTokenKind.SysObject, spans.First(s => Tok2(s, line) == "sys").Kind, "sys 架构词绿");
            Assert.AreEqual(SqlTokenKind.SysObject, spans.First(s => Tok2(s, line) == "databases").Kind, "sys. 后对象段绿");
            Assert.AreEqual(SqlTokenKind.SysObject, spans.First(s => Tok2(s, line) == "INFORMATION_SCHEMA").Kind, "INFORMATION_SCHEMA 架构词绿");
            Assert.AreEqual(SqlTokenKind.SysObject, spans.First(s => Tok2(s, line) == "TABLES").Kind, "INFORMATION_SCHEMA. 后对象段绿");
            Assert.AreEqual(SqlTokenKind.Ident, spans.First(s => Tok2(s, line) == "dbo").Kind, "普通架构不绿");
            Assert.AreEqual(SqlTokenKind.Ident, spans.First(s => Tok2(s, line) == "Orders").Kind, "普通表不绿");
        }

        [Test]
        public void SysProcPrefix_IsSysProc()
        {
            var line = "EXEC sp_executesql @s, N'x', xp_readerrorlog";
            var spans = Tok(line, LineState.None, out _);
            Assert.AreEqual(SqlTokenKind.Keyword, spans.First(s => Tok2(s, line) == "EXEC").Kind, "EXEC 仍是关键字");
            Assert.AreEqual(SqlTokenKind.SysProc, spans.First(s => Tok2(s, line) == "sp_executesql").Kind, "sp_ 前缀=系统存储过程");
            Assert.AreEqual(SqlTokenKind.SysProc, spans.First(s => Tok2(s, line) == "xp_readerrorlog").Kind, "xp_ 前缀=系统存储过程");
        }

        [Test]
        public void Types_AreTypeKind_StatementKeywords_StayBlue()
        {
            var line = "CREATE TABLE t (id INT, note NVARCHAR(50), ts DATETIME2)";
            var spans = Tok(line, LineState.None, out _);
            Assert.AreEqual(SqlTokenKind.Keyword, spans.First(s => Tok2(s, line) == "CREATE").Kind, "语句关键字蓝");
            Assert.AreEqual(SqlTokenKind.Keyword, spans.First(s => Tok2(s, line) == "TABLE").Kind, "TABLE 身兼语句关键字保持蓝（不进 Types 表）");
            Assert.AreEqual(SqlTokenKind.Type, spans.First(s => Tok2(s, line) == "INT").Kind, "INT=类型（正文色）");
            Assert.AreEqual(SqlTokenKind.Type, spans.First(s => Tok2(s, line) == "NVARCHAR").Kind, "NVARCHAR=类型");
            Assert.AreEqual(SqlTokenKind.Type, spans.First(s => Tok2(s, line) == "DATETIME2").Kind, "DATETIME2=类型");
        }

        [Test]
        public void DualRoleWords_ParenGate()
        {
            var line = "SELECT LEFT(name,2), MAX(x), YEAR(d) FROM a LEFT JOIN b ON 1=1";
            var spans = Tok(line, LineState.None, out _);
            Assert.AreEqual(SqlTokenKind.SysFunc, spans.First(s => Tok2(s, line) == "LEFT").Kind, "LEFT( 是函数（品红）");
            Assert.AreEqual(SqlTokenKind.Keyword, spans.Last(s => Tok2(s, line) == "LEFT").Kind, "LEFT JOIN 的 LEFT 是关键字（蓝）");
            Assert.AreEqual(SqlTokenKind.SysFunc, spans.First(s => Tok2(s, line) == "MAX").Kind, "MAX( 是函数");
            Assert.AreEqual(SqlTokenKind.SysFunc, spans.First(s => Tok2(s, line) == "YEAR").Kind, "YEAR( 是函数");
        }

        // ── 跨行延续 ──

        [Test]
        public void MultiLineString_Continues()
        {
            var st = LineState.None;
            TSqlColorizer.TokenizeLine("SELECT 'abc", ref st);
            Assert.AreEqual(LineKind.String, st.Kind);
            TSqlColorizer.TokenizeLine("def' 1", ref st);
            Assert.AreEqual(LineKind.None, st.Kind, "跨行串闭合");
        }

        [Test]
        public void DoubleQuoteEscape_DoesNotSplit()
        {
            var st = LineState.None;
            var spans = TSqlColorizer.TokenizeLine("\"ab\"\"cd", ref st);
            Assert.AreEqual(LineKind.DQuoteId, st.Kind, "双引号名未闭合延续");
            Assert.AreEqual(1, spans.Count, "\"\" 转义不切块");
        }

        [Test]
        public void UnclosedBracket_Continues()
        {
            var st = LineState.None;
            TSqlColorizer.TokenizeLine("SELECT [Order", ref st);
            Assert.AreEqual(LineKind.BracketId, st.Kind, "未闭合括号名跨行延续（打字常态）");
        }

        [Test]
        public void NestedBlockComment_DepthCarriedAcrossLines()
        {
            var st = LineState.None;
            TSqlColorizer.TokenizeLine("/* a /* b", ref st);
            Assert.AreEqual(LineKind.BlockComment, st.Kind);
            Assert.AreEqual(2, st.CommentDepth, "两开未闭=深度2");
            TSqlColorizer.TokenizeLine("c */ still comment", ref st);
            Assert.AreEqual(LineKind.BlockComment, st.Kind, "深度2只闭一层仍是注释");
            Assert.AreEqual(1, st.CommentDepth);
            var spans = TSqlColorizer.TokenizeLine("d */ normal", ref st);
            Assert.AreEqual(LineKind.None, st.Kind, "第二层闭合归零");
            Assert.AreEqual(SqlTokenKind.Comment, spans[0].Kind, "闭合段是注释");
            Assert.AreEqual("normal", string.Join("", spans.Skip(1).Select(x => "d */ normal".Substring(x.Start, x.Length))).Trim(), "闭合后内容正常着色");
        }

        // ── 延续态跨空行（2026-11-05 用户实录：块注释里的空行把注释腰斩，
        //    「说明」起整段掉回代码色——空行曾无条件清 LineState）──

        [Test]
        public void BlankLine_InsideBlockComment_KeepsState()
        {
            var st = LineState.None;
            TSqlColorizer.TokenizeLine("/* =====================================================================", ref st);
            Assert.AreEqual(LineKind.BlockComment, st.Kind);
            TSqlColorizer.TokenizeLine("   工单在制数据 · 定时快照落库：每 1 小时一次，23:00–次日 07:30 不执行", ref st);
            TSqlColorizer.TokenizeLine("         定时自动落库用【步骤3A】(Agent 作业，推荐) 或【步骤3B】(会话循环)。", ref st);
            Assert.AreEqual(LineKind.BlockComment, st.Kind, "注释中段延续");
            var blankSpans = TSqlColorizer.TokenizeLine("", ref st);
            Assert.AreEqual(0, blankSpans.Count, "空行 spans 为空");
            Assert.AreEqual(LineKind.BlockComment, st.Kind, "空行不清注释态（旧版在此腰斩）");
            var last = TSqlColorizer.TokenizeLine("   说明：GETDATE() 是常量；   ===================================================================== */ SELECT 1", ref st);
            Assert.AreEqual(LineKind.None, st.Kind, "注释闭合归零");
            Assert.AreEqual(SqlTokenKind.Comment, last[0].Kind, "末行前段仍是注释色");
            var sel = last.First(s => s.Kind == SqlTokenKind.Keyword);
            Assert.AreEqual("SELECT", "   说明：GETDATE() 是常量；   ===================================================================== */ SELECT 1".Substring(sel.Start, sel.Length), "闭合后的 SELECT 恢复关键字色");
        }

        [Test]
        public void BlankLine_InsideString_KeepsState()
        {
            var st = LineState.None;
            TSqlColorizer.TokenizeLine("SELECT 'abc", ref st);
            TSqlColorizer.TokenizeLine("", ref st);
            Assert.AreEqual(LineKind.String, st.Kind, "空行不清串延续");
            var spans = TSqlColorizer.TokenizeLine("def'", ref st);
            Assert.AreEqual(LineKind.None, st.Kind);
            Assert.AreEqual(SqlTokenKind.String, spans[0].Kind, "跨空行后闭合段仍是串色");
        }

        [Test]
        public void Document_BlankLineInsideComment_TailStaysComment()
        {
            var doc = new ColorizerDocument();
            doc.SetText("/* 头\n\n中间段\n说明：GETDATE()\n尾部 */\nSELECT 1");
            Assert.AreEqual(SqlTokenKind.Comment, doc.GetSpans(2)[0].Kind, "空行后注释段仍绿");
            Assert.AreEqual(SqlTokenKind.Comment, doc.GetSpans(3)[0].Kind, "说明行仍绿");
            Assert.AreEqual(SqlTokenKind.Comment, doc.GetSpans(4)[0].Kind, "闭合行前段仍绿");
            Assert.AreEqual(SqlTokenKind.Keyword, doc.GetSpans(5)[0].Kind, "注释后代码恢复着色");
        }

        [Test]
        public void NAtLineEnd_DoesNotLookaheadNextLine()
        {
            var st = LineState.None;
            TSqlColorizer.TokenizeLine("SELECT 1 AS VersioN", ref st);
            Assert.AreEqual(LineKind.None, st.Kind, "行尾 N 不跨行拼 N'（不前瞻）");
        }

        [Test]
        public void NPrefixString_WordBoundary()
        {
            var spans = Tok("N'abc' + VERSION'x'", LineState.None, out _);
            Assert.AreEqual(SqlTokenKind.String, spans[0].Kind, "N' 前缀串");
            var line = "N'abc' + VERSION'x'";
            var last = spans.Last(s => s.Kind == SqlTokenKind.String);
            Assert.AreEqual("'x'", line.Substring(last.Start, last.Length), "VERSION 内的 N 不是前缀（词边界）");
        }

        private static string Tok2(ColorSpan span, string line)
        {
            return line.Substring(span.Start, span.Length);
        }

        // ── 增量文档 ──

        [Test]
        public void Document_SetTextAndSpans()
        {
            var doc = new ColorizerDocument();
            doc.SetText("SELECT 1\n-- x\nFROM t");
            Assert.AreEqual(3, doc.LineCount);
            Assert.AreEqual(SqlTokenKind.Keyword, doc.GetSpans(0)[0].Kind);
            Assert.AreEqual(SqlTokenKind.Comment, doc.GetSpans(1)[0].Kind);
            Assert.AreEqual(SqlTokenKind.Keyword, doc.GetSpans(2)[0].Kind);
            int v0 = doc.Version;
            doc.ApplyText("SELECT 1\n-- x\nFROM t");
            Assert.AreEqual(v0, doc.Version, "无变化不推版本");
        }

        [Test]
        public void Document_EditMiddleLine_KeepsOthers()
        {
            var doc = new ColorizerDocument();
            doc.SetText("SELECT a\nFROM b\nWHERE c\nORDER BY d");
            doc.ApplyText("SELECT a2\nFROM b\nWHERE c\nORDER BY d");
            Assert.AreEqual("SELECT a2", doc.GetLine(0));
            Assert.AreEqual(SqlTokenKind.Ident, doc.GetSpans(0).First(s => s.Length == 2).Kind, "a2 标识符");
            Assert.AreEqual("ORDER BY d", doc.GetLine(3));
        }

        [Test]
        public void Document_DeleteCommentClose_ExtendsDirtyRange()
        {
            var doc = new ColorizerDocument();
            doc.SetText("SELECT 1\n/* c */\nSELECT 2");
            Assert.AreEqual(SqlTokenKind.Keyword, doc.GetSpans(2)[0].Kind, "第三行本该正常着色");
            doc.ApplyText("SELECT 1\n/* c\nSELECT 2");   // 删掉 */
            var spans2 = doc.GetSpans(1);
            Assert.AreEqual(SqlTokenKind.Comment, spans2[0].Kind);
            Assert.AreEqual(SqlTokenKind.Comment, doc.GetSpans(2)[0].Kind, "删 */ 后脏区延伸：第三行变注释（审核 R3#11）");
        }

        [Test]
        public void Document_OpenComment_MakesTailComment()
        {
            var doc = new ColorizerDocument();
            doc.SetText("/* open\nSELECT 1");
            Assert.AreEqual(SqlTokenKind.Comment, doc.GetSpans(1)[0].Kind, "未闭合注释吞后续行");
        }
    }
}

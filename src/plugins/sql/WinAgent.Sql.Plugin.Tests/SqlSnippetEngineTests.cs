using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 代码片段引擎（F5，2026-11-07）：7 内置模板、CRLF 归一、${n:默认} 停靠位、$0 最终光标、
    /// 重复编号（CTE 名）只生成首个停靠位、候选精确前缀与 MatchKey。
    /// </summary>
    [TestFixture]
    public class SqlSnippetEngineTests
    {
        [Test]
        public void All_SevenBuiltins()
        {
            CollectionAssert.AreEquivalent(
                new[] { "ssf", "sel", "ins", "upd", "del", "join", "cte" },
                SqlSnippetEngine.All.Select(d => d.Id).ToArray());
            foreach (var d in SqlSnippetEngine.All)
            {
                Assert.AreEqual(d.Id, d.Prefix);
                Assert.IsNotEmpty(d.Title);
                Assert.IsNotEmpty(d.Body);
            }
        }

        [Test]
        public void Instantiate_CrlfNormalized_StopsMatchText()
        {
            var d = SqlSnippetEngine.Find("ssf");
            var inst = SqlSnippetEngine.Instantiate(d, "\r\n");
            CollectionAssert.DoesNotContain(inst.Text, "\n".Where(c => true).ToArray());
            StringAssert.Contains("\r\n", inst.Text);
            Assert.AreEqual(2, inst.Stops.Count);
            Assert.AreEqual("dbo.Table", inst.Stops[0].Default);
            Assert.AreEqual("1 = 1", inst.Stops[1].Default);
            foreach (var st in inst.Stops)
                Assert.AreEqual(st.Default, inst.Text.Substring(st.Start, st.Length), "停靠位偏移指向默认文本");
            Assert.AreEqual(inst.Text.Length, inst.FinalCaret, "$0 在模板末尾");
        }

        [Test]
        public void Instantiate_LfStaysLf()
        {
            var inst = SqlSnippetEngine.Instantiate(SqlSnippetEngine.Find("upd"), "\n");
            StringAssert.DoesNotContain("\r", inst.Text);
            StringAssert.Contains("\n", inst.Text);
        }

        [Test]
        public void Instantiate_StopsInTextualOrder()
        {
            var inst = SqlSnippetEngine.Instantiate(SqlSnippetEngine.Find("join"), "\n");
            Assert.AreEqual(5, inst.Stops.Count);
            for (int i = 1; i < inst.Stops.Count; i++)
                Assert.LessOrEqual(inst.Stops[i - 1].Start, inst.Stops[i].Start);
        }

        [Test]
        public void Cte_RepeatedNumber_OneStopOnly()
        {
            var inst = SqlSnippetEngine.Instantiate(SqlSnippetEngine.Find("cte"), "\n");
            Assert.AreEqual(3, inst.Stops.Count, "CTE 名重复出现只生成首个停靠位");
            Assert.AreEqual("cte", inst.Stops[0].Default);
            Assert.AreEqual(2, Occurrences(inst.Text, "cte"), "两处都输出默认文本");
        }

        private static int Occurrences(string text, string word)
        {
            int n = 0, i = 0;
            while ((i = text.IndexOf(word, i, StringComparison.Ordinal)) >= 0) { n++; i += word.Length; }
            return n;
        }

        [Test]
        public void Parse_NoPlaceholders_FinalCaretAtEnd()
        {
            var inst = SqlSnippetEngine.Parse("SELECT 1");
            Assert.AreEqual(0, inst.Stops.Count);
            Assert.AreEqual(8, inst.FinalCaret);
            Assert.AreEqual("SELECT 1", inst.Text);
        }

        [Test]
        public void Relocate_LfExpected_CrlfActual_ShiftsStops()
        {
            var inst = SqlSnippetEngine.Instantiate(SqlSnippetEngine.Find("ssf"), "\n");
            string actual = inst.Text.Replace("\n", "\r\n");   // WPF TextBox 落盘归一
            int finalCaret;
            Assert.IsTrue(SqlSnippetEngine.TryRelocateStops(inst.Text, actual, inst.Stops, inst.FinalCaret, out finalCaret));
            Assert.AreEqual(2, inst.Stops.Count);
            foreach (var st in inst.Stops)
                Assert.AreEqual(st.Default, actual.Substring(st.Start, st.Length), "重定位后仍指向默认文本");
            Assert.AreEqual(actual.Length, finalCaret, "$0 仍落在文本末尾");
            Assert.Less(inst.Stops[1].Start, actual.Length);
        }

        [Test]
        public void Relocate_ContentMismatch_Fails()
        {
            var inst = SqlSnippetEngine.Instantiate(SqlSnippetEngine.Find("ssf"), "\r\n");
            string actual = inst.Text.Replace("dbo.Table", "dbo.Changed");
            int finalCaret;
            Assert.IsFalse(SqlSnippetEngine.TryRelocateStops(inst.Text, actual, inst.Stops, inst.FinalCaret, out finalCaret));
        }

        [Test]
        public void Candidates_ExactPrefixOnly()
        {
            var hit = SqlSnippetEngine.Candidates("ssf");
            Assert.AreEqual(1, hit.Count);
            Assert.AreEqual("snippet", hit[0].Kind);
            Assert.AreEqual("ssf", hit[0].SnippetId);
            Assert.AreEqual("ssf", hit[0].MatchKey);
            StringAssert.StartsWith("ssf  SELECT", hit[0].Title);
            Assert.IsNotEmpty(hit[0].Subtitle);

            Assert.AreEqual(0, SqlSnippetEngine.Candidates("ss").Count, "半截前缀不出片段");
            Assert.AreEqual(0, SqlSnippetEngine.Candidates("s").Count);
            Assert.AreEqual(0, SqlSnippetEngine.Candidates("ssfx").Count);
            Assert.AreEqual(1, SqlSnippetEngine.Candidates("[ssf").Count, "括号词根剥 [");
            Assert.AreEqual(1, SqlSnippetEngine.Candidates("SSF").Count, "大小写不敏感");
        }
    }
}

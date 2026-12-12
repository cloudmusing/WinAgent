using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 补全增强 P0 排序管道（2026-11-07 F2 引擎侧）：RankBoost 只在对象组内参与、关键字/
    /// 键列/连接条件不被压过、无前缀分支同样生效、usageScore=null 时与旧顺序逐项一致。
    /// </summary>
    [TestFixture]
    public class SqlAssistRankingTests
    {
        private static SqlCompletionEngine.Context Ctx(string text)
        {
            return SqlCompletionEngine.Classify(text, text.Length);
        }

        private static List<CatalogObject> Catalog(params string[] names)
        {
            return names.Select(n => new CatalogObject { Kind = "table", Schema = "dbo", Name = n }).ToList();
        }

        [Test]
        public void HighFrequencyObject_MovesAhead_EvenWhenLonger()
        {
            var catalog = Catalog("Orders", "OrderArchives");
            var score = new Func<string, string, string, int>((db, schema, name) =>
                string.Equals(name, "OrderArchives", StringComparison.OrdinalIgnoreCase) ? 800 : 0);
            var items = SqlCompletionEngine.Build(Ctx("SELECT * FROM Ord"), null, catalog, "db", null, null,
                null, score);
            var objects = items.Where(c => c.Kind == "table").Select(c => c.Title).ToList();
            Assert.AreEqual("OrderArchives", objects[0], "同等前缀命中下高频对象前置");
            Assert.AreEqual("Orders", objects[1]);
        }

        [Test]
        public void NullUsage_KeepsOldOrder()
        {
            var catalog = Catalog("Orders", "OrderArchives");
            var items = SqlCompletionEngine.Build(Ctx("SELECT * FROM Ord"), null, catalog, "db", null, null);
            var objects = items.Where(c => c.Kind == "table").Select(c => c.Title).ToList();
            Assert.AreEqual("Orders", objects[0], "无频度信号=短名优先的旧顺序");
            Assert.AreEqual("OrderArchives", objects[1]);
        }

        [Test]
        public void ZeroUsage_KeepsOldOrder()
        {
            var catalog = Catalog("Orders", "OrderArchives");
            var items = SqlCompletionEngine.Build(Ctx("SELECT * FROM Ord"), null, catalog, "db", null, null,
                null, (db, schema, name) => 0);
            var objects = items.Where(c => c.Kind == "table").Select(c => c.Title).ToList();
            Assert.AreEqual("Orders", objects[0], "全 0 等序（旧顺序回归）");
        }

        [Test]
        public void Keyword_StillBeatsHighFrequencyObject()
        {
            // se 前缀：SELECT（KeywordTop）必须压过 RankBoost 拉满的同前缀对象
            var catalog = Catalog("SelectAudit");
            var items = SqlCompletionEngine.Build(Ctx("se"), null, catalog, "db", null, null,
                null, (db, schema, name) => 1000);
            var titles = items.Select(c => c.Title).ToList();
            Assert.Less(titles.IndexOf("SELECT"), titles.IndexOf("SelectAudit"),
                "历史频度不得压过语句关键字");
        }

        [Test]
        public void NoPrefixBranch_UsesRankBoost()
        {
            var catalog = Catalog("Alpha", "Zeta");
            var ctx = new SqlCompletionEngine.Context { Mode = "general", Prefix = "", ReplaceStart = 7, ReplaceEnd = 7 };
            var items = SqlCompletionEngine.Build(ctx, null, catalog, "db", null, null,
                null, (db, schema, name) => string.Equals(name, "Zeta", StringComparison.OrdinalIgnoreCase) ? 500 : 0);
            var objects = items.Where(c => c.Kind == "table").Select(c => c.Title).ToList();
            Assert.AreEqual("Zeta", objects[0], "无前缀分支（空前缀）也要接 RankBoost");
            Assert.AreEqual("Alpha", objects[1]);
        }

        [Test]
        public void NoPrefixBranch_NullUsage_KeepsAlphabetical()
        {
            var catalog = Catalog("Alpha", "Zeta");
            var ctx = new SqlCompletionEngine.Context { Mode = "general", Prefix = "", ReplaceStart = 7, ReplaceEnd = 7 };
            var items = SqlCompletionEngine.Build(ctx, null, catalog, "db", null, null);
            var objects = items.Where(c => c.Kind == "table").Select(c => c.Title).ToList();
            Assert.AreEqual(new[] { "Alpha", "Zeta" }, objects);
        }

        [Test]
        public void SnippetIdAndRankBoost_DefaultNeutral()
        {
            var c = new CompletionCandidate();
            Assert.AreEqual(0, c.RankBoost);
            Assert.IsNull(c.SnippetId);
        }
    }
}

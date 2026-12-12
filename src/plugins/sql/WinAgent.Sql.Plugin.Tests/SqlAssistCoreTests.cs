using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 补全增强 P0 数据层（2026-11-07）：外键整库缓存（按 fk.object_id 分组/截断丢末组/禁用旗标/
    /// 双向索引/忙碌不写负缓存）、列尾部计算列与备注列、行数估算缓存、五类功能开关落盘与
    /// FeatureChanged 广播（布局字段不入签名）。全部走 TestQuery 缝/临时目录，无库无用户目录。
    /// </summary>
    [TestFixture]
    public class SqlAssistCatalogTests
    {
        private SqlCatalogCache _cache;

        [SetUp]
        public void SetUp() { _cache = new SqlCatalogCache(new SqlPaneState()); }

        [TearDown]
        public void TearDown() { SqlCatalogCache.TestQuery = null; }

        private static SqlBatchResult Rows(params string[][] rows)
        {
            var set = new SqlResultSet();
            foreach (var r in rows) set.Rows.Add(r.ToList());
            var res = new SqlBatchResult { Ok = true };
            res.Sets.Add(set);
            return res;
        }

        [Test]
        public void ForeignKeys_CompositeGrouped_AndIndexedBothDirections()
        {
            SqlCatalogCache.TestQuery = (sql, pars) => Rows(
                new[] { "101", "FK_OrderLines", "dbo", "OrderLines", "dbo", "Orders", "OrderId", "OrderId", "CASCADE", "NO_ACTION", null },
                new[] { "101", "FK_OrderLines", "dbo", "OrderLines", "dbo", "Orders", "LineNo", "LineNo", "CASCADE", "NO_ACTION", null });
            _cache.EnsureForeignKeysAsync("Db").GetAwaiter().GetResult();

            bool truncated;
            Assert.IsTrue(_cache.IsForeignKeysReady("Db", out truncated));
            Assert.IsFalse(truncated);
            var all = _cache.GetForeignKeys("Db");
            Assert.AreEqual(1, all.Count, "同一 fk.object_id 的复合键两行合为一组");
            Assert.AreEqual(2, all[0].Pairs.Count);
            Assert.AreEqual("LineNo", all[0].Pairs[1].Column);
            Assert.AreEqual("CASCADE", all[0].OnDelete);
            Assert.AreEqual(1, _cache.GetForeignKeysFor("Db", "dbo", "OrderLines").Count, "子表索引");
            Assert.AreEqual(1, _cache.GetForeignKeysFor("Db", "dbo", "Orders").Count, "父表也进索引（双向）");
            Assert.AreEqual(1, _cache.GetForeignKeysFor("Db", null, "Orders").Count, "schema 空按表名扫描");
        }

        [Test]
        public void ForeignKeys_Truncated_DropsLastGroup()
        {
            var set = new SqlResultSet { Truncated = true };
            set.Rows.Add(new List<string> { "1", "FK_A", "dbo", "A", "dbo", "P", "Pid", "Id", "NO_ACTION", "NO_ACTION", null });
            set.Rows.Add(new List<string> { "2", "FK_B", "dbo", "B", "dbo", "P", "Pid", "Id", "NO_ACTION", "NO_ACTION", null });
            var res = new SqlBatchResult { Ok = true };
            res.Sets.Add(set);
            SqlCatalogCache.TestQuery = (sql, pars) => res;
            _cache.EnsureForeignKeysAsync("Db").GetAwaiter().GetResult();

            bool truncated;
            Assert.IsTrue(_cache.IsForeignKeysReady("Db", out truncated));
            Assert.IsTrue(truncated);
            var all = _cache.GetForeignKeys("Db");
            Assert.AreEqual(1, all.Count, "截断时末组可能缺列——整组丢弃");
            Assert.AreEqual("FK_A", all[0].Name);
        }

        [Test]
        public void ForeignKeys_DisabledAndActions_Parsed()
        {
            SqlCatalogCache.TestQuery = (sql, pars) => Rows(
                new[] { "7", "FK_Off", "dbo", "C", "dbo", "P", "Pid", "Id", "SET_NULL", "CASCADE", "1" });
            _cache.EnsureForeignKeysAsync("Db").GetAwaiter().GetResult();
            var fk = _cache.GetForeignKeys("Db").Single();
            Assert.IsTrue(fk.Disabled);
            Assert.AreEqual("SET_NULL", fk.OnDelete);
            Assert.AreEqual("CASCADE", fk.OnUpdate);
        }

        [Test]
        public void ForeignKeys_Busy_NotReadied_AndRetriedImmediately()
        {
            int calls = 0;
            SqlCatalogCache.TestQuery = (sql, pars) =>
            {
                calls++;
                return SqlBatchResult.Busy("查询目录", sql);
            };
            _cache.EnsureForeignKeysAsync("Db").GetAwaiter().GetResult();
            bool ignored;
            Assert.IsFalse(_cache.IsForeignKeysReady("Db", out ignored));
            _cache.EnsureForeignKeysAsync("Db").GetAwaiter().GetResult();
            Assert.AreEqual(2, calls, "忙碌不写负缓存窗——下一次评估应立刻重试");
        }

        [Test]
        public void Columns_ComputedAndRemarks_ParsedAtTail()
        {
            SqlCatalogCache.TestQuery = (sql, pars) => Rows(
                new[] { "Amount", "decimal(18,2)", "NOT NULL", "((0))", null, null, "1", "含税金额" },
                new[] { "Note", "nvarchar(50)", "NULL", null, null, "PK", null, null });
            var cols = _cache.GetColumnsAsync("Db", "dbo", "T").GetAwaiter().GetResult();
            CollectionAssert.AreEqual(new[] { "Amount", "Note" }, cols);
            var metas = _cache.TryGetColumnMetas("Db", "dbo", "T");
            Assert.IsTrue(metas[0].Computed);
            Assert.AreEqual("含税金额", metas[0].Remarks);
            Assert.IsFalse(metas[1].Computed);
            Assert.IsNull(metas[1].Remarks);
            Assert.IsTrue(metas[1].Pk, "前六位口径不变");
        }

        [Test]
        public void RowEstimate_QueriedAndCached_TtlPeek()
        {
            int calls = 0;
            SqlCatalogCache.TestQuery = (sql, pars) => { calls++; return Rows(new[] { "1234" }); };
            Assert.IsNull(_cache.TryGetRowEstimate("Db", "dbo", "Orders"), "未拉取前无窥视值");
            var n = _cache.GetRowEstimateAsync("Db", "dbo", "Orders").GetAwaiter().GetResult();
            Assert.AreEqual(1234, n);
            Assert.AreEqual(1234, _cache.TryGetRowEstimate("Db", "dbo", "Orders"), "TTL 内同步窥视命中");
            _cache.GetRowEstimateAsync("Db", "dbo", "Orders").GetAwaiter().GetResult();
            Assert.AreEqual(1, calls, "TTL 内不重复查询");
        }

        [Test]
        public void RowEstimate_BadValue_NotCached()
        {
            SqlCatalogCache.TestQuery = (sql, pars) => Rows(new[] { "not-a-number" });
            Assert.IsNull(_cache.GetRowEstimateAsync("Db", "dbo", "Orders").GetAwaiter().GetResult());
            Assert.IsNull(_cache.TryGetRowEstimate("Db", "dbo", "Orders"));
        }
    }

    /// <summary>补全增强 P0 设置层：五类开关 round-trip + FeatureChanged 只对功能签名变化广播。</summary>
    [TestFixture]
    public class SqlPaneFeatureSettingsTests
    {
        private string _dir;
        private string _path;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "odc-assist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _path = Path.Combine(_dir, "settings.json");
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Test]
        public void MissingFile_DefaultsFiveSwitches()
        {
            var s = new SqlPaneSettingsStore(_path).Load();
            Assert.IsTrue(s.RankByUsage);
            Assert.IsTrue(s.HoverInfo);
            Assert.IsTrue(s.SnippetsEnabled);
            Assert.IsTrue(s.LintEnabled);
            Assert.IsFalse(s.LintStrict, "严格检查默认关（默认只跑 Info+Warning 两条）");
            Assert.IsFalse(s.AiSuggestions, "AI 行内续写默认关");
        }

        [Test]
        public void NewSwitches_RoundTrip()
        {
            var store = new SqlPaneSettingsStore(_path);
            store.Save(new SqlPaneSettings
            {
                RankByUsage = false,
                HoverInfo = false,
                SnippetsEnabled = false,
                LintEnabled = false,
                LintStrict = true,
                AiSuggestions = true,
            });
            var s = new SqlPaneSettingsStore(_path).Load();
            Assert.IsFalse(s.RankByUsage);
            Assert.IsFalse(s.HoverInfo);
            Assert.IsFalse(s.SnippetsEnabled);
            Assert.IsFalse(s.LintEnabled);
            Assert.IsTrue(s.LintStrict);
            Assert.IsTrue(s.AiSuggestions, "AI 行内续写开关持久化");
            Assert.IsTrue(s.CompletionEnabled, "旧键缺省不受影响");
        }

        [Test]
        public void FeatureChanged_OnlyOnFeatureSignatureChange()
        {
            var store = new SqlPaneSettingsStore(_path);
            store.ResetFeatureSignatureForTests();
            var seen = new List<SqlPaneSettings>();
            store.FeatureChanged += s => seen.Add(s);

            store.Save(new SqlPaneSettings());                 // 首写=基线
            Assert.AreEqual(0, seen.Count);

            store.Save(new SqlPaneSettings { TreeWidth = 321, HistoryHeight = 200 });   // 纯布局
            Assert.AreEqual(0, seen.Count, "拖分栏/调历史高度不得广播");

            store.Save(new SqlPaneSettings { TreeWidth = 321, RankByUsage = false });   // 功能真变
            Assert.AreEqual(1, seen.Count);
            Assert.IsFalse(seen[0].RankByUsage);
            Assert.AreEqual(230, seen[0].TreeWidth, "广播副本只带功能字段（布局保持默认，不携带写盘值）");

            store.Save(new SqlPaneSettings { TreeWidth = 321, RankByUsage = false, AiSuggestions = true });
            Assert.AreEqual(2, seen.Count, "AI 行内续写开关变化也要广播（多面板同步）");
            Assert.IsTrue(seen[1].AiSuggestions);

            store.Save(new SqlPaneSettings { TreeWidth = 321, RankByUsage = false, AiSuggestions = true });   // 再写同值
            Assert.AreEqual(2, seen.Count, "签名未变不重播");
        }

        [Test]
        public void FeatureChanged_CompletionToggleKeepsOtherNewSwitches()
        {
            var store = new SqlPaneSettingsStore(_path);
            store.ResetFeatureSignatureForTests();
            SqlPaneSettings last = null;
            store.FeatureChanged += s => last = s;
            store.Save(new SqlPaneSettings());
            store.Save(new SqlPaneSettings
            {
                CompletionEnabled = false,
                HoverInfo = false,
                SnippetsEnabled = false,
                LintEnabled = false,
                LintStrict = true,
                AiSuggestions = true,
                GhostModelKey = "k",
            });
            Assert.NotNull(last);
            Assert.IsFalse(last.CompletionEnabled);
            Assert.IsFalse(last.HoverInfo, "切补全总闸不得把其它新开关冲掉");
            Assert.IsFalse(last.SnippetsEnabled);
            Assert.IsFalse(last.LintEnabled);
            Assert.IsTrue(last.LintStrict);
            Assert.IsTrue(last.AiSuggestions);
            Assert.AreEqual("k", last.GhostModelKey);
        }
    }
}

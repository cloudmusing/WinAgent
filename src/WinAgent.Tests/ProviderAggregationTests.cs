using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WinAgent.Core.Configuration;
using WinAgent.UI;

namespace WinAgent.Tests
{
    /// <summary>
    /// 供应商聚合纯逻辑（2026-10-12 设置页 ZCode 化方案 §四 P1）：
    /// GroupKey 各分支经聚合器间接覆盖（预设 Provider/URL/ModelIds 命中与 custom 兜底）、
    /// custom 组二级键防塌缩（评审 P0-4）、承载条目选择序（评审 P0-3）、
    /// 进入详情即合并 + ActiveModelId 重映射（方案 D4）、删除激活回退（DeleteModel 纯函数化）。
    /// </summary>
    [TestFixture]
    public class ProviderAggregationTests
    {
        private static AgentConfig Cfg(params (string key, ModelConfig m)[] entries)
        {
            var cfg = new AgentConfig();
            foreach (var (key, m) in entries) cfg.Models[key] = m;
            return cfg;
        }

        // provider 在前、baseUrl 在后、modelIds 收尾：调用处全部位置传参（null 显式传）
        private static ModelConfig Mc(string provider, string baseUrl, params string[] modelIds)
            => new ModelConfig
            {
                Provider = provider,
                BaseUrl = baseUrl,
                ModelIds = modelIds.ToList(),
                Enabled = true,
            };

        // ── 分组与二级键 ──

        [Test]
        public void Build_ProviderMatchedPreset_GroupsByPreset()
        {
            var cfg = Cfg(("a", Mc("DeepSeek", "https://x.example", "deepseek-chat")));
            var rows = ProviderAggregator.Build(cfg);
            Assert.AreEqual(1, rows.Count);
            Assert.AreEqual("deepseek", rows[0].GroupKey);
            Assert.IsFalse(rows[0].IsCustom);
            StringAssert.AreEqualIgnoringCase("deepseek", rows[0].Id);   // 预设组 Id=组键（无 custom: 前缀）
        }

        [Test]
        public void Build_UrlMatchedPreset_NoProvider_GroupsByPreset()
        {
            // 预设目录真实口径：DeepSeek BaseUrl=https://api.deepseek.com（目录 ModelPresets.cs L115）
            var cfg = Cfg(("a", Mc(null, "https://api.deepseek.com", "some-other-id")));
            var rows = ProviderAggregator.Build(cfg);
            Assert.AreEqual(1, rows.Count);
            Assert.AreEqual("deepseek", rows[0].GroupKey);
        }

        [Test]
        public void Build_ModelIdMatchedPreset_GroupsByPreset()
        {
            // Provider/URL 都不匹配，但模型 id 命中目录（deepseek-v4-pro）
            var cfg = Cfg(("a", Mc(null, "https://relay.example/v1", "deepseek-v4-pro")));
            var rows = ProviderAggregator.Build(cfg);
            Assert.AreEqual(1, rows.Count);
            Assert.AreEqual("deepseek", rows[0].GroupKey);
        }

        [Test]
        public void Build_UnnamedCustoms_WithDifferentHosts_DoNotCollapse()
        {
            // 评审 P0-4：GroupKey 对嗅探不到的条目一律返回裸 "custom"——
            // 两个不同 BaseUrl 的自定义供应商必须分列两行。
            var cfg = Cfg(
                ("a", Mc(null, "https://api.foo.com/v1", "m1")),
                ("b", Mc(null, "https://bar.example.com/v1", "m2")));
            var rows = ProviderAggregator.Build(cfg);
            Assert.AreEqual(2, rows.Count, "两个不同 host 的自定义供应商不得塌缩成一行");
            Assert.IsTrue(rows.All(r => r.IsCustom));
            Assert.AreEqual("api.foo.com", ProviderAggregator.HostOf("https://api.foo.com/v1"));
            StringAssert.AreEqualIgnoringCase("api.foo.com", rows[0].DisplayName);
        }

        [Test]
        public void Build_NamedCustomProviders_GroupByProviderName()
        {
            var cfg = Cfg(
                ("a", Mc("浮云", "https://one.example", "m1")),
                ("b", Mc("My API", "https://two.example", "m2")));
            var rows = ProviderAggregator.Build(cfg);
            Assert.AreEqual(2, rows.Count);
            Assert.IsTrue(rows.All(r => r.IsCustom));
            CollectionAssert.AreEquivalent(new[] { "浮云", "My API" }, rows.Select(r => r.DisplayName));
        }

        [Test]
        public void Build_EmptyModels_EmptyRows()
        {
            Assert.AreEqual(0, ProviderAggregator.Build(new AgentConfig()).Count);
            Assert.AreEqual(0, ProviderAggregator.Build(null).Count);
        }

        // ── 承载条目选择序（评审 P0-3）──

        [Test]
        public void Build_CarrierPrefersActiveEntry_OverDictionaryOrder()
        {
            var first = Mc("DeepSeek", null, "deepseek-chat");
            var second = Mc("DeepSeek", null, "deepseek-reasoner");
            var cfg = Cfg(("a", first), ("b", second));
            cfg.ActiveModelId = "b";   // 激活的是组内第二条（字典序在后）
            var rows = ProviderAggregator.Build(cfg);
            Assert.AreEqual(1, rows.Count);
            Assert.AreEqual("b", rows[0].CarrierKey, "承载条目必须取 ActiveModelId 指向条，而非字典首条");
            Assert.IsTrue(rows[0].IsActiveProvider);
            Assert.AreEqual(2, rows[0].Entries.Count);
            Assert.IsTrue(rows[0].NeedsMerge);
        }

        [Test]
        public void Build_NoActive_CarrierFallsBackToFirstEnabled()
        {
            var disabled = Mc("DeepSeek", null, "m1");
            disabled.Enabled = false;
            var enabled = Mc("DeepSeek", null, "m2");
            var cfg = Cfg(("a", disabled), ("b", enabled));
            var rows = ProviderAggregator.Build(cfg);
            Assert.AreEqual("b", rows[0].CarrierKey);
        }

        // ── 进入详情即合并（方案 D4）──

        [Test]
        public void MergeGroup_MergesModelRowsAndRemovesEntries()
        {
            var first = Mc("DeepSeek", null, "deepseek-chat");
            first.EffortLevels["deepseek-chat"] = "high";
            var second = Mc("DeepSeek", null, "deepseek-reasoner");
            second.ContextWindows["deepseek-reasoner"] = 131072;
            var cfg = Cfg(("a", first), ("b", second));
            cfg.ActiveModelId = "b";
            var row = ProviderAggregator.Build(cfg)[0];

            var carrierKey = ProviderAggregator.MergeGroup(cfg, row);

            Assert.AreEqual("b", carrierKey);
            Assert.AreEqual(1, cfg.Models.Count, "组内多余条目应被删除");
            Assert.IsTrue(cfg.Models.ContainsKey("b"));
            var carrier = cfg.Models["b"];
            CollectionAssert.AreEqual(new[] { "deepseek-reasoner", "deepseek-chat" }, carrier.ModelIds,
                "承载条目 ModelId 在前，被并入条目的模型行补后");
            Assert.AreEqual("high", carrier.EffortLevels["deepseek-chat"]);
            Assert.AreEqual(131072, carrier.ContextWindows["deepseek-reasoner"]);
        }

        [Test]
        public void MergeGroup_RemapsActiveModelId_FromRemovedEntry()
        {
            var first = Mc("DeepSeek", null, "m1");
            var second = Mc("DeepSeek", null, "m2");
            var cfg = Cfg(("a", first), ("b", second));
            cfg.ActiveModelId = "a";   // 指向被删条目
            var row = ProviderAggregator.Build(cfg)[0];

            ProviderAggregator.MergeGroup(cfg, row);

            Assert.AreEqual(row.CarrierKey, cfg.ActiveModelId, "ActiveModelId 指向被删条目时必须重映射到承载键");
        }

        [Test]
        public void MergeGroup_ExistingKeysWin_NewOnlyFills()
        {
            var first = Mc("DeepSeek", null, "m1");
            first.ApiKey = "key-old";
            first.EffortLevels["m1"] = "high";
            var second = Mc("DeepSeek", null, "m1");   // 同模型 id：既有档位不被覆盖
            second.ApiKey = "key-new";
            var cfg = Cfg(("a", first), ("b", second));
            var row = ProviderAggregator.Build(cfg);

            ProviderAggregator.MergeGroup(cfg, row[0]);

            var carrier = cfg.Models[row[0].CarrierKey];
            Assert.AreEqual("key-old", carrier.ApiKey, "承载条目 ApiKey 既有优先");
            Assert.AreEqual("high", carrier.EffortLevels["m1"], "按模型字典既有优先，新条目只补缺");
        }

        [Test]
        public void MergeGroup_SingleEntry_NoOp()
        {
            var cfg = Cfg(("a", Mc("DeepSeek", null, "m1")));
            var row = ProviderAggregator.Build(cfg)[0];
            Assert.IsFalse(row.NeedsMerge);
            Assert.AreEqual("a", ProviderAggregator.MergeGroup(cfg, row));
            Assert.AreEqual(1, cfg.Models.Count);
        }

        // ── 删除激活回退（DeleteModel 纯函数化）──

        [Test]
        public void PickActive_OtherKeyRemoved_KeepsCurrent()
        {
            var models = new Dictionary<string, ModelConfig> { { "b", Mc(null, null, "m") } };
            Assert.AreEqual("a", ProviderAggregator.PickActiveAfterRemoval(models, "b", "a"));
        }

        [Test]
        public void PickActive_ActiveRemoved_FallsToFirstEnabled()
        {
            var disabled = Mc(null, null, "m1"); disabled.Enabled = false;
            var models = new Dictionary<string, ModelConfig>
            {
                { "x", disabled },
                { "y", Mc(null, null, "m2") },
            };
            Assert.AreEqual("y", ProviderAggregator.PickActiveAfterRemoval(models, "a", "a"));
        }

        [Test]
        public void PickActive_ActiveRemoved_NoEnabled_ReturnsNull()
        {
            var disabled = Mc(null, null, "m1"); disabled.Enabled = false;
            var models = new Dictionary<string, ModelConfig> { { "x", disabled } };
            Assert.IsNull(ProviderAggregator.PickActiveAfterRemoval(models, "a", "a"));
        }

        // ── HostOf ──

        [TestCase("https://api.foo.com/v1", "api.foo.com")]
        [TestCase("http://Host.Example:8080/path?q=1", "host.example:8080")]
        [TestCase("api.noscheme.com", "api.noscheme.com")]
        [TestCase("", null)]
        [TestCase(null, null)]
        public void HostOf_Parsing(string url, string expected)
        {
            Assert.AreEqual(expected, ProviderAggregator.HostOf(url));
        }

        // ── 空白草稿误入 ollama 组 + 整行删除（2026-10-13「Local Ollama 无法删除」回归）──

        [Test]
        public void GroupKey_BlankDraft_DoesNotHitOllamaPreset()
        {
            // 根因：ollama 预设 ModelId="" 在目录里生成空 Id 项，空白草稿 ids 回退 [""] 命中它。
            // 修复后空/空白 id 不参与目录匹配，空白草稿落到 custom（custom 预设的空 Id 项同样不再命中）。
            var blank = new ModelConfig();   // Provider/BaseUrl/ModelIds/ModelId 全空
            Assert.AreEqual("custom", ModelGrouping.GroupKey(blank));
            Assert.AreEqual("custom", ModelGrouping.GroupKey(new ModelConfig { ModelId = "" }));
            Assert.AreEqual("custom", ModelGrouping.GroupKey(new ModelConfig { ModelIds = new List<string> { "", " " } }));
        }

        [Test]
        public void GroupKey_NamedOllamaEntry_StillGroups()
        {
            // 真正的 ollama 条目（命名/URL 命中）不受空 id 修复影响。
            Assert.AreEqual("ollama", ModelGrouping.GroupKey(Mc("Local Ollama", null, "llama3")));
            Assert.AreEqual("ollama", ModelGrouping.GroupKey(Mc(null, "http://localhost:11434/v1", "llama3")));
            Assert.AreEqual("ollama", ModelGrouping.GroupKey(Mc("local", null)));
        }

        [Test]
        public void Build_BlankDrafts_SingleCustomRow_NotOllama()
        {
            // 用户实测形态：三个空白草稿（就地添加供应商产生）此前聚成顶部的"Local Ollama"行。
            var cfg = new AgentConfig();
            cfg.Models["d1"] = new ModelConfig();
            cfg.Models["d2"] = new ModelConfig();
            cfg.Models["d3"] = new ModelConfig();
            Assert.AreEqual(3, cfg.Models.Count);
            var rows = ProviderAggregator.Build(cfg);
            Assert.AreEqual(1, rows.Count, "空白草稿应聚合为一条未命名自定义行");
            Assert.IsTrue(rows[0].IsCustom);
            StringAssert.AreEqualIgnoringCase("custom", rows[0].GroupKey);
            Assert.AreNotEqual("Local Ollama", rows[0].DisplayName);
        }

        [Test]
        public void KeysOfProviderRow_MultiEntryRow_ReturnsAllKeys()
        {
            // 同组多条目行：整行删除须拿到全部键（只删承载键行不消失）。
            var cfg = Cfg(
                ("a", Mc("DeepSeek", null, "m1")),
                ("b", Mc("deepseek", null, "m2")),
                ("c", Mc(null, null)));                     // 空白草稿（custom 行）
            var keys = ProviderAggregator.KeysOfProviderRow(cfg, "a");
            Assert.AreEqual(2, keys.Count, "a 所属 deepseek 行含 a+b");
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, keys);
        }

        [Test]
        public void KeysOfProviderRow_UnknownKey_FallsBackToItself()
        {
            var cfg = Cfg(("a", Mc("DeepSeek", null, "m1")));
            var keys = ProviderAggregator.KeysOfProviderRow(cfg, "zzz");
            CollectionAssert.AreEqual(new[] { "zzz" }, keys);
        }

        [Test]
        public void KeysOfProviderRow_EmptyKey_ReturnsEmpty()
        {
            var cfg = Cfg(("a", Mc("DeepSeek", null, "m1")));
            Assert.AreEqual(0, ProviderAggregator.KeysOfProviderRow(cfg, null).Count);
            Assert.AreEqual(0, ProviderAggregator.KeysOfProviderRow(cfg, "").Count);
        }
    }
}

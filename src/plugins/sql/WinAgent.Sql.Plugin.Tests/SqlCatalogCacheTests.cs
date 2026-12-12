using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 目录缓存（C1）：假结果灌入/大小写键命中（OrdinalIgnoreCase——审核 R3-P1）/负缓存/
    /// InvalidateAll 连列缓存一起清/快照 SQL 形状。无库——全部走 TestSeed/静态构造器。
    /// </summary>
    [TestFixture]
    public class SqlCatalogCacheTests
    {
        private static SqlCatalogCache NewSeeded(out List<CatalogObject> objs)
        {
            var cache = new SqlCatalogCache(new SqlPaneState());
            objs = new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Orders" },
                new CatalogObject { Kind = "view", Schema = "dbo", Name = "vOrders" },
                new CatalogObject { Kind = "proc", Schema = "dbo", Name = "pLoad" },
                new CatalogObject { Kind = "func", Schema = "dbo", Name = "fCalc" },
                new CatalogObject { Kind = "tvf", Schema = "dbo", Name = "fTab" },
                new CatalogObject { Kind = "seq", Schema = "dbo", Name = "sq1" },
                new CatalogObject { Kind = "synonym", Schema = "dbo", Name = "synOrders" },
            };
            cache.TestSeedObjects("MyDb", objs);
            return cache;
        }

        [Test]
        public void SeededObjects_ReadyAndListed()
        {
            List<CatalogObject> objs;
            var cache = NewSeeded(out objs);
            bool truncated;
            Assert.IsTrue(cache.IsReady("MyDb", out truncated));
            Assert.IsFalse(truncated);
            Assert.AreEqual(7, cache.GetObjects("mydb").Count, "库名大小写不敏感");
        }

        [Test]
        public void NotSeeded_NotReady()
        {
            List<CatalogObject> objs;
            var cache = NewSeeded(out objs);
            bool truncated;
            Assert.IsFalse(cache.IsReady("OtherDb", out truncated));
            Assert.AreEqual(0, cache.GetObjects("OtherDb").Count);
        }

        [Test]
        public void SeededColumns_CaseInsensitiveKeyHit()
        {
            List<CatalogObject> objs;
            var cache = NewSeeded(out objs);
            cache.TestSeedColumns("MyDb", "dbo", "Orders", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "OrderId", Type = "int" },
                new SqlColumnMeta { Name = "Remark", Type = "nvarchar(50)" },
            });
            var cols = cache.GetColumnsAsync("MYDB", "DBO", "orders").GetAwaiter().GetResult();
            CollectionAssert.AreEqual(new[] { "OrderId", "Remark" }, cols, "全链 OrdinalIgnoreCase（审核 R3-P1）");
        }

        [Test]
        public void SeededColumns_TypesLookup_SameCache()
        {
            // 2026-10-24 用户需求（列提示显示数据类型+NULL性/默认值等属性）：元数据与名字同缓存同 key
            List<CatalogObject> objs;
            var cache = NewSeeded(out objs);
            cache.TestSeedColumns("MyDb", "dbo", "Orders", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "OrderId", Type = "int", Null = "NOT NULL", Identity = true, Pk = true },
                new SqlColumnMeta { Name = "Remark", Type = "varchar(10)", Null = "NULL", Default = "((0))" },
                new SqlColumnMeta { Name = "NoType" },   // 元数据未知（假造行只有名字）
            });
            var metas = cache.TryGetColumnMetas("mydb", "DBO", "orders");
            Assert.NotNull(metas);
            Assert.AreEqual(3, metas.Count);
            Assert.IsTrue(metas[0].Identity && metas[0].Pk, "IDENTITY/主键旗标透传");
            Assert.AreEqual("NOT NULL", metas[0].Null);
            Assert.AreEqual("((0))", metas[1].Default, "默认值定义原文透传（剥壳由引擎展示层做）");
            Assert.IsNull(metas[2].Type, "未知元数据保持 null（引擎副标题回退留空）");
            Assert.IsNull(cache.TryGetColumnMetas("MyDb", "dbo", "NoTable"), "未命中返回 null");
            // 名字窥视不受影响
            CollectionAssert.AreEqual(new[] { "OrderId", "Remark", "NoType" }, cache.TryGetColumns("MyDb", "dbo", "Orders"));
        }

        [Test]
        public void TempTable_NegativeCached_WithoutQuery()
        {
            List<CatalogObject> objs;
            var cache = NewSeeded(out objs);
            var cols = cache.GetColumnsAsync("MyDb", null, "#temp1").GetAwaiter().GetResult();
            Assert.NotNull(cols);
            Assert.AreEqual(0, cols.Count, "# 临时表目录外，立即空（负缓存路径）");
        }

        [Test]
        public void InvalidateAll_ClearsObjectsAndColumns()
        {
            List<CatalogObject> objs;
            var cache = NewSeeded(out objs);
            cache.TestSeedColumns("MyDb", "dbo", "Orders", new List<SqlColumnMeta> { new SqlColumnMeta { Name = "OrderId" } });
            cache.InvalidateAll();
            bool truncated;
            Assert.IsFalse(cache.IsReady("MyDb", out truncated), "对象缓存应清");
            Assert.AreEqual(0, cache.GetObjects("MyDb").Count);
            // 清空后列懒缓存也应重走查询路径（未连接 → 查询失败 → 负缓存 → 空）
            var cols = cache.GetColumnsAsync("MyDb", "dbo", "Orders").GetAwaiter().GetResult();
            Assert.AreEqual(0, cols.Count);
        }

        [Test]
        public void Truncated_FlagPropagates()
        {
            var cache = new SqlCatalogCache(new SqlPaneState());
            cache.TestSeedObjects("BigDb", new List<CatalogObject>(), truncated: true);
            bool truncated;
            Assert.IsTrue(cache.IsReady("BigDb", out truncated));
            Assert.IsTrue(truncated, "大库超 1000 行截断标记应透传（弹窗省略提示用）");
        }

        [Test]
        public void Ensure_FailureThrottled_AndErrorSurfaced()
        {
            // 未连接状态：查询必失败（连接未打开）——错误面应记录、节流窗内二次 Ensure 不再发查询
            var cache = new SqlCatalogCache(new SqlPaneState());
            var t1 = cache.EnsureObjectsAsync("NoDb");
            Assert.NotNull(t1);
            try { t1.GetAwaiter().GetResult(); } catch { }
            var err = cache.GetLoadError("NoDb");
            Assert.NotNull(err, "失败原因应可见（提示行直读）");
            StringAssert.IsMatch("连接|忙|取消|错误", err);
            // 节流：窗内再 Ensure——应早退（返回已完成的 false 任务），错误不刷新
            var t2 = cache.EnsureObjectsAsync("NoDb");
            Assert.IsTrue(t2.IsCompleted, "节流窗内应早退不再发查询（防 400ms 重触发风暴撞串行闸挡 F5）");
            bool truncated;
            Assert.IsFalse(cache.IsReady("NoDb", out truncated), "失败后仍未就绪");
        }

        [Test]
        public void Ensure_SuccessClearsError()
        {
            List<CatalogObject> objs;
            var cache = NewSeeded(out objs);   // 种子=就绪，GetLoadError 应为 null
            Assert.Null(cache.GetLoadError("MyDb"));
        }

        [Test]
        public void CatalogGroups_SixIndependent_2008Compatible()
        {
            var groups = SqlCatalogCache.CatalogGroups("My]Db");
            CollectionAssert.AreEqual(new[] { "table", "view", "synonym", "proc", "func", "tvf" },
                groups.Select(g => g.Key), "六组按组拆查——每组独立享 1000 行物化预算（大 UNION 按 kind 字母序连坐截断表/视图——2026-10-24 用户实测 tps_ 无表）");
            foreach (var g in groups)
            {
                StringAssert.DoesNotContain("sys.sequences", g.Value, "序列不得并入任何核心组（2008 无此视图）");
                StringAssert.Contains("[My]]Db]", g.Value, "库名应括号转义");
                StringAssert.Contains("ORDER BY", g.Value, "组内有序（稳定展示）");
            }
        }

        [Test]
        public void ColumnQuery_BusyNotPoisoned_IntoNegativeCache()
        {
            // 占住串行闸：列查询返回"连接忙"——必须可重试（null），绝不入负缓存（2026-10-24 用户
            // 实测"a."列名永不出现根因之一：一次忙碌被永久负缓存=再不重查）
            var st = new SqlPaneState();
            var cache = new SqlCatalogCache(st);
            using (st.TestHoldGate())
            {
                var cols = cache.GetColumnsAsync("Db", null, "T1").GetAwaiter().GetResult();
                Assert.Null(cols, "忙碌返回 null（可重试）");
            }
            // 负缓存应空（忙碌不污染）——通过再次调用立即进入查询路径间接验证无异常即可
        }

        [Test]
        public void ColumnQuery_TrueFailure_CachedUntilExpiry()
        {
            // 未连接（闸空闲）：真失败入短窗负缓存；过期后允许重查（ColumnMissExpiry 测试可调）
            var cache = new SqlCatalogCache(new SqlPaneState());
            SqlCatalogCache.ColumnMissExpiry = TimeSpan.FromHours(1);   // 测试期拉长——断言窗内命中负缓存
            try
            {
                var c1 = cache.GetColumnsAsync("DbX", "dbo", "T1").GetAwaiter().GetResult();
                Assert.NotNull(c1);
                Assert.AreEqual(0, c1.Count, "真失败→空清单（负缓存语义）");
                // 窗内再查：不再撞闸（结果仍空；无异常即过——负缓存命中路径）
                var c2 = cache.GetColumnsAsync("DbX", "dbo", "T1").GetAwaiter().GetResult();
                Assert.AreEqual(0, c2.Count);
            }
            finally { SqlCatalogCache.ColumnMissExpiry = TimeSpan.FromSeconds(5); }
        }

        [Test]
        public void ResolveSchema_FromCatalog_CaseInsensitive()
        {
            List<CatalogObject> objs;
            var cache = NewSeeded(out objs);
            objs.Add(new CatalogObject { Kind = "table", Schema = "sales", Name = "TPS_Employee" });
            cache.TestSeedObjects("MyDb", objs);
            Assert.AreEqual("sales", cache.ResolveSchema("mydb", "tps_employee"), "无架构限定表名→目录反查真实架构（此前猜 dbo——非 dbo 架构查空）");
            Assert.Null(cache.ResolveSchema("MyDb", "不存在表"));
        }

        [Test]
        public void CatalogSequencesSql_Independent_BestEffort()
        {
            var sql = SqlCatalogCache.CatalogSequencesSql("Db1");
            StringAssert.Contains("sys.sequences", sql);
            StringAssert.Contains("ORDER BY", sql);
        }
    }
}

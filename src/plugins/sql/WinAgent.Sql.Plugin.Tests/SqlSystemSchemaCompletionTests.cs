using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 系统架构补全回归（2026-10-25 用户实录：输入 SELECT count(*) FROM sys. 时不弹候选）——
    /// 服务器级系统视图不在用户库目录快照里（快照=sys.tables/sys.views 的用户对象），schema
    /// 位在目录里找不到 sys 架构=空列表。修法：①sys/INFORMATION_SCHEMA 常用视图内置清单进
    /// schema 位；②作用域表校验对系统架构放行（FROM sys.objects o 后 o. 的列走服务器
    /// OBJECT_ID 三段式解析——此前"不在目录"直接拦死）。
    /// </summary>
    [TestFixture]
    public class SqlSystemSchemaCompletionTests
    {
        private static SqlCompletionEngine.Context Ctx(string text, int? caret = null)
        {
            return SqlCompletionEngine.Classify(text, caret ?? text.Length);
        }

        [Test]
        public void SchemaMember_SysQualifier_OffersSystemViews()
        {
            var ctx = Ctx("SELECT count(*) FROM sys.");
            Assert.AreEqual("member", ctx.Mode, "sys. 应进 member 位（schema 限定）");
            Assert.AreEqual("sys", ctx.Qualifier, "限定词=sys");
            var items = SqlCompletionEngine.Build(ctx, null, new List<CatalogObject>(), "DemoErp", null, null);
            Assert.IsTrue(items.Any(i => string.Equals(i.Title, "objects", StringComparison.OrdinalIgnoreCase)),
                "sys. 必须给出 sys.objects（目录快照不含系统视图——内置清单补位）");
            Assert.IsTrue(items.Any(i => string.Equals(i.Title, "databases", StringComparison.OrdinalIgnoreCase)),
                "sys.databases 也应在列");
        }

        [Test]
        public void SchemaMember_SysPrefix_RanksExactFirst()
        {
            var ctx = Ctx("SELECT 1 FROM sys.obj");
            var items = SqlCompletionEngine.Build(ctx, null, new List<CatalogObject>(), "DemoErp", null, null);
            int idxObjects = items.FindIndex(i => string.Equals(i.Title, "objects", StringComparison.OrdinalIgnoreCase));
            int idxDatabases = items.FindIndex(i => string.Equals(i.Title, "databases", StringComparison.OrdinalIgnoreCase));
            Assert.GreaterOrEqual(idxObjects, 0, "打 obj 前缀必须给出 sys.objects");
            if (idxDatabases >= 0)
                Assert.Less(idxObjects, idxDatabases, "精确前缀 objects 必须排在模糊命中的 databases 之前（引擎同款模糊排序）");
        }

        [Test]
        public void SchemaMember_InformationSchema_Qualifier()
        {
            var ctx = Ctx("SELECT * FROM INFORMATION_SCHEMA.");
            var items = SqlCompletionEngine.Build(ctx, null, new List<CatalogObject>(), "DemoErp", null, null);
            Assert.IsTrue(items.Any(i => string.Equals(i.Title, "TABLES", StringComparison.OrdinalIgnoreCase)),
                "INFORMATION_SCHEMA. 应给出 TABLES");
            Assert.IsTrue(items.Any(i => string.Equals(i.Title, "COLUMNS", StringComparison.OrdinalIgnoreCase)));
        }

        [Test]
        public void SysObjectsAlias_ColumnsNotBlockedByCatalogMiss()
        {
            // FROM sys.objects o 后打 o. —— 作用域表 sys/objects 不在目录（catalogHit 恒 false）
            // 也不得被拦：列名经 columnsProvider 走服务器解析（OBJECT_ID 三段式）。
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable>
                {
                    new ScopeTable { Alias = "o", Schema = "sys", Name = "objects", Kind = "table" },
                },
            };
            var ctx = Ctx("SELECT o. FROM sys.objects o", 9);   // 光标在 o. 之后（member 位）
            Assert.AreEqual("member", ctx.Mode);
            var items = SqlCompletionEngine.Build(ctx, scope, new List<CatalogObject>(), "DemoErp",
                (d, sch, t) => string.Equals(sch, "sys", StringComparison.OrdinalIgnoreCase) && string.Equals(t, "objects", StringComparison.OrdinalIgnoreCase)
                    ? new List<string> { "object_id", "name", "type" }
                    : null,
                (sch, n) => false);   // 目录永远不命中——旧逻辑在此拦死 sys 别名列补全
            Assert.IsTrue(items.Any(i => string.Equals(i.Title, "object_id", StringComparison.OrdinalIgnoreCase)),
                "sys.objects 别名的列必须出现（系统架构放行，不被目录校验拦死）");
            Assert.IsTrue(items.Any(i => string.Equals(i.Title, "type", StringComparison.OrdinalIgnoreCase)));
        }

        // ── 2026-10-26 用户裁定：查库取真集（不同版本 sys 元数据不同）──

        [Test]
        public void SystemObjects_ServerListWins_BuiltinsDedup()
        {
            // 目录已并入服务端 sys.all_objects 系统对象（版本准确）——schema 位给出服务清单，
            // 内置兜底按名去重（同名不重复出现）。
            var catalog = new List<CatalogObject>
            {
                new CatalogObject { Schema = "dbo", Name = "t_user", Kind = "table" },
                new CatalogObject { Schema = "sys", Name = "objects", Kind = "view" },
                new CatalogObject { Schema = "sys", Name = "dm_exec_sessions_2019_only", Kind = "view" },   // 版本特有——只有服务清单有
            };
            var ctx = Ctx("SELECT 1 FROM sys.");
            var items = SqlCompletionEngine.Build(ctx, null, catalog, "DemoErp", null, null);
            int objectsCount = items.Count(i => string.Equals(i.Title, "objects", StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(1, objectsCount, "服务清单与内置清单同名对象只出现一次（去重合并）");
            Assert.IsTrue(items.Any(i => string.Equals(i.Title, "dm_exec_sessions_2019_only", StringComparison.OrdinalIgnoreCase)),
                "版本特有的系统对象（服务清单）必须在列——内置清单给不了");
        }

        [Test]
        public void SystemObjects_BareNameNotInFromList()
        {
            // sys 视图裸名不得混入 FROM 对象位——须 sys. 限定；用户表不受影响。
            var catalog = new List<CatalogObject>
            {
                new CatalogObject { Schema = "dbo", Name = "t_user", Kind = "table" },
                new CatalogObject { Schema = "sys", Name = "objects", Kind = "view" },
                new CatalogObject { Schema = "sys", Name = "columns", Kind = "view" },
            };
            var ctx = Ctx("SELECT * FROM t");
            Assert.AreEqual("objectAfterFrom", ctx.Mode);
            var items = SqlCompletionEngine.Build(ctx, null, catalog, "DemoErp", null, null);
            Assert.IsFalse(items.Any(i => string.Equals(i.Title, "objects", StringComparison.OrdinalIgnoreCase)),
                "sys.objects 裸名不得出现在 FROM 位（会误导当用户表）");
            Assert.IsFalse(items.Any(i => string.Equals(i.Title, "columns", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(items.Any(i => string.Equals(i.Title, "t_user", StringComparison.OrdinalIgnoreCase)), "用户表照常出现");
        }

        [Test]
        public void SystemKindOf_MapsAllObjectTypes()
        {
            Assert.AreEqual("view", SqlCatalogCache.SystemKindOf("V"));
            Assert.AreEqual("tvf", SqlCatalogCache.SystemKindOf("TF"));
            Assert.AreEqual("tvf", SqlCatalogCache.SystemKindOf("IF"));
            Assert.AreEqual("func", SqlCatalogCache.SystemKindOf("FN"));
            Assert.AreEqual("proc", SqlCatalogCache.SystemKindOf("P"));
            Assert.AreEqual("table", SqlCatalogCache.SystemKindOf("S"));
            Assert.AreEqual("view", SqlCatalogCache.SystemKindOf("ZZ"), "未知类型兜底 view");
        }
    }
}

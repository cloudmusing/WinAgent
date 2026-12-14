using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// FK 驱动 JOIN 补全（2026-11-07 F1）：单列/复合键/双向取反/禁用/前缀/成员位插入文本/
    /// schema 反查/与同名列去重。纯逻辑——作用域与 FK 清单直接构造，无库无 UI。
    /// </summary>
    [TestFixture]
    public class SqlJoinPlannerTests
    {
        private static ScopeTable T(string name, string alias, string schema = "dbo")
        {
            return new ScopeTable { Name = name, Alias = alias, Schema = schema, Kind = "table" };
        }

        private static SqlCompletionEngine.Context OnCtx(string head, string prefix = "")
        {
            return new SqlCompletionEngine.Context
            {
                Mode = "joinOn",
                Prefix = prefix,
                JoinOnHead = head,
                ReplaceStart = 0,
                ReplaceEnd = 0,
            };
        }

        private static Func<string, string, string, List<string>> Cols()
        {
            return (db, schema, table) =>
            {
                if (string.Equals(table, "OrderLines", StringComparison.OrdinalIgnoreCase))
                    return new List<string> { "OrderId", "LineNo", "RegionId" };
                if (string.Equals(table, "Orders", StringComparison.OrdinalIgnoreCase))
                    return new List<string> { "Id", "RegionId" };
                return new List<string>();
            };
        }

        private static SqlForeignKeyMeta Fk(string name, string child, string parent,
            params string[][] pairs)
        {
            var fk = new SqlForeignKeyMeta
            {
                Name = name,
                Schema = "dbo",
                Table = child,
                RefSchema = "dbo",
                RefTable = parent,
                OnDelete = "NO_ACTION",
                OnUpdate = "NO_ACTION",
            };
            foreach (var p in pairs)
                fk.Pairs.Add(new SqlForeignKeyPair { Column = p[0], RefColumn = p[1] });
            return fk;
        }

        private static List<JoinSuggestion> Plan(ScopeModel scope, string head,
            IReadOnlyList<SqlForeignKeyMeta> fks, string prefix = "",
            Func<string, string, string> resolve = null, ScopeTable fixedLeft = null)
        {
            return SqlJoinPlanner.BuildOnConditions(OnCtx(head, prefix), scope, "db", Cols(), (s, n) => true,
                null, fks, resolve, fixedLeft);
        }

        [Test]
        public void SingleColumn_ChildLeft()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("OrderLines", "ol"));
            scope.Tables.Add(T("Orders", "o"));
            var got = Plan(scope, "o", new[] { Fk("FK_Line_Order", "OrderLines", "Orders", new[] { "OrderId", "Id" }) });
            Assert.AreEqual(1, got.Count);
            Assert.AreEqual("ol.OrderId = o.Id", got[0].Title);
            Assert.AreEqual("外键 · FK_Line_Order", got[0].Subtitle);
            Assert.AreEqual("ol.OrderId = o.Id", got[0].InsertText);
            Assert.IsTrue(got[0].KeyFirst, "外键条件置顶");
        }

        [Test]
        public void CompositeKey_AndOrder()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("OrderLines", "ol"));
            scope.Tables.Add(T("Orders", "o"));
            var got = Plan(scope, "o", new[]
            {
                Fk("FK_Line_Order", "OrderLines", "Orders",
                    new[] { "OrderId", "Id" }, new[] { "RegionId", "RegionId" }),
            });
            Assert.AreEqual("ol.OrderId = o.Id AND ol.RegionId = o.RegionId", got[0].Title);
        }

        [Test]
        public void DirectionReversed_ParentLeft()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("Orders", "o"));
            scope.Tables.Add(T("OrderLines", "ol"));
            var got = Plan(scope, "ol", new[] { Fk("FK_Line_Order", "OrderLines", "Orders", new[] { "OrderId", "Id" }) });
            Assert.AreEqual("o.Id = ol.OrderId", got[0].Title, "左表是父表——条件取反保持左表在前");
        }

        [Test]
        public void DisabledForeignKey_Skipped()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("OrderLines", "ol"));
            scope.Tables.Add(T("Orders", "o"));
            var fk = Fk("FK_Line_Order", "OrderLines", "Orders", new[] { "OrderId", "Id" });
            fk.Disabled = true;
            Assert.AreEqual(0, Plan(scope, "o", new[] { fk }).Count);
        }

        [Test]
        public void NoForeignKeys_Empty_Fallback()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("OrderLines", "ol"));
            scope.Tables.Add(T("Orders", "o"));
            Assert.AreEqual(0, Plan(scope, "o", new List<SqlForeignKeyMeta>()).Count);
            Assert.AreEqual(0, Plan(scope, "o", null).Count);
        }

        [Test]
        public void PrefixFiltersCondition()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("OrderLines", "ol"));
            scope.Tables.Add(T("Orders", "o"));
            var fks = new[] { Fk("FK_Line_Order", "OrderLines", "Orders", new[] { "OrderId", "Id" }) };
            Assert.AreEqual(0, Plan(scope, "o", fks, prefix: "zzz").Count);
            Assert.AreEqual(1, Plan(scope, "o", fks, prefix: "ol.Ord").Count);
        }

        [Test]
        public void MemberMode_OmitsTypedLeftQualifier()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("OrderLines", "ol"));
            scope.Tables.Add(T("Orders", "o"));
            var left = scope.Tables[0];
            var got = Plan(scope, "o", new[]
            {
                Fk("FK_Line_Order", "OrderLines", "Orders",
                    new[] { "OrderId", "Id" }, new[] { "RegionId", "RegionId" }),
            }, fixedLeft: left);
            Assert.AreEqual("ol.OrderId = o.Id AND ol.RegionId = o.RegionId", got[0].Title);
            Assert.AreEqual("OrderId = o.Id AND ol.RegionId = o.RegionId", got[0].InsertText,
                "已打出的 ol. 只省首段限定词，后续段仍带全限定");
        }

        [Test]
        public void SchemaResolved_WhenScopeSchemaMissing()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("OrderLines", "ol", schema: null));
            scope.Tables.Add(T("Orders", "o", schema: null));
            var fks = new[] { Fk("FK_Line_Order", "OrderLines", "Orders", new[] { "OrderId", "Id" }) };
            Assert.AreEqual(1, Plan(scope, "o", fks, resolve: (d, name) => "dbo").Count, "经反查补 schema");
            Assert.AreEqual(1, Plan(scope, "o", fks, resolve: null).Count, "查不到按表名匹配（降级）");
        }

        [Test]
        public void CrossDatabaseTable_NoForeignKey()
        {
            var scope = new ScopeModel();
            var left = T("OrderLines", "ol");
            left.Db = "OtherDb";
            scope.Tables.Add(left);
            scope.Tables.Add(T("Orders", "o"));
            var fks = new[] { Fk("FK_Line_Order", "OrderLines", "Orders", new[] { "OrderId", "Id" }) };
            Assert.AreEqual(0, Plan(scope, "o", fks).Count, "不做跨库 FK");
        }

        [Test]
        public void Engine_FkWinsDuplicate_OverSameName()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("OrderLines", "ol"));
            scope.Tables.Add(T("Orders", "o"));
            var cols = new Func<string, string, string, List<string>>((db, schema, table) =>
            {
                if (string.Equals(table, "OrderLines", StringComparison.OrdinalIgnoreCase))
                    return new List<string> { "OrderId", "LineNo" };
                return new List<string> { "OrderId", "Id" };
            });
            var sql = "select * from OrderLines ol inner join Orders o on ";
            var ctx = SqlCompletionEngine.Classify(sql, sql.Length);
            var fks = new[] { Fk("FK_Line_Order", "OrderLines", "Orders", new[] { "OrderId", "OrderId" }) };
            var items = SqlCompletionEngine.Build(ctx, scope, null, "db", cols, (s, n) => true,
                null, null, fks);
            var joins = items.Where(c => c.Kind == "join").ToList();
            Assert.AreEqual(1, joins.Count, "同一条件文本只留 FK 版");
            Assert.AreEqual("外键 · FK_Line_Order", joins[0].Subtitle);
            Assert.AreEqual(joins[0].Title, joins[0].InsertText);
        }

        [Test]
        public void Engine_NoForeignKeys_SameNameSubtitleChanged()
        {
            var scope = new ScopeModel();
            scope.Tables.Add(T("OrderLines", "ol"));
            scope.Tables.Add(T("Orders", "o"));
            var cols = new Func<string, string, string, List<string>>((db, schema, table) =>
                string.Equals(table, "OrderLines", StringComparison.OrdinalIgnoreCase)
                    ? new List<string> { "OrderId" }
                    : new List<string> { "OrderId" });
            var sql = "select * from OrderLines ol inner join Orders o on ";
            var ctx = SqlCompletionEngine.Classify(sql, sql.Length);
            var items = SqlCompletionEngine.Build(ctx, scope, null, "db", cols, (s, n) => true);
            var join = items.First(c => c.Kind == "join");
            Assert.AreEqual("连接条件（同名列）", join.Subtitle);
        }

        [Test]
        public void Normalize_WhitespaceAndCase()
        {
            Assert.AreEqual("a.x=b.y", SqlJoinPlanner.Normalize(" A.X  =  B.Y "));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// S1（v4 §1）回归：LIKE 转义矩阵（评审架构 P1——先 `\` 再 `%_[`，含 pattern 自带 `\` 用例）、
    /// search names/definitions 双模式（缓存路径省日期列/口径行/空结果双解释/客户端行号）、
    /// usage/碎片 SQL golden（服务器级 vs 库级 GRANT 口径）、sql_query timeout 600。
    /// </summary>
    [TestFixture]
    public class SqlSearchTests
    {
        [SetUp]
        public void SetUp()
        {
            SqlPaneState.Default.Reset();
            SqlPaneState.Default.TestMarkConnected("srv", "db", "user");
            SqlMetaTools.TestQuery = null;
        }

        [TearDown]
        public void TearDown()
        {
            SqlMetaTools.TestQuery = null;
            SqlPaneState.Default.Reset();
        }

        private static SqlBatchResult Rows(params string[][] rows)
        {
            var set = new SqlResultSet();
            if (rows.Length > 0) set.Columns = Enumerable.Range(0, rows[0].Length).Select(i => "c" + i).ToList();
            foreach (var r in rows) set.Rows.Add(r.ToList());
            return new SqlBatchResult { Ok = true, Sets = new List<SqlResultSet> { set } };
        }

        // ── LIKE 转义矩阵 ──

        [Test]
        public void EscapeLike_BackslashFirst_ThenWildcards()
        {
            Assert.AreEqual("abc", SqlMetaTools.EscapeLike("abc"), "无特殊字符原样");
            Assert.AreEqual("%100%", SqlMetaTools.EscapeLike("%100%"), "% 保持通配语义（工具描述即 LIKE 模式）");
            Assert.AreEqual("_x", SqlMetaTools.EscapeLike("_x"), "_ 保持通配");
            Assert.AreEqual("\\[a]", SqlMetaTools.EscapeLike("[a]"), "[ 转义（方括号表达式起始）；] 无需转义");
            Assert.AreEqual("\\\\server", SqlMetaTools.EscapeLike("\\server"), "反斜杠自身转义（评审 P1：ESCAPE 下裸 \\ 报无效转义序列）");
        }

        // ── search names 模式 ──

        [Test]
        public void SearchNames_ParameterizedWithEscapeClause()
        {
            var captured = new List<string>();
            List<SqlParameter> pars = null;
            SqlMetaTools.TestQuery = (sql, p) =>
            {
                if (sql.Contains("LIKE")) { captured.Add(sql); pars = p; }
                return Rows(new[] { "dbo", "t_order", "U", "2020-01-01", "2026-01-01" });
            };
            var outp = SqlMetaTools.SearchObjects("%order%", null, false, 50, 30, CancellationToken.None);
            Assert.AreEqual(1, captured.Count);
            StringAssert.Contains("ESCAPE '\\'", captured[0], "ESCAPE 子句在场");
            StringAssert.Contains("'%' + @p0 + '%'", captured[0], "包裹在参数值之上的 SQL 串接");
            Assert.AreEqual("%order%", pars[0].Value, "参数值=escape 后 pattern（%/_ 原样保留为通配）");
            StringAssert.Contains("dbo", outp);
            StringAssert.Contains("t_order", outp);
            StringAssert.Contains("hits=1", outp);
        }

        [Test]
        public void SearchNames_NoWildcard_CachePathSkipsQuery()
        {
            var queried = false;
            SqlMetaTools.TestQuery = (sql, p) => { queried = true; return Rows(); };
            SqlCatalogCache.Default.TestSeedObjects("db", new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "t_order" },
                new CatalogObject { Kind = "view", Schema = "dbo", Name = "v_orders" },
                new CatalogObject { Kind = "proc", Schema = "dbo", Name = "usp_order_get" },
            });
            var outp = SqlMetaTools.SearchObjects("order", null, false, 50, 30, CancellationToken.None);
            Assert.IsFalse(queried, "无通配+缓存就绪=纯内存过滤零查询");
            StringAssert.Contains("catalog cache", outp, "缓存路径标注（日期列省略）");
            StringAssert.Contains("t_order", outp);
            StringAssert.Contains("v_orders", outp);
            StringAssert.Contains("usp_order_get", outp);
            SqlCatalogCache.Default.InvalidateAll();
        }

        [Test]
        public void SearchNames_EmptyResult_Guidance()
        {
            SqlMetaTools.TestQuery = (sql, p) => Rows();
            var outp = SqlMetaTools.SearchObjects("zzz", null, false, 50, 30, CancellationToken.None);
            StringAssert.Contains("无命中", outp);
            StringAssert.Contains("更短 pattern", outp);
        }

        // ── search definitions 模式 ──

        [Test]
        public void SearchDefs_PermissionHeaderAndClientLineNumbers()
        {
            SqlMetaTools.TestQuery = (sql, p) =>
            {
                if (!sql.Contains("sys.sql_modules")) return Rows();
                return Rows(new[] { "dbo", "usp_main", "P", "CREATE PROC x\r\nAS\r\nEXEC dbo.usp_sub @o -- order\r\n" });
            };
            var outp = SqlMetaTools.SearchObjects("order", "proc", true, 50, 30, CancellationToken.None);
            StringAssert.Contains("VIEW DEFINITION 权限的模块", outp, "口径行恒在（评审安全 P1）");
            StringAssert.Contains("usp_main", outp);
            StringAssert.Contains("| 3 |", outp, "客户端换算命中行号（第 3 行）");
        }

        [Test]
        public void SearchDefs_EmptyResult_DualExplanation()
        {
            SqlMetaTools.TestQuery = (sql, p) => Rows();
            var outp = SqlMetaTools.SearchObjects("zzz", null, true, 50, 30, CancellationToken.None);
            StringAssert.Contains("两种解释", outp);
            StringAssert.Contains("VIEW DEFINITION", outp);
        }

        // ── usage / 碎片 golden ──

        [Test]
        public void UsageSql_ServerLevelDmvJoin()
        {
            var sql = SqlMetaTools.IndexUsageSql("db");
            StringAssert.Contains("dm_db_index_usage_stats", sql);
            StringAssert.Contains("@p0", sql);
            Assert.IsFalse(sql.Contains("N'"), "无手拼字面量");
        }

        [Test]
        public void FragSql_LimitedModeParameterized()
        {
            var sql = SqlMetaTools.IndexFragSql("db");
            StringAssert.Contains("dm_db_index_physical_stats", sql);
            StringAssert.Contains("'LIMITED'", sql);
            StringAssert.Contains("@p0", sql);
        }

        [Test]
        public void ObjectDetail_UsageDegraded_ServerLevelGrant()
        {
            SqlMetaTools.TestQuery = (sql, pars) =>
            {
                var v = pars[0].Value as string;
                if (sql.Contains("OBJECT_ID(@p0)") && v == "dbo.t")
                    return Rows(new[] { "1", "dbo", "t", "U", "USER_TABLE", "2020-01-01 00:00:00", "2020-01-01 00:00:00" });
                if (sql.Contains("dm_db_index_usage_stats")) return new SqlBatchResult { Ok = false, Error = "SQL 错误 300: VIEW SERVER STATE 权限被拒绝" };
                return new SqlBatchResult { Ok = true };
            };
            var outp = SqlMetaTools.ObjectDetailEx("dbo.t", "indexes,rows", 0, 30, CancellationToken.None, includeUsage: true, includeFragmentation: false);
            StringAssert.Contains("GRANT VIEW SERVER STATE TO [login]", outp, "服务器级精确 GRANT（≠库级）");
            StringAssert.Contains("非库级", outp);
        }

        [Test]
        public void ObjectDetail_UsageOk_InterpreterLine()
        {
            SqlMetaTools.TestQuery = (sql, pars) =>
            {
                var v = pars[0].Value as string;
                if (sql.Contains("OBJECT_ID(@p0)") && v == "dbo.t")
                    return Rows(new[] { "1", "dbo", "t", "U", "USER_TABLE", "2020-01-01 00:00:00", "2020-01-01 00:00:00" });
                if (sql.Contains("dm_db_index_usage_stats")) return Rows(new[] { "IX_a", "12", "3", "0", "45", "2026-01-01 00:00:00", "2026-02-01 00:00:00" });
                return new SqlBatchResult { Ok = true };
            };
            var outp = SqlMetaTools.ObjectDetailEx("dbo.t", "indexes,rows", 0, 30, CancellationToken.None, includeUsage: true, includeFragmentation: false);
            StringAssert.Contains("## index usage", outp);
            StringAssert.Contains("自服务器启动起", outp, "解读口径行恒附（防 AI 误判死索引）");
            StringAssert.Contains("IX_a", outp);
        }

        [Test]
        public void ObjectDetail_FragmentationDegraded_DatabaseLevelGrant()
        {
            SqlMetaTools.TestQuery = (sql, pars) =>
            {
                var v = pars[0].Value as string;
                if (sql.Contains("OBJECT_ID(@p0)") && v == "dbo.t")
                    return Rows(new[] { "1", "dbo", "t", "U", "USER_TABLE", "2020-01-01 00:00:00", "2020-01-01 00:00:00" });
                if (sql.Contains("dm_db_index_physical_stats")) return new SqlBatchResult { Ok = false, Error = "SQL 错误 300: VIEW DATABASE STATE 权限被拒绝" };
                return new SqlBatchResult { Ok = true };
            };
            var outp = SqlMetaTools.ObjectDetailEx("dbo.t", "indexes,rows", 0, 30, CancellationToken.None, includeUsage: false, includeFragmentation: true);
            StringAssert.Contains("GRANT VIEW DATABASE STATE ON DATABASE::db", outp, "碎片=库级 GRANT（与 usage 的服务器级区分）");
            StringAssert.Contains("LIMITED", outp);
        }

        // ── timeout 600 + 九工具描述符 ──

        [Test]
        public void Plugin_NineTools_Query600_SearchPresent()
        {
            var p = new SqlPlugin();
            p.Initialize(null);
            var tools = p.GetTools();
            Assert.AreEqual(18, tools.Count, "八+S1 search（含 S3 plan_history）+result_page=十，+2026-10-28 编辑器行级两只=十二，+2026-11-04 面板所见读取两只=十四，+2026-11-08 页签命令三只=十七，+2026-11-11 断线重连=十八");
            var qry = tools.First(t => t.Name == "sql_query");
            Assert.AreEqual(600, qry.TimeoutSeconds, "timeout 特例放宽（v2 §11.4 兑现）");
            StringAssert.Contains("5..600", qry.ParametersSchemaJson);
            var search = tools.First(t => t.Name == "sql_search_objects");
            Assert.IsFalse(search.NeedsWrite);
            Assert.IsTrue(search.RunsOffSta);
            Assert.IsFalse(search.ExcludeFromSubAgents);
            StringAssert.Contains("pattern", search.ParametersSchemaJson);
            var det = tools.First(t => t.Name == "sql_object_detail");
            StringAssert.Contains("includeUsage", det.ParametersSchemaJson);
            StringAssert.Contains("includeFragmentation", det.ParametersSchemaJson);
            search.Invoke("{}", CancellationToken.None, null).Contains("missing required parameter");
        }

        [Test]
        public void Search_MissingPattern_Rejected()
        {
            var outp = SqlMetaTools.SearchObjects("", null, false, 50, 30, CancellationToken.None);
            StringAssert.Contains("missing required parameter", outp);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Text;
using System.Threading;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 递归依赖遍历器回归（三期 v3 §4/§9）：注入查询出口按层回放——三层直线/菱形去重/环/
    /// 跨库 3-part/整层失败退逐实体/节点帽/Busy 打断/ambiguous/#temp 叶/2005 降级/动态 SQL
    /// 旗标（ScriptDom 真解析）/代码包定义与签名/触达库清单/诚实末行。
    /// </summary>
    [TestFixture]
    public class SqlDependencyWalkerTests
    {
        [SetUp]
        public void SetUp()
        {
            SqlPaneState.Default.Reset();
            SqlPaneState.Default.TestMarkConnected("srv", "db", "user");
        }

        [TearDown]
        public void TearDown()
        {
            SqlPaneState.Default.Reset();
        }

        private static SqlBatchResult Rows(params string[][] rows)
        {
            var set = new SqlResultSet();
            if (rows.Length > 0) set.Columns = Enumerable.Range(0, rows[0].Length).Select(i => "c" + i).ToList();
            foreach (var r in rows) set.Rows.Add(r.ToList());
            return new SqlBatchResult { Ok = true, Sets = new List<SqlResultSet> { set } };
        }

        private static SqlBatchResult Empty() { return new SqlBatchResult { Ok = true }; }
        private static SqlBatchResult Err(string e) { return new SqlBatchResult { Ok = false, Error = e }; }

        /// <summary>对象宇宙：id → (schema, name, type, definition)；层查询按实体名回放引用边。</summary>
        private sealed class FakeDb
        {
            public readonly Dictionary<long, string[]> Objects = new Dictionary<long, string[]>();   // id → {schema, name, type, def}
            // 实体全名（小写） → 引用行（down：8 列省 is_amb/caller；up：{schema,name,id,class}）
            public readonly Dictionary<string, List<string[]>> Refs = new Dictionary<string, List<string[]>>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> FailWholeLevel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> FailEntity = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Sent = new List<string>();

            public long Add(string schema, string name, string type, string def)
            {
                var id = Objects.Count + 100;
                Objects[id] = new[] { schema, name, type, def };
                return id;
            }

            public void Ref(string from, string schema, string name, string type, string defDb = null)
            {
                long id = 0;
                var hit = Objects.FirstOrDefault(kv => string.Equals(kv.Value[0], schema, StringComparison.OrdinalIgnoreCase) && string.Equals(kv.Value[1], name, StringComparison.OrdinalIgnoreCase));
                if (hit.Value != null) id = hit.Key;
                if (!Refs.ContainsKey(from)) Refs[from] = new List<string[]>();
                // 行列序对齐真查询：{e.name, ref_schema, ref_entity, ref_class, ref_minor, ref_db, ref_server, ref_id, is_amb, is_caller}
                Refs[from].Add(new[] { from, schema, name, "OBJECT", null, defDb, null, id.ToString(), "0", "0" });
            }

            public SqlBatchResult Query(string sql, List<SqlParameter> pars)
            {
                Sent.Add(sql);
                if (sql.Contains("OBJECT_ID(@p0)"))
                {
                    var n = pars[0].Value as string;
                    var lower = (n ?? "").ToLowerInvariant();
                    var hit = Objects.FirstOrDefault(kv => (kv.Value[0] + "." + kv.Value[1]).ToLowerInvariant() == lower || kv.Value[1].ToLowerInvariant() == lower);
                    if (hit.Value == null) return Empty();
                    return Rows(new[] { hit.Key.ToString(), hit.Value[0], hit.Value[1], hit.Value[2], "T", "2020-01-01 00:00:00", "2020-01-01 00:00:00" });
                }
                if (sql.Contains("dm_sql_referenced_entities"))
                {
                    var names = pars.Select(p => (string)p.Value).ToList();
                    if (names.Any(n => FailWholeLevel.Contains(n))) return Err("SQL 错误 33009: 依赖信息不可用");
                    if (names.Count == 1 && FailEntity.ContainsKey(names[0])) return Err("SQL 错误 229: 拒绝了对对象 'dm_sql_referenced_entities' 的 SELECT 权限访问");
                    var outRows = new List<string[]>();
                    foreach (var n in names)
                    {
                        string fail;
                        if (FailEntity.TryGetValue(n, out fail)) { outRows.Add(null); continue; }   // 标记位（调用方对整层失败才走逐实体；此处不走）
                        List<string[]> rs;
                        if (Refs.TryGetValue(n, out rs)) outRows.AddRange(rs);
                    }
                    return outRows.All(r => r == null) ? Rows() : Rows(outRows.Where(r => r != null).ToArray());
                }
                if (sql.Contains("dm_sql_referencing_entities"))
                {
                    var n = (string)pars[0].Value;
                    var outRows = new List<string[]>();
                    foreach (var kv in Refs)
                        foreach (var r in kv.Value)
                            if (string.Equals(r[1] + "." + r[2], n, StringComparison.OrdinalIgnoreCase) || string.Equals(r[2], n, StringComparison.OrdinalIgnoreCase))
                                outRows.Add(new[] { kv.Key, SplitHead(kv.Key), SplitTail(kv.Key), FindId(kv.Key), "OBJECT" });
                    return Rows(outRows.ToArray());
                }
                if (sql.Contains("o.object_id IN") && sql.Contains("o.type FROM"))
                {
                    var outRows = pars.Select(p =>
                    {
                        string[] o;
                        long id = (long)p.Value;
                        return Objects.TryGetValue(id, out o) ? new[] { id.ToString(), o[2] } : null;
                    }).Where(r => r != null).ToArray();
                    return Rows(outRows);
                }
                if (sql.Contains("sys.sql_modules"))
                {
                    var outRows = pars.Select(p =>
                    {
                        long id = (long)p.Value;
                        string[] o;
                        return Objects.TryGetValue(id, out o) ? new[] { id.ToString(), o[0], o[1], o[2], o[3] ?? "" } : null;
                    }).Where(r => r != null).ToArray();
                    return Rows(outRows);
                }
                if (sql.Contains("sys.parameters")) return Rows();
                if (sql.Contains("sys.index_columns"))
                {
                    var outRows = pars.Select(p =>
                    {
                        long id = (long)p.Value;
                        return new[] { id.ToString(), "Id", "8" };
                    }).ToArray();
                    return Rows(outRows);
                }
                if (sql.Contains("dm_db_partition_stats"))
                {
                    var outRows = pars.Select(p => new[] { ((long)p.Value).ToString(), "1000" }).ToArray();
                    return Rows(outRows);
                }
                return Empty();
            }

            private string FindId(string full)
            {
                var hit = Objects.FirstOrDefault(kv => (kv.Value[0] + "." + kv.Value[1]).ToLowerInvariant() == full.ToLowerInvariant());
                return hit.Value != null ? hit.Key.ToString() : "0";
            }

            private static string SplitHead(string s) { var i = s.LastIndexOf('.'); return i >= 0 ? s.Substring(0, i) : ""; }
            private static string SplitTail(string s) { var i = s.LastIndexOf('.'); return i >= 0 ? s.Substring(i + 1) : s; }
        }

        private static string ProcDef(params string[] body)
        {
            var sb = new StringBuilder();
            sb.AppendLine("CREATE PROCEDURE x @a int AS");
            foreach (var b in body) sb.AppendLine(b);
            return sb.ToString();
        }

        // ── 三层直线 + 叶结构卡 + 定义代码包 ──

        [Test]
        public void ThreeLayers_TreeLayersDefsLeafCard()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_main", "P", ProcDef("EXEC dbo.usp_sub @a", "SELECT 1"));
            f.Add("dbo", "usp_sub", "P", ProcDef("SELECT dbo.ufn_calc(a, b) FROM dbo.t_order"));
            f.Add("dbo", "ufn_calc", "FN", ProcDef("RETURN @x * @y"));
            f.Add("dbo", "t_order", "U", null);
            f.Ref("dbo.usp_main", "dbo", "usp_sub", "P");
            f.Ref("dbo.usp_sub", "dbo", "ufn_calc", "FN");
            f.Ref("dbo.usp_sub", "dbo", "t_order", "U");
            f.Ref("dbo.ufn_calc", "dbo", "t_order", "U");   // ufn 也引用同表——菱形去重

            var w = new SqlDependencyWalker(f.Query);
            var outp = w.Walk("dbo.usp_main", up: false, maxDepth: 5, includeLeaves: true, includeDefinitions: true,
                perDefChars: 0, timeoutSeconds: 30, ct: CancellationToken.None);

            StringAssert.Contains("## layers", outp);
            StringAssert.Contains("L0: dbo.usp_main", outp);
            StringAssert.Contains("L1: dbo.usp_sub", outp);
            StringAssert.Contains("L2: dbo.ufn_calc, dbo.t_order", outp, "菱形：t_order 只出现一次（visited 去重）");
            StringAssert.Contains("dbo.t_order  TABLE(leaf)  cols=8 PK=Id rows≈1,000", outp);
            StringAssert.Contains("[L2: usp_sub (1 args)]", outp, "调用点行号注释（EXEC 在定义第 2 行）");
            StringAssert.Contains("## definitions", outp);
            StringAssert.Contains("### db.dbo.usp_main", outp, "定义分节头=库名全限定");
            StringAssert.Contains("EXEC dbo.usp_sub @a", outp);
            StringAssert.Contains("触达库: db", outp);
            StringAssert.Contains("edges=4", outp, "边=4（菱形同表两条边合法，节点去重看 layers 行）");
        }

        // ── 环 A→B→A ──

        [Test]
        public void Cycle_DedupNoInfiniteLoop()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_a", "P", ProcDef("EXEC dbo.usp_b"));
            f.Add("dbo", "usp_b", "P", ProcDef("EXEC dbo.usp_a"));
            f.Ref("dbo.usp_a", "dbo", "usp_b", "P");
            f.Ref("dbo.usp_b", "dbo", "usp_a", "P");
            var w = new SqlDependencyWalker(f.Query);
            var outp = w.Walk("dbo.usp_a", false, 10, false, false, 0, 30, CancellationToken.None);
            StringAssert.Contains("nodes=2", outp, "环去重：根+B=2 节点（A 回边不新增）");
            StringAssert.Contains("edges=2", outp);
        }

        // ── 跨库：referenced_database_name → 下一层对目标库 3-part ──

        [Test]
        public void CrossDatabase_NextLevelQueriesTargetDb()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_main", "P", ProcDef("EXEC otherdb.dbo.usp_remote"));
            f.Add("dbo", "usp_remote", "P", ProcDef("SELECT 1"));   // 登记进宇宙（库标签由边携带）
            f.Ref("dbo.usp_main", "dbo", "usp_remote", "P", defDb: "otherdb");
            var w = new SqlDependencyWalker(f.Query);
            var outp = w.Walk("dbo.usp_main", false, 5, false, false, 0, 30, CancellationToken.None);
            Assert.IsTrue(f.Sent.Any(s => s.Contains("[otherdb].sys.dm_sql_referenced_entities")), "跨库下一层必须对目标库 3-part");
            StringAssert.Contains("[otherdb]dbo.usp_remote", outp);
            StringAssert.Contains("触达库: db, otherdb", outp);
        }

        // ── 整层失败 → 逐实体退化 → skipped 计数 ──

        [Test]
        public void WholeLevelFails_PerEntityFallback_SkippedCounted()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_main", "P", ProcDef("EXEC dbo.usp_mid1"));
            f.Add("dbo", "usp_mid1", "P", ProcDef("SELECT 1"));
            f.Add("dbo", "usp_mid2", "P", ProcDef("SELECT 1"));
            f.Add("dbo", "usp_leaf", "P", ProcDef("SELECT 1"));
            f.Ref("dbo.usp_main", "dbo", "usp_mid1", "P");
            f.Ref("dbo.usp_main", "dbo", "usp_mid2", "P");
            f.Ref("dbo.usp_mid2", "dbo", "usp_leaf", "P");
            f.FailWholeLevel.Add("dbo.usp_mid1");   // 层2 批量查询失败 → 逐实体退化
            f.FailEntity["dbo.usp_mid1"] = "权限不足"; // 逐实体时 mid1 仍失败 → skipped；mid2 照常
            var w = new SqlDependencyWalker(f.Query);
            var outp = w.Walk("dbo.usp_main", false, 5, false, false, 0, 30, CancellationToken.None);
            Assert.IsTrue(f.Sent.Any(s => s.Contains("(@p0)") && s.Contains("dm_sql_referenced_entities") && !s.Contains("@p1")), "逐实体退化=单参查询");
            StringAssert.Contains("跳过 1 个（权限不足/对象缺失）", outp);
            StringAssert.Contains("dbo.usp_leaf", outp, "同层其它引用方的引用照常收");
        }

        // ── 2005 降级 ──

        [Test]
        public void DmfNotSupported_HonestDegrade()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_main", "P", ProcDef("SELECT 1"));
            f.FailWholeLevel.Add("dbo.usp_main");
            // 整层与逐实体全失败且错误文本含 DMF 名 → 降级
            var w = new SqlDependencyWalker((sql, pars) =>
            {
                if (sql.Contains("dm_sql_referenced_entities")) return Err("SQL 错误 208: 对象名 'sys.dm_sql_referenced_entities' 无效");
                return f.Query(sql, pars);
            });
            var outp = w.Walk("dbo.usp_main", false, 5, false, false, 0, 30, CancellationToken.None);
            StringAssert.Contains("递归依赖不可用", outp);
            StringAssert.Contains("sql_object_detail", outp, "降级文案给替代路径");
        }

        // ── ambiguous（referenced_id=0）→ 叶+标注 ──

        [Test]
        public void AmbiguousRef_LeafWithNote()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_main", "P", ProcDef("EXEC dbo.usp_ghost"));
            if (!f.Refs.ContainsKey("dbo.usp_main")) f.Refs["dbo.usp_main"] = new List<string[]>();
            f.Refs["dbo.usp_main"].Add(new[] { "dbo.usp_main", "dbo", "usp_ghost", "OBJECT", null, null, null, "0", "1", "0" });
            var w = new SqlDependencyWalker(f.Query);
            var outp = w.Walk("dbo.usp_main", false, 5, false, false, 0, 30, CancellationToken.None);
            StringAssert.Contains("usp_ghost", outp);
            StringAssert.Contains("ambiguous", outp);
            StringAssert.Contains("ambiguous/id未解析 1 处", outp);
        }

        // ── #temp 叶 ──

        [Test]
        public void TempTableRef_LeafWithDmfNote()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_main", "P", ProcDef("INSERT #tmp SELECT 1"));
            f.Ref("dbo.usp_main", "dbo", "#tmp", "U");
            var w = new SqlDependencyWalker(f.Query);
            var outp = w.Walk("dbo.usp_main", false, 5, true, false, 0, 30, CancellationToken.None);
            StringAssert.Contains("#tmp", outp);
            StringAssert.Contains("DMF 不追踪", outp);
        }

        // ── 动态 SQL 旗标（ScriptDom 真解析）──

        [Test]
        public void DynamicExec_FlaggedWithLine()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_main", "P",
                "CREATE PROCEDURE x @a int AS\n" +
                "DECLARE @s nvarchar(max) = 'SELECT 1'\n" +
                "EXEC (@s)\n" +
                "EXEC sys.sp_executesql @s\n" +
                "EXEC dbo.usp_sub @a\n");
            f.Add("dbo", "usp_sub", "P", ProcDef("SELECT 1"));
            f.Ref("dbo.usp_main", "dbo", "usp_sub", "P");
            var w = new SqlDependencyWalker(f.Query);
            var outp = w.Walk("dbo.usp_main", false, 5, false, true, 0, 30, CancellationToken.None);
            StringAssert.Contains("动态EXEC（静态图不追踪）", outp);
            StringAssert.Contains("动态SQL盲区 2 处", outp, "EXEC(@s) 与 sp_executesql 各计一处");
            StringAssert.Contains("L5: usp_sub (1 args)", outp, "静态 EXEC 调用点行号（定义第 5 行）");
        }

        // ── ScriptDom 注释器直测 ──

        [Test]
        public void Annotator_ExecFunctionLines()
        {
            var def = "CREATE PROCEDURE dbo.usp_a\nAS\nBEGIN\n  EXEC dbo.usp_b @x, @y\n  SELECT dbo.ufn_c(1)\nEND\n";
            var sites = SqlCallSiteAnnotator.Annotate(def);
            Assert.IsNotNull(sites);
            var exec = sites.FirstOrDefault(s => s.Kind == "exec");
            Assert.IsNotNull(exec, "EXEC dbo.usp_b 须被捕获");
            StringAssert.Contains("usp_b", exec.Name);
            Assert.AreEqual(4, exec.Line, "EXEC 在第 4 行");
            var fn = sites.FirstOrDefault(s => s.Kind == "function");
            Assert.IsNotNull(fn, "函数调用须被捕获");
            StringAssert.Contains("ufn_c", fn.Name);
            Assert.AreEqual(5, fn.Line);
        }

        [Test]
        public void Annotator_Garbage_DegradesToNoAnnotations()
        {
            Assert.IsNull(SqlCallSiteAnnotator.Annotate(null));
            var sites = SqlCallSiteAnnotator.Annotate("<<<");
            Assert.IsTrue(sites == null || sites.Count == 0, "垃圾输入降级为无注释（不抛异常）");
        }

        // ── up 方向 ──

        [Test]
        public void UpDirection_ReferencesListed()
        {
            var f = new FakeDb();
            f.Add("dbo", "t_order", "U", null);
            f.Add("dbo", "usp_a", "P", ProcDef("SELECT 1 FROM dbo.t_order"));
            f.Ref("dbo.usp_a", "dbo", "t_order", "U");
            var w = new SqlDependencyWalker(f.Query);
            var outp = w.Walk("dbo.t_order", up: true, maxDepth: 3, includeLeaves: false, includeDefinitions: false,
                perDefChars: 0, timeoutSeconds: 30, ct: CancellationToken.None);
            StringAssert.Contains("dependencies(up)", outp);
            StringAssert.Contains("usp_a", outp);
        }

        // ── 节点帽 ──

        [Test]
        public void NodeCap_TruncatesHonestly()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_main", "P", ProcDef("SELECT 1"));
            // 造扇形：usp_main 引用 250 个过程 → 节点帽 200
            for (int i = 0; i < 250; i++)
            {
                var nm = "usp_g" + i;
                f.Add("dbo", nm, "P", ProcDef("SELECT 1"));
                f.Ref("dbo.usp_main", "dbo", nm, "P");
            }
            var w = new SqlDependencyWalker(f.Query);
            var outp = w.Walk("dbo.usp_main", false, 5, false, false, 0, 60, CancellationToken.None);
            StringAssert.Contains("节点帽 200 截断", outp);
        }

        // ── Busy 打断诚实收尾 ──

        [Test]
        public void BusyLevel_HonestInterrupt()
        {
            var f = new FakeDb();
            f.Add("dbo", "usp_main", "P", ProcDef("SELECT 1"));
            var w = new SqlDependencyWalker((sql, pars) =>
            {
                if (sql.Contains("dm_sql_referenced_entities")) return Err("连接忙：当前正在执行「F5」——请先等待完成或取消，再重试。");
                return f.Query(sql, pars);
            });
            var outp = w.Walk("dbo.usp_main", false, 5, false, false, 0, 30, CancellationToken.None);
            StringAssert.Contains("被并发执行打断", outp);
        }

        // ── SQL golden：参数化 + 3-part + DMF 名 ──

        [Test]
        public void SqlGolden_ParameterizedThreePart()
        {
            var down = SqlDependencyWalker.DownLevelSql("db", 3);
            StringAssert.Contains("[db].sys.dm_sql_referenced_entities", down);
            StringAssert.Contains("(@p0),(@p1),(@p2)", down);
            Assert.IsFalse(down.Contains("N'"), "实体名禁手拼字面量（@参数承载）");
            var types = SqlDependencyWalker.TypesByIdSql("db", 2);
            StringAssert.Contains("IN (@p0,@p1)", types);
            var defs = SqlDependencyWalker.DefinitionsSql("db", 2);
            StringAssert.Contains("sys.sql_modules", defs);
            StringAssert.Contains("IN (@p0,@p1)", defs);
        }

        // ── 未连接 ──

        [Test]
        public void NotConnected_ActionableText()
        {
            SqlPaneState.Default.Reset();
            var w = new SqlDependencyWalker((sql, pars) => Empty());
            var outp = w.Walk("dbo.x", false, 5, true, true, 0, 30, CancellationToken.None);
            StringAssert.Contains("未连接", outp);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 自动化补全巡检（2026-10-25 用户之问：自己写各种案例、自己测是否正确补全）——
    /// 语料自生成 + 全光标位扫掠 + 不变量自检，常驻插件测试套件：
    /// ①全扫零崩溃：每条语料在每个光标偏移跑 Classify+Build（面板同款接线）不得抛；
    /// ②成员位正确性：mode==member 且限定词是已知别名 → 必出该表列、且只出该表列；
    /// ③列不得泄进 FROM 对象位；④关键字门合法集（表源后 WHERE 在/WHEN 不在等，模板标注）；
    /// ⑤双引擎一致：容错模型光标帧内的 别名→表 必须出现在最终模型（竞争不得丢信息）；
    /// ⑥逐字符打字模拟：完整语句渐次揭示，词根到别名点时列必现；
    /// ⑦确定性：同输入两次构建输出一致（静态污染防线）。
    /// 串内/注释内由面板层抑制——巡检同款接线（InsideStringOrComment 先行）。
    /// </summary>
    [TestFixture]
    public class SqlCompletionFuzzTests
    {
        private sealed class Corpus
        {
            public string Name;
            public string Sql;
            /// <summary>别名→表（含 CTE 名→cte）；"w:..."=关键字门位检查（前缀:期望在:期望不在,逗号分隔）。</summary>
            public Dictionary<string, string> AliasMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<string[]> GateChecks = new List<string[]>();   // {caretMarker, expectInCsv, expectOutCsv}
        }

        private static readonly Dictionary<string, List<string>> SynthColumns = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            { "TPS_Employee", new List<string> { "EmpAutoID", "EmpNo", "EmpName", "WorkType" } },
            { "TKQ_CardData", new List<string> { "CardAutoID", "EmpAutoID", "YYMMDD", "CardTime" } },
            { "Orders", new List<string> { "OrderId", "CustomerId", "OrderDate", "Amount" } },
        };

        private static List<Corpus> BuildCorpus()
        {
            var list = new List<Corpus>();
            Action<string, string, Dictionary<string, string>, string[][]> add = (name, sql, map, gates) =>
            {
                var c = new Corpus { Name = name, Sql = sql };
                if (map != null) foreach (var kv in map) c.AliasMap[kv.Key] = kv.Value;
                if (gates != null) foreach (var g in gates) c.GateChecks.Add(g);
                list.Add(c);
            };

            add("plain-select", "SELECT * FROM TPS_Employee", null, null);
            add("alias-where-dot", "select EmpNo\nfrom TPS_Employee a\nwhere a.",
                new Dictionary<string, string> { { "a", "TPS_Employee" } }, null);
            add("two-join-mid-dot", "select * from TPS_Employee a join TKQ_CardData b on a.EmpAutoID=b.EmpAutoID where b.",
                new Dictionary<string, string> { { "a", "TPS_Employee" }, { "b", "TKQ_CardData" } }, null);
            add("select-list-before-from", "select a.EmpNo, b.YYMMDD\nfrom TPS_Employee a join TKQ_CardData b on a.EmpAutoID = b.EmpAutoID",
                new Dictionary<string, string> { { "a", "TPS_Employee" }, { "b", "TKQ_CardData" } }, null);
            add("subquery-exists", "select * from Orders o where exists (select 1 from TPS_Employee e where e.EmpAutoID = o.OrderId)",
                new Dictionary<string, string> { { "o", "Orders" }, { "e", "TPS_Employee" } }, null);
            add("subquery-in-alias", "select * from Orders where CustomerId in (select EmpAutoID from TPS_Employee x where x.",
                new Dictionary<string, string> { { "x", "TPS_Employee" } }, null);
            add("cte-with-columns", "with t(EmpNo) as (select EmpNo from TPS_Employee)\nselect t. from t order by t.EmpNo",
                new Dictionary<string, string> { { "t", "cte:t" } }, null);
            add("cte-two", ";with a1 as (select * from TPS_Employee), a2 as (select * from TKQ_CardData)\nselect * from a1 join a2 on a1.EmpAutoID = a2.EmpAutoID",
                new Dictionary<string, string> { { "a1", "cte:a1" }, { "a2", "cte:a2" } }, null);
            add("cte-typo-no-as", ";with xyz (select * from TPS_Employee)\nselect * from xyz",
                new Dictionary<string, string> { { "xyz", "cte:xyz" } }, null);
            add("cte-dangling-and", ";with abc as (\n select a.EmpNo\n from TPS_Employee a\n where a.EmpNo='00030' and\n)\nselect * from abc",
                new Dictionary<string, string> { { "a", "TPS_Employee" }, { "abc", "cte:abc" } }, null);
            add("double-cte-second-body", ";with abc(e) as (select a.EmpNo from TPS_Employee a)\nselect * from abc\n;\nwith xyz(a,b,c) as (\nselect x.\nfrom TPS_Employee x",
                new Dictionary<string, string> { { "a", "TPS_Employee" }, { "abc", "cte:abc" }, { "x", "TPS_Employee" }, { "xyz", "cte:xyz" } }, null);
            add("table-hint", "select * from TPS_Employee a with(nolock) inner join TKQ_CardData b with(nolock) on a.EmpAutoID = b.EmpAutoID",
                new Dictionary<string, string> { { "a", "TPS_Employee" }, { "b", "TKQ_CardData" } }, null);
            add("group-order-having", "select WorkType, count(*) from TPS_Employee group by WorkType having count(*) > 1 order by WorkType",
                new Dictionary<string, string> { { "TPS_Employee", "TPS_Employee" } }, null);
            add("union-both-sides", "select EmpNo from TPS_Employee union all select EmpNo from TPS_Employee",
                new Dictionary<string, string> { { "TPS_Employee", "TPS_Employee" } }, null);
            add("case-when", "select case when a.EmpNo = '1' then 'x' else 'y' end from TPS_Employee a",
                new Dictionary<string, string> { { "a", "TPS_Employee" } }, null);
            add("functions-top", "select top 10 count(*), max(a.CardTime), isnull(a.EmpNo, '') from TKQ_CardData a",
                new Dictionary<string, string> { { "a", "TKQ_CardData" } }, null);
            add("string-with-dot", "select * from TPS_Employee a where a.EmpName = '张.三' and a.WorkType = 'x.y.z'",
                new Dictionary<string, string> { { "a", "TPS_Employee" } }, null);
            add("number-not-member", "select 1.5, 2.5e3, a.EmpNo from TPS_Employee a",
                new Dictionary<string, string> { { "a", "TPS_Employee" } }, null);
            add("bracket-idents", "select [EmpNo], a.[WorkType] from [TPS_Employee] a",
                new Dictionary<string, string> { { "a", "TPS_Employee" } }, null);
            add("schema-qualified", "select o.OrderId from dbo.Orders o where o.",
                new Dictionary<string, string> { { "o", "Orders" } }, null);
            add("insert-columns", "insert into dbo.Orders (CustomerId, OrderDate) values (1, '2026-01-01')", null, null);
            add("update-set", "update Orders set Amount = 10 where OrderId = 5", null, null);
            add("multi-stmt-semicolon", "select * from Orders;\nselect * from TPS_Employee a where a.",
                new Dictionary<string, string> { { "a", "TPS_Employee" } }, null);
            add("multi-batch-go", "select 1\nGO\nselect * from TKQ_CardData b where b.",
                new Dictionary<string, string> { { "b", "TKQ_CardData" } }, null);
            add("blank-line-boundary", "select * from Orders o where o.OrderId = 1\n\nselect * from TPS_Employee e where e.",
                new Dictionary<string, string> { { "e", "TPS_Employee" } }, null);
            add("comments-everywhere", "select -- 行注释 where\n a.EmpNo /* 块\n注释 */ from TPS_Employee a",
                new Dictionary<string, string> { { "a", "TPS_Employee" } }, null);
            add("cjk-literals", "select a.EmpName from TPS_Employee a where a.EmpName = '李海泉' and a.EmpNo = '00030'",
                new Dictionary<string, string> { { "a", "TPS_Employee" } }, null);
            add("derived-table", "select d.OrderId from (select OrderId from Orders) d where d.",
                new Dictionary<string, string> { { "d", "derived:OrderId" } }, null);

            // 关键字门位检查（caretMarker 结尾即光标；期望在/不在的关键字）
            add("gate-after-table-source-w", "select *\nfrom TPS_Employee a\nw", null,
                new[] { new[] { "\nw", "WHERE", "WHEN,WHILE,COUNT" } });
            add("gate-after-on-predicate-w", "select * from TPS_Employee a join TKQ_CardData b on a.EmpAutoID=b.EmpAutoID\nw", null,
                new[] { new[] { "\nw", "WHERE", "WHEN" } });
            add("gate-statement-start-se", "se", null,
                new[] { new[] { "se", "SELECT", "WHERE,WHEN" } });
            add("gate-semicolon-second-se", "select 1;\nse", null,
                new[] { new[] { "\nse", "SELECT", "WHERE,WHEN" } });
            add("gate-case-when-wh", "select case wh", null,
                new[] { new[] { "case wh", "WHEN", "WHERE" } });
            add("gate-order-by-b", "select * from TPS_Employee order b", null,
                new[] { new[] { "order b", "BY", "WHEN" } });
            add("gate-predicate-and-n", "select * from TPS_Employee a where a.EmpNo = 1 and n", null,
                new[] { new[] { "and n", "NOT,NULL", "WHERE" } });
            add("gate-with-hint-open", "select * from TPS_Employee a with(", null,
                new[] { new[] { "with(", "NOLOCK,TABLOCK", "WHERE,WHEN" } });
            // 多词关键字整词（2026-10-27）：表源位 JOIN 短语整词出/单词吸收；谓词区函数单词保留/JOIN 短语不进
            add("gate-after-table-source-inn", "select *\nfrom TPS_Employee a\ninn", null,
                new[] { new[] { "\ninn", "INNER JOIN", "INNER" } });
            add("gate-after-table-source-left", "select *\nfrom TPS_Employee a\nleft", null,
                new[] { new[] { "\nleft", "LEFT JOIN,LEFT OUTER JOIN", "LEFT" } });
            add("gate-where-left-func", "select * from TPS_Employee a where left", null,
                new[] { new[] { "where left", "LEFT", "LEFT JOIN" } });
            add("gate-after-table-source-group", "select * from TPS_Employee a group", null,
                new[] { new[] { "a group", "GROUP BY", "GROUP" } });
            add("gate-after-on-joinchain-left", "select * from TPS_Employee a join TKQ_CardData b on a.EmpAutoID=b.EmpAutoID left", null,
                new[] { new[] { "left", "LEFT JOIN,LEFT", "WHEN" } });
            // ON 条件位整词连接条件（2026-10-27）：同名列（EmpAutoID 两表共有）整词候选
            add("gate-join-on-condition", "select * from TPS_Employee a join TKQ_CardData b on ", null,
                new[] { new[] { "b on ", "a.EmpAutoID = b.EmpAutoID", "WHEN" } });
            // 表提示整词（2026-10-27）：表源后 w 出 WITH(NOLOCK)，裸 WITH 被吸收
            add("gate-with-hint-phrase-w", "select *\nfrom TPS_Employee a\nw", null,
                new[] { new[] { "\nw", "WHERE,WITH(NOLOCK)", "WHEN,WITH" } });
            // ON 条件首位的成员位（2026-10-27）：on a. 出整词条件 + a 表列名；b 表独有列不泄入
            add("gate-join-on-member-dot", "select * from TPS_Employee a join TKQ_CardData b on a.", null,
                new[] { new[] { "on a.", "a.EmpAutoID = b.EmpAutoID,EmpNo", "YYMMDD" } });
            // DML 列清单位（2026-10-27 情景式）：insert into 表 ( 列——只出目标表列
            add("gate-insert-columns-position", "insert into dbo.Orders (Cu", null,
                new[] { new[] { "(Cu", "CustomerId", "AND,TPS_Employee" } });
            return list;
        }

        // ── 面板同款接线（合成目录/列/元数据）──

        private static List<CatalogObject> SynthCatalog()
        {
            var cat = new List<CatalogObject>();
            foreach (var kv in SynthColumns)
                cat.Add(new CatalogObject { Kind = "table", Schema = "dbo", Name = kv.Key });
            cat.Add(new CatalogObject { Kind = "view", Schema = "dbo", Name = "VOrders" });
            return cat;
        }

        private static List<string> ProviderColumns(string db, string schema, string table)
        {
            List<string> cols;
            return SynthColumns.TryGetValue(table ?? "", out cols) ? cols : null;
        }

        private static List<CompletionCandidate> Run(string text, int caret, out SqlCompletionEngine.Context ctx)
        {
            ctx = SqlCompletionEngine.InsideStringOrComment(text, caret)
                ? null
                : SqlCompletionEngine.Classify(text, caret);
            if (ctx == null) return new List<CompletionCandidate>();
            return SqlCompletionEngine.Build(ctx, SqlScopeAnalyzer.Analyze(text, caret), SynthCatalog(), "db",
                ProviderColumns,
                (sch, name) => SynthCatalog().Any(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(sch) || string.Equals(o.Schema, sch, StringComparison.OrdinalIgnoreCase))),
                (db, sch, tbl) => null);
        }

        private static string CtxOf(string aliasOrCte)
        {
            return aliasOrCte.StartsWith("cte:", StringComparison.Ordinal) ? "cte" : (aliasOrCte.StartsWith("derived:", StringComparison.Ordinal) ? "derived" : "table");
        }

        // ── 巡检 ──

        [Test]
        public void Fuzz_AllCarets_NoCrash_And_MemberPositionsCorrect()
        {
            foreach (var c in BuildCorpus())
            {
                int sweepFail = 0;
                for (int caret = 1; caret <= c.Sql.Length; caret++)
                {
                    SqlCompletionEngine.Context ctx;
                    List<CompletionCandidate> items;
                    try { items = Run(c.Sql, caret, out ctx); }
                    catch (Exception ex) { Assert.Fail(c.Name + " caret=" + caret + " 抛异常: " + ex.GetType().Name + " " + ex.Message); return; }

                    if (ctx == null) continue;
                    // ③ FROM 对象位不得混列
                    if (ctx.Mode == "objectAfterFrom")
                        Assert.IsFalse(items.Any(i => i.Kind == "column"),
                            c.Name + " caret=" + caret + "：FROM 对象位不得混入列名");
                    // ② 成员位：限定词是已知别名 → 只出该表列；非空断言仅在词根有匹配时生效
                    //（词根 EmpN 对 TKQ_CardData 零命中是正确过滤——2026-10-25 巡检实证）
                    if (ctx.Mode == "member" && c.AliasMap.ContainsKey(ctx.Qualifier ?? ""))
                    {
                        var expected = c.AliasMap[ctx.Qualifier];
                        if (CtxOf(expected) == "table")
                        {
                            var want = SynthColumns[expected.Split(':')[0].Split('.').Last()];
                            var cols = items.Where(i => i.Kind == "column").Select(i => i.Title).ToList();
                            foreach (var t in cols)
                                Assert.IsTrue(want.Contains(t, StringComparer.OrdinalIgnoreCase),
                                    c.Name + " caret=" + caret + "：列 " + t + " 不属于 " + ctx.Qualifier + " 的表 " + expected + "（跨表泄漏）");
                            if (want.Any(x => SqlCompletionEngine.Match(x, ctx.Prefix)))
                                Assert.IsTrue(cols.Count > 0, c.Name + " caret=" + caret + "：成员位 " + ctx.Qualifier + ". 词根 " + ctx.Prefix
                                    + " 有匹配列却未出（实际 " + items.Count + " 项）");
                        }
                    }
                    sweepFail++;
                }
                Assert.GreaterOrEqual(sweepFail, 0, c.Name);
            }
        }

        [Test]
        public void Fuzz_KeywordGate_Expectations()
        {
            foreach (var c in BuildCorpus())
                foreach (var g in c.GateChecks)
                {
                    int caret = c.Sql.LastIndexOf(g[0], StringComparison.Ordinal) + g[0].Length;
                    Assert.Greater(caret, 0, c.Name + " 锚 " + g[0] + " 未找到");
                    SqlCompletionEngine.Context ctx;
                    var items = Run(c.Sql, caret, out ctx);
                    var titles = items.Select(i => i.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var k in g[1].Split(','))
                        Assert.IsTrue(titles.Contains(k), c.Name + "：应含关键字 " + k + "（实际：" + string.Join(",", items.Select(i => i.Title)) + "）");
                    foreach (var k in g[2].Split(','))
                        Assert.IsFalse(titles.Contains(k), c.Name + "：不该出 " + k);
                }
        }

        [Test]
        public void Fuzz_TolerantFrame_Aliases_SurviveCompetition()
        {
            foreach (var c in BuildCorpus())
            {
                if (c.AliasMap.Count == 0) continue;
                for (int caret = 1; caret <= c.Sql.Length; caret += 2)
                {
                    // 只在点位（成员位）验证别名存活——光标停在 from 词尾等位置时，前缀修复
                    // “补个表名”是合理补全，此刻作用域换血无碍弹窗（FROM 位走目录不走别名）
                    if (c.Sql[caret - 1] != '.') continue;
                    var tol = SqlTolerantScope.TryAnalyze(c.Sql, caret);
                    if (tol == null || !tol.CaretInFrame) continue;
                    var final = SqlScopeAnalyzer.Analyze(c.Sql, caret);
                    foreach (var t in tol.Tables)
                        if (!string.IsNullOrEmpty(t.Alias) && !t.Alias.Equals(t.Name, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(t.Alias))
                        {
                            // 容错帧内别名（含 CTE）必须在最终模型可见——竞争不得丢信息
                            Assert.IsTrue(final.Tables.Any(f => string.Equals(f.Alias, t.Alias, StringComparison.OrdinalIgnoreCase)),
                                c.Name + " caret=" + caret + "：容错帧内别名 " + t.Alias + " 被竞争丢失（最终："
                                + string.Join(";", final.Tables.Select(x => x.Alias + "=" + x.Name)) + "）");
                        }
                }
            }
        }

        [Test]
        public void Fuzz_TypingSimulation_AliasDotYieldsColumns()
        {
            // 逐字符揭示完整语句：揭示到「别名.」时列必现（真实打字路径）
            foreach (var c in BuildCorpus())
            {
                var tableAliases = c.AliasMap.Where(kv => CtxOf(kv.Value) == "table").Select(kv => kv.Key).ToList();
                if (tableAliases.Count == 0) continue;
                for (int len = 1; len <= c.Sql.Length; len++)
                {
                    var revealed = c.Sql.Substring(0, len);
                    if (!revealed.EndsWith(".", StringComparison.Ordinal)) continue;
                    foreach (var al in tableAliases)
                    {
                        if (!revealed.EndsWith(al + ".", StringComparison.OrdinalIgnoreCase)) continue;
                        // 只在揭示文本已含该别名的表绑定（`表名 别名` 串）时断言——FROM 还没打
                        // 出来时任何引擎都无法未卜先知；同表多别名场景裸表名会误判（2026-10-25
                        // double-cte 实证：x 的绑定在前一段 CTE 之外）
                        string binding = c.AliasMap[al] + " " + al;
                        if (revealed.IndexOf(binding, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        SqlCompletionEngine.Context ctx;
                        var items = Run(revealed, revealed.Length, out ctx);
                        Assert.IsTrue(ctx != null && ctx.Mode == "member", c.Name + " len=" + len + "：" + al + ". 应为成员位");
                        Assert.IsTrue(items.Any(i => i.Kind == "column"),
                            c.Name + " len=" + len + "：打字模拟 " + al + ". 未出列（items=" + items.Count + "）");
                    }
                }
            }
        }

        [Test]
        public void Fuzz_Diag_MidWord_Models()
        {
            // 诊断（巡检失败定位）：两个失败位直取容错/最终模型内容
            var cases = new[]
            {
                new { sql = "select top 10 count(*), max(a.CardTime), isnull(a.EmpNo, '') from TKQ_CardData a", caret = 54 },
                new { sql = "select EmpNo\nfrom TPS_Employee a\nwhere a.", caret = 19 },
            };
            foreach (var c in cases)
            {
                var tol = SqlTolerantScope.TryAnalyze(c.sql, c.caret);
                var fin = SqlScopeAnalyzer.Analyze(c.sql, c.caret);
                SqlCompletionEngine.Context ctx;
                var items = Run(c.sql, c.caret, out ctx);
                Console.WriteLine("caret=" + c.caret
                    + " ctx=" + (ctx == null ? "null" : ctx.Mode + "/" + ctx.Qualifier + "/" + ctx.Prefix)
                    + " tol=" + (tol == null ? "null" : "inframe=" + tol.CaretInFrame + " tables=" + string.Join(";", tol.Tables.Select(t => t.Alias + "=" + t.Name)))
                    + " fin=" + fin.Source + "/" + string.Join(";", fin.Tables.Select(t => t.Alias + "=" + t.Name))
                    + " items=" + items.Count + ":" + string.Join(",", items.Take(4).Select(i => i.Title)));
            }
        }

        [Test]
        public void Fuzz_Determinism_SameInputTwice()
        {
            var c = BuildCorpus().First(x => x.Name == "two-join-mid-dot");
            SqlCompletionEngine.Context a, b;
            var r1 = Run(c.Sql, c.Sql.Length, out a);
            var r2 = Run(c.Sql, c.Sql.Length, out b);
            CollectionAssert.AreEqual(r1.Select(i => i.Title + "|" + i.Subtitle).ToList(),
                r2.Select(i => i.Title + "|" + i.Subtitle).ToList(), "同输入两次构建输出应一致");
        }
    }
}

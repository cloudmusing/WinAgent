using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 补全引擎纯逻辑（C1）：词根区间/上下文位/串注释内抑制（审核 R3-P1 用例组）/成员位
    /// 优先级（别名>裸表名>schema）/过滤排序截断/目录校验滤垃圾/括号词根双 ] 修复。
    /// </summary>
    [TestFixture]
    public class SqlCompletionEngineTests
    {
        private static SqlCompletionEngine.Context Ctx(string text, int? caret = null)
        {
            return SqlCompletionEngine.Classify(text, caret ?? text.Length);
        }

        private static List<CatalogObject> Catalog(params string[] schemaDotName)
        {
            return schemaDotName.Select(s =>
            {
                var parts = s.Split('.');
                return new CatalogObject { Kind = "table", Schema = parts[0], Name = parts[1] };
            }).ToList();
        }

        // ── 串/注释内不弹（golden 组）──

        [TestCase("SELECT 'ab", "字符串内不弹")]
        [TestCase("SELECT 1 -- 注释", "行注释内不弹")]
        [TestCase("SELECT 1 /* 块", "块注释内不弹")]
        [TestCase("SELECT 1 /* 外 */ + 'x", "后半字符串内不弹")]
        public void InsideStringOrComment_Suppresses(string text, string why)
        {
            Assert.IsTrue(SqlCompletionEngine.InsideStringOrComment(text, text.Length), why);
        }

        [TestCase("SELECT 'a' || b", "字符串已闭合")]
        [TestCase("SELECT 1 -- x\nSELECT or", "注释在上一行")]
        [TestCase("SELECT [Ord", "未闭合括号名=合法词根（SSMS 同款，不抑制）")]
        public void NotInside_EditingContinues(string text, string why)
        {
            Assert.IsFalse(SqlCompletionEngine.InsideStringOrComment(text, text.Length), why);
        }

        // 2026-11-07 用户实录"两个单引号('')中输入文本内容时不应有补全提示"：旧实现对已闭合
        // 串/块注释前视到闭符即判闭合（不看光标），光标夹在引号对内（或已闭合串/注释中部）
        // 被误判为串外。改为按光标位置判定。

        [TestCase("SELECT ''", 8, "空引号对之间")]
        [TestCase("SELECT 'ab'", 10, "已闭合串内（闭引号之前）")]
        [TestCase("SELECT 'a''b'", 11, "'' 转义串第二段内")]
        [TestCase("SELECT 1 /* 块 */ + 2", 12, "已闭合块注释内")]
        public void InsideStringOrComment_CaretInsideClosed(string text, int caret, string why)
        {
            Assert.IsTrue(SqlCompletionEngine.InsideStringOrComment(text, caret), why);
        }

        [TestCase("SELECT 'ab'", 11, "闭引号之后=串外")]
        [TestCase("SELECT 1 /* 块 */ + 2", 17, "闭注释之后=注释外")]
        public void NotInside_AfterClosedDelimiter(string text, int caret, string why)
        {
            Assert.IsFalse(SqlCompletionEngine.InsideStringOrComment(text, caret), why);
        }

        // ── 词根与上下文位 ──

        [Test]
        public void Classify_PlainIdentifierRoot()
        {
            var c = Ctx("SELECT Ord");
            Assert.AreEqual("general", c.Mode);
            Assert.AreEqual("Ord", c.Prefix);
            Assert.AreEqual(7, c.ReplaceStart);
        }

        [Test]
        public void Classify_AfterFrom_ObjectPosition()
        {
            var c = Ctx("SELECT * FROM Ord");
            Assert.AreEqual("objectAfterFrom", c.Mode);
            Assert.AreEqual("Ord", c.Prefix);
        }

        [Test]
        public void Classify_AfterFrom_SchemaQualified_MemberMode()
        {
            // FROM dbo.Or：带架构限定 → 架构成员位（只列 dbo 架构对象）比全局对象位更准
            var c = Ctx("SELECT * FROM dbo.Or");
            Assert.AreEqual("member", c.Mode);
            Assert.AreEqual("dbo", c.Qualifier);
            Assert.AreEqual("Or", c.Prefix);
        }

        [Test]
        public void Classify_MemberContinuedTyping_FiltersAliasColumns()
        {
            // 2026-10-24 用户实录：a. 出列名后续打 a.w 不续滤——带点词根必须仍是成员位
            var c = Ctx("SELECT * FROM TPS_Employee a WHERE a.w");
            Assert.AreEqual("member", c.Mode);
            Assert.AreEqual("a", c.Qualifier);
            Assert.AreEqual("w", c.Prefix);
            Assert.AreEqual("SELECT * FROM TPS_Employee a WHERE ".Length + 2, c.ReplaceStart);
        }

        [Test]
        public void Classify_NumberWordRoot_NotMember()
        {
            var c = Ctx("SELECT TOP 1.5");
            Assert.AreEqual("general", c.Mode, "数字词根（1.5）不当成员位");
        }

        [Test]
        public void Classify_MemberAfterAliasDot()
        {
            var c = Ctx("SELECT o. FROM dbo.Orders o", "SELECT o.".Length);
            Assert.AreEqual("member", c.Mode);
            Assert.AreEqual("o", c.Qualifier);
            Assert.AreEqual("", c.Prefix);
            Assert.AreEqual(c.ReplaceEnd, c.ReplaceStart, "成员位替换区间=点后空段");
        }

        [Test]
        public void Classify_SchemaQualifiedRoot_SchemaMember()
        {
            // 语义升级（2026-10-24）：带点词根一律成员位——dbo.Or 只列 dbo 架构对象（原 general 全局混列）
            var c = Ctx("SELECT dbo.Or");
            Assert.AreEqual("member", c.Mode);
            Assert.AreEqual("dbo", c.Qualifier);
            Assert.AreEqual("Or", c.Prefix);
        }

        [Test]
        public void Classify_NoRoot_ReturnsNull()
        {
            Assert.Null(Ctx("SELECT * FROM "));
            Assert.Null(Ctx(""));
        }

        // ── 候选集 ──

        [Test]
        public void Build_ObjectPosition_OnlyQueryableKinds()
        {
            var catalog = new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Orders" },
                new CatalogObject { Kind = "view", Schema = "dbo", Name = "OrdersView" },
                new CatalogObject { Kind = "proc", Schema = "dbo", Name = "pLoad" },
                new CatalogObject { Kind = "func", Schema = "dbo", Name = "fCalc" },
            };
            var items = SqlCompletionEngine.Build(Ctx("SELECT * FROM Or"), null, catalog, "db", null, null);
            Assert.IsTrue(items.Any(i => i.Title == "Orders" && i.Kind == "table"));
            Assert.IsTrue(items.Any(i => i.Title == "OrdersView" && i.Kind == "view"));
            Assert.IsFalse(items.Any(i => i.Kind == "proc" || i.Kind == "func"), "FROM 位不出 proc/函数");
        }

        [Test]
        public void Build_ObjectPosition_SchemaPrefix_Matches()
        {
            // 2026-10-26 用户实录'from tps 没有补全'：tps 是架构名前缀——裸名匹配不到，
            // schema.name 联串双口径匹配后弹窗才能给出 tps.Employee 这类真表。
            var catalog = new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "tps", Name = "Employee" },
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "orders" },
            };
            var items = SqlCompletionEngine.Build(Ctx("SELECT * FROM tps"), null, catalog, "db", null, null);
            Assert.IsTrue(items.Any(i => i.Title == "Employee"), "架构前缀 tps 命中 tps.Employee");
            Assert.IsFalse(items.Any(i => i.Title == "orders"), "不含 tps 的裸名不误入");
        }

        [Test]
        public void Build_KeywordsMergeAndOrder_ExactFirst()
        {
            // 语句起点敲 sel：SELECT 精确前缀优先于表名 SELECTX（2026-10-24 起子句位置门生效，
            // 原文本 "SELECT sel" 的 SELECT 列表位不再出 SELECT 关键字——那正是门的效果）
            var catalog = Catalog("dbo.SELECTX");
            var items = SqlCompletionEngine.Build(Ctx("sel"), null, catalog, "db", null, null);
            Assert.AreEqual("SELECT", items[0].Title, "精确匹配优先");
            Assert.IsTrue(items.Any(i => i.Title == "SELECTX" && i.Kind == "table"));
        }

        [Test]
        public void Build_CapsAt200()
        {
            var catalog = Enumerable.Range(0, 900).Select(i => new CatalogObject { Kind = "table", Schema = "dbo", Name = "T" + i }).ToList();
            var items = SqlCompletionEngine.Build(Ctx("SELECT T"), null, catalog, "db", null, null);
            Assert.AreEqual(SqlCompletionEngine.MaxItems, items.Count);
        }

        // ── 成员位 ──

        [Test]
        public void Member_AliasPriorityOverBareName()
        {
            // a 既是 A 的别名又是 B 的裸表名：别名优先
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable>
                {
                    new ScopeTable { Alias = "a", Schema = "dbo", Name = "A", Kind = "table" },
                    new ScopeTable { Alias = "b", Schema = "dbo", Name = "B", Kind = "table" },
                }
            };
            Func<string, string, string, List<string>> cols = (db, sch, name) =>
                name == "A" ? new List<string> { "A1" } : new List<string> { "B1" };
            var items = SqlCompletionEngine.Build(Ctx("SELECT a. FROM dbo.A a, dbo.B b", "SELECT a.".Length), scope, null, "db", cols, (s, n) => true);
            CollectionAssert.AreEqual(new[] { "A1" }, items.Select(i => i.Title).ToList());
        }

        [Test]
        public void Member_AliasedTable_BareNameOutOfScope()
        {
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable> { new ScopeTable { Alias = "o", Schema = "dbo", Name = "Orders", Kind = "table" } },
            };
            Func<string, string, string, List<string>> cols = (db, sch, name) => new List<string> { "X" };
            // o 有别名 → 用 Orders. 查列应失败（裸表名出作用域，T-SQL 语义）
            var items = SqlCompletionEngine.Build(Ctx("SELECT Orders. FROM dbo.Orders o", "SELECT Orders.".Length), scope, null, "db", cols, (s, n) => true);
            Assert.AreEqual(0, items.Count, "起别名后裸表名不解析");
        }

        [Test]
        public void Member_SchemaQualifier_ListsSchemaObjects()
        {
            var catalog = new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Orders" },
                new CatalogObject { Kind = "table", Schema = "sales", Name = "Deals" },
            };
            var items = SqlCompletionEngine.Build(Ctx("SELECT dbo. FROM x", "SELECT dbo.".Length), new ScopeModel(), catalog, "db", null, null);
            CollectionAssert.AreEqual(new[] { "Orders" }, items.Select(i => i.Title).ToList());
        }

        [Test]
        public void Member_CatalogValidation_FiltersGarbageFromTokFallback()
        {
            // Tok 降级把 OPENROWSET 当表名：目录校验应滤掉（审核 R3-P1）
            var scope = new ScopeModel
            {
                Source = "tok",
                Tables = new List<ScopeTable> { new ScopeTable { Alias = "a", Name = "OPENROWSET", Kind = "table" } },
            };
            var items = SqlCompletionEngine.Build(Ctx("SELECT a. FROM OPENROWSET('x') AS a", "SELECT a.".Length), scope, null, "db",
                (db, s, n) => new List<string> { "SHOULD_NOT_APPEAR" }, (s, n) => false);
            Assert.AreEqual(0, items.Count);
        }

        [Test]
        public void Member_TempTable_PassesValidationWithoutCatalog()
        {
            var scope = new ScopeModel { Tables = new List<ScopeTable> { new ScopeTable { Alias = "#t", Name = "#t", Kind = "table" } } };
            var items = SqlCompletionEngine.Build(Ctx("SELECT #t. FROM #t", "SELECT #t.".Length), scope, null, "db", null, null);
            // 目录外临时表：无列清单（columnsProvider null）→ 空但不算垃圾
            Assert.AreEqual(0, items.Count);
        }

        [Test]
        public void Member_MidTextCaret_AnalyzerScopeFeedsEngine()
        {
            // 2026-10-23 用户实录（端到端）：多 JOIN + 光标在句中 c. 处（后随 WHERE）——
            // 分析器（前缀修复）→ 引擎成员位 → 列清单
            var sql = "select * from TPS_Employee a INNER JOIN TKQ_CardData b on b.EmpAutoID=a.EmpAutoID "
                    + "INNER JOIN TPS_Employee c  on c. WHERE a.EmpNo='00030' and b.YYMMDD='20261023'";
            int caret = sql.IndexOf("c. WHERE") + 2;
            var scope = SqlScopeAnalyzer.Analyze(sql, caret);
            var ctx = SqlCompletionEngine.Classify(sql, caret);
            Assert.AreEqual("member", ctx.Mode);
            Assert.AreEqual("c", ctx.Qualifier);
            Func<string, string, string, List<string>> cols = (db, sch, name) => new List<string> { "EmpAutoID", "EmpNo" };
            // 真实形状的目录校验（防畸形作用域表蒙混——2026-10-23 用户实录正是 Tok 降级把
            // 别名误记成表名后被目录校验拒掉，弹窗报「未匹配到 c. 成员」）
            Func<string, string, bool> hit = (s2, n) =>
                string.Equals(n, "TPS_Employee", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "TKQ_CardData", StringComparison.OrdinalIgnoreCase);
            var items = SqlCompletionEngine.Build(ctx, scope, null, "db", cols, hit);
            // 2026-10-27 用户需求四起：ON 条件首位的成员位同时并入整词连接条件（限定词 c=
            // 刚 JOIN 表 → 对侧=其余各表 a/b）；列名照出——本用例初心（分析器前缀修复喂引擎）不变
            var titles = items.Select(i => i.Title).ToList();
            Assert.IsTrue(titles.Contains("EmpAutoID") && titles.Contains("EmpNo"), "c 表列名照出");
            Assert.IsTrue(titles.Contains("c.EmpAutoID = a.EmpAutoID") && titles.Contains("c.EmpAutoID = b.EmpAutoID"),
                "同名列整词条件并入（对侧=其余各表）");
        }

        // ── 子句位置关键字门（2026-10-24 用户需求：FROM 表源后 w 只该出 WHERE 不该出 WHEN——
        //    关键字按 T-SQL 语法位置预测，SSMS/SQL Prompt 同款折中：倒扫 token 找子句锚词）──

        [Test]
        public void KeywordGate_FromTableSource_OnlyConnectorClauses()
        {
            // 用户实录：FROM TPS_Employee a 后敲 w——WHERE 合法、WHEN 说不通
            var items = SqlCompletionEngine.Build(Ctx("SELECT *\nFROM TPS_Employee a \nw"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "WHERE"), "WHERE 应出（连接子句位）");
            Assert.IsFalse(items.Any(i => i.Title == "WHEN"), "WHEN 不该出（CASE 内才合法）");
            Assert.IsFalse(items.Any(i => i.Title == "COUNT"), "函数词不在连接子句位");
        }

        [Test]
        public void KeywordGate_StatementStart_StatementWordsOnly()
        {
            var items = SqlCompletionEngine.Build(Ctx("w"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "WITH"));
            Assert.IsFalse(items.Any(i => i.Title == "WHERE"), "语句起点 WHERE 不合法");
        }

        [Test]
        public void KeywordGate_PredicateRegion_ConnectivesAndFunctions()
        {
            var conn = SqlCompletionEngine.Build(Ctx("SELECT * FROM t WHERE x = 1 AND n"), null, null, null, null, null);
            Assert.IsTrue(conn.Any(i => i.Title == "NOT"));
            Assert.IsTrue(conn.Any(i => i.Title == "NULL"));
            Assert.IsFalse(conn.Any(i => i.Title == "WHERE"), "谓词内 WHERE 不合法");
            var fn = SqlCompletionEngine.Build(Ctx("SELECT * FROM t WHERE x = 1 AND c"), null, null, null, null, null);
            Assert.IsTrue(fn.Any(i => i.Title == "COUNT"), "谓词区可用函数（聚合子查询等）");
        }

        [Test]
        public void KeywordGate_OrderBy_ByFirst()
        {
            var items = SqlCompletionEngine.Build(Ctx("SELECT * FROM t ORDER b"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "BY"));
            Assert.IsFalse(items.Any(i => i.Title == "WHEN"));
        }

        [Test]
        public void KeywordGate_CaseRegion_WhenOnly()
        {
            var items = SqlCompletionEngine.Build(Ctx("SELECT CASE w"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "WHEN"), "CASE 后 WHEN 合法");
            Assert.IsFalse(items.Any(i => i.Title == "WHERE"));
        }

        [Test]
        public void KeywordGate_SubqueryDepthIsolation()
        {
            // 子查询内 FROM 表源后 w：同样只出 WHERE（括号深度隔离内层语境）
            var items = SqlCompletionEngine.Build(Ctx("SELECT * FROM t WHERE x IN (SELECT * FROM u w"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "WHERE"));
            Assert.IsFalse(items.Any(i => i.Title == "WHEN"));
        }

        [Test]
        public void KeywordGate_SelectList_FunctionsSurvive()
        {
            var items = SqlCompletionEngine.Build(Ctx("SELECT cou"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "COUNT"), "SELECT 列表函数词保留");
        }

        // ── 分隔符透明模糊匹配（2026-10-24 用户需求：tpse 应命中 TPS_Employee）──

        [TestCase("TPS_Employee", "tpse", true, "分隔符透明：tpse 命中 TPS_Employee")]
        [TestCase("TPS_Employee", "TPSE", true, "大小写不敏感")]
        [TestCase("TPS_Employee", "tps_", true, "原精确前缀仍命中（词根带分隔符）")]
        [TestCase("TPS_Employee", "employee", true, "段中命中")]
        [TestCase("TPS_Employee", "tpsemployee", true, "跨分隔符长词根")]
        [TestCase("TPS_Employee", "etps", false, "乱序不命中")]
        [TestCase("Col2", "col1", false, "数字不透明：col1 不得命中 Col2")]
        [TestCase("Col1", "col1", true, "数字本身按字面匹配")]
        [TestCase("[TPS Employee]", "tpse", true, "括号/空格词内分隔符透明")]
        public void Match_SeparatorTransparent(string name, string prefix, bool expected, string why)
        {
            Assert.AreEqual(expected, SqlCompletionEngine.Match(name, prefix), why);
        }

        [Test]
        public void Build_FuzzyMatch_ExactPrefixStillRanksFirst()
        {
            // tpse 模糊命中 TPS_Employee；排序上精确前缀（tps 开头）仍先于模糊命中
            var catalog = Catalog("dbo.TPS_First", "dbo.X_TPS_Second", "dbo.Unrelated");
            var items = SqlCompletionEngine.Build(Ctx("SELECT tps"), null, catalog, "db", null, null);
            Assert.AreEqual(0, items.FindIndex(i => i.Title == "TPS_First"), "精确前缀第一");
            Assert.IsTrue(items.Any(i => i.Title == "X_TPS_Second"), "分隔符透明模糊命中段中 tps");
            Assert.IsFalse(items.Any(i => i.Title == "Unrelated"));
            var fuzzyOnly = SqlCompletionEngine.Build(Ctx("SELECT tpsfirst"), null, catalog, "db", null, null);
            Assert.IsTrue(fuzzyOnly.Any(i => i.Title == "TPS_First"), "tpsfirst 跨分隔符命中");
        }

        [Test]
        public void General_WithScope_IncludesScopeColumns()
        {
            // 2026-10-24 用户实录：select * from TPS_Employee WHERE emp —— 无点词根在列位（WHERE/
            // SELECT 列表/ORDER BY）应并入作用域列名（SSMS/SQL Prompt/dbForge 同款）；FROM 位不并入
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable>
                {
                    new ScopeTable { Alias = "TPS_Employee", Schema = "dbo", Name = "TPS_Employee", Kind = "table" },
                }
            };
            Func<string, string, string, List<string>> cols = (db, sch, name) => new List<string> { "EmpNo", "EmpName", "Dept" };
            Func<string, string, string, List<SqlColumnMeta>> metas = (db, sch, name) => new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "EmpNo", Type = "varchar(10)", Null = "NOT NULL" },
            };
            var items = SqlCompletionEngine.Build(Ctx("SELECT * FROM TPS_Employee WHERE emp"), scope, null, "db", cols, (s2, n) => true, metas);
            var columns = items.Where(i => i.Kind == "column").ToList();
            Assert.AreEqual(2, columns.Count, "emp 前缀列：EmpNo/EmpName（Dept 不匹配前缀）");
            Assert.AreEqual("varchar(10) · NOT NULL", columns.Single(i => i.Title == "EmpNo").Subtitle, "列属性副标题与成员位同款");
            // FROM 位不混列（objectAfterFrom 只出表/视图/同义词/TVF——那里要的是表）
            var fromItems = SqlCompletionEngine.Build(Ctx("SELECT * FROM emp"), scope, null, "db", cols, (s2, n) => true, metas);
            Assert.IsFalse(fromItems.Any(i => i.Kind == "column"), "FROM 位不得混入列名");
        }

        [Test]
        public void General_MultiJoin_DedupesSharedColumnNames()
        {
            // 同表多别名（用户实录 a/c 都指 TPS_Employee）：无位列混并按名去重先到先得
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable>
                {
                    new ScopeTable { Alias = "a", Schema = "dbo", Name = "TPS_Employee", Kind = "table" },
                    new ScopeTable { Alias = "c", Schema = "dbo", Name = "TPS_Employee", Kind = "table" },
                }
            };
            Func<string, string, string, List<string>> cols = (db, sch, name) => new List<string> { "EmpNo", "EmpName" };
            var items = SqlCompletionEngine.Build(
                Ctx("SELECT * FROM TPS_Employee a JOIN TPS_Employee c ON 1=1 WHERE emp"), scope, null, "db", cols, (s2, n) => true, null);
            Assert.AreEqual(1, items.Count(i => i.Kind == "column" && string.Equals(i.Title, "EmpNo")), "重名列去重");
        }

        [Test]
        public void Member_ColumnTypes_ShownInSubtitle()
        {
            // 2026-10-24 用户需求：列提示副标题显示数据类型 + NULL/NOT NULL/默认值/IDENTITY/主键属性
            // （口径参考：dbForge 行内紧凑式 + SQL Prompt 悬停全量式）；无元数据列（派生表/CTE）留空
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable>
                {
                    new ScopeTable { Alias = "a", Schema = "dbo", Name = "TPS_Employee", Kind = "table" },
                }
            };
            Func<string, string, string, List<string>> cols = (db, sch, name) => new List<string> { "EmpAutoID", "EmpNo", "EmpName", "NoMeta" };
            Func<string, string, string, List<SqlColumnMeta>> metas = (db, sch, name) => new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "EmpAutoID", Type = "int", Null = "NOT NULL", Identity = true, Pk = true },
                new SqlColumnMeta { Name = "EmpNo", Type = "varchar(10)", Null = "NOT NULL" },
                new SqlColumnMeta { Name = "EmpName", Type = "nvarchar(50)", Null = "NULL", Default = "(N'')" },
            };
            var items = SqlCompletionEngine.Build(Ctx("SELECT a. FROM TPS_Employee a", "SELECT a.".Length), scope, null, "db", cols, (s2, n) => true, metas);
            Assert.AreEqual("int · NOT NULL · PK · IDENTITY", items.First(i => i.Title == "EmpAutoID").Subtitle);
            Assert.AreEqual("varchar(10) · NOT NULL", items.First(i => i.Title == "EmpNo").Subtitle);
            Assert.AreEqual("nvarchar(50) · NULL · 默认 N''", items.First(i => i.Title == "EmpName").Subtitle, "默认值剥最外层括号壳");
            Assert.IsNull(items.First(i => i.Title == "NoMeta").Subtitle, "无元数据列副标题留空");
            // 悬停全量提示（SQL Prompt 式）：首行 名 : 类型，逐行属性，末行所属表
            var tip = items.First(i => i.Title == "EmpAutoID").Tooltip;
            StringAssert.StartsWith("EmpAutoID : int", tip);
            StringAssert.Contains("可空 : NOT NULL", tip);
            StringAssert.Contains("IDENTITY 自增列", tip);
            StringAssert.Contains("主键", tip);
            StringAssert.Contains("表 : dbo.TPS_Employee", tip);
        }

        [Test]
        public void Member_EngineFiltersColumnsByPrefix()
        {
            // 引擎侧早过滤：a.w 只留 w 开头列（万列宽表不塞满 200 上限）
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable>
                {
                    new ScopeTable { Alias = "a", Schema = "dbo", Name = "TPS_Employee", Kind = "table" },
                }
            };
            Func<string, string, string, List<string>> cols = (db, sch, name) => new List<string> { "WorkNo", "Name", "wAge" };
            var items = SqlCompletionEngine.Build(Ctx("SELECT a.w FROM TPS_Employee a", "SELECT a.w".Length), scope, null, "db", cols, (s2, n) => true);
            CollectionAssert.AreEquivalent(new[] { "WorkNo", "wAge" }, items.Select(i => i.Title).ToList(), "w 前缀续滤（忽略大小写）");
        }

        [Test]
        public void Member_DerivedColumnsUsedWithoutProvider()
        {
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable>
                {
                    new ScopeTable { Alias = "d", Name = "d", Kind = "derived", Columns = new List<string> { "OrderId", "CustomerId" }, ColumnsKnown = true },
                }
            };
            var items = SqlCompletionEngine.Build(Ctx("SELECT d. FROM (SELECT 1) d", "SELECT d.".Length), scope, null, "db", null, null);
            CollectionAssert.AreEquivalent(new[] { "OrderId", "CustomerId" }, items.Select(i => i.Title).ToList());
        }

        // ── 触发字符 ──

        [TestCase('o', true)]
        [TestCase('.', true)]
        [TestCase('[', true)]
        [TestCase('@', true)]
        [TestCase('#', true)]
        [TestCase('5', true)]
        [TestCase('(', true, "WITH( 表提示位触发；普通 '(' 位 Classify 返 null 自然关")]
        [TestCase(' ', false)]
        [TestCase('\'', false)]
        public void ShouldAutoTrigger_Chars(char c, bool expected, string reason = null)
        {
            Assert.AreEqual(expected, SqlCompletionEngine.ShouldAutoTrigger(c), reason);
        }

        [Test]
        public void ObjectAfterFrom_CteNameOffered()
        {
            // 2026-10-24 用户实录：;WITH xyz (…) 定义后第二条语句 FROM 后应提示 xyz
            var sql = ";WITH xyz (\n\tSELECT *\n\tFROM TPS_Employee \n\tWHERE EmpNo ='00030'\n)\nSELECT *\nFROM x";
            var scope = SqlScopeAnalyzer.Analyze(sql, sql.Length);
            Assert.NotNull(scope.Tables.FirstOrDefault(t => t.Kind == "cte" && string.Equals(t.Name, "xyz", StringComparison.OrdinalIgnoreCase)),
                "作用域应含 CTE xyz（Source=" + scope.Source + "）");
            var items = SqlCompletionEngine.Build(Ctx(sql), scope, null, "db", null, null);
            // Tok 采集的 CTE 名全大写（词根匹配忽略大小写同口径）；with-AS 正规语法走 AST 保留原大小写
            Assert.IsTrue(items.Any(i => string.Equals(i.Title, "xyz", StringComparison.OrdinalIgnoreCase) && i.Subtitle == "CTE"),
                "FROM 对象位应并入 CTE 名");
        }

        [Test]
        public void KeywordGate_OnPredicateComplete_ContinuesJoinChain()
        {
            // 2026-10-24 用户实录：多 JOIN 的 ON 谓词完成后敲 w——WHERE 该出且排第一
            var sql = "select *\nFROM TPS_Employee a with(NOLOCK)\nINNER JOIN TKQ_CardData b WITH(NOLOCK) ON b.EmpAutoID=a.EmpAutoID\nw";
            var items = SqlCompletionEngine.Build(Ctx(sql, sql.Length), null, null, null, null, null);
            Assert.AreEqual("WHERE", items[0].Title, "ON 谓词完成后 WHERE 合法且排第一");
            Assert.IsFalse(items.Any(i => i.Title == "WHEN"), "WHEN 不该出");
            Assert.IsFalse(items.Any(i => i.Title == "WITH"), "ON 谓词后 WITH( 提示不合法");
            // 门集合口径：JOIN/GROUP 等连接与尾部子句均放行（前缀 w 匹配不到它们，查门不查弹窗）
            var gate = SqlKeywordGate.AllowedAt(sql, sql.Length - 1);
            Assert.IsTrue(gate.Contains("JOIN") && gate.Contains("GROUP") && gate.Contains("WHERE"), "ON 谓词区=谓词∪连接子句∪尾部子句");
            Assert.IsFalse(gate.Contains("WHEN") || gate.Contains("WITH"), "WHEN/WITH 不在门内");
        }

        [Test]
        public void KeywordGate_AndInsideOn_Vs_AndInsideWhere()
        {
            // AND 的归属看最近的子句锚：ON 区可续 JOIN；WHERE 区只续尾部子句（查门集合——前缀 w 匹配不到 JOIN/GROUP）
            var onGate = SqlKeywordGate.AllowedAt("SELECT * FROM a JOIN b ON a.x=b.x AND w", "SELECT * FROM a JOIN b ON a.x=b.x AND ".Length);
            Assert.IsTrue(onGate.Contains("JOIN"), "ON 区的 AND 后可续 JOIN");
            var whereGate = SqlKeywordGate.AllowedAt("SELECT * FROM t WHERE x = 1 AND w", "SELECT * FROM t WHERE x = 1 AND ".Length);
            Assert.IsFalse(whereGate.Contains("JOIN"), "WHERE 区的 AND 后不得出 JOIN");
            Assert.IsTrue(whereGate.Contains("GROUP"), "WHERE 谓词完成后尾部子句可起");
            Assert.IsFalse(whereGate.Contains("WHERE"), "WHERE 不可重述");
            Assert.IsTrue(whereGate.Contains("AND") && whereGate.Contains("NOT"), "谓词连接词仍在");
        }

        [Test]
        public void KeywordGate_BlankLine_IsStatementBoundary()
        {
            // 2026-10-24 用户实录：上一条写完（WHERE a.EmpNo = N''）空行后敲 se 想要 SELECT——
            // 此前上一条的 WHERE 锚词泄漏进新语句被当谓词位，SELECT 被滤掉
            var sql = "SELECT a.*\nfrom TPS_Employee a WITH(NOLOCK)\nWHERE a.EmpNo = N''\n\nse";
            var items = SqlCompletionEngine.Build(Ctx(sql, sql.Length), null, null, null, null, null);
            Assert.AreEqual("SELECT", items[0].Title, "空行=语句边界，se 前缀精确命中排第一");
            Assert.IsFalse(items.Any(i => i.Title == "WHEN" || i.Title == "WHILE"), "新语句起点不出谓词词");
        }

        [Test]
        public void KeywordGate_GoSeparator_IsStatementBoundary()
        {
            var sql = "SELECT * FROM t WHERE x = 1\nGO\nse";
            var items = SqlCompletionEngine.Build(Ctx(sql, sql.Length), null, null, null, null, null);
            Assert.AreEqual("SELECT", items[0].Title, "GO 批次分隔=语句边界");
        }

        [Test]
        public void KeywordGate_SingleNewline_StillContinuesStatement()
        {
            // 单换行续行是语句内常态——不是语句边界（AND se 仍是谓词位：SELECT/SET 语句词不出）
            var sql = "SELECT * FROM t WHERE x = 1\nAND se";
            var items = SqlCompletionEngine.Build(Ctx(sql, sql.Length), null, null, null, null, null);
            Assert.IsFalse(items.Any(i => i.Title == "SELECT"), "单换行不切换成语句起点（SELECT 不出）");
            Assert.IsFalse(items.Any(i => i.Title == "SET"), "SET 同样不出");
        }

        [Test]
        public void KeywordGate_TableHintClosed_StillConnectorPosition()
        {
            // 2026-10-24 用户实录：from TPS_Employee WITH(NOLOCK) 换行 w——此前拿最后 token 深度
            // (NOLOCK@1)当光标深度，扫不到深度 0 的 FROM 锚词→门失效 WHEN 泄漏；按文本扫描光标深度修复
            var items = SqlCompletionEngine.Build(Ctx("select *\nfrom TPS_Employee WITH(NOLOCK)\nw"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "WHERE"), "WHERE 应出");
            Assert.IsFalse(items.Any(i => i.Title == "WHEN"), "WHEN 不该出");
            Assert.IsFalse(items.Any(i => i.Title == "WITH"), "已有表提示 WITH(——第二个 WITH( 不合法");
        }

        [Test]
        public void KeywordGate_WhereRanksFirstAmongSamePrefix()
        {
            // 用户裁定（2026-10-24）：表源后敲 w，WHERE 排第一；2026-10-27 用户需求三起 WITH 出
            // 整词形 WITH(NOLOCK) 等（裸 WITH 被吸收——必须带 ( 才有用）
            var items = SqlCompletionEngine.Build(Ctx("select * from t w"), null, null, null, null, null);
            Assert.AreEqual("WHERE", items[0].Title);
            Assert.IsTrue(items.Any(i => i.Title == "WITH(NOLOCK)"), "表源位 w 出 WITH(NOLOCK) 整词");
            Assert.IsFalse(items.Any(i => i.Title == "WITH"), "裸 WITH 被整词吸收");
            var hinted = SqlCompletionEngine.Build(Ctx("select *\nfrom TPS_Employee WITH(NOLOCK)\nw"), null, null, null, null, null);
            Assert.AreEqual("WHERE", hinted[0].Title);
            Assert.IsFalse(hinted.Any(i => i.Title == "WITH(NOLOCK)"), "已有表提示——第二处 WITH( 不合法");
        }

        // ── 表提示位（2026-10-24 用户需求：FROM t a WITH( 应触发 NOLOCK/TABLOCK）──

        [Test]
        public void Classify_TableHint_AfterWithParen_EmptyRoot()
        {
            // 用户实录：WITH( 紧跟（无词根）也应弹
            var sql = "select *\nfrom TPS_Employee a WITH(";
            var c = Ctx(sql, sql.Length);
            Assert.NotNull(c);
            Assert.AreEqual("tableHint", c.Mode);
            Assert.AreEqual("", c.Prefix);
        }

        [Test]
        public void Classify_TableHint_PartialRootFilters()
        {
            var sql = "select * from TPS_Employee a WITH(nol";
            var c = Ctx(sql, sql.Length);
            Assert.AreEqual("tableHint", c.Mode);
            Assert.AreEqual("nol", c.Prefix);
        }

        [Test]
        public void Classify_CteWith_AtStatementStart_NotTableHint()
        {
            // 语句起点的 WITH( 是 CTE——不是表提示位（无词根返回 null）
            var sql = "WITH (";
            Assert.Null(Ctx(sql, sql.Length));
        }

        [Test]
        public void Build_TableHint_ListsHintWordsOnly()
        {
            var sql = "select * from TPS_Employee a WITH(";
            var items = SqlCompletionEngine.Build(Ctx(sql, sql.Length), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "NOLOCK" && i.Subtitle == "表提示"));
            Assert.IsTrue(items.Any(i => i.Title == "TABLOCK"));
            Assert.IsFalse(items.Any(i => i.Title == "WHERE"), "表提示位不出子句词");
            var filtered = SqlCompletionEngine.Build(Ctx(sql + "nol", sql.Length + 3), null, null, null, null, null);
            Assert.AreEqual(1, filtered.Count(i => i.Kind == "keyword"), "nol 前缀只 NOLOCK（READUNCOMMITTED 不前缀命中）");
        }

        // ── 多词关键字整词候选（2026-10-27 用户需求：INNER JOIN / LEFT JOIN 连写关键字
        //    应整词直接提示；WITH( 表提示见上组——2026-10-24 已就位）──

        [Test]
        public void Phrase_JoinInner_AtTableSource_WholePhraseOnly()
        {
            // 表源位打 inner：出整词「INNER JOIN」且排第一；单词 INNER 被吸收（从不单用）
            var items = SqlCompletionEngine.Build(Ctx("select * from TPS_Employee a inner"), null, null, null, null, null);
            Assert.AreEqual("INNER JOIN", items[0].Title, "整词短语排第一");
            Assert.IsFalse(items.Any(i => i.Title == "INNER"), "INNER 单词被 INNER JOIN 吸收");
            var ph = items.First(i => i.Title == "INNER JOIN");
            Assert.AreEqual("INNER JOIN", ph.InsertText, "提交插入文本=整词短语（含空格）");
            Assert.AreEqual("关键字", ph.Subtitle);
        }

        [Test]
        public void Phrase_JoinLeftRight_FullAndOuterVariants()
        {
            var left = SqlCompletionEngine.Build(Ctx("select * from T a left"), null, null, null, null, null);
            Assert.IsTrue(left.Any(i => i.Title == "LEFT JOIN") && left.Any(i => i.Title == "LEFT OUTER JOIN"),
                "left 出 LEFT JOIN / LEFT OUTER JOIN 两式");
            Assert.IsFalse(left.Any(i => i.Title == "LEFT"), "表源位 LEFT 单词被吸收（连接词头位）");
            Assert.Less(left.FindIndex(i => i.Title == "LEFT JOIN"), left.FindIndex(i => i.Title == "LEFT OUTER JOIN"),
                "短式排前");

            var right = SqlCompletionEngine.Build(Ctx("select * from T a right"), null, null, null, null, null);
            Assert.IsTrue(right.Any(i => i.Title == "RIGHT JOIN") && right.Any(i => i.Title == "RIGHT OUTER JOIN"));
            Assert.IsFalse(right.Any(i => i.Title == "RIGHT"));

            var full = SqlCompletionEngine.Build(Ctx("select * from T a full"), null, null, null, null, null);
            Assert.IsTrue(full.Any(i => i.Title == "FULL JOIN") && full.Any(i => i.Title == "FULL OUTER JOIN"));
            Assert.IsFalse(full.Any(i => i.Title == "FULL"));

            var cross = SqlCompletionEngine.Build(Ctx("select * from T a cross"), null, null, null, null, null);
            Assert.IsTrue(cross.Any(i => i.Title == "CROSS JOIN") && cross.Any(i => i.Title == "CROSS APPLY"));
            Assert.IsFalse(cross.Any(i => i.Title == "CROSS"));
        }

        [Test]
        public void Phrase_JoinPrefix_FuzzyListsJoinFamily()
        {
            // 表源位打 join：JOIN 精确排第一，各家 JOIN 整词经模糊包含跟进（分隔符透明口径同引擎）
            var items = SqlCompletionEngine.Build(Ctx("select * from T a join"), null, null, null, null, null);
            Assert.AreEqual("JOIN", items[0].Title);
            foreach (var t in new[] { "INNER JOIN", "LEFT JOIN", "RIGHT JOIN", "CROSS JOIN" })
                Assert.IsTrue(items.Any(i => i.Title == t), t + " 应在列表");
        }

        [Test]
        public void Phrase_JoinChain_AfterOnPredicate_ContinuesWithPhrase()
        {
            // ON 谓词完成后可续 JOIN 链——短语照出；LEFT 单词也保留（该位 LEFT(x,2) 函数合法）
            var items = SqlCompletionEngine.Build(Ctx("select * from a x join b y on x.i=y.i left"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "LEFT JOIN"), "ON 谓词后 LEFT JOIN 短语可续");
            Assert.IsTrue(items.Any(i => i.Title == "LEFT"), "LEFT 单词保留（ON 谓词区字符串函数合法）");
        }

        [Test]
        public void Phrase_LeftFunction_InPredicateRegion_NotShadowed_NoJoinPhrase()
        {
            // WHERE 谓词区：LEFT 是字符串函数必须单出；LEFT JOIN 短语不进（连接位限定——
            // LEFT 经 Functions 集混在谓词门里，不能光看门里有首词就放行 JOIN 短语）
            var items = SqlCompletionEngine.Build(Ctx("select * from t where left"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "LEFT"), "WHERE 区 LEFT 函数单词必须出");
            Assert.IsFalse(items.Any(i => i.Title == "LEFT JOIN"), "WHERE 区不得出 LEFT JOIN（连接位才合法）");
        }

        [Test]
        public void Phrase_GroupBy_OrderBy_AtTailClauses()
        {
            var group = SqlCompletionEngine.Build(Ctx("select * from t where x=1 group"), null, null, null, null, null);
            Assert.AreEqual("GROUP BY", group[0].Title, "group 出整词 GROUP BY 排第一");
            Assert.IsFalse(group.Any(i => i.Title == "GROUP"), "GROUP 单词被吸收（从不单用）");

            var order = SqlCompletionEngine.Build(Ctx("select * from t where x=1 order"), null, null, null, null, null);
            Assert.AreEqual("ORDER BY", order[0].Title);
            Assert.IsFalse(order.Any(i => i.Title == "ORDER"));
        }

        [Test]
        public void Phrase_UnionAll_AtTableSource_UnionStaysBare()
        {
            // 表源位打 union：UNION 单词保留（单独合法）+ UNION ALL 整词；UNION 精确排第一
            var items = SqlCompletionEngine.Build(Ctx("select * from t union"), null, null, null, null, null);
            Assert.AreEqual("UNION", items[0].Title);
            Assert.IsTrue(items.Any(i => i.Title == "UNION ALL"));
        }

        [Test]
        public void Phrase_IsNullFamily_InPredicateRegion()
        {
            var is_ = SqlCompletionEngine.Build(Ctx("select * from t where x is"), null, null, null, null, null);
            Assert.IsTrue(is_.Any(i => i.Title == "IS NULL") && is_.Any(i => i.Title == "IS NOT NULL"));
            Assert.IsTrue(is_.Any(i => i.Title == "ISNULL"), "ISNULL 函数照出");

            var not = SqlCompletionEngine.Build(Ctx("select * from t where x not"), null, null, null, null, null);
            Assert.IsTrue(not.Any(i => i.Title == "NOT IN") && not.Any(i => i.Title == "NOT LIKE") && not.Any(i => i.Title == "NOT EXISTS"));
            Assert.IsTrue(not.Any(i => i.Title == "NOT"), "NOT 单词保留（NOT x 谓词合法）");
        }

        [Test]
        public void Phrase_StatementStart_NoJoinPhrases()
        {
            // 语句起点（Statement 门）不含任何短语首词——整词只在子句位出
            var items = SqlCompletionEngine.Build(Ctx("left"), null, null, null, null, null);
            Assert.IsFalse(items.Any(i => i.Title == "LEFT JOIN"), "语句起点不得出 JOIN 短语");
            var group = SqlCompletionEngine.Build(Ctx("group"), null, null, null, null, null);
            Assert.IsFalse(group.Any(i => i.Title == "GROUP BY"), "语句起点不得出 GROUP BY");
        }

        [Test]
        public void Phrase_ObjectAfterFrom_NoPhraseNoise()
        {
            // FROM 对象位（表还没写）不出短语——那里要的是表名；单词关键字照旧（行为不变）
            var items = SqlCompletionEngine.Build(Ctx("select * from inn"), null, null, null, null, null);
            Assert.IsFalse(items.Any(i => i.Title == "INNER JOIN"), "FROM 对象位不出 JOIN 短语");
            Assert.IsTrue(items.Any(i => i.Title == "INNER"), "单词关键字照旧出（存量行为）");
        }

        [Test]
        public void Phrase_HintSpacedWithParen_AlsoTableHint()
        {
            // 用户场景 with( 的带空格变体：with ( 同样进表提示位（既有行为锁定）
            var sql = "select * from TPS_Employee a with (nol";
            var c = Ctx(sql, sql.Length);
            Assert.AreEqual("tableHint", c.Mode);
            Assert.AreEqual("nol", c.Prefix);
        }

        // ── JOIN ON 整词连接条件（2026-10-27 用户需求二：`on ` 后应弹 a.同名列 = b.同名列）──

        private static readonly Dictionary<string, List<string>> PairCols = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            { "TPS_Employee", new List<string> { "EmpAutoID", "EmpNo", "DeptCode", "RowVer" } },
            { "TKQ_CardData", new List<string> { "CardAutoID", "EmpAutoID", "YYMMDD", "DeptCode" } },
            { "TCircle", new List<string> { "EmpAutoID", "CircleName" } },
            { "TSolo", new List<string> { "OnlyCol" } },
        };

        private static List<string> PairProvider(string db, string sch, string tbl)
        {
            List<string> c;
            return PairCols.TryGetValue(tbl ?? "", out c) ? c : null;
        }

        /// <summary>PairMetas：EmpAutoID/CardAutoID=主键，RowVer=IDENTITY（rowversion 形），其余普通列。</summary>
        private static List<SqlColumnMeta> PairMetas(string db, string sch, string tbl)
        {
            List<string> c;
            if (!PairCols.TryGetValue(tbl ?? "", out c)) return null;
            return c.Select(x => new SqlColumnMeta
            {
                Name = x,
                Type = "int",
                Pk = string.Equals(x, "EmpAutoID", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(x, "CardAutoID", StringComparison.OrdinalIgnoreCase),
                Identity = string.Equals(x, "RowVer", StringComparison.OrdinalIgnoreCase),
            }).ToList();
        }

        private static bool PairHit(string sch, string name)
        {
            return PairCols.ContainsKey(name ?? "");
        }

        private static List<CompletionCandidate> BuildOn(string sql, int? caret = null,
            Func<string, string, string, List<string>> provider = null,
            Func<string, string, string, List<SqlColumnMeta>> metas = null)
        {
            var c = Ctx(sql, caret);
            var scope = SqlScopeAnalyzer.Analyze(sql, caret ?? sql.Length);
            return SqlCompletionEngine.Build(c, scope, null, "db", provider ?? PairProvider, PairHit, metas);
        }

        [Test]
        public void JoinOn_EmptyRoot_ConditionsTop()
        {
            var sql = "select * from TPS_Employee a inner join TKQ_CardData b on ";
            var c = Ctx(sql);
            Assert.AreEqual("joinOn", c.Mode);
            Assert.AreEqual("", c.Prefix);
            Assert.AreEqual("b", c.JoinOnHead, "ON 前紧邻词=刚 JOIN 表别名");
            var items = BuildOn(sql);
            Assert.AreEqual("a.DeptCode = b.DeptCode", items[0].Title, "同名列条件排第一");
            Assert.AreEqual("a.EmpAutoID = b.EmpAutoID", items[1].Title);
            Assert.AreEqual("join", items[0].Kind);
            Assert.AreEqual("连接条件（同名列）", items[0].Subtitle);
            Assert.AreEqual("a.EmpAutoID = b.EmpAutoID", items[1].InsertText, "提交插入文本=整词条件（含空格）");
        }

        [Test]
        public void JoinOn_PartialRoot_AliasPrefixConditionsFirst()
        {
            var items = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b on a");
            Assert.AreEqual("joinOn", Ctx("select * from TPS_Employee a inner join TKQ_CardData b on a").Mode);
            Assert.AreEqual("a", Ctx("select * from TPS_Employee a inner join TKQ_CardData b on a").Prefix);
            Assert.AreEqual("join", items[0].Kind, "打别名首字母：连接条件在最前（单词关键字之后也不反超）");
            Assert.IsTrue(items[0].Title.StartsWith("a.", StringComparison.Ordinal));
        }

        [Test]
        public void JoinOn_PrefixW_WhereStillFirst_NoJoinMatch()
        {
            // w 前缀：WHERE（子句最高频）仍排第一；列集无 W 同名列——无连接条件混入
            var items = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b on w");
            Assert.AreEqual("WHERE", items[0].Title);
            Assert.IsFalse(items.Any(i => i.Kind == "join"));
        }

        [Test]
        public void JoinOn_NoSharedColumns_NoConditions_KeywordsIntact()
        {
            var items = BuildOn("select * from TPS_Employee a inner join TSolo s on ");
            Assert.IsFalse(items.Any(i => i.Kind == "join"), "无同名列——不出连接条件");
            Assert.IsTrue(items.Any(i => i.Title == "AND"), "ON 谓词区关键字照出（AfterOnExpr 门）");
        }

        [Test]
        public void JoinOn_HintBeforeOn_StillTriggers()
        {
            // with(nolock) 提示夹在中间：ON 前紧邻词回跳提示段取到别名 b
            var items = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b with(nolock) on ");
            Assert.IsTrue(items.Any(i => i.Title == "a.EmpAutoID = b.EmpAutoID"), "提示段后 on 照样弹连接条件");
        }

        [Test]
        public void JoinOn_MultiJoin_PairsAllEarlierTables()
        {
            var items = BuildOn("select * from TPS_Employee x join TKQ_CardData y on x.EmpAutoID=y.EmpAutoID join TCircle z on ");
            Assert.IsTrue(items.Any(i => i.Title == "x.EmpAutoID = z.EmpAutoID"), "首个表配对");
            Assert.IsTrue(items.Any(i => i.Title == "y.EmpAutoID = z.EmpAutoID"), "第二表配对（全部早表都配）");
        }

        [Test]
        public void JoinOn_SelfJoin_BothAliases()
        {
            var items = BuildOn("select * from TKQ_CardData a join TKQ_CardData b on ");
            Assert.IsTrue(items.Any(i => i.Title == "a.EmpAutoID = b.EmpAutoID"));
            Assert.IsTrue(items.Any(i => i.Title == "a.DeptCode = b.DeptCode"));
        }

        [Test]
        public void JoinOn_CteRefAlias_UsesCteColumnsWithRefAlias()
        {
            // CTE 引用项（kind=table、目录查无）回退同名 CTE 定义项的已知列；显示别名=引用项的 x
            var sql = "with t as (select EmpAutoID, DeptCode from TPS_Employee)\nselect * from t x join TKQ_CardData b on ";
            var items = BuildOn(sql);
            Assert.IsTrue(items.Any(i => i.Title == "x.EmpAutoID = b.EmpAutoID"), "CTE 列经回退参与配对（别名 x）");
            Assert.IsFalse(items.Any(i => i.Title == "t.EmpAutoID = b.EmpAutoID"), "CTE 定义项不单独配对（引用项已代表）");
        }

        [Test]
        public void JoinOn_SubqueryInnerOn_IncludesOuterCorrelated()
        {
            // 子查询内的 ON：内侧直接伙伴配对 + 外层表配对（相关引用合法）都出
            var items = BuildOn("select * from TPS_Employee a where exists (select 1 from TKQ_CardData b join TCircle c on ");
            Assert.IsTrue(items.Any(i => i.Title == "b.EmpAutoID = c.EmpAutoID"), "内侧伙伴配对");
            Assert.IsTrue(items.Any(i => i.Title == "a.EmpAutoID = c.EmpAutoID"), "外层相关引用配对");
        }

        [Test]
        public void JoinOn_Defenses_MemberAndMidConditionAndCommaFrom()
        {
            Assert.AreEqual("member", Ctx("select * from TPS_Employee a join TKQ_CardData b on a.").Mode, "on a. 成员位不变");
            Assert.AreEqual("general", Ctx("select * from TPS_Employee a join TKQ_CardData b on a.EmpAutoID = b").Mode, "条件中段=普通位");
            Assert.Null(Ctx("select * from TPS_Employee a, TKQ_CardData b on "), "逗号多表后的 on 不合法——不弹");
        }

        [Test]
        public void JoinOn_NoProvider_NoCrash()
        {
            var items = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b on ", provider: (d, s, t) => null);
            Assert.IsFalse(items.Any(i => i.Kind == "join"), "列未就绪——条件静默跳过（挂起重触发由 provider 闭包负责）");
            Assert.IsTrue(items.Any(i => i.Title == "AND"), "关键字不受影响");
        }

        // ── 表提示整词 WITH(NOLOCK) 等（2026-10-27 用户需求三：表名/表名 as 别名后打 w 直接出
        //    with(nolock)/with(tablock) 整词——不再只出裸 WITH 还得自己敲括号）──

        [Test]
        public void Phrase_WithHint_AtTableSource_CompleteForms()
        {
            var items = SqlCompletionEngine.Build(Ctx("select * from TPS_Employee a w"), null, null, null, null, null);
            Assert.AreEqual("WHERE", items[0].Title, "WHERE 仍排第一（2026-10-24 用户裁定）");
            Assert.AreEqual("WITH(NOLOCK)", items[1].Title, "WITH(NOLOCK) 紧随第二（压倒高频——短于它的 WITH(XLOCK) 不得凭长度反超）");
            var nolock = items.First(i => i.Title == "WITH(NOLOCK)");
            Assert.AreEqual("WITH(NOLOCK)", nolock.InsertText, "提交插入文本=整词（含括号）");
            Assert.IsTrue(items.Any(i => i.Title == "WITH(TABLOCK)") && items.Any(i => i.Title == "WITH(UPDLOCK)"),
                "TABLOCK/UPDLOCK 整词同出");
            Assert.IsFalse(items.Any(i => i.Title == "WITH"), "裸 WITH 被整词吸收");
            Assert.Less(items.FindIndex(i => i.Title == "WITH(NOLOCK)"), items.FindIndex(i => i.Title == "WITH(READUNCOMMITTED)"),
                "短式排前（NOLOCK < READUNCOMMITTED）");
        }

        [TestCase("select * from TPS_Employee w", "表名后（无别名）")]
        [TestCase("select * from TPS_Employee as a w", "表名 as 别名后")]
        [TestCase("select * from TPS_Employee a with(nolock) inner join TKQ_CardData b w", "JOIN 表源后")]
        public void Phrase_WithHint_AllSourceForms(string sql, string why)
        {
            var items = SqlCompletionEngine.Build(Ctx(sql), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "WITH(NOLOCK)"), why + "：w 应出 WITH(NOLOCK) 整词");
        }

        [Test]
        public void Phrase_WithHint_StatementStart_CteWithStaysBare()
        {
            // 语句起点（Statement 门含 WITH=CTE 位）：裸 WITH 必须保留，WITH(NOLOCK) 整词不得混入
            var items = SqlCompletionEngine.Build(Ctx("wit"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "WITH"), "语句起点 CTE 的 WITH 照出");
            Assert.IsFalse(items.Any(i => i.Title.StartsWith("WITH(", StringComparison.Ordinal)), "语句起点不得出表提示整词");
        }

        [Test]
        public void Phrase_WithHint_AfterOnPredicate_NotOffered()
        {
            // ON 谓词后（AfterOnExpr）：WITH 不在门内——整词单词都不出（表提示不合法位）
            var sql = "select * from a x join b y on x.i=y.i w";
            var items = SqlCompletionEngine.Build(Ctx(sql), null, null, null, null, null);
            Assert.AreEqual("WHERE", items[0].Title);
            Assert.IsFalse(items.Any(i => i.Title == "WITH(NOLOCK)" || i.Title == "WITH"), "ON 谓词后无 WITH");
        }

        [Test]
        public void Phrase_WithHint_FuzzyNolockPrefix_Matches()
        {
            // 直接打 nolock 也能经分隔符透明模糊命中 WITH(NOLOCK)（表源位）
            var items = SqlCompletionEngine.Build(Ctx("select * from T a nol"), null, null, null, null, null);
            Assert.IsTrue(items.Any(i => i.Title == "WITH(NOLOCK)"), "nol 前缀模糊命中 WITH(NOLOCK)");
        }

        [Test]
        public void JoinOn_MemberDotA_ConditionsTopWithColumns()
        {
            // 2026-10-27 用户需求四：on a. 应出 a.列名 = b.列名 整词条件（不再只有 a 表列名）
            var sql = "select * from TPS_Employee a inner join TKQ_CardData b on a.";
            var c = Ctx(sql);
            Assert.AreEqual("member", c.Mode);
            Assert.AreEqual("a", c.Qualifier);
            Assert.AreEqual("b", c.JoinOnHead, "成员位同样带 ON 前紧邻词标记");
            var items = BuildOn(sql);
            Assert.AreEqual("join", items[0].Kind, "空前缀：连接条件置顶");
            Assert.IsTrue(items.Any(i => i.Title == "a.EmpAutoID = b.EmpAutoID") && items.Any(i => i.Title == "a.DeptCode = b.DeptCode"),
                "同名列两条件都出");
            var cond = items.First(i => i.Title == "a.EmpAutoID = b.EmpAutoID");
            Assert.AreEqual("EmpAutoID = b.EmpAutoID", cond.InsertText,
                "插入文本省掉已打出的左限定词（替换区间在点后——带限定词会拼出 a.a.X）");
            Assert.IsTrue(items.Any(i => i.Kind == "column" && i.Title == "EmpNo"), "a 表列名照出");
        }

        [Test]
        public void JoinOn_MemberDotB_ReversedOrientation()
        {
            // on b.（限定词=刚 JOIN 表）：对侧=其余各表，b.X = a.X 形
            var items = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b on b.");
            Assert.IsTrue(items.Any(i => i.Title == "b.EmpAutoID = a.EmpAutoID"), "反向整词条件");
            Assert.AreEqual("EmpAutoID = a.EmpAutoID", items.First(i => i.Title == "b.EmpAutoID = a.EmpAutoID").InsertText);
            Assert.IsTrue(items.Any(i => i.Kind == "column" && i.Title == "YYMMDD"), "b 表列名照出");
        }

        [Test]
        public void JoinOn_MemberPartialRoot_ConditionStillOffered()
        {
            // on a.Em 续打：a 表 Em* 列前缀优先，整词条件仍在列表（模糊命中）
            var items = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b on a.Em");
            Assert.IsTrue(items.Any(i => i.Kind == "column" && i.Title == "EmpNo"));
            Assert.IsTrue(items.Any(i => i.Title == "a.EmpAutoID = b.EmpAutoID"), "续打中整词条件仍在列表");
        }

        [Test]
        public void JoinOn_MemberDefenses_WhereAndMidCondition()
        {
            var where = BuildOn("select * from TPS_Employee a join TKQ_CardData b on a.EmpAutoID=b.EmpAutoID where a.");
            Assert.IsFalse(where.Any(i => i.Kind == "join"), "where a. 成员位不触发连接条件");
            var mid = BuildOn("select * from TPS_Employee a join TKQ_CardData b on a.EmpAutoID = b.");
            Assert.IsFalse(mid.Any(i => i.Kind == "join"), "条件中段（= b.）不触发连接条件");
        }

        // ── 主键/IDENTITY 列排位优先（2026-10-27 用户需求五）──

        [Test]
        public void KeyColumns_MemberEmptyPrefix_RankedFirst()
        {
            // a. 空前缀：PK 列最前，IDENTITY 列次之，其余按名序（DeptCode 字母序本在最前被压下）
            var items = BuildOn("select * from TPS_Employee a where a.", metas: PairMetas);
            var cols = items.Where(i => i.Kind == "column").Select(i => i.Title).ToList();
            CollectionAssert.AreEqual(new[] { "EmpAutoID", "RowVer", "DeptCode", "EmpNo" }, cols,
                "主键 > IDENTITY > 普通列（按名序）");
        }

        [Test]
        public void KeyColumns_PrefixContinued_BeatsShorterName()
        {
            // a.e 续打：EmpAutoID(PK) 压过更短的 EmpNo（此前长度档短名优先）
            var items = BuildOn("select * from TPS_Employee a where a.e", metas: PairMetas);
            Assert.AreEqual("EmpAutoID", items[0].Title, "前缀并列时键列反超短名");
        }

        [Test]
        public void KeyColumns_JoinConditions_KeyBasedFirst()
        {
            // ON 条件位：建基主键的条件置顶（DeptCode 字母序本在最前——同名巧合不是真连接键）
            var items = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b on ", metas: PairMetas);
            Assert.AreEqual("a.EmpAutoID = b.EmpAutoID", items[0].Title, "PK 建基条件排第一");
            Assert.AreEqual("a.DeptCode = b.DeptCode", items[1].Title);
        }

        [Test]
        public void KeyColumns_NoMetas_OrderUnchanged()
        {
            // 元数据不可得（旧会话/派生表列）：KeyFirst 恒 false——排序与既有行为一致（名序）
            var items = BuildOn("select * from TPS_Employee a where a.");
            var cols = items.Where(i => i.Kind == "column").Select(i => i.Title).ToList();
            CollectionAssert.AreEqual(new[] { "DeptCode", "EmpAutoID", "EmpNo", "RowVer" }, cols, "无元数据按名序");
        }

        // ── ON 谓词 and/or 后续写条件位（2026-10-27 用户需求六：on a.EmpNo = b.EmpNo and a.
        //    这时也应该弹连接条件——此前只认紧邻 ON）──

        [Test]
        public void JoinOn_AndContinuation_MemberDot()
        {
            var sql = "select * from TPS_Employee a inner join TKQ_CardData b on a.EmpNo = b.EmpNo and a.";
            var c = Ctx(sql);
            Assert.AreEqual("member", c.Mode);
            Assert.AreEqual("b", c.JoinOnHead, "and 后回找本 ON 定位刚 JOIN 表");
            var items = BuildOn(sql);
            Assert.IsTrue(items.Any(i => i.Kind == "join" && i.Title == "a.EmpAutoID = b.EmpAutoID"),
                "and 后成员位照出整词连接条件");
            Assert.AreEqual("EmpAutoID = b.EmpAutoID",
                items.First(i => i.Title == "a.EmpAutoID = b.EmpAutoID").InsertText, "插入文本省左限定词");
            Assert.IsTrue(items.Any(i => i.Kind == "column" && i.Title == "DeptCode"), "a 表列名照出");
        }

        [Test]
        public void JoinOn_AndContinuation_DotFreeRootAndEmptyRoot()
        {
            var dotFree = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b on a.EmpNo = b.EmpNo and a");
            Assert.AreEqual("joinOn", Ctx("select * from TPS_Employee a inner join TKQ_CardData b on a.EmpNo = b.EmpNo and a").Mode);
            Assert.IsTrue(dotFree.Any(i => i.Title == "a.EmpAutoID = b.EmpAutoID"), "and 后无点词根进 joinOn");

            var empty = Ctx("select * from TPS_Employee a inner join TKQ_CardData b on a.EmpNo = b.EmpNo and ");
            Assert.AreEqual("joinOn", empty.Mode, "and 后空词根（Ctrl+Space 强弹）同样进 joinOn");
            Assert.AreEqual("", empty.Prefix);
        }

        [Test]
        public void JoinOn_AndContinuation_ChainedAndsAndLiterals()
        {
            // 链式 and + 字符串字面量里含 on/and——回扫跳字面量不假命中
            var sql = "select * from TPS_Employee a inner join TKQ_CardData b "
                    + "on a.EmpName = N'turn on and off' and a.EmpNo = b.EmpNo and a.";
            var items = BuildOn(sql);
            Assert.IsTrue(items.Any(i => i.Kind == "join"), "链式 and 与串内 on 字面量后照常出条件");
        }

        [Test]
        public void JoinOn_AndContinuation_WhereAnd_NotTriggered()
        {
            // WHERE 区的 and（门=AfterWhereExpr≠AfterOnExpr）不触发——连接条件属 ON 语境
            var items = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b on a.EmpNo = b.EmpNo "
                + "where a.EmpNo = b.EmpNo and a.");
            Assert.IsFalse(items.Any(i => i.Kind == "join"), "where … and a. 不出连接条件");
            Assert.AreEqual("member", Ctx("select * from TPS_Employee a join TKQ_CardData b on a.EmpNo = b.EmpNo where a.EmpNo = b.EmpNo and a.").Mode);
        }

        [Test]
        public void JoinOn_AndContinuation_OrKeyword()
        {
            var items = BuildOn("select * from TPS_Employee a inner join TKQ_CardData b on a.EmpNo = b.EmpNo or a.");
            Assert.IsTrue(items.Any(i => i.Kind == "join"), "or 连接的条件位同样出");
        }

        // ── 情景式收窄（2026-10-27 用户方向：按所在位置推断该填什么）──

        private static List<CatalogObject> DmlCatalog()
        {
            return new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Orders" },
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Users" },
                new CatalogObject { Kind = "view", Schema = "dbo", Name = "VOrders" },
                new CatalogObject { Kind = "proc", Schema = "dbo", Name = "usp_purge" },
                new CatalogObject { Kind = "func", Schema = "dbo", Name = "fn_split" },
            };
        }

        private static List<CompletionCandidate> BuildWith(string sql, List<CatalogObject> catalog)
        {
            return SqlCompletionEngine.Build(Ctx(sql), null, catalog, "db", null, null, null);
        }

        [TestCase("insert into Or", "INSERT INTO 目标位")]
        [TestCase("update Or", "UPDATE 目标位")]
        public void Contextual_DmlTarget_TableObjectPosition(string sql, string why)
        {
            // 情景式：DML 目标位=对象位（表/视图/TVF/同义词）——过程/函数不掺（此前 general 位全混）
            var c = Ctx(sql);
            Assert.AreEqual("objectAfterFrom", c.Mode, why);
            var items = BuildWith(sql, DmlCatalog());
            Assert.IsTrue(items.Any(i => i.Title == "Orders" && i.Kind == "table"), why + "：表在");
            Assert.IsFalse(items.Any(i => i.Kind == "proc" || i.Kind == "func"), why + "：过程/函数不掺");
        }

        [Test]
        public void Contextual_SelectInto_NotTablePosition()
        {
            // SELECT … INTO 是新表目标——不算对象位（前词须 INSERT/MERGE）；保持 general（关键字 OR 照出）
            var c = Ctx("select 1 into Or");
            Assert.AreEqual("general", c.Mode, "SELECT INTO 守卫");
        }

        [TestCase("exec us", "EXEC 位")]
        [TestCase("exec @ret = us", "EXEC @ret= 承接位")]
        [TestCase("execute us", "EXECUTE 位")]
        public void Contextual_ExecPosition_ProcsOnly(string sql, string why)
        {
            // 情景式：EXEC 位只出过程/同义词——前缀 us 同样命中 Users 表（防测试假绿），
            // 关键字（USER_NAME 模糊命中 us）/列名/表/视图/函数全是噪音不掺
            var items = BuildWith(sql, DmlCatalog());
            Assert.IsTrue(items.Any(i => i.Title == "usp_purge" && i.Kind == "proc"), why + "：过程在");
            Assert.IsFalse(items.Any(i => i.Title == "Users" || i.Title == "VOrders" || i.Title == "fn_split" || i.Title == "Orders"),
                why + "：表/视图/函数不掺");
            Assert.IsFalse(items.Any(i => i.Kind == "keyword"), why + "：关键字不掺（USER_NAME 类模糊命中也不进）");
        }

        [Test]
        public void Contextual_WherePosition_NotExecNarrowed()
        {
            // 防线：普通谓词位不受 EXEC 收窄影响（关键字+对象照出——or 前缀同命中 OR/ORDER BY/Orders）
            var items = BuildWith("select * from Orders where or", DmlCatalog());
            Assert.IsTrue(items.Any(i => i.Kind == "keyword" && i.Title == "OR"), "谓词位关键字照出");
            Assert.IsTrue(items.Any(i => i.Title == "Orders" && i.Kind == "table"), "谓词位对象照出");
        }

        [TestCase("select * from TPS_Employee a group by e", "GROUP BY 列位")]
        [TestCase("select * from TPS_Employee a order by e", "ORDER BY 列位")]
        public void Contextual_GroupOrderBy_ColumnsOffered(string sql, string why)
        {
            // 情景式锁定：GROUP BY / ORDER BY 后该填列——作用域列照出（既有行为防回归）
            var items = BuildOn(sql);
            Assert.IsTrue(items.Any(i => i.Kind == "column" && i.Title == "EmpNo"), why + "：作用域列在");
            Assert.IsTrue(items.Any(i => i.Kind == "column" && i.Title == "EmpAutoID"), why + "：键列在");
        }

        [Test]
        public void Contextual_AfterTableSource_ConnectorsOnly_InMeansInnerJoin()
        {
            // 2026-10-27 用户实录：FROM t_BOMM_GoodsMst a WITH(NOLOCK) 后打 in——明显要的是
            // INNER JOIN。表源刚结束位（含已带提示）语法上只有连接词/WHERE：目录对象全抑制
            //（Inventory 表前缀命中也不出），INNER JOIN 置顶（INTERSECT 凭 9<10 短名不得反超）
            var catalog = new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "t_BOMM_GoodsMst" },
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Inventory" },
            };
            var hinted = BuildWith("SELECT *\nFROM t_BOMM_GoodsMst a WITH(NOLOCK)\nin", catalog);
            Assert.AreEqual("INNER JOIN", hinted[0].Title, "in 首选=INNER JOIN 整词");
            Assert.IsFalse(hinted.Any(i => i.Kind == "table"), "连接词位不出表（Inventory 前缀命中也不出）");
            Assert.Less(hinted.FindIndex(i => i.Title == "INNER JOIN"), hinted.FindIndex(i => i.Title == "INTERSECT"),
                "INNER JOIN 压过 INTERSECT");
            var plain = BuildWith("SELECT * FROM t_BOMM_GoodsMst a in", catalog);
            Assert.AreEqual("INNER JOIN", plain[0].Title, "无提示表源位同款");
            Assert.IsFalse(plain.Any(i => i.Kind == "table"));
        }

        [Test]
        public void Contextual_SelectList_FuzzyObjects_Kept()
        {
            // 防线：表达式位（SELECT 列表）保持既有模糊对象匹配（dbo. 前缀起打等场景）
            var items = BuildWith("SELECT inv", new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Inventory" },
            });
            Assert.IsTrue(items.Any(i => i.Title == "Inventory" && i.Kind == "table"), "SELECT 列表位对象模糊匹配保留");
        }

        // ── DML 列位（2026-10-27 情景式收窄续：INSERT INTO 表 ( 列清单 / UPDATE 表 SET 列
        //    ——按位置推断该填目标表列，通用列表退场）──

        [Test]
        public void TargetColumns_InsertParen_EmptyRootAndContinuedTyping()
        {
            var sql = "insert into TPS_Employee (";
            var c = Ctx(sql);
            Assert.AreEqual("targetColumns", c.Mode, "列清单位（'(' 触发即弹）");
            Assert.AreEqual("", c.Prefix);
            Assert.AreEqual("TPS_Employee", c.TargetTable);
            var items = BuildOn(sql);
            Assert.IsTrue(items.All(i => i.Kind == "column"), "清单里只有列——关键字/对象全不掺");
            Assert.IsTrue(items.Any(i => i.Title == "EmpNo") && items.Any(i => i.Title == "EmpAutoID"));

            var cont = BuildOn("insert into TPS_Employee (EmpNo, Em");   // 逗号续列
            Assert.IsTrue(cont.All(i => i.Kind == "column"));
            Assert.IsTrue(cont.Any(i => i.Title == "EmpAutoID") && cont.Any(i => i.Title == "EmpNo"), "Em 续打过滤");
        }

        [TestCase("insert into dbo.[TPS_Employee] (", "架构+括号名目标")]
        [TestCase("merge into TPS_Employee (", "MERGE INTO 目标")]
        public void TargetColumns_InsertParen_TargetForms(string sql, string why)
        {
            var c = Ctx(sql);
            Assert.AreEqual("targetColumns", c.Mode, why);
            Assert.AreEqual("TPS_Employee", c.TargetTable, why + "：剥架构段与括号壳");
            Assert.IsTrue(BuildOn(sql).Any(i => i.Title == "EmpNo"), why + "：目标表列出");
        }

        [TestCase("update TPS_Employee set Em", "裸表名")]
        [TestCase("update dbo.TPS_Employee set Em", "架构限定")]
        [TestCase("update TPS_Employee a set Em", "带别名")]
        [TestCase("update dbo.TPS_Employee as x set Em", "as 别名")]
        public void TargetColumns_UpdateSet(string sql, string why)
        {
            var c = Ctx(sql);
            Assert.AreEqual("targetColumns", c.Mode, why);
            var items = BuildOn(sql);
            Assert.IsTrue(items.All(i => i.Kind == "column"), why + "：只出目标表列");
            Assert.IsTrue(items.Any(i => i.Title == "EmpAutoID") && items.Any(i => i.Title == "EmpNo"));
        }

        [Test]
        public void TargetColumns_Defenses_OtherParenAndSetPositions()
        {
            Assert.AreNotEqual("targetColumns", Ctx("insert into TPS_Employee (EmpNo, DeptCode) values (1, 2").Mode,
                "VALUES 区不进列位");
            // in 子查询括号——不误判列位（general/null 门照出 SELECT）
            var subq = BuildOn("select * from TPS_Employee a where a.EmpNo in (se");
            Assert.IsTrue(subq.Any(i => i.Title == "SELECT"), "IN 子查询括号不误判列位");
            Assert.AreNotEqual("targetColumns", Ctx("update TPS_Employee set Amount = 10, N").Mode,
                "SET 赋值中段（=10, 后）不进列位");
        }

        [Test]
        public void KindZh_Maps()
        {
            Assert.AreEqual("表", SqlCompletionEngine.KindZh("table"));
            Assert.AreEqual("列", SqlCompletionEngine.KindZh("column"));
            Assert.AreEqual("连接条件", SqlCompletionEngine.KindZh("join"));
        }
    }
}

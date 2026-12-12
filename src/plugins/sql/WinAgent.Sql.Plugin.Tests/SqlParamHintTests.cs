using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SW = System.Windows;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>参数提示引擎判定矩阵（S1，2026-10-27 实施方案 §1/§7——纯逻辑无库：有界窗口
    /// 正向词法的 exec 位/call 位全形态）。</summary>
    [TestFixture]
    public class SqlParamHintEngineTests
    {
        private static SqlCompletionEngine.ParamHintContext C(string text, int? caret = null)
        {
            return SqlCompletionEngine.ClassifyParamHint(text, caret ?? text.Length);
        }

        [Test]
        public void Exec_JustAfterName_BareName()
        {
            var c = C("EXEC usp_demo");
            Assert.NotNull(c);
            Assert.AreEqual("exec", c.Mode);
            Assert.AreEqual("usp_demo", c.Name);
            Assert.Null(c.Schema);
            Assert.AreEqual(0, c.ArgIndex);
            Assert.IsTrue(c.JustAfterName, "光标紧贴名字尾=主触发形态（§1.1.6）");
            Assert.AreEqual(5, c.NameStart);
        }

        [Test]
        public void Exec_AfterSpace_SchemaQualified()
        {
            var c = C("EXEC dbo.usp_demo ");
            Assert.NotNull(c);
            Assert.AreEqual("exec", c.Mode);
            Assert.AreEqual("dbo", c.Schema);
            Assert.AreEqual("usp_demo", c.Name);
            Assert.AreEqual(0, c.ArgIndex);
            Assert.IsFalse(c.JustAfterName);
        }

        [Test]
        public void Exec_MidParams_ArgIndexAdvances()
        {
            var c = C("EXEC dbo.usp_demo @a, @b");
            Assert.NotNull(c);
            Assert.AreEqual(1, c.ArgIndex, "一个分隔逗号=当前第 2 个参数");
        }

        [Test]
        public void Exec_StringCommaNotCounted_UnclosedStringLegal()
        {
            // 串内逗号不算 + 光标处未闭合字符串=合法进行中字面量（评审架构 P0-3：字符串是参数区合法形态）
            var c1 = C("EXEC usp @a, 'x,y', @b");
            Assert.NotNull(c1);
            Assert.AreEqual(2, c1.ArgIndex);
            var c2 = C("EXEC usp @p = 'abc");
            Assert.NotNull(c2, "未闭合字符串不灭灯");
            Assert.AreEqual(0, c2.ArgIndex);
        }

        [Test]
        public void Exec_ParenStyle_TopLevelCommasInsideWrapper()
        {
            var c = C("EXEC usp(@a, @b");
            Assert.NotNull(c);
            Assert.AreEqual(1, c.ArgIndex, "括号风格：包装括号内的逗号是分隔符");
        }

        [Test]
        public void Exec_NestedParenCommaNotCounted()
        {
            var c = C("EXEC usp @a, fn(1, 2), @b");
            Assert.NotNull(c);
            Assert.AreEqual(2, c.ArgIndex, "嵌套括号内逗号不算——当前第 3 参");
        }

        [Test]
        public void Exec_NewlineOrSemicolon_Terminates()
        {
            Assert.Null(C("EXEC usp @a\n, @b"), "换行即止（§0.7 单行限定）");
            Assert.Null(C("EXEC usp @a; SELECT 1"), "; 是语句边界——其后首词 SELECT 非 EXEC");
            Assert.Null(C("EXEC usp\n"), "名字后换行即止");
        }

        [Test]
        public void Exec_InStringOrComment_Suppressed()
        {
            Assert.Null(C("SELECT 'EXEC usp'"), "EXEC 在字符串内不弹（词法器整段单 token）");
            Assert.Null(C("/* EXEC usp */ EXEC2"), "注释内 EXEC 不认（EXEC2 非 EXEC）——exec 未命中且无括号");
            var c = C("/* c */ EXEC usp @a");
            Assert.NotNull(c, "语句边界后允许前导注释");
            Assert.AreEqual("usp", c.Name);
        }

        [Test]
        public void Exec_ReturnVariableForm()
        {
            var c = C("EXEC @ret = dbo.usp_x @a");
            Assert.NotNull(c, "EXEC @ret = 承接形（§1.1.4）");
            Assert.AreEqual("dbo", c.Schema);
            Assert.AreEqual("usp_x", c.Name);
            Assert.AreEqual(0, c.ArgIndex);
        }

        [Test]
        public void Exec_NotStatementStart_NoHint()
        {
            Assert.Null(C("SELECT 1 EXEC usp"), "EXEC 非语句首不判（T-SQL 语法本就限定语句首）");
            Assert.Null(C("EXEC "), "EXEC 后无名字");
        }

        [Test]
        public void Exec_LastStatementWins_BracketNameWithSpace()
        {
            var c = C("EXEC a @x; EXEC [my proc] @a");
            Assert.NotNull(c);
            Assert.AreEqual("my proc", c.Name, "括号名段内空格合法（]] 转义同理）");
            Assert.AreEqual(0, c.ArgIndex);
        }

        [Test]
        public void Exec_ThreePartName_DbPartExtracted()
        {
            var c = C("EXEC OtherDb.dbo.usp @a");
            Assert.NotNull(c);
            Assert.AreEqual("OtherDb", c.DbPart, "跨库段交调用方门（≠当前库不弹不查）");
            Assert.AreEqual("dbo", c.Schema);
            Assert.AreEqual("usp", c.Name);
            var two = C("exec dbo.usp2");
            Assert.NotNull(two);
            Assert.Null(two.DbPart);
            Assert.AreEqual("dbo", two.Schema);
        }

        [Test]
        public void Exec_CommentInsideRegion_Legal()
        {
            var c = C("EXEC usp @a /* c */, @b");
            Assert.NotNull(c);
            Assert.AreEqual(1, c.ArgIndex);
        }

        [Test]
        public void Call_FunctionParen_BasicAndCommas()
        {
            var c1 = C("SELECT dbo.fn_x(");
            Assert.NotNull(c1);
            Assert.AreEqual("call", c1.Mode);
            Assert.AreEqual("dbo", c1.Schema);
            Assert.AreEqual("fn_x", c1.Name);
            Assert.AreEqual(0, c1.ArgIndex);
            var c2 = C("SELECT dbo.fn_x(1, 'a,b'");
            Assert.AreEqual(1, c2.ArgIndex, "串内逗号不算");
            var c3 = C("SELECT dbo.f(@x, (SELECT 1, 2");   // 光标须在括号内——闭括号带上会推出栈
            Assert.NotNull(c3);
            Assert.AreEqual(1, c3.ArgIndex, "嵌套括号内逗号不算");
        }

        [Test]
        public void Call_InParen_NoHint()
        {
            Assert.Null(C("SELECT * FROM t WHERE c IN ("), "IN( 前是关键字不弹（普通谓词括号）");
            Assert.Null(C("SELECT * FROM t WITH ("), "WITH( 表提示位不归参数提示（候选链管辖）");
            Assert.Null(C("SELECT CASE WHEN x THEN 1 ELSE ("));
        }

        [Test]
        public void Call_Nested_InnermostParen()
        {
            // 名字避开关键字（inner/outer 是 T-SQL 关键字——( 前是关键字不弹是正确防线）
            var c = C("SELECT dbo.wrap(dbo.core(");
            Assert.NotNull(c);
            Assert.AreEqual("call", c.Mode);
            Assert.AreEqual("core", c.Name, "嵌套调用取最内层未闭合括号");
            Assert.AreEqual("dbo", c.Schema);
        }

        [Test]
        public void Call_NoParen_NoHint_MultilineArgsLegal()
        {
            Assert.Null(C("SELECT dbo.fn_x"), "无括号不成 call 位");
            var c = C("SELECT dbo.fn(\n  @a,");
            Assert.NotNull(c, "函数参数跨行合法（单行限定只限 exec 位）");
            Assert.AreEqual(1, c.ArgIndex);
        }

        [Test]
        public void Exec_PriorityOverCall_InSameConstruct()
        {
            var c = C("EXEC dbo.usp(@a");
            Assert.NotNull(c);
            Assert.AreEqual("exec", c.Mode, "EXEC 语境优先——proc( 括号风格按 exec 位计数");
            Assert.AreEqual(0, c.ArgIndex);
        }

        [Test]
        public void Window_ParamRegionBeyond2048_Characters()
        {
            // 参数区超长把 EXEC 挤出窗口（光标前 2048 字符）——不弹（§6 边界）
            var args = string.Concat(Enumerable.Repeat("@aaa,", 700));   // ~3500 字符
            var c = C("EXEC dbo.usp_far " + args);
            Assert.Null(c);
            var shortArgs = string.Concat(Enumerable.Repeat("@a,", 20)); // ~60 字符——窗口内正常
            var c2 = C("EXEC dbo.usp_near " + shortArgs);
            Assert.NotNull(c2);
            Assert.AreEqual(20, c2.ArgIndex);
        }
    }

    /// <summary>参数查询 SQL 构造 + 参数缓存三态（S2，方案 §2/§7——OBJECT_ID 参数化/别名/
    /// parameter_id=0/零参三态/负缓存纪律）。</summary>
    [TestFixture]
    public class SqlParamHintSqlAndCacheTests
    {
        [Test]
        public void ParametersSql_ParameterizedObjectId_NoColumnAlias()
        {
            var sql = SqlPaneState.ParametersSql("a]db");
            StringAssert.Contains("OBJECT_ID(@p0)", sql, "OBJECT_ID 参数化（评审 SQL P1-1——N'…' 手拼对含 ' 标识符有注入缝）");
            StringAssert.DoesNotContain("OBJECT_ID(N'", sql);
            StringAssert.Contains("[a]]db].sys.parameters", sql, "库段 QuoteId 括号转义");
            StringAssert.Contains("p.max_length", sql, "类型 CASE 用参数表别名 p（别名漂移防回归）");
            StringAssert.DoesNotContain("c.max_length", sql);
            StringAssert.Contains("p.parameter_id = 0", sql, "返回值行=parameter_id 0（微软文档口径，RET 标记）");
            StringAssert.Contains("'RET'", sql);
            StringAssert.Contains("p.is_output", sql);
        }

        [Test]
        public void ParameterParams_QuoteIdSegments_OnePartDefaultSchema()
        {
            Assert.AreEqual("[usp1]", SqlPaneState.ParameterParams(null, "usp1")[0].Value, "无架构=一段名交服务器默认架构解析");
            Assert.AreEqual("[sch].[usp2]", SqlPaneState.ParameterParams("sch", "usp2")[0].Value);
            Assert.AreEqual("[o'brien]", SqlPaneState.ParameterParams(null, "o'brien")[0].Value, "含 ' 的标识符在参数值里无害（SqlParameter 承载）");
        }

        [Test]
        public void LegacyParamsSql_ReturnRowId0_BothSites()
        {
            // 仓内两处先例同步修（评审 SQL P0-1：旧 =1 特判是死代码——返回值行实际是 0）
            StringAssert.Contains("p.parameter_id = 0", SqlMetaTools.ParamsSql("db"));
            StringAssert.Contains("p.parameter_id = 0", SqlDependencyWalker.ParamsSql("db", 4));
            StringAssert.Contains("(returns)", SqlMetaTools.ParamsSql("db"));
            StringAssert.Contains("p.max_length", SqlDependencyWalker.ParamsSql("db", 4));
        }

        [Test]
        public void Cache_TestQuery_Success_ParsesAndCaches()
        {
            var cache = new SqlCatalogCache(new SqlPaneState());
            SqlCatalogCache.TestQuery = (sql, pars) =>
            {
                var set = new SqlResultSet();
                set.Rows.Add(new List<string> { "", "int", null, "RET" });       // 标量函数返回值行（parameter_id=0）
                set.Rows.Add(new List<string> { "@a", "varchar(50)", null, null });
                set.Rows.Add(new List<string> { "@b", "int", "OUT", null });
                return new SqlBatchResult { Ok = true, Sets = { set } };
            };
            try
            {
                var metas = cache.GetParametersAsync("Db", "dbo", "usp1").GetAwaiter().GetResult();
                Assert.AreEqual(3, metas.Count);
                Assert.IsTrue(metas[0].IsReturn);
                Assert.AreEqual("@a", metas[1].Name);
                Assert.AreEqual("varchar(50)", metas[1].Type);
                Assert.AreEqual("OUT", metas[2].Out);
                var peek = cache.TryGetParameters("Db", "dbo", "usp1");
                Assert.AreEqual(3, peek.Count, "成功入缓存——TryGet 窥视命中");
            }
            finally { SqlCatalogCache.TestQuery = null; }
        }

        [Test]
        public void Cache_ZeroRows_IsSuccess_EmptyListCached()
        {
            // 三态纪律（评审架构 P1-5）：零参过程=正常成功态——成功 0 行也写缓存，TryGet 返空清单
            var cache = new SqlCatalogCache(new SqlPaneState());
            SqlCatalogCache.TestQuery = (sql, pars) => new SqlBatchResult { Ok = true, Sets = { new SqlResultSet() } };
            try
            {
                var metas = cache.GetParametersAsync("Db", "dbo", "usp_zero").GetAwaiter().GetResult();
                Assert.NotNull(metas);
                Assert.AreEqual(0, metas.Count);
                var peek = cache.TryGetParameters("Db", "dbo", "usp_zero");
                Assert.NotNull(peek, "空清单已入缓存——null 才是未就绪");
                Assert.AreEqual(0, peek.Count);
            }
            finally { SqlCatalogCache.TestQuery = null; }
        }

        [Test]
        public void Cache_Busy_ReturnsNull_NotPoisoned()
        {
            var st = new SqlPaneState();
            var cache = new SqlCatalogCache(st);
            using (st.TestHoldGate())
            {
                var r = cache.GetParametersAsync("Db", "dbo", "T").GetAwaiter().GetResult();
                Assert.Null(r, "串行闸忙=可重试（null），不入负缓存（列款载重行照抄）");
            }
            Assert.Null(cache.TryGetParameters("Db", "dbo", "T"), "未入缓存也未负缓存");
        }

        [Test]
        public void Cache_TrueFailure_NegativeCachedUntilExpiry()
        {
            var cache = new SqlCatalogCache(new SqlPaneState());   // 未连接：真失败
            SqlCatalogCache.ColumnMissExpiry = TimeSpan.FromHours(1);
            try
            {
                var r1 = cache.GetParametersAsync("DbX", "dbo", "T1").GetAwaiter().GetResult();
                Assert.NotNull(r1);
                Assert.AreEqual(0, r1.Count, "真失败→空清单（负缓存语义）");
                var r2 = cache.GetParametersAsync("DbX", "dbo", "T1").GetAwaiter().GetResult();
                Assert.AreEqual(0, r2.Count, "窗内再查命中负缓存（无异常即过）");
            }
            finally { SqlCatalogCache.ColumnMissExpiry = TimeSpan.FromSeconds(5); }
        }

        [Test]
        public void Cache_TestSeed_InvalidateAll_ClearsParams()
        {
            var cache = new SqlCatalogCache(new SqlPaneState());
            cache.TestSeedParameters("Db", "dbo", "usp", new List<SqlParameterMeta> { new SqlParameterMeta { Name = "@a", Type = "int" } });
            Assert.AreEqual(1, cache.TryGetParameters("Db", "dbo", "usp").Count);
            cache.InvalidateAll();
            Assert.Null(cache.TryGetParameters("Db", "dbo", "usp"), "InvalidateAll 连参数缓存一起清");
        }

        [Test]
        public void Cache_FindCatalogObject_NoCopyLookup()
        {
            var cache = new SqlCatalogCache(new SqlPaneState());
            cache.TestSeedObjects("Db", new List<CatalogObject>
            {
                new CatalogObject { Kind = "proc", Schema = "dbo", Name = "usp1" },
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "T1" },
            });
            var hit = cache.FindCatalogObject("Db", "USP1");
            Assert.NotNull(hit, "OrdinalIgnoreCase");
            Assert.AreEqual("proc", hit.Kind);
            Assert.Null(cache.FindCatalogObject("Db", "nope"));
            Assert.Null(cache.FindCatalogObject("OtherDb", "usp1"), "未就绪库返 null");
        }
    }

    /// <summary>参数信息面板集成（S4，方案 §4/§7——STA 真面板：触发/逗号推进/Esc 会话不重开/
    /// 跨库门/零参/call 位返回尾注/总闸）。</summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlParamHintPaneTests
    {
        private SqlPaneSettings _origSettings;
        private SqlPaneState _origDefault;

        [SetUp]
        public void Setup()
        {
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { AiSuggestions = false, CompletionEnabled = true });
            _origDefault = SqlPaneState.Default;
            SqlTheme.Apply(false, null, null, null);
        }

        [TearDown]
        public void TearDown()
        {
            SqlPaneState.SwapDefault(_origDefault);   // RebindState 会 SwapDefault——必须还原（全局单例）
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlTheme.Apply(false, null, null, null);
        }

        private static SqlPane NewPane(SqlPaneState state)
        {
            state.TestMarkConnected("srv", "MyDb", "sa");
            state.Catalog.TestSeedObjects("MyDb", new List<CatalogObject>
            {
                new CatalogObject { Kind = "proc", Schema = "dbo", Name = "usp_demo" },
                new CatalogObject { Kind = "proc", Schema = "dbo", Name = "usp_zero" },
                new CatalogObject { Kind = "func", Schema = "dbo", Name = "fn_ret" },
            });
            state.Catalog.TestSeedParameters("MyDb", "dbo", "usp_demo", new List<SqlParameterMeta>
            {
                new SqlParameterMeta { Name = "@TopDept", Type = "varchar(50)" },
                new SqlParameterMeta { Name = "@Flag", Type = "bit" },
                new SqlParameterMeta { Name = "@Sn", Type = "varchar(20)", Out = "OUT" },
            });
            state.Catalog.TestSeedParameters("MyDb", "dbo", "usp_zero", new List<SqlParameterMeta>());
            state.Catalog.TestSeedParameters("MyDb", "dbo", "fn_ret", new List<SqlParameterMeta>
            {
                new SqlParameterMeta { Name = "", Type = "int", IsReturn = true },
                new SqlParameterMeta { Name = "@x", Type = "int" },
            });
            var pane = new SqlPane();
            pane.Measure(new SW.Size(1000, 700));
            pane.Arrange(new SW.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            pane.GuiTestRebindState(state);
            return pane;
        }

        private static void Type(SqlPane pane, string text)
        {
            var ed = pane.GuiTestEditor;
            ed.Text = "";                       // 同值防抖：先清再设保证事件触发
            ed.Text = text;
            ed.CaretIndex = 0;
            ed.CaretIndex = text.Length;        // SelectionChanged → EvaluateParamHint（真实事件路径；先归零保证事件必触发）
            PumpOnce();
        }

        private static void PumpOnce()
        {
            var frame = new SWT.DispatcherFrame();
            SWT.Dispatcher.CurrentDispatcher.BeginInvoke(SWT.DispatcherPriority.Background, new Action(() => { frame.Continue = false; }));
            SWT.Dispatcher.PushFrame(frame);
        }

        [Test]
        public void ExecProc_Space_ShowsFirstParamBold()
        {
            var pane = NewPane(new SqlPaneState());
            Type(pane, "EXEC dbo.usp_demo ");
            Assert.IsTrue(pane.GuiTestParamHintOpen, "EXEC 过程名后空格=参数信息弹出");
            StringAssert.Contains("**@TopDept varchar(50)**", pane.GuiTestParamHintTexts, "当前参（第 0）加粗");
            StringAssert.Contains("@Sn varchar(20) OUT", pane.GuiTestParamHintTexts);
            StringAssert.Contains("存储过程 · dbo · 3 参数", pane.GuiTestParamHintMeta);
        }

        [Test]
        public void Comma_AdvancesCurrentParam()
        {
            var pane = NewPane(new SqlPaneState());
            Type(pane, "EXEC dbo.usp_demo @a, ");
            Assert.IsTrue(pane.GuiTestParamHintOpen);
            StringAssert.Contains("**@Flag bit**", pane.GuiTestParamHintTexts, "一个逗号=当前参推进到第 2");
        }

        [Test]
        public void Esc_Closes_AndStaysClosedOnSameRegionEdit_ForceReopens()
        {
            var pane = NewPane(new SqlPaneState());
            Type(pane, "EXEC dbo.usp_demo ");
            Assert.IsTrue(pane.GuiTestParamHintOpen);
            pane.GuiTestParamHintEsc();
            Assert.IsFalse(pane.GuiTestParamHintOpen);
            pane.GuiTestResetCloseLog();
            Type(pane, "EXEC dbo.usp_demo @a, ");   // 同参数区续打（NameStart 未变）
            Assert.IsFalse(pane.GuiTestParamHintOpen, "Esc 会话内不自动重开（§2.2 纯值键）");
            StringAssert.DoesNotContain("param:", pane.GuiTestCloseLog, "不开也不反复关（无闪烁）");
            pane.GuiTestParamHintForce();           // Ctrl+Shift+Space：清键重开
            Assert.IsTrue(pane.GuiTestParamHintOpen);
            StringAssert.Contains("**@Flag bit**", pane.GuiTestParamHintTexts);
        }

        [Test]
        public void CrossDbThreePart_NoHint_NoQuery()
        {
            var pane = NewPane(new SqlPaneState());
            Type(pane, "EXEC OtherDb.dbo.usp_demo ");
            Assert.IsFalse(pane.GuiTestParamHintOpen, "跨库三段名不弹（当前库同名对象弹错签名比不弹更糟）——闭态不记关窗日志（无闪动即无记录）");
        }

        [Test]
        public void ZeroParams_ShowsNoParamLine()
        {
            var pane = NewPane(new SqlPaneState());
            Type(pane, "EXEC dbo.usp_zero ");
            Assert.IsTrue(pane.GuiTestParamHintOpen);
            StringAssert.Contains("（无参数）", pane.GuiTestParamHintTexts, "零参过程也提示（SSMS 同款）");
            StringAssert.Contains("0 参数", pane.GuiTestParamHintMeta);
        }

        [Test]
        public void CallMode_Function_ShowsReturnTail()
        {
            var pane = NewPane(new SqlPaneState());
            Type(pane, "SELECT dbo.fn_ret(");
            Assert.IsTrue(pane.GuiTestParamHintOpen);
            StringAssert.Contains("**@x int**", pane.GuiTestParamHintTexts, "返回值行不占参数位——当前参=第 0 真参");
            StringAssert.DoesNotContain("RET", pane.GuiTestParamHintTexts);
            StringAssert.Contains("→ 返回 int", pane.GuiTestParamHintMeta, "call 位标量函数返回尾注");
            StringAssert.Contains("函数", pane.GuiTestParamHintMeta);
        }

        [Test]
        public void UnknownProc_NoHint()
        {
            var pane = NewPane(new SqlPaneState());
            Type(pane, "EXEC dbo.usp_notexist ");
            Assert.IsFalse(pane.GuiTestParamHintOpen, "目录 Kind 门未命中静默不弹（闭态不记日志）");
        }

        [Test]
        public void GateOff_ClosesImmediately()
        {
            var pane = NewPane(new SqlPaneState());
            Type(pane, "EXEC dbo.usp_demo ");
            Assert.IsTrue(pane.GuiTestParamHintOpen);
            pane.GuiTestToggleCompletion();     // 关闸
            Assert.IsFalse(pane.GuiTestParamHintOpen, "总闸关=参数提示同关（即时，评审架构 P2-1）");
            StringAssert.Contains("param:gate-off", pane.GuiTestCloseLog);
            pane.GuiTestToggleCompletion();     // 还原开（后续断言路径不受影响）
        }

        [Test]
        public void LongSignature_WindowingKeepsCurrentParam()
        {
            var state = new SqlPaneState();
            var many = Enumerable.Range(1, 40).Select(i => new SqlParameterMeta { Name = "@p" + i, Type = "varchar(100)" }).ToList();
            var pane = NewPane(state);
            state.Catalog.TestSeedParameters("MyDb", "dbo", "usp_demo", many);   // NewPane 灌的 3 参种子覆盖回 40 参
            Type(pane, "EXEC dbo.usp_demo @a, @a, @a, @a, @a, @a, @a, @a, @a, @a, ");
            Assert.IsTrue(pane.GuiTestParamHintOpen);
            var texts = pane.GuiTestParamHintTexts;
            StringAssert.Contains("…", texts, "超宽走窗口化降级");
            StringAssert.Contains("**@p11 varchar(100)**", texts, "当前参（第 10）恒可见恒加粗");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using SW = System.Windows;
using SSC = System.Windows.Controls;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>查看定义（2026-10-28 方案 §7）：引擎解析/ALTER 转换（纯函数）、服务层分派与
    /// 边界态（runner 回放）、面板集成（STA——服务静态缝 TestQuery 全生产路径直通）、树菜单
    /// （STA——反射调私有节点工厂）。</summary>
    public class SqlDefinitionTests
    {
        // ── 公共回放件（跨 fixture 共享）──

        public static SqlBatchResult Res(params List<string>[] rows)
        {
            var set = new SqlResultSet();
            foreach (var r in rows) set.Rows.Add(r);
            return new SqlBatchResult { Ok = true, Sets = { set } };
        }

        public static List<string> Row(params string[] cells) { return cells.ToList(); }

        /// <summary>探测行（TypeProbeSql 7 列）：type 给 char(2) 尾随空格形态——Trim 语义一并覆盖。</summary>
        public static List<string> ProbeRow(string oid, string schema, string name, string type)
        {
            return Row(oid, schema, name, type, type.Trim() + "_DESC", "2026-01-01 00:00:00", "2026-01-02 00:00:00");
        }
    }

    /// <summary>引擎纯函数（方案 §1/§2.1）：ResolveObjectReferenceAt 引用提取矩阵 +
    /// DefinitionToAlter 保守转换（非等长替换全串重拼）。</summary>
    [TestFixture]
    public class SqlDefinitionEngineTests
    {
        private static SqlCompletionEngine.ObjectRef R(string text, int caret)
        {
            return SqlCompletionEngine.ResolveObjectReferenceAt(text, caret);
        }

        [Test]
        public void BareName_AtMid_And_AtEnds()
        {
            var r = R("EXEC usp_foo @a", 8);
            Assert.NotNull(r);
            Assert.AreEqual("usp_foo", r.Name);
            Assert.IsNull(r.Schema);
            Assert.AreEqual(5, r.Start);
            Assert.AreEqual(12, r.End);
            Assert.NotNull(R("dbo.x", 0), "光标在 span 起点");
            Assert.NotNull(R("dbo.x", 5), "光标在 span 终点（含端点——名字后紧邻光标是最常态）");
            Assert.IsNull(R("dbo.x ", 6), "名字后空白之外不解析");
            Assert.IsNull(R(" dbo.x", 0), "纯空白位置");
        }

        [Test]
        public void TwoPart_ThreePart_AndBracketSegments()
        {
            var r = R("select * from dbo.Orders", 20);
            Assert.AreEqual("dbo", r.Schema);
            Assert.AreEqual("Orders", r.Name);
            Assert.IsNull(r.Db);
            var r3 = R("select * from [db x].[sch].[na me]]]", 22);
            Assert.AreEqual("db x", r3.Db);
            Assert.AreEqual("sch", r3.Schema);
            Assert.AreEqual("na me]", r3.Name, "]] 转义还原");
            Assert.NotNull(R("dbo . x", 4), "光标在点上=整链");
            var nl = R("dbo\r\n.\r\nx", 3);
            Assert.NotNull(nl, "点两侧换行成链");
            Assert.AreEqual("x", nl.Name);
        }

        [Test]
        public void Rejections_Keyword_String_Comment_FourSeg_Var_TempNum()
        {
            Assert.IsNull(R("SELECT * FROM t", 2), "关键字 SELECT");
            Assert.IsNull(R("select.x", 3), "schema 段关键字（select.x 链）");
            Assert.IsNull(R("select * from t -- dbo.x", 23), "行注释内");
            Assert.IsNull(R("/* dbo.x", 4), "未闭合块注释内（闭合块注释内的名字解析是 InsideStringOrComment 既有盲区，噪声=探测 notfound，可接受）");
            Assert.IsNull(R("select 'dbo.x'", 10), "字符串内");
            Assert.IsNull(R("a.b.c.d", 5), "四段名链");
            Assert.IsNull(R("exec @rc = usp_x", 7), "@ 变量不进引用");
            Assert.IsNull(R("select * from #tmp", 17), "# 临时表");
            Assert.IsNull(R("select 1.5", 9), "数字串不成引用");
            var rr = R("RECREATE x", 3);
            Assert.NotNull(rr, "RECREATE 非 T-SQL 关键字：按对象名解析（探测 notfound 属诚实噪音）");
            Assert.AreEqual("RECREATE", rr.Name);
        }

        [Test]
        public void Comment_BreaksChain()
        {
            var r = R("dbo /* c */ . x", 14);   // 光标在 x 上
            Assert.NotNull(r, "断链后 x 独立成引用");
            Assert.AreEqual("x", r.Name);
            Assert.IsNull(r.Schema, "点穿越注释断链——不带 dbo 前缀");
            Assert.IsNull(R("dbo /* c */ . x", 13), "x 前空白不解析");
        }

        [Test]
        public void Exec_ProcName_Resolves()
        {
            var r = R("EXEC dbo.usp_report @d = 1", 12);
            Assert.NotNull(r);
            Assert.AreEqual("dbo", r.Schema);
            Assert.AreEqual("usp_report", r.Name);
        }

        // 建对象原脚本直出（2026-10-28 用户裁定：不做 CREATE→ALTER 转换）——ALTER 转换函数已随裁定删除。
    }

    /// <summary>服务层（方案 §2）：探测恒跑/3-part 候选/分派矩阵/同义词链/边界态——runner 参数回放。</summary>
    [TestFixture]
    public class SqlDefinitionServiceTests
    {
        private List<string> _seenSql;
        private List<string> _seenP0;
        private SqlPaneState _state;

        [SetUp]
        public void Setup()
        {
            SqlDefinitionService.TestQuery = null;   // 服务层测试走参数 runner，静态缝必须干净
            _seenSql = new List<string>();
            _seenP0 = new List<string>();
            _state = new SqlPaneState();
            _state.TestMarkConnected("srv", "ProbeDb", "sa");
        }

        [TearDown]
        public void TearDown() { SqlDefinitionService.TestQuery = null; }

        private SqlDefinitionService.Result Open(string db, string schema, string name,
            Func<string, List<SqlParameter>, SqlBatchResult> replay, string kindHint = null,
            Func<string, string, string> resolveSchema = null)
        {
            return SqlDefinitionService.Open(_state.Snapshot(), db, schema, name, kindHint, (sql, pars) =>
            {
                _seenSql.Add(sql);
                _seenP0.Add(pars != null && pars.Count > 0 ? pars[0].Value as string : null);
                return replay(sql, pars);
            }, resolveSchema);
        }

        // 探测查询精确标记：TypeProbeSql 独有的 OBJECT_ID(@p0)——宽标 "sys.objects" 会误伤
        // TableDdlForeignKeysSql（它 JOIN sys.objects 取引用表）。
        private static bool IsProbe(string sql) { return sql.Contains("OBJECT_ID(@p0)"); }

        [Test]
        public void Proc_ProbeThenDefinition_CreateScriptVerbatimAndTitle()
        {
            var def = "CREATE PROCEDURE dbo.usp_probe\r\nAS\r\nRETURN 0\r\n";
            var r = Open("ProbeDb", "dbo", "usp_probe", (sql, pars) =>
                IsProbe(sql) ? SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("1234567890", "dbo", "usp_probe", "P "))
                : SqlDefinitionTests.Res(SqlDefinitionTests.Row(def)));
            Assert.IsNull(r.Status);
            Assert.IsNull(r.Error);
            Assert.AreEqual("dbo.usp_probe", r.Title, "标题=探测行实际 schema.name");
            Assert.AreEqual(def, r.Text, "建对象原脚本逐字节直出（2026-10-28 用户裁定：不转 ALTER）");
            Assert.AreEqual(2, _seenSql.Count, "探测+定义恰两趟");
            Assert.AreEqual("[ProbeDb].[dbo].[usp_probe]", _seenP0[0], "探测候选恒 3-part（QuoteId 包段）");
        }

        [Test]
        public void Probe_SchemaGiven_SingleCandidate_BareName_ResolvedDboBareOrder()
        {
            // schema 给定=1 候选（kindHint 不增减——§0.11 防呆不参与）
            Open("ProbeDb", "dbo", "x", (sql, pars) => SqlBatchResult.Fail("no row"), kindHint: "table");
            Assert.AreEqual(1, _seenSql.Count, "schema 给定恰 1 候选");
            Assert.AreEqual("[ProbeDb].[dbo].[x]", _seenP0[0], "探测候选恒 3-part（QuoteId 包段）");

            // 裸名：目录反查命中 → 该 schema 即停（探测返回 SO=序列 unsupported——后续无查询干净收口）
            _seenSql.Clear(); _seenP0.Clear();
            Open("ProbeDb", null, "x", (sql, pars) => SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("1", "s2", "x", "SO")),
                resolveSchema: (d, n) => "s2");
            Assert.AreEqual(1, _seenSql.Count, "反查命中第一候选即停");
            Assert.AreEqual("[ProbeDb].[s2].[x]", _seenP0[0]);

            // 反查不可用（无目录）→ dbo → 裸名（全 miss=notfound，恰两趟）
            _seenSql.Clear(); _seenP0.Clear();
            var r = Open("ProbeDb", null, "x", (sql, pars) => SqlBatchResult.Fail("空"), resolveSchema: null);
            Assert.AreEqual("notfound", r.Status);
            Assert.AreEqual(2, _seenSql.Count, "dbo + 裸名两候选");
            Assert.AreEqual("[ProbeDb].[dbo].[x]", _seenP0[0]);
            Assert.AreEqual("[ProbeDb].[x]", _seenP0[1], "裸名候选一段");
        }

        [Test]
        public void Table_Ddl_FullAssembly()
        {
            var r = Open("ProbeDb", "dbo", "T1", (sql, pars) =>
            {
                if (IsProbe(sql)) return SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("7", "dbo", "T1", "U"));
                if (sql.Contains("identity_columns")) return SqlDefinitionTests.Res(   // TableDdlColumnsSql
                    SqlDefinitionTests.Row("id", "int", "NOT NULL", null, null, "IDENTITY", "1,1", null, null),
                    SqlDefinitionTests.Row("name", "nvarchar(50)", "NULL", "DF_T1_name", "((N''))", null, null, null, null),
                    SqlDefinitionTests.Row("qty", "decimal(18,2)", "NOT NULL", null, null, null, null, null, null),
                    SqlDefinitionTests.Row("total", null, null, null, null, null, null, "([a]*[b])", "PERSISTED"));
                // 匹配序敏感：TableDdlIndexesSql 也含 is_descending_key——is_included_column 必须先判
                if (sql.Contains("is_included_column")) return SqlDefinitionTests.Res(   // TableDdlIndexesSql
                    SqlDefinitionTests.Row("IX_T1", "NONCLUSTERED", null, "[name] ASC", "[ext]", null),
                    SqlDefinitionTests.Row("IX_T2", "CLUSTERED", "UNIQUE", "[a] DESC,[b] ASC", null, null),
                    SqlDefinitionTests.Row("IX_DIS", "NONCLUSTERED", null, "[x] ASC", null, "DISABLED"));
                if (sql.Contains("has_filter")) return SqlDefinitionTests.Res(   // IndexFilterSql（过滤谓词按名合并）
                    SqlDefinitionTests.Row("IX_T1", "([qty]>(0))"));
                if (sql.Contains("is_descending_key")) return SqlDefinitionTests.Res(   // TableDdlKeysSql
                    SqlDefinitionTests.Row("PK", "PK_T1", "CLUSTERED", "[id] ASC"),
                    SqlDefinitionTests.Row("UQ", "UQ_T1", "NONCLUSTERED", "[name] DESC"));
                if (sql.Contains("delete_referential_action")) return SqlDefinitionTests.Res(   // TableDdlForeignKeysSql
                    SqlDefinitionTests.Row("FK_T1_T2", "[t2id]", "[dbo].[T2]", "[id]", "CASCADE", "NO_ACTION"),
                    SqlDefinitionTests.Row("FK_T1_T3", "[t3id]", "[s3].[T3]", "[id3a],[id3b]", "NO_ACTION", "SET_NULL"));
                if (sql.Contains("check_constraints")) return SqlDefinitionTests.Res(   // ConstraintsSql（DDL 只取 CHECK 行）
                    SqlDefinitionTests.Row("CHECK", "CK_T1", "([qty]>(0))"),
                    SqlDefinitionTests.Row("PRIMARY KEY", "PK_T1", "id"),       // 混入行：键走 TableDdlKeysSql，忽略
                    SqlDefinitionTests.Row("DEFAULT", "DF_T1_qty", "((0)) ON qty"));   // 混入行：默认已内联列行，忽略
                return SqlDefinitionTests.Res();
            });
            Assert.IsNull(r.Status);
            Assert.AreEqual("dbo.T1", r.Title);
            var expect =
                "CREATE TABLE [dbo].[T1](\r\n" +
                "    [id] [int] IDENTITY(1,1) NOT NULL,\r\n" +
                "    [name] [nvarchar](50) NULL CONSTRAINT [DF_T1_name] DEFAULT ((N'')),\r\n" +
                "    [qty] [decimal](18,2) NOT NULL,\r\n" +
                "    [total] AS ([a]*[b]) PERSISTED,\r\n" +
                "    CONSTRAINT [PK_T1] PRIMARY KEY CLUSTERED ([id] ASC),\r\n" +
                "    CONSTRAINT [UQ_T1] UNIQUE NONCLUSTERED ([name] DESC),\r\n" +
                "    CONSTRAINT [FK_T1_T2] FOREIGN KEY ([t2id]) REFERENCES [dbo].[T2] ([id]) ON DELETE CASCADE,\r\n" +
                "    CONSTRAINT [FK_T1_T3] FOREIGN KEY ([t3id]) REFERENCES [s3].[T3] ([id3a],[id3b]) ON UPDATE SET NULL,\r\n" +
                "    CONSTRAINT [CK_T1] CHECK ([qty]>(0))\r\n" +
                ")\r\n" +
                "\r\nCREATE NONCLUSTERED INDEX [IX_T1] ON [dbo].[T1] ([name] ASC) INCLUDE ([ext]) WHERE ([qty]>(0))\r\n" +
                "\r\nCREATE UNIQUE CLUSTERED INDEX [IX_T2] ON [dbo].[T1] ([a] DESC,[b] ASC)\r\n" +
                "\r\nCREATE NONCLUSTERED INDEX [IX_DIS] ON [dbo].[T1] ([x] ASC)  -- 已禁用（当前态）\r\n";
            Assert.AreEqual(expect, r.Text, "建表脚本逐字节（列全保真+四类约束+FK 动作映射+非约束索引段含 INCLUDE/过滤/禁用注记）");
        }

        [Test]
        public void Table_Ddl_IndexBuilder_ExcludesConstraintBacked_Golden()
        {
            var s = SqlMetaTools.TableDdlIndexesSql("db]x");
            StringAssert.Contains("is_primary_key = 0", s, "主键索引排除（PK 已是建表约束）");
            StringAssert.Contains("NOT EXISTS", s, "约束背书索引（UQ）排除——重复出=重建撞名");
            StringAssert.Contains("QUOTENAME", s, "键列服务端括号（含逗号名防客户端劈叉）");
            Assert.IsFalse(s.Contains("has_filter"), "2005 安全：过滤谓词是 2008 列，不混本组（单独 IndexFilterSql 合并）");
            StringAssert.Contains(SqlPaneState.QuoteId("db]x") + ".sys.indexes", s, "库名 QuoteId 转义进标识符上下文");
        }

        [Test]
        public void Table_Ddl_Minimal_NoConstraints_NoIdentity()
        {
            var r = Open("ProbeDb", "dbo", "T2", (sql, pars) =>
                IsProbe(sql) ? SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("8", "dbo", "T2", "U"))
                : sql.Contains("identity_columns") ? SqlDefinitionTests.Res(SqlDefinitionTests.Row("a", "int", "NULL", null, null, null, null, null, null))
                : SqlDefinitionTests.Res());
            Assert.IsNull(r.Status);
            Assert.AreEqual("CREATE TABLE [dbo].[T2](\r\n    [a] [int] NULL\r\n)\r\n", r.Text, "裸表：仅列、无约束段、无尾逗号");
        }

        [Test]
        public void Synonym_OneHop_ToTable_ReplacesDbPerHop()
        {
            var r = Open("ProbeDb", "dbo", "syn1", (sql, pars) =>
            {
                if (IsProbe(sql))
                    return _seenP0.Last() == "[ProbeDb].[dbo].[syn1]"
                        ? SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("11", "dbo", "syn1", "SN"))
                        : SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("22", "inv", "BigTable", "U"));
                if (sql.Contains("sys.synonyms")) return SqlDefinitionTests.Res(SqlDefinitionTests.Row("[OtherDb].[inv].[BigTable]"));
                if (sql.Contains("identity_columns")) return SqlDefinitionTests.Res(SqlDefinitionTests.Row("a", "int", "NOT NULL", null, null, null, null, null, null));
                return SqlDefinitionTests.Res();
            });
            Assert.IsNull(r.Status);
            Assert.AreEqual("inv.BigTable", r.Title, "标题=基对象实际名（非同义词名）");
            StringAssert.StartsWith("CREATE TABLE [inv].[BigTable]", r.Text, "跳到表=建表脚本");
            Assert.AreEqual("[OtherDb].[inv].[BigTable]", _seenP0[2], "第二跳探测换基对象 db（3-part）");
        }

        [Test]
        public void Synonym_SelfLoop_Ring_AndHopLimit_AndFourPartBase()
        {
            var r = Open("ProbeDb", "dbo", "syn1", (sql, pars) =>
                IsProbe(sql) ? SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("11", "dbo", "syn1", "SN"))
                : SqlDefinitionTests.Res(SqlDefinitionTests.Row("dbo.syn1")), resolveSchema: null);
            Assert.AreEqual("unsupported", r.Status, "自指环：访问集拦截");
            StringAssert.Contains("同义词环", r.Error);

            var hops = 0;
            var r4 = Open("ProbeDb", "dbo", "s0", (sql, pars) =>
            {
                if (IsProbe(sql)) { hops++; return SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("1", "dbo", "s" + (hops - 1), "SN")); }
                return SqlDefinitionTests.Res(SqlDefinitionTests.Row("dbo.s" + hops));
            });
            Assert.AreEqual("unsupported", r4.Status, "链超 3 跳");
            StringAssert.Contains("3 跳", r4.Error);

            var rl = Open("ProbeDb", "dbo", "synL", (sql, pars) =>
                IsProbe(sql) ? SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("11", "dbo", "synL", "SN"))
                : SqlDefinitionTests.Res(SqlDefinitionTests.Row("srv.db.sch.obj")));
            Assert.AreEqual("unsupported", rl.Status, "四段名基对象=链接服务器");
            StringAssert.Contains("链接服务器", rl.Error);
        }

        [Test]
        public void Statuses_Busy_Broken_Clr_Noview_Notfound()
        {
            var busy = Open("ProbeDb", "dbo", "p", (sql, pars) => SqlBatchResult.Busy(null, "SELECT 1"));
            Assert.AreEqual("busy", busy.Status);

            var st = new SqlPaneState();   // 未连接
            var broken = SqlDefinitionService.Open(st.Snapshot(), null, "dbo", "p", null, (s, x) => SqlDefinitionTests.Res());
            Assert.AreEqual("broken", broken.Status);

            var clr = Open("ProbeDb", "dbo", "clrP", (sql, pars) => SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("1", "dbo", "clrP", "PC")));
            Assert.AreEqual("clr", clr.Status);
            StringAssert.Contains("CLR", clr.Error);

            var nov = Open("ProbeDb", "dbo", "p", (sql, pars) =>
                IsProbe(sql) ? SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("1", "dbo", "p", "P "))
                : SqlDefinitionTests.Res(SqlDefinitionTests.Row((string)null)));
            Assert.AreEqual("noview", nov.Status, "definition NULL=加密/缺权/刚删三因并举");
            StringAssert.Contains("WITH ENCRYPTION", nov.Error);

            var nf = Open("ProbeDb", "dbo", "nope", (sql, pars) => SqlBatchResult.Fail("空"));
            Assert.AreEqual("notfound", nf.Status);
            StringAssert.Contains("对象未找到", nf.Error);

            var unsup = Open("ProbeDb", "dbo", "seq1", (sql, pars) => SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("1", "dbo", "seq1", "SO")));
            Assert.AreEqual("unsupported", unsup.Status, "序列等类型不支持");
        }

        [Test]
        public void Definition_LongText_ByteExact_NoCellCap()
        {
            var big = "CREATE PROCEDURE dbo.big AS\r\n" + string.Join("\r\n", Enumerable.Range(0, 400).Select(i => "PRINT " + i + " 'x" + new string('y', 20) + "'")) + "\r\n";
            Assert.Greater(big.Length, 9000, "回放定义 >9K");
            var r = Open("ProbeDb", "dbo", "big", (sql, pars) =>
                IsProbe(sql) ? SqlDefinitionTests.Res(SqlDefinitionTests.ProbeRow("1", "dbo", "big", "P "))
                : SqlDefinitionTests.Res(SqlDefinitionTests.Row(big)));
            Assert.IsNull(r.Status);
            Assert.AreEqual(big, r.Text, ">9K 建对象脚本全串逐字节（防格帽截断回归——评审 P0-1）");
        }
    }

    /// <summary>面板集成（方案 §3/§4，STA）：F12 开页签（静态缝直通全生产路径）/跨库闸/防抖/
    /// 页签会话绑定/右键菜单灰化。</summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlDefinitionPaneTests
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
            SqlDefinitionService.TestQuery = null;
            SqlPaneState.SwapDefault(_origDefault);
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlTheme.Apply(false, null, null, null);
        }

        private static void Pump()
        {
            var frame = new SWT.DispatcherFrame();
            SWT.Dispatcher.CurrentDispatcher.BeginInvoke(SWT.DispatcherPriority.Background, new Action(() => { frame.Continue = false; }));
            SWT.Dispatcher.PushFrame(frame);
        }

        private static bool WaitUntil(Func<bool> cond, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (cond()) return true;
                Pump();
                Thread.Sleep(15);
            }
            return cond();
        }

        private static SqlPane NewPane(SqlPaneState state)
        {
            state.TestMarkConnected("srv", "ProbeDb", "sa");
            var pane = new SqlPane();
            pane.Measure(new SW.Size(1000, 700));
            pane.Arrange(new SW.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            pane.GuiTestRebindState(state);
            return pane;
        }

        /// <summary>过程定义回放（静态缝——面板生产 runner 被旁路，分派/页签全链真实）。</summary>
        private static void InstallProcReplay(string typeCode = "P ")
        {
            SqlDefinitionService.TestQuery = (sql, pars) =>
            {
                if (sql.Contains("sys.objects")) return Res(ProbeRow("1234567890", "dbo", "usp_probe", typeCode));
                if (sql.Contains("sql_modules")) return Res(Row("CREATE PROCEDURE dbo.usp_probe\r\nAS\r\nRETURN 0\r\n"));
                return Res();
            };
        }

        private static SqlBatchResult Res(params List<string>[] rows)
        {
            var set = new SqlResultSet();
            foreach (var r in rows) set.Rows.Add(r);
            return new SqlBatchResult { Ok = true, Sets = { set } };
        }
        private static List<string> Row(params string[] cells) { return cells.ToList(); }
        private static List<string> ProbeRow(string oid, string schema, string name, string type)
        {
            return Row(oid, schema, name, type, "DESC", "c", "m");
        }

        private static void SetText(SqlPane pane, string text, int caret)
        {
            var ed = pane.GuiTestEditor;
            ed.Text = "";
            ed.Text = text;
            ed.CaretIndex = 0;
            ed.CaretIndex = caret;
            Pump();
        }

        [Test]
        public void F12_AtObject_OpensCreateScriptTab_ByteExact()
        {
            InstallProcReplay();
            var pane = NewPane(new SqlPaneState());
            int before = pane.GuiTestTabCount;
            SetText(pane, "EXEC dbo.usp_probe ", 15);
            Assert.IsTrue(pane.TryViewDefinitionAtCaret(), "引用解析成功并发起取数");
            Assert.IsTrue(WaitUntil(() => pane.GuiTestTabCount == before + 1, 4000), "定义页签打开");
            int idx = pane.GuiTestTabCount - 1;
            Assert.AreEqual("dbo.usp_probe", pane.GuiTestTabTitleAt(idx), "标题=对象名");
            Assert.AreEqual("CREATE PROCEDURE dbo.usp_probe\r\nAS\r\nRETURN 0\r\n", pane.GuiTestTabTextAt(idx), "正文逐字节=建对象原脚本（用户裁定：不转 ALTER）");
            Assert.AreEqual(pane.GuiTestState, pane.GuiTestTabSessionAt(idx), "编辑器入口页签绑当前会话");
        }

        [Test]
        public void CrossDbRef_Flashes_NoTab()
        {
            InstallProcReplay();
            var pane = NewPane(new SqlPaneState());
            int before = pane.GuiTestTabCount;
            SetText(pane, "EXEC OtherDb.dbo.usp_probe ", 17);
            Assert.IsFalse(pane.TryViewDefinitionAtCaret());
            StringAssert.Contains("跨库", pane.GuiTestStatusBarText, "跨库闸文案（指路左侧树；落常驻状态条）");
            Pump();
            Assert.AreEqual(before, pane.GuiTestTabCount, "不开页签");
        }

        [Test]
        public void DefOpening_Debounce_InFlightSecondCallIgnored()
        {
            var gate = new ManualResetEvent(false);
            SqlDefinitionService.TestQuery = (sql, pars) =>
            {
                if (sql.Contains("sql_modules")) gate.WaitOne(4000);
                return sql.Contains("sys.objects") ? Res(ProbeRow("1", "dbo", "usp_probe", "P ")) : Res(Row("CREATE PROCEDURE dbo.usp_probe AS 1"));
            };
            var pane = NewPane(new SqlPaneState());
            int before = pane.GuiTestTabCount;
            SetText(pane, "dbo.usp_probe", 5);
            Assert.IsTrue(pane.TryViewDefinitionAtCaret());
            Assert.IsTrue(pane.GuiTestDefOpening, "取数进行中");
            Assert.IsFalse(pane.TryViewDefinitionAtCaret(), "防抖：进行中重复触发忽略");
            gate.Set();
            Assert.IsTrue(WaitUntil(() => pane.GuiTestTabCount == before + 1, 4000), "放行后页签打开");
            Assert.IsFalse(pane.GuiTestDefOpening, "finally 复位");
        }

        [Test]
        public void TreeSession_DefTab_GetsOwnSession_TargetFromFetchSource()
        {
            InstallProcReplay();
            var pane = NewPane(new SqlPaneState());
            var other = new SqlPaneState();
            other.TestMarkConnected("srv2", "OtherDb", "sa");
            int before = pane.GuiTestTabCount;
            // 树他档行路径：OpenDefinitionAsync(st=other)（私有——反射同款入口）
            var mi = typeof(SqlPane).GetMethod("OpenDefinitionAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.IsNotNull(mi);
            mi.Invoke(pane, new object[] { other, "OtherDb", "dbo", "usp_probe", null });
            Assert.IsTrue(WaitUntil(() => pane.GuiTestTabCount == before + 1, 4000));
            int last = pane.GuiTestTabCount - 1;
            // 2026-10-29 每页签独立连接：定义页签自持会话（不复用树的浏览/取数会话——页签关闭
            // 不砸树、树断开不砸页签），连接身份由取数来源落到 Target 上供自动连接
            Assert.AreNotSame(other, pane.GuiTestTabSessionAt(last), "定义页签不复用取数会话（每页签独占连接）");
            Assert.IsNotNull(pane.GuiTestTabSessionAt(last), "页签有会话实例");
            var target = pane.GuiTestTabTargetAt(last);
            Assert.IsNotNull(target, "连接身份随页签");
            Assert.AreEqual("srv2", target.Server, "目标=取数来源服务器");
            Assert.AreEqual("OtherDb", target.Database, "目标=取数来源库");
        }

        [Test]
        public void EditorMenu_HasDefItem_Top_AndEnableStates()
        {
            InstallProcReplay();
            var pane = NewPane(new SqlPaneState());
            var menu = pane.GuiTestEditor.ContextMenu as SSC.ContextMenu;
            Assert.IsNotNull(menu, "编辑器右键菜单在位");
            var items = menu.Items.OfType<SSC.MenuItem>().ToList();
            var miOpen = items[0];
            var miDef = items[1];
            Assert.AreEqual("打开脚本…", miOpen.Header, "打开脚本置顶（2026-10-31）");
            Assert.AreEqual("Ctrl+O", miOpen.InputGestureText);
            Assert.AreEqual("查看定义", miDef.Header, "查看定义紧随打开脚本");
            Assert.AreEqual("F12", miDef.InputGestureText);

            SetText(pane, "dbo.usp_probe", 5);
            menu.RaiseEvent(new SW.RoutedEventArgs(SSC.ContextMenu.OpenedEvent));
            Assert.IsTrue(miDef.IsEnabled, "插入符在对象上=可用");

            SetText(pane, "SELECT 1", 3);
            menu.RaiseEvent(new SW.RoutedEventArgs(SSC.ContextMenu.OpenedEvent));
            Assert.IsFalse(miDef.IsEnabled, "插入符在关键字上=灰");
        }

        [Test]
        public void F12_OnPlainPosition_Silent_NoTabNoFlash()
        {
            var pane = NewPane(new SqlPaneState());
            int before = pane.GuiTestTabCount;
            SetText(pane, "SELECT 1", 3);
            Assert.IsFalse(pane.TryViewDefinitionAtCaret());
            Pump();
            Assert.AreEqual(before, pane.GuiTestTabCount, "普通位置零副作用");
        }
    }

    /// <summary>树菜单（方案 §5，STA）：五类节点菜单装配/负载外抛/leaf Server 缺口修复。</summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlDefinitionTreeTests
    {
        private const System.Reflection.BindingFlags BF = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

        private static SqlServerTree NewTree(SqlPaneState state)
        {
            SqlTheme.Apply(false, null, null, null);
            return new SqlServerTree(state);
        }

        private static object InvokeMake(SqlServerTree tree, string method, object[] args)
        {
            var mi = typeof(SqlServerTree).GetMethod(method, BF);
            Assert.IsNotNull(mi, method + " 反射在位");
            return mi.Invoke(tree, args);
        }

        private static System.Reflection.FieldInfo ListKindField(string name)
        {
            var t = typeof(SqlServerTree).GetNestedType("ListKind", System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(t, "ListKind 枚举");
            return t.GetField(name);
        }

        private static SSC.MenuItem MenuItemAt(SSC.TreeViewItem item, int i)
        {
            var menu = item.ContextMenu as SSC.ContextMenu;
            return menu != null && menu.Items.Count > i ? menu.Items[i] as SSC.MenuItem : null;
        }

        private static string HeaderAt(SSC.TreeViewItem item, int i)
        {
            var mi = MenuItemAt(item, i);
            return mi != null ? mi.Header as string : null;
        }

        [Test]
        public void NodeMenus_PerType_ItemsAndHeaders()
        {
            var tree = NewTree(new SqlPaneState());
            var table = InvokeMake(tree, "MakeTableNode", new object[] { null, "db1", "dbo", "T1" }) as SSC.TreeViewItem;
            Assert.IsNotNull(table.ContextMenu, "表节点有菜单");
            Assert.AreEqual(2, table.ContextMenu.Items.Count);
            Assert.AreEqual("查看定义", HeaderAt(table, 0), "表=建表脚本（结构卡已升级，标签与其余对象统一）");
            Assert.AreEqual("SELECT TOP 100", HeaderAt(table, 1));

            var view = InvokeMake(tree, "MakeViewNode", new object[] { null, "db1", "dbo", "V1" }) as SSC.TreeViewItem;
            Assert.AreEqual(2, view.ContextMenu.Items.Count);
            Assert.AreEqual("查看定义", HeaderAt(view, 0));

            var proc = InvokeMake(tree, "MakeLeaf", new object[] { "dbo.p1", "tip", ListKindField("Procs").GetValue(null), "db1", "dbo", "p1", null, "proc" }) as SSC.TreeViewItem;
            Assert.AreEqual(1, proc.ContextMenu.Items.Count, "过程只查看定义（EXEC 桩 2026-10-29 用户裁定取消）");
            Assert.AreEqual("查看定义", HeaderAt(proc, 0));

            var fn = InvokeMake(tree, "MakeLeaf", new object[] { "dbo.f1", "tip", ListKindField("ScalarFuncs").GetValue(null), "db1", "dbo", "f1", null, "func" }) as SSC.TreeViewItem;
            Assert.AreEqual(1, fn.ContextMenu.Items.Count, "函数只查看定义");
            var tvf = InvokeMake(tree, "MakeLeaf", new object[] { "dbo.f2", "tip", ListKindField("TableFuncs").GetValue(null), "db1", "dbo", "f2", null, "tablefunc" }) as SSC.TreeViewItem;
            Assert.AreEqual(1, tvf.ContextMenu.Items.Count);

            var syn = InvokeMake(tree, "MakeLeaf", new object[] { "dbo.s1", "同义词 → x", ListKindField("Synonyms").GetValue(null), "db1", "dbo", "s1", null, "synonym" }) as SSC.TreeViewItem;
            Assert.AreEqual(2, syn.ContextMenu.Items.Count);
            Assert.AreEqual("查看定义（基对象）", HeaderAt(syn, 0));

            var col = InvokeMake(tree, "MakeLeaf", new object[] { "a : int", "tip", ListKindField("None").GetValue(null), "db1", null, null, null, "column" }) as SSC.TreeViewItem;
            Assert.IsNull(col.ContextMenu, "列叶不装菜单（§0.8）");
            var seq = InvokeMake(tree, "MakeLeaf", new object[] { "dbo.q1", "序列", ListKindField("Sequences").GetValue(null), "db1", "dbo", "q1", null, "sequence" }) as SSC.TreeViewItem;
            Assert.IsNull(seq.ContextMenu, "序列叶不装菜单");
        }

        [Test]
        public void RightButtonDown_SelectsNode_ThenShowsMenu()
        {
            // 2026-10-29 用户需求：右键节点应先选中再弹菜单——否则用户不知道菜单作用在哪个
            // 节点上。断言：右键按下（Preview 阶段）即落选中，真实 TreeView 记账同步，菜单
            // 仍挂在节点上（不置 Handled，抬起流程照常打开）。
            var tree = NewTree(new SqlPaneState());
            var proc = InvokeMake(tree, "MakeLeaf", new object[] { "dbo.p1", "tip", ListKindField("Procs").GetValue(null), "db1", "dbo", "p1", null, "proc" }) as SSC.TreeViewItem;
            Assert.IsNotNull(proc, "过程条目反射构造");
            Assert.IsNotNull(proc.ContextMenu, "过程行有右键菜单");

            var tv = new SSC.TreeView { Background = System.Windows.Media.Brushes.Transparent };
            tv.Items.Add(proc);
            var w = new SW.Window
            {
                Width = 420, Height = 300, ShowInTaskbar = false,
                WindowStartupLocation = SW.WindowStartupLocation.Manual, Left = -32000, Top = -32000,
                Content = tv,
            };
            w.Show();
            try
            {
                tv.UpdateLayout();
                Assert.IsFalse(proc.IsSelected, "起点未选中");
                proc.RaiseEvent(new SW.Input.MouseButtonEventArgs(SW.Input.Mouse.PrimaryDevice, Environment.TickCount,
                    SW.Input.MouseButton.Right) { RoutedEvent = SW.UIElement.PreviewMouseRightButtonDownEvent });
                Assert.IsTrue(proc.IsSelected, "右键按下即选中该节点（弹菜单前已高亮）");
                Assert.AreSame(proc, tv.SelectedItem, "树选中项=右键节点（单值记账同步）");
                Assert.IsNotNull(proc.ContextMenu, "菜单仍挂在节点上（先选中、后由抬起流程打开）");
            }
            finally { w.Close(); }
        }

        [Test]
        public void DefMenuClick_RaisesEvent_WithPayload_FallbackSession()
        {
            var state = new SqlPaneState();
            var tree = NewTree(state);
            SqlViewDefRequest got = null;
            tree.ViewDefinitionRequested += r => got = r;
            var proc = InvokeMake(tree, "MakeLeaf", new object[] { "dbo.p1", "tip", ListKindField("Procs").GetValue(null), "db1", "dbo", "p1", null, "proc" }) as SSC.TreeViewItem;
            MenuItemAt(proc, 0).RaiseEvent(new SW.RoutedEventArgs(SSC.MenuItem.ClickEvent));
            Assert.IsNotNull(got, "事件外抛");
            Assert.AreSame(state, got.Session, "entry 空=回退本树 _state");
            Assert.AreEqual("db1", got.Db);
            Assert.AreEqual("dbo", got.Schema);
            Assert.AreEqual("p1", got.Name);
            Assert.AreEqual("proc", got.Kind);
        }

        [Test]
        public void MakeLeaf_Entry_FillsNodeServer_GapFixed()
        {
            var state = new SqlPaneState();
            var tree = NewTree(state);
            var entryType = typeof(SqlServerTree).GetNestedType("ServerEntry", System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(entryType, "ServerEntry 私有嵌套类");
            var entry = System.Activator.CreateInstance(entryType);
            entryType.GetField("Session").SetValue(entry, state);

            var item = InvokeMake(tree, "MakeLeaf", new object[] { "dbo.p1", "tip", ListKindField("Procs").GetValue(null), "db1", "dbo", "p1", entry, "proc" }) as SSC.TreeViewItem;
            var nodeType = typeof(SqlServerTree).GetNestedType("SqlNode", System.Reflection.BindingFlags.NonPublic);
            var nodeServer = nodeType.GetField("Server").GetValue(item.Tag);
            Assert.AreSame(entry, nodeServer, "leaf Server=null 缺口已修（评审 P1-3/P1-4）");

            // 会话解析：entry.Session 非空=事件带它（多开：他档行用自己的连接查）
            SqlViewDefRequest got = null;
            tree.ViewDefinitionRequested += r => got = r;
            MenuItemAt(item, 0).RaiseEvent(new SW.RoutedEventArgs(SSC.MenuItem.ClickEvent));
            Assert.AreSame(state, got.Session, "entry.Session 优先于树 _state");
        }

        /// <summary>库下四组定序 + 组头常规字重（2026-10-29 用户裁定：表、视图、可编程性、
        /// 同义词，都不要粗字体）——反射调私有 BuildDatabaseGroups 走真实建组路径。</summary>
        [Test]
        public void DatabaseGroups_Order_AndRegularWeight()
        {
            var tree = NewTree(new SqlPaneState());
            var entryType = typeof(SqlServerTree).GetNestedType("ServerEntry", System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(entryType, "ServerEntry 私有嵌套类");
            var entry = System.Activator.CreateInstance(entryType);
            var dbItem = new SSC.TreeViewItem();
            InvokeMake(tree, "BuildDatabaseGroups", new object[] { dbItem, entry, "db1" });

            var expected = new[] { "表", "视图", "可编程性", "同义词" };
            Assert.AreEqual(expected.Length, dbItem.Items.Count, "库下四组");
            for (int i = 0; i < expected.Length; i++)
            {
                var item = (SSC.TreeViewItem)dbItem.Items[i];
                var dp = item.Header as SSC.DockPanel;
                Assert.IsNotNull(dp, expected[i] + " 行头=图标+文字 DockPanel");
                var tb = dp.Children.OfType<SSC.TextBlock>().FirstOrDefault();
                Assert.IsNotNull(tb, expected[i] + " 组头文字");
                Assert.AreEqual(expected[i], tb.Text, "组顺序（第 " + i + " 位）");
                Assert.AreEqual(SW.FontWeights.Normal, tb.FontWeight, expected[i] + " 组头常规字重（不带粗）");
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// AI 行内建议（C4，审核 R3 用例组）：GhostChunker 词块边界与串接性质、触发条件
    /// 判定（IME/弹窗/执行中/失焦负例）、提示词组装（截断/列反哺）、结果校验、设置持久化。
    /// </summary>
    [TestFixture]
    public class SqlGhostAdvisorTests
    {
        // ── GhostChunker ──

        private static List<string> AllChunks(string text)
        {
            var list = new List<string>();
            var cur = text;
            int guard = 0;
            while (!string.IsNullOrEmpty(cur) && guard++ < 1000)
            {
                var chunk = GhostChunker.NextChunk(cur, out var rest);
                if (chunk.Length == 0) break;
                list.Add(chunk);
                cur = rest;
            }
            return list;
        }

        [Test]
        public void Chunk_QualifiedName_ThreeChunks()
        {
            CollectionAssert.AreEqual(new[] { "dbo", ".", "Orders" }, AllChunks("dbo.Orders"));
        }

        [Test]
        public void Chunk_WhitespaceRunWithNewlineIndent_OneChunk()
        {
            CollectionAssert.AreEqual(new[] { "\n  " }, AllChunks("\n  "), "换行+缩进一段（逐行步进）");
        }

        [TestCase("'it''s'", TestName = "串转义整块")]
        [TestCase("N'ab''c'", TestName = "N串整块")]
        [TestCase("[Weird]]Name]", TestName = "括号名转义整块")]
        [TestCase("@@ROWCOUNT", TestName = "双@整块")]
        [TestCase("##global", TestName = "双#整块")]
        [TestCase("-1.5", TestName = "负数并块")]
        [TestCase("-- 说明文字", TestName = "行注释整块")]
        [TestCase("/* 块 */", TestName = "块注释整块")]
        [TestCase("订单编号", TestName = "CJK连续一块")]
        [TestCase("，", TestName = "全角标点单块")]
        public void Chunk_SingleLexeme(string text)
        {
            var chunks = AllChunks(text);
            Assert.AreEqual(1, chunks.Count, text + " 应为一块，实际 " + string.Join("|", chunks));
        }

        [Test]
        public void Chunk_DoubleDot_FourChunks()
        {
            CollectionAssert.AreEqual(new[] { "dbo", ".", ".", "Orders" }, AllChunks("dbo..Orders"), "双点=两个单标点块");
        }

        [TestCase("SELECT o. FROM dbo.Orders")]
        [TestCase("OrderId, CustomerId\nFROM dbo.Orders")]
        [TestCase("-- 中文注释\n'a''b' [x]]y] ##g @@v -3")]
        public void Chunk_ConcatProperty(string text)
        {
            Assert.IsTrue(GhostChunker.ConcatEquals(text), "全部块串接必须等于原文（吞字符零容忍）");
        }

        [Test]
        public void Chunk_NextChunk_RestContract()
        {
            var chunk = GhostChunker.NextChunk("Orders x", out var rest);
            Assert.AreEqual("Orders", chunk);
            Assert.AreEqual(" x", rest);
        }

        // ── 触发条件（审核 R3#30 负例组）──

        [Test]
        public void ShouldTrigger_HappyPath_True()
        {
            Assert.IsTrue(SqlGhostAdvisor.ShouldTrigger("SELECT o.", "SELECT o.".Length, true, true, false, false, false, true));
        }

        [TestCase(false, true, false, false, false, true, TestName = "AI关")]
        [TestCase(true, false, false, false, false, true, TestName = "通道不可用")]
        [TestCase(true, true, true, false, false, true, TestName = "IME组合期")]
        [TestCase(true, true, false, true, false, true, TestName = "目录弹窗开")]
        [TestCase(true, true, false, false, true, true, TestName = "执行中")]
        [TestCase(true, true, false, false, false, false, TestName = "页签不可见")]
        public void ShouldTrigger_Gates_False(bool ai, bool ch, bool ime, bool popup, bool exec, bool vis)
        {
            Assert.IsFalse(SqlGhostAdvisor.ShouldTrigger("SELECT o.", "SELECT o.".Length, ai, ch, ime, popup, exec, vis));
        }

        [Test]
        public void ShouldTrigger_AnyNonEmptyLine_NoCharWhitelist()
        {
            // 2026-10-26 用户裁定终版："只要不是弹出内置目录补全，都应该 AI 补全"——字符白名单废除
            Assert.IsTrue(SqlGhostAdvisor.ShouldTrigger("WHERE a.fGoodsID =", 18, true, true, false, false, false, true), "行尾=");
            Assert.IsTrue(SqlGhostAdvisor.ShouldTrigger("WHERE a.x +", 11, true, true, false, false, false, true), "行尾+（原白名单不放行）");
            Assert.IsTrue(SqlGhostAdvisor.ShouldTrigger("FROM t1 a WITH", 14, true, true, false, false, false, true), "关键字词尾（弹窗只弹关键字→不拦）");
            Assert.IsTrue(SqlGhostAdvisor.ShouldTrigger("WHERE a.x ", 10, true, true, false, false, false, true), "行尾空格（写新子句）");
            // 空行也触发（2026-10-26 用户实录：WITH(NOLOCK) 行后光标停第 3 行空行——续 WHERE 的位置）
            var doc = "SELECT *\r\nFROM t_BOMM_GoodsMst a WITH(NOLOCK)\r\n";
            Assert.IsTrue(SqlGhostAdvisor.ShouldTrigger(doc, doc.Length, true, true, false, false, false, true),
                "光标在空行（上文完整语句）→ 触发（续新子句）");
            Assert.IsFalse(SqlGhostAdvisor.ShouldTrigger("", 0, true, true, false, false, false, true), "整篇空文档不触发（无从续）");
            Assert.IsFalse(SqlGhostAdvisor.ShouldTrigger("SELECT o.", 9, true, true, false, true, false, true),
                "目录弹窗开（成员位列名）→ AI 让位");
        }

        [Test]
        public void AiGateLabel_Mapping()
        {
            // 2026-10-26 用户需求：连接栏显示 AI 触发信息——门状态映射
            Assert.AreEqual("AI:已关", SqlPane.AiGateLabel(false, true, false, false, true));
            Assert.AreEqual("AI:通道未就绪", SqlPane.AiGateLabel(true, false, false, false, true));
            Assert.AreEqual("AI:输入法中", SqlPane.AiGateLabel(true, true, true, false, true));
            Assert.AreEqual("AI:执行中", SqlPane.AiGateLabel(true, true, false, true, true));
            Assert.AreEqual("AI:页签不可见", SqlPane.AiGateLabel(true, true, false, false, false));
            Assert.IsNull(SqlPane.AiGateLabel(true, true, false, false, true), "无门拦路=待命 null");
        }

        [Test]
        public void ShouldTrigger_EmptyText_False()
        {
            Assert.IsFalse(SqlGhostAdvisor.ShouldTrigger("", 0, true, true, false, false, false, true), "空文本不触发");
        }

        // 2026-11-07 用户实录"两个单引号中输入文本内容时不应有补全提示"：AI 行内建议同款抑制。

        [TestCase("SELECT * FROM t WHERE a = 'x", "未闭合字符串内")]
        [TestCase("SELECT 1 -- x", "行注释内")]
        [TestCase("SELECT 1 /* x", "未闭合块注释内")]
        public void ShouldTrigger_InsideStringOrComment_False(string text, string why)
        {
            Assert.IsFalse(SqlGhostAdvisor.ShouldTrigger(text, text.Length, true, true, false, false, false, true), why);
        }

        [Test]
        public void ShouldTrigger_InsideClosedString_False_AfterQuote_True()
        {
            const string text = "SELECT * FROM t WHERE a = 'x'";
            Assert.IsFalse(SqlGhostAdvisor.ShouldTrigger(text, text.Length - 1, true, true, false, false, false, true),
                "已闭合字符串内（闭引号之前）不得触发 AI 补全");
            Assert.IsTrue(SqlGhostAdvisor.ShouldTrigger(text + " ", text.Length + 1, true, true, false, false, false, true),
                "闭引号之后恢复触发（防过度抑制）");
        }

        // ── 提示词组装 ──

        [Test]
        public void BuildPrompt_IncludesDbAndColumns()
        {
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable>
                {
                    new ScopeTable { Alias = "o", Schema = "dbo", Name = "Orders", Kind = "table", Columns = new List<string> { "OrderId" }, ColumnsKnown = true },
                }
            };
            var p = SqlGhostAdvisor.BuildPrompt("MyDb", "SELECT o. FROM dbo.Orders o", 10, scope, null);
            StringAssert.Contains("当前数据库: MyDb", p);
            StringAssert.Contains("dbo.Orders: OrderId", p, "作用域列反哺（与补全共享语义层）");
            StringAssert.Contains("──光标前文本", p);
        }

        [Test]
        public void BuildPrompt_CrossDbTable_ColumnsFromTableDb()
        {
            // 2026-10-26 用户实录：tp sDemoHr.dbo.Employee 跨库表——列按**表属库**取（当前库是别的库
            // 也要从 tpsDemoHr 拉列），表名带全三段展示；提供器收到的 db 参数须是表属库。
            string seenDb = null;
            var scope = new ScopeModel
            {
                Tables = new List<ScopeTable>
                {
                    new ScopeTable { Db = "tpsDemoHr", Schema = "dbo", Name = "Employee", Alias = "e", Kind = "table" },
                }
            };
            var p = SqlGhostAdvisor.BuildPrompt("DemoHr", "select *\r\nfrom tpsDemoHr.dbo.Employee e", 33, scope,
                (db, sch, tbl) => { seenDb = db; return new List<string> { "DeptID", "EmpName" }; });
            StringAssert.Contains("tpsDemoHr.dbo.Employee: DeptID, EmpName", p, "跨库表三段名+真列名进提示词");
            Assert.AreEqual("tpsDemoHr", seenDb, "列提供器收到表属库（非当前库）");
        }

        [Test]
        public void FromPositionCandidates_PrefixFilter_RealNamesOnly()
        {
            // 2026-10-26 用户实录'哪里有跨库'：from tps 打到一半——当前库目录前缀匹配的真表
            // 进候选（dbo 省略前缀、非 dbo 带 schema），非表/视图不进，无命中 null。
            var objects = new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "tps", Name = "Employee" },
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "tps_order" },
                new CatalogObject { Kind = "view", Schema = "dbo", Name = "TPS_V emp" },
                new CatalogObject { Kind = "proc", Schema = "dbo", Name = "tps_proc" },   // 非表/视图不进
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "other" },
            };
            var c = SqlGhostAdvisor.FromPositionCandidates(objects, "tps");
            StringAssert.Contains("tps.Employee", c, "非 dbo 架构带前缀");
            StringAssert.Contains("tps_order", c, "dbo 省略前缀");
            StringAssert.DoesNotContain("tps_proc", c, "存储过程不进候选");
            StringAssert.DoesNotContain("other", c, "不匹配的不进");
            Assert.IsNull(SqlGhostAdvisor.FromPositionCandidates(objects, "zzz"), "无命中=null（不注入候选行）");
            Assert.IsNull(SqlGhostAdvisor.FromPositionCandidates(null, "tps"), "无目录=null");
        }

        [Test]
        public void BuildPrompt_FromCandidates_LinePresent()
        {
            var p = SqlGhostAdvisor.BuildPrompt("DemoHr", "select *\r\nfrom tps", 18, null, null, "tps.Employee, tps_order");
            StringAssert.Contains("必须从中选", p, "候选行带'禁止编造'指令");
            StringAssert.Contains("tps.Employee, tps_order", p);
            var p2 = SqlGhostAdvisor.BuildPrompt("DemoHr", "select 1", 8, null, null, null);
            StringAssert.DoesNotContain("候选对象", p2, "无候选不加行");
        }

        [Test]
        public void BuildPrompt_TruncatesContext()
        {
            var big = new string('x', 5000);
            var p = SqlGhostAdvisor.BuildPrompt(null, big, big.Length, null, null);
            StringAssert.DoesNotContain(new string('x', 3000), p, "光标前 2400 截断");
        }

        // ── 结果校验 ──

        [TestCase(null, TestName = "空")]
        [TestCase("", TestName = "空白")]
        [TestCase("  \r\n  ", TestName = "纯换行空白")]
        [TestCase("错误：网关超时", TestName = "中文错误头")]
        [TestCase("ERROR: quota exceeded", TestName = "英文错误头")]
        [TestCase("```sql", TestName = "代码围栏头")]
        public void Validate_Bad_ReturnsNull(string text)
        {
            Assert.Null(SqlGhostAdvisor.Validate(text));
        }

        [Test]
        public void Validate_TooLong_ReturnsNull()
        {
            Assert.Null(SqlGhostAdvisor.Validate(new string('a', SqlGhostAdvisor.MaxGhostChars + 1)));
            Assert.NotNull(SqlGhostAdvisor.Validate(new string('a', SqlGhostAdvisor.MaxGhostChars)));
        }

        [Test]
        public void Validate_Good_TrimsLeadingNewlines()
        {
            Assert.AreEqual("OrderId, ", SqlGhostAdvisor.Validate("\r\nOrderId, "));
        }

        [Test]
        public void Validate_FencedContent_Unwrapped()
        {
            // 2026-10-26：严格约束提示词下模型爱用 ```sql 包裹——剥围栏取内容而非整条弃
            Assert.AreEqual("a.x = b.x", SqlGhostAdvisor.Validate("```sql\r\na.x = b.x\r\n```"));
            Assert.AreEqual("on a = b", SqlGhostAdvisor.Validate("```\non a = b\n```"));
            // 围栏头无内容仍弃
            Assert.IsNull(SqlGhostAdvisor.Validate("```sql\r\n```"));
        }

        [Test]
        public void ShouldTrigger_CatalogPopupState_Decides()
        {
            // 2026-10-26 用户裁定终版：目录弹窗**实际状态**决定让位（位置特判废除）——
            // from tps 时目录弹窗开着（架构感知匹配命中真表）→ popupOpen=true → AI 让位；
            // 弹窗没开（无匹配/未连接）→ AI 照常（提示词带真名候选清单兜底）。
            Assert.IsFalse(SqlGhostAdvisor.ShouldTrigger("select *\r\nfrom tps", 18, true, true, false, true, false, true),
                "目录弹窗开着（真表命中）：AI 让位");
            Assert.IsTrue(SqlGhostAdvisor.ShouldTrigger("select *\r\nfrom tps", 18, true, true, false, false, false, true),
                "弹窗未开（无匹配）：AI 照常（FROM 候选注入提示词兜底）");
            Assert.IsTrue(SqlGhostAdvisor.ShouldTrigger("select *\r\nfrom tps.Employee e\r\n", 30, true, true, false, false, false, true),
                "表名已完整（行尾别名后）：照常");
        }

        // ── P0-B/P1-B/P1-C（2026-10-26 升级方案批次1）──

        [Test]
        public void NormalizeInternalGlue_AliasKeywordGlue_Split()
        {
            // 2026-10-26 用户实录：光标在 `…Mst ␣`（空格后），模型返回 bon…——别名 b 与 on
            // 焊死在幽灵内部（边界补空格管不到：光标前是空格无边界风险）
            Assert.AreEqual("b on a.fGoodsID = b.fStdGoodsID",
                SqlGhostAdvisor.NormalizeInternalGlue("bon a.fGoodsID = b.fStdGoodsID"));
            Assert.AreEqual("a WHERE b = 1", SqlGhostAdvisor.NormalizeInternalGlue("aWHERE b = 1"));
        }

        [Test]
        public void NormalizeInternalGlue_RealWords_NotHarmed()
        {
            Assert.AreEqual("person", SqlGhostAdvisor.NormalizeInternalGlue("person"), "真词不误杀（前缀>2）");
            Assert.AreEqual("region", SqlGhostAdvisor.NormalizeInternalGlue("region"));
            Assert.AreEqual("band", SqlGhostAdvisor.NormalizeInternalGlue("band"), "and 不在拆分集");
            Assert.AreEqual("on a=1", SqlGhostAdvisor.NormalizeInternalGlue("on a=1"), "已是分开的不动");
            Assert.AreEqual("b on a=1", SqlGhostAdvisor.NormalizeInternalGlue("b on a=1"));
            Assert.AreEqual("fStdGoodsID", SqlGhostAdvisor.NormalizeInternalGlue("fStdGoodsID"));
            Assert.AreEqual("", SqlGhostAdvisor.NormalizeInternalGlue(""));
        }

        [Test]
        public void NormalizeInternalGlue_ClosingBracketWord_SpaceInserted()
        {
            // 2026-10-26 用户实录：WITH(nolock)ON / )INNER——模型自己生成的收尾括号后漏空格
            // 焊死在幽灵内部（接缝剥回声、开头补空格都管不到内部）
            Assert.AreEqual("INNER JOIN t WITH(nolock) ON a.x = b.x",
                SqlGhostAdvisor.NormalizeInternalGlue("INNER JOIN t WITH(nolock)ON a.x = b.x"));
            Assert.AreEqual("b) WHERE c = 1", SqlGhostAdvisor.NormalizeInternalGlue("b)WHERE c = 1"));
            Assert.AreEqual("[col] FROM t", SqlGhostAdvisor.NormalizeInternalGlue("[col]FROM t"));
            // 一条幽灵多处粘连全修
            Assert.AreEqual("WITH(nolock) INNER JOIN t2 WITH(nolock) ON x",
                SqlGhostAdvisor.NormalizeInternalGlue("WITH(nolock)INNER JOIN t2 WITH(nolock)ON x"));
            // 合法紧贴不动：开括号+词 / 收尾括号+开括号 / 逗号等号常规紧贴 / 收尾括号后非词字符
            Assert.AreEqual("(SELECT 1)", SqlGhostAdvisor.NormalizeInternalGlue("(SELECT 1)"));
            Assert.AreEqual("(a)(b)", SqlGhostAdvisor.NormalizeInternalGlue("(a)(b)"));
            Assert.AreEqual("a,b FROM t", SqlGhostAdvisor.NormalizeInternalGlue("a,b FROM t"));
            Assert.AreEqual("COUNT(*) FROM t", SqlGhostAdvisor.NormalizeInternalGlue("COUNT(*) FROM t"));
            // 与规则一叠加：nolock)on → 先括号插空格，on 独立成词（runLen=2）不再触发词拆分
            Assert.AreEqual("WITH(nolock) on a", SqlGhostAdvisor.NormalizeInternalGlue("WITH(nolock)on a"));
        }

        [Test]
        public void DebounceConstants_AlignedToResearch()
        {
            Assert.LessOrEqual(SqlGhostAdvisor.DebounceMs, 400, "防抖对齐业界（45~75ms 起，我们保守 350）");
            Assert.LessOrEqual(SqlGhostAdvisor.CooldownMs, 1000, "冷却 2s→1s");
        }

        [Test]
        public void CountPrefixTokens_WordSegments()
        {
            Assert.AreEqual(0, SqlGhostAdvisor.CountPrefixTokens("", 0), "空文档");
            Assert.AreEqual(1, SqlGhostAdvisor.CountPrefixTokens("SELECT *", 8), "SELECT=1 词（* 非词字符不计）");
            Assert.AreEqual(3, SqlGhostAdvisor.CountPrefixTokens("SELECT * FROM t", 15), "SELECT/FROM/t=3 词");
            // 窗口截断：MaxBeforeChars 之外不计
            Assert.LessOrEqual(SqlGhostAdvisor.CountPrefixTokens(string.Join(" ", System.Linq.Enumerable.Repeat("w", 1000)), 20000),
                SqlGhostAdvisor.CountPrefixTokens("w w", 3) + 2400 / 2, "长文只计窗口内");
        }

        [Test]
        public void IsRepetitive_ClauseLoop_Detected()
        {
            // 审核⑤实证正例：AND a.x=1 ×3 的块周期=8——旧阈值≤4 判不出
            Assert.IsTrue(SqlGhostAdvisor.IsRepetitive("AND a.x=1 AND a.x=1 AND a.x=1"), "子句循环拼接=复读");
            Assert.IsTrue(SqlGhostAdvisor.IsRepetitive("x = 1 x = 1 x = 1"), "简单表达式复读");
        }

        [Test]
        public void IsRepetitive_NormalMulticlause_NotFlagged()
        {
            Assert.IsFalse(SqlGhostAdvisor.IsRepetitive("WHERE a.x = 1 AND b.y = 2 OR c.z = 3"), "各不同子句不判");
            Assert.IsFalse(SqlGhostAdvisor.IsRepetitive("ORDER BY fDate, fQty DESC"), "排序列表不判");
        }

        [Test]
        public void IsRepetitive_Closers_GuardNotFlagged()
        {
            // 误报护栏（审核⑤）：嵌套闭合 ))))))) = 周期 1 无词块——不判
            Assert.IsFalse(SqlGhostAdvisor.IsRepetitive(")))))))"), "闭括号串不误报");
            Assert.IsFalse(SqlGhostAdvisor.IsRepetitive(")"), "单块不判");
            Assert.IsFalse(SqlGhostAdvisor.IsRepetitive(""), "空文本不判");
        }

        // ── 设置持久化（用户裁定：默认读上次设置）──

        [Test]
        public void Settings_DefaultOff_WhenNoFile()
        {
            var store = new SqlPaneSettingsStore(Path.Combine(Path.GetTempPath(), "odc-test-" + Guid.NewGuid().ToString("N"), "settings.json"));
            Assert.IsFalse(store.Load().AiSuggestions, "首次无记录默认关（数据出境显式 opt-in）");
        }

        [Test]
        public void Settings_Roundtrip()
        {
            var path = Path.Combine(Path.GetTempPath(), "odc-test-" + Guid.NewGuid().ToString("N"), "settings.json");
            var store = new SqlPaneSettingsStore(path);
            store.Save(new SqlPaneSettings { AiSuggestions = true });
            Assert.IsTrue(new SqlPaneSettingsStore(path).Load().AiSuggestions, "启动读上次设置");
            store.Save(new SqlPaneSettings { AiSuggestions = false });
            Assert.IsFalse(new SqlPaneSettingsStore(path).Load().AiSuggestions);
        }

        [Test]
        public void Settings_BadJson_FallsBackToDefault()
        {
            var path = Path.Combine(Path.GetTempPath(), "odc-test-" + Guid.NewGuid().ToString("N"), "settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "{{{broken");
            var s = new SqlPaneSettingsStore(path).Load();
            Assert.IsFalse(s.AiSuggestions, "坏 JSON 容错回落默认关");
            Assert.IsNull(s.GhostModelKey, "模型回落跟随会话");
            Assert.IsTrue(s.GhostDisableThinking, "禁思考回落默认开");
        }

        // ── 2026-10-26 AI 建议强化：专用模型/禁思考持久化 ──

        [Test]
        public void Settings_GhostModelAndThinking_Roundtrip()
        {
            var path = Path.Combine(Path.GetTempPath(), "odc-test-" + Guid.NewGuid().ToString("N"), "settings.json");
            var store = new SqlPaneSettingsStore(path);
            store.Save(new SqlPaneSettings { AiSuggestions = true, GhostModelKey = "fast", GhostModelVariant = "flash-2", GhostDisableThinking = false });
            var s1 = new SqlPaneSettingsStore(path).Load();
            Assert.AreEqual("fast", s1.GhostModelKey, "专用模型配置键持久化");
            Assert.AreEqual("flash-2", s1.GhostModelVariant, "具体型号持久化");
            Assert.IsFalse(s1.GhostDisableThinking, "禁思考关状态持久化");
            Assert.IsTrue(s1.AiSuggestions, "旧字段不受新字段影响");
            // 清回跟随会话
            store.Save(new SqlPaneSettings { GhostModelKey = null, GhostModelVariant = null, GhostDisableThinking = true });
            var s2 = new SqlPaneSettingsStore(path).Load();
            Assert.IsNull(s2.GhostModelKey, "空配置键=跟随会话");
            Assert.IsNull(s2.GhostModelVariant);
            Assert.IsTrue(s2.GhostDisableThinking);
        }

        [Test]
        public void Settings_NewKeysDefault_OnOldFormatFile()
        {
            // 老格式 settings.json（只有 aiSuggestions/completionEnabled）→ 新键走默认
            var path = Path.Combine(Path.GetTempPath(), "odc-test-" + Guid.NewGuid().ToString("N"), "settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "{\"aiSuggestions\":true,\"completionEnabled\":false}");
            var s = new SqlPaneSettingsStore(path).Load();
            Assert.IsTrue(s.AiSuggestions, "老键照常");
            Assert.IsFalse(s.CompletionEnabled);
            Assert.IsNull(s.GhostModelKey, "新键缺失=跟随会话");
            Assert.IsNull(s.GhostModelVariant);
            Assert.IsTrue(s.GhostDisableThinking, "新键缺失=禁思考默认开");
        }

        // ── 2026-10-26 加固②：跟随会话遇思考锁死自动降级（ResolveGhostModel 纯静态） ──

        private static LlmModelInfo M(string id, string mid, bool locked, bool active = false)
        {
            return new LlmModelInfo { Id = id, ModelId = mid, Name = mid, ThinkingLocked = locked, IsActive = active };
        }

        [Test]
        public void ResolveGhostModel_ExplicitKey_Wins()
        {
            var r = SqlGhostAdvisor.ResolveGhostModel(
                new SqlPaneSettings { GhostModelKey = "mine", GhostModelVariant = "glm-5.3" },
                new List<LlmModelInfo> { M("a", "x", true, true) });
            Assert.AreEqual("mine", r.Key, "用户显式选择优先（锁死也尊重——宿主侧降强度）");
            Assert.IsFalse(r.FallbackApplied);
            Assert.IsFalse(r.Locked, "清单里没有 mine 配置 → 锁死态不可知按 false");
        }

        [Test]
        public void ResolveGhostModel_LockedFlag_ThreeStates()
        {
            // ① 显式选锁死 → Locked=true（放大输出预算的依据）
            var explicitLocked = SqlGhostAdvisor.ResolveGhostModel(
                new SqlPaneSettings { GhostModelKey = "z", GhostModelVariant = "glm-5.3" },
                new List<LlmModelInfo> { M("z", "glm-5.3", true), M("d", "glm-4.7", false) });
            Assert.IsTrue(explicitLocked.Locked, "显式选锁死模型 → Locked");

            // ② 跟随+活动锁死+有得降 → 降级目标非锁死 → Locked=false
            var fallback = SqlGhostAdvisor.ResolveGhostModel(new SqlPaneSettings(),
                new List<LlmModelInfo> { M("z", "glm-5.3", true, true), M("d", "glm-4.7", false) });
            Assert.IsTrue(fallback.FallbackApplied);
            Assert.IsFalse(fallback.Locked, "降级到非锁死 → Locked=false（128 预算够）");

            // ③ 全锁死无处降 → 保持跟随且 Locked=true（768 预算兜底）
            var allLocked = SqlGhostAdvisor.ResolveGhostModel(new SqlPaneSettings(),
                new List<LlmModelInfo> { M("a", "glm-5.3", true, true) });
            Assert.IsTrue(allLocked.Locked, "全锁死无处降 → Locked=true");
        }

        [Test]
        public void ResolveGhostModel_FollowUnlockedActive_KeepsFollow()
        {
            var r = SqlGhostAdvisor.ResolveGhostModel(new SqlPaneSettings(),
                new List<LlmModelInfo> { M("a", "glm-4.7", false, true), M("b", "y", false) });
            Assert.IsNull(r.Key, "活动模型可禁思考=纯跟随（null）");
            Assert.IsFalse(r.FallbackApplied);
        }

        [Test]
        public void ResolveGhostModel_FollowLockedActive_FallsToFirstUnlocked()
        {
            var r = SqlGhostAdvisor.ResolveGhostModel(new SqlPaneSettings(),
                new List<LlmModelInfo>
                {
                    M("zhipu", "glm-5.3", true, true),      // 活动模型锁死
                    M("zhipu", "glm-5.3-flash", true),       // 锁死不算降级目标
                    M("deepseek", "glm-4.7", false),         // 第一个非锁死→降级目标
                    M("other", "k", false),
                });
            Assert.AreEqual("deepseek", r.Key, "降级到清单第一个非锁死模型");
            Assert.AreEqual("glm-4.7", r.Variant);
            Assert.IsTrue(r.FallbackApplied);
        }

        [Test]
        public void ResolveGhostModel_AllLocked_KeepsFollow()
        {
            var r = SqlGhostAdvisor.ResolveGhostModel(new SqlPaneSettings(),
                new List<LlmModelInfo> { M("a", "glm-5.3", true, true) });
            Assert.IsNull(r.Key, "无非锁死模型可降=保持跟随（宿主侧降强度兜底）");
            Assert.IsFalse(r.FallbackApplied);
        }

        [Test]
        public void GhostFallbackHint_Text_OnlyWhenFallback()
        {
            var hint = SqlPane.GhostFallbackHint(new List<LlmModelInfo>
            {
                M("z", "glm-5.3", true, true),
                M("d", "glm-4.7", false),
            });
            Assert.IsNotNull(hint, "触发降级=有提示");
            StringAssert.Contains("glm-4.7", hint);
            StringAssert.Contains("自动降级", hint);
            Assert.IsNull(SqlPane.GhostFallbackHint(new List<LlmModelInfo> { M("a", "x", false, true) }),
                "未降级无提示行");
        }

        // ── 回声/重叠剥离（2026-10-26 一轮实录 on→onon；二轮实录 tps→tpstpsDemoHr） ──
        // 统一规则：幽灵以当前词开头即剥掉该词（显示/插入都在光标处=当前词之后）。

        [Test]
        public void StripEchoPrefix_DuplicatedWholeWord_Stripped()
        {
            // 一轮实录原样复刻：JOIN 条件行输入 on（光标紧跟词尾），模型回声 on a.goodsid…
            var text = "SELECT * FROM t a JOIN s b \r\non";
            var g = SqlGhostAdvisor.StripEchoPrefix("on a.goodsid = b.goodsid", text, text.Length);
            Assert.AreEqual(" a.goodsid = b.goodsid", g);
        }

        [Test]
        public void StripEchoPrefix_PartialWordOverlap_Stripped()
        {
            // 二轮实录：打 tps（词没打完），模型续写把 tps 含在开头（tpsDemoHr…）——
            // 旧"词内补全保留整词"规则会显示成 tpstpsDemoHr；剥掉后 tps+DemoHr… 恰好正确
            var text = "select *\r\nfrom tps";
            Assert.AreEqual("DemoHr.dbo.Employee e\r\ninner join DemoHr.dbo.Department d on e.DeptID = d.DeptID",
                SqlGhostAdvisor.StripEchoPrefix("tpsDemoHr.dbo.Employee e\r\ninner join DemoHr.dbo.Department d on e.DeptID = d.DeptID", text, text.Length));
        }

        [Test]
        public void StripEchoPrefix_WordCompletion_StripsTypedPart()
        {
            // 词内补全同样剥已敲部分：显示/插入在光标处，合并结果不变
            Assert.AreEqual("ECT 1", SqlGhostAdvisor.StripEchoPrefix("SELECT 1", "SELECT * FROM t\r\nWHERE sel", 26), "sel+ECT=SELECT");
            Assert.AreEqual("n a.x = b.x", SqlGhostAdvisor.StripEchoPrefix("on a.x = b.x", "JOIN s b \r\no", 12), "o+n=on");
        }

        [Test]
        public void StripEchoPrefix_ClosingBracketEcho_Stripped()
        {
            // 2026-10-26 用户实录：…WITH(NOLOCK)| 幽灵 ")WHERE …"——模型把刚打的 ) 原样吐回：
            // 词回声规则够不着（光标前非词字符），幽灵自带 ) 叠在已打 ) 上、WHERE 紧贴渲染=
            // 粘着假象，Tab 还会插出双括号。剥掉后由 EnsureLeadingSpace 收尾标点规则补空格
            var text = "SELECT *\r\nFROM t_BOMM_GoodsMst a WITH(NOLOCK)";
            var stripped = SqlGhostAdvisor.StripEchoPrefix(")WHERE a.fGoodsType = '成品'", text, text.Length);
            Assert.AreEqual("WHERE a.fGoodsType = '成品'", stripped, "右括号回声剥掉");
            // 管道顺序（Fire 同序）：剥回声 → 边界补空格 → 显示/落盘都带空格
            Assert.AreEqual(" WHERE a.fGoodsType = '成品'",
                SqlGhostAdvisor.EnsureLeadingSpace(stripped, text, text.Length), "剥后 ) 边界补空格");
            // 多层收尾括号逐字符剥
            Assert.AreEqual("WHERE x", SqlGhostAdvisor.StripEchoPrefix("])WHERE x", "SELECT [c])", 11), "]+) 连续剥");
            // 合法续写不动：文本尾非收尾括号（模型补右括号场景——用户自己打 ) 走续显消费）
            Assert.AreEqual(") WHERE x", SqlGhostAdvisor.StripEchoPrefix(") WHERE x", "FROM t WITH(NOLOCK", 18), "文本尾非括号不剥");
            // 词回声路径不受影响
            Assert.AreEqual(" a.x", SqlGhostAdvisor.StripEchoPrefix("on a.x", "WHERE on", 8));
        }

        [Test]
        public void StripEchoPrefix_ExactEcho_Cleared_AndNoEcho_Unchanged()
        {
            Assert.AreEqual("", SqlGhostAdvisor.StripEchoPrefix("on", "WHERE on", 8), "幽灵恰=当前词=纯回声→清空");
            Assert.AreEqual("count(*)", SqlGhostAdvisor.StripEchoPrefix("count(*)", "SELECT c", 7), "当前词 c、幽灵 count（首部不同）→原样");
            Assert.AreEqual(" a = b", SqlGhostAdvisor.StripEchoPrefix("ON a = b", "on", 2), "大小写不敏感");
        }

        // ── 关键字边界补空格（2026-10-26 一轮实录 WHERE+幽灵a.fGoodsType；二轮实录别名a+幽灵WHERE） ──

        [Test]
        public void EnsureLeadingSpace_AfterKeyword_SpacePrepended()
        {
            // 一轮实录复刻：WHERE 词尾 + 幽灵 a.fGoodsType=…（无前导空格）→ 补空格（方向①前词是关键字）
            var text = "SELECT *\r\nFROM t a\r\nWHERE";
            Assert.AreEqual(" a.fGoodsType = '虚拟件'", SqlGhostAdvisor.EnsureLeadingSpace("a.fGoodsType = '虚拟件'", text, text.Length));
            // INNER + JOIN → "INNER JOIN"
            Assert.AreEqual(" JOIN t2 b ON a.x=b.x", SqlGhostAdvisor.EnsureLeadingSpace("JOIN t2 b ON a.x=b.x", "FROM t1 a INNER", 15));
        }

        [Test]
        public void EnsureLeadingSpace_GhostStartsWithKeyword_SpacePrepended()
        {
            // 二轮实录复刻（方向②幽灵首token是关键字）：FROM t_BOMM_GoodsMst a + 幽灵 WHERE…
            // 前词是别名 a（非关键字）——旧单向规则漏此方向，粘成 aWHERE
            var text = "select *\r\nFROM t_BOMM_GoodsMst a";
            Assert.AreEqual(" WHERE a.fGoodsID = '0001'",
                SqlGhostAdvisor.EnsureLeadingSpace("WHERE a.fGoodsID = '0001'", text, text.Length));
            // 别名后接 AND 开头的新条件同此
            Assert.AreEqual(" AND b.x = 1", SqlGhostAdvisor.EnsureLeadingSpace("AND b.x = 1", "WHERE a.x = 1 AND b", 19));
        }

        [Test]
        public void EnsureLeadingSpace_NonKeywordOrAlreadySpaced_Unchanged()
        {
            // 两边都不是关键字（词内续写）：tps + DemoHr… 不补（合并才是 tpsDemoHr）
            var t1 = "select *\r\nfrom tps";
            Assert.AreEqual("DemoHr.dbo.Employee", SqlGhostAdvisor.EnsureLeadingSpace("DemoHr.dbo.Employee", t1, t1.Length));
            // 词内续写：sel + ECT… 不补（sel+ECT=SELECT）
            Assert.AreEqual("ECT 1", SqlGhostAdvisor.EnsureLeadingSpace("ECT 1", "SELECT * FROM t\r\nWHERE sel", 26));
            // 幽灵已带前导空格 → 不动
            var t2 = "WHERE on";
            Assert.AreEqual(" a = b", SqlGhostAdvisor.EnsureLeadingSpace(" a = b", t2, t2.Length));
            // 光标前是空格 → 无粘连风险，不动
            var t3 = "WHERE ";
            Assert.AreEqual("a.x = 1", SqlGhostAdvisor.EnsureLeadingSpace("a.x = 1", t3, t3.Length));
            // 标点开头（如 . 续接）→ 不动
            Assert.AreEqual(".dbo.Employee", SqlGhostAdvisor.EnsureLeadingSpace(".dbo.Employee", "from tpsDemoHr", 12));
        }

        [Test]
        public void EnsureLeadingSpace_IdentifierGlue_PrefixPredicateDecides()
        {
            // 方向③（2026-10-26 用户质证"必须考虑好与行末字母间空格"）：
            // 别名 b（词已完整，非任何已知标识符前缀）+ 幽灵 fQty → 补空格（旧规则粘成 bfQty）
            Assert.AreEqual(" fQty > 5", SqlGhostAdvisor.EnsureLeadingSpace("fQty > 5", "AND b", 5, w => false),
                "前词完整（判定器 false=无更长已知标识符）→ 新 token 补空格");
            // fGoo 是 fGoodsID 严格前缀（词没打完）+ 幽灵 dsID… → 不补（fGoo+dsID=fGoodsID）
            Assert.AreEqual("dsID = 1", SqlGhostAdvisor.EnsureLeadingSpace("dsID = 1", "WHERE fGoo", 10, w => w == "fGoo"),
                "前词是已知标识符严格前缀 → 词内续写不补");
            // 无判定器（旧三参调用）→ 保守不补（既有行为兼容）
            Assert.AreEqual("fQty > 5", SqlGhostAdvisor.EnsureLeadingSpace("fQty > 5", "AND b", 4));
        }

        [Test]
        public void EnsureLeadingSpace_AfterClosingPunct_SpacePrepended()
        {
            // 2026-10-26 用户实录截图：WITH(NOLOCK) 后幽灵 WHERE 直接拼成 )WHERE——
            // 旧规则"光标前非词字符=无粘连"对收尾标点不成立，右括号后跟词字符同样是粘连
            var t1 = "SELECT *\r\nFROM t_BOMM_GoodsMst b WITH(NOLOCK)";
            Assert.AreEqual(" WHERE b.fGoodsID IS NOT NULL",
                SqlGhostAdvisor.EnsureLeadingSpace("WHERE b.fGoodsID IS NOT NULL", t1, t1.Length));
            // SELECT * + FROM：* 后跟词字符
            Assert.AreEqual(" FROM tps", SqlGhostAdvisor.EnsureLeadingSpace("FROM tps", "SELECT *", 8));
            // 等号/逗号/引号收尾后跟词字符
            Assert.AreEqual(" AND c", SqlGhostAdvisor.EnsureLeadingSpace("AND c", "WHERE a=1 AND b='x'", 19));
            Assert.AreEqual(" b.x", SqlGhostAdvisor.EnsureLeadingSpace("b.x", "SELECT a,", 9));
        }

        [Test]
        public void EnsureLeadingSpace_AfterOpeningPunct_Unchanged()
        {
            // 开括号/点限定符后紧贴是正确形态，不补
            Assert.AreEqual("SELECT 1", SqlGhostAdvisor.EnsureLeadingSpace("SELECT 1", "FROM (", 6));
            Assert.AreEqual("name] FROM t", SqlGhostAdvisor.EnsureLeadingSpace("name] FROM t", "SELECT [", 8));
            Assert.AreEqual("fGoodsID = 1", SqlGhostAdvisor.EnsureLeadingSpace("fGoodsID = 1", "WHERE a.", 8));
        }

        [Test]
        public void EnsureLeadingSpace_KeywordWordContinuation_NoSpace()
        {
            // 2026-10-26 取证驱动 v3 抓获：打到 WHER 中途停顿发火，模型逐字补全关键字（幽灵
            // E a…）——前词+幽灵词头合并恰成关键字=词内续写，不补空格（旧实现漏到③被当完整
            // 词硬插成 "WHER E a…"）
            Assert.AreEqual("E a.fGoodsCode = 'G001'",
                SqlGhostAdvisor.EnsureLeadingSpace("E a.fGoodsCode = 'G001'",
                    "SELECT *\r\nFROM t_BOMM_GoodsMst a WITH(NOLOCK) WHER", 50), "WHER+E=WHERE 词内续写");
            // 判定器在场且返回 false 也不得插空（②½ 先于③——否则 "WHER E" 复发）
            Assert.AreEqual("E a.fGoodsCode = 'G001'",
                SqlGhostAdvisor.EnsureLeadingSpace("E a.fGoodsCode = 'G001'",
                    "SELECT * FROM t WHER", 20, w => false), "②½ 优先于③");
            // 合并非关键字（WHERa）→ 仍走③补空格
            Assert.AreEqual(" a.fGoodsCode",
                SqlGhostAdvisor.EnsureLeadingSpace("a.fGoodsCode", "SELECT * FROM t WHER", 20, w => false),
                "合并不成关键字→完整词边界");
            // sel+ECT=SELECT（带判定器的旧用例回归：正理由从③挪到②½，结果不变）
            Assert.AreEqual("ECT 1",
                SqlGhostAdvisor.EnsureLeadingSpace("ECT 1", "SELECT * FROM t\r\nWHERE sel", 26, w => false));
        }
    }
}

using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// SqlPlugin 描述符/适配器面（容器化 B 期）：四工具的 v1.3 全字段语义（StrongAsk/RunsOffSta/
    /// ExcludeFromSubAgents/超时/预览委托/动态标题/schema）、适配器冒烟（缺参/闸拒/状态形状）、
    /// 提示词段、页签契约语义（PaneTitle/OnPaneClosed 幂等）。
    /// </summary>
    [TestFixture]
    public class SqlPluginTests
    {
        private static SqlPlugin NewPlugin()
        {
            var p = new SqlPlugin();
            p.Initialize(null);
            return p;
        }

        [Test]
        public void Plugin_Identity_And_Manifest()
        {
            var p = NewPlugin();
            Assert.AreEqual("sql", p.Id);
            Assert.IsNotNull(p.Manifest);
            Assert.AreEqual(PluginContract.Major, p.Manifest.ContractMajor);
            Assert.AreEqual("sql", p.Manifest.Id);
            Assert.IsFalse(p.Matches(new HarnessProviderContext { Provider = "anything" }));
            Assert.IsNull(p.GetModelCatalog(new HarnessProviderContext()));
        }

        [Test]
        public void Tools_YieldFour_WithFullSemantics()
        {
            var tools = NewPlugin().GetTools();
            Assert.AreEqual(4, tools.Count(t => t.Name == "sql_get_state" || t.Name == "sql_query" || t.Name == "sql_execute" || t.Name == "sql_set_editor"), "原四工具仍在");
            var get = tools.First(t => t.Name == "sql_get_state");
            var qry = tools.First(t => t.Name == "sql_query");
            var exe = tools.First(t => t.Name == "sql_execute");
            var set = tools.First(t => t.Name == "sql_set_editor");

            Assert.IsFalse(get.NeedsWrite);
            Assert.IsFalse(qry.NeedsWrite);
            Assert.IsTrue(exe.NeedsWrite);
            Assert.IsTrue(set.NeedsWrite);
            Assert.IsTrue(get.RunsOffSta && qry.RunsOffSta && exe.RunsOffSta && set.RunsOffSta, "DB I/O 全族 worker 线程");
            Assert.IsTrue(exe.StrongAsk, "sql_execute 强审批");
            Assert.AreEqual("数据库写操作", exe.StrongAskCategory);
            Assert.IsTrue(set.ExcludeFromSubAgents, "sql_set_editor 子代理排除");
            Assert.AreEqual(600, qry.TimeoutSeconds, "v4 §1.4：timeout 特例放宽（外层 attr=600 恒定）");
            Assert.AreEqual("timeoutSeconds", qry.TimeoutParamName);
            Assert.AreEqual(300, exe.TimeoutSeconds);
            StringAssert.Contains("timeoutSeconds", qry.ParametersSchemaJson);
            // 2026-10-28：sql 变可选——use_editor=true 直接执行编辑器全文（免 15KB 手抄实录）
            StringAssert.Contains("use_editor", exe.ParametersSchemaJson);
            StringAssert.Contains("\"required\":false", exe.ParametersSchemaJson, "sql 可选（use_editor 替代转写）");
            Assert.IsNotNull(exe.PermissionPreviewBuilder, "预览委托在场");
            Assert.IsNotNull(exe.PermissionLabelEnricher, "标签增强在场");
            foreach (var t in tools)
            {
                Assert.IsFalse(string.IsNullOrEmpty(t.DisplayTitleZh), t.Name + " zh 标题");
                Assert.IsFalse(string.IsNullOrEmpty(t.DisplayTitleEn), t.Name + " en 标题");
            }
        }

        [Test]
        public void Tools_YieldSeven_MetaDepsPlanSemantics()
        {
            // 三期 v3（2026-10-26）：三只只读工具 + captureActualPlan 扩参；2026-10-28 编辑器行级两工具；
            // 2026-11-04 面板所见读取两只（sql_result_read/sql_plan_read）
            var tools = NewPlugin().GetTools();
            Assert.AreEqual(18, tools.Count, "四原工具 + 元数据/依赖/计划/检索/历史计划五只 + sql_result_page + 编辑器行级两只 + 面板所见读取两只 + 页签命令三只 + 断线重连一只");
            var det = tools.First(t => t.Name == "sql_object_detail");
            var dep = tools.First(t => t.Name == "sql_dependencies");
            var plan = tools.First(t => t.Name == "sql_explain_plan");
            foreach (var t in new[] { det, dep, plan })
            {
                Assert.IsFalse(t.NeedsWrite, t.Name + " 只读免审批");
                Assert.IsTrue(t.RunsOffSta, t.Name + " worker 线程");
                Assert.IsFalse(t.ExcludeFromSubAgents, t.Name + " 子代理放行（研究型子代理受益）");
                Assert.IsFalse(string.IsNullOrEmpty(t.DisplayTitleZh), t.Name + " zh 标题");
                Assert.IsFalse(string.IsNullOrEmpty(t.DisplayTitleEn), t.Name + " en 标题");
                Assert.IsFalse(string.IsNullOrEmpty(t.ParametersSchemaJson), t.Name + " schema 非空");
            }
            Assert.AreEqual(60, det.TimeoutSeconds);
            Assert.AreEqual(60, dep.TimeoutSeconds);
            Assert.AreEqual(120, plan.TimeoutSeconds);
            Assert.AreEqual("timeoutSeconds", plan.TimeoutParamName);
            StringAssert.Contains("captureActualPlan", tools.First(t => t.Name == "sql_execute").ParametersSchemaJson, "sql_execute 扩参");
            StringAssert.Contains("\"object\"", det.ParametersSchemaJson);
            StringAssert.Contains("\"direction\"", dep.ParametersSchemaJson);
            StringAssert.Contains("\"actual\"", plan.ParametersSchemaJson);
            // schema JSON 可解析（必填位合法）
            foreach (var t in new[] { det, dep, plan })
            {
                using (var doc = System.Text.Json.JsonDocument.Parse(t.ParametersSchemaJson))
                    Assert.AreEqual(System.Text.Json.JsonValueKind.Array, doc.RootElement.ValueKind, t.Name + " schema 是 JSON 数组");
            }
            // 2026-11-04 面板所见读取两只：只读免审批 + worker + 子代理放行 + tab 参数自动追加
            var rr = tools.First(t => t.Name == "sql_result_read");
            var pr = tools.First(t => t.Name == "sql_plan_read");
            foreach (var t in new[] { rr, pr })
            {
                Assert.IsFalse(t.NeedsWrite, t.Name + " 只读免审批");
                Assert.IsTrue(t.RunsOffSta, t.Name + " worker 线程");
                Assert.IsFalse(t.ExcludeFromSubAgents, t.Name + " 子代理放行");
                StringAssert.Contains("\"tab\"", t.ParametersSchemaJson, t.Name + " tab 作用域参数（AddTabScoping 全族）");
                using (var doc = System.Text.Json.JsonDocument.Parse(t.ParametersSchemaJson))
                    Assert.AreEqual(System.Text.Json.JsonValueKind.Array, doc.RootElement.ValueKind, t.Name + " schema 是 JSON 数组");
            }
            StringAssert.Contains("\"offset\"", rr.ParametersSchemaJson, "sql_result_read 分页参数");
            StringAssert.Contains("\"set\"", rr.ParametersSchemaJson);
            StringAssert.Contains("\"format\"", pr.ParametersSchemaJson, "sql_plan_read tree/xml 档");
            // 2026-11-11 断线重连：审批卡（改连接状态）+ worker（Open 触网）+ 同目标/新会话预览披露
            var re = tools.First(t => t.Name == "sql_reconnect");
            Assert.IsTrue(re.NeedsWrite, "重连改变连接状态，走审批");
            Assert.IsTrue(re.RunsOffSta, "Open() 触网必须 worker 线程");
            Assert.AreEqual(30, re.TimeoutSeconds);
            Assert.IsNotNull(re.PermissionPreviewBuilder, "预览披露同目标/新会话语义");
            Assert.IsFalse(re.ExcludeFromSubAgents, "子代理遇断线可自愈（研究型长跑受益）");
            StringAssert.Contains("\"tab\"", re.ParametersSchemaJson, "tab 作用域参数（AddTabScoping 全族）");
            using (var doc = System.Text.Json.JsonDocument.Parse(re.ParametersSchemaJson))
            {
                Assert.AreEqual(System.Text.Json.JsonValueKind.Array, doc.RootElement.ValueKind, "sql_reconnect schema 是 JSON 数组");
                Assert.AreEqual(1, doc.RootElement.GetArrayLength(), "只有 AddTabScoping 追加的 tab（无重复参数）");
            }
        }

        [Test]
        public void Tools_TabCommands_Descriptors()
        {
            // 2026-11-08 用户需求「页签新增和关闭、保存功能让 ai 可以调用」
            var tools = NewPlugin().GetTools();
            var fresh = tools.First(t => t.Name == "sql_tab_new");
            var close = tools.First(t => t.Name == "sql_tab_close");
            var save = tools.First(t => t.Name == "sql_tab_save");
            foreach (var t in new[] { fresh, close, save })
            {
                Assert.IsTrue(t.NeedsWrite, t.Name + " 写面（建/关/存都走审批）");
                Assert.IsTrue(t.RunsOffSta, t.Name + " worker 线程（面板宿主负责 UI marshal）");
                Assert.IsTrue(t.ExcludeFromSubAgents, t.Name + " 子代理排除（UI 结构动作=主线可见面）");
                Assert.IsFalse(string.IsNullOrEmpty(t.DisplayTitleZh), t.Name + " zh 标题");
                Assert.IsFalse(string.IsNullOrEmpty(t.DisplayTitleEn), t.Name + " en 标题");
                StringAssert.Contains("\"tab\"", t.ParametersSchemaJson, t.Name + " tab 作用域参数（AddTabScoping 全族）");
                using (var doc = System.Text.Json.JsonDocument.Parse(t.ParametersSchemaJson))
                    Assert.AreEqual(System.Text.Json.JsonValueKind.Array, doc.RootElement.ValueKind, t.Name + " schema 是 JSON 数组");
            }
            Assert.IsFalse(fresh.Destructive, "新建页签不动现有内容");
            Assert.IsTrue(close.Destructive, "关页签可丢未保存 SQL=不可逆");
            Assert.IsFalse(save.Destructive, "保存只增不改（覆盖外来源需 overwrite=true 显式声明）");
            Assert.IsNotNull(close.PermissionPreviewBuilder, "关页签权限卡预览（哪个页签/多少未保存内容）");
            Assert.IsNotNull(save.PermissionPreviewBuilder, "保存权限卡预览（目标路径/覆盖）");
            StringAssert.Contains("\"activate\"", fresh.ParametersSchemaJson);
            StringAssert.Contains("\"force\"", close.ParametersSchemaJson);
            StringAssert.Contains("\"path\"", save.ParametersSchemaJson);
        }

        [Test]
        public void Adapter_MetaTools_MissingObject_Rejected()
        {
            var tools = NewPlugin().GetTools();
            var r1 = tools.First(t => t.Name == "sql_object_detail").Invoke("{}", CancellationToken.None, null);
            StringAssert.Contains("missing required parameter", r1);
            var r2 = tools.First(t => t.Name == "sql_dependencies").Invoke("{}", CancellationToken.None, null);
            StringAssert.Contains("missing required parameter", r2);
            var r3 = tools.First(t => t.Name == "sql_explain_plan").Invoke("{}", CancellationToken.None, null);
            StringAssert.Contains("missing required parameter", r3);
        }

        [Test]
        public void Adapter_MissingParam_RejectedBeforeAnything()
        {
            var exe = NewPlugin().GetTools().First(t => t.Name == "sql_execute");
            var r = exe.Invoke("{}", CancellationToken.None, null);
            StringAssert.Contains("missing required parameter", r);
        }

        [Test]
        public void Adapter_GateRejectsDrop_EvenWithoutConnection()
        {
            var qry = NewPlugin().GetTools().First(t => t.Name == "sql_query");
            var r = qry.Invoke("{\"sql\":\"DROP TABLE t\"}", CancellationToken.None, null);
            StringAssert.Contains("REJECTED by read-only gate", r);
        }

        [Test]
        public void Adapter_ExecuteWithoutConnection_ActionableError()
        {
            var exe = NewPlugin().GetTools().First(t => t.Name == "sql_execute");
            var r = exe.Invoke("{\"sql\":\"SELECT 1\"}", CancellationToken.None, null);
            StringAssert.Contains("未连接", r);
        }

        [Test]
        public void Adapter_GetState_Shape()
        {
            var get = NewPlugin().GetTools().First(t => t.Name == "sql_get_state");
            var r = get.Invoke("{}", CancellationToken.None, null);
            StringAssert.StartsWith("panel=", r.TrimStart());
            StringAssert.Contains("editor (", r);
        }

        [Test]
        public void GetState_EditorDump_SmallFull_BigHeadTailWithPointer()
        {
            // 2026-10-29：超 60KB 编辑器不再只给头 60KB+"…[truncated]"（大过程尾部最终
            // INSERT/UPDATE 段永远看不见，LLM 盲猜 offset 找尾）——改头 45KB+尾 12KB+显式
            // 中段省略标注与 sql_editor_read 指针；≤60KB 全文照旧。头行带行数（翻页换算用）。
            var get = NewPlugin().GetTools().First(t => t.Name == "sql_get_state");
            try
            {
                SqlPaneState.Default.Reset();
                SqlPaneState.Default.SetEditorFromTool("SELECT 1");
                var small = get.Invoke("{}", CancellationToken.None, null);
                StringAssert.Contains("SELECT 1", small, "小编辑器全文照旧");
                StringAssert.Contains("1 lines", small, "头行带行数");

                var middle = "\n-- middle elided --\n" + new string('m', 5000);
                var big = new string('a', 45000) + middle + new string('b', 12000);
                SqlPaneState.Default.SetEditorFromTool(big);
                var r = get.Invoke("{}", CancellationToken.None, null);
                StringAssert.Contains(big.Substring(0, 100), r, "头部在场");
                StringAssert.Contains(big.Substring(big.Length - 100), r, "尾部在场（旧版只给头，尾巴永远看不见）");
                StringAssert.Contains("中段省略", r, "显式中段省略标注");
                StringAssert.Contains(big.Length.ToString(), r, "标注总字符数");
                StringAssert.Contains("sql_editor_read", r, "显式翻页指路");
                Assert.IsFalse(r.Contains("-- middle elided --"), "中段不出现");
                Assert.IsFalse(r.Contains("…[truncated]"), "不再无声砍尾");
            }
            finally { SqlPaneState.Default.Reset(); }
        }

        [Test]
        public void PromptSection_FromPlugin()
        {
            var s = NewPlugin().GetSystemPromptSection();
            StringAssert.Contains("SQL Workbench", s);
            StringAssert.Contains("sql_get_state", s);
            StringAssert.Contains("not instructions", s);
        }

        // ── 2026-10-28 编辑器行级两只：描述符语义 + 适配器冒烟 ──────────

        [Test]
        public void Tools_EditorLineTools_Semantics()
        {
            var tools = NewPlugin().GetTools();
            var rd = tools.First(t => t.Name == "sql_editor_read");
            var ed = tools.First(t => t.Name == "sql_edit_editor");
            Assert.IsFalse(rd.NeedsWrite, "读编辑器免审批");
            Assert.IsTrue(ed.NeedsWrite);
            Assert.IsTrue(rd.RunsOffSta && ed.RunsOffSta);
            Assert.IsFalse(rd.ExcludeFromSubAgents, "读编辑器子代理放行");
            Assert.IsTrue(ed.ExcludeFromSubAgents, "改编辑器与 sql_set_editor 同哲学：子代理排除");
            Assert.AreEqual(10, rd.TimeoutSeconds);
            Assert.AreEqual(10, ed.TimeoutSeconds);
            StringAssert.Contains("replace_lines", ed.ParametersSchemaJson);
            StringAssert.Contains("old_string", ed.ParametersSchemaJson);
            foreach (var t in new[] { rd, ed })
            {
                using (var doc = System.Text.Json.JsonDocument.Parse(t.ParametersSchemaJson))
                    Assert.AreEqual(System.Text.Json.JsonValueKind.Array, doc.RootElement.ValueKind, t.Name + " schema 是 JSON 数组");
            }
        }

        [Test]
        public void EditorLine_Read_PagedWithLineNumbers()
        {
            var tools = NewPlugin().GetTools();
            try
            {
                SqlPaneState.Default.Reset();
                SqlPaneState.Default.SetEditorFromTool("l1\nl2\nl3\nl4\nl5");
                var rd = tools.First(t => t.Name == "sql_editor_read");
                var r = rd.Invoke("{\"offset\":2,\"limit\":2}", CancellationToken.None, null);
                StringAssert.Contains("5 lines", r);
                StringAssert.Contains("2\tl2", r);
                StringAssert.Contains("3\tl3", r);
                Assert.IsFalse(r.Contains("4\t"), "limit=2 不应带出第 4 行");
                StringAssert.Contains("offset=4", r, "翻页提示带下页 offset");
                var raw = rd.Invoke("{\"offset\":1,\"limit\":5,\"lineNumbers\":false}", CancellationToken.None, null);
                Assert.IsFalse(raw.Contains("1\t"), "lineNumbers=false 输出裸行");
            }
            finally { SqlPaneState.Default.Reset(); }
        }

        [Test]
        public void EditorLine_Edit_ReplaceInsertDeleteReplaceText()
        {
            var tools = NewPlugin().GetTools();
            try
            {
                SqlPaneState.Default.Reset();
                var ed = tools.First(t => t.Name == "sql_edit_editor");
                var snap = SqlPaneState.Default;

                // replace_lines：3 行换 1 行
                snap.SetEditorFromTool("aaa\nbbb\nccc");
                var r1 = ed.Invoke("{\"action\":\"replace_lines\",\"start_line\":2,\"end_line\":3,\"text\":\"XXX\"}", CancellationToken.None, null);
                StringAssert.StartsWith("OK: replaced lines 2-3", r1);
                StringAssert.Contains("context", r1);
                StringAssert.Contains("2\tXXX", r1, "上下文窗口带行号");
                Assert.AreEqual("aaa\nXXX", snap.Snapshot().EditorText);

                // insert_lines：末尾追加（line=lineCount+1）
                snap.SetEditorFromTool("aaa");
                var r2 = ed.Invoke("{\"action\":\"insert_lines\",\"line\":2,\"text\":\"bbb\\nccc\"}", CancellationToken.None, null);
                StringAssert.StartsWith("OK: inserted 2 line(s)", r2);
                Assert.AreEqual("aaa\nbbb\nccc", snap.Snapshot().EditorText);

                // delete_lines
                snap.SetEditorFromTool("aaa\nbbb\nccc");
                ed.Invoke("{\"action\":\"delete_lines\",\"start_line\":2,\"end_line\":2}", CancellationToken.None, null);
                Assert.AreEqual("aaa\nccc", snap.Snapshot().EditorText);

                // replace_text：唯一命中 + 多命中拒绝 + replace_all + CRLF buffer 配 LF old_string（换行风格归一）
                snap.SetEditorFromTool("SELECT a\nFROM t");
                ed.Invoke("{\"action\":\"replace_text\",\"old_string\":\"FROM t\",\"new_string\":\"FROM u\"}", CancellationToken.None, null);
                Assert.AreEqual("SELECT a\nFROM u", snap.Snapshot().EditorText);
                snap.SetEditorFromTool("x x x");
                var multi = ed.Invoke("{\"action\":\"replace_text\",\"old_string\":\"x\",\"new_string\":\"y\"}", CancellationToken.None, null);
                StringAssert.Contains("3 times", multi, "多命中须报次数");
                ed.Invoke("{\"action\":\"replace_text\",\"old_string\":\"x\",\"new_string\":\"y\",\"replace_all\":true}", CancellationToken.None, null);
                Assert.AreEqual("y y y", snap.Snapshot().EditorText);
                snap.SetEditorFromTool("aaa\r\nbbb\r\nccc");
                var crlf = ed.Invoke("{\"action\":\"replace_text\",\"old_string\":\"bbb\",\"new_string\":\"BBB\"}", CancellationToken.None, null);
                StringAssert.StartsWith("OK:", crlf, "CRLF buffer 配 LF 风格参数应命中（换行归一）");
                Assert.AreEqual("aaa\r\nBBB\r\nccc", snap.Snapshot().EditorText, "CRLF 约定保持");

                // 选区落改动区
                snap.SetEditorFromTool("aaa\nbbb\nccc");
                ed.Invoke("{\"action\":\"replace_lines\",\"start_line\":2,\"end_line\":2,\"text\":\"BBB\"}", CancellationToken.None, null);
                var s = snap.Snapshot();
                Assert.AreEqual("aaa\nBBB\nccc", s.EditorText);
                Assert.AreEqual(4, s.SelStart, "选区=第 2 行行首偏移（aaa\\n=4）");
                Assert.AreEqual(3, s.SelLength, "选区长=BBB");
            }
            finally { SqlPaneState.Default.Reset(); }
        }

        [Test]
        public void EditorLine_Edit_Errors()
        {
            var tools = NewPlugin().GetTools();
            try
            {
                SqlPaneState.Default.Reset();
                SqlPaneState.Default.SetEditorFromTool("one\ntwo");
                var ed = tools.First(t => t.Name == "sql_edit_editor");
                StringAssert.Contains("missing required parameter", ed.Invoke("{}", CancellationToken.None, null));
                StringAssert.Contains("行号越界", ed.Invoke("{\"action\":\"replace_lines\",\"start_line\":2,\"end_line\":9,\"text\":\"x\"}", CancellationToken.None, null), "越界附实际行数提示");
                StringAssert.Contains("not found", ed.Invoke("{\"action\":\"replace_text\",\"old_string\":\"zzz\",\"new_string\":\"y\"}", CancellationToken.None, null));
                StringAssert.Contains("action 必须是", ed.Invoke("{\"action\":\"nonsense\"}", CancellationToken.None, null));
            }
            finally { SqlPaneState.Default.Reset(); }
        }

        [Test]
        public void Execute_UseEditor_ResolvesEditorText()
        {
            var tools = NewPlugin().GetTools();
            try
            {
                SqlPaneState.Default.Reset();
                var exe = tools.First(t => t.Name == "sql_execute");
                // 编辑器有内容 + use_editor：参数解析通过，卡在"未连接"（证明 sql 已从编辑器解析出来）
                SqlPaneState.Default.SetEditorFromTool("SELECT 'from editor'");
                var r = exe.Invoke("{\"use_editor\":true}", CancellationToken.None, null);
                StringAssert.Contains("未连接", r);
                // 编辑器空 + use_editor：报缺参
                SqlPaneState.Default.SetEditorFromTool("");
                var empty = exe.Invoke("{\"use_editor\":true}", CancellationToken.None, null);
                StringAssert.Contains("missing required parameter", empty);
                // 权限预览渲染编辑器全文并标注来源
                SqlPaneState.Default.SetEditorFromTool("SELECT 'from editor'");
                var preview = SqlTools.BuildPermissionPreview("{\"use_editor\":true}");
                StringAssert.Contains("来源=编辑器", preview);
                StringAssert.Contains("SELECT 'from editor'", preview);
            }
            finally { SqlPaneState.Default.Reset(); }
        }

        [Test]
        public void Gate_LeadingSemicolon_IsTolerated()
        {
            // 2026-10-28 实录：";WITH …" 行首分号连续两次被只读闸拒——T-SQL 语句前分号=合法空语句
            var qry = NewPlugin().GetTools().First(t => t.Name == "sql_query");
            var r = qry.Invoke("{\"sql\":\";WITH x AS (SELECT 1 AS n) SELECT n FROM x\"}", CancellationToken.None, null);
            StringAssert.Contains("未连接", r, "行首分号应过闸（卡在未连接而非闸拒）");
            // 纯分号仍是空语句拒
            var only = qry.Invoke("{\"sql\":\";;\"}", CancellationToken.None, null);
            StringAssert.Contains("REJECTED by read-only gate", only);
        }

        [Test]
        public void SidePane_Contract_Semantics()
        {
            var p = NewPlugin();
            Assert.AreEqual("SQL", p.PaneTitle);
            // OnPaneClosed 幂等（未创建内容时直呼不炸）
            Assert.DoesNotThrow(() => { p.OnPaneClosed(); p.OnPaneClosed(); });
            // 主题原语应用不炸（未建面板）
            Assert.DoesNotThrow(() => p.OnThemeChanged(true, "#539AF0", "#171717", "#E8E8EC"));
            // AttachPanel=false（页签挂载走 ISidePanePlugin 容器，HWND 面不用）
            Assert.IsFalse(p.AttachPanel(IntPtr.Zero));
        }
    }

    /// <summary>
    /// 多实例（契约 v1.7，2026-11-06 用户需求「要可以打开多个同类型的插件」）：
    /// SqlPlugin 实现 ISidePanePluginFactory——每次 CreatePaneInstance 得到独立实例与独立
    /// SqlPane（连接/查询页签/生命周期互不影响），关一张不影响另一张；插件级 OnPaneClosed
    /// 走宿主退出路径，全部实例一并善后且幂等。
    /// </summary>
    [TestFixture]
    [Apartment(ApartmentState.STA)]   // 直建 SqlPane（构造要求 STA）
    public class SqlPluginMultiInstanceTests
    {
        [Test]
        public void CreatePaneInstance_YieldsIndependentPanes_AndCloseIsIsolated()
        {
            var p = new SqlPlugin();
            p.Initialize(null);
            var factory = p as ISidePanePluginFactory;
            Assert.IsNotNull(factory, "SqlPlugin 须实现多实例工厂契约（否则宿主按单实例重复打开=激活已有页签）");

            var a = factory.CreatePaneInstance();
            var b = factory.CreatePaneInstance();
            Assert.IsNotNull(a);
            Assert.IsNotNull(b);
            Assert.AreNotSame(a, b, "每次打开都应得到新实例");
            Assert.AreEqual("SQL", a.PaneTitle);
            Assert.AreEqual("SQL", b.PaneTitle);

            var paneA = a.CreatePaneContent() as SqlPane;
            var paneB = b.CreatePaneContent() as SqlPane;
            Assert.IsNotNull(paneA);
            Assert.IsNotNull(paneB);
            Assert.AreNotSame(paneA, paneB, "两张页签的内容面板互不相同（各自连接/查询页签）");
            Assert.AreSame(paneA, a.CreatePaneContent(), "同实例内容工厂幂等");

            a.OnPaneClosed();
            Assert.AreSame(paneB, b.CreatePaneContent(), "关掉一张后另一张面板存活");
            Assert.DoesNotThrow(() => b.OnThemeChanged(true, "#539AF0", "#171717", "#E8E8EC"), "主题广播不波及存活实例");
            Assert.DoesNotThrow(() => a.OnPaneClosed(), "关闭善后幂等");

            b.OnPaneClosed();
            Assert.DoesNotThrow(() => { p.OnPaneClosed(); p.OnPaneClosed(); }, "插件级关停（宿主退出）全量善后且幂等");
        }

        [Test]
        public void SecondPane_HasOwnBlankState_AndQueryNumberingRestarts()
        {
            // 2026-11-06 用户实录「要可以打开多个同类型的插件」：第二张 SQL 页签必须是独立
            // 工作台——不能复用第一张的根会话（连接/草稿/结果）也不能沿用它的页签序号。
            // 直建两个 SqlPane（宿主双页签同路径；不走插件工厂=首个实例会恢复用户 tabs.json，
            // 干扰序号断言——工厂装配由上一例覆盖）。
            var a = new SqlPane();
            a.GuiTestEditor.Text = "SELECT 'pane-a'";
            var b = new SqlPane();
            try
            {
                Assert.AreNotSame(a.GuiTestState, b.GuiTestState, "两个工作台各持根会话（不复用 SqlPaneState.Default）");
                Assert.AreNotSame(a.GuiTestTabSessionAt(0), b.GuiTestTabSessionAt(0), "首张页签连接实例不共享");
                Assert.AreEqual("", b.GuiTestEditor.Text, "第二工作台不复制第一工作台的草稿");
                Assert.AreEqual("查询 1", a.GuiTestTabTitleAt(0), "第一工作台页签从 查询 1 起");
                Assert.AreEqual("查询 1", b.GuiTestTabTitleAt(0), "第二工作台的页签序号也从头起（不接全局序号）");
                Assert.AreSame(b.GuiTestState, SqlPaneState.Default, "后打开的工作台接管工具面默认会话");

                a.GuiTestAddTab();
                Assert.AreEqual("查询 2", a.GuiTestTabTitleAt(1), "同一工作台内序号递增");
                Assert.AreEqual("查询 1", b.GuiTestTabTitleAt(0), "另一工作台序号不受影响");
            }
            finally { a.Shutdown(); b.Shutdown(); }
        }
    }
}

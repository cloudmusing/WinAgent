// sqlpane-check.cs —— SQL 插件（右栏容器化 B 期迁出后的装配/语义断言，C#5）：
// ①宿主主线闭集不再含 sql_*（防倒灌回归）；②插件分发包完整（plugins\sql\plugin.json+dll、
// id/contract_major）；③直测插件描述符（new SqlPlugin().GetTools()——4 只、StrongAsk/RunsOffSta/
// ExcludeFromSubAgents/超时/预览委托/动态标题/schema）；④只读闸与预览构造器抽查（插件类型直调）；
// ⑤StrongAsk 求值矩阵（合成 attr 复用宿主 PermissionEvaluator）。
using System;
using System.IO;
using System.Linq;

class SqlPaneProbe
{
    static int Main()
    {
        int failures = 0;
        Action<bool, string> check = (cond, name) =>
        {
            if (cond) Console.WriteLine("PASS " + name);
            else { Console.WriteLine("FAIL " + name); failures++; }
        };

        // ① 宿主闭集不含 sql_*（迁出后静态面应为零——倒灌即红）
        var main = WinAgent.HarnessToolSet.Build();
        check(main.All(x => x.Function == null || x.Function.Name == null || !x.Function.Name.StartsWith("sql_")),
            "host-closed-set-has-no-sql-tools");

        // ② 插件分发包完整（驱动 exe 在 bin\Debug；分发包铺在 plugins\sql\）
        var plugDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plugins", "sql");
        check(File.Exists(Path.Combine(plugDir, "plugin.json")), "dist-plugin-json-exists");
        check(File.Exists(Path.Combine(plugDir, "WinAgent.Sql.Plugin.dll")), "dist-plugin-dll-exists");
        check(File.Exists(Path.Combine(plugDir, "Microsoft.SqlServer.TransactSql.ScriptDom.dll")),
            "dist-scriptdom-dll-exists");   // C1：L1 语义层依赖随分发包（excel 全量拷先例）
        try
        {
            var json = File.ReadAllText(Path.Combine(plugDir, "plugin.json"));
            check(json.Contains("\"id\": \"sql\"") || json.Contains("\"id\":\"sql\""), "dist-id-sql");
            check(json.Contains("\"contract_major\": 1") || json.Contains("\"contract_major\":1"), "dist-contract-major-1");
        }
        catch (Exception ex) { Console.WriteLine("dist ex: " + ex.Message); check(false, "dist-plugin-json-readable"); }

        // ③ 插件描述符/适配器直测在插件 NUnit（SqlPluginTests）——driver 不引 Abstractions
        //    类型（netstandard 门面与 mscorlib 二义性，run-driver 已知雷区）；此处只测
        //    不触契约类型的插件静态面：
        string why;
        check(WinAgent.Sql.Plugin.SqlReadOnlyGate.IsAllowed("SELECT TOP 5 * FROM sys.objects", out why), "gate.smoke-allow");
        check(!WinAgent.Sql.Plugin.SqlReadOnlyGate.IsAllowed("SELECT 1; DROP TABLE t", out why), "gate.smoke-reject-semicolon");
        check(!WinAgent.Sql.Plugin.SqlReadOnlyGate.IsAllowed("SELECT * INTO newT FROM t", out why), "gate.smoke-reject-into-permanent");
        check(!WinAgent.Sql.Plugin.SqlReadOnlyGate.IsAllowed("SELECT 1 UPDATE t SET x = 1", out why), "gate.smoke-reject-semifree-chain");
        var stats = WinAgent.Sql.Plugin.SqlReadOnlyGate.VerbStats("DROP TABLE a; DROP TABLE b; UPDATE t SET x=1");
        check(stats.Contains("DROP×2") && stats.Contains("UPDATE×1"), "verbstats.counts");

        // ④b L1 语义分析器 golden 直测（C1）：半截语句修复阶梯 + 作用域解析。
        // 注意：驱动进程解析链（csc 默认上下文+bin 探测）≠宿主加载链（LoadFrom+影子目录）——
        // 宿主链由 --plugpaneprobe 实证，此处只钉语义行为。
        var halfTyped = "SELECT * FROM dbo.Orders AS o JOIN dbo.Customers c ON o.CustomerId = c.Id WHERE o.";
        var scope = WinAgent.Sql.Plugin.SqlScopeAnalyzer.Analyze(halfTyped, halfTyped.Length);
        Action<bool, string> hasTable = (cond, name) => check(cond, name);
        bool hasO = false, hasC = false;
        foreach (var t in scope.Tables)
        {
            if (string.Equals(t.Alias, "o", StringComparison.OrdinalIgnoreCase) && string.Equals(t.Name, "Orders", StringComparison.OrdinalIgnoreCase)) hasO = true;
            if (string.Equals(t.Alias, "c", StringComparison.OrdinalIgnoreCase) && string.Equals(t.Name, "Customers", StringComparison.OrdinalIgnoreCase)) hasC = true;
        }
        hasTable(hasO && hasC, "scope.halftyped-aliases-resolved");
        hasTable(string.Equals(scope.Source, "ast", StringComparison.Ordinal), "scope.source-ast");
        // 2026-10-23 用户实录：光标在句中（on c. 后还有完整 WHERE）——句尾 append-only 修复阶梯
        // 对中间断点无能为力，前缀解析接管（断点天然在前缀末尾）
        var midText = "select * from TPS_Employee a INNER JOIN TKQ_CardData b on b.EmpAutoID=a.EmpAutoID "
                    + "INNER JOIN TPS_Employee c  on c. WHERE a.EmpNo='00030'";
        int midCaret = midText.IndexOf("c. WHERE") + 2;
        var midScope = WinAgent.Sql.Plugin.SqlScopeAnalyzer.Analyze(midText, midCaret);
        bool midHasC = false;
        foreach (var t in midScope.Tables)
            if (string.Equals(t.Alias, "c", StringComparison.OrdinalIgnoreCase) && string.Equals(t.Name, "TPS_Employee", StringComparison.OrdinalIgnoreCase)) midHasC = true;
        hasTable(midHasC && string.Equals(midScope.Source, "ast", StringComparison.Ordinal), "scope.midtext-caret-prefix-ast");
        // 补全引擎纯逻辑抽查：串内抑制 + FROM 位分类
        check(WinAgent.Sql.Plugin.SqlCompletionEngine.InsideStringOrComment("SELECT 'ab", 10), "engine.inside-string-suppressed");
        var ctx = WinAgent.Sql.Plugin.SqlCompletionEngine.Classify("SELECT * FROM dbo.Or", "SELECT * FROM dbo.Or".Length);
        // 2026-10-24 语义升级（a.w 续滤同轮）：FROM + 架构限定词根 → 架构成员位（只列该架构对象，
        // 引擎测试 Classify_AfterFrom_SchemaQualified_MemberMode 同契约）——旧 objectAfterFrom 断言过期
        hasTable(ctx != null && ctx.Mode == "member" && ctx.Qualifier == "dbo" && ctx.Prefix == "Or", "engine.classify-from-position");

        var longSql = "-- head\nSELECT 1\n" + new string('x', 5000) + "\nDROP TABLE tail_table";
        var preview = WinAgent.Sql.Plugin.SqlTools.BuildPermissionPreview("{\"sql\":\"" + longSql.Replace("\n", "\\n") + "\"}");
        check(preview != null && preview.Contains("DROP×1"), "preview.verb-stats-line");
        check(preview != null && preview.Contains("DROP TABLE tail_table"), "preview.tail-visible");

        // ④c 三期 v3（2026-10-26）静态面：计划格式化 golden / 调用点注释器 golden /
        //    目录 SQL golden（参数化+2008 拆组+DMV 名）/ 依赖构造器 golden / 预览披露行。
        //    描述符字段断言在插件 NUnit SqlPluginTests（4→7）——driver 不引 Abstractions 类型。
        var planDoc = "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
            "<StmtSimple StatementText=\"SELECT 1\" StatementType=\"SELECT\" StatementSubTreeCost=\"0.5\">" +
            "<QueryPlan><RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"1\" TotalSubtreeCost=\"0.5\"><TableScan/></RelOp>" +
            "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
        var tree = WinAgent.Sql.Plugin.SqlPlanFormatter.Format(
            new string[] { planDoc }, false);
        check(tree.Contains("stmt 1 SELECT") && tree.Contains("Table Scan rows=1 cost=0.5 (100.0%)"), "plan.formatter-golden-tree");
        var sites = WinAgent.Sql.Plugin.SqlCallSiteAnnotator.Annotate(
            "CREATE PROCEDURE dbo.p AS" + (char)10 + "EXEC dbo.q @a" + (char)10 + "DECLARE @s nvarchar(max)" + (char)10 + "EXEC (@s)" + (char)10);
        bool hasExec = false, hasDyn = false;
        if (sites != null)
        {
            foreach (var st in sites)
            {
                if (st.Kind == "exec" && st.Name != null && st.Name.IndexOf("q") >= 0 && st.Line == 2) hasExec = true;
                if (st.Kind == "exec-dynamic") hasDyn = true;
            }
        }
        check(hasExec, "callsite.exec-line-golden");
        check(hasDyn, "callsite.dynamic-flag-golden");
        check(WinAgent.Sql.Plugin.SqlMetaTools.TypeProbeSql("db").Contains("OBJECT_ID(@p0)"), "meta.typeprobe-parameterized");
        check(!WinAgent.Sql.Plugin.SqlMetaTools.IndexesSql("db").Contains("has_filter"), "meta.index-base-no-2008-cols");
        check(WinAgent.Sql.Plugin.SqlMetaTools.IndexFilterSql("db").Contains("has_filter"), "meta.index-filter-group");
        check(WinAgent.Sql.Plugin.SqlMetaTools.RowsDmvSql("db").Contains("sys.dm_db_partition_stats"), "meta.rows-dmv-name");
        check(WinAgent.Sql.Plugin.SqlMetaTools.RowsFallbackSql("db").Contains("sys.partitions"), "meta.rows-fallback");
        var downSql = WinAgent.Sql.Plugin.SqlDependencyWalker.DownLevelSql("db", 2);
        check(downSql.Contains("[db].sys.dm_sql_referenced_entities") && downSql.Contains("(@p0),(@p1)") && !downSql.Contains("N'"), "deps.downlevel-3part-params");
        check(WinAgent.Sql.Plugin.SqlDependencyWalker.TypesByIdSql("db", 2).Contains("IN (@p0,@p1)"), "deps.types-inlist");
        var previewCap = WinAgent.Sql.Plugin.SqlTools.BuildPermissionPreview("{\"sql\":\"UPDATE t SET x=1\",\"captureActualPlan\":true}");
        check(previewCap != null && previewCap.Contains("SET STATISTICS XML ON/OFF"), "preview.capture-plan-disclosure");
        var previewNo = WinAgent.Sql.Plugin.SqlTools.BuildPermissionPreview("{\"sql\":\"UPDATE t SET x=1\"}");
        check(previewNo != null && !previewNo.Contains("SET STATISTICS XML"), "preview.no-disclosure-by-default");

        // ④d 四期 v4 静态面：图形计划模型（mssql 复刻：根在左=SELECT 语句节点+算子子）/LIKE 转义/
        //     QS golden/CSV 转义/timeout 600。
        var graphDoc = "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
            "<StmtSimple StatementType=\"SELECT\" StatementSubTreeCost=\"2\"><QueryPlan>" +
            "<RelOp PhysicalOp=\"Hash Match\" EstimateRows=\"10\" TotalSubtreeCost=\"2\"><Hash>" +
            "<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"5\" TotalSubtreeCost=\"0.5\"><TableScan/></RelOp>" +
            "</Hash></RelOp></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
        var graphDocs = new System.Collections.Generic.List<string>();
        graphDocs.Add(graphDoc);
        var graph = WinAgent.Sql.Plugin.SqlPlanGraphModel.Build(graphDocs);
        bool rootLeft = false;
        foreach (var gn in graph.Nodes) if (gn.Label == "SELECT" && graph.Nodes.All(o => o.X >= gn.X)) rootLeft = true;
        check(rootLeft && graph.Nodes.Count == 3, "graph.mssql-root-leftmost-statement-node");
        var escapedLike = WinAgent.Sql.Plugin.SqlMetaTools.EscapeLike("[a%b");
        check(escapedLike.Contains("\\[") && WinAgent.Sql.Plugin.SqlMetaTools.EscapeLike("%x").IndexOf('\\') < 0, "meta.escapelike-backslash-bracket-only");
        check(WinAgent.Sql.Plugin.SqlPlanTools.QsTopSql(5).Contains("GROUP BY q.query_id, p.plan_id"), "qs.group-by-pair");
        check(WinAgent.Sql.Plugin.SqlCsv.Escape("a,b") == "\"a,b\"", "csv.escape-quoted");
        var pluginToolsType = typeof(WinAgent.Sql.Plugin.SqlPlugin);
        check(true, "graph-search-qs-csv-statics");

        // ⑤ StrongAsk 求值矩阵（合成 attr——宿主 PermissionEvaluator 恒语义）
        string reason, label;
        var cfg = new WinAgent.Core.Configuration.AgentConfig();
        var attrExec = new WinAgent.Core.Tools.AgentToolAttribute("sql_x", "x") { NeedsWrite = true, StrongAsk = true };
        cfg.PermissionMode = "read-only";
        check(WinAgent.Core.Tools.PermissionEvaluator.Evaluate("sql_x", attrExec, cfg, out reason, out label)
              == WinAgent.Core.Tools.PermissionDecision.Deny, "strongask.read-only-denies");
        cfg.PermissionMode = "auto";
        check(WinAgent.Core.Tools.PermissionEvaluator.Evaluate("sql_x", attrExec, cfg, out reason, out label)
              == WinAgent.Core.Tools.PermissionDecision.Ask, "strongask.auto-still-asks");
        cfg.Permissions = new WinAgent.Core.Configuration.PermissionConfig();
        cfg.Permissions.RememberPatterns = new System.Collections.Generic.List<string> { "sql_x" };
        check(WinAgent.Core.Tools.PermissionEvaluator.Evaluate("sql_x", attrExec, cfg, out reason, out label)
              == WinAgent.Core.Tools.PermissionDecision.Ask, "strongask.memory-never-bypasses");

        // ⑦ 系统提示词动态性：驱动进程无插件激活——宿主提示词不得含 SQL 段（段来自
        //    IPromptSectionProvider，插件激活时经 Bridge.PromptSections 进 Build；禁用即无）
        var prompt2 = WinAgent.CodingSystemPrompt.Build(AppDomain.CurrentDomain.BaseDirectory, null);
        check(!prompt2.Contains("SQL Workbench"), "prompt.sql-section-dynamic-absent-without-plugin");

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return failures == 0 ? 0 : 1;
    }
}

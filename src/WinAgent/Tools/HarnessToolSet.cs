using System;
using System.Collections.Generic;
using System.Linq;
using WinAgent.Core.Agent;
using WinAgent.Core.Llm;
using WinAgent.Core.Tools;

namespace WinAgent
{
    /// <summary>
    /// 闭集工具装配：harness 自有 fs_*/run_command + Core 的通用工具（skills/web/session）+ 委派。
    /// 刻意不含 tool_search（闭集无需检索展开）。
    /// 红线（2026-10-02 修复）：Core fork 与自有工具编在同一 exe 里，绝不能用
    /// BuildTools(assembly) 直扫整程序集——那会把程序集里其余全部工具泄给模型
    /// （会话 113 实测：模型因此拿到了本应排除的工具面）。一律按声明类型命名空间圈定。
    /// </summary>
    public static class HarnessToolSet
    {
        private const string OwnNamespace = "WinAgent";
        private const string CoreToolsNamespace = "WinAgent.Core.Tools";

        /// <summary>从 Core 保留的通用（非领域）工具，点名白名单。</summary>
        private static readonly HashSet<string> CoreGeneralKeep = new HashSet<string>(StringComparer.Ordinal)
        {
            "read_skill_text",     // 技能正文按需读（渐进披露）
            "web_search", "web_fetch",
            "search_sessions", "read_session",   // 历史会话检索/回读（按项目目录隔离）
        };

        /// <summary>主线闭集：自有全部 + Core 通用白名单 + 委派入口 + MCP 动态工具（P3，
        /// McpRegistry 静态注册表就绪后追加——启动后台初始化、自下一轮可见）。
        /// 2026-11-06 系统维护插件化：内置组（os-maintenance）停用时剔除其工具面（os_* 15 只），
        /// keepToolNames 例外——**会话历史已引用的工具保留定义**（ghost：Anthropic 校验 assistant
        /// 历史 tool_use 名必须在 tools 清单内，撤走即 400；执行侧由 AgentLoop 停用门拦下并引导）。</summary>
        public static List<ToolDefinition> Build(ISet<string> keepToolNames = null)
        {
            var asm = typeof(CodeTools).Assembly;
            var mine = ToolSchemaGenerator.BuildTools(OwnNamespace, asm);

            // ── 内置能力组门控（os-maintenance 停用 → os_* 出工具表；ghost 例外保留）──
            if (!WinAgent.Core.Plugins.BuiltinPluginCatalog.IsEnabled(
                    WinAgent.Core.Plugins.BuiltinPluginCatalog.OsMaintenance))
            {
                var blocked = WinAgent.Core.Plugins.BuiltinPluginCatalog.OsMaintenance.ToolNames;
                mine = mine.Where(t =>
                {
                    var n = t.Function?.Name ?? "";
                    return !blocked.Contains(n) || (keepToolNames != null && keepToolNames.Contains(n));
                }).ToList();
                // run_command 描述里的 os_* 建议句随门剔除（句源 CodeTools.OsToolsHintSentence，
                // 替换不到不报错——描述措辞演进时宁可残留一句也不炸工具表）
                foreach (var t in mine)
                {
                    if (string.Equals(t.Function?.Name, "run_command", StringComparison.Ordinal)
                        && t.Function.Description != null)
                        t.Function.Description = t.Function.Description.Replace(CodeTools.OsToolsHintSentence, "");
                }
            }

            var core = ToolSchemaGenerator.BuildTools(CoreToolsNamespace, asm)
                .Where(t => CoreGeneralKeep.Contains(t.Function?.Name ?? ""));
            var depute = ToolSchemaGenerator.BuildTools(CoreToolsNamespace, asm)
                .Where(t => string.Equals(t.Function?.Name, SubAgentTools.DeputeToolName, StringComparison.Ordinal));
            var result = mine.Concat(core).Concat(depute).ToList();
            try
            {
                var mcp = WinAgent.Services.Mcp.McpRegistry.DynamicToolDefinitions;
                if (mcp != null && mcp.Count > 0) result.AddRange(mcp);
            }
            catch { /* MCP 未初始化/失败：主线闭集不受影响 */ }
            try
            {
                // 文档插件工具（契约 v1.1/v1.2，Excel 等领域工具）：派发在 ToolDispatcher._dynamic，
                // LLM 可见面经 Bridge.ToolDefinitions——三路审核 B2：不并入则"可执行不可见"
                var doc = WinAgent.Core.Plugins.DocumentPluginBridge.ToolDefinitions;
                if (doc != null && doc.Count > 0) result.AddRange(doc);
            }
            catch { /* 文档插件未激活：主线闭集不受影响 */ }
            return result;
        }

        /// <summary>
        /// 子智能体闭集（SubAgentRunner.SubToolSetFactory 注入）：主线闭集减委派自身
        /// （深度守卫=1）。能力不阉割（2026-09-14 A/B 定稿：阉割使同任务轮次 7 vs 4、耗时 3 倍）；
        /// 写/危险操作的边界由主线权限卡透传承载。
        /// 排除项（2026-10-02 P2/P3 + 2026-10-03 P4 + OS 维护 P2，评审 A/B + SQL 工作台 P1）：
        /// todo_write / memory_write（进程内共享静态状态被子代理覆写会污染主线用户可见面）；
        /// sql_set_editor（SQL 工作台 P1 同哲学：子代理改用户正看的编辑器=主线用户可见面污染，
        /// 要改语句应回报主线由主线执行；sql_execute 保留——写生产库过卡透传与主线同权）；
        /// mcp__ 前缀（AlwaysAsk 卡在子代理语境体验差且权限面无谓扩大，trust 侧 auto-edit 档下子代理可
        /// 无卡直调）；bg_run / bg_kill（shell 注册表同款共享污染；子代理确需长任务应由主线代起）；
        /// **系统域写四只**（os_service_set/os_task/os_reg_write/os_restore_point——计划任务创建=
        /// 持久化任意命令执行等原语不进子代理；只读的 os_reboot_pending 保留）。
        /// 保留：bg_read（只读）、build_probe（委托审计构建失败是正当场景，写边界由权限卡透传）。
        /// </summary>
        public static List<ToolDefinition> BuildSubToolSet()
        {
            var excluded = new HashSet<string>(StringComparer.Ordinal)
            {
                "todo_write", "memory_write", "bg_run", "bg_kill",
                "os_service_set", "os_task", "os_reg_write", "os_restore_point",
                "term_send",   // v4 §4.4：往用户终端打字=用户可见面污染+任意命令执行原语（os_task 同哲学）
            };
            // v1.3：插件工具的描述符级排除（DocumentPluginBridge 并入；宿主静态名单之外的动态面）
            try
            {
                foreach (var n in WinAgent.Core.Plugins.DocumentPluginBridge.SubAgentExcludedTools)
                    excluded.Add(n);
            }
            catch { /* 桥未初始化：静态名单照旧 */ }
            return Build()
                .Where(t => !SubAgentTools.IsDeputeTool(t.Function?.Name)
                         && !excluded.Contains(t.Function?.Name ?? "")
                         && !(t.Function?.Name ?? "").StartsWith("mcp__", StringComparison.Ordinal))
                .ToList();
        }
    }
}

using System;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;

namespace WinAgent.Core.Tools
{
    /// <summary>
    /// 子智能体入口工具。RunsOffSta：在 agent worker 线程执行（不经 _uiMarshal 派发到
    /// UI 线程——内部跑多轮 LLM 流式循环）。独立超时 600s（attribute 覆盖全局默认 30s），
    /// 实际按 maxRounds 缩放（见 SubAgentRunner.ScaleDeputeTimeout）。
    /// 结果走 PrivacyPipeline.ApplyToToolResult 的还原分支。
    /// </summary>
    public static class SubAgentTools
    {
        /// <summary>委派工具名（2026-10-02 自 excel_depute_exploration 改名，脱离 Excel 语汇）。</summary>
        public const string DeputeToolName = "depute_exploration";

        /// <summary>改名前的旧工具名：仅用于历史会话回放时的卡片识别/显示名解析，不进新工具集。</summary>
        public const string LegacyDeputeToolName = "excel_depute_exploration";

        /// <summary>是否为委派类工具卡（新旧名都认：历史会话里的旧卡同样按 depute 卡渲染）。</summary>
        public static bool IsDeputeTool(string toolName)
        {
            return string.Equals(toolName, DeputeToolName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolName, LegacyDeputeToolName, StringComparison.OrdinalIgnoreCase);
        }

        [AgentTool(DeputeToolName,
            "Delegate a BULKY read-only exploration to an isolated sub-agent (own context window; the main chat receives ONLY its final report — raw tool output never enters it). " +
            "Worth it for genuinely bulky targets: surveying an unfamiliar area of the codebase, cross-file searches, multi-document comparisons — especially in conversations that will CONTINUE (raw output would otherwise ride along in every later request). " +
            "NOT worth it for 1-2 simple reads or a single-file lookup answerable with ≤6 direct calls — the sub runs 5-10 serial rounds taking minutes while direct calls finish faster and cheaper. " +
            "The sub-agent has your FULL toolset (except delegation) and inherits your model; keep its brief read-only by default — write/destructive calls surface a permission card for the user. " +
            "You may batch several depute_exploration calls in one message when the explorations are independent — they run in PARALLEL (up to 3 at once; more queue behind the running batch), so total wait is roughly the slowest one, not the sum. " +
            "Write a self-contained task brief (goal + scope + what to report); the report cites file:line references so you can act without re-reading raw data. " +
            "Keep the brief FOCUSED (3-6 deliverables) — exhaustive enumeration demands multiply rounds and wait time; ask for grouped summaries instead. " +
            "effort: 'low' (default) fits surveys/enumeration/structure analysis; 'medium' only for cross-module reasoning or root-cause; 'high' rarely needed.",
            NeedsWrite = false, RunsOffSta = true, TimeoutSeconds = 600)]
        public static string DeputeExploration(
            [AgentParam(Description = "Self-contained task brief: goal, scope (dirs/files/patterns), what to report", Required = true)] string task,
            [AgentParam(Description = "Sub-agent reasoning effort: low (default) / medium / high")] string effort = "low",
            [AgentParam(Description = "Max tool-call rounds (default 12, clamp 1-40); rounds are hard-capped and the timeout scales with this — prefer ≤16 unless surveying a huge target")] int maxRounds = 12,
            [AgentParam(Description = "Report char limit (default 8000). Pass 12000-24000 when you deliberately want a long-form deliverable (full review reports, multi-target inventories)")] int reportCharLimit = 8000)
        {
            var svc = ToolExecutionContext.SubAgentServicesProvider;
            if (svc == null)
                return "ERROR: 子智能体服务未注入（独立运行/测试环境），无法委派。请直接使用你自己的工具完成。";

            var normalizedEffort = (effort ?? "low").Trim().ToLowerInvariant();
            int rounds = Math.Max(1, Math.Min(40, maxRounds <= 0 ? 12 : maxRounds));
            int limit = Math.Max(500, Math.Min(24000, reportCharLimit <= 0 ? 8000 : reportCharLimit));

            try
            {
                return SubAgentRunner.Run(svc, task, normalizedEffort, rounds, limit,
                    ToolExecutionContext.CancellationToken, ToolExecutionContext.ProgressReporter);
            }
            catch (ArgumentException aex)
            {
                // 克隆工厂的档位强校验：把合法值域回喂给模型自纠（含 max 被拒——max 仅主线可用）
                return "ERROR: " + aex.Message;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[SubAgent] depute FAILED: {ex.Message}");
                return "ERROR: 子智能体执行失败：" + ex.Message;
            }
        }
    }
}

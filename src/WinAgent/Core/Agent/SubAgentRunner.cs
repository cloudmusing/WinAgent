using System;
using System.Collections.Generic;
using System.Threading;
using WinAgent.Core.Configuration;
using WinAgent.Core.Llm;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent.Core.Agent
{
    /// <summary>
    /// 子智能体编排器。SubAgentTools.DeputeExploration（RunsOffSta，worker 线程）调用本类：
    /// 克隆主线 config（覆盖 effort 档位）→ 构造子 AgentLoop（固定提示/宿主闭集/白名单强制/
    /// B 形态收口）→ 内联跑完整探索循环 → 捕获最终 assistant 消息作为报告返回主线。
    ///
    /// 串行约定（并发化方案见 docs/plans/2026-10-02-subagent-implementation.md）：
    /// 主线 worker 阻塞等待、子 run 内联执行、共享 PrivacyPipeline 无并发写；
    /// 两条实现红线：克隆工厂 + 档位哨兵；深度守卫（子不可再委派）内建。
    /// </summary>
    public static class SubAgentRunner
    {
        /// <summary>委派深度守卫（审核 H2）：AsyncLocal 计数，≥1 即拒——子智能体不得再委派孙智能体。</summary>
        private static readonly AsyncLocal<int> Depth = new AsyncLocal<int>();

        /// <summary>档位哨兵全局门（方案 C2）：并行子 run 的 Capture/核对/还原互斥——
        /// 快照逐字段+字典 Clear+重灌非原子，并行下会读到半还原状态。</summary>
        private static readonly object SentinelGate = new object();

        /// <summary>
        /// 执行一次委派。返回报告纯文本（主线 ApplyToToolResult 的还原分支处理三视图与别名增量）；
        /// 失败/取消返回 "[ERROR] ..." 文本（IsToolFailureResult 会标记 isError）。
        /// </summary>
        public static string Run(
            ToolExecutionContext.SubAgentServices svc,
            string task,
            string effort,
            int maxRounds,
            int reportCharLimit,
            CancellationToken ct,
            Action<string> progress)
        {
            if (Depth.Value >= 1)
                return "[ERROR] 子智能体内不可再委派（嵌套深度=1）。请直接使用你自己的只读工具完成任务。";

            // 档位哨兵（三层防线·守卫层）：委派前快照主线 config 三集合与当前档位，返回前核对。
            // 时序安全：主线 worker 阻塞在 ExecuteToolAsync 等待期间不发包，污染只可能发生在
            // 子 run 内——返回前核对一次覆盖全部暴露窗口；内存还原后任何后续存盘写回干净值。
            ConfigSentinel sentinel;
            lock (SentinelGate) { sentinel = ConfigSentinel.Capture(svc.ModelConfig); }

            // 方案三（2026-09-14）：事件通道优先（SubAgentEvent → 主线 depute 卡嵌套实时时间线）；
            // EventSink 为 null（测试/独立运行）时退回一期的单行 progress 播报，行为不变。
            bool hasSink = svc.EventSink != null;
            int round = 0;
            var startedAt = System.Diagnostics.Stopwatch.StartNew();
            var subMetrics = new RunMetrics();
            string finalReport = null;
            string lastToolName = null;
            var lastToolWatch = System.Diagnostics.Stopwatch.StartNew();

            void Emit(SubAgentEvent e)
            {
                // 红线3：渲染通道异常绝不影响子 run 与报告正确性。
                try { svc.EventSink?.Invoke(e); }
                catch (Exception ex) { AppLogger.Warn($"[SubAgent] event sink error: {ex.Message}"); }
            }

            // 全能力改版：子智能体的权限确认透传主线权限卡（用户在直播行旁看着，弹卡可即时批准），
            // 风险说明加"（子智能体）"前缀区分来源；未注入（测试/独立运行）回落 Deny。
            System.Threading.Tasks.Task<PermissionPromptVerdict> SubAsk(
                string id, string name, string args, string reason, string action)
                => svc.OnRequestPermission != null
                    ? svc.OnRequestPermission(id, name, args, "（子智能体）" + reason, action)
                    : System.Threading.Tasks.Task.FromResult(PermissionPromptVerdict.Of(PermissionPromptResult.Deny));

            try
            {
                Depth.Value = Depth.Value + 1;

                var subConfig = svc.ModelConfig.CloneForSubAgent(effort);
                AppLogger.Info($"[SubAgent] start effort={effort} model={subConfig.ModelId} rounds={maxRounds} reportLimit={reportCharLimit}");

                var subLoop = new AgentLoop(
                    subConfig, svc.AgentConfig, svc.UiMarshal,
                    // 方案三：子文本/思考流不再丢弃——经子 StreamingBatcher 50ms 攒批 + uiMarshal
                    // 投递后逐段外送（sink 侧再包一层 marshal 幂等无害）。
                    onText: t => { if (hasSink) Emit(new SubAgentEvent { Kind = SubAgentEventKind.TextDelta, Round = round, Text = t }); },
                    sessionScopeKey: svc.SessionScopeKey,
                    // 子 run 同样传真实工作目录（SessionScopeKey 在主线即项目路径），
                    // 供 CommandCode 等按目录派生出站字段的客户端使用；null 回退中性占位。
                    sessionWorkDir: svc.SessionScopeKey,
                    // 独立计量（缺口13 轻量落地）：子 run 用量单独聚合，Finished 摘要外显 token 数
                    // （子用量此前对用户完全不可见，"委派更贵"的体感正源于此）；与主线 metrics
                    // 互不干扰（审核 M5：共享实例会互踩工具轮计时）。
                    metrics: subMetrics,
                    onReasoning: t => { if (hasSink) Emit(new SubAgentEvent { Kind = SubAgentEventKind.ReasoningDelta, Round = round, Text = t }); },
                    onResponseStart: () =>
                    {
                        round++;
                        if (hasSink) Emit(new SubAgentEvent { Kind = SubAgentEventKind.RoundStart, Round = round });
                        else progress?.Invoke($"子智能体：第 {round} 轮…");
                    },
                    onToolStart: (callId, toolName, args) =>
                    {
                        lastToolName = toolName;
                        lastToolWatch.Restart();
                        if (hasSink) Emit(new SubAgentEvent { Kind = SubAgentEventKind.ToolStart, Round = round, ToolName = toolName, ArgsDigest = DigestArgs(args, 300) });
                        else progress?.Invoke($"子智能体：第 {round} 轮 · {toolName}");
                    },
                    onToolResult: (subCallId, r, err) =>
                    {
                        // 拒绝执行路径（白名单/权限拒）无配对 ToolStart：ToolName 取最近一次，耗时不可信置 0。
                        // r 是 UI 视图（SYN_N 已还原）——子工具卡正文直接可读（用户反馈：只显示时间不行）。
                        if (hasSink) Emit(new SubAgentEvent
                        {
                            Kind = SubAgentEventKind.ToolDone,
                            Round = round,
                            ToolName = lastToolName,
                            IsError = err,
                            ElapsedMs = lastToolWatch.IsRunning ? lastToolWatch.ElapsedMilliseconds : 0,
                            ResultDigest = DigestResult(r, 600),
                        });
                    },
                    onToolProgress: progress,
                    onError: e => AppLogger.Warn($"[SubAgent] error event: {e}"),
                    privacy: svc.Privacy,
                    // 全能力改版（2026-09-14 用户定稿）：Ask 经主线权限卡弹给用户（同主线信任模型），
                    // 取代一期"一律 Deny"；服务未注入（测试/独立运行）回落 Deny。
                    onRequestPermission: SubAsk,
                    ct: ct,
                    systemPromptOverride: SubAgentPrompt.Build(reportCharLimit, maxRounds, svc.AgentConfig?.PrivacyLevel),
                    isPrimaryLoop: false,
                    enforceToolWhitelist: true,
                    forceFinalReport: true,
                    toolSetOverride: BuildSubAgentToolSet(),
                    finalReportCharLimit: reportCharLimit,
                    maxIterationsOverride: maxRounds,
                    onMessage: msg =>
                    {
                        // 提取缝（审核 M2）：最终 assistant 消息 = 无工具调用且有正文的轮。
                        // Content 保留 SYN_N（云端视图）——主线还原分支负责 UI 视图与别名落库。
                        if (msg.Role == "assistant" && (msg.ToolCalls == null || msg.ToolCalls.Count == 0)
                            && !string.IsNullOrEmpty(msg.Content))
                            finalReport = msg.Content;
                    });

                subLoop.Run(task, ct);

                if (ct.IsCancellationRequested && string.IsNullOrEmpty(finalReport))
                    return "[ERROR] 子智能体被取消，未产出报告。";

                if (string.IsNullOrEmpty(finalReport))
                    return "[ERROR] 子智能体未产出最终报告（轮次耗尽或输出为空）。请缩小任务范围后重试，或在主对话中直接探索。";

                if (finalReport.Length > reportCharLimit)
                    finalReport = finalReport.Substring(0, reportCharLimit)
                        + $"\n\n[报告超长已截断（上限 {reportCharLimit} 字符）；如需其余发现请缩小任务范围重新委派，或提高 reportCharLimit 后重发]";

                AppLogger.Info($"[SubAgent] done reportLen={finalReport.Length} rounds={round} elapsed={startedAt.ElapsedMilliseconds}ms");
                return finalReport;
            }
            finally
            {
                Depth.Value = Depth.Value - 1;

                // 方案三：Finished 统一收口（成功/失败/取消都发）——渲染层据此定格摘要行。
                // 摘要只报时长不报轮次（用户定稿 2026-09-14：无需说明第几轮），
                // 并携带子 run 用量（可观测：子 token 此前完全隐形）。
                var elapsed = startedAt.Elapsed;
                var ms = subMetrics.Snapshot();
                string usageNote = $"子{ms.TotalInputTokens / 1000}K入(命中{(
                    ms.TotalInputTokens > 0 ? ms.TotalCacheHitTokens * 100 / ms.TotalInputTokens : 0)}%)·{ms.TotalCompletionTokens / 1000}K出";
                AppLogger.Info($"[SubAgent] usage: in={ms.TotalInputTokens} cacheHit={ms.TotalCacheHitTokens} ({(
                    ms.TotalInputTokens > 0 ? ms.TotalCacheHitTokens * 100 / ms.TotalInputTokens : 0)}%) out={ms.TotalCompletionTokens} requests={ms.RequestCount}");
                Emit(new SubAgentEvent
                {
                    Kind = SubAgentEventKind.Finished,
                    Round = round,
                    IsError = string.IsNullOrEmpty(finalReport),
                    Summary = (string.IsNullOrEmpty(finalReport) ? "✗ " : "✓ ")
                             + (elapsed.Minutes > 0 ? elapsed.Minutes + "m" : "") + elapsed.Seconds + "s"
                             + " · " + usageNote,
                });

                lock (SentinelGate)
                {
                    if (!sentinel.Matches(svc.ModelConfig))
                    {
                        AppLogger.Error("[SubAgent] 主线 config 在子 run 期间被改动（克隆深拷贝被绕过？），哨兵已还原");
                        sentinel.Restore(svc.ModelConfig);
                    }
                }
            }
        }

        /// <summary>参数 JSON 摘要（子智能体工具卡显示用）：截断到 max 字符。</summary>
        internal static string DigestArgs(string args, int max = 60)
        {
            if (string.IsNullOrWhiteSpace(args)) return "";
            var s = args.Trim();
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        /// <summary>结果摘要（子智能体工具卡正文用，UI 视图）：首 max 字符 + 总长标注，码点安全。</summary>
        internal static string DigestResult(string result, int max = 600)
        {
            if (string.IsNullOrEmpty(result)) return "";
            var s = result.Trim();
            if (s.Length <= max) return s;
            int cut = max;
            if (char.IsHighSurrogate(s[cut - 1])) cut--;
            return s.Substring(0, cut) + $"\n…（结果共 {s.Length:N0} 字符，此处截断显示）";
        }

        /// <summary>
        /// depute 超时按任务书轮数缩放（2026-09-14）：maxRounds 已被 maxIterationsOverride 硬顶，
        /// 超时须覆盖最坏轮数——30 轮 medium 审计实测 600s 只跑到第 7 轮就被掐（319K 输入白烧）。
        /// 公式 120 + 轮数×60s（每轮观察值 40-85s 取保守 60），floor/ceiling 钳在 [600, 2400]。
        /// </summary>
        internal static int ScaleDeputeTimeout(int maxRounds, int floorSeconds)
        {
            if (maxRounds <= 0) maxRounds = 12;
            var scaled = 120 + maxRounds * 60;
            return Math.Max(floorSeconds, Math.Min(2400, scaled));
        }

        /// <summary>
        /// 子智能体工具集工厂：宿主注入（闭集宿主给闭集；主线全量宿主给全量减委派）。
        /// 未注入（独立运行/测试）时回落到全量扫描减委派自身（深度=1）。
        /// 写/危险操作的权限边界由主线权限卡承载（SubAgentServices.OnRequestPermission 透传，
        /// 与主线同级信任模型），执行层白名单（enforceToolWhitelist）兜底幻觉工具名。
        /// </summary>
        public static Func<List<ToolDefinition>> SubToolSetFactory;

        /// <summary>构造子智能体工具集：工厂优先；回落 = 本程序集全量工具减委派自身。</summary>
        public static List<ToolDefinition> BuildSubAgentToolSet()
        {
            var injected = SubToolSetFactory?.Invoke();
            if (injected != null)
            {
                AppLogger.Info($"[SubAgent] toolset from host factory: {injected.Count} tools");
                return injected;
            }

            var result = new List<ToolDefinition>();
            foreach (var t in ToolSchemaGenerator.BuildTools())
            {
                var name = t.Function?.Name;
                if (string.IsNullOrEmpty(name)) continue;
                if (SubAgentTools.IsDeputeTool(name)) continue;        // 深度守卫配套：子不可再委派
                if (name == "tool_search") continue;                    // 全量可见时检索空集
                result.Add(t);
            }
            AppLogger.Info($"[SubAgent] fallback toolset: {result.Count} tools");
            return result;
        }

        /// <summary>
        /// 主线 config 快照（档位哨兵）：深比较三集合内容 + 当前 ModelId 档位 + MaxTokens。
        /// 不变量被打破时原地还原（集合 Clear+重灌，值回写）。
        /// </summary>
        private sealed class ConfigSentinel
        {
            private string _modelId;
            private string _effort;
            private int _maxTokens;
            private List<string> _modelIds;
            private Dictionary<string, int> _contextWindows;
            private Dictionary<string, string> _effortLevels;

            public static ConfigSentinel Capture(ModelConfig c)
            {
                var s = new ConfigSentinel
                {
                    _modelId = c.ModelId,
                    _maxTokens = c.MaxTokens,
                    _modelIds = new List<string>(c.ModelIds ?? new List<string>()),
                    _contextWindows = new Dictionary<string, int>(c.ContextWindows ?? new Dictionary<string, int>()),
                    _effortLevels = new Dictionary<string, string>(c.EffortLevels ?? new Dictionary<string, string>()),
                };
                s._effort = s._effortLevels.TryGetValue(c.ModelId ?? "", out var e) ? e : null;
                return s;
            }

            public bool Matches(ModelConfig c)
            {
                if (c == null) return false;
                if (c.MaxTokens != _maxTokens) return false;
                if (!string.Equals(c.ModelId, _modelId, StringComparison.Ordinal)) return false;
                var cur = c.EffortLevels != null && c.EffortLevels.TryGetValue(c.ModelId ?? "", out var e) ? e : null;
                if (!string.Equals(cur, _effort, StringComparison.Ordinal)) return false;
                if (!DictEqual(c.ContextWindows, _contextWindows)) return false;
                if (!DictEqual(c.EffortLevels, _effortLevels)) return false;
                if ((c.ModelIds?.Count ?? 0) != _modelIds.Count) return false;
                for (int i = 0; i < _modelIds.Count; i++)
                    if (!string.Equals(c.ModelIds[i], _modelIds[i], StringComparison.Ordinal)) return false;
                return true;
            }

            /// <summary>原地还原（哨兵触发时）：集合 Clear+重灌引用值拷贝，标量回写。</summary>
            public void Restore(ModelConfig c)
            {
                c.MaxTokens = _maxTokens;
                if (c.EffortLevels != null)
                {
                    c.EffortLevels.Clear();
                    foreach (var kv in _effortLevels) c.EffortLevels[kv.Key] = kv.Value;
                }
                if (c.ContextWindows != null)
                {
                    c.ContextWindows.Clear();
                    foreach (var kv in _contextWindows) c.ContextWindows[kv.Key] = kv.Value;
                }
                if (c.ModelIds != null)
                {
                    c.ModelIds.Clear();
                    foreach (var v in _modelIds) c.ModelIds.Add(v);
                }
            }

            private static bool DictEqual(Dictionary<string, int> a, Dictionary<string, int> b)
            {
                if (a == b) return true;
                if (a == null || b == null || a.Count != b.Count) return false;
                foreach (var kv in a)
                    if (!b.TryGetValue(kv.Key, out var v) || v != kv.Value) return false;
                return true;
            }

            private static bool DictEqual(Dictionary<string, string> a, Dictionary<string, string> b)
            {
                if (a == b) return true;
                if (a == null || b == null || a.Count != b.Count) return false;
                foreach (var kv in a)
                    if (!b.TryGetValue(kv.Key, out var v) || !string.Equals(v, kv.Value, StringComparison.Ordinal)) return false;
                return true;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using WinAgent.Core.Configuration;
using WinAgent.Core.Llm;
using WinAgent.Core.Llm.PiAi;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Agent
{
    public class AgentLoop
    {
        // LLM 客户端：按 ModelConfig.Protocol 分发到 OpenAiCompatibleChatClient 或 AnthropicMessagesClient。
        // 阶段 2.4：AgentLoop 从直连 OpenAiClient 切换到走 IChatClient 抽象，支持多协议。
        private readonly MEAI.IChatClient _chatClient;
        private readonly AgentSession _session;
        private readonly PrivacyPipeline _privacy;
        private readonly ModelConfig _modelConfig;
        // 截断自动降档（2026-09-15）：思考占满烧尽输出预算时降一档重试一次。
        // _effectiveModelConfig 是请求构建用的档位视图（初始= _modelConfig；降档后为克隆），
        // 只影响本次 Run 的请求参数，不回写用户配置。
        private ModelConfig _effectiveModelConfig;
        private bool _effortDowngraded;
        private readonly AgentConfig _agentConfig;
        private readonly Action<Action> _uiMarshal; // Marshal action to STA thread
        private readonly List<ToolDefinition> _tools;
        private readonly Action<string> _onText;
        private readonly Action<string> _onReasoning;
        private readonly Action<string, string, string> _onToolStart;
        private readonly Action<string, string, bool> _onToolResult;
        private readonly Action<string> _onToolProgress;
        private readonly Action<string> _onError;
        private readonly Action _onComplete;
        private readonly Action<ChatMessage> _onMessage;
        private readonly Action _onRetry;
        /// <summary>一次 LLM 流式请求开始通知。工具循环中的每次请求都会触发一次。</summary>
        private readonly Action _onResponseStart;
        // 流式定稿校正：流式 token 是逐字投递的，末尾批次可能因异步竞态未在定稿前完整累积，
        // 导致 UI 截断。在 tool 卡片追加前、以及纯文本回复结束时，用权威 message.Content
        // 覆盖 UI 缓冲，确保显示完整。(两种场景都需要，缺一即出现截断 bug)
        private readonly Action<string> _onFinalContent;
        /// <summary>
        /// 权限确认回调（异步）：当工具需用户确认(Ask)时调用，返回用户选择。
        /// 参数：(toolCallId, toolName, argsJson, riskReason) → PermissionPromptVerdict
        /// （DenyWithFeedback 时带用户留言，回喂模型）。
        /// 由 ChatPane 实现：渲染内嵌权限卡片 → 用户点按钮 → 完成返回的 Task。
        /// 为 null 时（未注入）Ask 决策降级为 Allow（不卡死，兼容测试/Core 独立运行）。
        /// </summary>
        private readonly Func<string, string, string, string, string, System.Threading.Tasks.Task<PermissionPromptVerdict>> _onRequestPermission;

        // 流式 token 合并器：text/reasoning 攒批(50ms)再投递 UI，降低 UI 线程负载、避免界面无响应。
        private readonly StreamingBatcher _batcher;
        /// <summary>会话范围键（本宿主 = 激活项目目录）：权限隔离 + search/read_session 的会话归属键。</summary>
        private readonly string _sessionScopeKey;
        /// <summary>轮次真实工作目录（2026-10-05 多会话并发 A 阶段）：注入 ToolExecutionContext.SessionWorkingRoot，
        /// 在跑轮的 fs 工具路径解析/写围栏钉死自己的根，不随 SetActiveProject 漂移；也传 CommandCode 派生出站字段。</summary>
        private readonly string _sessionWorkDir;
        /// <summary>轮次会话 id：注入 ToolExecutionContext.SessionConversationId，CheckpointStore/TodoTools 按此路由。
        /// null=测试/无会话上下文（headless smoke 等不传时按无 ambient 处理）。</summary>
        private readonly long? _sessionConversationId;
        /// <summary>LLM 侧会话 id（2026-12-14）：OpenCode 端点要求稳定会话 id 注入 x-opencode-session，
        /// 缺头即 400 MissingSessionID（PiAiCs 只在调用方给 SessionId 时才注入）。有会话 id 时按对话
        /// 固定（路由/prompt cache 亲和）；无会话上下文（测试/headless）时按实例生成，至少保证不缺头。</summary>
        private readonly string _llmSessionId;
        // 重复工具调用检测（per-run 状态，随 AgentLoop 实例生命周期）：
        // 2026-08-23 死循环事故（deepseek-v4-flash 复读相同调用 38 轮）表明仅靠 MaxToolIterations 兜底太迟。
        private readonly ToolLoopDetector _loopDetector = new ToolLoopDetector();
        // 运行指标聚合（TTFT/token速度/工具次数/思考轮数）：由 ChatPane 创建注入，纯埋点零行为变更。
        private readonly RunMetrics _metrics;
        private CancellationToken _ct;
        // 当前用户轮次锚点（Run 入口的 AddUserMessage 返回实例）：
        // ReasoningHistoryPolicy 以引用相等判定「锚点前剥思考链/锚点后保留」，
        // 代替「最后一条 user 消息」边界（nudge 注入与 compaction 逐出都会把后者推歪）。
        private ChatMessage _turnAnchor;

        /// <summary>
        /// 语言跟随指令，追加到每轮 user 消息最末端（仅主线注入；2026-09-27）。
        /// flash 级模型对埋在 system 提示第 25 行的语言指令遵循弱——全中文上下文（提示词
        /// 本体/工具返回/历史回复，21K+ token）的惯性会压过单行指令（实测 GLM-5.3-Flash
        /// 英文提问仍中文回答）。消息末端是生成点前注意力最强的位置；英文表述跨模型遵循最稳。
        /// </summary>
        private const string ReplyLanguageDirective =
            "<reply-language>Reply in the same language as the user's message above.</reply-language>";

        // ── 子智能体模式状态（2026-09-14 一期；默认值=主线行为，主 loop 构造不变）──
        /// <summary>子模式固定系统提示（非 null 时跳过构造期/每轮的 COM prompt 重建——子提示跨轮 byte-stable）。</summary>
        private readonly string _systemPromptOverride;
        /// <summary>false=子模式：不触碰 run 级共享静态（ToolSearchTools.BeginRun/EndRun、SessionAnonymizerProvider
        /// 的置位与清空都跳过）——子 run 内联执行时清空会踩掉主线状态（审核 M4）。</summary>
        private readonly bool _isPrimaryLoop;
        /// <summary>true=子模式：执行层校验工具名 ∈ 本实例 _tools。request.Tools 只是请求层约束，
        /// ToolDispatcher 反射注册表全量放行——安全边界必须落在执行层（审核 H2）。</summary>
        private readonly bool _enforceToolWhitelist;
        /// <summary>true=子模式：轮次到顶不直接 break，先禁工具+注入收口指令再跑一轮逼出最终报告（B 形态，审核 M2）。</summary>
        private readonly bool _forceFinalReport;
        private readonly int _finalReportCharLimit;
        private bool _toolsSuppressed;
        private bool _finalReportForced;
        private readonly Action<SubAgentEvent> _onSubAgentEvent;
        // 当前正在执行的工具调用 id：子智能体事件经 EventSink 包装层盖章 CallId，UI 才能把
        // 事件路由到正确的 depute 卡。AsyncLocal——并行委派各任务在 RunToolCall 内自设，
        // 随 ExecutionContext 隔离，互不串卡（2026-10-02 并行化）。
        private readonly AsyncLocal<string> _currentToolCallId = new AsyncLocal<string>();
        // 会话轨迹事件录制（2026-09-24 dsh 复刻）：主线生命周期事件（system/context/compacted）
        // 经此流出 → ChatPane 落 trajectory_events 表。null（测试）时跳过；子模式静默（子 run 的
        // 过程由 SubAgentEvent 通道单独以 subtool 事件落库）。
        private readonly Action<WinAgent.Core.Services.TrajectoryEventRecord> _onTrajectoryEvent;
        private readonly int _maxIterationsOverride;

        public AgentLoop(
            ModelConfig modelConfig,
            AgentConfig agentConfig,
            Action<Action> uiMarshal,
            Action<string> onText,
            string sessionScopeKey = null,
            Action<string> onReasoning = null,
            Action<string, string, string> onToolStart = null,
            Action<string, string, bool> onToolResult = null,
            Action<string> onToolProgress = null,
            Action<string> onError = null,
            Action onComplete = null,
            List<ChatMessage> preloadMessages = null,
            Action<ChatMessage> onMessage = null,
            Action onRetry = null,
            Action<string> onFinalContent = null,
            Action onResponseStart = null,
            PrivacyPipeline privacy = null,
            Func<string, string, string, string, string, System.Threading.Tasks.Task<PermissionPromptVerdict>> onRequestPermission = null,
            RunMetrics metrics = null,
            CancellationToken ct = default,
            // ── 子智能体模式参数（全部默认主线行为；详见 docs/plans/2026-09-14-subagent-distill-research.md §7）──
            string systemPromptOverride = null,
            bool isPrimaryLoop = true,
            bool enforceToolWhitelist = false,
            bool forceFinalReport = false,
            List<ToolDefinition> toolSetOverride = null,
            int finalReportCharLimit = 4000,
            // 子模式轮次硬顶（2026-09-14）：委派的 maxRounds 经此接进 RunLoop——此前只是提示词软预算。
            int maxIterationsOverride = 0,
            // 方案三（2026-09-14）：主线注入的子智能体事件接收器（转发给 SubAgentServices.EventSink，
            // SubAgentTools 入口工具→SubAgentRunner 消费；仅主线传，子模式不传）。
            Action<SubAgentEvent> onSubAgentEvent = null,
            // 会话轨迹事件录制（2026-09-24 dsh 复刻）：主线生命周期事件（system/context/compacted）
            // 经此流出 → ChatPane 落 trajectory_events 表。null（测试）时跳过；子模式静默。
            Action<WinAgent.Core.Services.TrajectoryEventRecord> onTrajectoryEvent = null,
            // 会话真实工作目录（2026-10-05）：注入 ambient 会话上下文供工具层按轮路由，
            // 并传 ChatClientFactory → CommandCode 派生 generate 信封 workingDir 与 x-project-slug。
            string sessionWorkDir = null,
            // 轮次会话 id（2026-10-05 多会话并发 A 阶段）：CheckpointStore/TodoTools 等按会话键控服务的路由键。
            long? sessionConversationId = null)
        {
            _modelConfig = modelConfig;
            _agentConfig = agentConfig;
            _uiMarshal = uiMarshal;
            _onText = onText;
            _onReasoning = onReasoning;
            _onToolStart = onToolStart;
            _onToolResult = onToolResult;
            _onToolProgress = onToolProgress;
            _onError = onError;
            _onComplete = onComplete;
            _onMessage = onMessage;
            _onRetry = onRetry;
            _onFinalContent = onFinalContent;
            _onResponseStart = onResponseStart;
            _onRequestPermission = onRequestPermission;
            _metrics = metrics;
            _systemPromptOverride = systemPromptOverride;
            _isPrimaryLoop = isPrimaryLoop;
            _enforceToolWhitelist = enforceToolWhitelist;
            _forceFinalReport = forceFinalReport;
            _finalReportCharLimit = finalReportCharLimit;
            _onSubAgentEvent = onSubAgentEvent;
            _maxIterationsOverride = maxIterationsOverride;
            _onTrajectoryEvent = onTrajectoryEvent;
            _sessionWorkDir = sessionWorkDir;
            _sessionConversationId = sessionConversationId;
            _llmSessionId = sessionConversationId.HasValue
                ? "winagent-conv-" + sessionConversationId.Value
                : "winagent-" + Guid.NewGuid().ToString("N");
            // 按 Protocol 创建对应的 IChatClient 实现（openai-compatible 或 anthropic）
            // 断流治理批次 B:注入 AgentConfig 的流健壮性设置(看门狗阈值/双重试预算)。
            _chatClient = ChatClientFactory.Create(modelConfig, agentConfig, sessionWorkDir);
            // 引擎探针（2026-09-13 排查用）：config.Engine=pi 的会话实测走出 legacy 客户端
            // （[LLM] POST 为老客户端专属日志），加载链路哪一环丢失 Engine 待定案——
            // 每会话落实际客户端类型，异常一眼可见。
            AppLogger.Info($"[AgentLoop] engine={modelConfig.Engine ?? "<null>"} client={_chatClient.GetType().Name}");

            // 用合并器包装 text/reasoning：token 攒批(50ms)再投递 UI，降低每 token 一次 BeginInvoke
            // 带来的 UI 线程负载(负载过高 → 界面无响应)。
            // tool/完成/停止等结构事件前会先 Flush() 保证残留 token 不丢。
            _batcher = new StreamingBatcher(
                _uiMarshal,
                onText,
                onReasoning,
                agentConfig?.ChatStreamBatchIntervalMs ?? 50);

            // 预算预留(输出侧)用「模型输出能力上限」,而非 contextWindow/2(2026-09-14 失忆事故复盘):
            // cw/2 把对话预算无谓砍半——32K 窗口 budget 仅 15.4K,系统提示词占 ~12.5K 后,
            // 一轮宏取证快照(estimated 18953)即触发紧急截断。取值链 = models.dev 目录每模型
            // limit.output > config.MaxTokens(默认 4096),下限 2048 防 0/极小值;配置异常大导致
            // 预算为负时,由 AgentSession 内 _contextWindow/4 钳制托底(P1-4 的 ollama 8K 场景不受影响)。
            // 同构参照:Codex 有效窗口 = context_window − max_output_tokens(400K−128K=272K)。
            int contextWindow = modelConfig.GetContextWindow(modelConfig.ModelId);
            int outputReserve = Math.Max(modelConfig.GetMaxOutputTokens(modelConfig.ModelId), 2048);
            AppLogger.Info($"[ContextBudget] model={modelConfig.ModelId} window={contextWindow} reserve={outputReserve} modelsDevCatalog={ModelsDevCatalog.IsAvailable}");
            _session = new AgentSession(
                contextWindow,
                outputReserve,
                agentConfig.PreserveRecentMessages);

            // 隐私管道：正向脱敏 + 反向还原 + 别名映射状态。
            // 优先用注入的 per-conversation 实例（ChatPane 持有，跨轮次累积 + 重载重建）；
            // 未注入时（如测试）回退到内部新建。
            _privacy = privacy ?? new PrivacyPipeline(agentConfig, contextWindow);

            // Build system prompt：主线宿主一律传 systemPromptOverride（完整自建提示词）；
            // 未传（测试/独立运行）时退回最小通用提示——本 Core 不再内置 Excel 版模板。
            _session.SetSystemPrompt(systemPromptOverride ?? BuildFallbackSystemPrompt());

            // Preload conversation history for resumption
            if (preloadMessages != null && preloadMessages.Count > 0)
                _session.LoadHistory(preloadMessages);

            // Build tool definitions（B3 分层暴露：all=全量[tool_search 除外]；core+search=核心集+tool_search）
            // 联网搜索开启时 web_search 提升入常驻（免 tool_search 一跳）；关闭则留在延迟层返回开启指引。
            // 子模式 toolSetOverride：闭集工具（只读白名单），不经暴露模式装配。
            _tools = toolSetOverride ?? ToolSchemaGenerator.BuildTools();
            AppLogger.Info($"AgentLoop initialized with {_tools.Count} tools (mode={_agentConfig?.ToolExposureMode ?? "all"}, primary={isPrimaryLoop}, promptOverride={systemPromptOverride != null}), model={modelConfig.ModelId}");
        }

        public void Run(string userInput, CancellationToken ct, string skillContext = null, List<ImagePart> images = null)
        {
            _ct = ct;
            _effectiveModelConfig = _modelConfig; // 每次 Run 重置降档状态（只重试一次的边界在 Run 级）
            _effortDowngraded = false;

            // 主线 run 级注入（子模式跳过：子 run 内联执行时清空会踩掉主线状态，审核 M4）。
            if (_isPrimaryLoop)
            {
                // P0-A:注入会话 anonymizer 提供者,让工具层复用会话单例,
                // 避免每次 new 导致 SYN_N 跨 JS 调用碰撞。子 run 不重设也不清空（AsyncLocal
                // 内联流里主线 Run 设的值对子可见且指向同一共享管道，语义不变——审核 M4b）。
                ToolExecutionContext.SessionAnonymizerProvider = _privacy.GetSessionAnonymizerForTools;

                // 会话轨迹 P4：SessionTools（search/read_session）经此取共享隐私管道（read_session
                // 的 alias 平移并入）与会话归属簿全名（= ConversationStore.filename 口径，跨簿隔离键）。
                // 子 run 不设不清——AsyncLocal 流转继承主线注入，子智能体可查历史且簿归属正确。
                ToolExecutionContext.SessionPrivacy = _privacy;
                ToolExecutionContext.SessionScopeKey = _sessionScopeKey;
                // 多会话并发 A 阶段（2026-10-05）：按轮钉死工作根与会话 id——工具层的
                // 路径解析/写围栏（CodeTools.EffectiveRoot）与按会话键控的静态服务
                // （CheckpointStore/TodoTools）经此路由，切项目/切会话不再影响在跑轮。
                ToolExecutionContext.SessionWorkingRoot = _sessionWorkDir;
                ToolExecutionContext.SessionConversationId = _sessionConversationId;

                // 子智能体委派上下文（2026-09-14 一期；2026-10-02 改名）：depute_exploration 入口工具经此
                // 取主线 config/proxy/uiMarshal/共享管道。子模式不设（子工具集不含委派工具）。
                ToolExecutionContext.SubAgentServicesProvider = new ToolExecutionContext.SubAgentServices
                {
                    ModelConfig = _modelConfig,
                    AgentConfig = _agentConfig,
                    UiMarshal = _uiMarshal,
                    Privacy = _privacy,
                    SessionScopeKey = _sessionScopeKey,
                    EventSink = _onSubAgentEvent == null ? null : (Action<SubAgentEvent>)(e =>
                    {
                        if (string.IsNullOrEmpty(e.CallId)) e.CallId = _currentToolCallId.Value;
                        _onSubAgentEvent(e);
                    }),
                    // 全能力改版（2026-09-14）：子智能体的 Ask 经主线权限卡弹给用户（同主线信任模型）
                    OnRequestPermission = _onRequestPermission,
                };
            }

            try
            {
                var fullInput = userInput;
                // 只进内存会话不落库，每轮只在最新 user 消息出现一次，不累积；
                // 子智能体不面对用户，不注入。
                if (_isPrimaryLoop)
                    fullInput += "\n\n" + ReplyLanguageDirective;

                if (!string.IsNullOrEmpty(skillContext))
                {
                    RecordTrajectoryEvent("context", "技能上下文注入",
                        TrajectoryOneLine(skillContext, 200), skillContext);
                    _turnAnchor = _session.AddUserMessage("[Skill Context]\n" + skillContext + "\n[/Skill Context]\n\n" + fullInput);
                }
                else
                {
                    _turnAnchor = _session.AddUserMessage(fullInput);
                }

                // 图片附件（2026-10-05 多模态）：挂在当轮 user 消息上，随请求发给视觉模型。
                if (images != null && images.Count > 0)
                    _turnAnchor.Images = new List<ImagePart>(images);

                RunLoop();
            }
            catch (OperationCanceledException)
            {
                // 正文回调统一通过 batcher 的 UI marshal，避免取消路径在 worker
                // 线程直接触碰 UI；也保证停止标记排在残留 token 之后。
                _batcher.AppendText("\n[Stopped]");
                _batcher.Flush();
            }
            catch (Exception ex)
            {
                AppLogger.Error(ex, "AgentLoop error");
                _batcher.Flush();
                _onError?.Invoke(ex.Message);
            }
            finally
            {
                // 完成(或异常)前必须把所有残留 token 投递完毕，否则结尾内容会丢。
                _batcher.Flush();
                _batcher.Dispose();
                _onComplete?.Invoke();
                if (_isPrimaryLoop)
                {
                    // P0-A:清理 provider(AsyncLocal 在 Task 作用域外不应残留)。
                    ToolExecutionContext.SessionAnonymizerProvider = null;
                    ToolExecutionContext.SubAgentServicesProvider = null;
                    // 会话轨迹 P4：同步清理注入（与上面两个 provider 同款纪律）。
                    ToolExecutionContext.SessionPrivacy = null;
                    ToolExecutionContext.SessionScopeKey = null;
                    ToolExecutionContext.SessionWorkingRoot = null;
                    ToolExecutionContext.SessionConversationId = null;
                }
                // 子模式不清共享静态：finally 置 null 会把主线 Run 设的 provider 抹掉，
                // 主线后续 ScriptTools 退回 per-call new → SYN_1 跨调用碰撞（P0-9 回归，审核 M4b）。
            }
        }

        private void RunLoop()
        {
            int iteration = 0;
            // 从配置读取，范围保护（防止手改 config.json 越界；UI 已限制 1-200）
            // maxIterationsOverride（2026-09-14）：子模式把委派的 maxRounds 接成硬顶——
            // 此前它只是子提示词里的软预算，实际轮数由全局 MaxToolIterations(50) 决定，
            // 30轮medium审计实测600s超时被掐时它已跑7轮且毫无停意。
            int maxIterations = _maxIterationsOverride > 0
                ? Math.Max(1, Math.Min(200, _maxIterationsOverride))
                : Math.Max(1, Math.Min(200, _agentConfig.MaxToolIterations));

            while (true)
            {
                _ct.ThrowIfCancellationRequested();
                iteration++;

                if (iteration > maxIterations)
                {
                    // B 形态强制收口（子模式，审核 M2）：轮次到顶时会话末条是 tool 结果，
                    // 直接 break 则"最终 assistant 消息"不存在、提交物为空——先禁工具 +
                    // 注入收口指令，回退轮次计数后多跑一轮逼出报告（提取缝依赖末条 assistant 消息）。
                    if (_forceFinalReport && !_finalReportForced)
                    {
                        _finalReportForced = true;
                        _toolsSuppressed = true;
                        iteration = maxIterations - 1;   // 让下一轮恰好通过上限检查（仅此一次豁免）
                        _session.AddUserMessage(
                            "[OUTPUT LIMIT] 已达到工具调用轮次上限。立即停止调用工具，基于已有发现按报告契约输出最终报告（≤"
                            + _finalReportCharLimit + " 字符：结论/证据（带坐标）/不确定项/建议动作）。");
                        AppLogger.Info("[AgentLoop] max iterations reached; forcing final report round (sub-agent mode)");
                        continue;
                    }
                    _batcher.AppendText("\n\n[达到最大工具调用轮次限制（" + maxIterations + " 轮），自动停止。任务可能尚未完成，请继续发送消息让 AI 继续。]");
                    _batcher.Flush();
                    break;
                }

                // Auto-compact when approaching context limit
                if (_session.AutoCompactIfOverBudget(out var compactSummary, out var compactRemoved))
                {
                    // 轨迹事件：压缩只改内存会话、DB 原样保留——不落此事件则轨迹视图永远看不到
                    // "模型曾丢失哪些历史"（dsh compacted 记录的对应物）。
                    RecordTrajectoryEvent("compacted", "上下文已压缩",
                        "移除 " + compactRemoved + " 条历史消息并生成摘要", compactSummary);
                }

                // Build request
                var request = new ChatRequest
                {
                    Messages = _session.GetMessagesForLlm(),
                    Stream = true
                };

                if (_tools.Count > 0 && !_toolsSuppressed && ProviderAdapter.SupportsToolCalling(_modelConfig.ModelId))
                    request.Tools = _tools;

                // 通过 IChatClient 流式请求（阶段 2.4：从直连 OpenAiClient 切换到协议抽象）
                // 思考链策略：锚点前的历史 assistant 剥 ReasoningContent（请求体积/预算收益 +
                // DeepSeek V3.2 官方本就要求跨轮删除）；锚点后（当前工具循环）保留（V3.2 回传
                // 要求 + 前缀缓存稳定）。纯函数浅拷贝，不污染 session。Anthropic 路径线上
                // 本就不回传 thinking（AnthropicMessagesClient 丢弃），此处剥/留对其为 no-op。
                var meaiMessages = MeaiMapper.ToMeaiMessages(
                    ReasoningHistoryPolicy.Apply(request.Messages, _turnAnchor, _agentConfig?.ReasoningHistoryMode));
                var meaiOptions = MeaiMapper.ToMeaiOptions(request, _effectiveModelConfig, request.Tools, _llmSessionId);
                _onResponseStart?.Invoke();
                _metrics?.OnRequestStart();

                // 同步枚举 IAsyncEnumerable（与 ExecuteToolAsync 的 sync-over-async 同模式）
                var asyncEnum = _chatClient.GetStreamingResponseAsync(meaiMessages, meaiOptions, _ct);
                var updates = new List<MEAI.ChatResponseUpdate>();
                var enumerator = asyncEnum.GetAsyncEnumerator(_ct);
                try
                {
                    while (true)
                    {
                        bool hasNext;
                        try { hasNext = enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult(); }
                        catch (OperationCanceledException) { throw; }
                        if (!hasNext) break;

                        var update = enumerator.Current;
                        if (!MeaiMapper.IsControlUpdate(update))
                            updates.Add(update);

                        foreach (var evt in MeaiMapper.FromMeaiUpdate(update))
                        {
                            switch (evt.Type)
                            {
                                case StreamEventType.TextDelta:
                                    // TTFT 在 worker 侧事件循环测（不经 StreamingBatcher——攒批+BeginInvoke 会污染读数）；
                                    // OnTextChunk 内含首 token 判定（轮内幂等）+ 思考阶段收口。
                                    _metrics?.OnTextChunk();
                                    _batcher.AppendText(evt.Text);
                                    break;
                                case StreamEventType.ReasoningDelta:
                                    // 思考 delta：首 token 判定（思考型模型终点是首个思考 token）+ 思考阶段开启。
                                    _metrics?.OnReasoningChunk();
                                    _batcher.AppendReasoning(evt.ReasoningDelta);
                                    break;
                                case StreamEventType.Retry:
                                    // 丢弃失败 attempt 的聚合内容；否则最终权威内容会把
                                    // 半截回复与重试回复重新拼接到 UI 和会话历史中。
                                    updates.Clear();
                                    _batcher.Flush();
                                    _onRetry?.Invoke();
                                    _metrics?.OnRetry();
                                    break;
                                case StreamEventType.Error:
                                    _onError?.Invoke(evt.Error);
                                    break;
                            }
                        }
                    }
                }
                finally { enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

                // 流枚举结束（每轮恰好一次；生成窗口终点）。枚举抛异常路径不触发，UI 停表兜底。
                _metrics?.OnStreamEnd();

                // 从累积的 updates 重建 ChatResponse（复用 MEAI 的聚合 + MeaiMapper 映射）
                var meaiResponse = MEAI.ChatResponseExtensions.ToChatResponse(updates);
                var response = MeaiMapper.FromMeaiResponse(meaiResponse);

                // Track cumulative input tokens for auto-compaction
                if (response.Usage != null)
                {
                    _session.CalibrateFromUsage(response.Usage.PromptTokens);
                    _session.RecordInputTokens(response.Usage.PromptTokens);
                }

                var message = response.Choices[0].Message;
                message.ToolCalls = SanitizeToolCalls(message.ToolCalls);
                // B 形态收口轮（tools 已从请求剥离）：个别模型仍可能违规发 tool call——
                // 丢弃工具调用、保留文本作为最终报告，循环经下方纯文本路径正常收尾。
                if (_toolsSuppressed && message.ToolCalls != null && message.ToolCalls.Count > 0)
                    message.ToolCalls = null;

                // 本轮收尾入账（usage 可为 null——部分 provider 不发，RunMetrics 内部容忍并降级估算）。
                _metrics?.OnRoundComplete(!string.IsNullOrEmpty(message.ReasoningContent), response.Usage);

                // 隐私模式下 assistant 文本可能含 SYN_N（模型从工具结果里看到的别名直接写进回复）。
                // Content 保持含 LABEL（给云端 LLM），ContentForUi 还原为真实值（给本地 UI + DB content 列）。
                // thinking 同理：模型在思考里引用 SYN_N（如"SYN_1 金额最高"），不还原则 UI/导出/重载
                // 的思考块全是裸 SYN_N（2026-08-15 反脱敏遗漏修复）。
                if (!string.IsNullOrEmpty(message.Content))
                    message.ContentForUi = _privacy.RestoreText(message.Content);
                if (!string.IsNullOrEmpty(message.ReasoningContent))
                    message.ReasoningForUi = _privacy.RestoreText(message.ReasoningContent);

                // 输出被 max_tokens 截断时，tool call 的 arguments 可能不完整（空或半截 JSON）。
                // 此时不能执行这些 tool call（会报 Missing required parameter），
                // 而是丢弃它们，向 session 注入提示让模型缩短输出后重试。
                var finishReason = response.Choices[0].FinishReason;
                if (finishReason == "length" && message.ToolCalls != null && message.ToolCalls.Count > 0)
                {
                    AppLogger.Warn($"Output truncated (finish_reason=length), discarding {message.ToolCalls.Count} incomplete tool call(s)");
                    _batcher.AppendText("\n[输出达到 max_tokens 上限被截断，未完成的工具调用已丢弃。请缩短代码长度后重试，或拆分为多步执行。]");
                    _batcher.Flush();
                    _session.AddAssistantMessage(message.Content ?? "", null, message.ReasoningContent);
                    continue; // 跳过 tool call 执行，让模型在下一轮重新尝试（输出更短）
                }

                // length 截断且无工具调用：思考型模型高档位时思考与回答共享 max_tokens 预算，
                // 思考打满后正文零输出（实测智谱 anthropic 层 stop_reason=max_tokens、content
                // 只有 thinking 块）——此前走纯文本路径静默完成，按钮回发送但无任何正文与提示，
                // 用户以为会话卡死（2026-09-13 生产实测）。
                if (finishReason == "length")
                {
                    AppLogger.Warn($"Output truncated (finish_reason=length) with no tool calls, contentLen={(message.Content ?? "").Length}, reasoningLen={(message.ReasoningContent ?? "").Length}");
                    // 思考占满截断（reasoning 非空、零正文零工具调用）：自动降一档重试一次
                    // （2026-09-15 用户实测 65K 能力被 32K 假顶+思考复读烧尽；LiteLLM 同款降级
                    // 思路）。截断轮不入历史直接重发；仅一次，再截断则落到提示收尾。
                    var lower = NextLowerEffort(_effectiveModelConfig.EffortLevel);
                    if ((message.ReasoningContent ?? "").Length > 0
                        && string.IsNullOrEmpty(message.Content)
                        && !_effortDowngraded && lower != null)
                    {
                        _effortDowngraded = true;
                        var oldEffort = _effectiveModelConfig.EffortLevel;
                        _effectiveModelConfig = _effectiveModelConfig.CloneForSubAgent(lower);
                        AppLogger.Info($"[TruncationRetry] 思考占满截断，自动降档 {oldEffort}→{lower} 重试");
                        _batcher.AppendText($"\n[思考预算耗尽，已自动降档 {oldEffort}→{lower} 重试]");
                        _batcher.Flush();
                        continue;
                    }
                    var effectiveBudget = PiAiMapper.ResolveDynamicMaxTokens(_effectiveModelConfig);
                    _batcher.AppendText(
                        (string.IsNullOrEmpty(message.Content) ? "" : message.Content + "\n")
                        + $"\n[输出达到输出预算上限被截断（本次有效预算 {effectiveBudget} token，档位 {_effectiveModelConfig.EffortLevel}）——思考与回答共享该预算，思考耗尽后正文未能输出。"
                        + (_effortDowngraded ? "自动降档重试后仍截断。" : "")
                        + $"建议在模型管理中降低该模型的思考档位，或把 MaxTokens 配置为大于 {effectiveBudget} 的值。]");
                    _batcher.Flush();
                    // 不 continue：照常流入下方 AddAssistantMessage/纯文本完成路径（内容入历史，
                    // 会话正常收尾），仅补上截断提示，避免静默。
                }

                // ── 重复工具调用检测 ──
                // 连续多轮「调用+结果」完全相同：先注入临时提示给模型自救机会（Nudge），仍复读则放弃本轮直接终止（Stop）。
                // 出错轮次不计入（失败后重试同一调用合法）；结果变化不计入（轮询单元格等场景）。
                string nudgeToInject = null;
                if (message.ToolCalls != null && message.ToolCalls.Count > 0)
                {
                    var loopAction = _loopDetector.OnCallsReceived(message.ToolCalls);
                    if (loopAction == LoopAction.Stop)
                    {
                        AppLogger.Warn("Tool loop detected: identical tool calls repeating after nudge, aborting round");
                        _batcher.AppendText("\n\n[检测到连续重复的相同工具调用，已自动停止。任务可能尚未完成，请补充说明后重试。]");
                        _batcher.Flush();
                        break;
                    }
                    if (loopAction == LoopAction.Nudge)
                        nudgeToInject = ToolLoopDetector.NudgeMessage;
                }

                _session.AddAssistantMessage(message.Content, message.ToolCalls, message.ReasoningContent);
                _onMessage?.Invoke(message);

                // No tool calls → 纯文本回复，流式到此结束。
                // 必须像工具路径一样用权威 message.Content 校正 UI：末尾批次的流式 token 经
                // StreamingBatcher 异步 BeginInvoke 投递，可能与 onComplete→FinalizeLastMessage
                // 产生竞态——Finalize 在末尾 token 累积进 MarkdownBuffer 前就 Rebuild，
                // 导致 UI 显示截断(而 message.Content 始终完整)。
                if (message.ToolCalls == null || message.ToolCalls.Count == 0)
                {
                    _batcher.Flush();
                    if (!string.IsNullOrEmpty(message.Content))
                        _onFinalContent?.Invoke(message.ContentForUi ?? message.Content);
                    break;
                }

                // Execute tool calls
                // 工具调用是结构边界：先把残留的流式 token 刷掉，避免与 tool 卡片混在一起。
                _batcher.Flush();
                // 用完整的 message.Content 校正当前 Text 块：流式 token 是逐字投递的，
                // 若模型在同一响应中交替输出 content 与 tool_calls delta（部分模型/代理的行为），
                // 实时投递的正文可能不完整 → tool 卡片会从一句话中间切入。
                // 此处用权威的 message.Content 覆盖，确保卡片前的正文完整。
                if (!string.IsNullOrEmpty(message.Content))
                    _onFinalContent?.Invoke(message.ContentForUi ?? message.Content);
                // 本轮工具结果收集（供循环检测：连续相同「调用+结果」才判定复读）
                var roundResults = new List<string>();
                var roundHadError = false;
                // ── 工具执行（2026-10-02 并行化，docs/plans/2026-10-02-subagent-implementation.md §2 C1/C7）──
                // 分组：非委派调用保持原样串行（权限卡时序/共享状态零变化）；委派调用（长任务）
                // 收集后按 ≤3 一批 Task.WhenAll 并行执行（护栏：防打满线程池与 API 配额）。
                // 共享态收尾（会话入账/循环检测/落库）在批结束后按原始 tc 顺序由 worker 串行完成
                // （LLM 历史顺序稳定）；UI 卡片/结果事件带 CallId 乱序投递（经 UiMarshal 线程安全）。
                var deputeCalls = new List<ToolCall>();
                foreach (var tc0 in message.ToolCalls)
                    if (SubAgentTools.IsDeputeTool(tc0.Function?.Name)) deputeCalls.Add(tc0);

                foreach (var tc in message.ToolCalls)
                {
                    _ct.ThrowIfCancellationRequested();
                    if (deputeCalls.Count > 0 && SubAgentTools.IsDeputeTool(tc.Function?.Name)) continue;
                    // 工具轮计时起点（含权限确认等待——deepseek-harness 的 tool/call→tool/result 口径）。
                    _metrics?.OnToolRoundStart();
                    FinalizeToolCall(tc, RunToolCall(tc), roundResults, ref roundHadError);
                }

                for (int d = 0; d < deputeCalls.Count; d += MaxParallelDepute)
                {
                    _ct.ThrowIfCancellationRequested();
                    var chunk = deputeCalls.Skip(d).Take(MaxParallelDepute).ToList();
                    var records = new ToolCallRecord[chunk.Count];
                    var tasks = new System.Threading.Tasks.Task[chunk.Count];
                    for (int j = 0; j < chunk.Count; j++)
                    {
                        var tc = chunk[j];
                        var slot = j;
                        // 并行段计时含排队与并行窗口（各调用重叠，见方案 C5）；Start/End 只在
                        // worker 线程调用，避免 RunMetrics 并发互踩。
                        _metrics?.OnToolRoundStart();
                        // AsyncLocal（_currentToolCallId/子代理上下文）在 Task.Run 调度时随
                        // ExecutionContext 捕获——RunToolCall 在任务内自设 id，各任务互不串。
                        tasks[j] = System.Threading.Tasks.Task.Run(() => records[slot] = RunToolCall(tc));
                    }
                    try
                    {
                        System.Threading.Tasks.Task.WhenAll(tasks).GetAwaiter().GetResult();
                    }
                    finally
                    {
                        // 无论成败，已产出的收尾物按 tc 顺序入账（OCE 任务的 record 为 null，跳过）。
                        for (int j = 0; j < chunk.Count; j++)
                            FinalizeToolCall(chunk[j], records[j], roundResults, ref roundHadError);
                    }
                }

                // 本轮结果入账循环检测；Nudge 轮在工具结果之后注入临时提示（仅内存会话，不经
                // _onMessage 落库——下次用户消息重建会话时自然消失），模型下一轮请求会看到它。
                _loopDetector.OnRoundCompleted(roundResults, roundHadError);
                if (nudgeToInject != null)
                {
                    AppLogger.Warn("Tool loop suspected: consecutive identical tool calls and results, nudge injected");
                    // 轨迹事件：复读提醒是模型实际看到的一次临时注入（仅内存，不落 messages）。
                    RecordTrajectoryEvent("context", "复读提醒注入",
                        TrajectoryOneLine(nudgeToInject, 160), nudgeToInject);
                    _session.AddUserMessage(nudgeToInject);
                }
            }
        }

        /// <summary>同轮并行委派上限（方案 C7 护栏）：防模型一次发大量委派打满线程池与 API 配额；超出排队进下一批。</summary>
        private const int MaxParallelDepute = 3;

        /// <summary>单次工具调用的收尾物：RunToolCall（可并行执行）产出，FinalizeToolCall（worker 串行）消费。</summary>
        private sealed class ToolCallRecord
        {
            public long? ToolExecMs;
            public string ResultForLlm;
            public string ResultForUi;
            public string AliasMapJson;
            public bool IsError;
        }

        /// <summary>
        /// 执行单个工具调用：权限关卡 → onToolStart → ExecuteToolAsync → 隐私双通道 → onToolResult。
        /// 并行安全（方案 C1）：共享可变状态只经 PrivacyPipeline（内部有锁）与 UiMarshal 回调；
        /// 会话入账/循环检测/落库全部留给 FinalizeToolCall 在 worker 按原顺序串行完成。
        /// OCE 直接上抛（批内其余任务的收尾物由 finally 兜底入账）。
        /// </summary>
        private ToolCallRecord RunToolCall(ToolCall tc)
        {
            // ── R5 二道网（方案 2026-10-08-search-reliability R5）+ 命名对齐 canonical ──
            // 名字经 DSML/乱码清洗、正名/别名（grep/read/ls/cat/find…）canonical 为注册名
            // 。重绑为浅拷贝——消息对象保持模型发来的原始名（与请求清单同名
            // 一致：Anthropic 校验 assistant 历史 tool_use 名须在 tools 清单内，改写会 400；
            // 乱码名也是模型自己流式输出的，原样回传一致性最高），而权限/执行/隐私管道
            // （下方 ApplyToToolArguments 是 Function.Name 首个消费点）全部使用 canonical
            // 后的单一注册名（"评估的即执行的"不变式）。主清洗落点在 SanitizeToolCalls，
            // 此处幂等兜住不经主循环的路径。──
            var rawName = tc?.Function?.Name;
            bool legacyCall = ToolDispatcher.IsLegacyToolName(rawName); // 软退役检测在 canonical 前(原始名)
            var execName = ToolDispatcher.CanonicalizeToolName(ToolNameSanitizer.Sanitize(rawName) ?? "");
            if (tc != null && !string.Equals(execName, rawName, StringComparison.Ordinal))
            {
                AppLogger.Info($"RunToolCall: exec name '{Truncate(rawName ?? "(null)", 120)}' -> '{execName}'");
                tc = new ToolCall { Id = tc.Id, Type = tc.Type,
                    Function = new FunctionCall { Name = execName, Arguments = tc.Function.Arguments } };
            }

            var rec = new ToolCallRecord();
            // 事件路由键：子智能体事件经 EventSink 包装层读取（AsyncLocal 随任务上下文隔离）。
            _currentToolCallId.Value = tc.Id;

            // ── 入方向：LLM 参数 → 管道还原 → 本地执行（与出方向 ApplyToToolResult 对称）──
            string argsForExec = _privacy.ApplyToToolArguments(tc.Function.Name, tc.Function.Arguments);

            string result;
            bool skippedExecution = false;  // 权限拒绝时不渲染工具卡片
            System.Diagnostics.Stopwatch toolExecSw = null;
            try
            {
                // ── 权限关卡（决策点从 ToolDispatcher 上移至此，支持异步内嵌卡片）──
                // 必须在 _onToolStart 之前：先权限卡片(Ask)→ 用户批准 → 再渲染工具卡片 → 执行。
                var permAttr = ToolDispatcher.GetAttribute(tc.Function.Name);
                // P1-3:模型可能幻觉出未注册的工具名,GetAttribute 返回 null——直接当权限拒绝回喂错误。
                // R4:附可用工具清单——conv 229 实证模型只能盲猜、每错一轮（grep_placeholder×2）。
                // [ERROR] 前缀保留：截断管道对该前缀豁免、rec.IsError 判定依赖它（审核 R-Q3）。
                if (permAttr == null)
                {
                    result = $"[ERROR] 工具 '{tc.Function.Name}' 不存在。可用工具:{string.Join(", ", ToolDispatcher.RegisteredToolNames().Where(n => !ToolDispatcher.IsToolBlockedByPlugin(n)))}。请仅使用系统提供的工具。";
                    skippedExecution = true;
                    goto ToolDoneLabel;
                }
                // ── 内置能力组停用门（2026-11-06 系统维护插件化）：os_* 等仍注册（静态编译在宿主），
                // 但组停用时不进请求工具表——模型凭历史记忆调用在此拦下。位置在权限卡**之前**：
                // 停用态不该弹审批卡/留审批轨迹（系统写四只任何档位都弹卡，先拦才对），
                // read-only 档也不该被权限评估误报"操作被拒绝"。[ERROR] 前缀同存在性关卡
                //（截断豁免/rec.IsError 判定依赖）。
                if (ToolDispatcher.IsToolBlockedByPlugin(tc.Function.Name))
                {
                    result = ToolDispatcher.BuildPluginDisabledError(tc.Function.Name);
                    skippedExecution = true;
                    goto ToolDoneLabel;
                }
                // 旧名软退役（2026-10-09 全量清理后）：注册名即正名；模型发旧名经入口 canonical
                // 照常执行（legacyCall 在 canonical 前检测原始名），结果头部持续提示新名
                //（conv 238 实证硬拒绝对 flash 模型每轮皆废）。清单/源码/记忆侧零旧名。
                string legacyNotice = legacyCall
                    ? $"[deprecated] 工具名 '{rawName}' 已更名为 '{ToolDispatcher.CanonicalizeToolName(rawName)}',本次已代为执行;后续请直接用新名。\n"
                    : null;
                // 子模式执行层白名单（审核 H2）：request.Tools 只是请求层约束——这是"只读子智能体
                // 不可能写"的真正落点。R4:附本子集清单（取自 _tools，与 IsToolInSet 同源）。
                if (_enforceToolWhitelist && !IsToolInSet(tc.Function.Name))
                {
                    result = $"[ERROR] 工具 '{tc.Function.Name}' 不在本子智能体工具集内（只读探索闭集）。本子智能体可用工具:{WhitelistToolNames()}。";
                    skippedExecution = true;
                    goto ToolDoneLabel;
                }
                var sessionPerms = ToolExecutionContext.GetSessionPermissions(_sessionScopeKey);
                var permDecision = PermissionEvaluator.Evaluate(
                    tc.Function.Name, permAttr, _agentConfig, out var permReason, out var permAction,
                    sessionPerms, argsForExec);

                if (permDecision == PermissionDecision.Deny)
                {
                    result = SafeJson.Serialize(new { error = $"操作被拒绝:{permReason}" });
                    skippedExecution = true;
                    goto ToolDoneLabel;
                }

                if (permDecision == PermissionDecision.Ask)
                {
                    RecordTrajectoryEvent("approval", "权限请求",
                        (string.IsNullOrEmpty(permAction) ? tc.Function.Name : permAction) + " — " + tc.Function.Name,
                        null, SafeJson.Serialize(new { callId = tc.Id, tool = tc.Function.Name }));
                    var promptResult = PermissionPromptResult.Allow;
                    string promptFeedback = null;
                    if (_onRequestPermission != null)
                    {
                        try
                        {
                            var permTask = _onRequestPermission(tc.Id, tc.Function.Name, argsForExec, permReason, permAction);
                            var permCompleted = System.Threading.Tasks.Task.WhenAny(
                                permTask,
                                System.Threading.Tasks.Task.Delay(System.Threading.Timeout.Infinite, _ct)
                            ).Result;
                            _ct.ThrowIfCancellationRequested();
                            var verdict = permCompleted == permTask ? permTask.Result
                                : PermissionPromptVerdict.Of(PermissionPromptResult.Deny);
                            promptResult = verdict.Result;
                            promptFeedback = verdict.Feedback;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception permEx)
                        {
                            result = SafeJson.Serialize(new { error = $"权限请求异常:{permEx.Message}" });
                            skippedExecution = true;
                            goto ToolDoneLabel;
                        }
                    }

                    if (promptResult == PermissionPromptResult.Deny || promptResult == PermissionPromptResult.DenyWithFeedback)
                    {
                        RecordTrajectoryEvent("approval", "已拒绝",
                            permAction + " — " + tc.Function.Name,
                            null, SafeJson.Serialize(new { callId = tc.Id, outcome = "rejected", feedback = promptFeedback }));
                        // DenyWithFeedback 且有留言：留言替代静态 permReason 回喂（ZCode「告诉模型接下来应该怎么做」）。
                        result = SafeJson.Serialize(new { error =
                            promptResult == PermissionPromptResult.DenyWithFeedback && !string.IsNullOrWhiteSpace(promptFeedback)
                                ? $"用户拒绝了 '{tc.Function.Name}' 操作。用户指示：{promptFeedback.Trim()}"
                                : $"用户拒绝了 '{tc.Function.Name}' 操作。{permReason}" });
                        skippedExecution = true;
                        goto ToolDoneLabel;
                    }
                    RecordTrajectoryEvent("approval", promptResult == PermissionPromptResult.AllowAndRemember ? "已允许并记住" : "已允许",
                        permAction + " — " + tc.Function.Name,
                        null, SafeJson.Serialize(new { callId = tc.Id, outcome = "allowed", remember = promptResult == PermissionPromptResult.AllowAndRemember }));
                }

                // 权限通过（Allow 或 Ask 批准）→ 渲染工具卡片并执行
                // 显示/事件层与执行链同名（注册名即正名）。
                _onToolStart?.Invoke(tc.Id, tc.Function.Name, argsForExec);
                _metrics?.OnToolExecuted();
                toolExecSw = System.Diagnostics.Stopwatch.StartNew();
                AppLogger.Info($"Tool call: {tc.Function.Name}({Truncate(argsForExec, 200)})");

                var parsedArgs = ToolDispatcher.ParseArgs(tc.Function.Name, argsForExec);
                result = ExecuteToolAsync(tc.Function.Name, parsedArgs).Result;
                if (legacyNotice != null) result = legacyNotice + result; // 软退役:照常执行+头部提示
            }
            catch (AggregateException ae) when (ae.InnerExceptions.OfType<TimeoutException>().Any()
                                               || ae.InnerException is TimeoutException)
            {
                result = ae.InnerException is TimeoutException tie
                    ? "[ERROR] " + tie.Message
                    : $"[ERROR] Tool execution timed out ({_agentConfig.ToolExecutionTimeoutSeconds}s)";
            }
            catch (TimeoutException te)
            {
                result = "[ERROR] " + te.Message;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = $"[ERROR] {ex.Message}";
            }

        ToolDoneLabel:
            // ── 出方向（线程安全段）：隐私双通道 + UI 结果。失败判定识别 [ERROR]/ERROR:/结构化 success=false。
            rec.ToolExecMs = toolExecSw?.ElapsedMilliseconds;
            rec.IsError = skippedExecution || IsToolFailureResult(result);
            var (resultForLlm, resultForUi, aliasMapJson) = _privacy.ApplyToToolResult(
                tc.Function.Name, result, rec.IsError);
            rec.ResultForLlm = resultForLlm;
            rec.ResultForUi = resultForUi;
            rec.AliasMapJson = aliasMapJson;
            _onToolResult?.Invoke(tc.Id, resultForUi, rec.IsError);
            _currentToolCallId.Value = null;
            return rec;
        }

        /// <summary>
        /// 收尾（只在 worker 线程按 tc 顺序串行调用）：会话入账/循环检测/_onMessage 落库/指标终点。
        /// rec == null（任务以 OCE 等方式抛出，未产出收尾物）时跳过。
        /// </summary>
        private void FinalizeToolCall(ToolCall tc, ToolCallRecord rec, List<string> roundResults, ref bool roundHadError)
        {
            if (rec == null) return;
            _metrics?.OnToolRoundEnd();
            _session.AddToolResult(tc.Id, rec.ResultForLlm, rec.IsError);
            roundResults.Add(rec.ResultForLlm);
            if (rec.IsError) roundHadError = true;
            _onMessage?.Invoke(new ChatMessage
            {
                Role = "tool",
                ToolCallId = tc.Id,
                Content = rec.ResultForLlm,
                // 落库/显示名统一为模型视角正名（清洗→canonical→正名）：轨迹与重载一致显示
                // grep/read；assistant 消息对象本身仍保持模型发来的原始名（发回 LLM 用）。
                Name = ModelVisibleToolName(tc.Function.Name),
                ContentForUi = rec.ResultForUi,
                AliasMapJson = rec.AliasMapJson,
                ToolDurationMs = rec.ToolExecMs,
                IsToolError = rec.IsError
            });
        }

        /// <summary>显示/落库用的工具名：清洗 → canonical（注册名即正名）。
        /// （执行链与隐私管道同源；用于 UI 事件、轨迹、tool result 消息的 name 列。）</summary>
        private static string ModelVisibleToolName(string raw)
            => ToolDispatcher.CanonicalizeToolName(ToolNameSanitizer.Sanitize(raw) ?? "");

        private System.Threading.Tasks.Task<string> ExecuteToolAsync(string name, object[] args)
        {
            var tcs = new System.Threading.Tasks.TaskCompletionSource<string>();
            var toolCts = CancellationTokenSource.CreateLinkedTokenSource(_ct);
            var cancellationRegistration = _ct.Register(() =>
            {
                toolCts.Cancel();
                tcs.TrySetCanceled();
            });

            tcs.Task.ContinueWith(_ =>
            {
                cancellationRegistration.Dispose();
                toolCts.Dispose();
            }, System.Threading.Tasks.TaskScheduler.Default);

            // UI marshal 守卫:工具执行过程中关闭窗口会让 UI 控件 Dispose,_uiMarshal 的
            // BeginInvoke 抛异常——catch 后把异常塞进 tcs,WhenAny 立即完成,走正常错误回喂路径。
            //
            // off-STA 执行类别:RunsOffSta 工具（子智能体委派等长任务）在 worker 线程直接执行，
            // 不经 _uiMarshal 派发到 UI 线程——其内部 UI 需求经自己的 _uiMarshal 单独派发。
            try
            {
                if (ToolDispatcher.RunsOffSta(name))
                {
                    // Task.Run 包裹：off-STA 工具必须在独立线程池线程执行——同步内联跑在主 worker 上时，
                    // WhenAny 的超时计时要等调用返回后才开始，超时形同虚设；真挂死场景会永久占死主 worker。
                    // 独立线程后超时真正生效：触发时 toolCts.Cancel() 级联取消子 run 的流式枚举（_ct 级联），
                    // 线程自行收尾。AsyncLocal（SessionAnonymizerProvider/深度守卫）在 Task.Run 调度时随
                    // ExecutionContext 捕获，语义与内联一致；子侧 set 不回传主上下文，天然隔离。
                    var offStaTask = System.Threading.Tasks.Task.Run(() =>
                        ToolDispatcher.InvokeOffSta(name, args, toolCts.Token, _onToolProgress));
                    offStaTask.ContinueWith(t =>
                    {
                        if (t.IsCanceled) tcs.TrySetCanceled();
                        else if (t.IsFaulted) tcs.TrySetException(t.Exception?.GetBaseException() ?? new Exception("Tool failed."));
                        else tcs.TrySetResult(t.Result);
                    }, System.Threading.Tasks.TaskScheduler.Default);
                }
                else
                {
                    _uiMarshal(() =>
                    {
                        try
                        {
                            var invocation = ToolDispatcher.InvokeOnStaAsync(name, args, toolCts.Token, _onToolProgress);
                            invocation.ContinueWith(t =>
                            {
                                if (t.IsCanceled) tcs.TrySetCanceled();
                                else if (t.IsFaulted) tcs.TrySetException(t.Exception?.GetBaseException() ?? new Exception("Tool failed."));
                                else tcs.TrySetResult(t.Result);
                            }, System.Threading.Tasks.TaskScheduler.Default);
                        }
                        catch (Exception ex)
                        {
                            tcs.TrySetException(ex);
                        }
                    });
                }
            }
            catch (InvalidOperationException) { tcs.TrySetException(new ObjectDisposedException("UiHost", "UI 控件已释放,无法执行工具。")); }  // 含 ObjectDisposedException(其子类)

            // 独立超时：attribute 声明的 TimeoutSeconds 覆盖全局默认
            // （委派类工具内部跑多轮 LLM，需要分钟级预算；全局默认 30s 会掐死）。
            // depute 专属缩放：按任务书 maxRounds（已被硬顶）覆盖最坏轮数——30轮medium审计
            // 实测 600s 不够；公式 120 + 轮数×60s，600~2400s 钳制。
            var timeoutSeconds = ToolDispatcher.GetTimeoutSeconds(name, args, _agentConfig.ToolExecutionTimeoutSeconds);
            if (name == SubAgentTools.DeputeToolName)
                timeoutSeconds = SubAgentRunner.ScaleDeputeTimeout(
                    ToolDispatcher.GetIntArg(name, args, "maxRounds", 12), timeoutSeconds);
            var completed = System.Threading.Tasks.Task.WhenAny(
                tcs.Task,
                System.Threading.Tasks.Task.Delay(timeoutSeconds * 1000)
            ).Result;

            _ct.ThrowIfCancellationRequested();
            if (completed != tcs.Task)
            {
                toolCts.Cancel();
                throw new TimeoutException($"Tool execution timed out ({timeoutSeconds}s)");
            }

            return tcs.Task;
        }

        // ── 会话轨迹事件录制（2026-09-24 dsh 复刻）──
        // 主线生命周期事件外流给宿主落 trajectory_events 表。异常吞掉：录制失败
        // 绝不影响主流程（与 SubAgentEvent sink 同款纪律）。
        private void RecordTrajectoryEvent(string kind, string title, string preview, string payload, string metaJson = null)
        {
            var cb = _onTrajectoryEvent;
            if (cb == null || !_isPrimaryLoop) return;
            try
            {
                cb(new WinAgent.Core.Services.TrajectoryEventRecord
                {
                    Kind = kind,
                    Title = title,
                    Preview = preview,
                    Payload = payload,
                    Meta = metaJson
                });
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[Trace] 轨迹事件记录失败({kind}): {ex.Message}");
            }
        }

        /// <summary>轨迹预览单行化：折叠空白、限长（宽字符场景按字符截断足够）。</summary>
        private static string TrajectoryOneLine(string s, int limit)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var collapsed = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
            return collapsed.Length <= limit ? collapsed : collapsed.Substring(0, limit) + "...";
        }

        private static string Sha256Hex(string s)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s ?? ""));
                var sb = new System.Text.StringBuilder(hash.Length * 2);
                foreach (var b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>
        /// 最小通用系统提示（无 override 时的兜底；正式宿主应传 systemPromptOverride）。
        /// </summary>
        private static string BuildFallbackSystemPrompt()
        {
            return "You are a helpful assistant with tool access running inside a local agent harness. " +
                   "Use tools to accomplish the user's task; report results faithfully, citing what you actually observed. " +
                   "Reply in the same language as the user's message.";
        }

        /// <summary>
        /// 识别工具结果是否为失败（用于隐私过滤分支 ApplyToToolResult 的 isError 判定）。
        /// 三种失败格式：
        ///   [ERROR]          —— 框架级异常（ToolDispatcher 超时/反射失败，AgentLoop 行 332）
        ///   ERROR:           —— 工具 catch 块的业务失败（VbaTools/WorkbookTools/FormatTools 等普遍使用）
        ///   {"success":false —— VBA 工具结构化业务失败（RunMacro/ExecuteVbaCore 等）
        /// 注意：失败不再触发熔断/停止。与 Claude Code / OpenCode / Aider 对齐——失败作为信息
        /// 回喂模型让其自愈，由 MaxToolIterations 兜底。此处 isError 仅影响隐私过滤的处理路径。
        /// </summary>
        private static bool IsToolFailureResult(string result)
        {
            if (string.IsNullOrEmpty(result)) return false;
            if (result.StartsWith("[ERROR]")) return true;
            if (result.StartsWith("ERROR:")) return true;
            // SafeJson 缓紧格式或缩进格式：{ "success": false / {"success":false
            if (result.Length > 0 && result[0] == '{')
            {
                int successIdx = result.IndexOf("\"success\"", StringComparison.OrdinalIgnoreCase);
                if (successIdx >= 0)
                {
                    int colonIdx = result.IndexOf(':', successIdx);
                    if (colonIdx >= 0)
                    {
                        // 跳过冒号后空白找 false
                        int i = colonIdx + 1;
                        while (i < result.Length && char.IsWhiteSpace(result[i])) i++;
                        if (i + 4 < result.Length &&
                            result[i] == 'f' && result[i + 1] == 'a' && result[i + 2] == 'l' &&
                            result[i + 3] == 's' && result[i + 4] == 'e')
                            return true;
                    }
                }
            }
            return false;
        }

        /// <summary>截断自动降档的下一档：max/xhigh→high→medium→low→off；
        /// off/minimal/未知返回 null（不可再降，走提示收尾）。internal 供单测。</summary>
        internal static string NextLowerEffort(string current)
        {
            switch ((current ?? "").Trim().ToLowerInvariant())
            {
                case "max":
                case "xhigh": return "high";
                case "high": return "medium";
                case "medium": return "low";
                case "low": return "off";
                default: return null;
            }
        }

        private static string ExtractJsonField(string json, string field)
        {
            if (string.IsNullOrEmpty(json)) return null;
            // P2-1 修复:旧代码在冒号后 IndexOf("\"") 找值起点——若值是 null/数字/bool,
            // 下一个引号其实是【后续字段】的键引号,会把后续字段名误当本字段值返回(还无词边界,
            // "name" 会命中 "sheetName")。改用 JsonDocument 精确解析,值非字符串时返回 null。
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty(field, out var el) &&
                    el.ValueKind == JsonValueKind.String)
                    return el.GetString();
            }
            catch { /* 非 JSON 或解析失败,回退到下面的字符串扫描(兼容非对象 JSON 片段) */ }
            // 回退:仅在值确实以 " 开头时才解析(避免误捕获后续字段)。
            var idx = json.IndexOf("\"" + field + "\"");
            if (idx < 0) return null;
            var colonIdx = json.IndexOf(":", idx);
            if (colonIdx < 0) return null;
            int i = colonIdx + 1;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i >= json.Length || json[i] != '"') return null;  // 非字符串值(null/数字/bool)
            var start = i;
            var end = json.IndexOf("\"", start + 1);
            return end < 0 ? null : json.Substring(start + 1, end - start - 1);
        }

        /// <summary>子模式执行层白名单判定：工具名是否在本实例 _tools 闭集内（精确匹配）。
        /// _tools 来自 ToolSchemaGenerator（清单按正名展示 grep/read…），调用侧名字已
        /// canonical 后同名（注册名即正名）——集合侧同样 canonical，两侧同域。</summary>
        private bool IsToolInSet(string toolName)
        {
            foreach (var t in _tools)
                if (string.Equals(ToolDispatcher.CanonicalizeToolName(t.Function?.Name), toolName, StringComparison.Ordinal))
                    return true;
            return false;
        }

        /// <summary>白名单工具名清单（R4 错误引导用，与 IsToolInSet 同源取 _tools；
        /// 同样按 [A-Za-z0-9_.-] 过滤——名字虽由宿主构造，过滤保持与清单口径一致）。</summary>
        private string WhitelistToolNames()
        {
            var names = new List<string>();
            foreach (var t in _tools)
            {
                var n = t.Function?.Name;
                var sane = ToolNameSanitizer.Sanitize(n);
                if (sane != null && string.Equals(sane, n, StringComparison.Ordinal)) names.Add(n);
            }
            names.Sort(StringComparer.Ordinal);
            return string.Join(", ", names);
        }

        private static List<ToolCall> SanitizeToolCalls(List<ToolCall> toolCalls)
        {
            if (toolCalls == null || toolCalls.Count == 0)
                return toolCalls;

            var result = new List<ToolCall>(toolCalls.Count);
            foreach (var tc in toolCalls)
            {
                var name = tc?.Function?.Name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    AppLogger.Warn($"Ignored invalid tool call: id={tc?.Id ?? "(null)"}, missing function name");
                    continue;
                }

                // R5 主落点（方案 2026-10-08-search-reliability）：全 provider 统一收口——
                // StreamingState.BuildToolCalls 只覆盖 OpenAI 兼容路径，Anthropic/Responses/PiAi
                // 各自直建 FunctionCallContent 不经它，故清洗放本方法（主/子循环都过这里，
                // 清洗后持久化的 assistant 消息同为干净名字）。conv 229 实证 DSML 标记污染。
                var cleaned = ToolNameSanitizer.Sanitize(name);
                if (string.IsNullOrEmpty(cleaned))
                {
                    AppLogger.Warn($"Ignored invalid tool call: id={tc.Id ?? "(null)"}, name sanitizes to empty: '{Truncate(name, 120)}'");
                    continue;
                }
                if (!string.Equals(cleaned, name, StringComparison.Ordinal))
                {
                    AppLogger.Warn($"Sanitized tool call name: '{Truncate(name, 120)}' -> '{cleaned}' (id={tc.Id ?? "(null)"})");
                    tc.Function.Name = cleaned;
                }
                // 命名对齐不在消息层改写：assistant 历史保持模型发来的名字（与请求清单的正名
                // 一致——Anthropic 校验 tool_use 名须在 tools 清单内，改写注册名会 400）。
                // canonical 仅在 RunToolCall 执行入口做（权限/执行/隐私管道单一注册名）。

                result.Add(tc);
            }

            return result.Count == 0 ? null : result;
        }

        // 注：工具结果截断(TruncateToolResult)已迁入 PrivacyPipeline.Truncate，
        //     与过滤同处一对象，保证"先过滤后截断"不变量。

        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= maxLen) return s;
            return s.Substring(0, maxLen) + "...";
        }
    }
}

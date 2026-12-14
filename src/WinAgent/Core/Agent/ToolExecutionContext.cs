using System;
using System.Threading;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent.Core.Agent
{
    public static class ToolExecutionContext
    {
        public static IConfigProvider Config { get; private set; }

        /// <summary>
        /// 会话级 anonymizer 提供者(AgentLoop.Run 开始时注入 PrivacyPipeline.GetOrCreateAnonymizer)。
        /// 工具层经此复用会话单例,避免每次 new 导致 SYN_N 跨调用碰撞(P0-A)。
        /// 用 AsyncLocal:每个 AgentLoop.Run(各自在 Task.Run 里)的 provider 互不干扰。
        /// 可能为 null(独立运行/测试),调用方判空回退到 new ValueAnonymizer。
        /// </summary>
        private static readonly AsyncLocal<Func<ValueAnonymizer>> _sessionAnonymizerProvider = new AsyncLocal<Func<ValueAnonymizer>>();
        public static Func<ValueAnonymizer> SessionAnonymizerProvider
        {
            get => _sessionAnonymizerProvider.Value;
            set => _sessionAnonymizerProvider.Value = value;
        }

        // ── 会话轨迹 P4：SessionTools（search/read_session）的会话上下文注入 ──
        // AgentLoop.Run 在 isPrimaryLoop 门控内注入、finally 清理（与 SessionAnonymizerProvider
        // 同款纪律——子 run 不设不清，AsyncLocal 流转继承主线值，子智能体可查历史且归属正确）。

        private static readonly AsyncLocal<PrivacyPipeline> _sessionPrivacy = new AsyncLocal<PrivacyPipeline>();
        /// <summary>当前 run 的共享隐私管道（AgentLoop 构造的 privacy）。read_session 经此做
        /// alias 平移并入（ImportExternalAliases）。null = 测试/独立运行（调用方判空跳过并入）。</summary>
        public static PrivacyPipeline SessionPrivacy
        {
            get => _sessionPrivacy.Value;
            set => _sessionPrivacy.Value = value;
        }

        private static readonly AsyncLocal<string> _sessionScopeKey = new AsyncLocal<string>();
        /// <summary>会话归属键（本宿主 = 激活项目目录全路径，= ConversationStore.filename 口径）。
        /// search/read_session 以此做跨项目隔离。</summary>
        public static string SessionScopeKey
        {
            get => _sessionScopeKey.Value;
            set => _sessionScopeKey.Value = value;
        }

        // ── 多会话并发（2026-10-05 方案 A 阶段）：按轮注入的工作根与会话 id ──
        // 与上面四个 provider 同款纪律：AgentLoop.Run 主线注入、finally 清理、子 run 不设不清
        // （内联流继承主线值）。无轮上下文（本地功能/UI 直调/dev 驱动）时为 null，调用方回退兼容路径。

        private static readonly AsyncLocal<string> _sessionWorkingRoot = new AsyncLocal<string>();
        /// <summary>当前轮的工作目录根。跨项目并发时每轮钉死自己的根——切项目
        /// （SetActiveProject 改 CodeTools.WorkingRoot 静态值）不影响在跑轮的路径解析与写围栏。</summary>
        public static string SessionWorkingRoot
        {
            get => _sessionWorkingRoot.Value;
            set => _sessionWorkingRoot.Value = value;
        }

        private static readonly AsyncLocal<long?> _sessionConversationId = new AsyncLocal<long?>();
        /// <summary>当前轮的会话 id。CheckpointStore/TodoTools 等按会话键控的静态服务经此路由。</summary>
        public static long? SessionConversationId
        {
            get => _sessionConversationId.Value;
            set => _sessionConversationId.Value = value;
        }

        /// <summary>
        /// 子智能体委派上下文（2026-09-14 一期）：主线 AgentLoop.Run 注入（isPrimaryLoop 门控），
        /// SubAgentTools 入口工具消费——子 run 在 worker 线程内联执行，经此拿到主线的
        /// config/uiMarshal/共享隐私管道，不需要也不允许自建。子模式不设不清。
        /// </summary>
        public sealed class SubAgentServices
        {
            public Configuration.ModelConfig ModelConfig;
            public Configuration.AgentConfig AgentConfig;
            public Action<Action> UiMarshal;
            public Services.PrivacyPipeline Privacy;
            public string SessionScopeKey;
            /// <summary>
            /// 方案三（2026-09-14）：子智能体运行事件接收器（主线注入，UI 线程投递）。
            /// null（测试/独立运行）时 SubAgentRunner 退回单行 progress 播报，行为与一期一致。
            /// </summary>
            public Action<SubAgentEvent> EventSink;
            /// <summary>
            /// 权限确认透传（2026-09-14 全能力改版）：主线 AgentLoop 把自己的 onRequestPermission
            /// 填入此处，子智能体的 Ask 决策经主线权限卡弹给用户——与主智能体同级信任模型，
            /// 取代一期"子 Ask 一律 Deny"的降级。null（测试/独立运行）时回落 Deny。
            /// </summary>
            public Func<string, string, string, string, string, System.Threading.Tasks.Task<PermissionPromptVerdict>> OnRequestPermission;
        }

        private static readonly AsyncLocal<SubAgentServices> _subAgentServices = new AsyncLocal<SubAgentServices>();
        public static SubAgentServices SubAgentServicesProvider
        {
            get => _subAgentServices.Value;
            set => _subAgentServices.Value = value;
        }

        private static readonly AsyncLocal<ExecutionState> CurrentExecution = new AsyncLocal<ExecutionState>();

        public static CancellationToken CancellationToken => CurrentExecution.Value?.CancellationToken ?? CancellationToken.None;
        public static Action<string> ProgressReporter => CurrentExecution.Value?.ProgressReporter;

        /// <summary>
        /// 当前这次工具调用是否由「本地功能」触发（非 AI 聊天链路）。
        /// 本地功能的整个执行链路不离开本机（脚本结果直送用户屏幕，
        /// 从不经云端 LLM），因此 PrivacyLevel 的脱敏（把人名/日期/数字替换成 SYN_N 占位符）
        /// 对它毫无意义——脱敏了反而要在展示端再费力解密还原，还原不全时用户看到满屏 SYN_N。
        /// 默认 false（AI 路径保持原有加密行为）。
        /// 用 AsyncLocal 复用 PushExecution 的 per-invocation 流转，跨线程正确传递。
        /// </summary>
        public static bool IsLocalExecution => CurrentExecution.Value?.IsLocalExecution ?? false;

        // ── 会话级权限规则（按会话范围键隔离，不持久化）──
        // 用户点"允许并记住"时写入此处（内存），而非 config.json。
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Configuration.PermissionConfig> _sessionPermissions =
            new System.Collections.Concurrent.ConcurrentDictionary<string, Configuration.PermissionConfig>();

        /// <summary>获取指定范围的会话级权限规则（不存在则创建空表）。</summary>
        public static Configuration.PermissionConfig GetSessionPermissions(string scopeKey)
        {
            return _sessionPermissions.GetOrAdd(scopeKey ?? "", _ => new Configuration.PermissionConfig());
        }

        /// <summary>清除指定范围的会话级权限规则。</summary>
        public static void ClearSessionPermissions(string scopeKey)
        {
            _sessionPermissions.TryRemove(scopeKey ?? "", out _);
        }

        public static void Initialize(IConfigProvider config)
        {
            Config = config;
        }

        /// <summary>
        /// 清空全部静态根（Config/会话权限表），退出时调用，幂等且 null 安全。
        /// </summary>
        public static void Reset()
        {
            Config = null;
            _sessionPermissions.Clear();
        }

        /// <summary>更新运行时配置（设置 UI 改动后即时生效，无需重启）。</summary>
        public static void UpdateConfig(IConfigProvider config)
        {
            Config = config;
        }

        /// <summary>
        /// Supplies per-invocation cancellation and progress without changing every tool signature.
        /// Tools that start asynchronous work must capture these values before returning their Task.
        /// </summary>
        public static IDisposable PushExecution(CancellationToken cancellationToken, Action<string> progressReporter)
        {
            var previous = CurrentExecution.Value;
            CurrentExecution.Value = new ExecutionState
            {
                CancellationToken = cancellationToken,
                ProgressReporter = progressReporter,
                IsLocalExecution = previous?.IsLocalExecution ?? false
            };
            return new RestoreExecution(previous);
        }

        /// <summary>
        /// 标记接下来的工具调用为「本地功能」触发（绕过隐私脱敏）。
        /// 返回 IDisposable，using 块结束自动恢复原标志值。
        /// 与 PushExecution 正交：可在已 PushExecution 的作用域内嵌套使用。
        /// </summary>
        public static IDisposable PushLocalExecution()
        {
            var previous = CurrentExecution.Value;
            if (previous == null)
            {
                CurrentExecution.Value = new ExecutionState { IsLocalExecution = true };
            }
            else
            {
                previous.IsLocalExecution = true;
            }
            return new RestoreLocalExecution(previous);
        }

        private sealed class ExecutionState
        {
            public CancellationToken CancellationToken { get; set; }
            public Action<string> ProgressReporter { get; set; }
            public bool IsLocalExecution { get; set; }
        }

        private sealed class RestoreExecution : IDisposable
        {
            private readonly ExecutionState _previous;
            public RestoreExecution(ExecutionState previous) { _previous = previous; }
            public void Dispose() { CurrentExecution.Value = _previous; }
        }

        /// <summary>
        /// 还原 IsLocalExecution 标志：把先前状态整值换回（若先前为 null 则清空当前项）。
        /// 不触碰同作用域内 PushExecution 设的取消/进度字段。
        /// </summary>
        private sealed class RestoreLocalExecution : IDisposable
        {
            private readonly ExecutionState _previous;
            private bool _disposed;
            public RestoreLocalExecution(ExecutionState previous) { _previous = previous; }
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                // 若先前本就有 ExecutionState（PushExecution 设的），只翻转标志；否则恢复为 null。
                if (_previous != null)
                    _previous.IsLocalExecution = false;
                CurrentExecution.Value = _previous;
            }
        }
    }
}

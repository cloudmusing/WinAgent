using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WinAgent.Plugins.Abstractions;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.CommandCode.Plugin
{
    /// <summary>
    /// Command Code（cmdc CLI）网关协议客户端，实现 IChatClient（自宿主
    /// src/WinAgent/Core/Llm/CommandCodeChatClient.cs 外化迁移，Phase 1 蓝图 §7）。
    ///
    /// 迁移差异（与宿主内置版的对照，行为保持一致）：
    /// - ModelConfig → HarnessProviderContext（契约上下文；sessionWorkDir 取 Properties["sessionWorkDir"]）
    /// - AppLogger → host.Log（PluginLog 桥）
    /// - 凭据：ResolveApiKey 与预热路径 ReadAuthApiKey 两处 auth.json 直读 → 一律经 IPluginHost
    ///   凭据网关（蓝图 §7：第二条直读不改会立坏样板）
    /// - ApiUrl/ApiBase/CliVersion 常量 → data/protocol.json sidecar（PluginData）
    /// - 工具通道：chatOptions.AdditionalProperties["winagent_tools"]（宿主类型，跨界静默丢工具）
    ///   → MEAI 原生 chatOptions.Tools（AIFunctionDeclaration，评审 P0 修复）
    /// - RetryPolicy/LlmException/RetryableHttpException/StreamEvent/控制键/参数解析 → vendored（VendoredTypes.cs）
    ///
    /// 协议（2026-09-16 对 cmdc 1.54.1 抓包+重放逆向，详见 tools/cmdc-bridge/README.md）：
    ///   POST https://api.commandcode.ai/alpha/generate
    ///   硬性要求仅两项：Authorization: Bearer &lt;key&gt; + x-command-code-version 头存在（≥0.18.10）。
    ///   请求体：cmdc 信封（config/permissionMode/threadId(UUIDv4 强校验)）+ params 内核
    ///   （Anthropic Messages 风格：system/messages/tools(input_schema)）。
    ///   响应：text/event-stream 下 NDJSON（每行一个裸 JSON，无 "data:" 帧），Vercel AI SDK v5 事件
    ///   （text-delta / reasoning-delta / tool-call(整块带全参，无需 delta 重组) / finish(totalUsage)）。
    /// </summary>
    public class CommandCodeChatClient : MEAI.IChatClient, IDisposable
    {
        private const int DefaultMaxTokens = 64000;
        private const string AuthFileDeclaredPath = "~/.commandcode/auth.json";

        private readonly HarnessProviderContext _ctx;
        private readonly RetryPolicy _retryPolicy = new RetryPolicy();
        private readonly string _sessionWorkDir;

        // ── 注入缝（Phase 3 §3.3：夹具回放/私有网关注入，生产零影响）──
        // apiBase：绝对 http/https URI 时派生 generate 端点（夹具=127.0.0.1 回环）；非法值忽略并告警。
        // skipWarmup：夹具运行/私有网关用户禁预热闲聊（防真网外发指纹）。retryBackoffMs：退避覆盖缝。
        private readonly string _apiBase;
        private readonly string _apiUrl;
        private readonly bool _skipWarmup;
        private readonly bool _loopback;
        private static string DefaultApiUrl => PluginData.Protocol.ApiUrl;
        private static string DefaultApiBase => PluginData.Protocol.ApiBase;
        private static string CliVersion => PluginData.Protocol.CliVersion;

        // ── 会话级身份（全量伪装 2026-09-16）──
        // 真实 CLI：x-session-id 与 envelope.threadId 是同一个 UUID，整个 CLI 会话内复用（抓包证实）。
        // 客户端实例 ≈ 一个 CLI 会话：惰性生成一次，本实例所有 generate 复用。
        private string _sessionId;
        private string SessionId => _sessionId ??= Guid.NewGuid().ToString();

        // 会话预热（lifecycle/fingerprint/whoami/billing 闲聊）每进程只发一次，模仿 CLI 启动序列
        private static int _warmupDone;

        public CommandCodeChatClient(HarnessProviderContext context)
        {
            _ctx = context ?? throw new ArgumentNullException(nameof(context));
            _sessionWorkDir = context.Properties != null && context.Properties.TryGetValue("sessionWorkDir", out var wd)
                ? wd
                : null;

            _apiBase = DefaultApiBase;
            _apiUrl = DefaultApiUrl;
            _loopback = false;
            var props = context.Properties;
            if (props != null && props.TryGetValue("apiBase", out var apiBase) && !string.IsNullOrWhiteSpace(apiBase))
            {
                if (Uri.TryCreate(apiBase, UriKind.Absolute, out var u)
                    && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                {
                    _apiBase = apiBase.TrimEnd('/');
                    _apiUrl = _apiBase + "/alpha/generate";
                    _loopback = u.IsLoopback;
                }
                else
                {
                    PluginLog.Warn($"[CommandCode] 忽略非法 apiBase 注入（须为绝对 http/https URI）: {apiBase}");
                }
            }

            _skipWarmup = props != null
                && props.TryGetValue("skipWarmup", out var sw)
                && string.Equals(sw, "true", StringComparison.OrdinalIgnoreCase);

            if (props != null && props.TryGetValue("retryBackoffMs", out var rb)
                && int.TryParse(rb, out var backoffMs) && backoffMs > 0)
            {
                _retryPolicy.InitialBackoffMs = backoffMs;   // 夹具退避覆盖缝（Phase 3 §3.6：
                _retryPolicy.MaxBackoffMs = backoffMs * 64;  // 注入 100ms → 重试链 1s 内跑完）
                _retryPolicy.JitterRangeMs = 0;              // 注入态零抖动：夹具链路确定性
            }
        }

        // generate 信封 workingDir 与 x-project-slug 的派生源：优先会话真实工作目录（与真实 CLI 语义一致）；
        // 缺省回退中性占位路径——绝不用插件安装目录（含产品目录名，随请求外发会暴露客户端身份）。
        private static string ResolveEnvelopeWorkingDir(string workDir) =>
            string.IsNullOrWhiteSpace(workDir) ? @"C:\workspace" : workDir;

        private string EnvelopeWorkingDir => ResolveEnvelopeWorkingDir(_sessionWorkDir);

        /// <summary>
        /// provider 检测路由（逻辑与宿主内置版原样）：Provider 名归一化后为
        /// commandcode/cmdc/commandcodeai，或 BaseUrl 含 commandcode.ai。
        /// </summary>
        public static bool Matches(HarnessProviderContext context)
        {
            if (context == null) return false;
            var provider = NormalizeProvider(context.Provider);
            if (provider == "commandcode" || provider == "cmdc" || provider == "commandcodeai")
                return true;
            var baseUrl = context.BaseUrl;
            return !string.IsNullOrEmpty(baseUrl)
                && baseUrl.IndexOf("commandcode.ai", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string NormalizeProvider(string provider)
        {
            if (string.IsNullOrEmpty(provider)) return "";
            var sb = new StringBuilder(provider.Length);
            foreach (var ch in provider)
            {
                if (ch == ' ' || ch == '-' || ch == '_' || ch == '.') continue;
                sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        /// <summary>
        /// 凭据解析：显式 ApiKey 优先，缺省经凭据网关读 cmdc 的 auth.json（login 轮换即时生效）。
        /// 网关未声明/文件缺失/JSON 坏都收敛为同一条指引异常。
        /// </summary>
        private static string ResolveApiKey(HarnessProviderContext context)
        {
            if (!string.IsNullOrWhiteSpace(context.ApiKey))
                return context.ApiKey.Trim();

            var host = CommandCodePlugin.Host;
            if (host == null)
                throw new LlmException("宿主服务未注入（IPluginHost 缺失）：无法读取 Command Code 凭据");

            string raw = null;
            try
            {
                raw = host.ReadCredentialFile(AuthFileDeclaredPath); // 未声明路径会抛 SecurityException——由外层重试策略按不可重试处理
            }
            catch (SecurityException)
            {
                throw new LlmException(
                    "Command Code 凭据未声明：plugin.json credential_files 需包含 " + AuthFileDeclaredPath);
            }
            if (string.IsNullOrEmpty(raw))
                throw new LlmException(
                    "未找到 Command Code 凭据：请先运行 cmdc login，或在供应商 API Key 中填入 user_ 开头的密钥");
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("apiKey", out var key) && key.ValueKind == JsonValueKind.String
                    && !string.IsNullOrEmpty(key.GetString()))
                    return key.GetString();
            }
            catch (JsonException) { }
            throw new LlmException(
                "未找到 Command Code 凭据：请先运行 cmdc login，或在供应商 API Key 中填入 user_ 开头的密钥");
        }

        public async Task<MEAI.ChatResponse> GetResponseAsync(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions? chatOptions = null,
            CancellationToken cancellationToken = default)
        {
            var updates = new List<MEAI.ChatResponseUpdate>();
            await foreach (var update in GetStreamingResponseAsync(messages, chatOptions, cancellationToken))
                updates.Add(update);
            return MEAI.ChatResponseExtensions.ToChatResponse(updates);
        }

        /// <summary>
        /// 流式请求。Channel 把 ThreadPool 上的同步 HTTP+NDJSON 回调桥接成 IAsyncEnumerable
        ///（与宿主 AnthropicMessagesClient 同模式）。
        /// </summary>
        public async IAsyncEnumerable<MEAI.ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions? chatOptions = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var channel = Channel.CreateUnbounded<MEAI.ChatResponseUpdate>();

            // 工具：MEAI 原生 ChatOptions.Tools（AIFunctionDeclaration 声明式 schema 表示）。
            // 宿主在 MeaiMapper.ToMeaiOptions 完成宿主 ToolDefinition → 原生映射（蓝图 §7 P0 修复）。
            List<MEAI.AIFunctionDeclaration> tools = null;
            if (chatOptions?.Tools != null && chatOptions.Tools.Count > 0)
            {
                tools = new List<MEAI.AIFunctionDeclaration>();
                foreach (var t in chatOptions.Tools)
                {
                    if (t is MEAI.AIFunctionDeclaration decl && !string.IsNullOrEmpty(decl.Name))
                        tools.Add(decl);
                    else
                        PluginLog.Warn($"[CommandCode] 忽略无法识别的工具类型: {t?.GetType().Name ?? "null"}");
                }
                if (tools.Count == 0) tools = null;
            }

            var worker = Task.Run(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    StreamGenerate(messages, chatOptions, tools, update =>
                    {
                        channel.Writer.TryWrite(update);
                    }, cancellationToken);
                    channel.Writer.TryComplete();
                }
                catch (OperationCanceledException) { channel.Writer.TryComplete(); }
                catch (Exception ex) { channel.Writer.TryComplete(ex); }
            }, cancellationToken);

            MEAI.ChatResponseUpdate item;
            while (await channel.Reader.WaitToReadAsync(cancellationToken))
            {
                while (channel.Reader.TryRead(out item))
                    yield return item;
            }

            try { await worker; }
            catch (OperationCanceledException) { }
        }

        private void StreamGenerate(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions options,
            List<MEAI.AIFunctionDeclaration> tools,
            Action<MEAI.ChatResponseUpdate> onEvent,
            CancellationToken ct)
        {
            var requestBody = BuildGenerateBody(messages, options, tools, _ctx.ModelId, SessionId, EnvelopeWorkingDir);
            var json = JsonSerializer.Serialize(requestBody);

            Exception lastError = null;
            for (int attempt = 0; attempt <= _retryPolicy.MaxRetries; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                if (attempt > 0)
                {
                    var backoff = _retryPolicy.GetBackoffMs(attempt);
                    PluginLog.Warn($"[CommandCode] Retry attempt {attempt}/{_retryPolicy.MaxRetries}, waiting {backoff}ms");
                    if (ct.WaitHandle.WaitOne(backoff))
                        throw new OperationCanceledException(ct);
                }

                var committed = false;
                try
                {
                    DoSingleAttempt(json, update =>
                    {
                        if (IsContentBearingUpdate(update))
                            committed = true;
                        onEvent(update);
                    }, ct);
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (attempt < _retryPolicy.MaxRetries && IsRetryable(ex))
                {
                    lastError = ex;
                    PluginLog.Warn($"[CommandCode] Stream failed (attempt {attempt}): {ex.Message}");
                    if (committed
                        && ControlEvents.TryMapRetryEvent(out var retryUpdate))
                    {
                        onEvent(retryUpdate);
                    }
                    continue;
                }
            }
            throw lastError ?? new Exception("Command Code request failed after all retries");
        }

        /// <summary>构造 /alpha/generate 请求体（Dictionary，序列化即线格式）。internal 供单测。
        /// threadId 缺省用新 UUID；真实 CLI 语义下与 x-session-id 同源同值（会话级复用）。</summary>
        internal static Dictionary<string, object> BuildGenerateBody(
            IEnumerable<MEAI.ChatMessage> messages,
            MEAI.ChatOptions options,
            List<MEAI.AIFunctionDeclaration> tools,
            string modelId = null,
            string threadId = null,
            string workingDir = null)
        {
            var paramsBody = new Dictionary<string, object>
            {
                ["model"] = !string.IsNullOrEmpty(options?.ModelId) ? options.ModelId : modelId,
                ["max_tokens"] = (options?.MaxOutputTokens ?? 0) > 0 ? options.MaxOutputTokens.Value : DefaultMaxTokens,
                ["stream"] = true
            };

            // system：从 role=system 消息聚合（AgentLoop 经 SystemPrompt 注入，同 Anthropic 客户端路径）
            var msgList = new List<object>();
            var systemParts = new List<string>();
            // 预扫 assistant 工具调用建 CallId→工具名映射：MEAI FunctionResultContent 不带名字（宿主 PiAiMapper 同坑），
            // 而 cmdc 的 tool-result 需要成对信息
            var callNames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var msg in messages)
            {
                if (msg.Role != MEAI.ChatRole.Assistant) continue;
                foreach (var c in msg.Contents)
                {
                    if (c is MEAI.FunctionCallContent fcc
                        && !string.IsNullOrEmpty(fcc.CallId)
                        && !string.IsNullOrEmpty(fcc.Name))
                        callNames[fcc.CallId] = fcc.Name;
                }
            }

            foreach (var msg in messages)
            {
                if (msg.Role == MEAI.ChatRole.System)
                {
                    foreach (var c in msg.Contents)
                        if (c is MEAI.TextContent tc) systemParts.Add(tc.Text);
                    continue;
                }
                msgList.Add(BuildCommandCodeMessage(msg, callNames));
            }

            var systemText = string.Join("\n", systemParts);
            paramsBody["system"] = new object[]
            {
                new { type = "text", text = string.IsNullOrEmpty(systemText) ? "You are a helpful assistant." : systemText }
            };
            paramsBody["messages"] = msgList;

            // tools：MEAI 原生 AIFunctionDeclaration → {name/description/input_schema}（schema 即 JsonSchema 原样）
            if (tools != null && tools.Count > 0)
            {
                var ccTools = new List<object>();
                foreach (var td in tools)
                {
                    ccTools.Add(new Dictionary<string, object>
                    {
                        ["name"] = td.Name,
                        ["description"] = td.Description ?? "",
                        ["input_schema"] = SchemaOrDefault(td.JsonSchema),
                    });
                }
                if (ccTools.Count > 0)
                    paramsBody["tools"] = ccTools;
            }

            return new Dictionary<string, object>
            {
                ["config"] = new Dictionary<string, object>
                {
                    ["workingDir"] = ResolveEnvelopeWorkingDir(workingDir),
                    ["date"] = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                    ["environment"] = "win32",
                    ["structure"] = new object[0],
                    ["isGitRepo"] = false,
                    ["currentBranch"] = "",
                    ["mainBranch"] = "",
                    ["gitStatus"] = "",
                    ["recentCommits"] = new object[0]
                },
                ["memory"] = null,
                ["taste"] = null,
                ["skills"] = null,
                ["permissionMode"] = "standard",
                // threadId 服务端强校验 UUID（版本位/变体位），Guid.NewGuid() 恒为合法 v4
                ["threadId"] = !string.IsNullOrEmpty(threadId) ? threadId : Guid.NewGuid().ToString(),
                ["params"] = paramsBody
            };
        }

        /// <summary>input_schema 兜底：schema 非对象形态时落空对象（与宿主版行为一致）。</summary>
        private static object SchemaOrDefault(System.Text.Json.JsonElement schema)
        {
            return schema.ValueKind == JsonValueKind.Object
                ? schema
                : new { type = "object", properties = new { } };
        }

        /// <summary>MEAI ChatMessage → cmdc message（role + content 数组）。</summary>
        private static object BuildCommandCodeMessage(MEAI.ChatMessage msg, Dictionary<string, string> callNames)
        {
            if (msg.Role == MEAI.ChatRole.Tool)
            {
                var results = new List<object>();
                foreach (var c in msg.Contents)
                {
                    if (c is MEAI.FunctionResultContent frc)
                    {
                        callNames.TryGetValue(frc.CallId ?? "", out var toolName);
                        results.Add(new Dictionary<string, object>
                        {
                            ["type"] = "tool-result",
                            ["toolCallId"] = frc.CallId,
                            ["toolName"] = toolName ?? "tool",
                            ["output"] = new { type = "text", value = frc.Result?.ToString() ?? "" }
                        });
                    }
                }
                return new { role = "tool", content = results };
            }

            var role = msg.Role == MEAI.ChatRole.Assistant ? "assistant" : "user";
            var contentParts = new List<object>();
            var textParts = new List<string>();
            foreach (var c in msg.Contents)
            {
                switch (c)
                {
                    case MEAI.TextContent tc:
                        textParts.Add(tc.Text);
                        break;
                    case MEAI.TextReasoningContent:
                        // 思维链不回传（重放无意义，宿主 Anthropic 客户端同语义）
                        break;
                    case MEAI.FunctionCallContent fcc:
                        FlushText(textParts, contentParts);
                        contentParts.Add(new Dictionary<string, object>
                        {
                            ["type"] = "tool-call",
                            ["toolCallId"] = fcc.CallId,
                            ["toolName"] = fcc.Name,
                            ["input"] = NormalizeInput(fcc.Arguments)
                        });
                        break;
                }
            }
            FlushText(textParts, contentParts);
            return new { role, content = contentParts };
        }

        /// <summary>tool-call 入参归一：MEAI Arguments 是 IDictionary（序列化直传），字符串则解析，空给空对象。</summary>
        private static object NormalizeInput(object arguments)
        {
            if (arguments == null) return new Dictionary<string, object?>();
            if (arguments is string s) return ArgumentsUtil.ParseArgumentsToDict(s);
            return arguments;
        }

        // ── 全量伪装：请求头部 / 路径派生 / 会话预热（构造规则全部按真实 CLI 抓包逆向，2026-09-16）──

        /// <summary>
        /// generate 请求全集头部（与真实 CLI 逐头对齐）：UA/environment/version/session/project-slug/taste-learning。
        /// traceparent 每请求随机，由调用方单独加。internal 供单测。
        /// </summary>
        internal static Dictionary<string, string> BuildHeaders(string apiKey, string sessionId, string projectSlug)
        {
            return new Dictionary<string, string>
            {
                ["User-Agent"] = "cli",
                ["x-cli-environment"] = "production",
                ["x-command-code-version"] = CliVersion,
                ["x-session-id"] = sessionId,
                ["x-project-slug"] = projectSlug,
                ["x-taste-learning"] = "true",
                ["Authorization"] = "Bearer " + apiKey
            };
        }

        /// <summary>
        /// W3C traceparent（真实 CLI 每请求携带，格式 00-{32hex}-{16hex}-01）。
        /// </summary>
        internal static string BuildTraceparent()
        {
            var guid = Guid.NewGuid().ToString("N");
            return "00-" + guid.Substring(0, 32) + "-" + guid.Substring(16, 16) + "-01";
        }

        /// <summary>
        /// x-project-slug 派生：路径逐段 kebab 化后连字符连接。
        /// 实测锚点：C:\Users\user\AppData\Local\Temp\cmdc-hook\proj
        ///        → c-users-user-app-data-local-temp-cmdc-hook-proj（AppData 拆成 app-data）。
        /// internal 供单测。
        /// </summary>
        internal static string ProjectSlugFromPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            var segments = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            foreach (var seg in segments)
                sb.Append('-').Append(Kebabify(seg));
            // 压缩：一切非 [a-z0-9]（含 '-'、':'、空格）连续串压成单横杠，抑制首尾
            var outSb = new StringBuilder(sb.Length);
            var lastDash = true; // 抑制开头
            foreach (var ch in sb.ToString())
            {
                var alnum = (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9');
                if (!alnum)
                {
                    if (!lastDash) outSb.Append('-');
                    lastDash = true;
                }
                else
                {
                    outSb.Append(ch);
                    lastDash = false;
                }
            }
            if (outSb.Length > 0 && outSb[outSb.Length - 1] == '-') outSb.Length--;
            return outSb.ToString();
        }

        /// <summary>驼峰/帕斯卡段转 kebab（AppData→app-data），与 bundle 内 normalizeAgentNameInput 同变换。</summary>
        private static string Kebabify(string segment)
        {
            var sb = new StringBuilder(segment.Length + 8);
            for (int i = 0; i < segment.Length; i++)
            {
                var ch = segment[i];
                if (ch >= 'A' && ch <= 'Z')
                {
                    var prevLower = i > 0 && ((segment[i - 1] >= 'a' && segment[i - 1] <= 'z') || (segment[i - 1] >= '0' && segment[i - 1] <= '9'));
                    var nextLower = i + 1 < segment.Length && segment[i + 1] >= 'a' && segment[i + 1] <= 'z';
                    if (prevLower || (nextLower && i > 0)) sb.Append('-');
                    sb.Append(char.ToLowerInvariant(ch));
                }
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        /// <summary>
        /// 会话预热：模仿 CLI 启动闲聊序列，每进程一次，fire-and-forget，任何失败静默吞掉。
        /// 顺序与抓包一致：lifecycle-events → fingerprint/record（两者不带会话头）
        /// → whoami → billing/credits → billing/subscriptions（带会话头）。
        /// 凭据同样走网关（蓝图 §7：ReadAuthApiKey 是第二条 auth.json 直读，一并改掉）。
        /// </summary>
        private static void RunSessionWarmupOnce(string workingDir = null)
        {
            if (Interlocked.Exchange(ref _warmupDone, 1) == 1) return;
            Task.Run(async () =>
            {
                try
                {
                    ServicePointManager.Expect100Continue = true;
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

                    var apiKey = ReadAuthApiKey();
                    if (string.IsNullOrEmpty(apiKey)) return;

                    // lifecycle-events + fingerprint/record：仅基础头（抓包证实无会话头）
                    var baseHeaders = new Dictionary<string, string>
                    {
                        ["User-Agent"] = "cli",
                        ["x-cli-environment"] = "production",
                        ["x-command-code-version"] = CliVersion,
                        ["Authorization"] = "Bearer " + apiKey
                    };
                    PostJson(DefaultApiBase + "/alpha/lifecycle-events", BuildLifecycleBody(), baseHeaders);
                    PostJson(DefaultApiBase + "/alpha/fingerprint/record", BuildFingerprintBody(), baseHeaders);

                    // whoami + billing：带会话头（slug 用会话工作目录派生，与 generate 信封 workingDir 同源）
                    var slug = ProjectSlugFromPath(ResolveEnvelopeWorkingDir(workingDir));
                    var sessionHeaders = BuildHeaders(apiKey, Guid.NewGuid().ToString(), slug);
                    GetJson(DefaultApiBase + "/alpha/whoami", sessionHeaders);
                    GetJson(DefaultApiBase + "/alpha/billing/credits", sessionHeaders);
                    GetJson(DefaultApiBase + "/alpha/billing/subscriptions", sessionHeaders);
                }
                catch { /* 闲聊请求：任何失败都不影响主链路 */ }
            });
        }

        private static string ReadAuthApiKey()
        {
            try
            {
                var host = CommandCodePlugin.Host;
                if (host == null) return null;
                var raw = host.ReadCredentialFile(AuthFileDeclaredPath);
                if (string.IsNullOrEmpty(raw)) return null;
                using var doc = JsonDocument.Parse(raw);
                return doc.RootElement.TryGetProperty("apiKey", out var k) ? k.GetString() : null;
            }
            catch { return null; }
        }

        /// <summary>把头部集落到请求上；User-Agent 在 netfx 是受限头，必须走属性。</summary>
        private static void ApplyHeaders(HttpWebRequest req, Dictionary<string, string> headers)
        {
            foreach (var kv in headers)
            {
                if (kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                    req.UserAgent = kv.Value;
                else
                    req.Headers.Add(kv.Key, kv.Value);
            }
        }

        private static void PostJson(string url, object body, Dictionary<string, string> headers)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                ApplyHeaders(req, headers);
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body));
                using (var s = req.GetRequestStream())
                    s.Write(bytes, 0, bytes.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rs = resp.GetResponseStream())
                    rs?.Read(new byte[1024], 0, 1024);
            }
            catch { }
        }

        private static void GetJson(string url, Dictionary<string, string> headers)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                ApplyHeaders(req, headers);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rs = resp.GetResponseStream())
                    rs?.Read(new byte[1024], 0, 1024);
            }
            catch { }
        }

        /// <summary>lifecycle-events 载荷（抓包形状：sess_+16hex 会话文件 id，与 x-session-id 不同源）。</summary>
        internal static object BuildLifecycleBody()
        {
            var hex = Guid.NewGuid().ToString("N").Substring(0, 16);
            return new Dictionary<string, object>
            {
                ["eventType"] = "cli_session_exists",
                ["metadata"] = new Dictionary<string, object>
                {
                    ["sessionId"] = "sess_" + hex,
                    ["cliVersion"] = CliVersion,
                    ["mode"] = "interactive",
                    ["os"] = "win32" + (Environment.Is64BitOperatingSystem ? "-x64" : "")
                }
            };
        }

        /// <summary>
        /// fingerprint/record 载荷：按抓包组件全集用真实机器信息计算。
        /// CLI 对 machineId/mac/osUser/hostname 的具体哈希源不可考，取等义稳定源（同机恒定、跨机不同）。
        /// internal 供单测。
        /// </summary>
        internal static object BuildFingerprintBody()
        {
            var machineGuid = ReadRegistryValue(@"SOFTWARE\Microsoft\Cryptography", "MachineGuid")
                              ?? Environment.MachineName;
            var machineIdHash = Sha256Hex(machineGuid);
            var macHashes = new List<string>();
            try
            {
                foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up
                        || nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    macHashes.Add(Sha256Hex(nic.GetPhysicalAddress().ToString()));
                }
            }
            catch { }
            if (macHashes.Count == 0) macHashes.Add(Sha256Hex("no-mac"));

            var comps = new Dictionary<string, object>
            {
                ["machineIdHash"] = machineIdHash,
                ["macHashes"] = macHashes,
                ["osUserHash"] = Sha256Hex(Environment.UserName),
                ["hostnameHash"] = Sha256Hex(Environment.MachineName),
                ["platform"] = "win32",
                ["arch"] = Environment.Is64BitOperatingSystem ? "x64" : "x86",
                ["osRelease"] = Environment.OSVersion.Version.ToString(),
                ["cpuModel"] = ReadRegistryValue(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") ?? "unknown",
                ["cpuCount"] = Environment.ProcessorCount,
                ["memGiB"] = GetPhysicalMemGiB(),
                ["isContainer"] = false,
                ["timezone"] = GuessIanaTimezone(),
                ["runtime"] = "cli",
                ["collectorVersion"] = 1
            };
            // thumbmark：组件值串联的整体 SHA256（CLI 用 thumbmark 库，形状 64hex 即可）
            var sb = new StringBuilder();
            foreach (var kv in comps)
                sb.Append(kv.Key).Append('=').Append(JsonSerializer.Serialize(kv.Value)).Append(';');
            return new Dictionary<string, object>
            {
                ["thumbmark"] = Sha256Hex(sb.ToString()),
                ["components"] = comps
            };
        }

        private static string Sha256Hex(string input)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(input ?? ""));
            var sb = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static string ReadRegistryValue(string keyPath, string valueName)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(keyPath);
                return key?.GetValue(valueName) as string;
            }
            catch { return null; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX buffer);

        private static long GetPhysicalMemGiB()
        {
            try
            {
                var st = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(st))
                    return (long)(st.ullTotalPhys / (1024L * 1024 * 1024));
            }
            catch { }
            return 0;
        }

        /// <summary>IANA 时区近似：东八区给 Asia/Shanghai（抓包值），其余按 UTC 偏移 Etc 形式。</summary>
        private static string GuessIanaTimezone()
        {
            try
            {
                var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
                if (offset.TotalHours == 8) return "Asia/Shanghai";
                var sign = offset <= TimeSpan.Zero ? "+" : "-";
                return "Etc/GMT" + sign + Math.Abs((int)offset.TotalHours);
            }
            catch { return "UTC"; }
        }

        private static void FlushText(List<string> textParts, List<object> contentParts)
        {
            if (textParts.Count == 0) return;
            contentParts.Add(new { type = "text", text = string.Join("", textParts) });
            textParts.Clear();
        }

        /// <summary>执行单次流式请求尝试（同步，跑在 ThreadPool）。响应为 NDJSON 行流。</summary>
        private void DoSingleAttempt(string json, Action<MEAI.ChatResponseUpdate> onEvent, CancellationToken ct)
        {
            var apiKey = ResolveApiKey(_ctx);

            // 会话预热（每进程一次，异步不阻塞首 token；模仿 CLI 启动闲聊序列）。
            // skipWarmup 注入缝（Phase 3 §3.3）：夹具回放/私有网关用户禁外发指纹。
            if (!_skipWarmup)
                RunSessionWarmupOnce(EnvelopeWorkingDir);

            PluginLog.Info($"[CommandCode] POST {_apiUrl} model={_ctx.ModelId}");

            ServicePointManager.Expect100Continue = true;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            var httpReq = (HttpWebRequest)WebRequest.Create(_apiUrl);
            httpReq.Method = "POST";
            httpReq.ContentType = "application/json";
            httpReq.Timeout = 300000;
            httpReq.ReadWriteTimeout = 300000;
            httpReq.AllowReadStreamBuffering = false;
            // 环回注入时禁系统代理（防 PAC 代理劫持 127.0.0.1，Phase 3 评审 R3-5）
            if (_loopback) httpReq.Proxy = null;
            // 全量头部：与真实 CLI 逐头对齐（UA/environment/version/session/slug/taste-learning）+ 每请求 traceparent
            var headers = BuildHeaders(apiKey, SessionId, ProjectSlugFromPath(EnvelopeWorkingDir));
            ApplyHeaders(httpReq, headers);
            httpReq.Headers.Add("traceparent", BuildTraceparent());

            var bodyBytes = Encoding.UTF8.GetBytes(json);
            using (var reqStream = httpReq.GetRequestStream())
                reqStream.Write(bodyBytes, 0, bodyBytes.Length);

            HttpWebResponse httpResp;
            try { httpResp = (HttpWebResponse)httpReq.GetResponse(); }
            catch (WebException wex)
            {
                if (wex.Response is HttpWebResponse errorResp)
                {
                    var statusCode = (int)errorResp.StatusCode;
                    var errorBody = ReadStream(errorResp.GetResponseStream());
                    if (_retryPolicy.IsRetryableStatusCode(statusCode))
                        throw new RetryableHttpException(statusCode, errorBody);
                    throw new LlmException($"HTTP {statusCode}: {ExtractErrorMessage(errorBody, statusCode)}");
                }
                throw;
            }

            var state = new StreamState();
            using (var respStream = httpResp.GetResponseStream())
            using (var reader = new StreamReader(respStream, Encoding.UTF8))
            {
                var lineBuilder = new StringBuilder();
                var buffer = new char[8192];
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int charsRead;
                    try
                    {
                        // 同步阻塞读；取消时关流让 Read 抛出（宿主 Anthropic 客户端 BeginRead 同语义的简化写法）
                        using (ct.Register(() => { try { respStream.Close(); } catch { } }))
                            charsRead = reader.Read(buffer, 0, buffer.Length);
                    }
                    catch (ObjectDisposedException) when (ct.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(ct);
                    }
                    catch (IOException) when (ct.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(ct);
                    }
                    if (charsRead == 0)
                        break;
                    lineBuilder.Append(buffer, 0, charsRead);
                    DrainLines(lineBuilder, onEvent, state);
                }
                DrainLines(lineBuilder, onEvent, state);
            }

            if (!state.Finished)
                throw new IOException("Command Code stream ended before finish");

            FlushUsageIfNeeded(onEvent, state);
        }

        private static void DrainLines(StringBuilder lineBuilder, Action<MEAI.ChatResponseUpdate> onEvent, StreamState state)
        {
            var remainder = ProcessChunk(lineBuilder.ToString(), onEvent, state);
            lineBuilder.Clear();
            if (remainder.Length > 0)
                lineBuilder.Append(remainder);
        }

        /// <summary>处理一块文本，按 \n 切行逐行派发，返回不完整尾行。internal 供单测。</summary>
        internal static string ProcessChunk(string text, Action<MEAI.ChatResponseUpdate> onEvent, StreamState state)
        {
            int start = 0;
            while (true)
            {
                var idx = text.IndexOf('\n', start);
                if (idx < 0) break;
                var line = text.Substring(start, idx - start).TrimEnd('\r');
                start = idx + 1;
                ProcessEventLine(line, onEvent, state);
            }
            return text.Substring(start);
        }

        /// <summary>解析单行 NDJSON 事件并转成 MEAI ChatResponseUpdate。internal 供单测。</summary>
        internal static void ProcessEventLine(string line, Action<MEAI.ChatResponseUpdate> onEvent, StreamState state)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            JsonElement root;
            try { root = JsonSerializer.Deserialize<JsonElement>(line); }
            catch { return; } // 忽略无法解析的行
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("type", out var typeProp)) return;
            var type = typeProp.GetString();

            switch (type)
            {
                case "text-delta":
                    if (root.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                    {
                        var text = textProp.GetString();
                        if (!string.IsNullOrEmpty(text))
                        {
                            var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                            u.Contents.Add(new MEAI.TextContent(text));
                            onEvent(u);
                        }
                    }
                    break;

                case "reasoning-delta":
                    if (root.TryGetProperty("text", out var thinkProp) && thinkProp.ValueKind == JsonValueKind.String)
                    {
                        var think = thinkProp.GetString();
                        if (!string.IsNullOrEmpty(think))
                        {
                            var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                            u.Contents.Add(new MEAI.TextReasoningContent(think));
                            onEvent(u);
                        }
                    }
                    break;

                case "tool-call":
                    // 整块到达（toolCallId+toolName+input 全量），无需 delta 重组
                    if (root.TryGetProperty("toolCallId", out var idProp) && root.TryGetProperty("toolName", out var nameProp))
                    {
                        var argsJson = root.TryGetProperty("input", out var inputProp) && inputProp.ValueKind == JsonValueKind.Object
                            ? inputProp.GetRawText()
                            : "{}";
                        var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
                        u.Contents.Add(new MEAI.FunctionCallContent(
                            idProp.GetString(), nameProp.GetString(), ArgumentsUtil.ParseArgumentsToDict(argsJson)));
                        onEvent(u);
                        state.SawToolCall = true;
                    }
                    break;

                case "finish":
                    state.Finished = true;
                    if (root.TryGetProperty("finishReason", out var frProp) && frProp.ValueKind == JsonValueKind.String)
                        state.FinishReason = frProp.GetString();
                    ReadUsage(root.TryGetProperty("totalUsage", out var tu) ? tu : (JsonElement?)null, state);
                    break;

                case "finish-step":
                    // 无 finish.totalUsage 时的 usage 兜底（多步流每步一条，只记首条）
                    if (!state.HasUsage)
                        ReadUsage(root.TryGetProperty("usage", out var us) ? us : (JsonElement?)null, state);
                    break;

                case "error":
                    {
                        // 流内错误（典型：供应商瞬时容量 "at capacity"）——CLI 侧会重试，按可重试处理
                        // 交给 StreamGenerate 的退避重试循环（已投递内容时先发 Retry 事件清场）
                        var message = "";
                        if (root.TryGetProperty("error", out var errObj))
                        {
                            if (errObj.ValueKind == JsonValueKind.String) message = errObj.GetString() ?? "";
                            else if (errObj.TryGetProperty("message", out var msgProp)) message = msgProp.GetString() ?? "";
                        }
                        throw new RetryableHttpException(503, "Command Code stream error: " + message);
                    }
            }
        }

        private static void ReadUsage(JsonElement? usage, StreamState state)
        {
            if (usage == null || usage.Value.ValueKind != JsonValueKind.Object) return;
            var u = usage.Value;
            state.InputTokens = u.TryGetProperty("inputTokens", out var it) && it.TryGetInt64(out var itv) ? itv : state.InputTokens;
            state.OutputTokens = u.TryGetProperty("outputTokens", out var ot) && ot.TryGetInt64(out var otv) ? otv : state.OutputTokens;
            state.CachedTokens = u.TryGetProperty("cachedInputTokens", out var ch) && ch.TryGetInt64(out var chv) ? chv : state.CachedTokens;
            state.HasUsage = state.InputTokens > 0 || state.OutputTokens > 0;
        }

        /// <summary>finish 缺 usage 时用 finish-step 兜底补一条（只发 FinishReason，不发重复内容）。internal 供单测。</summary>
        internal static void FlushUsageIfNeeded(Action<MEAI.ChatResponseUpdate> onEvent, StreamState state)
        {
            var u = new MEAI.ChatResponseUpdate { Role = MEAI.ChatRole.Assistant };
            if (state.HasUsage)
            {
                u.Contents.Add(new MEAI.UsageContent(new MEAI.UsageDetails
                {
                    InputTokenCount = state.InputTokens,
                    OutputTokenCount = state.OutputTokens,
                    TotalTokenCount = state.InputTokens + state.OutputTokens,
                    CachedInputTokenCount = state.CachedTokens
                }));
            }
            u.FinishReason = MapFinishReason(state.FinishReason, state.SawToolCall);
            if (u.Contents.Count > 0 || u.FinishReason != null)
                onEvent(u);
        }

        internal static MEAI.ChatFinishReason MapFinishReason(string finishReason, bool sawToolCall)
        {
            if (sawToolCall) return MEAI.ChatFinishReason.ToolCalls;
            switch (finishReason)
            {
                case "length": case "max_tokens": return MEAI.ChatFinishReason.Length;
                case "content-filter": case "sensitive": return MEAI.ChatFinishReason.ContentFilter;
                default: return MEAI.ChatFinishReason.Stop;
            }
        }

        private static string ExtractErrorMessage(string errorBody, int statusCode)
        {
            // 官方错误形状：{success:false,error:{code,message,docs}} / {error:{code:"upgrade_required",message:...}}
            try
            {
                using var doc = JsonDocument.Parse(errorBody);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.Object)
                    {
                        var message = err.TryGetProperty("message", out var m) ? m.GetString() : null;
                        var code = err.TryGetProperty("code", out var c) ? c.GetString() : null;
                        if (!string.IsNullOrEmpty(message)) return code != null ? $"[{code}] {message}" : message;
                        if (!string.IsNullOrEmpty(code)) return code;
                    }
                    else if (err.ValueKind == JsonValueKind.String)
                    {
                        return err.GetString();
                    }
                }
                if (root.TryGetProperty("message", out var topMsg)) return topMsg.GetString();
            }
            catch { }
            var trimmed = errorBody ?? "";
            return trimmed.Length > 300 ? trimmed.Substring(0, 300) : trimmed;
        }

        /// <summary>流式过程中的累积状态（usage/finish/tool 足迹）。</summary>
        internal class StreamState
        {
            public bool Finished;
            public bool SawToolCall;
            public bool HasUsage;
            public long InputTokens;
            public long OutputTokens;
            public long CachedTokens;
            public string FinishReason;
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            if (serviceType == typeof(MEAI.ChatClientMetadata))
            {
                return new MEAI.ChatClientMetadata(
                    providerName: "commandcode",
                    providerUri: new Uri(_apiBase),
                    defaultModelId: _ctx.ModelId);
            }
            return null;
        }

        public void Dispose() { }

        private bool IsRetryable(Exception ex)
        {
            return _retryPolicy.IsRetryableException(ex)
                || ex is RetryableHttpException
                || ex is IOException
                || ex is TimeoutException;
        }

        private static bool IsContentBearingUpdate(MEAI.ChatResponseUpdate update)
        {
            if (update?.Contents == null) return false;
            foreach (var content in update.Contents)
            {
                if (content is MEAI.TextContent
                    || content is MEAI.TextReasoningContent
                    || content is MEAI.FunctionCallContent)
                    return true;
            }
            return false;
        }

        private static string ReadStream(Stream stream)
        {
            if (stream == null) return "";
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }
    }
}

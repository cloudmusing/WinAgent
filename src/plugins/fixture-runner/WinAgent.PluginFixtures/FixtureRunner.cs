using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.PluginFixtures
{
    /// <summary>一个夹具包的运行结果。RunAll 返回空列表 = 全绿（作者一行自测的契约形态）。</summary>
    public sealed class FixtureResult
    {
        public string Package;
        public bool Passed;
        public bool Skipped;
        public bool TimedOut;
        public string Error;
        public override string ToString() =>
            (Passed ? "PASS " : Skipped ? "SKIP " : TimedOut ? "TIMEOUT " : "FAIL ") + Package +
            (string.IsNullOrEmpty(Error) ? "" : ": " + Error);
    }

    /// <summary>
    /// 夹具 runner（Phase 3 §3.4，双形态：宿主安装期校验 + 作者测试工程一行自测）。
    /// 形态契约：Assert.That(FixtureRunner.RunAll(pluginDir, plugin), Is.Empty) —— 空列表=全绿。
    ///
    /// 封闭性铁律（评审 R3-1/R3-2 P0）：
    /// - apiBase 注入回环 → 一切请求只可能打 127.0.0.1（断网环境夹具全绿是验收硬门槛）
    /// - skipWarmup=true 禁预热闲聊（否则 lifecycle/fingerprint 会打真网+耗真实凭据）
    /// - ApiKey 一律占位符（真钥绝不进夹具捕获）
    /// 每包独立 listener + 随机端口（TcpListener :0，免 urlacl）；超时 Abort() 收尸。
    /// </summary>
    public static class FixtureRunner
    {
        public const string FixtureVersion = "1";
        public const string PlaceholderApiKey = "user_fixture_placeholder";
        /// <summary>Retry 控制更新的宿主线约定键（Phase 3 §3.5：比较器默认过滤 Retry 控制更新）。</summary>
        private const string ControlEventKey = "winagent_control_event";

        /// <summary>跑 pluginDir/fixtures/ 下所有包，只返回非绿结果（skip/fail/timeout）。
        /// 空列表=全绿——作者一行自测：Assert.That(FixtureRunner.RunAll(pluginDir, plugin), Is.Empty)。</summary>
        public static List<FixtureResult> RunAll(string pluginDir, IHarnessPlugin plugin)
        {
            var all = RunAllDetailed(pluginDir, plugin);
            all.RemoveAll(r => r.Passed);
            return all;
        }

        /// <summary>全量结果（含 PASS——宿主安装期校验的展示/审计用）。</summary>
        public static List<FixtureResult> RunAllDetailed(string pluginDir, IHarnessPlugin plugin)
        {
            var results = new List<FixtureResult>();
            var fixturesDir = Path.Combine(pluginDir ?? "", "fixtures");
            if (!Directory.Exists(fixturesDir)) return results;


            foreach (var dir in Directory.GetDirectories(fixturesDir).OrderBy(d => d, StringComparer.Ordinal))
            {
                var result = RunPackage(dir, plugin);
                results.Add(result);
            }
            return results;
        }

        public static FixtureResult RunPackage(string packageDir, IHarnessPlugin plugin)
        {
            var name = Path.GetFileName(Path.GetDirectoryName(packageDir + Path.DirectorySeparatorChar));
            var result = new FixtureResult { Package = name };
            try
            {
                result = RunPackageCore(packageDir, name, plugin);
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Error = ex.Message;
            }
            return result;
        }

        /// <summary>sidecar 引用解析表（${cli_version} 等）：从插件根 data/ 读，每次运行自加载
        /// （非 static——多插件并发校验互不污染）。</summary>
        private static IReadOnlyDictionary<string, string> LoadRefsForPackage(string packageDir) =>
            LoadSidecarRefs(Path.Combine(
                Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(packageDir))) ?? "", "data"));

        private static FixtureResult RunPackageCore(string packageDir, string name, IHarnessPlugin plugin)
        {
            var result = new FixtureResult { Package = name };
            var fixtureJsonPath = Path.Combine(packageDir, "fixture.json");
            if (!File.Exists(fixtureJsonPath))
            {
                result.Passed = false;
                result.Error = "缺 fixture.json";
                return result;
            }

            using (var doc = SidecarIO.ReadJson(fixtureJsonPath))
            {
                var root = doc.RootElement;
                var version = SidecarIO.GetTimeString(root, "fixture_version");
                if (version != FixtureVersion)
                {
                    // 未知 fixture_version：跳过并提示（Phase 3 风险 #2：夹具 schema 演进）
                    result.Skipped = true;
                    result.Error = "未知 fixture_version " + version + "（宿主仅支持 " + FixtureVersion + "），跳过";
                    return result;
                }
                var timeoutMs = SidecarIO.GetInt(root, "timeout_s", 10) * 1000;

                // 目录型包（catalog-fallback 形态）：不回放对话流，验证 GetModelCatalog（apiBase 走回环）
                if (root.TryGetProperty("catalog", out var catalogSpec))
                    return RunCatalogPackage(result, packageDir, root, catalogSpec, plugin);

                return RunStreamPackage(result, packageDir, root, timeoutMs, plugin);
            }
        }

        // ───────────────────────── 流式回放包（basic-text / tool-call / stream-error-retry） ─────────────────────────

        private static FixtureResult RunStreamPackage(FixtureResult result, string packageDir,
            JsonElement root, int timeoutMs, IHarnessPlugin plugin)
        {
            var refs = LoadRefsForPackage(packageDir);
            var provider = SidecarIO.GetTimeString(root, "provider", "fixture-provider");
            var baseUrl = SidecarIO.GetTimeString(root, "base_url");
            var skipWarmup = !TryGetBool(root, "skip_warmup", out var sw) || sw; // 默认 true（封闭性）
            var retryBackoffMs = SidecarIO.GetInt(root, "retry_backoff_ms", 0);
            var sessionWorkDir = SidecarIO.GetTimeString(root, "session_work_dir");

            // 响应段：response.ndjson（多段以 {"__fixture":"next-response"} 分隔——重试流）
            var ndjsonPath = Path.Combine(packageDir, "response.ndjson");
            if (!File.Exists(ndjsonPath))
            {
                result.Error = "缺 response.ndjson";
                return result;
            }
            var sections = SplitResponseSections(File.ReadAllText(ndjsonPath, new UTF8Encoding(false)));
            if (sections.Count == 0) { result.Error = "response.ndjson 无内容"; return result; }

            var ctxProps = new Dictionary<string, string>
            {
                ["apiBase"] = null!, // 占位，启动 listener 后回填
                ["skipWarmup"] = skipWarmup ? "true" : "false",
            };
            if (retryBackoffMs > 0) ctxProps["retryBackoffMs"] = retryBackoffMs.ToString();
            if (sessionWorkDir != null) ctxProps["sessionWorkDir"] = sessionWorkDir;

            using (var server = new LoopbackServer())
            {
                foreach (var s in sections) server.EnqueueResponse(Encoding.UTF8.GetBytes(s));
                ctxProps["apiBase"] = server.BaseUrl;
                var ctx = new HarnessProviderContext
                {
                    Provider = provider,
                    // base_url：认领型夹具（按 BaseUrl 认领的插件，如 zcode 的官方端点路）
                    // 声明它作为路由提示；端点仍走注入缝 apiBase（回环）。未声明则 null。
                    BaseUrl = baseUrl,
                    ApiKey = PlaceholderApiKey, // 真钥绝不进夹具捕获（§3.1 封闭性）
                    Properties = ctxProps,
                };

                if (!plugin.Matches(ctx))
                {
                    result.Error = $"插件不认领该夹具的 provider '{provider}'（Matches=false）";
                    return result;
                }

                var client = plugin.CreateClient(ctx);
                if (client == null) { result.Error = "CreateClient 返回 null"; return result; }

                var updates = new List<ChatResponseUpdate>();
                Exception runError = null;
                var done = new ManualResetEventSlim();
                var cts = new CancellationTokenSource();

                var worker = Task.Run(async () =>
                {
                    try
                    {
                        var options = BuildChatOptions(root);
                        await foreach (var u in client.GetStreamingResponseAsync(
                                         BuildMessages(root), options, cts.Token))
                            updates.Add(u);
                        done.Set();
                    }
                    catch (Exception ex) { runError = ex; done.Set(); }
                });

                if (!done.Wait(timeoutMs))
                {
                    // 超时收尸（§3.4）：Abort 切断在途连接让阻塞读抛，线程自行收尾；报告 timeout 红
                    server.Abort();
                    cts.Cancel();
                    done.Wait(3000);
                    result.TimedOut = true;
                    result.Error = $"超过 {timeoutMs}ms 预算（listener 已中止）";
                    return result;
                }

                if (runError != null)
                {
                    result.Error = "客户端流异常: " + runError.GetType().Name + ": " + runError.Message;
                    return result;
                }

                // 请求匹配（字段子集+匹配器词汇；含头部与请求体）
                if (root.TryGetProperty("expect_request", out var expectRequest))
                {
                    var captured = server.Captured;
                    var err = MatchRequests(expectRequest, captured, refs);
                    if (err != null) { result.Error = err; return result; }
                }

                // 事件匹配（expected-updates.json；Retry 控制更新过滤；内容按序聚合比较）
                var expectedPath = Path.Combine(packageDir, "expected-updates.json");
                if (File.Exists(expectedPath))
                {
                    using var expected = SidecarIO.ReadJson(expectedPath);
                    var err = MatchUpdates(expected.RootElement, updates);
                    if (err != null) { result.Error = err; return result; }
                }

                result.Passed = true;
                return result;
            }
        }

        /// <summary>多段响应切分：{"__fixture":"next-response"} 行是段边界（该行不会下发——客户端本就忽略无 type 的行）。</summary>
        private static List<string> SplitResponseSections(string ndjson)
        {
            var sections = new List<string>();
            var current = new StringBuilder();
            foreach (var line in ndjson.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.Trim() == "{\"__fixture\":\"next-response\"}")
                {
                    sections.Add(current.ToString());
                    current = new StringBuilder();
                    continue;
                }
                current.AppendLine(line);
            }
            sections.Add(current.ToString());
            // 去掉空段（首段可能有前导空行等）
            return sections.Where(s => s.Trim().Length > 0).ToList();
        }

        private static string MatchRequests(JsonElement expectRequest, IReadOnlyList<CapturedRequest> captured,
            IReadOnlyDictionary<string, string> refs)
        {
            if (expectRequest.TryGetProperty("count", out var countEl))
            {
                var expectCount = countEl.GetInt32();
                if (captured.Count != expectCount)
                    return $"HTTP 请求次数: 期望 {expectCount}，实得 {captured.Count}（重试配置/响应段数不匹配？）";
            }
            if (captured.Count == 0)
                return "未捕获到任何 HTTP 请求（客户端未打回环？）";

            var req = captured[0];
            var mismatches = new List<string>();

            // 请求路径（相对路径，含 query）：验证端点选路（zcode 的 ultra / ultra-zai 路由）
            if (expectRequest.TryGetProperty("path", out var pathEl))
            {
                var expectPath = pathEl.GetString() ?? "";
                var actualPath = req.Path ?? "";
                if (!string.Equals(expectPath, actualPath, StringComparison.Ordinal))
                    return $"请求路径不匹配: 期望 {expectPath}，实得 {actualPath}";
            }

            if (expectRequest.TryGetProperty("headers", out var headersEl))
            {
                // matcher 键按小写归一（捕获头键已小写）；matcher 值原样保留（可能是 {"re":...} 对象）
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms))
                {
                    w.WriteStartObject();
                    foreach (var p in headersEl.EnumerateObject())
                    {
                        w.WritePropertyName(p.Name.ToLowerInvariant());
                        p.Value.WriteTo(w);
                    }
                    w.WriteEndObject();
                }
                using var normalized = JsonDocument.Parse(ms.ToArray());
                using var actualHeaders = JsonDocument.Parse(JsonSerializer.Serialize(req.Headers));
                if (!Matcher.Matches(normalized.RootElement, actualHeaders.RootElement, mismatches, "headers", refs))
                    return "请求头不匹配: " + string.Join("; ", mismatches);
            }
            if (expectRequest.TryGetProperty("body", out var bodyEl))
            {
                JsonDocument bodyDoc;
                try { bodyDoc = JsonDocument.Parse(req.BodyText); }
                catch (JsonException) { return "请求体不是 JSON: " + Truncate(req.BodyText); }
                if (!Matcher.Matches(bodyEl, bodyDoc.RootElement, mismatches, "body", refs))
                    return "请求体不匹配: " + string.Join("; ", mismatches);
            }
            return null;
        }

        // ───────────────────────── 目录型包（catalog-fallback） ─────────────────────────

        private static FixtureResult RunCatalogPackage(FixtureResult result, string packageDir,
            JsonElement root, JsonElement catalogSpec, IHarnessPlugin plugin)
        {
            var provider = SidecarIO.GetTimeString(root, "provider", "fixture-provider");
            var baseUrl = SidecarIO.GetTimeString(root, "base_url");

            // 在线路径也走回环（绝不触真网）：
            // - fixture 声明 "models_response": {...} → 回环 200 服务该 JSON（在线成功剧本）
            // - 未声明 → 回环 500（在线失败 → 快照回落剧本，catalog-fallback 形态）
            var modelsResponsePath = Path.Combine(packageDir, "models-response.json");
            using (var server = new LoopbackServer())
            {
                if (File.Exists(modelsResponsePath))
                    server.EnqueueResponse(File.ReadAllBytes(modelsResponsePath));
                else
                    server.EnqueueResponse(Encoding.UTF8.GetBytes(
                        "{\"__fixture\":\"status\":500}\n"));

                var ctx = new HarnessProviderContext
                {
                    Provider = provider,
                    BaseUrl = baseUrl,
                    ApiKey = PlaceholderApiKey,
                    Properties = new Dictionary<string, string>
                    {
                        ["skipWarmup"] = "true",
                        ["apiBase"] = server.BaseUrl,
                    },
                };
                return RunCatalogPackageCore(result, catalogSpec, plugin, ctx);
            }
        }

        private static FixtureResult RunCatalogPackageCore(FixtureResult result, JsonElement catalogSpec,
            IHarnessPlugin plugin, HarnessProviderContext ctx)
        {
            var catalog = plugin.GetModelCatalog(ctx);
            if (catalog == null)
            {
                result.Error = "GetModelCatalog 返回 null（sidecar 与内嵌快照均不可用？）";
                return result;
            }
            if (catalogSpec.TryGetProperty("count", out var countEl))
            {
                var expect = countEl.GetInt32();
                if (catalog.Count != expect)
                {
                    result.Error = $"模型数: 期望 {expect}，实得 {catalog.Count}" +
                        "（sidecar 缺失时应回落内嵌快照——检查快照资源与 data/ 目录）";
                    return result;
                }
            }
            if (catalogSpec.TryGetProperty("first_id", out var firstEl))
            {
                var expect = firstEl.GetString();
                var actualFirst = catalog.Count > 0 ? catalog[0].Id : "<空>";
                if (!string.Equals(expect, actualFirst, StringComparison.Ordinal))
                {
                    result.Error = $"首模型 Id: 期望 {expect}，实得 {actualFirst}";
                    return result;
                }
            }
            result.Passed = true;
            return result;
        }

        // ───────────────────────── 事件聚合与比较（§3.5 语义） ─────────────────────────

        /// <summary>MEAI 更新流 → 有序聚合事件（§3.5：内容块按序聚合，保留 text↔reasoning↔tool 相对顺序；
        /// 同类连续段拼接；工具调用/usage/finish 原子项；Retry 控制更新过滤）。</summary>
        internal static List<string> AggregateUpdates(IEnumerable<ChatResponseUpdate> updates)
        {
            var events = new List<string>();
            // 有序段缓冲：(kind, builder)，相邻同类合并；Flush 按到达顺序落事件
            var segments = new List<KeyValuePair<string, StringBuilder>>();

            void Append(string kind, string text)
            {
                if (segments.Count > 0 && segments[segments.Count - 1].Key == kind)
                    segments[segments.Count - 1].Value.Append(text);
                else
                    segments.Add(new KeyValuePair<string, StringBuilder>(kind, new StringBuilder(text)));
            }

            void Flush()
            {
                foreach (var seg in segments) events.Add(seg.Key + ":" + seg.Value);
                segments.Clear();
            }

            foreach (var u in updates)
            {
                if (u.AdditionalProperties != null && u.AdditionalProperties.ContainsKey(ControlEventKey))
                    continue; // Retry 控制更新：比较器过滤（§3.5 选定：过滤 + 规范建议）
                foreach (var c in u.Contents)
                {
                    switch (c)
                    {
                        case TextContent tc:
                            Append("text", tc.Text);
                            break;
                        case TextReasoningContent trc:
                            Append("reasoning", trc.Text);
                            break;
                        case FunctionCallContent fcc:
                            Flush();
                            events.Add($"toolCall:{fcc.CallId}:{fcc.Name}:" +
                                JsonSerializer.Serialize(fcc.Arguments));
                            break;
                        case UsageContent uc:
                            Flush();
                            events.Add($"usage:{uc.Details.InputTokenCount}/{uc.Details.OutputTokenCount}" +
                                $"/{(uc.Details.CachedInputTokenCount ?? 0)}");
                            break;
                    }
                }
                if (u.FinishReason != null)
                {
                    Flush();
                    events.Add("finish:" + u.FinishReason.Value);
                }
            }
            Flush();
            return events;
        }

        private static string MatchUpdates(JsonElement expectedRoot, List<ChatResponseUpdate> updates)
        {
            // expected-updates.json: { "updates": ["text:...", "toolCall:...", ...] }（与聚合事件同词汇）
            List<string> expected;
            if (expectedRoot.ValueKind == JsonValueKind.Array)
                expected = expectedRoot.EnumerateArray().Select(e => e.GetString()).ToList();
            else if (expectedRoot.TryGetProperty("updates", out var arr) && arr.ValueKind == JsonValueKind.Array)
                expected = arr.EnumerateArray().Select(e => e.GetString()).ToList();
            else { return "expected-updates.json 形状不受支持（应为 updates 数组）"; }

            var actual = AggregateUpdates(updates);
            for (int i = 0; i < Math.Max(expected.Count, actual.Count); i++)
            {
                var e = i < expected.Count ? expected[i] : "<缺失>";
                var a = i < actual.Count ? actual[i] : "<缺失>";
                if (!string.Equals(e, a, StringComparison.Ordinal))
                    return $"事件[{i}] 不匹配: 期望 {Truncate(e)}，实得 {Truncate(a)}";
            }
            return null;
        }

        // ───────────────────────── 输入构造 ─────────────────────────

        private static IEnumerable<ChatMessage> BuildMessages(JsonElement root)
        {
            var messages = new List<ChatMessage>();
            if (!root.TryGetProperty("messages", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return messages;
            foreach (var m in arr.EnumerateArray())
            {
                var role = SidecarIO.GetTimeString(m, "role", "user");
                var text = SidecarIO.GetTimeString(m, "text", "");
                var msg = new ChatMessage
                {
                    Role = role == "system" ? ChatRole.System
                        : role == "assistant" ? ChatRole.Assistant
                        : role == "tool" ? ChatRole.Tool
                        : ChatRole.User,
                };
                msg.Contents.Add(new TextContent(text));
                messages.Add(msg);
            }
            return messages;
        }

        /// <summary>测试侧声明式工具（与宿主 HostSchemaTool 同机制：AIFunctionDeclaration 子类携带 schema）。</summary>
        public sealed class RunnerSchemaTool : AIFunctionDeclaration
        {
            private readonly string _name; private readonly string _desc; private readonly JsonElement _schema;
            public RunnerSchemaTool(string name, string desc, string schemaJson)
            { _name = name; _desc = desc; _schema = JsonDocument.Parse(schemaJson).RootElement.Clone(); }
            public override string Name => _name;
            public override string Description => _desc;
            public override JsonElement JsonSchema => _schema;
        }

        private static ChatOptions BuildChatOptions(JsonElement root)
        {
            var options = new ChatOptions();
            var modelId = SidecarIO.GetTimeString(root, "model_id");
            if (modelId != null) options.ModelId = modelId;
            var maxTokens = SidecarIO.GetInt(root, "max_tokens", 0);
            if (maxTokens > 0) options.MaxOutputTokens = maxTokens;

            if (root.TryGetProperty("tools", out var toolsEl) && toolsEl.ValueKind == JsonValueKind.Array)
            {
                var tools = new List<AIFunctionDeclaration>();
                foreach (var t in toolsEl.EnumerateArray())
                {
                    var name = SidecarIO.GetTimeString(t, "name", "tool" + tools.Count);
                    var desc = SidecarIO.GetTimeString(t, "description", "");
                    var schema = t.TryGetProperty("input_schema", out var sch) ? sch.GetRawText() : "{\"type\":\"object\"}";
                    tools.Add(new RunnerSchemaTool(name, desc, schema));
                }
                options.Tools = tools.Cast<AITool>().ToList();
            }
            return options;
        }

        private static bool TryGetBool(JsonElement el, string name, out bool value)
        {
            value = false;
            if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v))
            {
                if (v.ValueKind == JsonValueKind.True) { value = true; return true; }
                if (v.ValueKind == JsonValueKind.False) { value = false; return true; }
            }
            return false;
        }

        /// <summary>${key} ← data/protocol.json 顶层字符串值 + models.json snapshot 引用（Phase 3 §3.5）。</summary>
        private static Dictionary<string, string> LoadSidecarRefs(string dataDir)
        {
            var refs = new Dictionary<string, string>(StringComparer.Ordinal);
            void LoadFile(string path)
            {
                if (!File.Exists(path)) return;
                try
                {
                    using var doc = SidecarIO.ReadJson(path);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                    foreach (var p in doc.RootElement.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.String)
                            refs[p.Name] = p.Value.GetString();
                }
                catch { /* 引用表尽力而为：坏 sidecar 由插件自身读侧报错 */ }
            }
            LoadFile(Path.Combine(dataDir, "protocol.json"));
            LoadFile(Path.Combine(dataDir, "models.json"));
            return refs;
        }

        private static string Truncate(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Length > 100 ? s.Substring(0, 100) + "…" : s;
        }
    }
}

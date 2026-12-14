using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;
using WinAgent.Plugins.Abstractions;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.CommandCode.Plugin.Tests
{
    /// <summary>
    /// CommandCode 插件确定性单测（蓝图 §7：与宿主内置版行为逐项一致）。
    /// 覆盖：Matches 路由 / BuildGenerateBody 信封与工具 schema / NDJSON 事件解析 /
    /// finish 与 usage 映射 / 伪装头部与 slug 派生 / sidecar 一致性（85 条）+ 内嵌兜底 /
    /// 入口清单一致性（防 manifest-drift 拒载）/ 插件程序集零宿主引用断言。
    /// </summary>
    [TestFixture]
    public class CommandCodePluginTests
    {
        /// <summary>插件源码工程目录（测试输出目录向上 4 级到 commandcode，再进兄弟插件工程）。</summary>
        private static string PluginSourceDir => Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "WinAgent.CommandCode.Plugin"));

        private static string DataDir => Path.Combine(PluginSourceDir, "data");

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            // 插件 dll 需在断言引用面前手动重置完整性标签（沙箱工作区 Low 标签会让 LoadFrom 失败）
            // —— 测试进程已加载该程序集（typeof 即触发），这里无需额外动作，仅保留说明。
        }

        // ───────────────────────── Matches 路由（逻辑与宿主版原样） ─────────────────────────

        [TestCase("commandcode", true)]
        [TestCase("CommandCode", true)]
        [TestCase("cmdc", true)]
        [TestCase("Command Code", true)]      // 空格剥离
        [TestCase("command-code", true)]      // 连字符剥离
        [TestCase("command_code", true)]      // 下划线剥离
        [TestCase("commandcodeai", true)]
        [TestCase("CommandCode.AI", true)]
        [TestCase("commandcode.ai", true)]
        [TestCase("openai", false)]
        [TestCase("deepseek", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void Matches_ByProvider(string provider, bool expected)
        {
            var ctx = new HarnessProviderContext { Provider = provider };
            Assert.AreEqual(expected, CommandCodeChatClient.Matches(ctx));
        }

        [TestCase("https://api.commandcode.ai/alpha/generate", true)]
        [TestCase("https://commandcode.ai", true)]
        [TestCase("https://api.deepseek.com", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void Matches_ByBaseUrl(string baseUrl, bool expected)
        {
            var ctx = new HarnessProviderContext { Provider = "whatever", BaseUrl = baseUrl };
            Assert.AreEqual(expected, CommandCodeChatClient.Matches(ctx));
        }

        [Test]
        public void Matches_NullContext_False()
        {
            Assert.IsFalse(CommandCodeChatClient.Matches(null));
        }

        // ───────────────────────── BuildGenerateBody（信封 + 工具 schema） ─────────────────────────

        /// <summary>测试侧声明式工具构造（与宿主 HostSchemaTool 同机制：AIFunctionDeclaration 子类）。</summary>
        private sealed class TestSchemaTool : MEAI.AIFunctionDeclaration
        {
            private readonly string _name; private readonly string _desc; private readonly JsonElement _schema;
            public TestSchemaTool(string name, string desc, string schemaJson)
            { _name = name; _desc = desc; _schema = JsonDocument.Parse(schemaJson).RootElement; }
            public override string Name => _name;
            public override string Description => _desc;
            public override JsonElement JsonSchema => _schema;
        }

        private static MEAI.ChatMessage Msg(MEAI.ChatRole role, string text)
        {
            var m = new MEAI.ChatMessage { Role = role };
            m.Contents.Add(new MEAI.TextContent(text));
            return m;
        }

        [Test]
        public void BuildGenerateBody_EnvelopeShape()
        {
            var body = CommandCodeChatClient.BuildGenerateBody(
                new[] { Msg(MEAI.ChatRole.User, "hi") },
                options: null, tools: null,
                modelId: "zai-org/GLM-5.3", threadId: "01923f7c-5a4e-7c3d-8e9f-0a1b2c3d4e5f",
                workingDir: @"D:\proj\demo");

            Assert.AreEqual("standard", body["permissionMode"]);
            Assert.AreEqual("01923f7c-5a4e-7c3d-8e9f-0a1b2c3d4e5f", body["threadId"]);
            using (var cfgDoc = JsonDocument.Parse(JsonSerializer.Serialize(body["config"])))
            {
                Assert.AreEqual(@"D:\proj\demo", cfgDoc.RootElement.GetProperty("workingDir").GetString());
                Assert.AreEqual("win32", cfgDoc.RootElement.GetProperty("environment").GetString());
            }

            var param = (Dictionary<string, object>)body["params"];
            Assert.AreEqual("zai-org/GLM-5.3", param["model"]);
            Assert.AreEqual(64000, param["max_tokens"]); // 无 options 时默认
            Assert.AreEqual(true, param["stream"]);
            // 缺省 system：占位提示语
            StringAssert.Contains("helpful assistant", JsonSerializer.Serialize(param["system"]));
        }

        [Test]
        public void BuildGenerateBody_SystemAggregation_AndWorkingDirFallback()
        {
            var body = CommandCodeChatClient.BuildGenerateBody(
                new[]
                {
                    Msg(MEAI.ChatRole.System, "part1"),
                    Msg(MEAI.ChatRole.System, "part2"),
                    Msg(MEAI.ChatRole.User, "hi"),
                },
                options: null, tools: null, modelId: "m", threadId: null, workingDir: null);

            var param = (Dictionary<string, object>)body["params"];
            var serialized = JsonSerializer.Serialize(param["system"]);
            StringAssert.Contains("part1", serialized);
            StringAssert.Contains("part2", serialized);
            // workingDir 缺省 → 中性占位（绝不用插件安装目录，防身份暴露）
            var config = (Dictionary<string, object>)body["config"];
            Assert.AreEqual(@"C:\workspace", config["workingDir"]);
            // threadId 缺省生成合法 UUID v4
            Assert.DoesNotThrow(() => Guid.Parse((string)body["threadId"]));
        }

        [Test]
        public void BuildGenerateBody_ToolsFromNativeDeclarations()
        {
            var tools = new List<MEAI.AIFunctionDeclaration>
            {
                new TestSchemaTool("fs_write", "write a file",
                    "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"content\":{\"type\":\"string\"}},\"required\":[\"path\"]}"),
            };
            var body = CommandCodeChatClient.BuildGenerateBody(
                new[] { Msg(MEAI.ChatRole.User, "x") }, null, tools, "m");
            var param = (Dictionary<string, object>)body["params"];
            Assert.IsTrue(param.ContainsKey("tools"), "声明式工具应进入 params.tools");
            var serialized = JsonSerializer.Serialize(param["tools"]);
            StringAssert.Contains("\"name\":\"fs_write\"", serialized);
            StringAssert.Contains("\"description\":\"write a file\"", serialized);
            StringAssert.Contains("\"input_schema\":{\"type\":\"object\"", serialized);
            StringAssert.Contains("\"properties\":{\"path\":{\"type\":\"string\"}", serialized,
                "schema 应原样透传（JsonElement 不变形）");
        }

        [Test]
        public void BuildGenerateBody_ToolResultPairingViaCallNames()
        {
            var assistant = new MEAI.ChatMessage { Role = MEAI.ChatRole.Assistant };
            assistant.Contents.Add(new MEAI.FunctionCallContent("call-1", "fs_read", new Dictionary<string, object?>()));
            var toolResult = new MEAI.ChatMessage { Role = MEAI.ChatRole.Tool };
            toolResult.Contents.Add(new MEAI.FunctionResultContent("call-1", "file content"));

            var body = CommandCodeChatClient.BuildGenerateBody(
                new[] { Msg(MEAI.ChatRole.User, "read"), assistant, toolResult },
                null, null, "m");
            var param = (Dictionary<string, object>)body["params"];
            var messages = (List<object>)param["messages"];
            var last = JsonSerializer.Serialize(messages[messages.Count - 1]);
            StringAssert.Contains("\"role\":\"tool\"", last);
            StringAssert.Contains("\"toolName\":\"fs_read\"", last, // FunctionResultContent 不带名字——靠 callNames 预扫回填
                "tool-result 的 toolName 应由 assistant 工具调用预扫回填");
            StringAssert.Contains("\"toolCallId\":\"call-1\"", last);
        }

        [Test]
        public void BuildGenerateBody_FunctionCallArgumentsPassedThrough()
        {
            // MEAI 10 的 FunctionCallContent.Arguments 只收 IDictionary（构造侧无字符串形态；
            // NormalizeInput 的字符串分支是与宿主版同源的防御代码）
            var assistant = new MEAI.ChatMessage { Role = MEAI.ChatRole.Assistant };
            assistant.Contents.Add(new MEAI.FunctionCallContent("call-2", "fs_write",
                new Dictionary<string, object?> { ["path"] = "a.txt" }));

            var body = CommandCodeChatClient.BuildGenerateBody(
                new[] { Msg(MEAI.ChatRole.User, "w"), assistant }, null, null, "m");
            var param = (Dictionary<string, object>)body["params"];
            var messages = (List<object>)param["messages"];
            var serialized = JsonSerializer.Serialize(messages[1]);
            StringAssert.Contains("\"type\":\"tool-call\"", serialized);
            StringAssert.Contains("\"path\":\"a.txt\"", serialized, "Arguments 应原样透传");
        }

        // ───────────────────────── NDJSON 事件解析 ─────────────────────────

        [Test]
        public void ProcessChunk_SplitsLinesAndKeepsRemainder()
        {
            var events = new List<MEAI.ChatResponseUpdate>();
            var state = new CommandCodeChatClient.StreamState();
            var remainder = CommandCodeChatClient.ProcessChunk(
                "{\"type\":\"text-delta\",\"text\":\"a\"}\n{\"type\":\"text-delta\",\"text\":\"b\"}\n{\"type\":\"text-de",
                events.Add, state);
            Assert.AreEqual(2, events.Count);
            Assert.AreEqual("{\"type\":\"text-de", remainder);

            CommandCodeChatClient.ProcessChunk(remainder + "lta\",\"text\":\"c\"}\n", events.Add, state);
            Assert.AreEqual(3, events.Count);
        }

        [Test]
        public void ProcessEventLine_TextAndReasoningDeltas()
        {
            var events = new List<MEAI.ChatResponseUpdate>();
            var state = new CommandCodeChatClient.StreamState();
            CommandCodeChatClient.ProcessEventLine("{\"type\":\"text-delta\",\"text\":\"hello\"}", events.Add, state);
            CommandCodeChatClient.ProcessEventLine("{\"type\":\"reasoning-delta\",\"text\":\"thinking\"}", events.Add, state);
            CommandCodeChatClient.ProcessEventLine("   ", events.Add, state);   // 空行忽略
            CommandCodeChatClient.ProcessEventLine("not json at all", events.Add, state); // 坏行忽略
            CommandCodeChatClient.ProcessEventLine("[1,2,3]", events.Add, state);         // 非对象忽略

            Assert.AreEqual(2, events.Count);
            Assert.IsInstanceOf<MEAI.TextContent>(events[0].Contents[0]);
            Assert.AreEqual("hello", ((MEAI.TextContent)events[0].Contents[0]).Text);
            Assert.IsInstanceOf<MEAI.TextReasoningContent>(events[1].Contents[0]);
        }

        [Test]
        public void ProcessEventLine_ToolCallWholeBlock()
        {
            var events = new List<MEAI.ChatResponseUpdate>();
            var state = new CommandCodeChatClient.StreamState();
            CommandCodeChatClient.ProcessEventLine(
                "{\"type\":\"tool-call\",\"toolCallId\":\"t1\",\"toolName\":\"fs_read\",\"input\":{\"path\":\"x\"}}",
                events.Add, state);

            Assert.IsTrue(state.SawToolCall);
            var fcc = (MEAI.FunctionCallContent)events[0].Contents[0];
            Assert.AreEqual("t1", fcc.CallId);
            Assert.AreEqual("fs_read", fcc.Name);
            Assert.AreEqual("x", ((IDictionary<string, object?>)fcc.Arguments)["path"]);
        }

        [Test]
        public void ProcessEventLine_FinishWithTotalUsage()
        {
            var events = new List<MEAI.ChatResponseUpdate>();
            var state = new CommandCodeChatClient.StreamState();
            CommandCodeChatClient.ProcessEventLine(
                "{\"type\":\"finish\",\"finishReason\":\"stop\",\"totalUsage\":{\"inputTokens\":10,\"outputTokens\":5,\"cachedInputTokens\":3}}",
                events.Add, state);

            Assert.IsTrue(state.Finished);
            Assert.AreEqual("stop", state.FinishReason);
            Assert.AreEqual(10, state.InputTokens);
            Assert.AreEqual(5, state.OutputTokens);
            Assert.AreEqual(3, state.CachedTokens);
            Assert.IsTrue(state.HasUsage);

            var flushed = new List<MEAI.ChatResponseUpdate>();
            CommandCodeChatClient.FlushUsageIfNeeded(flushed.Add, state);
            var usage = flushed[0].Contents.OfType<MEAI.UsageContent>().Single();
            Assert.AreEqual(10, usage.Details.InputTokenCount);
            Assert.AreEqual(15, usage.Details.TotalTokenCount);
            Assert.AreEqual(MEAI.ChatFinishReason.Stop, flushed[0].FinishReason);
        }

        [Test]
        public void ProcessEventLine_FinishStepUsageFallback()
        {
            var state = new CommandCodeChatClient.StreamState();
            CommandCodeChatClient.ProcessEventLine(
                "{\"type\":\"finish-step\",\"usage\":{\"inputTokens\":7,\"outputTokens\":2}}",
                _ => { }, state);
            Assert.IsTrue(state.HasUsage, "finish-step 的 usage 应兜底记入（finish 无 totalUsage 时）");
            Assert.AreEqual(7, state.InputTokens);
        }

        [Test]
        public void ProcessEventLine_StreamErrorThrowsRetryable()
        {
            var state = new CommandCodeChatClient.StreamState();
            var ex = Assert.Throws<RetryableHttpException>(() =>
                CommandCodeChatClient.ProcessEventLine(
                    "{\"type\":\"error\",\"error\":{\"message\":\"at capacity\"}}", _ => { }, state));
            Assert.AreEqual(503, ex.StatusCode);
            StringAssert.Contains("at capacity", ex.ResponseBody);
        }

        [Test]
        public void MapFinishReason_Matrix()
        {
            Assert.AreEqual(MEAI.ChatFinishReason.ToolCalls,
                CommandCodeChatClient.MapFinishReason(null, sawToolCall: true));
            Assert.AreEqual(MEAI.ChatFinishReason.Length,
                CommandCodeChatClient.MapFinishReason("length", false));
            Assert.AreEqual(MEAI.ChatFinishReason.Length,
                CommandCodeChatClient.MapFinishReason("max_tokens", false));
            Assert.AreEqual(MEAI.ChatFinishReason.ContentFilter,
                CommandCodeChatClient.MapFinishReason("content-filter", false));
            Assert.AreEqual(MEAI.ChatFinishReason.ContentFilter,
                CommandCodeChatClient.MapFinishReason("sensitive", false));
            Assert.AreEqual(MEAI.ChatFinishReason.Stop,
                CommandCodeChatClient.MapFinishReason("stop", false));
            Assert.AreEqual(MEAI.ChatFinishReason.Stop,
                CommandCodeChatClient.MapFinishReason(null, false));
        }

        // ───────────────────────── 伪装头部 / traceparent / slug ─────────────────────────

        [Test]
        public void BuildHeaders_FullDisguiseSet()
        {
            var h = CommandCodeChatClient.BuildHeaders("user_testkey", "sess-1", "my-proj");
            Assert.AreEqual("cli", h["User-Agent"]);
            Assert.AreEqual("production", h["x-cli-environment"]);
            Assert.AreEqual("1.74.3", h["x-command-code-version"], "CliVersion 应来自 protocol sidecar");
            Assert.AreEqual("sess-1", h["x-session-id"]);
            Assert.AreEqual("my-proj", h["x-project-slug"]);
            Assert.AreEqual("true", h["x-taste-learning"]);
            Assert.AreEqual("Bearer user_testkey", h["Authorization"]);
        }

        [Test]
        public void BuildTraceparent_Format()
        {
            var tp = CommandCodeChatClient.BuildTraceparent();
            Assert.IsTrue(Regex.IsMatch(tp, "^00-[0-9a-f]{32}-[0-9a-f]{16}-01$"), tp);
        }

        [TestCase(@"C:\Users\user\AppData\Local\Temp\cmdc-hook\proj",
            "c-users-user-app-data-local-temp-cmdc-hook-proj")] // 抓包实测锚点（AppData→app-data）
        [TestCase(@"D:\Work\My Project 2026", "d-work-my-project-2026")]               // 空格压缩
        [TestCase("", "")]
        [TestCase(null, "")]
        public void ProjectSlugFromPath_Anchors(string path, string expected)
        {
            Assert.AreEqual(expected, CommandCodeChatClient.ProjectSlugFromPath(path));
        }

        // ───────────────────────── sidecar 一致性与兜底 ─────────────────────────

        [Test]
        public void ModelsSidecar_85Entries_CanonicalOrder()
        {
            PluginData.Init(DataDir);
            var models = PluginData.LoadModels();
            Assert.IsNotNull(models);
            Assert.AreEqual(85, models.Count, "cmdc 1.74.3 目录 = 84 展示模型 + 决策模型 jev");
            Assert.AreEqual("deepseek/deepseek-v4-pro", models[0].Id);       // canonical 顺序首条
            Assert.AreEqual("deepseek", models[0].OwnedBy);
            Assert.AreEqual("typesafe/jev", models[models.Count - 1].Id);    // 末条 = decision 家族
            CollectionAssert.AllItemsAreUnique(models.Select(m => m.Id).ToList(), "模型 Id 不得重复");
        }

        [Test]
        public void ProtocolSidecar_CliVersion()
        {
            PluginData.Init(DataDir);
            Assert.AreEqual("1.74.3", PluginData.Protocol.CliVersion);
            Assert.AreEqual("https://api.commandcode.ai/alpha/generate", PluginData.Protocol.ApiUrl);
            Assert.AreEqual("https://api.commandcode.ai", PluginData.Protocol.ApiBase);
        }

        [Test]
        public void Models_MissingSidecar_FallsBackToEmbeddedSnapshot()
        {
            PluginData.Init(Path.Combine(Path.GetTempPath(), "winagent-nonexistent-data-" + Guid.NewGuid().ToString("N")));
            var models = PluginData.LoadModels();
            Assert.IsNotNull(models, "sidecar 缺失时应回落内嵌快照（R2-6：非空兜底）");
            Assert.AreEqual(85, models.Count);
        }

        [Test]
        public void Models_CorruptSidecar_FallsBackToEmbedded_NoThrow()
        {
            var dir = Path.Combine(Path.GetTempPath(), "winagent-corrupt-data-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "models.json"), "{ not json", new UTF8Encoding(false));
            try
            {
                PluginData.Init(dir);
                IReadOnlyList<PluginModelInfo> models = null;
                Assert.DoesNotThrow(() => models = PluginData.LoadModels());
                Assert.IsNotNull(models, "坏 sidecar 应回落内嵌快照而非 null");
                Assert.AreEqual(85, models.Count);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // ───────────────────────── 入口清单一致性（防 manifest-drift 拒载） ─────────────────────────

        private sealed class FakeHost : IPluginHost
        {
            public string DataDirectory { get; set; }
            public Version HostVersion => new Version(1, 0);
            public string ReadCredentialFile(string p) => null;
            public void Log(PluginLogLevel l, string m) { }
        }

        [Test]
        public void PluginEntry_ManifestMatchesPluginJson()
        {
            var plugin = new CommandCodePlugin();
            plugin.Initialize(new FakeHost { DataDirectory = DataDir });

            Assert.AreEqual("commandcode", plugin.Id);
            Assert.AreEqual("1.74.3", plugin.Manifest.Version);
            Assert.AreEqual(PluginContract.Major, plugin.Manifest.ContractMajor);
            Assert.AreEqual(new[] { "~/.commandcode/auth.json" }, plugin.Manifest.CredentialFiles.ToArray());

            // plugin.json 与运行时清单逐字段对齐（宿主加载后会做 Id/Version/ContractMajor 漂移校验）
            var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(PluginSourceDir, "plugin.json")));
            Assert.AreEqual(json.RootElement.GetProperty("id").GetString(), plugin.Id);
            Assert.AreEqual(json.RootElement.GetProperty("version").GetString(), plugin.Manifest.Version);
            Assert.AreEqual(json.RootElement.GetProperty("contract_major").GetInt32(), plugin.Manifest.ContractMajor);
        }

        [Test]
        public void PluginEntry_CreateClientAndCatalog()
        {
            var plugin = new CommandCodePlugin();
            plugin.Initialize(new FakeHost { DataDirectory = DataDir });

            var ctx = new HarnessProviderContext
            {
                Provider = "cmdc",
                ModelId = "zai-org/GLM-5.3",
                Properties = new Dictionary<string, string> { ["sessionWorkDir"] = @"D:\proj" },
            };
            Assert.IsTrue(plugin.Matches(ctx));
            var client = plugin.CreateClient(ctx);
            Assert.IsNotNull(client);
            Assert.IsInstanceOf<CommandCodeChatClient>(client);

            var catalog = plugin.GetModelCatalog(ctx);
            Assert.AreEqual(85, catalog.Count, "GetModelCatalog 应返回 sidecar 目录且不抛异常");
        }

        // ───────────────────────── 零宿主程序集引用断言（§9 迁移验收） ─────────────────────────

        [Test]
        public void PluginAssembly_ZeroHostAssemblyReferences()
        {
            var asm = typeof(CommandCodePlugin).Assembly;
            var allowed = new HashSet<string>(StringComparer.Ordinal)
            {
                "WinAgent.Plugins.Abstractions", // 契约（合法）
                "WinAgent.CommandCode.Plugin",   // 自身（不会出现在引用里，防御性列出）
            };
            var frameworkPrefixes = new[] { "System", "mscorlib", "Microsoft.Extensions.AI", "netstandard", "WindowsBase" };
            var sharedSingleSource = new HashSet<string>(StringComparer.Ordinal)
            { // 共享单源清单成员（宿主副本，蓝图不变量 2）
                "Microsoft.Extensions.AI.Abstractions", "System.Text.Json",
                "Microsoft.Bcl.AsyncInterfaces", "System.Threading.Channels",
            };

            foreach (var refName in asm.GetReferencedAssemblies())
            {
                var n = refName.Name;
                if (allowed.Contains(n) || sharedSingleSource.Contains(n)) continue;
                CollectionAssert.DoesNotContain(new[] { "WinAgent", "PiAiCs" }, n,
                    $"插件不得引用宿主程序集，发现: {n}");
                Assert.IsFalse(n.StartsWith("WinAgent.", StringComparison.Ordinal) && !allowed.Contains(n),
                    $"插件不得引用宿主侧 WinAgent.* 程序集，发现: {n}");
            }
        }

        [Test]
        public void DistFolder_ContainsNoContractOrSharedDlls()
        {
            var dist = Path.Combine(PluginSourceDir, "bin", "Release", "net472", "dist", "commandcode");
            dist = Path.GetFullPath(dist);
            Assert.IsTrue(Directory.Exists(dist), "分发包应存在（先以 Release 构建插件工程）: " + dist);

            var forbidden = new[]
            {
                "WinAgent.Plugins.Abstractions.dll", // 契约（单源纪律：绝不携带）
                "Microsoft.Extensions.AI.Abstractions.dll",
                "System.Text.Json.dll",
                "Microsoft.Bcl.AsyncInterfaces.dll",
                "System.Threading.Channels.dll",
            };
            var files = Directory.GetFiles(dist, "*.dll", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
            CollectionAssert.IsSubsetOf(files, new[] { "WinAgent.CommandCode.Plugin.dll" },
                "分发包只允许插件本体 DLL: " + string.Join(",", files));
            foreach (var f in forbidden)
                CollectionAssert.DoesNotContain(files, f, "分发包不得携带共享单源程序集: " + f);
        }
    }
}

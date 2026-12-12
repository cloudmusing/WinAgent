using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.PluginTemplate
{
    /// <summary>
    /// Echo 插件骨架（Phase 4 §4.1）：实现契约全部方法 + hello-world 夹具。
    /// 编译即得一个能装的假插件——把用户消息原样回显（"echo: …"），零网络。
    ///
    /// 改造清单（改 Id 三处 + 本类 + 文件夹名）：
    ///   1. plugin.json 的 id / assembly（assembly=输出 dll 文件名）
    ///   2. csproj 的 AssemblyName 与 PackPluginDist 的 PluginId
    ///   3. 本类的 Id / Manifest / Matches 的 provider 名
    /// 契约纪律（必读，见 docs/plugins/author-guide.md）：
    ///   - 实例为单例；Matches/CreateClient/GetModelCatalog 可能被并发调用
    ///   - GetModelCatalog 任何情况不得抛异常（抛=实现缺陷计入故障，3 次自动禁用）
    ///   - 凭据只经 host.ReadCredentialFile（只放行 plugin.json 声明过的 ~/ 路径）
    ///   - 流式 chunk 间空闲超 120s 会被宿主看门狗计故障
    /// </summary>
    public sealed class EchoPlugin : IHarnessPlugin
    {
        internal static IPluginHost Host;

        private PluginManifest _manifest;
        private static string _dataDir;

        public string Id => "template-echo";

        public PluginManifest Manifest => _manifest;

        public void Initialize(IPluginHost host)
        {
            Host = host;
            _dataDir = host?.DataDirectory;
            _manifest = new PluginManifest
            {
                Id = "template-echo",
                Name = "Echo 插件模板",
                Version = "1.0.0",
                ContractMajor = PluginContract.Major,
                Author = "你的名字",
                Description = "把用户消息原样回显（模板示例，零网络）",
                CredentialFiles = new List<string>(), // 需要读凭据时在此声明，如 "~/.myapp/auth.json"
                ProviderHints = new List<string> { "template-echo" },
            };
            host?.Log(PluginLogLevel.Info, "[template-echo] 初始化完成");
        }

        /// <summary>供应商检测：宿主对每次会话先问插件链。要求轻量、无 IO、无网络。</summary>
        public bool Matches(HarnessProviderContext context)
        {
            return context != null
                && string.Equals(context.Provider, "template-echo", StringComparison.OrdinalIgnoreCase);
        }

        public IChatClient CreateClient(HarnessProviderContext context) => new EchoChatClient(context);

        /// <summary>模型目录：从 data/models.json 读（缺失回落 DLL 内嵌同源快照）；不得抛异常。</summary>
        public IReadOnlyList<PluginModelInfo> GetModelCatalog(HarnessProviderContext context)
        {
            try
            {
                // ① sidecar（安装包 data/，改 JSON 即生效）
                var path = Path.Combine(_dataDir ?? "", "models.json");
                if (File.Exists(path))
                {
                    var raw = File.ReadAllText(path).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                    return ParseModels(JsonDocument.Parse(raw).RootElement);
                }
                // ② 内嵌快照（与 sidecar 同一文件，构建期嵌入——R2-6 兜底纪律）。
                // 资源名从程序集名派生：作者按 README 改名后不会静默失配（新手首筛实测教训）
                using var stream = typeof(EchoPlugin).Assembly
                    .GetManifestResourceStream(typeof(EchoPlugin).Assembly.GetName().Name + ".data.models.json");
                if (stream != null)
                    return ParseModels(JsonDocument.Parse(stream).RootElement);
                return null; // null = 不提供目录（宿主如实提示，不回落通用 /models）
            }
            catch (Exception ex)
            {
                Host?.Log(PluginLogLevel.Error, "[template-echo] GetModelCatalog 异常（按无目录处理）: " + ex.Message);
                return null;
            }
        }

        private static IReadOnlyList<PluginModelInfo> ParseModels(JsonElement root)
        {
            var arr = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("models", out var a)
                ? a : root.ValueKind == JsonValueKind.Array ? root : (JsonElement?)null;
            if (arr == null) return null;
            var list = new List<PluginModelInfo>();
            foreach (var item in arr.Value.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;
                list.Add(new PluginModelInfo
                {
                    Id = id,
                    OwnedBy = item.TryGetProperty("owned_by", out var ob) ? ob.GetString() : null,
                });
            }
            return list.Count > 0 ? list : null;
        }
    }

    /// <summary>回显客户端：把最后一条用户消息原样返回（"echo: …"），零网络。</summary>
    public sealed class EchoChatClient : IChatClient, IDisposable
    {
        private readonly HarnessProviderContext _ctx;

        public EchoChatClient(HarnessProviderContext context) => _ctx = context;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions chatOptions = null, CancellationToken cancellationToken = default)
        {
            var updates = new List<ChatResponseUpdate>();
            foreach (var u in StreamEcho(messages)) updates.Add(u);
            return Task.FromResult(ChatResponseExtensions.ToChatResponse(updates));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions chatOptions = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var u in StreamEcho(messages))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return u;
            }
        }

        private static IEnumerable<ChatResponseUpdate> StreamEcho(IEnumerable<ChatMessage> messages)
        {
            string last = null;
            foreach (var m in messages)
            {
                if (m.Role != ChatRole.User) continue;
                foreach (var c in m.Contents)
                    if (c is TextContent tc) last = tc.Text;
            }
            var text = "echo: " + (last ?? "");

            var u1 = new ChatResponseUpdate { Role = ChatRole.Assistant };
            u1.Contents.Add(new TextContent(text));
            yield return u1;

            var u2 = new ChatResponseUpdate { Role = ChatRole.Assistant };
            u2.Contents.Add(new UsageContent(new UsageDetails
            {
                InputTokenCount = 1,
                OutputTokenCount = 1,
                TotalTokenCount = 2,
            }));
            u2.FinishReason = ChatFinishReason.Stop;
            yield return u2;
        }

        public object GetService(Type serviceType, object serviceKey = null)
        {
            if (serviceType == typeof(ChatClientMetadata))
                return new ChatClientMetadata(providerName: "template-echo",
                    providerUri: new Uri("urn:echo"), defaultModelId: _ctx?.ModelId);
            return null;
        }

        public void Dispose() { }
    }
}

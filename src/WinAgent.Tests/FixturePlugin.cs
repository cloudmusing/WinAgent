using System;
using System.CodeDom;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CSharp;
using NUnit.Framework;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Tests
{
    /// <summary>
    /// fixture 插件工厂：用 CodeDom（netfx 自带 csc，仅支持 C#5 语法——模板里不用插值字符串/
    /// 表达式体成员）现场编译 IHarnessPlugin 实现，并按插件包布局（§3.2）安装到临时 plugins/ 根。
    /// 每个测试用不同插件 Id（影子缓存 %LOCALAPPDATA% 目录按 Id 隔离，防测试间串味）。
    /// </summary>
    internal static class FixturePlugin
    {
        private static string _compileRoot;
        private static string _testBinDir;
        private static readonly Dictionary<string, string> CompileCache = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly List<string> InstalledIds = new List<string>();

        public static void Init(string testBinDir)
        {
            _testBinDir = testBinDir;
            _compileRoot = Path.Combine(Path.GetTempPath(), "winagent-plugin-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_compileRoot);
        }

        public static string TempRoot => _compileRoot;

        public static void Cleanup()
        {
            try
            {
                if (Directory.Exists(_compileRoot)) Directory.Delete(_compileRoot, true);
                // 只清本测试安装的插件 Id 的影子缓存，绝不动共享缓存根（开发机可能有真实宿主在用）
                var cacheRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WinAgent", "plugin-cache");
                foreach (var id in InstalledIds)
                {
                    var dir = Path.Combine(cacheRoot, id);
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    var staging = Path.Combine(cacheRoot, id + ".__staging");
                    if (Directory.Exists(staging)) Directory.Delete(staging, true);
                }
            }
            catch { /* 清理尽力而为 */ }
        }

        public sealed class InstallOptions
        {
            public string Id;
            public string Version = "1.0.0";
            public int ContractMajor = 1;
            public string MatchesBody;     // 默认：provider == "{id}-provider"
            public string ClientBody;      // 默认：return new StubChatClient();
            public string CatalogBody;     // 默认：1 条 fixture-model
            /// <summary>Initialize 尾部附加语句（C#5；双击启用计数等测试用）。</summary>
            public string InitExtra;
            /// <summary>plugin.json 的 id 字段（默认 = Id；id-mismatch 测试用）。</summary>
            public string JsonId;
            /// <summary>plugin.json 的 version 字段（默认 = Version；manifest-drift 测试用）。</summary>
            public string JsonVersion;
            public string[] CredentialFiles;
            public int? Priority;
            public bool IncludeContractCopy;     // 契约 DLL 副本放进插件目录（类型同一性测试）
            public string AssemblyFileName;      // 默认 Fixture.{Id}.dll
            /// <summary>不编译程序集，直接写入该字节数组（坏 DLL 测试）。</summary>
            public byte[] RawAssemblyBytes;
            /// <summary>直接使用该已编译 DLL（MEAI 桩对测试：CompileStubPairFixture 的产物）。</summary>
            public string PrecompiledDllPath;
        }

        /// <summary>编译 + 安装一个 fixture 插件，返回安装目录。</summary>
        public static string Install(string pluginsRoot, InstallOptions opt)
        {
            var dir = Path.Combine(pluginsRoot, opt.Id);
            Directory.CreateDirectory(dir);

            var asmName = opt.AssemblyFileName ?? "Fixture." + opt.Id + ".dll";
            if (opt.RawAssemblyBytes != null)
            {
                File.WriteAllBytes(Path.Combine(dir, asmName), opt.RawAssemblyBytes);
            }
            else if (opt.PrecompiledDllPath != null)
            {
                using (var src = File.OpenRead(opt.PrecompiledDllPath))
                using (var dst = File.Create(Path.Combine(dir, asmName)))
                    src.CopyTo(dst);
            }
            else
            {
                var dll = Compile(opt);
                // 流式复制（新鲜文件，不带 MOTW；与加载器影子拷贝同口径）
                using (var src = File.OpenRead(dll))
                using (var dst = File.Create(Path.Combine(dir, asmName)))
                    src.CopyTo(dst);
            }

            if (opt.IncludeContractCopy)
                File.Copy(typeof(PluginContract).Assembly.Location,
                    Path.Combine(dir, "WinAgent.Plugins.Abstractions.dll"), true);

            WritePluginJson(dir, opt, asmName);
            InstalledIds.Add(opt.Id);
            return dir;
        }

        private static void WritePluginJson(string dir, InstallOptions opt, string asmName)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"id\": \"" + (opt.JsonId ?? opt.Id) + "\",");
            sb.AppendLine("  \"name\": \"Fixture " + opt.Id + "\",");
            sb.AppendLine("  \"version\": \"" + (opt.JsonVersion ?? opt.Version) + "\",");
            sb.AppendLine("  \"contract_major\": " + opt.ContractMajor + ",");
            sb.AppendLine("  \"assembly\": \"" + asmName + "\",");
            sb.AppendLine("  \"author\": \"winagent-tests\",");
            sb.Append("  \"description\": \"Phase 1 loader unit-test fixture\"");
            if (opt.CredentialFiles != null && opt.CredentialFiles.Length > 0)
            {
                sb.Append(",\n  \"credential_files\": [");
                for (int i = 0; i < opt.CredentialFiles.Length; i++)
                    sb.Append(i > 0 ? ", " : "").Append('"').Append(opt.CredentialFiles[i]).Append('"');
                sb.Append("]");
            }
            if (opt.Priority.HasValue)
                sb.Append(",\n  \"priority\": " + opt.Priority.Value);
            sb.Append("\n}\n");
            File.WriteAllText(Path.Combine(dir, "plugin.json"), sb.ToString(), new UTF8Encoding(false));
        }

        // ───────────────────────── fixture 源码模板（C#5，CodeDom csc 兼容） ─────────────────────────

        private const string Template = @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.PluginFixtures
{
    public class {CLASS} : IHarnessPlugin
    {
        private IPluginHost _host;
        private PluginManifest _manifest;

        public string Id
        {
            get { return ""{ID}""; }
        }

        public PluginManifest Manifest
        {
            get { return _manifest; }
        }

        public void Initialize(IPluginHost host)
        {
            _host = host;
            _manifest = new PluginManifest();
            _manifest.Id = ""{ID}"";
            _manifest.Name = ""Fixture {ID}"";
            _manifest.Version = ""{VERSION}"";
            _manifest.ContractMajor = {MAJOR};
            try { File.WriteAllText(Path.Combine(host.DataDirectory, ""initialized.marker""), ""{ID}""); }
            catch { }
            {INIT_EXTRA}
        }

        public bool Matches(HarnessProviderContext context)
        {
            {MATCHES}
        }

        public IChatClient CreateClient(HarnessProviderContext context)
        {
            {CLIENT}
        }

        public IReadOnlyList<PluginModelInfo> GetModelCatalog(HarnessProviderContext context)
        {
            {CATALOG}
        }
    }

    public class StubChatClient : IChatClient
    {
        public System.Threading.Tasks.Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public System.Threading.Tasks.Task<ChatResponse> GetResponseAsync(IList<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IList<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public object GetService(Type serviceType, object serviceKey)
        {
            return null;
        }

        public void Dispose() { }
    }

    // 恶意夹具：挂起客户端（GetStreamingResponseAsync 永不产出，仅取消可解）——看门狗测试用。
    // C#5 无异步迭代器：手写 IAsyncEnumerable/IAsyncEnumerator（MoveNextAsync 挂在可取消 Delay 上）。
    public class HangingClient : IChatClient
    {
        public System.Threading.Tasks.Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            return Never(cancellationToken);
        }

        public System.Threading.Tasks.Task<ChatResponse> GetResponseAsync(IList<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            return Never(cancellationToken);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            return new HangingEnumerable(cancellationToken);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IList<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            return new HangingEnumerable(cancellationToken);
        }

        public object GetService(Type serviceType, object serviceKey) { return null; }
        public void Dispose() { }

        private static async System.Threading.Tasks.Task<ChatResponse> Never(System.Threading.CancellationToken ct)
        {
            await System.Threading.Tasks.Task.Delay(-1, ct);
            return null;
        }
    }

    // 正常序列客户端：同步产出 N 条文本更新 + 一条 usage/finish 收尾更新（守卫正常流式路径测试用）。
    public class SequenceClient : IChatClient
    {
        private readonly List<string> _texts;
        public SequenceClient(List<string> texts) { _texts = texts; }

        public System.Threading.Tasks.Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public System.Threading.Tasks.Task<ChatResponse> GetResponseAsync(IList<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            return new SequenceEnumerable(BuildItems());
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IList<ChatMessage> messages, ChatOptions chatOptions, System.Threading.CancellationToken cancellationToken)
        {
            return new SequenceEnumerable(BuildItems());
        }

        public object GetService(Type serviceType, object serviceKey) { return null; }
        public void Dispose() { }

        private List<ChatResponseUpdate> BuildItems()
        {
            var list = new List<ChatResponseUpdate>();
            foreach (var t in _texts)
            {
                var u = new ChatResponseUpdate();
                u.Role = ChatRole.Assistant;
                u.Contents.Add(new TextContent(t));
                list.Add(u);
            }
            var last = new ChatResponseUpdate();
            last.Role = ChatRole.Assistant;
            last.Contents.Add(new UsageContent(new UsageDetails()));
            last.FinishReason = ChatFinishReason.Stop;
            list.Add(last);
            return list;
        }
    }

    public class SequenceEnumerable : IAsyncEnumerable<ChatResponseUpdate>
    {
        private readonly List<ChatResponseUpdate> _items;
        public SequenceEnumerable(List<ChatResponseUpdate> items) { _items = items; }
        public IAsyncEnumerator<ChatResponseUpdate> GetAsyncEnumerator(System.Threading.CancellationToken cancellationToken)
        {
            return new SequenceEnumerator(_items);
        }
    }

    public class SequenceEnumerator : IAsyncEnumerator<ChatResponseUpdate>
    {
        private readonly List<ChatResponseUpdate> _items;
        private int _i = -1;
        public SequenceEnumerator(List<ChatResponseUpdate> items) { _items = items; }
        public ChatResponseUpdate Current { get { return _items[_i]; } }
        public ValueTask<bool> MoveNextAsync()
        {
            _i++;
            return new ValueTask<bool>(_i < _items.Count);
        }
        public ValueTask DisposeAsync() { return new ValueTask(); }
    }

    public class HangingEnumerable : IAsyncEnumerable<ChatResponseUpdate>
    {
        private readonly System.Threading.CancellationToken _ct;
        public HangingEnumerable(System.Threading.CancellationToken ct) { _ct = ct; }
        public IAsyncEnumerator<ChatResponseUpdate> GetAsyncEnumerator(System.Threading.CancellationToken cancellationToken)
        {
            return new HangingEnumerator(_ct);
        }
    }

    public class HangingEnumerator : IAsyncEnumerator<ChatResponseUpdate>
    {
        private readonly System.Threading.CancellationToken _ct;
        public HangingEnumerator(System.Threading.CancellationToken ct) { _ct = ct; }
        public ChatResponseUpdate Current { get { return null; } }
        public ValueTask<bool> MoveNextAsync()
        {
            return new ValueTask<bool>(NeverBool(_ct));
        }
        public ValueTask DisposeAsync() { return new ValueTask(); }
        private static async System.Threading.Tasks.Task<bool> NeverBool(System.Threading.CancellationToken ct)
        {
            await System.Threading.Tasks.Task.Delay(-1, ct);
            return false;
        }
    }
}
";

        private static string Compile(InstallOptions opt)
        {
            var matches = opt.MatchesBody ?? "return context != null && context.Provider == \"" + opt.Id + "-provider\";";
            var client = opt.ClientBody ?? "return new StubChatClient();";
            var catalog = opt.CatalogBody ??
                "List<PluginModelInfo> list = new List<PluginModelInfo>();\n" +
                "            PluginModelInfo mi = new PluginModelInfo();\n" +
                "            mi.Id = \"fixture-model\";\n" +
                "            mi.OwnedBy = \"fixture\";\n" +
                "            list.Add(mi);\n" +
                "            return list;";

            var source = Template
                .Replace("{CLASS}", "Fixture_" + opt.Id.Replace('-', '_').Replace('.', '_'))
                .Replace("{ID}", opt.Id)
                .Replace("{VERSION}", opt.Version)
                .Replace("{MAJOR}", opt.ContractMajor.ToString())
                .Replace("{MATCHES}", matches)
                .Replace("{CLIENT}", client)
                .Replace("{CATALOG}", catalog)
                .Replace("{INIT_EXTRA}", opt.InitExtra ?? "");

            var hash = Sha256(source);
            if (CompileCache.TryGetValue(hash, out var cached) && File.Exists(cached)) return cached;

            var outPath = Path.Combine(_compileRoot, "Fixture." + opt.Id + ".dll");
            CompileDll(source, outPath, new[]
            {
                typeof(PluginContract).Assembly.Location,                                // 契约
                typeof(Microsoft.Extensions.AI.IChatClient).Assembly.Location,          // MEAI.Abstractions
                NetStandardFacade(),                                                    // netstandard 门面（契约是 ns2.0 程序集）
                Path.Combine(_testBinDir, "Microsoft.Bcl.AsyncInterfaces.dll"),        // IAsyncEnumerable
                Path.Combine(_testBinDir, "System.Threading.Tasks.Extensions.dll"),    // ValueTask（挂起客户端夹具）
                typeof(object).Assembly.Location,                                       // mscorlib
                Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "System.dll"),
                Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "System.Core.dll"),
            });
            CompileCache[hash] = outPath;
            return outPath;
        }

        private static void CompileDll(string source, string outPath, string[] references)
        {
            using (var provider = new CSharpCodeProvider())
            {
                var pars = new CompilerParameters
                {
                    OutputAssembly = outPath,
                    GenerateExecutable = false,
                    GenerateInMemory = false,
                    IncludeDebugInformation = false,
                    TreatWarningsAsErrors = false,
                };
                foreach (var r in references)
                    if (File.Exists(r)) pars.ReferencedAssemblies.Add(r);
                // CodeDom 默认 TempFileCollection 会在临时目录下创建带 ACL 的子目录，非提升令牌
                // （Medium IL）下 CreateDirectory+ACL 报 ERROR_PRIVILEGE_NOT_HELD(1314)（"客户端没有所需的特权"）。
                // 显式指定已存在的普通目录跳过 ACL 子目录创建（本机正反实测）。
                var tmpDir = Path.Combine(Path.GetTempPath(), "odedays-codetemp");
                Directory.CreateDirectory(tmpDir);
                pars.TempFiles = new TempFileCollection(tmpDir, false);
                var result = provider.CompileAssemblyFromSource(pars, source);
                if (result.Errors.Count > 0)
                {
                    var sb = new StringBuilder();
                    foreach (CompilerError err in result.Errors) sb.AppendLine(err.ToString());
                    throw new AssertionException("fixture 编译失败:\n" + sb);
                }
            }
        }

        private static string NetStandardFacade()
        {
            try
            {
                return Assembly.Load(
                    "netstandard, Version=2.0.0.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51").Location;
            }
            catch
            {
                var fallback = Path.Combine(_testBinDir, "netstandard.dll");
                return File.Exists(fallback) ? fallback : "netstandard.dll";
            }
        }

        // ───────────── MEAI 主版本门槛测试：v9 桩程序集对（全桩，不引用任何真实契约/MEAI） ─────────────

        public static string CompileStubPairFixture(string pluginId)
        {
            const string stubMeai = @"
using System.Reflection;
[assembly: AssemblyVersion(""9.0.0.0"")]
namespace Microsoft.Extensions.AI
{
    public interface IChatClient { }
}
";
            const string stubContract = @"
using System;
using System.Collections.Generic;
using System.Reflection;
[assembly: AssemblyVersion(""9.9.9.9"")]
namespace WinAgent.Plugins.Abstractions
{
    public interface IHarnessPlugin
    {
        string Id { get; }
        PluginManifest Manifest { get; }
        void Initialize(IPluginHost host);
        bool Matches(HarnessProviderContext context);
        Microsoft.Extensions.AI.IChatClient CreateClient(HarnessProviderContext context);
        IReadOnlyList<PluginModelInfo> GetModelCatalog(HarnessProviderContext context);
    }
    public interface IPluginHost
    {
        string DataDirectory { get; }
        string ReadCredentialFile(string declaredRelativePath);
        void Log(PluginLogLevel level, string message);
        Version HostVersion { get; }
    }
    public sealed class PluginManifest
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public int ContractMajor { get; set; }
        public List<string> CredentialFiles { get; set; }
        public List<string> ProviderHints { get; set; }
    }
    public sealed class HarnessProviderContext { public string Provider { get; set; } }
    public sealed class PluginModelInfo { public string Id { get; set; } public string OwnedBy { get; set; } }
    public enum PluginLogLevel { Debug, Info, Warn, Error }
}
";
            string fixtureOnStub = @"
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.AI;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.PluginFixtures
{
    public class Fixture_StubMeai : IHarnessPlugin
    {
        private PluginManifest _manifest;
        public string Id { get { return ""{ID}""; } }
        public PluginManifest Manifest { get { return _manifest; } }
        public void Initialize(IPluginHost host)
        {
            _manifest = new PluginManifest();
            _manifest.Id = ""{ID}"";
            _manifest.Name = ""stub"";
            _manifest.Version = ""1.0.0"";
            _manifest.ContractMajor = 1;
        }
        public bool Matches(HarnessProviderContext context) { return false; }
        public IChatClient CreateClient(HarnessProviderContext context) { return null; }
        public IReadOnlyList<PluginModelInfo> GetModelCatalog(HarnessProviderContext context) { return null; }
    }
}
".Replace("{ID}", pluginId);

            // 桩程序集的简单名必须与真实程序集完全一致（主版本检查按 GetReferencedAssemblies 的
            // 简单名匹配），所以桩放到独立子目录、以真实文件名编译，避免与真实 DLL 混放
            var stubDir = Path.Combine(_compileRoot, "stubs");
            Directory.CreateDirectory(stubDir);
            var stubMeaiPath = Path.Combine(stubDir, "Microsoft.Extensions.AI.Abstractions.dll");
            var stubContractPath = Path.Combine(stubDir, "WinAgent.Plugins.Abstractions.dll");
            var fixturePath = Path.Combine(_compileRoot, "Fixture.stubmeai." + pluginId + ".dll");

            CompileDll(stubMeai, stubMeaiPath, new[] { typeof(object).Assembly.Location });
            CompileDll(stubContract, stubContractPath, new[]
            {
                typeof(object).Assembly.Location,
                stubMeaiPath, // 桩契约的 CreateClient 返回桩 MEAI 的 IChatClient
            });
            CompileDll(fixtureOnStub, fixturePath, new[]
            {
                typeof(object).Assembly.Location,
                stubContractPath,
                stubMeaiPath,
            });
            return fixturePath;
        }

        private static string Sha256(string input)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(input)));
        }
    }
}

using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.CommandCode.Plugin
{
    /// <summary>
    /// Command Code（cmdc）网关伪装插件——Phase 1 首个验证插件（蓝图 §7）。
    /// 把原宿主内置通道（src/WinAgent/Core/Llm/CommandCodeChatClient.cs，996 行，
    /// 协议逆向同步 cmdc 1.74.3）外化为按契约动态加载的 DLL；协议常量/模型目录放 data/ sidecar，
    /// 版本漂移只换 JSON。
    /// 线程契约：实例为单例；Matches/CreateClient/GetModelCatalog 可能被并发调用。
    /// </summary>
    public sealed class CommandCodePlugin : IHarnessPlugin
    {
        /// <summary>
        /// 静态桥：宿主服务引用。客户端的凭据/日志多为 static 路径（预热闲聊等），
        /// Initialize 恒先于任何 CreateClient/Matches（契约保证）。
        /// </summary>
        internal static IPluginHost Host;

        private PluginManifest _manifest;

        public string Id => "commandcode";

        public PluginManifest Manifest => _manifest;

        public void Initialize(IPluginHost host)
        {
            Host = host;
            _manifest = new PluginManifest
            {
                Id = "commandcode",
                Name = "Command Code 网关伪装",
                Version = "1.74.3",
                ContractMajor = PluginContract.Major,
                Author = "WinAgent",
                Description = "把本 harness 伪装成 Command Code (cmdc) CLI，经其 /alpha/generate 网关对话",
                CredentialFiles = new List<string> { "~/.commandcode/auth.json" },
                ProviderHints = new List<string> { "commandcode", "cmdc", "commandcode.ai" },
            };
            PluginData.Init(host?.DataDirectory);
            PluginLog.Info($"[CommandCode] 插件初始化完成（data 目录: {host?.DataDirectory}，cli {PluginData.Protocol.CliVersion}）");
        }

        public bool Matches(HarnessProviderContext context) => CommandCodeChatClient.Matches(context);

        public IChatClient CreateClient(HarnessProviderContext context) => new CommandCodeChatClient(context);

        /// <summary>模型目录：sidecar 快照，任何情况不抛异常（契约纪律，评审 R1-4）。</summary>
        public IReadOnlyList<PluginModelInfo> GetModelCatalog(HarnessProviderContext context)
        {
            try
            {
                return PluginData.LoadModels();
            }
            catch (Exception ex)
            {
                // 契约纪律：不得抛异常——记录后按"不提供目录"处理
                PluginLog.Error($"[CommandCode] GetModelCatalog 意外异常（按无目录处理）: {ex.Message}");
                return null;
            }
        }
    }
}

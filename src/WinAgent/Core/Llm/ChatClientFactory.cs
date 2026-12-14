using System;
using WinAgent.Core.Configuration;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Llm
{
    /// <summary>
    /// 按 ModelConfig.Protocol 创建对应的 IChatClient 实现。
    /// 三种协议：openai-compatible（默认）、anthropic、responses。
    /// </summary>
    public static class ChatClientFactory
    {
        /// <summary>
        /// 根据 Protocol 字段分发到对应的 IChatClient。
        /// openai-compatible（默认）→ OpenAiCompatibleChatClient（手写 HTTP，/chat/completions）
        /// anthropic → AnthropicMessagesClient（手写 HTTP，原生 Messages API + x-api-key）
        /// responses → ResponsesClient（手写 HTTP，/responses + Bearer，内置 web_search 联网搜索）
        /// </summary>
        public static MEAI.IChatClient Create(ModelConfig config)
        {
            return Create(config, null);
        }

        /// <summary>
        /// 带 AgentConfig 的重载：把流健壮性设置（看门狗阈值/双重试预算,断流治理批次 B）
        /// 注入 openai-compatible 客户端。anthropic/responses 暂不接入（行为不变）。
        /// agentConfig 为 null 时取默认设置。
        /// Engine=="pi"（默认，含 null/缺字段兜底）时返回 PiAiChatClient（PiAiCs 二引擎，
        /// PiAiCs 集成阶段 C；真网三协议验证通过后默认翻转）；显式 "legacy"
        /// 走老客户端（逃生舱）。StreamRobustness 不接入 pi 路径（由 PiAiCs HTTP 级重试
        /// + AgentLoop 循环兜底）。
        /// sessionWorkDir：会话真实工作目录，由插件链消费（PluginLoader.ToContext 填入
        /// Properties，commandcode 插件的 generate 信封 workingDir 与 x-project-slug 派生源，
        /// 缺省会回退中性占位路径，不用安装目录）。
        /// </summary>
        public static MEAI.IChatClient Create(ModelConfig config, Configuration.AgentConfig agentConfig, string sessionWorkDir = null)
        {
            // 插件链优先（Phase 1 蓝图 §5.5，2026-10-07）：已启用的伪装/网关插件先于一切内置分派；
            // 无插件认领 → 回落内置。插件已认领但故障 → PluginFaultException 直接上抛（已认领供应商
            // 不静默回落内置，防错路由；AgentLoop 构造方 try/catch 兜住报会话错误，宿主不崩）。
            var plugins = Core.Plugins.PluginLoader.EnsureInstanceLoaded();
            if (plugins.ActivePlugins.Count > 0)
            {
                try
                {
                    var pluginClient = plugins.TryCreateClient(
                        Core.Plugins.PluginLoader.ToContext(config, sessionWorkDir));
                    if (pluginClient != null) return pluginClient;
                }
                catch (Core.Plugins.PluginFaultException pex)
                {
                    // 夹具校验未通过的插件：报错附提示帮用户归因（Phase 3 §3.4，警告级不禁用）
                    var validation = Core.Plugins.PluginValidation.Get(pex.PluginId);
                    if (validation.State == Core.Plugins.ValidationState.Failed)
                        throw new Core.Plugins.PluginFaultException(pex.PluginId, pex.Operation,
                            new Exception(pex.Message + "（注意：该插件夹具校验未通过——" + validation.Summary + "，详见 设置→插件）", pex));
                    throw;
                }
            }

            // cmdc 内置兜底通道已删除（2026-11-05 用户裁定，伪装体系退场）：commandcode 供应商
            // 一律走 commandcode 插件链；插件禁用/缺失时回落下方通用引擎。

            if ((config.Engine ?? "pi").Equals("pi", StringComparison.OrdinalIgnoreCase))
                return new PiAi.PiAiChatClient(config);

            var protocol = (config.Protocol ?? "openai-compatible").ToLowerInvariant();
            switch (protocol)
            {
                case "anthropic":
                    return new AnthropicMessagesClient(config);
                case "responses":
                    return new ResponsesClient(config);
                case "openai-compatible":
                default:
                    return new OpenAiCompatibleChatClient(config, StreamRobustnessSettings.FromAgentConfig(agentConfig));
            }
        }
    }
}

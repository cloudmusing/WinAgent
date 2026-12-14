using WinAgent.Core.Configuration;

namespace WinAgent.Core.Llm.Reasoning
{
    /// <summary>
    /// DeepSeek 思考档位映射（从 ProviderAdapter.PrepareRequest 提取）：
    ///   - 只有 effortLevel=="max" 或模型是 reasoner 系列时才启用思考（thinking.type=enabled）
    ///   - 思考启用且 effortLevel=="max" 时发 reasoning_effort=high
    ///   - 思考禁用时发 thinking.type=disabled（且不发 reasoning_effort，DeepSeek 会拒绝两者并存）
    ///
    /// reasoning_content 线上形状规则（2026-09-01 断流治理批次 A 重构）：
    ///   - 历史 assistant 的「剥/留」由 ReasoningHistoryPolicy（AgentLoop 层，锚点制）决定，
    ///     本 resolver 只负责线上字段形状，不做内容决策——两条管道职责不重叠。
    ///   - 官方 api.deepseek.com + 思考开启时，V3.2「Thinking in Tool-Use」要求工具循环内
    ///     assistant+tool_calls 必须带 reasoning_content 字段，缺失会 400（社区实测单空格占位
    ///     可过校验）。占位用 " " 而非 ""：空串过不了 MEAI 往返（IsNullOrEmpty 丢弃），
    ///     且覆盖所有轮次的历史 tool_calls 消息（不只当前循环）。
    ///   - 旧注入逻辑（给历史非 tool assistant 无条件注 ""）已删除：对 V3.2 无益（官方要求
    ///     新用户轮次「删除」历史思维链，字段消失才是删除，空串不是），对旧 deepseek-reasoner
    ///     致命（输入带 reasoning_content 字段即 400，空串也算带字段），对硅基流动等第三方
    ///     宿主无依据（工厂注释：回填要求仅适用于官方端点）。
    ///
    /// 契约副作用：直接修改 request.Messages 里 assistant 消息的 ReasoningContent 字段
    /// （OpenAiCompatibleChatClient 从 MEAI 还原出的副本，不污染 session）。
    /// </summary>
    public class DeepSeekReasoningResolver : IReasoningResolver
    {
        public void Apply(ChatRequest request, string effortLevel, ModelConfig config)
        {
            bool isReasoner = ProviderAdapter.IsReasoningModel(config.ModelId);
            bool thinkingEnabled = effortLevel == "max" || isReasoner;

            if (IsSiliconFlowHost(config))
            {
                // 硅基流动托管的 DeepSeek V3.x 用顶层 enable_thinking 布尔而非官方 thinking 字典
                // （R1 系忽略该参数，保持强制思考）。第三方宿主不做任何 reasoning_content 回填。
                request.EnableThinking = thinkingEnabled;
            }
            else if (thinkingEnabled)
            {
                request.Thinking = new System.Collections.Generic.Dictionary<string, object> { ["type"] = "enabled" };
                if (effortLevel == "max")
                    request.ReasoningEffort = "high";
            }
            else
            {
                request.Thinking = new System.Collections.Generic.Dictionary<string, object> { ["type"] = "disabled" };
            }

            // 官方端点 + 思考开启：assistant+tool_calls 缺 reasoning_content 字段 → 单空格占位
            //（V3.2 Thinking in Tool-Use 校验，覆盖所有轮次）。其余情况字段保持消失（= 删除语义）。
            if (thinkingEnabled && IsOfficialHost(config) && request.Messages != null)
            {
                foreach (var msg in request.Messages)
                {
                    if (msg.Role == "assistant" && msg.ReasoningContent == null
                        && msg.ToolCalls != null && msg.ToolCalls.Count > 0)
                    {
                        msg.ReasoningContent = " ";
                    }
                }
            }
        }

        /// <summary>硅基流动托管端点：其部署的 DeepSeek V3.x 用 enable_thinking 而非官方 thinking 字典。</summary>
        private static bool IsSiliconFlowHost(ModelConfig config)
        {
            return config != null && !string.IsNullOrEmpty(config.BaseUrl) &&
                config.BaseUrl.ToLowerInvariant().Contains("siliconflow.cn");
        }

        /// <summary>DeepSeek 官方端点：reasoning_content 回填/占位要求仅适用于官方 API（工厂注释实测）。</summary>
        private static bool IsOfficialHost(ModelConfig config)
        {
            return config != null && !string.IsNullOrEmpty(config.BaseUrl) &&
                config.BaseUrl.ToLowerInvariant().Contains("api.deepseek.com");
        }
    }
}

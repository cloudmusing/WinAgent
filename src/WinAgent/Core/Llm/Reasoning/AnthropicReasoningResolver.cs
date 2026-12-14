using System.Collections.Generic;
using WinAgent.Core.Configuration;

namespace WinAgent.Core.Llm.Reasoning
{
    /// <summary>
    /// Anthropic 思考档位映射（从 ProviderAdapter.PrepareRequest 行 83-98 提取）：
    ///   - effortLevel=="max" 时启用 extended thinking，budget_tokens=16000
    ///   - 非 medium 档位发 reasoning_effort（max→high）
    ///
    /// 注意：WinAgent 当前所有 Anthropic 端点都是 OpenAI 兼容代理，不是原生 Messages API。
    /// 这个 resolver 保持了与原 PrepareRequest 完全一致的字段注入。
    /// 未来接入原生 Anthropic API 时（阶段2 的 IChatClient），这里可以扩展为完整的 budget_tokens 档位表。
    /// </summary>
    public class AnthropicReasoningResolver : IReasoningResolver
    {
        public void Apply(ChatRequest request, string effortLevel, ModelConfig config)
        {
            // off：Anthropic 思考是 opt-in（默认关），不发任何参数即彻底禁思考。
            if (effortLevel == "off")
                return;

            if (effortLevel == "max")
            {
                int budget = 16000;
                request.Thinking = new Dictionary<string, object>
                {
                    ["type"] = "enabled",
                    ["budget_tokens"] = budget
                };
            }

            if (!string.IsNullOrEmpty(effortLevel) && effortLevel != "medium")
                request.ReasoningEffort = effortLevel == "max" ? "high" : effortLevel;
        }
    }
}

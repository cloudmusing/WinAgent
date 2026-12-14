using System.Collections.Generic;
using WinAgent.Core.Configuration;

namespace WinAgent.Core.Llm.Reasoning
{
    /// <summary>
    /// OpenAI 及大多数 OpenAI 兼容端点的思考档位映射：
    /// 只发 reasoning_effort 字符串，medium 不发（让模型用默认）。
    /// max 映射为 high（OpenAI 无 max 档）。
    /// off 为彻底禁思考：按 ThinkingParamRouter 检测端点家族路由到对应参数格式
    /// （GLM/Kimi/豆包/MiniMax→thinking 字典；Qwen/混元/硅基流动→enable_thinking；
    /// NIM/Nemotron→chat_template_kwargs；OpenRouter→reasoning 对象；其余→effort none）。
    /// 同一请求只发一种格式；端点拒收时由 OpenAiClient 400 回退兜底。
    /// </summary>
    public class OpenAiReasoningResolver : IReasoningResolver
    {
        public void Apply(ChatRequest request, string effortLevel, ModelConfig config)
        {
            if (effortLevel == "off")
            {
                switch (ThinkingParamRouter.Detect(config))
                {
                    case DisableThinkingParam.ThinkingDict:
                        request.Thinking = new Dictionary<string, object> { ["type"] = "disabled" };
                        break;
                    case DisableThinkingParam.EnableThinking:
                        request.EnableThinking = false;
                        break;
                    case DisableThinkingParam.ChatTemplateKwargs:
                        request.ChatTemplateKwargs = new Dictionary<string, object> { ["enable_thinking"] = false };
                        break;
                    case DisableThinkingParam.OpenRouterReasoning:
                        request.Reasoning = new Dictionary<string, object> { ["enabled"] = false };
                        break;
                    default:
                        request.ReasoningEffort = "none";
                        break;
                }
                return;
            }

            if (string.IsNullOrEmpty(effortLevel) || effortLevel == "medium")
                return;

            request.ReasoningEffort = effortLevel == "max" ? "high" : effortLevel;
        }
    }
}

using WinAgent.Core.Configuration;

namespace WinAgent.Core.Llm.Reasoning
{
    /// <summary>「关」档禁思考时发送的参数格式(2026-08 按各厂商官方文档核实)。</summary>
    internal enum DisableThinkingParam
    {
        /// <summary>reasoning_effort="none":OpenAI(GPT-5.1+)/Gemini 兼容层/Ollama 兼容层/未知端点默认。</summary>
        OpenAiEffort,
        /// <summary>thinking={"type":"disabled"}:智谱 GLM/DeepSeek 官方/Kimi/豆包(火山方舟)/MiniMax M3。</summary>
        ThinkingDict,
        /// <summary>enable_thinking=false:Qwen(百炼)/腾讯混元/硅基流动(含其托管的 DeepSeek V3.x)。</summary>
        EnableThinking,
        /// <summary>chat_template_kwargs={"enable_thinking":false}:NVIDIA NIM/vLLM 系(Nemotron)。</summary>
        ChatTemplateKwargs,
        /// <summary>reasoning={"enabled":false}:OpenRouter 专属。</summary>
        OpenRouterReasoning
    }

    /// <summary>
    /// 按端点特征判定「关」档应使用的禁思考参数格式。
    /// 判定顺序:host 优先于模型 ID——同一家模型在不同宿主参数格式不同
    /// (如 DeepSeek 官方用 thinking 字典,硅基流动托管的 V3.x 用 enable_thinking 布尔);
    /// Ollama 在 ID 家族之前判定(其兼容层只认 reasoning_effort,不透传 enable_thinking)。
    ///
    /// 无法禁思考的模型(DeepSeek-R1/GLM-5.3/Grok 4+/Kimi-K2-Thinking/Qwen 纯思考变体/MiniMax M2.x/
    /// Gemini 2.5 Pro 及 3 系):参数被静默忽略或报 400,由 OpenAiClient 的 400 剥参回退兜底。
    /// </summary>
    internal static class ThinkingParamRouter
    {
        public static DisableThinkingParam Detect(ModelConfig config)
        {
            if (config == null) return DisableThinkingParam.OpenAiEffort;
            var host = (config.BaseUrl ?? "").ToLowerInvariant();
            var id = (config.ModelId ?? "").ToLowerInvariant();

            // ── host 优先(托管/聚合平台会重写参数格式)──
            if (host.Contains("openrouter.ai")) return DisableThinkingParam.OpenRouterReasoning;
            if (host.Contains("integrate.api.nvidia.com")) return DisableThinkingParam.ChatTemplateKwargs;
            if (host.Contains("siliconflow.cn")) return DisableThinkingParam.EnableThinking;
            if (host.Contains("dashscope") || host.Contains("aliyuncs.com")) return DisableThinkingParam.EnableThinking;
            if (host.Contains("volces.com") || host.Contains("volcengine")) return DisableThinkingParam.ThinkingDict;
            if (host.Contains("bigmodel.cn")) return DisableThinkingParam.ThinkingDict;
            if (host.Contains("moonshot.ai") || host.Contains("moonshot.cn") || host.Contains("kimi.com"))
                return DisableThinkingParam.ThinkingDict;
            if (ProviderAdapter.IsOllama(config.BaseUrl)) return DisableThinkingParam.OpenAiEffort;

            // ── 模型 ID 家族(直连厂商或经聚合器透传时的兜底识别)──
            if (id.Contains("glm-") || id.Contains("doubao") || id.Contains("kimi") ||
                id.Contains("moonshot") || id.Contains("minimax") || id.Contains("abab") ||
                id.StartsWith("volcengine/"))
                return DisableThinkingParam.ThinkingDict;
            if (id.Contains("qwen") || id.Contains("hunyuan")) return DisableThinkingParam.EnableThinking;
            if (id.Contains("nemotron") || id.StartsWith("nvidia/")) return DisableThinkingParam.ChatTemplateKwargs;

            return DisableThinkingParam.OpenAiEffort;
        }
    }
}

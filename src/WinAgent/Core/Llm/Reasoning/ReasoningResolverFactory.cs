using WinAgent.Core.Configuration;

namespace WinAgent.Core.Llm.Reasoning
{
    /// <summary>
    /// 根据 ModelConfig 的特征（BaseUrl/ModelId）返回合适的 IReasoningResolver。
    /// 分发逻辑与原 ProviderAdapter.PrepareRequest 的 isDeepSeek/isAnthropic 判断一致。
    /// </summary>
    public static class ReasoningResolverFactory
    {
        public static IReasoningResolver Create(ModelConfig config)
        {
            if (config == null)
                return new OpenAiReasoningResolver();

            // ── host 优先于模型 ID 家族(聚合网关会重写参数格式,厂商私有字段不被透传)──
            // opencode zen 实测(2026-08-23, deepseek-v4-flash @ opencode.ai/zen/go/v1):
            // thinking 字典 / enable_thinking / reasoning 对象 / chat_template_kwargs 全被
            // 静默忽略,唯独 OpenAI 风格 reasoning_effort 有效(none 真正关思考,low/high 调量);
            // 多轮对话不带 reasoning_content 回填也 200(回填要求仅适用于 api.deepseek.com 官方)。
            // 故该宿主上的 DeepSeek 系走 OpenAI 解析器,不再发官方 thinking 字典。
            var host = (config.BaseUrl ?? "").ToLowerInvariant();
            if (host.Contains("opencode.ai"))
                return new OpenAiReasoningResolver();

            var isDeepSeek = !string.IsNullOrEmpty(config.ModelId) &&
                config.ModelId.ToLowerInvariant().Contains("deepseek");
            if (isDeepSeek)
                return new DeepSeekReasoningResolver();

            if (string.Equals(config.Protocol, "anthropic", System.StringComparison.OrdinalIgnoreCase)
                || ProviderAdapter.IsAnthropic(config.BaseUrl))
                return new AnthropicReasoningResolver();

            return new OpenAiReasoningResolver();
        }
    }
}

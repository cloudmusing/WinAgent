using System;
using System.Collections.Generic;
using WinAgent.Core.Configuration;

namespace WinAgent.Core.Llm
{
    public static class ProviderAdapter
    {
        public static bool IsReasoningModel(string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return false;
            var lower = modelId.ToLowerInvariant();
            return lower.Contains("reasoner")
                || lower.Contains("-r1")
                || lower.Contains("qwq")
                || lower.StartsWith("o1") || lower.StartsWith("o3") || lower.StartsWith("o4")
                || lower.Contains("thinking");
        }

        public static bool SupportsToolCalling(string modelId)
        {
            return true;
        }

        public static bool ShouldSendTemperature(string modelId)
        {
            return !IsReasoningModel(modelId);
        }

        public static ChatRequest PrepareRequest(ChatRequest request, ModelConfig modelConfig, string effortLevel = null)
        {
            var req = new ChatRequest
            {
                Model = modelConfig.ModelId,
                Messages = request.Messages,
                Stream = request.Stream,
                Tools = request.Tools
            };

            if (ShouldSendTemperature(modelConfig.ModelId))
                req.Temperature = modelConfig.Temperature;

            // 不发 max_tokens 给 API（设 null），让模型按自身能力自由输出。
            // CC/OpenCode 等工具也是这样做的——不限制输出长度，由 API/模型自己决定。
            // ChatRequest.MaxTokens 是 int? + WhenWritingNull，null 时 JSON 里不会出现 max_tokens 字段。
            req.MaxTokens = null;

            if (request.Stream && !IsOllama(modelConfig.BaseUrl))
                req.StreamOptions = new StreamOptions { IncludeUsage = true };

            // 思考档位由 IReasoningResolver 按 provider 分发注入，
            // 不再在此方法内硬编码 DeepSeek/Anthropic/OpenAI 三分支。
            var resolver = Reasoning.ReasoningResolverFactory.Create(modelConfig);
            resolver.Apply(req, effortLevel, modelConfig);

            return req;
        }

        public static bool IsOllama(string baseUrl)
        {
            return !string.IsNullOrEmpty(baseUrl)
                && (baseUrl.Contains("localhost:11434") || baseUrl.Contains("127.0.0.1:11434"));
        }

        public static bool IsAnthropic(string baseUrl)
        {
            if (string.IsNullOrEmpty(baseUrl)) return false;
            var lower = baseUrl.ToLowerInvariant();
            return lower.Contains("anthropic.com")
                || lower.Contains("api.anthropic");
        }

        public static bool IsContextLimitError(string errorMessage)
        {
            if (string.IsNullOrEmpty(errorMessage)) return false;
            var lower = errorMessage.ToLowerInvariant();
            return lower.Contains("maximum context length")
                || lower.Contains("too many tokens")
                || lower.Contains("context window")
                || lower.Contains("context_length_exceeded")
                || lower.Contains("token limit");
        }
    }
}

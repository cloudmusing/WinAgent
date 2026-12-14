using System;
using System.Collections.Generic;
using PiAi.Types;
using WinAgent.Core.Configuration;

namespace WinAgent.Core.Llm.PiAi
{
    /// <summary>
    /// ModelConfig → PiModel 转换（PiAiCs 集成阶段 B1）。
    ///
    /// Provider 传递原则：PiAiCs 的 DetectCompat 主要按 BaseUrl 关键字自动探测厂商兼容行为
    /// （max_tokens 字段名、thinking 格式等），provider id 用于 model.Id 前缀类判定
    /// （OpenRouter 的 anthropic/xxx 缓存标记）与语义正确性，识别不出给通用 id，
    /// compat 走默认 OpenAI 形态。
    /// </summary>
    internal static class PiAiModelFactory
    {
        // 中性 UA：PiAiCs 的 PiHttp 对空 UserAgent 回退 "PiAiCs/0.1"（全网唯一栈指纹，可归因到本产品族）。
        private const string NeutralUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

        /// <summary>
        /// 协议映射：openai-compatible → openai-completions（默认）；
        /// anthropic → anthropic-messages；responses → openai-responses。
        /// </summary>
        public static PiModel Create(ModelConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            var protocol = (config.Protocol ?? "openai-compatible").ToLowerInvariant();
            string api;
            switch (protocol)
            {
                case "anthropic":
                    api = KnownApi.AnthropicMessages;
                    break;
                case "responses":
                    api = KnownApi.OpenAiResponses;
                    break;
                default:
                    api = KnownApi.OpenAiCompletions;
                    break;
            }

            return new PiModel
            {
                Id = config.ModelId ?? "",
                Name = string.IsNullOrEmpty(config.Name) ? config.ModelId ?? "" : config.Name,
                Api = api,
                Provider = SniffProvider(config),
                // 输入模态声明（2026-10-05 图片实锤修复）：PiModel.Input 缺省 ["text"]，PiAiCs 的
                // TransformMessages.DowngradeUnsupportedImages 据此把图片块静默替换成
                // "(image omitted: model does not support images)" 占位——模型收不到像素、只见
                // 占位文本（GLM-5.3-Flash 实测支持视觉也被降级）。声明 image 让端点裁决：
                // 视觉端点正常收图；真不支持的端点显式报错（可见可诊断），好过静默丢图。
                Input = new List<string> { "text", "image" },
                // PiAiCs 两种形态都接受：自动补 /chat/completions、/v1/messages、/responses
                BaseUrl = config.BaseUrl ?? "",
                // 宽判：漏判会导致思考关不掉（ApplyThinkingFormat 在 model.Reasoning=false 时
                // 连禁思考参数都不发，默认思考的模型无法关闭）；多判最多被端点忽略，
                // 与老客户端「发了再说 + 400 剥参回退」的容错方向一致。
                Reasoning = IsReasoning(config),
                ContextWindow = config.GetContextWindow(config.ModelId) > 0
                    ? config.GetContextWindow(config.ModelId)
                    : 128000,
                // PiModel.MaxTokens 在 PiAiCs 语义里是「模型输出能力上限」（上游来自 models.dev
                // 模型目录的元数据，非用户预算）：Anthropic 路径 AdjustMaxTokensForThinking 用它
                // 钳制「请求值+思考预算」的合计。config.MaxTokens 是用户预算，直接塞入会把
                // 动态推导的请求值钳回旧配置（实测 budget_tokens 被压成 max-1024）——与请求侧
                // 用同一个动态下限，保证钳制链在「模型能力」口径下工作。
                MaxTokens = PiAiMapper.ResolveDynamicMaxTokens(config),
                // Cost 不填：预置无单价数据，Usage.Cost 全 0，不影响功能（文档 B1 允许）。
                UserAgent = NeutralUserAgent,
            };
        }

        /// <summary>
        /// 是否按思考模型对待：ProviderAdapter 的关键字表（reasoner/-r1/qwq/o1/o3/o4/thinking）
        /// 覆盖不了新模型（glm-5.1/deepseek-v4 等），用 EffortLevels 配置（UI 为思考模型生成的
        /// 档位字典）补判。
        /// </summary>
        private static bool IsReasoning(ModelConfig config)
        {
            if (ProviderAdapter.IsReasoningModel(config.ModelId)) return true;
            return config.EffortLevels != null
                && !string.IsNullOrEmpty(config.ModelId)
                && config.EffortLevels.ContainsKey(config.ModelId);
        }

        /// <summary>
        /// 从 BaseUrl/ModelId 嗅探 PiAiCs 的 provider id。与 OpenAiCompletionsApi.DetectCompat
        /// 的判定关键字保持同一套；识别不出返回 "custom"（compat 走默认 OpenAI 形态）。
        /// </summary>
        internal static string SniffProvider(ModelConfig config)
        {
            var url = (config.BaseUrl ?? "").ToLowerInvariant();
            var id = (config.ModelId ?? "").ToLowerInvariant();

            if (url.Contains("deepseek.com")) return "deepseek";
            if (url.Contains("api.z.ai") || url.Contains("open.bigmodel.cn")) return "zai";
            if (url.Contains("api.moonshot.")) return "moonshotai";
            if (url.Contains("openrouter.ai")) return "openrouter";
            if (url.Contains("api.together.ai") || url.Contains("api.together.xyz")) return "together";
            if (url.Contains("integrate.api.nvidia.com")) return "nvidia";
            if (url.Contains("api.ant-ling.com")) return "ant-ling";
            if (url.Contains("cerebras.ai")) return "cerebras";
            if (url.Contains("api.x.ai")) return "xai";
            if (url.Contains("api.anthropic.com") || url.Contains("anthropic.")) return "anthropic";
            if (url.Contains("api.openai.com")) return "openai";

            // 模型 ID 前缀（经聚合器透传时的兜底识别）
            if (id.StartsWith("anthropic/") || id.Contains("claude")) return "anthropic";
            if (id.StartsWith("openrouter/")) return "openrouter";
            if (id.Contains("deepseek")) return "deepseek";
            if (id.Contains("glm-")) return "zai";

            return "custom";
        }
    }
}

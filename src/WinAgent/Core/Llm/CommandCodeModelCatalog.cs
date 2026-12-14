using System;
using System.Collections.Generic;

namespace WinAgent.Core.Llm
{
    /// <summary>
    /// Command Code（cmdc）模型目录快照。
    ///
    /// cmdc 网关没有模型列表 API（--list-models 的数据是 CLI 打包内置的静态目录
    /// $L 对象字面量，随 CLI 版本发布、CLI 默认自动更新，2026-09-16 对 1.54.1 逆向确认）。
    /// 设计取舍：不做 cmdc 现场执行（插件用户未必装 Command Code），一律返回内置快照，
    /// 零外部依赖；目录漂移时以 cmdc --list-models 为准更新本表。OwnedBy 放家族名供 UI 分组。
    /// </summary>
    public static class CommandCodeModelCatalog
    {
        /// <summary>取模型列表：内置快照，零外部依赖。</summary>
        public static List<FetchedModel> Fetch()
        {
            return FetchEmbedded();
        }

        /// <summary>内置快照（cmdc 1.74.3，2026-10-06 同步；84 展示模型+决策模型 jev）。internal 供单测。</summary>
        internal static List<FetchedModel> FetchEmbedded()
        {
            var models = new List<FetchedModel>();
            void Add(string family, params string[] ids)
            {
                foreach (var id in ids)
                    models.Add(new FetchedModel { Id = id, OwnedBy = family });
            }

            Add("deepseek",
                "deepseek/deepseek-v4-pro",
                "deepseek/deepseek-v4-flash",
                "deepseek/deepseek-v4-flash-vision-exp",
                "deepseek/deepseek-v4-flash-fast",
                "deepseek/deepseek-v4.1-flash",
                "deepseek/deepseek-v4.1-flash-fast");
            Add("kimi",
                "moonshotai/Kimi-K3",
                "moonshotai/Kimi-K2.7-Code",
                "moonshotai/Kimi-K2.7-Code-Highspeed",
                "moonshotai/Kimi-K2.6",
                "moonshotai/Kimi-K2.5");
            Add("glm",
                "z-ai/glm-5.3-flash",
                "z-ai/glm-5.3-flashx",
                "zai-org/GLM-5.3",
                "zai-org/GLM-5.2",
                "zai-org/GLM-5.2-Fast",
                "zai-org/GLM-5.1",
                "zai-org/GLM-5");
            Add("minimax",
                "MiniMaxAI/MiniMax-M3",
                "MiniMaxAI/MiniMax-M2.7",
                "MiniMaxAI/MiniMax-M2.5");
            Add("mimo",
                "xiaomi/mimo-v2.6-pro",
                "xiaomi/mimo-v2.6-pro-ultraspeed",
                "xiaomi/mimo-v2.6-flash",
                "xiaomi/mimo-v2.5-pro",
                "xiaomi/mimo-v2.5");
            Add("qwen",
                "Qwen/Qwen3.8-Omni-Flash",
                "Qwen/Qwen3.8-Max-0902",
                "Qwen/Qwen3.8-Max",
                "Qwen/Qwen3.8-27B",
                "Qwen/Qwen3.8-Flash",
                "Qwen/Qwen3.7-Max",
                "Qwen/Qwen3.7-Plus",
                "Qwen/Qwen3.7-Flash",
                "Qwen/Qwen3.6-Max-Preview",
                "Qwen/Qwen3.6-Plus");
            Add("others",
                "meituan/LongCat-2.0",
                "stepfun/Step-5-Preview",
                "stepfun/Step-3.7-Flash",
                "stepfun/Step-3.5-Flash",
                "tencent/hy3-paid",
                "tencent/hy4-preview",
                "nvidia/nemotron-3-ultra-550b-a55b",
                "thinkingmachines/inkling",
                "thinkingmachines/inkling-small",
                "poolside/laguna-s-2.1-free",
                "inclusionai/ling-3.0-flash-sante:free",
                "inclusionai/ling-3.1-flash:free");
            Add("anthropic",
                "claude-sonnet-5-5",
                "claude-sonnet-5",
                "claude-sonnet-4-6",
                "claude-fable-5-1",
                "claude-fable-5",
                "claude-opus-5-5",
                "claude-opus-5",
                "claude-opus-4-8",
                "claude-opus-4-7",
                "claude-haiku-4-5-20251001");
            Add("openai",
                "gpt-6-astra",
                "gpt-6.1-sol",
                "gpt-6-sol",
                "gpt-6-luna",
                "gpt-5.6-sol",
                "gpt-5.6-terra",
                "gpt-5.6-luna",
                "gpt-5.5",
                "gpt-5.4",
                "gpt-5.3-codex",
                "gpt-5.4-mini");
            Add("google",
                "google/gemini-3.8-flash",
                "google/gemini-3.7-flash",
                "google/gemini-3.6-flash",
                "google/gemini-3.5-flash",
                "google/gemini-3.5-flash-lite",
                "google/gemini-3.1-flash-lite");
            Add("meta",
                "meta/muse-spark-1.3",
                "meta/muse-spark-1.3-contributor",
                "meta/muse-spark-1.2",
                "meta/muse-spark-1.2-contributor",
                "meta/muse-spark-1.1");
            Add("xai",
                "xai/grok-4.7",
                "xai/grok-4.6",
                "xai/grok-4.5");
            Add("sakana",
                "sakana/fugu-ultra");
            Add("decision",
                "typesafe/jev");

            return models;
        }
    }
}

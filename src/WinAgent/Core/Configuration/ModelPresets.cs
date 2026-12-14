using System.Collections.Generic;

namespace WinAgent.Core.Configuration
{
    public class ModelPresets
    {
        public class PresetModel
        {
            public string Id;
            public string DisplayName;
            public int ContextWindow;
        }

        public class Preset
        {
            public string Id;
            public string GroupKey;
            public string DisplayName;
            public string Provider;
            public string ModelId;
            public string BaseUrl;
            public string BaseUrlPlaceholder;
            public string Description;
            public int ContextWindow;
            public int MaxTokens;
            public double Temperature;
            public PresetModel[] ModelCatalog;
            /// <summary>API 协议：openai-compatible（默认）/ anthropic / responses。决定 ChatClientFactory 分发。</summary>
            public string Protocol = "openai-compatible";
        }

        private static PresetModel Model(string id, string displayName, int contextWindow)
        {
            return new PresetModel
            {
                Id = id,
                DisplayName = displayName,
                ContextWindow = contextWindow
            };
        }

        private static Preset PresetOf(
            string id,
            string groupKey,
            string displayName,
            string provider,
            string baseUrl,
            string modelId,
            int contextWindow,
            int maxTokens,
            double temperature,
            string description,
            params PresetModel[] modelCatalog)
        {
            return new Preset
            {
                Id = id,
                GroupKey = groupKey,
                DisplayName = displayName,
                Provider = provider,
                ModelId = modelId,
                BaseUrl = baseUrl,
                BaseUrlPlaceholder = baseUrl,
                Description = description,
                ContextWindow = contextWindow,
                MaxTokens = maxTokens,
                Temperature = temperature,
                ModelCatalog = modelCatalog != null && modelCatalog.Length > 0
                    ? modelCatalog
                    : new[] { Model(modelId, modelId, contextWindow) }
            };
        }

        public static readonly Preset[] All = new Preset[]
        {
            PresetOf("openai-official", "openai-official", "OpenAI Official", "openai", "https://api.openai.com/v1", "gpt-5.5", 200000, 16384, 0.3, "OpenAI official Codex-compatible endpoint",
                Model("gpt-5.5", "GPT-5.5", 200000),
                Model("gpt-5.5-mini", "GPT-5.5 Mini", 200000),
                Model("gpt-5.4", "GPT-5.4", 128000),
                Model("gpt-4o", "GPT-4o", 128000)),
            new Preset
            {
                Id = "openai-responses",
                GroupKey = "openai-responses",
                DisplayName = "OpenAI Responses",
                Provider = "openai",
                ModelId = "gpt-5",
                BaseUrl = "https://api.openai.com/v1",
                BaseUrlPlaceholder = "https://api.openai.com/v1",
                Description = "OpenAI Responses API（联网搜索）",
                ContextWindow = 200000,
                MaxTokens = 16384,
                Temperature = 0.3,
                Protocol = "responses",
                ModelCatalog = new[]
                {
                    Model("gpt-5", "GPT-5", 200000),
                    Model("gpt-5-mini", "GPT-5 Mini", 200000)
                }
            },
            PresetOf("shengsuanyun", "shengsuanyun", "Shengsuanyun", "openai", "https://router.shengsuanyun.com/api/v1", "openai/gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("patewayai", "patewayai", "PatewayAI", "openai", "https://api.pateway.ai/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("volcengine-agentplan", "volcengine-agentplan", "Volcengine Agentplan", "openai", "https://ark.cn-beijing.volces.com/api/coding/v3", "ark-code-latest", 256000, 32768, 0.3, "cc-switch Codex preset",
                Model("ark-code-latest", "Ark Code Latest", 256000)),
            PresetOf("byteplus", "byteplus", "BytePlus", "openai", "https://ark.ap-southeast.bytepluses.com/api/coding/v3", "ark-code-latest", 256000, 32768, 0.3, "cc-switch Codex preset",
                Model("ark-code-latest", "Ark Code Latest", 256000)),
            PresetOf("doubaoseed", "doubaoseed", "DouBaoSeed", "openai", "https://ark.cn-beijing.volces.com/api/v3", "doubao-seed-2-0-code-preview-latest", 256000, 32768, 0.3, "cc-switch Codex preset",
                Model("doubao-seed-2-0-code-preview-latest", "Doubao Seed Code Preview", 256000)),
            PresetOf("ccsub", "ccsub", "CCSub", "openai", "https://www.ccsub.net/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("unity2", "unity2", "Unity2.ai", "openai", "https://api.unity2.ai", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("azure-openai", "azure-openai", "Azure OpenAI", "openai", "https://YOUR_RESOURCE_NAME.openai.azure.com/openai", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("deepseek", "deepseek", "DeepSeek", "openai", "https://api.deepseek.com", "deepseek-v4-flash", 1000000, 128000, 1.0, "cc-switch Codex preset",
                Model("deepseek-v4-flash", "DeepSeek V4 Flash", 1000000),
                Model("deepseek-v4-pro", "DeepSeek V4 Pro", 1000000)),
            PresetOf("zhipu-glm", "zhipu-glm", "Zhipu GLM", "openai", "https://open.bigmodel.cn/api/coding/paas/v4", "glm-5.1", 200000, 32768, 0.3, "cc-switch Codex preset",
                Model("glm-5.1", "GLM-5.1", 200000)),
            PresetOf("zhipu-glm-en", "zhipu-glm-en", "Zhipu GLM en", "openai", "https://api.z.ai/api/coding/paas/v4", "glm-5.1", 200000, 32768, 0.3, "cc-switch Codex preset",
                Model("glm-5.1", "GLM-5.1", 200000)),
            PresetOf("qianfan-coding", "qianfan-coding", "Baidu Qianfan Coding Plan", "openai", "https://qianfan.baidubce.com/v2/coding", "qianfan-code-latest", 131072, 32768, 0.3, "cc-switch Codex preset",
                Model("qianfan-code-latest", "Qianfan Code Latest", 131072)),
            PresetOf("bailian", "bailian", "Bailian", "openai", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen3-coder-plus", 1000000, 32768, 0.3, "cc-switch Codex preset",
                Model("qwen3-coder-plus", "Qwen3 Coder Plus", 1000000),
                Model("qwen3-max", "Qwen3 Max", 262144)),
            PresetOf("kimi", "kimi", "Kimi", "openai", "https://api.moonshot.cn/v1", "kimi-k2.7-code", 262144, 262144, 0.3, "cc-switch Codex preset",
                Model("kimi-k2.7-code", "Kimi K2.7 Code", 262144)),
            PresetOf("kimi-coding", "kimi-coding", "Kimi For Coding", "openai", "https://api.kimi.com/coding/v1", "kimi-for-coding", 262144, 262144, 0.3, "cc-switch Codex preset",
                Model("kimi-for-coding", "Kimi For Coding", 262144)),
            PresetOf("stepfun", "stepfun", "StepFun", "openai", "https://api.stepfun.com/step_plan/v1", "step-3.5-flash-2603", 262144, 32768, 0.3, "cc-switch Codex preset",
                Model("step-3.5-flash-2603", "Step 3.5 Flash 2603", 262144),
                Model("step-3.5-flash", "Step 3.5 Flash", 262144)),
            PresetOf("stepfun-en", "stepfun-en", "StepFun en", "openai", "https://api.stepfun.ai/step_plan/v1", "step-3.5-flash-2603", 262144, 32768, 0.3, "cc-switch Codex preset",
                Model("step-3.5-flash-2603", "Step 3.5 Flash 2603", 262144),
                Model("step-3.5-flash", "Step 3.5 Flash", 262144)),
            PresetOf("modelscope", "modelscope", "ModelScope", "openai", "https://api-inference.modelscope.cn/v1", "ZhipuAI/GLM-5.1", 200000, 32768, 0.3, "cc-switch Codex preset",
                Model("ZhipuAI/GLM-5.1", "ZhipuAI / GLM-5.1", 200000)),
            PresetOf("longcat", "longcat", "Longcat", "openai", "https://api.longcat.chat/openai/v1", "LongCat-Flash-Chat", 262144, 32768, 0.3, "cc-switch Codex preset",
                Model("LongCat-Flash-Chat", "LongCat Flash Chat", 262144)),
            PresetOf("minimax", "minimax", "MiniMax", "openai", "https://api.minimaxi.com/v1", "MiniMax-M2.7", 200000, 32768, 0.3, "cc-switch Codex preset",
                Model("MiniMax-M2.7", "MiniMax M2.7", 200000)),
            PresetOf("minimax-en", "minimax-en", "MiniMax en", "openai", "https://api.minimax.io/v1", "MiniMax-M2.7", 200000, 32768, 0.3, "cc-switch Codex preset",
                Model("MiniMax-M2.7", "MiniMax M2.7", 200000)),
            PresetOf("bailing", "bailing", "BaiLing", "openai", "https://api.tbox.cn/api/llm/v1", "Ling-2.5-1T", 131072, 32768, 0.3, "cc-switch Codex preset",
                Model("Ling-2.5-1T", "Ling-2.5-1T", 131072)),
            PresetOf("xiaomi-mimo", "xiaomi-mimo", "Xiaomi MiMo", "openai", "https://api.xiaomimimo.com/v1", "mimo-v2.5-pro", 1048576, 32768, 0.3, "cc-switch Codex preset",
                Model("mimo-v2.5-pro", "MiMo V2.5 Pro", 1048576)),
            PresetOf("xiaomi-mimo-token", "xiaomi-mimo-token", "Xiaomi MiMo Token Plan (China)", "openai", "https://token-plan-cn.xiaomimimo.com/v1", "mimo-v2.5-pro", 1048576, 32768, 0.3, "cc-switch Codex preset",
                Model("mimo-v2.5-pro", "MiMo V2.5 Pro", 1048576)),
            PresetOf("siliconflow", "siliconflow", "SiliconFlow", "openai", "https://api.siliconflow.cn/v1", "Pro/MiniMaxAI/MiniMax-M2.7", 200000, 32768, 0.3, "cc-switch Codex preset",
                Model("Pro/MiniMaxAI/MiniMax-M2.7", "Pro / MiniMax M2.7", 200000)),
            PresetOf("siliconflow-en", "siliconflow-en", "SiliconFlow en", "openai", "https://api.siliconflow.com/v1", "MiniMaxAI/MiniMax-M2.7", 200000, 32768, 0.3, "cc-switch Codex preset",
                Model("MiniMaxAI/MiniMax-M2.7", "MiniMax M2.7", 200000)),
            PresetOf("novita", "novita", "Novita AI", "openai", "https://api.novita.ai/openai/v1", "zai-org/glm-5.1", 202800, 32768, 0.3, "cc-switch Codex preset",
                Model("zai-org/glm-5.1", "GLM-5.1", 202800)),
            PresetOf("nvidia", "nvidia", "Nvidia", "openai", "https://integrate.api.nvidia.com/v1", "moonshotai/kimi-k2.5", 262144, 32768, 0.3, "cc-switch Codex preset",
                Model("moonshotai/kimi-k2.5", "Kimi K2.5", 262144)),
            PresetOf("aihubmix", "aihubmix", "AiHubMix", "openai", "https://aihubmix.com/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("cherryin", "cherryin", "CherryIN", "openai", "https://open.cherryin.net/v1", "openai/gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("dmxapi", "dmxapi", "DMXAPI", "openai", "https://www.dmxapi.cn/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("packycode", "packycode", "PackyCode", "openai", "https://www.packyapi.com/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("apikey-fun", "apikey-fun", "APIKEY.FUN", "openai", "https://api.apikey.fun/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("apinebula", "apinebula", "APINebula", "openai", "https://apinebula.com/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("atlascloud", "atlascloud", "AtlasCloud", "openai", "https://api.atlascloud.ai/v1", "zai-org/glm-5.1", 200000, 32768, 0.3, "cc-switch Codex preset",
                Model("zai-org/glm-5.1", "GLM 5.1", 200000)),
            PresetOf("sudocode", "sudocode", "SudoCode", "openai", "https://sudocode.us/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("claudecn", "claudecn", "ClaudeCN", "openai", "https://claudecn.top/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("runapi", "runapi", "RunAPI", "openai", "https://runapi.co/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("relaxycode", "relaxycode", "RelaxyCode", "openai", "https://www.relaxycode.com/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("cubence", "cubence", "Cubence", "openai", "https://api.cubence.com/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("aigocode", "aigocode", "AIGoCode", "openai", "https://api.aigocode.com", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("rightcode", "rightcode", "RightCode", "openai", "https://right.codes/codex/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("aicodemirror", "aicodemirror", "AICodeMirror", "openai", "https://api.aicodemirror.com/api/codex/backend-api/codex", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("crazyrouter", "crazyrouter", "CrazyRouter", "openai", "https://cn.crazyrouter.com/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("sssaicode", "sssaicode", "SSSAiCode", "openai", "https://node-hk.sssaicodeapi.com/api/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("compshare", "compshare", "Compshare", "openai", "https://api.modelverse.cn/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("compshare-coding", "compshare-coding", "Compshare Coding Plan", "openai", "https://cp.compshare.cn/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("micu", "micu", "Micu", "openai", "https://www.micuapi.ai/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("ctok", "ctok", "CTok.ai", "openai", "https://api.ctok.ai/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("eflowcode", "eflowcode", "E-FlowCode", "openai", "https://e-flowcode.cc/v1", "gpt-5.5", 1000000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("pipellm", "pipellm", "PIPELLM", "openai", "https://cc-api.pipellm.ai/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("openrouter", "openrouter", "OpenRouter", "openai", "https://openrouter.ai/api/v1", "gpt-5.5", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("therouter", "therouter", "TheRouter", "openai", "https://api.therouter.ai/v1", "openai/gpt-5.3-codex", 200000, 16384, 0.3, "cc-switch Codex preset"),
            PresetOf("ollama", "ollama", "Local Ollama", "openai", "http://localhost:11434/v1", "", 8192, 4096, 0.3, "Local Ollama"),
            PresetOf("custom", "custom", "Custom", "openai", "", "", 32768, 4096, 0.3, "Custom provider")
        };
    }
}

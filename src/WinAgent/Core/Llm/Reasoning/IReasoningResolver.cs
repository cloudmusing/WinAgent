using WinAgent.Core.Configuration;

namespace WinAgent.Core.Llm.Reasoning
{
    /// <summary>
    /// 统一的思考档位解析器：把用户的 effortLevel（minimal/low/medium/high/max）
    /// 映射为特定 provider 的请求字段（reasoning_effort / thinking.type / thinking.budget_tokens 等）。
    ///
    /// 借鉴 LiveAgent thinkingLevels.ts 的设计：每 provider 独立映射，不在通用请求构造里硬编码三分支。
    ///
    /// 实现注意（契约）：
    ///   Apply 方法可能直接修改 request.Messages 里的对象（如 DeepSeek 的 reasoning_content 回填）。
    ///   这是有意的副作用，调用方保证传入的 request 可变。
    /// </summary>
    public interface IReasoningResolver
    {
        /// <param name="request">待修改的请求对象（已组装好基础字段）</param>
        /// <param name="effortLevel">用户的思考档位：null / "low" / "medium" / "high" / "max"</param>
        /// <param name="config">模型配置（含 ModelId、BaseUrl 等，用于判断模型族）</param>
        void Apply(ChatRequest request, string effortLevel, ModelConfig config);
    }
}

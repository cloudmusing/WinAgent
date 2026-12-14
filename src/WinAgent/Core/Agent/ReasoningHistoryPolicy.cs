using System.Collections.Generic;
using WinAgent.Core.Llm;

namespace WinAgent.Core.Agent
{
    /// <summary>
    /// 思考链（ReasoningContent）历史管理策略（断流治理批次 A）。
    ///
    /// 规则（Auto 模式）：
    ///   - 当前用户轮次锚点（AgentLoop.Run 的 AddUserMessage 返回实例，引用相等判定）
    ///     【之后】加入的 assistant：保留思考链。DeepSeek V3.2「Thinking in Tool-Use」
    ///     要求工具循环内回传思考（缺失 400），Anthropic 同理；且循环内历史逐字节稳定，
    ///     prompt 前缀缓存持续命中。
    ///   - 锚点【之前】的 assistant（跨用户轮次历史）：剥掉思考链（置 null=删字段语义）。
    ///     收益是请求体积/上下文预算——GLM 类思考块巨大，KeepAll 每轮请求背全部历史思考
    ///     持续膨胀，断流概率与重试成本随之上升；DeepSeek V3.2 官方本就要求新用户轮次
    ///     删除之前的思维链；旧 deepseek-reasoner 输入带该字段即 400，删字段是唯一安全形态。
    ///
    /// 边界为何用锚点而非「最后一条 role=user 消息」：ToolLoopDetector 的 nudge 注入
    /// （AgentLoop 工具循环中途以 user 角色插入）与 AutoCompact 逐出真实 user 消息后
    /// 摘要对成为边界，都会把边界推歪——前者会把当前工具循环剥掉直接触发 DeepSeek 400。
    /// 锚点按引用判定：锚点被 compaction 逐出（找不到）→ 什么都不剥（保留窗口本就
    /// 全是当前轮次，语义正确）；nudge 在锚点之后 → 自动归当前轮。
    ///
    /// 纯函数：被剥的消息浅拷贝新实例（session 列表元素是共享实例，原地改会永久污染
    /// 内存会话状态——切回 KeepAll/落库行为不可复现）；保留分支传原引用（下游只读）。
    /// 剥只发生在请求构建层，session 持久化与 CalcMessageChars 估算不受影响
    /// （token 估算仍按含思考计，压缩会偏早触发——保守方向，可接受）。
    ///
    /// 与 DeepSeekReasoningResolver 的职责边界：本策略管「内容剥/留」（请求构建前），
    /// resolver 管「线上字段形状」（MEAI 往返后、序列化前，如官方 host 的 " " 占位）。
    /// 注意 MEAI 往返不对称："" 会被 IsNullOrEmpty 丢弃变回 null，" " 能存活——
    /// 所以占位必须在 resolver 层做，策略层的剥必须是 null 而非空串。
    /// </summary>
    internal static class ReasoningHistoryPolicy
    {
        /// <summary>
        /// 对发给 LLM 的消息列表应用思考链策略，返回处理后的列表。
        /// mode："auto"=锚点前剥/后保（默认）；"keepall"=全保留（现状逃生舱，仅冻结策略层，
        /// resolver 的字段形状修正不受此开关影响）。
        /// </summary>
        public static List<ChatMessage> Apply(List<ChatMessage> messages, ChatMessage turnAnchor, string mode)
        {
            if (messages == null || messages.Count == 0) return messages;
            if (mode != null && mode.ToLowerInvariant() == "keepall") return messages;
            if (turnAnchor == null) return messages;   // 锚点缺失（被 compaction 逐出）→ 全保留

            // 前置检查：锚点在不在列表里（compaction 可能已把它连同旧消息删掉）。
            // 引用相等而非内容比较——nudge/摘要等 user 消息内容可能巧合相同。
            bool anchorFound = false;
            foreach (var m in messages)
                if (ReferenceEquals(m, turnAnchor)) { anchorFound = true; break; }
            if (!anchorFound) return messages;

            var result = new List<ChatMessage>(messages.Count);
            foreach (var m in messages)
            {
                if (ReferenceEquals(m, turnAnchor))
                {
                    // 锚点之后（含锚点自身，user 消息无思考链）原样放行。
                    result.Add(m);
                    for (int i = result.Count; i < messages.Count; i++) result.Add(messages[i]);
                    return result;
                }

                if (m.Role == "assistant" && !string.IsNullOrEmpty(m.ReasoningContent))
                {
                    // 锚点前的 assistant：剥思考链（浅拷贝，不污染 session 共享实例）。
                    result.Add(new ChatMessage
                    {
                        Role = m.Role,
                        Content = m.Content,
                        ReasoningContent = null,
                        ReasoningForUi = m.ReasoningForUi,
                        ToolCalls = m.ToolCalls,
                        ToolCallId = m.ToolCallId,
                        Name = m.Name,
                        ContentForUi = m.ContentForUi,
                        AliasMapJson = m.AliasMapJson
                    });
                }
                else
                {
                    result.Add(m);
                }
            }
            return result;
        }
    }
}

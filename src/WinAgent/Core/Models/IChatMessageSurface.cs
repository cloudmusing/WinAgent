using System;
using System.Collections.Generic;

namespace WinAgent.Core.Models
{
    public interface IChatMessageSurface
    {
        event Action<string> LinkClicked;

        // ── Input bar events (WPF renderer) ──
        event Action<string> SendRequested;
        event Action StopRequested;
        event Action<bool> InputExpandedChanged;
        event Action NewChatRequested;
        event Action HistoryRequested;
        event Action VbeToggleRequested;
        event Action SettingsRequested;
        event Action ModelMenuRequested;

        IReadOnlyList<MessageItem> Messages { get; }

        void AddMessage(MessageItem msg);
        void AppendStreamingChar(string chunk);
        /// <summary>
        /// 标记一次新的 LLM 流式响应轮开始。Agent 工具循环中每次请求都会调用；
        /// UI 用它限定“同轮内交错 reasoning/content 复用同一思考卡”，跨工具轮不合并。
        /// </summary>
        void BeginStreamingResponseRound();
        /// <summary>Mark whether the last (assistant) message is currently
        /// streaming — used to show a typing indicator before any text arrives.</summary>
        void SetLastStreaming(bool streaming);
        void AppendThinking(string chunk);
        /// <summary>
        /// 清空最后一条(assistant)消息本轮已累积的流式正文与思考内容，回到"等待首个 token"状态。
        /// 用于流被中途断开、即将重试时，丢弃半截内容避免重试成功后 UI 重复。
        /// </summary>
        void ResetLastStreamingContent();
        /// <summary>
        /// 用完整正文强制校正最后一条(assistant)消息当前 Text 块的内容。
        /// 流式 token 是逐字投递的，若模型在同一响应中交替输出 content 与 tool_calls delta，
        /// 或流被中途断开，实时投递的正文可能与最终 message.Content 不一致。
        /// 在 tool 卡片追加前调用此方法，确保卡片前的正文是完整的，不会被卡片从中间切开。
        /// </summary>
        void SetLastTextContent(string fullContent);
        /// <summary>
        /// 用完整思考内容强制校正最后一条(assistant)消息当前 Thinking 块；无则创建。
        /// 加密模式下 onReasoning 走本方法（SYN_N 增量还原后需全量覆盖，还原会改写前文），
        /// 语义与 <see cref="SetLastTextContent"/> 对称。
        /// </summary>
        void SetLastThinkingContent(string fullContent);
        void AppendTimelineTool(string name, string arguments = null);
        void UpdateLastTimelineToolProgress(string progress);
        /// <summary>
        /// 方案三（2026-09-14）：子智能体运行事件 → 最后一条消息中 depute 工具卡的嵌套实时时间线。
        /// 子过程只进卡片内部渲染，不进主时间线顶层、不落库。
        /// </summary>
        void UpdateSubAgentTimeline(Agent.SubAgentEvent evt);
        void UpdateLastTimelineTool(string result, bool isError);
        void FlushPendingRender();
        void FinalizeLastMessage();
        void ClearMessages();
        void ScrollToEnd();
        /// <summary>
        /// 用户主动发送消息时调用：无条件重新启用"跟随底部"并立即排一次滚动。
        /// 与 <see cref="ScrollToEnd"/> 的区别在于后者受 _shouldFollowTail 门控
        /// (尊重"用户上滚阅读时不被打断");而发送消息是明确的"我要看新回复"信号,
        /// 应强制回到贴底状态,使用户消息及后续 AI 回复立即可见,无需手动拖滚动条。
        /// </summary>
        void EnsureFollowTail();
        MessageItem GetLastMessage();
        void SetMessages(List<MessageItem> messages);
        void RefreshAppearance();

        // ── Input bar control methods (WPF renderer) ──
        void SetRunning(bool running);
        void FocusInput();
        void SetPlaceholder(string text);
        void SetModelName(string name, string tierColorHex);
        void SetVbeSuppression(bool enabled);
    }
}

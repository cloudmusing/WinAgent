using System;
using System.Collections.Generic;
using System.Linq;
using WinAgent.Core.Llm;
using WinAgent.Core.Services;

namespace WinAgent.Core.Agent
{
    public class AgentSession
    {
        private readonly List<ChatMessage> _messages = new List<ChatMessage>();
        private readonly int _contextWindow;
        private readonly int _maxTokens;
        private readonly int _preserveRecent;
        private double _charsPerToken = 3.0; // Initial estimate, will be calibrated
        private int _cumulativeInputTokens;

        public IReadOnlyList<ChatMessage> Messages => _messages;
        public string SystemPrompt { get; private set; }

        // 注：LABEL↔真实值 的隐私映射状态已迁移到 PrivacyPipeline（per-conversation）。
        //     AgentSession 回归“对话历史 + token 估算 + 压缩”职责，不再持有隐私状态。

        public AgentSession(int contextWindow, int maxTokens, int preserveRecent = 6)
        {
            _contextWindow = contextWindow;
            _maxTokens = maxTokens;
            _preserveRecent = preserveRecent;
        }

        public void SetSystemPrompt(string prompt)
        {
            SystemPrompt = prompt;
        }

        /// <summary>
        /// 返回本条消息实例，作为「当前用户轮次锚点」供 ReasoningHistoryPolicy 使用
        /// （锚点之前加入的 assistant 剥思考链、之后保留）。见 ReasoningHistoryPolicy。
        /// </summary>
        public ChatMessage AddUserMessage(string content)
        {
            var msg = new ChatMessage { Role = "user", Content = content };
            _messages.Add(msg);
            return msg;
        }

        public void AddAssistantMessage(string content, List<ToolCall> toolCalls = null, string reasoningContent = null)
        {
            var msg = new ChatMessage { Role = "assistant", Content = content ?? "" };
            if (!string.IsNullOrEmpty(reasoningContent))
                msg.ReasoningContent = reasoningContent;
            if (toolCalls != null && toolCalls.Count > 0)
                msg.ToolCalls = toolCalls;
            _messages.Add(msg);
        }

        public void AddToolResult(string toolCallId, string result, bool isError = false)
        {
            var content = isError ? $"[ERROR] {result}" : result;
            _messages.Add(new ChatMessage
            {
                Role = "tool",
                ToolCallId = toolCallId,
                Content = content
            });
        }

        /// <summary>
        /// Get messages ready for LLM, with truncation if needed.
        /// System prompt is prepended as the first message (role=system) on every call,
        /// so it is always sent to the LLM and reflects the latest context.
        ///
        /// ★ 历史消息保持完整 (2026-07-20 缓存考量):
        /// 之前试过"剔除历史 READ 工具结果"防止 LLM 复用过期快照, 但 OpenAI/Anthropic 的 prompt
        /// caching 是精确前缀匹配——修改/删除历史任何消息都会让 hash 变化, 整个缓存失效, 成本上升。
        /// 且剔除会破坏 tool_call/tool_result 配对, 出现连续 user 消息中间无 assistant, 语义断裂。
        /// 正确做法 (对齐 Claude Code): 不碰消息历史, 改在最新 user message 尾部追加实时指标 +
        /// 过期提醒 (见 AgentLoop.BuildLiveContextSuffix), LLM 看到指标变化自然重查。这是纯追加,
        /// 前缀逐字节稳定, 缓存保留。
        /// </summary>
        public List<ChatMessage> GetMessagesForLlm()
        {
            TruncateIfNeeded();
            var result = new List<ChatMessage>(_messages.Count + 1);
            if (!string.IsNullOrEmpty(SystemPrompt))
                result.Add(new ChatMessage { Role = "system", Content = SystemPrompt });
            result.AddRange(_messages);
            return result;
        }

        /// <summary>
        /// Calibrate chars-per-token ratio based on actual usage from response.
        /// </summary>
        public void CalibrateFromUsage(int promptTokens)
        {
            if (promptTokens <= 0) return;
            var totalChars = (SystemPrompt?.Length ?? 0) + _messages.Sum(CalcMessageChars);
            var estimated = totalChars / (double)promptTokens;
            if (estimated > 0.5 && estimated < 20)
                _charsPerToken = _charsPerToken * 0.7 + estimated * 0.3; // Smooth update
        }

        private void TruncateIfNeeded()
        {
            var estimatedTokens = EstimateTokens();
            var safetyMargin = 1000;
            // P1-4:小上下文模型(如 ollama 8192)的 budget 会变负数(_contextWindow - _maxTokens - 1000 < 0),
            // 导致每次都走紧急截断。钳制到 _contextWindow/4,保证至少保留 1/4 上下文,避免历史被清空。
            var budget = Math.Max(_contextWindow - _maxTokens - safetyMargin, _contextWindow / 4);

            if (estimatedTokens <= budget) return;

            AppLogger.Info($"Truncating messages: estimated {estimatedTokens} tokens, budget {budget}");

            // ID-associated truncation: remove tool_calls + their results together.
            // The system prompt is stored separately in SystemPrompt, so message index 0
            // is the oldest conversation message (not a system message).
            int minimumMessages = Math.Max(_preserveRecent, 1);
            while (_messages.Count > minimumMessages && EstimateTokens() > budget)
            {
                int removeEnd = 0;
                var msg = _messages[removeEnd];

                // If this is an assistant message with tool_calls, collect IDs
                var orphanedIds = new HashSet<string>();
                if (msg.ToolCalls != null)
                {
                    foreach (var tc in msg.ToolCalls)
                        orphanedIds.Add(tc.Id);
                }

                // Remove the message
                _messages.RemoveAt(removeEnd);

                // Remove following tool results that match orphaned IDs
                while (removeEnd < _messages.Count &&
                       _messages[removeEnd].Role == "tool" &&
                       orphanedIds.Contains(_messages[removeEnd].ToolCallId))
                {
                    _messages.RemoveAt(removeEnd);
                }

                // Also remove any consecutive assistant+tool blocks
                while (removeEnd < _messages.Count && _messages[removeEnd].Role == "tool")
                {
                    _messages.RemoveAt(removeEnd);
                }
            }

            // 紧急截断(结构感知,2026-09-14 失忆事故复盘):
            // 旧实现"保留最后2条 + 删开头孤儿 tool"在工具循环中段必然清空会话——截断总发生
            // 在 tool 结果刚追加、下次 LLM 调用前,尾部恰好是 tool 结果,保留的2条成为孤儿
            // (其 assistant tool_calls 刚被删),孤儿清理把最后2条也删光 → 请求只剩 system,
            // 模型当新会话回开场白。新规则见 EmergencyTruncateToValidSuffix:保留结构合法
            // 后缀,至少保住最近一条非 tool 消息,绝不清零。
            if (EstimateTokens() > budget && _messages.Count > 0)
            {
                EmergencyTruncateToValidSuffix(budget);
            }
        }

        /// <summary>
        /// 紧急截断:从尾部向前扩张"结构合法后缀"。合法性 = 起点非 tool 消息(起点落在
        /// tool 上即孤儿,OpenAI 协议 400);跨连续 tool 块时连同其父 assistant 一起纳入,
        /// tool_call/tool_result 配对在后缀内天然完整(后缀连续到末尾)。预算内尽量多保留;
        /// 无论预算多紧,至少保留最近一条非 tool 消息——宁可请求在端点报上下文超限
        /// (显性失败,可诊断可重试),不静默清空历史丢用户任务。
        /// </summary>
        private void EmergencyTruncateToValidSuffix(int budget)
        {
            // 保底起点:自尾向前第一条非 tool 消息(通常是当前轮的 assistant)。
            int start = _messages.Count - 1;
            while (start >= 0 && _messages[start].Role == "tool")
                start--;
            if (start < 0)
            {
                // 全列表皆 tool:正常流程不可达(首条必是 user),留给 LoadHistory 的 SanitizeOrphans 职责域。
                AppLogger.Warn("[EmergencyTruncate] 全部消息均为 tool,跳过紧急截断");
                return;
            }

            // 向前扩张:每步纳入一条(遇 tool 块回溯到其父 assistant),超预算即停。
            while (start > 0)
            {
                int cand = start - 1;
                if (_messages[cand].Role == "tool")
                {
                    while (cand >= 0 && _messages[cand].Role == "tool")
                        cand--;
                    if (cand < 0) break;
                }
                if (EstimateTokensFrom(cand) > budget)
                    break;
                start = cand;
            }

            if (start > 0)
            {
                AppLogger.Warn($"[EmergencyTruncate] 保留尾部 {_messages.Count - start} 条(起点角色={_messages[start].Role}),删除前 {start} 条");
                _messages.RemoveRange(0, start);
            }

            if (EstimateTokens() > budget)
                AppLogger.Warn($"[EmergencyTruncate] 截断后仍超预算(estimated {EstimateTokens()} > budget {budget}),请求可能在端点侧报上下文超限");
        }

        /// <summary>估算 [startIndex..] 后缀 + 系统提示词的 token 数(紧急截断扩张步用)。</summary>
        private int EstimateTokensFrom(int startIndex)
        {
            var chars = SystemPrompt?.Length ?? 0;
            for (int i = startIndex; i < _messages.Count; i++)
                chars += CalcMessageChars(_messages[i]);
            return (int)(chars / _charsPerToken);
        }

        private int EstimateTokens()
        {
            var totalChars = (SystemPrompt?.Length ?? 0) + _messages.Sum(CalcMessageChars);
            return (int)(totalChars / _charsPerToken);
        }

        /// <summary>
        /// 估算单条消息的字符数，包括 Content、ReasoningContent 和 ToolCall.Arguments。
        /// ToolCall.Arguments 在巨型参数（如 codepoints 数组）下可达上万字符，
        /// 不能漏算，否则 token 估算严重偏低导致 compaction 永不触发。
        /// </summary>
        private static int CalcMessageChars(ChatMessage m)
        {
            var chars = (m.Content?.Length ?? 0) + 50;
            if (!string.IsNullOrEmpty(m.ReasoningContent))
                chars += m.ReasoningContent.Length;
            if (m.ToolCalls != null)
            {
                foreach (var tc in m.ToolCalls)
                {
                    if (tc?.Function?.Arguments != null)
                        chars += tc.Function.Arguments.Length + 30;
                }
            }
            return chars;
        }

        public void Clear()
        {
            _messages.Clear();
            _cumulativeInputTokens = 0;
        }

        /// <summary>
        /// 悬空 tool_call 的合成结果文案。必须为 const 逐字节稳定：同形态历史重载后
        /// 合成内容一致，不破坏 prompt 前缀缓存；同时告知模型结果未知可重发。
        /// 不用 "[ERROR]" 前缀——那是框架级错误的标记体系（IsToolFailureResult），
        /// 「中断未知」语义上不是工具执行失败。
        /// </summary>
        internal const string InterruptedToolResult = "[中断] 该调用未执行完成，结果未知；如需结果请重新调用";

        /// <summary>
        /// 全列表双向孤儿修复（仅 LoadHistory 调用，会话加载时跑一次）：
        /// - assistant 带 tool_calls 且缺配对 tool 结果（进程在工具执行期退出/取消）→
        ///   在该 assistant 邻接 tool 块内【原位】合成 InterruptedToolResult 结果。
        ///   OpenAI 协议要求 tool_calls 全配对，否则重载后首个请求 400 整条会话报废。
        /// - 反向孤儿（tool 消息无前置 assistant tool_calls，含旧 RepairOrphanToolCalls
        ///   追加到列表尾部的存量污染行）→ 删除。
        /// 配对按邻接判定（assistant 紧随的连续 tool 块），非全列表 id 匹配——
        /// 悬空之后还有后续轮次消息时，尾部追加不合法，必须原位。
        /// 只清内存视图，不改数据库（失败现场留痕可审计）。
        /// </summary>
        public void SanitizeOrphans()
        {
            for (int i = 0; i < _messages.Count;)
            {
                var m = _messages[i];
                if (m.Role == "assistant" && m.ToolCalls != null && m.ToolCalls.Count > 0)
                {
                    var ids = new HashSet<string>();
                    foreach (var tc in m.ToolCalls)
                        if (!string.IsNullOrEmpty(tc.Id)) ids.Add(tc.Id);

                    // 扫描紧随的连续 tool 块：命中且未答过的计入 answered；
                    // 不命中（反向孤儿/同 id 重复）删除。
                    int j = i + 1;
                    var answered = new HashSet<string>();
                    while (j < _messages.Count && _messages[j].Role == "tool")
                    {
                        var t = _messages[j];
                        if (!string.IsNullOrEmpty(t.ToolCallId) && ids.Contains(t.ToolCallId)
                            && !answered.Contains(t.ToolCallId))
                        {
                            answered.Add(t.ToolCallId);
                            j++;
                        }
                        else
                        {
                            _messages.RemoveAt(j);
                        }
                    }

                    // 未配对的 id 按 ToolCalls 原顺序原位插入 tool 块末尾（位置 j）。
                    foreach (var tc in m.ToolCalls)
                    {
                        if (string.IsNullOrEmpty(tc.Id) || answered.Contains(tc.Id)) continue;
                        _messages.Insert(j, new ChatMessage
                        {
                            Role = "tool",
                            ToolCallId = tc.Id,
                            Name = tc.Function?.Name,
                            Content = InterruptedToolResult
                        });
                        j++;
                    }
                    i = j;
                }
                else if (m.Role == "tool")
                {
                    // 无前置 assistant tool_calls 的反向孤儿（悬空在列表头/被旧 repair 污染的错位行）。
                    _messages.RemoveAt(i);
                }
                else
                {
                    i++;
                }
            }
        }

        /// <summary>
        /// 删除窗口开头的孤儿 tool 消息（delete-only，绝不合成）。
        /// 供截断路径善后：assistant 是截断自己删掉的，孤儿 tool 该删；若合成会把
        /// 刚为省 budget 删掉的 tool 消息加回来，且干扰截断循环的收敛。
        /// </summary>
        private void RemoveLeadingOrphanTools()
        {
            while (_messages.Count > 0 && _messages[0].Role == "tool")
                _messages.RemoveAt(0);
        }

        public void LoadHistory(List<ChatMessage> history)
        {
            foreach (var msg in history)
                _messages.Add(msg);
            // 持久化历史可能以悬空 tool_calls 结尾（进程在工具执行期退出/用户取消后
            // 中断又续聊——旧 RepairOrphanToolCalls 追加在尾部的行也是孤儿形态）。
            // 不修复则重载后首个请求被端点 400，整条会话报废。
            SanitizeOrphans();
        }

        /// <summary>
        /// Record actual input tokens from API response for auto-compaction threshold tracking.
        /// </summary>
        public void RecordInputTokens(int inputTokens)
        {
            if (inputTokens > 0)
                _cumulativeInputTokens = inputTokens;
        }

        /// <summary>
        /// Auto-compaction: when approaching context limit, summarize older messages
        /// instead of silently truncating. Uses the same budget as TruncateIfNeeded.
        /// Returns true if compaction was performed.
        /// </summary>
        public bool AutoCompactIfOverBudget()
        {
            return AutoCompactIfOverBudget(out _, out _);
        }

        /// <summary>
        /// 同上，外露压缩事实（轨迹事件用，2026-09-24 dsh 复刻）：
        /// summaryText=注入内存会话的摘要全文；removedCount=被移除的历史消息条数。
        /// </summary>
        public bool AutoCompactIfOverBudget(out string summaryText, out int removedCount)
        {
            summaryText = null;
            removedCount = 0;
            var estimatedTokens = EstimateTokens();
            // P1-4:与 TruncateIfNeeded 一致,钳制负数 budget 到 _contextWindow/4。
            var budget = Math.Max(_contextWindow - _maxTokens - 1000, _contextWindow / 4);

            if (estimatedTokens < budget) return false;
            int minimumMessages = Math.Max(_preserveRecent, 1);
            if (_messages.Count <= minimumMessages + 1) return false;

            var removed = _messages.Count - minimumMessages;

            // Build a summary of removed messages
            var summary = new System.Text.StringBuilder();
            summary.AppendLine("[Auto-compaction summary of earlier conversation:]");

            // Preserve user messages in summary for context
            // 2026-10-02 P2 修复：原条件误用 out 参数 removedCount（:372 刚置 0，真值 :425 在
            // 循环后才赋），循环恒假——"User asked" 摘要行是死代码。removed（:381）此刻已算好，
            // 且消息删除（:400-401 从头删）发生在本循环之后，索引语义正确。
            for (int i = 0; i < removed; i++)
            {
                var m = _messages[i];
                if (m.Role == "user" && !string.IsNullOrEmpty(m.Content))
                {
                    var preview = m.Content.Length > 200 ? m.Content.Substring(0, 200) + "..." : m.Content;
                    summary.AppendLine($"- User asked: {preview}");
                }
            }
            summary.AppendLine("[End of compaction summary. Continue from recent messages below.]");

            // Remove old messages and keep the requested recent conversation window.
            while (_messages.Count > minimumMessages)
                _messages.RemoveAt(0);

                // P0-1:丢弃保留窗口开头可能残留的孤儿 tool 消息。
                // 截断边界可能恰好落在 assistant(tool_calls) 之后,其 tool_result 被保留,但 tool_calls
                // 被删 → tool 消息无对应 tool_calls(孤儿)。OpenAI API 要求 tool_result 紧随 tool_use,
                // 孤儿 tool 会导致 400。删除开头的孤儿 tool(与紧急截断共用 RemoveLeadingOrphanTools)。
                RemoveLeadingOrphanTools();

            // SystemPrompt is stored separately; insert the summary before retained
            // conversation messages so it is sent immediately after the system message.
            _messages.Insert(0, new ChatMessage
            {
                Role = "user",
                Content = summary.ToString()
            });
            _messages.Insert(1, new ChatMessage
            {
                Role = "assistant",
                Content = "[Noted. I have the context from the summary above and will continue.]"
            });

            _cumulativeInputTokens = 0;
            AppLogger.Info($"Auto-compaction: removed {removed} messages, budget={budget}, was using {estimatedTokens} tokens");
            summaryText = summary.ToString();
            removedCount = removed;
            return true;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 会话全文 → Markdown（聊天面板右键「复制对话/导出对话」，2026-10-27，
    /// 参考 源工程 ChatPane.BuildChatMarkdown 同款模板：## User / ## Assistant /
    /// ### Tool + Arguments/Result 代码块）。
    /// 工具结果全文导出不再二次截断（2026-10-28：旧 500 字截断把排障证据切没——拿导出
    /// 去复盘只见 "... (truncated)"；落库内容本已过隐私管道 256KB/2000 行上限，导出层
    /// 无需再设预算，剪贴板/文件吃得下）。
    /// 差异适配：本仓 assistant content 是 blocks JSON——经 StoredMessage.ToChatMessage()
    /// 解析出正文与 tool_use（源工程 直接输出裸 JSON 文本；本仓解析后导出纯正文）。
    /// thinking 块不导出（复制对话面向人读，思考过程不进文本）；stats/todo 块
    /// ToChatMessage 无 case 自然跳过。老格式（非 blocks content / ToolCallsJson）走
    /// ToChatMessage 既有回退天然兼容。
    /// 脱敏不在本层：落库已过 CredentialRedactor，调用方复制/导出时幂等再过一次
    /// （覆盖存量未脱敏旧行，对齐 源工程 CopyChat 口径）。
    /// </summary>
    public static class ChatMarkdownBuilder
    {
        /// <summary>构建会话 Markdown。空会话（null/空列表）返回 ""（调用方静默不动作）。</summary>
        public static string Build(List<StoredMessage> messages)
        {
            if (messages == null || messages.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var m in messages)
            {
                if (m.Role == "user")
                {
                    sb.AppendLine("## User");
                    sb.AppendLine();
                    // 存量老行可能带 \uXXXX 字面转义（显示路径 UnescapeJsonUnicode 同款还原）
                    sb.AppendLine(HistoryMessageBuilder.UnescapeJsonUnicode(m.Content ?? ""));
                    sb.AppendLine();
                }
                else if (m.Role == "assistant")
                {
                    var cm = m.ToChatMessage();
                    if (!string.IsNullOrEmpty(cm.Content))
                    {
                        sb.AppendLine("## Assistant");
                        sb.AppendLine();
                        sb.AppendLine(HistoryMessageBuilder.UnescapeJsonUnicode(cm.Content));
                        sb.AppendLine();
                    }
                    AppendToolCalls(sb, cm.ToolCalls, messages);
                }
                // tool 行不单独输出：已在配对的 ### Tool 节里给 Result（源工程 同款）
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>assistant 的 tool_use 块 → ### Tool 节（Arguments + 配对的 Result）。</summary>
        private static void AppendToolCalls(StringBuilder sb, List<WinAgent.Core.Llm.ToolCall> toolCalls,
            List<StoredMessage> messages)
        {
            if (toolCalls == null || toolCalls.Count == 0) return;
            foreach (var tc in toolCalls)
            {
                sb.AppendLine("### Tool: `" + (tc.Function?.Name ?? "unknown") + "`");
                sb.AppendLine();
                var args = tc.Function?.Arguments;
                if (!string.IsNullOrEmpty(args))
                {
                    sb.AppendLine("**Arguments:**");
                    sb.AppendLine("```json");
                    // 参数保持合法 JSON 展示：只解 \uXXXX 不动 \n \" 等结构性转义
                    sb.AppendLine(HistoryMessageBuilder.UnescapeToolArgsForDisplay(args));
                    sb.AppendLine("```");
                    sb.AppendLine();
                }
                var result = messages.FirstOrDefault(x => x.Role == "tool" && x.ToolCallId == tc.Id);
                if (result != null)
                {
                    sb.AppendLine("**Result:** " + (result.IsError ? "❌ Error" : "✅ OK"));
                    sb.AppendLine("```");
                    // 全文导出——落库内容已过隐私管道上限，此处截断只会伪造"工具没给全"的假象
                    sb.AppendLine(HistoryMessageBuilder.UnescapeJsonUnicode(result.Content ?? ""));
                    sb.AppendLine("```");
                    sb.AppendLine();
                }
            }
        }
    }
}

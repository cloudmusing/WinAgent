using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinAgent.Core.Agent;
using WinAgent.Core.Llm;
using WinAgent.Core.Models;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 历史会话 → 聊天渲染模型的共享转换器（Tab化 T2，2026-09-24 抽取）。
    /// 此前内联在 ChatPane.OnLoadConversation（约 180 行）——会话管理窗的"会话"Tab
    /// 只读回放需要同一转换，抽到 Core 单源共用；ChatPane 改调本类（行为不变）。
    /// ConfigStore/Lang 依赖参数化：ExpandThinkingHistory/ExpandToolHistory/Culture 由调用方传入。
    /// </summary>
    public static class HistoryMessageBuilder
    {
        /// <summary>转换选项（ChatPane 侧由 ConfigStore/Lang 组装；会话管理窗由宿主 DTO 传入）。</summary>
        public sealed class Options
        {
            /// <summary>thinking 仅 always 展开历史（auto=加载折叠）。</summary>
            public bool ExpandThinkingHistory;
            /// <summary>tool 仅 expanded 展开历史（auto=完成态=折叠）。</summary>
            public bool ExpandToolHistory;
            /// <summary>工具显示名解析文化（zh-CN/en，ToolDisplayResolver 词典）。</summary>
            public string Culture = "zh-CN";
        }

        /// <summary>转换结果：渲染项 + 最近一轮 stats（供状态条恢复，可选消费）。</summary>
        public sealed class Result
        {
            public List<MessageItem> Items;
            public string LastStatsLine;
            public TurnStats LastStatsTurn;
        }

        public const string NOMERGE_STAMP = "2026-09-30-nomerge";
        public static Result Build(List<StoredMessage> messages, Options opt, string assistantModelId = null)
        {
            var r = new Result { Items = new List<MessageItem>(messages?.Count ?? 0) };
            if (messages == null || messages.Count == 0) return r;
            MessageItem currentAssistant = null;
            var toolResultsById = messages
                .Where(m => m.Role == "tool" && !string.IsNullOrEmpty(m.ToolCallId))
                .GroupBy(m => m.ToolCallId)
                .ToDictionary(g => g.Key, g => g.Last());

            foreach (var msg in messages)
            {
                if (msg.Role == "user")
                {
                    r.Items.Add(new MessageItem
                    {
                        Role = MessageRole.User,
                        RawMarkdown = msg.Content ?? "",
                        ModelName = null,
                        Timestamp = msg.CreatedAt ?? DateTime.Now,
                        // 折叠展开标准机制（2026-11-04）：附件展示元数据重建（坏 JSON 容错为空——回放不因脏数据失败）
                        Attachments = ParseAttachments(msg.Attachments)
                    });
                }
                else if (msg.Role == "assistant")
                {
                    var content = msg.Content ?? "";
                    if (content.StartsWith("["))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(content);
                            var tl = new List<TimelineBlock>();
                            var sbText = new StringBuilder();
                            var toolCalls = new List<ToolCallItem>();
                            var toolCallArgsById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            try
                            {
                                var storedCalls = msg.ToChatMessage().ToolCalls;
                                if (storedCalls != null)
                                {
                                    foreach (var storedCall in storedCalls)
                                    {
                                        if (storedCall?.Id != null)
                                            toolCallArgsById[storedCall.Id] = storedCall.Function?.Arguments;
                                    }
                                }
                            }
                            catch { }
                            foreach (var el in doc.RootElement.EnumerateArray())
                            {
                                var type = el.GetProperty("type").GetString();
                                switch (type)
                                {
                                    case "thinking":
                                        tl.Add(new TimelineBlock { Type = TimelineBlockType.Thinking, ThinkingContent = el.GetProperty("thinking").GetString() ?? "", ThinkingExpanded = opt.ExpandThinkingHistory });
                                        break;
                                    case "text":
                                        var txt = el.GetProperty("text").GetString() ?? "";
                                        tl.Add(new TimelineBlock { Type = TimelineBlockType.Text, TextContent = txt });
                                        sbText.Append(txt);
                                        break;
                                    case "stats":
                                        // 运行统计行（stats 块，仅 run 的最终 assistant 消息携带）：
                                        // metrics 优先（当前语言重排），text 兜底；旧版本代码未知 type 静默跳过。
                                        r.LastStatsLine = el.GetProperty("text").GetString();
                                        if (el.TryGetProperty("metrics", out var metricsEl))
                                        {
                                            try { r.LastStatsTurn = JsonSerializer.Deserialize<TurnStats>(metricsEl.GetRawText(), ConversationJson.BlocksJsonOptions); }
                                            catch { r.LastStatsTurn = null; }
                                        }
                                        // 会话统计 P1：回放与 live 同源——stats 块重建为 Stats 时间线块
                                        //（metrics 用当前语言重排，旧会话无 metrics 兜底持久化 text）。
                                        var st = r.LastStatsTurn;
                                        tl.Add(new TimelineBlock
                                        {
                                            Type = TimelineBlockType.Stats,
                                            StatsText = st != null ? RunMetricsText.Final(st, StatsLabels(opt.Culture)) : r.LastStatsLine,
                                            StatsMetrics = st
                                        });
                                        break;
                                    case "todo":
                                        // todo_write 清单块（P2）：items 重建为 Todo 时间线块。
                                        // 容错：items 缺失/空 → 跳过（不产生空卡）。
                                        if (el.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
                                        {
                                            var todos = new List<TodoItem>();
                                            foreach (var it in itemsEl.EnumerateArray())
                                            {
                                                if (!it.TryGetProperty("content", out var cEl)) continue;
                                                todos.Add(new TodoItem
                                                {
                                                    Content = cEl.GetString() ?? "",
                                                    Status = it.TryGetProperty("status", out var sEl) ? sEl.GetString() : "pending"
                                                });
                                            }
                                            if (todos.Count > 0)
                                                tl.Add(new TimelineBlock { Type = TimelineBlockType.Todo, TodoItems = todos });
                                        }
                                        break;
                                    case "tool_use":
                                        var toolId = el.GetProperty("id").GetString() ?? "";
                                        var toolName = el.GetProperty("name").GetString() ?? "";
                                        string toolArgs = null;
                                        if (!toolCallArgsById.TryGetValue(toolId, out toolArgs) &&
                                            el.TryGetProperty("input", out var inputEl))
                                        {
                                            // 2026-10-03 修复：落库的 input 是"字符串化的 JSON"（双编码）——
                                            // GetRawText 会拿到带引号转义的外壳（"\"{\\\"path\\\"...}\""），
                                            // 下游严格解析得到字符串而非对象 → 文件编辑卡"查看改动"拿不到
                                            // oldString/newString/content → 空 diff。字符串元素取内层文本；
                                            // 对象元素（新落库形态）维持 GetRawText。
                                            toolArgs = inputEl.ValueKind == System.Text.Json.JsonValueKind.String
                                                ? inputEl.GetString()
                                                : inputEl.GetRawText();
                                        }
                                        // 旧会话参数含 \uXXXX 转义（MeaiMapper 默认编码器时期落盘），显示前还原
                                        toolArgs = UnescapeToolArgsForDisplay(toolArgs);
                                        toolResultsById.TryGetValue(toolId, out var toolResult);
                                        string tStatus = toolResult?.IsError == true ? "error" : "ok";
                                        string tBody = UnescapeJsonUnicode(toolResult?.Content ?? "");
                                        tl.Add(new TimelineBlock
                                        {
                                            Type = TimelineBlockType.Tool,
                                            ToolName = toolName,
                                            ToolCallId = toolId,
                                            ToolDisplayName = ToolDisplayResolver.ResolveToolTitle(toolName, opt.Culture),
                                            ToolArguments = toolArgs,
                                            ToolStatus = tStatus,
                                            ToolResult = tBody,
                                            ToolExpanded = opt.ExpandToolHistory
                                        });
                                        toolCalls.Add(new ToolCallItem
                                        {
                                            Name = toolName,
                                            DisplayName = ToolDisplayResolver.ResolveToolTitle(toolName, opt.Culture),
                                            Arguments = toolArgs,
                                            Status = tStatus,
                                            ResultBody = tBody,
                                            Expanded = opt.ExpandToolHistory
                                        });
                                        break;
                                }
                            }
                            // 相邻同名工具调用不再合并（2026-09-30 用户定稿：不显示 ×N，各次独立成卡）
                            currentAssistant = new MessageItem
                            {
                                Role = MessageRole.Assistant,
                                RawMarkdown = sbText.ToString(),
                                ModelName = assistantModelId,
                                Timestamp = msg.CreatedAt ?? DateTime.Now,
                                Timeline = tl,
                                ToolCalls = toolCalls
                            };
                        }
                        catch
                        {
                            currentAssistant = new MessageItem
                            {
                                Role = MessageRole.Assistant,
                                RawMarkdown = content,
                                ModelName = assistantModelId,
                                Timestamp = msg.CreatedAt ?? DateTime.Now,
                                ThinkingContent = msg.ReasoningContent
                            };
                        }
                    }
                    else
                    {
                        // Legacy plain text
                        currentAssistant = new MessageItem
                        {
                            Role = MessageRole.Assistant,
                            RawMarkdown = content,
                            ModelName = assistantModelId,
                            Timestamp = msg.CreatedAt ?? DateTime.Now
                        };
                    }

                    r.Items.Add(currentAssistant);
                }
            }

            // Merge consecutive Assistant messages so they render as one timeline
            var merged = new List<MessageItem>();
            MessageItem prev = null;
            foreach (var item in r.Items)
            {
                if (prev != null && prev.Role == MessageRole.Assistant && item.Role == MessageRole.Assistant)
                {
                    int prevLen = (prev.RawMarkdown ?? "").Length;
                    prev.RawMarkdown = (prev.RawMarkdown ?? "") + (item.RawMarkdown ?? "");
                    if (prev.Timeline != null && item.Timeline != null)
                        prev.Timeline.AddRange(item.Timeline);
                    if (item.ToolCalls != null && item.ToolCalls.Count > 0)
                    {
                        if (prev.ToolCalls == null) prev.ToolCalls = new List<ToolCallItem>();
                        foreach (var tc in item.ToolCalls)
                        {
                            tc.MarkdownOffset += prevLen; // adjust offset for merged text
                            prev.ToolCalls.Add(tc);
                        }
                    }
                    prev.MeasuredSize = System.Drawing.Size.Empty;
                    prev.CachedLayout = null;
                    prev.CachedBlocks = null;
                    prev.LayoutDirty = true;
                }
                else
                {
                    merged.Add(item);
                    prev = item;
                }
            }
            r.Items = merged;
            return r;
        }

        /// <summary>attachments 列 JSON → 附件展示元数据列表（折叠展开标准机制 2026-11-04）；
        /// 空/坏 JSON 容错 null——回放不因脏数据失败。</summary>
        private static List<MessageAttachment> ParseAttachments(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonSerializer.Deserialize<List<MessageAttachment>>(json, ConversationJson.BlocksJsonOptions);
            }
            catch { return null; }
        }

        // ── 显示前转义还原（随 T2 自 ChatPane 迁移，行为逐字节等价）──

        /// <summary>统计行标签集（跟随回放 culture；非中文返回 null 走 RunMetricsLabels 默认英文）。</summary>
        private static RunMetricsLabels StatsLabels(string culture)
        {
            if (!string.IsNullOrEmpty(culture) && culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                return new RunMetricsLabels
                {
                    Ttft = "TTFT", Avg = "平均", Tools = "工具", Think = "思考", Llm = "LLM",
                    Miss = "未命中", Hit = "命中", Out = "输出", Total = "总Token", Prep = "准备",
                    SecUnit = "秒", MinUnit = "分", Duration = "耗时", Rate = "命中率"
                };
            }
            return null;
        }

        private static readonly Regex UnicodeEscapeRegex = new Regex(
            @"\\u(D[89ABab][0-9A-Fa-f]{2})\\u(D[CFcf][0-9A-Fa-f]{2})" +
            @"|\\u([0-9A-Fa-f]{4})" +
            @"|\\([nrtbf""\\])",
            RegexOptions.Compiled);

        private static readonly Regex ToolArgsUnicodeEscapeRegex = new Regex(
            @"(?<!\\)\\u(D[89ABab][0-9A-Fa-f]{2})\\u(D[CFcf][0-9A-Fa-f]{2})" +
            @"|(?<!\\)\\u([0-9A-Fa-f]{4})",
            RegexOptions.Compiled);

        /// <summary>
        /// 结果/思考文本显示前解码：\uXXXX（含代理对）与常见转义(\n \t \r \b \f \" \\)，
        /// 复制/导出显示真实字符与换行而非字面两字符序列。无转义时 no-op。
        /// </summary>
        public static string UnescapeJsonUnicode(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("\\", StringComparison.Ordinal) < 0)
                return text;
            return UnicodeEscapeRegex.Replace(text, m =>
            {
                if (m.Groups[1].Success && m.Groups[2].Success)
                {
                    int hi = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    int lo = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    int codepoint = 0x10000 + ((hi - 0xD800) << 10) + (lo - 0xDC00);
                    try { return char.ConvertFromUtf32(codepoint); }
                    catch { return m.Value; }
                }
                if (m.Groups[3].Success)
                {
                    if (int.TryParse(m.Groups[3].Value, NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out int code)
                        && (code < 0xD800 || code > 0xDFFF))
                    {
                        try { return char.ConvertFromUtf32(code); }
                        catch { return m.Value; }
                    }
                    return m.Value;
                }
                if (m.Groups[4].Success)
                {
                    switch (m.Groups[4].Value)
                    {
                        case "n": return "\n";
                        case "t": return "\t";
                        case "r": return "\r";
                        case "b": return "\b";
                        case "f": return "\f";
                        case "\"": return "\"";
                        case "\\": return "\\";
                    }
                }
                return m.Value;
            });
        }

        /// <summary>
        /// 工具参数显示前的 \uXXXX 解码：与 UnescapeJsonUnicode 的区别是不动
        /// \n \" \\ 等结构性转义，保证参数块展示/ToolTip 里仍是合法 JSON。
        /// </summary>
        public static string UnescapeToolArgsForDisplay(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("\\", StringComparison.Ordinal) < 0)
                return text;
            return ToolArgsUnicodeEscapeRegex.Replace(text, m =>
            {
                if (m.Groups[1].Success && m.Groups[2].Success)
                {
                    int hi = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    int lo = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    int codepoint = 0x10000 + ((hi - 0xD800) << 10) + (lo - 0xDC00);
                    try { return char.ConvertFromUtf32(codepoint); }
                    catch { return m.Value; }
                }
                if (m.Groups[3].Success)
                {
                    if (int.TryParse(m.Groups[3].Value, NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out int code)
                        && (code < 0xD800 || code > 0xDFFF))
                    {
                        try { return char.ConvertFromUtf32(code); }
                        catch { return m.Value; }
                    }
                }
                return m.Value;
            });
        }
    }
}

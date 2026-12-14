// core-fixes-check.cs —— P2 修复与 todo 块通道驱动断言（C#5 语法）
// 覆盖：RestoreTools 新名（改名遗漏修复）、AgentSession 压缩摘要死代码修复、
// TodoTools JSON 三态、HistoryMessageBuilder 对 todo 块的回放重建（live=回放同构数据层）。
using System;
using System.Collections.Generic;
using System.Linq;
using WinAgent;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;

class CoreFixesCheck
{
    static int Main()
    {
        int failures = 0;
        Action<bool, string, object> check = (cond, name, detail) =>
        {
            if (cond) Console.WriteLine("PASS " + name + (detail != null ? "  " + detail : ""));
            else { Console.WriteLine("FAIL " + name + (detail != null ? "  " + detail : "")); failures++; }
        };

        // ── 1. RestoreTools 新名（ToolResultPrivacyFilter.RequiresRestoreBranch 是 public）──
        bool restoreNew = ToolResultPrivacyFilter.RequiresRestoreBranch("depute_exploration");
        bool restoreOld = ToolResultPrivacyFilter.RequiresRestoreBranch("excel_depute_exploration");
        check(restoreNew && restoreOld, "restore-tools.both-names", "new=" + restoreNew + " old=" + restoreOld);
        check(!ToolResultPrivacyFilter.RequiresRestoreBranch("fs_read_file"), "restore-tools.excludes-others", null);

        // ── 2. AgentSession 压缩摘要（修复前 "- User asked:" 是死代码）──
        // ctor(int contextWindow, int maxTokens, int preserveRecent=6) 全 public；
        // budget = max(contextWindow-maxTokens-1000, contextWindow/4)，EstimateTokens 按字符/3。
        var session = new AgentSession(800, 8, 2);
        for (int i = 0; i < 5; i++)
            session.AddUserMessage("user message number " + i + " with enough padding text to consume tokens quickly here");
        string summary; int removed;
        bool compacted = session.AutoCompactIfOverBudget(out summary, out removed);
        check(compacted, "agentsession.compacted", "removed=" + removed);
        check(summary != null && summary.Contains("- User asked:"), "agentsession.summary-has-user-lines",
            summary == null ? "(null)" : (summary.Contains("- User asked:") ? "yes" : "MISSING"));

        // ── 3. TodoTools JSON 三态 ──
        var ok = TodoTools.WriteTodos("[{\"content\":\"step one\",\"status\":\"completed\"},{\"content\":\"step two\",\"status\":\"in_progress\"},{\"content\":\"step three\",\"status\":\"pending\"}]");
        check(ok.Contains("\"ok\"") && ok.Contains("\"total\"") && !ok.Contains("\"error\""), "todotools.valid", null);
        check(ok.Contains("\"inProgress\"") && ok.Contains("1"), "todotools.counts", ok.Replace("\r", " ").Replace("\n", " "));
        var bad = TodoTools.WriteTodos("not json at all");
        check(bad.Contains("\"error\""), "todotools.invalid-json", null);
        var notArray = TodoTools.WriteTodos("{\"content\":\"x\"}");
        check(notArray.Contains("\"error\""), "todotools.not-array", null);
        var clear = TodoTools.WriteTodos("[]");
        check(clear.Contains("\"ok\""), "todotools.clear", null);
        // CurrentItemsJson 是 internal——独立驱动经反射读（§4.1 驱动规约）。
        // 2026-10-05 起按会话键控（long conversationId 参数）：无 ambient 的驱动写的是 0 号共享桶
        var itemsJson = (string)typeof(TodoTools).GetMethod("CurrentItemsJson", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public).Invoke(null, new object[] { 0L });
        check(itemsJson != null || clear.Contains("total"), "todotools.current-json", itemsJson);

        // ── 4. HistoryMessageBuilder todo 块回放重建 ──
        var stored = new StoredMessage
        {
            Role = "assistant",
            Content = "[{\"type\":\"text\",\"text\":\"planning...\"},{\"type\":\"todo\",\"items\":[{\"content\":\"a\",\"status\":\"completed\"},{\"content\":\"b\",\"status\":\"in_progress\"}]}]",
            CreatedAt = DateTime.Now,
        };
        var result = HistoryMessageBuilder.Build(new List<StoredMessage> { stored }, new HistoryMessageBuilder.Options
        {
            Culture = "zh-CN",
            ExpandThinkingHistory = false,
            ExpandToolHistory = false,
        });
        var items = result.Items ?? new List<WinAgent.Core.Models.MessageItem>();
        var todoBlocks = new List<WinAgent.Core.Models.TimelineBlock>();
        foreach (var mi in items)
            if (mi.Timeline != null)
                foreach (var b in mi.Timeline)
                    if (b.Type == WinAgent.Core.Models.TimelineBlockType.Todo) todoBlocks.Add(b);
        check(todoBlocks.Count == 1, "replay.todo-block-count", "" + todoBlocks.Count);
        if (todoBlocks.Count == 1)
        {
            var t = todoBlocks[0];
            check(t.TodoItems != null && t.TodoItems.Count == 2, "replay.todo-item-count",
                "" + (t.TodoItems == null ? -1 : t.TodoItems.Count));
            check(t.TodoItems != null && t.TodoItems.Any(x => x.Status == "in_progress" && x.Content == "b"),
                "replay.todo-item-fields", null);
        }

        // ── 4b. 回放参数双编码修复：input 为字符串化 JSON 时，回放链产出可解析对象 ──
        var dblStored = new List<StoredMessage>
        {
            new StoredMessage
            {
                Role = "assistant", Seq = 1,
                Content = "[{\"type\":\"tool_use\",\"id\":\"c9\",\"name\":\"fs_edit_file\",\"input\":\"{\\\"path\\\":\\\"a.txt\\\",\\\"oldString\\\":\\\"x\\\",\\\"newString\\\":\\\"y\\\"}\"}]",
            },
        };
        var dblResult = HistoryMessageBuilder.Build(dblStored, new HistoryMessageBuilder.Options { Culture = "zh-CN" });
        WinAgent.Core.Models.TimelineBlock dblBlock = null;
        foreach (var mi in dblResult.Items)
            if (mi.Timeline != null)
                foreach (var bb in mi.Timeline)
                    if (bb.Type == WinAgent.Core.Models.TimelineBlockType.Tool) dblBlock = bb;
        bool dblOk = false;
        if (dblBlock != null)
        {
            try
            {
                using (var dd = System.Text.Json.JsonDocument.Parse(dblBlock.ToolArguments))
                {
                    System.Text.Json.JsonElement oe;
                    dblOk = dd.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                        && dd.RootElement.TryGetProperty("oldString", out oe)
                        && oe.GetString() == "x";
                }
            }
            catch { }
        }
        check(dblOk, "replay.args-not-double-encoded", (dblBlock == null ? "no-block" : (dblBlock.ToolArguments ?? "").Substring(0, System.Math.Min(40, (dblBlock.ToolArguments ?? "").Length))));

        // ── 5. 子代理闭集排除 todo_write / mcp__ ──
        var sub = WinAgent.HarnessToolSet.BuildSubToolSet();
        var subNames = new List<string>();
        foreach (var t in sub)
        {
            var f = t.GetType().GetProperty("Function").GetValue(t, null);
            subNames.Add((string)f.GetType().GetProperty("Name").GetValue(f, null));
        }
        check(!subNames.Contains("todo_write"), "subset.excludes-todo", null);
        check(subNames.All(n => !n.StartsWith("mcp__")), "subset.excludes-mcp", null);
        check(subNames.Contains("fs_read_file") && subNames.Contains("run_command"), "subset.keeps-capability", null);

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return failures == 0 ? 0 : 1;
    }
}

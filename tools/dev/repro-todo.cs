// repro-todo.cs —— todo 块落库回归驱动（2026-10-03 修复 SQL 后固化）
// 背景：AppendTodoBlock 原 UPDATE 引用不存在的 updated_at 列（messages 表只有
// created_at）→ SQLite "SQL logic error" 被 catch 吞掉，todo 块从未持久化
// （会话 127 实测）。本驱动按真实时序（CompleteTurnStats → AppendTodoBlock →
// 幂等再追加）走一遍并断言落库结果。夹具会话 filename=D:\repro-driver 便于辨认清理。
using System;
using System.Linq;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;

class ReproTodo
{
    static int Main()
    {
        int failures = 0;
        Action<bool, string> check = (cond, name) =>
        {
            if (cond) Console.WriteLine("PASS " + name);
            else { Console.WriteLine("FAIL " + name); failures++; }
        };

        var dataDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent");
        ConversationStore.UseDatabaseDirectory(dataDir);
        ConversationStore.Initialize();

        long conv = ConversationStore.CreateConversation("repro-model", "D:\\repro-driver");
        ConversationStore.AppendMessage(conv, new WinAgent.Core.Llm.ChatMessage { Role = "user", Content = "repro turn" });
        ConversationStore.AppendAssistant(conv, "[{\"type\":\"text\",\"text\":\"answer\"}]");

        try
        {
            var stats = TurnStats.FromSnapshot("repro-model", new RunMetrics().Snapshot());
            ConversationStore.CompleteTurnStats(conv, "test stats line", stats);
            ConversationStore.AppendTodoBlock(conv,
                "[{\"content\":\"a\",\"status\":\"pending\"},{\"content\":\"b\",\"status\":\"in_progress\"}]");
            ConversationStore.AppendTodoBlock(conv, "[{\"content\":\"c\",\"status\":\"completed\"}]");   // 幂等：不得重复挂

            var msgs = ConversationStore.LoadMessages(conv);
            var assistant = msgs.FirstOrDefault(m => m.Role == "assistant");
            var content = assistant != null ? (assistant.Content ?? "") : "";
            check(content.Contains("\"type\":\"stats\""), "stats-persisted");
            check(content.Contains("\"type\":\"todo\""), "todo-persisted");
            check(content.Contains("\"content\":\"a\"") && content.Contains("in_progress"), "todo-items");
            check(content.IndexOf("\"type\":\"todo\"") == content.LastIndexOf("\"type\":\"todo\""), "todo-idempotent");
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("FAIL exception " + ex.Message);
        }

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        try { ConversationStore.Shutdown(); } catch { }
        return failures == 0 ? 0 : 1;
    }
}

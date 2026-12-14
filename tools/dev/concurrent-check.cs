// concurrent-check.cs —— 多会话并发静态层回归驱动（2026-10-05 A/B/D 阶段）
// 覆盖：ambient 会话上下文（SessionWorkingRoot/SessionConversationId）隔离——
//   fs 写入按轮钉根、CheckpointStore 多槽归属、TodoTools 按会话分桶、
//   ConversationStore 并发写隔离、bg_kill 归属校验、无 ambient 的单槽兼容回退。
// C#5 语法（Framework csc）。夹具走临时目录（CheckpointStore.RootOverride 经反射注入）。
using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using WinAgent;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;

class ConcurrentCheck
{
    static int failures = 0;

    static void check(bool cond, string name, string detail)
    {
        if (cond) Console.WriteLine("PASS " + name + (detail != null ? "  " + detail : ""));
        else { Console.WriteLine("FAIL " + name + (detail != null ? "  " + detail : "")); failures++; }
    }

    static string ShellIdOf(string json)
    {
        // 结果 JSON 是 pretty-print（"shellId": "bg1"，冒号后带空格）——按名定位后取冒号后的字符串
        var i = json.IndexOf("shellId", StringComparison.Ordinal);
        if (i < 0) return null;
        var colon = json.IndexOf(':', i);
        if (colon < 0) return null;
        var start = json.IndexOf('"', colon);
        if (start < 0) return null;
        var j = json.IndexOf('"', start + 1);
        return j < 0 ? null : json.Substring(start + 1, j - start - 1);
    }

    static string CurrentItemsJsonViaReflection(long convId)
    {
        var mi = typeof(TodoTools).GetMethod("CurrentItemsJson",
            BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance);
        return (string)mi.Invoke(null, new object[] { convId });
    }

    static int Main()
    {
        var fx = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "winagent-concurrent-fx");
        try { System.IO.Directory.Delete(fx, true); } catch { }
        var rootA = System.IO.Path.Combine(fx, "projA");
        var rootB = System.IO.Path.Combine(fx, "projB");
        var rootC = System.IO.Path.Combine(fx, "projC");
        System.IO.Directory.CreateDirectory(rootA);
        System.IO.Directory.CreateDirectory(rootB);
        System.IO.Directory.CreateDirectory(rootC);
        var ckptRoot = System.IO.Path.Combine(fx, "checkpoints");
        typeof(CheckpointStore).GetField("RootOverride",
            BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, ckptRoot);

        var dataDir = System.IO.Path.Combine(fx, "data");
        ConversationStore.UseDatabaseDirectory(dataDir);
        ConversationStore.Initialize();

        long convA = ConversationStore.CreateConversation("concurrent-model", rootA);
        long convB = ConversationStore.CreateConversation("concurrent-model", rootB);
        long convC = ConversationStore.CreateConversation("concurrent-model", rootC);
        long convD = ConversationStore.CreateConversation("concurrent-model", rootC);
        long convE = ConversationStore.CreateConversation("concurrent-model", rootC);

        // ── 1. ambient 隔离：两会话并发（交错窗口）各自写文件 + 快照 + todo ──
        var tA = Task.Run(delegate
        {
            ToolExecutionContext.SessionWorkingRoot = rootA;
            ToolExecutionContext.SessionConversationId = convA;
            CheckpointStore.BeginTurn(convA, "turn A");
            CodeTools.WriteFile("a-file.txt", "content A");
            TodoTools.WriteTodos("[{\"content\":\"plan A\",\"status\":\"in_progress\"}]");
            ConversationStore.AppendMessage(convA, new WinAgent.Core.Llm.ChatMessage { Role = "user", Content = "msg A1" });
            Thread.Sleep(150);   // 交错窗口：B 的 BeginTurn/写文件落在这段里
            CheckpointStore.EndTurn(convA);
        });
        var tB = Task.Run(delegate
        {
            ToolExecutionContext.SessionWorkingRoot = rootB;
            ToolExecutionContext.SessionConversationId = convB;
            CheckpointStore.BeginTurn(convB, "turn B");
            CodeTools.WriteFile("b-file.txt", "content B");
            TodoTools.WriteTodos("[{\"content\":\"plan B\",\"status\":\"completed\"}]");
            ConversationStore.AppendMessage(convB, new WinAgent.Core.Llm.ChatMessage { Role = "user", Content = "msg B1" });
            Thread.Sleep(40);
            CheckpointStore.EndTurn(convB);
        });
        Task.WaitAll(tA, tB);

        check(System.IO.File.Exists(System.IO.Path.Combine(rootA, "a-file.txt"))
           && !System.IO.File.Exists(System.IO.Path.Combine(rootB, "a-file.txt")),
            "ambient.root-pinned-A", null);
        check(System.IO.File.Exists(System.IO.Path.Combine(rootB, "b-file.txt"))
           && !System.IO.File.Exists(System.IO.Path.Combine(rootA, "b-file.txt")),
            "ambient.root-pinned-B", null);

        var turnsA = CheckpointStore.ListTurns(convA);
        var turnsB = CheckpointStore.ListTurns(convB);
        check(turnsA.Count == 1 && turnsA[0].Files.Count == 1
           && turnsA[0].Files[0].OrigPath.IndexOf("projA", StringComparison.OrdinalIgnoreCase) >= 0,
            "ckpt.manifest-belongs-A", turnsA.Count == 1 ? turnsA[0].Files[0].OrigPath : "turns=" + turnsA.Count);
        check(turnsB.Count == 1 && turnsB[0].Files.Count == 1
           && turnsB[0].Files[0].OrigPath.IndexOf("projB", StringComparison.OrdinalIgnoreCase) >= 0,
            "ckpt.manifest-belongs-B", turnsB.Count == 1 ? turnsB[0].Files[0].OrigPath : "turns=" + turnsB.Count);

        var todoA = CurrentItemsJsonViaReflection(convA);
        var todoB = CurrentItemsJsonViaReflection(convB);
        check(todoA != null && todoA.Contains("plan A") && todoA.IndexOf("plan B") < 0, "todo.bucket-A", todoA);
        check(todoB != null && todoB.Contains("plan B") && todoB.IndexOf("plan A") < 0, "todo.bucket-B", todoB);

        var msgsA = ConversationStore.LoadMessages(convA).Select(m => m.Content ?? "").ToList();
        var msgsB = ConversationStore.LoadMessages(convB).Select(m => m.Content ?? "").ToList();
        check(msgsA.Count == 1 && msgsA[0] == "msg A1", "db.conversation-A", "count=" + msgsA.Count);
        check(msgsB.Count == 1 && msgsB[0] == "msg B1", "db.conversation-B", "count=" + msgsB.Count);

        // ── 2. ConversationStore 并发追加压力：两会话各 50 条交错 ──
        var wA = Task.Run(delegate
        {
            for (int i = 0; i < 50; i++)
                ConversationStore.AppendMessage(convC, new WinAgent.Core.Llm.ChatMessage { Role = "user", Content = "from-C-" + i });
        });
        var wB = Task.Run(delegate
        {
            for (int i = 0; i < 50; i++)
                ConversationStore.AppendMessage(convD, new WinAgent.Core.Llm.ChatMessage { Role = "user", Content = "from-D-" + i });
        });
        Task.WaitAll(wA, wB);
        var msgsC = ConversationStore.LoadMessages(convC);
        var msgsD = ConversationStore.LoadMessages(convD);
        check(msgsC.Count == 50 && msgsC.All(m => (m.Content ?? "").StartsWith("from-C-", StringComparison.Ordinal)),
            "db.concurrent-append-C", "count=" + msgsC.Count);
        check(msgsD.Count == 50 && msgsD.All(m => (m.Content ?? "").StartsWith("from-D-", StringComparison.Ordinal)),
            "db.concurrent-append-D", "count=" + msgsD.Count);

        // ── 3. bg_kill 归属校验 ──
        ToolExecutionContext.SessionWorkingRoot = rootC;
        ToolExecutionContext.SessionConversationId = null;
        var r0 = BgTools.Run("ping -n 30 127.0.0.1 >nul");
        var id0 = ShellIdOf(r0);
        check(id0 != null, "bg.run-started", r0);
        ToolExecutionContext.SessionConversationId = convC;
        var k0 = BgTools.Kill(id0);
        check(k0 != null && k0.Replace(" ", "").Contains("\"killed\":true"), "bg.ownerless-shell-killable", k0);

        ToolExecutionContext.SessionConversationId = convC;
        var r1 = BgTools.Run("ping -n 30 127.0.0.1 >nul");
        var id1 = ShellIdOf(r1);
        ToolExecutionContext.SessionConversationId = convD;
        var k1 = BgTools.Kill(id1);
        check(k1 != null && k1.Contains("another conversation"), "bg.cross-kill-denied", k1);
        ToolExecutionContext.SessionConversationId = convC;
        var k2 = BgTools.Kill(id1);
        check(k2 != null && k2.Replace(" ", "").Contains("\"killed\":true"), "bg.owner-kill-allowed", k2);
        typeof(BgTools).GetMethod("KillAll",
            BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static).Invoke(null, null);

        // ── 4. 无 ambient 的单槽兼容回退（本地功能/dev 驱动路径）：静态根 + 唯一活动槽 ──
        ToolExecutionContext.SessionWorkingRoot = null;
        ToolExecutionContext.SessionConversationId = null;
        CodeTools.WorkingRoot = rootC;
        CheckpointStore.BeginTurn(convE, "legacy no-ambient turn");
        CodeTools.WriteFile("legacy.txt", "legacy content");
        CheckpointStore.EndTurn(convE);
        var turnsE = CheckpointStore.ListTurns(convE);
        check(turnsE.Count == 1 && turnsE[0].Files.Count == 1
           && turnsE[0].Files[0].OrigPath.EndsWith("legacy.txt", StringComparison.OrdinalIgnoreCase),
            "ckpt.legacy-single-slot-fallback", turnsE.Count == 1 ? "files=" + turnsE[0].Files.Count : "turns=" + turnsE.Count);

        // ── 5. EndTurn 未知会话 no-op ──
        try { CheckpointStore.EndTurn(987654L); check(true, "ckpt.unknown-endturn-noop", null); }
        catch (Exception ex) { check(false, "ckpt.unknown-endturn-noop", ex.Message); }

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        try { ConversationStore.Shutdown(); } catch { }
        try { System.IO.Directory.Delete(fx, true); } catch { }
        return failures == 0 ? 0 : 1;
    }
}

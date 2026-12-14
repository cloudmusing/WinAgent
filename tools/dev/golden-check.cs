// golden-check.cs —— golden transcript 基线驱动（roadmap §9-3，C#5 语法）
// 按标题前缀在真实 conversations.db 定位会话，抽取工具调用序列（assistant blocks JSON 的
// tool_use 顺序），与 tools/dev/golden/index.json 的期望序列比对。
// 快照协议：逐阶段只增不改——新增能力 = 新 case 追加；期望序列变更 = 回归，先查明再改。
// 可选参数：--dump 列出全部 [run] 会话及其序列（维护基线用，不做断言）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WinAgent.Core.Services;

class GoldenCheck
{
    static int Main(string[] args)
    {
        var dataDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent");
        ConversationStore.UseDatabaseDirectory(dataDir);
        ConversationStore.Initialize();

        if (args.Length > 0 && args[0] == "--dump")
        {
            foreach (var line in DumpRunSessions())
                Console.WriteLine(line);
            try { ConversationStore.Shutdown(); } catch { }
            return 0;
        }

        string goldenPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory
            , "..", "..", "..", "..", "tools", "dev", "golden", "index.json");
        // 驱动 exe 在 bin\Debug：golden 目录相对它向上 4 级（bin\Debug → src\WinAgent → src → 仓库根）
        goldenPath = System.IO.Path.GetFullPath(goldenPath);
        if (!System.IO.File.Exists(goldenPath))
        {
            Console.WriteLine("GOLDEN-FAIL: index.json not found: " + goldenPath);
            return 1;
        }

        var cases = ParseCases(System.IO.File.ReadAllText(goldenPath));
        if (cases.Count == 0)
        {
            Console.WriteLine("GOLDEN-FAIL: no cases in index.json");
            return 1;
        }

        int failures = 0;
        var sessions = LoadRunSessionSequences();
        foreach (var c in cases)
        {
            var match = sessions.FirstOrDefault(kv => kv.Title != null && kv.Title.StartsWith(c.TitlePrefix, StringComparison.Ordinal));
            if (match == null)
            {
                Console.WriteLine("FAIL " + c.Name + "  session not found by titlePrefix: " + c.TitlePrefix + " (run the origin session or --dump to inspect)");
                failures++;
                continue;
            }
            var got = match.Tools;
            var expect = c.ExpectTools;
            bool ok = got.Count == expect.Count && expect.Zip(got, (e, g) => string.Equals(e, g, StringComparison.Ordinal)).All(x => x);
            if (ok) Console.WriteLine("PASS " + c.Name + "  [" + string.Join(",", got.ToArray()) + "]");
            else
            {
                Console.WriteLine("FAIL " + c.Name + "  expect=[" + string.Join(",", expect.ToArray()) + "] got=[" + string.Join(",", got.ToArray()) + "]");
                failures++;
            }
        }

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        try { ConversationStore.Shutdown(); } catch { }
        return failures == 0 ? 0 : 1;
    }

    private sealed class SessionSeq { public long Id; public string Title; public List<string> Tools = new List<string>(); }

    private static List<SessionSeq> LoadRunSessionSequences()
    {
        var result = new List<SessionSeq>();
        // 标题来自 conversations 表——ConversationStore 无"列全部会话标题"公共 API，
        // ListConversations(filename) 需要分组键；改用 SearchConversations 空/通用查询兜底：
        // 各项目分组键未知，直接按已知项目键枚举 + SearchSessionsGlobal 兜底。
        foreach (var h in ConversationStore.ListFileGroups())
        {
            foreach (var conv in ConversationStore.ListConversations(h.Filename))
                AddSession(result, conv.Id, conv.Title);
        }
        return result;
    }

    private static void AddSession(List<SessionSeq> list, long id, string title)
    {
        var seq = new SessionSeq { Id = id, Title = title };
        try
        {
            foreach (var m in ConversationStore.LoadMessages(id))
            {
                if (m.Role != "assistant") continue;
                // 通道①（headless/AppendMessage 路径）：tool_calls_json 列
                // [{"id":..,"type":"function","function":{"name":"X","arguments":..}},...]
                if (!string.IsNullOrEmpty(m.ToolCallsJson))
                {
                    try
                    {
                        using (var doc = System.Text.Json.JsonDocument.Parse(m.ToolCallsJson))
                        {
                            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                                foreach (var el in doc.RootElement.EnumerateArray())
                                {
                                    System.Text.Json.JsonElement fn, nm;
                                    if (el.TryGetProperty("function", out fn) && fn.TryGetProperty("name", out nm)
                                        && nm.ValueKind == System.Text.Json.JsonValueKind.String)
                                        seq.Tools.Add(nm.GetString());
                                }
                        }
                    }
                    catch { }
                    continue;   // 同一消息两通道不同时存在（GUI 走 blocks、headless 走列）
                }
                // 通道②（GUI/AppendAssistant 路径）：content blocks JSON 的 tool_use
                var content = (m.Content ?? "").Trim();
                if (!content.StartsWith("[")) continue;
                try
                {
                    using (var doc = System.Text.Json.JsonDocument.Parse(content))
                    {
                        if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            System.Text.Json.JsonElement t, n;
                            if (!el.TryGetProperty("type", out t)) continue;
                            if (t.GetString() != "tool_use") continue;
                            if (el.TryGetProperty("name", out n) && n.ValueKind == System.Text.Json.JsonValueKind.String)
                                seq.Tools.Add(n.GetString());
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
        list.Add(seq);
    }

    private static IEnumerable<string> DumpRunSessions()
    {
        foreach (var h in ConversationStore.ListFileGroups())
            foreach (var conv in ConversationStore.ListConversations(h.Filename))
                if (conv.Title != null && conv.Title.StartsWith("[run]", StringComparison.Ordinal))
                    yield return conv.Id + "\t" + conv.Title;
    }

    private sealed class GoldenCase { public string Name; public string TitlePrefix; public List<string> ExpectTools = new List<string>(); }

    // 极简 JSON 解析（不引依赖）：对 index.json 的固定形状手写抽取
    private static List<GoldenCase> ParseCases(string json)
    {
        var cases = new List<GoldenCase>();
        int i = 0;
        while ((i = json.IndexOf("\"name\"", i, StringComparison.Ordinal)) >= 0)
        {
            var c = new GoldenCase();
            c.Name = StrAfter(json, i); i += 6;
            int t = json.IndexOf("\"titlePrefix\"", i, StringComparison.Ordinal);
            if (t < 0) break;
            c.TitlePrefix = StrAfter(json, t);
            int e = json.IndexOf("\"expectTools\"", t, StringComparison.Ordinal);
            if (e < 0) break;
            int open = json.IndexOf('[', e);
            int close = json.IndexOf(']', e);
            if (open >= 0 && close > open)
                foreach (var part in json.Substring(open + 1, close - open - 1).Split(','))
                {
                    var p = part.Trim().Trim('"');
                    if (p.Length > 0) c.ExpectTools.Add(p);
                }
            i = close;
            cases.Add(c);
        }
        return cases;
    }

    private static string StrAfter(string json, int keyIdx)
    {
        int c = json.IndexOf(':', keyIdx);
        if (c < 0) return null;
        int q1 = json.IndexOf('"', c);
        if (q1 < 0) return null;
        int q2 = json.IndexOf('"', q1 + 1);
        return q2 > q1 ? json.Substring(q1 + 1, q2 - q1 - 1) : null;
    }
}

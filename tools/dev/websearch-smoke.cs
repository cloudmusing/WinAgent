// websearch-smoke.cs —— 搜索池 auto 链真网冒烟（临时验证，不入版本库）
using System;
using System.Reflection;
using System.Threading;

static class WebSearchSmoke
{
    static void Main()
    {
        var t = Type.GetType("WinAgent.Core.Tools.WebSearchClient, WinAgent");
        var mi = t.GetMethod("Search", BindingFlags.NonPublic | BindingFlags.Static);
        var outcome = mi.Invoke(null, new object[] { "auto", "", "search_std", "2026年10月 AI 大模型 新闻", 5, 30, CancellationToken.None });
        var ty = outcome.GetType();
        var engine = ty.GetField("Engine").GetValue(outcome);
        var results = ty.GetField("Results").GetValue(outcome) as System.Collections.IEnumerable;
        int n = 0; string first = "";
        foreach (var r in results) { if (n++ == 0) first = (string)r.GetType().GetProperty("Url").GetValue(r); }
        Console.WriteLine("engine={0} hits={1} first={2}", engine, n, first);
    }
}

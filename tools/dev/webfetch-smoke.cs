// webfetch-smoke.cs —— 直连层本地 Markdown + Jina 双路径真网冒烟（2026-10-14，临时验证用）
using System;
using System.Reflection;
using System.Threading;

static class WebFetchSmoke
{
    static object Invoke(string method, params object[] args)
    {
        Type t = Type.GetType("WinAgent.Core.Tools.WebSearchClient, WinAgent");
        MethodInfo mi = t.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static);
        return mi.Invoke(null, args);
    }

    static void Dump(object fr, string label)
    {
        var ty = fr.GetType();
        string via = (string)ty.GetProperty("Via").GetValue(fr);
        string fmt = (string)ty.GetProperty("Format").GetValue(fr);
        string title = (string)ty.GetProperty("Title").GetValue(fr);
        string text = (string)ty.GetProperty("Text").GetValue(fr);
        Console.WriteLine("== {0} via={1} format={2} title={3} len={4}", label, via, fmt, title, text == null ? 0 : text.Length);
        Console.WriteLine(text == null ? "(null)" : text.Substring(0, Math.Min(300, text.Length)).Replace("\n", " / "));
    }

    static void Main()
    {
        var ct = CancellationToken.None;
        try
        {
            // direct 模式 → 直连层（现在应优先出 markdown）
            object direct = Invoke("FetchSmart", "https://docs.bigmodel.cn/cn/guide/tools/web-search", 3000, "direct", "", ct);
            Dump(direct, "direct");
        }
        catch (Exception ex) { Console.WriteLine("direct ERR: " + ex); }
        try
        {
            // auto 模式 → Jina 优先
            object smart = Invoke("FetchSmart", "https://docs.bigmodel.cn/cn/guide/tools/web-search", 3000, "auto", "", ct);
            Dump(smart, "auto");
        }
        catch (Exception ex) { Console.WriteLine("auto ERR: " + ex); }
        try
        {
            // MIME 门卫：PDF 应被明确拒绝
            Invoke("FetchSmart", "https://www.w3.org/WAI/ER/tests/xhtml/testfiles/resources/pdf/dummy.pdf", 3000, "direct", "", ct);
            Console.WriteLine("pdf ERR: 未被拦截！");
        }
        catch (Exception ex) { Console.WriteLine("pdf rejected: " + ex); }
    }
}

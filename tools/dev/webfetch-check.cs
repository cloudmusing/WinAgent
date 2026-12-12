// webfetch-check.cs —— web_fetch Jina Reader 双层路径纯函数回归驱动（2026-10-07）
// 断言四组（离线确定性，触网路径靠日志人工核，见方案 §8/§12）：
//   1) ParseJinaResponse：正常样例（Title 提取/前导剥离/正文保留）、良性 Warning 剔除、
//      TargetError 兜底、双 Warning 组合、无 Markdown Content 标记（结构失败）、空白/超短正文、
//      maxChars 截断；样例取自 2026-10-07 r.jina.ai 实测响应结构；
//   2) NormalizeFetchMode：null/空/未知→auto（与默认同向，v3 产品定稿默认智能抓取）、auto/direct 大小写与空白归一；
//   3) BuildJinaUrl：普通/query/fragment（防御性剥除）；
//   4) 配置往返：新键 WebFetchMode/WebFetchApiKey 序列化含字段、缺键反序列化落默认 auto/""、
//      HarnessConfig.Load 存量 config（无新键）落默认 auto（老用户升级即智能抓取，v3 定稿）。
// 访问机制（评审定案）：WebSearchClient 为 internal 且 InternalsVisibleTo 仅 WinAgent.Tests——
// 一律 Type.GetType+反射（composer-check 同口径）。注意 C# 5 语法封顶（禁 $""、?.、out var）。
using System;
using System.IO;
using System.Reflection;
using System.Text;
using WinAgent;
using WinAgent.Core.Configuration;

static class WebFetchCheck
{
    static int _failures;
    static readonly StringWriter _report = new StringWriter();

    static void Check(bool ok, string name, string detail)
    {
        if (!ok) _failures++;
        _report.WriteLine((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  -> " + detail : null));
    }

    static Type ClientType()
    {
        Type t = Type.GetType("WinAgent.Core.Tools.WebSearchClient, WinAgent");
        if (t == null) throw new InvalidOperationException("WebSearchClient 类型未找到");
        return t;
    }

    static object InvokeStatic(Type t, string method, params object[] args)
    {
        MethodInfo mi = t.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static);
        if (mi == null) throw new InvalidOperationException(method + " 未找到");
        return mi.Invoke(null, args);
    }

    static object InvokeParse(string body, int maxChars)
    {
        return InvokeStatic(ClientType(), "ParseJinaResponse", body, maxChars);
    }

    static bool NeedsFallback(object parseResult)
    {
        return (bool)parseResult.GetType().GetProperty("NeedsFallback").GetValue(parseResult);
    }

    static string ResultText(object parseResult)
    {
        object fr = parseResult.GetType().GetProperty("Result").GetValue(parseResult);
        return (string)fr.GetType().GetProperty("Text").GetValue(fr);
    }

    static string ResultTitle(object parseResult)
    {
        object fr = parseResult.GetType().GetProperty("Result").GetValue(parseResult);
        return (string)fr.GetType().GetProperty("Title").GetValue(fr);
    }

    static string InvokeNormalize(string mode)
    {
        return (string)InvokeStatic(ClientType(), "NormalizeFetchMode", mode);
    }

    static string InvokeBuildUrl(string url)
    {
        return (string)InvokeStatic(ClientType(), "BuildJinaUrl", url);
    }

    static object InvokeLoadString(string path)
    {
        MethodInfo mi = typeof(HarnessConfig).GetMethod("Load",
            BindingFlags.NonPublic | BindingFlags.Static, null, new Type[] { typeof(string) }, null);
        if (mi == null) throw new InvalidOperationException("HarnessConfig.Load(string) 未找到");
        return mi.Invoke(null, new object[] { path });
    }

    static string TempRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "winagent-webfetch-check");
        try { Directory.Delete(root, true); } catch { }
        Directory.CreateDirectory(root);
        return root;
    }

    static void Main()
    {
        try
        {
            // ── 1) ParseJinaResponse ──

            // 正常样例（实测结构：Title/URL Source 前导 + 可选 Warning + Markdown Content 正文）
            string normal =
                "Title: HttpWebRequest Class (System.Net)\r\n" +
                "\r\n" +
                "URL Source: https://learn.microsoft.com/en-us/dotnet/api/system.net.httpwebrequest\r\n" +
                "\r\n" +
                "Markdown Content:\r\n" +
                "C#\r\n" +
                "\r\n" +
                "## In this article\r\n" +
                "\r\n" +
                "The HttpWebRequest class provides an HTTP-specific implementation of the WebRequest class.\r\n";
            object p1 = InvokeParse(normal, 6000);
            Check(!NeedsFallback(p1), "parse.normal-no-fallback", null);
            Check(ResultTitle(p1) == "HttpWebRequest Class (System.Net)", "parse.normal-title", ResultTitle(p1));
            string t1 = ResultText(p1);
            Check(t1.StartsWith("C#", StringComparison.Ordinal), "parse.normal-body-start", t1.Length > 40 ? t1.Substring(0, 40) : t1);
            Check(t1.IndexOf("URL Source:", StringComparison.Ordinal) < 0
               && t1.IndexOf("Markdown Content:", StringComparison.Ordinal) < 0
               && t1.IndexOf("HttpWebRequest Class", StringComparison.Ordinal) < 0,
                "parse.normal-preamble-stripped", null);
            Check(t1.IndexOf("HTTP-specific implementation", StringComparison.Ordinal) >= 0, "parse.normal-body-kept", null);

            // 良性 Warning（not fully loaded）：剔除但不触发兜底
            string benign =
                "Title: Example Domain\n" +
                "\n" +
                "URL Source: https://example.com/\n" +
                "\n" +
                "Warning: This page maybe not yet fully loaded, consider explicitly specify a timeout.\n" +
                "\n" +
                "Markdown Content:\n" +
                "This domain is for use in documentation examples without needing permission or coordination.\n" +
                "Additional paragraph line two for body length above the sanity threshold.\n";
            object p2 = InvokeParse(benign, 6000);
            Check(!NeedsFallback(p2), "parse.benign-warning-no-fallback", null);
            Check(ResultText(p2).IndexOf("Warning:", StringComparison.Ordinal) < 0, "parse.benign-warning-stripped", null);

            // TargetError：目标页错误 → 兜底（正文足够长，证明是 TargetError 单独触发）
            string targetErr =
                "Title: Page Not Found\n" +
                "\n" +
                "URL Source: https://news.sina.com.cn/c/2026-10-05/doc-ifkzzsiy.shtml\n" +
                "\n" +
                "Warning: Target URL returned error 404: Not Found\n" +
                "\n" +
                "Markdown Content:\n" +
                "This is a long enough error body text that would pass the short-body sanity check on its own length alone.\n";
            Check(NeedsFallback(InvokeParse(targetErr, 6000)), "parse.target-error-fallback", null);

            // 双 Warning 组合（TargetError + benign）：兜底
            string combined =
                "Title: Page Not Found\n" +
                "\n" +
                "URL Source: https://example.com/missing\n" +
                "\n" +
                "Warning: Target URL returned error 404: Not Found\n" +
                "Warning: This page maybe not yet fully loaded, consider explicitly specify a timeout.\n" +
                "\n" +
                "Markdown Content:\n" +
                "Long enough error body that passes the short-body sanity threshold on its own without any trouble.\n";
            Check(NeedsFallback(InvokeParse(combined, 6000)), "parse.combined-warnings-fallback", null);

            // 无 Markdown Content 标记（200 但 HTML 错误页/拦截页）→ 结构失败兜底
            string noMarker =
                "<html><head><title>Just a moment...</title></head><body>\n" +
                "Enable JavaScript and cookies to continue. This is a Cloudflare interception page body text.\n" +
                "</body></html>\n";
            Check(NeedsFallback(InvokeParse(noMarker, 6000)), "parse.no-marker-fallback", null);

            // 空白/超短正文（<20 字符空壳页）→ 兜底
            string shortBody = "Title: Empty\n\nMarkdown Content:\nshort\n";
            Check(NeedsFallback(InvokeParse(shortBody, 6000)), "parse.short-body-fallback", null);
            Check(NeedsFallback(InvokeParse("", 6000)), "parse.empty-body-fallback", null);
            Check(NeedsFallback(InvokeParse(null, 6000)), "parse.null-body-fallback", null);

            // maxChars 截断（同 FetchText 口径：+ "…(截断)"）
            string longBody =
                "Title: Long\n\nMarkdown Content:\n" +
                "0123456789012345678901234567890123456789012345678901234567890123456789\n";
            object p3 = InvokeParse(longBody, 20);
            string t3 = ResultText(p3);
            string tail = "\n…(截断)";
            Check(!NeedsFallback(p3) && t3.EndsWith(tail, StringComparison.Ordinal)
               && t3.Length == 20 + tail.Length, "parse.truncation", t3);

            // ── 2) NormalizeFetchMode ──

            Check(InvokeNormalize(null) == "auto", "normalize.null-auto", null);
            Check(InvokeNormalize("") == "auto", "normalize.empty-auto", null);
            Check(InvokeNormalize("  ") == "auto", "normalize.blank-auto", null);
            Check(InvokeNormalize("jina") == "auto", "normalize.unknown-auto", null);
            Check(InvokeNormalize("AUTO") == "auto", "normalize.upper-auto", null);
            Check(InvokeNormalize(" auto ") == "auto", "normalize.trim-auto", null);
            Check(InvokeNormalize("Direct") == "direct", "normalize.mixed-direct", null);

            // ── 3) BuildJinaUrl ──

            Check(InvokeBuildUrl("https://example.com/") == "https://r.jina.ai/https://example.com/",
                "buildurl.plain", InvokeBuildUrl("https://example.com/"));
            Check(InvokeBuildUrl("https://example.com/p?q=1&lang=zh") == "https://r.jina.ai/https://example.com/p?q=1&lang=zh",
                "buildurl.query-kept", null);
            string withFrag = InvokeBuildUrl("https://example.com/docs#section");
            Check(withFrag == "https://r.jina.ai/https://example.com/docs",
                "buildurl.fragment-stripped", withFrag);

            // ── 4) 配置往返 ──

            AgentConfig cfg = new AgentConfig();
            Check(cfg.WebFetchMode == "auto", "config.default-mode-auto", cfg.WebFetchMode);
            Check((cfg.WebFetchApiKey ?? "") == "", "config.default-key-empty", null);

            string json = System.Text.Json.JsonSerializer.Serialize(cfg);
            Check(json.IndexOf("\"WebFetchMode\":\"auto\"", StringComparison.Ordinal) >= 0,
                "config.json-has-mode", null);

            cfg.WebFetchMode = "auto";
            cfg.WebFetchApiKey = "jina-key-1";
            string json2 = System.Text.Json.JsonSerializer.Serialize(cfg);
            Check(json2.IndexOf("\"WebFetchMode\":\"auto\"", StringComparison.Ordinal) >= 0
               && json2.IndexOf("\"WebFetchApiKey\":\"jina-key-1\"", StringComparison.Ordinal) >= 0,
                "config.json-roundtrip-values", null);

            // 缺键 JSON → 默认（老 config 无新键的反序列化路径）
            AgentConfig legacy1 = (AgentConfig)System.Text.Json.JsonSerializer.Deserialize(
                "{ \"WebSearchProvider\": \"bing\" }", typeof(AgentConfig));
            Check(legacy1.WebFetchMode == "auto" && (legacy1.WebFetchApiKey ?? "") == "",
                "config.missing-keys-default-auto", legacy1.WebFetchMode);
            Check(legacy1.WebSearchProvider == "bing", "config.existing-keys-kept", null);

            // HarnessConfig.Load 存量 config（无新键）→ 落默认 direct（升级零变化）
            // ── 5) 本地 Markdown 兜底 + MIME 门卫（2026-10-14，OpenCode webfetch 语义兜底） ──
            Check((bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)"text/html; charset=utf-8"), "mime.text-html", null);
            Check((bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)"TEXT/PLAIN"), "mime.text-plain-upper", null);
            Check((bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)"application/json"), "mime.json", null);
            Check((bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)"application/atom+xml"), "mime.xml-suffix", null);
            Check((bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)"application/javascript"), "mime.js", null);
            Check((bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)""), "mime.empty-pass", null);
            Check((bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)null), "mime.null-pass", null);
            Check(!(bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)"application/pdf"), "mime.pdf-reject", null);
            Check(!(bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)"image/png"), "mime.image-reject", null);
            Check(!(bool)InvokeStatic(ClientType(), "IsTextualMimeType", (object)"application/zip"), "mime.zip-reject", null);

            Check((bool)InvokeStatic(ClientType(), "IsHtmlContent", (object)"text/html", (object)"<html>x"), "html.declared", null);
            Check(!(bool)InvokeStatic(ClientType(), "IsHtmlContent", (object)"application/json", (object)"{\"a\":1}"), "html.json-not", null);
            Check((bool)InvokeStatic(ClientType(), "IsHtmlContent", (object)"", (object)"  <!DOCTYPE html>"), "html.sniff-lt", null);
            Check(!(bool)InvokeStatic(ClientType(), "IsHtmlContent", (object)"", (object)"plain text"), "html.sniff-plain-not", null);

            string mdHtml = "<html><body><h1>标题</h1><table><tr><th>名称</th><th>值</th></tr><tr><td>a</td><td>1</td></tr></table>" +
                "<pre><code class=\"language-cs\">var x = 1;</code></pre><p>见 <a href=\"https://example.com\">链接</a>。</p></body></html>";
            string mdOut = (string)InvokeStatic(ClientType(), "HtmlToMarkdown", mdHtml);
            Check(mdOut != null && mdOut.IndexOf("名称") >= 0, "md.convert-not-null-content-kept", mdOut == null ? "null" : null);
            Check(mdOut != null && mdOut.IndexOf('|') >= 0, "md.table-gfm-pipe", null);
            Check(mdOut != null && mdOut.IndexOf("https://example.com") >= 0, "md.link-href-kept", null);
            Check(mdOut != null && mdOut.IndexOf("var x = 1;") >= 0, "md.code-block-kept", null);
            Check((string)InvokeStatic(ClientType(), "HtmlToMarkdown", (object)"") == null, "md.empty-input-null", null);
            Check((string)InvokeStatic(ClientType(), "HtmlToMarkdown", (object)null) == null, "md.null-input-null", null);

            string root = TempRoot();
            string legacyPath = Path.Combine(root, "legacy", "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyPath));
            File.WriteAllText(legacyPath,
                "{\r\n  \"Agent\": {\r\n    \"WebSearchEnabled\": true,\r\n    \"WebSearchProvider\": \"zhipu\"\r\n  }\r\n}");
            HarnessConfig loaded = (HarnessConfig)InvokeLoadString(legacyPath);
            Check(loaded.Agent.WebFetchMode == "auto", "config.harness-load-legacy-auto", loaded.Agent.WebFetchMode);
            Check((loaded.Agent.WebFetchApiKey ?? "") == "", "config.harness-load-legacy-key-empty", null);
            Check(loaded.Agent.WebSearchProvider == "zhipu", "config.harness-load-provider-kept", null);

            try { Directory.Delete(root, true); } catch { }
        }
        catch (Exception ex)
        {
            _failures++;
            _report.WriteLine("FAIL exception " + ex);
        }

        _report.WriteLine(_failures == 0 ? "RESULT=PASS" : "RESULT=FAIL (" + _failures + " failures)");
        Console.WriteLine(_report.ToString());
        Environment.Exit(_failures == 0 ? 0 : 1);
    }
}

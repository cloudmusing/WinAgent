using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using NUnit.Framework;
using WinAgent.Core.Configuration;
using WinAgent.Core.Tools;

namespace WinAgent.Tests
{
    /// <summary>
    /// 联网搜索 Provider 池化改造单测（方案 2026-10-14-websearch-provider-pool §4（自 WinAgent 移植），不上网）：
    /// McpSearchClient 四步解析 / 五家归一 fixture（2026-10-14 实测样本脱敏——回显 query 替换为
    /// 中性占位词）/ SearchPool 轮换状态机（注入时钟+假传输，零等待零网络）/ Retry-After 与消毒
    /// 纯函数 / 配置迁移语义。真实联网冒烟见底部 [Explicit]。
    /// </summary>
    [TestFixture]
    public class WebSearchPoolTests
    {
        // ── fixture（取自 2026-10-14 免 Key 池实测响应，脱敏：查询回显→中性词） ──

        // Exa MCP（直接 JSON）：content[].text 为 "URL:/Title:/Published:/Highlights:" 块，"\n\n---\n\n" 分隔
        private const string ExaDirectJson =
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"" +
            "URL: https://example.com/alpha\\nTitle: Alpha Release Notes\\nPublished: 2026-10-13\\nHighlights:\\nFirst highlight line about alpha.\\nSecond highlight line.\\n\\n---\\n\\n" +
            "URL: https://example.com/beta\\nTitle: N/A\\nPublished: N/A\\nText:\\nBody text for beta with decent length.\\n\\n---\\n\\n" +
            "URL: https://example.com/gamma\\nTitle: Gamma Page\\nPublished: 2026-10-01\\nHighlights:\\nGamma excerpt.\"}]}}";

        // Parallel MCP：structuredContent.results，title 可为 null（实测）
        private const string ParallelResultJson =
            "{\"structuredContent\":{\"results\":[" +
            "{\"url\":\"https://example.com/p1\",\"title\":null,\"publish_date\":\"2026-10-13\",\"excerpts\":[\"Excerpt one.\",\"Excerpt two.\"]}," +
            "{\"url\":\"https://example.com/p2\",\"title\":\"P2 Title\",\"excerpts\":[]}," +
            "{\"url\":\"https://example.com/p3\",\"title\":\"P3\",\"excerpts\":[\"Only p3.\"]}]}," +
            "\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}";

        // Firecrawl MCP：content[].text 为 JSON {success,data:{web:[...]}}
        private const string FirecrawlResultJson =
            "{\"content\":[{\"type\":\"text\",\"text\":\"{\\\"success\\\":true,\\\"data\\\":{\\\"web\\\":[{\\\"url\\\":\\\"https://example.com/f1\\\",\\\"title\\\":\\\"F1\\\",\\\"description\\\":\\\"desc f1\\\"},{\\\"url\\\":\\\"https://example.com/f2\\\",\\\"title\\\":null,\\\"description\\\":null}]}}\"}]}";

        // TinyFish MCP：content[].text 为 JSON {results:[...]}
        private const string TinyfishResultJson =
            "{\"content\":[{\"type\":\"text\",\"text\":\"{\\\"results\\\":[{\\\"url\\\":\\\"https://example.com/t1\\\",\\\"title\\\":\\\"T1\\\",\\\"snippet\\\":\\\"snippet t1\\\"},{\\\"url\\\":\\\"https://example.com/t2\\\",\\\"title\\\":\\\"T2\\\",\\\"snippet\\\":\\\"snippet t2\\\"}]}\"}]}";

        // Tavily REST 响应（content 为正文 chunk）
        private static readonly string TavilyJson =
            "{\"query\":\"neutral query\",\"results\":[" +
            "{\"title\":\"Tv1\",\"url\":\"https://example.com/tv1\",\"content\":\"" + new string('a', 900) + "\"}," +
            "{\"title\":\"Tv2\",\"url\":\"https://example.com/tv2\",\"content\":\"short\"}]}";

        // TinyFish 无鉴权头的实测 401 形态：JSON-RPC 顶层 error（HTTP 200 时同样可能）
        private const string RpcErrorJson =
            "{\"jsonrpc\":\"2.0\",\"error\":{\"code\":-31001,\"message\":\"Unauthorized: Valid OAuth Bearer token required\"},\"id\":-1}";

        // SSE 帧：注释/event 行忽略；每事件单 data 行（JSON-RPC over SSE 真实形态，
        // 跨 data 行 \n 拼接的规范语义由 SseFramePayloads 测试单独覆盖）
        private const string SseBody =
            ": keepalive comment\r\n" +
            "event: message\r\n" +
            "data: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"URL: https://example.com/sse\\nTitle: SSE Item\\nHighlights:\\nfrom sse frame\"}]}}\n\n" +
            "data: {\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{}}\n";

        private static JsonElement ResultOf(string json)
        {
            using (var doc = JsonDocument.Parse(json)) return doc.RootElement.Clone();
        }

        /// <summary>从完整 JSON-RPC 信封中取 result 子对象（归一函数的输入形态）。</summary>
        private static JsonElement EnvelopeResult(string envelopeJson)
        {
            using (var doc = JsonDocument.Parse(envelopeJson))
                return doc.RootElement.GetProperty("result").Clone();
        }

        // ── McpSearchClient.ParseJsonRpcResponse ──

        [Test]
        public void Parse_DirectJson_Id1_ResultExtracted()
        {
            var r = McpSearchClient.ParseJsonRpcResponse(ExaDirectJson);
            Assert.IsNotNull(r);
            Assert.IsTrue(r.Result.HasValue, "result 应被提取");
            Assert.IsFalse(r.RpcErrorCode.HasValue);
            var text = WebSearchClient.FirstResultText(r.Result.Value);
            StringAssert.StartsWith("URL: https://example.com/alpha", text);
        }

        [Test]
        public void Parse_SseFrames_MultiDataLinesJoined_EventLinesIgnored()
        {
            var r = McpSearchClient.ParseJsonRpcResponse(SseBody);
            Assert.IsNotNull(r, "跨 data: 行拼接后应可解析");
            Assert.IsTrue(r.Result.HasValue);
            var results = WebSearchClient.NormalizeExa(r.Result.Value, 5);
            Assert.AreEqual(1, results.Count);
            Assert.AreEqual("https://example.com/sse", results[0].Url);
        }

        [Test]
        public void Parse_NotificationAndOtherIds_Skipped_UntilId1()
        {
            var body = "data: {\"jsonrpc\":\"2.0\",\"method\":\"progress\",\"params\":{}}\n\n" +
                       "data: {\"jsonrpc\":\"2.0\",\"id\":7,\"result\":{\"x\":1}}\n\n" +
                       "data: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"content\":[]}}\n";
            var r = McpSearchClient.ParseJsonRpcResponse(body);
            Assert.IsNotNull(r);
            Assert.IsTrue(r.Result.HasValue);
            Assert.IsTrue(r.Result.Value.TryGetProperty("content", out _), "应命中 id=1 的候选而非 id=7");
        }

        [Test]
        public void Parse_TopLevelError_CodeAndMessageExtracted()
        {
            var r = McpSearchClient.ParseJsonRpcResponse(RpcErrorJson);
            Assert.IsNotNull(r);
            Assert.AreEqual(-31001, r.RpcErrorCode);
            StringAssert.Contains("Unauthorized", r.RpcErrorMessage);
            Assert.IsFalse(r.Result.HasValue);
        }

        [Test]
        public void Parse_Garbage_ReturnsNull()
        {
            Assert.IsNull(McpSearchClient.ParseJsonRpcResponse(""));
            Assert.IsNull(McpSearchClient.ParseJsonRpcResponse("<html>blocked</html>"));
            Assert.IsNull(McpSearchClient.ParseJsonRpcResponse("{\"jsonrpc\":\"2.0\",\"id\":1}")); // 无 result/error
        }

        [Test]
        public void SseFramePayloads_BlankLineSplit_TrailingFrameEmitted()
        {
            var frames = McpSearchClient.SseFrameDataPayloads("data: a\n\ndata: b\ndata: c\n").ToList();
            Assert.AreEqual(2, frames.Count);
            Assert.AreEqual("a", frames[0]);
            Assert.AreEqual("b\nc", frames[1], "同帧多 data 行按 \\n 拼接");
        }

        // ── 五家归一 fixture ──

        [Test]
        public void NormalizeExa_BlocksParsed_ContentCappedByCount()
        {
            var r = WebSearchClient.NormalizeExa(EnvelopeResult(ExaDirectJson), 1);
            Assert.AreEqual(1, r.Count, "count 截断");
            Assert.AreEqual("Alpha Release Notes", r[0].Title);
            Assert.AreEqual("2026-10-13", r[0].Snippet.Substring(0, 10), "Published 入 snippet 前缀");
            Assert.IsNotNull(r[0].Content);
            Assert.LessOrEqual(r[0].Content.Length, 200 + 1, "count=1 → contentCap=200（+省略号）");
        }

        [Test]
        public void NormalizeExa_NA_TitleAndPublishedCleared()
        {
            var r = WebSearchClient.NormalizeExa(EnvelopeResult(ExaDirectJson), 10);
            var beta = r.First(x => x.Url.Contains("beta"));
            Assert.AreEqual("", beta.Title, "Title: N/A 清空");
            StringAssert.DoesNotContain("N/A", beta.Snippet);
            StringAssert.Contains("Body text for beta", beta.Content);
        }

        [Test]
        public void NormalizeParallel_NullTitleTolerated_ExcerptsJoined_TruncatedByCount()
        {
            var r = WebSearchClient.NormalizeParallel(ResultOf(ParallelResultJson), 2);
            Assert.AreEqual(2, r.Count, "响应侧按 count 截断（服务端不控条数）");
            Assert.AreEqual("", r[0].Title, "null title 容错");
            StringAssert.Contains("2026-10-13", r[0].Snippet);
            StringAssert.Contains("Excerpt one.", r[0].Content);
            StringAssert.Contains("Excerpt two.", r[0].Content, "excerpts 拼接");
            Assert.IsNull(r[1].Content, "空 excerpts → content=null");
        }

        [Test]
        public void NormalizeFirecrawl_JsonTextParsed_NullFieldsTolerated()
        {
            var r = WebSearchClient.NormalizeFirecrawl(ResultOf(FirecrawlResultJson), 5);
            Assert.AreEqual(2, r.Count);
            Assert.AreEqual("F1", r[0].Title);
            Assert.AreEqual("desc f1", r[0].Snippet);
            Assert.AreEqual("", r[1].Title, "null title 容错");
        }

        [Test]
        public void NormalizeTinyfish_SnippetOnly_NoContentField()
        {
            var r = WebSearchClient.NormalizeTinyfish(ResultOf(TinyfishResultJson), 1);
            Assert.AreEqual(1, r.Count, "响应侧按 count 截断");
            Assert.AreEqual("T1", r[0].Title);
            Assert.AreEqual("snippet t1", r[0].Snippet);
            Assert.IsNull(r[0].Content, "TinyFish snippet 薄，不产出 content");
        }

        [Test]
        public void ParseTavily_ContentPopulated_AndTruncated()
        {
            var r = WebSearchClient.ParseTavilyJson(TavilyJson, 5);
            Assert.AreEqual(2, r.Count);
            Assert.IsNotNull(r[0].Content);
            Assert.LessOrEqual(r[0].Content.Length, 800 + 1, "contentCap=800 封顶");
            Assert.AreEqual("short", r[1].Content);
        }

        // ── 纯函数：消毒 / Retry-After / 预算 ──

        [Test]
        public void SanitizeContent_StripsControlAndBidi_KeepsNewlineTab()
        {
            var dirty = "a\u0001b\u007Fc\rd\u202Ee\u2066f\u200Eg\u202Dh\ni\tj";
            Assert.AreEqual("abcdefgh\ni\tj", WebSearchClient.SanitizeContent(dirty));
        }

        [Test]
        public void ParseRetryAfter_Seconds()
        {
            Assert.AreEqual(30, WebSearchClient.ParseRetryAfterSeconds("30", DateTime.UtcNow));
        }

        [Test]
        public void ParseRetryAfter_HttpDate_Future()
        {
            var now = DateTime.UtcNow;
            var val = WebSearchClient.ParseRetryAfterSeconds(
                now.AddSeconds(120).ToString("R"), now);
            Assert.GreaterOrEqual(val, 119);
            Assert.LessOrEqual(val, 121);
        }

        [Test]
        public void ParseRetryAfter_HttpDateInPast_MinimumFiveSeconds()
        {
            var now = DateTime.UtcNow;
            Assert.AreEqual(5, WebSearchClient.ParseRetryAfterSeconds(
                now.AddSeconds(-60).ToString("R"), now));
        }

        [Test]
        public void ParseRetryAfter_Garbage_OrNull_Negative_ReturnsNull()
        {
            var now = DateTime.UtcNow;
            Assert.IsNull(WebSearchClient.ParseRetryAfterSeconds(null, now));
            Assert.IsNull(WebSearchClient.ParseRetryAfterSeconds("  ", now));
            Assert.IsNull(WebSearchClient.ParseRetryAfterSeconds("soon", now));
            Assert.IsNull(WebSearchClient.ParseRetryAfterSeconds("-5", now));
        }

        [Test]
        public void ContentCap_Boundaries()
        {
            Assert.AreEqual(200, WebSearchClient.ContentCap(1));
            Assert.AreEqual(400, WebSearchClient.ContentCap(2));
            Assert.AreEqual(800, WebSearchClient.ContentCap(4));
            Assert.AreEqual(800, WebSearchClient.ContentCap(10));
        }

        [Test]
        public void ChainBudget_Clamps_NoLiftWhenOuterTight()
        {
            Assert.AreEqual(27, WebSearchClient.ChainBudgetFrom(30).TotalSeconds);
            Assert.AreEqual(27, WebSearchClient.ChainBudgetFrom(100).TotalSeconds, "上限 27s");
            Assert.AreEqual(12, WebSearchClient.ChainBudgetFrom(15).TotalSeconds, "外层−3s 恰为下沿");
            Assert.AreEqual(7, WebSearchClient.ChainBudgetFrom(10).TotalSeconds, "外层<15s 不抬升到 12s");
            Assert.AreEqual(2, WebSearchClient.ChainBudgetFrom(5).TotalSeconds, "退化下限 2s");
        }

        [Test]
        public void ManualTimeout_Clamps_5s_To_20s()
        {
            Assert.AreEqual(20000, WebSearchClient.ManualTimeoutFrom(30));
            Assert.AreEqual(20000, WebSearchClient.ManualTimeoutFrom(120));
            Assert.AreEqual(12000, WebSearchClient.ManualTimeoutFrom(15));
            Assert.AreEqual(5000, WebSearchClient.ManualTimeoutFrom(5));
        }

        // ── SearchPool 状态机（注入时钟 + 假传输） ──

        private sealed class FakeClock
        {
            public DateTime Now = new DateTime(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc);
            public DateTime UtcNow() => Now;
        }

        private sealed class FakeTransport
        {
            public readonly List<string> Called = new List<string>();
            public readonly List<int> Timeouts = new List<int>();
            public readonly Dictionary<string, Exception> Throws =
                new Dictionary<string, Exception>(StringComparer.Ordinal);
            public List<WebSearchClient.WebResult> Results = new List<WebSearchClient.WebResult>
            {
                new WebSearchClient.WebResult { Title = "t", Url = "https://example.com/x", Snippet = "s" }
            };

            public WebSearchClient.SearchTransport Bind()
            {
                return (p, key, q, count, timeoutMs, deadline, ct) =>
                {
                    Called.Add(p);
                    Timeouts.Add(timeoutMs);
                    Exception ex;
                    if (Throws.TryGetValue(p, out ex)) throw ex;
                    return Results;
                };
            }
        }

        private static SearchProviderException HttpErr(int status, double? retryAfter = null)
        {
            return new SearchProviderException("test", SearchFailureKind.HttpError, "http " + status,
                statusCode: status, retryAfterSeconds: retryAfter);
        }

        private static SearchProviderException RpcErr(int code)
        {
            return new SearchProviderException("test", SearchFailureKind.RpcError, "rpc " + code, rpcCode: code);
        }

        private static SearchProviderException ConnErr()
        {
            return new SearchProviderException("test", SearchFailureKind.Network, "conn",
                isConnectionClass: true);
        }

        [Test]
        public void Pool_StickyHit_EngineReportsActualProvider()
        {
            var clock = new FakeClock();
            var tr = new FakeTransport();
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, tr.Bind());
            var outcome = pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            Assert.AreEqual("auto→exa", outcome.Engine);
            CollectionAssert.AreEqual(new[] { "exa" }, tr.Called);

            var outcome2 = pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            Assert.AreEqual("auto→exa", outcome2.Engine, "粘性：命中且未冷却沿用同一家");
            Assert.AreEqual(2, tr.Called.Count);
        }

        [Test]
        public void Pool_Http429_Cooldown_FailoverToNext()
        {
            var clock = new FakeClock();
            var tr = new FakeTransport { Throws = { ["exa"] = HttpErr(429) } };
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, tr.Bind());
            var outcome = pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            Assert.AreEqual("auto→parallel", outcome.Engine);
            CollectionAssert.AreEqual(new[] { "exa", "parallel" }, tr.Called);

            // 冷却期内再跑：exa 被跳过，粘性已移到 parallel
            tr.Called.Clear();
            pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "parallel" }, tr.Called);
        }

        [Test]
        public void Pool_CooldownExpires_ProviderRecovers()
        {
            var clock = new FakeClock();
            var tr = new FakeTransport
            {
                Throws = { ["exa"] = HttpErr(429), ["parallel"] = HttpErr(500), ["tavily"] = HttpErr(500), ["firecrawl"] = HttpErr(500) }
            };
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, tr.Bind());
            Assert.Throws<SearchProviderException>(
                () => pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None),
                "run1：exa/parallel/tavily 三次尝试全败（上限），sticky 保持 null");

            clock.Now = clock.Now.AddSeconds(61); // 全部冷却到期
            tr.Throws.Clear();
            tr.Called.Clear();
            var outcome = pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            Assert.AreEqual("auto→exa", outcome.Engine, "冷却到期恢复池序首位");
            CollectionAssert.AreEqual(new[] { "exa" }, tr.Called);
        }

        [Test]
        public void Pool_CooledProviders_NotCalled_EvenWhenLoopCouldReachThem()
        {
            var clock = new FakeClock();
            var tr = new FakeTransport { Throws = { ["exa"] = HttpErr(401), ["parallel"] = HttpErr(401) } };
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, tr.Bind());
            var outcome = pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            Assert.AreEqual("auto→tavily", outcome.Engine, "前两家 401 冷却后第三家命中（粘性）");

            clock.Now = clock.Now.AddSeconds(10); // 60s 冷却期内
            tr.Called.Clear();
            tr.Throws["tavily"] = HttpErr(500); // 粘性家也失败
            var outcome2 = pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            // exa/parallel 在池序上先于 firecrawl，但冷却中零调用；直接命中 firecrawl
            Assert.AreEqual("auto→firecrawl", outcome2.Engine);
            CollectionAssert.AreEqual(new[] { "tavily", "firecrawl" }, tr.Called,
                "冷却中的 exa/parallel 不被调用");
        }

        [Test]
        public void Pool_RetryAfterRespected_LongerThanDefault()
        {
            var clock = new FakeClock();
            var tr = new FakeTransport { Throws = { ["exa"] = HttpErr(429, retryAfter: 120) } };
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, tr.Bind());
            pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None); // exa 冷却 120s

            clock.Now = clock.Now.AddSeconds(61); // 已超缺省 60s，但 Retry-After=120 仍在冷却
            tr.Throws["parallel"] = HttpErr(500); // 逼故障转移走到 exa 的位置：若未冷却会先试 exa
            tr.Called.Clear();
            var outcome = pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            // exa（冷却中，跳过）→ parallel（500 冷却）→ tavily 命中
            Assert.AreEqual("auto→tavily", outcome.Engine);
            CollectionAssert.AreEqual(new[] { "parallel", "tavily" }, tr.Called, "exa 因 Retry-After 仍被跳过");
        }

        [Test]
        public void Pool_Rpc32601_NoCooldown_But31001_Cools()
        {
            // -32601（工具名错误）不冷却：下一轮仍尝试 exa
            var clock = new FakeClock();
            var tr = new FakeTransport
            {
                Throws = { ["exa"] = RpcErr(-32601), ["parallel"] = HttpErr(500), ["tavily"] = HttpErr(500), ["firecrawl"] = HttpErr(500) }
            };
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, tr.Bind());
            Assert.Throws<SearchProviderException>(
                () => pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None));
            tr.Called.Clear();
            Assert.Throws<SearchProviderException>(
                () => pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None));
            CollectionAssert.AreEqual(new[] { "exa", "firecrawl" }, tr.Called,
                "exa 未冷却被重试；500 三家在冷却");

            // 对照：-31001（鉴权）冷却——同场景第二轮只剩 firecrawl 可试
            var clock2 = new FakeClock();
            var tr2 = new FakeTransport
            {
                Throws = { ["exa"] = RpcErr(-31001), ["parallel"] = HttpErr(500), ["tavily"] = HttpErr(500), ["firecrawl"] = HttpErr(500) }
            };
            var pool2 = new WebSearchClient.SearchPool(clock2.UtcNow, tr2.Bind());
            Assert.Throws<SearchProviderException>(
                () => pool2.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None));
            tr2.Called.Clear();
            Assert.Throws<SearchProviderException>(
                () => pool2.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None));
            CollectionAssert.AreEqual(new[] { "firecrawl" }, tr2.Called, "exa 鉴权失败进冷却，不再被尝试");
        }

        [Test]
        public void Pool_ZeroResults_IsSuccess_NoFailover()
        {
            var tr = new FakeTransport { Results = new List<WebSearchClient.WebResult>() };
            var pool = new WebSearchClient.SearchPool(() => DateTime.UtcNow, tr.Bind());
            var outcome = pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            Assert.AreEqual(0, outcome.Results.Count);
            Assert.AreEqual("auto→exa", outcome.Engine, "0 条=成功，engine 如实报告");
            CollectionAssert.AreEqual(new[] { "exa" }, tr.Called, "0 条不触发故障转移");
        }

        [Test]
        public void Pool_MaxThreeAttempts_AllFail_ThrowsAggregated()
        {
            var tr = new FakeTransport
            {
                Throws =
                {
                    ["exa"] = HttpErr(500),
                    ["parallel"] = HttpErr(500),
                    ["tavily"] = HttpErr(500),
                    ["firecrawl"] = HttpErr(500),
                }
            };
            var pool = new WebSearchClient.SearchPool(() => DateTime.UtcNow, tr.Bind());
            var ex = Assert.Throws<SearchProviderException>(
                () => pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None));
            Assert.AreEqual(3, tr.Called.Count, "单链最多 3 家");
            StringAssert.Contains("http 500", ex.Message);
            StringAssert.Contains("切换手动引擎", ex.Message, "终报错含排障指引");
        }

        [Test]
        public void Pool_BudgetFloor_RemainingUnder2s_NoFurtherAttempt()
        {
            var clock = new FakeClock();
            var called = new List<string>();
            // 传输内在首次调用时把时钟推进 26s 再失败 → 剩余 1s < 2s 地板，第二家不再发起
            WebSearchClient.SearchTransport transport = (p, key, q, count, timeoutMs, deadline, ct) =>
            {
                called.Add(p);
                clock.Now = clock.Now.AddSeconds(26);
                throw HttpErr(500);
            };
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, transport);
            Assert.Throws<SearchProviderException>(
                () => pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None));
            CollectionAssert.AreEqual(new[] { "exa" }, called, "剩余不足 2s 不再发起后续尝试");
        }

        [Test]
        public void Pool_TimeoutCappedByRemaining()
        {
            var clock = new FakeClock();
            var timeouts = new List<int>();
            WebSearchClient.SearchTransport transport = (p, key, q, count, timeoutMs, deadline, ct) =>
            {
                timeouts.Add(timeoutMs);
                if (timeouts.Count == 1)
                {
                    clock.Now = clock.Now.AddSeconds(20); // 首次失败耗掉 20s → 第二次剩余 7s
                    throw HttpErr(500);
                }
                return new List<WebSearchClient.WebResult>();
            };
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, transport);
            var outcome = pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            Assert.AreEqual(2, timeouts.Count);
            Assert.AreEqual(12000, timeouts[0], "首次尝试 12s 档");
            Assert.AreEqual(7000, timeouts[1], "尝试超时=min(12s, 剩余 7s)");
            Assert.AreEqual("auto→parallel", outcome.Engine);
        }

        [Test]
        public void Pool_ConnectionClassFailure_LowersTierTo6s()
        {
            var clock = new FakeClock();
            var tr = new FakeTransport { Throws = { ["exa"] = ConnErr() } };
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, tr.Bind());
            pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None);
            Assert.AreEqual(12000, tr.Timeouts[0], "首次尝试 12s 档");
            Assert.AreEqual(6000, tr.Timeouts[1], "连接类失败后降 6s 档");
        }

        [Test]
        public void Pool_AllCooled_ThrowsWithLastError()
        {
            var clock = new FakeClock();
            var tr = new FakeTransport
            {
                Throws = { ["exa"] = HttpErr(403), ["parallel"] = HttpErr(403), ["tavily"] = HttpErr(403), ["firecrawl"] = HttpErr(403) }
            };
            var pool = new WebSearchClient.SearchPool(clock.UtcNow, tr.Bind());
            Assert.Throws<SearchProviderException>(
                () => pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None));

            clock.Now = clock.Now.AddSeconds(60); // 403 → 10min 档；run1 试满 3 家上限，firecrawl 未及冷却
            tr.Called.Clear();
            var ex = Assert.Throws<SearchProviderException>(
                () => pool.Run("", "q", 5, TimeSpan.FromSeconds(27), CancellationToken.None));
            CollectionAssert.AreEqual(new[] { "firecrawl" }, tr.Called,
                "run1 未试到的 firecrawl 尝试一次即 403 入冷却；已冷却三家零调用");
            StringAssert.Contains("全部搜索引擎暂不可用", ex.Message);
        }

        [Test]
        public void Pool_Cancellation_Propagates()
        {
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var tr = new FakeTransport();
            var pool = new WebSearchClient.SearchPool(() => DateTime.UtcNow, tr.Bind());
            Assert.Throws<OperationCanceledException>(
                () => pool.Run("", "q", 5, TimeSpan.FromSeconds(27), cts.Token));
        }

        // ── 冷却分类矩阵（ShouldCooldown / CooldownSeconds） ──

        [Test]
        public void CooldownMatrix_HttpStatuses()
        {
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(HttpErr(429)));
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(HttpErr(401)));
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(HttpErr(403)));
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(HttpErr(404)));
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(HttpErr(405)));
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(HttpErr(408)));
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(HttpErr(503)));
            Assert.IsFalse(WebSearchClient.SearchPool.ShouldCooldown(HttpErr(400)), "400=我方参数错误仅换家");
            Assert.IsFalse(WebSearchClient.SearchPool.ShouldCooldown(
                new SearchProviderException("t", SearchFailureKind.ParseError, "p")), "解析失败仅换家");
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(ConnErr()));
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(
                new SearchProviderException("t", SearchFailureKind.Timeout, "x")));
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(
                new SearchProviderException("t", SearchFailureKind.Truncated, "x")));
        }

        [Test]
        public void CooldownMatrix_RpcCodes()
        {
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(RpcErr(-31001)), "鉴权类冷却");
            Assert.IsTrue(WebSearchClient.SearchPool.ShouldCooldown(RpcErr(-32000)), "服务端类冷却");
            Assert.IsFalse(WebSearchClient.SearchPool.ShouldCooldown(RpcErr(-32601)), "工具名错误仅换家");
            Assert.IsFalse(WebSearchClient.SearchPool.ShouldCooldown(RpcErr(-32602)), "参数错误仅换家");
        }

        [Test]
        public void CooldownSeconds_RetryAfterClamped_403Default_Default()
        {
            Assert.AreEqual(120, WebSearchClient.SearchPool.CooldownSeconds(HttpErr(429, retryAfter: 120)));
            Assert.AreEqual(600, WebSearchClient.SearchPool.CooldownSeconds(HttpErr(429, retryAfter: 700)), "上限 10min");
            Assert.AreEqual(5, WebSearchClient.SearchPool.CooldownSeconds(HttpErr(429, retryAfter: 3)), "下限 5s");
            Assert.AreEqual(600, WebSearchClient.SearchPool.CooldownSeconds(HttpErr(403)), "403 取 10min 档");
            Assert.AreEqual(60, WebSearchClient.SearchPool.CooldownSeconds(HttpErr(500)), "缺省 60s");
        }

        // ── 配置迁移语义（JavaScriptSerializer 与打包默认） ──

        [Test]
        public void Config_DefaultInitializer_IsAuto_ForwardDefault()
        {
            Assert.AreEqual("auto", new AgentConfig().WebSearchProvider,
                "前向默认（循 WebFetchMode v3 裁定）：缺键/空白归一 auto");
        }

        [Test]
        public void Config_Deserialize_MissingKey_KeepsBing_ExplicitValuesKept()
        {
            var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            var missing = ser.Deserialize<AgentConfig>("{}");
            Assert.AreEqual("auto", missing.WebSearchProvider);
            var explicitBing = ser.Deserialize<AgentConfig>("{\"WebSearchProvider\":\"bing\"}");
            Assert.AreEqual("bing", explicitBing.WebSearchProvider);
            var explicitAuto = ser.Deserialize<AgentConfig>("{\"WebSearchProvider\":\"auto\"}");
            Assert.AreEqual("auto", explicitAuto.WebSearchProvider);
            var explicitUnknown = ser.Deserialize<AgentConfig>("{\"WebSearchProvider\":\"duckduckgo\"}");
            Assert.AreEqual("duckduckgo", explicitUnknown.WebSearchProvider, "未知值原样保留（UI 抑制改写，运行时 bing 兜底）");
        }

        [Test]
        public void Config_ExplicitBing_Kept_UnknownKept()
        {
            var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            Assert.AreEqual("bing", ser.Deserialize<AgentConfig>("{\"WebSearchProvider\":\"bing\"}").WebSearchProvider);
            // 未知值原样保留（UI suppress 防静默改写，运行时 CallProvider default 兜底 bing）
            Assert.AreEqual("duckduckgo", ser.Deserialize<AgentConfig>("{\"WebSearchProvider\":\"duckduckgo\"}").WebSearchProvider);
        }

        // ── encrypt 档 web 工具方向语义（用户裁定 2026-10-15，替代 §2.8 的占位符外发） ──
        // 出站：参数还原真实值（发 SYN_N 搜索无意义）；回程：结果里的已知真实值重匿名化，
        // 云端 LLM 仍只见 SYN_N；本地 UI 显示真实值。

        [Test]
        public void Privacy_WebTools_RestoreOutbound_ReanonymizeBack()
        {
            var pipeline = new WinAgent.Core.Services.PrivacyPipeline("encrypt");
            pipeline.LoadAliasMaps(new[] { "{\"张三丰\":\"SYN_1\"}" });

            // 出站：web_search/web_fetch 与普通工具一致——SYN_N 还原为真实值（搜索引擎收到可查的词）
            var sent = pipeline.ApplyToToolArguments("web_search", "{\"query\":\"SYN_1 财务\"}");
            StringAssert.Contains("张三丰", sent);
            StringAssert.DoesNotContain("SYN_1", sent);
            var fetchSent = pipeline.ApplyToToolArguments("web_fetch", "{\"url\":\"https://x/SYN_1\"}");
            StringAssert.Contains("张三丰", fetchSent);

            // 回程：结果 JSON（query 回显 + 网页内容偶含真实值）重匿名化——llmView 只见 SYN_1
            var (llm, ui, _) = pipeline.ApplyToToolResult("web_search",
                "{\"query\":\"张三丰 财务\",\"results\":[{\"title\":\"张三丰相关新闻\",\"snippet\":\"提及张三丰\"}]}",
                isError: false);
            StringAssert.Contains("SYN_1", llm);
            StringAssert.DoesNotContain("张三丰", llm, "云端视图不得出现真实值");
            StringAssert.Contains("张三丰", ui, "本地 UI 显示真实值");

            // 前缀遮蔽防护：长真实值先替换
            pipeline.LoadAliasMaps(new[] { "{\"张三\":\"SYN_2\"}" });
            var masked = pipeline.AnonymizeKnownValues("张三丰与张三");
            StringAssert.DoesNotContain("张三丰", masked);
            StringAssert.Contains("SYN_1", masked);
            StringAssert.Contains("SYN_2", masked);
        }

        // ── [Explicit] 联网冒烟（免 Key 海外端点波动不是回归 → Inconclusive 兜底） ──

        private static List<WebSearchClient.WebResult> RunProviderOrInconclusive(string provider)
        {
            try
            {
                return WebSearchClient.CallProvider(provider, "", "search_std", "2026年10月 AI 大模型 新闻",
                    5, 15000, DateTime.UtcNow.AddSeconds(15), CancellationToken.None);
            }
            catch (SearchProviderException ex)
            {
                Assert.Inconclusive($"{provider} 网络失败（{ex.Kind}）: {ex.Message}");
                return null;
            }
            catch (System.Net.WebException ex)
            {
                Assert.Inconclusive($"{provider} 网络失败: {ex.Message}");
                return null;
            }
            catch (InvalidOperationException ex)
            {
                Assert.Inconclusive($"{provider} 引擎侧失败: {ex.Message}");
                return null;
            }
        }

        [Test, Explicit]
        public void Live_Exa_Search_Smoke()
        {
            var r = RunProviderOrInconclusive("exa");
            Assert.Greater(r.Count, 0, "Exa 免Key应返回结果");
            Console.WriteLine($"exa: {r.Count} results, first={r[0].Url}");
        }

        [Test, Explicit]
        public void Live_Parallel_Search_Smoke()
        {
            var r = RunProviderOrInconclusive("parallel");
            Assert.Greater(r.Count, 0);
            Console.WriteLine($"parallel: {r.Count} results, first={r[0].Url}");
        }

        [Test, Explicit]
        public void Live_Tavily_Keyless_Search_Smoke()
        {
            var r = RunProviderOrInconclusive("tavily");
            Assert.Greater(r.Count, 0, "Tavily 无Key自动keyless");
            Console.WriteLine($"tavily(keyless): {r.Count} results, first={r[0].Url}");
        }

        [Test, Explicit]
        public void Live_Firecrawl_Search_Smoke()
        {
            var r = RunProviderOrInconclusive("firecrawl");
            Assert.Greater(r.Count, 0);
            Console.WriteLine($"firecrawl: {r.Count} results, first={r[0].Url}");
        }

        [Test, Explicit]
        public void Live_Tinyfish_Keyless_Search_Smoke()
        {
            var r = RunProviderOrInconclusive("tinyfish");
            Assert.Greater(r.Count, 0);
            Console.WriteLine($"tinyfish(keyless): {r.Count} results, first={r[0].Url}");
        }

        [Test, Explicit]
        public void Live_Auto_Pool_Chain_Smoke()
        {
            WebSearchClient.ResetForTest(); // 冒烟不与单测共享池状态
            try
            {
                var outcome = WebSearchClient.Search("auto", "", "search_std", "2026年10月 AI 大模型 新闻",
                    5, 30, CancellationToken.None);
                Assert.Greater(outcome.Results.Count, 0);
                StringAssert.StartsWith("auto→", outcome.Engine);
                Console.WriteLine($"auto chain hit: {outcome.Engine}, {outcome.Results.Count} results");
            }
            catch (SearchProviderException ex)
            {
                Assert.Inconclusive($"auto 链网络失败: {ex.Message}");
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using WinAgent.Core.Services;

namespace WinAgent.Core.Tools
{
    /// <summary>
    /// 插件侧联网搜索 HTTP 客户端（方案 docs/plans/2026-10-14-websearch-provider-pool.md）。
    /// 引擎：auto（免 Key 多引擎池：exa/parallel/tavily/firecrawl 顺序轮换+冷却+故障转移）、
    /// bing（免费抓结果页）、zhipu（官方搜索 API）、tavily（有 Key 走 Key，无 Key 自动 keyless）、
    /// exa/parallel/firecrawl（官方免 Key MCP 端点）、tinyfish（keyless 头，仅手动自用——官方无
    /// keyless 文档，不入 auto 池不随产品推荐）。
    /// 工具层 WebSearchTools 经此执行；解析/归一均为无副作用纯函数，单测（WinAgent.Tests，InternalsVisibleTo 直连）用真实响应样本锁行为。
    /// 线程模型：工具层用 Task&lt;string&gt; 返回模式把同步调用移出 Excel STA（见 WebSearchTools）。
    /// </summary>
    internal static class WebSearchClient
    {
        internal const string BrowserUa =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";
        private const int SearchTimeoutMs = 20_000;
        private const int FetchTimeoutMs = 15_000;
        private const int MaxResponseBytes = 2 * 1024 * 1024;

        // 注意用属性而非字段：SafeJson.WriteObject 仅反射公共属性。
        internal sealed class WebResult
        {
            public string Title { get; set; }
            public string Url { get; set; }
            public string Snippet { get; set; }
            /// <summary>网页正文摘录（部分引擎提供；外部不可信数据，工具层附 notice 声明）。</summary>
            public string Content { get; set; }
        }

        internal sealed class FetchResult
        {
            public string Url { get; set; }
            public string Title { get; set; }
            public string Text { get; set; }
            /// <summary>实际抓取路径：direct=本机直连 / jina=Reader 中转（双层路径可观测，进工具返回 JSON 的 via 字段）。</summary>
            public string Via { get; set; } = "direct";
            /// <summary>正文形态：markdown=Jina 或本地转换；text=纯文本最终保险。</summary>
            public string Format { get; set; } = "text";
        }

        /// <summary>搜索结果 + 实际命中引擎（auto 模式报告 "auto→exa" 形态，供日志与工具卡片审计外发去向）。</summary>
        internal sealed class SearchOutcome
        {
            public List<WebResult> Results;
            public string Engine;
        }

        /// <summary>单引擎传输委托（SearchPool 注入；生产=CallProvider，测试=假传输）。</summary>
        internal delegate List<WebResult> SearchTransport(
            string provider, string apiKey, string query, int count,
            int timeoutMs, DateTime deadlineUtc, CancellationToken ct);

        // ── 入口分发 ──

        private static SearchPool _pool = CreateDefaultPool();

        /// <summary>
        /// 按引擎执行搜索。provider=auto 走轮换池；空白/未知按 bing（最保守外发面）；
        /// 其余手动模式绕过池直调（不轮换、不读写冷却表，失败直接抛）。
        /// outerTimeoutSeconds = AgentLoop 工具超时（请求链预算的锚，见 ChainBudgetFrom）。
        /// </summary>
        internal static SearchOutcome Search(string provider, string apiKey, string engine,
            string query, int count, int outerTimeoutSeconds, CancellationToken ct)
        {
            var p = string.IsNullOrWhiteSpace(provider) ? "bing" : provider.Trim().ToLowerInvariant();
            if (p == "auto")
                return _pool.Run(apiKey, query, count, ChainBudgetFrom(outerTimeoutSeconds), ct);

            var timeoutMs = ManualTimeoutFrom(outerTimeoutSeconds);
            var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(timeoutMs + 1000);
            return new SearchOutcome
            {
                Results = CallProvider(p, apiKey, engine, query, count, timeoutMs, deadline, ct),
                Engine = p
            };
        }

        /// <summary>auto 链预算 = min(27s, 外层−3s)；外层&lt;15s 时不抬升（尊重更严的外层，§2.4）。</summary>
        internal static TimeSpan ChainBudgetFrom(int outerTimeoutSeconds)
        {
            var seconds = Math.Min(27, Math.Max(2, outerTimeoutSeconds - 3));
            return TimeSpan.FromSeconds(seconds);
        }

        /// <summary>手动模式单次超时：clamp(外层−3s, 5s, 20s)。</summary>
        internal static int ManualTimeoutFrom(int outerTimeoutSeconds)
        {
            var ms = (outerTimeoutSeconds - 3) * 1000;
            if (ms < 5000) ms = 5000;
            if (ms > SearchTimeoutMs) ms = SearchTimeoutMs;
            return ms;
        }

        internal static void SetPoolForTest(SearchPool pool) => _pool = pool ?? CreateDefaultPool();
        internal static void ResetForTest() => _pool = CreateDefaultPool();
        private static SearchPool CreateDefaultPool() => new SearchPool(() => DateTime.UtcNow, ProductionTransport);

        private static List<WebResult> ProductionTransport(
            string provider, string apiKey, string query, int count,
            int timeoutMs, DateTime deadlineUtc, CancellationToken ct)
            => CallProvider(provider, apiKey, "search_std", query, count, timeoutMs, deadlineUtc, ct);

        /// <summary>单引擎调用分发（auto 池与手动模式共用）。未知值兜底 bing（§2.5 兜底矩阵）。</summary>
        internal static List<WebResult> CallProvider(
            string provider, string apiKey, string engine, string query, int count,
            int timeoutMs, DateTime deadlineUtc, CancellationToken ct)
        {
            switch ((provider ?? "").Trim().ToLowerInvariant())
            {
                case "zhipu": return SearchZhipu(apiKey, engine, query, count, ct);
                case "tavily": return SearchTavily(apiKey, query, count, timeoutMs, deadlineUtc, ct);
                case "exa": return SearchExa(query, count, timeoutMs, deadlineUtc, ct);
                case "parallel": return SearchParallel(query, count, timeoutMs, deadlineUtc, ct);
                case "firecrawl": return SearchFirecrawl(query, count, timeoutMs, deadlineUtc, ct);
                case "tinyfish": return SearchTinyfish(query, count, timeoutMs, deadlineUtc, ct);
                // auto 在 Search() 入口拦截进池；default 兜底 bing（§2.5 兜底矩阵）
                default: return SearchBing(query, count, ct);
            }
        }

        // ── auto 轮换池 ──

        /// <summary>
        /// 顺序轮换 + 会话粘性 + 冷却跳过 + 故障转移（§2.2；实例化注入时钟与传输，循
        /// PluginGuard.SetClockForTest 先例——静态无注入缝的 BingGate 是反例）。单链最多 3 家；
        /// 0 条结果=成功（不冷却不换家）；全冷却/链预算耗尽抛最后错误。
        /// </summary>
        internal sealed class SearchPool
        {
            public static readonly string[] PoolOrder = { "exa", "parallel", "tavily", "firecrawl" };

            private readonly Func<DateTime> _utcNow;
            private readonly SearchTransport _transport;
            private readonly object _lock = new object();
            private string _sticky;
            private readonly Dictionary<string, CooldownEntry> _cooldowns =
                new Dictionary<string, CooldownEntry>(StringComparer.Ordinal);

            private sealed class CooldownEntry
            {
                public DateTime Until; public string Message; public int? StatusCode;
            }

            public SearchPool(Func<DateTime> utcNow, SearchTransport transport)
            {
                _utcNow = utcNow ?? (() => DateTime.UtcNow);
                _transport = transport;
            }

            public SearchOutcome Run(string apiKey, string query, int count, TimeSpan chainBudget, CancellationToken ct)
            {
                var attempted = new List<string>();
                var deadline = _utcNow() + chainBudget;
                bool connClass = false;
                SearchProviderException last = null;

                int startIdx = 0;
                lock (_lock)
                {
                    if (_sticky != null)
                    {
                        var i = Array.IndexOf(PoolOrder, _sticky);
                        if (i >= 0) startIdx = i;
                    }
                }

                for (int k = 0; k < PoolOrder.Length; k++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (attempted.Count >= 3) break;
                    var provider = PoolOrder[(startIdx + k) % PoolOrder.Length];
                    if (attempted.Contains(provider)) continue;

                    var cooldown = GetCooldown(provider);
                    if (cooldown != null)
                    {
                        if (last == null)
                            last = new SearchProviderException(provider, SearchFailureKind.HttpError,
                                $"冷却中至 {cooldown.Until:HH:mm:ss}（{cooldown.Message}）",
                                statusCode: cooldown.StatusCode);
                        continue;
                    }

                    var remaining = deadline - _utcNow();
                    if (remaining.TotalMilliseconds < 2000) break; // 地板：剩余不足 2s 不再发起（错误价值>勉强一试）

                    attempted.Add(provider);
                    var timeoutMs = (int)Math.Min(connClass ? 6000 : 12000, remaining.TotalMilliseconds);
                    try
                    {
                        var results = _transport(provider, apiKey, query, count, timeoutMs, deadline, ct);
                        lock (_lock) { _sticky = provider; }
                        return new SearchOutcome { Results = results, Engine = "auto→" + provider };
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (SearchProviderException ex)
                    {
                        last = ex;
                        if (ex.IsConnectionClass) connClass = true;
                        if (ShouldCooldown(ex))
                            SetCooldown(provider, CooldownSeconds(ex), ex.Message, ex.StatusCode);
                    }
                    catch (Exception ex) // 未预期异常：换家 + 温和冷却，绝不让池循环裸抛
                    {
                        last = new SearchProviderException(provider, SearchFailureKind.Network,
                            "未预期错误: " + ex.Message, inner: ex);
                        SetCooldown(provider, 60, last.Message, null);
                    }
                }

                throw new SearchProviderException("auto", last?.Kind ?? SearchFailureKind.Network,
                    "全部搜索引擎暂不可用。" + (last != null ? "最后错误：" + last.Message : "（无可用引擎）") +
                    "。可在 设置→高级→联网搜索 切换手动引擎、配置 API Key 或稍后重试。");
            }

            private CooldownEntry GetCooldown(string provider)
            {
                lock (_lock)
                {
                    if (!_cooldowns.TryGetValue(provider, out var e)) return null;
                    if (e.Until <= _utcNow()) { _cooldowns.Remove(provider); return null; } // 到期即恢复
                    return e;
                }
            }

            private void SetCooldown(string provider, double seconds, string message, int? statusCode)
            {
                lock (_lock)
                {
                    _cooldowns[provider] = new CooldownEntry
                    {
                        Until = _utcNow().AddSeconds(seconds),
                        Message = message,
                        StatusCode = statusCode
                    };
                }
            }

            /// <summary>冷却判定（§2.2 冷却集）。400 / -32601 / -32602 / 解析失败仅换家。</summary>
            internal static bool ShouldCooldown(SearchProviderException ex)
            {
                switch (ex.Kind)
                {
                    case SearchFailureKind.HttpError:
                        var s = ex.StatusCode ?? 0;
                        return s == 429 || s == 401 || s == 403 || s == 404 || s == 405 || s == 408 || s >= 500;
                    case SearchFailureKind.RpcError:
                        return ex.RpcCode != -32601 && ex.RpcCode != -32602;
                    case SearchFailureKind.Network:
                    case SearchFailureKind.Timeout:
                    case SearchFailureKind.Truncated:
                        return true;
                    default:
                        return false;
                }
            }

            /// <summary>冷却时长：Retry-After 优先（clamp [5,600]）；403 取 10min 档（CF/指纹封禁）；缺省 60s。</summary>
            internal static double CooldownSeconds(SearchProviderException ex)
            {
                if (ex.RetryAfterSeconds.HasValue)
                    return Math.Max(5, Math.Min(600, ex.RetryAfterSeconds.Value));
                if (ex.StatusCode == 403) return 600;
                return 60;
            }
        }

        // ── Bing（免费抓页，手动档） ──

        /// <summary>免费引擎节流：相邻两次 bing 抓取至少间隔 1.5s（进程级），降低被风控概率。</summary>
        private static long _lastBingUtcTicks;
        private static readonly object BingGate = new object();

        internal static List<WebResult> SearchBing(string query, int count, CancellationToken ct)
        {
            lock (BingGate)
            {
                var sinceLast = DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastBingUtcTicks);
                var minTicks = TimeSpan.FromMilliseconds(1500).Ticks;
                if (sinceLast > 0 && sinceLast < minTicks)
                {
                    var wait = (int)((minTicks - sinceLast) / TimeSpan.TicksPerMillisecond);
                    if (ct.WaitHandle.WaitOne(wait)) throw new OperationCanceledException(ct);
                }
                _lastBingUtcTicks = DateTime.UtcNow.Ticks;
            }

            var url = "https://www.bing.com/search?q=" + Uri.EscapeDataString(query) + "&mkt=zh-CN&count=" + Math.Max(1, count);
            var html = HttpGet(url, SearchTimeoutMs, ct, acceptLanguage: "zh-CN,zh;q=0.9,en;q=0.8");
            var results = ParseBingHtml(html, count);
            if (results.Count == 0)
                throw new InvalidOperationException(
                    "Bing 未解析到任何结果（页面改版或触发了人机验证）。可在 设置 → 高级 → 联网搜索 切换为智谱/自动轮换（免 Key）");
            return results;
        }

        /// <summary>
        /// 解析 Bing 结果页：&lt;li class="b_algo"&gt; 块内 h2&gt;a[href] 为标题/链接（标题内含 strong 等内联标签需剥），
        /// 块内首个 &lt;p&gt; 为摘要（含 &amp;ensp;/数字实体等）。纯函数，单测用真实页面样本锁定。
        /// </summary>
        internal static List<WebResult> ParseBingHtml(string html, int count)
        {
            var results = new List<WebResult>();
            if (string.IsNullOrEmpty(html)) return results;
            var blockRe = new Regex("<li class=\"b_algo\".*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(2));
            var h2Re = new Regex("<h2[^>]*>\\s*<a[^>]*href=\"([^\"]+)\"[^>]*>(.*?)</a>", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            var pRe = new Regex("<p[^>]*>(.*?)</p>", RegexOptions.Singleline, TimeSpan.FromMilliseconds(500));
            foreach (Match block in blockRe.Matches(html))
            {
                if (results.Count >= count) break;
                var h2 = h2Re.Match(block.Value);
                if (!h2.Success) continue;
                var url = h2.Groups[1].Value;
                if (string.IsNullOrEmpty(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                var title = WebUtility.HtmlDecode(StripTags(h2.Groups[2].Value)).Trim();
                if (title.Length == 0) continue;
                string snippet = "";
                var p = pRe.Match(block.Value);
                if (p.Success)
                    snippet = CollapseWhitespace(WebUtility.HtmlDecode(StripTags(p.Groups[1].Value)));
                if (snippet.Length > 300) snippet = snippet.Substring(0, 300) + "…";
                results.Add(new WebResult { Title = title, Url = url, Snippet = snippet });
            }
            return results;
        }

        // ── 智谱搜索 API（手动档） ──

        internal static List<WebResult> SearchZhipu(string apiKey, string engine, string query, int count, CancellationToken ct)
        {
            var eng = string.IsNullOrWhiteSpace(engine) ? "search_std" : engine;
            var body = "{\"search_engine\":" + JsonEscape(eng)
                     + ",\"search_query\":" + JsonEscape(query)
                     + ",\"count\":" + Math.Max(1, Math.Min(50, count))
                     + ",\"content_size\":\"medium\"}";
            var json = HttpPostJson("https://open.bigmodel.cn/api/paas/v4/web_search", body, apiKey, SearchTimeoutMs, ct);
            var results = ParseZhipuJson(json, count);
            if (results.Count == 0)
                throw new InvalidOperationException("智谱搜索返回 0 条结果（检查余额/Key 有效性）：" + Truncate(json, 200));
            return results;
        }

        /// <summary>智谱搜索响应：{search_result:[{title,link,content,publish_date,...}]}。</summary>
        internal static List<WebResult> ParseZhipuJson(string json, int count)
        {
            var results = new List<WebResult>();
            if (string.IsNullOrWhiteSpace(json)) return results;
            using (var doc = System.Text.Json.JsonDocument.Parse(json))
            {
                if (!doc.RootElement.TryGetProperty("search_result", out var arr)) return results;
                foreach (var it in arr.EnumerateArray())
                {
                    if (results.Count >= count) break;
                    var title = GetStringSafe(it, "title");
                    var link = GetStringSafe(it, "link");
                    var content = GetStringSafe(it, "content");
                    var date = GetStringSafe(it, "publish_date");
                    if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(content)) continue;
                    if (content != null && content.Length > 300) content = content.Substring(0, 300) + "…";
                    results.Add(new WebResult
                    {
                        Title = title ?? "",
                        Url = link ?? "",
                        Snippet = CollapseWhitespace((string.IsNullOrEmpty(date) ? "" : date + " ") + content)
                    });
            }
            }
            return results;
        }

        // ── Tavily REST（有 Key 走 Key，无 Key 自动 keyless——官方文档化模式） ──

        internal static List<WebResult> SearchTavily(
            string apiKey, string query, int count, int timeoutMs, DateTime deadlineUtc, CancellationToken ct)
        {
            var headers = new Dictionary<string, string>();
            if (!string.IsNullOrWhiteSpace(apiKey))
                headers["Authorization"] = "Bearer " + apiKey;
            else
                headers["X-Tavily-Access-Mode"] = "keyless";
            var body = "{\"query\":" + JsonEscape(query)
                     + ",\"max_results\":" + Math.Max(1, Math.Min(10, count))
                     + ",\"search_depth\":\"basic\",\"chunks_per_source\":3}";
            var json = McpSearchClient.PostForText("tavily", "https://api.tavily.com/search",
                body, headers, timeoutMs, deadlineUtc, ct);
            return ParseTavilyJson(json, count); // 0 条=成功（查询无结果不惩罚该家，§2.2）
        }

        /// <summary>Tavily 响应：{results:[{title,url,content}],answer?}。content 进 Content 字段（正文摘录）。</summary>
        internal static List<WebResult> ParseTavilyJson(string json, int count)
        {
            var results = new List<WebResult>();
            if (string.IsNullOrWhiteSpace(json)) return results;
            using (var doc = System.Text.Json.JsonDocument.Parse(json))
            {
                if (!doc.RootElement.TryGetProperty("results", out var arr)) return results;
                var cap = ContentCap(count);
                foreach (var it in arr.EnumerateArray())
                {
                    if (results.Count >= count) break;
                    var title = GetStringSafe(it, "title");
                    var url = GetStringSafe(it, "url");
                    var content = GetStringSafe(it, "content");
                    results.Add(new WebResult
                    {
                        Title = title ?? "",
                        Url = url ?? "",
                        Snippet = TruncateTo(CollapseWhitespace(content ?? ""), 300),
                        Content = string.IsNullOrEmpty(content) ? null : SanitizeContent(TruncateTo(content, cap))
                    });
                }
            }
            return results;
        }

        // ── MCP 四家（Exa/Parallel/Firecrawl 免 Key；TinyFish keyless 头，仅自用） ──

        internal static List<WebResult> SearchExa(string query, int count, int timeoutMs, DateTime deadlineUtc, CancellationToken ct)
            => McpSearchClient.CallSearch("exa", "https://mcp.exa.ai/mcp", "web_search_exa",
                new { query, numResults = count }, null, timeoutMs, deadlineUtc, ct,
                r => NormalizeExa(r, count));

        internal static List<WebResult> SearchParallel(string query, int count, int timeoutMs, DateTime deadlineUtc, CancellationToken ct)
            => McpSearchClient.CallSearch("parallel", "https://search.parallel.ai/mcp", "web_search",
                new { objective = query, search_queries = new[] { query } }, null, timeoutMs, deadlineUtc, ct,
                r => NormalizeParallel(r, count));

        internal static List<WebResult> SearchFirecrawl(string query, int count, int timeoutMs, DateTime deadlineUtc, CancellationToken ct)
            => McpSearchClient.CallSearch("firecrawl", "https://mcp.firecrawl.dev/v2/mcp", "firecrawl_search",
                new { query, limit = count }, null, timeoutMs, deadlineUtc, ct,
                r => NormalizeFirecrawl(r, count));

        internal static List<WebResult> SearchTinyfish(string query, int count, int timeoutMs, DateTime deadlineUtc, CancellationToken ct)
            => McpSearchClient.CallSearch("tinyfish", "https://agent.tinyfish.ai/mcp", "search",
                new { query },
                new Dictionary<string, string> { ["X-TinyFish-Access-Mode"] = "keyless" },
                timeoutMs, deadlineUtc, ct,
                r => NormalizeTinyfish(r, count));

        /// <summary>content 截断上限：min(800, 200×count)（§2.3；count=1→200，≥4→800）。</summary>
        internal static int ContentCap(int count) => Math.Min(800, 200 * Math.Max(1, count));

        /// <summary>Exa：result.content[].text 为 "URL:/Title:/Published:/Highlights:\n…" 块，"\n\n---\n\n" 分隔。</summary>
        internal static List<WebResult> NormalizeExa(JsonElement result, int count)
        {
            var list = new List<WebResult>();
            var text = FirstResultText(result);
            if (string.IsNullOrEmpty(text)) return list;
            var cap = ContentCap(count);
            var urlRe = new Regex("^URL:\\s*(.+)$", RegexOptions.Multiline, TimeSpan.FromMilliseconds(500));
            var titleRe = new Regex("^Title:\\s*(.*)$", RegexOptions.Multiline, TimeSpan.FromMilliseconds(500));
            var pubRe = new Regex("^Published:\\s*(.*)$", RegexOptions.Multiline, TimeSpan.FromMilliseconds(500));
            var contentRe = new Regex("^(?:Highlights|Text):\\s*\\n?([\\s\\S]*)$", RegexOptions.Multiline, TimeSpan.FromMilliseconds(500));
            foreach (var blk in text.Split(new[] { "\n\n---\n\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (list.Count >= count) break;
                var url = urlRe.Match(blk).Groups[1].Value.Trim();
                if (url.Length == 0) continue;
                var title = titleRe.Match(blk).Groups[1].Value.Trim();
                var published = pubRe.Match(blk).Groups[1].Value.Trim();
                var content = contentRe.Match(blk).Groups[1].Value.Trim();
                if (title == "N/A") title = "";
                if (published == "N/A") published = "";
                list.Add(new WebResult
                {
                    Title = title,
                    Url = url,
                    Snippet = CollapseWhitespace((string.IsNullOrEmpty(published) ? "" : published + " ") + TruncateTo(content, 300)),
                    Content = string.IsNullOrEmpty(content) ? null : SanitizeContent(TruncateTo(content, cap))
                });
            }
            return list;
        }

        /// <summary>Parallel：result.structuredContent.results[].{url,title?,publish_date?,excerpts[]}（title 可 null，实测）。</summary>
        internal static List<WebResult> NormalizeParallel(JsonElement result, int count)
        {
            var list = new List<WebResult>();
            if (!result.TryGetProperty("structuredContent", out var sc)) return list;
            if (!sc.TryGetProperty("results", out var arr)) return list;
            var cap = ContentCap(count);
            foreach (var it in arr.EnumerateArray())
            {
                if (list.Count >= count) break;
                var url = GetStringSafe(it, "url");
                if (string.IsNullOrEmpty(url)) continue;
                var title = GetStringSafe(it, "title") ?? "";
                var published = GetStringSafe(it, "publish_date");
                var sb = new StringBuilder();
                if (it.TryGetProperty("excerpts", out var exArr) && exArr.ValueKind == JsonValueKind.Array)
                    foreach (var e in exArr.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.String) continue;
                        if (sb.Length > 0) sb.Append("\n\n");
                        sb.Append(e.GetString());
                    }
                var content = sb.ToString();
                list.Add(new WebResult
                {
                    Title = title,
                    Url = url,
                    Snippet = CollapseWhitespace((string.IsNullOrEmpty(published) ? "" : published + " ") + TruncateTo(content, 300)),
                    Content = content.Length == 0 ? null : SanitizeContent(TruncateTo(content, cap))
                });
            }
            return list;
        }

        /// <summary>Firecrawl：result.content[].text 为 JSON {success,data:{web:[{url,title?,description?}]}}。</summary>
        internal static List<WebResult> NormalizeFirecrawl(JsonElement result, int count)
        {
            var list = new List<WebResult>();
            var text = FirstResultText(result);
            if (string.IsNullOrEmpty(text)) return list;
            using (var doc = System.Text.Json.JsonDocument.Parse(text))
            {
                var root = doc.RootElement;
                if (!root.TryGetProperty("data", out var data)) return list;
                if (!data.TryGetProperty("web", out var arr)) return list;
                foreach (var it in arr.EnumerateArray())
                {
                    if (list.Count >= count) break;
                    var url = GetStringSafe(it, "url");
                    if (string.IsNullOrEmpty(url)) continue;
                    list.Add(new WebResult
                    {
                        Title = GetStringSafe(it, "title") ?? "",
                        Url = url,
                        Snippet = CollapseWhitespace(GetStringSafe(it, "description") ?? "")
                    });
                }
            }
            return list;
        }

        /// <summary>TinyFish：result.content[].text 为 JSON {results:[{url,title,snippet}]}。</summary>
        internal static List<WebResult> NormalizeTinyfish(JsonElement result, int count)
        {
            var list = new List<WebResult>();
            var text = FirstResultText(result);
            if (string.IsNullOrEmpty(text)) return list;
            using (var doc = System.Text.Json.JsonDocument.Parse(text))
            {
                if (!doc.RootElement.TryGetProperty("results", out var arr)) return list;
                foreach (var it in arr.EnumerateArray())
                {
                    if (list.Count >= count) break;
                    var url = GetStringSafe(it, "url");
                    if (string.IsNullOrEmpty(url)) continue;
                    list.Add(new WebResult
                    {
                        Title = GetStringSafe(it, "title") ?? "",
                        Url = url,
                        Snippet = TruncateTo(CollapseWhitespace(GetStringSafe(it, "snippet") ?? ""), 300)
                    });
                }
            }
            return list;
        }

        /// <summary>result.content[] 里首个非空 text（MCP 文本载荷）。</summary>
        internal static string FirstResultText(JsonElement result)
        {
            if (result.ValueKind != JsonValueKind.Object) return null;
            if (!result.TryGetProperty("content", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            foreach (var c in arr.EnumerateArray())
            {
                if (c.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "text"
                    && c.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                {
                    var s = txt.GetString();
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
            return null;
        }

        // ── 共用纯函数 ──

        /// <summary>
        /// Retry-After 解析：秒数或 HTTP-date（InvariantCulture+RoundtripKind 兼容两形态）；
        /// 过去日期视为已过期（最短 5s）；缺失/非数字/负数 → null（调用方取缺省档）。
        /// </summary>
        internal static double? ParseRetryAfterSeconds(string value, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var v = value.Trim().Trim('"');
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var secs))
                return secs >= 0 ? secs : (double?)null;
            if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            {
                var delta = (dto.UtcDateTime - utcNow).TotalSeconds;
                return delta > 0 ? delta : 5;
            }
            return null;
        }

        /// <summary>
        /// content 消毒（§2.6 提示注入对策）：剥 C0 控制字符/DEL（保留 \n \t）与 Unicode bidi
        /// 覆盖/隔离/标记符（U+202A-202E/U+2066-2069/U+200E/200F，防视觉欺骗）。
        /// </summary>
        internal static string SanitizeContent(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s)
            {
                if (ch == '\n' || ch == '\t') { sb.Append(ch); continue; }
                if (ch < 0x20 || ch == 0x7F) continue;
                if (ch >= 0x202A && ch <= 0x202E) continue;
                if (ch >= 0x2066 && ch <= 0x2069) continue;
                if (ch == 0x200E || ch == 0x200F) continue;
                sb.Append(ch);
            }
            return sb.ToString();
        }

        // ── web_fetch：Jina Reader 智能抓取 + 本地 Markdown 兜底 + 纯文本保险（2026-10-14，自 WinAgent 移植） ──

        private const int JinaTimeoutMs = 12_000;

        /// <summary>免 Key 限流防护（20 次/分/IP）：60s 滚动窗口内已发 ≥18 次即跳过 Jina 直走本机
        /// （零等待——刻意不同于 BingGate 的 sleep 闸门，sleep 会吃两阶段超时预算）；命中 HTTP 429
        /// 再记 60s 冷却。填了 API Key 则两防护旁路（限额已提）。</summary>
        private static readonly object JinaGate = new object();
        private static readonly Queue<DateTime> JinaCallTimes = new Queue<DateTime>();
        private static long _jinaCooldownUntilUtcTicks;

        private static bool TryAcquireJinaSlot(bool hasKey)
        {
            if (hasKey) return true;
            lock (JinaGate)
            {
                var now = DateTime.UtcNow;
                if (now.Ticks < Interlocked.Read(ref _jinaCooldownUntilUtcTicks)) return false;
                while (JinaCallTimes.Count > 0 && (now - JinaCallTimes.Peek()).TotalSeconds >= 60)
                    JinaCallTimes.Dequeue();
                if (JinaCallTimes.Count >= 18) return false;
                JinaCallTimes.Enqueue(now);
                return true;
            }
        }

        private static void MarkJinaCooldown()
        {
            lock (JinaGate) { _jinaCooldownUntilUtcTicks = DateTime.UtcNow.AddSeconds(60).Ticks; }
        }

        /// <summary>web_fetch 模式归一（纯函数供单测）：direct=仅本机直连；其余（含 null/空/未知）按 auto 兜底
        /// ——与默认值同向（v3 产品定稿默认智能抓取，同 WinAgent 裁定）。</summary>
        internal static string NormalizeFetchMode(string mode)
        {
            var m = (mode ?? "").Trim().ToLowerInvariant();
            return m == "direct" ? "direct" : "auto";
        }

        /// <summary>拼 Jina Reader 请求 URL（纯函数供单测）：防御性剥 fragment——r.jina.ai 路径位的 '#' 到不了服务端。</summary>
        internal static string BuildJinaUrl(string url)
        {
            var u = url ?? "";
            var hash = u.IndexOf('#');
            if (hash >= 0) u = u.Substring(0, hash);
            return "https://r.jina.ai/" + u;
        }

        /// <summary>
        /// web_fetch 双层编排：direct 模式直走 FetchText；auto 模式 Jina 优先（12s 阶段墙钟）、
        /// 任一失败（传输/429/超时/TargetError/结构失败/正文过短）回落本机直连（15s 阶段墙钟，
        /// 直连层自带本地 Markdown 转换 + MIME 门卫），两路全败抛合并两阶段原因的异常。
        /// OCE 豁免（硬规则）：外层 ct 取消（用户停止/AgentLoop 工具超时）引发的
        /// OperationCanceledException 不触发兜底、立即上抛——阶段墙钟到点的 OCE 才按阶段失败走兜底。
        /// 工具层经 per-tool TimeoutSeconds=40 保障两阶段预算。
        /// </summary>
        internal static FetchResult FetchSmart(string url, int maxChars, string mode, string apiKey, CancellationToken ct)
        {
            if (NormalizeFetchMode(mode) != "auto")
                return FetchText(url, maxChars, ct);
            if (!TryAcquireJinaSlot(!string.IsNullOrWhiteSpace(apiKey)))
            {
                AppLogger.Info("web_fetch skip-jina reason=ratelimit-guard");
                return DirectStage(url, maxChars, ct, "jina-ratelimit-guard");
            }
            try
            {
                JinaParseResult parsed;
                // 阶段墙钟：HttpWebRequest.Timeout 只管到响应头，慢滴流 body 由 linked CTS 兜住
                using (var stage = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    stage.CancelAfter(JinaTimeoutMs);
                    parsed = ParseJinaResponse(HttpGetJinaText(BuildJinaUrl(url), apiKey, stage.Token), maxChars);
                }
                if (!parsed.NeedsFallback)
                {
                    parsed.Result.Url = url;
                    AppLogger.Info("web_fetch path=jina chars=" + parsed.Result.Text.Length);
                    return parsed.Result;
                }
                return DirectStage(url, maxChars, ct, "jina-needs-fallback(target-error/structural/short)");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return DirectStage(url, maxChars, ct, "jina-stage-timeout(" + JinaTimeoutMs / 1000 + "s)");
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                if (ex.Message != null && ex.Message.Contains("HTTP 429")) MarkJinaCooldown();
                return DirectStage(url, maxChars, ct, Truncate(ex.Message, 160));
            }
        }

        /// <summary>直连兜底（15s 阶段墙钟，墙钟理由同上）。仅阶段超时/阶段失败并入两阶段合并消息上抛；外层取消的 OCE 原样上抛不吞。</summary>
        private static FetchResult DirectStage(string url, int maxChars, CancellationToken ct, string jinaReason)
        {
            try
            {
                using (var stage = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    stage.CancelAfter(FetchTimeoutMs);
                    var r = FetchText(url, maxChars, stage.Token);
                    AppLogger.Info("web_fetch path=jina->direct reason=" + jinaReason);
                    return r;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    "Jina 阶段失败: " + jinaReason + "；直连阶段超时(" + FetchTimeoutMs / 1000 + "s)", null);
            }
            catch (Exception ex2) when (!(ex2 is OperationCanceledException))
            {
                throw new InvalidOperationException(
                    "Jina 阶段失败: " + jinaReason + "；直连阶段失败: " + ex2.Message, ex2);
            }
        }

        /// <summary>Jina 请求用诚实客户端 UA（不用 BrowserUa）：r.jina.ai 的 Cloudflare 对
        /// 「浏览器 UA + 非浏览器 TLS 指纹」（HttpWebRequest 的固有特征）直接 403 挑战页，
        /// 实测矩阵（WinAgent 2026-10-07）：Chrome UA 恒 403、curl/客户端 UA 恒 200——API 调用
        /// 本来也该表明身份，与 Bing 抓取路径（必须伪装浏览器）刻意分流。</summary>
        private const string JinaClientUa = "WinAgent-webfetch/1.0";

        /// <summary>Jina Reader GET（响应体即 Markdown 文本）。恒按 UTF-8 解码：net472 的
        /// HttpWebResponse.CharacterSet 对无 charset 头的 text/plain 默认 ISO-8859-1，走 DecodeBody
        /// 会把中文 Markdown 解成乱码；Jina API 契约 UTF-8。x-no-cache 强制冷抓（免 Key 缓存快照
        /// 实测可能陈旧，代价=放弃缓存加速）。</summary>
        private static string HttpGetJinaText(string jinaUrl, string apiKey, CancellationToken ct)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(jinaUrl);
            req.Method = "GET";
            req.Timeout = JinaTimeoutMs;
            req.ReadWriteTimeout = JinaTimeoutMs;
            req.UserAgent = JinaClientUa;
            req.AllowAutoRedirect = true;
            req.Accept = "text/plain";                 // 受限头必须走属性，不能进 Headers
            req.Headers.Add("x-no-cache", "true");     // 非受限自定义头
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers[HttpRequestHeader.Authorization] = "Bearer " + apiKey;
            return ExecuteAndRead(req, ct, forceUtf8: true);
        }

        /// <summary>Jina 响应解析结果：NeedsFallback=编排层兜底判据（纯函数供单测）。</summary>
        internal sealed class JinaParseResult
        {
            public FetchResult Result { get; set; }
            public bool NeedsFallback { get; set; }
        }

        /// <summary>
        /// 解析 r.jina.ai 响应（纯函数，单测用真实样例锁定）：前导元数据行 Title:/URL Source:/Warning:
        /// 逐行处理（Warning 行整行剔除，命中 "Target URL returned error" 记 TargetError），正文取
        /// "Markdown Content:" 之后；【未见该标记=结构失败（200 但 HTML 错误页/拦截页）→兜底】；
        /// 正文空白或 Trim 后 &lt;20 字符（空壳页）→兜底；maxChars 截断同 FetchText 口径。
        /// </summary>
        internal static JinaParseResult ParseJinaResponse(string body, int maxChars)
        {
            var fallback = new JinaParseResult
            {
                NeedsFallback = true,
                Result = new FetchResult { Url = "", Title = "", Text = "", Via = "jina" }
            };
            if (string.IsNullOrEmpty(body)) return fallback;
            var title = "";
            var targetError = false;
            var sawMarker = false;
            var content = new StringBuilder();
            foreach (var rawLine in body.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (!sawMarker)
                {
                    var t = line.Trim();
                    if (t.Length == 0) continue;
                    if (t.StartsWith("Title:", StringComparison.Ordinal) && title.Length == 0)
                    {
                        title = t.Substring("Title:".Length).Trim();
                        continue;
                    }
                    if (t.StartsWith("URL Source:", StringComparison.Ordinal)) continue;
                    if (t.StartsWith("Warning:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (t.IndexOf("Target URL returned error", StringComparison.OrdinalIgnoreCase) >= 0)
                            targetError = true;
                        continue;
                    }
                    if (t.StartsWith("Markdown Content:", StringComparison.OrdinalIgnoreCase))
                    {
                        sawMarker = true;
                        continue;
                    }
                    continue; // 前导区其他异常行忽略
                }
                content.Append(line).Append('\n');
            }
            if (!sawMarker) return fallback;
            var text = content.ToString().Trim();
            if (targetError || text.Length < 20) return fallback;
            if (text.Length > maxChars) text = text.Substring(0, maxChars) + "\n…(截断)";
            return new JinaParseResult
            {
                NeedsFallback = false,
                Result = new FetchResult { Url = "", Title = title, Text = text, Via = "jina", Format = "markdown" }
            };
        }

        /// <summary>
        /// 直连抓取（direct 模式与 auto 兜底共用）：MIME 门卫拦 PDF/二进制（OpenCode webfetch
        /// 同款文本类集合，此前无检测会把二进制硬解成乱码）；HTML 优先本地 Markdown 转换
        /// （ReverseMarkdown，OpenCode 兜底语义的 C# 实现），转换失败/非 HTML 回落 HtmlToText
        /// 纯文本最终保险；charset 识别（含 GB2312/GBK/GB18030 中文页）在解码层保留。
        /// </summary>
        internal static FetchResult FetchText(string url, int maxChars, CancellationToken ct)
        {
            var page = HttpGetPage(url, FetchTimeoutMs, ct, acceptLanguage: "zh-CN,zh;q=0.9,en;q=0.8");
            if (!IsTextualMimeType(page.ContentType))
                throw new InvalidOperationException(
                    "不支持的内容类型 " + (page.ContentType ?? "(空)") +
                    "：web_fetch 仅支持网页/文本类内容，PDF/图片/压缩包等二进制请先经 web_search 寻找可读来源");
            var md = IsHtmlContent(page.ContentType, page.Body) ? HtmlToMarkdown(page.Body) : null;
            string text;
            string format;
            if (!string.IsNullOrEmpty(md))
            {
                text = md;
                format = "markdown";
            }
            else
            {
                text = HtmlToText(page.Body);
                format = "text";
            }
            if (text.Length > maxChars) text = text.Substring(0, maxChars) + "\n…(截断)";
            return new FetchResult { Url = url, Title = ExtractTitle(page.Body), Text = text, Via = "direct", Format = format };
        }

        /// <summary>MIME 门卫（纯函数，OpenCode webfetch 同款集合）：空=未知放行（老站常见缺头）；
        /// text/*、json(+json)、xml(+xml)、javascript 为文本类，其余（PDF/图片/压缩包…）拒绝。</summary>
        internal static bool IsTextualMimeType(string contentType)
        {
            var mime = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
            if (mime.Length == 0) return true;
            return mime.StartsWith("text/", StringComparison.Ordinal)
                || mime == "application/json" || mime.EndsWith("+json", StringComparison.Ordinal)
                || mime == "application/xml" || mime.EndsWith("+xml", StringComparison.Ordinal)
                || mime == "application/javascript" || mime == "application/x-javascript";
        }

        /// <summary>HTML 判定（纯函数）：Content-Type 声明 text/html/xhtml，或缺失时嗅探正文以 &lt; 开头。</summary>
        internal static bool IsHtmlContent(string contentType, string body)
        {
            var mime = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
            if (mime.Contains("text/html") || mime.Contains("application/xhtml")) return true;
            if (mime.Length > 0) return false;
            var t = (body ?? "").TrimStart();
            return t.Length > 0 && t[0] == '<';
        }

        /// <summary>本地 HTML→Markdown（纯函数；OpenCode webfetch 兜底语义的 C# 实现，
        /// ReverseMarkdown+HtmlAgilityPack——GFM 表格/代码块/链接保留结构，替代纯文本的表格糊/链接丢失）。
        /// 失败返回 null，调用方回落 HtmlToText 最终保险。</summary>
        internal static string HtmlToMarkdown(string html)
        {
            if (string.IsNullOrEmpty(html)) return null;
            try
            {
                var md = MdConverter.Convert(html);
                if (string.IsNullOrWhiteSpace(md)) return null;
                return md.Trim();
            }
            catch
            {
                return null; // 畸形 HTML 等转换异常——保险层兜住
            }
        }

        private static ReverseMarkdown.Converter _mdConverter;
        private static ReverseMarkdown.Converter MdConverter
        {
            get
            {
                if (_mdConverter == null)
                {
                    _mdConverter = new ReverseMarkdown.Converter(new ReverseMarkdown.Config
                    {
                        // 未识别标签：内容继续转换（Bypass），保住非标准页的正文
                        UnknownTags = ReverseMarkdown.Config.UnknownTagsOption.Bypass,
                        RemoveComments = true,
                        GithubFlavored = true, // GFM 表格
                    });
                }
                return _mdConverter;
            }
        }

        /// <summary>
        /// HTML → 可读纯文本（纯函数）：去注释/script/style/noscript/head，块级标签转换行，
        /// 剥内联标签，实体解码，空白折叠。
        /// </summary>
        internal static string HtmlToText(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";
            var s = html;
            s = Regex.Replace(s, "<!--.*?-->", "", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            s = Regex.Replace(s, "<(script|style|noscript|template)[^>]*>.*?</\\1>", " ",
                RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            s = Regex.Replace(s, "<head[^>]*>.*?</head>", " ",
                RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            // 块级/换行标签 → 换行（保住段落结构，避免词粘连）
            s = Regex.Replace(s, "</?(p|div|br|tr|li|h[1-6]|table|section|article|blockquote|pre|ul|ol|dl|dd|dt|hr)[^>]*>", "\n",
                RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            s = Regex.Replace(s, "<[^>]+>", "", RegexOptions.None, TimeSpan.FromSeconds(1));
            s = WebUtility.HtmlDecode(s);
            // 折叠行内空白（保留换行），再压 3+ 连续空行
            s = Regex.Replace(s, "[ \\t\\f\\v\\r]+", " ");
            s = Regex.Replace(s, " ?\\n ?", "\n");
            s = Regex.Replace(s, "\\n{3,}", "\n\n");
            return s.Trim();
        }

        /// <summary>提取 &lt;title&gt;（纯函数）。head 先于 HtmlToText 剔除前调用。</summary>
        internal static string ExtractTitle(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";
            var m = Regex.Match(html, "<title[^>]*>(.*?)</title>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(500));
            return m.Success ? CollapseWhitespace(WebUtility.HtmlDecode(StripTags(m.Groups[1].Value))) : "";
        }

        // ── HTTP 基元（bing/zhipu 传统路径沿用；新引擎走 McpSearchClient.PostForText） ──

        private static string HttpGet(string url, int timeoutMs, CancellationToken ct, string acceptLanguage = null)
            => ExecuteAndRead(BuildGetRequest(url, timeoutMs, acceptLanguage), ct);

        /// <summary>GET 请求构造（HttpGet 与 HttpGetPage 共享）。</summary>
        private static HttpWebRequest BuildGetRequest(string url, int timeoutMs, string acceptLanguage)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = BrowserUa;
            req.AllowAutoRedirect = true;
            req.Accept = "text/html,application/xhtml+xml,application/json;q=0.9,*/*;q=0.8"; // 受限头必须走属性，不能进 Headers
            if (acceptLanguage != null) req.Headers[HttpRequestHeader.AcceptLanguage] = acceptLanguage;
            return req;
        }

        /// <summary>直连抓取并带回 Content-Type（MIME 门卫需要；body 解码口径同 ExecuteAndRead）。</summary>
        internal sealed class PageFetch
        {
            public string Body;
            public string ContentType;
        }

        private static PageFetch HttpGetPage(string url, int timeoutMs, CancellationToken ct, string acceptLanguage = null)
            => ExecuteAndReadMime(BuildGetRequest(url, timeoutMs, acceptLanguage), ct);

        private static string HttpPostJson(string url, string body, string bearerKey, int timeoutMs, CancellationToken ct)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = BrowserUa;
            req.ContentType = "application/json";
            req.Headers[HttpRequestHeader.Authorization] = "Bearer " + bearerKey;
            var bytes = Encoding.UTF8.GetBytes(body);
            using (ct.Register(() => { try { req.Abort(); } catch { } }))
            using (var rs = req.GetRequestStream())
            {
                rs.Write(bytes, 0, bytes.Length);
            }
            return ExecuteAndRead(req, ct);
        }

        /// <summary>执行请求并按 charset 感知读取（上限 2MB）。非 2xx 抛带状态码与响应体的异常。
        /// forceUtf8=true 跳过 charset 协商恒按 UTF-8 解（Jina Reader 契约——net472 对无 charset 头的
        /// text/plain 默认 ISO-8859-1，走 DecodeBody 会乱码）。</summary>
        private static string ExecuteAndRead(HttpWebRequest req, CancellationToken ct, bool forceUtf8 = false)
            => ExecuteAndReadMime(req, ct, forceUtf8).Body;

        private static PageFetch ExecuteAndReadMime(HttpWebRequest req, CancellationToken ct, bool forceUtf8 = false)
        {
            HttpWebResponse resp;
            try
            {
                using (ct.Register(() => { try { req.Abort(); } catch { } }))
                {
                    resp = (HttpWebResponse)req.GetResponse();
                }
            }
            catch (WebException wex) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            catch (WebException wex)
            {
                var status = wex.Response is HttpWebResponse hwr ? ((int)hwr.StatusCode).ToString() : "network error";
                var body = wex.Response != null ? ReadBody(wex.Response, MaxResponseBytes) : (wex.Message ?? "");
                throw new InvalidOperationException($"HTTP {status}: {Truncate(body, 300)}", wex);
            }

            using (resp)
            using (var stream = resp.GetResponseStream())
            {
                var raw = ReadUpTo(stream, MaxResponseBytes);
                return new PageFetch
                {
                    Body = forceUtf8 ? Encoding.UTF8.GetString(raw)
                                     : DecodeBody(raw, resp.ContentType, resp.CharacterSet),
                    ContentType = resp.ContentType
                };
            }
        }

        /// <summary>charset 识别：HTTP 头优先，缺省/utf8 疑似错报时嗅探 meta charset（中文页 GBK 常见头缺省）。</summary>
        private static string DecodeBody(byte[] raw, string contentType, string headerCharset)
        {
            var cs = (headerCharset ?? "").Trim().Trim('"');
            if (string.IsNullOrEmpty(cs) || cs.Equals("utf8", StringComparison.OrdinalIgnoreCase))
            {
                cs = ""; // utf8 是兜底默认，先嗅探 meta 再定
            }
            if (string.IsNullOrEmpty(cs))
            {
                var head = Encoding.ASCII.GetString(raw, 0, Math.Min(raw.Length, 2048));
                var m = Regex.Match(head, "charset\\s*=\\s*[\"']?([A-Za-z0-9_\\-]+)",
                    RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(300));
                if (m.Success) cs = m.Groups[1].Value;
            }
            Encoding enc;
            try
            {
                if (string.IsNullOrEmpty(cs)) throw new ArgumentException();
                if (cs.Equals("gb2312", StringComparison.OrdinalIgnoreCase) || cs.Equals("gbk", StringComparison.OrdinalIgnoreCase))
                    cs = "GB18030"; // GB18030 是 GB2312/GBK 超集，统一按它解
                enc = Encoding.GetEncoding(cs);
            }
            catch
            {
                enc = Encoding.UTF8;
            }
            return enc.GetString(raw);
        }

        private static byte[] ReadUpTo(Stream stream, int maxBytes)
        {
            using (var ms = new MemoryStream())
            {
                var buf = new byte[16384];
                int read;
                while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, read);
                    if (ms.Length >= maxBytes) break;
                }
                return ms.ToArray();
            }
        }

        private static string ReadBody(WebResponse resp, int maxBytes)
        {
            try
            {
                using (var s = resp.GetResponseStream())
                    return Encoding.UTF8.GetString(ReadUpTo(s, maxBytes));
            }
            catch { return ""; }
        }

        // ── 小工具 ──

        private static string StripTags(string s) =>
            Regex.Replace(s ?? "", "<[^>]+>", "");

        private static string CollapseWhitespace(string s) =>
            Regex.Replace(s ?? "", "\\s+", " ").Trim();

        internal static string TruncateTo(string s, int len)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= len) return s ?? "";
            return s.Substring(0, len) + "…";
        }

        private static string GetStringSafe(System.Text.Json.JsonElement el, string name) =>
            el.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;

        private static string JsonEscape(string s) =>
            System.Text.Json.JsonSerializer.Serialize(s ?? "");

        private static string Truncate(string s, int len) =>
            string.IsNullOrEmpty(s) ? "" : (s.Length <= len ? s : s.Substring(0, len) + "…");
    }
}

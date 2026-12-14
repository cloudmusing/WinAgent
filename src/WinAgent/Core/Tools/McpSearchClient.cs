using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace WinAgent.Core.Tools
{
    /// <summary>
    /// 搜索 provider 故障的类型化异常（方案 2026-10-14-websearch-provider-pool §2.1）：
    /// 冷却分类与 Retry-After 解析依赖本类的结构化字段，而非抠异常消息字符串
    /// （旧习语把状态码拼进消息、丢弃响应头，是本类取代的对象）。
    /// Kind 决定轮换层处置（SearchPool.ShouldCooldown）：
    /// - HttpError 429/401/403/404/405/408/5xx → 冷却；400 → 仅换家
    /// - RpcError（HTTP 200 + JSON-RPC 顶层 error）：鉴权/限流/服务端码 → 冷却；-32601/-32602（工具名/参数）→ 仅换家
    /// - Network/Timeout/Truncated → 冷却；ParseError → 仅换家
    /// </summary>
    internal sealed class SearchProviderException : Exception
    {
        public SearchFailureKind Kind { get; }
        /// <summary>HTTP 状态码（HttpError 时必有）。</summary>
        public int? StatusCode { get; }
        /// <summary>Retry-After 秒数（已解析：HTTP-date 在过去 → 5；缺失/垃圾 → null）。</summary>
        public double? RetryAfterSeconds { get; }
        /// <summary>JSON-RPC 顶层 error.code（RpcError 时必有）。</summary>
        public int? RpcCode { get; }
        /// <summary>连接类失败（ConnectFailure/NameResolution/SecureChannel/Proxy）——后续尝试降 6s 档。</summary>
        public bool IsConnectionClass { get; }

        public SearchProviderException(string provider, SearchFailureKind kind, string message,
            int? statusCode = null, double? retryAfterSeconds = null, int? rpcCode = null,
            bool isConnectionClass = false, Exception inner = null)
            : base($"[{provider}] {message}", inner)
        {
            Kind = kind;
            StatusCode = statusCode;
            RetryAfterSeconds = retryAfterSeconds;
            RpcCode = rpcCode;
            IsConnectionClass = isConnectionClass;
        }
    }

    internal enum SearchFailureKind
    {
        HttpError,
        RpcError,
        Network,
        Timeout,
        Truncated,
        ParseError
    }

    /// <summary>
    /// 无状态 MCP 搜索客户端（方案 §2.1）：POST 一发 JSON-RPC tools/call，不建会话、不 initialize
    /// ——镜像 OpenCode packages/core/src/plugin/websearch/mcp.ts 的极简做法（实测五家端点均接受）。
    ///
    /// 响应解析四步（ParseJsonRpcResponse，纯函数供单测）：
    /// ① 整串 parse（Content-Type 为 JSON 时直接命中）；② 失败则按 SSE 事件帧（空行分隔）拼接
    /// 多个 data: 行后 parse（event:/注释行忽略）；③ 取首个 id==请求 id 且含 result/error 的候选；
    /// ④ 全部落空返回空（调用方抛 ParseError）。
    ///
    /// 传输纪律（§2.1/§2.4）：增量读取——每收一块字节即对累计缓冲试解析，得到 id 匹配响应立刻
    /// 关流返回（不读到 EOF，防 SSE 长流挂住）；256KB 上限仍未解析出 → Truncated；
    /// deadline Timer 到点 req.Abort()（尝试内滴流无界防护，与 ct.Register(Abort) 同款）；
    /// charset 恒 UTF-8（MCP/SSE 规范，不做 meta 嗅探）；Expect100Continue 按 ServicePoint 关
    /// （.NET 默认发此头是海外端点一个多余 RTT，且 CF 类网关视之为非浏览器特征）。
    /// </summary>
    internal static class McpSearchClient
    {
        public const int MaxResponseBytes = 256 * 1024;

        /// <summary>JSON-RPC 解析结果：Result = tools/call 的 result 对象；RpcError* = 顶层 error。</summary>
        internal sealed class McpParseResult
        {
            public JsonElement? Result;
            public int? RpcErrorCode;
            public string RpcErrorMessage;
        }

        /// <summary>
        /// 发起一次 MCP 搜索调用并归一化结果。normalize 收到 result 对象（含 content/structuredContent），
        /// 抛异常即归一失败（ParseError 处理）。
        /// </summary>
        public static List<WebSearchClient.WebResult> CallSearch(
            string provider, string endpoint, string tool, object args,
            Dictionary<string, string> extraHeaders,
            int timeoutMs, DateTime deadlineUtc, CancellationToken ct,
            Func<JsonElement, List<WebSearchClient.WebResult>> normalize)
        {
            var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":"
                     + JsonSerializer.Serialize(tool) + ",\"arguments\":"
                     + JsonSerializer.Serialize(args) + "}}";
            var text = PostForText(provider, endpoint, body, extraHeaders, timeoutMs, deadlineUtc, ct);

            var parsed = ParseJsonRpcResponse(text);
            if (parsed == null)
                throw new SearchProviderException(provider, SearchFailureKind.ParseError,
                    "响应无法解析为 JSON-RPC 结果: " + Truncate(text, 120));
            if (parsed.RpcErrorCode.HasValue)
                throw new SearchProviderException(provider, SearchFailureKind.RpcError,
                    "JSON-RPC error " + parsed.RpcErrorCode + ": " + (parsed.RpcErrorMessage ?? ""),
                    rpcCode: parsed.RpcErrorCode);
            try
            {
                return normalize(parsed.Result.Value);
            }
            catch (OperationCanceledException) { throw; }
            catch (SearchProviderException) { throw; }
            catch (Exception ex)
            {
                throw new SearchProviderException(provider, SearchFailureKind.ParseError,
                    "结果归一化失败: " + ex.Message, inner: ex);
            }
        }

        // ── 解析（纯函数，单测锁行为） ──

        /// <summary>四步解析（见类注释）。无法得到 id 匹配候选 → null。</summary>
        internal static McpParseResult ParseJsonRpcResponse(string body)
        {
            if (string.IsNullOrEmpty(body)) return null;
            // 候选顺序：整串优先（Content-Type: application/json 直发），其后按 SSE 帧序
            var candidates = new List<JsonElement>();
            if (TryParseJson(body.Trim(), out var direct)) candidates.Add(direct);

            foreach (var framePayload in SseFrameDataPayloads(body))
            {
                if (TryParseJson(framePayload, out var el)) candidates.Add(el);
            }

            foreach (var cand in candidates)
            {
                // ③ 错误对象优先识别（id 可为任意值——实测 TinyFish 401 携带 id:-1，服务端自定）；
                //    result 形态要求 id 匹配请求 id（=1），notification（无 id）跳过
                if (cand.ValueKind != JsonValueKind.Object) continue;
                if (cand.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
                {
                    return new McpParseResult
                    {
                        RpcErrorCode = errEl.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : (int?)null,
                        RpcErrorMessage = errEl.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null
                    };
                }
                if (!cand.TryGetProperty("id", out var idEl)) continue; // notification（progress/ping）跳过
                if (!int.TryParse(idEl.ToString(), out var id) || id != 1) continue;
                if (cand.TryGetProperty("result", out var resEl))
                    return new McpParseResult { Result = resEl.Clone() };
            }
            return null;
        }

        /// <summary>
        /// SSE 事件帧切分：以空行为界，帧内所有 data: 行的载荷按 \n 拼接（规范语义——逐行单独 parse
        /// 会拿到半截 JSON）；event:/注释行忽略。纯函数。
        /// </summary>
        internal static IEnumerable<string> SseFrameDataPayloads(string body)
        {
            var frameData = new List<string>();
            foreach (var rawLine in body.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.Length == 0)
                {
                    if (frameData.Count > 0) { yield return string.Join("\n", frameData); frameData.Clear(); }
                    continue;
                }
                if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    frameData.Add(line.Substring(5).TrimStart(' '));
                // event:/id:/retry:/注释(:) 行忽略
            }
            if (frameData.Count > 0) yield return string.Join("\n", frameData);
        }

        private static bool TryParseJson(string s, out JsonElement el)
        {
            el = default;
            if (string.IsNullOrEmpty(s) || s[0] != '{') return false;
            try
            {
                using var doc = JsonDocument.Parse(s);
                el = doc.RootElement.Clone();
                return true;
            }
            catch (JsonException) { return false; }
        }

        // ── HTTP 传输（增量读取即停） ──

        /// <summary>
        /// 参数化 POST（类型化异常 + deadline 滴流防护 + 256KB 上限），读至 EOF 或解析命中。
        /// JSON-RPC 调用经 CallSearch；Tavily 等 REST 搜索复用本入口（响应非 JSON-RPC，
        /// ParseJsonRpcResponse 恒空 → 自然读到 EOF 返回全文）。
        /// </summary>
        internal static string PostForText(
            string provider, string url, string bodyJson,
            Dictionary<string, string> extraHeaders,
            int timeoutMs, DateTime deadlineUtc, CancellationToken ct)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            EnsureServicePoint(url);
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = WebSearchClient.BrowserUa;
            req.ContentType = "application/json";
            req.Accept = "application/json, text/event-stream";
            req.AllowAutoRedirect = true;
            if (extraHeaders != null)
                foreach (var kv in extraHeaders)
                    req.Headers[kv.Key] = kv.Value;

            var bytes = Encoding.UTF8.GetBytes(bodyJson);

            // 尝试内滴流防护：deadline 到点 Abort（HttpWebRequest.Timeout 只管到响应头、
            // ReadWriteTimeout 只管相邻读间隔，慢滴流可无限拖）
            var abortTimer = new Timer(_ => { try { req.Abort(); } catch { } });
            var ctReg = ct.Register(() => { try { req.Abort(); } catch { } });
            try
            {
                var due = deadlineUtc - DateTime.UtcNow;
                if (due > TimeSpan.Zero) abortTimer.Change(due, Timeout.InfiniteTimeSpan);
                else { try { req.Abort(); } catch { } }

                using (var rs = req.GetRequestStream())
                    rs.Write(bytes, 0, bytes.Length);

                HttpWebResponse resp;
                try
                {
                    resp = (HttpWebResponse)req.GetResponse();
                }
                catch (WebException wex) when (ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException(ct);
                }
                catch (WebException wex) when (wex.Status == WebExceptionStatus.Timeout)
                {
                    throw new SearchProviderException(provider, SearchFailureKind.Timeout, "请求超时");
                }
                catch (WebException wex)
                {
                    if (wex.Response is HttpWebResponse httpResp)
                    {
                        var status = (int)httpResp.StatusCode;
                        var retryAfter = WebSearchClient.ParseRetryAfterSeconds(
                            httpResp.Headers?["Retry-After"], DateTime.UtcNow);
                        var errBody = ReadAllSafe(wex.Response, MaxResponseBytes);
                        throw new SearchProviderException(provider, SearchFailureKind.HttpError,
                            $"HTTP {status}: {Truncate(errBody, 160)}",
                            statusCode: status, retryAfterSeconds: retryAfter,
                            isConnectionClass: false);
                    }
                    throw new SearchProviderException(provider, SearchFailureKind.Network,
                        "网络不可达: " + wex.Status,
                        isConnectionClass: IsConnectionClass(wex.Status));
                }

                using (resp)
                using (var stream = resp.GetResponseStream())
                {
                    if ((int)resp.StatusCode >= 300)
                        throw new SearchProviderException(provider, SearchFailureKind.HttpError,
                            "HTTP " + (int)resp.StatusCode, statusCode: (int)resp.StatusCode);

                    // 增量读取：每块字节后对累计缓冲试解析，命中即关流（SSE 长流不读到 EOF）
                    var buf = new MemoryStream();
                    var chunk = new byte[16384];
                    while (true)
                    {
                        int read;
                        try { read = stream.Read(chunk, 0, chunk.Length); }
                        catch (WebException wex) when (wex.Status == WebExceptionStatus.Timeout)
                        {
                            throw new SearchProviderException(provider, SearchFailureKind.Timeout, "读取超时");
                        }
                        if (read <= 0) break;
                        buf.Write(chunk, 0, read);
                        if (buf.Length > MaxResponseBytes)
                            throw new SearchProviderException(provider, SearchFailureKind.Truncated,
                                $"响应超 {MaxResponseBytes / 1024}KB 上限（截断）");
                        var textSoFar = Encoding.UTF8.GetString(buf.GetBuffer(), 0, (int)buf.Length);
                        if (ParseJsonRpcResponse(textSoFar) != null)
                            return textSoFar;
                    }
                    return Encoding.UTF8.GetString(buf.GetBuffer(), 0, (int)buf.Length);
                }
            }
            catch (SearchProviderException) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (WebException wex) when (wex.Status == WebExceptionStatus.Timeout)
            {
                throw new SearchProviderException(provider, SearchFailureKind.Timeout, "请求超时");
            }
            catch (WebException wex)
            {
                throw new SearchProviderException(provider, SearchFailureKind.Network,
                    "网络错误: " + wex.Status, isConnectionClass: IsConnectionClass(wex.Status), inner: wex);
            }
            finally
            {
                abortTimer.Dispose();
                ctReg.Dispose();
            }
        }

        /// <summary>连接类失败：黑洞路由/坏 DNS/TLS 失败/代理失败——后续尝试降 6s 档（§2.4）。</summary>
        internal static bool IsConnectionClass(WebExceptionStatus status)
        {
            switch (status)
            {
                case WebExceptionStatus.ConnectFailure:
                case WebExceptionStatus.NameResolutionFailure:
                case WebExceptionStatus.SecureChannelFailure:
                case WebExceptionStatus.ProxyNameResolutionFailure:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>连接治理：并发上限 ≥8；Expect100Continue 按 ServicePoint 关。</summary>
        private static void EnsureServicePoint(string url)
        {
            try
            {
                var sp = ServicePointManager.FindServicePoint(new Uri(url));
                if (sp.ConnectionLimit < 8) sp.ConnectionLimit = 8;
                sp.Expect100Continue = false;
            }
            catch { /* 治理失败不阻断请求 */ }
        }

        private static string ReadAllSafe(WebResponse resp, int maxBytes)
        {
            try
            {
                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    var buf = new byte[8192];
                    int read;
                    while ((read = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        ms.Write(buf, 0, read);
                        if (ms.Length >= maxBytes) break;
                    }
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            }
            catch { return ""; }
        }

        private static string Truncate(string s, int len) =>
            string.IsNullOrEmpty(s) ? "" : (s.Length <= len ? s : s.Substring(0, len) + "…");
    }
}

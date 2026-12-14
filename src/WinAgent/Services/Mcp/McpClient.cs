using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WinAgent.Core.Services;

namespace WinAgent.Services.Mcp
{
    /// <summary>MCP 传输层异常（超时/进程退出/HTTP 错误/RPC error 统一出口，Registry 转 {error} JSON）。</summary>
    public sealed class McpException : Exception
    {
        public McpException(string message) : base(message) { }
    }

    /// <summary>
    /// MCP 客户端（P3）：stdio（子进程 + 换行分隔 JSON-RPC——MCP stdio 不用 LSP 的
    /// Content-Length 帧）与 http（streamable HTTP：POST JSON-RPC + SSE/JSON 响应）。
    /// net472 三个坑全避（评审 C）：HttpClient.Timeout=Infinite + 每请求 CTS（先例
    /// PiAiCs/Utils/PiHttp.cs）；ResponseHeadersRead；CTS.Register(response.Dispose)
    /// 强制流抛异常解阻塞 ReadLine。Expect100Continue 不动全局静态（LLM 客户端会翻转）。
    /// 异步桥接：工具执行同步口径（ToolDispatcher）+ RunsOffSta + GetAwaiter().GetResult()。
    /// </summary>
    public sealed class McpClient : IDisposable
    {
        private readonly McpServerConfig _cfg;
        private int _nextId;
        private readonly object _idLock = new object();

        // stdio
        private Process _proc;
        private StreamWriter _stdin;
        private readonly Dictionary<int, TaskCompletionSource<string>> _pending =
            new Dictionary<int, TaskCompletionSource<string>>();
        private Thread _readPump;

        // http
        private static readonly HttpClient Http = CreateHttp();

        public string ServerName => _cfg.Name;

        private static HttpClient CreateHttp()
        {
            var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };   // 每请求 CTS 控超时
            // 中性 UA：主流 MCP 客户端都带 UA，零 UA 反常；用户在 Headers 里显式配置的值仍可逐请求覆盖
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "coding-agent/1.0");
            return c;
        }

        public McpClient(McpServerConfig cfg)
        {
            _cfg = cfg ?? throw new ArgumentNullException(nameof(cfg));
        }

        private int NextId() { lock (_idLock) { return ++_nextId; } }

        // ── 连接与握手 ──────────────────────────────────────────────

        public void Connect()
        {
            if (string.Equals(_cfg.Transport, "http", StringComparison.OrdinalIgnoreCase)) return; // 无连接态
            if (_proc != null) return;

            var psi = new ProcessStartInfo
            {
                FileName = _cfg.Command,
                Arguments = string.Join(" ", _cfg.Args ?? new List<string>()),
                WorkingDirectory = Path.GetDirectoryName(_cfg.Command ?? "") ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            foreach (var kv in _cfg.Env ?? new Dictionary<string, string>())
                psi.EnvironmentVariables[kv.Key] = kv.Value;

            _proc = new Process { StartInfo = psi };
            _proc.Start();
            _stdin = _proc.StandardInput;
            _stdin.AutoFlush = true;
            _readPump = new Thread(ReadPumpLoop) { IsBackground = true, Name = "mcp-stdio-" + _cfg.Name };
            _readPump.Start();
        }

        private void ReadPumpLoop()
        {
            try
            {
                var stdout = _proc.StandardOutput;
                string line;
                while ((line = stdout.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    int? respondId = null; string resultPayload = null; string errorPayload = null;
                    try
                    {
                        using (var doc = JsonDocument.Parse(line))
                        {
                            if (doc.RootElement.TryGetProperty("id", out var idEl) && (idEl.ValueKind == JsonValueKind.Number))
                                respondId = idEl.GetInt32();
                            if (doc.RootElement.TryGetProperty("result", out var rEl)) resultPayload = rEl.GetRawText();
                            if (doc.RootElement.TryGetProperty("error", out var eEl)) errorPayload = eEl.GetRawText();
                        }
                    }
                    catch { AppLogger.Warn($"[Mcp:{_cfg.Name}] 非 JSON 行: {Trunc(line, 200)}"); continue; }
                    if (respondId.HasValue)
                    {
                        TaskCompletionSource<string> tcs;
                        lock (_pending) { if (_pending.TryGetValue(respondId.Value, out tcs)) _pending.Remove(respondId.Value); else tcs = null; }
                        if (tcs != null)
                        {
                            if (errorPayload != null) tcs.TrySetException(new McpException("RPC error: " + Trunc(errorPayload, 300)));
                            else tcs.TrySetResult(resultPayload ?? "null");
                        }
                    }
                    // notification（无 id）忽略（日志限流不打）
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[Mcp:{_cfg.Name}] 读泵退出: {ex.Message}"); }
            finally
            {
                // 进程退出：所有挂起请求失败化
                lock (_pending)
                {
                    foreach (var tcs in _pending.Values)
                        tcs.TrySetException(new McpException($"server process exited ({_cfg.Name})"));
                    _pending.Clear();
                }
            }
        }

        private static string Trunc(string s, int max) => s == null ? "" : (s.Length <= max ? s : s.Substring(0, max) + "…");

        // ── JSON-RPC ────────────────────────────────────────────────

        public void SendNotification(string method, object parameters)
        {
            var payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
            if (_stdin != null) { lock (_stdin) _stdin.WriteLine(payload); }
        }

        public Task<string> SendRequestAsync(string method, object parameters, int timeoutSec)
        {
            if (string.Equals(_cfg.Transport, "http", StringComparison.OrdinalIgnoreCase))
                return SendHttpRequest(method, parameters, timeoutSec);
            return SendStdioRequest(method, parameters, timeoutSec);
        }

        private async Task<string> SendStdioRequest(string method, object parameters, int timeoutSec)
        {
            if (_proc == null || _proc.HasExited) throw new McpException($"server process not running ({_cfg.Name})");
            var id = NextId();
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_pending) _pending[id] = tcs;
            var payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
            lock (_stdin) _stdin.WriteLine(payload);
            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(3, timeoutSec)));
            cts.Token.Register(() => { lock (_pending) { if (_pending.Remove(id)) tcs.TrySetException(new McpException($"timeout ({timeoutSec}s) calling {method} on {_cfg.Name}")); } });
            return await tcs.Task.ConfigureAwait(false);
        }

        private async Task<string> SendHttpRequest(string method, object parameters, int timeoutSec)
        {
            var payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = NextId(), method, @params = parameters });
            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(3, timeoutSec)));
            HttpResponseMessage resp = null;
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Post, _cfg.Url)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                req.Headers.Accept.ParseAdd("application/json");
                req.Headers.Accept.ParseAdd("text/event-stream");
                foreach (var kv in _cfg.Headers ?? new Dictionary<string, string>())
                    req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new McpException($"HTTP {(int)resp.StatusCode} from {_cfg.Url}");
                cts.Token.Register(() => { try { resp.Dispose(); } catch { } });   // 解阻塞 ReadLine

                var media = resp.Content.Headers.ContentType?.MediaType ?? "";
                string body;
                if (media.IndexOf("event-stream", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // SSE：聚合 data: 行直到拿到含 id 的 JSON（MCP 单响应场景——首个完整消息即答案）
                    using (var sr = new StreamReader(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false), new UTF8Encoding(false)))
                    {
                        var data = new StringBuilder();
                        string line;
                        while ((line = await sr.ReadLineAsync().ConfigureAwait(false)) != null)
                        {
                            if (line.StartsWith(":", StringComparison.Ordinal)) continue;         // 注释/心跳
                            if (line.StartsWith("data:", StringComparison.Ordinal)) data.Append(line.Substring(5).TrimStart());
                            else if (string.IsNullOrEmpty(line) && data.Length > 0)
                            {
                                var chunk = data.ToString();
                                if (chunk.IndexOf("\"id\"", StringComparison.Ordinal) >= 0 || chunk.IndexOf("\"result\"", StringComparison.Ordinal) >= 0 || chunk.IndexOf("\"error\"", StringComparison.Ordinal) >= 0)
                                    return ExtractRpcPayload(chunk);
                                data.Clear();
                            }
                        }
                        if (data.Length > 0) return ExtractRpcPayload(data.ToString());
                        throw new McpException($"SSE stream ended without response ({_cfg.Name})");
                    }
                }
                body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                return ExtractRpcPayload(body);
            }
            catch (McpException) { throw; }
            catch (OperationCanceledException) { throw new McpException($"timeout ({timeoutSec}s) calling {method} on {_cfg.Name}"); }
            catch (Exception ex) { throw new McpException($"{ex.GetType().Name}: {ex.Message} ({_cfg.Url})"); }
            finally { try { resp?.Dispose(); } catch { } }
        }

        /// <summary>剥 JSON-RPC 信封：error → McpException；result → 原文。</summary>
        private static string ExtractRpcPayload(string body)
        {
            using (var doc = JsonDocument.Parse(body))
            {
                if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
                    throw new McpException("RPC error: " + Trunc(e.GetRawText(), 300));
                if (doc.RootElement.TryGetProperty("result", out var r)) return r.GetRawText();
                return body;
            }
        }

        // ── 握手 + 工具调用 ─────────────────────────────────────────

        public async Task InitializeAsync()
        {
            var initResult = await SendRequestAsync("initialize", new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "coding-agent", version = "1.0" }, // 中性名：MCP 服务器可见，不暴露客户端身份
            }, _cfg.InitTimeoutSec).ConfigureAwait(false);
            AppLogger.Info($"[Mcp:{_cfg.Name}] initialize ok: {Trunc(initResult, 120)}");
            SendNotification("notifications/initialized", new { });
        }

        /// <summary>tools/list 原始 result JSON（{"tools":[{name,description,inputSchema}]}）。</summary>
        public Task<string> ListToolsAsync()
            => SendRequestAsync("tools/list", new { }, _cfg.InitTimeoutSec);

        /// <summary>tools/call：返回 content[] 文本拼接（structuredContent 内嵌）。</summary>
        public async Task<string> CallToolAsync(string toolName, string argsJson, int timeoutSec)
        {
            object argsObj;
            try { using (var doc = JsonDocument.Parse(string.IsNullOrEmpty(argsJson) ? "{}" : argsJson)) argsObj = JsonSerializer.Deserialize<object>(doc.RootElement.GetRawText()); }
            catch { argsObj = new { }; }
            var result = await SendRequestAsync("tools/call", new { name = toolName, arguments = argsObj }, timeoutSec).ConfigureAwait(false);
            return FormatToolResult(result);
        }

        private static string FormatToolResult(string resultJson)
        {
            try
            {
                using (var doc = JsonDocument.Parse(resultJson))
                {
                    var parts = new List<string>();
                    if (doc.RootElement.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                        foreach (var c in content.EnumerateArray())
                            if (c.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                                parts.Add(t.GetString());
                    var sb = new StringBuilder();
                    if (parts.Count > 0) sb.Append(string.Join("\n", parts));
                    if (doc.RootElement.TryGetProperty("structuredContent", out var sc))
                    {
                        if (sb.Length > 0) sb.Append("\n");
                        sb.Append(sc.GetRawText());
                    }
                    if (doc.RootElement.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True)
                        return SafeJson.Serialize(new { error = sb.Length > 0 ? sb.ToString() : "tool reported error" });
                    return sb.Length > 0 ? sb.ToString() : resultJson;
                }
            }
            catch { return resultJson; }
        }

        public void Dispose()
        {
            try { _stdin?.Dispose(); } catch { }
            try { if (_proc != null && !_proc.HasExited) KillTree(_proc.Id); } catch { }
            try { _proc?.Dispose(); } catch { }
            _proc = null;
        }

        private static void KillTree(int pid)
        {
            using (var tk = Process.Start(new ProcessStartInfo
            {
                FileName = "taskkill",
                Arguments = "/pid " + pid + " /T /F",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }))
            {
                tk?.WaitForExit(5000);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace WinAgent.PluginFixtures
{
    /// <summary>回环捕获到的一次 HTTP 请求。</summary>
    public sealed class CapturedRequest
    {
        public string Method;
        public string Path;
        /// <summary>头名统一小写。</summary>
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.Ordinal);
        public byte[] Body;
        public string BodyText => Body == null ? "" : Encoding.UTF8.GetString(Body);
    }

    /// <summary>
    /// 极简回环 HTTP 服务器（TcpListener 手写，Phase 3 §3.4/风险 #3）：
    /// 不用 HttpListener——它 netfx-only 且要 urlacl；TcpListener 绑 127.0.0.1:0 免授权、
    /// 随机端口天然无冲突。语义面向夹具：一连接一请求一响应（Connection: close），
    /// 按到达顺序从响应段队列取段回放（重试流 = 第 N 次请求拿第 N 段，越界复用末段）。
    /// Abort() 切断 listener 与在途连接——阻塞读立刻抛，用于超时收尸（§3.4）。
    /// </summary>
    public sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly object _gate = new object();
        private readonly List<CapturedRequest> _captured = new List<CapturedRequest>();
        private readonly List<byte[]> _responseSections = new List<byte[]>();
        private int _responseIndex;
        private Thread _acceptThread;
        private volatile bool _stopped;
        private readonly List<TcpClient> _liveClients = new List<TcpClient>();

        /// <summary>基础地址（http://127.0.0.1:{port}）。</summary>
        public string BaseUrl { get; }

        public LoopbackServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start(4);
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = "http://127.0.0.1:" + port;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true };
            _acceptThread.Start();
        }

        /// <summary>登记一个响应段（NDJSON 字节，不含 HTTP 头）。多次调用 = 重试流的多段响应。</summary>
        public void EnqueueResponse(byte[] body) { lock (_gate) _responseSections.Add(body); }

        public IReadOnlyList<CapturedRequest> Captured
        {
            get { lock (_gate) return _captured.ToArray(); }
        }

        private void AcceptLoop()
        {
            while (!_stopped)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch (Exception) { if (_stopped) return; continue; }
                lock (_gate) _liveClients.Add(client);
                var thread = new Thread(() => Serve(client)) { IsBackground = true };
                thread.Start();
            }
        }

        private void Serve(TcpClient client)
        {
            try
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 15000;
                var stream = client.GetStream();
                var request = ReadRequest(stream);
                if (request == null) return;

                byte[] body;
                int status = 200;
                lock (_gate)
                {
                    _captured.Add(request);
                    // 第 i 次请求拿第 i 段响应；段数不足（作者少配）复用末段——重试流的经典形态
                    var idx = _captured.Count - 1;
                    var section = _responseSections.Count == 0
                        ? EmptyBody
                        : _responseSections[Math.Min(idx, _responseSections.Count - 1)];
                    // 段内标记行：{"__fixture":"status":NNN} → 以 NNN 状态码回空体（HTTP 错误重试回放）
                    var (parsedBody, parsedStatus) = ParseStatusMarker(section);
                    body = parsedBody;
                    status = parsedStatus;
                }

                var head = "HTTP/1.1 " + status + (status == 200 ? " OK" : " Err") +
                           "\r\nContent-Type: text/event-stream\r\nContent-Length: "
                           + body.Length + "\r\nConnection: close\r\n\r\n";
                var headBytes = Encoding.ASCII.GetBytes(head);
                stream.Write(headBytes, 0, headBytes.Length);
                stream.Write(body, 0, body.Length);
                stream.Flush();
            }
            catch (Exception) { /* 连接级错误不影响后续请求（重试流） */ }
            finally
            {
                lock (_gate) _liveClients.Remove(client);
                try { client.Close(); } catch { }
            }
        }

        private static readonly byte[] EmptyBody = new byte[0];

        /// <summary>段首标记行 {"__fixture":"status":NNN} 解析：返回（剥标记后的体, 状态码）。</summary>
        private static (byte[] body, int status) ParseStatusMarker(byte[] section)
        {
            const string prefix = "data: ";
            if (section.Length == 0) return (section, 200);
            try
            {
                // 找第一行
                var nl = Array.IndexOf(section, (byte)'\n');
                var firstLine = Encoding.UTF8.GetString(section, 0, nl < 0 ? section.Length : nl).TrimEnd('\r');
                var probe = firstLine.StartsWith(prefix, StringComparison.Ordinal) ? firstLine.Substring(prefix.Length).Trim() : firstLine.Trim();
                if (probe.StartsWith("{\"__fixture\":\"status\":", StringComparison.Ordinal) && probe.EndsWith("}"))
                {
                    var digits = probe.Substring("{\"__fixture\":\"status\":".Length, probe.Length - "{\"__fixture\":\"status\":".Length - 1);
                    if (int.TryParse(digits, out var code))
                    {
                        var restLength = section.Length - (nl < 0 ? section.Length : nl + 1);
                        var rest = new byte[restLength];
                        if (restLength > 0) Array.Copy(section, nl + 1, rest, 0, restLength);
                        return (rest, code);
                    }
                }
            }
            catch { }
            return (section, 200);
        }

        /// <summary>读单个 HTTP 请求（请求行+头+Content-Length 体）。</summary>
        private static CapturedRequest ReadRequest(NetworkStream stream)
        {
            var buffer = new byte[8192];
            var head = new StringBuilder();
            var bodyBytes = new List<byte>();
            var headerDone = false;
            int contentLength = 0;
            var bodyRead = 0;
            var leftover = new List<byte>();

            while (true)
            {
                int n = stream.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                var chunk = buffer;
                var chunkLen = n;
                if (!headerDone)
                {
                    for (int i = 0; i < chunkLen; i++)
                    {
                        head.Append((char)chunk[i]);
                        if (head.Length >= 4 && head[head.Length - 1] == '\n'
                            && head[head.Length - 2] == '\r' && head[head.Length - 3] == '\n'
                            && head[head.Length - 4] == '\r')
                        {
                            headerDone = true;
                            for (int j = i + 1; j < chunkLen; j++) leftover.Add(chunk[j]);
                            break;
                        }
                    }
                    if (headerDone)
                    {
                        var lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                        var reqLine = lines.Length > 0 ? lines[0].Split(' ') : new string[0];
                        var request = new CapturedRequest
                        {
                            Method = reqLine.Length > 0 ? reqLine[0] : "",
                            Path = reqLine.Length > 1 ? reqLine[1] : "",
                        };
                        for (int li = 1; li < lines.Length; li++)
                        {
                            var colon = lines[li].IndexOf(':');
                            if (colon > 0)
                                request.Headers[lines[li].Substring(0, colon).Trim().ToLowerInvariant()]
                                    = lines[li].Substring(colon + 1).Trim();
                        }
                        int.TryParse(request.Headers.TryGetValue("content-length", out var clv) ? clv : "0", out contentLength);
                        bodyBytes.AddRange(leftover);
                        bodyRead = bodyBytes.Count;
                        if (bodyRead >= contentLength)
                        {
                            if (contentLength > 0) request.Body = bodyBytes.GetRange(0, contentLength).ToArray();
                            return request;
                        }
                    }
                    continue;
                }
                bodyBytes.AddRange(chunk);
                bodyRead += chunkLen;
                if (bodyRead >= contentLength)
                {
                    var request2 = RebuildRequest(head.ToString());
                    if (contentLength > 0) request2.Body = bodyBytes.GetRange(0, contentLength).ToArray();
                    return request2;
                }
            }
            return headerDone ? RebuildRequest(head.ToString()) : null;
        }

        private static CapturedRequest RebuildRequest(string headText)
        {
            var lines = headText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            var reqLine = lines.Length > 0 ? lines[0].Split(' ') : new string[0];
            var request = new CapturedRequest
            {
                Method = reqLine.Length > 0 ? reqLine[0] : "",
                Path = reqLine.Length > 1 ? reqLine[1] : "",
            };
            for (int li = 1; li < lines.Length; li++)
            {
                var colon = lines[li].IndexOf(':');
                if (colon > 0)
                    request.Headers[lines[li].Substring(0, colon).Trim().ToLowerInvariant()]
                        = lines[li].Substring(colon + 1).Trim();
            }
            return request;
        }

        /// <summary>超时收尸（§3.4）：切断 listener 与在途连接，阻塞读立刻抛。</summary>
        public void Abort()
        {
            _stopped = true;
            try { _listener.Stop(); } catch { }
            lock (_gate)
            {
                foreach (var c in _liveClients)
                    try { c.Close(); } catch { }
                _liveClients.Clear();
            }
        }

        public void Dispose() => Abort();
    }
}

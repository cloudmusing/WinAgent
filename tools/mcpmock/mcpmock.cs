// mcpmock.cs —— MCP stdio mock server（P3 验收夹具，C#5；csc 独立构建不入 sln）
// 协议：换行分隔 JSON-RPC（MCP stdio）。支持 initialize / notifications/initialized /
// tools/list（echo、add、fail 三工具）/ tools/call（echo 回显、add 求和、fail 恒错）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

class McpMock
{
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--http")
        {
            int p;
            return RunHttp(args.Length > 1 && int.TryParse(args[1], out p) ? p : 8765);
        }
        return RunStdio();
    }

    // ── HTTP 模式（streamable HTTP + SSE 响应形态，P3 SSE 实测）──
    // 用 TcpListener 手写最小 HTTP（HttpListener 依赖 http.sys，在部分沙箱/裁剪镜像上抛
    // PlatformNotSupportedException，实测本开发机即如此）——只服务 McpClient 的已知请求形态。
    static int RunHttp(int port)
    {
        System.Net.Sockets.TcpListener listener;
        try
        {
            listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
            listener.Start();
        }
        catch (Exception ex) { Console.Error.WriteLine("MCPMOCK-HTTP-FAIL: " + ex.Message); return 1; }
        Console.WriteLine("MCPMOCK-HTTP-LISTENING " + port);
        Console.Out.Flush();
        while (true)
        {
            System.Net.Sockets.TcpClient client;
            try { client = listener.AcceptTcpClient(); }
            catch { break; }
            try
            {
                var stream = client.GetStream();
                // 读到请求头结束
                var buf = new byte[8192];
                var req = new StringBuilder();
                int headerEnd = -1;
                while (headerEnd < 0)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    req.Append(Encoding.UTF8.GetString(buf, 0, n));
                    headerEnd = req.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal);
                }
                if (headerEnd < 0) { client.Close(); continue; }
                var headerText = req.ToString(0, headerEnd).ToString();
                // Content-Length 定位 body（可能已随头一起读到）
                int contentLength = 0;
                foreach (var h in headerText.Split('\n'))
                {
                    var kv = h.Split(':');
                    if (kv.Length == 2 && kv[0].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(kv[1].Trim(), out contentLength);
                }
                while (req.Length - (headerEnd + 4) < contentLength)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    req.Append(Encoding.UTF8.GetString(buf, 0, n));
                }
                var body = req.ToString(headerEnd + 4, Math.Min(contentLength, req.Length - (headerEnd + 4))).ToString();
                var id = ExtractString(body, "\"id\":");
                var method = ExtractString(body, "\"method\":");
                string resultJson = null, errorJson = null;
                if (method == "initialize")
                    resultJson = "{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"mcpmock-http\",\"version\":\"1.0\"}}";
                else if (method == "tools/list")
                    resultJson = "{\"tools\":[" +
                        "{\"name\":\"echo\",\"description\":\"Echo the text parameter back\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}},\"required\":[\"text\"]}}," +
                        "{\"name\":\"add\",\"description\":\"Add two integers\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"integer\"},\"b\":{\"type\":\"integer\"}},\"required\":[\"a\",\"b\"]}}," +
                        "{\"name\":\"fail\",\"description\":\"Always reports an error\",\"inputSchema\":{\"type\":\"object\",\"properties\":{}}}" +
                        "]}";
                else if (method == "tools/call")
                {
                    var tool = ExtractString(body, "\"name\":");
                    if (tool == "echo")
                        resultJson = "{\"content\":[{\"type\":\"text\",\"text\":\"echo:" + (ExtractString(body, "\"text\":") ?? "") + "\"}]}";
                    else if (tool == "add")
                        resultJson = "{\"content\":[{\"type\":\"text\",\"text\":\"" + (ExtractInt(body, "\"a\":") + ExtractInt(body, "\"b\":")) + "\"}]}";
                    else if (tool == "fail")
                        errorJson = "{\"code\":-32000,\"message\":\"mock tool always fails\"}";
                    else
                        errorJson = "{\"code\":-32602,\"message\":\"unknown tool: " + tool + "\"}";
                }
                else if (id != null)
                    resultJson = "{}";

                if (id == null)
                {
                    var accepted = Encoding.ASCII.GetBytes("HTTP/1.1 202 Accepted\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    stream.Write(accepted, 0, accepted.Length);
                    client.Close();
                    continue;
                }

                // SSE 形态响应（text/event-stream + ": ping" 注释行 + data: 帧）——
                // 专门覆盖 McpClient 的 SSE 解析路径
                var rpc = errorJson != null
                    ? "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"error\":" + errorJson + "}"
                    : "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":" + (resultJson ?? "null") + "}";
                var sseBody = Encoding.UTF8.GetBytes(": ping\n\ndata: " + rpc + "\n\n");
                var head = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: " + sseBody.Length + "\r\nConnection: close\r\n\r\n");
                stream.Write(head, 0, head.Length);
                stream.Write(sseBody, 0, sseBody.Length);
                client.Close();
            }
            catch { try { client.Close(); } catch { } }
        }
        return 0;
    }

    // ── stdio 模式（换行分隔 JSON-RPC）──
    static int RunStdio()
    {
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            // 手工极简解析（不引外部库）：够 mock 用
            string id = ExtractString(line, "\"id\":");
            string method = ExtractString(line, "\"method\":");
            if (method == null) continue;

            if (method == "initialize")
            {
                Respond(id, "{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"mcpmock\",\"version\":\"1.0\"}}");
            }
            else if (method == "tools/list")
            {
                Respond(id, "{\"tools\":[" +
                    "{\"name\":\"echo\",\"description\":\"Echo the text parameter back\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}},\"required\":[\"text\"]}}," +
                    "{\"name\":\"add\",\"description\":\"Add two integers\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"integer\"},\"b\":{\"type\":\"integer\"}},\"required\":[\"a\",\"b\"]}}," +
                    "{\"name\":\"fail\",\"description\":\"Always reports an error\",\"inputSchema\":{\"type\":\"object\",\"properties\":{}}}" +
                    "]}");
            }
            else if (method == "tools/call")
            {
                var tool = ExtractString(line, "\"name\":");
                if (tool == "echo")
                {
                    var text = ExtractString(line, "\"text\":");
                    Respond(id, "{\"content\":[{\"type\":\"text\",\"text\":\"echo:" + (text ?? "") + "\"}]}");
                }
                else if (tool == "add")
                {
                    int a = ExtractInt(line, "\"a\":"), b = ExtractInt(line, "\"b\":");
                    Respond(id, "{\"content\":[{\"type\":\"text\",\"text\":\"" + (a + b) + "\"}]}");
                }
                else if (tool == "fail")
                {
                    RespondError(id, -32000, "mock tool always fails");
                }
                else
                {
                    RespondError(id, -32602, "unknown tool: " + tool);
                }
            }
            // notifications（无 id）：initialized 等静默吞掉
        }
        return 0;
    }

    static void Respond(string id, string resultJson)
    {
        if (id == null) return;
        Console.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":" + resultJson + "}");
    }

    static void RespondError(string id, int code, string message)    {
        if (id == null) return;
        Console.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"error\":{\"code\":" + code + ",\"message\":\"" + message + "\"}}");
    }

    // 极简字段抽取（mock 够用）：取 "key":<value> 的字符串或数字值（id 是数字）
    static string ExtractString(string json, string key)
    {
        int i = json.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return null;
        i += key.Length;
        while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
        if (i >= json.Length) return null;
        if (json[i] == '"')
        {
            int end = json.IndexOf('"', i + 1);
            return end > i ? json.Substring(i + 1, end - i - 1) : null;
        }
        if (char.IsDigit(json[i]) || json[i] == '-')
        {
            int start = i;
            while (i < json.Length && (char.IsDigit(json[i]) || json[i] == '-')) i++;
            return json.Substring(start, i - start);   // id 等数字字段：原文回填
        }
        return null;
    }

    static int ExtractInt(string json, string key)
    {
        int i = json.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return 0;
        i += key.Length;
        int start = i;
        while (i < json.Length && (char.IsDigit(json[i]) || json[i] == '-')) i++;
        int v;
        return int.TryParse(json.Substring(start, i - start), out v) ? v : 0;
    }
}

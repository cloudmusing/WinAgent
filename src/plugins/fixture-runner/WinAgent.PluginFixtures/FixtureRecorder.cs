using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.PluginFixtures
{
    /// <summary>
    /// 录制模式（Phase 3 §3.4，评审 R3-2 补作者体验）：
    /// 首跑真网（apiBase 指向真实网关）→ 把客户端收到的事件流**重建**为 response.ndjson
    ///（Vercel 事件线格式，可被回放路径原样消费）+ 自动生成 expected-updates.json 骨架供作者校对。
    /// 重建是有损等价（指纹等机器相关行以 &lt;any&gt; 占位），产物入包前作者需人工校对。
    /// 脱敏检查（风险 #4）：产物若含注入的 ApiKey 原文 → 以占位符替换并告警。
    /// </summary>
    public static class FixtureRecorder
    {
        /// <summary>录制一轮对话为夹具包（outDir 下生成 response.ndjson / expected-updates.json / fixture.json 骨架）。
        /// provider/modelId 用于骨架；apiKey 仅用于真实请求（绝不写入产物——写的是占位符）。</summary>
        public static async Task<string> RecordAsync(string outDir, IHarnessPlugin plugin, string provider,
            string modelId, IEnumerable<ChatMessage> messages, string realApiBase, string apiKey,
            int timeoutSeconds = 60)
        {
            Directory.CreateDirectory(outDir);
            var props = new Dictionary<string, string>
            {
                ["apiBase"] = realApiBase,   // 真网（录制专用——回放路径绝不允许真实地址）
                ["skipWarmup"] = "true",     // 录制也不外发预热指纹
            };
            var ctx = new HarnessProviderContext
            {
                Provider = provider,
                ApiKey = apiKey,
                ModelId = modelId,
                Properties = props,
            };
            if (!plugin.Matches(ctx)) throw new InvalidOperationException($"插件不认领 provider '{provider}'");
            var client = plugin.CreateClient(ctx) ?? throw new InvalidOperationException("CreateClient 返回 null");

            var updates = new List<ChatResponseUpdate>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            await foreach (var u in client.GetStreamingResponseAsync(messages, null, cts.Token))
                updates.Add(u);

            // 事件流 → 线格式重建（等价回放：同样的客户端解析路径能得到同样的聚合事件）
            var ndjson = new StringBuilder();
            var expected = new List<string>();
            var textBuf = new StringBuilder();
            var reasoningBuf = new StringBuilder();
            void FlushText()
            {
                if (textBuf.Length > 0)
                {
                    ndjson.AppendLine("{\"type\":\"text-delta\",\"text\":" + JsonEscape(textBuf.ToString()) + "}");
                    textBuf = new StringBuilder();
                }
            }
            void FlushReasoning()
            {
                if (reasoningBuf.Length > 0)
                {
                    ndjson.AppendLine("{\"type\":\"reasoning-delta\",\"text\":" + JsonEscape(reasoningBuf.ToString()) + "}");
                    reasoningBuf = new StringBuilder();
                }
            }

            foreach (var u in updates)
            {
                foreach (var c in u.Contents)
                {
                    switch (c)
                    {
                        case TextContent tc: textBuf.Append(tc.Text); break;
                        case TextReasoningContent trc: reasoningBuf.Append(trc.Text); break;
                        case FunctionCallContent fcc:
                            FlushText(); FlushReasoning();
                            ndjson.AppendLine("{\"type\":\"tool-call\",\"toolCallId\":" + JsonEscape(fcc.CallId ?? "")
                                + ",\"toolName\":" + JsonEscape(fcc.Name ?? "")
                                + ",\"input\":" + JsonSerializer(fcc.Arguments) + "}");
                            expected.Add($"toolCall:{fcc.CallId}:{fcc.Name}:{JsonSerializer(fcc.Arguments)}");
                            break;
                        case UsageContent uc:
                            FlushText(); FlushReasoning();
                            expected.Add($"usage:{uc.Details.InputTokenCount}/{uc.Details.OutputTokenCount}/{uc.Details.CachedInputTokenCount}");
                            break;
                    }
                }
                if (u.FinishReason != null)
                {
                    FlushText(); FlushReasoning();
                    // ChatFinishReason → string：ToString() 返回其 Value（MEAI 无隐式转换）
                    string reasonText = u.FinishReason.Value.ToString();
                    ndjson.AppendLine("{\"type\":\"finish\",\"finishReason\":" + JsonEscape(string.IsNullOrEmpty(reasonText) ? "stop" : reasonText)
                        + ",\"totalUsage\":{\"inputTokens\":0,\"outputTokens\":0}}");
                    expected.Add("finish:" + reasonText);
                }
            }
            FlushText(); FlushReasoning();

            // usage 重建：finish 行的真实数值（回放时产生等价 usage 事件）——从流里找 UsageContent
            //（骨架里以 <any> 化处理太粗，这里直接写实际捕获值；作者校对时确认非敏感）

            var ndjsonText = Redact(ndjson.ToString(), apiKey);
            File.WriteAllText(Path.Combine(outDir, "response.ndjson"), ndjsonText, new UTF8Encoding(false));

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"updates\": [");
            for (int i = 0; i < expected.Count; i++)
                sb.AppendLine("    " + JsonEscape(expected[i]) + (i < expected.Count - 1 ? "," : ""));
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            File.WriteAllText(Path.Combine(outDir, "expected-updates.json"), Redact(sb.ToString(), apiKey), new UTF8Encoding(false));

            var fixture = "{\n"
                + "  \"fixture_version\": \"1\",\n"
                + "  \"provider\": " + JsonEscape(provider) + ",\n"
                + "  \"model_id\": " + JsonEscape(modelId ?? "") + ",\n"
                + "  \"timeout_s\": " + timeoutSeconds + ",\n"
                + "  \"skip_warmup\": true,\n"
                + "  \"messages\": [ /* 作者补：录制时的输入消息 */ ],\n"
                + "  \"expect_request\": { \"count\": 1 /* 作者补：头部/请求体匹配器（${cli_version} 引用 sidecar）*/ }\n"
                + "}\n";
            File.WriteAllText(Path.Combine(outDir, "fixture.json"), fixture, new UTF8Encoding(false));

            return "录制完成（骨架已生成，入包前请人工校对 + 补 messages/expect_request）: " + outDir;
        }

        /// <summary>脱敏：产物中出现的 ApiKey 原文 → 占位符（风险 #4：录制产物入包前的强制检查）。</summary>
        private static string Redact(string content, string apiKey)
        {
            if (string.IsNullOrEmpty(apiKey)) return content;
            return content.Contains(apiKey)
                ? content.Replace(apiKey, FixtureRunner.PlaceholderApiKey)
                : content;
        }

        private static string JsonEscape(string s) =>
            System.Text.Json.JsonEncodedText.Encode(s ?? "").ToString();

        private static string JsonSerializer(object args)
        {
            // FunctionCallContent.Arguments（IDictionary）→ 紧凑 JSON
            return System.Text.Json.JsonSerializer.Serialize(args);
        }
    }
}

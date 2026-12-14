using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using WinAgent.Core.Configuration;
using WinAgent.Core.Llm;
using WinAgent.Core.Llm.PiAi;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Tests
{
    /// <summary>
    /// OpenCode 会话路由头（2026-12-14 用户报「400 MissingSessionID」）：
    /// OpenCode Go 端点要求每个对话带稳定的 x-opencode-session，缺头直接 400。
    /// PiAiCs 的注入逻辑（ApiShared.BuildHeaders）只在调用方给了 SessionId 时才生效，
    /// 宿主此前从未传 → 修复在宿主侧不可见。本组用例锁三段接线：
    /// MeaiMapper 打包会话 id → PiAiMapper 落到 PiSimpleStreamOptions.SessionId
    /// → 真实请求上带出 x-opencode-session（非 opencode 域不得带）。
    /// </summary>
    [TestFixture]
    public class OpenCodeSessionHeaderTests
    {
        private const string SessionKey = "winagent_session_id";

        private static ModelConfig Model(string baseUrl) => new ModelConfig
        {
            Name = "opencode-go-test",
            Protocol = "openai-compatible",
            BaseUrl = baseUrl,
            ApiKey = "test-key",
            ModelId = "deepseek-v4.1-flash",
        };

        private static MEAI.ChatOptions Options(string sessionId)
        {
            var options = new MEAI.ChatOptions();
            if (options.AdditionalProperties == null)
                options.AdditionalProperties = new MEAI.AdditionalPropertiesDictionary();
            options.AdditionalProperties[SessionKey] = sessionId;
            return options;
        }

        private const string SseBody =
            "data: {\"id\":\"c1\",\"object\":\"chat.completion.chunk\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"hi\"},\"finish_reason\":null}]}\n\n" +
            "data: {\"id\":\"c1\",\"object\":\"chat.completion.chunk\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]," +
            "\"usage\":{\"prompt_tokens\":1,\"completion_tokens\":1,\"total_tokens\":2}}\n\n" +
            "data: [DONE]\n\n";

        /// <summary>跑一遍完整 Pi 客户端流，返回真实发出的请求（Fetch 拦截，不触网）。</summary>
        private static async Task<HttpRequestMessage> SendAndCapture(string baseUrl, string sessionId)
        {
            var client = new PiAiChatClient(Model(baseUrl));
            HttpRequestMessage captured = null;
            client.FetchOverride = (req, ct) =>
            {
                captured = req;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(SseBody, Encoding.UTF8, "text/event-stream"),
                });
            };

            var options = sessionId == null ? null : Options(sessionId);
            await foreach (var _ in client.GetStreamingResponseAsync(
                new[] { new MEAI.ChatMessage(MEAI.ChatRole.User, "hi") }, options, CancellationToken.None))
            {
            }
            return captured;
        }

        [Test]
        public void ToMeaiOptions_PacksSessionId()
        {
            var options = MeaiMapper.ToMeaiOptions(
                new ChatRequest { Messages = new List<ChatMessage>() },
                Model("https://opencode.ai/inference/go/openai/v1"),
                null,
                "winagent-conv-42");

            Assert.That(options.AdditionalProperties.TryGetValue(SessionKey, out var value), Is.True);
            Assert.That(value, Is.EqualTo("winagent-conv-42"));
        }

        [Test]
        public void ToMeaiOptions_NoSessionIdWhenAbsent()
        {
            var options = MeaiMapper.ToMeaiOptions(
                new ChatRequest { Messages = new List<ChatMessage>() },
                Model("https://opencode.ai/inference/go/openai/v1"),
                null);

            Assert.That(options.AdditionalProperties.ContainsKey(SessionKey), Is.False);
        }

        [Test]
        public void ToSimpleOptions_MapsSessionIdToPi()
        {
            var pi = PiAiMapper.ToSimpleOptions(
                Options("winagent-conv-42"),
                Model("https://opencode.ai/inference/go/openai/v1"),
                CancellationToken.None);

            Assert.That(pi.SessionId, Is.EqualTo("winagent-conv-42"));
        }

        [Test]
        public async Task PiClient_SendsHeader_ForOpenCodeHost()
        {
            var req = await SendAndCapture("https://opencode.ai/inference/go/openai/v1", "winagent-conv-42");

            Assert.That(req, Is.Not.Null);
            Assert.That(req.Headers.TryGetValues("x-opencode-session", out var values), Is.True,
                "opencode.ai 域必须带 x-opencode-session，否则网关 400 MissingSessionID");
            Assert.That(string.Join(",", values), Is.EqualTo("winagent-conv-42"));
        }

        [Test]
        public async Task PiClient_OmitsHeader_ForOtherHosts()
        {
            var req = await SendAndCapture("https://api.z.ai/api/coding/paas/v4", "winagent-conv-42");

            Assert.That(req, Is.Not.Null);
            Assert.That(req.Headers.Contains("x-opencode-session"), Is.False,
                "他域不得带 OpenCode 私有头");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using WinAgent.Core.Plugins;
using WinAgent.Plugins.Abstractions;
using MEAI = Microsoft.Extensions.AI;
using WinAgent.Core.Configuration;

namespace WinAgent.Tests
{
    /// <summary>
    /// 宿主 LLM 单趟补全服务（契约 v1.4，C3）：配置快照注入 + fake IChatClient——
    /// 可用性纯内存判定 / 成功路径（GetResponseAsync 口径，MEAI 10.x 无 CompleteAsync）/
    /// 异常吞掉返 null / 超时兜底 / ContentFilter 拒绝 / 审计行（内容不落日志）。
    /// </summary>
    [TestFixture]
    public class LlmCompletionServiceTests
    {
        private static HarnessConfig ConfigWithModel(bool enabled = true, string key = "k")
        {
            var m = new ModelConfig { Name = "m1", Enabled = enabled, ApiKey = key };
            return new HarnessConfig
            {
                Agent = new AgentConfig { ActiveModelId = "m1", Models = new Dictionary<string, ModelConfig> { { "m1", m } } },
            };
        }

        private sealed class FakeClient : MEAI.IChatClient
        {
            public Func<IList<MEAI.ChatMessage>, MEAI.ChatOptions, MEAI.ChatResponse> OnCall;
            public void Dispose() { }
            public Task<MEAI.ChatResponse> GetResponseAsync(IEnumerable<MEAI.ChatMessage> messages, MEAI.ChatOptions options, CancellationToken ct)
            {
                var resp = OnCall(new List<MEAI.ChatMessage>(messages), options);
                return Task.FromResult(resp);
            }
            public object GetService(Type serviceType, object key) { return null; }
            public IAsyncEnumerable<MEAI.ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<MEAI.ChatMessage> messages, MEAI.ChatOptions options, CancellationToken ct) { throw new NotSupportedException(); }
        }

        private static MEAI.ChatResponse TextResponse(string text, MEAI.ChatFinishReason? finish = null)
        {
            return new MEAI.ChatResponse(new List<MEAI.ChatMessage> { new MEAI.ChatMessage(MEAI.ChatRole.Assistant, text) })
            {
                FinishReason = finish,
            };
        }

        [Test]
        public void IsAvailable_NullConfig_False()
        {
            var svc = new LlmCompletionService(() => null, null);
            Assert.IsFalse(svc.IsAvailable, "Program.Config 为 null（时序/测试）恒 false");
        }

        // ── v1.5（2026-10-26 AI 建议强化）：模型清单 / 指定模型 / 禁思考 ──

        [Test]
        public void ListModels_EnabledOnly_ExpandedByModelId_Grouped()
        {
            // 口径对齐输入栏模型选择弹窗：Enabled 过滤（不要求钥匙——钥匙可能在凭据网关侧，
            // 2026-10-26 用户实录"模型列表不全"根因）、多型号配置逐 id 展开、组间按弹窗 Order。
            var cfg = new HarnessConfig
            {
                Agent = new AgentConfig
                {
                    ActiveModelId = "a",
                    Models = new Dictionary<string, ModelConfig>
                    {
                        { "a", new ModelConfig { Name = "A", Enabled = true, ApiKey = "k", ModelId = "glm-5.3", BaseUrl = "https://open.bigmodel.cn/api/paas/v4" } },
                        { "b", new ModelConfig { Enabled = false, ModelId = "x" } },   // 禁用不列
                        { "c", new ModelConfig { Enabled = true, ModelIds = new List<string> { "q1", "q2" } } },   // 多型号展开两行（无钥匙照列）
                    },
                },
            };
            var svc = new LlmCompletionService(() => cfg, null);
            var list = svc.ListModels();
            Assert.AreEqual(3, list.Count, "a(1行)+c(2行)；禁用的 b 不列；无钥匙的 c 照列（弹窗同口径）");
            Assert.AreEqual("glm-5.3", list[0].ModelId, "具体型号 id");
            Assert.AreEqual("Glm 5.3", list[0].Name, "行标签=该行型号的展示名（弹窗 DisplayModelName 同款），非配置名");
            Assert.IsTrue(list[0].ThinkingLocked, "GLM-5.3=禁不了思考（警示标）");
            Assert.AreEqual("c", list[1].Id);
            Assert.AreEqual("q1", list[1].ModelId);
            Assert.AreEqual("Q1", list[1].Name, "多型号配置逐行各自展示名（旧配置名会让整组同名）");
            Assert.AreEqual("q2", list[2].ModelId);
            Assert.AreEqual("Q2", list[2].Name);
            Assert.IsFalse(string.IsNullOrEmpty(list[0].GroupKey), "分组 key 就位");
            Assert.IsFalse(string.IsNullOrEmpty(list[0].GroupName), "分组显示名就位");
        }

        [TestCase("glm-5.3", true)]
        [TestCase("GLM-5.3-Plus", true)]
        [TestCase("deepseek-r1", true)]
        [TestCase("deepseek-chat", false)]
        [TestCase("qwen3-max", false)]
        [TestCase("qwen3-235b-thinking", true)]
        [TestCase("gemini-2.5-pro", true)]
        [TestCase("gemini-2.5-flash", false)]
        public void ThinkingLocked_FamilyMatch(string mid, bool expected)
        {
            Assert.AreEqual(expected, LlmCompletionService.IsThinkingLocked(mid));
        }

        [Test]
        public void CompleteAsync_ModelKeyAndVariant_PicksRequested()
        {
            WinAgent.Core.Configuration.ModelConfig seen = null;
            var cfg = new HarnessConfig
            {
                Agent = new AgentConfig
                {
                    ActiveModelId = "a",
                    Models = new Dictionary<string, ModelConfig>
                    {
                        { "a", new ModelConfig { Name = "A", ModelId = "glm-x", Enabled = true, ApiKey = "k" } },
                        { "fast", new ModelConfig { Name = "Fast", ModelIds = new List<string> { "f1", "f2" }, Enabled = true, ApiKey = "k" } },
                    },
                },
            };
            var svc = new LlmCompletionService(() => cfg, m => { seen = m; return new FakeClient
            {
                OnCall = (msgs, opts) => TextResponse("ok"),
            }; });
            var res = svc.CompleteAsync("plugin:test", new LlmCompletionRequest
            {
                Prompt = "p",
                ModelKey = "fast",
                ModelVariantId = "f2",
                DisableThinking = true,
            }, CancellationToken.None).Result;
            Assert.IsNotNull(res);
            Assert.AreEqual("f2", res.ModelId, "结果模型=指定型号");
            Assert.AreEqual("f2", seen.ModelId, "工厂收到覆写后的具体型号");
            Assert.AreEqual("off", seen.EffortLevel, "禁思考与型号覆写组合生效（克隆档位 off）");
        }

        [Test]
        public void CompleteAsync_ModelKeyUnknown_FallsBackToActive()
        {
            WinAgent.Core.Configuration.ModelConfig seen = null;
            var svc = new LlmCompletionService(() => ConfigWithModel(), m => { seen = m; return new FakeClient
            {
                OnCall = (msgs, opts) => TextResponse("ok"),
            }; });
            var res = svc.CompleteAsync("plugin:test", new LlmCompletionRequest { Prompt = "p", ModelKey = "no-such" }, CancellationToken.None).Result;
            Assert.IsNotNull(res, "未知配置键回落活动配置仍成功");
            Assert.AreEqual("m1", res.ModelId);
        }

        [Test]
        public void CompleteAsync_DisableThinking_ClonesEffortOff()
        {
            WinAgent.Core.Configuration.ModelConfig seen = null;
            var cfg = ConfigWithModel();
            cfg.Agent.Models["m1"].EffortLevels = new Dictionary<string, string> { { "glm-x", "high" } };
            cfg.Agent.Models["m1"].ModelId = "glm-x";
            var svc = new LlmCompletionService(() => cfg, m => { seen = m; return new FakeClient
            {
                OnCall = (msgs, opts) => TextResponse("ok"),
            }; });
            var res = svc.CompleteAsync("plugin:test", new LlmCompletionRequest { Prompt = "p", DisableThinking = true }, CancellationToken.None).Result;
            Assert.IsNotNull(res);
            Assert.AreEqual("off", seen.EffortLevel, "禁思考=工厂收到的克隆配置档位 off（Pi 路由 Reasoning=off 发禁思考参数）");
            Assert.AreEqual("high", cfg.Agent.Models["m1"].EffortLevel, "源配置档位不被改动");
        }

        [Test]
        public void CompleteAsync_DisableThinking_OnLockedModel_FallsToEffortLow()
        {
            // 2026-10-26 加固①：GLM-5.3 系官方对 thinking.type=disabled 直接报 400——
            // 锁死家族禁思考参数不发，改发 effort=low（5.3 系官方口径：只认 low/high/max）。
            WinAgent.Core.Configuration.ModelConfig seen = null;
            var cfg = ConfigWithModel();
            cfg.Agent.Models["m1"].ModelId = "glm-5.3-flash";
            var svc = new LlmCompletionService(() => cfg, m => { seen = m; return new FakeClient
            {
                OnCall = (msgs, opts) => TextResponse("ok"),
            }; });
            var res = svc.CompleteAsync("plugin:test", new LlmCompletionRequest { Prompt = "p", DisableThinking = true }, CancellationToken.None).Result;
            Assert.IsNotNull(res);
            Assert.AreEqual("low", seen.EffortLevel, "锁死家族禁思考→降强度 low（不发 disabled 防 400）");
        }

        [Test]
        public void ListModels_MarksActiveConfig()
        {
            var cfg = new HarnessConfig
            {
                Agent = new AgentConfig
                {
                    ActiveModelId = "b",
                    Models = new Dictionary<string, ModelConfig>
                    {
                        { "a", new ModelConfig { Enabled = true, ModelId = "x1" } },
                        { "b", new ModelConfig { Enabled = true, ModelId = "x2", ModelIds = new List<string> { "x1", "x2" } } },
                    },
                },
            };
            var list = new LlmCompletionService(() => cfg, null).ListModels();
            // 多型号活动配置：只有当前型号（ModelId=x2）那一行标 IsActive（全标会让"跟随会话"
            // 解析到错误型号——2026-10-26 用户实录"模型列表错漏"）
            var activeRows = list.Where(x => x.IsActive).ToList();
            Assert.AreEqual(1, activeRows.Count, "活动配置多型号展开后只有当前型号一行标 IsActive");
            Assert.AreEqual("x2", activeRows[0].ModelId);
            Assert.AreEqual("b", activeRows[0].Id);
        }

        [Test]
        public void ListModels_UnknownGroups_KeepAppearanceOrder()
        {
            // 自定义供应商（未知组）按出现序稳定追加——与输入栏弹窗同口径（字母重排=错序）。
            var cfg = new HarnessConfig
            {
                Agent = new AgentConfig
                {
                    ActiveModelId = "z",
                    Models = new Dictionary<string, ModelConfig>
                    {
                        { "zeta", new ModelConfig { Enabled = true, ModelId = "m1", Provider = "zeta" } },
                        { "alpha", new ModelConfig { Enabled = true, ModelId = "m2", Provider = "alpha" } },
                    },
                },
            };
            var list = new LlmCompletionService(() => cfg, null).ListModels();
            Assert.AreEqual("zeta", list[0].GroupKey, "未知组保持出现序（zeta 先出现），不按字母重排");
            Assert.AreEqual("alpha", list[1].GroupKey);
        }

        [Test]
        public void CompleteAsync_NoDisable_KeepsConfigEffort()
        {
            WinAgent.Core.Configuration.ModelConfig seen = null;
            var cfg = ConfigWithModel();
            cfg.Agent.Models["m1"].EffortLevels = new Dictionary<string, string> { { "glm-x", "low" } };
            cfg.Agent.Models["m1"].ModelId = "glm-x";
            var svc = new LlmCompletionService(() => cfg, m => { seen = m; return new FakeClient
            {
                OnCall = (msgs, opts) => TextResponse("ok"),
            }; });
            svc.CompleteAsync("plugin:test", new LlmCompletionRequest { Prompt = "p" }, CancellationToken.None).Wait();
            Assert.AreEqual("low", seen.EffortLevel, "未要求禁思考=保持模型原档位");
        }

        [Test]
        public void IsAvailable_NoActiveModel_False()
        {
            var cfg = new HarnessConfig { Agent = new AgentConfig() };
            var svc = new LlmCompletionService(() => cfg, null);
            Assert.IsFalse(svc.IsAvailable);
        }

        [TestCase(false, "k", TestName = "禁用模型")]
        [TestCase(true, "", TestName = "无钥匙")]
        [TestCase(true, null, TestName = "钥匙null")]
        public void IsAvailable_DisabledOrKeyless_False(bool enabled, string key)
        {
            var svc = new LlmCompletionService(() => ConfigWithModel(enabled, key), null);
            Assert.IsFalse(svc.IsAvailable);
        }

        [Test]
        public void IsAvailable_Healthy_True()
        {
            var svc = new LlmCompletionService(() => ConfigWithModel(), null);
            Assert.IsTrue(svc.IsAvailable);
        }

        [Test]
        public async Task CompleteAsync_ReturnsText_AndLimitsOutput()
        {
            MEAI.ChatOptions seen = null;
            var svc = new LlmCompletionService(() => ConfigWithModel(), m => new FakeClient
            {
                OnCall = (msgs, opts) => { seen = opts; return TextResponse("OrderId, "); },
            });
            var res = await svc.CompleteAsync("sql", new LlmCompletionRequest { Prompt = "p", MaxOutputTokens = 64, PurposeTag = "t" }, CancellationToken.None);
            Assert.NotNull(res);
            Assert.AreEqual("OrderId, ", res.Text);
            Assert.AreEqual("m1", res.ModelId);
            Assert.AreEqual(64, seen.MaxOutputTokens, "MaxOutputTokens 透传");
        }

        [Test]
        public async Task CompleteAsync_ClientThrows_ReturnsNull()
        {
            var svc = new LlmCompletionService(() => ConfigWithModel(), m => new FakeClient
            {
                OnCall = (msgs, opts) => { throw new InvalidOperationException("网络炸了"); },
            });
            var res = await svc.CompleteAsync("sql", new LlmCompletionRequest { Prompt = "p" }, CancellationToken.None);
            Assert.Null(res, "任意异常吞掉返回 null（插件静默降级）");
        }

        [Test]
        public async Task CompleteAsync_Cancelled_ReturnsNull()
        {
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var svc = new LlmCompletionService(() => ConfigWithModel(), m => new FakeClient
            {
                OnCall = (msgs, opts) => { throw new OperationCanceledException(cts.Token); },
            });
            var res = await svc.CompleteAsync("sql", new LlmCompletionRequest { Prompt = "p" }, cts.Token);
            Assert.Null(res);
        }

        [Test]
        public async Task CompleteAsync_ContentFilter_ReturnsNull()
        {
            var svc = new LlmCompletionService(() => ConfigWithModel(), m => new FakeClient
            {
                OnCall = (msgs, opts) => TextResponse("x", MEAI.ChatFinishReason.ContentFilter),
            });
            var res = await svc.CompleteAsync("sql", new LlmCompletionRequest { Prompt = "p" }, CancellationToken.None);
            Assert.Null(res, "ContentFilter 按失败处理（PiAi 静默错误文本防线）");
        }

        [Test]
        public async Task CompleteAsync_NoConfig_ReturnsNull()
        {
            var svc = new LlmCompletionService(() => null, m => { Assert.Fail("无配置不得建客户端"); return null; });
            var res = await svc.CompleteAsync("sql", new LlmCompletionRequest { Prompt = "p" }, CancellationToken.None);
            Assert.Null(res);
        }

        [Test]
        public async Task CompleteAsync_FactoryThrows_ReturnsNull()
        {
            var svc = new LlmCompletionService(() => ConfigWithModel(), m => { throw new ArgumentException("空钥匙"); });
            var res = await svc.CompleteAsync("sql", new LlmCompletionRequest { Prompt = "p" }, CancellationToken.None);
            Assert.Null(res, "工厂异常（如 Anthropic 空钥匙 throw）不外泄");
        }

        [Test]
        public void Gateway_NullService_UnavailableAndNullResult()
        {
            var gw = new CredentialGateway("p", new PluginManifest(), "dir", new Version(1, 0));
            Assert.IsFalse(gw.IsCompletionAvailable);
            Assert.Null(gw.CompleteAsync(new LlmCompletionRequest { Prompt = "p" }, CancellationToken.None).GetAwaiter().GetResult());
        }
    }
}

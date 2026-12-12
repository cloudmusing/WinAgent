using System;
using System.Collections.Generic;
using System.Diagnostics;
using WinAgent.Core.Services;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinAgent.Plugins.Abstractions;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Plugins
{
    /// <summary>
    /// 宿主 LLM 单趟补全服务（契约 v1.4 的 ILlmCompletionHost 实现，C3，SQL 编辑器 AI 建议）：
    /// 复用 ChatClientFactory 按当前会话配置建客户端，单趟无工具（MEAI 10.x GetResponseAsync——
    /// 无 CompleteAsync，审核 R2-P1 实查）；每次调用局部建客户端+读配置快照（并发安全；
    /// 客户端无句柄泄漏——PiAi 共享 HttpClient/其余 Dispose 空实现）。
    /// 审核纪律落地：IsCompletionAvailable 纯内存判定（绝不触工厂/加载器——Initialize 期死锁雷）；
    /// 超时以 ct 为准、TimeoutMs 仅兜底；审计行内容不落日志、tokens 容 null 记 "-"；
    /// PiAi 流错误静默文本防线（FinishReason 异常组合按失败返回 null）。
    /// </summary>
    public sealed class LlmCompletionService
    {
        public static LlmCompletionService Instance { get; } = new LlmCompletionService();

        private readonly Func<WinAgent.HarnessConfig> _configProvider;
        private readonly Func<WinAgent.Core.Configuration.ModelConfig, MEAI.IChatClient> _clientFactory;
        private readonly Action<string> _log;

        public LlmCompletionService()
            : this(() => Program.Config, null, null)
        {
        }

        /// <summary>测试构造：配置快照源与客户端工厂皆可注入（fake IChatClient）。</summary>
        public LlmCompletionService(
            Func<WinAgent.HarnessConfig> configProvider,
            Func<WinAgent.Core.Configuration.ModelConfig, MEAI.IChatClient> clientFactory,
            Action<string> log = null)
        {
            _configProvider = configProvider;
            _clientFactory = clientFactory ?? (cfg => Core.Llm.ChatClientFactory.Create(cfg));
            _log = log ?? new Action<string>(msg => AppLogger.Info(msg));
        }

        /// <summary>纯内存判定：Program.Config 快照 → 活动模型存在/启用/有钥匙（null 全 false）。</summary>
        public bool IsAvailable
        {
            get
            {
                try
                {
                    var agent = _configProvider()?.Agent;
                    if (agent == null || string.IsNullOrWhiteSpace(agent.ActiveModelId)) return false;
                    WinAgent.Core.Configuration.ModelConfig m;
                    if (agent.Models == null || !agent.Models.TryGetValue(agent.ActiveModelId, out m) || m == null) return false;
                    if (!m.Enabled) return false;
                    return !string.IsNullOrWhiteSpace(m.ApiKey);
                }
                catch { return false; }
            }
        }

        /// <summary>可用模型清单（v1.5，纯内存）。口径对齐输入栏模型选择弹窗：Enabled 过滤
        ///（不要求钥匙——钥匙可能在凭据网关侧）、多型号配置逐 id 展开、供应商分组排序。
        /// 顺序即插件展示顺序（组间按 ModelGrouping.Order，组内配置字典序）。</summary>
        public List<LlmModelInfo> ListModels()
        {
            var list = new List<LlmModelInfo>();
            try
            {
                var agent = _configProvider()?.Agent;
                if (agent?.Models == null) return list;
                foreach (var kv in agent.Models)
                {
                    var m = kv.Value;
                    if (m == null || !m.Enabled) continue;
                    bool isActiveCfg = string.Equals(kv.Key, agent.ActiveModelId, StringComparison.OrdinalIgnoreCase);
                    var ids = m.ModelIds != null && m.ModelIds.Count > 0 ? m.ModelIds : new List<string> { m.ModelId ?? "" };
                    string gk = null;
                    foreach (var mid in ids)
                    {
                        if (string.IsNullOrWhiteSpace(mid)) continue;
                        if (gk == null) gk = WinAgent.UI.ModelGrouping.GroupKey(m);
                        // IsActive 只标活动配置的**当前型号**那一行（多型号配置逐 id 展开——
                        // 全标会让"跟随会话"解析到错误型号；配置无单值 ModelId 时才全标兜底）
                        bool isActive = isActiveCfg
                            && (string.IsNullOrWhiteSpace(m.ModelId)
                                || string.Equals(mid, m.ModelId, StringComparison.OrdinalIgnoreCase));
                        list.Add(new LlmModelInfo
                        {
                            Id = kv.Key,
                            // 行标签=该行具体型号的展示名（弹窗同款 DisplayModelName——逐行不同；
                            // 旧用配置名导致多型号配置整组同名，2026-10-26 用户实录"显示有问题"）
                            Name = WinAgent.UI.ModelGrouping.DisplayModelName(mid),
                            ModelId = mid.Trim(),
                            GroupKey = gk,
                            GroupName = WinAgent.UI.ModelGrouping.Label(gk),
                            ThinkingLocked = IsThinkingLocked(mid),
                            IsActive = isActive,
                        });
                    }
                }
                // 组间排序对齐弹窗：已知预设组按 Order 提前，未知组（自定义供应商）**按出现序
                // 稳定追加**（弹窗口径；此前按 Id 字母序重排与弹窗对不上=用户实录"列表错"）。
                // LINQ OrderBy 是稳定排序——未知组（Rank 相同）保持枚举出现序。
                int Rank(LlmModelInfo x) { var i = Array.IndexOf(WinAgent.UI.ModelGrouping.Order, x.GroupKey); return i < 0 ? 999 : i; }
                list = list.OrderBy(Rank).ToList();
            }
            catch { }
            return list;
        }

        /// <summary>纯思考模型家族（禁思考参数被供应商忽略——ThinkingParamRouter 名单同源）：
        /// GLM-5.3 / DeepSeek-R1 系 / Kimi-K2-Thinking / Qwen 思考变体 / MiniMax M2.x /
        /// Grok 4+ / Gemini 2.5 Pro·3 系。宽松 contains：误报（多警示）优于漏报。</summary>
        internal static bool IsThinkingLocked(string modelId)
        {
            var id = (modelId ?? "").ToLowerInvariant();
            if (id.Length == 0) return false;
            if (id.Contains("glm-5.3")) return true;
            if (id.Contains("deepseek-r1") || id.Contains("deepseek-reasoner")) return true;
            if (id.Contains("kimi-k2-thinking")) return true;
            if (id.Contains("qwen") && (id.Contains("-thinking") || id.Contains("qvq"))) return true;
            if (id.Contains("minimax-m2") || id.Contains("minimax-m2.5")) return true;
            if (id.Contains("grok-4")) return true;
            if (id.Contains("gemini-2.5-pro") || id.Contains("gemini-3")) return true;
            return false;
        }

        public async Task<LlmCompletionResult> CompleteAsync(string pluginId, LlmCompletionRequest request, CancellationToken ct)
        {
            if (request == null || string.IsNullOrEmpty(request.Prompt)) return null;
            var sw = Stopwatch.StartNew();
            string modelId = null;
            try
            {
                var agent = _configProvider()?.Agent;
                if (agent == null || string.IsNullOrWhiteSpace(agent.ActiveModelId)
                    || agent.Models == null || !agent.Models.TryGetValue(agent.ActiveModelId, out var m) || m == null || !m.Enabled)
                {
                    Audit(pluginId, request, "unavailable", sw.ElapsedMilliseconds, 0, "-");
                    return null;
                }
                // v1.5 指定模型：ModelKey（配置键）命中且启用则覆盖；ModelVariantId（具体型号）
                // 属于该配置时覆写型号；未命中回落活动配置。
                if (!string.IsNullOrWhiteSpace(request.ModelKey)
                    && !string.Equals(request.ModelKey, agent.ActiveModelId, StringComparison.OrdinalIgnoreCase)
                    && agent.Models.TryGetValue(request.ModelKey, out var picked) && picked != null && picked.Enabled)
                {
                    m = picked;
                }
                string variant = null;
                if (!string.IsNullOrWhiteSpace(request.ModelVariantId)
                    && !string.Equals(request.ModelVariantId, m.ModelId, StringComparison.OrdinalIgnoreCase)
                    && m.ModelIds != null && m.ModelIds.Contains(request.ModelVariantId))
                    variant = request.ModelVariantId;
                modelId = variant ?? m.ModelId ?? m.Name ?? agent.ActiveModelId;
                // v1.5 禁思考/型号覆写：克隆配置（CloneForSubAgent 全字段口径——源 config 不动）。
                // Pi 路径 Reasoning=off→各协议 ThinkingFormat 发禁思考参数；legacy 路径同源路由。
                // 思考锁死家族（GLM-5.3 系等，2026-10-26 用户问证加固）：官方对 thinking.type=
                // disabled 直接报 400——禁思考参数一发就废一轮请求。改发 effort=low（5.3 系
                // 官方口径：只认 low/high/max 强度档），尽力缩短思考而非硬禁。
                bool thinkingLocked = IsThinkingLocked(modelId);
                if (request.DisableThinking || variant != null)
                {
                    var eff = request.DisableThinking && !thinkingLocked ? "off"
                        : request.DisableThinking ? "low"   // 锁死家族：禁不了就降到最低强度
                        : (IsValidEffort(m.EffortLevel) ? m.EffortLevel : "low");
                    var clone = m.CloneForSubAgent(eff);
                    if (variant != null)
                    {
                        clone.ModelId = variant;
                        if (clone.EffortLevels != null) clone.EffortLevels[variant] = eff;
                    }
                    m = clone;
                }

                // 超时以 ct 为准；TimeoutMs 仅兜底钳制（审核 R2#16）
                CancellationTokenSource linked = null;
                var effective = ct;
                if (request.TimeoutMs > 0)
                {
                    linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    linked.CancelAfter(request.TimeoutMs);
                    effective = linked.Token;
                }
                MEAI.IChatClient client;
                try { client = _clientFactory(m); }
                catch (Exception fex)
                {
                    AppLogger.Warn($"[plugin:{pluginId}] llm-complete factory-error: {fex.GetType().Name}");
                    Audit(pluginId, request, "factory-error", sw.ElapsedMilliseconds, 0, "-");
                    return null;
                }
                if (client == null) { Audit(pluginId, request, "no-client", sw.ElapsedMilliseconds, 0, "-"); return null; }

                var messages = new[] { new MEAI.ChatMessage(MEAI.ChatRole.User, request.Prompt) };
                var options = new MEAI.ChatOptions { MaxOutputTokens = request.MaxOutputTokens > 0 ? request.MaxOutputTokens : 128 };
                var resp = await client.GetResponseAsync(messages, options, effective).ConfigureAwait(false);
                if (resp == null) { Audit(pluginId, request, "null-response", sw.ElapsedMilliseconds, 0, "-"); return null; }

                var text = resp.Text;
                // PiAi 流错误静默文本防线（审核 R2#8）：FinishReason 异常组合按失败处理
                if (!string.IsNullOrEmpty(text))
                {
                    var fr = resp.FinishReason;
                    if (fr != null && fr.Value == MEAI.ChatFinishReason.ContentFilter)
                    {
                        Audit(pluginId, request, "content-filter", sw.ElapsedMilliseconds, 0, "-");
                        return null;
                    }
                }
                var usage = resp.Usage;
                Audit(pluginId, request, "ok", sw.ElapsedMilliseconds, text == null ? 0 : text.Length,
                    usage?.OutputTokenCount != null ? usage.OutputTokenCount.ToString() : "-");
                return new LlmCompletionResult { Text = text ?? "", ModelId = modelId };
            }
            catch (Exception ex)
            {
                var cancelled = ct.IsCancellationRequested || ex is OperationCanceledException;
                Audit(pluginId, request, cancelled ? "cancelled" : "error:" + ex.GetType().Name, sw.ElapsedMilliseconds, 0, "-");
                return null;
            }
        }

        /// <summary>CloneForSubAgent 档位白名单（AgentConfig 私有集合同款——克隆档位须合法）。</summary>
        private static bool IsValidEffort(string effort)
        {
            switch (effort)
            {
                case "minimal": case "off": case "low": case "medium": case "high": return true;
                default: return false;
            }
        }

        private void Audit(string pluginId, LlmCompletionRequest request, string outcome, long ms, int outChars, string tokens)
        {
            // 内容不落日志（提示词/回复都可能有用户 SQL）；tokens 容 null 记 "-"（审核 R2#17）
            try
            {
                _log($"[plugin:{pluginId}] llm-complete {request.PurposeTag ?? "-"} {outcome} {ms}ms out={outChars} tokens={tokens}");
            }
            catch { }
        }
    }
}

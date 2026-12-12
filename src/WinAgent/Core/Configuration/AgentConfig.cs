using System;
using System.Collections.Generic;
using System.IO;


namespace WinAgent.Core.Configuration
{
    /// <summary>
    /// 权限规则表。用户"允许并记住"/"拒绝并记住"的选择沉淀于此。
    /// 求值优先级:Deny > Ask > Allow(首匹配生效,deny 不可被覆盖)。
    /// 工具名匹配 AgentToolAttribute.Name(如 "delete_sheet"、"read_range")。
    /// 序列化兼容:旧 config.json 无此字段时反序列化取空表(属性初始化器赋值),所有工具走三分默认决策。
    /// </summary>
    public class PermissionConfig
    {
        /// <summary>显式放行(即使开关关也直接执行不弹窗)。</summary>
        public List<string> Allow { get; set; } = new List<string>();
        /// <summary>显式询问(每次弹窗,不沉淀)。</summary>
        public List<string> Ask { get; set; } = new List<string>();
        /// <summary>显式拒绝(永不执行,返回 error 回喂模型)。</summary>
        public List<string> Deny { get; set; } = new List<string>();
        /// <summary>「允许并记住」沉淀的参数模式（2026-10-02，Claude Code 同款口径）：
        /// 整工具名（"fs_write"）或命令前缀（"run_command:git" = 放行全部 git 子命令）。
        /// 持久化到 config 跨会话生效；权限门在 Ask 兜底之前匹配（config deny/ask 仍优先）。
        /// null=旧配置（无此键），按空表处理。</summary>
        public List<string> RememberPatterns { get; set; }
    }


    public class ModelConfig
    {

        public string Name { get; set; }
        public string ModelId { get; set; }
        public List<string> ModelIds { get; set; } = new List<string>();
        public string BaseUrl { get; set; }
        /// <summary>供应商名称（用户自定义，用于左栏归类）。空则按 BaseUrl/ModelId 嗅探，嗅探不到归「自定义」。</summary>
        public string Provider { get; set; }
        /// <summary>
        /// API 协议类型，决定走哪个 IChatClient 实现。
        /// openai-compatible（默认）= OpenAiCompatibleChatClient（手写 HTTP，/chat/completions + Bearer）
        /// anthropic = AnthropicMessagesClient（手写 HTTP，原生 Messages API + x-api-key）
        /// responses = ResponsesClient（手写 HTTP，/responses + Bearer，内置 web_search 联网搜索）
        /// 缺省/空值视为 openai-compatible（旧配置向后兼容）。
        /// </summary>
        public string Protocol { get; set; } = "openai-compatible";
        /// <summary>
        /// LLM 引擎选择（双引擎开关）："pi"（默认）= PiAiChatClient（pi-ai 移植版 PiAiCs，
        /// 思考参数变体/流式工具调用重组/prompt cache 语义由其内置 compat 探测接管）；
        /// "legacy" = 自研三客户端（逃生舱，显式配置才走）。
        /// 默认 pi：新建条目/UI 编辑重建/旧 config.json 缺字段/null 一律落到 PiAiCs
        /// （用户定稿 2026-09-11：三协议真网验证通过后全量切换，UI 尚无 Engine 控件，
        /// 默认值翻转同时根治「UI 重建条目被旧默认 legacy 静默覆盖」的坑）。
        /// 回滚 = 显式写 "legacy"。大小写不敏感。
        /// </summary>
        public string Engine { get; set; } = "pi";
        public string ApiKey { get; set; }
        public int ContextWindow { get; set; } = 32768;
        public Dictionary<string, int> ContextWindows { get; set; } = new Dictionary<string, int>();
        public int MaxTokens { get; set; } = 4096;
        public double Temperature { get; set; } = 0.3;
        public Dictionary<string, string> EffortLevels { get; set; } = new Dictionary<string, string>();

        private string _effortLevel = "low";

        public string EffortLevel
        {
            get
            {
                if (EffortLevels != null && EffortLevels.Count > 0 && !string.IsNullOrEmpty(ModelId))
                {
                    if (EffortLevels.TryGetValue(ModelId, out var e))
                        return e;
                }
                return _effortLevel;
            }
            set { _effortLevel = value ?? "low"; }
        }

        public bool ShouldSerializeEffortLevel() => false;

        public int GetContextWindow(string modelId)
        {
            if (ContextWindows != null && ContextWindows.Count > 0 && !string.IsNullOrEmpty(modelId)
                && ContextWindows.TryGetValue(modelId, out var cw) && cw > 0)
                return cw;
            // models.dev 目录层（2026-09-14）：显式按Id细分 > 目录真值 > 条目顶层静态值。
            // 顶层 ContextWindow 与 UI 默认 32768 无法区分（序列化总是写值），而目录带每模型
            // 真实窗口（如 deepseek-v4-flash 1M）——用它替换"没填=拍脑袋默认"；
            // 用户不认目录值时填 ContextWindows[modelId] 即可压制。未收录回落顶层，零行为变化。
            if (ModelsDevCatalog.TryGetLimits(modelId, out var catalogCtx, out _) && catalogCtx > 0)
                return catalogCtx;
            return ContextWindow;
        }

        /// <summary>
        /// 输出能力上限（预算侧预留用，2026-09-14）：models.dev 目录每模型 limit.output >
        /// config.MaxTokens（用户预算/静态默认 4096）。语义是"模型单次输出的能力上限"
        /// （防一次长输出把请求顶爆，同 Codex 的 cw−max_output 预留），与请求侧
        /// max_tokens 参数（PiAiMapper.ResolveDynamicMaxTokens，档位动态推导）是两回事。
        /// </summary>
        public int GetMaxOutputTokens(string modelId)
        {
            if (ModelsDevCatalog.TryGetLimits(modelId, out _, out var catalogOutput) && catalogOutput > 0)
                return catalogOutput;
            return MaxTokens;
        }

        public bool Enabled { get; set; } = true;

        // ── 子智能体克隆工厂（2026-09-14 子智能体一期；设计依据 docs/plans/2026-09-14-subagent-distill-research.md §3.2b）──
        // 两条实现红线（三层防线·构造层）：
        //   红线1 无条件显式覆盖档位：子与主线同 ModelId，EffortLevels[ModelId] 里躺的是主线档位
        //        （主力条目常为 max），不覆盖等于把"探索跑 max"的鲸鱼形态复制进子侧。
        //        签名强制 effort 必填且只收子侧允许的档位（max 不暴露——仅值得主线综合判断用），
        //        类型系统上不存在"克隆一份沿用了事"的通路。
        //   红线2 深拷贝集合：EffortLevels/ContextWindows/ModelIds 是引用类型，浅拷贝后改档会
        //        原地改掉主线正在使用的字典（主线 run 内档位被偷改 + 下次存盘固化成全局配置），
        //        P0-9 式共享状态事故。此处逐项 new 集合拷入，与源零共享引用。
        private static readonly HashSet<string> SubAgentEffortLevels = new HashSet<string>(StringComparer.Ordinal)
            { "minimal", "off", "low", "medium", "high" };

        /// <summary>
        /// 克隆本配置供子智能体使用：标量逐项拷贝 + 三集合深拷贝 + 无条件覆盖当前模型的 effort 档位。
        /// 唯一的子智能体 config 构造入口（入口工具只调工厂，不手写克隆）。
        /// </summary>
        public ModelConfig CloneForSubAgent(string effort)
        {
            if (string.IsNullOrWhiteSpace(effort) || !SubAgentEffortLevels.Contains(effort))
                throw new ArgumentException(
                    $"子智能体 effort 档位非法：'{effort}'。允许值：minimal/off/low/medium/high（max 不对子智能体开放）。", nameof(effort));

            var clone = new ModelConfig
            {
                Name = Name,
                ModelId = ModelId,
                BaseUrl = BaseUrl,
                Provider = Provider,
                Protocol = Protocol,
                Engine = Engine,
                ApiKey = ApiKey,
                ContextWindow = ContextWindow,
                MaxTokens = MaxTokens,
                Temperature = Temperature,
                Enabled = Enabled,
                // 红线2：三集合逐项深拷贝
                ModelIds = new List<string>(ModelIds ?? new List<string>()),
                ContextWindows = new Dictionary<string, int>(ContextWindows ?? new Dictionary<string, int>()),
                EffortLevels = new Dictionary<string, string>(EffortLevels ?? new Dictionary<string, string>()),
            };
            // 红线1：无条件覆盖（写进 clone 自己的字典，源 config 不受影响）。
            // ModelId 为空的防御路径下标量兜底也一并写入（EffortLevel getter 优先读字典）。
            if (!string.IsNullOrEmpty(clone.ModelId))
                clone.EffortLevels[clone.ModelId] = effort;
            clone.SetEffortLevelFallback(effort);
            return clone;
        }

        /// <summary>子智能体克隆用：写标量兜底档位（不序列化，仅在 ModelId 查字典失配时生效）。</summary>
        private void SetEffortLevelFallback(string value) { _effortLevel = value ?? "low"; }
    }

    public class AgentConfig : IConfigProvider
    {
        public string DefaultConfigVersion { get; set; }
        public string ActiveModelId { get; set; }
        public Dictionary<string, ModelConfig> Models { get; set; } = new Dictionary<string, ModelConfig>();

        /// <summary>
        /// 供应商中心化磁盘 schema 的序列化桥接属性（2026-09-15 方案 B）：
        /// 磁盘上模型以 "Providers"（键=供应商组键）持久化，本属性承载其视图；
        /// ConfigStore.Save 前填充并置空 Models、Load 后由 Providers 重建 Models。
        /// 运行时代码一律读写 Models——本属性仅作 JSON I/O 通道，不参与任何业务逻辑。
        /// </summary>
        public Dictionary<string, ProviderSchema.ProviderDiskRecord> Providers { get; set; }

        // 单条工具结果上限。对齐 Claude Code（~2000 行 / 256KB）：
        // 旧值 200 行 / 51200 字符历史性偏低——200 行限制会切断 VBA 大模块（千行级）导致语法残缺无法分析。
        // 256KB 是 LLM 友好的单次结果上限，不会撑爆上下文；表格类工具的行数消耗由 AI 用 read_range 分页参数控制。
        public int MaxToolResultSize { get; set; } = 262144;
        public int MaxToolResultRows { get; set; } = 2000;
        public int PreserveRecentMessages { get; set; } = 6;
        public int ToolExecutionTimeoutSeconds { get; set; } = 30;

        public int MaxPreviewRows { get; set; } = 20;
        public int MaxReadRows { get; set; } = 5000;
        public int MaxReadColumns { get; set; } = 100;
        /// <summary>单次对话内允许的最大工具调用轮次（建议 1-200）。超出后自动停止并提示用户继续发送消息让 AI 继续。</summary>
        public int MaxToolIterations { get; set; } = 50;
        public bool EnableWriteOperations { get; set; } = true;
        public bool EnableDestructiveOperations { get; set; } = true;
        /// <summary>权限模式（2026-10-02，dsh 沙箱三档 × Claude Code 模式层合并口径）：
        /// "read-only"=只读（写/危险工具直接拒绝）|"workspace-write"=默认（只读放行，写/危险弹审批）
        /// |"auto"=全自动（不弹审批）。null/空=旧配置走 EnableWrite/Destructive 双开关兼容路径
        /// （WinAgent 宿主语义不变；WinAgent 的 HarnessConfig.ApplyDefaults 会补齐为 workspace-write）。
        /// 求值顺序见 PermissionEvaluator。</summary>
        public string PermissionMode { get; set; }
        /// <summary>系统域写开口（OS 维护 P2，2026-10-06）：true 时 SystemDomain 工具（服务/计划任务/
        /// 注册表/还原点）不再强制弹卡、走既有权限链。仅由 headless --run --allow-system 在进程内置位，
        /// [JsonIgnore] 不入盘——防 config.json 手改或任何 Save 路径把它带回磁盘使 GUI auto 档静默放开
        /// 系统写（GUI 永远弹卡，无开关）。见 PermissionEvaluator 0.9 门。</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool AllowSystemWrites { get; set; }
        /// <summary>
        /// 三态权限规则表(allow/ask/deny)。向后兼容:旧 config.json 无此字段时
        /// 反序列化取默认空表,所有工具走三分默认决策,行为等价于旧布尔开关。
        /// 见 PermissionEvaluator 求值逻辑。
        /// </summary>
        public PermissionConfig Permissions { get; set; } = new PermissionConfig();

        /// <summary>
        /// 插件状态存储（Phase 1 蓝图 §5.1；存储模型 = Phase 2 §4.3 单一 state 字段）：
        /// 键 = 插件 Id，值 = state(enabled|disabled|auto-disabled|pending-confirm)/disabledReason/
        /// confirmedCredsHash（清单凭据声明变化 → 强制重新确认）。旧 config.json 无此键 → 空表
        ///（外装插件全部未启用）。**例外（2026-11-06 系统维护插件化）**：内置能力组（保留 id 如
        /// os-maintenance）也存于此表，但语义相反——无记录 = 启用（内置能力随版本分发即开，
        /// 用户显式关一次才落 disabled；见 BuiltinPluginCatalog，其 id 外装插件不得占用）。
        /// </summary>
        public Dictionary<string, Core.Plugins.PluginStateRecord> Plugins { get; set; }
            = new Dictionary<string, Core.Plugins.PluginStateRecord>();
        /// <summary>
        /// 插件侧联网搜索总开关（web_search/web_fetch 工具，任何模型商可用）。默认开启：
        /// 默认引擎 Bing 为免费免Key方案（非官方抓取结果页，页面改版可能失效，内置 1.5s 节流）。
        /// 开启时 web_search 进核心常驻工具集（免 tool_search 一跳）；关闭后工具调用返回开启指引。
        /// 隐私边界：搜索词会发送至所配置的外部搜索引擎——工具描述已明令模型不得携带工作簿敏感数据。
        /// </summary>
        public bool WebSearchEnabled { get; set; } = true;
        /// <summary>联网搜索后端：bing（免费免Key，默认）/ zhipu（智谱搜索API，需Key，¥0.01–0.03/次）/ tavily（需Key，1000次/月免费）。未知值按 bing 兜底。</summary>
        /// <summary>联网搜索后端：auto（免 Key 多引擎池 exa/parallel/tavily/firecrawl 顺序轮换+冷却+故障转移，
        /// 默认——循 WebFetchMode v3 前向默认裁定，缺键/未知归一 auto）/ bing（抓页，不稳定）/ zhipu（需Key）/
        /// tavily（有Key走Key/无Key自动keyless）/ exa/parallel/firecrawl（官方免Key）/ tinyfish（keyless 头，自用）。</summary>
        public string WebSearchProvider { get; set; } = "auto";
        /// <summary>联网搜索 API Key（仅 zhipu/tavily 需要；bing 免Key）。明文存于 config.json，与模型 ApiKey 同级安全域。</summary>
        public string WebSearchApiKey { get; set; } = "";
        /// <summary>智谱搜索引擎：search_std 标准（¥0.01/次，默认）/ search_pro 高级（¥0.03/次）。其余后端忽略此值。</summary>
        public string WebSearchEngine { get; set; } = "search_std";
        /// <summary>
        /// web_fetch 抓取模式（2026-10-07 Jina Reader 双层路径）：auto=智能抓取（默认，v3 产品定稿——
        /// 经 r.jina.ai 转 Markdown，失败自动回落直连）；direct=仅本机直连（隐私模式，URL 仅发往
        /// 目标主机）。老 config 无此键落默认 auto。未知值按 auto 兜底，消费端
        /// WebSearchClient.NormalizeFetchMode 归一。auto 模式隐私口径：目标 URL 会发送至境外第三方
        /// r.jina.ai（工具描述已明令不得抓取内嵌敏感数据的 URL；设置可切直连）。
        /// </summary>
        public string WebFetchMode { get; set; } = "auto";
        /// <summary>智能抓取 API Key（可选，仅 auto 模式用；免 Key 限 20 次/分/IP，填 Key 提限额。明文存于 config.json，与模型 ApiKey 同级安全域）。</summary>
        public string WebFetchApiKey { get; set; } = "";
        public string LogLanguage { get; set; } = "zh";
        public string UICulture { get; set; }
        public bool DebugMode { get; set; } = false;
        public bool ShowThinkingCards { get; set; } = true;
        public bool ShowToolCards { get; set; } = true;
        /// <summary>定稿后把本轮的工具/思考/中间文字整段折进"已工作 X"折叠块（ZCode 式），
        /// 只展开显示轮末最终回答；流式过程不受影响（实时进度照旧可见）。默认开启。</summary>
        public bool CollapseWorkProcess { get; set; } = true;
        /// <summary>thinking 卡片展开三态：collapsed=始终折叠（流式输出中也折叠，可手动点开，默认=明亮配置快照）；auto=输出时展开、思考结束自动折叠；always=始终展开（含历史加载）。</summary>
        public string ThinkingCardExpandMode { get; set; } = "collapsed";
        /// <summary>tool 卡片展开三态：collapsed=始终折叠（默认）；auto=执行时展开、完成后自动折叠（手动切换过则尊重用户）；expanded=始终展开（含历史加载）。</summary>
        public string ToolCardExpandMode { get; set; } = "collapsed";
        public bool ShowEmoji { get; set; } = true;
        /// <summary>禁止 AI 输出 emoji 表情符号（同时控制 system prompt 规则和 UI 渲染剥除）。</summary>
        public bool SuppressEmoji { get; set; } = false;
        /// <summary>隐私级别：full=完全公开（不过滤）/ encrypt=加密（非数字非日期文字→LABEL，PII星号，列名保留，行数不缩水）。旧值 anonymous/schema/standard 自动兼容映射到 encrypt。</summary>
        public string PrivacyLevel { get; set; } = "encrypt";
        /// <summary>
        /// 工具暴露模式（B3 分层暴露）：core+search=核心集（~28 个高频）+ tool_search 按需发现
        /// 延迟工具（渐进式披露，默认。常驻 schema 27.8K vs 全量 66K 字符，每请求输入省约一半；
        /// 代价：2026-08-20 双臂回放评测实测首工具直选率 26%→16%，表现为先探查后行动——
        /// 多一轮往返而非选错工具，token 盈亏平衡点极宽）；
        /// all=全量工具常驻（逃生舱/评测基线臂，显式配置可回退）。未知配置值安全回退为 all。
        /// 命中展开的工具在本 run 内只增不减（缓存纪律）。
        /// </summary>
        public string ToolExposureMode { get; set; } = "core+search";
        /// <summary>
        /// 思考链历史管理（断流治理批次 A）：auto=当前用户轮次（锚点）之后保留思考链、
        /// 之前的跨轮历史剥掉（默认。请求体积/上下文预算收益——GLM 类思考块巨大时
        /// KeepAll 每轮请求持续膨胀推高断流率；DeepSeek V3.2 官方要求新轮次删除旧思维链；
        /// 旧 deepseek-reasoner 输入带该字段即 400）；keepall=全保留（现状逃生舱，仅冻结
        /// 策略层，DeepSeekReasoningResolver 的字段形状修正不受影响）。未知值按 auto。
        /// </summary>
        public string ReasoningHistoryMode { get; set; } = "auto";
        /// <summary>
        /// SSE 读空闲看门狗阈值（秒）。网关「不发也不关」的假死流（异步读不受
        /// ReadWriteTimeout 约束）超此阈值即主动断开触发重试,最坏恢复时间从无限挂
        /// 压到本值。默认 90;大上下文+慢网关出字前(prefill)静默超时报错时调大。
        /// 0=禁用看门狗(退回旧行为,不建议)。
        /// </summary>
        public int StreamIdleTimeoutSeconds { get; set; } = 90;
        /// <summary>commit 点前(用户零感知)的重试预算。默认 6。</summary>
        public int StreamPreCommitMaxRetries { get; set; } = 6;
        /// <summary>commit 点后(整请求重生成,代价高)的重试预算,用尽即报错给用户。
        /// 默认 2;合计 6+2=8 与旧 MaxRetries=8 持平。</summary>
        public int StreamPostCommitMaxRetries { get; set; } = 2;
        // ── 聊天显示布局（新）──
        // 2026-10-06 定稿：本段默认值 = 明亮模式预设快照（SettingsViewModel.ApplyPresetOneDefinition
        // 同源同值）——首次运行（无 config.json）即得到与预设「明亮模式」一致的外观；
        // 此后调整明亮默认请两处同步（或在设置里点明亮预设覆盖）。
        /// <summary>是否显示每条消息的头部（头像 + 时间戳）。默认关（明亮快照）。</summary>
        public bool ShowMessageHeader { get; set; } = false;
        /// <summary>是否显示 assistant 消息底部的运行统计行（模型ID·耗时·token·速度·工具次数·思考轮数）。</summary>
        public bool ShowRunStats { get; set; } = true;
        /// <summary>用户消息靠右显示（气泡形态，默认=明亮快照）；false=靠左满宽。</summary>
        public bool UserMessageRight { get; set; } = true;
        /// <summary>AI 与工具消息靠右显示（气泡形态）；false=靠左满宽（默认）。</summary>
        public bool AiMessageRight { get; set; } = false;
        /// <summary>thinking/tool 头卡片占满面板宽度（默认=明亮快照）；false=按实际长度。</summary>
        public bool FullWidthToolHeaders { get; set; } = true;
        public string EmojiColor { get; set; } = "#3B82F6";
        public int CardGapPx { get; set; } = 4;
        public int HeaderContentGapPx { get; set; } = 2;
        /// <summary>thinking/tool 卡片与相邻正式文字之间的间距(px)。</summary>
        public int CardTextGapPx { get; set; } = 8;
        /// <summary>聊天输入面板(输入框卡片)的圆角弧度(px)。独立于外观预设。</summary>
        public int InputCardCornerRadius { get; set; } = 16;
        public int ChatStreamRefreshIntervalMs { get; set; } = 30;
        public int ChatStreamBatchIntervalMs { get; set; } = 30;
        /// <summary>正文行间距倍数（1.0=字体默认行高，仅 AI/用户正文段落生效）。
        /// 以 MaxHeight 策略落地：只放宽不收紧，也不用担心裁切高字形回退。
        /// 2026-10-04 用户定稿：默认 1.2（明亮/暗黑两预设同值）。</summary>
        public float ChatLineHeight { get; set; } = 1.2f;
        public float UiScale { get; set; } = 0.9f;
        // ── Appearance colors（2026-10-06 默认=明亮模式快照，与明亮预设 Hexes 同值）──
        public string UserBg    { get; set; } = "#FFFFFF";
        public string AiBg      { get; set; } = "#FFFFFF";
        public string ToolBg    { get; set; } = "#EBEBEB";
        public string ToolErr   { get; set; } = "#FCE8E8";
        public string ThinkBg   { get; set; } = "#EBEBEB";
        public string PanelBg   { get; set; } = "#F8F9FA";
        public string InputBg   { get; set; } = "#FFFFFF";
        public string BorderClr { get; set; } = "#E5E5E5";

        // ── 卡片样式：填充颜色 + 框线颜色 / 粗细(px) / 圆角(px)，分四组 ──
        // 填充色为空("")时回退到原有派生色（向后兼容）；默认值已按明亮快照给实色。
        // 用户消息气泡
        public string UserBubbleFillColor      { get; set; } = "#E8F0FE";
        public string UserBubbleBorderColor   { get; set; } = "#FFFFFF";
        public int    UserBubbleBorderWidth   { get; set; } = 0;
        public int    UserBubbleCornerRadius  { get; set; } = 2;
        // AI 消息气泡
        public string AiBubbleFillColor        { get; set; } = "#F8F9FA";
        public string AiBubbleBorderColor     { get; set; } = "#C8C8C8";
        public int    AiBubbleBorderWidth     { get; set; } = 0;
        public int    AiBubbleCornerRadius    { get; set; } = 18;
        public string AiMainTextFillColor      { get; set; } = "#F8F9FA";
        public string AiMainTextBorderColor    { get; set; } = "#F8F9FA";
        public int    AiMainTextBorderWidth    { get; set; } = 0;
        public int    AiMainTextCornerRadius   { get; set; } = 2;
        // thinking / tool 内容卡片（展开体）
        public string ToolCardFillColor        { get; set; } = "#F8F9FA";
        public string ToolCardFontFamily     { get; set; } = "";   // 空→ChatFonts.Body/Code
        public int    ToolCardFontSize       { get; set; } = 13;
        public string ToolCardBorderColor     { get; set; } = "#EEEEEE";
        public int    ToolCardBorderWidth     { get; set; } = 1;
        public int    ToolCardCornerRadius    { get; set; } = 4;
        // thinking / tool 标题行 chip
        public string ToolHeaderFillColor      { get; set; } = "#F8F9FA";
        public string ToolHeaderTextColor     { get; set; } = "#1D1D1F";   // 与正文同色（明亮快照）
        public bool   ToolHeaderTextBold     { get; set; } = false;
        /// <summary>标题行字重三态：light(变淡)/normal(常规)/bold(加粗)。空串=未设置，回退 ToolHeaderTextBold（2026-09-30 三态化）。默认 light（明亮快照）。</summary>
        public string ToolHeaderFontWeight  { get; set; } = "light";
        /// <summary>卡片内容字重三态（思考正文/参数/结果）：light/normal/bold，空=常规（2026-10-01）。默认 normal（明亮快照）。</summary>
        public string ToolContentFontWeight { get; set; } = "normal";
        public string ToolHeaderFontFamily   { get; set; } = "";   // 空→系统默认
        public int    ToolHeaderFontSize     { get; set; } = 13;
        public bool   ToolHeaderCollapseLeft { get; set; } = false; // 折叠按钮在标题文字左侧
        public bool   ToolHeaderShowEmoji    { get; set; } = false; // 标题前显示emoji
        public int    ToolCollapseButtonLineThreshold { get; set; } = 10; // 0=始终显示，>0=超过该行数才显示
        public string ToolHeaderBorderColor   { get; set; } = "#F8F9FA";
        public int    ToolHeaderBorderWidth   { get; set; } = 0;
        public int    ToolHeaderCornerRadius  { get; set; } = 11;
        // 表格样式：默认=明亮快照（表头浅蓝 #E8F3FF、黑 0.5px 细线）。
        public string TableHeaderFillColor    { get; set; } = "#E8F3FF";
        public string TableBorderColor        { get; set; } = "#000000";
        public double TableBorderWidth        { get; set; } = 0.5;

        bool IConfigProvider.EnableWriteOperations => EnableWriteOperations;
        bool IConfigProvider.EnableDestructiveOperations => EnableDestructiveOperations;
        PermissionConfig IConfigProvider.Permissions => Permissions;
        bool IConfigProvider.SuppressEmoji => SuppressEmoji;
        string IConfigProvider.PrivacyLevel => PrivacyLevel;
        string IConfigProvider.ToolExposureMode => ToolExposureMode;
        int IConfigProvider.MaxPreviewRows => MaxPreviewRows;
        int IConfigProvider.MaxReadRows => MaxReadRows;
        int IConfigProvider.MaxReadColumns => MaxReadColumns;
        string IConfigProvider.LogLanguage => LogLanguage;
        bool IConfigProvider.WebSearchEnabled => WebSearchEnabled;
        string IConfigProvider.WebSearchProvider => WebSearchProvider;
        int IConfigProvider.ToolExecutionTimeoutSeconds => ToolExecutionTimeoutSeconds;
        string IConfigProvider.WebSearchApiKey => WebSearchApiKey;
        string IConfigProvider.WebSearchEngine => WebSearchEngine;
        string IConfigProvider.WebFetchMode => WebFetchMode;
        string IConfigProvider.WebFetchApiKey => WebFetchApiKey;

        public ModelConfig GetActiveModel()
        {
            if (ActiveModelId != null && Models.TryGetValue(ActiveModelId, out var model))
                return model;
            foreach (var m in Models.Values)
                if (m.Enabled) return m;
            return null;
        }
    }
}

// 插件契约完整定义（Phase 1 蓝图 §4，文档定稿版原样落库）。
// 全部类型放 WinAgent.Plugins.Abstractions；依赖仅 netstandard2.0 +
// Microsoft.Extensions.AI.Abstractions。禁止引用宿主任何类型。
// 注意：本文件以文档为唯一事实源，修订须同步 docs/plans/2026-10-07-harness-plugin-system-phase1.md §4。

using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace WinAgent.Plugins.Abstractions
{
    public static class PluginContract
    {
        /// <summary>契约版本（const 必须落在类型内，评审 R1-1B）。破坏性演进 = 主版本 +1 并新建 IHarnessPlugin2 继承。</summary>
        public const string Version = "1.0";

        /// <summary>契约主版本（与 PluginManifest.ContractMajor 对应；宿主拒绝不匹配的插件）。</summary>
        public const int Major = 1;
    }

    /// <summary>
    /// Harness 伪装插件入口。一个插件 = 一个无参构造实现类。
    /// 所有方法都会被宿主的故障隔离层包裹（蓝图 §5.5），实现方仍应自行防御，
    /// 10 分钟滑动窗内 3 次故障将被宿主自动禁用（Phase 2 §2.2）。
    /// 线程契约：实例为单例；Matches/CreateClient/GetModelCatalog 可能被多线程并发调用。
    /// </summary>
    public interface IHarnessPlugin
    {
        /// <summary>插件 Id（稳定标识，与安装文件夹名/plugin.json 一致），如 "commandcode"。</summary>
        string Id { get; }

        /// <summary>运行时清单（必须与 plugin.json 一致，宿主加载后校验）。</summary>
        PluginManifest Manifest { get; }

        /// <summary>
        /// 实例化后调用一次（且仅一次），先于任何其他方法。
        /// host 提供受控服务（凭据网关/日志/数据目录）。实现方应保存引用。
        /// </summary>
        void Initialize(IPluginHost host);

        /// <summary>
        /// 供应商检测：宿主对每次 CreateClient/模型拉取先遍历插件链询问。
        /// 返回 true 即由本插件接管该供应商。要求轻量、无 IO、无网络。
        /// </summary>
        bool Matches(HarnessProviderContext context);

        /// <summary>创建聊天客户端。返回的实例生命周期由 AgentLoop 管理（会话级）。</summary>
        IChatClient CreateClient(HarnessProviderContext context);

        /// <summary>
        /// 模型目录（供应商的"获取模型列表"按钮）。带 context 供多供应商插件区分。
        /// 快照型从 data/models.json 读；在线型内部必须超时+兜底快照，**任何情况下不得抛异常**
        /// （抛异常=实现缺陷计入故障，评审 R1-4 定为契约纪律）；
        /// 返回 null = 不提供目录（宿主报"该插件不提供模型目录"，不回落通用 GET /models）。
        /// </summary>
        IReadOnlyList<PluginModelInfo> GetModelCatalog(HarnessProviderContext context);
    }

    /// <summary>宿主提供给插件的服务。实现方永远不要自己摸文件系统/环境——一切经 host。</summary>
    public interface IPluginHost
    {
        /// <summary>插件数据目录（安装包内 data/ 的绝对路径），宿主保证存在。</summary>
        string DataDirectory { get; }

        /// <summary>
        /// 凭据网关：读取 manifest.CredentialFiles 声明过的凭据文件，返回原文。
        /// 未声明的路径一律拒绝（SecurityException）——插件拿不到声明之外的任何文件。
        /// </summary>
        string ReadCredentialFile(string declaredRelativePath);

        /// <summary>结构化日志（进宿主 app.log，带 [plugin:Id] 前缀）。</summary>
        void Log(PluginLogLevel level, string message);

        /// <summary>宿主版本（语义化），插件可据此降级特性。</summary>
        Version HostVersion { get; }
    }

    /// <summary>安装/运行清单。plugin.json 是它的序列化形（snake_case 字段一一对应）。</summary>
    public sealed class PluginManifest
    {
        /// <summary>插件 Id（=文件夹名）。必填。</summary>
        public string Id { get; set; }
        /// <summary>展示名，如 "Command Code 网关伪装"。必填。</summary>
        public string Name { get; set; }
        /// <summary>插件自身版本（语义化，如 "1.74.3"——建议跟目标 CLI 版本走）。</summary>
        public string Version { get; set; }
        /// <summary>契约主版本（int，如 1）。宿主拒绝不匹配的插件。</summary>
        public int ContractMajor { get; set; }
        // MinHostVersion 已删除（二轮评审定稿）：双宿主版本序列独立导致该字段无法同时满足两宿主；
        // 门槛由 ContractMajor + MEAI 主版本两个客观项承担
        /// <summary>作者。</summary>
        public string Author { get; set; }
        /// <summary>描述。</summary>
        public string Description { get; set; }
        /// <summary>主页。</summary>
        public string Homepage { get; set; }
        /// <summary>
        /// 权限声明：要读的凭据文件相对路径（**仅 ~/ 开头**，二轮 R2-5 统一口径；绝对路径/.. /UNC 拒载）。
        /// 安装确认界面逐条展示；ReadCredentialFile 只放行这里列过的路径。
        /// </summary>
        public List<string> CredentialFiles { get; set; } = new List<string>();
        /// <summary>启用的 provider 检测提示（纯展示用，帮助用户理解装了什么）。</summary>
        public List<string> ProviderHints { get; set; } = new List<string>();
    }

    /// <summary>宿主 → 插件的供应商上下文（与宿主 ModelConfig 解耦，宿主负责映射）。</summary>
    public sealed class HarnessProviderContext
    {
        /// <summary>用户填的供应商名（如 "CommandCode"/"cmdc"）。</summary>
        public string Provider { get; set; }
        /// <summary>用户填的 BaseUrl（可空）。</summary>
        public string BaseUrl { get; set; }
        /// <summary>用户显式填的 ApiKey（可空——空则插件自行凭据发现）。</summary>
        public string ApiKey { get; set; }
        /// <summary>当前模型 Id（可空）。</summary>
        public string ModelId { get; set; }
        /// <summary>杂项键值（前向兼容）。宿主约定键：sessionWorkDir（会话工作目录，cmdc 信封 workingDir 与 x-project-slug 派生源，评审 R1-1C 补）；apiUrl/apiBase（测试与私有网关注入缝，Phase 3 用）；skipWarmup；retryBackoffMs（夹具退避覆盖缝，Phase 3 §3.3）。</summary>
        public IReadOnlyDictionary<string, string> Properties { get; set; }
    }

    /// <summary>插件提供的模型目录条目（宿主映射为 UI 的 FetchedModel）。</summary>
    public sealed class PluginModelInfo
    {
        /// <summary>线格式模型 Id（注意 canonical casing，服务器通常大小写敏感）。</summary>
        public string Id { get; set; }
        /// <summary>家族/归属（UI 分组用）。</summary>
        public string OwnedBy { get; set; }
        /// <summary>上下文窗口（可空，信息条显示用）。</summary>
        public int? ContextWindow { get; set; }
    }

    /// <summary>插件日志级别（经 IPluginHost.Log 进宿主 app.log）。</summary>
    public enum PluginLogLevel { Debug, Info, Warn, Error }

    // ── 文档能力扩展（2026-10-15，契约 v1.1 可选扩展面）──────────────────────
    // 并列可选接口：插件在 IHarnessPlugin 之外**可选实现**，不实现则此面完全零参与，
    // 现有插件零影响（不动 ContractMajor——非破坏演进）。宿主在 Initialize 成功后反射探测。
    // 面向"文档插件"（Excel/VBA 等）：注册工具 + 挂载面板 + 退出清理三类能力。
    // 纪律同基契约：仅 netstandard2.0 类型；禁止引用宿主/WinForms/WPF 类型——
    // 面板经原生 HWND（IntPtr）传递，插件自行 SetParent 外部文档窗口。

    /// <summary>文档能力插件（可选扩展）。实现方仍须同时实现 IHarnessPlugin（宿主入口）。</summary>
    public interface IDocumentPlugin
    {
        /// <summary>
        /// 文档标题变更通知（宿主据此更新文档面板标题栏——AI 打开哪个工作簿就显示哪个名）。
        /// 可从任意线程触发；可永不触发（标题保持宿主默认"文档"）。
        /// </summary>
        event EventHandler<string> DocumentTitleChanged;

        /// <summary>
        /// 文档工具清单（宿主桥接进工具派发表，走动态工具通道——含权限语义）。
        /// 在 Initialize 之后调用一次。工具 Invoke 在宿主 UI/STA 线程执行（COM 亲缘），
        /// 实现方须自行防御：返回 error 文本而非抛异常（抛异常计入插件故障隔离）。
        /// </summary>
        IReadOnlyList<DocumentToolDescriptor> GetTools();

        /// <summary>
        /// 面板挂载：宿主把"文档页签"容器的原生 HWND 递给插件（SetParent 目标）。
        /// 在宿主 UI 就绪后调用一次；返回 false = 本插件不要面板（纯工具型）。
        /// </summary>
        bool AttachPanel(IntPtr panelHwnd);

        /// <summary>面板卸载（宿主退出前或页签容器拆除时）：还原所嵌窗口。幂等。</summary>
        void DetachPanel();

        /// <summary>宿主退出清理（最后调用）：杀外部进程、摘全局钩子、收子进程。幂等。</summary>
        void Shutdown();
    }

    /// <summary>文档插件提供的工具描述符（宿主据此构造权限语义并注册派发）。</summary>
    public sealed class DocumentToolDescriptor
    {
        /// <summary>工具名（建议领域前缀，如 excel_*；须全宿主唯一）。</summary>
        public string Name { get; set; }
        /// <summary>工具描述（进 LLM schema）。</summary>
        public string Description { get; set; }
        /// <summary>写操作（EnableWriteOperations 闸门管辖）。</summary>
        public bool NeedsWrite { get; set; }
        /// <summary>破坏性操作（EnableDestructiveOperations 闸门管辖）。</summary>
        public bool Destructive { get; set; }
        /// <summary>
        /// 参数 schema 的 JSON 数组字符串（[{"name","type","description","required","default"}…]，
        /// 进 LLM 工具定义——v1.2 补：无 schema 载体则模型只见名不见参）。可空=无参工具。
        /// </summary>
        public string ParametersSchemaJson { get; set; }
        /// <summary>工具执行超时秒数（0=全局默认 30s；v1.2 补：VBA/JS 冷启动长操作须声明分钟级，防全局预算掐断）。</summary>
        public int TimeoutSeconds { get; set; }
        /// <summary>运行时超时参数名（如 "timeoutSeconds"）：模型显式传大值时抬高外层预算（v1.2 补，与 TimeoutParamName 语义同宿主静态工具）。</summary>
        public string TimeoutParamName { get; set; }
        /// <summary>工具在 agent worker 线程执行（v1.3 补：DB/网络型长 I/O 工具须 true，STA 派发会冻宿主 UI；
        /// 文档 COM 工具保持默认 false）。与宿主静态工具 RunsOffSta 同语义。</summary>
        public bool RunsOffSta { get; set; }
        /// <summary>强审批域（v1.3 补：对工作区外的活资产执行写，如 sql_execute 写数据库）——任何档位含
        /// auto 恒弹卡、记忆永不沉淀、headless 拒；与宿主 SystemDomain 同位机制但无受控开口。</summary>
        public bool StrongAsk { get; set; }
        /// <summary>StrongAsk 的卡上文案类别（v1.3 补）。</summary>
        public string StrongAskCategory { get; set; }
        /// <summary>子代理闭集排除（v1.3 补：改用户可见面/共享静态状态的工具，同宿主 todo_write 哲学）。</summary>
        public bool ExcludeFromSubAgents { get; set; }
        /// <summary>权限卡自定义预览构造器（v1.3 补：argsJson→人类可读预览，如 SQL 全文+动词统计）。
        /// 防欺骗防线：宿主恒在自定义区下方再渲染原始 args（双栏），插件预览不可替代原始参数。</summary>
        public Func<string, string> PermissionPreviewBuilder { get; set; }
        /// <summary>权限卡标签增强（v1.3 补：返回连接目标等上下文后缀，如 "server/db(user)"）。</summary>
        public Func<string> PermissionLabelEnricher { get; set; }
        /// <summary>工具中文显示标题（v1.3 补：进宿主 ToolDisplayResolver 动态词典，空=退化拼接）。</summary>
        public string DisplayTitleZh { get; set; }
        /// <summary>工具英文显示标题（v1.3 补）。</summary>
        public string DisplayTitleEn { get; set; }
        /// <summary>
        /// 工具执行体。入参 = 原始 JSON 字符串（实现方自行解析）；progress 可空；
        /// 返回字符串直回 LLM。STA 线程执行。
        /// </summary>
        public Func<string, System.Threading.CancellationToken, Action<string>, string> Invoke { get; set; }
    }

    /// <summary>
    /// 会话引用请求载荷（契约 v1.6，2026-11-04）：插件把「用户正看着的内容」（编辑器选中代码/
    /// 执行计划节点/整语句计划）一步送进宿主会话输入框。小内容直插文本、大内容=File 附件芯片。
    /// **插件侧 JIT 纪律**（同 ILlmCompletionHost 注释先例）：本类型只允许出现在插件侧隔离方法
    /// 体内（UI 入口方法签名必须纯 BCL）——老宿主契约 dll 无本类型时，签名引用它的方法在 JIT
    /// 阶段抛 TypeLoadException，UI 事件 lambda 捕不到自身 JIT 失败。
    /// </summary>
    public sealed class SessionQuotePayload
    {
        /// <summary>展示标题（附件芯片 Display / 文本插入的提示行），如「查询 3 · 选中代码」。</summary>
        public string Title { get; set; }
        /// <summary>IsFile=false：直接插入输入框的正文（markdown 围栏由宿主包）。</summary>
        public string Text { get; set; }
        /// <summary>IsFile=true：插件已落盘文件的绝对路径（宿主挂 File 附件）。</summary>
        public string FilePath { get; set; }
        /// <summary>true=附件模式（FilePath 必填）；false=文本插入模式（Text 必填）。</summary>
        public bool IsFile { get; set; }
    }

    /// <summary>跨侧静态事件总线（契约 v1.2 补，2026-10-16）：宿主与文档插件在同一进程内
    /// 经契约 dll 共享的静态事件通信（插件不可引用宿主类型）。两侧同引用契约=同一静态字段。</summary>
    public static class PluginContractEvents
    {
        /// <summary>宿主 → 文档插件：文件打开请求（composer「打开文档…」入口）。宿主 UI 线程触发。</summary>
        public static event Action<string> FileOpenRequested;

        private static event Action<SessionQuotePayload> _sessionQuote;
        /// <summary>文档插件 → 宿主：会话引用请求（v1.6，右键「引用到会话」）。
        /// 订阅方自行 marshal 到宿主 UI 线程；触发侧线程不约定。</summary>
        public static event Action<SessionQuotePayload> SessionQuoteRequested
        {
            add { _sessionQuote += value; }
            remove { _sessionQuote -= value; }
        }

        /// <summary>触发会话引用请求（插件侧调用；无订阅者返回 false=宿主不支持，插件降级提示）。
        /// 订阅者异常逐个吞掉不回传插件触发链（RaiseHostMoved 同款防御——宿主处理器若抛
        /// （如关窗后 BeginInvoke）不应打断插件 UI 点击）。</summary>
        public static bool RaiseSessionQuoteRequested(SessionQuotePayload p)
        {
            var h = _sessionQuote;
            if (h == null) return false;
            foreach (Action<SessionQuotePayload> a in h.GetInvocationList())
            { try { a(p); } catch { } }
            return true;
        }

        /// <summary>外挂伴随窗状态（插件写/宿主读，2026-10-16 联合最大化用）：
        /// 宿主最大化时若有外挂窗，改为摆到左半屏（屏幕宽-伴随窗宽），两窗拼满而非全屏叠层。</summary>
        public static bool SidecarDocked;
        /// <summary>伴随窗当前宽（像素；插件 Dock 时更新）。</summary>
        public static int SidecarWidth;
        /// <summary>宿主伪最大化(联合最大化摆位,WindowState=Normal)——插件据此把伴随窗
        /// 宽度铺满屏幕剩余(而非记忆宽,否则右缘留空)。</summary>
        public static bool PseudoMaximized;

        private static event Action _hostMoved;
        /// <summary>宿主移动/缩放事件(宿主 SizeChanged/LocationChanged 每帧触发;伴随窗同帧
        /// 跟随,消除 200ms 轮询阶梯跳=拖动晃眼,2026-10-16)。</summary>
        public static event Action HostMoved
        {
            add { _hostMoved += value; }
            remove { _hostMoved -= value; }
        }
        /// <summary>宿主侧触发(每 resize 帧)。</summary>
        public static void RaiseHostMoved()
        {
            var h = _hostMoved;
            if (h != null) { try { h(); } catch { } }
        }

        /// <summary>触发文件打开请求（宿主侧调用；无订阅者返回 false）。</summary>
        public static bool RaiseFileOpenRequested(string path)
        {
            var h = FileOpenRequested;
            if (h == null) return false;
            h(path);
            return true;
        }
    }

    /// <summary>
    /// 系统提示词段提供者（契约 v1.2 并列可选接口，2026-10-15 三路审核定稿）：
    /// 文档/领域插件可选实现，为宿主系统提示词追加领域使用纪律段（如 excel_* 工具的
    /// 选区/表名/最小读取规则）。与 IDocumentPlugin 同款演进先例：宿主在 Initialize 成功后
    /// 反射探测（实现 IHarnessPlugin 的实例同时实现本接口即生效），不实现零参与。
    /// 返回段须自含且不 override 宿主既有规则（宿主拼接时附来源声明行）。
    /// </summary>
    public interface IPromptSectionProvider
    {
        /// <summary>领域纪律段（纯文本，空/白=无段）。允许引用环境状态但不得要求宿主转发工具结果。</summary>
        string GetSystemPromptSection();
    }

    /// <summary>
    /// 右栏页签插件（契约 v1.3 可选接口，2026-10-23 容器化裁定——终端/SQL 皆插件方向的第一步；
    /// 修订 2026-10-16"右栏常驻不依赖文档插件"裁定为"右栏功能可插件化"：允许的是**进程内 WPF/WinForms
    /// 内容**，外部进程窗口 docking 仍然禁止）。实现方仍须同时实现 IHarnessPlugin（宿主入口）。
    /// UI 跨界面经 object 工厂（契约层零 WPF 类型）：返回 WPF UIElement 直挂右栏页签；返回
    /// WinForms Control 由宿主包 WindowsFormsHost。工厂**必须 UI 线程调用**（宿主保证）；
    /// 插件自持单例状态（跨开关页签保留），返回内容实现 IDisposable 时宿主在 OnPaneClosed 后调用。
    /// </summary>
    public interface ISidePanePlugin
    {
        /// <summary>页签名（「终端」「SQL」）。</summary>
        string PaneTitle { get; }

        /// <summary>页签内容工厂（幂等约束由实现方自定：建议返回同一活动实例或重建+状态还原）。</summary>
        object CreatePaneContent();

        /// <summary>页签关闭善后（断连/停定时器；幂等；宿主 UI 线程）。</summary>
        void OnPaneClosed();

        /// <summary>主题通知：明暗 + 主题原语（插件不可引宿主 SettingsTheme，自建令牌表映射）。</summary>
        void OnThemeChanged(bool dark, string accentHex, string panelBgHex, string textPrimaryHex);

        /// <summary>页签名变更（可选，可永不触发）。</summary>
        event EventHandler<string> PaneTitleChanged;
    }

    /// <summary>
    /// 多实例右栏页签插件（契约 v1.7，2026-11-06 用户需求「要可以打开多个同类型的插件」）：
    /// 实现 ISidePanePlugin 的插件可选实现本接口；宿主探测到后，**每次**从 ＋ 菜单/空态启动器
    /// 打开都调用 CreatePaneInstance() 得到一个独立实例——实例自身实现 ISidePanePlugin 的
    /// 同一组语义（内容工厂/关闭善后/主题），各实例内容与生命周期互不影响。未实现=既有
    /// 单实例行为（重复打开=激活已有页签）。宿主仍对注册项调用主题广播，实现方须把主题
    /// 转发给自己创建的全部存活实例。必须 UI 线程调用。
    /// </summary>
    public interface ISidePanePluginFactory
    {
        /// <summary>新建一个独立页签实例（独立内容 + 独立 OnPaneClosed 善后）。</summary>
        ISidePanePlugin CreatePaneInstance();
    }

    // ── LLM 单趟补全通道（契约 v1.4 可选能力接口，2026-10-23 SQL 编辑器 AI 建议）───────────
    // 宿主可选实现；插件在 IHarnessPlugin.Initialize 后用 **"host is ILlmCompletionHost"** 探测。
    // **JIT 隔离纪律（审核 R2-P1，首个"插件探测宿主"方向的契约类型）**：探测代码必须隔离在
    // 独立方法并 try/catch(TypeLoadException)——老宿主的 Abstractions 无本类型，直接写在
    // Initialize 内会在 JIT 时抛 TypeLoadException 导致整个插件 load-failed（非降级）。
    // **Initialize 内只允许保存引用、禁止调用任何成员**（宿主加载持锁期调用可死锁→拒载）。
    // 签名只允许 BCL 类型（string/int/Task）——不得引入 MEAI 等版本耦合类型。

    /// <summary>单趟补全请求（纯 BCL 形）。</summary>
    public sealed class LlmCompletionRequest
    {
        /// <summary>插件组装好的完整提示词（宿主不做二次加工）。</summary>
        public string Prompt { get; set; }
        /// <summary>输出 token 上限（幽灵文本场景建议 ~128）。</summary>
        public int MaxOutputTokens { get; set; }
        /// <summary>审计用途标签（如 "sql-editor-inline"；进宿主 app.log，不落提示词/回复内容）。</summary>
        public string PurposeTag { get; set; }
        /// <summary>宿主侧兜底超时（毫秒）。**取消以调用方 CancellationToken 为准**——ct 取消即断流返回 null，
        /// 本值仅在 ct 无限时钳制（审核 R2#16 双超时对齐）。</summary>
        public int TimeoutMs { get; set; }
        /// <summary>指定模型-配置键（v1.5）：宿主模型清单项的 Id；空=会话当前活动配置。
        /// 找不到/未启用时回落活动配置。</summary>
        public string ModelKey { get; set; }
        /// <summary>指定具体型号 id（v1.5，多型号配置用）：非空且属于该配置的 ModelIds 时覆写
        /// 请求的 ModelId；空=配置默认型号。</summary>
        public string ModelVariantId { get; set; }
        /// <summary>禁思考（v1.5）：true=宿主按端点家族路由禁思考参数（GLM thinking.disabled /
        /// Qwen enable_thinking=false / reasoning_effort=none——ThinkingParamRouter 同款）。
        /// 行内续写场景默认应禁：思考期吃光超时预算（2026-10-26 用户实录 4s 全超时实证）。
        /// 注意：纯思考模型（清单 ThinkingLocked=true）禁不掉——续写大概率无效。</summary>
        public bool DisableThinking { get; set; }
    }

    /// <summary>宿主可用模型清单项（v1.5，插件侧模型选择；纯 BCL）。口径对齐输入栏模型选择
    /// 弹窗：Enabled 过滤（不要求钥匙）、多型号配置逐 id 展开、按供应商分组。</summary>
    public sealed class LlmModelInfo
    {
        /// <summary>模型配置键（LlmCompletionRequest.ModelKey 传这个）。</summary>
        public string Id { get; set; }
        /// <summary>展示名。</summary>
        public string Name { get; set; }
        /// <summary>具体型号 id（LlmCompletionRequest.ModelVariantId 传这个；多型号配置逐个展开）。</summary>
        public string ModelId { get; set; }
        /// <summary>供应商分组 key（排序/分组用）。</summary>
        public string GroupKey { get; set; }
        /// <summary>供应商分组显示名。</summary>
        public string GroupName { get; set; }
        /// <summary>无法禁思考的纯思考模型（GLM-5.3 系/DeepSeek-R1 等——续写场景大概率无效，
        /// 插件侧应警示）。宽松家族匹配，误报优于漏报。</summary>
        public bool ThinkingLocked { get; set; }
        /// <summary>是否为会话当前活动模型（"跟随会话"解析用——清单序是分组排序，
        /// 不保证活动模型在首位）。</summary>
        public bool IsActive { get; set; }
    }

    /// <summary>单趟补全结果。</summary>
    public sealed class LlmCompletionResult
    {
        /// <summary>续写文本（可为空串）。失败/不可用一律返回 null——插件静默降级。</summary>
        public string Text { get; set; }
        /// <summary>实际使用的模型 Id（审计展示用）。</summary>
        public string ModelId { get; set; }
    }

    /// <summary>
    /// 宿主 LLM 单趟补全通道（契约 v1.4；v1.5 增 ListModels/ModelId/DisableThinking）：
    /// 无工具/无会话历史/不入对话记录的轻推理面。
    /// 实现方约束：IsCompletionAvailable/ListModels 必须纯内存判定（绝不触客户端工厂/插件加载器——
    /// 初始化期死锁雷）；CompleteAsync 任意异常吞掉返回 null；每次调用记审计行（内容不落日志）。
    /// </summary>
    public interface ILlmCompletionHost
    {
        /// <summary>当前是否配置了可用模型（未配置→插件隐藏 AI 建议入口）。</summary>
        bool IsCompletionAvailable { get; }

        /// <summary>单趟补全。失败返回 null；成功返回 Text（可为空串）。</summary>
        System.Threading.Tasks.Task<LlmCompletionResult> CompleteAsync(LlmCompletionRequest request, System.Threading.CancellationToken ct);

        /// <summary>可用模型清单（v1.5：启用且有钥匙；纯内存）。老宿主无此成员——
        /// 调用方须 try/catch（MissingMethod）降级为"跟随会话"。</summary>
        System.Collections.Generic.List<LlmModelInfo> ListModels();
    }
}

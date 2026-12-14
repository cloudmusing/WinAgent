using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Agent;
using WinAgent.Core.Configuration;
using WinAgent.Core.Llm;
using WinAgent.Core.Models;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;
using WinAgent.Configuration;
using WinAgent.Services;
using WinAgent.UI;
using WinAgent.UI.Sidebar;
using WinAgent.UI.Wpf;
using Path = System.Windows.Shapes.Path;

namespace WinAgent
{
    /// <summary>
    /// ZCode 式主窗（项目化）：左侧「按项目(目录)组织的会话栏」+ 主区聊天（ChatHostControl）
    /// + 底部输入面板（旧插件工程 最新版 ChatInputPanel 移植，剥除新建/历史/隐私按钮，MaxWidth 居中）。
    /// 会话切换原地完成；激活项目决定新会话归属、工具 WorkingRoot、会话分组键。
    /// 主题按 WinAgent 机制：isDark = PanelBg 亮度；输入面板自带 ApplyAppearance。
    /// </summary>
    public class MainWindow : Window
    {
        private readonly HarnessConfig _cfg;
        private ChatHostControl _host;   // 当前显示的宿主（多会话并发 C 阶段起可切换；初始=草稿宿主）
        private readonly ChatInputPanel _inputPanel;
        /// <summary>侧栏渲染模型（dsh 复刻：行控件按它构建；--sidebartest 也读它做断言）。</summary>
        private readonly List<RowVm> _rows = new List<RowVm>();
        private readonly Border _sidebar;
        private readonly Grid _root;
        private readonly Grid _permissionLayer = new Grid { Visibility = Visibility.Collapsed };
        /// <summary>权限卡宿主：挂 _root 第 2 列（主区）、ZIndex 高于遮罩。权限层自身无列定义
        /// （遮罩靠 ColumnSpan 跨"独列"），卡若放进层里 Center 会以整窗为基准——偏左半个
        /// 侧栏宽、与输入框错位（2026-10-04 permtest 取证 dx≈180px），故直接挂 _root 对齐列。</summary>
        private Grid _permissionCardHost;
        private readonly DockPanel _rightDock;
        private TraceView _traceView;   // 当前显示的轨迹面板（多会话并发起可切换；初始=草稿）
        private readonly Button _tabChat;
        private readonly Button _tabTrace;
        private Border _tabBorder;   // 页签行壳：主题切换后重刷底部分隔线刷子
        private Border _diffPaneHost;   // 右栏 diff 面板壳：左缘 1px 竖分隔线（主题切换刷子；收起时清边防 0 宽列漏 1px 线）
        private GridSplitter _diffSplitter;   // 会话|diff 面板拖动分隔（透明 6px 拖动区，视觉线=面板壳左边框；收起时隐藏）
        private double? _diffPaneUserWidth;   // 用户拖动定稿的面板宽（null=未拖过，开栏/缩放用公式宽；拖过则只在越界时钳制）
        private const double DiffSplitterWidth = 6;   // 拖动区列宽（dsh 侧栏同款 5-6px 口径）
        // ── 右侧文档面板（2026-10-15 文档插件扩展面，二稿：用户定稿"会话右侧并排"，非页签切换）──
        // 左边聊天右边文档并排——边对话边操作文档。与 diff 面板同款列机制挂 _mainSplit
        // 最右列（会话|diff|文档三层可并存），可拖宽。
        private bool _onChatTab = true;
        private bool _docPaneOpen;                 // 面板开合（用户意图态，跨页签常驻——文档是全局工作区）
        private double? _docPaneUserWidth;         // 拖动定稿宽（null=公式宽）
        private const double DocSplitterWidth = 6; // 拖动区列宽（diff 同款口径）
        private Border _docPaneHost;               // 面板壳（左缘 1px 竖分隔线，主题随刷）
        private GridSplitter _docSplitter;         // 会话|文档 拖动分隔（透明 6px，视觉线=面板壳左边框）
        // ── 布局四期（2026-10-15 用户裁定：Claude Artifacts 式重划，成熟软件共识）──
        // 页签行回归纯切换（[会话|轨迹]）；侧栏 ☰ 在节头最左；右栏页签（SQL/终端）与「＋」
        // 启动器挂主标题行右段（2026-10-30 用户裁定并入标题行，右栏卡片不再自带页签行）；
        // 左栏收起后由 composer 左栏键重开（2026-11-05 用户裁定：中栏左缘把手删除），
        // 文档面板收起仍保留右缘细把手。
        // "收起会话区"删除（中央主体不收，成熟软件无此操作）；专注场景 = 文档面板最大化
        // （侧栏收 + 会话压 420 下限 + 文档铺满剩余）。
        private GridSplitter _sidebarSplitter;     // 侧栏拖动分隔（存字段：收起时同步归零其列）
        private Grid _resizeEdgeLayer;              // 自绘 resize 边缘层（12px 透明热区，ZIndex 60 压全窗）
        private Border _windowFrame;                 // 整窗 1px 描边（SettingsTheme.Divider；最大化隐藏；不参与命中）
        private Border _resizeEdgeLeftMid;          // 左缘中段 resize 热区（文档卡贴左缘时须让位——见 SyncResizeEdgeForFlushContent）
        private Border _resizeEdgeRightMid;         // 右缘中段 resize 热区（文档卡贴右缘时须让位——滚动条药丸不被吃掉，同上）
        private bool _sidebarOpen = true;          // 侧栏开合
        private double _sidebarUserWidth = 280;    // 侧栏宽（默认/拖动定稿，恢复用）
        // ── 栏位布局记忆（2026-11-04 用户需求：各分栏模式各记一套栏宽比例，跨启动保留）──
        private readonly bool _persistLayout;      // 仅真实 GUI 启动（RunGui）为 true——探针/自检窗不读写用户配置
        private readonly Dictionary<string, HarnessConfig.LayoutWidthMemory> _layoutWidths =
            new Dictionary<string, HarnessConfig.LayoutWidthMemory>(StringComparer.Ordinal);
        private int _layoutMutationDepth;          // 开合事务嵌套深度（SetDocPaneOpen→侧栏连带收起等只记一次账）
        private string _layoutKeyAtBegin;          // 事务开始时的组合键（组合没变=只变了宽，无需回放）
        private bool _restoringLayout;             // 启动恢复中：不回写（否则默认布局的宽会覆盖存档）
        private double? _liveSidebarRatio;         // 当前侧栏宽/窗宽（拖动定稿/记忆回放时更新）
        private double? _liveDocRatio;             // 当前文档栏宽/主区槽宽（null=没拖过 → 公式宽随窗重算）
        private Border _docHandle;                 // 文档面板收起后的右缘细把手（点击展开）
        // ── 栏位布局五键平铺（2026-11-05 用户裁定：下拉列表改全部显示在标题栏上）──
        // 常驻窗口按钮组最前（最小化左方）五枚图标键，各代表一种栏位组合（用户枚举顺序：
        // 左+中 / 中+右 / 仅中 / 仅右 / 左中右）；图标=窗形外框+左/中/右三块，实心=显示、
        // 13% 淡实心=隐藏（建键一次成型），点击即 ApplyLayoutMode 切换；当前组合键=浅强调底
        // +强调色图标（选中页签同语言），随三栏开合实时刷（RefreshLayoutMenuButton）。
        private LayoutModeButton[] _layoutModeButtons;

        /// <summary>单枚布局键的组成：按钮 + 它代表的组合 + 图标块引用（选中态刷/主题刷重上色用）。</summary>
        private sealed class LayoutModeButton
        {
            public Button Btn;
            public bool Left, Center, Right;
            public string Label;
            public System.Windows.Shapes.Rectangle Frame, LeftBlock, CenterBlock, RightBlock;
            public bool Selected => Btn?.Tag is bool b && b;
        }
        private bool _chatPaneOpen = true;         // 中央区开合（收起=文档/diff 铺满主区，点任意页签恢复）
        private DockPanel _mainTabRow;             // 页签行整体（存字段：文档开关关态归位 dock Right）
        private Grid _mainAreaGrid;                // 主区网格（存字段：十一期二稿右栏列宽操作提升到本层）
        private Grid _mainAreaHost;                // 主区宿主（行0=标题行全宽、行1=三列内容——标题行统一管理 2026-10-25）
        private System.Windows.Threading.DispatcherTimer _resizeFreezeTimer;   // 拖窗内容冻结防闪
        private bool _widthBindFrozen;
        private TextBlock _docTitle;               // 文档页签名（AI 打开的文档名，插件可后续设置）
        // ── 右侧栏多页签（十期，完全模拟 ZCode AnimatedSidePanePanel）──
        // 顶部标题行右段 = 右栏页签行（页签[图标+名+✕] + 「+」启动器）；列4 内容区 =
        // 多页签互斥切换容器（架构 List 支撑任意多页签，MVP 先放"文档"一个）；
        // 全部页签关闭 → 右栏收起（2026-10-20 用户裁定）；▦/Ctrl+D 重开回空态启动器（ZCode addTabLauncher 同款）。
        private sealed class SideTabEntry
        {
            public string Id;                      // 页签实例唯一 id（单实例="term"/"plugin:sql"；多实例=带 #序号）
            public string EntryId;                 // 注册表项 id（多实例共用，标题编号/查注册表用）
            public string Title;                   // 页签显示名（多实例第二张起带序号：SQL/SQL 2）
            public Border Header;                  // 页签触发器（Border 自绘——Button 会捕获鼠标，内部 ✕ 收不到 Up）
            public UIElement Content;              // 页签内容（挂内容区，激活显/其他藏）
            public Action OnActivated;             // 本页签激活回调（多实例实例级焦点归属）
            public Action OnClosed;                // 本页签关闭善后（多实例实例级销毁；单实例=注册表回调）
        }
        private readonly List<SideTabEntry> _sideTabs = new List<SideTabEntry>();
        private StackPanel _sideTabsHost;          // 右栏页签行容器（页签+「＋」，挂主标题行右段）
        private Grid _sideContentHost;             // 右栏内容区（列4，多页签切换）
        private UI.TerminalPane _terminalPane;     // 终端页签(宿主原生,2026-10-16 右栏 ZCode 化)
        private UI.PluginsPane _pluginsPane;       // 「插件」页签(2026-11-06 系统维护插件化:启停开关列表)
        private Grid _sideEmpty;                   // 右栏空态启动器
        private StackPanel _sideEmptyEntries;      // 启动器的页签入口容器（注册表变更时重建）
        private ContextMenu _sideTabMenu;          // ＋右键 页签菜单（注册表变更时重建）(ZCode openTabLauncher:点入口开页签;全关=右栏收起,此态只在开着无页签时露出)
        private string _activeSideTabId;           // 激活页签（互斥显示）
        private int _sideTabSeq;                   // 多实例页签 id 序号（plugin:sql#1、#2…）
        private bool _docMaximized;                // 文档面板最大化态（侧栏收+会话压下限+文档铺满）
        private Border _inputWrapBorder;
        // 实时计数（会话头部元信息）
        private DateTime _toolStartedAt;
        // ── 多会话并发 B 阶段（2026-10-05）：per-conversation 轮次注册表 ──
        // 取代原全局 _running/_cts/_turnMetrics/_toolStartTimes 单例：同会话串行（发送门槛按会话判），
        // 不同会话并行；UI 回调一律捕获自己的 turn，显示守卫（convId == _convId）后才写共享
        // _host/_traceView——切走会话后在跑轮只落库不渲染，根治串台。ThinkingBuf/ToolStartTimes
        // 仅在 UI 线程（UiMarshal 内）/worker 侧各自访问，与原局部变量同款线程纪律。
        private sealed class TurnRun
        {
            public long ConvId;
            public string Project;
            public CancellationTokenSource Cts;
            public RunMetrics Metrics;
            public bool TurnOk = true;
            /// <summary>本会话的聊天宿主（C 阶段）：回调直写自己的宿主（隐藏也照常收流，保活），
            /// 不再经显示守卫；共享的 _traceView/输入栏/统计行才需要显示守卫。</summary>
            public ChatHostControl Host;
            /// <summary>本会话的轨迹面板（2026-10-05 轨迹保活）：与 Host 同生命周期，
            /// 轨迹事件直写自己的面板（后台轮照常累积），切回即见实时态。</summary>
            public TraceView Trace;
            public readonly System.Text.StringBuilder ThinkingBuf = new System.Text.StringBuilder();
            public DateTime LastThinkUi = DateTime.MinValue;
            public readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> ToolStartTimes =
                new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>();
        }
        private readonly object _turnsGate = new object();
        private readonly Dictionary<long, TurnRun> _activeTurns = new Dictionary<long, TurnRun>();
        // ── 多会话并发 C 阶段（2026-10-05）：每会话独立聊天宿主，保活在跑会话的实时流 ──
        // _hostByConv 缓存各会话宿主（Visibility 换显，隐藏不卸载——流式 timer 继续走）；
        // 在跑会话永不回收；空闲且非显示的超出容量即从树移除（Unloaded → 停 timer/摘 sticky），
        // 再切回走 SetMessages 从库重建（即旧行为，健壮）。_hostConvId=null 表示显示草稿宿主。
        private const int HostCacheCap = 4;
        private readonly Dictionary<long, ChatHostControl> _hostByConv = new Dictionary<long, ChatHostControl>();
        private readonly Dictionary<long, TraceView> _traceByConv = new Dictionary<long, TraceView>();   // 与宿主同生命周期（同建同回收）
        private readonly List<long> _hostLru = new List<long>();   // 尾 = 最近显示
        private long? _hostConvId;
        private ChatHostControl _draftHost;                        // 现存草稿宿主（新会话发送前）
        private TraceView _draftTrace;                             // 现存草稿轨迹面板（与草稿宿主配对）
        private Grid _contentHost;                                 // 宿主/轨迹面板的共同父容器（运行期创建用）
        private ChatWpf.UI.ChatAppearanceSettings _chatAppearance; // 当前聊天外观（新宿主创建时兜底应用）
        private TurnRun TurnFor(long? convId)
        {
            lock (_turnsGate) { return convId.HasValue && _activeTurns.TryGetValue(convId.Value, out var t) ? t : null; }
        }
        private bool AnyTurnActive() { lock (_turnsGate) return _activeTurns.Count > 0; }
        private void RegisterTurn(TurnRun t) { lock (_turnsGate) _activeTurns[t.ConvId] = t; }
        private void UnregisterTurn(long convId) { lock (_turnsGate) _activeTurns.Remove(convId); }

        // ── 宿主管理（多会话并发 C 阶段；全部 UI 线程调用）──

        /// <summary>新建会话宿主：初始隐藏、不占 sticky 槽（换显时再挂）、宽度跟随输入面板（与初始宿主同款）。</summary>
        private ChatHostControl CreateConversationHost()
        {
            var h = new ChatHostControl
            {
                AttachStickyCollapse = false,
                Visibility = Visibility.Collapsed,
            };
            if (_chatAppearance != null) h.ApplyAppearance(_chatAppearance);   // 主题切换晚于创建的兜底
            // 与初始宿主同款：铺满中栏，正文列宽跟随输入列，滚动条贴栏右缘（2026-11-05）
            h.SetBinding(ChatHostControl.ContentWidthProperty,
                new System.Windows.Data.Binding("ActualWidth") { Source = _inputHost });
            // 消息区右键 =「复制对话 / 导出对话」菜单（2026-10-27，参考 源工程 ChatPane；
            // 菜单动作取当下显示宿主归属会话，故所有宿主共享同一组 handler）
            h.MouseRightButtonUp += (s, e) => { e.Handled = true; OpenChatContextMenu(h); };
            _chatColumn.Children.Add(h);
            return h;
        }

        // ── 聊天面板右键「复制对话 / 导出对话」（2026-10-27，参考 源工程 ChatPane CopyChat/ExportChat）──

        private ChatPaneContextMenu _chatContextMenu;

        private void OpenChatContextMenu(ChatHostControl host)
        {
            CloseChatContextMenu();
            // 菜单项回调先关菜单再动作（侧栏 SessionContextMenu 同款：Popup 点内部项不自动关，
            // StaysOpen=false 只管点外部——2026-10-27 实测点击「复制对话」后菜单残留即此因）。
            // 「复制」作用于右键所在宿主的消息区选区；其余两项仍按当前显示会话。
            _chatContextMenu = new ChatPaneContextMenu(
                canCopySelection: () => host != null && host.GetSelectedText() != null,
                onCopySelection: () => { CloseChatContextMenu(); host?.CopySelectionToClipboard(); },
                onCopyChat: () => { CloseChatContextMenu(); CopyCurrentChat(); },
                onExportChat: () => { CloseChatContextMenu(); ExportCurrentChat(); });
            _chatContextMenu.IsOpen = true;   // Placement=MousePoint：弹在光标处
        }

        private void CloseChatContextMenu()
        {
            var m = _chatContextMenu;
            _chatContextMenu = null;
            if (m != null) m.IsOpen = false;
        }

        /// <summary>后台构建当前会话全文 Markdown（长会话 LoadMessages 数 MB，不卡 UI），
        /// 完成后回 UI 线程执行 act（Clipboard.SetText 要求 STA；保存框也须 UI 线程）。
        /// 当前显示宿主是草稿（未落库）或构建结果为空 → 静默不动作（源工程 同款口径）。
        /// 输出过 CredentialRedactor（幂等：落库已脱敏，覆盖存量未脱敏旧行）。</summary>
        private void BuildCurrentChatMarkdownThen(Action<string> act)
        {
            long id = _hostConvId ?? 0;
            if (id <= 0) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                string text;
                try
                {
                    text = ChatMarkdownBuilder.Build(ConversationStore.LoadMessages(id));
                }
                catch (Exception ex)
                {
                    AppLogger.Error("[MainWindow] 构建会话 " + id + " Markdown 失败: " + ex.Message);
                    return;
                }
                if (string.IsNullOrEmpty(text)) return;
                text = CredentialRedactor.Redact(text);
                Dispatcher.BeginInvoke((Action)(() => act(text)));
            });
        }

        private void CopyCurrentChat()
        {
            BuildCurrentChatMarkdownThen(text =>
            {
                try { Clipboard.SetText(text); } catch { }
            });
        }

        private void ExportCurrentChat()
        {
            BuildCurrentChatMarkdownThen(text =>
            {
                var save = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = "Markdown Files (*.md)|*.md|All Files (*.*)|*.*",
                    FileName = "chat-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".md"
                };
                if (save.ShowDialog(this) != true) return;
                try { System.IO.File.WriteAllText(save.FileName, text, System.Text.Encoding.UTF8); }
                catch (Exception ex) { AppLogger.Error("[MainWindow] 导出对话写文件失败: " + ex.Message); }
            });
        }

        /// <summary>换显宿主：单 sticky 槽随显转移（旧宿主摘、新宿主挂）。可见性继承旧宿主
        /// （= 当前聊天/轨迹页签态）——轨迹页签下切换会话时新宿主不得抢显，否则与轨迹面板
        /// 叠在同一格（2026-10-05 实测重叠事故）。</summary>
        private void ShowHost(ChatHostControl h)
        {
            if (h == null || h == _host) return;
            var old = _host;
            var vis = old != null ? old.Visibility : Visibility.Visible;
            if (old != null)
            {
                old.SetStickyActive(false);
                old.Visibility = Visibility.Collapsed;
            }
            _host = h;
            h.Visibility = vis;
            h.SetStickyActive(true);
        }

        /// <summary>显示会话 id 的宿主：缓存命中直接换显（在跑会话的实时流保活，跳过 DB 重建——
        /// SetMessages/LoadSteps 会抹掉流式状态）；未命中建新宿主+轨迹面板并装配。维护 LRU 与空闲回收。
        /// 分页参数（hasMoreOlder/oldestUserSeq，2026-10-08 历史分页）只在 fresh 装配时生效；
        /// 事件挂接唯一挂在 fresh 分支（评审B-6：缓存命中路径每次 LoadConversation 都会走本方法，
        /// 两处挂会叠加订阅）。归属化路径（草稿宿主登记，SendTurn 内）不经此——活建宿主持全量
        /// 列表、_hasMoreOlder=false 不触发，豁免。</summary>
        private void ShowConversationHost(long id, List<MessageItem> items, List<WinAgent.Core.Services.TraceStep> traceSteps,
            bool hasMoreOlder = false, long? oldestUserSeq = null)
        {
            TraceView tv;
            var fresh = !_hostByConv.TryGetValue(id, out var h);
            if (fresh)
            {
                h = CreateConversationHost();
                _hostByConv[id] = h;
                if (items != null) h.SetMessages(items, hasMoreOlder, oldestUserSeq);
                // 历史分页：滚顶触发装载更早页（每 host 实例恰挂一次）
                h.OlderMessagesRequested += () => LoadOlderPageForHost(h, id);
            }
            if (!_traceByConv.TryGetValue(id, out tv))
            {
                tv = CreateTraceView();
                _traceByConv[id] = tv;
            }
            if (fresh && traceSteps != null) tv.LoadSteps(traceSteps);   // 保活命中不重建（在跑/近显会话的轨迹实时态保留）
            ShowHost(h);
            ShowTraceView(tv);
            _hostConvId = id;
            _hostLru.RemoveAll(x => x == id);
            _hostLru.Add(id);
            EvictIdleHosts();
        }

        // ── 历史分页（2026-10-08，docs/plans/2026-10-08-history-pagination.md）──
        // UI 只装最近 TurnPageSize 轮；上滚前插更早页。LLM 恢复/轨迹/统计仍全量读库。
        // 回退：置 int.MaxValue 即等价全量（boundary=最老 user 行、HasMore 恒 false）。
        private const int TurnPageSize = 12;

        /// <summary>装载更早一页并前插（ OlderMessagesRequested 触发，UI 线程入口）。
        /// 后台取页 + HistoryMessageBuilder + 子智能体时间线回填（评审A-2：前插页必须
        /// 回填，否则 depute 卡退化）；UiMarshal 落地前校验宿主仍在缓存（评审 R8）；
        /// 异常/丢弃路径 AbortOlderLoad 复位装载态（评审B-3：PrependMessages 可能永不执行）。</summary>
        private void LoadOlderPageForHost(ChatHostControl host, long id)
        {
            var cursor = host.GuiTestOldestUserSeq;
            string culture = Lang.SyncWithConfig();
            string project = _activeProject;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var page = ConversationStore.LoadMessagesByTurns(id, TurnPageSize, cursor);
                    var olderItems = page.Rows.Count == 0
                        ? new List<MessageItem>()
                        : HistoryMessageBuilder.Build(page.Rows, new HistoryMessageBuilder.Options
                        {
                            Culture = culture,
                            ExpandThinkingHistory = false,
                            ExpandToolHistory = false
                        }).Items;
                    RestoreSubAgentTimelines(olderItems, id, culture);
                    UiMarshal(() =>
                    {
                        // 丢弃守卫：装载期间宿主被 LRU 回收 / 会话已删 → 复位并丢弃
                        if (!_hostByConv.TryGetValue(id, out var live) || live != host)
                        {
                            host.AbortOlderLoad();
                            return;
                        }
                        if (olderItems.Count == 0)
                        {
                            // 取尽（无更早 user 行）：直接断源
                            host.PrependMessages(olderItems, false, null);
                            return;
                        }
                        host.PrependMessages(olderItems, page.HasMore, page.OldestUserSeq);
                    });
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"[MainWindow] LoadOlderPageForHost({id}) failed: {ex.Message}");
                    UiMarshal(() => host.AbortOlderLoad());
                }
            });
        }

        /// <summary>新建轨迹面板：初始隐藏，挂 contentHost（与初始面板同格）；换显时继承当前页签可见性。</summary>
        private TraceView CreateTraceView()
        {
            var t = new TraceView { Visibility = Visibility.Collapsed };
            _contentHost.Children.Add(t);
            t.RefreshTheme(SettingsTheme.IsDark);
            return t;
        }

        /// <summary>换显轨迹面板：继承旧面板的可见性（聊天/轨迹页签态），与宿主换显配对。</summary>
        private void ShowTraceView(TraceView t)
        {
            if (t == null || t == _traceView) return;
            var old = _traceView;
            var vis = old != null ? old.Visibility : Visibility.Collapsed;
            if (old != null) old.Visibility = Visibility.Collapsed;
            _traceView = t;
            t.Visibility = vis;
        }

        /// <summary>回收空闲宿主：在跑会话永不回收；从 LRU 头（最旧）起回收非显示宿主，压回容量上限。
        /// 轨迹面板与宿主同生命周期——一并回收。</summary>
        private void EvictIdleHosts()
        {
            for (int i = 0; i < _hostLru.Count && _hostByConv.Count > HostCacheCap; i++)
            {
                var id = _hostLru[i];
                if (ActiveRunRegistry.IsActive(id)) continue;
                if (_hostByConv.TryGetValue(id, out var h) && h != _host)
                {
                    _chatColumn.Children.Remove(h);   // Unloaded → 停流式 timer + 摘 sticky
                    _hostByConv.Remove(id);
                    if (_traceByConv.TryGetValue(id, out var tv) && tv != _traceView)
                    {
                        _contentHost.Children.Remove(tv);
                        _traceByConv.Remove(id);
                    }
                    _hostLru.RemoveAt(i);
                    i--;
                }
            }
        }
        private Grid _chatColumn;
        private System.Windows.Forms.Integration.WindowsFormsHost _inputHost;

        // ── 会话运行统计（2026-10-01，dsh StatsPills 同位：输入面板上方状态行 + 每轮消息尾统计行）──
        // _sessionStats/_lastTurnStats/_lastCtxInput 是"当前显示会话"的口径：LoadConversation 切换时
        // 从库重新 Seed/重播（CompleteTurnStats 已按 convId 落库），后台轮收尾经显示守卫不写串。
        private System.Windows.Threading.DispatcherTimer _statsTimer;   // 运行中 500ms 轮询快照刷状态行（任一轮活跃即走表）
        private Border _statsRow;                           // 状态行壳（页签切换刷显隐；主题切换刷字色）
        private TextBlock _statsText;                       // 状态行文本（速度·耗时·总量·命中率·上下文%）
        private readonly SessionStats _sessionStats = new SessionStats();
        private long _lastCtxInput;                         // 最近一轮归一化输入（上下文占用分子，定稿时定格）
        private TurnStats _lastTurnStats;                   // 最近一轮定稿指标（状态行悬停 Tip 的"最近一轮"段；UI 线程读写）
        private bool _statsHasData;                         // 状态行有可显示数据（与页签可见性共同决定显隐）
        private System.Windows.Controls.Primitives.Popup _statsPopup;      // 交互式统计弹窗（可右键复制，见 ctor 注释）
        private Border _statsPopupBorder;                   // 弹窗壳（主题切换刷底/边）
        private System.Windows.Threading.DispatcherTimer _statsHoverTimer; // 悬停 300ms 延迟开窗
        private System.Windows.Threading.DispatcherTimer _statsCloseTimer; // 离开行+弹窗 400ms 延迟关窗
        private System.Windows.Controls.Primitives.Popup _permModeMenu;   // 模式菜单（点选项后收起；锚在输入工具栏权限药丸）

        // ── dsh 侧栏控件（BuildSidebar 建树；RefreshProjects 只重建行） ──
        private StackPanel _listHost;
        private ScrollViewer _sidebarScroll;
        private StackPanel _headerRow;
        private Grid _searchRow;
        private TextBox _searchBox;
        private bool _searchOpen;
        private Border _viewMenuAnchor;
        private ViewOptionsMenu _viewMenu;
        // ── 侧栏刷新异步化（2026-10-01）：查库挪后台线程 + 结果按序号守卫回投 ──
        // 此前 16 个调用点全在 UI 线程同步跑 ListFileGroups + 每工作区 ListConversations(500)
        // （ConversationStore 自注该类查询实测 41-95ms "调用侧须后台线程执行"，SessionManager 遵守、侧栏没遵守）。
        private int _refreshSeq;                 // 序号守卫：旧的后台结果晚到不得覆盖新结果
        private bool _isClosed;                  // Closed 后丢弃在途回调（WPF Window 无 IsDisposed）
        private System.Windows.Threading.DispatcherTimer _searchDebounce;  // 搜索框 250ms trailing 防抖
        private bool _suppressSearchRefresh;     // CloseSearch 清文本引发的 TextChanged 不自行刷新

        // ── 左栏入口浮层（2026-11-05 用户裁定：中+右栏时 composer 提供左栏替代入口）──
        // 左栏收起时 composer 工具栏权限药丸右侧出现「左栏」键；点开是适配版工作区/会话浮层
        // （分组 + 搜索 + 新建/设置/添加工作区）。展开与搜索状态和真实侧栏隔离（浮层自己一套），
        // 数据快照取 _lastSidebarData（ApplySidebarData 缓存）；后台刷新回投时浮层开着则同刷。
        private System.Windows.Controls.Primitives.Popup _sidebarFlyout;
        private Border _sidebarFlyoutShell;
        private TextBox _flyoutSearch;
        private TextBlock _flyoutSearchHint;
        private ScrollViewer _flyoutScroll;
        private StackPanel _flyoutList;
        private SidebarIconButton _flyoutSettingsBtn;   // 标题行「设置」钮（探针：tooltip/点击开设置对话框）
        private SidebarData _lastSidebarData;
        private readonly HashSet<string> _flyoutExpanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _flyoutShowAll = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<SessionRowControl> _flyoutSessionRows = new List<SessionRowControl>();
        private string _flyoutKeyword = "";
        private int _flyoutKbIndex = -1;
        private bool _flyoutExpandedSeeded;
        private DateTime _flyoutClosedAt = DateTime.MinValue;
        private int _flyoutRefreshCount;     // 自检：后台快照回投重渲染次数（探针据此等渲染落定）

        /// <summary>聊天面板垫底色：Agent.PanelBg（ChatAppearanceFactory.CreateBrush 同款回退 #FFFFFF）。</summary>
        private Brush ChatPanelBgBrush()
        {
            try
            {
                var hex = _cfg?.Agent?.PanelBg;
                if (!string.IsNullOrWhiteSpace(hex))
                    return (SolidColorBrush)new BrushConverter().ConvertFromString(hex.Trim());
            }
            catch { /* 非法 hex 回退白 */ }
            return Brushes.White;
        }

        private ModelConfig _model;
        private long? _convId;
        private PrivacyPipeline _privacy;
        private string _activeProject;
        private readonly HashSet<string> _expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>用户显式折叠过的项目目录。默认口径是「激活项目展开、其余折叠」，若只靠 _expanded
        /// 判断，激活态那条 `isActive &amp;&amp; ...` 兜底会让当前项目点了也收不起来（点=永远展开）——
        /// 故折叠必须落到显式集合上，显式状态优先于默认口径。</summary>
        private readonly HashSet<string> _collapsedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>已点过「展开其余 N 个会话」的项目目录：展开时默认只列前 SessionPageSize 条会话。</summary>
        private readonly HashSet<string> _showAllSessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>工作区展开后默认列出的会话条数（dsh COLLAPSED_SESSION_LIMIT = 5）。草稿期无占位行（2026-10-05）。</summary>
        private const int SessionPageSize = 5;

        /// <summary>dsh 视图选项：分组方式（workspace | flat）。持久化在 config.json。</summary>
        private string _groupBy = "workspace";
        /// <summary>dsh 视图选项：排序方式（updated | manual）。manual = 冻结当前位置（切换时快照）。</summary>
        private string _orderBy = "updated";

        /// <summary>搜索命中上限（dsh SESSION_SEARCH_RESULT_LIMIT = 20）。</summary>
        private const int SearchResultLimit = 20;

        public MainWindow(HarnessConfig cfg, bool persistLayout = false)
        {
            _cfg = cfg;
            _persistLayout = persistLayout;
            _model = cfg.ResolveActiveModel();
            _lastActiveModelSig = (cfg.Agent?.ActiveModelId ?? "") + "|" + (_model?.ModelId ?? "");
            _activeProject = cfg.ActiveProject ?? cfg.WorkingDir ?? Environment.CurrentDirectory;
            CodeTools.WorkingRoot = _activeProject;

            Title = "WinAgent";
            // 初始尺寸自适应屏幕工作区（DIP）：目标 1180×780，但不超出工作区的 92%/90%，
            // 下限为最小窗尺寸——低分辨率屏（1366×768 等）上固定 780 高会超出可视区，
            // 底部输入面板被挤出屏幕（2026-09-30 用户低分屏实测）。
            var wa = SystemParameters.WorkArea;
            Width = Math.Max(880, Math.Min(1180, Math.Floor(wa.Width * 0.92)));
            Height = Math.Max(560, Math.Min(780, Math.Floor(wa.Height * 0.90)));
            MinWidth = 880; MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            // 无系统标题栏（与设置窗同款 WindowChrome 方案）：caption 区交给页签行自绘，
            // 6px 隐形缩放边保留。窗口按钮（最小化/最大化还原/关闭）在页签行最右，
            // 页签与按钮之间的空白区承担拖动 + 双击最大化。
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = 0,
                // 2026-10-16 拖窗露底终极修复:GlassFrame=-1 虽治闪但 DWM 细边破坏无边框 UI
                // (用户:UI 没以前好看了)。根因=系统 resize 模态循环饿死 WPF 渲染线程→露底。
                // 方案:GlassFrame 回 0(UI 复原)+禁系统 resize 边(ResizeBorderThickness=0),
                // resize 改自绘边缘层(逐帧 SetWindowPos,渲染线程活着天然不闪,见 BuildResizeEdges)。
                GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            });
            StateChanged += (s, e) =>
            {
                UpdateMaxRestoreGlyph();
                UpdateWindowFrame();   // 最大化隐藏整窗描边（2026-11-08）
                if (WindowState == WindowState.Normal) ClampWindowToWorkArea();   // 还原后位置可能落在屏外（如从最大化还原时显示器已拔）
            };

            // AttachStickyCollapse=true：卡片展开时折叠按钮浮在聊天视口底部（WinAgent 同款 sticky 浮钮），
            // 而非只停在卡片内容底部——2026-09-30 用户反馈要对齐 源工程 行为。
            // 初始宿主 = 草稿宿主（新会话发送前）；多会话并发 C 阶段起 sticky 槽随换显转移。
            _host = new ChatHostControl { AttachStickyCollapse = true };
            _host.MouseRightButtonUp += (s, e) => { e.Handled = true; OpenChatContextMenu(_host); };   // 消息区右键菜单（与 CreateConversationHost 同款）
            _draftHost = _host;

            // 输入面板：旧插件工程 最新版 ChatInputPanel（WinForms）经 WindowsFormsHost 承载。
            // 宽度收窄（ZCode 式居中卡片）：宽度绑定右区实际宽并封顶 780 —— 不能用
            // HorizontalAlignment=Center 让宿主按内容期望宽收缩（WinForms 自绘控件期望宽≈15px，
            // 实测会把整条面板塌成细条）。
            // 高度：面板自算高度是"设备像素"且宿主不会自动跟随（写死高度会把底部工具栏行裁掉，
            // 2026-09-29 实证：面板需 97 物理px、宿主 64 逻辑px=80 物理px → 底部被裁）——
            // 监听面板布局完成事件，按 DPI 把自报高度换算回 DIP 同步给宿主。
            _inputPanel = new ChatInputPanel();
            _inputHost = new System.Windows.Forms.Integration.WindowsFormsHost
            {
                Child = _inputPanel,
                Height = 62,
                VerticalAlignment = VerticalAlignment.Bottom
            };
            _inputPanel.ReservedBottomSpaceChanged += () => Dispatcher.BeginInvoke((Action)(() =>
            {
                try
                {
                    double needed = _inputPanel.GetReservedBottomSpace();
                    if (needed <= 0) { _inputHost.Height = 6; return; }
                    double dip = 1.0;
                    var src = PresentationSource.FromVisual(this);
                    if (src?.CompositionTarget != null) dip = src.CompositionTarget.TransformToDevice.M11;
                    if (dip <= 0) dip = 1.0;
                    _inputHost.Height = needed / dip + 2;
                }
                catch { /* 保持现高度 */ }
            }));

            // dsh 视图选项（分组/排序）从配置读入；无值走 dsh 默认 workspace/updated
            if (!string.IsNullOrEmpty(cfg.SidebarGroupBy)) _groupBy = cfg.SidebarGroupBy;
            if (!string.IsNullOrEmpty(cfg.SidebarOrderBy)) _orderBy = cfg.SidebarOrderBy;
            _sidebar = BuildSidebar();

            // 右区（会话管理式结构）：会话头部信息条 + [会话|轨迹]页签 + 内容（聊天/轨迹）+ 底部输入面板
            // 主区整体刷聊天 PanelBg（ZCode 做法：整块 pane 一个底色，输入卡/内容列浮在上面）——
            // 否则输入区四周与内容列两侧露出窗口底色(#FAFAFA)，与 PanelBg(#F8F9FA) 形成
            // 2/255 色差的硬边界带，视觉上就是"输入框线外有东西遮挡"（2026-09-30 像素取证）
            _rightDock = new DockPanel { Background = ChatPanelBgBrush() };

            // 会话统计状态行（dsh StatsPills 同位：输入卡下方一行小字、水平居中）。先于输入区入树
            // 占最底 Bottom 位——DockPanel 按子序分配边位，先 dock 的在更下方；LastChildFill 的
            // center 填余下空间（Add 在 center 之后会被 Fill 拉伸，Dock.Bottom 失效，审核修4）。
            // 宽度与输入卡/聊天列同基准（_inputHost.ActualWidth，ZCode 三段式封顶）。
            _statsText = new TextBlock
            {
                FontSize = 11.5,
                Foreground = SettingsTheme.TextTertiary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            _statsRow = new Border
            {
                Child = _statsText,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(16, 0, 16, 6),
                Height = 20,                             // 恒占位：输入框离底距离固定（4+20+6=30px），统计行有无数据都不跳
                Visibility = Visibility.Visible
            };
            _statsRow.SetBinding(System.Windows.FrameworkElement.WidthProperty,
                new System.Windows.Data.Binding("ActualWidth") { Source = _inputHost });
            // 全量明细走交互式 Popup（非 ToolTip——WPF ToolTip 鼠标一离开目标行就关，8px 间隙
            // 跨不过去，右键复制永远够不着）：悬停 300ms 开，鼠标移入弹窗保持，离开行与弹窗
            // 400ms 后关（OpenStatsPopup / ScheduleStatsClose，见下方方法区）。
            // 进/出事件挂壳不挂内容：内容每次开窗重建，挂内容换血即丢线；壳含边框与留白，
            // 贴边游走也不会误判离开（2026-10-06 修"弹窗难消失"）。
            _statsPopupBorder = new Border
            {
                Background = SettingsTheme.CardBg,
                BorderBrush = SettingsTheme.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 16, ShadowDepth = 2, Direction = 270, Opacity = 0.22, Color = Colors.Black
                }
            };
            _statsPopup = new Popup
            {
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade,
                StaysOpen = true,                       // 手动管开关：离开行+弹窗 400ms 才关（见 CloseStatsPopup 管线）
                Placement = PlacementMode.RelativePoint,
                PlacementTarget = _statsRow,
                Child = _statsPopupBorder
            };
            _statsPopupBorder.MouseEnter += (s, e) => CancelStatsClose();
            _statsPopupBorder.MouseLeave += (s, e) => ScheduleStatsClose();
            _statsRow.MouseEnter += (s, e) => StartStatsHover();
            // 离行必须同时撤销悬停计时：快速掠过行（鼠标去输入框的必经之路）时弹窗还没开，
            // ScheduleStatsClose 因 !IsOpen 空转，300ms 后弹窗照常开在"鼠标已离开"的空中搁浅。
            _statsRow.MouseLeave += (s, e) => { CancelStatsHover(); ScheduleStatsClose(); };
            // StaysOpen 弹窗无自动关窗：点击弹窗外/滚轮/窗口失活/挪动缩放都不关，搁浅时只能
            // 重新扫过统计行才关得掉（拖动窗口后 Popup 停在屏幕旧位置，鼠标永远回不到它上面）。
            PreviewMouseDown += (s, e) => { if (StatsPopupStranded()) CloseStatsPopup(); };
            PreviewMouseWheel += (s, e) => { if (StatsPopupStranded()) CloseStatsPopup(); };
            Deactivated += (s, e) => CloseStatsPopup();
            LocationChanged += (s, e) => CloseStatsPopup();
            SizeChanged += (s, e) => CloseStatsPopup();
            DockPanel.SetDock(_statsRow, Dock.Bottom);
            _rightDock.Children.Add(_statsRow);

            _inputWrapBorder = new Border
            {
                Child = _inputHost,
                // ZCode composer dock 同款留白：px-4 pb-4=16。水平收到 8（2026-11-05 用户
                // 裁定窄中栏两侧留白过大）：窄档卡片宽=中栏−24，Border 内容区须容得下它
                // （16×2 会让卡片溢出可用区）；中/宽档卡片被 896/1152 封顶，水平边距只
                // 影响居中前的余量，最终每侧留白仍=(中栏宽−卡片宽)/2，视觉不变。
                // 上边距 2px：内容与输入卡之间的空档收到最窄（诊断确认该空档是用户所指的"遮挡带"）。
                // 底距 16→4（2026-10-01）：让位给下方统计行（统计行 ~17px + 底距 6px），
                // 输入卡整体上移约 10px，窗底留白仍 ≥10px 不显贴边。
                Margin = new Thickness(8, 2, 8, 4)
            };
            DockPanel.SetDock(_inputWrapBorder, Dock.Bottom);
            _rightDock.Children.Add(_inputWrapBorder);

            // 内容宿主（2026-10-03 四轮：页签行上提到 _mainArea 横贯全宽——窗口按钮恒在
            // 窗口右上=右侧栏正上方，轨迹同观感；center 只剩内容行）
            var center = new Grid();
            center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 页签行：会话 | 轨迹（选中态 = 浅底圆角长方形）
            _tabChat = MkTabButton("会话", true);
            _tabTrace = MkTabButton("轨迹", false);
            _tabChat.Click += (s, e) => SwitchTab(true);
            _tabTrace.Click += (s, e) => SwitchTab(false);
            // 页签行：[会话|轨迹] …… [─ □ ✕]——窗口按钮自绘在最右（系统标题栏已移除）。
            // 整条页签行（含内边距，按钮除外）= caption 拖动 / 双击最大化区。
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            // 侧栏显隐不再单独给图标键（2026-10-30 用户裁定删除页签行左端/侧栏标题位的开关钮）：
            // 侧栏开时收起走节头 ☰，收起后走 composer 左栏键 / Ctrl+B / 栏位布局五键。
            tabs.Children.Add(_tabChat);
            tabs.Children.Add(_tabTrace);
            if (true)
            {   // 右栏宿主原生化(2026-10-16 用户裁定:不嵌记事本/Excel,ZCode 式——终端/文件/diff 宿主渲染;右栏常驻不依赖文档插件
                // 栏位布局五键平铺（2026-11-05 用户裁定：下拉列表改全部显示在标题栏上）：挂窗口按钮组最前
                _layoutModeButtons = MakeLayoutModeButtons();
                RefreshLayoutMenuButton();   // 创建即刷选中态——否则图标无 Fill/Stroke 视觉隐形
                // 十期（完全模拟 ZCode 右栏）：顶部标题行右段 = 右栏页签行——页签触发器动态挂
                // （OpenSideTab），右端常驻「+」启动器（重开页签，ZCode addTabLauncher 同款）。
                // 2026-10-30 用户裁定回到本结构（十一期曾把页签行嵌进右栏卡片顶部，占一行高度）。
                // 文档 = 第一个页签；后续 git/terminal 等按同一架构追加。
                _sideTabsHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                // 右栏容器化（2026-10-23 裁定）：内置页签注册进 SidePaneRegistry（终端/SQL；
                // 插件页签经 DocumentPluginBridge.SidePanePluginRegistered 事件追加）——
                // ＋右键菜单/空态启动器/关闭善后/激活聚焦/主题广播全部按注册表枚举，不再按 id 硬编码。
                SidePaneRegistry.Register(new SidePaneEntry
                {
                    Id = "term", Title = "终端", Order = 0,
                    ContentFactory = MakeTerminalPane,
                    OnActivated = () => Dispatcher.BeginInvoke((Action)(() => _terminalPane?.FocusTerminal()),
                        System.Windows.Threading.DispatcherPriority.Input),
                    OnClosed = () => { _terminalPane?.Shutdown(); _terminalPane = null; },
                    OnTheme = dark => _terminalPane?.ApplyTheme(dark),
                });
                // 右栏「插件」页签（2026-11-06 系统维护插件化）：内置能力组（系统维护等）＋已装
                // 外装插件的统一列表＋每行启停开关——与 设置→插件 页同一状态源、双端经 StateChanged
                // 事件互相同步。Order=1：紧跟终端、排在插件页签（1000+）之前。
                SidePaneRegistry.Register(new SidePaneEntry
                {
                    Id = "plugins", Title = "插件", Order = 1,
                    ContentFactory = MakePluginsPane,
                    OnClosed = () => { _pluginsPane?.Shutdown(); _pluginsPane = null; },
                    OnTheme = dark => _pluginsPane?.OnTheme(dark),
                });
                // ＋ 单击 = 页签选择菜单（2026-11-06 用户裁定「点击打开终端页签应弹出菜单让用户选择
                // 打开什么插件」——旧行为左键直开终端、菜单藏右键，入口发现性差；右键菜单保留同款）。
                var addTabBtn = MakeDocCaptionButton("＋", "打开页签（选择插件）");
                // 标题行整体是 caption 拖拽区（按下即 DragMove 模态循环，吞掉抬起事件）：
                // 按下必须就地吃掉，否则 MouseLeftButtonUp 永远到不了本钮——用户实录「点＋不弹菜单」。
                // 页签头（BuildSideTabHeader）与窗口按钮都走同一条守卫。
                addTabBtn.MouseLeftButtonDown += (s, e) => e.Handled = true;
                addTabBtn.MouseLeftButtonUp += (s, e) => OpenSideTabMenu(addTabBtn);
                // 页签菜单：注册表驱动**动态重建**（插件异步激活晚于本构造——一次性枚举会漏，
                // 2026-10-24 用户实测"SQL 页签没出现"根因；Changed 订阅见 OpenRegisteredPane 附近）
                var tabMenu = _sideTabMenu = new ContextMenu
                {
                    Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                };
                RebuildSideTabMenu();
                SidePaneRegistry.Changed += () => Dispatcher.BeginInvoke(new Action(() => { RebuildSideTabMenu(); RebuildSideLauncherEntries(); }));
                addTabBtn.ContextMenu = tabMenu;
                _sideTabsHost.Children.Add(addTabBtn);
            }
            _tabCaption = BuildCaptionButtons();
            var dragSpacer = new Border { Background = Brushes.Transparent };
            var tabRow = _mainTabRow = new DockPanel { LastChildFill = true };   // 存字段：文档开关关态归位（七期）
            DockPanel.SetDock(tabs, Dock.Left);
            DockPanel.SetDock(_tabCaption, Dock.Right);
            // 窗口按钮最先入树优先分配宽度——窄窗时永不消失（空间不足轮到页签文字被裁）
            tabRow.Children.Add(_tabCaption);
            // 右栏页签行（2026-10-30 用户裁定：SQL/终端页签并入主标题行右段——右栏卡片不再
            // 自带页签行，内容顶满；页签常驻窗口按钮左侧，随右栏开合显隐）。
            // Dock.Right 按入树顺序从右往左排：_tabCaption 已先占最右，页签行紧随其左。
            DockPanel.SetDock(_sideTabsHost, Dock.Right);
            _sideTabsHost.Margin = new Thickness(0, 0, 6, 0);   // 与布局/窗口按钮留呼吸位
            tabRow.Children.Add(_sideTabsHost);
            // 栏位布局五键常驻窗口按钮组最前（最小化左方，2026-11-05 下拉改平铺）
            MountLayoutButton();
            tabRow.Children.Add(tabs);
            tabRow.Children.Add(dragSpacer);   // 填充余下空白（可拖动区）
            var tabBorder = new Border
            {
                Child = tabRow,
                Padding = new Thickness(12, 8, 12, 6),
                Background = Brushes.Transparent,   // 命中：整条页签行都是 caption 区
                // 底部 1px 细分隔线：横贯整条标题行，划分页签/窗口按钮与下方内容区
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = SettingsTheme.Divider
            };
            _tabBorder = tabBorder;
            tabBorder.MouseLeftButtonDown += CaptionStripMouseLeftButtonDown;
            // 不在此入树：_mainAreaHost 行 0 全宽（见 _root 装配段——标题行统一管理）

            // 内容：聊天回放（会话页签）/ 轨迹视图（轨迹页签，复刻会话管理窗：步骤列表+详情栏）。
            // 聊天内容列宽直接跟随输入面板宿主的实际宽度（同宽居中对齐——输入是唯一宽度基准，
            // 其自身按 ZCode 同款三段式取宽）；全幅垫底层用聊天 PanelBg，居中后两侧不露缝。
            _traceView = new TraceView();
            var contentHost = new Grid();
            _contentHost = contentHost;   // 运行期创建的会话轨迹面板也挂这里（与初始面板同格）
            _chatColumn = new Grid { Background = ChatPanelBgBrush() };
            // 聊天宿主铺满中栏，正文列宽由 ContentWidth 控制（=输入列宽，居中）——
            // 滚动条因此能脱离正文列、贴中栏右缘（2026-11-05 用户裁定，见
            // ChatHostControl.ContentWidth 注释）。
            _host.SetBinding(ChatHostControl.ContentWidthProperty,
                new System.Windows.Data.Binding("ActualWidth") { Source = _inputHost });
            _chatColumn.Children.Add(_host);
            contentHost.Children.Add(_chatColumn);
            contentHost.Children.Add(_traceView);
            _traceView.Visibility = Visibility.Collapsed;
            _draftTrace = _traceView;   // 初始面板 = 草稿（与初始宿主配对）
            Grid.SetRow(contentHost, 0);
            center.Children.Add(contentHost);
            _rightDock.Children.Add(center);

            // 宽度绑定源就位后重挂（_rightDock 在上方尚未创建）：
            // 输入面板宽 = ZCode 同款（<864 宽−24 / ≥864 min(896,宽−96) / ≥1280 min(1152,宽−384)），
            // 聊天列经 ActualWidth 跟随同宽
            _inputHost.SetBinding(System.Windows.FrameworkElement.WidthProperty,
                new System.Windows.Data.Binding("ActualWidth")
                {
                    Source = _rightDock,
                    Converter = new ZCodeColumnWidthConverter()
                });

            _root = new Grid();
            // 侧栏初始宽 = dsh SIDEBAR_DEFAULT 280（拖拽区间 min 264 … max 420；这里给 MinWidth 264 下限）
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280, GridUnitType.Pixel), MinWidth = 264 });
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Pixel) });   // 可拖动分隔线
            _root.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 420 });   // 主区最小宽：防侧栏拖动吃光（页签+窗口按钮+聊天列的下限）
            _root.Children.Add(_sidebar);
            var sidebarSplitter = _sidebarSplitter = new GridSplitter
            {
                Width = 5,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = Brushes.Transparent,   // 拖动区透明；视觉线=侧栏右边框 1px
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ShowsPreview = false
            };
            Grid.SetColumn(sidebarSplitter, 1);
            _root.Children.Add(sidebarSplitter);
            // 侧栏拖动定稿宽记录（☰ 收起后恢复用，三栏可藏 2026-10-15）
            sidebarSplitter.DragCompleted += (s, e) =>
            {
                var w = _root.ColumnDefinitions[0].Width.Value;
                if (w >= 264)
                {
                    _sidebarUserWidth = w;
                    double win = _root.ActualWidth;
                    if (win > 0.5) _liveSidebarRatio = Math.Round(w / win, 4);   // 窗口缩放按此比例重放
                }
            };
            // 拖动帧钳制（2026-10-20 用户四报"拖右栏后窗口按钮不见了"同源缺陷）：WPF
            // GridSplitter 只把变宽侧设成像素宽、让对侧星号列自适应——星号列撞 MinWidth 后
            // 它不停手，继续按完整位移加宽本侧（探针实测 1201 槽被拖到 1546）。三列和超出
            // 窗口宽即溢出（标题行已独立全宽不受影响，护的是内容列不出窗）。
            sidebarSplitter.AddHandler(Thumb.DragDeltaEvent, new DragDeltaEventHandler((s, e) =>
            {
                double avail = _root != null ? _root.ActualWidth : 0;
                ClampSplitterColumns(_root, avail, 0, 2);   // 侧栏变宽
                ClampSplitterColumns(_root, avail, 2, 0);   // 主区变宽（侧栏撞下限之后）
            }), true);
            // 侧栏收起后的左缘把手已删除（2026-11-05 用户裁定「把中栏的展开按钮去掉」）：
            // 重开入口=composer 左栏键 / Ctrl+B / 栏位布局五键，左缘不再留 ▸ 竖条与 12px 槽。
            // 主区分层（2026-10-03 四轮，轨迹同观感）：
            //   _mainArea 行0 = 页签行横贯主区全宽——[会话|轨迹] …… [─ □ ✕] 窗口按钮
            //   恒在窗口右上，diff 面板打开时按钮正上方就是右侧栏（不再随会话列左移）；
            //   行1 = 会话区分隔网格 [主区 *(DockPanel)][拖动区 6px][diff 面板 0↔像素宽]
            //        （填充色分区 + 面板壳 1px 竖分隔线，分隔线可拖动调栏宽），
            //   面板顶边=页签行底边，窄窗不出窗体（二轮结论保留）。
            // 2026-10-08：恢复竖分隔线（页签行底部分隔线同刷子，见 _diffPaneHost）——填充色分区
            // 保留（面板仍用 SessionManagerTheme.Panel 轨迹左栏同款灰底），分隔线再加显式区隔
            _mainSplit = new Grid();
            _mainSplit.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 420 });
            _mainSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Pixel) });   // 会话|diff 拖动区（开栏=6px 透明；收起=0）
            _mainSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Pixel) });   // diff 面板（0=收起；开栏 MinWidth=240 随开合切换）
            // 十一期二稿：右栏拖动区/文档列上提到 mainArea 层（跨标题行+内容行）——右栏页签行
            // 与主标题行齐平（ZCode 右栏从窗口顶开始），不再被行0 压到下方。
            Grid.SetColumn(_rightDock, 0);
            _mainSplit.Children.Add(_rightDock);

            // 会话|diff 拖动分隔（2026-10-08，dsh 侧栏/轨迹中右栏同款）：拖动区透明可命中，
            // 1px 视觉线=面板壳左边框。拖完记用户宽度，此后开栏/窗口缩放不再回公式宽。
            _diffSplitter = new GridSplitter
            {
                Width = DiffSplitterWidth,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ShowsPreview = false,
                Visibility = Visibility.Collapsed   // 初始收起；ApplyDiffPaneColumns 开合同步
            };
            Grid.SetColumn(_diffSplitter, 1);
            _mainSplit.Children.Add(_diffSplitter);
            _diffSplitter.DragCompleted += (s, e) =>
            {
                if (_mainSplit.ColumnDefinitions[2].Width.Value > 0)
                    _diffPaneUserWidth = _mainSplit.ColumnDefinitions[2].Width.Value;
                // 同右栏：GridSplitter 拖动把会话列固化 Pixel 后窗口缩放不再适配（三列和超出
                // → 标题行右端出窗）。拖完还原 Star，diff 面板保持用户像素宽（2026-10-20）。
                if (_chatPaneOpen)
                    _mainSplit.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            };
            // 拖动帧钳制（同右栏，2026-10-20）：对面聊下列撞 MinWidth=420 后 GridSplitter
            // 继续加宽 diff 列 → 两列和超出会话槽宽即溢出（护内容列；标题行已独立全宽）。
            _diffSplitter.AddHandler(Thumb.DragDeltaEvent, new DragDeltaEventHandler((s, e) =>
            {
                ClampSplitterColumns(_mainSplit, MainSplitSlotWidth(), 2, 0);
            }), true);

            var mainArea = new Grid();
            mainArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 历史标题行位（标题行已上提 host，留空行 0 高）
            mainArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            // 十一期二稿：右栏提升到本层（列2）——右栏卡片与主标题行齐平（ZCode 右栏从窗口
            // 顶开始），列1=右栏拖动区。
            mainArea.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 420 });   // 0=主区（_mainSplit）
            mainArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Pixel) });   // 1=右栏拖动区（开=6px）
            mainArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Pixel) });   // 2=右栏卡片（0=收起；开 MinWidth=320）
            Grid.SetRow(_mainSplit, 1);
            Grid.SetColumn(_mainSplit, 0);
            mainArea.Children.Add(_mainSplit);
            _mainAreaGrid = mainArea;   // 存字段：右栏列宽操作（ApplyDocPaneColumns 等）
            // 标题行统一管理（2026-10-25 用户裁定，根治切栏时"切换/最小化/还原/关闭"出窗）：
            // 标题行提出三列网格、独占 host 行 0 全宽——宽恒=mainArea 可用槽宽（结构保证，
            // 每轮布局自动正确，不依赖任何钉扎），下方三列（中栏/拖动区/右栏）再怎么溢出也
            // 推不动标题行；旧 tabBorder Span3（宽=三列之和，列溢出即出窗）与
            // SyncCaptionRowWidth 宽度钉扎（切栏连改多列时读到上一轮布局的旧槽宽，把按钮
            // 钉出窗外后无人再纠）双双废弃。
            var mainAreaHost = new Grid();
            _mainAreaHost = mainAreaHost;
            mainAreaHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 0=标题行（全宽：页签+窗口按钮）
            mainAreaHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // 1=三列内容
            Grid.SetRow(_tabBorder, 0);
            mainAreaHost.Children.Add(_tabBorder);
            Grid.SetRow(mainArea, 1);
            mainAreaHost.Children.Add(mainArea);
            Grid.SetColumn(mainAreaHost, 2);
            _root.Children.Add(mainAreaHost);
            Grid.SetColumn(_permissionLayer, 0);
            Grid.SetColumnSpan(_permissionLayer, 3);   // 跨全窗三列（Grid 子元素默认落第 0 列——曾只盖住侧栏）
            Panel.SetZIndex(_permissionLayer, 50);   // 高于普通内容（默认 0），低于设置遮罩（60）
            _root.Children.Add(_permissionLayer);   // 权限覆盖层压在全窗之上
            // 自绘 resize 边缘层(2026-10-16):挂独立 wrapper 与业务布局(_root 列结构)解耦——
            // 直接挂 _root 时右缘命中不稳(用户实测未开文档右框拖不动),wrapper 隔离绝无列错位。
            var resizeWrapper = new Grid();
            resizeWrapper.Children.Add(_root);
            _root.LayoutUpdated += (s2, e2) => EnforceFullscreenGeometry();   // 全屏左缘零残留守卫（见方法注）
            BuildResizeEdges(resizeWrapper);

            // 右侧栏变更对比面板（DiffPane）：工具卡「查看改动」与轨迹页「查看本轮改动」
            // 统一在此内嵌打开。挂 _mainSplit 第 3 列（会话区右侧分隔位），0=收起。
            // 2026-10-08：面板外加壳 Border，左缘 1px 竖分隔线与页签行底部分隔线同刷子
            // （SettingsTheme.Divider，明暗双套随 ApplyTheme 刷新）——改 2026-10-03 六轮
            // 「撤竖分隔线、仅填充色分区」的定稿；分隔线可拖动调栏宽（_diffSplitter，
            // 边框随列宽同步显隐，见 ApplyDiffPaneColumns）。
            _diffPane = new DiffPane();
            _diffPaneHost = new Border
            {
                Child = _diffPane,
                BorderThickness = new Thickness(1, 0, 0, 0),
                BorderBrush = SettingsTheme.Divider
            };
            Grid.SetColumn(_diffPaneHost, 2);
            _mainSplit.Children.Add(_diffPaneHost);
            // 卡片左缘外扩（见 ApplyDiffPaneColumns）后盖住拖动槽——分隔条须压在卡片之上才拖得动
            Panel.SetZIndex(_diffSplitter, 1);
            _diffPane.CloseRequested += () => SetDiffPaneOpen(false);
            DiffPane.Register(_diffPane, () => SetDiffPaneOpen(true));

            // 右侧文档面板（契约 v1.1 扩展面，2026-10-15 二稿：用户定稿"会话右侧并排"）：
            // 文档插件的原生 HWND 容器，与 diff 面板同款列机制挂最右列（会话|diff|文档三层
            // 可并存）。左聊天右文档并排——边对话边操作文档。默认开（插件激活即为使用意图）；
            // 页签行"文档"按钮开关。HWND 在 Loaded 后才经桥递给插件（过早取 Handle 会强制
            // 早建句柄，布局期重排有互操作异常风险）。
            if (true)
            {   // 右栏宿主原生化(2026-10-16 用户裁定:不嵌记事本/Excel,ZCode 式——终端/文件/diff 宿主渲染;右栏常驻不依赖文档插件
                _docSplitter = new GridSplitter
                {
                    Width = DocSplitterWidth,
                    ResizeDirection = GridResizeDirection.Columns,
                    ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                    Background = Brushes.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    ShowsPreview = false,
                    Visibility = Visibility.Collapsed   // ApplyDocPaneColumns 开合同步
                };
                Grid.SetColumn(_docSplitter, 1);
                Grid.SetRow(_docSplitter, 1);   // 只内容行(行0 归主标题行)
                _mainAreaGrid.Children.Add(_docSplitter);
                _docSplitter.DragCompleted += (s, e) =>
                {
                    if (_mainAreaGrid.ColumnDefinitions[2].Width.Value > 0)
                    {
                        _docPaneUserWidth = _mainAreaGrid.ColumnDefinitions[2].Width.Value;
                        double slot = MainAreaSlotWidth();
                        if (slot > 0.5) _liveDocRatio = Math.Round(_docPaneUserWidth.Value / slot, 4);   // 窗口缩放按此比例重放
                    }
                    // GridSplitter 拖动会把 Star 列固化成 Pixel（列0）——此后窗口缩放三列总和
                    // 不再适配，溢出即标题行右端出窗、窗口按钮被裁（2026-10-20 实测）。拖完把
                    // 列0 还原 Star：右栏保持用户像素宽，剩余宽由列0 弹性吸收，窗口任意缩放不溢出。
                    // 中栏收起（只右栏）时列0 是 0 像素，还原 Star 会吃掉剩余空间让空壳回弹——跳过。
                    if (_chatPaneOpen)
                        _mainAreaGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                };
                // 拖动帧钳制（2026-10-20 用户四报根因）：GridSplitter 在聊天列撞 MinWidth=420
                // 之后仍继续加宽右栏（列和 1201→1546，探针实测），三列和溢出即右栏卡片出窗。
                // 每帧按 mainArea 可用槽宽把右栏压回上限。
                _docSplitter.AddHandler(Thumb.DragDeltaEvent, new DragDeltaEventHandler((s, e) =>
                {
                    ClampSplitterColumns(_mainAreaGrid, MainAreaSlotWidth(), 2, 0);
                }), true);

                // 右缘把手（布局四期修：居中圆角条+箭头指向面板展开方向；左缘同款已随
                // 2026-11-05 用户裁定删除）
                _docHandle = BuildEdgeHandle("◂", "展开文档面板（Ctrl+D）", () => SetDocPaneOpen(true));
                Grid.SetColumn(_docHandle, 1);
                Grid.SetRow(_docHandle, 1);   // 只内容行
                _mainAreaGrid.Children.Add(_docHandle);

                // 十一期（对齐 ZCode WorkspaceShellLayout 实测结构）：右栏 = 独立圆角浮卡
                // （2026-10-16 布局简化:标题行横贯全宽 tabBorder Span3,窗口按钮恒在主标题行；
                // 2026-10-30 页签行改挂主标题行右段——卡片内不再有页签行，内容顶满）
                _sideContentHost = new Grid();

                _docPaneHost = new Border
                {
                    Child = _sideContentHost,
                    Margin = new Thickness(0, 0, 3, 4),   // 右留位 10→3(2026-10-21 用户:右栏右边框太粗——10px呼吸位+1px边框视觉成粗边)
                    CornerRadius = new CornerRadius(0, 0, 10, 10),
                    BorderThickness = new Thickness(1, 0, 1, 1),
                    BorderBrush = SettingsTheme.Divider,
                    Background = ChatPanelBgBrush()
                };
                Grid.SetColumn(_docPaneHost, 2);
                Grid.SetRow(_docPaneHost, 1);
                Grid.SetRowSpan(_docPaneHost, 1);
                _mainAreaGrid.Children.Add(_docPaneHost);
                // 卡片左缘外扩（见 SyncDocPaneCardChrome）后盖住拖动槽——分隔条须压在卡片之上才拖得动
                Panel.SetZIndex(_docSplitter, 1);

                // 契约 v1.6（2026-11-04「引用到会话」）：SQL 插件右键引用（选中代码/执行计划节点/
                // 整语句计划）→ 会话输入框。插件触发线程不约定（实际为插件 WPF UI 线程，与宿主同
                // 线程）——走 Dispatcher.BeginInvoke 落 UI 线程再注输入框；异常记日志不弹窗
                //（Raise 侧已逐订阅者防御，这里是第二层）。
                WinAgent.Plugins.Abstractions.PluginContractEvents.SessionQuoteRequested += p =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { _inputPanel.QuoteToInput(p.Title, p.Text, p.FilePath); }
                        catch (Exception ex) { AppLogger.Warn("[MainWindow] 会话引用注入失败: " + ex.Message); }
                    }));
                };

                // v1.3 容器化：插件页签订记（加载线程触发）→ UI 线程注册进右栏注册表。
                // 2026-10-24 修：此前误嵌在 DocumentTitleChanged 的 lambda 体内（只有插件首次
                // 上报文档标题才执行）——订阅从未发生、排空从未跑过，即"SQL 页签没出现"根因。
                WinAgent.Core.Plugins.DocumentPluginBridge.SidePanePluginRegistered += (pid, pane) =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { SidePaneRegistry.Register(SidePaneRegistry.WrapPlugin(pid, pane)); }
                        catch (Exception ex) { AppLogger.Warn($"[MainWindow] 插件页签注册失败 {pid}: {ex.Message}"); }
                    }));
                };
                // 竞态排空：激活可能早于上面订阅（后台加载）——留档快照补注册
                foreach (var sp in WinAgent.Core.Plugins.DocumentPluginBridge.GetRegisteredSidePanes())
                {
                    try { SidePaneRegistry.Register(SidePaneRegistry.WrapPlugin(sp.Item1, sp.Item2)); }
                    catch (Exception ex) { AppLogger.Warn($"[MainWindow] 插件页签补注册失败 {sp.Item1}: {ex.Message}"); }
                }

                // 2026-11-06 撤出机制：插件停用（Disable/自动禁用/凭据失配转待确认）→ UI 线关注销
                // 页签入口（＋菜单/空态启动器动态重建经 Changed）＋关闭该插件已打开页签
                //（复用 ✕ 同款善后：最后一个页签关闭 → 右栏收起 + 退出最大化残留）。
                WinAgent.Core.Plugins.DocumentPluginBridge.SidePanePluginUnregistered += pid =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            CloseSideTabsByEntryId("plugin:" + pid);
                            SidePaneRegistry.Unregister("plugin:" + pid);
                        }
                        catch (Exception ex) { AppLogger.Warn($"[MainWindow] 插件页签注销失败 {pid}: {ex.Message}"); }
                    }));
                };

                // 右栏空态启动器(10-16 17:02 用户裁定 ZCode 式,取代 09:32 的"默认收起"裁定):
                // 默认开+空态入口列表,点入口才开页签（2026-11-06 用户裁定删除「独立终端窗口」入口）。
                BuildSideEmptyLauncher();
                _sideContentHost.Children.Add(_sideEmpty);   // 底层常驻:无页签时露出(其余全 Collapsed 自然叠加遮盖)
                SetDocPaneOpen(true);
            }

            // 窗体缩放时保持 侧栏|主区 宽度比例（拖动分隔线后的新比例同样保留）
            _root.SizeChanged += (s, e) =>
            {
                // 拖窗防闪(2026-10-16 用户实测:无 Excel 也闪=宿主 WPF resize 固有——内容宽度
                // 链每帧重排(聊天气泡全列+WinForms 输入面板)。冻结法:拖动帧断开输入面板宽度
                // 绑定并固定当前值(内容静止,只有窗框伸缩),停稳 220ms 恢复绑定一次适配。
                FreezeContentWidthDuringResize();
                GridProportions.NormalizeColumnStars(_root, 0, 2);
                // 右栏开着的窗口缩放：列2（用户像素宽）随窗收窄（2026-10-20；标题行已独立
                // 全宽，此处护的是右栏卡片不出窗）。幂等同 diff 分支。基准宽必须取 root 列2 的
                // ActualWidth——mainArea 自身溢出时其 ActualWidth 会被内部超宽列顶高（探针
                // 实测 762 槽里读出 1135），用它算 cap 永远"不越界"，钳制形同虚设。
                if (_mainAreaGrid != null && _mainAreaGrid.ColumnDefinitions[2].Width.Value > 0)
                {
                    double slotA = _root.ColumnDefinitions[2].ActualWidth;
                    if (slotA <= 0) slotA = Math.Max(0, ActualWidth - _root.ColumnDefinitions[0].ActualWidth - _root.ColumnDefinitions[1].ActualWidth);
                    // 拖动列宽只在…中栏开着时存在：中栏收起（仅右栏）时列1 已归零，再减 DocSplitterWidth
                    // 会让右栏短 6px、贴窗右缘露一条窗口底色带（2026-11-04 用户实录"编辑器和结果区
                    // 的右侧还有那么宽的东西"根因——窗口一 resize 本分支就把铺满宽改小 6px）。
                    double splitW = _chatPaneOpen ? DocSplitterWidth : 0;
                    double capA = Math.Max(320, slotA - splitW - _mainAreaGrid.ColumnDefinitions[0].MinWidth);   // 中栏下限随开合(开=420/收=0)，同 ApplyDocPaneColumns
                    if (_mainAreaGrid.ColumnDefinitions[2].Width.Value > capA + 1)
                    {
                        _mainAreaGrid.ColumnDefinitions[2].Width = new GridLength(capA, GridUnitType.Pixel);
                        if (_docPaneUserWidth.HasValue) _docPaneUserWidth = capA;   // 用户宽同步收窄，重开不回放越界宽
                    }
                    // 只右栏（主区列0=0 像素，无弹性列可吸收窗口变宽）：右栏像素列跟随铺满，
                    // 否则最大化/拉宽后右栏右侧留空带（2026-10-21 用户实测）。回中栏模式时
                    // ApplyDocPaneColumns 仍按用户宽/公式宽恢复，铺满值不污染。
                    if (_mainAreaGrid.ColumnDefinitions[0].Width.Value <= 0)
                    {
                        double fillA = Math.Max(320, slotA - splitW);
                        if (Math.Abs(_mainAreaGrid.ColumnDefinitions[2].Width.Value - fillA) > 1)
                        {
                            _mainAreaGrid.ColumnDefinitions[2].Width = new GridLength(fillA, GridUnitType.Pixel);
                        }
                    }
                }
                // 面板开着的窗口缩放：宽度重新钳制（幂等——算出的宽与当前一致则不动，
                // 防布局期 ActualWidth 滞后造成的宽度振荡环路；风暴实测 455 次重建）。
                // 拖动过的面板宽是用户意图：只在越界（窄窗）时收窄，不回公式宽。
                if (_mainSplit != null && _mainSplit.ColumnDefinitions[2].Width.Value > 0)
                {
                    double mainW2 = _mainAreaGrid.ColumnDefinitions[0].ActualWidth > 0 ? _mainAreaGrid.ColumnDefinitions[0].ActualWidth : Math.Max(0, ActualWidth - _root.ColumnDefinitions[0].ActualWidth - 5);
                    double avail2 = mainW2 - DiffSplitterWidth - 420;
                    double w2 = _diffPaneUserWidth ?? Math.Min(ActualWidth * 0.45, Math.Max(280, avail2));
                    w2 = Math.Min(w2, Math.Max(240, mainW2 - DiffSplitterWidth - 420));   // 兜底对齐会话列 MinWidth=420（旧 240 会直接溢出出窗）
                    if (Math.Abs(w2 - _mainSplit.ColumnDefinitions[2].Width.Value) > 1)
                        SetDiffPaneOpen(true);
                }
                // 最大化/还原/拉窗都按当前栏宽比例等比重放（2026-11-04 用户需求「点击最大化
                // 按钮后，应该保存比例」）：放在既有钳制之后——窄窗钳制可能先把用户宽改小，
                // 这里再按新槽宽算回比例宽，窗口变回来时栏宽原样回位、落盘比例不被压扁。
                ApplyLayoutRatiosForWindowResize();
            };

            _inputPanel.SendSubmitted += (text, attachments) => StartTurn(text, attachments);
            // checkpoint Diff/回滚入口（P0）：轨迹页轮详情「查看本轮改动」→ DiffWindow
            TraceView.OpenTurnDiffRequested = OpenTurnDiff;
            // todo_write 清单块（P2）：worker 线程回调 → UI 线程刷新块（参数恒为副本）
            // 多会话并发 C 阶段：todo 块路由到所属会话自己的宿主（隐藏宿主也照常更新，切回即见）
            TodoTools.Changed += (convId, items) => UiMarshal(() => { if (_hostByConv.TryGetValue(convId, out var h)) h.UpdateTodoBlock(items); });
            // MCP 后台初始化（P3）：注册表就绪后下一个新轮可见；完成提示走系统气泡
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    WinAgent.Services.Mcp.McpRegistry.InitializeAsync(_cfg.McpServers);
                    var tools = WinAgent.Services.Mcp.McpRegistry.ToolCount;
                    var servers = WinAgent.Services.Mcp.McpRegistry.ServerCount;
                    if (tools > 0)
                        UiMarshal(() => _host.AddMessage(new MessageItem
                        {
                            Role = MessageRole.System,
                            RawMarkdown = "已接入 " + tools + " 个 MCP 工具（" + servers + " 个服务器）。自下一轮对话可用；非受信服务器每次调用都会请求确认。",
                            Timestamp = DateTime.Now,
                        }));
                }
                catch (Exception ex) { AppLogger.Warn("[Mcp] init error: " + ex.Message); }
            });
            _inputPanel.StopRequested += () => { try { TurnFor(_convId)?.Cts.Cancel(); } catch { } };
            _inputPanel.ModelMenuRequested += ShowModelMenu;
            // 权限模式（dsh 同款）：工具栏药丸显示当前模式，点击弹三选一菜单
            _inputPanel.PermissionMenuRequested += OpenPermModeMenu;
            // 左栏入口（左栏收起时）：composer 工具栏「左栏」键 → 工作区/会话浮层
            _inputPanel.SidebarMenuRequested += ToggleSidebarFlyout;
            _inputPanel.SetPermissionLabel(PermModeLabel(_cfg.Agent.PermissionMode));
            _inputPanel.SetPermissionModeVisual(_cfg.Agent.PermissionMode);   // 药丸强调色随模式
            // composer 上下文（2026-10-05 ZCode 式 + 引用 / @ 补全 / 技能）：
            // 项目目录 = @ 文件索引根与文件对话框初目录；弹窗宿主 = 主窗句柄（与模型/权限菜单同源）。
            _inputPanel.SetHostContext(_activeProject, () => this.GetIWin32Window());

            // dsh 语义（不再有 ListBox 选中件）：
            //   工作区行点击 = 只折叠/展开（不激活、不打开任何东西）
            //   工作区行 ＋   = 在该工作区新建会话（并切为激活工作区）
            //   会话行点击   = 打开该会话（打开即把其工作区设为激活）
            //   溢出行点击   = 展开其余 N 个会话 / 收起
            // 行控件事件在 RebuildRowControls 里挂。

            ConfigStore.Saved += OnConfigSaved;
            Closed += (s, e) =>
            {
                _isClosed = true;
                ConfigStore.Saved -= OnConfigSaved;
                // 关窗取消全部在跑轮（多会话并发：注册表里每个 turn 都发取消）
                try { lock (_turnsGate) foreach (var t in _activeTurns.Values) t.Cts.Cancel(); } catch { }
                BgTools.KillAll();   // 后台进程收尾：杀残留 shell 进程树（P4）
                _terminalPane?.Shutdown();   // 右栏终端善后(2026-10-16)
            SidePaneRegistry.ShutdownAll();   // 容器化：注册表全量善后（内置项幂等+插件 OnPaneClosed/Dispose）
                WinAgent.Core.Plugins.DocumentPluginBridge.ShutdownAll();   // 文档插件收尾：DetachPanel+Shutdown（还原嵌窗/杀外部文档进程/摘钩子/看门狗）
                WinAgent.Services.Mcp.McpRegistry.Dispose();   // MCP stdio 子进程清理
                DiffPane.Unregister();
            };

            ApplyTheme();
            RefreshProjects();
            UpdateTitle();
            Loaded += (s, e) => { _inputPanel.FocusInput();
                ClampWindowToWorkArea();   // 启动钳回工作区（2026-11-08：本次实测窗口从屏左缘外 -18 DIP 起步）
                UpdateWindowFrame();
                EdgeLog("SESSION-OPEN exe=" + System.Reflection.Assembly.GetEntryAssembly()?.Location); };
            // 面板开合快捷键兜底（布局四期修）：Ctrl+B 侧栏 / Ctrl+D 文档面板（VS Code 惯例）。
            // 注：输入面板是 WinForms 子 HWND，聚焦时 WPF PreviewKeyDown 收不到——非输入态可用，
            // 侧栏的可见入口是 composer 左栏键与节头 ☰。
            PreviewKeyDown += (s, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                if (e.Key == Key.B) { SetSidebarOpen(!_sidebarOpen); e.Handled = true; }
                else if (e.Key == Key.D && _docPaneHost != null) { SetDocPaneOpen(!_docPaneOpen); e.Handled = true; }
            };
            // 栏位布局恢复/落盘（2026-11-04 用户需求：关掉再开仍是对应的分栏模式与栏宽比例）。
            // 只挂在真实 GUI 窗上——探针/自检窗构造 MainWindow 时 persistLayout=false，
            // 既不套用用户存档（保证断言确定性），也不会把探针几何写回用户 config.json。
            if (_persistLayout)
            {
                Loaded += (s, e) => RestoreSavedLayout();
                Closing += (s, e) =>
                {
                    try { SaveLayoutState(); }
                    catch (Exception ex) { AppLogger.Warn("[layout] 保存栏位布局失败: " + ex.Message); }
                };
            }
            // 2026-10-16 右栏原生化:不再向插件分发面板 HWND(doctest 等降级纯工具型)
        }

        // ── GUI 自检（--guitest）：确定性驱动同一条发送/设置路径（UIA 在受限会话不可靠） ──
        internal volatile bool GuiTestTurnDone;
        internal bool GuiTestTurnDoneField => GuiTestTurnDone;
        internal void GuiTestSend(string text) => StartTurn(text);

        // ── 权限卡模态自检（--permtest，2026-10-04 层序修复固化）：弹出→读数→程序化点拒绝→读恢复 ──

        /// <summary>permtest：弹出真实权限卡（不等待结果、不调 LLM；拒绝即收场、无副作用）。
        /// 参数带引号以覆盖预览去转义断言（esc=clean）。</summary>
        internal void GuiTestShowPermission()
            => _ = AskPermission("run_command", "{\"command\":\"echo \\\"permtest 'hi'\\\"\"}", "权限卡模态自检", "执行写入操作");

        /// <summary>permtest：读权限卡与输入区的层叠/宽度/对齐数值（UI 线程采样，物理 px）。
        /// layer/inputWrap=可见性（Hidden=模态中，占位保留）；cardW/hostW/dW=弹窗与输入宿主宽及差；
        /// dx=弹窗与输入卡水平中心差；dy=弹窗底边与输入卡底边差（底对齐回归门）；
        /// deny=「拒绝」选项行可见性（ZCode 式列表 2026-10-12：旧版按按钮文案找，现按选项表断言）。</summary>
        internal string GuiTestPermissionLayoutRead()
        {
            string r = "";
            UiMarshal(() =>
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("layer=").Append(_permissionLayer.Visibility);
                sb.Append(" inputWrap=").Append(_inputWrapBorder.Visibility);
                var card = _permPopupCard;   // 内容卡本体（2026-10-12 阴影拆成兄弟层后，宿主首子不再是卡）
                if (card == null) { r = sb.Append(" card=missing").ToString(); return; }
                sb.Append(" cardW=").Append(card.ActualWidth.ToString("0.#"));
                sb.Append(" hostW=").Append(_inputHost.ActualWidth.ToString("0.#"));
                sb.Append(" dW=").Append(Math.Abs(card.ActualWidth - _inputHost.ActualWidth).ToString("0.#"));
                var cardCenter = card.PointToScreen(new Point(card.ActualWidth / 2, card.ActualHeight / 2));
                var sc = _inputPanel.GetInputCardScreenBounds();
                sb.Append(" dx=").Append(Math.Abs(cardCenter.X - (sc.Left + sc.Width / 2.0)).ToString("0.#"));
                var cardBottom = card.PointToScreen(new Point(0, card.ActualHeight));
                sb.Append(" dy=").Append(Math.Abs(cardBottom.Y - sc.Bottom).ToString("0.#"));
                var denyOpt = _permPopupOptions == null ? null
                    : _permPopupOptions.FirstOrDefault(o => o.Result == PermissionPromptResult.Deny);
                sb.Append(" deny=").Append(denyOpt == null ? "missing" : (denyOpt.Row.IsVisible ? "visible" : "hidden"));
                var preview = GuiTestFindTextBox(card);
                sb.Append(" esc=").Append(preview == null ? "missing"
                    : (preview.Text.Contains("\\u0022") || preview.Text.Contains("\\u0027") ? "escaped" : "clean"));
                r = sb.ToString();
            });
            return r;
        }

        /// <summary>permtest：程序化选中「拒绝」并确认，回读收场状态（层收起、输入区恢复）。</summary>
        internal string GuiTestDismissPermission()
        {
            string r = "";
            UiMarshal(() =>
            {
                var denyIdx = _permPopupOptions == null ? -1
                    : _permPopupOptions.FindIndex(o => o.Result == PermissionPromptResult.Deny);
                if (denyIdx >= 0)
                {
                    _permPopupSelect?.Invoke(denyIdx);   // 选中「拒绝」选项
                    _permPopupConfirm?.Invoke();         // 确认（Finish 收场 + 置空钩子）
                }
                r = "layer=" + _permissionLayer.Visibility + " inputWrap=" + _inputWrapBorder.Visibility;
            });
            return r;
        }

        private static System.Windows.Controls.TextBox GuiTestFindTextBox(System.Windows.DependencyObject root)
        {
            if (root is System.Windows.Controls.TextBox t) return t;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var f = GuiTestFindTextBox(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
                if (f != null) return f;
            }
            return null;
        }

        /// <summary>GuiTest：程序化复现"开 diff 面板 → 切换会话"的用户流（2026-10-03 七轮
        /// 排查会话内容打不开）。返回视觉状态数值：host 可见性/宽度、输入宿主宽度、消息数、
        /// 面板列宽、当前页签——用于定位"状态机成功但界面不显示"的层。</summary>
        internal string GuiTestSessionSwitchWithPane()
        {
            try
            {
                // 用户流精确复刻（八轮）：PhaseA 已装载带消息的前置会话，此处从"工具卡"
                // 语境开 diff 面板，然后切到另一个会话；PhaseC 走可视树数实际渲染的消息视图
                DiffPane.TryOpenFree("guitest 面板复现", LineDiff.Compute("a\nb", "a\nX"), null);
                long current = _convId ?? -1;
                long? target = _guiTestForceSwitchId;
                _guiTestForceSwitchId = null;
                if (target == null)
                    foreach (var h in ConversationStore.ListConversations(_activeProject))
                        if (h.Id != current && h.MessageCount <= 3) { target = h.Id; break; }   // 用户空白形态：短会话
                if (!target.HasValue)
                    foreach (var h in ConversationStore.ListConversations(_activeProject))
                        if (h.Id != current) { target = h.Id; break; }
                if (target.HasValue) LoadConversation(target.Value);
                // 3) 布局收敛后读视觉状态：Background 优先级调度（首版 WaitOne 阻塞同线程
                // 自死锁——本方法在 UI 线程调用，回调排同一线程），结果落字段供延时后取
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)(() =>
                {
                    try
                    {
                        var viewer = _host.GetType().GetProperty("Messages")?.GetValue(_host) as System.Collections.ICollection;
                        // 可视树探测：ChatMessageView 实际渲染数（宽>10 且高>0 才算可见）
                        int views = 0, viewsVisible = 0;
                        Action<System.Windows.DependencyObject> walker = null;
                        walker = el =>
                        {
                            if (el is WinAgent.ChatWpf.UI.ChatMessageView cmv)
                            {
                                views++;
                                if (cmv.ActualWidth > 10 && cmv.ActualHeight > 0) viewsVisible++;
                            }
                            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(el); i++)
                                walker(System.Windows.Media.VisualTreeHelper.GetChild(el, i));
                        };
                        walker(_host);
                        _guiTestPaneSwitchState = "hostVis=" + _host.Visibility +
                                ";hostW=" + (int)_host.ActualWidth +
                                ";inputW=" + (int)(_inputHost?.ActualWidth ?? -1) +
                                ";msgs=" + (viewer?.Count ?? -1) +
                                ";views=" + views + "/vis" + viewsVisible +
                                ";paneW=" + (int)(_mainSplit?.ColumnDefinitions[2].Width.Value ?? -1) +
                                ";chatTab=" + _onChatTab +
                                ";convId=" + _convId;
                    }
                    catch (Exception ex) { _guiTestPaneSwitchState = "ex " + ex.Message; }
                }));
                return "scheduled";
            }
            catch (Exception ex) { return "ex " + ex.Message; }
        }

        internal volatile string _guiTestPaneSwitchState = "(pending)";
        internal long? _guiTestForceSwitchId;

        /// <summary>GuiTest：最大化/还原窗口（空白复现前置条件——用户实测仅最大化触发）。</summary>
        internal void GuiTestSetMaximized(bool max)
        {
            WindowState = max ? WindowState.Maximized : WindowState.Normal;
        }

        /// <summary>GuiTest：关面板（等价点 ✕）。</summary>
        internal void GuiTestClosePane() => SetDiffPaneOpen(false);


        /// <summary>GuiTest：即时读取聊天布局（ext/off/像素）——空白判定的直读口。</summary>
        internal string GuiTestPaneLayoutRead()
        {
            try
            {
                var sv = FindVisualChild<System.Windows.Controls.ScrollViewer>(_host);
                int nb = -1;
                try
                {
                    var w = Math.Max(1, (int)_host.ActualWidth);
                    var h = Math.Max(1, (int)Math.Min(_host.ActualHeight, 2000));
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(_host);
                    var px = new byte[w * h * 4];
                    rtb.CopyPixels(px, w * 4, 0);
                    nb = 0;
                    for (int i = 0; i < px.Length; i += 4)
                    {
                        var a = px[i + 3];
                        if (a < 8) { nb++; continue; }
                        var v = px[i] + px[i + 1] + px[i + 2];
                        if (v < 700 || v > 788) nb++;
                    }
                }
                catch { }
                var msgs = _host.Messages?.Count ?? -1;
                return $"msgs={msgs} hostW={(int)_host.ActualWidth} ext={(int)(sv?.ExtentHeight ?? -1)} off={(int)(sv?.VerticalOffset ?? -1)} vp={(int)(sv?.ViewportHeight ?? -1)} pixelNonBg={nb} paneW={(int)(_mainSplit?.ColumnDefinitions[2].Width.Value ?? -1)}";
            }
            catch (Exception ex) { return "ex " + ex.Message; }
        }

        private static void CollectVisualChildren<T>(System.Windows.DependencyObject root, List<T> sink) where T : System.Windows.DependencyObject
        {
            if (root == null) return;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is T t) sink.Add(t);
                CollectVisualChildren(c, sink);
            }
        }

        private static T FindVisualChild<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
        {
            if (root == null) return null;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is T t) return t;
                var r = FindVisualChild<T>(c);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>PhaseA：先装载一个有消息的会话（复刻用户"正看着带工具卡的对话"前置态）。</summary>
        internal string GuiTestPanePhaseA(long? forceId = null)
        {
            long? target = forceId;
            if (target == null)
                foreach (var h in ConversationStore.ListConversations(_activeProject))
                    if (h.MessageCount >= 6) { target = h.Id; break; }
            if (!target.HasValue)
                foreach (var h in ConversationStore.ListConversations(_activeProject))
                    if (h.MessageCount >= 2) { target = h.Id; break; }
            if (!target.HasValue) return "no-session-with-messages";
            LoadConversation(target.Value);
            return "loaded " + target.Value;
        }

        // ── Diff/回滚 GUI 自检（P0 遗留项，2026-10-03 补）：夹具走临时目录
        //    （RootOverride 重定向，自检后还原+清理），不污染真实快照库。──
        internal CheckpointStore.Manifest _guiTestManifest;
        internal DiffWindow _guiTestDiffWin;
        private string _guiTestFile;

        internal string GuiTestPrepareCheckpoint()
        {
            var fx = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "winagent-guitest-diff");
            try { System.IO.Directory.Delete(fx, true); } catch { }
            System.IO.Directory.CreateDirectory(fx);
            CheckpointStore.RootOverride = System.IO.Path.Combine(fx, "checkpoints");
            _guiTestFile = System.IO.Path.Combine(fx, "work", "guitest.txt");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_guiTestFile));
            System.IO.File.WriteAllText(_guiTestFile, "a\nb\nc\nd\ne\nf\ng\n");
            CheckpointStore.BeginTurn(990100, "guitest diff turn");
            CheckpointStore.SnapshotFile(_guiTestFile);
            System.IO.File.WriteAllText(_guiTestFile, "a\nb\nX\nd\ne\nf\nY\n");
            CheckpointStore.EndTurn(990100);
            _guiTestManifest = CheckpointStore.FindTurn(990100, 1, "guitest diff turn");
            return _guiTestManifest != null ? "prepared files=" + _guiTestManifest.Files.Count : "prepared manifest=null";
        }

        internal string GuiTestOpenDiff()
        {
            if (_guiTestManifest == null) return "files=-1";
            // 右侧栏面板路径（ZCode 对齐，2026-10-03）：真实 ShowManifest + 断言口
            var shown = DiffPane.TryShowManifest(_guiTestManifest, null);
            if (!shown) return "files=-1;no-pane-host";
            SetDiffPaneOpen(true);
            var counts = "files=" + _diffPane.InternalFileCount +
                   ";added=" + _diffPane.InternalAddedLines +
                   ";removed=" + _diffPane.InternalRemovedLines +
                   ";hunks=" + _diffPane.InternalHunkCount;
            // 自由 diff 入口自动开栏（用户实测踩中的坑：TryOpenFree 曾只加载内容无人开栏）。
            // 探针后恢复 manifest 态并收栏——GuiTestRollback 依赖面板处于 manifest 模式。
            SetDiffPaneOpen(false);
            var freeOk = DiffPane.TryOpenFree("guitest 自由模式", LineDiff.Compute("a\nb", "a\nX"), null);
            var colW = _mainSplit.ColumnDefinitions[2].Width.Value;
            DiffPane.TryShowManifest(_guiTestManifest, null);
            SetDiffPaneOpen(false);
            return counts + ";free-open=" + (freeOk && colW > 10).ToString().ToLower();
        }

        internal string GuiTestRollback()
        {
            if (_diffPane == null) return "restored=-1";
            // 轮末后再改一笔制造 dirty（脏检查链路 GUI 侧覆盖），forceDirty 全选恢复
            System.IO.File.AppendAllText(_guiTestFile, "dirty-after-end\n");
            var results = _diffPane.InternalRollbackAll();
            var restored = results.Count(r => r.Restored);
            var bytesOk = System.IO.File.Exists(_guiTestFile) &&
                          System.IO.File.ReadAllText(_guiTestFile) == "a\nb\nc\nd\ne\nf\ng\n";
            SetDiffPaneOpen(false);
            CheckpointStore.RootOverride = null;
            try { System.IO.Directory.Delete(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "winagent-guitest-diff"), true); } catch { }
            return "restored=" + restored + (bytesOk ? ";bytes-ok" : ";bytes-MISMATCH");
        }

        /// <summary>--snap 消费：按标题片段加载侧栏里的会话（titleMatch 为空取第一个会话行）。</summary>
        internal bool GuiTestLoadByTitle(string titleMatch)
        {
            var row = _rows.FirstOrDefault(r => r.Kind == RowKind.Session && !r.Blank
                && (string.IsNullOrEmpty(titleMatch) || (r.Title ?? "").IndexOf(titleMatch, StringComparison.OrdinalIgnoreCase) >= 0));
            if (row == null) return false;
            SetActiveProject(row.Dir);
            LoadConversation(row.SessionId);
            return true;
        }

        /// <summary>--snap(trace) 消费：切到轨迹页签并驱动一次真实跳转（选中最后一步），
        /// 渲染整窗 PNG 供人工核对虚拟化右栏与跳转定位。</summary>
        internal void GuiTestShowTrace() => SwitchTab(false);
        internal void GuiTestShowChat() => SwitchTab(true);

        /// <summary>GuiTest：轨迹摘要→详情联动探针（合成步骤流，断言右栏定位收敛）。</summary>
        internal string GuiTestTraceJumpProbe() => _traceView.GuiTestTraceJumpProbe();
        internal string GuiTestSubAgentTraceProbe() => _traceView.GuiTestSubAgentTraceProbe();

        /// <summary>GuiTest：轨迹换肤探针（暗→亮刷两轮断言无旧主题画刷残留，结束恢复）。</summary>
        internal string GuiTestTraceThemeProbe() => _traceView.GuiTestTraceThemeProbe(SettingsTheme.IsDark);

        internal void GuiTestJumpLastTraceStep() => _traceView.GuiTestSelectLast();

        /// <summary>--sidebartest 消费：侧栏折叠/展开自检。驱动的是真实行控件事件（RaiseEvent 走
        /// WorkspaceRowControl/SessionRowControl/OverflowRowControl 的 MouseLeftButtonUp，与鼠标点击同一条路），
        /// 核对 dsh 口径：默认展开且只列 5 条 → 点工作区行只折叠（不换激活工作区）→ 再点回 5 条 →
        /// 「展开其余 N 个会话」全列 → 「收起」回 5 条；外加 hover 动作显隐与图标配色。
        /// 返回逐行 [PASS]/[FAIL] 报告（末行 RESULT=PASS|FAIL）。</summary>
        internal string GuiTestSidebarToggle()
        {
            var sb = new System.Text.StringBuilder();
            bool allOk = true;
            Action<string, bool, string> check = (label, ok, detail) =>
            {
                if (!ok) allOk = false;
                sb.AppendLine((ok ? "[PASS] " : "[FAIL] ") + label + "  " + detail);
            };

            string dir = _activeProject;
            var wsRow = FindWorkspaceRow(dir);
            if (wsRow == null)
                return "[FAIL] 激活工作区行不存在: " + dir + Environment.NewLine + "RESULT=FAIL";

            int s0 = NonBlankSessionRowsOf(dir).Count;
            int blanks = SessionRowsOf(dir).Count - s0;
            var overflow0 = FindOverflowRow(dir);
            int hidden0 = HiddenCountOf(overflow0);
            sb.AppendLine("dir=" + dir + " initial: sessions=" + s0 + " blank=" + blanks + " hidden=" + hidden0
                + " overflow=" + (overflow0 == null ? "-" : overflow0.Text)
                + " folder=" + (ReferenceEquals(wsRow.FolderColor, SidebarPalette.Business) ? "accent" : "tertiary"));
            check("默认展开且只列 " + SessionPageSize + " 条",
                s0 == SessionPageSize || hidden0 == 0, "sessions=" + s0 + " hidden=" + hidden0);
            // 2026-10-05 用户定稿：草稿期不再显示空白「新会话」占位行——任何状态下 blank 恒为 0。
            check("无空白「新会话」占位行（落库后才出现）", blanks == 0,
                "_convId=" + (_convId?.ToString() ?? "null") + " blank=" + blanks);
            check("展开时文件夹图标=强调色", ReferenceEquals(wsRow.FolderColor, SidebarPalette.Business), "");

            // hover：文件夹图标常驻，只多出 ＋ 与底色；离开恢复
            check("默认不显示行内动作（＋）", !wsRow.ActionsVisible, "actions=" + wsRow.ActionsVisible);
            wsRow.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
            check("hover 时文件夹图标常驻（不换三角）", wsRow.FolderVisible, "folder=" + wsRow.FolderVisible);
            check("hover 时 ＋ 出现", wsRow.ActionsVisible, "actions=" + wsRow.ActionsVisible);
            wsRow.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
            check("离开 hover 文件夹仍在", wsRow.FolderVisible, "");
            check("离开 hover 收起 ＋", !wsRow.ActionsVisible, "actions=" + wsRow.ActionsVisible);

            // 1) 点工作区行 = 折叠（只折叠，不改变激活工作区、不打开会话）
            ClickRow(wsRow);
            check("点文件夹 → 折叠", SessionRowsOf(dir).Count == 0 && FindOverflowRow(dir) == null,
                "sessions=" + SessionRowsOf(dir).Count + " overflow=" + (FindOverflowRow(dir) == null ? "-" : "有"));
            check("折叠不改激活工作区", string.Equals(_activeProject, dir, StringComparison.OrdinalIgnoreCase), _activeProject);
            var wsCollapsed = FindWorkspaceRow(dir);
            check("折叠时文件夹图标=三级灰", ReferenceEquals(wsCollapsed.FolderColor, SidebarPalette.LabelTertiary), "");

            // 2) 再点 = 展开，且回到默认列出量（不是记住上次的全列）
            ClickRow(wsCollapsed);
            check("再点文件夹 → 展开回默认列出量", NonBlankSessionRowsOf(dir).Count == s0,
                "sessions=" + NonBlankSessionRowsOf(dir).Count + " expect=" + s0);
            check("展开后仍是「展开其余」", (FindOverflowRow(dir)?.Text ?? "展开其余").StartsWith("展开其余"),
                "overflow=" + (FindOverflowRow(dir)?.Text ?? "-"));

            int total = s0 + hidden0;
            if (total > SessionPageSize)
            {
                var ov = FindOverflowRow(dir);
                check("溢出行文案 = 展开其余 N 个会话",
                    ov != null && ov.Text == "展开其余 " + hidden0 + " 个会话", "text=" + (ov?.Text ?? "-"));

                ClickRow(ov);
                check("点「展开其余」→ 全列", NonBlankSessionRowsOf(dir).Count == total,
                    "sessions=" + NonBlankSessionRowsOf(dir).Count + " total=" + total);
                check("全列时该行变「收起」", (FindOverflowRow(dir)?.Text ?? "-") == "收起",
                    "overflow=" + (FindOverflowRow(dir)?.Text ?? "-"));

                ClickRow(FindOverflowRow(dir));
                check("点「收起」→ 回默认列出量", NonBlankSessionRowsOf(dir).Count == s0,
                    "sessions=" + NonBlankSessionRowsOf(dir).Count + " expect=" + s0);
            }
            else
            {
                sb.AppendLine("[SKIP] 会话数未超过 " + SessionPageSize + "，无溢出控制行可测");
            }

            // 3) 点会话行 = 打开该会话（用户口径「点击会话就打开」）
            var sessionRows = NonBlankSessionRowsOf(dir);
            if (sessionRows.Count > 0)
            {
                long targetId = sessionRows[0].SessionId;
                ClickRow(sessionRows[0]);
                check("点会话行 → 打开该会话", _convId == targetId,
                    "_convId=" + (_convId.HasValue ? _convId.Value.ToString() : "null") + " expect=" + targetId);
                check("打开后空白「新会话」行消失",
                    SessionRowsOf(dir).Count == NonBlankSessionRowsOf(dir).Count,
                    "all=" + SessionRowsOf(dir).Count + " nonBlank=" + NonBlankSessionRowsOf(dir).Count);
                var hit = NonBlankSessionRowsOf(dir).FirstOrDefault(r => r.SessionId == targetId);
                check("打开后该行标记为当前", hit != null && hit.IsSelected, "");
            }

            // 4) 工作区行 ＋ = 新建空白会话；且 ＋ 不触发行折叠（dsh stopPropagation）
            var wsForPlus = FindWorkspaceRow(dir);
            if (wsForPlus != null)
            {
                int before = NonBlankSessionRowsOf(dir).Count;
                wsForPlus.RaiseNewSessionClick();
                check("点 ＋ → 新建空白会话（回到未落库状态）", _convId == null,
                    "_convId=" + (_convId.HasValue ? _convId.Value.ToString() : "null"));
                check("＋ 不触发行折叠", NonBlankSessionRowsOf(dir).Count == before,
                    "sessions=" + NonBlankSessionRowsOf(dir).Count + " expect=" + before);
            }

            // 5) 视图选项（菜单构建 + 单列表）与搜索（平铺结果 / 无命中空态 / 收起）
            string g0 = _groupBy, o0 = _orderBy;
            try
            {
                OpenViewMenu();
                check("视图选项菜单可构建", _viewMenu != null, "");
                if (_viewMenu != null) _viewMenu.IsOpen = false;

                _groupBy = "flat";
                _cfg.SidebarGroupBy = "flat";
                RefreshProjectsSync();
                int flatRows = CountRows<SessionRowControl>();
                check("单列表：无工作区行，所有工作区会话平铺成一条列表",
                    FindWorkspaceRow(dir) == null && flatRows > SessionPageSize,
                    "workspaceRows=" + (FindWorkspaceRow(dir) == null ? 0 : 1) + " rows=" + flatRows);

                _groupBy = "workspace";
                _cfg.SidebarGroupBy = "workspace";
                RefreshProjectsSync();

                OpenSearch();
                check("搜索行展开", _searchRow != null && _searchRow.Visibility == Visibility.Visible, "");
                _searchBox.Text = "GUI";
                RefreshProjectsSync();
                int hits = CountRows<SessionRowControl>();
                check("搜索：换成平铺结果（无工作区行）", FindWorkspaceRow(dir) == null, "");
                check("搜索：命中上限 " + SearchResultLimit + " 条",
                    hits <= SearchResultLimit, "hits=" + hits);
                var notices = RowsOfType<EmptyRowControl>();
                check("搜索：超上限给提示行",
                    hits < SearchResultLimit || (notices.Count == 1 && notices[0].Text.StartsWith("仅显示前")),
                    "hits=" + hits + " notice=" + (notices.Count == 1 ? notices[0].Text : "-"));

                _searchBox.Text = "zzz-不可能命中的查询";
                RefreshProjectsSync();
                var empties = RowsOfType<EmptyRowControl>();
                check("搜索：无命中 → 「无匹配会话」空态",
                    CountRows<SessionRowControl>() == 0 && empties.Count == 1 && empties[0].Text == "无匹配会话",
                    "empty=" + (empties.Count == 1 ? empties[0].Text : "-"));

                CloseSearch();
                check("收起搜索 → 回到分组浏览",
                    FindWorkspaceRow(dir) != null && _searchRow.Visibility == Visibility.Collapsed,
                    "searchRow=" + _searchRow.Visibility);
            }
            finally
            {
                _groupBy = g0;
                _orderBy = o0;
                _cfg.SidebarGroupBy = g0;
                _cfg.SidebarOrderBy = o0;
                _cfg.Save();
                RefreshProjectsSync();
            }

            // 6) 图标不被裁切：每个 glyph 的墨迹（几何 bounds 经 RenderTransform）都必须落在自己的
            //    Width×Height 框内。SVG 的 width<viewBox 是**缩放**，WPF Stretch=None 却是裁剪——
            //    这条断言就是那次「图标被文字挡住」事故的哨兵。
            int glyphs = 0, clipped = 0;
            string worst = null;
            foreach (var path in Descendants<System.Windows.Shapes.Path>(_sidebar))
            {
                if (path.Data == null || path.Width <= 0 || path.Height <= 0) continue;
                glyphs++;
                var b = path.Data.Bounds;
                // 生效矩阵要把 RenderTransformOrigin 折进去（WPF 的组合是 T(-o)·R·T(+o)）
                var m = Matrix.Identity;
                var rt = path.RenderTransform;
                if (rt != null)
                {
                    double ox = path.RenderTransformOrigin.X, oy = path.RenderTransformOrigin.Y;
                    if (ox != 0 || oy != 0)
                    {
                        m.Translate(-ox * path.Width, -oy * path.Height);
                        m.Append(rt.Value);
                        m.Translate(ox * path.Width, oy * path.Height);
                    }
                    else
                    {
                        m = rt.Value;
                    }
                }
                var corners = new[] { b.TopLeft, b.TopRight, b.BottomLeft, b.BottomRight };
                bool bad = false;
                foreach (var pt in corners)
                {
                    var q = m.Transform(pt);
                    if (q.X < -0.6 || q.Y < -0.6 || q.X > path.Width + 0.6 || q.Y > path.Height + 0.6) { bad = true; break; }
                }
                if (bad)
                {
                    clipped++;
                    if (worst == null)
                        worst = "box=" + path.Width + "x" + path.Height + " ink=" + b.ToString();
                }
            }
            check("图标墨迹不越出自身框（无裁切）", clipped == 0,
                "glyphs=" + glyphs + " clipped=" + clipped + (worst == null ? "" : "  " + worst));

            sb.AppendLine(allOk ? "RESULT=PASS" : "RESULT=FAIL");
            return sb.ToString();
        }

        private WorkspaceRowControl FindWorkspaceRow(string dir)
        {
            if (_listHost == null) return null;
            foreach (var child in _listHost.Children)
            {
                var row = child as WorkspaceRowControl;
                if (row != null && string.Equals(row.Dir, dir, StringComparison.OrdinalIgnoreCase)) return row;
            }
            return null;
        }

        private List<SessionRowControl> SessionRowsOf(string dir)
        {
            var list = new List<SessionRowControl>();
            if (_listHost == null) return list;
            foreach (var child in _listHost.Children)
            {
                var row = child as SessionRowControl;
                if (row != null && string.Equals(row.Dir, dir, StringComparison.OrdinalIgnoreCase)) list.Add(row);
            }
            return list;
        }

        /// <summary>非空白会话行（dsh：空白「新会话」行不占 5 条额度）。</summary>
        private List<SessionRowControl> NonBlankSessionRowsOf(string dir)
        {
            var list = new List<SessionRowControl>();
            foreach (var row in SessionRowsOf(dir))
                if (!row.IsBlank) list.Add(row);
            return list;
        }

        private OverflowRowControl FindOverflowRow(string dir)
        {
            if (_listHost == null) return null;
            foreach (var child in _listHost.Children)
            {
                var row = child as OverflowRowControl;
                if (row != null && string.Equals(row.Dir, dir, StringComparison.OrdinalIgnoreCase)) return row;
            }
            return null;
        }

        private static int HiddenCountOf(OverflowRowControl row)
        {
            if (row == null) return 0;
            var text = row.Text ?? "";
            if (!text.StartsWith("展开其余")) return 0;
            var digits = new string(text.Where(char.IsDigit).ToArray());
            int n;
            return int.TryParse(digits, out n) ? n : 0;
        }

        /// <summary>模拟一次鼠标左键抬起（走控件自身的 routed 事件 → 与真实点击同一条 handler）。</summary>
        private static void ClickRow(UIElement row)
        {
            if (row == null) return;
            row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
        }

        private int CountRows<T>() where T : UIElement
        {
            int n = 0;
            if (_listHost == null) return 0;
            foreach (var child in _listHost.Children) if (child is T) n++;
            return n;
        }

        private List<T> RowsOfType<T>() where T : UIElement
        {
            var list = new List<T>();
            if (_listHost == null) return list;
            foreach (var child in _listHost.Children)
            {
                var hit = child as T;
                if (hit != null) list.Add(hit);
            }
            return list;
        }

        /// <summary>视觉树递归取某类型后代（自检用）。</summary>
        private static List<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            var list = new List<T>();
            if (root == null) return list;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                var hit = child as T;
                if (hit != null) list.Add(hit);
                list.AddRange(Descendants<T>(child));
            }
            return list;
        }

        /// <summary>--snap 消费：滚动聊天区。mode=top 到顶；否则从底部上移 offsetPx（DIP）。</summary>
        internal void GuiTestScrollChat(string mode, double offsetPx)
        {
            var sv = FindScrollViewer(_host);
            if (sv == null) return;
            sv.UpdateLayout();
            if (string.Equals(mode, "top", StringComparison.OrdinalIgnoreCase))
                sv.ScrollToHome();
            else
            {
                sv.ScrollToEnd();
                sv.UpdateLayout();
                sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset - offsetPx));
            }
            sv.UpdateLayout();
        }

        private static System.Windows.Controls.ScrollViewer FindScrollViewer(System.Windows.DependencyObject root)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is System.Windows.Controls.ScrollViewer sv) return sv;
                var inner = FindScrollViewer(c);
                if (inner != null) return inner;
            }
            return null;
        }
        internal int GuiTestWindowCount => System.Windows.Application.Current?.Windows?.Count ?? 0;
        internal int GuiTestTracePanelCount => _traceView.Count;

        /// <summary>输入面板布局自检（--guitest 消费）：宿主物理高必须 ≥ 卡片布局需要高——
        /// 否则卡片画到宿主外、盖住聊天底部内容（2026-09-30 遮挡问题的根因条件）。</summary>
        internal string GuiTestInputPanelLayout()
        {
            double needed = _inputPanel.GetReservedBottomSpace();
            double dip = 1.0;
            var src = System.Windows.PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null) dip = src.CompositionTarget.TransformToDevice.M11;
            double hostPx = _inputHost.ActualHeight * dip;
            return $"neededPx={needed:F0} hostPx={hostPx:F0} cover={(hostPx + 0.5 >= needed && needed > 0)}";
        }

        internal void GuiTestOpenSettings() => OpenSettings();

        // ── 遮罩/主题刷新自检钩子（--masktest） ──

        /// <summary>ApplyTheme 执行计数：断言「未改配置关设置窗零重刷」（每次进入 +1）。</summary>
        internal int GuiTestThemeApplyCount { get; private set; }
        /// <summary>关闭最近打开的设置窗（驱动 Closed 链路；未开过则空操作）。</summary>
        internal void GuiTestCloseSettings() { try { _lastSettingsWindow?.Close(); } catch { } }
        internal void GuiTestMaskShow() => ShowSettingsMask();
        internal void GuiTestMaskHide() => HideSettingsMask();
        /// <summary>聊天宿主实际高度（dip）——断言遮罩显示不引发聊天区扩跳。</summary>
        internal double GuiTestChatListHeight() => _host?.ActualHeight ?? 0;

        /// <summary>当前显示的聊天宿主（--memprobe 模式读取滚动/视图探针用）。</summary>
        internal ChatHostControl GuiTestHost => _host;
        /// <summary>遮罩态直读：遮罩/输入区可见性 + 输入区占位高 + 聊天宿主高。</summary>
        internal string GuiTestMaskRead()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("mask=").Append(_settingsMask?.Visibility.ToString() ?? "null");
            sb.Append(" inputWrap=").Append(_inputWrapBorder.Visibility);
            sb.Append(" inputWrapH=").Append(Math.Round(_inputWrapBorder.ActualHeight, 1));
            sb.Append(" chatH=").Append(Math.Round(_host?.ActualHeight ?? 0, 1));
            return sb.ToString();
        }

        // ── 输入卡四角像素采样（--cornerprobe：显示模式切换后圆角外残留旧底色的取证） ──

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

        /// <summary>输入卡四角像素直读：PrintWindow(PW_RENDERFULLCONTENT) 进程内捕获整窗
        /// 复合像素（含 WinForms airspace；本开发会话无桌面像素，CopyFromScreen/GetPixel 不可用）。
        /// 采点：四角各取圆角弧外的内缩点（k &lt; radius·0.41 才在弧外，取 1/2/3px 档），
        /// 另采卡中心（卡片底色）与卡上方 8px（窗格底色）作对照；同步直读关键刷子属性，
        /// 用于对照「像素实际颜色」与「属性应生效颜色」定位未换肤层。</summary>
        internal string GuiTestCornerSample(string tag)
        {
            var r = _inputPanel.GetInputCardScreenBounds();
            int radius = 16;
            try { radius = Math.Max(0, WinAgent.Configuration.ConfigStore.Load().InputCardCornerRadius); } catch { }
            // 内缩点须落在圆角弧外：弧心在 (radius,radius)，点 (k,k) 距弧心 √2·(radius-k)，出弧要求 > radius
            int maxK = Math.Max(1, (int)(radius * 0.41) - 1);
            var ks = new[] { 1, 2, 3 };
            var sb = new System.Text.StringBuilder();
            sb.Append(tag).Append(" card=").Append(r.Width).Append('x').Append(r.Height).Append(" radius=").Append(radius);
            string WinBrush(Brush b) => b is SolidColorBrush c
                ? string.Format("#{0:X2}{1:X2}{2:X2}", c.Color.R, c.Color.G, c.Color.B) : (b?.ToString() ?? "null");
            sb.Append(" winBg=").Append(WinBrush(Background));
            sb.Append(" hostBg=").Append(WinBrush(_inputHost.Background));
            sb.Append(" paneBg=").Append(string.Format("#{0:X2}{1:X2}{2:X2}", _inputPanel.BackColor.R, _inputPanel.BackColor.G, _inputPanel.BackColor.B));

            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            GetClientRect(hwnd, out var rc);
            int ww = Math.Max(1, rc.right - rc.left), wh = Math.Max(1, rc.bottom - rc.top);
            var worg = PointToScreen(new System.Windows.Point(0, 0));   // 窗口客户区原点（物理px）
            int ox = (int)worg.X, oy = (int)worg.Y;
            using (var bmp = new System.Drawing.Bitmap(ww, wh))
            {
                bool printed = false;
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.Clear(System.Drawing.Color.Magenta);   // 哨兵色：未覆盖区与真实像素可区分
                    var hdc = g.GetHdc();
                    try
                    {
                        printed = PrintWindow(hwnd, hdc, 0x2);          // PW_RENDERFULLCONTENT：含 DWM 复合内容
                        if (!printed) printed = PrintWindow(hwnd, hdc, 0x0);
                    }
                    finally { g.ReleaseHdc(hdc); }
                }
                sb.Append(" printed=").Append(printed).Append(" win=").Append(ww).Append('x').Append(wh);
                string Px(int x, int y)
                {
                    int bx = x - ox, by = y - oy;
                    if (bx < 0 || by < 0 || bx >= ww || by >= wh) return "OOB";
                    var c = bmp.GetPixel(bx, by);
                    return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
                }
                var cornerHexes = new System.Collections.Generic.List<string>();
                foreach (int k in ks)
                {
                    if (k > maxK) break;
                    string tl = Px(r.X + k, r.Y + k), tr = Px(r.Right - 1 - k, r.Y + k),
                           br = Px(r.Right - 1 - k, r.Bottom - 1 - k), bl = Px(r.X + k, r.Bottom - 1 - k);
                    cornerHexes.Add(tl); cornerHexes.Add(tr); cornerHexes.Add(br); cornerHexes.Add(bl);
                    sb.Append(" k").Append(k)
                      .Append(":TL").Append(tl)
                      .Append(",TR").Append(tr)
                      .Append(",BR").Append(br)
                      .Append(",BL").Append(bl);
                }
                sb.Append(" cardCenter=").Append(Px(r.X + r.Width / 2, r.Y + r.Height / 2));
                sb.Append(" aboveCard=").Append(Px(r.X + r.Width / 2, r.Y - 8));
                // 断言：四角全部与 paneBg 同色（±8/通道，容 AA 边缘）——切主题后残留旧底色即 False
                bool NearPane(string hex)
                {
                    if (hex.Length != 7) return false;
                    try
                    {
                        return Math.Abs(Convert.ToInt32(hex.Substring(1, 2), 16) - _inputPanel.BackColor.R) <= 8
                            && Math.Abs(Convert.ToInt32(hex.Substring(3, 2), 16) - _inputPanel.BackColor.G) <= 8
                            && Math.Abs(Convert.ToInt32(hex.Substring(5, 2), 16) - _inputPanel.BackColor.B) <= 8;
                    }
                    catch { return false; }
                }
                sb.Append(" cornersOk=").Append(printed && cornerHexes.Count > 0 && cornerHexes.All(NearPane));
            }
            return sb.ToString();
        }

        /// <summary>打开模型弹窗并等待一拍，返回当前 WinForms 顶层窗体名列表（自检用）。</summary>
        internal System.Collections.Generic.List<string> GuiTestModelPopupForms()
        {
            ShowModelMenu();
            System.Threading.Thread.Sleep(800);
            var names = new System.Collections.Generic.List<string>();
            foreach (System.Windows.Forms.Form f in System.Windows.Forms.Application.OpenForms)
                names.Add(f.GetType().Name);
            return names;
        }
        /// <summary>直接对当前会话跑 ConversationTraceBuilder（端到端验证轨迹数据管道），返回步骤摘要。</summary>
        internal string GuiTestTraceSummary()
        {
            var id = _convId;
            if (id == null) return "no conversation";
            var events = ConversationStore.LoadTrajectoryEvents(id.Value);
            var messages = ConversationStore.LoadMessages(id.Value);
            var trace = ConversationTraceBuilder.Build(id.Value, messages, WinAgent.Core.Services.TraceView.Ui, events);
            var kinds = string.Join(",", trace.Steps.Select(s => s.Kind.ToString()).ToArray());
            return $"steps={trace.Steps.Count} kinds=[{kinds}] msgs={messages.Count} events={events.Count}";
        }

        // ── 主题（WinAgent 机制：PanelBg 亮度 → 明暗） ──

        private void ApplyTheme()
        {
            GuiTestThemeApplyCount++;
            var cfg = _cfg.Agent;
            bool isDark;
            try { isDark = ThemeUtils.IsDarkHex(cfg?.PanelBg, System.Drawing.Color.White); }
            catch { isDark = false; }
            SettingsTheme.Apply(isDark);
            _diffPane?.RefreshTheme();   // 右栏 diff 面板令牌随主题（2026-10-03）

            // 语言单源＝配置：SyncWithConfig 幂等，保证 Lang 已按 config.UICulture 加载后再取 culture。
            // 原写法 `Lang.CurrentCulture ?? "zh-CN"` 里 ?? 是死代码（CurrentCulture 永不返回 null），
            // 而 Lang 未初始化时它返回 "en" —— 正是聊天面板恒显示英文的根因。
            string culture = Lang.SyncWithConfig();
            // 多会话并发 C 阶段：外观广播到全部宿主（缓存中的隐藏宿主 + 草稿宿主）；
            // 之后新建的宿主在 CreateConversationHost 里用 _chatAppearance 兜底
            try
            {
                _chatAppearance = ChatAppearanceFactory.Create(cfg, culture, isDark);
                _host.ApplyAppearance(_chatAppearance);
                foreach (var h in _hostByConv.Values) h.ApplyAppearance(_chatAppearance);
                _draftHost?.ApplyAppearance(_chatAppearance);
            }
            catch (Exception ex) { AppLogger.Warn($"[MainWindow] 外观组装失败: {ex.Message}"); }
            if (_statsText != null) _statsText.Foreground = SettingsTheme.TextTertiary;   // 统计状态行刷子随主题（占用预警色由下次渲染恢复）
            if (_statsPopupBorder != null)                                                  // 统计弹窗壳同步换肤（内容每次开窗重建自取新刷子）
            {
                _statsPopupBorder.Background = SettingsTheme.CardBg;
                _statsPopupBorder.BorderBrush = SettingsTheme.CardBorder;
            }

            // 背景职责收敛（诊断轮定案）：窗口本体直接刷聊天 PanelBg——主区停靠板/聊天列垫层
            // 不再自绘背景（改 null），输入宿主默认透明；输入卡四周 margin 与卡片内缩条带
            // 统一透出窗口底色，无线外色带。侧栏自绘（dsh 复刻）另取 SidebarPalette.Fill。
            // 侧栏（dsh 复刻）自成一套调色板：明暗由 PanelBg 亮度决定，与全应用同源切换；
            // 行控件每次重建都取当次调色板刷子，故主题变了整套重建即可。
            Background = ChatPanelBgBrush();
            ResetSidebarFlyout();   // 浮层壳/行取的是建树时的调色板刷子——主题变了整套丢弃重建
            SidebarPalette.Apply(isDark);
            _terminalPane?.ApplyTheme(isDark);   // 终端底色/前景/光标/右键菜单随明暗（2026-10-21；懒创建晚于首刷，构造时自取）
            SidePaneRegistry.BroadcastTheme(isDark);   // 容器化：注册表广播（内置含上方两项的幂等重刷+插件页签 OnThemeChanged）
            _chatColumn.Background = null;
            _rightDock.Background = null;
            RefreshCaptionButtons();   // 窗口按钮的样式刷子随主题重建
            if (_tabBorder != null) _tabBorder.BorderBrush = SettingsTheme.Divider;   // 页签行底部分隔线随主题
            if (_windowFrame != null) _windowFrame.BorderBrush = SettingsTheme.Divider;   // 整窗 1px 描边随主题（2026-11-08）
            if (_diffPaneHost != null) _diffPaneHost.BorderBrush = SettingsTheme.Divider;   // 会话区|diff 面板竖分隔线随主题（2026-10-08）
            RestyleTab(_tabChat, _onChatTab);   // 页签按钮底/文字刷随主题（Tag 同步供 hover 判定）
            RestyleTab(_tabTrace, !_onChatTab);
            if (_docTitle != null) _docTitle.Foreground = SettingsTheme.TextSecondary;   // 文档页签名随主题
            foreach (var t in _sideTabs) RefreshSideTabStyle(t.Header, t.Id == _activeSideTabId);   // 右栏页签头选中态随主题重刷
            // 栏位布局键图标随主题重刷
            RefreshLayoutMenuButton();
            if (_docPaneHost != null)
            {
                _docPaneHost.BorderBrush = SettingsTheme.Divider;   // 文档面板竖分隔线随主题
                _docPaneHost.Background = ChatPanelBgBrush();   // 右栏卡片底色随主题（十一期）
            }
            SessionManagerThemeInit();
            try { _inputPanel.ApplyAppearance(cfg); }
            catch (Exception ex) { AppLogger.Warn($"[MainWindow] 输入面板主题失败: {ex.Message}"); }
            UpdateModelLabel();
            RebuildSidebar();   // 侧栏壳 + 行（顺带处理滚动条样式套用）
        }

        /// <summary>整棵侧栏重建（主题切换/语言切换后刷一套新刷子）。滚动条样式随壳重建。
        /// syncData=true 同步重收集数据（视图选项等需要行结构立即重排的交互）；默认异步——
        /// BuildSidebarContent 重建后 _listHost 为空，行模型 _rows 已在手直接 RenderRows
        /// 按新调色板重渲染，数据（ListFileGroups + 每工作区 ListConversations）与主题无关，
        /// 后台补齐即可。此前 RefreshProjectsSync 无条件同步跑：ApplyTheme 是每次保存配置的
        /// 热路径，UI 线程同步 SQLite 是「关设置窗卡一下」的组成部分（2026-10-08）。</summary>
        private void RebuildSidebar(bool syncData = false)
        {
            if (_sidebar == null || _listHost == null) return;
            _sidebar.Background = SidebarPalette.Fill;
            _sidebar.Child = BuildSidebarContent();
            RenderRows();
            // 侧栏滚动条：与聊天面板同款 subtle 样式（重复套用即换刷子）
            if (_sidebarScroll != null)
                WinAgent.ChatWpf.UI.ChatHostControl.InstallSubtleScrollBarStyle(_sidebarScroll, SettingsTheme.WindowBg);
            if (syncData) RefreshProjectsSync();
            else RefreshProjects();
        }

        /// <summary>激活模型签名（ActiveModelId|ModelId）：ConfigStore.Saved 时比对，
        /// 变化即重解析 _model 并刷新输入栏标签（P4 新接线——该链路此前不存在，设置页点
        /// 激活后输入栏要等切会话/开弹窗才更新）。</summary>
        private string _lastActiveModelSig;

        private void OnConfigSaved()
        {
            QueueApplyTheme();
            try
            {
                var am = _cfg.ResolveActiveModel();
                var sig = (_cfg.Agent?.ActiveModelId ?? "") + "|" + (am?.ModelId ?? "");
                if (sig != _lastActiveModelSig)
                {
                    _lastActiveModelSig = sig;
                    _model = am;
                    UpdateModelLabel();
                }
            }
            catch { /* 解析失败保持现状 */ }
        }

        /// <summary>主题全量重刷排队（合并去重）。ApplyTheme 是重活（全部保活会话的消息视图
        /// 重建 + 侧栏整棵重建），此前保存事件与设置窗 Closed 各自直调 = 同帧双跑（2026-10-08
        /// 遮罩卡顿诊断）；且用 Background 优先级——排位在输入/渲染之后，先让遮罩收起/首帧
        /// 画出，空闲时再刷，不打断流式帧。pending 标志合并 300ms 防抖期内的多次保存
        /// （模型弹窗连切档位每次 Save 都全量重刷 → 现在同帧只刷一次）。</summary>
        private bool _themeRefreshQueued;
        private void QueueApplyTheme()
        {
            if (_themeRefreshQueued) return;
            _themeRefreshQueued = true;
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                (Action)(() => { _themeRefreshQueued = false; ApplyTheme(); }));
        }

        // ── 侧栏（dsh 复刻） ───────────────────────────────────────────

        /// <summary>侧栏行种类（dsh：工作区行 / 会话行 / 溢出控制行；Notice = 搜索超上限的提示行）。</summary>
        private enum RowKind { Workspace, Session, Overflow, Notice }

        /// <summary>侧栏行模型：RefreshProjects 每轮整表重建（无 INPC），渲染由 RenderRows 换成行控件。</summary>
        private sealed class RowVm
        {
            public RowKind Kind { get; set; }
            /// <summary>所属工作区目录（会话行/溢出行也带，用于定位所属组）。</summary>
            public string Dir { get; set; }
            public string Title { get; set; }
            /// <summary>会话行：落库原文标题（未命名为空；重命名预填用，区别于 Title 的显示兜底）。</summary>
            public string RawTitle { get; set; }
            /// <summary>会话行=相对时间；其余为空。</summary>
            public string Meta { get; set; }
            public long SessionId { get; set; }
            /// <summary>工作区行：已展开。</summary>
            public bool Expanded { get; set; }
            /// <summary>工作区行：含当前会话（文件夹图标走强调色）。</summary>
            public bool Active { get; set; }
            /// <summary>会话行：即当前会话（选中填充 = hover 填充，dsh 两者同色）。</summary>
            public bool Selected { get; set; }
            /// <summary>会话行：正在运行（状态环）。</summary>
            public bool Running { get; set; }
            /// <summary>会话行：尚未落库的空白「新会话」。</summary>
            public bool Blank { get; set; }
            /// <summary>会话行：是否占用 16px 状态槽（平铺列表里无状态时省略，标题左对齐）。</summary>
            public bool WithSlot { get; set; } = true;
            /// <summary>溢出行：已全列（文字变「收起」）。</summary>
            public bool AllShown { get; set; }
            /// <summary>溢出行：被折叠的会话条数。</summary>
            public int Hidden { get; set; }
        }

        /// <summary>侧栏壳（dsh .root）：内边距 6/12、纵向 = 新会话按钮 → 节头（工作区 + 搜索/视图/添加）
        /// → 行列表（唯一滚动区）→ 页脚（设置）。主题/语言切换后整棵重建（RebuildSidebar）。</summary>
        private Border BuildSidebar()
        {
            return new Border
            {
                Child = BuildSidebarContent(),
                BorderThickness = new Thickness(0)   // 无右边框：侧栏与主区靠底色分隔
            };
        }

        /// <summary>侧栏内容树（可重复调用：主题切换即整棵重建，行控件随之取到新调色板刷子）。</summary>
        private UIElement BuildSidebarContent()
        {
            var root = new DockPanel { Margin = new Thickness(12, 6, 12, 6), LastChildFill = true };

            var top = new StackPanel();
            var newSession = new NewSessionButton("新会话");
            newSession.MouseLeftButtonUp += (s, e) => NewChat();
            top.Children.Add(newSession);
            top.Children.Add(BuildSectionHeader());
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            var footer = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            var settingsRow = new PanelRowButton("⚙", "设置");
            settingsRow.MouseLeftButtonUp += (s, e) => OpenSettings();
            footer.Children.Add(settingsRow);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            _listHost = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            _sidebarScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Content = _listHost
            };
            root.Children.Add(_sidebarScroll);

            ShowSearchRow(_searchOpen);
            return root;
        }

        /// <summary>节头（dsh .sectionHeader）：高 36、gap 4、左内边距 4、下边距 4；左侧「工作区/会话」标签
        /// （三级灰 14px，平铺模式文案变「会话」），右侧三枚 28×28 圆形图标按钮：搜索 / 视图选项 / 添加工作区。
        /// 展开搜索时整排换成输入框（dsh：搜索占满节头）。</summary>
        private Grid BuildSectionHeader()
        {
            var host = new Grid { Height = 36, Margin = new Thickness(0, 0, 0, 4) };

            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                     // ☰ 收起侧栏（布局四期）
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                     // 标签
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 填充
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                     // 搜索
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                     // 视图选项
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                     // 添加工作区

            // ☰ 收起侧栏（布局四期：侧栏的开关长在侧栏自己头上；收起后由 composer 左栏键展开）
            var collapseBtn = new SidebarIconButton(
                new TextBlock { Text = "☰", FontSize = 13, Foreground = SidebarPalette.LabelSecondary }, "收起侧栏",
                SidebarPalette.LabelSecondary, SidebarPalette.LabelPrimary);
            collapseBtn.MouseLeftButtonUp += (s, e) => SetSidebarOpen(false);
            Grid.SetColumn(collapseBtn, 0);
            header.Children.Add(collapseBtn);

            var label = new TextBlock
            {
                Text = _groupBy == "flat" ? "会话" : "工作区",
                FontSize = 14,
                Foreground = SidebarPalette.LabelTertiary,
                LineHeight = 20,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(label, 1);
            header.Children.Add(label);

            var searchBtn = new SidebarIconButton(
                SidebarIcons.Search(SidebarPalette.LabelSecondary, 14), "搜索会话",
                SidebarPalette.LabelSecondary, SidebarPalette.LabelPrimary);
            searchBtn.MouseLeftButtonUp += (s, e) => OpenSearch();
            Grid.SetColumn(searchBtn, 3);
            header.Children.Add(searchBtn);

            var viewBtn = new SidebarIconButton(
                SidebarIcons.PersonalizationGlyph(SidebarPalette.LabelSecondary), "视图选项",
                SidebarPalette.LabelSecondary, SidebarPalette.LabelPrimary);
            viewBtn.MouseLeftButtonUp += (s, e) => OpenViewMenu();
            _viewMenuAnchor = viewBtn;
            Grid.SetColumn(viewBtn, 4);
            header.Children.Add(viewBtn);

            var addBtn = new SidebarIconButton(
                SidebarIcons.ProjectAdd(SidebarPalette.LabelSecondary), "添加工作区",
                SidebarPalette.LabelSecondary, SidebarPalette.LabelPrimary);
            addBtn.MouseLeftButtonUp += (s, e) => AddProject();
            Grid.SetColumn(addBtn, 5);
            header.Children.Add(addBtn);

            _headerRow = new StackPanel();   // 占位，仅用于整体显隐（内容 = header）
            _headerRow.Children.Add(header);
            host.Children.Add(_headerRow);

            _searchRow = BuildSearchRow();
            host.Children.Add(_searchRow);
            return host;
        }

        /// <summary>搜索行（dsh 展开态 .searchExpanded）：高 30、圆角 10、0.5px l4 描边；
        /// [11px 放大镜][输入框（13px，占位「搜索会话…」）][24×24 ✕]。默认隐藏，点节头放大镜才出现。</summary>
        private Grid BuildSearchRow()
        {
            string keep = _searchBox?.Text;
            var host = new Grid { Height = 30, Margin = new Thickness(0, 3, 0, 0) };
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var shell = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(0.5),
                BorderBrush = SidebarPalette.BorderL4,
                Background = Brushes.Transparent
            };
            var inner = new Grid();
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });

            var mag = SidebarIcons.Search(SidebarPalette.LabelCaption, 11);
            mag.HorizontalAlignment = HorizontalAlignment.Center;
            mag.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(mag, 0);
            inner.Children.Add(mag);

            _searchBox = new TextBox
            {
                FontSize = 13,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = SidebarPalette.LabelPrimary,
                CaretBrush = SidebarPalette.LabelPrimary,
                VerticalContentAlignment = VerticalAlignment.Center,
                MaxLength = 500
            };
            var hint = new TextBlock
            {
                Text = "搜索会话…",
                FontSize = 13,
                Foreground = SidebarPalette.LabelTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            var boxHost = new Grid { Margin = new Thickness(0, 0, 4, 0) };
            boxHost.Children.Add(_searchBox);
            boxHost.Children.Add(hint);
            Grid.SetColumn(boxHost, 1);
            inner.Children.Add(boxHost);

            var clear = new SidebarIconButton(
                SidebarIcons.Make(SidebarIcons.CloseFill, SidebarIcons.Box14, SidebarPalette.LabelSecondary,
                    1.0, null, SidebarIcons.Box14),
                "清除搜索", SidebarPalette.LabelSecondary, SidebarPalette.LabelPrimary, 24);
            clear.MouseLeftButtonUp += (s, e) => CloseSearch();
            Grid.SetColumn(clear, 2);
            inner.Children.Add(clear);

            shell.Child = inner;
            Grid.SetColumn(shell, 0);
            Grid.SetColumnSpan(shell, 3);
            host.Children.Add(shell);

            if (keep != null) _searchBox.Text = keep;
            hint.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            _searchBox.TextChanged += (s, e) =>
            {
                hint.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
                // 250ms trailing 防抖（2026-10-01）：逐键全工作区查库+整表行控件重建代价高，
                // 停手再查；CloseSearch 清文本的联动由其自身统一刷（_suppressSearchRefresh）。
                if (_suppressSearchRefresh) return;
                if (_searchDebounce == null)
                {
                    _searchDebounce = new System.Windows.Threading.DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(250)
                    };
                    _searchDebounce.Tick += (_s, _e) =>
                    {
                        _searchDebounce.Stop();
                        RefreshProjects();
                    };
                }
                _searchDebounce.Stop();
                _searchDebounce.Start();
            };
            _searchBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { CloseSearch(); e.Handled = true; }
            };
            _searchBox.LostKeyboardFocus += (s, e) =>
            {
                // dsh：点外部仅在查询为空时收起（有查询就留着，结果列表还看得见）
                if (string.IsNullOrEmpty(_searchBox.Text) && !_searchOpenLock) ShowSearchRow(false);
            };
            return host;
        }

        private bool _searchOpenLock;

        private void OpenSearch()
        {
            ShowSearchRow(true);
            if (_searchBox != null)
            {
                _searchBox.Focus();
                Keyboard.Focus(_searchBox);
            }
        }

        /// <summary>收起并清空搜索（dsh：Escape / ✕ / 选中结果都会走这一步）。
        /// 清文本会触发 TextChanged——用抑制标志挡掉它的防抖刷新，由本方法统一刷一次（此前双刷）。</summary>
        private void CloseSearch()
        {
            _searchOpenLock = true;
            ShowSearchRow(false);
            _searchDebounce?.Stop();
            _suppressSearchRefresh = true;
            try { if (_searchBox != null) _searchBox.Text = ""; }
            finally { _suppressSearchRefresh = false; }
            _searchOpenLock = false;
            RefreshProjectsSync();
        }

        /// <summary>搜索行与节头同格叠放，显隐互斥。</summary>
        private void ShowSearchRow(bool open)
        {
            _searchOpen = open;
            if (_headerRow != null) _headerRow.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            if (_searchRow != null) _searchRow.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>视图选项菜单（dsh：分组方式 + 排序方式，均持久化到 config.json）。</summary>
        private void OpenViewMenu()
        {
            _viewMenu = new ViewOptionsMenu(_groupBy, _orderBy, OnViewOptionChanged);
            _viewMenu.PlacementTarget = _viewMenuAnchor;
            _viewMenu.IsOpen = true;
        }

        private void OnViewOptionChanged(string groupBy, string orderBy)
        {
            if (_viewMenu != null) _viewMenu.IsOpen = false;
            bool enteringManual = orderBy == "manual" && _orderBy != "manual";
            _groupBy = groupBy;
            _orderBy = orderBy;
            _cfg.SidebarGroupBy = groupBy;
            _cfg.SidebarOrderBy = orderBy;
            if (enteringManual) SnapshotSessionOrder();   // dsh：切入手动排序 = 保留当前每一行的位置
            _cfg.Save();
            RebuildSidebar(true);   // 节头文案（工作区/会话）随分组方式变；行结构须立即按新分组重排
        }

        /// <summary>把当前（最近更新口径的）每个工作区会话顺序快照进配置，供「手动排序」冻结使用。</summary>
        private void SnapshotSessionOrder()
        {
            try
            {
                if (_cfg.SidebarSessionOrder == null)
                    _cfg.SidebarSessionOrder = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
                foreach (var dir in CollectWorkspaceDirs())
                {
                    var list = ConversationStore.ListConversations(dir, 500) ?? new List<WinAgent.Core.Services.ConversationHeader>();
                    _cfg.SidebarSessionOrder[dir] = list.Select(h => h.Id).ToList();
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[MainWindow] 手动排序快照失败: {ex.Message}"); }
        }


        /// <summary>目录是否展开：显式折叠优先 → 显式展开 → 默认口径（激活工作区展开）。
        /// dsh 里激活组只在「没有存储记录」时自动展开，故显式折叠必须优先于激活默认。</summary>
        private bool IsDirExpanded(string dir, bool isActive)
        {
            if (_collapsedDirs.Contains(dir)) return false;
            if (_expanded.Contains(dir)) return true;
            return isActive;
        }

        /// <summary>标记目录展开（新建/加载会话时用：这些路径必须看到该工作区的会话行）。</summary>
        private void ExpandDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            _collapsedDirs.Remove(dir);
            _expanded.Add(dir);
        }

        /// <summary>折叠目录；同时清掉「展开其余」状态——下次展开回到默认 5 条的列出量（dsh 同款）。</summary>
        private void CollapseDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            _expanded.Remove(dir);
            _collapsedDirs.Add(dir);
            _showAllSessions.Remove(dir);
        }

        /// <summary>dsh time.* 口径（与 settings/会话管理窗的相对时间不同：dsh 用「刚刚 / N分钟 / N小时 /
        /// N天 / N个月 / N年」，不带「前」，且 30 天以上走月/年而不是日期）。</summary>
        private static string DshRelativeTime(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalSeconds < 60) return "刚刚";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + "分钟";
            if (d.TotalHours < 24) return (int)d.TotalHours + "小时";
            if (d.TotalDays < 30) return (int)d.TotalDays + "天";
            if (d.TotalDays < 365) return (int)(d.TotalDays / 30) + "个月";
            return (int)(d.TotalDays / 365) + "年";
        }

        /// <summary>工作区目录集合，dsh registry 口径：cfg.Projects 的登记顺序在前，会话库里出现过的
        /// 其它目录按最近活动附在其后（这些是「没登记但有会话」的目录，dsh 对应未分组，这里保持
        /// 本应用既有的「有会话即入栏」行为）。projects 参数为 UI 线程捕获的副本（后台线程安全）。</summary>
        private List<string> CollectWorkspaceDirs(List<string> registeredProjects, List<string> hiddenProjects)
        {
            var byDir = LoadGroupsByDir();
            var dirs = new List<string>(registeredProjects ?? new List<string>());
            foreach (var d in byDir.Keys
                .Where(d => !dirs.Contains(d, StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(d => byDir[d].LastUpdatedAt ?? DateTime.MinValue)
                .ThenBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                dirs.Add(d);
            }
            // 已移除的工作区（行内 ×）：登记与库分组两条来源都压掉——只摘 Projects 的话，
            // 有会话的目录会被 ListFileGroups 补回来，看起来"移除没生效"。
            var hidden = new HashSet<string>(hiddenProjects ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            if (hidden.Count > 0) dirs.RemoveAll(d => hidden.Contains(d));
            return dirs;
        }

        private List<string> CollectWorkspaceDirs() => CollectWorkspaceDirs(_cfg.Projects, _cfg.SidebarHiddenProjects);

        private Dictionary<string, WinAgent.Core.Services.ConversationFileGroup> LoadGroupsByDir()
        {
            List<WinAgent.Core.Services.ConversationFileGroup> groups;
            try { groups = ConversationStore.ListFileGroups() ?? new List<WinAgent.Core.Services.ConversationFileGroup>(); }
            catch { groups = new List<WinAgent.Core.Services.ConversationFileGroup>(); }
            return groups.Where(g => !string.IsNullOrEmpty(g.Filename))
                .ToDictionary(g => g.Filename, g => g, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>工作区显示名 = 目录名（dsh 的 workspace label 同理，重名不消歧）。</summary>
        private static string DirLabel(string dir)
        {
            var name = System.IO.Path.GetFileName(dir.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(name) ? dir : name;
        }

        /// <summary>取某工作区的会话（含排序口径）：最近更新 = 库里的 updated_at 倒序；
        /// 手动排序 = 配置里冻结的顺序，未登记的新会话按最近更新附在其后。
        /// 带参重载供后台线程使用（orderBy/orderMap 为 UI 线程捕获的副本）。</summary>
        private List<WinAgent.Core.Services.ConversationHeader> LoadSessions(string dir)
            => LoadSessions(dir, _orderBy, _cfg.SidebarSessionOrder);

        private List<WinAgent.Core.Services.ConversationHeader> LoadSessions(
            string dir, string orderBy,
            Dictionary<string, List<long>> manualOrderMap)
        {
            var sessions = new List<WinAgent.Core.Services.ConversationHeader>();
            try { sessions = ConversationStore.ListConversations(dir, 500) ?? new List<WinAgent.Core.Services.ConversationHeader>(); }
            catch { }
            if (orderBy != "manual") return sessions;

            List<long> frozen;
            if (manualOrderMap == null || !manualOrderMap.TryGetValue(dir, out frozen) || frozen == null)
                return sessions;
            var rank = new Dictionary<long, int>();
            for (int i = 0; i < frozen.Count; i++) rank[frozen[i]] = i;
            // OrderBy 稳定：未登记的 id 保持最近更新次序并排在末尾（dsh：新 id 追加）
            return sessions.OrderBy(h => rank.ContainsKey(h.Id) ? rank[h.Id] : int.MaxValue).ToList();
        }

        private RowVm MakeSessionRow(string dir, WinAgent.Core.Services.ConversationHeader h, bool withSlot, bool runningSlotOnly = false)
        {
            // 运行标记按登记表判定而非 _convId：切走会话后台跑的轮，其行也要亮状态环
            bool running = ActiveRunRegistry.IsActive(h.Id);
            return new RowVm
            {
                Kind = RowKind.Session,
                Dir = dir,
                SessionId = h.Id,
                Title = string.IsNullOrEmpty(h.Title) ? "(未命名会话)" : h.Title,
                RawTitle = h.Title ?? "",
                Meta = DshRelativeTime(h.UpdatedAt),
                Selected = _convId.HasValue && h.Id == _convId.Value,
                Running = running,
                // dsh 平铺列表：无状态的行整格省略状态槽（标题左对齐）
                WithSlot = runningSlotOnly ? running : withSlot
            };
        }

        /// <summary>侧栏数据快照（后台线程产出，UI 线程消费；全部 SQLite 查询集中于此）。</summary>
        private sealed class SidebarData
        {
            public List<string> Dirs = new List<string>();
            public Dictionary<string, List<WinAgent.Core.Services.ConversationHeader>> Sessions =
                new Dictionary<string, List<WinAgent.Core.Services.ConversationHeader>>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>收集侧栏数据（后台线程执行）：ListFileGroups（全表 GROUP BY）+ 每工作区
        /// ListConversations(500)。ConversationStore 全方法持 _dbLock（与 agent worker 的
        /// 持久化写入互斥安全），System.Data.SQLite 连接在锁内串行使用无线程亲和问题。</summary>
        private SidebarData CollectSidebarData(string orderBy, Dictionary<string, List<long>> manualOrderMap,
            List<string> registeredProjects, List<string> hiddenProjects)
        {
            var data = new SidebarData();
            data.Dirs = CollectWorkspaceDirs(registeredProjects, hiddenProjects);
            foreach (var dir in data.Dirs)
                data.Sessions[dir] = LoadSessions(dir, orderBy, manualOrderMap);
            return data;
        }

        /// <summary>重建侧栏模型并换行控件（唯一入口；主题/语言切换走 RebuildSidebar 整棵重建）。
        /// 2026-10-01 查库挪后台：UI 线程只做行控件重建；序号守卫防旧结果晚到覆盖。
        /// --sidebartest/--snap 自检走 RefreshProjectsSync（刷新后同步断言行控件）。</summary>
        private void RefreshProjects()
        {
            int seq = ++_refreshSeq;
            string keyword = _searchBox?.Text?.Trim() ?? "";
            string groupBy = _groupBy;
            string orderBy = _orderBy;
            // UI 线程捕获可变状态副本（AddProject/移除工作区/切排序模式会在 UI 线程原地改这些集合）
            var projects = _cfg.Projects == null ? new List<string>() : new List<string>(_cfg.Projects);
            var hidden = _cfg.SidebarHiddenProjects == null ? new List<string>() : new List<string>(_cfg.SidebarHiddenProjects);
            var orderMap = _cfg.SidebarSessionOrder == null ? null
                : new Dictionary<string, List<long>>(_cfg.SidebarSessionOrder, StringComparer.OrdinalIgnoreCase);
            System.Threading.Tasks.Task.Run(() =>
            {
                SidebarData data;
                try { data = CollectSidebarData(orderBy, orderMap, projects, hidden); }
                catch (Exception ex)
                {
                    AppLogger.Error($"[MainWindow] RefreshProjects(bg): {ex.Message}");
                    data = new SidebarData();
                }
                UiMarshal(() =>
                {
                    if (_isClosed || seq != _refreshSeq) return;   // 窗口已关 / 已有更新的刷新：丢弃
                    try { ApplySidebarData(keyword, groupBy, data); }
                    catch (Exception ex) { AppLogger.Error($"[MainWindow] RefreshProjects: {ex.Message}"); }
                });
            });
        }

        /// <summary>同步版（仅 GUI 自检钩子）：完成即渲染完成，断言可立即读行控件。
        /// 顺带使在途异步结果作废（seq 前进）并停掉搜索防抖定时器。</summary>
        private void RefreshProjectsSync()
        {
            _refreshSeq++;
            _searchDebounce?.Stop();
            var data = CollectSidebarData(_orderBy, _cfg.SidebarSessionOrder, _cfg.Projects, _cfg.SidebarHiddenProjects);
            try { ApplySidebarData(_searchBox?.Text?.Trim() ?? "", _groupBy, data); }
            catch (Exception ex) { AppLogger.Error($"[MainWindow] RefreshProjects: {ex.Message}"); }
        }

        private void ApplySidebarData(string keyword, string groupBy, SidebarData data)
        {
            _lastSidebarData = data;   // 左栏浮层的数据源（与侧栏共用一轮后台快照）
            double keepOffset = _sidebarScroll != null ? _sidebarScroll.VerticalOffset : 0;
            _rows.Clear();

            if (keyword.Length > 0) BuildSearchRows(keyword, data);
            else if (groupBy == "flat") BuildFlatRows(data);
            else BuildGroupedRows(data);

            RenderRows();
            RestoreSidebarScroll(keepOffset);
            RefreshSidebarFlyoutIfOpen();
        }

        /// <summary>分组浏览（dsh 默认）：工作区行 + 展开后前 5 条会话 + 「展开其余 N 个会话」。</summary>
        private void BuildGroupedRows(SidebarData data)
        {
            bool anyGroup = false;
            foreach (var dir in data.Dirs)
            {
                bool isActive = string.Equals(dir, _activeProject, StringComparison.OrdinalIgnoreCase);
                bool expanded = IsDirExpanded(dir, isActive);
                _rows.Add(new RowVm
                {
                    Kind = RowKind.Workspace,
                    Dir = dir,
                    Title = DirLabel(dir),
                    Meta = dir,                                  // hover 提示 = 完整路径（dsh hover card 同数据）
                    Expanded = expanded,
                    Active = expanded && isActive                // dsh: active = expanded && containsCurrent
                });
                anyGroup = true;
                if (!expanded) continue;

                // 草稿期不再显示空白「新会话」占位行（2026-10-05 用户定稿，ZCode 口径）：
                // 侧栏只列已落库会话——新会话在首次发送、AutoTitle 落库后才出现（带真实标题）。
                // 草稿期工作区行照常展开（激活态可见），只是没有选中行。

                var sessions = data.Sessions.TryGetValue(dir, out var s) ? s : new List<WinAgent.Core.Services.ConversationHeader>();
                bool showAll = _showAllSessions.Contains(dir);
                int take = showAll ? sessions.Count : Math.Min(sessions.Count, SessionPageSize);
                for (int i = 0; i < take; i++) _rows.Add(MakeSessionRow(dir, sessions[i], true));
                if (sessions.Count > SessionPageSize)
                {
                    _rows.Add(new RowVm
                    {
                        Kind = RowKind.Overflow,
                        Dir = dir,
                        AllShown = showAll,
                        Hidden = sessions.Count - SessionPageSize
                    });
                }
            }
            if (!anyGroup) { /* 空态由 RenderRows 兜 */ }
        }

        /// <summary>单列表浏览（dsh groupBy=flat）：所有工作区的会话平铺成一条列表，无分组行、无折叠。</summary>
        private void BuildFlatRows(SidebarData data)
        {
            var all = new List<KeyValuePair<string, WinAgent.Core.Services.ConversationHeader>>();
            foreach (var dir in data.Dirs)
                foreach (var h in (data.Sessions.TryGetValue(dir, out var s) ? s : new List<WinAgent.Core.Services.ConversationHeader>()))
                    all.Add(new KeyValuePair<string, WinAgent.Core.Services.ConversationHeader>(dir, h));

            // updated 口径跨工作区仍按最近更新排（manual 口径 = 各工作区快照顺序依次拼接，保持稳定）
            if (_orderBy != "manual")
                all = all.OrderByDescending(kv => kv.Value.UpdatedAt).ThenByDescending(kv => kv.Value.Id).ToList();

            foreach (var kv in all)
                _rows.Add(MakeSessionRow(kv.Key, kv.Value, false, runningSlotOnly: true));
        }

        /// <summary>搜索（dsh 口径）：非空查询把分组树/平铺列表整体换成一条结果列表——无工作区行、
        /// 无折叠；命中 = 标题或工作区名的大小写不敏感子串；上限 20 条，超出给提示行。</summary>
        private void BuildSearchRows(string keyword, SidebarData data)
        {
            var hits = new List<KeyValuePair<string, WinAgent.Core.Services.ConversationHeader>>();
            foreach (var dir in data.Dirs)
            {
                var label = DirLabel(dir);
                foreach (var h in (data.Sessions.TryGetValue(dir, out var s) ? s : new List<WinAgent.Core.Services.ConversationHeader>()))
                {
                    var title = h.Title ?? "";
                    if (title.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0
                        && label.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    hits.Add(new KeyValuePair<string, WinAgent.Core.Services.ConversationHeader>(dir, h));
                }
            }
            hits = hits.OrderByDescending(kv => kv.Value.UpdatedAt).ThenByDescending(kv => kv.Value.Id).ToList();

            int take = Math.Min(hits.Count, SearchResultLimit);
            for (int i = 0; i < take; i++)
                _rows.Add(MakeSessionRow(hits[i].Key, hits[i].Value, false, runningSlotOnly: true));

            if (hits.Count > SearchResultLimit)
            {
                _rows.Add(new RowVm
                {
                    Kind = RowKind.Notice,
                    Title = "仅显示前 " + SearchResultLimit + " 条结果，请缩小搜索范围。"
                });
            }
        }

        /// <summary>把模型换成行控件（dsh 行距：组内相邻行 2、组与组之间 4；首行 0）。</summary>
        private void RenderRows()
        {
            if (_listHost == null) return;
            _listHost.Children.Clear();

            if (_rows.Count == 0)
            {
                _listHost.Children.Add(new EmptyRowControl(SearchActive ? "无匹配会话" : "暂无会话"));
                return;
            }

            bool first = true;
            foreach (var r in _rows)
            {
                FrameworkElement el = null;
                switch (r.Kind)
                {
                    case RowKind.Workspace:
                        {
                            var row = new WorkspaceRowControl(r.Dir, r.Title, r.Expanded, r.Active, true, r.Meta);
                            row.ToggleRequested += OnWorkspaceToggle;
                            row.NewSessionRequested += OnWorkspaceNewSession;
                            row.RemoveRequested += OnWorkspaceRemove;
                            el = row;
                            el.Margin = new Thickness(0, first ? 0 : 4, 0, 0);
                            break;
                        }
                    case RowKind.Session:
                        {
                            var row = new SessionRowControl(r.Dir, r.SessionId, r.Title, r.RawTitle, r.Meta,
                                r.Selected, r.Running, r.Blank, r.WithSlot, r.Title);
                            row.OpenRequested += OnSessionOpen;
                            row.RenameRequested += OnSessionRename;
                            row.DeleteRequested += OnSessionDelete;
                            el = row;
                            el.Margin = new Thickness(0, first ? 0 : 2, 0, 0);
                            break;
                        }
                    case RowKind.Overflow:
                        {
                            var row = new OverflowRowControl(r.Dir,
                                r.AllShown ? "收起" : "展开其余 " + r.Hidden + " 个会话");
                            row.ToggleRequested += OnOverflowToggle;
                            el = row;
                            el.Margin = new Thickness(0, first ? 0 : 2, 0, 0);
                            break;
                        }
                    default:
                        {
                            el = new EmptyRowControl(r.Title, true);
                            el.Margin = new Thickness(0, first ? 0 : 2, 0, 0);
                            break;
                        }
                }
                _listHost.Children.Add(el);
                first = false;
            }
        }

        private bool SearchActive
        {
            get { return !string.IsNullOrEmpty(_searchBox?.Text?.Trim()); }
        }

        /// <summary>行重建后按原偏移恢复滚动（点折叠/展开时视口不跳）。行容器要等布局跑完才生成，
        /// 此刻直接 ScrollToVerticalOffset 会被吞掉 → 下一拍恢复。</summary>
        private void RestoreSidebarScroll(double offset)
        {
            if (_sidebarScroll == null || offset <= 0) return;
            var sv = _sidebarScroll;
            Dispatcher.BeginInvoke((Action)(() =>
            {
                try
                {
                    sv.UpdateLayout();
                    sv.ScrollToVerticalOffset(offset);
                }
                catch { /* 滚动恢复失败不影响侧栏内容 */ }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // ── 侧栏行事件（dsh 点击语义） ──

        /// <summary>工作区行点击 = 只折叠/展开（dsh 不选中、不打开任何东西；激活工作区靠开会话/＋切换）。
        /// 低频单击路径保持同步渲染（--sidebartest 驱动本事件后立即断言行控件）。</summary>
        private void OnWorkspaceToggle(WorkspaceRowControl row)
        {
            bool expanded = IsDirExpanded(row.Dir,
                string.Equals(row.Dir, _activeProject, StringComparison.OrdinalIgnoreCase));
            if (expanded) CollapseDir(row.Dir);
            else ExpandDir(row.Dir);
            RefreshProjectsSync();
        }

        /// <summary>工作区行 ＋ = 在该工作区新建会话（dsh：先展开该组，再新建）。</summary>
        private void OnWorkspaceNewSession(WorkspaceRowControl row)
        {
            SetActiveProject(row.Dir);
            ExpandDir(row.Dir);
            NewChat();
        }

        /// <summary>工作区行 × = 移除工作区：从 Projects 摘除并记入 SidebarHiddenProjects——只摘登记的话
        /// 有会话的目录会被 ListFileGroups 补回（侧栏另一条来源），必须两条来源一起压。
        /// 会话记录保留在库里，重新「添加工作区」该目录即恢复。最后一个工作区不可移除（新会话须有归属）；
        /// 移除的是激活工作区时切到首个剩余存在的目录。</summary>
        private void OnWorkspaceRemove(WorkspaceRowControl row)
        {
            string dir = row.Dir;
            var visible = CollectWorkspaceDirs();
            if (visible.Count <= 1)
            {
                MessageBox.Show(this, "至少保留一个工作区，请先添加其它目录再移除。", "移除工作区",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var res = MessageBox.Show(this, "移除工作区「" + DirLabel(dir) + "」？\n其会话记录仍保留在库里，重新添加该目录后可恢复显示。",
                "移除工作区", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (res != MessageBoxResult.OK) return;

            _cfg.Projects.RemoveAll(p => string.Equals(p, dir, StringComparison.OrdinalIgnoreCase));
            if (_cfg.SidebarHiddenProjects == null) _cfg.SidebarHiddenProjects = new List<string>();
            if (!_cfg.SidebarHiddenProjects.Contains(dir, StringComparer.OrdinalIgnoreCase))
                _cfg.SidebarHiddenProjects.Add(dir);
            if (_cfg.SidebarSessionOrder != null) _cfg.SidebarSessionOrder.Remove(dir);   // 手动排序冻结项随之失效
            _expanded.Remove(dir);
            _collapsedDirs.Remove(dir);
            _showAllSessions.Remove(dir);

            if (string.Equals(_activeProject, dir, StringComparison.OrdinalIgnoreCase))
            {
                var next = _cfg.Projects.FirstOrDefault(Directory.Exists)
                    ?? visible.FirstOrDefault(d => !string.Equals(d, dir, StringComparison.OrdinalIgnoreCase)
                        && Directory.Exists(d));
                if (next != null) SetActiveProject(next);
            }
            AppLogger.Info($"[MainWindow] 工作区已移除: {dir}");
            _cfg.Save();
            RefreshProjectsSync();
        }

        /// <summary>会话行点击 = 打开（空白行即当前会话，无需动作）。搜索态下先收起搜索并把它露出来。</summary>
        private void OnSessionOpen(SessionRowControl row)
        {
            AppLogger.Info($"[SessionDiag] open requested id={row.SessionId} blank={row.IsBlank}");
            if (row.IsBlank) return;
            bool wasSearching = SearchActive;
            SetActiveProject(row.Dir);
            LoadConversation(row.SessionId);
            if (wasSearching)
            {
                // dsh：选中结果后清空并收起搜索，再展开其工作区与完整列表以便看到该行
                RevealSession(row.Dir, row.SessionId);
                CloseSearch();
            }
        }

        /// <summary>把某会话从折叠的 5 条里露出来（dsh reveal：必要时展开全列表）。</summary>
        private void RevealSession(string dir, long sessionId)
        {
            ExpandDir(dir);
            var sessions = LoadSessions(dir);
            int idx = sessions.FindIndex(h => h.Id == sessionId);
            if (idx >= SessionPageSize) _showAllSessions.Add(dir);
        }

        /// <summary>会话行右键「重命名」：小窗改标题（折行/截断/脱敏由 Store 统一口径，
        /// 手动名不会被 AutoTitle 冲掉）。同步刷新即可见（低频路径）。</summary>
        private void OnSessionRename(SessionRowControl row)
        {
            var dlg = new SidebarRenameDialog(row.RawTitle) { Owner = this };
            if (dlg.ShowDialog() != true) return;
            try
            {
                ConversationStore.RenameConversation(row.SessionId, dlg.NewTitle);
                AppLogger.Info($"[MainWindow] 会话 {row.SessionId} 已重命名");
            }
            catch (Exception ex) { AppLogger.Error($"[MainWindow] RenameConversation({row.SessionId}): {ex.Message}"); }
            RefreshProjectsSync();
        }

        /// <summary>会话行右键「删除」：确认后删 conversations 行（messages/trajectory_events 外键级联）。
        /// 运行中的会话禁删——含切走后在后台跑的轮（对齐会话管理器 ActiveRunRegistry 口径，
        /// 防收尾写入落到已删 id 的"幽灵续聊"）；删的是当前会话 → 重置为空白新会话防幽灵续聊。</summary>
        private void OnSessionDelete(SessionRowControl row)
        {
            bool isCurrent = _convId.HasValue && _convId.Value == row.SessionId;
            if (ActiveRunRegistry.IsActive(row.SessionId))
            {
                MessageBox.Show(this, "会话正在运行，请等本轮结束后再删除。", "删除会话",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var res = MessageBox.Show(this, "删除会话「" + row.Title + "」？\n全部消息与会话轨迹将一并删除，不可恢复。",
                "删除会话", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (res != MessageBoxResult.OK) return;
            try
            {
                ConversationStore.DeleteConversation(row.SessionId);
                AppLogger.Info($"[MainWindow] 会话 {row.SessionId} 已删除（侧栏右键，含消息与轨迹级联）");
            }
            catch (Exception ex) { AppLogger.Error($"[MainWindow] DeleteConversation({row.SessionId}): {ex.Message}"); }
            if (isCurrent) NewChat();       // 清聊天/轨迹 + 空白新会话行（内部已刷新侧栏）
            else RefreshProjectsSync();
        }

        /// <summary>溢出行点击 = 展开其余 N 个会话 / 收起（dsh：只影响本组，折叠该组即清空状态）。
        /// 低频单击路径保持同步渲染（--sidebartest 驱动本事件后立即断言行控件）。</summary>
        private void OnOverflowToggle(OverflowRowControl row)
        {
            if (_showAllSessions.Contains(row.Dir)) _showAllSessions.Remove(row.Dir);
            else _showAllSessions.Add(row.Dir);
            RefreshProjectsSync();
        }

        // ── 左栏入口浮层（composer 工具栏「左栏」键；2026-11-05 用户裁定）────────────
        // 只在左栏收起时出现（中栏必须在——输入面板跟着中栏走）。内容 = 左栏的适配版：
        // 分组工作区 + 会话行 + 搜索 + 新建/展开/添加工作区；展开与搜索状态独立于真实侧栏，
        // 打开不影响侧栏，切回左栏后原样。数据取 _lastSidebarData，后台刷新回投时同刷。

        /// <summary>composer「左栏」键显隐与布局变化同步：左栏收起且中栏在 = 显示。</summary>
        private void SyncComposerSidebarEntry()
        {
            bool show = !_sidebarOpen && _chatPaneOpen;
            if (_inputPanel != null) _inputPanel.SetSidebarMenuVisible(show);
            if (!show) CloseSidebarFlyout();
        }

        private void ToggleSidebarFlyout()
        {
            if (_sidebarFlyout != null && _sidebarFlyout.IsOpen) { CloseSidebarFlyout(); return; }
            // 点 composer 键时 Popup 会先因 StaysOpen=false 关闭，同轮点击不得再弹开
            if ((DateTime.UtcNow - _flyoutClosedAt).TotalMilliseconds < 200) return;
            OpenSidebarFlyout();
        }

        private void OpenSidebarFlyout()
        {
            try
            {
                if (_lastSidebarData == null) RefreshProjectsSync();   // 首开：同步取一轮数据（后续都走缓存）
                BuildSidebarFlyout();
                if (!_flyoutExpandedSeeded)
                {
                    _flyoutExpandedSeeded = true;
                    if (!string.IsNullOrEmpty(_activeProject)) _flyoutExpanded.Add(_activeProject);
                }
                _flyoutKeyword = "";
                if (_flyoutSearch != null) _flyoutSearch.Text = "";   // TextChanged 会重渲染一次
                RenderFlyoutRows();
                if (_flyoutScroll != null) _flyoutScroll.ScrollToTop();
                PositionSidebarFlyout();
                _sidebarFlyout.IsOpen = true;
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        if (_flyoutSearch != null) { _flyoutSearch.Focus(); Keyboard.Focus(_flyoutSearch); }
                    }
                    catch { /* Popup 焦点失败不致命，鼠标仍可操作 */ }
                }), System.Windows.Threading.DispatcherPriority.Input);
                RefreshProjects();   // 打开即拉一轮后台刷新；回投时 ApplySidebarData 会重渲染本浮层
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[MainWindow] 左栏浮层打开失败: {ex.Message}");
                CloseSidebarFlyout();
            }
        }

        private void CloseSidebarFlyout()
        {
            if (_sidebarFlyout == null || !_sidebarFlyout.IsOpen) return;
            _sidebarFlyout.IsOpen = false;
        }

        /// <summary>主题切换：浮层壳/行刷子是建树时取的调色板实例——整棵丢弃，下次打开重建。</summary>
        private void ResetSidebarFlyout()
        {
            try
            {
                if (_sidebarFlyout != null)
                {
                    _sidebarFlyout.IsOpen = false;
                    _sidebarFlyout.Child = null;
                }
            }
            catch { /* 已关闭即可 */ }
            _sidebarFlyout = null;
            _sidebarFlyoutShell = null;
            _flyoutSearch = null;
            _flyoutSearchHint = null;
            _flyoutScroll = null;
            _flyoutList = null;
            _flyoutSettingsBtn = null;
            _flyoutSessionRows.Clear();
            _flyoutKbIndex = -1;
        }

        /// <summary>浮层建树（一次）：标题行（新会话/设置）→ 搜索框 → 行列表 → 页脚（添加工作区）。
        /// 固定 344 宽、列表高度按按钮上方可用空间定（内部滚动），与左栏同一套行控件和调色板。</summary>
        private void BuildSidebarFlyout()
        {
            if (_sidebarFlyout != null) return;

            var content = new Grid { Margin = new Thickness(8) };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 标题行
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 搜索
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 列表
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 页脚

            // 标题行：标题 + 新建会话 + 设置（与左栏节头同一套 28px 圆钮）
            var header = new Grid { Height = 32, Margin = new Thickness(2, 0, 2, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = "工作区与会话",
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = SidebarPalette.LabelPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(title, 0);
            header.Children.Add(title);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var newSession = new SidebarIconButton(
                SidebarIcons.MakeMany(SidebarIcons.Box14, SidebarPalette.LabelSecondary, SidebarIcons.Box16, SidebarIcons.NewChat),
                "新建会话", SidebarPalette.LabelSecondary, SidebarPalette.LabelPrimary);
            newSession.MouseLeftButtonUp += (s, e) => { CloseSidebarFlyout(); NewChat(); };
            actions.Children.Add(newSession);
            // 设置（2026-11-06 用户需求：原「展开左栏」钮改为设置，点击开主程序设置对话框）
            var settingsButton = new SidebarIconButton(
                new TextBlock { Text = "⚙", FontSize = 13, Foreground = SidebarPalette.LabelSecondary },
                "设置", SidebarPalette.LabelSecondary, SidebarPalette.LabelPrimary);
            settingsButton.MouseLeftButtonUp += (s, e) => { CloseSidebarFlyout(); OpenSettings(); };
            actions.Children.Add(settingsButton);
            _flyoutSettingsBtn = settingsButton;
            Grid.SetColumn(actions, 1);
            header.Children.Add(actions);
            Grid.SetRow(header, 0);
            content.Children.Add(header);

            // 搜索框（左栏展开态同款：11px 放大镜 + 13px 输入 + 24px 清除）
            var searchRow = new Grid { Height = 30, Margin = new Thickness(0, 0, 0, 6) };
            var searchShell = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(0.5),
                BorderBrush = SidebarPalette.BorderL4,
                Background = Brushes.Transparent
            };
            var searchInner = new Grid();
            searchInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            searchInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            var mag = SidebarIcons.Search(SidebarPalette.LabelCaption, 11);
            mag.HorizontalAlignment = HorizontalAlignment.Center;
            mag.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(mag, 0);
            searchInner.Children.Add(mag);

            _flyoutSearch = new TextBox
            {
                FontSize = 13,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = SidebarPalette.LabelPrimary,
                CaretBrush = SidebarPalette.LabelPrimary,
                VerticalContentAlignment = VerticalAlignment.Center,
                MaxLength = 500
            };
            _flyoutSearchHint = new TextBlock
            {
                Text = "搜索会话…",
                FontSize = 13,
                Foreground = SidebarPalette.LabelTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            var searchBoxHost = new Grid { Margin = new Thickness(0, 0, 4, 0) };
            searchBoxHost.Children.Add(_flyoutSearch);
            searchBoxHost.Children.Add(_flyoutSearchHint);
            Grid.SetColumn(searchBoxHost, 1);
            searchInner.Children.Add(searchBoxHost);

            var clear = new SidebarIconButton(
                SidebarIcons.Make(SidebarIcons.CloseFill, SidebarIcons.Box14, SidebarPalette.LabelSecondary,
                    1.0, null, SidebarIcons.Box14),
                "清除搜索", SidebarPalette.LabelSecondary, SidebarPalette.LabelPrimary, 24);
            clear.MouseLeftButtonUp += (s, e) => { if (_flyoutSearch != null) _flyoutSearch.Text = ""; };
            Grid.SetColumn(clear, 2);
            searchInner.Children.Add(clear);
            searchShell.Child = searchInner;
            searchRow.Children.Add(searchShell);
            Grid.SetRow(searchRow, 1);
            content.Children.Add(searchRow);

            _flyoutSearch.TextChanged += (s, e) =>
            {
                if (_flyoutSearchHint != null)
                    _flyoutSearchHint.Visibility = string.IsNullOrEmpty(_flyoutSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
                _flyoutKeyword = _flyoutSearch.Text ?? "";
                RenderFlyoutRows();
            };
            _flyoutSearch.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down) { FlyoutMoveSelection(1); e.Handled = true; }
                else if (e.Key == Key.Up) { FlyoutMoveSelection(-1); e.Handled = true; }
                else if (e.Key == Key.Enter) { FlyoutOpenSelected(); e.Handled = true; }
                else if (e.Key == Key.Escape) { CloseSidebarFlyout(); e.Handled = true; }
            };

            _flyoutList = new StackPanel();
            _flyoutScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Content = _flyoutList
            };
            WinAgent.ChatWpf.UI.ChatHostControl.InstallSubtleScrollBarStyle(_flyoutScroll, SidebarPalette.ElevatedFill);
            Grid.SetRow(_flyoutScroll, 2);
            content.Children.Add(_flyoutScroll);

            // 页脚：添加工作区 + 收起原因提示（左栏入口只在左栏收起时出现）
            var footer = new Grid { Height = 30, Margin = new Thickness(2, 6, 2, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var addWs = MakeFlyoutTextButton("＋ 添加工作区", "选择一个目录登记为工作区",
                () => { CloseSidebarFlyout(); AddProject(); });
            Grid.SetColumn(addWs, 0);
            footer.Children.Add(addWs);
            var hint = new TextBlock
            {
                Text = "左栏已收起",
                FontSize = 12,
                Foreground = SidebarPalette.LabelTertiary,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            Grid.SetColumn(hint, 1);
            footer.Children.Add(hint);
            Grid.SetRow(footer, 3);
            content.Children.Add(footer);

            _sidebarFlyoutShell = new Border
            {
                Width = FlyoutWidth,
                Background = SidebarPalette.ElevatedFill,   // 浮起面（HTML 方案的白底）：与输入卡/右键菜单同语言
                BorderBrush = SidebarPalette.BorderL3,
                BorderThickness = new Thickness(0.5),
                CornerRadius = new CornerRadius(10),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 18, ShadowDepth = 2, Direction = 270, Opacity = 0.24, Color = Colors.Black
                },
                Child = content
            };
            _sidebarFlyout = new Popup
            {
                StaysOpen = false,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade,
                Placement = PlacementMode.RelativePoint,
                PlacementTarget = _inputHost,
                Child = _sidebarFlyoutShell
            };
            _sidebarFlyout.Closed += (s, e) =>
            {
                _flyoutClosedAt = DateTime.UtcNow;
                _flyoutKbIndex = -1;
            };
        }

        private const double FlyoutWidth = 344;
        /// <summary>浮层非列表部分总高：外边距 16 + 标题行 38 + 搜索行 36 + 页脚 36。</summary>
        private const double FlyoutChromeHeight = 126;

        /// <summary>浮层定位：左对齐 composer「左栏」键、悬于工具栏上方 8px；
        /// 横向钳在窗内，纵向空间不足时贴顶（列表高度随之压缩、内部滚动）。</summary>
        private void PositionSidebarFlyout()
        {
            if (_sidebarFlyout == null || _sidebarFlyoutShell == null || _inputPanel == null) return;
            var sp = _inputPanel.GetSidebarButtonScreenPoint();
            var wp = _inputHost.PointFromScreen(new Point(sp.X, sp.Y));   // 相对输入宿主（Popup 锚点）
            Point hostOrigin;
            try { hostOrigin = _inputHost.TranslatePoint(new Point(0, 0), this); }
            catch { hostOrigin = new Point(0, 0); }
            double btnWinX = hostOrigin.X + wp.X;
            double btnWinY = hostOrigin.Y + wp.Y;
            double win = ActualWidth > 0 ? ActualWidth : 1280;
            double avail = Math.Max(180, btnWinY - 16);   // 窗口内按钮上方的可用高
            double listH = Math.Max(120, Math.Min(400, avail - FlyoutChromeHeight));
            if (_flyoutScroll != null) _flyoutScroll.Height = listH;
            double xWin = Math.Max(8, Math.Min(btnWinX, win - FlyoutWidth - 8));
            double yWin = Math.Max(8, btnWinY - (FlyoutChromeHeight + listH) - 8);
            _sidebarFlyout.HorizontalOffset = xWin - hostOrigin.X;   // 换算回宿主相对坐标
            _sidebarFlyout.VerticalOffset = yWin - hostOrigin.Y;
        }

        /// <summary>浮层行渲染（分组浏览）：工作区行 + 展开后前 5 条 + 溢出行。
        /// 展开状态读浮层自己的集合，不动侧栏的 _expanded/_collapsedDirs。</summary>
        private void RenderFlyoutRows()
        {
            if (_flyoutList == null) return;
            _flyoutList.Children.Clear();
            _flyoutSessionRows.Clear();
            _flyoutKbIndex = -1;

            var data = _lastSidebarData;
            string kw = (_flyoutKeyword ?? "").Trim();
            if (data == null || data.Dirs.Count == 0)
            {
                _flyoutList.Children.Add(new EmptyRowControl("暂无会话"));
                return;
            }
            if (kw.Length > 0) { RenderFlyoutSearchRows(kw, data); return; }

            bool first = true;
            foreach (var dir in data.Dirs)
            {
                bool expanded = _flyoutExpanded.Contains(dir);
                bool active = string.Equals(dir, _activeProject, StringComparison.OrdinalIgnoreCase);
                var ws = new WorkspaceRowControl(dir, DirLabel(dir), expanded, expanded && active, true, dir);
                ws.ToggleRequested += OnFlyoutWorkspaceToggle;
                ws.NewSessionRequested += OnFlyoutWorkspaceNewSession;
                ws.RemoveRequested += OnFlyoutWorkspaceRemove;
                ws.Margin = new Thickness(0, first ? 0 : 4, 0, 0);
                _flyoutList.Children.Add(ws);
                first = false;
                if (!expanded) continue;

                var sessions = data.Sessions.TryGetValue(dir, out var s)
                    ? s : new List<WinAgent.Core.Services.ConversationHeader>();
                bool showAll = _flyoutShowAll.Contains(dir);
                int take = showAll ? sessions.Count : Math.Min(sessions.Count, SessionPageSize);
                for (int i = 0; i < take; i++) AddFlyoutSessionRow(MakeSessionRow(dir, sessions[i], true));
                if (sessions.Count > SessionPageSize)
                {
                    var ov = new OverflowRowControl(dir,
                        showAll ? "收起" : "展开其余 " + (sessions.Count - SessionPageSize) + " 个会话");
                    ov.ToggleRequested += OnFlyoutOverflowToggle;
                    ov.Margin = new Thickness(0, 2, 0, 0);
                    _flyoutList.Children.Add(ov);
                }
            }
        }

        /// <summary>浮层搜索（左栏搜索口径）：标题或工作区名子串命中，按最近更新排，上限 20 条。</summary>
        private void RenderFlyoutSearchRows(string keyword, SidebarData data)
        {
            var hits = new List<KeyValuePair<string, WinAgent.Core.Services.ConversationHeader>>();
            foreach (var dir in data.Dirs)
            {
                var label = DirLabel(dir);
                foreach (var h in (data.Sessions.TryGetValue(dir, out var s)
                    ? s : new List<WinAgent.Core.Services.ConversationHeader>()))
                {
                    var title = h.Title ?? "";
                    if (title.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0
                        && label.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    hits.Add(new KeyValuePair<string, WinAgent.Core.Services.ConversationHeader>(dir, h));
                }
            }
            hits = hits.OrderByDescending(kv => kv.Value.UpdatedAt).ThenByDescending(kv => kv.Value.Id).ToList();
            if (hits.Count == 0)
            {
                _flyoutList.Children.Add(new EmptyRowControl("无匹配会话", true));
                return;
            }
            int take = Math.Min(hits.Count, SearchResultLimit);
            for (int i = 0; i < take; i++)
                AddFlyoutSessionRow(MakeSessionRow(hits[i].Key, hits[i].Value, false, runningSlotOnly: true));
            if (hits.Count > SearchResultLimit)
            {
                var notice = new EmptyRowControl("仅显示前 " + SearchResultLimit + " 条结果，请缩小搜索范围。", true);
                notice.Margin = new Thickness(0, 2, 0, 0);
                _flyoutList.Children.Add(notice);
            }
        }

        private void AddFlyoutSessionRow(RowVm r)
        {
            var row = new SessionRowControl(r.Dir, r.SessionId, r.Title, r.RawTitle, r.Meta,
                r.Selected, r.Running, r.Blank, r.WithSlot, r.Title);
            row.OpenRequested += OnFlyoutSessionOpen;
            row.RenameRequested += OnFlyoutSessionRename;
            row.DeleteRequested += OnFlyoutSessionDelete;
            row.Margin = new Thickness(0, _flyoutSessionRows.Count == 0 ? 0 : 2, 0, 0);
            _flyoutList.Children.Add(row);
            _flyoutSessionRows.Add(row);
        }

        private void OnFlyoutWorkspaceToggle(WorkspaceRowControl row)
        {
            if (_flyoutExpanded.Contains(row.Dir)) _flyoutExpanded.Remove(row.Dir);
            else _flyoutExpanded.Add(row.Dir);
            RenderFlyoutRows();
        }

        private void OnFlyoutWorkspaceNewSession(WorkspaceRowControl row)
        {
            CloseSidebarFlyout();
            SetActiveProject(row.Dir);
            ExpandDir(row.Dir);
            NewChat();
        }

        private void OnFlyoutWorkspaceRemove(WorkspaceRowControl row)
        {
            CloseSidebarFlyout();
            OnWorkspaceRemove(row);   // 复用侧栏的移除确认与双来源压制
        }

        private void OnFlyoutOverflowToggle(OverflowRowControl row)
        {
            if (_flyoutShowAll.Contains(row.Dir)) _flyoutShowAll.Remove(row.Dir);
            else _flyoutShowAll.Add(row.Dir);
            RenderFlyoutRows();
        }

        private void OnFlyoutSessionOpen(SessionRowControl row)
        {
            if (row.IsBlank) return;
            CloseSidebarFlyout();
            SetActiveProject(row.Dir);
            ExpandDir(row.Dir);
            LoadConversation(row.SessionId);
        }

        private void OnFlyoutSessionRename(SessionRowControl row)
        {
            CloseSidebarFlyout();
            OnSessionRename(row);
        }

        private void OnFlyoutSessionDelete(SessionRowControl row)
        {
            CloseSidebarFlyout();
            OnSessionDelete(row);
        }

        /// <summary>键盘导航：↑↓ 在会话行间移动（浮层内高亮，不重建行控件），Enter 打开。</summary>
        private void FlyoutMoveSelection(int delta)
        {
            if (_flyoutSessionRows.Count == 0) return;
            int idx = _flyoutKbIndex < 0
                ? (delta > 0 ? 0 : _flyoutSessionRows.Count - 1)
                : _flyoutKbIndex + delta;
            idx = Math.Max(0, Math.Min(_flyoutSessionRows.Count - 1, idx));
            ApplyFlyoutSelection(idx);
        }

        private void ApplyFlyoutSelection(int idx)
        {
            for (int i = 0; i < _flyoutSessionRows.Count; i++)
                _flyoutSessionRows[i].SetKeyboardSelected(i == idx);
            _flyoutKbIndex = idx;
            try { _flyoutSessionRows[idx].BringIntoView(); } catch { /* 滚动失败不影响打开 */ }
        }

        private void FlyoutOpenSelected()
        {
            if (_flyoutSessionRows.Count == 0) return;
            int idx = _flyoutKbIndex >= 0 && _flyoutKbIndex < _flyoutSessionRows.Count ? _flyoutKbIndex : 0;
            OnFlyoutSessionOpen(_flyoutSessionRows[idx]);
        }

        private Border MakeFlyoutTextButton(string text, string tooltip, Action fire)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = SidebarPalette.LabelSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            var b = new Border
            {
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Child = label
            };
            b.MouseEnter += (s, e) => { b.Background = SidebarPalette.HoverFill; label.Foreground = SidebarPalette.LabelPrimary; };
            b.MouseLeave += (s, e) => { b.Background = Brushes.Transparent; label.Foreground = SidebarPalette.LabelSecondary; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; fire(); };
            return b;
        }

        /// <summary>后台快照回投时浮层开着就同刷（保留滚动位置与键盘选中行，别让刷新把视口弹回顶部）。</summary>
        private void RefreshSidebarFlyoutIfOpen()
        {
            if (_sidebarFlyout == null || !_sidebarFlyout.IsOpen) return;
            _flyoutRefreshCount++;
            double keep = _flyoutScroll != null ? _flyoutScroll.VerticalOffset : 0;
            long keepId = _flyoutKbIndex >= 0 && _flyoutKbIndex < _flyoutSessionRows.Count
                ? _flyoutSessionRows[_flyoutKbIndex].SessionId : -1;
            RenderFlyoutRows();
            if (keepId > 0)
            {
                int idx = _flyoutSessionRows.FindIndex(r => r.SessionId == keepId);
                if (idx >= 0) ApplyFlyoutSelection(idx);
            }
            if (keep > 0 && _flyoutScroll != null)
            {
                var sv = _flyoutScroll;
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    try { sv.UpdateLayout(); sv.ScrollToVerticalOffset(keep); } catch { }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        // ── GUI 自检口（--flyoutprobe）──
        internal bool GuiTestComposerSidebarButtonVisible() => _inputPanel != null && _inputPanel.IsSidebarMenuVisible;
        internal bool GuiTestSaveComposerToolbarPng(string file)
            => _inputPanel != null && _inputPanel.GuiTestSaveToolbarPng(file);

        /// <summary>GuiTest：整块输入面板缩略图（正文行留白目检，--flyoutprobe 产物）。</summary>
        internal bool GuiTestSaveComposerPanelPng(string file)
            => _inputPanel != null && _inputPanel.GuiTestSavePanelPng(file);

        /// <summary>GuiTest：正文行左右内边距读数（--flyoutprobe 对称性断言）。</summary>
        internal string GuiTestComposerInsets()
            => _inputPanel != null ? _inputPanel.GuiTestInputInsets() : "(null)";
        /// <summary>自检用：切面板底色并走真实 ApplyTheme（验证浮层重建后明暗两套都能渲染）。</summary>
        internal void GuiTestSetPanelBgForTheme(string hex)
        {
            if (_cfg?.Agent == null) return;
            _cfg.Agent.PanelBg = hex;
            ApplyTheme();
        }
        // ── GuiTest：整窗描边 / 工作区钳位（--frameprobe 2026-11-08 断言口） ──
        internal Border GuiTestWindowFrame => _windowFrame;
        internal void GuiTestClampWindowToWorkArea() => ClampWindowToWorkArea();
        /// <summary>探针：整窗描边读数（厚/刷色/命中开关）。</summary>
        internal string GuiTestWindowFrameRead()
        {
            var f = _windowFrame;
            if (f == null) return "(null)";
            var b = f.BorderBrush as SolidColorBrush;
            return string.Format("thick={0} color=#{1:X2}{2:X2}{3:X2}{4:X2} hit={5} z={6}",
                f.BorderThickness.Left, b?.Color.A ?? 0, b?.Color.R ?? 0, b?.Color.G ?? 0, b?.Color.B ?? 0,
                f.IsHitTestVisible ? 1 : 0, Panel.GetZIndex(f));
        }
        /// <summary>探针：工作区/窗口几何读数（物理px + DIP 双口径）。</summary>
        internal string GuiTestWorkAreaRead()
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            double dpi = 1.0;
            var src = hwnd != IntPtr.Zero ? System.Windows.Interop.HwndSource.FromHwnd(hwnd) : null;
            if (src?.CompositionTarget != null) dpi = src.CompositionTarget.TransformToDevice.M11;
            var hMon = hwnd != IntPtr.Zero ? MonitorFromWindow(hwnd, 2) : IntPtr.Zero;
            var mi = new MONITORINFO();
            bool ok = hMon != IntPtr.Zero && GetMonitorInfo(hMon, mi);
            return string.Format("state={0} left={1:F0} top={2:F0} w={3:F0} h={4:F0} dpi={5:F2}{6}",
                WindowState, Left, Top, ActualWidth, ActualHeight, dpi,
                ok ? string.Format(" workL={0} workT={1} workR={2} workB={3}", mi.rcWork.left, mi.rcWork.top, mi.rcWork.right, mi.rcWork.bottom) : " work=(null)");
        }
        internal bool GuiTestSidebarFlyoutOpen => _sidebarFlyout != null && _sidebarFlyout.IsOpen;
        internal void GuiTestOpenSidebarFlyout() => OpenSidebarFlyout();
        internal void GuiTestCloseSidebarFlyout() => CloseSidebarFlyout();
        internal bool GuiTestFlyoutSearchFocused()
            => _flyoutSearch != null && (Keyboard.FocusedElement == _flyoutSearch || _flyoutSearch.IsKeyboardFocused);
        internal void GuiTestFlyoutSetSearch(string text) { if (_flyoutSearch != null) _flyoutSearch.Text = text ?? ""; }
        internal int GuiTestFlyoutSessionCount => _flyoutSessionRows.Count;
        internal int GuiTestFlyoutRefreshCount => _flyoutRefreshCount;
        internal int GuiTestFlyoutKbIndex => _flyoutKbIndex;
        internal string GuiTestFlyoutFirstSessionTitle => _flyoutSessionRows.Count > 0 ? _flyoutSessionRows[0].Title : "";
        internal string GuiTestFlyoutGeometry()
        {
            if (_sidebarFlyout == null || _sidebarFlyoutShell == null || _inputPanel == null) return "(null)";
            var sp = _inputPanel.GetSidebarButtonScreenPoint();
            var wp = _inputHost.PointFromScreen(new Point(sp.X, sp.Y));
            Point hostOrigin;
            try { hostOrigin = _inputHost.TranslatePoint(new Point(0, 0), this); }
            catch { hostOrigin = new Point(0, 0); }
            double xWin = hostOrigin.X + _sidebarFlyout.HorizontalOffset;
            double yWin = hostOrigin.Y + _sidebarFlyout.VerticalOffset;
            return "x=" + Math.Round(xWin) + ",y=" + Math.Round(yWin)
                 + ",w=" + Math.Round(_sidebarFlyoutShell.ActualWidth) + ",h=" + Math.Round(_sidebarFlyoutShell.ActualHeight)
                 + ",btnX=" + Math.Round(hostOrigin.X + wp.X) + ",btnY=" + Math.Round(hostOrigin.Y + wp.Y)
                 + ",winW=" + Math.Round(ActualWidth) + ",winH=" + Math.Round(ActualHeight);
        }
        internal System.Windows.FrameworkElement GuiTestFlyoutShellVisual => _sidebarFlyoutShell;
        internal void GuiTestFlyoutClickFirstSession()
        {
            if (_flyoutSessionRows.Count == 0) return;
            var row = _flyoutSessionRows[0];
            row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
        }
        /// <summary>GuiTest：标题行右端动作按钮的 tooltip（「设置」——2026-11-06 由「展开左栏」改）。</summary>
        internal string GuiTestFlyoutHeaderTip()
            => _flyoutSettingsBtn != null ? (_flyoutSettingsBtn.ToolTip as string ?? "") : "(null)";
        /// <summary>GuiTest：点标题行设置钮（真实 MouseLeftButtonUp 路径——关浮层+开设置对话框）。</summary>
        internal bool GuiTestFlyoutClickSettings()
        {
            if (_flyoutSettingsBtn == null) return false;
            _flyoutSettingsBtn.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
            return true;
        }
        /// <summary>GuiTest：最近打开的设置窗是否显示中。</summary>
        internal bool GuiTestSettingsWindowOpen => _lastSettingsWindow != null && _lastSettingsWindow.IsVisible;
        internal void GuiTestFlyoutKey(Key key)
        {
            if (_flyoutSearch == null) return;
            var src = PresentationSource.FromVisual(this);
            if (src == null) return;
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            _flyoutSearch.RaiseEvent(args);
        }

        private void SetActiveProject(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            _activeProject = dir;
            CodeTools.WorkingRoot = dir;
            _cfg.ActiveProject = dir;
            if (!_cfg.Projects.Contains(dir, StringComparer.OrdinalIgnoreCase))
                _cfg.Projects.Add(dir);
            _cfg.Save();
            _inputPanel.SetHostContext(dir, () => this.GetIWin32Window());   // @ 补全索引随项目切换
            UpdateTitle();
        }

        /// <summary>节头「添加工作区」：选目录后登记为工作区。dsh 口径——新建工作区前置到 registry 顺序
        /// （不是追加），随后切为激活并开一个新会话。</summary>
        private void AddProject()
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "选择工作区目录", ShowNewFolderButton = false })
            {
                if (dlg.ShowDialog(this.GetIWin32Window()) != System.Windows.Forms.DialogResult.OK) return;
                var dir = dlg.SelectedPath;
                if (string.IsNullOrWhiteSpace(dir)) return;
                _cfg.Projects.RemoveAll(p => string.Equals(p, dir, StringComparison.OrdinalIgnoreCase));
                // 重新添加 = 解除「移除工作区」的隐藏（会话记录一直在库里，恢复显示）
                if (_cfg.SidebarHiddenProjects != null)
                    _cfg.SidebarHiddenProjects.RemoveAll(p => string.Equals(p, dir, StringComparison.OrdinalIgnoreCase));
                _cfg.Projects.Insert(0, dir);
                SetActiveProject(dir);
                ExpandDir(dir);
                NewChat();
                RefreshProjects();
            }
        }

        private void NewChat()
        {
            AppLogger.Info("[SessionDiag] NewChat caller=" + new System.Diagnostics.StackTrace(true).ToString().Replace("\n", " <- "));
            _convId = null;
            // 多会话并发 C 阶段：当前显示宿主若已归属某会话（可能仍在跑）则不动它——
            // 切到（或新建）空白草稿宿主承载新会话
            if (_draftHost == null) _draftHost = CreateConversationHost();
            ShowHost(_draftHost);
            if (_draftTrace == null) _draftTrace = CreateTraceView();
            ShowTraceView(_draftTrace);
            _hostConvId = null;
            _draftHost.ClearMessages();
            _draftTrace.ClearAll();
            ExpandDir(_activeProject);   // 新会话必须落在展开可见的工作区上（同时清掉显式折叠态）
            ResetSessionStats();         // 会话统计随新会话清零（状态行回隐藏）
            UpdateTitle();
            RefreshProjectsSync();       // 草稿期无占位行（2026-10-05 用户定稿）——重建只为清掉旧选中态
            _inputPanel.FocusInput();
        }

        private void UpdateTitle()
        {
            var name = System.IO.Path.GetFileName(_activeProject.TrimEnd('\\', '/'));
            Title = "WinAgent — " + (string.IsNullOrEmpty(name) ? _activeProject : name);
        }

        // ── 会话头部 + 页签（会话管理式结构） ───────────────────────────

        private static Button MkTabButton(string text, bool selected)
        {
            var btn = new Button
            {
                Content = text,
                FontSize = 12.5,
                Padding = new Thickness(22, 4, 22, 4),   // 左右内边距 14→18→22：文字两侧逐步放宽
                Margin = new Thickness(0, 0, 10, 0),   // 按钮间距 6→10：分开一点防紧凑
                BorderThickness = new Thickness(0),
                Focusable = false,
                Cursor = Cursors.Hand,
                Tag = selected,   // RestyleTab 同步；TabHover 据此跳过选中态
                Background = selected ? new SolidColorBrush(SettingsTheme.AccentSoft) : Brushes.Transparent,
                Foreground = selected ? SettingsTheme.AccentBrush : SettingsTheme.TextSecondary,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true
            };
            // 自绘模板：默认按钮外观四角方正，换成 Border 圆角 7 的圆角长方形壳（与侧栏
            // 添加项目/底栏按钮的圆角一致）。Background 走 TemplateBinding，RestyleTab 直写按钮
            // Background 即可换底。
            var shell = new FrameworkElementFactory(typeof(Border));
            shell.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            shell.SetValue(Border.BackgroundProperty,
                new TemplateBindingExtension(Control.BackgroundProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            // Padding 必须显式桥到 ContentPresenter.Margin：默认模板里有这条 TemplateBinding，
            // 自绘模板漏掉后 Control.Padding 被完全忽略——按钮缩成文字宽度，加宽内边距无效果。
            presenter.SetValue(FrameworkElement.MarginProperty,
                new TemplateBindingExtension(Control.PaddingProperty));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            shell.AppendChild(presenter);
            btn.Template = new ControlTemplate(typeof(Button)) { VisualTree = shell };
            btn.MouseEnter += (s, e) => TabHover(btn, true);
            btn.MouseLeave += (s, e) => TabHover(btn, false);
            return btn;
        }

        /// <summary>页签按钮 hover：未选中铺一层半透明底。用代码而非样式触发器——
        /// RestyleTab 直写本地 Background，本地值优先级高于样式触发器，触发器方案压不过去。</summary>
        private static void TabHover(Button b, bool hover)
        {
            if (b.Tag is bool sel && sel) return;   // 选中态保持强调底不动
            b.Background = hover ? SettingsTheme.SegHoverBg : Brushes.Transparent;
        }

        // ── 自绘窗口按钮（系统标题栏已移除，位于页签行最右） ──

        private StackPanel _tabCaption;
        private Button _btnMaxRestore;

        private StackPanel BuildCaptionButtons()
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            FillCaptionButtons(panel);
            return panel;
        }

        /// <summary>填充三枚窗口按钮（主题刷新时重建，取最新 SettingsTheme 刷子）。</summary>
        private void FillCaptionButtons(StackPanel panel)
        {
            panel.Children.Add(MkCaptionButton("M 0.5,5 H 9.5", "最小化",
                () => WindowState = WindowState.Minimized));
            bool max = WindowState == WindowState.Maximized;
            _btnMaxRestore = MkCaptionButton(
                max ? "M 2.5,0.5 H 9.5 V 7.5 H 2.5 Z M 0.5,2.5 H 7.5 V 9.5 H 0.5 Z" : "M 0.5,0.5 H 9.5 V 9.5 H 0.5 Z",
                "最大化 / 还原", ToggleMaximize);
            panel.Children.Add(_btnMaxRestore);
            panel.Children.Add(MkCaptionButton("M 0,0 L 10,10 M 10,0 L 0,10", "关闭", Close, isClose: true));
        }

        /// <summary>主题切换后重建窗口按钮（样式触发器持有的是当时的刷子实例，需重建取新）。</summary>
        private void RefreshCaptionButtons()
        {
            if (_tabCaption == null) return;
            _tabCaption.Children.Clear();
            FillCaptionButtons(_tabCaption);
            // 栏位布局五键常驻本容器最前（2026-11-05 平铺），Clear+Fill 重建后重挂
            MountLayoutButton();
        }

        private static Button MkCaptionButton(string glyphData, string tip, Action onClick, bool isClose = false)
        {
            var btn = new Button
            {
                Content = MkGlyph(glyphData),
                Width = 42,
                Height = 30,
                BorderThickness = new Thickness(0),
                Focusable = false,
                Cursor = Cursors.Hand,
                ToolTip = tip,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true   // 100% DPI 低分屏上 1px 矢量描边更实（2026-09-30）
            };
            // 自绘模板（MkTabButton 同款 Border 壳）：显式 Style 不带 Template 时回落到系统主题按钮
            // 模板——Win7 上渲染成白底灰边的经典系统按钮（2026-10-06 用户截图），扁平设计全毁。
            // 纯 Border 壳背景走 TemplateBinding，hover 浅灰/关闭红底由下方样式触发器写 Background 透进来。
            // 注意 Background 不能在初始化器里给本地值——WPF 本地值优先级高于样式触发器，在位时 hover
            // 底色写不进去，而前景触发器照常生效：关闭钮变白字无红底=白底上白字形整颗"空白"
            // （2026-10-07 用户截图）。默认透明由下方 Style 的 Setter 提供，触发器可正常覆盖。
            var shell = new FrameworkElementFactory(typeof(Border));
            shell.SetValue(Border.BackgroundProperty,
                new TemplateBindingExtension(Control.BackgroundProperty));
            var glyphHost = new FrameworkElementFactory(typeof(ContentPresenter));
            glyphHost.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            glyphHost.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            shell.AppendChild(glyphHost);
            btn.Template = new ControlTemplate(typeof(Button)) { VisualTree = shell };
            var style = new Style(typeof(Button));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.ForegroundProperty, SettingsTheme.TextSecondary));
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty,
                isClose ? SettingsTheme.CloseHoverBg : SettingsTheme.WindowBtnHover)); // 与 SettingsView 同刷子（关闭红 / 浅灰，后者即"min/max hover"专用档）
            hover.Setters.Add(new Setter(Control.ForegroundProperty,
                isClose ? Brushes.White : SettingsTheme.TextPrimary));
            style.Triggers.Add(hover);
            btn.Style = style;
            btn.Click += (s, e) => onClick();
            return btn;
        }

        /// <summary>10×10 矢量字形（纯 Path，字体无关——Win7 无 Segoe MDL2）。
        /// Stroke 绑定按钮 Foreground，随 hover（关闭红底白字）联动变色。</summary>
        private static Path MkGlyph(string data)
        {
            var p = new Path
            {
                Data = Geometry.Parse(data),
                StrokeThickness = 1.3,   // 100% DPI 下 1px 过细发虚（与 125% 开发机观感差异），加粗到 1.3
                // 显式 10×10 布局盒（2026-11-28，与设置窗 CaptionGlyph 同修）：不设高时 Path 按几何
                // 包围盒测量——最小化横线包围盒高=0，元素会沉到按钮下半部（实测横线中心比方块低 4px）。
                Width = 10,
                Height = 10
            };
            p.SetBinding(Path.StrokeProperty, new System.Windows.Data.Binding("Foreground")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
            });
            return p;
        }

        private void UpdateMaxRestoreGlyph()
        {
            if (_btnMaxRestore == null) return;
            _btnMaxRestore.Content = MkGlyph(WindowState == WindowState.Maximized
                ? "M 2.5,0.5 H 9.5 V 7.5 H 2.5 Z M 0.5,2.5 H 7.5 V 9.5 H 0.5 Z"
                : "M 0.5,0.5 H 9.5 V 9.5 H 0.5 Z");
        }

        // ── 自绘 resize 边缘层(2026-10-16)──────────────────────────────────────────
        // 系统 resize(WindowChrome ResizeBorder)的模态循环会饿死 WPF 渲染线程→拖动露底狂闪;
        // 禁用后由此层接管:窗缘 6px 命中区(四边+四角),拖动中逐帧 SetWindowPos——
        // 渲染线程活着,不闪;无边框 UI 完整保留(无 DWM 玻璃边)。
        private void BuildResizeEdges(Grid host)
        {
            const int e = 12;   // 边宽(2026-10-21 8→12：无边框窗口没有可见边框可参照，8px 抓取带太窄，稍进一点就抓进标题栏变成移动窗口)
            var layer = new Grid { IsHitTestVisible = true };
            Panel.SetZIndex(layer, 60);
            _resizeEdgeLayer = layer;
            for (int i = 0; i < 3; i++) { layer.RowDefinitions.Add(new RowDefinition()); layer.ColumnDefinitions.Add(new ColumnDefinition()); }
            layer.RowDefinitions[0].Height = new GridLength(e); layer.RowDefinitions[2].Height = new GridLength(e);
            layer.ColumnDefinitions[0].Width = new GridLength(e); layer.ColumnDefinitions[2].Width = new GridLength(e);

            Action<Border, System.Windows.Input.Cursor, int, int> mk = (el, cur, cell, row) =>
            {
                el.Cursor = cur;
                el.Background = Brushes.Transparent;
                Grid.SetColumn(el, cell % 3); Grid.SetRow(el, row);
                el.MouseLeftButtonDown += (s2, e2) => StartEdgeDrag(el, e2, (cell % 3) - 1, row - 1);   // dx,dy ∈ {-1,0,1}
                layer.Children.Add(el);
            };
            // 四角
            mk(new Border(), System.Windows.Input.Cursors.SizeNWSE, 0, 0);
            mk(new Border(), System.Windows.Input.Cursors.SizeNESW, 2, 0);
            mk(new Border(), System.Windows.Input.Cursors.SizeNESW, 0, 2);
            mk(new Border(), System.Windows.Input.Cursors.SizeNWSE, 2, 2);
            // 四边(中段)
            mk(new Border(), System.Windows.Input.Cursors.SizeNS, 1, 0);
            mk(new Border(), System.Windows.Input.Cursors.SizeNS, 1, 2);
            _resizeEdgeLeftMid = new Border();
            mk(_resizeEdgeLeftMid, System.Windows.Input.Cursors.SizeWE, 0, 1);
            _resizeEdgeRightMid = new Border();
            mk(_resizeEdgeRightMid, System.Windows.Input.Cursors.SizeWE, 2, 1);
            // 窗口级隧道拖动(一次挂载;元素捕获法的替代)
            PreviewMouseMove += EdgeDragOnMove;
            PreviewMouseLeftButtonUp += EdgeDragOnUp;
            host.Children.Add(layer);
            // 整窗 1px 描边（2026-11-08 用户裁定恢复可见框线）：无边框窗口没有系统边框可参照，
            // 亮底应用贴在任意桌面背景上边缘全糊。1px Divider 发丝线勾出窗界，不抢命中
            // （IsHitTestVisible=false，resize 热区照旧）；最大化时贴屏幕工作区边缘，隐藏。
            _windowFrame = new Border
            {
                BorderThickness = new Thickness(1),
                BorderBrush = SettingsTheme.Divider,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
            };
            Panel.SetZIndex(_windowFrame, 59);   // 压内容、让 resize 热区（60）
            host.Children.Add(_windowFrame);
            Content = host;   // wrapper 替换为窗口内容(_root 已在其中)
        }

        /// <summary>整窗描边随窗口状态收放：最大化贴工作区边缘时隐藏，还原后恢复 1px。</summary>
        private void UpdateWindowFrame()
        {
            if (_windowFrame == null) return;
            _windowFrame.BorderThickness = WindowState == WindowState.Maximized
                ? new Thickness(0)
                : new Thickness(1);
        }

        /// <summary>把窗口位置钳回所在显示器工作区（2026-11-08）：无边框窗口靠自绘边缘层
        /// resize，窗口整体或左/上缘滑出屏幕后抓不到边（实测本次从 -18 DIP 启动，左缘
        /// resize 带不可达）。只动位置不动尺寸；宽高超工作区的极端场景对齐工作区左上。
        /// 整窗都在虚拟屏外 = 探针离屏窗（Left=-20000），不干预。</summary>
        internal void ClampWindowToWorkArea()
        {
            try
            {
                if (WindowState != WindowState.Normal) return;
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                var vs = System.Windows.Forms.SystemInformation.VirtualScreen;   // 物理px
                double dpi = 1.0;
                var src = System.Windows.Interop.HwndSource.FromHwnd(hwnd);
                if (src?.CompositionTarget != null) dpi = src.CompositionTarget.TransformToDevice.M11;
                double wDip = Width > 0 ? Width : ActualWidth;
                double hDip = Height > 0 ? Height : ActualHeight;
                if (wDip <= 0 || hDip <= 0) return;
                double lP = Left * dpi, tP = Top * dpi, wP = wDip * dpi, hP = hDip * dpi;
                if (lP + wP <= vs.Left || lP >= vs.Right || tP + hP <= vs.Top || tP >= vs.Bottom) return;
                var hMon = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
                var mi = new MONITORINFO();
                if (hMon == IntPtr.Zero || !GetMonitorInfo(hMon, mi)) return;
                double nl = Math.Max(mi.rcWork.left, Math.Min(lP, mi.rcWork.right - wP));
                double nt = Math.Max(mi.rcWork.top, Math.Min(tP, mi.rcWork.bottom - hP));
                if (Math.Abs(nl - lP) < 0.5 && Math.Abs(nt - tP) < 0.5) return;
                Left = nl / dpi;
                Top = nt / dpi;
                AppLogger.Info(string.Format("[frame] clamp {0:F0},{1:F0} -> {2:F0},{3:F0}", lP, tP, nl, nt));
            }
            catch { /* 钳制失败不影响启动 */ }
        }

        private System.Windows.Point _edgeDragStart;
        private double _edgeDragL, _edgeDragT, _edgeDragW, _edgeDragH;

        private void StartEdgeDrag(Border el, System.Windows.Input.MouseButtonEventArgs e2, int dx, int dy)
        {
            if (WindowState == WindowState.Maximized)
            {
                EdgeLog("START-BLOCKED state=" + WindowState);
                return;
            }
            e2.Handled = true;
            // 2026-10-21 定案：改走系统原生 resize（WM_SYSCOMMAND SC_SIZE 模态循环，无边框窗口
            // 标准做法）。自绘管线被否决的实证（黑匣子 %TEMP%\winagent-edge-drag.log）：按下✓
            // 首 move✓ 之后移动事件系统性饿死（2.2s 拖动仅 2 个 move），任何跟手算法无从谈起。
            // 系统循环自带鼠标捕获+原生丝滑+自动遵守 WM_GETMINMAXINFO 的 min/maxtrack
            // （已按 MinWidth / 虚拟屏×2 定制）；收尾属性同步见 WndProc 的 WM_EXITSIZEMOVE。
            int edge = (dy < 0) ? (dx < 0 ? 4 : dx > 0 ? 5 : 3)   // WMSZ_TOPLEFT/TOPRIGHT/TOP
                     : (dy > 0) ? (dx < 0 ? 7 : dx > 0 ? 8 : 6)   // WMSZ_BOTTOMLEFT/BOTTOMRIGHT/BOTTOM
                     : (dx < 0 ? 1 : 2);                          // WMSZ_LEFT/RIGHT
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var p = el.PointToScreen(e2.GetPosition(el));
            _edgeMovesAtStart = GuiTestRawMoves;
            EdgeLog(string.Format("START-SYS edge={0} pt={1:F0},{2:F0} base={3:F0},{4:F0} {5:F0}x{6:F0}",
                edge, p.X, p.Y, _edgeDragL, _edgeDragT, _edgeDragW, _edgeDragH));
            SendMessage(hwnd, 0x0112 /*WM_SYSCOMMAND*/, (IntPtr)(0xF000 | edge),
                (IntPtr)(((int)p.Y << 16) | ((int)p.X & 0xFFFF)));
            EdgeLog(string.Format("END-SYS rawMoves+={0} win={1:F0},{2:F0} {3:F0}x{4:F0}",
                GuiTestRawMoves - _edgeMovesAtStart,
                EdgeDragWinRect()[0], EdgeDragWinRect()[1], EdgeDragWinRect()[2], EdgeDragWinRect()[3]));
        }

        private int _edgeMovesAtStart;

        // ── 边框拖动黑匣子（2026-10-21 用户多报「不行」：真实输入链是探针唯一无法可靠复现的
        // 环节——模拟输入在共享桌面下延迟/丢失。落盘 %TEMP%\winagent-edge-drag.log，
        // 时间戳+事件+关键值；移动只记首条/每 20 条，防止刷屏。）──
        private static readonly object _edgeLogGate = new object();
        private int _edgeMoveLogCount;
        private void EdgeLog(string line)
        {
            try
            {
                lock (_edgeLogGate)
                    System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "winagent-edge-drag.log"),
                        DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + "\r\n");
            }
            catch { }
        }

        private bool _edgeDragging;
        private int _edgeDx, _edgeDy;
        private System.Windows.Rect? _edgeDragCur;   // 拖动中最新逻辑矩形（落定时一次性回写 WPF 属性）
        internal int GuiTestEdgeDragStarts, GuiTestEdgeDragMoves, GuiTestEdgeDragUps;   // 输入链计数（探针诊断断点）
        internal int GuiTestMinMaxHits, GuiTestMaxTrackWritten;   // WM_GETMINMAXINFO 命中/写出的 maxtrack（同上）
        internal int GuiTestRawMoves;   // 原始 WM_MOUSEMOVE 计数（黑匣子：真实拖动下移动事件是否到达）

        /// <summary>当前窗口几何（逻辑 DIP，GetWindowRect 物理像素 ÷ 设备缩放）——真值口径，
        /// 拖动中 WPF 的 Width/Left 属性不跟随原生 resize，不能用它们做基准。</summary>
        private double[] EdgeDragWinRect()
        {
            RECT r;
            GetWindowRect(new System.Windows.Interop.WindowInteropHelper(this).Handle, out r);
            double sx = 1, sy = 1;
            var src = System.Windows.PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                sx = src.CompositionTarget.TransformToDevice.M11;
                sy = src.CompositionTarget.TransformToDevice.M22;
            }
            if (sx <= 0) sx = 1;
            if (sy <= 0) sy = 1;
            return new[] { r.left / sx, r.top / sy, (r.right - r.left) / sx, (r.bottom - r.top) / sy };
        }

        private void EdgeDragOnMove(object sender, System.Windows.Input.MouseEventArgs e3)
        {
            if (!_edgeDragging) return;
            GuiTestEdgeDragMoves++;
            // 兜底：按键在窗外释放（窗口级隧道收不到 Up）时靠移动事件里的按键态收尾，
            // 否则拖动卡在"松手还在 resize"（2026-10-21）。
            if (e3.LeftButton == System.Windows.Input.MouseButtonState.Released) { EndEdgeDrag(); return; }
            var p = this.PointToScreen(e3.GetPosition(this));
            // PointToScreen 给物理像素，窗口 Left/Width 是逻辑 DIP——除以设备缩放把位移换算回
            // 逻辑量，否则 DPI>100% 机器上边框增速 ≠ 光标（边缘从指下滑走，2026-10-21）。
            double sx = 1, sy = 1;
            var src = System.Windows.PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                sx = src.CompositionTarget.TransformToDevice.M11;
                sy = src.CompositionTarget.TransformToDevice.M22;
            }
            if (sx <= 0) sx = 1;
            if (sy <= 0) sy = 1;
            _edgeMoveLogCount++;
            if (_edgeMoveLogCount == 1 || _edgeMoveLogCount % 20 == 0)
                EdgeLog(string.Format("MOVE#{0} btn={1} d=({2:F1},{3:F1})", _edgeMoveLogCount, e3.LeftButton,
                    (p.X - _edgeDragStart.X) / sx, (p.Y - _edgeDragStart.Y) / sy));
            // 只记最新位移，按渲染优先级合并应用：鼠标事件率(125Hz+)高于渲染帧率，逐事件同步
            // 赋属性=每事件全树重排、拖动发涩；排队到渲染层一帧至多应用一次，多次位移取最新
            // （2026-10-21 用户实测「不像原生丝滑」的根因修复）。
            _edgeDragPending = new System.Windows.Point((p.X - _edgeDragStart.X) / sx, (p.Y - _edgeDragStart.Y) / sy);
            if (!_edgeDragApplyQueued)
            {
                _edgeDragApplyQueued = true;
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _edgeDragApplyQueued = false;
                    if (!_edgeDragging) return;
                    try { ApplyEdgeDragDelta(_edgeDragPending.X, _edgeDragPending.Y); }
                    catch (Exception ex) { EdgeLog("APPLY-EX " + ex.Message); }
                }), System.Windows.Threading.DispatcherPriority.Render);
            }
        }

        private System.Windows.Point _edgeDragPending;
        private bool _edgeDragApplyQueued;

        /// <summary>按 _edgeDx/_edgeDy 与拖动位移（逻辑 DIP）算出窗口新矩形并应用——只赋 WPF
        /// 逻辑属性（内部自带 DPI 换算，与渲染节流配合）。迭代史（2026-10-21 用户实测+探针）：
        /// ①原生导入漏 EntryPoint→第一帧即抛；②原生+属性两套几何每帧打架（DPI>100% 晃动）；
        /// ③只走原生 SetWindowPos→真输入链后续移动事件丢失（按下能到、移动计数为 0，且共享
        /// 桌面下无法稳定复现），弃。终版回到属性路径 + 渲染优先级排队合并（一帧一次全树
        /// 重排），丝滑与正确性兼得。</summary>
        private void ApplyEdgeDragDelta(double dX, double dY)
        {
            double L = _edgeDragL, T = _edgeDragT, W = _edgeDragW, H = _edgeDragH;
            if (_edgeDx < 0) { L = System.Math.Min(_edgeDragL + dX, _edgeDragL + _edgeDragW - MinWidth); W = _edgeDragW - (L - _edgeDragL); }
            if (_edgeDx > 0) W = System.Math.Max(MinWidth, _edgeDragW + dX);
            if (_edgeDy < 0) { T = System.Math.Min(_edgeDragT + dY, _edgeDragT + _edgeDragH - MinHeight); H = _edgeDragH - (T - _edgeDragT); }
            if (_edgeDy > 0) H = System.Math.Max(MinHeight, _edgeDragH + dY);
            _edgeDragCur = new System.Windows.Rect(L, T, W, H);
            Left = L; Top = T; Width = W; Height = H;
            EdgeLog(string.Format("APPLY rect={0:F0},{1:F0} {2:F0}x{3:F0}", L, T, W, H));
        }

        /// <summary>边框拖动收尾：拖动中曾用过异步应用，收尾把最新逻辑矩形再对齐一次属性，
        /// 确保松手时 Width/Left 与真实几何一致（供下次拖动/布局取基准）。</summary>
        private void EndEdgeDrag()
        {
            _edgeDragging = false;
            var r = _edgeDragCur;
            _edgeDragCur = null;
            if (r.HasValue)
            {
                Left = r.Value.Left; Top = r.Value.Top;
                Width = r.Value.Width; Height = r.Value.Height;
            }
            EdgeLog("END cur=" + (r.HasValue
                ? string.Format("{0:F0},{1:F0} {2:F0}x{3:F0}", r.Value.Left, r.Value.Top, r.Value.Width, r.Value.Height)
                : "null") + " moves=" + _edgeMoveLogCount);
        }

        private void EdgeDragOnUp(object sender, System.Windows.Input.MouseButtonEventArgs e4)
        {
            GuiTestEdgeDragUps++;
            EndEdgeDrag();
        }

        /// <summary>拖窗内容冻结防闪:断 _inputHost 宽度绑定固定现值;停稳后恢复绑定(一次重排)。</summary>
        private void FreezeContentWidthDuringResize()
        {
            if (_inputHost == null) return;
            if (!_widthBindFrozen && _inputHost.ActualWidth > 0)
            {
                double cur = _inputHost.ActualWidth;
                System.Windows.Data.BindingOperations.ClearBinding(_inputHost, System.Windows.FrameworkElement.WidthProperty);
                _inputHost.Width = cur;
                _widthBindFrozen = true;
            }
            if (_resizeFreezeTimer == null)
            {
                _resizeFreezeTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(220)
                };
                _resizeFreezeTimer.Tick += (s2, e2) =>
                {
                    _resizeFreezeTimer.Stop();
                    if (!_widthBindFrozen) return;
                    _inputHost.Width = double.NaN;
                    _inputHost.SetBinding(System.Windows.FrameworkElement.WidthProperty,
                        new System.Windows.Data.Binding("ActualWidth") { Source = _rightDock, Converter = new ZCodeColumnWidthConverter() });
                    _widthBindFrozen = false;
                };
            }
            _resizeFreezeTimer.Stop();
            _resizeFreezeTimer.Start();
        }

        /// <summary>最大化切换：原生系统最大化/还原。（2026-10-16 曾有「联合最大化」——Excel
        /// 外挂伴随窗在场时宿主摆左半屏、伴随窗贴右半拼满屏幕；2026-11-05 插件退场后伴随窗
        /// 不复存在，联合路径删除，恒走原生最大化。）</summary>
        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        /// <summary>GuiTest(--capprobe)：真悬停窗口三钮并直读生效底色——hover「空白」修复
        /// （2026-10-07）的直读口。把真鼠标 SetCursorPos 移到钮中心（PointToScreen 换算
        /// 物理坐标，DPI 无关），150ms 步进等鼠标消息进泵、IsMouseOver 翻转后，逐钮直读
        /// Background/Foreground。断言：关闭钮 hover 红底(#FFE81123)白字、最小化钮灰底
        /// （非透明）。结果经 onDone 回调（前缀 RESULT=PASS/FAIL，UI 线程）。</summary>
        internal void GuiTestCaptionHoverProbe(Action<string> onDone)
        {
            var btns = new System.Windows.Controls.Button[3];
            int n = 0;
            foreach (System.Windows.Controls.Button b in _tabCaption.Children)
                if (n < 3) btns[n++] = b;
            var min = btns[0];
            var close = btns[2];
            var origin = new POINT();
            GetCursorPos(ref origin);   // 结束后还原光标
            var log = new System.Text.StringBuilder();
            string minBg = null, minFg = null, closeBg = null, closeFg = null;
            bool minHov = false;
            int step = 0, tries = 0;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            timer.Tick += (s, e) =>
            {
                switch (step)
                {
                    case 0: GuiTestHoverCenter(min); tries++; step = 1; return;
                    case 1:
                        if (!min.IsMouseOver && tries < 15) { GuiTestHoverCenter(min); tries++; return; }
                        // 鼠标随后要移去关闭钮，min 的读数必须此刻定格（IsMouseOver 是瞬时态）
                        minHov = min.IsMouseOver;
                        minBg = GuiTestBrushColor(min.Background);
                        minFg = GuiTestBrushColor(min.Foreground);
                        log.Append("min hover=").Append(minHov)
                           .Append(" bg=").Append(minBg)
                           .Append(" fg=").Append(minFg).Append("; ");
                        tries = 0; step = 2; return;
                    case 2: GuiTestHoverCenter(close); tries++; step = 3; return;
                    case 3:
                        if (!close.IsMouseOver && tries < 15) { GuiTestHoverCenter(close); tries++; return; }
                        closeBg = GuiTestBrushColor(close.Background);
                        closeFg = GuiTestBrushColor(close.Foreground);
                        log.Append("close hover=").Append(close.IsMouseOver)
                           .Append(" bg=").Append(closeBg)
                           .Append(" fg=").Append(closeFg);
                        timer.Stop();
                        SetCursorPos(origin.x, origin.y);
                        bool ok = close.IsMouseOver && closeBg == "#FFE81123" && closeFg == "#FFFFFFFF"
                                  && minHov && minBg != "#00FFFFFF";
                        onDone((ok ? "RESULT=PASS " : "RESULT=FAIL ") + log);
                        return;
                }
            };
            timer.Start();
        }

        /// <summary>GuiTest(--splitterprobe)：右栏拖动后窗口按钮出窗复现探针（2026-10-20 用户
        /// 实测"拖右栏边框改宽后，标题栏最小化/还原/关闭看不到"）。标题行 tabBorder 是
        /// ColumnSpan=3，宽=三列之和——GridSplitter 拖动把 mainArea 列0 从 Star 固化成 Pixel，
        /// 此后窗口宽度变化三列不再适配（无弹性列/无钳制），总和超出即右端出窗、按钮被裁。
        /// 场景A=模拟拖动固化后缩窗；场景B=窄窗公式宽开栏。按钮可见性=按钮组右缘（窗口本地
        /// DIP 坐标）≤ 窗口宽。步进 450ms（跨过 FreezeContentWidthDuringResize 的 220ms 恢复拍）。</summary>
        internal void GuiTestSplitterProbe(Action<string> onDone)
        {
            var log = new System.Text.StringBuilder();
            bool passA = false, passB = false;
            string dataA = "", dataB = "";
            int step = 0;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            // 按钮组右缘的窗口本地横坐标（PointFromScreen 双向换算，DPI 无关）
            Func<double> captionRight = () =>
            {
                var screenRight = _tabCaption.PointToScreen(new Point(_tabCaption.ActualWidth, 0));
                return PointFromScreen(screenRight).X;
            };
            Func<string> colsInfo = () =>
            {
                var cds = _mainAreaGrid.ColumnDefinitions;
                double sum = cds[0].ActualWidth + cds[1].ActualWidth + cds[2].ActualWidth;
                var r = _root.ColumnDefinitions;
                return $"cols=[{cds[0].ActualWidth:F0}|{cds[1].ActualWidth:F0}|{cds[2].ActualWidth:F0}] sum={sum:F0} gridW={_mainAreaGrid.ActualWidth:F0} root=[{r[0].ActualWidth:F0}{(r[0].Width.GridUnitType == GridUnitType.Star ? "*" : "")}|{r[1].ActualWidth:F0}|{r[2].ActualWidth:F0}{(r[2].Width.GridUnitType == GridUnitType.Star ? "*" : "")}] c0={cds[0].Width.GridUnitType} winW={ActualWidth:F0} btnRight={captionRight():F0}";
            };
            timer.Tick += (s, e) =>
            {
                try
                {
                    switch (step)
                    {
                        case 0:   // 大窗基线：Normal 1500×700，侧栏开右栏开
                            WindowState = WindowState.Normal;
                            Left = 40; Top = 40; Width = 1500; Height = 700;
                            if (!_sidebarOpen) SetSidebarOpen(true);
                            if (!_docPaneOpen) SetDocPaneOpen(true);
                            step = 1; return;
                        case 1:   // 基线读数
                            log.Append("base ").Append(colsInfo()).Append("; ");
                            step = 2; return;
                        case 2:   // 模拟修复后真实拖动的净效果：列2 固化 Pixel 记用户宽 + DragCompleted 把列0 还原 Star
                        {
                            var cds = _mainAreaGrid.ColumnDefinitions;
                            double grow = cds[0].ActualWidth - 420;
                            if (grow > 0)
                            {
                                cds[2].Width = new GridLength(cds[2].ActualWidth + grow, GridUnitType.Pixel);
                                _docPaneUserWidth = cds[2].Width.Value;   // DragCompleted 同款记录
                            }
                            cds[0].Width = new GridLength(1, GridUnitType.Star);   // DragCompleted 同款还原（旧代码此处固化 Pixel=bug 根源）
                            log.Append("afterDrag ").Append(colsInfo()).Append("; ");
                            step = 3; return;
                        }
                        case 3:   // 缩窗（右栏保持用户宽，窗口变窄）
                            Width = 1000;
                            step = 4; return;
                        case 4:
                        {
                            double r = captionRight();
                            passA = r <= ActualWidth - 2;   // 按钮组右缘须仍在窗内
                            dataA = colsInfo();
                            log.Append("A(shrink) ").Append(dataA).Append(" => ").Append(passA ? "in" : "OUT").Append("; ");
                            step = 5; return;
                        }
                        case 5:   // 复原列0 弹性，走窄窗公式宽开栏路径
                            _mainAreaGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                            _docPaneUserWidth = null;   // 逼公式宽
                            GuiTestForgetLayoutWidths();   // 清宽度记忆+实时比例：否则关/开回放或缩放会把刚拖的用户宽带回来（2026-11-04）
                            SetDocPaneOpen(false);
                            step = 6; return;
                        case 6:
                            SetDocPaneOpen(true);   // 窗口 1000 宽下公式宽开栏
                            step = 7; return;
                        case 7:
                        {
                            double r = captionRight();
                            passB = r <= ActualWidth - 2;
                            dataB = colsInfo();
                            log.Append("B(formula) ").Append(dataB).Append(" => ").Append(passB ? "in" : "OUT");
                            timer.Stop();
                            onDone((passA && passB ? "RESULT=PASS " : "RESULT=FAIL ") + log);
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    timer.Stop();
                    onDone("RESULT=FAIL exception@" + step + ": " + ex.Message + " " + log);
                }
            };
            timer.Start();
        }

        private static void GuiTestHoverCenter(System.Windows.FrameworkElement el)
        {
            var p = el.PointToScreen(new Point(el.ActualWidth / 2, el.ActualHeight / 2));
            SetCursorPos((int)p.X, (int)p.Y);
        }

        private delegate bool EnumChildProc(IntPtr h, IntPtr lp);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hwnd, EnumChildProc cb, IntPtr lp);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr h, out RECT r);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr h);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        /// <summary>泵空 dispatcher 到 SystemIdle（布局/渲染/输入全追帧）。同步调用栈里
        /// Dispatcher.Invoke 排不上队，须 PushFrame 跑泵——探针分步设列宽后用它逼出
        /// 每步的完整重排（含 WindowsFormsHost 的 HWND SetWindowPos）。</summary>
        private static void GuiTestPumpFrames(System.Windows.Threading.Dispatcher d)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            d.BeginInvoke(System.Windows.Threading.DispatcherPriority.SystemIdle,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        /// <summary>复刻 GridSplitter 拖动（2026-10-20 升级为真路由事件版）：合成鼠标在无人值守下
        /// 无法启动 GridSplitter 输入协议（IsMouseOver 依赖真实消息泵），但它的 DragStarted /
        /// DragDelta / DragCompleted 路由事件能直接驱动其内部 resize 实现，产品 handler 也照常
        /// 触发（列宽钳制 + 恢复 Star 列 + 记用户宽）。此前用"守恒设列宽"手写复刻漏掉了真机缺陷
        /// ——变宽侧在对侧列撞 MinWidth 后仍继续加宽，探针因此假 PASS。delta=会话列（列0）的
        /// 总位移，负=右栏拖宽。</summary>
        private void GuiTestEmulSplitterDrag(double delta)
        {
            var splitter = _docSplitter;
            if (splitter == null || _mainAreaGrid == null) return;
            const int steps = 15;
            splitter.RaiseEvent(new DragStartedEventArgs(0, 0));          // 新一次拖动（GridSplitter 从当前列宽重算）
            GuiTestPumpFrames(Dispatcher);
            for (int i = 1; i <= steps; i++)
            {
                splitter.RaiseEvent(new DragDeltaEventArgs(delta / steps, 0));   // 真 resize 实现 + 产品钳制 handler
                GuiTestPumpFrames(Dispatcher);
            }
            _docSplitter.RaiseEvent(new DragCompletedEventArgs(delta, 0, false));   // 真实 DragCompleted handler
            for (int i = 0; i < 3; i++) GuiTestPumpFrames(Dispatcher);
        }

        /// <summary>GuiTest(--termselprobe)：真宿主终端“选择/复制”端到端探针（2026-10-20 用户报终端
        /// 没有选择、复制）。在真窗口的 WindowsFormsHost 自绘画布上直投鼠标消息（不依赖真实光标/前台）：
        /// 拖选 → 双击选词 → 右键菜单 → Ctrl+C 键路径 → 剪贴板，逐项断言。</summary>
        internal void GuiTestTermSelectionProbe(Action<string> onDone)
        {
            var log = new System.Text.StringBuilder();
            var fails = new List<string>();
            Action<bool, string> check = (ok, tag) =>
            {
                if (!ok) fails.Add(tag);
                log.Append(ok ? "PASS " : "FAIL ").Append(tag).Append("; ");
            };

            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            int step = 0;
            timer.Tick += (s, e) =>
            {
                try
                {
                    if (step == 0)
                    {
                        WindowState = WindowState.Normal;
                        Left = 40; Top = 40; Width = 1400; Height = 720;
                        OpenSideTab("term", MakeTerminalPane, "终端");
                        ApplyDocPaneColumns(true);
                        step = 1;
                        return;
                    }
                    if (step == 1)
                    {
                        step = 2;
                        return;
                    }

                    timer.Stop();
                    var pane = _terminalPane;
                    var canvas = pane != null ? pane.GuiTestCanvas : null;
                    var screen = pane != null ? pane.GuiTestScreen : null;
                    if (canvas == null || screen == null || !canvas.IsHandleCreated)
                    {
                        log.Append("RESULT=FAIL:no-canvas");
                        onDone(log.ToString());
                        return;
                    }

                    check(canvas.Columns > 20 && canvas.RowsCount > 4,
                        "canvas-grid=" + canvas.Columns + "x" + canvas.RowsCount);
                    check(canvas.Width > 100 && canvas.Height > 100,
                        "canvas-size=" + canvas.Width + "x" + canvas.Height);

                    // 灌入确定内容（只写屏幕模型，不动 ConPTY，shell 不会被干扰）
                    screen.Process("\x1b[2J\x1b[H" + "SELPROBE_ALPHA beta gamma\r\nSELPROBE_SECOND line\r\n");
                    canvas.ClearSelection();
                    canvas.Refresh();

                    float cw = canvas.CharWidth, chh = canvas.CharHeight;
                    Func<int, int> cx = c => (int)(c * cw) + 1;
                    Func<int, int> cy = r => (int)(r * chh) + 1;
                    Func<int, int, IntPtr> lp = (x, y) => (IntPtr)((y << 16) | (x & 0xFFFF));
                    const int WM_LBUTTONDOWN = 0x0201;
                    const int WM_MOUSEMOVE = 0x0200;
                    const int WM_LBUTTONUP = 0x0202;
                    const int WM_LBUTTONDBLCLK = 0x0203;
                    var hwnd = canvas.Handle;

                    // ① 拖选 0..13 列 → SELPROBE_ALPHA
                    SendMessage(hwnd, WM_LBUTTONDOWN, (IntPtr)1, lp(cx(0), cy(0)));
                    SendMessage(hwnd, WM_MOUSEMOVE, (IntPtr)1, lp(cx(6), cy(0)));
                    SendMessage(hwnd, WM_MOUSEMOVE, (IntPtr)1, lp(cx(13), cy(0)));
                    SendMessage(hwnd, WM_LBUTTONUP, (IntPtr)0, lp(cx(13), cy(0)));
                    canvas.Refresh();
                    string sel = canvas.GetSelectedText();
                    check(sel == "SELPROBE_ALPHA", "drag-select=[" + sel + "]");

                    // ② 双击选词（真实消息序列：down/up/dblclk/up）
                    SendMessage(hwnd, WM_LBUTTONDOWN, (IntPtr)1, lp(cx(5), cy(1)));
                    SendMessage(hwnd, WM_LBUTTONUP, (IntPtr)0, lp(cx(5), cy(1)));
                    SendMessage(hwnd, WM_LBUTTONDBLCLK, (IntPtr)1, lp(cx(5), cy(1)));
                    SendMessage(hwnd, WM_LBUTTONUP, (IntPtr)0, lp(cx(5), cy(1)));
                    canvas.Refresh();
                    sel = canvas.GetSelectedText();
                    check(sel == "SELPROBE_SECOND", "dblclick-word=[" + sel + "]");

                    // ③ 右键菜单在位（复制/粘贴/全选/清除）
                    check(canvas.ContextMenuStrip != null && canvas.ContextMenuStrip.Items.Count >= 5,
                        "context-menu-items=" + (canvas.ContextMenuStrip != null ? canvas.ContextMenuStrip.Items.Count : 0));

                    // ④ Ctrl+C 键路径 → 剪贴板（备份并在事后恢复用户剪贴板）
                    string clipBackup = null;
                    bool hadClip = false;
                    try
                    {
                        hadClip = System.Windows.Forms.Clipboard.ContainsText();
                        if (hadClip) clipBackup = System.Windows.Forms.Clipboard.GetText();
                    }
                    catch { }
                    var onKeyDown = canvas.GetType().GetMethod("OnKeyDown",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (onKeyDown != null)
                        onKeyDown.Invoke(canvas, new object[]
                        {
                            new System.Windows.Forms.KeyEventArgs(
                                System.Windows.Forms.Keys.C | System.Windows.Forms.Keys.Control)
                        });
                    string clip = "";
                    try { clip = System.Windows.Forms.Clipboard.GetText(); } catch { }
                    check(clip == "SELPROBE_SECOND", "ctrlC-clipboard=[" + clip + "]");
                    try
                    {
                        if (hadClip && clipBackup != null) System.Windows.Forms.Clipboard.SetText(clipBackup);
                        else System.Windows.Forms.Clipboard.Clear();
                    }
                    catch { }

                    // (5) triple click on the same cell within 500ms = whole line
                    SendMessage(hwnd, WM_LBUTTONDBLCLK, (IntPtr)1, lp(cx(5), cy(1)));
                    SendMessage(hwnd, WM_LBUTTONUP, (IntPtr)0, lp(cx(5), cy(1)));
                    canvas.Refresh();
                    sel = canvas.GetSelectedText();
                    check(sel == "SELPROBE_SECOND line", "tripleclick-line=[" + sel + "]");
                    // (6) select all (same entry as Ctrl+Shift+A) spans both marker lines
                    canvas.SelectAll();
                    sel = canvas.GetSelectedText();
                    check(sel.Contains("SELPROBE_ALPHA") && sel.Contains("SELPROBE_SECOND"),
                        "selectall-chars=" + sel.Length);
                    // (7) Ctrl+C without selection must still forward ^C to the shell
                    canvas.ClearSelection();
                    string sentText = "";
                    Action<byte[]> grabInput = b2 => { if (b2 != null) sentText += System.Text.Encoding.ASCII.GetString(b2); };
                    canvas.Input += grabInput;
                    if (onKeyDown != null)
                        onKeyDown.Invoke(canvas, new object[]
                        {
                            new System.Windows.Forms.KeyEventArgs(
                                System.Windows.Forms.Keys.C | System.Windows.Forms.Keys.Control)
                        });
                    canvas.Input -= grabInput;
                    check(sentText.Length == 1 && (int)sentText[0] == 3,
                        "ctrlC-no-sel-bytes=" + sentText.Length
                            + (sentText.Length > 0 ? ",0x" + ((int)sentText[0]).ToString("X2") : ""));
                    log.Append("RESULT=").Append(fails.Count == 0 ? "PASS" : "FAIL:" + string.Join(",", fails.ToArray()));
                    onDone(log.ToString());
                }
                catch (Exception ex)
                {
                    try { timer.Stop(); } catch { }
                    log.Append("RESULT=FAIL:exception ").Append(ex.GetType().Name).Append(' ').Append(ex.Message);
                    onDone(log.ToString());
                }
            };
            timer.Start();
        }

        /// <summary>GuiTest(--termgitprobe)：终端里真敲 `git lg` 后屏幕模型取证（2026-10-20 用户报
        /// "输入 git lg 后上部有空行"）。dump 画布/模型尺寸、备用屏标志、光标、回看行数与前 N 行文本，
        /// 并把 ConPTY 原始字节流落盘——判断空行是 shell 真吐了空行（ESC[2J 之类）还是模型错位。</summary>
        internal void GuiTestTermGitProbe(string rawPath, Action<string> onDone)
        {
            var log = new System.Text.StringBuilder();
            var raw = new System.Text.StringBuilder();
            var rawGate = new object();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            int step = 0, ticks = 0;
            bool captured = false, sentGit = false, dumped = false, wheeled = false, wheelDumped = false, finishDumped = false;

            Action<string> finish = text =>
            {
                try { timer.Stop(); } catch { }
                log.Append(text);
                try
                {
                    string rawText;
                    lock (rawGate) rawText = raw.ToString();
                    System.IO.File.WriteAllText(rawPath, EscapeForLog(rawText), new System.Text.UTF8Encoding(false));
                    log.Append("\nRAW=").Append(rawPath).Append(" len=").Append(rawText.Length);
                }
                catch (Exception ex) { log.Append("\nRAW-WRITE-FAIL ").Append(ex.Message); }
                onDone(log.ToString());
            };

            timer.Tick += (s, e) =>
            {
                try
                {
                    ticks++;
                    if (ticks > 160) { finish("RESULT=FAIL:timeout"); return; }
                    if (step == 0)
                    {
                        WindowState = WindowState.Normal;
                        Left = 40; Top = 40; Width = 1400; Height = 760;
                        OpenSideTab("term", MakeTerminalPane, "终端");
                        ApplyDocPaneColumns(true);
                        step = 1;
                        return;
                    }
                    var pane = _terminalPane;
                    var canvas = pane != null ? pane.GuiTestCanvas : null;
                    var screen = pane != null ? pane.GuiTestScreen : null;
                    if (canvas == null || screen == null || !canvas.IsHandleCreated) return;

                    if (!captured)
                    {
                        var sess = pane.GuiTestSession;
                        if (sess != null)
                        {
                            sess.Output += t => { lock (rawGate) raw.Append(t); };
                            captured = true;
                            log.Append("session=ok; ");
                        }
                        return;
                    }

                    string flat = ScreenText(screen, screen.Rows);
                    if (!sentGit)
                    {
                        if (flat.IndexOf("PS ", StringComparison.Ordinal) < 0) return;
                        lock (rawGate) raw.Clear();       // 只留 git lg 之后的字节
                        pane.GuiTestSendInput("git lg\r");
                        sentGit = true;
                        log.Append("sent git lg at ticks=").Append(ticks).Append("; ");
                        return;
                    }

                    // git lg 之后：等输出稳定（命中已知 HEAD 或等满 ~20s）
                    if (!dumped && ticks < 40 && flat.IndexOf("7fcb1d3", StringComparison.Ordinal) < 0) return;

                    log.Append("\n[capture] ticks=").Append(ticks);
                    log.Append("\ncanvas=").Append(canvas.Columns).Append('x').Append(canvas.RowsCount)
                       .Append(" (").Append(canvas.Width).Append('x').Append(canvas.Height).Append("px)");
                    log.Append("\nmodel=").Append(screen.Cols).Append('x').Append(screen.Rows)
                       .Append(" scrollback=").Append(screen.ScrollbackCount)
                       .Append(" total=").Append(screen.TotalLines)
                       .Append(" alt=").Append(screen.IsAltScreen)
                       .Append(" cursor=(").Append(screen.CursorX).Append(',').Append(screen.CursorY).Append(')')
                       .Append(" viewOffset=").Append(screen.ViewOffset);
                    log.Append("\n--- viewport ---\n").Append(ScreenText(screen, screen.Rows));
                    if (screen.ScrollbackCount > 0)
                        log.Append("--- scrollback tail (last 12) ---\n")
                           .Append(AbsText(screen, Math.Max(0, screen.ScrollbackCount - 12), screen.ScrollbackCount - 1));
                    dumped = true;
                    if (!wheeled)
                    {   // 模拟滚轮向上：备用屏=OnMouseWheel 同路径（转 Up 方向键交 less 滚）；
                        // 主屏=直接回看（ScrollBy）。两条路径都可能撞出「上方黑色区域」。
                        if (screen.IsAltScreen) pane.GuiTestSendInput("\x1b[A\x1b[A\x1b[A");
                        else { screen.ScrollBy(12); canvas.Invalidate(); }
                        wheeled = true;
                        return;
                    }
                    if (!wheelDumped)
                    {   // 黑块取证（像素级+模型级）：
                        // ①DrawToBitmap 采样顶/中/底行中心像素——黑是不是真画出来了；
                        // ②顶部各行 Bg 码直方图——黑来自哪个属性码。
                        GuiTestPumpFrames(Dispatcher);
                        var bgT = canvas.GuiTestThemeBg;
                        log.Append("\n--- after wheel-up --- isDark=").Append(UI.Wpf.SettingsTheme.IsDark)
                           .Append(" themeBg=#").Append(bgT.R.ToString("X2")).Append(bgT.G.ToString("X2")).Append(bgT.B.ToString("X2"))
                           .Append(" alt=").Append(screen.IsAltScreen).Append(" viewOffset=").Append(screen.ViewOffset);
                        try
                        {
                            using (var bmp = new System.Drawing.Bitmap(canvas.Width, canvas.Height))
                            {
                                canvas.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, canvas.Width, canvas.Height));
                                int xM = canvas.Width / 2;
                                for (int yy = 2; yy < canvas.Height; yy += Math.Max(1, canvas.Height / 10))
                                {
                                    var px = bmp.GetPixel(xM, yy);
                                    log.Append("\npx y=").Append(yy).Append(" #")
                                       .Append(px.R.ToString("X2")).Append(px.G.ToString("X2")).Append(px.B.ToString("X2"));
                                }
                            }
                        }
                        catch (Exception ex2) { log.Append("\npixelfail ").Append(ex2.Message); }
                        for (int y = 0; y < Math.Min(6, screen.Rows); y++)
                        {
                            var hist = new Dictionary<int, int>();
                            var txt = new System.Text.StringBuilder();
                            for (int x = 0; x < screen.Cols; x++)
                            {
                                var c = screen.CellAtView(y, x);
                                int n; hist.TryGetValue(c.Bg, out n);
                                hist[c.Bg] = n + 1;
                                if (txt.Length < 44 && c.Code != 0 && c.Code != ' ') txt.Append((char)c.Code);
                            }
                            log.Append("\nrow").Append(y).Append(" bg:");
                            foreach (var kv in hist)
                                log.Append(kv.Key == -1 ? "def" : kv.Key.ToString()).Append('x').Append(kv.Value).Append(' ');
                            log.Append("txt=").Append(txt);
                        }
                        {   // 回归门：整屏走查擦除快照——回看里应能找到被擦掉的命令行回声 "> git lg"
                            // （提交信息文本可能含 "git lg" 但不含 "> git lg" 前缀口径）
                            log.Append("\nSnapDbg begin=").Append(screen.DbgSnapBegin)
                               .Append(" commit=").Append(screen.DbgSnapCommit)
                               .Append(" discard=").Append(screen.DbgSnapDiscard)
                               .Append(" erasedMax=").Append(screen.DbgSnapErasedMax)
                               .Append(" pending=").Append(screen.DbgSnapPending)
                               .Append(" erasedNow=").Append(screen.DbgErasedNow)
                               .Append(" rows=").Append(screen.Rows).Append("; ");
                            bool echoFound = false;
                            for (int i = 0; i < screen.ScrollbackCount && !echoFound; i++)
                            {
                                var segE = screen.GetLineByAbs(i);
                                var sbE = new System.Text.StringBuilder();
                                for (int x = 0; x < segE.Count && sbE.Length < 60; x++)
                                {
                                    var cc = segE.Array[segE.Offset + x];
                                    if (cc.Code != 0) sbE.Append((char)cc.Code);
                                }
                                if (sbE.ToString().Contains("> git lg")) echoFound = true;
                            }
                            log.Append("\nGATE echoInScrollback ").Append(echoFound ? "PASS" : "FAIL");
                        }
                        {   // 回归门：回看连续空行折叠——最大连续空行 run ≤ 1（滚动回看应见真实内容）
                            int runB = 0, maxRunB = 0;
                            for (int i = 0; i < screen.ScrollbackCount; i++)
                            {
                                bool blank = true;
                                var segB = screen.GetLineByAbs(i);
                                for (int x = 0; x < segB.Count; x++)
                                {
                                    var cc = segB.Array[segB.Offset + x];
                                    if ((cc.Code != ' ' && cc.Code != 0) || cc.IsWideLead || cc.IsWideTail) { blank = false; break; }
                                }
                                runB = blank ? runB + 1 : 0;
                                if (runB > maxRunB) maxRunB = runB;
                            }
                            log.Append("\nGATE blankCollapse maxRun=").Append(maxRunB).Append(maxRunB <= 1 ? " PASS" : " FAIL");
                        }
                        {   // 回归门：设黑底(0号黑)+整屏擦除(BCE)——亮色模式下不得呈现黑带
                            screen.Process("\x1b[m\x1b[40m\x1b[2J\x1b[m");
                            // 同门补写入型：设黑底后直接写空格文本行（conhost 的另一条黑底假设路径）
                            var sp = new string(' ', screen.Cols);
                            screen.Process("\x1b[40m" + sp + "\r\n" + sp + "\r\n\x1b[m");
                            canvas.Invalidate();
                            GuiTestPumpFrames(Dispatcher);
                            int bad = 0;
                            try
                            {
                                using (var bmp2 = new System.Drawing.Bitmap(canvas.Width, canvas.Height))
                                {
                                    canvas.DrawToBitmap(bmp2, new System.Drawing.Rectangle(0, 0, canvas.Width, canvas.Height));
                                    int xM2 = canvas.Width / 2;
                                    for (int yy = 2; yy < canvas.Height; yy += Math.Max(1, canvas.Height / 25))   // 逐行横扫：文字字形像素稀疏，行内主题底占比过半即过
                                    {
                                        int hit = 0, tot = 0;
                                        for (int xx = (int)(canvas.Width * 0.1); xx < canvas.Width * 0.9; xx += Math.Max(1, canvas.Width / 20))
                                        {
                                            tot++;
                                            var px = bmp2.GetPixel(xx, yy);
                                            if (Math.Abs(px.R - bgT.R) <= 24 && Math.Abs(px.G - bgT.G) <= 24 && Math.Abs(px.B - bgT.B) <= 24) hit++;
                                        }
                                        if (tot > 0 && hit * 2 < tot) bad++;   // 行内主题底不足半 = 黑带/整行异色
                                    }
                                }
                            }
                            catch (Exception ex3) { log.Append("\nerasePixelfail ").Append(ex3.Message); bad = -1; }
                            log.Append("\nGATE eraseLight ").Append(bad == 0 ? "PASS" : "FAIL(" + bad + ")");
                        }
                        wheelDumped = true;
                        pane.GuiTestSendInput("q\r\x0c");   // q+回车 + Ctrl+L（用户路径：退出/清屏链）
                        return;
                    }
                    if (wheelDumped && !finishDumped)
                    {   // 回归门：清屏链后历史仍在——3J 不再抹回看，滚回应有多屏内容
                        GuiTestPumpFrames(Dispatcher);
                        GuiTestPumpFrames(Dispatcher);
                        var sbAll = new System.Text.StringBuilder();
                        for (int i = 0; i < screen.ScrollbackCount; i++)
                        {
                            var segF = screen.GetLineByAbs(i);
                            for (int x = 0; x < segF.Count; x++)
                            {
                                var cc = segF.Array[segF.Offset + x];
                                if (cc.Code != 0) sbAll.Append((char)cc.Code);
                            }
                            sbAll.Append('\n');
                        }
                        var flatSb = sbAll.ToString();
                        {   // 取证：显式底色码/反显属性行扫描（用户：有些行显示黑色行——定位是谁带的色）
                            var offenders = new Dictionary<string, int>();
                            string sampleText = null; int sampleBg = -999, sampleInv = 0;
                            for (int i = 0; i < screen.TotalLines; i++)
                            {
                                var segX = screen.GetLineByAbs(i);
                                int rowBg = -1, rowInv = 0;
                                var rowTxt = new System.Text.StringBuilder();
                                for (int x = 0; x < segX.Count; x++)
                                {
                                    var cx = segX.Array[segX.Offset + x];
                                    if (cx.Bg != -1) rowBg = cx.Bg;
                                    if ((cx.Attr & UI.Terminal.TermAttr.Inverse) != 0) rowInv++;
                                    if (rowTxt.Length < 40 && cx.Code != 0 && cx.Code != ' ') rowTxt.Append((char)cx.Code);
                                }
                                if (rowBg != -1 || rowInv > 0)
                                {
                                    string key = "bg=" + rowBg + " inv=" + (rowInv > 0 ? 1 : 0);
                                    int n2; offenders.TryGetValue(key, out n2); offenders[key] = n2 + 1;
                                    if (sampleText == null) { sampleText = rowTxt.ToString(); sampleBg = rowBg; sampleInv = rowInv; }
                                }
                            }
                            log.Append("\nBLKSCAN ");
                            foreach (var kv2 in offenders) log.Append(kv2.Key).Append('x').Append(kv2.Value).Append(' ');
                            if (sampleText != null) log.Append("sample bg=").Append(sampleBg).Append(" inv=").Append(sampleInv).Append(" txt=").Append(sampleText);
                        }
                        bool hasEcho = flatSb.Contains("> git lg");
                        bool hasOutput = flatSb.Contains("终端:");
                        log.Append("\nGATE historySurvivesClear echo=").Append(hasEcho)
                           .Append(" output=").Append(hasOutput).Append(" sbRows=").Append(screen.ScrollbackCount)
                           .Append((hasEcho && hasOutput) ? " PASS" : " FAIL");
                        finishDumped = true;
                        finish("RESULT=DUMPED");
                        return;
                    }
                    finish("RESULT=DUMPED");
                }
                catch (Exception ex)
                {
                    finish("RESULT=FAIL:exception " + ex.GetType().Name + " " + ex.Message);
                }
            };
            timer.Start();
        }

        private static string ScreenText(UI.Terminal.VtScreen scr, int rows)
        {
            var sb = new System.Text.StringBuilder();
            for (int y = 0; y < rows; y++) sb.Append(LineOf(scr.GetViewLine(y), y));
            return sb.ToString();
        }

        private static string AbsText(UI.Terminal.VtScreen scr, int fromAbs, int toAbs)
        {
            var sb = new System.Text.StringBuilder();
            for (int r = fromAbs; r <= toAbs; r++) sb.Append(LineOf(scr.GetLineByAbs(r), r));
            return sb.ToString();
        }

        private static string LineOf(System.ArraySegment<UI.Terminal.TermCell> seg, int label)
        {
            var line = new System.Text.StringBuilder();
            for (int i = 0; i < seg.Count; i++)
            {
                var c = seg.Array[seg.Offset + i];
                if (c.IsWideTail) continue;
                if (c.Code == 0) line.Append(' ');
                else if (c.Code < 0x10000) line.Append((char)c.Code);
                else line.Append(char.ConvertFromUtf32(c.Code));
            }
            return label.ToString().PadLeft(2) + "|" + line.ToString().TrimEnd() + "|\n";
        }

        private static string EscapeForLog(string s)
        {
            if (s == null) return "null";
            var b = new System.Text.StringBuilder();
            foreach (var c in s)
            {
                if (c == '\x1b') b.Append("<ESC>");
                else if (c == '\r') b.Append("<CR>");
                else if (c == '\n') b.Append("<LF>\n");
                else if (c < 32) b.Append('<').Append((int)c).Append('>');
                else b.Append(c);
            }
            return b.ToString();
        }

        /// <summary>GuiTest(--termcoverprobe)：终端页签拖动 resize 后窗口按钮可见性组合扫描
        /// （2026-10-20 用户三报"就是看不到这几个按钮，原因自己查"——覆盖一切可能导致
        /// 三颗窗口按钮消失的路径）。真合成拖动（走 GridSplitter 真实协议，含 DragCompleted
        /// 还原逻辑）× 常态操作组合：拖宽/拖窄右栏、右栏最大化/还原、窗口最大化/
        /// 还原、最大化态拖动、缩窗至 MinWidth、Ctrl+D 开关右栏——每步后断言：按钮组右缘在
        /// 窗内 + 枚举主窗全部子 HWND（GetWindowRect 物理像素，与 PointToScreen 同坐标系）
        /// 无人覆盖按钮矩形 + 标题行高>10 未塌缩。任一步失败记 FIRST-FAIL。</summary>
        internal void GuiTestTermCoverProbe(Action<string> onDone)
        {
            var log = new System.Text.StringBuilder();
            int step = 0;
            var covers = new List<string>();
            Func<string> btnInfo = () =>
            {
                covers.Clear();
                var tl = _tabCaption.PointToScreen(new Point(0, 0));
                var br = _tabCaption.PointToScreen(new Point(_tabCaption.ActualWidth, _tabCaption.ActualHeight));
                var hwnd = new WindowInteropHelper(this).Handle;
                int overlapped = 0;
                EnumChildWindows(hwnd, (h, lp) =>
                {
                    RECT r;
                    GetWindowRect(h, out r);
                    bool vis = IsWindowVisible(h);
                    bool inter = r.left < br.X && r.right > tl.X && r.top < br.Y && r.bottom > tl.Y;
                    if (inter)
                    {
                        overlapped++;
                        covers.Add(string.Format("hwnd=0x{0:X} vis={1} rect=({2},{3})-({4},{5})",
                            h.ToInt64(), vis, r.left, r.top, r.right, r.bottom));
                    }
                    return true;
                }, IntPtr.Zero);
                return string.Format("btn=({0:F0},{1:F0})-({2:F0},{3:F0}) winW={4:F0} rowH={5:F0} overlap={6} docCol={7:F0} sum={8:F0} slot={9:F0}",
                    tl.X, tl.Y, br.X, br.Y, ActualWidth, _tabBorder.ActualHeight, overlapped,
                    _mainAreaGrid.ColumnDefinitions[2].ActualWidth,
                    _mainAreaGrid.ColumnDefinitions[0].ActualWidth + _mainAreaGrid.ColumnDefinitions[1].ActualWidth + _mainAreaGrid.ColumnDefinitions[2].ActualWidth,
                    MainAreaSlotWidth());
            };
            // 每步全量断言：按钮组右缘在窗内 + 无子 HWND 覆盖按钮 + 标题行未塌缩 +
            // 按钮组自身健在（宽度>100 且子元素≥3——Children 被清空时矩形退化为一点，
            // 右缘断言恒真，会假 PASS）
            bool GuiTestCoverOk()
            {
                btnInfo();   // 顺带刷新 covers
                var br2 = _tabCaption.PointToScreen(new Point(_tabCaption.ActualWidth, 0));
                return PointFromScreen(br2).X <= ActualWidth - 2
                    && _tabBorder.ActualHeight > 10
                    && covers.Count == 0
                    && _tabCaption.ActualWidth > 100
                    && _tabCaption.Children.Count >= 3;
            }
            string stepFail = null;
            Action<string> guard = tag =>
            {
                if (stepFail == null && !GuiTestCoverOk()) stepFail = tag + " " + btnInfo();
            };
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (s, e) =>
            {
                try
                {
                    switch (step)
                    {
                        case 0:   // 大窗 + 开终端页签
                            WindowState = WindowState.Normal;
                            Left = 40; Top = 40; Width = 1500; Height = 700;
                            OpenSideTab("term", MakeTerminalPane, "终端");
                            ApplyDocPaneColumns(true);
                            step = 1; return;
                        case 1:   // 等 ConPTY 首屏
                            log.Append("base ").Append(btnInfo()).Append("; ");
                            step = 2; return;
                        case 2:   // 拖宽右栏：先正常 200px，再"过拖"1200px（用户实测那种拖到聊天区
                                  // 撞下限后还继续拖的动作——旧版此处三列和溢出、按钮被推出窗）
                            GuiTestEmulSplitterDrag(-200);
                            log.Append("dragWide ").Append(btnInfo()).Append("; ");
                            guard("dragWide");
                            GuiTestEmulSplitterDrag(-1200);
                            log.Append("overDrag ").Append(btnInfo()).Append("; ");
                            guard("overDrag");
                            step = 3; return;
                        case 3:   // 拖窄右栏 150px
                            GuiTestEmulSplitterDrag(150);
                            log.Append("dragNarrow ").Append(btnInfo()).Append("; ");
                            guard("dragNarrow");
                            step = 4; return;
                        case 4:   // 右栏最大化（收侧栏+会话压下限+右栏铺满；原 ⛶ 钮已撤，逻辑直调保回归）
                            SetDocPaneMaximized(true);
                            GuiTestPumpFrames(Dispatcher);
                            log.Append("docMax ").Append(btnInfo()).Append("; ");
                            guard("docMax");
                            step = 5; return;
                        case 5:   // 还原（原 ⛶ 钮再点）
                            SetDocPaneMaximized(false);
                            GuiTestPumpFrames(Dispatcher);
                            log.Append("docRestore ").Append(btnInfo()).Append("; ");
                            guard("docRestore");
                            step = 6; return;
                        case 6:   // 窗口最大化（用户常态）
                            WindowState = WindowState.Maximized;
                            step = 7; return;
                        case 7:
                            log.Append("winMax ").Append(btnInfo()).Append("; ");
                            guard("winMax");
                            step = 8; return;
                        case 8:   // 最大化态下拖动右栏（拖宽 120）
                            GuiTestEmulSplitterDrag(-120);
                            log.Append("winMaxDrag ").Append(btnInfo()).Append("; ");
                            guard("winMaxDrag");
                            step = 9; return;
                        case 9:   // 窗口还原
                            WindowState = WindowState.Normal;
                            step = 10; return;
                        case 10:
                            log.Append("winRestore ").Append(btnInfo()).Append("; ");
                            guard("winRestore");
                            step = 11; return;
                        case 11:  // 缩窗贴 MinWidth（三栏全开下限 1031）
                            Width = 1000;
                            step = 12; return;
                        case 12:
                            log.Append("shrink(winW=").Append(ActualWidth.ToString("F0")).Append(") ").Append(btnInfo()).Append("; ");
                            guard("shrink");
                            step = 13; return;
                        case 13:  // Ctrl+D 关右栏
                            SetDocPaneOpen(false);
                            GuiTestPumpFrames(Dispatcher);
                            log.Append("docClose ").Append(btnInfo()).Append("; ");
                            guard("docClose");
                            step = 14; return;
                        case 14:  // Ctrl+D 再开
                            SetDocPaneOpen(true);
                            GuiTestPumpFrames(Dispatcher);
                            log.Append("docReopen ").Append(btnInfo());
                            guard("docReopen");
                            step = 15; return;
                        case 15:
                        {
                            bool ok = stepFail == null && GuiTestCoverOk();
                            timer.Stop();
                            onDone((ok ? "RESULT=PASS " : "RESULT=FAIL ") + log +
                                (stepFail != null ? " FIRST-FAIL@" + stepFail : "") +
                                (covers.Count > 0 ? " COVERED-BY: " + string.Join(" | ", covers) : ""));
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    timer.Stop();
                    onDone("RESULT=FAIL exception@" + step + ": " + ex.Message + " " + log);
                }
            };
            timer.Start();
        }

        private static string GuiTestBrushColor(System.Windows.Media.Brush b)
            => b is System.Windows.Media.SolidColorBrush scb ? scb.Color.ToString()
             : (b == null ? "null" : b.GetType().Name);

        /// <summary>GuiTest(--edgeresizeprobe)：窗口边框 resize 失灵取证（不调 LLM）。三路定位：
        /// ①结构——自绘边缘层（Content 末子、ZIndex=60、3x3 网格 8 命中条）健在；
        /// ②命中——8 个边缘点（四边中点+四角）WPF HitTest 落在边缘层内 + 无子 HWND（airspace，
        /// WinFormsHost 矩形盖条）含这些点；③拖动——绕过鼠标直调 ApplyEdgeDragDelta，右/左缘
        /// 各 ±60 后 Width 实变。覆盖默认（都显示）与只右栏两布局。任一失败给 FIRST-FAIL+细节。</summary>
        internal void GuiTestEdgeResizeProbe(Action<string> onDone)
        {
            var log = new System.Text.StringBuilder();
            var fails = new List<string>();
            Action<bool, string> check = (ok, tag) => { if (!ok) fails.Add(tag); log.Append(ok ? "PASS " : "FAIL ").Append(tag).Append("; "); };

            // 8 边缘点（窗口逻辑坐标）：四边中点+四角
            Func<string> hitInfo = () =>
            {
                double W = ActualWidth, H = ActualHeight;
                var pts = new[]
                {
                    new Point(W / 2, 4), new Point(W / 2, H - 4),          // 上/下边中点
                    new Point(4, H / 2), new Point(W - 4, H / 2),          // 左/右边中点
                    new Point(4, 4), new Point(W - 4, 4), new Point(4, H - 4), new Point(W - 4, H - 4),   // 四角
                };
                var names = new[] { "top", "bottom", "left", "right", "tl", "tr", "bl", "br" };
                var sb = new System.Text.StringBuilder();
                // 边缘层引用：Content(Grid) 的末子
                var layer = (Content as Grid)?.Children.OfType<Grid>().LastOrDefault();
                var hwndRoot = new WindowInteropHelper(this).Handle;
                for (int i = 0; i < pts.Length; i++)
                {
                    // ① WPF 命中：命中可视树上溯应到达边缘层
                    var hit = System.Windows.Media.VisualTreeHelper.HitTest(this, pts[i]);
                    bool inLayer = false;
                    var v = hit?.VisualHit;
                    while (v != null) { if (v == layer) { inLayer = true; break; } v = System.Windows.Media.VisualTreeHelper.GetParent(v); }
                    // ② HWND airspace：可见子 HWND 矩形含该点（WinFormsHost 永远压 WPF 之上）
                    var sp = PointToScreen(pts[i]);
                    string hwndCulprit = null;
                    EnumChildWindows(hwndRoot, (h, lp) =>
                    {
                        if (hwndCulprit != null || !IsWindowVisible(h)) return true;
                        RECT r; GetWindowRect(h, out r);
                        if (r.left <= sp.X + 1 && r.right >= sp.X - 1 && r.top <= sp.Y + 1 && r.bottom >= sp.Y - 1)
                        {
                            var cn = new System.Text.StringBuilder(64);
                            GetClassName(h, cn, 64);
                            hwndCulprit = string.Format("{0}@({1},{2})-({3},{4})", cn, r.left, r.top, r.right, r.bottom);
                        }
                        return true;
                    }, IntPtr.Zero);
                    sb.Append(names[i]).Append('=')
                      .Append(inLayer ? "wpf" : "wpf-miss")
                      .Append(hwndCulprit != null ? "/HWND!" + hwndCulprit : "").Append(' ');
                }
                return sb.ToString();
            };
            Action<string> assertHits = tag =>
            {
                string info = hitInfo();
                bool ok = !info.Contains("miss") && !info.Contains("!");
                check(ok, tag + "(" + info + ")");
            };
            // 拖动数学体直测：按 StartEdgeDrag 同款置基准（真值口径），直调 ApplyEdgeDragDelta，
            // 断言用原生 GetWindowRect（÷缩放=逻辑）——拖动中 WPF 属性不逐帧跟随，不能拿它当真值；
            // EndEdgeDrag 真实收尾后属性须与真值对齐；再泵一轮断稳态（两套几何每帧打架的
            // 「不停晃动」只断终值拦不住）
            Action<int, double, string> dragTest = (dx, dX, tag) =>
            {
                var r0 = EdgeDragWinRect();
                _edgeDragging = true; _edgeDx = dx; _edgeDy = 0;
                _edgeDragL = r0[0]; _edgeDragT = r0[1]; _edgeDragW = r0[2]; _edgeDragH = r0[3];
                _edgeDragCur = null;
                _edgeDragStart = PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));
                ApplyEdgeDragDelta(dX, 0);
                GuiTestPumpFrames(Dispatcher);
                var r1 = EdgeDragWinRect();
                double dw = r1[2] - r0[2];
                check(Math.Abs(dw - Math.Abs(dX)) <= 2, string.Format("{0} dw={1:F0}(want {2:F0}) minW={3:F0}", tag, dw, dX, MinWidth));
                EndEdgeDrag();   // 真实收尾路径（属性一次性回写）
                GuiTestPumpFrames(Dispatcher);
                check(Math.Abs(Width - r1[2]) < 2 && Math.Abs(ActualWidth - r1[2]) < 2,
                    string.Format("{0}-propSync W={1:F1} actual={2:F1} real={3:F1}", tag, Width, ActualWidth, r1[2]));
                var r2 = EdgeDragWinRect();
                check(Math.Abs(r2[2] - r1[2]) < 0.5 && Math.Abs(r2[0] - r1[0]) < 0.5,
                    string.Format("{0}-stable dw2={1:F1} dl={2:F1}", tag, r2[2] - r1[2], r2[0] - r1[0]));
                Left = r0[0]; Top = r0[1]; Width = r0[2]; Height = r0[3];   // 还原
                GuiTestPumpFrames(Dispatcher);
            };

            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            int step = 0;
            POINT _probeOrigin = default(POINT); int _probeEdgeX = 0, _probeEdgeY = 0; double _probeW0 = 0;
            int[] _probeCnt0 = { 0, 0, 0 };
            timer.Tick += (s, e) =>
            {
                try
                {
                    switch (step)
                    {
                        case 0:   // 常态窗口 + 默认布局（都显示）
                            WindowState = WindowState.Normal;
                            Left = 60; Top = 60; Width = 1300; Height = 700;
                            step = 1; return;
                        case 1:
                        {
                            double dpi = 1;
                            var src = System.Windows.PresentationSource.FromVisual(this);
                            if (src != null && src.CompositionTarget != null) dpi = src.CompositionTarget.TransformToDevice.M11;
                            log.Append("state: ").Append(WindowState)
                                .Append(" resizeMode=").Append(ResizeMode)
                                .Append(" W=").Append(ActualWidth.ToString("F0")).Append(" minW=").Append(MinWidth.ToString("F0"))
                                .Append(" maxW=").Append(MaxWidth.ToString("F0")).Append(" dpi=").Append(dpi.ToString("F2")).Append("; ");
                            var wrap = Content as Grid;
                            var layer = wrap?.Children.OfType<Grid>().LastOrDefault();
                            check(wrap != null && wrap.Children.Count == 2 && layer != null
                                && System.Windows.Controls.Panel.GetZIndex(layer) == 60 && layer.Children.Count == 8,
                                "layer(children=" + (layer?.Children.Count.ToString() ?? "null") + ")");
                            assertHits("hits-default");
                            step = 2; return;
                        }
                        case 2:   // 右缘拖宽 60、左缘拖宽 60（默认布局）
                            dragTest(1, 60, "dragRight-default");
                            dragTest(-1, -60, "dragLeft-default");
                            {   // 大幅外拖（回归门）：+400 逻辑像素应全量到位——曾默认 ptMaxTrackSize
                                  // （工作区+边框余量）把总宽钳在 ~1554 DIP，要 400 只得 254
                                  // （2026-10-21 用户「往外拖只能拖动一点点」），WndProc 已放开到虚拟屏×2
                                var rb = EdgeDragWinRect();
                                _edgeDragging = true; _edgeDx = 1; _edgeDy = 0;
                                _edgeDragL = rb[0]; _edgeDragT = rb[1]; _edgeDragW = rb[2]; _edgeDragH = rb[3];
                                _edgeDragCur = null;
                                _edgeDragStart = PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));
                                ApplyEdgeDragDelta(400, 0);
                                _edgeDragging = false;
                                GuiTestPumpFrames(Dispatcher);
                                var ra = EdgeDragWinRect();
                                var waP = SystemParameters.WorkArea;
                                log.Append("minmax hits=").Append(GuiTestMinMaxHits)
                                    .Append(" maxTrackW=").Append(GuiTestMaxTrackWritten).Append("; ");
                                check(Math.Abs((ra[2] - rb[2]) - 400) <= 6,
                                    string.Format("bigGrow dw={0:F0}(want 400) clampToW={1:F0} wa={2:F0}x{3:F0}",
                                        ra[2] - rb[2], ra[2], waP.Width, waP.Height));
                                Left = rb[0]; Top = rb[1]; Width = rb[2]; Height = rb[3];
                                GuiTestPumpFrames(Dispatcher);
                            }
                            step = 3; return;
                        case 3:   // 只右栏布局（中栏收起——2026-10-20 新态）重复命中+拖动
                            SetDocPaneOpen(true);
                            SetChatPaneOpen(false);
                            GuiTestPumpFrames(Dispatcher);
                            assertHits("hits-onlyRight");
                            dragTest(1, 60, "dragRight-onlyRight");
                            SetChatPaneOpen(true);   // 还原布局
                            GuiTestPumpFrames(Dispatcher);
                            step = 4; return;
                        case 4:
                        {   // 真鼠标全链路（数学体探针拦不住输入链断点）：真按下→真移动→断言拖动中。
                            // 先取事实：NCHITTEST（点该是 HTCLIENT=1）+ WindowFromPoint（点归属——
                            // 探针窗可能被宿主等窗口盖住，真点击被偷则事件计数恒 0，须区分定位）。
                            var hwndP = new WindowInteropHelper(this).Handle;
                            SetForegroundWindow(hwndP);
                            GuiTestPumpFrames(Dispatcher);
                            _probeOrigin = new POINT(); GetCursorPos(ref _probeOrigin);
                            RECT pr; GetWindowRect(hwndP, out pr);
                            _probeEdgeX = pr.right - 3; _probeEdgeY = (pr.top + pr.bottom) / 2;
                            _probeW0 = EdgeDragWinRect()[2];
                            _probeCnt0 = new[] { GuiTestEdgeDragStarts, GuiTestEdgeDragMoves, GuiTestEdgeDragUps };
                            var nch = SendMessage(hwndP, 0x0084, IntPtr.Zero, (IntPtr)((_probeEdgeY << 16) | (_probeEdgeX & 0xFFFF)));
                            var wfp = WindowFromPoint(new POINT { x = _probeEdgeX, y = _probeEdgeY });
                            var root = wfp == IntPtr.Zero ? IntPtr.Zero : GetAncestor(wfp, 2);
                            log.Append("nchittest=0x").Append(nch.ToString("X"))
                                .Append(" pointOwner=").Append(root == hwndP ? "self" : string.Format("0x{0:X}", wfp.ToInt64()))
                                .Append(" fg=self:").Append(GetForegroundWindow() == hwndP).Append("; ");
                            SetCursorPos(_probeEdgeX, _probeEdgeY);
                            GuiTestPumpFrames(Dispatcher);
                            mouse_event(0x0002, 0, 0, 0, System.UIntPtr.Zero);   // LEFTDOWN（落在边缘命中条）
                            GuiTestPumpFrames(Dispatcher);
                            SetCursorPos(_probeEdgeX + 80, _probeEdgeY);   // 右移 80 物理像素
                            GuiTestPumpFrames(Dispatcher);
                            step = 5; return;
                        }
                        case 5:
                        {   // 拖动中观察。注意：mouse_event/SetCursorPos/PostMessage 模拟输入在共享桌面
                            // 上不可靠（实测移动事件可延迟>1s、投递的按钮消息 WPF 不提升），本阶段
                            // 只记录不判定——结构性断言（命中/数学/稳态）已覆盖代码正确性。
                            var rm = EdgeDragWinRect();
                            double sx = 1;
                            var src5 = System.Windows.PresentationSource.FromVisual(this);
                            if (src5 != null && src5.CompositionTarget != null) sx = src5.CompositionTarget.TransformToDevice.M11;
                            if (sx <= 0) sx = 1;
                            double dwMid = rm[2] - _probeW0;
                            log.Append("INFO realMid dragging=").Append(_edgeDragging)
                                .Append(" dw=").Append(dwMid.ToString("F0")).Append("(want ").Append((80 / sx).ToString("F0")).Append("); ");
                            mouse_event(0x0004, 0, 0, 0, System.UIntPtr.Zero);   // LEFTUP
                            GuiTestPumpFrames(Dispatcher);
                            step = 6; return;
                        }
                        case 6:
                        {   // 收尾观察（同上：模拟输入阶段只记录不判定）
                            var rf = EdgeDragWinRect();
                            double dxFinal = rf[2] - _probeW0;
                            log.Append("INFO realFinal dw=").Append(dxFinal.ToString("F0"))
                                .Append(" starts+").Append(GuiTestEdgeDragStarts - _probeCnt0[0])
                                .Append(" moves+").Append(GuiTestEdgeDragMoves - _probeCnt0[1])
                                .Append(" ups+").Append(GuiTestEdgeDragUps - _probeCnt0[2]).Append("; ");
                            if (Math.Abs(dxFinal) <= 30)
                            {   // 对照：直接投鼠标消息进本窗口（绕开屏面/前台），仍只记录
                                var hwndP = new WindowInteropHelper(this).Handle;
                                RECT pr2; GetWindowRect(hwndP, out pr2);
                                int cx = pr2.right - 3 - pr2.left, cy = (pr2.top + pr2.bottom) / 2 - pr2.top;
                                var lpDown = (IntPtr)((cy << 16) | (cx & 0xFFFF));
                                var lpMove = (IntPtr)((cy << 16) | ((cx + 80) & 0xFFFF));
                                PostMessage(hwndP, 0x0201, (IntPtr)0x0001, lpDown);   // WM_LBUTTONDOWN + MK_LBUTTON
                                GuiTestPumpFrames(Dispatcher);
                                PostMessage(hwndP, 0x0200, (IntPtr)0x0001, lpMove);   // WM_MOUSEMOVE
                                GuiTestPumpFrames(Dispatcher);
                                PostMessage(hwndP, 0x0202, IntPtr.Zero, lpMove);   // WM_LBUTTONUP
                                GuiTestPumpFrames(Dispatcher);
                                var rp = EdgeDragWinRect();
                                log.Append("INFO posted-dw=").Append((rp[2] - _probeW0).ToString("F0"))
                                    .Append(" starts+").Append(GuiTestEdgeDragStarts - _probeCnt0[0])
                                    .Append(" moves+").Append(GuiTestEdgeDragMoves - _probeCnt0[1])
                                    .Append(" ups+").Append(GuiTestEdgeDragUps - _probeCnt0[2]).Append("; ");
                            }
                            SetCursorPos(_probeOrigin.x, _probeOrigin.y);
                            step = 7; return;
                        }
                        case 7:
                        {   // 只右栏 + 最大化回归门（2026-10-21 用户报：右侧留空带+标题按钮不在右端）
                            SetDocPaneOpen(true);
                            SetChatPaneOpen(false);
                            GuiTestPumpFrames(Dispatcher);
                            WindowState = WindowState.Maximized;
                            step = 8; return;
                        }
                        case 8:
                        {
                            GuiTestPumpFrames(Dispatcher);
                            double slotM = MainAreaSlotWidth();
                            var cds = _mainAreaGrid.ColumnDefinitions;
                            var capR = _tabCaption.PointToScreen(new Point(_tabCaption.ActualWidth, 0));
                            var docR = _docPaneHost.PointToScreen(new Point(_docPaneHost.ActualWidth, 0));
                            var winR = PointToScreen(new Point(ActualWidth, 0));
                            log.Append(string.Format("maxOnlyRight winW={0:F0} slot={1:F0} cols={2:F0}/{3:F0}/{4:F0} tabBorderW={5:F0} capRightΔwin={6:F0} docRightΔwin={7:F0}; ",
                                ActualWidth, slotM, cds[0].Width.Value, cds[1].Width.Value, cds[2].Width.Value,
                                _tabBorder.Width, winR.X - capR.X, winR.X - docR.X));
                            check(Math.Abs(cds[2].Width.Value - (slotM - DocSplitterWidth)) <= 2,
                                string.Format("maxFill docCol={0:F0} want={1:F0}", cds[2].Width.Value, slotM - DocSplitterWidth));
                            check(winR.X - capR.X <= 12 * 1.5 * 2, string.Format("maxCaptionAtRight Δ={0:F0}(物理px,含12DIP右内边距×DPI)", winR.X - capR.X));
                            check(winR.X - docR.X <= 6, string.Format("maxDocAtRight Δ={0:F0}", winR.X - docR.X));
                            WindowState = WindowState.Normal;
                            SetChatPaneOpen(true);
                            GuiTestPumpFrames(Dispatcher);
                            step = 9; return;
                        }
                        case 9:
                            timer.Stop();
                            onDone((fails.Count == 0 ? "RESULT=PASS " : "RESULT=FAIL ") + log +
                                (fails.Count > 0 ? " FIRST-FAIL@" + fails[0] : ""));
                            return;
                    }
                }
                catch (Exception ex)
                {
                    timer.Stop();
                    onDone("RESULT=FAIL exception@" + step + ": " + ex.Message + " " + log);
                }
            };
            timer.Start();
        }

        /// <summary>页签行空白区 = caption：单击拖动（最大化态除外），双击切换最大化/还原。
        /// 双击用手动计时判定——DragMove 的模态循环会重置 WPF 的 ClickCount，
        /// 依赖 e.ClickCount 永远收不到 2（2026-09-29 用户实测双击无效）。</summary>
        private DateTime _lastCaptionDown = DateTime.MinValue;

        private void CaptionStripMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var now = DateTime.Now;
            int dblTime = 500;
            try { dblTime = System.Windows.Forms.SystemInformation.DoubleClickTime; } catch { }
            if ((now - _lastCaptionDown).TotalMilliseconds <= dblTime)
            {
                _lastCaptionDown = DateTime.MinValue;
                ToggleMaximize();
                return;
            }
            _lastCaptionDown = now;
            if (WindowState == WindowState.Maximized) return;
            try { DragMove(); } catch { /* 拖动被打断等 */ }
        }

        // ── 无框窗最大化约束（WM_GETMINMAXINFO） ─────────────────────────
        // WindowChrome 下最大化默认越过工作区（底边被屏幕/任务栏裁掉，贴底输入面板挡住，
        // 2026-09-29 用户实测）——钩 WM_GETMINMAXINFO 把最大化目标矩形约束到所在显示器工作区。

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private class MONITORINFO
        {
            public int cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            public RECT rcMonitor, rcWork;
            public int dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        // --capprobe（GuiTestCaptionHoverProbe）用：真鼠标移到钮中心触发 IsMouseOver
        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, System.UIntPtr dwExtraInfo);   // 探针真鼠标（LEFTDOWN 0x2/LEFTUP 0x4）

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT p);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);   // GA_ROOT=2

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(ref POINT p);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, MONITORINFO lpmi);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source?.AddHook(WndProc);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_GETMINMAXINFO = 0x0024;
            const int WM_EXITSIZEMOVE = 0x0232;
            if (msg == 0x0200) GuiTestRawMoves++;   // 黑匣子：原始 WM_MOUSEMOVE 计数（诊断移动事件饿死）
            if (msg == WM_EXITSIZEMOVE)
            {   // 系统原生 resize（WM_SYSCOMMAND SC_SIZE）收尾：属性与真实几何一次性对齐
                var r = EdgeDragWinRect();
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    Left = r[0]; Top = r[1]; Width = r[2]; Height = r[3];
                    ClampWindowToWorkArea();   // 缩放收尾钳回工作区（整窗或左/上缘滑出屏幕后自绘 resize 带抓不到）
                }));
                EdgeLog(string.Format("EXITSIZEMOVE sync={0:F0},{1:F0} {2:F0}x{3:F0}", r[0], r[1], r[2], r[3]));
            }
            if (msg != WM_GETMINMAXINFO) return IntPtr.Zero;
            GuiTestMinMaxHits++;
            try
            {
                var hMon = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
                var mi = new MONITORINFO();
                if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, mi))
                {
                    var mmi = (MINMAXINFO)Marshal.PtrToStructure(lParam, typeof(MINMAXINFO));
                    mmi.ptMaxPosition.x = mi.rcWork.left - mi.rcMonitor.left;
                    mmi.ptMaxPosition.y = mi.rcWork.top - mi.rcMonitor.top;
                    mmi.ptMaxSize.x = mi.rcWork.right - mi.rcWork.left;
                    mmi.ptMaxSize.y = mi.rcWork.bottom - mi.rcWork.top;
                    // handled=true 会抢占 WPF 对 WM_GETMINMAXINFO 的默认处理——MinWidth/MinHeight
                    // 随之失效（实测窗口可被拖到 700px < 下限 880），最小跟踪尺寸须在此自补（物理px= DIP×DPI）
                    double dpi = 1.0;
                    var src = HwndSource.FromHwnd(hwnd);
                    if (src?.CompositionTarget != null) dpi = src.CompositionTarget.TransformToDevice.M11;
                    mmi.ptMinTrackSize.x = (int)Math.Ceiling(MinWidth * dpi);
                    mmi.ptMinTrackSize.y = (int)Math.Ceiling(MinHeight * dpi);
                    // 放开最大跟踪尺寸：默认=工作区+边框余量（本机实测总宽墙≈1554 DIP）——窗口
                    // 居中时边缘 1:1 跟手本可拖到 ~2×屏半宽，墙先到=「往外拖只能拖一点点」
                    // （2026-10-21 用户实测；bigGrow 探针：要 400 只得 254）。虚拟屏×2 封顶，
                    // 多屏跨屏也够；光标天然限制最终拖到的尺寸。
                    // 取值用 WinForms SystemInformation（探针实证报 1920×1080）——GetSystemMetrics
                    // 在本机 DPI 会话里返回非正数导致放开被跳过（maxTrackW 仍 1942 实测）。
                    var vsP = System.Windows.Forms.SystemInformation.VirtualScreen;
                    if (vsP.Width > 0) mmi.ptMaxTrackSize.x = vsP.Width * 2;
                    if (vsP.Height > 0) mmi.ptMaxTrackSize.y = vsP.Height * 2;
                    GuiTestMaxTrackWritten = mmi.ptMaxTrackSize.x;
                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
            }
            catch { /* 约束失败回落系统默认 */ }
            return IntPtr.Zero;
        }

        private void SwitchTab(bool chat)
        {
            if (!_chatPaneOpen) SetChatPaneOpen(true);   // 中央区收起时点任意页签=恢复（输入面板随之回来）
            _onChatTab = chat;
            _host.Visibility = chat ? Visibility.Visible : Visibility.Collapsed;
            _traceView.Visibility = chat ? Visibility.Collapsed : Visibility.Visible;
            _inputWrapBorder.Visibility = chat ? Visibility.Visible : Visibility.Collapsed;   // 轨迹页签不显示输入面板
            // diff 面板=会话页的详情栏（用户定稿 2026-10-03 五轮）：轨迹页有自己的
            // 步骤列表+详情栏布局，面板期间暂隐（意图态保留，切回会话页自动恢复）
            ApplyDiffPaneColumns(chat && _diffPaneOpen);
            if (_statsRow != null) UpdateStatsRow();   // 统计状态行同规则显隐（有数据 && 会话页签，审核修5）
            RestyleTab(_tabChat, chat);
            RestyleTab(_tabTrace, !chat);
            // 文档面板跨页签常驻（全局工作区，非会话页详情栏）——不随页签切换显隐
        }

        private static void RestyleTab(Button b, bool selected)
        {
            b.Tag = selected;
            b.Background = selected ? new SolidColorBrush(SettingsTheme.AccentSoft) : Brushes.Transparent;
            b.Foreground = selected ? SettingsTheme.AccentBrush : SettingsTheme.TextSecondary;
        }


        private void SessionManagerThemeInit()
        {
            // 轨迹视图令牌（原版 SessionManagerTheme/Text）随明暗重刷
            try
            {
                _traceView.RefreshTheme(SettingsTheme.IsDark);
                foreach (var tv in _traceByConv.Values) tv.RefreshTheme(SettingsTheme.IsDark);   // 轨迹保活：隐藏面板同步换肤（新建时 CreateTraceView 已刷）
            }
            catch { }
        }

        private SettingsWindow _lastSettingsWindow;

        private void OpenSettings(int initialNav = 0)
        {
            // 打开时配置指纹：关窗时对比——常规修改链（防抖 Save / 关窗 FlushPendingSave）
            // 已由 ConfigStore.Saved→OnConfigSaved 换肤，此处只兜底不走 Saved 的未知路径；
            // 未改设置就关（最常见操作）跳过全量 ApplyTheme（消息全重建 + 侧栏 SQLite）。
            string cfgAtOpen = ConfigFingerprint();
            if (initialNav > 0) WinAgent.UI.Wpf.SettingsView.SetPendingNav(initialNav);   // P6：指定初始页（构造时一次性消费）
            var win = new SettingsWindow(this) { Owner = this };
            _lastSettingsWindow = win;
            win.Closed += (s, e) =>
            {
                if (!string.Equals(cfgAtOpen, ConfigFingerprint(), StringComparison.Ordinal))
                    QueueApplyTheme();
            };
            // 无遮罩（2026-10-12 用户定稿）：设置窗 Owner=主窗浮于其上，背景不再压暗/拦截
            win.Show();
        }

        /// <summary>配置指纹（内存 AgentConfig 的 JSON 快照，同对象两次序列化结果稳定）。</summary>
        private static string ConfigFingerprint()
        {
            try
            {
                var agent = WinAgent.Configuration.ConfigStore.Load();
                return agent == null ? "" : System.Text.Json.JsonSerializer.Serialize(agent);
            }
            catch { return ""; }
        }

        /// <summary>GuiTest：设置窗内切到 MCP 页（第 5 个导航项）并返回构建状态。</summary>
        internal string GuiTestSettingsMcpPage()
            => _lastSettingsWindow != null ? _lastSettingsWindow.GuiTestSwitchMcpPage() : "fail no-settings-window";

        /// <summary>GuiTest：设置窗内切到插件页（第 6 个导航项）并返回构建状态。</summary>
        internal string GuiTestSettingsPluginsPage()
            => _lastSettingsWindow != null ? _lastSettingsWindow.GuiTestSwitchPluginsPage() : "fail no-settings-window";

        /// <summary>GuiTest：转发模型页供应商中心只读自检（2026-10-12 ZCode 化 P6）。</summary>
        internal string GuiTestProviderPage() => _lastSettingsWindow?.GuiTestProviderPage() ?? "fail no-settings";

        // ── 设置模态遮罩（设置窗与主窗配色相近，无遮罩难以分辨层级） ──

        private Border _settingsMask;

        private void ShowSettingsMask()
        {
            if (_settingsMask == null)
            {
                _settingsMask = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0))   // 40% 黑
                };
                // Grid 子元素默认落第 0 列（侧栏）——必须跨满三列才是全窗遮罩（2026-09-30 用户实测"只有左侧栏有遮罩"）
                Grid.SetColumn(_settingsMask, 0);
                Grid.SetColumnSpan(_settingsMask, 3);
                Panel.SetZIndex(_settingsMask, 60);
                _root.Children.Add(_settingsMask);
            }
            _settingsMask.Visibility = Visibility.Visible;
            // WinForms 输入面板是 HWND airspace，WPF 遮罩盖不住它——模态期间随遮罩一并隐藏，
            // 关闭后恢复（避免输入面板在变暗的主界面上格外突兀地亮着）。
            // 用 Hidden 而非 Collapsed（与权限层 2026-10-04 定稿同款 airspace 对策）：保留布局
            // 占位，聊天区不因输入区消失而向下扩跳，也免掉模态开/关各一次的 WindowsFormsHost
            // 布局拆除/重挂——此前 Collapsed 是「遮罩显/隐瞬间卡顿」的布局侧主因（2026-10-08）。
            _inputWrapBorder.Visibility = Visibility.Hidden;
        }

        private void HideSettingsMask()
        {
            if (_settingsMask != null) _settingsMask.Visibility = Visibility.Collapsed;
            if (_onChatTab) _inputWrapBorder.Visibility = Visibility.Visible;
        }

        // ── 会话回放 / 持久化（与 ChatPane 同口径） ─────────────────────

        private void LoadConversation(long id)
        {
            // checkpoint 会话清理（P0 评审 A 缺口 B）：仅当目标会话就是活动轮所属会话才清，
            // 轮运行中切换会话不杀在跑轮的快照状态（切走让旧轮自然 EndTurn 收口）。
            CheckpointStore.ResetForSession(id);
            // 在跑会话不清它的 todo 桶（切回时清单还在；轮末照常落库）——与 checkpoint 的守卫语义对齐
            if (!ActiveRunRegistry.IsActive(id)) TodoTools.ResetForSession(id);
            // 会话身份同步落定（--sidebartest 点行后立即断言 _convId）；重活挪后台：
            // LoadMessages（长会话数 MB 全量读）+ HistoryMessageBuilder（JSON parse + 全文正则反转义）
            // 此前整段在 UI 线程同步跑，是「点会话卡一下」的数据侧主因（2026-10-01）。
            _convId = id;
            AppLogger.Info($"[SessionDiag] load begin id={id}");
            var agentCfg = _cfg.Agent;
            var culture = Lang.SyncWithConfig();
            string activeProject = _activeProject;

            System.Threading.Tasks.Task.Run(() =>
            {
                WinAgent.Core.Services.PrivacyPipeline privacy = null;
                System.Collections.Generic.List<WinAgent.Core.Services.StoredMessage> stored;
                WinAgent.Core.Services.HistoryMessageBuilder.Result result;
                WinAgent.Core.Services.ConversationHeader header;
                // 历史分页（2026-10-08）：UI 只装最近 TurnPageSize 轮。全量 stored 保留
                // （评审A/C：隐私别名表播种 LoadAliasMaps、会话统计重放、轨迹构建三下游
                // 必须全量——切片播种会 SYN 撞号/命中率错/轨迹残缺）；分页读只喂 UI items。
                bool pageHasMore = false;
                long? pageOldestUserSeq = null;
                try
                {
                    stored = ConversationStore.LoadMessages(id);
                    privacy = new PrivacyPipeline(agentCfg);
                    privacy.LoadAliasMaps(stored
                        .Where(m => m.Role == "tool" && !string.IsNullOrEmpty(m.AliasMap))
                        .Select(m => m.AliasMap));
                    // UI 分页窗：最近 TurnPageSize 轮（不足则整段=全量，短会话零行为差异）
                    var page = ConversationStore.LoadMessagesByTurns(id, TurnPageSize);
                    pageHasMore = page.HasMore;
                    pageOldestUserSeq = page.OldestUserSeq;
                    result = HistoryMessageBuilder.Build(page.Rows, new HistoryMessageBuilder.Options
                    {
                        Culture = culture,
                        ExpandThinkingHistory = false,
                        ExpandToolHistory = false
                    });
                    // 子智能体嵌套时间线回填（2026-10-02）：SubAgentChildren 是运行时态不落 messages 表，
                    // 但过程已录 trajectory_events(subtool)——重开会话时据此重建 depute 卡内部时间线，
                    // 否则卡片退化成只剩报告正文（会话 113 实测反馈）。
                    // （历史分页：只回填页内 item 正确；前插页在 LoadOlderPageForHost 单独回填）
                    RestoreSubAgentTimelines(result.Items, id, culture);
                    header = ConversationStore.ListConversations(activeProject).FirstOrDefault(h => h.Id == id);
                }
                catch (Exception ex)
                {
                    UiMarshal(() => { if (_convId == id) AppLogger.Error($"[MainWindow] LoadConversation({id}) failed: {ex.Message}"); });
                    return;
                }

                // 轨迹面板回填：同一条后台链（消息 + 事件表合成历史步骤）——
                // 步骤集只在会话视图未缓存（需新建装配）时被 ShowConversationHost 消费；
                // 保活命中（在跑/近显会话）跳过重建，实时轨迹态保留（2026-10-05 轨迹保活）。
                System.Collections.Generic.List<WinAgent.Core.Services.TraceStep> traceSteps = null;
                try
                {
                    var events = ConversationStore.LoadTrajectoryEvents(id);
                    var trace = ConversationTraceBuilder.Build(id, stored,
                        WinAgent.Core.Services.TraceView.Ui, events);
                    traceSteps = trace.Steps;
                }
                catch (Exception ex) { AppLogger.Warn($"[MainWindow] 轨迹回填失败: {ex.Message}"); }

                // 会话统计恢复源（2026-10-01 重启丢数据修复）：conversations 聚合列只有
                // 轮数/输入/输出/耗时——命中率、速度、上下文占用不在表里，从各轮落库的
                // stats 块重放（消息已全量在手，零额外查询）；聚合列为空时顺带兜底。
                long rHit = 0, rHitKnown = 0, rIn = 0, rOut = 0, rMs = 0, rTurns = 0;
                WinAgent.Core.Agent.TurnStats lastTurnStats = null;
                try
                {
                    foreach (var m in stored)
                    {
                        if (m.Role != "assistant" || string.IsNullOrEmpty(m.Content)) continue;
                        WinAgent.Core.Agent.TurnStats ts;
                        ConversationJson.SummarizeBlocks(m.Content, out ts);
                        if (ts == null) continue;
                        long input = ts.TotalInputTokens > 0 ? ts.TotalInputTokens : ts.TotalPromptTokens;
                        rHitKnown += input;
                        rHit += ts.TotalCacheHitTokens > 0 ? ts.TotalCacheHitTokens : ts.CacheHitTokens;
                        rIn += input;
                        rOut += ts.CompletionTokens;
                        rMs += ts.DurationMs;
                        rTurns++;
                        lastTurnStats = ts;
                    }
                }
                catch (Exception ex) { AppLogger.Warn($"[MainWindow] 会话统计恢复失败: {ex.Message}"); }
                var recoveredHit = rHit; var recoveredHitKnown = rHitKnown;
                var recoveredIn = rIn; var recoveredOut = rOut; var recoveredMs = rMs; var recoveredTurns = rTurns;
                var lastTurn = lastTurnStats;

                UiMarshal(() =>
                {
                    if (_isClosed || _convId != id)
                    {
                        AppLogger.Info($"[SessionDiag] apply dropped id={id} convId={_convId} closed={_isClosed}");
                        return;   // 窗口已关 / 用户已切到别的会话：丢弃
                    }
                    AppLogger.Info($"[SessionDiag] apply begin id={id} stored={stored.Count} items={result.Items?.Count}");
                    _privacy = privacy;
                    // 宿主/轨迹路由（C 阶段 + 轨迹保活）：缓存命中=换显保活（在跑会话的实时流不重建）；
                    // 未命中=建宿主+轨迹面板并从库装配（分页参数只在 fresh 装配生效）
                    ShowConversationHost(id, result.Items, traceSteps, pageHasMore, pageOldestUserSeq);
                    // 输入栏状态随显示会话派生（多会话并发 B 阶段）：切到在跑会话→停止态，空闲会话→可发送
                    _inputPanel.SetRunning(TurnFor(id) != null);
                    // 会话统计：聚合列优先（活数据），stats 块恢复补齐命中率/速度/上下文 + 空列兜底
                    _sessionStats.Seed(header);
                    if (_sessionStats.InputTokens == 0 && recoveredIn > 0)
                    {
                        _sessionStats.Turns = recoveredTurns;
                        _sessionStats.InputTokens = recoveredIn;
                        _sessionStats.OutputTokens = recoveredOut;
                        _sessionStats.DurationMs = recoveredMs;
                    }
                    _sessionStats.HitTokens = recoveredHit;
                    _sessionStats.HitKnownInput = recoveredHitKnown;
                    if (lastTurn != null)
                    {
                        _sessionStats.LastTps = lastTurn.TokensPerSecond;
                        _lastTurnStats = lastTurn;   // 悬停 Tip 的"最近一轮"段
                        _lastCtxInput = lastTurn.PromptTokens
                            + (lastTurn.CacheHitTokens > lastTurn.PromptTokens ? lastTurn.CacheHitTokens : 0);
                    }
                    else _lastCtxInput = 0;
                    UpdateStatsRow();
                    if (!string.IsNullOrEmpty(header?.ModelId) && agentCfg.Models != null)
                    {
                        var hit = agentCfg.Models.Values.FirstOrDefault(m => m != null && m.ModelId == header.ModelId);
                        if (hit != null) { _model = hit; UpdateModelLabel(); }
                    }
                });
            });

            ExpandDir(_activeProject);   // 打开会话的项目保持展开（并清掉显式折叠态）
            RefreshProjectsSync();      // 行控件立即可见选中态（--sidebartest 点行后立即断言）
            _inputPanel.FocusInput();
        }

        // ── 轨迹：子智能体工具事件（与 ChatPane.RecordSubAgentTrajectory 同款）──

        // 并行委派（2026-10-04 修复）：多个子 run 交错发 ToolStart/ToolDone，单槽 pending 会被
        // 别家 ToolStart 覆盖——A 的 ToolDone 落库时带上 C 的参数摘要。按 callId 键控；
        // 多会话并发（2026-10-05）再前缀 convId——不同轮的 callId 也可能撞（UI 线程访问，无锁）。
        private readonly Dictionary<string, (string Name, string Args)> _subAgentPending = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        private void RecordSubAgentTrajectory(SubAgentEvent subEvt, long convId)
        {
            try
            {
                string key = convId + ":" + (subEvt.CallId ?? "");
                switch (subEvt.Kind)
                {
                    case SubAgentEventKind.ToolStart:
                        _subAgentPending[key] = (subEvt.ToolName, subEvt.ArgsDigest);
                        break;
                    case SubAgentEventKind.ToolDone:
                        _subAgentPending.TryGetValue(key, out var pending);
                        string name = subEvt.ToolName ?? pending.Name ?? "";
                        ConversationStore.AppendTrajectoryEvent(convId, "subtool", name,
                            pending.Args, subEvt.ResultDigest,
                            JsonSerializer.Serialize(new { ms = subEvt.ElapsedMs, err = subEvt.IsError, callId = subEvt.CallId }));
                        _subAgentPending.Remove(key);
                        break;
                    case SubAgentEventKind.Finished:
                        ConversationStore.AppendTrajectoryEvent(convId, "subtool", "子智能体结束",
                            subEvt.Summary, null,
                            JsonSerializer.Serialize(new { err = subEvt.IsError, callId = subEvt.CallId }));
                        _subAgentPending.Remove(key);
                        break;
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[Trace] 子智能体轨迹事件落库失败: {ex.Message}"); }
        }

        /// <summary>子智能体事件 → 实时轨迹面板（2026-10-09，用户反馈"子智能体详细信息没有在
        /// 轨迹中体现"）：与落库同事件源、与历史回填同最终态——运行中轨迹页直接长出 subtool
        /// 明细行（缩进），不必重开会话才见。RoundStart/文本/思考增量不进轨迹（历史无此行，
        /// depute 聊天卡的嵌套时间线照旧承载增量）。UI 线程调用（UiMarshal 内）。</summary>
        private static void FeedSubAgentTrace(TraceView trace, SubAgentEvent e)
        {
            if (trace == null) return;
            switch (e.Kind)
            {
                case SubAgentEventKind.ToolStart:
                    trace.SubToolStart(e.CallId, e.ToolName, e.ArgsDigest);
                    break;
                case SubAgentEventKind.ToolDone:
                    trace.SubToolDone(e.CallId, e.ToolName, e.ResultDigest, e.IsError, e.ElapsedMs);
                    break;
                case SubAgentEventKind.Finished:
                    trace.SubFinished(e.CallId, e.Summary, e.IsError);
                    break;
            }
        }

        // ── 子智能体嵌套时间线回填（2026-10-02，配合 LoadConversation）──

        /// <summary>
        /// 从 trajectory_events 的 subtool 行重建 depute 卡的 SubAgentChildren/Summary。
        /// 行结构（RecordSubAgentTrajectory 落库）：ToolDone=标题工具名/预览参数摘要/载荷结果摘要/
        /// meta{ms,err,callId}；Finished=标题"子智能体结束"/预览摘要行/meta{err,callId}。
        /// 配对：meta.callId ↔ 块 ToolCallId（HistoryMessageBuilder 已回填）——并行委派下
        /// subtool 行是全局完成序交错落库，必须按 callId 分组（2026-10-04 修复：此前按
        /// "子智能体结束"行分段，会话 150 三连委派实证 C 卡 6 个工具只剩 git_log 1 行、
        /// 其余被划进 A 卡）。旧行无 callId 时退回分段算法（串行执行下段序 = 卡序；段以
        /// Finished 行收口）。
        /// Text/Reasoning 流块不落库，重建出的子时间线只含工具行——接受（报告正文仍在卡上）。
        /// </summary>
        private static void RestoreSubAgentTimelines(List<WinAgent.Core.Models.MessageItem> items, long convId, string culture)
        {
            try
            {
                var rows = ConversationStore.LoadTrajectoryEvents(convId, "subtool");
                if (rows == null || rows.Count == 0) return;

                var deputeBlocks = new List<WinAgent.Core.Models.TimelineBlock>();
                foreach (var it in items)
                {
                    if (it.Timeline == null) continue;
                    foreach (var b in it.Timeline)
                        if (b.Type == WinAgent.Core.Models.TimelineBlockType.Tool && WinAgent.Core.Tools.SubAgentTools.IsDeputeTool(b.ToolName))
                            deputeBlocks.Add(b);
                }
                if (deputeBlocks.Count == 0) return;

                Action<WinAgent.Core.Models.TimelineBlock, List<WinAgent.Core.Services.TrajectoryEventRecord>> applyRun = (target, run) =>
                {
                    var children = new List<WinAgent.Core.Models.TimelineBlock>();
                    string summary = null;
                    foreach (var r in run)
                    {
                        if (string.Equals(r.Title, "子智能体结束", StringComparison.Ordinal))
                        {
                            summary = string.IsNullOrEmpty(r.Preview) ? "子智能体结束" : r.Preview;
                            continue;
                        }
                        children.Add(new WinAgent.Core.Models.TimelineBlock
                        {
                            Type = WinAgent.Core.Models.TimelineBlockType.Tool,
                            ToolName = r.Title,
                            ToolDisplayName = ToolDisplayResolver.ResolveToolTitle(r.Title, culture),
                            ToolArguments = r.Preview,
                            ToolResult = r.Payload,
                            ToolStatus = TryGetTrajectoryMetaBool(r.Meta, "err") ? "error" : "ok",
                        });
                    }
                    target.SubAgentChildren = children;
                    target.SubAgentSummary = summary ?? (children.Count > 0 ? $"子智能体 · {children.Count} 步" : "子智能体");
                };

                // 路径一（新数据）：按 meta.callId 分组，精确路由到同 callId 的 depute 块。
                var grouped = new Dictionary<string, List<WinAgent.Core.Services.TrajectoryEventRecord>>(StringComparer.Ordinal);
                var legacyRows = new List<WinAgent.Core.Services.TrajectoryEventRecord>();
                foreach (var r in rows)
                {
                    var cid = TryGetTrajectoryMetaString(r.Meta, "callId");
                    if (string.IsNullOrEmpty(cid)) { legacyRows.Add(r); continue; }
                    if (!grouped.TryGetValue(cid, out var run)) grouped[cid] = run = new List<WinAgent.Core.Services.TrajectoryEventRecord>();
                    run.Add(r);
                }
                foreach (var kvp in grouped)
                {
                    var target = deputeBlocks.FirstOrDefault(b =>
                        string.Equals(b.ToolCallId, kvp.Key, StringComparison.OrdinalIgnoreCase)
                        && b.SubAgentChildren == null);
                    if (target != null) applyRun(target, kvp.Value);
                }

                // 路径二（旧行兜底）：无 callId 行按"子智能体结束"分段，段序=卡序，
                // 只落在尚未被路径一填充的块上。
                if (legacyRows.Count > 0)
                {
                    var runs = new List<List<WinAgent.Core.Services.TrajectoryEventRecord>>();
                    var currentRun = new List<WinAgent.Core.Services.TrajectoryEventRecord>();
                    foreach (var r in legacyRows)
                    {
                        currentRun.Add(r);
                        if (string.Equals(r.Title, "子智能体结束", StringComparison.Ordinal))
                        {
                            runs.Add(currentRun);
                            currentRun = new List<WinAgent.Core.Services.TrajectoryEventRecord>();
                        }
                    }
                    if (currentRun.Count > 0) runs.Add(currentRun);   // 未收口尾段（运行中被中断等）

                    int orderIndex = 0;
                    foreach (var run in runs)
                    {
                        WinAgent.Core.Models.TimelineBlock target = null;
                        string callId = ExtractTrajectoryCallId(run);
                        if (!string.IsNullOrEmpty(callId))
                            target = deputeBlocks.FirstOrDefault(b =>
                                string.Equals(b.ToolCallId, callId, StringComparison.OrdinalIgnoreCase)
                                && b.SubAgentChildren == null);
                        if (target == null)
                        {
                            // 按序兜底：跳过已填充块（callId 路径用过的不占序位）
                            while (orderIndex < deputeBlocks.Count && deputeBlocks[orderIndex].SubAgentChildren != null)
                                orderIndex++;
                            if (orderIndex < deputeBlocks.Count) target = deputeBlocks[orderIndex];
                            orderIndex++;
                        }
                        if (target == null) break;
                        applyRun(target, run);
                    }
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[MainWindow] RestoreSubAgentTimelines({convId}) failed: {ex.Message}"); }
        }

        private static string ExtractTrajectoryCallId(List<WinAgent.Core.Services.TrajectoryEventRecord> run)
        {
            foreach (var r in run)
            {
                var v = TryGetTrajectoryMetaString(r.Meta, "callId");
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return null;
        }

        private static string TryGetTrajectoryMetaString(string metaJson, string prop)
        {
            if (string.IsNullOrEmpty(metaJson)) return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(metaJson);
                if (doc.RootElement.TryGetProperty(prop, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                    return v.GetString();
            }
            catch { }
            return null;
        }

        private static bool TryGetTrajectoryMetaBool(string metaJson, string prop)
        {
            if (string.IsNullOrEmpty(metaJson)) return false;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(metaJson);
                return doc.RootElement.TryGetProperty(prop, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
            }
            catch { return false; }
        }

        /// <summary>轮消息落库。convId = 轮次捕获的会话 id（不读 _convId 字段——切会话后
        /// 在跑轮的写入曾因此串进新会话，2026-10-05 多会话并发 A 阶段根治）。</summary>
        private void PersistMessage(long convId, ChatMessage msg)
        {
            try
            {
                if (msg.Role == "assistant")
                {
                    var blocks = new List<object>();
                    if (!string.IsNullOrEmpty(msg.ReasoningContent))
                        blocks.Add(new { type = "thinking", thinking = msg.ReasoningForUi ?? msg.ReasoningContent });
                    if (!string.IsNullOrEmpty(msg.Content))
                        blocks.Add(new { type = "text", text = msg.ContentForUi ?? msg.Content });
                    if (msg.ToolCalls != null)
                        foreach (var tc in msg.ToolCalls)
                            blocks.Add(new { type = "tool_use", id = tc.Id ?? "", name = tc.Function?.Name ?? "", input = tc.Function?.Arguments ?? "" });
                    if (blocks.Count > 0)
                        ConversationStore.AppendAssistant(convId,
                            JsonSerializer.Serialize(blocks),
                            JsonSerializer.Serialize(blocks),
                            toolUseCount: msg.ToolCalls?.Count ?? 0);
                }
                else
                {
                    ConversationStore.AppendMessage(convId, msg,
                        isError: msg.IsToolError == true,
                        contentForUi: msg.ContentForUi,
                        aliasMapJson: msg.AliasMapJson);
                }
            }
            catch (Exception ex) { AppLogger.Error($"[MainWindow] persist error: {ex.Message}"); }
        }

        // ── 会话运行统计（2026-10-01；数据链：AgentLoop→RunMetrics→快照/定稿 TurnStats→
        //    状态行(会话累计) + 消息卡尾统计行(轮明细) + CompleteTurnStats(落库聚合)）──

        /// <summary>会话级累计（状态行数据源；dsh StatsPills 的会话口径）。载入历史时 Seed(conversations
        /// 聚合列) + LoadConversation 从各轮 stats 块恢复命中率/速度/上下文（聚合列空时兜底输入输出）；
        /// 无 stats 块的旧会话命中分母为 0 → 隐藏该段（不显示假 0%）。</summary>
        private sealed class SessionStats
        {
            public long Turns, InputTokens, OutputTokens, DurationMs;
            public long HitTokens, HitKnownInput;
            public double LastTps;

            public void Seed(ConversationHeader h)
            {
                Turns = h != null ? h.Turns : 0;
                InputTokens = h != null ? h.TotalInputTokens : 0;
                OutputTokens = h != null ? h.TotalCompletionTokens : 0;
                DurationMs = h != null ? (long)h.TotalMs : 0;
                HitTokens = 0; HitKnownInput = 0; LastTps = 0;
            }

            public void Bank(TurnStats t)
            {
                if (t == null) return;
                Turns++;
                DurationMs += t.DurationMs;
                long input = t.TotalInputTokens > 0 ? t.TotalInputTokens : t.TotalPromptTokens;
                InputTokens += input;
                OutputTokens += t.CompletionTokens;
                HitTokens += t.TotalCacheHitTokens > 0 ? t.TotalCacheHitTokens : t.CacheHitTokens;
                HitKnownInput += input;
                LastTps = t.TokensPerSecond;
            }
        }

        /// <summary>统计行标签集（跟随 UI 语言；非中文返回 null 走 RunMetricsLabels 默认英文）。</summary>
        private static RunMetricsLabels StatsLabels()
        {
            var name = System.Threading.Thread.CurrentThread.CurrentUICulture?.Name ?? "";
            if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                return new RunMetricsLabels
                {
                    Ttft = "TTFT", Avg = "平均", Tools = "工具", Think = "思考", Llm = "LLM",
                    Miss = "未命中", Hit = "命中", Out = "输出", Total = "总Token", Prep = "准备",
                    SecUnit = "秒", MinUnit = "分", Duration = "耗时", Rate = "命中率"
                };
            }
            return null;
        }

        /// <summary>状态行定时器（建一次复用）：运行中 500ms 轮询快照。tick 双守卫——
        /// 窗口已关 / 本轮已结束都停表（Closed 事件不停表，靠此处兜底，审核修6）。</summary>
        private void StartStatsTimer()
        {
            if (_statsTimer == null)
            {
                _statsTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(500)
                };
                _statsTimer.Tick += (s, e) =>
                {
                    if (_isClosed || !AnyTurnActive()) { _statsTimer.Stop(); return; }
                    UpdateStatsRow();
                };
            }
            _statsTimer.Stop();
            _statsTimer.Start();
        }

        /// <summary>状态行/悬停 Tip 共用的聚合视图（UI 线程）：会话累计 + 运行中当前轮快照实时合成。</summary>
        private sealed class StatsView
        {
            public long Input, Output, Hit, HitKnown, DurationMs, Turns;
            public double Tps;
            public long CtxInput, CtxWindow;
            public double? CtxPct;
        }

        private StatsView ComputeStatsView()
        {
            // 显示会话自己的在跑轮快照（多会话并发：后台轮的指标不混入显示会话）
            var cur = TurnFor(_convId);
            var snap = cur?.Metrics != null ? cur.Metrics.Snapshot() : null;
            var v = new StatsView
            {
                Input = _sessionStats.InputTokens,
                Output = _sessionStats.OutputTokens,
                Hit = _sessionStats.HitTokens,
                HitKnown = _sessionStats.HitKnownInput,
                DurationMs = _sessionStats.DurationMs,
                Turns = _sessionStats.Turns,
                Tps = _sessionStats.LastTps
            };
            if (snap != null)
            {
                long sInput = snap.TotalInputTokens > 0 ? snap.TotalInputTokens : snap.TotalPromptTokens;
                v.Input += sInput;
                v.Output += snap.TotalCompletionTokens;
                v.Hit += snap.TotalCacheHitTokens;
                v.HitKnown += sInput;
                v.DurationMs += snap.ElapsedMs;
                v.Turns++;
                if (snap.RunningTps > 0) v.Tps = snap.RunningTps;
            }
            var m = _model;
            if (m != null)
            {
                v.CtxWindow = m.GetContextWindow(m.ModelId);
                v.CtxInput = snap != null
                    ? snap.LastPromptTokens + (snap.LastCacheHitTokens > snap.LastPromptTokens ? snap.LastCacheHitTokens : 0)
                    : _lastCtxInput;
                if (v.CtxWindow > 0 && v.CtxInput > 0) v.CtxPct = v.CtxInput * 100.0 / v.CtxWindow;
            }
            return v;
        }

        /// <summary>状态行渲染（UI 线程）：运行中 = 会话累计 + 当前轮快照实时合成（速度用当前轮流均值），
        /// 空闲 = 会话累计定格。五段：速度·耗时·总量·命中率·上下文%。行壳恒占位（Height=20，输入框
        /// 离底距离固定不跳），无数据只隐藏文字；轨迹页签随输入面板同规则整行隐藏（审核修5）。
        /// 行上五值之外的分桶/过程明细在悬停 Tip（BuildStatsTipContent），不与行文本重复。</summary>
        private void UpdateStatsRow()
        {
            if (_statsText == null) return;
            var l = StatsLabels() ?? new RunMetricsLabels();
            var v = ComputeStatsView();

            _statsHasData = v.Input + v.Output > 0 || v.DurationMs > 0;
            _statsRow.Visibility = _onChatTab ? Visibility.Visible : Visibility.Collapsed;
            _statsText.Visibility = _statsHasData ? Visibility.Visible : Visibility.Collapsed;
            if (!_onChatTab || !_statsHasData) CloseStatsPopup();   // 切页签/无数据：连弹窗一起收
            if (!_statsHasData) return;

            var parts = new List<string>(5);
            parts.Add(l.Avg + "(" + (v.Tps > 0 ? RunMetricsText.FmtTps(v.Tps) : "—") + "t/s)");
            if (v.DurationMs > 0) parts.Add(l.Duration + "(" + RunMetricsText.FmtSegmentDuration(v.DurationMs, l) + ")");
            long total = v.Input + v.Output;
            if (total > 0) parts.Add(l.Total + "(" + RunMetricsText.FmtTokensCompact(total).ToLowerInvariant() + ")");
            if (v.HitKnown > 0) parts.Add(l.Rate + "(" + RunMetricsText.FmtCachePercent(v.Hit, v.HitKnown) + ")");
            if (v.CtxPct.HasValue)
            {
                // 上下文三值（用户口径）：已用 / 窗口大小 · 百分比，如 上下文(38.2K/200K·19%)
                string ctxLabel = l.SecUnit == "秒" ? "上下文" : "ctx";
                parts.Add(ctxLabel + "(" + RunMetricsText.FmtTokensCompact(v.CtxInput) + "/"
                    + RunMetricsText.FmtTokensCompact(v.CtxWindow) + "·" + Math.Round(v.CtxPct.Value) + "%)");
            }

            _statsText.Text = string.Join("  ", parts);
            // ≥80% 占用整行转警示色（SidebarPalette.Warn 已随主题重算），否则回三级灰
            _statsText.Foreground = v.CtxPct.HasValue && v.CtxPct.Value >= 80
                ? SidebarPalette.Warn : SettingsTheme.TextTertiary;
        }

        /// <summary>统计弹窗内容（自包含全量，2026-10-01 定稿）：会话段 = 轮数 + 输入命中/未命中/输出/
        /// Tokens总用量/命中率 + 平均速度/总耗时/上下文；最近一段 = 过程指标（耗时/LLM/首字/工具/思考）。
        /// 每次开窗重建取当下值；右键整卡复制全部统计行（标题闪示"已复制"）。</summary>
        private object BuildStatsTipContent()
        {
            var l = StatsLabels() ?? new RunMetricsLabels();
            bool zh = l.SecUnit == "秒";
            var v = ComputeStatsView();
            // 宽度 340/460 → 272/368：用户 2026-10-06 觉得太宽，整卡缩五分之一
            var panel = new StackPanel { Margin = new Thickness(14, 11, 14, 12), MinWidth = 272, MaxWidth = 368 };
            var lines = new List<string>(12);   // 右键复制的纯文本（与 UI 行同步构建，永不漂移）

            string title0 = zh ? "会话统计" : "Session";
            var title = new TextBlock
            {
                Text = title0,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = SettingsTheme.TextPrimary,
                Margin = new Thickness(0, 0, 0, 5)
            };
            panel.Children.Add(title);
            lines.Add(title0);
            Action<string, string> addRow = (label, value) =>
            {
                AppendTipRow(panel, label, value);
                lines.Add(label + "  " + value);
            };
            Action<string, string, Brush> addRowColored = (label, value, brush) =>
            {
                AppendTipRow(panel, label, value, brush);
                lines.Add(label + "  " + value);
            };

            addRow(zh ? "轮数" : "turns", v.Turns.ToString());
            if (v.Input > 0 || v.Output > 0)
            {
                if (v.HitKnown > 0)
                {
                    // 分行口径（用户定稿）：输入命中/输入未命中/输出/Tokens总用量/命中率 各占一行
                    addRow(zh ? "输入命中" : "input hit", RunMetricsText.FmtTokensCompact(v.Hit));
                    addRow(zh ? "输入未命中" : "input miss", RunMetricsText.FmtTokensCompact(v.HitKnown - v.Hit));
                }
                else
                {
                    addRow(zh ? "输入" : "input", RunMetricsText.FmtTokensCompact(v.Input));
                }
                addRow(zh ? "输出" : "output", RunMetricsText.FmtTokensCompact(v.Output));
                addRow(zh ? "Tokens总用量" : "total tokens",
                    RunMetricsText.FmtTokensCompact(v.Input + v.Output));
                if (v.HitKnown > 0)
                    addRow(zh ? "命中率" : "hit rate", RunMetricsText.FmtCachePercent(v.Hit, v.HitKnown));
            }
            // 自包含全量（用户定稿）：平均速度/总耗时/上下文也进弹窗——右键复制时即为完整统计
            addRow(zh ? "平均速度" : "avg speed", (v.Tps > 0 ? RunMetricsText.FmtTps(v.Tps) : "—") + " t/s");
            if (v.DurationMs > 0) addRow(zh ? "总耗时" : "duration", RunMetricsText.FmtSegmentDuration(v.DurationMs, l));
            if (v.CtxPct.HasValue)
                addRowColored(zh ? "上下文" : "ctx",
                    RunMetricsText.FmtTokensCompact(v.CtxInput) + " / " + RunMetricsText.FmtTokensCompact(v.CtxWindow)
                    + "（" + Math.Round(v.CtxPct.Value) + "%）",
                    v.CtxPct.Value >= 80 ? SidebarPalette.Warn : null);

            var t = _lastTurnStats;
            if (t != null)
            {
                AppendTipDivider(panel);
                lines.Add("");
                string title1 = (zh ? "最近一轮" : "Last turn") + " · " + (t.Model ?? "");
                panel.Children.Add(new TextBlock
                {
                    Text = title1,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = SettingsTheme.TextPrimary,
                    Margin = new Thickness(0, 0, 0, 5)
                });
                lines.Add(title1);
                if (t.DurationMs > 0) addRow(zh ? "耗时" : "duration", RunMetricsText.FmtSegmentDuration(t.DurationMs, l));
                if (t.LlmMs > 0) addRow(l.Llm, RunMetricsText.FmtSegmentDuration(t.LlmMs, l));
                if (t.HasTtft) addRow(zh ? "首字" : "ttft", RunMetricsText.FmtLatency(t.TtftMs) + l.SecUnit);
                if (t.ToolCalls > 0) addRow(zh ? "工具" : "tools",
                    t.ToolCalls + (zh ? " 次（" : " (") + RunMetricsText.FmtSegmentDuration(t.ToolMs, l) + (zh ? "）" : ")"));
                if (t.ReasoningRounds > 0) addRow(zh ? "思考" : "think",
                    t.ReasoningRounds + (zh ? " 轮" : " rounds"));
            }

            // 右键复制（用户功能）：整卡任意处右键 → 全部统计行进剪贴板，标题闪示"已复制"
            panel.Background = Brushes.Transparent;   // 空白处也可命中右键
            panel.Cursor = Cursors.Arrow;
            panel.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                try
                {
                    Clipboard.SetText(string.Join(Environment.NewLine, lines.ToArray()));
                    title.Text = title0 + "  ✓ " + (zh ? "已复制到剪贴板" : "copied");
                    var flash = new System.Windows.Threading.DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(900)
                    };
                    flash.Tick += (_s, _e) => { flash.Stop(); title.Text = title0; };
                    flash.Start();
                }
                catch (Exception ex) { AppLogger.Warn($"[MainWindow] 统计Tip复制失败: {ex.Message}"); }
            };
            return panel;
        }

        /// <summary>Tip 单行：标签列定宽（各行数值右对齐成列），字号 12、行距 3——宽版卡片。</summary>
        private static void AppendTipRow(StackPanel panel, string label, string value, Brush valueBrush = null)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = SettingsTheme.TextTertiary
            };
            var val = new TextBlock
            {
                Text = value,
                FontSize = 12,
                Foreground = valueBrush ?? SettingsTheme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextAlignment = TextAlignment.Right
            };
            Grid.SetColumn(l, 0);
            Grid.SetColumn(val, 1);
            row.Children.Add(l);
            row.Children.Add(val);
            panel.Children.Add(row);
        }

        private static void AppendTipDivider(StackPanel panel)
        {
            panel.Children.Add(new Border
            {
                Height = 1,
                Background = SettingsTheme.Divider,
                Margin = new Thickness(0, 8, 0, 7)
            });
        }

        /// <summary>轮定稿（worker 线程，loop.Run 返回后调用）：此刻全部 metrics 埋点已收口
        /// （最后一次 OnRoundComplete 先于 Run 返回；StreamingBatcher 竞态只影响 UI 投递不影响 metrics）。
        /// complete=false（onError/取消轮）不落库不入账——"仅完整轮"口径（审核修10）。
        /// UI 侧：消息卡尾追加轮统计行、状态行定格会话累计；库侧挂 stats 块 + 聚合入账。</summary>
        private void FinalizeTurnStats(TurnRun turn, string modelId)
        {
            var stats = turn.Metrics != null ? TurnStats.FromSnapshot(modelId, turn.Metrics.Snapshot()) : null;
            if (stats == null) return;
            var convId = turn.ConvId;
            var complete = turn.TurnOk;
            string line = null;
            if (complete)
            {
                line = RunMetricsText.Final(stats, StatsLabels());
                try { ConversationStore.CompleteTurnStats(convId, line, stats); }
                catch (Exception ex) { AppLogger.Error($"[MainWindow] CompleteTurnStats({convId}): {ex.Message}"); }
                // todo 块落库（P2）：本轮调用过 todo_write 才落（每轮至多一块），回放重建由此而来
                try
                {
                    if (TodoTools.ConsumeDirty(convId))
                    {
                        var itemsJson = TodoTools.CurrentItemsJson(convId);
                        if (itemsJson != null) ConversationStore.AppendTodoBlock(convId, itemsJson);
                    }
                }
                catch (Exception ex) { AppLogger.Error($"[MainWindow] AppendTodoBlock({convId}): {ex.Message}"); }
            }
            UiMarshal(() =>
            {
                if (_isClosed) return;
                // 轮 stats 块进该会话自己的宿主（后台轮收尾也照常入自己的隐藏宿主，切回即见）
                if (_hostByConv.TryGetValue(convId, out var convHost)) convHost.AppendTurnStats(line, stats);
                // 显示会话的统计状态只在自己被显示时更新（CompleteTurnStats 已按 convId 落库，
                // 切回时 LoadConversation 从库 Seed/重播）——多会话并发 B 阶段。
                if (_convId != convId) return;
                // 会话累计/最近轮指标只在 UI 线程读写（悬停 Tip、状态行渲染同线程取值，无跨线程竞争）
                _lastCtxInput = stats.PromptTokens + (stats.CacheHitTokens > stats.PromptTokens ? stats.CacheHitTokens : 0);
                _lastTurnStats = stats;
                if (complete) _sessionStats.Bank(stats);
                if (TurnFor(_convId) == null) _statsTimer?.Stop();
                UpdateStatsRow();
                // 2026-10-01 用户反馈：AI 回复末尾不再渲染轮统计行——统计只在输入框下方状态行
                // （悬停出明细）与库里（聚合/轨迹/回放数据源），聊天区保持干净。
            });
        }

        // ── 权限模式（2026-10-02：dsh 沙箱三档 × Claude Code 模式层合并；胶囊切换）──

        /// <summary>模式短名（ZCode 同名文案）：read-only→计划模式｜workspace-write→变更前确认｜
        /// auto-edit→自动编辑｜auto→完全访问。括号行为解释见菜单项。</summary>
        private static string PermModeLabel(string mode)
        {
            if (string.Equals(mode, "read-only", StringComparison.OrdinalIgnoreCase)) return "计划模式";
            if (string.Equals(mode, "auto-edit", StringComparison.OrdinalIgnoreCase)) return "自动编辑";
            if (string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase)) return "完全访问";
            return "变更前确认";
        }

        /// <summary>权限药丸点击 → 三选一菜单（复用侧栏 MenuRadioItem）。锚定输入工具栏的权限药丸：
        /// WinForms 按钮屏幕坐标 → _inputHost.PointFromScreen 换算成 WPF 坐标（消 DPI），菜单左对齐按钮、悬于其上方。</summary>
        private void OpenPermModeMenu()
        {
            try
            {
                string current = string.IsNullOrEmpty(_cfg.Agent.PermissionMode) ? "workspace-write" : _cfg.Agent.PermissionMode;
                var panel = new StackPanel { Margin = new Thickness(6) };
                panel.Children.Add(new MenuRadioItem("read-only", "计划模式（只读命令放行，写入直接拒绝）",
                    string.Equals(current, "read-only", StringComparison.OrdinalIgnoreCase), SetPermissionMode));
                panel.Children.Add(new MenuRadioItem("workspace-write", "变更前确认（写文件、跑命令前先问我）",
                    string.Equals(current, "workspace-write", StringComparison.OrdinalIgnoreCase), SetPermissionMode));
                panel.Children.Add(new MenuRadioItem("auto-edit", "自动编辑（文件编辑自动执行，命令与删除仍需确认）",
                    string.Equals(current, "auto-edit", StringComparison.OrdinalIgnoreCase), SetPermissionMode));
                panel.Children.Add(new MenuRadioItem("auto", "完全访问（减少确认次数；必问工具除外）",
                    string.Equals(current, "auto", StringComparison.OrdinalIgnoreCase), SetPermissionMode));
                var shell = new Border
                {
                    Background = SettingsTheme.CardBg,
                    BorderBrush = SettingsTheme.CardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        BlurRadius = 16, ShadowDepth = 2, Direction = 270, Opacity = 0.22, Color = Colors.Black
                    },
                    Child = panel
                };
                shell.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var sp = _inputPanel.GetPermissionButtonScreenPoint();
                var wp = _inputHost.PointFromScreen(new Point(sp.X, sp.Y));
                var menu = new System.Windows.Controls.Primitives.Popup
                {
                    StaysOpen = false,
                    AllowsTransparency = true,
                    PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.Fade,
                    Placement = System.Windows.Controls.Primitives.PlacementMode.RelativePoint,
                    PlacementTarget = _inputHost,
                    HorizontalOffset = wp.X - 8,
                    VerticalOffset = wp.Y - shell.DesiredSize.Height - 8,   // 悬于药丸上方 8px（工具栏贴窗底，向下必裁）
                    MinWidth = 230,
                    Child = shell
                };
                _permModeMenu = menu;
                menu.IsOpen = true;
            }
            catch (Exception ex) { AppLogger.Error($"[MainWindow] 权限菜单打开失败: {ex.Message}"); }
        }

        /// <summary>切换权限模式：写 config 持久化 + 药丸标签即时更新 + 收起菜单；
        /// 下一轮起权限门与系统提示词同步生效。</summary>
        private void SetPermissionMode(string mode)
        {
            try
            {
                if (_permModeMenu != null) _permModeMenu.IsOpen = false;
                if (string.Equals(_cfg.Agent.PermissionMode, mode, StringComparison.OrdinalIgnoreCase)) return;
                _cfg.Agent.PermissionMode = mode;
                _cfg.Save();
                _inputPanel.SetPermissionLabel(PermModeLabel(mode));
                _inputPanel.SetPermissionModeVisual(mode);   // 药丸强调色即时切换
                AppLogger.Info($"[MainWindow] 权限模式切换: {mode}");
            }
            catch (Exception ex) { AppLogger.Error($"[MainWindow] 权限模式写入失败: {ex.Message}"); }
        }

        // ── 统计弹窗开关管线（交互式 Popup，非 ToolTip：鼠标可移入、可右键复制）──
        /// <summary>悬停 300ms 后开弹窗（MouseEnter 启动；MouseLeave/已开则取消）。
        /// 已开时撤销关窗计时：行+弹窗同属悬停区，回行读数不该被上一段 400ms 倒计时关掉。</summary>
        private void StartStatsHover()
        {
            if (_isClosed || !_statsHasData || _onChatTab == false) return;
            if (_statsPopup != null && _statsPopup.IsOpen) { CancelStatsClose(); return; }
            if (_statsHoverTimer == null)
            {
                _statsHoverTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(300)
                };
                _statsHoverTimer.Tick += (s, e) =>
                {
                    _statsHoverTimer.Stop();
                    if (_isClosed || !_statsHasData || !_onChatTab) return;
                    if (_statsPopup != null && _statsPopup.IsOpen) return;
                    OpenStatsPopup();
                };
            }
            _statsHoverTimer.Stop();
            _statsHoverTimer.Start();
        }

        /// <summary>开弹窗：重建内容（当下值）、测量定位（行中心对齐、整卡悬于行上方 8px）。</summary>
        private void OpenStatsPopup()
        {
            try
            {
                var content = BuildStatsTipContent() as FrameworkElement;
                if (content == null) return;
                // 进/出事件在 ctor 挂在 _statsPopupBorder 上（跨内容重建有效），此处不重复挂接
                _statsPopupBorder.Child = content;
                content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                const double chrome = 4;   // 壳边框 1×2 + 圆角余量
                _statsPopup.HorizontalOffset = (_statsRow.ActualWidth - content.DesiredSize.Width - chrome) / 2;
                _statsPopup.VerticalOffset = -(content.DesiredSize.Height + chrome + 8);
                _statsPopup.IsOpen = true;
            }
            catch (Exception ex) { AppLogger.Warn($"[MainWindow] 统计弹窗构建失败: {ex.Message}"); }
        }

        /// <summary>离开行/弹窗：400ms 内未返回则关（跨 8px 间隙的往返时间余量）。</summary>
        private void ScheduleStatsClose()
        {
            if (_statsPopup == null || !_statsPopup.IsOpen) return;
            if (_statsCloseTimer == null)
            {
                _statsCloseTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(400)
                };
                _statsCloseTimer.Tick += (s, e) =>
                {
                    _statsCloseTimer.Stop();
                    CloseStatsPopup();
                };
            }
            _statsCloseTimer.Stop();
            _statsCloseTimer.Start();
        }

        private void CancelStatsClose()
        {
            if (_statsCloseTimer != null) _statsCloseTimer.Stop();
        }

        /// <summary>撤销待开窗的悬停计时（离行/关窗时调，防迟到开窗搁浅）。</summary>
        private void CancelStatsHover()
        {
            if (_statsHoverTimer != null) _statsHoverTimer.Stop();
        }

        /// <summary>弹窗开着且鼠标不在弹窗卡上（点击/滚轮兜底关窗的判定；弹窗是独立
        /// hwnd，点/滚在弹窗内的事件到不了主窗口，命中即视为搁浅）。</summary>
        private bool StatsPopupStranded()
        {
            if (_statsPopup == null || !_statsPopup.IsOpen) return false;
            for (DependencyObject d = Mouse.DirectlyOver as DependencyObject; d != null;
                 d = VisualTreeHelper.GetParent(d))
                if (ReferenceEquals(d, _statsPopupBorder)) return false;
            return true;
        }

        /// <summary>关弹窗（离开 400ms / 切页签 / 无数据）。悬停计时一并停防迟到开窗。</summary>
        private void CloseStatsPopup()
        {
            CancelStatsClose();
            if (_statsHoverTimer != null) _statsHoverTimer.Stop();
            if (_statsPopup != null && _statsPopup.IsOpen) _statsPopup.IsOpen = false;
            _statsPopupBorder.Child = null;   // 断内容引用（右键处理器/闪示计时器随内容丢弃）
        }

        /// <summary>新会话：清空会话累计与上下文分子，状态行回到隐藏（NewChat 调用）。</summary>
        private void ResetSessionStats()
        {
            _sessionStats.Seed(null);
            _lastCtxInput = 0;
            _lastTurnStats = null;
            UpdateStatsRow();
        }

        // ── 一轮对话（装配序列复刻 ChatPane；无宿主集成 + 闭集工具 + 编码提示词） ──

        /// <summary>轨迹页「查看本轮改动」：定位该轮 checkpoint manifest → DiffWindow（回滚模式）。
        /// 无快照（纯问答轮/超保留期）走系统气泡如实说明。回滚完成通知 = 系统气泡（当次可见）
        /// + trajectory_events 落库（可回放）——不新增块类型（实施方案 D1 口径）。</summary>
        private DiffPane _diffPane;
        private Grid _mainSplit;
        private bool _diffPaneOpen;   // 用户意图态（跨页签保留；轨迹页期间暂隐）

        /// <summary>右侧栏面板逻辑开合（用户意图层）：记录状态并应用列宽。面板是**会话页的
        /// 详情栏**（对应轨迹页的右详情栏）——切到轨迹页时由 SwitchTab 暂隐（保留状态，
        /// 切回会话页自动恢复）。宽度按会话区实际可用空间计算：不超过主区宽−聊天最小宽，
        /// 也不超过窗口宽 45%——面板永远在窗口体内（窄窗宁可聊天区压到下限，不挤到窗外）。</summary>
        private void SetDiffPaneOpen(bool open)
        {
            _diffPaneOpen = open;
            // diff 挂主区列内（_mainSplit 列2）——中栏收起（只右栏）时开 diff 须先把中栏拉回，
            // 否则开在 0 宽列里不可见（2026-10-20）
            if (open && !_chatPaneOpen) SetChatPaneOpen(true);
            ApplyDiffPaneColumns(open);
        }

        /// <summary>列宽实际应用（SwitchTab 联动复用：不改用户意图状态，只按当前页签显隐）。</summary>
        private void ApplyDiffPaneColumns(bool visible)
        {
            if (_diffPane == null || _mainSplit == null) return;
            // 强制重排（2026-10-03 十一轮修复）：面板开/合改变聊天列宽后，消息视图可能保留
            // 旧宽度的过期测量（用户实测：最大化+开面板+切会话 → 气泡压成空壳 ext≈36px、
            // 聊天"变空白"而输入框仍在；自动化同流程 ext 正常——时序敏感）。宽度一变就
            // 显式刷新全部消息外观（Touch→Rebuild 链），使视图立即按新宽度重排，不依赖
            // 各视图自身 OnSizeChanged 的防抖时序。
            // 十七轮修正：撤掉此处强制 RefreshAppearance——它把任何宽度抖动放大成
            // 全视图重建风暴（实测塌缩视图被重建 455 次）；视图自身有 80ms 防抖的
            // OnSizeChanged 重建，无需宿主代劳。
            if (visible)
            {
                double mainW = _mainSplit.ActualWidth > 0 ? _mainSplit.ActualWidth : Math.Max(0, ActualWidth - _root.ColumnDefinitions[0].ActualWidth - 5);
                double avail = mainW - DiffSplitterWidth - 420;   // 减聊天区下限与拖动区列
                // 宽度优先级（2026-10-08 可拖动）：用户拖动定稿宽 > 开栏公式宽（45% 窗宽、280 起）
                double w = _diffPaneUserWidth ?? Math.Min(ActualWidth * 0.45, Math.Max(280, avail));
                w = Math.Min(w, Math.Max(240, mainW - DiffSplitterWidth - 420));   // 窄窗兜底对齐聊天列 MinWidth=420（旧 240 会三列和溢出、标题行右端出窗，2026-10-20）
                var paneCol = _mainSplit.ColumnDefinitions[2];
                paneCol.MinWidth = 240;   // 拖动下限（GridSplitter 遵守列 MinWidth）；收起时须回 0 才能折叠
                paneCol.Width = new GridLength(w, GridUnitType.Pixel);
                _mainSplit.ColumnDefinitions[1].Width = new GridLength(DiffSplitterWidth, GridUnitType.Pixel);   // 拖动区随开
                _diffSplitter.Visibility = Visibility.Visible;
                // 左缘外扩一个拖动槽宽（2026-11-05 同文档卡：框线贴回中栏右缘，滚动条与之相挨；
                // 内容用等量 padding 回位；拖动条已压在卡片上方，整槽可拖）
                if (_diffPaneHost != null)
                {
                    _diffPaneHost.BorderThickness = new Thickness(1, 0, 0, 0);
                    _diffPaneHost.Margin = new Thickness(-DiffSplitterWidth, 0, 0, 0);
                    _diffPaneHost.Padding = new Thickness(DiffSplitterWidth, 0, 0, 0);
                }
            }
            else
            {
                var paneCol = _mainSplit.ColumnDefinitions[2];
                paneCol.MinWidth = 0;
                paneCol.Width = new GridLength(0, GridUnitType.Pixel);
                _mainSplit.ColumnDefinitions[1].Width = new GridLength(0, GridUnitType.Pixel);
                _diffSplitter.Visibility = Visibility.Collapsed;   // 收起后拖动区不再吃会话区边缘命中
                // Grid 不裁剪子元素——0 宽列里 1px 左边框仍会画出来，收起时清边防残线
                if (_diffPaneHost != null)
                {
                    _diffPaneHost.BorderThickness = new Thickness(0);
                    _diffPaneHost.Margin = new Thickness(0);
                    _diffPaneHost.Padding = new Thickness(0);
                }
            }
            UpdateWindowMinWidth();
        }

        /// <summary>窗口最小宽 = 三层布局当前各列最小占宽之和（2026-10-20）：静态 880 < 三栏
        /// 全开最小需求（264+5+420+6+320=1015），窗口缩到布局放不下时 Grid 溢出、标题行右端
        /// 出窗、窗口按钮被裁。各开合口收尾调用；用户拖宽不抬 MinWidth（右栏用户宽由
        /// SizeChanged 钳制随窗收窄，不锁死缩窗下限）。</summary>
        private void UpdateWindowMinWidth()
        {
            if (_root == null || _mainAreaGrid == null) return;
            double side = _root.ColumnDefinitions[0].Width.Value <= 0 && _root.ColumnDefinitions[0].MinWidth <= 0
                ? 0   // 侧栏收起
                : (_root.ColumnDefinitions[0].Width.IsAbsolute
                    ? Math.Max(_root.ColumnDefinitions[0].MinWidth, _root.ColumnDefinitions[0].Width.Value)
                    : _root.ColumnDefinitions[0].MinWidth);   // Star（比例化后）：可缩到 MinWidth
            double need = side + _root.ColumnDefinitions[1].Width.Value;
            // mainArea 列0 需求 = 内层 _mainSplit 各列最小和（diff 开时 420+6+240）
            double split0 = _mainSplit != null
                ? _mainSplit.ColumnDefinitions[0].MinWidth + _mainSplit.ColumnDefinitions[1].Width.Value
                  + (_mainSplit.ColumnDefinitions[2].Width.Value > 0 ? _mainSplit.ColumnDefinitions[2].MinWidth : 0)
                : 420;
            need += Math.Max(_mainAreaGrid.ColumnDefinitions[0].MinWidth, split0)
                  + _mainAreaGrid.ColumnDefinitions[1].Width.Value
                  + (_mainAreaGrid.ColumnDefinitions[2].Width.Value > 0 ? _mainAreaGrid.ColumnDefinitions[2].MinWidth : 0);
            MinWidth = Math.Max(880, need);
        }

        // ── 列溢出防线（2026-10-20 用户四报"拖右栏后窗口按钮不见了"；2026-10-25 结构性收编） ──
        // 根因（探针 tmp\rbprobe 实测）：WPF GridSplitter 只把**变宽侧**那一列设成像素宽、
        // 对侧星号列靠自适应吸收；星号列撞到 MinWidth 后 GridSplitter 并不停手，仍按完整
        // 位移继续加宽像素列（1201 槽拖到 1546）。列宽之和超出网格可用宽 → Grid 不裁剪、
        // 直接溢出。
        // 2026-10-25 根治（用户裁定"统一标题行管理"）：标题行提出三列网格独占 host 全宽
        // （见 _root 装配段）——列溢出再也推不动标题行，窗口按钮恒在窗口右端。遗留防线：
        // ①拖动帧钳制变宽列（ClampSplitterColumns）②窗口缩放时 SizeChanged 钳列2。
        // 旧 SyncCaptionRowWidth 宽度钉扎废弃：切栏连改多列时列 ActualWidth 滞后一轮布局，
        // 钉的是旧槽宽，按钮被钉出窗外后无人再纠（本轮用户实录根因）。

        /// <summary>mainArea 实际可用槽宽（= root 列2 的槽宽）。优先按窗口实际宽 − 侧栏两列
        /// **当前定义宽**现算：列 ActualWidth 要等下一轮布局才更新，切栏连续改列时读到的是
        /// 旧值（旧钉扎机制翻车根因之一，钳制/公式宽会拿错基准）；现算不可用（构造期未布局）
        /// 再回落列 ActualWidth。</summary>
        private double MainAreaSlotWidth()
        {
            if (_root == null || _root.ColumnDefinitions.Count < 3) return 0;
            double c0 = _root.ColumnDefinitions[0].Width.IsAbsolute ? _root.ColumnDefinitions[0].Width.Value : _root.ColumnDefinitions[0].ActualWidth;
            double c1 = _root.ColumnDefinitions[1].Width.IsAbsolute ? _root.ColumnDefinitions[1].Width.Value : _root.ColumnDefinitions[1].ActualWidth;
            double fresh = Math.Max(0, ActualWidth - c0 - c1);
            if (fresh > 0.5) return fresh;
            return _root.ColumnDefinitions[2].ActualWidth;
        }

        /// <summary>_mainSplit（会话|面板）实际可用槽宽 = mainArea 槽宽扣掉右栏拖动区与右栏列。</summary>
        private double MainSplitSlotWidth()
        {
            double w = MainAreaSlotWidth();
            if (w <= 0.5 || _mainAreaGrid == null) return w;
            var md = _mainAreaGrid.ColumnDefinitions;
            w -= md[1].Width.IsAbsolute ? md[1].Width.Value : md[1].ActualWidth;
            w -= md[2].Width.IsAbsolute ? md[2].Width.Value : md[2].ActualWidth;
            return Math.Max(0, w);
        }

        /// <summary>把分隔条"变宽侧"列压回可用宽内：cap = avail − 其余固定列 − 弹性列 MinWidth。
        /// 收起态（grow 列宽为 0 或星号）直接返回，不动开合逻辑。</summary>
        private static void ClampSplitterColumns(Grid grid, double avail, int growIndex, int elasticIndex)
        {
            if (grid == null || avail <= 0.5) return;
            var cds = grid.ColumnDefinitions;
            if (growIndex < 0 || growIndex >= cds.Count || elasticIndex < 0 || elasticIndex >= cds.Count) return;
            var grow = cds[growIndex];
            if (!grow.Width.IsAbsolute || grow.Width.Value <= 0) return;   // 收起态（0 / 星号）
            double others = 0;
            for (int i = 0; i < cds.Count; i++)
            {
                if (i == growIndex || i == elasticIndex) continue;
                var c = cds[i];
                others += c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth;
            }
            double cap = avail - others - cds[elasticIndex].MinWidth;
            if (cap < grow.MinWidth) cap = grow.MinWidth;   // 极窄窗优先护本列下限（标题行已独立全宽，不受溢出影响）
            if (grow.Width.Value > cap + 0.5)
                grow.Width = new GridLength(cap, GridUnitType.Pixel);
        }

        // 标题行宽钉扎（已废弃，2026-10-25 结构性收编）：标题行提出三列网格独占 host 全宽后，
        // 宽=槽宽由布局结构天然保证，钉扎机制删除。历史：钉扎读列 ActualWidth（滞后一轮布局），
        // 切栏连改多列时把按钮钉出窗外且无人再纠——本轮用户实录根因。

        // ── 右侧文档面板开合（2026-10-15 二稿，diff 面板同款列宽机制；文档=全局工作区跨页签常驻）──

        private void ApplyDocPaneColumns(bool visible)
        {
            if (_mainAreaGrid == null || _docPaneHost == null) return;
            if (visible)
            {
                // 基准宽取现算槽宽（MainAreaSlotWidth：切栏连改列时列 ActualWidth 滞后一轮
                // 布局，旧实现拿它当 cap 基准会把右栏设得过宽、加剧溢出，2026-10-25）
                double mainW = MainAreaSlotWidth();
                // 标题行 tabBorder 是 ColumnSpan=3、宽=三列之和——列2 越过 mainW−6−列0Min(420)
                // 即三列和超出可用宽，右端出窗、窗口按钮被裁（2026-10-20 拖右栏后按钮消失根因）。
                // 一切入口（公式宽/用户拖动宽）统一钳到该上限，只留 320 视觉下限给超窄窗。
                // 中栏下限取 mainArea 列0 实时 MinWidth（开=420/收=0）——硬编码 420 会把"只右栏"
                // 下铺满的右栏错钳回窄宽（2026-10-20）。
                double cap = Math.Max(320, mainW - (_chatPaneOpen ? DocSplitterWidth : 0) - _mainAreaGrid.ColumnDefinitions[0].MinWidth);   // 中栏收起=拖动列归零，不预留
                double w;
                if (!_chatPaneOpen)
                    // 中栏收起（仅右栏）=右栏铺满剩余宽，公式/用户宽一概不用（2026-10-25 用户
                    // 实录：仅右栏下点空态启动器开 SQL 页签 → OpenRegisteredPane→本方法按
                    // 42% 公式宽把卡片设窄，SetChatPaneOpen 的铺满被覆盖——右侧再露窗底色带）。
                    w = cap;
                else if (_docPaneUserWidth.HasValue) w = _docPaneUserWidth.Value;
                else if (ActualWidth <= 0) w = 480;   // 构造期未布局：先给默认宽（真文档窗口给足空间），开窗后拖动定稿
                else
                {
                    // 文档面板（Excel 等真文档）比 diff 详情栏吃宽：480 起、窗口 42% 封顶
                    w = Math.Min(ActualWidth * 0.42, Math.Max(480, mainW * 0.5));
                }
                w = Math.Min(w, cap);
                var paneCol = _mainAreaGrid.ColumnDefinitions[2];
                paneCol.MinWidth = 320;   // 拖动下限；收起时须回 0 才能折叠
                paneCol.Width = new GridLength(w, GridUnitType.Pixel);
                _mainAreaGrid.ColumnDefinitions[1].Width = new GridLength(_chatPaneOpen ? DocSplitterWidth : 0, GridUnitType.Pixel);   // 中栏收起=拖动列归零（2026-10-29）
                _docSplitter.Visibility = _chatPaneOpen ? Visibility.Visible : Visibility.Collapsed;   // 中栏收起时分隔条贴左缘无意义，藏掉防误拖
                SyncDocPaneCardChrome();   // 卡片右缘：全屏类布局贴窗（2026-11-04），常规三栏留呼吸位
                _docHandle.Visibility = Visibility.Collapsed;
                if (_sideTabsHost != null) _sideTabsHost.Visibility = Visibility.Visible;   // 页签行在主标题行：随右栏显
            }
            else
            {
                var paneCol = _mainAreaGrid.ColumnDefinitions[2];
                paneCol.MinWidth = 0;
                paneCol.Width = new GridLength(0, GridUnitType.Pixel);
                _mainAreaGrid.ColumnDefinitions[1].Width = new GridLength(0, GridUnitType.Pixel);   // 外挂模式:右栏收起即全收,无把手位(用户裁定不要)
                _docSplitter.Visibility = Visibility.Collapsed;
                _docHandle.Visibility = Visibility.Collapsed;
                if (_sideTabsHost != null) _sideTabsHost.Visibility = Visibility.Collapsed;   // 右栏收起：标题行页签同步藏
                SyncDocPaneCardChrome();   // 卡片常在圆角边框（把手态也保留）
            }
            UpdateWindowMinWidth();
        }

        // ── 三栏开合（布局四期：侧栏 ☰ 在节头；文档面板标题行=页签+＋；会话主体不收）──

        /// <summary>文档面板标题栏小按钮（SidebarIconButton 复用：圆形 hover、手型、tooltip）。</summary>
        private SidebarIconButton MakeDocCaptionButton(string glyph, string tooltip)
        {
            var tb = new TextBlock { Text = glyph, FontSize = 11, Foreground = SettingsTheme.TextSecondary };
            return new SidebarIconButton(tb, tooltip, SettingsTheme.TextSecondary, SettingsTheme.AccentBrush, box: 24);
        }

        /// <summary>边缘把手（布局四期修，2026-10-15 用户反馈"收起后无展开入口"）：整列全高透明
        /// 命中层 + 居中 14×48 圆角小条（箭头 + 主题色文字，hover 高亮）。首版 6px 半透明细条
        /// 视觉上不可见等于没有——可见性优先，半透明灰底黑白通吃不随主题细调。</summary>
        private Border BuildEdgeHandle(string glyph, string tooltip, Action onOpen)
        {
            var tb = new TextBlock
            {
                Text = glyph,
                FontSize = 10,
                Foreground = SettingsTheme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var bar = new Border
            {
                Width = 14,
                Height = 48,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(0x18, 0x80, 0x80, 0x80)),
                Child = tb
            };
            bar.MouseEnter += (s, e) => { bar.Background = new SolidColorBrush(Color.FromArgb(0x38, 0x80, 0x80, 0x80)); tb.Foreground = SettingsTheme.AccentBrush; };
            bar.MouseLeave += (s, e) => { bar.Background = new SolidColorBrush(Color.FromArgb(0x18, 0x80, 0x80, 0x80)); tb.Foreground = SettingsTheme.TextSecondary; };
            var wrap = new Border { Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
            wrap.Child = bar;   // 固定尺寸子元素在 Border 内居中；wrap 全高命中点击同样展开
            wrap.MouseLeftButtonUp += (s, e) => onOpen();
            return wrap;
        }

        /// <summary>栏位布局五键平铺（2026-11-05 用户裁定：下拉列表改全部显示在标题栏上）：
        /// 每键=窗形外框+左/中/右三内块图标（本组合一次成型——显示实心/隐藏淡实心，A 案），
        /// 点击直切 ApplyLayoutMode（点已选键=幂等重放）；tooltip=组合名（无下拉卡了，系统
        /// 气泡不再打架，恢复正常启用）。顺序沿用 2026-10-25 用户枚举：左+中/中+右/仅中/仅右/左中右。</summary>
        private LayoutModeButton[] MakeLayoutModeButtons()
        {
            var combos = new[]
            {
                new { Left = true,  Center = true,  Right = false, Label = "左栏 + 中栏" },
                new { Left = false, Center = true,  Right = true,  Label = "中栏 + 右栏" },
                new { Left = false, Center = true,  Right = false, Label = "仅中栏" },
                new { Left = false, Center = false, Right = true,  Label = "仅右栏" },
                new { Left = true,  Center = true,  Right = true,  Label = "左栏 + 中栏 + 右栏" }
            };
            var list = new List<LayoutModeButton>(combos.Length);
            foreach (var combo in combos)
            {
                var entry = new LayoutModeButton
                {
                    Left = combo.Left, Center = combo.Center, Right = combo.Right, Label = combo.Label
                };
                var btn = MkTabButton(" ", false);   // 壳=页签按钮（圆角 7 + TabHover）；Tag=选中位（TabHover 据此跳过）
                btn.Padding = new Thickness(9, 4, 9, 4);   // 图标按钮收窄内边距（文字页签 22）
                btn.ToolTip = combo.Label;
                var icon = BuildLayoutPreviewIcon(out entry.Frame, out entry.LeftBlock,
                    out entry.CenterBlock, out entry.RightBlock);
                btn.Content = icon;
                btn.Click += (s, e) => ApplyLayoutMode(entry.Left, entry.Center, entry.Right);
                entry.Btn = btn;
                list.Add(entry);
            }
            return list.ToArray();
        }

        /// <summary>栏位图标构造：窗形外框（18×14）+左/中/右三块（左右 3.5 宽贴翼、中块
        /// 吃剩余宽）。out 吐四块引用——布局键建键时按组合一次成型虚实，选中态/主题刷重上色。
        /// 2026-11-05 A 案：帧线 1.25 + 像素对齐，消 1×/125% 下描边发虚。</summary>
        private static Grid BuildLayoutPreviewIcon(out System.Windows.Shapes.Rectangle frame,
            out System.Windows.Shapes.Rectangle left, out System.Windows.Shapes.Rectangle center,
            out System.Windows.Shapes.Rectangle right)
        {
            frame = new System.Windows.Shapes.Rectangle
            {
                Width = 18,
                Height = 14,
                RadiusX = 3,
                RadiusY = 3,
                StrokeThickness = 1.25,
                SnapsToDevicePixels = true
            };
            left = new System.Windows.Shapes.Rectangle
            {
                Width = 3.5,
                Height = 8,
                RadiusX = 1.2,
                RadiusY = 1.2,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 1, 0),
                SnapsToDevicePixels = true
            };
            right = new System.Windows.Shapes.Rectangle
            {
                Width = 3.5,
                Height = 8,
                RadiusX = 1.2,
                RadiusY = 1.2,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(1, 0, 0, 0),
                SnapsToDevicePixels = true
            };
            center = new System.Windows.Shapes.Rectangle
            {
                Height = 8,
                RadiusX = 1.2,
                RadiusY = 1.2,
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true
            };
            var blocks = new DockPanel
            {
                Margin = new Thickness(1.5, 0, 1.5, 0),
                LastChildFill = true,
                SnapsToDevicePixels = true
            };
            DockPanel.SetDock(left, Dock.Left);
            DockPanel.SetDock(right, Dock.Right);
            blocks.Children.Add(left);
            blocks.Children.Add(right);
            blocks.Children.Add(center);   // LastChildFill：中栏块吃剩余宽（天然比两翼宽）
            var icon = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            icon.Children.Add(frame);
            icon.Children.Add(blocks);
            return icon;
        }

        /// <summary>栏位块虚实刷（布局键图标）：显示=实心填充；隐藏=同色 13% 淡实心
        /// （2026-11-05 用户选 A：虚线在小尺寸下断点发毛，改低浓度透明填充保栏位语义）。</summary>
        private static void PaintLayoutBlock(System.Windows.Shapes.Rectangle block, bool visible, Brush fg)
        {
            if (fg == null)   // ctor 早于 SidebarPalette.ApplyTheme：先留空，随后的主题刷补色
            {
                block.Fill = null;
                block.Stroke = null;
                block.StrokeDashArray = null;
                return;
            }
            if (visible) { block.Fill = fg; block.Stroke = null; block.StrokeDashArray = null; }
            else
            {
                var ghost = fg.Clone();
                ghost.Opacity = 0.13;
                ghost.Freeze();
                block.Fill = ghost;
                block.Stroke = null;
                block.StrokeDashArray = null;
            }
        }

        /// <summary>应用栏位布局（下拉卡选中项→2026-11-05 起为标题栏布局键直切）：先退出文档最大化（其"侧栏收+会话压420"残留
        /// 随切换还原），再定左/右栏，最后定中栏——SetChatPaneOpen(false) 才会把右栏铺满剩余宽。
        /// 预设即显式选择（2026-10-29 仅中栏回归）：先作废"全屏自动收起"旗标，防切组合时
        /// 自动还原把侧栏拉回（选"中栏+右栏"曾自动冒出左栏）。</summary>
        private void ApplyLayoutMode(bool showLeft, bool showCenter, bool showRight)
        {
            if (_docMaximized) SetDocPaneMaximized(false);
            _sidebarAutoCollapsed = false;
            SetSidebarOpen(showLeft);
            SetDocPaneOpen(showRight);
            SetChatPaneOpen(showCenter);
        }

        // ── 栏位布局记忆（2026-11-04 用户需求：每种分栏模式各记一套栏宽比例，关掉再开原样恢复）──

        /// <summary>组合键 = 左/中/右 三连 1/0（"111"=三栏、"110"=左+中、"011"=中+右、
        /// "010"=仅中、"001"=仅右）。各组合各记一套栏宽比例，互不继承。</summary>
        private string CurrentLayoutModeKey()
            => (_sidebarOpen ? "1" : "0") + (_chatPaneOpen ? "1" : "0") + (_docPaneOpen ? "1" : "0");

        /// <summary>最外层开合事务开始：先按当前实际列宽记下本组合的比例（组合键还没变），
        /// 嵌套开合（SetDocPaneOpen→侧栏连带收起等）只记一次。启动恢复中不回写——否则默认
        /// 布局的宽会盖掉存档。</summary>
        private void BeginLayoutMutation()
        {
            if (_layoutMutationDepth++ > 0) return;
            _layoutKeyAtBegin = CurrentLayoutModeKey();
            if (!_restoringLayout) CaptureLayoutWidthsForCurrentMode();
        }

        /// <summary>事务结束：组合真的变了才回放目标组合的记忆宽（只改宽度没换组合时保留现状）。</summary>
        private void EndLayoutMutation()
        {
            if (_layoutMutationDepth <= 0) return;
            if (--_layoutMutationDepth > 0) return;
            if (CurrentLayoutModeKey() == _layoutKeyAtBegin) return;
            ApplyLayoutWidthsForCurrentMode();
        }

        /// <summary>把当前组合的实际栏宽折算成比例存进记忆（侧栏=窗宽占比、文档栏=主区槽宽占比；
        /// 窗口尺寸变了下次也能按比例还原）。</summary>
        private void CaptureLayoutWidthsForCurrentMode()
        {
            if (_root == null || _mainAreaGrid == null) return;
            double win = _root.ActualWidth;
            if (win <= 0) return;
            string key = CurrentLayoutModeKey();
            HarnessConfig.LayoutWidthMemory mem;
            if (!_layoutWidths.TryGetValue(key, out mem))
            {
                mem = new HarnessConfig.LayoutWidthMemory();
                _layoutWidths[key] = mem;
            }
            double sidebarW = _root.ColumnDefinitions[0].ActualWidth;
            if (_sidebarOpen)
            {
                if (_liveSidebarRatio.HasValue) mem.SidebarRatio = Math.Round(_liveSidebarRatio.Value, 4);
                else if (sidebarW >= 264) mem.SidebarRatio = Math.Round(sidebarW / win, 4);
            }
            if (_chatPaneOpen && _docPaneOpen)
            {
                double slot = MainAreaSlotWidth();
                double docW = _mainAreaGrid.ColumnDefinitions[2].ActualWidth;
                // 优先记实时比例（窗口过窄时当前宽被钳过，记实际会把比例记小）；
                // 没拖过（公式宽）才按当次实际宽折算。
                if (_liveDocRatio.HasValue) mem.DocRatio = Math.Round(_liveDocRatio.Value, 4);
                else if (slot > 0.5 && docW >= 320 && docW < slot - 1)
                    mem.DocRatio = Math.Round(docW / slot, 4);
            }
        }

        /// <summary>回放当前组合的记忆宽；没记忆过的组合回默认（侧栏 280 / 文档 42% 公式宽），
        /// 不继承别的组合调过的宽。</summary>
        private void ApplyLayoutWidthsForCurrentMode()
        {
            if (_root == null || _mainAreaGrid == null) return;
            double win = _root.ActualWidth;
            if (win <= 0) return;
            HarnessConfig.LayoutWidthMemory mem;
            _layoutWidths.TryGetValue(CurrentLayoutModeKey(), out mem);
            if (_sidebarOpen)
            {
                double w = mem != null && mem.SidebarRatio.HasValue ? mem.SidebarRatio.Value * win : 280;
                w = ClampSidebarWidth(w, win);
                _sidebarUserWidth = w;
                _liveSidebarRatio = Math.Round(w / win, 4);   // 无记忆也按默认 280 定比例：最大化/还原等比
                _root.ColumnDefinitions[0].Width = new GridLength(w, GridUnitType.Pixel);
            }
            if (_chatPaneOpen && _docPaneOpen)
            {
                if (mem != null && mem.DocRatio.HasValue)
                {
                    double slot = MainAreaSlotWidth();   // 侧栏宽已回放，槽宽现算
                    if (slot > 0.5)
                        _docPaneUserWidth = Math.Max(320, Math.Round(mem.DocRatio.Value * slot));
                    _liveDocRatio = mem.DocRatio;
                }
                else
                {
                    _docPaneUserWidth = null;
                    _liveDocRatio = null;   // 用户没调过：公式宽随窗重算
                }
                ApplyDocPaneColumns(true);   // cap/下限统一由它钳（窗口变窄时用户宽回放不越界）
            }
        }

        /// <summary>侧栏宽统一钳制：≥264 且给主区留 ≥420 + 拖动列 5。</summary>
        private static double ClampSidebarWidth(double w, double win)
        {
            w = Math.Min(w, Math.Max(264, win - 5 - 420));
            return Math.Max(264, Math.Round(w));
        }

        /// <summary>窗口尺寸变化（最大化/还原/拉宽收窄）：按当前栏宽比例等比重放侧栏与文档栏。
        /// 侧栏比例来自拖动定稿/记忆回放（首轮布局取默认 280 定比例）；文档栏没拖过则公式宽
        /// 随窗重算。这样最大化不会把比例压扁，关窗落盘记的仍是用户选的比例。</summary>
        private void ApplyLayoutRatiosForWindowResize()
        {
            if (_root == null || _mainAreaGrid == null) return;
            double win = _root.ActualWidth;
            if (win <= 0.5) return;
            if (!_liveSidebarRatio.HasValue && _sidebarOpen)
            {
                double side = _root.ColumnDefinitions[0].ActualWidth;
                if (side >= 264) _liveSidebarRatio = side / win;
            }
            if (_sidebarOpen && _liveSidebarRatio.HasValue)
            {
                double w = ClampSidebarWidth(_liveSidebarRatio.Value * win, win);
                _sidebarUserWidth = w;
                _root.ColumnDefinitions[0].Width = new GridLength(w, GridUnitType.Pixel);
            }
            if (_chatPaneOpen && _docPaneOpen)
            {
                double slot = MainAreaSlotWidth();   // 侧栏已回放，槽宽现算
                if (slot > 0.5)
                {
                    if (_liveDocRatio.HasValue)
                        _docPaneUserWidth = Math.Max(320, Math.Round(_liveDocRatio.Value * slot));
                    ApplyDocPaneColumns(true);   // 用户宽/公式宽统一按新槽宽重算并钳制
                }
            }
        }

        /// <summary>启动恢复（Loaded 后窗宽已定）：套用上次的分栏模式 + 该模式的栏宽比例。</summary>
        private void RestoreSavedLayout()
        {
            var saved = _cfg?.LayoutWidths;
            if (saved != null && saved.Count > 0)
            {
                _layoutWidths.Clear();
                foreach (var kv in saved)
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null) _layoutWidths[kv.Key] = kv.Value;
            }
            string key = _cfg?.LayoutMode;
            if (string.IsNullOrEmpty(key) || key.Length != 3) return;
            bool l = key[0] == '1', c = key[1] == '1', r = key[2] == '1';
            if ((key[0] != '0' && key[0] != '1') || (key[1] != '0' && key[1] != '1') || (key[2] != '0' && key[2] != '1'))
                return;
            _restoringLayout = true;
            try { ApplyLayoutMode(l, c, r); }
            finally { _restoringLayout = false; }
            ApplyLayoutWidthsForCurrentMode();   // 组合相同（默认三栏）时开合事务不会回放，这里显式套一次
        }

        /// <summary>关窗落盘：记下当前组合的实际栏宽比例 + 组合键，写回 config.json。</summary>
        private void SaveLayoutState()
        {
            CaptureLayoutWidthsForCurrentMode();
            _cfg.LayoutMode = CurrentLayoutModeKey();
            var copy = new Dictionary<string, HarnessConfig.LayoutWidthMemory>(StringComparer.Ordinal);
            foreach (var kv in _layoutWidths)
            {
                if (kv.Value == null) continue;
                copy[kv.Key] = new HarnessConfig.LayoutWidthMemory
                {
                    SidebarRatio = kv.Value.SidebarRatio,
                    DocRatio = kv.Value.DocRatio
                };
            }
            _cfg.LayoutWidths = copy;
            _cfg.Save();
        }

        /// <summary>栏位布局五键挂窗口按钮组最前（初始装配与 RefreshCaptionButtons 重建后共用）：
        /// 倒序 Insert(0)——数组首键（左+中）最后插入落位 0，标题栏视觉顺序=枚举顺序
        /// （左+中…左中右）；末键（左中右）贴最小化侧 Margin(0,0,8,0) 隔开，其余键间 2px。</summary>
        private void MountLayoutButton()
        {
            if (_layoutModeButtons == null) return;
            for (int i = _layoutModeButtons.Length - 1; i >= 0; i--)
            {
                _layoutModeButtons[i].Btn.Margin = new Thickness(0, 0, 2, 0);   // 键间 2px 呼吸位
                _tabCaption.Children.Insert(0, _layoutModeButtons[i].Btn);
            }
            _layoutModeButtons[_layoutModeButtons.Length - 1].Btn.Margin
                = new Thickness(0, 0, 8, 0);   // 末键（贴最小化侧）与最小化键隔开
        }

        /// <summary>栏位布局五键选中态刷（状态源=左/中/右三栏当前开合）：三开合口与 ApplyTheme
        /// 统一调此。当前组合键=浅强调底+Business 色图标（选中页签同语言）；未命中=透明底+
        /// 次级色。虚实形状建键已定，这里只重上色——主题切换取最新刷子。</summary>
        private void RefreshLayoutMenuButton()
        {
            if (_layoutModeButtons == null) return;
            foreach (var entry in _layoutModeButtons)
            {
                bool hit = entry.Left == _sidebarOpen && entry.Center == _chatPaneOpen && entry.Right == _docPaneOpen;
                entry.Btn.Tag = hit;   // TabHover 据此跳过选中键（选中页签同款）
                entry.Btn.Background = hit ? new SolidColorBrush(SettingsTheme.AccentSoft) : Brushes.Transparent;
                var fg = hit ? SidebarPalette.Business : SettingsTheme.TextSecondary;
                entry.Frame.Stroke = fg;
                PaintLayoutBlock(entry.LeftBlock, entry.Left, fg);
                PaintLayoutBlock(entry.CenterBlock, entry.Center, fg);
                PaintLayoutBlock(entry.RightBlock, entry.Right, fg);
            }
        }

        // ── GuiTest 探针口（--layoutprobe，2026-10-25；2026-11-05 五键平铺改口）──────────

        /// <summary>GuiTest：栏位布局五键（--layoutprobe 断言挂位/渲染/选中迁移）。</summary>
        internal Button[] GuiTestLayoutModeButtons()
            => _layoutModeButtons?.Select(e => e.Btn).ToArray();

        /// <summary>GuiTest：直读三栏开合意图+实际列宽+中栏页签显隐（探针做意图/像素双断言）。
        /// 形如 L=1:280 S=5 C=1:star R=1:480 T=1——C 的 star=中栏星宽（收起=0 像素宽）；
        /// S=侧栏槽位宽（展开=5 分隔位 / 收起=0，2026-11-05 左缘把手删除后不留槽）；
        /// T=会话/轨迹页签可见（归中栏所有，中栏收起即藏）。</summary>
        internal string GuiTestLayoutRead()
        {
            var c0 = _mainSplit.ColumnDefinitions[0].Width;
            return "L=" + (_sidebarOpen ? 1 : 0) + ":" + (int)_root.ColumnDefinitions[0].Width.Value
                + " S=" + (int)_root.ColumnDefinitions[1].Width.Value
                + " C=" + (_chatPaneOpen ? 1 : 0) + ":" + (c0.GridUnitType == GridUnitType.Star ? "star" : ((int)c0.Value).ToString())
                + " R=" + (_docPaneOpen ? 1 : 0) + ":" + (int)_mainAreaGrid.ColumnDefinitions[2].Width.Value
                + " T=" + (_tabChat != null && _tabChat.Visibility == Visibility.Visible ? 1 : 0);
        }

        /// <summary>GuiTest：窗口/根网格实际宽（--layoutpersistprobe 的缩放比例断言基准）。</summary>
        internal string GuiTestWindowWidthRead()
            => "win=" + (int)Math.Round(ActualWidth) + " root=" + (int)Math.Round(_root.ActualWidth)
               + " state=" + WindowState;

        /// <summary>GuiTest：栏宽实时比例与用户宽读数（--layoutpersistprobe 定位缩放链用）。</summary>
        internal string GuiTestLayoutRatiosRead()
            => "side=" + (_liveSidebarRatio.HasValue ? _liveSidebarRatio.Value.ToString("0.####") : "-")
               + " doc=" + (_liveDocRatio.HasValue ? _liveDocRatio.Value.ToString("0.####") : "-")
               + " userR=" + (_docPaneUserWidth.HasValue ? ((int)_docPaneUserWidth.Value).ToString() : "-")
               + " slot=" + (int)Math.Round(MainAreaSlotWidth());

        /// <summary>GuiTest：标题行边界读数（--layoutprobe 出窗断言口）。hostW=主区宿主宽
        /// （=可用槽宽）、tabW=标题行宽（结构上恒等 hostW）、capRight/closeRight=窗口按钮组
        /// 右缘/最末按钮（✕）右缘在宿主坐标系下的 x（>hostW 即出窗）。</summary>
        internal string GuiTestTitleBounds()
        {
            if (_tabBorder == null || _mainAreaHost == null) return "(null)";
            double hostW = _mainAreaHost.ActualWidth;
            double tabW = _tabBorder.ActualWidth;
            var closeBtn = _tabCaption != null ? _tabCaption.Children.OfType<Button>().LastOrDefault() : null;
            double capRight = _tabCaption != null && _tabCaption.ActualWidth > 0
                ? _tabCaption.TranslatePoint(new Point(_tabCaption.ActualWidth, 0), _mainAreaHost).X : -1;
            double closeRight = closeBtn != null && closeBtn.ActualWidth > 0
                ? closeBtn.TranslatePoint(new Point(closeBtn.ActualWidth, 0), _mainAreaHost).X : -1;
            return "hostW=" + (int)hostW + " tabW=" + (int)tabW + " capRight=" + (int)capRight + " closeRight=" + (int)closeRight;
        }

        /// <summary>GuiTest：直调栏位开合（绕过下拉，探针窄窗场景用）。</summary>
        internal void GuiTestApplyLayoutMode(bool l, bool c, bool r) => ApplyLayoutMode(l, c, r);

        /// <summary>GuiTest：拖动定稿的等价入口（不发合成鼠标事件，直改列宽/用户宽）。</summary>
        internal void GuiTestSetSidebarWidth(double w)
        {
            _sidebarUserWidth = w;
            _root.ColumnDefinitions[0].Width = new GridLength(w, GridUnitType.Pixel);
            double win = _root.ActualWidth;
            if (win > 0.5) _liveSidebarRatio = Math.Round(w / win, 4);
        }

        internal void GuiTestSetDocPaneWidth(double w)
        {
            _docPaneUserWidth = w;
            if (_docPaneOpen && _chatPaneOpen) ApplyDocPaneColumns(true);
            double slot = MainAreaSlotWidth();
            double actual = _mainAreaGrid.ColumnDefinitions[2].Width.Value;
            if (_docPaneOpen && _chatPaneOpen && slot > 0.5 && actual > 0)
                _liveDocRatio = Math.Round(actual / slot, 4);
        }

        /// <summary>GuiTest：清空栏宽记忆与实时比例（--splitterprobe 的"逼公式宽"段用——
        /// 否则回放/缩放会把用户宽带回来）。</summary>
        internal void GuiTestForgetLayoutWidths()
        {
            _layoutWidths.Clear();
            _liveSidebarRatio = null;
            _liveDocRatio = null;
        }

        /// <summary>GuiTest：走关窗同一条落盘链（--layoutpersistprobe 验 config round-trip）。</summary>
        internal void GuiTestSaveLayoutState() => SaveLayoutState();

        /// <summary>GuiTest：走启动同一条恢复链（--layoutpersistprobe 验模式+比例还原）。</summary>
        internal void GuiTestRestoreSavedLayout() => RestoreSavedLayout();

        /// <summary>GuiTest：按注册表开页签（含 ApplyDocPaneColumns 真实路径，探针复现
        /// "仅右栏下点空态启动器开 SQL"用）。</summary>
        internal void GuiTestOpenRegisteredPane(string id) => OpenRegisteredPane(id);

        /// <summary>GuiTest：标题行本体（探针渲染目检）。</summary>
        internal Border GuiTestTitleRow() => _tabBorder;

        /// <summary>GuiTest：仅右栏白条取证（--plugpaneprobe C5，2026-10-25 用户实录：SQL 页签
        /// 右侧亮色竖条）——窗口/host/mainArea 三列/右栏卡片/内容区/SQL 页签/中栏内列的
        /// 实际宽与 x 偏移（窗口坐标系），定位白条归属层。</summary>
        internal string GuiTestRightPaneGeometry()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("win=").Append((int)ActualWidth).Append('x').Append((int)ActualHeight);
            if (_mainAreaHost != null) sb.Append(" host=").Append((int)_mainAreaHost.ActualWidth);
            if (_mainAreaGrid != null)
            {
                var md = _mainAreaGrid.ColumnDefinitions;
                sb.Append(" maW=").Append((int)_mainAreaGrid.ActualWidth)
                  .Append(" maCols=").Append((int)md[0].ActualWidth).Append('+').Append((int)md[1].ActualWidth).Append('+').Append((int)md[2].ActualWidth);
            }
            if (_docPaneHost != null)
                sb.Append(" card=").Append((int)_docPaneHost.ActualWidth).Append('@').Append((int)_docPaneHost.TranslatePoint(new Point(), this).X);
            if (_sideContentHost != null) sb.Append(" content=").Append((int)_sideContentHost.ActualWidth);
            var sql = _sideTabs != null ? _sideTabs.LastOrDefault(t => t.EntryId == "plugin:sql") : null;
            if (sql != null && sql.Content is FrameworkElement fe)
            {
                sb.Append(" sql=").Append((int)fe.ActualWidth).Append('@').Append((int)fe.TranslatePoint(new Point(), this).X);
                var pg = fe as Grid;
                if (pg != null)
                    sb.Append(" sqlCols=").Append(string.Join("+", pg.ColumnDefinitions.Select(c => ((int)c.ActualWidth).ToString())));
            }
            if (_mainSplit != null)
            {
                var sd = _mainSplit.ColumnDefinitions;
                sb.Append(" splitCols=").Append((int)sd[0].ActualWidth).Append('+').Append((int)sd[1].ActualWidth).Append('+').Append((int)sd[2].ActualWidth);
            }
            sb.Append(" diffOpen=").Append(_diffPaneOpen ? 1 : 0);
            return sb.ToString();
        }

        /// <summary>GuiTest：中栏（聊天列）宽度链取证（--layoutprobe 仅中栏回归，2026-10-29）：
        /// 外层 mainArea 网格实宽/三列实宽（列和须=网格宽，无溢出/无空壳）、会话列实宽、输入
        /// 宿主实宽与 ZCode 换算期望值、聊天宿主实宽与它在会话列内的左偏移（居中判据）；
        /// 另附 WinForms 输入卡实宽/中心（跨 airspace 的端到端宽度与居中判据）。</summary>
        internal string GuiTestChatColumnGeometry()
        {
            if (_mainAreaGrid == null || _mainSplit == null || _rightDock == null) return "(null)";
            var md = _mainAreaGrid.ColumnDefinitions;
            double chat = _rightDock.ActualWidth;
            double expect = (double)new ZCodeColumnWidthConverter().Convert(chat, typeof(double), null,
                System.Globalization.CultureInfo.InvariantCulture);
            double hostX = _host != null && chat > 0
                ? _host.TranslatePoint(new Point(0, 0), _rightDock).X : -1;
            double dpi = 1;
            var ps = System.Windows.PresentationSource.FromVisual(this);
            if (ps?.CompositionTarget != null) dpi = ps.CompositionTarget.TransformToDevice.M11;
            var card = _inputPanel.GetInputCardScreenBounds();
            var org = PointToScreen(new Point(0, 0));
            double inset = _host?.GuiTestContentInset ?? 0;
            // 最近右侧卡片的框线位置（2026-11-05 用户裁定「滚动条应该紧贴框线左侧，挨着」）：
            // 卡片左边框已外扩到拖动槽左缘，线−中栏右缘应=0。
            double lineGap = -1;
            Border neighbor = _diffPaneOpen && _diffPaneHost != null && _diffPaneHost.ActualWidth > 0
                ? _diffPaneHost
                : _docPaneOpen && _docPaneHost != null && _docPaneHost.ActualWidth > 0 ? _docPaneHost : null;
            if (neighbor != null && _host != null && chat > 0 && hostX >= 0)
            {
                try { lineGap = neighbor.TranslatePoint(new Point(0, 0), _rightDock).X - (hostX + _host.ActualWidth); }
                catch (InvalidOperationException) { /* 未连树：按缺省 -1 报 */ }
            }
            return "maW=" + (int)Math.Round(_mainAreaGrid.ActualWidth)
                + " maCols=" + string.Join("+", md.Select(c => ((int)Math.Round(c.ActualWidth)).ToString()))
                + " chat=" + (int)Math.Round(chat)
                + " input=" + (int)Math.Round(_inputHost.ActualWidth)
                + " expect=" + (int)Math.Round(expect)
                + " frozen=" + (_widthBindFrozen ? 1 : 0)
                + " host=" + (int)Math.Round(_host?.ActualWidth ?? 0)
                + " hostX=" + (int)Math.Round(hostX)
                + " inset=" + (int)Math.Round(inset)
                + " view=" + (int)Math.Round(Math.Max(0, (_host?.ActualWidth ?? 0) - 2 * inset))
                + " line=" + (int)Math.Round(lineGap)
                + " cardW=" + (int)Math.Round(card.Width / dpi)
                + " cardCx=" + (int)Math.Round((card.Left - org.X + card.Width / 2.0) / dpi)
                + " winW=" + (int)Math.Round(ActualWidth);
        }

        /// <summary>GuiTest：聊天滚动条几何（--layoutprobe 贴边门，2026-11-05 用户裁定
        /// 「滚动条贴中栏 chatpanel 边框的左侧」）：条形右缘=聊天栏右缘、条宽 12、
        /// 正文视口=输入列宽且两侧留白对称。</summary>
        internal string GuiTestChatScrollBarGeometry() => _host?.GuiTestScrollBarGeometry() ?? "(null)";

        /// <summary>GuiTest：窗口坐标命中点归属——"band"=被 12px 自绘 resize 热区吃掉 /
        /// "doc"=落在文档卡（插件面板容器）内 / 其余=元素类型名或 "null"。文档卡贴左缘时左缘
        /// 命中必须是 "doc"（2026-10-29 SQL 左栏悬停唤出回归门）；贴右缘时右缘同理
        /// （2026-11-04 滚动条药丸不被 resize 热区吃掉回归门）。</summary>
        internal string GuiTestEdgeHit(double x, double y)
        {
            var hit = InputHitTest(new Point(x, y)) as DependencyObject;
            if (hit == null) return "null";
            string first = null;
            for (var node = hit; node != null; )
            {
                if (first == null) first = node.GetType().Name;
                if (ReferenceEquals(node, _resizeEdgeLayer)) return "band";
                if (ReferenceEquals(node, _docPaneHost)) return "doc";
                node = node is System.Windows.Media.Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
            }
            return first;
        }

        /// <summary>GuiTest：文档卡右缘贴窗几何（--layoutprobe 2026-11-04 回归门）——窗口宽、
        /// 卡片宽/右缘（窗口坐标系）、卡片右外边距/右框线、主区三列实宽。贴边布局须
        /// cardRight=win、marginR=borderR=0、列和=网格宽（列宽短 6px 是露底色带的另一半根因）。</summary>
        internal string GuiTestDocCardRightGeometry()
        {
            if (_docPaneHost == null || _mainAreaGrid == null) return "(null)";
            double right = _docPaneHost.ActualWidth > 0
                ? _docPaneHost.TranslatePoint(new Point(_docPaneHost.ActualWidth, 0), this).X : -1;
            var md = _mainAreaGrid.ColumnDefinitions;
            return "win=" + (int)Math.Round(ActualWidth)
                + " card=" + (int)Math.Round(_docPaneHost.ActualWidth)
                + " cardRight=" + (int)Math.Round(right)
                + " marginR=" + (int)Math.Round(_docPaneHost.Margin.Right)
                + " borderR=" + (int)Math.Round(_docPaneHost.BorderThickness.Right)
                + " maW=" + (int)Math.Round(_mainAreaGrid.ActualWidth)
                + " cols=" + string.Join("+", md.Select(c => ((int)Math.Round(c.ActualWidth)).ToString()));
        }

        /// <summary>GuiTest：第 index 键图标虚实读数——三块各 solid/ghost（对应本组合栏显示/隐藏，
        /// 建键一次成型不随切换变——探针逐键断言形状恒定）。</summary>
        internal string GuiTestLayoutIconRead(int index)
        {
            var e = _layoutModeButtons?.ElementAtOrDefault(index);
            if (e == null) return "(null)";
            string Read(System.Windows.Shapes.Rectangle b, bool open)
            {
                if (open) return b.Fill != null && b.Stroke == null ? "solid" : "FILL-LOST";
                return b.Fill != null && b.Stroke == null && b.Fill.Opacity > 0.05 && b.Fill.Opacity < 0.25
                    ? "ghost" : "GHOST-LOST";
            }
            return "L=" + Read(e.LeftBlock, e.Left)
                + " C=" + Read(e.CenterBlock, e.Center)
                + " R=" + Read(e.RightBlock, e.Right);
        }

        /// <summary>GuiTest：程序化点第 index 键（走真实 Click 路径直切布局）。</summary>
        internal bool GuiTestClickLayoutMode(int index)
        {
            var e = _layoutModeButtons?.ElementAtOrDefault(index);
            if (e?.Btn == null) return false;
            e.Btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return true;
        }

        /// <summary>GuiTest：五键选中位读数——"标签:0/1"逗号串联（断言仅当前组合键选中）。</summary>
        internal string GuiTestLayoutSelectedRead()
            => _layoutModeButtons == null ? "(null)"
               : string.Join(",", _layoutModeButtons.Select(e => e.Label + ":" + (e.Selected ? 1 : 0)));

        private void SetSidebarOpen(bool open)
        {
            BeginLayoutMutation();
            try { SetSidebarOpenCore(open); }
            finally { EndLayoutMutation(); }
        }

        private void SetSidebarOpenCore(bool open)
        {
            _sidebarOpen = open;
            if (open) _sidebarAutoCollapsed = false;   // 手动展开=接管，离开全屏不再自动还原
            RefreshLayoutMenuButton(); // 栏位布局键左栏块虚实随之（2026-10-25 三块图标含左栏）
            if (open)
            {
                _root.ColumnDefinitions[0].MinWidth = 264;
                _root.ColumnDefinitions[0].Width = new GridLength(_sidebarUserWidth, GridUnitType.Pixel);
                _root.ColumnDefinitions[1].Width = new GridLength(5, GridUnitType.Pixel);
                _sidebarSplitter.Visibility = Visibility.Visible;
            }
            else
            {
                _root.ColumnDefinitions[0].MinWidth = 0;
                _root.ColumnDefinitions[0].Width = new GridLength(0, GridUnitType.Pixel);
                _root.ColumnDefinitions[1].Width = new GridLength(0, GridUnitType.Pixel);   // 槽位归零：无把手（2026-11-05 用户裁定）
                _sidebarSplitter.Visibility = Visibility.Collapsed;
            }
            UpdateSidebarEdgeSlot();
            UpdateWindowMinWidth();
            SyncComposerSidebarEntry();
        }

        private bool _sidebarAutoCollapsed;   // 全屏类布局自动收起的侧栏——离开全屏自动还原；用户手动展开即取消还原

        /// <summary>全屏类布局（仅右栏/插件最大化）侧栏同步（2026-10-29 用户裁定
        /// "仅右栏时插件左侧还有 2 个竖块"）：全屏=侧栏连分隔位一起收（左缘零残留）；离开
        /// 全屏=若侧栏是被自动收起的则自动还原。手动 ☰ 展开侧栏即清旗标，之后不再自动还原。
        /// 判据只看会话列在不在（2026-10-29 仅中栏回归）：右栏收起但会话还在（仅中栏/左栏+中栏）
        /// 不是全屏——旧判据把"右栏收起"算全屏，选"左栏+中栏"侧栏被连带收掉、再选"中栏+右栏"
        /// 又被旗标自动拉回，预设组合的显式左右意图被覆盖（--layoutprobe BAD0/BAD1）。</summary>
        private void SyncSidebarForFullscreenArrangement()
        {
            bool fullscreen = _docMaximized || !_chatPaneOpen;
            if (fullscreen && _sidebarOpen)
            {
                _sidebarAutoCollapsed = true;
                SetSidebarOpen(false);
            }
            else if (!fullscreen && _sidebarAutoCollapsed)
            {
                _sidebarAutoCollapsed = false;
                SetSidebarOpen(true);
            }
        }

        /// <summary>全屏几何守卫（2026-10-29 三轮，用户截图取证：内容区左缘仍现 19px 白条+1px
        /// 线、线不穿标题行=mainArea 级遗留列）：任何入口遗漏（菜单调用顺序/窗口尺寸还原/拖动
        /// 残留/标志位错位）都在每轮布局后强制收口——侧栏列0+槽位0+拖动列0+卡片左线0；会话列
        /// 只在会话本就不在时归零。旧判据把"右栏收起"也算全屏，仅中栏的外层列0 被拍成 0——
        /// 会话列被 MinWidth=420 顶住溢出网格，聊天列左贴边只剩 420 宽（2026-10-29 用户实录
        /// "仅中栏时聊天面板没有居中、没有合适宽度"）。改列会再触发 LayoutUpdated，比对无改动
        /// 即停（无死循环）。</summary>
        private void EnforceFullscreenGeometry()
        {
            if (_root == null || _mainAreaGrid == null) return;
            bool chatHidden = _docMaximized || !_chatPaneOpen;   // 会话列本就不在（仅右栏/插件最大化）
            if (!chatHidden && _docPaneOpen) return;             // 常规布局（含中栏+右栏）不干预
            if (chatHidden && _sidebarOpen) { _sidebarAutoCollapsed = true; SetSidebarOpen(false); }   // 走正式口保旗标一致（离开全屏自动还原）
            if (!_sidebarOpen)                                   // 侧栏已收起才清列（用户手动 ☰ 展开时尊重）
            {
                var rc = _root.ColumnDefinitions;
                if (rc.Count > 1)
                {
                    if (rc[0].Width.Value != 0 || rc[0].MinWidth != 0) { rc[0].MinWidth = 0; rc[0].Width = new GridLength(0, GridUnitType.Pixel); }
                    if (rc[1].Width.Value != 0) rc[1].Width = new GridLength(0, GridUnitType.Pixel);
                }
            }
            if (chatHidden)
            {
                // 会话列不在：外层列0/拖动列归零，右栏卡片才能贴满整槽
                var mc = _mainAreaGrid.ColumnDefinitions;
                if (mc.Count > 1)
                {
                    if (mc[0].Width.Value != 0 || mc[0].MinWidth != 0) { mc[0].MinWidth = 0; mc[0].Width = new GridLength(0, GridUnitType.Pixel); }
                    if (mc[1].Width.Value != 0) mc[1].Width = new GridLength(0, GridUnitType.Pixel);
                }
            }
            if (_docPaneHost != null) SyncDocPaneCardChrome();   // 左线随中栏收起清零 + 右缘贴窗（2026-11-04）
        }

        /// <summary>侧栏槽位同步（2026-11-05 用户裁定：中栏左缘展开把手删除）：展开给 5px
        /// 分隔位，收起槽位归零——重开入口=composer 左栏键 / Ctrl+B / 栏位布局键。
        /// 调用时机需早于 MainAreaSlotWidth 现算（槽位宽参与铺满右栏）。</summary>
        private void UpdateSidebarEdgeSlot()
        {
            if (_root != null && _root.ColumnDefinitions.Count > 1)
                _root.ColumnDefinitions[1].Width = new GridLength(_sidebarOpen ? 5 : 0, GridUnitType.Pixel);
            SyncResizeEdgeForFlushContent();
        }

        /// <summary>左/右缘内容可交互性（2026-10-29 左缘；2026-11-04 右缘）：resize 边缘层
        /// 12px 透明热区压在窗口四边最外层（ZIndex 60），文档卡贴边时会把插件面板的边缘交互
        /// 整条盖住——左缘是插件内容（SQL 树行/行号槽，2026-11-05 取消悬停条后仍需可点），
        /// 右缘是滚动条药丸（卡片贴窗后药丸整枚落在热区里，拖不动）。此处让中段让位：四角
        /// 仍可从边角缩放，其余三边不受影响。
        /// 2026-11-05：聊天滚动条改贴中栏右缘后，中栏贴窗（右栏收起）时条形也整枚落在
        /// 热区里——同款让位（右栏关闭时 chat 列吃满到窗口右缘）。</summary>
        private void SyncResizeEdgeForFlushContent()
        {
            if (_resizeEdgeLeftMid == null) return;
            bool docFlushLeft = !_sidebarOpen && _docPaneOpen && (_docMaximized || !_chatPaneOpen);
            _resizeEdgeLeftMid.IsHitTestVisible = !docFlushLeft;
            bool docFlushRight = _docPaneOpen && (_docMaximized || !_chatPaneOpen);
            bool chatFlushRight = _chatPaneOpen && !_docPaneOpen && !_diffPaneOpen;
            if (_resizeEdgeRightMid != null)
                _resizeEdgeRightMid.IsHitTestVisible = !(docFlushRight || chatFlushRight);
        }

        /// <summary>文档卡右侧贴边（2026-11-04 用户实录"编辑器和结果区的右侧还有那么宽的东西"）：
        /// 全屏类布局（仅右栏/插件最大化）卡片须真正铺到窗口右缘——右侧 3px 呼吸位+1px 框线
        /// 叠在列宽短 6px 之上，就是用户看到的那条 12px 窗口底色带。常规三栏保留呼吸位+右线
        /// （2026-10-21 用户裁定"右栏右边框太粗"，10px→3px 后的形态）。右缘 resize 热区随之
        /// 让位（贴边后滚动条药丸落在热区内，不让位就拖不动）。
        /// 左缘（2026-11-05 用户裁定「滚动条应该紧贴框线左侧，挨着」）：中栏+右栏并排时卡片
        /// 左边框外扩一个拖动槽宽（margin −6 + padding 6，内容原位不动），框线正好落回中栏
        /// 右缘——聊天滚动条本就贴中栏右缘，于是与框线相挨；拖动槽（透明分隔条已压在卡片上方）
        /// 仍整条可拖，视觉上归入卡片左留白。</summary>
        private void SyncDocPaneCardChrome()
        {
            if (_docPaneHost == null) return;
            Thickness margin, border, padding;
            if (!_docPaneOpen)
            {
                margin = new Thickness(0, 0, 3, 4);
                border = new Thickness(1);
                padding = new Thickness(0);
            }
            else
            {
                bool flush = _docMaximized || !_chatPaneOpen;   // 仅右栏/插件最大化=卡片即窗口右缘
                bool bleedLeft = !flush;                        // 中栏在左=拖动槽存在，框线外扩到槽左缘
                double bleed = bleedLeft ? DocSplitterWidth : 0;
                margin = new Thickness(bleedLeft ? -bleed : 0, 0, flush ? 0 : 3, 4);
                border = new Thickness(flush ? 0 : 1, 0, flush ? 0 : 1, 1);
                padding = new Thickness(bleed, 0, 0, 0);
            }
            // 幂等：EnforceFullscreenGeometry 每轮 LayoutUpdated 都会调到，无条件赋值会自激布局
            if (_docPaneHost.Margin != margin) _docPaneHost.Margin = margin;
            if (_docPaneHost.BorderThickness != border) _docPaneHost.BorderThickness = border;
            if (_docPaneHost.Padding != padding) _docPaneHost.Padding = padding;
            SyncResizeEdgeForFlushContent();
        }

        /// <summary>中央区（会话/轨迹）开合（布局六期补，三栏可藏收官）：收起 = 文档/diff 铺满
        /// 主区像素宽；恢复 = 会话列回默认星宽。输入面板在中央区里——收起时点任意页签即恢复。</summary>
        private void SetChatPaneOpen(bool open)
        {
            BeginLayoutMutation();
            try { SetChatPaneOpenCore(open); }
            finally { EndLayoutMutation(); }
        }

        private void SetChatPaneOpenCore(bool open)
        {
            _chatPaneOpen = open;
            SyncSidebarForFullscreenArrangement();   // 全屏类布局侧栏连带收起（须在槽宽计算前——侧栏列归零后才不残留）
            RefreshLayoutMenuButton();   // 栏位布局键中栏块虚实同步（状态源=三栏开合口）
            // 中栏页签（会话/轨迹）归中栏所有（2026-10-25 用户裁定）：中栏收起即随藏——
            // 恢复走栏位布局五键（原"点任意页签恢复"入口随页签一起隐藏，SwitchTab 逻辑保留不碍）。
            _tabChat.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _tabTrace.Visibility = _tabChat.Visibility;
            // 侧栏槽先定（2026-10-29 仅右栏右缘 12px 空白回归）：以下 else 分支按
            // MainAreaSlotWidth 现算铺满右栏，槽位列此时若未收口，铺出来的右栏
            // 就短一截、右缘露窗底色条——须在槽宽计算前收口。
            UpdateSidebarEdgeSlot();
            if (open)
            {
                _rightDock.Visibility = Visibility.Visible;
                // 外层 mainArea 列0（主区，含标题行+_mainSplit）还原——收起时归零（见 else 注释）
                _mainAreaGrid.ColumnDefinitions[0].MinWidth = 420;
                _mainAreaGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                _mainSplit.ColumnDefinitions[0].MinWidth = 420;
                _mainSplit.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);   // 回默认星宽（原布局）
                if (_docPaneOpen) ApplyDocPaneColumns(true);   // 文档栏从"占满"态回公式/用户宽
            }
            else
            {
                _mainSplit.ColumnDefinitions[0].MinWidth = 0;
                _mainSplit.ColumnDefinitions[0].Width = new GridLength(0, GridUnitType.Pixel);
                _rightDock.Visibility = Visibility.Collapsed;   // 0宽列不裁剪子元素:输入面板曾溢出显示(2026-10-16 用户实测)
                // 外层 mainArea 列0 须同步归零：只塌内层 _mainSplit 的话，外层列0 被 MinWidth=420
                // 顶住塌不下——右栏铺满后三列和溢出窗口，标题行（跨三列）右端图标被推出窗外，
                // 主区列还留 420px 空壳（2026-10-20 用户实测"只右栏：中栏没消失+标题图标不见"）。
                // 0 像素宽（非 Star）防窗口放大时星号列吃掉剩余空间把空壳弹回来。
                _mainAreaGrid.ColumnDefinitions[0].MinWidth = 0;
                _mainAreaGrid.ColumnDefinitions[0].Width = new GridLength(0, GridUnitType.Pixel);
                _docSplitter.Visibility = Visibility.Collapsed;   // 中栏收起后拖动区贴左缘无意义，藏掉防误拖
                _mainAreaGrid.ColumnDefinitions[1].Width = new GridLength(0, GridUnitType.Pixel);   // 拖动列一并归零（2026-10-29 用户裁定：仅右栏左缘不留 6px 空列）
                // 中央区收起后右栏占满剩余宽。基准必须现算（MainAreaSlotWidth=窗口实际宽−侧栏
                // 两列**当前定义宽**）——读 _mainAreaGrid.ActualWidth 是上一轮布局的旧值（切栏
                // 连续改列时侧栏刚收、网格实际宽还没重排），右栏会被填窄一截、卡片够不到窗口
                // 右缘，右侧露一条窗口底色带（2026-10-25 用户实录"仅右栏 SQL 页签右侧白条"根因，
                // 探针实测 maCols 和比槽宽窄 277px）。像素宽不会自动吃星号空间，须显式铺满。
                var docCol = _mainAreaGrid.ColumnDefinitions[2];
                double slot = MainAreaSlotWidth();
                if (docCol.Width.Value > 0 && slot > 0)
                    docCol.Width = new GridLength(Math.Max(320, slot), GridUnitType.Pixel);   // 拖动列已归零，直接铺满整槽
            }
            SyncDocPaneCardChrome();   // 中栏开合后卡片左右框线/右侧呼吸位同步（贴边态=0）
            UpdateWindowMinWidth();
            SyncComposerSidebarEntry();   // 中栏收起时输入面板不在，左栏入口随之隐藏
        }

        private void SetDocPaneOpen(bool open)
        {
            BeginLayoutMutation();
            try { SetDocPaneOpenCore(open); }
            finally { EndLayoutMutation(); }
        }

        private void SetDocPaneOpenCore(bool open)
        {
            // 2026-10-16 语义拆分(ZCode 式):SetDocPaneOpen 只管右栏开/合(▦/Ctrl+D);
            // 页签开关独立(「＋」开/✕ 关)——2026-10-20 用户裁定:页签全关=右栏收起(弃空态常驻),
            // 重开(▦/Ctrl+D)回空态启动器再点入口开页签。
            _docPaneOpen = open;
            // 2026-10-16 布局简化:窗口按钮恒在主标题行(tabBorder Span3 横贯全宽)——不再迁移
            RefreshLayoutMenuButton();   // 栏位布局五键选中态同步（状态源=三栏开合口）
            ApplyDocPaneColumns(open);
            UpdateSidebarEdgeSlot();   // 仅会话=全屏态：侧栏槽归零（2026-10-28 用户裁定）
            SyncSidebarForFullscreenArrangement();   // 仅会话=全屏类布局：侧栏连带收起/还原
        }

        // ── 右栏多页签 API（十期，ZCode AnimatedSidePanePanel 同款架构）──────────────
        // 页签行（顶部标题行右段）+ 内容区（列4）互斥切换；非激活页签保留状态（只藏不销毁）；
        // MVP 单"doc"页签，后续 git/terminal/browser 等按同架构追加（OpenSideTab 换 id/工厂/名）。

        private void OpenSideTab(string id, Func<UIElement> contentFactory, string title,
            string entryId = null, Action onActivated = null, Action onClosed = null)
        {
            var entry = _sideTabs.FirstOrDefault(t => t.Id == id);
            if (entry == null)
            {
                // 单实例入口在调用处未显式传回调时，回落到注册表回调（OpenSideTab 的老两参调用点
                // 仍保留：终端探针/内置页签打开）。
                if (onActivated == null || onClosed == null)
                {
                    var reg = SidePaneRegistry.Find(entryId ?? id);
                    if (onActivated == null) onActivated = reg?.OnActivated;
                    if (onClosed == null) onClosed = reg?.OnClosed;
                }
                entry = new SideTabEntry
                {
                    Id = id,
                    EntryId = entryId ?? id,
                    Title = title,
                    Header = BuildSideTabHeader(id, title),
                    Content = contentFactory(),
                    OnActivated = onActivated,
                    OnClosed = onClosed,
                };
                _sideTabs.Add(entry);
                // 页签插在「＋」启动器之前（页签在前、启动器在后）——插入位=Count-1。
                _sideTabsHost.Children.Insert(Math.Max(0, _sideTabsHost.Children.Count - 1), entry.Header);
                _sideContentHost.Children.Add(entry.Content);
            }
            ActivateSideTab(id);
        }

        private UI.TerminalPane MakeTerminalPane()
        {
            if (_terminalPane == null)
            {
                _terminalPane = new UI.TerminalPane { InitialWorkingDir = _activeProject };
                _terminalPane.Start();
            }
            return _terminalPane;
        }

        private UIElement MakePluginsPane()
        {
            _pluginsPane = new UI.PluginsPane(() => OpenSettings(5));   // 直达 设置→插件 页（凭据确认流）
            return _pluginsPane.Root;
        }

        /// <summary>＋ 左键/右键共用的页签选择菜单（注册表驱动；每次点击重建以纳入异步激活的插件）。</summary>
        private void OpenSideTabMenu(FrameworkElement anchor)
        {
            if (_sideTabMenu == null) return;
            RebuildSideTabMenu();
            _sideTabMenu.PlacementTarget = anchor;
            _sideTabMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            _sideTabMenu.IsOpen = true;
        }

        /// <summary>按注册表项开页签（容器化统一入口：＋菜单/空态启动器/GuiTest 共用）。
        /// 多实例插件（ISidePanePluginFactory）每次创建一个独立实例与独立页签；单实例入口
        /// 重复打开=激活已有页签（既有行为）。</summary>
        private void OpenRegisteredPane(string id)
        {
            var e = UI.SidePaneRegistry.Find(id);
            if (e == null) return;
            if (e.InstanceFactory != null)
            {
                UI.SidePaneEntry inst;
                try { inst = e.InstanceFactory(); }
                catch (Exception ex)
                {
                    AppLogger.Warn($"[MainWindow] 打开插件页签实例失败 {id}: {ex.Message}");
                    return;
                }
                if (inst == null) return;
                _sideTabSeq++;
                var tabTitle = AllocateSideTabTitle(e.Id, inst.Title ?? e.Title);
                OpenSideTab(e.Id + "#" + _sideTabSeq, inst.ContentFactory, tabTitle,
                    e.Id, inst.OnActivated, inst.OnClosed);
            }
            else
            {
                OpenSideTab(e.Id, e.ContentFactory, e.Title, e.Id, e.OnActivated, e.OnClosed);
            }
            ApplyDocPaneColumns(true);
        }

        /// <summary>多实例页签标题：首张=插件名，其后 SQL 2/SQL 3…（关闭后可复用最小空号）。</summary>
        private string AllocateSideTabTitle(string entryId, string baseTitle)
        {
            var used = new HashSet<string>(_sideTabs.Where(t => t.EntryId == entryId).Select(t => t.Title),
                StringComparer.Ordinal);
            if (!used.Contains(baseTitle)) return baseTitle;
            for (int i = 2; ; i++)
            {
                var candidate = baseTitle + " " + i;
                if (!used.Contains(candidate)) return candidate;
            }
        }

        /// <summary>页签菜单按注册表重建（内置在前、插件在后；Changed 事件驱动）。</summary>
        private void RebuildSideTabMenu()
        {
            if (_sideTabMenu == null) return;
            _sideTabMenu.Items.Clear();
            foreach (var pe in SidePaneRegistry.Snapshot())
            {
                var target = pe.Id;
                var mi = new MenuItem { Header = pe.Title };
                mi.Click += (s2, e2) => OpenRegisteredPane(target);
                _sideTabMenu.Items.Add(mi);
            }
        }

        /// <summary>空态启动器的页签入口按注册表重建（同上）。</summary>
        private void RebuildSideLauncherEntries()
        {
            if (_sideEmptyEntries == null) return;
            _sideEmptyEntries.Children.Clear();
            bool first = true;
            foreach (var pe in SidePaneRegistry.Snapshot())
            {
                var target = pe.Id;
                var pe2 = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(28, 14, 28, 14),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    BorderBrush = SettingsTheme.Divider,
                    Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = "▸ " + pe.Title, FontSize = 14, Foreground = SettingsTheme.TextSecondary },
                    Margin = first ? new Thickness(0) : new Thickness(0, 8, 0, 0),
                    Tag = false,
                };
                first = false;
                pe2.MouseLeftButtonUp += (s, e) => OpenRegisteredPane(target);
                pe2.MouseEnter += (s, e) => pe2.Background = new SolidColorBrush(SettingsTheme.AccentSoft);
                pe2.MouseLeave += (s, e) => pe2.Background = Brushes.Transparent;
                _sideEmptyEntries.Children.Add(pe2);
            }
        }

        /// <summary>探针：打开 SQL 页签并返回内容实例（已挂视觉树可渲染；幂等——已有实例则激活）。
        /// C2 着色像素断言用——工厂直取的实例不挂树，RenderTargetBitmap 渲不出。</summary>
        internal UIElement GuiTestOpenSqlSideTab()
        {
            var entry = WinAgent.UI.SidePaneRegistry.Find("plugin:sql");
            if (entry == null) return null;
            var tab = _sideTabs.LastOrDefault(t => t.EntryId == entry.Id);
            if (tab == null) OpenRegisteredPane(entry.Id);
            else ActivateSideTab(tab.Id);
            tab = _sideTabs.LastOrDefault(t => t.EntryId == entry.Id);
            ApplyDocPaneColumns(true);
            UpdateLayout();
            return tab?.Content;
        }

        /// <summary>探针：＋右键菜单当前页签标题清单（"终端|SQL|…"）。</summary>
        internal string GuiTestSideTabMenuTitles()
        {
            return string.Join("|", _sideTabMenu.Items.OfType<MenuItem>().Select(m => m.Header as string));
        }

        /// <summary>探针：当前打开的右栏页签数。</summary>
        internal int GuiTestSideTabCount => _sideTabs.Count;

        /// <summary>探针：当前打开的右栏页签显示名清单（多实例含 SQL 2/SQL 3 编号）。</summary>
        internal string GuiTestSideTabTitles()
        {
            return string.Join("|", _sideTabs.Select(t => t.Title));
        }

        /// <summary>探针：当前右栏页签头实际宽（DIP，逗号分隔）。</summary>
        internal string GuiTestSideTabHeaderWidths()
        {
            UpdateLayout();
            return string.Join("|", _sideTabs.Select(t => ((int)Math.Round(t.Header.ActualWidth)).ToString()));
        }

        /// <summary>探针：页签头 ✕ 几何（每张 "页头宽,✕右缘内缩,标题与✕间距"；✕ 靠右断言用）。</summary>
        internal string GuiTestSideTabCloseGeometry()
        {
            UpdateLayout();
            var parts = new List<string>();
            foreach (var t in _sideTabs)
            {
                var row = t.Header.Child as Panel;
                var texts = row?.Children.OfType<TextBlock>().ToList();
                var close = texts?.LastOrDefault(x => x.Text == "✕");
                if (close == null) { parts.Add("none"); continue; }
                var closePos = close.TransformToAncestor(t.Header).Transform(new Point(0, 0));
                var title = texts.FirstOrDefault(x => x != close);
                double gap = -1;
                if (title != null)
                {
                    var titlePos = title.TransformToAncestor(t.Header).Transform(new Point(0, 0));
                    gap = closePos.X - (titlePos.X + title.ActualWidth);
                }
                parts.Add(((int)Math.Round(t.Header.ActualWidth)) + ","
                    + ((int)Math.Round(t.Header.ActualWidth - (closePos.X + close.ActualWidth))) + ","
                    + ((int)Math.Round(gap)));
            }
            return string.Join("|", parts);
        }

        /// <summary>探针：按显示名取页签内容（多实例断言内容互不共享用）。</summary>
        internal UIElement GuiTestSideTabContentByTitle(string title)
        {
            return _sideTabs.FirstOrDefault(t => t.Title == title)?.Content;
        }

        /// <summary>探针：模拟点击标题行「＋」（与真实左键同一条处理路径），返回菜单是否打开。</summary>
        internal bool GuiTestClickAddTabButton()
        {
            var btn = _sideTabsHost?.Children.OfType<FrameworkElement>().LastOrDefault();
            if (btn == null) return false;
            OpenSideTabMenu(btn);
            return _sideTabMenu != null && _sideTabMenu.IsOpen;
        }

        /// <summary>探针(--addtabprobe)：真鼠标点标题行「＋」（SetCursorPos + 真 LEFTDOWN/UP）。
        /// 合成 RaiseEvent 测不出 caption 拖拽的 DragMove 吞掉 MouseLeftButtonUp——那正是
        /// 「点＋不弹菜单」的现场；首击可能只激活窗口，最多重试三次。</summary>
        internal void GuiTestAddTabRealClickProbe(Action<string> onDone)
        {
            var btn = _sideTabsHost?.Children.OfType<FrameworkElement>().LastOrDefault();
            if (btn == null) { onDone("RESULT=FAIL 找不到＋钮"); return; }
            if (_sideTabMenu != null) _sideTabMenu.IsOpen = false;
            var origin = new POINT();
            GetCursorPos(ref origin);
            var log = new System.Text.StringBuilder();
            int clicks = 0;
            // 700ms > 系统双击阈值：避免连点落进 caption 的双击最大化判定，只测单次点击链路
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            Action clickReal = () =>
            {
                clicks++;
                GuiTestHoverCenter(btn);
                mouse_event(0x0002, 0, 0, 0, System.UIntPtr.Zero);   // LEFTDOWN
                Task.Run(async () =>
                {
                    await Task.Delay(120);
                    mouse_event(0x0004, 0, 0, 0, System.UIntPtr.Zero);   // LEFTUP
                });
            };
            Action finish = () =>
            {
                timer.Stop();
                bool open = _sideTabMenu != null && _sideTabMenu.IsOpen;
                string titles = GuiTestSideTabMenuTitles() ?? "";
                log.Append("after=").Append(open).Append(" clicks=").Append(clicks)
                   .Append(" titles=[").Append(titles).Append("]");
                try { SetCursorPos(origin.x, origin.y); } catch { }
                if (_sideTabMenu != null) _sideTabMenu.IsOpen = false;
                bool ok = open && titles.IndexOf("SQL", StringComparison.Ordinal) >= 0;
                onDone((ok ? "RESULT=PASS " : "RESULT=FAIL ") + log);
            };
            int step = 0;
            timer.Tick += (s, e) =>
            {
                try
                {
                    if (step == 0)
                    {
                        log.Append("before=").Append(_sideTabMenu != null && _sideTabMenu.IsOpen).Append("; ");
                        try { SetForegroundWindow(new WindowInteropHelper(this).Handle); } catch { }
                        clickReal();
                        step = 1;
                        return;
                    }
                    if (_sideTabMenu != null && _sideTabMenu.IsOpen) { finish(); return; }
                    if (clicks >= 3) { finish(); return; }
                    clickReal();
                }
                catch (Exception ex)
                {
                    timer.Stop();
                    try { SetCursorPos(origin.x, origin.y); } catch { }
                    onDone("RESULT=FAIL exception " + ex.Message);
                }
            };
            timer.Start();
        }

        /// <summary>探针：关闭菜单（探针打开后收尾，避免残留弹层）。</summary>
        internal void GuiTestCloseSideTabMenu()
        {
            if (_sideTabMenu != null) _sideTabMenu.IsOpen = false;
        }

        /// <summary>探针：按显示名关页签（走与 ✕ 相同的 CloseSideTab 善后路径）。</summary>
        internal bool GuiTestCloseSideTabByTitle(string title)
        {
            var tab = _sideTabs.FirstOrDefault(t => t.Title == title);
            if (tab == null) return false;
            CloseSideTab(tab.Id);
            return true;
        }

        /// <summary>探针：点＋菜单里的指定入口（与真实 MenuItem.Click 同一条 OpenRegisteredPane 路径）。</summary>
        internal bool GuiTestClickSideTabMenuItem(string title)
        {
            var mi = _sideTabMenu != null
                ? _sideTabMenu.Items.OfType<MenuItem>().FirstOrDefault(m => (m.Header as string) == title)
                : null;
            if (mi == null) return false;
            _sideTabMenu.IsOpen = false;
            mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mi));
            return true;
        }

        /// <summary>探针：标题行整条渲染落盘（页签头宽度/多实例编号目检）。</summary>
        internal bool GuiTestSaveTitleRowPng(string file)
        {
            try
            {
                UpdateLayout();
                var el = _tabBorder;
                if (el == null || el.ActualWidth < 1 || el.ActualHeight < 1) return false;
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(el.ActualWidth), (int)Math.Ceiling(el.ActualHeight), 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(el);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var fs = File.Create(file)) enc.Save(fs);
                return true;
            }
            catch { return false; }
        }

        /// <summary>探针：整窗内容渲染落盘（真实插件的页签行/右栏整体目检）。</summary>
        internal bool GuiTestSaveWindowPng(string file)
        {
            try
            {
                UpdateLayout();
                var el = (FrameworkElement)_root ?? this;
                if (el.ActualWidth < 1 || el.ActualHeight < 1) return false;
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(el.ActualWidth), (int)Math.Ceiling(el.ActualHeight), 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(el);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var fs = File.Create(file)) enc.Save(fs);
                return true;
            }
            catch { return false; }
        }

        /// <summary>探针：＋菜单弹层几何/条目文本（"w×h items=…"；弹层未开=空）。</summary>
        internal string GuiTestSideTabMenuGeometry()
        {
            if (_sideTabMenu == null || !_sideTabMenu.IsOpen) return "";
            return ((int)Math.Round(_sideTabMenu.ActualWidth)) + "x"
                + ((int)Math.Round(_sideTabMenu.ActualHeight)) + " items=["
                + string.Join("|", _sideTabMenu.Items.OfType<MenuItem>()
                    .Select(m => (m.Header as string) + ":" + (int)Math.Round(m.ActualWidth))) + "]";
        }

        /// <summary>探针：＋菜单弹层渲染落盘（ContextMenu 独立弹窗，标题行渲染不含它）。</summary>
        internal bool GuiTestSaveSideTabMenuPng(string file)
        {
            try
            {
                if (_sideTabMenu == null || !_sideTabMenu.IsOpen) return false;
                _sideTabMenu.UpdateLayout();
                if (_sideTabMenu.ActualWidth < 1 || _sideTabMenu.ActualHeight < 1) return false;
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(_sideTabMenu.ActualWidth), (int)Math.Ceiling(_sideTabMenu.ActualHeight), 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(_sideTabMenu);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var fs = File.Create(file)) enc.Save(fs);
                return true;
            }
            catch { return false; }
        }

        /// <summary>探针：空态启动器当前页签入口标题清单。</summary>
        internal string GuiTestSideLauncherTitles()
        {
            return string.Join("|", _sideEmptyEntries.Children.OfType<Border>()
                .Select(b => (b.Child as TextBlock)?.Text ?? ""));
        }

        /// <summary>右栏空态启动器(ZCode openTabLauncher 同款):居中入口列表,点击开对应页签。
        /// 2026-10-20 起页签全关=右栏收起,此态只在右栏开着且无页签时露出(启动默认/▦重开)。
        /// 底层常驻于内容区,被激活页签自然遮盖。</summary>
        private void BuildSideEmptyLauncher()
        {
            _sideEmpty = new Grid { Background = ChatPanelBgBrush() };
            var box = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var title = new TextBlock
            {
                Text = "右侧面板",
                FontSize = 16,
                Foreground = SettingsTheme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 14),
            };
            box.Children.Add(title);
            // 页签入口：注册表驱动动态重建（容器化 + 插件异步激活晚注册——同＋右键菜单）
            var entries = _sideEmptyEntries = new StackPanel();
            box.Children.Add(entries);
            RebuildSideLauncherEntries();

            _sideEmpty.Children.Add(box);
        }

        /// <summary>页签头：Border 自绘（页签视觉：圆角 7 底 + 选中 AccentSoft）——不能用 Button，
        /// Button 捕获鼠标会让内部 ✕ 的 MouseLeftButtonUp 永远收不到（用户实测关闭无效）。
        /// doc 页签标题=插件上报的文档名。</summary>
        private Border BuildSideTabHeader(string id, string title)
        {
            if (id == "doc")
            {
                if (_docTitle == null)
                {
                    _docTitle = new TextBlock
                    {
                        Text = title,
                        FontSize = 12.5,   // 与主行页签字号一致（垂直基线对齐）
                        Foreground = SettingsTheme.TextSecondary,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Left,   // 左列自然宽（✕ 由右列贴边）
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 200
                    };
                }
                else
                {
                    // 重开：_docTitle 的逻辑父还是已丢弃的旧页签头行——不摘除就直接 Add 会抛
                    // "元素已有逻辑父级"，打开流程半途而废（用户实测：隐藏后再点显示永远不回来）。
                    // 摘除复用，插件上报的文档名不丢。
                    (_docTitle.Parent as Panel)?.Children.Remove(_docTitle);
                }
            }
            var titleEl = id == "doc"
                ? _docTitle
                : new TextBlock
                {
                    Text = title,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left,   // 左列自然宽（✕ 由右列贴边）
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 180,
                };
            var closeX = new TextBlock
            {
                Focusable = false,
                Text = "✕",
                FontSize = 10,
                Foreground = SettingsTheme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(8, 0, 0, 0)
            };
            closeX.MouseLeftButtonDown += (s, e) => e.Handled = true;   // 阻止冒泡到页签行 caption 拖动区（点击 ✕ 会拖着窗口走）
            closeX.MouseLeftButtonUp += (s, e) =>
            {   // ✕ 关页签;最后一个也关 → 右栏整体收起(2026-10-20 用户裁定,弃"空态常驻"),
                e.Handled = true;   // 重开走 ▦/Ctrl+D(回空态启动器再点入口)
                CloseSideTab(id);
                if (_sideTabs.Count == 0)
                {
                    SetDocPaneOpen(false);
                    if (_docMaximized) SetDocPaneMaximized(false);   // 最大化残留(侧栏收+会话压420)随栏还原
                }
            };
            // 标题占满左列、✕ 钉右列（2026-11-06 用户裁定「页签头的关闭按钮要靠右」）：
            // 旧实现横向 StackPanel 让 ✕ 紧跟标题，页签被 MinWidth 撑宽后右边空一大截。
            var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(titleEl, 0);
            Grid.SetColumn(closeX, 1);
            row.Children.Add(titleEl);
            row.Children.Add(closeX);
            var header = new Border
            {
                Focusable = false,
                Child = row,
                CornerRadius = new CornerRadius(7),
                // 2026-11-06 用户裁定「顶部菜单的 tab 页头宽度调大一些」：页签头给最小宽（旧实现
                // 只按内容缩到 ~60px，SQL/终端这类短名页签点击面过小），并留足左右内边距。
                MinWidth = 96,
                MaxWidth = 240,
                Padding = new Thickness(12, 5, 8, 5),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,   // 行内居中;不设显式高——行0高由主标题行决定,标题栏保持原高度
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                Tag = false   // 选中态标记（RefreshSideTabStyle 用）
            };
            header.MouseLeftButtonDown += (s, e) => e.Handled = true;   // 页签头同理：点击=激活，不拖窗
            header.MouseLeftButtonUp += (s, e) => ActivateSideTab(id);
            header.MouseEnter += (s, e) => RefreshSideTabStyle(header, (bool)header.Tag, true);
            header.MouseLeave += (s, e) => RefreshSideTabStyle(header, (bool)header.Tag, false);
            return header;
        }

        /// <summary>页签头样式刷新（Border 自绘版）：选中=AccentSoft 底，hover=浅底（选中态优先）。</summary>
        private static void RefreshSideTabStyle(Border header, bool active, bool hover = false)
        {
            header.Tag = active;
            header.Background = active ? new SolidColorBrush(SettingsTheme.AccentSoft)
                : (hover ? new SolidColorBrush(SettingsTheme.AccentSoft) { Opacity = 0.4 } : Brushes.Transparent);
        }

        private void ActivateSideTab(string id)
        {
            _activeSideTabId = id;
            SideTabEntry activeEntry = null;
            foreach (var t in _sideTabs)
            {
                var active = t.Id == id;
                t.Content.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                RefreshSideTabStyle(t.Header, active);
                if (active) activeEntry = t;
            }
            // 激活页签时自动聚焦(ChatInputPanel.FocusInput 同款模式)——多实例用页签自己的
            // 实例级回调；单实例页签的回落回调在 OpenSideTab 已从注册表取好。
            try { activeEntry?.OnActivated?.Invoke(); } catch { }
        }

        private void CloseSideTab(string id)
        {
            // 先摘除页签再跑善后（回调里重入打开/关闭也不会看到半拆状态）；多实例只销毁
            // 本页签实例，其余同插件实例不受影响。
            var entry = _sideTabs.FirstOrDefault(t => t.Id == id);
            if (entry == null) return;
            _sideTabs.Remove(entry);
            _sideTabsHost.Children.Remove(entry.Header);
            _sideContentHost.Children.Remove(entry.Content);   // 内容不 Dispose——重开复用（ZCode 保留状态精神）
            try { entry.OnClosed?.Invoke(); } catch { }
            if (_sideTabs.Count == 0)
            {
                _activeSideTabId = null;
                return;   // 右栏收起由调用方（SetDocPaneOpen 统一入口）处理
            }
            if (_activeSideTabId == id) ActivateSideTab(_sideTabs[0].Id);   // 关激活页签 → 邻页签顶上
        }

        /// <summary>关闭某注册入口的全部已开页签（2026-11-06 插件停用撤出；多实例 plugin:sql#1/#2…
        /// 逐个关，单实例至多一张）。复用 ✕ 关闭语义：最后一个页签关闭 → 右栏整体收起 +
        /// 退出最大化残留（同 BuildSideTabHeader 的 ✕ 处理器）。</summary>
        private void CloseSideTabsByEntryId(string entryId)
        {
            var ids = _sideTabs.Where(t => string.Equals(t.EntryId, entryId, StringComparison.Ordinal))
                .Select(t => t.Id).ToList();
            foreach (var id in ids) CloseSideTab(id);
            if (ids.Count > 0 && _sideTabs.Count == 0)
            {
                SetDocPaneOpen(false);
                if (_docMaximized) SetDocPaneMaximized(false);
            }
        }

        /// <summary>文档面板最大化/还原（布局四期；2026-10-29 用户裁定改版）：最大化 = 侧栏收 +
        /// 会话区整个收起 + 文档铺满全窗（用户不要左侧残留竖状空白/聊天条）；还原 = 三栏各回
        /// 常规布局（会话区重开、侧栏展开、文档回公式/用户宽）。</summary>
        private void SetDocPaneMaximized(bool max)
        {
            _docMaximized = max;
            if (max)
            {
                SetChatPaneOpen(false);   // 全屏=只见插件：会话区整个收起（旧设计压 420 留聊天条，用户裁定不要）
                SetSidebarOpen(false);
                if (!_docPaneOpen) SetDocPaneOpen(true);
                SyncDocPaneCardChrome();   // 全屏左右缘贴窗边，卡片左线去掉、右缘呼吸位一并归零（2026-11-04）
            }
            else
            {
                SetChatPaneOpen(true);   // 还原先回三栏（会话列宽度走 SetChatPaneOpen 内的 Star 恢复）
                SetSidebarOpen(true);
                _mainSplit.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);   // 会话回默认星宽
                if (_docPaneOpen) ApplyDocPaneColumns(true);   // 文档栏回公式/用户宽
                SyncDocPaneCardChrome();
            }
            UpdateSidebarEdgeSlot();   // 全屏态侧栏槽归零，还原即恢复常规
        }

        private void OpenTurnDiff(WinAgent.Core.Services.TraceStep step)
        {
            try
            {
                if (!_convId.HasValue) return;
                var userInput = step.FullText ?? step.Text ?? "";
                var manifest = CheckpointStore.FindTurn(_convId.Value, step.TurnIndex, userInput);
                if (manifest == null || manifest.Files.Count == 0)
                {
                    _host.AddMessage(new MessageItem
                    {
                        Role = MessageRole.System,
                        RawMarkdown = "本轮没有文件快照：该轮没有 fs_* 写操作，或快照已超出保留限额被清理。\r\n（run_command 与外部进程的修改不在快照覆盖内）",
                        Timestamp = DateTime.Now,
                    });
                    return;
                }
                // 右侧栏面板打开（ZCode 对齐）；防御回落浮窗
                var opened = DiffPane.TryShowManifest(manifest, (convId, turnSeq, results) =>
                {
                    var ok = results.Count(r => r.Restored);
                    var skipped = results.Count(r => !r.Restored);
                    UiMarshal(() =>
                    {
                        _host.AddMessage(new MessageItem
                        {
                            Role = MessageRole.System,
                            RawMarkdown = "已回滚第 " + turnSeq + " 轮改动：" + ok + " 个文件恢复" +
                                          (skipped > 0 ? "，" + skipped + " 个跳过（见回滚窗口）" : "") +
                                          "。注意：run_command 与外部进程的后续修改不在快照覆盖内。",
                            Timestamp = DateTime.Now,
                        });
                    });
                    try
                    {
                        ConversationStore.AppendTrajectoryEvent(convId, "rollback", "回滚第 " + turnSeq + " 轮改动",
                            "restored=" + ok + " skipped=" + skipped,
                            string.Join("\n", results.Select(r => r.Path + " => " + (r.Restored ? "restored" : ("skipped: " + (r.Error ?? "dirty"))))),
                            "{\"turn\":" + turnSeq + ",\"restored\":" + ok + ",\"skipped\":" + skipped + "}");
                    }
                    catch (Exception ex) { AppLogger.Warn($"[Checkpoint] 回滚轨迹落库失败: {ex.Message}"); }
                });
                if (opened)
                {
                    // 从轨迹页打开：切回会话页展示（面板是会话页详情栏，轨迹页不显示——五轮口径）
                    if (!_onChatTab) SwitchTab(true);
                    SetDiffPaneOpen(true);
                }
                else
                {
                    var win = new DiffWindow(manifest, rollbackMode: true);
                    win.Owner = this;
                    win.Show();
                    win.Activate();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[MainWindow] OpenTurnDiff: {ex}");
                _host.AddMessage(new MessageItem { Role = MessageRole.System, RawMarkdown = "打开改动视图失败：" + ex.Message, Timestamp = DateTime.Now });
            }
        }

        private void StartTurn(string input, IReadOnlyList<ComposerAttachment> attachments = null)
        {
            // 发送即回底并收起「回到底部」浮钮（2026-11-09 用户需求）：放在一切分支之前——
            // 成功轮、斜杠命令、被拒提示都算用户这次发送的可见结果；上滚读历史后发送
            // 不应停在半截等下一次滚动事件。
            _host.EnsureFollowTail();
            // 发送门槛按会话判（多会话并发 B 阶段）：当前显示会话还有轮在跑则拒绝；
            // 其他会话在跑不影响这里——它们的轮在后台照常流式/落库。
            if (TurnFor(_convId) != null)
            {
                _host.AddMessage(new MessageItem
                {
                    Role = MessageRole.System,
                    RawMarkdown = "当前会话还有一轮在跑——等它完成，或用停止按钮中断后再发。",
                    Timestamp = DateTime.Now
                });
                return;
            }
            if (_model == null || string.IsNullOrEmpty(_model.ApiKey))
            {
                _host.AddMessage(new MessageItem { Role = MessageRole.System, RawMarkdown = "未配置可用的模型。点击输入栏的模型胶囊确认条目，或到 ⚙ 设置 → 模型 里配置 BaseUrl/ApiKey。", Timestamp = DateTime.Now });
                return;
            }

            // ── 斜杠命令（2026-10-05 技能功能接线：MessagePreprocessor 首次接入 GUI）──
            // includeBareSkill=false：裸技能名不做隐式注入（误触发面大），技能只经 / 前缀或芯片附着。
            var pre = MessagePreprocessor.Process(input, _activeProject, _model, includeBareSkill: false);
            if (pre.Handled)
            {
                _host.AddMessage(new MessageItem { Role = MessageRole.User, RawMarkdown = input, Timestamp = DateTime.Now });
                if (pre.ClearConversation)
                {
                    if (_convId.HasValue)
                        ConversationStore.AppendMessage(_convId.Value, new ChatMessage { Role = "user", Content = input });
                    NewChat();   // 原会话保留在侧栏；草稿视图承载后续输入
                    _host.AddMessage(new MessageItem
                    {
                        Role = MessageRole.System,
                        RawMarkdown = "/clear — 已开启新会话（原会话保留在左侧列表）。",
                        Timestamp = DateTime.Now
                    });
                }
                else
                {
                    _host.AddMessage(new MessageItem { Role = MessageRole.System, RawMarkdown = pre.DisplayText, Timestamp = DateTime.Now });
                    if (_convId.HasValue)
                    {
                        // 落库走 assistant 文本消息：回放按正常 AI 气泡渲染（系统角色的历史映射未定义）。
                        ConversationStore.AppendMessage(_convId.Value, new ChatMessage { Role = "user", Content = input });
                        ConversationStore.AppendMessage(_convId.Value, new ChatMessage { Role = "assistant", Content = pre.DisplayText });
                    }
                }
                return;
            }

            // ── 附件合成（2026-10-05 ZCode 式 composer）──
            // 显示/回放列 = 紧凑形态（原文 + 📎/⚡ 摘要行）；LLM 输入 = 紧凑形态 + 引用内容块
            // （芯片文件 + @ 内联引用解析 + 技能正文 + /技能名 命令注入）。llm_content 列存完整
            // 输入——后续轮次历史带正文（引用跨轮保留，ZCode 口径，2026-10-05 用户定稿）。
            string displayContent = ComposeDisplayText(input, attachments);
            string injectSummary;
            List<ImagePart> turnImages;
            string llmInput = ComposeLlmInput(displayContent, input, attachments, pre, _activeProject, out injectSummary, out turnImages);

            if (!_convId.HasValue)
            {
                try
                {
                    _convId = ConversationStore.CreateConversation(_model.ModelId, _activeProject);
                }
                catch (Exception ex)
                {
                    // 数据库不可写（典型：exe 带 Low 完整性标签 → 进程写不了 %AppData%）时给出人话提示，
                    // 而不是让异常冒到顶层弹 JIT 调试对话框（2026-09-30 事故）。
                    AppLogger.Error($"[MainWindow] 创建会话失败: {ex.GetType().Name}: {ex.Message}");
                    _host.AddMessage(new MessageItem
                    {
                        Role = MessageRole.System,
                        RawMarkdown = "无法创建会话（数据库不可写）：" + ex.Message +
                                      "\r\n请检查 %AppData%\\WinAgent 是否可写；若本程序是在沙箱（DSH / Codex 等）" +
                                      "标记过的目录里编译出来的，对 exe 执行一次 " +
                                      "icacls \"<exe 完整路径>\" /setintegritylevel Medium 再重启。",
                        Timestamp = DateTime.Now
                    });
                    return;
                }
                AppLogger.Info($"[MainWindow] new conversation {_convId} (project={_activeProject})");
            }

            // 双持久化：content 列（UI/回放）= 紧凑形态；llm_content 列（LLM resume）= 完整输入。
            // 无附件轮两者相同（llm_content 与 content 等值，行为与旧版一致）。
            // 附件展示元数据（折叠展开标准机制 2026-11-04）：随消息落库，气泡附件行/回放预览用；
            // Redact 在 AppendMessage 内完成。@ 内联引用非芯片附件，不进此列表（方案裁定 0.9）。
            var turnAttachments = attachments != null && attachments.Count > 0
                ? attachments.Select(a => new MessageAttachment
                {
                    Title = a.Display ?? "",
                    FilePath = a.FullPath ?? "",
                    Kind = a.Kind.ToString().ToLowerInvariant(),
                }).ToList()
                : null;
            string attachmentsJson = turnAttachments != null
                ? System.Text.Json.JsonSerializer.Serialize(turnAttachments) : null;
            ConversationStore.AppendMessage(_convId.Value, new ChatMessage { Role = "user", Content = llmInput },
                contentForUi: displayContent, attachmentsJson: attachmentsJson);
            // 标题取用户原文（附件摘要行是噪声）；纯附件轮退回紧凑形态。
            var titleSrc = !string.IsNullOrEmpty(input) ? input : displayContent;
            ConversationStore.AutoTitle(_convId.Value, titleSrc.Length > 60 ? titleSrc.Substring(0, 60) : titleSrc);   // 预截断：不带出尾部"..."

            // 轨迹：引用注入事件（kind=context，回放映射与实时 Note 同款）——中栏摘要、右栏
            // 全量文档 = 实际发给 LLM 的完整输入，透明可见"那轮模型到底读到了什么"。
            if (injectSummary != null)
            {
                try { ConversationStore.AppendTrajectoryEvent(_convId.Value, "context", "引用注入", injectSummary, llmInput, null); }
                catch (Exception ex) { AppLogger.Warn($"[Trace] 引用注入事件落库失败: {ex.Message}"); }
            }

            _host.AddMessage(new MessageItem { Role = MessageRole.User, RawMarkdown = displayContent, Timestamp = DateTime.Now, Attachments = turnAttachments });
            _host.AddMessage(new MessageItem { Role = MessageRole.Assistant, RawMarkdown = "", ModelName = _model.ModelId, Timestamp = DateTime.Now });
            _host.SetLastStreaming(true);

            var model = _model;
            var convId = _convId.Value;
            var privacy = _privacy ?? new PrivacyPipeline(_cfg.Agent);
            var project = _activeProject;
            var systemPrompt = CodingSystemPrompt.Build(project, model, _cfg.Agent);
            // 轮次目标钉死（多会话并发 B 阶段）：cts/metrics/thinkingBuf/toolStartTimes/turnOk 全入
            // TurnRun，回调只认自己的 turn。ThinkingBuf/LastThinkUi 仅在 UI 线程（UiMarshal 内）
            // 读写，与原局部变量同款线程纪律。
            var turn = new TurnRun
            {
                ConvId = convId,
                Project = project,
                Cts = new CancellationTokenSource(),
                Metrics = new RunMetrics(),
                Host = _host,   // 发送总发生在显示会话上；新会话场景在下方把草稿宿主转正
                Trace = _traceView,   // 与宿主配对的轨迹面板（新会话场景同样在下方归属化）
            };
            // 宿主/轨迹归属化（C 阶段 + 轨迹保活）：新会话首轮把当前草稿视图登记到该会话
            if (_hostConvId != convId)
            {
                _hostByConv[convId] = _host;
                _traceByConv[convId] = _traceView;
                _hostLru.RemoveAll(x => x == convId);
                _hostLru.Add(convId);
                _hostConvId = convId;
                if (_draftHost == _host) _draftHost = null;   // 草稿宿主已归属化，NewChat 会另建
                if (_draftTrace == _traceView) _draftTrace = null;
            }

            // 轨迹事件：系统提示词。AgentLoop 在 systemPromptOverride 模式下不记录该事件
            // （原逻辑与 SystemPromptBuilder 的 COM 重建绑定）——此处按其同款格式补记，
            // 轨迹视图才能与 WinAgent 一致地呈现每轮核心注入面（存储侧按 hash 去重）。
            string systemPreview = null;
            try
            {
                systemPreview = systemPrompt.Replace("\r", "").Replace("\n", " ");
                if (systemPreview.Length > 160) systemPreview = systemPreview.Substring(0, 160);
                string hash;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(systemPrompt)))
                        .Replace("-", "").ToLowerInvariant();
                ConversationStore.AppendTrajectoryEvent(convId, "system", "系统提示词",
                    systemPreview, systemPrompt, "{\"hash\":\"" + hash + "\"}");
            }
            catch (Exception ex) { AppLogger.Warn($"[Trace] 系统提示词事件落库失败: {ex.Message}"); }

            // 实时轨迹：本轮起航（新会话首轮带系统提示词行，与落库事件对应；
            // 预览进中栏摘要，完整提示词进右栏全量文档）
            // checkpoint 轮快照起航（P0）：convId 已定、worker 未启动——之后 CodeTools 写工具
            // 把轮前字节拍进来，轮末 finally 的 EndTurn 固化 manifest（含 endSha1 脏检查基准）。
            CheckpointStore.BeginTurn(convId, displayContent);
            TodoTools.BeginTurn(convId);   // 清 dirty（清单本身跨轮保留）
            turn.Trace.BeginTurn(displayContent, systemPreview, systemPrompt);
            if (injectSummary != null)
                turn.Trace.Note("引用注入 · " + injectSummary, llmInput, false);   // 右栏全量 = 实际发给 LLM 的输入
            _inputPanel.SetRunning(true);   // 发送总发生在当前显示的会话（输入栏属于显示会话）
            RegisterTurn(turn);
            // 跨面板"运行中"登记：侧栏状态环（切走会话后仍亮）与删除守卫都按此判定
            ActiveRunRegistry.Register(convId);
            // 轮起航即重建侧栏：状态环立即出现；新会话也随 AutoTitle 落库由空白行换成正式行
            RefreshProjects();

            // 会话统计：状态行轮询（任一轮活跃即走表；RunMetrics 内部加锁，worker 单写/UI 读安全）
            StartStatsTimer();

            Task.Run(() =>
            {
                try
                {
                    List<ChatMessage> preloaded = null;
                    try
                    {
                        var stored = ConversationStore.LoadMessages(convId);
                        preloaded = stored.Select(m => m.ToChatMessageForLlm()).ToList();
                        // 尾条去重：本轮刚落库的 user 消息（ToChatMessageForLlm 优先取 llm_content
                        // = llmInput；旧数据/无引用轮回退 displayContent，两种都比对）。
                        if (preloaded.Count > 0
                            && preloaded[preloaded.Count - 1].Role == "user"
                            && (string.Equals(preloaded[preloaded.Count - 1].Content, llmInput, StringComparison.Ordinal)
                                || string.Equals(preloaded[preloaded.Count - 1].Content, displayContent, StringComparison.Ordinal)))
                            preloaded.RemoveAt(preloaded.Count - 1);
                    }
                    catch (Exception ex) { AppLogger.Warn($"preload failed: {ex.Message}"); }

                    // ghost 工具名（2026-11-06 系统维护插件化）：会话历史引用过的工具即便所属内置组
                    // 已停用也保留在 tools 清单——Anthropic 校验 assistant 历史 tool_use 名必须在
                    // tools 内，撤走即 400；执行侧仍被 AgentLoop 停用门拦下并引导（不出工具面的数据）。
                    ISet<string> keepToolNames = null;
                    try
                    {
                        if (preloaded != null)
                            foreach (var m in preloaded)
                            {
                                if (m?.ToolCalls == null || m.ToolCalls.Count == 0) continue;
                                foreach (var c in m.ToolCalls)
                                {
                                    var tn = c?.Function?.Name;
                                    if (string.IsNullOrEmpty(tn)) continue;
                                    if (keepToolNames == null) keepToolNames = new HashSet<string>(StringComparer.Ordinal);
                                    keepToolNames.Add(tn);
                                }
                            }
                    }
                    catch { /* ghost 收集失败不阻塞——退化为不带保留集（停用即全撤） */ }

                    var loop = new AgentLoop(
                        model, _cfg.Agent,
                        uiMarshal: UiMarshal,
                        metrics: turn.Metrics,
                        onText: t => UiMarshal(() => turn.Host.AppendStreamingChar(t)),
                        sessionScopeKey: project,
                        sessionWorkDir: project,
                        sessionConversationId: convId,
                        onReasoning: r => UiMarshal(() =>
                        {
                            turn.ThinkingBuf.Append(r);
                            turn.Host.AppendThinking(r);
                            var now = DateTime.Now;
                            if ((now - turn.LastThinkUi).TotalMilliseconds >= 400)
                            {
                                turn.LastThinkUi = now;
                                turn.Trace.Thinking(turn.ThinkingBuf.ToString());
                            }
                        }),
                        onToolStart: (callId, n, args) => UiMarshal(() =>
                        {
                            turn.ToolStartTimes[callId ?? ""] = DateTime.Now;
                            turn.ThinkingBuf.Clear();
                            turn.Host.AppendTimelineTool(callId, n, HistoryMessageBuilder.UnescapeToolArgsForDisplay(args));
                            turn.Trace.ToolStart(n, args);
                        }),
                        onToolResult: (callId, r, err) => UiMarshal(() =>
                        {
                            // 并行工具调用乱序完成：耗时按 callId 各自计时；卡路由按 id 定位（C4）。
                            long ms = 0;
                            if (callId != null && turn.ToolStartTimes.TryRemove(callId, out var st0)) ms = (long)(DateTime.Now - st0).TotalMilliseconds;
                            turn.Host.UpdateTimelineTool(callId, r, err);
                            turn.Trace.ToolDone(r, err, ms);
                        }),
                        onToolProgress: p => UiMarshal(() => turn.Host.UpdateLastTimelineToolProgress(p)),
                        onError: e =>
                        {
                            // 会话统计守卫（审核修10）：onError 不抛异常、Run 仍正常返回，
                            // "完整轮"判定必须 worker 侧立即可见——写在此处（与 loop.Run 同线程，
                            // happens-before 天然成立），不能等 UiMarshal 异步落值。
                            turn.TurnOk = false;
                            UiMarshal(() =>
                            {
                                turn.Host.AddMessage(new MessageItem
                                {
                                    Role = MessageRole.System,
                                    RawMarkdown = "出错了：" + e + "\n\n（上方 AI 回复可能不完整，可重新发送继续）",
                                    Timestamp = DateTime.Now
                                });
                                turn.Trace.Note("运行错误", e, isError: true);
                            });
                        },
                        onComplete: () => UiMarshal(() => { }),
                        preloadMessages: preloaded,
                        // 消息持久化（blocks 口径与 ChatPane 同款）：assistant 走 AppendAssistant(blocks)，
                        // 其余走 AppendMessage——缺了它回放/轨迹都会缺内容
                        onMessage: msg =>
                        {
                            try { PersistMessage(convId, msg); }
                            catch (Exception ex) { AppLogger.Error($"[MainWindow] onMessage persist: {ex.Message}"); }
                        },
                        onRetry: () => UiMarshal(() =>
                        {
                            turn.Host.ResetLastStreamingContent();
                            turn.Trace.Note("流中断，重试…", null, false);
                        }),
                        onFinalContent: content => UiMarshal(() =>
                        {
                            if (turn.ThinkingBuf.Length > 0) turn.Trace.Thinking(turn.ThinkingBuf.ToString());   // 补齐节流漏掉的尾段
                            turn.Trace.AssistantMessage(content);
                            turn.Host.SetLastTextContent(content);
                        }),
                        onResponseStart: () => UiMarshal(() =>
                        {
                            turn.ThinkingBuf.Clear();
                            turn.Host.BeginStreamingResponseRound();
                        }),
                        privacy: privacy,
                        onRequestPermission: (toolCallId, name, args, reason, actionLabel) => AskPermission(name, args, reason, actionLabel, project),
                        systemPromptOverride: systemPrompt,
                        toolSetOverride: HarnessToolSet.Build(keepToolNames),
                        onSubAgentEvent: subEvt => UiMarshal(() =>
                        {
                            RecordSubAgentTrajectory(subEvt, convId);
                            turn.Host.UpdateSubAgentTimeline(subEvt);
                            FeedSubAgentTrace(turn.Trace, subEvt);
                        }),
                        // 会话轨迹录制（与 ChatPane 同款）：system/context/compacted 生命周期 + 子工具事件落库
                        onTrajectoryEvent: ev => UiMarshal(() =>
                        {
                            try { ConversationStore.AppendTrajectoryEvent(convId, ev.Kind, ev.Title, ev.Preview, ev.Payload, ev.Meta); }
                            catch (Exception ex) { AppLogger.Warn($"[Trace] 轨迹事件落库失败: {ex.Message}"); }
                        }));

                    loop.Run(llmInput, turn.Cts.Token, null, turnImages);   // LLM 输入含附件内容块（显示/落库为紧凑形态）；图片随消息多发
                    // 会话统计定稿（worker 线程）：此刻 metrics 全部收口；turnOk=onError/取消轮
                    // 不落库不入账（仅完整轮口径）。异常路径（catch）不会执行到这里。
                    FinalizeTurnStats(turn, model.ModelId);
                }
                catch (OperationCanceledException) { turn.TurnOk = false; }
                catch (Exception ex)
                {
                    AppLogger.Error($"[MainWindow] turn crashed: {ex}");
                    UiMarshal(() =>
                    {
                        turn.Host.AddMessage(new MessageItem { Role = MessageRole.System, RawMarkdown = "本轮异常终止：" + ex.Message, Timestamp = DateTime.Now });
                        turn.Trace.Note("本轮异常终止", ex.Message, isError: true);
                    });
                }
                finally
                {
                    CheckpointStore.EndTurn(convId);   // 轮快照收口（取消/异常路径也固化 endSha1）
                    ActiveRunRegistry.Unregister(convId);   // 先于下方侧栏重建注销：收尾后状态环即灭
                    UnregisterTurn(convId);
                    GuiTestTurnDone = true;   // --guitest 自检信号（正常路径无害）
                    UiMarshal(() =>
                    {
                        // 定稿入自己的宿主（后台轮也照常收口，切回即见）；共享 UI（输入栏/统计）按显示态派生
                        turn.Host.FinalizeLastMessage();
                        _inputPanel.SetRunning(TurnFor(_convId) != null);
                        if (!AnyTurnActive()) _statsTimer?.Stop();   // 异常/取消路径兜底停表（正常路径 FinalizeTurnStats 已停）
                        if (_convId == convId) UpdateStatsRow();

                        RefreshProjects();
                        if (_convId == convId && !_isClosed) _inputPanel.FocusInput();
                    });
                }
            });
        }

        // ── 附件合成（2026-10-05 ZCode 式 composer：+ 引用 / @ 补全 / 技能芯片共用）──
        // 注意：本文件 Path 是 WPF Shapes 别名，IO 路径一律 System.IO.Path 全限定。

        /// <summary>用户消息的显示/落库形态：原文 + 附件摘要行（@ 内联引用已在原文里，不重复列）。</summary>
        private static string ComposeDisplayText(string input, IReadOnlyList<ComposerAttachment> attachments)
        {
            if (attachments == null || attachments.Count == 0) return input ?? "";
            var sb = new System.Text.StringBuilder(input ?? "");
            var files = attachments.Where(a => a.Kind == ComposerAttachmentKind.File).Select(a => a.Display).Distinct().ToList();
            var skills = attachments.Where(a => a.Kind == ComposerAttachmentKind.Skill).Select(a => a.Display).Distinct().ToList();
            var images = attachments.Where(a => a.Kind == ComposerAttachmentKind.Image).Select(a => a.Display).Distinct().ToList();
            if (files.Count > 0) { if (sb.Length > 0) sb.Append("\n\n"); sb.Append("📎 ").Append(string.Join(" · ", files)); }
            if (images.Count > 0) { if (sb.Length > 0) sb.Append("\n\n"); sb.Append("🖼 ").Append(string.Join(" · ", images)); }
            if (skills.Count > 0) { if (sb.Length > 0) sb.Append("\n\n"); sb.Append("⚡ ").Append(string.Join(" · ", skills)); }
            return sb.ToString();
        }

        /// <summary>LLM 输入：紧凑形态 + 引用内容块。来源 = 芯片文件 + @ 内联引用（正则解析，
        /// 相对项目根或绝对路径）+ 技能芯片（SkillResolver 现查正文，发送前编辑过也拿最新）+
        /// /技能名 命令注入。文件读取失败/二进制/超限都以行内标注如实呈现，不静默吞。
        /// 图片附件（2026-10-05 多模态）走独立通道：文本里只留 "[attached image: 路径]" 标记行，
        /// 字节经 images 出参随消息发出（OpenAI image_url 数组 / Anthropic image 块）。
        /// injectSummary：注入发生时的人类可读摘要（「文件 N（…）· 技能 N（…）· 注入 N 字符」，
        /// 轨迹事件标题/预览用）；未注入为 null。</summary>
        private static string ComposeLlmInput(string displayContent, string input, IReadOnlyList<ComposerAttachment> attachments, PreprocessResult pre, string project, out string injectSummary, out List<ImagePart> images)
        {
            injectSummary = null;
            images = new List<ImagePart>();
            var files = new List<string>();                        // 绝对路径（忽略大小写去重）
            var skills = new List<KeyValuePair<string, string>>(); // name → body（body 可 null=已不存在）
            var imagePaths = new List<string>();                   // 图片绝对路径（去重后加载）

            if (attachments != null)
            {
                foreach (var a in attachments)
                {
                    if ((a.Kind == ComposerAttachmentKind.File || a.Kind == ComposerAttachmentKind.Image)
                        && !string.IsNullOrEmpty(a.FullPath))
                    {
                        if (a.Kind == ComposerAttachmentKind.Image) AddRefFile(imagePaths, a.FullPath);
                        else AddRefFile(files, a.FullPath);
                    }
                    else if (a.Kind == ComposerAttachmentKind.Skill && !string.IsNullOrEmpty(a.SkillName))
                        AddRefSkill(skills, a.SkillName, ResolveSkillBody(project, a.SkillName));
                }
            }

            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(input ?? "", @"@([A-Za-z0-9_.\-\\/]+)"))
            {
                var token = m.Groups[1].Value;
                string full = null;
                try
                {
                    if (File.Exists(token)) full = System.IO.Path.GetFullPath(token);
                    else if (!string.IsNullOrEmpty(project))
                    {
                        var cand = System.IO.Path.Combine(project, token);
                        if (File.Exists(cand)) full = System.IO.Path.GetFullPath(cand);
                    }
                }
                catch { /* 非法路径：忽略该 token */ }
                if (full != null) AddRefFile(files, full);
            }

            if (pre?.SkillContext != null)
                AddRefSkill(skills, pre.SkillName ?? "skill", pre.SkillContext);

            if (files.Count == 0 && skills.Count == 0 && imagePaths.Count == 0) return displayContent;

            string BuildSummary()
            {
                var parts = new List<string>();
                if (files.Count > 0)
                {
                    var names = string.Join("、", files.Select(f => System.IO.Path.GetFileName(RelOrFull(project, f))));
                    if (names.Length > 60) names = names.Substring(0, 60) + "…";
                    parts.Add($"文件 {files.Count}（{names}）");
                }
                if (imagePaths.Count > 0)
                    parts.Add($"图片 {imagePaths.Count}");
                if (skills.Count > 0)
                    parts.Add($"技能 {skills.Count}（{string.Join("、", skills.Select(kv => kv.Key))}）");
                return string.Join(" · ", parts);
            }
            string summaryBase = BuildSummary();

            var sb = new System.Text.StringBuilder(displayContent);
            sb.Append("\n\n").AppendLine("以下为用户在本条消息附带的引用（文件内容 / 技能指令），按需使用：");
            if (files.Count > 0)
            {
                const int MaxPerFileChars = 48_000;
                const int MaxTotalChars = 200_000;
                sb.AppendLine("<attached_files>");
                int used = 0;
                foreach (var f in files)
                {
                    string rel = RelOrFull(project, f);
                    if (used >= MaxTotalChars)
                    {
                        sb.AppendLine($"<file path=\"{rel}\" note=\"引用总量已达上限，此文件未注入\"/>");
                        continue;
                    }
                    int budget = Math.Min(MaxPerFileChars, MaxTotalChars - used);
                    string body = ReadFileForAttachment(f, budget, out int consumed);
                    sb.Append("<file path=\"").Append(rel).AppendLine("\">");
                    sb.AppendLine(body);
                    sb.AppendLine("</file>");
                    used += consumed;
                }
                sb.AppendLine("</attached_files>");
            }
            if (skills.Count > 0)
            {
                sb.AppendLine("<attached_skills>");
                foreach (var kv in skills)
                {
                    sb.Append("<skill name=\"").Append(kv.Key).AppendLine("\">");
                    sb.AppendLine(kv.Value ?? "[技能不存在或已被移除]");
                    sb.AppendLine("</skill>");
                }
                sb.AppendLine("</attached_skills>");
            }
            // 图片：标记行留在文本里（ToChatMessageForLlm 跨轮按标记从磁盘还原重发），
            // 字节经 images 出参随本轮消息发出；加载失败（文件删了/超 10MB）如实标注。
            foreach (var p in imagePaths)
            {
                var part = ImagePart.FromFile(p);
                if (part != null)
                {
                    images.Add(part);
                    sb.AppendLine(ImageAttachmentMarker.Line(p));
                }
                else
                    sb.AppendLine("[image 未能加载: " + p + "]");
            }
            injectSummary = summaryBase + $" · 注入 {sb.Length - displayContent.Length:N0} 字符";
            return sb.ToString();
        }

        /// <summary>读取附件文件文本（UTF-8 严格解码失败退 GBK；二进制/读取失败/截断以标注文字呈现）。</summary>
        private static string ReadFileForAttachment(string path, int maxChars, out int consumedChars)
        {
            consumedChars = 0;
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0) return "[空文件]";
                if (Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, 4096)) >= 0)
                    return "[二进制文件——内容未注入]";
                string text;
                try { text = new System.Text.UTF8Encoding(false, true).GetString(bytes); }
                catch (System.Text.DecoderFallbackException)
                {
                    // 非 UTF-8：中文 Windows 源文件大概率 GBK（码页 936；net472 桌面自带）。
                    text = System.Text.Encoding.GetEncoding(936).GetString(bytes);
                }
                if (text.Length > maxChars)
                {
                    consumedChars = maxChars;
                    return text.Substring(0, maxChars) + "\n[文件过长，已截断]";
                }
                consumedChars = text.Length;
                return text;
            }
            catch (Exception ex) { return "[读取失败：" + ex.Message + "]"; }
        }

        private static void AddRefFile(List<string> files, string fullPath)
        {
            var norm = fullPath.TrimEnd('\\', '/');
            if (!files.Any(f => string.Equals(f.TrimEnd('\\', '/'), norm, StringComparison.OrdinalIgnoreCase)))
                files.Add(fullPath);
        }

        private static void AddRefSkill(List<KeyValuePair<string, string>> skills, string name, string body)
        {
            if (skills.Any(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))) return;
            skills.Add(new KeyValuePair<string, string>(name, body));
        }

        private static string ResolveSkillBody(string project, string skillName)
        {
            // 全量解析（2026-10-06 ZCode 多源口径）：项目 + 全局 + 安装 + 内嵌，同名按 Distance
            // 遮蔽——与候选来源同集，否则全局技能芯片发出去解析成"不存在"。
            try
            {
                var map = SkillResolver.BuildNameMap(project);
                return map != null && map.TryGetValue((skillName ?? "").ToLowerInvariant(), out var s)
                    ? s.Body
                    : null;
            }
            catch { return null; }
        }

        /// <summary>注入块里的文件路径：项目内显示相对路径（省 token），项目外原样。</summary>
        private static string RelOrFull(string project, string fullPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(project))
                {
                    var root = System.IO.Path.GetFullPath(project).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
                    var full = System.IO.Path.GetFullPath(fullPath);
                    if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        return full.Substring(root.Length).Replace('\\', '/');
                }
            }
            catch { /* 取相对失败原样返回 */ }
            return fullPath;
        }

        private void UiMarshal(Action a)
        {
            try
            {
                if (Dispatcher.CheckAccess()) a();
                else Dispatcher.BeginInvoke(a);
            }
            catch (Exception) { /* 窗口已关：无处渲染，丢弃 */ }
        }

        // ── 权限确认覆盖层 ─────────────────────────────────────────────

        // 权限卡串行门（方案 C3）：并行子 run 同时触发 Ask 时排队——一次只显示一张卡，
        // 后到的等前一张出结果再弹，避免多卡叠置误点。
        private readonly SemaphoreSlim _permGate = new SemaphoreSlim(1, 1);

        // permtest 门禁钩子（--permtest）：当前权限卡的选项表与驱动入口（选中/确认）。
        // 弹窗每次构造时赋值、收场（Finish/异常兜底）时置 null——permtest 用来断言选项
        // 可见性与程序化点「拒绝」收场，替代旧版按按钮文案找控件的口径。
        // _permPopupCard=内容卡本体（阴影是独立兄弟层，测量必须量内容卡）。
        private Border _permPopupCard;
        private List<PermOption> _permPopupOptions;
        private Action<int> _permPopupSelect;
        private Action _permPopupConfirm;

        /// <summary>权限弹窗单个选项（ZCode 式编号列表，2026-10-12）：选项模型 + 行控件引用
        /// （选中态刷新与 permtest 断言都要摸到行本体）。</summary>
        private sealed class PermOption
        {
            public string Title;
            public PermissionPromptResult Result;
            /// <summary>确认时切权限模式 auto（完全访问，与药丸菜单同款语义）。</summary>
            public bool FullAccess;
            /// <summary>AllowAndRemember：确认时走记忆沉淀（会话放行 + RememberPatterns 持久化）。</summary>
            public bool Remember;
            /// <summary>选中时展开留言输入框，确认返回 DenyWithFeedback。</summary>
            public bool Feedback;
            public Border Row;
            public TextBlock TitleText;
            public TextBlock NumberText;
        }

        /// <summary>scopeProject = 请求方轮次的项目目录（"记住允许"的会话级权限写回此 scope，
        /// 不随 _activeProject 漂移——切会话/切项目后点的卡不再写错桶，2026-10-05 A5）；null=旧调用兼容，取当前激活项目。</summary>
        private async Task<PermissionPromptVerdict> AskPermission(string toolName, string argsJson, string reason, string actionLabel, string scopeProject = null)
        {
            await _permGate.WaitAsync();
            try
            {
            var tcs = new TaskCompletionSource<PermissionPromptVerdict>();
            UiMarshal(() =>
            {
                try
                {
                    string argsPreview;
                    // UnsafeRelaxedJsonEscaping：引号/中文按原文输出——默认编码器会把 " ' 转义成
                    // \u0022 \u0027，用户要批准的命令被转义符切碎不可读（2026-10-04 用户反馈）。
                    try
                    {
                        argsPreview = JsonSerializer.Serialize(JsonDocument.Parse(argsJson ?? "{}").RootElement,
                            new JsonSerializerOptions
                            {
                                WriteIndented = true,
                                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                            });
                    }
                    catch { argsPreview = argsJson ?? ""; }
                    if (argsPreview.Length > 4000)
                        argsPreview = argsPreview.Substring(0, 2000) + "\n…[truncated " + (argsPreview.Length - 4000) + " chars]…\n" + argsPreview.Substring(argsPreview.Length - 2000);

                    var toolAttr = WinAgent.Core.Tools.ToolDispatcher.GetAttribute(toolName);
                    bool isSystemDomain = toolAttr?.SystemDomain == true;
                    bool isAlwaysAsk = toolAttr?.AlwaysAsk == true;
                    bool isStrongAsk = toolAttr?.StrongAsk == true;
                    bool isCmdTool = WinAgent.Core.Tools.Permissions.RulePolicy.IsCommandTool(toolName);

                    // 权限卡自定义（v1.3 容器化泛化）：插件描述符委托优先（标签增强+预览），
                    // 双栏防线——自定义预览下方恒渲染宿主序列化的原始 args（防插件预览欺骗）；
                    // 宿主原生 sql（未迁出前的兜底硬编码）不重复双栏（其预览即 args 全文）。
                    if (WinAgent.Core.Plugins.DocumentPluginBridge.TryGetPermissionCustomization(toolName, argsJson, out var custPreview, out var custLabel))
                    {
                        if (!string.IsNullOrEmpty(custLabel)) actionLabel = actionLabel + " · " + custLabel;
                        if (!string.IsNullOrEmpty(custPreview))
                            argsPreview = custPreview + "\n\n── 原始参数（宿主渲染）──\n" + argsPreview;
                    }

                    // ZCode 式权限卡（2026-10-12 用户定稿：照抄 ZCode 权限弹窗布局）——
                    // 「需要权限」标题+等待确认状态、动作副标题、风险理由、参数预览卡、
                    // 编号选项列表（允许/始终允许/完全访问/拒绝/告诉模型怎么做）、
                    // 底部键盘提示+确认钮。选项语义全部沿用既有决策链，不新增放行通道。
                    // 阴影与文字分离（2026-10-12 用户反馈"字体发虚"）：WPF 的 Effect 会把
                    // 整棵子树先栅格化成位图再套特效，卡内文字跟着糊——阴影挂到独立的兄弟
                    // Border（内无任何文字，栅格化零损失），承载内容的 card 不带 Effect。
                    var cardShadow = new Border
                    {
                        CornerRadius = new CornerRadius(12),
                        Background = SettingsTheme.CardBg,
                        IsHitTestVisible = false,
                        Effect = new System.Windows.Media.Effects.DropShadowEffect
                        {
                            BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = 0.18, Color = Colors.Black
                        }
                    };
                    var card = new Border
                    {
                        Background = SettingsTheme.CardBg,
                        BorderBrush = SettingsTheme.CardBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(12),
                        Padding = new Thickness(18, 14, 18, 14),
                        Focusable = true,
                        UseLayoutRounding = true,
                        SnapsToDevicePixels = true
                    };
                    // 小字号（11~12.5px）文本用 Display 格式化模式（GDI 同款字形提示，无
                    // 亚像素定位）+ 布局取整：默认 Ideal 模式小字发虚——ChatInputBar 输入框
                    // 同款对策（TextFormattingMode.Display / UseLayoutRounding）。
                    TextOptions.SetTextFormattingMode(card, TextFormattingMode.Display);
                    var cardWrap = new Grid
                    {
                        VerticalAlignment = VerticalAlignment.Bottom,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        UseLayoutRounding = true
                    };
                    // 宽度与输入框同宽同源：同一 _rightDock 实际宽 + 同一 ZCodeColumnWidthConverter
                    // （_inputHost 的 Width 即由此而来），弹窗与输入卡逐像素等宽并随窗口缩放联动。
                    cardWrap.SetBinding(System.Windows.FrameworkElement.WidthProperty,
                        new System.Windows.Data.Binding("ActualWidth")
                        {
                            Source = _rightDock,
                            Converter = new ZCodeColumnWidthConverter()
                        });
                    // 底边与输入卡底边对齐（2026-10-04 用户定稿：弹窗占输入框位置、向上展开）。
                    // 按输入卡实时屏幕位置反推卡片在 _root 里的底边距——自校准，不依赖手算常数
                    // （statsRow 20+底距 6+inputWrap 底距 4=30）；变换未就绪时退回 30。
                    double cardBottomMargin = 30;
                    try
                    {
                        var inputRect = _inputPanel.GetInputCardScreenBounds();
                        double yDip = _root.PointFromScreen(new Point(0, inputRect.Bottom)).Y;
                        cardBottomMargin = Math.Max(0, _root.ActualHeight - yDip);
                    }
                    catch { /* 屏幕变换未就绪：用设计常数兜底 */ }
                    cardWrap.Margin = new Thickness(0, 0, 0, cardBottomMargin);
                    cardWrap.Children.Add(cardShadow);   // 先阴影后卡片：Z 序=子顺序，内容浮在阴影上
                    cardWrap.Children.Add(card);
                    var panel = new StackPanel();

                    // 标题行：需要权限（左）+ 等待确认（右）
                    var header = new Grid();
                    header.ColumnDefinitions.Add(new ColumnDefinition());
                    header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var permTitle = new TextBlock
                    {
                        Text = "需要权限",
                        Foreground = SettingsTheme.TextPrimary,
                        FontSize = 15,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(permTitle, 0);
                    var permStatus = new TextBlock
                    {
                        Text = "⏳ 等待确认",
                        Foreground = SettingsTheme.TextTertiary,
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(permStatus, 1);
                    header.Children.Add(permTitle);
                    header.Children.Add(permStatus);
                    panel.Children.Add(header);
                    panel.Children.Add(new TextBlock
                    {
                        Text = (string.IsNullOrEmpty(actionLabel) ? "执行操作" : actionLabel) + " · " + toolName,
                        Foreground = SettingsTheme.TextSecondary,
                        FontSize = 12,
                        Margin = new Thickness(0, 3, 0, 0)
                    });
                    if (!string.IsNullOrEmpty(reason))
                        panel.Children.Add(new TextBlock
                        {
                            Text = reason,
                            Foreground = SettingsTheme.TextSecondary,
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 6, 0, 0)
                        });
                    // 参数预览卡：圆角外壳 + 无边框只读等宽文本（ZCode 命令卡观感）。
                    // TextBox 本体无边框——圆角与描边都落在外壳 Border 上（permtest esc=clean
                    // 断言找卡内第一个 TextBox，预览卡在视觉树最前，留言框不会抢先）。
                    panel.Children.Add(new Border
                    {
                        Background = SettingsTheme.InputBg,
                        BorderBrush = SettingsTheme.InputBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 8, 10, 8),
                        Margin = new Thickness(0, 10, 0, 0),
                        Child = new TextBox
                        {
                            Text = argsPreview,
                            IsReadOnly = true,
                            Background = Brushes.Transparent,
                            Foreground = SettingsTheme.TextPrimary,
                            BorderThickness = new Thickness(0),
                            FontFamily = new FontFamily("Consolas"),
                            FontSize = 11.5,
                            MaxHeight = 140,
                            TextWrapping = TextWrapping.Wrap,
                            AcceptsReturn = true,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            Focusable = false,
                            IsTabStop = false
                        }
                    });

                    // ── 选项列表状态与控件（交互函数区在下方统一定义）──
                    var options = new List<PermOption>();
                    int selected = 0;
                    int feedbackIdx = -1;
                    var optionList = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
                    var feedbackBox = new TextBox
                    {
                        FontSize = 12.5,
                        Background = Brushes.Transparent,
                        Foreground = SettingsTheme.TextPrimary,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(0),
                        AcceptsReturn = false,
                        TextWrapping = TextWrapping.Wrap,
                        MaxLength = 500,
                        Margin = new Thickness(0, 4, 0, 0)
                    };
                    var feedbackStack = new StackPanel();
                    feedbackStack.Children.Add(new TextBlock
                    {
                        Text = "给模型的指示（随本次拒绝一起回喂，回车发送）",
                        Foreground = SettingsTheme.TextTertiary,
                        FontSize = 11
                    });
                    feedbackStack.Children.Add(feedbackBox);
                    var feedbackWrap = new Border
                    {
                        Background = SettingsTheme.InputBg,
                        BorderBrush = SettingsTheme.InputBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 8, 0, 0),
                        Visibility = Visibility.Collapsed,
                        Child = feedbackStack
                    };
                    var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
                    footer.ColumnDefinitions.Add(new ColumnDefinition());
                    footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var footerHint = new TextBlock
                    {
                        Text = "ⓘ ↑↓ 或数字键选择 · 回车确认 · Esc 拒绝",
                        Foreground = SettingsTheme.TextTertiary,
                        FontSize = 11,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(footerHint, 0);
                    var confirmBtn = new Button
                    {
                        Content = "确认",
                        Background = SettingsTheme.TextPrimary,   // ZCode 同款实心主按钮：浅色=深底白字，暗色随令牌自然反转
                        Foreground = SettingsTheme.CardBg,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(18, 6, 18, 6),
                        Cursor = Cursors.Hand,
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold
                    };
                    Grid.SetColumn(confirmBtn, 1);
                    footer.Children.Add(footerHint);
                    footer.Children.Add(confirmBtn);

                    // ── 交互函数区（局部函数支持前向引用：AddOption 的行事件先引用 Confirm/Select）──
                    void Finish(PermissionPromptVerdict verdict)
                    {
                        _permissionLayer.Visibility = Visibility.Collapsed;
                        if (_permissionCardHost != null) { _root.Children.Remove(_permissionCardHost); _permissionCardHost = null; }
                        if (_onChatTab) _inputWrapBorder.Visibility = Visibility.Visible;   // 权限模态结束：恢复输入区（ShowSettingsMask 对策的逆操作）
                        _permPopupCard = null;   // permtest 钩子随卡收场失效
                        _permPopupOptions = null;
                        _permPopupSelect = null;
                        _permPopupConfirm = null;
                        tcs.TrySetResult(verdict);
                    }

                    void Select(int idx)
                    {
                        selected = idx;
                        RefreshSelection();
                    }

                    void Confirm()
                    {
                        var o = options[selected];
                        if (o.Feedback)
                        {
                            // 「告诉模型接下来应该怎么做…」：留言随拒绝回喂（AgentLoop 拼进 error 文案）
                            Finish(new PermissionPromptVerdict { Result = PermissionPromptResult.DenyWithFeedback, Feedback = (feedbackBox.Text ?? "").Trim() });
                            return;
                        }
                        if (o.FullAccess)
                        {
                            // 切 auto 模式（与权限药丸同款：写 config 持久化 + 药丸即时更新），
                            // 本次调用直接放行；下一轮起 Evaluate 走 auto 全放行分支。
                            try { SetPermissionMode("auto"); }
                            catch (Exception ex) { AppLogger.Error($"[MainWindow] 完全访问模式切换失败: {ex.Message}"); }
                            Finish(PermissionPromptVerdict.Of(PermissionPromptResult.Allow));
                            return;
                        }
                        if (o.Remember)
                        {
                            try
                            {
                                // 会话级放行（口径保留，进程内立即生效）——仅非命令工具：
                                // 命令工具整工具会话放行会架空"记住=段级规则/整条精确"（评审 A1/C3）。
                                // scope 用请求方轮次的项目（A5 2026-10-05）：跨项目并发时两个轮各自记对桶。
                                if (!isCmdTool)
                                {
                                    var sessionPerms = ToolExecutionContext.GetSessionPermissions(scopeProject ?? _activeProject);
                                    if (!sessionPerms.Allow.Contains(toolName))
                                        sessionPerms.Allow.Add(toolName);
                                }
                                // 持久化参数模式（2026-10-05 照抄 ZCode 定稿）：命令工具走
                                // RulePolicy.BuildSuggestedPatterns——段级前缀规则（注册表命令，
                                // ≤5 条）或整条精确（=前缀；powershell 等高危根命令一律精确）；
                                // 其余工具维持整工具名。必问工具记忆永不生效，不沉淀假承诺。
                                // SystemDomain 工具（OS 维护 P2）同款豁免：决策链 0.9 门在记忆
                                // 规则之前，记忆永不生效，沉淀=假承诺+绕门隐患。
                                // SystemDomain 工具（OS 维护 P2）与 StrongAsk 工具（SQL 工作台 P1）
                                // 不沉淀记忆：0.9/0.95 门在记忆规则之前，记忆永不生效，沉淀=假承诺+绕门隐患。
                                if (toolAttr?.AlwaysAsk == true || toolAttr?.SystemDomain == true || toolAttr?.StrongAsk == true)
                                {
                                    AppLogger.Info($"[MainWindow] 必问/系统域工具 {toolName} 不沉淀记忆");
                                }
                                else
                                {
                                    var patterns = WinAgent.Core.Tools.Permissions.RulePolicy.BuildSuggestedPatterns(
                                        toolName, WinAgent.Core.Tools.Permissions.RulePolicy.CommandString(argsJson));
                                    if (_cfg.Agent.Permissions == null)
                                        _cfg.Agent.Permissions = new WinAgent.Core.Configuration.PermissionConfig();
                                    if (_cfg.Agent.Permissions.RememberPatterns == null)
                                        _cfg.Agent.Permissions.RememberPatterns = new List<string>();
                                    foreach (var p in patterns)
                                    {
                                        if (!_cfg.Agent.Permissions.RememberPatterns.Contains(p))
                                        {
                                            _cfg.Agent.Permissions.RememberPatterns.Add(p);
                                            AppLogger.Info($"[MainWindow] 权限记忆沉淀: {p}");
                                        }
                                    }
                                    _cfg.Save();
                                }
                            }
                            catch (Exception ex) { AppLogger.Error($"[MainWindow] 会话权限写入失败: {ex.Message}"); }
                        }
                        Finish(PermissionPromptVerdict.Of(o.Result));
                    }

                    void RefreshSelection()
                    {
                        for (int i = 0; i < options.Count; i++)
                        {
                            bool sel = i == selected;
                            options[i].Row.Background = sel ? SettingsTheme.NavSelectedBg : Brushes.Transparent;
                            options[i].TitleText.FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal;
                            options[i].NumberText.Foreground = sel ? SettingsTheme.AccentBrush : SettingsTheme.TextTertiary;
                        }
                        // 「告诉模型」选中时展开留言框并直接进入输入态；移开则收起
                        bool feedbackOn = selected == feedbackIdx;
                        feedbackWrap.Visibility = feedbackOn ? Visibility.Visible : Visibility.Collapsed;
                        if (feedbackOn) feedbackBox.Focus();
                    }

                    void AddOption(string title, string subtitle, PermissionPromptResult result,
                        bool fullAccess = false, bool remember = false, bool feedback = false)
                    {
                        var opt = new PermOption { Title = title, Result = result, FullAccess = fullAccess, Remember = remember, Feedback = feedback };
                        var numTb = new TextBlock
                        {
                            Text = (options.Count + 1).ToString(),   // 编号=加入顺序（ZCode 编号选项同款）
                            FontFamily = new FontFamily("Consolas"),
                            FontSize = 12.5,
                            Foreground = SettingsTheme.TextTertiary,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        var txt = new StackPanel();
                        var titleTb2 = new TextBlock { Text = title, Foreground = SettingsTheme.TextPrimary, FontSize = 13 };
                        opt.TitleText = titleTb2;
                        txt.Children.Add(titleTb2);
                        if (!string.IsNullOrEmpty(subtitle))
                            txt.Children.Add(new TextBlock
                            {
                                Text = subtitle,
                                Foreground = SettingsTheme.TextSecondary,
                                FontSize = 11.5,
                                Margin = new Thickness(0, 1, 0, 0),
                                TextWrapping = TextWrapping.Wrap
                            });
                        var g = new Grid();
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                        g.ColumnDefinitions.Add(new ColumnDefinition());
                        Grid.SetColumn(numTb, 0);
                        Grid.SetColumn(txt, 1);
                        g.Children.Add(numTb);
                        g.Children.Add(txt);
                        opt.NumberText = numTb;
                        var row = new Border
                        {
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(10, 7, 10, 7),
                            Margin = new Thickness(0, 1, 0, 1),
                            Background = Brushes.Transparent,
                            Cursor = Cursors.Hand,
                            Child = g
                        };
                        opt.Row = row;
                        int idx = options.Count;
                        row.MouseEnter += (s3, e3) => { if (selected != idx) row.Background = SettingsTheme.HoverOverlayStrong; };
                        row.MouseLeave += (s3, e3) => { if (selected != idx) row.Background = Brushes.Transparent; };
                        // 单击=选中；点击已选中项=直接确认（ZCode 列表交互）
                        row.MouseLeftButtonUp += (s3, e3) =>
                        {
                            if (selected == idx) Confirm();
                            else Select(idx);
                            e3.Handled = true;
                        };
                        options.Add(opt);
                        optionList.Children.Add(row);
                        if (feedback) feedbackIdx = idx;
                    }

                    AddOption("允许", "仅允许这一次", PermissionPromptResult.Allow);
                    // SystemDomain/StrongAsk 工具不显示"始终允许"——0.9/0.95 门压过记忆规则，
                    // 记忆永不生效，选项只会是假承诺（决策链见 PermissionEvaluator）。
                    if (!isSystemDomain && !isStrongAsk)
                        AddOption(isCmdTool ? "始终允许此命令" : "始终允许此工具",
                            isCmdTool ? "项目范围内，后续相同命令不再询问" : "项目范围内，此工具后续不再询问",
                            PermissionPromptResult.AllowAndRemember, remember: true);
                    // 完全访问=切 auto 模式（药丸菜单同款语义）。SystemDomain/StrongAsk/AlwaysAsk
                    // 工具的 0.9/0.95/0.8 门压过 auto 全放行——切了也会继续问，选项即假承诺，不展示
                    //（药丸菜单「完全访问（…必问工具除外）」同口径）。
                    if (!isSystemDomain && !isAlwaysAsk && !isStrongAsk)
                        AddOption("完全访问", "授予 Agent 完全访问权限，后续不再逐条确认", PermissionPromptResult.Allow, fullAccess: true);
                    AddOption("拒绝", "这次先拒绝", PermissionPromptResult.Deny);
                    AddOption("告诉模型接下来应该怎么做…", null, PermissionPromptResult.DenyWithFeedback, feedback: true);
                    panel.Children.Add(optionList);
                    panel.Children.Add(feedbackWrap);
                    panel.Children.Add(footer);

                    card.Child = panel;
                    // 不用变暗遮罩（2026-10-04 用户定稿）：背景 Transparent 不落任何颜色，但
                    // 参与命中测试——弹窗期间点击仍被拦在覆盖层上，模态性保留，只是不再压暗。
                    _permissionLayer.Background = Brushes.Transparent;
                    // 卡片宿主挂 _root 第 2 列（主区）并以更高 ZIndex 浮在拦截层上：与输入框
                    // 同列同宽，Center 基准=主区，弹窗与输入框水平对齐（permtest 门禁 dx≤2px）。
                    if (_permissionCardHost != null) _root.Children.Remove(_permissionCardHost);   // 防御：上一张未清干净
                    _permissionCardHost = new Grid();
                    Grid.SetColumn(_permissionCardHost, 2);
                    Panel.SetZIndex(_permissionCardHost, 60);   // 拦截层=50，卡必须浮在其上
                    _permissionCardHost.Children.Add(cardWrap);
                    _root.Children.Add(_permissionCardHost);
                    // WinForms 输入面板是 HWND airspace：WPF 覆盖层盖不住它、会被它压住——
                    // 模态期间隐藏（ShowSettingsMask 同款对策），关闭时恢复。用 Hidden 而非
                    // Collapsed：保留占位，聊天区不因输入区消失而向下扩跳（2026-10-04 定稿）。
                    _inputWrapBorder.Visibility = Visibility.Hidden;
                    _permissionLayer.Visibility = Visibility.Visible;

                    // 键盘导航（PreviewKeyDown 隧道：卡内任何焦点位置的按键都先经过这里）
                    card.PreviewKeyDown += (s2, e2) =>
                    {
                        // 留言输入态：Esc=拒绝、↑/Shift+Tab、↓/Tab=移开留言框；
                        // 其余键（含数字与回车）留给输入框，避免打字跳选/误确认。
                        if (feedbackBox.IsKeyboardFocused)
                        {
                            if (e2.Key == Key.Escape) { Finish(PermissionPromptVerdict.Of(PermissionPromptResult.Deny)); e2.Handled = true; }
                            else if (e2.Key == Key.Up || (e2.Key == Key.Tab && e2.KeyboardDevice.IsKeyDown(Key.LeftShift)))
                            { Select((selected - 1 + options.Count) % options.Count); card.Focus(); e2.Handled = true; }
                            else if (e2.Key == Key.Down || e2.Key == Key.Tab)
                            { Select((selected + 1) % options.Count); card.Focus(); e2.Handled = true; }
                            return;
                        }
                        if (e2.Key == Key.Down || (e2.Key == Key.Tab && !e2.KeyboardDevice.IsKeyDown(Key.LeftShift)))
                        { Select((selected + 1) % options.Count); e2.Handled = true; }
                        else if (e2.Key == Key.Up || (e2.Key == Key.Tab && e2.KeyboardDevice.IsKeyDown(Key.LeftShift)))
                        { Select((selected - 1 + options.Count) % options.Count); e2.Handled = true; }
                        else if (e2.Key == Key.Enter)
                        { Confirm(); e2.Handled = true; }
                        else if (e2.Key == Key.Escape)
                        { Finish(PermissionPromptVerdict.Of(PermissionPromptResult.Deny)); e2.Handled = true; }
                        else if (e2.Key >= Key.D1 && e2.Key <= Key.D9)
                        { int i = (int)e2.Key - (int)Key.D1; if (i < options.Count) Select(i); e2.Handled = true; }
                        else if (e2.Key >= Key.NumPad1 && e2.Key <= Key.NumPad9)
                        { int i = (int)e2.Key - (int)Key.NumPad1; if (i < options.Count) Select(i); e2.Handled = true; }
                    };
                    // 留言框内回车=发送留言（PreviewKeyDown 对输入态只放导航键，回车在这里收口）
                    feedbackBox.KeyDown += (s2, e2) =>
                    {
                        if (e2.Key == Key.Enter) { Confirm(); e2.Handled = true; }
                    };
                    confirmBtn.Click += (s2, e2) => Confirm();
                    _permPopupCard = card;   // permtest 门禁钩子（布局测量用内容卡本体，非阴影兄弟层）
                    _permPopupOptions = options;   // permtest 门禁钩子（--permtest 驱动选中/确认）
                    _permPopupSelect = Select;
                    _permPopupConfirm = Confirm;
                    RefreshSelection();   // 初始选中第 1 项（允许），与 ZCode 截图一致
                    card.Loaded += (s2, e2) => { try { card.Focus(); } catch { } };   // 键盘导航需焦点落进卡内
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[MainWindow] 权限弹窗显示失败: {ex.Message}");
                    _permissionLayer.Visibility = Visibility.Collapsed;
                    if (_permissionCardHost != null) { _root.Children.Remove(_permissionCardHost); _permissionCardHost = null; }
                    if (_onChatTab) _inputWrapBorder.Visibility = Visibility.Visible;   // 显示失败也不能把输入区留在隐藏态
                    _permPopupCard = null;
                    _permPopupOptions = null;
                    _permPopupSelect = null;
                    _permPopupConfirm = null;
                    tcs.TrySetResult(PermissionPromptVerdict.Of(PermissionPromptResult.Deny));
                }
            });
            return await tcs.Task;
            }
            finally { _permGate.Release(); }
        }

        // ── 模型菜单（ModelPopupPanel 复刻：分组/档位/管理入口） ──

        // ModelId 优先（2026-10-02 修 bug）：供应商组条目的顶层 Name 是建组时的旧显示名，
        // 切换组内子模型只更新 ModelId（Name 不跟）——Name 优先会永远显示旧模型名（如组已切到
        // glm-5.3 仍显示 GLM-5.3-Flash）。ModelId 即子模型真实身份，Name 仅作缺省兜底。
        private void UpdateModelLabel() => _inputPanel.SetModelName(
            string.IsNullOrEmpty(_model?.ModelId) ? _model?.Name : _model.ModelId, "#5B8DFF");

        private WinAgent.UI.ModelPopupPanel _modelPopup;
        private DateTime _modelMenuOutsideClosedAt = DateTime.MinValue;
        private static readonly TimeSpan ModelMenuToggleGuard = TimeSpan.FromMilliseconds(300);

        private void ShowModelMenu()
        {
            // 触发按钮的同一轮点击（弹窗先被外部点击关闭、随后按钮 Click 到达）视为"取消"
            if (DateTime.Now - _modelMenuOutsideClosedAt < ModelMenuToggleGuard)
            {
                _modelMenuOutsideClosedAt = DateTime.MinValue;
                return;
            }
            if (_modelPopup != null && !_modelPopup.IsDisposed && _modelPopup.Visible)
            {
                _modelPopup.Close();
                _modelPopup = null;
                return;
            }

            var config = ConfigStore.Load();
            var active = _model;
            string activeKey = config.ActiveModelId;
            if (active != null && config.Models != null)
            {
                foreach (var kv in config.Models)
                    if (ReferenceEquals(kv.Value, active)) { activeKey = kv.Key; break; }
            }

            // 内容区与输入卡片等宽（含阴影留白），从模型胶囊下方弹出（空间不足回退上方）
            var cardBounds = _inputPanel.GetInputCardScreenBounds();
            var popup = new WinAgent.UI.ModelPopupPanel(
                config, activeKey, active?.EffortLevel ?? "low",
                cardBounds.Width + 2 * WinAgent.UI.ApplePopupBase.ShadowMargin);
            _modelPopup = popup;

            popup.FormClosed += (s, e) =>
            {
                if (popup.ClosedByOutsideClick) _modelMenuOutsideClosedAt = DateTime.Now;
                _modelPopup = null;
                if (!popup.ModelChanged && !popup.EffortChanged) return;
                var cfg = ConfigStore.Load();
                if (popup.ModelChanged)
                {
                    cfg.ActiveModelId = popup.SelectedModelKey;
                    if (cfg.Models.TryGetValue(popup.SelectedModelKey, out var m))
                        m.ModelId = popup.SelectedModelId;
                }
                if (popup.EffortChanged)
                {
                    var activeCfg = cfg.GetActiveModel();
                    if (activeCfg != null)
                    {
                        if (activeCfg.EffortLevels == null)
                            activeCfg.EffortLevels = new Dictionary<string, string>();
                        var mid = popup.SelectedModelId ?? activeCfg.ModelId;
                        activeCfg.EffortLevels[mid] = popup.SelectedEffortLevel;
                    }
                }
                ConfigStore.Save(cfg);
                _model = _cfg.ResolveActiveModel();
                UpdateModelLabel();
            };

            // 弹窗底部「模型管理」（2026-10-12 P6 重接）：改开设置窗模型页（供应商中心）——
            // ModelEditView 已内嵌为模型页右栏，独立编辑弹窗不再是入口。
            // 事件在弹窗 Close() 完成后触发，FormClosed 落盘已先跑完，这里直接开设置窗。
            // 不可改成"事件置标志、FormClosed 尾读标志"：FormClosed 在 Close() 内同步先于
            // 本事件执行，标志永远来不及置位，表现为点了没反应（2026-10-13 修复的时序反转 bug）。
            popup.ManageModelsRequested += () =>
            {
                try { OpenSettings(1); }   // 模型管理 → 设置窗模型页（供应商中心）
                catch (Exception ex) { AppLogger.Error($"[MainWindow] 模型管理打开失败: {ex.Message}"); }
            };

            popup.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
            var anchor = _inputPanel.GetModelButtonBounds();
            var screen = System.Windows.Forms.Screen.FromPoint(
                new System.Drawing.Point(anchor.Left, anchor.Bottom)).WorkingArea;
            // 定位（2026-10-12 用户定稿：弹窗在右侧）：固定宽后不再对齐输入卡左缘——
            // 弹窗右缘对齐模型按钮右缘，从按钮正下方往左展开（自然下拉方向）
            int popupX = anchor.Right - popup.Width;
            if (popupX < screen.Left) popupX = screen.Left;
            if (popupX + popup.Width > screen.Right) popupX = screen.Right - popup.Width;
            int popupY = anchor.Bottom + 6;
            if (popupY + popup.Height > screen.Bottom)
                popupY = Math.Max(screen.Top, anchor.Top - popup.Height - 6);
            popup.Location = new System.Drawing.Point(popupX, popupY);
            // 无遮罩（2026-10-12 用户定稿）：弹窗外部点击关闭（ClosedByOutsideClick）本就可用
            popup.Show(this.GetIWin32Window());
        }
    }

    /// <summary>
    /// 栏宽比例归一：把指定列的当前像素宽换算成等比 Star 宽——之后窗体缩放时各栏按比例伸缩；
    /// 拖动 GridSplitter 改出的新比例在下次窗体尺寸变化时同样被锁定为比例。
    /// 以网格总宽变化 >0.5px 为触发条件（避免归一引发的重排再触发本处理形成回路）。
    /// </summary>
    internal static class GridProportions
    {
        public static void NormalizeColumnStars(Grid grid, params int[] columnIndexes)
        {
            double total = 0;
            var cols = new List<ColumnDefinition>();
            foreach (int i in columnIndexes)
            {
                if (i < 0 || i >= grid.ColumnDefinitions.Count) continue;
                var c = grid.ColumnDefinitions[i];
                cols.Add(c);
                total += c.ActualWidth;
            }
            if (total <= 0 || cols.Count < 2) return;

            // 回路守卫：总宽没变（仅本方法引发的重排）则跳过
            if (_lastGridTotals.TryGetValue(grid, out var last) && Math.Abs(total - last.Value) < 0.5) return;
            _lastGridTotals.Remove(grid);
            _lastGridTotals.Add(grid, new BoxedDouble { Value = total });

            foreach (var c in cols)
            {
                double ratio = c.ActualWidth / total;
                if (ratio < 0.01) ratio = 0.01;
                c.Width = new GridLength(ratio * 1000, GridUnitType.Star);
            }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Grid, BoxedDouble> _lastGridTotals =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Grid, BoxedDouble>();

        private sealed class BoxedDouble { public double Value; }
    }

    /// <summary>ZCode 同款会话列宽（packages/ui/src/v4/conversationLayout.ts 口径，断点按会话面板宽）：
    /// &lt;864px 等效宽−24（两侧各 12px；2026-11-05 用户裁定窄档由 24/侧收到 12/侧——
    /// 中栏很窄时两侧留白占比过大）；≥864px = min(896, 宽−96)；≥1280px = min(1152, 宽−384)。
    /// 输入面板/聊天列共用。</summary>
    public sealed class ZCodeColumnWidthConverter : System.Windows.Data.IValueConverter
    {
        private const double Tier1 = 864, Pad1 = 96, Cap1 = 896;
        private const double Tier2 = 1280, Pad2 = 384, Cap2 = 1152;
        private const double NarrowPad = 24;

        public object Convert(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            double avail = value is double d ? d : 0;
            double w = avail < Tier1 ? avail - NarrowPad
                : avail < Tier2 ? Math.Min(Cap1, avail - Pad1)
                : Math.Min(Cap2, avail - Pad2);
            return Math.Max(240, w);
        }
        public object ConvertBack(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => System.Windows.DependencyProperty.UnsetValue;
    }

    internal static class Win32WindowExtensions
    {
        public static System.Windows.Forms.IWin32Window GetIWin32Window(this Window w)
            => new WpfWindowWrapper(new System.Windows.Interop.WindowInteropHelper(w).Handle);

        private sealed class WpfWindowWrapper : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; }
            public WpfWindowWrapper(IntPtr handle) { Handle = handle; }
        }
    }
}

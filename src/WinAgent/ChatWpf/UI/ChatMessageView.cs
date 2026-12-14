using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using IOPath = System.IO.Path;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using WinAgent.Core.Models;
using WinAgent.Core.Services;
using WinAgent.Core.Agent;
using WinAgent.UI;

namespace WinAgent.ChatWpf.UI
{
    public sealed class ChatMessageView : Border
    {
        // Freeze 后跨线程可用（Tab化调研坑2）：会话管理窗在独立 STA 线程复用本控件，
        // 未冻结 Freezable 有创建线程亲和性——首用线程之后异线程赋给 DP 会抛异常。
        private static Brush Frozen(Brush b)
        {
            var f = b as System.Windows.Freezable;
            if (f != null && !f.IsFrozen && f.CanFreeze) f.Freeze();
            return b;
        }
        private static readonly Brush AvatarUserBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x00, 0x71, 0xE3)));
        private static readonly Brush AvatarAiBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x6C, 0x5C, 0xE7)));

        private ChatMessageViewModel _vm;
        private double _lastLayoutWidth = -1;
        private bool _builtWithoutWidth;                  // 上次 Rebuild 时 ActualWidth==0（兜底宽度构建，待首次布局后补建）
        private System.Windows.Threading.DispatcherTimer _widthReflowTimer;  // 拖窗改宽 trailing 防抖
        private bool _isRebuilding;

        // ── 诊断：Rebuild(整树重建)计数，由 ChatHostControl 的 idle timer 每秒读取 ──
        internal static int _diagRebuildCount;
        /// <summary>慢重建(>50ms)累计计数（探针窗口断言用，评审C：日志无窗口边界
        /// 不可 grep，_diagRebuildCount 被诊断 timer 周期清零均不可用）。</summary>
        internal static long GuiTestSlowRebuildCount;
        internal static void GuiTestResetSlowRebuildCount() => GuiTestSlowRebuildCount = 0;
        internal int DiagRebuildCount => _diagRebuildCount;

        // ── P0 流式增量更新：避免每 chunk 全量 Rebuild ──
        // 流式期间保留对"正在增长"元素的引用，chunk 到达时直接追加/重建最后一段，
        // 不触发整条消息的 Rebuild。只有结构变化(thinking→text 切换、新增 tool、结束)才 Rebuild。
        // thinking 卡片：_thinkingTextBoxes 是各 thinking 卡片内 TextBox(可多张)，流式时增量 AppendText。
        // 正文：_streamingMarkdown 是增量 markdown 渲染器(O(1)/chunk，复用已定稿块)。
        private readonly Dictionary<TimelineBlock, TextBox> _thinkingTextBoxes = new Dictionary<TimelineBlock, TextBox>();
        // tool 卡片：各 tool 卡片的结果 TextBox，工具结果到达时直接更新文本(不触发 Rebuild)。
        private readonly Dictionary<TimelineBlock, TextBox> _toolResultTextBoxes = new Dictionary<TimelineBlock, TextBox>();
        // ── 连续同名工具调用合并组（ToolSubCalls）的增量更新通道 ──
        // 组面板：新一次调用到达时只往面板追加一节，不触发全量 Rebuild。
        private readonly Dictionary<TimelineBlock, StackPanel> _toolGroupPanels = new Dictionary<TimelineBlock, StackPanel>();
        // 组卡片标题 setter：调用次数变化时就地更新 "×N" 标题。
        private readonly Dictionary<TimelineBlock, Action<string>> _toolTitleSetters = new Dictionary<TimelineBlock, Action<string>>();
        // 组内单次调用的结果框与错误着色 setter（键为 ToolSubCall，重建时随卡片失效）。
        private readonly Dictionary<ToolSubCall, TextBox> _toolSubResultBoxes = new Dictionary<ToolSubCall, TextBox>();
        private readonly Dictionary<ToolSubCall, Action<bool>> _toolSubStatusSetters = new Dictionary<ToolSubCall, Action<bool>>();
        // tool 卡片的程序化展开 setter（CreateCollapsibleBlock 内部注册）：
        // ChatHostControl 在 auto 模式完成折叠时经 TrySetBlockExpanded 调用，
        // 就地收起卡片（与手动点击同路径，含视口锚定），不触发全量 Rebuild。
        private readonly Dictionary<TimelineBlock, Action<bool>> _blockExpanders = new Dictionary<TimelineBlock, Action<bool>>();
        // thinking 折叠直播预览：标题下方单行三边框实时预览的显示委托（CreateCollapsibleBlock 注册）。
        // 流式中+卡片折叠时按行直播当前输出行；展开或思考结束即清理（传 null）。
        private sealed class ThinkingLivePreviewSlot
        {
            public Action<string> Show;  // 文本=null/空 → 隐藏清理
            public TextBlock Target;     // 预览 TextBlock(算字符预算用)
            public int Offset;            // 全局字符偏移(已消费到去换行后文本的第几个字符)
            public int Displayed;        // 当前行已显示字符数(从 Offset 开始计)
            public string Source;        // 上次去换行后的源文本(判续接用)
        }
        private readonly Dictionary<TimelineBlock, ThinkingLivePreviewSlot> _thinkingPreviewSlots = new Dictionary<TimelineBlock, ThinkingLivePreviewSlot>();
        // 卡片标题"运行中"呼吸动画 setter（CreateCollapsibleBlock 注册）：
        // thinking=ThinkingStreaming、tool=ToolStatus=="running" 时标题透明度脉动；
        // GPU 合成层动画不触发布局，卡片重建时随控件回收无需手动清理。
        private readonly Dictionary<TimelineBlock, Action<bool>> _blockRunningSetters = new Dictionary<TimelineBlock, Action<bool>>();
        // ── 编辑条目统计显隐 setter（ZCode 式编辑卡标题 +N −N，2026-10-05）──
        // 工具完成走增量路径（TryUpdateToolResult）不重建卡片：error 时旧文未变、数字无意义，
        // 经此通道就地隐藏 stats（ok 无操作——参数侧数字稳定）。构建时已是 error 的卡不建
        // stats、不注册（TryGetValue 自然跳过）。卡片重建时随控件回收，无需手动清理。
        private readonly Dictionary<TimelineBlock, Action<bool>> _toolStatsSetters = new Dictionary<TimelineBlock, Action<bool>>();
        // ── 思考卡标题 setter（P1 思考时长，2026-10-05）：CompleteRoundThinking 定稿时长后
        //    由 ChatHostControl 调 RefreshThinkingTitles 就地更新"思考 · 持续了 N 秒"，不触发 Rebuild。──
        private readonly Dictionary<TimelineBlock, Action<string>> _thinkingTitleSetters = new Dictionary<TimelineBlock, Action<string>>();
        // ── 子智能体嵌套时间线（方案三 2026-09-14）：增量更新通道（模式同 _toolGroupPanels）──
        // depute 工具卡（SubAgentChildren 非空）的正文 = 嵌套子时间线容器 + 报告结果框；
        // 子块经 ChatHostControl.UpdateSubAgentTimeline 追加/更新，view 侧就地变更不触发全量 Rebuild。
        private readonly Dictionary<TimelineBlock, StackPanel> _subAgentChildPanels = new Dictionary<TimelineBlock, StackPanel>();
        private readonly Dictionary<TimelineBlock, TextBlock> _subAgentSummaryBlocks = new Dictionary<TimelineBlock, TextBlock>();
        // 子行渲染上下文（字体/外观随卡片构建时的 cfg 固化，供增量追加的新子行复用）。
        private sealed class SubAgentRenderCtx { public ChatAppearanceSettings Cfg; public FontFamily Font; public double FontSize; }
        private readonly Dictionary<TimelineBlock, SubAgentRenderCtx> _subAgentCtx = new Dictionary<TimelineBlock, SubAgentRenderCtx>();
        // 子行元素引用：Text 子块的流式 TextBox（Thinking/Tool 子块复用主构建器的增量字典）。
        private sealed class SubAgentChildRow
        {
            public UIElement Root;
            public TextBox Text;
        }
        private readonly Dictionary<TimelineBlock, SubAgentChildRow> _subAgentChildRows = new Dictionary<TimelineBlock, SubAgentChildRow>();
        // 折叠态直播行槽（同思考卡直播行机制）：depute 卡折叠时显示一行当前活动，
        // 展开时隐藏（正文已是子面板）。_subAgentLastLine 供再折叠时恢复最新行。
        private sealed class SubAgentLiveSlot { public Action<string> Show; }
        private readonly Dictionary<TimelineBlock, SubAgentLiveSlot> _subAgentLiveSlots = new Dictionary<TimelineBlock, SubAgentLiveSlot>();
        private readonly Dictionary<TimelineBlock, string> _subAgentLastLine = new Dictionary<TimelineBlock, string>();
        private StreamingMarkdownRenderer _streamingMarkdown;
        // 流式首帧"等待模型输出"三点占位的宿主元素（空正文渲染产物，MaybeWrap 可能套 Border）。
        // 首个可见块（思考/正文/工具卡）经纯追加增量路径落地时须手动摘除：该路径不重建
        // body，占位会残留在内容顶上（2026-11-04 用户报：思考已直播时三点动画还在）。
        private UIElement _typingDotsHost;
        private bool _streamingActive;           // 当前是否处于"用增量路径"的流式状态
        // 当前可视树已渲染的结构指纹：(timeline 块数, 最后一块的引用)。
        // TryApplyStreamingIncrement 据此判断 chunk 是否只是"最后一块在增长"(可增量)
        // 还是结构变了(新增块/块类型切换 → 必须 Rebuild，否则后续卡片不会出现)。
        private int _renderedBlockCount;
        private TimelineBlock _renderedLastBlock;

        /// <summary>虚拟化回收实现的"先轻后重"态（2026-10-08 卡顿修复）：true 时正文
        /// 走 BuildLightweightElements（TextBlock 版 markdown）而非 FlowDocument——
        /// 滚动实现的同步构建从 60-700ms/条降到轻量级；由 OnDataContextChanged 在
        /// 回收复用（旧新 VM 均非空）时置位，流式定稿复位，宿主空闲升级 timer
        /// （ChatHostControl.UpgradeCompactViews）在停滚后升级为全量渲染。</summary>
        internal bool CompactRealize { get; set; }

        /// <summary>轻量打桩生效条件：轻量态且非流式（流式期间增量路径依赖已登记的
        /// 全文 TextBox/渲染器，不能打空桩）。</summary>
        private bool CompactStubsActive => CompactRealize && _vm != null && !_vm.IsStreaming;

        /// <summary>轻量态正文渲染截断上限（字符）：纯文本 TextBlock 便宜（12KB ~20ms），
        /// 上限给到约半屏消息量级；升级重建时恢复全文。</summary>
        private const int CompactTextCap = 12000;

        // ── 折叠展开标准机制（2026-11-04 docs/plans/2026-11-04-聊天面板折叠展开标准机制.md）──
        // 长消息（单正文）默认折叠显前缀、点击展开/收起；附件行点击弹预览浮层。

        /// <summary>折叠阈值：字符数超此值折叠。</summary>
        internal const int FoldTextThresholdChars = 1200;
        /// <summary>折叠阈值：行数超此值折叠（与字符数任一命中）。</summary>
        internal const int FoldTextThresholdLines = 30;
        /// <summary>折叠态前缀字符帽（与行数帽先到先截，行边界取整）。</summary>
        internal const int FoldPreviewChars = 800;
        /// <summary>折叠态前缀行数帽。</summary>
        internal const int FoldPreviewLines = 20;

        /// <summary>本条消息的"唯一正文 Text 块"（单 text 块闸：只有它参与长消息折叠，方案裁定 0.12；
        /// null=无（多 text 块/流式/未超阈值）。Rebuild 时重算。</summary>
        private TimelineBlock _singleFoldableText;
        /// <summary>本次 Rebuild 生成的附件行（探针口径；元素=行容器 StackPanel，Tag=标题行文本）。</summary>
        private readonly List<FrameworkElement> _attachmentRows = new List<FrameworkElement>();
        /// <summary>附件行内联展开切换动作（探针口径；与真实点击同逻辑）。</summary>
        private readonly List<Action> _attachmentToggles = new List<Action>();
        /// <summary>附件行展开状态（探针口径：folded|expanded，逐行）。</summary>
        private readonly List<string> _attachmentStates = new List<string>();
        /// <summary>探针：单正文折叠状态 none|folded|expanded（Rebuild 重置）。</summary>
        internal string GuiTestFoldInfo = "none";
        /// <summary>探针：最近构建的折叠切换动作（与真实点击同逻辑；无折叠块=null）。</summary>
        internal Action GuiTestFoldToggle;

        /// <summary>卡片标题 emoji 前缀（✎/📖/📄/🔧/🧠）相对标题字号的放大系数。
        /// 2026-10-08 定稿"比平常字体大一号"取 1.15;2026-10-09 用户两轮复核收敛:1.08→1.02。emoji 字体（Segoe UI Symbol 回退串）度量主导行高。
        /// 2026-10-09 同日裁定:标题 emoji 取消染蓝(继承控件级标题前景)。</summary>
        private const double TitleEmojiScale = 1.02;

        // ── 宽度弹性化（2026-10-08，docs/plans/2026-10-08-elastic-markdown.md）──
        // 构建期烧宽点的重设器注册表：Rebuild 清空、各烧宽点构建处登记（评审A/B：
        // 不能走可视树遍历——折叠态工作折叠块内容不在树里；root/card/plainText/
        // linkHost/表格五类）。RefitWidth 统一按新 ActualWidth 重设，零重建。
        // _lastRefitWidth 独立于 _lastLayoutWidth（后者承担"改宽→SMR 置空"语义，评审B）。
        private readonly List<Action<double>> _widthRefitters = new List<Action<double>>();
        // 表格 Refit 单列：基准取 RTB 实测宽（气泡内衬 16px 级差值，2026-10-08 数值
        // 诊断：视图宽 600 时 RTB 实际 584——按视图宽拟合的压缩表会溢出文档 16px）
        private readonly List<System.Windows.Controls.RichTextBox> _tableDocs
            = new List<System.Windows.Controls.RichTextBox>();
        private double _lastRefitWidth = -1;

        /// <summary>重 item 判定的过程块数上限：超过则进两阶段（先轻后重），
        /// 否则单次全量渲染（滚动零样式切换）。与 CompactSummaryMin 对齐（2026-10-08
        /// 微卡顿修订：proc>6 的忙轮全走摘要+纯文本路径，实现成本 ~10ms 级）。</summary>
        private const int CompactCardBlockMax = 6;

        /// <summary>轻量摘要态的过程块数下限：超过则整段过程换一行摘要（不逐张建卡壳，
        /// 2026-10-08 微卡顿修复——34 卡壳实测 61ms+，成串实现即滚轮节奏微卡）。</summary>
        private const int CompactSummaryMin = 6;

        private static int CountProcessBlocks(MessageItem msg)
        {
            var tl = msg?.Timeline;
            if (tl == null) return 0;
            int n = 0;
            foreach (var b in tl)
                if (b != null && (b.Type == TimelineBlockType.Tool || b.Type == TimelineBlockType.Thinking)) n++;
            return n;
        }

        /// <summary>重量自适应：文本超长或卡块过多的 item 才值得两阶段；
        /// 轻 item 全量构建本就便宜（几十 ms 内），直接单次渲染消除"滚动后内容变脸"。</summary>
        private static bool ItemNeedsCompact(MessageItem msg)
        {
            if (msg == null) return false;
            if ((msg.RawMarkdown?.Length ?? 0) > CompactTextCap) return true;
            return CountProcessBlocks(msg) > CompactCardBlockMax;
        }

        /// <summary>宽度变化后的零重建重设（2026-10-08 弹性化）：按新 ActualWidth 统一
        /// 执行构建期注册的重设器（根宽/气泡上限/表格列宽），文档由 WPF 原生重排。
        /// 幂等守卫 ±1px。不触碰 _lastLayoutWidth（其"改宽→SMR 置空"语义保留，评审B）。</summary>
        internal void RefitWidth()
        {
            double w = ActualWidth > 0 ? ActualWidth : 420;
            if (Math.Abs(w - _lastRefitWidth) <= 1) return;
            _lastRefitWidth = w;
            // 第一拍：根宽/气泡上限等重设（同步 DP）
            foreach (var refit in _widthRefitters)
            {
                try { refit(w); }
                catch (Exception ex) { AppLogger.Warn($"[RefitWidth] {ex.Message}"); }
            }
            // 第二拍：布局落地后按各 RTB 实测宽重设表格（基准修正：RTB 真宽 =
            // 视图宽 - 气泡内衬链，构建期的 contentWidth 不含这些差值）
            if (_tableDocs.Count > 0)
            {
                try { UpdateLayout(); } catch { }
                foreach (var rtb in _tableDocs)
                {
                    try
                    {
                        double basis = rtb.ActualWidth > 0 ? rtb.ActualWidth : w;
                        MarkdownFlowDocumentBuilder.RefitTables(rtb.Document, basis);
                    }
                    catch (Exception ex) { AppLogger.Warn($"[RefitWidth.table] {ex.Message}"); }
                }
            }
        }

        /// <summary>轻量卡被用户展开时的自我升级：不等空闲分片，立即回到全量渲染
        /// （置回非轻量 + 整树重建，展开的卡片直接以真实内容呈现）。</summary>
        private void SelfUpgradeFromCompact()
        {
            if (!CompactRealize) return;
            CompactRealize = false;
            Rebuild();
        }
        // ── 增量卡片追加：保留 body StackPanel 与每块已渲染元素，结构变化时只追加新块 ──
        // 避免每新增一个卡片就全量 Rebuild(整条消息重建 → 卡顿)。
        private StackPanel _streamingBodyPanel;                       // 持久化的消息正文容器
        private readonly List<TimelineBlock> _streamingRenderedBlocks = new List<TimelineBlock>();  // 已追加进 body 的块(顺序)
        // ── thinking TextBox 节流刷新 ──
        // thinking token 高频到达(2~3字符/批)，若每批都 tb.Text=全文 + InvalidateMeasure，
        // 在非虚拟化 ListBox 下测量会向上传播整条消息 → 测量风暴。
        // 改为 token 只标记 + 重启 timer，到点(interval=ChatStreamRefreshIntervalMs)再批量写一次。
        // trailing-edge：每次 token 重新计时；token 间隔 > interval 时自然 fire。
        private System.Windows.Threading.DispatcherTimer _thinkingFlushTimer;

        // ── Rebuild 前后保存/恢复选区 ──
        // Rebuild 整体替换可视树(Child=root)，旧 RichTextBox/TextBox 被丢弃，正在进行的
        // 鼠标选区随之丢失。定稿消息内容恒定、宽度变化只改排版不改文本结构，选中文本在新
        // 文档中必然存在 → 在 Rebuild 入口捕获旧选区，重建后按全文匹配恢复。仅当存在选区
        // 时才走这套逻辑；全程 try/catch，失败则退化为现状(不恢复，无回归)。
        private struct SelCapture
        {
            public string FullText;      // 控件全文，重建后定位对应控件
            public string SelectedText;   // 选中文本，RichTextBox 恢复后校验
            public int Start;             // RichTextBox=sel.Start 的 symbol offset；TextBox=SelectionStart
            public int End;               // RichTextBox=sel.End 的 symbol offset；TextBox 不用
            public int Length;            // TextBox=SelectionLength；RichTextBox 不用
            public bool IsRich;
        }
        private List<SelCapture> _pendingSelections;

        public ChatMessageView()
        {
            Background = Brushes.Transparent;
            Padding = new Thickness(0);
            Margin = new Thickness(0, 0, 0, 4);
            DataContextChanged += OnDataContextChanged;
            SizeChanged += OnSizeChanged;
            // 脱离可视树即停 80ms 宽度防抖 timer：虚拟化 Recycling 容器回收（或重父容器）
            // 后陈旧 Tick 会对复用后的容器做无意义 Rebuild——复用换 DataContext 本就触发
            // Rebuild，这里只防时序脏窗口，不改行为。
            Unloaded += (_, __) => _widthReflowTimer?.Stop();
            // 吞掉消息内容子树内发起的 BringIntoView（机制见 OnMessageContentBringIntoView）。
            AddHandler(RequestBringIntoViewEvent,
                new RequestBringIntoViewEventHandler(OnMessageContentBringIntoView));
        }

        // 消息内容发起的 BringIntoView 一律吞掉：任意可聚焦元素获键盘焦点时
        // FrameworkElement.OnGotFocus 都会 BringIntoView()（不只文本编辑器）；定稿消息是
        // "RichTextBox 正文 + BlockUIContainer 内嵌代码卡 TextBox"的双编辑器嵌套，内层
        // ScrollViewer 竖向 Disabled 滚不动，把请求连同错位坐标的"幻影矩形"经 LayoutUpdated
        // 异步重新上冒，外层消息列表为它补滚 → 点击 code 卡/正文文字页面跳动（2026-10-07
        // 查因实证：贴底聚焦代码卡 dV=-5.1px、缩放 1.25 下 dV=-89.6px、聚焦视口外 RTB
        // dV=-68.8px、工具卡 dV=+189.9px，驱动 tools/dev/codejump-check.cs）。点击处必然
        // 可见，消息内只读展示区没有"滚我进视口"的合法场景；列表级 ScrollIntoView 在
        // ListBoxItem 层（本控件之上）发起，路由不经此处，不受影响。指向消息根自身的
        // 请求放行（保留未来"定位到这条消息"类功能）。
        private void OnMessageContentBringIntoView(object sender, RequestBringIntoViewEventArgs e)
        {
            if (ReferenceEquals(e.TargetObject, this)) return;
            e.Handled = true;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            // ── 视觉树缓存（2026-10-08 终版架构：滚动零变化）──
            // 回收离屏（旧 VM 非空）：把完整渲染树摘下缓存进旧 VM——滚回时原样挂回，
            // 同一棵树永无样式变化；全量构建成本只付一次。缓存属主约束见 VM 注释。
            if (e.OldValue is ChatMessageViewModel oldVm && oldVm.CachedChild == null && Child != null)
            {
                oldVm.CachedChild = Child;
                Child = null;
            }
            // 绑定新 VM：命中缓存 → 直接复原（跳过 Rebuild，~10ms 级、零变化）；
            // 未命中（首次实现/缓存被 LRU 淘汰）→ 全量构建（后台 PrefetchOne 通常已追前建好）。
            if (e.NewValue is ChatMessageViewModel cachedVm && cachedVm.CachedChild != null)
            {
                if (_vm != null)
                    _vm.PropertyChanged -= OnViewModelPropertyChanged;
                _vm = cachedVm;
                _vm.PropertyChanged += OnViewModelPropertyChanged;
                var cached = cachedVm.CachedChild;
                cachedVm.CachedChild = null;   // 单一属主：树回到容器上
                CompactRealize = false;        // 升级机制已退役，恒全量
                _lastLayoutWidth = ActualWidth > 0 ? ActualWidth : 420;
                _builtWithoutWidth = false;
                Child = cached;
                return;
            }

            if (_vm != null)
                _vm.PropertyChanged -= OnViewModelPropertyChanged;

            // Recycling 容器复用换 DataContext（虚拟化，2026-10-08）：非虚拟化时代
            // "一个 view 终生只服务一条消息"的假设被打破——Rebuild 只清九个增量字典，
            // 以下状态任何路径都不清/只在 SetStreamingMode(false) 清，跨消息复用会
            // 滞留陈旧条目；更严重的是 _streamingMarkdown 的结构指纹（块数+末块引用）
            // 不含 VM 身份，两消息同为"零块流式"期会判同构，旧消息的增量渲染器被拿去
            // 渲染新消息（Update 增长分支只追加不校验前缀）→ 两条消息内容拼接错乱
            // （评审A-2）。VM 真身变更时整体复位，再走 Rebuild 全量重建。
            if (!ReferenceEquals(e.OldValue, e.NewValue))
            {
                // 升级机制退役（2026-10-08 终版，用户硬性要求滚动零变化）：实现一律
                // 全量渲染（CompactRealize 恒 false，轻量/摘要路径转休眠死代码）；
                // 滚动流畅与零变化由"视觉树缓存 + 空闲预建"承担（见上与本类注释）。
                CompactRealize = false;
                _streamingActive = false;
                _streamingMarkdown = null;
                _streamingBodyPanel = null;
                _streamingRenderedBlocks.Clear();
                _typingDotsHost = null;
                _renderedBlockCount = 0;
                _renderedLastBlock = null;
                _subAgentChildPanels.Clear();
                _subAgentSummaryBlocks.Clear();
                _subAgentCtx.Clear();
                _subAgentChildRows.Clear();
                _subAgentLiveSlots.Clear();
                _subAgentLastLine.Clear();
                _toolStatsSetters.Clear();
                _thinkingTitleSetters.Clear();
            }

            _vm = e.NewValue as ChatMessageViewModel;
            if (_vm != null)
                _vm.PropertyChanged += OnViewModelPropertyChanged;

            Rebuild();
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // 白名单(2026-10-01)：仅这三个属性语义上需要整树重建——
            //   Message     = Touch() 的强制重建信号（流式首帧/定稿/宿主批量刷新）
            //   IsStreaming = 流式↔定稿切换（增量渲染器↔FlowDocument 的构建路径切换）
            //   Appearance  = 换肤
            // 其余属性名（如诊断计数）直接忽略，防一次语义变化触发多次重建。
            if (e.PropertyName == nameof(ChatMessageViewModel.Message)
                || e.PropertyName == nameof(ChatMessageViewModel.Appearance))
                Rebuild();
            else if (e.PropertyName == nameof(ChatMessageViewModel.IsStreaming))
            {
                // 流式定稿 = 用户正在看的答案收尾：立即全量渲染（退出轻量实现态），
                // 不等空闲升级 timer。
                if (!_vm.IsStreaming) CompactRealize = false;
                Rebuild();
            }
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            // 高度记忆（2026-10-08 滚动线性修复）：全量渲染（非轻量/非骨架/非流式）
            // 稳定后的实测高度记回 VM，供轻量壳预留等高盒子。必须在本方法任何
            // early-return 之前——高度变化常以 HeightChanged-only 事件到达。
            if (!_builtWithoutWidth && !CompactRealize && _vm != null && !_vm.IsStreaming
                && ActualWidth > 1 && ActualHeight > 1)
            {
                _vm.KnownFullHeight = ActualHeight;
                _vm.KnownFullWidth = ActualWidth;
            }

            // 骨架恢复（十七轮根因修复）：优先于宽度相似守卫——上次 Rebuild 建的是空壳
            //（骨架优先），兜底宽 420 与面板窄态实际宽（≈420-422）高度接近，原顺序下
            // `<=1` 守卫会把唯一一次补建事件吃掉，空壳永固（会话切换@窄宽白屏根因）。
            if (_builtWithoutWidth && ActualWidth > 0)
            {
                Rebuild();
                return;
            }
            if (!e.WidthChanged || Math.Abs(e.NewSize.Width - _lastLayoutWidth) <= 1)
                return;
            // 改宽重建（2026-10-08 拖窗/最大化卡顿修复）：无回收架构下全部条目在树，
            // 各自防抖后同时重建 = 2-4s 冻结。有宿主时统一入宿主中央队列分批消费
            //（视口优先 + 锚定）；detached/测试无宿主回退自身 80ms 防抖。
            DependencyObject walk = this;
            ChatHostControl host = null;
            while (walk != null && (walk = VisualTreeHelper.GetParent(walk)) != null)
                if (walk is ChatHostControl h) { host = h; break; }
            if (host != null && _vm != null)
            {
                host.EnqueueWidthReflow(_vm);
                return;
            }
            // 交互式拖窗改宽：trailing 防抖。此前每帧立即 Rebuild，把整条消息（含 FlowDocument
            // 全文重解析+表格逐格测宽）在拖拽全程一遍遍重做；且与宿主 60ms 批量 Touch 双路径
            // 叠加成每条 3 次重建。现停手 80ms 后统一重建一次；宿主 Touch 先到则以宽度守卫跳过。
            if (_widthReflowTimer == null)
            {
                _widthReflowTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(80)
                };
                _widthReflowTimer.Tick += (s, _) =>
                {
                    _widthReflowTimer.Stop();
                    double contentWidth = Math.Max(200, ActualWidth > 0 ? ActualWidth : 420);
                    if (Math.Abs(contentWidth - _lastLayoutWidth) > 1)
                        Rebuild();
                };
            }
            _widthReflowTimer.Stop();
            _widthReflowTimer.Start();
        }

        private void Rebuild()
        {
            if (_isRebuilding)
                return;

            _isRebuilding = true;
            _diagRebuildCount++;   // 诊断：统计 Rebuild(整树重建)频率
            // 慢构建观测（2026-10-08 微卡顿定位）：单次重建 >50ms 记一条（低噪声），
            // 供 --memprobe/现场日志归因"滚动实现成本 vs 升级成本 vs 布局"。
            var _diagSw = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                CaptureSelections();
                if (_vm == null)
                {
                    Child = null;
                    return;
                }

                var msg = _vm.Message;
                var cfg = _vm.Appearance ?? new ChatAppearanceSettings();
                double contentWidth = Math.Max(200, ActualWidth > 0 ? ActualWidth : 420);
                bool widthChanged = Math.Abs(contentWidth - _lastLayoutWidth) > 1;
                _lastLayoutWidth = contentWidth;
                _builtWithoutWidth = ActualWidth <= 0;

                // 高度记忆（2026-10-08 滚动线性修复）：轻量壳按全量实测高度预留等高
                // 盒子（同宽度才有效）——重访滚动布局零变化、升级换脸不推动周边内容；
                // 全量渲染回归自然高度（Height=NaN，实测高度由 OnSizeChanged 记回 VM）。
                if (CompactStubsActive && _vm.KnownFullHeight.HasValue
                    && Math.Abs(_vm.KnownFullWidth - contentWidth) <= 1)
                    Height = _vm.KnownFullHeight.Value;
                else
                    Height = double.NaN;

                // 弹性化：重建即按当前宽成型，旧重设器全部失效；_lastRefitWidth 置 -1
                // 让首次布局后按 RTB 实测宽校正一次（构建基准=视图宽，比 RTB 真宽大
                // 气泡内衬，数值诊断 2026-10-08）
                _widthRefitters.Clear();
                _tableDocs.Clear();
                _lastRefitWidth = -1;

                // 每次重建都重建可视树，旧的 thinking/tool TextBox 引用失效，必须清空缓存。
                _thinkingTextBoxes.Clear();
                _toolResultTextBoxes.Clear();
                _toolGroupPanels.Clear();
                _toolTitleSetters.Clear();
                _toolSubResultBoxes.Clear();
                _toolSubStatusSetters.Clear();
                _blockExpanders.Clear();
                _thinkingPreviewSlots.Clear();
                _blockRunningSetters.Clear();
                _typingDotsHost = null;

                // 流式期间若已结束(定稿)，清掉增量渲染器，改用全量 markdown 渲染。
                if (_streamingActive && !_vm.IsStreaming)
                {
                    _streamingActive = false;
                    _streamingMarkdown = null;
                }
                else if (_streamingActive)
                {
                    if (widthChanged)
                        _streamingMarkdown = null;
                    // 仍在流式中：检测结构是否变化(块数/最后一块引用)。
                    // 结构变化(新增 thinking/tool 卡片、thinking→text 切换)会让已定稿块边界移动，
                    // 增量渲染器的缓存不再有效 → 必须丢弃重建，否则正文会错乱/留白。
                    int curCount = msg.Timeline?.Count ?? 0;
                    TimelineBlock curLast = curCount > 0 ? msg.Timeline[curCount - 1] : null;
                    if (curCount != _renderedBlockCount || !ReferenceEquals(curLast, _renderedLastBlock))
                    {
                        _streamingMarkdown = null;  // BuildTextContent 会按当前文本重建
                    }
                }

                if (msg.Role == MessageRole.System)
                {
                    // 断流治理批次 C 修复:sys 消息默认纯文本渲染(不解析 markdown),错误卡片的
                    // winagent-resume:// 继续链接会显示为原始文本不可点击。含 markdown 链接语法的
                    // sys 消息改走轻量 markdown 渲染(带 OpenLink→ChatPane LinkClicked 拦截),
                    // 其余 sys 消息保持纯文本零行为变化。样式维持居中。
                    if (MarkdownFlowDocumentBuilder.HasMarkdownLinks(msg.RawMarkdown))
                    {
                        var linkHost = new StackPanel
                        {
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(20, 4, 20, 4),
                            MaxWidth = Math.Max(120, contentWidth - 40)
                        };
                        var linkHostRefit = linkHost;   // 弹性化：sys 卡上限跟随
                        _widthRefitters.Add(w => linkHostRefit.MaxWidth = Math.Max(120, w - 40));
                        foreach (var el in MarkdownFlowDocumentBuilder.BuildLightweightElements(
                            msg.RawMarkdown ?? string.Empty, _vm?.OpenLink, cfg.EmojiBrush, cfg.ShowEmoji, cfg,
                            Math.Max(120, contentWidth - 40)))
                        {
                            linkHost.Children.Add(el);
                        }
                        Child = linkHost;
                        return;
                    }
                    var systemText = CreateReadOnlyTextBox(msg.RawMarkdown ?? string.Empty, cfg.MetaBrush, null);
                    systemText.HorizontalAlignment = HorizontalAlignment.Center;
                    systemText.Margin = new Thickness(20, 4, 20, 4);
                    Child = systemText;
                    return;
                }

                bool isUser = msg.IsUser;
                bool rightAlign = isUser ? cfg.UserMessageRight : cfg.AiMessageRight;
                bool showHeader = cfg.ShowMessageHeader;
                // 外层定位容器：靠右时用 Star+Auto 两列把内容【物理推到右侧】，
                // 彻底绕开 HorizontalAlignment=Right 在嵌套容器里被吞掉的陷阱；
                // 靠左时单列 Stretch，维持原有满宽布局。
                var root = new Grid { Width = contentWidth };
                _widthRefitters.Add(w => root.Width = Math.Max(1, w));   // 弹性化：根宽跟随
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (showHeader)
                    root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (rightAlign)
                {
                    root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                }

                // ── 头部行：头像 + 时间戳（+ hover 复制）──
                if (showHeader)
                {
                    var metaRow = new Grid
                    {
                        Background = Brushes.Transparent,
                        Margin = new Thickness(0, 0, 0, 4)
                    };
                    var avatar = CreateAvatar(msg);
                    var metaText = new TextBlock
                    {
                        Text = FormatTimestamp(msg.Timestamp),
                        Foreground = cfg.MetaBrush,
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var copyButton = CreateCopyButton("Copy", () => CopyMessage(msg), cfg);
                    copyButton.Visibility = Visibility.Hidden;

                    if (rightAlign)
                    {
                        // 紧凑右对齐：[copy] [time] [avatar]，贴右列
                        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        copyButton.Margin = new Thickness(0, 0, 8, 0);
                        Grid.SetColumn(copyButton, 0);
                        metaRow.Children.Add(copyButton);

                        metaText.Margin = new Thickness(0, 0, 8, 0);
                        Grid.SetColumn(metaText, 1);
                        metaRow.Children.Add(metaText);

                        Grid.SetColumn(avatar, 2);
                        metaRow.Children.Add(avatar);

                        Grid.SetRow(metaRow, 0);
                        Grid.SetColumn(metaRow, 1); // 放右列
                    }
                    else
                    {
                        // 左对齐（默认）：[avatar] [time ……(Star)] [copy]，撑满整行
                        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        avatar.Margin = new Thickness(0, 0, 8, 0);
                        Grid.SetColumn(avatar, 0);
                        metaRow.Children.Add(avatar);

                        metaText.Margin = new Thickness(0, 0, 2, 0);
                        Grid.SetColumn(metaText, 1);
                        metaRow.Children.Add(metaText);

                        copyButton.Margin = new Thickness(8, 0, 0, 0);
                        Grid.SetColumn(copyButton, 2);
                        metaRow.Children.Add(copyButton);

                        Grid.SetRow(metaRow, 0);
                        Grid.SetColumnSpan(metaRow, root.ColumnDefinitions.Count > 0 ? root.ColumnDefinitions.Count : 1);
                    }

                    metaRow.MouseEnter += (_, __) => copyButton.Visibility = Visibility.Visible;
                    metaRow.MouseLeave += (_, __) => copyButton.Visibility = Visibility.Hidden;
                    root.Children.Add(metaRow);
                }

                var bubble = new Border
                {
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(0),
                    Padding = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };

                // 背景：优先用用户配置的填充色，空则回退到预设背景色（向后兼容）。
                Brush defaultBubbleBg = msg.Role == MessageRole.User ? cfg.UserBubbleBrush : cfg.AssistantBubbleBrush;
                Brush cardBackground = isUser
                    ? (cfg.UserBubbleFillBrush ?? defaultBubbleBg)
                    : (cfg.AiBubbleFillBrush ?? defaultBubbleBg);
                // 框线颜色/粗细/圆角：用户与 AI 气泡分开配置。
                Brush cardBorderBrush = isUser ? cfg.UserBubbleBorderBrush : cfg.AiBubbleBorderBrush;
                int cardBorderWidth = isUser ? cfg.UserBubbleBorderWidth : cfg.AiBubbleBorderWidth;
                int cardCornerRadius = isUser ? cfg.UserBubbleCornerRadius : cfg.AiBubbleCornerRadius;
                // 靠右 → 气泡最大约 82% 宽；靠左 → 撑满面板。
                double maxBubble = rightAlign ? contentWidth * 0.90 : double.PositiveInfinity;   // 2026-11-05 用户裁定：右对齐气泡帽 82%→90%
                bool bubbleRight = rightAlign;   // 弹性化：右对齐气泡上限跟随（闭包捕获）
                var cardPadding = GetMessageCardPadding(showHeader);

                var body = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    HorizontalAlignment = rightAlign
                        ? HorizontalAlignment.Left
                        : HorizontalAlignment.Stretch
                };
                // Markdown/table layout must use the card's inner content box:
                // outer message width minus bubble padding and borders.
                double bodyWidth = CalculateMessageBodyWidth(contentWidth, rightAlign, showHeader, cardBorderWidth);
                if (_builtWithoutWidth)
                {
                    // 骨架优先（2026-10-01）：首次构建时 ActualWidth 尚为 0（contentWidth=兜底 420），
                    // 历史加载曾全量建 FlowDocument/表格测宽一遍、布局出真实宽度后再整树重建一遍——
                    // 最贵环节白做两遍。宽度未知时只建壳；OnSizeChanged 对 _builtWithoutWidth 的
                    // 立即补建会用真实宽度一次成型。流式增量通道与结构指纹也不在骨架上注册：
                    // 补建走完整路径，期间到达的流式增量按结构不匹配回退 Touch 重建（同样安全）。
                }
                else
                {
                    BuildMessageBody(body, msg, cfg, bodyWidth, rightAlign && isUser);
                }
                bubble.Child = body;

                // 流式期间保留 body StackPanel 与已渲染块列表，结构变化时只追加新块(不全量 Rebuild)。
                if (_streamingActive && !_builtWithoutWidth)
                {
                    _streamingBodyPanel = body;
                    _streamingRenderedBlocks.Clear();
                    if (msg.Timeline != null)
                        _streamingRenderedBlocks.AddRange(msg.Timeline);
                }

                // 记录本次渲染的结构指纹，供流式增量判断结构是否变化。
                if (!_builtWithoutWidth)
                {
                    if (msg.Timeline != null && msg.Timeline.Count > 0)
                    {
                        _renderedBlockCount = msg.Timeline.Count;
                        _renderedLastBlock = msg.Timeline[msg.Timeline.Count - 1];
                    }
                    else
                    {
                        _renderedBlockCount = 0;
                        _renderedLastBlock = null;
                    }
                }

                var card = new Border
                {
                    Background = cardBackground,
                    BorderBrush = cardBorderBrush,
                    BorderThickness = new Thickness(cardBorderWidth),
                    CornerRadius = new CornerRadius(cardCornerRadius),
                    Padding = cardPadding,
                    // 靠右时由外层两列 Grid 物理定位，这里不再用 Right；
                    // 靠左时 Stretch 撑满。
                    HorizontalAlignment = rightAlign
                        ? HorizontalAlignment.Left
                        : HorizontalAlignment.Stretch,
                    MaxWidth = maxBubble,
                    Child = bubble
                };
                if (bubbleRight)
                    _widthRefitters.Add(w => card.MaxWidth = Math.Max(120, w * 0.90));   // 弹性化

                if (showHeader)
                {
                    Grid.SetRow(card, 1);
                    if (rightAlign)
                        Grid.SetColumn(card, 1); // 放右列
                    else
                        Grid.SetColumnSpan(card, root.ColumnDefinitions.Count > 0 ? root.ColumnDefinitions.Count : 1);
                    root.Children.Add(card);
                }
                else
                {
                    // 头部隐藏：不再显示浮动复制按钮。
                    Grid.SetRow(card, 0);
                    if (rightAlign)
                        Grid.SetColumn(card, 1); // 放右列
                    else
                        Grid.SetColumnSpan(card, root.ColumnDefinitions.Count > 0 ? root.ColumnDefinitions.Count : 1);
                    root.Children.Add(card);
                }

                Child = root;
            }
            finally
            {
                try { RestoreSelections(); }
                catch (Exception ex) { AppLogger.Warn($"RestoreSelections failed: {ex.Message}"); }
                _isRebuilding = false;
                _diagSw.Stop();
                if (_diagSw.ElapsedMilliseconds > 50)
                {
                    System.Threading.Interlocked.Increment(ref GuiTestSlowRebuildCount);
                    var diagMsg = _vm?.Message;
                    int diagProc = 0, diagText = 0;
                    if (diagMsg?.Timeline != null)
                        foreach (var b in diagMsg.Timeline)
                        {
                            if (b == null) continue;
                            if (b.Type == TimelineBlockType.Tool || b.Type == TimelineBlockType.Thinking) diagProc++;
                            else if (b.Type == TimelineBlockType.Text) diagText++;
                        }
                    AppLogger.Info($"[Render] slow-rebuild ms={_diagSw.ElapsedMilliseconds} compact={CompactRealize} summary={(CompactStubsActive && diagProc > CompactSummaryMin)} role={diagMsg?.Role} textLen={diagMsg?.RawMarkdown?.Length ?? 0} blocks={diagMsg?.Timeline?.Count ?? 0} proc={diagProc} text={diagText}");
                }
                // 自愈重试（十七轮）：骨架态（ActualWidth==0 时只建了空壳）在布局完成后
                // 主动补建——不依赖 OnSizeChanged 事件是否存活/是否被重入丢弃。
                if (_builtWithoutWidth)
                {
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, (Action)(() =>
                    {
                        if (_builtWithoutWidth && ActualWidth > 0)
                            Rebuild();
                    }));
                }
            }
        }

        private void BuildMessageBody(Panel body, MessageItem msg, ChatAppearanceSettings cfg, double contentWidth, bool preferNaturalWidth)
        {
            bool decorateAiMainText = msg.Role == MessageRole.Assistant;
            // 折叠展开标准机制（2026-11-04）：探针态重置 + 单 text 块闸计算（非流式 + 唯一非空白
            // text 块超阈值才可折叠——多 text 块状态机复杂化无收益，方案裁定 0.12）。
            _attachmentRows.Clear();
            _attachmentToggles.Clear();
            _attachmentStates.Clear();
            GuiTestFoldInfo = "none";
            _singleFoldableText = null;
            if (!_vm.IsStreaming && msg.IsUser && msg.Timeline != null)
            {
                TimelineBlock only = null;
                int textCount = 0;
                foreach (var b in msg.Timeline)
                {
                    if (b == null || b.Type != TimelineBlockType.Text || string.IsNullOrWhiteSpace(b.TextContent)) continue;
                    textCount++; only = b;
                }
                if (textCount == 1 && ExceedsFoldThreshold(only.TextContent))
                    _singleFoldableText = only;
            }
            if (msg.Timeline != null && msg.Timeline.Count > 0)
            {
                // 流式态：只有"最后一个 TextBlock"用 SMR 增量渲染；前面的 TextBlock 已定稿，
                // 用轻量渲染(BuildLightweightElements)。避免多 TextBlock 共享单字段 _streamingMarkdown
                // 导致 body.Add 同一个 _host 抛异常、Rebuild 中断、后续 block(含最终正文)丢失。
                TimelineBlock streamingTextBlock = null;
                if (_vm.IsStreaming)
                {
                    for (int i = msg.Timeline.Count - 1; i >= 0; i--)
                        if (msg.Timeline[i].Type == TimelineBlockType.Text) { streamingTextBlock = msg.Timeline[i]; break; }
                }

                // ── 工作过程折叠块（ZCode 式，2026-10-04）──
                // 定稿/回放：本轮动过工具时，最终回答之前的全部过程块（思考卡/工具卡/中间文字，
                // 含最后一轮发生在末次工具调用之后的思考）整段折进一个"已工作 X · N 个工具"
                // 折叠头（默认折叠，点开恢复原样卡片流），其后只剩轮末最终回答正常显示。
                // 流式过程不折叠——实时进度照旧可见，定稿时一次性收拢。
                if (!_vm.IsStreaming && cfg.CollapseWorkProcess && msg.Role == MessageRole.Assistant)
                {
                    int lastToolIdx = -1, lastTextIdx = -1;
                    for (int i = msg.Timeline.Count - 1; i >= 0; i--)
                    {
                        var b = msg.Timeline[i];
                        if (b == null) continue;
                        // 末个 Text 块按"非空白"判定：病态时间线的收尾空白文本块不算最终回答，
                        // 否则真正的最终文本会被误折进折叠块。
                        if (lastToolIdx < 0 && b.Type == TimelineBlockType.Tool) lastToolIdx = i;
                        if (lastTextIdx < 0 && b.Type == TimelineBlockType.Text
                            && !string.IsNullOrWhiteSpace(b.TextContent)) lastTextIdx = i;
                        if (lastToolIdx >= 0 && lastTextIdx >= 0) break;
                    }
                    if (lastToolIdx >= 0)
                    {
                        // 折叠终点 = 最终回答前一块；无轮末文本（异常/取消轮收在工具上）则全折。
                        int foldEndIdx = lastToolIdx;
                        if (lastTextIdx > lastToolIdx) foldEndIdx = Math.Max(lastToolIdx, lastTextIdx - 1);
                        BuildWorkFoldedBody(body, msg, cfg, contentWidth, preferNaturalWidth, decorateAiMainText, foldEndIdx);
                        return;
                    }
                }

                // 轻量摘要态（2026-10-08 微卡顿修复）：重 item 的轻量壳不再逐张建卡壳
                //（34 卡实测 61ms+，滚轮节奏下成串实现即微卡顿）——过程块（thinking/tool）
                // 超过 CompactSummaryMin 时整段换一行摘要（复用 CreatePlainCollapsibleLine，
                // 点开=自我升级全量），文本/todo 块照常轻量渲染（截断规则同前）。
                // 高度记忆（KnownFullHeight）保证等高盒子，滚动布局零变化。
                if (CompactStubsActive && CountProcessBlocks(msg) > CompactSummaryMin)
                {
                    int procCount = CountProcessBlocks(msg);
                    body.Children.Add(CreatePlainCollapsibleLine(
                        $"已工作 · {procCount} 个步骤（停稳后展开）",
                        false, cfg, new System.Windows.Controls.TextBlock(),
                        expanded =>
                        {
                            if (expanded)
                                Dispatcher.BeginInvoke(new Action(SelfUpgradeFromCompact),
                                    System.Windows.Threading.DispatcherPriority.Background);
                        }));
                    bool summaryPrevIsCard = true;
                    for (int i = 0; i < msg.Timeline.Count; i++)
                    {
                        var b = msg.Timeline[i];
                        if (b == null) continue;
                        if (b.Type == TimelineBlockType.Tool || b.Type == TimelineBlockType.Thinking)
                            continue;   // 过程块已被摘要行替代
                        AppendTimelineBlock(body, msg, b, cfg, contentWidth, preferNaturalWidth,
                            decorateAiMainText, i == 0, streamingTextBlock, ref summaryPrevIsCard);
                    }
                    return;
                }

                // 上一块类型，用于决定块间间距：卡片↔文字 用 CardTextGap，卡片↔卡片 用 CardGap。
                bool prevIsCard = false;
                for (int i = 0; i < msg.Timeline.Count; i++)
                    AppendTimelineBlock(body, msg, msg.Timeline[i], cfg, contentWidth, preferNaturalWidth,
                        decorateAiMainText, i == 0, streamingTextBlock, ref prevIsCard);
                return;
            }

            // 无 Timeline 的单一正文（user 消息 / legacy 回放 assistant）：
            // 附件行（折叠展开标准机制 2026-11-04）逐附件一行（点击弹预览浮层）；
            // 带 Attachments 时正文剥离 📎/🖼/⚡ 摘要行（仅渲染层防重复，落库不动——方案裁定 0.10）；
            // 正文超阈值走长消息折叠（BuildFoldableTextContent）。
            string effectiveText = msg.RawMarkdown ?? string.Empty;
            if (msg.Attachments != null && msg.Attachments.Count > 0)
            {
                foreach (var att in msg.Attachments)
                {
                    var row = BuildAttachmentRow(att, msg, cfg);
                    _attachmentRows.Add(row);
                    body.Children.Add(row);
                }
                effectiveText = StripAttachmentSummaryLines(effectiveText);
            }
            if (effectiveText.Length > 0 || _attachmentRows.Count == 0)
                body.Children.Add(BuildFoldableTextContent(effectiveText, _vm.IsStreaming, cfg, contentWidth, preferNaturalWidth, decorateAiMainText, msg));
        }

        /// <summary>渲染单个时间线块到目标面板（主循环 / 工作过程折叠块内部 / 折叠块尾部三处共用）。
        /// isFirstChild=本面板无前驱渲染块（首卡顶距 0）；prevIsCard 由调用方跨块维护。
        /// streamingTextBlock=流式态最后一个 Text 块（走 SMR 增量渲染；null=全部走定稿渲染）。</summary>
        private void AppendTimelineBlock(Panel target, MessageItem msg, TimelineBlock block, ChatAppearanceSettings cfg,
            double contentWidth, bool preferNaturalWidth, bool decorateAiMainText, bool isFirstChild,
            TimelineBlock streamingTextBlock, ref bool prevIsCard)
        {
            switch (block.Type)
            {
                case TimelineBlockType.Text:
                    {
                        bool useStream = ReferenceEquals(block, streamingTextBlock);
                        // 纯空白文本块(模型在思考卡/工具卡之间输出的换行)直接跳过：
                        // 流式时空白经 SMR 产出 0 个元素、块 0 高，却仍占自己的 8px 顶边距、
                        // 并把后张卡片撑成"卡→空块+空块→卡"双倍间距；定稿/历史重载走
                        // RichTextBox，空 FlowDocument 还保留一行光标高度，空隙更大。
                        // 不渲染、也不改 prevIsCard，前后卡片保持"卡↔卡"间距。
                        // 正在流式增长的末尾文本块(useStream)不跳过，避免破坏 SMR 宿主生命周期。
                        if (!useStream && string.IsNullOrWhiteSpace(block.TextContent))
                            break;
                        // 折叠展开标准机制（2026-11-04）：唯一正文 text 块超阈值走折叠包装
                        //（单 text 块闸 _singleFoldableText——BuildMessageBody 计算；流式直落原路）。
                        var textEl = ReferenceEquals(block, _singleFoldableText)
                            ? BuildFoldableTextContent(block.TextContent ?? string.Empty, useStream, cfg, contentWidth, preferNaturalWidth, decorateAiMainText, msg)
                            : BuildTextContent(block.TextContent ?? string.Empty, useStream, cfg, contentWidth, preferNaturalWidth, decorateAiMainText);
                        // 卡片→文字：给文字加顶部间距（文字本身默认无 margin）。
                        if (!isFirstChild && prevIsCard && textEl is FrameworkElement textFe)
                            textFe.Margin = new Thickness(0, cfg.CardTextGapPx, 0, 0);
                        target.Children.Add(textEl);
                        prevIsCard = false;
                    }
                    break;
                case TimelineBlockType.Thinking:
                    if (cfg.ShowThinkingCards)
                    {
                        // 文字→卡片 用 CardTextGap；卡片→卡片 用 CardGap；首块为 0。
                        int topGap = isFirstChild ? 0 : (prevIsCard ? cfg.CardGapPx : cfg.CardTextGapPx);
                        target.Children.Add(BuildThinkingBlock(block, cfg, topGap));
                        prevIsCard = true;
                    }
                    break;
                case TimelineBlockType.Tool:
                    if (cfg.ShowToolCards)
                    {
                        int topGap = isFirstChild ? 0 : (prevIsCard ? cfg.CardGapPx : cfg.CardTextGapPx);
                        target.Children.Add(BuildToolBlock(block, cfg, topGap));
                        prevIsCard = true;
                    }
                    break;
                case TimelineBlockType.Todo:
                    {
                        int topGap = isFirstChild ? 0 : (prevIsCard ? cfg.CardGapPx : cfg.CardTextGapPx);
                        target.Children.Add(BuildTodoBlock(block, cfg, topGap));
                        prevIsCard = true;
                    }
                    break;
                // Stats（轮统计行）2026-10-01 起不再渲染——统计只在输入框下方状态行
                // （悬停明细）展示；块型与持久化保留作数据源，此处静默跳过。
            }
        }

        /// <summary>定稿/回放的工作过程折叠布局：[0..foldEndIdx]（最终回答之前的全部过程块）
        /// 折进"已工作 X · N 个工具"折叠块，其后渲染轮末块（最终回答等）。Todo 块从折叠段抽出
        /// 放到折叠块之后——清单是跨轮状态卡，live 生成于流程中途而回放落位在轮末，抽出来保证
        /// 两条路径渲染一致。展开态记忆在 msg.WorkFoldExpanded，Rebuild（换肤/改宽）不丢，
        /// 回放重载恢复默认折叠。</summary>
        private void BuildWorkFoldedBody(Panel body, MessageItem msg, ChatAppearanceSettings cfg,
            double contentWidth, bool preferNaturalWidth, bool decorateAiMainText, int foldEndIdx)
        {
            var foldPanel = new StackPanel { Orientation = Orientation.Vertical };
            var deferredTodos = new List<TimelineBlock>();
            // 轻量实现态（2026-10-08 卡顿修复）：折叠段内部块全部跳过——数十卡 item 的
            // 折叠段构建实测数百 ms，VSP 成串实现时叠加成滚动尖峰。折叠态本就看不见
            // 内部块；todo 块照常抽出（数量少）。点击展开=自我升级，停滚分片升级兜底。
            if (!CompactStubsActive)
            {
                bool innerPrevIsCard = false;
                for (int i = 0; i <= foldEndIdx; i++)
                {
                    var block = msg.Timeline[i];
                    if (block == null) continue;
                    if (block.Type == TimelineBlockType.Todo) { deferredTodos.Add(block); continue; }
                    AppendTimelineBlock(foldPanel, msg, block, cfg, contentWidth, preferNaturalWidth,
                        decorateAiMainText, i == 0, null, ref innerPrevIsCard);
                }
            }
            else
            {
                for (int i = 0; i <= foldEndIdx; i++)
                {
                    var block = msg.Timeline[i];
                    if (block != null && block.Type == TimelineBlockType.Todo) deferredTodos.Add(block);
                }
            }

            // 耗时：时间线 stats 块的 DurationMs 求和（live 由 FinalizeTurnStats→AppendTurnStats
            // 注入，回放由 HistoryMessageBuilder 重建；旧会话/异常轮无 stats → 标题退化为"工作过程"）。
            long elapsedMs = -1;
            for (int i = 0; i < msg.Timeline.Count; i++)
            {
                var b = msg.Timeline[i];
                if (b != null && b.Type == TimelineBlockType.Stats && b.StatsMetrics != null)
                    elapsedMs = elapsedMs < 0 ? b.StatsMetrics.DurationMs : elapsedMs + b.StatsMetrics.DurationMs;
            }

            var fold = CreatePlainCollapsibleLine(
                BuildWorkFoldTitle(cfg, elapsedMs),
                CompactStubsActive ? false : (msg.WorkFoldExpanded ?? false),
                cfg,
                CompactStubsActive ? (UIElement)new System.Windows.Controls.TextBlock() : foldPanel,
                expanded =>
                {
                    msg.WorkFoldExpanded = expanded;
                    // 轻量壳被展开：自我升级为全量（记录意图，升级后按真实内容渲染）
                    if (expanded && CompactStubsActive)
                        Dispatcher.BeginInvoke(new Action(SelfUpgradeFromCompact), System.Windows.Threading.DispatcherPriority.Background);
                });
            body.Children.Add(fold);

            bool prevIsCard = true;   // 折叠行下面紧跟的块按"卡后"间距衔接
            for (int i = 0; i < deferredTodos.Count; i++)
                AppendTimelineBlock(body, msg, deferredTodos[i], cfg, contentWidth, preferNaturalWidth,
                    decorateAiMainText, false, null, ref prevIsCard);
            for (int i = foldEndIdx + 1; i < msg.Timeline.Count; i++)
            {
                var block = msg.Timeline[i];
                if (block == null) continue;
                AppendTimelineBlock(body, msg, block, cfg, contentWidth, preferNaturalWidth,
                    decorateAiMainText, false, null, ref prevIsCard);
            }
        }

        /// <summary>工作过程折叠的素文本行头（ZCode 式，与工具/思考卡完全区隔）：
        /// 一行灰色小字"▸ 已工作 X · N 个工具"，无胶囊底色/边框/字重，点行切换折叠；
        /// 展开内容直接挂原始块流（内部卡片自带样式，不再套外层卡框）。
        /// 切换时与 CreateCollapsibleBlock 同款：视口锚定 + 抑制尾随滚动，防贴底时跳屏。</summary>
        private UIElement CreatePlainCollapsibleLine(string title, bool isExpanded, ChatAppearanceSettings cfg,
            UIElement content, Action<bool> onToggle)
        {
            var host = new StackPanel { Orientation = Orientation.Vertical };
            bool expanded = isExpanded;

            var chevron = new TextBlock
            {
                Text = ">",   // 折叠态；展开态换 ∨（与工具卡头 ">" / "∨" 同一对字形）
                FontSize = 11,
                Foreground = cfg.MetaBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };
            var titleBlock = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                Foreground = cfg.MetaBrush,
                Text = title,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var headerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                // 透明底可命中（null 底不参与 hit-test），留少量内边距扩大点击区
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 0)
            };
            headerRow.Children.Add(titleBlock);
            headerRow.Children.Add(chevron);

            void SetExpanded(bool next)
            {
                if (expanded == next) return;
                if (next) StickyCollapseButton.CaptureExpandOffset();
                // 抑制主面板尾随滚动，让锚定逻辑生效（与 CreateCollapsibleBlock 同款）
                DependencyObject node = headerRow;
                while (node != null && !(node is ChatHostControl))
                    node = VisualTreeHelper.GetParent(node);
                (node as ChatHostControl)?.SuppressTailScrollOnce();

                var anchor = CaptureViewportAnchor(headerRow);
                expanded = next;
                onToggle?.Invoke(next);
                chevron.Text = expanded ? "\u2228" : ">";
                if (expanded)
                {
                    if (!host.Children.Contains(content))
                        host.Children.Add(content);
                }
                else
                    host.Children.Remove(content);

                if (anchor != null)
                    RestoreViewportAnchor(anchor);
            }

            headerRow.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SetExpanded(!expanded);
            };
            // 悬停微亮提示可点
            headerRow.MouseEnter += (_, __) => headerRow.Opacity = 0.75;
            headerRow.MouseLeave += (_, __) => headerRow.Opacity = 1.0;

            chevron.Text = expanded ? "\u2228" : ">";
            host.Children.Add(headerRow);
            if (content is FrameworkElement contentFe)
                contentFe.Margin = new Thickness(0, 4, 0, 0);   // 行与首个块之间的呼吸
            if (expanded)
                host.Children.Add(content);
            return host;
        }

        // ── 折叠展开标准机制（2026-11-04）：长消息折叠 + 附件行预览 ──

        /// <summary>长消息折叠判定：字符超 FoldTextThresholdChars 或行数超 FoldTextThresholdLines（任一命中）。</summary>
        internal static bool ExceedsFoldThreshold(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (text.Length > FoldTextThresholdChars) return true;
            int lines = 1, i = text.IndexOf('\n');
            while (i >= 0) { lines++; i = text.IndexOf('\n', i + 1); }
            return lines > FoldTextThresholdLines;
        }

        /// <summary>折叠态前缀：min(FoldPreviewChars, FoldPreviewLines 行) 先到先截（行边界取整）+ 省略标注。</summary>
        private static string BuildFoldPrefix(string text)
        {
            var normalized = text.Replace("\r\n", "\n");
            var lines = normalized.Split('\n');
            int chars = 0, line = 0;
            foreach (var l in lines)
            {
                if (line >= FoldPreviewLines || chars + l.Length + 1 > FoldPreviewChars) break;
                chars += l.Length + 1;
                line++;
            }
            if (chars >= normalized.Length) return text;
            return normalized.Substring(0, Math.Min(chars, normalized.Length)).TrimEnd() + "\n…";
        }

        /// <summary>长消息折叠容器（ZCode 形态，2026-11-04 用户裁定）：折叠态=正文开头片段（同正文
        /// 字体字号）+ 底部渐隐遮罩（透明→气泡底色）+ 悬浮居中「∨ 展开」小胶囊按钮；展开态=全量
        /// 正文 + 尾部「> 收起」小胶囊。展开态记忆 msg.LongTextExpanded（运行时，回放默认折叠）；
        /// 全量元素懒建（拖宽分批 Rebuild 零全量成本——2026-11-04 卡顿修复保持）；锚定/防跳屏同款。
        /// 流式/未超阈值直落原 BuildTextContent。</summary>
        private UIElement BuildFoldableTextContent(string text, bool isStreaming, ChatAppearanceSettings cfg,
            double contentWidth, bool preferNaturalWidth, bool decorateAiMainText, MessageItem msg)
        {
            // 2026-11-05 用户裁定：长消息折叠仅用户消息生效（AI 定稿/回放/legacy 全量显示）；
            // 引用块（附件）折叠不受此限。流式/未超阈值直落原路。
            if (isStreaming || msg == null || !msg.IsUser || !ExceedsFoldThreshold(text))
                return BuildTextContent(text, isStreaming, cfg, contentWidth, preferNaturalWidth, decorateAiMainText);

            bool wrapAiMainText = decorateAiMainText && ShouldWrapAiMainText(cfg);
            double innerWidth = wrapAiMainText
                ? Math.Max(120, contentWidth - GetAiMainTextHorizontalChrome(cfg))
                : contentWidth;

            // 折叠态片段：与正文同字体字号（观感连续，非"摘要行"）
            var prefixEl = new System.Windows.Controls.TextBlock
            {
                Text = BuildFoldPrefix(text),
                TextWrapping = TextWrapping.Wrap,
                Foreground = cfg.TextBrush,
                FontSize = 13.5,
                FontFamily = ChatFonts.Body,
                MaxWidth = Math.Max(120, innerWidth),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            FrameworkElement prefixWrap = MaybeWrapAiMainTextContent(prefixEl, cfg, wrapAiMainText) as FrameworkElement ?? prefixEl;

            bool expanded = msg.LongTextExpanded;
            int totalLines = 1;
            for (int i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) totalLines++;

            // 折叠态：Grid 三层（片段 / 渐隐遮罩 / 悬浮展开按钮居中）
            var expandBtn = MakeFoldPill("∨ 展开", cfg);
            var foldGrid = new Grid();
            foldGrid.Children.Add(prefixWrap);
            foldGrid.Children.Add(MakeFadeMask(cfg, msg, 44));
            foldGrid.Children.Add(expandBtn);

            // host 先建（EnsureFull 需挂载）；全量元素懒建（仅初始已展开或首次展开时构建）
            var host = new StackPanel();
            host.Children.Add(foldGrid);
            FrameworkElement fullEl = null;
            bool fullBuilt = false;
            var collapseBtn = MakeFoldPill("> 收起", cfg);
            collapseBtn.HorizontalAlignment = HorizontalAlignment.Left;
            collapseBtn.Margin = new Thickness(0, 6, 0, 0);
            FrameworkElement EnsureFull()
            {
                if (fullBuilt) return fullEl;
                fullBuilt = true;
                fullEl = BuildTextContent(text, false, cfg, contentWidth, preferNaturalWidth, decorateAiMainText) as FrameworkElement
                    ?? new StackPanel();
                host.Children.Add(fullEl);
                host.Children.Add(collapseBtn);
                return fullEl;
            }

            void Apply(bool next)
            {
                msg.LongTextExpanded = next;
                GuiTestFoldInfo = next ? "expanded" : "folded";
                foldGrid.Visibility = next ? Visibility.Collapsed : Visibility.Visible;
                if (next) EnsureFull().Visibility = Visibility.Visible;
                else if (fullEl != null)
                {
                    fullEl.Visibility = Visibility.Collapsed;
                    collapseBtn.Visibility = Visibility.Collapsed;
                }
            }

            void DoToggle()
            {
                if (expanded) StickyCollapseButton.CaptureExpandOffset();
                DependencyObject node = foldGrid;
                while (node != null && !(node is ChatHostControl))
                    node = VisualTreeHelper.GetParent(node);
                (node as ChatHostControl)?.SuppressTailScrollOnce();
                var anchor = CaptureViewportAnchor(foldGrid);
                Apply(!expanded);
                expanded = !expanded;
                if (anchor != null) RestoreViewportAnchor(anchor);
            }

            expandBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; DoToggle(); };
            collapseBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; DoToggle(); };
            GuiTestFoldToggle = DoToggle;   // 探针：与真实点击同一逻辑（双向切换）

            Apply(expanded);   // 初态（含探针口径；初态展开才建全量）
            return host;
        }

        /// <summary>底部渐隐遮罩（ZCode 形态：透明→气泡底色，盖在折叠片段尾部；不参与命中）。
        /// 渐变终点色与卡片区气泡底色同算式（长消息折叠/附件引用共用，2026-11-04）。</summary>
        private static Border MakeFadeMask(ChatAppearanceSettings cfg, MessageItem msg, double height)
        {
            Brush bubbleBg = msg != null && msg.IsUser
                ? (cfg.UserBubbleFillBrush ?? cfg.UserBubbleBrush)
                : (cfg.AiBubbleFillBrush ?? cfg.AssistantBubbleBrush);
            Color fadeTo = TryGetBrushColor(bubbleBg) ?? TryGetBrushColor(cfg.PanelBrush) ?? Colors.White;
            var fadeBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, fadeTo.R, fadeTo.G, fadeTo.B), 0),
                    new GradientStop(Color.FromArgb(0xCC, fadeTo.R, fadeTo.G, fadeTo.B), 0.55),
                    new GradientStop(fadeTo, 1),
                },
            };
            return new Border
            {
                Height = height,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = fadeBrush,
                IsHitTestVisible = false,
            };
        }

        /// <summary>折叠展开小胶囊按钮（ZCode 形态：半透明底+细边框圆角，居中悬浮在渐隐遮罩上/展开态尾部）。</summary>
        private static Border MakeFoldPill(string label, ChatAppearanceSettings cfg)
        {
            var tb = new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                Foreground = cfg.MetaBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var bg = cfg.MetaBrush.Clone();
            bg.Opacity = 0.10;
            var pill = new Border
            {
                Background = bg,
                BorderBrush = cfg.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 3, 12, 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand,
                Child = tb,
                Tag = label,
            };
            pill.MouseEnter += (s, e) => pill.Opacity = 0.75;
            pill.MouseLeave += (s, e) => pill.Opacity = 1.0;
            return pill;
        }

        /// <summary>取画刷主色（纯色刷直取；渐变刷取末档；其他 null）。</summary>
        private static Color? TryGetBrushColor(Brush b)
        {
            if (b is SolidColorBrush scb) return scb.Color;
            if (b is LinearGradientBrush lgb)
            {
                var last = lgb.GradientStops.Count > 0 ? lgb.GradientStops[lgb.GradientStops.Count - 1] : null;
                return last != null ? (Color?)last.Color : null;
            }
            return null;
        }

        // ── 附件预览正文缓存（2026-11-04 拖宽卡顿修复）：进程级 path+mtime→正文，Rebuild 已展开
        //    附件免每帧重读 32K 文件；文件变化（mtime 变）自动失效；粗容量闸 64 防无界增长。──
        private static readonly Dictionary<string, string> _attachmentPreviewCache = new Dictionary<string, string>();

        internal static string GetCachedAttachmentPreview(MessageAttachment a)
        {
            string body;
            try
            {
                ComposerAttachment ca = a.Kind == "image"
                    ? ComposerAttachment.Image(a.FilePath, a.Title)
                    : a.Kind == "skill"
                        ? ComposerAttachment.Skill(System.IO.Path.GetFileNameWithoutExtension(a.FilePath) ?? a.Title)
                        : ComposerAttachment.File(a.FilePath, a.Title);
                var path = a.FilePath ?? "";
                long stamp = 0;
                if (path.Length > 0 && a.Kind != "skill")
                {
                    try { var fi = new System.IO.FileInfo(path); stamp = fi.Exists ? fi.LastWriteTimeUtc.Ticks : -1; }
                    catch { }
                }
                var ck = path + "|" + a.Kind + "|" + stamp;
                lock (_attachmentPreviewCache)
                {
                    if (_attachmentPreviewCache.TryGetValue(ck, out body)) return body;
                }
                body = ChatInputPanel.BuildPreviewText(ca);
                lock (_attachmentPreviewCache)
                {
                    if (_attachmentPreviewCache.Count > 64) _attachmentPreviewCache.Clear();
                    _attachmentPreviewCache[ck] = body;
                }
                return body;
            }
            catch (Exception ex) { return "// 预览构造失败: " + ex.Message; }
        }

        /// <summary>附件行（折叠展开标准机制 2026-11-04）：**内联折叠行**——点击在气泡内展开内容面板
        ///（等宽只读+限高滚动，正文复用 ChatInputPanel.BuildPreviewText 三态），再点收起
        ///（2026-11-04 用户裁定：面板内展开收缩，非弹浮层）。展开态记忆 msg.ExpandedAttachments
        ///（key=FilePath/Title，运行时不落库）；锚定/防跳屏与长消息折叠同一套。</summary>
        private FrameworkElement BuildAttachmentRow(MessageAttachment a, MessageItem msg, ChatAppearanceSettings cfg)
        {
            var icon = a != null && a.Kind == "image" ? "🖼" : a != null && a.Kind == "skill" ? "⚡" : "📎";
            var title = icon + " " + (a != null ? a.Title ?? "" : "");
            string key = a != null ? (a.FilePath ?? a.Title ?? "") : "";
            bool expanded = msg.ExpandedAttachments != null && msg.ExpandedAttachments.Contains(key);

            var host = new StackPanel { Tag = title };

            // 标题行（引用块标签，小字灰）
            var titleRow = new TextBlock
            {
                Text = title,
                FontSize = 12,
                Foreground = cfg.MetaBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 640,
                Margin = new Thickness(0, 0, 0, 3),
            };
            host.Children.Add(titleRow);

            // 引用块填充色=用户消息气泡填充色（2026-11-04 用户裁定：折叠片段区与展开面板统一底色）
            Brush blockBg = cfg.UserBubbleFillBrush ?? cfg.UserBubbleBrush;

            // 内容面板（懒装配，2026-11-04 拖宽卡顿修复保持：全文 TextBox 仅展开时构建；
            // 正文走进程级缓存（mtime 失效），Rebuild 已展开态免重读）。
            Border content = null;
            bool contentBuilt = false;
            Border EnsureContent()
            {
                if (contentBuilt) return content;
                contentBuilt = true;
                content = new Border
                {
                    Background = blockBg,
                    BorderBrush = cfg.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 6, 8, 6),
                    Child = new System.Windows.Controls.TextBox
                    {
                        Text = GetCachedAttachmentPreview(a),
                        IsReadOnly = true,
                        IsReadOnlyCaretVisible = true,
                        FontFamily = new FontFamily("Consolas, Courier New"),
                        FontSize = 12,
                        Foreground = cfg.TextBrush,
                        TextWrapping = TextWrapping.Wrap,   // 全文完整展开（2026-11-05 用户裁定：不内置滚动条——由消息区滚动；长行换行不裁剪）
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(2),
                        BorderThickness = new Thickness(0),
                        Background = Brushes.Transparent,
                    },
                    Margin = new Thickness(0, 4, 0, 2),
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                host.Children.Add(content);
                return content;
            }

            // 折叠态：内容开头片段（等宽 4 行，2026-11-04 用户裁定；从缓存正文取——不点开也能
            // 瞄到引用了什么）+ 底部渐隐遮罩 + 悬浮「∨ 展开」胶囊（ZCode 形态）；外层卡片底=
            // 用户消息填充色（与展开面板统一）。
            var snippetEl = new System.Windows.Controls.TextBlock
            {
                Text = MakePreviewSnippet(GetCachedAttachmentPreview(a), 600, 4),
                FontFamily = new FontFamily("Consolas, Courier New"),
                FontSize = 12,
                Foreground = cfg.TextBrush,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Left,
                MaxWidth = 2000,   // 由气泡内宽约束（StackPanel 不裁 TextBlock——Wrap 宽随容器）
            };
            var expandBtn = MakeFoldPill("∨ 展开", cfg);
            var foldInner = new Grid { Cursor = Cursors.Hand };
            foldInner.Children.Add(snippetEl);
            foldInner.Children.Add(MakeFadeMask(cfg, msg, 44));
            foldInner.Children.Add(expandBtn);
            var foldGrid = new Border
            {
                Background = blockBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                Child = foldInner,
                Cursor = Cursors.Hand,
            };

            // 展开态尾部「> 收起」胶囊
            var collapseBtn = MakeFoldPill("> 收起", cfg);
            collapseBtn.HorizontalAlignment = HorizontalAlignment.Left;
            collapseBtn.VerticalAlignment = VerticalAlignment.Bottom;
            collapseBtn.Margin = new Thickness(0, 0, 0, 0);

            int probeIndex = _attachmentRows.Count;
            void Apply(bool next)
            {
                if (next)
                {
                    if (msg.ExpandedAttachments == null) msg.ExpandedAttachments = new HashSet<string>();
                    msg.ExpandedAttachments.Add(key);
                }
                else if (msg.ExpandedAttachments != null)
                    msg.ExpandedAttachments.Remove(key);
                foldGrid.Visibility = next ? Visibility.Collapsed : Visibility.Visible;
                if (next)
                {
                    EnsureContent().Visibility = Visibility.Visible;
                    if (collapseBtn.Parent == null) host.Children.Add(collapseBtn);
                    collapseBtn.Visibility = Visibility.Visible;
                }
                else
                {
                    if (content != null) content.Visibility = Visibility.Collapsed;
                    collapseBtn.Visibility = Visibility.Collapsed;
                }
                while (_attachmentStates.Count <= probeIndex) _attachmentStates.Add("folded");
                _attachmentStates[probeIndex] = next ? "expanded" : "folded";
            }

            void DoToggle()
            {
                if (expanded) StickyCollapseButton.CaptureExpandOffset();
                DependencyObject node = foldGrid;
                while (node != null && !(node is ChatHostControl))
                    node = VisualTreeHelper.GetParent(node);
                (node as ChatHostControl)?.SuppressTailScrollOnce();
                var anchor = CaptureViewportAnchor(foldGrid);
                Apply(!expanded);
                expanded = !expanded;
                if (anchor != null) RestoreViewportAnchor(anchor);
            }

            // 点折叠区任意处（片段/遮罩/胶囊）均可展开；展开态点「收起」胶囊收回
            foldGrid.MouseLeftButtonUp += (s, e) => { e.Handled = true; DoToggle(); };
            expandBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; DoToggle(); };
            collapseBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; DoToggle(); };
            while (_attachmentToggles.Count <= probeIndex) _attachmentToggles.Add(null);
            _attachmentToggles[probeIndex] = DoToggle;
            host.Children.Add(foldGrid);
            Apply(expanded);   // 初态（初始展开才构建全文面板）
            return host;
        }

        /// <summary>预览正文片段（折叠态露出开头；min(字符, 行) 先到先截，行边界取整）。</summary>
        internal static string MakePreviewSnippet(string body, int maxChars, int maxLines)
        {
            if (string.IsNullOrEmpty(body)) return "";
            var norm = body.Replace("\r\n", "\n");
            var lines = norm.Split('\n');
            int chars = 0, line = 0;
            foreach (var l in lines)
            {
                if (line >= maxLines || chars + l.Length + 1 > maxChars) break;
                chars += l.Length + 1;
                line++;
            }
            if (chars >= norm.Length) return norm;
            return norm.Substring(0, Math.Min(chars, norm.Length)).TrimEnd();
        }

        /// <summary>探针：附件行标题列表（图标+标题）。</summary>
        internal List<string> GuiTestAttachmentRows()
        {
            return _attachmentRows.Select(r => Convert.ToString(r.Tag)).ToList();
        }

        /// <summary>探针：逐附件行展开状态（folded|expanded）。</summary>
        internal List<string> GuiTestAttachmentStates()
        {
            return _attachmentStates.ToList();
        }

        /// <summary>探针：触发第 i 个附件行的内联展开/收起（与真实点击同逻辑）。返回切换后状态。</summary>
        internal string GuiTestToggleAttachment(int index)
        {
            if (index < 0 || index >= _attachmentToggles.Count || _attachmentToggles[index] == null) return "no-row";
            _attachmentToggles[index]();
            return index < _attachmentStates.Count ? _attachmentStates[index] : "?";
        }

        /// <summary>带附件消息的摘要行剥离（方案裁定 0.10）：从尾部剥掉连续的 📎/🖼/⚡ 摘要行与空行
        ///（ComposeDisplayText 拼在正文尾）；仅渲染层用，落库文本不动。无摘要行=原样返回。</summary>
        internal static string StripAttachmentSummaryLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var lines = text.Replace("\r\n", "\n").Split('\n');
            int end = lines.Length;
            while (end > 0)
            {
                var t = lines[end - 1].Trim();
                if (t.Length == 0
                    || t.StartsWith("📎", StringComparison.Ordinal)
                    || t.StartsWith("🖼", StringComparison.Ordinal)
                    || t.StartsWith("⚡", StringComparison.Ordinal))
                {
                    end--;
                    continue;
                }
                break;
            }
            if (end == lines.Length) return text;
            return string.Join("\n", lines, 0, end).TrimEnd();
        }

        
        /// <summary>"已工作 X 分 X 秒"折叠行标题（跟 UiCulture 出中英文；无耗时数据时
        /// 退化为"工作过程"）。箭头由 CreatePlainCollapsibleLine 拼在文字之后（">"折叠/"∨"展开）。</summary>
        private static string BuildWorkFoldTitle(ChatAppearanceSettings cfg, long elapsedMs)
        {
            bool zh = !string.IsNullOrWhiteSpace(cfg.UiCulture)
                && cfg.UiCulture.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            if (elapsedMs >= 0)
                return (zh ? "已工作 " : "Worked ") + FormatWorkElapsed(elapsedMs, zh);
            return zh ? "工作过程" : "Work process";
        }

        private static string FormatWorkElapsed(long ms, bool zh)
        {
            long totalSec = Math.Max(0, (long)Math.Round(ms / 1000.0));
            if (totalSec < 60) return zh ? totalSec + " 秒" : totalSec + "s";
            long min = totalSec / 60, sec = totalSec % 60;
            if (min < 60)
                return zh ? (sec > 0 ? min + " 分 " + sec + " 秒" : min + " 分钟")
                          : (sec > 0 ? min + "m " + sec + "s" : min + "m");
            long h = min / 60, m = min % 60;
            return zh ? (m > 0 ? h + " 小时 " + m + " 分" : h + " 小时")
                      : (m > 0 ? h + "h " + m + "m" : h + "h");
        }

        private static Thickness GetMessageCardPadding(bool showHeader)
        {
            return showHeader
                ? new Thickness(8, 10, 8, 11)
                : new Thickness(8, 7, 8, 7);
        }

        private static double CalculateMessageBodyWidth(double contentWidth, bool rightAlign, bool showHeader, int cardBorderWidth)
        {
            var padding = GetMessageCardPadding(showHeader);
            double outerWidth = rightAlign ? contentWidth * 0.90 : contentWidth;
            double horizontalChrome = padding.Left + padding.Right + Math.Max(0, cardBorderWidth) * 2.0;
            return Math.Max(120, outerWidth - horizontalChrome);
        }

        private UIElement BuildTextContent(string text, bool isStreaming, ChatAppearanceSettings cfg, double contentWidth, bool preferNaturalWidth, bool decorateAiMainText)
        {
            bool wrapAiMainText = decorateAiMainText && ShouldWrapAiMainText(cfg);
            double innerWidth = wrapAiMainText
                ? Math.Max(120, contentWidth - GetAiMainTextHorizontalChrome(cfg))
                : contentWidth;

            // AI is streaming but no text has arrived yet → show typing dots.
            if (isStreaming && string.IsNullOrEmpty(text))
            {
                _typingDotsHost = MaybeWrapAiMainTextContent(new TypingDots(cfg.TextBrush), cfg, wrapAiMainText);
                return _typingDotsHost;
            }

            if (preferNaturalWidth)
            {
                var plainText = CreateReadOnlyTextBox(text, cfg.TextBrush, null);
                plainText.MinWidth = 32;
                plainText.MaxWidth = Math.Max(120, innerWidth);
                double plainChrome = contentWidth - innerWidth;   // 弹性化：按构建时 chrome 差换算
                _widthRefitters.Add(w => plainText.MaxWidth = Math.Max(120, w - plainChrome));
                plainText.HorizontalAlignment = HorizontalAlignment.Left;
                return MaybeWrapAiMainTextContent(plainText, cfg, wrapAiMainText);
            }

            // 流式期间用增量 markdown 渲染器(O(1)/chunk)：复用已定稿块，只重建当前未闭合块。
            // 弃用 FlowDocument/RichTextBox(流式排版太贵)，改用 StackPanel+TextBlock+Inlines。
            // 流式结束(Finalize)触发 Rebuild，改回一次性全量 markdown 渲染定稿。
            if (isStreaming)
            {
                if (_streamingMarkdown == null)
                {
                    _streamingMarkdown = new StreamingMarkdownRenderer(
                        _vm.OpenLink, cfg.EmojiBrush, cfg.ShowEmoji, cfg, innerWidth);
                }
                else
                {
                    // 宿主是单例 StackPanel(EnsureHost 返回 _host)。Rebuild 中结构/宽度未变时
                    // 不会置 _streamingMarkdown=null(见 Rebuild :141-154)，但本次 Rebuild 会重建整条
                    // 消息的 body 容器——旧宿主若仍挂在上一轮的 body/wrap Border 上，再 EnsureHost()
                    // 返回并 Add 到新容器会抛 InvalidOperationException(元素已有逻辑/可视父级)。
                    // 复用前先从旧父摘除，保证宿主可被安全加进新容器。MaybeWrapAiMainTextContent
                    // 可能用 Border(非 Panel)包裹，故 Panel/Border 两种父类型都要处理。
                    var existingHost = _streamingMarkdown.EnsureHost();
                    if (existingHost.Parent is Panel oldPanel)
                        oldPanel.Children.Remove(existingHost);
                    else if (existingHost.Parent is Border oldBorder && ReferenceEquals(oldBorder.Child, existingHost))
                        oldBorder.Child = null;
                }
                // 创建后立即用当前文本填充(首帧也有内容，避免短暂空白)。
                _streamingMarkdown.Update(text ?? string.Empty);
                return MaybeWrapAiMainTextContent(_streamingMarkdown.EnsureHost(), cfg, wrapAiMainText);
            }

            // 定稿渲染：
            // - finalize(_vm.IsStreaming=false)：FlowDocument 全量
            // - 流式态中前面已定稿的 TextBlock(_vm.IsStreaming=true 但 isStreaming=false)：
            //   用 BuildLightweightElements(与 SMR 同一套，视觉一致)，独立 StackPanel 不共享 _streamingMarkdown。
            // - CompactStubsActive（重 item 先轻后重）：**纯文本 TextBlock**——BuildLightweightElements
            //   对 4KB 文本实测 ~60ms（markdown 解析+数百 Inline），是滚动实现微卡的大头；
            //   纯文本 ~5-10ms。截断到 CompactTextCap + 提示行；停滚升级换 FlowDocument
            //   （模型文本不动，只裁渲染输入）。高度记忆保证盒子等高，纯文本→富文本不推布局。
            if (_vm != null && (_vm.IsStreaming || CompactRealize))
            {
                if (CompactStubsActive)
                {
                    var plain = text ?? string.Empty;
                    if (plain.Length > CompactTextCap)
                        plain = plain.Substring(0, CompactTextCap) + "\n\n…（滚动停稳后加载全文）";
                    var plainBlock = new System.Windows.Controls.TextBlock
                    {
                        Text = plain,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = cfg.TextBrush,
                        HorizontalAlignment = HorizontalAlignment.Left
                    };
                    return MaybeWrapAiMainTextContent(plainBlock, cfg, wrapAiMainText);
                }
                var lightweightHost = new StackPanel();
                foreach (var el in MarkdownFlowDocumentBuilder.BuildLightweightElements(
                    text, _vm.OpenLink, cfg.EmojiBrush, cfg.ShowEmoji, cfg, innerWidth))
                    lightweightHost.Children.Add(el);
                return MaybeWrapAiMainTextContent(lightweightHost, cfg, wrapAiMainText);
            }

            var richText = CreateReadOnlyRichTextBox(
                MarkdownFlowDocumentBuilder.Build(text, Math.Max(120, innerWidth), _vm.OpenLink, cfg.EmojiBrush, cfg.ShowEmoji, cfg));
            // 弹性化：表格列宽按 RTB 实测宽增量重设（二拍：根宽重设+布局落地后）
            _tableDocs.Add(richText);
            return MaybeWrapAiMainTextContent(richText, cfg, wrapAiMainText);
        }

        private static bool ShouldWrapAiMainText(ChatAppearanceSettings cfg)
        {
            if (cfg == null) return false;
            return cfg.AiMainTextFillBrush != null || cfg.AiMainTextBorderWidth > 0;
        }

        private static Thickness GetAiMainTextPadding()
        {
            return new Thickness(6, 4, 6, 4);
        }

        private static double GetAiMainTextHorizontalChrome(ChatAppearanceSettings cfg)
        {
            var padding = GetAiMainTextPadding();
            double border = Math.Max(0, cfg?.AiMainTextBorderWidth ?? 0);
            return padding.Left + padding.Right + border * 2.0;
        }

        private static UIElement MaybeWrapAiMainTextContent(UIElement content, ChatAppearanceSettings cfg, bool wrap)
        {
            if (!wrap || content == null)
                return content;

            if (content is FrameworkElement fe)
                fe.Margin = new Thickness(0);

            return new Border
            {
                Background = cfg.AiMainTextFillBrush ?? Brushes.Transparent,
                BorderBrush = cfg.AiMainTextBorderBrush,
                BorderThickness = new Thickness(Math.Max(0, cfg.AiMainTextBorderWidth)),
                CornerRadius = new CornerRadius(Math.Max(0, cfg.AiMainTextCornerRadius)),
                Padding = GetAiMainTextPadding(),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SnapsToDevicePixels = true,
                Child = content
            };
        }

        // ── 增量流式更新入口 ──
        // 由 ChatHostControl 在流式 chunk 时调用。
        // 三种情况都能增量处理，避免每次结构变化都全量 Rebuild(整条消息重建 → 卡顿)：
        //   1) 只是最后一块在增长 → 增量更新那块(thinking TextBox / 正文渲染器)；
        //   2) 纯追加新块(已有块未变) → 只把新块元素 append 到 body StackPanel；
        //   3) 其它结构变化(已有块被改、如自动折叠/回退) → 返回 false，调用方触发 Rebuild。
        public bool TryApplyStreamingIncrement(bool thinking)
        {
            if (!_streamingActive) return false;
            var msg = _vm?.Message;
            if (msg == null || msg.Timeline == null) return false;

            // 运行态兜底同步：任何类型 chunk/结构变化都经过这里。正文流式走 else 分支
            // 不触发 thinking flush，已完成卡片的停止信号靠这里送达。
            SyncBlockRunningAnimations();

            int curCount = msg.Timeline.Count;
            TimelineBlock curLast = curCount > 0 ? msg.Timeline[curCount - 1] : null;

            bool sameStructure = curCount == _renderedBlockCount && ReferenceEquals(curLast, _renderedLastBlock);

            if (!sameStructure)
            {
                // 结构变化：尝试"纯追加"——已有块的引用顺序都保持不变，只是末尾多了新块。
                if (!CanAppendNewBlocks(msg.Timeline))
                    return false;  // 已有块被改动(折叠/回退等)，必须全量 Rebuild。
                if (!AppendNewBlocks(msg, msg.Timeline))
                    return false;
                // 追加成功后，新的"最后一块"可能正在流式增长，走对应增量分支。
            }

            if (thinking)
            {
                // thinking 卡片：节流刷新。token 高频到达(2~3字符/批)时，
                // 若每批都 tb.Text=全文 + InvalidateMeasure 会引发测量风暴
                // (非虚拟化 ListBox 下向上传播整条消息)。
                // 改为：只重启节流 timer，到点(interval)再批量写一次。
                // interval<=0 表示用户关闭节流 → 立即写(原路径)。
                int interval = _vm?.Appearance?.ChatStreamRefreshIntervalMs ?? 50;
                if (interval <= 0)
                {
                    FlushThinkingTextBoxes();
                    return true;
                }
                if (_thinkingFlushTimer == null)
                {
                    _thinkingFlushTimer = new System.Windows.Threading.DispatcherTimer(
                        System.Windows.Threading.DispatcherPriority.Render)
                    {
                        Interval = TimeSpan.FromMilliseconds(Math.Max(16, interval))
                    };
                    _thinkingFlushTimer.Tick += (_, __) =>
                    {
                        _thinkingFlushTimer?.Stop();
                        FlushThinkingTextBoxes();
                    };
                }
                // trailing-edge 节流：每次 token 重新计时。
                _thinkingFlushTimer.Stop();
                _thinkingFlushTimer.Start();
                return true;
            }
            else
            {
                // 正文：委托增量 markdown 渲染器(复用已定稿块，只重建活跃段)。
                if (_streamingMarkdown == null)
                {
                    return false;
                }
                _streamingMarkdown.Update(msg.RawMarkdown ?? string.Empty);
                // 不在此处调 InvalidateMeasure()——RefreshActive 内部 Add/Remove 活跃段
                // 元素时 _host(StackPanel) 已自动 invalidate，且会向上传播到 ListBox。
                // 手动在 ChatMessageView 上再调一次会把 invalidate 范围扩大到整条消息，
                // 在非虚拟化 ListBox 下导致全列表 measure，是 UI 卡顿的放大器。
                return true;
            }
        }

        // 已渲染块是否仍是 msg.Timeline 的前缀(纯追加判定)：已有块引用顺序不变，
        // 且最后一块的展开状态没变(避免 thinking→text 自动折叠时旧卡片还展开着)。
        private bool CanAppendNewBlocks(List<TimelineBlock> timeline)
        {
            if (_streamingBodyPanel == null) return false;
            if (timeline.Count < _streamingRenderedBlocks.Count) return false;  // 块变少了 → 回退
            for (int i = 0; i < _streamingRenderedBlocks.Count; i++)
            {
                if (!ReferenceEquals(_streamingRenderedBlocks[i], timeline[i]))
                    return false;  // 已有块被替换/改动 → 不能纯追加
            }
            // 最后一块的展开状态变化(典型：thinking→text 自动折叠)→ 需 Rebuild 重建该卡片折叠态。
            if (_streamingRenderedBlocks.Count > 0)
            {
                var last = _streamingRenderedBlocks[_streamingRenderedBlocks.Count - 1];
                if (last.Type == TimelineBlockType.Thinking && last.ThinkingExpanded)
                    return false;  // 末尾 thinking 仍展开却被要求追加新块 → 是自动折叠触发，走 Rebuild
            }
            return true;
        }

        // 把 timeline 中 [_streamingRenderedBlocks.Count, ...) 的新块渲染元素并 append 到 body。
        private bool AppendNewBlocks(MessageItem msg, List<TimelineBlock> timeline)
        {
            if (_streamingBodyPanel == null) return false;
            var cfg = _vm.Appearance ?? new ChatAppearanceSettings();
            double contentWidth = Math.Max(200, ActualWidth > 0 ? ActualWidth : 420);
            bool rightAlign = msg.IsUser ? cfg.UserMessageRight : cfg.AiMessageRight;
            int cardBorderWidth = msg.IsUser ? cfg.UserBubbleBorderWidth : cfg.AiBubbleBorderWidth;
            double bodyWidth = CalculateMessageBodyWidth(contentWidth, rightAlign, cfg.ShowMessageHeader, cardBorderWidth);

            // 首个可见块落地前摘掉三点占位（见 _typingDotsHost 注释）。
            void DropTypingDots()
            {
                if (_typingDotsHost == null) return;
                _streamingBodyPanel.Children.Remove(_typingDotsHost);
                _typingDotsHost = null;
            }

            for (int i = _streamingRenderedBlocks.Count; i < timeline.Count; i++)
            {
                var block = timeline[i];
                bool isFirstBlock = i == 0;
                // 上一块类型：决定块间间距
                bool prevIsCard = i > 0 && timeline[i - 1].Type != TimelineBlockType.Text;

                switch (block.Type)
                {
                    case TimelineBlockType.Text:
                        // 新正文块：必须丢弃旧的增量渲染器(它是上一段正文的状态)，重建对应这段。
                        // 即使本块是纯空白(跳过渲染，见 BuildMessageBody 内注释)也要置 null：
                        // 该块后续长出真实正文时 TryApplyStreamingIncrement 因渲染器为空返回
                        // false → ScheduleRefresh 兜底 Rebuild 正确渲染，而不会误更新上一段
                        // 正文的旧宿主。块照常记入 _streamingRenderedBlocks(纯追加簿记只认块引用)。
                        _streamingMarkdown = null;
                        // 纯空白文本块不渲染：0 高却占 8px 顶边距，与后张卡片间距叠成双倍空隙。
                        // 后续块的 prevIsCard 仍按 timeline[i-1] 计算，空块不贡献元素与边距。
                        if (string.IsNullOrWhiteSpace(block.TextContent))
                            break;
                        DropTypingDots();
                        var textEl = BuildTextContent(block.TextContent ?? string.Empty, _vm.IsStreaming, cfg, bodyWidth, rightAlign && msg.IsUser, msg.Role == MessageRole.Assistant);
                        if (!isFirstBlock && prevIsCard && textEl is FrameworkElement textFe)
                            textFe.Margin = new Thickness(0, cfg.CardTextGapPx, 0, 0);
                        _streamingBodyPanel.Children.Add(textEl);
                        break;
                    case TimelineBlockType.Thinking:
                        if (cfg.ShowThinkingCards)
                        {
                            int gap = isFirstBlock ? 0 : (prevIsCard ? cfg.CardGapPx : cfg.CardTextGapPx);
                            DropTypingDots();
                            _streamingBodyPanel.Children.Add(BuildThinkingBlock(block, cfg, gap));
                        }
                        break;
                    case TimelineBlockType.Tool:
                        if (cfg.ShowToolCards)
                        {
                            int gap = isFirstBlock ? 0 : (prevIsCard ? cfg.CardGapPx : cfg.CardTextGapPx);
                            DropTypingDots();
                            _streamingBodyPanel.Children.Add(BuildToolBlock(block, cfg, gap));
                        }
                        break;
                    case TimelineBlockType.Todo:
                        {
                            int gap = isFirstBlock ? 0 : (prevIsCard ? cfg.CardGapPx : cfg.CardTextGapPx);
                            DropTypingDots();
                            _streamingBodyPanel.Children.Add(BuildTodoBlock(block, cfg, gap));
                        }
                        break;
                    // Stats 块不渲染（2026-10-01 用户反馈）：仅簿记入 _streamingRenderedBlocks
                }
                _streamingRenderedBlocks.Add(block);
            }

            // 更新结构指纹。
            _renderedBlockCount = timeline.Count;
            _renderedLastBlock = timeline.Count > 0 ? timeline[timeline.Count - 1] : null;
            // 异步布局：不在此处同步 UpdateLayout() 阻塞当前调用。
            // Defer 到 Render 优先级，确保紧接着的 ScheduleTailScroll 能看到正确 extent。
            // 空守卫（2026-09-29，WinAgent 联调实证）：定稿/重建会把 _streamingBodyPanel 置空，
            // Render 优先级回调实际执行时若已置空，原样抛 NRE——Excel 宿主进程直接被打死。
            Dispatcher.BeginInvoke(new Action(() => _streamingBodyPanel?.UpdateLayout()),
                System.Windows.Threading.DispatcherPriority.Render);
            return true;
        }

        // 标记进入/退出流式增量路径。进入时 Rebuild 会构建增量渲染器/捕获 body；退出时 Rebuild 渲染定稿。
        public void SetStreamingMode(bool active)
        {
            _streamingActive = active;
            if (!active)
            {
                // 退出流式前：把节流残留的 thinking 文本强制写回，避免最后一截丢失；
                // 再停掉节流 timer，防止已卸载的 TextBox 被回调访问。
                // force=true：定稿收尾必须写最终值，即便用户此刻正选中(随即 Rebuild 重建卡片，选区本就会丢)。
                FlushThinkingTextBoxes(force: true);
                _thinkingFlushTimer?.Stop();
                _streamingMarkdown = null;
                _thinkingTextBoxes.Clear();
                _toolResultTextBoxes.Clear();
                _toolGroupPanels.Clear();
                _toolTitleSetters.Clear();
                _toolSubResultBoxes.Clear();
                _toolSubStatusSetters.Clear();
                _blockExpanders.Clear();
                _thinkingPreviewSlots.Clear();
                _blockRunningSetters.Clear();
                _subAgentChildPanels.Clear();
                _subAgentCtx.Clear();
                _subAgentSummaryBlocks.Clear();
                _subAgentChildRows.Clear();
                _subAgentLiveSlots.Clear();
                _subAgentLastLine.Clear();
                _streamingBodyPanel = null;
                _streamingRenderedBlocks.Clear();
                _typingDotsHost = null;
            }
        }

        // 把所有 thinking 卡片的最新累积文本写回对应 TextBox + InvalidateMeasure。
        // 由节流 timer 到点调用，或 Finalize/退出流式时强制调用。
        private void FlushThinkingTextBoxes(bool force = false)
        {
            var msg = _vm?.Message;
            if (msg?.Timeline == null) return;
            foreach (var block in msg.Timeline)
            {
                if (block.Type != TimelineBlockType.Thinking) continue;
                if (!_thinkingTextBoxes.TryGetValue(block, out var tb)) continue;
                string content = block.TextBuffer != null ? block.TextBuffer.ToString()
                               : (block.ThinkingContent ?? string.Empty);
                // 折叠直播预览：统一走 UpdateThinkingLivePreview(与 onToggle/初始态同款状态管理)。
                // content 透传：预览侧不再对同一 TextBuffer 二次 ToString。
                UpdateThinkingLivePreview(block, content);
                // 用户正在选择 thinking 文本时跳过本帧：WPF TextBox.Text 赋值会清零
                // SelectionLength，节流刷新(~33-50ms)会持续抹掉选区。松手/选区消失后下一帧自动追平。
                // force=true(定稿收尾 SetStreamingMode(false))时强制写最终值。
                if (!force && tb.SelectionLength > 0) continue;
                if (tb.Text != content)
                {
                    tb.Text = content;
                    tb.InvalidateMeasure();
                }
            }
        }

        /// <summary>当前是否已进入流式增量路径(供 ChatHostControl 判断首帧/续帧)。</summary>
        public bool IsStreamingActive => _streamingActive;

        /// <summary>
        /// 增量更新某 tool 卡片的结果文本(不触发全量 Rebuild)。
        /// 工具结果到达时由 ChatHostControl 调用：直接写回已登记的 TextBox.Text。
        /// 若该 tool 卡片尚未渲染(字典里没有)，返回 false，调用方走全量 Rebuild 兜底。
        /// </summary>
        public bool TryUpdateToolResult(TimelineBlock block, string result)
        {
            if (block == null) return false;
            if (_toolResultTextBoxes.TryGetValue(block, out var tb))
            {
                var composed = ComposeToolBodyText(block.ToolName, block.ToolArguments, result);
                if (tb.Text != composed)
                {
                    tb.Text = composed;
                    tb.InvalidateMeasure();
                }
                // 工具完成(ToolStatus 已由 ChatHostControl 在调用前置为 ok/error)→同步呼吸态
                SyncBlockRunningAnimations();
                // 编辑条目统计（2026-10-05）：error 时旧文未变、+N −N 无意义，就地隐藏；
                // ok 无操作（参数侧数字稳定）。构建时已是 error 的卡未注册（TryGetValue 跳过）。
                if (_toolStatsSetters.TryGetValue(block, out var setStats))
                    setStats(string.Equals(block.ToolStatus, "error", StringComparison.OrdinalIgnoreCase));
                return true;
            }
            return false;
        }

        /// <summary>
        /// 增量追加合并组内的一次新调用（不触发全量 Rebuild）。
        /// 连续同名工具第 N 次开始时由 ChatHostControl 调用：往已登记的组面板追加一节
        /// (参数行+结果框)，并把标题就地更新为 "×N"。卡片尚是单调用形态或未渲染时返回
        /// false，调用方走全量 Rebuild 兜底（每组最多发生一次）。
        /// </summary>
        public bool TryAppendToolSubCall(TimelineBlock block, ToolSubCall sub)
        {
            if (block == null || sub == null) return false;
            if (!_toolGroupPanels.TryGetValue(block, out var panel)) return false;
            var cfg = _vm != null ? _vm.Appearance : null;
            if (cfg == null) cfg = new ChatAppearanceSettings();
            var toolFontFamily = !string.IsNullOrWhiteSpace(cfg.ToolCardFontFamily)
                ? new FontFamily(cfg.ToolCardFontFamily) : ChatFonts.Code;
            double resultFontSize = cfg.ToolCardFontSize > 0 ? cfg.ToolCardFontSize : 13.5;
            int index = block.ToolSubCalls != null ? block.ToolSubCalls.Count : 1;
            panel.Children.Add(BuildToolSubSection(block, sub, index, cfg, toolFontFamily, resultFontSize, addTopGap: true));
            if (_toolTitleSetters.TryGetValue(block, out var setTitle))
                setTitle(ComposeToolCardTitle(block, cfg));
            panel.InvalidateMeasure();
            // 新调用开始 → 卡片回到运行态呼吸（SyncBlockRunningAnimations 按聚合状态同步）。
            SyncBlockRunningAnimations();
            return true;
        }

        /// <summary>
        /// 增量完成合并组内的一次调用：写回该节结果文本、按成败着色参数行，
        /// 并同步标题呼吸态（组内全部完成才停）。该节尚未渲染时返回 false，调用方走全量 Rebuild 兜底。
        /// </summary>
        public bool TryCompleteToolSubCall(TimelineBlock block, ToolSubCall sub, string result, bool isError)
        {
            if (block == null || sub == null) return false;
            if (!_toolSubResultBoxes.TryGetValue(sub, out var tb)) return false;
            var subComposed = ComposeToolBodyText(block.ToolName, sub.Arguments, result);
            if (tb.Text != subComposed)
            {
                tb.Text = subComposed;
                tb.InvalidateMeasure();
            }
            if (_toolSubStatusSetters.TryGetValue(sub, out var setStatus))
                setStatus(isError);
            // ChatHostControl 已把聚合状态回写 block.ToolStatus，此处同步呼吸动画。
            SyncBlockRunningAnimations();
            return true;
        }

        /// <summary>
        /// 程序化设置某卡片的展开态：走 CreateCollapsibleBlock 注册的展开 setter，
        /// 与手动点击同路径（含视口锚定/尾随滚动抑制），不触发全量 Rebuild。
        /// 供 ChatHostControl 在 tool 展开 auto 模式完成折叠时调用；
        /// 卡片未渲染或重建后注册失效则返回 false，调用方走全量 Rebuild 兜底。
        /// </summary>
        public bool TrySetBlockExpanded(TimelineBlock block, bool expanded)
        {
            if (block == null) return false;
            if (_blockExpanders.TryGetValue(block, out var setter))
            {
                setter(expanded);
                return true;
            }
            return false;
        }

        // 轮统计行渲染（BuildStatsBlock/明细 ToolTip）2026-10-01 移除：AI 回复末尾不再显示
        // 统计文字行（用户反馈）；统计信息只在输入框下方状态行及其悬停明细中展示。

        /// <summary>todo_write 清单卡（P2）：标题「任务清单」+ 逐条 状态符+文本 行。
        /// 行内容用纯 TextBlock 直排（不经 BuildTextContent/markdown——杜绝格式注入面）；
        /// 不受 ShowToolCards/ShowThinkingCards 开关门控（规划内容始终可见）。</summary>
        private UIElement BuildTodoBlock(TimelineBlock block, ChatAppearanceSettings cfg, int topGap)
        {
            var baseBrush = GetNeutralSectionBrush(cfg);
            var border = new Border
            {
                Background = Lighten(baseBrush, 0.3),
                BorderBrush = cfg.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 10),
                Margin = new Thickness(0, topGap, 0, 0),
            };
            var panel = new StackPanel();
            var title = cfg.UiCulture != null && cfg.UiCulture.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? "任务清单" : "Tasks";
            panel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = (cfg.ToolCardFontSize > 0 ? cfg.ToolCardFontSize : 13.5) - 0.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = cfg.ToolHeaderTextBrush ?? Darken(cfg.TextBrush, 0.18),
                Margin = new Thickness(0, 0, 0, 6),
            });
            if (block.TodoItems != null)
            {
                foreach (var item in block.TodoItems)
                {
                    var done = string.Equals(item.Status, "completed", StringComparison.OrdinalIgnoreCase);
                    var active = string.Equals(item.Status, "in_progress", StringComparison.OrdinalIgnoreCase);
                    var glyph = done ? "✓ " : (active ? "◐ " : "○ ");
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
                    var g = new TextBlock
                    {
                        Text = glyph,
                        FontSize = 13,
                        Foreground = done ? MediumSuccessBrush(cfg) : (active ? cfg.TextBrush : Darken(cfg.TextBrush, 0.25)),
                        VerticalAlignment = VerticalAlignment.Top,
                    };
                    var t = new TextBlock
                    {
                        Text = item.Content ?? "",
                        FontSize = 13,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = done ? Darken(cfg.TextBrush, 0.3) : cfg.TextBrush,
                        VerticalAlignment = VerticalAlignment.Top,
                    };
                    if (done) t.TextDecorations = System.Windows.TextDecorations.Strikethrough;
                    row.Children.Add(g);
                    row.Children.Add(t);
                    panel.Children.Add(row);
                }
            }
            border.Child = panel;
            return border;
        }

        private static System.Windows.Media.Brush MediumSuccessBrush(ChatAppearanceSettings cfg) =>
            cfg.IsDark ? System.Windows.Media.Brushes.MediumSeaGreen : System.Windows.Media.Brushes.SeaGreen;

        private UIElement BuildThinkingBlock(TimelineBlock block, ChatAppearanceSettings cfg, int topGap)
        {
            // 轻量实现态（先轻后重，2026-10-08 卡顿修复）：思考链全文 TextBox 是滚动
            // 实现成本大头之一（折叠卡也先建全文）；轻量态只建"标题+折叠壳"，模型
            // 展开态不改写，用户展开时记录意图并自我升级（同 BuildToolBlock）。
            if (CompactStubsActive && !block.ThinkingStreaming)
            {
                var stubBase = GetNeutralSectionBrush(cfg);
                var stubChip = Lighten(stubBase, 0.24);
                var stubHeader = cfg.ToolHeaderFillBrush ?? stubChip;
                return CreateCollapsibleBlock(
                    ComposeThinkingTitle(block, cfg),
                    false,
                    stubChip,
                    cfg.BorderBrush,
                    cfg.ToolHeaderTextBrush ?? Darken(cfg.TextBrush, 0.18),
                    stubHeader,
                    Darken(stubHeader, 0.08),
                    Lighten(stubBase, 0.3),
                    cfg.BorderBrush,
                    topGap,
                    cfg.HeaderContentGapPx,
                    cfg.FullWidthToolHeaders,
                    true,
                    cfg,
                    new System.Windows.Controls.TextBlock(),
                    expanded =>
                    {
                        block.ThinkingExpanded = expanded;       // 记录用户意图，升级后按此渲染
                        if (expanded)
                            Dispatcher.BeginInvoke(new Action(SelfUpgradeFromCompact), System.Windows.Threading.DispatcherPriority.Background);
                    });
            }
            var thinkFontFamily = !string.IsNullOrWhiteSpace(cfg.ToolCardFontFamily) ? new FontFamily(cfg.ToolCardFontFamily) : null;
            var text = CreateReadOnlyTextBox(block.ThinkingContent ?? string.Empty, cfg.TextBrush, thinkFontFamily, cfg.ToolCardFontSize > 0 ? cfg.ToolCardFontSize : 13.5);
            ApplyContentWeight(text, cfg);
            text.Margin = new Thickness(0);
            // 登记此 thinking 卡片的正文 TextBox，流式期间可增量 AppendText 而不重建卡片。
            _thinkingTextBoxes[block] = text;
            // 卡内漂浮动作区（与代码卡同一套）：换行切换 + 复制全文（对勾反馈），悬停显示。
            ApplyCardWrap(block, text, cfg.IsDark);
            var floatingActions = CardIconButtons.CreateCardActions(cfg, () => text.Text, "复制思考内容",
                on =>
                {
                    block.BodyWrap = on;
                    ApplyCardWrap(block, text, cfg.IsDark);
                    SyncBodyBottomPadding(text, on);
                },
                block.BodyWrap);
            var baseBrush = GetNeutralSectionBrush(cfg);
            var chipBackground = block.ThinkingExpanded ? Lighten(baseBrush, 0.16) : Lighten(baseBrush, 0.24);
            var headerFill = cfg.ToolHeaderFillBrush ?? chipBackground;
            var buttonBackground = headerFill;
            var buttonHoverBackground = Darken(headerFill, 0.08);
            var bodyBackground = Lighten(baseBrush, 0.3);
            var thinkTitle = ComposeThinkingTitle(block, cfg);
            var card = CreateCollapsibleBlock(
                thinkTitle,
                block.ThinkingExpanded,
                chipBackground,
                cfg.BorderBrush,
                cfg.ToolHeaderTextBrush ?? Darken(cfg.TextBrush, 0.18),
                buttonBackground,
                buttonHoverBackground,
                bodyBackground,
                cfg.BorderBrush,
                topGap,
                cfg.HeaderContentGapPx,
                cfg.FullWidthToolHeaders,
                true,
                cfg,
                text,
                expanded =>
                {
                    block.ThinkingExpanded = expanded;
                    // 展开/折叠即时同步直播预览可见性，不等下一节流 tick：
                    // 展开=隐藏(正文自身可见)；折叠且仍在流式=立即恢复显示(从断点继续)；思考结束=不显示。
                    UpdateThinkingLivePreview(block);
                },
                null,
                (show, target) => _thinkingPreviewSlots[block] = new ThinkingLivePreviewSlot { Show = show, Target = target },
                setter => _blockRunningSetters[block] = setter,
                // 思考时长（P1，2026-10-05）：注册标题 setter，思考定稿后 RefreshThinkingTitles
                // 就地补「· 持续了 N 秒」后缀，不触发整卡重建。
                setter => _thinkingTitleSetters[block] = setter,
                floatingActions,
                block.BodyWrap ?? CardIconButtons.ProseWrapChoice);
            // 构建时已在流式中(流式期间历史重建/增量追加)：标题呼吸 + 立即显示当前凑满行。
            // 思考已结束的卡片不显示预览(ThinkingStreaming=false → null)。
            if (block.ThinkingStreaming)
                UpdateThinkingLivePreview(block);
            return card;
        }

        /// <summary>思考卡标题：基础「思考」+ live 时长后缀「· 持续了 N 秒」（P1 2026-10-05，
        /// 用户定稿 live-only——历史 blocks 无块级思考时长，回放标题退化为基础态，README v1 边界注明）。
        /// emoji 前缀口径与原实现一致（ToolHeaderShowEmoji 开关控制）。</summary>
        private static string ComposeThinkingTitle(TimelineBlock block, ChatAppearanceSettings cfg)
        {
            var title = ToolDisplayResolver.ResolveThinkingTitle(cfg.UiCulture);
            if (block.ThinkingDurationMs is int ms && ms > 0)
            {
                bool zh = cfg.UiCulture != null && cfg.UiCulture.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                title += " · " + (zh ? "持续了 " : "") + FormatDurationShort(ms, zh);
            }
            return cfg.ToolHeaderShowEmoji ? "\U0001F9E0 " + title : title;
        }

        private static string FormatDurationShort(int ms, bool zh)
        {
            var totalSec = (int)Math.Round(ms / 1000.0);
            if (totalSec < 60) return zh ? totalSec + " 秒" : totalSec + "s";
            int min = totalSec / 60, sec = totalSec % 60;
            if (zh) return sec > 0 ? min + " 分 " + sec + " 秒" : min + " 分钟";
            return sec > 0 ? min + "m " + sec + "s" : min + "m";
        }

        /// <summary>就地刷新思考卡标题（时长后缀）：CompleteRoundThinking 定稿时长后由
        /// ChatHostControl 调用。SetTitleText 有同值守卫，重复调用零成本；卡片重建后
        /// 标题由 ComposeThinkingTitle 直接带上时长，两条路径同源。</summary>
        public void RefreshThinkingTitles()
        {
            if (_thinkingTitleSetters.Count == 0) return;
            var cfg = _vm != null ? _vm.Appearance : null;
            if (cfg == null) cfg = new ChatAppearanceSettings();
            foreach (var kv in _thinkingTitleSetters)
            {
                if (kv.Key == null || kv.Value == null) continue;
                kv.Value(ComposeThinkingTitle(kv.Key, cfg));
            }
        }

        /// <summary>把所有卡片标题呼吸动画同步到块的运行态(thinking=ThinkingStreaming/tool=ToolStatus==running)。
        /// SetRunning 内部状态去重，重复调用零成本。任何 chunk/结构变化/工具完成时调用——
        /// 正文流式不触发 thinking flush，已完成卡片的停止信号靠这里兜底送达。</summary>
        private void SyncBlockRunningAnimations()
        {
            if (_blockRunningSetters.Count == 0) return;
            var msg = _vm?.Message;
            if (msg?.Timeline == null) return;
            foreach (var kv in _blockRunningSetters)
            {
                var b = kv.Key;
                if (b == null || kv.Value == null) continue;
                bool running = b.Type == TimelineBlockType.Thinking
                    ? b.ThinkingStreaming
                    : string.Equals(b.ToolStatus, "running", StringComparison.OrdinalIgnoreCase);
                kv.Value(running);
                // 直播预览的隐藏信号在同一点送达：thinking 已结束时隐藏预览文本。
                // 根因修复：阶段翻转后 thinking 节流 timer 不再 tick，thinking→tool 且
                // _streamingMarkdown 存活时追加路径不触发 Rebuild，预览会残留到下个
                // text 块/定稿。此处只做隐藏——显示与打字机推进仍由节流 Flush 路径独占，
                // 避免绕过节流跑字过快。Show(null) 幂等且不重置 slot 断点状态(折叠续播)。
                if (!running && b.Type == TimelineBlockType.Thinking
                    && _thinkingPreviewSlots.TryGetValue(b, out var previewSlot) && previewSlot.Show != null)
                    previewSlot.Show(null);
            }
        }

        /// <summary>统一入口：按 slot 的打字机状态(Offset/Displayed/Source)刷新 thinking 折叠直播预览。
        /// Flush 节流、onToggle 展开/折叠、初始态构建三处共用，保证状态管理一致。
        /// 规则：流式中+折叠=逐字追加显示(达字符预算清空重开)；展开或思考结束=隐藏。
        /// 不显示时不重置 slot 状态(便于展开再折叠从断点继续)。</summary>
        /// <summary>当前思考卡的最新全文（buffer 优先）。materialized 为调用方已物化的字符串
        /// （FlushThinkingTextBoxes 每 tick 本就要 ToString 一份，透传避免双重物化——
        /// 思考全文可达数十 KB，每 tick ×卡片数的重复分配是流式期 GC 压力源之一）。</summary>
        private static string GetThinkingContent(TimelineBlock block, string materialized = null)
        {
            if (materialized != null) return materialized;
            return block.TextBuffer != null ? block.TextBuffer.ToString()
                 : (block.ThinkingContent ?? string.Empty);
        }

        private void UpdateThinkingLivePreview(TimelineBlock block, string materializedContent = null)
        {
            if (block == null) return;
            // 标题呼吸动画跟随 ThinkingStreaming(与展开态无关，运行中即呼吸)
            if (_blockRunningSetters.TryGetValue(block, out var run))
                run(block.ThinkingStreaming);
            if (!_thinkingPreviewSlots.TryGetValue(block, out var slot) || slot.Show == null) return;
            bool live = !block.ThinkingExpanded && block.ThinkingStreaming;
            if (!live)
            {
                slot.Show(null);
                return;
            }
            string content = GetThinkingContent(block, materializedContent);
            string source = BuildLivePreviewLine(content);
            if (string.IsNullOrEmpty(source)) { slot.Show(null); return; }
            // 续接判定：流式中内容只增长，新源文本应以旧源文本为前缀扩展→保持 Offset；
            // 不满足(模型重写/换消息/首次)→重置从头打。StartsWith 全串比对 O(n) 可接受。
            if (slot.Source == null || !source.StartsWith(slot.Source, StringComparison.Ordinal) || slot.Offset >= source.Length)
            {
                slot.Offset = 0;
                slot.Displayed = 0;
            }
            slot.Source = source;
            if (slot.Target == null) return;
            double availWidth = slot.Target.ActualWidth;
            if (availWidth <= 0) availWidth = 280; // 布局未完成前的兜底
            // 每 tick 最多追加 24 字符防卡顿；候选文本用 FormattedText 实测宽度判满行
            // (与正文/卡片排版同源，像素级准确；每帧仅 1 次测量，成本可忽略)
            int end = Math.Min(source.Length, slot.Offset + slot.Displayed + 24);
            // 码点安全：高代理不能落在末尾
            if (end < source.Length && end > slot.Offset && char.IsHighSurrogate(source[end - 1])) end--;
            string candidate = source.Substring(slot.Offset, end - slot.Offset);
            double w = MeasureTextWidth(candidate, slot.Target);
            if (w > availWidth && end - slot.Offset > slot.Displayed)
            {
                // 候选文本超宽=上一帧刚好满行：Offset 推进到上一帧末尾，清空重开新行。
                // 本帧新字符从新 Offset 开始追加(首帧从 0 起，几字符不会超宽)。
                slot.Offset += slot.Displayed;
                slot.Displayed = 0;
                end = Math.Min(source.Length, slot.Offset + 24);
                if (end < source.Length && end > slot.Offset && char.IsHighSurrogate(source[end - 1])) end--;
                candidate = source.Substring(slot.Offset, end - slot.Offset);
            }
            slot.Displayed = end - slot.Offset;
            slot.Show(candidate);
        }

        // 冻结 SolidColorBrush：使 Freezable 跨线程可访问(设置/测试多线程场景必需)。
        private static SolidColorBrush FreezeBrush(SolidColorBrush b) { b.Freeze(); return b; }

        // 测量文本在指定 TextBlock 字体/字号下的渲染宽度(像素)。FormattedText 与 TextBlock
        // 同一排版引擎，宽度一致。直播预览每帧调用 1 次判满行(不是逐字符)，成本可忽略。
        private static double MeasureTextWidth(string text, TextBlock sample)
        {
            if (string.IsNullOrEmpty(text) || sample == null) return 0;
            var typeface = new Typeface(sample.FontFamily, FontStyles.Normal, sample.FontWeight, FontStretches.Normal);
            var formatted = new FormattedText(
                text,
                System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                typeface,
                sample.FontSize,
                sample.Foreground,
                new NumberSubstitution(),
                VisualTreeHelper.GetDpi(sample).PixelsPerDip);
            return formatted.Width;
        }

        // 思考折叠直播预览文本：把整个思考缓冲当成连续字符流(忽略 \n 换行符)，
        // 由 UpdateThinkingLivePreview 按预览框字符预算逐字追加显示：达到一行字符预算即清空重开。
        // 模型在思考中用 \n 组织推理结构,但直播时这些 \n 不应触发换行(否则很多行不满就断了)。
        // 不设总量上限：截尾窗口会随内容增长滑动，导致续接前缀匹配失败每帧重置(用户反馈的
        // "不满行就换新行"根因)。实际渲染只取 Substring(Offset, budget≤几十字)，全文长度无害。
        private static string BuildLivePreviewLine(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return null;
            // 去掉所有换行符：直播把整段当连续字符流，换行不影响显示节奏
            string text = content.Replace("\r\n", "").Replace("\r", "").Replace("\n", "");
            return string.IsNullOrEmpty(text) ? null : text;
        }

        // ── 文件编辑工具卡动作区（2026-10-03）：edit / write 的卡片显示
        //    目标文件与「查看改动 / 打开文件」链接。参数即真源（live 与回放同构——参数持久化
        //    在 tool_use 块里，无需额外存储）：edit 的改动=oldString→newString 精确 diff；
        //    write 的内容=content 全文视图；打开文件走系统默认程序。──

        internal sealed class FileEditArgs
        {
            public string Path;
            public string OldString;
            public string NewString;
            public string Content;
            public bool IsEdit;
            public bool IsWrite;
            /// <summary>read（2026-10-05 用户定稿同款化）：仅参与富标题（文件名+目录），
            /// 无 stats、无「查看改动」动作行（参数里没有内容可看）。</summary>
            public bool IsRead;
        }

        /// <summary>解析文件编辑工具参数（纯静态，--difftest 断言同源）。返回 false=非文件编辑工具。
        /// UnescapeToolArgsForDisplay 只还原 \uXXXX 转义，参数串保持合法 JSON——严格解析为主，
        /// 失败回落正则抽 path（保住「打开文件」；富标题降级为有文件名无 stats）。</summary>
        /// <summary>JSON 参数键双名读取:新名优先,旧名兜底(历史 tool_use input 未迁移旧键)。</summary>
        private static bool TryGetArg(JsonElement root, string primary, string legacy, out JsonElement el)
            => root.TryGetProperty(primary, out el) || root.TryGetProperty(legacy, out el);

        internal static bool TryParseFileEditArgs(string toolName, string argsJson, FileEditArgs info)
        {
            if (info == null) return false;
            // 命名对齐（2026-10-09）：注册名即正名（edit/write/read）；canonical 兜住别名/旧名。
            toolName = WinAgent.Core.Tools.ToolDispatcher.CanonicalizeToolName(toolName ?? "");
            var isEdit = string.Equals(toolName, "edit", StringComparison.Ordinal);
            var isWrite = string.Equals(toolName, "write", StringComparison.Ordinal);
            var isRead = string.Equals(toolName, "read", StringComparison.Ordinal);
            if (!isEdit && !isWrite && !isRead) return false;
            info.IsEdit = isEdit;
            info.IsWrite = isWrite;
            info.IsRead = isRead;
            if (string.IsNullOrWhiteSpace(argsJson)) return false;

            try
            {
                using (var doc = JsonDocument.Parse(argsJson))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                    // 命名对齐(2026-10-09):edit/write 参数名 file_path/old_string/new_string(ZCode/Claude 权威);
                    // 旧键 path/oldString/newString 兜底历史会话的 tool_use input(未迁移)。
                    if (!TryGetArg(doc.RootElement, "file_path", "path", out var p) || p.ValueKind != JsonValueKind.String) return false;
                    info.Path = p.GetString();
                    if (isEdit)
                    {
                        if (TryGetArg(doc.RootElement, "old_string", "oldString", out var o) && o.ValueKind == JsonValueKind.String)
                            info.OldString = o.GetString();
                        if (TryGetArg(doc.RootElement, "new_string", "newString", out var n) && n.ValueKind == JsonValueKind.String)
                            info.NewString = n.GetString();
                    }
                    else if (doc.RootElement.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
                        info.Content = c.GetString();
                    return !string.IsNullOrEmpty(info.Path);
                }
            }
            catch
            {
                // 容错回落：参数串被截断/非严格 JSON 时仍尽力抽 path（简单转义还原）
                var m = FileEditPathRegex.Match(argsJson);
                if (!m.Success) return false;
                info.Path = m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
                return true;
            }
        }

        private static readonly System.Text.RegularExpressions.Regex FileEditPathRegex =
            new System.Text.RegularExpressions.Regex(
                "\"path\"\\s*:\\s*\"((?:[^\\\\\"]|\\\\.)*)\"",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>路径相对化（纯静态，--difftest 断言同源）：绝对路径在 workingRoot 之内时
        /// 截成相对路径（/ 分隔随原串），之外原样返回。BuildFileEditActions 与富标题共用。</summary>
        internal static string MakeRelativeDisplay(string root, string workingRoot)
        {
            try
            {
                var wr = IOPath.GetFullPath(workingRoot ?? ".").TrimEnd('\\', '/');
                if (root.StartsWith(wr, StringComparison.OrdinalIgnoreCase) && root.Length > wr.Length + 1)
                    return root.Substring(wr.Length + 1);
            }
            catch { }
            return root;
        }

        /// <summary>解析 info.Path 为绝对路径（相对路径锚 WorkingRoot）。</summary>
        internal static string ResolveFileEditRoot(string path)
        {
            return IOPath.IsPathRooted(path) ? path
                : IOPath.GetFullPath(IOPath.Combine(CodeTools.WorkingRoot ?? ".", path));
        }

        /// <summary>文件编辑卡动作行：[文件: 相对路径] [查看改动/查看内容 ▸] [打开文件 ▸]。</summary>
        private UIElement BuildFileEditActions(string toolName, string argsJson, ChatAppearanceSettings cfg)
        {
            var info = new FileEditArgs();
            if (!TryParseFileEditArgs(toolName, argsJson, info)) return null;
            // read 仅同款化标题（用户定稿 2026-10-05）：无「查看改动/查看内容」——
            // 参数里没有内容可看，动作行留空。
            if (info.IsRead) return null;

            var root = ResolveFileEditRoot(info.Path);
            string display = MakeRelativeDisplay(root, CodeTools.WorkingRoot ?? ".");

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
            var linkBrush = new SolidColorBrush(Color.FromRgb(0x00, 0x7A, 0xFF));   // iOS tint
            row.Children.Add(new TextBlock
            {
                Text = "文件 " + display,
                FontSize = 11.5,
                Foreground = cfg.MetaBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 320,
                ToolTip = root,
            });

            TextBlock MkLink(string label)
            {
                return new TextBlock
                {
                    Text = label + " ▸",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = linkBrush,
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(12, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }

            var viewLink = MkLink(info.IsEdit ? "查看改动" : "查看内容");
            viewLink.MouseLeftButtonUp += (s2, e2) =>
            {
                try { OpenFileEditDiff(info); }
                catch (Exception ex) { AppLogger.Warn($"[FileEditActions] 打开 diff 失败: {ex.Message}"); }
            };
            row.Children.Add(viewLink);

            var openLink = MkLink("打开文件");
            openLink.MouseLeftButtonUp += (s2, e2) =>
            {
                try
                {
                    if (File.Exists(root))
                        Process.Start(new ProcessStartInfo { FileName = root, UseShellExecute = true });
                    else if (File.Exists(info.Path))
                        Process.Start(new ProcessStartInfo { FileName = info.Path, UseShellExecute = true });
                }
                catch (Exception ex) { AppLogger.Warn($"[FileEditActions] 打开文件失败: {ex.Message}"); }
            };
            row.Children.Add(openLink);
            return row;
        }

        /// <summary>打开文件编辑 diff 的统一入口（2026-10-07 标题行点击接线时提取，此前内联在
        /// 「查看改动」链接处理器里）：edit=old→new 精确 diff，write=新内容全增视图；右侧
        /// DiffPane 优先（ZCode 对齐），无宿主（独立宿主/headless）回落 DiffWindow 浮窗。</summary>
        private void OpenFileEditDiff(FileEditArgs info)
        {
            var diff = info.IsEdit
                ? LineDiff.Compute(info.OldString ?? "", info.NewString ?? "")
                : LineDiff.Compute("", info.Content ?? "");
            var root = ResolveFileEditRoot(info.Path);
            var display = MakeRelativeDisplay(root, CodeTools.WorkingRoot ?? ".");
            var title = (info.IsEdit ? "本次编辑改动 — " : "文件内容 — ") + display;
            if (!DiffPane.TryOpenFree(title, diff, root))
            {
                var win = new DiffWindow(title, diff, root) { Owner = Window.GetWindow(this) };
                win.Show();
                win.Activate();
            }
        }

        // ═══ ZCode 式编辑条目富标题（2026-10-05 用户定稿，docs/plans/2026-10-05-edit-entry-zcode-style.md）═══
        // 一行 = [类型图标][编辑标签][📄][文件名(SemiBold, 亮)][目录(次级灰)] …行尾右对齐… [+N 绿 −N 红]。
        // 分段着色约定（评审定稿）：文件名不设本地前景（继承控件级标题色——保留运行流光/变淡
        // 覆盖），类型图标/标签/目录用 MetaBrush（不参与流光，已知局限）。read 同款化但无 stats。
        // 标题行点击（2026-10-07 ZCode 式）：edit/write 点标题=右侧 DiffPane 显示该文件的变化
        // （折叠/展开仍走 chevron）；read/参数降级不接管，点击保持折叠/展开。

        internal static bool IsFileEditTitleTool(string toolName) =>
            string.Equals(toolName, "edit", StringComparison.Ordinal)
            || string.Equals(toolName, "write", StringComparison.Ordinal)
            || string.Equals(toolName, "read", StringComparison.Ordinal);

        /// <summary>编辑条目差异统计（纯静态，--difftest 断言同源）。edit = LineDiff(old,new)
        /// （与「查看改动」面板同源同值）；write = 新内容行数（全新增口径，与「查看内容」面板
        /// LineDiff.Compute("",content) 一致——评审否决了结果侧通道：ToolResult 经 TrimToolResult
        /// 反转义后不可解析，且完成时无标题刷新投递）；read 无 stats 返回 false。
        /// 预检闸：old+new 合计 >64KB 跳过 Myers 直接按行数给数（与 LineDiff Degraded 路径同值，
        /// 防超长参数在 UI 线程秒级卡顿/百 MB trace）。</summary>
        internal static bool TryComputeFileEditStats(string toolName, string argsJson, out int added, out int removed)
        {
            added = 0;
            removed = 0;
            var info = new FileEditArgs();
            if (!TryParseFileEditArgs(toolName, argsJson, info)) return false;
            if (info.IsEdit)
            {
                if (info.OldString == null || info.NewString == null) return false;
                if (info.OldString.Length + info.NewString.Length > 64 * 1024)
                {
                    added = CountLinesFast(info.NewString);
                    removed = CountLinesFast(info.OldString);
                    return true;
                }
                var d = LineDiff.Compute(info.OldString, info.NewString);
                added = d.Added;
                removed = d.Removed;
                return true;
            }
            if (info.IsWrite && info.Content != null)
            {
                added = CountLinesFast(info.Content);
                return true;
            }
            return false;
        }

        private static int CountLinesFast(string s) => s.Split('\n').Length;

        /// <summary>编辑条目标题行是否接管点击（2026-10-07 ZCode 式：点标题=右侧 DiffPane 显示
        /// 该文件的变化，折叠/展开仍走 chevron 按钮）。edit 需 old/new 齐备、write 需 content
        /// 齐备——参数截断/降级（子代理 300 字符摘要、正则回落）时无内容可看不接管，标题点击
        /// 维持折叠/展开；read 永不接管（参数无内容）。--difftest 断言同源。</summary>
        internal static bool FileEditTitleHandlesClick(FileEditArgs info) =>
            info != null && !info.IsRead
            && (info.IsEdit
                ? info.OldString != null && info.NewString != null
                : info.IsWrite && info.Content != null);

        /// <summary>构建编辑条目富标题分段。返回 null=参数解析失败（回落纯文本标题）。
        /// 懒缓存：stats 挂块运行时字段（跨 Rebuild 存活，流式期间整消息 Rebuild 不重算）。
        /// error 卡不建 stats 也不注册显隐通道（数字无意义——旧文未变）；增量完成翻 error 经
        /// _toolStatsSetters 就地隐藏。解析失败（含子代理 300 字符参数摘要）= 有文件名无 stats。</summary>
        private IList<Inline> BuildFileEditTitleInlines(TimelineBlock block, ChatAppearanceSettings cfg,
            FileEditArgs info, out UIElement suffix)
        {
            suffix = null;
            if (info == null || string.IsNullOrEmpty(info.Path))
                return null;

            double titleFontSize = cfg.ToolHeaderFontSize > 0 ? cfg.ToolHeaderFontSize : 12;
            var headerFont = string.IsNullOrWhiteSpace(cfg.ToolHeaderFontFamily) ? null : cfg.ToolHeaderFontFamily;
            // 图标字体回退串（ChatFonts 同机制）：符号字形优先，回落主题标题字体——自定义字体
            // 缺字时仍有真源字形，不做 GlyphTypeface 探测/矢量回退（评审定稿：过度设计）。
            var pencilFont = new FontFamily(headerFont != null ? "Segoe UI Symbol, " + headerFont : "Segoe UI Symbol");
            var emojiFont = new FontFamily("Segoe UI Emoji, Segoe UI Symbol" + (headerFont != null ? ", " + headerFont : ""));

            var inlines = new List<Inline>();
            // 类型图标：edit/write = 铅笔 ✎(U+270E)；read = 📖。本体类型标识，不受 emoji 开关控制。
            // 2026-10-09 用户裁定：取消染蓝——不设本地前景,继承控件级标题色
            //（2026-10-07 的 EmojiBrush 染色与位图方案均已否）。
            inlines.Add(new Run((info.IsRead ? "\U0001F4D6" : "\u270E") + " ")
            {
                FontFamily = info.IsRead ? emojiFont : pencilFont,
                FontSize = titleFontSize * TitleEmojiScale,
            });
            inlines.Add(new Run(ToolDisplayResolver.ResolveToolTitle(block.ToolName, cfg.UiCulture) + " ")
            {
                FontSize = titleFontSize,
                Foreground = cfg.MetaBrush,
            });

            var root = ResolveFileEditRoot(info.Path);
            var display = MakeRelativeDisplay(root, CodeTools.WorkingRoot ?? ".");
            var fileName = IOPath.GetFileName(display);
            var dir = IOPath.GetDirectoryName(display)?.Replace('\\', '/');
            // 📄 文档图标（2026-10-05 用户定稿加）+ 文件名（亮）+ 目录（暗）。
            // 2026-10-09 用户复核定稿：📄 染主题蓝(EmojiBrush);类型图标 ✎/📖 保持标题色。
            inlines.Add(new Run("\U0001F4C4 ")
            {
                FontFamily = emojiFont,
                FontSize = titleFontSize * TitleEmojiScale,
                Foreground = cfg.EmojiBrush,
            });
            inlines.Add(new Run(string.IsNullOrEmpty(fileName) ? display : fileName)
            {
                FontSize = titleFontSize,
                FontWeight = FontWeights.SemiBold,
            });
            if (!string.IsNullOrEmpty(dir))
                inlines.Add(new Run(" " + dir) { FontSize = titleFontSize, Foreground = cfg.MetaBrush });

            // stats（edit/write 且非 error）：+N 绿 −N 红，行尾右对齐（由 CreateCollapsibleBlock Dock.Right）
            if (!info.IsRead && !string.Equals(block.ToolStatus, "error", StringComparison.OrdinalIgnoreCase))
            {
                if (block.FileEditStatsAdded == null
                    && TryComputeFileEditStats(block.ToolName, block.ToolArguments, out var a, out var r))
                {
                    block.FileEditStatsAdded = a;
                    block.FileEditStatsRemoved = r;
                }
                if (block.FileEditStatsAdded is int added)
                {
                    var removed = block.FileEditStatsRemoved ?? 0;
                    var stats = new TextBlock
                    {
                        FontSize = titleFontSize,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    if (added > 0)
                        stats.Inlines.Add(new Run("+" + added) { Foreground = cfg.EditStatAddedBrush });
                    if (removed > 0)
                        stats.Inlines.Add(new Run(" \u2212" + removed) { Foreground = cfg.EditStatRemovedBrush });
                    if (stats.Inlines.Count > 0)
                    {
                        suffix = stats;
                        _toolStatsSetters[block] = hide =>
                            stats.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
                    }
                }
            }
            return inlines;
        }

        private UIElement BuildToolBlock(TimelineBlock block, ChatAppearanceSettings cfg, int topGap)
        {
            var toolFontFamily = !string.IsNullOrWhiteSpace(cfg.ToolCardFontFamily) ? new FontFamily(cfg.ToolCardFontFamily) : ChatFonts.Code;
            double resultFontSize = cfg.ToolCardFontSize > 0 ? cfg.ToolCardFontSize : 13.5;
            // 轻量实现态（先轻后重，2026-10-08 卡顿修复）：只建"标题+折叠壳"，跳过正文
            // （结果 TextBox/参数摘要/文件动作/子时间线/复制动作）——重 item 的正文
            // TextBox 群与嵌套构建是滚动实现尖峰的大头（实测残余 400-600ms 尖峰全在此）。
            // 折叠态本就不可见正文；模型展开态不改写（用户偏好保留），用户展开时记录
            // 意图并自我升级为全量（SelfUpgradeFromCompact），停滚后宿主分片升级兜底。
            // 展开回调排 Background 优先级：让当前卡片的 SetExpanded 先走完（其闭包
            // 仍触碰旧树），再整树重建。
            if (CompactStubsActive)
            {
                var stubBase = string.Equals(block.ToolStatus, "error", StringComparison.OrdinalIgnoreCase)
                    ? cfg.ToolErrorBrush : GetNeutralSectionBrush(cfg);
                var stubChip = Lighten(stubBase, 0.24);
                var stubHeader = cfg.ToolHeaderFillBrush ?? stubChip;
                var stubCard = CreateCollapsibleBlock(
                    ComposeToolCardTitle(block, cfg),
                    false,
                    stubChip,
                    cfg.BorderBrush,
                    cfg.ToolHeaderTextBrush ?? Darken(cfg.TextBrush, 0.18),
                    stubHeader,
                    Darken(stubHeader, 0.08),
                    Lighten(stubBase, 0.3),
                    cfg.BorderBrush,
                    topGap,
                    cfg.HeaderContentGapPx,
                    cfg.FullWidthToolHeaders,
                    false,
                    cfg,
                    new System.Windows.Controls.TextBlock(),
                    expanded =>
                    {
                        block.ToolExpanded = expanded;          // 记录用户意图，升级后按此渲染
                        block.ToolExpandUserToggled = true;
                        if (expanded)
                            Dispatcher.BeginInvoke(new Action(SelfUpgradeFromCompact), System.Windows.Threading.DispatcherPriority.Background);
                    });
                return stubCard;
            }
            UIElement content;
            FrameworkElement toolActions;
            if (block.IsToolGroup)
            {
                // 连续同名工具调用合并组：正文是按次分节的纵向面板，
                // 每节 = 参数行 + 结果框；新一次调用经 TryAppendToolSubCall 增量追加。
                var group = new StackPanel { Orientation = Orientation.Vertical };
                _toolGroupPanels[block] = group;
                for (int i = 0; i < block.ToolSubCalls.Count; i++)
                    group.Children.Add(BuildToolSubSection(block, block.ToolSubCalls[i], i + 1, cfg, toolFontFamily, resultFontSize, addTopGap: i > 0));
                content = group;
                // 组动作区：复制=全部次结果拼接(#N 分节)；换行一次性应用到所有结果框
                // （之后增量追加的新结果框在 BuildToolSubSection 内按模型状态初始化）。
                toolActions = CardIconButtons.CreateCardActions(cfg,
                    () =>
                    {
                        var sb = new System.Text.StringBuilder();
                        for (int i = 0; i < block.ToolSubCalls.Count; i++)
                        {
                            if (i > 0) sb.Append("\n\n");
                            sb.Append('#').Append(i + 1).Append('\n').Append(block.ToolSubCalls[i].Result ?? "");
                        }
                        return sb.ToString();
                    },
                    "复制全部结果",
                    on =>
                    {
                        block.BodyWrap = on;
                        TextBox lastBox = null;
                        foreach (var sub in block.ToolSubCalls)
                            if (_toolSubResultBoxes.TryGetValue(sub, out var subBox))
                            {
                                ApplyCardWrap(block, subBox, cfg.IsDark);
                                lastBox = subBox;
                            }
                        if (lastBox != null) SyncBodyBottomPadding(lastBox, on);
                    },
                    block.BodyWrap);
            }
            else
            {
                // 正文 = 等效终端命令 + 结果,同一控件(连续选择复制,2026-10-09);ToolTip 挂原始参数。
                var text = CreateReadOnlyTextBox(ComposeToolBodyText(block.ToolName, block.ToolArguments, block.ToolResult), cfg.TextBrush, toolFontFamily, resultFontSize);
                ApplyContentWeight(text, cfg);
                text.Margin = new Thickness(0);
                text.ToolTip = block.ToolArguments;
                // 登记此 tool 卡片的结果 TextBox：工具结果到达时直接更新文本，不触发全量 Rebuild。
                // 和 thinking 卡片的 _thinkingTextBoxes 同样的增量模式。
                _toolResultTextBoxes[block] = text;
                ApplyCardWrap(block, text, cfg.IsDark);
                content = text;
                // 文件编辑卡（edit/write）：结果框上方加 文件+查看改动+打开文件
                var fileActions = BuildFileEditActions(block.ToolName, block.ToolArguments, cfg);
                // 方案三：depute 卡（SubAgentChildren 非空）正文 = 嵌套子时间线容器 + 报告结果框。
                // 结果框保持登记（进度/结果增量路径不变），嵌套容器插在结果框上方。
                // 三个附加行必须共用同一个 body：参数摘要行（10-04）与 depute 时间线（10-02）
                // 曾各建 body 且都 Add(text)——depute 卡两分支同时命中时同一 text 被加进两个
                // 逻辑父，Rebuild 抛 InvalidOperationException 中断，轮末收尾与尺寸重建全部
                // 半途而废（会话 228「卡在工作中」+ 子智能体卡无状态的根因，app.log 刷屏证据）。
                if (fileActions != null || block.SubAgentChildren != null)
                {
                    var body = new StackPanel { Orientation = Orientation.Vertical };
                    if (fileActions != null) body.Children.Add(fileActions);
                    if (block.SubAgentChildren != null)
                        body.Children.Add(BuildSubAgentTimeline(block, cfg, toolFontFamily, resultFontSize));
                    body.Children.Add(text);
                    content = body;
                }
                toolActions = CardIconButtons.CreateCardActions(cfg, () => text.Text, "复制结果",
                    on =>
                    {
                        block.BodyWrap = on;
                        ApplyCardWrap(block, text, cfg.IsDark);
                        SyncBodyBottomPadding(text, on);
                    },
                    block.BodyWrap);
            }
            var baseBrush = string.Equals(block.ToolStatus, "error", StringComparison.OrdinalIgnoreCase)
                ? cfg.ToolErrorBrush
                : GetNeutralSectionBrush(cfg);
            var chipBackground = block.ToolExpanded ? Lighten(baseBrush, 0.16) : Lighten(baseBrush, 0.24);
            var headerFill = cfg.ToolHeaderFillBrush ?? chipBackground;
            var buttonBackground = headerFill;
            var buttonHoverBackground = Darken(headerFill, 0.08);
            var bodyBackground = Lighten(baseBrush, 0.3);
            var toolTitle = ComposeToolCardTitle(block, cfg);
            // read/edit 恢复富标题（文件名+目录分段，2026-10-05 原口径；用户 2026-10-09 终审
            // 裁定回退）——此类卡标题由 inlines 接管、不注册标题 setter；write 不回退,走
            // 「写入文件 write <路径>」统一格式。行尾 stats（+N/−N）与标题点击（DiffPane）保留。
            IList<Inline> fileEditTitle = null;
            UIElement fileEditStats = null;
            Action fileEditTitleClick = null;
            var titleName = WinAgent.Core.Tools.ToolDispatcher.CanonicalizeToolName(block.ToolName ?? "");
            if (!block.IsToolGroup && string.IsNullOrEmpty(block.PermissionStatus)
                && (titleName == "read" || titleName == "edit"))
            {
                var feInfo = new FileEditArgs();
                if (TryParseFileEditArgs(block.ToolName, block.ToolArguments, feInfo))
                {
                    fileEditTitle = BuildFileEditTitleInlines(block, cfg, feInfo, out fileEditStats);
                    if (FileEditTitleHandlesClick(feInfo))
                    {
                        fileEditTitleClick = () =>
                        {
                            try { OpenFileEditDiff(feInfo); }
                            catch (Exception ex) { AppLogger.Warn($"[FileEditTitle] 打开 diff 失败: {ex.Message}"); }
                        };
                    }
                }
            }
            var toolCard = CreateCollapsibleBlock(
                toolTitle,
                block.ToolExpanded,
                chipBackground,
                cfg.BorderBrush,
                cfg.ToolHeaderTextBrush ?? Darken(cfg.TextBrush, 0.18),
                buttonBackground,
                buttonHoverBackground,
                bodyBackground,
                cfg.BorderBrush,
                topGap,
                cfg.HeaderContentGapPx,
                cfg.FullWidthToolHeaders,
                false,
                cfg,
                content,
                expanded =>
                {
                    block.ToolExpanded = expanded;
                    // 标记用户已手动切换：tool auto 模式完成时不再自动折叠，尊重用户状态。
                    block.ToolExpandUserToggled = true;
                    // 展开态标题去掉命令摘要（正文首行已有命令），折叠态拼回（2026-10-04
                    // 用户定稿）。SetExpanded 统一入口调本回调，手动点击与完成后自动收起同路径。
                    if (_toolTitleSetters.TryGetValue(block, out var setTitle))
                        setTitle(ComposeToolCardTitle(block, cfg));
                    // 方案三：depute 卡展开时隐藏折叠直播行（正文已是子面板），再折叠时恢复最新活动行。
                    if (block.SubAgentChildren != null && _subAgentLiveSlots.TryGetValue(block, out var slot))
                        slot.Show(expanded ? null : (_subAgentLastLine.TryGetValue(block, out var l) ? l : null));
                },
                setter => _blockExpanders[block] = setter,
                // 方案三：depute 卡注册折叠直播行槽（同思考卡）；普通工具卡不注册（null）。
                block.SubAgentChildren != null
                    ? (Action<Action<string>, TextBlock>)((show, _) => _subAgentLiveSlots[block] = new SubAgentLiveSlot { Show = show })
                    : null,
                setter => _blockRunningSetters[block] = setter,
                fileEditTitle == null
                    ? (Action<Action<string>>)(setter => _toolTitleSetters[block] = setter)
                    : null,
                toolActions,
                block.BodyWrap ?? CardIconButtons.ProseWrapChoice,
                titleInlines: fileEditTitle,
                titleSuffix: fileEditStats,
                titleClick: fileEditTitleClick);
            // 构建时工具正在执行 → 标题呼吸；完成后由 TryUpdateToolResult 停止。
            if (string.Equals(block.ToolStatus, "running", StringComparison.OrdinalIgnoreCase)
                && _blockRunningSetters.TryGetValue(block, out var toolRun))
                toolRun(true);
            return toolCard;
        }

        // ═══════════ 方案三：子智能体嵌套时间线（depute 卡内部，不进主上下文/不落库）═══════════
        // 交互形态（用户定稿 2026-09-14）：默认折叠成一行实时直播（同思考卡折叠直播行），
        // 手动展开后 = 子会话面板——子块复用主时间线构建器（BuildThinkingBlock/BuildToolBlock），
        // 观感与主会话一致；容器头部保留摘要行（"子智能体 · 第 N 轮…"）。

        /// <summary>构建嵌套子时间线容器：摘要行 + 子卡面板，外裹左竖线缩进 Border。登记增量字典。</summary>
        private UIElement BuildSubAgentTimeline(TimelineBlock block, ChatAppearanceSettings cfg, FontFamily fontFamily, double fontSize)
        {
            var ctx = new SubAgentRenderCtx { Cfg = cfg, Font = fontFamily, FontSize = fontSize };
            _subAgentCtx[block] = ctx;

            var summary = new TextBlock
            {
                Text = string.IsNullOrEmpty(block.SubAgentSummary) ? "子智能体探索中…" : block.SubAgentSummary,
                FontSize = Math.Max(fontSize - 1, 10),
                Foreground = Darken(cfg.TextBrush, 0.25),
                Margin = new Thickness(0, 0, 0, 3),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            _subAgentSummaryBlocks[block] = summary;

            var rows = new StackPanel { Orientation = Orientation.Vertical };
            _subAgentChildPanels[block] = rows;
            if (block.SubAgentChildren != null)
                foreach (var child in block.SubAgentChildren)
                    rows.Children.Add(BuildSubAgentChildBlock(child, ctx));

            var inner = new StackPanel { Orientation = Orientation.Vertical };
            inner.Children.Add(summary);
            inner.Children.Add(rows);
            // 用户定稿（2026-09-14）：不加左竖线缩进容器——子面板与主时间线同排版语言。
            return inner;
        }

        /// <summary>
        /// 构建一个子块——复用主时间线构建器（子会话面板观感）：
        /// Thinking→BuildThinkingBlock（默认折叠）；Tool→BuildToolBlock（整卡，默认折叠正文）；
        /// Text→流式 TextBox（尾部窗口化，MaxHeight 封顶）。子块是独立 TimelineBlock 实例，
        /// 进各构建器的增量字典（_thinkingTextBoxes/_toolResultTextBoxes）互不干扰。
        /// </summary>
        private UIElement BuildSubAgentChildBlock(TimelineBlock child, SubAgentRenderCtx ctx)
        {
            switch (child.Type)
            {
                case TimelineBlockType.Thinking:
                    child.ThinkingExpanded = false;
                    var thinkCard = BuildThinkingBlock(child, ctx.Cfg, 2);
                    // 子思考卡正文封顶（子面板内不无限增高；完整内容展开父卡看报告即可）
                    if (_thinkingTextBoxes.TryGetValue(child, out var thinkBox))
                        thinkBox.MaxHeight = 140;
                    return thinkCard;
                case TimelineBlockType.Tool:
                    child.ToolExpanded = false;
                    return BuildToolBlock(child, ctx.Cfg, 2);
                default:
                    var row = new SubAgentChildRow
                    {
                        Text = new TextBox
                        {
                            IsReadOnly = true,
                            BorderThickness = new Thickness(0),
                            Background = Brushes.Transparent,
                            Foreground = Darken(ctx.Cfg.TextBrush, 0.1),
                            FontFamily = ctx.Font,
                            FontSize = Math.Max(ctx.FontSize - 1, 10),
                            TextWrapping = TextWrapping.Wrap,
                            MaxHeight = 90,
                            Margin = new Thickness(0, 1, 0, 3),
                            Text = SubAgentTail(child.TextContent, 800),
                            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        },
                    };
                    row.Root = row.Text;
                    _subAgentChildRows[child] = row;
                    return row.Root;
            }
        }

        /// <summary>增量追加一个子块（ChatHostControl 调用；卡未渲染返回 false 走全量刷新兜底）。</summary>
        public bool TryAppendSubAgentChild(TimelineBlock block, TimelineBlock child)
        {
            if (!_subAgentChildPanels.TryGetValue(block, out var panel)
                || !_subAgentCtx.TryGetValue(block, out var ctx)) return false;
            panel.Children.Add(BuildSubAgentChildBlock(child, ctx));
            return true;
        }

        /// <summary>就地更新一个子块（Thinking=思考框尾部刷新；Text=尾部窗口刷新；Tool 走 TryUpdateToolResult）。</summary>
        public bool TryUpdateSubAgentChild(TimelineBlock child)
        {
            if (child == null) return false;
            if (child.Type == TimelineBlockType.Thinking)
            {
                if (!_thinkingTextBoxes.TryGetValue(child, out var box)) return false;
                box.Text = SubAgentTail(child.ThinkingContent, 1500);
                return true;
            }
            if (child.Type == TimelineBlockType.Text)
                return _subAgentChildRows.TryGetValue(child, out var row) && row.Text != null
                    && (row.Text.Text = SubAgentTail(child.TextContent, 800)) != null;
            return false;   // Tool 子块由 ChatHostControl 走 TryUpdateToolResult（复用工具卡增量路径）
        }

        /// <summary>就地更新嵌套容器头部摘要行。</summary>
        public bool TrySetSubAgentSummary(TimelineBlock block, string summary)
        {
            if (!_subAgentSummaryBlocks.TryGetValue(block, out var tb)) return false;
            tb.Text = summary ?? "";
            return true;
        }

        /// <summary>
        /// depute 结果落地后收掉与报告重复的尾帧文本子行（2026-10-04 用户反馈"内容/结论被结论遮挡"）。
        /// 子 run 的最终文本就是报告本身（SubAgentRunner finalReport = 末轮 assistant 正文），
        /// 直播期间它以 Text 子行流式展示（90px 尾部窗口）；报告一到结果框，这行就成了
        /// 同一内容的残缺复读——紧贴在完整报告上方，视觉上"内容被结论盖住、结论又说第二遍"。
        /// 判定：只收"最后一个子块且为 Text"（报告必是末轮、排在全部工具之后）；报告含其
        /// 尾部片段、或长度量级相当（隐私 SYN_N 视图会替换字面致 contains 失配，长度兜底）。
        /// 数据与 UI 同步移除（字典/子面板），避免后续全量 Rebuild 复活。
        /// </summary>
        public bool TryCollapseSubAgentReportEcho(TimelineBlock block, string report)
        {
            if (block?.SubAgentChildren == null || block.SubAgentChildren.Count == 0) return false;
            if (string.IsNullOrEmpty(report)
                || report.StartsWith("[ERROR]", StringComparison.Ordinal)) return false;
            var last = block.SubAgentChildren[block.SubAgentChildren.Count - 1];
            if (last.Type != TimelineBlockType.Text || string.IsNullOrEmpty(last.TextContent)) return false;
            // 码点安全的尾段比对（截 40 字符；高代理不落在起点，防劈开代理对致 contains 恒假）
            int start = last.TextContent.Length - 40;
            if (start > 0 && char.IsHighSurrogate(last.TextContent[start - 1])) start++;
            var tail = start <= 0 ? last.TextContent : last.TextContent.Substring(start);
            bool echo = report.IndexOf(tail, StringComparison.Ordinal) >= 0
                || report.Length >= last.TextContent.Length * 0.6;
            if (!echo) return false;
            block.SubAgentChildren.RemoveAt(block.SubAgentChildren.Count - 1);
            if (_subAgentChildRows.TryGetValue(last, out var row))
            {
                if (_subAgentChildPanels.TryGetValue(block, out var panel) && row.Root != null)
                    panel.Children.Remove(row.Root);
                _subAgentChildRows.Remove(last);
            }
            return true;
        }

        /// <summary>
        /// 折叠态直播行（同思考卡直播行机制）：记录最新活动行并驱动 CreateCollapsibleBlock 的
        /// livePreview 槽——卡片展开时不显示（正文已是子面板），折叠时显示一行当前活动。
        /// </summary>
        public void UpdateSubAgentLiveLine(TimelineBlock block, string line)
        {
            _subAgentLastLine[block] = line;
            if (_subAgentLiveSlots.TryGetValue(block, out var slot) && !block.ToolExpanded)
                slot.Show(line);
        }

        internal static string SubAgentShortToolName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            return name.StartsWith("excel_", StringComparison.Ordinal) ? name.Substring(6) : name;
        }

        /// <summary>尾部窗口：取文本最后 maxLen 字符（码点安全），前缀省略号表示截断。</summary>
        private static string SubAgentTail(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLen) return text ?? "";
            int start = text.Length - maxLen;
            // 高代理不能落在窗口起点（会劈开代理对）
            if (start > 0 && char.IsHighSurrogate(text[start - 1])) start++;
            return "…" + text.Substring(start);
        }

        // 合并组内单次调用的一节：#N 行 + 参数块(换行展示，可按成败着色) + 结果框。
        // 结果框同时按 block 键登记进 _toolResultTextBoxes（最新一节胜出），
        // 使进度/结果增量更新无需感知组结构。
        private UIElement BuildToolSubSection(TimelineBlock block, ToolSubCall sub, int index,
            ChatAppearanceSettings cfg, FontFamily toolFontFamily, double resultFontSize, bool addTopGap)
        {
            var section = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = addTopGap ? new Thickness(0, cfg.CardGapPx > 0 ? cfg.CardGapPx : 6, 0, 0) : new Thickness(0)
            };
            var headerBrush = Darken(cfg.TextBrush, 0.15);
            var contentWeight = ResolveContentWeight(cfg);
            var contentBrush = IsContentFaded(cfg) ? FadeContentBrush(headerBrush, FadedOpacity(cfg)) : headerBrush;
            var header = new TextBlock
            {
                Text = "#" + index,
                FontSize = Math.Max(10, resultFontSize - 1),
                FontWeight = contentWeight,
                FontFamily = toolFontFamily ?? ChatFonts.Code,
                Foreground = headerBrush,
                Margin = new Thickness(0, 0, 0, 2)
            };
            // 参数不与 #N 挤一行截断：单独成块按卡片宽度自然换行（run_command 显示命令本体），
            // 原始参数挂 ToolTip。
            Action<bool> setStatus = isError =>
            {
                var brush = isError && cfg.ToolErrorBrush != null ? cfg.ToolErrorBrush : contentBrush;
                header.Foreground = brush;
            };
            _toolSubStatusSetters[sub] = setStatus;
            if (string.Equals(sub.Status, "error", StringComparison.OrdinalIgnoreCase))
                setStatus(true);
            // 文件编辑卡的合并组分节：#N/参数之后给该次编辑的 文件+查看改动+打开文件
            var subFileActions = BuildFileEditActions(block.ToolName, sub.Arguments, cfg);
            if (subFileActions != null) section.Children.Add(subFileActions);

            var resultBox = CreateReadOnlyTextBox(ComposeToolBodyText(block.ToolName, sub.Arguments, sub.Result), cfg.TextBrush, toolFontFamily, resultFontSize);
            ApplyContentWeight(resultBox, cfg);
            resultBox.Margin = new Thickness(0);
            resultBox.ToolTip = sub.Arguments;
            // 增量追加（TryAppendToolSubCall）也走这里：结果框按模型换行态初始化。
            ApplyCardWrap(block, resultBox, cfg.IsDark);
            _toolSubResultBoxes[sub] = resultBox;
            // block 键指向最新一节的结果框：TryUpdateToolResult 的进度更新直接落到当前调用。
            _toolResultTextBoxes[block] = resultBox;

            section.Children.Add(header);
            section.Children.Add(resultBox);
            return section;
        }

        // 工具卡片标题(2026-10-09 终稿二轮,用户裁定):「本地化工具名 + 工具词 + 主参数」——
        // "读取文件 Read src/a.cs"、"编辑 Edit src/b.cs"、"列出目录 ls src/c"(ls 缺省 path= 工作目录);
        // 其余工具中文名+参数摘要("搜索文件内容 $")。展开态一律只留中文标题(详细命令在卡内正文,
        // 标题去重)。×N 合并与 emoji 前缀维持本端配置;编辑卡富标题为卡内信息区,保留。
        private string ComposeToolCardTitle(TimelineBlock block, ChatAppearanceSettings cfg)
        {
            string titleText = block.ToolDisplayName ?? ToolDisplayResolver.ResolveToolTitle(block.ToolName, cfg.UiCulture);
            if (string.IsNullOrEmpty(titleText)) titleText = "Tool";
            var name = WinAgent.Core.Tools.ToolDispatcher.CanonicalizeToolName(block.ToolName ?? "");
            if (block.ToolCallCount == 1 && !block.ToolExpanded)
            {
                var fe = new FileEditArgs();
                if ((name == "read" || name == "edit")
                    && TryParseFileEditArgs(block.ToolName, block.ToolArguments, fe)
                    && !string.IsNullOrEmpty(fe.Path))
                    titleText += (name == "read" ? "  Read " : "  Edit ") + FormatWorkspaceRelPath(fe.Path);
                else if (name == "ls")
                    titleText += "  ls " + FormatWorkspaceRelPath(DigestArgValue(block.ToolArguments, "path") ?? ".");
                else
                {
                    // 其余工具统一「中文 + 工具词 + 主参数」(2026-10-09 用户裁定):
                    // "按模式查找文件 glob src/**/*.cs"、"搜索文件内容 grep $";无摘要仅工具词。
                    // run_command 特例:中文名"运行命令"即工具词直译,不重复拼(2026-10-09)。
                    var digest = FormatToolArgsDigest(block.ToolName, block.ToolArguments, false);
                    if (name == "run_command")
                        titleText += string.IsNullOrEmpty(digest) ? "" : " " + digest;
                    else
                        titleText += " " + name + (string.IsNullOrEmpty(digest) ? "" : " " + digest);
                }
            }
            if (block.ToolCallCount > 1) titleText += " ×" + block.ToolCallCount;
            return (cfg.ToolHeaderShowEmoji ? "\U0001F527 " : "") + titleText;
        }

        /// <summary>按参数名取字符串参数值(JSON);非 JSON/缺失返回 null。标题行 ls 路径用。</summary>
        private static string DigestArgValue(string arguments, string paramName)
        {
            if (string.IsNullOrWhiteSpace(arguments)) return null;
            try
            {
                using (var doc = JsonDocument.Parse(arguments))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty(paramName, out var v)
                        && v.ValueKind == JsonValueKind.String)
                        return v.GetString();
                }
            }
            catch { }
            return null;
        }

        /// <summary>工作区相对路径(ZCode app-tool-path-display.ts 同款):工作区内→相对短路径,
        /// 逃逸(..)/无根→绝对路径原样;相对入参原样(本就是工作区口径)。netfx 无 GetRelativePath,
        /// 用 OrdinalIgnoreCase 前缀剥离。</summary>
        internal static string FormatWorkspaceRelPath(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;
            try
            {
                if (!System.IO.Path.IsPathRooted(raw)) return raw; // 相对入参即工作区口径,原样
                var root = CodeTools.EffectiveRoot;
                if (string.IsNullOrEmpty(root)) return raw;
                var rootPrefix = root.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
                if (raw.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var rel = raw.Substring(rootPrefix.Length);
                    return rel.Length == 0 ? "." : rel;
                }
                return raw; // 工作区外:绝对路径原样
            }
            catch { return raw; }
        }

        // 分节参数的紧凑展示：只压掉多余空白（换行块自身按宽度折行，不再按字数截断），
        // 原始未压缩参数挂在 ToolTip 上。
        private static string CompactToolSubArgs(string arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments)) return "";
            return System.Text.RegularExpressions.Regex.Replace(arguments, @"\s+", " ").Trim();
        }

        /// <summary>工具卡参数摘要（ZCode 口径：卡片里要能看到"执行了什么"，2026-10-04）：
        /// run_command 提取 command 本体（而不是整段 JSON）、路径类工具提取 path/file/dir、
        /// 搜索类提取 pattern/query；取不到时 allowJsonFallback=true 回退紧凑 JSON（正文用），
        /// false 返回 null（标题用——JSON 噪声不进折叠标题）。完整原始参数由调用方挂 ToolTip。</summary>
        internal static string FormatToolArgsDigest(string toolName, string arguments)
            => FormatToolArgsDigest(toolName, arguments, true, out _);

        internal static string FormatToolArgsDigest(string toolName, string arguments, bool allowJsonFallback)
            => FormatToolArgsDigest(toolName, arguments, allowJsonFallback, out _);

        internal static string FormatToolArgsDigest(string toolName, string arguments, bool allowJsonFallback, out bool isCommand)
        {
            isCommand = false;
            if (string.IsNullOrWhiteSpace(arguments)) return "";
            string cmd = null, path = null, pattern = null;
            try
            {
                using (var doc = JsonDocument.Parse(arguments))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var p in doc.RootElement.EnumerateObject())
                        {
                            if (p.Value.ValueKind != JsonValueKind.String) continue;
                            var v = p.Value.GetString();
                            if (string.IsNullOrEmpty(v)) continue;
                            if (p.Name.Equals("command", StringComparison.OrdinalIgnoreCase)) cmd ??= v;
                            else if (p.Name.Equals("pattern", StringComparison.OrdinalIgnoreCase)
                                  || p.Name.Equals("query", StringComparison.OrdinalIgnoreCase)) pattern ??= v;
                            else if (p.Name.Equals("path", StringComparison.OrdinalIgnoreCase)
                                  || p.Name.Equals("file", StringComparison.OrdinalIgnoreCase)
                                  || p.Name.Equals("dir", StringComparison.OrdinalIgnoreCase)
                                  || p.Name.Equals("directory", StringComparison.OrdinalIgnoreCase)
                                  || p.Name.Equals("target", StringComparison.OrdinalIgnoreCase)) path ??= v;
                        }
                    }
                }
            }
            catch { /* 非 JSON 参数原样走紧凑回退 */ }
            if (!string.IsNullOrEmpty(cmd)) { isCommand = true; return CompactToolSubArgs(cmd); }
            // pattern 优先于 path(2026-10-09):grep 同时带 pattern+path 时标题应显示搜索词
            // ("搜索文件内容 $")而非路径——搜什么比在哪搜更是"主参数"。
            if (!string.IsNullOrEmpty(pattern)) return CompactToolSubArgs(pattern);
            if (!string.IsNullOrEmpty(path)) return CompactToolSubArgs(path);
            return allowJsonFallback ? CompactToolSubArgs(arguments) : null;
        }

        /// <summary>工具卡参数摘要块：参数行（等宽字体、按卡片宽换行），ToolTip 挂完整原始参数。
        /// 单次调用卡与合并组分节共用，保证两种形态都能看到本次执行的内容。
        /// 命令类摘要加终端提示符前缀（"$ git status"，2026-10-05 用户定稿）——仅 command
        /// 参数提取的摘要加；路径/搜索词/JSON 回退不加。折叠标题不加（标题与正文分工）。</summary>
        private static FrameworkElement BuildToolArgsBlock(string toolName, string arguments, ChatAppearanceSettings cfg,
            FontFamily toolFontFamily, double resultFontSize, FontWeight contentWeight, Brush contentBrush)
        {
            // 2026-10-09 终稿:展开态首行=等效终端命令(ToolInvocationToCommandLine:每工具翻译
            // 成对应 CLI,如 "grep '$' src --include='*.cs' -c");无法翻译回落参数 JSON。
            // 可选中复制:只读 TextBox 替代 TextBlock(TextBlock 不支持选择)。超长截断,
            // ToolTip 悬挂完整原始参数。
            var line = ToolInvocationToCommandLine(toolName, arguments);
            if (string.IsNullOrEmpty(line)) return null;
            if (line.Length > 2000) line = line.Substring(0, 2000) + " …(截断,悬停见全文)";
            return new System.Windows.Controls.TextBox
            {
                Text = line,
                IsReadOnly = true,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                FontSize = Math.Max(10, resultFontSize - 1),
                FontFamily = toolFontFamily ?? ChatFonts.Code,
                FontWeight = contentWeight,
                Foreground = contentBrush,
                TextWrapping = TextWrapping.Wrap,
                ToolTip = arguments,
                Margin = new Thickness(0, 0, 0, 2)
            };
        }

        /// <summary>工具调用 → 等效终端命令行(2026-10-09 用户裁定:展开首行显示终端中对应的命令,
        /// 不是参数 JSON)。经典 CLI 语义翻译;SQL 类工具(sql_query/sql_execute)显示原样
        /// 格式化 SQL(2026-10-28);无法翻译的工具回落 "$ {压缩 JSON}"。</summary>
        internal static string ToolInvocationToCommandLine(string toolName, string arguments)
        {
            var name = WinAgent.Core.Tools.ToolDispatcher.CanonicalizeToolName(toolName ?? "");
            string Arg(string key)
            {
                try
                {
                    using (var doc = JsonDocument.Parse(arguments ?? "{}"))
                        if (doc.RootElement.ValueKind == JsonValueKind.Object
                            && doc.RootElement.TryGetProperty(key, out var v))
                            return v.ValueKind == JsonValueKind.String ? v.GetString()
                                : v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False
                                    ? v.GetBoolean().ToString().ToLowerInvariant() : v.GetRawText();
                }
                catch { }
                return null;
            }
            string Rel(string p) => p == null ? null : FormatWorkspaceRelPath(p);
            string Q(string s) => s != null && s.IndexOf(' ') >= 0 ? "\"" + s + "\"" : s;

            switch (name)
            {
                case "run_command":
                    var cmd = Arg("command");
                    return cmd == null ? null : "$ " + CompactToolSubArgs(cmd);
                case "grep":
                    var sb = new System.Text.StringBuilder("grep");
                    if (Arg("ignoreCase") == "true") sb.Append(" -i");
                    var mode = Arg("output_mode");
                    if (mode == "count") sb.Append(" -c");
                    else if (mode == "files_with_matches") sb.Append(" -l");
                    var pat = Arg("pattern");
                    if (pat != null) sb.Append(" ").Append(Q(pat));
                    var gp = Rel(Arg("path"));
                    if (gp != null) sb.Append(" ").Append(gp);
                    var gg = Arg("glob");
                    if (gg != null) sb.Append(" --include=").Append(Q(gg));
                    var hl = Arg("head_limit");
                    if (hl == "0") sb.Append(" --unlimited");
                    return "$ " + sb.ToString();
                case "glob":
                    return "$ find " + (Rel(Arg("path")) ?? ".") + " -name " + Q(Arg("pattern") ?? "*");
                case "read":
                    var rp = Rel(Arg("file_path"));
                    if (rp == null) break;
                    var off = Arg("offset"); var lim = Arg("limit");
                    int o = 0, l = 0; bool hasWin = int.TryParse(off, out o) && int.TryParse(lim, out l);
                    if (hasWin && o > 1)
                        return "$ sed -n '" + o + "," + (o + l - 1) + "p' " + rp;
                    return "$ cat " + rp;
                case "edit": return "$ edit " + (Rel(Arg("file_path")) ?? "");
                case "write": return "$ write " + (Rel(Arg("file_path")) ?? "");
                case "ls": return "$ ls " + (Rel(Arg("path")) ?? ".");
                case "mkdir": return "$ mkdir -p " + (Rel(Arg("path")) ?? "");
                case "delete": return "$ rm -rf " + (Rel(Arg("path")) ?? "");
                case "web_fetch": return "$ curl " + (Arg("url") ?? "");
                case "web_search": return "$ web_search " + Q(Arg("query") ?? "");
                case "sql_query":
                case "sql_execute":
                    // SQL 类工具的参数主体是多行 T-SQL 代码而非终端命令(2026-10-28 用户裁定:
                    // 卡片不显参数 JSON):正文原样显示格式化 SQL——保留换行/缩进,不走单行压缩
                    // (CompactToolSubArgs 的 \s+→空格会毁掉语句结构,JSON 回退则把换行转义成字面
                    // \n),也不加 $ 提示符(代码不是命令);错误结果(// ERROR: …)由
                    // ComposeToolBodyText 换行拼在其后。use_editor=true 时无 sql 参数,给等效
                    // 命令示意;两者皆缺(缺参报错)返回 null——正文只显结果。
                    var sqlText = Arg("sql");
                    if (sqlText != null) return sqlText.TrimEnd();
                    return Arg("use_editor") == "true" ? "$ sql_execute --use-editor" : null;
            }
            // 回落:参数 JSON 压缩单行
            return string.IsNullOrWhiteSpace(arguments) ? null : "$ " + CompactToolSubArgs(arguments);
        }

        /// <summary>工具卡正文文本 = 等效终端命令 + 结果,同一控件可连续选择复制
        /// (2026-10-09 用户裁定:命令与结果跨控件无法连续选中)。ToolTip 挂完整原始参数。
        /// SQL 类工具(sql_query/sql_execute)例外(2026-10-28):正文首段是原样格式化 SQL
        /// (代码不是终端命令,无 $ 提示符),结果换行拼其后。</summary>
        internal static string ComposeToolBodyText(string toolName, string arguments, string result)
        {
            var cmd = ToolInvocationToCommandLine(toolName, arguments);
            var res = result ?? "";
            if (string.IsNullOrEmpty(cmd)) return res;
            return string.IsNullOrEmpty(res) ? cmd : cmd + "\n" + res;
        }

        private static FrameworkElement CreateAvatar(MessageItem msg)
        {
            bool isUser = msg.IsUser;
            var border = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(6),
                Background = isUser ? AvatarUserBrush : AvatarAiBrush,
                VerticalAlignment = VerticalAlignment.Center
            };

            border.Child = new TextBlock
            {
                Text = isUser ? "U" : "AI",
                Foreground = Brushes.White,
                FontSize = isUser ? 9 : 7.5,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };

            return border;
        }

        private static string FormatTimestamp(DateTime timestamp)
        {
            var local = timestamp.Kind == DateTimeKind.Utc ? timestamp.ToLocalTime() : timestamp;
            return local.ToString("yyyy-MM-dd HH:mm");
        }

        private static void CopyMessage(MessageItem msg)
        {
            var text = msg?.RawMarkdown;
            if (string.IsNullOrWhiteSpace(text) && msg?.Timeline != null)
                text = string.Join("\n", msg.Timeline.Where(x => x.Type == TimelineBlockType.Text).Select(x => x.TextContent ?? string.Empty));

            if (!string.IsNullOrEmpty(text))
                CardIconButtons.TrySetClipboardText(text);
        }

        // 卡片正文换行态落地：wrap → Wrap；否则 NoWrap + 横向浮层滚动条（与代码卡同款，
        // 见 CardIconButtons）。BodyWrap==null（未设置的新卡）取会话偏好（思考/工具卡默认换行）。
        // 注意：CreateReadOnlyTextBox 默认 HorizontalScrollBarVisibility=Disabled，
        // 不换行时必须同时切到 Auto，否则只挂样式不出滚动条、长行被直接裁掉。
        private static void ApplyCardWrap(TimelineBlock block, TextBox box, bool isDark)
        {
            bool wrap = block == null || (block.BodyWrap ?? CardIconButtons.ProseWrapChoice);
            box.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
            box.HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            if (!wrap) CardIconButtons.ApplyHorizontalScrollBar(box, isDark);
        }

        // 换行态联动卡片底部留白（用户反馈：不换行时滚动条行已占下部空间，底部 22px 叠加显得下重头轻）：
        // 换行底 22（与顶部对称），不换行底 10。沿确定性父链从正文 TextBox 向上找名为
        // CardBodyOverlay 的 Grid（BuildBodyCard 中创建），其父即 bodyInner——就地只改底部值，
        // 不动外层卡片结构。找不到（非卡片正文等）静默跳过。
        private static void SyncBodyBottomPadding(TextBox box, bool wrap)
        {
            DependencyObject node = box;
            while (node != null)
            {
                if (node is Grid g && g.Name == "CardBodyOverlay")
                {
                    if (g.Parent is Border bodyInner)
                    {
                        var p = bodyInner.Padding;
                        bodyInner.Padding = new Thickness(p.Left, p.Top, p.Right, wrap ? 22 : 10);
                    }
                    return;
                }
                node = VisualTreeHelper.GetParent(node);
            }
        }


        // ── 卡片内容字重三态（2026-10-01 用户定稿）：与标题行同款语义——
        // bold=加粗 / light=常规字重+文字按主题透明 / normal=常规（空值=常规）。
        // 2026-10-04 用户定稿：变淡透明度暗黑 0.4、明亮 0.6（明亮底浅，同透明度观感更淡）。
        // 2026-10-07 用户定稿：明亮 0.6 观感太淡，先调 0.7 仍偏淡，终定 0.9。
        private static FontWeight ResolveContentWeight(ChatAppearanceSettings cfg)
        {
            return string.Equals(cfg.ToolContentFontWeight, "bold", StringComparison.OrdinalIgnoreCase)
                ? FontWeights.Bold : FontWeights.Normal;
        }

        /// <summary>卡片内容"变淡"档（思考正文/工具参数结果）透明度：暗黑 0.4，明亮 0.9（2026-10-07 用户定稿）。
        /// 仅内容档用此值；标题行档已拆分到 HeaderFadedOpacity（2026-10-12），两者独立调参互不影响。</summary>
        private static double FadedOpacity(ChatAppearanceSettings cfg)
        {
            return cfg != null && cfg.IsDark ? 0.4 : 0.9;
        }

        /// <summary>标题行"变淡"档透明度：明亮 0.40 / 暗黑 0.30（2026-10-12 对齐 ZCode CLI 实测）。
        /// 实测依据（ZCode CLI 截图像素采样，两主题独立实测）：
        /// 明亮 标题#A4A4A4 = 0.4×正文#262626 + 0.6×底#F8F8F8（164 = 38×0.4+248×0.6 精确成立）；
        /// 暗黑 标题#4F4F4F = 0.3×正文#D4D4D4 + 0.7×底#161616（79 = 0.3×212+0.7×22 三通道精确成立）。
        /// α 语义 = 标题行对比度相对正文对比度的比值（非绝对色值）；两主题比率不同，勿互相套用。
        /// 前提校验已过：本源明亮/暗黑预设的标题基色与正文基色相同（#1D1D1F / #E8E8EC，见
        /// SettingsViewModel 两套预设），基色相同+同底色时"对比度比 ≡ α"为恒等式，α 可直接迁移；
        /// 若日后标题基色与正文分道（ToolHeaderTextColor ≠ TextBrush），需按
        /// α = 0.40×(bg−正文基色)/(bg−标题基色)（明亮）/ 0.30 同式（暗黑）换算后再填。
        /// 折叠箭头跟随标题同档（CreateCardHeader 内同步取本值）。</summary>
        private static double HeaderFadedOpacity(ChatAppearanceSettings cfg)
        {
            return cfg != null && cfg.IsDark ? 0.3 : 0.4;
        }

        private static bool IsContentFaded(ChatAppearanceSettings cfg)
        {
            return string.Equals(cfg.ToolContentFontWeight, "light", StringComparison.OrdinalIgnoreCase);
        }

        private static Brush FadeContentBrush(Brush brush, double opacity)
        {
            if (brush == null) return brush;
            try { var f = brush.Clone(); f.Opacity = opacity; f.Freeze(); return f; }
            catch { return brush; }
        }

        /// <summary>内容文本框（思考正文/工具结果）套用字重三态：变淡档换按主题透明的前景。</summary>
        private static void ApplyContentWeight(TextBox box, ChatAppearanceSettings cfg)
        {
            if (box == null) return;
            box.FontWeight = ResolveContentWeight(cfg);
            if (IsContentFaded(cfg)) box.Foreground = FadeContentBrush(box.Foreground, FadedOpacity(cfg));
        }

        private static TextBox CreateReadOnlyTextBox(string text, Brush foreground, FontFamily fontFamily, double fontSize = 13.5)
        {
            var tb = new TextBox
            {
                Text = text ?? string.Empty,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = foreground,
                FontSize = fontSize,
                // Default to the composite body font (YaHei + emoji/symbol fallback)
                // so streaming text and emoji render in colour instead of as boxes.
                FontFamily = fontFamily ?? ChatFonts.Body,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                IsTabStop = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            AttachClickToFocus(tb);
            AttachFastCopy(tb);
            return tb;
        }

        private static Button CreateCopyButton(string label, Action onClick, ChatAppearanceSettings cfg = null)
        {
            bool dark = cfg != null && cfg.IsDark;
            var button = new Button
            {
                Content = label,
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(dark ? Color.FromRgb(0x4A, 0x4A, 0x55) : Color.FromRgb(0xD1, 0xD5, 0xDB)),
                Background = new SolidColorBrush(dark ? Color.FromRgb(0x2A, 0x2A, 0x32) : Color.FromRgb(0xF8, 0xFA, 0xFC)),
                Foreground = new SolidColorBrush(dark ? Color.FromRgb(0xE8, 0xE8, 0xEC) : Color.FromRgb(0x37, 0x41, 0x51)),
                Cursor = System.Windows.Input.Cursors.Hand,
                Focusable = false,
                FocusVisualStyle = null
            };
            ApplyFlatButtonTemplate(button);
            button.Click += (_, __) => onClick?.Invoke();
            return button;
        }

        private static RichTextBox CreateReadOnlyRichTextBox(FlowDocument document)
        {
            var rtb = new RichTextBox
            {
                IsReadOnly = true,
                IsDocumentEnabled = true,
                IsUndoEnabled = false,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                IsTabStop = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            rtb.Document = document ?? new FlowDocument();
            AttachClickToFocus(rtb);
            AttachFastCopy(rtb);
            // 关键：RichTextBox 默认样式会在布局期把文档 PagePadding 覆盖成 5,0,5,0，
            // 使实际内容排版区比 PageWidth 窄 10px。表格按 PageWidth 规划列宽，这 10px
            // 差距会导致表格超宽、最右外框被 FlowDocument 裁切(右边框消失的根因)。
            // 构造时/赋值时设置都会被布局期覆盖，必须在第一次布局完成后(Loaded 事件)重置
            // PagePadding=0，让内容排版区真正等于 PageWidth，与表格列宽规划一致。
            rtb.Loaded += (s, _) =>
            {
                if (s is RichTextBox box && box.Document != null)
                {
                    box.Document.PagePadding = new Thickness(0);
                    box.InvalidateMeasure();
                }
            };
            return rtb;
        }

        // ── 选区保存/恢复助手 ──
        // ElementHost(WPF-in-WinForms)焦点互操作：鼠标点击 WPF 文本控件时焦点不一定跨
        // HWND 边界进入 WPF 岛 → 拖选启动不了。统一在 PreviewMouseLeftButtonDown 抢焦点。
        // 同时设置 IBeam 光标和蓝色选区高亮(对标系统选中色)，提示并强化"可选"体验。TextBox/RichTextBox 通用。
        private static readonly Brush SelectionHighlightBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4)));

        private static void AttachClickToFocus(TextBoxBase tb)
        {
            if (tb == null) return;
            tb.Focusable = true;
            tb.Cursor = Cursors.IBeam;
            tb.SelectionBrush = SelectionHighlightBrush;
            tb.PreviewMouseLeftButtonDown += (s, _) =>
            {
                if (!(s is TextBoxBase box) || box.IsKeyboardFocusWithin) return;

                // ElementHost(WPF-in-WinForms)焦点互操作：WPF 岛未持 Win32 焦点时，
                // 点击文本控件需先建立焦点才能交互。但同步调 Focus() 会打断 RichTextBox
                // 原生选区启动——Focus 在 Preview 阶段同步执行会取消当前鼠标事件的后继
                // 路由，RichTextBox.OnMouseLeftButtonDown 不再执行，左键拖选失效
                //（TextBox 不受影响，故两者症状不同）。
                // 解法：按控件类型分派。
                if (box is RichTextBox)
                {
                    // RichTextBox：让当前鼠标事件先完整路由(OnMouseLeftButtonDown 启动选区)，
                    // 再异步建立焦点。这样左键拖选与焦点激活互不干扰。
                    var rtb = (RichTextBox)box;
                    rtb.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!rtb.IsKeyboardFocusWithin) { rtb.Focus(); Keyboard.Focus(rtb); }
                    }), DispatcherPriority.Input);
                }
                else
                {
                    // TextBox(thinking/tool 卡片)：同步聚焦即可，且经实测此路径拖选正常。
                    box.Focus();
                    Keyboard.Focus(box);
                }
            };
        }

        // ── 快速复制：绕过 WPF Clipboard 的 OLE 互操作层 ──
        // WPF 内置 ApplicationCommands.Copy 走 OLE 剪贴板，在 Excel 进程内会与 Excel
        // 自身的剪贴板监听链竞争，导致右键菜单的"复制"命令执行缓慢——菜单要等命令
        // 完成才关闭，表现为"点复制后菜单消失很慢"。
        // 改为拦截 Copy 命令，用 Win32 OpenClipboard/SetClipboardData 直接写入，
        // 绕过 OLE 层，命令立即返回，菜单即时关闭。
        private static void AttachFastCopy(TextBoxBase tb)
        {
            if (tb == null) return;
            tb.CommandBindings.Add(new CommandBinding(
                ApplicationCommands.Copy,
                (s, e) =>
                {
                    string text = GetSelectedText(tb);
                    if (!string.IsNullOrEmpty(text))
                        FastClipboardSetText(text);
                    e.Handled = true;  // 阻止内置 OLE 路径
                },
                (s, e) => { e.CanExecute = HasSelection(tb); }));
        }

        // internal：ChatHostControl 右键菜单「复制」取消息区当前选中文本时复用（2026-10-27）。
        internal static bool HasSelection(TextBoxBase tb)
        {
            if (tb is TextBox t) return t.SelectionLength > 0;
            if (tb is RichTextBox r && r.Selection != null) return !r.Selection.IsEmpty;
            return false;
        }

        internal static string GetSelectedText(TextBoxBase tb)
        {
            if (tb is TextBox t) return t.SelectedText;
            if (tb is RichTextBox r && r.Selection != null && !r.Selection.IsEmpty)
                return new TextRange(r.Selection.Start, r.Selection.End).Text;
            return null;
        }

        // Win32 剪贴板 P/Invoke：直接写 CF_UNICODETEXT，不经 OLE。
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        private const uint CF_UNICODETEXT = 13;
        private const uint GMEM_MOVEABLE = 0x0002;

        // internal：ChatHostControl 右键菜单「复制」走同一快速通道（同剪贴板、同回退）。
        internal static void FastClipboardSetText(string text)
        {
            // 多次重试：Excel 可能正持有剪贴板锁，OpenClipboard 会失败。
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (!OpenClipboard(IntPtr.Zero))
                {
                    System.Threading.Thread.Sleep(10);
                    continue;
                }
                try
                {
                    EmptyClipboard();
                    // UTF-16：每字符 2 字节 + 终止符 2 字节。
                    byte[] bytes = Encoding.Unicode.GetBytes(text);
                    IntPtr hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(bytes.Length + 2));
                    if (hGlobal == IntPtr.Zero) return;
                    IntPtr pLock = GlobalLock(hGlobal);
                    if (pLock != IntPtr.Zero)
                    {
                        Marshal.Copy(bytes, 0, pLock, bytes.Length);
                        // 写终止符 \0\0(Unicode)。
                        Marshal.WriteInt16(pLock + bytes.Length, 0);
                    }
                    GlobalUnlock(hGlobal);
                    SetClipboardData(CF_UNICODETEXT, hGlobal);
                    return;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            // 全部失败 → 回退到 WPF Clipboard(慢但保证功能可用)，带剪贴板占用重试。
            CardIconButtons.TrySetClipboardText(text);
        }

        // 用逻辑树遍历找所有 TextBoxBase（重建后尚未布局时 VisualTree 不可靠）。
        private static IEnumerable<TextBoxBase> EnumerateTextBoxBasesLogical(DependencyObject root)
        {
            if (root == null) yield break;
            if (root is TextBoxBase tb) yield return tb;
            foreach (var child in LogicalTreeHelper.GetChildren(root))
            {
                if (child is DependencyObject d)
                {
                    foreach (var x in EnumerateTextBoxBasesLogical(d))
                        yield return x;
                }
            }
        }

        private static string GetFullText(TextBoxBase tb)
        {
            if (tb is TextBox t) return t.Text ?? string.Empty;
            if (tb is RichTextBox r && r.Document != null)
                return new TextRange(r.Document.ContentStart, r.Document.ContentEnd).Text;
            return string.Empty;
        }

        private static TextPointer TextPointerFromCharOffset(FlowDocument doc, int offset)
        {
            if (doc == null) return null;
            var ptr = doc.ContentStart;
            int count = 0;
            while (ptr != null)
            {
                if (count == offset) return ptr;
                var next = ptr.GetNextInsertionPosition(LogicalDirection.Forward);
                if (next == null) break;
                // GetNextInsertionPosition 跨越的字符数 = [ptr,next) 区间 TextRange 长度。
                count += new TextRange(ptr, next).Text.Length;
                ptr = next;
            }
            // offset 落在文档末尾或越界 → 返回最后一个位置。
            return doc.ContentEnd;
        }

        // Rebuild 入口：捕获旧可视树中所有有选区的 TextBoxBase。
        // 只对定稿消息有意义（流式消息正文是 TextBlock，无 TextBoxBase 可选区），但统一调用无副作用。
        private void CaptureSelections()
        {
            _pendingSelections = null;
            try
            {
                if (Child == null || _vm == null || _vm.IsStreaming) return;
                var caps = new List<SelCapture>();
                foreach (var tb in EnumerateTextBoxBasesLogical(Child))
                {
                    if (tb is TextBox t)
                    {
                        int selLen = t.SelectionLength;
                        if (selLen <= 0) continue;
                        caps.Add(new SelCapture
                        {
                            FullText = t.Text ?? string.Empty,
                            SelectedText = t.SelectedText ?? string.Empty,
                            Start = t.SelectionStart,
                            Length = selLen,
                            IsRich = false
                        });
                    }
                    else if (tb is RichTextBox r && r.Document != null)
                    {
                        var selRange = r.Selection;
                        if (selRange == null || selRange.IsEmpty) continue;
                        var fullRange = new TextRange(r.Document.ContentStart, r.Document.ContentEnd);
                        var prefixRange = new TextRange(r.Document.ContentStart, selRange.Start);
                        var selectedRange = new TextRange(selRange.Start, selRange.End);
                        int startOffset = prefixRange.Text.Length;
                        caps.Add(new SelCapture
                        {
                            FullText = fullRange.Text,
                            SelectedText = selectedRange.Text,
                            Start = startOffset,
                            End = startOffset + selectedRange.Text.Length,
                            IsRich = true
                        });
                    }
                }
                if (caps.Count > 0) _pendingSelections = caps;
            }
            catch (Exception ex) { AppLogger.Warn($"CaptureSelections failed: {ex.Message}"); }
        }

        // Rebuild 出口：在新可视树中按全文匹配恢复选区。
        private void RestoreSelections()
        {
            if (_pendingSelections == null || _pendingSelections.Count == 0) { _pendingSelections = null; return; }
            try
            {
                foreach (var tb in EnumerateTextBoxBasesLogical(Child))
                {
                    if (_pendingSelections.Count == 0) break;
                    string full = GetFullText(tb);
                    if (string.IsNullOrEmpty(full)) continue;
                    // 全文匹配定位对应控件；匹配后从 pending 移除（同名文本可能多条，按序消耗）。
                    int idx = _pendingSelections.FindIndex(c => c.FullText == full);
                    if (idx < 0) continue;
                    var cap = _pendingSelections[idx];
                    _pendingSelections.RemoveAt(idx);
                    if (!cap.IsRich && tb is TextBox t)
                    {
                        if (cap.Start >= 0 && cap.Length >= 0 && cap.Start + cap.Length <= t.Text.Length)
                            t.Select(cap.Start, cap.Length);
                    }
                    else if (cap.IsRich && tb is RichTextBox r && r.Document != null)
                    {
                        var p1 = TextPointerFromCharOffset(r.Document, cap.Start);
                        var p2 = TextPointerFromCharOffset(r.Document, cap.End);
                        if (p1 != null && p2 != null && p1.CompareTo(p2) <= 0)
                            r.Selection.Select(p1, p2);
                    }
                }
            }
            finally
            {
                _pendingSelections = null;
            }
        }

        private UIElement CreateCollapsibleBlock(
            string title,
            bool isExpanded,
            Brush chipBackground,
            Brush chipBorder,
            Brush titleBrush,
            Brush buttonBackground,
            Brush buttonHoverBackground,
            Brush bodyBackground,
            Brush bodyBorder,
            int topGap,
            int headerContentGap,
            bool fullWidthHeader,
            bool forceCollapseButton,
            ChatAppearanceSettings cfg,
            UIElement content,
            Action<bool> onToggle,
            Action<Action<bool>> registerExpander = null,
            Action<Action<string>, TextBlock> registerLivePreview = null,
            Action<Action<bool>> registerRunning = null,
            Action<Action<string>> registerTitleSetter = null,
            FrameworkElement floatingActions = null,
            bool bodyStartsWrapped = true,
            // ── 富标题扩展（编辑条目，2026-10-05；评审定稿声明式而非回调式 customizer）──
            // titleInlines：声明式分段（控件保留 TextBlock 所有权，SetTitleText 在富模式 no-op）；
            // titleSuffix：行尾右对齐元素（stats TextBlock）。
            // titleClick（2026-10-07 ZCode 式）：非 null 时点击标题行不再折叠/展开，改走该动作
            // （编辑条目=右侧 DiffPane 看文件变化；折叠/展开仍由 chevron 按钮承担）。
            // 三者默认 null，其余调用方零变化。
            IList<Inline> titleInlines = null,
            UIElement titleSuffix = null,
            Action titleClick = null)
        {
            var host = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = fullWidthHeader
                    ? HorizontalAlignment.Stretch
                    : HorizontalAlignment.Left,
                // 卡片顶部间距由调用方按"上一块是文字还是卡片"决定：
                // 文字→卡片 用 cardTextGap，卡片→卡片 用 cardGap，首块为 0。
                Margin = new Thickness(0, topGap, 0, 0)
            };
            bool expanded = isExpanded;
            Border bodyCard = null!;
            Button toggleButton = null!;

            var headerChip = new Border
            {
                // 填充色优先用配置；null 回退到调用方传入的派生色。
                Background = cfg.ToolHeaderFillBrush ?? chipBackground,
                BorderBrush = cfg.ToolHeaderBorderBrush,
                BorderThickness = new Thickness(cfg.ToolHeaderBorderWidth),
                CornerRadius = new CornerRadius(cfg.ToolHeaderCornerRadius),
                Padding = new Thickness(10, 4, 6, 4),
                // 占满时撑满可用宽度，否则按内容自然长度靠左
                HorizontalAlignment = fullWidthHeader
                    ? HorizontalAlignment.Stretch
                    : HorizontalAlignment.Left,
                Cursor = Cursors.Hand
            };
            // 标题行点击：titleClick 非空（编辑条目 ZCode 式 2026-10-07）= 右侧看文件变化，
            // 不折叠/展开；其余卡片维持点击=折叠/展开。悬停提示动作语义（此前点击是折叠）。
            if (titleClick != null)
                headerChip.ToolTip = "点击在右侧查看文件改动";
            headerChip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (titleClick != null) titleClick();
                else Toggle();
            };

            // 统一折叠/展开入口：局部添加/移除正文，避免整条消息 Rebuild。
            // 同时锁定标题行的视口纵向位置：展开/折叠会让卡片高度变化，
            // 不锁定的话标题会随 ScrollViewer 自动滚动(尤其贴底时滚到底)而上下跳动。
            void SetExpanded(bool next)
            {
                if (expanded == next) return;
                if (next) StickyCollapseButton.CaptureExpandOffset();

                // 抑制主面板的尾随滚动，让卡片自己的锚定逻辑生效
                DependencyObject node = headerChip;
                while (node != null && !(node is ChatHostControl))
                    node = VisualTreeHelper.GetParent(node);
                (node as ChatHostControl)?.SuppressTailScrollOnce();

                var anchor = CaptureViewportAnchor(headerChip);
                expanded = next;
                onToggle?.Invoke(next);
                SetToggleButtonState(toggleButton, expanded);

                if (expanded)
                {
                    bool bodyCardNew = bodyCard == null;
                    bodyCard = bodyCard ?? BuildBodyCard();
                    if (content is System.Windows.Controls.TextBox diagTb)
                        WinAgent.Core.Services.AppLogger.Info(
                            $"[Expand] bodyCardNew={bodyCardNew} contentType=TextBox textLen={diagTb.Text?.Length ?? 0}");
                    if (!host.Children.Contains(bodyCard))
                        host.Children.Add(bodyCard);
                }
                else if (bodyCard != null)
                {
                    StickyCollapseButton.Unregister(bodyCard);
                    host.Children.Remove(bodyCard);
                }

                if (anchor != null)
                    RestoreViewportAnchor(anchor);
            }

            void Toggle()
            {
                SetExpanded(!expanded);
            }

            // 把展开 setter 暴露给调用方注册（程序化折叠用，如 tool auto 模式完成收起）。
            registerExpander?.Invoke(SetExpanded);

            // 标题行用 DockPanel（末位填充）：思考直播预览作为最后一个子元素占满剩余宽度
            // （StackPanel 无限宽下无法 Stretch/省略号，2026-09-30 用户要求占满整行改此结构）。
            var titleWrap = new DockPanel
            {
                LastChildFill = true,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };

            toggleButton = CreateToggleButton(expanded, Toggle, cfg);

            if (cfg.ToolHeaderCollapseLeft)
            {
                toggleButton.Margin = new Thickness(0, 0, 6, 0);
                DockPanel.SetDock(toggleButton, Dock.Left);
                titleWrap.Children.Add(toggleButton);
            }

            var titleFontSize = cfg.ToolHeaderFontSize > 0 ? cfg.ToolHeaderFontSize : 12;
            // 标题行字重三态（2026-09-30 用户定稿：变淡/常规/加粗；空值回退旧布尔开关）。
            // 变淡 = 常规字重 + 文字按主题透明（雅黑无 200 字面，字重方案改透明度模拟，2026-09-30；
            // 取值历史：2026-10-04 暗黑 0.4/明亮 0.6 → 2026-10-07 明亮 0.9（曾与内容档共用）→
            // 2026-10-12 对齐 ZCode CLI 实测拆独立档：明亮 0.40 / 暗黑 0.30，见 HeaderFadedOpacity）
            var titleWeight = FontWeights.Normal;
            if (string.Equals(cfg.ToolHeaderFontWeight, "bold", System.StringComparison.OrdinalIgnoreCase))
                titleWeight = FontWeights.Bold;
            else if (string.IsNullOrEmpty(cfg.ToolHeaderFontWeight) && cfg.ToolHeaderTextBold)
                titleWeight = FontWeights.Bold;
            var titleFaded = string.Equals(cfg.ToolHeaderFontWeight, "light", System.StringComparison.OrdinalIgnoreCase);
            Brush titleForeground = titleBrush;
            if (titleFaded)
            {
                var faded = titleBrush.Clone();
                faded.Opacity = HeaderFadedOpacity(cfg);
                faded.Freeze();
                titleForeground = faded;
                // 箭头(">")同样变淡：字形描边绑定按钮前景色，换同档透明前景即跟随
                // （2026-10-01 用户反馈：标题变淡后箭头仍是深灰）
                if (toggleButton.Foreground is System.Windows.Media.SolidColorBrush chev
                    && chev.CanFreeze)
                {
                    var chevFaded = new System.Windows.Media.SolidColorBrush(chev.Color) { Opacity = HeaderFadedOpacity(cfg) };
                    chevFaded.Freeze();
                    toggleButton.Foreground = chevFaded;
                }
            }
            FontFamily titleFont = !string.IsNullOrWhiteSpace(cfg.ToolHeaderFontFamily)
                ? new FontFamily(cfg.ToolHeaderFontFamily) : null;

            // emoji 表情单独缩小渲染
            var emojiEnd = title.IndexOf(' ');
            var hasEmoji = emojiEnd > 0 && char.ConvertToUtf32(title, 0) > 0xFFFF;
            var titleBlock = new TextBlock
            {
                FontSize = titleFontSize,
                FontWeight = titleWeight,
                Foreground = titleForeground,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            if (titleFont != null) titleBlock.FontFamily = titleFont;

            bool richTitle = titleInlines != null && titleInlines.Count > 0;
            if (richTitle)
            {
                // 富标题（编辑条目）：分段由控件统一物化——文件名分段未设本地前景（继承控件级
                // 标题色），运行流光/变淡仍覆盖该段；显式着色段（图标/标签/目录/stats）不参与。
                foreach (var inl in titleInlines)
                    titleBlock.Inlines.Add(inl);
            }
            else if (hasEmoji)
            {
                // emoji 前缀单独放大一号渲染（TitleEmojiScale）；
                // 2026-10-09 用户裁定：取消染蓝(继承控件级标题色;原 EmojiBrush 方案已否)。
                titleBlock.Inlines.Add(new Run(title.Substring(0, emojiEnd))
                {
                    FontSize = titleFontSize * TitleEmojiScale,
                });
                titleBlock.Inlines.Add(new Run(title.Substring(emojiEnd)));
            }
            else
            {
                titleBlock.Text = title;
            }
            DockPanel.SetDock(titleBlock, Dock.Left);
            titleWrap.Children.Add(titleBlock);

            // 标题延展到行尾（2026-10-04 用户定稿）：DockPanel 左停靠按期望宽测量（无约束），
            // 长摘要会把 ">" 挤出卡片——按行宽动态钳 MaxWidth（预留右侧箭头+运行态脉冲点
            // 约 40px），配 TextTrimming 行尾省略号。初值先给足，SizeChanged 后按实际行宽校准。
            // 行尾 stats 元素（编辑条目 +N −N）固定再预留 76px（"+9999 −9999" 上界——不用
            // LayoutUpdated 回读实宽：需"值变才赋值"守卫防布局循环，固定预留更简单）。
            double suffixReserve = titleSuffix != null ? 76 : 0;
            titleBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            titleBlock.MaxWidth = Math.Max(60, 480 - suffixReserve);
            titleWrap.SizeChanged += (s2, e2)
                => titleBlock.MaxWidth = Math.Max(60, e2.NewSize.Width - 40 - suffixReserve);

            // 标题就地更新 setter：合并组卡片调用次数变化(×N)时避免整卡重建。
            // 与初始标题同一套 emoji 缩放规则（首字符为 emoji 时单独缩小成 Run）。
            void SetTitleText(string next)
            {
                // 富标题不可文本化重置（Inlines.Clear() 会打掉分段）；编辑条目卡不注册
                // setter，此处 no-op 兜底防未来误注册。
                if (richTitle) return;
                if (string.IsNullOrEmpty(next) || string.Equals(titleBlock.Text, next)) return;
                var nextEmojiEnd = next.IndexOf(' ');
                bool nextHasEmoji = nextEmojiEnd > 0 && char.ConvertToUtf32(next, 0) > 0xFFFF;
                titleBlock.Inlines.Clear();
                if (nextHasEmoji)
                {
                    // 与初始标题同口径（2026-10-09 取消染蓝）
                    titleBlock.Inlines.Add(new Run(next.Substring(0, nextEmojiEnd))
                    {
                        FontSize = titleFontSize * TitleEmojiScale,
                    });
                    titleBlock.Inlines.Add(new Run(next.Substring(nextEmojiEnd)));
                }
                else
                {
                    titleBlock.Text = next;
                }
            }
            registerTitleSetter?.Invoke(SetTitleText);

            if (!cfg.ToolHeaderCollapseLeft)
            {
                // ">"紧跟标题文字之后（非行尾）：Dock.Left 且添加顺序在标题后；
                // 思考直播预览作为末位填充排在 ">" 之后占满剩余宽度（2026-09-30 用户定稿）
                toggleButton.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(toggleButton, Dock.Left);
                titleWrap.Children.Add(toggleButton);
            }

            // 行尾元素（编辑条目 stats +N −N，2026-10-05）：Dock.Right。承载性约束：必须加在
            // livePreviewText 之前——livePreviewText 是 titleWrap 的末位 fill 子元素（LastChildFill），
            // 若 stats 成为最后子元素会夺走 fill 身份，思考卡折叠直播预览的占满整行布局全局破坏。
            if (titleSuffix != null)
            {
                titleSuffix.Visibility = Visibility.Visible;
                DockPanel.SetDock(titleSuffix, Dock.Right);
                titleWrap.Children.Add(titleSuffix);
            }

            headerChip.Child = titleWrap;
            host.Children.Add(headerChip);

            // 标题"运行中"效果(ZCode 风格)：①标题前蓝色脉冲圆点(● 呼吸) ②斜向流光。
            // 状态去重：Flush 每 tick 都会调 SetRunning，状态不变时跳过，
            // 否则动画每 30ms 被重启一次永远走不完一个周期。
            bool runningApplied = false;
            TextBlock pulseDot = null;
            void SetRunning(bool running)
            {
                if (running == runningApplied) return;
                runningApplied = running;
                if (running)
                {
                    // ① 脉冲圆点：标题前加蓝色 ●，透明度 0.25↔1.0 呼吸(最醒目的运行指示)
                    if (pulseDot == null)
                    {
                        pulseDot = new TextBlock
                        {
                            Text = "\u25CF",
                            FontSize = titleFontSize * 0.6,
                            Foreground = FreezeBrush(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6))),
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 5, 0)
                        };
                        DockPanel.SetDock(pulseDot, Dock.Left);
                        titleWrap.Children.Insert(0, pulseDot);
                    }
                    pulseDot.BeginAnimation(UIElement.OpacityProperty,
                        new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(850))
                        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
                    // ② 斜向流光：底色压暗 16%、高光纯白，高光带左上→右下(45度)
                    Color baseColor = titleBrush is SolidColorBrush scb
                        ? scb.Color : Color.FromRgb(0x60, 0x5E, 0x5C);
                    byte D(byte c) => (byte)(c * 0.84);
                    var dim = Color.FromRgb(D(baseColor.R), D(baseColor.G), D(baseColor.B));
                    var shimmer = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, -0.5),
                        EndPoint = new Point(1, 0.5),
                        SpreadMethod = GradientSpreadMethod.Pad
                    };
                    shimmer.GradientStops.Add(new GradientStop(dim, 0.0));
                    shimmer.GradientStops.Add(new GradientStop(dim, 0.3));
                    shimmer.GradientStops.Add(new GradientStop(Colors.White, 0.5));
                    shimmer.GradientStops.Add(new GradientStop(dim, 0.7));
                    shimmer.GradientStops.Add(new GradientStop(dim, 1.0));
                    var sweep = new TranslateTransform(-1, 0);
                    shimmer.RelativeTransform = sweep;
                    titleBlock.Foreground = shimmer;
                    sweep.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(-1, 1, TimeSpan.FromMilliseconds(1300))
                        { RepeatBehavior = RepeatBehavior.Forever });
                }
                else
                {
                    if (pulseDot != null)
                    {
                        pulseDot.BeginAnimation(UIElement.OpacityProperty, null);
                        titleWrap.Children.Remove(pulseDot);
                        pulseDot = null;
                    }
                    titleBlock.Foreground = titleForeground;
                }
            }
            registerRunning?.Invoke(SetRunning);

            // 标题行内单行思考直播预览：仅"流式中+卡片折叠"时可见(由 Show 驱动)。
            // 排在"思考 ›"之后同一行且占满剩余宽度（2026-09-30 用户定稿：titleWrap 为
            // DockPanel 末位填充子元素，宽度受约束，NoWrap+尾部省略号天然生效）。
            // 样式：与标题同字号/常规字重/灰色(浅 #55555A,深色 MetaBrush)。
            var livePreviewText = new TextBlock
            {
                FontSize = titleFontSize,   // 与标题同字号（2026-10-01 用户定稿：原 0.92x 层级比例取消）
                FontWeight = FontWeights.Normal,
                Foreground = cfg.IsDark ? cfg.MetaBrush
                    : FreezeBrush(new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x5A))),
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Height = Math.Ceiling(titleFontSize * 1.4),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 4, 0),
                Visibility = Visibility.Collapsed
            };
            titleWrap.Children.Add(livePreviewText);
            // 逐字追加状态：记录已显示的"原文"和已追加到第几个字符。
            // Show 委托简化为纯 UI 写入：打字机状态(Offset/Displayed/Source)由 Flush 集中管理。
            // Show(null) 只隐藏不重置 slot 状态，便于展开再折叠时从断点继续追加。
            void ShowLivePreview(string line)
            {
                if (string.IsNullOrEmpty(line))
                {
                    livePreviewText.Visibility = Visibility.Collapsed;
                    livePreviewText.Text = null;
                }
                else
                {
                    livePreviewText.Text = line;
                    livePreviewText.Visibility = Visibility.Visible;
                }
            }
            registerLivePreview?.Invoke(ShowLivePreview, livePreviewText);
            //（预览已并入 titleWrap 标题行内，不再有独立的下方盒子——2026-09-30）

            Border BuildBodyCard()
            {
                // 预留首行空行（用户指定）：正文顶部留 18px 空带，漂浮动作区常驻其中。
                // 上下留白对称（用户反馈上部太空、下部太贴底）：文字距卡片顶 = 预留带18 +
                // 内边距顶4 = 22，距卡片底 = 内边距底22，两侧相等。
                if (content is FrameworkElement fe)
                    fe.Margin = floatingActions != null ? new Thickness(0, 18, 0, 0) : new Thickness(0);

                // 卡内漂浮动作区（换行/复制图标钮）：常驻悬浮在正文右上角的预留空行里。
                // overlay 命名：换行联动底部留白时沿父链定位 bodyInner（见 SyncBodyBottomPadding）。
                UIElement bodyContent = content;
                if (floatingActions != null)
                {
                    floatingActions.HorizontalAlignment = HorizontalAlignment.Right;
                    floatingActions.VerticalAlignment = VerticalAlignment.Top;
                    floatingActions.Margin = new Thickness(0, 2, 2, 0);
                    var overlay = new Grid { Name = "CardBodyOverlay" };
                    overlay.Children.Add(content);
                    overlay.Children.Add(floatingActions);
                    bodyContent = overlay;
                }

                // 卡片内容自然展开(不设 MaxHeight),跟随聊天 ScrollViewer 整体滚动。
                // 折叠三角按钮放在内容卡片左边线与内容的间隙中。
                // 填充色优先用配置；null 回退到调用方传入的派生色 bodyBackground。
                // forceCollapseButton=true 时无条件显示折叠按钮(思考卡片内容常较短，
                // 跳过阈值判定保证与工具卡片一致的收起体验)。
                bool showCollapse = forceCollapseButton || ShouldShowCollapseButton(content, cfg);
                Brush cardBg = cfg.ToolCardFillBrush ?? bodyBackground;
                // 有漂浮动作区的卡片（思考/工具）：内边距顶4底22，与 18px 预留带凑成上下各 22 对称留白；
                // 初始即不换行的卡底部按 10 算（滚动条行占掉下部空间，防下重头轻，
                // 用户反馈），运行期切换由 SyncBodyBottomPadding 就地改。
                var bodyPadding = floatingActions != null
                    ? (showCollapse
                        ? new Thickness(2, 4, 10, bodyStartsWrapped ? 22 : 10)
                        : new Thickness(10, 4, 10, bodyStartsWrapped ? 22 : 10))
                    : (showCollapse ? new Thickness(2, 8, 10, 8) : new Thickness(10, 8, 10, 8));
                var bodyInner = new Border
                {
                    // 正文卡底不再强制提亮：填充色（或派生回退色）原样生效（2026-10-04 用户定稿）。
                    Background = cardBg,
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(10),
                    Padding = bodyPadding,
                    HorizontalAlignment = fullWidthHeader
                        ? HorizontalAlignment.Stretch
                        : HorizontalAlignment.Left,
                    Child = bodyContent
                };

                // 左侧间隙内的折叠三角(∧)：视觉尺寸/描边与标题行展开三角(∨)一致，
                // 仅旋转方向不同(展开∨→折叠∧)。命中区保持较大便于点击。
                Border gapWrap = null;
                if (showCollapse)
                {
                    const string collapseChevron = "M 3 4 L 6 7 L 9 4";
                    var collapseGlyph = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse(collapseChevron),
                        StrokeThickness = 1.5,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round,
                        Width = 12,
                        Height = 10,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        // 字形贴命中区底部，便于把三角压到最后一行文字下方
                        VerticalAlignment = VerticalAlignment.Bottom,
                        // 展开态的标题三角旋转180°指向下(∨)；这里旋转180°变为指向上(∧)作"收起"
                        RenderTransform = new RotateTransform(180),
                        RenderTransformOrigin = new Point(0.5, 0.5)
                    };
                    collapseGlyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
                        new System.Windows.Data.Binding("Foreground")
                        { RelativeSource = new System.Windows.Data.RelativeSource(
                            System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });

                    // 命中区：固定中等大小(只在三角附近)，视觉三角仍保持小尺寸贴底。
                    // 不再拉满整张卡片高度——只在三角形周围一小圈区域可点即可。
                    var collapseBtn = new Button
                    {
                        Width = 24,
                        Height = 24,
                        Padding = new Thickness(0),
                        Margin = new Thickness(0, 0, 0, 3),
                        BorderThickness = new Thickness(0),
                        Background = Brushes.Transparent,
                        Foreground = new SolidColorBrush(cfg.IsDark ? Color.FromRgb(0xC0, 0xC0, 0xC8) : Color.FromRgb(0x55, 0x55, 0x55)),
                        Cursor = Cursors.Hand,
                        Focusable = false,
                        FocusVisualStyle = null,
                        Content = collapseGlyph,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        ToolTip = "收起",
                        Tag = "collapseBtn"
                    };
                    collapseBtn.Click += (_, e) => { e.Handled = true; SetExpanded(false); };
                    // 贴底模板：视觉三角坐落命中区底部(最后一行文字下方)，命中区透明铺满
                    collapseBtn.Template = CreateStretchBottomButtonTemplate();

                    // 折叠按钮专栏：宽度使三角中心与标题行展开三角水平对齐。
                    // 标题展开按钮中心 = headerChip padding(10) + 按钮14/2 = host x=17；
                    // 折叠按钮中心 = bodyCard left margin(8) + gapWrap 宽度/2，
                    // 取 gapWrap=18 → 8+9=17，二者中心重合。
                    gapWrap = new Border { Width = 18, Background = Brushes.Transparent };
                    gapWrap.Child = collapseBtn;
                }

                var bodyContentGrid = new Grid();
                if (gapWrap != null)
                {
                    bodyContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    bodyContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    Grid.SetColumn(gapWrap, 0);
                    Grid.SetColumn(bodyInner, 1);
                    bodyContentGrid.Children.Add(gapWrap);
                }
                else
                {
                    bodyContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    Grid.SetColumn(bodyInner, 0);
                }
                bodyContentGrid.Children.Add(bodyInner);

                var card = new Border
                {
                    Background = cardBg,
                    BorderBrush = cfg.ToolCardBorderBrush,
                    BorderThickness = new Thickness(cfg.ToolCardBorderWidth),
                    CornerRadius = new CornerRadius(cfg.ToolCardCornerRadius),
                    Padding = new Thickness(0),
                    Margin = new Thickness(8, headerContentGap, 0, 0),
                    HorizontalAlignment = fullWidthHeader
                        ? HorizontalAlignment.Stretch
                        : HorizontalAlignment.Left,
                    Child = bodyContentGrid
                };
                // 注册 sticky 浮动折叠按钮：卡片底部被滚出视口时自动浮到视口底部左侧
                if (showCollapse)
                {
                    card.Loaded += (_, __) =>
                        StickyCollapseButton.Register(card, () => SetExpanded(false),
                            cardBg, buttonHoverBackground, Darken(titleBrush, 0.08));
                    card.Unloaded += (_, __) =>
                        StickyCollapseButton.Unregister(card);
                }
                return card;
            }

            if (expanded)
            {
                bodyCard = BuildBodyCard();
                host.Children.Add(bodyCard);
            }
            return host;
        }

        private static bool ShouldShowCollapseButton(UIElement content, ChatAppearanceSettings cfg)
        {
            int threshold = Math.Max(0, cfg?.ToolCollapseButtonLineThreshold ?? 10);
            if (threshold == 0) return true;
            return EstimateContentLineCount(content) > threshold;
        }

        private static int EstimateContentLineCount(UIElement content)
        {
            string text = null;
            if (content is TextBox tb) text = tb.Text;
            else if (content is RichTextBox rtb)
            {
                var range = new System.Windows.Documents.TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
                text = range.Text;
            }
            else
            {
                return int.MaxValue;
            }

            if (string.IsNullOrEmpty(text)) return 1;

            const double charsPerLine = 46;
            int lines = 0;
            foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                double lineUnits = 0;
                foreach (char ch in rawLine)
                    lineUnits += IsWideChar(ch) ? 2 : 1;
                lines += Math.Max(1, (int)Math.Ceiling(lineUnits / charsPerLine));
            }
            return lines;
        }

        private static bool IsWideChar(char ch)
        {
            if (ch >= 0x1100 && ch <= 0x115F) return true;
            if (ch >= 0x2E80 && ch <= 0x303E) return true;
            if (ch >= 0x3040 && ch <= 0x33FF) return true;
            if (ch >= 0x3400 && ch <= 0x4DBF) return true;
            if (ch >= 0x4E00 && ch <= 0x9FFF) return true;
            if (ch >= 0xAC00 && ch <= 0xD7A3) return true;
            if (ch >= 0xF900 && ch <= 0xFAFF) return true;
            if (ch >= 0xFF00 && ch <= 0xFF60) return true;
            if (ch >= 0x20000 && ch <= 0x2FFFD) return true;
            return false;
        }

        private static Button CreateToggleButton(bool isExpanded, Action onClick, ChatAppearanceSettings cfg = null)
        {
            const string chevron = "M 3 4 L 6 7 L 9 4";
            var glyph = new System.Windows.Shapes.Path
            {
                Data = System.Windows.Media.Geometry.Parse(chevron),
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 12,
                Height = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = new RotateTransform(isExpanded ? 180 : -90),
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
                new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });

            var button = new Button
            {
                Width = 14,
                Height = 14,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(cfg != null && cfg.IsDark ? Color.FromRgb(0xC0, 0xC0, 0xC8) : Color.FromRgb(0x55, 0x55, 0x55)),
                Template = CreateTransparentButtonTemplate(),
                Cursor = Cursors.Hand,
                Focusable = false,
                FocusVisualStyle = null,
                Content = glyph
            };
            button.Click += (_, e) =>
            {
                e.Handled = true;
                onClick?.Invoke();
            };
            return button;
        }

        private static void SetToggleButtonState(Button button, bool isExpanded)
        {
            if (button?.Content is System.Windows.Shapes.Path glyph)
                glyph.RenderTransform = new RotateTransform(isExpanded ? 180 : -90);
        }

        private static void ApplyFlatButtonTemplate(Button button)
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            template.VisualTree = border;
            button.Template = template;
        }

        private static void ApplyRoundIconButtonTemplate(Button button, Brush hoverBackground)
        {
            var template = new ControlTemplate(typeof(Button));
            var pressedBackground = Darken(hoverBackground, 0.08);

            // Faithful port of WebClawCode's .summary-icon:
            //   width/height 20, border-radius 50%, background transparent,
            //   color text-secondary (rest) 鈫?text-primary (hover).
            //   :hover { background: var(--collapse-hover);
            //            color: var(--text-primary);
            //            box-shadow: inset 0 1px 3px rgba(0,0,0,.12), 0 2px 4px rgba(0,0,0,.08);
            //            transform: scale(1.1); }
            var plate = new FrameworkElementFactory(typeof(Border));
            plate.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            plate.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            plate.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            plate.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            plate.SetValue(UIElement.RenderTransformProperty, new ScaleTransform(1, 1));
            plate.SetValue(UIElement.RenderTransformOriginProperty, new Point(0.5, 0.5));
            plate.SetValue(Border.PaddingProperty, new Thickness(0));
            plate.Name = "PART_Plate";

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            plate.AppendChild(presenter);

            template.VisualTree = plate;

            // Drop shadow matching `box-shadow: 0 2px 4px rgba(0,0,0,.08)`.
            var dropShadow = new DropShadowEffect
            {
                Color = Colors.Black,
                Direction = 270,        // straight down
                ShadowDepth = 2,
                BlurRadius = 6,
                Opacity = 0.12
            };

            var pressedShadow = new DropShadowEffect
            {
                Color = Colors.Black,
                Direction = 270,
                ShadowDepth = 1,
                BlurRadius = 4,
                Opacity = 0.16
            };

            var hoverTrigger = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Button.BackgroundProperty, hoverBackground));
            hoverTrigger.Setters.Add(new Setter(UIElement.RenderTransformProperty, new ScaleTransform(1.08, 1.08)) { TargetName = "PART_Plate" });
            hoverTrigger.Setters.Add(new Setter(UIElement.EffectProperty, dropShadow) { TargetName = "PART_Plate" });
            template.Triggers.Add(hoverTrigger);

            var pressedTrigger = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressedTrigger.Setters.Add(new Setter(Button.BackgroundProperty, pressedBackground));
            pressedTrigger.Setters.Add(new Setter(UIElement.RenderTransformProperty, new ScaleTransform(0.96, 0.96)) { TargetName = "PART_Plate" });
            pressedTrigger.Setters.Add(new Setter(UIElement.EffectProperty, pressedShadow) { TargetName = "PART_Plate" });
            template.Triggers.Add(pressedTrigger);

            button.Template = template;
        }

        // 纯透明无底板模板（无 hover/pressed 效果），仅显示 Content
        // 纯透明无底板模板（无 hover/pressed 效果），仅显示 Content。
        // 模板根必须是绑定了 Background 的 Border：透明 Background(非 null)同样参与命中，
        // 否则裸 ContentPresenter 不参与命中，点击区只剩字形描边的细线条。
        private static ControlTemplate CreateTransparentButtonTemplate()
        {
            var tpl = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty,
                new System.Windows.Data.Binding("Background")
                { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            border.SetValue(Border.PaddingProperty, new Thickness(0));

            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);

            tpl.VisualTree = border;
            return tpl;
        }

        // 透明底板模板，Content 贴右下角。用于内容卡片左侧的折叠按钮：
        // 命中区纵向拉满整张卡片高度(透明可点)，但视觉三角仍小且贴底，
        // 落在最后一行文字下方，既好点又不放大三角形。
        // 关键：模板根必须是一个绑定了 Background 的 Border，否则命中区只有
        // 字形描边的细线条(裸 ContentPresenter 不参与命中)，导致必须精确点中三角。
        private static ControlTemplate CreateStretchBottomButtonTemplate()
        {
            var tpl = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty,
                new System.Windows.Data.Binding("Background")
                { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            border.SetValue(Border.PaddingProperty, new Thickness(0));

            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Bottom);
            border.AppendChild(content);

            tpl.VisualTree = border;
            return tpl;
        }

        private static SolidColorBrush Lighten(Brush brush, double amount)
        {
            return CreateSolidBrush(Mix(GetColor(brush), Colors.White, amount));
        }

        // ── 标题行视口锚定 ───────────────────────────────────────────────
        // 展开/折叠会改变卡片高度并触发全量 Rebuild(标题元素被重建为新实例)。
        // 为避免标题随 ScrollViewer 自动滚动(贴底时滚到底)而上下跳动，这里在
        // 切换前记录标题相对视口顶部的纵向偏移，Rebuild + 重新布局后再把标题
        // 滚回同一屏幕位置。锚点用"相对 ChatMessageView 本体(this)的偏移"表达，
        // 因为 this 在 Rebuild 中存活、其内部首张卡片标题的相对位置结构稳定。

        private sealed class ViewportAnchor
        {
            public ScrollViewer Viewer;          // 容纳消息列表的 ScrollViewer
            public double HeaderTopInViewport;   // 标题顶部相对视口顶的纵向偏移(像素)，切换前后应保持不变
            public double HeaderOffsetFromHost;  // 标题顶部相对 ChatMessageView 本体顶的偏移(像素)，用于 Rebuild 后重算
        }

        private ViewportAnchor CaptureViewportAnchor(FrameworkElement header)
        {
            if (header == null) return null;
            var viewer = FindAncestorScrollViewer(header);
            if (viewer == null) return null;

            try
            {
                // 标题顶部相对视口顶的屏幕纵向偏移
                var headerScreen = header.PointToScreen(new Point(0, 0));
                var vpScreen = viewer.PointToScreen(new Point(0, 0));
                double headerTopInViewport = headerScreen.Y - vpScreen.Y;

                // 标题相对 ChatMessageView 本体顶的偏移(用于 Rebuild 后在新树上重算)
                var hostScreen = this.PointToScreen(new Point(0, 0));
                double headerOffsetFromHost = headerScreen.Y - hostScreen.Y;

                return new ViewportAnchor
                {
                    Viewer = viewer,
                    HeaderTopInViewport = headerTopInViewport,
                    HeaderOffsetFromHost = headerOffsetFromHost
                };
            }
            catch
            {
                // 排版未稳定时 PointToScreen 可能抛异常，安全跳过锚定
                return null;
            }
        }

        private void RestoreViewportAnchor(ViewportAnchor anchor)
        {
            if (anchor?.Viewer == null) return;
            var viewer = anchor.Viewer;

            // Rebuild 是同步发生的(本帧)，但新树的度量要等一次布局传递。
            // 用 ContextIdle 等布局稳定后再重算标题位置并滚动。
            viewer.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    viewer.UpdateLayout();

                    // Rebuild 后用"标题相对 this 本体的偏移"重算标题在视口中的应有位置。
                    var hostScreen = this.PointToScreen(new Point(0, 0));
                    double headerScreenY = hostScreen.Y + anchor.HeaderOffsetFromHost;
                    var vpScreen = viewer.PointToScreen(new Point(0, 0));
                    double currentHeaderTopInViewport = headerScreenY - vpScreen.Y;

                    double delta = anchor.HeaderTopInViewport - currentHeaderTopInViewport;
                    if (Math.Abs(delta) < 0.5) return;

                    // delta 来自 PointToScreen 差值，单位是物理像素；VerticalOffset 是 DIP，
                    // 先除设备缩放比统一量纲(150% DPI 下差 1.5 倍)。方向：标题视口位置 =
                    // 标题内容坐标 − VerticalOffset，把标题移回原位(delta>0 即标题当前偏高)
                    // 需要偏移"减" delta——旧实现写成相加，方向反了：贴底误滚到底后算出
                    // max+delta 被 clamp 恰好固化"停在最底"；折叠贴底 clamp 场景(V_now<V_capture)
                    // 则向上滚过头，同样被 1.5 倍 DPI 放大。
                    var source = PresentationSource.FromVisual(viewer);
                    double deviceScale = source?.CompositionTarget != null
                        ? source.CompositionTarget.TransformToDevice.M11
                        : 1.0;
                    if (deviceScale <= 0) deviceScale = 1.0;

                    double target = viewer.VerticalOffset - delta / deviceScale;
                    double max = viewer.ScrollableHeight;
                    if (target < 0) target = 0;
                    if (target > max) target = max;
                    viewer.ScrollToVerticalOffset(target);
                }
                catch
                {
                    // 布局/坐标系异常时安全放弃，不影响展开功能本身
                }
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        private static ScrollViewer FindAncestorScrollViewer(DependencyObject element)
        {
            while (element != null)
            {
                if (element is ScrollViewer sv) return sv;
                element = VisualTreeHelper.GetParent(element);
            }
            return null;
        }

        private static SolidColorBrush GetNeutralSectionBrush(ChatAppearanceSettings cfg)
        {
            var assistant = GetColor(cfg.AssistantBubbleBrush);
            var panel = GetColor(cfg.PanelBrush);
            var merged = Mix(assistant, panel, 0.2);
            return CreateSolidBrush(Mix(merged, Colors.Black, 0.05));
        }

        private static SolidColorBrush Darken(Brush brush, double amount)
        {
            return CreateSolidBrush(Mix(GetColor(brush), Colors.Black, amount));
        }

        /// Build a semi-transparent tint of <paramref name="brush"/> for soft
        /// hover plate backgrounds (VS Code / ChatGPT style). The base colour's
        /// RGB is kept; only alpha is scaled by <paramref name="opacity"/>
        /// (0..1), so it blends naturally over any bubble colour.
        private static SolidColorBrush Tint(Brush brush, double opacity)
        {
            opacity = Math.Max(0, Math.Min(1, opacity));
            var c = GetColor(brush);
            return CreateSolidBrush(Color.FromArgb((byte)(opacity * 255), c.R, c.G, c.B));
        }

        private static SolidColorBrush CreateSolidBrush(Color color)
        {
            return new SolidColorBrush(color);
        }

        private static Color GetColor(Brush brush)
        {
            var solid = brush as SolidColorBrush;
            return solid != null ? solid.Color : Colors.Transparent;
        }

        private static Color Mix(Color from, Color to, double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return Color.FromArgb(
                (byte)(from.A + ((to.A - from.A) * amount)),
                (byte)(from.R + ((to.R - from.R) * amount)),
                (byte)(from.G + ((to.G - from.G) * amount)),
                (byte)(from.B + ((to.B - from.B) * amount)));
        }
    }

    /// <summary>Three bouncing dots shown while the AI is "typing" (streaming
    /// started but no text has arrived yet).</summary>
    internal sealed class TypingDots : StackPanel
    {
        internal TypingDots(Brush dotBrush)
        {
            Orientation = Orientation.Horizontal;
            VerticalAlignment = VerticalAlignment.Center;
            Margin = new Thickness(2, 6, 0, 8);

            const double size = 6;
            const double gap = 5;
            const double bounce = 3;
            const double period = 700;   // ms per full cycle

            for (int i = 0; i < 3; i++)
            {
                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = dotBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(i == 0 ? 0 : gap, 0, 0, 0),
                    Opacity = 0.45
                };
                // Vertical bounce (translate Y up then back).
                var bounceAnim = new DoubleAnimationUsingKeyFrames
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                    BeginTime = TimeSpan.FromMilliseconds(i * (period / 4.0))
                };
                bounceAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                bounceAnim.KeyFrames.Add(new EasingDoubleKeyFrame(-bounce,
                    KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(period * 0.3)),
                    new CubicEase { EasingMode = EasingMode.EaseOut }));
                bounceAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0,
                    KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(period * 0.6)),
                    new CubicEase { EasingMode = EasingMode.EaseIn }));
                bounceAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(period))));

                var tf = new TranslateTransform();
                dot.RenderTransform = tf;
                tf.BeginAnimation(TranslateTransform.YProperty, bounceAnim);

                Children.Add(dot);
            }
        }
    }
}

using System.Collections.Generic;
using System.Threading.Tasks;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinAgent.Plugins.Abstractions;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 工作台页签根控件（VS Code mssql 式 UI；2026-11-01 方案C 命令栏重构+同日二次裁定，
    /// 见 docs/plugins/sql-toolbar-proposals.html + sql-toolbar-direction-approved.md）：
    ///   左栏 SqlServerTree（头行：刷新/新建连接/打开脚本/隐藏；底部：设置页脚）｜可拖分隔｜
    ///   右侧：页签条（纯页签：编辑器页签…+ 新建(+) + 进度槽；动作图标钮已全部迁往命令栏）
    ///   + 命令栏 34px（左：连接簇 ★端点▾·库▾｜执行(绿▶/红■旧款图标钮)→预估/实际计划→结果区｜
    ///   撤销/重做→注释→格式化；右端：打开/保存脚本——2026-11-06 用户裁定两簇对调）
    ///   + 多页签编辑器（每页签独立 TextBox/overlay/行号槽/undo）+ 可拖分隔 + 结果区。
    /// 与 sql_* 工具共享 SqlPaneState.Default（同一连接会话——页签共享连接，新建页签天然
    /// 继承当前连接）；状态事件 → Dispatcher BeginInvoke 拉模型渲染（版本键控丢弃陈旧刷新）；
    /// Shutdown 幂等（取消在途+断连+SetPanelOpen(false)——CloseSideTab/Closed 双入口同走）。
    /// 编辑器写回唯一正确姿势：SelectAll+BeginChange+SelectedText+EndChange（单个 undo
    /// 单元；Text= 赋值会清空 undo 栈——评审 UI P1-1）。
    /// </summary>
    public sealed class SqlPane : Grid, ISqlTabHost
    {
        // 每个 SqlPane 自持根会话（多实例 2026-11-06）：绝不能取 SqlPaneState.Default——那是
        // 另一个工作台的活动页签，取来会把第二实例的页签连接/草稿/结果全接到第一实例上。
        // 构造后经 SwapDefault 把自己变成工具面默认目标；宿主切右栏页签时 IsVisibleChanged 再换回。
        private SqlPaneState _state = new SqlPaneState();   // v4 §4.2：可重绑（多连接会话切换）
        private SqlServerTree _tree;   // v4 §4.2：会话切换时重建实例（readonly _state——Refresh 非重绑）
        // 状态条提为右列固定行（2026-11-05 用户裁定「每个页签都有状态栏，一直在显示」）：常驻行 5，
        // 结果区显隐/最大化都不影响；注入 _resultView（Bind/导出/SetStatus 走它的字段引用）。
        private readonly SqlResultStatusBar _statusBar = new SqlResultStatusBar();
        private readonly SqlResultView _resultView;   // 构造体内建（注入外挂状态条）

        /// <summary>一个编辑器页签：独立 TextBox/着色覆盖层/行号槽/页签头（各拥各的 undo 栈——
        /// 单编辑器换文本方案会把 undo 栈混页签，切页签后 undo 会把别页文本撤进本页）。
        /// 2026-10-29 用户裁定（VS Code mssql 式每页签独立连接）：Session=本页签**独占**的
        /// SqlPaneState（自持 SqlConnection/串行闸/目录缓存），新建页签复制当前目标并自动连接；
        /// 执行态/取消句柄/未读标记都挂在页签上（每页签可并发执行）。</summary>
        internal sealed class EditorTab
        {
            public TextBox Editor;
            public SqlEditorOverlay Overlay;
            public SqlEditorGutter Gutter;
            public Grid Host;              // Editor+Overlay（+共享 AI 蓝条挂进来）
            public DockPanel Wrap;         // Gutter(左)+Host——激活时整体换成 editorBorder.Child
            public TabHeaderBorder Header; // 页签头（标题+×；Edge 形自绘）
            public TextBlock TitleText;    // 标题（视觉态刷新用）
            public TextBlock CloseText;    // ×（激活恒显；非激活悬停才显——Edge 同款）
            public TextBlock UnreadText;   // 未读点（AI 在后台页签执行完成/改写——激活即消）
            public SqlPaneState Session;   // 本页签独占连接
            /// <summary>连接目标（服务器/库/用户/认证）：连接成功=快照；未连接=上次/恢复的目标。
            /// 新页签从活动页签复制它；重启恢复页签靠它在档案连上后自动重连；落盘也用它。</summary>
            public SqlTabRestore Target;
            /// <summary>打开脚本带入的源文件路径（2026-11-01 命令栏保存）：保存=直接写回；
            /// null=普通查询页签，保存走另存对话框。重开页签不还原它（副本语义不变）。</summary>
            public string SourcePath;
            public bool Executing;
            public CancellationTokenSource ExecCts;
            public int RenderedVersion = -1;        // 活动页签结果区已渲染的版本
            public int RenderedPlanVersion = -1;
            public int SeenVersion = -1;            // 非活动页签见过的版本（判「有新结果=未读」）
            public int SeenPlanVersion = -1;
            public bool BusySeen;                   // 后台忙碌边沿（完成提示）
            public bool AutoConnectTried;           // 自动连接每目标只试一次（缺密码等档案连接触发）
            public bool Unread;
            /// <summary>静态检查发现（F6）：每页签独立保存（后台页签结果随页签；切回先用旧结果）。
            /// null=尚未分析。</summary>
            public List<SqlLintFinding> LintFindings;
            /// <summary>已完成分析的文本（切回页签与当前文本比对判新鲜）。</summary>
            public string LintText;
            /// <summary>分析请求序号（异步写回校验——后发请求覆盖先发）。</summary>
            public int LintSeq;
            /// <summary>已完成分析写回的序号（探针等待用：LintDone==LintSeq 即本轮已结算）。</summary>
            public int LintDone;
            // ── 结果区显示状态（2026-11-05 用户裁定「各页签间独立」）：切走 PersistResultState
            // 写回、切回 ApplyTabResultLayout 全量恢复——显隐/占比/最大化/内部激活页签四项全独立。
            public bool? ResultVisible;             // null=未定（视 false——新页签默认隐藏，出结果自动重开只影响本页签）
            public double ResultShare = DefaultResultShare;   // 结果区占「编辑器+结果区」行高比例（默认 0.6）
            public bool ResultMaximized;            // 最大化态（⛶）
            public GridLength SavedEditorRow = new GridLength(2, GridUnitType.Star);   // 最大化还原行高（跟随页签；默认同裁定比例 2:3）
            public GridLength SavedResultRow = new GridLength(3, GridUnitType.Star);
            public int? ResultActiveTab;            // 结果区内部激活页签（结果1/消息/计划；null=未记忆→默认激活规则）
            public string ResultStatus;             // 执行收尾状态（完成 Xms/失败/已取消——常驻状态条按页签各自记忆）
            public Action<SqlPaneSnapshot> ChangedHandler;
            public Action<string> EditorHandler;
        }

        /// <summary>Edge 风格页签头（2026-10-28 用户需求：编辑器页签照 Edge——顶部圆角、底部
        /// 两角直落条带底；激活页签=与下邻同色的卡片，非激活融入条带仅悬停显浅底）。
        /// 六轮（2026-10-28 用户实录"查询2和查询3之间有孤岛"）定形：**侧边落在元素边缘**
        /// （x=0 / x=w，不再内缩 Flare）——旧形身体两侧各缩 6px、外扩脚只是底部一条近水平
        /// 细条肉眼不可见，相邻页签身体之间隔着 2×6px 条带底色=孤岛。现相邻页签身体从上到
        /// 下贴合相连（顶部圆角之间留小缺口属圆角语言），激活满宽直连下方连接栏；悬停=激活
        /// 同形（HoverShape→BuildShape）；分隔线骑共享边界（仅双非激活显示）。重写 OnRender
        /// 全自绘；命中测试仍认 Background（透明也命中）。</summary>
        internal sealed class TabHeaderBorder : Border
        {
            internal const double TopRadius = 5;  // 顶部圆角半径（2026-10-29 用户裁定"圆角不用这么圆"：12→5）
            internal const double Fillet = 6;     // 底部连接翼（八轮按用户参考图定量：翼从身体两侧向外伸 ~6px、
                                                  // 高同值——内凹圆弧压在邻签区域上，邻签即显圆角；身体侧边仍在元素边缘）
            internal const double TabGap = 0;     // 页签头间距（彼此相连——元素边贴边，零缝）
            internal const double SepWidth = 2;   // 分隔线宽（四轮"太细"定 2px；五轮骑共享边界，两侧各占 1px）
            internal const double SepTopInset = 8;      // 分隔线顶端离条带顶（五轮"短一点"）
            internal const double SepBottomInset = 11;   // 分隔线底端离条带底（五轮）

            internal bool IsActive { get; set; }  // 激活=CardBg 浮起卡（RefreshTabHeaders 赋值）
            internal bool Hovered { get; set; }   // 非激活悬停=同形浅底（HoverShape）
            internal bool ShowSeparator { get; set; }   // 右侧交汇分隔线（RefreshTabSeparators 编排）

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight;
                if (w < 2 || h < 2) return;
                if (IsActive)
                {
                    var shape = BuildShape(w, h);
                    dc.DrawGeometry(Background, null, shape);
                    // 激活页签顶部强调条（2026-10-29 用户二轮裁定：蓝线要直线、不许有弧度）：
                    // 不再按页签形裁剪（裁出来两端随顶圆角弯），改为左右内缩 TopRadius 的方端
                    // 直线——内缩区正是顶圆角占位，线整体落在页签形内且两端垂直收口
                    double inset = Math.Min(TopRadius, w / 2);
                    dc.DrawRectangle(WpfSettings.TabActiveBorderTop, null,
                        new Rect(inset, 0, Math.Max(0, w - 2 * inset), 2));
                }
                else if (Hovered) dc.DrawGeometry(WpfSettings.TabHoverBg, null, HoverShape(w, h));
                // 交汇分隔线（五轮修订）：页签头彼此相连（TabGap=0），线骑在**共享边界**上——
                // 两侧各占 1px（w−1..w+1，右半画到元素外，邻元素在 y 8..19 无墨不互盖）；2px 宽；
                // GuidelineSet 吸两边到设备像素=两整列满覆盖。仅双非激活交汇显示。
                if (ShowSeparator)
                {
                    double x0 = w - SepWidth / 2, x1 = w + SepWidth / 2, xm = w;
                    var pen = new Pen(WpfSettings.TabSeparator, SepWidth);
                    pen.Freeze();
                    var gs = new GuidelineSet(new[] { x0, x1 }, null);
                    dc.PushGuidelineSet(gs);
                    dc.DrawLine(pen, new Point(xm, SepTopInset), new Point(xm, h - SepBottomInset));
                    dc.Pop();
                }
            }

            /// <summary>悬停高亮几何=激活同形（2026-10-28 三轮用户裁定：悬停效果的区域要和激活
            /// tab 头的区域一样大——满形含外扩脚，不是内缩胶囊）。internal 供测试锁定同形。</summary>
            internal static PathGeometry HoverShape(double w, double h) => BuildShape(w, h);

            /// <summary>页签形路径（八轮定形，按用户参考图 Edge 卡片）：圆顶+底部连接翼——
            /// 左翼尖(−f,h)→内凹弧到左侧(0,h−f)→左侧(0,r)→顶左圆角→顶→顶右圆角→右侧
            /// (w,r)→(w,h−f)→内凹弧到右翼尖(w+f,h)→底边闭合。身体 0..w（侧边贴元素边缘，
            /// 六轮修孤岛），翼向元素外伸 f=6px（参考图实测）：翼压在邻签区域上，邻签即显
            /// 圆角（Edge/Chrome 同款反圆角错觉）；内凹弧=圆心(±翼尖内, h−f)的四分之一圆
            /// 贝塞尔近似。PathGeometry（可读 Figures——测试断言几何用）。</summary>
            internal static PathGeometry BuildShape(double w, double h)
            {
                double r = Math.Min(TopRadius, h / 2);
                double f = Math.Min(Fillet, w / 2);
                double kr = r * 0.5523, kf = f * 0.5523;   // 四分之一圆的三次贝塞尔常数
                var fig = new PathFigure { StartPoint = new Point(-f, h), IsFilled = true, IsClosed = true };
                fig.Segments.Add(new BezierSegment(new Point(-f + kf, h), new Point(0, h - f + kf), new Point(0, h - f), true));   // 左连接翼(内凹弧)
                fig.Segments.Add(new LineSegment(new Point(0, r), true));
                fig.Segments.Add(new BezierSegment(new Point(0, r - kr), new Point(r - kr, 0), new Point(r, 0), true));    // 顶左圆角
                fig.Segments.Add(new LineSegment(new Point(w - r, 0), true));
                fig.Segments.Add(new BezierSegment(new Point(w - r + kr, 0), new Point(w, r - kr), new Point(w, r), true)); // 顶右圆角
                fig.Segments.Add(new LineSegment(new Point(w, h - f), true));
                fig.Segments.Add(new BezierSegment(new Point(w, h - f + kf), new Point(w + f - kf, h), new Point(w + f, h), true)); // 右连接翼
                var g = new PathGeometry();
                g.Figures.Add(fig);
                g.Freeze();
                return g;
            }
        }

        private readonly List<EditorTab> _tabs = new List<EditorTab>();
        private int _activeTab = -1;
        private int _tabSeq;               // 本工作台查询页签序号（每个 SqlPane 都从 查询 1 起——多实例不串号）
        private TextBox _editor;           // 当前活动页签的编辑器（随切页签指向）
        private SqlEditorOverlay _overlay; // 同上（活动页签的覆盖层）
        private SqlEditorGutter _gutter;   // 同上（活动页签的行号槽）
        private Border _editorBorder;      // 编辑区宿主（Child=活动页签的 Wrap）

        private readonly Border _aiFlash;                    // AI 改动左缘蓝条（2s；共享单实例，挂活动页签 Host）
        private readonly Border _execBtn;                    // 执行/停止（命令栏右端图标组；绿▶/红■ 双态）
        private readonly Border _progress;                   // 执行中细进度条
        private bool _alive = true;
        private bool _connecting;
        private int _autoConnectCalls;   // 探针：TryAutoConnect 入口调用次数（恢复页签=0——启动不自动连接）
        private DispatcherTimer _flashTimer;
        /// <summary>档案→浏览连接（2026-10-29 裁定：左树连接独立于查询页签）。键=档案名。
        /// 树懒加载/对象浏览用它自己的连接；断开只动这里，页签连接毫发无损。</summary>
        private readonly Dictionary<string, SqlPaneState> _browse = new Dictionary<string, SqlPaneState>(StringComparer.OrdinalIgnoreCase);
        /// <summary>本次会话内存凭据缓存（server|user|auth → 明文）。只为自动连接复用用户刚输入的
        /// 密码——绝不落盘、不进日志/工具返回；面板 Shutdown 即清空。</summary>
        private readonly Dictionary<string, string> _credCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>左栏头行与页签条的统一行高（2026-10-23 用户裁定等高；两行分属不同
        /// Grid 的 Auto 高度会受内容渲染细节漂移——钉死像素常量保证像素级一致）。</summary>
        internal const double HeaderRowHeight = 30;

        /// <summary>命令栏行高（2026-11-01 方案C：连接路径栏 25→34px 升级——容纳文件/编辑
        /// 簇与右端图标组；比独立工具栏方案少占竖向空间）。</summary>
        internal const double CommandBarHeight = 34;
        /// <summary>左栏拖动条列宽（展开态；隐藏时整列归 0——不留死宽，编辑器贴面板左缘）。
        /// 2026-11-08 用户裁定：恢复 1px 可见发丝线后命中带 3→6（线骑右缘，线左仍有 5px 可抓）。</summary>
        private const double TreeSplitterWidth = 6;
        /// <summary>两枚连接胶囊的固定总宽（2026-11-02 八次裁定：取七次 220px 的三分之二）。
        /// 两枚同时可见时按内容互补分配、合计恒等于此值（含两枚各 2px 右外边距）；
        /// 未连接/已断开只剩端点一枚时仍占满此宽（不退回自然宽）。</summary>
        internal const double ConnPillsTotalWidth = 147;
        private const double ConnPillGap = 4;              // 两枚胶囊的右外边距合计（各 2px）
        private const double ConnEndpointMinWidth = 84;    // 极长名称压缩下限（84+56=140 ≤ 143 可用宽）
        private const double ConnDbMinWidth = 56;
        private const double ConnEndpointChrome = 44;      // 12 图标 + 4 间距 + 11 箭头 + 4 箭头距 + 13 内边距
        private const double ConnDbChrome = 28;            // 11 箭头 + 4 箭头距 + 13 内边距
        private double _connPillsTotal = ConnPillsTotalWidth;   // 探针可覆盖（离屏比较不同总宽）

        public SqlPane()
        {
            // 缓存随会话：必须在构造期绑定到本实例自己的 _state.Catalog——字段初始化式取
            // SqlCatalogCache.Default 拿到的是上一个会话（多实例时=别的面板），首页签
            // Session==_state 又不会走 SwitchActiveState 重绑，目录查询会全程打空缓存。
            _catalog = _state.Catalog;
            _resultView = new SqlResultView(_statusBar);   // 注入外挂状态条（先于一切使用）
            // 左树 230px | 竖拖条 6px | 右侧编辑器/结果（2026-11-08 恢复可见线：命中带 3→6）
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230, GridUnitType.Pixel), MinWidth = 160 });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TreeSplitterWidth, GridUnitType.Pixel) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _tree = new SqlServerTree(_state);
            SetColumn(_tree, 0);
            Children.Add(_tree);

            var vSplit = new GridSplitter
            {
                Width = TreeSplitterWidth,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = Brushes.Transparent,
                ResizeDirection = GridResizeDirection.Columns,
                ShowsPreview = false,
            };
            _vSplit = vSplit;
            SetColumn(vSplit, 1);
            Children.Add(vSplit);
            // 竖分隔视觉线（2026-11-08 恢复：1px InputBorderStrong 发丝线——比常规 Divider
            // 加深一档；贴拖动区右缘=紧邻右侧白卡，不留底色带；IsHitTestVisible=false
            // 不抢拖动区命中；随 vSplit 一起折叠，左栏隐藏时不留竖线）
            _vSplitLine = new Border
            {
                Width = 1,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = WpfSettings.InputBorderStrong,
                IsHitTestVisible = false,
            };
            SetColumn(_vSplitLine, 1);
            Children.Add(_vSplitLine);
            _vSplitLine.SetBinding(UIElement.VisibilityProperty,
                new System.Windows.Data.Binding("Visibility") { Source = vSplit });
            // 拖宽记忆（折叠恢复用；<160 是越界瞬态不记）+弹性列还原（GridSplitter 固化缺陷）
            vSplit.DragCompleted += (s, e) =>
            {
                var w = ColumnDefinitions[0].Width.Value;
                if (w >= 160) _lastTreeWidth = w;
                RestoreElasticAfterSplitDrag();
            };

            // ── 右侧 ──（2026-10-25 用户裁定 mssql 式：行1=连接路径栏在行号1之上）
            var right = new Grid();
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderRowHeight, GridUnitType.Pixel) });  // 0 页签条（纯页签+进度）
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });        // 1 命令栏（连接簇+执行/文件/编辑+右端）
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });        // 2 编辑器（2026-11-05 用户裁定：编辑器:结果区=2:3）
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });        // 3 分隔
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });        // 4 结果区（2026-11-05 用户裁定：编辑器:结果区=2:3）
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });        // 5 状态条（2026-11-05 常驻：显隐/最大化只动行 2/3/4，本行永在）
            SetColumn(right, 2);
            Children.Add(right);
            _rightGrid = right;
            SetRow(_statusBar, 5);
            right.Children.Add(_statusBar);

            // 页签条（2026-11-01 方案C 纯页签化）：[查询页签…] + 新建(+) + 进度槽。执行/计划×2/
            // 结果区四枚动作图标钮全部迁往命令栏（连接路径栏升级）——页签条回归 Edge
            // 原义只管页签。（历史：2026-10-25 图标化裁定 → 10-31 收窄 → 11-01 方案C 迁出。）

            // 编辑器页签条（横滚收纳——页签多到放不下时滚动，不挤压右侧图标钮）+ 新建页签（+）。
            // Stretch 满条带高（2026-10-28 Edge 化）：页签头必须上下顶满条带，底外扩弧才能
            // 踩在条带底线上与下方连接栏连通（Center 对齐会留缝断开）。
            _tabsHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Stretch };
            _tabsStrip = new ScrollViewer
            {
                Content = _tabsHost,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            // 显示左栏钮（2026-11-05 用户裁定）：左栏隐藏后恢复入口移到编辑器——页签条左端、
            // 行号槽正上方、第一个页签头左侧。展开态折叠不占位（SyncTreeShowButton），首签
            // 仍贴编辑器卡左线；点后 ExpandTree 恢复记忆宽。
            _treeShowIcon = IconStroke(GeoSidebarOpen);
            _treeShowBtn = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(2, 3, 2, 3),
                Margin = new Thickness(2, 0, 0, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "显示左栏",
                VerticalAlignment = VerticalAlignment.Center,
                Child = _treeShowIcon,
                Visibility = Visibility.Collapsed,
            };
            _treeShowBtn.MouseEnter += (s, e) => _treeShowBtn.Background = WpfSettings.ListHover;
            _treeShowBtn.MouseLeave += (s, e) => _treeShowBtn.Background = Brushes.Transparent;
            _treeShowBtn.MouseLeftButtonUp += (s, e) => ExpandTree();
            // 新建页签钮（2026-10-28 用户裁定）：裸 + 号不带按钮外框（无描边/无盒感），加号
            // 加大到 15px——浏览器页签条同款读法；悬停只给圆角软底不给框
            _addTabBtn = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(2, 0, 0, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Stretch,
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = "+", FontSize = 15, VerticalAlignment = VerticalAlignment.Center },
            };
            _addTabBtn.ToolTip = "新建查询页签（Ctrl+T）——默认沿用当前连接";
            _addTabBtn.MouseEnter += (s, e) => _addTabBtn.Background = WpfSettings.ListHover;
            _addTabBtn.MouseLeave += (s, e) => _addTabBtn.Background = Brushes.Transparent;
            _addTabBtn.MouseLeftButtonUp += (s, e) => AddTab();
            // 设置（2026-10-31 三次裁定）：数据面板底部页脚行打开独立弹窗（主程序设置窗同款
            // 外观）。回显/内置补全/编辑器字体族与字号都在弹窗里；打开脚本=数据面板头行
            // 「新建连接」右侧。AI 续写已于 2026-10-26 用户裁定弃用：按钮/状态/设置卡全部移除，
            // 引擎（SqlGhostAdvisor）保留休眠——不再实例化即永不再触发、不再发任何请求。
            var savedSettings = SqlPaneSettingsStore.Default.Load();
            _settings = savedSettings;
            // 左栏默认为上次的显隐/宽（2026-11-03 用户裁定 settings.json 持久化；恢复在树接线处执行；
            // 2026-11-05 自动隐藏取消：只剩展开/隐藏 0 宽两态）
            _lastTreeCollapsed = savedSettings.TreeCollapsed;
            if (savedSettings.TreeWidth >= 160) _lastTreeWidth = savedSettings.TreeWidth;
            _completionEnabled = savedSettings.CompletionEnabled;
            if (!string.IsNullOrWhiteSpace(savedSettings.EditorFontFamily))
                _editorFontFamily = savedSettings.EditorFontFamily.Trim();
            if (savedSettings.EditorFontSize >= 8 && savedSettings.EditorFontSize <= 32)
                _editorFontSize = savedSettings.EditorFontSize;
            _rankByUsage = savedSettings.RankByUsage;
            _hoverInfo = savedSettings.HoverInfo;
            _snippetsEnabled = savedSettings.SnippetsEnabled;
            _lintEnabled = savedSettings.LintEnabled;
            _lintStrict = savedSettings.LintStrict;
            _aiSuggestionsOn = savedSettings.AiSuggestions;   // AI 行内续写开关（唯一 AI 入口）：默认关，开启才实例化 advisor
            _ghostModelKey = savedSettings.GhostModelKey;
            _ghostModelVariant = savedSettings.GhostModelVariant;
            _ghostDisableThinking = savedSettings.GhostDisableThinking;
            RefreshEchoToggle();
            RefreshCompletionToggle();
            // 结果区显隐开关——与结果区右上 ✕ 联动
            _resultBtn = MakeStrokeIconButton(GeoResult, "结果区");
            _resultBtn.MouseLeftButtonUp += (s, e) => SetResultVisible(!_resultVisible);
            RefreshResultToggle();
            _planEstIcon = IconFill(GeoPlanEst);
            ApplyPlanIconScale(_planEstIcon, PlanEstScale);
            _planEstBtn = MkIconBorder(_planEstIcon, "预估执行计划 (Ctrl+L)——只编译不执行，计划进「计划」页签（用户动作，不走 AI 审批）");
            _planEstBtn.MouseLeftButtonUp += async (s2, e2) => { if (!IsExecuting) await EstimateOnlyAsync(); };
            _planExecIcon = IconFill(GeoPlan);
            ApplyPlanIconScale(_planExecIcon, PlanExecScale);
            _planExecBtn = MkIconBorder(_planExecIcon, "含实际计划执行 (Ctrl+M)——以 SET STATISTICS XML 包裹执行编辑器语句，计划进「计划」页签（用户动作，不走 AI 审批）");
            _planExecBtn.MouseLeftButtonUp += async (s2, e2) => { if (!IsExecuting) await ExecuteWithPlanAsync(); };
            // 执行钮回旧款（2026-11-01 二次裁定「执行的图标还是改为跟以前一样」）：小图标钮
            // 而非文字主按钮——空闲=绿▶（SuccessGreen）、执行中=红■（DangerRed），双态由
            // RefreshExecButton 管；与预估/实际/结果区拼成命令栏左簇执行组（2026-11-06 用户
            // 裁定与右端打开/保存对调位置，见下方 connRow 注释）。
            _execBtn = MakeFillIconButton(GeoPlay, "执行 (F5)");
            _execBtn.MouseLeftButtonUp += async (s, e) => { if (IsExecuting) CancelExecution(); else await ExecuteAsync(); };
            RefreshExecButton();

            // 命令栏文件/编辑簇（2026-11-01 方案C；2026-11-02 连接胶囊 01：新建查询的
            // 重复入口撤掉——页签条 + 与 Ctrl+T 已覆盖）：撤销 + 重做 + 注释 + 格式化（2026-11-08
            // 用户需求：撤销/重做放在注释图标前——各页签 TextBox 自带 undo 栈，按钮只是可见入口；
            // 格式化图标补上方向裁定里预留的槽位；查找 Ctrl+F 仍未实现，不留死按钮）。
            // 2026-11-06 裁定：打开/保存已移到命令栏右端（见 connRow），文件簇不再在左侧。
            _openScriptBtn = MakeStrokeIconButton(GeoFolderOpen, "打开脚本… (Ctrl+O)");
            _openScriptBtn.MouseLeftButtonUp += (s, e) => OpenScriptDialog();
            _saveScriptBtn = MakeStrokeIconButton(GeoSave, "保存脚本 (Ctrl+S)——有源文件直接写回，否则另存…");
            _saveScriptBtn.MouseLeftButtonUp += (s, e) => SaveScript();
            _undoIcon = IconStroke(GeoUndo);
            _undoBtn = MkIconBorder(_undoIcon, "撤销 (Ctrl+Z)");
            _undoBtn.MouseLeftButtonUp += (s, e) => UndoEdit();
            _redoIcon = IconStroke(GeoRedo);
            _redoBtn = MkIconBorder(_redoIcon, "重做 (Ctrl+Y / Ctrl+Shift+Z)");
            _redoBtn.MouseLeftButtonUp += (s, e) => RedoEdit();
            // 禁用态仍要能看 tooltip 记快捷键（Border 不是 Control，显式开 ShowOnDisabled）
            ToolTipService.SetShowOnDisabled(_undoBtn, true);
            ToolTipService.SetShowOnDisabled(_redoBtn, true);
            _commentBtn = MakeCommentIconButton("注释/取消注释 (Ctrl+/)——光标行/选区行");
            _commentBtn.MouseLeftButtonUp += (s, e) => ToggleLineComment();
            _formatIcon = IconStroke(GeoFormat);
            _formatBtn = MkIconBorder(_formatIcon, "格式化 SQL (Ctrl+Shift+F)——有选区只格式化选区，否则整篇");
            _formatBtn.MouseLeftButtonUp += (s, e) => FormatSqlDocument();
            _cmdSeps = new[] { MkCmdSeparator() };   // 执行组|编辑簇（连接胶囊与执行组之间不再设竖线）

            _progress = new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = WpfSettings.AccentBrush,
                Width = 60,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            var progressHost = new Border { Padding = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Child = _progress, Visibility = Visibility.Collapsed };
            _progressHost = progressHost;

            // LastChildFill 必须 false：最后一个右锚子元素会被 DockPanel 忽略 Dock 填满
            // 剩余空间（2026-10-25 执行钮占整行事故的教训，纯页签化后同样守规矩）。
            // 左内边距归零（2026-10-31 用户裁定）：首张页签头左缘须对齐编辑器卡左线；页签的
            // 连接翼负坐标由页签条 ScrollViewer 视口裁掉，右端进度槽保留 8px 呼吸。
            var toolRow = new DockPanel { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Stretch, LastChildFill = false };
            _toolRow = toolRow;
            DockPanel.SetDock(_treeShowBtn, Dock.Left);
            DockPanel.SetDock(_tabsStrip, Dock.Left);
            DockPanel.SetDock(_addTabBtn, Dock.Left);
            DockPanel.SetDock(progressHost, Dock.Right);
            toolRow.Children.Add(_treeShowBtn);   // 最左：行号槽正上方、首签左侧（隐藏态才可见）
            toolRow.Children.Add(_tabsStrip);
            toolRow.Children.Add(_addTabBtn);
            toolRow.Children.Add(progressHost);
            // 工具条带底（2026-10-28 用户需求：页签/执行图标所在长条比编辑器深一档）+ 同日
            // Edge 化改版：整行 TabStripBg、**无底线**——激活页签（CardBg）的底外扩弧直踩条
            // 带底缘，与下方连接路径栏（同 CardBg）无缝连通=「浮起卡片连进编辑器」；条带↔卡片
            // 的色差即层级边界（Edge 同款，不再需要 1px Divider）。
            _toolStrip = new Border
            {
                Background = WpfSettings.TabStripBg,
                Child = toolRow,
            };
            SetRow(_toolStrip, 0);
            right.Children.Add(_toolStrip);
            // 页签条空白处右键（2026-10-31）：新建查询 / 打开脚本…。页签头、+、各图标钮
            // 都是 Cursor=Hand 的 Border——在它们身上右键不弹，不抢各自的交互。
            var headerMenu = new ContextMenu();
            headerMenu.Items.Add(MkEditorMenuItem("新建查询", "Ctrl+T", () => AddTab()));
            headerMenu.Items.Add(MkEditorMenuItem("打开脚本…", "Ctrl+O", OpenScriptDialog));
            _toolStrip.ContextMenu = headerMenu;
            _toolStrip.ContextMenuOpening += (s, e) =>
            {
                for (var d = e.OriginalSource as DependencyObject; d != null && !ReferenceEquals(d, _toolStrip); d = VisualTreeHelper.GetParent(d))
                {
                    var border = d as Border;
                    if (border != null && border.Cursor == Cursors.Hand) { e.Handled = true; return; }
                }
            };

            // 命令栏连接胶囊（2026-11-02 用户选定方案 01「连接胶囊，右端不收纳」）：
            // 两枚并排胶囊（2026-11-02 六次裁定「连接胶囊改为两个：端点+数据库」）：第一枚
            // 端点（★/插头 + 端点名 ▾，点击弹端点列表），第二枚数据库（库名 ▾，点击弹库列表
            // 切库；未连接时整枚隐藏）。各自独立下拉，不再级联。
            _connServerText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Foreground = WpfSettings.TextTertiary, TextTrimming = TextTrimming.CharacterEllipsis };
            _connDbText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Foreground = WpfSettings.AccentBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            // 行首连接状态图标（2026-10-31 用户裁定）：未连接=插头线稿，已连接=实心五角星；
            // 替掉旧 "● "/"○ " 文字点（形状随态变，比圆点+颜色好认）。纯展示不吃点击。
            _connStateIcon = IconStroke(GeoPlug);
            _connStateIcon.Width = _connStateIcon.Height = 12;
            _connStateIcon.Stretch = Stretch.Uniform;
            _connStateIcon.Stroke = WpfSettings.TextTertiary;
            _connStateIcon.Margin = new Thickness(0, 0, 4, 0);
            _connStateIcon.VerticalAlignment = VerticalAlignment.Center;
            _connStateIcon.IsHitTestVisible = false;
            _connDisconnectIcon = IconStroke(GeoDisconnect);
            _connDisconnectIcon.Width = _connDisconnectIcon.Height = 12;
            _connDisconnectIcon.Stretch = Stretch.Uniform;
            _connDisconnectIcon.Stroke = WpfSettings.TextTertiary;
            _connChevron = MkPillChevron();
            _connDbChevron = MkPillChevron();
            // DockPanel：状态图标钉左、▾ 钉右，端点名吃中间剩余宽（固定总宽下省略号才有用）；
            // 旧的横向 StackPanel 让箭头紧跟文字，胶囊被拉宽后箭头会悬在中间。
            var pillContent = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(_connStateIcon, Dock.Left);
            DockPanel.SetDock(_connChevron, Dock.Right);
            pillContent.Children.Add(_connStateIcon);
            pillContent.Children.Add(_connChevron);
            pillContent.Children.Add(_connServerText);
            _connPill = new Border
            {
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 0, 7, 0),
                Margin = new Thickness(0, 0, 2, 0),
                Background = WpfSettings.ListHover,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = pillContent,
                ToolTip = "端点——点击切换连接",
            };
            _connPill.MouseEnter += (s, e) => _connPill.Background = WpfSettings.ListSelected;
            _connPill.MouseLeave += (s, e) => _connPill.Background = WpfSettings.ListHover;
            _connPill.MouseLeftButtonUp += (s, e) => ToggleEndpointMenu();
            var dbPillContent = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(_connDbChevron, Dock.Right);
            dbPillContent.Children.Add(_connDbChevron);
            dbPillContent.Children.Add(_connDbText);
            _connDbPill = new Border
            {
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 0, 7, 0),
                Margin = new Thickness(0, 0, 2, 0),
                Background = WpfSettings.ListHover,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = dbPillContent,
                ToolTip = "数据库——点击切换",
                Visibility = Visibility.Collapsed,   // 未连接=整枚隐藏（RenderStatus 接管）
            };
            _connDbPill.MouseEnter += (s, e) => _connDbPill.Background = WpfSettings.ListSelected;
            _connDbPill.MouseLeave += (s, e) => _connDbPill.Background = WpfSettings.ListHover;
            _connDbPill.MouseLeftButtonUp += (s, e) => { if (_connDbAvailable) ToggleDbMenu(); };
            // 两枚胶囊共处一个固定总宽的容器（2026-11-02 七次裁定「总长度固定、两枚
            // 长度互补」；八次裁定收窄到三分之二）：两枚同时可见时按文字自然宽互补分配，
            // 始终填满总宽；数据库胶囊隐藏时端点胶囊独占整段，长度不变（未连接也这么长）。
            _connPillHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _connPillHost.Children.Add(_connPill);
            _connPillHost.Children.Add(_connDbPill);
            // 命令栏容器=DockPanel（2026-11-01 方案C 升级命令栏；2026-11-02 三次裁定：
            // 左=连接胶囊｜打开/保存｜注释；同日五次裁定「改为二级菜单功能」：撤端点平铺条，
            // 全部端点+数据库收进胶囊 ▾ 的级联菜单）。2026-11-06 用户裁定：打开/保存移到
            // 右端，执行组（执行→预估→实际→结果区）放到前面，两簇位置对调——左=连接胶囊｜
            // 执行组｜撤销→重做→注释→格式化（2026-11-08 加撤销/重做，编辑簇内位于注释前），
            // 右端=打开/保存（文件钮贴右缘，保持打开在前、保存在最后的原序）。
            // 同日裁定「不要在结果区按钮后面显示任何信息」——右端瞬态提示整块撤除，提示改走常驻状态条。
            var connRow = new DockPanel { LastChildFill = false };
            DockPanel.SetDock(_connPillHost, Dock.Left);
            DockPanel.SetDock(_execBtn, Dock.Left);
            DockPanel.SetDock(_planEstBtn, Dock.Left);
            DockPanel.SetDock(_planExecBtn, Dock.Left);
            DockPanel.SetDock(_resultBtn, Dock.Left);
            DockPanel.SetDock(_cmdSeps[0], Dock.Left);
            DockPanel.SetDock(_undoBtn, Dock.Left);
            DockPanel.SetDock(_redoBtn, Dock.Left);
            DockPanel.SetDock(_commentBtn, Dock.Left);
            DockPanel.SetDock(_formatBtn, Dock.Left);
            // 右锚文件簇（2026-11-06 裁定移到右端）：右锚先加=更右，加入序反着写
            // （先加保存让它钉住右缘，打开在其左）。
            // 2026-11-02 九次裁定：连接管理图标钮撤除，连接清单入口收进端点菜单「连接管理…」。
            DockPanel.SetDock(_saveScriptBtn, Dock.Right);
            DockPanel.SetDock(_openScriptBtn, Dock.Right);
            connRow.Children.Add(_connPillHost);
            connRow.Children.Add(_execBtn);
            connRow.Children.Add(_planEstBtn);
            connRow.Children.Add(_planExecBtn);
            connRow.Children.Add(_resultBtn);
            connRow.Children.Add(_cmdSeps[0]);
            connRow.Children.Add(_undoBtn);
            connRow.Children.Add(_redoBtn);
            connRow.Children.Add(_commentBtn);
            connRow.Children.Add(_formatBtn);
            connRow.Children.Add(_saveScriptBtn);
            connRow.Children.Add(_openScriptBtn);
            _connBar = new Border
            {
                Background = WpfSettings.CardBg,   // 与编辑器代码区同填充色（用户裁定 2026-10-25 二轮）
                Height = CommandBarHeight,          // 2026-11-01 方案C：连接路径栏 25→34px 命令栏
                Padding = new Thickness(6, 0, 10, 0),
                Child = connRow,
            };
            SetRow(_connBar, 1);
            right.Children.Add(_connBar);

            // 编辑区宿主（每页签独立 editor/overlay/行号槽；激活时整体换 Child——
            // 非活动页签彻底移出视觉树，探针 FindDescendantTextBox 只会找到活动的）
            _editorBorder = new Border
            {
                // 上下框线退役（2026-10-29 用户裁定：各区域不再用框线，调试期勿提交）
                BorderThickness = new Thickness(0),
                // 卡白改由宿主 Border 承担（2026-10-29 新配色）：编辑器 TextBox 自身透明，
                // 当前行高亮带才能从文字下层透出来（见 SqlEditorLineBand）
                Background = WpfSettings.CardBg,
            };
            SetRow(_editorBorder, 2);
            right.Children.Add(_editorBorder);

            // 横分隔视觉线（2026-11-08 恢复：1px Divider 发丝线，居中骑在 6px 拖动带里；
            // 命中仍由 splitter 独占；随 splitter 一起收放=结果区隐藏/最大化时不留横线）
            var splitter = new GridSplitter
            {
                Height = TreeSplitterWidth,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.BasedOnAlignment,
                ShowsPreview = false,
            };
            _hSplit = splitter;
            SetRow(splitter, 3);
            right.Children.Add(splitter);
            _hSplitLine = new Border
            {
                Height = 1,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Background = WpfSettings.Divider,
                IsHitTestVisible = false,
            };
            SetRow(_hSplitLine, 3);
            right.Children.Add(_hSplitLine);
            _hSplitLine.SetBinding(UIElement.VisibilityProperty,
                new System.Windows.Data.Binding("Visibility") { Source = splitter });
            // 行分隔同防（同 RestoreElasticAfterSplitDrag 注：两条 5* 行拖后都固化像素）
            splitter.DragCompleted += (s, e) => RestoreElasticAfterSplitDrag();

            SetRow(_resultView, 4);
            right.Children.Add(_resultView);
            // 结果区右上 ⛶/✕（2026-10-26 用户需求）：行布局归 SqlPane 持有，控件只发请求
            _resultView.PlanScriptRequested += OnPlanScriptRequested;
            _resultView.ToggleMaximizeRequested += () => SetResultMaximized(!_resultMaximized);
            _resultView.CloseRequested += () => SetResultVisible(false);
            // 激活页签记账（2026-11-05 各页签独立）：用户手点/新结果默认激活/切页签恢复，全部
            // 经此落到活动编辑器页签——单一事件口径，调用点无需散写
            _resultView.ActiveTabChanged += idx => { var t = ActiveTabOrNull(); if (t != null) t.ResultActiveTab = idx; };
            SetResultVisible(false);   // 初始归位隐藏（新页签默认隐藏同口径；无闪烁态再收）

            // ── 事件接线（面板级） ──
            WireTreeEvents();
            // 执行历史（2026-11-06）：订阅挂 SqlPane 面板实例（每实例一次；**不挂树**——RebuildTree
            // 会销毁重建树实例，挂树上=旧订阅泄漏+新树漏刷新，审核架构 P1）。handler 只 BeginInvoke
            // 异步 marshal（服务事件来自线程池结算线程）；退订在 Shutdown 的 _alive=false 之后。
            _onHistoryChanged = OnHistoryServiceChanged;
            SqlHistoryService.Changed += _onHistoryChanged;
            // 设置功能开关广播（增强 P0）：跨面板同步；布局写盘不触发（store 内签名过滤）
            _onFeatureSettingsChanged = OnFeatureSettingsChanged;
            SqlPaneSettingsStore.Default.FeatureChanged += _onFeatureSettingsChanged;

            // 键盘路由（C1 单点仲裁，审核 R1-P1：并入根处理器、F5 判断之前——隧道根先于子，
            // 挂 _editor.PreviewKeyDown 轮不到先于根 F5 门）。链序：IME → 补全弹窗 → [C4 幽灵]
            // → F5/Ctrl+T → Ctrl+X/C/V → Ctrl+Space/Alt+/ 强制弹。
            PreviewKeyDown += (s, e) => HandlePanePreviewKeyDown(e);
            Loaded += (s, e) => HookHostWindowForCompletion();

            // 每个页签的事件在 AddTab→AttachTabEvents 里挂（判源=页签对象，后台页签也能收
            // AI 执行/改写事件而不抢焦点）

            // AI 增强（F7，2026-11-07 复活，默认关）：开启且有宿主通道时才懒创建 advisor；
            // 关闭时不实例化（零请求零幽灵）。IsVisibleChanged 重评触发门。
            EnsureAdvisor();
            IsVisibleChanged += (s, e) => NotifyAdvisor();

            // AI 改动左缘蓝条：共享单实例（挂活动页签 Host 左缘，切页签自动跟随）
            _aiFlash = new Border
            {
                Width = 3,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = Brushes.Transparent,
                IsHitTestVisible = false,
            };

            // 初始化：面板打开、树建档、首个页签（草稿还原进它——编辑器文本跨页签关闭保留）
            _state.SetPanelOpen(true);
            // 本工作台接管工具面默认会话（sql_* 缺省 tab 打到用户正看的这个实例；多实例时
            // 后可见者胜出——宿主切页签会走到下面的 IsVisibleChanged）。
            SqlPaneState.SwapDefault(_state);
            try { _tree.Refresh(); } catch { }
            var snap = _state.Snapshot();
            AddTab(string.IsNullOrEmpty(snap.EditorText) ? null : snap.EditorText);
            ApplyTheme(WpfSettings.IsDark);   // 懒创建晚于宿主首刷——构造时自取（TerminalPane 同款）
            RenderStatus(_state.Snapshot());
            // 多实例（2026-11-06）：宿主每开一个 SQL 页签就是一个独立 SqlPane，它们共用一个
            // SqlTabRegistry。切到某个宿主页签时由这里重新发布自己的查询页签表，并把工具面
            // 默认会话指回自己的活动页签——AI 始终打在用户正看着的工作台上。
            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) return;
                SqlPaneState.SwapDefault(_state);
                PublishTabs();
            };
            // 左栏显隐/宽由 WireTreeEvents 的首次构造恢复块统一执行（_lastTreeCollapsed）
        }

        private readonly Border _progressHost;
        private readonly GridSplitter _vSplit;
        private readonly Border _vSplitLine;
        private readonly StackPanel _tabsHost;   // 页签头容器
        private readonly ScrollViewer _tabsStrip;// 页签条（横滚收纳）
        private readonly Border _treeShowBtn;    // 显示左栏（页签条最左；仅左栏隐藏时可见）
        private readonly System.Windows.Shapes.Path _treeShowIcon;   // 显示左栏图标（随主题复涂）
        private readonly Border _addTabBtn;      // 新建查询页签（+）
        private SqlSettingsDialog _settingsDialog;   // 设置弹窗（数据面板底部页脚入口；非模态单例）
        private readonly Border _planExecBtn;    // 含实际计划执行（v4 §2.3：用户动作免审批——与 F5 同语义+STATISTICS XML 包裹）
        private readonly Border _planEstBtn;     // 预估计划（2026-10-26 用户实录补：只编译不执行——SSMS Ctrl+L 同款）
        private readonly System.Windows.Shapes.Path _planExecIcon;   // 实际计划图标（vscode-mssql 填充件，随主题复涂）
        private readonly System.Windows.Shapes.Path _planEstIcon;    // 预估计划图标（vscode-mssql 填充件，随主题复涂）
        private bool _completionEnabled = true;  // 内置补全总闸（持久化，默认开——2026-10-25 用户需求）
        private bool _rankByUsage = true;        // 补全按历史使用频率排序（增强 F2，持久化）
        private bool _hoverInfo = true;          // 编辑器悬停信息（增强 F3，持久化）
        private bool _snippetsEnabled = true;    // 代码片段 + Tab 停靠位（增强 F5，持久化）
        private bool _lintEnabled = true;        // 静态检查（增强 F6，持久化）
        private bool _lintStrict;                // 严格检查模式（SP002/SP004，持久化）
        private bool _applyingSettings;          // 跨面板设置广播回写防御（FeatureChanged 期间）
        private string _editorFontFamily = "Consolas";   // 编辑器字体族（设置弹窗「字体类型」，持久化）
        private double _editorFontSize = 12.5;           // 编辑器字号（设置弹窗「字号」，持久化）
        private SqlPaneSettings _settings;       // 构造时读出的整份设置（落盘时保留未在设置窗暴露的字段）
        private readonly TextBlock _connServerText; // 连接胶囊·端点文字
        private readonly TextBlock _connDbText;     // 连接胶囊·数据库文字
        private readonly Border _connDbPill;        // 数据库胶囊（库名 ▾；未连接=整枚隐藏）
        private readonly System.Windows.Shapes.Path _connDbChevron;   // 数据库胶囊尾 ▾（随主题重涂）
        private bool _connDbAvailable;               // 已连接=数据库胶囊可点（弹库列表）
        private readonly System.Windows.Shapes.Path _connStateIcon; // 连接胶囊·状态图标（未连接=插头/已连接=实心五角星）
        private int _connIconState;                 // 0=未连接 1=已连接 2=连接已断开
        private readonly Border _connPill;          // 端点胶囊（★/插头 + 端点名 ▾；点击=端点列表）
        private readonly StackPanel _connPillHost;  // 两枚胶囊的固定总宽容器（七次裁定；八次收窄 2/3，单枚同样占满）
        private readonly System.Windows.Shapes.Path _connChevron; // 胶囊尾展开箭头（随主题重涂）
        private readonly System.Windows.Shapes.Path _connDisconnectIcon; // 断开本页连接图标（12px；连接卡退役后暂离树，探针仍测其尺寸）
        private bool _connDisconnectAvailable;      // 已连接=断开本页连接动作可用
        private readonly Border _connBar;           // 命令栏（行号1之上：连接胶囊+执行组+注释｜右端打开/保存；底色=编辑器卡）
        private List<SqlProfile> _connProfiles;     // 档案缓存（SaveProfile 后置脏重载——开菜单时 EnsureConnProfiles 重读）
        private bool _connProfilesDirty = true;
        private readonly Border[] _cmdSeps;         // 命令栏分组竖线×1（执行组|编辑簇；随主题重涂）
        private readonly Border _openScriptBtn;     // 命令栏·打开脚本（文件簇，右端）
        private readonly Border _saveScriptBtn;     // 命令栏·保存脚本（文件簇，右端；源文件写回/另存）
        private readonly Border _undoBtn;           // 命令栏·撤销（编辑簇；Ctrl+Z 同义；无历史=灰显禁用）
        private readonly Border _redoBtn;           // 命令栏·重做（编辑簇；Ctrl+Y / Ctrl+Shift+Z 同义）
        private readonly System.Windows.Shapes.Path _undoIcon;   // 撤销图标（随主题+可用态重涂）
        private readonly System.Windows.Shapes.Path _redoIcon;   // 重做图标（随主题+可用态重涂）
        private readonly Border _commentBtn;        // 命令栏·注释/取消注释（编辑簇；Ctrl+/ 同义）
        private System.Windows.Shapes.Path _commentIconGray;   // 注释图标·灰行（文本行，随主题重涂）
        private System.Windows.Shapes.Path _commentIconGreen;  // 注释图标·绿行（已注释的两行）
        private readonly Border _formatBtn;         // 命令栏·格式化 SQL（编辑簇；Ctrl+Shift+F 同义）
        private readonly System.Windows.Shapes.Path _formatIcon;   // 格式化图标（随主题重涂）
        private Popup _connMenu;                    // 当前开着的端点胶囊下拉卡片（2026-11-06 十四次裁定：连接管理并入，不再单开弹层）
        private StackPanel _connMenuPanel;          // 端点卡片内容（端点列表｜动作段｜内嵌连接管理；断开后原地重建）
        private ContextMenu _dbMenu;                // 当前开着的数据库胶囊下拉（原生菜单；库列表异步填）

        /// <summary>设置整体落盘（回显/补全/字体共用 settings.json——Save 是整写；
        /// 未在设置窗暴露的字段沿用构造时读出的值，不被清空）。</summary>
        private SqlPaneSettings SettingsSnapshot()
        {
            var s = _settings != null ? new SqlPaneSettings
            {
                AiSuggestions = _settings.AiSuggestions,
                CompletionEnabled = _settings.CompletionEnabled,
                GhostModelKey = _settings.GhostModelKey,
                GhostModelVariant = _settings.GhostModelVariant,
                GhostDisableThinking = _settings.GhostDisableThinking,
                EditorFontFamily = _settings.EditorFontFamily,
                EditorFontSize = _settings.EditorFontSize,
                TreeCollapsed = _settings.TreeCollapsed,
                TreeWidth = _settings.TreeWidth,
                HistoryCollapsed = _settings.HistoryCollapsed,
                HistoryHeight = _settings.HistoryHeight,
                RankByUsage = _settings.RankByUsage,
                HoverInfo = _settings.HoverInfo,
                SnippetsEnabled = _settings.SnippetsEnabled,
                LintEnabled = _settings.LintEnabled,
                LintStrict = _settings.LintStrict,
            } : new SqlPaneSettings();
            s.CompletionEnabled = _completionEnabled;
            s.EditorFontFamily = _editorFontFamily;
            s.EditorFontSize = _editorFontSize;
            s.RankByUsage = _rankByUsage;
            s.HoverInfo = _hoverInfo;
            s.SnippetsEnabled = _snippetsEnabled;
            s.LintEnabled = _lintEnabled;
            s.LintStrict = _lintStrict;
            s.AiSuggestions = _aiSuggestionsOn;
            s.GhostModelKey = _ghostModelKey;
            s.GhostModelVariant = _ghostModelVariant;
            s.GhostDisableThinking = _ghostDisableThinking;
            return s;
        }

        /// <summary>回显态刷新（设置弹窗改动后 + 设置钮 tooltip 同步）。</summary>
        private void RefreshEchoToggle()
        {
            RefreshSettingsTip();
        }

        /// <summary>内置补全总闸态刷新（设置弹窗改动后 + 设置钮 tooltip 同步）。</summary>
        private void RefreshCompletionToggle()
        {
            RefreshSettingsTip();
        }

        private void RefreshSettingsTip()
        {
            var anchor = _tree != null ? _tree.SettingsButton : null;
            if (anchor == null) return;
            anchor.ToolTip = "设置——回显：" + (_echoToolResults ? "开" : "关")
                + "；内置补全：" + (_completionEnabled ? "开" : "关")
                + "；字体：" + _editorFontFamily + " " + _editorFontSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        }

        private void SetCompletionEnabled(bool on)
        {
            _completionEnabled = on;
            SqlPaneSettingsStore.Default.Save(SettingsSnapshot());
            RefreshCompletionToggle();
            if (!on) { CloseCompletion(); CloseParamHint("gate-off"); }   // 关闸即关已开弹窗（参数提示同闸管——§0.5，评审架构 P2-1 即时关）
        }

        /// <summary>设置弹窗（2026-10-31 三次裁定：参照主程序设置窗的独立窗口形态；
        /// 入口=数据面板底部页脚行，非模态单例，随面板善后关闭）。</summary>
        private void OpenSettingsDialog()
        {
            CloseHover("settings-dialog");
            EndSnippetSession("settings-dialog");
            if (_settingsDialog != null)
            {
                try { _settingsDialog.Activate(); } catch { }
                return;
            }
            var dlg = new SqlSettingsDialog(
                _echoToolResults,
                _completionEnabled,
                _editorFontFamily,
                _editorFontSize,
                echoChanged: on => { _echoToolResults = on; RefreshEchoToggle(); },
                completionChanged: SetCompletionEnabled,
                fontChanged: ApplyEditorFont,
                rankByUsage: _rankByUsage,
                hoverInfo: _hoverInfo,
                snippetsEnabled: _snippetsEnabled,
                lintEnabled: _lintEnabled,
                lintStrict: _lintStrict,
                rankChanged: on => { _rankByUsage = on; SaveFeatureSettings(); },
                hoverChanged: on => { _hoverInfo = on; SaveFeatureSettings(); if (!on) CloseHover("gate-off"); },
                snippetsChanged: on => { _snippetsEnabled = on; SaveFeatureSettings(); },
                lintChanged: on => { bool was = _lintEnabled; _lintEnabled = on; SaveFeatureSettings(); if (was != on) SetLintActive(on); },
                lintStrictChanged: on => { _lintStrict = on; SaveFeatureSettings(); if (_lintEnabled) ScheduleLint(); },
                ai: BuildAiSettingsCard());
            var owner = Application.Current != null ? Application.Current.MainWindow : Window.GetWindow(this);
            if (owner != null && !ReferenceEquals(owner, dlg)) dlg.Owner = owner;
            dlg.Closed += (s, e) => { if (ReferenceEquals(_settingsDialog, dlg)) _settingsDialog = null; };
            _settingsDialog = dlg;
            dlg.Show();
        }

        /// <summary>功能开关落盘（广播由 store 按签名变化触发；回写期静默）。</summary>
        private void SaveFeatureSettings()
        {
            if (_applyingSettings) return;
            SqlPaneSettingsStore.Default.Save(SettingsSnapshot());
        }

        /// <summary>把设置弹窗的字体选择铺到全部页签（编辑器/行号槽/语法高亮层同步失效重绘）。</summary>
        private void ApplyEditorFont(string family, double size)        {
            var fam = string.IsNullOrWhiteSpace(family) ? "Consolas" : family.Trim();
            var fs = Math.Max(8.0, Math.Min(32.0, size));
            if (string.Equals(fam, _editorFontFamily, StringComparison.Ordinal)
                && Math.Abs(fs - _editorFontSize) < 0.01) return;
            _editorFontFamily = fam;
            _editorFontSize = fs;
            var face = new FontFamily(fam);
            foreach (var t in _tabs)
            {
                t.Editor.FontFamily = face;
                t.Editor.FontSize = fs;
                if (t.Overlay != null) t.Overlay.InvalidateFontCache();
                if (t.Gutter != null) t.Gutter.InvalidateFont();
            }
            SqlPaneSettingsStore.Default.Save(SettingsSnapshot());
            RefreshSettingsTip();
        }

        // ── 结果区显隐/最大化（2026-10-26 用户需求：工具行开关钮 + 结果区右上 ⛶/✕）──

        private void RefreshResultToggle()
        {
            if (_resultBtn == null) return;
            (_resultBtn.Child as System.Windows.Shapes.Path).Stroke = _resultVisible ? WpfSettings.AccentBrush : WpfSettings.TextTertiary;
            _resultBtn.ToolTip = _resultVisible
                ? "结果区：显示中。点击隐藏（F5 出结果自动重开）"
                : "结果区：已隐藏。点击显示";
        }

        /// <summary>结果区显隐：隐藏=行4 归零+分隔条收（保留已渲染的结果页签，重开即回）；
        /// 工具行开关与结果区右上 ✕ 同源。2026-11-05 各页签独立：写的是**活动页签**的显隐
        ///（无活动页签=空态兜底，只动 UI）。</summary>
        private void SetResultVisible(bool show)
        {
            bool wasVisible = _resultVisible;
            _resultVisible = show;
            if (!show && _resultMaximized) SetResultMaximized(false);   // 关闭前先还原行比例
            var rows = _rightGrid.RowDefinitions;
            if (show)
            {
                // 重开=还原隐藏前比例，且编辑器行一并改回 Star（2026-10-31 用户实录"只剩状态栏
                // 那么高"）：横分隔条拖过一次会把编辑器行固化成像素高（RestoreElastic 只复原
                // 结果行），只把结果行设 Star 时它只能拿到编辑器吃剩的几十像素。
                double share = _resultShare;
                if (share < MinResultShare || share > 1 - MinResultShare) share = DefaultResultShare;
                rows[2].Height = new GridLength(1 - share, GridUnitType.Star);
                rows[4].Height = new GridLength(share, GridUnitType.Star);
                _resultView.Visibility = Visibility.Visible;
                _hSplit.Visibility = Visibility.Visible;
            }
            else
            {
                if (wasVisible)
                {
                    _rightGrid.UpdateLayout();   // 最大化还原后实高要等布局才可信
                    CaptureResultShare();
                }
                // 编辑器行回 Star 吃满余高：拖动固化过的像素高小于可用高时，底部会留一条
                // 与左树同色的面板底色带（2026-10-31 用户实录"连成一片"）
                rows[2].Height = new GridLength(1, GridUnitType.Star);
                rows[4].Height = new GridLength(0, GridUnitType.Pixel);
                _resultView.Visibility = Visibility.Collapsed;
                _hSplit.Visibility = Visibility.Collapsed;
            }
            RefreshResultToggle();
            SyncResultStateToTab();
        }

        /// <summary>记录当前结果区占比（显隐 toggle 关闭前/切页签前调用；实高无效时保持旧值）。</summary>
        private void CaptureResultShare()
        {
            var rows = _rightGrid.RowDefinitions;
            double e = rows[2].ActualHeight, r = rows[4].ActualHeight;
            if (e > 1 && r > 1) _resultShare = r / (e + r);
        }

        /// <summary>结果区最大化（⛶）：编辑器行收起、结果区吃满余高；还原（▣）回保存的行高
        ///（拖动固化过的像素高也如实还原，非 Star 则回默认 5*）。</summary>
        private void SetResultMaximized(bool max)
        {
            if (max == _resultMaximized) return;
            if (max && !_resultVisible) return;   // 隐藏态不最大化（⛶ 不可见，防程序化路径把行撑回）。
                                                      // 还原(false)不拦：SetResultVisible(false) 关最大化中的
                                                      // 结果区时先置隐藏再调本方法还原行比例——旧守卫连还原一并
                                                      // 拦下，行 2 停在 0px、_resultMaximized 卡 true（编辑器消失）
            var rows = _rightGrid.RowDefinitions;
            if (max)
            {
                _savedEditorRow = rows[2].Height;
                _savedResultRow = rows[4].Height;
                rows[2].Height = new GridLength(0, GridUnitType.Pixel);
                _hSplit.Visibility = Visibility.Collapsed;
                rows[4].Height = new GridLength(1, GridUnitType.Star);
            }
            else
            {
                rows[2].Height = _savedEditorRow.GridUnitType == GridUnitType.Star ? _savedEditorRow : new GridLength(2, GridUnitType.Star);
                rows[4].Height = _savedResultRow.GridUnitType == GridUnitType.Star ? _savedResultRow : new GridLength(3, GridUnitType.Star);
                if (_resultVisible) _hSplit.Visibility = Visibility.Visible;
            }
            _resultMaximized = max;
            _resultView.SetMaximizedVisual(max);
            SyncResultStateToTab();
        }

        /// <summary>当前结果区显示状态（显隐/占比/最大化/还原行高）写回**活动页签**——
        /// 各页签独立记账（2026-11-05 用户裁定）。无活动页签（空态/构造期）空操作。</summary>
        private void SyncResultStateToTab()
        {
            var t = ActiveTabOrNull();
            if (t == null) return;
            t.ResultVisible = _resultVisible;
            t.ResultShare = _resultShare;
            t.ResultMaximized = _resultMaximized;
            t.SavedEditorRow = _savedEditorRow;
            t.SavedResultRow = _savedResultRow;
        }

        /// <summary>离开页签前持久化（切页签/关活动页签）：可见态先抓真实占比（行高此刻
        /// 还是旧页签的），再整份写回。tab 记录=此后切回来的还原依据。</summary>
        private void PersistResultState(EditorTab tab)
        {
            if (tab == null) return;
            if (_resultVisible)
            {
                _rightGrid.UpdateLayout();
                CaptureResultShare();
            }
            tab.ResultVisible = _resultVisible;
            tab.ResultShare = _resultShare;
            tab.ResultMaximized = _resultMaximized;
            tab.SavedEditorRow = _savedEditorRow;
            tab.SavedResultRow = _savedResultRow;
        }

        /// <summary>切回页签时全量恢复其结果区显示状态（须在 RenderTabResults 重挂内容**之后**
        /// 调用——恢复记忆的激活页签要在 Show 重建的页签上做；rememberedActive=重挂前取走的
        /// 记忆值，Show 默认激活的记账已把 tab 字段覆盖成默认值）。不走 SetResultVisible/
        /// SetResultMaximized 状态机：它们隐藏前会 Capture 旧占比，把新页签记录污染成旧页签值。</summary>
        private void ApplyTabResultLayout(EditorTab tab, int? rememberedActive)
        {
            if (tab == null) return;
            bool vis = tab.ResultVisible ?? false;   // null=未定（新页签）视隐藏
            // 还原依据先复位（SetResultMaximized(false) 还原路径读 saved rows）
            _savedEditorRow = tab.SavedEditorRow;
            _savedResultRow = tab.SavedResultRow;
            _resultShare = tab.ResultShare;
            bool maxed = vis && tab.ResultMaximized;   // 隐藏态忽略最大化残留
            if (_resultMaximized != maxed)
            {
                _resultMaximized = maxed;
                _resultView.SetMaximizedVisual(maxed);
            }
            _resultVisible = vis;
            var rows = _rightGrid.RowDefinitions;
            if (vis)
            {
                double share = tab.ResultShare;
                if (share < MinResultShare || share > 1 - MinResultShare) share = DefaultResultShare;
                if (maxed)
                {
                    rows[2].Height = new GridLength(0, GridUnitType.Pixel);
                    rows[4].Height = new GridLength(1, GridUnitType.Star);
                    _hSplit.Visibility = Visibility.Collapsed;
                }
                else
                {
                    rows[2].Height = new GridLength(1 - share, GridUnitType.Star);
                    rows[4].Height = new GridLength(share, GridUnitType.Star);
                    _hSplit.Visibility = Visibility.Visible;
                }
                _resultView.Visibility = Visibility.Visible;
            }
            else
            {
                rows[2].Height = new GridLength(1, GridUnitType.Star);
                rows[4].Height = new GridLength(0, GridUnitType.Pixel);
                _resultView.Visibility = Visibility.Collapsed;
                _hSplit.Visibility = Visibility.Collapsed;
            }
            RefreshResultToggle();
            // 恢复记忆的激活页签（越界=结果集变少，静默留在 Show 的默认激活上）
            if (rememberedActive.HasValue && rememberedActive.Value != _resultView.ActiveTabIdx)
                _resultView.RestoreActiveTab(rememberedActive.Value);
            // 执行状态按页签恢复（RenderTabResults 的 Clear 会清文本——此处统一落回本页签的）
            _statusBar.SetStatusText(tab.ResultStatus ?? "");
        }

        /// <summary>结果统一出口：有新结果而结果区被隐藏 → 自动重开（F5/回显/错误都走此）。</summary>
        private void ShowResult(SqlBatchResult res, string sql)
        {
            ShowResult(res, sql, forceVisible: true);
        }

        /// <summary>forceVisible=false：页签切换重挂结果时不抢结果区显隐（用户隐藏着就保持隐藏）。</summary>
        private void ShowResult(SqlBatchResult res, string sql, bool forceVisible)
        {
            if (forceVisible && !_resultVisible) SetResultVisible(true);
            _resultView.Show(res, sql);
        }

        // 执行钮双态几何缓存（一次性解析——RenderStatus 在工具回显场景高频触发，
        // 每次 Geometry.Parse+Data 重赋值是纯浪费；状态没翻转连 Data 都不碰）
        private static readonly Geometry PlayGeo = Geometry.Parse(GeoPlay);
        private static readonly Geometry StopGeo = Geometry.Parse(GeoStop);
        private bool _execBtnIsStop;   // 当前钮态（false=▶ true=■；防重复赋值）

        /// <summary>执行钮双态（2026-11-01 二次裁定回旧款图标钮）：空闲=绿▶（执行 F5）；
        /// 执行中=红■（点击停止）。每次调用都重涂色（绿色走 SuccessGreen 令牌，主题切换须在
        /// 态不变时也能换到新绿）。</summary>
        private void RefreshExecButton()
        {
            var p = _execBtn.Child as System.Windows.Shapes.Path;
            bool hasTab = ActiveTabOrNull() != null;
            _execBtn.Opacity = hasTab || IsExecuting ? 1.0 : 0.45;
            if (IsExecuting)
            {
                if (!_execBtnIsStop)
                {
                    _execBtnIsStop = true;
                    p.Data = StopGeo;
                }
                p.Fill = WpfSettings.DangerRed;
                _execBtn.ToolTip = "停止执行";
            }
            else
            {
                if (_execBtnIsStop)
                {
                    _execBtnIsStop = false;
                    p.Data = PlayGeo;
                }
                p.Fill = hasTab ? WpfSettings.SuccessGreen : WpfSettings.TextTertiary;
                _execBtn.ToolTip = hasTab
                    ? "执行 (F5)——选中语句优先"
                    : "没有打开的查询页签——Ctrl+T 新建";
            }
        }

        /// <summary>命令栏撤销/重做（2026-11-08 用户需求）：直接驱动活动页签 TextBox 自带的
        /// undo 栈（每页签独立，切页签不串）；动作后回焦编辑器并把可用态同步到图标钮。</summary>
        internal void UndoEdit()
        {
            var ed = _editor;
            if (ed == null || !ed.CanUndo) return;
            ed.Undo();
            ed.Focus();
            RefreshUndoRedo();
        }

        internal void RedoEdit()
        {
            var ed = _editor;
            if (ed == null || !ed.CanRedo) return;
            ed.Redo();
            ed.Focus();
            RefreshUndoRedo();
        }

        /// <summary>撤销/重做钮可用态（无历史=灰显禁用；禁用态仍保留 tooltip 供记快捷键）。
        /// 文本变化/切页签/Theme 重涂都经这里落一次——图标画刷同时承担可用态着色。</summary>
        internal void RefreshUndoRedo()
        {
            ApplyHistoryButton(_undoBtn, _undoIcon, _editor != null && _editor.CanUndo);
            ApplyHistoryButton(_redoBtn, _redoIcon, _editor != null && _editor.CanRedo);
        }

        private static void ApplyHistoryButton(Border btn, System.Windows.Shapes.Path icon, bool enabled)
        {
            if (btn == null) return;
            btn.IsEnabled = enabled;
            btn.Opacity = enabled ? 1.0 : 0.4;
            btn.Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
            if (icon != null) icon.Stroke = enabled ? WpfSettings.TextSecondary : WpfSettings.TextTertiary;
        }

        /// <summary>命令栏分组竖线（1px×18，Divider；ApplyTheme 经 _cmdSeps 重涂）。</summary>
        private static Border MkCmdSeparator()
        {
            return new Border
            {
                Width = 1,
                Height = 18,
                Background = WpfSettings.Divider,
                Margin = new Thickness(7, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
        }

        /// <summary>断开**活动页签**的连接（路径栏断链图标）：别的页签、左树浏览连接都不受影响。</summary>
        private async System.Threading.Tasks.Task DisconnectCurrentAsync()
        {
            var tab = ActiveTabOrNull();
            var snap = tab != null && tab.Session != null ? tab.Session.Snapshot() : null;
            if (snap == null || !snap.Connected) { FlashStatus("当前页签没有连接"); return; }
            if (tab.Executing || _connecting) { FlashStatus("执行中，请先停止"); return; }
            if (!DisconnectTabCore(tab)) { FlashStatus("当前页签没有连接"); return; }
            AfterTabDisconnect(tab);
            FlashStatus("已断开本页连接（其它页签与左侧树不受影响）");
            await System.Threading.Tasks.Task.CompletedTask;
        }
        private readonly DockPanel _toolRow;
        private readonly Border _toolStrip;               // 工具条带底（TabStripBg，比编辑器深一档）
        private readonly Grid _rightGrid;
        private readonly GridSplitter _hSplit;             // 编辑器|结果区分隔（显隐/最大化时同步收放）
        private readonly Border _hSplitLine;               // 横分隔发丝线（1px Divider；随 _hSplit 显隐）
        private readonly Border _resultBtn;                // 结果区显隐开关（命令栏左簇·执行组末位）
        private bool _resultMaximized;                      // 结果区最大化态（⛶/▣）——当前 UI 态，切换页签时随活动页签同步
        private GridLength _savedEditorRow = new GridLength(2, GridUnitType.Star);   // 最大化前编辑器行高（还原；默认同裁定比例）
        private GridLength _savedResultRow = new GridLength(3, GridUnitType.Star);   // 最大化前结果区行高（还原）
        // 以下两态 2026-11-05 用户裁定「各页签间独立」：真相源在各 EditorTab（ResultVisible/ResultShare），
        // 这两个字段只是"当前 UI 态"镜像（激活页签的值）——写入点同步活动页签，切页签 Persist/Apply 全量换。
        private bool _resultVisible = false;     // 结果区显隐（2026-10-28 裁定口径：默认不显示，执行出结果自动重开——只影响本页签）
        /// <summary>结果区占「编辑器+结果区」的行高比例（隐藏前记录，重开按比例还原）。</summary>
        private double _resultShare = DefaultResultShare;
        /// <summary>重开时结果区最低占比：低于此（横分隔条拖把编辑器吃满后留下的比例）回默认比例。</summary>
        private const double MinResultShare = 0.2;
        /// <summary>默认行高比例（2026-11-05 用户裁定：编辑器:结果区=2:3——结果区占 3/5）。
        /// 新页签初始值/越界回退值/最大化还原兜底共用。</summary>
        private const double DefaultResultShare = 0.6;

        /// <summary>探针断言用：工具行行高（RowDefinition.ActualHeight，与树头行等高校验）。</summary>
        internal double GuiTestToolRowHeight
        {
            get { _rightGrid.UpdateLayout(); return _rightGrid.RowDefinitions[0].ActualHeight; }
        }

        /// <summary>探针用：立即熄灭 AI 蓝条（像素断言前清场——Thread.Sleep 会阻塞 dispatcher
        /// 致 DispatcherTimer 不触发，等是不可靠的）。</summary>
        internal void GuiTestExtinguishFlash()
        {
            try { if (_flashTimer != null) _flashTimer.Stop(); } catch { }
            _aiFlash.Background = Brushes.Transparent;
            _aiFlash.Visibility = Visibility.Collapsed;   // RTB.Render 不拾取 Background 变化（探针实测），折叠才可靠
        }

        /// <summary>树列用户宽/折叠态（static：跨页签关闭重开保留，app 会话内）。</summary>
        private static double _lastTreeWidth = 230;
        private static bool _lastTreeCollapsed;

        /// <summary>工具执行结果回显开关（2026-10-24 用户需求：两种模式——回显/不回显）。
        /// 开=sql_query/sql_execute 等工具执行的结果同步刷进面板结果区；关=面板结果区只随
        /// 手动 F5 变化（用户刚看的结果不被 AI 的执行打掉）。static 跨页签重开保留。</summary>
        private static bool _echoToolResults = true;

        /// <summary>隐藏左侧服务器列表：树列与拖动条列一起收 0 宽（2026-11-05 用户裁定「取消
        /// 自动隐藏」——原 4px 悬停条/悬停唤出整条撤除；同日再裁定：隐藏时拖动条列也不留死宽）。
        /// 幂等并落盘。</summary>
        internal void CollapseTree()
        {
            var col = ColumnDefinitions[0];
            if (col.Width.Value >= 160) _lastTreeWidth = col.Width.Value;
            col.MinWidth = 0;
            col.Width = new GridLength(0, GridUnitType.Pixel);
            ColumnDefinitions[1].Width = new GridLength(0, GridUnitType.Pixel);   // 拖动条列归 0（编辑器贴面板左缘）
            _vSplit.Visibility = Visibility.Collapsed;
            _lastTreeCollapsed = true;
            SyncTreeShowButton();
            SaveTreeState();
        }

        /// <summary>展开左侧服务器列表：恢复记忆宽（≥160）与 6px 拖动条列。幂等并落盘。</summary>
        internal void ExpandTree()
        {
            var col = ColumnDefinitions[0];
            col.MinWidth = 160;
            col.Width = new GridLength(Math.Max(160, _lastTreeWidth), GridUnitType.Pixel);
            ColumnDefinitions[1].Width = new GridLength(TreeSplitterWidth, GridUnitType.Pixel);
            _vSplit.Visibility = Visibility.Visible;
            _lastTreeCollapsed = false;
            SyncTreeShowButton();
            SaveTreeState();
        }

        // ── 左栏显隐（2026-11-05 用户裁定：取消自动隐藏/图钉——头行改隐藏钮，编辑器页签条
        //    左端出现「显示左栏」钮；只有 0 宽/记忆宽两态，无悬停触发区、无滑出动画）──

        private bool _treeStateRestored;                 // 启动恢复只做一次（重建树不重复恢复）
        private bool _treeStateRestoring;                // 恢复期间 SaveTreeState 静默（不回写刚读入的值）

        // ── 执行历史（2026-11-06 用户需求：左栏下部执行历史分区）──

        /// <summary>SqlHistoryService.Changed 订阅句柄（Shutdown 退订用——面板实例级，勿挂树）。</summary>
        private readonly Action _onHistoryChanged;
        /// <summary>设置功能开关广播订阅句柄（Shutdown 退订）。</summary>
        private readonly Action<SqlPaneSettings> _onFeatureSettingsChanged;

        /// <summary>跨面板功能开关同步：只改本面板内存态与 UI，**不回写设置**（防 A↔B 循环）。</summary>
        private void OnFeatureSettingsChanged(SqlPaneSettings f)
        {
            if (!_alive || f == null || _applyingSettings) return;
            _applyingSettings = true;
            try
            {
                bool completionWas = _completionEnabled;
                bool lintWas = _lintEnabled;
                bool strictWas = _lintStrict;
                bool aiWas = _aiSuggestionsOn;
                _completionEnabled = f.CompletionEnabled;
                _rankByUsage = f.RankByUsage;
                _hoverInfo = f.HoverInfo;
                _snippetsEnabled = f.SnippetsEnabled;
                _lintEnabled = f.LintEnabled;
                _lintStrict = f.LintStrict;
                _aiSuggestionsOn = f.AiSuggestions;
                _ghostModelKey = f.GhostModelKey;
                _ghostModelVariant = f.GhostModelVariant;
                _ghostDisableThinking = f.GhostDisableThinking;
                if (completionWas && !_completionEnabled) { CloseCompletion(); CloseParamHint("gate-off"); }
                if (!_hoverInfo) CloseHover("gate-off");
                if (lintWas != _lintEnabled) SetLintActive(_lintEnabled);
                else if (_lintEnabled && strictWas != _lintStrict) ScheduleLint();
                if (aiWas != _aiSuggestionsOn)
                {
                    NotifyAdvisor();
                    if (_aiSuggestionsOn) EnsureAdvisor();
                    else DisposeAdvisor();
                }
                if (_settingsDialog != null)
                {
                    _settingsDialog.SyncFeatures(_completionEnabled, _rankByUsage, _hoverInfo, _snippetsEnabled, _lintEnabled, _lintStrict);
                    _settingsDialog.SyncAi(_aiSuggestionsOn, _ghostModelKey, _ghostModelVariant, _ghostDisableThinking);
                }
                RefreshCompletionToggle();
            }
            finally { _applyingSettings = false; }
        }
        private bool _historyStateRestored;              // 布局恢复只做一次（重建树不重复恢复）
        private bool _historyStateRestoring;             // 恢复期间 SaveHistoryState 静默

        /// <summary>服务事件 → UI：只 BeginInvoke 异步 marshal（事件来自线程池结算线程——同步
        /// Invoke 会卡执行方；审核架构 P1 范式同 OnTabChanged）。</summary>
        private void OnHistoryServiceChanged()
        {
            var d = Application.Current != null ? Application.Current.Dispatcher : Dispatcher;
            if (d == null) return;
            d.BeginInvoke(new Action(() =>
            {
                if (!_alive) return;
                var hp = _tree != null ? _tree.HistoryPanel : null;
                if (hp != null) hp.SetEntries(SqlHistoryService.Snapshot());
            }));
        }

        /// <summary>历史条目回填当前页签（双击/右键菜单）：整替换编辑器文本——ApplyToolText 单
        /// undo 姿势（Ctrl+Z 可回退）＋PushEditorState（否则 sql_get_state 读旧文本）；不触发
        /// AI 蓝条（蓝条=AI 改写标识，历史回填是用户动作）；不自动切连接。页签全关=先开一张。</summary>
        private void ApplyHistoryEntry(SqlHistoryEntry e)
        {
            if (e == null || string.IsNullOrEmpty(e.Sql)) return;
            var tab = ActiveTabOrNull();
            if (tab == null || _editor == null)
            {
                AddTab(e.Sql);
                FocusEditor();
                FlashStatus("已回填历史语句到新页签");
                return;
            }
            ApplyToolText(_editor, e.Sql);
            PushEditorState();
            try { _editor.CaretIndex = 0; _editor.ScrollToHome(); } catch { }
            FocusEditor();
            FlashStatus("已回填历史语句（Ctrl+Z 可撤销）");
        }

        /// <summary>菜单「复制」。</summary>
        private static void CopyHistoryEntry(SqlHistoryEntry e)
        {
            if (e == null || string.IsNullOrEmpty(e.Sql)) return;
            try { Clipboard.SetText(e.Sql); } catch { }
        }

        /// <summary>历史分区布局落盘（拖高/折叠切换后；恢复期静默——同 SaveTreeState 口径）。</summary>
        private void SaveHistoryState()
        {
            if (_historyStateRestoring || _settings == null || _tree == null) return;
            _settings.HistoryCollapsed = _tree.HistoryPanel != null && _tree.HistoryPanel.IsCollapsed;
            var h = _tree.HistoryRowHeight;
            if (h >= SqlHistoryPanel.MinHeight) _settings.HistoryHeight = h;
            SqlPaneSettingsStore.Default.Save(SettingsSnapshot());
        }

        /// <summary>左栏态落盘（隐藏/展开/关停时——settings.json 整写；恢复期静默）。</summary>
        private void SaveTreeState()
        {
            if (_treeStateRestoring || _settings == null) return;
            _settings.TreeCollapsed = TreeCollapsed;
            _settings.TreeWidth = Math.Max(160, _lastTreeWidth);
            SqlPaneSettingsStore.Default.Save(SettingsSnapshot());
        }

        /// <summary>「显示左栏」钮可见性：只在左栏隐藏时出现（展开态折叠不占位——首签保持
        /// 贴编辑器卡左线）。</summary>
        private void SyncTreeShowButton()
        {
            if (_treeShowBtn != null)
                _treeShowBtn.Visibility = TreeCollapsed ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>树列当前是否隐藏（探针断言用）。0 宽=隐藏；展开态 MinWidth=160，无中间值误判。</summary>
        internal bool TreeCollapsed { get { return ColumnDefinitions[0].Width.Value < 1; } }

        /// <summary>探针：树列当前像素宽（探针断言用）。</summary>
        internal double TreeColumnWidth { get { return ColumnDefinitions[0].Width.Value; } }

        /// <summary>探针：树拖动条列当前像素宽（隐藏态应为 0——不留死宽）。</summary>
        internal double TreeSplitterColumnWidth { get { return ColumnDefinitions[1].Width.Value; } }

        // ── GuiTest：左栏显隐/工具条带/页签头回归口 ──

        /// <summary>探针：隐藏左栏（真实 CollapseTree 路径）。</summary>
        internal void GuiTestHideTree() { CollapseTree(); }

        /// <summary>探针：显示左栏（真实 ExpandTree 路径）。</summary>
        internal void GuiTestShowTree() { ExpandTree(); }

        /// <summary>探针：页签条左端「显示左栏」钮（几何/点击断言用）。</summary>
        internal Border GuiTestTreeShowButton { get { return _treeShowBtn; } }

        /// <summary>探针：「显示左栏」钮当前可见态（左栏隐藏才可见）。</summary>
        internal bool GuiTestTreeShowButtonVisible
        {
            get { return _treeShowBtn != null && _treeShowBtn.Visibility == Visibility.Visible; }
        }

        /// <summary>探针：树重建等价（RebuildTree 真实路径——z 序/事件重接回归口）。</summary>
        internal void GuiTestRebuildTree() { RebuildTree(); }

        // ── GuiTest：执行历史分区（--sqlhistoryprobe / NUnit UI 断言口）──

        /// <summary>探针：历史面板（条目数/条目取值/清空钮/空态等细断言走面板自身 GuiTest）。</summary>
        internal SqlHistoryPanel GuiTestHistoryPanel { get { return _tree != null ? _tree.HistoryPanel : null; } }

        /// <summary>探针：历史条目数。</summary>
        internal int GuiTestHistoryCount { get { var hp = GuiTestHistoryPanel; return hp != null ? hp.GuiTestCount : -1; } }

        /// <summary>探针：历史区行像素高（折叠态 0）。</summary>
        internal double GuiTestHistoryRowHeight { get { return _tree != null ? _tree.HistoryRowHeight : -1; } }

        /// <summary>探针：历史区折叠态。</summary>
        internal bool GuiTestHistoryCollapsed { get { var hp = GuiTestHistoryPanel; return hp == null || hp.IsCollapsed; } }

        /// <summary>探针：注入条目后等服务推送刷进列表（BeginInvoke marshal——排空两拍）。</summary>
        internal void GuiTestPumpHistoryRefresh()
        {
            var d = Application.Current != null ? Application.Current.Dispatcher : Dispatcher;
            if (d == null) return;
            d.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.Loaded);
            d.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>探针：工具条带底元素（背景色断言——比编辑器深一档）。</summary>
        internal FrameworkElement GuiTestToolStrip { get { return _toolStrip; } }

        /// <summary>探针：活动页签头元素（背景/标题与 × 间距断言）。</summary>
        internal Border GuiTestActiveTabHeader { get { return _activeTab >= 0 && _activeTab < _tabs.Count ? _tabs[_activeTab].Header : null; } }

        /// <summary>探针：第 i 张页签头元素（非激活页签视觉态/悬停断言）。</summary>
        internal Border GuiTestTabHeaderAt(int i) { return i >= 0 && i < _tabs.Count ? _tabs[i].Header : null; }

        /// <summary>探针：改活动页签标题（长标题挤压 × 回归用——正常流程标题是自增序号）。</summary>
        internal void GuiTestRenameActiveTab(string text) { if (_activeTab >= 0 && _activeTab < _tabs.Count) _tabs[_activeTab].TitleText.Text = text; }

        /// <summary>分隔条拖完善后（2026-10-25 修"仅右栏 SQL 页签右侧露卡片底色条"）：
        /// WPF GridSplitter 拖动会把相邻的弹性 Star 列固化成像素宽（宿主侧同款缺陷同修法，
        /// 见 MainWindow 分隔条注释）——固化后面板变宽（如切仅右栏右栏铺满全窗）时固化列
        /// 不再扩展，右侧空出一条卡片底色带（用户实录亮宿主下 #F8F9FA 白条）。拖完还原：
        /// 列方向右列（编辑器/结果区）回 Star 吃剩余宽、树保持用户像素宽；行方向结果区行
        /// 回 Star 吃剩余高、编辑器保持用户像素高。</summary>
        internal void RestoreElasticAfterSplitDrag()
        {
            if (ColumnDefinitions.Count > 2 && ColumnDefinitions[2].Width.GridUnitType != GridUnitType.Star)
                ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            // 行号 2026-10-25 起：4=结果区（0 工具行|1 连接路径栏|2 编辑器|3 分隔|4 结果区）。
            // 隐藏态跳过（2026-10-29 用户实录"编辑器下方露 ~1/6 高空白带"）：默认隐藏（10-28
            // 裁定）时行 4 被显隐逻辑故意归零 0px——0px 同样"不是 Star"，会被这里误当拖动固化
            // 复原成 1*：行活了、控件仍 Collapsed=面板底色空白带（截图像素实测编辑器:空白
            // =723:145≈5:1，正是 1* 复活值）。0px 是设计态不是缺陷态，可见态才做弹性还原。
            if (_resultVisible && _rightGrid != null && _rightGrid.RowDefinitions.Count > 4
                && _rightGrid.RowDefinitions[4].Height.GridUnitType != GridUnitType.Star)
                _rightGrid.RowDefinitions[4].Height = new GridLength(1, GridUnitType.Star);
        }

        /// <summary>测试/探针用：右侧编辑器|结果区网格（行固化断言）。</summary>
        internal Grid GuiTestRightGrid { get { return _rightGrid; } }

        // ── GuiTest：结果区显隐/最大化（--plugpaneprobe C8 断言口） ──

        /// <summary>探针：结果区行实高（隐藏=0/正常/最大化=吃满余高）。</summary>
        internal double GuiTestResultRowHeight { get { _rightGrid.UpdateLayout(); return _rightGrid.RowDefinitions[4].ActualHeight; } }

        /// <summary>探针：编辑器行实高（最大化=0）。</summary>
        internal double GuiTestEditorRowHeight { get { _rightGrid.UpdateLayout(); return _rightGrid.RowDefinitions[2].ActualHeight; } }

        /// <summary>探针：结果区当前可见态。</summary>
        internal bool GuiTestResultVisible { get { return _resultVisible; } }

        /// <summary>探针：程序化切换结果区显隐（走真实 SetResultVisible 路径）。</summary>
        internal void GuiTestToggleResult() { SetResultVisible(!_resultVisible); }

        /// <summary>探针：程序化切换结果区最大化（走真实 SetResultMaximized 路径）。</summary>
        internal void GuiTestToggleResultMax() { SetResultMaximized(!_resultMaximized); }

        /// <summary>探针：结果区当前激活页签序号（-1=无——各页签独立记忆断言口）。</summary>
        internal int GuiTestResultActiveTab { get { return _resultView.ActiveTabIdx; } }

        // ── GuiTest：分隔发丝线（2026-11-08 恢复可见框线断言口） ──

        /// <summary>探针/测试：左栏拖动条列宽常量（发丝线恢复后 = 6）。</summary>
        internal double GuiTestTreeSplitterWidth { get { return TreeSplitterWidth; } }

        /// <summary>探针/测试：竖拖条控件（宽 6/命中带）。</summary>
        internal GridSplitter GuiTestVSplit { get { return _vSplit; } }

        /// <summary>探针/测试：横拖条控件（高 6/命中带）。</summary>
        internal GridSplitter GuiTestHSplit { get { return _hSplit; } }

        /// <summary>探针/测试：竖分隔发丝线（1px，视觉树内，IsHitTestVisible=false）。</summary>
        internal Border GuiTestVSplitLine { get { return _vSplitLine; } }

        /// <summary>探针/测试：横分隔发丝线（1px，视觉树内，IsHitTestVisible=false）。</summary>
        internal Border GuiTestHSplitLine { get { return _hSplitLine; } }

        // ── GuiTest：常驻状态条（2026-11-05「每个页签都有状态栏，一直在显示」断言口） ──

        /// <summary>探针：常驻状态条可见态（结果区隐藏/最大化也应 true）。读设计态 Visibility
        ///而非 IsVisible——后者要真窗口 PresentationSource，离屏 STA 测试恒 false。</summary>
        internal bool GuiTestStatusBarVisible { get { return _statusBar.Visibility == System.Windows.Visibility.Visible; } }

        /// <summary>探针：状态条当前执行状态文本。</summary>
        internal string GuiTestStatusBarText { get { return _statusBar.GuiTestStatusText; } }

        /// <summary>探针：程序化落执行状态（走真实 ShowExecStatus 收尾路径）。</summary>
        internal void GuiTestShowExecStatus(string msg) { ShowExecStatus(msg); }

        /// <summary>探针：状态条在右列的行号（常驻行=5）。</summary>
        internal int GuiTestStatusBarRowInPane { get { return GetRow(_statusBar); } }

        /// <summary>探针：程序化点结果区页签（走真实 Activate 路径——独立记忆记账断言用）。</summary>
        internal void GuiTestActivateResultTab(int i) { _resultView.GuiTestActivateTab(i); }

        /// <summary>探针：程序化关页签（走真实 CloseTab 路径——空态/独立性断言用）。</summary>
        internal void GuiTestCloseTab(int idx) { if (idx >= 0 && idx < _tabs.Count) CloseTab(_tabs[idx]); }



        // ── 图标钮（2026-10-25 用户裁定 mssql 式：文字按钮图标化；二轮精修 Codicon 风
        //    16 网格——圆角三角/贝塞尔凹边星点/曲线灯泡/270°圆弧电源，填充/描边两工厂）──

        // 全套 Lucide（ISC 许可）24 网格线稿按 2/3 缩 16 网格（2026-10-29 用户裁定「也用 SVG」），
        // 圆角端点，与左栏头行三钮同族；▶/■ 为实心件（Lucide 多边形/圆角矩形）。
        // 描边 1.2 + Stretch.None（2026-10-29 用户二次裁定「这些按钮太粗了」）：旧版
        // Stretch.Uniform 把 12 网格字形放大到 16（×1.33），描边被几何变换一起放大到
        // 约 1.8px——图标越界比例越大越粗（＋号 ×1.7 最明显）。改原尺寸落笔（Lucide
        // 自带留白就是光学尺寸，字形不再被拉大），描边降 1.2，整族按钮轻一档。
        internal const double IconStrokeWidth = 1.2;
        private const string GeoPlay = "M4,2 L13.33,8 L4,14 Z";
        private const string GeoStop = "M3.33,2 H12.67 A1.33,1.33 0 0 1 14,3.33 V12.67 A1.33,1.33 0 0 1 12.67,14 H3.33 A1.33,1.33 0 0 1 2,12.67 V3.33 A1.33,1.33 0 0 1 3.33,2 Z";
        // 预估/实际执行计划（2026-11-08 用户裁定「对齐 vscode mssql 的预估执行计划和实际
        // 执行计划图标」）：直接采用 microsoft/vscode-mssql 的 media/executionPlan_dark.svg
        // 与 media/enableActualExecutionPlan_light.svg（MIT）——16 网格**填充**路径（非本族
        // 线稿），实心框树/空心方块+双向箭头按原坐标 1:1 落笔，只把颜色接到主题 TextSecondary。
        // 同日第二次裁定「这2个图标的大小有点大，跟其他的不匹配」：原样落笔墨迹预估
        // 14.25×15、实际 16×16，比邻居（注释 13×13/格式化 14×12/撤销 12×12）大一圈；
        // 改用居中 ScaleTransform 分别缩 0.85/0.80（Data 坐标不动，FillContains 测试点仍有效），
        // 墨迹落到 12.1×12.8 / 12.8×12.8，与注释/撤销齐平。
        private const string GeoPlan = "M5,5H0V0H5ZM1,4H4V1H1Z M16,5H11V0h5ZM12,4h3V1H12Z M7.975.525l.75.75-.684.692H11V3.033H8.041l.684.692-.75.75L6,2.5Z M5,16H0V11H5ZM1,15H4V12H1Z M4.475,7.975l-.75.75-.692-.684V11H1.967V8.041l-.692.684-.75-.75L2.5,6Z";
        private const string GeoPlanEst = "M13.06,10.49H15v5H10.22v-5h1.89v-2H3.59v2H5.48v5H.75v-5h1.9v-3H7.38v-2H5.48v-5h4.74v5H8.33v2h4.74Z";
        private const double PlanEstScale = 0.85;
        private const double PlanExecScale = 0.80;
        private static void ApplyPlanIconScale(System.Windows.Shapes.Path icon, double scale)
        {
            icon.RenderTransformOrigin = new Point(0.5, 0.5);
            icon.RenderTransform = new ScaleTransform(scale, scale);
        }
        // 断开连接=断链（Lucide unlink，2026-10-29 用户裁定：旧电源符号像"关机"，语义不对）。
        // 两段链环左右分离+四角断裂短线；不用 unplug——工具行已有两枚斜向双块造型的
        // 执行计划图标，插头款混在同一排辨识度差；断链横向开口与它们区分明显
        private const string GeoDisconnect = "M12.56,8.17 L13.71,7.03 A3.34,3.34 0 0 0 13.63,2.31 A3.34,3.34 0 0 0 9,2.31 L7.85,3.45 M3.45,7.83 L2.31,8.97 A3.34,3.34 0 0 0 2.39,13.69 A3.34,3.34 0 0 0 7.02,13.69 L8.16,12.55 M5.33,1.33 L5.33,3.33 M1.33,5.33 L3.33,5.33 M10.67,14.67 L10.67,12.67 M14.67,10.67 L12.67,10.67";
        // 连接状态图标（2026-10-31 用户裁定）：路径栏行首的 ●/○ 文字点退役，改图标——
        // 未连接=插头（线稿），已连接=实心五角星；连接已断开沿用插头、染危险红。
        private const string GeoPlug = "M6.2,1.33 V4.8 M9.8,1.33 V4.8 M4.67,4.8 H11.33 V8 A1.33,1.33 0 0 1 10,9.33 H6 A1.33,1.33 0 0 1 4.67,8 Z M8,9.33 V14.67";
        private const string GeoStarSolid = "M8,1.2 L9.65,5.74 L14.47,5.9 L10.66,8.87 L12,13.5 L8,10.8 L4,13.5 L5.34,8.87 L1.53,5.9 L6.35,5.74 Z";
        private const string GeoResult = "M3.33,2 H12.67 A1.33,1.33 0 0 1 14,3.33 V12.67 A1.33,1.33 0 0 1 12.67,14 H3.33 A1.33,1.33 0 0 1 2,12.67 V3.33 A1.33,1.33 0 0 1 3.33,2 Z M8,2 L8,14 M2,6.67 L14,6.67 M2,11.33 L14,11.33";
        /// <summary>连接胶囊尾的展开箭头（2026-11-02 方案 01）：chevron-down，16 网格线稿。</summary>
        private const string GeoChevronDown = "M4,6 L8,10 L12,6";
        /// <summary>打开脚本（2026-11-01 命令栏）：folder-open，与 SqlServerTree.GeoFolderOpen 同形（16 网格线稿）。</summary>
        private const string GeoFolderOpen = "m4,9.33 l0.97,-1.93 A1.33,1.33 0 0 1 6.16,6.67 H13.33 a1.33,1.33 0 0 1 1.29,1.67 l-1.03,4 a1.33,1.33 0 0 1 -1.29,1 H2.67 a1.33,1.33 0 0 1 -1.33,-1.33 V3.33 a1.33,1.33 0 0 1 1.33,-1.33 h2.6 a1.33,1.33 0 0 1 1.13,0.6 l0.54,0.8 a1.33,1.33 0 0 0 1.11,0.6 H12 a1.33,1.33 0 0 1 1.33,1.33 v1.33";

        /// <summary>显示左栏（Lucide panel-left-open 缩 16 网格：面板框 + 左分栏线 + 右指箭头）。</summary>
        private const string GeoSidebarOpen = "M3.33,2 H12.67 A1.33,1.33 0 0 1 14,3.33 V12.67 A1.33,1.33 0 0 1 12.67,14 H3.33 A1.33,1.33 0 0 1 2,12.67 V3.33 A1.33,1.33 0 0 1 3.33,2 Z M6,2 V14 M9.33,6 L11.33,8 L9.33,10";
        /// <summary>保存脚本（2026-11-01 命令栏）：软盘轮廓+标签槽+护套（save，Lucide 线稿 24→16 缩放）。</summary>
        private const string GeoSave = "M10.13,2 A1.33,1.33 0 0 1 11.07,2.4 L13.6,4.93 A1.33,1.33 0 0 1 14,5.87 V12.67 A1.33,1.33 0 0 1 12.67,14 H3.33 A1.33,1.33 0 0 1 2,12.67 V3.33 A1.33,1.33 0 0 1 3.33,2 Z M11.33,14 V9.33 A0.67,0.67 0 0 0 10.66,8.66 H5.33 A0.67,0.67 0 0 0 4.66,9.33 V14 M4.67,2 V4.67 A0.67,0.67 0 0 0 5.34,5.34 H10";
        /// <summary>注释/取消注释（2026-11-02 用户裁定「改为跟 SSMS 一样的注释图标」）：
        /// SSMS Query Editor 工具条的 Comment Selection 同款——段落式文本行（顶行左侧一小截
        /// 短标记 + 四行长短错落的正文），中间两行染绿表示「已被注释」；灰、绿两条 Path
        /// 叠成双色 16 网格线稿（绿取自 SuccessGreen，随主题复涂）。</summary>
        private const string GeoCommentLines = "M2.8,2.6 H4 M6.4,2.6 H14 M8.8,11.3 H14 M4.8,14.2 H14";
        private const string GeoCommentGreen = "M6.4,5.5 H14 M6.4,8.4 H14";
        /// <summary>格式化 SQL（2026-11-08 用户需求）：缩进箭头 + 阶梯排布的语句行
        /// （Lucide indent-increase 缩 16 网格；读作「重排缩进」）。</summary>
        private const string GeoFormat = "M2,3.33 H14 M7.33,8 H14 M7.33,12.67 H14 M2,6.4 L4,8 L2,9.6";
        /// <summary>撤销（2026-11-08 用户需求 + 同日「图标太大，不够紧凑」）：回弯箭头 + 收窄
        /// 的回环，Lucide undo-2 缩 16 网格（11×11 见方，与注释/格式化图标光学尺寸齐平；
        /// 旧 undo 是 12×6.7 的扁宽弧，在钮里显大）。</summary>
        private const string GeoUndo = "M6,9.33 L2.67,6 L6,2.67 M2.67,6 H9.67 A3.67,3.67 0 0 1 9.67,13.33 H7.33";
        /// <summary>重做/反撤销：Lucide redo-2（undo-2 水平镜像），16 网格线稿。</summary>
        private const string GeoRedo = "M10,9.33 L13.33,6 L10,2.67 M13.33,6 H6.33 A3.67,3.67 0 0 0 2.67,9.67 A3.67,3.67 0 0 0 6.33,13.33 H8.67";
        /// <summary>打开脚本超过该字节数先确认：纯 TextBox+着色覆层，超大脚本会卡 UI。</summary>
        private const long ScriptWarnBytes = 2L * 1024 * 1024;

        private static System.Windows.Shapes.Path IconFill(string data)
        {
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Fill = WpfSettings.TextSecondary,
                Width = 16,
                Height = 16,
                Stretch = Stretch.None,
            };
        }

        private static System.Windows.Shapes.Path IconStroke(string data)
        {
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Stroke = WpfSettings.TextSecondary,
                StrokeThickness = IconStrokeWidth,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
                Width = 16,
                Height = 16,
                Stretch = Stretch.None,
            };
        }

        private static Border MakeFillIconButton(string geo, string tip)
        {
            return MkIconBorder(IconFill(geo), tip);
        }

        private static Border MakeStrokeIconButton(string geo, string tip)
        {
            return MkIconBorder(IconStroke(geo), tip);
        }

        /// <summary>SSMS 注释图标=双色线稿：灰行（正文/缩进）叠绿行（中间两行已注释）。</summary>
        private Border MakeCommentIconButton(string tip)
        {
            _commentIconGray = IconStroke(GeoCommentLines);
            _commentIconGreen = IconStroke(GeoCommentGreen);
            _commentIconGreen.Stroke = WpfSettings.SuccessGreen;
            var stack = new Grid { Width = 16, Height = 16 };
            stack.Children.Add(_commentIconGray);
            stack.Children.Add(_commentIconGreen);
            return MkIconBorder(stack, tip);
        }

        private static Border MkIconBorder(UIElement icon, string tip)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(6),
                // 2026-11-08 用户裁定「现在的图标我觉得太大了，不够紧凑」：内边距 6,5→4,4，
                // 图标钮 28×26→24×24——字形保持 16（2026-10-29 自然尺寸裁定），只收紧
                // 间距与悬停底，整条命令栏图标排布更密。
                Padding = new Thickness(4, 4, 4, 4),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tip,
                Child = icon,
                VerticalAlignment = VerticalAlignment.Center,
            };
            b.MouseEnter += (s, e) => b.Background = WpfSettings.ListHover;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            return b;
        }

        // ── 编辑器多页签（2026-10-25 用户需求 mssql 式：+新建/×关闭/Ctrl+T；连接面板级共享，
        //    新页签天然继承当前连接与数据库）──

        /// <summary>新建页签并激活（initialText=null 空编辑器）。每页签独立
        /// editor/overlay/行号槽/undo 栈 + **独占连接会话**；非活动页签移出视觉树。
        /// target=连接目标（null=复制活动页签当前目标）；autoConnect=true（默认）时有可用凭据
        /// （Windows 认证/内存密码/档案 DPAPI 密文）即自动连接，缺密码保持未连接、首次执行时提示
        /// （2026-10-29 用户裁定）；autoConnect=false=只记目标不连——恢复页签用，打开软件后各页签
        /// 不自动连接数据库（2026-11-06 用户需求）。
        /// title（查看定义）：页签标题=对象名；恢复页签只存文本不存标题，重启回退「查询 N」。</summary>
        internal EditorTab AddTab(string initialText = null, string title = null, SqlTabRestore target = null,
            bool autoConnect = true)
        {
            var tab = MakeEditorTab(target);
            _tabs.Add(tab);
            _tabsHost.Children.Add(tab.Header);
            AttachTabEvents(tab);
            ActivateTab(_tabs.Count - 1);   // 先激活（_editor 字段就位）再放文本——TextChanged 处理器里 NotifyAdvisor 读 _editor
            if (!string.IsNullOrEmpty(initialText))
            {
                tab.Editor.Text = initialText;
                // 载入不算可撤销编辑：宿主内 Text= 会记一条 undo 单元，撤销按钮一点就把
                // 刚打开的脚本/定义整篇清空（2026-11-08 实测；开关 IsUndoEnabled 清栈）。
                tab.Editor.IsUndoEnabled = false;
                tab.Editor.IsUndoEnabled = true;
                RefreshUndoRedo();
            }
            if (!string.IsNullOrEmpty(title)) tab.TitleText.Text = title;
            SaveTabsNow();   // 结构变化即落盘（未启用恢复=空操作）
            PublishTabs();
            if (autoConnect) TryAutoConnect(tab);
            return tab;
        }

        // ── 打开脚本文件（2026-10-31 调研结论：+ 之后的左簇入口；新页签载入副本）──

        /// <summary>文件对话框 → 逐个载入新页签（可多选）。新页签沿用当前连接的页签；
        /// 取消/全部失败不新增页签。</summary>
        internal void OpenScriptDialog()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "打开脚本文件",
                Filter = "SQL 脚本 (*.sql)|*.sql|所有文件 (*.*)|*.*",
                Multiselect = true,
            };
            if (dlg.ShowDialog() != true) return;
            int opened = 0;
            string last = "";
            foreach (var path in dlg.FileNames)
            {
                if (!OpenScriptFile(path)) continue;
                opened++;
                last = Path.GetFileName(path);
            }
            if (opened == 1) FlashStatus("已打开脚本「" + last + "」——新页签副本，不改动原文件");
            else if (opened > 1) FlashStatus("已打开 " + opened + " 个脚本文件——新页签副本，不改动原文件");
        }

        /// <summary>把一个脚本文件载入新页签（标题=文件名）。编码：BOM 优先，其次严格 UTF-8，
        /// 失败回退 GBK(936)——无 BOM 的中文 GBK 脚本按 UTF-8 读会整片乱码。</summary>
        internal bool OpenScriptFile(string path)
        {
            try
            {
                var len = new FileInfo(path).Length;
                if (len > ScriptWarnBytes)
                {
                    long mb = (len + 1024 * 1024 - 1) / (1024 * 1024);
                    if (MessageBox.Show("脚本约 " + mb + " MB，载入与语法着色可能卡顿。仍要打开吗？",
                            "打开脚本文件", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                        return false;
                }
                var tab = AddTab(ReadScriptText(path), Path.GetFileName(path));
                if (tab != null) tab.SourcePath = path;   // 2026-11-01 命令栏保存：源文件写回（副本语义不变，只有用户主动保存才落盘）
                return true;
            }
            catch (Exception ex)
            {
                FlashStatus("打开脚本失败：" + SqlBatchResult.FirstLine(ex.Message ?? "", 80));
                return false;
            }
        }

        /// <summary>保存脚本（2026-11-01 方案C 命令栏/Ctrl+S）：活动页签有源文件（打开脚本带入，
        /// 或上次另存的路径）直接写回；普通查询页签弹另存对话框。UTF-8 带 BOM——SSMS/记事本
        /// 直开不乱码。保存成功不换页签标题（查询 N 保持，文件页签标题本就是文件名）。</summary>
        internal void SaveScript()
        {
            var tab = ActiveTabOrNull();
            if (tab == null) { FlashStatus("没有打开的查询页签——Ctrl+T 新建"); return; }
            var path = tab.SourcePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存脚本",
                    Filter = "SQL 脚本 (*.sql)|*.sql|所有文件 (*.*)|*.*",
                    FileName = SuggestScriptName(tab),
                };
                if (dlg.ShowDialog() != true) return;
                path = dlg.FileName;
            }
            try
            {
                File.WriteAllText(path, tab.Editor.Text, new UTF8Encoding(true));
                tab.SourcePath = path;
                FlashStatus("已保存：" + path);
            }
            catch (Exception ex)
            {
                FlashStatus("保存失败：" + SqlBatchResult.FirstLine(ex.Message ?? "", 80));
            }
        }

        /// <summary>另存默认文件名：页签标题（无扩展名补 .sql；非法字符换 _）。</summary>
        private static string SuggestScriptName(EditorTab tab)
        {
            var name = tab.TitleText.Text ?? "";
            if (string.IsNullOrEmpty(name) || name.IndexOf('.') < 0) name = name + ".sql";
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        private static string ReadScriptText(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(936).GetString(bytes); }
        }

        // ── 工具面页签命令（2026-11-08 用户需求「页签新增和关闭、保存功能让 AI 可以调用」）──
        // 工具以 RunsOffSta 在 worker 线程执行；建/关/存页签是 UI 亲缘操作，一律经 Dispatcher
        // 同步回 UI 线程（8s 超时给可行动文案，不把 agent 永久卡在忙 UI 上）。目标页签由工具层
        // 解析成会话对象传入——按对象反查，不按标题/序号猜。

        private const string TabToolClosedText =
            "ERROR: SQL 面板已关闭（右侧栏 SQL 页签已关）。请用户重新打开右栏 SQL 页签后再试。";

        private string RunTabUi(Func<string> fn)
        {
            if (!_alive) return TabToolClosedText;
            var d = Dispatcher;
            if (d == null || d.HasShutdownStarted || d.HasShutdownFinished) return TabToolClosedText;
            if (d.CheckAccess())
            {
                try { return fn(); }
                catch (Exception ex) { return "ERROR: SQL 面板操作失败：" + SqlBatchResult.FirstLine(ex.Message ?? "", 200); }
            }
            try
            {
                return d.Invoke(fn, DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(8));
            }
            catch (TimeoutException)
            {
                return "ERROR: SQL 面板 UI 忙（8 秒未响应）——请稍后重试。";
            }
            catch (Exception ex)
            {
                return "ERROR: SQL 面板操作失败：" + SqlBatchResult.FirstLine(ex.Message ?? "", 200);
            }
        }

        string ISqlTabHost.ToolNewTab(SqlPaneState inheritFrom, string title, string text, bool activate)
        {
            return RunTabUi(() => NewTabForTool(inheritFrom, title, text, activate));
        }

        string ISqlTabHost.ToolCloseTab(SqlPaneState session, bool force)
        {
            return RunTabUi(() => CloseTabForTool(session, force));
        }

        string ISqlTabHost.ToolSaveTab(SqlPaneState session, string path, bool overwrite)
        {
            return RunTabUi(() => SaveTabForTool(session, path, overwrite));
        }

        string ISqlTabHost.ToolDescribeTab(SqlPaneState session)
        {
            return RunTabUi(() => DescribeTabForTool(session));
        }

        private EditorTab FindTabBySession(SqlPaneState session)
        {
            if (session == null) return null;
            foreach (var t in _tabs)
                if (ReferenceEquals(t.Session, session)) return t;
            return null;
        }

        private string NewTabForTool(SqlPaneState inheritFrom, string title, string text, bool activate)
        {
            bool first = _tabs.Count == 0;
            if (first) activate = true;   // 首张页签必须激活（空态占位没有编辑器可留）
            int prev = _activeTab;
            SqlTabRestore target;
            if (inheritFrom != null)
            {
                var source = FindTabBySession(inheritFrom);
                if (source == null)
                    return "ERROR: 目标页签已不存在（可能刚被用户关闭）。" + SqlTabRegistry.Describe();
                target = InheritTargetOf(source);
            }
            else target = InheritActiveTarget();
            var tab = AddTab(string.IsNullOrEmpty(text) ? null : text,
                string.IsNullOrWhiteSpace(title) ? null : title.Trim(), target);
            if (tab == null) return "ERROR: 新建页签失败（面板未就绪）。";
            if (!activate && prev >= 0 && prev < _tabs.Count)
            {
                ActivateTab(prev);   // 不抢焦点：切回用户原来看的页签
                FlashStatus("AI 已新建后台页签「" + TabTitle(tab) + "」");
            }
            else
            {
                FlashStatus("AI 已新建页签「" + TabTitle(tab) + "」");
            }
            int idx = _tabs.IndexOf(tab) + 1;
            var sb = new StringBuilder();
            sb.Append("OK: 已新建页签 ").Append(idx).Append("「").Append(TabTitle(tab)).Append("」");
            sb.Append(activate ? "（已激活）" : "（后台创建，未抢焦点）");
            sb.Append(" · ").Append(tab.Editor.Text.Length).Append(" 字符");
            if (target != null && !string.IsNullOrEmpty(target.Server))
                sb.Append(" · 继承连接目标 ").Append(target.Server)
                  .Append(string.IsNullOrEmpty(target.Database) ? "" : "/" + target.Database);
            sb.AppendLine();
            sb.Append("// 后续调用用 tab=\"").Append(idx).Append("\" 或 tab=\"").Append(TabTitle(tab)).Append("\" 定位该页签。");
            return sb.ToString();
        }

        private string CloseTabForTool(SqlPaneState session, bool force)
        {
            var tab = FindTabBySession(session);
            if (tab == null)
                return "ERROR: 目标页签已不存在（可能刚被用户关闭）。" + SqlTabRegistry.Describe();
            int idx = _tabs.IndexOf(tab) + 1;
            string title = TabTitle(tab);
            string text = tab.Editor != null ? tab.Editor.Text ?? "" : "";
            bool saved = string.IsNullOrEmpty(text) || IsTextSavedToSource(tab, text);
            if (!saved && !force)
            {
                return "ERROR: 页签 " + idx + "「" + title + "」含 " + text.Length
                    + " 字符未保存内容（无源文件，或源文件内容已不一致），关闭会丢弃。"
                    + "如确认丢弃请传 force=true；或先用 sql_tab_save 保存。";
            }
            CloseTab(tab);
            FlashStatus("AI 已关闭页签「" + title + "」");
            var sb = new StringBuilder();
            sb.Append("OK: 已关闭页签 ").Append(idx).Append("「").Append(title).Append("」");
            if (!string.IsNullOrEmpty(text) && saved) sb.Append("（内容已保存于 ").Append(tab.SourcePath).Append("）");
            else if (!string.IsNullOrEmpty(text)) sb.Append("（未保存内容已丢弃，force=true）");
            if (_tabs.Count == 0)
            {
                sb.Append(" · 面板已无页签（空编辑器占位，可随时 sql_tab_new）");
            }
            else
            {
                var act = ActiveTabOrNull();
                sb.Append(" · 剩余 ").Append(_tabs.Count).Append(" 个页签，活动页签「").Append(TabTitle(act)).Append("」");
            }
            return sb.ToString();
        }

        private string SaveTabForTool(SqlPaneState session, string path, bool overwrite)
        {
            var tab = FindTabBySession(session);
            if (tab == null)
                return "ERROR: 目标页签已不存在（可能刚被用户关闭）。" + SqlTabRegistry.Describe();
            int idx = _tabs.IndexOf(tab) + 1;
            string title = TabTitle(tab);
            string text = tab.Editor != null ? tab.Editor.Text ?? "" : "";
            string full;
            if (string.IsNullOrWhiteSpace(path))
            {
                if (string.IsNullOrWhiteSpace(tab.SourcePath))
                    return "ERROR: 页签 " + idx + "「" + title + "」没有源文件路径（未从文件打开、也未另存过）。"
                        + "请传 path（绝对路径）指定保存位置。";
                full = tab.SourcePath;
            }
            else
            {
                var requested = path.Trim();
                if (!Path.IsPathRooted(requested))
                    return "ERROR: path 必须是绝对路径（收到 \"" + requested + "\"）。";
                try { full = Path.GetFullPath(requested); }
                catch (Exception ex) { return "ERROR: 路径无效：" + SqlBatchResult.FirstLine(ex.Message ?? "", 200); }
            }
            if (Directory.Exists(full)) return "ERROR: path 指向一个目录：" + full;
            var dir = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return "ERROR: 目标目录不存在：" + (dir ?? full) + "。请让用户先创建目录或换一个已存在的路径。";
            bool sameAsSource = !string.IsNullOrEmpty(tab.SourcePath) && PathsEqual(full, tab.SourcePath);
            if (File.Exists(full) && !sameAsSource && !overwrite)
                return "ERROR: 文件已存在：" + full + "（不是本页签的源文件）。如确认覆盖请传 overwrite=true。";
            try
            {
                File.WriteAllText(full, text, new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                return "ERROR: 保存失败：" + SqlBatchResult.FirstLine(ex.Message ?? "", 200);
            }
            tab.SourcePath = full;
            FlashStatus("已保存：" + full);
            int lines = string.IsNullOrEmpty(text) ? 0 : text.Replace("\r\n", "\n").Split('\n').Length;
            return "OK: 已保存页签 " + idx + "「" + title + "」 → " + full
                + "（" + text.Length + " 字符, " + lines + " 行, UTF-8 BOM）"
                + (sameAsSource ? "（写回源文件）" : "（新源文件，后续不带 path 的保存默认写回这里）");
        }

        private string DescribeTabForTool(SqlPaneState session)
        {
            var tab = FindTabBySession(session);
            if (tab == null) return null;
            string text = tab.Editor != null ? tab.Editor.Text ?? "" : "";
            var sb = new StringBuilder();
            sb.Append("页签 ").Append(_tabs.IndexOf(tab) + 1).Append("「").Append(TabTitle(tab)).Append("」");
            sb.Append(" · ").Append(text.Length).Append(" 字符");
            if (text.Length == 0) sb.Append("（空）");
            else if (string.IsNullOrWhiteSpace(tab.SourcePath)) sb.Append(" · 未保存（无源文件）");
            else if (IsTextSavedToSource(tab, text)) sb.Append(" · 已保存于 ").Append(tab.SourcePath);
            else sb.Append(" · 有未保存修改（源文件 ").Append(tab.SourcePath).Append(" 内容不一致）");
            return sb.ToString();
        }

        /// <summary>页签内容是否已安全落盘（源文件存在且逐字一致）——关闭前防丢唯一凭据。</summary>
        private static bool IsTextSavedToSource(EditorTab tab, string text)
        {
            var path = tab != null ? tab.SourcePath : null;
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                if (!File.Exists(path)) return false;
                return string.Equals(ReadScriptText(path), text ?? "", StringComparison.Ordinal);
            }
            catch { return false; }
        }

        private static bool PathsEqual(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        private EditorTab MakeEditorTab(SqlTabRestore target)
        {
            // 第一张页签用本工作台的根会话（未开页签时工具读 Default 的三态文案照常）；
            // 其余页签各自 new 一个会话（每页签独立连接——用户裁定）
            var tab = new EditorTab();
            if (_tabs.Count == 0) tab.Session = _state;
            else { tab.Session = new SqlPaneState(); tab.Session.SetPanelOpen(true); }
            tab.Target = target != null ? CloneTarget(target) : InheritActiveTarget();
            var ed = new TextBox
            {
                AcceptsTab = true,
                AcceptsReturn = true,
                FontFamily = new FontFamily(_editorFontFamily),
                FontSize = _editorFontSize,
                UndoLimit = 200,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 6, 8, 6),
                TextWrapping = TextWrapping.NoWrap,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                // C2 覆层藏原生字形的第三处入口（2026-10-29 用户实录"右键打开定义，编辑器文字
                // 像加粗"根因）：带初始文本的页签（定义 DDL）从创建起就该透明——此前只有主题
                // 切换（ApplyTheme 循环）和 IME 组合收尾（SetComposition）两个入口会设透明，
                // 没走过这两个入口的页签=原生黑字+覆层彩字双层叠画，观感加粗/字体发糊
                Foreground = Brushes.Transparent,
                // 底/选中色在创建时即按当前主题定（旧版新开页签要等下一次 ApplyTheme 才上色，
                // 暗主题下中途新开的页签会闪白底）；透明底让当前行高亮带（下层）可见
                Background = Brushes.Transparent,
                // 2026-11-08 自绘制表位：原生光标/选区也藏掉（覆盖层按视觉列位自绘；
                // 原生制表位 4em 会让光标/选区在 \t 后整体右偏）
                CaretBrush = Brushes.Transparent,
                SelectionBrush = Brushes.Transparent,
                SelectionOpacity = 1.0,
            };
            tab.Editor = ed;
            SqlSubtleScrollBar.InstallEditor(ed);   // ChatPanel 同款覆层细滚动条（横竖双条，2026-10-28 用户裁定）
            tab.Overlay = new SqlEditorOverlay(ed);   // 着色+幽灵覆盖层（C2；布局问 TextBox API）
            tab.Gutter = new SqlEditorGutter(ed);     // 行号槽（mssql 式）
            tab.Host = new Grid();
            tab.Host.Children.Add(new SqlEditorLineBand(ed));   // 当前行高亮带（文字下层；编辑器底透明才可见）
            tab.Host.Children.Add(ed);
            tab.Host.Children.Add(tab.Overlay);
            tab.Wrap = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(tab.Gutter, Dock.Left);
            tab.Wrap.Children.Add(tab.Gutter);
            tab.Wrap.Children.Add(tab.Host);

            // 页签头：标题 + ×。布局（2026-10-28 用户需求"标题与 × 要隔开足够位置"）：× 先入
            // Dock 右（固定宽度，永不被挤没——旧版标题先测量，长标题把剩余宽吃光 → × 被 Arrange
            // 到 0 宽）；标题 LastChildFill 填满余宽，超长走省略号；× 左缘 8px 呼吸 + 自带
            // 2px 内衬（命中区 ~16px）。（×的 MouseLeftButtonUp 置 Handled 防冒泡到头=误激活）
            int mySeq = ++_tabSeq;
            var title = new TextBlock { Text = "查询 " + mySeq, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            tab.TitleText = title;
            var close = new TextBlock
            {
                Text = "×",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WpfSettings.TextTertiary,
                Margin = new Thickness(8, 0, 2, 0),
                Padding = new Thickness(2, 1, 2, 1),
                Cursor = Cursors.Hand,
                Visibility = Visibility.Hidden,   // 隐藏但**占位**（2026-10-28 二轮：Collapsed 不占位——悬停/激活 × 现身会把页签撑宽 ~16px，整个页签条跳动，悬停高亮区与页签区错位）
            };
            close.MouseEnter += (s, e) => close.Foreground = WpfSettings.TextPrimary;
            close.MouseLeave += (s, e) => close.Foreground = WpfSettings.TextTertiary;
            // 未读点（2026-10-29 用户裁定「AI 不抢焦点」）：AI 在后台页签执行完成/改写编辑器时
            // 页签头亮小圆点，切过去即消——不弹窗不抢焦点也知道哪页有新结果
            var unread = new TextBlock
            {
                Text = "●",
                FontSize = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WpfSettings.AccentBrush,
                Margin = new Thickness(0, 0, 4, 0),
                Visibility = Visibility.Collapsed,
            };
            tab.UnreadText = unread;
            var headContent = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(close, Dock.Right);
            DockPanel.SetDock(unread, Dock.Left);
            headContent.Children.Add(close);
            headContent.Children.Add(unread);
            headContent.Children.Add(title);
            // 页签形（2026-10-28 六轮）：形状=顶部圆角矩形、侧边落元素边缘（TabHeaderBorder
            // 自绘）——旧形身体内缩 Flare 致相邻页签隔条带色成"孤岛"，现身体贴合相连；无边框
            // 无原生圆角（激活态的 CardBg 连体感全靠形状+深条带衬托）。
            var head = new TabHeaderBorder
            {
                Padding = new Thickness(9, 3, 7, 3),
                Margin = new Thickness(0, 0, TabHeaderBorder.TabGap, 0),   // 彼此相连:零间距,元素边贴边
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Child = headContent,
                MaxWidth = 150,
            };
            tab.CloseText = close;
            close.MouseLeftButtonUp += (s, e) => { e.Handled = true; CloseTab(tab); };
            head.MouseLeftButtonUp += (s, e) =>
            {
                int idx = _tabs.IndexOf(tab);
                if (idx >= 0) ActivateTab(idx);
            };
            // 悬停（2026-10-28 三轮裁定）：非激活页签平时零绘制融入条带，悬停显**与激活同形**
            // 的浅底（HoverShape=BuildShape 满形含外扩脚——悬停区=激活区）+×现身（Hidden 占位，
            // 现身零位移）；激活页签悬停无变化。点击激活/移出的中间态由 OnRender 优先级兜底
            // （IsActive 先于 Hovered）。分隔线任何情况常驻，不随悬停刷新。
            head.MouseEnter += (s, e) =>
            {
                if (head.IsActive) return;
                head.Hovered = true;
                close.Visibility = Visibility.Visible;
                head.InvalidateVisual();
            };
            head.MouseLeave += (s, e) =>
            {
                if (!head.Hovered) return;
                head.Hovered = false;
                if (!head.IsActive) close.Visibility = Visibility.Hidden;
                head.InvalidateVisual();
            };
            tab.Header = head;
            WireEditor(ed);
            return tab;
        }

        /// <summary>激活页签：换编辑区 Child（非活动的移出视觉树）、_editor/_overlay/_gutter
        /// 三字段重指、**切到本页签自己的连接**（全局 Default 跟随活动页签=AI 默认共享该连接；
        /// 编辑器文本属页签不动）、结果区跟随本页签（2026-11-05 起含显示状态：显隐/占比/
        /// 最大化/激活页签各页签独立，切走先写回旧页签、切回全量恢复）、AI 蓝条随迁、状态与建议引擎跟随。</summary>
        internal void ActivateTab(int idx)
        {
            if (idx < 0 || idx >= _tabs.Count) return;
            CloseCompletion();
            CloseHover("tab-switch");
            EndSnippetSession("tab-switch");
            ClearGhost();
            // 结果区显示状态各页签独立（2026-11-05）：先写回旧活动页签（此刻 _activeTab 仍指旧值、
            // 行高仍是旧页签布局，占比抓取才准），再激活新页签
            var prevTab = (_activeTab >= 0 && _activeTab < _tabs.Count) ? _tabs[_activeTab] : null;
            if (prevTab != null && !ReferenceEquals(prevTab, _tabs[idx])) PersistResultState(prevTab);
            _activeTab = idx;
            var tab = _tabs[idx];
            _editorBorder.Child = tab.Wrap;
            _editor = tab.Editor;
            _overlay = tab.Overlay;
            _gutter = tab.Gutter;
            _planEstBtn.Opacity = 1.0;   // 从空编辑器态回来：计划钮恢复常色
            _planExecBtn.Opacity = 1.0;
            if (!ReferenceEquals(tab.Session, _state)) SwitchActiveState(tab.Session);
            // AI 蓝条随活动页签迁移：先从旧 Host 断开再挂新 Host（不断开直接 Add=
            // "已经是另一个元素的逻辑子元素"InvalidOperationException）
            var oldHost = _aiFlash.Parent as Panel;
            if (oldHost != null && !ReferenceEquals(oldHost, tab.Host)) oldHost.Children.Remove(_aiFlash);
            if (!ReferenceEquals(_aiFlash.Parent, tab.Host)) tab.Host.Children.Add(_aiFlash);
            tab.Unread = false;
            RefreshTabHeaders();
            RefreshUndoRedo();   // 撤销/重做钮跟随活动页签自己的 undo 栈
            // 静态检查随页签（F6）：先铺该页签已有结果，文本对不上再排一次分析；
            // 关闸时清掉残留标记（隐藏页签存着停用前的旧结果）
            if (_lintEnabled)
            {
                ApplyLintVisuals(tab);
                if (!string.IsNullOrEmpty(tab.Editor.Text)
                    && !string.Equals(tab.LintText, tab.Editor.Text, StringComparison.Ordinal))
                    ScheduleLint();
            }
            else if (tab.LintFindings != null && tab.LintFindings.Count > 0)
                ClearLint(tab);
            // 记忆的激活页签先取走：RenderTabResults 的 Show 默认激活会经 ActiveTabChanged
            // 记账把 tab.ResultActiveTab 覆盖成默认值——之后 Apply 就读不到离开时的记忆了
            int? rememberedActive = tab.ResultActiveTab;
            RenderTabResults(tab);   // 结果区跟随页签（无结果=清空，不留别页签旧结果）
            ApplyTabResultLayout(tab, rememberedActive);   // 显示状态跟随页签：显隐/占比/最大化/激活页签各自恢复
            PushEditorState();
            NotifyAdvisor();
            FocusEditor();
            PublishTabs();
        }

        /// <summary>切换活动会话（页签激活）：只换引用/缓存/全局 Default，不重建树、不动连接
        /// （2026-10-29 每页签独立连接：树是独立浏览连接，页签切换与它无关）。</summary>
        private void SwitchActiveState(SqlPaneState st)
        {
            _state = st;
            _catalog = st.Catalog;
            SqlPaneState.SwapDefault(st);
            RenderStatus(st.Snapshot());
            RefreshExecButton();
        }

        /// <summary>结果区跟随页签（激活时整面重挂）：该页签有最近批次/计划就渲染，没有则清空——
        /// 各页签结果互相隔离，切回来看到的是自己的。显隐等显示状态由随后的 ApplyTabResultLayout
        /// 按本页签记录恢复（ShowResult forceVisible:false=不抢显隐）。</summary>
        private void RenderTabResults(EditorTab tab)
        {
            if (tab == null || tab.Session == null) return;
            var snap = tab.Session.Snapshot();
            tab.RenderedVersion = snap.ResultVersion;
            tab.RenderedPlanVersion = snap.PlanVersion;
            tab.SeenVersion = snap.ResultVersion;
            tab.SeenPlanVersion = snap.PlanVersion;
            var batch = tab.Session.LastBatch;
            var plan = tab.Session.LastPlan;
            bool any = false;
            if (batch != null && batch.Echo) { ShowResult(batch, snap.LastSql, forceVisible: false); any = true; }
            if (plan != null) { _resultView.ShowPlan(plan); any = true; }
            if (!any) _resultView.Clear();
        }

        /// <summary>活动页签版本键控增量渲染（AI 工具执行/计划回显）：只渲染新版本，不清旧内容。</summary>
        private void RenderTabVersions(EditorTab tab)
        {
            if (tab == null || tab.Session == null) return;
            var snap = tab.Session.Snapshot();
            if (snap.ResultVersion != tab.RenderedVersion)
            {
                tab.RenderedVersion = snap.ResultVersion;
                var batch = tab.Session.LastBatch;
                if (batch != null && batch.Echo) ShowResult(batch, snap.LastSql);
            }
            if (snap.PlanVersion != tab.RenderedPlanVersion)
            {
                tab.RenderedPlanVersion = snap.PlanVersion;
                var plan = tab.Session.LastPlan;
                if (plan != null) _resultView.ShowPlan(plan);
            }
            tab.SeenVersion = snap.ResultVersion;
            tab.SeenPlanVersion = snap.PlanVersion;
        }

        /// <summary>关闭页签；关的是当前→激活邻位；关到最后一张=空编辑器占位（2026-10-31
        /// 用户裁定：允许全部关掉，不再自动补一张空白）。
        /// 页签独占连接随页签关闭释放（取消在途+Reset 断连）。</summary>
        private void CloseTab(EditorTab tab)
        {
            int idx = _tabs.IndexOf(tab);
            if (idx < 0) return;
            bool wasActive = idx == _activeTab;
            // 关的是活动页签：显示状态随页签丢弃，但要先摘掉活动身份（_activeTab=-1）——
            // 否则 RemoveAt 后 _activeTab 指到邻位页签，后续 ActivateTab 的写回会污染它
            if (wasActive) { PersistResultState(tab); _activeTab = -1; }
            try { if (tab.ExecCts != null) tab.ExecCts.Cancel(); } catch { }
            DetachTabEvents(tab);
            try { tab.Session.Reset(); } catch { }   // 独占连接随页签释放
            _tabs.RemoveAt(idx);
            _tabsHost.Children.Remove(tab.Header);
            if (_tabs.Count == 0) { EnterEmptyEditorState(); return; }
            if (wasActive) ActivateTab(Math.Min(idx, _tabs.Count - 1));
            else if (idx < _activeTab) { _activeTab--; RefreshTabHeaders(); }
            SaveTabsNow();   // 结构变化即落盘（未启用恢复=空操作）
            PublishTabs();
        }

        /// <summary>全部页签关闭后的空编辑器态：占位提示接替编辑器卡，执行/计划钮置灰，
        /// 状态栏按已 Reset 的会话刷新（未连接）；+ / Ctrl+T / Ctrl+O 随时回来。
        /// 结果区随空态收起（2026-11-05 各页签独立：无页签=无显示状态可依，归隐藏）。</summary>
        private void EnterEmptyEditorState()
        {
            _activeTab = -1;
            CloseCompletion();
            ClearGhost();
            var oldHost = _aiFlash.Parent as Panel;
            if (oldHost != null) oldHost.Children.Remove(_aiFlash);
            _editor = null;
            _overlay = null;
            _gutter = null;
            _editorBorder.Child = BuildEmptyEditorHint();
            _resultView.Clear();
            SetResultVisible(false);   // 无活动页签：只动 UI（SyncResultStateToTab 空操作）
            _statusBar.SetStatusText("");   // 空态无页签=状态条清空（条本身常驻不消失）
            RenderStatus(_state.Snapshot());
            RefreshExecButton();
            RefreshUndoRedo();   // 无编辑器=撤销/重做灰显禁用
            _planEstBtn.Opacity = 0.45;
            _planExecBtn.Opacity = 0.45;
            RefreshTabHeaders();
            SaveTabsNow();   // 结构变化即落盘（未启用恢复=空操作）
            PublishTabs();
        }

        /// <summary>空编辑器占位（VS Code 无编辑器欢迎面的收束版）：居中图标 + 主提示 +
        /// 次提示；颜色走令牌，主题切换时由 ApplyTheme 重挂。</summary>
        private FrameworkElement BuildEmptyEditorHint()
        {
            var icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M9.33,1.33 H4 A1.33,1.33 0 0 0 2.67,2.67 V13.33 A1.33,1.33 0 0 0 4,14.67 H12 A1.33,1.33 0 0 0 13.33,13.33 V5.33 Z M9.33,1.33 V5.33 H13.33"),
                Stroke = WpfSettings.TextTertiary,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 18,
                Height = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                Stretch = Stretch.Uniform,
            };
            var title = new TextBlock
            {
                Text = "没有打开的查询页签",
                FontSize = 13,
                Foreground = WpfSettings.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0),
            };
            var hint = new TextBlock
            {
                Text = "点击 + 新建查询，或 Ctrl+O 打开脚本",
                FontSize = 11.5,
                Foreground = WpfSettings.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            };
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(icon);
            stack.Children.Add(title);
            stack.Children.Add(hint);
            return stack;
        }

        /// <summary>页签头视觉态（2026-10-28 Edge 化）：活动=CardBg 浮起卡（TabHeaderBorder 自
        /// 绘顶部圆角+底部外扩脚，直连下方连接路径栏——同色即"编辑器延伸出来的一格"）+主文字
        /// +×恒显；非活动=零底融入条带+弱文字+×藏起但占位（悬停现身零位移）。tooltip=页签绑
        /// 定的连接（服务器/库/用户——多页签各自连接一眼可辨）。</summary>
        private void RefreshTabHeaders()
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                bool act = i == _activeTab;
                var h = _tabs[i].Header;
                h.IsActive = act;
                h.Background = act ? WpfSettings.CardBg : Brushes.Transparent;   // 自绘填充取此刷；透明也保命中
                // 激活页签置顶（八轮：连接翼伸进邻签区域 f px——右邻若悬停会在其之上重绘，
                // 翼被盖掉一截；ZIndex 让激活卡恒在最上，Edge 同款层级）
                Panel.SetZIndex(h, act ? 1 : 0);
                _tabs[i].TitleText.Foreground = act ? WpfSettings.TextPrimary : WpfSettings.TextTertiary;
                _tabs[i].CloseText.Visibility = act ? Visibility.Visible : Visibility.Hidden;
                if (_tabs[i].UnreadText != null)
                    _tabs[i].UnreadText.Visibility = _tabs[i].Unread && !act ? Visibility.Visible : Visibility.Collapsed;
                h.InvalidateVisual();   // Background 同引用换刷（透明→透明）不触属性变更，悬停浅底/换主题手动催一帧
                var s = _tabs[i].Session != null ? _tabs[i].Session.Snapshot() : null;
                if (s != null && s.Connected && !s.ConnectionBroken)
                    h.ToolTip = "连接: " + s.Server + " / " + s.Database + (string.IsNullOrEmpty(s.User) ? "" : " (" + s.User + ")");
                else if (!string.IsNullOrEmpty(_tabs[i].Target != null ? _tabs[i].Target.Server : null))
                    h.ToolTip = "上次连接: " + _tabs[i].Target.Server + " / " + _tabs[i].Target.Database
                        + "——连接该档案后本页签自动重连（缺密码则首次执行时提示）";
                else h.ToolTip = null;
            }
            RefreshTabSeparators();
        }

        /// <summary>页签交汇分隔线编排（2026-10-28 四轮裁定）：第 i 张页签头画右分隔线，当且仅当
        /// ①右边还有页签（末张无尾线）②**自身与右邻都非激活**——"两个非激活的 tab 页头之间才
        /// 显示"（激活页签邻侧的白色填充形自身即边界）；悬停不掺和（悬停页签仍是非激活）。
        /// 三轮的"任何情况常驻"被四轮收敛：激活邻侧不出线。</summary>
        private void RefreshTabSeparators()
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                bool show = i + 1 < _tabs.Count && !_tabs[i].Header.IsActive && !_tabs[i + 1].Header.IsActive;
                var h = _tabs[i].Header;
                if (h.ShowSeparator != show)
                {
                    h.ShowSeparator = show;
                    h.InvalidateVisual();
                }
            }
        }

        // ── 每页签事件接线（2026-10-29 用户裁定「AI 与页签共享连接、AI 可任一页签」）──
        // 判源=页签对象（不是"当前会话"）：后台页签也会收到 AI 执行/改写事件——页签头亮未读点
        // 不抢焦点；活动页签照旧驱动状态栏/结果区。

        private void AttachTabEvents(EditorTab tab)
        {
            var st = tab != null ? tab.Session : null;
            if (st == null) return;
            tab.ChangedHandler = snap => OnTabChanged(tab, snap);
            tab.EditorHandler = text => OnTabEditorChanged(tab, text);
            st.Changed += tab.ChangedHandler;
            st.EditorChanged += tab.EditorHandler;
        }

        private void DetachTabEvents(EditorTab tab)
        {
            var st = tab != null ? tab.Session : null;
            if (st == null) return;
            if (tab.ChangedHandler != null) st.Changed -= tab.ChangedHandler;
            if (tab.EditorHandler != null) st.EditorChanged -= tab.EditorHandler;
            tab.ChangedHandler = null;
            tab.EditorHandler = null;
        }

        /// <summary>换页签会话（会话重建/测试注入）：旧会话事件摘除、新会话接线、活动页签即切 Default。
        /// 版本基线按新会话快照对齐（换会话不算新结果，不误亮未读点）。</summary>
        private void SetTabSession(EditorTab tab, SqlPaneState st)
        {
            if (tab == null || st == null || ReferenceEquals(tab.Session, st)) return;
            DetachTabEvents(tab);
            tab.Session = st;
            AttachTabEvents(tab);
            var snap = st.Snapshot();
            tab.SeenVersion = tab.RenderedVersion = snap.ResultVersion;
            tab.SeenPlanVersion = tab.RenderedPlanVersion = snap.PlanVersion;
            if (ReferenceEquals(tab, ActiveTabOrNull())) SwitchActiveState(st);
        }

        /// <summary>活动页签执行态（执行钮双态/F5 门/进度条口径——每页签可并发，读的是活动页签）。</summary>
        private bool IsExecuting { get { var t = ActiveTabOrNull(); return t != null && t.Executing; } }

        private EditorTab ActiveTabOrNull()
        {
            return _activeTab >= 0 && _activeTab < _tabs.Count ? _tabs[_activeTab] : null;
        }

        /// <summary>未读点（后台页签有新成果——不弹窗不抢焦点，切过去即消）。</summary>
        private void MarkTabUnread(EditorTab tab)
        {
            if (tab == null) return;
            tab.Unread = true;
            RefreshTabHeaders();
        }

        /// <summary>页签状态变化（任意线程 marshal）：活动页签=状态栏+结果区（AI 路径受回显闸）；
        /// 后台页签（AI 指定 tab）=只在执行完成时亮未读点+状态提示，结果留在该页签里。</summary>
        private void OnTabChanged(EditorTab tab, SqlPaneSnapshot s)
        {
            // 调度器取元素自身的（Application 可能不存在——离屏测试/探针宿主），同线程 BeginInvoke
            var d = Application.Current != null ? Application.Current.Dispatcher : Dispatcher;
            if (d == null) return;
            d.BeginInvoke(new Action(() =>
            {
                if (!_alive) return;
                bool active = ReferenceEquals(tab, ActiveTabOrNull());
                if (active && _echoToolResults && !s.Busy) RenderTabVersions(tab);
                if (!active)
                {
                    bool newResult = s.ResultVersion != tab.SeenVersion || s.PlanVersion != tab.SeenPlanVersion;
                    if (s.Busy) tab.BusySeen = true;
                    if (newResult && !s.Busy)
                    {
                        tab.SeenVersion = s.ResultVersion;
                        tab.SeenPlanVersion = s.PlanVersion;
                        if (tab.BusySeen)
                        {
                            tab.BusySeen = false;
                            MarkTabUnread(tab);
                            FlashStatus("页签「" + TabTitle(tab) + "」执行完成——结果在该页签");
                        }
                    }
                    else if (!s.Busy) tab.BusySeen = false;
                }
                if (active) RenderStatus(s);
                RefreshTabHeaders();
                PublishTabs();
            }));
        }

        /// <summary>AI 改写编辑器（sql_set_editor/sql_edit_editor → 页签会话）：活动页签=原行为
        /// （写回+蓝条）；后台页签=写文本+亮未读点，不切页签不抢焦点。</summary>
        private void OnTabEditorChanged(EditorTab tab, string text)
        {
            if (ReferenceEquals(tab, ActiveTabOrNull())) { OnEditorChangedFromTool(text); return; }
            var d = Application.Current != null ? Application.Current.Dispatcher : Dispatcher;
            if (d == null) return;
            d.BeginInvoke(new Action(() =>
            {
                if (!_alive) return;
                ApplyToolText(tab.Editor, text);
                MarkTabUnread(tab);
                FlashStatus("AI 已改写页签「" + TabTitle(tab) + "」的编辑区");
            }));
        }

        private static string TabTitle(EditorTab tab)
        {
            return tab != null && tab.TitleText != null ? tab.TitleText.Text : "?";
        }

        /// <summary>程序性整文本替换（唯一正确姿势：SelectAll+SelectedText——Text= 会清 undo 栈；
        /// 审核 R1#15：关补全触发防再入）。仅用于「换掉整篇」（打开脚本/AI 改写）；局部编辑
        /// （如 Ctrl+/ 注释）走原位逐条应用，别拿它整篇重写。</summary>
        private void ApplyToolText(TextBox ed, string text)
        {
            if (ed == null || ed.Text == text) return;
            CloseCompletion();
            _suppressCompletion = true;
            try
            {
                ed.SelectAll();
                ed.BeginChange();
                ed.SelectedText = text;
                ed.EndChange();
            }
            finally { _suppressCompletion = false; }
        }

        private static ScrollViewer FindEditorScrollViewer(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is ScrollViewer sv) return sv;
                var r = FindEditorScrollViewer(c);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>Ctrl+/ 行注释切换（SSMS / VS Code 同款）：纯变换在 SqlLineComments，
        /// 这里只做原位逐条编辑（不整篇重写——长脚本注释一行不会把视图/undo 栈拽走），
        /// 再还原光标/选区。</summary>
        private void ToggleLineComment()
        {
            if (_editor == null) return;
            CloseCompletion();
            CloseParamHint("toggle-comment");
            ClearGhost();
            var r = SqlLineComments.Toggle(_editor.Text, _editor.SelectionStart, _editor.SelectionLength);
            if (r == null) return;
            ApplyCommentEdits(_editor, r);
            try { _editor.Select(r.SelStart, r.SelLength); } catch { }
        }

        /// <summary>逐行原位插入/删除：从后往前应用（前面行的偏移不失效），BeginChange 包成
        /// 单个 undo 单元；写完把滚动偏移放回原处（跨视口大选区也保持视图不跳）。</summary>
        private void ApplyCommentEdits(TextBox ed, SqlLineComments.Result r)
        {
            _suppressCompletion = true;
            try
            {
                var sv = FindEditorScrollViewer(ed);
                double vOffset = sv != null ? sv.VerticalOffset : 0;
                double hOffset = sv != null ? sv.HorizontalOffset : 0;
                ed.BeginChange();
                for (int i = r.Edits.Count - 1; i >= 0; i--)
                {
                    var e = r.Edits[i];
                    ed.Select(e.Pos, e.Removed);
                    ed.SelectedText = e.InsertedText ?? "";
                }
                ed.EndChange();
                if (sv != null)
                {
                    sv.ScrollToVerticalOffset(vOffset);
                    sv.ScrollToHorizontalOffset(hOffset);
                }
            }
            finally { _suppressCompletion = false; }
        }

        /// <summary>Tab/Shift+Tab（2026-11-08 用户裁定「要把 \t 的距离长度在编辑器中变成 4 个
        /// 空格那么长，而不是替换」）：单行=插入/删除 1 个 \t（文档保留制表符，覆盖层按 4 空格
        /// 宽自绘）；多行选区=整块缩进/反缩进，选区随编辑伸缩。无可缩进行也吃掉按键——
        /// 绝不落字面空格。</summary>
        internal bool ApplyTabIndent(bool indent)
        {
            if (_editor == null) return false;
            CloseCompletion();
            CloseParamHint("tab-indent");
            ClearGhost();
            var r = indent
                ? SqlTabIndent.Indent(_editor.Text, _editor.SelectionStart, _editor.SelectionLength)
                : SqlTabIndent.Outdent(_editor.Text, _editor.SelectionStart, _editor.SelectionLength);
            if (r == null) return true;
            _suppressCompletion = true;
            try
            {
                var sv = FindEditorScrollViewer(_editor);
                double vOffset = sv != null ? sv.VerticalOffset : 0;
                double hOffset = sv != null ? sv.HorizontalOffset : 0;
                _editor.BeginChange();
                for (int i = r.Edits.Count - 1; i >= 0; i--)
                {
                    var e = r.Edits[i];
                    _editor.Select(e.Start, e.Length);
                    _editor.SelectedText = e.Text ?? "";
                }
                _editor.EndChange();
                _editor.Select(r.SelStart, r.SelLength);
                if (sv != null)
                {
                    sv.ScrollToVerticalOffset(vOffset);
                    sv.ScrollToHorizontalOffset(hOffset);
                }
            }
            finally { _suppressCompletion = false; }
            return true;
        }

        /// <summary>格式化 SQL（2026-11-08 用户需求）：有非空选区只格式化选区，否则整篇。
        /// 纯排版在 SqlFormatService（ScriptDom 词法流；字符串/注释/标识符原样保留，语法错也
        /// 照排）；这里整块替换成单 undo、滚动不跳，结果落常驻状态条瞬态文案。</summary>
        internal bool FormatSqlDocument()
        {
            if (_editor == null) return false;
            string text = _editor.Text;
            if (text.Trim().Length == 0)
            {
                FlashTransientStatus("没有可格式化的 SQL");
                return false;
            }
            CloseCompletion();
            CloseParamHint("format-sql");
            ClearGhost();
            int selStart = _editor.SelectionStart;
            int selLength = _editor.SelectionLength;
            bool scoped = selLength > 0 && text.Substring(selStart, selLength).Trim().Length > 0;
            string target = scoped ? text.Substring(selStart, selLength) : text;
            // 文档换行风格：有换行按原样；单行新脚本按 Windows 编辑器惯例 CRLF（不一键混进裸 LF）
            string nl = text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n"
                : text.IndexOf('\n') >= 0 ? "\n" : "\r\n";
            var fmt = SqlFormatService.Format(target, nl);
            string formatted = fmt.Text ?? target;
            // 整篇格式化保留原文件末尾换行（词法流输出不带行尾）
            if (!scoped && text.EndsWith("\n", StringComparison.Ordinal) && !formatted.EndsWith("\n", StringComparison.Ordinal))
                formatted += text.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            bool changed = !string.Equals(formatted, target, StringComparison.Ordinal);
            if (changed)
            {
                var sv = FindEditorScrollViewer(_editor);
                double vOffset = sv != null ? sv.VerticalOffset : 0;
                double hOffset = sv != null ? sv.HorizontalOffset : 0;
                _suppressCompletion = true;
                try
                {
                    _editor.BeginChange();
                    _editor.Select(scoped ? selStart : 0, scoped ? selLength : text.Length);
                    _editor.SelectedText = formatted;
                    _editor.EndChange();
                    if (scoped) _editor.Select(selStart, formatted.Length);
                    else _editor.CaretIndex = Math.Min(selStart, _editor.Text.Length);
                    if (sv != null)
                    {
                        sv.ScrollToVerticalOffset(vOffset);
                        sv.ScrollToHorizontalOffset(hOffset);
                    }
                }
                finally { _suppressCompletion = false; }
            }
            string note = fmt.ParseErrors > 0 ? "（" + fmt.ParseErrors + " 处语法错误保持原样）" : "";
            FlashTransientStatus(changed ? "已格式化" + note + "——Ctrl+Z 可撤销" : "SQL 已是格式化状态" + note);
            return changed;
        }

        /// <summary>批量局部编辑（补全增强公共管道：展开/INSERT 列清单/快速修复共用）：
        /// 倒序应用防偏移失效、BeginChange/EndChange 单 undo、恢复滚动与光标（按编辑点相对
        /// 光标的位置换算位移）。</summary>
        private bool ApplyEdits(IReadOnlyList<SqlTextEdit> edits)
        {
            if (edits == null || edits.Count == 0 || _editor == null) return false;
            CloseCompletion();
            CloseParamHint("apply-edits");
            ClearGhost();
            var list = new List<SqlTextEdit>(edits);
            list.Sort((a, b) => a.Start != b.Start ? b.Start.CompareTo(a.Start) : a.Length.CompareTo(b.Length));
            int caret = _editor.CaretIndex;
            int caretDelta = 0;
            foreach (var e in list)
                if (e.Start <= caret && e.Start + e.Length <= caret) caretDelta += (e.Text ?? "").Length - e.Length;
            _suppressCompletion = true;
            try
            {
                var sv = FindEditorScrollViewer(_editor);
                double vOffset = sv != null ? sv.VerticalOffset : 0;
                double hOffset = sv != null ? sv.HorizontalOffset : 0;
                _editor.BeginChange();
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var e = list[i];
                    _editor.Select(e.Start, e.Length);
                    _editor.SelectedText = e.Text ?? "";
                }
                _editor.EndChange();
                _editor.CaretIndex = Math.Max(0, Math.Min(_editor.Text.Length, caret + caretDelta));
                if (sv != null)
                {
                    sv.ScrollToVerticalOffset(vOffset);
                    sv.ScrollToHorizontalOffset(hOffset);
                }
                return true;
            }
            finally { _suppressCompletion = false; }
        }

        // ── 展开 SELECT * / INSERT 列清单（F4，2026-11-07）──

        /// <summary>F4 展开入口（Ctrl+Shift+E 与右键菜单共用）：ScriptDom 解析+作用域/列缓存
        /// →ApplyEdits 单 undo；失败不改文本，状态条瞬态文案给原因。返回 true=已改文本。</summary>
        internal bool ExpandSelectStarAtCaret()
        {
            return ExpandSelectStarAt(_editor != null ? _editor.CaretIndex : 0);
        }

        /// <summary>指定偏移处展开（快速修复 SP001 用问题区间起点——光标不在星号上也能修）。</summary>
        internal bool ExpandSelectStarAt(int caret)
        {
            if (_editor == null) return false;
            string db = CurrentCompletionDb(out bool catalogReady, out List<CatalogObject> objects);
            string reason;
            var text = _editor.Text;
            caret = Math.Max(0, Math.Min(caret, text.Length));
            var edits = SqlExpandService.ExpandSelectStar(text, caret, GetScopeCached(text, caret), db,
                db != null ? (Func<string, string, string, List<string>>)((d, sch, tbl) =>
                {
                    if (string.IsNullOrEmpty(sch)) sch = _catalog.ResolveSchema(d, tbl);
                    var cols = _catalog.TryGetColumns(d, sch, tbl);
                    if (cols == null) _catalog.PrefetchColumns(d, sch, tbl);
                    return cols;
                }) : null,
                db != null ? (Func<string, string, bool>)((sch, name) =>
                {
                    if (!catalogReady) return true;   // 目录在途=loading，不误报 unresolved
                    return objects != null && objects.Any(o =>
                        string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(sch) || string.Equals(o.Schema, sch, StringComparison.OrdinalIgnoreCase)));
                }) : null,
                out reason);
            if (edits == null || edits.Count == 0)
            {
                FlashTransientStatus(ExpandReasonText(reason));
                return false;
            }
            int n = edits.Count;
            if (!ApplyEdits(edits)) return false;
            FlashTransientStatus("已展开 " + n + " 处 SELECT *（Ctrl+Z 可撤销）");
            return true;
        }

        /// <summary>F4 INSERT 列清单入口（Ctrl+Shift+I 与右键菜单共用）：已有列清单/无目标表
        /// 一律不改文本，只报原因。</summary>
        internal bool BuildInsertColumnListAtCaret()
        {
            if (_editor == null) return false;
            string db = CurrentCompletionDb(out bool catalogReady, out List<CatalogObject> objects);
            string reason;
            var text = _editor.Text;
            int caret = _editor.CaretIndex;
            var edits = SqlExpandService.BuildInsertColumnList(text, caret, GetScopeCached(text, caret), db,
                db != null ? (Func<string, string, string, List<SqlColumnMeta>>)((d, sch, tbl) =>
                {
                    if (string.IsNullOrEmpty(sch)) sch = _catalog.ResolveSchema(d, tbl);
                    var metas = _catalog.TryGetColumnMetas(d, sch, tbl);
                    if (metas == null) _catalog.PrefetchColumns(d, sch, tbl);
                    return metas;
                }) : null,
                out reason,
                db != null ? (Func<string, string, bool>)((sch, name) =>
                {
                    if (!catalogReady) return true;
                    return objects != null && objects.Any(o =>
                        string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(sch) || string.Equals(o.Schema, sch, StringComparison.OrdinalIgnoreCase)));
                }) : null);
            if (edits == null || edits.Count == 0)
            {
                FlashTransientStatus(InsertColsReasonText(reason));
                return false;
            }
            if (!ApplyEdits(edits)) return false;
            FlashTransientStatus("已生成 INSERT 列清单（Ctrl+Z 可撤销）");
            return true;
        }

        /// <summary>当前连接库 + 目录快照（F4 共用；目录未就绪时 catalogHit 按 loading 处理）。</summary>
        private string CurrentCompletionDb(out bool catalogReady, out List<CatalogObject> objects)
        {
            var snap = _state.Snapshot();
            string db = snap.Connected && !snap.ConnectionBroken ? snap.Database : null;
            objects = null;
            catalogReady = false;
            if (db == null) return null;
            _catalog.EnsureObjectsAsync(db).ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted);
            objects = _catalog.GetObjects(db);
            bool truncated;
            catalogReady = _catalog.IsReady(db, out truncated);
            return db;
        }

        private static string ExpandReasonText(string reason)
        {
            switch (reason)
            {
                case "parse": return "无法解析 SQL——先修正语法再展开";
                case "loading": return "列元数据加载中，请稍后重试";
                case "unresolved": return "未能解析 SELECT * 对应的表/列（检查 FROM 与当前库）";
                case "none": return "光标所在语句没有可展开的 SELECT *";
                default: return "没有可展开的 SELECT *";
            }
        }

        private static string InsertColsReasonText(string reason)
        {
            switch (reason)
            {
                case "parse": return "无法解析 SQL——先修正语法";
                case "none": return "光标不在 INSERT 语句内";
                case "unresolved": return "未能解析 INSERT 目标表";
                case "loading": return "列元数据加载中，请稍后重试";
                case "has-columns": return "该 INSERT 已有列清单，无需生成";
                case "no-insertable": return "该表没有可插入列（全为标识/计算列）";
                default: return "没有可生成的列清单";
            }
        }

        // ── 代码片段 Tab 停靠位（F5，2026-11-07）──

        /// <summary>当前停靠位是否整段选中（会话期抑制自动补全；输入首字后恢复）。</summary>
        private bool SnippetStopFullySelected
        {
            get
            {
                if (_snippet == null || _snippet.Ended || _editor == null) return false;
                var cur = _snippet.Current;
                return cur != null && _editor.SelectionStart == cur.Start && _editor.SelectionLength == cur.Length;
            }
        }

        /// <summary>片段插入后启动会话：停靠位来自模板实例化结果，按实际编辑器文本（可能被 WPF
        /// 归一换行）重定位后选中第一个；无停靠位直接落最终光标。</summary>
        private void BeginSnippetSession(int insertStart, int insertedLen, SqlSnippetInstance inst)
        {
            try
            {
                if (_editor == null || inst == null) return;
                string actual = _editor.Text.Substring(insertStart, insertedLen);
                int finalCaret;
                if (!SqlSnippetEngine.TryRelocateStops(inst.Text, actual, inst.Stops, inst.FinalCaret, out finalCaret))
                {
                    _snippet = null;
                    _editor.CaretIndex = Math.Max(0, Math.Min(_editor.Text.Length, insertStart + insertedLen));
                    return;
                }
                foreach (var st in inst.Stops) st.Start += insertStart;
                var session = SqlSnippetSession.Start(_editor.Text, inst.Stops, insertStart + finalCaret);
                if (session.Ended || session.Current == null)
                {
                    _snippet = null;
                    _editor.CaretIndex = Math.Max(0, Math.Min(_editor.Text.Length, insertStart + finalCaret));
                    return;
                }
                _snippet = session;
                _editor.Select(session.Current.Start, session.Current.Length);
            }
            catch { _snippet = null; }
        }

        private void OnSnippetTextChanged()
        {
            if (_snippet == null) return;
            if (!_snippet.AcknowledgeEdit(_editor.Text)) EndSnippetSession("text-mismatch");
        }

        /// <summary>Tab：推进到下一停靠位；末尾→会话结束并把光标落到 $0。</summary>
        internal bool AdvanceSnippet()
        {
            if (_snippet == null || _snippet.Ended || _editor == null) { EndSnippetSession("inactive"); return false; }
            var next = _snippet.MoveNext();
            if (next == null)
            {
                int caret = _snippet.FinalCaret;
                EndSnippetSession("final");
                _editor.CaretIndex = Math.Max(0, Math.Min(_editor.Text.Length, caret));
                return true;
            }
            _editor.Select(next.Start, next.Length);
            return true;
        }

        /// <summary>Shift+Tab：回退到上一停靠位（已在首个=原地）。</summary>
        internal bool BackSnippet()
        {
            if (_snippet == null || _snippet.Ended || _editor == null) return false;
            var prev = _snippet.MovePrevious();
            if (prev != null) _editor.Select(prev.Start, prev.Length);
            return true;
        }

        /// <summary>结束会话（Esc/外击/切页签/失焦/错位）：当前选中折叠到末端，防残留全选。</summary>
        private void EndSnippetSession(string reason)
        {
            if (_snippet == null) return;
            _snippet = null;
            try
            {
                if (_editor != null && _editor.SelectionLength > 0)
                    _editor.CaretIndex = _editor.SelectionStart + _editor.SelectionLength;
            }
            catch { }
        }

        private static string DetectNewLine(string text)
        {
            if (text != null && text.IndexOf("\r\n", StringComparison.Ordinal) >= 0) return "\r\n";
            if (text != null && text.IndexOf('\n') >= 0) return "\n";
            return "\r\n";
        }

        // ── 静态检查 + 快速修复（F6，2026-11-07）──

        private const int LintMaxLines = 4000;
        private const int LintMaxChars = 200 * 1024;

        private void ScheduleLint()
        {
            if (!_alive || !_lintEnabled || _editor == null) return;
            if (_lintDebounce == null)
            {
                _lintDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                _lintDebounce.Tick += (s, e) => { _lintDebounce.Stop(); RunLintAsync(); };
            }
            _lintDebounce.Stop();
            _lintDebounce.Start();
        }

        /// <summary>600ms 到点：UI 线程先取作用域（GetScopeCached 依赖 UI 态）→ Task.Run 分析 →
        /// 序号+页签校验写回（各页签结果独立保存）。目录列缓存查询有锁，可后台读。</summary>
        private void RunLintAsync()
        {
            if (!_alive) return;
            var tab = ActiveTabOrNull();
            if (tab == null || tab.Editor == null) return;
            if (!_lintEnabled) { ClearLint(tab); return; }
            string text = tab.Editor.Text ?? "";
            if (string.IsNullOrEmpty(text)) { ClearLint(tab); return; }
            if (CountLines(text) > LintMaxLines || text.Length > LintMaxChars)
            {
                ClearLint(tab);
                if (!_lintTooLargeWarned)
                {
                    _lintTooLargeWarned = true;
                    FlashTransientStatus("脚本超过 4000 行 / 200KB，静态检查已停用");
                }
                return;
            }
            _lintTooLargeWarned = false;
            var snap = _state.Snapshot();
            string db = snap.Connected && !snap.ConnectionBroken ? snap.Database : null;
            int caret = Math.Max(0, Math.Min(tab.Editor.CaretIndex, text.Length));
            var scope = GetScopeCached(text, caret);
            bool strict = _lintStrict;
            int seq = ++_lintSeq;
            tab.LintSeq = seq;
            tab.LintText = text;
            Func<string, string, string, List<string>> cols = db != null
                ? (Func<string, string, string, List<string>>)((d, sch, tbl) =>
                {
                    if (string.IsNullOrEmpty(sch)) sch = _catalog.ResolveSchema(d, tbl);
                    var list = _catalog.TryGetColumns(d, sch, tbl);
                    if (list == null) _catalog.PrefetchColumns(d, sch, tbl);
                    return list;
                })
                : null;
            var d0 = Application.Current != null ? Application.Current.Dispatcher : Dispatcher;
            if (d0 == null) return;
            Task.Run(() => SqlLintEngine.Analyze(text, scope, strict, db, cols)).ContinueWith(t =>
            {
                var result = t.Status == TaskStatus.RanToCompletion && t.Result != null
                    ? t.Result : new List<SqlLintFinding>();
                try
                {
                    d0.BeginInvoke(new Action(() =>
                    {
                        if (!_alive || tab.LintSeq != seq) return;
                        tab.LintFindings = result;
                        tab.LintDone = seq;
                        ApplyLintVisuals(tab);
                    }));
                }
                catch { }
            });
        }

        private static int CountLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return 1;
            int n = 1;
            for (int i = 0; i < text.Length; i++) if (text[i] == '\n') n++;
            return n;
        }

        private void ApplyLintVisuals(EditorTab tab)
        {
            if (tab == null) return;
            var list = tab.LintFindings ?? new List<SqlLintFinding>();
            try { if (tab.Overlay != null) tab.Overlay.SetLintIssues(list); } catch { }
            try { if (tab.Gutter != null) tab.Gutter.SetLintIssues(list); } catch { }
        }

        private void ClearLint(EditorTab tab)
        {
            if (tab == null) return;
            int seq = ++_lintSeq;
            tab.LintFindings = new List<SqlLintFinding>();
            tab.LintText = null;
            tab.LintSeq = seq;
            tab.LintDone = seq;
            ApplyLintVisuals(tab);
        }

        /// <summary>总闸切换（本面板/跨面板设置广播共用）：关=停防抖+清活动页签标记（在途结果
        /// 由序号作废）；开=当前页签补排一次。</summary>
        private void SetLintActive(bool on)
        {
            if (!on)
            {
                if (_lintDebounce != null) _lintDebounce.Stop();
                ClearLint(ActiveTabOrNull());
                CloseHover("lint-off");
                return;
            }
            var tab = ActiveTabOrNull();
            if (tab != null && tab.Editor != null && !string.IsNullOrEmpty(tab.Editor.Text)
                && !string.Equals(tab.LintText, tab.Editor.Text, StringComparison.Ordinal))
                ScheduleLint();
        }

        /// <summary>光标处检查发现（悬停/快速修复共用；区间含首尾）。</summary>
        private SqlLintFinding FindLintAt(int offset)
        {
            var tab = ActiveTabOrNull();
            if (tab == null || tab.LintFindings == null) return null;
            foreach (var f in tab.LintFindings)
            {
                if (f == null) continue;
                int end = f.Start + Math.Max(1, f.Length);
                if (offset >= f.Start && offset <= end) return f;
            }
            return null;
        }

        /// <summary>快速修复（Alt+Enter / Ctrl+.）：SP001 走目录列展开（FixEdits 分析期不可知），
        /// 其余按预置编辑应用（单 undo）。</summary>
        internal bool ApplyQuickFix()
        {
            if (_editor == null) return false;
            var f = FindLintAt(_editor.CaretIndex);
            if (f == null) { FlashTransientStatus("光标处没有检查问题"); return false; }
            return ApplyLintFix(f);
        }

        private bool ApplyLintFix(SqlLintFinding f)
        {
            if (f == null) return false;
            if (!f.HasFix) { FlashTransientStatus(f.Message); return false; }
            if (f.RuleId == SqlLintEngine.RuleSelectStar)
                return ExpandSelectStarAt(f.Start);
            if (f.FixEdits == null || f.FixEdits.Count == 0) return false;
            if (!ApplyEdits(f.FixEdits)) return false;
            FlashTransientStatus("已修复：" + (f.FixTitle ?? f.RuleId) + "（Ctrl+Z 可撤销）");
            ScheduleLint();
            return true;
        }

        /// <summary>Alt+Enter / Ctrl+.：光标处可修问题列成原生 ContextMenu（VS Code 灯泡菜单同款；
        /// 只有一项也走菜单——保留「下一问题」入口与可发现性）。</summary>
        private void ShowQuickFixMenu()
        {
            var tab = ActiveTabOrNull();
            if (_editor == null || tab == null || tab.LintFindings == null || tab.LintFindings.Count == 0)
            { FlashTransientStatus("当前没有检查问题"); return; }
            int caret = _editor.CaretIndex;
            var hits = new List<SqlLintFinding>();
            foreach (var f in tab.LintFindings)
            {
                if (f == null || !f.HasFix) continue;
                int end = f.Start + Math.Max(1, f.Length);
                if (caret >= f.Start && caret <= end) hits.Add(f);
            }
            if (hits.Count == 0) { FlashTransientStatus("光标处没有可修复的问题"); return; }
            var menu = new ContextMenu { PlacementTarget = _editor };
            foreach (var f in hits)
            {
                var target = f;
                var mi = new MenuItem { Header = f.FixTitle ?? ("修复 " + f.RuleId), InputGestureText = f.RuleId };
                mi.Click += (s, e) => ApplyLintFix(target);
                menu.Items.Add(mi);
            }
            menu.Items.Add(new Separator());
            var miNext = new MenuItem { Header = "下一问题", InputGestureText = "F8" };
            miNext.Click += (s, e) => JumpNextLintIssue();
            menu.Items.Add(miNext);
            try
            {
                int ci = Math.Min(caret, _editor.Text.Length);
                var rc = VisualMetrics != null
                    ? VisualMetrics.VisualCaretRect(ci)
                    : _editor.GetRectFromCharacterIndex(ci);
                menu.Placement = PlacementMode.Relative;
                menu.HorizontalOffset = Math.Max(0, rc.X);
                menu.VerticalOffset = rc.Bottom;
            }
            catch { menu.Placement = PlacementMode.Center; }
            menu.IsOpen = true;
        }

        /// <summary>F8/「下一问题」：跳到光标之后的第一个问题（末尾回绕），选中区间并滚动可见。</summary>
        internal bool JumpNextLintIssue()
        {
            var tab = ActiveTabOrNull();
            if (_editor == null || tab == null || tab.LintFindings == null || tab.LintFindings.Count == 0)
            {
                FlashTransientStatus("当前没有检查问题");
                return false;
            }
            int caret = _editor.CaretIndex;
            int idx = -1;
            for (int i = 0; i < tab.LintFindings.Count; i++)
            {
                var f = tab.LintFindings[i];
                if (f != null && f.Start > caret) { idx = i; break; }
            }
            if (idx < 0)
                for (int i = 0; i < tab.LintFindings.Count; i++)
                    if (tab.LintFindings[i] != null) { idx = i; break; }
            if (idx < 0) return false;
            var target = tab.LintFindings[idx];
            CloseCompletion();
            int start = Math.Max(0, Math.Min(target.Start, _editor.Text.Length));
            int len = Math.Max(1, Math.Min(Math.Max(1, target.Length), _editor.Text.Length - start));
            _editor.Select(start, len);
            try { _editor.ScrollToLine(_editor.GetLineIndexFromCharacterIndex(start)); } catch { }
            FlashTransientStatus("问题 " + (idx + 1) + "/" + tab.LintFindings.Count + "：" + target.Message);
            return true;
        }

        /// <summary>发布页签表（工具面 tab 参数解析目标；UI 线程在页签增删/激活/连接变化时调）。</summary>
        private void PublishTabs()
        {
            var list = new List<SqlTabInfo>(_tabs.Count);
            foreach (var t in _tabs)
                list.Add(new SqlTabInfo { Title = TabTitle(t), State = t.Session });
            SqlTabRegistry.Publish(this, list, _activeTab);
        }

        // ── 连接目标与自动连接（2026-10-29 用户裁定：新页签=复制当前目标+自动连接；
        //    重启恢复的页签在档案连上后自动重连；缺密码=保持未连接、首次执行时提示）──

        private static SqlTabRestore CloneTarget(SqlTabRestore r)
        {
            if (r == null) return null;
            return new SqlTabRestore
            {
                Text = r.Text,
                SelStart = r.SelStart,
                Server = r.Server,
                Database = r.Database,
                User = r.User,
                IntegratedAuth = r.IntegratedAuth,
            };
        }

        /// <summary>新页签继承的目标：活动页签已连=实际连接快照；未连=它记着的上次目标。</summary>
        private SqlTabRestore InheritActiveTarget()
        {
            return InheritTargetOf(ActiveTabOrNull());
        }

        /// <summary>指定页签的连接目标（已连=实际快照；未连=上次目标）。无页签/无目标=null。</summary>
        private SqlTabRestore InheritTargetOf(EditorTab act)
        {
            if (act == null) return null;
            var snap = act.Session != null ? act.Session.Snapshot() : null;
            if (snap != null && snap.Connected && !snap.ConnectionBroken) return TargetOf(snap);
            return CloneTarget(act.Target);
        }

        /// <summary>会话快照 → 连接目标。</summary>
        private static SqlTabRestore TargetOf(SqlPaneSnapshot snap)
        {
            if (snap == null) return null;
            return new SqlTabRestore
            {
                Server = snap.Server ?? "",
                Database = snap.Database ?? "",
                User = snap.User ?? "",
                IntegratedAuth = snap.IntegratedAuth,
            };
        }

        /// <summary>档案身份键（浏览连接表）：档案名优先，无名=服务器。</summary>
        private static string ProfileKey(SqlProfile p)
        {
            if (p == null) return "";
            return string.IsNullOrEmpty(p.Name) ? (p.Server ?? "") : p.Name;
        }

        private static string CredKey(string server, string user, bool integrated)
        {
            return (server ?? "") + "|" + (integrated ? "win" : (user ?? "")) + "|" + (integrated ? "1" : "0");
        }

        /// <summary>目标在已存档案里找同连接（服务器+认证方式[+SQL 用户]；同库优先）——
        /// 自动连接用档案的 DPAPI 密文密码。</summary>
        private static SqlProfile FindProfileFor(SqlTabRestore r)
        {
            if (r == null || string.IsNullOrEmpty(r.Server)) return null;
            List<SqlProfile> all = null;
            try { all = SqlProfileStore.Default.Load(); } catch { }
            if (all == null) return null;
            SqlProfile best = null;
            foreach (var p in all)
            {
                if (!string.Equals(p.Server ?? "", r.Server ?? "", StringComparison.OrdinalIgnoreCase)) continue;
                if (p.IntegratedAuth != r.IntegratedAuth) continue;
                if (!p.IntegratedAuth && !string.Equals((p.User ?? "").Trim(), (r.User ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (best == null) best = p;
                if (string.Equals((p.Database ?? "").Trim(), (r.Database ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return p;
            }
            return best;
        }

        /// <summary>自动连接凭据链：内存缓存（本次会话输过的密码）→ 档案 DPAPI 密文 → Windows 认证。
        /// 都取不到=null（页签保持未连接，首次执行时提示手输）。明文只在内存/连接串。</summary>
        private string ResolveAutoPassword(SqlTabRestore r, SqlProfile p)
        {
            if (r == null || r.IntegratedAuth) return null;
            var cached = GetCachedPassword(r.Server, r.User, false);
            if (cached != null) return cached;
            if (p != null && p.HasPassword) return SqlProfileStore.UnprotectPassword(p.PwdCipher, p.Salt);
            return null;
        }

        private string GetCachedPassword(string server, string user, bool integrated)
        {
            string v;
            return _credCache.TryGetValue(CredKey(server, user, integrated), out v) ? v : null;
        }

        private void CachePassword(string server, string user, bool integrated, string password)
        {
            if (string.IsNullOrEmpty(password) || integrated) return;
            _credCache[CredKey(server, user, integrated)] = password;
        }

        /// <summary>页签自动连接（后台，不弹窗）：有目标且凭据可用即连；缺密码保持未连接。
        /// 每目标只自动试一次（AutoConnectTried——档案后连上时 AutoConnectMatchingTabs 重置再试）。</summary>
        private async void TryAutoConnect(EditorTab tab)
        {
            _autoConnectCalls++;   // 探针：入口调用次数（恢复页签=0——启动不自动连接）
            if (tab == null || !_alive || tab.AutoConnectTried) return;
            var r = tab.Target;
            if (r == null || string.IsNullOrEmpty(r.Server)) return;
            var snap = tab.Session.Snapshot();
            if ((snap.Connected && !snap.ConnectionBroken) || snap.Busy) return;
            var profile = FindProfileFor(r);
            var pwd = ResolveAutoPassword(r, profile);
            if (!r.IntegratedAuth && pwd == null) return;   // 缺密码：保持未连接，首次执行提示手输
            tab.AutoConnectTried = true;
            SqlBatchResult res = null;
            try
            {
                res = await tab.Session.ConnectAsync(new SqlConnectRequest
                {
                    Server = r.Server,
                    Database = r.Database,
                    IntegratedAuth = r.IntegratedAuth,
                    User = r.User,
                    Password = pwd,
                    ProfileName = profile != null ? profile.Name : null,
                }, CancellationToken.None);
            }
            catch { tab.AutoConnectTried = false; return; }
            if (!_alive) return;
            var d = Application.Current != null ? Application.Current.Dispatcher : null;
            if (d == null) return;
            d.BeginInvoke(new Action(() =>
            {
                if (!_alive) return;
                if (res != null && res.Ok)
                {
                    tab.Target = TargetOf(tab.Session.Snapshot());
                    if (ReferenceEquals(tab, ActiveTabOrNull())) { RenderStatus(tab.Session.Snapshot()); RenderTabResults(tab); }
                }
                else
                {
                    tab.AutoConnectTried = false;
                    if (ReferenceEquals(tab, ActiveTabOrNull()) && res != null && !string.IsNullOrEmpty(res.Error))
                        FlashStatus("自动连接失败：" + SqlBatchResult.FirstLine(res.Error, 80) + "——F5 时提示重新输入密码");
                }
                RefreshTabHeaders();
                PublishTabs();
            }));
        }

        /// <summary>档案连上后补连目标匹配的未连接页签（重启恢复：文本/目标一直在，档案一连全回位）。</summary>
        private void AutoConnectMatchingTabs(SqlProfile profile, string plainPassword)
        {
            if (profile == null) return;
            CachePassword(profile.Server, profile.User, profile.IntegratedAuth, plainPassword);
            foreach (var t in _tabs.ToList())
            {
                if (t.Session == null) continue;
                var snap = t.Session.Snapshot();
                if ((snap.Connected && !snap.ConnectionBroken) || snap.Busy) continue;
                var targetSnap = new SqlPaneSnapshot
                {
                    Connected = true,
                    Server = t.Target != null ? t.Target.Server ?? "" : "",
                    Database = t.Target != null ? t.Target.Database ?? "" : "",
                    User = t.Target != null ? t.Target.User ?? "" : "",
                    IntegratedAuth = t.Target != null && t.Target.IntegratedAuth,
                };
                if (!SqlPaneState.MatchesProfile(targetSnap, profile)) continue;
                t.AutoConnectTried = false;
                TryAutoConnect(t);
            }
        }

        // ── 页签持久化（2026-10-27 用户需求：未关闭的页签重启后原样回来）──
        // opt-in：RestoreTabs() 设存储并启用（生产入口 SqlPlugin.CreatePaneContent 调用；测试
        // 构造不调=完全不触盘——不读用户 tabs.json 也不覆盖写）。

        private SqlTabsStore _tabsStore;

        /// <summary>从 tabs.json 恢复未关闭的页签（文本+光标+连接目标），并启用持久化（此后
        /// Shutdown/页签增删落盘）。恢复页签只留连接记忆不自动连接——打开软件后各页签保持未连接
        /// （2026-11-06 用户需求），执行/端点胶囊/重连时再按目标连。空文档=保持现状单空白页签。</summary>
        internal void RestoreTabs(SqlTabsStore store = null)
        {
            _tabsStore = store ?? SqlTabsStore.Default;
            var doc = _tabsStore.Load();
            if (doc.Tabs.Count == 0) return;
            var seed = _tabs.Count > 0 ? _tabs[0] : null;   // 构造期空白页签——恢复完成后撤下
            foreach (var r in doc.Tabs)
            {
                var tab = AddTab(string.IsNullOrEmpty(r.Text) ? null : r.Text, null, r, autoConnect: false);
                var ed = tab.Editor;
                if (ed != null && r.SelStart > 0 && r.SelStart <= ed.Text.Length) ed.CaretIndex = r.SelStart;
            }
            if (seed != null && _tabs.Count > doc.Tabs.Count) CloseTab(seed);
            ActivateTab(Math.Max(0, Math.Min(doc.Active, _tabs.Count - 1)));
        }

        /// <summary>页签快照落盘（未启用恢复=空操作）。文本超上限的页签存空白（防 tabs.json 膨胀）；
        /// 连接身份取当前快照（已连）或目标记忆（未连——恢复后据此自动重连）。</summary>
        private void SaveTabsNow()
        {
            if (_tabsStore == null) return;
            try
            {
                var doc = new SqlTabsDoc { Active = _activeTab };
                foreach (var t in _tabs)
                {
                    var snap = t.Session != null ? t.Session.Snapshot() : null;
                    var r = snap != null && snap.Connected && !snap.ConnectionBroken ? TargetOf(snap) : CloneTarget(t.Target);
                    doc.Tabs.Add(new SqlTabRestore
                    {
                        Text = t.Editor != null && t.Editor.Text.Length <= SqlTabsStore.MaxTabPersistChars ? t.Editor.Text : null,
                        SelStart = t.Editor != null ? t.Editor.SelectionStart : 0,
                        Server = r != null ? r.Server ?? "" : "",
                        Database = r != null ? r.Database ?? "" : "",
                        User = r != null ? r.User ?? "" : "",
                        IntegratedAuth = r != null && r.IntegratedAuth,
                    });
                }
                _tabsStore.Save(doc);
            }
            catch { }   // 恢复尽力而为——落盘失败不致命
        }

        /// <summary>每编辑器事件接线（多页签共用同一组面板级处理器——处理器读 _editor 字段
        /// 即"当前活动编辑器"；非活动编辑器不在视觉树、无输入事件）。</summary>
        private void WireEditor(TextBox ed)
        {
            ed.TextChanged += (s, e) =>
            {
                OnSnippetTextChanged(); PushEditorState(); OnEditorChangedForCompletion();
                EvaluateParamHint(); CloseHover("text-changed"); NotifyAdvisor(); ScheduleLint();
                if (ReferenceEquals(_editor, ed)) RefreshUndoRedo();   // 撤销栈随文本变化（后台页签不抢活动按钮态）
            };
            ed.SelectionChanged += (s, e) => { PushEditorState(); OnCaretMovedForCompletion(); OnCaretMovedForGhost(); OnCaretMovedForHover(); EvaluateParamHint(); };
            // 弹窗关窗防御（审核 R1-P1）：编辑器外击关（保留点击定位光标）、失焦关
            ed.PreviewMouseDown += (s, e) => { CloseCompletion("editor-mousedown"); CloseHover("editor-mousedown"); EndSnippetSession("editor-mousedown"); };   // 参数信息**不挂** mousedown（评审 UI P1-3：点击参数区内重定位会关→SelectionChanged 重开=一关一开闪烁；由 SelectionChanged 评估兜底）
            ed.LostKeyboardFocus += (s, e) => { CloseCompletion("editor-lost-focus"); CloseParamHint("editor-lost-focus"); CloseHover("editor-lost-focus"); EndSnippetSession("editor-lost-focus"); };
            // 悬停（F3）：鼠标移动喂词首偏移（450ms 延迟）；拖选/按住不触发；滚轮/滚动条动=关
            // 离开编辑器先走宽限（指针可能就是奔着卡片去的——直接关会让卡片永远够不着）
            ed.MouseMove += OnEditorMouseMove;
            // 自绘制表位（2026-11-08 用户裁定）：文档含 \t 时原生鼠标命中/上下键按 4em 制表位
            // 算列（视觉上偏右），这里重定向到视觉几何（SqlEditorMetrics）；无 \t 不介入，
            // 原生行为零变化。拖选用编辑器自身捕获（原生左键处理被 Handled 抑制）。
            ed.PreviewMouseDown += OnEditorPreviewMouseDown;
            ed.PreviewMouseMove += OnEditorPreviewMouseMove;
            ed.PreviewMouseUp += OnEditorPreviewMouseUp;
            ed.PreviewKeyDown += OnEditorPreviewKeyDown;
            ed.LostMouseCapture += (s, e) => { _editorSelecting = false; };
            ed.MouseLeave += (s, e) => ScheduleHoverClose("mouse-leave");
            ed.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => CloseHover("scroll")));
            // IME 组合门（审核 R1-P1）：组合期不触发补全；End 后经 dispatcher 复核
            System.Windows.Input.TextCompositionManager.AddPreviewTextInputStartHandler(ed, (s, e) =>
            {
                // 组合期不评估（_imeComposing 闸）但**不关弹窗**（2026-10-25 用户二报"还是闪进
                // 出"：中文 IME 英文直通模式每键都走组合事件，关了→组合结束→防抖再开=每键闪；
                // VS Code 同款保持弹窗，组合期间的文本变化被 _imeComposing 闸挡住不评估，
                // 提交后经 _pendingComposeCheck 在最终光标位一次性重滤）。取消路径（Esc 取消不
                // 触发 TextInput）由 Esc 预览键/失焦/可见性三重复位兜底。
                _imeComposing = true;
                if (_overlay != null) _overlay.SetComposition(true, e.Text);
            });
            System.Windows.Input.TextCompositionManager.AddPreviewTextInputUpdateHandler(ed, (s, e) =>
            {
                _imeComposing = true;
                if (_overlay != null) _overlay.SetComposition(true, e.Text);
            });
            System.Windows.Input.TextCompositionManager.AddPreviewTextInputHandler(ed, (s, e) =>
            {
                _imeComposing = false;
                if (_overlay != null) _overlay.SetComposition(false);
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
                {
                    if (_alive && !_imeComposing && _pendingComposeCheck)
                    {
                        _pendingComposeCheck = false;
                        EvaluateCompletion(force: false);
                        EvaluateParamHint();   // 参数信息同款收尾（§0.10：组合期冻结不关，End 后最终光标位一次重评）
                    }
                }));
            });

            // 引号/括号自动配对（SQL Prompt 同款）：开符配对插入光标居中（单 undo 单元）；
            // 闭符跨打不重复；未闭合字符串内敲 '=收尾/转义场景→字面输入。IME 组合期跳过。
            ed.PreviewTextInput += (s, e) =>
            {
                if (_imeComposing || string.IsNullOrEmpty(e.Text) || e.Text.Length != 1) return;
                char c = e.Text[0];
                if (c != '\'' && c != '[' && c != ']') return;
                int caret = ed.CaretIndex;
                string text = ed.Text;
                char closer = c == '[' ? ']' : c;
                if (caret < text.Length && text[caret] == closer)   // 闭符跨打
                {
                    ed.CaretIndex = caret + 1;
                    e.Handled = true;
                    return;
                }
                if (c == '\'' && SqlCompletionEngine.InsideStringOrComment(text, caret)) return;
                ed.Select(caret, 0);
                ed.SelectedText = c == '[' ? "[]" : "''";
                ed.CaretIndex = caret + 1;
                e.Handled = true;
            };

            // 右键菜单（2026-10-25"剪切无效+菜单缓慢"）：每编辑器独立实例（FrameworkElement
            // 单亲约束）；手动灰化零剪贴板访问+显式处理器（SqlClip 重试）。
            // 查看定义（2026-10-28 方案 §4）：置顶；灰化按插入符处可解析性（右键不挪插入符 §0.7——
            // 与 F12 同语义；纯词法毫秒级，Opened 每开一跑）。
            var miOpenScript = MkEditorMenuItem("打开脚本…", "Ctrl+O", OpenScriptDialog);
            var miDef = MkEditorMenuItem("查看定义", "F12", () => TryViewDefinitionAtCaret());
            // 格式化（2026-11-08 用户需求）：纯文本重排，不碰连接/执行态
            var miFormat = MkEditorMenuItem("格式化 SQL", "Ctrl+Shift+F", () => { FormatSqlDocument(); });
            // F4 展开/列清单：Opened 只做轻量扫描（不得跑 ScriptDom——方案 §F4 UI）
            var miExpand = MkEditorMenuItem("展开 SELECT *", "Ctrl+Shift+E", () => { ExpandSelectStarAtCaret(); });
            var miInsertCols = MkEditorMenuItem("生成 INSERT 列清单", "Ctrl+Shift+I", () => { BuildInsertColumnListAtCaret(); });
            // F6 静态检查：快速修复（光标处有可修问题才可用）/ 下一问题（列表非空才可用）
            var miQuickFix = MkEditorMenuItem("快速修复", "Alt+Enter", () => { ApplyQuickFix(); });
            var miNextIssue = MkEditorMenuItem("下一问题", "F8", () => { JumpNextLintIssue(); });
            var miCut = MkEditorMenuItem("剪切", "Ctrl+X", CutSelectionWithRetry);
            var miCopy = MkEditorMenuItem("复制", "Ctrl+C", CopySelectionWithRetry);
            var miPaste = MkEditorMenuItem("粘贴", "Ctrl+V", PasteWithRetry);
            var miAll = MkEditorMenuItem("全选", "Ctrl+A", () => ed.SelectAll());
            // 引用选中代码到会话（2026-11-04「引用到会话」方案 §4）：无选区灰化（与剪切/复制同语义；
            // 全文引用不做——sql_get_state 已有）。lambda 外层 catch=JIT 双保险外层（方案 §0.12②，
            // 内层在 SqlSessionQuote.Send）——契约缺成员时降级提示而非菜单点击无响应。
            var miQuote = MkEditorMenuItem("引用选中代码到会话", null, () =>
            {
                var t = ActiveTabOrNull();
                if (t == null || ed.SelectionLength == 0) return;
                try { SqlSessionQuote.Send(SqlSessionQuote.BuildEditorSelection(t.TitleText.Text, ed.SelectedText), FlashStatus); }
                catch (System.MissingMemberException) { FlashStatus("当前宿主不支持引用到会话（宿主版本过旧）"); }
                catch (System.TypeLoadException) { FlashStatus("当前宿主不支持引用到会话（宿主版本过旧）"); }
            });
            var menu = new ContextMenu();
            menu.Items.Add(miOpenScript);
            menu.Items.Add(new Separator());
            menu.Items.Add(miDef);
            menu.Items.Add(new Separator());
            menu.Items.Add(miFormat);
            menu.Items.Add(miExpand);
            menu.Items.Add(miInsertCols);
            menu.Items.Add(new Separator());
            menu.Items.Add(miQuickFix);
            menu.Items.Add(miNextIssue);
            menu.Items.Add(new Separator());
            menu.Items.Add(miCut);
            menu.Items.Add(miCopy);
            menu.Items.Add(miPaste);
            menu.Items.Add(new Separator());
            menu.Items.Add(miAll);
            menu.Items.Add(new Separator());
            menu.Items.Add(miQuote);
            menu.Opened += (s, e) =>
            {
                miDef.IsEnabled = SqlCompletionEngine.ResolveObjectReferenceAt(ed.Text, ed.CaretIndex) != null;
                miFormat.IsEnabled = ed.Text.Trim().Length > 0;
                miExpand.IsEnabled = SqlExpandService.MightHaveSelectStar(ed.Text);
                miInsertCols.IsEnabled = SqlExpandService.HasInsertIntoBefore(ed.Text, ed.CaretIndex);
                var lintHit = FindLintAt(ed.CaretIndex);
                miQuickFix.IsEnabled = lintHit != null && lintHit.HasFix;
                var lintTab = ActiveTabOrNull();
                miNextIssue.IsEnabled = lintTab != null && lintTab.LintFindings != null && lintTab.LintFindings.Count > 0;
                bool hasSel = ed.SelectionLength > 0;
                miCut.IsEnabled = hasSel;
                miCopy.IsEnabled = hasSel;
                miQuote.IsEnabled = hasSel;
            };
            ed.ContextMenu = menu;
            // 右键定位：原生按 4em 制表位落光标；开菜单前按视觉命中重定位（选区内右键保留选区）
            ed.ContextMenuOpening += (s, e) => AlignCaretToMouseForTabs(ed);
        }

        // ── 补全（C1，实施方案 §3/§4 + 审核 §11.2）──

        private SqlCompletionPopup _completion;
        private SqlParamHintPopup _paramHint;          // 参数信息弹窗（S3——exec/函数调用位签名提示）
        private int _paramHintClosedAt = -1;           // Esc 会话重开键（NameStart 值；纯值比较禁止事件清键——方案 §2.2）
        private int _paramHintShownName = -1;          // 幂等：已显示的 NameStart（同上下文不重排防闪烁）
        private int _paramHintShownArg = -1;           // 幂等：已显示的 ArgIndex
        private SqlHoverPopup _hoverPopup;             // 编辑器悬停卡片（F3）
        private DispatcherTimer _hoverTimer;           // 悬停延迟（450ms，同词移动不重置）
        private DispatcherTimer _hoverCloseTimer;      // 离开词元/编辑器的宽限关窗（指针可借机移进卡片滚读）
        private int _hoverPendingOffset = -1;          // 待显示词首偏移（-1=无）
        private int _hoverShownOffset = -1;            // 已显示词首偏移（幂等键）
        private int _hoverAnchorCaret = -1;            // 弹窗打开时光标位（移动 >1 关）
        private int _hoverRefreshToken;                // 元数据预取回填序号（关窗/换词即失效）
        private bool _hoverPointerInPopup;             // 指针在卡片内（卡片 MouseEnter…Leave）
        private string _hoverCloseReason = "hover-leave";
        private const int HoverDelayMs = 450;
        internal const int HoverCloseGraceMs = 300;    // 离开词元的关窗宽限（够指针跨过词间空隙进卡片）
        private SqlSnippetSession _snippet;            // F5 Tab 停靠位会话（null=无）
        private DispatcherTimer _lintDebounce;         // F6 静态检查防抖（600ms）
        private int _lintSeq;                          // F6 请求序号（异步写回校验）
        private bool _lintTooLargeWarned;              // F6 超限提示只报一次
        private SqlGhostAdvisor _advisor;                 // C4 AI 行内建议（唯一 AI 入口：默认关，开启才懒创建）
        private bool _aiSuggestionsOn;                    // AI 行内续写开关
        private string _ghostModelKey;                     // AI 建议专用模型配置键（null=跟随会话，2026-10-26）
        private string _ghostModelVariant;                 // AI 建议具体型号 id（null=配置默认；多型号配置逐 id 选）
        private bool _ghostDisableThinking = true;        // AI 建议禁思考（默认禁——思考期吃光超时预算）
        private string _ghostText = "";
        private bool _hostActivated = true;
        private SqlCatalogCache _catalog;   // v4 §4.2：随 _state 重绑（缓存随会话；构造期先行绑本会话）
        private bool _imeComposing;          // IME 组合期：闸触发/路由（审核 R1-P1）
        private bool _pendingComposeCheck;
        // 2026-11-08 自绘制表位：上下键按视觉列位移动（原生按 4em 制表位算列）
        private double _verticalGoalX = double.NaN;   // 视觉目标 X（上下键连按保持列位）
        private int _verticalCaret = -1;              // 选区扩展时的「移动端」光标（WPF 选区不保方向）
        private bool _editorSelecting;                // 自绘鼠标拖选中
        private int _editorSelectAnchor = -1;         // 拖选/Shift 扩展锚点
        private bool _suppressCompletion;    // 程序性写回/提交路径防再入（审核 R1#15/19）
        private string _scopeCacheText;      // 同文本不重解析（引用同一性）
        private ScopeModel _scopeCache;
        private Window _hostWindow;
        private bool _wasConnected;
        private string _wasDb;

        private void HandlePanePreviewKeyDown(KeyEventArgs e)
        {
            if (HandleShortcut(e.Key, Keyboard.Modifiers)) e.Handled = true;
        }

        /// <summary>快捷键单点仲裁（生产=PreviewKeyDown 传入；探针/单测经 GuiTestKey 注入——
        /// 合成 KeyEventArgs 改不了 Keyboard.Modifiers，故修饰键由参数承载）。返回 true=已处理。
        /// 链序：IME → 补全弹窗 → 参数信息 Esc → 片段会话（后续功能接入点）→ 面板命令 →
        /// 幽灵 → 强制补全。</summary>
        internal bool HandleShortcut(Key key, ModifierKeys modifiers)
        {
            if (_imeComposing) return false;   // 输入法优先
            if (_completion != null && _completion.IsOpen)
            {
                if (modifiers == ModifierKeys.None)
                {
                    switch (key)
                    {
                        case Key.Tab:
                            // 无可选条目：关+落到下方 Tab 缩进（2026-11-08 起 Tab 插入 \t，
                            // 视觉宽=4 个空格）
                            if (_completion.CommitSelected() != null) return true;
                            CloseCompletion();
                            break;
                        case Key.Enter:
                            if (_completion.CommitSelected() != null) return true;
                            CloseCompletion();
                            return false;
                        case Key.Escape: CloseCompletion(); return true;
                        case Key.Up: _completion.MoveSelection(-1); return true;
                        case Key.Down: _completion.MoveSelection(1); return true;
                        case Key.PageUp: _completion.MoveSelection(-8); return true;
                        case Key.PageDown: _completion.MoveSelection(8); return true;
                    }
                }
                else if (key == Key.Escape) { CloseCompletion(); return true; }
                else if (key == Key.Tab && modifiers == ModifierKeys.Shift) { _completion.MoveSelection(-1); return true; }
            }
            // 参数信息 Esc 分层（评审 UI P1-4 精确插入点：候选 > 参数信息 > 幽灵——SSMS 栈式撤销
            // 同款：先关候选（上方分支已处理），第二下 Esc 才关参数信息；记会话重开键不重弹）
            if (key == Key.Escape && _paramHint != null && _paramHint.IsOpen && (_completion == null || !_completion.IsOpen))
            {
                _paramHintClosedAt = _paramHintShownName;   // 同参数区不自动重开（纯值键，Ctrl+Shift+Space 显式清）
                CloseParamHint("esc");
                return true;
            }
            // 悬停卡片 Esc（弹窗栈第三层：候选 > 参数信息 > 悬停——拖动/阅读中随手关）
            if (key == Key.Escape && _hoverPopup != null && _hoverPopup.IsOpen
                && (_completion == null || !_completion.IsOpen))
            { CloseHover("esc"); return true; }
            // 片段停靠位（F5）：Tab 推进 / Shift+Tab 回退 / Esc 结束（有候选弹窗时上面的分支先提交）
            if (_snippet != null && !_snippet.Ended)
            {
                if (key == Key.Tab && modifiers == ModifierKeys.None) { AdvanceSnippet(); return true; }
                if (key == Key.Tab && modifiers == ModifierKeys.Shift) { BackSnippet(); return true; }
                if (key == Key.Escape) { EndSnippetSession("esc"); return true; }
            }
            // 静态检查快速修复 / 下一问题（F6，2026-11-07）：Alt+Enter 与 Ctrl+. 同义
            if (_editor != null && _editor.IsKeyboardFocused)
            {
                if ((key == Key.Enter && modifiers == ModifierKeys.Alt)
                    || (key == Key.OemPeriod && modifiers == ModifierKeys.Control))
                { CloseCompletion(); ShowQuickFixMenu(); return true; }
                if (key == Key.F8 && modifiers == ModifierKeys.None)
                { CloseCompletion(); JumpNextLintIssue(); return true; }
            }
            // Ctrl+T 新建查询页签（mssql 式，2026-10-25 用户需求）
            if (key == Key.T && modifiers == ModifierKeys.Control && IsKeyboardFocusWithin)
            { AddTab(); return true; }
            // Ctrl+O 打开脚本文件到新页签（2026-10-31；沿用当前页签连接）
            if (key == Key.O && modifiers == ModifierKeys.Control && IsKeyboardFocusWithin)
            { OpenScriptDialog(); return true; }
            // Ctrl+S 保存脚本（2026-11-01 方案C 命令栏同款）：源文件直接写回，无源弹另存
            if (key == Key.S && modifiers == ModifierKeys.Control && IsKeyboardFocusWithin)
            { SaveScript(); return true; }
            // Ctrl+Shift+E 展开 SELECT * / Ctrl+Shift+I INSERT 列清单（F4，2026-11-07）
            if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
                && _editor != null && _editor.IsKeyboardFocused)
            {
                if (key == Key.E) { ExpandSelectStarAtCaret(); return true; }
                if (key == Key.I) { BuildInsertColumnListAtCaret(); return true; }
                if (key == Key.F) { FormatSqlDocument(); return true; }
                // Ctrl+Shift+Z 重做（VS Code/SSMS 同款；Ctrl+Y 由 TextBox 原生命令处理）
                if (key == Key.Z) { RedoEdit(); return true; }
            }
            // F5（现状门：IsKeyboardFocusWithin 门——评审 UI P1-7；先关弹窗再执行）
            if (key == Key.F5 && IsKeyboardFocusWithin && !IsExecuting)
            {
                CloseCompletion();
                CloseParamHint("execute");
                var _ = ExecuteAsync();
                return true;
            }
            // F12 查看定义（2026-10-28 方案 §4）：光标在对象引用上→新页签开定义；普通位置静默
            // （无副作用不弹提示）。执行中走忙闸；先关弹窗对齐 F5 纪律；IME 不特判——链首全局
            // 闸静默（与 F5 同语义）。
            if (key == Key.F12 && IsKeyboardFocusWithin)
            {
                if (IsExecuting) { FlashStatus("执行中，请先停止"); return true; }
                CloseCompletion();
                CloseParamHint("view-def");
                TryViewDefinitionAtCaret();
                return true;
            }
            // Ctrl+/ 行注释切换（2026-10-31 用户需求）：光标行/选区覆盖行；布局需要 Shift 打 "/"
            // 的键盘一并接受。执行中可用（只改文本不碰连接）。
            if (key == Key.Oem2
                && (modifiers == ModifierKeys.Control
                    || modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                && _editor != null && _editor.IsKeyboardFocused)
            { ToggleLineComment(); return true; }
            // Ctrl+L 预估计划 / Ctrl+M 含实际计划（SSMS 同款加速键——2026-10-26 用户实录补）
            if (modifiers == ModifierKeys.Control && IsKeyboardFocusWithin && !IsExecuting)
            {
                if (key == Key.L)
                {
                    CloseCompletion();
                    CloseParamHint("estimate-plan");
                    var _ = EstimateOnlyAsync();
                    return true;
                }
                if (key == Key.M)
                {
                    CloseCompletion();
                    CloseParamHint("actual-plan");
                    var _ = ExecuteWithPlanAsync();
                    return true;
                }
            }
            // Ctrl+X/C/V 剪贴板重试接管（2026-10-25 用户实录"剪切无效"）：TextBox 内建命令对
            // 剪贴板单次尝试，被同机进程/输入法瞬时占用即静默失败——换 SqlClip 退避重试版。
            if (_editor != null && IsKeyboardFocusWithin && _editor.IsKeyboardFocused && modifiers == ModifierKeys.Control)
            {
                if (key == Key.X) { CutSelectionWithRetry(); return true; }
                if (key == Key.C) { CopySelectionWithRetry(); return true; }
                if (key == Key.V) { PasteWithRetry(); return true; }
            }
            // 幽灵建议（C4，审核 R1-P1 修饰键守卫：Shift+Right 选字扩展不得劫持为插词；
            // Right 有选区时走现状折叠——VS Code 部分接受同款）
            if (_ghostText.Length > 0 && !_imeComposing)
            {
                if (modifiers == ModifierKeys.None)
                {
                    if (key == Key.Tab)
                    {
                        AcceptGhost(_ghostText);   // 整段收（唯一接受键——Enter 永不接受）
                        return true;
                    }
                    if (key == Key.Right && _editor.SelectionLength == 0)
                    {
                        var chunk = GhostChunker.NextChunk(_ghostText, out var rest);
                        AcceptGhost(chunk, rest);   // 逐词收一块，剩余重锚
                        return true;
                    }
                }
                if (key == Key.Escape)
                {
                    ClearGhost();
                    if (_overlay != null) _overlay.ResetComposition();
                    return true;
                }
            }
            // Tab/Shift+Tab 缩进（2026-11-08 用户裁定「\t 距离变成 4 个空格那么长」）：
            // 候选提交/片段停靠/幽灵接受的 Tab 语义在上方先消费，落到这里才是纯缩进
            if (_editor != null && _editor.IsKeyboardFocused && key == Key.Tab)
            {
                if (modifiers == ModifierKeys.None) { ApplyTabIndent(true); return true; }
                if (modifiers == ModifierKeys.Shift) { ApplyTabIndent(false); return true; }
            }
            if (key == Key.Escape && _imeComposing && _overlay != null)
            {
                _overlay.ResetComposition();   // 组字取消路径（不触发 TextInput 事件——组合旗标卡死防线）
                _imeComposing = false;
            }
            if (!IsKeyboardFocusWithin) return false;
            if (key == Key.Space && modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                // 参数信息强制重弹（SSMS 同款键位；清 Esc 重开键）。被 IME 截获时按空格重打即
                // 自动重弹（JustAfterName 命中——Ctrl+Space 的 IME 截获同款兜底，:1029 注释先例）
                _paramHintClosedAt = -1;
                EvaluateParamHint();
                return true;
            }
            if (key == Key.Space && modifiers == ModifierKeys.Control)
            { EvaluateCompletion(force: true); return true; }   // 强制弹（IME 层可能截获——备 Alt+/）
            if (key == Key.Oem2 && modifiers == ModifierKeys.Alt)
            { EvaluateCompletion(force: true); return true; }
            return false;
        }

        /// <summary>探针/单测按键注入（合成键盘事件改不了修饰键——生产链与 GuiTestKey 共用
        /// HandleShortcut，行为一致）。</summary>
        internal void GuiTestKey(Key key, ModifierKeys modifiers)
        {
            HandleShortcut(key, modifiers);
        }

        private void HookHostWindowForCompletion()
        {
            try
            {
                var w = Window.GetWindow(this);
                if (w == null || ReferenceEquals(w, _hostWindow)) return;
                if (_hostWindow != null)
                {
                    _hostWindow.Deactivated -= OnHostWindowDeactivated;
                    _hostWindow.LocationChanged -= OnHostWindowMoved;
                    _hostWindow.SizeChanged -= OnHostWindowMoved;
                }
                _hostWindow = w;
                w.Deactivated += OnHostWindowDeactivated;
                w.Activated += OnHostWindowActivated;
                w.LocationChanged += OnHostWindowMoved;
                w.SizeChanged += OnHostWindowMoved;
            }
            catch { }
        }

        private void OnHostWindowActivated(object s, EventArgs e) { _hostActivated = true; NotifyAdvisor(); }

        private void OnHostWindowDeactivated(object s, EventArgs e) { CloseCompletion(); CloseParamHint("host-deactivated"); CloseHover("host-deactivated"); EndSnippetSession("host-deactivated"); _hostActivated = false; NotifyAdvisor(); }
        private void OnHostWindowMoved(object s, EventArgs e) { CloseCompletion(); CloseParamHint("host-moved"); CloseHover("host-moved"); }   // RelativePoint 跟不上拖窗——直接关

        private void OnEditorChangedForCompletion()
        {
            if (_suppressCompletion || !_alive) return;
            if (_imeComposing) { _pendingComposeCheck = true; return; }
            EvaluateCompletion(force: false);
        }

        private void OnCaretMovedForGhost()
        {
            if (_ghostText.Length == 0) return;
            // 打字续显（P0-A，审核①）：打字必触发 SelectionChanged——光标==幽灵锚点=续显/重锚
            // 路径（TextChanged 已裁剪重显），跳过清理（否则 RaiseGhost 在同一输入事件里被杀）。
            if (_editor.CaretIndex == _ghostAnchorCaret) return;
            // 光标被移动（非接受路径）→ 弃
            ClearGhost();
        }

        private int _ghostAnchorCaret = -1;   // 幽灵锚点光标（续显/重锚判定，P0-A 审核①）

        private void OnCaretMovedForCompletion()
        {
            if (_completion == null || !_completion.IsOpen) return;
            // 光标走进词根外/串内（键盘导航）→ 关；键入路径由 TextChanged 重滤
            if (SqlCompletionEngine.InsideStringOrComment(_editor.Text, _editor.CaretIndex)
                || SqlCompletionEngine.Classify(_editor.Text, _editor.CaretIndex) == null) CloseCompletion("caret-out-of-word");
        }

        /// <summary>补全评估入口（打字防抖门）：弹窗关着且非 force 时停顿 120ms 再评估。
        /// 2026-10-25 用户实录"打字永不弹补全"根因：Tick 曾回调 EvaluateCompletion(false)——
        /// 重入时弹窗仍关着→又走防抖→再 return，评估体永远不可达（自锁死循环，只有
        /// Ctrl+Space 的 force 路径能弹）。定时器到点必须直调 EvaluateCompletionCore。</summary>
        private void EvaluateCompletion(bool force)
        {
            if (!force && SnippetStopFullySelected) return;   // 片段停靠位全选期不自动弹（F5 审核）
            if (!force && (_completion == null || !_completion.IsOpen))
            {
                if (_editDebounce == null)
                {
                    _editDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                    _editDebounce.Tick += (s2, e2) =>
                    {
                        _editDebounce.Stop();
                        if (_alive && !_imeComposing) EvaluateCompletionCore(force: false);
                        NotifyAdvisor();   // 弹窗开/落定后重评 AI 门（目录弹窗开着→停幽灵防抖，2026-10-26）
                    };
                }
                _editDebounce.Stop();
                _editDebounce.Start();
                return;
            }
            EvaluateCompletionCore(force);
            NotifyAdvisor();
        }

        private void EvaluateCompletionCore(bool force)
        {
            // 内置补全总闸（2026-10-25 用户需求）：放在 Core=全路径咽喉——force 入口、弹窗开
            // 着的过滤路径、防抖 Tick 直调 Core（ctor 草稿恢复上膛的定时器可能在关闸后才触发）
            // 三条路都过这里，关=一律不弹并关闭已开弹窗。
            if (!_completionEnabled) { CloseCompletion(); return; }
            if (_editor == null) { CloseCompletion(); return; }   // 空编辑器态（页签全关）
            if (!force && SnippetStopFullySelected) { CloseCompletion("snippet-stop"); return; }
            try
            {
                var text = _editor.Text;
                int caret = _editor.CaretIndex;
                if (text.Length == 0) { CloseCompletion(); return; }
                if (!force && (caret <= 0 || !SqlCompletionEngine.ShouldAutoTrigger(text[caret - 1]))) { CloseCompletion("no-auto-trigger-char"); return; }
                if (SqlCompletionEngine.InsideStringOrComment(text, caret)) { CloseCompletion("inside-string-comment"); return; }
                var ctx = SqlCompletionEngine.Classify(text, caret);
                if (ctx == null || (ctx.Prefix.Length == 0 && ctx.Mode != "member" && ctx.Mode != "tableHint" && ctx.Mode != "targetColumns" && !force)) { CloseCompletion("ctx-null-or-empty-prefix"); return; }

                var snap = _state.Snapshot();
                string db = snap.Connected && !snap.ConnectionBroken ? snap.Database : null;
                string serverForUsage = snap.Server;
                bool catalogPending = false, columnsPending = false, fkPending = false;
                List<CatalogObject> catalog = null;
                List<SqlForeignKeyMeta> foreignKeys = null;
                if (db != null)
                {
                    var ensure = _catalog.EnsureObjectsAsync(db);   // fire-and-forget；就绪后经重触发并入
                    ensure.ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted);
                    catalog = _catalog.GetObjects(db);
                    bool truncated;
                    catalogPending = !_catalog.IsReady(db, out truncated);
                    // 外键整库缓存（2026-11-07 F1）：只有 ON 条件位因 FK 未就绪挂起重触发——
                    // 其它模式不延迟（FK 就绪与否不影响关键字/对象/列候选）
                    if (ctx.Mode == "joinOn")
                    {
                        var fkEnsure = _catalog.EnsureForeignKeysAsync(db);
                        fkEnsure.ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted);
                        bool fkTruncated;
                        fkPending = !_catalog.IsForeignKeysReady(db, out fkTruncated);
                    }
                    foreignKeys = _catalog.GetForeignKeys(db);
                }
                var scope = GetScopeCached(text, caret);
                var items = SqlCompletionEngine.Build(ctx, scope, catalog, db,
                    (d, sch, tbl) =>
                    {
                        // 无架构限定表名（FROM TPS_Employee a 的 a. → TPS_Employee）：目录反查真实架构——
                        // 此前默认猜 dbo，表在其它架构下 OBJECT_ID 落空=查空列表=列名永不出现（2026-10-24 用户实测）
                        if (string.IsNullOrEmpty(sch) && !string.IsNullOrEmpty(d)) sch = _catalog.ResolveSchema(d, tbl);
                        var cols = _catalog.TryGetColumns(d, sch, tbl);
                        if (cols == null && !string.IsNullOrEmpty(d)) { columnsPending = true; _catalog.PrefetchColumns(d, sch, tbl); }   // 懒拉+挂起标记，就绪后重触发并入
                        return cols;
                    },
                    (sch, name) => catalog != null && catalog.Any(o =>
                        string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(sch) || string.Equals(o.Schema, sch, StringComparison.OrdinalIgnoreCase))),
                    (d2, sch2, tbl2) =>
                    {
                        // 列元数据（类型+NULL性+默认值+IDENTITY+主键——副标题/悬停提示）——与列名同一份缓存；
                        // 无架构限定同样先目录反查
                        if (string.IsNullOrEmpty(sch2) && !string.IsNullOrEmpty(d2)) sch2 = _catalog.ResolveSchema(d2, tbl2);
                        return _catalog.TryGetColumnMetas(d2, sch2, tbl2);
                    },
                    _rankByUsage
                        ? (Func<string, string, string, int>)((d, sch, name) =>
                            SqlUsageIndex.Default.Score(serverForUsage, d, sch, name))
                        : null,
                    foreignKeys,
                    db != null ? (Func<string, string, string>)_catalog.ResolveSchema : null);
                // 片段候选（F5）：仅 general 位、前缀精确等于触发词；置顶（打字到 ssf 就是要模板）
                if (_snippetsEnabled && ctx.Mode == "general")
                {
                    var snips = SqlSnippetEngine.Candidates(ctx.Prefix);
                    if (snips.Count > 0) items.InsertRange(0, snips);
                }
                if (items.Count == 0)
                {
                    // 2026-10-24 用户实测"表名/列名从不出现"根因补：`别名.` 会员位首次触发列缓存必空→
                    // 候选空→弹窗即关，且预取完成后无人再触发=永远看不到列。挂起期间显示提示行+定时重触发。
                    if (catalogPending || columnsPending || fkPending)
                    {
                        EnsureCompletionPopup();
                        Rect anchor;
                        try { anchor = WordStartRect(text, ctx, caret); } catch { CloseCompletion(); return; }
                        // 失败可观测面：查询已失败（含闸忙）→ 提示行带原因首段（60 字符），节流窗后自动重试
                        string hintTitle;
                        var loadError = db != null ? _catalog.GetLoadError(db) : null;
                        if (!string.IsNullOrEmpty(loadError))
                        {
                            var one = loadError.IndexOf('\n');
                            if (one > 0) loadError = loadError.Substring(0, one);
                            hintTitle = "目录加载失败：" + (loadError.Length > 60 ? loadError.Substring(0, 60) + "…" : loadError) + "（自动重试中）";
                        }
                        else hintTitle = db != null ? "目录加载中…" : "未连接——连接后补全对象/列名";
                        _completion.Show(_editor, anchor, new List<SqlCompletionItem>
                        {
                            new SqlCompletionItem { Title = hintTitle, Kind = "keyword", IsHint = true },
                        }, "");
                        ScheduleCompletionRetrigger();
                    }
                    else if (ctx.Mode == "member")
                    {
                        // 成员位零候选且无在途加载：可见提示（别名未在 FROM 出现/对象不在当前库/无权限）——不静默关
                        EnsureCompletionPopup();
                        Rect anchorM;
                        try { anchorM = WordStartRect(text, ctx, caret); } catch { CloseCompletion(); return; }
                        _completion.Show(_editor, anchorM, new List<SqlCompletionItem>
                        {
                            new SqlCompletionItem { Title = "未匹配到「" + ctx.Qualifier + ".」成员：别名需出现在 FROM/JOIN，或架构/对象不在当前库", Kind = "keyword", IsHint = true },
                        }, "");
                    }
                    else if (_completion != null && _completion.IsOpen && ctx.Prefix.Length > 0)
                    {
                        // 打字过滤到零（2026-10-25 用户实录"弹窗又显示又消失"）：VS Code 同款——
                        // 同一框内显示"无匹配"，**不关窗**（关了→下一键走 120ms 防抖→再开=闪）；
                        // 闭态评估命中零候选仍不开空框（安静）。
                        Rect anchorZ;
                        try { anchorZ = WordStartRect(text, ctx, caret); } catch { CloseCompletion(); return; }
                        _completion.Show(_editor, anchorZ, new List<SqlCompletionItem>
                        {
                            new SqlCompletionItem { Title = "无匹配「" + ctx.Prefix + "」的候选", Kind = "keyword", IsHint = true },
                        }, "");
                    }
                    else CloseCompletion("zero-candidates-closed-state");
                    return;
                }
                if (catalogPending || columnsPending || fkPending) ScheduleCompletionRetrigger();   // 目录/列/FK 在途：先显示关键字，就绪后自动刷新并入对象列
                EnsureCompletionPopup();
                // 弹窗锚=词首字符矩形（2026-10-25 用户实录"弹窗晃动"）：锚跟光标走会让框
                // 每键右滑一格；锚定词首（ReplaceStart）后打字期间框原地不动（VS Code 同款）。
                Rect rect;
                try { rect = WordStartRect(text, ctx, caret); }
                catch { CloseCompletion(); return; }
                var view = items.Select(c => new SqlCompletionItem
                {
                    Title = c.Title,
                    Subtitle = c.Subtitle,
                    Kind = c.Kind,
                    InsertText = c.InsertText ?? c.Title,
                    TooltipText = c.Tooltip,
                    SnippetId = c.SnippetId,
                    MatchKey = c.MatchKey,
                }).ToList();
                _completion.Show(_editor, rect, view, ctx.Prefix);
            }
            catch { CloseCompletion(); }
        }

        private ScopeModel GetScopeCached(string text, int caret)
        {
            // 大文本窗口封顶（审核 R1#17）：光标前 16K + 后 2K 送解析（caret 同步平移）
            if (text.Length > 32768)
            {
                int s = Math.Max(0, caret - 16000);
                int len = Math.Min(text.Length - s, 18000);
                return SqlScopeAnalyzer.Analyze(text.Substring(s, len), caret - s);
            }
            if (!ReferenceEquals(_scopeCacheText, text))
            {
                // 词中续打复用（2026-10-25 打字卡顿）：弹窗开着时每键全量分析——新文本与缓存
                // 只差光标前插入的词字符（无结构符变化）时，悬空词根不影响表/别名/帧结构，
                // 直接复用上一次分析（前缀过滤由 Classify+Build 每键照常重算）。
                if (_scopeCache != null && IsPrefixContinuation(_scopeCacheText, text, caret))
                    return _scopeCache;
                _scopeCacheText = text;
                _scopeCache = SqlScopeAnalyzer.Analyze(text, caret);
            }
            return _scopeCache;
        }

        /// <summary>词中续打判定：newText == oldText 在 caret 前插入 1..8 个纯词字符（标识符
        /// 续打）；结构符（空格/点/括号/引号/操作符）一律不复用——结构变了 scope 必须重析。</summary>
        private static bool IsPrefixContinuation(string oldText, string newText, int caret)
        {
            if (oldText == null) return false;
            int d = newText.Length - oldText.Length;
            if (d < 1 || d > 8) return false;
            if (caret - d < 0 || caret > newText.Length) return false;
            if (!string.Equals(oldText, newText.Substring(0, caret - d) + newText.Substring(caret), StringComparison.Ordinal)) return false;
            for (int i = caret - d; i < caret; i++)
            {
                char c = newText[i];
                if (!char.IsLetterOrDigit(c) && c != '_' && c != '@' && c != '#') return false;
            }
            return true;
        }

        /// <summary>弹窗锚定矩形：词首字符（ctx.ReplaceStart 钳制到 [0, len-1]）的矩形——
        /// 打字期间词首不动=弹窗原地不动；文末空词退化为光标位（右缘锚）。视觉口径：
        /// 文档含 \t 时用 SqlEditorMetrics（原生 4em 制表位会锚偏）。</summary>
        private Rect WordStartRect(string text, SqlCompletionEngine.Context ctx, int caret)
        {
            if (string.IsNullOrEmpty(text)) return new Rect(0, 0, 0, 0);
            var m = VisualMetrics;
            if (ctx == null || ctx.ReplaceStart >= text.Length)
            {
                if (m != null)
                {
                    var cr = m.VisualCaretRect(text.Length);
                    return new Rect(cr.X, cr.Y, 0, cr.Height);
                }
                int idx0 = Math.Max(0, Math.Min(caret, text.Length - 1));
                var r0 = _editor.GetRectFromCharacterIndex(idx0);
                return new Rect(r0.Right, r0.Top, 0, r0.Height);
            }
            int idx = Math.Max(0, Math.Min(ctx.ReplaceStart, text.Length - 1));
            if (m != null)
            {
                var b = m.VisualCharBox(idx);
                if (!b.IsEmpty) return new Rect(b.X, b.Y, 0, b.Height);
            }
            return _editor.GetRectFromCharacterIndex(idx);
        }

        private void EnsureCompletionPopup()
        {
            if (_completion != null) return;
            _completion = new SqlCompletionPopup();
            _completion.ItemChosen += InsertCompletionItem;
            _completion.ApplyTheme(SqlTheme.IsDark);
        }

        private void InsertCompletionItem(SqlCompletionItem item)
        {
            try
            {
                var text = _editor.Text;
                int caret = _editor.CaretIndex;
                var ctx = SqlCompletionEngine.Classify(text, caret);
                int start = ctx != null ? Math.Min(ctx.ReplaceStart, caret) : caret;
                string insert = item.InsertText ?? item.Title;
                var snippetDef = SqlSnippetEngine.Find(item.SnippetId);
                SqlSnippetInstance snippetInst = null;
                if (snippetDef != null)
                {
                    snippetInst = SqlSnippetEngine.Instantiate(snippetDef, DetectNewLine(text));
                    insert = snippetInst.Text;
                }
                // 括号词根提交双 ] 去重（审核 R3#17）：右邻已闭 ] 且插入文本带 ] → 去尾
                if (insert.EndsWith("]", StringComparison.Ordinal) && caret < text.Length && text[caret] == ']')
                    insert = insert.Substring(0, insert.Length - 1);
                int beforeLen = text.Length;
                _suppressCompletion = true;
                _editor.Select(start, caret - start);
                _editor.BeginChange();
                _editor.SelectedText = insert;
                _editor.EndChange();
                int insertedLen = _editor.Text.Length - (beforeLen - (caret - start));
                _editor.CaretIndex = start + insertedLen;
                if (snippetInst != null) BeginSnippetSession(start, insertedLen, snippetInst);   // 片段：选中首个停靠位
            }
            catch { }
            finally
            {
                _suppressCompletion = false;
                // 候选提交过程名后立即弹签名（评审 UI P2-5：suppress 期评估被关，复位后异步补评
                // 一次——SSMS 提交即弹，否则要等下一键）
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() => { if (_alive) EvaluateParamHint(); }));
            }
        }

        private void CloseCompletion(string reason = "unspecified")
        {
            try { if (_completion != null && _completion.IsOpen) { _closeLog.Add(reason); if (_closeLog.Count > 60) _closeLog.RemoveRange(0, _closeLog.Count - 60); } } catch { }
            try { if (_completion != null) _completion.Close(); } catch { }
            try { if (_completionRetrigger != null) _completionRetrigger.Stop(); } catch { }
            NotifyAdvisor();   // 弹窗关了→AI 门重开（2026-10-26 用户裁定：非目录弹窗期都该 AI 补全）
        }

        private readonly List<string> _closeLog = new List<string>();   // 关窗原因流水（--plugpaneprobe 弹窗闪动取证，2026-10-25 用户二报）

        private System.Windows.Threading.DispatcherTimer _completionRetrigger;
        private System.Windows.Threading.DispatcherTimer _editDebounce;   // 打字防抖：弹窗关着时停顿 120ms 再评估补全

        /// <summary>目录/列异步就绪后的一次性重触发（400ms）：弹窗保持开、光标不动、无新键入时，
        /// 加载完成的候选自动并入（2026-10-24 用户实测"表名/列名从不出现"修复）。</summary>
        private void ScheduleCompletionRetrigger()
        {
            if (!_alive) return;
            if (_completionRetrigger == null)
            {
                _completionRetrigger = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                _completionRetrigger.Tick += (s, e) =>
                {
                    _completionRetrigger.Stop();
                    if (_alive && _completion != null && _completion.IsOpen && !_imeComposing && !IsExecuting)
                        EvaluateCompletion(force: true);
                };
            }
            _completionRetrigger.Stop();
            _completionRetrigger.Start();
        }

        // ── 参数信息（S4，2026-10-27 实施方案 §4——exec/函数调用位签名提示，独立于候选评估链）──

        private void EnsureParamHintPopup()
        {
            if (_paramHint != null) return;
            _paramHint = new SqlParamHintPopup();
            _paramHint.ApplyTheme();
        }

        /// <summary>参数信息评估（无防抖——词法本地+缓存窥视）。门序（§4.1）：IME 组合期冻结
        /// （不关不评，End 后复核）→ 总闸/suppress/执行中关 → **词法先行**（非 null 才碰目录）
        /// → 跨库门（≠当前库不弹不查）→ 目录 Ensure kick + Kind 门（FindCatalogObject 免拷贝）
        /// → Esc 会话重开键（纯值比较）→ 参数缓存三态（null=Prefetch+关 / 空=「（无参数）」 /
        /// 非空=构建显示）→ 同上下文幂等不重排。</summary>
        private void EvaluateParamHint()
        {
            if (!_alive) return;
            if (_imeComposing) { _pendingComposeCheck = true; return; }   // §0.10 冻结：不关不评
            if (_suppressCompletion || !_completionEnabled || IsExecuting) { CloseParamHint("param-gate"); return; }
            if (_editor == null) { CloseParamHint("no-editor"); return; }   // 空编辑器态（页签全关）
            try
            {
                var text = _editor.Text;
                int caret = _editor.CaretIndex;
                var ctx = SqlCompletionEngine.ClassifyParamHint(text, caret);
                if (ctx == null) { CloseParamHint("param-ctx-null"); return; }
                var snap = _state.Snapshot();
                string db = snap.Connected && !snap.ConnectionBroken ? snap.Database : null;
                if (string.IsNullOrEmpty(db)) { CloseParamHint("param-not-connected"); return; }
                if (!string.IsNullOrEmpty(ctx.DbPart) && !string.Equals(ctx.DbPart, db, StringComparison.OrdinalIgnoreCase))
                { CloseParamHint("param-cross-db"); return; }   // §1.3 跨库门：当前库同名对象弹错误签名比不弹更糟
                var ensure = _catalog.EnsureObjectsAsync(db);   // 目录 kick（评审架构 P1-3：从不触发候选的会话目录恒空=参数提示全程静默）
                ensure.ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted);
                var hit = _catalog.FindCatalogObject(db, ctx.Name);
                if (hit == null || !(hit.Kind == "proc" || hit.Kind == "func" || hit.Kind == "tvf"))
                { CloseParamHint("param-kind-miss"); return; }
                if (_paramHintClosedAt == ctx.NameStart) return;   // Esc 会话内不自动重开（§2.2 纯值比较——参数区内编辑不移动 NameStart，键不失效）
                var schema = !string.IsNullOrEmpty(ctx.Schema) ? ctx.Schema : hit.Schema;
                var metas = _catalog.TryGetParameters(db, schema, ctx.Name);
                if (metas == null)
                {
                    _catalog.PrefetchParameters(db, schema, ctx.Name);   // 懒拉；就绪后下次键入/Ctrl+Shift+Space 再弹（无「加载中」形态）
                    CloseParamHint("param-pending");
                    return;
                }
                if (_paramHint != null && _paramHint.IsOpen && _paramHintShownName == ctx.NameStart && _paramHintShownArg == ctx.ArgIndex)
                    return;   // 幂等：光标微动/同上下文重评不重排（防闪烁）
                var display = metas.Where(m => !m.IsReturn).ToList();
                var ret = metas.FirstOrDefault(m => m.IsReturn);
                var model = new SqlParamHintModel
                {
                    Name = (string.IsNullOrEmpty(schema) ? "" : schema + ".") + ctx.Name,
                    Params = display.Select(m => m.Name + (string.IsNullOrEmpty(m.Type) ? "" : " " + m.Type)
                        + (string.IsNullOrEmpty(m.Out) ? "" : " " + m.Out)).ToList(),
                    Current = display.Count == 0 ? -1 : Math.Max(0, Math.Min(ctx.ArgIndex, display.Count - 1)),
                    Meta = SqlCompletionEngine.KindZh(hit.Kind) + " · " + (string.IsNullOrEmpty(schema) ? hit.Schema : schema)
                        + " · " + display.Count + " 参数"
                        + (ctx.Mode == "call" && ret != null && !string.IsNullOrEmpty(ret.Type) ? " · → 返回 " + ret.Type : ""),
                };
                EnsureParamHintPopup();
                Rect rectP;
                try { rectP = ParamNameRect(text, ctx); }
                catch { CloseParamHint("param-no-rect"); return; }
                _paramHint.Show(_editor, rectP, model);
                _paramHintShownName = ctx.NameStart;
                _paramHintShownArg = ctx.ArgIndex;
            }
            catch { CloseParamHint("param-exception"); }
        }

        private void CloseParamHint(string reason = "unspecified")
        {
            try { if (_paramHint != null && _paramHint.IsOpen) { _closeLog.Add("param:" + reason); if (_closeLog.Count > 60) _closeLog.RemoveRange(0, _closeLog.Count - 60); } } catch { }
            try { if (_paramHint != null) _paramHint.Close(); } catch { }
            _paramHintShownName = -1;
            _paramHintShownArg = -1;
        }

        /// <summary>参数信息锚：名字词首字符矩形（WordStartRect 同款钳制——名字打字期间锚不动）。</summary>
        private Rect ParamNameRect(string text, SqlCompletionEngine.ParamHintContext ctx)
        {
            if (string.IsNullOrEmpty(text)) return new Rect(0, 0, 0, 0);
            int idx = Math.Max(0, Math.Min(ctx.NameStart, text.Length - 1));
            var m = VisualMetrics;
            if (m != null)
            {
                var b = m.VisualCharBox(idx);
                if (!b.IsEmpty) return new Rect(b.X, b.Y, 0, b.Height);
            }
            return _editor.GetRectFromCharacterIndex(idx);
        }

        // ── 编辑器悬停信息（F3，2026-11-07）：MapPointToOffset → FeedHover 状态机 → ShowHover ──

        /// <summary>鼠标点 → 字符偏移（-1=不在词/编辑区）。GetCharacterIndexFromPoint(snapToText:false)
        /// 对空隙会就近吸附——必须再做字符格矩形校验，否则空白处也触发悬停。</summary>
        internal int MapPointToOffset(Point p)
        {
            int idx = MapPointToOffset(_editor, p);
            if (idx >= 0) return idx;
            // 非词字符（SP001 的 *）落在检查区间内：悬停也要命中
            try
            {
                if (_editor == null) return -1;
                var text = _editor.Text ?? "";
                if (text.Length == 0) return -1;
                int raw;
                var m = VisualMetrics;
                if (m != null)
                {
                    bool inside;
                    raw = m.HitTest(p, out inside);
                    if (raw < 0 || raw >= text.Length || !inside) return -1;
                }
                else
                {
                    raw = _editor.GetCharacterIndexFromPoint(p, false);
                    if (raw < 0 || raw >= text.Length) return -1;
                    var box = Rect.Union(_editor.GetRectFromCharacterIndex(raw), _editor.GetRectFromCharacterIndex(raw, true));
                    if (box.IsEmpty || box.Width <= 0.5 || box.Height <= 0.5 || !box.Contains(p)) return -1;
                }
                return FindLintAt(raw) != null ? raw : -1;
            }
            catch { return -1; }
        }

        /// <summary>鼠标点 → 字符偏移（-1=不在词/编辑区）。视觉口径：文档有 \t 时交给
        /// SqlEditorMetrics.HitTest（原生 4em 制表位会让 \t 之后的列全部偏右）；无 \t 时
        /// 走原生矩形校验（对空隙会就近吸附——必须再做字符格包含判断）。</summary>
        private int MapPointToOffset(TextBox ed, Point p)
        {
            if (ed == null) return -1;
            var text = ed.Text ?? "";
            if (text.Length == 0) return -1;
            try
            {
                int idx;
                var m = _overlay != null && ReferenceEquals(ed, _editor) ? _overlay.Metrics : null;
                if (m != null)
                {
                    bool inside;
                    idx = m.HitTest(p, out inside);
                    if (idx < 0 || idx >= text.Length || !inside) return -1;
                }
                else
                {
                    idx = ed.GetCharacterIndexFromPoint(p, false);
                    if (idx < 0 || idx >= text.Length) return -1;
                    var box = Rect.Union(ed.GetRectFromCharacterIndex(idx), ed.GetRectFromCharacterIndex(idx, true));
                    if (!box.IsEmpty && box.Width > 0.5 && box.Height > 0.5 && !box.Contains(p)) return -1;
                }
                return SqlHoverModel.IsTokenChar(text[idx]) ? idx : -1;
            }
            catch { return -1; }
        }

        private void OnEditorMouseMove(object s, MouseEventArgs e)
        {
            if (!_alive || !_hoverInfo) return;
            if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed)
            { CloseHover("mouse-pressed"); return; }   // 拖选/按住不触发
            var ed = s as TextBox;
            if (ed == null) return;
            FeedHover(MapPointToOffset(ed, e.GetPosition(ed)));
        }

        // ── 自绘制表位：鼠标命中 / 上下键列位（2026-11-08 用户裁定「做自绘（SSMS 效果）」）──

        private SqlEditorMetrics VisualMetrics
        {
            get { return _overlay != null ? _overlay.Metrics : null; }
        }

        private bool EditorHasTabs(TextBox ed)
        {
            return ed != null && ReferenceEquals(ed, _editor) && _overlay != null && _overlay.Metrics.HasTabs;
        }

        private void OnEditorPreviewMouseDown(object s, MouseButtonEventArgs e)
        {
            var ed = s as TextBox;
            if (ed == null || e.ChangedButton != MouseButton.Left || !EditorHasTabs(ed)) return;
            ed.Focus();
            int idx = _overlay.Metrics.HitTest(e.GetPosition(ed), out _);
            _verticalGoalX = double.NaN;
            _verticalCaret = -1;
            if (e.ClickCount >= 3)
            {
                int line = _overlay.Metrics.LineOfOffset(idx);
                int ls = _overlay.Metrics.LineStart(line);
                int le = _overlay.Metrics.LineEnd(line);
                _editorSelectAnchor = ls;
                ed.Select(ls, le - ls);
                _editorSelecting = false;
                e.Handled = true;
                return;
            }
            if (e.ClickCount == 2)
            {
                SelectWordAt(ed, idx);
                _editorSelecting = false;
                e.Handled = true;
                return;
            }
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                int anchor;
                if (ed.SelectionLength > 0)
                {
                    int ss = ed.SelectionStart, se = ss + ed.SelectionLength;
                    anchor = idx <= ss ? se : ss;
                }
                else anchor = ed.CaretIndex;
                _editorSelectAnchor = anchor;
                _verticalCaret = idx;
                ed.Select(Math.Min(anchor, idx), Math.Abs(anchor - idx));
                _editorSelecting = false;
                e.Handled = true;
                return;
            }
            ed.Select(idx, 0);
            _editorSelectAnchor = idx;
            _verticalCaret = idx;
            _editorSelecting = true;
            try { ed.CaptureMouse(); } catch { }
            e.Handled = true;
        }

        private void OnEditorPreviewMouseMove(object s, MouseEventArgs e)
        {
            var ed = s as TextBox;
            if (ed == null || !_editorSelecting || !ReferenceEquals(ed, _editor)) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _editorSelecting = false; return; }
            if (_overlay == null) return;
            int idx = _overlay.Metrics.HitTest(e.GetPosition(ed), out _);
            int a = _editorSelectAnchor >= 0 ? _editorSelectAnchor : idx;
            _verticalCaret = idx;
            ed.Select(Math.Min(a, idx), Math.Abs(a - idx));
            e.Handled = true;
        }

        private void OnEditorPreviewMouseUp(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            var ed = s as TextBox;
            if (ed == null || !_editorSelecting) return;
            _editorSelecting = false;
            try { if (ed.IsMouseCaptured) ed.ReleaseMouseCapture(); } catch { }
        }

        private void SelectWordAt(TextBox ed, int idx)
        {
            string text = ed.Text ?? "";
            if (text.Length == 0) return;
            idx = Math.Max(0, Math.Min(idx, text.Length));
            int s = idx, e = idx;
            while (s > 0 && SqlHoverModel.IsTokenChar(text[s - 1])) s--;
            while (e < text.Length && SqlHoverModel.IsTokenChar(text[e])) e++;
            if (s == e) { ed.Select(idx, 0); _editorSelectAnchor = idx; _verticalCaret = idx; return; }
            _editorSelectAnchor = s;
            _verticalCaret = e;
            ed.Select(s, e - s);
        }

        private void OnEditorPreviewKeyDown(object s, KeyEventArgs e)
        {
            var ed = s as TextBox;
            if (ed == null || !EditorHasTabs(ed)) return;
            var mods = Keyboard.Modifiers;
            bool onlyShift = (mods & ~ModifierKeys.Shift) == ModifierKeys.None;
            if (onlyShift && (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.PageUp || e.Key == Key.PageDown))
            {
                MoveCaretVertical(ed, e.Key, (mods & ModifierKeys.Shift) != 0);
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Up && e.Key != Key.Down && e.Key != Key.PageUp && e.Key != Key.PageDown
                && e.Key != Key.LeftShift && e.Key != Key.RightShift
                && e.Key != Key.LeftCtrl && e.Key != Key.RightCtrl
                && e.Key != Key.LeftAlt && e.Key != Key.RightAlt)
            {
                _verticalGoalX = double.NaN;
                _verticalCaret = -1;
                _editorSelectAnchor = -1;
            }
        }

        /// <summary>上下键按**视觉列位**移动（原生按 4em 制表位算，\t 后会跳列）；连按保持
        /// 目标 X（_verticalGoalX 只在水平移动/鼠标/键入时清）。Shift 扩展按自记锚点走
        /// （WPF 选区不保存方向，原生 CaretIndex 恒在选区末端）。</summary>
        private void MoveCaretVertical(TextBox ed, Key key, bool extend)
        {
            var m = _overlay.Metrics;
            int caret = m.ClampOffset(extend && _verticalCaret >= 0 ? _verticalCaret : ed.CaretIndex);
            int line = m.LineOfOffset(caret);
            if (double.IsNaN(_verticalGoalX)) _verticalGoalX = m.VisualCaretRect(caret).X;
            int target = line;
            if (key == Key.Up) target = line - 1;
            else if (key == Key.Down) target = line + 1;
            else if (key == Key.PageUp) target = line - PageLineSpan(ed, m);
            else if (key == Key.PageDown) target = line + PageLineSpan(ed, m);
            if (target < 0) target = 0;
            if (target > m.LineCount - 1) target = m.LineCount - 1;
            int newCaret = target == line ? caret : m.OffsetAtVisualX(target, _verticalGoalX);
            if (extend)
            {
                if (_editorSelectAnchor < 0)
                {
                    if (ed.SelectionLength > 0)
                    {
                        int ss = ed.SelectionStart, se = ss + ed.SelectionLength;
                        _editorSelectAnchor = caret <= ss ? se : ss;
                    }
                    else _editorSelectAnchor = caret;
                }
                _verticalCaret = newCaret;
                int a = _editorSelectAnchor;
                ed.Select(Math.Min(a, newCaret), Math.Abs(a - newCaret));
            }
            else
            {
                _editorSelectAnchor = -1;
                _verticalCaret = -1;
                ed.Select(newCaret, 0);
            }
            try { ed.ScrollToLine(target); } catch { }
        }

        private static int PageLineSpan(TextBox ed, SqlEditorMetrics m)
        {
            int caret = m.ClampOffset(ed.CaretIndex);
            double h = m.VisualCaretRect(caret).Height;
            if (h <= 0) h = ed.FontSize * 1.4;
            int n = (int)Math.Floor(Math.Max(0, ed.ActualHeight) / Math.Max(1, h)) - 1;
            return Math.Max(1, n);
        }

        /// <summary>右键菜单打开前按视觉命中重定位光标（原生右键按 4em 制表位落点）；点在
        /// 已有选区内时保留选区（剪切/复制/引用语义）。</summary>
        private void AlignCaretToMouseForTabs(TextBox ed)
        {
            if (!EditorHasTabs(ed)) return;
            try
            {
                int idx = _overlay.Metrics.HitTest(Mouse.GetPosition(ed), out _);
                int ss = ed.SelectionStart, se = ss + ed.SelectionLength;
                if (ed.SelectionLength > 0 && idx >= ss && idx <= se) return;
                ed.Select(idx, 0);
                _verticalGoalX = double.NaN;
                _verticalCaret = -1;
                _editorSelectAnchor = -1;
            }
            catch { }
        }

        /// <summary>悬停喂入：词首归一化（同词移动不重置 450ms——逐字符重置=永不弹）；offset&lt;0=关。
        /// 门序：面板/设置闸 → IME → 其它弹窗开着（补全/参数信息）→ 词首。</summary>
        internal void FeedHover(int offset)
        {
            try
            {
                if (!_alive) return;
                if (!_hoverInfo || _editor == null || _imeComposing)
                { CloseHover("feed-gate"); return; }
                if ((_completion != null && _completion.IsOpen) || (_paramHint != null && _paramHint.IsOpen))
                { CloseHover("feed-popup-open"); return; }
                var text = _editor.Text ?? "";
                int start = -1, end = -1;
                bool token = offset >= 0 && SqlHoverModel.TryTokenAt(text, offset, out start, out end);
                if (!token)
                {
                    // 非词字符（SP001 的 *）落在检查区间内也要能悬停提示；
                    // 词间空隙/编辑区空白只起宽限关窗（通往卡片的路径常要跨几格空白）
                    var lf = offset >= 0 ? FindLintAt(offset) : null;
                    if (lf == null) { ScheduleHoverClose("feed-nonword"); return; }
                    start = lf.Start;
                    end = lf.Start + Math.Max(1, lf.Length);
                }
                if (start == _hoverShownOffset && _hoverPopup != null && _hoverPopup.IsOpen)
                {
                    // 回到原词（常见于从卡片移回词）：撤销宽限关窗，顺带取消别的词的未决换卡
                    CancelHoverClose();
                    try { if (_hoverTimer != null) _hoverTimer.Stop(); } catch { }
                    _hoverPendingOffset = -1;
                    return;
                }
                if (start == _hoverPendingOffset && _hoverTimer != null && _hoverTimer.IsEnabled) return;   // 同词移动：不重置延迟
                if (_hoverPopup != null && _hoverPopup.IsOpen)
                {
                    // 换词：旧卡先宽限保留（指针或正往卡片走），宽限到点只关旧卡；
                    // 450ms 悬停延迟仍照走，停在别词上会换成新卡
                    ScheduleHoverClose("feed-move-away");
                }
                _hoverPendingOffset = start;
                EnsureHoverTimer();
                _hoverTimer.Stop();
                _hoverTimer.Start();
            }
            catch { CloseHover("feed-exception"); }
        }

        // ── 悬停宽限关窗：指针从词元移向卡片时给 300ms 过渡，卡片 MouseEnter 即撤销 ──

        private bool HoverClosePending { get { return _hoverCloseTimer != null && _hoverCloseTimer.IsEnabled; } }

        private void EnsureHoverCloseTimer()
        {
            if (_hoverCloseTimer != null) return;
            _hoverCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoverCloseGraceMs) };
            _hoverCloseTimer.Tick += (s, e) =>
            {
                _hoverCloseTimer.Stop();
                if (_alive && !_hoverPointerInPopup) HideHoverPopup(_hoverCloseReason);
            };
        }

        private void ScheduleHoverClose(string reason)
        {
            if (_hoverPopup == null || !_hoverPopup.IsOpen) { CloseHover(reason); return; }
            if (_hoverPointerInPopup) return;   // 指针在卡片内：位置保持（防御——编辑器事件到不了这里）
            _hoverCloseReason = reason;
            EnsureHoverCloseTimer();
            _hoverCloseTimer.Stop();
            _hoverCloseTimer.Start();
        }

        private void CancelHoverClose()
        {
            try { if (_hoverCloseTimer != null) _hoverCloseTimer.Stop(); } catch { }
        }

        private void OnHoverPopupPointerEntered()
        {
            _hoverPointerInPopup = true;
            CancelHoverClose();
            // 指针停在卡片上=不再换词：撤掉别的词 450ms 未决卡
            try { if (_hoverTimer != null) _hoverTimer.Stop(); } catch { }
            _hoverPendingOffset = -1;
        }

        private void OnHoverPopupPointerLeft()
        {
            _hoverPointerInPopup = false;
            if (_hoverPopup != null && _hoverPopup.IsOpen) ScheduleHoverClose("popup-leave");
        }

        private void EnsureHoverTimer()
        {
            if (_hoverTimer != null) return;
            _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoverDelayMs) };
            _hoverTimer.Tick += (s, e) =>
            {
                _hoverTimer.Stop();
                if (_alive && _hoverPendingOffset >= 0) ShowHover(_hoverPendingOffset);
            };
        }

        private void EnsureHoverPopup()
        {
            if (_hoverPopup != null) return;
            _hoverPopup = new SqlHoverPopup();
            _hoverPopup.PointerEntered += (s, e) => OnHoverPopupPointerEntered();
            _hoverPopup.PointerLeft += (s, e) => OnHoverPopupPointerLeft();
            _hoverPopup.ApplyTheme();
        }

        /// <summary>悬停显示（延迟到点/探针直达）：模型纯函数 + 元数据缓存窥视（未就绪只显已有字段，
        /// 不显示加载中）；行数估算异步补行。</summary>
        internal void ShowHover(int offset)
        {
            if (!_alive || !_hoverInfo || _editor == null) return;
            if (_imeComposing) return;
            if ((_completion != null && _completion.IsOpen) || (_paramHint != null && _paramHint.IsOpen)) return;
            try
            {
                var text = _editor.Text ?? "";
                if (offset < 0 || offset >= text.Length) { CloseHover("show-gate"); return; }
                var card = BuildHoverCard(offset);
                if (card == null) { CloseHover("no-card"); return; }
                CancelHoverClose();   // 新卡上屏：旧的宽限关窗作废
                EnsureHoverPopup();
                Rect anchor;
                try { anchor = HoverAnchorRect(text, card); }
                catch { CloseHover("show-no-rect"); return; }
                int token = ++_hoverRefreshToken;
                _hoverPopup.Show(_editor, anchor, card);
                _hoverShownOffset = card.Start;
                _hoverPendingOffset = -1;
                _hoverAnchorCaret = _editor.CaretIndex;
                RequestHoverRowEstimate(card);
                ScheduleHoverMetadataRefresh(offset, card, token);
            }
            catch { CloseHover("show-exception"); }
        }

        /// <summary>卡片构建（模型纯函数 + 缓存窥视；不触网）。元数据缺失由预取回填后整卡重绘。</summary>
        private SqlHoverCard BuildHoverCard(int offset)
        {
            var text = _editor.Text ?? "";
            var snap = _state.Snapshot();
            string db = snap.Connected && !snap.ConnectionBroken ? snap.Database : null;
            List<CatalogObject> catalog = null;
            List<SqlForeignKeyMeta> fks = null;
            if (db != null)
            {
                var ensure = _catalog.EnsureObjectsAsync(db);
                ensure.ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted);
                catalog = _catalog.GetObjects(db);
                fks = _catalog.GetForeignKeys(db);
            }
            var scope = GetScopeCached(text, offset);
            return SqlHoverModel.Build(text, offset, scope, db, catalog,
                db != null ? (Func<string, string, string, List<string>>)((d, sch, tbl) =>
                {
                    if (string.IsNullOrEmpty(sch)) sch = _catalog.ResolveSchema(d, tbl);
                    return _catalog.TryGetColumns(d, sch, tbl);
                }) : null,
                db != null ? (Func<string, string, string, List<SqlColumnMeta>>)((d, sch, tbl) =>
                {
                    if (string.IsNullOrEmpty(sch)) sch = _catalog.ResolveSchema(d, tbl);
                    return _catalog.TryGetColumnMetas(d, sch, tbl);
                }) : null,
                db != null ? (Func<string, string, string, List<SqlParameterMeta>>)_catalog.TryGetParameters : null,
                fks,
                ActiveTabOrNull() != null ? ActiveTabOrNull().LintFindings : null);
        }

        /// <summary>首次悬停时列/参数/外键缓存常为空（只有补全预热过的表才有）：缺失即预取，
        /// 完成且同一张卡仍在屏上时按原偏移重绘（不移动弹窗、不误伤已换词/关窗场景）。</summary>
        private void ScheduleHoverMetadataRefresh(int offset, SqlHoverCard shown, int token)
        {
            var pending = StartHoverMetadataPrefetch(shown);
            if (pending == null) return;
            pending.ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion) return;
                try { Dispatcher.BeginInvoke(new Action(() => RefreshHoverCard(offset, shown, token))); }
                catch { }
            }, TaskScheduler.Default);
        }

        private Task StartHoverMetadataPrefetch(SqlHoverCard card)
        {
            if (card == null || string.IsNullOrEmpty(card.Db) || string.IsNullOrEmpty(card.Table)) return null;
            var schema = string.IsNullOrEmpty(card.Schema) ? "dbo" : card.Schema;
            var tasks = new List<Task>();
            bool routine = card.ObjectKind == "proc" || card.ObjectKind == "func";
            if (!routine && _catalog.TryGetColumnMetas(card.Db, schema, card.Table) == null)
                tasks.Add(_catalog.GetColumnsAsync(card.Db, schema, card.Table));
            if (routine || card.ObjectKind == "tvf")
            {
                if (_catalog.TryGetParameters(card.Db, schema, card.Table) == null)
                    tasks.Add(_catalog.GetParametersAsync(card.Db, schema, card.Table));
            }
            if (card.Kind == "table" || card.Kind == "alias")
            {
                bool ignored;
                if (!_catalog.IsForeignKeysReady(card.Db, out ignored))
                    tasks.Add(_catalog.EnsureForeignKeysAsync(card.Db));
            }
            return tasks.Count == 0 ? null : Task.WhenAll(tasks);
        }

        private void RefreshHoverCard(int offset, SqlHoverCard shown, int token)
        {
            if (!_alive || token != _hoverRefreshToken) return;
            if (_hoverPopup == null || !_hoverPopup.IsOpen) return;
            if (HoverClosePending) return;   // 指针已移开：别在宽限期重排到光标外
            if (!ReferenceEquals(_hoverPopup.GuiTestCard, shown)) return;
            if (_editor == null || _hoverShownOffset != shown.Start) return;
            var text = _editor.Text ?? "";
            int start, end;
            if (!SqlHoverModel.TryTokenAt(text, offset, out start, out end) || start != shown.Start) return;
            var card = BuildHoverCard(offset);
            if (card == null) return;
            _hoverPopup.SetCard(card);
            RequestHoverRowEstimate(card);
        }

        /// <summary>行数估算（表/别名卡）：TTL 内同步插行，未命中异步拉（3s 超时；失败静默）。</summary>
        private void RequestHoverRowEstimate(SqlHoverCard card)
        {
            if (card == null || card.Db == null || string.IsNullOrEmpty(card.Table)) return;
            if (card.Kind != "table" && card.Kind != "alias") return;
            var schema = string.IsNullOrEmpty(card.Schema) ? "dbo" : card.Schema;
            var peek = _catalog.TryGetRowEstimate(card.Db, schema, card.Table);
            if (peek.HasValue) { AddHoverRowLine(card, peek.Value); return; }
            var _ = LoadHoverRowEstimateAsync(card, schema);
        }

        private async Task LoadHoverRowEstimateAsync(SqlHoverCard card, string schema)
        {
            try
            {
                var n = await _catalog.GetRowEstimateAsync(card.Db, schema, card.Table).ConfigureAwait(true);
                if (!n.HasValue || !_alive || _hoverPopup == null || !_hoverPopup.IsOpen) return;
                if (!ReferenceEquals(_hoverPopup.GuiTestCard, card)) return;   // 卡片已换代
                AddHoverRowLine(card, n.Value);
            }
            catch { }
        }

        private void AddHoverRowLine(SqlHoverCard card, long n)
        {
            if (card == null) return;
            var value = "~" + n.ToString("N0", CultureInfo.InvariantCulture);
            if (!card.Lines.Exists(l => l != null && l.StartsWith("行数估算", StringComparison.Ordinal)))
            {
                int at = card.Lines.FindIndex(l => l != null && l.StartsWith("列数", StringComparison.Ordinal));
                if (at >= 0) card.Lines.Insert(at + 1, "行数估算 : " + value);   // 规模信息紧随列数（别被列清单埋到底部）
                else card.Lines.Add("行数估算 : " + value);
                var row = new SqlHoverRow { Kind = SqlHoverRowKind.Field, Label = "行数估算", Value = value };
                int rowAt = card.Rows.FindIndex(r => r != null && r.Kind == SqlHoverRowKind.Field
                    && string.Equals(r.Label, "列数", StringComparison.Ordinal));
                if (rowAt >= 0) card.Rows.Insert(rowAt + 1, row);
                else card.Rows.Add(row);
            }
            if (_hoverPopup != null && _hoverPopup.IsOpen && !HoverClosePending
                && ReferenceEquals(_hoverPopup.GuiTestCard, card))
                _hoverPopup.SetCard(card);   // 固定高度上限内顶边不跳动
        }

        /// <summary>弹窗锚：命中词整词矩形（首/尾字符边线并集）；排版未完成抛异常由调用方关。
        /// 视觉口径：含 \t 的行用 SqlEditorMetrics（原生制表位 4em 会算宽）。</summary>
        private Rect HoverAnchorRect(string text, SqlHoverCard card)
        {
            if (string.IsNullOrEmpty(text)) return new Rect(0, 0, 0, 0);
            int s = Math.Max(0, Math.Min(card.Start, text.Length - 1));
            int e = Math.Max(s, Math.Min(card.End - 1, text.Length - 1));
            var m = VisualMetrics;
            if (m != null)
            {
                var a = m.VisualCharBox(s);
                var b = m.VisualCharBox(e);
                if (!a.IsEmpty && !b.IsEmpty)
                {
                    double vleft = Math.Min(a.Left, b.Left);
                    double vright = Math.Max(a.Right, b.Right);
                    if (vright - vleft < 1) vright = vleft + 1;
                    double vtop = a.Height > 0 ? a.Top : b.Top;
                    double vh = a.Height > 0 ? a.Height : b.Height;
                    if (vh <= 0) vh = _editor.FontSize * 1.4;
                    return new Rect(vleft, vtop, vright - vleft, vh);
                }
            }
            var rs = _editor.GetRectFromCharacterIndex(s);
            var re = _editor.GetRectFromCharacterIndex(e, true);
            double left = Math.Min(rs.Left, re.Left);
            double right = Math.Max(rs.Right, re.Right);
            if (right - left < 1) right = left + 1;
            double top = rs.Height > 0 ? rs.Top : re.Top;
            double h = rs.Height > 0 ? rs.Height : re.Height;
            if (h <= 0) h = _editor.FontSize * 1.4;
            return new Rect(left, top, right - left, h);
        }

        private void OnCaretMovedForHover()
        {
            if (_hoverPopup == null || !_hoverPopup.IsOpen) return;
            if (_editor == null) { CloseHover("caret-no-editor"); return; }
            if (Math.Abs(_editor.CaretIndex - _hoverAnchorCaret) > 1) CloseHover("caret-moved");
        }

        private void CloseHover(string reason = "unspecified")
        {
            CancelHoverClose();
            try { if (_hoverTimer != null) _hoverTimer.Stop(); } catch { }
            _hoverPendingOffset = -1;
            HideHoverPopup(reason);
        }

        /// <summary>只收弹窗（保留 450ms 未决换词）：宽限到点走这里——旧卡关、新词卡随后到点照开。</summary>
        private void HideHoverPopup(string reason)
        {
            _hoverRefreshToken++;   // 预取回填序号失效：关窗后迟到的元数据不得再重绘
            _hoverShownOffset = -1;
            _hoverAnchorCaret = -1;
            _hoverPointerInPopup = false;
            try
            {
                if (_hoverPopup != null && _hoverPopup.IsOpen)
                {
                    _closeLog.Add("hover:" + reason);
                    if (_closeLog.Count > 60) _closeLog.RemoveRange(0, _closeLog.Count - 60);
                }
            }
            catch { }
            try { if (_hoverPopup != null) _hoverPopup.Close(); } catch { }
        }

        // ── AI 行内建议（C4）──

        /// <summary>跟随会话的自动降级提示文案（无降级返回 null——设置卡提示行用）。</summary>
        internal static string GhostFallbackHint(List<LlmModelInfo> models)
        {
            if (models == null || models.Count == 0) return null;
            var resolved = SqlGhostAdvisor.ResolveGhostModel(new SqlPaneSettings(), models);   // 跟随会话态（无专用模型）
            if (!resolved.FallbackApplied) return null;
            var fb = models.FirstOrDefault(x => string.Equals(x.Id, resolved.Key, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.ModelId ?? "", resolved.Variant ?? "", StringComparison.OrdinalIgnoreCase));
            var name = fb != null ? (fb.Name ?? fb.Id) : resolved.Key;
            return "⚠ 当前会话模型禁不了思考——AI 续写已自动降级用「" + name + "」；要固定请在下方选模型";
        }

        /// <summary>AI 增强懒创建（F7）：关闭或无宿主通道=不实例化（零请求）。老宿主
        /// TypeLoadException 一律降级（同 SqlPlugin.TryProbeLlm 的 JIT 隔离口径）。</summary>
        private void EnsureAdvisor()
        {
            if (!_aiSuggestionsOn || _advisor != null) return;
            try
            {
                if (SqlWorkbench.LlmChannel == null) return;
                var a = new SqlGhostAdvisor();
                a.GhostChanged += OnGhostChanged;
                _advisor = a;
            }
            catch (TypeLoadException) { }
            catch (Exception) { }
        }

        private void DisposeAdvisor()
        {
            var a = _advisor;
            _advisor = null;
            if (a != null)
            {
                try { a.GhostChanged -= OnGhostChanged; } catch { }
                try { a.Dispose(); } catch { }
            }
            _ghostText = "";
            _ghostAnchorCaret = -1;
            if (_overlay != null) _overlay.ClearGhost();
        }

        /// <summary>设置弹窗 AI 行内续写开关：开=懒创建 advisor；关=销毁并清幽灵。</summary>
        private void SetAiSuggestions(bool on)
        {
            bool was = _aiSuggestionsOn;
            _aiSuggestionsOn = on;
            SaveFeatureSettings();
            if (was == on) return;
            if (on) EnsureAdvisor();
            else DisposeAdvisor();
            NotifyAdvisor();
        }

        private void SetAiModel(string key, string variant)
        {
            _ghostModelKey = key;
            _ghostModelVariant = variant;
            SaveFeatureSettings();
            NotifyAdvisor();
        }

        private void SetAiThinking(bool on)
        {
            _ghostDisableThinking = on;
            SaveFeatureSettings();
        }

        /// <summary>设置弹窗 AI 卡数据（宿主契约类型只在本隔离方法体内出现）。</summary>
        private SqlAiSettingsCard BuildAiSettingsCard()
        {
            var card = new SqlAiSettingsCard
            {
                Enabled = _aiSuggestionsOn,
                Available = SqlWorkbench.LlmReady,
                ModelKey = _ghostModelKey,
                ModelVariant = _ghostModelVariant,
                DisableThinking = _ghostDisableThinking,
                Models = new List<SqlAiModelChoice>(),
                EnabledChanged = SetAiSuggestions,
                ModelChanged = SetAiModel,
                ThinkingChanged = SetAiThinking,
            };
            try
            {
                if (SqlWorkbench.LlmChannel != null)
                {
                    var models = SqlGhostAdvisor.ListModelsSafe();
                    if (models != null)
                    {
                        foreach (var m in models)
                        {
                            if (m == null || string.IsNullOrEmpty(m.Id)) continue;
                            card.Models.Add(new SqlAiModelChoice
                            {
                                Label = string.IsNullOrEmpty(m.Name) ? m.Id : m.Name,
                                Key = m.Id,
                                Variant = m.ModelId,
                            });
                        }
                        card.FallbackHint = GhostFallbackHint(models);
                    }
                }
            }
            catch (TypeLoadException) { }
            catch (Exception) { }
            return card;
        }

        private void NotifyAdvisor()
        {
            if (_suppressCompletion) return;   // 接受路径隔离（审核②）：Tab/→ 中途的 TextChanged 不进 Notify——防穿过续显/预取逻辑双发
            if (SnippetStopFullySelected) return;   // 片段停靠位全选期不触发 AI 续写（F5）
            if (_advisor == null)
            {
                // 懒创建兜底：面板构造时通道未就绪、后来宿主配好模型的场景（零请求仍成立）
                if (_aiSuggestionsOn && SqlWorkbench.LlmReady) EnsureAdvisor();
                if (_advisor == null) return;   // 首页签激活前 TextChanged 兜底
            }
            if (_editor == null) return;
            bool paneVisible = IsVisible && _hostActivated;
            bool channelReady = SqlWorkbench.LlmReady;
            _advisor.Notify(_editor.Text, _editor.CaretIndex,
                aiEnabled: _aiSuggestionsOn,
                channelReady: channelReady,
                imeComposing: _imeComposing,
                popupOpen: _completion != null && _completion.IsOpen && _completion.HasCatalogItems,   // 目录真名弹窗才拦 AI（关键字弹窗不拦——2026-10-26 用户裁定）
                executing: IsExecuting,
                paneVisible: paneVisible);
        }

        /// <summary>AI 触发门状态标签（纯静态可单测，2026-10-26 用户需求：连接栏显示触发信息）：
        /// 返回 null=无门拦路（待命，Fire 周期会覆盖为请求中/结果态）。</summary>
        internal static string AiGateLabel(bool aiOn, bool channelReady, bool imeComposing, bool executing, bool paneVisible)
        {
            if (!aiOn) return "AI:已关";
            if (!channelReady) return "AI:通道未就绪";
            if (imeComposing) return "AI:输入法中";
            if (executing) return "AI:执行中";
            if (!paneVisible) return "AI:页签不可见";
            return null;
        }

        private void OnGhostChanged(string ghost)
        {
            if (!_alive) return;
            if (string.IsNullOrEmpty(ghost))
            {
                _ghostText = "";
                _ghostAnchorCaret = -1;
                if (_overlay != null) _overlay.ClearGhost();
                return;
            }
            _ghostText = ghost;
            _ghostAnchorCaret = _editor.CaretIndex;   // 锚定当前光标（续显判定用，P0-A 审核①）
            if (_overlay != null) _overlay.ShowGhost(ghost, _editor.CaretIndex);
        }

        private void ClearGhost()
        {
            _ghostText = "";
            _ghostAnchorCaret = -1;
            if (_overlay != null) _overlay.ClearGhost();
            _advisor?.Cancel();
        }

        /// <summary>接受幽灵文本（full=null 整段收；chunk+rest=逐词收，剩余重锚新光标）。单 undo 单元。</summary>
        private void AcceptGhost(string full, string rest = null)
        {
            try
            {
                int len = (rest == null ? full : full).Length;
                if (len == 0) return;
                _suppressCompletion = true;
                _editor.BeginChange();
                _editor.SelectedText = "";   // 幽灵期一般无选区（Right 守卫已排），防御性清
                int caret = _editor.CaretIndex;
                _editor.Select(caret, 0);
                _editor.SelectedText = full;
                _editor.EndChange();
                _editor.CaretIndex = caret + full.Length;
                if (rest != null)
                {
                    _ghostText = rest;
                    _ghostAnchorCaret = _editor.CaretIndex;   // 重锚（词收）
                    if (_overlay != null) _overlay.ShowGhost(rest, _editor.CaretIndex);
                    _advisor?.OnGhostReanchored(rest, _editor.Text, _editor.CaretIndex);   // 停防抖+同步续显快照（P0-A/P1-A 审核③）
                }
                else
                {
                    _ghostText = "";
                    _ghostAnchorCaret = -1;
                    if (_overlay != null) _overlay.ClearGhost();
                    _advisor?.Cancel();
                }
            }
            catch { }
            finally
            {
                _suppressCompletion = false;
                // P1-A 接受后预取下一跳：整段收或词收耗尽（rest 空）时立即预发（跳过冷却，
                // 仍走全门评估）。对标 Copilot speculative——接受时下一句已在路上。
                if (_alive && _ghostText.Length == 0 && _advisor != null)
                    _advisor.NotifyNextAfterAccept(_editor.Text, _editor.CaretIndex,
                        _aiSuggestionsOn, SqlWorkbench.LlmReady, _imeComposing,
                        _completion != null && _completion.IsOpen && _completion.HasCatalogItems,
                        IsExecuting, IsVisible && _hostActivated);
            }
        }

        // ── 连接（弹窗/树/路径栏发起；2026-10-29 每页签独立连接）──
        // 树「连接」=**浏览连接**（_browse，独立于查询页签）；路径栏下拉/弹窗=连接**活动页签**。

        /// <summary>打开连接弹窗（edit=null 新建）。保存后：browse=true 连浏览连接（树入口），
        /// false 连活动页签（路径栏入口）。</summary>
        private void OpenConnectionDialog(SqlProfile edit, bool browse = false)
        {
            try
            {
                var dlg = new SqlConnectionDialog(edit) { Owner = Application.Current != null ? Application.Current.MainWindow : null };
                if (dlg.ShowDialog() == true && dlg.Result != null)
                {
                    SaveProfile(dlg.Result);
                    var _ = browse ? ConnectBrowseAsync(dlg.Result, dlg.PlainPassword) : ConnectWithPassword(dlg.Result, dlg.PlainPassword);
                }
            }
            catch (Exception ex)
            {
                FlashStatus("连接设置失败：" + ex.Message);
            }
        }

        /// <summary>树的「连接」：建/复用**浏览连接**（Windows 认证免密；密文可解用密文；否则补密码弹窗）。</summary>
        private void ConnectProfile(SqlProfile profile)
        {
            if (profile == null) return;
            string plain = null;
            if (!profile.IntegratedAuth)
            {
                plain = GetCachedPassword(profile.Server, profile.User, false);
                if (plain == null && profile.HasPassword) plain = SqlProfileStore.UnprotectPassword(profile.PwdCipher, profile.Salt);
                if (plain == null) { OpenConnectionDialog(profile, browse: true); return; }
            }
            var _ = ConnectBrowseAsync(profile, plain);
        }

        /// <summary>路径栏下拉选档案：连接**活动页签**（内存密码→DPAPI 密文→缺密码转弹窗）。
        /// 与树的 ConnectProfile（浏览连接）互不影响。</summary>
        private void ConnectTabProfile(SqlProfile profile)
        {
            if (profile == null) return;
            string plain = null;
            if (!profile.IntegratedAuth)
            {
                plain = GetCachedPassword(profile.Server, profile.User, false);
                if (plain == null && profile.HasPassword) plain = SqlProfileStore.UnprotectPassword(profile.PwdCipher, profile.Salt);
                if (plain == null) { OpenConnectionDialog(profile); return; }
            }
            var _ = ConnectWithPassword(profile, plain);
        }

        /// <summary>浏览连接（左树专用）：档案键建/复用；失败即撤下（不留半死连接，下次右键重来）。
        /// 与页签连接互不影响——树断开不动页签，页签重连不动树。</summary>
        private async System.Threading.Tasks.Task ConnectBrowseAsync(SqlProfile profile, string password)
        {
            if (profile == null) return;
            if (_connecting) { FlashStatus("正在连接，请稍候…"); return; }
            _connecting = true;
            try
            {
                var key = ProfileKey(profile);
                SqlPaneState st;
                if (!_browse.TryGetValue(key, out st) || st == null)
                {
                    st = new SqlPaneState();
                    st.SetPanelOpen(true);
                    _browse[key] = st;
                }
                var snap = st.Snapshot();
                if (snap.Connected && !snap.ConnectionBroken && SqlPaneState.MatchesProfile(snap, profile))
                {
                    FlashStatus("浏览连接已在线: " + key);
                    return;
                }
                if (snap.Busy) { FlashStatus("该浏览连接正在查询——请稍候再重连"); return; }
                var res = await st.ConnectAsync(new SqlConnectRequest
                {
                    Server = profile.Server,
                    Database = profile.Database,
                    IntegratedAuth = profile.IntegratedAuth,
                    User = profile.User,
                    Password = password,
                    ProfileName = profile.Name,
                }, CancellationToken.None);
                if (!_alive) return;
                if (!res.Ok)
                {
                    _browse.Remove(key);
                    try { st.Reset(); } catch { }
                    var d0 = Application.Current != null ? Application.Current.Dispatcher : null;
                    if (d0 != null) d0.BeginInvoke(new Action(() =>
                    {
                        if (!_alive) return;
                        FlashStatus("连接失败：" + SqlBatchResult.FirstLine(res.Error ?? "", 100));
                        try { _tree.Refresh(); } catch { }
                    }));
                    return;
                }
                CachePassword(profile.Server, profile.User, profile.IntegratedAuth, password);
                st.Catalog.InvalidateAll();
                var d = Application.Current != null ? Application.Current.Dispatcher : null;
                if (d != null) d.BeginInvoke(new Action(() =>
                {
                    if (!_alive) return;
                    try { _tree.Refresh(); } catch { }
                    FlashStatus("浏览连接已建立: " + key);
                }));
            }
            finally { _connecting = false; }
        }

        /// <summary>路径栏下拉/弹窗（路径栏入口）：连接**活动页签自己的会话**（mssql 每页签独立
        /// 连接）。已同目标且健康=不重连（保 #temp/SET）；断线=原实例重连。</summary>
        private async System.Threading.Tasks.Task ConnectWithPassword(SqlProfile profile, string password)
        {
            if (profile == null) return;
            if (_connecting) { FlashStatus("正在连接，请稍候…"); return; }
            var tab = ActiveTabOrNull();
            if (tab == null) return;
            if (tab.Executing || tab.Session.Snapshot().Busy) { FlashStatus("执行中，请先取消"); return; }
            _connecting = true;
            try
            {
                var st = tab.Session;
                if (st == null) { st = new SqlPaneState(); st.SetPanelOpen(true); SetTabSession(tab, st); }
                var cur = st.Snapshot();
                if (cur.Connected && !cur.ConnectionBroken && SqlPaneState.MatchesProfile(cur, profile))
                {
                    CachePassword(profile.Server, profile.User, profile.IntegratedAuth, password);
                    tab.Target = TargetOf(cur);
                    tab.AutoConnectTried = true;
                    FlashStatus("已是当前连接: " + ProfileKey(profile));
                    return;
                }
                var res = await st.ConnectAsync(new SqlConnectRequest
                {
                    Server = profile.Server,
                    Database = profile.Database,
                    IntegratedAuth = profile.IntegratedAuth,
                    User = profile.User,
                    Password = password,
                    ProfileName = profile.Name,
                }, CancellationToken.None);
                if (!_alive) return;
                if (!res.Ok)
                {
                    if (!string.IsNullOrEmpty(res.Error)) ShowResult(SqlBatchResult.Fail(res.Error), null);
                    FlashStatus("连接失败");
                    return;
                }
                CachePassword(profile.Server, profile.User, profile.IntegratedAuth, password);
                st.Catalog.InvalidateAll();
                tab.Target = TargetOf(st.Snapshot());
                tab.AutoConnectTried = true;
                AutoConnectMatchingTabs(profile, password);   // 重启恢复页签：同档案目标自动重连
                if (ReferenceEquals(tab, ActiveTabOrNull())) { RenderStatus(st.Snapshot()); RenderTabResults(tab); }
                RefreshTabHeaders();
                PublishTabs();
            }
            finally
            {
                _connecting = false;
                var d = Application.Current != null ? Application.Current.Dispatcher : null;
                if (d != null) d.BeginInvoke(new Action(() => { if (_alive) RenderStatus(_state.Snapshot()); }));
            }
        }

        private void SaveProfile(SqlProfile profile)
        {
            try
            {
                var profiles = SqlProfileStore.Default.Load();
                profiles.RemoveAll(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
                profiles.Add(profile);
                SqlProfileStore.Default.Save(profiles);
                _connProfilesDirty = true;   // 连接菜单下次打开重读档案
            }
            catch (Exception ex)
            {
                FlashStatus("档案保存失败：" + ex.Message);
            }
        }

        /// <summary>树双击表 → 编辑器放 SELECT TOP 100：编辑器非空=追加（不打扰已有内容），
        /// 空=直接填入；面板路径不触发 AI 蓝条。程序性写：关弹窗+跳过补全触发（审核 R1#15）。</summary>
        private void InsertQueryText(string sql)
        {
            if (ActiveTabOrNull() == null) { AddTab(sql); FocusEditor(); return; }   // 页签全关=先开一张再填
            CloseCompletion();
            _suppressCompletion = true;
            try
            {
                if (string.IsNullOrEmpty(_editor.Text)) _editor.Text = sql;
                else
                {
                    var sep = _editor.Text.EndsWith("\n", StringComparison.Ordinal) ? "" : "\n";
                    _editor.AppendText(sep + sql + "\n");
                }
                _editor.CaretIndex = _editor.Text.Length;
                _editor.ScrollToEnd();
                PushEditorState();
            }
            finally { _suppressCompletion = false; }
            FocusEditor();
        }

        // ── 查看定义（2026-10-28 方案 §3/§4：编辑器 F12/右键 + 树右键双入口，新页签开定义）──

        /// <summary>取定义进行中防抖（重复触发忽略；finally 复位防一次异常永久哑死）。</summary>
        private bool _defOpening;

        /// <summary>编辑器入口公共路径（F12 与右键菜单项共用）：插入符处解析对象引用——不可解析
        /// 静默（F12 零副作用语义）；跨库引用（db 段≠当前库，OrdinalIgnoreCase）FlashStatus 指路
        /// 左侧树（方案 §0.5，对齐参数提示跨库闸口径）；否则后台取定义开新页签。返回 true=已发起
        /// 取数（探针断言用）。</summary>
        internal bool TryViewDefinitionAtCaret()
        {
            if (_editor == null || _defOpening) return false;
            var r = SqlCompletionEngine.ResolveObjectReferenceAt(_editor.Text, _editor.CaretIndex);
            if (r == null) return false;
            var snap = _state.Snapshot();
            if (!string.IsNullOrEmpty(r.Db) && !string.Equals(r.Db, snap.Database ?? "", StringComparison.OrdinalIgnoreCase))
            {
                FlashStatus("跨库定义请从左侧树「" + r.Db + "」库下右键该对象查看");
                return false;
            }
            OpenDefinitionAsync(_state, r.Db, r.Schema, r.Name, null);
            return true;
        }

        /// <summary>树右键入口（ViewDefinitionRequested 接线）与编辑器入口共用的取数主干：
        /// 快照→后台 SqlDefinitionService（runner 传 NoCellClamp 不削格+目录行预算+15s——
        /// 评审 P0-1：默认 2000 格帽会把长定义在源头削残；2026-10-29：宽帽 64KB 仍是削，
        /// 135K 存储过程进编辑器只剩前半，整值面一律 NoCellClamp）→ 成功 Dispatcher 回 UI 开页签
        /// （绑定取数会话 st）；失败 FlashStatus（Error 恒带文案）。_alive 防护+try/finally 防抖复位
        /// （评审 P1-2：async void 未捕获异常=进程崩溃、防抖卡死）。</summary>
        private async void OpenDefinitionAsync(SqlPaneState st, string db, string schema, string name, string kindHint)
        {
            if (_defOpening || !_alive) return;
            _defOpening = true;
            try
            {
                var snap = st.Snapshot();
                var r = await Task.Run(() => SqlDefinitionService.Open(
                    snap, db, schema, name, kindHint,
                    (sql, pars) => st.QueryAsync(sql, 15, SqlCatalogCache.CatalogMaxRows, pars, SqlPaneState.NoCellClamp)
                                    .GetAwaiter().GetResult(),
                    (d, n) => st.Catalog.ResolveSchema(d, n)));
                if (!_alive) return;
                if (r.Status == null && r.Error == null)
                {
                    // 新页签自有连接（每页签独立）：目标=定义来源会话的连接身份，页签按凭据链自动连
                    var target = TargetOf(st.Snapshot());
                    Dispatcher.BeginInvoke(new Action(() => { if (_alive) AddTab(r.Text, r.Title, target); }));
                }
                else
                    FlashStatus(r.Error);
            }
            catch (Exception ex)
            {
                if (_alive) FlashStatus("查看定义失败：" + ex.Message);
            }
            finally { _defOpening = false; }
        }

        // ── 编辑器与状态同步（UI 线程写快照，工具线程只读快照）──

        private void PushEditorState()
        {
            if (_editor == null) return;
            try { _state.SetEditor(_editor.Text, _editor.SelectionStart, _editor.SelectionLength); } catch { }
        }

        private void FlashStatus(string msg)
        {
            // 2026-11-06 用户裁定：命令栏结果区钮之后不显示任何信息——瞬态提示统一落常驻状态条。
            _statusBar.SetStatusText(msg);
        }

        private DispatcherTimer _assistStatusTimer;
        private string _assistStatusPrior;
        private string _assistStatusShown;

        /// <summary>F4/F5/F6 结果反馈：常驻状态条瞬态文案（2.4s 后恢复原文本——不吞执行
        /// 耗时行；连续瞬态不把上一条瞬态当"原文本"）。</summary>
        private void FlashTransientStatus(string msg)
        {
            if (_statusBar == null) return;
            string prior = _statusBar.StatusText;
            if (_assistStatusTimer != null && _assistStatusTimer.IsEnabled && _assistStatusShown != null)
                prior = _assistStatusPrior;
            _assistStatusPrior = prior;
            _assistStatusShown = msg;
            _statusBar.SetStatusText(msg);
            if (_assistStatusTimer == null)
            {
                _assistStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2400) };
                _assistStatusTimer.Tick += (s, e) =>
                {
                    _assistStatusTimer.Stop();
                    if (_assistStatusShown != null && _statusBar.StatusText == _assistStatusShown)
                        _statusBar.SetStatusText(_assistStatusPrior ?? "");
                    _assistStatusShown = null;
                };
            }
            _assistStatusTimer.Stop();
            _assistStatusTimer.Start();
        }

        /// <summary>执行收尾状态（完成 Xms/失败/已取消）落常驻状态条（2026-11-03 用户裁定从命令栏
        /// 迁来；2026-11-05 状态条提为右列固定行——结果区隐藏也常驻，命令栏退路退役），并按页签
        /// 记忆（切走再切回恢复各自的）。调用点均在 F5/计划收尾的 active 守卫内=写活动页签。</summary>
        private void ShowExecStatus(string msg)
        {
            var t = ActiveTabOrNull();
            if (t != null) t.ResultStatus = msg;
            _statusBar.SetStatusText(msg);
        }

        // ── 编辑器剪贴板命令（2026-10-25 用户实录"剪切无效"）：TextBox 内建 Cut/Copy/Paste
        // 对剪贴板单次尝试，被占即静默失败（文本不清/内容不进剪贴板）——全部换 SqlClip 退避
        // 重试；编辑姿势同 auto-pair/工具写回（SelectedText 赋值=单次编辑事务单 undo 单元）。──

        internal void CutSelectionWithRetry()
        {
            if (_editor.SelectionLength == 0) return;
            if (!SqlClip.SetText(_editor.SelectedText)) { FlashStatus("剪贴板被占用，剪切失败——请重试"); return; }
            _editor.SelectedText = "";
        }

        internal void CopySelectionWithRetry()
        {
            if (_editor.SelectionLength == 0) return;
            if (!SqlClip.SetText(_editor.SelectedText)) FlashStatus("剪贴板被占用，复制失败——请重试");
        }

        internal void PasteWithRetry()
        {
            var text = SqlClip.GetText();
            if (string.IsNullOrEmpty(text)) { FlashStatus("剪贴板没有文本。"); return; }
            InsertPastedText(text);
        }

        /// <summary>粘贴落字：有选区=替换、无选区=光标处插入；写完光标收在插入内容末尾、
        /// 不保留整段选中（2026-11-05 用户裁定「粘贴后不要选中粘贴的内容」）。插入长度按
        /// 编辑前后文本长度差反推——TextBox 会把 LF 归一成 CRLF，不能拿源串长度算。</summary>
        internal void InsertPastedText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            int start = _editor.SelectionStart;
            int replaced = _editor.SelectionLength;
            int before = _editor.Text.Length;
            _editor.SelectedText = text;
            int inserted = _editor.Text.Length - (before - replaced);
            _editor.Select(start + inserted, 0);
        }

        /// <summary>右键菜单项（显式 Click——不用 ApplicationCommands：其 CanExecute 开菜单即
        /// 探测剪贴板，被占时菜单卡顿=用户实录"右键菜单反应缓慢"根因）。</summary>
        private static MenuItem MkEditorMenuItem(string header, string gesture, Action onClick)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture };
            mi.Click += (s, e) => onClick();
            return mi;
        }

        // ── 左树浏览连接 + 事件接线（2026-10-29 用户裁定：左树连接=独立浏览连接，
        //    与查询页签互不影响；新建查询=新页签自动连接该目标）──

        private SqlPaneState GetBrowseSession(SqlProfile p)
        {
            if (p == null) return null;
            SqlPaneState st;
            return _browse.TryGetValue(ProfileKey(p), out st) ? st : null;
        }

        /// <summary>左树事件接线：弹窗/连接由面板承担（树入口=浏览连接）；对象双击/菜单=新页签
        /// 或追加文本；档案在线态与懒加载会话都走浏览连接表。</summary>
        private void WireTreeEvents()
        {
            _tree.AddConnectionRequested += () => OpenConnectionDialog(null, browse: true);
            _tree.ProfilesChanged += () => { _connProfilesDirty = true; };   // 连接菜单开时重读档案
            // 数据面板内两枚跨面板入口（2026-10-31 二次裁定）：头行 folder-open=打开脚本、
            // 底部页脚=设置菜单。重建树后也必须重接（事件挂在旧实例上）。
            _tree.OpenScriptRequested += OpenScriptDialog;
            _tree.SettingsRequested += OpenSettingsDialog;
            _tree.EditProfileRequested += p => OpenConnectionDialog(p, browse: true);
            _tree.ConnectProfileRequested += ConnectProfile;
            _tree.DisconnectProfileRequested += DisconnectProfile;
            _tree.QueryTextRequested += OnTreeQueryRequested;
            _tree.ViewDefinitionRequested += r => OpenDefinitionAsync(r.Session, r.Db, r.Schema, r.Name, r.Kind);
            _tree.ProfileLiveState = GetProfileLiveState;
            // 浏览行的库列表/组懒加载用它自己的浏览连接（树 _state 是活动页签会话——与树语义无关）
            _tree.ResolveProfileSession = GetBrowseSession;
            // 隐藏左栏钮（2026-11-05 用户裁定：自动隐藏/图钉取消——按钮改为隐藏；恢复入口在
            // 编辑器页签条左端，见 _treeShowBtn）
            _tree.HideRequested += CollapseTree;
            // 执行历史分区（2026-11-06）：事件接线（重建树后也重接——订阅在旧树实例上）＋
            // 全量拉取（晚开的面板也要看到既有历史，不能只等 Changed 推新）。
            var hp = _tree.HistoryPanel;
            if (hp != null)
            {
                hp.ApplyRequested += ApplyHistoryEntry;
                hp.OpenInNewTabRequested += e => { AddTab(e != null ? e.Sql : null); FocusEditor(); };
                hp.CopyRequested += CopyHistoryEntry;
                hp.RemoveRequested += e => { if (e != null) SqlHistoryService.Remove(e.Id); };
                hp.ClearRequested += () => SqlHistoryService.Clear();
                hp.SetEntries(SqlHistoryService.Snapshot());
            }
            _tree.HistoryHeightChanged += h => SaveHistoryState();
            _tree.HistoryCollapsedChanged += c => SaveHistoryState();
            // 首次构造：恢复上次左栏态（隐藏=0 宽；展开=记忆宽）。重建树不再重复恢复
            //（用户当次操作优先）。
            if (!_treeStateRestored)
            {
                _treeStateRestored = true;
                _treeStateRestoring = true;
                try
                {
                    if (_lastTreeCollapsed)
                    {
                        // 先摆回记忆宽再收 0：CollapseTree 会抓当前列宽当"记忆宽"，
                        // 构造期列还是默认 230，直接收会把盘上的宽（如 320）冲掉
                        ColumnDefinitions[0].Width = new GridLength(Math.Max(160, _lastTreeWidth), GridUnitType.Pixel);
                        CollapseTree();
                    }
                    else ExpandTree();
                }
                finally { _treeStateRestoring = false; }
            }
            // 历史分区布局恢复（同左栏态口径：仅首建一次，重建树不重复恢复）
            if (!_historyStateRestored)
            {
                _historyStateRestored = true;
                _historyStateRestoring = true;
                try
                {
                    _tree.ApplyHistoryLayout(
                        _settings != null ? _settings.HistoryHeight : SqlHistoryPanel.DefaultHeight,
                        _settings != null && _settings.HistoryCollapsed);
                }
                finally { _historyStateRestoring = false; }
            }
            RefreshSettingsTip();                // 新实例页脚行的设置 tooltip 带当前开关态
        }

        /// <summary>档案浏览连接在线态（树绿点/双击/右键菜单口径）：0=未连 2=浏览连接在线
        ///（左树连接独立于页签——不再有"当前会话"这一档）。断线算 0（可重连）。</summary>
        internal int GetProfileLiveState(SqlProfile p)
        {
            var st = GetBrowseSession(p);
            if (st == null) return 0;
            var snap = st.Snapshot();
            return snap.Connected && !snap.ConnectionBroken ? 2 : 0;
        }

        /// <summary>树右键「断开」：只断浏览连接（页签连接毫发无损——2026-10-29 裁定）。</summary>
        private void DisconnectProfile(SqlProfile p)
        {
            var st = GetBrowseSession(p);
            if (st == null) { if (_tree != null) _tree.Refresh(); return; }   // 已不在线——刷点即可
            if (st.Snapshot().Busy) { FlashStatus("该浏览连接正在查询——请先取消再断开"); return; }
            _browse.Remove(ProfileKey(p));
            try { st.Reset(); } catch { }
            if (_tree != null) _tree.Refresh();
            FlashStatus("已断开浏览连接: " + (p != null ? ProfileKey(p) : ""));
        }

        /// <summary>树发起查询（负载=档案+库+文本）：活动页签同目标=追加文本；否则新开页签并
        /// 自动连接该目标（Text=null=「新建查询」=纯新页签）。</summary>
        private void OnTreeQueryRequested(SqlQueryTextRequest req)
        {
            if (req == null) return;
            if (!string.IsNullOrEmpty(req.Text))
            {
                var act = ActiveTabOrNull();
                var snap = act != null && act.Session != null ? act.Session.Snapshot() : null;
                bool sameTarget = snap != null && snap.Connected && !snap.ConnectionBroken
                    && string.Equals(snap.Server ?? "", req.Profile != null ? req.Profile.Server ?? "" : "", StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(req.Database) || string.Equals(snap.Database ?? "", req.Database, StringComparison.OrdinalIgnoreCase));
                if (sameTarget) { InsertQueryText(req.Text); FocusEditor(); return; }
            }
            var target = new SqlTabRestore
            {
                Server = req.Profile != null ? req.Profile.Server ?? "" : "",
                Database = !string.IsNullOrEmpty(req.Database) ? req.Database : (req.Profile != null ? req.Profile.Database ?? "" : ""),
                User = req.Profile != null ? req.Profile.User ?? "" : "",
                IntegratedAuth = req.Profile != null && req.Profile.IntegratedAuth,
            };
            var tab = AddTab(string.IsNullOrEmpty(req.Text) ? null : req.Text, null, target);
            if (tab != null && !string.IsNullOrEmpty(req.Text)) FocusEditor();
            if (tab != null && req.Profile != null)
                FlashStatus("已新建查询页签（目标 " + req.Profile.Server
                    + (string.IsNullOrEmpty(target.Database) ? "" : " / " + target.Database) + "）");
        }

        private void RebuildTree()
        {
            if (_tree != null)
            {
                Children.Remove(_tree);
                try { _tree.Shutdown(); } catch { }
            }
            _tree = new SqlServerTree(_state);
            WireTreeEvents();   // 重建实例必须重接（事件订阅在旧实例上，new 出来的树无人听）
            SetColumn(_tree, 0);
            Children.Add(_tree);
            try { _tree.Refresh(); } catch { }
        }

        /// <summary>图形计划推荐脚本送编辑器（mssql "打开脚本" 同款：追加到编辑器尾+聚焦，不执行）。</summary>
        private void OnPlanScriptRequested(string script)
        {
            if (string.IsNullOrEmpty(script) || _editor == null) return;
            _editor.AppendText((char)10 + (char)10 + script);
            _editor.CaretIndex = _editor.Text.Length;
            _editor.ScrollToEnd();
            FlashStatus("缺失索引脚本已追加到编辑器（未执行——审查后再 F5）");
        }

        private void RenderStatus(SqlPaneSnapshot s)
        {
            bool ok = s.Connected && !s.ConnectionBroken;
            // 连接胶囊（2026-11-02 方案 01）：★ 端点 / 库 ▾；身份细节在连接卡里
            if (ok)
            {
                // 端点段显示档案名（2026-10-30 用户裁定：连接文字用端点名称，不再裸 IP）；
                // 无档案的临时连接/档案被删才回落服务器地址
                var endpoint = string.IsNullOrEmpty(s.ProfileName) ? s.Server : s.ProfileName;
                _connServerText.Text = endpoint;   // 状态点已退役（2026-10-31）：行首图标承担
                _connServerText.Foreground = WpfSettings.TextPrimary;
                _connServerText.FontWeight = FontWeights.SemiBold;
                _connDbText.Text = s.Database;
                _connDbText.Foreground = WpfSettings.AccentBrush;   // 库名着色（2026-10-30 用户裁定）
                _connDbText.ToolTip = "当前数据库 " + s.Database;
                _connDbPill.Visibility = Visibility.Visible;   // 已连接=数据库胶囊现身（六次裁定）
                _connDbAvailable = true;
                _connPill.ToolTip = "端点 " + (string.Equals(endpoint, s.Server, StringComparison.OrdinalIgnoreCase)
                    ? s.Server : endpoint + "（" + s.Server + "）")
                    + (string.IsNullOrEmpty(s.User) ? "" : " · " + s.User)
                    + "\n点击列出全部端点（切换 / 重连 / 断开 / 新建）";
                _connDisconnectAvailable = true;   // 已连接=端点菜单里的断开本页连接可用
                _connIconState = 1;
            }
            else if (s.Connected)
            {
                // 断开态保留端点名（红字）——端点条上要能认出断的是哪个端点
                _connServerText.Text = string.IsNullOrEmpty(s.ProfileName) ? s.Server : s.ProfileName;
                _connServerText.Foreground = WpfSettings.DangerRed;
                _connServerText.FontWeight = FontWeights.SemiBold;
                _connPill.ToolTip = "连接已断开——点击列出端点重连，或选其它端点";
                HideDbSegment();
                _connIconState = 2;
            }
            else
            {
                _connServerText.Text = "未连接";
                _connServerText.Foreground = WpfSettings.TextTertiary;
                _connServerText.FontWeight = FontWeights.Normal;
                _connPill.ToolTip = "未连接——点击列出端点";
                HideDbSegment();
                _connIconState = 0;
            }
            PaintConnStateIcon();
            LayoutConnPills();            // 固定总宽 + 内容互补（七次裁定；八次收窄 2/3、单枚同长）
            RefreshExecButton();          // ▶/■ 双态随执行态
            _progressHost.Visibility = IsExecuting || s.Busy ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>行首状态图标换形换色（2026-10-31 用户裁定）：已连接=实心五角星（在线绿）、
        /// 未连接=插头（三级灰）、连接已断开=插头（危险红）；星与插头共用同一 12px 槽。</summary>
        private void PaintConnStateIcon()
        {
            ApplyConnState(_connStateIcon);
        }

        /// <summary>按当前连接态给 12px 状态槽换形换色（胶囊行首与连接卡当前端点行共用）。</summary>
        private void ApplyConnState(System.Windows.Shapes.Path icon)
        {
            switch (_connIconState)
            {
                case 1:
                    icon.Data = Geometry.Parse(GeoStarSolid);
                    icon.Fill = WpfSettings.SuccessGreen;
                    icon.Stroke = null;
                    break;
                case 2:
                    icon.Data = Geometry.Parse(GeoPlug);
                    icon.Fill = null;
                    icon.Stroke = WpfSettings.DangerRed;
                    break;
                default:
                    icon.Data = Geometry.Parse(GeoPlug);
                    icon.Fill = null;
                    icon.Stroke = WpfSettings.TextTertiary;
                    break;
            }
        }

        private void HideDbSegment()
        {
            _connDbPill.Visibility = Visibility.Collapsed;   // 未连接/断开=数据库胶囊整枚隐藏（六次裁定）
            _connDbText.Text = "";
            _connDbAvailable = false;
            _connDisconnectAvailable = false;
        }

        /// <summary>连接路径栏文案（static 供单测锁格式）：状态由行首图标承担（●/○ 文字点
        /// 2026-10-31 退役）——连接=服务器 · 数据库 · 用户（空段略去）；断开/未连=引导语。</summary>
        internal static string FormatConnBar(bool connected, bool broken, string server, string db, string user)
        {
            if (!connected) return "未连接——点击选择连接";
            if (broken) return "连接已断开——点击切换连接";
            var parts = new[] { server, db, user }.Where(p => !string.IsNullOrEmpty(p)).ToList();
            return string.Join("  ·  ", parts);
        }

        // ── 数据库下拉（2026-10-25 用户需求，VS Code mssql 式）：按钮下方主题卡片列
        // sys.databases，当前库 ✓，选中走 ChangeDatabaseAsync（共享连接会话切库）──

        // ── 端点胶囊下拉卡片（2026-11-02 六次裁定两枚胶囊；2026-11-06 十四次裁定：
        //    连接管理从独立弹层并入本卡片）——自上而下：档案端点列表｜断开本页连接/新建连接…｜
        //    查询页签段（全部断开、逐行断链）｜左侧树（浏览连接）段（同款）。卡片打开期间
        //    断开动作原地重建内容（不关卡片），执行中/查询中的连接跳过。──

        /// <summary>重建端点卡片内容（每个断开动作后原地刷新行状态——卡片不关）。</summary>
        private void BuildConnMenuPanel()
        {
            if (_connMenuPanel == null) return;
            BuildConnMenuContent(_connMenuPanel, _state.Snapshot());
        }

        /// <summary>端点卡片内容装配（internal 供探针离屏构建断言；每次开卡片重建）。</summary>
        internal void BuildConnMenuContent(StackPanel panel, SqlPaneSnapshot s)
        {
            panel.Children.Clear();
            var profiles = EnsureConnProfiles();
            int active = -1;
            if (s.Connected)
                for (int i = 0; i < profiles.Count; i++)
                    if (IsActiveConnProfile(s, profiles[i])) { active = i; break; }
            for (int i = 0; i < profiles.Count; i++)
            {
                var p = profiles[i];
                bool isAct = i == active;
                bool broken = isAct && s.ConnectionBroken;
                var name = string.IsNullOrEmpty(p.Name) ? p.Server : p.Name;
                var tip = (p.Server ?? "")
                    + (string.IsNullOrEmpty(p.User) ? "" : " · " + p.User)
                    + (string.IsNullOrEmpty(p.Database) ? "" : " · " + p.Database)
                    + (isAct ? (broken ? "\n点击重连本页签" : "\n当前端点") : "\n点击连接此端点（活动页签；不影响左侧树）");
                var picked = p;
                panel.Children.Add(MkConnMenuRow(
                    isAct ? (broken ? name + "（已断开，点击重连）" : "★ " + name) : name,
                    isAct && !broken ? WpfSettings.TextTertiary : WpfSettings.TextPrimary,
                    isAct && !broken ? null : (Action)(() => { CloseConnMenu(); ConnectTabProfile(picked); }),
                    tip));
            }
            bool anyEndpointRow = profiles.Count > 0;
            if (s.Connected && active < 0)
            {
                panel.Children.Add(MkConnMenuRow("★ " + (s.Server ?? "") + "（临时连接）",
                    WpfSettings.TextTertiary, null, "临时连接没有保存档案"));
                anyEndpointRow = true;
            }
            if (anyEndpointRow) panel.Children.Add(new Separator { Margin = new Thickness(4, 3, 4, 3) });
            if (s.Connected)
                panel.Children.Add(MkConnMenuRow("断开本页连接", WpfSettings.DangerRed,
                    () => { CloseConnMenu(); var _d = DisconnectCurrentAsync(); },
                    "断开活动页签的连接（其它页签与左侧树不受影响）"));
            panel.Children.Add(MkConnMenuRow("新建连接…", WpfSettings.TextPrimary,
                () => { CloseConnMenu(); OpenConnectionDialog(null); }, "新建连接档案"));
            panel.Children.Add(new Separator { Margin = new Thickness(4, 3, 4, 3) });
            AppendConnectionManager(panel);
        }

        /// <summary>连接管理段（2026-10-30 用户裁定；2026-11-06 十四次裁定并入端点卡片）：
        /// 列出全部查询页签与左侧树的浏览连接——可逐个断开，也可全部断开；页签行只显示
        /// 状态，点击不会切换页签（管理段不抢焦点）。执行中/查询中的连接跳过（连接还在用）。</summary>
        private void AppendConnectionManager(StackPanel panel)
        {
            // ── 查询页签 ──
            bool anyTabConnected = _tabs.Any(t => t.Session != null && t.Session.Snapshot().Connected);
            panel.Children.Add(MkManagerSectionHeader("查询页签", anyTabConnected ? "全部断开" : null, DisconnectAllTabs));
            foreach (var t in _tabs.ToList())
            {
                var picked = t;
                var snap = picked.Session != null ? picked.Session.Snapshot() : null;
                bool conn = snap != null && snap.Connected;
                bool healthy = conn && !snap.ConnectionBroken;
                bool active = ReferenceEquals(picked, ActiveTabOrNull());
                string state = healthy
                    ? snap.Server + (string.IsNullOrEmpty(snap.Database) ? "" : "/" + snap.Database)
                    : conn ? "连接已断开" : "未连接";
                panel.Children.Add(MkManagerRow(
                    (active ? "● " : "   ") + TabTitle(picked) + "  ·  " + state,
                    active ? WpfSettings.AccentBrush : conn ? WpfSettings.TextSecondary : WpfSettings.TextTertiary,
                    conn ? new Action(() => DisconnectTabFromManager(picked)) : null,
                    "断开页签「" + TabTitle(picked) + "」的连接",
                    picked.Executing ? "执行中——请先停止再断开" : null));
            }
            // ── 左侧树（浏览连接）──
            var browse = _browse.Where(kv => kv.Value.Snapshot().Connected).ToList();
            panel.Children.Add(new Separator { Margin = new Thickness(4, 3, 4, 3) });
            panel.Children.Add(MkManagerSectionHeader("左侧树（浏览连接）", browse.Count > 0 ? "全部断开" : null, DisconnectAllBrowse));
            if (browse.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "无在线浏览连接",
                    FontSize = 12,
                    Foreground = WpfSettings.TextTertiary,
                    Margin = new Thickness(18, 2, 8, 4),
                });
            }
            foreach (var kv in browse)
            {
                var key = kv.Key;
                var snap = kv.Value.Snapshot();
                bool healthy = !snap.ConnectionBroken;
                panel.Children.Add(MkManagerRow(
                    "   " + key + "  ·  " + (healthy
                        ? snap.Server + (string.IsNullOrEmpty(snap.Database) ? "" : "/" + snap.Database)
                        : "连接已断开"),
                    healthy ? WpfSettings.TextSecondary : WpfSettings.TextTertiary,
                    new Action(() => DisconnectBrowseFromManager(key)),
                    "断开浏览连接「" + key + "」（只断左树）",
                    snap.Busy ? "查询中——请先取消再断开" : null));
            }
        }

        /// <summary>管理弹层段头：左标题 +（可选）右操作文字。</summary>
        private Border MkManagerSectionHeader(string title, string actionText, Action action)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock
            {
                Text = title,
                FontSize = 11,
                Foreground = WpfSettings.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 4, 8, 2),
            };
            grid.Children.Add(label);
            if (actionText != null && action != null)
            {
                var act = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(0, 2, 2, 2),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = actionText, FontSize = 11, Foreground = WpfSettings.TextSecondary },
                    ToolTip = actionText + "（执行中的连接会跳过）",
                };
                Grid.SetColumn(act, 1);
                act.MouseEnter += (s, e) => act.Background = WpfSettings.ListHover;
                act.MouseLeave += (s, e) => act.Background = Brushes.Transparent;
                act.MouseLeftButtonUp += (s, e) => action();
                grid.Children.Add(act);
            }
            return new Border { Child = grid };
        }

        /// <summary>管理段一行：状态文字 +（可选）右侧断链图标；rowTip=行提示（执行中/查询中）。</summary>
        private Border MkManagerRow(string text, Brush fg, Action disconnect, string iconTip, string rowTip)
        {
            return MkConnMenuRow(text, fg, null, rowTip, disconnect, iconTip);
        }

        /// <summary>卡片一行：悬停高亮 + 行点击（可选）+ 右侧断链图标（可选）——
        /// 端点行=整行点连接，管理行=只点图标断开，都没有=静态行（不响应悬停）。</summary>
        private Border MkConnMenuRow(string text, Brush fg, Action onClick, string rowTip,
            Action disconnect = null, string iconTip = null)
        {
            var dock = new DockPanel { LastChildFill = true };
            if (disconnect != null)
            {
                var icon = IconStroke(GeoDisconnect);
                icon.Stroke = WpfSettings.TextTertiary;
                var btn = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(3, 0, 3, 0),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = icon,
                    ToolTip = iconTip,
                };
                DockPanel.SetDock(btn, Dock.Right);
                btn.MouseEnter += (s, e) => icon.Stroke = WpfSettings.TextPrimary;
                btn.MouseLeave += (s, e) => icon.Stroke = WpfSettings.TextTertiary;
                btn.MouseLeftButtonUp += (s, e) => { e.Handled = true; disconnect(); };
                dock.Children.Add(btn);
            }
            dock.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var row = new Border
            {
                Height = 28,
                Padding = new Thickness(8, 0, 6, 0),
                CornerRadius = new CornerRadius(5),
                Background = Brushes.Transparent,
                ToolTip = rowTip,
                Child = dock,
            };
            if (onClick != null)
            {
                row.Cursor = Cursors.Hand;
                row.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            }
            if (onClick != null || disconnect != null)
            {
                row.MouseEnter += (s, e) => row.Background = WpfSettings.ListHover;
                row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;
            }
            return row;
        }

        /// <summary>断开单个页签连接（核心；未连/执行中/忙=不动，返回 false——断线残连也清）。</summary>
        private bool DisconnectTabCore(EditorTab tab)
        {
            if (tab == null || tab.Session == null) return false;
            var snap = tab.Session.Snapshot();
            if (!snap.Connected) return false;
            if (tab.Executing || snap.Busy) return false;
            try { if (tab.ExecCts != null) tab.ExecCts.Cancel(); } catch { }
            try { tab.Session.Reset(); } catch { }
            tab.Target = TargetOf(snap);   // 记着上次目标：F5 可自动重连/提示密码
            tab.AutoConnectTried = false;
            return true;
        }

        /// <summary>断开后收尾：页签头/注册表刷新；动的若是活动页签则同步路径栏与结果区。</summary>
        private void AfterTabDisconnect(EditorTab tab)
        {
            RefreshTabHeaders();
            PublishTabs();
            var act = ActiveTabOrNull();
            if (act != null && ReferenceEquals(tab, act))
            {
                RenderStatus(act.Session.Snapshot());
                RenderTabResults(act);
            }
            if (_connMenu != null && _connMenu.IsOpen) BuildConnMenuPanel();
        }

        private void DisconnectTabFromManager(EditorTab tab)
        {
            if (tab == null) return;
            if (tab.Executing || (tab.Session != null && tab.Session.Snapshot().Busy))
            {
                FlashStatus("页签「" + TabTitle(tab) + "」正在执行——请先停止再断开");
                return;
            }
            if (!DisconnectTabCore(tab)) { FlashStatus("页签「" + TabTitle(tab) + "」没有连接"); BuildConnMenuPanel(); return; }
            AfterTabDisconnect(tab);
            FlashStatus("已断开页签「" + TabTitle(tab) + "」的连接（其它页签与左侧树不受影响）");
        }

        /// <summary>全部断开页签（执行中的跳过并在提示里报数）。</summary>
        private void DisconnectAllTabs()
        {
            int n = 0, skipped = 0;
            foreach (var t in _tabs.ToList())
            {
                var snap = t.Session != null ? t.Session.Snapshot() : null;
                if (snap == null || !snap.Connected) continue;
                if (t.Executing || snap.Busy) { skipped++; continue; }
                if (DisconnectTabCore(t)) n++;
            }
            RefreshTabHeaders();
            PublishTabs();
            var act = ActiveTabOrNull();
            if (act != null) { RenderStatus(act.Session.Snapshot()); RenderTabResults(act); }
            FlashStatus(n == 0 && skipped == 0
                ? "没有已连接的页签"
                : "已断开 " + n + " 个页签连接" + (skipped > 0 ? "（" + skipped + " 个执行中已跳过）" : ""));
            if (_connMenu != null && _connMenu.IsOpen) BuildConnMenuPanel();
        }

        /// <summary>断开左树单条浏览连接（只动浏览表；页签连接毫发无损）。</summary>
        private void DisconnectBrowseFromManager(string key)
        {
            SqlPaneState st;
            if (key == null || !_browse.TryGetValue(key, out st)) { BuildConnMenuPanel(); return; }
            if (st.Snapshot().Busy) { FlashStatus("浏览连接「" + key + "」正在查询——请先取消再断开"); return; }
            _browse.Remove(key);
            try { st.Reset(); } catch { }
            try { _tree.Refresh(); } catch { }
            FlashStatus("已断开浏览连接: " + key + "（页签连接不受影响）");
            BuildConnMenuPanel();
        }

        /// <summary>断开左树全部浏览连接（查询中的跳过）。</summary>
        private void DisconnectAllBrowse()
        {
            int n = 0, skipped = 0;
            foreach (var kv in _browse.ToList())
            {
                var snap = kv.Value.Snapshot();
                if (!snap.Connected) { _browse.Remove(kv.Key); continue; }
                if (snap.Busy) { skipped++; continue; }
                _browse.Remove(kv.Key);
                try { kv.Value.Reset(); } catch { }
                n++;
            }
            try { _tree.Refresh(); } catch { }
            FlashStatus(n == 0 && skipped == 0
                ? "左树没有在线浏览连接"
                : "已断开 " + n + " 条浏览连接" + (skipped > 0 ? "（" + skipped + " 条查询中已跳过）" : ""));
            if (_connMenu != null && _connMenu.IsOpen) BuildConnMenuPanel();
        }

        // ── 两枚胶囊的固定总宽布局（2026-11-02 七次裁定；八次收窄 2/3）──

        /// <summary>两枚胶囊宽度结算：端点/库同时可见时按文字自然宽互补分配、合计恒定；
        /// 库胶囊隐藏（未连接/已断开）时端点胶囊独占整段——长度与两枚时一致，右侧按钮不动。</summary>
        private void LayoutConnPills()
        {
            if (_connPill == null || _connDbPill == null || _connPillHost == null) return;
            double endpointDesired = MeasurePillTextWidth(_connServerText) + ConnEndpointChrome;
            double dbDesired = MeasurePillTextWidth(_connDbText) + ConnDbChrome;
            if (_connDbPill.Visibility != Visibility.Visible)
            {
                // 可见段长 = 两枚时的「端点+2px+库」= 总宽-2；端点独占该长度（自身 2px 右外边距除外）
                _connPill.Width = Math.Max(0, _connPillsTotal - 2);
                _connDbPill.Width = double.NaN;
                _connPillHost.Width = _connPillsTotal;
                return;
            }
            double endpointWidth, dbWidth;
            SplitConnPillWidths(endpointDesired, dbDesired, _connPillsTotal - ConnPillGap, out endpointWidth, out dbWidth);
            endpointWidth = Math.Floor(endpointWidth);   // 整像素边界（灰底圆角不出半像素毛边）
            dbWidth = _connPillsTotal - ConnPillGap - endpointWidth;
            _connPill.Width = endpointWidth;
            _connDbPill.Width = dbWidth;
            _connPillHost.Width = _connPillsTotal;
        }

        /// <summary>胶囊文字自然宽（FormattedText 与胶囊同字体/字重/字号，含行尾空白）。</summary>
        private double MeasurePillTextWidth(TextBlock tb)
        {
            if (tb == null) return 0;
            var tf = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
            var ft = new FormattedText(tb.Text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                tf, tb.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            return Math.Ceiling(ft.WidthIncludingTrailingWhitespace);
        }

        /// <summary>固定总宽的两枚胶囊分配（纯函数供单测）：有余量时两枚均分富余；超宽时
        /// 按各枚「自然宽-下限」的比例压缩（短的一枚先让完就不动），两枚都到下限仍超宽
        /// 则等比例退化——总宽守住，文字交给省略号。</summary>
        internal static void SplitConnPillWidths(double endpointDesired, double dbDesired, double available,
            out double endpointWidth, out double dbWidth)
        {
            endpointDesired = Math.Max(0, endpointDesired);
            dbDesired = Math.Max(0, dbDesired);
            available = Math.Max(0, available);
            double endpointFloor = Math.Min(endpointDesired, ConnEndpointMinWidth);
            double dbFloor = Math.Min(dbDesired, ConnDbMinWidth);
            double sum = endpointDesired + dbDesired;
            if (sum <= available)
            {
                double extra = (available - sum) / 2;
                endpointWidth = endpointDesired + extra;
                dbWidth = dbDesired + extra;
                return;
            }
            double over = sum - available;
            double endpointSlack = endpointDesired - endpointFloor;
            double dbSlack = dbDesired - dbFloor;
            double slack = endpointSlack + dbSlack;
            if (over >= slack)
            {
                double floors = endpointFloor + dbFloor;
                if (floors <= 0) { endpointWidth = available / 2; dbWidth = available / 2; return; }
                double k = available / floors;
                endpointWidth = endpointFloor * k;
                dbWidth = dbFloor * k;
                return;
            }
            double endpointTake = slack <= 0 ? 0 : over * endpointSlack / slack;
            endpointWidth = endpointDesired - endpointTake;
            dbWidth = dbDesired - (over - endpointTake);
        }

        /// <summary>胶囊尾 ▾ 小箭头（两枚胶囊各一，随主题经 ApplyTheme 复涂）。</summary>
        private static System.Windows.Shapes.Path MkPillChevron()
        {
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GeoChevronDown),
                Stroke = WpfSettings.TextTertiary,
                StrokeThickness = IconStrokeWidth,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 11,
                Height = 11,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
        }

        // ── 连接档案缓存（菜单/胶囊共用的档案读入口）──

        private List<SqlProfile> EnsureConnProfiles()
        {
            if (_connProfiles == null || _connProfilesDirty)
            {
                try { _connProfiles = SqlProfileStore.Default.Load() ?? new List<SqlProfile>(); }
                catch { _connProfiles = new List<SqlProfile>(); }
                _connProfilesDirty = false;
            }
            return _connProfiles;
        }

        private static bool IsActiveConnProfile(SqlPaneSnapshot s, SqlProfile p)
        {
            if (p == null || !s.Connected) return false;
            if (!string.IsNullOrEmpty(s.ProfileName))
                return string.Equals(s.ProfileName.Trim(), (p.Name ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.Server ?? "", p.Server ?? "", StringComparison.OrdinalIgnoreCase);
            return SqlPaneState.MatchesProfile(s, p);
        }

        /// <summary>活动页签当前端点对应的档案（无档案=null，临时连接/未连接）。</summary>
        private SqlProfile ActiveConnProfile()
        {
            var s = _state.Snapshot();
            if (!s.Connected) return null;
            foreach (var p in EnsureConnProfiles())
                if (IsActiveConnProfile(s, p)) return p;
            return null;
        }

        // ── 两枚连接胶囊的独立下拉（2026-11-02 六次裁定「连接胶囊改为两个：端点+数据库」）──
        // 第一枚=端点胶囊（★/插头 + 端点名 ▾）弹下拉卡片：档案端点列表（非活动端点点击连接
        // 活动页签；活动端点置灰标 ★；断开态标「点击重连」）｜断开本页连接/新建连接…｜
        // 连接管理段（2026-11-06 十四次裁定从独立弹层并入：查询页签 + 左侧树浏览连接）。
        // 第二枚=数据库胶囊（库名 ▾，未连接整枚隐藏）弹库列表：✓ 当前，点行切库（异步加载）。

        private void ToggleEndpointMenu()
        {
            if (_connMenu != null) { CloseConnMenu(); return; }
            CloseDbMenu();
            var panel = new StackPanel { Margin = new Thickness(6), MinWidth = 260 };
            var pop = new Popup
            {
                StaysOpen = false,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade,
                Placement = PlacementMode.Bottom,
                PlacementTarget = _connPill,
            };
            pop.Child = new Border
            {
                Background = WpfSettings.CardBg,
                BorderBrush = WpfSettings.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                MinWidth = 260,
                MaxHeight = 420,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 16,
                    ShadowDepth = 2,
                    Direction = 270,
                    Opacity = 0.25,
                    Color = Colors.Black,
                },
                Child = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            };
            pop.Closed += (s2, e2) =>
            {
                if (!ReferenceEquals(_connMenu, pop)) return;
                _connMenu = null;
                _connMenuPanel = null;
            };
            _connMenu = pop;
            _connMenuPanel = panel;
            BuildConnMenuPanel();
            pop.IsOpen = true;
        }

        private void ToggleDbMenu()
        {
            if (!_connDbAvailable) return;   // 未连接/已断开=胶囊隐藏，兜底不吃点击
            if (_dbMenu != null) { CloseDbMenu(); return; }
            CloseConnMenu();
            var menu = BuildDbMenu(_state.Snapshot());
            menu.Closed += (s, e) => { if (ReferenceEquals(_dbMenu, menu)) _dbMenu = null; };
            _dbMenu = menu;
            menu.PlacementTarget = _connDbPill;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void CloseConnMenu()
        {
            if (_connMenu == null) return;
            _connMenu.IsOpen = false;
            _connMenu = null;
            _connMenuPanel = null;
        }

        private void CloseDbMenu()
        {
            if (_dbMenu == null) return;
            _dbMenu.IsOpen = false;
            _dbMenu = null;
        }

        /// <summary>数据库列表菜单（internal 供探针离屏构建断言）：✓ 当前，点行切库；
        /// 库列表异步加载，离屏构建停在「加载中…」占位。</summary>
        internal ContextMenu BuildDbMenu(SqlPaneSnapshot s)
        {
            var menu = new ContextMenu();
            var loading = new MenuItem { Header = "加载中…", IsEnabled = false };
            menu.Items.Add(loading);
            var _ = LoadDbListIntoConnMenuAsync(menu.Items, loading, s.Database);
            return menu;
        }

        /// <summary>异步把库列表填进菜单（只替换「加载中…」占位项；离屏构建的菜单没被
        /// 打开也照填——对象即刻丢弃，无副作用）。</summary>
        private async System.Threading.Tasks.Task LoadDbListIntoConnMenuAsync(ItemCollection items, MenuItem placeholder, string current)
        {
            List<string> dbs = null;
            try { dbs = await _state.ListDatabasesAsync(); }
            catch { dbs = null; }
            if (!_alive) return;
            int idx = items.IndexOf(placeholder);
            if (idx < 0) return;   // 占位项已不在（菜单已重建/被关）
            items.RemoveAt(idx);
            if (dbs == null || dbs.Count == 0)
            {
                items.Insert(idx, new MenuItem { Header = "无法获取数据库列表（权限或连接已失效）", IsEnabled = false });
                return;
            }
            int insert = idx;
            foreach (var db in dbs)
            {
                var picked = db;
                var row = new MenuItem { Header = (picked == current ? "✓ " : "") + picked };
                if (picked == current)
                {
                    row.Foreground = WpfSettings.AccentBrush;
                    row.FontWeight = FontWeights.SemiBold;
                }
                row.Click += (s2, e2) => { CloseConnMenu(); var _sw = SwitchDatabaseAsync(picked); };
                items.Insert(insert++, row);
            }
        }

        private async System.Threading.Tasks.Task SwitchDatabaseAsync(string db)
        {
            var err = await _state.ChangeDatabaseAsync(db);
            var d = Application.Current != null ? Application.Current.Dispatcher : null;
            if (d == null) return;
            d.BeginInvoke(new Action(() =>
            {
                if (!_alive) return;
                var msg = FormatDatabaseSwitchStatus(err);
                if (msg.Length > 0) FlashStatus(msg);
            }));
        }

        /// <summary>切库后的右端状态文案：成功不刷（库名胶囊已即时反馈，2026-11-02 十次裁定），
        /// 失败才报错。</summary>
        internal static string FormatDatabaseSwitchStatus(string error)
        {
            return error != null ? "切换数据库失败：" + error : "";
        }

        private void OnEditorChangedFromTool(string text)
        {
            var d = Application.Current != null ? Application.Current.Dispatcher : null;
            if (d == null) return;
            d.BeginInvoke(new Action(() =>
            {
                if (!_alive || _editor == null) return;   // 空编辑器态：无页签可写
                ApplyToolText(_editor, text);
                PushEditorState();
                _editor.CaretIndex = text == null ? 0 : text.Length;
                _editor.ScrollToEnd();
                FlashAiChange();
            }));
        }

        /// <summary>AI 改动高亮：左缘主题蓝条亮 2s（方案 v2 §2.4）。</summary>
        private void FlashAiChange()
        {
            try
            {
                _aiFlash.Background = WpfSettings.AccentBrush;
                if (_flashTimer == null)
                {
                    _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    _flashTimer.Tick += (s, e) => { _flashTimer.Stop(); _aiFlash.Background = Brushes.Transparent; };
                }
                _flashTimer.Stop();
                _flashTimer.Start();
            }
            catch { }
        }

        // ── 执行（F5/按钮；选中文本优先——SSMS 惯例；2026-10-29 每页签可并发：
        //    执行态/取消句柄挂在页签上——A 页签执行中可切到 B 页签照常 F5，互不阻塞）──

        /// <summary>执行前连接守卫：未连接页签按凭据链自动连接（Windows/内存密码/档案密文）；
        /// 缺密码弹连接弹窗补（取消=不执行）。返回 false=未连上。</summary>
        private async System.Threading.Tasks.Task<bool> EnsureTabConnectedAsync(EditorTab tab)
        {
            if (tab == null || tab.Session == null) return false;
            var snap = tab.Session.Snapshot();
            if (snap.Connected && !snap.ConnectionBroken) return true;
            var r = tab.Target ?? TargetOf(snap);
            if (r == null || string.IsNullOrEmpty(r.Server))
            {
                FlashStatus("当前页签未连接——在左侧树连接服务器，或点路径栏「未连接」选择连接");
                return false;
            }
            var profile = FindProfileFor(r);
            var pwd = ResolveAutoPassword(r, profile);
            if (!r.IntegratedAuth && pwd == null)
            {
                FlashStatus("页签「" + TabTitle(tab) + "」缺密码——请在弹出的连接设置里输入");
                OpenConnectionDialog(profile ?? new SqlProfile
                {
                    Server = r.Server,
                    Database = r.Database,
                    User = r.User,
                    IntegratedAuth = r.IntegratedAuth,
                });
                return false;   // 弹窗异步连接：连上后再按 F5
            }
            var res = await tab.Session.ConnectAsync(new SqlConnectRequest
            {
                Server = r.Server,
                Database = r.Database,
                IntegratedAuth = r.IntegratedAuth,
                User = r.User,
                Password = pwd,
                ProfileName = profile != null ? profile.Name : null,
            }, CancellationToken.None);
            if (!_alive) return false;
            if (!res.Ok)
            {
                FlashStatus("连接失败：" + SqlBatchResult.FirstLine(res.Error ?? "", 100));
                return false;
            }
            CachePassword(r.Server, r.User, r.IntegratedAuth, pwd);
            tab.Target = TargetOf(tab.Session.Snapshot());
            tab.AutoConnectTried = true;
            if (ReferenceEquals(tab, ActiveTabOrNull())) RenderStatus(tab.Session.Snapshot());
            RefreshTabHeaders();
            PublishTabs();
            return true;
        }

        /// <summary>执行结束后的版本对齐（结果区已由 OnTabChanged/直渲染写过——把已读标记推到最新，
        /// 避免切回来又亮未读点）。</summary>
        private void SyncTabSeen(EditorTab tab)
        {
            if (tab == null || tab.Session == null) return;
            var snap = tab.Session.Snapshot();
            tab.RenderedVersion = snap.ResultVersion;
            tab.SeenVersion = snap.ResultVersion;
            tab.RenderedPlanVersion = snap.PlanVersion;
            tab.SeenPlanVersion = snap.PlanVersion;
        }

        private async System.Threading.Tasks.Task ExecuteAsync()
        {
            var tab = ActiveTabOrNull();
            if (tab == null || tab.Executing) return;
            CloseCompletion();   // 执行清场（弹窗锚点随执行陈旧——审核 R1#21）
            ClearGhost();        // 幽灵一并清（执行中不触发，审核 R1#21）
            string sql = _editor.SelectionLength > 0
                ? _editor.SelectedText
                : _editor.Text;
            if (string.IsNullOrWhiteSpace(sql)) { FlashStatus("空语句"); return; }
            if (ContainsGoSeparator(sql))
            {
                // GO 是客户端工具概念（SqlCommand 语法错误）——如实报错不静默（方案 v2 §2.4）
                ShowResult(SqlBatchResult.Fail("不支持 GO 批分隔符（客户端工具概念）——请移除 GO 分批执行。"), sql);
                return;
            }
            if (!await EnsureTabConnectedAsync(tab)) return;
            if (!_alive) return;
            tab.Executing = true;
            tab.ExecCts = new CancellationTokenSource();
            RefreshExecButton();
            RenderStatus(tab.Session.Snapshot());
            try
            {
                var res = await tab.Session.RunBatchAsync(sql, 0, tab.ExecCts.Token,
                    maxRows: SqlPaneState.UnlimitedRows);
                if (!_alive) return;
                if (!ReferenceEquals(tab, ActiveTabOrNull()))
                {
                    // 执行期间切走了：结果留在该页签，亮未读点（不抢焦点）
                    SyncTabSeen(tab);
                    MarkTabUnread(tab);
                    return;
                }
                ShowResult(res, sql);
                SyncTabSeen(tab);
                ShowExecStatus(res.Cancelled ? "已取消" : (res.Ok ? "完成 " + res.ElapsedMs + "ms" : "失败"));
            }
            catch (Exception ex)
            {
                if (!_alive) return;
                ShowResult(SqlBatchResult.Fail(ex.Message), sql);
                ShowExecStatus("失败");
            }
            finally
            {
                tab.Executing = false;
                if (tab.ExecCts != null) { try { tab.ExecCts.Dispose(); } catch { } tab.ExecCts = null; }
                var d = Application.Current != null ? Application.Current.Dispatcher : null;
                if (d != null) d.BeginInvoke(new Action(() =>
                {
                    if (!_alive) return;
                    if (ReferenceEquals(tab, ActiveTabOrNull())) { RefreshExecButton(); RenderStatus(tab.Session.Snapshot()); }
                }));
            }
        }

        // ── 预估计划（2026-10-26 用户实录补：SSMS Ctrl+L 同款——只编译不执行；EXEC 也放行=过程展开计划；
        //    用户动作免审批；计划进「计划」页签）──

        private async System.Threading.Tasks.Task EstimateOnlyAsync()
        {
            var tab = ActiveTabOrNull();
            if (tab == null || tab.Executing) return;
            CloseCompletion();
            ClearGhost();
            string sql = _editor.SelectionLength > 0 ? _editor.SelectedText : _editor.Text;
            if (string.IsNullOrWhiteSpace(sql)) { FlashStatus("空语句"); return; }
            if (ContainsGoSeparator(sql))
            {
                ShowResult(SqlBatchResult.Fail("不支持 GO 批分隔符（客户端工具概念）——请移除 GO 分批执行。"), sql);
                return;
            }
            if (!await EnsureTabConnectedAsync(tab)) return;
            if (!_alive) return;
            tab.Executing = true;
            tab.ExecCts = new CancellationTokenSource();
            _planEstBtn.Opacity = 0.4;
            RefreshExecButton();
            RenderStatus(tab.Session.Snapshot());
            try
            {
                var res = await tab.Session.CapturePlanAsync(sql, SqlPlanKind.Estimated, 120, tab.ExecCts.Token, quiet: true);
                if (!_alive) return;
                bool active = ReferenceEquals(tab, ActiveTabOrNull());
                var plan = tab.Session.LastPlan;
                if (active && plan != null && plan.PlanDocs.Count > 0)
                {
                    SetResultVisible(true);
                    _resultView.ShowPlan(plan);   // 用户路径直调（不吃回显闸——v4 §8.4 裁定）
                }
                SyncTabSeen(tab);
                if (!active) { MarkTabUnread(tab); return; }
                if (res.PlanModeSuspect)
                    ShowExecStatus("⚠ 绊线：捕获模式可能未生效而语句已执行——请核对");
                else if (!res.Ok)
                    ShowExecStatus("失败：" + SqlBatchResult.FirstLine(res.Error ?? "", 80));
                else
                    ShowExecStatus("预估完成 " + res.ElapsedMs + "ms（未执行语句）");
            }
            catch (Exception ex)
            {
                if (!_alive) return;
                ShowResult(SqlBatchResult.Fail(ex.Message), sql);
                ShowExecStatus("失败");
            }
            finally
            {
                tab.Executing = false;
                _planEstBtn.Opacity = 1.0;
                if (tab.ExecCts != null) { try { tab.ExecCts.Dispose(); } catch { } tab.ExecCts = null; }
                var d = Application.Current != null ? Application.Current.Dispatcher : null;
                if (d != null) d.BeginInvoke(new Action(() =>
                {
                    if (!_alive) return;
                    if (ReferenceEquals(tab, ActiveTabOrNull())) { RefreshExecButton(); RenderStatus(tab.Session.Snapshot()); }
                }));
            }
        }

        // ── 含实际计划执行（v4 §2.3：用户动作免审批；STATISTICS XML 包裹——结果进结果区、计划进「计划」页；
        //    与 F5 共用页签执行态；GO 预检同口径；用户路径直调 ShowPlan 不吃回显闸）──

        private async System.Threading.Tasks.Task ExecuteWithPlanAsync()
        {
            var tab = ActiveTabOrNull();
            if (tab == null || tab.Executing) return;
            CloseCompletion();
            ClearGhost();
            string sql = _editor.SelectionLength > 0 ? _editor.SelectedText : _editor.Text;
            if (string.IsNullOrWhiteSpace(sql)) { FlashStatus("空语句"); return; }
            if (ContainsGoSeparator(sql))
            {
                ShowResult(SqlBatchResult.Fail("不支持 GO 批分隔符（客户端工具概念）——请移除 GO 分批执行。"), sql);
                return;
            }
            if (!await EnsureTabConnectedAsync(tab)) return;
            if (!_alive) return;
            tab.Executing = true;
            tab.ExecCts = new CancellationTokenSource();
            _planExecBtn.Opacity = 0.4;
            RefreshExecButton();
            RenderStatus(tab.Session.Snapshot());
            try
            {
                var res = await tab.Session.CapturePlanAsync(sql, SqlPlanKind.Actual, 0, tab.ExecCts.Token, quiet: false);
                if (!_alive) return;
                bool active = ReferenceEquals(tab, ActiveTabOrNull());
                var batch = tab.Session.LastBatch;   // quiet:false 结算——结果集照常进结果区
                var plan = tab.Session.LastPlan;
                if (active && batch != null) ShowResult(batch, sql);
                if (active && plan != null && plan.PlanDocs.Count > 0)
                {
                    SetResultVisible(true);
                    _resultView.ShowPlan(plan);   // 用户路径直调（不吃回显闸）
                }
                SyncTabSeen(tab);
                if (!active) { MarkTabUnread(tab); return; }
                if (plan == null || plan.PlanDocs.Count == 0)
                {
                    if (res.PlanModeSuspect) { ShowExecStatus("已执行但计划未捕获（STATISTICS 未生效）"); return; }
                }
                ShowExecStatus(res.Cancelled ? "已取消" : (res.Ok ? "完成 " + res.ElapsedMs + "ms" : "失败"));
            }
            catch (Exception ex)
            {
                if (!_alive) return;
                ShowResult(SqlBatchResult.Fail(ex.Message), sql);
                ShowExecStatus("失败");
            }
            finally
            {
                tab.Executing = false;
                _planExecBtn.Opacity = 1.0;
                if (tab.ExecCts != null) { try { tab.ExecCts.Dispose(); } catch { } tab.ExecCts = null; }
                var d = Application.Current != null ? Application.Current.Dispatcher : null;
                if (d != null) d.BeginInvoke(new Action(() =>
                {
                    if (!_alive) return;
                    if (ReferenceEquals(tab, ActiveTabOrNull())) { RefreshExecButton(); RenderStatus(tab.Session.Snapshot()); }
                }));
            }
        }

        /// <summary>停止执行（执行钮 ■）：只取消活动页签自己的在途批次（其它页签照跑）。</summary>
        private void CancelExecution()
        {
            var tab = ActiveTabOrNull();
            if (tab == null) return;
            try { if (tab.ExecCts != null) tab.ExecCts.Cancel(); } catch { }
            try { tab.Session.CancelInFlight(); } catch { }
        }

        /// <summary>GO 批分隔检测：独立成行（大小写不敏感，可带数字次数参数 "GO 5"）。
        /// 行首匹配防误杀（"GOLD" 列名/字符串里的 GO 不算）。</summary>
        private static bool ContainsGoSeparator(string sql)
        {
            foreach (var raw in sql.Split('\n'))
            {
                var line = raw.Trim().TrimStart('-', ' ', '\t');
                if (line.Length >= 2 && line.StartsWith("GO", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = line.Substring(2);
                    if (rest.Length == 0 || rest.TrimStart().Length == 0) return true;
                    if (rest[0] == ' ' || rest[0] == '\t')
                    {
                        var arg = rest.Trim();
                        if (arg.Length > 0 && arg.All(char.IsDigit)) return true;
                    }
                }
            }
            return false;
        }

        // ── 主题与生命周期 ──

        public void ApplyTheme(bool dark)
        {
            Background = WpfSettings.SubWindowBg;
            _vSplitLine.Background = WpfSettings.InputBorderStrong;   // 竖分隔发丝线随主题复涂（2026-11-08 恢复显示）
            _hSplitLine.Background = WpfSettings.Divider;             // 横分隔发丝线随主题复涂
            _editorBorder.BorderBrush = WpfSettings.Divider;          // 编辑区分隔线随主题重刷（构建时烙的旧画刷）
            _toolStrip.Background = WpfSettings.TabStripBg;           // 工具条带随主题重刷（比编辑器深一档；无底线——Edge 式页签直连下邻）
            _treeShowIcon.Stroke = WpfSettings.TextSecondary;         // 显示左栏图标随主题重刷
            _tree.ApplyTheme();                                       // 树头带底/隐藏钮随主题重刷
            // 连接路径栏（2026-10-25 二轮）：底色=编辑器代码填充色（CardBg，与编辑器一体）
            _connBar.Background = WpfSettings.CardBg;
            foreach (var sep in _cmdSeps) sep.Background = WpfSettings.Divider;   // 命令栏分组竖线随主题
            _connDbText.Foreground = WpfSettings.AccentBrush;   // 库名着色随主题（端点段绿在 RenderStatus 复涂）
            _connDbChevron.Stroke = WpfSettings.TextTertiary;
            _connPill.Background = WpfSettings.ListHover;       // 胶囊底/箭头随主题（悬停态下次进入再涂）
            _connDbPill.Background = WpfSettings.ListHover;     // 数据库胶囊同款（六次裁定后一直漏涂，暗色显白块）
            _connChevron.Stroke = WpfSettings.TextTertiary;
            _commentIconGray.Stroke = WpfSettings.TextSecondary;   // SSMS 注释图标双色随主题
            _commentIconGreen.Stroke = WpfSettings.SuccessGreen;
            _formatIcon.Stroke = WpfSettings.TextSecondary;        // 格式化图标随主题
            _planEstIcon.Fill = WpfSettings.TextSecondary;         // 执行计划两枚 vscode-mssql 填充图标随主题
            _planExecIcon.Fill = WpfSettings.TextSecondary;
            PaintConnStateIcon();   // 行首状态图标随主题（星绿/插头灰红）
            RenderStatus(_state.Snapshot());   // 端点字色/胶囊提示随主题复涂（暗色下不残留亮色画刷）
            _editorBorder.Background = WpfSettings.CardBg;   // 编辑器卡白随主题（编辑器自身透明）
            RefreshEchoToggle();        // 图标钮组随主题重刷
            RefreshCompletionToggle();
            RefreshExecButton();
            RefreshUndoRedo();          // 撤销/重做图标随主题+可用态重涂（禁用=TextTertiary）
            RefreshTabHeaders();
            _addTabBtn.BorderBrush = WpfSettings.CardBorder;
            (_addTabBtn.Child as TextBlock).Foreground = WpfSettings.TextSecondary;
            foreach (var t in _tabs)
            {
                // 卡白由 _editorBorder 承担，编辑器自身透明（2026-10-29 新配色：当前行高亮带
                // 铺在编辑器控件下层，编辑器再自带不透明底就把带子盖没了）
                t.Editor.Background = Brushes.Transparent;
                // C2 着色覆盖层：原生字形藏进覆盖层（Foreground 整控件属性；2026-11-08 自绘
                // 制表位起组合期也不再切回原生——组合串由覆盖层按视觉坐标自绘）
                t.Editor.Foreground = Brushes.Transparent;
                // 2026-11-08 自绘制表位：原生光标/选区同样藏掉（覆盖层自绘）
                t.Editor.CaretBrush = Brushes.Transparent;
                t.Editor.SelectionBrush = Brushes.Transparent;
                SqlSubtleScrollBar.Refresh(t.Editor);   // 编辑器滚动条药丸 tint 随主题重烙（构建时烙定）
                t.Overlay.ApplyTheme();
                t.Gutter.ApplyTheme();
            }
            if (_completion != null) _completion.ApplyTheme(dark);   // 补全弹窗随主题
            if (_paramHint != null) _paramHint.ApplyTheme();         // 参数信息随主题
            if (_hoverPopup != null) _hoverPopup.ApplyTheme();       // 悬停卡片随主题
            _resultView.ApplyTheme(dark);
            if (_editor == null && _tabs.Count == 0) _editorBorder.Child = BuildEmptyEditorHint();   // 空编辑器占位随主题重挂（画刷烙在创建时）
        }

        public void FocusEditor()
        {
            try { _editor.Focus(); } catch { }   // 不强制光标到末尾——保留页签各自光标（恢复/切页签不跳位）
        }

        /// <summary>善后（幂等；CloseSideTab 与窗口 Closed 双入口）：停事件/动画，取消在途、
        /// 断连、面板置关。编辑器草稿保留在状态服务里（重开页签还原）。</summary>
        public void Shutdown()
        {
            if (!_alive) return;
            _alive = false;
            // 执行历史订阅退订（紧随 _alive=false——中途异常也退不掉的窗口最小化；幂等无害）
            if (_onHistoryChanged != null) SqlHistoryService.Changed -= _onHistoryChanged;
            if (_onFeatureSettingsChanged != null) SqlPaneSettingsStore.Default.FeatureChanged -= _onFeatureSettingsChanged;
            SaveHistoryState();   // 历史分区高度/折叠态落盘（同左栏态口径）
            SaveTreeState();   // 左栏固定/收起/宽落盘（2026-11-03：下次启动恢复）
            try { CloseCompletion(); } catch { }   // Popup 开着=HWND 悬空（审核 R1#18）
            try { CloseHover("shutdown"); } catch { }
            try { EndSnippetSession("shutdown"); } catch { }
            try { if (_connMenu != null) { _connMenu.IsOpen = false; _connMenu = null; } } catch { }   // 端点卡片同防
            try { if (_dbMenu != null) { _dbMenu.IsOpen = false; _dbMenu = null; } } catch { }   // 库菜单同防
            try { if (_settingsDialog != null) _settingsDialog.Close(); } catch { }   // 设置弹窗随面板善后
            _settingsDialog = null;
            _connMenuPanel = null;
            try { if (_editDebounce != null) _editDebounce.Stop(); } catch { }   // 打字防抖定时器停
            try { DisposeAdvisor(); } catch { }   // 停防抖+取消在途（审核 R1#18；F7 懒创建同路径）
            try { if (_flashTimer != null) _flashTimer.Stop(); } catch { }
            try { if (_flashTimer != null) _flashTimer.Stop(); } catch { }
            SaveTabsNow();   // 页签落盘须在会话 Reset 前（连接身份来自会话快照——Reset 后就没了）
            // 每页签连接善后（2026-10-29 每页签独立连接）：取消在途 + 断连，一张都不漏
            foreach (var t in _tabs.ToList())
            {
                DetachTabEvents(t);
                try { if (t.ExecCts != null) { t.ExecCts.Cancel(); t.ExecCts.Dispose(); } } catch { }
                t.ExecCts = null;
                t.Executing = false;
                try { if (t.Session != null) t.Session.Reset(); } catch { }
            }
            if (!_tabs.Any(t => ReferenceEquals(t.Session, _state)))
                try { _state.Reset(); } catch { }   // 未开页签的兜底路径（首张页签复用 _state，已随循环 Reset）
            try { _tree.Shutdown(); } catch { }
            foreach (var kv in _browse.ToList())
                try { kv.Value.Reset(); } catch { }   // 树浏览连接不泄漏（独立于页签）
            _browse.Clear();
            _credCache.Clear();   // 明文密码只在内存：面板关闭即清
            SqlTabRegistry.Clear(this);   // 工具面撤表（面板关了给可行动文案，不打到僵尸连接）
            _state.SetPanelOpen(false);
        }

        // ── GuiTest 探针（--sqlpaneprobe）──

        internal TextBox GuiTestEditor { get { return _editor; } }

        /// <summary>探针：当前绑定会话（v4 §4.2 多连接 Rebind 语义断言）。</summary>
        internal SqlPaneState GuiTestState { get { return _state; } }

        /// <summary>探针：页签标题表（名字序）。</summary>
        internal List<string> GuiTestTabTitles { get { return _tabs.Select(TabTitle).ToList(); } }

        /// <summary>探针：某页签未读点（AI 后台完成/改写）。</summary>
        internal bool GuiTestTabUnreadAt(int i) { return i >= 0 && i < _tabs.Count && _tabs[i].Unread; }

        /// <summary>探针：某页签在途执行态（每页签并发）。</summary>
        internal bool GuiTestTabExecutingAt(int i) { return i >= 0 && i < _tabs.Count && _tabs[i].Executing; }

        /// <summary>探针：某页签自动连接目标（重启恢复/继承，null=无）。</summary>
        internal SqlTabRestore GuiTestTabTargetAt(int i) { return i >= 0 && i < _tabs.Count ? _tabs[i].Target : null; }

        /// <summary>探针：打开脚本钮 tooltip（入口=数据面板头行「新建连接」右侧）。</summary>
        internal string GuiTestOpenScriptTip
        {
            get { return _tree != null && _tree.OpenScriptButton != null ? _tree.OpenScriptButton.ToolTip as string : null; }
        }

        /// <summary>探针：设置行 tooltip（入口=数据面板底部页脚；含两开关当前态）。</summary>
        internal string GuiTestSettingsTip
        {
            get { return _tree != null && _tree.SettingsButton != null ? _tree.SettingsButton.ToolTip as string : null; }
        }

        /// <summary>探针：设置菜单两项的勾选态（回显=开|内置补全=开）。</summary>
        /// <summary>探针：按当前状态建一个设置弹窗（不 Show——离屏断言控件树/字体/预览；用后须 Close）。</summary>
        internal SqlSettingsDialog GuiTestCreateSettingsDialog()
        {
            return new SqlSettingsDialog(
                _echoToolResults,
                _completionEnabled,
                _editorFontFamily,
                _editorFontSize,
                echoChanged: on => { _echoToolResults = on; RefreshEchoToggle(); },
                completionChanged: SetCompletionEnabled,
                fontChanged: ApplyEditorFont,
                rankByUsage: _rankByUsage,
                hoverInfo: _hoverInfo,
                snippetsEnabled: _snippetsEnabled,
                lintEnabled: _lintEnabled,
                lintStrict: _lintStrict,
                rankChanged: on => { _rankByUsage = on; SaveFeatureSettings(); },
                hoverChanged: on => { _hoverInfo = on; SaveFeatureSettings(); },
                snippetsChanged: on => { _snippetsEnabled = on; SaveFeatureSettings(); },
                lintChanged: on => { bool was = _lintEnabled; _lintEnabled = on; SaveFeatureSettings(); if (was != on) SetLintActive(on); },
                lintStrictChanged: on => { _lintStrict = on; SaveFeatureSettings(); if (_lintEnabled) ScheduleLint(); },
                ai: BuildAiSettingsCard());
        }

        /// <summary>探针：当前是否有打开的设置弹窗。</summary>
        internal bool GuiTestSettingsDialogOpen
        {
            get { return _settingsDialog != null && _settingsDialog.IsVisible; }
        }

        /// <summary>探针：空编辑器占位是否在编辑器卡里（页签全关态）。</summary>
        internal bool GuiTestEditorEmptyShown
        {
            get
            {
                var stack = _editorBorder.Child as StackPanel;
                return _editor == null && stack != null;
            }
        }

        /// <summary>探针：空编辑器占位文案（标题+引导）。</summary>
        internal string GuiTestEditorEmptyText
        {
            get
            {
                var stack = _editorBorder.Child as StackPanel;
                if (stack == null) return "";
                return string.Join("|", stack.Children.OfType<TextBlock>().Select(t => t.Text));
            }
        }

        /// <summary>探针：编辑器当前字体族/字号（设置弹窗应用后断言）。</summary>
        internal string GuiTestEditorFont
        {
            get
            {
                return _editor != null
                    ? _editor.FontFamily.Source + " " + _editor.FontSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                    : "(none)";
            }
        }

        /// <summary>探针：执行/计划钮不透明度（空编辑器态置灰断言）。</summary>
        internal double GuiTestExecOpacity { get { return _execBtn.Opacity; } }
        internal double GuiTestPlanEstOpacity { get { return _planEstBtn.Opacity; } }

        /// <summary>探针：执行计划两图标（2026-11-08 对齐 vscode-mssql）——原样路径串、填充态、
        /// 几何填充判定（实心框树 vs 空心方块+箭头），用于锁「不是旧线稿、不是描边」。</summary>
        internal string GuiTestPlanEstGlyph { get { return GeoPlanEst; } }
        internal string GuiTestPlanExecGlyph { get { return GeoPlan; } }
        internal bool GuiTestPlanIconsFilled
        {
            get
            {
                return _planEstIcon.Fill != null && _planExecIcon.Fill != null
                    && _planEstIcon.Stroke == null && _planExecIcon.Stroke == null;
            }
        }
        internal Brush GuiTestPlanEstIconFill { get { return _planEstIcon.Fill; } }
        internal Brush GuiTestPlanExecIconFill { get { return _planExecIcon.Fill; } }
        internal double GuiTestPlanIconSize { get { return _planEstIcon.Width; } }
        internal Border GuiTestPlanEstBtn { get { return _planEstBtn; } }
        internal Border GuiTestPlanExecBtn { get { return _planExecBtn; } }
        /// <summary>探针：点在图标覆盖层内的填充判定（路径坐标系 16 网格；含子路径镂空语义）。</summary>
        internal bool GuiTestPlanEstContains(double x, double y) { return _planEstIcon.Data.FillContains(new Point(x, y)); }
        internal bool GuiTestPlanExecContains(double x, double y) { return _planExecIcon.Data.FillContains(new Point(x, y)); }
        /// <summary>探针：两枚执行计划图标的居中缩放（2026-11-08 「图标太大」修订）——
        /// 断言缩放系数与缩放后的墨迹尺寸（与邻居注释 13×13/撤销 12×12 同档）。</summary>
        internal double GuiTestPlanEstScale { get { return ((ScaleTransform)_planEstIcon.RenderTransform).ScaleX; } }
        internal double GuiTestPlanExecScale { get { return ((ScaleTransform)_planExecIcon.RenderTransform).ScaleX; } }
        internal bool GuiTestPlanIconsScaleCentered
        {
            get
            {
                return _planEstIcon.RenderTransformOrigin.X == 0.5 && _planEstIcon.RenderTransformOrigin.Y == 0.5
                    && _planExecIcon.RenderTransformOrigin.X == 0.5 && _planExecIcon.RenderTransformOrigin.Y == 0.5;
            }
        }
        internal Size GuiTestPlanEstInkSize { get { var b = _planEstIcon.Data.Bounds; var s = ((ScaleTransform)_planEstIcon.RenderTransform).ScaleX; return new Size(b.Width * s, b.Height * s); } }
        internal Size GuiTestPlanExecInkSize { get { var b = _planExecIcon.Data.Bounds; var s = ((ScaleTransform)_planExecIcon.RenderTransform).ScaleX; return new Size(b.Width * s, b.Height * s); } }

        /// <summary>探针：工具行空白右键菜单（Header=Gesture 顺序拼接）。</summary>
        internal string GuiTestHeaderMenu { get { return MenuText(_toolStrip.ContextMenu); } }

        /// <summary>探针：活动编辑器的右键菜单（Header=Gesture 顺序拼接）。</summary>
        internal string GuiTestEditorMenu { get { return MenuText(_editor != null ? _editor.ContextMenu : null); } }

        private static string MenuText(ContextMenu menu)
        {
            if (menu == null) return "";
            return string.Join("|", menu.Items.OfType<MenuItem>().Select(mi => (mi.Header as string) + "=" + mi.InputGestureText));
        }

        /// <summary>探针：浏览连接键表（树独立浏览连接）。</summary>
        internal List<string> GuiTestBrowseKeys { get { return _browse.Keys.ToList(); } }

        /// <summary>探针：按档案键取浏览连接会话（null=未连）。</summary>
        internal SqlPaneState GuiTestBrowseSessionAt(string key)
        {
            SqlPaneState st;
            return key != null && _browse.TryGetValue(key, out st) ? st : null;
        }

        /// <summary>探针：行号槽元素（--plugpaneprobe C6 断言渲染）。</summary>
        internal FrameworkElement GuiTestGutter { get { return _gutter; } }

        /// <summary>探针：编辑区宿主卡（首张页签头左缘对齐它的左线）。</summary>
        internal FrameworkElement GuiTestEditorHost { get { return _editorBorder; } }

        /// <summary>探针：连接路径栏当前文案（可见段拼接——未连接=服务器段引导语）。</summary>
        internal string GuiTestConnBarText
        {
            get
            {
                if (_connServerText == null) return "(none)";
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(_connServerText.Text)) parts.Add(_connServerText.Text.TrimStart('●', '○', ' '));
                if (_connDbText.Visibility == Visibility.Visible && !string.IsNullOrEmpty(_connDbText.Text)) parts.Add(_connDbText.Text);
                var user = _state.Snapshot().User;
                if (_state.Snapshot().Connected && !string.IsNullOrEmpty(user)) parts.Add(user);
                return string.Join("  ·  ", parts);
            }
        }

        /// <summary>探针：页签数。</summary>
        internal int GuiTestTabCount { get { return _tabs.Count; } }

        /// <summary>探针：活动页签下标（管理弹层不抢焦点断言用）。</summary>
        internal int GuiTestActiveTabIndex { get { return _activeTab; } }

        // 查看定义（2026-10-28 §7）：页签文本/标题/会话与取数防抖探针
        internal string GuiTestTabTitleAt(int i) { return i >= 0 && i < _tabs.Count ? _tabs[i].TitleText.Text : null; }
        internal string GuiTestTabTextAt(int i) { return i >= 0 && i < _tabs.Count ? _tabs[i].Editor.Text : null; }
        internal SqlPaneState GuiTestTabSessionAt(int i) { return i >= 0 && i < _tabs.Count ? _tabs[i].Session : null; }
        internal bool GuiTestTabAutoConnectTriedAt(int i) { return i >= 0 && i < _tabs.Count && _tabs[i].AutoConnectTried; }
        internal int GuiTestAutoConnectCalls { get { return _autoConnectCalls; } }
        internal bool GuiTestDefOpening { get { return _defOpening; } }

        /// <summary>探针：落一条瞬态提示（走真实 FlashStatus 路径——应只进常驻状态条）。</summary>
        internal void GuiTestFlashStatus(string msg) { FlashStatus(msg); }

        /// <summary>探针：新建页签（=点击 + 号同路径）。</summary>
        internal void GuiTestAddTab() { AddTab(); }

        /// <summary>探针：按索引激活页签（越界静默）。</summary>
        internal void GuiTestSwitchTab(int idx) { ActivateTab(idx); }

        /// <summary>探针：Ctrl+/ 行注释切换（=PreviewKeyDown 命中同路径）。</summary>
        internal void GuiTestToggleComment() { ToggleLineComment(); }

        /// <summary>探针：粘贴落字（=Ctrl+V/右键菜单同路径，绕开真实剪贴板）。</summary>
        internal void GuiTestPaste(string text) { InsertPastedText(text); }

        /// <summary>探针：把**活动页签**的会话换成给定实例（测试注入伪状态/连接；别页签不动）。</summary>
        internal void GuiTestRebindState(SqlPaneState st)
        {
            var tab = ActiveTabOrNull();
            if (tab != null) SetTabSession(tab, st);
            else SwitchActiveState(st);
        }

        /// <summary>探针：模拟活动页签连接成功（不接网）——注入已连状态 + 目标结算 + 匹配页签补连，
        /// 与 ConnectWithPassword 成功路径同序（回归自动连接/目标结算用）。</summary>
        internal void GuiTestConnectActiveTab(SqlProfile profile, SqlPaneState st)
        {
            var tab = ActiveTabOrNull();
            if (tab == null || st == null || profile == null) return;
            st.TestMarkConnected(profile.Server, profile.Database, (profile.User ?? "").Trim(), profile.Name);
            SetTabSession(tab, st);
            tab.Target = TargetOf(st.Snapshot());
            tab.AutoConnectTried = true;
            AutoConnectMatchingTabs(profile, null);   // 不缓存明文=匹配页签缺凭据即止（测试不接网）
            RenderStatus(st.Snapshot());
            RenderTabResults(tab);
            RefreshTabHeaders();
            PublishTabs();
        }

        /// <summary>探针：树的 ResolveProfileSession（浏览连接解析）——断言树行连接归属用。</summary>
        internal Func<SqlProfile, SqlPaneState> GuiTestTreeResolveProfileSession
        {
            get { return _tree != null ? _tree.ResolveProfileSession : null; }
        }

        /// <summary>探针：关闭当前页签（关到最后一张会重开空白——VS Code 同款）。</summary>
        internal void GuiTestCloseActiveTab() { if (_activeTab >= 0 && _activeTab < _tabs.Count) CloseTab(_tabs[_activeTab]); }

        /// <summary>探针：内置补全总闸当前态。</summary>
        internal bool GuiTestCompletionOn { get { return _completionEnabled; } }

        /// <summary>探针：翻转内置补全总闸（=设置菜单勾选同路径，含持久化）。</summary>
        internal void GuiTestToggleCompletion()
        {
            SetCompletionEnabled(!_completionEnabled);
        }

        /// <summary>探针：注入连接菜单档案清单（不落盘；菜单每次开都重建，无需手动刷）。</summary>
        internal void GuiTestSetConnProfiles(params SqlProfile[] profiles)
        {
            _connProfiles = profiles != null ? new List<SqlProfile>(profiles) : new List<SqlProfile>();
            _connProfilesDirty = false;
        }

        /// <summary>探针：执行钮布局后实宽（回归锁：LastChildFill 填充缺陷时=整行宽）。</summary>
        /// <summary>探针：执行钮实宽（命令栏宿主先布局再量；锁「图标级宽度不填行」回归）。</summary>
        internal double GuiTestExecBtnWidth
        {
            get { _connBar.UpdateLayout(); return _execBtn.ActualWidth; }
        }

        /// <summary>探针：命令栏（连接路径栏升级体）——结构断言用（执行钮应居其中、
        /// 不再在页签条）。</summary>
        internal Border GuiTestConnBar { get { return _connBar; } }

        /// <summary>探针：命令栏内全部 ToolTip 拼接（回归「新建查询」重复入口已撤）。</summary>
        internal string GuiTestConnBarTooltips
        {
            get
            {
                var sb = new System.Text.StringBuilder();
                CollectToolTips(_connBar, sb);
                return sb.ToString();
            }
        }

        private static void CollectToolTips(DependencyObject node, System.Text.StringBuilder sb)
        {
            var fe = node as FrameworkElement;
            if (fe != null && fe.ToolTip is string tip && tip.Length > 0) sb.Append(tip).Append('|');
            int n = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++) CollectToolTips(VisualTreeHelper.GetChild(node, i), sb);
        }

        /// <summary>探针：打开脚本钮相对命令栏左缘的 X（2026-11-06 起为右锚文件簇——胶囊总宽/
        /// 连断切换都不得推动它）。</summary>
        internal double GuiTestOpenScriptBtnX
        {
            get { return ConnBarXOf(_openScriptBtn); }
        }

        /// <summary>探针：撤销/重做/注释三钮相对命令栏左缘的 X（顺序断言：撤销&lt;重做&lt;注释）。</summary>
        internal double GuiTestUndoBtnX { get { _connBar.UpdateLayout(); return ConnBarXOf(_undoBtn); } }
        internal double GuiTestRedoBtnX { get { _connBar.UpdateLayout(); return ConnBarXOf(_redoBtn); } }
        internal double GuiTestCommentBtnX { get { _connBar.UpdateLayout(); return ConnBarXOf(_commentBtn); } }

        private double ConnBarXOf(FrameworkElement el)
        {
            if (_connBar == null || el == null) return 0;
            return el.TranslatePoint(new Point(0, 0), _connBar).X;
        }

        /// <summary>探针：命令栏动作钮按视觉 X 从左到右的短名（2026-11-06 用户裁定「打开脚本/
        /// 保存移到右端、执行/预估/实际/结果区放到前面」——锁两簇对调后的顺序）。</summary>
        internal string GuiTestConnBarActionOrder
        {
            get
            {
                if (_connBar == null) return "";
                _connBar.UpdateLayout();
                var items = new[]
                {
                    new { Name = "执行", El = (FrameworkElement)_execBtn },
                    new { Name = "预估", El = (FrameworkElement)_planEstBtn },
                    new { Name = "实际", El = (FrameworkElement)_planExecBtn },
                    new { Name = "结果区", El = (FrameworkElement)_resultBtn },
                    new { Name = "撤销", El = (FrameworkElement)_undoBtn },
                    new { Name = "重做", El = (FrameworkElement)_redoBtn },
                    new { Name = "注释", El = (FrameworkElement)_commentBtn },
                    new { Name = "格式化", El = (FrameworkElement)_formatBtn },
                    new { Name = "打开", El = (FrameworkElement)_openScriptBtn },
                    new { Name = "保存", El = (FrameworkElement)_saveScriptBtn },
                };
                Array.Sort(items, (a, b) => ConnBarXOf(a.El).CompareTo(ConnBarXOf(b.El)));
                return string.Join(",", Array.ConvertAll(items, i => i.Name));
            }
        }

        /// <summary>探针：命令栏图标钮实际尺寸（2026-11-08 紧凑裁定：统一 24×24，内边距 4）。</summary>
        internal string GuiTestConnBarIconMetrics
        {
            get
            {
                if (_connBar == null) return "";
                _connBar.UpdateLayout();
                var items = new[]
                {
                    new { Name = "执行", El = (FrameworkElement)_execBtn },
                    new { Name = "预估", El = (FrameworkElement)_planEstBtn },
                    new { Name = "实际", El = (FrameworkElement)_planExecBtn },
                    new { Name = "结果区", El = (FrameworkElement)_resultBtn },
                    new { Name = "撤销", El = (FrameworkElement)_undoBtn },
                    new { Name = "重做", El = (FrameworkElement)_redoBtn },
                    new { Name = "注释", El = (FrameworkElement)_commentBtn },
                    new { Name = "格式化", El = (FrameworkElement)_formatBtn },
                    new { Name = "打开", El = (FrameworkElement)_openScriptBtn },
                    new { Name = "保存", El = (FrameworkElement)_saveScriptBtn },
                };
                return string.Join(",", Array.ConvertAll(items, i => i.Name + ":"
                    + i.El.ActualWidth.ToString("0") + "x" + i.El.ActualHeight.ToString("0")));
            }
        }

        /// <summary>探针：保存钮右缘到命令栏右缘的间距（右端文件簇贴右缘；应=命令栏右内边距 10）。</summary>
        internal double GuiTestSaveScriptBtnRightGap
        {
            get
            {
                if (_connBar == null || _saveScriptBtn == null) return -1;
                _connBar.UpdateLayout();
                return _connBar.ActualWidth - (ConnBarXOf(_saveScriptBtn) + _saveScriptBtn.ActualWidth);
            }
        }

        /// <summary>探针：四枚执行组图标常显（用户裁定「常显不收纳」——2026-11-06 起在左簇）。</summary>
        internal bool GuiTestConnBarRightGroupVisible
        {
            get
            {
                return _execBtn.Visibility == Visibility.Visible
                    && _planEstBtn.Visibility == Visibility.Visible
                    && _planExecBtn.Visibility == Visibility.Visible
                    && _resultBtn.Visibility == Visibility.Visible;
            }
        }

        /// <summary>探针：命令栏右端直接右锚的文字块内容拼接（应恒为空——2026-11-06 用户裁定
        /// 「不要在结果区按钮后面显示任何信息」）。</summary>
        internal string GuiTestConnBarRightText
        {
            get
            {
                var row = _connBar != null ? _connBar.Child as DockPanel : null;
                if (row == null) return "";
                var sb = new System.Text.StringBuilder();
                foreach (UIElement el in row.Children)
                {
                    var t = el as TextBlock;
                    if (t != null && DockPanel.GetDock(t) == Dock.Right) sb.Append(t.Text);
                }
                return sb.ToString();
            }
        }

        /// <summary>探针：命令栏右锚图标钮数量（2026-11-06 两簇对调后=2：打开/保存文件钮）。</summary>
        internal int GuiTestConnBarRightButtonCount
        {
            get
            {
                var row = _connBar != null ? _connBar.Child as DockPanel : null;
                if (row == null) return 0;
                int n = 0;
                foreach (UIElement el in row.Children)
                    if (el is Border && DockPanel.GetDock(el) == Dock.Right) n++;
                return n;
            }
        }

        /// <summary>探针：注释图标结构（SSMS 款双色段落：灰行段数+绿行段数）。</summary>
        internal string GuiTestCommentIconGlyph
        {
            get { return CountFigures(_commentIconGray.Data) + "+" + CountFigures(_commentIconGreen.Data); }
        }

        /// <summary>探针：注释图标绿行画刷（应随主题取 SuccessGreen）。</summary>
        internal Brush GuiTestCommentIconGreenBrush { get { return _commentIconGreen.Stroke; } }

        /// <summary>探针：撤销/重做钮可用态（无历史=false；禁用=Opacity 0.4+TextTertiary）。</summary>
        internal bool GuiTestUndoEnabled { get { return _undoBtn.IsEnabled; } }
        internal bool GuiTestRedoEnabled { get { return _redoBtn.IsEnabled; } }
        internal double GuiTestUndoOpacity { get { return _undoBtn.Opacity; } }
        internal Brush GuiTestUndoIconBrush { get { return _undoIcon.Stroke; } }
        internal Brush GuiTestRedoIconBrush { get { return _redoIcon.Stroke; } }
        internal System.Windows.Controls.Border GuiTestUndoBtn { get { return _undoBtn; } }
        internal System.Windows.Controls.Border GuiTestRedoBtn { get { return _redoBtn; } }
        internal System.Windows.Shapes.Path GuiTestUndoIcon { get { return _undoIcon; } }
        internal System.Windows.Shapes.Path GuiTestRedoIcon { get { return _redoIcon; } }
        internal string GuiTestUndoRedoTips { get { return (_undoBtn.ToolTip as string) + "|" + (_redoBtn.ToolTip as string); } }

        /// <summary>探针：撤销/重做字形几何外接框（2026-11-08 紧凑裁定：undo-2/redo-2 约
        /// 11×11 见方；旧扁宽弧为 12×7）。</summary>
        internal string GuiTestUndoRedoGlyphBounds
        {
            get
            {
                Func<Geometry, string> box = g =>
                {
                    var b = g.Bounds;
                    return b.Width.ToString("0.0") + "x" + b.Height.ToString("0.0");
                };
                return box(_undoIcon.Data) + "|" + box(_redoIcon.Data);
            }
        }

        /// <summary>探针：命令栏图标钮内边距（紧凑裁定 4,4,4,4 → 钮 24×24）。</summary>
        internal string GuiTestConnBarIconPadding { get { return _undoBtn.Padding.ToString(); } }

        /// <summary>探针：走与按钮点击同一条动作链（不做鼠标事件合成）。</summary>
        internal void GuiTestClickUndo() { UndoEdit(); }
        internal void GuiTestClickRedo() { RedoEdit(); }

        /// <summary>探针：清空活动编辑器的 undo/redo 栈（宿主内 Text= 会留下一条可撤销单元；
        /// 测试要“无历史”基线时显式清，不依赖 Text= 的副作用）。</summary>
        internal void GuiTestClearUndo()
        {
            if (_editor == null) return;
            _editor.IsUndoEnabled = false;
            _editor.IsUndoEnabled = true;
            RefreshUndoRedo();
        }

        private static int CountFigures(Geometry g)
        {
            return g.GetFlattenedPathGeometry().Figures.Count;
        }

        /// <summary>探针：执行钮控件本体（父子链归属断言用）。</summary>
        internal Border GuiTestExecBtn { get { return _execBtn; } }

        /// <summary>探针：页签源文件路径（保存脚本写回/另存回归用）。</summary>
        internal string GuiTestTabSourcePathAt(int i) { return i >= 0 && i < _tabs.Count ? _tabs[i].SourcePath : null; }

        /// <summary>探针：离屏构建端点卡片内容并拍平（行文字|，分隔线 -|）。</summary>
        internal string GuiTestEndpointMenuText
        {
            get
            {
                var panel = new StackPanel();
                BuildConnMenuContent(panel, _state.Snapshot());
                return FlattenConnMenuPanel(panel);
            }
        }

        /// <summary>探针：离屏构建数据库列表菜单并拍平（异步库列表停在「加载中…」占位）。</summary>
        internal string GuiTestDbMenuText
        {
            get { return AppendMenuItems(BuildDbMenu(_state.Snapshot()).Items, new System.Text.StringBuilder()).ToString(); }
        }

        private static System.Text.StringBuilder AppendMenuItems(ItemCollection items, System.Text.StringBuilder sb)
        {
            foreach (var it in items)
            {
                var mi = it as MenuItem;
                if (mi != null)
                {
                    sb.Append(mi.Header).Append('|');
                    if (mi.HasItems) { sb.Append('['); AppendMenuItems(mi.Items, sb); sb.Append(']'); }
                }
                else if (it is Separator) sb.Append("-|");
            }
            return sb;
        }

        /// <summary>端点卡片内容拍平（段头=标题|右上动作|；行=文字|；分隔线=-|）。</summary>
        private static string FlattenConnMenuPanel(StackPanel panel)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var child in panel.Children)
            {
                var b = child as Border;
                if (b != null && b.Child is Grid grid)   // 段头：标题 +（Border 包的）「全部断开」
                {
                    foreach (var el in grid.Children)
                    {
                        var t1 = el as TextBlock;
                        if (t1 != null) { sb.Append(t1.Text).Append('|'); continue; }
                        var t2 = (el as Border) != null ? ((Border)el).Child as TextBlock : null;
                        if (t2 != null) sb.Append(t2.Text).Append('|');
                    }
                    continue;
                }
                if (b != null && b.Child is DockPanel dock)   // 行：状态文字（图标无文字）
                {
                    foreach (var el in dock.Children.OfType<TextBlock>()) sb.Append(el.Text).Append('|');
                    continue;
                }
                if (child is Separator) { sb.Append("-|"); continue; }
                var tb = child as TextBlock;
                if (tb != null) sb.Append(tb.Text).Append('|');
            }
            return sb.ToString();
        }

        /// <summary>探针：开/关端点卡片（连接管理段已并入）。</summary>
        internal void GuiTestToggleConnManager() { ToggleEndpointMenu(); }

        /// <summary>探针：端点卡片当前态（含内嵌管理段）。</summary>
        internal bool GuiTestConnManagerOpen { get { return _connMenu != null && _connMenu.IsOpen; } }

        /// <summary>探针：端点卡片全部文案（端点行/动作行/段头/页签行/树行；未开=""）。</summary>
        internal string GuiTestConnManagerText
        {
            get { return _connMenuPanel == null ? "" : FlattenConnMenuPanel(_connMenuPanel); }
        }

        /// <summary>探针：管理弹层里断开指定页签（=点该行断链图标同路径）。</summary>
        internal void GuiTestConnManagerDisconnectTab(int i)
        {
            if (i >= 0 && i < _tabs.Count) DisconnectTabFromManager(_tabs[i]);
        }

        /// <summary>探针：管理弹层「全部断开」页签。</summary>
        internal void GuiTestConnManagerDisconnectAllTabs() { DisconnectAllTabs(); }

        /// <summary>探针：管理弹层断开指定浏览连接 / 全部浏览连接。</summary>
        internal void GuiTestConnManagerDisconnectBrowse(string key) { DisconnectBrowseFromManager(key); }
        internal void GuiTestConnManagerDisconnectAllBrowse() { DisconnectAllBrowse(); }

        /// <summary>探针：连接卡断开本页连接行可用态（仅活动页签已连接时为 true）。</summary>
        internal bool GuiTestConnDisconnectVisible { get { return _connDisconnectAvailable; } }

        /// <summary>探针：端点胶囊本体（结构归属断言用）。</summary>
        internal Border GuiTestConnPill { get { return _connPill; } }

        /// <summary>探针：两枚胶囊的固定总宽容器（七次裁定：总宽断言用）。</summary>
        internal StackPanel GuiTestConnPillHost { get { return _connPillHost; } }

        /// <summary>探针：覆盖胶囊总宽（离屏比较候选值；默认 ConnPillsTotalWidth）。</summary>
        internal void GuiTestSetConnPillsTotalWidth(double width)
        {
            _connPillsTotal = Math.Max(ConnPillGap, width);
            LayoutConnPills();
        }

        /// <summary>探针：点击端点胶囊（=开/关端点列表菜单）。</summary>
        internal void GuiTestClickEndpointPill() { ToggleEndpointMenu(); }

        /// <summary>探针：点击数据库胶囊（=开/关库列表菜单；未连接=胶囊隐藏不吃点击）。</summary>
        internal void GuiTestClickDbPill() { ToggleDbMenu(); }

        /// <summary>探针：数据库胶囊本体（结构归属/隐藏态断言用）。</summary>
        internal Border GuiTestConnDbPill { get { return _connDbPill; } }

        /// <summary>探针：连接菜单当前态（端点卡片/库菜单任一开着）。</summary>
        internal bool GuiTestConnMenuOpen
        {
            get { return (_connMenu != null && _connMenu.IsOpen) || (_dbMenu != null && _dbMenu.IsOpen); }
        }

        /// <summary>探针：路径栏行首状态图标形态（star=已连接实心星 / plug=未连接插头 / plug-broken=断开红插头）。</summary>
        internal string GuiTestConnStateGlyph
        {
            get { return _connIconState == 1 ? "star" : _connIconState == 2 ? "plug-broken" : "plug"; }
        }

        /// <summary>探针：状态图标是否实心（五角星=Fill 填充；插头=纯线稿）。</summary>
        internal bool GuiTestConnStateIconFilled { get { return _connStateIcon.Fill != null; } }

        /// <summary>探针：状态图标画刷（星取 Fill，插头取 Stroke）。</summary>
        internal Brush GuiTestConnStateIconBrush { get { return _connStateIcon.Fill ?? _connStateIcon.Stroke; } }

        /// <summary>探针：连接卡断链图标边长（<16 断言「改小」）。</summary>
        internal double GuiTestConnDisconnectIconSize
        {
            get { return Math.Max(_connDisconnectIcon.Width, _connDisconnectIcon.Height); }
        }

        /// <summary>探针：路径栏库名画刷（着色断言）。</summary>
        internal Brush GuiTestConnDbBrush { get { return _connDbText.Foreground; } }

        /// <summary>探针：点击路径栏断链图标（=断开活动页签连接）。</summary>
        internal void GuiTestClickConnDisconnect() { var _ = DisconnectCurrentAsync(); }

        /// <summary>探针：设置页签执行态（回归「全部断开跳过执行中页签」）。</summary>
        internal void GuiTestSetTabExecuting(int i, bool v)
        {
            if (i >= 0 && i < _tabs.Count) _tabs[i].Executing = v;
        }

        /// <summary>探针：向结果区注入一条样例批次（暗黑像素断言用——网格有内容才可采样）。
        /// 2026-11-05 起先落 Session 结算（真实 F5 收尾同口径）再 UI 显示——切页签重挂才有内容。</summary>
        internal void GuiTestShowSampleResult()
        {
            var batch = new SqlBatchResult
            {
                Ok = true,
                ElapsedMs = 3,
                Sets = { new SqlResultSet { Columns = { "a" }, Rows = { new List<string> { "1" } } } },
                Messages = { "(1 行受影响)" },
            };
            var t = ActiveTabOrNull();
            if (t != null && t.Session != null) t.Session.GuiTestSettleBatch(batch, "SELECT 1");
            ShowResult(batch, "SELECT 1");
        }

        /// <summary>探针：补全弹窗当前态。</summary>
        internal bool GuiTestCompletionOpen { get { return _completion != null && _completion.IsOpen; } }

        // ── GuiTest：参数信息弹窗（--plugpaneprobe/STA 测试断言口）──

        internal bool GuiTestParamHintOpen { get { return _paramHint != null && _paramHint.IsOpen; } }

        /// <summary>探针：参数信息首行 Run 文本序列（当前参包裹 **…**——数据级断言当前参加粗）。</summary>
        internal string GuiTestParamHintTexts { get { return _paramHint != null ? _paramHint.GuiTestHintTexts : "(closed)"; } }

        /// <summary>探针：参数信息第二行元信息（Kind · 架构 · N 参数（· → 返回 type））。</summary>
        internal string GuiTestParamHintMeta { get { return _paramHint != null ? _paramHint.GuiTestHintMeta : "(closed)"; } }

        /// <summary>探针：Ctrl+Shift+Space 等价（清 Esc 重开键 + 强制重评）。</summary>
        internal void GuiTestParamHintForce() { _paramHintClosedAt = -1; EvaluateParamHint(); }

        /// <summary>探针：Esc 等价（走真实键盘路由分支——合成 KeyEventArgs 太重，直调分支体）。</summary>
        internal void GuiTestParamHintEsc()
        {
            if (_paramHint != null && _paramHint.IsOpen && (_completion == null || !_completion.IsOpen))
            {
                _paramHintClosedAt = _paramHintShownName;
                CloseParamHint("esc");
            }
        }

        // ── GuiTest：编辑器悬停（F3，探针 A3 / STA 测试断言口）──

        internal bool GuiTestHoverOpen { get { return _hoverPopup != null && _hoverPopup.IsOpen; } }

        /// <summary>探针：悬停待显示偏移（-1=无——450ms 延迟窗内非空）。</summary>
        internal int GuiTestHoverPendingOffset { get { return _hoverPendingOffset; } }

        /// <summary>探针：悬停已显示词首偏移（-1=无）。</summary>
        internal int GuiTestHoverShownOffset { get { return _hoverShownOffset; } }

        /// <summary>探针：悬停卡片文本（标题｜副标题｜正文行）。</summary>
        internal string GuiTestHoverTexts { get { return _hoverPopup != null ? _hoverPopup.GuiTestTexts : "(closed)"; } }

        /// <summary>探针：悬停卡片正文行（异步补行断言用）。</summary>
        internal List<string> GuiTestHoverLines
        {
            get { return _hoverPopup != null ? _hoverPopup.GuiTestLines : new List<string>(); }
        }

        /// <summary>探针：字符偏移的格中心（MapPointToOffset 正例输入——不依赖真实鼠标）。</summary>
        internal Point GuiTestCharCenter(int offset)
        {
            if (_editor == null || string.IsNullOrEmpty(_editor.Text)) return new Point(0, 0);
            int i = Math.Max(0, Math.Min(offset, _editor.Text.Length - 1));
            var m = VisualMetrics;
            if (m != null)
            {
                var box = m.VisualCharBox(i);
                if (!box.IsEmpty) return new Point(box.Left + box.Width / 2, box.Top + Math.Max(1, box.Height) / 2);
            }
            var a = _editor.GetRectFromCharacterIndex(i);
            var b = _editor.GetRectFromCharacterIndex(i, true);
            return new Point((a.Left + b.Right) / 2, a.Top + Math.Max(1, a.Height) / 2);
        }

        /// <summary>探针：鼠标点 → 偏移（词矩形校验路径——空白/词外应 -1）。</summary>
        internal int GuiTestMapPoint(Point p) { return MapPointToOffset(p); }

        /// <summary>探针：喂悬停（状态机入口——同词不重置延迟可断言）。</summary>
        internal void GuiTestFeedHover(int offset) { FeedHover(offset); }

        /// <summary>探针：跳过 450ms 延迟直接显示（=计时器到点分支体）。</summary>
        internal void GuiTestShowHoverNow(int offset) { ShowHover(offset); }

        /// <summary>探针：计时器到点（泵不到定时器时的等价路径）。</summary>
        internal void GuiTestFlushHoverTimer()
        {
            if (_hoverTimer != null) _hoverTimer.Stop();
            if (_alive && _hoverPendingOffset >= 0) ShowHover(_hoverPendingOffset);
        }

        /// <summary>探针：悬停延迟毫秒（450ms 方案值）。</summary>
        internal int GuiTestHoverDelayMs { get { return HoverDelayMs; } }

        /// <summary>探针：Esc 等价（关悬停卡片）。</summary>
        internal void GuiTestHoverEsc() { CloseHover("esc"); }

        /// <summary>探针：宽限关窗计时中（离开词元后的 300ms 过渡窗）。</summary>
        internal bool GuiTestHoverClosePending { get { return HoverClosePending; } }

        internal int GuiTestHoverGraceMs { get { return HoverCloseGraceMs; } }

        /// <summary>探针：指针进入/离开卡片（走 SqlHoverPopup 真实处理器与事件订阅）。</summary>
        internal void GuiTestHoverPointerEnter() { if (_hoverPopup != null) _hoverPopup.GuiTestPointerEnter(); }

        internal void GuiTestHoverPointerLeave() { if (_hoverPopup != null) _hoverPopup.GuiTestPointerLeave(); }

        /// <summary>探针：在卡片上发真实滚轮事件（ScrollViewer 命中 → 正文滚动）。</summary>
        internal void GuiTestHoverWheel(int delta) { if (_hoverPopup != null) _hoverPopup.GuiTestWheel(delta); }

        internal double GuiTestHoverScrollOffset { get { return _hoverPopup != null ? _hoverPopup.GuiTestScrollOffset : 0; } }

        internal double GuiTestHoverScrollableHeight { get { return _hoverPopup != null ? _hoverPopup.GuiTestScrollableHeight : 0; } }

        /// <summary>探针：卡片正文行结构（Field/Section/Column/ForeignKey… 排版分组断言）。</summary>
        internal string GuiTestHoverRowKinds { get { return _hoverPopup != null ? _hoverPopup.GuiTestRowKinds : ""; } }

        /// <summary>探针：字段行 label=value（结构化行与 Lines 同步断言）。</summary>
        internal string GuiTestHoverRowLabels { get { return _hoverPopup != null ? _hoverPopup.GuiTestRowLabels : ""; } }

        internal double GuiTestHoverMinWidth { get { return _hoverPopup != null ? _hoverPopup.GuiTestMinWidth : 0; } }

        internal double GuiTestHoverShellWidth { get { return _hoverPopup != null ? _hoverPopup.GuiTestShellWidth : 0; } }

        internal double GuiTestHoverVerticalBarWidth { get { return _hoverPopup != null ? _hoverPopup.GuiTestVerticalBarWidth : 0; } }

        /// <summary>探针：宽限时间到（不真等 300ms 的等价路径；无未决宽限=无操作）。</summary>
        internal void GuiTestHoverFlushCloseTimer()
        {
            bool pending = HoverClosePending;
            if (_hoverCloseTimer != null) _hoverCloseTimer.Stop();
            if (pending && _alive && !_hoverPointerInPopup) HideHoverPopup(_hoverCloseReason);
        }

        /// <summary>探针：关闭原因流水尾部（悬停关闭条件取证）。</summary>
        internal List<string> GuiTestCloseLogTail(int n)
        {
            return _closeLog.Skip(Math.Max(0, _closeLog.Count - Math.Max(0, n))).ToList();
        }

        // ── GuiTest：片段停靠位（F5，探针 A5 / STA 测试断言口）──

        internal bool GuiTestSnippetActive { get { return _snippet != null && !_snippet.Ended; } }

        /// <summary>探针：停靠位清单（"start+len[已消费]" 用 "," 连接）。</summary>
        internal string GuiTestSnippetStops
        {
            get
            {
                if (_snippet == null) return "(none)";
                return string.Join(",", _snippet.Stops.Select(st =>
                    st.Start + "+" + st.Length + (st.Consumed ? "x" : "")));
            }
        }

        /// <summary>探针：当前停靠位区间（"start+len"；无=(none)）。</summary>
        internal string GuiTestSnippetCurrent
        {
            get
            {
                var cur = _snippet != null ? _snippet.Current : null;
                return cur != null ? cur.Start + "+" + cur.Length : "(none)";
            }
        }

        internal int GuiTestSnippetFinalCaret { get { return _snippet != null ? _snippet.FinalCaret : -1; } }

        /// <summary>探针：模拟键入一个字符（SelectedText 赋值=选区替换/Live Typing 同路径；
        /// 裸 TextBox 程序插入后光标停在插入起点，这里显式前移一位复现键盘输入）。</summary>
        internal void GuiTestTypeChar(char c)
        {
            if (_editor == null) return;
            int start = _editor.SelectionStart;
            _editor.SelectedText = c.ToString();
            _editor.CaretIndex = Math.Min(start + 1, _editor.Text.Length);
        }

        /// <summary>探针：跳过 120ms 打字防抖直跑非强制评估（自动触发链路）。</summary>
        internal void GuiTestFlushCompletionDebounce()
        {
            if (_editDebounce != null) _editDebounce.Stop();
            if (_alive && !_imeComposing) EvaluateCompletionCore(force: false);
        }

        internal void GuiTestEndSnippet() { EndSnippetSession("probe"); }

        // ── GuiTest：静态检查（F6，探针 A6 / STA 测试断言口）──

        internal bool GuiTestLintEnabled { get { return _lintEnabled; } }

        internal void GuiTestSetLintEnabled(bool on)
        {
            if (_lintEnabled == on) return;
            _lintEnabled = on;
            SetLintActive(on);
        }

        internal int GuiTestLintCount
        {
            get
            {
                var tab = ActiveTabOrNull();
                return tab != null && tab.LintFindings != null ? tab.LintFindings.Count : -1;
            }
        }

        /// <summary>探针：检查发现清单（"规则:start+len[*可修]" 逗号连接）。</summary>
        internal string GuiTestLintRanges
        {
            get
            {
                var tab = ActiveTabOrNull();
                if (tab == null || tab.LintFindings == null) return "(none)";
                return string.Join(",", tab.LintFindings.Select(f =>
                    f.RuleId + ":" + f.Start + "+" + f.Length + (f.HasFix ? "*" : "")));
            }
        }

        /// <summary>探针：本轮分析已结算（LintDone==LintSeq）。</summary>
        internal bool GuiTestLintSettled
        {
            get { var tab = ActiveTabOrNull(); return tab != null && tab.LintDone == tab.LintSeq; }
        }

        /// <summary>探针：跳过 600ms 防抖直跑分析（自动触发链路；结果异步写回，需泵 dispatcher）。</summary>
        internal void GuiTestFlushLintDebounce()
        {
            if (_lintDebounce != null) _lintDebounce.Stop();
            if (_alive) RunLintAsync();
        }

        internal bool GuiTestApplyQuickFix() { return ApplyQuickFix(); }

        internal bool GuiTestNextLintIssue() { return JumpNextLintIssue(); }

        internal int GuiTestOverlayLintCount { get { return _overlay != null ? _overlay.GuiTestLintCount : -1; } }

        internal int GuiTestGutterLintLines { get { return _gutter != null ? _gutter.GuiTestLintLineCount : -1; } }

        /// <summary>探针：提交弹窗当前选中条目（Tab 等价路径——InsertCompletionItem 落盘复现）。</summary>
        internal string GuiTestCommitCompletion()
        {
            if (_completion == null || !_completion.IsOpen) return "(closed)";
            var item = _completion.CommitSelected();   // 触发 InsertCompletionItem
            return item != null ? item.InsertText ?? item.Title : "(no-item)";
        }

        /// <summary>探针：弹窗首行渲染文字（空=DataTemplate 绑定失败——字段坑闭环）。</summary>
        internal string GuiTestCompletionFirstRow
        {
            get { return _completion != null && _completion.IsOpen ? _completion.GuiTestFirstRowText : "(closed)"; }
        }

        /// <summary>探针：弹窗当前选中条目标题（选中保持回归用）。</summary>
        internal string GuiTestCompletionSelected
        {
            get { return _completion != null && _completion.IsOpen ? _completion.GuiTestSelectedTitle : "(closed)"; }
        }

        /// <summary>探针：IME 组合旗标与待复核旗标（组合期测试取证）。</summary>
        internal string GuiTestImeState { get { return "composing=" + (_imeComposing ? 1 : 0) + " pending=" + (_pendingComposeCheck ? 1 : 0); } }

        /// <summary>探针：关窗原因流水（";"连接；弹窗闪动取证）。</summary>
        internal string GuiTestCloseLog { get { return string.Join(";", _closeLog.ToArray()); } }

        /// <summary>探针：清关窗流水。</summary>
        internal void GuiTestResetCloseLog() { _closeLog.Clear(); }

        /// <summary>探针：弹窗过滤后首条目标题（数据模型级——无窗测试容器不生成）。</summary>
        internal string GuiTestCompletionFirstItem
        {
            get { return _completion != null && _completion.IsOpen ? _completion.GuiTestFirstItemTitle : "(closed)"; }
        }

        /// <summary>探针：弹窗键盘移动选中（↑↓ 等价路径）。</summary>
        internal void GuiTestMoveCompletionSelection(int delta)
        {
            if (_completion != null && _completion.IsOpen) _completion.GuiTestMoveSelection(delta);
        }

        /// <summary>探针：强制触发一次补全（Ctrl+Space 等价）。</summary>
        internal void GuiTestForceCompletion() { EvaluateCompletion(force: true); }

        /// <summary>探针：覆盖层渲染诊断。</summary>
        internal string GuiTestOverlayDiag { get { return _overlay != null ? _overlay.GuiTestDiag : "no-overlay"; } }

        // ── 自绘制表位几何探针（2026-11-08）──

        /// <summary>探针：视觉制表位宽（=4×空格步进）。</summary>
        internal double GuiTestTabWidth { get { return _overlay != null ? _overlay.GuiTestTabWidth : -1; } }
        /// <summary>探针：原生制表位宽（WPF 写死 4em——对照组）。</summary>
        internal double GuiTestNativeTabWidth { get { return _overlay != null ? _overlay.GuiTestNativeTabWidth : -1; } }
        internal double GuiTestSpaceAdvance { get { return _overlay != null ? _overlay.GuiTestSpaceAdvance : -1; } }
        internal double GuiTestVisualX(int offset) { return _overlay != null ? _overlay.GuiTestVisualX(offset) : -1; }
        internal Rect GuiTestVisualCaretRect(int offset) { return _overlay != null ? _overlay.GuiTestVisualCaretRect(offset) : Rect.Empty; }
        internal int GuiTestVisualHitTest(Point p) { return _overlay != null ? _overlay.GuiTestHitTest(p) : -1; }
        internal void GuiTestVerticalMove(Key key, bool extend)
        {
            if (_editor != null && _overlay != null && _overlay.Metrics.HasTabs) MoveCaretVertical(_editor, key, extend);
        }
        internal void GuiTestSetComposition(bool composing, string text)
        {
            if (_overlay != null) _overlay.SetComposition(composing, text);
        }
        internal double GuiTestCompositionWidth { get { return _overlay != null ? _overlay.GuiTestCompositionWidth : -1; } }

        /// <summary>探针：当前幽灵建议文本（空=无）。</summary>
        internal string GuiTestGhostText { get { return _ghostText ?? ""; } }

        // ── AI 增强探针（F7，2026-11-07）──

        /// <summary>探针：advisor 是否已实例化（关闭/无通道=必须 false——零请求断言）。</summary>
        internal bool GuiTestAdvisorActive { get { return _advisor != null; } }

        internal void GuiTestSetAiSuggestions(bool on) { SetAiSuggestions(on); }
        internal void GuiTestSetAiModel(string key, string variant) { SetAiModel(key, variant); }
        internal void GuiTestSetAiThinking(bool on) { SetAiThinking(on); }

        /// <summary>探针：跳过 350ms 防抖立即要一条幽灵（走真实 Notify+RequestNow 门链）。</summary>
        internal void GuiTestAskGhostNow()
        {
            if (!_aiSuggestionsOn || _editor == null) return;
            EnsureAdvisor();
            if (_advisor == null) return;
            bool channelReady = false;
            try { channelReady = SqlWorkbench.LlmReady; } catch (TypeLoadException) { }
            _advisor.Notify(_editor.Text, _editor.CaretIndex,
                aiEnabled: true, channelReady: channelReady,
                imeComposing: false, popupOpen: false, executing: false, paneVisible: true);
            _advisor.RequestNow();
        }

        /// <summary>探针：回显开关当前态。</summary>
        internal bool GuiTestEchoOn { get { return _echoToolResults; } }
        internal SqlServerTree GuiTestTree { get { return _tree; } }

        /// <summary>探针用：直开连接弹窗（不走 OpenConnectionDialog 的吞异常 catch——
        /// 渲染路径的异常要原样冒给探针），Loaded 即自动关。</summary>
        internal void GuiTestOpenDialog()
        {
            var dlg = new SqlConnectionDialog(null)
            {
                Owner = Application.Current != null ? Application.Current.MainWindow : null,
                GuiTestAutoClose = true,
            };
            dlg.ShowDialog();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 工作台左栏服务器树（VS Code mssql 式 UI，2026-10-23 用户裁定四组，2026-10-29
    /// 定序：表/视图/可编程性/同义词；搜索=右键组节点菜单「搜索…」弹输入窗，只过滤该组——
    /// 弃常驻过滤框，三稿裁定）。
    /// 结构：服务器档案（展开符=细线 >，在线染绿；未连=头部灰 > 占位——2026-10-28 两轮裁定：
    /// 圆点退役→三角→线条形回参考图）→ 数据库（当前库不加标记点，选行高亮即态）→ 四组
    /// （子层展开有纵向树线贯穿，位置=父行展开符中线，随层累加）。
    /// 字色（2026-10-28 用户裁定「统一左栏字体颜色」）：全树一律 TextPrimary 近黑——
    /// 原先组头中灰/数据行近黑的深浅混排在展开子树时读感杂（用户实录「打开子树变成
    /// 黑体字」），层级感交由缩进+图标+字号承担。全局令牌不动（页签/工具条/菜单同令牌）。
    /// 节点图标（2026-10-28 用户裁定：参 VS mssql 对象资源管理器）：全部行头 [展开列][图标][文字]
    /// ——服务器=机架、数据库=圆柱、表/视图=网格（顶带/左列淡填充区分）、键=钥匙、
    /// 触发器=闪电、同义词=链环、可编程性=齿轮、过程/函数/序列/列/索引=钢蓝线性件；
    /// 组头与成员同款（VS Code mssql 同法），见 MakeTreeIcon。
    /// （表→每表 列/键/索引/触发器；视图→列；同义词→叶(基对象 tooltip)；可编程性→
    /// 存储过程/标量函数/表值函数/序列）。全懒加载（共享连接 quiet 查询，3-part naming 不改会话库）。
    /// 组过滤：右键「搜索…」输入子串（忽略大小写）→ 该组重载为命中项，组头显示 "[词] (命中/总数)"；
    /// 「清除搜索」还原。双击：表/视图/同义词=编辑器追加 SELECT TOP 100（三段式限定名）、
    /// 存储过程=EXEC 桩。连接/断开/切换库走 SqlPaneState；弹窗与语句注入交给面板（事件外抛）。
    /// </summary>
    public sealed class SqlServerTree : Grid
    {
        public event Action AddConnectionRequested;
        /// <summary>档案表变更（删除后）——面板端点平铺条要重读档案。</summary>
        public event Action ProfilesChanged;
        public event Action<SqlProfile> EditProfileRequested;
        public event Action<SqlProfile> ConnectProfileRequested;
        /// <summary>断开指定档案的**浏览连接**（2026-10-29 裁定：左树连接独立于查询页签，
        /// 断开不影响任何页签连接；页签自己的连接走路径栏）。</summary>
        public event Action<SqlProfile> DisconnectProfileRequested;
        /// <summary>树发起查询文本/新建查询（2026-10-29）：携带行所属档案+库，面板据此决定
        /// 追加到同目标的活动页签还是新开页签（自动连接该目标）。Text=null 表示纯新建查询。</summary>
        public event Action<SqlQueryTextRequest> QueryTextRequested;
        /// <summary>查看定义（2026-10-28 方案 §5）：对象行右键→面板取定义开新页签。Session=该行
        /// 所属档案的会话（他档行用自己的连接查——多会话语义；空回退本树 _state）。</summary>
        public event Action<SqlViewDefRequest> ViewDefinitionRequested;
        /// <summary>隐藏左栏点击（2026-11-05 用户裁定：取消自动隐藏/图钉，按钮改为隐藏）——
        /// 列宽收 0 的显隐语义归面板，树只报点击；恢复入口在编辑器页签条左端。</summary>
        public event Action HideRequested;
        /// <summary>打开脚本文件（2026-10-31 二次裁定：入口=头行「新建连接」右侧）——
        /// 文件对话框与新页签载入归面板，树只报点击。</summary>
        public event Action OpenScriptRequested;
        /// <summary>设置（2026-10-31 二次裁定：入口=面板底部页脚行，会话列表面板设置同款）——
        /// 菜单内容与开关态归面板，树只报点击。</summary>
        public event Action SettingsRequested;

        private readonly SqlPaneState _state;
        /// <summary>档案在线态探询（面板注入）：0=未连 1=当前活动会话 2=另一会话在线（多开）。
        /// null=回退只看本树绑定会话（MatchesProfile）。绿点/双击/右键菜单三处消费——v4 多会话后
        /// 树只看当前会话会撒谎：连新库后旧连接绿点变灰=用户实录「连一个断一个」（实际都在线）。</summary>
        internal Func<SqlProfile, int> ProfileLiveState;
        /// <summary>档案→会话解析（面板注入）：他档在线行的子树懒加载用**它自己的连接**查
        /// （本树 _state 是当前会话——拿它查别的服务器会出错误数据）。null=不解析（他档行无子树）。</summary>
        internal Func<SqlProfile, SqlPaneState> ResolveProfileSession;
        private readonly TreeView _tree = new TreeView { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        private readonly List<ServerEntry> _servers = new List<ServerEntry>();
        private static readonly HashSet<string> SystemDbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "master", "model", "msdb", "tempdb" };
        private bool _disposed;
        private readonly DockPanel _headerRow;
        private readonly Border _headerBand;          // 头行带底（TabStripBg，与右侧工具条同带）
        private readonly TextBlock _title;
        private readonly System.Windows.Shapes.Path _hidePath;
        private readonly Border _hideBtn;
        private readonly Border _treeHostBorder;   // 树宿主（框线已按 2026-10-29 裁定置 0）
        private readonly System.Windows.Shapes.Path _addIconPath;       // 新建连接十字（ApplyTheme 复涂）
        private readonly System.Windows.Shapes.Path _refreshIconPath;   // 刷新双弧（ApplyTheme 复涂）
        private readonly Border _addBtn;             // 新建连接（打开脚本紧贴它右侧）
        private readonly System.Windows.Shapes.Path _openScriptPath;    // 打开脚本（2026-10-31 二次裁定：头行 + 之后）
        private readonly Border _openScriptBtn;
        private readonly System.Windows.Shapes.Path _settingsGearPath;  // 底部设置页脚齿轮
        private readonly TextBlock _settingsLabel;
        private readonly Border _settingsFooter;
        // 执行历史分区（2026-11-06）：行 4 面板 + 行 3 行分隔条；高度/折叠态持久化归 SqlPane。
        private readonly SqlHistoryPanel _historyPanel;
        private readonly GridSplitter _historySplit;
        /// <summary>历史区用户像素高（折叠期间记忆，展开还原——拖动/恢复路径更新）。</summary>
        private double _lastHistoryHeight = SqlHistoryPanel.DefaultHeight;

        /// <summary>历史区行高变化（拖动后；SqlPane 落盘 settings.json）。</summary>
        internal event Action<double> HistoryHeightChanged;
        /// <summary>历史区折叠态变化（用户点击；SqlPane 落盘 settings.json）。</summary>
        internal event Action<bool> HistoryCollapsedChanged;

        // 头行图标（2026-10-29 用户裁定「重绘，用 SVG」）：取 Lucide（ISC 许可）24 网格
        // 线稿按 2/3 缩到 16 网格——SVG path 语法 WPF Geometry.Parse 直吃。圆角端点/拐角同款。
        // 描边/拉伸与右侧工具行同族（SqlPane.IconStrokeWidth + Stretch.None）：原尺寸落笔，
        // 不再被 Stretch.Uniform 连描边一起放大（2026-10-29「这些按钮太粗了」）。
        /// <summary>隐藏左栏（Lucide panel-left-close 缩 16 网格：面板框 + 左分栏线 + 左指箭头）。</summary>
        private const string GeoSidebarClose = "M3.33,2 H12.67 A1.33,1.33 0 0 1 14,3.33 V12.67 A1.33,1.33 0 0 1 12.67,14 H3.33 A1.33,1.33 0 0 1 2,12.67 V3.33 A1.33,1.33 0 0 1 3.33,2 Z M6,2 V14 M10.67,10 L8.67,8 L10.67,6";

        /// <summary>新建连接（Lucide plus：几何正十字）。</summary>
        private const string GeoPlus = "M3.33,8 L12.67,8 M8,3.33 L8,12.67";

        /// <summary>刷新（Lucide refresh-cw：双半弧+双折角箭头，顺时针旋读法）。</summary>
        private const string GeoRefresh = "M2,8 A6,6 0 0 1 8,2 6.5,6.5 0 0 1 12.49,3.83 L14,5.33 M14,2 L14,5.33 L10.67,5.33 M14,8 A6,6 0 0 1 8,14 6.5,6.5 0 0 1 3.51,12.17 L2,10.67 M2,14 L2,10.67 L5.33,10.67";

        /// <summary>打开脚本（Lucide folder-open 缩 16 网格）：头行 ＋ 右侧的文档动作入口，
        /// 与 SSMS/DBeaver「New Query 旁 Open」一致。</summary>
        private const string GeoFolderOpen = "m4,9.33 l0.97,-1.93 A1.33,1.33 0 0 1 6.16,6.67 H13.33 a1.33,1.33 0 0 1 1.29,1.67 l-1.03,4 a1.33,1.33 0 0 1 -1.29,1 H2.67 a1.33,1.33 0 0 1 -1.33,-1.33 V3.33 a1.33,1.33 0 0 1 1.33,-1.33 h2.6 a1.33,1.33 0 0 1 1.13,0.6 l0.54,0.8 a1.33,1.33 0 0 0 1.11,0.6 H12 a1.33,1.33 0 0 1 1.33,1.33 v1.33";

        /// <summary>设置（Lucide settings 24 网格整体缩 2/3 到 16 网格；底部页脚行用）。</summary>
        private const string GeoGear = "M8.147,1.333 h-0.293 a1.333,1.333 0 0 0 -1.333,1.333 v0.12 a1.333,1.333 0 0 1 -0.667,1.153 l-0.287,0.167 a1.333,1.333 0 0 1 -1.333,0 l-0.1,-0.053 a1.333,1.333 0 0 0 -1.82,0.487 l-0.147,0.253 a1.333,1.333 0 0 0 0.487,1.82 l0.1,0.067 a1.333,1.333 0 0 1 0.667,1.147 v0.34 a1.333,1.333 0 0 1 -0.667,1.16 l-0.1,0.06 a1.333,1.333 0 0 0 -0.487,1.82 l0.147,0.253 a1.333,1.333 0 0 0 1.82,0.487 l0.1,-0.053 a1.333,1.333 0 0 1 1.333,0 l0.287,0.167 a1.333,1.333 0 0 1 0.667,1.153 V13.333 a1.333,1.333 0 0 0 1.333,1.333 h0.293 a1.333,1.333 0 0 0 1.333,-1.333 v-0.12 a1.333,1.333 0 0 1 0.667,-1.153 l0.287,-0.167 a1.333,1.333 0 0 1 1.333,0 l0.1,0.053 a1.333,1.333 0 0 0 1.82,-0.487 l0.147,-0.26 a1.333,1.333 0 0 0 -0.487,-1.82 l-0.1,-0.053 a1.333,1.333 0 0 1 -0.667,-1.16 v-0.333 a1.333,1.333 0 0 1 0.667,-1.16 l0.1,-0.06 a1.333,1.333 0 0 0 0.487,-1.82 l-0.147,-0.253 a1.333,1.333 0 0 0 -1.82,-0.487 l-0.1,0.053 a1.333,1.333 0 0 1 -1.333,0 l-0.287,-0.167 a1.333,1.333 0 0 1 -0.667,-1.153 V2.667 a1.333,1.333 0 0 0 -1.333,-1.333 z M8,10 a2,2 0 1 1 0,-4 a2,2 0 0 1 0,4 z";

        /// <summary>展开符几何（细线 > 右指，描边画法；展开时模板触发器旋 90°=˅ 向下——
        /// 2026-10-28 用户裁定（第二轮，参 SSMS 式参考图）：实心三角改回线条形）。
        /// 必须绕外接盒中心对称：Path(Stretch=None) 不归一化几何原点，非对称会致视觉物
        /// 偏移且旋转轴心歪（探针像素取证过）。</summary>
        private const string GeoChevron = "M1.5,1.5 L5,5 L1.5,8.5";

        /// <summary>行级展开符描边色（附加属性）：服务器行设在线绿（旧绿圆点的状态语义）；
        /// 未设=模板绑定 TargetNullValue 回退主题灰。模板 chev 以 FindAncestor(TreeViewItem)
        /// 绑定消费（chev 在展开钮模板里，TemplatedParent 指向的是 ToggleButton——首版踩坑）。</summary>
        internal static readonly DependencyProperty ExpanderStrokeProperty =
            DependencyProperty.RegisterAttached("ExpanderStroke", typeof(Brush), typeof(SqlServerTree), new PropertyMetadata(null));
        internal static void SetExpanderStroke(DependencyObject o, Brush value) { o.SetValue(ExpanderStrokeProperty, value); }

        /// <summary>探针断言用：头行行高（RowDefinition.ActualHeight，与工具行等高校验）。</summary>
        internal double GuiTestHeaderRowHeight
        {
            get { UpdateLayout(); return RowDefinitions[0].ActualHeight; }
        }

        private enum NodeKind { Server, SysDbGroup, Database, ListGroup, Container, Table, View, Leaf, Loading, ErrorInfo }

        private enum ListKind { None, Tables, Views, Synonyms, Procs, ScalarFuncs, TableFuncs, Sequences, Columns, Keys, Indexes, Triggers }

        /// <summary>过滤只作用于对象列表组（列/键/索引/触发器等小子组不过滤）。</summary>
        private static bool IsFilterable(ListKind k)
        {
            return k == ListKind.Tables || k == ListKind.Views || k == ListKind.Synonyms
                || k == ListKind.Procs || k == ListKind.ScalarFuncs || k == ListKind.TableFuncs
                || k == ListKind.Sequences;
        }

        private sealed class SqlNode
        {
            public NodeKind Kind;
            public string Text;
            public ServerEntry Server;
            public string Db;
            public string Schema, Name;
            public ListKind ListKind = ListKind.None;
            /// <summary>组过滤词（右键「搜索…」设置；空=不过滤）。只作用于可过滤组。</summary>
            public string Filter;
            public bool Loaded;
            public TreeViewItem Item;
            /// <summary>组头文字引用（头部=图标+文字 DockPanel 后，搜索过滤改字拿不到
            /// Header as TextBlock——建头时存这里，UpdateGroupHeader 消费）。</summary>
            public TextBlock HeaderBlock;
        }

        private sealed class ServerEntry
        {
            public SqlProfile Profile;
            public TreeViewItem Item;
            public List<TreeViewItem> DbItems = new List<TreeViewItem>();
            public bool Connected;
            /// <summary>0=未连 1=当前活动会话 2=另一会话在线（ProfileLiveState 口径）。</summary>
            public int LiveState;
            /// <summary>本行子树查询用的会话（多开下他档在线行=它自己的会话；当前行/未连=null→本树 _state）。</summary>
            public SqlPaneState Session;
            public bool DbsLoaded;
        }

        public SqlServerTree(SqlPaneState state)
        {
            _state = state;
            // 字体栈对齐 ChatFonts.Body（中文优先——2026-10-29 用户实录"子树英文尤其大写
            // 比中文大"：树/条目未设字体，西文走 WPF 默认 Segoe UI（大写偏高），中文回落
            // 雅黑，混排失衡；雅黑优先后西文同走雅黑，与中文等观感。挂 TreeView（Control 才
            // 有 FontFamily 属性——SqlServerTree 本体是 Grid 没有该属性）；Win7 无缺失逐级回退）
            _tree.FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei, Segoe UI Emoji, Segoe UI Symbol, Segoe UI");
            // 底部滚动条禁用（2026-10-28 用户裁定：左栏不要横向滚动条）——长名由省略号截断
            _tree.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            InstallSubtleScrollBar();   // ChatPanel 同款覆层细滚动条（见方法注）
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(SqlPane.HeaderRowHeight, GridUnitType.Pixel) });   // 0 头行（与右侧工具行钉同高）
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });   // 1 空态提示
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // 2 树
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });   // 3 历史行分隔条（2026-11-06 执行历史）
            RowDefinitions.Add(new RowDefinition   // 4 执行历史（默认高；MinHeight 防拖没；MaxHeight 随面板高动态钳 ClampHistoryRowHeight）
            {
                Height = new GridLength(SqlHistoryPanel.DefaultHeight, GridUnitType.Pixel),
                MinHeight = SqlHistoryPanel.MinHeight,
            });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });   // 5 设置页脚（钉底语义：保持末行 Auto）

            // 头行：SQL SERVER | ⟳ | ＋ | 📂 | ⇤（2026-10-31 二次裁定：打开脚本紧贴「新建连接」
            // 右侧；折叠开关撤出工具行、设置改挂面板底部页脚；搜索在各组右键菜单；
            // 隐藏钮=2026-11-05 用户裁定：原图钉（自动隐藏）改为隐藏左栏，最右）
            var header = new DockPanel { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, LastChildFill = true };
            var title = new TextBlock
            {
                Text = "SQL SERVER",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                // 分区头字色（2026-10-29 用户裁定：参 VS Code sideBarSectionHeader）——
                // 旧版三级灰太淡，分区标题读不出"这里是一段"；改主文字色，靠全大写+小字号分层
                Foreground = WpfSettings.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _title = title;
            // 三钮统一 Lucide SVG 线稿规格（2026-10-29 用户裁定「重绘，用 SVG」）：16 网格
            // 原尺寸落笔 + 描边 SqlPane.IconStrokeWidth（「按钮太粗」二次裁定），圆角端点；
            // 主题重刷随 ApplyTheme 复涂
            _addIconPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GeoPlus),
                Stroke = WpfSettings.TextSecondary,
                StrokeThickness = SqlPane.IconStrokeWidth,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Fill = null,
                Width = 16,
                Height = 16,
                Stretch = Stretch.None,
            };
            _addBtn = MakeHeaderIconButton(_addIconPath, "新建连接");
            _addBtn.MouseLeftButtonUp += (s, e) => { var h = AddConnectionRequested; if (h != null) h(); };
            _openScriptPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GeoFolderOpen),
                Stroke = WpfSettings.TextSecondary,
                StrokeThickness = SqlPane.IconStrokeWidth,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
                Width = 16,
                Height = 16,
                Stretch = Stretch.None,
            };
            _openScriptBtn = MakeHeaderIconButton(_openScriptPath,
                "打开脚本文件…（Ctrl+O）——新页签沿用当前连接，不改动原文件");
            _openScriptBtn.MouseLeftButtonUp += (s, e) => { var h = OpenScriptRequested; if (h != null) h(); };
            _refreshIconPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GeoRefresh),
                Stroke = WpfSettings.TextSecondary,
                StrokeThickness = SqlPane.IconStrokeWidth,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
                Width = 16,
                Height = 16,
                Stretch = Stretch.None,
            };
            var refreshBtn = MakeHeaderIconButton(_refreshIconPath, "刷新当前连接的数据库列表");
            refreshBtn.MouseLeftButtonUp += (s, e) => RefreshActiveServer();
            _hidePath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GeoSidebarClose),
                Stroke = WpfSettings.TextSecondary,
                StrokeThickness = SqlPane.IconStrokeWidth,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
                Width = 16,
                Height = 16,
                Stretch = Stretch.None,
            };
            _hideBtn = MakeHeaderIconButton(_hidePath, "隐藏左栏（编辑器页签条左端按钮可重新显示）");
            _hideBtn.MouseLeftButtonUp += (s, e) => { var h = HideRequested; if (h != null) h(); };
            DockPanel.SetDock(_hideBtn, Dock.Right);
            DockPanel.SetDock(_openScriptBtn, Dock.Right);
            DockPanel.SetDock(_addBtn, Dock.Right);
            DockPanel.SetDock(refreshBtn, Dock.Right);
            header.Children.Add(_hideBtn);
            header.Children.Add(_openScriptBtn);
            header.Children.Add(_addBtn);
            header.Children.Add(refreshBtn);
            header.Children.Add(title);
            // 带底（2026-10-28）：与右侧工具条同一条 TabStripBg 横带（树头/工具行钉同高的自然延伸）
            _headerBand = new Border { Background = WpfSettings.TabStripBg, Child = header };
            SetRow(_headerBand, 0);
            Children.Add(_headerBand);
            _headerRow = header;

            _emptyHint.Visibility = Visibility.Collapsed;
            SetRow(_emptyHint, 1);
            Children.Add(_emptyHint);

            _treeHostBorder = new Border
            {
                Child = _tree,
                BorderThickness = new Thickness(0),   // 框线去掉（2026-10-29 用户裁定：左栏不要框线）
                Margin = new Thickness(0, 2, 0, 0),
            };
            SetRow(_treeHostBorder, 2);
            Children.Add(_treeHostBorder);

            // 执行历史分区（2026-11-06 用户需求）：树与设置页脚之间。行 3=可拖行分隔条、
            // 行 4=历史面板；折叠时分隔条随列表一起隐（_hSplit 显隐联动族）；数据由 SqlPane
            // 注入（HistoryPanel.SetEntries），增删清/回填事件由 SqlPane 在 WireTreeEvents 接线。
            _historyPanel = new SqlHistoryPanel();
            _historyPanel.CollapsedChanged += collapsed =>
            {
                SyncHistoryLayout();
                var ev = HistoryCollapsedChanged;
                if (ev != null) ev(collapsed);
            };
            SetRow(_historyPanel, 4);
            Children.Add(_historyPanel);
            _historySplit = new GridSplitter
            {
                Height = SqlHistoryPanel.SplitterHeight,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.BasedOnAlignment,
                ShowsPreview = false,
                Cursor = Cursors.SizeNS,
            };
            _historySplit.DragCompleted += (s, e) =>
            {
                // 弹性还原（审核 P0，照 _hSplit+RestoreElasticAfterSplitDrag 先例）：GridSplitter
                // 拖动会把 1* 树行固化成像素——窗口再变矮时固定行合计溢出、页脚被推出视口（钉底
                // 语义破）。拖完树行回 1* 吃剩余高，历史行保持用户像素。
                RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
                ClampHistoryRowHeight();
                var h = RowDefinitions[4].Height.Value;
                if (h >= SqlHistoryPanel.MinHeight)
                {
                    _lastHistoryHeight = h;
                    var ev = HistoryHeightChanged;
                    if (ev != null) ev(h);
                }
            };
            SetRow(_historySplit, 3);
            Children.Add(_historySplit);
            SizeChanged += (s, e) => ClampHistoryRowHeight();

            // 底部设置页脚（2026-10-31 二次裁定：会话列表面板「⚙ 设置」同款位置与整行结构）：
            // 齿轮 + 标签，悬停铺 ListHover；点击外抛面板弹菜单（菜单向上展开，不挡树体）。
            _settingsGearPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GeoGear),
                Stroke = WpfSettings.TextSecondary,
                StrokeThickness = SqlPane.IconStrokeWidth,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
                Width = 16,
                Height = 16,
                Stretch = Stretch.None,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _settingsLabel = new TextBlock
            {
                Text = "设置",
                FontSize = 12,
                Foreground = WpfSettings.TextSecondary,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei, Segoe UI Emoji, Segoe UI Symbol, Segoe UI"),
            };
            var settingsContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            settingsContent.Children.Add(_settingsGearPath);
            settingsContent.Children.Add(_settingsLabel);
            _settingsFooter = new Border
            {
                MinHeight = 32,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(8, 0, 8, 8),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "设置",
                Child = settingsContent,
            };
            _settingsFooter.MouseEnter += (s, e) =>
            {
                _settingsFooter.Background = WpfSettings.ListHover;
                _settingsLabel.Foreground = WpfSettings.TextPrimary;
            };
            _settingsFooter.MouseLeave += (s, e) =>
            {
                _settingsFooter.Background = Brushes.Transparent;
                _settingsLabel.Foreground = WpfSettings.TextSecondary;
            };
            _settingsFooter.MouseLeftButtonUp += (s, e) => { var h = SettingsRequested; if (h != null) h(); };
            SetRow(_settingsFooter, 5);
            Children.Add(_settingsFooter);

            _itemStyle = BuildFullRowItemStyle();
        }

        // ── 全行命中样式（2026-10-27 用户实录：右键连接点菜单弹不出）──

        /// <summary>条目自绘样式（Refresh 重建——主题令牌换色后触发器刷子随建随新）。</summary>
        private Style _itemStyle;

        /// <summary>自绘最小 TreeViewItem 模板：整行 Border 透明底全宽可命中。默认主题模板的
        /// 内容 Border 在 Auto 列里只贴头部内容宽（探针实测 406px 行内 Border 仅 ~37px），行空白
        /// 区 InputHitTest=NULL——右键/点选/双击落空白全穿空（SendInput 实证：文字区菜单可弹、
        /// 空白区不弹=用户「右键连不上」根因；Background=Transparent/ContentAlignment=Stretch
        /// 均救不了——Auto 列钉死内容宽）。结构：StackPanel{ 行Border(rowBg, 模板绑定 Background)
        /// [DockPanel{ 展开符(16px 列, 双向绑定 IsExpanded; 细线 >，展开旋 90°=˅，描边色可经
        /// 附加属性 ExpanderStroke 按行覆写) + ContentPresenter(Header) }],
        /// Grid{ guideLine 纵向树线 + ItemsPresenter } }——嵌套级各缩 16px 均匀；触发器：
        /// 未展开收子列+树线/无子隐箭头+树线/悬停微底/选中高亮+字体 SemiBold（后声明同属性
        /// 覆盖悬停）。MakeItem 逐条目显式赋 Style——隐式样式对条目容器
        /// 有查找边界坑（Resources[typeof(TreeViewItem)] 实测不吃；ItemContainerStyle 只走生成
        /// 器路径，直接 Items.Add 的条目同样不吃）。</summary>
        private static Style BuildFullRowItemStyle()
        {
            var style = new Style(typeof(TreeViewItem));
            style.Setters.Add(new Setter(TreeViewItem.BackgroundProperty, Brushes.Transparent));

            // 展开符（ToggleButton 模板）：透明 Border 全高可点 + 居中细线 >；展开时触发器
            // 旋 90°=˅（2026-10-28 二轮裁定：线条形，参 SSMS 式参考图）。描边色走
            // FindAncestor 附加属性（服务器行设在线绿，其余回退主题灰）
            var chev = new FrameworkElementFactory(typeof(Path), "chev");
            chev.SetValue(Path.DataProperty, Geometry.Parse(GeoChevron));
            chev.SetValue(Path.FillProperty, null);
            chev.SetBinding(Path.StrokeProperty, new Binding
            {
                Path = new PropertyPath(ExpanderStrokeProperty),
                // 不能用 TemplatedParent：chev 在展开钮自己的模板里，TemplatedParent=ToggleButton
                // （探针实测染不上色）；上行祖先找 TreeViewItem 才是附加属性的宿主
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(TreeViewItem), 1),
                TargetNullValue = WpfSettings.TextTertiary,   // 未设附加属性的行=主题灰兜底
            });
            chev.SetValue(Path.StrokeThicknessProperty, 1.2);
            chev.SetValue(Path.StrokeStartLineCapProperty, PenLineCap.Round);
            chev.SetValue(Path.StrokeEndLineCapProperty, PenLineCap.Round);
            chev.SetValue(Path.StrokeLineJoinProperty, PenLineJoin.Round);
            chev.SetValue(Path.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            chev.SetValue(Path.VerticalAlignmentProperty, VerticalAlignment.Center);
            chev.SetValue(Path.RenderTransformOriginProperty, new Point(0.5, 0.5));
            chev.SetValue(UIElement.RenderTransformProperty, new RotateTransform(0));
            var tBg = new FrameworkElementFactory(typeof(Border));
            tBg.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            tBg.SetValue(FrameworkElement.WidthProperty, 16.0);
            tBg.AppendChild(chev);
            var toggleTpl = new ControlTemplate(typeof(ToggleButton));
            toggleTpl.VisualTree = tBg;
            // 展开旋 90°=▼ 朝下、折叠回 ▶（2026-10-28 用户裁定全树统一三角展开符）。注意触发器
            // 必须落在本模板内：chev 在 ToggleButton 模板的 NameScope 里，外层 TreeViewItem 模板
            // 的触发器跨模板 TargetName 定位不到（SealTemplate 抛「未找到 chev」——701 项套实测）
            var tChecked = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            tChecked.Setters.Add(new Setter(UIElement.RenderTransformProperty, new RotateTransform(90), "chev"));
            toggleTpl.Triggers.Add(tChecked);

            var toggle = new FrameworkElementFactory(typeof(ToggleButton), "expander");
            toggle.SetValue(FrameworkElement.FocusableProperty, false);
            toggle.SetValue(ToggleButton.TemplateProperty, toggleTpl);
            toggle.SetValue(DockPanel.DockProperty, Dock.Left);
            toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsExpanded")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
                Mode = BindingMode.TwoWay,
            });

            var header = new FrameworkElementFactory(typeof(ContentPresenter), "PART_Header");
            header.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            header.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            header.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));

            var rowDock = new FrameworkElementFactory(typeof(DockPanel));
            rowDock.AppendChild(toggle);
            rowDock.AppendChild(header);

            var rowBg = new FrameworkElementFactory(typeof(Border), "rowBg");
            rowBg.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(TreeViewItem.BackgroundProperty));
            rowBg.SetValue(Border.PaddingProperty, new Thickness(1, 0, 1, 0));
            rowBg.AppendChild(rowDock);

            var itemsHost = new FrameworkElementFactory(typeof(ItemsPresenter), "ItemsHost");
            // 子列左缩 12px（2026-10-29 用户裁定：子图标比父图标缩进半个图标位置——
            // 半图标槽≈12px，子图标起点=父图标右缘；每层嵌套累加）
            itemsHost.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));

            // 树线（2026-10-29 三轮裁定）：x 移到父三角**左端点**正下（尖角左侧）——左端点
            // x=7.25（rowBg padding 1 + 钮列内居中左缘 6.25），线占 7.25..8.25；子层再展开
            // 各自同位画出=随层累加。随「已展开/有子」两个既有触发器同隐同现
            var guide = new FrameworkElementFactory(typeof(Border), "guideLine");
            guide.SetValue(Border.BackgroundProperty, WpfSettings.GuideLine);
            guide.SetValue(FrameworkElement.WidthProperty, 1.0);
            guide.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            guide.SetValue(FrameworkElement.MarginProperty, new Thickness(6.75, 0, 0, 0));

            var childHost = new FrameworkElementFactory(typeof(Grid));
            childHost.AppendChild(guide);
            childHost.AppendChild(itemsHost);

            // 插槽条（2026-10-29 新配色）：选中态的左缘 2px 强调条画在独立覆盖层里——
            // 不占 rowBg 的 BorderThickness（那样三角/图标整体右移 2px，树线与缩进全对不上）
            var selBar = new FrameworkElementFactory(typeof(Border), "selBar");
            selBar.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            selBar.SetValue(FrameworkElement.WidthProperty, 2.0);
            selBar.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);

            var rowWrap = new FrameworkElementFactory(typeof(Grid));
            rowWrap.AppendChild(rowBg);
            rowWrap.AppendChild(selBar);

            var root = new FrameworkElementFactory(typeof(StackPanel));
            root.AppendChild(rowWrap);
            root.AppendChild(childHost);

            var tpl = new ControlTemplate(typeof(TreeViewItem));
            tpl.VisualTree = root;

            var tCollapsed = new Trigger { Property = TreeViewItem.IsExpandedProperty, Value = false };
            tCollapsed.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "ItemsHost"));
            tCollapsed.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "guideLine"));
            tpl.Triggers.Add(tCollapsed);
            var tNoItems = new Trigger { Property = TreeViewItem.HasItemsProperty, Value = false };
            tNoItems.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "expander"));
            tNoItems.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "guideLine"));
            tpl.Triggers.Add(tNoItems);
            var tHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            // 悬停/选中改中性灰（2026-10-29 新配色：旧 AccentSoft 蓝底满树泛蓝，强调色只留给
            // 主操作；VS Code 列表同为灰阶——hover #F2F2F2 / selected #E8E8E8 + 左缘强调条）
            tHover.Setters.Add(new Setter(Border.BackgroundProperty, WpfSettings.ListHover, "rowBg"));
            tpl.Triggers.Add(tHover);
            var tSel = new Trigger { Property = TreeViewItem.IsSelectedProperty, Value = true };
            tSel.Setters.Add(new Setter(Border.BackgroundProperty, WpfSettings.ListSelected, "rowBg"));
            tSel.Setters.Add(new Setter(Border.BackgroundProperty, WpfSettings.AccentBrush, "selBar"));
            // 选中行头稍加粗（SemiBold，2026-10-28 用户裁定）。作用点=本行 PART_Header 模板件
            // （2026-10-29 用户实录"子树展开的文字都会被加粗"根因：FontWeight 是可继承属性，
            // 挂 TreeViewItem 上会顺属性继承流进整棵子树——展开=点击=选中，子项全跟着粗；
            // PART_Header 每行各一份，子项宿主在 ItemsPresenter 里不被染）。头部 TextBlock
            // 均未显式设字重，经继承吃到；去选触发器自动还原 Normal
            tSel.Setters.Add(new Setter(TextElement.FontWeightProperty, FontWeights.SemiBold, "PART_Header"));
            tpl.Triggers.Add(tSel);

            style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            return style;
        }

        private readonly TextBlock _emptyHint = new TextBlock
        {
            Text = "暂无连接——点 ＋ 新建",
            FontSize = 12,
            Foreground = WpfSettings.TextPrimary,
            Margin = new Thickness(16, 10, 8, 6),
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei, Segoe UI Emoji, Segoe UI Symbol, Segoe UI"),
        };

        /// <summary>图标版头行钮（隐藏/⟳/＋/📂 统一；图标元素+软底悬停，2026-10-28 精致紧凑裁定；
        /// 2026-10-31 二次裁定再收紧：padding 4/3、钮间距 0——四枚图标连排不散）。</summary>
        private static Border MakeHeaderIconButton(FrameworkElement icon, string tooltip)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(4, 3, 4, 3),
                Margin = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                VerticalAlignment = VerticalAlignment.Center,
                Child = icon,
            };
            b.MouseEnter += (s, e) => b.Background = WpfSettings.ListHover;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            return b;
        }

        /// <summary>主题重刷（面板 ApplyTheme 调）：头行带底/标题/四钮图标/页脚设置行随主题令牌复涂。</summary>
        internal void ApplyTheme()
        {
            if (_headerBand != null) _headerBand.Background = WpfSettings.TabStripBg;
            if (_title != null) _title.Foreground = WpfSettings.TextPrimary;
            if (_addIconPath != null) _addIconPath.Stroke = WpfSettings.TextSecondary;
            if (_refreshIconPath != null) _refreshIconPath.Stroke = WpfSettings.TextSecondary;
            if (_openScriptPath != null) _openScriptPath.Stroke = WpfSettings.TextSecondary;
            if (_hidePath != null) _hidePath.Stroke = WpfSettings.TextSecondary;
            if (_settingsGearPath != null) _settingsGearPath.Stroke = WpfSettings.TextSecondary;
            if (_settingsLabel != null) _settingsLabel.Foreground = WpfSettings.TextSecondary;
            if (_historyPanel != null) _historyPanel.ApplyTheme();   // 历史分区复涂（行样式重建+滚动条重烙）
            SqlSubtleScrollBar.Refresh(_tree);   // 树滚动条药丸 tint 随主题重烙（Refresh 重建节点前也必须换）
        }

        /// <summary>头行「新建连接」钮（探针几何断言用）。</summary>
        internal Border AddConnectionButton { get { return _addBtn; } }

        /// <summary>头行「打开脚本」钮（探针几何断言用）。</summary>
        internal Border OpenScriptButton { get { return _openScriptBtn; } }

        /// <summary>底部「设置」页脚行（面板锚定设置菜单/写 tooltip；探针断言用）。</summary>
        internal Border SettingsButton { get { return _settingsFooter; } }

        /// <summary>头行隐藏左栏钮（探针断言最右停靠用）。</summary>
        internal Border HideButton { get { return _hideBtn; } }

        // ── 服务器层 ──

        /// <summary>重建服务器节点（档案列表 + 连接态）。连接中的服务器自动展开（触发数据库懒加载）。</summary>
        public void Refresh()
        {
            if (_disposed) return;
            _itemStyle = BuildFullRowItemStyle();   // 主题令牌可能已换（Apply 换刷子）——样式重建保新
            InstallSubtleScrollBar();   // 滚动条重装（药丸 tint 随主题令牌刷新）
            InvalidateAllEntryCatalogs();   // 刷新=排脏：各浏览会话目录缓存失效（C1）
            _tree.Items.Clear();
            _servers.Clear();
            var profiles = SqlProfileStore.Default.Load();
            var snap = _state.Snapshot();
            _emptyHint.Visibility = profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var p in profiles)
            {
                // 在线态=面板探询（多会话：别档案的会话在线也亮绿）；未注入回退只看本树绑定会话
                int live = ProfileLiveState != null ? ProfileLiveState(p)
                    : (SqlPaneState.MatchesProfile(snap, p) ? 1 : 0);
                SqlPaneState session = null;
                if (live == 1) session = _state;   // 当前行永远绑本树会话
                else if (live == 2 && ResolveProfileSession != null) session = ResolveProfileSession(p);
                var entry = new ServerEntry
                {
                    Profile = p,
                    Connected = live > 0,
                    LiveState = live,
                    Session = session,
                };
                var node = new SqlNode { Kind = NodeKind.Server, Text = p.Name ?? p.Server, Server = entry };
                var txt = new TextBlock { Text = ServerText(entry, snap), VerticalAlignment = VerticalAlignment.Center, Foreground = WpfSettings.TextPrimary };   // 加深一档（在线/未连态由展开符绿/灰承担）
                if (live == 2) txt.ToolTip = "已连接（另一会话）——双击或右键「切换到此连接」";
                var headerRow = new StackPanel { Orientation = Orientation.Horizontal };
                // 圆点退役（2026-10-28 用户裁定）：在线行的展开符即状态符（染在线绿，展开旋 ˅）；
                // 未连行无子树=无展开列，头部灰 > 等宽占位与在线行展开列对齐。服务器图标
                // （2026-10-28 用户裁定：参 VS mssql）=钢蓝机架，全部行头统一 [展开列][图标][文字]
                if (!entry.Connected) headerRow.Children.Add(MakeOfflineChevron());
                headerRow.Children.Add(MakeTreeIcon("server"));
                headerRow.Children.Add(txt);
                var item = MakeItem(node, headerRow);
                if (entry.Connected) SetExpanderStroke(item, StatusBrush(true));
                entry.Item = item;
                item.MouseDoubleClick += (s, e) =>
                {
                    // 仅离线行双击=连接（浏览连接——2026-10-29 裁定左树连接独立于页签）；
                    // 在线行双击=默认展开/折叠，不动连接不丢 #temp
                    if (entry.LiveState != 0) return;
                    var h = ConnectProfileRequested; if (h != null) h(p);
                };
                item.ContextMenu = BuildServerMenu(entry);
                _tree.Items.Add(item);
                _servers.Add(entry);

                if (entry.Session != null)   // 在线行各自展开子树（他档在线行走 entry.Session 自己的连接查）
                {
                    item.Items.Add(MakeLoading());
                    item.Expanded += (s, e) => LoadDatabasesIfNeeded(entry);
                    item.IsExpanded = true;   // 自动展开连接中的行（当前+他档在线——多开各自子树）
                }
            }
        }

        /// <summary>在线态色（旧 DotBrush 语义不变）：绿=在线、灰=未连——三角染色的取色器。</summary>
        private static Brush StatusBrush(bool connected)
        {
            return connected ? WpfSettings.SuccessGreen : WpfSettings.TextTertiary;
        }

        // ── 节点图标（2026-10-28 用户裁定：参 VS mssql 对象资源管理器，连接/数据库/下层元素全配图标）──

        // 2026-10-29 用户裁定：弃琥珀黄（SSMS 金），对齐 VS「SQL Server 对象资源管理器」的
        // 青灰单色系——全树图标统一 IconSteel 描边，填充件用半透明钢蓝淡填充保持形内对比
        private static readonly Brush IconSteelFill = FrozenBrush(Color.FromArgb(0x3C, 0x5F, 0x7E, 0xA6));
        private static readonly Brush IconSteel = FrozenBrush(Color.FromRgb(0x5F, 0x7E, 0xA6));         // 钢蓝——服务器/过程/函数/列/索引等线性件

        private static Brush FrozenBrush(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        private const string IconGridBox = "M1.6,2 H10.4 V10 H1.6 Z M1.6,4.8 H10.4 M1.6,7.4 H10.4 M4.7,2 V10 M7.6,2 V10";   // 3×2 网格（表/视图共用）

        /// <summary>12×12 节点图标（VS mssql 对象资源管理器同族读法，2026-10-29 弃琥珀黄
        /// 全树统一青灰单色）：服务器=机架、数据库=圆柱、表=网格+顶带淡填充、视图=网格+
        /// 左列淡填充、键=钥匙、触发器=闪电、同义词=链环、可编程性=齿轮、过程=折角文档、函数=ƒ、
        /// 表值函数=文档+网格、序列=清单+下箭头、列=双竖杠、索引=条目线。组头与成员同款
        /// （VS Code mssql 同法），形/色即类型语义；深浅主题同色（金/钢蓝在双色下都可读）。</summary>
        private static FrameworkElement MakeTreeIcon(string kind)
        {
            var c = new Canvas { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 5, 0) };
            Action<string, Brush, double, Brush> add = (data, stroke, t, fill) =>
                c.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(data),
                    Stroke = stroke,
                    StrokeThickness = t,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Fill = fill,
                });
            switch (kind ?? "")
            {
                case "server":
                    add("M1.7,2.2 H10.3 V9.8 H1.7 Z M1.7,4.9 H10.3 M1.7,7.6 H10.3", IconSteel, 1.1, null);
                    break;
                case "database":
                    add("M2,3 C2,2.1 3.8,1.4 6,1.4 C8.2,1.4 10,2.1 10,3 V9 C10,9.9 8.2,10.6 6,10.6 C3.8,10.6 2,9.9 2,9 Z", IconSteel, 1.0, IconSteelFill);
                    add("M2,4.6 C2,5.5 3.8,6.1 6,6.1 C8.2,6.1 10,5.5 10,4.6", IconSteel, 1.0, null);
                    break;
                case "table":
                    add(IconGridBox, IconSteel, 1.0, null);
                    add("M1.6,2 H10.4 V4.8 H1.6 Z", null, 0, IconSteelFill);   // 顶带填充=表
                    break;
                case "view":
                    add(IconGridBox, IconSteel, 1.0, null);
                    add("M1.6,2 H4.7 V10 H1.6 Z", null, 0, IconSteelFill);     // 左列填充=视图
                    break;
                case "synonym":
                    add("M6.3,3.4 L7.6,2.1 A2.2,2.2 0 0 1 10.2,4.7 L8.9,6 M5.7,8.6 L4.4,9.9 A2.2,2.2 0 0 1 1.8,7.3 L3.1,6 M4.3,7.7 L7.7,4.3", IconSteel, 1.2, null);
                    break;
                case "gear":
                    add("M6,3.3 A2.7,2.7 0 1 0 6,8.7 A2.7,2.7 0 1 0 6,3.3 M6,1.3 V2.3 M6,9.7 V10.7 M1.3,6 H2.3 M9.7,6 H10.7 M2.6,2.6 L3.4,3.4 M8.6,8.6 L9.4,9.4 M9.4,2.6 L8.6,3.4 M3.4,8.6 L2.6,9.4", IconSteel, 1.1, null);
                    break;
                case "proc":
                    add("M3,1.6 H7.4 L10,4.2 V10.4 H3 Z M7.4,1.6 V4.2 H10 M4.4,6.3 H8.6 M4.4,8.4 H8.6", IconSteel, 1.1, null);
                    break;
                case "func":
                    add("M8.9,2.1 A2,2 0 0 0 6.9,4.1 V8.9 A2,2 0 0 1 4.9,10.9 M3.5,5.3 H8.3", IconSteel, 1.2, null);
                    break;
                case "tablefunc":
                    add("M3,1.6 H7.4 L10,4.2 V10.4 H3 Z M7.4,1.6 V4.2 H10 M4.4,6.4 H8.6 M4.4,8.6 H8.6 M6.5,6.4 V8.6", IconSteel, 1.1, null);
                    break;
                case "sequence":
                    add("M1.6,2.8 H7 M1.6,5.8 H6 M1.6,8.8 H5 M9.4,2.2 V9 M7.7,7.3 L9.4,9 L11.1,7.3", IconSteel, 1.2, null);
                    break;
                case "column":
                    add("M4.6,2 V10 M7.4,2 V10", IconSteel, 1.7, null);
                    break;
                case "key":
                    add("M4.1,2.1 A2.4,2.4 0 1 0 4.1,6.9 A2.4,2.4 0 1 0 4.1,2.1 M5.9,6.3 L10,10.4 M7.4,7.8 L8.9,6.3 M9.1,9.5 L10.6,8", IconSteel, 1.2, null);
                    break;
                case "index":
                    add("M1.8,2.2 H10.2 M1.8,4.9 H8 M1.8,7.6 H10.2 M1.8,10.3 H8", IconSteel, 1.2, null);
                    break;
                case "trigger":
                    add("M6.9,1.1 L2.7,6.9 H5.3 L4.4,10.9 L9.3,4.7 H6.2 Z", IconSteel, 0.9, IconSteelFill);
                    break;
            }
            return c;
        }

        /// <summary>图标+文字行头（DockPanel：图标钉左、文字占余宽——TextTrimming 需要
        /// 受限宽度，StackPanel 横向量不出宽会让省略号失效，必须 DockPanel 填充）。</summary>
        private static FrameworkElement IconTextHeader(string icon, TextBlock text)
        {
            var dp = new DockPanel { LastChildFill = true };
            if (!string.IsNullOrEmpty(icon))
            {
                var ic = MakeTreeIcon(icon);
                DockPanel.SetDock(ic, Dock.Left);
                dp.Children.Add(ic);
            }
            dp.Children.Add(text);
            return dp;
        }

        /// <summary>未连服务器头部离线展开符：16px 展开列等宽占位（细线 > 居中——与在线行
        /// 展开符同一中线，后随图标/文字起点对齐），恒朝右——无子树不可展开。</summary>
        private static FrameworkElement MakeOfflineChevron()
        {
            return new Border
            {
                Width = 16,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(GeoChevron),
                    Stroke = StatusBrush(false),
                    StrokeThickness = 1.2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }

        private static string ServerText(ServerEntry entry, SqlPaneSnapshot snap)
        {
            // 非当前会话不拼 snap.User——那是「当前」会话的登录名，拼到他档案行上是张冠李戴
            if (entry.LiveState != 1) return entry.Profile.Name ?? entry.Profile.Server;
            var user = string.IsNullOrEmpty(snap.User) ? "" : " · " + snap.User;
            return (entry.Profile.Name ?? entry.Profile.Server) + user;
        }

        /// <summary>服务器行菜单（2026-10-29 裁定：左树连接=独立浏览连接，与查询页签互不影响）：
        /// 离线=[连接, 新建查询, 编辑连接…, 删除]；在线=[新建查询, 刷新, 断开, 编辑连接…]。
        /// 「建查询」走新页签自动连接（不占浏览连接）；「断开」只断浏览连接。</summary>
        private ContextMenu BuildServerMenu(ServerEntry entry)
        {
            var menu = new ContextMenu();
            if (entry.LiveState == 0)
            {
                menu.Items.Add(MakeMenuItem("连接", () => { var h = ConnectProfileRequested; if (h != null) h(entry.Profile); }));
                menu.Items.Add(MakeMenuItem("新建查询", () => RaiseNewQuery(entry, entry.Profile.Database)));
                menu.Items.Add(MakeMenuItem("编辑连接…", () => { var h = EditProfileRequested; if (h != null) h(entry.Profile); }));
                menu.Items.Add(MakeMenuItem("删除", () =>
                {
                    var profiles = SqlProfileStore.Default.Load();
                    profiles.RemoveAll(x => string.Equals(x.Name, entry.Profile.Name, StringComparison.OrdinalIgnoreCase));
                    SqlProfileStore.Default.Save(profiles);
                    Refresh();
                    var h = ProfilesChanged;
                    if (h != null) h();
                }));
                return menu;
            }
            menu.Items.Add(MakeMenuItem("新建查询", () => RaiseNewQuery(entry, BrowseDb(entry))));
            menu.Items.Add(MakeMenuItem("刷新", () => ReloadServerChildren(entry)));
            menu.Items.Add(MakeMenuItem("断开", () =>
            {
                if (entry.LiveState == 1) { _state.Disconnect(); Refresh(); return; }   // 无注入回退（测试/独立树）
                var h = DisconnectProfileRequested; if (h != null) h(entry.Profile);
            }));
            menu.Items.Add(MakeMenuItem("编辑连接…", () => { var h = EditProfileRequested; if (h != null) h(entry.Profile); }));
            return menu;
        }

        /// <summary>该行浏览连接的当前库（未连=档案库）——「新建查询」默认落在它上面。</summary>
        private static string BrowseDb(ServerEntry entry)
        {
            var snap = entry.Session != null ? entry.Session.Snapshot() : null;
            if (snap != null && snap.Connected && !string.IsNullOrEmpty(snap.Database)) return snap.Database;
            return entry.Profile != null ? entry.Profile.Database : null;
        }

        /// <summary>⟳ 头行按钮：刷新在线浏览行的数据库列表（无在线行=只重灌档案表）。</summary>
        public void RefreshActiveServer()
        {
            var active = _servers.FirstOrDefault(s => s.Session != null)
                ?? _servers.FirstOrDefault(s => s.LiveState == 1);
            if (active != null) ReloadServerChildren(active);
            else Refresh();
        }

        private void ReloadServerChildren(ServerEntry entry)
        {
            InvalidateEntryCatalog(entry);
            entry.Item.Items.Clear();
            entry.DbItems.Clear();
            entry.DbsLoaded = false;
            entry.Item.Items.Add(MakeLoading());
            LoadDatabasesIfNeeded(entry, force: true);
        }

        /// <summary>目录缓存失效只打该行的会话（2026-10-29：多会话后 SqlCatalogCache.Default 是
        /// 活动页签的缓存，刷树打它=打错目标；浏览行各自持缓存）。</summary>
        private void InvalidateEntryCatalog(ServerEntry entry)
        {
            var st = entry != null ? entry.Session : null;
            try { if (st != null) st.Catalog.InvalidateAll(); else _state.Catalog.InvalidateAll(); } catch { }
        }

        /// <summary>全表刷新前的缓存失效（旧条目还在时逐会话排脏）。</summary>
        private void InvalidateAllEntryCatalogs()
        {
            var seen = new HashSet<SqlPaneState>();
            foreach (var e in _servers)
                if (e.Session != null && seen.Add(e.Session)) { try { e.Session.Catalog.InvalidateAll(); } catch { } }
        }

        // ── 数据库层 ──

        private async void LoadDatabasesIfNeeded(ServerEntry entry, bool force = false)
        {
            if (!force && entry.DbsLoaded) return;
            var st = entry.Session ?? _state;   // 多开：他档在线行用它自己的会话查（本树 _state 是当前会话）
            var snap = st.Snapshot();
            if (!snap.Connected)
            {
                entry.Item.Items.Clear();
                entry.Item.Items.Add(MakeError("会话未连接——右键「连接」重连"));
                return;
            }
            var dbs = await st.ListDatabasesAsync();
            if (_disposed) return;
            entry.Item.Items.Clear();
            entry.DbItems.Clear();
            if (dbs.Count == 0)
            {
                var err = st.Snapshot().LastError;
                entry.Item.Items.Add(MakeError(string.IsNullOrEmpty(err) ? "无数据库或查询失败" : err));
                return;
            }
            var user = new List<string>();
            var sys = new List<string>();
            foreach (var d in dbs)
                (SystemDbs.Contains(d) ? sys : user).Add(d);

            foreach (var db in user) entry.Item.Items.Add(MakeDatabaseNode(entry, db, snap));
            if (sys.Count > 0)
            {
                var g = new SqlNode { Kind = NodeKind.SysDbGroup, Text = "系统数据库", Server = entry };
                var gItem = MakeItem(g, IconTextHeader("database", new TextBlock { Text = "系统数据库", Foreground = WpfSettings.TextPrimary, FontSize = 11.5 }));
                foreach (var db in sys) gItem.Items.Add(MakeDatabaseNode(entry, db, snap, true));
                entry.Item.Items.Add(gItem);
            }
            entry.DbsLoaded = true;
        }

        private TreeViewItem MakeDatabaseNode(ServerEntry entry, string db, SqlPaneSnapshot snap, bool inSysGroup = false)
        {
            var node = new SqlNode { Kind = NodeKind.Database, Text = db, Server = entry, Db = db };
            var item = MakeItem(node, BuildDatabaseHeader(db));
            entry.DbItems.Add(item);
            BuildDatabaseGroups(item, entry, db);
            // 双击/菜单=在此库新建查询页签（2026-10-29 裁定：左树浏览连接独立，树不再改
            // 任何查询连接；新建的页签自动连接该档案+该库）
            item.MouseDoubleClick += (s, e) => RaiseNewQuery(entry, db);
            var menu = new ContextMenu();
            menu.Items.Add(MakeMenuItem("新建查询", () => RaiseNewQuery(entry, db)));
            menu.Items.Add(MakeMenuItem("刷新", () => BuildDatabaseGroups(item, entry, db)));
            item.ContextMenu = menu;
            return item;
        }

        /// <summary>库节点四组（表/视图/可编程性/同义词）——占位重建（各组懒加载，展开时按过滤词查询）。
        /// 组头带类型图标（2026-10-28 用户裁定：VS mssql 同款）；顺序 2026-10-29 用户裁定
        /// 可编程性挪到同义词前（表、视图、可编程性、同义词）。</summary>
        private void BuildDatabaseGroups(TreeViewItem dbItem, ServerEntry entry, string db)
        {
            dbItem.Items.Clear();
            dbItem.Items.Add(MakeListGroup("表", ListKind.Tables, entry, db, icon: "table"));
            dbItem.Items.Add(MakeListGroup("视图", ListKind.Views, entry, db, icon: "view"));
            var prog = new SqlNode { Kind = NodeKind.Container, Text = "可编程性", Server = entry, Db = db };
            var progItem = MakeItem(prog, IconTextHeader("gear", new TextBlock { Text = "可编程性", Foreground = WpfSettings.TextPrimary, FontSize = 11.5, FontWeight = FontWeights.Normal }));
            progItem.Items.Add(MakeListGroup("存储过程", ListKind.Procs, entry, db, icon: "proc"));
            progItem.Items.Add(MakeListGroup("标量函数", ListKind.ScalarFuncs, entry, db, icon: "func"));
            progItem.Items.Add(MakeListGroup("表值函数", ListKind.TableFuncs, entry, db, icon: "tablefunc"));
            progItem.Items.Add(MakeListGroup("序列", ListKind.Sequences, entry, db, icon: "sequence"));
            dbItem.Items.Add(progItem);
            dbItem.Items.Add(MakeListGroup("同义词", ListKind.Synonyms, entry, db, icon: "synonym"));
        }

        private static FrameworkElement BuildDatabaseHeader(string db)
        {
            // 不加圆点（2026-10-28 用户裁定：激活库名前不放绿点）——VS mssql 同款数据库
            // 圆柱图标 + 统一 TextPrimary 字色，当前库靠行选中高亮区分（2026-10-27 裁定：不加粗）
            return IconTextHeader("database", new TextBlock
            {
                Text = db,
                Foreground = WpfSettings.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.None,   // 溢出直接截断（2026-10-29 用户裁定：不用 … 号）
                ClipToBounds = true,
            });
        }

        // ── 组懒加载（表/视图/可编程性/同义词 + 表·视图子组）──

        private TreeViewItem MakeListGroup(string text, ListKind kind, ServerEntry entry, string db, string schema = null, string name = null, string icon = null)
        {
            var node = new SqlNode { Kind = NodeKind.ListGroup, Text = text, Server = entry, Db = db, Schema = schema, Name = name, ListKind = kind };
            // 组头=树内「分区标题」（2026-10-29 新配色，VS Code 侧栏分区同款读法）：主文字色+
            // 小字号，不加底色/不加框线（用户裁定不要框线）。常规字重（2026-10-29 用户裁定
            // 「都不要粗字体」——显式 Normal 兼防选中的 SemiBold 触发器经继承染色）
            var tb = new TextBlock { Text = text, Foreground = WpfSettings.TextPrimary, FontSize = 11.5, FontWeight = FontWeights.Normal };
            node.HeaderBlock = tb;   // 搜索过滤改字用（头部已非裸 TextBlock）
            var item = MakeItem(node, IconTextHeader(icon, tb));
            item.Items.Add(MakeLoading());
            item.Expanded += (s, e) => { if (!node.Loaded) LoadListGroup(node); };
            item.ContextMenu = BuildListGroupMenu(node);
            return item;
        }

        /// <summary>组菜单：搜索…（弹输入窗，只过滤本组）/清除搜索/刷新。列·键·索引·触发器
        /// 等小子组不给搜索（条目少无意义），只有对象列表组给。</summary>
        private ContextMenu BuildListGroupMenu(SqlNode node)
        {
            var menu = new ContextMenu();
            if (IsFilterable(node.ListKind))
            {
                menu.Items.Add(MakeMenuItem("搜索…", () => SearchGroup(node)));
                var clear = new MenuItem { Header = "清除搜索", Foreground = WpfSettings.TextPrimary, IsEnabled = !string.IsNullOrEmpty(node.Filter) };
                clear.Click += (s, e) => { node.Filter = ""; UpdateGroupHeader(node, 0, 0); ReloadListGroup(node); };
                menu.Items.Add(clear);
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(MakeMenuItem("刷新", () => ReloadListGroup(node)));
            return menu;
        }

        /// <summary>右键「搜索…」：弹小输入窗（预填当前词）——确定=设词并重载本组，
        /// **组自动展开**显示命中结果（未加载过的组由展开事件触发带词懒加载，不双查）。</summary>
        private void SearchGroup(SqlNode node)
        {
            string word;
            bool clear;
            if (!SearchPromptWindow.Show(Window.GetWindow(this), node.Text, node.Filter, out word, out clear)) return;
            node.Filter = clear ? "" : (word ?? "").Trim();
            bool wasLoaded = node.Loaded;
            node.Item.IsExpanded = true;   // 搜索后展开显示（未加载时此赋值触发懒加载——已带新词）
            if (wasLoaded) ReloadListGroup(node);
        }

        /// <summary>组头：过滤中显示 "名 [词] (命中/总数)"，无过滤还原 "名"。</summary>
        private static void UpdateGroupHeader(SqlNode node, int shown, int total)
        {
            var tb = node.HeaderBlock;   // 头部=图标+文字 DockPanel，文字引用建头时存节点上
            if (tb == null) return;
            tb.Text = string.IsNullOrEmpty(node.Filter)
                ? node.Text
                : node.Text + " [" + node.Filter + "]" + (total >= 0 ? " (" + shown + "/" + total + ")" : "");
        }

        private void ReloadListGroup(SqlNode node)
        {
            SqlCatalogCache.Default.InvalidateAll();   // 同上：刷新入口失效
            if (node.Item == null) return;
            node.Loaded = false;
            node.Item.Items.Clear();
            node.Item.Items.Add(MakeLoading());
            LoadListGroup(node);
        }

        private async void LoadListGroup(SqlNode node)
        {
            var st = (node.Server != null && node.Server.Session != null) ? node.Server.Session : _state;   // 多开：组查询跟随所属服务器行的会话
            var res = await st.QueryAsync(SqlFor(node));
            if (_disposed || node.Item == null) return;
            node.Item.Items.Clear();
            if (!res.Ok)
            {
                node.Item.Items.Add(MakeError(res.Error ?? "查询失败"));
                node.Item.IsExpanded = false;   // 收起让下次展开重试
                return;
            }

            var rows = res.Sets.SelectMany(s => s.Rows).ToList();
            var children = BuildListItems(node, rows, out int total, out int shown);
            foreach (var c in children) node.Item.Items.Add(c);
            if (children.Count == 0)
                node.Item.Items.Add(MakeItem(new SqlNode { Kind = NodeKind.Leaf, Text = "(无)" },
                    new TextBlock { Text = total > 0 && shown == 0 && IsFilterable(node.ListKind) ? "(无匹配 \"" + node.Filter + "\")" : "(无)", Foreground = WpfSettings.TextPrimary, FontSize = 11.5 }));

            UpdateGroupHeader(node, shown, total);
            node.Loaded = true;
        }

        private string SqlFor(SqlNode node)
        {
            switch (node.ListKind)
            {
                case ListKind.Tables: return SqlPaneState.TablesSql(node.Db);
                case ListKind.Views: return SqlPaneState.ViewsSql(node.Db);
                case ListKind.Synonyms: return SqlPaneState.SynonymsSql(node.Db);
                case ListKind.Procs: return SqlPaneState.ProcsSql(node.Db);
                case ListKind.ScalarFuncs: return SqlPaneState.ScalarFuncsSql(node.Db);
                case ListKind.TableFuncs: return SqlPaneState.TableFuncsSql(node.Db);
                case ListKind.Sequences: return SqlPaneState.SequencesSql(node.Db);
                case ListKind.Columns: return SqlPaneState.ColumnsSql(node.Db, node.Schema, node.Name);
                case ListKind.Keys: return SqlPaneState.KeysSql(node.Db, node.Schema, node.Name);
                case ListKind.Indexes: return SqlPaneState.IndexesSql(node.Db, node.Schema, node.Name);
                case ListKind.Triggers: return SqlPaneState.TriggersSql(node.Db, node.Schema, node.Name);
                default: return "SELECT 1 WHERE 1=0";
            }
        }

        private List<TreeViewItem> BuildListItems(SqlNode group, List<List<string>> rows, out int total, out int shown)
        {
            total = 0;
            var items = new List<TreeViewItem>();
            foreach (var r in rows)
            {
                total++;
                TreeViewItem item = null;
                string text = null;
                switch (group.ListKind)
                {
                    case ListKind.Tables:
                    case ListKind.Views:
                        {
                            var schema = r.Count > 0 ? r[0] : "dbo";
                            var name = r.Count > 1 ? r[1] : "";
                            if (string.IsNullOrEmpty(name)) continue;
                            item = group.ListKind == ListKind.Tables
                                ? MakeTableNode(group.Server, group.Db, schema, name)
                                : MakeViewNode(group.Server, group.Db, schema, name);
                            text = schema + "." + name;
                            break;
                        }
                    case ListKind.Synonyms:
                        {
                            var schema = r.Count > 0 ? r[0] : "dbo";
                            var name = r.Count > 1 ? r[1] : "";
                            if (string.IsNullOrEmpty(name)) continue;
                            var baseObj = r.Count > 2 ? r[2] : "";
                            item = MakeLeaf(schema + "." + name, "同义词 → " + baseObj + " · 右键：查看定义（基对象）", ListKind.Synonyms, group.Db, schema, name, group.Server, "synonym");
                            text = schema + "." + name;
                            break;
                        }
                    case ListKind.Procs:
                    case ListKind.ScalarFuncs:
                    case ListKind.TableFuncs:
                    case ListKind.Sequences:
                        {
                            var schema = r.Count > 0 ? r[0] : "dbo";
                            var name = r.Count > 1 ? r[1] : "";
                            if (string.IsNullOrEmpty(name)) continue;
                            var tip = group.ListKind == ListKind.Procs ? "双击：EXEC 桩 · 右键：查看定义"
                                : (group.ListKind == ListKind.Sequences ? "序列" : "函数 · 右键：查看定义");
                            var leafIcon = group.ListKind == ListKind.Procs ? "proc"
                                : group.ListKind == ListKind.ScalarFuncs ? "func"
                                : group.ListKind == ListKind.TableFuncs ? "tablefunc"
                                : "sequence";
                            item = MakeLeaf(schema + "." + name, tip, group.ListKind, group.Db, schema, name, group.Server, leafIcon);
                            text = schema + "." + name;
                            break;
                        }
                    case ListKind.Columns:
                        {
                            var name = r.Count > 0 ? r[0] : "";
                            var type = r.Count > 1 ? r[1] : "";
                            if (string.IsNullOrEmpty(name)) continue;
                            // 行 = {name, type, null, default, identity, pk}——节点串带 NULL 性，
                            // 悬停提示补默认/IDENTITY/主键（2026-10-24 与补全弹窗同轮升级）
                            var disp = name + " : " + type;
                            var nullFlag = r.Count > 2 ? r[2] : "";
                            if (!string.IsNullOrEmpty(nullFlag)) disp += " : " + nullFlag;
                            var tip = disp;
                            if (r.Count > 3 && !string.IsNullOrEmpty(r[3])) tip += " : 默认 " + r[3];
                            if (r.Count > 4 && r[4] == "IDENTITY") tip += " : IDENTITY";
                            if (r.Count > 5 && r[5] == "PK") tip += " : PK";
                            if (r.Count > 6 && r[6] == "1") tip += " : 计算列";
                            if (r.Count > 7 && !string.IsNullOrEmpty(r[7])) tip += " : " + r[7];
                            item = MakeLeaf(disp, tip, ListKind.None, group.Db, null, null, group.Server, "column");
                            text = name;
                            break;
                        }
                    case ListKind.Keys:
                    case ListKind.Indexes:
                    case ListKind.Triggers:
                        {
                            var name = r.Count > 0 ? r[0] : "";
                            if (string.IsNullOrEmpty(name)) continue;
                            var desc = r.Count > 1 ? r[1] : "";
                            var leafIcon = group.ListKind == ListKind.Keys ? "key"
                                : group.ListKind == ListKind.Indexes ? "index" : "trigger";
                            item = MakeLeaf(name, desc, ListKind.None, group.Db, null, null, group.Server, leafIcon);
                            text = name;
                            break;
                        }
                }
                if (item != null && MatchFilter(group, text)) items.Add(item);
            }
            shown = items.Count;
            return items;
        }

        private bool MatchFilter(SqlNode group, string text)
        {
            if (string.IsNullOrEmpty(group.Filter)) return true;
            return text != null && text.IndexOf(group.Filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ── 对象节点（表/视图/叶）──

        /// <summary>表节点：子组 列/键/索引/触发器；双击=SELECT TOP 100（三段式，不依赖会话库）；
        /// 右键=查看定义（CREATE TABLE 建表脚本）/SELECT TOP 100（2026-10-28 方案 §5——mssql/SSMS
        /// 对象树 scripting 菜单同款双入口；双击谓词与菜单共用）。</summary>
        private TreeViewItem MakeTableNode(ServerEntry entry, string db, string schema, string name)
        {
            var node = new SqlNode { Kind = NodeKind.Table, Text = schema + "." + name, Server = entry, Db = db, Schema = schema, Name = name };
            var item = MakeItem(node, IconTextHeader("table", new TextBlock { Text = node.Text, Foreground = WpfSettings.TextPrimary, TextTrimming = TextTrimming.None,   // 溢出直接截断（2026-10-29 用户裁定：不用 … 号）
                ClipToBounds = true, ToolTip = "双击：SELECT TOP 100 · 右键：查看定义" }));
            item.Items.Add(MakeListGroup("列", ListKind.Columns, entry, db, schema, name));
            item.Items.Add(MakeListGroup("键", ListKind.Keys, entry, db, schema, name));
            item.Items.Add(MakeListGroup("索引", ListKind.Indexes, entry, db, schema, name));
            item.Items.Add(MakeListGroup("触发器", ListKind.Triggers, entry, db, schema, name));
            item.MouseDoubleClick += (s, e) => RaiseSelectTop100(entry, db, schema, name);
            item.ContextMenu = BuildObjectMenu(entry, db, schema, name, "table", "查看定义", withSelectTop: true);
            return item;
        }

        /// <summary>视图节点：子组 列；双击=SELECT TOP 100；右键=查看定义/SELECT TOP 100。</summary>
        private TreeViewItem MakeViewNode(ServerEntry entry, string db, string schema, string name)
        {
            var node = new SqlNode { Kind = NodeKind.View, Text = schema + "." + name, Server = entry, Db = db, Schema = schema, Name = name };
            var item = MakeItem(node, IconTextHeader("view", new TextBlock { Text = node.Text, Foreground = WpfSettings.TextPrimary, TextTrimming = TextTrimming.None,   // 溢出直接截断（2026-10-29 用户裁定：不用 … 号）
                ClipToBounds = true, ToolTip = "双击：SELECT TOP 100 · 右键：查看定义" }));
            item.Items.Add(MakeListGroup("列", ListKind.Columns, entry, db, schema, name));
            item.MouseDoubleClick += (s, e) => RaiseSelectTop100(entry, db, schema, name);
            item.ContextMenu = BuildObjectMenu(entry, db, schema, name, "view", "查看定义", withSelectTop: true);
            return item;
        }

        private TreeViewItem MakeLeaf(string text, string tooltip, ListKind contextKind, string db, string schema, string name, ServerEntry entry = null, string icon = null)
        {
            var node = new SqlNode { Kind = NodeKind.Leaf, Text = text, Server = entry, Db = db, Schema = schema, Name = name, ListKind = contextKind };
            var item = MakeItem(node, IconTextHeader(icon, new TextBlock
            {
                Text = text,
                Foreground = WpfSettings.TextPrimary,   // 字色全树统一（2026-10-28 用户裁定：展开子树不再深浅混排）
                FontSize = 11.5,
                TextTrimming = TextTrimming.None,   // 溢出直接截断（2026-10-29 用户裁定：不用 … 号）
                ClipToBounds = true,
                ToolTip = tooltip,
            }));
            // 存储过程双击=EXEC 桩（三段式）；同义词双击=SELECT TOP 100；其余叶无动作。
            // 右键（2026-10-28 §5）：过程/函数/同义词=查看定义；列/键/索引/触发器/序列叶不装
            // 菜单（§0.8）。过程右键的「EXEC 桩」项 2026-10-29 用户裁定取消（语汇费解/双击已有）。
            if (contextKind == ListKind.Procs)
            {
                item.MouseDoubleClick += (s, e) => RaiseExecStub(entry, db, schema, name);
                item.ContextMenu = BuildObjectMenu(entry, db, schema, name, "proc", "查看定义");
            }
            else if (contextKind == ListKind.ScalarFuncs)
            {
                item.ContextMenu = BuildObjectMenu(entry, db, schema, name, "func", "查看定义");
            }
            else if (contextKind == ListKind.TableFuncs)
            {
                item.ContextMenu = BuildObjectMenu(entry, db, schema, name, "tvf", "查看定义");
            }
            else if (contextKind == ListKind.Synonyms)
            {
                item.MouseDoubleClick += (s, e) => RaiseSelectTop100(entry, db, schema, name);
                item.ContextMenu = BuildObjectMenu(entry, db, schema, name, "synonym", "查看定义（基对象）", withSelectTop: true);
            }
            return item;
        }

        /// <summary>对象行右键菜单（原生 ContextMenu，MakeMenuItem 先例）：首项查看定义 + 按类型
        /// 追加 SELECT TOP 100（与双击谓词共用）。</summary>
        private ContextMenu BuildObjectMenu(ServerEntry entry, string db, string schema, string name, string kind, string defLabel, bool withSelectTop = false)
        {
            var menu = new ContextMenu();
            menu.Items.Add(MakeMenuItem(defLabel, () => RaiseViewDef(entry, db, schema, name, kind)));
            if (withSelectTop) menu.Items.Add(MakeMenuItem("SELECT TOP 100", () => RaiseSelectTop100(entry, db, schema, name)));
            return menu;
        }

        private void RaiseViewDef(ServerEntry entry, string db, string schema, string name, string kind)
        {
            var h = ViewDefinitionRequested;
            if (h != null) h(new SqlViewDefRequest
            {
                Session = entry != null && entry.Session != null ? entry.Session : _state,   // LoadListGroup 同款会话解析
                Db = db,
                Schema = schema,
                Name = name,
                Kind = kind,
            });
        }

        private void RaiseNewQuery(ServerEntry entry, string db)
        {
            var h = QueryTextRequested;
            if (h != null) h(new SqlQueryTextRequest
            {
                Profile = entry != null ? entry.Profile : null,
                Database = db,
                Text = null,
            });
        }

        private void RaiseExecStub(ServerEntry entry, string db, string schema, string name)
        {
            var h = QueryTextRequested;
            if (h != null) h(new SqlQueryTextRequest
            {
                Profile = entry != null ? entry.Profile : null,
                Database = db,
                Text = "EXEC " + SqlPaneState.QuoteId(db) + "." + SqlPaneState.QuoteId(schema) + "." + SqlPaneState.QuoteId(name),
            });
        }

        private void RaiseSelectTop100(ServerEntry entry, string db, string schema, string name)
        {
            var h = QueryTextRequested;
            if (h != null) h(new SqlQueryTextRequest
            {
                Profile = entry != null ? entry.Profile : null,
                Database = db,
                Text = "SELECT TOP (100) * FROM " + SqlPaneState.QuoteId(db) + "." + SqlPaneState.QuoteId(schema) + "." + SqlPaneState.QuoteId(name),
            });
        }

        // ── 通用件 ──

        private TreeViewItem MakeItem(SqlNode node, object header)
        {
            var item = new TreeViewItem
            {
                Header = header,
                Tag = node,
                Foreground = WpfSettings.TextPrimary,
                FontSize = 12,
                Padding = new Thickness(1),
                Style = _itemStyle,   // 全行命中自绘模板（见 BuildFullRowItemStyle 注释）
            };
            // 右键先选中再弹菜单（2026-10-29 用户需求：不选中就弹菜单，用户不知道菜单作用在
            // 哪个节点上）。Preview 阶段先落选中，随后的 ContextMenu 打开时行已高亮；不置
            // Handled——菜单照常由右键抬起流程打开。
            item.PreviewMouseRightButtonDown += (s, e) => { item.IsSelected = true; item.Focus(); };
            node.Item = item;
            return item;
        }

        private TreeViewItem MakeLoading()
        {
            return MakeItem(new SqlNode { Kind = NodeKind.Loading }, new TextBlock { Text = "…", Foreground = WpfSettings.TextPrimary });
        }

        private TreeViewItem MakeError(string message)
        {
            return MakeItem(new SqlNode { Kind = NodeKind.ErrorInfo, Text = "加载失败" },
                new TextBlock { Text = "加载失败", Foreground = WpfSettings.DangerRed, ToolTip = message });
        }

        private static MenuItem MakeMenuItem(string header, Action onClick)
        {
            var mi = new MenuItem { Header = header, Foreground = WpfSettings.TextPrimary };
            mi.Click += (s, e) => onClick();
            return mi;
        }

        /// <summary>断开/页签关闭：清树停回调。</summary>
        public void Shutdown()
        {
            _disposed = true;
            try { _tree.Items.Clear(); } catch { }
            _servers.Clear();
        }

        // ── 执行历史分区布局（2026-11-06）：行 3 分隔条 / 行 4 面板；恢复与拖后钳制 ──

        /// <summary>历史面板（SqlPane 注入数据/接线事件用）。</summary>
        internal SqlHistoryPanel HistoryPanel { get { return _historyPanel; } }

        /// <summary>历史区行当前像素高（折叠态=0——行高转 Auto 由标题行自然高决定）。</summary>
        internal double HistoryRowHeight
        {
            get
            {
                var row = RowDefinitions.Count > 4 ? RowDefinitions[4] : null;
                return row != null && row.Height.GridUnitType == GridUnitType.Pixel ? row.Height.Value : 0;
            }
        }

        /// <summary>恢复历史区布局（SqlPane 启动恢复用；不触发持久化事件——_historyStateRestoring 在调用方管）。</summary>
        internal void ApplyHistoryLayout(double height, bool collapsed)
        {
            var h = Math.Max(SqlHistoryPanel.MinHeight, Math.Min(SqlHistoryPanel.MaxPersistedHeight, height));
            _lastHistoryHeight = h;
            RowDefinitions[4].Height = new GridLength(h, GridUnitType.Pixel);
            _historyPanel.SetCollapsed(collapsed);
            SyncHistoryLayout();
        }

        /// <summary>折叠/展开后的行高与分隔条联动（折叠=行 Auto 仅标题行＋分隔条 Collapsed；展开=记忆像素高）。</summary>
        private void SyncHistoryLayout()
        {
            var row = RowDefinitions[4];
            if (_historyPanel.IsCollapsed)
            {
                row.Height = new GridLength(1, GridUnitType.Auto);
                row.MaxHeight = double.PositiveInfinity;   // 折叠态不钳（Auto 行高=标题 26px，钳 80 反而撑高）
                _historySplit.Visibility = Visibility.Collapsed;
            }
            else
            {
                if (row.Height.GridUnitType != GridUnitType.Pixel)
                    row.Height = new GridLength(_lastHistoryHeight, GridUnitType.Pixel);
                _historySplit.Visibility = Visibility.Visible;
                ClampHistoryRowHeight();
            }
        }

        /// <summary>历史行高随面板实际高动态钳制（审核 P0）：30 头行＋5 拖条＋页脚 ~40＋树保底 120
        /// 之外才是历史行可用上限——矮窗口下固定行合计不得把页脚推出视口（钉底语义）。
        /// 幂等收敛到「用户高 ∩ 上限」：窗口变大后自动回弹记忆高（只压不弹会让构造期/矮窗的
        /// 钳制永久粘住）。构造期未布局（ActualHeight=0）跳过——Measure/Arrange 前钳会把
        /// 默认 180 压到 MinHeight 80（探针实录）。</summary>
        private void ClampHistoryRowHeight()
        {
            if (_historyPanel == null || _historyPanel.IsCollapsed || ActualHeight <= 0) return;
            double budget = ActualHeight - SqlPane.HeaderRowHeight - SqlHistoryPanel.SplitterHeight - 40 - 120;
            double max = Math.Max(SqlHistoryPanel.MinHeight, budget);
            var row = RowDefinitions[4];
            row.MaxHeight = max;
            double want = Math.Min(Math.Max(_lastHistoryHeight, SqlHistoryPanel.MinHeight), max);
            row.Height = new GridLength(want, GridUnitType.Pixel);
        }

        /// <summary>给 TreeView 装覆层细滚动条（ChatPanel 同款，机制见 SqlSubtleScrollBar；
        /// 构造 + Refresh 各一次：Refresh 重装是主题令牌换色后药丸 tint 跟随）。</summary>
        private void InstallSubtleScrollBar()
        {
            SqlSubtleScrollBar.InstallVertical(_tree);
            // 滚动条覆层化（2026-10-29 用户红框指认）：V 条浮在行内容右缘，不再预留 16px
            // 条带（空树时那条带看着就像一根竖框线）。药丸仅在可滚动时现形
            var svStyle = new Style(typeof(System.Windows.Controls.ScrollViewer));
            svStyle.Setters.Add(new Setter(Control.TemplateProperty, SqlSubtleScrollBar.BuildTreeOverlayTemplate()));
            _tree.Resources[typeof(System.Windows.Controls.ScrollViewer)] = svStyle;
        }
    }

    /// <summary>树发起查询请求负载（2026-10-29 每页签独立连接）：行所属档案 + 库 + 文本。
    /// Text=null=「新建查询」入口（纯新页签）；否则=对象双击/菜单的语句（面板看活动页签
    /// 是否同目标，同则追加、异则新开页签并自动连接该目标）。</summary>
    public sealed class SqlQueryTextRequest
    {
        public SqlProfile Profile;
        public string Database;
        public string Text;
    }

    /// <summary>查看定义请求负载（树→面板）：取数会话 + 对象四元组。Kind=树上下文粗类
    /// （table|view|proc|func|tvf|synonym）——仅防呆，分派以探测 type 码为准（方案 §0.11）。</summary>
    public sealed class SqlViewDefRequest
    {
        public SqlPaneState Session;
        public string Db, Schema, Name;
        public string Kind;
    }

    /// <summary>组搜索输入弹窗（右键「搜索…」打开）：标题带组名，预填当前词；
    /// 确定=应用词，清除=去词重载，取消/Esc=不动。Enter=确定。</summary>
    internal sealed class SearchPromptWindow : Window
    {
        private readonly TextBox _box = new TextBox { FontSize = 12.5, Padding = new Thickness(6, 4, 6, 4) };
        private bool _clear;

        private SearchPromptWindow(string groupName, string current)
        {
            Title = "搜索：" + groupName;
            Width = 340;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Background = WpfSettings.SubWindowBg;

            _box.Text = current ?? "";
            var tip = new TextBlock
            {
                Text = "按名称子串筛选（忽略大小写），只作用于本组",
                FontSize = 11.5,
                Foreground = WpfSettings.TextSecondary,
                Margin = new Thickness(0, 0, 0, 6),
                TextWrapping = TextWrapping.Wrap,
            };
            var ok = MakeBtn("确定", true);
            var clearBtn = MakeBtn("清除", false);
            var cancel = MakeBtn("取消", false);
            ok.MouseLeftButtonUp += (s, e) => { DialogResult = true; Close(); };
            clearBtn.MouseLeftButtonUp += (s, e) => { _clear = true; DialogResult = true; Close(); };
            cancel.MouseLeftButtonUp += (s, e) => { DialogResult = false; Close(); };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            row.Children.Add(cancel);
            row.Children.Add(clearBtn);
            row.Children.Add(ok);
            var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
            panel.Children.Add(_box);
            panel.Children.Add(tip);
            panel.Children.Add(row);
            Content = panel;

            Loaded += (s, e) =>
            {
                _box.Background = WpfSettings.InputBg;
                _box.Foreground = WpfSettings.TextPrimary;
                _box.BorderBrush = WpfSettings.InputBorder;
                _box.CaretBrush = WpfSettings.AccentBrush;
                _box.Focus();
                _box.SelectAll();
            };
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { DialogResult = false; Close(); }
                else if (e.Key == Key.Enter) { e.Handled = true; DialogResult = true; Close(); }
            };
        }

        /// <summary>模态询问。返回 true=确定/清除（clear 标示哪种）；word=输入词。</summary>
        public static bool Show(Window owner, string groupName, string current, out string word, out bool clear)
        {
            word = null;
            clear = false;
            var w = new SearchPromptWindow(groupName, current) { Owner = owner };
            if (w.ShowDialog() != true) return false;
            if (w._clear) { clear = true; return true; }
            word = w._box.Text;
            return true;
        }

        private static Border MakeBtn(string text, bool primary)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(14, 6, 14, 6),
                Margin = new Thickness(6, 0, 0, 0),
                Background = primary ? WpfSettings.AccentBrush : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                BorderBrush = WpfSettings.CardBorder,
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 12.5, Foreground = primary ? Brushes.White : WpfSettings.TextSecondary },
            };
            b.MouseEnter += (s, e) => { if (!primary) b.Background = WpfSettings.ListHover; };
            b.MouseLeave += (s, e) => { if (!primary) b.Background = Brushes.Transparent; };
            return b;
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 结果网格（2026-10-30 用户需求：行 hover / 单元格区域选择 / 右键复制（含·不含标题）/
    /// 行号 / 全选 / 列过滤器）。三处 WPF 内置能力不足，各有实证：
    /// ①DataGridRow.Background 被 DataGrid.RowBackground 强制 coerce——样式触发器与 Style
    ///   Setter 全被压掉（探针：RowBackground=Red 时选中触发器绿地仍显红），行底/悬停/选中
    ///   改由自绘行模板里的 Border 承担；
    /// ②"编程选中单元格"无公开 API（CurrentCell 只挪当前格不产生选区），右键先选中用一次
    ///   合成左键事件走内置选区逻辑（PreviewMouseRightButtonDown 里先落选区再弹菜单）；
    /// ③DataView.RowFilter 表达式吃不了含 "]"/引号的自定义列名，过滤改 ListCollectionView
    ///   的 Filter 委托（CLR 谓词，任意列名/值通吃）。
    /// 列过滤=Excel 式弹层：「数字/文本/日期筛选」按列值类型给出对应算子（文本：包含/开头/结尾 +
    /// 通配符 * ? % + 区分大小写；数字：比较/介于/前 N 项/大于·小于平均值；日期：早于/晚于/介于 +
    /// 今天/昨天/最近 7 天/本月/今年；两类都补 IS NULL/IS NOT NULL）。操作符做成规范下拉
    /// （分组小标题 + 短中文名 + 当前项勾选，Excel 子菜单口径），操作数随算子显隐
    /// （介于=下界/上界两框，预设算子给「无需输入值」提示）；搜索、(全选) 值清单
    /// （每值带行数计数，唯一值全量列出）。NULL 与空串分开列项
    /// （NULL 键=NullKey），勾选/条件互斥：一选算子值勾选整块收起（不必等操作数填完），
    /// 算子归零/清除筛选后清单原样可用。
    /// 表头漏斗平时隐藏，悬停该列/生效过滤/弹层打开才显形，固定在列头最右缘；排序 ↑↓ 两钮在漏斗
    /// 前方，过滤列的清除 × 在漏斗后方（悬停/弹层时显形，点它不打开弹层直接清）；点击列头循环
    /// 升序→降序→取消。结果值都是字符串，比较/排序时数字优先、日期次之、文本兜底（空值排序恒沉底）。
    /// 筛选态在网格外有常驻呈现（SqlResultFrame：顶部全局快速筛选条 + 底部行数/条件 chips/清除全部）；
    /// 右键单元格可按值筛选/排除；Ctrl+Shift+L=有筛选则全清、无筛选则聚焦快速筛选框。
    /// 复制走 SqlClip（本机 OLE 剪贴板损坏，Win32 直写）。
    /// </summary>
    internal sealed class SqlResultGrid : DataGrid
    {
        // 线稿（Lucide 24 网格 × 0.5 落 12 网格，图标族同款细描边 1.2）
        private const string GeoFunnel = "M11,1.5 H1 L5,6.2 V9.5 L7,10.5 V6.2 Z";
        private const string GeoSelectAll = "M3,3 H11 L3,11 Z";
        private const string GeoChevronDown = "M2.5,4.5 L6,8 L9.5,4.5";
        private const string GeoArrowUp = "M6,10.5 V2 M2.5,5.5 L6,2 L9.5,5.5";
        private const string GeoArrowDown = "M6,1.5 V10 M2.5,6.5 L6,10 L9.5,6.5";
        private const string GeoSearch = "M9.5,5.5 A4,4 0 1,1 1.5,5.5 A4,4 0 1,1 9.5,5.5 M8.3,8.3 L10.8,10.8";
        private const string GeoClose = "M3.5,3.5 L8.5,8.5 M8.5,3.5 L3.5,8.5";
        private const string GeoCheck = "M2.5,6.5 L5,9 L9.5,3";

        /// <summary>NULL 值的值通道键：与空串（""）区分——数据库结果里两者语义不同。</summary>
        internal const string NullKey = "\u0000NULL";

        private readonly DataTable _table;
        private readonly ListCollectionView _view;
        private readonly Dictionary<DataGridColumn, string> _names = new Dictionary<DataGridColumn, string>();
        // 列过滤状态：值清单（Excel 式勾选）与自定义条件（>,<,between…）可叠加，同列 AND。
        // 只存生效中的条件（操作数不齐不落盘，漏斗不亮）。
        private readonly Dictionary<string, ColumnFilter> _filters =
            new Dictionary<string, ColumnFilter>(StringComparer.OrdinalIgnoreCase);
        private readonly List<HeaderParts> _headers = new List<HeaderParts>();
        // 原始行序（同值排序时保稳定，不把无关行搅乱）
        private readonly Dictionary<object, int> _order = new Dictionary<object, int>();
        // 结果表构造后不变：不同值/计数/类型各缓存一次（弹层反复开、每次勾选都查）
        private readonly Dictionary<string, List<string>> _distinctCache =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, int>> _countCache =
            new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ColumnKind> _kindCache =
            new Dictionary<string, ColumnKind>(StringComparer.OrdinalIgnoreCase);

        // 当前排序（空名=不排序）；漏斗显隐看悬停列/过滤态/弹层列
        private string _sortName;
        private bool _sortDesc;
        private DataGridColumn _hoverColumn;

        // 全局快速筛选（顶部搜索条）：空格拆词 AND、200ms 去抖；条件按行缓存走 CLR 谓词
        private string _quickText = "";
        private string[] _quickTerms = new string[0];
        private DispatcherTimer _quickTimer;
        private SqlResultFrame _frame;

        /// <summary>筛选状态变化（列条件/值清单/快速筛选）——外部状态条据此重绘。</summary>
        internal event Action FilterStateChanged;

        private MenuItem _miCopy;
        private MenuItem _miCopyHeader;
        private MenuItem _miAll;
        private MenuItem _miFilterValue;
        private MenuItem _miExcludeValue;
        private DataGridColumn _ctxColumn;
        private string _ctxKey;
        private bool _ctxHasCell;
        // 弹层宿主是窗口里的 Adorner 而不是 Popup：Popup 是独立无主 HWND，IME 候选框会贴
        // 屏幕左上角、定位不到值输入框附近（2026-10-30 用户实测）；窗口内浮层与网格同一
        // HWND，输入法和主窗口其它输入框一致。
        private AdornerLayer _filterLayer;
        private FilterPopupAdorner _filterAdorner;
        private Border _filterPopupShell;
        private Window _popupWindow;
        private List<FilterItem> _filterItems;
        private Style _cornerStyle;
        private bool _filterBulk;
        // 弹层条件区（关闭即清空；探针按真实控件驱动）
        private DataGridColumn _popupColumn;
        private ColumnKind _popupKind;
        private FilterOp[] _popupOps;
        private Border _popupOpBtn;
        private TextBlock _popupOpText;
        private Border _popupOpFlyout;
        private List<Border> _popupOpRows;
        private List<string> _popupOpLabels;
        private List<string> _popupOpGroups;
        private TextBlock _popupNoValueHint;
        private Border _popupValueAHost;
        private Border _popupValueBHost;
        private TextBox _popupValueA;
        private TextBox _popupValueB;
        private TextBlock _popupValueAHint;
        private TextBlock _popupValueBHint;
        private Border _popupAndMark;
        private Border _popupTextHintHost;
        private CheckBox _popupMatchCase;
        private TextBlock _popupCount;
        private CheckBox _popupAllCheck;
        private Border _popupAllHost;
        private Action _popupAllCheckAction;
        private ListBox _popupValueList;
        private Border _popupSearchHost;
        private string _popupMenuLabel;
        private Action _popupClearAll;
        private bool _popupHasOp;
        private FilterOp _popupOp;

        private sealed class HeaderParts
        {
            public DataGridColumn Column;
            public TextBlock Text;
            public Path Funnel;
            public Border Btn;
            public Border AscBtn;
            public Border DescBtn;
            public Border ClearBtn;
            public Path AscIcon;
            public Path DescIcon;
            public Border Actions;
            public Action PlaceActions;
        }

        internal SqlResultGrid(DataTable table)
        {
            _table = table;
            AutoGenerateColumns = false;
            IsReadOnly = true;
            CanUserAddRows = false;
            CanUserDeleteRows = false;
            CanUserResizeRows = false;
            CanUserResizeColumns = false;
            CanUserSortColumns = false;          // 排序自持（数值/日期感知 + 与过滤叠加），WPF 内建排序只认 SortMemberPath
            HeadersVisibility = DataGridHeadersVisibility.All;
            SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;
            SelectionMode = DataGridSelectionMode.Extended;
            ClipboardCopyMode = DataGridClipboardCopyMode.None;   // 复制语义自持（含/不含标题）
            GridLinesVisibility = DataGridGridLinesVisibility.None;
            RowHeight = 24;
            RowHeaderWidth = 44;
            // 关视图当前项同步：否则 ItemsSource 是集合视图时装载即把首行选成整行高亮
            IsSynchronizedWithCurrentItem = false;
            // 不用行详情：自定义行模板没绑详情可见性（默认模板靠绑定收起），默认值下每行会多渲染行对象
            RowDetailsVisibilityMode = DataGridRowDetailsVisibilityMode.Collapsed;
            EnableRowVirtualization = true;
            EnableColumnVirtualization = true;
            BorderThickness = new Thickness(0);
            FontSize = 12;
            VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);

            var rows = new List<DataRowView>();
            foreach (DataRowView rv in table.DefaultView) rows.Add(rv);
            for (int i = 0; i < rows.Count; i++) _order[rows[i]] = i;
            _view = new ListCollectionView(rows) { Filter = RowMatches };
            ItemsSource = _view;

            LoadingRow += (s, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString();
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (s, e) => { DoCopy(false); e.Handled = true; }));
            PreviewMouseRightButtonDown += OnRightButtonDown;
            // 漏斗显隐跟着鼠标所在列走；列头点击=排序循环（列头是 ButtonBase，Click 冒泡到网格）
            AddHandler(Mouse.MouseMoveEvent, new MouseEventHandler(OnGridMouseMove), true);
            MouseLeave += (s, e) => SetHoverColumn(null);
            AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnHeaderClick), true);
            PreviewKeyDown += OnGridPreviewKeyDown;
            Loaded += (s, e) => ApplyCornerStyle();
            Unloaded += (s, e) => { CloseFilterPopup(); StopQuickTimer(); };
            BuildMenu();
            ApplyTheme();
        }

        // ── 列 ──

        internal void AddResultColumn(string name, double width)
        {
            var column = new DataGridTextColumn
            {
                Width = new DataGridLength(width, DataGridLengthUnitType.Pixel),
                MaxWidth = 380,
                Binding = new Binding
                {
                    Converter = SqlResultView.RowColumnConverter.Instance,
                    ConverterParameter = name,
                },
                ElementStyle = BuildCellTextStyle(),
                CellStyle = BuildCellStyle(),
            };
            column.Header = BuildHeaderContent(column, name);
            _names[column] = name;
            Columns.Add(column);
        }

        private FrameworkElement BuildHeaderContent(DataGridColumn column, string name)
        {
            var text = new TextBlock
            {
                Text = name,
                FontSize = 11.5,
                Foreground = WpfSettings.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = name,
            };
            // 排序 ↑↓ 在漏斗前方，显隐与漏斗同逻辑（悬停该列/该列已排序才显形）。
            // 三个钮走右上叠加层（Canvas 不参与测量）而不是网格列：列宽窄到 60px 时也不
            // 把列头内容撑宽；显形时把列名右缘让出来（只缩省略号），底色兜住首帧重叠。
            var ascIcon = IconPath(GeoArrowUp);
            var descIcon = IconPath(GeoArrowDown);
            var funnel = IconPath(GeoFunnel);
            var ascBtn = BuildHeaderIconButton(ascIcon, "升序排序（再点取消）",
                new Thickness(0), () => ToggleSortDirection(column, false));
            var descBtn = BuildHeaderIconButton(descIcon, "降序排序（再点取消）",
                new Thickness(0), () => ToggleSortDirection(column, true));
            Border funnelBtn = null;
            funnelBtn = BuildHeaderIconButton(funnel, "筛选该列（值清单 + 自定义条件）",
                new Thickness(0, 0, 2, 0), () => OpenFilterPopup(column, funnelBtn));
            // 过滤列的「×」：悬停/弹层期间显形，点击直接清该列筛选（不打开弹层）
            var clearBtn = BuildHeaderIconButton(IconPath(GeoClose), "清除该列筛选",
                new Thickness(0), () => ClearColumnFilter(column));
            var actions = new Border
            {
                Background = WpfSettings.TableHeaderBg,
                Padding = new Thickness(1, 0, 0, 0),
                Visibility = Visibility.Collapsed,   // 无钮显形时整层收起：不拿底色盖住列名尾字
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { ascBtn, descBtn, funnelBtn, clearBtn },
                },
            };
            var overlay = new Canvas();
            overlay.Children.Add(actions);
            Action placeActions = () =>
            {
                Canvas.SetLeft(actions, overlay.ActualWidth - actions.ActualWidth);
                Canvas.SetTop(actions, (overlay.ActualHeight - actions.ActualHeight) / 2);
                // 钮显形时把列名让出来（只缩省略号，文字左对齐不动）；隐藏即还给列名
                double reserve = actions.Visibility == Visibility.Visible ? actions.ActualWidth + 1 : 4;
                if (Math.Abs(text.Margin.Right - reserve) > 0.5)
                    text.Margin = new Thickness(text.Margin.Left, text.Margin.Top, reserve, text.Margin.Bottom);
            };
            overlay.SizeChanged += (s, e) => placeActions();
            actions.SizeChanged += (s, e) => placeActions();

            var content = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
            content.Children.Add(text);
            content.Children.Add(overlay);
            _headers.Add(new HeaderParts
            {
                Column = column,
                Text = text,
                Funnel = funnel,
                Btn = funnelBtn,
                AscBtn = ascBtn,
                DescBtn = descBtn,
                ClearBtn = clearBtn,
                AscIcon = ascIcon,
                DescIcon = descIcon,
                Actions = actions,
                PlaceActions = placeActions,
            });
            return content;
        }

        private static Path IconPath(string geometry)
        {
            return new Path
            {
                Data = Geometry.Parse(geometry),
                Stroke = WpfSettings.TextTertiary,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.None,
                Width = 12,
                Height = 12,
                SnapsToDevicePixels = true,
            };
        }

        /// <summary>表头图标钮（排序 ↑↓ / 漏斗 / 清筛选 ×）。平时 Collapsed 不占列宽；点击不许
        /// 下发列头（否则又走了列头点击的排序循环）。</summary>
        private static Border BuildHeaderIconButton(Path icon, string tip, Thickness margin, Action onClick)
        {
            var btn = new Border
            {
                Width = 13,
                Height = 16,
                CornerRadius = new CornerRadius(3),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = tip,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = margin,
                Visibility = Visibility.Collapsed,
                Child = icon,
            };
            btn.MouseEnter += (s, e) => btn.Background = WpfSettings.ListHover;
            btn.MouseLeave += (s, e) => btn.Background = Brushes.Transparent;
            btn.PreviewMouseLeftButtonDown += (s, e) => e.Handled = true;
            btn.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return btn;
        }

        // ── 主题 ──

        /// <summary>主题刷新（构建时 + SqlResultView.ApplyTheme 每主题重刷）：行模板/列头/
        /// 行号头/单元格样式全部按当前令牌重建——显式 Style 属性赋值才会作用到已有行。</summary>
        internal void ApplyTheme()
        {
            Background = WpfSettings.CardBg;
            Foreground = WpfSettings.TextPrimary;
            RowBackground = null;   // 行底走自绘模板（RowBackground 会 coerce 掉行模板以外的所有行底设置）
            RowStyle = BuildRowStyle();
            ColumnHeaderStyle = BuildColumnHeaderStyle();
            RowHeaderStyle = BuildRowHeaderStyle();
            foreach (var c in Columns) c.CellStyle = BuildCellStyle();
            foreach (var h in _headers)
            {
                h.Text.Foreground = WpfSettings.TextPrimary;
                h.Funnel.Stroke = IsFiltered(h.Column) ? WpfSettings.AccentBrush : WpfSettings.TextTertiary;
                h.Actions.Background = WpfSettings.TableHeaderBg;
            }
            if (_miCopy != null)
            {
                _miCopy.Foreground = WpfSettings.TextPrimary;
                _miCopyHeader.Foreground = WpfSettings.TextPrimary;
                _miAll.Foreground = WpfSettings.TextPrimary;
                _miFilterValue.Foreground = WpfSettings.TextPrimary;
                _miExcludeValue.Foreground = WpfSettings.TextPrimary;
            }
            ApplyCornerStyle();
            UpdateHeaderSortState();
            SqlSubtleScrollBar.Refresh(this);   // 滚动条药丸 tint 随主题重烙（构建时烙定，切主题须重建）
            CloseFilterPopup();   // 弹层是独立视觉树，主题切换后旧画刷不会自动跟——直接关掉最诚实
            if (_frame != null) _frame.ApplyTheme();   // 壳（快速筛选条/状态条/chips）同批换色
        }

        private bool IsFiltered(DataGridColumn column)
        {
            string name;
            ColumnFilter f;
            return column != null && _names.TryGetValue(column, out name)
                && _filters.TryGetValue(name, out f) && f.Active;
        }

        // ── 表头漏斗显隐（平时隐藏：悬停该列 / 被过滤 / 弹层打开才显形） ──

        private void OnGridMouseMove(object sender, MouseEventArgs e)
        {
            var src = e.OriginalSource as DependencyObject;
            var cell = FindAncestor<DataGridCell>(src);
            DataGridColumn col = cell != null ? cell.Column : null;
            if (col == null)
            {
                var header = FindAncestor<DataGridColumnHeader>(src);
                if (header != null) col = header.Column;
            }
            SetHoverColumn(col);
        }

        private void SetHoverColumn(DataGridColumn column)
        {
            if (ReferenceEquals(_hoverColumn, column)) return;
            _hoverColumn = column;
            UpdateHeaderActions();
        }

        /// <summary>表头动作钮显隐：漏斗=悬停列/被过滤/弹层列；排序 ↑↓=悬停列时两个都给，
        /// 平时只留当前方向那一个（排序状态照常可见）；清除 ×=过滤列且悬停/弹层时给。
        /// 未显形的钮用 Collapsed（不占列头宽度，窄列也不吃列名）。</summary>
        private void UpdateHeaderActions()
        {
            foreach (var h in _headers)
            {
                bool inPopup = ReferenceEquals(h.Column, _popupColumn);
                bool hover = ReferenceEquals(h.Column, _hoverColumn) || inPopup;
                bool filtered = IsFiltered(h.Column);
                bool sorted = IsSorted(h.Column);
                h.Btn.Visibility = filtered || hover ? Visibility.Visible : Visibility.Collapsed;
                h.AscBtn.Visibility = hover || (sorted && !_sortDesc) ? Visibility.Visible : Visibility.Collapsed;
                h.DescBtn.Visibility = hover || (sorted && _sortDesc) ? Visibility.Visible : Visibility.Collapsed;
                h.ClearBtn.Visibility = filtered && hover ? Visibility.Visible : Visibility.Collapsed;
                h.Actions.Visibility = filtered || hover || sorted ? Visibility.Visible : Visibility.Collapsed;
                h.Btn.ToolTip = FilterTip(h.Column);
                h.PlaceActions();
            }
        }

        /// <summary>漏斗提示：未过滤=操作说明；已过滤=当前生效条件（值个数/条件摘要）。</summary>
        private string FilterTip(DataGridColumn column)
        {
            ColumnFilter f;
            if (!_filters.TryGetValue(ColumnName(column), out f) || !f.Active)
                return "筛选该列（值清单 + 自定义条件）";
            var parts = new List<string>();
            if (f.Values != null) parts.Add(f.Values.Count + " 个值");
            if (f.Condition != null) parts.Add(ConditionSummary(f.Condition));
            return "已筛选：" + string.Join(" · ", parts);
        }

        private bool IsSorted(DataGridColumn column)
        {
            return !string.IsNullOrEmpty(_sortName)
                && string.Equals(ColumnName(column), _sortName, StringComparison.OrdinalIgnoreCase);
        }

        // ── 排序（值感知，与过滤叠加） ──

        private void OnHeaderClick(object sender, RoutedEventArgs e)
        {
            var header = FindAncestor<DataGridColumnHeader>(e.OriginalSource as DependencyObject);
            if (header == null || header.Column == null || !_names.ContainsKey(header.Column)) return;
            CycleSort(header.Column);
        }

        /// <summary>列头点击循环：未排序 → 升序 → 降序 → 取消。</summary>
        private void CycleSort(DataGridColumn column)
        {
            var name = ColumnName(column);
            if (!string.Equals(_sortName, name, StringComparison.OrdinalIgnoreCase))
            {
                _sortName = name;
                _sortDesc = false;
            }
            else if (!_sortDesc)
            {
                _sortDesc = true;
            }
            else
            {
                _sortName = null;
                _sortDesc = false;
            }
            ApplySort();
        }

        /// <summary>表头 ↑/↓ 钮：直接指方向；再点同向=取消排序。</summary>
        private void ToggleSortDirection(DataGridColumn column, bool desc)
        {
            var name = ColumnName(column);
            if (string.Equals(_sortName, name, StringComparison.OrdinalIgnoreCase) && _sortDesc == desc)
                SetSort(null, false);
            else
                SetSort(name, desc);
        }

        private void SetSort(string name, bool desc)
        {
            _sortName = name;
            _sortDesc = desc;
            ApplySort();
        }

        private void ApplySort()
        {
            UnselectAllCells();
            UnselectAll();
            _view.CustomSort = string.IsNullOrEmpty(_sortName) ? null : new RowComparer(this, _sortName, _sortDesc);
            UpdateHeaderSortState();
        }

        /// <summary>排序方向指示：该列排序中，对应方向箭头转强调色，另一个保持灰。</summary>
        private void UpdateHeaderSortState()
        {
            foreach (var h in _headers)
            {
                bool sorted = IsSorted(h.Column);
                h.AscIcon.Stroke = sorted && !_sortDesc ? WpfSettings.AccentBrush : WpfSettings.TextTertiary;
                h.DescIcon.Stroke = sorted && _sortDesc ? WpfSettings.AccentBrush : WpfSettings.TextTertiary;
            }
            UpdateHeaderActions();
        }

        /// <summary>值感知比较：两侧都像数字按数值、都像日期按时间、否则不区分大小写文本；
        /// 空值（NULL/空串）升降序都沉底——负号翻到空值上就浮顶了，必须单独判。</summary>
        internal static int CompareSortValues(string a, string b, bool desc)
        {
            bool ea = string.IsNullOrEmpty(a), eb = string.IsNullOrEmpty(b);
            if (ea || eb)
            {
                if (ea && eb) return 0;
                return ea ? 1 : -1;
            }
            int c = CompareComparable(a, b);
            return desc ? -c : c;
        }

        private static int CompareComparable(string a, string b)
        {
            decimal na, nb;
            if (decimal.TryParse(a, NumberStyles.Any, CultureInfo.CurrentCulture, out na)
                && decimal.TryParse(b, NumberStyles.Any, CultureInfo.CurrentCulture, out nb))
                return na.CompareTo(nb);
            DateTime ta, tb;
            if (DateTime.TryParse(a, CultureInfo.CurrentCulture, DateTimeStyles.None, out ta)
                && DateTime.TryParse(b, CultureInfo.CurrentCulture, DateTimeStyles.None, out tb))
                return ta.CompareTo(tb);
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class RowComparer : System.Collections.IComparer
        {
            private readonly SqlResultGrid _grid;
            private readonly string _name;
            private readonly bool _desc;

            public RowComparer(SqlResultGrid grid, string name, bool desc)
            {
                _grid = grid;
                _name = name;
                _desc = desc;
            }

            public int Compare(object x, object y)
            {
                if (ReferenceEquals(x, y)) return 0;
                var rx = x as DataRowView;
                var ry = y as DataRowView;
                int c = CompareSortValues(rx == null ? "" : CellText(rx.Row, _name),
                                          ry == null ? "" : CellText(ry.Row, _name), _desc);
                if (c != 0) return c;
                // 同值按原始行序：排序不搅乱无关行（视图排序不保证稳定）
                int ix, iy;
                if (_grid._order.TryGetValue(x, out ix) && _grid._order.TryGetValue(y, out iy))
                    return ix.CompareTo(iy);
                return 0;
            }
        }

        private Style BuildRowStyle()
        {
            var style = new Style(typeof(DataGridRow));
            style.Setters.Add(new Setter(Control.TemplateProperty, BuildRowTemplate()));
            return style;
        }

        private ControlTemplate BuildRowTemplate()
        {
            var xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type DataGridRow}'>" +
                    "<Border x:Name='RowBg' Background='" + Hex(WpfSettings.CardBg) + "' SnapsToDevicePixels='True'>" +
                        "<SelectiveScrollingGrid>" +
                            "<SelectiveScrollingGrid.ColumnDefinitions>" +
                                "<ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/>" +
                            "</SelectiveScrollingGrid.ColumnDefinitions>" +
                            "<SelectiveScrollingGrid.RowDefinitions>" +
                                "<RowDefinition Height='*'/><RowDefinition Height='Auto'/>" +
                            "</SelectiveScrollingGrid.RowDefinitions>" +
                            "<DataGridRowHeader x:Name='PART_RowHeader' Grid.Column='0' Grid.Row='0' Grid.RowSpan='2' " +
                                               "SelectiveScrollingGrid.SelectiveScrollingOrientation='Vertical'/>" +
                            "<DataGridCellsPresenter x:Name='PART_CellsPresenter' Grid.Column='1' Grid.Row='0' " +
                                                    "ItemsPanel='{TemplateBinding ItemsPanel}' SnapsToDevicePixels='True'/>" +
                            // 详情可见性必须绑行属性（默认模板同款）：不绑则呈现器恒可见，每行多渲染行对象
                            "<DataGridDetailsPresenter x:Name='PART_DetailsPresenter' Grid.Column='1' Grid.Row='1' " +
                                                        "Visibility='{TemplateBinding DetailsVisibility}'/>" +
                        "</SelectiveScrollingGrid>" +
                    "</Border>" +
                    "<ControlTemplate.Triggers>" +
                        "<Trigger Property='IsMouseOver' Value='True'>" +
                            "<Setter TargetName='RowBg' Property='Background' Value='" + Hex(WpfSettings.ListHover) + "'/>" +
                        "</Trigger>" +
                        "<Trigger Property='IsSelected' Value='True'>" +
                            "<Setter TargetName='RowBg' Property='Background' Value='" + Hex(WpfSettings.ListSelected) + "'/>" +
                        "</Trigger>" +
                    "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            return (ControlTemplate)XamlReader.Parse(xaml);
        }

        private Style BuildColumnHeaderStyle()
        {
            var style = new Style(typeof(DataGridColumnHeader));
            style.Setters.Add(new Setter(Control.BackgroundProperty, WpfSettings.TableHeaderBg));
            style.Setters.Add(new Setter(Control.ForegroundProperty, WpfSettings.TextPrimary));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 11.5));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 2, 6, 2)));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, WpfSettings.Divider));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            var template =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type DataGridColumnHeader}'>" +
                    "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' " +
                            "BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>" +
                        // 必须铺满：漏斗/排序箭头要贴列头最右缘（Left 对齐时内容只有文本宽）
                        "<ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Stretch' VerticalAlignment='Center'/>" +
                    "</Border>" +
                "</ControlTemplate>";
            style.Setters.Add(new Setter(Control.TemplateProperty, XamlReader.Parse(template)));
            return style;
        }

        private Style BuildRowHeaderStyle()
        {
            var style = new Style(typeof(DataGridRowHeader));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.ForegroundProperty, WpfSettings.TextTertiary));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 11.0));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            var template =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type DataGridRowHeader}'>" +
                    "<Border Background='Transparent' BorderBrush='" + Hex(WpfSettings.Divider) + "' " +
                            "BorderThickness='0,0,1,1' SnapsToDevicePixels='True'>" +
                        "<ContentPresenter Margin='0,0,8,0' HorizontalAlignment='Right' VerticalAlignment='Center'/>" +
                    "</Border>" +
                "</ControlTemplate>";
            style.Setters.Add(new Setter(Control.TemplateProperty, XamlReader.Parse(template)));
            return style;
        }

        private Style BuildCellStyle()
        {
            var style = new Style(typeof(DataGridCell));
            // 单元格发丝线（2026-10-29 用户裁定"用极细线分隔"）：1px Divider 横竖双线
            style.Setters.Add(new Setter(DataGridCell.BorderBrushProperty, WpfSettings.Divider));
            style.Setters.Add(new Setter(DataGridCell.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            style.Setters.Add(new Setter(DataGridCell.FocusVisualStyleProperty, null));
            // 区域选中=文本选中蓝（2026-10-30 用户需求"选择区域单元格内容"）：整块可见，
            // 与行 hover/行选中的中性灰区分开
            var sel = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(DataGridCell.BackgroundProperty, WpfSettings.SelectionBg));
            sel.Setters.Add(new Setter(DataGridCell.ForegroundProperty, WpfSettings.TextPrimary));
            style.Triggers.Add(sel);
            return style;
        }

        private static Style BuildCellTextStyle()
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
            style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(4, 0, 4, 0)));
            return style;
        }

        /// <summary>全选角钮（ScrollViewer 模板里带显式 Style 的角钮）——显式 Style 压过
        /// 隐式资源，只能找到实例回写 Style 才能跟主题。主题模板没给它 x:Name（实测 Name
        /// 为空串），按命令 DataGrid.SelectAllCommand 识别。</summary>
        private void ApplyCornerStyle()
        {
            _cornerStyle = BuildCornerStyle();
            var btn = FindCornerButton(this);
            if (btn != null) btn.Style = _cornerStyle;
        }

        private Style BuildCornerStyle()
        {
            var style = new Style(typeof(Button));
            var xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type Button}'>" +
                    "<Border x:Name='CornerBg' Background='" + Hex(WpfSettings.TableHeaderBg) + "' " +
                            "BorderBrush='" + Hex(WpfSettings.Divider) + "' BorderThickness='0,0,1,1' SnapsToDevicePixels='True'>" +
                        "<Path Data='" + GeoSelectAll + "' Width='14' Height='14' Stretch='None' " +
                              "Fill='" + Hex(WpfSettings.TextTertiary) + "' HorizontalAlignment='Center' VerticalAlignment='Center'/>" +
                    "</Border>" +
                    "<ControlTemplate.Triggers>" +
                        "<Trigger Property='IsMouseOver' Value='True'>" +
                            "<Setter TargetName='CornerBg' Property='Background' Value='" + Hex(WpfSettings.ListHover) + "'/>" +
                        "</Trigger>" +
                    "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            style.Setters.Add(new Setter(Control.TemplateProperty, XamlReader.Parse(xaml)));
            style.Setters.Add(new Setter(Control.FocusableProperty, false));
            return style;
        }

        private static Button FindCornerButton(DependencyObject root)
        {
            if (root == null) return null;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var b = child as Button;
                if (b != null && b.Command == DataGrid.SelectAllCommand) return b;
                var r = FindCornerButton(child);
                if (r != null) return r;
            }
            return null;
        }

        private static string Hex(Brush brush)
        {
            var scb = brush as SolidColorBrush;
            var c = scb == null ? Colors.Transparent : scb.Color;
            return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        }

        // ── 复制 ──

        private void BuildMenu()
        {
            _miCopy = new MenuItem { Header = "复制", InputGestureText = "Ctrl+C", Foreground = WpfSettings.TextPrimary };
            _miCopy.Click += (s, e) => DoCopy(false);
            _miCopyHeader = new MenuItem { Header = "复制（含标题）", Foreground = WpfSettings.TextPrimary };
            _miCopyHeader.Click += (s, e) => DoCopy(true);
            var miAll = new MenuItem { Header = "全选", InputGestureText = "Ctrl+A", Foreground = WpfSettings.TextPrimary };
            miAll.Click += (s, e) => ApplicationCommands.SelectAll.Execute(null, this);
            _miAll = miAll;
            _miFilterValue = new MenuItem { Header = "仅显示此值", Foreground = WpfSettings.TextPrimary };
            _miFilterValue.Click += (s, e) => ApplyValueFilterCore(_ctxColumn, _ctxKey, false);
            _miExcludeValue = new MenuItem { Header = "排除此值", Foreground = WpfSettings.TextPrimary };
            _miExcludeValue.Click += (s, e) => ApplyValueFilterCore(_ctxColumn, _ctxKey, true);
            var menu = new ContextMenu();
            menu.Items.Add(_miCopy);
            menu.Items.Add(_miCopyHeader);
            menu.Items.Add(new Separator());
            menu.Items.Add(miAll);
            menu.Items.Add(new Separator());
            menu.Items.Add(_miFilterValue);
            menu.Items.Add(_miExcludeValue);
            menu.Opened += (s, e) => UpdateContextMenuState();
            ContextMenu = menu;
        }

        /// <summary>右键菜单可用态：复制看选区，按值筛选只看右键落点是否在数据格上。</summary>
        private void UpdateContextMenuState()
        {
            bool can = HasCopyableSelection();
            _miCopy.IsEnabled = can;
            _miCopyHeader.IsEnabled = can;
            _miFilterValue.IsEnabled = _ctxHasCell;
            _miExcludeValue.IsEnabled = _ctxHasCell;
        }

        /// <summary>按值筛选/排除值（右键菜单）：走既有值清单通道，其它列筛选保持不变。</summary>
        private void ApplyValueFilterCore(DataGridColumn column, string key, bool exclude)
        {
            if (column == null || key == null) return;
            var name = ColumnName(column);
            var keep = DistinctValues(name)
                .Where(v => exclude
                    ? !string.Equals(v, key, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(v, key, StringComparison.OrdinalIgnoreCase))
                .ToList();
            ApplyColumnFilter(name, keep);
        }

        private bool HasCopyableSelection()
        {
            if (SelectedCells != null && SelectedCells.Count > 0) return true;
            if (SelectedItems != null && SelectedItems.Count > 0) return true;
            return CurrentCell.IsValid && CurrentCell.Item != null && CurrentCell.Column != null;
        }

        private void DoCopy(bool includeHeader)
        {
            var text = BuildSelectionText(includeHeader);
            if (text == null) return;
            if (!SqlClip.SetText(text))
                MessageBox.Show("剪贴板被占用，复制失败——请重试", "SQL 结果复制", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>选区 → 制表符分隔文本（SSMS/Excel 粘贴口径）。选中单元格=按外接矩形整块
        /// 复制（Excel 块选同语义）；行头整行选中=全列；只有当前格=该格。行号是栏位装饰，不复制。</summary>
        internal string BuildSelectionText(bool includeHeader)
        {
            var rows = new List<int>();
            var cols = new List<DataGridColumn>();
            int minR = int.MaxValue, maxR = int.MinValue, minC = int.MaxValue, maxC = int.MinValue;
            if (SelectedCells != null && SelectedCells.Count > 0)
            {
                foreach (var ci in SelectedCells)
                {
                    if (ci.Column == null || ci.Item == null) continue;
                    int r = Items.IndexOf(ci.Item);
                    if (r < 0) continue;
                    int c = ci.Column.DisplayIndex;
                    if (r < minR) minR = r;
                    if (r > maxR) maxR = r;
                    if (c < minC) minC = c;
                    if (c > maxC) maxC = c;
                }
                if (minR == int.MaxValue) return null;
                for (int c = minC; c <= maxC; c++)
                {
                    var col = ColumnAtDisplayIndex(c);
                    if (col != null) cols.Add(col);
                }
                for (int r = minR; r <= maxR; r++) rows.Add(r);
            }
            else if (SelectedItems != null && SelectedItems.Count > 0)
            {
                cols.AddRange(Columns.OrderBy(c => c.DisplayIndex));
                for (int r = 0; r < Items.Count; r++)
                    if (SelectedItems.Contains(Items[r])) rows.Add(r);
            }
            else if (CurrentCell.IsValid && CurrentCell.Item != null && CurrentCell.Column != null)
            {
                cols.Add(CurrentCell.Column);
                int r = Items.IndexOf(CurrentCell.Item);
                if (r >= 0) rows.Add(r);
            }
            if (cols.Count == 0 || rows.Count == 0) return null;

            var sb = new StringBuilder();
            if (includeHeader)
                sb.AppendLine(string.Join("\t", cols.Select(c => EscapeText(ColumnName(c)))));
            foreach (int r in rows)
            {
                var rv = Items[r] as DataRowView;
                var cells = new List<string>(cols.Count);
                foreach (var c in cols) cells.Add(EscapeText(CellText(rv, c)));
                sb.AppendLine(string.Join("\t", cells));
            }
            var text = sb.ToString();
            // String.Split 口径的无尾行：末尾行结束符对粘贴无益（编辑器粘贴会多空一行）
            return text.EndsWith("\r\n", StringComparison.Ordinal) ? text.Substring(0, text.Length - 2) : text;
        }

        private DataGridColumn ColumnAtDisplayIndex(int displayIndex)
        {
            return Columns.FirstOrDefault(c => c.DisplayIndex == displayIndex);
        }

        private string ColumnName(DataGridColumn column)
        {
            string name;
            return _names.TryGetValue(column, out name) ? name : "";
        }

        private string CellText(DataRowView rv, DataGridColumn column)
        {
            if (rv == null) return "";
            return CellText(rv.Row, ColumnName(column));
        }

        private static string CellText(DataRow row, string name)
        {
            if (row == null || !row.Table.Columns.Contains(name)) return "";
            var v = row[name];
            return v == null || v is DBNull ? "" : v.ToString();
        }

        /// <summary>单元格转义：含制表/换行/引号才包双引号（内部引号翻倍）——Excel 认这套。</summary>
        internal static string EscapeText(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.IndexOfAny(new[] { '\t', '\r', '\n', '"' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        // ── 右键先选中 ──

        private void OnRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            _ctxColumn = null;
            _ctxKey = null;
            _ctxHasCell = false;
            var cell = FindAncestor<DataGridCell>(source);
            if (cell != null && cell.Column != null)
            {
                var rv = cell.DataContext as DataRowView;
                if (rv != null)
                {
                    _ctxColumn = cell.Column;
                    _ctxKey = CellKey(rv.Row, ColumnName(cell.Column));
                    _ctxHasCell = true;
                }
                // 别用 DataGridCellInfo.Equals：4.8 里它还比网格属主，手工构造的格子信息与
                // DataGrid 内部记录恒不相等（实测 Item/Column 同引用仍 False）
                bool inSelection = false;
                foreach (var ci in SelectedCells)
                {
                    if (ReferenceEquals(ci.Column, cell.Column) && ReferenceEquals(ci.Item, cell.DataContext))
                    {
                        inSelection = true;
                        break;
                    }
                }
                if (!inSelection) SelectLikeLeftClick(cell);
                return;
            }
            var rowHeader = FindAncestor<DataGridRowHeader>(source);
            if (rowHeader != null && rowHeader.DataContext != null && !SelectedItems.Contains(rowHeader.DataContext))
                ClickElement(rowHeader);
        }

        /// <summary>
        /// 编程选中单元格：WPF 没有公开 API（CurrentCell 只挪当前格、不产生选区），
        /// 用一次合成左键按下/抬起走 DataGrid 内置选区（探针实证 SelectedCells=1、current 正确）。
        /// 不改 e.Handled——右击随后的 ContextMenu 打开流程照常。
        /// </summary>
        private static void SelectLikeLeftClick(DataGridCell cell)
        {
            ClickElement(cell);
            cell.Focus();
        }

        private static void ClickElement(UIElement element)
        {
            var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                Source = element,
            };
            element.RaiseEvent(down);
            var up = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                Source = element,
            };
            element.RaiseEvent(up);
        }

        private static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                var t = node as T;
                if (t != null) return t;
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        // ── 列过滤器（Excel 式漏斗：值清单 + 自定义条件） ──

        internal enum FilterOp
        {
            Eq, Ne, Gt, Ge, Lt, Le, Between, Contains, NotContains,
            BeginsWith, EndsWith, IsNull, IsNotNull,
            TopN, AboveAvg, BelowAvg,
            Today, Yesterday, Last7Days, ThisMonth, ThisYear,
        }

        /// <summary>列值形态：决定弹层给哪套算子（结果值都是字符串，按内容推断）。</summary>
        private enum ColumnKind { Number, Date, Text }

        private sealed class FilterCondition
        {
            public FilterOp Op { get; set; }
            public string A { get; set; }
            public string B { get; set; }
            /// <summary>文本算子是否区分大小写（数字/日期比较天然与大小写无关）。</summary>
            public bool MatchCase { get; set; }
            /// <summary>带通配符的文本算子预编译正则（按 op 锚定；每行不再重建）。</summary>
            internal Regex Pattern;

            /// <summary>操作数齐不齐（between 要两值、前 N 项要正整数；无操作数算子恒有效）。</summary>
            public bool IsValid
            {
                get
                {
                    switch (Op)
                    {
                        case FilterOp.IsNull:
                        case FilterOp.IsNotNull:
                        case FilterOp.AboveAvg:
                        case FilterOp.BelowAvg:
                        case FilterOp.Today:
                        case FilterOp.Yesterday:
                        case FilterOp.Last7Days:
                        case FilterOp.ThisMonth:
                        case FilterOp.ThisYear:
                            return true;
                        case FilterOp.TopN:
                            int n;
                            return int.TryParse(A, out n) && n > 0;
                        case FilterOp.Between:
                            return !string.IsNullOrEmpty(A) && !string.IsNullOrEmpty(B);
                        default:
                            return !string.IsNullOrEmpty(A);
                    }
                }
            }
        }

        private sealed class ColumnFilter
        {
            public HashSet<string> Values;      // null=值清单全选（未启用）
            public FilterCondition Condition;   // null=无条件
            public ColumnKind Kind;             // 该列值形态（条件比较用）
            public decimal? Metric;             // 前 N 项阈值 / 平均值阈值
            public bool Active { get { return Values != null || Condition != null; } }
        }

        // 按列类型给算子清单（顺序=弹层列表顺序；数字列保留既有「=、<>、>、>=、<、<=、介于」前七位）
        private static readonly FilterOp[] NumberOps =
        {
            FilterOp.Eq, FilterOp.Ne, FilterOp.Gt, FilterOp.Ge, FilterOp.Lt, FilterOp.Le, FilterOp.Between,
            FilterOp.TopN, FilterOp.AboveAvg, FilterOp.BelowAvg, FilterOp.IsNull, FilterOp.IsNotNull,
        };

        private static readonly FilterOp[] TextOps =
        {
            FilterOp.Eq, FilterOp.Ne, FilterOp.Contains, FilterOp.NotContains,
            FilterOp.BeginsWith, FilterOp.EndsWith, FilterOp.IsNull, FilterOp.IsNotNull,
        };

        private static readonly FilterOp[] DateOps =
        {
            FilterOp.Eq, FilterOp.Ne, FilterOp.Lt, FilterOp.Gt, FilterOp.Between,
            FilterOp.Today, FilterOp.Yesterday, FilterOp.Last7Days, FilterOp.ThisMonth, FilterOp.ThisYear,
            FilterOp.IsNull, FilterOp.IsNotNull,
        };

        private static FilterOp[] OpsOf(ColumnKind kind)
        {
            return kind == ColumnKind.Number ? NumberOps : kind == ColumnKind.Date ? DateOps : TextOps;
        }

        /// <summary>操作符短名（下拉清单/菜单行共用；不再混排英文/符号，避免把操作数输入挤窄）。</summary>
        private static string OpShort(FilterOp op, ColumnKind kind)
        {
            switch (op)
            {
                case FilterOp.Eq: return "等于";
                case FilterOp.Ne: return "不等于";
                case FilterOp.Gt: return kind == ColumnKind.Date ? "晚于" : "大于";
                case FilterOp.Ge: return "大于或等于";
                case FilterOp.Lt: return kind == ColumnKind.Date ? "早于" : "小于";
                case FilterOp.Le: return "小于或等于";
                case FilterOp.Between: return "介于";
                case FilterOp.Contains: return "包含";
                case FilterOp.NotContains: return "不包含";
                case FilterOp.BeginsWith: return "开头是";
                case FilterOp.EndsWith: return "结尾是";
                case FilterOp.IsNull: return "为空";
                case FilterOp.IsNotNull: return "不为空";
                case FilterOp.TopN: return "前 N 项";
                case FilterOp.AboveAvg: return "大于平均值";
                case FilterOp.BelowAvg: return "小于平均值";
                case FilterOp.Today: return "今天";
                case FilterOp.Yesterday: return "昨天";
                case FilterOp.Last7Days: return "最近 7 天";
                case FilterOp.ThisMonth: return "本月";
                default: return "今年";
            }
        }

        private static bool OpNeedsA(FilterOp op)
        {
            switch (op)
            {
                case FilterOp.IsNull:
                case FilterOp.IsNotNull:
                case FilterOp.AboveAvg:
                case FilterOp.BelowAvg:
                case FilterOp.Today:
                case FilterOp.Yesterday:
                case FilterOp.Last7Days:
                case FilterOp.ThisMonth:
                case FilterOp.ThisYear:
                    return false;
                default:
                    return true;
            }
        }

        /// <summary>操作符分组标题（下拉清单按组插小标题；_popupOps 顺序即组内顺序，相邻同组连续）。</summary>
        private static string OpGroup(FilterOp op)
        {
            switch (op)
            {
                case FilterOp.Contains:
                case FilterOp.NotContains:
                case FilterOp.BeginsWith:
                case FilterOp.EndsWith:
                    return "文本匹配";
                case FilterOp.TopN:
                case FilterOp.AboveAvg:
                case FilterOp.BelowAvg:
                    return "统计";
                case FilterOp.Today:
                case FilterOp.Yesterday:
                case FilterOp.Last7Days:
                case FilterOp.ThisMonth:
                case FilterOp.ThisYear:
                    return "常用日期";
                case FilterOp.IsNull:
                case FilterOp.IsNotNull:
                    return "空值";
                default:
                    return "比较";
            }
        }

        private static bool OpIsText(FilterOp op)
        {
            switch (op)
            {
                case FilterOp.Eq:
                case FilterOp.Ne:
                case FilterOp.Contains:
                case FilterOp.NotContains:
                case FilterOp.BeginsWith:
                case FilterOp.EndsWith:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Excel 式筛选菜单标题：按该列现值推断「数字筛选 / 日期筛选 / 文本筛选」
        /// （结果值一律字符串，只能看内容；空值不参与类型判断）。</summary>
        private static string MenuLabelOf(ColumnKind kind)
        {
            return kind == ColumnKind.Number ? "数字筛选" : kind == ColumnKind.Date ? "日期筛选" : "文本筛选";
        }

        private static ColumnKind KindOfValues(List<string> keys)
        {
            bool any = false, allNumber = true, allDate = true;
            foreach (var v in keys)
            {
                if (v.Length == 0 || v == NullKey) continue;
                any = true;
                decimal n;
                if (!decimal.TryParse(v, NumberStyles.Any, CultureInfo.CurrentCulture, out n)) allNumber = false;
                DateTime d;
                if (!DateTime.TryParse(v, CultureInfo.CurrentCulture, DateTimeStyles.None, out d)) allDate = false;
            }
            if (!any) return ColumnKind.Text;
            if (allNumber) return ColumnKind.Number;
            if (allDate) return ColumnKind.Date;
            return ColumnKind.Text;
        }

        /// <summary>条件摘要（表头提示/状态条 chip 用）。</summary>
        private static string ConditionSummary(FilterCondition c)
        {
            string a = Shorten(c.A);
            switch (c.Op)
            {
                case FilterOp.Eq: return "= " + a;
                case FilterOp.Ne: return "<> " + a;
                case FilterOp.Gt: return "> " + a;
                case FilterOp.Ge: return ">= " + a;
                case FilterOp.Lt: return "< " + a;
                case FilterOp.Le: return "<= " + a;
                case FilterOp.Between: return a + " ~ " + Shorten(c.B);
                case FilterOp.Contains: return "包含 " + a;
                case FilterOp.NotContains: return "不包含 " + a;
                case FilterOp.BeginsWith: return "开头 " + a;
                case FilterOp.EndsWith: return "结尾 " + a;
                case FilterOp.IsNull: return "为空";
                case FilterOp.IsNotNull: return "不为空";
                case FilterOp.TopN: return "前 " + a + " 项";
                case FilterOp.AboveAvg: return "大于平均值";
                case FilterOp.BelowAvg: return "小于平均值";
                case FilterOp.Today: return "今天";
                case FilterOp.Yesterday: return "昨天";
                case FilterOp.Last7Days: return "最近 7 天";
                case FilterOp.ThisMonth: return "本月";
                default: return "今年";
            }
        }

        private static string Shorten(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= 14 ? s : s.Substring(0, 13) + "…";
        }

        private bool RowMatches(object item)
        {
            var rv = item as DataRowView;
            if (rv == null) return true;
            if (_quickTerms.Length > 0 && !QuickMatches(rv.Row)) return false;
            if (_filters.Count == 0) return true;
            foreach (var kv in _filters)
            {
                var f = kv.Value;
                var key = CellKey(rv.Row, kv.Key);
                if (f.Values != null && !f.Values.Contains(key)) return false;
                if (f.Condition != null && !MatchesCondition(key, f.Condition, f.Kind, f.Metric)) return false;
            }
            return true;
        }

        /// <summary>快速筛选：每个词都要在某一列里出现（不区分大小写），词间 AND。</summary>
        private bool QuickMatches(DataRow row)
        {
            foreach (var term in _quickTerms)
            {
                bool hit = false;
                foreach (DataColumn col in _table.Columns)
                {
                    var v = row[col];
                    if (v == null || v is DBNull) continue;
                    if (v.ToString().IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        hit = true;
                        break;
                    }
                }
                if (!hit) return false;
            }
            return true;
        }

        /// <summary>单元格文本 vs 操作数：数字优先、其次日期、最后不区分大小写文本。
        /// 类型对不上（数字条件遇到 "abc" 格）返回 null=不可比。</summary>
        internal static int? CompareCell(string text, string operand)
        {
            decimal cellNumber, opNumber;
            if (decimal.TryParse(operand, NumberStyles.Any, CultureInfo.CurrentCulture, out opNumber))
                return decimal.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out cellNumber)
                    ? cellNumber.CompareTo(opNumber)
                    : (int?)null;
            DateTime cellTime, opTime;
            if (DateTime.TryParse(operand, CultureInfo.CurrentCulture, DateTimeStyles.None, out opTime))
                return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out cellTime)
                    ? cellTime.CompareTo(opTime)
                    : (int?)null;
            return string.Compare(text, operand, StringComparison.OrdinalIgnoreCase);
        }

        private enum TextWhere { Any, Start, End }

        private static bool HasWildcard(string s)
        {
            return s != null && s.IndexOfAny(new[] { '*', '?', '%' }) >= 0;
        }

        /// <summary>文本命中：有通配符走预编译正则（按算子锚定），否则走序号比较（大小写开关）。
        /// 通配符口径 = * 或 % 任意串、? 单字符（不把 _ 当通配符——SQL 标识符里太常见）。</summary>
        private static bool TextHit(string text, string operand, FilterCondition c, TextWhere where)
        {
            if (c.Pattern != null) return c.Pattern.IsMatch(text);
            var cmp = c.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            switch (where)
            {
                case TextWhere.Start: return text.StartsWith(operand, cmp);
                case TextWhere.End: return text.EndsWith(operand, cmp);
                default: return text.IndexOf(operand, cmp) >= 0;
            }
        }

        private static bool TextEquals(string text, string operand, bool matchCase)
        {
            return text.Equals(operand, matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }

        private static void PreparePattern(FilterCondition c)
        {
            c.Pattern = null;
            if (c == null || !OpIsText(c.Op) || !HasWildcard(c.A)) return;
            var body = Regex.Escape(c.A).Replace("\\*", ".*").Replace("\\?", ".").Replace("%", ".*");
            string pattern;
            switch (c.Op)
            {
                case FilterOp.Contains:
                case FilterOp.NotContains:
                    pattern = body;
                    break;
                case FilterOp.BeginsWith:
                    pattern = "^" + body;
                    break;
                case FilterOp.EndsWith:
                    pattern = body + "$";
                    break;
                default:
                    pattern = "^" + body + "$";
                    break;
            }
            var options = RegexOptions.CultureInvariant | RegexOptions.Singleline;
            if (!c.MatchCase) options |= RegexOptions.IgnoreCase;
            c.Pattern = new Regex(pattern, options);
        }

        private static bool TryDecimal(string text, out decimal value)
        {
            return decimal.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out value);
        }

        private static bool DateHit(string text, Func<DateTime, bool> pred)
        {
            DateTime d;
            return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out d) && pred(d);
        }

        /// <summary>单元格键（NULL 用 NullKey 与空串区分）vs 条件。
        /// 除「为空」外 NULL 一律不命中；文本算子按大小写/通配符；数字/日期按数值口径。</summary>
        private static bool MatchesCondition(string key, FilterCondition c, ColumnKind kind, decimal? metric)
        {
            bool isNull = key == NullKey;
            switch (c.Op)
            {
                case FilterOp.IsNull: return isNull;
                case FilterOp.IsNotNull: return !isNull;
            }
            if (isNull) return false;
            string text = key;
            switch (c.Op)
            {
                case FilterOp.Contains: return TextHit(text, c.A, c, TextWhere.Any);
                case FilterOp.NotContains: return !TextHit(text, c.A, c, TextWhere.Any);
                case FilterOp.BeginsWith: return TextHit(text, c.A, c, TextWhere.Start);
                case FilterOp.EndsWith: return TextHit(text, c.A, c, TextWhere.End);
                case FilterOp.TopN:
                case FilterOp.AboveAvg:
                case FilterOp.BelowAvg:
                {
                    decimal d;
                    if (!metric.HasValue || !TryDecimal(text, out d)) return false;
                    if (c.Op == FilterOp.TopN) return d >= metric.Value;
                    if (c.Op == FilterOp.AboveAvg) return d > metric.Value;
                    return d < metric.Value;
                }
                case FilterOp.Today:
                {
                    var today = DateTime.Today;
                    return DateHit(text, d => d.Date == today);
                }
                case FilterOp.Yesterday:
                {
                    var day = DateTime.Today.AddDays(-1);
                    return DateHit(text, d => d.Date == day);
                }
                case FilterOp.Last7Days:
                {
                    var today = DateTime.Today;
                    var from = today.AddDays(-6);
                    return DateHit(text, d => d.Date >= from && d.Date <= today);
                }
                case FilterOp.ThisMonth:
                {
                    var today = DateTime.Today;
                    return DateHit(text, d => d.Year == today.Year && d.Month == today.Month);
                }
                case FilterOp.ThisYear:
                {
                    var today = DateTime.Today;
                    return DateHit(text, d => d.Year == today.Year);
                }
            }
            // 文本列的等/不等走字符串（尊重区分大小写与通配符）；数字/日期列仍按数值口径
            if (kind == ColumnKind.Text && (c.Op == FilterOp.Eq || c.Op == FilterOp.Ne))
            {
                bool eq = c.Pattern != null ? c.Pattern.IsMatch(text) : TextEquals(text, c.A, c.MatchCase);
                return c.Op == FilterOp.Eq ? eq : !eq;
            }
            if (c.Op == FilterOp.Between)
            {
                int? lo = CompareCell(text, c.A);
                int? hi = CompareCell(text, c.B);
                return lo.HasValue && hi.HasValue && lo.Value >= 0 && hi.Value <= 0;
            }
            int? cmp = CompareCell(text, c.A);
            // 不可比 = 不相等（数字条件里混进的文本格）；大于/小于类一律不命中
            if (!cmp.HasValue) return c.Op == FilterOp.Ne;
            switch (c.Op)
            {
                case FilterOp.Eq: return cmp.Value == 0;
                case FilterOp.Ne: return cmp.Value != 0;
                case FilterOp.Gt: return cmp.Value > 0;
                case FilterOp.Ge: return cmp.Value >= 0;
                case FilterOp.Lt: return cmp.Value < 0;
                case FilterOp.Le: return cmp.Value <= 0;
            }
            return true;
        }

        /// <summary>前 N 项/平均值阈值：按整列数值（全量行，不受其它筛选影响）现算一次。</summary>
        private decimal? ComputeMetric(FilterCondition c, string name)
        {
            if (c == null) return null;
            if (c.Op != FilterOp.TopN && c.Op != FilterOp.AboveAvg && c.Op != FilterOp.BelowAvg) return null;
            var nums = new List<decimal>();
            foreach (DataRow r in _table.Rows)
            {
                var key = CellKey(r, name);
                decimal d;
                if (key != NullKey && TryDecimal(key, out d)) nums.Add(d);
            }
            if (nums.Count == 0) return null;
            if (c.Op == FilterOp.AboveAvg || c.Op == FilterOp.BelowAvg)
                return nums.Sum() / nums.Count;
            int n;
            if (!int.TryParse(c.A, out n) || n <= 0) return null;
            nums.Sort();
            int k = Math.Min(n, nums.Count);
            return nums[nums.Count - k];   // 第 n 大（升序列表从尾部数）
        }

        private static string CellKey(DataRow row, string name)
        {
            if (row == null || !row.Table.Columns.Contains(name)) return "";
            var v = row[name];
            return v == null || v is DBNull ? NullKey : v.ToString();
        }

        internal static bool IsNullKey(string key) { return key == NullKey; }

        internal static string KeyLabel(string key)
        {
            return key == NullKey ? "(NULL)" : key.Length == 0 ? "(空字符串)" : key;
        }

        private List<string> DistinctValues(string name)
        {
            List<string> list;
            if (_distinctCache.TryGetValue(name, out list)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            list = new List<string>();
            foreach (DataRow r in _table.Rows)
            {
                var v = CellKey(r, name);
                if (seen.Add(v)) list.Add(v);
            }
            var kind = KindOfValues(list);
            list.Sort((a, b) => CompareValueKeys(kind, a, b));
            _kindCache[name] = kind;
            _distinctCache[name] = list;
            return list;
        }

        /// <summary>值清单顺序：NULL 最前、空串其次；数字列按数值、日期列按时间，其余不区分大小写升序。</summary>
        private static int CompareValueKeys(ColumnKind kind, string a, string b)
        {
            bool na = a == NullKey, nb = b == NullKey;
            if (na || nb) return na && nb ? 0 : (na ? -1 : 1);
            if (a.Length == 0 || b.Length == 0)
                return a.Length == 0 && b.Length == 0 ? 0 : (a.Length == 0 ? -1 : 1);
            if (kind == ColumnKind.Number)
            {
                decimal x, y;
                if (decimal.TryParse(a, NumberStyles.Any, CultureInfo.CurrentCulture, out x)
                    && decimal.TryParse(b, NumberStyles.Any, CultureInfo.CurrentCulture, out y))
                    return x == y ? StringComparer.OrdinalIgnoreCase.Compare(a, b) : x.CompareTo(y);
            }
            else if (kind == ColumnKind.Date)
            {
                DateTime x, y;
                if (DateTime.TryParse(a, CultureInfo.CurrentCulture, DateTimeStyles.None, out x)
                    && DateTime.TryParse(b, CultureInfo.CurrentCulture, DateTimeStyles.None, out y))
                    return x == y ? StringComparer.OrdinalIgnoreCase.Compare(a, b) : x.CompareTo(y);
            }
            return StringComparer.OrdinalIgnoreCase.Compare(a, b);
        }

        private Dictionary<string, int> ValueCounts(string name)
        {
            Dictionary<string, int> map;
            if (_countCache.TryGetValue(name, out map)) return map;
            map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (DataRow r in _table.Rows)
            {
                var k = CellKey(r, name);
                int n;
                map.TryGetValue(k, out n);
                map[k] = n + 1;
            }
            _countCache[name] = map;
            return map;
        }

        private ColumnKind KindOf(string name)
        {
            ColumnKind kind;
            if (_kindCache.TryGetValue(name, out kind)) return kind;
            kind = KindOfValues(DistinctValues(name));
            _kindCache[name] = kind;
            return kind;
        }

        private ColumnFilter LiveFilter(string name)
        {
            ColumnFilter f;
            if (!_filters.TryGetValue(name, out f))
            {
                f = new ColumnFilter();
                _filters[name] = f;
            }
            return f;
        }

        private void ApplyColumnFilter(string name, ICollection<string> checkedValues)
        {
            var chosen = new HashSet<string>(checkedValues, StringComparer.OrdinalIgnoreCase);
            bool all = DistinctValues(name).All(v => chosen.Contains(v));
            var f = LiveFilter(name);
            f.Values = all ? null : chosen;
            f.Kind = KindOf(name);
            if (!f.Active) _filters.Remove(name);
            ApplyFilters();
        }

        private void ApplyColumnCondition(string name, FilterCondition condition)
        {
            var f = LiveFilter(name);
            f.Condition = condition != null && condition.IsValid ? condition : null;
            if (f.Condition != null)
            {
                f.Kind = KindOf(name);
                PreparePattern(f.Condition);
                f.Metric = ComputeMetric(f.Condition, name);
            }
            else
            {
                f.Metric = null;
            }
            if (!f.Active) _filters.Remove(name);
            ApplyFilters();
        }

        private void ApplyFilters()
        {
            UnselectAllCells();
            UnselectAll();
            _view.Refresh();
            foreach (var h in _headers)
                h.Funnel.Stroke = IsFiltered(h.Column) ? WpfSettings.AccentBrush : WpfSettings.TextTertiary;
            UpdateHeaderActions();
            var changed = FilterStateChanged;
            if (changed != null) changed();
        }

        // ── 筛选总控（状态条/快捷键共用） ──

        internal bool HasActiveFilters
        {
            get { return _quickTerms.Length > 0 || _filters.Values.Any(f => f.Active); }
        }

        internal string QuickFilterText { get { return _quickText; } }

        internal int TotalRows { get { return _table.Rows.Count; } }

        internal void AttachFrame(SqlResultFrame frame) { _frame = frame; }

        /// <summary>快速筛选：200ms 去抖后走同一条视图刷新；immediate=回车/清除/探针。</summary>
        internal void SetQuickFilter(string text, bool immediate)
        {
            text = text ?? "";
            bool same = string.Equals(text, _quickText, StringComparison.Ordinal);
            _quickText = text;
            if (immediate)
            {
                StopQuickTimer();
                _quickTerms = SplitTerms(text);
                ApplyFilters();
                return;
            }
            if (same) return;
            if (_quickTimer == null)
            {
                _quickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _quickTimer.Tick += (s, e) => { StopQuickTimer(); _quickTerms = SplitTerms(_quickText); ApplyFilters(); };
            }
            _quickTimer.Stop();
            _quickTimer.Start();
        }

        private static string[] SplitTerms(string text)
        {
            return (text ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private void StopQuickTimer()
        {
            if (_quickTimer != null) _quickTimer.Stop();
        }

        internal void ClearColumnFilter(DataGridColumn column)
        {
            if (column == null) return;
            var name = ColumnName(column);
            if (ReferenceEquals(_popupColumn, column)) CloseFilterPopup();
            if (_filters.Remove(name)) ApplyFilters();
        }

        internal void ClearAllFilters()
        {
            CloseFilterPopup();
            StopQuickTimer();
            bool any = _filters.Count > 0 || _quickText.Length > 0;
            _filters.Clear();
            _quickText = "";
            _quickTerms = new string[0];
            if (any) ApplyFilters();
        }

        internal bool IsFilterShortcut(KeyEventArgs e)
        {
            return e.Key == Key.L && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift))
                == (ModifierKeys.Control | ModifierKeys.Shift);
        }

        /// <summary>Ctrl+Shift+L：有筛选则全清，否则把焦点送进快速筛选框。</summary>
        internal void RunFilterShortcut()
        {
            if (HasActiveFilters) ClearAllFilters();
            else if (_frame != null) _frame.FocusQuickBox();
        }

        internal void OnGridPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!IsFilterShortcut(e)) return;
            RunFilterShortcut();
            e.Handled = true;
        }

        internal sealed class FilterChipInfo
        {
            public string Text;
            public Action Clear;
        }

        /// <summary>生效中的列筛选摘要（按列序；状态条 chips 用）。</summary>
        internal List<FilterChipInfo> ActiveFilterChips()
        {
            var list = new List<FilterChipInfo>();
            foreach (var col in Columns.OrderBy(c => c.DisplayIndex))
            {
                var name = ColumnName(col);
                ColumnFilter f;
                if (!_filters.TryGetValue(name, out f) || !f.Active) continue;
                var parts = new List<string>();
                if (f.Values != null) parts.Add(f.Values.Count + " 值");
                if (f.Condition != null) parts.Add(ConditionSummary(f.Condition));
                list.Add(new FilterChipInfo
                {
                    Text = name + ": " + string.Join(" · ", parts),
                    Clear = () => ClearColumnFilter(col),
                });
            }
            return list;
        }

        private void OpenFilterPopup(DataGridColumn column, FrameworkElement anchor)
        {
            CloseFilterPopup();
            var name = ColumnName(column);
            var kind = KindOf(name);
            var distinct = DistinctValues(name);
            var counts = ValueCounts(name);
            ColumnFilter existing;
            _filters.TryGetValue(name, out existing);
            var activeValues = existing == null ? null : existing.Values;
            var activeCondition = existing == null ? null : existing.Condition;

            var items = new List<FilterItem>(distinct.Count);
            foreach (var v in distinct)
            {
                int hits;
                counts.TryGetValue(v, out hits);
                items.Add(new FilterItem
                {
                    Value = v,
                    Label = KeyLabel(v),
                    Count = hits,
                    IsChecked = activeValues == null || activeValues.Contains(v),
                });
            }

            // ── 筛选菜单行（Excel 式：「数字筛选/文本筛选/日期筛选」纯文字行 + 值输入；介于=两值） ──
            _popupKind = kind;
            _popupOps = OpsOf(kind);
            var menuLabel = MenuLabelOf(kind);
            var opText = new TextBlock
            {
                Text = menuLabel,
                FontSize = 12,
                Foreground = WpfSettings.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var opChevron = new Path
            {
                Data = Geometry.Parse(GeoChevronDown),
                Stroke = WpfSettings.TextTertiary,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.None,
                Width = 12,
                Height = 12,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var opInner = new Grid();
            opInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            opInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(opText, 0);
            Grid.SetColumn(opChevron, 1);
            opInner.Children.Add(opText);
            opInner.Children.Add(opChevron);
            // 操作符=规范下拉框（输入框同高同底，取代原来的纯文字行）
            var opBtn = new Border
            {
                Name = "CondOpBtn",
                Background = WpfSettings.InputBg,
                BorderBrush = WpfSettings.InputBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8, 0, 6, 0),
                Margin = new Thickness(0, 0, 4, 0),
                MinWidth = 96,
                MaxWidth = 136,
                Height = 24,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "自定义条件：大于、小于、介于、包含……",
                Child = opInner,
            };
            opBtn.MouseEnter += (s, e) => opBtn.Background = WpfSettings.ListHover;
            opBtn.MouseLeave += (s, e) => opBtn.Background = WpfSettings.InputBg;
            opBtn.PreviewMouseLeftButtonDown += (s, e) => e.Handled = true;
            opBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; TogglePopupOpFlyout(); };

            TextBox valueA, valueB;
            TextBlock hintA, hintB;
            var hostA = BuildConditionValueBox("CondValueA", out valueA, out hintA);
            var hostB = BuildConditionValueBox("CondValueB", out valueB, out hintB);
            hostA.Margin = new Thickness(4, 0, 0, 0);
            var andHost = new Border
            {
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "和",
                    FontSize = 12,
                    Foreground = WpfSettings.TextTertiary,
                    Margin = new Thickness(5, 0, 5, 0),
                },
            };
            // 预设算子（今天/为空/大于平均值…）不需要操作数：行内给一句灰提示，不留空位像坏掉
            var noValueHint = new TextBlock
            {
                Text = "无需输入值",
                FontSize = 12,
                Foreground = WpfSettings.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0),
                Visibility = Visibility.Collapsed,
            };
            var condGrid = new Grid();
            condGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            condGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            condGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            condGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(opBtn, 0);
            Grid.SetColumn(hostA, 1);
            Grid.SetColumn(andHost, 2);
            Grid.SetColumn(hostB, 3);
            Grid.SetColumn(noValueHint, 1);
            Grid.SetColumnSpan(noValueHint, 3);
            condGrid.Children.Add(opBtn);
            condGrid.Children.Add(hostA);
            condGrid.Children.Add(andHost);
            condGrid.Children.Add(hostB);
            condGrid.Children.Add(noValueHint);
            var condHost = new Border { Padding = new Thickness(8, 5, 8, 6), Child = condGrid };

            // 操作符下拉：Excel 子菜单口径——组标题 + 短中文名 + 当前项勾选，不再混排英文/符号，
            // 也不再把「无（清除条件）」塞进清单（清条件走页脚「清除筛选」）。
            // 手风琴式展开在弹层内（不用嵌套 Popup/ComboBox——弹层 StaysOpen=false
            // 会把子 Popup 里的点击当外点关掉整个弹层）
            var opPanel = new StackPanel { Margin = new Thickness(0, 3, 0, 3) };
            var opRows = new List<Border>(_popupOps.Length);
            var opLabels = new List<string>(_popupOps.Length);
            var opGroups = new List<string>();
            string lastGroup = null;
            foreach (var op in _popupOps)
            {
                var group = OpGroup(op);
                if (group != lastGroup)
                {
                    opGroups.Add(group);
                    opPanel.Children.Add(new TextBlock
                    {
                        Text = group,
                        FontSize = 11,
                        Foreground = WpfSettings.TextTertiary,
                        Margin = new Thickness(10, opRows.Count == 0 ? 2 : 9, 10, 2),
                        IsHitTestVisible = false,
                    });
                    lastGroup = group;
                }
                bool current = activeCondition != null && activeCondition.Op == op;
                var check = new Path
                {
                    Data = Geometry.Parse(GeoCheck),
                    Stroke = WpfSettings.AccentBrush,
                    StrokeThickness = 1.4,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Stretch = Stretch.None,
                    Width = 12,
                    Height = 12,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = current ? Visibility.Visible : Visibility.Hidden,
                    SnapsToDevicePixels = true,
                };
                var label = new TextBlock
                {
                    Text = OpShort(op, kind),
                    FontSize = 12,
                    Foreground = current ? WpfSettings.AccentBrush : WpfSettings.TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(17) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(check, 0);
                Grid.SetColumn(label, 1);
                rowGrid.Children.Add(check);
                rowGrid.Children.Add(label);
                var row = new Border
                {
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(5, 5, 8, 5),
                    Margin = new Thickness(4, 0, 4, 0),
                    Cursor = Cursors.Hand,
                    Child = rowGrid,
                    Tag = op,
                };
                row.MouseEnter += (s, e) => row.Background = WpfSettings.ListHover;
                row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;
                row.PreviewMouseLeftButtonDown += (s, e) => e.Handled = true;
                row.MouseLeftButtonUp += (s, e) => { e.Handled = true; ChoosePopupOperator(true, (FilterOp)row.Tag); };
                opPanel.Children.Add(row);
                opRows.Add(row);
                opLabels.Add(label.Text);
            }
            var opScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 308,
                Content = opPanel,
            };
            SqlSubtleScrollBar.InstallVertical(opScroll);
            var opFlyout = new Border
            {
                Name = "CondOpFlyout",
                Visibility = Visibility.Collapsed,
                Background = WpfSettings.CardBg,
                BorderBrush = WpfSettings.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(4, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Child = opScroll,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 10,
                    ShadowDepth = 2,
                    Direction = 270,
                    Opacity = 0.16,
                },
            };

            var search = new TextBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = WpfSettings.TextPrimary,
                FontSize = 12,
                Padding = new Thickness(5, 7, 10, 7),
            };
            var hint = new TextBlock
            {
                Text = "搜索值…",
                Foreground = WpfSettings.TextTertiary,
                FontSize = 12,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            var magnifier = new Path
            {
                Data = Geometry.Parse(GeoSearch),
                Stroke = WpfSettings.TextTertiary,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.None,
                Width = 12,
                Height = 12,
                Margin = new Thickness(9, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
            };
            var searchInput = new Grid();
            searchInput.Children.Add(search);
            searchInput.Children.Add(hint);
            var searchGrid = new Grid();
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(magnifier, 0);
            Grid.SetColumn(searchInput, 1);
            searchGrid.Children.Add(magnifier);
            searchGrid.Children.Add(searchInput);
            var searchHost = new Border
            {
                Background = WpfSettings.CardBg,
                BorderBrush = WpfSettings.Divider,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = searchGrid,
            };

            // 文本条件附加项：区分大小写 + 通配符提示（只在文本列的文本算子上出现）
            var matchCase = new CheckBox
            {
                Name = "CondMatchCase",
                Content = "区分大小写",
                Style = BuildFilterCheckStyle(),
                Margin = new Thickness(9, 1, 6, 1),
                IsChecked = activeCondition != null && activeCondition.MatchCase,
            };
            var wildcardHint = new TextBlock
            {
                Text = "通配符 * ? %",
                FontSize = 11,
                Foreground = WpfSettings.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 10, 0),
                ToolTip = "文本条件支持通配符：* 或 % 匹配任意串，? 匹配单个字符（_ 按字面量）。例：A* 以 A 开头；*x* 含 x",
            };
            var textHintGrid = new Grid();
            textHintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            textHintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(matchCase, 0);
            Grid.SetColumn(wildcardHint, 1);
            textHintGrid.Children.Add(matchCase);
            textHintGrid.Children.Add(wildcardHint);
            var textHintHost = new Border
            {
                Name = "CondTextHint",
                Visibility = Visibility.Collapsed,
                Padding = new Thickness(0, 1, 0, 3),
                BorderBrush = WpfSettings.Divider,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = textHintGrid,
            };

            var list = new ListBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                MaxHeight = 260,
                MinHeight = 40,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Focusable = false,
                Style = BuildFilterListStyle(),
                ItemTemplate = BuildFilterItemTemplate(),
                ItemContainerStyle = BuildFilterItemContainerStyle(),
            };
            SqlSubtleScrollBar.InstallVertical(list);

            // (全选) 固定行（Excel 式：搜索框下、值清单上方，勾/取消整列值）
            var allCheck = new CheckBox
            {
                Content = "(全选)",
                Style = BuildFilterCheckStyle(),
                IsChecked = items.All(i => i.IsChecked),
            };
            var allHost = new Border
            {
                Padding = new Thickness(0, 3, 0, 3),
                BorderBrush = WpfSettings.Divider,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = allCheck,
            };

            var count = new TextBlock
            {
                FontSize = 11,
                Foreground = WpfSettings.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 2, 0),
            };
            var clearBtn = MakeLinkButton("清除筛选");
            var footerGrid = new Grid { Margin = new Thickness(6, 3, 8, 3) };
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(clearBtn, 0);
            Grid.SetColumn(count, 2);
            footerGrid.Children.Add(clearBtn);
            footerGrid.Children.Add(count);
            var footer = new Border
            {
                BorderBrush = WpfSettings.Divider,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = footerGrid,
            };

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                      // 0 筛选菜单+操作数
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                      // 1 文本条件附加项
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                      // 2 搜索
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                      // 3 (全选)
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 4 值清单
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                      // 5 页脚
            Grid.SetRow(condHost, 0); root.Children.Add(condHost);
            Grid.SetRow(textHintHost, 1); root.Children.Add(textHintHost);
            Grid.SetRow(searchHost, 2); root.Children.Add(searchHost);
            Grid.SetRow(allHost, 3); root.Children.Add(allHost);
            Grid.SetRow(list, 4); root.Children.Add(list);
            Grid.SetRow(footer, 5); root.Children.Add(footer);
            // 操作符列表铺在条件区以下各行上（菜单行正下方浮出）：弹层总高不额外膨胀
            Grid.SetRow(opFlyout, 1);
            Grid.SetRowSpan(opFlyout, 4);
            root.Children.Add(opFlyout);
            var shell = new Border
            {
                Background = WpfSettings.CardBg,
                BorderBrush = WpfSettings.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                MinWidth = 300,
                MaxWidth = 360,
                Focusable = true,   // 条件模式无搜索框时承接键盘焦点（Esc 关弹层）
                ClipToBounds = true,   // 被窗口底边压矮时值清单滚动，不能画到圆角边框外
                Child = root,
            };

            List<FilterItem> ShownItems() { return list.Items.OfType<FilterItem>().ToList(); }

            void ApplyFromValues()
            {
                if (_filterBulk) return;
                ApplyColumnFilter(name, items.Where(i => i.IsChecked).Select(i => i.Value).ToList());
                var shown = ShownItems();
                allCheck.IsChecked = (shown.Count == 0 ? items : shown).All(i => i.IsChecked);
                UpdateFilterFooter();
            }
            void ApplyAllCheck()
            {
                // Excel 口径：搜索过滤后 (全选) 只作用于当前可见的值
                var shown = ShownItems();
                bool target = allCheck.IsChecked == true;
                _filterBulk = true;
                foreach (var it in shown.Count == 0 ? items : shown) it.IsChecked = target;
                _filterBulk = false;
                ApplyFromValues();
            }
            void RebuildList()
            {
                var text = search.Text ?? "";
                hint.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                var shown = text.Length == 0
                    ? items
                    : items.Where(i => i.Label.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                list.ItemsSource = shown;
                var vis = ShownItems();
                allCheck.IsChecked = (vis.Count == 0 ? items : vis).All(i => i.IsChecked);
            }

            // 弹层字段先落位：条件区实时联动与探针都按真实控件走
            _popupColumn = column;
            _popupOpBtn = opBtn;
            _popupOpText = opText;
            _popupOpFlyout = opFlyout;
            _popupOpRows = opRows;
            _popupOpLabels = opLabels;
            _popupOpGroups = opGroups;
            _popupNoValueHint = noValueHint;
            _popupValueAHost = hostA;
            _popupValueBHost = hostB;
            _popupValueA = valueA;
            _popupValueB = valueB;
            _popupValueAHint = hintA;
            _popupValueBHint = hintB;
            _popupAndMark = andHost;
            _popupCount = count;
            _popupAllCheck = allCheck;
            _popupAllHost = allHost;
            _popupAllCheckAction = ApplyAllCheck;
            _popupValueList = list;
            _popupSearchHost = searchHost;
            _popupMenuLabel = menuLabel;
            _popupTextHintHost = textHintHost;
            _popupMatchCase = matchCase;
            _popupHasOp = activeCondition != null;
            if (activeCondition != null)
            {
                _popupOp = activeCondition.Op;
                valueA.Text = activeCondition.A ?? "";
                valueB.Text = activeCondition.B ?? "";
            }
            _filterItems = items;
            UpdatePopupCondVisuals();

            foreach (var it in items)
                it.PropertyChanged += (s, e) => { if (e.PropertyName == "IsChecked") ApplyFromValues(); };
            valueA.TextChanged += (s, e) => ApplyPopupCondition();
            valueB.TextChanged += (s, e) => ApplyPopupCondition();
            matchCase.Click += (s, e) => { if (_popupHasOp) ApplyPopupCondition(); };
            foreach (var tb in new[] { valueA, valueB })
            {
                tb.PreviewKeyDown += (s, e) =>
                {
                    if (e.Key == Key.Escape) { CloseFilterPopup(); e.Handled = true; }
                    else if (e.Key == Key.Enter) { CloseFilterPopup(); e.Handled = true; }
                };
            }
            search.TextChanged += (s, e) => RebuildList();
            search.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { CloseFilterPopup(); e.Handled = true; }
                else if (e.Key == Key.Enter) { CloseFilterPopup(); e.Handled = true; }
            };
            shell.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                if (_popupOpFlyout != null && _popupOpFlyout.Visibility == Visibility.Visible)
                    CloseOpFlyout();
                else
                    CloseFilterPopup();
                e.Handled = true;
            };
            // 点条件区以外收起操作符列表（按钮自身的开合由它的 Up 处理，避免刚收起又弹开）
            shell.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (_popupOpFlyout == null || _popupOpFlyout.Visibility != Visibility.Visible) return;
                var src = e.OriginalSource as DependencyObject;
                if (IsInsideVisual(src, _popupOpFlyout) || IsInsideVisual(src, _popupOpBtn)) return;
                CloseOpFlyout();
            };
            allCheck.Click += (s, e) => ApplyAllCheck();
            Action clearAll = () =>
            {
                _filterBulk = true;
                foreach (var it in items) it.IsChecked = true;
                _filterBulk = false;
                _popupHasOp = false;
                valueA.Text = "";
                valueB.Text = "";
                matchCase.IsChecked = false;
                _filters.Remove(name);
                allCheck.IsChecked = true;
                UpdatePopupCondVisuals();
                ApplyFilters();
                UpdateFilterFooter();
            };
            clearBtn.MouseLeftButtonUp += (s, e) => clearAll();
            _popupClearAll = clearAll;
            // 条件模式下搜索框收起：焦点落到值输入框（预设算子则落到壳），保证 Esc 仍能关弹层
            search.Loaded += (s, e) =>
            {
                if (searchHost.Visibility == Visibility.Visible) search.Focus();
                else if (hostA.Visibility == Visibility.Visible) valueA.Focus();
                else shell.Focus();
            };
            RebuildList();
            UpdateFilterFooter();

            var layer = AdornerLayer.GetAdornerLayer(this);
            if (layer == null)   // 没挂进窗口可视树（无装饰层）就不浮出
            {
                ClearPopupState();
                return;
            }
            _filterLayer = layer;
            _filterPopupShell = shell;
            _filterAdorner = new FilterPopupAdorner(this, anchor, shell);
            layer.Add(_filterAdorner);
            AttachPopupWindowHooks();
            UpdateHeaderActions();
        }

        /// <summary>外点关闭（替代 Popup.StaysOpen=false）：窗口内点壳外任意处、窗口失活都收起。</summary>
        private void AttachPopupWindowHooks()
        {
            var win = Window.GetWindow(this);
            if (win == null) return;
            _popupWindow = win;
            win.PreviewMouseDown += OnPopupWindowPreviewMouseDown;
            win.Deactivated += OnPopupWindowDeactivated;
        }

        private void DetachPopupWindowHooks()
        {
            if (_popupWindow == null) return;
            _popupWindow.PreviewMouseDown -= OnPopupWindowPreviewMouseDown;
            _popupWindow.Deactivated -= OnPopupWindowDeactivated;
            _popupWindow = null;
        }

        private void OnPopupWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_filterPopupShell == null) return;
            var src = e.OriginalSource as DependencyObject;
            if (src != null && IsInsideVisual(src, _filterPopupShell)) return;
            CloseFilterPopup();
        }

        private void OnPopupWindowDeactivated(object sender, EventArgs e) { CloseFilterPopup(); }

        /// <summary>筛选弹层浮层：右缘对齐锚点（漏斗），优先落在锚点下方（与旧 Popup 观感一致，
        /// 不挡上方的编辑器），下方实在放不下才翻到上方，整体夹在窗口内容区内。</summary>
        private sealed class FilterPopupAdorner : Adorner
        {
            // 菜单+搜索+(全选)+几个值+页脚的底线：再矮也让浮层溢出（值清单不能整个消失）
            private const double MinHeight = 200;

            private readonly FrameworkElement _anchor;
            private readonly FrameworkElement _shell;
            private readonly VisualCollection _children;

            internal FilterPopupAdorner(UIElement adornedElement, FrameworkElement anchor, FrameworkElement shell)
                : base(adornedElement)
            {
                _anchor = anchor;
                _shell = shell;
                _children = new VisualCollection(this) { shell };
            }

            protected override int VisualChildrenCount { get { return 1; } }

            protected override Visual GetVisualChild(int index) { return _children[index]; }

            protected override Size MeasureOverride(Size constraint)
            {
                // 收缩必须在测量阶段做：WPF 编排时不会把元素排得比 DesiredSize 矮，
                // 到 Arrange 再压高度只会被忽略（浮层照旧整块伸出窗口），值清单也就没机会滚动
                var place = ComputePlacement(constraint);
                _shell.Measure(new Size(Math.Max(120, place.Bounds.Width - 8), Math.Max(MinHeight, place.Room)));
                return _shell.DesiredSize;
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                var place = ComputePlacement(finalSize);
                var desired = _shell.DesiredSize;
                double width = Math.Min(desired.Width, Math.Max(120, place.Bounds.Width - 8));
                double x = place.Anchor.X + place.AnchorWidth - width + 2;   // 右缘对齐漏斗右缘
                x = Math.Max(place.Bounds.Left + 4, Math.Min(x, place.Bounds.Right - width - 4));
                double y = place.Above ? place.Anchor.Y - desired.Height - 2 : place.Anchor.Y + place.AnchorHeight + 2;
                y = Math.Max(place.Bounds.Top + 4, y);
                _shell.Arrange(new Rect(x, y, width, desired.Height));
                return finalSize;
            }

            /// <summary>可视边界=窗口内容区，换算到装饰元素（网格）坐标系里算：弹层自己的坐标系
            /// 在 ArrangeOverride 里还是层坐标，排完才被挪到装饰元素位置（嵌在窗内别处时会整体偏）。</summary>
            private Rect ContentBounds(Size fallback)
            {
                var adorned = AdornedElement;
                var bounds = new Rect(0, 0, adorned.RenderSize.Width, adorned.RenderSize.Height);
                if (bounds.Width <= 0 || bounds.Height <= 0) bounds = new Rect(0, 0, fallback.Width, fallback.Height);
                var win = Window.GetWindow(this);
                var content = win == null ? null : win.Content as UIElement;
                if (content != null && !ReferenceEquals(content, adorned) && content.IsVisible
                    && content.RenderSize.Width > 0 && IsInsideVisual(adorned, content))
                {
                    var origin = content.TransformToDescendant(adorned).Transform(new Point(0, 0));
                    bounds = new Rect(origin.X, origin.Y, content.RenderSize.Width, content.RenderSize.Height);
                }
                return bounds;
            }

            private sealed class Placement
            {
                internal Rect Bounds;
                internal Point Anchor;
                internal double AnchorWidth;
                internal double AnchorHeight;
                internal bool Above;
                internal double Room;   // 选中那一侧能给的展开高度
            }

            private Placement ComputePlacement(Size fallback)
            {
                var bounds = ContentBounds(fallback);
                // 漏斗钮平时 Collapsed（悬停才显形）→ 沿可视树找最近的已显形祖先（列头内容层），
                // 落点仍是用户点的那一列：右缘贴列头右缘、上沿贴列头下沿
                var anchorEl = _anchor;
                if (anchorEl.ActualWidth <= 0 || anchorEl.ActualHeight <= 0)
                {
                    for (var p = VisualTreeHelper.GetParent(anchorEl); p != null; p = VisualTreeHelper.GetParent(p))
                    {
                        var fe = p as FrameworkElement;
                        if (fe == null || fe.ActualWidth <= 0 || fe.ActualHeight <= 0) continue;
                        anchorEl = fe;
                        break;
                    }
                }
                if (!IsInsideVisual(anchorEl, AdornedElement)) anchorEl = (FrameworkElement)AdornedElement;
                var anchor = anchorEl.TransformToAncestor(AdornedElement).Transform(new Point(0, 0));
                // 落点优先锚点下方：结果区贴在窗口底边时，上方空间虽然富裕，但翻上去会盖住 SQL 编辑器，
                // 和改动前的 Popup 观感相反（2026-10-30 用户实测）；下方让出一截改成值清单滚动
                double belowRoom = bounds.Bottom - 4 - (anchor.Y + anchorEl.ActualHeight + 2);
                double aboveRoom = anchor.Y - 2 - (bounds.Top + 4);
                bool placeAbove = belowRoom < MinHeight && aboveRoom > belowRoom;
                return new Placement
                {
                    Bounds = bounds,
                    Anchor = anchor,
                    AnchorWidth = anchorEl.ActualWidth,
                    AnchorHeight = anchorEl.ActualHeight,
                    Above = placeAbove,
                    Room = placeAbove ? aboveRoom : belowRoom,
                };
            }
        }

        private void CloseFilterPopup()
        {
            if (_filterAdorner == null) return;
            DetachPopupWindowHooks();
            if (_filterLayer != null) _filterLayer.Remove(_filterAdorner);
            _filterAdorner = null;
            _filterLayer = null;
            ClearPopupState();
        }

        /// <summary>弹层状态统一回收（关闭路径都走这里，漏斗随之隐藏）。</summary>
        private void ClearPopupState()
        {
            _filterPopupShell = null;
            _filterItems = null;
            _popupColumn = null;
            _popupOpBtn = null;
            _popupOpText = null;
            _popupOpFlyout = null;
            _popupOpRows = null;
            _popupOpLabels = null;
            _popupOpGroups = null;
            _popupNoValueHint = null;
            _popupValueAHost = null;
            _popupValueBHost = null;
            _popupValueA = null;
            _popupValueB = null;
            _popupValueAHint = null;
            _popupValueBHint = null;
            _popupAndMark = null;
            _popupCount = null;
            _popupAllCheck = null;
            _popupAllHost = null;
            _popupAllCheckAction = null;
            _popupValueList = null;
            _popupSearchHost = null;
            _popupMenuLabel = null;
            _popupTextHintHost = null;
            _popupMatchCase = null;
            _popupOps = null;
            _popupKind = ColumnKind.Text;
            _popupHasOp = false;
            _popupClearAll = null;
            UpdateHeaderActions();
        }

        /// <summary>条件区值输入框：无框 TextBox + 边框宿主 + 占位提示，聚焦描边转强调色。</summary>
        private Border BuildConditionValueBox(string name, out TextBox box, out TextBlock hint)
        {
            var ed = new TextBox
            {
                Name = name,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = WpfSettings.TextPrimary,
                CaretBrush = WpfSettings.TextPrimary,
                FontSize = 12,
                Padding = new Thickness(7, 0, 6, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            var tip = new TextBlock
            {
                Foreground = WpfSettings.TextTertiary,
                FontSize = 12,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            var inner = new Grid();
            inner.Children.Add(ed);
            inner.Children.Add(tip);
            var host = new Border
            {
                BorderBrush = WpfSettings.InputBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Background = WpfSettings.InputBg,
                MinWidth = 52,
                Height = 24,
                VerticalAlignment = VerticalAlignment.Center,
                Child = inner,
            };
            ed.TextChanged += (s, e) => tip.Visibility = ed.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ed.GotKeyboardFocus += (s, e) => host.BorderBrush = WpfSettings.AccentBrush;
            ed.LostKeyboardFocus += (s, e) => host.BorderBrush = WpfSettings.InputBorder;
            box = ed;
            hint = tip;
            return host;
        }

        private void TogglePopupOpFlyout()
        {
            if (_popupOpFlyout == null) return;
            if (_popupOpFlyout.Visibility == Visibility.Visible)
            {
                CloseOpFlyout();
                return;
            }
            _popupOpFlyout.Visibility = Visibility.Visible;
            if (_popupOpBtn != null) _popupOpBtn.Background = WpfSettings.ListHover;
            // 打开即滚到当前算子（清单比面板高，选中项可能在折叠区）；等布局跑完再滚
            int idx = _popupHasOp && _popupOps != null ? Array.IndexOf(_popupOps, _popupOp) : -1;
            if (idx >= 0 && _popupOpRows != null && idx < _popupOpRows.Count)
            {
                var row = _popupOpRows[idx];
                Dispatcher.BeginInvoke(new Action(() => row.BringIntoView()), DispatcherPriority.Loaded);
            }
        }

        private void CloseOpFlyout()
        {
            if (_popupOpFlyout == null) return;
            _popupOpFlyout.Visibility = Visibility.Collapsed;
            if (_popupOpBtn != null) _popupOpBtn.Background = WpfSettings.InputBg;
        }

        private void ChoosePopupOperator(bool hasOp, FilterOp op)
        {
            if (_popupColumn == null) return;
            _popupHasOp = hasOp;
            if (hasOp) _popupOp = op;
            CloseOpFlyout();
            ApplyPopupCondition();
        }

        private void UpdatePopupCondVisuals()
        {
            if (_popupOpText == null) return;
            _popupOpText.Text = _popupHasOp ? OpShort(_popupOp, _popupKind) : (_popupMenuLabel ?? "筛选");
            _popupOpText.Foreground = PopupConditionActive() ? WpfSettings.AccentBrush : WpfSettings.TextPrimary;
            bool between = _popupHasOp && _popupOp == FilterOp.Between;
            bool needsA = _popupHasOp && OpNeedsA(_popupOp);
            _popupValueAHost.Visibility = needsA ? Visibility.Visible : Visibility.Collapsed;
            _popupAndMark.Visibility = between ? Visibility.Visible : Visibility.Collapsed;
            _popupValueBHost.Visibility = between ? Visibility.Visible : Visibility.Collapsed;
            if (_popupNoValueHint != null)
                _popupNoValueHint.Visibility = _popupHasOp && !needsA ? Visibility.Visible : Visibility.Collapsed;
            if (between) _popupValueAHint.Text = "下界";
            else if (_popupHasOp && _popupOp == FilterOp.TopN) _popupValueAHint.Text = "N";
            else if (_popupKind == ColumnKind.Date) _popupValueAHint.Text = "yyyy-MM-dd";
            else if (_popupKind == ColumnKind.Number) _popupValueAHint.Text = "数值";
            else _popupValueAHint.Text = "值";
            _popupValueBHint.Text = "上界";
            _popupValueAHint.Visibility = _popupValueA.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _popupValueBHint.Visibility = _popupValueB.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            // 文本列 + 文本算子才露「区分大小写/通配符」一行（数字/日期条件用不上）
            if (_popupTextHintHost != null)
                _popupTextHintHost.Visibility = _popupHasOp && _popupKind == ColumnKind.Text && OpIsText(_popupOp)
                    ? Visibility.Visible : Visibility.Collapsed;
            UpdatePopupListState();
        }

        /// <summary>选了算子（或条件已生效）→ 搜索/(全选)/值清单整块收起（Excel 自定义筛选面板同款：
        /// 选自定义过滤即只留条件表单，不必等操作数填完；算子撤销/清除筛选后原样恢复）。</summary>
        private void UpdatePopupListState()
        {
            bool off = _popupHasOp || PopupConditionActive();
            var vis = off ? Visibility.Collapsed : Visibility.Visible;
            if (_popupSearchHost != null) _popupSearchHost.Visibility = vis;
            if (_popupAllHost != null) _popupAllHost.Visibility = vis;
            if (_popupValueList != null) _popupValueList.Visibility = vis;
        }

        /// <summary>条件接管：勾选归全选、清掉值通道（两套过滤不叠加）；取消条件后清单原样可用。</summary>
        private void ResetPopupValuesToAll()
        {
            if (_popupColumn == null) return;
            if (_filterItems != null)
            {
                _filterBulk = true;
                foreach (var it in _filterItems) it.IsChecked = true;
                _filterBulk = false;
            }
            if (_popupAllCheck != null) _popupAllCheck.IsChecked = true;
            ColumnFilter f;
            if (_filters.TryGetValue(ColumnName(_popupColumn), out f)) f.Values = null;
        }

        private bool PopupConditionActive()
        {
            ColumnFilter f;
            return _popupColumn != null
                && _filters.TryGetValue(ColumnName(_popupColumn), out f) && f.Condition != null;
        }

        private FilterCondition ReadPopupCondition()
        {
            if (!_popupHasOp) return null;
            var c = new FilterCondition
            {
                Op = _popupOp,
                A = (_popupValueA.Text ?? "").Trim(),
                B = (_popupValueB.Text ?? "").Trim(),
                MatchCase = _popupMatchCase != null && _popupMatchCase.IsChecked == true,
            };
            return c.IsValid ? c : null;
        }

        private void ApplyPopupCondition()
        {
            if (_filterBulk || _popupColumn == null) return;
            var cond = ReadPopupCondition();
            if (cond != null && !PopupConditionActive()) ResetPopupValuesToAll();
            ApplyColumnCondition(ColumnName(_popupColumn), cond);
            UpdatePopupCondVisuals();
            UpdateFilterFooter();
        }

        private void UpdateFilterFooter()
        {
            if (_popupCount == null || _filterItems == null) return;
            int checkedCount = _filterItems.Count(i => i.IsChecked);
            if (!_popupHasOp)
            {
                _popupCount.Text = checkedCount + " / " + _filterItems.Count;
                return;
            }
            // 值清单已让位：有生效条件报计数+条件，条件待填（算子在、操作数空）只标「条件」
            bool cond = ReadPopupCondition() != null;
            _popupCount.Text = cond
                ? checkedCount + " / " + _filterItems.Count + " · 条件"
                : "条件";
        }

        /// <summary>沿可视树向上找祖先。源可能是 Run 等内容元素（FlowDocument 里点文字时
        /// OriginalSource 不是 Visual，VisualTreeHelper 会抛），先用内容树换算回 Visual。</summary>
        private static bool IsInsideVisual(DependencyObject node, DependencyObject ancestor)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, ancestor)) return true;
                var content = node as ContentElement;
                if (content != null) node = ContentOperations.GetParent(content) ?? (content as FrameworkContentElement)?.Parent;
                else if (node is Visual || node is System.Windows.Media.Media3D.Visual3D) node = VisualTreeHelper.GetParent(node);
                else node = null;
            }
            return false;
        }

        /// <summary>值清单列表模板：系统 Aero2 模板在 IsEnabled=false 时把底/框刷成硬编码白
        /// （禁用=亮灰块，暗色主题下刺眼），这里只留透明 ScrollViewer——禁用观感交给
        /// Opacity 0.45，同时保住虚拟化（CanContentScroll 逻辑滚动）。</summary>
        private static Style BuildFilterListStyle()
        {
            var template =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ListBox}'>" +
                    "<ScrollViewer Focusable='False' CanContentScroll='True' " +
                                "HorizontalScrollBarVisibility='Disabled' VerticalScrollBarVisibility='Auto' " +
                                "Padding='{TemplateBinding Padding}'>" +
                        "<ItemsPresenter/>" +
                    "</ScrollViewer>" +
                "</ControlTemplate>";
            var style = new Style(typeof(ListBox));
            style.Setters.Add(new Setter(Control.TemplateProperty, XamlReader.Parse(template)));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            return style;
        }

        /// <summary>值行：左勾选框（吃满剩余宽），右贴出现次数（低对比灰，Excel 同款信息密度）。</summary>
        private static DataTemplate BuildFilterItemTemplate()
        {
            var check = new FrameworkElementFactory(typeof(CheckBox));
            check.SetBinding(ContentControl.ContentProperty, new Binding("Label"));
            check.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsChecked")
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            });
            check.SetValue(Control.StyleProperty, BuildFilterCheckStyle());
            check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);

            var count = new FrameworkElementFactory(typeof(TextBlock));
            count.SetBinding(TextBlock.TextProperty, new Binding("CountText"));
            count.SetValue(TextBlock.FontSizeProperty, 10.5);
            count.SetValue(TextBlock.ForegroundProperty, WpfSettings.TextTertiary);
            count.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            count.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 9, 0));
            count.SetValue(DockPanel.DockProperty, Dock.Right);

            var panel = new FrameworkElementFactory(typeof(DockPanel));
            panel.SetValue(DockPanel.LastChildFillProperty, true);
            panel.AppendChild(count);
            panel.AppendChild(check);
            return new DataTemplate { VisualTree = panel };
        }

        /// <summary>清单勾选框：细线 13px 圆角方框，选中=主题蓝底白勾（系统 CheckBox
        /// 的立体描边和设计语言不搭）。</summary>
        private static Style BuildFilterCheckStyle()
        {
            var xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type CheckBox}'>" +
                    "<StackPanel Orientation='Horizontal' Background='Transparent'>" +
                        "<Border x:Name='Box' Width='13' Height='13' CornerRadius='3' BorderThickness='1' " +
                                "BorderBrush='" + Hex(WpfSettings.InputBorder) + "' Background='Transparent' " +
                                "VerticalAlignment='Center'>" +
                            "<Path x:Name='Tick' Data='M2.5,6.5 L5.5,9.5 L11,3.5' Stroke='#FFFFFF' StrokeThickness='1.4' " +
                                  "StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' " +
                                  "Visibility='Collapsed' Stretch='None' Width='13' Height='13'/>" +
                        "</Border>" +
                        "<ContentPresenter Margin='7,0,0,0' VerticalAlignment='Center'/>" +
                    "</StackPanel>" +
                    "<ControlTemplate.Triggers>" +
                        "<Trigger Property='IsMouseOver' Value='True'>" +
                            "<Setter TargetName='Box' Property='BorderBrush' Value='" + Hex(WpfSettings.TextTertiary) + "'/>" +
                        "</Trigger>" +
                        "<Trigger Property='IsChecked' Value='True'>" +
                            "<Setter TargetName='Box' Property='Background' Value='" + Hex(WpfSettings.AccentBrush) + "'/>" +
                            "<Setter TargetName='Box' Property='BorderBrush' Value='" + Hex(WpfSettings.AccentBrush) + "'/>" +
                            "<Setter TargetName='Tick' Property='Visibility' Value='Visible'/>" +
                        "</Trigger>" +
                    "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            var style = new Style(typeof(CheckBox));
            style.Setters.Add(new Setter(Control.TemplateProperty, XamlReader.Parse(xaml)));
            style.Setters.Add(new Setter(Control.FocusableProperty, false));
            style.Setters.Add(new Setter(Control.ForegroundProperty, WpfSettings.TextPrimary));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(8, 2, 6, 2)));
            style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
            return style;
        }

        private static Style BuildFilterItemContainerStyle(double padX = 0, double padY = 0)
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.ForegroundProperty, WpfSettings.TextPrimary));
            style.Setters.Add(new Setter(Control.FocusableProperty, false));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            string pad = padX.ToString(CultureInfo.InvariantCulture) + "," + padY.ToString(CultureInfo.InvariantCulture);
            var template =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ListBoxItem}'>" +
                    "<Border x:Name='ItemBg' Background='Transparent' Padding='" + pad + "'>" +
                        "<ContentPresenter/>" +
                    "</Border>" +
                    "<ControlTemplate.Triggers>" +
                        "<Trigger Property='IsMouseOver' Value='True'>" +
                            "<Setter TargetName='ItemBg' Property='Background' Value='" + Hex(WpfSettings.ListHover) + "'/>" +
                        "</Trigger>" +
                        "<Trigger Property='IsSelected' Value='True'>" +
                            "<Setter TargetName='ItemBg' Property='Background' Value='" + Hex(WpfSettings.ListSelected) + "'/>" +
                        "</Trigger>" +
                    "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            style.Setters.Add(new Setter(Control.TemplateProperty, XamlReader.Parse(template)));
            return style;
        }

        private static Border MakeLinkButton(string text)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = WpfSettings.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var b = new Border
            {
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(0, 0, 2, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = label,
            };
            b.MouseEnter += (s, e) => b.Background = WpfSettings.ListHover;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            return b;
        }

        private sealed class FilterItem : INotifyPropertyChanged
        {
            // 必须是属性：WPF 绑定不认字段（字段绑定静默落空，值清单会只剩复选框）
            public string Value { get; set; }
            public string Label { get; set; }
            public int Count { get; set; }
            public string CountText
            {
                get { return Count > 0 ? Count.ToString("N0", CultureInfo.CurrentCulture) : ""; }
            }
            private bool _checked;
            public bool IsChecked
            {
                get { return _checked; }
                set
                {
                    if (_checked == value) return;
                    _checked = value;
                    var h = PropertyChanged;
                    if (h != null) h(this, new PropertyChangedEventArgs("IsChecked"));
                }
            }
            public event PropertyChangedEventHandler PropertyChanged;
        }

        // ── GuiTest 探针 ──

        internal int GuiTestVisibleRows { get { return Items.Count; } }

        internal IList<string> GuiTestDistinctValues(DataGridColumn column) { return DistinctValues(ColumnName(column)); }

        internal void GuiTestSetFilter(DataGridColumn column, params string[] values)
        {
            ApplyColumnFilter(ColumnName(column), values);
        }

        internal void GuiTestSetCondition(DataGridColumn column, FilterOp op, string a, string b = null, bool matchCase = false)
        {
            ApplyColumnCondition(ColumnName(column), new FilterCondition { Op = op, A = a, B = b, MatchCase = matchCase });
        }

        /// <summary>"Op|A|B"（无条件=空串）。</summary>
        internal string GuiTestConditionText(DataGridColumn column)
        {
            ColumnFilter f;
            if (!_filters.TryGetValue(ColumnName(column), out f) || f.Condition == null) return "";
            var c = f.Condition;
            return c.Op + "|" + c.A + "|" + (c.B ?? "");
        }

        internal bool GuiTestIsFiltered(DataGridColumn column) { return IsFiltered(column); }

        internal Brush GuiTestFunnelStroke(DataGridColumn column)
        {
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            return h == null ? null : h.Funnel.Stroke;
        }

        internal string GuiTestCopyText(bool includeHeader) { return BuildSelectionText(includeHeader); }

        internal void GuiTestSelectCell(DataGridCell cell) { SelectLikeLeftClick(cell); }

        internal void GuiTestOpenFilter(DataGridColumn column)
        {
            // 探针/测试按真实入口锚点（该列漏斗钮）开，位置和用户点漏斗一致
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            OpenFilterPopup(column, h == null ? (FrameworkElement)this : h.Btn);
        }

        internal bool GuiTestFilterPopupOpen { get { return _filterAdorner != null; } }

        internal int GuiTestFilterItemCount { get { return _filterItems == null ? 0 : _filterItems.Count; } }

        internal void GuiTestToggleFilterItem(int index, bool isChecked) { _filterItems[index].IsChecked = isChecked; }

        // 条件区（按真实控件驱动：按钮开合、列表选择、输入框文本、实时生效全走用户同一条路）
        internal void GuiTestPopupClickOperatorButton() { TogglePopupOpFlyout(); }

        internal bool GuiTestPopupOperatorFlyoutOpen
        {
            get { return _popupOpFlyout != null && _popupOpFlyout.Visibility == Visibility.Visible; }
        }

        /// <summary>下拉里的算子行数（不含组标题、不再含「无（清除条件）」）。</summary>
        internal int GuiTestPopupOperatorCount { get { return _popupOpRows == null ? 0 : _popupOpRows.Count; } }

        internal IList<string> GuiTestPopupOperatorLabels()
        {
            return _popupOpLabels == null ? new List<string>() : new List<string>(_popupOpLabels);
        }

        /// <summary>组标题（按出现顺序；与算子行交错渲染）。</summary>
        internal IList<string> GuiTestPopupOperatorGroups()
        {
            return _popupOpGroups == null ? new List<string>() : new List<string>(_popupOpGroups);
        }

        internal bool GuiTestPopupNoValueHintVisible
        {
            get { return _popupNoValueHint != null && _popupNoValueHint.Visibility == Visibility.Visible; }
        }

        internal void GuiTestPopupClearAll() { if (_popupClearAll != null) _popupClearAll(); }

        internal void GuiTestPopupChooseOperator(int menuIndex)
        {
            if (menuIndex <= 0 || _popupOps == null || menuIndex - 1 >= _popupOps.Length)
                ChoosePopupOperator(false, FilterOp.Eq);
            else
                ChoosePopupOperator(true, _popupOps[menuIndex - 1]);
        }

        internal void GuiTestPopupSetOperands(string a, string b)
        {
            if (_popupValueA == null) return;
            _popupValueA.Text = a ?? "";
            if (_popupValueB != null) _popupValueB.Text = b ?? "";
        }

        internal string GuiTestPopupOperatorLabel { get { return _popupOpText == null ? null : _popupOpText.Text; } }

        internal bool GuiTestPopupOperandAVisible
        {
            get { return _popupValueAHost != null && _popupValueAHost.Visibility == Visibility.Visible; }
        }

        internal bool GuiTestPopupOperandBVisible
        {
            get { return _popupValueBHost != null && _popupValueBHost.Visibility == Visibility.Visible; }
        }

        internal string GuiTestPopupOperandTextA { get { return _popupValueA == null ? null : _popupValueA.Text; } }

        internal string GuiTestPopupOperandTextB { get { return _popupValueB == null ? null : _popupValueB.Text; } }

        internal string GuiTestPopupFooterText { get { return _popupCount == null ? null : _popupCount.Text; } }

        /// <summary>筛选菜单标题/当前条件文字的颜色（条件生效=强调色）。</summary>
        internal Brush GuiTestPopupOperatorBrush { get { return _popupOpText == null ? null : _popupOpText.Foreground; } }

        internal string GuiTestPopupMenuLabel { get { return _popupMenuLabel; } }

        internal bool GuiTestPopupAllCheckState { get { return _popupAllCheck != null && _popupAllCheck.IsChecked == true; } }

        internal void GuiTestPopupToggleAllCheck()
        {
            if (_popupAllCheck == null || _popupAllCheckAction == null) return;
            _popupAllCheck.IsChecked = !(_popupAllCheck.IsChecked == true);
            _popupAllCheckAction();
        }

        /// <summary>选了算子（或条件已生效）→ 搜索/(全选)/值清单整块收起（Excel 自定义筛选面板同款）；
        /// 三者同进同退，任一可见即视为值区可见。</summary>
        internal bool GuiTestPopupValueAreaVisible
        {
            get
            {
                return _popupValueList != null && _popupValueList.Visibility == Visibility.Visible
                    && _popupSearchHost != null && _popupSearchHost.Visibility == Visibility.Visible
                    && _popupAllHost != null && _popupAllHost.Visibility == Visibility.Visible;
            }
        }

        internal void GuiTestPopupCheckValue(string value, bool isChecked)
        {
            if (_filterItems == null) return;
            var hit = _filterItems.FirstOrDefault(i => string.Equals(i.Value, value, StringComparison.OrdinalIgnoreCase));
            if (hit != null) hit.IsChecked = isChecked;
        }

        // 漏斗/排序钮显隐（探针直接驱动网格态；渲染目检由截图脚本按这些态出图）
        internal void GuiTestHoverColumn(DataGridColumn column) { SetHoverColumn(column); }

        internal Visibility GuiTestFunnelVisibility(DataGridColumn column)
        {
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            return h == null ? Visibility.Collapsed : h.Btn.Visibility;
        }

        internal Border GuiTestFunnelButton(DataGridColumn column)
        {
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            return h == null ? null : h.Btn;
        }

        internal Visibility GuiTestClearButtonVisibility(DataGridColumn column)
        {
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            return h == null ? Visibility.Collapsed : h.ClearBtn.Visibility;
        }

        /// <summary>点表头清筛选 ×（真实 MouseLeftButtonUp 事件，验证按钮接线）。</summary>
        internal void GuiTestClickHeaderClear(DataGridColumn column)
        {
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            if (h == null) return;
            h.ClearBtn.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                Source = h.ClearBtn,
            });
        }

        internal Visibility GuiTestSortArrowVisibility(DataGridColumn column, bool desc)
        {
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            if (h == null) return Visibility.Collapsed;
            return (desc ? h.DescBtn : h.AscBtn).Visibility;
        }

        internal Border GuiTestSortArrowButton(DataGridColumn column, bool desc)
        {
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            return h == null ? null : (desc ? h.DescBtn : h.AscBtn);
        }

        internal Visibility GuiTestHeaderActionsVisibility(DataGridColumn column)
        {
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            return h == null ? Visibility.Collapsed : h.Actions.Visibility;
        }

        /// <summary>箭头颜色（排序中的方向=强调色，其余=三级灰）。</summary>
        internal Brush GuiTestSortArrowBrush(DataGridColumn column, bool desc)
        {
            var h = _headers.FirstOrDefault(x => ReferenceEquals(x.Column, column));
            if (h == null) return null;
            return (desc ? h.DescIcon : h.AscIcon).Stroke;
        }

        /// <summary>点表头 ↑/↓ 钮（真实点击走同一条 ToggleSortDirection；再点同向=取消）。</summary>
        internal void GuiTestClickSortArrow(DataGridColumn column, bool desc) { ToggleSortDirection(column, desc); }

        internal DataGridColumnHeader GuiTestHeaderOf(DataGridColumn column)
        {
            return FindColumnHeader(this, column);
        }

        /// <summary>列头点击的同一入口（升序→降序→取消循环）。</summary>
        internal void GuiTestClickHeader(DataGridColumn column) { CycleSort(column); }

        internal void GuiTestSort(DataGridColumn column, bool desc) { SetSort(ColumnName(column), desc); }

        internal void GuiTestClearSort() { SetSort(null, false); }

        /// <summary>"列名 asc" / "列名 desc" / ""（未排序）。</summary>
        internal string GuiTestSortState
        {
            get { return string.IsNullOrEmpty(_sortName) ? "" : _sortName + (_sortDesc ? " desc" : " asc"); }
        }

        internal string GuiTestRowValue(int index, DataGridColumn column)
        {
            var rv = Items[index] as DataRowView;
            return rv == null ? null : CellText(rv, column);
        }

        private static DataGridColumnHeader FindColumnHeader(DependencyObject root, DataGridColumn column)
        {
            if (root == null) return null;
            var h = root as DataGridColumnHeader;
            if (h != null && ReferenceEquals(h.Column, column)) return h;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var r = FindColumnHeader(VisualTreeHelper.GetChild(root, i), column);
                if (r != null) return r;
            }
            return null;
        }

        internal void GuiTestCloseFilter() { CloseFilterPopup(); }

        internal Style GuiTestCornerStyle { get { return _cornerStyle; } }

        internal DependencyObject GuiTestFilterPopupRoot { get { return _filterPopupShell; } }

        // ── 筛选 v3 探针：快速筛选/状态条/右键按值筛选/条件附加项 ──

        internal void GuiTestQuickFilter(string text, bool immediate) { SetQuickFilter(text, immediate); }

        internal string GuiTestQuickFilterText { get { return _quickText; } }

        internal bool GuiTestHasActiveFilters { get { return HasActiveFilters; } }

        internal int GuiTestTotalRows { get { return TotalRows; } }

        internal List<string> GuiTestChipTexts()
        {
            return ActiveFilterChips().Select(c => c.Text).ToList();
        }

        internal void GuiTestClickChip(int index)
        {
            var chips = ActiveFilterChips();
            if (index >= 0 && index < chips.Count && chips[index].Clear != null) chips[index].Clear();
        }

        internal void GuiTestClearAllFilters() { ClearAllFilters(); }

        internal void GuiTestClearColumnFilter(DataGridColumn column) { ClearColumnFilter(column); }

        internal void GuiTestRunFilterShortcut() { RunFilterShortcut(); }

        internal void GuiTestAttachFrame(SqlResultFrame frame) { AttachFrame(frame); }

        internal string GuiTestFilterTip(DataGridColumn column) { return FilterTip(column); }

        internal bool GuiTestPopupTextHintVisible
        {
            get { return _popupTextHintHost != null && _popupTextHintHost.Visibility == Visibility.Visible; }
        }

        internal bool GuiTestPopupMatchCase
        {
            get { return _popupMatchCase != null && _popupMatchCase.IsChecked == true; }
        }

        internal void GuiTestPopupSetMatchCase(bool on)
        {
            if (_popupMatchCase == null) return;
            _popupMatchCase.IsChecked = on;
            if (_popupHasOp) ApplyPopupCondition();
        }

        internal int GuiTestPopupItemCount { get { return _filterItems == null ? 0 : _filterItems.Count; } }

        internal string GuiTestPopupItemLabel(int index)
        {
            return _filterItems == null || index < 0 || index >= _filterItems.Count ? null : _filterItems[index].Label;
        }

        internal string GuiTestPopupItemCountText(int index)
        {
            return _filterItems == null || index < 0 || index >= _filterItems.Count ? null : _filterItems[index].CountText;
        }

        /// <summary>右键落点（真右键会先走 OnRightButtonDown 记录列/值）。鼠标事件是 Direct 路由：
        /// 按既有测试口径在网格上 RaiseEvent、Source=目标格。</summary>
        internal void GuiTestRightClickCell(DataGridCell cell)
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
            {
                RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent,
                Source = cell,
            };
            RaiseEvent(args);
            UpdateContextMenuState();
        }

        internal bool GuiTestContextFilterEnabled { get { return _miFilterValue != null && _miFilterValue.IsEnabled; } }

        internal bool GuiTestContextExcludeEnabled { get { return _miExcludeValue != null && _miExcludeValue.IsEnabled; } }

        internal string GuiTestContextTarget
        {
            get { return _ctxHasCell ? ColumnName(_ctxColumn) + "|" + _ctxKey : ""; }
        }

        internal void GuiTestClickContextFilterValue() { _miFilterValue.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }

        internal void GuiTestClickContextExcludeValue() { _miExcludeValue.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
    }
}

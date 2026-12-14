using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 执行历史面板（2026-11-06 用户需求：SQL 页签左栏数据面板下部「执行历史」）。挂在
    /// SqlServerTree 行 4（树与设置页脚之间，行 3 是可拖行分隔条——高度/折叠态由树管、落盘归
    /// SqlPane）。纯 UI 零外部依赖：条目数据由 SqlPane 经 SetEntries 注入（数据所有权在服务层
    /// ——RebuildTree 只丢滚动/选中，与树重建丢展开态同量级），增删清经事件外抛由 SqlPane 调
    /// SqlHistoryService；**本面板不订阅任何静态事件**（防 RebuildTree 泄漏——订阅挂在 SqlPane
    /// 构造/Shutdown）。行布局（审核 UI P1-3 定稿：固定元＋弹性预览单行，230px 窄栏五元横排
    /// 挤不下）：左钉[状态线稿 12 格][时间]＋填充[SQL 首行省略号]＋右钉[耗时>1s 才显][AI ✦]。
    /// 状态图标用 Path 线稿不用 ✓/✕/⊘ 字形（Win7 YaHei 字形回落不稳，UI 审核裁定）。
    /// </summary>
    internal sealed class SqlHistoryPanel : Grid
    {
        /// <summary>默认展开高（DIP；持久化值在 SqlPaneSettingsStore.Load 钳 80..600）。</summary>
        internal const double DefaultHeight = 180;
        /// <summary>最小高（拖动/恢复下限）。</summary>
        internal const double MinHeight = 80;
        /// <summary>持久化上限（绝对值；运行期另有随面板实际高的动态钳制——SqlServerTree.ClampHistoryRowHeight）。</summary>
        internal const double MaxPersistedHeight = 600;
        /// <summary>行分隔条高（SqlServerTree 行 3）。</summary>
        internal const double SplitterHeight = 5;

        /// <summary>双击行/菜单「回填当前页签」（SqlPane 整替换编辑器文本，单 Ctrl+Z 可撤销）。</summary>
        internal event Action<SqlHistoryEntry> ApplyRequested;
        /// <summary>菜单「新页签打开」。</summary>
        internal event Action<SqlHistoryEntry> OpenInNewTabRequested;
        /// <summary>菜单「复制」。</summary>
        internal event Action<SqlHistoryEntry> CopyRequested;
        /// <summary>菜单「删除此条」。</summary>
        internal event Action<SqlHistoryEntry> RemoveRequested;
        /// <summary>菜单「清空全部」（清空确认在本面板内做；确认通过才外抛）。</summary>
        internal event Action ClearRequested;
        /// <summary>折叠/展开切换（仅用户点击标题行触发——外部 SetCollapsed 恢复不触发；SqlPane 落盘）。</summary>
        internal event Action<bool> CollapsedChanged;

        private readonly ListBox _list;
        private readonly TextBlock _emptyText;
        private readonly TextBlock _titleText;
        private readonly TextBlock _countText;
        private readonly System.Windows.Shapes.Path _chevPath;
        private readonly System.Windows.Shapes.Path _clearPath;
        private readonly Border _clearBtn;
        private readonly Border _headerLine;
        private readonly List<SqlHistoryEntry> _entries = new List<SqlHistoryEntry>();
        private bool _collapsed;
        /// <summary>测试/探针：跳过清空确认（MessageBox 在离屏探针里会永久阻塞）。</summary>
        private bool _suppressClearConfirm;

        // 图标（Lucide 24 网格缩 2/3 到 16/12 网格线稿；WPF Geometry.Parse 直吃 SVG 语法含弧线）
        private const string GeoChevronDown = "M1.5,1.5 L5,5 L1.5,8.5";                       // 折叠符 10 格（展开=旋 90° 成 ˅）
        private const string GeoTrash = "M2,4 H14 M12.6,4 V12.6 A1.4,1.4 0 0 1 11.2,14 H4.8 A1.4,1.4 0 0 1 3.4,12.6 V4 M6,4 V2.8 A1.2,1.2 0 0 1 7.2,1.6 H8.8 A1.2,1.2 0 0 1 10,2.8 V4 M6.3,7.3 V10.7 M9.7,7.3 V10.7";
        private const string GeoCheck = "M2.5,6.3 L5,8.8 L9.7,3.4";                           // 成功 12 格
        private const string GeoCross = "M3,3 L9,9 M9,3 L3,9";                               // 失败 12 格
        private const string GeoMinus = "M3,6 L9,6";                                         // 取消 12 格
        private const string GeoSparkle = "M6,1 L7.35,4.65 L11,6 L7.35,7.35 L6,11 L4.65,7.35 L1,6 L4.65,4.65 Z";   // AI ✦ 12 格填充

        internal SqlHistoryPanel()
        {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });   // 0 标题行
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });    // 1 列表

            // 标题行（分区头样式，同「SQL SERVER」族：11px SemiBold 主文字色；顶部 1px 发丝线与
            // 上方树区分界——树无框线裁定下轻量分层）。整行点击=折叠/展开（清空钮吃掉事件不冒泡）。
            _chevPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GeoChevronDown),
                Stroke = WpfSettings.TextTertiary,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
                Width = 10,
                Height = 10,
                Stretch = Stretch.None,
                RenderTransform = new RotateTransform(90),
                RenderTransformOrigin = new Point(0.5, 0.5),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _titleText = new TextBlock
            {
                Text = "执行历史",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = WpfSettings.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
            };
            _countText = new TextBlock
            {
                FontSize = 11,
                Foreground = WpfSettings.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            };
            _clearPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GeoTrash),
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
            _clearBtn = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(4, 3, 4, 3),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "清空全部执行历史",
                VerticalAlignment = VerticalAlignment.Center,
                Child = _clearPath,
            };
            _clearBtn.MouseEnter += (s, e) => { _clearBtn.Background = WpfSettings.ListHover; _clearPath.Stroke = WpfSettings.TextPrimary; };
            _clearBtn.MouseLeave += (s, e) => { _clearBtn.Background = Brushes.Transparent; _clearPath.Stroke = WpfSettings.TextSecondary; };
            _clearBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;   // 不冒泡给标题行（标题行整行点击=折叠切换）
                ConfirmAndClear();
            };
            var headerDock = new DockPanel { Margin = new Thickness(8, 0, 8, 0), LastChildFill = true };
            DockPanel.SetDock(_clearBtn, Dock.Right);
            headerDock.Children.Add(_clearBtn);
            headerDock.Children.Add(_chevPath);
            headerDock.Children.Add(_titleText);
            headerDock.Children.Add(_countText);
            _headerLine = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                BorderBrush = WpfSettings.Divider,
                Background = Brushes.Transparent,
                MinHeight = 26,
                Child = headerDock,
                Cursor = Cursors.Hand,
                ToolTip = "执行历史——双击条目回填当前页签（Ctrl+Z 可撤销）",
            };
            _headerLine.MouseLeftButtonUp += (s, e) => ToggleCollapsed();
            SetRow(_headerLine, 0);
            Children.Add(_headerLine);

            // 列表（虚拟化回收；透明底；横向滚动禁用——预览行省略号截断，同树裁定）
            _list = new ListBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontFamily = new FontFamily("Microsoft YaHei, Segoe UI Emoji, Segoe UI Symbol, Segoe UI"),
                ItemContainerStyle = BuildItemStyle(),
            };
            _list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);   // 横滚禁用（树同款裁定）
            _list.SetValue(VirtualizingStackPanel.VirtualizationModeProperty, VirtualizationMode.Recycling);    // 500 条滚动回收
            _list.PreviewMouseRightButtonDown += OnListRightDown;
            _list.PreviewMouseDoubleClick += OnListDoubleClick;
            _list.ContextMenu = new ContextMenu();
            _list.ContextMenuOpening += (s, e) => { BuildContextMenu(); };
            SqlSubtleScrollBar.InstallVertical(_list);
            var svStyle = new Style(typeof(System.Windows.Controls.ScrollViewer));
            svStyle.Setters.Add(new Setter(Control.TemplateProperty, SqlSubtleScrollBar.BuildTreeOverlayTemplate()));
            _list.Resources[typeof(System.Windows.Controls.ScrollViewer)] = svStyle;

            _emptyText = new TextBlock
            {
                Text = "暂无执行记录",
                FontSize = 11.5,
                Foreground = WpfSettings.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 10),
                FontFamily = new FontFamily("Microsoft YaHei, Segoe UI Emoji, Segoe UI Symbol, Segoe UI"),
            };
            var content = new Grid();
            content.Children.Add(_list);
            content.Children.Add(_emptyText);
            SetRow(content, 1);
            Children.Add(content);
        }

        // ── 数据与状态 ──

        /// <summary>全量刷新条目（SqlPane 推/拉；新在前）。保留滚动位置与选中条目。</summary>
        internal void SetEntries(List<SqlHistoryEntry> entries)
        {
            var sel = SelectedEntry;
            double offset = ListVerticalOffset;
            _entries.Clear();
            if (entries != null) _entries.AddRange(entries);
            RerenderRows();
            RestoreScrollAndSelection(offset, sel);
            _countText.Text = _entries.Count == 0 ? "" : "·" + _entries.Count;
            _emptyText.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _list.Visibility = _entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>当前折叠态。</summary>
        internal bool IsCollapsed { get { return _collapsed; } }

        /// <summary>外部设置折叠态（恢复路径，不触发 CollapsedChanged——持久化由调用方管理）。</summary>
        internal void SetCollapsed(bool collapsed)
        {
            _collapsed = collapsed;
            SyncCollapsedVisual();
        }

        /// <summary>用户点击标题行：切换折叠并广播（SqlServerTree 联动行高/分隔条，SqlPane 落盘）。</summary>
        internal void ToggleCollapsed()
        {
            SetCollapsed(!_collapsed);
            var h = CollapsedChanged;
            if (h != null) h(_collapsed);
        }

        private void SyncCollapsedVisual()
        {
            ((RotateTransform)_chevPath.RenderTransform).Angle = _collapsed ? 0 : 90;
            RowDefinitions[1].Height = new GridLength(_collapsed ? 0 : 1, GridUnitType.Star);
        }

        /// <summary>当前选中条目（null=无）。</summary>
        internal SqlHistoryEntry SelectedEntry
        {
            get
            {
                var c = _list.SelectedItem as Border;
                return c != null ? c.Tag as SqlHistoryEntry : null;
            }
        }

        private double ListVerticalOffset
        {
            get
            {
                var sv = FindScrollViewer();
                return sv != null ? sv.VerticalOffset : 0;
            }
        }

        private void RestoreScrollAndSelection(double offset, SqlHistoryEntry selected)
        {
            if (selected != null)
            {
                for (int i = 0; i < _list.Items.Count; i++)
                {
                    var b = _list.Items[i] as Border;
                    var e = b != null ? b.Tag as SqlHistoryEntry : null;
                    if (e != null && e.Id == selected.Id) { _list.SelectedIndex = i; break; }
                }
            }
            if (offset > 0)
            {
                var d = Dispatcher;
                if (d != null)
                {
                    d.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            var sv = FindScrollViewer();
                            if (sv != null) sv.ScrollToVerticalOffset(offset);
                        }
                        catch { }
                    }), System.Windows.Threading.DispatcherPriority.Loaded);
                }
            }
        }

        private ScrollViewer FindScrollViewer()
        {
            try
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(_list); i++)
                {
                    var c = VisualTreeHelper.GetChild(_list, i);
                    if (c is ScrollViewer sv) return sv;
                }
            }
            catch { }
            return null;
        }

        private void RerenderRows()
        {
            try { _list.SelectedIndex = -1; } catch { }
            _list.Items.Clear();
            foreach (var e in _entries)
                _list.Items.Add(BuildRow(e));
        }

        // ── 行构建（构建时烙主题刷子——ApplyTheme 重建；主题令牌是 frozen 换新对象，不重建=旧色）──

        private Border BuildRow(SqlHistoryEntry e)
        {
            var dock = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };

            // 右钉：AI ✦（最右）＋耗时（>1s 才显）
            if (e.Source == SqlHistorySource.Ai)
            {
                var spark = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(GeoSparkle),
                    Fill = WpfSettings.AccentBrush,
                    Stroke = null,
                    Width = 12,
                    Height = 12,
                    Stretch = Stretch.None,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "AI 执行（sql_query / sql_execute 等工具）",
                    Margin = new Thickness(6, 0, 0, 0),
                };
                DockPanel.SetDock(spark, Dock.Right);
                dock.Children.Add(spark);
            }
            var elapsed = FormatElapsed(e.ElapsedMs);
            if (!string.IsNullOrEmpty(elapsed))
            {
                var el = new TextBlock
                {
                    Text = elapsed,
                    FontSize = 11,
                    Foreground = WpfSettings.TextTertiary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0),
                };
                DockPanel.SetDock(el, Dock.Right);
                dock.Children.Add(el);
            }
            // 左钉：状态线稿 ＋ 时间
            var statusBrush = e.Status == SqlHistoryStatus.Ok ? WpfSettings.SuccessGreen
                : e.Status == SqlHistoryStatus.Fail ? WpfSettings.DangerRed
                : WpfSettings.TextTertiary;
            var statusIcon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(e.Status == SqlHistoryStatus.Ok ? GeoCheck
                    : e.Status == SqlHistoryStatus.Fail ? GeoCross : GeoMinus),
                Stroke = statusBrush,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
                Width = 12,
                Height = 12,
                Stretch = Stretch.None,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = e.Status == SqlHistoryStatus.Ok ? "成功"
                    : e.Status == SqlHistoryStatus.Fail ? "失败"
                    : "已取消",
            };
            DockPanel.SetDock(statusIcon, Dock.Left);
            dock.Children.Add(statusIcon);
            var time = new TextBlock
            {
                Text = FormatClock(e.ExecutedAtUtc),
                FontSize = 11,
                Foreground = WpfSettings.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };
            DockPanel.SetDock(time, Dock.Left);
            dock.Children.Add(time);
            // 填充：SQL 首行预览（省略号——列表族先例 MkConnMenuRow；树裁定「不用…」是树行口径）
            var preview = new TextBlock
            {
                Text = FirstLine(e.Sql),
                FontSize = 11.5,
                Foreground = WpfSettings.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            dock.Children.Add(preview);

            var row = new Border
            {
                MinHeight = 26,
                Padding = new Thickness(8, 0, 6, 0),
                Child = dock,
                Tag = e,
                ToolTip = BuildToolTip(e),
            };
            return row;
        }

        private static object BuildToolTip(SqlHistoryEntry e)
        {
            var head = e.ExecutedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                + " · " + (string.IsNullOrEmpty(e.Server) ? "?" : e.Server)
                + (string.IsNullOrEmpty(e.Database) ? "" : " / " + e.Database)
                + (e.Source == SqlHistorySource.Ai ? " · AI" : "")
                + " · " + (e.Status == SqlHistoryStatus.Ok ? "成功" : e.Status == SqlHistoryStatus.Fail ? "失败" : "已取消")
                + " · " + (e.ElapsedMs >= 0 ? e.ElapsedMs + "ms" : "");
            if (e.RecordsAffected >= 0) head += " · " + e.RecordsAffected + " 行受影响";
            var sql = e.Sql;
            if (sql.Length > 1000) sql = sql.Substring(0, 1000) + "…";
            var tip = head + "\n" + sql;
            if (!string.IsNullOrEmpty(e.ErrorSummary)) tip += "\n⚠ " + e.ErrorSummary;
            return tip;
        }

        /// <summary>SQL 首行（空语句回落占位；超 160 字符截断——tooltip 有全量）。</summary>
        private static string FirstLine(string sql)
        {
            if (string.IsNullOrEmpty(sql)) return "(空)";
            var t = sql.Trim();
            var nl = t.IndexOfAny(new[] { '\r', '\n' });
            if (nl >= 0) t = t.Substring(0, nl);
            return t.Length <= 160 ? t : t.Substring(0, 160) + "…";
        }

        /// <summary>行时间：当日 HH:mm:ss，跨日 MM-dd HH:mm（internal 供单测）。</summary>
        internal static string FormatClock(DateTime executedUtc)
        {
            var local = executedUtc.ToLocalTime();
            return local.Date == DateTime.Now.Date
                ? local.ToString("HH:mm:ss")
                : local.ToString("MM-dd HH:mm");
        }

        /// <summary>耗时短文本：&lt;1s 不显；&lt;60s "1.2s"；&lt;1h "2m05s"；更长 "1h03m"（internal 供单测）。</summary>
        internal static string FormatElapsed(long ms)
        {
            if (ms < 1000) return "";
            if (ms < 60000) return (ms / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s";
            var total = (int)(ms / 1000);
            if (total < 3600) return (total / 60) + "m" + (total % 60).ToString("00") + "s";
            return (total / 3600) + "h" + ((total % 3600) / 60).ToString("00") + "m";
        }

        // ── 交互 ──

        private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var entry = EntryFromSource(e.OriginalSource as DependencyObject);
            if (entry == null) return;
            var h = ApplyRequested;
            if (h != null) h(entry);
        }

        /// <summary>右键先选中再弹菜单（树同款 2026-10-29 用户裁定；菜单开时现建=复涂免疫）。</summary>
        private void OnListRightDown(object sender, MouseButtonEventArgs e)
        {
            var src = e.OriginalSource as DependencyObject;
            var lbi = src != null ? ItemsControl.ContainerFromElement(_list, src) as ListBoxItem : null;
            if (lbi != null) { lbi.IsSelected = true; lbi.Focus(); }
        }

        private SqlHistoryEntry EntryFromSource(DependencyObject src)
        {
            var lbi = src != null ? ItemsControl.ContainerFromElement(_list, src) as ListBoxItem : null;
            if (lbi == null) return null;
            var b = lbi.Content as Border;
            return b != null ? b.Tag as SqlHistoryEntry : null;
        }

        private void BuildContextMenu()
        {
            var menu = _list.ContextMenu;
            if (menu == null) return;
            menu.Items.Clear();
            var sel = SelectedEntry;
            if (sel != null)
            {
                var apply = MakeMenuItem("回填当前页签", () => { var h = ApplyRequested; if (h != null) h(sel); });
                var openNew = MakeMenuItem("在新页签打开", () => { var h = OpenInNewTabRequested; if (h != null) h(sel); });
                var copy = MakeMenuItem("复制", () => { var h = CopyRequested; if (h != null) h(sel); });
                var del = MakeMenuItem("删除此条", () => { var h = RemoveRequested; if (h != null) h(sel); });
                menu.Items.Add(apply);
                menu.Items.Add(openNew);
                menu.Items.Add(copy);
                menu.Items.Add(del);
                menu.Items.Add(new Separator());
            }
            var clear = MakeMenuItem("清空全部", ConfirmAndClear);
            clear.IsEnabled = _entries.Count > 0;
            menu.Items.Add(clear);
        }

        /// <summary>清空确认（破坏性操作先问——MessageBox OKCancel 先例 SqlPane 大脚本警告；
        /// 探针/测试可 GuiTestSuppressClearConfirm 跳过：离屏窗口 MessageBox 会永久阻塞）。</summary>
        private void ConfirmAndClear()
        {
            if (_entries.Count == 0) return;
            if (!_suppressClearConfirm)
            {
                var owner = Window.GetWindow(this);
                var r = owner != null
                    ? MessageBox.Show(owner, "确定清空全部 " + _entries.Count + " 条执行历史？", "清空执行历史",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning)
                    : MessageBox.Show("确定清空全部 " + _entries.Count + " 条执行历史？", "清空执行历史",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                if (r != MessageBoxResult.OK) return;
            }
            var h = ClearRequested;
            if (h != null) h();
        }

        private static MenuItem MakeMenuItem(string header, Action onClick)
        {
            var mi = new MenuItem { Header = header, Foreground = WpfSettings.TextPrimary };
            mi.Click += (s, e) => onClick();
            return mi;
        }

        // ── 主题（SqlServerTree.ApplyTheme 调；令牌是 frozen 换新对象——静态件逐个复涂＋
        //    行容器样式与行重建（保滚动/选中）＋滚动条药丸重烙。空态文案一并复涂——勿重蹈
        //    树 _emptyHint 漏涂）──

        internal void ApplyTheme()
        {
            _headerLine.BorderBrush = WpfSettings.Divider;
            _chevPath.Stroke = WpfSettings.TextTertiary;
            _titleText.Foreground = WpfSettings.TextPrimary;
            _countText.Foreground = WpfSettings.TextTertiary;
            _clearPath.Stroke = WpfSettings.TextSecondary;
            _emptyText.Foreground = WpfSettings.TextTertiary;
            _list.ItemContainerStyle = BuildItemStyle();
            var offset = ListVerticalOffset;
            var sel = SelectedEntry;
            RerenderRows();
            RestoreScrollAndSelection(offset, sel);
            SqlSubtleScrollBar.Refresh(_list);
        }

        /// <summary>条目容器样式（重建——树 _itemStyle 同款模式）：透明底 Border 全行可命中＋
        /// 左缘 2px 选中强调条覆盖层（不占行内布局）；hover ListHover / selected ListSelected 灰阶。</summary>
        private static Style BuildItemStyle()
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(ListBoxItem.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(ListBoxItem.PaddingProperty, new Thickness(0)));
            style.Setters.Add(new Setter(ListBoxItem.MarginProperty, new Thickness(0)));
            style.Setters.Add(new Setter(ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            var rowBg = new FrameworkElementFactory(typeof(Border), "rowBg");
            rowBg.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            rowBg.AppendChild(presenter);
            var selBar = new FrameworkElementFactory(typeof(Border), "selBar");
            selBar.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            selBar.SetValue(Border.WidthProperty, 2.0);
            selBar.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            var wrap = new FrameworkElementFactory(typeof(Grid));
            wrap.AppendChild(rowBg);
            wrap.AppendChild(selBar);
            var tpl = new ControlTemplate(typeof(ListBoxItem));
            tpl.VisualTree = wrap;
            var tHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            tHover.Setters.Add(new Setter(Border.BackgroundProperty, WpfSettings.ListHover, "rowBg"));
            tpl.Triggers.Add(tHover);
            var tSel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            tSel.Setters.Add(new Setter(Border.BackgroundProperty, WpfSettings.ListSelected, "rowBg"));
            tSel.Setters.Add(new Setter(Border.BackgroundProperty, WpfSettings.AccentBrush, "selBar"));
            tpl.Triggers.Add(tSel);
            style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            return style;
        }

        // ── GuiTest（NUnit 直访 / 宿主探针反射）──

        /// <summary>条目数。</summary>
        internal int GuiTestCount { get { return _entries.Count; } }

        /// <summary>第 i 条（0=最新）。</summary>
        internal SqlHistoryEntry GuiTestEntryAt(int i) { return i >= 0 && i < _entries.Count ? _entries[i] : null; }

        /// <summary>模拟双击回填（事件外抛——不依赖真实鼠标）。</summary>
        internal void GuiTestInvokeApply(SqlHistoryEntry e)
        {
            var h = ApplyRequested;
            if (h != null && e != null) h(e);
        }

        /// <summary>直接外抛清空（绕过确认——探针离屏窗口 MessageBox 会阻塞）。</summary>
        internal void GuiTestInvokeClear()
        {
            var h = ClearRequested;
            if (h != null) h();
        }

        /// <summary>跳过清空确认开关（真实菜单路径回归用）。</summary>
        internal void GuiTestSetSuppressClearConfirm(bool suppress) { _suppressClearConfirm = suppress; }

        /// <summary>清空钮（几何断言用）。</summary>
        internal Border GuiTestClearButton { get { return _clearBtn; } }

        /// <summary>空态可见（条目 0）。</summary>
        internal bool GuiTestEmptyVisible { get { return _emptyText.Visibility == Visibility.Visible; } }

        /// <summary>列表滚动条垂直偏移（滚动保留断言用）。</summary>
        internal double GuiTestVerticalOffset { get { return ListVerticalOffset; } }
    }
}

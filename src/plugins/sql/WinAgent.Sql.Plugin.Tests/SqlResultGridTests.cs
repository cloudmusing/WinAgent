using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NUnit.Framework;
using SW = System.Windows;
using SWC = System.Windows.Controls;
using SWM = System.Windows.Media;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 结果网格交互回归（2026-10-30 用户需求：行 hover / 区域选择复制（含·不含标题）/
    /// 行号 / 全选 / 列过滤器）。关键是三条 WPF 实证结论：
    /// ①RowBackground 会 coerce 掉一切行底设置 → 行模板 Border 自绘，触发器直接断言；
    /// ②无公开"选中单元格"API → 右键先选中走合成左键事件（这里用真实 Preview 右键事件验证）；
    /// ③DataGrid 内建 Ctrl+A/角钮全选可用（SelectAllCommand），复制自持。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlResultGridTests
    {
        [SetUp]
        public void SetUpLight() { SqlTheme.Apply(false, null, null, null); }

        [TearDown]
        public void ResetLight() { SqlTheme.Apply(false, null, null, null); }

        private static readonly string[] ColsAB = { "A", "B" };

        private static SqlResultGrid Build(string[] cols, params string[][] rows)
        {
            var set = new SqlResultSet { Columns = cols.ToList() };
            foreach (var r in rows) set.Rows.Add(r.ToList());
            return (SqlResultGrid)SqlResultView.BuildGrid(set);
        }

        private static SqlResultGrid BuildSample()
        {
            return Build(ColsAB,
                new[] { "1", "a" },
                new[] { "2", "b" },
                new[] { "3", "c" });
        }

        private static void Pump(int ms)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var t = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            { Interval = System.TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); frame.Continue = false; };
            t.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        private static SW.Window Host(SW.FrameworkElement content, double w = 560, double h = 300)
        {
            var win = new SW.Window
            {
                Width = w,
                Height = h,
                Content = content,
                ShowInTaskbar = false,
                WindowStartupLocation = SW.WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
            };
            win.Show();
            Pump(250);
            return win;
        }

        private static SWC.DataGridRow RowAt(SWC.DataGrid grid, int index)
        {
            return grid.ItemContainerGenerator.ContainerFromIndex(index) as SWC.DataGridRow;
        }

        private static SWC.DataGridCell CellAt(SWC.DataGrid grid, int rowIndex, int colIndex)
        {
            var content = grid.Columns[colIndex].GetCellContent(grid.Items[rowIndex]);
            return content == null ? null : content.Parent as SWC.DataGridCell;
        }

        private static SWM.Color ColorOf(SWM.Brush b)
        {
            var scb = b as SWM.SolidColorBrush;
            return scb == null ? SWM.Colors.Transparent : scb.Color;
        }

        private static SWC.Button FindSelectAllButton(SW.DependencyObject root)
        {
            // 主题模板的角钮没有 x:Name（实测 Name 空串），按命令 DataGrid.SelectAllCommand 识别
            int n = SWM.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = SWM.VisualTreeHelper.GetChild(root, i);
                var b = child as SWC.Button;
                if (b != null && b.Command == SWC.DataGrid.SelectAllCommand) return b;
                var r = FindSelectAllButton(child);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>折叠分支整棵跳过（弹层里隐藏的提示行不该算进"清单里有什么"）。</summary>
        private static bool CollapsedInTree(SW.DependencyObject node)
        {
            var fe = node as SW.FrameworkElement;
            return fe != null && fe.Visibility != SW.Visibility.Visible;
        }

        private static void CollectCheckBoxContent(SW.DependencyObject root, List<string> into)
        {
            if (root == null || CollapsedInTree(root)) return;
            var cb = root as SWC.CheckBox;
            if (cb != null && cb.Content != null) into.Add(cb.Content.ToString());
            int n = SWM.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
                CollectCheckBoxContent(SWM.VisualTreeHelper.GetChild(root, i), into);
        }

        // ── 行号 ──

        [Test]
        public void RowHeaders_Numbered_AndRenumberedAfterFilter()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                Assert.AreEqual("1", RowAt(grid, 0).Header.ToString(), "首行行号=1");
                Assert.AreEqual("3", RowAt(grid, 2).Header.ToString(), "第三行行号=3");
                Assert.AreEqual(0, grid.SelectedCells.Count, "装载后不自动选中首行（视图当前项同步已关）");
                var row0 = RowAt(grid, 0);
                Assert.AreEqual(24.0, row0.ActualHeight, 0.5, "行高=24（行详情不得占位渲染行对象）");
                var details = row0.Template.FindName("PART_DetailsPresenter", row0) as SWC.Primitives.DataGridDetailsPresenter;
                Assert.IsNotNull(details, "自定义行模板含详情呈现器（默认模板结构齐全）");
                Assert.AreEqual(SW.Visibility.Collapsed, details.Visibility, "行详情收起");

                grid.GuiTestSetFilter(grid.Columns[0], "1", "2");
                Pump(150);
                Assert.AreEqual(2, grid.Items.Count, "过滤后剩两行");
                Assert.AreEqual("1", RowAt(grid, 0).Header.ToString(), "过滤后行号按可见序重排");
                Assert.AreEqual("2", RowAt(grid, 1).Header.ToString());
            }
            finally { win.Close(); }
        }

        // ── 行 hover / 行底模板 ──

        [Test]
        public void RowTemplate_HoverAndSelected_UseThemeBrushes()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                var row = RowAt(grid, 0);
                var border = row.Template.FindName("RowBg", row) as SWC.Border;
                Assert.IsNotNull(border, "行底是模板内的自绘 Border（RowBackground 会 coerce 掉触发器）");
                Assert.AreEqual(ColorOf(SqlTheme.CardBg), ColorOf(border.Background), "静息行底=CardBg");
                Assert.IsNull(grid.RowBackground, "不再使用 DataGrid.RowBackground（会压掉行模板触发器）");

                var tpl = grid.RowStyle.Setters.OfType<SW.Setter>()
                    .First(x => x.Property == SWC.Control.TemplateProperty).Value as SWC.ControlTemplate;
                Assert.IsNotNull(tpl, "行样式带模板");
                var hover = tpl.Triggers.OfType<SW.Trigger>()
                    .FirstOrDefault(t => t.Property == SWC.Control.IsMouseOverProperty);
                Assert.IsNotNull(hover, "行 hover 触发器存在");
                Assert.AreEqual(ColorOf(SqlTheme.ListHover),
                    ColorOf(hover.Setters.OfType<SW.Setter>()
                        .First(x => x.Property == SWC.Control.BackgroundProperty).Value as SWM.Brush),
                    "hover 底=ListHover");
                var sel = tpl.Triggers.OfType<SW.Trigger>()
                    .FirstOrDefault(t => t.Property == SWC.DataGridRow.IsSelectedProperty);
                Assert.IsNotNull(sel, "行选中触发器存在");
                Assert.AreEqual(ColorOf(SqlTheme.ListSelected),
                    ColorOf(sel.Setters.OfType<SW.Setter>()
                        .First(x => x.Property == SWC.Control.BackgroundProperty).Value as SWM.Brush),
                    "选中底=ListSelected");
            }
            finally { win.Close(); }
        }

        [Test]
        public void RowTemplate_BuildsInDarkTheme_WithDarkBrushes()
        {
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                var row = RowAt(grid, 0);
                var border = row.Template.FindName("RowBg", row) as SWC.Border;
                Assert.AreEqual(ColorOf(SqlTheme.CardBg), ColorOf(border.Background), "暗主题行底=暗 CardBg");
            }
            finally { win.Close(); }
        }

        // ── 右键先选中 ──

        [Test]
        public void RightClick_OutsideSelection_SelectsCellBeforeMenu()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                var cell = CellAt(grid, 1, 1);
                Assert.IsNotNull(cell, "第二行第二列单元格已实体化");
                // 实证：对子元素 RaiseEvent 不会送达到祖先处理器（WPF 合成事件只走目标自身，
                // 连 bubble 也一样）；在网格上抬事件、Source 指到单元格，走真实右键同一条处理器
                var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                {
                    RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent,
                    Source = cell,
                };
                grid.RaiseEvent(down);
                Pump(80);
                Assert.AreEqual(1, grid.SelectedCells.Count, "右键落点不在选区内→先选中该格");
                Assert.AreSame(grid.Columns[1], grid.CurrentCell.Column, "当前格=右键格");
                Assert.AreSame(grid.Items[1], grid.CurrentCell.Item, "当前格行=右键行");
            }
            finally { win.Close(); }
        }

        [Test]
        public void RightClick_InsideSelection_KeepsRegion()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                grid.Focus();
                ApplicationCommands.SelectAll.Execute(null, grid);
                Pump(80);
                int before = grid.SelectedCells.Count;
                var cell = CellAt(grid, 0, 0);
                var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                {
                    RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent,
                    Source = cell,
                };
                grid.RaiseEvent(down);
                Pump(80);
                Assert.AreEqual(before, grid.SelectedCells.Count, "右键点在选区内不收缩选区");
            }
            finally { win.Close(); }
        }

        // ── 全选 + 复制 ──

        [Test]
        public void SelectAll_ThenCopy_WithAndWithoutHeader()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                grid.Focus();
                ApplicationCommands.SelectAll.Execute(null, grid);
                Pump(80);
                Assert.AreEqual(6, grid.SelectedCells.Count, "3 行 × 2 列全选");

                Assert.AreEqual("1\ta\r\n2\tb\r\n3\tc", grid.GuiTestCopyText(false),
                    "不含标题=纯数据（行号是栏位装饰，不进剪贴板）");
                Assert.AreEqual("A\tB\r\n1\ta\r\n2\tb\r\n3\tc", grid.GuiTestCopyText(true),
                    "含标题=首行列名 + 数据");
            }
            finally { win.Close(); }
        }

        [Test]
        public void Copy_EscapesTabsQuotesAndNewlines()
        {
            Assert.AreEqual("plain", SqlResultGrid.EscapeText("plain"));
            Assert.AreEqual("\"a\tb\"", SqlResultGrid.EscapeText("a\tb"), "制表符值包引号");
            Assert.AreEqual("\"a\"\"b\"", SqlResultGrid.EscapeText("a\"b"), "引号翻倍");
            Assert.AreEqual("\"l1\r\nl2\"", SqlResultGrid.EscapeText("l1\r\nl2"), "换行值包引号");
            Assert.AreEqual("", SqlResultGrid.EscapeText(null));
            Assert.AreEqual("", SqlResultGrid.EscapeText(""));

            var grid = Build(ColsAB, new[] { "x\ty", "q\"z" });
            var win = Host(grid);
            try
            {
                grid.Focus();
                ApplicationCommands.SelectAll.Execute(null, grid);
                Pump(80);
                Assert.AreEqual("\"x\ty\"\t\"q\"\"z\"", grid.GuiTestCopyText(false), "复制文本整链转义");
            }
            finally { win.Close(); }
        }

        // ── 列过滤 ──

        [Test]
        public void Filter_KeepsCheckedValues_AndAllCheckedClears()
        {
            var grid = Build(ColsAB,
                new[] { "x", "1" },
                new[] { "y", "2" },
                new[] { "x", "3" });
            Assert.AreEqual("x,y", string.Join(",", grid.GuiTestDistinctValues(grid.Columns[0])), "不同值去重排序");

            grid.GuiTestSetFilter(grid.Columns[0], "x");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "只留 x 两行");
            Assert.IsTrue(grid.GuiTestIsFiltered(grid.Columns[0]), "过滤生效");
            Assert.AreEqual(ColorOf(SqlTheme.AccentBrush), ColorOf(grid.GuiTestFunnelStroke(grid.Columns[0])),
                "漏斗亮强调色=该列有筛选");

            grid.GuiTestSetFilter(grid.Columns[0], "x", "y");
            Assert.AreEqual(3, grid.GuiTestVisibleRows, "全选=撤掉该列过滤");
            Assert.IsFalse(grid.GuiTestIsFiltered(grid.Columns[0]), "全选后不再算过滤");
            Assert.AreEqual(ColorOf(SqlTheme.TextTertiary), ColorOf(grid.GuiTestFunnelStroke(grid.Columns[0])),
                "无筛选=漏斗常规灰");
        }

        [Test]
        public void Filter_DistinctValues_SortByValue_ForNumbersAndDates()
        {
            var grid = Build(new[] { "amount", "day" },
                new[] { "1200.50", "2026-10-10" },
                new[] { "88.00", "2026-10-02" },
                new[] { "0.00", "2026-10-01" });
            Assert.AreEqual("0.00,88.00,1200.50",
                string.Join(",", grid.GuiTestDistinctValues(grid.Columns[0])), "数字列值清单按数值升序（不是文本序）");
            Assert.AreEqual("2026-10-01,2026-10-02,2026-10-10",
                string.Join(",", grid.GuiTestDistinctValues(grid.Columns[1])), "日期列值清单按时间升序");
        }

        [Test]
        public void Filter_NullAndBlank_AreSeparateValues()
        {
            var grid = Build(ColsAB,
                new[] { "", "1" },
                new[] { null, "2" },
                new[] { "x", "3" });
            var distinct = grid.GuiTestDistinctValues(grid.Columns[0]);
            Assert.AreEqual(3, distinct.Count, "NULL、空字符串、x = 三个不同值");
            Assert.IsTrue(SqlResultGrid.IsNullKey(distinct[0]), "NULL 排最前");
            Assert.AreEqual("(NULL)", SqlResultGrid.KeyLabel(distinct[0]), "NULL 与空串分开呈现");
            Assert.AreEqual("", distinct[1], "空串其次");
            Assert.AreEqual("(空字符串)", SqlResultGrid.KeyLabel(distinct[1]));

            grid.GuiTestSetFilter(grid.Columns[0], "");
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "选空串只命中空串行（不再连带 NULL）");

            grid.GuiTestSetFilter(grid.Columns[0], SqlResultGrid.NullKey);
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "选 (NULL) 只命中 NULL 行");

            grid.GuiTestClearColumnFilter(grid.Columns[0]);
            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.IsNull, null);
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "IS NULL 不含空字符串（SQL 口径）");

            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.IsNotNull, null);
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "IS NOT NULL = 空串 + x");
        }

        [Test]
        public void Filter_MultiColumn_AndSpecialColumnNames()
        {
            var grid = Build(new[] { "a]b'c", "B" },
                new[] { "v1", "w" },
                new[] { "v1", "z" },
                new[] { "v2", "w" });
            grid.GuiTestSetFilter(grid.Columns[0], "v1");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "含 ] 和引号的列名也能过滤");
            grid.GuiTestSetFilter(grid.Columns[1], "w");
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "多列过滤按 AND 叠加");

            var win = Host(grid);
            try
            {
                grid.Focus();
                ApplicationCommands.SelectAll.Execute(null, grid);
                Pump(80);
                Assert.AreEqual("a]b'c\tB\r\nv1\tw", grid.GuiTestCopyText(true), "含标题复制列名原样输出");
            }
            finally { win.Close(); }
        }

        [Test]
        public void FilterPopup_OpensWithValueChecklist_AndToggleApplies()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(150);
                Assert.IsTrue(grid.GuiTestFilterPopupOpen, "漏斗点击弹层已开");
                Assert.AreEqual(3, grid.GuiTestFilterItemCount, "值清单=该列 3 个不同值");

                // 值文字必须真渲染（回归：FilterItem 用字段时 WPF 绑定静默落空，只剩复选框）；
                // (全选) 是搜索框下的固定勾选行，也算清单里的复选框
                var labels = new List<string>();
                CollectCheckBoxContent(grid.GuiTestFilterPopupRoot, labels);
                CollectionAssert.AreEquivalent(new[] { "(全选)", "1", "2", "3" }, labels, "清单含 (全选) 行 + 每项值文字");

                grid.GuiTestToggleFilterItem(0, false);   // 取消勾选 "1"
                Pump(120);
                Assert.AreEqual(2, grid.GuiTestVisibleRows, "取消勾选即时生效");

                grid.GuiTestCloseFilter();
                Assert.IsFalse(grid.GuiTestFilterPopupOpen, "Esc/外点关闭弹层");
            }
            finally { win.Close(); }
        }

        /// <summary>
        /// 弹层必须活在主窗口可视树里（装饰层浮层），不能再用 Popup：Popup 是独立无主 HWND，
        /// 输入法候选框会贴屏幕左上角而不是操作数输入框附近（2026-10-30 用户实测）。
        /// </summary>
        [Test]
        public void FilterPopup_LivesInMainWindow_SameHwnd_ForImePositioning()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(150);
                Assert.IsTrue(grid.GuiTestFilterPopupOpen);
                var shell = grid.GuiTestFilterPopupRoot as SW.FrameworkElement;
                Assert.IsNotNull(shell, "弹层壳存在");
                Assert.AreSame(SW.PresentationSource.FromVisual(grid), SW.PresentationSource.FromVisual(shell),
                    "弹层与网格同一个窗口（同一 HWND）——IME 候选框才能跟着输入框定位");

                var pos = shell.TransformToAncestor(win).Transform(new SW.Point(0, 0));
                Assert.Greater(pos.Y, 10, "弹层落在列头下方（不是窗口左上角）");
                Assert.LessOrEqual(pos.X + shell.RenderSize.Width, grid.ActualWidth + 1, "弹层不越出内容区右缘");
                Assert.Greater(pos.X, 0, "弹层右缘对齐锚点列（不入负坐标）");

                // 外点关闭（替代 Popup.StaysOpen=false）：窗口上任何一处 PreviewMouseDown 都收回弹层
                if (Mouse.PrimaryDevice != null)
                {
                    win.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = SW.UIElement.PreviewMouseDownEvent });
                    Pump(60);
                    Assert.IsFalse(grid.GuiTestFilterPopupOpen, "点壳外收起弹层");
                }
            }
            finally { grid.GuiTestCloseFilter(); win.Close(); }
        }

        /// <summary>
        /// 网格不在窗口原点时（实际宿主：结果区嵌在页签/分栏里），弹层仍要贴着所点列头——
        /// 装饰层浮层在 ArrangeOverride 里的坐标系还不是网格坐标，踩过整体偏移一个网格原点的坑。
        /// </summary>
        [Test]
        public void FilterPopup_FollowsColumnHeader_WhenGridOffsetInsideWindow()
        {
            var grid = BuildSample();
            grid.Columns[0].Width = new SWC.DataGridLength(160);
            grid.Columns[1].Width = new SWC.DataGridLength(220);
            var host = new SWC.Grid();
            host.ColumnDefinitions.Add(new SWC.ColumnDefinition { Width = new SW.GridLength(120) });
            host.ColumnDefinitions.Add(new SWC.ColumnDefinition { Width = new SW.GridLength(1, SW.GridUnitType.Star) });
            host.RowDefinitions.Add(new SWC.RowDefinition { Height = new SW.GridLength(90) });
            host.RowDefinitions.Add(new SWC.RowDefinition { Height = new SW.GridLength(1, SW.GridUnitType.Star) });
            SWC.Grid.SetColumn(grid, 1);
            SWC.Grid.SetRow(grid, 1);
            host.Children.Add(grid);
            var win = Host(host, 700, 420);
            try
            {
                var col = grid.Columns[1];
                grid.GuiTestOpenFilter(col);
                Pump(150);
                var shell = (SW.FrameworkElement)grid.GuiTestFilterPopupRoot;
                var header = grid.GuiTestHeaderOf(col);
                var shellPos = shell.TransformToAncestor(win).Transform(new SW.Point(0, 0));
                var headPos = header.TransformToAncestor(win).Transform(new SW.Point(0, 0));

                Assert.AreEqual(300, shell.RenderSize.Width, 1.0, "弹层按自然宽（不被内容区误夹窄）");
                Assert.GreaterOrEqual(shellPos.Y, headPos.Y + header.ActualHeight - 4, "弹层不压到列头文字上");
                Assert.LessOrEqual(shellPos.Y, headPos.Y + header.ActualHeight + 6, "弹层紧贴列头下沿（含网格自身偏移）");
                double shellRight = shellPos.X + shell.RenderSize.Width;
                Assert.LessOrEqual(shellRight, headPos.X + header.ActualWidth + 2.5, "弹层不越过列头右缘");
                Assert.Greater(shellRight, headPos.X + header.ActualWidth - 30, "右缘贴近列头右缘（对齐漏斗）");
            }
            finally { grid.GuiTestCloseFilter(); win.Close(); }
        }

        /// <summary>
        /// 实际宿主形态：结果区贴在窗口底边。弹层照旧落在列头下方、按剩余高度收缩（值清单滚动），
        /// 不能因为下方塞不下整块菜单就翻到列头上方盖住 SQL 编辑器（2026-10-30 用户实测）。
        /// </summary>
        [Test]
        public void FilterPopup_FitsBelowHeader_AndScrolls_WhenResultPaneSitsAtWindowBottom()
        {
            var rows = Enumerable.Range(0, 40).Select(i => new[] { "v" + i, "b" }).ToArray();
            var grid = Build(ColsAB, rows);
            grid.Columns[0].Width = new SWC.DataGridLength(200);
            grid.Columns[1].Width = new SWC.DataGridLength(120);
            var host = new SWC.Grid();
            host.RowDefinitions.Add(new SWC.RowDefinition { Height = new SW.GridLength(1, SW.GridUnitType.Star) });
            host.RowDefinitions.Add(new SWC.RowDefinition { Height = new SW.GridLength(260) });
            SWC.Grid.SetRow(grid, 1);
            host.Children.Add(grid);
            var win = Host(host, 700, 620);
            try
            {
                var col = grid.Columns[0];
                grid.GuiTestOpenFilter(col);
                Pump(150);
                var shell = (SW.FrameworkElement)grid.GuiTestFilterPopupRoot;
                var header = grid.GuiTestHeaderOf(col);
                var shellPos = shell.TransformToAncestor(win).Transform(new SW.Point(0, 0));
                var headPos = header.TransformToAncestor(win).Transform(new SW.Point(0, 0));
                var contentPos = host.TransformToAncestor(win).Transform(new SW.Point(0, 0));

                Assert.GreaterOrEqual(shellPos.Y, headPos.Y + header.ActualHeight - 4, "弹层仍在列头下方，不翻上去盖编辑器");
                Assert.LessOrEqual(shellPos.Y, headPos.Y + header.ActualHeight + 6, "弹层紧贴列头下沿");
                double shellBottom = shellPos.Y + shell.RenderSize.Height;
                double contentBottom = contentPos.Y + host.ActualHeight;
                Assert.LessOrEqual(shellBottom, contentBottom + 1, "弹层不越出窗口底边");
                Assert.Greater(shellBottom, contentBottom - 12, "下方空间不够时贴着窗口底边收缩（值清单滚动），不是缩成一小块");
                Assert.GreaterOrEqual(shell.RenderSize.Height, 199, "压矮也留住值清单的底线高度");
            }
            finally { grid.GuiTestCloseFilter(); win.Close(); }
        }

        // ── 条件过滤（>,<,between…） ──

        [Test]
        public void Condition_NumericOperators_CompareNumerically()
        {
            var grid = Build(new[] { "N" },
                new[] { "1" }, new[] { "2" }, new[] { "3" }, new[] { "9" }, new[] { "10" }, new[] { "100" }, new[] { "abc" });
            var col = grid.Columns[0];

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Gt, "9");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, ">9 只留 10/100（按数值，不按字典序）");
            Assert.AreEqual("Gt|9|", grid.GuiTestConditionText(col), "条件落盘可回读");
            Assert.AreEqual(ColorOf(SqlTheme.AccentBrush), ColorOf(grid.GuiTestFunnelStroke(col)), "条件生效=漏斗亮");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Ge, "9");
            Assert.AreEqual(3, grid.GuiTestVisibleRows, ">=9 含端点");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Lt, "2");
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "<2 只剩 1（abc 不可比不命中）");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Eq, "9");
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "=9");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Ne, "9");
            Assert.AreEqual(6, grid.GuiTestVisibleRows, "<>9 = 其余 5 个数字 + 不可比的 abc");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Gt, null);
            Assert.AreEqual(7, grid.GuiTestVisibleRows, "无操作数=条件不生效");
            Assert.AreEqual("", grid.GuiTestConditionText(col), "无效条件不落盘");
            Assert.AreEqual(ColorOf(SqlTheme.TextTertiary), ColorOf(grid.GuiTestFunnelStroke(col)), "无效条件不亮漏斗");
        }

        [Test]
        public void Condition_Between_Inclusive_AndTextRange()
        {
            var grid = Build(new[] { "N", "T" },
                new[] { "1", "a" }, new[] { "2", "b" }, new[] { "3", "c" }, new[] { "4", "d" }, new[] { "5", "e" });
            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Between, "2", "4");
            Assert.AreEqual(3, grid.GuiTestVisibleRows, "介于 2..4 含两端");
            Assert.AreEqual("Between|2|4", grid.GuiTestConditionText(grid.Columns[0]));

            grid.GuiTestSetCondition(grid.Columns[1], SqlResultGrid.FilterOp.Between, "b", "d");
            Assert.AreEqual(3, grid.GuiTestVisibleRows, "文本介于 b..d 保序含端点（两列条件 AND）");

            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Between, "2", null);
            Assert.AreEqual(3, grid.GuiTestVisibleRows, "介于缺上界=无效，列 1 条件仍生效");
            Assert.AreEqual("", grid.GuiTestConditionText(grid.Columns[0]), "无效 between 不落盘");

            grid.GuiTestSetCondition(grid.Columns[1], SqlResultGrid.FilterOp.Between, null, null);
            Assert.AreEqual(5, grid.GuiTestVisibleRows, "条件全清=全部行");
        }

        [Test]
        public void Condition_ContainsAndNotContains_CaseInsensitive()
        {
            var grid = Build(new[] { "S" },
                new[] { "Alpha" }, new[] { "beta" }, new[] { "gamma" }, new[] { "ALPHABET" });
            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Contains, "alpha");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "包含不区分大小写");
            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.NotContains, "alpha");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "不包含只剩 beta/gamma");
        }

        [Test]
        public void Condition_CombinesWithValueList_ByAnd()
        {
            var grid = Build(new[] { "N" },
                new[] { "1" }, new[] { "2" }, new[] { "3" }, new[] { "10" });
            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Gt, "2");
            grid.GuiTestSetFilter(grid.Columns[0], "1", "3", "10");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "值清单 ∩ 条件（1 被条件挡掉）");
            Assert.IsTrue(grid.GuiTestIsFiltered(grid.Columns[0]), "任一通道生效即算过滤");

            grid.GuiTestSetFilter(grid.Columns[0], "1", "2", "3", "10");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "值清单全选只撤值通道，条件仍在");
            Assert.AreEqual("Gt|2|", grid.GuiTestConditionText(grid.Columns[0]), "条件不受值清单影响");

            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Gt, "");
            Assert.AreEqual(4, grid.GuiTestVisibleRows, "清条件（值清单已全选）=全部行");
        }

        [Test]
        public void Condition_DateValues_UseDateComparison()
        {
            var grid = Build(new[] { "D" },
                new[] { "2026-01-15" }, new[] { "2026-06-01" }, new[] { "2025-12-31" }, new[] { "not a date" });
            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Gt, "2026-01-01");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "日期按时间比较（ISO 文本）");
            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Between, "2026-01-01", "2026-12-31");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "日期介于含端点");
        }

        [Test]
        public void ConditionPopup_OperatorList_LiveApply_AndClear()
        {
            var grid = BuildSample();   // A: 1,2,3
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(150);
                Assert.IsTrue(grid.GuiTestFilterPopupOpen);
                Assert.AreEqual("数字筛选", grid.GuiTestPopupOperatorLabel, "默认无条件=按列类型显示筛选菜单标题");
                Assert.IsFalse(grid.GuiTestPopupOperandAVisible, "未选操作符不显示值输入");
                Assert.IsFalse(grid.GuiTestPopupOperatorFlyoutOpen);

                grid.GuiTestPopupClickOperatorButton();
                Assert.IsTrue(grid.GuiTestPopupOperatorFlyoutOpen, "点「数字筛选」展开操作符下拉");
                Assert.AreEqual(12, grid.GuiTestPopupOperatorCount, "12 个操作符（清单里不再塞「无（清除条件）」）");
                var labels = grid.GuiTestPopupOperatorLabels();
                Assert.AreEqual("等于", labels[0], "首项=等于");
                Assert.AreEqual("大于", labels[2], "顺序：=、<>、>、>=、<、<=、between…");
                Assert.AreEqual("前 N 项", labels[7], "数字预设=前 N 项");
                Assert.AreEqual("不为空", labels[11], "NULL 条件在数字列也可用");
                CollectionAssert.AreEqual(new[] { "比较", "统计", "空值" }, grid.GuiTestPopupOperatorGroups(),
                    "分组小标题：比较/统计/空值（Excel 子菜单口径）");
                Assert.IsFalse(grid.GuiTestPopupTextHintVisible, "数字列不显示区分大小写/通配符行");
                grid.GuiTestPopupClickOperatorButton();
                Assert.IsFalse(grid.GuiTestPopupOperatorFlyoutOpen, "再点收起");

                grid.GuiTestPopupClickOperatorButton();
                grid.GuiTestPopupChooseOperator(3);   // 大于
                Assert.IsFalse(grid.GuiTestPopupOperatorFlyoutOpen, "选完收起列表");
                Assert.AreEqual("大于", grid.GuiTestPopupOperatorLabel, "菜单行短名（长名会把操作数挤窄）");
                Assert.IsTrue(grid.GuiTestPopupOperandAVisible, "选操作符后出现值输入");
                Assert.IsFalse(grid.GuiTestPopupOperandBVisible, "单值条件不显示上界");

                grid.GuiTestPopupSetOperands("1", null);
                Pump(60);
                Assert.AreEqual(2, grid.GuiTestVisibleRows, "输入 1 即时过滤（>1 = 2,3）");
                Assert.AreEqual("Gt|1|", grid.GuiTestConditionText(grid.Columns[0]));
                StringAssert.Contains("条件", grid.GuiTestPopupFooterText, "页脚标注条件通道");
                Assert.AreEqual(ColorOf(SqlTheme.AccentBrush), ColorOf(grid.GuiTestPopupOperatorBrush),
                    "条件生效=菜单标题转强调色");

                grid.GuiTestPopupChooseOperator(7);   // 介于
                Assert.IsTrue(grid.GuiTestPopupOperandBVisible, "介于显示两个值");
                Assert.AreEqual("", grid.GuiTestConditionText(grid.Columns[0]), "缺上界=条件暂不生效");
                grid.GuiTestPopupSetOperands("1", "2");
                Pump(60);
                Assert.AreEqual(2, grid.GuiTestVisibleRows, "介于 1..2 = 1,2");
                Assert.AreEqual("Between|1|2", grid.GuiTestConditionText(grid.Columns[0]));

                grid.GuiTestPopupChooseOperator(0);
                Pump(60);
                Assert.AreEqual("", grid.GuiTestConditionText(grid.Columns[0]), "算子归零=条件移除");
                Assert.AreEqual(3, grid.GuiTestVisibleRows, "条件清掉后全部行");
                Assert.AreEqual("数字筛选", grid.GuiTestPopupOperatorLabel);
            }
            finally { win.Close(); }
        }

        [Test]
        public void ConditionPopup_OperatorDropdown_GroupsShortNames_AndPresetsHideOperand()
        {
            var grid = Build(new[] { "d" }, new[] { "2026-10-01" }, new[] { "2026-01-01" });
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(150);
                grid.GuiTestPopupClickOperatorButton();
                CollectionAssert.AreEqual(
                    new[] { "等于", "不等于", "早于", "晚于", "介于", "今天", "昨天", "最近 7 天", "本月", "今年", "为空", "不为空" },
                    grid.GuiTestPopupOperatorLabels(), "日期列算子=短中文名（早于/晚于），无英文无符号");
                CollectionAssert.AreEqual(new[] { "比较", "常用日期", "空值" }, grid.GuiTestPopupOperatorGroups());
                Assert.IsTrue(grid.GuiTestPopupOperatorLabels().All(l => l.IndexOfAny(new[] { '(', '（' }) < 0),
                    "下拉不再混排英文/括号（旧「大于 (>)」式长名）");

                grid.GuiTestPopupChooseOperator(6);   // 今天
                Assert.IsFalse(grid.GuiTestPopupOperatorFlyoutOpen, "选完收起下拉");
                Assert.AreEqual("今天", grid.GuiTestPopupOperatorLabel);
                Assert.IsFalse(grid.GuiTestPopupOperandAVisible, "预设算子不需要操作数");
                Assert.IsTrue(grid.GuiTestPopupNoValueHintVisible, "行内提示「无需输入值」");

                grid.GuiTestPopupChooseOperator(4);   // 晚于
                Assert.IsTrue(grid.GuiTestPopupOperandAVisible);
                Assert.IsFalse(grid.GuiTestPopupOperandBVisible);
                Assert.IsFalse(grid.GuiTestPopupNoValueHintVisible, "带值算子收起提示");

                grid.GuiTestPopupChooseOperator(5);   // 介于
                Assert.IsTrue(grid.GuiTestPopupOperandAVisible);
                Assert.IsTrue(grid.GuiTestPopupOperandBVisible, "介于=下界/上界两框");
                Assert.IsFalse(grid.GuiTestPopupNoValueHintVisible);
            }
            finally { win.Close(); }
        }

        [Test]
        public void ConditionPopup_SeedsExistingCondition_Between()
        {
            var grid = BuildSample();
            grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Between, "1", "2");
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(150);
                Assert.AreEqual("介于", grid.GuiTestPopupOperatorLabel, "弹层回填操作符（短名）");
                Assert.AreEqual("1", grid.GuiTestPopupOperandTextA, "回填下界");
                Assert.AreEqual("2", grid.GuiTestPopupOperandTextB, "回填上界");
                Assert.IsTrue(grid.GuiTestPopupOperandBVisible, "介于显示上界");
                StringAssert.Contains("条件", grid.GuiTestPopupFooterText);

                Assert.IsFalse(grid.GuiTestPopupValueAreaVisible, "只有条件时搜索/(全选)/值清单整块收起");

                grid.GuiTestPopupSetOperands("1", "");
                Pump(60);
                Assert.AreEqual(3, grid.GuiTestVisibleRows, "清空上界=条件撤销");
                Assert.AreEqual("", grid.GuiTestConditionText(grid.Columns[0]));
                Assert.IsFalse(grid.GuiTestPopupValueAreaVisible, "算子还选着=值区继续收起（选了自定义过滤就不看值清单）");

                grid.GuiTestPopupChooseOperator(0);   // 算子归零=回到值清单
                Pump(60);
                Assert.IsTrue(grid.GuiTestPopupValueAreaVisible, "撤销算子后值区恢复");
            }
            finally { win.Close(); }
        }

        [Test]
        public void ConditionPopup_ClearButton_ResetsValuesAndCondition()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Gt, "1");
                grid.GuiTestSetFilter(grid.Columns[0], "2", "3");
                Assert.AreEqual(2, grid.GuiTestVisibleRows);

                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(120);
                grid.GuiTestPopupClearAll();
                Pump(60);
                Assert.AreEqual(3, grid.GuiTestVisibleRows, "清除筛选=值与条件全清");
                Assert.AreEqual("", grid.GuiTestConditionText(grid.Columns[0]));
                Assert.AreEqual("数字筛选", grid.GuiTestPopupOperatorLabel);
                Assert.AreEqual("3 / 3", grid.GuiTestPopupFooterText, "页脚恢复为纯值统计");
                Assert.IsTrue(grid.GuiTestPopupAllCheckState, "值全勾=(全选) 复位");
            }
            finally { win.Close(); }
        }

        [Test]
        public void ConditionPopup_ActivatingCondition_HidesValueArea()
        {
            var grid = BuildSample();   // A: 1,2,3
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(150);
                Assert.IsTrue(grid.GuiTestPopupValueAreaVisible, "无条件=搜索/(全选)/值清单正常显示");

                grid.GuiTestPopupChooseOperator(3);   // 大于
                Pump(60);
                Assert.IsFalse(grid.GuiTestPopupValueAreaVisible, "选完算子立即收起值区（不必等操作数填完）");
                Assert.AreEqual("条件", grid.GuiTestPopupFooterText, "条件待填时页脚只标条件（值计数已让位）");
                grid.GuiTestPopupSetOperands("1", null);
                Pump(60);
                Assert.AreEqual("Gt|1|", grid.GuiTestConditionText(grid.Columns[0]), "条件已生效");
                Assert.IsFalse(grid.GuiTestPopupValueAreaVisible, "条件生效=搜索/(全选)/值清单整块收起（用户裁定 2026-10-30）");
                Assert.IsTrue(grid.GuiTestPopupAllCheckState, "值勾选归全选（只留条件）");

                grid.GuiTestPopupChooseOperator(0);   // 算子归零=条件移除
                Pump(60);
                Assert.AreEqual("", grid.GuiTestConditionText(grid.Columns[0]));
                Assert.IsTrue(grid.GuiTestPopupValueAreaVisible, "取消条件=值区恢复显示");
            }
            finally { win.Close(); }
        }

        [Test]
        public void ConditionPopup_ActivationClearsValueChannel()
        {
            var grid = Build(new[] { "N" }, new[] { "1" }, new[] { "2" }, new[] { "3" }, new[] { "10" });
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(150);
                grid.GuiTestPopupCheckValue("10", false);
                Pump(60);
                Assert.AreEqual(3, grid.GuiTestVisibleRows, "值勾选先挡掉 10");

                grid.GuiTestPopupChooseOperator(3);   // 大于
                grid.GuiTestPopupSetOperands("2", null);
                Pump(80);
                Assert.IsTrue(grid.GuiTestPopupAllCheckState, "条件接管后勾选归全选");
                Assert.AreEqual(2, grid.GuiTestVisibleRows,
                    "值通道已清零：>2 只剩 3、10（10 不再被勾选挡掉）");
                Assert.AreEqual("4 / 4 · 条件", grid.GuiTestPopupFooterText);
            }
            finally { win.Close(); }
        }

        // ── 表头漏斗显隐 / 位置 ──

        [Test]
        public void HeaderFunnel_HiddenUntilHoverOrFiltered_AndSitsAtRightEdge()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                var colA = grid.Columns[0];
                var colB = grid.Columns[1];
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestFunnelVisibility(colA), "平时收起（不占列宽、不显形）");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestFunnelVisibility(colB));

                grid.GuiTestHoverColumn(colA);
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestFunnelVisibility(colA), "鼠标在该列区域=显形");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestFunnelVisibility(colB), "别列不跟着显形");

                grid.GuiTestHoverColumn(null);
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestFunnelVisibility(colA), "移出=复位隐藏");

                grid.GuiTestSetFilter(colA, "1", "2");
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestFunnelVisibility(colA), "被过滤的列恒显形（不靠悬停）");

                grid.GuiTestOpenFilter(colB);
                Pump(120);
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestFunnelVisibility(colB), "弹层打开期间显形");
                grid.GuiTestCloseFilter();
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestFunnelVisibility(colB), "关弹层后复位隐藏");
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestFunnelVisibility(colA), "过滤态不受开关弹层影响");

                // 位置：漏斗贴列头最右缘（列头 Padding 右 6），落在列头右半区并垂直居中
                var header = grid.GuiTestHeaderOf(colA);
                Assert.IsNotNull(header, "列头容器已生成");
                var btn = grid.GuiTestFunnelButton(colA);
                Assert.AreEqual(SW.Visibility.Visible, btn.Visibility, "测位置时漏斗显形");
                var hb = header.TransformToAncestor(grid).TransformBounds(new SW.Rect(header.RenderSize));
                var bb = btn.TransformToAncestor(grid).TransformBounds(new SW.Rect(btn.RenderSize));
                Assert.AreEqual(hb.Right - 8, bb.Right, 1.5, "漏斗右缘贴列头最右（Padding 6 + 按钮留白 2）");
                Assert.Greater(bb.Left, hb.Left + hb.Width / 2, "漏斗在列头右半区，不压列名文字");
                Assert.AreEqual(hb.Top + (hb.Height - bb.Height) / 2, bb.Top, 1.5, "漏斗垂直居中");
            }
            finally { win.Close(); }
        }

        // ── 排序 ──

        private static string[] ColumnValues(SqlResultGrid grid)
        {
            var list = new List<string>();
            for (int i = 0; i < grid.Items.Count; i++) list.Add(grid.GuiTestRowValue(i, grid.Columns[0]));
            return list.ToArray();
        }

        private static void CollectTextContent(SW.DependencyObject root, List<string> into)
        {
            if (root == null || CollapsedInTree(root)) return;
            var tb = root as SWC.TextBlock;
            if (tb != null) into.Add(tb.Text);
            int n = SWM.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
                CollectTextContent(SWM.VisualTreeHelper.GetChild(root, i), into);
        }

        [Test]
        public void Sort_NumericAware_BlanksStayLast_BothDirections()
        {
            var grid = Build(new[] { "N" },
                new[] { "9" }, new[] { "10" }, new[] { "" }, new[] { "1" }, new[] { "2" });
            var col = grid.Columns[0];

            grid.GuiTestSort(col, false);
            CollectionAssert.AreEqual(new[] { "1", "2", "9", "10", "" }, ColumnValues(grid),
                "升序按数值（10 在 9 后），空值沉底");
            Assert.AreEqual("N asc", grid.GuiTestSortState);
            Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestSortArrowVisibility(col, false),
                "排序中的列箭头常显（不靠悬停）");
            Assert.AreEqual(ColorOf(SqlTheme.AccentBrush), ColorOf(grid.GuiTestSortArrowBrush(col, false)),
                "升序=上箭头强调色");
            Assert.AreEqual(ColorOf(SqlTheme.TextTertiary), ColorOf(grid.GuiTestSortArrowBrush(col, true)),
                "另一方向保持灰");

            grid.GuiTestSort(col, true);
            CollectionAssert.AreEqual(new[] { "10", "9", "2", "1", "" }, ColumnValues(grid),
                "降序按数值，空值仍沉底（负号不翻空值）");
            Assert.AreEqual(ColorOf(SqlTheme.AccentBrush), ColorOf(grid.GuiTestSortArrowBrush(col, true)),
                "降序=下箭头强调色");
            Assert.AreEqual(ColorOf(SqlTheme.TextTertiary), ColorOf(grid.GuiTestSortArrowBrush(col, false)));

            grid.GuiTestClearSort();
            CollectionAssert.AreEqual(new[] { "9", "10", "", "1", "2" }, ColumnValues(grid), "取消排序=原始行序");
            Assert.AreEqual("", grid.GuiTestSortState);
            Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestSortArrowVisibility(col, false),
                "未排序、未悬停=箭头隐藏");
        }

        [Test]
        public void HeaderClick_CyclesAscDescNone_WithSortArrows()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                var col = grid.Columns[0];
                var header = grid.GuiTestHeaderOf(col);
                Assert.IsNotNull(header, "列头容器已生成");
                Assert.AreEqual("", grid.GuiTestSortState, "初始未排序");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestSortArrowVisibility(col, false));

                header.RaiseEvent(new SW.RoutedEventArgs(ButtonBase.ClickEvent, header));
                Pump(80);
                Assert.AreEqual("A asc", grid.GuiTestSortState, "点一下=升序");
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestSortArrowVisibility(col, false), "升序箭头显形");

                header.RaiseEvent(new SW.RoutedEventArgs(ButtonBase.ClickEvent, header));
                Pump(80);
                Assert.AreEqual("A desc", grid.GuiTestSortState, "再点=降序");

                header.RaiseEvent(new SW.RoutedEventArgs(ButtonBase.ClickEvent, header));
                Pump(80);
                Assert.AreEqual("", grid.GuiTestSortState, "第三下=取消排序");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestSortArrowVisibility(col, false));
            }
            finally { win.Close(); }
        }

        [Test]
        public void HeaderSortArrows_HiddenUntilHoverOrSorted_SitLeftOfFunnel()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                var col = grid.Columns[0];
                var other = grid.Columns[1];
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestSortArrowVisibility(col, false), "↑ 平时隐藏");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestSortArrowVisibility(col, true), "↓ 平时隐藏");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestHeaderActionsVisibility(col),
                    "三个钮整层收起（不拿底色盖住列名）");

                grid.GuiTestHoverColumn(col);
                Pump(80);   // 叠加层显形后走一轮布局再量位置
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestSortArrowVisibility(col, false), "悬停=↑ 显形");
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestSortArrowVisibility(col, true), "悬停=↓ 显形");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestSortArrowVisibility(other, false), "别列不跟着显形");

                var header = grid.GuiTestHeaderOf(col);
                var hb = header.TransformToAncestor(grid).TransformBounds(new SW.Rect(header.RenderSize));
                var asc = grid.GuiTestSortArrowButton(col, false);
                var desc = grid.GuiTestSortArrowButton(col, true);
                var funnel = grid.GuiTestFunnelButton(col);
                var ab = asc.TransformToAncestor(grid).TransformBounds(new SW.Rect(asc.RenderSize));
                var db = desc.TransformToAncestor(grid).TransformBounds(new SW.Rect(desc.RenderSize));
                var fb = funnel.TransformToAncestor(grid).TransformBounds(new SW.Rect(funnel.RenderSize));
                Assert.Less(ab.Right, db.Left + 0.001, "上箭头在漏斗前方（左）");
                Assert.Less(db.Right, fb.Left + 0.001, "下箭头在漏斗前方（左）");
                Assert.AreEqual(hb.Right - 8, fb.Right, 1.5, "漏斗仍贴列头最右（Padding 6 + 留白 2）");

                // 再点同向=取消排序；排序中的列箭头不靠悬停也常显
                grid.GuiTestClickSortArrow(col, false);
                Assert.AreEqual("A asc", grid.GuiTestSortState, "点 ↑ =升序");
                grid.GuiTestHoverColumn(null);
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestSortArrowVisibility(col, false),
                    "排序中的列箭头常显");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestSortArrowVisibility(col, true),
                    "不悬停时只留当前方向那一个");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestFunnelVisibility(col), "未过滤未悬停=漏斗隐藏");

                grid.GuiTestClickSortArrow(col, false);
                Assert.AreEqual("", grid.GuiTestSortState, "再点同向=取消排序");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestSortArrowVisibility(col, false), "取消后箭头隐藏");
            }
            finally { win.Close(); }
        }

        [Test]
        public void Sort_CombinesWithFilter_AndHeaderArrowSorts()
        {
            var grid = Build(new[] { "N", "S" },
                new[] { "2", "b" }, new[] { "10", "a" }, new[] { "1", "c" }, new[] { "9", "d" });
            var win = Host(grid);
            try
            {
                grid.GuiTestSetFilter(grid.Columns[1], "a", "c", "d");   // b 行被滤掉
                Assert.AreEqual(3, grid.GuiTestVisibleRows, "过滤生效");

                grid.GuiTestClickSortArrow(grid.Columns[0], false);
                Pump(80);
                Assert.AreEqual("N asc", grid.GuiTestSortState);
                CollectionAssert.AreEqual(new[] { "1", "9", "10" }, ColumnValues(grid),
                    "排序只作用于过滤后的行，且按数值");
                Assert.AreEqual("1", RowAt(grid, 0).Header.ToString(), "行号跟随排序重排");
                Assert.AreEqual(3, grid.GuiTestVisibleRows, "排序不破坏过滤");
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestFunnelVisibility(grid.Columns[1]),
                    "过滤列漏斗仍亮着");
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestSortArrowVisibility(grid.Columns[0], false),
                    "排序列箭头常显");
            }
            finally { win.Close(); }
        }

        [Test]
        public void FilterPopup_NoSortRows_SortingLivesInHeader()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(150);
                Assert.IsTrue(grid.GuiTestFilterPopupOpen);
                var texts = new List<string>();
                CollectTextContent(grid.GuiTestFilterPopupRoot, texts);
                CollectionAssert.DoesNotContain("升序排序", texts, "弹层不再放排序行");
                CollectionAssert.DoesNotContain("降序排序", texts, "弹层不再放排序行");
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestSortArrowVisibility(grid.Columns[0], true),
                    "弹层打开期间表头箭头显形（与漏斗同逻辑）");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestSortArrowVisibility(grid.Columns[1], true),
                    "别列不动");

                grid.GuiTestClickSortArrow(grid.Columns[0], true);
                Pump(60);
                Assert.AreEqual("A desc", grid.GuiTestSortState, "表头箭头照常排序（弹层不拦）");
                CollectionAssert.AreEqual(new[] { "3", "2", "1" }, ColumnValues(grid));
                Assert.IsTrue(grid.GuiTestFilterPopupOpen, "排序不关弹层（排序已不在弹层里）");
            }
            finally { win.Close(); }
        }

        // ── Excel 式弹层：(全选) / 类型标题 ──

        [Test]
        public void FilterPopup_AllCheck_TogglesWholeList()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(120);
                Assert.IsTrue(grid.GuiTestPopupAllCheckState, "初始全选");

                grid.GuiTestPopupToggleAllCheck();   // 取消全选
                Pump(60);
                Assert.IsFalse(grid.GuiTestPopupAllCheckState);
                Assert.AreEqual(0, grid.GuiTestVisibleRows, "全部取消=没有行");

                grid.GuiTestToggleFilterItem(1, true);   // 单独勾一个
                Pump(60);
                Assert.IsFalse(grid.GuiTestPopupAllCheckState, "部分勾选=全选态为否");
                Assert.AreEqual(1, grid.GuiTestVisibleRows);

                grid.GuiTestPopupToggleAllCheck();   // 再全选
                Pump(60);
                Assert.IsTrue(grid.GuiTestPopupAllCheckState);
                Assert.AreEqual(3, grid.GuiTestVisibleRows);
            }
            finally { win.Close(); }
        }

        [Test]
        public void FilterPopup_MenuLabel_FollowsColumnType()
        {
            var grid = Build(new[] { "N", "S", "D" },
                new[] { "1", "x", "2026-01-01" }, new[] { "2", "y", "2026-02-01" });
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(90);
                Assert.AreEqual("数字筛选", grid.GuiTestPopupMenuLabel);
                grid.GuiTestCloseFilter();

                grid.GuiTestOpenFilter(grid.Columns[1]);
                Pump(90);
                Assert.AreEqual("文本筛选", grid.GuiTestPopupMenuLabel);
                grid.GuiTestCloseFilter();

                grid.GuiTestOpenFilter(grid.Columns[2]);
                Pump(90);
                Assert.AreEqual("日期筛选", grid.GuiTestPopupMenuLabel);
            }
            finally { win.Close(); }
        }

        // ── 角全选钮 ──

        [Test]
        public void CornerSelectAllButton_ThemedAndSelectsAll()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                var btn = FindSelectAllButton(grid);
                Assert.IsNotNull(btn, "HeadersVisibility=All 时左上角全选钮存在（主题模板无 x:Name，按命令识别）");
                Assert.AreSame(grid.GuiTestCornerStyle, btn.Style, "角钮已换成本网格主题模板（显式 Style 压过隐式资源）");
                var cornerBg = btn.Template.FindName("CornerBg", btn) as SWC.Border;
                Assert.IsNotNull(cornerBg, "角钮模板根 Border 已实例化");
                Assert.AreEqual(ColorOf(SqlTheme.TableHeaderBg), ColorOf(cornerBg.Background), "角钮底=表头灰");
                var cmd = btn.Command as RoutedCommand;
                Assert.IsNotNull(cmd, "角钮命令=DataGrid 全选命令");
                grid.Focus();
                cmd.Execute(null, btn);
                Pump(80);
                Assert.AreEqual(6, grid.SelectedCells.Count, "角钮点击=全选");
            }
            finally { win.Close(); }
        }

        // ── 快速筛选（顶部搜索条：所有列 / 空格 AND / 200ms 去抖）──

        [Test]
        public void QuickFilter_MultiTerms_AcrossColumns_AndDebounced()
        {
            var grid = Build(new[] { "N", "S" },
                new[] { "1", "alpha" },
                new[] { "2", "beta" },
                new[] { "10", "alpha beta" },
                new[] { "3", "gamma" });

            grid.GuiTestQuickFilter("ALPHA", true);
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "单关键词命中任一列（不区分大小写）");
            Assert.IsTrue(grid.GuiTestHasActiveFilters);
            Assert.AreEqual("ALPHA", grid.GuiTestQuickFilterText, "输入原样保留（回显大小写）");

            grid.GuiTestQuickFilter("alpha beta", true);
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "空格分词 = AND（同一行各词都要命中）");

            grid.GuiTestQuickFilter("", true);
            Assert.AreEqual(4, grid.GuiTestVisibleRows, "清空恢复全部");

            grid.GuiTestQuickFilter("gam", false);
            Assert.AreEqual(4, grid.GuiTestVisibleRows, "输入后先不过滤（200ms 去抖）");
            Pump(350);
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "去抖后生效（只留 gamma）");

            grid.GuiTestQuickFilter("", true);
            grid.GuiTestSetFilter(grid.Columns[0], "1", "10");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "列筛选单独生效");

            grid.GuiTestQuickFilter("a", true);
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "快速筛选与列筛选叠加（1 alpha / 10 alpha beta）");
        }

        // ── 值清单：NULL/空串分离 + 出现次数 + 高基数截断 ──

        [Test]
        public void FilterPopup_ValueRows_ShowCounts_AndNullVsBlankLabels()
        {
            var grid = Build(new[] { "A" },
                new[] { "a" }, new[] { "a" }, new[] { "b" }, new string[] { null }, new[] { "" });
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(120);
                Assert.AreEqual(4, grid.GuiTestPopupItemCount, "NULL/空串/a/b 四个值");
                Assert.AreEqual("(NULL)", grid.GuiTestPopupItemLabel(0));
                Assert.AreEqual("1", grid.GuiTestPopupItemCountText(0), "每行显示出现次数");
                Assert.AreEqual("(空字符串)", grid.GuiTestPopupItemLabel(1));
                Assert.AreEqual("1", grid.GuiTestPopupItemCountText(1));
                Assert.AreEqual("a", grid.GuiTestPopupItemLabel(2));
                Assert.AreEqual("2", grid.GuiTestPopupItemCountText(2));

                var labels = new List<string>();
                CollectCheckBoxContent(grid.GuiTestFilterPopupRoot, labels);
                CollectionAssert.AreEquivalent(new[] { "(全选)", "(NULL)", "(空字符串)", "a", "b" }, labels,
                    "NULL 与空串在清单里分开呈现");

                grid.GuiTestToggleFilterItem(0, false);   // 去掉 NULL
                Pump(60);
                Assert.AreEqual(4, grid.GuiTestVisibleRows, "只挡 NULL 行（空串行仍在）");
            }
            finally { win.Close(); }
        }

        [Test]
        public void FilterPopup_HighCardinality_ListsAllValues_NoCap()
        {
            var rows = new List<string[]>();
            for (int i = 0; i < 1005; i++) rows.Add(new[] { "v" + i.ToString("D4") });
            var grid = Build(new[] { "A" }, rows.ToArray());
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(150);
                Assert.AreEqual(1005, grid.GuiTestPopupItemCount, "唯一值全部列出（不再 1000 封顶）");
                Assert.AreEqual("v1004", grid.GuiTestPopupItemLabel(1004), "第 1000 项之后的值也在清单里");
            }
            finally { win.Close(); }
        }

        // ── 文本算子：开头/结尾 + 通配符 + 区分大小写 ──

        [Test]
        public void Condition_TextOperators_Wildcards_BeginsEnds_MatchCase()
        {
            var grid = Build(new[] { "T" },
                new[] { "Apple" }, new[] { "apple" }, new[] { "Apricot" }, new[] { "banana" });
            var col = grid.Columns[0];

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.BeginsWith, "ap");
            Assert.AreEqual(3, grid.GuiTestVisibleRows, "开头是 ap（不区分大小写）");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.BeginsWith, "ap", null, true);
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "区分大小写=只剩 apple");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.BeginsWith, "Ap*");
            Assert.AreEqual(3, grid.GuiTestVisibleRows, "通配符 * = Ap 开头任意（不区分大小写含 apple）");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.BeginsWith, "Ap*", null, true);
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "区分大小写通配符=Apple/Apricot");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.EndsWith, "*e");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "结尾是 e（Apple/apple）");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Contains, "?p*");
            Assert.AreEqual(3, grid.GuiTestVisibleRows, "? 单字符 + * 任意串");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Eq, "app%");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "% 也是通配符（等价 *）");
        }

        [Test]
        public void FilterPopup_TextColumn_ShowsMatchCaseAndWildcardHint()
        {
            var grid = Build(new[] { "T" }, new[] { "Apple" }, new[] { "apple" }, new[] { "banana" });
            var win = Host(grid);
            try
            {
                grid.GuiTestOpenFilter(grid.Columns[0]);
                Pump(120);
                Assert.AreEqual("文本筛选", grid.GuiTestPopupMenuLabel);
                Assert.IsFalse(grid.GuiTestPopupTextHintVisible, "未选文本条件时不占位");

                grid.GuiTestPopupClickOperatorButton();
                grid.GuiTestPopupChooseOperator(3);   // 包含
                Pump(60);
                Assert.AreEqual("包含", grid.GuiTestPopupOperatorLabel);
                Assert.IsTrue(grid.GuiTestPopupTextHintVisible, "文本条件=区分大小写/通配符行显形");

                grid.GuiTestPopupSetOperands("ap", null);
                Pump(60);
                Assert.AreEqual(2, grid.GuiTestVisibleRows, "包含 ap（不区分大小写：Apple/apple）");

                grid.GuiTestPopupSetMatchCase(true);
                Pump(60);
                Assert.AreEqual(1, grid.GuiTestVisibleRows, "区分大小写后只剩 apple");
                Assert.IsTrue(grid.GuiTestPopupMatchCase);
            }
            finally { win.Close(); }
        }

        // ── 日期预设 ──

        [Test]
        public void Condition_DatePresets_Today_Yesterday_Last7_ThisMonth_ThisYear()
        {
            var today = DateTime.Today;
            var days = new[] { today, today.AddDays(-1), today.AddDays(-6), today.AddDays(-7), today.AddDays(-40) };
            var grid = Build(new[] { "D" },
                days.Select(d => new[] { d.ToString("yyyy-MM-dd") }).ToArray());
            var col = grid.Columns[0];

            int InMonth = days.Count(d => d.Year == today.Year && d.Month == today.Month);
            int InYear = days.Count(d => d.Year == today.Year);

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Today, null);
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "今天");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Yesterday, null);
            Assert.AreEqual(1, grid.GuiTestVisibleRows, "昨天");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.Last7Days, null);
            Assert.AreEqual(3, grid.GuiTestVisibleRows, "最近 7 天=今天回溯 6 天（不含第 7 天前）");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.ThisMonth, null);
            Assert.AreEqual(InMonth, grid.GuiTestVisibleRows, "本月");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.ThisYear, null);
            Assert.AreEqual(InYear, grid.GuiTestVisibleRows, "今年");
        }

        // ── 数字预设：前 N 项 / 高于·低于平均值 ──

        [Test]
        public void Condition_NumberPresets_TopNAndAverages()
        {
            var grid = Build(new[] { "N" },
                new[] { "1" }, new[] { "2" }, new[] { "3" }, new[] { "4" }, new[] { "5" });
            var col = grid.Columns[0];

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.TopN, "2");
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "前 2 项=4、5");
            CollectionAssert.AreEquivalent(new[] { "4", "5" }, ColumnValues(grid));

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.AboveAvg, null);
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "大于平均值（3）=4、5");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.BelowAvg, null);
            Assert.AreEqual(2, grid.GuiTestVisibleRows, "小于平均值=1、2");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.TopN, "5");
            Assert.AreEqual(5, grid.GuiTestVisibleRows, "N 大于总行数=全部");

            grid.GuiTestSetCondition(col, SqlResultGrid.FilterOp.TopN, "0");
            Assert.AreEqual(5, grid.GuiTestVisibleRows, "非法 N=条件不生效");
            Assert.AreEqual("", grid.GuiTestConditionText(col));
        }

        // ── 表头清筛选 × / 漏斗提示 ──

        [Test]
        public void HeaderClearButton_VisibleWhenFilteredAndHovered_ClearsOnlyThatColumn()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                grid.GuiTestSetFilter(grid.Columns[0], "1");
                grid.GuiTestSetFilter(grid.Columns[1], "a");
                Assert.AreEqual(1, grid.GuiTestVisibleRows);

                grid.GuiTestHoverColumn(grid.Columns[0]);
                Assert.AreEqual(SW.Visibility.Visible, grid.GuiTestClearButtonVisibility(grid.Columns[0]),
                    "悬停被过滤列=清筛选 × 显形");
                Assert.AreEqual(SW.Visibility.Collapsed, grid.GuiTestClearButtonVisibility(grid.Columns[1]),
                    "别列不显形");

                grid.GuiTestClickHeaderClear(grid.Columns[0]);
                Pump(60);
                Assert.IsFalse(grid.GuiTestIsFiltered(grid.Columns[0]), "清掉该列筛选");
                Assert.IsTrue(grid.GuiTestIsFiltered(grid.Columns[1]), "别列筛选保留");

                grid.GuiTestSetCondition(grid.Columns[0], SqlResultGrid.FilterOp.Gt, "1");
                StringAssert.Contains("> 1", grid.GuiTestFilterTip(grid.Columns[0]), "漏斗提示=当前条件");
            }
            finally { win.Close(); }
        }

        // ── 右键：仅显示此值 / 排除此值 ──

        [Test]
        public void ContextMenu_FilterByCellValue_AndExclude()
        {
            var grid = BuildSample();
            var win = Host(grid);
            try
            {
                var cell = CellAt(grid, 1, 0);   // A=2
                Assert.IsNotNull(cell);
                grid.GuiTestRightClickCell(cell);
                Assert.AreEqual("A|2", grid.GuiTestContextTarget, "右键记录落点列/值");
                Assert.IsTrue(grid.GuiTestContextFilterEnabled);
                Assert.IsTrue(grid.GuiTestContextExcludeEnabled);

                grid.GuiTestClickContextFilterValue();
                Pump(60);
                Assert.AreEqual(1, grid.GuiTestVisibleRows, "仅显示此值=只剩该值行");
                Assert.IsTrue(grid.GuiTestIsFiltered(grid.Columns[0]));

                grid.GuiTestClearAllFilters();
                Pump(60);
                var cell2 = CellAt(grid, 0, 1);   // B=a
                grid.GuiTestRightClickCell(cell2);
                Assert.AreEqual("B|a", grid.GuiTestContextTarget);
                grid.GuiTestClickContextExcludeValue();
                Pump(60);
                Assert.AreEqual(2, grid.GuiTestVisibleRows, "排除此值=其余行");
            }
            finally { win.Close(); }
        }

        // ── 结果区固定状态条：行数 + chips + 清除全部 + 快速筛选框同步 ──

        private static SqlResultView BuildView(params string[][] rows)
        {
            var set = new SqlResultSet { Columns = ColsAB.ToList() };
            foreach (var r in rows) set.Rows.Add(r.ToList());
            var v = new SqlResultView();
            v.Show(new SqlBatchResult { Ok = true, ElapsedMs = 1, Sets = { set } }, "SELECT 1");
            return v;
        }

        [Test]
        public void ResultFrame_RowCountChips_ClearAll_AndQuickBoxSync()
        {
            var v = BuildView(
                new[] { "1", "a" },
                new[] { "2", "b" },
                new[] { "3", "c" });
            var win = Host(v);
            try
            {
                Assert.IsNotNull(v.GuiTestFirstFrame, "结果页基于 SqlResultFrame 壳");
                var bar = v.GuiTestStatusBar;
                var grid = (SqlResultGrid)v.GuiTestFirstGrid;
                Assert.AreEqual("3 行", bar.GuiTestRowCountText);
                Assert.IsFalse(bar.GuiTestClearAllVisible, "无筛选=不显示清除全部");
                Assert.AreEqual(0, bar.GuiTestChipVisualCount);

                grid.GuiTestSetFilter(grid.Columns[1], "a", "b");
                Assert.AreEqual("2 / 3 行", bar.GuiTestRowCountText, "状态条=可见 / 总");
                CollectionAssert.AreEqual(new[] { "B: 2 值" }, bar.GuiTestChipTexts(), "chip=列名+生效内容");
                Assert.IsTrue(bar.GuiTestClearAllVisible);

                bar.GuiTestClickClearAll();
                Pump(60);
                Assert.AreEqual("3 行", bar.GuiTestRowCountText);
                Assert.AreEqual(0, bar.GuiTestChipVisualCount);

                bar.GuiTestQuickBox.Text = "b";
                Pump(350);
                Assert.AreEqual(1, grid.GuiTestVisibleRows, "快速筛选框驱动网格");
                Assert.AreEqual("1 / 3 行", bar.GuiTestRowCountText);

                grid.GuiTestClearAllFilters();
                Assert.AreEqual("", bar.GuiTestQuickBox.Text, "外部清空回写输入框");
            }
            finally { win.Close(); }
        }

        [Test]
        public void ResultFrame_QuickFilterLivesInFixedStatusBar_NoExtraRow()
        {
            var v = BuildView(new[] { "1", "a" }, new[] { "2", "b" });
            var win = Host(v);
            try
            {
                var frame = v.GuiTestFirstFrame;
                var grid = v.GuiTestFirstGrid;
                var bar = v.GuiTestStatusBar;
                Assert.AreEqual(1, frame.RowDefinitions.Count, "结果页壳只剩网格一行");
                Assert.AreEqual(0, SWC.Grid.GetRow(grid), "网格吃满整块内容区");
                Assert.AreEqual(2, v.GuiTestStatusBarRow, "状态条固定为结果区第三行（页签/内容/状态条）");
                Assert.IsTrue(v.IsAncestorOf(bar), "状态条常驻结果区");
                Assert.IsTrue(bar.IsAncestorOf(bar.GuiTestQuickHost),
                    "快速筛选框收进固定状态条（不再单独占一行）");
                Assert.IsTrue(bar.IsAncestorOf(bar.GuiTestClearAllButton), "清除全部同在状态条");
                Assert.AreEqual(Visibility.Visible, bar.GuiTestQuickHost.Visibility, "结果页显示快速筛选");
            }
            finally { win.Close(); }
        }

        // ── 2026-11-03 用户裁定「把状态条固定；结果页才显示筛选所有列；完成毫秒放状态条」──

        [Test]
        public void StatusBar_FixedAcrossTabs_QuickFilterOnlyOnResultTabs()
        {
            var v = BuildView(new[] { "1", "a" });
            var win = Host(v);
            try
            {
                var bar = v.GuiTestStatusBar;
                Assert.AreEqual(Visibility.Visible, bar.GuiTestQuickHost.Visibility, "结果页显示快速筛选框");

                int msgTab = -1;
                for (int i = 0; i < v.GuiTestTabCount; i++)
                    if (v.GuiTestTabTitle(i) == "消息") msgTab = i;
                Assert.GreaterOrEqual(msgTab, 0, "结果批次带消息页");

                v.GuiTestActivateTab(msgTab);
                v.UpdateLayout();
                Assert.AreEqual(2, v.GuiTestStatusBarRow, "消息页状态条仍在第三行");
                Assert.AreEqual(Visibility.Visible, bar.Visibility, "消息页状态条固定显示");
                Assert.AreEqual(Visibility.Collapsed, bar.GuiTestQuickHost.Visibility, "消息页不显示快速筛选");
                Assert.AreEqual(Visibility.Collapsed, bar.GuiTestRowCountBlock.Visibility, "消息页不显示行数");
                Assert.AreEqual(Visibility.Collapsed, bar.GuiTestTopRightHost.Visibility, "消息页不显示 CSV/XLSX");

                v.GuiTestActivateTab(0);
                v.UpdateLayout();
                Assert.AreEqual(Visibility.Visible, bar.GuiTestQuickHost.Visibility, "切回结果页筛选框恢复");
                Assert.IsTrue(bar.GuiTestBoundTo((SqlResultGrid)v.GuiTestFirstGrid), "筛选绑定回结果页网格");
            }
            finally { win.Close(); }
        }

        [Test]
        public void StatusBar_ShowsExecText_OnAnyTab()
        {
            var v = BuildView(new[] { "1", "a" });
            var win = Host(v);
            try
            {
                var bar = v.GuiTestStatusBar;
                v.SetStatus("完成 42ms");
                Assert.AreEqual("完成 42ms", bar.GuiTestStatusText, "执行完成耗时落状态条");
                Assert.AreEqual(Visibility.Visible, bar.GuiTestStatusTextBlock.Visibility);

                int msgTab = -1;
                for (int i = 0; i < v.GuiTestTabCount; i++)
                    if (v.GuiTestTabTitle(i) == "消息") msgTab = i;
                v.GuiTestActivateTab(msgTab);
                Assert.AreEqual("完成 42ms", bar.GuiTestStatusText, "消息页也保留执行状态");

                v.Clear();
                Assert.AreEqual("", bar.GuiTestStatusText, "清空结果区时状态复位");
            }
            finally { win.Close(); }
        }

        [Test]
        public void StatusBar_ThinHeight_QuickBoxCompact()
        {
            var v = BuildView(new[] { "1", "a" });
            var win = Host(v);
            try
            {
                var bar = v.GuiTestStatusBar;
                v.UpdateLayout();
                bar.UpdateLayout();
                Assert.AreEqual(20, bar.ActualHeight, 0.5, "状态条压到 20px（2026-11-05 二轮再收：22→20）");
                Assert.AreEqual(18, bar.GuiTestQuickHost.ActualHeight, 0.5, "筛选框保持 18px 饱满（三轮：条收薄但框不跟缩——20 条内 18 框余 2px）");
                Assert.LessOrEqual(bar.GuiTestQuickBox.FontSize, 11.5, "筛选框字号 11.5（框高恢复同步回档）");
                var hostBottom = bar.GuiTestQuickHost.TranslatePoint(
                    new System.Windows.Point(0, bar.GuiTestQuickHost.ActualHeight), bar);
                Assert.LessOrEqual(hostBottom.Y, bar.ActualHeight + 0.5,
                    "框底边线落在条内（四轮修：竖直 Padding 归零前可用高 17px，18px 框底部溢出被裁——下框线/焦点蓝看不见）");

                int msgTab = -1;
                for (int i = 0; i < v.GuiTestTabCount; i++)
                    if (v.GuiTestTabTitle(i) == "消息") msgTab = i;
                v.GuiTestActivateTab(msgTab);
                v.UpdateLayout();
                Assert.AreEqual(20, bar.ActualHeight, 0.5, "消息页状态条同样薄，不塌陷");
            }
            finally { win.Close(); }
        }

        [Test]
        public void ResultFrame_ClearAllSitsRightAfterRowCount()
        {
            var v = BuildView(new[] { "1", "a" }, new[] { "2", "b" }, new[] { "3", "c" });
            var win = Host(v);
            try
            {
                var bar = v.GuiTestStatusBar;
                var grid = (SqlResultGrid)v.GuiTestFirstGrid;
                grid.GuiTestSetFilter(grid.Columns[1], "a");
                bar.UpdateLayout();
                Pump(60);
                Assert.IsTrue(bar.GuiTestClearAllVisible, "有筛选=显示清除全部");

                double rowRight = bar.GuiTestRowCountBlock.TranslatePoint(
                    new SW.Point(bar.GuiTestRowCountBlock.ActualWidth, 0), bar).X;
                double clearLeft = bar.GuiTestClearAllButton.TranslatePoint(new SW.Point(0, 0), bar).X;
                double chipLeft = bar.GuiTestChipPanel.TranslatePoint(new SW.Point(0, 0), bar).X;
                double exportLeft = bar.GuiTestTopRightHost.TranslatePoint(new SW.Point(0, 0), bar).X;
                Assert.GreaterOrEqual(clearLeft, rowRight, "清除全部紧贴行数之后");
                Assert.Less(clearLeft, chipLeft, "清除全部排在筛选 chips 之前");
                Assert.Less(clearLeft, exportLeft, "CSV/XLSX 仍占右端，清除全部不再贴右缘");
            }
            finally { win.Close(); }
        }

        [Test]
        public void CtrlShiftL_ClearsAllFilters_ElseFocusesQuickBox()
        {
            var v = BuildView(new[] { "1", "a" }, new[] { "2", "b" }, new[] { "3", "c" });
            var win = Host(v);
            try
            {
                var bar = v.GuiTestStatusBar;
                var grid = (SqlResultGrid)v.GuiTestFirstGrid;
                grid.GuiTestSetFilter(grid.Columns[0], "1");
                Assert.IsTrue(grid.GuiTestHasActiveFilters);

                grid.GuiTestRunFilterShortcut();
                Assert.IsFalse(grid.GuiTestHasActiveFilters, "有筛选时 Ctrl+Shift+L=全部清除");

                grid.GuiTestRunFilterShortcut();
                Pump(100);
                Assert.IsTrue(bar.GuiTestQuickBox.IsKeyboardFocused, "无筛选时聚焦快速筛选框");
            }
            finally { win.Close(); }
        }
    }
}

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 左栏树全行命中回归（2026-10-27 用户实录：右键连接点菜单弹不出）。默认主题模板的内容
    /// Border 贴头部内容宽，行空白区 InputHitTest=NULL——右键/点选/双击落空白全穿空
    /// （tools/dev/tree-menu-check.cs SendInput 实证：文字区菜单可弹、空白区不弹）。
    /// 修后语义：行任意横向位置（含右侧空白）都命中本行元素且视觉链归到 TreeViewItem——
    /// 右键到达挂菜单的元素=ContextMenu 正常弹出。真实 Window+Dispatcher 泵布局
    /// （无窗口手工 Measure/Arrange 的生成链不完整：嵌套子项不进视觉树）。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlTreeRowHitTests
    {
        private static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }

        private static Window ShowInWindow(object content)
        {
            var w = new Window
            {
                Title = "tree-hit-test",
                Width = 420,
                Height = 500,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,   // 屏外不闪用户
                Top = -32000,
                Content = content,
            };
            w.Show();
            Pump(250);
            return w;
        }
        private static TreeView TreeOf(SqlServerTree tree)
        {
            return typeof(SqlServerTree)
                .GetField("_tree", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(tree) as TreeView;
        }

        private static Style ItemStyleOf(SqlServerTree tree)
        {
            return typeof(SqlServerTree)
                .GetField("_itemStyle", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(tree) as Style;
        }

        /// <summary>命中点的视觉祖先链是否到达目标 TreeViewItem（=右键能到挂菜单的元素）。</summary>
        private static bool HitReachesItem(TreeViewItem item, System.Windows.IInputElement hit)
        {
            var node = hit as DependencyObject;
            while (node != null)
            {
                if (ReferenceEquals(node, item)) return true;
                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
            }
            return false;
        }

        [Test]
        public void RowBlankArea_HitTestable_AndReachesItem()
        {
            SqlTheme.Apply(false, null, null, null);
            var tree = new SqlServerTree(new SqlPaneState());
            tree.Refresh();
            var tv = TreeOf(tree);
            Assert.IsNotNull(tv, "内部 TreeView 反射取到");
            var style = ItemStyleOf(tree);
            Assert.IsNotNull(style, "全行命中样式已建");

            // 真实路径接线：档案条目（本机有档案时）必须带上自绘样式
            var realItem = tv.Items.Count > 0 ? tv.Items[0] as TreeViewItem : null;
            if (realItem != null)
                Assert.AreSame(style, realItem.Style, "MakeItem 产出的条目带自绘样式");

            // 不依赖本机档案表：手工条目挂同一样式验证命中语义
            var item = new TreeViewItem { Header = "srv-a/db-a", Style = style };
            item.ContextMenu = new ContextMenu();   // 挂菜单（右键目标存在性）
            tv.Items.Add(item);

            Window w = null;
            try
            {
                w = ShowInWindow(tree);
                tree.UpdateLayout();

                Console.WriteLine("diag: style=" + (item.Style != null) + " tplRoot=" +
                    (item.Template != null && item.Template.VisualTree != null ? item.Template.VisualTree.Type.Name : "?") +
                    " size=" + (int)item.ActualWidth + "x" + (int)item.ActualHeight +
                    " visChildren=" + VisualTreeHelper.GetChildrenCount(item));

                Assert.Greater(item.ActualWidth, 100, "条目应有整行宽（400 减边距）");
                Assert.Greater(item.ActualHeight, 0, "条目应有高度");

                // 右端空白（远离 Header 文本）：修前=NULL（点击穿空——右键菜单弹不出的根因）
                var hitBlank = item.InputHitTest(new Point(item.ActualWidth - 8, item.ActualHeight / 2.0));
                Assert.IsNotNull(hitBlank, "行右端空白必须可命中（默认模板贴内容宽=穿空根因）");
                Assert.IsTrue(HitReachesItem(item, hitBlank), "空白命中链归到 TreeViewItem（右键能到达菜单宿主）");

                // 文本区照旧命中
                var hitText = item.InputHitTest(new Point(20, item.ActualHeight / 2.0));
                Assert.IsNotNull(hitText, "文本区可命中");

                // 悬停/选中高亮元素在位（自绘模板结构完整性：rowBg 存在且全行宽——
                // factory 建的元素 Name 属性为空（名字只在模板 NameScope），须 Template.FindName）
                var rowBg = item.Template.FindName("rowBg", item) as Border;
                Assert.IsNotNull(rowBg, "自绘模板 rowBg 在位");
                Assert.LessOrEqual(Math.Abs(rowBg.ActualWidth - item.ActualWidth), 2.0,
                    "rowBg 全行宽（不是默认模板的贴内容宽）");
            }
            finally
            {
                if (w != null) w.Close();
            }
        }

        [Test]
        public void NestedIndent_UniformSixteenPerLevel()
        {
            SqlTheme.Apply(false, null, null, null);
            var tree = new SqlServerTree(new SqlPaneState());
            var tv = TreeOf(tree);
            var style = ItemStyleOf(tree);
            var parent = new TreeViewItem { Header = "level-0", Style = style };
            var child = new TreeViewItem { Header = "level-1", Style = style };
            parent.Items.Add(child);
            tv.Items.Add(parent);
            parent.IsExpanded = true;

            Window w = null;
            try
            {
                w = ShowInWindow(tree);
                tree.UpdateLayout();
                var childHost = parent.Template.FindName("ItemsHost", parent);
                Assert.IsNotNull(childHost, "子列 ItemsHost 在位（自绘模板）");
                Assert.IsTrue(child.IsArrangeValid && child.IsVisible, "子条目已渲染");

                // 缩进=两级 rowBg 原点差（条目元素本身都从 ItemsHost x=0 起——量条目原点恒为 0）
                var parentRow = parent.Template.FindName("rowBg", parent) as FrameworkElement;
                var childRow = child.Template.FindName("rowBg", child) as FrameworkElement;
                Assert.IsNotNull(parentRow, "父行 rowBg 在位");
                Assert.IsNotNull(childRow, "子行 rowBg 在位");
                double dx = childRow.TranslatePoint(new Point(0, 0), tv).X - parentRow.TranslatePoint(new Point(0, 0), tv).X;
                Assert.AreEqual(12.0, dx, 1.5, "每级均匀缩进 12px（2026-10-29 用户裁定：子图标比父图标缩进半个图标位置）");
            }
            finally
            {
                if (w != null) w.Close();
            }
        }

        [Test]
        public void ExpanderChevron_LineStyle_GuideLine_SelectedSemiBold()
        {
            SqlTheme.Apply(false, null, null, null);
            // 2026-10-28 二轮裁定（参 SSMS 式参考图）：展开符=细线 >，展开旋 90°=˅；展开子层
            // 左侧有纵向树线（x=父行展开符中线）；选中行字体稍加粗（SemiBold）。描边色走
            // ExpanderStroke 附加属性，未设行回退主题灰（Stroke 非空即绑定通）。
            var tree = new SqlServerTree(new SqlPaneState());
            tree.Refresh();
            var tv = TreeOf(tree);
            var style = ItemStyleOf(tree);
            var parent = new TreeViewItem { Header = "level-0", Style = style };
            var child = new TreeViewItem { Header = "level-1", Style = style };
            parent.Items.Add(child);
            tv.Items.Add(parent);

            Window w = null;
            try
            {
                w = ShowInWindow(tree);
                tree.UpdateLayout();

                var toggle = parent.Template.FindName("expander", parent) as System.Windows.Controls.Primitives.ToggleButton;
                Assert.IsNotNull(toggle, "展开钮 expander 在位（自绘模板）");
                // chev 在 ToggleButton 自己的模板 NameScope 里（外层条目模板触发器定位不到它）
                var chev = toggle.Template.FindName("chev", toggle) as System.Windows.Shapes.Path;
                Assert.IsNotNull(chev, "展开符 chev 在位（展开钮模板内）");
                Assert.IsNull(chev.Fill, "线条形（无填充——一轮的实心三角画法已退役）");
                Assert.IsNotNull(chev.Stroke, "展开符有描边（未设 ExpanderStroke 行=TargetNullValue 回退主题灰）");

                var rot = chev.RenderTransform as RotateTransform;
                Assert.IsNotNull(rot, "展开符带旋转变换（展开旋 90° 机制在位）");
                Assert.AreEqual(0.0, rot.Angle, 0.01, "折叠=> 朝右（0°）");
                parent.IsExpanded = true;
                Pump(80);
                Assert.AreEqual(90.0, ((RotateTransform)chev.RenderTransform).Angle, 0.01, "展开=˅ 朝下（旋 90°）");
                parent.IsExpanded = false;
                Pump(80);
                Assert.AreEqual(0.0, ((RotateTransform)chev.RenderTransform).Angle, 0.01, "再折叠回 > 朝右");

                // 树线：折叠不可见，展开可见，且 x 位置=展开符中线（~8.5px）
                var guide = parent.Template.FindName("guideLine", parent) as FrameworkElement;
                Assert.IsNotNull(guide, "树线 guideLine 在位（自绘模板）");
                Assert.AreEqual(Visibility.Collapsed, guide.Visibility, "折叠时树线隐藏");
                parent.IsExpanded = true;
                Pump(80);
                Assert.AreEqual(Visibility.Visible, guide.Visibility, "展开后树线可见");
                var guideX = guide.TranslatePoint(new Point(0, 0), tv).X;
                Assert.AreEqual(7.75, guideX + 0.5, 1.0, "树线中线=父三角左端点（尖角左侧，2026-10-29 三轮裁定）");
                parent.IsExpanded = false;
                Pump(80);
                Assert.AreEqual(Visibility.Collapsed, guide.Visibility, "再折叠树线隐藏");

                // 选中加粗只染本行头（2026-10-29 用户实录"子树展开的文字都会被加粗"：
                // FontWeight 可继承，挂条目上会流进子树——改挂本行 PART_Header 断根）
                parent.IsSelected = true;
                Pump(80);
                var pHdr = parent.Template.FindName("PART_Header", parent) as System.Windows.Controls.ContentPresenter;
                Assert.IsNotNull(pHdr, "本行头模板件在位");
                Assert.AreEqual(FontWeights.SemiBold, System.Windows.Documents.TextElement.GetFontWeight(pHdr),
                    "选中行头 SemiBold");
                parent.IsExpanded = true;
                Pump(80);
                var cHdr = child.Template.FindName("PART_Header", child) as System.Windows.Controls.ContentPresenter;
                Assert.IsNotNull(cHdr, "子行头模板件在位");
                Assert.AreEqual(FontWeights.Normal, System.Windows.Documents.TextElement.GetFontWeight(cHdr),
                    "子行头不随父选中加粗（继承断根）");
                Assert.IsTrue(FontWeights.Normal.Equals(child.FontWeight), "子条目字重不被父选中污染");
                parent.IsSelected = false;
                Pump(80);
                Assert.AreEqual(FontWeights.Normal, System.Windows.Documents.TextElement.GetFontWeight(pHdr),
                    "去选还原常规字重");
            }
            finally
            {
                if (w != null) w.Close();
            }
        }

        [Test]
        public void SubtleScrollBar_Installed_HorizontalDisabled()
        {
            SqlTheme.Apply(false, null, null, null);
            // 2026-10-28 用户裁定：左栏不要底部（横向）滚动条；纵向滚动条=ChatPanel 同款
            // 覆层细滚动条（16px 轨道、药丸滑块三态、最小滑块高 80）
            var tree = new SqlServerTree(new SqlPaneState());
            tree.Refresh();
            var tv = TreeOf(tree);
            Assert.AreEqual(ScrollBarVisibility.Disabled,
                System.Windows.Controls.ScrollViewer.GetHorizontalScrollBarVisibility(tv),
                "横向滚动条禁用（底部不出滚动条）");
            Assert.IsNotNull(tv.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)],
                "TreeView 资源里有隐式 ScrollBar 样式（覆层细滚动条）");
            Assert.AreEqual(160.0,
                tv.Resources[System.Windows.SystemParameters.VerticalScrollBarButtonHeightKey],
                "最小滑块高系统参数键已覆盖（80*2=160）");
        }

        [Test]
        public void EditorSubtleScrollBars_VerticalImplicit_HorizontalStyled()
        {
            SqlTheme.Apply(false, null, null, null);
            // 2026-10-28 用户裁定：编辑器也要 ChatPanel 同款滚动条——竖向隐式、横向 Loaded
            // 遍历显式套（隐式样式只能一份）。真实 Window 泵布局让 TextBox 模板展开出滚动条
            var ed = new TextBox
            {
                Width = 200,
                Height = 80,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Text = "SELECT * FROM something_quite_long_enough_to_overflow_the_viewport_width;\nGO",
            };
            WinAgent.Sql.Plugin.SqlSubtleScrollBar.InstallEditor(ed);
            var w = new Window
            {
                Width = 260, Height = 160,
                Content = ed,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000, Top = -32000,
            };
            try
            {
                w.Show();
                Pump(300);
                System.Windows.Controls.Primitives.ScrollBar hBar = null, vBar = null;
                Walk(ed, b =>
                {
                    var sb = b as System.Windows.Controls.Primitives.ScrollBar;
                    if (sb == null) return;
                    if (sb.Orientation == Orientation.Horizontal) hBar = sb;
                    else vBar = sb;
                });
                Assert.IsNotNull(vBar, "竖向滚动条在模板中");
                Assert.IsNotNull(hBar, "NoWrap 长行=横向滚动条在模板中");
                Assert.AreEqual(16.0, vBar.Width, 0.5, "竖向条宽=16 轨道列");
                Assert.IsNotNull(hBar.Style, "横向条已被 Loaded 遍历显式套样");
                Assert.AreEqual(16.0, hBar.Height, 0.5, "横向条高=16 轨道列");
            }
            finally
            {
                w.Close();
            }
        }

        [Test]
        public void Tree_FontStack_YaHeiFirst()
        {
            SqlTheme.Apply(false, null, null, null);
            // 2026-10-29 用户实录"子树英文尤其大写比中文大"：树/条目未设字体，西文走默认
            // Segoe UI（大写偏高）中文回落雅黑——树改挂中文优先字体栈（对齐 ChatFonts.Body）
            var tree = new SqlServerTree(new SqlPaneState());
            StringAssert.Contains("Microsoft YaHei", TreeOf(tree).FontFamily.Source,
                "树字体栈=雅黑优先（西文同走雅黑与中文等观感）");
        }

        [Test]
        public void Gutter_NumbersVisible_WhenScrolled()
        {
            if (!RenderProbe.RasterizerWorks)
                Assert.Ignore("环境不支持离屏像素取证（RenderTargetBitmap 空帧：远程会话断开/锁屏等）");
            SqlTheme.Apply(false, null, null, null);
            // 2026-10-29 用户实录"从某一行开始不显示行号"根因：GetRectFromCharacterIndex 返回
            // 视口坐标（已扣滚动量），行号槽再减 VerticalOffset=双重扣减，滚动后整段越界被裁。
            // 修后滚到中段行号必须照常画出（渲染像素取证：非底色像素须成量存在）
            var ed = new TextBox
            {
                Width = 300,
                Height = 200,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            var sb = new System.Text.StringBuilder();
            for (int i = 1; i <= 300; i++) sb.AppendLine("SELECT " + i);
            ed.Text = sb.ToString();
            var gutter = new SqlEditorGutter(ed);
            var dock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(gutter, Dock.Left);
            dock.Children.Add(gutter);
            dock.Children.Add(ed);
            var w = new Window
            {
                Width = 380, Height = 280,
                Content = dock,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000, Top = -32000,
            };
            try
            {
                w.Show();
                Pump(400);
                ScrollViewer sv = null;
                Walk(ed, b => { if (sv == null) sv = b as ScrollViewer; });
                Assert.IsNotNull(sv, "编辑器内 ScrollViewer 在位");
                sv.ScrollToVerticalOffset(1800);   // 滚到约第 123 行
                Pump(300);
                Assert.Greater(sv.VerticalOffset, 1500, "滚动已生效");

                gutter.InvalidateVisual();
                Pump(150);
                int gw = (int)Math.Ceiling(gutter.ActualWidth), gh = (int)Math.Ceiling(gutter.ActualHeight);
                Assert.Greater(gw, 10, "行号槽已布局");
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(gw, gh, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(gutter);
                var stride = gw * 4;
                var buf = new byte[stride * gh];
                rtb.CopyPixels(buf, stride, 0);
                int ink = 0;
                for (int y = 0; y < gh; y++)
                    for (int x = 0; x < gw - 2; x++)   // 右缘 1px 分隔线不计
                    {
                        int o = y * stride + x * 4;
                        // B G R A 顺序：非近白即墨（数字笔画/高亮）
                        if (buf[o + 3] > 0 && (buf[o + 0] < 200 || buf[o + 1] < 200 || buf[o + 2] < 200)) ink++;
                    }
                Assert.Greater(ink, 150, "滚动到中段行号槽仍有成量数字笔画（修前双重扣减全被视口裁掉≈仅分隔线）");
            }
            finally
            {
                w.Close();
            }
        }

        private static void Walk(DependencyObject node, Action<DependencyObject> visit)
        {
            visit(node);
            int n = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(node, i), visit);
        }

    }
}

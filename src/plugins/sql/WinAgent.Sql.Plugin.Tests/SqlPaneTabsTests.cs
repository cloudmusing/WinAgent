using System;
using System.Linq;
using NUnit.Framework;
using SW = System.Windows;
using SWC = System.Windows.Controls;
using SWM = System.Windows.Media;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 编辑器多页签 + 内置补全总闸回归（2026-10-25 用户需求 mssql 式）：每页签独立
    /// TextBox/overlay/行号槽/undo 栈（单编辑器换文本方案会把 undo 混页签）；非活动页签
    /// 移出视觉树；关到最后一张=重开空白；补全总闸关=打字与 Ctrl+Space 全不弹。连接为
    /// 面板级共享（新建页签天然继承当前连接与数据库——单连接会话，无新页签连接态可断言）。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]   // 直建 SqlPane（构造要求 STA）
    public class SqlPaneTabsTests
    {
        private SqlPaneSettings _origSettings;

        [SetUp]
        public void NormalizeSettings()
        {
            // 补全总闸走真实落盘 settings.json（与点击图标钮同路径）——先备份再归一，防跨测试污染
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { AiSuggestions = false, CompletionEnabled = true });
        }

        [TearDown]
        public void RestoreSettings()
        {
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlTheme.Apply(false, null, null, null);
        }

        private static SqlPane NewPane()
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            pane.Measure(new SW.Size(1000, 700));
            pane.Arrange(new SW.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            return pane;
        }

        private static void PumpOnce()
        {
            var frame = new SWT.DispatcherFrame();
            SWT.Dispatcher.CurrentDispatcher.BeginInvoke(SWT.DispatcherPriority.Background,
                new Action(() => { frame.Continue = false; }));
            SWT.Dispatcher.PushFrame(frame);
        }

        private static bool PumpUntil(Func<bool> cond, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!cond())
            {
                if (DateTime.UtcNow > deadline) return false;
                PumpOnce();
                System.Threading.Thread.Sleep(15);
            }
            return true;
        }

        [Test]
        public void AddTab_SwitchesActive_EditorsAreIsolated()
        {
            var pane = NewPane();
            Assert.AreEqual(1, pane.GuiTestTabCount, "初始一张页签");
            var e1 = pane.GuiTestEditor;
            e1.Text = "SELECT 1";
            pane.GuiTestAddTab();
            Assert.AreEqual(2, pane.GuiTestTabCount, "+ 号新建一张");
            var e2 = pane.GuiTestEditor;
            Assert.IsFalse(ReferenceEquals(e1, e2), "活动编辑器必须切到新页签（独立实例）");
            Assert.AreEqual(0, e2.Text.Length, "新页签空编辑器");
            Assert.AreEqual("SELECT 1", e1.Text, "旧页签文本不被打扰");
            pane.GuiTestSwitchTab(0);
            Assert.IsTrue(ReferenceEquals(e1, pane.GuiTestEditor), "切回旧页签=同一编辑器实例（保留 undo 栈）");
            Assert.AreEqual("SELECT 1", pane.GuiTestEditor.Text, "切回后文本原样");
        }

        [Test]
        public void Editors_AreIndependentInstances_EditsDoNotLeak()
        {
            // undo 栈按页签隔离由"独立 TextBox 实例"结构性保证（TextBox 各拥各的栈）。注：无窗
            // 环境 TextBox 不记录 undo 单元（实测 SelectedText/BeginChange 两姿势 Undo 均
            // no-op——undo 服务随控件挂树初始化），故此处锁实例隔离+编辑不泄漏，undo 行为由
            // 真窗口探针覆盖。
            var pane = NewPane();
            var e1 = pane.GuiTestEditor;
            e1.SelectAll();
            e1.SelectedText = "A";
            pane.GuiTestAddTab();
            var e2 = pane.GuiTestEditor;
            e2.SelectedText = "B";
            Assert.AreEqual("A", e1.Text, "别页签编辑不泄漏进旧页签（单编辑器换文本方案才会串）");
            Assert.AreEqual("B", e2.Text, "新页签文本独立");
            pane.GuiTestSwitchTab(0);
            Assert.AreEqual("A", pane.GuiTestEditor.Text, "切回文本原样");
        }

        [Test]
        public void CloseTab_ToNone_LeavesEmptyEditorPlaceholder()
        {
            // 2026-10-31 用户裁定：允许把页签全部关掉（旧版关到最后一张自动补一张空白）。
            var pane = NewPane();
            pane.GuiTestAddTab();
            Assert.AreEqual(2, pane.GuiTestTabCount);
            pane.GuiTestCloseActiveTab();   // 关当前（第2张）→ 剩1
            Assert.AreEqual(1, pane.GuiTestTabCount);
            pane.GuiTestCloseActiveTab();   // 关最后一张 → 0 张，空编辑器占位
            Assert.AreEqual(0, pane.GuiTestTabCount, "不再自动补空白页签");
            Assert.AreEqual(-1, pane.GuiTestActiveTabIndex, "无活动页签");
            Assert.IsNull(pane.GuiTestEditor, "编辑器字段清空（占位接替）");
            Assert.IsTrue(pane.GuiTestEditorEmptyShown, "编辑区显示空态占位");
            StringAssert.Contains("没有打开的查询页签", pane.GuiTestEditorEmptyText);
            StringAssert.Contains("Ctrl+O", pane.GuiTestEditorEmptyText);
            Assert.Less(pane.GuiTestExecOpacity, 0.6, "执行钮置灰");
            Assert.Less(pane.GuiTestPlanEstOpacity, 0.6, "预估计划钮置灰");
            pane.GuiTestAddTab();   // + 号随时回来
            Assert.AreEqual(1, pane.GuiTestTabCount, "+ 号从空态新建页签");
            Assert.IsNotNull(pane.GuiTestEditor, "编辑器接替占位");
            Assert.IsFalse(pane.GuiTestEditorEmptyShown);
        }

        [Test]
        public void CompletionGate_OffBlocksTypingAndForce_OnRestores()
        {
            var pane = NewPane();
            Assert.IsTrue(pane.GuiTestCompletionOn, "默认开");
            pane.GuiTestToggleCompletion();
            Assert.IsFalse(pane.GuiTestCompletionOn, "翻转后关");
            var editor = pane.GuiTestEditor;
            editor.Text = "SELECT * FROM dbo.Or";
            editor.CaretIndex = editor.Text.Length;
            PumpUntil(() => false, TimeSpan.FromMilliseconds(500));   // 泵掉防抖窗（600ms>120ms）
            Assert.IsFalse(pane.GuiTestCompletionOpen, "总闸关：打字停顿后不得弹窗");
            pane.GuiTestForceCompletion();
            Assert.IsFalse(pane.GuiTestCompletionOpen, "总闸关：Ctrl+Space 强制也不弹");
            pane.GuiTestToggleCompletion();
            Assert.IsTrue(pane.GuiTestCompletionOn, "再翻转回开");
            pane.GuiTestForceCompletion();
            Assert.IsTrue(pane.GuiTestCompletionOpen, "总闸开：强制弹恢复");
        }

        [Test]
        public void ConnBar_EndpointMenu_ShowsAllEndpoints_WhenIdle()
        {
            // 2026-11-02 五次裁定「改为二级菜单功能」：撤端点平铺条——全部端点进连接胶囊 ▾
            // 的一级列表（未连接也全列）；2026-11-06 十四次裁定：连接管理段并入同一卡片。
            var pane = NewPane();
            pane.GuiTestSetConnProfiles(
                new SqlProfile { Name = "端点A", Server = "srvA" },
                new SqlProfile { Name = "端点B", Server = "srvB" });
            var text = pane.GuiTestEndpointMenuText;
            StringAssert.Contains("端点A", text, "未连接时端点 A 仍在端点菜单");
            StringAssert.Contains("端点B", text, "未连接时端点 B 仍在端点菜单");
            StringAssert.Contains("新建连接", text, "动作段新建连接");
            StringAssert.Contains("查询页签", text, "连接管理段并入（页签清单）");
            StringAssert.Contains("左侧树", text, "连接管理段并入（浏览连接）");
        }

        [Test]
        public void ExecButton_IsIconSized_NotRowFilling()
        {
            // 2026-10-25 用户实录"执行按钮占据整行"：DockPanel LastChildFill=true 时末位子元素
            // 忽略 Dock 填满剩余空间（顺序调整后执行钮成了末位）。锁：执行钮必须是图标尺寸。
            var pane = NewPane();
            Assert.Less(pane.GuiTestExecBtnWidth, 80, "执行钮实宽必须保持图标级（<80px），不得填行");
            Assert.Greater(pane.GuiTestExecBtnWidth, 10, "宽度>0（已布局）");
        }

        [Test]
        public void ConnMenu_ActionSection_BeforeInlinedManager()
        {
            // 2026-11-02 五次裁定：平铺条撤除——新建连接是固定动作段，不随档案数移动。
            // 2026-11-06 十四次裁定：连接管理段（查询页签/左侧树）并入卡片，排在动作段之后。
            var pane = NewPane();
            pane.GuiTestSetConnProfiles(new SqlProfile { Name = "端点A", Server = "srvA" });
            var menu = pane.GuiTestEndpointMenuText;
            StringAssert.Contains("端点A", menu, "端点在端点菜单");
            StringAssert.Contains("新建连接", menu, "动作段=新建连接");
            StringAssert.Contains("查询页签", menu, "连接管理段内嵌");
            Assert.Less(menu.IndexOf("端点A"), menu.IndexOf("新建连接"), "端点在前，动作段在后");
            Assert.Less(menu.IndexOf("新建连接"), menu.IndexOf("查询页签"), "管理段在动作段之后");
            StringAssert.DoesNotContain("连接管理…", menu, "独立「连接管理…」入口退役（内容已内嵌）");
        }

        // ── 页签头 × 间隔（2026-10-28 用户需求"标题与 × 要隔开足够位置"）──

        private static object[] TabHeaderParts(SqlPane pane)
        {
            var head = pane.GuiTestActiveTabHeader;
            Assert.IsNotNull(head, "应有活动页签头");
            head.Measure(new SW.Size(150, 30));
            head.Arrange(new SW.Rect(0, 0, System.Math.Min(head.DesiredSize.Width, 150), 30));
            head.UpdateLayout();
            var dock = head.Child as SWC.DockPanel;
            Assert.IsNotNull(dock, "页签头内容应为 DockPanel");
            var title = dock.Children.OfType<SWC.TextBlock>().FirstOrDefault(t => t.Text != "×");
            var close = dock.Children.OfType<SWC.TextBlock>().FirstOrDefault(t => t.Text == "×");
            Assert.IsNotNull(title, "应有标题 TextBlock");
            Assert.IsNotNull(close, "应有 × TextBlock");
            return new object[] { head, dock, title, close };
        }

        [Test]
        public void TabHeader_LongTitle_CloseStaysVisible_WithBreathingGap()
        {
            // 旧布局标题先测量，长标题把剩余宽吃光 → × 被 Arrange 到 0 宽（看不见也点不到）。
            // 锁：× 固定 Dock 右且有 ≥6px 间隔，标题省略号截断不把 × 挤出页签头。
            var pane = NewPane();
            pane.GuiTestRenameActiveTab("SELECT TOP (100) 很长很长很长很长很长很长很长很长的查询标题");
            var parts = TabHeaderParts(pane);
            var head = (SWC.Border)parts[0];
            var dock = (SWC.DockPanel)parts[1];
            var title = (SWC.TextBlock)parts[2];
            var close = (SWC.TextBlock)parts[3];
            Assert.AreEqual(SWC.Dock.Right, SWC.DockPanel.GetDock(close), "× 必须固定 Dock 右（先于标题测量——不被挤压）");
            Assert.Greater(close.ActualWidth, 6, "长标题下 × 不得被挤成 0 宽|closeW=" + close.ActualWidth);
            double titleRight = title.TranslatePoint(new SW.Point(title.ActualWidth, 0), dock).X;
            double closeLeft = close.TranslatePoint(new SW.Point(0, 0), dock).X;
            Assert.GreaterOrEqual(closeLeft - titleRight, 6, "标题与 × 至少 6px 呼吸|gap=" + (closeLeft - titleRight));
            Assert.LessOrEqual(head.ActualWidth, 150.5, "页签头 MaxWidth=150 语义保持");
        }

        [Test]
        public void TabHeader_ShortTitle_AlsoHasGap()
        {
            var pane = NewPane();
            var parts = TabHeaderParts(pane);
            var dock = (SWC.DockPanel)parts[1];
            var title = (SWC.TextBlock)parts[2];
            var close = (SWC.TextBlock)parts[3];
            Assert.Greater(close.ActualWidth, 6, "常规标题下 × 宽度正常");
            double gap = close.TranslatePoint(new SW.Point(0, 0), dock).X - title.TranslatePoint(new SW.Point(title.ActualWidth, 0), dock).X;
            Assert.GreaterOrEqual(gap, 6, "常规标题也有 ≥6px 间隔|gap=" + gap);
        }

        // ── 页签 Edge 化（2026-10-28 用户需求：照 Edge——顶圆角+底部外扩弧浮起卡、非激活
        //    融入条带、悬停浅底+×、条带无底线页签直连下邻）──

        [Test]
        public void TabEdge_Shape_SidesAtElementEdges_FilletsGiveNeighborsRoundedLook()
        {
            // 八轮定形（按用户参考图 Edge 卡片）：身体 0..w 侧边贴元素边缘（六轮修孤岛），
            // 底部连接翼向元素外伸 Fillet=6px 内凹弧——翼压在邻签区域上，邻签即显圆角。
            double w = 120, h = 30, f = SqlPane.TabHeaderBorder.Fillet;
            var g = SqlPane.TabHeaderBorder.BuildShape(w, h);
            Assert.AreEqual(-f, g.Bounds.X, 0.01, "形状含左翼（越元素左界）");
            Assert.AreEqual(w + 2 * f, g.Bounds.Width, 0.01, "满宽=身体+两翼");
            Assert.AreEqual(h, g.Bounds.Height, 0.01, "满高");
            Assert.IsTrue(g.FillContains(new SW.Point(0.5, h / 2)), "左侧中段在形内（身体贴元素边缘）");
            Assert.IsTrue(g.FillContains(new SW.Point(w - 0.5, h / 2)), "右侧中段同款");
            Assert.IsTrue(g.FillContains(new SW.Point(-1, h - 0.5)), "左翼区在形内（越界压邻签）");
            Assert.IsTrue(g.FillContains(new SW.Point(w + 1, h - 0.5)), "右翼区同款");
            Assert.IsFalse(g.FillContains(new SW.Point(-1, h - f - 1)), "翼上方越界区=邻签领空（不得填充）");
            Assert.IsFalse(g.FillContains(new SW.Point(w + 1, h - f - 1)), "右翼上方同款");
            Assert.IsFalse(g.FillContains(new SW.Point(0.5, 1)), "顶左圆角外须裁");
            Assert.IsFalse(g.FillContains(new SW.Point(w - 0.5, 1)), "顶右圆角同款");
            Assert.IsTrue(g.FillContains(new SW.Point(w / 2, h / 2)), "体中心填充");
            Assert.LessOrEqual(SqlPane.TabHeaderBorder.TopRadius, h / 2 + 0.01, "顶圆角不超过半高");
        }

        [Test]
        public void TabEdge_ActiveTab_FillsStrip_ConnectedToRowBelow_NoDivider()
        {
            // 激活页签=CardBg 浮起卡满条带高：底部外扩弧踩在条带底缘，与下方连接栏（同 CardBg）
            // 无缝连通——条带不得再画 1px 底线（画了会切断连通感），页签头也不再有描边。
            var pane = NewPane();
            var head = pane.GuiTestActiveTabHeader as SqlPane.TabHeaderBorder;
            Assert.IsNotNull(head, "页签头应为 Edge 形自绘控件 TabHeaderBorder");
            Assert.IsTrue(head.IsActive, "活动页签 IsActive");
            Assert.AreSame(SqlTheme.CardBg, head.Background, "激活页签填充=CardBg（浮起卡）");
            Assert.AreEqual(0, head.BorderThickness.Left + head.BorderThickness.Top + head.BorderThickness.Right + head.BorderThickness.Bottom, "页签头零描边（形状+色差即层级）");
            Assert.AreEqual(pane.GuiTestToolRowHeight, head.ActualHeight, 0.5,
                "页签头须满条带高（底缘=条带底缘，连通下邻）|head=" + head.ActualHeight + " row=" + pane.GuiTestToolRowHeight);
            var strip = pane.GuiTestToolStrip as SWC.Border;
            Assert.AreEqual(0, strip.BorderThickness.Bottom, 0.01, "条带无底线（Edge 式页签直连下邻）");
        }

        [Test]
        public void TabEdge_Inactive_BlendsIntoStrip_HoverShowsSameShapeAndClose_NoJiggle()
        {
            // 非激活页签融入条带：零底、× 藏起但 Hidden 占位；悬停=与激活同形的浅底+× 现身
            // （2026-10-28 三轮用户裁定：悬停效果的区域要和激活 tab 头的区域一样大）。
            // 根因修复锁：× 必须 Hidden 而非 Collapsed——Collapsed 不占位，悬停/激活 × 现身
            // 会把页签撑宽，整个页签条跳动（用户实录"hover高亮和实际激活是tab头的区域不一致"）。
            var pane = NewPane();
            pane.GuiTestRenameActiveTab("第一张");   // 让 0 号有可辨标题
            pane.GuiTestAddTab();                     // 新页签激活 → 0 号转非激活
            var head = pane.GuiTestTabHeaderAt(0) as SqlPane.TabHeaderBorder;
            Assert.IsNotNull(head, "应有第 0 张页签头");
            Assert.IsFalse(head.IsActive, "0 号转非激活");
            Assert.IsFalse(head.Hovered, "初始未悬停");
            Assert.AreEqual(0, ((System.Windows.Media.SolidColorBrush)head.Background).Color.A, "非激活零底（透明融入条带）");
            var dock = head.Child as SWC.DockPanel;
            var close = dock.Children.OfType<SWC.TextBlock>().First(t => t.Text == "×");
            Assert.AreEqual(SW.Visibility.Hidden, close.Visibility, "非激活 × 藏起但占位（Hidden，非 Collapsed）");

            double w0 = head.ActualWidth;
            head.RaiseEvent(new SW.Input.MouseEventArgs(SW.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = SW.UIElement.MouseEnterEvent });
            Assert.IsTrue(head.Hovered, "悬停置位（同形浅底）");
            Assert.AreEqual(SW.Visibility.Visible, close.Visibility, "悬停 × 现身");
            Assert.AreEqual(w0, head.ActualWidth, 0.01, "× 现身零位移（占位常驻——页签条不跳动）");
            head.RaiseEvent(new SW.Input.MouseEventArgs(SW.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = SW.UIElement.MouseLeaveEvent });
            Assert.IsFalse(head.Hovered, "移开复位");
            Assert.AreEqual(SW.Visibility.Hidden, close.Visibility, "移开 × 再藏");
            Assert.AreEqual(w0, head.ActualWidth, 0.01, "× 藏回零位移");
        }

        [Test]
        public void TabEdge_Hover_SameShapeAsActive_FullWidth()
        {
            // 三轮用户裁定：悬停高亮几何=激活同形（同一 BuildShape）——不是内缩胶囊。
            double w = 120, h = 30;
            var hover = SqlPane.TabHeaderBorder.HoverShape(w, h);
            var active = SqlPane.TabHeaderBorder.BuildShape(w, h);
            Assert.AreEqual(active.Bounds, hover.Bounds, "悬停形与激活形同界（满形同大）");
            Assert.IsTrue(hover.FillContains(new SW.Point(0.5, h / 2)), "悬停形左缘贴元素边（与激活同宽）");
            Assert.IsTrue(hover.FillContains(new SW.Point(w - 0.5, h / 2)), "右缘同款");
            Assert.IsTrue(hover.FillContains(new SW.Point(w / 2, h / 2)), "中心填充");
        }

        [Test]
        public void TabEdge_ActiveAccent_StraightLine_NoCornerCurve()
        {
            // 2026-10-29 用户二轮裁定：蓝线要直线、不许有弧度——旧版把 2px 条裁进圆顶页签形，
            // 两端随顶圆角弯成弧；现改为左右内缩 TopRadius 的方端直线（圆心角区不落墨）
            if (!RenderProbe.RasterizerWorks)
                Assert.Ignore("环境不支持离屏像素取证（RenderTargetBitmap 空帧：远程会话断开/锁屏等）");
            SqlTheme.Apply(false, null, null, null);
            var head = new SqlPane.TabHeaderBorder
            {
                IsActive = true,
                Background = SqlTheme.CardBg,
                Width = 100,
                Height = 30,
            };
            head.Measure(new SW.Size(100, 30));
            head.Arrange(new SW.Rect(0, 0, 100, 30));
            var rtb = new SWM.Imaging.RenderTargetBitmap(100, 30, 96, 96, SWM.PixelFormats.Pbgra32);
            rtb.Render(head);
            var px = new byte[100 * 30 * 4];
            rtb.CopyPixels(px, 100 * 4, 0);
            Func<int, int, SWM.Color> at = (x, y) =>
            {
                int i = (y * 100 + x) * 4;
                return SWM.Color.FromArgb(px[i + 3], px[i + 2], px[i + 1], px[i]);
            };
            var accent = ((SWM.SolidColorBrush)SqlTheme.TabActiveBorderTop).Color;
            int r = (int)Math.Ceiling(SqlPane.TabHeaderBorder.TopRadius);
            Assert.AreEqual(accent, at(50, 0), "顶线中段=强调色");
            Assert.AreEqual(accent, at(50, 1), "线高 2px");
            Assert.AreEqual(accent, at(r + 1, 0), "线端方口：内缩边界右侧即满色（不沿弧渐隐）");
            Assert.AreNotEqual(accent, at(r - 1, 0), "内缩区内缘左侧不落墨（旧版裁形弧端点的位置）");
            Assert.AreNotEqual(accent, at(0, 0), "左上角圆角区不画线");
        }

        [Test]
        public void ResultTab_ActiveUnderline_StraightBottom_ShallowCorners()
        {
            // 2026-10-29 用户裁定：结果区蓝色激活线改为直线、页签圆角不用这么圆——旧版用
            // Border 底边框画线（随 CornerRadius 7 走弧）。现=底对齐独立 2px 条+底部方角
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            v.ApplyTheme(false);
            v.Show(new SqlBatchResult
            {
                Ok = true,
                ElapsedMs = 1,
                Sets = { new SqlResultSet { Columns = { "a" }, Rows = { new System.Collections.Generic.List<string> { "1" } } } },
            }, "SELECT 1");
            var u = v.GuiTestTabUnderline(0);
            Assert.IsNotNull(u, "结果页签应有底缘直线");
            Assert.AreSame(SqlTheme.AccentBrush, u.Background, "激活页签底缘=强调色直线");
            Assert.AreEqual(2.0, u.Height, 0.01, "线高 2px");
            Assert.AreEqual(SW.VerticalAlignment.Bottom, u.VerticalAlignment, "贴页签底缘（不随圆角）");
            var tab = v.GuiTestResultTab(0);
            Assert.IsNotNull(tab, "结果页签容器");
            Assert.AreEqual(0.0, tab.CornerRadius.BottomLeft, 0.01, "底部方角——线两端垂直收口");
            Assert.AreEqual(0.0, tab.CornerRadius.BottomRight, 0.01, "右下同款");
            Assert.LessOrEqual(tab.CornerRadius.TopLeft, 3.01, "顶圆角收小（12→5/7→3 的「不用这么圆」裁定）");
        }

        [Test]
        public void TabEdge_Separator_OnlyBetweenTwoInactiveTabs_AtJunctionPosition()
        {
            // 四/五轮裁定：①只在**两个非激活**页签之间显示；②悬停不掺和；③末张无尾线；
            // ④页签头彼此相连（TabGap=0——元素边贴边零缝），2px 线骑共享边界两侧各半；
            // ⑤线短且灰（SepTopInset/SepBottomInset 抬高缩短、令牌 20% 掺色——主题测试锁）。
            Assert.AreEqual(0, SqlPane.TabHeaderBorder.TabGap, 0.01, "页签头彼此相连——零间距");
            Assert.AreEqual(2, SqlPane.TabHeaderBorder.SepWidth, 0.01, "2px 线骑共享边界（两侧各 1px）");
            var pane = NewPane();
            pane.GuiTestAddTab();   // 两张：0 非激活，1 激活——唯一交汇邻激活，不出线
            Assert.IsFalse((pane.GuiTestTabHeaderAt(0) as SqlPane.TabHeaderBorder).ShowSeparator,
                "两张页签：唯一交汇邻激活——不出线（四轮收敛：两个非激活之间才显示）");
            pane.GuiTestAddTab();   // 三张：0、1 非激活，2 激活
            var t0 = pane.GuiTestTabHeaderAt(0) as SqlPane.TabHeaderBorder;
            var t1 = pane.GuiTestTabHeaderAt(1) as SqlPane.TabHeaderBorder;
            var t2 = pane.GuiTestTabHeaderAt(2) as SqlPane.TabHeaderBorder;
            Assert.IsTrue(t0.ShowSeparator, "0|1 双非激活：出线");
            Assert.IsFalse(t1.ShowSeparator, "1 的右邻是激活页签：不出线");
            Assert.IsFalse(t2.ShowSeparator, "末张右侧不出尾线");

            t0.RaiseEvent(new SW.Input.MouseEventArgs(SW.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = SW.UIElement.MouseEnterEvent });
            Assert.IsTrue(t0.ShowSeparator, "悬停不掺和（悬停页签仍非激活，线照出）");
            t0.RaiseEvent(new SW.Input.MouseEventArgs(SW.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = SW.UIElement.MouseLeaveEvent });

            pane.GuiTestSwitchTab(0);   // 首张激活：0 自身激活不出线；1|2 双非激活照出线
            Assert.IsFalse(t0.ShowSeparator, "自身激活：不出线");
            Assert.IsTrue(t1.ShowSeparator, "1|2 双非激活：照出线（线的去留只看自身与右邻）");
            pane.GuiTestCloseActiveTab();   // 收尾（关当前→1 激活、0 非激活→邻激活无线）
            pane.GuiTestCloseActiveTab();
        }

        /// <summary>Ctrl+/ 行注释切换（2026-10-31 用户需求）：光标行加 -- 再按一次还原；
        /// 会话快照同步（sql_get_state 读到的就是注释后的文本）。</summary>
        [Test]
        public void ToggleLineComment_CaretLine_TogglesAndSyncsSession()
        {
            var pane = NewPane();
            try
            {
                var ed = pane.GuiTestEditor;
                ed.Text = "  SELECT 1;\r\nSELECT 2;";
                ed.CaretIndex = 5;   // 第一行
                pane.GuiTestToggleComment();
                Assert.AreEqual("  --SELECT 1;\r\nSELECT 2;", ed.Text, "只动光标行");
                Assert.AreEqual(7, ed.CaretIndex, "光标随插入右移");
                Assert.AreEqual("  --SELECT 1;\r\nSELECT 2;", pane.GuiTestState.Snapshot().EditorText,
                    "TextChanged 同步会话快照");

                pane.GuiTestToggleComment();
                Assert.AreEqual("  SELECT 1;\r\nSELECT 2;", ed.Text, "再按一次反注释");
                Assert.AreEqual(5, ed.CaretIndex, "光标还原");
            }
            finally { pane.Shutdown(); }
        }

        /// <summary>粘贴后不保留选中、光标落在插入内容之后（2026-11-05 用户裁定
        /// 「粘贴代码后，不要选择粘贴的内容，光标在粘贴内容之后」）。</summary>
        [Test]
        public void Paste_NoSelection_CaretAfterInsertedText_NothingSelected()
        {
            var pane = NewPane();
            try
            {
                var ed = pane.GuiTestEditor;
                ed.Text = "SELECT 1;";
                ed.CaretIndex = 8;   // "SELECT 1" 之后、分号之前
                pane.GuiTestPaste(" * FROM t");
                Assert.AreEqual("SELECT 1 * FROM t;", ed.Text, "无选区=光标处插入");
                Assert.AreEqual(0, ed.SelectionLength, "粘贴后不得选中粘贴内容");
                Assert.AreEqual(17, ed.CaretIndex, "光标在粘贴内容之后");
            }
            finally { pane.Shutdown(); }
        }

        /// <summary>有选区时粘贴=替换选区，替换后同样不保留选中、光标在粘贴内容之后。</summary>
        [Test]
        public void Paste_OverSelection_ReplacesAndCollapsesCaret()
        {
            var pane = NewPane();
            try
            {
                var ed = pane.GuiTestEditor;
                ed.Text = "SELECT 1;";
                ed.Select(0, 6);   // 选中 SELECT
                pane.GuiTestPaste("SELECT 2");
                Assert.AreEqual("SELECT 2 1;", ed.Text, "有选区=替换");
                Assert.AreEqual(0, ed.SelectionLength, "粘贴后不得选中粘贴内容");
                Assert.AreEqual(8, ed.CaretIndex, "光标在替换内容之后");
            }
            finally { pane.Shutdown(); }
        }

        /// <summary>LF 换行的多行粘贴（TextBox 会归一成 CRLF）：光标仍精确落在末尾，
        /// 不能拿源串长度推光标位。</summary>
        [Test]
        public void Paste_MultilineLfText_CaretAtEndAfterNormalization()
        {
            var pane = NewPane();
            try
            {
                var ed = pane.GuiTestEditor;
                ed.Text = "SELECT 1;\r\n";
                ed.CaretIndex = ed.Text.Length;
                pane.GuiTestPaste("SELECT 2;\nSELECT 3;\n");
                Assert.AreEqual(0, ed.SelectionLength, "粘贴后不得选中粘贴内容");
                StringAssert.Contains("SELECT 3;", ed.Text);
                Assert.AreEqual(ed.Text.Length, ed.CaretIndex, "多行粘贴后光标仍在末尾");
            }
            finally { pane.Shutdown(); }
        }

        private static SWC.ScrollViewer FindEditorScrollViewer(SW.DependencyObject d)
        {
            for (int i = 0; i < SWM.VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = SWM.VisualTreeHelper.GetChild(d, i);
                if (c is SWC.ScrollViewer sv) return sv;
                var r = FindEditorScrollViewer(c);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>Ctrl+/ 注释不得扰动滚动位置（2026-11-05 用户实录：长脚本注释一行，代码
        /// 会滚动一下）。根因：写回走 SelectAll+SelectedText 全量替换，视图按光标重定位。</summary>
        [Test]
        public void ToggleLineComment_LongScript_KeepsScrollOffset()
        {
            var pane = NewPane();
            var win = new SW.Window
            {
                Width = 900, Height = 600, ShowInTaskbar = false, WindowStyle = SW.WindowStyle.None,
                WindowStartupLocation = SW.WindowStartupLocation.Manual, Left = -32000, Top = -32000,
                Content = pane,
            };
            win.Show();
            try
            {
                var ed = pane.GuiTestEditor;
                var sb = new System.Text.StringBuilder();
                for (int i = 1; i <= 400; i++)
                    sb.Append("SELECT ").Append(i).Append(" AS col_").Append(i).Append(";\r\n");
                ed.Text = sb.ToString();
                ed.Focus();
                ed.UpdateLayout();
                PumpOnce();

                var sv = FindEditorScrollViewer(ed);
                Assert.IsNotNull(sv, "编辑器模板里应有 ScrollViewer");
                sv.ScrollToVerticalOffset(120);
                sv.UpdateLayout();
                PumpOnce();
                Assert.Greater(sv.VerticalOffset, 10, "前置：应已滚到中段");

                // 光标放到视口内的一行（第 150 行行首 +2）
                string text = ed.Text;
                int caret = 0;
                for (int line = 0; line < 150; line++) caret = text.IndexOf('\n', caret) + 1;
                ed.CaretIndex = caret + 2;
                PumpOnce();
                double before = sv.VerticalOffset;
                Assert.Greater(before, 10, "前置：设置光标后仍在滚动状态");
                int caretLine = ed.GetLineIndexFromCharacterIndex(ed.CaretIndex);

                pane.GuiTestToggleComment();
                PumpOnce();

                StringAssert.Contains("--SELECT 151 ", ed.Text, "前置：光标行确已注释");
                Assert.AreEqual(caretLine, ed.GetLineIndexFromCharacterIndex(ed.CaretIndex),
                    "光标仍在原行");
                Assert.AreEqual(before, sv.VerticalOffset, 1.0,
                    "注释后滚动位置不变（旧版全量替换把视图拽走）");
            }
            finally { win.Close(); }
        }

        /// <summary>Ctrl+/ 是原位逐行编辑：多行一起注释后一次 Undo 全部还原
        /// （BeginChange 把逐行插入包成单个 undo 单元，不因改法变碎）。</summary>
        [Test]
        public void ToggleLineComment_MultiLine_OneUndoRevertsAll()
        {
            var pane = NewPane();
            var win = new SW.Window
            {
                Width = 900, Height = 600, ShowInTaskbar = false, WindowStyle = SW.WindowStyle.None,
                WindowStartupLocation = SW.WindowStartupLocation.Manual, Left = -32000, Top = -32000,
                Content = pane,
            };
            win.Show();
            try
            {
                var ed = pane.GuiTestEditor;
                const string original = "SELECT 1;\r\nSELECT 2;\r\nSELECT 3;";
                ed.Text = original;
                ed.Focus();
                ed.Select(0, original.Length);
                PumpOnce();

                pane.GuiTestToggleComment();
                Assert.AreEqual("--SELECT 1;\r\n--SELECT 2;\r\n--SELECT 3;", ed.Text, "三行都注释");
                Assert.IsTrue(ed.CanUndo, "应可撤销");
                ed.Undo();
                Assert.AreEqual(original, ed.Text,
                    "一次 undo 撤销整次多行注释（原位逐行编辑仍需单 undo 单元）");
            }
            finally { win.Close(); }
        }

        // ── 2026-11-03「同一条语句点击预估计划生成几个计划 tab」：防重守卫误判页内子元素 ──

        [Test]
        public void PlanTab_RepeatedShowPlan_SinglePlanTab()
        {
            var v = new SqlResultView();
            var doc = "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSequence><Batch><Statements>" +
                "<StmtSimple StatementType=\"SELECT\" StatementSubTreeCost=\"0.5\"><QueryPlan>" +
                "<RelOp PhysicalOp=\"Table Scan\" EstimateRows=\"1\" TotalSubtreeCost=\"0.5\"><TableScan/></RelOp>" +
                "</QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>";
            var p1 = new SqlPlanView { Kind = SqlPlanKind.Estimated, Sql = "SELECT 1", ElapsedMs = 5, PlanDocs = new System.Collections.Generic.List<string> { doc } };
            var p2 = new SqlPlanView { Kind = SqlPlanKind.Estimated, Sql = "SELECT 2", ElapsedMs = 6, PlanDocs = new System.Collections.Generic.List<string> { doc } };
            v.ShowPlan(p1);
            v.ShowPlan(p1);
            v.ShowPlan(p2);
            Assert.AreEqual(1, v.GuiTestTabCount, "重复 ShowPlan 只保留一个「计划」页签");
            Assert.AreEqual("计划", v.GuiTestTabTitle(0));
            // Show 重建（批次回显）后重挂 + 再 ShowPlan → 消息+计划 各一，仍不重复
            v.Show(new SqlBatchResult { Ok = true, Sets = new System.Collections.Generic.List<SqlResultSet>(), ElapsedMs = 1 }, "SELECT 2");
            v.ShowPlan(p2);
            Assert.AreEqual(2, v.GuiTestTabCount, "消息+计划 两页");
            Assert.AreEqual("消息", v.GuiTestTabTitle(0));
            Assert.AreEqual("计划", v.GuiTestTabTitle(1));
        }
    }
}

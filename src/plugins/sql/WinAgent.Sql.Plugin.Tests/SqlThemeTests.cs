using System.Linq;
using NUnit.Framework;
using SW = System.Windows;
using SWM = System.Windows.Media;
using SWC = System.Windows.Controls;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 主题令牌与结果区重主题回归（2026-10-25 用户实录：暗黑下 SQL 面板编辑区/结果区仍白）：
    /// ①SqlTheme.Apply 暗黑分支 Blend 的 keep 参数曾把"掺白 8%"传成"底色只留 8%"——
    /// CardBg 算出 #EEEEEE 近白（像素实测编辑区正是该值）；②BuildGrid 把画刷烙成控件本地值，
    /// 主题切换后 ApplyTheme 只换 Resources 隐式样式刷不掉本地值——旧网格行底/正文停在亮预设
    /// （像素实测 #FAFAFB/#201F1F）。两处均以引用同一性/精确色值钉死。
    /// SqlTheme 是全局静态——每测自设所需主题，TearDown 复位亮预设防污染后续夹具。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]   // 直建 WPF 控件（Panel 构造要求 STA）
    public class SqlThemeTests
    {
        [TearDown]
        public void ResetLightDefaults()
        {
            SqlTheme.Apply(false, null, null, null);
        }

        private static int Lum(SWM.Brush b)
        {
            var c = ((SWM.SolidColorBrush)b).Color;
            return (int)(0.299 * c.R + 0.587 * c.G + 0.114 * c.B);
        }

        private static SWM.Color ColorOf(SWM.Brush b)
        {
            return ((SWM.SolidColorBrush)b).Color;
        }

        // ── ① 暗黑面令牌：表面族必须是深色，且层级=面板底 < 左栏 < 卡片 < 输入框 ──

        [Test]
        public void Dark_SurfaceTokens_StayDark()
        {
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            Assert.AreEqual(0x26, ColorOf(SqlTheme.SubWindowBg).R, "面板底应等于宿主推来的 #262626");
            foreach (var b in new[] { SqlTheme.CardBg, SqlTheme.LeftPanelBg, SqlTheme.InputBg })
                Assert.Less(Lum(b), 100, "暗黑表面令牌亮度必须 <100（旧 bug：CardBg=#EEEEEE 亮度 238）");
        }

        [Test]
        public void Dark_SurfaceTokenHierarchy()
        {
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            Assert.Less(Lum(SqlTheme.SubWindowBg), Lum(SqlTheme.LeftPanelBg), "左栏应比面板底微亮");
            Assert.Less(Lum(SqlTheme.LeftPanelBg), Lum(SqlTheme.CardBg), "卡片应比左栏亮一档");
            Assert.Less(Lum(SqlTheme.CardBg), Lum(SqlTheme.InputBg), "输入框应比卡片再亮一档");
        }

        [Test]
        public void Dark_CardBg_ExactBlendRegression()
        {
            // 精确钉死：底 #262626 掺 8% 白 = #373737（旧 bug 值 #EEEEEE 一眼可辨）
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            var c = ColorOf(SqlTheme.CardBg);
            Assert.AreEqual(0x37, c.R); Assert.AreEqual(0x37, c.G); Assert.AreEqual(0x37, c.B);
        }

        [Test]
        public void Dark_TextStaysLight()
        {
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            Assert.Greater(Lum(SqlTheme.TextPrimary), 180, "暗黑正文必须保持浅色（与深卡配套）");
            Assert.Greater(Lum(SqlTheme.TextSecondary), 100, "次级文字必须保持可读浅灰");
        }

        [Test]
        public void Light_Tokens_Unchanged()
        {
            // 亮色路径回归锁（2026-10-29 改显式表后口径不变）：卡片=纯白、面板底=灰壳
            SqlTheme.Apply(false, null, null, null);
            Assert.Greater(Lum(SqlTheme.CardBg), 240, "亮色卡片应保持近白");
            Assert.Less(Lum(SqlTheme.SubWindowBg), 250, "亮色面板底应比卡片深");
        }

        [Test]
        public void Light_UsesVsCodeLightModernTable()
        {
            // 2026-10-29 用户裁定：亮色照 VS Code Light Modern 固定值，不再按宿主面板底推导
            // （旧推导把四档面板全塌进 #E8E8EA↔#FBFBFC 的 1~2 级差）
            SqlTheme.Apply(false, null, null, null);
            Assert.AreEqual(0x00, ColorOf(SqlTheme.AccentBrush).R, "强调色=VS Code #005FB8");
            Assert.AreEqual(0x5F, ColorOf(SqlTheme.AccentBrush).G);
            Assert.AreEqual(0xB8, ColorOf(SqlTheme.AccentBrush).B);
            Assert.AreEqual(0xFF, ColorOf(SqlTheme.HighlightKeyword).B, "关键字=#0000FF（SSMS 蓝，与 Light+ 同值）");
            Assert.AreEqual(0xFF, ColorOf(SqlTheme.CardBg).R, "卡片=纯白 #FFFFFF");
            Assert.AreEqual(0xF8, ColorOf(SqlTheme.SubWindowBg).R, "灰壳=#F8F8F8");
            Assert.AreEqual(0xE5, ColorOf(SqlTheme.Divider).R, "发丝线=#E5E5E5");
            Assert.AreEqual(0xCE, ColorOf(SqlTheme.InputBorder).R, "输入边框=#CECECE");
            Assert.AreEqual(0xAD, ColorOf(SqlTheme.SelectionBg).R, "选中底=#ADD6FF");
            Assert.Greater(Lum(SqlTheme.ListHover), Lum(SqlTheme.ListSelected), "选中底须比悬停底深一档");
            Assert.Less(Lum(SqlTheme.ListHover), Lum(SqlTheme.CardBg), "悬停底须暗于卡片白");
        }

        [Test]
        public void Light_InputBg_StaysBright()
        {
            // 2026-10-25 用户实录：明亮模式连接弹窗输入框纯黑——旧代码 Blend(bg,Black,0.04)
            // 把掺黑比例当 keep（底只留 4%、黑占 96% → #040404）。2026-10-29 起输入框=纯白、
            // 靠 #CECECE 描边与灰壳弹窗分层（VS Code input 同款），永不再走掺黑推导。
            SqlTheme.Apply(false, null, null, null);
            Assert.Greater(Lum(SqlTheme.InputBg), 200, "亮色输入框底必须仍是亮色");
            Assert.AreEqual(0xFF, ColorOf(SqlTheme.InputBg).R, "输入框底=纯白 #FFFFFF");
        }

        [Test]
        public void Dark_InputBg_StaysDarkButNotBlack()
        {
            // 对偶锁：暗黑输入框=底色 90% 掺 10% 白（#262626 → ≈#3B3B3B）——既比面板底
            // 亮一档（可辨输入区）、又不许近黑。
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            int lum = Lum(SqlTheme.InputBg);
            Assert.Greater(lum, 40, "暗黑输入框底不得近黑");
            Assert.Less(lum, 100, "暗黑输入框底必须仍是深色");
        }

        // ── ①b 工具条带令牌（2026-10-28 用户需求：条带比编辑器深一档，两主题皆然） ──

        [Test]
        public void TabStripBg_DarkerThanCard_InBothThemes()
        {
            // 2026-10-29 新配色：亮色条带=灰壳 #F8F8F8 对白卡 #FFFFFF——差 7 级是**故意**的
            // 一层（VS Code 侧栏/编辑器同款弱分层），旧断言要求 ≥10 会否掉设计本身
            SqlTheme.Apply(false, null, null, null);
            Assert.Less(Lum(SqlTheme.TabStripBg), Lum(SqlTheme.CardBg),
                "亮主题：工具条带须深于编辑器卡片（一层灰壳）");
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            Assert.Less(Lum(SqlTheme.TabStripBg), Lum(SqlTheme.CardBg) - 3,
                "暗主题：工具条带须深于编辑器卡片");
            Assert.Less(Lum(SqlTheme.TabStripBg), 100, "暗主题条带仍是深色（不得近白）");
        }

        [Test]
        public void TabHoverBg_BetweenStripAndCard_InBothThemes()
        {
            // 页签悬停底（2026-10-29 改版）：亮主题=纯白（与激活页签同色，只是没有顶部强调条——
            // 从灰壳里浮出）；暗主题维持条带↔卡片各掺半，严格夹在两色之间
            SqlTheme.Apply(false, null, null, null);
            Assert.Greater(Lum(SqlTheme.TabHoverBg), Lum(SqlTheme.TabStripBg) + 3, "亮主题悬停底比条带亮");
            Assert.AreEqual(Lum(SqlTheme.CardBg), Lum(SqlTheme.TabHoverBg), "亮主题悬停底=卡片白");
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            Assert.Greater(Lum(SqlTheme.TabHoverBg), Lum(SqlTheme.TabStripBg) + 2, "暗主题悬停底比条带亮");
            Assert.Less(Lum(SqlTheme.TabHoverBg), Lum(SqlTheme.CardBg) - 2, "暗主题悬停底仍暗于卡片");
        }

        [Test]
        public void TabSeparator_SoftGrayOnStrip_BothThemes()
        {
            // 页签交汇分隔线（2026-10-29 新配色）：亮主题换成实色发丝线 #E5E5E5（VS Code 同款，
            // 不再是对黑 20% 的半透明灰）；暗主题维持对白 20% 半透明
            SqlTheme.Apply(false, null, null, null);
            var light = ((System.Windows.Media.SolidColorBrush)SqlTheme.TabSeparator).Color;
            Assert.AreEqual(0xFF, light.A, "亮主题分隔线为实色发丝线");
            Assert.AreEqual(0xE5, light.R, "亮主题分隔线=#E5E5E5");
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            var dark = ((System.Windows.Media.SolidColorBrush)SqlTheme.TabSeparator).Color;
            Assert.AreEqual(0x33, dark.A, "暗主题分隔线 20% 不透明");
            Assert.AreEqual(255, dark.R, "暗主题向白掺");
        }

        // ── ①c 语法高亮色板（2026-11-04 SSMS 复刻；分类口径=MS Learn
        //    《Color Coding in Query Editors》默认配色表）──

        [Test]
        public void HighlightPalette_Light_SsmsDefaults()
        {
            SqlTheme.Apply(false, null, null, null);
            Assert.AreEqual(0xFF, ColorOf(SqlTheme.HighlightKeyword).B, "关键字=SSMS 蓝 #0000FF");
            Assert.AreEqual(0x008000, (ColorOf(SqlTheme.HighlightComment).G << 8) | ColorOf(SqlTheme.HighlightComment).B, "注释=#008000");
            Assert.AreEqual(0xA31515, (ColorOf(SqlTheme.HighlightString).R << 16) | (ColorOf(SqlTheme.HighlightString).G << 8) | ColorOf(SqlTheme.HighlightString).B, "字符串=暗红 #A31515");
            Assert.AreEqual(0xFF00FF, (ColorOf(SqlTheme.HighlightSysFunc).R << 16) | ColorOf(SqlTheme.HighlightSysFunc).B, "系统函数=品红 #FF00FF");
            Assert.AreEqual(0x008000, (ColorOf(SqlTheme.HighlightSysObject).G << 8) | ColorOf(SqlTheme.HighlightSysObject).B, "系统对象=绿 #008000");
            Assert.AreEqual(0x800000, ColorOf(SqlTheme.HighlightSysProc).R << 16, "系统存储过程=栗 #800000");
            Assert.AreEqual(0x808080, (ColorOf(SqlTheme.HighlightOp).R << 16) | (ColorOf(SqlTheme.HighlightOp).G << 8) | ColorOf(SqlTheme.HighlightOp).B, "运算符=深灰 #808080");
            Assert.AreSame(SqlTheme.TextPrimary, SqlTheme.HighlightNumber, "SSMS 数字不单独着色=正文色同一引用");
            Assert.AreSame(SqlTheme.TextPrimary, SqlTheme.HighlightBracketId, "SSMS 括号名不单独着色=正文色");
            Assert.AreSame(SqlTheme.TextPrimary, SqlTheme.HighlightType, "SSMS 系统类型不单独着色=正文色");
        }

        [Test]
        public void HighlightPalette_Dark_SsmsHuesReadable()
        {
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            Assert.AreEqual(0x569CD6, (ColorOf(SqlTheme.HighlightKeyword).R << 16) | (ColorOf(SqlTheme.HighlightKeyword).G << 8) | ColorOf(SqlTheme.HighlightKeyword).B, "暗色关键字沿用 Dark+ 蓝");
            Assert.AreEqual(0xDC8AFF, (ColorOf(SqlTheme.HighlightSysFunc).R << 16) | (ColorOf(SqlTheme.HighlightSysFunc).G << 8) | ColorOf(SqlTheme.HighlightSysFunc).B, "暗色系统函数=降饱和品红 #DC8AFF");
            Assert.AreEqual(0x57C785, (ColorOf(SqlTheme.HighlightSysObject).R << 16) | (ColorOf(SqlTheme.HighlightSysObject).G << 8) | ColorOf(SqlTheme.HighlightSysObject).B, "暗色系统对象=亮绿 #57C785");
            Assert.AreEqual(0xD16969, (ColorOf(SqlTheme.HighlightSysProc).R << 16) | (ColorOf(SqlTheme.HighlightSysProc).G << 8) | ColorOf(SqlTheme.HighlightSysProc).B, "暗色系统存储过程 #D16969");
            Assert.AreEqual(0xA6A6B0, (ColorOf(SqlTheme.HighlightOp).R << 16) | (ColorOf(SqlTheme.HighlightOp).G << 8) | ColorOf(SqlTheme.HighlightOp).B, "暗色运算符 #A6A6B0");
            foreach (var b in new[] { SqlTheme.HighlightSysFunc, SqlTheme.HighlightSysObject, SqlTheme.HighlightSysProc, SqlTheme.HighlightOp })
                Assert.Greater(Lum(b), 100, "暗色新增类别亮度须可读（>100）");
            Assert.AreSame(SqlTheme.TextPrimary, SqlTheme.HighlightNumber, "暗色数字同样=正文色");
            Assert.AreSame(SqlTheme.TextPrimary, SqlTheme.HighlightBracketId, "暗色括号名同样=正文色");
            Assert.AreSame(SqlTheme.TextPrimary, SqlTheme.HighlightType, "暗色系统类型同样=正文色");
        }

        // ── ② 结果区重主题：既有网格/消息页/页签行的本地值画刷必须随 ApplyTheme 刷新 ──

        private static SqlBatchResult OkResult()
        {
            return new SqlBatchResult
            {
                Ok = true,
                ElapsedMs = 12,
                Sets =
                {
                    new SqlResultSet { Columns = { "a", "b" }, Rows = { new System.Collections.Generic.List<string> { "1", "x" } } },
                },
                Messages = { "(1 行受影响)" },
            };
        }

        [Test]
        public void ResultView_Retheme_RefreshesExistingGridLocals()
        {
            SqlTheme.Apply(false, null, null, null);   // 亮色下构建（= 用户实录时序）
            var v = new SqlResultView();
            v.Show(OkResult(), "SELECT 1");
            var grid = v.GuiTestFirstGrid;
            Assert.IsNotNull(grid, "应有一个结果网格");
            Assert.AreSame(SqlTheme.CardBg, grid.Background, "构建时网格底=当时 CardBg");

            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");   // 切暗黑
            v.ApplyTheme(true);
            Assert.AreSame(SqlTheme.CardBg, grid.Background, "网格底必须刷到新主题 CardBg（旧 bug 停在亮预设）");
            Assert.AreSame(SqlTheme.TextPrimary, grid.Foreground, "正文前景被单元格继承——必须刷");
            // 2026-10-30 行底改自绘模板（DataGrid.RowBackground 会 coerce 掉行触发器）：重主题
            // 契约改为列样式/行样式整体重建——单元格选区蓝必须换成新主题令牌
            var cellStyle = ((SWC.DataGridTextColumn)grid.Columns[0]).CellStyle;
            var selSetter = cellStyle.Triggers.OfType<SW.Trigger>()
                .SelectMany(t => t.Setters.OfType<SW.Setter>())
                .FirstOrDefault(x => x.Property == SWC.DataGridCell.BackgroundProperty);
            Assert.IsNotNull(selSetter, "单元格选区触发器存在");
            Assert.AreSame(SqlTheme.SelectionBg, selSetter.Value, "选区蓝须随主题重刷");
            Assert.IsNotNull(grid.RowStyle, "行样式已显式挂上（行底 hover/选中走自绘模板）");
        }

        [Test]
        public void ResultView_Retheme_RefreshesMessageAndTabHost()
        {
            SqlTheme.Apply(false, null, null, null);
            var vOk = new SqlResultView();
            vOk.Show(OkResult(), "SELECT 1");
            var vErr = new SqlResultView();
            vErr.Show(SqlBatchResult.Fail("boom"), "SELECT 1");

            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            vOk.ApplyTheme(true);
            vErr.ApplyTheme(true);
            Assert.AreSame(SqlTheme.TextSecondary, vOk.GuiTestMsgBox.Foreground, "消息页成功色须随主题");
            Assert.AreSame(SqlTheme.DangerRed, vErr.GuiTestMsgBox.Foreground, "消息页错误色须随主题");
            Assert.AreSame(SqlTheme.Divider, vOk.GuiTestTabHostBorder, "页签行分隔线须随主题");
        }

        [Test]
        public void ResultView_Retheme_RefreshesStatusBarChrome()
        {
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            v.Show(OkResult(), "SELECT 1");
            var bar = v.GuiTestStatusBar;
            Assert.IsNotNull(v.GuiTestFirstFrame, "结果页=SqlResultFrame 壳");
            Assert.AreSame(SqlTheme.InputBg, bar.GuiTestQuickHost.Background, "快速筛选框底=输入底色");
            Assert.AreSame(SqlTheme.SubWindowBg, bar.GuiTestBottomBar.Background, "状态条底=灰壳");

            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            v.ApplyTheme(true);
            Assert.AreSame(SqlTheme.InputBg, bar.GuiTestQuickHost.Background, "快速筛选框随主题重刷");
            Assert.AreSame(SqlTheme.SubWindowBg, bar.GuiTestBottomBar.Background, "状态条随主题重刷");
            Assert.AreSame(SqlTheme.Divider, bar.GuiTestBottomBar.BorderBrush, "状态条上发丝线随主题");
            Assert.AreSame(SqlTheme.AccentBrush,
                ((SWC.TextBlock)bar.GuiTestClearAllButton.Child).Foreground, "清除全部链接=强调色");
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

        private static void Walk(System.Windows.DependencyObject node, System.Action<System.Windows.DependencyObject> visit)
        {
            visit(node);
            int n = SWM.VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++) Walk(SWM.VisualTreeHelper.GetChild(node, i), visit);
        }

        // ── ③ 结果区滚动条/单元格发丝线（2026-10-29 用户裁定）──

        [Test]
        public void ResultGrid_SubtleScrollBars_SameAsEditor()
        {
            // 结果区滚动条=编辑器同款 16px 轨道细条（DataGrid 模板自带本地 Style，隐式压不住，
            // Loaded 后按走向逐一覆盖）——真实 Window 泵布局让 DataGrid 模板展开出滚动条
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            v.ApplyTheme(false);
            var set = new SqlResultSet();
            for (int i = 0; i < 12; i++) set.Columns.Add("wide_column_" + i);
            for (int r = 0; r < 60; r++)
            {
                var row = new System.Collections.Generic.List<string>();
                for (int i = 0; i < 12; i++) row.Add("value_" + r + "_" + i + "_padding_padding");
                set.Rows.Add(row);
            }
            v.Show(new SqlBatchResult { Ok = true, ElapsedMs = 1, Sets = { set } }, "SELECT 1");
            var w = new SW.Window
            {
                Width = 520, Height = 320,
                Content = v,
                ShowInTaskbar = false,
                WindowStartupLocation = SW.WindowStartupLocation.Manual,
                Left = -32000, Top = -32000,
            };
            try
            {
                w.Show();
                Pump(300);
                System.Windows.Controls.Primitives.ScrollBar vBar = null, hBar = null;
                Walk(v.GuiTestFirstGrid, d =>
                {
                    var sb = d as System.Windows.Controls.Primitives.ScrollBar;
                    if (sb == null) return;
                    if (sb.Orientation == SWC.Orientation.Vertical) vBar = sb;
                    else hBar = sb;
                });
                Assert.IsNotNull(vBar, "竖向细滚动条在网格模板中");
                Assert.AreEqual(16.0, vBar.Width, 0.5, "竖向条宽=16 轨道列（编辑器同款）");
                Assert.IsNotNull(hBar, "宽内容=横向滚动条在网格模板中");
                Assert.AreEqual(16.0, hBar.Height, 0.5, "横向条高=16 轨道列（编辑器同款）");
            }
            finally
            {
                w.Close();
            }
        }

        [Test]
        public void ResultGrid_ScrollBarPillTint_FollowsThemeSwitch()
        {
            // 2026-11-06 用户实录"结果区的滚动条 显示有点问题 看不到"根因：药丸 tint 在
            // CreateStyle 时按当时明暗烙定，主题切换不重建样式——暗色建的网格切亮色后
            // 白 tint 药丸落在白卡上（像素实测轨道整带 FFFFFF）＝滚动条隐身。切换后必须重烙黑 tint。
            SqlTheme.Apply(true, "#539AF0", "#262626", "#E8E8EC");
            var v = new SqlResultView();
            v.ApplyTheme(true);
            var set = new SqlResultSet();
            for (int i = 0; i < 12; i++) set.Columns.Add("wide_column_" + i);
            for (int r = 0; r < 60; r++)
            {
                var row = new System.Collections.Generic.List<string>();
                for (int i = 0; i < 12; i++) row.Add("value_" + r + "_" + i + "_padding_padding");
                set.Rows.Add(row);
            }
            v.Show(new SqlBatchResult { Ok = true, ElapsedMs = 1, Sets = { set } }, "SELECT 1");
            var w = new SW.Window
            {
                Width = 520, Height = 320,
                Content = v,
                ShowInTaskbar = false,
                WindowStartupLocation = SW.WindowStartupLocation.Manual,
                Left = -32000, Top = -32000,
            };
            try
            {
                w.Show();
                Pump(300);
                var darkThumb = FindThumb(FindBar(v.GuiTestFirstGrid, SWC.Orientation.Vertical));
                Assert.IsNotNull(darkThumb, "暗色网格滚动条滑块在模板中");
                var darkColor = ColorOf(darkThumb.Background);
                Assert.AreEqual(0x1A, darkColor.A, "idle 药丸透明度");
                Assert.AreEqual(255, darkColor.R, "暗色药丸=白 tint");

                SqlTheme.Apply(false, null, null, null);
                v.ApplyTheme(false);
                Pump(300);
                var lightThumb = FindThumb(FindBar(v.GuiTestFirstGrid, SWC.Orientation.Vertical));
                Assert.IsNotNull(lightThumb, "重刷后滚动条滑块模板已重建");
                var lightColor = ColorOf(lightThumb.Background);
                Assert.AreEqual(0x1A, lightColor.A, "idle 药丸透明度");
                Assert.AreEqual(0, lightColor.R, "亮色药丸=黑 tint（白 tint 落在白卡上=隐身）");
                Assert.AreEqual(0, lightColor.G);
                Assert.AreEqual(0, lightColor.B);
            }
            finally
            {
                w.Close();
            }
        }

        [Test]
        public void ResultGrid_HorizontalBar_AdaptsAxis_WhenTemplateExpandsAfterLoad()
        {
            // 2026-11-06 用户实录"水平滚动条也有问题"根因：结果区先以 Collapsed 挂树（宿主页签
            // 时序），Loaded 遍历时 DataGrid 模板尚未展开；显形后新建的横条只能拿隐式样式，
            // 而旧隐式样式是竖条专用（Width/MinWidth/MaxWidth=16）——横条被钉成 16px 宽、
            // 滑块沿轨道压成圆点（线上像素实测：16px 宽居中横条 + 8×13px 圆点，轨道其余全白）。
            // 隐式样式必须按 Orientation 自适应（竖=16 宽 / 横=16 高 + 横模板）。
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            v.ApplyTheme(false);
            var set = new SqlResultSet();
            for (int i = 0; i < 12; i++) set.Columns.Add("wide_column_" + i);
            for (int r = 0; r < 60; r++)
            {
                var row = new System.Collections.Generic.List<string>();
                for (int i = 0; i < 12; i++) row.Add("value_" + r + "_" + i + "_padding_padding");
                set.Rows.Add(row);
            }
            v.Show(new SqlBatchResult { Ok = true, ElapsedMs = 1, Sets = { set } }, "SELECT 1");
            v.Visibility = SW.Visibility.Collapsed;   // 挂树时还没展开 → 模板晚于 Loaded
            var w = new SW.Window
            {
                Width = 520, Height = 320,
                Content = v,
                ShowInTaskbar = false,
                WindowStartupLocation = SW.WindowStartupLocation.Manual,
                Left = -32000, Top = -32000,
            };
            try
            {
                w.Show();
                Pump(300);
                v.Visibility = SW.Visibility.Visible;   // 展开才测布局 → 横条此刻才创建
                Pump(300);
                var hBar = FindBar(v.GuiTestFirstGrid, SWC.Orientation.Horizontal);
                Assert.IsNotNull(hBar, "宽内容=横向滚动条在网格模板中");
                Assert.Greater(hBar.ActualWidth, 100, "横条须吃满可用宽度（旧 bug=16px 竖条几何）");
                Assert.AreEqual(16.0, hBar.ActualHeight, 0.5, "横条轨高=16px");
                var thumb = FindThumb(hBar);
                Assert.IsNotNull(thumb, "横条滑块在模板中");
                Assert.GreaterOrEqual(thumb.ActualWidth, 79.0, "滑块保底最小长 80px");
                Assert.LessOrEqual(thumb.ActualWidth, hBar.ActualWidth,
                    "滑块必须夹在轨道内（旧 bug=轨道 16px 宽、滑块压成圆点）");
            }
            finally
            {
                w.Close();
            }
        }

        [Test]
        public void HorizontalScrollBar_MinThumbLength_80Dips()
        {
            // 最小滑块长走系统参数资源键（×2，WPF Track 取半）——竖向早有覆盖，横向同口径。
            // 晚建的横条（隐式样式）也必须拿到：大结果集横条滑块否则缩成 8px 点。
            SqlTheme.Apply(false, null, null, null);
            var root = new SWC.Grid();
            SqlSubtleScrollBar.InstallVertical(root);
            var bar = new System.Windows.Controls.Primitives.ScrollBar
            {
                Orientation = SWC.Orientation.Horizontal,
                Minimum = 0,
                Maximum = 100000,
                ViewportSize = 1,
            };
            root.Children.Add(bar);
            var w = new SW.Window
            {
                Width = 600, Height = 80,
                Content = root,
                ShowInTaskbar = false,
                WindowStartupLocation = SW.WindowStartupLocation.Manual,
                Left = -32000, Top = -32000,
            };
            try
            {
                w.Show();
                Pump(200);
                Assert.AreEqual(16.0, bar.ActualHeight, 0.5, "隐式样式对横条=16px 轨高");
                var thumb = FindThumb(bar);
                Assert.IsNotNull(thumb, "横条滑块在模板中");
                Assert.AreEqual(80.0, thumb.ActualWidth, 0.5, "横向滑块最小长=80px（系统参数键×2）");
            }
            finally
            {
                w.Close();
            }
        }

        private static System.Windows.Controls.Primitives.ScrollBar FindBar(
            SW.DependencyObject root, SWC.Orientation orientation)
        {
            System.Windows.Controls.Primitives.ScrollBar found = null;
            Walk(root, d =>
            {
                var sb = d as System.Windows.Controls.Primitives.ScrollBar;
                if (found == null && sb != null && sb.Orientation == orientation) found = sb;
            });
            return found;
        }

        private static System.Windows.Controls.Primitives.Thumb FindThumb(SW.DependencyObject root)
        {
            System.Windows.Controls.Primitives.Thumb found = null;
            Walk(root, d => { if (found == null) found = d as System.Windows.Controls.Primitives.Thumb; });
            return found;
        }

        [Test]
        public void ResultCells_Hairlines_BothDirections()
        {
            // 2026-10-29 用户裁定"单元格用极细线分隔"：1px Divider 横竖双线（原先只竖不横）
            SqlTheme.Apply(false, null, null, null);
            var v = new SqlResultView();
            v.ApplyTheme(false);
            var set = new SqlResultSet { Columns = { "a" }, Rows = { new System.Collections.Generic.List<string> { "1" } } };
            v.Show(new SqlBatchResult { Ok = true, ElapsedMs = 1, Sets = { set } }, "SELECT 1");
            // 2026-10-30：单元格样式从 view 隐式资源改为列级 CellStyle（显式赋值才能跨主题重刷）
            var cellStyle = ((SWC.DataGridTextColumn)v.GuiTestFirstGrid.Columns[0]).CellStyle;
            Assert.IsNotNull(cellStyle, "列级单元格样式已挂");
            var setter = cellStyle.Setters.OfType<SW.Setter>()
                .FirstOrDefault(x => x.Property == SWC.DataGridCell.BorderThicknessProperty);
            Assert.IsNotNull(setter, "BorderThickness 设置项存在");
            var t = (SW.Thickness)setter.Value;
            Assert.AreEqual(1.0, t.Right, "列右缘发丝线");
            Assert.AreEqual(1.0, t.Bottom, "行底缘发丝线（横向分隔）");
        }
    }
}

using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using SW = System.Windows;
using SWM = System.Windows.Media;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 命令栏（2026-11-01 方案C，用户裁定「方案c」+同日二次裁定「执行的图标改为跟以前一样、
    /// 图标组放右面」——docs/plugins/sql-toolbar-proposals.html）：页签条回归纯页签（执行/
    /// 计划×2/结果区迁出），连接路径栏 25→34px 升级命令栏。2026-11-06 用户裁定两簇对调：
    /// 左＝连接簇｜执行(旧款绿▶/红■图标钮)→预估/实际→结果区｜注释；右端＝打开/保存脚本
    /// （其后不显示任何文字——同日裁定「不要在结果区按钮后面显示任何信息」，瞬态提示改落
    /// 常驻状态条；连接管理图标钮九次裁定撤除，入口收进端点菜单）。
    /// 本文件锁三件事：①结构归属（执行钮在命令栏不在页签条，且为图标级小钮非文字主按钮；
    /// 打开/保存钉右端、执行组在前）；②保存脚本写回语义（打开脚本带入源路径=直接写回，
    /// UTF-8 带 BOM；无页签给提示）；③宽度不填行。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlCommandBarTests
    {
        private string _dir;
        private SqlPaneSettings _origSettings;

        [SetUp]
        public void MakeTempDir()
        {
            _dir = Path.Combine(Path.GetTempPath(), "winagent-sql-cmdbar-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { AiSuggestions = false, CompletionEnabled = true });
        }

        [TearDown]
        public void Cleanup()
        {
            SqlPaneSettingsStore.Default.Save(_origSettings);
            try { Directory.Delete(_dir, true); } catch { }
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

        private static bool IsDescendantOf(SW.DependencyObject node, SW.DependencyObject ancestor)
        {
            for (var d = node; d != null; d = SWM.VisualTreeHelper.GetParent(d))
                if (ReferenceEquals(d, ancestor)) return true;
            return false;
        }

        [Test]
        public void CommandBar_ExecIconLivesInConnBar_NotInTabStrip()
        {
            var pane = NewPane();
            try
            {
                var connBar = pane.GuiTestConnBar;
                var strip = pane.GuiTestToolStrip;
                Assert.IsNotNull(connBar, "命令栏宿主存在");
                Assert.AreEqual(34, connBar.ActualHeight, 0.5, "命令栏行高 34px（连接路径栏升级）");
                Assert.IsTrue(IsDescendantOf(pane.GuiTestExecBtn, connBar), "执行钮必须挂在命令栏");
                Assert.IsFalse(IsDescendantOf(pane.GuiTestExecBtn, strip), "页签条回归纯页签——执行钮不得留在页签条");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_ExecIconIsOldStyleCompactIcon()
        {
            // 2026-11-01 二次裁定「执行的图标还是改为跟以前一样」：旧款图标钮（内边距 4+16+4
            // =24px，2026-11-08 紧凑裁定从 28px 收紧），不是带文字的主按钮——宽度锁 <40px
            // 与「▶执行▾」主按钮（~70px）划清界限。
            var pane = NewPane();
            try
            {
                Assert.Greater(pane.GuiTestExecBtnWidth, 10, "宽度>0（命令栏已布局）");
                Assert.Less(pane.GuiTestExecBtnWidth, 40, "执行钮必须是旧款图标级小钮（<40px），不得回退成文字主按钮");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_FileButtonsAtRightEnd_ExecGroupInFront()
        {
            // 2026-11-06 用户裁定「打开脚本/保存移动到右端，执行、执行计划、结果区显示按钮
            // 放在前面，即他们的位置对调」：左簇=连接胶囊→执行→预估→实际→结果区→注释→格式化；
            // 右端=打开/保存（保持打开在前、保存在最后的原序，保存贴命令栏右缘）。
            var pane = NewPane();
            try
            {
                Assert.AreEqual("执行,预估,实际,结果区,撤销,重做,注释,格式化,打开,保存", pane.GuiTestConnBarActionOrder,
                    "执行组在前、打开/保存钉右端（两簇位置对调；撤销/重做在注释前、格式化接在注释后）");
                Assert.AreEqual(10, pane.GuiTestSaveScriptBtnRightGap, 0.5,
                    "保存钮贴命令栏右缘（=命令栏右内边距 10）");
                Assert.Greater(pane.GuiTestOpenScriptBtnX, pane.GuiTestConnBar.ActualWidth * 0.5,
                    "打开钮落在命令栏右半段（不再紧跟连接胶囊）");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_UndoRedo_SitBeforeComment_DisabledWithoutHistory()
        {
            // 2026-11-08 用户需求「在注释图标前增加撤销和反撤销图标」：编辑簇顺序=撤销→重做→
            // 注释→格式化；新页签没有历史=两枚灰显禁用（保留 tooltip 记快捷键）。
            var pane = NewPane();
            try
            {
                Assert.Less(pane.GuiTestUndoBtnX, pane.GuiTestRedoBtnX, "撤销在重做左侧");
                Assert.Less(pane.GuiTestRedoBtnX, pane.GuiTestCommentBtnX, "撤销/重做位于注释图标前");
                Assert.IsFalse(pane.GuiTestUndoEnabled, "无历史=撤销禁用");
                Assert.IsFalse(pane.GuiTestRedoEnabled, "无历史=重做禁用");
                Assert.AreEqual(0.4, pane.GuiTestUndoOpacity, 0.01, "禁用态灰显");
                StringAssert.Contains("撤销 (Ctrl+Z)", pane.GuiTestUndoRedoTips, "撤销 tooltip 带快捷键");
                StringAssert.Contains("重做 (Ctrl+Y / Ctrl+Shift+Z)", pane.GuiTestUndoRedoTips, "重做 tooltip 带快捷键");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_UndoRedo_DriveActiveEditorHistory()
        {
            // 按钮直接驱动活动页签的 TextBox undo 栈：键入→撤销回退→重做恢复；状态同步。
            var pane = NewPane();
            try
            {
                pane.GuiTestEditor.Text = "SELECT 1";
                pane.GuiTestEditor.CaretIndex = 8;
                pane.GuiTestClearUndo();   // 宿主内 Text= 会记一条 undo 单元（实测），显式清到无历史基线
                Assert.IsFalse(pane.GuiTestUndoEnabled, "清栈后无历史");
                pane.GuiTestTypeChar(' ');
                Assert.IsTrue(pane.GuiTestUndoEnabled, "键入=撤销可用");
                Assert.IsFalse(pane.GuiTestRedoEnabled, "未撤销=重做不可用");
                pane.GuiTestClickUndo();
                Assert.AreEqual("SELECT 1", pane.GuiTestEditor.Text, "撤销回退键入");
                Assert.IsTrue(pane.GuiTestRedoEnabled, "撤销后=重做可用");
                pane.GuiTestClickRedo();
                Assert.AreEqual("SELECT 1 ", pane.GuiTestEditor.Text, "重做恢复键入");
                Assert.IsTrue(pane.GuiTestUndoEnabled, "重做后=撤销仍可用");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_UndoRedo_RepaintWithThemeAndAvailability()
        {
            // 图标画刷同时承担主题+可用态：禁用=TextTertiary、可用=TextSecondary（暗色同款令牌）。
            var pane = NewPane();
            try
            {
                SqlTheme.Apply(true, null, null, null);
                pane.ApplyTheme(true);
                var tertiary = ((SWM.SolidColorBrush)SqlTheme.TextTertiary).Color;
                Assert.AreEqual(tertiary, ((SWM.SolidColorBrush)pane.GuiTestUndoIconBrush).Color, "暗色无历史=撤销灰");
                Assert.AreEqual(tertiary, ((SWM.SolidColorBrush)pane.GuiTestRedoIconBrush).Color, "暗色无历史=重做灰");

                pane.GuiTestTypeChar('X');   // 产生一次可撤销编辑
                SqlTheme.Apply(false, null, null, null);
                pane.ApplyTheme(false);
                var lightSecondary = ((SWM.SolidColorBrush)SqlTheme.TextSecondary).Color;
                var lightTertiary = ((SWM.SolidColorBrush)SqlTheme.TextTertiary).Color;
                Assert.AreEqual(lightSecondary, ((SWM.SolidColorBrush)pane.GuiTestUndoIconBrush).Color, "亮色可用=撤销常色");
                Assert.AreEqual(lightTertiary, ((SWM.SolidColorBrush)pane.GuiTestRedoIconBrush).Color, "亮色无重做=重做仍灰");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_IconButtons_Compact24px()
        {
            // 2026-11-08 用户裁定「现在的图标我觉得太大了，不够紧凑」：图标钮 28×26→24×24
            //（内边距 6,5→4,4），编辑簇四钮相邻 24px 等距；字形仍 16 网格（自然尺寸不缩）。
            var pane = NewPane();
            try
            {
                Assert.AreEqual(
                    "执行:24x24,预估:24x24,实际:24x24,结果区:24x24,撤销:24x24,重做:24x24,注释:24x24,格式化:24x24,打开:24x24,保存:24x24",
                    pane.GuiTestConnBarIconMetrics, "命令栏十枚图标钮统一 24×24（紧凑裁定）");
                Assert.AreEqual(24, pane.GuiTestRedoBtnX - pane.GuiTestUndoBtnX, 0.5, "撤销→重做相邻 24px");
                Assert.AreEqual(24, pane.GuiTestCommentBtnX - pane.GuiTestRedoBtnX, 0.5, "重做→注释相邻 24px");
                Assert.AreEqual(16, pane.GuiTestUndoIcon.Width, 0.01, "字形仍 16 网格（只收间距不缩字形）");
                Assert.AreEqual(16, pane.GuiTestUndoIcon.Height, 0.01, "字形仍 16 网格");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_PlanIcons_MatchVsCodeMssql()
        {
            // 2026-11-08 用户裁定「预估执行计划和实际执行计划图标的样式，对齐 vscode mssql 的
            // 预估执行计划和实际执行计划图标」：预估=microsoft/vscode-mssql media/executionPlan.svg
            // 的实心框树；实际=media/enableActualExecutionPlan.svg 的空心方块+双向箭头。
            // 两枚都是**填充件**（旧实现是 Lucide 线稿），路径串 1:1 采用原坐标，颜色接主题。
            const string est = "M13.06,10.49H15v5H10.22v-5h1.89v-2H3.59v2H5.48v5H.75v-5h1.9v-3H7.38v-2H5.48v-5h4.74v5H8.33v2h4.74Z";
            const string act = "M5,5H0V0H5ZM1,4H4V1H1Z M16,5H11V0h5ZM12,4h3V1H12Z M7.975.525l.75.75-.684.692H11V3.033H8.041l.684.692-.75.75L6,2.5Z M5,16H0V11H5ZM1,15H4V12H1Z M4.475,7.975l-.75.75-.692-.684V11H1.967V8.041l-.692.684-.75-.75L2.5,6Z";
            var pane = NewPane();
            try
            {
                Assert.AreEqual(est, pane.GuiTestPlanEstGlyph, "预估=vscode-mssql executionPlan 原路径");
                Assert.AreEqual(act, pane.GuiTestPlanExecGlyph, "实际=vscode-mssql enableActualExecutionPlan 原路径");
                Assert.IsTrue(pane.GuiTestPlanIconsFilled, "两枚都是填充件（Fill≠null、Stroke=null），不得退回线稿");
                Assert.AreEqual(SqlTheme.TextSecondary, pane.GuiTestPlanEstIconFill, "预估填充=主题 TextSecondary");
                Assert.AreEqual(SqlTheme.TextSecondary, pane.GuiTestPlanExecIconFill, "实际填充=主题 TextSecondary");
                Assert.AreEqual(16, pane.GuiTestPlanIconSize, 0.01, "16 网格自然尺寸");

                // 2026-11-08 二次裁定「这2个图标的大小有点大，跟其他的不匹配」：原样落笔墨迹
                // 预估 14.25×15 / 实际 16×16，比邻居（注释 13×13、格式化 14×12、撤销 12×12）
                // 大一圈；改为居中缩放 0.85/0.80，墨迹落到 12.1×12.8 / 12.8×12.8，与邻居同档。
                Assert.AreEqual(0.85, pane.GuiTestPlanEstScale, 0.001, "预估图标缩 0.85");
                Assert.AreEqual(0.80, pane.GuiTestPlanExecScale, 0.001, "实际图标缩 0.80");
                Assert.IsTrue(pane.GuiTestPlanIconsScaleCentered, "两枚都绕 16 网格中心缩放（钮内居中，不偏角）");
                Assert.AreEqual(12.11, pane.GuiTestPlanEstInkSize.Width, 0.05, "预估墨迹宽≈12.1（邻居 12–13）");
                Assert.AreEqual(12.75, pane.GuiTestPlanEstInkSize.Height, 0.05, "预估墨迹高≈12.8");
                Assert.AreEqual(12.8, pane.GuiTestPlanExecInkSize.Width, 0.05, "实际墨迹宽=12.8");
                Assert.AreEqual(12.8, pane.GuiTestPlanExecInkSize.Height, 0.05, "实际墨迹高=12.8");
                Assert.LessOrEqual(pane.GuiTestPlanEstInkSize.Width, 13.0, "预估墨迹不得超出邻居上限 13px");
                Assert.LessOrEqual(pane.GuiTestPlanExecInkSize.Height, 13.0, "实际墨迹不得超出邻居上限 13px");
                Assert.GreaterOrEqual(pane.GuiTestPlanEstInkSize.Width, 11.5, "预估墨迹不得小到发虚");
                Assert.GreaterOrEqual(pane.GuiTestPlanExecInkSize.Width, 11.5, "实际墨迹不得小到发虚");

                // 形态语义（不依赖栅格化）：预估=三块实心框树；实际=空格+实心箭头
                Assert.IsTrue(pane.GuiTestPlanEstContains(8, 3), "预估上框实心");
                Assert.IsTrue(pane.GuiTestPlanEstContains(3, 13), "预估左下框实心");
                Assert.IsTrue(pane.GuiTestPlanEstContains(12.5, 13), "预估右下框实心");
                Assert.IsFalse(pane.GuiTestPlanEstContains(8, 13), "预估两下框之间留空");
                Assert.IsFalse(pane.GuiTestPlanExecContains(2.5, 2.5), "实际方块是空心框");
                Assert.IsTrue(pane.GuiTestPlanExecContains(0.5, 2.5), "实际方块描边有墨");
                Assert.IsTrue(pane.GuiTestPlanExecContains(8, 2.5), "实际横向双向箭头实心");
                Assert.IsTrue(pane.GuiTestPlanExecContains(2.5, 8), "实际纵向双向箭头实心");

                SqlTheme.Apply(true, null, null, null);
                pane.ApplyTheme(true);
                var darkSecondary = ((SWM.SolidColorBrush)SqlTheme.TextSecondary).Color;
                Assert.AreEqual(darkSecondary, ((SWM.SolidColorBrush)pane.GuiTestPlanEstIconFill).Color, "暗色预估图标随主题复涂");
                Assert.AreEqual(darkSecondary, ((SWM.SolidColorBrush)pane.GuiTestPlanExecIconFill).Color, "暗色实际图标随主题复涂");
            }
            finally
            {
                SqlTheme.Apply(false, null, null, null);
                pane.Shutdown();
            }
        }

        [Test]
        public void CommandBar_UndoRedo_GlyphsPaintPixels()
        {
            // 像素取证：两枚线稿图标真的画出笔画（不是空 Path），且互为镜像=不是同一张图。
            // 环境栅格化失效（锁屏/断开会话）时跳过。
            if (!RenderProbe.RasterizerWorks) Assert.Ignore("WPF 栅格化在本会话不可用（环境问题，非产品缺陷）");
            var pane = NewPane();
            try
            {
                pane.GuiTestTypeChar('X');
                pane.GuiTestTypeChar('Y');
                pane.GuiTestClickUndo();   // 两枚钮同时可用（否则禁用透明度把笔画淡到背景里）
                Assert.IsTrue(pane.GuiTestUndoEnabled && pane.GuiTestRedoEnabled, "双钮可用态取像素");

                var undoIcon = pane.GuiTestUndoIcon;
                Assert.AreEqual(16, undoIcon.Width, "撤销图标 16 网格宽");
                Assert.AreEqual(16, undoIcon.Height, "撤销图标 16 网格高");

                var rtb = new SWM.Imaging.RenderTargetBitmap(1000, 700, 96, 96, SWM.PixelFormats.Pbgra32);
                rtb.Render(pane);
                var px = new byte[1000 * 700 * 4];
                rtb.CopyPixels(px, 1000 * 4, 0);
                Func<SW.FrameworkElement, SW.Rect> rectOf = el =>
                {
                    var p = el.TranslatePoint(new SW.Point(0, 0), pane);
                    return new SW.Rect(p.X, p.Y, el.ActualWidth, el.ActualHeight);
                };
                Func<SW.Rect, System.Collections.Generic.List<bool>> inkMask = r =>
                {
                    var bits = new System.Collections.Generic.List<bool>();
                    for (int y = (int)Math.Round(r.Top); y < (int)Math.Round(r.Bottom); y++)
                        for (int x = (int)Math.Round(r.Left); x < (int)Math.Round(r.Right); x++)
                        {
                            int i = (y * 1000 + x) * 4;
                            int lum = px[i] + px[i + 1] + px[i + 2];
                            bits.Add(px[i + 3] > 200 && lum < 600);
                        }
                    return bits;
                };
                Func<SW.Rect, SW.Rect> inkBox = r =>
                {
                    int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
                    for (int y = (int)Math.Round(r.Top); y < (int)Math.Round(r.Bottom); y++)
                        for (int x = (int)Math.Round(r.Left); x < (int)Math.Round(r.Right); x++)
                        {
                            int i = (y * 1000 + x) * 4;
                            int lum = px[i] + px[i + 1] + px[i + 2];
                            if (px[i + 3] > 200 && lum < 600)
                            {
                                if (x < x0) x0 = x;
                                if (x > x1) x1 = x;
                                if (y < y0) y0 = y;
                                if (y > y1) y1 = y;
                            }
                        }
                    return x1 < 0 ? SW.Rect.Empty : new SW.Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
                };
                var undoRect = rectOf(pane.GuiTestUndoBtn);
                var redoRect = rectOf(pane.GuiTestRedoBtn);
                Assert.Greater(undoRect.X, 0, "撤销钮已排版");
                Assert.AreEqual(undoRect.Width, redoRect.Width, 0.5, "双钮同宽（可逐像素对照）");
                var u = inkMask(undoRect);
                var r = inkMask(redoRect);
                Assert.Greater(u.FindAll(b => b).Count, 15, "撤销图标画出笔画");
                Assert.Greater(r.FindAll(b => b).Count, 15, "重做图标画出笔画");
                int diff = 0;
                for (int i = 0; i < Math.Min(u.Count, r.Count); i++) if (u[i] != r[i]) diff++;
                Assert.Greater(diff, 8, "撤销/重做互为镜像，不是同一张图");

                // 2026-11-08 紧凑裁定：undo-2/redo-2 是 11×11 的见方字形（旧扁宽弧 14×8，
                // 在钮里显大）；笔画外接框 ≤13、居中留白两侧差 ≤2。
                var undoBox = inkBox(undoRect);
                var redoBox = inkBox(redoRect);
                Assert.GreaterOrEqual(undoBox.Width, 10, "撤销字形不小于 10px（别缩成小点）");
                Assert.LessOrEqual(undoBox.Width, 13, "撤销字形 ≤13px 宽（旧扁宽弧 14px 太长）");
                Assert.GreaterOrEqual(undoBox.Height, 10, "撤销字形不小于 10px 高");
                Assert.LessOrEqual(undoBox.Height, 13, "撤销字形 ≤13px 高（与注释/格式化同光学尺寸）");
                Assert.AreEqual(undoBox.Width, redoBox.Width, 0.5, "镜像同宽");
                Assert.AreEqual(undoBox.Height, redoBox.Height, 0.5, "镜像同高");
                Assert.LessOrEqual(Math.Abs((undoBox.X - undoRect.X) - (undoRect.Right - undoBox.Right)), 2,
                    "撤销字形水平居中");
                Assert.LessOrEqual(Math.Abs((undoBox.Y - undoRect.Y) - (undoRect.Bottom - undoBox.Bottom)), 2,
                    "撤销字形垂直居中");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_CommentIcon_IsSsmsTwoToneGlyph()
        {
            // 2026-11-02 用户裁定「改为跟 ssms 一样的注释图标」：SSMS Query Editor 的
            // Comment Selection 图标=段落式文本行（顶行左侧短标记），中间两行染绿。
            var pane = NewPane();
            try
            {
                Assert.AreEqual("4+2", pane.GuiTestCommentIconGlyph, "灰行 4 段 + 绿行 2 段（SSMS 同款段落）");
                var green = ((SWM.SolidColorBrush)pane.GuiTestCommentIconGreenBrush).Color;
                var expect = ((SWM.SolidColorBrush)SqlTheme.SuccessGreen).Color;
                Assert.AreEqual(expect, green, "绿行取 SuccessGreen");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_CommentIcon_RepaintsWithTheme()
        {
            var pane = NewPane();
            try
            {
                SqlTheme.Apply(true, null, null, null);
                pane.ApplyTheme(true);
                var green = ((SWM.SolidColorBrush)pane.GuiTestCommentIconGreenBrush).Color;
                Assert.AreEqual(((SWM.SolidColorBrush)SqlTheme.SuccessGreen).Color, green, "暗色下绿行重涂为暗色 SuccessGreen");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void CommandBar_TwoPills_EndpointAndDb_EndpointMenuListsAll()
        {
            // 2026-11-02 六次裁定「连接胶囊改为两个：端点+数据库」：两枚 24px 胶囊并排；
            // 未连接=数据库胶囊整枚隐藏；端点菜单列全部端点+尾段动作；右端图标组照旧常显。
            var pane = NewPane();
            try
            {
                pane.GuiTestSetConnProfiles(
                    new SqlProfile { Name = "端点A", Server = "srvA", Database = "dbA" },
                    new SqlProfile { Name = "端点B", Server = "srvB", Database = "dbB" });
                Assert.IsTrue(IsDescendantOf(pane.GuiTestConnPill, pane.GuiTestConnBar), "端点胶囊挂在命令栏左侧");
                pane.UpdateLayout();
                Assert.AreEqual(24, pane.GuiTestConnPill.ActualHeight, 0.5, "端点胶囊高 24px");
                Assert.AreNotEqual(SW.Visibility.Visible, pane.GuiTestConnDbPill.Visibility, "未连接=数据库胶囊隐藏");
                Assert.AreEqual(SqlPane.ConnPillsTotalWidth, pane.GuiTestConnPillHost.ActualWidth, 0.5,
                    "未连接=容器仍占固定总宽（八次裁定「未连接时也这么长」）");
                Assert.AreEqual(SqlPane.ConnPillsTotalWidth - 2, pane.GuiTestConnPill.ActualWidth, 0.5,
                    "单枚端点胶囊独占整段（总宽-自身右外边距）");
                var menu = pane.GuiTestEndpointMenuText;
                StringAssert.Contains("端点A", menu, "端点 A 在列表");
                StringAssert.Contains("端点B", menu, "端点 B 在列表");
                StringAssert.Contains("新建连接", menu, "动作段新建连接");
                StringAssert.Contains("查询页签", menu, "连接管理段并入同一卡片（2026-11-06 十四次裁定）");
                StringAssert.DoesNotContain("新建查询", menu, "菜单不重复新建查询（页签条 + / Ctrl+T 已覆盖）");
                Assert.IsTrue(pane.GuiTestConnBarRightGroupVisible, "执行组四枚图标全部常显（不收纳）");
                Assert.AreEqual(2, pane.GuiTestConnBarRightButtonCount,
                    "右端只剩打开/保存两枚文件钮（2026-11-06 两簇对调）");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ConnMenu_TwoPills_ActiveEndpointAndDbDropdown()
        {
            // 已连接：数据库胶囊现身，端点菜单活动项 ★ 置灰+断开本页连接；两枚胶囊各自独立下拉。
            var pane = NewPane();
            try
            {
                var profileA = new SqlProfile { Name = "端点A", Server = "srvA", Database = "dbA", User = "sa" };
                pane.GuiTestSetConnProfiles(
                    profileA,
                    new SqlProfile { Name = "端点B", Server = "srvB", Database = "dbB" });
                pane.UpdateLayout();
                double idleOpenX = pane.GuiTestOpenScriptBtnX;
                pane.GuiTestConnectActiveTab(profileA, pane.GuiTestTabSessionAt(0));
                pane.UpdateLayout();
                Assert.AreEqual(SW.Visibility.Visible, pane.GuiTestConnDbPill.Visibility, "已连接=数据库胶囊现身");
                Assert.AreEqual(24, pane.GuiTestConnDbPill.ActualHeight, 0.5, "数据库胶囊高 24px");
                Assert.AreEqual(SqlPane.ConnPillsTotalWidth, pane.GuiTestConnPillHost.ActualWidth, 0.5,
                    "两枚同时可见=容器固定总宽（七次裁定）");
                Assert.AreEqual(SqlPane.ConnPillsTotalWidth,
                    pane.GuiTestConnPill.ActualWidth + pane.GuiTestConnDbPill.ActualWidth + 4, 0.5,
                    "两枚宽度互补分掉总宽（4=两枚各 2px 右外边距）");
                Assert.AreEqual(idleOpenX, pane.GuiTestOpenScriptBtnX, 0.5,
                    "连/断切换不推动右侧按钮（未连接同长，八次裁定）");

                var menu = pane.GuiTestEndpointMenuText;
                StringAssert.Contains("★ 端点A", menu, "活动端点带 ★ 前缀");
                StringAssert.Contains("断开本页连接", menu, "已连接=端点菜单尾可断开本页连接");
                StringAssert.Contains("端点B", menu, "非活动端点仍在列表");
                StringAssert.DoesNotContain("切换连接…", menu, "不再有旧卡文案");

                var dbMenu = pane.GuiTestDbMenuText;
                StringAssert.Contains("加载中…", dbMenu, "库列表异步加载（离屏=占位）");

                Assert.IsTrue(pane.GuiTestConnDisconnectVisible, "已连接=断开本页连接可用");
                pane.GuiTestClickEndpointPill();
                Assert.IsTrue(pane.GuiTestConnMenuOpen, "点端点胶囊=开端点菜单");
                pane.GuiTestClickEndpointPill();
                Assert.IsFalse(pane.GuiTestConnMenuOpen, "再点关闭");
                pane.GuiTestClickDbPill();
                Assert.IsTrue(pane.GuiTestConnMenuOpen, "点数据库胶囊=开库菜单");
                pane.GuiTestClickDbPill();
                Assert.IsFalse(pane.GuiTestConnMenuOpen, "再点关闭");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ConnPills_LongNamesShiftSplit_TotalStaysFixed()
        {
            // 七次裁定「两个胶囊总长度固定，两个胶囊长度可以互补」：长短名切换只挪内部
            // 分割线（端点让库、库让端点），总宽与右侧打开/保存位置不动。
            var pane = NewPane();
            try
            {
                var shortP = new SqlProfile { Name = "端点A", Server = "srvA", Database = "dbA" };
                pane.GuiTestSetConnProfiles(shortP);
                pane.GuiTestConnectActiveTab(shortP, pane.GuiTestTabSessionAt(0));
                pane.UpdateLayout();
                double shortEp = pane.GuiTestConnPill.ActualWidth;
                double shortDb = pane.GuiTestConnDbPill.ActualWidth;
                double shortOpenX = pane.GuiTestOpenScriptBtnX;
                Assert.AreEqual(SqlPane.ConnPillsTotalWidth, shortEp + shortDb + 4, 0.5, "短名合计=总宽");

                var longEpP = new SqlProfile
                {
                    Name = "示例库-核心交易主实例-华东一区",
                    Server = "192.0.2.141,1433",
                    Database = "dbA",
                };
                pane.GuiTestConnectActiveTab(longEpP, pane.GuiTestTabSessionAt(0));
                pane.UpdateLayout();
                double longEp = pane.GuiTestConnPill.ActualWidth;
                double longEpDb = pane.GuiTestConnDbPill.ActualWidth;
                Assert.AreEqual(SqlPane.ConnPillsTotalWidth, pane.GuiTestConnPillHost.ActualWidth, 0.5,
                    "长端点名切换后总宽仍固定");
                Assert.AreEqual(SqlPane.ConnPillsTotalWidth, longEp + longEpDb + 4, 0.5, "长端点名合计=总宽");
                Assert.Greater(longEp, shortEp, "长端点名把分割线往库侧推");
                Assert.Less(longEpDb, shortDb, "库胶囊让位（互补）");

                var longDbP = new SqlProfile
                {
                    Name = "端点A",
                    Server = "srvA",
                    Database = "AdventureWorks2022_Production",
                };
                pane.GuiTestConnectActiveTab(longDbP, pane.GuiTestTabSessionAt(0));
                pane.UpdateLayout();
                double longDbEp = pane.GuiTestConnPill.ActualWidth;
                double longDb = pane.GuiTestConnDbPill.ActualWidth;
                Assert.AreEqual(SqlPane.ConnPillsTotalWidth, longDbEp + longDb + 4, 0.5, "长库名合计=总宽");
                Assert.Greater(longDb, shortDb, "长库名把分割线往端点侧推");
                Assert.Less(longDbEp, shortEp, "端点胶囊让位（互补）");
                Assert.AreEqual(shortOpenX, pane.GuiTestOpenScriptBtnX, 0.5, "打开钮不被名称长度推动");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ConnPills_SplitWidths_ComplementaryAndDegradable()
        {
            // 纯函数锁分配口径：有余量两枚均分；超宽时短的一枚先不让位（保持自然宽），
            // 两枚都到下限仍超宽则等比例退化，总宽始终守住。
            double ep, db;
            SqlPane.SplitConnPillWidths(70, 50, 216, out ep, out db);
            Assert.AreEqual(216, ep + db, 0.01, "短名合计=可用总宽");
            Assert.AreEqual(ep - 70, db - 50, 0.01, "余量两枚均分（互补）");

            SqlPane.SplitConnPillWidths(500, 50, 216, out ep, out db);
            Assert.AreEqual(216, ep + db, 0.01, "超宽时总宽仍固定");
            Assert.AreEqual(50, db, 0.01, "短的一枚保持自然宽，不让位");
            Assert.GreaterOrEqual(ep, 84 - 0.01, "长的一枚吃掉全部余量，且不低于下限");

            SqlPane.SplitConnPillWidths(500, 500, 216, out ep, out db);
            Assert.AreEqual(216, ep + db, 0.01, "两枚都长时总宽仍固定");
            Assert.GreaterOrEqual(ep, 84 - 0.01, "端点不低于压缩下限");
            Assert.GreaterOrEqual(db, 56 - 0.01, "库不低于压缩下限");

            // 八次裁定的真实可用宽（147-4=143）：两枚下限 84+56 仍塞得下，不触发退化。
            SqlPane.SplitConnPillWidths(500, 500, 143, out ep, out db);
            Assert.AreEqual(143, ep + db, 0.01, "2/3 总宽下两枚合计=可用宽");
            Assert.GreaterOrEqual(ep, 84 - 0.01, "2/3 总宽下端点仍守住下限");
            Assert.GreaterOrEqual(db, 56 - 0.01, "2/3 总宽下库仍守住下限");

            SqlPane.SplitConnPillWidths(500, 500, 100, out ep, out db);
            Assert.AreEqual(100, ep + db, 0.01, "极端窄仍守住可用宽");
            Assert.AreEqual(84.0 / 56.0, ep / db, 0.01, "退化按 84:56 等比例");
            Assert.Greater(ep, 0, "退化不产生负宽");
            Assert.Greater(db, 0, "退化不产生负宽");
        }

        [Test]
        public void SwitchDatabase_Success_DoesNotFlashRightEndStatus()
        {
            // 2026-11-02 十次裁定：切库成功不刷右端「已切换到数据库…」（库名胶囊已即时反馈）。
            Assert.AreEqual("", SqlPane.FormatDatabaseSwitchStatus(null), "成功=空文案（不覆盖行/列）");
            StringAssert.Contains("切换数据库失败", SqlPane.FormatDatabaseSwitchStatus("login failed"),
                "失败仍报错");
        }

        [Test]
        public void CommandBarRightEnd_NeverShowsStatusText()
        {
            // 2026-11-06 用户裁定「点击执行按钮，会在是否显示结果区按钮后面显示文字『执行中』，
            // 不要在这个地方显示任何信息」：结果区钮之后不再有文字块；瞬态提示（含执行进度）
            // 统一落常驻状态条，光标/选区变化也不再长出任何文字。
            var pane = NewPane();
            try
            {
                Assert.AreEqual("", pane.GuiTestConnBarRightText, "命令栏右端无文字区");
                pane.GuiTestFlashStatus("执行中…");
                Assert.AreEqual("", pane.GuiTestConnBarRightText, "瞬态提示不得回写命令栏右端");
                Assert.AreEqual("执行中…", pane.GuiTestStatusBarText, "提示落常驻状态条");
                pane.GuiTestEditor.Text = "SELECT 1" + Environment.NewLine + "SELECT 2";
                pane.GuiTestEditor.CaretIndex = 4;
                pane.UpdateLayout();
                Assert.AreEqual("", pane.GuiTestConnBarRightText, "光标移动不写行列，也不长出任何文字");
                pane.GuiTestEditor.Select(0, 3);
                pane.UpdateLayout();
                Assert.AreEqual("", pane.GuiTestConnBarRightText, "选中文本也不写行列/选中长度");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void SaveScript_WithSourcePath_WritesBackUtf8Bom()
        {
            var pane = NewPane();
            try
            {
                var path = Path.Combine(_dir, "订单查询.sql");
                File.WriteAllText(path, "SELECT 1", new UTF8Encoding(false));
                Assert.IsTrue(pane.OpenScriptFile(path));
                Assert.AreEqual(path, pane.GuiTestTabSourcePathAt(pane.GuiTestActiveTabIndex), "打开脚本=页签记录源文件");
                pane.GuiTestEditor.Text = "SELECT 2";
                pane.SaveScript();
                Assert.AreEqual("SELECT 2", File.ReadAllText(path), "保存=直接写回源文件");
                var bytes = File.ReadAllBytes(path);
                Assert.IsTrue(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
                    "写回带 UTF-8 BOM（SSMS/记事本直开不乱码）");
                StringAssert.Contains("已保存", pane.GuiTestStatusBarText, "保存反馈落常驻状态条");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void SaveScript_NoTabs_FlashesHint()
        {
            var pane = NewPane();
            try
            {
                while (pane.GuiTestTabCount > 0) pane.GuiTestCloseActiveTab();
                pane.SaveScript();
                StringAssert.Contains("没有打开的查询页签", pane.GuiTestStatusBarText, "无页签保存=提示落状态条，不弹对话框");
            }
            finally { pane.Shutdown(); }
        }
    }
}

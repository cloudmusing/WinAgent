using System;
using System.Linq;
using System.Windows.Controls;
using NUnit.Framework;
using SW = System.Windows;
using SWM = System.Windows.Media;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 编辑器 chrome（2026-10-25 用户需求：VS Code mssql 式——代码左侧行号槽 + 编辑器顶栏
    /// 数据库切换器）。行号槽：槽宽随总行数位数自适应 + 无窗口 Measure/Arrange 直渲数字像素
    /// （亮主题灰色数字，不透明像素计数）；数据库切换器：文案格式锁（连接=🗄 库名/否则未连接）。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]   // 直建 WPF 控件
    public class SqlEditorChromeTests
    {
        [TearDown]
        public void ResetLightTheme()
        {
            SqlTheme.Apply(false, null, null, null);
        }

        [Test]
        public void LineBand_CurrentLineHighlight_IsFaint()
        {
            // 2026-11-08 用户裁定「当鼠标点击某一行时，该行的填充色现在太灰了，应该更淡」：
            // 亮色 #F2F2F2（与白底差 13 阶）→ #F8F8F8（差 7 阶）；暗色卡片掺白 4%→2%。
            // 当前行只是位置提示，不能读成一整条灰色选中行。
            SqlTheme.Apply(false, null, null, null);
            var light = ((SWM.SolidColorBrush)SqlTheme.LineHighlight).Color;
            Assert.AreEqual(SWM.Color.FromRgb(0xF8, 0xF8, 0xF8), light, "亮色当前行高亮=#F8F8F8（旧 #F2F2F2 太灰）");
            Assert.LessOrEqual(0xFF - (int)light.R, 8, "亮色高亮与白底差 ≤8 阶（旧 13 阶太灰）");
            Assert.Greater(0xFF - (int)light.R, 2, "仍须可见（与白底至少差 3 阶）");

            SqlTheme.Apply(true, null, null, null);
            var dark = ((SWM.SolidColorBrush)SqlTheme.LineHighlight).Color;
            var card = ((SWM.SolidColorBrush)SqlTheme.CardBg).Color;
            Assert.Greater((int)dark.R - card.R, 1, "暗色当前行仍可见（比卡片亮 ≥2 阶）");
            Assert.LessOrEqual((int)dark.R - card.R, 5, "暗色高亮最多比卡片亮 5 阶（旧 8 阶）");
            SqlTheme.Apply(false, null, null, null);
        }

        [Test]
        public void Gutter_WidthGrowsWithDigitCount()
        {
            double w1 = SqlEditorGutter.ComputeWidth(9, 12.5);
            double w2 = SqlEditorGutter.ComputeWidth(10, 12.5);
            double w3 = SqlEditorGutter.ComputeWidth(999, 12.5);
            Assert.Greater(w1, 12, "单行也要有基本槽宽（左右余白）");
            Assert.Greater(w2, w1, "两位行号应比一位宽");
            Assert.Greater(w3, w2, "三位行号应比两位宽");
        }

        [Test]
        public void Gutter_RendersDigits_AndAutoWidth()
        {
            SqlTheme.Apply(false, null, null, null);
            var editor = new TextBox
            {
                Text = "SELECT a\nFROM b\nWHERE c\nAND d\nAND e\nAND f\nAND g\nAND h\nAND i\nAND j\nAND k\nAND l",
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12.5,
                Padding = new SW.Thickness(8, 6, 8, 6),
                Width = 300,
                Height = 120,
            };
            var gutter = new SqlEditorGutter(editor);
            gutter.Measure(new SW.Size(60, 120));
            gutter.Arrange(new SW.Rect(0, 0, 60, 120));
            gutter.UpdateLayout();
            editor.UpdateLayout();
            Assert.GreaterOrEqual(gutter.Width, SqlEditorGutter.ComputeWidth(12, 12.5) - 0.5,
                "12 行文本 → 槽宽自适应到两位数");
            Assert.Greater(gutter.ActualHeight, 10, "前置：ActualHeight 应就位 h=" + gutter.ActualHeight + " w=" + gutter.ActualWidth + " Width=" + gutter.Width + " lines=" + editor.LineCount);
            // RTB.Render 是否触发 OnRender 是 WPF 渲染系统的环境态行为——有轮次绿有轮次
            // 红实测；真窗口的端到端渲染由 --plugpaneprobe C6 像素断言兜底）。
            var dg = new System.Windows.Media.DrawingGroup();
            var gctx = dg.Open();
            typeof(SqlEditorGutter).GetMethod("OnRender",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(gutter, new object[] { gctx });
            gctx.Close();
            var dv = new System.Windows.Media.DrawingVisual();
            using (var d2 = dv.RenderOpen()) d2.DrawDrawing(dg);
            // 绘制指令层断言（RTB.Render 对离树元素/未布局 TextBox 的像素输出是 WPF 渲染
            // 系统的环境态行为——本会话实测同代码有轮绿有轮红；指令层稳定可测）：
            // ①不透明背景矩形（GeometryDrawing）②数字字形（GlyphRunDrawing——会被包进
            // 嵌套 DrawingGroup，须递归找）。端到端像素由 --plugpaneprobe C6（真窗口）兜底。
            bool hasOpaqueBg = false, hasGlyphs = false;
            Action<System.Windows.Media.Drawing> walk = null;
            walk = d =>
            {
                var g = d as System.Windows.Media.GeometryDrawing;
                if (g != null)
                {
                    if (g.Brush is System.Windows.Media.SolidColorBrush scb && scb.Color.A == 255 && g.Geometry != null && !g.Geometry.Bounds.IsEmpty)
                        hasOpaqueBg = true;
                    return;
                }
                if (d is System.Windows.Media.GlyphRunDrawing) { hasGlyphs = true; return; }
                var sub = d as System.Windows.Media.DrawingGroup;
                if (sub != null) foreach (var c in sub.Children) walk(c);
            };
            foreach (var d in dg.Children) walk(d);
            Assert.IsTrue(hasOpaqueBg, "行号槽必须画不透明槽底（GeometryDrawing）|lines=" + editor.LineCount);
            Assert.IsTrue(hasGlyphs, "行号槽必须画行号数字字形（GlyphRunDrawing，嵌套组内递归找）|children=" +
                string.Join(",", dg.Children.Select(d => d.GetType().Name).ToArray()));
        }

        [Test]
        public void ConnBar_Text_Lock()
        {
            // 2026-10-25 用户裁定 mssql 式：连接路径栏（行号1之上）= 服务器 · 数据库 · 用户（空段略去）；
            // 2026-10-31 用户裁定：状态改由行首图标承担，文案不再带 ●/○ 文字点。
            Assert.AreEqual("db.example.internal  ·  DemoHr  ·  sa", SqlPane.FormatConnBar(true, false, "db.example.internal", "DemoHr", "sa"), "连接=全路径");
            Assert.AreEqual("db.example.internal  ·  DemoHr", SqlPane.FormatConnBar(true, false, "db.example.internal", "DemoHr", null), "空用户段略去");
            Assert.AreEqual("未连接——点击选择连接", SqlPane.FormatConnBar(false, false, "a", "b", "c"), "未连接=引导语");
            Assert.AreEqual("连接已断开——点击切换连接", SqlPane.FormatConnBar(true, true, "a", "b", "c"), "断开=切换引导");
        }

        // ── 大粘贴行号断尾回归（2026-10-28 用户实录"复制很多内容过去后，行号不全，后面不显示"）──

        private static int CountGlyphRuns(System.Windows.Media.DrawingGroup dg)
        {
            int n = 0;
            Action<System.Windows.Media.Drawing> walk = null;
            walk = d =>
            {
                if (d is System.Windows.Media.GlyphRunDrawing) { n++; return; }
                var sub = d as System.Windows.Media.DrawingGroup;
                if (sub != null) foreach (var c in sub.Children) walk(c);
            };
            foreach (var d in dg.Children) walk(d);
            return n;
        }

        private static System.Windows.Media.DrawingGroup RenderGutter(SqlEditorGutter gutter)
        {
            var dg = new System.Windows.Media.DrawingGroup();
            var gctx = dg.Open();
            typeof(SqlEditorGutter).GetMethod("OnRender",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(gutter, new object[] { gctx });
            gctx.Close();
            return dg;
        }

        [Test]
        public void Gutter_BigPaste_DrawsAllLineNumbers_EvenBeforeEditorLayout()
        {
            SqlTheme.Apply(false, null, null, null);
            var editor = new TextBox
            {
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12.5,
                Padding = new SW.Thickness(8, 6, 8, 6),
                Width = 300,
                Height = 600,
            };
            var gutter = new SqlEditorGutter(editor);
            gutter.Measure(new SW.Size(60, 600));
            gutter.Arrange(new SW.Rect(0, 0, 60, 600));
            gutter.UpdateLayout();
            // 粘贴 30 行且编辑器不做布局（TextChanged 先于编辑器布局结算的窗口期）——旧实现读
            // _editor.LineCount（未布局恒 1），只画 1 个行号就断尾；修复后按文本实测行数全画。
            editor.Text = string.Join("\n", Enumerable.Range(0, 30).Select(i => "SELECT " + i));
            int glyphs = CountGlyphRuns(RenderGutter(gutter));
            Assert.GreaterOrEqual(glyphs, 30, "未布局窗口期也必须画满 30 个行号（旧 bug：LineCount 恒 1 → 只画 1 个）|glyphs=" + glyphs);
            Assert.LessOrEqual(glyphs, 45, "行号字形数上界（防重复画）|glyphs=" + glyphs);
            // 布局结算后再画：矩形定位路径同样画满
            editor.UpdateLayout();
            gutter.UpdateLayout();
            int glyphs2 = CountGlyphRuns(RenderGutter(gutter));
            Assert.GreaterOrEqual(glyphs2, 30, "布局后就位的矩形路径也须画满 30 个行号|glyphs=" + glyphs2);
        }
    }
}

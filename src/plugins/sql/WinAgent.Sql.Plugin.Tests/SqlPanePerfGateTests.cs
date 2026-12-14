using System;
using System.Diagnostics;
using System.Text;
using NUnit.Framework;
using SW = System.Windows;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 编辑器性能回归闸（2026-10-25 用户实录"上轮修改后程序非常卡顿"排查沉淀）：
    /// 三段测量——小文本打字突发 / 大文本（~800行）设文+光标选区突发 / 补全弹窗开着逐键过滤。
    /// A/B 结论（单跑口径，ms/op）：基线 10.58 → 多页签 10.34 → 二轮 13.31（执行钮 LastChildFill
    /// 填整行时期）→ 填充修复 10.65 → 当时 HEAD 11.25——热路径持平，用户体感卡顿来自填充钮版本。
    /// 口径教训：三段必须同一个测试内顺序跑（各自独立测试时，前面测试残留的 DispatcherTimer
    /// 会在本测试的 PumpOnce 里被泵到——曾测得虚高 18.2 的假回归）。阈值留 ~2 倍余量防环境抖动。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPanePerfGateTests
    {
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

        private static string BigSql(int lines)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < lines; i++)
                sb.Append("-- line ").Append(i).Append(" padding padding padding\n")
                  .Append("SELECT a").Append(i).Append(", b").Append(i).Append(" FROM dbo.T").Append(i % 97)
                  .Append(" AS t").Append(i % 97).Append(" WHERE x = 'v").Append(i).Append("'\n");
            return sb.ToString();
        }

        [Test]
        public void EditorHotPaths_StayFast()
        {
            // ── 段1：小文本打字突发 ──
            var pane = NewPane();
            var ed = pane.GuiTestEditor;
            ed.Text = "";
            var sw1 = Stopwatch.StartNew();
            for (int i = 0; i < 120; i++)
            {
                ed.Select(ed.Text.Length, 0);
                ed.SelectedText = "x";
            }
            sw1.Stop();
            pane.UpdateLayout();
            double small = sw1.Elapsed.TotalMilliseconds / 120.0;

            // ── 段2：大文本设文 + 光标/选区突发 ──
            string big = BigSql(800);
            var swSet = Stopwatch.StartNew();
            ed.Text = "";
            ed.Text = big;
            swSet.Stop();
            pane.UpdateLayout();
            var rnd = new Random(42);
            var sw2 = Stopwatch.StartNew();
            for (int i = 0; i < 100; i++)
            {
                ed.CaretIndex = rnd.Next(0, big.Length);
                if (i % 3 == 0) ed.Select(ed.CaretIndex, 37);
            }
            sw2.Stop();
            pane.UpdateLayout();
            double sel = sw2.Elapsed.TotalMilliseconds / 100.0;

            // ── 段3：弹窗开着逐键过滤（每键走 Core 重滤+重显） ──
            ed.Text = "SELECT * FROM dbo.Or";
            ed.CaretIndex = ed.Text.Length;
            pane.GuiTestForceCompletion();
            Assert.IsTrue(pane.GuiTestCompletionOpen, "前置：弹窗须开着");
            var sw3 = Stopwatch.StartNew();
            for (int i = 0; i < 30; i++)
            {
                ed.Select(ed.Text.Length, 0);
                ed.SelectedText = "r";
                PumpOnce();
            }
            sw3.Stop();
            double popup = sw3.Elapsed.TotalMilliseconds / 30.0;

            TestContext.Out.WriteLine("PERF smallTyping=" + small.ToString("F2")
                + " bigSet=" + swSet.Elapsed.TotalMilliseconds.ToString("F0") + "ms"
                + " bigSel=" + sel.ToString("F2") + " popupTyping=" + popup.ToString("F2"));
            // 阈值≈基线×2（基线：3.4 / 60ms整段 / 9.4 / 10.6）——防环境抖动误报，真回归(如填充钮+72%)稳拦
            Assert.Less(small, 8.0, "小文本打字每键耗时回归");
            Assert.Less(sel, 20.0, "大文本光标/选区每步耗时回归");
            Assert.Less(popup, 22.0, "弹窗开着逐键过滤耗时回归（LastChildFill 填充钮时期实测 18.2 级别即被拦）");
        }
    }
}

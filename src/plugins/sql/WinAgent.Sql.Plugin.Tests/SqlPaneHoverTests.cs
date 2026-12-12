using System;
using System.Collections.Generic;
using NUnit.Framework;
using SW = System.Windows;
using SWI = System.Windows.Input;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 悬停状态机（F3，2026-11-07）：MapPointToOffset 几何命中、FeedHover 450ms 延迟与同词
    /// 不重置、关闭条件（TextChanged/光标移动/Esc/设置关闸）、行数估算同步回填；
    /// 2026-11-07 二报补「指针可移进卡片滚读」：离开词元 300ms 宽限、卡片 MouseEnter 撤销、
    /// 卡片滚轮滚正文。不依赖真实鼠标（滚轮用例宿主真窗口）。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPaneHoverTests
    {
        private SqlPaneSettings _origSettings;
        private SqlPaneState _origDefault;

        [SetUp]
        public void NormalizeSettings()
        {
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings
            {
                AiSuggestions = false,
                CompletionEnabled = false,   // 悬停用例不掺补全弹窗
                HoverInfo = true,
            });
            _origDefault = SqlPaneState.Default;
            SqlCatalogCache.TestQuery = null;
        }

        [TearDown]
        public void Restore()
        {
            SqlCatalogCache.TestQuery = null;
            SqlPaneState.SwapDefault(_origDefault);
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlTheme.Apply(false, null, null, null);
        }

        /// <summary>泵本线程 dispatcher 一轮（DispatcherTimer/异步回填到点）。</summary>
        private static void PumpOnce()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, new Action(() => { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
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

        private static SqlBatchResult ColumnRows(params string[][] rows)
        {
            var set = new SqlResultSet();
            foreach (var r in rows) set.Rows.Add(new List<string>(r));
            var res = new SqlBatchResult { Ok = true, ElapsedMs = 1 };
            res.Sets.Add(set);
            return res;
        }

        private static SqlPane NewPane(SqlPaneState state)
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            pane.Measure(new SW.Size(1000, 700));
            pane.Arrange(new SW.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            if (state != null) pane.GuiTestRebindState(state);
            return pane;
        }

        private static SqlPaneState SeededState()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srv", "MyDb", "sa");
            st.Catalog.TestSeedObjects("MyDb", new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Employees" },
            });
            st.Catalog.TestSeedColumns("MyDb", "dbo", "Employees", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "EmpNo", Type = "varchar(10)", Null = "NOT NULL", Pk = true },
                new SqlColumnMeta { Name = "EmpName", Type = "nvarchar(50)" },
            });
            st.Catalog.TestSeedRowEstimate("MyDb", "dbo", "Employees", 1234);
            return st;
        }

        private static SqlPane OpenWithText(out System.Windows.Controls.TextBox editor, string text)
        {
            var pane = NewPane(SeededState());
            editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = text;
            editor.CaretIndex = 0;
            pane.UpdateLayout();
            return pane;
        }

        /// <summary>宿在真窗口（-32000 屏外）里跑：Popup 的独立 HWND 需要真 PresentationSource 才有排版/滚动。</summary>
        private static SqlPane NewPaneInWindow(SqlPaneState state, out SW.Window win)
        {
            var pane = NewPane(state);
            win = new SW.Window
            {
                Width = 900, Height = 640, ShowInTaskbar = false, WindowStyle = SW.WindowStyle.None,
                WindowStartupLocation = SW.WindowStartupLocation.Manual, Left = -32000, Top = -32000,
                Content = pane,
            };
            win.Show();
            win.UpdateLayout();
            PumpOnce();
            return pane;
        }

        /// <summary>40 列宽表：卡片正文超过 320px 上限，必须能滚。</summary>
        private static SqlPaneState WideState()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srv", "MyDb", "sa");
            st.Catalog.TestSeedObjects("MyDb", new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "WideTable" },
            });
            var cols = new List<SqlColumnMeta>();
            for (int i = 1; i <= 40; i++)
                cols.Add(new SqlColumnMeta { Name = "Col" + i.ToString("00"), Type = "int" });
            st.Catalog.TestSeedColumns("MyDb", "dbo", "WideTable", cols);
            return st;
        }

        [Test]
        public void MapPointToOffset_HitsWordCharCellOnly()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            int at = editor.Text.IndexOf("EmpNo", StringComparison.Ordinal) + 2;
            Assert.AreEqual(at, pane.GuiTestMapPoint(pane.GuiTestCharCenter(at)), "字符格中心命中");
            int space = editor.Text.IndexOf(' ');
            Assert.AreEqual(-1, pane.GuiTestMapPoint(pane.GuiTestCharCenter(space)), "空白格不命中");
            Assert.AreEqual(-1, pane.GuiTestMapPoint(new SW.Point(5, 600)), "编辑区外远点不命中");
        }

        [Test]
        public void FeedHover_Delayed_SameWordKeepsTimer_ThenShowsColumnCard()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            int wordStart = editor.Text.IndexOf("EmpNo", StringComparison.Ordinal);
            pane.GuiTestFeedHover(wordStart + 2);
            Assert.IsFalse(pane.GuiTestHoverOpen, "450ms 延迟窗内不显示");
            Assert.AreEqual(wordStart, pane.GuiTestHoverPendingOffset, "待显示偏移归一化到词首");
            pane.GuiTestFeedHover(wordStart + 3);
            Assert.AreEqual(wordStart, pane.GuiTestHoverPendingOffset, "同词移动不重置延迟");
            pane.GuiTestFlushHoverTimer();
            Assert.IsTrue(pane.GuiTestHoverOpen, "延迟到点显示");
            StringAssert.Contains("EmpNo", pane.GuiTestHoverTexts);
            StringAssert.Contains("列 · dbo.Employees", pane.GuiTestHoverTexts);
            StringAssert.Contains("类型 : varchar(10)", pane.GuiTestHoverTexts);
            Assert.AreEqual(wordStart, pane.GuiTestHoverShownOffset);
        }

        [Test]
        public void FeedHover_TextChanged_Closes()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            pane.GuiTestShowHoverNow(editor.Text.IndexOf("EmpNo", StringComparison.Ordinal) + 1);
            Assert.IsTrue(pane.GuiTestHoverOpen);
            editor.Text = editor.Text + " ";
            Assert.IsFalse(pane.GuiTestHoverOpen, "TextChanged 关卡片");
        }

        [Test]
        public void FeedHover_CaretMovesMoreThanOne_Closes()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            pane.GuiTestShowHoverNow(editor.Text.IndexOf("EmpNo", StringComparison.Ordinal) + 1);
            Assert.IsTrue(pane.GuiTestHoverOpen);
            editor.CaretIndex = editor.Text.Length;   // >1 格
            Assert.IsFalse(pane.GuiTestHoverOpen, "光标移动 >1 关卡片");
        }

        [Test]
        public void FeedHover_Esc_Closes()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            pane.GuiTestShowHoverNow(editor.Text.IndexOf("EmpNo", StringComparison.Ordinal) + 1);
            Assert.IsTrue(pane.GuiTestHoverOpen);
            pane.GuiTestKey(SWI.Key.Escape, SWI.ModifierKeys.None);
            Assert.IsFalse(pane.GuiTestHoverOpen, "Esc 关卡片（弹窗栈第三层）");
        }

        [Test]
        public void InsideString_NoCard()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT 'EmpNo' FROM dbo.Employees");
            pane.GuiTestShowHoverNow(editor.Text.IndexOf("EmpNo", StringComparison.Ordinal) + 2);
            Assert.IsFalse(pane.GuiTestHoverOpen, "字符串内不产卡片");
        }

        [Test]
        public void TableHover_SeededRowEstimate_AppendedSynchronously()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT * FROM dbo.Employees");
            pane.GuiTestShowHoverNow(editor.Text.IndexOf("Employees", StringComparison.Ordinal) + 2);
            Assert.IsTrue(pane.GuiTestHoverOpen);
            StringAssert.Contains("dbo.Employees", pane.GuiTestHoverTexts);
            CollectionAssert.Contains(pane.GuiTestHoverLines, "行数估算 : ~1,234", "TTL 命中同步插行");
            StringAssert.Contains("列数=2,行数估算=~1,234", pane.GuiTestHoverRowLabels,
                "结构化行同步插入，紧随列数（否则排版卡丢行）");
        }

        [Test]
        public void HoverSettingOff_NoCard()
        {
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings
            {
                AiSuggestions = false,
                CompletionEnabled = false,
                HoverInfo = false,
            });
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            pane.GuiTestFeedHover(editor.Text.IndexOf("EmpNo", StringComparison.Ordinal) + 1);
            Assert.AreEqual(-1, pane.GuiTestHoverPendingOffset, "设置关闸不挂定时器");
            pane.GuiTestShowHoverNow(editor.Text.IndexOf("EmpNo", StringComparison.Ordinal) + 1);
            Assert.IsFalse(pane.GuiTestHoverOpen, "设置关闸不显示");
        }

        [Test]
        public void ThemeSwitch_WhileOpen_KeepsCard()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            pane.GuiTestShowHoverNow(editor.Text.IndexOf("EmpNo", StringComparison.Ordinal) + 1);
            Assert.IsTrue(pane.GuiTestHoverOpen);
            pane.ApplyTheme(true);
            Assert.IsTrue(pane.GuiTestHoverOpen, "主题切换不关卡片");
            StringAssert.Contains("EmpNo", pane.GuiTestHoverTexts);
        }

        [Test]
        public void DelayConstant_Is450Ms()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT 1");
            Assert.AreEqual(450, pane.GuiTestHoverDelayMs, "方案值 450ms");
        }

        [Test]
        public void TableHover_MissingColumnMetadata_PrefetchesAndRefreshesCard()
        {
            var st = new SqlPaneState();
            st.TestMarkConnected("srv", "MyDb", "sa");
            st.Catalog.TestSeedObjects("MyDb", new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "Employees" },
            });
            st.Catalog.TestSeedRowEstimate("MyDb", "dbo", "Employees", 1234);
            SqlCatalogCache.TestQuery = (sql, pars) =>
                sql.Contains("sys.columns")
                    ? ColumnRows(
                        new[] { "EmpNo", "int", "NOT NULL", null, "IDENTITY", "PK", null, "工号" },
                        new[] { "EmpName", "nvarchar(50)", "NULL", null, null, null, null, null })
                    : new SqlBatchResult { Ok = true, ElapsedMs = 1 };
            var pane = NewPane(st);
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT * FROM dbo.Employees";
            pane.UpdateLayout();

            pane.GuiTestShowHoverNow(editor.Text.IndexOf("Employees", StringComparison.Ordinal) + 2);
            Assert.IsTrue(pane.GuiTestHoverOpen);
            Assert.IsFalse(pane.GuiTestHoverLines.Exists(l => l.Contains("EmpName")),
                "首帧只有缓存窥视（列元数据未预取）");
            Assert.IsTrue(PumpUntil(() => pane.GuiTestHoverLines.Exists(l => l.Contains("EmpName")), TimeSpan.FromSeconds(5)),
                "预取完成回填整卡");
            Assert.IsTrue(pane.GuiTestHoverOpen, "刷新不关窗");
            var lines = pane.GuiTestHoverLines;
            CollectionAssert.Contains(lines, "列（2） :");
            CollectionAssert.Contains(lines, "  EmpNo  int  PK · IDENTITY  — 工号");
            CollectionAssert.Contains(lines, "  EmpName  nvarchar(50)");
            CollectionAssert.Contains(lines, "行数估算 : ~1,234", "刷新后行数仍在");
        }

        // ── 2026-11-07 用户二报「移动鼠标窗体就消失，没法滚动看更多」 ──

        [Test]
        public void Hover_MoveToOtherWord_GraceKeepsCard_ThenSwitches()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            int empNo = editor.Text.IndexOf("EmpNo", StringComparison.Ordinal);
            int emp = editor.Text.IndexOf("Employees", StringComparison.Ordinal);
            pane.GuiTestShowHoverNow(empNo + 1);
            Assert.IsTrue(pane.GuiTestHoverOpen);
            Assert.AreEqual(300, pane.GuiTestHoverGraceMs, "离开词元宽限 300ms");

            pane.GuiTestFeedHover(emp + 2);   // 移到另一个词
            Assert.IsTrue(pane.GuiTestHoverOpen, "宽限内旧卡不消失（原实现立即关=够不着卡片）");
            Assert.IsTrue(pane.GuiTestHoverClosePending, "移开词元=挂起宽限关窗");

            pane.GuiTestHoverFlushCloseTimer();
            Assert.IsFalse(pane.GuiTestHoverOpen, "宽限到点只关旧卡");
            pane.GuiTestFlushHoverTimer();
            Assert.IsTrue(pane.GuiTestHoverOpen, "450ms 到点开新词卡");
            Assert.AreEqual(emp, pane.GuiTestHoverShownOffset);
            StringAssert.Contains("dbo.Employees", pane.GuiTestHoverTexts);
        }

        [Test]
        public void Hover_PointerEntersPopup_CancelsClose_LeaveRestartsGrace()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            pane.GuiTestShowHoverNow(editor.Text.IndexOf("EmpNo", StringComparison.Ordinal) + 1);

            pane.GuiTestFeedHover(0);   // 移开词元（SELECT）
            Assert.IsTrue(pane.GuiTestHoverClosePending);

            pane.GuiTestHoverPointerEnter();
            Assert.IsFalse(pane.GuiTestHoverClosePending, "指针进卡=撤销宽限");
            pane.GuiTestHoverFlushCloseTimer();
            Assert.IsTrue(pane.GuiTestHoverOpen, "指针在卡内时宽限到点也不关");

            pane.GuiTestHoverPointerLeave();
            Assert.IsTrue(pane.GuiTestHoverClosePending, "离开卡=重新宽限");
            pane.GuiTestHoverFlushCloseTimer();
            Assert.IsFalse(pane.GuiTestHoverOpen, "离开卡且宽限到=关");
        }

        [Test]
        public void Hover_SameWordReturn_CancelsGrace()
        {
            System.Windows.Controls.TextBox editor;
            var pane = OpenWithText(out editor, "SELECT EmpNo FROM dbo.Employees");
            int empNo = editor.Text.IndexOf("EmpNo", StringComparison.Ordinal);
            pane.GuiTestShowHoverNow(empNo + 1);
            pane.GuiTestFeedHover(0);
            Assert.IsTrue(pane.GuiTestHoverClosePending);
            pane.GuiTestFeedHover(empNo + 3);   // 回到原词
            Assert.IsFalse(pane.GuiTestHoverClosePending, "回原词撤销宽限");
            pane.GuiTestHoverFlushCloseTimer();
            Assert.IsTrue(pane.GuiTestHoverOpen, "宽限已撤销=卡片不关");
        }

        [Test]
        public void Hover_PopupWheel_ScrollsLongCard_AndStaysOpen()
        {
            SW.Window win;
            var pane = NewPaneInWindow(WideState(), out win);
            try
            {
                var editor = pane.GuiTestEditor;
                editor.Text = "";
                editor.Text = "SELECT * FROM dbo.WideTable";
                editor.CaretIndex = editor.Text.Length;
                editor.UpdateLayout();
                PumpOnce();
                pane.GuiTestShowHoverNow(editor.Text.IndexOf("WideTable", StringComparison.Ordinal) + 2);
                Assert.IsTrue(PumpUntil(() => pane.GuiTestHoverScrollableHeight > 0, TimeSpan.FromSeconds(3)),
                    "40 列卡片超出 320px 上限=可滚，scrollable=" + pane.GuiTestHoverScrollableHeight);

                pane.GuiTestFeedHover(0);            // 移开词元→宽限
                pane.GuiTestHoverPointerEnter();     // 指针移进卡片
                var until = DateTime.UtcNow.AddMilliseconds(500);
                while (DateTime.UtcNow < until) { PumpOnce(); System.Threading.Thread.Sleep(15); }
                Assert.IsTrue(pane.GuiTestHoverOpen, "指针停在卡片内跨过 300ms 宽限仍开");

                pane.GuiTestHoverWheel(-120);
                Assert.IsTrue(PumpUntil(() => pane.GuiTestHoverScrollOffset > 0, TimeSpan.FromSeconds(2)),
                    "滚轮应滚动正文，offset=" + pane.GuiTestHoverScrollOffset);
                Assert.IsTrue(pane.GuiTestHoverOpen, "滚动不关卡片");

                pane.GuiTestHoverPointerLeave();
                pane.GuiTestHoverFlushCloseTimer();
                Assert.IsFalse(pane.GuiTestHoverOpen, "离开卡片后宽限到点关");
            }
            finally
            {
                pane.GuiTestHoverEsc();
                win.Close();
            }
        }

        /// <summary>2026-11-08 排版重做：长表卡走结构化行（字段/分区/列/外键），窄表也有
        /// 最小宽度不缩成一条；滚动条换 ChatPanel 同款细条（16px 轨道）。</summary>
        [Test]
        public void Hover_LongTableCard_UsesAlignedRowsAndSubtleScrollBar()
        {
            SW.Window win;
            var pane = NewPaneInWindow(WideState(), out win);
            try
            {
                var editor = pane.GuiTestEditor;
                editor.Text = "";
                editor.Text = "SELECT * FROM dbo.WideTable";
                editor.CaretIndex = editor.Text.Length;
                editor.UpdateLayout();
                PumpOnce();
                pane.GuiTestShowHoverNow(editor.Text.IndexOf("WideTable", StringComparison.Ordinal) + 2);
                Assert.IsTrue(PumpUntil(() => pane.GuiTestHoverScrollableHeight > 0, TimeSpan.FromSeconds(3)));

                var kinds = pane.GuiTestHoverRowKinds;
                StringAssert.Contains("Field", kinds, "列数等字段行走两列对齐排版");
                StringAssert.Contains("Section", kinds, "列（N）分区头");
                StringAssert.Contains("Column", kinds, "列行名/类型/徽章分列");

                Assert.GreaterOrEqual(pane.GuiTestHoverMinWidth, 224, "有列清单的卡最小宽度");
                Assert.GreaterOrEqual(pane.GuiTestHoverShellWidth, 220, "窄字段长表不缩成一条");
                Assert.AreEqual(16, pane.GuiTestHoverVerticalBarWidth, 0.5,
                    "竖滚动条=ChatPanel 同款细条（16px 轨道；默认系统条约 17px 但模板/配色不同）");
            }
            finally
            {
                pane.GuiTestHoverEsc();
                win.Close();
            }
        }

        [Test]
        public void Hover_MetadataRefreshWhilePointerInPopup_KeepsScrollOffset()
        {
            var st = WideState();
            st.Catalog.TestSeedRowEstimate("MyDb", "dbo", "WideTable", 4321);
            SW.Window win;
            var pane = NewPaneInWindow(st, out win);
            try
            {
                var editor = pane.GuiTestEditor;
                editor.Text = "";
                editor.Text = "SELECT * FROM dbo.WideTable";
                editor.UpdateLayout();
                PumpOnce();
                pane.GuiTestShowHoverNow(editor.Text.IndexOf("WideTable", StringComparison.Ordinal) + 2);
                Assert.IsTrue(PumpUntil(() => pane.GuiTestHoverScrollableHeight > 0, TimeSpan.FromSeconds(3)));
                pane.GuiTestHoverPointerEnter();
                pane.GuiTestHoverWheel(-360);
                Assert.IsTrue(PumpUntil(() => pane.GuiTestHoverScrollOffset > 20, TimeSpan.FromSeconds(2)),
                    "前置：先滚到中段，offset=" + pane.GuiTestHoverScrollOffset);
                double before = pane.GuiTestHoverScrollOffset;

                pane.ApplyTheme(true);   // 重建正文（等价异步补行/主题重刷）不得把滚动位置拉回顶部
                PumpOnce();
                Assert.AreEqual(before, pane.GuiTestHoverScrollOffset, 1.0,
                    "重建正文后滚动位置保持（旧实现 Children.Clear 后回顶）");
            }
            finally
            {
                pane.GuiTestHoverEsc();
                win.Close();
            }
        }
    }
}

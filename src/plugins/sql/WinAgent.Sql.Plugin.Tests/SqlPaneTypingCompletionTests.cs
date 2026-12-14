using System;
using System.Collections.Generic;
using NUnit.Framework;
using SW = System.Windows;
using SWT = System.Windows.Threading;
using SWI = System.Windows.Input;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 打字路径补全弹窗回归（2026-10-25 用户实录"打字永不弹补全，只剩 Ctrl+Space 能弹"）：
    /// 0447587 引入的 120ms 打字防抖自锁死循环——Tick 回调 EvaluateCompletion(false)，重入时
    /// 弹窗仍关着→又走防抖分支→再 return，评估体永远不可达。修法=Tick 直调
    /// EvaluateCompletionCore 绕过防抖门。本夹具走**真实 TextChanged 事件路径**（editor.Text
    /// 赋值触发），STA 泵 dispatcher 等定时器到点——死循环态下泵 3 秒弹窗也开不了（旧代码
    /// 每 120ms 重新上膛永不下蛋）。GUI 探针 --plugpaneprobe typePopup 段做宿主端对偶。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]   // 直建 SqlPane/Popup（构造与弹窗都要求 STA）
    public class SqlPaneTypingCompletionTests
    {
        private SqlPaneSettings _origSettings;
        private SqlPaneState _origDefault;

        [SetUp]
        public void NormalizeSettings()
        {
            // 补全总闸读真实 settings.json——归一为开（防用户真实设置 off 让打字路径测试全红），跑完还原
            _origSettings = SqlPaneSettingsStore.Default.Load();
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings { AiSuggestions = false, CompletionEnabled = true });
            _origDefault = SqlPaneState.Default;
        }

        [TearDown]
        public void ResetLightTheme()
        {
            SqlPaneState.SwapDefault(_origDefault);   // 连接条件用例 RebindState 会 SwapDefault——必须还原（全局单例）
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlTheme.Apply(false, null, null, null);
        }

        private static SqlPane NewPane()
        {
            SqlTheme.Apply(false, null, null, null);
            var pane = new SqlPane();
            // 铺出真实布局：光标矩形（GetRectFromCharacterIndex）要求编辑器完成排版
            pane.Measure(new SW.Size(1000, 700));
            pane.Arrange(new SW.Rect(0, 0, 1000, 700));
            pane.UpdateLayout();
            return pane;
        }

        /// <summary>泵本线程 dispatcher（PushFrame 一轮），DispatcherTimer 到点即触发。</summary>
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
        public void TypedText_Deferred_PopupOpensAfterDebounce()
        {
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            editor.Text = "";   // 草稿单例防同值：先清再设保证 TextChanged 触发
            editor.Text = "SELECT * FROM dbo.Or";
            editor.CaretIndex = editor.Text.Length;
            // 防抖锁：赋值同步路径不得弹（停顿 120ms 的设计体感）
            Assert.IsFalse(pane.GuiTestCompletionOpen, "同步路径不应弹窗——防抖必须先挂起");
            // 停顿后必须弹出（死循环回归：旧代码 Tick 重入防抖入口，泵再久也开不了）
            bool opened = PumpUntil(() => pane.GuiTestCompletionOpen, TimeSpan.FromSeconds(3));
            Assert.IsTrue(opened, "停顿 120ms 后补全弹窗必须弹出（防抖自锁死循环回归闸）");
        }

        [Test]
        public void ZeroFilter_KeepsPopupOpen_ShowsNoMatchHint()
        {
            // 2026-10-25 用户实录"弹窗又显示又消失"：打字过滤到零候选曾直接关窗→下一键 120ms
            // 防抖再开=闪。VS Code 同款：同一框内显示"无匹配"，退格回匹配区列表原地恢复。
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT Or";
            editor.CaretIndex = editor.Text.Length;
            pane.GuiTestForceCompletion();
            Assert.IsTrue(pane.GuiTestCompletionOpen, "前置：有匹配时弹窗开着（关键字 ORDER/OUTER…）");
            // 弹窗开着续打不匹配字母——同步直评估路径（不防抖），零候选不得关窗
            editor.Select(editor.Text.Length, 0);
            editor.SelectedText = "zzz";
            editor.CaretIndex = editor.Text.Length;   // SelectedText 程序插入后光标停在插入起点（裸 TextBox 实测）——键盘输入与文本变化原子，测试显式补
            pane.GuiTestForceCompletion();            // 在最终光标位触发评估（=用户停顿后的真实态；程序路径 TextChanged 先于光标推进）
            Assert.IsTrue(pane.GuiTestCompletionOpen, "过滤到零候选弹窗必须保持开着（不得关了再开地闪）");
            StringAssert.Contains("无匹配", pane.GuiTestCompletionFirstItem, "零候选显示无匹配提示行（数据模型级断言）");
            // 退格回匹配区——同一框内恢复真实列表（不关不重开）
            editor.Select(editor.Text.Length - 3, 3);
            editor.SelectedText = "";
            Assert.IsTrue(pane.GuiTestCompletionOpen, "恢复匹配时弹窗仍开着");
            StringAssert.DoesNotContain("无匹配", pane.GuiTestCompletionFirstItem, "真实列表回来了");
        }

        [Test]
        public void ImeComposition_DoesNotClosePopup()
        {
            // 2026-10-25 用户二报"还是闪进闪出"：中文 IME（英文直通模式）每键都走组合事件，
            // 旧逻辑组合开始即关弹窗→组合结束→防抖再开=每键闪。修后：组合期不关（只闸评估）。
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT Or";
            editor.CaretIndex = editor.Text.Length;
            pane.GuiTestForceCompletion();
            Assert.IsTrue(pane.GuiTestCompletionOpen, "前置：弹窗开着");
            pane.GuiTestResetCloseLog();
            // 模拟组合开始（合成 PreviewTextInputStart——真实 IME 每键先走这里）
            editor.RaiseEvent(new SWI.TextCompositionEventArgs(SWI.InputManager.Current.PrimaryKeyboardDevice,
                new SWI.TextComposition(SWI.InputManager.Current, editor, "z"))
            { RoutedEvent = SWI.TextCompositionManager.PreviewTextInputStartEvent });
            Assert.IsTrue(pane.GuiTestCompletionOpen, "组合开始不得关弹窗（IME 闪烁根因）");
            // 组合期文本变化（拼音上屏过程）——_imeComposing 闸挡住不评估也不关
            editor.Select(editor.Text.Length, 0);
            editor.SelectedText = "zzz";
            Assert.IsTrue(pane.GuiTestCompletionOpen, "组合期间弹窗保持开");
            Assert.AreEqual("", pane.GuiTestCloseLog, "整个组合过程零关窗记录");
            // 组合结束（TextInput）→ 旗标复位 → 泵后经 pending 复核在最终光标位原地重滤
            editor.CaretIndex = editor.Text.Length;
            editor.RaiseEvent(new SWI.TextCompositionEventArgs(SWI.InputManager.Current.PrimaryKeyboardDevice,
                new SWI.TextComposition(SWI.InputManager.Current, editor, "zzz"))
            { RoutedEvent = SWI.TextCompositionManager.PreviewTextInputEvent });   // 面板挂的是 Preview 版（AddPreviewTextInputHandler）
            PumpUntil(() => pane.GuiTestCompletionFirstItem.Contains("无匹配"), TimeSpan.FromSeconds(1));   // 等组合结束复核把列表重滤成零候选提示
            Assert.IsTrue(pane.GuiTestCompletionOpen, "组合结束后弹窗仍开着（原地重滤，不得关了再开）");
            StringAssert.Contains("无匹配", pane.GuiTestCompletionFirstItem, "提交后在最终词根重滤=零候选提示行");
        }

        [Test]
        public void PopupRefilter_PreservesSelection()
        {
            // 选中保持（防晃）：过滤后原选中条目仍在列表时保持选中，不每键重置回第 0 行
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT Ou";
            editor.CaretIndex = editor.Text.Length;
            pane.GuiTestForceCompletion();
            Assert.IsTrue(pane.GuiTestCompletionOpen, "前置：Ou 有匹配（OUTER/OUTPUT…）");
            pane.GuiTestMoveCompletionSelection(1);
            string picked = pane.GuiTestCompletionSelected;
            Assert.AreNotEqual("(none)", picked, "前置：已移动选中");
            // 弹窗开着续打过滤（选中项仍匹配时保持——续打 n：ROUND 含 o,u,n 子序列仍在列表）
            editor.Select(editor.Text.Length, 0);
            editor.SelectedText = "n";
            editor.CaretIndex = editor.Text.Length;   // 同上：显式推进光标=键盘等价
            Assert.AreEqual(picked, pane.GuiTestCompletionSelected, "过滤后原选中条目仍在=保持选中（不得重置回第0行）");
        }

        [Test]
        public void ContinuousTyping_KeepsRearming_OpensOnlyAfterPause()
        {
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            // 逐字符续打（每键重上膛防抖）——续打期间不弹，停手后弹
            string text = "SELECT * FROM dbo.Or";
            editor.Text = "";   // 草稿单例防同值（见上）
            for (int i = 1; i <= text.Length; i++)
            {
                editor.Text = text.Substring(0, i);
                editor.CaretIndex = i;
                PumpOnce();   // 泵掉到点定时器（若此刻已到 120ms）——续打节奏下不停顿
            }
            Assert.IsFalse(pane.GuiTestCompletionOpen, "续打期间防抖持续重上膛，不应弹窗");
            editor.Text = text + " ";
            editor.CaretIndex = text.Length;
            bool opened = PumpUntil(() => pane.GuiTestCompletionOpen, TimeSpan.FromSeconds(3));
            Assert.IsTrue(opened, "停手后 120ms 弹窗必须出现");
        }

        [Test]
        public void TypingInsideQuotes_NoPopup()
        {
            // 2026-11-07 用户实录：两个单引号('')中输入文本内容时不应有补全提示。
            // 真实 TextChanged 打字路径（防抖到点）与 Ctrl+Space 强制路径都必须保持关闭。
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT ''";
            editor.CaretIndex = 8;                 // 两个单引号之间
            editor.Select(8, 0);
            editor.SelectedText = "Or";            // 引号对内续打（程序插入=键盘等价，TextChanged 同步触发）
            editor.CaretIndex = 10;                // 键盘输入原子性：光标落在插入内容之后（闭引号之前）
            bool opened = PumpUntil(() => pane.GuiTestCompletionOpen, TimeSpan.FromMilliseconds(400));
            Assert.IsFalse(opened, "引号对内打字停顿后不得弹补全");
            pane.GuiTestForceCompletion();
            Assert.IsFalse(pane.GuiTestCompletionOpen, "Ctrl+Space 强制路径同样抑制（串内不弹）");
            Assert.AreEqual("SELECT 'Or'", editor.Text, "前置：文本形态保持");
        }

        [Test]
        public void CaretMovedInsideClosedString_ClosesPopup()
        {
            // 光标从串外词根位移入已闭合串内——弹窗必须关（引擎按键位置判串内）
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT Or 'ab'";
            editor.CaretIndex = 9;                 // 词根 Or 末尾（串外）
            pane.GuiTestForceCompletion();
            Assert.IsTrue(pane.GuiTestCompletionOpen, "前置：串外词根位弹窗开着");
            editor.CaretIndex = 13;                // b 与闭引号之间
            Assert.IsFalse(pane.GuiTestCompletionOpen, "光标移入字符串内必须关窗");
        }

        [Test]
        public void TypingAfterClosedString_StillOpens()
        {
            // 对照：闭引号之后再打词根，补全照常弹（防过度抑制）
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT 'ab'";
            editor.CaretIndex = editor.Text.Length;
            editor.Select(editor.Text.Length, 0);
            editor.SelectedText = " Or";
            editor.CaretIndex = editor.Text.Length;
            bool opened = PumpUntil(() => pane.GuiTestCompletionOpen, TimeSpan.FromSeconds(3));
            Assert.IsTrue(opened, "串外打字补全照常弹");
        }

        [Test]
        public void JoinPhrase_TypedAtTableSource_CommitsWholePhrase()
        {
            // 2026-10-27 用户需求：INNER JOIN / LEFT JOIN 连写关键字整词直接提示——真实打字路径：
            // 表源位打 inn 停顿弹窗首项=INNER JOIN（单词 INNER 被吸收），Tab 提交整词入编辑器（含空格）
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT * FROM TPS_Employee a inn";
            editor.CaretIndex = editor.Text.Length;
            bool opened = PumpUntil(() => pane.GuiTestCompletionOpen, TimeSpan.FromSeconds(3));
            Assert.IsTrue(opened, "停顿后弹窗应开");
            Assert.AreEqual("INNER JOIN", pane.GuiTestCompletionFirstItem, "首项=INNER JOIN 整词");
            string committed = pane.GuiTestCommitCompletion();
            Assert.AreEqual("INNER JOIN", committed, "提交文本=整词短语");
            Assert.IsTrue(editor.Text.EndsWith("a INNER JOIN", StringComparison.Ordinal),
                "整词含空格入编辑器（单步替换词根 inn）——实际：" + editor.Text);
        }

        [Test]
        public void WithHintPhrase_TypedAtTableSource_ListedAfterWhere()
        {
            // 2026-10-27 用户需求三：表源后打 w——WHERE 仍第一，WITH(NOLOCK) 整词紧随（含括号一次提交）
            var pane = NewPane();
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT * FROM TPS_Employee a w";
            editor.CaretIndex = editor.Text.Length;
            bool opened = PumpUntil(() => pane.GuiTestCompletionOpen, TimeSpan.FromSeconds(3));
            Assert.IsTrue(opened);
            Assert.AreEqual("WHERE", pane.GuiTestCompletionFirstItem, "WHERE 仍排第一（2026-10-24 裁定）");
            pane.GuiTestMoveCompletionSelection(1);
            Assert.AreEqual("WITH(NOLOCK)", pane.GuiTestCompletionSelected, "第二项=WITH(NOLOCK) 整词");
        }

        [Test]
        public void JoinOnCondition_Typed_CommitsWholeCondition()
        {
            // 2026-10-27 用户需求二：`on ` 后弹 a.同名列 = b.同名列 整词条件——种子会话（真目录/列缓存）
            // 真实打字路径：打别名首字母 a，弹窗首项=整词连接条件，Tab 提交（含空格=）一次入编辑器
            var state = new SqlPaneState();
            state.TestMarkConnected("srv", "MyDb", "sa");
            state.Catalog.TestSeedObjects("MyDb", new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "TPS_Employee" },
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "TKQ_CardData" },
            });
            state.Catalog.TestSeedColumns("MyDb", "dbo", "TPS_Employee", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "EmpAutoID", Type = "int" },
                new SqlColumnMeta { Name = "EmpNo", Type = "varchar(10)" },
            });
            state.Catalog.TestSeedColumns("MyDb", "dbo", "TKQ_CardData", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "CardAutoID", Type = "int" },
                new SqlColumnMeta { Name = "EmpAutoID", Type = "int" },
            });
            var pane = NewPane();
            pane.GuiTestRebindState(state);
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT * FROM dbo.TPS_Employee a INNER JOIN dbo.TKQ_CardData b on a";
            editor.CaretIndex = editor.Text.Length;
            bool opened = PumpUntil(() => pane.GuiTestCompletionOpen, TimeSpan.FromSeconds(3));
            Assert.IsTrue(opened, "停顿后弹窗应开");
            Assert.AreEqual("a.EmpAutoID = b.EmpAutoID", pane.GuiTestCompletionFirstItem,
                "首项=同名列整词连接条件（唯一共有列 EmpAutoID）");
            string committed = pane.GuiTestCommitCompletion();
            Assert.AreEqual("a.EmpAutoID = b.EmpAutoID", committed, "提交文本=整词条件");
            Assert.IsTrue(editor.Text.EndsWith("on a.EmpAutoID = b.EmpAutoID", StringComparison.Ordinal),
                "整词含空格与=入编辑器（单步替换词根 a）——实际：" + editor.Text);
        }

        [Test]
        public void JoinOnCondition_AtMemberDot_CommitsWithoutDuplicatingQualifier()
        {
            // 2026-10-27 用户需求四：on a. 打点后——首项=整词连接条件，Tab 提交插入文本省掉
            // 已打出的 a.（否则拼出 a.a.EmpAutoID）——编辑器终态 on a.EmpAutoID = b.EmpAutoID
            var state = new SqlPaneState();
            state.TestMarkConnected("srv", "MyDb", "sa");
            state.Catalog.TestSeedObjects("MyDb", new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "TPS_Employee" },
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "TKQ_CardData" },
            });
            state.Catalog.TestSeedColumns("MyDb", "dbo", "TPS_Employee", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "EmpAutoID", Type = "int" },
                new SqlColumnMeta { Name = "EmpNo", Type = "varchar(10)" },
            });
            state.Catalog.TestSeedColumns("MyDb", "dbo", "TKQ_CardData", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "CardAutoID", Type = "int" },
                new SqlColumnMeta { Name = "EmpAutoID", Type = "int" },
            });
            var pane = NewPane();
            pane.GuiTestRebindState(state);
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "SELECT * FROM dbo.TPS_Employee a INNER JOIN dbo.TKQ_CardData b on a.";
            editor.CaretIndex = editor.Text.Length;
            bool opened = PumpUntil(() => pane.GuiTestCompletionOpen, TimeSpan.FromSeconds(3));
            Assert.IsTrue(opened, "成员位点号触发弹窗");
            Assert.AreEqual("a.EmpAutoID = b.EmpAutoID", pane.GuiTestCompletionFirstItem,
                "首项=整词连接条件（列名之前置顶）");
            string committed = pane.GuiTestCommitCompletion();
            Assert.AreEqual("EmpAutoID = b.EmpAutoID", committed, "提交插入文本省掉已打出的 a.");
            Assert.IsTrue(editor.Text.EndsWith("on a.EmpAutoID = b.EmpAutoID", StringComparison.Ordinal),
                "终态不重复限定词——实际：" + editor.Text);
        }

        [Test]
        public void TargetColumns_InsertParen_PopupOpensOnParenTrigger()
        {
            // 2026-10-27 情景式：insert into 表 ( ——'(' 触发字符即弹目标表列清单（空词根放行），
            // 键列置顶（EmpAutoID 主键第一）；清单里只有列
            var state = new SqlPaneState();
            state.TestMarkConnected("srv", "MyDb", "sa");
            state.Catalog.TestSeedObjects("MyDb", new List<CatalogObject>
            {
                new CatalogObject { Kind = "table", Schema = "dbo", Name = "TPS_Employee" },
            });
            state.Catalog.TestSeedColumns("MyDb", "dbo", "TPS_Employee", new List<SqlColumnMeta>
            {
                new SqlColumnMeta { Name = "EmpAutoID", Type = "int", Pk = true },
                new SqlColumnMeta { Name = "EmpNo", Type = "varchar(10)" },
            });
            var pane = NewPane();
            pane.GuiTestRebindState(state);
            var editor = pane.GuiTestEditor;
            editor.Text = "";
            editor.Text = "INSERT INTO dbo.TPS_Employee (";
            editor.CaretIndex = editor.Text.Length;
            bool opened = PumpUntil(() => pane.GuiTestCompletionOpen, TimeSpan.FromSeconds(3));
            Assert.IsTrue(opened, "'(' 触发后停顿即弹目标表列清单");
            Assert.AreEqual("EmpAutoID", pane.GuiTestCompletionFirstItem, "主键列第一");
            string committed = pane.GuiTestCommitCompletion();
            Assert.AreEqual("EmpAutoID", committed);
            Assert.IsTrue(editor.Text.EndsWith("dbo.TPS_Employee (EmpAutoID", StringComparison.Ordinal),
                "实际：" + editor.Text);
        }
    }
}

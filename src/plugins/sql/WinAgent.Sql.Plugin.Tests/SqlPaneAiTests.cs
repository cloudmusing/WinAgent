using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using WinAgent.Plugins.Abstractions;
using SW = System.Windows;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// AI 行内续写面板装配（F7，2026-11-07 手动生成/修复已取消）：默认关零请求、开启懒创建、
    /// 多行幽灵接受单 undo、设置卡开关与通道可用性。请求全部走 FakeChannel
    /// （SqlWorkbench.SetLlmChannel），STA 泵 dispatcher 等异步写回。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlPaneAiTests
    {
        private SqlPaneSettings _origSettings;
        private SqlPaneState _origDefault;

        [SetUp]
        public void NormalizeSettings()
        {
            // 模拟 WPF UI 线程上下文：面板 async 方法 await 后要在 Dispatcher 上续走（真实宿主同款）。
            // NUnit STA 线程默认没有 SynchronizationContext——缺了会让续段落到线程池，UI 写回抛跨线程异常。
            System.Threading.SynchronizationContext.SetSynchronizationContext(
                new SWT.DispatcherSynchronizationContext(SWT.Dispatcher.CurrentDispatcher));
            _origSettings = SqlPaneSettingsStore.Default.Load();
            _origDefault = SqlPaneState.Default;
            SqlWorkbench.SetLlmChannel(null);
            SqlUsageIndex.Default.ResetForTests();   // 频度=0（防真实历史影响选表确定性）
        }

        [TearDown]
        public void Restore()
        {
            SqlWorkbench.SetLlmChannel(null);
            SqlPaneState.SwapDefault(_origDefault);
            SqlPaneSettingsStore.Default.Save(_origSettings);
            SqlTheme.Apply(false, null, null, null);
        }

        private sealed class FakeChannel : ILlmCompletionHost
        {
            public int Calls;
            public string Reply = "SELECT 1";
            public bool Available = true;
            public LlmCompletionRequest LastRequest;
            public bool IsCompletionAvailable { get { return Available; } }
            public Task<LlmCompletionResult> CompleteAsync(LlmCompletionRequest request, CancellationToken ct)
            {
                Calls++;
                LastRequest = request;
                return Task.FromResult(Reply == null ? null : new LlmCompletionResult { Text = Reply });
            }
            public List<LlmModelInfo> ListModels() { return new List<LlmModelInfo>(); }
        }

        private static SqlPane OpenPane(bool aiOn)
        {
            SqlPaneSettingsStore.Default.Save(new SqlPaneSettings
            {
                AiSuggestions = aiOn,
                CompletionEnabled = false,
                RankByUsage = false,
                HoverInfo = false,
                SnippetsEnabled = false,
                LintEnabled = false,
            });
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
                Thread.Sleep(15);
            }
            return true;
        }

        /// <summary>泵一段时间让 DispatcherTimer 到点落定（打字触发的 120ms 补全防抖等）。</summary>
        private static void PumpFor(TimeSpan duration)
        {
            var deadline = DateTime.UtcNow + duration;
            while (DateTime.UtcNow < deadline) { PumpOnce(); Thread.Sleep(15); }
        }

        [Test]
        public void DefaultOff_NoAdvisorAndNoRequests()
        {
            var fake = new FakeChannel();
            SqlWorkbench.SetLlmChannel(fake);
            var pane = OpenPane(false);
            try
            {
                Assert.IsFalse(pane.GuiTestAdvisorActive, "关闭态不实例化 advisor（零请求）");
                pane.GuiTestAskGhostNow();
                Assert.AreEqual(0, fake.Calls, "关闭态手动触发也不请求");
                pane.GuiTestEditor.Text = "SELECT";
                pane.GuiTestEditor.CaretIndex = 6;
                pane.GuiTestTypeChar(' ');
                Assert.IsFalse(pane.GuiTestAdvisorActive, "关闭态真实键入=advisor 不复活");
                Assert.AreEqual(0, fake.Calls, "关闭态真实键入=零请求");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void Enabled_GhostMultiLine_AcceptAndSingleUndo()
        {
            const string seed = "SELECT * FROM dbo.Employees WHERE ";
            const string reply = "EmpNo > 1\nORDER BY EmpNo";
            var fake = new FakeChannel { Reply = reply };
            SqlWorkbench.SetLlmChannel(fake);
            var pane = OpenPane(true);   // 不注入已连状态：列预热会真连库，Fire 前段会被卡住
            try
            {
                Assert.IsTrue(pane.GuiTestAdvisorActive, "开启+通道就绪=懒创建 advisor");
                var ed = pane.GuiTestEditor;
                ed.Text = seed;
                ed.CaretIndex = seed.Length;
                // 离屏面板 IsVisible=false：打字后 120ms 补全防抖 tick 会重评 AI 门（paneVisible=false
                // →清幽灵）。先让它落定再要幽灵，否则刚上屏就被清（生产窗口可见无此路径）。
                PumpFor(TimeSpan.FromMilliseconds(250));
                pane.GuiTestAskGhostNow();
                Assert.IsTrue(PumpUntil(() => pane.GuiTestGhostText.Length > 0, TimeSpan.FromSeconds(5)),
                    "幽灵建议落地 calls=" + fake.Calls);
                Assert.AreEqual(reply, pane.GuiTestGhostText, "多行续写原样进幽灵");
                Assert.IsTrue(fake.Calls >= 1);
                StringAssert.Contains("sql-editor-inline", fake.LastRequest.PurposeTag);

                pane.GuiTestKey(System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.None);
                Assert.AreEqual(seed + reply, ed.Text, "Tab 整段接受=单 undo 单元");
                ed.Undo();
                Assert.AreEqual(seed, ed.Text, "一次 undo 还原");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void ToggleOff_DisposesAdvisorAndStopsRequests()
        {
            var fake = new FakeChannel();
            SqlWorkbench.SetLlmChannel(fake);
            var pane = OpenPane(false);
            try
            {
                Assert.IsFalse(pane.GuiTestAdvisorActive);
                pane.GuiTestSetAiSuggestions(true);
                Assert.IsTrue(pane.GuiTestAdvisorActive, "开=懒创建");
                Assert.IsTrue(SqlPaneSettingsStore.Default.Load().AiSuggestions, "开关落盘");
                pane.GuiTestSetAiSuggestions(false);
                Assert.IsFalse(pane.GuiTestAdvisorActive, "关=销毁 advisor");
                pane.GuiTestAskGhostNow();
                Assert.AreEqual(0, fake.Calls, "关闭后不再请求");
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void EditorMenu_HasNoManualAiEntries()
        {
            var pane = OpenPane(true);
            try
            {
                var menu = pane.GuiTestEditor.ContextMenu;
                Assert.IsNotNull(menu, "编辑器有右键菜单");
                foreach (var item in menu.Items)
                {
                    var mi = item as System.Windows.Controls.MenuItem;
                    if (mi == null) continue;
                    var header = mi.Header as string ?? "";
                    Assert.IsFalse(header.Contains("AI"), "手动 AI 生成/修复入口已取消，残留项: " + header);
                }
            }
            finally { pane.Shutdown(); }
        }

        [Test]
        public void SettingsDialog_AiCard_ReflectsStateAndTogglesAdvisor()
        {
            var fake = new FakeChannel();
            SqlWorkbench.SetLlmChannel(fake);
            var pane = OpenPane(false);
            var dlg = pane.GuiTestCreateSettingsDialog();
            try
            {
                Assert.IsTrue(dlg.GuiTestHasAiCard, "设置弹窗有 AI 续写卡");
                Assert.IsTrue(dlg.GuiTestAiAvailable, "有可用通道=卡片可操作");
                Assert.IsFalse(dlg.GuiTestAiOn, "初值=面板开关（默认关）");
                Assert.AreEqual("跟随会话", dlg.GuiTestAiModelLabel, "默认模型=跟随会话");
                Assert.IsTrue(dlg.GuiTestAiThinking, "禁思考默认开");

                dlg.GuiTestSetAi(true);
                Assert.IsTrue(pane.GuiTestAdvisorActive, "弹窗开关即时生效=创建 advisor");
                Assert.IsTrue(SqlPaneSettingsStore.Default.Load().AiSuggestions, "开关落盘");
                dlg.GuiTestSetAi(false);
                Assert.IsFalse(pane.GuiTestAdvisorActive, "关=销毁");
            }
            finally
            {
                dlg.Close();
                pane.Shutdown();
            }
        }

        [Test]
        public void SettingsDialog_NoUsableChannel_CardDisabled()
        {
            var fake = new FakeChannel { Available = false };
            SqlWorkbench.SetLlmChannel(fake);
            var pane = OpenPane(true);
            var dlg = pane.GuiTestCreateSettingsDialog();
            try
            {
                Assert.IsTrue(dlg.GuiTestHasAiCard);
                Assert.IsFalse(dlg.GuiTestAiAvailable, "无可用通道=整卡禁用");
            }
            finally
            {
                dlg.Close();
                pane.Shutdown();
            }
        }
    }
}

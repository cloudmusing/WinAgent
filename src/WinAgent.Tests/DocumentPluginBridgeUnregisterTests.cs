using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WinAgent.Core.Plugins;
using WinAgent.Core.Tools;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Tests
{
    /// <summary>
    /// DocumentPluginBridge 运行时撤出/幂等单测（2026-11-06 插件启停闭环）：
    /// - OnActivated → 工具（派发+LLM 可见）/提示词段/子代理排除/页签订记/描述符 全登记
    /// - Unregister → 上述整面撤空（IsDynamicRegistered=false、ToolDefinitions/PromptSections 空、
    ///   页签订记移除并发 SidePanePluginUnregistered 事件）
    /// - 重激活（同 id 同实例）→ 不重复（幂等桶替换）；标题转发委托不重复挂接
    /// - 关停用→重启用闭环的桥接面恢复（复用句柄分支的 OnActivated 重登记等价面）
    /// 反挂验证：临时移除 OnActivated 的桶替换/Unregister 的 UnregisterDynamic → 对应断言红。
    /// </summary>
    [TestFixture]
    public class DocumentPluginBridgeUnregisterTests
    {
        private FakeDocPlugin _plugin;

        [OneTimeSetUp]
        public void OneTimeSetUp() => WinAgent.Core.Services.AppLogger.UseIsolatedTestLog();

        [SetUp]
        public void SetUp()
        {
            _plugin = new FakeDocPlugin("fake-doc");
            // 清场（其他用例残留的动态工具/桶）——Unregister 幂等
            DocumentPluginBridge.Unregister("fake-doc");
            ToolDispatcher.UnregisterDynamic("fake_tool_a");
            ToolDispatcher.UnregisterDynamic("fake_tool_b");
        }

        [TearDown]
        public void TearDown()
        {
            DocumentPluginBridge.Unregister("fake-doc");
            ToolDispatcher.UnregisterDynamic("fake_tool_a");
            ToolDispatcher.UnregisterDynamic("fake_tool_b");
        }

        [Test]
        public void OnActivated_RegistersToolsPromptSectionPane()
        {
            DocumentPluginBridge.OnActivated("fake-doc", _plugin);

            var tools = DocumentPluginBridge.ToolDefinitions;
            Assert.AreEqual(2, tools.Count(t => t.Function?.Name == "fake_tool_a" || t.Function?.Name == "fake_tool_b"),
                "LLM 可见面应有 fake_tool_a/b");
            Assert.IsTrue(ToolDispatcher.IsDynamicRegistered("fake_tool_a"), "派发表已注册");
            CollectionAssert.Contains(DocumentPluginBridge.PromptSections, "## Fake domain guidance");
            CollectionAssert.Contains(DocumentPluginBridge.SubAgentExcludedTools, "fake_tool_b");
            Assert.IsNotNull(DocumentPluginBridge.FindDescriptor("fake_tool_a"));
            Assert.AreEqual(1, DocumentPluginBridge.GetRegisteredSidePanes().Count(t => t.Item1 == "fake-doc"),
                "页签订记一次");
        }

        [Test]
        public void Unregister_WithdrawsEverything_AndFiresEvent()
        {
            DocumentPluginBridge.OnActivated("fake-doc", _plugin);
            string unregisteredId = null;
            DocumentPluginBridge.SidePanePluginUnregistered += Capture;
            try
            {
                DocumentPluginBridge.Unregister("fake-doc");
            }
            finally { DocumentPluginBridge.SidePanePluginUnregistered -= Capture; }
            void Capture(string id) => unregisteredId = id;

            Assert.AreEqual("fake-doc", unregisteredId, "应发页签注销事件");
            // 反挂点：移除 Unregister 内的 ToolDispatcher.UnregisterDynamic → 下一行红
            Assert.IsFalse(ToolDispatcher.IsDynamicRegistered("fake_tool_a"), "派发表应注销");
            Assert.IsFalse(ToolDispatcher.IsDynamicRegistered("fake_tool_b"));
            Assert.AreEqual(0, DocumentPluginBridge.ToolDefinitions.Count, "LLM 可见面应清空");
            Assert.AreEqual(0, DocumentPluginBridge.PromptSections.Count, "提示词段应清空");
            Assert.AreEqual(0, DocumentPluginBridge.SubAgentExcludedTools.Count);
            Assert.IsNull(DocumentPluginBridge.FindDescriptor("fake_tool_a"));
            Assert.AreEqual(0, DocumentPluginBridge.GetRegisteredSidePanes().Count(t => t.Item1 == "fake-doc"));
        }

        [Test]
        public void Unregister_Idempotent_NoEventWhenAbsent()
        {
            int fired = 0;
            DocumentPluginBridge.SidePanePluginUnregistered += CountFire;
            try
            {
                DocumentPluginBridge.Unregister("fake-doc");   // 从未注册
                DocumentPluginBridge.Unregister("fake-doc");   // 二次注销
            }
            finally { DocumentPluginBridge.SidePanePluginUnregistered -= CountFire; }
            Assert.AreEqual(0, fired, "无桶时不应发事件");
            void CountFire(string id) => fired++;
        }

        [Test]
        public void OnActivated_Twice_SameId_NoDuplicates()
        {
            DocumentPluginBridge.OnActivated("fake-doc", _plugin);
            DocumentPluginBridge.OnActivated("fake-doc", _plugin);   // 停用→重启用（复用句柄分支）等价路径

            // 反挂点：OnActivated 去掉「先清同 id 旧桶」→ 计数翻倍红
            Assert.AreEqual(1, DocumentPluginBridge.ToolDefinitions.Count(t => t.Function?.Name == "fake_tool_a"),
                "重复注册：fake_tool_a 出现多次");
            Assert.AreEqual(1, DocumentPluginBridge.ToolDefinitions.Count(t => t.Function?.Name == "fake_tool_b"));
            Assert.AreEqual(1, DocumentPluginBridge.PromptSections.Count(s => s == "## Fake domain guidance"));
            Assert.AreEqual(1, DocumentPluginBridge.GetRegisteredSidePanes().Count(t => t.Item1 == "fake-doc"));
        }

        [Test]
        public void OnActivated_AfterDisable_FaceFullyRestored()
        {
            // 停用（Disable 的桥接动作 = Unregister）→ 重启用（TryEnable 复用句柄分支的桥接动作 =
            // 再跑 OnActivated）：工具/提示词段/页签全部回来——此前该分支不重桥接，须重启进程才恢复。
            DocumentPluginBridge.OnActivated("fake-doc", _plugin);
            DocumentPluginBridge.Unregister("fake-doc");
            Assert.AreEqual(0, DocumentPluginBridge.ToolDefinitions.Count);

            DocumentPluginBridge.OnActivated("fake-doc", _plugin);
            Assert.AreEqual(2, DocumentPluginBridge.ToolDefinitions.Count);
            Assert.AreEqual(1, DocumentPluginBridge.PromptSections.Count);
            Assert.IsTrue(ToolDispatcher.IsDynamicRegistered("fake_tool_a"));
            Assert.AreEqual(1, DocumentPluginBridge.GetRegisteredSidePanes().Count(t => t.Item1 == "fake-doc"));
        }

        [Test]
        public void Unregister_StaticToolSameName_RestoresStaticAttr()
        {
            // 动态注册曾遮蔽同名静态工具（RegisterDynamic 覆盖 _attrs）→ 注销须回填静态特性
            var staticAttr = ToolDispatcher.GetAttribute("read");
            Assert.IsNotNull(staticAttr, "前置：静态工具 read 存在");
            ToolDispatcher.RegisterDynamic("read", new AgentToolAttribute("read", "fake override") { NeedsWrite = true },
                (args, ct, progress) => "{}");
            Assert.AreEqual("fake override", ToolDispatcher.GetAttribute("read").Description, "动态已遮蔽");
            ToolDispatcher.UnregisterDynamic("read");
            Assert.AreEqual(staticAttr.Description, ToolDispatcher.GetAttribute("read").Description, "静态特性未回填");
        }

        [Test]
        public void TitleHandler_DetachedOnReactivate_SingleForward()
        {
            int hostFires = 0;
            DocumentPluginBridge.DocumentTitleChanged += CountFire;
            try
            {
                DocumentPluginBridge.OnActivated("fake-doc", _plugin);
                _plugin.RaiseTitle("first");
                Assert.AreEqual(1, hostFires, "宿主转发一次");

                DocumentPluginBridge.OnActivated("fake-doc", _plugin);   // 重激活：旧委托须摘除
                _plugin.RaiseTitle("second");
                // 反挂点：OnActivated 不摘旧标题委托 → 这里得 3（双转发）红
                Assert.AreEqual(2, hostFires, "重激活后仍只一跳（旧匿名委托未摘会双转发）");
            }
            finally { DocumentPluginBridge.DocumentTitleChanged -= CountFire; }
            void CountFire(string title) => hostFires++;
        }

        // ───────────────────── 假文档插件（契约最小实现） ─────────────────────

        private sealed class FakeDocPlugin : IHarnessPlugin, IDocumentPlugin, IPromptSectionProvider, ISidePanePlugin
        {
            private readonly string _id;

            public FakeDocPlugin(string id) { _id = id; }

            public string Id => _id;
            public PluginManifest Manifest => new PluginManifest { Id = _id, Name = "Fake Doc", Version = "1.0", ContractMajor = PluginContract.Major };
            public void Initialize(IPluginHost host) { }
            public bool Matches(HarnessProviderContext context) => false;
            public Microsoft.Extensions.AI.IChatClient CreateClient(HarnessProviderContext context) => null;
            public IReadOnlyList<PluginModelInfo> GetModelCatalog(HarnessProviderContext context) => null;

            public event EventHandler<string> DocumentTitleChanged;
            public void RaiseTitle(string title) { DocumentTitleChanged?.Invoke(this, title); }

            public IReadOnlyList<DocumentToolDescriptor> GetTools() => new[]
            {
                new DocumentToolDescriptor
                {
                    Name = "fake_tool_a",
                    Description = "fake tool a",
                    ParametersSchemaJson = "[{\"name\":\"x\",\"type\":\"string\",\"description\":\"param\",\"required\":true}]",
                    Invoke = (args, ct, progress) => "{\"ok\":true,\"tool\":\"a\"}",
                },
                new DocumentToolDescriptor
                {
                    Name = "fake_tool_b",
                    Description = "fake tool b (sub-agent excluded)",
                    ExcludeFromSubAgents = true,
                    Invoke = (args, ct, progress) => "{\"ok\":true,\"tool\":\"b\"}",
                },
            };

            public bool AttachPanel(IntPtr panelHwnd) => false;
            public void DetachPanel() { }
            public void Shutdown() { }

            public string GetSystemPromptSection() => "## Fake domain guidance";

            public string PaneTitle => "Fake Pane";
            public object CreatePaneContent() => null;
            public void OnPaneClosed() { }
            public void OnThemeChanged(bool dark, string accentHex, string panelBgHex, string textPrimaryHex) { }
            public event EventHandler<string> PaneTitleChanged;
        }
    }
}

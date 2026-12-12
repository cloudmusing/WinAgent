using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using WinAgent.Plugins.Abstractions;
using SW = System.Windows;
using SWT = System.Windows.Threading;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 打字续显与接受后预取（升级方案 P0-A/P1-A，2026-10-26）。TryReuseGhost 纯静态表测；
    /// 预取走 fake ILlmCompletionHost 注入 SqlWorkbench（SqlWorkbench.SetLlmChannel 是 public）
    /// + STA 泵 dispatcher——Fire 的 await 链在 PushFrame 里续走，Status 事件序列断言。
    /// SqlPaneState 未连接 → 列预热自动跳过，无库可测。
    /// </summary>
    [TestFixture]
    [Apartment(System.Threading.ApartmentState.STA)]
    public class SqlGhostContinuationTests
    {
        // ── P0-A TryReuseGhost 纯静态 ──

        [Test]
        public void TryReuse_WordPrefix_Trimmed()
        {
            // 打 fGoo 幽灵 dsID… → 续打 ds → 幽灵剩 ID…（零网络）
            string g;
            Assert.AreEqual(SqlGhostAdvisor.GhostReuse.Trimmed,
                SqlGhostAdvisor.TryReuseGhost("dsID = 1", "WHERE fGoo", 10, "WHERE fGoods", 12, out g), "词内续打裁剪");
            Assert.AreEqual("ID = 1", g);
        }

        [Test]
        public void TryReuse_TypedWholeGhost_Exhausted()
        {
            string g;
            Assert.AreEqual(SqlGhostAdvisor.GhostReuse.Exhausted,
                SqlGhostAdvisor.TryReuseGhost(" x1", "WHERE a", 7, "WHERE a x1", 10, out g), "打完整条=隐式接受");
            Assert.AreEqual("", g);
        }

        [Test]
        public void TryReuse_Diverge_Backspace_ElsewhereEdit_None()
        {
            string g;
            Assert.AreEqual(SqlGhostAdvisor.GhostReuse.None,
                SqlGhostAdvisor.TryReuseGhost("dsID", "WHERE fGoo", 10, "WHERE fGoz", 11, out g), "打偏（幽灵不以 z 开头）");
            Assert.AreEqual(SqlGhostAdvisor.GhostReuse.None,
                SqlGhostAdvisor.TryReuseGhost("dsID", "WHERE fGoo", 10, "WHERE fGo", 9, out g), "删除（变短）");
            Assert.AreEqual(SqlGhostAdvisor.GhostReuse.None,
                SqlGhostAdvisor.TryReuseGhost("dsID", "WHERE fGoo", 10, "WHEXX fGoo", 10, out g), "他处编辑（非前缀）");
            Assert.AreEqual(SqlGhostAdvisor.GhostReuse.None,
                SqlGhostAdvisor.TryReuseGhost("dsID", "WHERE fGoo", 10, "WHERE fGoo\r\n", 10, out g), "插入换行（结构字符）");
            Assert.AreEqual(SqlGhostAdvisor.GhostReuse.None,
                SqlGhostAdvisor.TryReuseGhost("dsID", "WHERE fGoo", 9, "WHERE fGoo", 8, out g), "光标回退");
        }

        [Test]
        public void TryReuse_CaseInsensitive_Space_Trimmed()
        {
            string g;
            Assert.AreEqual(SqlGhostAdvisor.GhostReuse.Trimmed,
                SqlGhostAdvisor.TryReuseGhost("AND b.x", "WHERE a", 7, "WHERE aAND", 10, out g),
                "大小写不敏感：打 AND 匹配幽灵 AND");
            Assert.AreEqual(" b.x", g);
            // 空格也在放行集
            Assert.AreEqual(SqlGhostAdvisor.GhostReuse.Trimmed,
                SqlGhostAdvisor.TryReuseGhost(" AND b.x", "WHERE a", 7, "WHERE a ", 8, out g), "打空格续用");
            Assert.AreEqual("AND b.x", g);
        }

        // ── P1-A 接受后预取（fake 通道 + STA 泵）──

        private sealed class FakeChannel : ILlmCompletionHost
        {
            public int Calls;
            public string Reply = " ORDER BY fDate";
            public bool IsCompletionAvailable { get { return true; } }
            public Task<LlmCompletionResult> CompleteAsync(LlmCompletionRequest request, CancellationToken ct)
            {
                Calls++;
                return Task.FromResult(new LlmCompletionResult { Text = Reply });
            }
            public List<LlmModelInfo> ListModels() { return new List<LlmModelInfo>(); }
        }

        [Test]
        public void NotifyNextAfterAccept_GatesPass_FiresImmediately()
        {
            var fake = new FakeChannel();
            SqlWorkbench.SetLlmChannel(fake);
            try
            {
                var advisor = new SqlGhostAdvisor();
                var statuses = new List<string>();
                advisor.Status += s => statuses.Add(s);
                // 造一段 >40 词元的前文（词元下限门）
                var text = "SELECT * FROM tpsDemoHr.dbo.Employee a INNER JOIN tpsDemoHr.dbo.Department b on ";   // 真实 JOIN 语句（9 词元——40 门误杀的实录场景）
                int caret = text.Length;
                advisor.NotifyNextAfterAccept(text, caret, true, true, false, false, false, true);
                Assert.IsTrue(PumpUntil(() => fake.Calls >= 1, TimeSpan.FromSeconds(2)), "预取立即发（跳过冷却；Calls 在 Task.Run 线程池自增——泵等非赌竞态）");
                Assert.IsTrue(PumpUntil(() => statuses.Contains("req"), TimeSpan.FromSeconds(2)), "Status=req");
                Assert.IsTrue(PumpUntil(() => statuses.Contains("ok") || statuses.Contains("empty"), TimeSpan.FromSeconds(2)), "结果落地");
            }
            finally { SqlWorkbench.SetLlmChannel(null); }
        }

        [Test]
        public void NotifyNextAfterAccept_GateBlocked_NoFire()
        {
            var fake = new FakeChannel();
            SqlWorkbench.SetLlmChannel(fake);
            try
            {
                var advisor = new SqlGhostAdvisor();
                var text = "SELECT * FROM tpsDemoHr.dbo.Employee a INNER JOIN tpsDemoHr.dbo.Department b on ";   // 真实 JOIN 语句（9 词元——40 门误杀的实录场景）
                advisor.NotifyNextAfterAccept(text, text.Length, aiEnabled: false, true, false, false, false, true);
                Assert.AreEqual(0, fake.Calls, "AI 关=不预取（不烧 token）");
                advisor.NotifyNextAfterAccept(text, text.Length, true, true, imeComposing: true, false, false, true);
                Assert.AreEqual(0, fake.Calls, "IME 中=不预取");
                advisor.NotifyNextAfterAccept(text, text.Length, true, true, false, popupOpen: true, false, true);
                Assert.AreEqual(0, fake.Calls, "目录弹窗开=不预取");
            }
            finally { SqlWorkbench.SetLlmChannel(null); }
        }

        [Test]
        public void Notify_TypingWithinGhost_ReusesWithoutRequest()
        {
            var fake = new FakeChannel();
            SqlWorkbench.SetLlmChannel(fake);
            try
            {
                var advisor = new SqlGhostAdvisor();
                var ghosts = new List<string>();
                advisor.GhostChanged += g => ghosts.Add(g);
                // 先发一次拿到幽灵（长上下文过词元门）
                var text = "SELECT * FROM tpsDemoHr.dbo.Employee a INNER JOIN tpsDemoHr.dbo.Department b WHERE a.fGoo";
                advisor.NotifyNextAfterAccept(text, text.Length, true, true, false, false, false, true);
                Assert.IsTrue(PumpUntil(() => fake.Calls >= 1, TimeSpan.FromSeconds(2)),
                    "首次请求（CompleteAsync 在 Task.Run 线程池自增——泵等非赌竞态）");
                Assert.IsTrue(PumpUntil(() => ghosts.Any(g => !string.IsNullOrEmpty(g)), TimeSpan.FromSeconds(2)), "幽灵已出");
                // 续打幽灵开头（fake 回 " ORDER BY fDate"——剥离后以 ' ORD' 中的 O 开头，打 O）
                var ghost0 = ghosts.Last(g => !string.IsNullOrEmpty(g));
                var typed = ghost0[0].ToString();
                var text2 = text + typed;
                var before = fake.Calls;
                advisor.Notify(text2, text2.Length, true, true, false, false, false, true);
                Assert.AreEqual(before, fake.Calls, "续显零网络（P0-A 核心）");
                Assert.IsTrue(PumpUntil(() => ghosts.Count(g => !string.IsNullOrEmpty(g)) >= 2, TimeSpan.FromSeconds(1)),
                    "幽灵裁剪重显（非空幽灵第二次出现）");
                Assert.AreEqual(ghost0.Substring(1), ghosts.Last(g => !string.IsNullOrEmpty(g)), "裁掉已打字符");
            }
            finally { SqlWorkbench.SetLlmChannel(null); }
        }

        private static bool PumpUntil(Func<bool> cond, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!cond())
            {
                if (DateTime.UtcNow > deadline) return false;
                var frame = new SWT.DispatcherFrame();
                SWT.Dispatcher.CurrentDispatcher.BeginInvoke(SWT.DispatcherPriority.Background,
                    new Action(() => { frame.Continue = false; }));
                SWT.Dispatcher.PushFrame(frame);
                Thread.Sleep(15);
            }
            return true;
        }

        // ── 2026-10-26 "显示粘着但 Tab 落盘正常"取证批次：过期帧三守卫 ──

        private sealed class DelayChannel : ILlmCompletionHost
        {
            public string Reply = " ORDER BY fDate";
            public bool IsCompletionAvailable { get { return true; } }
            public System.Threading.Tasks.Task<LlmCompletionResult> CompleteAsync(LlmCompletionRequest request, CancellationToken ct)
            {
                // 300ms 延迟：模拟模型在飞期间用户继续打字（防抖 350ms 后才有第二发——第一发
                // 完成时未被取消，靠过期守卫判 _pending 已变）
                return System.Threading.Tasks.Task.Delay(300, ct).ContinueWith(
                    t => new LlmCompletionResult { Text = Reply });
            }
            public List<LlmModelInfo> ListModels() { return new List<LlmModelInfo>(); }
        }

        [Test]
        public void Fire_TextChangedInFlight_DiscardedAsStale()
        {
            var fake = new DelayChannel();
            SqlWorkbench.SetLlmChannel(fake);
            try
            {
                var advisor = new SqlGhostAdvisor();
                var ghosts = new List<string>();
                var statuses = new List<string>();
                advisor.GhostChanged += g => ghosts.Add(g);
                advisor.Status += s => statuses.Add(s);
                var text = "SELECT * FROM tpsDemoHr.dbo.Employee a INNER JOIN tpsDemoHr.dbo.Department b WHERE a.fGoo";
                advisor.NotifyNextAfterAccept(text, text.Length, true, true, false, false, false, true);
                PumpUntil(() => statuses.Contains("req"), TimeSpan.FromSeconds(2));
                // 在飞期间续打（Notify 更新 _pending*，但 350ms 防抖内不发第二发）
                var text2 = text + "d";
                advisor.Notify(text2, text2.Length, true, true, false, false, false, true);
                Assert.IsTrue(PumpUntil(() => statuses.Contains("stale"), TimeSpan.FromSeconds(3)),
                    "旧文本的回复必须被判过期（status=stale）");
                Assert.IsFalse(ghosts.Any(g => !string.IsNullOrEmpty(g)),
                    "过期回复不得上屏（旧文本归一化的串锚到新光标=错位渲染/双回声）");
            }
            finally { SqlWorkbench.SetLlmChannel(null); }
        }

        [Test]
        public void Notify_TypingOffGhost_ClearsDisplayImmediately()
        {
            var fake = new FakeChannel();
            SqlWorkbench.SetLlmChannel(fake);
            try
            {
                var advisor = new SqlGhostAdvisor();
                var ghosts = new List<string>();
                advisor.GhostChanged += g => ghosts.Add(g);
                var text = "SELECT * FROM tpsDemoHr.dbo.Employee a INNER JOIN tpsDemoHr.dbo.Department b WHERE a.fGoo";
                advisor.NotifyNextAfterAccept(text, text.Length, true, true, false, false, false, true);
                Assert.IsTrue(PumpUntil(() => ghosts.Any(g => !string.IsNullOrEmpty(g)), TimeSpan.FromSeconds(2)), "幽灵已出");
                // 打偏（幽灵开头与所打字符不符）：显示必须**立即**清（旧实现只清快照留显示，
                // 残留幽灵带旧锚点渲染=前导空格叠进已打字符的粘着假象）
                var text2 = text + "Z";   // 幽灵以 ' O' 开头——Z 不匹配
                advisor.Notify(text2, text2.Length, true, true, false, false, false, true);
                Assert.AreEqual("", ghosts.Last(), "打偏即清显示（GhostChanged 收到空串）");
            }
            finally { SqlWorkbench.SetLlmChannel(null); }
        }
    }
}

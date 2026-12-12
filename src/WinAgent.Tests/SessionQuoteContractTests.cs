using System;
using NUnit.Framework;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Tests
{
    /// <summary>
    /// 契约 v1.6 会话引用事件总线回归（2026-11-04「引用到会话」）：Raise 无订阅=false /
    /// 载荷原样到达 / 订阅者异常逐个吞掉不回传触发链（RaiseHostMoved 同款防御）。
    /// 静态事件——fixture 内订阅即 finally 退订，防跨 fixture 污染（NUnit 默认非并行）。
    /// </summary>
    [TestFixture]
    public class SessionQuoteContractTests
    {
        [Test]
        public void Raise_NoSubscriber_ReturnsFalse()
        {
            var p = new SessionQuotePayload { Title = "t", Text = "x" };
            Assert.IsFalse(PluginContractEvents.RaiseSessionQuoteRequested(p), "无订阅者=false（宿主不支持，插件据此降级）");
        }

        [Test]
        public void Raise_Subscriber_ReceivesPayload()
        {
            SessionQuotePayload got = null;
            Action<SessionQuotePayload> h = p => got = p;
            PluginContractEvents.SessionQuoteRequested += h;
            try
            {
                var p = new SessionQuotePayload { Title = "查询 3 · 选中代码", Text = "SELECT 1", IsFile = false };
                Assert.IsTrue(PluginContractEvents.RaiseSessionQuoteRequested(p));
                Assert.AreSame(p, got, "载荷原样到达（引用同一）");
                Assert.AreEqual("查询 3 · 选中代码", got.Title);
            }
            finally { PluginContractEvents.SessionQuoteRequested -= h; }
        }

        [Test]
        public void Raise_SubscriberThrows_DoesNotPropagate_SecondSubscriberStillRuns()
        {
            bool second = false;
            Action<SessionQuotePayload> bad = p => { throw new InvalidOperationException("host handler boom"); };
            Action<SessionQuotePayload> good = p => second = true;
            PluginContractEvents.SessionQuoteRequested += bad;
            PluginContractEvents.SessionQuoteRequested += good;
            try
            {
                Assert.DoesNotThrow(() =>
                    Assert.IsTrue(PluginContractEvents.RaiseSessionQuoteRequested(new SessionQuotePayload())),
                    "订阅者异常不回传插件触发链");
                Assert.IsTrue(second, "逐订阅者防御：一个抛不打断其余订阅者");
            }
            finally
            {
                PluginContractEvents.SessionQuoteRequested -= bad;
                PluginContractEvents.SessionQuoteRequested -= good;
            }
        }

        [Test]
        public void Unsubscribe_AfterRemove_NotCalledAgain()
        {
            int n = 0;
            Action<SessionQuotePayload> h = p => n++;
            PluginContractEvents.SessionQuoteRequested += h;
            try { PluginContractEvents.RaiseSessionQuoteRequested(new SessionQuotePayload()); }
            finally { PluginContractEvents.SessionQuoteRequested -= h; }
            PluginContractEvents.RaiseSessionQuoteRequested(new SessionQuotePayload());
            Assert.AreEqual(1, n, "退订后不再收（且本例退订恢复静态无订阅态）");
        }
    }
}

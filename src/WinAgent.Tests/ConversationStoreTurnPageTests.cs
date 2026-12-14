using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using WinAgent.Core.Llm;
using WinAgent.Core.Services;

namespace WinAgent.Tests
{
    /// <summary>
    /// 历史分页 LoadMessagesByTurns 边界数学（2026-10-08，
    /// docs/plans/2026-10-08-history-pagination.md §3.1 + 评审A/C 用例清单）：
    /// 1) 轮数≤页大小：整页=全量、HasMore=false；
    /// 2) 轮数=页+1：首页排除最老轮、HasMore=true、游标=首页最老 user seq；
    /// 3) 连续两页不交并集=全量（交界轮不重不漏）；
    /// 4) 轮内行（assistant/tool）完整归属；
    /// 5) 空会话/无 user 行 → 空页+false；
    /// 6) beforeUserSeq 早于最老 user 行 → 空页+false；
    /// 7) 异常数据（tool 结果行落点晚于下一轮 user 行）不抛（显示空结果体为已知降级）。
    /// </summary>
    [TestFixture]
    public class ConversationStoreTurnPageTests
    {
        private string _dbDir;

        [SetUp]
        public void Setup()
        {
            _dbDir = Path.Combine(Path.GetTempPath(), "winagent-turnpage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dbDir);
            ConversationStore.UseTestDatabase(_dbDir);
            ConversationStore.Initialize();
        }

        [TearDown]
        public void Teardown()
        {
            ConversationStore.Shutdown();
            try { Directory.Delete(_dbDir, true); } catch { }
        }

        private static long NewConv() => ConversationStore.CreateConversation("test", "(none)");
        private static void Add(long cid, string role, string content = "x")
            => ConversationStore.AppendMessage(cid, new ChatMessage { Role = role, Content = content });

        /// <summary>造 n 轮：每轮 user + assistant + tool 三行。</summary>
        private static void AddTurns(long cid, int n)
        {
            for (int i = 1; i <= n; i++)
            {
                Add(cid, "user", $"u{i}");
                Add(cid, "assistant", $"a{i}");
                Add(cid, "tool", $"t{i}");
            }
        }

        [Test]
        public void TurnsFitInPage_FullLoad_NoMore()
        {
            long cid = NewConv(); AddTurns(cid, 3);
            var page = ConversationStore.LoadMessagesByTurns(cid, 12);
            Assert.AreEqual(9, page.Rows.Count, "不足一页=全量");
            Assert.IsFalse(page.HasMore);
            Assert.AreEqual(page.Rows.Min(m => m.Seq), page.OldestUserSeq, "游标=最老 user 行 seq");
            Assert.AreEqual("user", page.Rows[0].Role, "页起点必为 user 行");
        }

        [Test]
        public void OneTurnBeyondPage_FirstPageExcludesOldest_HasMore()
        {
            long cid = NewConv(); AddTurns(cid, 13);
            var page = ConversationStore.LoadMessagesByTurns(cid, 12);
            Assert.AreEqual(36, page.Rows.Count, "12/13 轮 = 36 行（最老轮被排除）");
            Assert.IsTrue(page.HasMore);
            Assert.AreEqual("u2", page.Rows[0].Content, "首页从第 2 轮 user 起");
        }

        [Test]
        public void TwoConsecutivePages_UnionIsFull_NoOverlap()
        {
            long cid = NewConv(); AddTurns(cid, 20);
            var p1 = ConversationStore.LoadMessagesByTurns(cid, 12);
            var p2 = ConversationStore.LoadMessagesByTurns(cid, 12, p1.OldestUserSeq);
            var full = ConversationStore.LoadMessages(cid);

            var union = p2.Rows.Concat(p1.Rows).ToList();
            Assert.AreEqual(full.Count, union.Count, "两页行数和=全量（不重不漏）");
            CollectionAssert.AreEqual(
                full.Select(m => m.Seq).ToList(),
                union.OrderBy(m => m.Seq).Select(m => m.Seq).ToList(),
                "两页并集按 seq = 全量集合");
            Assert.AreEqual("user", p2.Rows[0].Role, "第二页起点仍为 user 行");
            Assert.AreEqual(24, p2.Rows.Count, "20 轮：第二页 = 剩余 8 轮 24 行");
            Assert.IsFalse(p2.HasMore, "第二页取尽");
            Assert.AreEqual(0, ConversationStore.LoadMessagesByTurns(cid, 12, p2.OldestUserSeq).Rows.Count,
                "游标到底后再取=空页");
        }

        [Test]
        public void EmptyConversation_EmptyPage()
        {
            long cid = NewConv();
            var page = ConversationStore.LoadMessagesByTurns(cid, 12);
            Assert.AreEqual(0, page.Rows.Count);
            Assert.IsFalse(page.HasMore);
            Assert.IsNull(page.OldestUserSeq);
        }

        [Test]
        public void NoUserRows_EmptyPage()
        {
            long cid = NewConv();
            Add(cid, "assistant", "a"); Add(cid, "tool", "t");
            var page = ConversationStore.LoadMessagesByTurns(cid, 12);
            Assert.AreEqual(0, page.Rows.Count);
            Assert.IsFalse(page.HasMore);
        }

        [Test]
        public void CursorBeforeOldestUser_EmptyPage()
        {
            long cid = NewConv(); AddTurns(cid, 2);
            var full = ConversationStore.LoadMessages(cid);
            long oldestSeq = full.Min(m => m.Seq);
            var page = ConversationStore.LoadMessagesByTurns(cid, 12, oldestSeq);
            Assert.AreEqual(0, page.Rows.Count);
            Assert.IsFalse(page.HasMore);
        }

        [Test]
        public void OrphanToolResultAfterNextUser_DoesNotThrow()
        {
            // 异常数据：轮1 的 tool 结果行落点晚于轮2 的 user 行（中断轮残留）。
            // 分页窗内该 tool_use 显示为空结果体（已知降级，方案 §9）——只断言不抛。
            long cid = NewConv();
            Add(cid, "user", "u1");
            Add(cid, "assistant", "a1");           // 轮1 tool_use（内容格式此处不关键）
            Add(cid, "user", "u2");
            Add(cid, "tool", "late-t1");           // 迟到的轮1 结果
            Add(cid, "assistant", "a2");
            Assert.DoesNotThrow(() =>
            {
                var page = ConversationStore.LoadMessagesByTurns(cid, 1);
                // 迟到 tool 行按 seq 落在 u2 与 a2 之间 → 属最近轮切片（连续 seq 切片语义；
                // 其配对显示降级是 HistoryMessageBuilder 域，此处只钉存储层不抛且边界正确）
                Assert.AreEqual(3, page.Rows.Count, "最近 1 轮 = u2 起的连续 3 行");
                Assert.AreEqual("user", page.Rows[0].Role);
            });
        }
    }
}

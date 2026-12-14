using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 片段会话状态机（F5，2026-11-07）：首个停靠位选中、Tab/Shift+Tab 推进回退、填值消费、
    /// 编辑非当前停靠位=错位结束、公共前后缀 diff 修正偏移。纯逻辑无 UI。
    /// </summary>
    [TestFixture]
    public class SqlSnippetSessionTests
    {
        // ssf 以 CRLF 实例化：SELECT *(8) \r\n FROM (15) dbo.Table(24) \r\n WHERE(32) 1 = 1(37)
        private const int Stop1Start = 15, Stop1Len = 9, Stop2Start = 32, Stop2Len = 5, Final = 37;

        private static SqlSnippetInstance Inst()
        {
            return SqlSnippetEngine.Instantiate(SqlSnippetEngine.Find("ssf"), "\r\n");
        }

        private static SqlSnippetSession Start(out SqlSnippetInstance inst)
        {
            inst = Inst();
            return SqlSnippetSession.Start(inst.Text, inst.Stops, inst.FinalCaret);
        }

        [Test]
        public void Start_CurrentIsFirstStop()
        {
            SqlSnippetInstance inst;
            var s = Start(out inst);
            Assert.IsFalse(s.Ended);
            Assert.AreEqual(Stop1Start, s.Current.Start);
            Assert.AreEqual(Stop1Len, s.Current.Length);
            Assert.AreEqual("dbo.Table", inst.Text.Substring(s.Current.Start, s.Current.Length));
            Assert.AreEqual(Final, s.FinalCaret);
        }

        [Test]
        public void MoveNext_ToSecond_ThenEnds()
        {
            SqlSnippetInstance inst;
            var s = Start(out inst);
            var second = s.MoveNext();
            Assert.AreEqual(Stop2Start, second.Start);
            Assert.AreEqual("1 = 1", inst.Text.Substring(second.Start, second.Length));
            Assert.IsNull(s.MoveNext());
            Assert.IsTrue(s.Ended, "末尾停靠位后 Tab=会话结束（调用方落 FinalCaret）");
        }

        [Test]
        public void MovePrevious_ReturnsFirst_AndStaysAtFirst()
        {
            SqlSnippetInstance inst;
            var s = Start(out inst);
            s.MoveNext();
            var back = s.MovePrevious();
            Assert.AreEqual(Stop1Start, back.Start);
            Assert.AreEqual(Stop1Start, s.MovePrevious().Start, "已在首个：原地不结束");
            Assert.IsFalse(s.Ended);
        }

        [Test]
        public void ReplaceCurrentStop_ConsumesAndShiftsLater()
        {
            SqlSnippetInstance inst;
            var s = Start(out inst);
            string replaced = inst.Text.Substring(0, Stop1Start) + "dbo.Emp" + inst.Text.Substring(Stop1Start + Stop1Len);
            Assert.IsTrue(s.AcknowledgeEdit(replaced));
            Assert.IsNull(s.Current, "当前停靠位填值即消费");
            Assert.IsTrue(s.Stops[0].Consumed);
            Assert.AreEqual(22, s.Stops[0].Start);
            Assert.AreEqual(0, s.Stops[0].Length, "消费后折叠成零宽点");
            var next = s.MoveNext();
            Assert.IsNotNull(next);
            Assert.AreEqual(30, next.Start, "后续停靠位随删除位移");
            Assert.AreEqual("1 = 1", replaced.Substring(next.Start, next.Length));
        }

        [Test]
        public void EditNonCurrentStop_EndsSession()
        {
            SqlSnippetInstance inst;
            var s = Start(out inst);
            Assert.IsFalse(s.AcknowledgeEdit(inst.Text.Replace("1 = 1", "1 = 2")));
            Assert.IsTrue(s.Ended, "改到非当前停靠位=错位，直接结束");
        }

        [Test]
        public void InsertBeforeStops_ShiftsAllOffsets()
        {
            SqlSnippetInstance inst;
            var s = Start(out inst);
            Assert.IsTrue(s.AcknowledgeEdit("CONST " + inst.Text));
            Assert.AreEqual(Stop1Start + 6, s.Current.Start);
            Assert.AreEqual(Stop2Start + 6, s.Stops[1].Start);
            Assert.IsFalse(s.Ended);
        }

        [Test]
        public void InsertBetweenStops_ShiftsOnlyLater()
        {
            SqlSnippetInstance inst;
            var s = Start(out inst);
            string edited = inst.Text.Substring(0, 30) + "X" + inst.Text.Substring(30);
            Assert.IsTrue(s.AcknowledgeEdit(edited));
            Assert.AreEqual(Stop1Start, s.Stops[0].Start, "前面的停靠位不动");
            Assert.AreEqual(Stop2Start + 1, s.Stops[1].Start, "后面的停靠位顺移");
            Assert.IsFalse(s.Ended);
        }

        [Test]
        public void ConsumedStopsSkipped_ShiftTabStaysAtCurrent()
        {
            SqlSnippetInstance inst;
            var s = Start(out inst);
            string replaced = inst.Text.Substring(0, Stop1Start) + "X" + inst.Text.Substring(Stop1Start + Stop1Len);
            Assert.IsTrue(s.AcknowledgeEdit(replaced));
            var next = s.MoveNext();
            Assert.IsNotNull(next);
            Assert.AreEqual(1, s.Index);
            var back = s.MovePrevious();
            Assert.AreEqual(next.Start, back.Start, "前一个停靠位已消费：Shift+Tab 停在当前");
        }

        [Test]
        public void NoStops_StartsEnded()
        {
            var s = SqlSnippetSession.Start("SELECT 1", new List<SqlSnippetStop>(), 8);
            Assert.IsTrue(s.Ended);
            Assert.IsNull(s.Current);
            Assert.IsNull(s.MoveNext());
        }
    }
}

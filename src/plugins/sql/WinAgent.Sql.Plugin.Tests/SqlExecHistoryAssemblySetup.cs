using System;
using System.IO;
using NUnit.Framework;

namespace WinAgent.Sql.Plugin.Tests
{
    /// <summary>
    /// 装配级执行历史库隔离（2026-11-06，审核测试 P0）：TestMarkConnected + RunBatchAsync /
    /// CapturePlanAsync 真会走到结算埋点（SqlPaneStateTests 8 处、SqlMultiSessionTests、计划缝
    /// 测试全部在列）——不隔离则这些既有用例与新增单测把测试条目写进用户真实
    /// %AppData%\WinAgent\sqlpane\history.json。整装配一次性换到临时库，收尾还原。
    /// 个别需要干净库的用例在自身 SetUp/TearDown 再叠一层换库（还原到装配库）。
    /// </summary>
    [SetUpFixture]
    public class SqlExecHistoryAssemblySetup
    {
        private SqlHistoryStore _assemblyStore;
        private string _dir;

        [OneTimeSetUp]
        public void SwapStore()
        {
            _dir = Path.Combine(Path.GetTempPath(), "winagent-sqlhist-asm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _assemblyStore = SqlHistoryService.SetStoreForTests(
                new SqlHistoryStore(Path.Combine(_dir, "history.json")));
        }

        [OneTimeTearDown]
        public void RestoreStore()
        {
            SqlHistoryService.SetStoreForTests(_assemblyStore);
            try { Directory.Delete(_dir, true); } catch { }
        }
    }
}

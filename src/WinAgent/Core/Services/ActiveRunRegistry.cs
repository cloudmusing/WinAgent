using System.Collections.Generic;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 跨面板"运行中会话"登记表（会话删除守卫，2026-09-25；2026-10-05 起兼作侧栏状态环判据）。
    /// 背景：run 进行中后台仍在往该会话写消息/轨迹事件，此时删掉它 → 收尾写入落到已删 id
    /// ("幽灵续聊")。旧入口只守"当前面板的当前会话"，但会话管理窗列出全部工作簿的会话，
    /// 需要在删除前知道"全进程还有哪些会话在跑"——故用此共享登记表。
    /// 生命周期：MainWindow.StartTurn 登记、轮收尾 finally 注销（取消/异常路径同走）；
    /// 侧栏 MakeSessionRow / 删除守卫按 IsActive 判定，与当前选中会话（_convId）解耦；线程安全。
    /// </summary>
    public static class ActiveRunRegistry
    {
        private static readonly object _gate = new object();
        private static readonly HashSet<long> _active = new HashSet<long>();

        /// <summary>开始一个 run 时登记（<=0 忽略）。幂等。</summary>
        public static void Register(long conversationId)
        {
            if (conversationId <= 0) return;
            lock (_gate) _active.Add(conversationId);
        }

        /// <summary>run 收尾/面板销毁时注销。幂等。</summary>
        public static void Unregister(long conversationId)
        {
            if (conversationId <= 0) return;
            lock (_gate) _active.Remove(conversationId);
        }

        public static bool IsActive(long conversationId)
        {
            lock (_gate) return _active.Contains(conversationId);
        }

        /// <summary>当前全部运行中会话 id 快照（删除前二次复检用；返回副本，可安全遍历）。</summary>
        public static HashSet<long> Snapshot()
        {
            lock (_gate) return new HashSet<long>(_active);
        }

        /// <summary>清空（仅测试用）。</summary>
        internal static void Reset()
        {
            lock (_gate) _active.Clear();
        }
    }
}

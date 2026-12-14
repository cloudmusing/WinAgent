using System;

namespace WinAgent.UI.Terminal
{
    /// <summary>
    /// 终端会话抽象：ConPTY（Win10 1809+）与 Win7 回退控制台共用同一套宿主接线
    /// （TerminalPane 只认接口：写输入 / 收输出 / 跟随尺寸 / 退出通知）。
    /// </summary>
    public interface ITerminalSession : IDisposable
    {
        /// <summary>输出分片（已解码的字符串，含原始 ANSI 序列）。在后台线程触发，调用方需自行 marshal。</summary>
        event Action<string> Output;

        /// <summary>子进程退出（后台线程触发）。</summary>
        event Action Exited;

        /// <summary>启动失败原因（非空表示没跑起来）。</summary>
        string LastError { get; }

        /// <summary>会话是否在跑（子进程已退出/已释放则为 false）。</summary>
        bool IsRunning { get; }

        /// <summary>回退控制台会话（原生控制台 + 抓屏）；ConPTY 为 false。</summary>
        bool IsLegacyConsole { get; }

        bool Start(string commandLine, string cwd);

        void Write(string text);

        void Write(byte[] bytes);

        void Resize(int cols, int rows);
    }

    /// <summary>
    /// 额外的回看来源（仅回退控制台）：控制台缓冲区里「一轮输出 burst 内滚出视口、
    /// 从未在宿主屏面上显示过」的历史行，直接补进 VtScreen 回看。
    /// </summary>
    public interface ITerminalScrollbackSource
    {
        event Action<TermCell[]> ScrollbackLines;
    }
}

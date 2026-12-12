using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace WinAgent.UI.Terminal
{
    /// <summary>
    /// winpty 后端（winpty 0.4.3，MIT）：Win7~Win10 通用的成熟隐藏控制台方案，
    /// 替代自研 --pty-agent 抓屏代理。winpty-agent.exe 在隐藏控制台里跑 shell，
    /// 把控制台快照翻译成 UTF-8 + ANSI 序列，本类只负责三根管子 + 尺寸 RPC。
    /// 输出直接进现有 VtScreen（与 ConPTY 同一套渲染/选择/回看/主题）。
    /// </summary>
    public sealed class WinptySession : ITerminalSession
    {
        private const string Dll = "winpty.dll";

        [DllImport(Dll)] private static extern IntPtr winpty_config_new(ulong flags, out IntPtr err);
        [DllImport(Dll)] private static extern void winpty_config_set_initial_size(IntPtr cfg, int cols, int rows);
        [DllImport(Dll)] private static extern void winpty_config_set_agent_timeout(IntPtr cfg, uint timeoutMs);
        [DllImport(Dll)] private static extern void winpty_config_free(IntPtr cfg);
        [DllImport(Dll)] private static extern IntPtr winpty_open(IntPtr cfg, out IntPtr err);
        [DllImport(Dll)] private static extern IntPtr winpty_conin_name(IntPtr wp);
        [DllImport(Dll)] private static extern IntPtr winpty_conout_name(IntPtr wp);
        [DllImport(Dll, CharSet = CharSet.Unicode)]
        private static extern IntPtr winpty_spawn_config_new(ulong flags, string appname, string cmdline, string cwd, string env, out IntPtr err);
        [DllImport(Dll)] private static extern void winpty_spawn_config_free(IntPtr cfg);
        [DllImport(Dll)]
        private static extern bool winpty_spawn(IntPtr wp, IntPtr cfg, out IntPtr processHandle, out IntPtr threadHandle,
            out int createProcessError, out IntPtr err);
        [DllImport(Dll)] private static extern bool winpty_set_size(IntPtr wp, int cols, int rows, out IntPtr err);
        [DllImport(Dll)] private static extern void winpty_free(IntPtr wp);
        [DllImport(Dll)] private static extern uint winpty_error_code(IntPtr err);
        [DllImport(Dll)] private static extern IntPtr winpty_error_msg(IntPtr err);
        [DllImport(Dll)] private static extern void winpty_error_free(IntPtr err);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint ms);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint code);

        private const ulong SpawnAutoShutdown = 1;
        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint ShareReadWrite = 3;
        private const uint OpenExisting = 3;
        private const int AgentTimeoutMs = 5000;
        private static readonly IntPtr InvalidHandle = new IntPtr(-1);

        private readonly int _initialCols, _initialRows;
        private readonly object _lock = new object();
        private readonly object _writeLock = new object();

        private IntPtr _wp;
        private SafeFileHandle _conin, _conout;
        private FileStream _inStream, _outStream;
        private IntPtr _hProcess = IntPtr.Zero;
        private volatile bool _disposed;
        private int _exitedRaised;

        public event Action<string> Output;
        public event Action Exited;

        public string LastError { get; private set; }
        public bool IsRunning { get; private set; }
        public bool IsLegacyConsole { get { return true; } }

        /// <summary>winpty.dll 随宿主部署（Resources\winpty\x64 → 输出目录根）。</summary>
        public static bool IsAvailable
        {
            get
            {
                try
                {
                    string dir = AppDomain.CurrentDomain.BaseDirectory;
                    return File.Exists(Path.Combine(dir, "winpty.dll"))
                        && File.Exists(Path.Combine(dir, "winpty-agent.exe"));
                }
                catch { return false; }
            }
        }

        public WinptySession(int cols, int rows)
        {
            _initialCols = Math.Max(2, cols);
            _initialRows = Math.Max(2, rows);
        }

        public bool Start(string commandLine, string cwd)
        {
            if (IsRunning) return true;
            if (!IsAvailable)
            {
                LastError = "winpty 组件缺失（winpty.dll / winpty-agent.exe 未随程序部署）。";
                return false;
            }
            lock (_lock)
            {
                try
                {
                    IntPtr err;
                    IntPtr cfg = winpty_config_new(0, out err);
                    if (cfg == IntPtr.Zero)
                    {
                        LastError = "winpty 初始化失败：" + TakeError(err);
                        return false;
                    }
                    winpty_config_set_initial_size(cfg, _initialCols, _initialRows);
                    winpty_config_set_agent_timeout(cfg, AgentTimeoutMs);
                    _wp = winpty_open(cfg, out err);
                    winpty_config_free(cfg);
                    if (_wp == IntPtr.Zero)
                    {
                        LastError = "winpty 启动失败：" + TakeError(err);
                        return false;
                    }

                    string coninName = Marshal.PtrToStringUni(winpty_conin_name(_wp));
                    string conoutName = Marshal.PtrToStringUni(winpty_conout_name(_wp));
                    _conin = OpenPipe(coninName, GenericWrite);
                    _conout = OpenPipe(conoutName, GenericRead);
                    if (_conin == null || _conout == null)
                    {
                        LastError = "winpty 管道连接失败（" + new Win32Exception(Marshal.GetLastWin32Error()).Message + "）";
                        CleanupNative();
                        return false;
                    }

                    string spawnCwd = cwd;
                    try { if (string.IsNullOrEmpty(spawnCwd) || !Directory.Exists(spawnCwd)) spawnCwd = null; } catch { spawnCwd = null; }

                    IntPtr sc = winpty_spawn_config_new(SpawnAutoShutdown, null, commandLine ?? "", spawnCwd, null, out err);
                    if (sc == IntPtr.Zero)
                    {
                        LastError = "winpty 启动配置失败：" + TakeError(err);
                        CleanupNative();
                        return false;
                    }
                    IntPtr thread;
                    int createError;
                    bool ok = winpty_spawn(_wp, sc, out _hProcess, out thread, out createError, out err);
                    winpty_spawn_config_free(sc);
                    if (!ok)
                    {
                        LastError = "winpty 启动 shell 失败：" + TakeError(err)
                            + (createError != 0 ? "（CreateProcess 错误 " + createError + "）" : "");
                        CleanupNative();
                        return false;
                    }
                    if (thread != IntPtr.Zero) CloseHandle(thread);

                    _inStream = new FileStream(_conin, FileAccess.Write, 4096, false);
                    _outStream = new FileStream(_conout, FileAccess.Read, 16384, false);
                    IsRunning = true;

                    StartThread(ReadOutput, "Winpty-out");
                    StartThread(WaitExit, "Winpty-wait");
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = "winpty 启动异常：" + ex.Message;
                    CleanupNative();
                    return false;
                }
            }
        }

        private static void StartThread(ThreadStart body, string name)
        {
            new Thread(body) { IsBackground = true, Name = name }.Start();
        }

        private static SafeFileHandle OpenPipe(string name, uint access)
        {
            for (int i = 0; i < 50; i++)
            {
                IntPtr h = CreateFileW(name, access, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                if (h != InvalidHandle) return new SafeFileHandle(h, true);
                Thread.Sleep(20);
            }
            return null;
        }

        private static string TakeError(IntPtr err)
        {
            if (err == IntPtr.Zero) return "未知错误";
            try
            {
                string msg = Marshal.PtrToStringUni(winpty_error_msg(err));
                return "[" + winpty_error_code(err) + "] " + msg;
            }
            finally
            {
                winpty_error_free(err);
            }
        }

        // ── 输出（winpty 已是 UTF-8 + ANSI）──
        private void ReadOutput()
        {
            try
            {
                var bytes = new byte[16384];
                var chars = new char[16384];
                var decoder = Encoding.UTF8.GetDecoder();
                var stream = _outStream;
                while (!_disposed)
                {
                    int n = stream.Read(bytes, 0, bytes.Length);
                    if (n <= 0) break;
                    int nc = decoder.GetChars(bytes, 0, n, chars, 0);
                    if (nc > 0)
                    {
                        string text = new string(chars, 0, nc);
                        var h = Output;
                        if (h != null) { try { h(text); } catch { } }
                    }
                }
            }
            catch { }
            finally
            {
                IsRunning = false;
                RaiseExited();
            }
        }

        private void WaitExit()
        {
            try
            {
                IntPtr h = _hProcess;
                if (h != IntPtr.Zero) WaitForSingleObject(h, 0xFFFFFFFF);
            }
            catch { }

            // 先记退出码（UI 收到 Exited 时会读 LastError 显示原因）
            uint code = 0;
            try
            {
                IntPtr h = _hProcess;
                if (h != IntPtr.Zero && GetExitCodeProcess(h, out code) && code != 0)
                    LastError = "终端进程退出（代码 " + code + "）";
            }
            catch { }

            // 输出管由 AUTO_SHUTDOWN 在 shell 退出后关闭；万一代理没关，也兜底通知 UI
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!_disposed && Volatile.Read(ref _exitedRaised) == 0 && sw.ElapsedMilliseconds < 2000)
                Thread.Sleep(50);
            if (!_disposed) RaiseExited();
        }

        private void RaiseExited()
        {
            if (Interlocked.Exchange(ref _exitedRaised, 1) != 0) return;
            var h = Exited;
            if (h != null) { try { h(); } catch { } }
        }

        // ── 宿主 → shell ──
        public void Write(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Write(Encoding.UTF8.GetBytes(text));
        }

        public void Write(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return;
            var stream = _inStream;
            if (stream == null || _disposed) return;
            try
            {
                lock (_writeLock)
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }
            }
            catch { }
        }

        public void Resize(int cols, int rows)
        {
            cols = Math.Max(2, cols);
            rows = Math.Max(2, rows);
            lock (_lock)
            {
                if (_wp == IntPtr.Zero || _disposed) return;
                IntPtr err;
                winpty_set_size(_wp, cols, rows, out err);
                if (err != IntPtr.Zero) TakeError(err);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                // 先断输出读，避免 winpty_free 后读线程还挂在句柄上
                try { _outStream?.Dispose(); } catch { }
                try { _inStream?.Dispose(); } catch { }
                _outStream = null;
                _inStream = null;
                CleanupNative();
            }
            IsRunning = false;
        }

        private void CleanupNative()
        {
            try { _conout?.Dispose(); } catch { }
            try { _conin?.Dispose(); } catch { }
            _conout = null;
            _conin = null;
            if (_wp != IntPtr.Zero)
            {
                try { winpty_free(_wp); } catch { }
                _wp = IntPtr.Zero;
            }
            if (_hProcess != IntPtr.Zero)
            {
                try { CloseHandle(_hProcess); } catch { }
                _hProcess = IntPtr.Zero;
            }
        }
    }
}

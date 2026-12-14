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
    /// ConPTY 会话：CreatePseudoConsole + CreateProcessW(PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE)。
    /// 让 shell 认为自己运行在真实终端里 → 逐字符流式输出 + 原生 ANSI 序列 + PSReadLine 行编辑。
    /// 输出用增量 UTF-8 解码（跨分片的多字节序列不会乱码）。
    /// </summary>
    public sealed class ConPtySession : ITerminalSession
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int CreatePseudoConsole(COORD size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int ResizePseudoConsole(IntPtr hPC, COORD size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void ClosePseudoConsole(IntPtr hPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out SafeFileHandle hRead, out SafeFileHandle hWrite, IntPtr lpAttr, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(SafeFileHandle h, uint mask, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetStdHandle(int nStdHandle, IntPtr hHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int count, int flags, ref IntPtr lpSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute,
            IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string lpApplicationName, string lpCommandLine,
            IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags,
            IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetModuleHandleW(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true, BestFitMapping = false)]
        private static extern IntPtr GetProcAddress(IntPtr module, string procName);

        [StructLayout(LayoutKind.Sequential)]
        private struct COORD { public short X; public short Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct STARTUPINFOEX
        {
            public STARTUPINFO StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const int STD_INPUT_HANDLE = -10;
        private const int STD_OUTPUT_HANDLE = -11;
        private const int STD_ERROR_HANDLE = -12;
        private const uint HANDLE_FLAG_INHERIT = 0x00000001;
        private const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;

        private IntPtr _hPC = IntPtr.Zero;
        private IntPtr _hProcess = IntPtr.Zero;
        private SafeFileHandle _inWrite, _outRead;
        private FileStream _inStream;
        private Thread _readThread;
        private volatile bool _disposed;
        private readonly object _writeLock = new object();
        private static readonly object StdHandleGate = new object();
        private int _cols, _rows;
        private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();

        /// <summary>输出分片（已解码的字符串，含原始 ANSI 序列）。在后台线程触发，调用方需自行 marshal。</summary>
        public event Action<string> Output;

        /// <summary>子进程退出（后台线程触发）。</summary>
        public event Action Exited;

        /// <summary>启动失败原因（非空表示没跑起来）。</summary>
        public string LastError { get; private set; }

        public bool IsRunning { get; private set; }

        /// <summary>本会话走 ConPTY（回退控制台会话为 true，本类恒 false）。</summary>
        public bool IsLegacyConsole { get { return false; } }

        /// <summary>当前平台是否提供 ConPTY（Win10 1809 / build 17763+）。
        /// 注意：不能用 Environment.OSVersion——无 Win10 supportedOS manifest 的进程会被
        /// GetVersionEx 垫片谎报为 6.2（Win8）。改为直接探测 kernel32 导出表（17763+ 才有）。</summary>
        public static bool IsSupported
        {
            get
            {
                try
                {
                    var k = GetModuleHandleW("kernel32.dll");
                    if (k == IntPtr.Zero) return false;
                    return GetProcAddress(k, "CreatePseudoConsole") != IntPtr.Zero
                        && GetProcAddress(k, "ResizePseudoConsole") != IntPtr.Zero
                        && GetProcAddress(k, "ClosePseudoConsole") != IntPtr.Zero;
                }
                catch { return false; }
            }
        }

        public ConPtySession(int cols, int rows)
        {
            _cols = Math.Max(1, cols);
            _rows = Math.Max(1, rows);
        }

        public bool Start(string commandLine, string cwd)
        {
            try
            {
                if (!IsSupported)
                {
                    LastError = "当前系统不支持 ConPTY（需 Windows 10 1809 / build 17763 及以上）。";
                    return false;
                }

                SafeFileHandle inRead, outWrite;
                if (!CreatePipe(out inRead, out _inWrite, IntPtr.Zero, 0)) { LastError = "CreatePipe(in) 失败 " + Marshal.GetLastWin32Error(); return false; }
                if (!CreatePipe(out _outRead, out outWrite, IntPtr.Zero, 0)) { LastError = "CreatePipe(out) 失败 " + Marshal.GetLastWin32Error(); return false; }
                SetHandleInformation(_inWrite, HANDLE_FLAG_INHERIT, 0);
                SetHandleInformation(_outRead, HANDLE_FLAG_INHERIT, 0);

                int hr = CreatePseudoConsole(new COORD { X = (short)_cols, Y = (short)_rows }, inRead, outWrite, 0, out _hPC);
                if (hr != 0) { LastError = "CreatePseudoConsole 失败 0x" + hr.ToString("X8"); return false; }

                IntPtr attrSize = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);
                IntPtr attrList = Marshal.AllocHGlobal(attrSize);
                try
                {
                    if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref attrSize))
                    { LastError = "InitializeProcThreadAttributeList 失败 " + Marshal.GetLastWin32Error(); return false; }
                    if (!UpdateProcThreadAttribute(attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
                            _hPC, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                    { LastError = "UpdateProcThreadAttribute 失败 " + Marshal.GetLastWin32Error(); return false; }

                    var si = new STARTUPINFOEX();
                    si.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                    si.lpAttributeList = attrList;

                    PROCESS_INFORMATION pi;
                    bool created = false;
                    lock (StdHandleGate)
                    {
                        // 修复(2026-10-19)：CreateProcess 前清空父进程 std 句柄，否则子 shell 输出会泄漏到宿主控制台而非 ConPTY 管道
                        IntPtr so = GetStdHandle(STD_OUTPUT_HANDLE);
                        IntPtr se = GetStdHandle(STD_ERROR_HANDLE);
                        IntPtr sih = GetStdHandle(STD_INPUT_HANDLE);
                        try
                        {
                            SetStdHandle(STD_INPUT_HANDLE, IntPtr.Zero);
                            SetStdHandle(STD_OUTPUT_HANDLE, IntPtr.Zero);
                            SetStdHandle(STD_ERROR_HANDLE, IntPtr.Zero);
                            created = CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                                EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                                IntPtr.Zero, cwd, ref si, out pi);
                        }
                        finally
                        {
                            SetStdHandle(STD_INPUT_HANDLE, sih);
                            SetStdHandle(STD_OUTPUT_HANDLE, so);
                            SetStdHandle(STD_ERROR_HANDLE, se);
                        }
                    }
                    if (!created)
                    {
                        LastError = "CreateProcess 失败 " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                        return false;
                    }
                    _hProcess = pi.hProcess;
                    CloseHandle(pi.hThread);
                }
                finally
                {
                    DeleteProcThreadAttributeList(attrList);
                    Marshal.FreeHGlobal(attrList);
                }

                inRead.Dispose();
                outWrite.Dispose();

                _inStream = new FileStream(_inWrite, FileAccess.Write, 4096, false);
                IsRunning = true;

                _readThread = new Thread(ReadLoop) { IsBackground = true, Name = "ConPTY-read" };
                _readThread.Start();

                var waitThread = new Thread(() =>
                {
                    try { WaitForSingleObject(_hProcess, 0xFFFFFFFF); } catch { }
                    IsRunning = false;
                    var h = Exited;
                    if (h != null) { try { h(); } catch { } }
                }) { IsBackground = true, Name = "ConPTY-wait" };
                waitThread.Start();
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        private void ReadLoop()
        {
            var buf = new byte[8192];
            var chars = new char[16384];
            try
            {
                using (var stream = new FileStream(_outRead, FileAccess.Read, 8192, false))
                {
                    while (!_disposed)
                    {
                        int n = stream.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        int cc = _decoder.GetChars(buf, 0, n, chars, 0, false);
                        if (cc > 0)
                        {
                            var s = new string(chars, 0, cc);
                            var h = Output;
                            if (h != null) { try { h(s); } catch { } }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                IsRunning = false;
                var h = Exited;
                if (h != null) { try { h(); } catch { } }
            }
        }

        public void Write(string text)
        {
            if (!IsRunning || _inStream == null || string.IsNullOrEmpty(text)) return;
            Write(Encoding.UTF8.GetBytes(text));
        }

        public void Write(byte[] bytes)
        {
            if (_inStream == null || bytes == null || bytes.Length == 0) return;
            try
            {
                lock (_writeLock)
                {
                    _inStream.Write(bytes, 0, bytes.Length);
                    _inStream.Flush();
                }
            }
            catch { }
        }

        public void Resize(int cols, int rows)
        {
            cols = Math.Max(1, cols);
            rows = Math.Max(1, rows);
            if (cols == _cols && rows == _rows) return;
            _cols = cols; _rows = rows;
            if (_hPC != IntPtr.Zero)
            {
                try { ResizePseudoConsole(_hPC, new COORD { X = (short)cols, Y = (short)rows }); } catch { }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 顺序很重要：先关 ConPTY（子进程读到 EOF 会自行退出），给它一点时间优雅收尾，
            // 再兜底 TerminateProcess——直接杀会让 PowerShell 的 break handler 抛 NRE 噪声。
            try { if (_hPC != IntPtr.Zero) ClosePseudoConsole(_hPC); } catch { }
            _hPC = IntPtr.Zero;
            try { _inStream?.Dispose(); } catch { }
            try
            {
                if (_hProcess != IntPtr.Zero && WaitForSingleObject(_hProcess, 1500) != 0)
                    TerminateProcess(_hProcess, 0);
            }
            catch { }
            try { _outRead?.Dispose(); } catch { }
            try { _inWrite?.Dispose(); } catch { }
            try { if (_hProcess != IntPtr.Zero) CloseHandle(_hProcess); } catch { }
            _hProcess = IntPtr.Zero;
            IsRunning = false;
        }
    }
}

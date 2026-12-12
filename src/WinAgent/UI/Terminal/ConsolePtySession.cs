using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace WinAgent.UI.Terminal
{
    /// <summary>
    /// Win7 回退终端会话（2026-11-05）：宿主起 WinAgent.exe --pty-agent（独立隐藏控制台），
    /// 三条匿名管道跑协议——stdin 收输入/尺寸事件，stdout 收控制台快照帧，stderr 收错误。
    /// 帧交给 ConsolePtyRenderer 转成 VT 流，再进 VtScreen，与 ConPTY 走同一套渲染/选择/回看。
    /// </summary>
    public sealed class ConsolePtySession : ITerminalSession, ITerminalScrollbackSource
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out SafeFileHandle hRead, out SafeFileHandle hWrite, ref SECURITY_ATTRIBUTES attrs, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(SafeFileHandle h, uint mask, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
            IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr h, uint ms);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr h, uint code);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr h, out uint code);

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            public int bInheritHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string reserved, desktop, title;
            public int x, y, xs, ys, xc, yc, fill, flags;
            public short show, cbReserved2;
            public IntPtr reserved2, stdIn, stdOut, stdErr;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION { public IntPtr Process, Thread; public int Pid, Tid; }

        private const uint HANDLE_FLAG_INHERIT = 0x00000001;
        private const uint CREATE_NEW_CONSOLE = 0x00000010;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const int STARTF_USESHOWWINDOW = 0x00000001;
        private const int STARTF_USESTDHANDLES = 0x00000100;
        private const short SW_HIDE = 0;
        private const int PIPE_SIZE = 65536;
        private const int HEADER_SIZE = 37;
        private const byte MSG_FRAME = 1;
        private const byte MSG_INPUT = 1;
        private const byte MSG_RESIZE = 2;

        private readonly int _initialCols, _initialRows;
        private readonly ConsolePtyRenderer _renderer = new ConsolePtyRenderer();
        private readonly object _writeLock = new object();
        private readonly object _stderrLock = new object();
        private readonly StringBuilder _stderr = new StringBuilder();

        private SafeFileHandle _inWrite, _outRead, _errRead;
        private FileStream _inStream, _outStream, _errStream;
        private IntPtr _hProcess = IntPtr.Zero;
        private volatile bool _disposed;
        private int _cols, _rows;
        private int _frameCount;
        private uint _exitCode;

        public event Action<string> Output;
        public event Action Exited;
        public event Action<TermCell[]> ScrollbackLines;

        public string LastError { get; private set; }
        public bool IsRunning { get; private set; }
        public bool IsLegacyConsole { get { return true; } }

        public ConsolePtySession(int cols, int rows)
        {
            _initialCols = Math.Max(2, cols);
            _initialRows = Math.Max(2, rows);
            _cols = _initialCols;
            _rows = _initialRows;
        }

        public bool Start(string commandLine, string cwd)
        {
            if (IsRunning) return true;
            try
            {
                string exe = AgentExePath();
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                {
                    LastError = "找不到终端代理程序 WinAgent.exe（回退终端无法启动）。";
                    return false;
                }

                SafeFileHandle inRead, inWrite, outRead, outWrite, errRead, errWrite;
                if (!CreateInheritablePipe(out inRead, out inWrite) ||
                    !CreateInheritablePipe(out outRead, out outWrite) ||
                    !CreateInheritablePipe(out errRead, out errWrite))
                {
                    LastError = "创建终端管道失败 " + Marshal.GetLastWin32Error();
                    return false;
                }
                SetHandleInformation(inWrite, HANDLE_FLAG_INHERIT, 0);
                SetHandleInformation(outRead, HANDLE_FLAG_INHERIT, 0);
                SetHandleInformation(errRead, HANDLE_FLAG_INHERIT, 0);

                string agentCwd = cwd;
                try { if (string.IsNullOrEmpty(agentCwd) || !Directory.Exists(agentCwd)) agentCwd = null; } catch { agentCwd = null; }

                var si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                si.flags = STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW;
                si.show = SW_HIDE;
                si.stdIn = inRead.DangerousGetHandle();
                si.stdOut = outWrite.DangerousGetHandle();
                si.stdErr = errWrite.DangerousGetHandle();

                string cmd = "\"" + exe + "\" --pty-agent " + _initialCols + " " + _initialRows
                    + " " + B64(agentCwd) + " " + B64(commandLine ?? "");

                PROCESS_INFORMATION pi;
                // STARTF_USESHOWWINDOW+SW_HIDE：隐藏控制台从创建起就不可见（Win7 也能用）
                bool ok = CreateProcessW(exe, cmd, IntPtr.Zero, IntPtr.Zero, true,
                    CREATE_NEW_CONSOLE | CREATE_UNICODE_ENVIRONMENT, IntPtr.Zero, agentCwd, ref si, out pi);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    inRead.Dispose(); inWrite.Dispose();
                    outRead.Dispose(); outWrite.Dispose();
                    errRead.Dispose(); errWrite.Dispose();
                    LastError = "启动终端代理失败：" + new Win32Exception(err).Message;
                    return false;
                }
                _hProcess = pi.Process;
                CloseHandle(pi.Thread);

                // 父进程只留自己那一端
                inRead.Dispose();
                outWrite.Dispose();
                errWrite.Dispose();

                _inWrite = inWrite;
                _outRead = outRead;
                _errRead = errRead;
                _inStream = new FileStream(inWrite, FileAccess.Write, 4096, false);
                _outStream = new FileStream(outRead, FileAccess.Read, 16384, false);
                _errStream = new FileStream(errRead, FileAccess.Read, 1024, false);
                IsRunning = true;

                StartThread(ReadFrames, "ConsolePty-frames");
                StartThread(ReadStderr, "ConsolePty-err");
                StartThread(WaitExit, "ConsolePty-wait");
                return true;
            }
            catch (Exception ex)
            {
                LastError = "回退终端启动异常：" + ex.Message;
                return false;
            }
        }

        private static void StartThread(ThreadStart body, string name)
        {
            new Thread(body) { IsBackground = true, Name = name }.Start();
        }

        private static bool CreateInheritablePipe(out SafeFileHandle read, out SafeFileHandle write)
        {
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)),
                bInheritHandle = 1,
            };
            return CreatePipe(out read, out write, ref sa, PIPE_SIZE);
        }

        private static string B64(string s)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? ""));
        }

        /// <summary>代理程序（就是本 exe）：优先取同目录 WinAgent.exe（测试宿主里 MainModule 不是它）。</summary>
        private static string AgentExePath()
        {
            try
            {
                string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WinAgent.exe");
                if (File.Exists(local)) return local;
            }
            catch { }
            try
            {
                var m = Process.GetCurrentProcess().MainModule;
                if (m != null && !string.IsNullOrEmpty(m.FileName)) return m.FileName;
            }
            catch { }
            try
            {
                var asm = Assembly.GetEntryAssembly();
                if (asm != null && !string.IsNullOrEmpty(asm.Location)) return asm.Location;
            }
            catch { }
            return null;
        }

        // ── 帧协议 ──
        private void ReadFrames()
        {
            var header = new byte[HEADER_SIZE];
            try
            {
                while (!_disposed)
                {
                    if (!ReadExact(header, HEADER_SIZE)) break;
                    if (header[0] != MSG_FRAME) break;

                    int p = 1;
                    int cols = ReadI32(header, ref p);
                    int rows = ReadI32(header, ref p);
                    int cx = ReadI32(header, ref p);
                    int cy = ReadI32(header, ref p);
                    int visible = ReadI32(header, ref p);
                    int reset = ReadI32(header, ref p);
                    int defaultAttr = ReadI32(header, ref p);
                    int delta = ReadI32(header, ref p);
                    int extraCount = ReadI32(header, ref p);
                    if (cols <= 0 || rows <= 0 || cols > 1000 || rows > 500 || extraCount < 0 || extraCount > 400)
                        break;

                    List<ConsoleCell[]> extras = null;
                    if (extraCount > 0)
                    {
                        extras = new List<ConsoleCell[]>(extraCount);
                        var lenBuf = new byte[4];
                        for (int i = 0; i < extraCount; i++)
                        {
                            if (!ReadExact(lenBuf, 4)) return;
                            int len = BitConverter.ToInt32(lenBuf, 0);
                            if (len <= 0 || len > 1000) return;
                            var raw = new byte[len * 4];
                            if (!ReadExact(raw, raw.Length)) return;
                            extras.Add(ToCells(raw, len));
                        }
                    }

                    var cellBytes = new byte[cols * rows * 4];
                    if (!ReadExact(cellBytes, cellBytes.Length)) break;

                    var frame = new ConsoleFrame
                    {
                        Cols = cols,
                        Rows = rows,
                        Cells = ToCells(cellBytes, cols * rows),
                        CursorX = cx,
                        CursorY = cy,
                        CursorVisible = visible != 0,
                        Reset = (ConsoleFrameReset)reset,
                        DefaultAttr = (ushort)(defaultAttr & 0xFFFF),
                        ScrollDelta = delta,
                        ExtraHistory = extras,
                    };
                    Interlocked.Increment(ref _frameCount);

                    ConsoleRenderResult res;
                    try { res = _renderer.Render(frame, _rows); }
                    catch { continue; }

                    if (!string.IsNullOrEmpty(res.Vt))
                    {
                        var h = Output;
                        if (h != null) { try { h(res.Vt); } catch { } }
                    }
                    if (res.History != null && res.History.Count > 0)
                    {
                        var h = ScrollbackLines;
                        if (h != null)
                        {
                            foreach (var line in res.History) { try { h(line); } catch { } }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                IsRunning = false;
            }
        }

        private static ConsoleCell[] ToCells(byte[] raw, int count)
        {
            var cells = new ConsoleCell[count];
            for (int i = 0; i < count; i++)
            {
                int o = i * 4;
                cells[i].Ch = (ushort)(raw[o] | (raw[o + 1] << 8));
                cells[i].Attr = (ushort)(raw[o + 2] | (raw[o + 3] << 8));
            }
            return cells;
        }

        private static int ReadI32(byte[] b, ref int p)
        {
            int v = b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24);
            p += 4;
            return v;
        }

        private bool ReadExact(byte[] buf, int count)
        {
            var stream = _outStream;
            if (stream == null) return false;
            int off = 0;
            while (off < count)
            {
                int n = stream.Read(buf, off, count - off);
                if (n <= 0) return false;
                off += n;
            }
            return true;
        }

        private void ReadStderr()
        {
            try
            {
                var buf = new byte[512];
                while (true)
                {
                    int n = _errStream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    lock (_stderrLock)
                    {
                        if (_stderr.Length < 8192) _stderr.Append(Encoding.UTF8.GetString(buf, 0, n));
                    }
                }
            }
            catch { }
        }

        private void WaitExit()
        {
            uint code = 0;
            try
            {
                WaitForSingleObject(_hProcess, 0xFFFFFFFF);
                GetExitCodeProcess(_hProcess, out code);
            }
            catch { }
            _exitCode = code;

            // 连一帧都没发出来就退出：把代理 stderr 当启动错误抛给 UI（比如 AllocConsole 失败）
            if (Volatile.Read(ref _frameCount) == 0)
            {
                string err = null;
                lock (_stderrLock)
                {
                    if (_stderr.Length > 0) err = _stderr.ToString().Trim();
                }
                if (!string.IsNullOrEmpty(err)) LastError = err;
                else if (code != 0) LastError = "终端代理退出（代码 " + code + "）";
            }

            IsRunning = false;
            var h = Exited;
            if (h != null) { try { h(); } catch { } }
        }

        // ── 宿主 → 代理 ──
        public void Write(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Write(Encoding.UTF8.GetBytes(text));
        }

        public void Write(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return;
            Send(MSG_INPUT, bytes, bytes.Length);
        }

        public void Resize(int cols, int rows)
        {
            cols = Math.Max(2, cols);
            rows = Math.Max(2, rows);
            _cols = cols;
            _rows = rows;
            var payload = new byte[8];
            PutI32(payload, 0, cols);
            PutI32(payload, 4, rows);
            Send(MSG_RESIZE, payload, payload.Length);
        }

        private void Send(byte type, byte[] payload, int length)
        {
            var stream = _inStream;
            if (stream == null || _disposed) return;
            var packet = new byte[5 + length];
            packet[0] = type;
            PutI32(packet, 1, length);
            if (length > 0) Buffer.BlockCopy(payload, 0, packet, 5, length);
            try
            {
                lock (_writeLock)
                {
                    stream.Write(packet, 0, packet.Length);
                    stream.Flush();
                }
            }
            catch { }
        }

        private static void PutI32(byte[] b, int p, int v)
        {
            b[p] = (byte)v; b[p + 1] = (byte)(v >> 8); b[p + 2] = (byte)(v >> 16); b[p + 3] = (byte)(v >> 24);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 先关 stdin：代理读到 EOF 会自己收掉 shell；随后超时兜底强杀
            try { _inStream?.Dispose(); } catch { }
            _inStream = null;
            try
            {
                if (_hProcess != IntPtr.Zero && WaitForSingleObject(_hProcess, 1500) != 0)
                    TerminateProcess(_hProcess, 0);
            }
            catch { }
            try { _outStream?.Dispose(); } catch { }
            try { _errStream?.Dispose(); } catch { }
            try { _inWrite?.Dispose(); } catch { }
            try { _outRead?.Dispose(); } catch { }
            try { _errRead?.Dispose(); } catch { }
            try { if (_hProcess != IntPtr.Zero) CloseHandle(_hProcess); } catch { }
            _hProcess = IntPtr.Zero;
            IsRunning = false;
        }
    }
}

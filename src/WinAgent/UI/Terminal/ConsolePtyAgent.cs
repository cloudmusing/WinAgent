using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WinAgent.UI.Terminal
{
    /// <summary>
    /// Win7 回退伪终端代理（宿主 exe --pty-agent，每个终端一个进程/一个隐藏控制台）：
    ///   隐藏控制台 + 正常启动 shell（cmd/PowerShell 都以为自己在真实终端里）
    ///   → 轮询 CONOUT$ 抓屏（CHAR_INFO）→ 差分帧写 stdout 管道（含滚出视口的历史行）
    ///   → stdin 管道收宿主按键（VT 序列）→ 翻译成 KEY_EVENT 注入 CONIN$。
    /// 与 ConPTY 的输出协议（文本 + ANSI）在宿主侧统一进 VtScreen。
    /// </summary>
    internal sealed class ConsolePtyAgent
    {
        // ── Win32 ──
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AllocConsole();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FreeConsole();
        [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int n);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetStdHandle(int n, IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetConsoleScreenBufferInfo(IntPtr h, out CONSOLE_SCREEN_BUFFER_INFO info);
        [DllImport("kernel32.dll")] private static extern COORD GetLargestConsoleWindowSize(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetConsoleCursorInfo(IntPtr h, out CONSOLE_CURSOR_INFO info);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ReadConsoleOutputW(IntPtr h, [Out] CHAR_INFO[] buf, COORD size, COORD coord, ref SMALL_RECT region);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteConsoleInputW(IntPtr h, INPUT_RECORD[] recs, uint len, out uint written);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleScreenBufferSize(IntPtr h, COORD size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleWindowInfo(IntPtr h, bool absolute, ref SMALL_RECT rect);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessW(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr p, uint code);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadFile(IntPtr h, IntPtr buf, int n, out int read, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteFile(IntPtr h, IntPtr buf, int n, out int written, IntPtr ov);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScanW(char ch);
        [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint mapType);

        [StructLayout(LayoutKind.Sequential)] private struct COORD { public short X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct SMALL_RECT { public short Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct CONSOLE_SCREEN_BUFFER_INFO
        {
            public COORD Size;
            public COORD Cursor;
            public ushort Attr;
            public SMALL_RECT Window;
            public COORD Max;
        }
        [StructLayout(LayoutKind.Sequential)] private struct CONSOLE_CURSOR_INFO { public int Size; public int Visible; }
        [StructLayout(LayoutKind.Sequential)] private struct CHAR_INFO { public ushort Ch; public ushort Attr; }

        // Ch 必须按 UTF-16 双字节/Unicode 布局（否则中文输入触发 0x8007007A data area too small）
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct KEY_EVENT_RECORD
        {
            public int Down;
            public ushort Repeat;
            public ushort Vk;
            public ushort Scan;
            public ushort Ch;
            public uint Ctrl;
        }
        [StructLayout(LayoutKind.Explicit)]
        private struct INPUT_RECORD
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(4)] public KEY_EVENT_RECORD Key;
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

        private const int STD_INPUT = -10, STD_OUTPUT = -11, STD_ERROR = -12;
        private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
        private const uint OPEN_EXISTING = 3;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const int STARTF_USESHOWWINDOW = 0x00000001;
        private const int STARTF_USESTDHANDLES = 0x00000100;
        private const short SW_HIDE = 0;
        private const int BUFFER_ROWS = 1000;
        private const int MAX_EXTRA_ROWS = 400;
        private const int POLL_MS = 30;

        private const ushort VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B;
        private const ushort VK_SPACE = 0x20, VK_PRIOR = 0x21, VK_NEXT = 0x22, VK_END = 0x23, VK_HOME = 0x24;
        private const ushort VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28;
        private const ushort VK_INSERT = 0x2D, VK_DELETE = 0x2E, VK_PACKET = 0xE7;
        private const uint LEFT_CTRL = 0x0008, SHIFT = 0x0010;

        private readonly int _cols, _rows;
        private readonly string _cwd, _commandLine;
        private IntPtr _stdin, _stdout, _stderr;
        private IntPtr _hIn, _hOut, _hProcess;
        private IntPtr _hThread;

        private CHAR_INFO[] _cells;
        private CHAR_INFO[] _lastCells;
        private int _winCols, _winRows, _winTop = -1;
        private int _lastCursorX = -1, _lastCursorY = -1;
        private bool _lastVisible;
        private ushort _baseAttr;
        private bool _haveBase;
        private bool _haveLast;
        private volatile bool _shutdown;
        private volatile int _pendingCols, _pendingRows;
        private ConsoleFrameReset _forceReset = ConsoleFrameReset.None;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);

        private ConsolePtyAgent(int cols, int rows, string cwd, string commandLine)
        {
            _cols = Math.Max(2, cols);
            _rows = Math.Max(2, rows);
            _cwd = cwd;
            _commandLine = commandLine;
        }

        public static int Run(string[] args)
        {
            // 宿主传：WinAgent.exe --pty-agent <cols> <rows> <cwdB64> <cmdB64>
            if (args == null || args.Length < 5)
            {
                Console.Error.WriteLine("usage: --pty-agent <cols> <rows> <cwdB64> <cmdB64>");
                return 2;
            }
            try
            {
                int cols, rows;
                if (!int.TryParse(args[1], out cols) || !int.TryParse(args[2], out rows)) return 2;
                string cwd = Encoding.UTF8.GetString(Convert.FromBase64String(args[3]));
                string cmd = Encoding.UTF8.GetString(Convert.FromBase64String(args[4]));
                var agent = new ConsolePtyAgent(cols, rows, cwd, cmd);
                return agent.RunCore();
            }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine("ERR " + ex.Message); } catch { }
                return 3;
            }
        }

        private int RunCore()
        {
            _stdin = GetStdHandle(STD_INPUT);
            _stdout = GetStdHandle(STD_OUTPUT);
            _stderr = GetStdHandle(STD_ERROR);
            if (_stdin == IntPtr.Zero || _stdout == IntPtr.Zero) return 2;

            var inputThread = new Thread(InputLoop) { IsBackground = true, Name = "pty-agent-in" };
            inputThread.Start();

            if (!InitConsole()) return 3;
            if (!StartShell()) return 4;

            try
            {
                while (!_shutdown)
                {
                    int pc = _pendingCols, pr = _pendingRows;
                    if (pc > 0 && pr > 0)
                    {
                        _pendingCols = 0; _pendingRows = 0;
                        ResizeConsole(pc, pr);
                    }
                    Poll();

                    if (_hProcess != IntPtr.Zero && WaitForSingleObject(_hProcess, 0) == 0)
                    {
                        Thread.Sleep(80);
                        Poll();
                        break;
                    }
                    _wake.WaitOne(POLL_MS);
                }
            }
            catch (Exception ex)
            {
                SendError(ex.Message);
            }
            finally
            {
                Cleanup();
            }
            return 0;
        }

        // ── 控制台 ──
        private bool InitConsole()
        {
            IntPtr hwnd = GetConsoleWindow();
            if (hwnd == IntPtr.Zero)
            {
                FreeConsole();
                if (!AllocConsole()) { SendError("AllocConsole 失败 " + Marshal.GetLastWin32Error()); return false; }
                hwnd = GetConsoleWindow();
            }
            if (hwnd != IntPtr.Zero) ShowWindow(hwnd, SW_HIDE);
            SetConsoleCtrlHandler(IntPtr.Zero, true);   // 宿主的 Ctrl+C 由 shell 处理，代理自己不退出

            _hOut = OpenConsole("CONOUT$");
            _hIn = OpenConsole("CONIN$");
            if (_hOut == IntPtr.Zero || _hIn == IntPtr.Zero)
            {
                SendError("打开隐藏控制台句柄失败 " + Marshal.GetLastWin32Error());
                return false;
            }
            SetStdHandle(STD_INPUT, _hIn);
            SetStdHandle(STD_OUTPUT, _hOut);
            SetStdHandle(STD_ERROR, _hOut);

            // 初始尺寸：窗口缩到 1x1 → 设缓冲区（宽=面板宽，高=1000 行历史）→ 设窗口
            SetWindow(0, 0, 1, 1);
            int bufH = Math.Max(BUFFER_ROWS, _rows + 200);
            if (!SetConsoleScreenBufferSize(_hOut, new COORD { X = (short)_cols, Y = (short)bufH }))
            {
                bufH = Math.Max(_rows + 50, 300);
                SetConsoleScreenBufferSize(_hOut, new COORD { X = (short)_cols, Y = (short)bufH });
            }
            int rows = _rows;
            if (!SetWindow(0, 0, _cols, rows))
            {
                // Win7 的控制台窗口尺寸受屏幕分辨率钳制（GetLargestConsoleWindowSize），
                // 钳不进去就按系统上限退让——面板比上限大时，下缘留白由宿主渲染器补齐。
                COORD max = GetLargestConsoleWindowSize(_hOut);
                int cols = max.X > 0 ? Math.Min(_cols, max.X) : _cols;
                rows = max.Y > 0 ? Math.Min(rows, max.Y) : rows;
                if (!SetWindow(0, 0, cols, rows))
                {
                    while (rows > 2 && !SetWindow(0, 0, cols, rows)) rows--;
                    while (cols > 2 && !SetWindow(0, 0, cols, rows)) cols--;
                }
            }

            CONSOLE_SCREEN_BUFFER_INFO info;
            if (!GetConsoleScreenBufferInfo(_hOut, out info)) { SendError("GetConsoleScreenBufferInfo 失败 " + Marshal.GetLastWin32Error()); return false; }
            _winCols = Math.Max(1, info.Window.Right - info.Window.Left + 1);
            _winRows = Math.Max(1, info.Window.Bottom - info.Window.Top + 1);
            _winTop = info.Window.Top;
            _cells = new CHAR_INFO[_winCols * _winRows];
            return true;
        }

        private static IntPtr OpenConsole(string name)
        {
            return CreateFileW(name, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }

        private bool SetWindow(int left, int top, int cols, int rows)
        {
            var r = new SMALL_RECT
            {
                Left = (short)left,
                Top = (short)top,
                Right = (short)(left + cols - 1),
                Bottom = (short)(top + rows - 1),
            };
            return SetConsoleWindowInfo(_hOut, true, ref r);
        }

        private bool StartShell()
        {
            var si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            si.flags = STARTF_USESHOWWINDOW;
            si.show = SW_HIDE;
            PROCESS_INFORMATION pi;
            string cwd = _cwd;
            try { if (string.IsNullOrEmpty(cwd) || !System.IO.Directory.Exists(cwd)) cwd = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
            catch { cwd = null; }

            if (!CreateProcessW(null, _commandLine, IntPtr.Zero, IntPtr.Zero, false,
                    CREATE_UNICODE_ENVIRONMENT, IntPtr.Zero, cwd, ref si, out pi))
            {
                SendError("CreateProcess 失败 " + new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
                return false;
            }
            _hProcess = pi.Process;
            _hThread = pi.Thread;
            return true;
        }

        private void Cleanup()
        {
            _shutdown = true;
            try { if (_hProcess != IntPtr.Zero && WaitForSingleObject(_hProcess, 0) != 0) TerminateProcess(_hProcess, 0); } catch { }
            try { if (_hThread != IntPtr.Zero) CloseHandle(_hThread); } catch { }
            try { if (_hProcess != IntPtr.Zero) CloseHandle(_hProcess); } catch { }
            try { if (_hOut != IntPtr.Zero) CloseHandle(_hOut); } catch { }
            try { if (_hIn != IntPtr.Zero) CloseHandle(_hIn); } catch { }
            try { _wake.Dispose(); } catch { }
        }

        /// <summary>面板尺寸变化：保持光标可见，先缩窗→改缓冲区→再设窗口（宽变大时必须先扩缓冲）。</summary>
        private void ResizeConsole(int reqCols, int reqRows)
        {
            reqCols = Math.Max(2, reqCols);
            reqRows = Math.Max(2, reqRows);
            CONSOLE_SCREEN_BUFFER_INFO info;
            if (!GetConsoleScreenBufferInfo(_hOut, out info)) return;

            int bufW = info.Size.X, bufH = info.Size.Y;
            int curTop = info.Window.Top;
            int curH = info.Window.Bottom - info.Window.Top + 1;
            int curY = info.Cursor.Y;

            int newCols = reqCols;
            int newRows = reqRows;
            // 目标窗口顶：优先保持底边（提示符不跳），并保证光标在窗口内
            int top = curTop + Math.Max(0, curH - newRows);
            if (curY < top) top = curY;
            if (curY > top + newRows - 1) top = curY - newRows + 1;
            if (top < 0) top = 0;

            SetWindow(0, 0, 1, 1);
            int newBufH = Math.Max(bufH, Math.Max(BUFFER_ROWS, newRows + 200));
            if (newCols != bufW || newBufH != bufH)
            {
                if (!SetConsoleScreenBufferSize(_hOut, new COORD { X = (short)newCols, Y = (short)newBufH }))
                {
                    // 失败时退回当前缓冲能容纳的窗口尺寸
                    newCols = Math.Min(newCols, bufW);
                    newRows = Math.Min(newRows, bufH);
                    newBufH = bufH;
                    SetConsoleScreenBufferSize(_hOut, new COORD { X = (short)newCols, Y = (short)newBufH });
                }
            }
            if (top > newBufH - newRows) top = Math.Max(0, newBufH - newRows);
            bool ok = SetWindow(0, top, newCols, newRows);
            if (!ok)
            {
                COORD max = GetLargestConsoleWindowSize(_hOut);
                if (max.X > 0 && newCols > max.X) newCols = max.X;
                if (max.Y > 0 && newRows > max.Y) newRows = max.Y;
                if (top > newBufH - newRows) top = Math.Max(0, newBufH - newRows);
                while (newRows > 2 && !SetWindow(0, Math.Min(top, Math.Max(0, newBufH - newRows)), newCols, newRows)) newRows--;
            }

            if (!GetConsoleScreenBufferInfo(_hOut, out info)) return;
            _winCols = Math.Max(1, info.Window.Right - info.Window.Left + 1);
            _winRows = Math.Max(1, info.Window.Bottom - info.Window.Top + 1);
            _winTop = info.Window.Top;
            if (_cells == null || _cells.Length < _winCols * _winRows) _cells = new CHAR_INFO[_winCols * _winRows];
            _lastCells = null;
            _haveLast = false;
            _forceReset = ConsoleFrameReset.Resize;
        }

        // ── 抓屏 → 帧 ──
        private void Poll()
        {
            if (_shutdown) return;
            // 每次轮询重开 CONOUT$：备用屏应用（more/vim 类）会切换活动缓冲，旧句柄读不到新缓冲
            IntPtr hOut = OpenConsole("CONOUT$");
            if (hOut == IntPtr.Zero) return;
            IntPtr old = _hOut;
            _hOut = hOut;
            if (old != IntPtr.Zero) CloseHandle(old);

            CONSOLE_SCREEN_BUFFER_INFO info;
            if (!GetConsoleScreenBufferInfo(hOut, out info)) return;
            int winW = info.Window.Right - info.Window.Left + 1;
            int winH = info.Window.Bottom - info.Window.Top + 1;
            int winTop = info.Window.Top;
            if (winW <= 0 || winH <= 0 || winW > 1000 || winH > 500) return;

            ConsoleFrameReset reset = _forceReset;
            _forceReset = ConsoleFrameReset.None;

            if (_haveLast && (winW != _winCols || winH != _winRows)) reset = ConsoleFrameReset.Resize;
            int delta = 0;
            if (reset == ConsoleFrameReset.None && _haveLast && winTop > _winTop) delta = winTop - _winTop;
            else if (reset == ConsoleFrameReset.None && _haveLast && winTop < _winTop) reset = ConsoleFrameReset.ScreenReset;

            if (_cells == null || _cells.Length < winW * winH) _cells = new CHAR_INFO[winW * winH];
            var region = info.Window;
            // 目标坐标必须是 (0,0)：它是「写进 _cells 的起点」，不是屏幕缓冲的绝对位置。
            // 传 Window.Top 会让读取结果整体下移 Top 行（窗口一滚动内容就错位并卡住）。
            if (!ReadConsoleOutputW(hOut, _cells, new COORD { X = (short)winW, Y = (short)winH },
                    new COORD { X = 0, Y = 0 }, ref region))
                return;

            var cursorInfo = new CONSOLE_CURSOR_INFO();
            GetConsoleCursorInfo(hOut, out cursorInfo);
            int cx = info.Cursor.X - info.Window.Left;
            int cy = info.Cursor.Y - info.Window.Top;
            bool vis = cursorInfo.Visible != 0;

            bool changed = reset != ConsoleFrameReset.None || delta != 0
                || !_haveLast || cx != _lastCursorX || cy != _lastCursorY || vis != _lastVisible
                || !CellsEqual(_cells, _lastCells, winW * winH);
            if (!changed)
            {
                _winTop = winTop;
                return;
            }

            List<CHAR_INFO[]> extra = null;
            if (reset == ConsoleFrameReset.None && delta > 0)
            {
                // 两次轮询之间滚出窗口的行（burst 输出时可能远多于 1 行）从控制台缓冲区补回，
                // 宿主侧直接追加进回看——不能只靠「上一帧顶行下推」，那一帧可能还没看到这些行。
                int first = _winTop;
                int last = winTop - 1;
                int count = last - first + 1;
                if (count > MAX_EXTRA_ROWS) { first = last - MAX_EXTRA_ROWS + 1; count = MAX_EXTRA_ROWS; }
                if (first >= 0 && count > 0 && last < info.Size.Y)
                    extra = ReadHistory(hOut, info, first, count, winW);
            }

            if (!_haveBase) { _baseAttr = info.Attr != 0 ? info.Attr : (ushort)7; _haveBase = true; }

            SendFrame(winW, winH, cx, cy, vis, reset, delta, info.Attr, _cells, extra);

            if (_lastCells == null || _lastCells.Length < winW * winH) _lastCells = new CHAR_INFO[winW * winH];
            Array.Copy(_cells, _lastCells, winW * winH);
            _lastCursorX = cx; _lastCursorY = cy; _lastVisible = vis;
            _winCols = winW; _winRows = winH; _winTop = winTop;
            _haveLast = true;
        }

        private List<CHAR_INFO[]> ReadHistory(IntPtr hOut, CONSOLE_SCREEN_BUFFER_INFO info, int firstRow, int count, int width)
        {
            var list = new List<CHAR_INFO[]>(count);
            try
            {
                var buf = new CHAR_INFO[width * count];
                var region = new SMALL_RECT
                {
                    Left = info.Window.Left,
                    Top = (short)firstRow,
                    Right = (short)(info.Window.Left + width - 1),
                    Bottom = (short)(firstRow + count - 1),
                };
                if (!ReadConsoleOutputW(hOut, buf, new COORD { X = (short)width, Y = (short)count },
                        new COORD { X = 0, Y = 0 }, ref region))
                    return null;
                for (int r = 0; r < count; r++)
                {
                    var row = new CHAR_INFO[width];
                    Array.Copy(buf, r * width, row, 0, width);
                    list.Add(row);
                }
            }
            catch { return null; }
            return list;
        }

        private static bool CellsEqual(CHAR_INFO[] a, CHAR_INFO[] b, int count)
        {
            if (a == null || b == null) return false;
            for (int i = 0; i < count; i++)
                if (a[i].Ch != b[i].Ch || a[i].Attr != b[i].Attr) return false;
            return true;
        }

        private void SendFrame(int cols, int rows, int cx, int cy, bool visible,
            ConsoleFrameReset reset, int delta, ushort defaultAttr, CHAR_INFO[] cells, List<CHAR_INFO[]> extra)
        {
            int extraCount = extra != null ? extra.Count : 0;
            int size = 1 + 9 * 4 + extraCount * (4 + cols * 4) + cols * rows * 4;
            var data = new byte[size];
            int p = 0;
            data[p++] = 1;
            p = PutI32(data, p, cols);
            p = PutI32(data, p, rows);
            p = PutI32(data, p, cx);
            p = PutI32(data, p, cy);
            p = PutI32(data, p, visible ? 1 : 0);
            p = PutI32(data, p, (int)reset);
            p = PutI32(data, p, defaultAttr & 0xFFFF);
            p = PutI32(data, p, delta);
            p = PutI32(data, p, extraCount);
            if (extra != null)
            {
                for (int r = 0; r < extra.Count; r++)
                {
                    p = PutI32(data, p, cols);
                    var row = extra[r];
                    for (int x = 0; x < cols; x++)
                    {
                        data[p++] = (byte)(row[x].Ch & 0xFF);
                        data[p++] = (byte)(row[x].Ch >> 8);
                        data[p++] = (byte)(row[x].Attr & 0xFF);
                        data[p++] = (byte)(row[x].Attr >> 8);
                    }
                }
            }
            for (int i = 0; i < cols * rows; i++)
            {
                data[p++] = (byte)(cells[i].Ch & 0xFF);
                data[p++] = (byte)(cells[i].Ch >> 8);
                data[p++] = (byte)(cells[i].Attr & 0xFF);
                data[p++] = (byte)(cells[i].Attr >> 8);
            }
            WriteAll(_stdout, data);
        }

        private static int PutI32(byte[] b, int p, int v)
        {
            b[p] = (byte)v; b[p + 1] = (byte)(v >> 8); b[p + 2] = (byte)(v >> 16); b[p + 3] = (byte)(v >> 24);
            return p + 4;
        }

        private static bool WriteAll(IntPtr h, byte[] data)
        {
            if (h == IntPtr.Zero || data == null || data.Length == 0) return false;
            var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                IntPtr basePtr = handle.AddrOfPinnedObject();
                int off = 0;
                while (off < data.Length)
                {
                    int written;
                    if (!WriteFile(h, new IntPtr(basePtr.ToInt64() + off), data.Length - off, out written, IntPtr.Zero) || written <= 0)
                        return false;
                    off += written;
                }
                return true;
            }
            finally { handle.Free(); }
        }

        private void SendError(string msg)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes("ERR " + (msg ?? "unknown") + "\n");
                WriteAll(_stderr, bytes);
            }
            catch { }
        }

        // ── 输入（宿主 VT 序列 → KEY_EVENT） ──
        private void InputLoop()
        {
            var hdr = new byte[5];
            while (!_shutdown)
            {
                if (!ReadExact(_stdin, hdr, 1)) { _shutdown = true; _wake.Set(); return; }
                byte type = hdr[0];
                if (type == 1)
                {
                    if (!ReadExact(_stdin, hdr, 4)) return;
                    int len = BitConverter.ToInt32(hdr, 0);
                    if (len < 0 || len > 4 * 1024 * 1024) return;
                    var payload = new byte[len];
                    if (len > 0 && !ReadExact(_stdin, payload, len)) return;
                    if (len > 0) TranslateInput(Encoding.UTF8.GetString(payload, 0, len));
                    _wake.Set();
                }
                else if (type == 2)
                {
                    // 两种消息都带 4 字节长度前缀，先按长度读完载荷再解析。
                    if (!ReadExact(_stdin, hdr, 4)) return;
                    int len = BitConverter.ToInt32(hdr, 0);
                    if (len < 0 || len > 64) { _shutdown = true; _wake.Set(); return; }
                    var buf = new byte[len];
                    if (len > 0 && !ReadExact(_stdin, buf, len)) return;
                    if (len >= 8)
                    {
                        _pendingCols = Math.Max(2, BitConverter.ToInt32(buf, 0));
                        _pendingRows = Math.Max(2, BitConverter.ToInt32(buf, 4));
                        _wake.Set();
                    }
                }
                else
                {
                    _shutdown = true; _wake.Set(); return;
                }
            }
        }

        private static bool ReadExact(IntPtr h, byte[] buf, int count)
        {
            if (h == IntPtr.Zero || count <= 0) return false;
            var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try
            {
                IntPtr basePtr = handle.AddrOfPinnedObject();
                int off = 0;
                while (off < count)
                {
                    int read;
                    if (!ReadFile(h, new IntPtr(basePtr.ToInt64() + off), count - off, out read, IntPtr.Zero) || read <= 0)
                        return false;
                    off += read;
                }
                return true;
            }
            finally { handle.Free(); }
        }

        private void TranslateInput(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\u001b')
                {
                    if (i + 1 < s.Length && s[i + 1] == '[') { i = ParseCsi(s, i + 2); continue; }
                    if (i + 1 < s.Length && s[i + 1] == 'O') { i = ParseSs3(s, i + 2); continue; }
                    SendKey(VK_ESCAPE, 0x1B, 0);
                    continue;
                }
                if (c == '\r' || c == '\n') { SendKey(VK_RETURN, 0x0D, 0); continue; }
                if (c == '\t') { SendKey(VK_TAB, 0x09, 0); continue; }
                if (c == '\x7f' || c == '\b') { SendKey(VK_BACK, 0x08, 0); continue; }
                if (c < 0x20) { SendCtrl(c); continue; }
                SendChar(c);
            }
        }

        private int ParseCsi(string s, int start)
        {
            var par = new StringBuilder();
            int i = start;
            while (i < s.Length)
            {
                char c = s[i];
                if (c >= 0x40 && c <= 0x7E) { ApplyCsi(par.ToString(), c); return i; }
                par.Append(c);
                i++;
            }
            return i - 1;
        }

        private void ApplyCsi(string par, char final)
        {
            switch (final)
            {
                case 'A': SendKey(VK_UP, 0, 0); return;
                case 'B': SendKey(VK_DOWN, 0, 0); return;
                case 'C': SendKey(VK_RIGHT, 0, 0); return;
                case 'D': SendKey(VK_LEFT, 0, 0); return;
                case 'H': SendKey(VK_HOME, 0, 0); return;
                case 'F': SendKey(VK_END, 0, 0); return;
                case 'Z': SendKey(VK_TAB, 0x09, SHIFT); return;
                case '~':
                    switch (par)
                    {
                        case "2": SendKey(VK_INSERT, 0, 0); return;
                        case "3": SendKey(VK_DELETE, 0, 0); return;
                        case "5": SendKey(VK_PRIOR, 0, 0); return;
                        case "6": SendKey(VK_NEXT, 0, 0); return;
                        case "15": SendKey(0x74, 0, 0); return;
                        case "17": SendKey(0x75, 0, 0); return;
                        case "18": SendKey(0x76, 0, 0); return;
                        case "19": SendKey(0x77, 0, 0); return;
                        case "20": SendKey(0x78, 0, 0); return;
                        case "21": SendKey(0x79, 0, 0); return;
                        case "23": SendKey(0x7A, 0, 0); return;
                        case "24": SendKey(0x7B, 0, 0); return;
                    }
                    return;
                default:
                    return;   // 200~ / 201~（bracketed paste 标记）等：忽略
            }
        }

        private int ParseSs3(string s, int start)
        {
            if (start >= s.Length) return s.Length - 1;
            switch (s[start])
            {
                case 'A': SendKey(VK_UP, 0, 0); break;
                case 'B': SendKey(VK_DOWN, 0, 0); break;
                case 'C': SendKey(VK_RIGHT, 0, 0); break;
                case 'D': SendKey(VK_LEFT, 0, 0); break;
                case 'H': SendKey(VK_HOME, 0, 0); break;
                case 'F': SendKey(VK_END, 0, 0); break;
                case 'P': SendKey(0x70, 0, 0); break;
                case 'Q': SendKey(0x71, 0, 0); break;
                case 'R': SendKey(0x72, 0, 0); break;
                case 'S': SendKey(0x73, 0, 0); break;
            }
            return start;
        }

        private void SendCtrl(char c)
        {
            switch (c)
            {
                case '\0': SendKey(VK_SPACE, 0, LEFT_CTRL); return;   // Ctrl+Space
                case '\u001c': SendKey(0xDB, 0x1C, LEFT_CTRL); return; // Ctrl+\
                case '\u001d': SendKey(0xDD, 0x1D, LEFT_CTRL); return; // Ctrl+]
                case '\u001e': SendKey(0x36, 0x1E, LEFT_CTRL); return; // Ctrl+6
                case '\u001f': SendKey(0xBD, 0x1F, LEFT_CTRL); return; // Ctrl+-
            }
            if (c >= 1 && c <= 26) SendKey((ushort)('A' + (c - 1)), c, LEFT_CTRL);
        }

        private void SendChar(char ch)
        {
            if (ch >= 0x20 && ch < 0x7F)
            {
                short scan = VkKeyScanW(ch);
                if (scan != -1) { SendKey((ushort)(scan & 0xFF), ch, 0); return; }
            }
            SendKey(VK_PACKET, ch, 0);
        }

        private void SendKey(ushort vk, ushort ch, uint ctrl)
        {
            if (_hIn == IntPtr.Zero) return;
            ushort scan = (ushort)MapVirtualKeyW(vk, 0);
            var recs = new INPUT_RECORD[2];
            recs[0].Type = 1;
            recs[0].Key = new KEY_EVENT_RECORD { Down = 1, Repeat = 1, Vk = vk, Scan = scan, Ch = ch, Ctrl = ctrl };
            recs[1] = recs[0];
            recs[1].Key.Down = 0;
            uint written;
            try { WriteConsoleInputW(_hIn, recs, 2, out written); } catch { }
        }
    }
}

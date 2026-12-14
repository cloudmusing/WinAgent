using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WinAgent.UI.Terminal;

namespace WinAgent.UI
{
    /// <summary>
    /// 右栏终端面板（2026-10-19 重写；2026-11-05 起支持 Win7）：
    ///   ConPTY（Win10 1809+：流式输出 + 原生 ANSI + PSReadLine 行编辑）
    ///   或 回退控制台代理（Win7+：隐藏控制台 + 抓屏差分渲染，见 ConsolePtySession）
    ///   → VtScreen（完整 VT 解析：网格/滚动区/备用屏/SGR/双宽）
    ///   → TerminalCanvas（WinForms 自绘双缓冲，键盘 100% 可靠，无 HwndHost/DirectX 依赖）。
    /// 键盘直接写会话输入管道；面板尺寸变化同步会话 Resize。
    /// </summary>
    public sealed class TerminalPane : Grid
    {
        private readonly WindowsFormsHostHost _host;
        private readonly TerminalCanvas _canvas;
        private ITerminalSession _session;
        private readonly StringBuilder _pending = new StringBuilder();
        private readonly List<TermCell[]> _pendingHistory = new List<TermCell[]>();
        private readonly object _gate = new object();
        private DispatcherTimer _drainTimer;
        private bool _started;

        /// <summary>初始工作目录（shell 的 cwd）。</summary>
        public string InitialWorkingDir { get; set; }

        /// <summary>启动失败原因（供 UI 提示）——为空表示正常。</summary>
        public string LastError { get; private set; }

        /// <summary>终端当前是否持有键盘焦点（宿主据此避免抢焦点）。</summary>
        public bool ContainsTerminalFocus
        {
            get { try { return _canvas != null && _canvas.Focused; } catch { return false; } }
        }

        /// <summary>测试钩子（--termselprobe）：自绘画布（选择/复制探针用）。</summary>
        internal TerminalCanvas GuiTestCanvas { get { return _canvas; } }

        /// <summary>测试钩子（--termselprobe）：屏幕模型（探针灌入确定内容用）。</summary>
        internal VtScreen GuiTestScreen { get { return _canvas != null ? _canvas.Screen : null; } }

        /// <summary>当前活动终端页签（v4 §4.4 TermTools 桥——构造挂引用，Shutdown 清 null；
        /// 页签关闭善后链（OnClosed）已调 Shutdown）。</summary>
        internal static TerminalPane ActiveInstance { get; private set; }

        /// <summary>末 N 行屏幕快照（UI 线程调用——STA 工具直呼；复用 VtScreen.TailLines）。</summary>
        internal string[] ScreenSnapshotTail(int lines)
        {
            var scr = _canvas != null ? _canvas.Screen : null;
            if (scr == null) return new string[0];
            return scr.TailLines(lines);
        }

        /// <summary>测试钩子（--termgitprobe）：终端会话（探针旁挂原始字节流用）。</summary>
        internal ITerminalSession GuiTestSession { get { return _session; } }

        /// <summary>测试钩子（--termgitprobe）：按终端的键盘路径给 shell 送一串文本（含 \r 回车）。</summary>
        internal void GuiTestSendInput(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            OnCanvasInput(Encoding.UTF8.GetBytes(text));
        }

        public TerminalPane()
        {
            var wf = new System.Windows.Forms.Panel
            {
                BackColor = System.Drawing.Color.FromArgb(0x0C, 0x0C, 0x0C),
                Dock = System.Windows.Forms.DockStyle.Fill,
                Margin = System.Windows.Forms.Padding.Empty,
            };
            _wfPanel = wf;
            _canvas = new TerminalCanvas { Dock = System.Windows.Forms.DockStyle.Fill };
            _canvas.Input += OnCanvasInput;
            _canvas.GridResized += OnGridResized;
            wf.Controls.Add(_canvas);
            ApplyTheme(Wpf.SettingsTheme.IsDark);   // 终端懒创建晚于宿主 ApplyTheme，构造时自取当前主题

            _host = new WindowsFormsHostHost(wf);
            _host.SetValue(MarginProperty, new Thickness(0, 0, 2, 0));   // 右留位 10→2(2026-10-21 用户:滚动条右方还有很粗的条=此边距带;药丸自带 2px 内缩)
            Children.Add(_host);

            ActiveInstance = this;   // TermTools 桥挂点（Shutdown 清 null）
            Loaded += (s, e) => Dispatcher.BeginInvoke((Action)Start, DispatcherPriority.Loaded);
        }

        private System.Windows.Forms.Panel _wfPanel;

        /// <summary>终端配色跟随宿主明暗主题（转发画布 + 垫板底色同步）。</summary>
        public void ApplyTheme(bool dark)
        {
            _canvas.ApplyTheme(dark);
            _wfPanel.BackColor = _canvas.BackColor;
        }

        /// <summary>明确的启动（幂等）。宿主可在 MakeTerminalPane 里主动调用。</summary>
        public void Start()
        {
            if (_started) return;
            if (!IsLoaded) return;                 // 等 Loaded 再启（此时原生句柄已就绪）
            _started = true;

            var screen = new VtScreen(Math.Max(20, _canvas.Columns), Math.Max(5, Math.Max(1, _canvas.RowsCount)));
            screen.Response += resp => _session?.Write(resp);
            screen.LightErase = !Wpf.SettingsTheme.IsDark;   // 亮色模式擦除底色净化（建屏晚于首刷主题）
            _canvas.Screen = screen;
            _canvas.RecalcGrid();

            var session = TerminalSessionFactory.Create(_canvas.Columns, _canvas.RowsCount);

            string shell = PickShell();
            // 初始化注入（用户定稿 2026-10-19）：关预测建议 + ls 紧凑视图（Name 弹性占满剩余宽度）。
            // 生成失败时 BuildCommandLine 退回裸启动，不影响终端可用性。
            // 回退控制台不设 TERM=xterm-256color（Win7 conhost 不解析 ANSI，设了反而让程序吐转义串）。
            string initPath = TerminalBootstrap.EnsureInitFile(session.IsLegacyConsole);
            string cmd = TerminalBootstrap.BuildCommandLine(shell, IsPwsh(shell), initPath);
            string cwd = (!string.IsNullOrEmpty(InitialWorkingDir) && Directory.Exists(InitialWorkingDir))
                ? InitialWorkingDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            if (!StartSessionWithFallback(session, cmd, cwd)) return;

            // 首个提示符到达前先给 cursor；
            _drainTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(25) };
            _drainTimer.Tick += (s, e) => Drain();
            _drainTimer.Start();

            Dispatcher.BeginInvoke((Action)(() =>
            {
                try { _canvas.Focus(); } catch { }
            }), DispatcherPriority.Input);
        }

        /// <summary>
        /// 起会话；winpty 起不来（dll 加载失败/系统差异）就自动换自研回退代理，别让终端开天窗。
        /// 两条路径都走「真实控制台」形态，init 脚本一致（都跳过 TERM）。
        /// </summary>
        private bool StartSessionWithFallback(ITerminalSession primary, string cmd, string cwd)
        {
            AttachSession(primary);
            _session = primary;
            if (primary.Start(cmd, cwd)) return true;

            string primaryError = primary.LastError;
            if (!(primary is WinptySession))
            {
                LastError = primaryError;
                WriteNotice(primaryError);
                return false;
            }

            try { primary.Dispose(); } catch { }
            var fallback = new ConsolePtySession(_canvas.Columns, _canvas.RowsCount);
            AttachSession(fallback);
            _session = fallback;
            if (fallback.Start(cmd, cwd)) return true;

            LastError = fallback.LastError ?? primaryError;
            WriteNotice(LastError);
            return false;
        }

        private void AttachSession(ITerminalSession session)
        {
            session.Output += OnPtyOutput;
            session.Exited += OnPtyExited;
            var scrollback = session as ITerminalScrollbackSource;
            if (scrollback != null) scrollback.ScrollbackLines += OnScrollbackLines;
        }

        private static bool IsPwsh(string exe)
        {
            return string.Equals(Path.GetFileNameWithoutExtension(exe), "pwsh", StringComparison.OrdinalIgnoreCase);
        }

        private static string PickShell()
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "PowerShell", "7", "pwsh.exe"),
            };
            foreach (var c in candidates) { try { if (File.Exists(c)) return c; } catch { } }

            var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var ps = Path.Combine(sys + "\\..\\System32\\WindowsPowerShell\\v1.0", "powershell.exe");
            try { if (File.Exists(ps)) return Path.GetFullPath(ps); } catch { }
            return "powershell.exe";
        }

        // ── 输出：后台线程累积 → UI 线程批量解析 ──
        private void OnPtyOutput(string text)
        {
            lock (_gate) _pending.Append(text);
        }

        // 回退控制台补回的 burst 历史行（屏面之外、从控制台缓冲区捞回的滚出行）
        private void OnScrollbackLines(TermCell[] line)
        {
            if (line == null || line.Length == 0) return;
            lock (_gate) _pendingHistory.Add(line);
        }

        private void Drain()
        {
            string batch = null;
            List<TermCell[]> history = null;
            lock (_gate)
            {
                if (_pending.Length > 0)
                {
                    batch = _pending.ToString();
                    _pending.Clear();
                }
                if (_pendingHistory.Count > 0)
                {
                    history = new List<TermCell[]>(_pendingHistory);
                    _pendingHistory.Clear();
                }
            }
            if (batch == null && history == null) return;
            var scr = _canvas.Screen;
            if (scr == null) return;
            if (batch != null) scr.Process(batch);
            if (history != null) scr.AppendScrollbackLines(history);
            _canvas.Invalidate();
            if (!string.IsNullOrEmpty(scr.Title)) UpdateHostTitle(scr.Title);
        }

        private void UpdateHostTitle(string title) { /* 保留钩子：宿主可订阅标题 */ }

        private void OnPtyExited()
        {
            try
            {
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    Drain();
                    var err = _session != null ? _session.LastError : null;
                    WriteNotice(string.IsNullOrEmpty(err) ? "[进程已退出]" : err);
                    _canvas.Invalidate();
                }));
            }
            catch { }
        }

        private void OnCanvasInput(byte[] bytes)
        {
            var s = _session;
            if (s != null) s.Write(bytes);
        }

        private void OnGridResized(int cols, int rows)
        {
            var scr = _canvas.Screen;
            if (scr != null) scr.Resize(cols, rows);
            var s = _session;
            if (s != null) s.Resize(cols, rows);
        }

        /// <summary>把一条提示直接塞进屏幕（用于启动失败等）。</summary>
        private void WriteNotice(string msg)
        {
            var scr = _canvas.Screen;
            if (scr == null)
            {
                try { scr = new VtScreen(Math.Max(20, _canvas.Columns), Math.Max(5, _canvas.RowsCount)); _canvas.Screen = scr; } catch { return; }
            }
            scr.Process("\r\n\x1b[31m[终端] " + (msg ?? "未知错误") + "\x1b[0m\r\n");
            _canvas.Invalidate();
        }

        public void FocusTerminal()
        {
            try
            {
                if (!_started) Start();
                _canvas.Focus();
            }
            catch { }
        }

        public void SetFontSize(float size)
        {
            try { _canvas.SetFontSize(size); } catch { }
        }

        public void Shutdown()
        {
            if (ReferenceEquals(ActiveInstance, this)) ActiveInstance = null;
            try { _drainTimer?.Stop(); } catch { }
            try { _session?.Dispose(); } catch { }
            _session = null;
            _started = false;
        }
    }

    /// <summary>WindowsFormsHost 的薄包装：避免 WPF/WinForms 程序集别名的歧义写法。</summary>
    internal sealed class WindowsFormsHostHost : System.Windows.Forms.Integration.WindowsFormsHost
    {
        public WindowsFormsHostHost(System.Windows.Forms.Control child) { Child = child; }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Data;
using System.Windows.Media;
using WinAgent.Services.Mcp;
using WinAgent.UI.Wpf;
using WinForms = System.Windows.Forms;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;

namespace WinAgent.UI
{
    /// <summary>
    /// MCP 服务器管理器窗口（2026-10-06 v3 按【模型编辑】弹窗 ModelEditDialogWpf/ModelEditView
    /// 的实现同构重做）：WinForms 无边框圆角薄壳（可缩放 6px 隐形边框 + 伪最大化 + CS_DROPSHADOW）
    /// + ElementHost 嵌 WPF 双栏视图——
    ///   左栏 196px：居中标题「MCP 服务器」+「添加服务器」按钮 + 服务器列表（点击进入编辑）；
    ///   右栏：36px 标题行（居中状态标题 + ─ □ ✕ 标题三钮，空白处拖动/双击最大化）+
    ///         居中卡片列（SettingsTheme.CardColumnWidth 封顶）内的 基本/连接/参数 三节表单 +
    ///         页脚（编辑态左「删除此服务器」红描边；右「取消/保存」）。
    /// 数据语义：直接操作传入的 servers 列表 + persist 回调落盘（调用方传 Program.Config.McpServers
    /// 与 Config.Save；--guitest 自检传本地列表隔离）。保存=就地 ApplyForm 并持久化后留在窗口内
    /// （管理器语义，模型编辑同款）；列表重名在 TrySave 内拒绝。
    /// 验证与赋值仍走纯静态 ApplyForm（对话框保存、--guitest 自检、外部驱动共用同一真源）。
    /// </summary>
    public class McpServerDialog : WinForms.Form
    {
        // ── Win32 壳（ModelEditDialogWpf 同款）──
        private const int CornerRadiusPx = 14;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int HTCAPTION = 2;
        private const int SC_MINIMIZE = 0xF020;
        private const int CS_DROPSHADOW = 0x00020000;
        private const int WS_MAXIMIZEBOX = 0x00010000;
        private const int ResizeBorder = 6;
        private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13;
        private const int HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);

        // ── 数据 ──
        private readonly IList<McpServerConfig> _servers;
        private readonly Action _persist;
        private McpServerConfig _editing;   // null = 新增草稿模式
        private McpServerConfig _draft;     // 新增模式的草稿（保存成功后入列并转正为 _editing）
        private bool _changed;              // 窗口内发生过持久化变更（Show 返回值）
        private bool _formDirty;            // 表单有未保存修改（切换列表选择时确认）
        private bool _suppressDirty;         // 程序化填值期间的脏标记豁免

        // ── WPF 控件 ──
        private TextBox _nameBox, _commandBox, _argsBox, _envBox, _urlBox, _headersBox, _timeoutBox;
        private ComboBox _transportBox;
        private FluentSwitch _enabledSwitch, _trustSwitch;
        private TextBlock _errorText, _statusHint, _maxIcon;
        private System.Windows.Controls.Border _stdioCard, _httpCard;
        private Button _deleteBtn;
        private StackPanel _listStack;
        private readonly List<System.Windows.Controls.Border> _nodes = new List<System.Windows.Controls.Border>();
        private Rectangle _restoreBounds = Rectangle.Empty;
        private bool _isPseudoMaximized;
        private bool _initialPositionApplied;

        private const double InputHeight = 32;

        // ── 画刷别名（SettingsTheme 令牌，与 ModelEditView 同源）──
        private static WpfBrush AccentBrush => SettingsTheme.AccentBrush;
        private static WpfBrush TextPrimary => SettingsTheme.TextPrimary;
        private static WpfBrush TextSecondary => SettingsTheme.TextSecondary;
        private static WpfBrush TextTertiary => SettingsTheme.TextTertiary;
        private static WpfBrush DangerRed => SettingsTheme.DangerRed;
        private static WpfBrush LeftBg => SettingsTheme.LeftPanelBg;
        private static WpfBrush RightBg => SettingsTheme.WindowBg;
        private static WpfBrush CardBg => SettingsTheme.CardBg;
        private static WpfBrush SelectedPill => SettingsTheme.NavSelectedBg;
        private static WpfBrush HoverPill => SettingsTheme.HoverOverlay;
        private static WpfBrush Divider => SettingsTheme.Divider;
        private static WpfBrush InputBg => SettingsTheme.InputBg;
        private static WpfBrush InputBorder => SettingsTheme.InputBorder;

        /// <summary>模态打开管理器窗口。initialName 指定初始编辑的服务器（null = 新增模式）。
        /// 返回：窗口内是否发生过持久化变更（调用方据此刷新设置页）。</summary>
        public static bool Show(WinForms.IWin32Window owner, IList<McpServerConfig> servers,
            Action persist, string initialName = null)
        {
            try
            {
                using (var dlg = new McpServerDialog(servers, persist, initialName))
                {
                    dlg.ShowDialog(owner);
                    return dlg._changed;
                }
            }
            catch (Exception ex)
            {
                WinAgent.Core.Services.AppLogger.Error($"McpServerDialog.Show failed: {ex}");
                WinForms.MessageBox.Show("打开 MCP 服务器窗体失败：" + ex.Message, "WinAgent",
                    WinForms.MessageBoxButtons.OK, WinForms.MessageBoxIcon.Error);
                return false;
            }
        }

        public McpServerDialog(IList<McpServerConfig> servers, Action persist, string initialName = null)
        {
            _servers = servers ?? new List<McpServerConfig>();
            _persist = persist ?? (() => { });

            FormBorderStyle = WinForms.FormBorderStyle.None;
            // 初始尺寸自适应工作区（ModelEditDialogWpf 同规则，目标略小：MCP 表单三节比模型编辑短）
            var wa = WinForms.Screen.PrimaryScreen.WorkingArea;
            this.Size = new System.Drawing.Size(
                Math.Max(720, Math.Min(880, wa.Width * 92 / 100)),
                Math.Max(560, Math.Min(780, wa.Height * 90 / 100)));
            this.MinimumSize = new System.Drawing.Size(720, 560);
            try { SettingsTheme.Apply(ThemeUtils.IsDarkHex(WinAgent.Configuration.ConfigStore.Load()?.PanelBg, System.Drawing.Color.White)); }
            catch { SettingsTheme.Apply(false); }
            this.BackColor = SettingsTheme.IsDark ? System.Drawing.Color.FromArgb(0x20, 0x20, 0x20) : System.Drawing.Color.White; // 兜底，实际被 WPF 铺满
            this.StartPosition = WinForms.FormStartPosition.Manual;
            this.MaximizeBox = true;
            this.MinimizeBox = false;
            this.ShowIcon = false;
            this.DoubleBuffered = true;

            var host = new ElementHost
            {
                Dock = WinForms.DockStyle.Fill,
                BackColorTransparent = true,
                BackColor = SettingsTheme.IsDark ? System.Drawing.Color.FromArgb(0x20, 0x20, 0x20) : System.Drawing.Color.White
            };
            host.Child = BuildContent();
            this.Controls.Add(host);

            SizeChanged += (s, e) =>
            {
                ApplyRoundedRegion();
                OnMaximizeChanged(_isPseudoMaximized);
            };

            // 初始态：指定名命中 → 编辑该服务器；否则新增模式
            var initial = initialName != null ? _servers.FirstOrDefault(x => x.Name == initialName) : null;
            if (initial != null) LoadServer(initial);
            else EnterAddMode();
        }

        protected override WinForms.CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= WS_MAXIMIZEBOX;   // 保留，否则 MaximizeBox/WindowState 异常
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        // WM_NCHITTEST：最大化不缩放；外圈 6px 各向缩放命中（ModelEditDialogWpf 同款）
        protected override void WndProc(ref WinForms.Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                var screenPt = DecodeLowWordHighWord(m.LParam);
                var client = PointToClient(screenPt);
                m.Result = (IntPtr)HitTestNc(client);
                return;
            }
            base.WndProc(ref m);
        }

        private int HitTestNc(System.Drawing.Point p)
        {
            if (WindowState == WinForms.FormWindowState.Maximized) return 0;
            if (_isPseudoMaximized) return 0;
            int rb = ResizeBorder;
            bool onLeft = p.X >= 0 && p.X < rb;
            bool onRight = p.X <= Width && p.X > Width - rb;
            bool onTop = p.Y >= 0 && p.Y < rb;
            bool onBottom = p.Y <= Height && p.Y > Height - rb;
            if (onTop && onLeft) return HTTOPLEFT;
            if (onTop && onRight) return HTTOPRIGHT;
            if (onBottom && onLeft) return HTBOTTOMLEFT;
            if (onBottom && onRight) return HTBOTTOMRIGHT;
            if (onLeft) return HTLEFT;
            if (onRight) return HTRIGHT;
            if (onTop) return HTTOP;
            if (onBottom) return HTBOTTOM;
            return 0;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            ApplyRoundedRegion();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyRoundedRegion();
        }

        private void BeginDragMove()
        {
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }

        private void ToggleMaximize()
        {
            if (_isPseudoMaximized)
            {
                if (_restoreBounds != Rectangle.Empty)
                {
                    Bounds = _restoreBounds;
                    _restoreBounds = Rectangle.Empty;
                }
                _isPseudoMaximized = false;
            }
            else
            {
                _restoreBounds = Bounds;
                Bounds = GetCurrentScreenWorkingArea();
                _isPseudoMaximized = true;
            }
            ApplyRoundedRegion();
            OnMaximizeChanged(_isPseudoMaximized);
        }

        private void ApplyRoundedRegion()
        {
            if (IsDisposed || Width <= 0 || Height <= 0) return;
            if (_isPseudoMaximized) Region = null;
            else Region = System.Drawing.Region.FromHrgn(
                CreateRoundRectRgn(0, 0, Width, Height, CornerRadiusPx, CornerRadiusPx));
        }

        private static System.Drawing.Point DecodeLowWordHighWord(IntPtr lParam)
        {
            int l = lParam.ToInt32();
            return new System.Drawing.Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_initialPositionApplied) return;
            _initialPositionApplied = true;
            var wa = GetCurrentScreenWorkingArea();
            Location = new System.Drawing.Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2),
                wa.Top + Math.Max(0, (wa.Height - Height) / 2));
        }

        private Rectangle GetCurrentScreenWorkingArea()
        {
            var screen = Owner != null ? WinForms.Screen.FromHandle(Owner.Handle) : WinForms.Screen.FromControl(this);
            return screen.WorkingArea;
        }

        // ═══════════════ WPF 双栏视图（ModelEditView 同构）═══════════════

        private UIElement BuildContent()
        {
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });   // 左栏（模型编辑同宽：卡片宽一致）
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.Background = RightBg;
            root.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, TextPrimary);
            root.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI"));
            root.UseLayoutRounding = true;
            root.SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(root, TextRenderingMode.ClearType);

            var left = BuildLeftPanel();
            Grid.SetColumn(left, 0);
            root.Children.Add(left);
            var right = BuildRightPanel();
            Grid.SetColumn(right, 1);
            root.Children.Add(right);
            return root;
        }

        private UIElement BuildLeftPanel()
        {
            var border = new System.Windows.Controls.Border
            {
                Background = LeftBg,
                BorderBrush = Divider,
                BorderThickness = new Thickness(0, 0, 1, 0)
            };
            var outer = new Grid();
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var title = new TextBlock
            {
                Text = "MCP 服务器",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 10)
            };
            Grid.SetRow(title, 0);
            outer.Children.Add(title);

            var addBtn = MakeSmallButton("添加服务器");
            addBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            addBtn.Margin = new Thickness(12, 0, 12, 8);
            addBtn.Click += (s, e) =>
            {
                if (!ConfirmDiscardDirty()) return;
                EnterAddMode();
            };
            Grid.SetRow(addBtn, 1);
            outer.Children.Add(addBtn);

            _listStack = new StackPanel();
            var viewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _listStack,
                Background = WpfBrushes.Transparent,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            ModelEditView.ApplySubtleScrollBarStyle(viewer, LeftBg);
            Grid.SetRow(viewer, 2);
            outer.Children.Add(viewer);

            border.Child = outer;
            RebuildList();

            // 左栏空白处拖动窗口（模型编辑同款：排除按钮命中）
            border.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
                var src = e.OriginalSource as DependencyObject;
                while (src != null)
                {
                    if (src is System.Windows.Controls.Border b && b.Tag is string) return;   // 列表节点/按钮不拖
                    if (ReferenceEquals(src, border)) break;
                    src = VisualTreeHelper.GetParent(src);
                }
                BeginDragMove();
                e.Handled = true;
            };
            return border;
        }

        private UIElement BuildRightPanel()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.Background = RightBg;

            // 标题行：居中状态标题 + 右侧 ─ □ ✕ 三钮（模型编辑同款）
            var titleRow = new Grid { Background = WpfBrushes.Transparent };
            _statusHint = new TextBlock
            {
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(_statusHint);

            var btnHost = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 12, 0)
            };
            btnHost.Children.Add(BuildCaptionButton("\u2500", false,
                () => SendMessage(Handle, 0x0112, (IntPtr)SC_MINIMIZE, IntPtr.Zero)));
            _maxIcon = new TextBlock
            {
                Text = "\u25A1",
                FontSize = 11,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            btnHost.Children.Add(BuildCaptionButton(_maxIcon, false, ToggleMaximize));
            btnHost.Children.Add(BuildCaptionButton("\u2715", true, Close));
            titleRow.Children.Add(btnHost);

            titleRow.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
                var src = e.OriginalSource as DependencyObject;
                while (src != null && !(src is System.Windows.Controls.Border b && b.Tag is string tag && tag == "btn"))
                    src = VisualTreeHelper.GetParent(src);
                if (src != null) return;
                if (e.ClickCount >= 2) ToggleMaximize();
                else BeginDragMove();
                e.Handled = true;
            };
            Grid.SetRow(titleRow, 0);
            grid.Children.Add(titleRow);

            // 滚动 + 居中卡片列（CardColumnWidth 封顶 + MinWidth 动态顶满：模型编辑同配方）
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = WpfBrushes.Transparent,
                Padding = new Thickness(0),
                CanContentScroll = false
            };
            ModelEditView.ApplySubtleScrollBarStyle(scroll, RightBg);
            var centerWrap = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = SettingsTheme.CardColumnWidth
            };
            scroll.SizeChanged += (s, e) =>
                centerWrap.MinWidth = Math.Min(e.NewSize.Width, SettingsTheme.CardColumnWidth);
            scroll.LayoutUpdated += (s, e) =>
            {
                if (scroll.ActualWidth <= 0) return;
                double w = Math.Min(scroll.ActualWidth, SettingsTheme.CardColumnWidth);
                if (double.IsNaN(centerWrap.MinWidth) || Math.Abs(centerWrap.MinWidth - w) > 0.5)
                    centerWrap.MinWidth = w;
            };

            var content = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(32, 8, 32, 16)
            };
            centerWrap.Children.Add(content);

            // ── 三节：基本 / 连接 / 参数（图一同构）──
            content.Children.Add(MakeGroupLabel("基本"));
            var basicCard = new StackPanel();
            _nameBox = MakeTextBox("");
            basicCard.Children.Add(MakeFieldRow("名称", _nameBox, hint: "进入工具名 mcp__{名称}__{工具}；小写字母/数字/连字符"));
            _transportBox = new ComboBox { Height = InputHeight, FontSize = 12.5 };
            _transportBox.Items.Add("stdio（本地子进程）");
            _transportBox.Items.Add("http（streamable HTTP / SSE）");
            _transportBox.SelectedIndex = 0;
            StyleComboBox(_transportBox);
            _transportBox.SelectionChanged += (s, e) => SyncTransportPanels();
            basicCard.Children.Add(MakeFieldRow("传输方式", _transportBox));
            content.Children.Add(MakeCard(basicCard));

            content.Children.Add(MakeGroupLabel("连接"));
            var stdioSp = new StackPanel();
            _commandBox = MakeTextBox("");
            stdioSp.Children.Add(MakeFieldRow("可执行文件", _commandBox, hint: "如 node / python / C:\\path\\server.exe（不带参数）"));
            _argsBox = MakeTextBox("", multi: true);
            stdioSp.Children.Add(MakeFieldRow("参数", _argsBox, hint: "每行一个（路径含空格无需引号）"));
            _envBox = MakeTextBox("", multi: true);
            stdioSp.Children.Add(MakeFieldRow("环境变量", _envBox, hint: "每行一条 KEY=VALUE（明文存于 config.json，勿放高权密钥）"));
            _stdioCard = MakeCard(stdioSp);
            content.Children.Add(_stdioCard);

            var httpSp = new StackPanel();
            _urlBox = MakeTextBox("");
            httpSp.Children.Add(MakeFieldRow("URL", _urlBox, hint: "如 http://127.0.0.1:8080/mcp（POST JSON-RPC 端点）"));
            _headersBox = MakeTextBox("", multi: true);
            httpSp.Children.Add(MakeFieldRow("请求头", _headersBox, hint: "每行一条 KEY=VALUE（如 Authorization=Bearer …）"));
            _httpCard = MakeCard(httpSp);
            content.Children.Add(_httpCard);

            content.Children.Add(MakeGroupLabel("参数"));
            var paramCard = new StackPanel();
            _timeoutBox = MakeTextBox("");
            paramCard.Children.Add(MakeFieldRow("调用超时", _timeoutBox, hint: "秒，钳制 [5,600]，缺省 120"));
            paramCard.Children.Add(MakeSwitchRow("启用", out _enabledSwitch,
                "未启用：自注册后的新会话轮次不接入此服务器的工具（config.json 内保留配置）。"));
            paramCard.Children.Add(MakeSwitchRow("信任此服务器", out _trustSwitch,
                "未信任：任何权限模式下每次工具调用都请求确认（推荐）。信任：按写工具语义随档放行（auto-edit 档仍询问）。"));
            content.Children.Add(MakeCard(paramCard));

            _errorText = new TextBlock
            {
                Foreground = DangerRed,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 6, 4, 0),
                Visibility = Visibility.Collapsed
            };
            content.Children.Add(_errorText);

            // 页脚（模型编辑 BuildFooterButtons 同构：在滚动列内）
            var footer = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            _deleteBtn = MakeFooterButton("删除此服务器", primary: false, danger: true);
            _deleteBtn.Click += (s, e) => TryDelete();
            left.Children.Add(_deleteBtn);
            Grid.SetColumn(left, 0);
            footer.Children.Add(left);
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = MakeFooterButton("取消", primary: false);
            cancel.Click += (s, e) => Close();
            right.Children.Add(cancel);
            var save = MakeFooterButton("保存", primary: true);
            save.Click += (s, e) => TrySave();
            right.Children.Add(save);
            Grid.SetColumn(right, 1);
            footer.Children.Add(right);
            content.Children.Add(footer);

            scroll.Content = centerWrap;
            Grid.SetRow(scroll, 1);
            grid.Children.Add(scroll);

            AttachDirtyTracking();
            return grid;
        }

        // ── 模式管理 ──

        private void EnterAddMode()
        {
            _editing = null;
            _draft = new McpServerConfig { Transport = "stdio", CallTimeoutSec = 120, Enabled = true };
            FillForm(_draft);
            UpdateStatusHint();
        }

        private void LoadServer(McpServerConfig cfg)
        {
            _editing = cfg;
            _draft = null;
            FillForm(cfg);
            UpdateStatusHint();
        }

        private void FillForm(McpServerConfig cfg)
        {
            _suppressDirty = true;
            _nameBox.Text = cfg.Name ?? "";
            _transportBox.SelectedIndex = string.Equals(cfg.Transport, "http", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _commandBox.Text = cfg.Command ?? "";
            _argsBox.Text = cfg.Args == null ? "" : string.Join("\n", cfg.Args);
            _envBox.Text = cfg.Env == null ? "" : string.Join("\n", cfg.Env.Select(kv => kv.Key + "=" + kv.Value).ToList());
            _urlBox.Text = cfg.Url ?? "";
            _headersBox.Text = cfg.Headers == null ? "" : string.Join("\n", cfg.Headers.Select(kv => kv.Key + "=" + kv.Value).ToList());
            _timeoutBox.Text = (cfg.CallTimeoutSec > 0 ? cfg.CallTimeoutSec : 120).ToString();
            _enabledSwitch.IsChecked = cfg.Enabled;
            _trustSwitch.IsChecked = cfg.Trust;
            _errorText.Visibility = Visibility.Collapsed;
            SyncTransportPanels();
            _suppressDirty = false;
            _formDirty = false;
        }

        private void UpdateStatusHint()
        {
            bool isEdit = _editing != null;
            _statusHint.Text = isEdit ? "编辑 MCP 服务器 - " + (_editing.Name ?? "") : "添加 MCP 服务器";
            _deleteBtn.Visibility = isEdit ? Visibility.Visible : Visibility.Collapsed;
            ApplySelectionHighlight();
        }

        /// <summary>列表有未保存修改时的切换守卫：确认放弃才继续。</summary>
        private bool ConfirmDiscardDirty()
        {
            if (!_formDirty) return true;
            var r = WinForms.MessageBox.Show(this, "表单有未保存的修改，放弃并继续？", "确认",
                WinForms.MessageBoxButtons.OKCancel, WinForms.MessageBoxIcon.Question);
            return r == WinForms.DialogResult.OK;
        }

        private void AttachDirtyTracking()
        {
            System.Windows.Controls.Control Hook(System.Windows.Controls.Control c)
            {
                if (c is TextBox tb) tb.TextChanged += (s, e) => { if (!_suppressDirty) _formDirty = true; };
                if (c is ComboBox cb) cb.SelectionChanged += (s, e) => { if (!_suppressDirty) _formDirty = true; };
                return c;
            }
            Hook(_nameBox); Hook(_commandBox); Hook(_argsBox); Hook(_envBox);
            Hook(_urlBox); Hook(_headersBox); Hook(_timeoutBox); Hook(_transportBox);
            _enabledSwitch.Checked += (s, e) => { if (!_suppressDirty) _formDirty = true; };
            _enabledSwitch.Unchecked += (s, e) => { if (!_suppressDirty) _formDirty = true; };
            _trustSwitch.Checked += (s, e) => { if (!_suppressDirty) _formDirty = true; };
            _trustSwitch.Unchecked += (s, e) => { if (!_suppressDirty) _formDirty = true; };
        }

        private void TrySave()
        {
            var target = _editing ?? _draft;
            var name = (_nameBox.Text ?? "").Trim();
            // 重名守卫（新增撞已有 / 编辑改名为他人名）：名称进入工具名 mcp__{名称}__，必须唯一
            if (_servers.Any(x => !ReferenceEquals(x, target)
                  && string.Equals((x.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)))
            {
                ShowFormError("名称 " + name + " 已被其他服务器使用");
                return;
            }
            var error = ApplyForm(target, _nameBox.Text, _transportBox.SelectedIndex == 1 ? "http" : "stdio",
                _commandBox.Text, _argsBox.Text, _envBox.Text, _urlBox.Text, _headersBox.Text,
                _timeoutBox.Text, _trustSwitch.IsChecked == true);
            if (error != null)
            {
                ShowFormError(error);
                return;
            }
            target.Enabled = _enabledSwitch.IsChecked == true;
            if (_editing == null)
            {
                // 新增转正：入列并保持编辑态（管理器语义——保存后留在窗口内，模型编辑同款）
                _servers.Add(target);
                _editing = target;
                _draft = null;
            }
            _formDirty = false;
            _changed = true;
            _errorText.Visibility = Visibility.Collapsed;
            try { _persist(); }
            catch (Exception ex) { ShowFormError("保存失败：" + ex.Message); }
            RebuildList();
            UpdateStatusHint();
        }

        private void TryDelete()
        {
            if (_editing == null) return;
            var name = (_editing.Name ?? "").Trim();
            if (WinForms.MessageBox.Show(this, "移除 MCP 服务器 " + (name.Length > 0 ? name : "(未命名)") + "？（重启后生效）", "确认",
                    WinForms.MessageBoxButtons.OKCancel, WinForms.MessageBoxIcon.Question) != WinForms.DialogResult.OK)
                return;
            _servers.Remove(_editing);
            _changed = true;
            try { _persist(); }
            catch (Exception ex) { ShowFormError("保存失败：" + ex.Message); }
            EnterAddMode();
            RebuildList();
        }

        private void ShowFormError(string error)
        {
            _errorText.Text = "✕ " + error;
            _errorText.Visibility = Visibility.Visible;
        }

        // ── 左栏列表（模型编辑树同款节点形态）──

        private void RebuildList()
        {
            _listStack.Children.Clear();
            _nodes.Clear();
            foreach (var srv in _servers)
            {
                var cfg = srv;
                var node = new System.Windows.Controls.Border
                {
                    Height = 30,
                    Margin = new Thickness(6, 0, 6, 2),
                    CornerRadius = new CornerRadius(6),
                    Background = WpfBrushes.Transparent,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Tag = "srv:" + (cfg.Name ?? "")
                };
                var sp = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 6, 0)
                };
                sp.Children.Add(new TextBlock
                {
                    Text = cfg.Name ?? "(未命名)",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                sp.Children.Add(new TextBlock
                {
                    Text = " · " + (string.Equals(cfg.Transport, "http", StringComparison.OrdinalIgnoreCase) ? "http" : "stdio")
                           + (cfg.Enabled ? "" : " · 已停用"),
                    FontSize = 11,
                    Foreground = TextTertiary,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                node.Child = sp;
                node.MouseLeftButtonUp += (s, e) =>
                {
                    if (ReferenceEquals(_editing, cfg)) return;
                    if (!ConfirmDiscardDirty()) return;
                    LoadServer(cfg);
                };
                node.MouseEnter += (s, e) => { if (!IsSelectedNode(node)) node.Background = HoverPill; };
                node.MouseLeave += (s, e) => { if (!IsSelectedNode(node)) node.Background = WpfBrushes.Transparent; };
                _nodes.Add(node);
                _listStack.Children.Add(node);
            }
            ApplySelectionHighlight();
        }

        private bool IsSelectedNode(System.Windows.Controls.Border node)
            => _editing != null && (string)node.Tag == "srv:" + (_editing.Name ?? "");

        private void ApplySelectionHighlight()
        {
            foreach (var node in _nodes)
                node.Background = IsSelectedNode(node) ? SelectedPill : WpfBrushes.Transparent;
        }

        private void OnMaximizeChanged(bool maximized)
        {
            if (_maxIcon != null)
                _maxIcon.Text = maximized ? "\u25A2" : "\u25A1";
        }

        private void SyncTransportPanels()
        {
            var isHttp = _transportBox != null && _transportBox.SelectedIndex == 1;
            if (_stdioCard != null) _stdioCard.Visibility = isHttp ? Visibility.Collapsed : Visibility.Visible;
            if (_httpCard != null) _httpCard.Visibility = isHttp ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── 纯逻辑：表单字段 → McpServerConfig（对话框保存 / guitest / 驱动共用真源，v3 未动）──

        /// <summary>校验并就地填充 target；返回 null=成功，非 null=给用户看的错误文案。
        /// 名称 ^[a-z0-9][a-z0-9-]{0,63}$（与 McpRegistry 注册侧同口径）；stdio 必填命令；
        /// http 必填 http(s) URL；args/env/headers 每行一项（env/headers 为 KEY=VALUE）；
        /// 超时钳 [5,600]。</summary>
        internal static string ApplyForm(McpServerConfig target,
            string name, string transport, string command, string argsText, string envText,
            string url, string headersText, string callTimeoutText, bool trust)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "名称不能为空";
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9][a-z0-9-]{0,63}$"))
                return "名称只允许小写字母/数字/连字符（≤64 字符，字母或数字开头）——它进入工具名 mcp__{名称}__{工具}";

            var isHttp = string.Equals((transport ?? "stdio").Trim(), "http", StringComparison.OrdinalIgnoreCase);
            command = (command ?? "").Trim();
            url = (url ?? "").Trim();
            if (isHttp)
            {
                if (url.Length == 0) return "HTTP 传输需要 URL（如 http://127.0.0.1:8080/mcp）";
                if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return "URL 必须以 http:// 或 https:// 开头";
            }
            else
            {
                if (command.Length == 0) return "stdio 传输需要可执行文件命令（如 node 或 C:\\path\\server.exe）";
            }

            var args = ParseLines(argsText);
            var env = ParseKeyValue(envText, "环境变量");
            if (env == null) return "环境变量格式：每行一条 KEY=VALUE";
            var headers = ParseKeyValue(headersText, "请求头");
            if (headers == null) return "请求头格式：每行一条 KEY=VALUE";

            int timeout;
            if (!int.TryParse((callTimeoutText ?? "").Trim(), out timeout)) timeout = 120;
            timeout = Math.Max(5, Math.Min(timeout, 600));

            target.Name = name;
            target.Transport = isHttp ? "http" : "stdio";
            target.Command = isHttp ? null : command;
            target.Args = isHttp ? null : args;
            target.Env = isHttp ? null : env;
            target.Url = isHttp ? url : null;
            target.Headers = isHttp ? headers : null;
            target.CallTimeoutSec = timeout;
            target.Trust = trust;
            return null;
        }

        private static List<string> ParseLines(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (var l in text.Replace("\r\n", "\n").Split('\n'))
            {
                var t = l.Trim();
                if (t.Length > 0) list.Add(t);
            }
            return list;
        }

        private static Dictionary<string, string> ParseKeyValue(string text, string what)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var l in ParseLines(text))
            {
                int eq = l.IndexOf('=');
                if (eq <= 0) return null;
                dict[l.Substring(0, eq).Trim()] = l.Substring(eq + 1).Trim();
            }
            return dict;
        }

        // ── 小件（ModelEditView 同源规格）──

        private static TextBlock MakeGroupLabel(string text) => new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
            Margin = new Thickness(4, 10, 0, 6)
        };

        private static System.Windows.Controls.Border MakeCard(StackPanel inner)
        {
            return new System.Windows.Controls.Border
            {
                Background = CardBg,
                BorderBrush = InputBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 0, 4),
                Child = inner
            };
        }

        /// <summary>开关行（模型编辑参数节「启用」同形态）：[标签90][FluentSwitch] + 行下说明文字。</summary>
        private UIElement MakeSwitchRow(string label, out FluentSwitch sw, string note)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6, 12, 2) };
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 90
            });
            sw = new FluentSwitch { VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(sw);
            var outer = new StackPanel();
            outer.Children.Add(row);
            outer.Children.Add(new TextBlock
            {
                Text = note,
                FontSize = 11,
                Foreground = TextTertiary,
                Margin = new Thickness(102, 2, 16, 4),
                TextWrapping = TextWrapping.Wrap
            });
            return outer;
        }

        /// <summary>页脚按钮（模型编辑 BuildFooterButtons 同款规格）：34 高 / 92 最小宽 / 圆角 8。</summary>
        private static Button MakeFooterButton(string text, bool primary, bool danger = false)
        {
            var btn = new Button
            {
                Content = text,
                Height = 34,
                MinWidth = 92,
                FontSize = 13,
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = primary ? AccentBrush : InputBg,
                Foreground = danger ? DangerRed
                    : primary ? System.Windows.Media.Brushes.White : TextPrimary,
                BorderBrush = danger ? DangerRed : InputBorder,
                BorderThickness = new Thickness(1),
            };
            ApplyRoundedButtonChrome(btn, new CornerRadius(8));
            return btn;
        }

        private static Button MakeSmallButton(string text)
        {
            var btn = new Button
            {
                Content = text,
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                Background = WpfBrushes.Transparent,
                Foreground = TextSecondary,
                BorderBrush = InputBorder,
                BorderThickness = new Thickness(1),
                FontSize = 12,
                Cursor = System.Windows.Input.Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyRoundedButtonChrome(btn, new CornerRadius(7));
            return btn;
        }

        /// <summary>标题三钮（模型编辑 BuildCaptionButton 同款）：22×22 圆 11，关闭钮 hover 红。</summary>
        private System.Windows.Controls.Border BuildCaptionButton(string glyph, bool isClose, Action onClick)
        {
            var icon = new TextBlock
            {
                Text = glyph,
                FontSize = 11,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            return BuildCaptionButton(icon, isClose, onClick);
        }

        private System.Windows.Controls.Border BuildCaptionButton(TextBlock icon, bool isClose, Action onClick)
        {
            var normal = WpfBrushes.Transparent;
            var hover = isClose ? SettingsTheme.CloseHoverBg : SettingsTheme.WindowBtnHover;
            var hoverFg = isClose ? System.Windows.Media.Brushes.White : TextPrimary;
            var btn = new System.Windows.Controls.Border
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(11),
                Background = normal,
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = "btn",
                VerticalAlignment = VerticalAlignment.Center,
                Child = icon
            };
            btn.MouseEnter += (s, e) => { btn.Background = hover; icon.Foreground = hoverFg; };
            btn.MouseLeave += (s, e) => { btn.Background = normal; icon.Foreground = TextPrimary; };
            btn.MouseLeftButtonDown += (s, e) => e.Handled = true;
            btn.MouseLeftButtonUp += (s, e) => onClick();
            return btn;
        }

        /// <summary>表单行：[标签90][输入 stretch]（ModelEditView.MakeFieldRow 同构，行距 12,6,12,6）。</summary>
        private UIElement MakeFieldRow(string label, Control input, string hint = null)
        {
            var outer = new StackPanel();
            var row = new Grid { Margin = new Thickness(12, 6, 12, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var lbl = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = TextSecondary,
                Width = 90,
            };
            bool multi = input is TextBox tb && tb.AcceptsReturn;
            lbl.VerticalAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center;
            if (multi) lbl.Margin = new Thickness(0, 8, 0, 0);
            row.Children.Add(lbl);
            input.Margin = new Thickness(0);
            input.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(input, 1);
            row.Children.Add(input);
            outer.Children.Add(row);
            if (!string.IsNullOrEmpty(hint))
                outer.Children.Add(new TextBlock
                {
                    Text = hint,
                    FontSize = 11,
                    Foreground = TextTertiary,
                    Margin = new Thickness(102, 2, 16, 4),
                    TextWrapping = TextWrapping.Wrap,
                });
            return outer;
        }

        private TextBox MakeTextBox(string text, bool multi = false)
        {
            var tb = new TextBox
            {
                Text = text,
                Height = multi ? 68 : InputHeight,
                VerticalContentAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center,
                FontSize = 12.5,
                Padding = new Thickness(8, multi ? 6 : 0, 8, multi ? 6 : 0),
                AcceptsReturn = multi,
            };
            if (multi)
            {
                tb.TextWrapping = TextWrapping.Wrap;
                tb.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
            StyleTextBox(tb);
            return tb;
        }

        /// <summary>ModelEditView.StyleTextBox 同款：不套自绘模板（会破坏输入契约），仅设属性。</summary>
        private static void StyleTextBox(TextBox tb)
        {
            tb.Background = InputBg;
            tb.BorderBrush = InputBorder;
            tb.BorderThickness = new Thickness(1);
            tb.Foreground = TextPrimary;
            tb.CaretBrush = AccentBrush;
            tb.SelectionBrush = new SolidColorBrush(FluentPalette.AccentSoft);
        }

        /// <summary>ModelEditView.StyleComboBox 同款：ItemContainerStyle 暗色化 + ComboThemeHelper。</summary>
        private static void StyleComboBox(ComboBox cb)
        {
            cb.Background = InputBg;
            cb.BorderBrush = InputBorder;
            cb.Foreground = TextPrimary;
            cb.BorderThickness = new Thickness(1);
            var itemStyle = new Style(typeof(ComboBoxItem));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, CardBg));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 8, 4)));
            itemStyle.Triggers.Add(new Trigger
            {
                Property = ComboBoxItem.IsMouseOverProperty,
                Value = true,
                Setters = { new Setter(Control.BackgroundProperty, HoverPill) }
            });
            itemStyle.Triggers.Add(new Trigger
            {
                Property = ComboBoxItem.IsSelectedProperty,
                Value = true,
                Setters = { new Setter(Control.BackgroundProperty, SelectedPill) }
            });
            cb.ItemContainerStyle = itemStyle;
            ComboThemeHelper.Apply(cb);
        }

        /// <summary>ModelEditView.ApplyRoundedButtonChrome 同款：Border 模板 + 禁用态 40% 透明。</summary>
        private static void ApplyRoundedButtonChrome(Button button, CornerRadius cornerRadius)
        {
            button.FocusVisualStyle = null;
            var border = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
            border.SetBinding(System.Windows.Controls.Border.BackgroundProperty, new Binding(nameof(Control.Background))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(System.Windows.Controls.Border.BorderBrushProperty, new Binding(nameof(Control.BorderBrush))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(System.Windows.Controls.Border.BorderThicknessProperty, new Binding(nameof(Control.BorderThickness))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, cornerRadius);
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(Control.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(Control.VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetBinding(FrameworkElement.MarginProperty, new Binding(nameof(Control.Padding))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var disabled = new Trigger { Property = Control.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.OpacityProperty, 0.4));
            template.Triggers.Add(disabled);
            button.Template = template;
        }

        // ── GuiTest 自检（本地列表隔离，不触真实 config；删除链有 MessageBox 交互不自检）──

        internal static string GuiTestSelfCheck()
        {
            try
            {
                // 纯逻辑四态（v1 以来不变）
                var probe = new McpServerConfig();
                var e1 = ApplyForm(probe, "Mock", "stdio", "C:\\m\\s.exe", "--flag\nsub arg", "K=V", "", "", "x", true);
                if (e1 == null) return "fail:name-regex-should-reject-uppercase";
                var e2 = ApplyForm(probe, "mock", "stdio", "C:\\m\\s.exe", "--flag\nsub arg", "K=V", "", "", "999", true);
                if (e2 != null) return "fail:valid " + e2;
                if (probe.Args.Count != 2 || probe.Env["K"] != "V" || probe.CallTimeoutSec != 600 || !probe.Trust)
                    return "fail:apply-fields args=" + probe.Args.Count;
                var e3 = ApplyForm(new McpServerConfig(), "mock", "http", "", "", "", "ftp://x", "", "120", false);
                if (e3 == null || !e3.Contains("http://")) return "fail:url-check";
                var e4 = ApplyForm(new McpServerConfig(), "mock", "stdio", "", "", "", "", "", "120", false);
                if (e4 == null) return "fail:cmd-check";

                // 管理器窗口：构造 + 编辑回填 + 程序化保存 + 新增 + 重名拒绝（本地列表 + no-op persist）
                var list = new List<McpServerConfig>
                {
                    new McpServerConfig { Name = "mock", Transport = "stdio", Command = "C:\\m\\s.exe", CallTimeoutSec = 45, Enabled = true }
                };
                int persisted = 0;
                using (var dlg = new McpServerDialog(list, () => persisted++, "mock"))
                {
                    if (dlg._nameBox.Text != "mock" || dlg._commandBox.Text != "C:\\m\\s.exe")
                        return "fail:edit-load name=" + dlg._nameBox.Text;
                    if (dlg._statusHint.Text == null || !dlg._statusHint.Text.Contains("编辑 MCP 服务器 - mock"))
                        return "fail:status-hint " + dlg._statusHint.Text;
                    dlg._timeoutBox.Text = "60";
                    dlg.TrySave();
                    if (list[0].CallTimeoutSec != 60 || persisted != 1 || dlg._formDirty)
                        return "fail:edit-save timeout=" + list[0].CallTimeoutSec + " persisted=" + persisted;

                    dlg.EnterAddMode();
                    if (dlg._statusHint.Text != "添加 MCP 服务器" || dlg._deleteBtn.Visibility == Visibility.Visible)
                        return "fail:add-mode";
                    dlg._nameBox.Text = "mock";   // 重名：必须被拒
                    dlg._commandBox.Text = "C:\\x.exe";
                    dlg.TrySave();
                    if (list.Count != 1 || persisted != 1 || dlg._errorText.Visibility != Visibility.Visible)
                        return "fail:dup-rejected count=" + list.Count;
                    dlg._nameBox.Text = "second";
                    dlg.TrySave();
                    if (list.Count != 2 || list[1].Name != "second" || persisted != 2)
                        return "fail:add-save count=" + list.Count;
                    if (!ReferenceEquals(dlg._editing, list[1]) || dlg._deleteBtn.Visibility != Visibility.Visible)
                        return "fail:add-promoted";
                }
                return "ok name-regex+valid+url+cmd+edit-load+save+dup+add";
            }
            catch (Exception ex)
            {
                return "fail:exception " + ex.Message;
            }
        }
    }
}

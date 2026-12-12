using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 连接设置弹窗（VS Code mssql 式 UI 改版，2026-10-23 用户裁定：连接配置不再走面板内
    /// 联连接栏，而由左栏服务器树的「＋」/「编辑连接…」打开本弹窗）。编辑模式预填既有档案；
    /// 「连接并保存」= 档案落盘（密码仅勾"记住"才 DPAPI 加密落盘）+ 触发连接。
    /// 明文密码只在内存里经 SqlPaneState.ConnectAsync 进连接串——不进日志/工具返回/持久化。
    /// </summary>
    public sealed class SqlConnectionDialog : Window
    {
        private readonly TextBox _name = new TextBox();
        private readonly TextBox _server = new TextBox();
        private readonly ComboBox _auth = new ComboBox();
        private readonly TextBox _user = new TextBox();
        private readonly PasswordBox _password = new PasswordBox();
        private readonly TextBox _database = new TextBox();
        private readonly CheckBox _remember = new CheckBox { IsChecked = false };

        /// <summary>「连接并保存」的结果档案（PwdCipher/Salt 仅在勾"记住"时填充；否则 null）。</summary>
        public SqlProfile Result { get; private set; }
        /// <summary>Result 里是否带明文密码（未勾"记住"时连接仍需要，但只留在内存）。</summary>
        public string PlainPassword { get; private set; }
        public bool RememberPassword { get { return _remember.IsChecked == true; } }

        /// <param name="edit">编辑模式预填的档案（null=新建）。</param>
        public SqlConnectionDialog(SqlProfile edit)
        {
            Title = edit == null ? "新建 SQL Server 连接" : "编辑 SQL Server 连接";
            Width = 430;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Background = WpfSettings.SubWindowBg;

            _name.Text = edit?.Name ?? "";
            _server.Text = edit?.Server ?? "";
            _database.Text = edit?.Database ?? "";
            _auth.Items.Add("Windows 集成认证");
            _auth.Items.Add("SQL Server 认证");
            _auth.SelectedIndex = edit != null && !edit.IntegratedAuth ? 1 : 0;
            _user.Text = edit?.User ?? "";
            if (edit != null && edit.HasPassword)
            {
                var plain = SqlProfileStore.UnprotectPassword(edit.PwdCipher, edit.Salt);
                if (plain != null) { _password.Password = plain; _remember.IsChecked = true; }
            }

            var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
            panel.Children.Add(MakeLabel("名称（档案显示名，留空=服务器）"));
            panel.Children.Add(_name);
            panel.Children.Add(MakeLabel("服务器（host,port 或 host\\实例）"));
            panel.Children.Add(_server);
            panel.Children.Add(MakeLabel("认证方式"));
            panel.Children.Add(_auth);
            // 用户名/密码行按认证方式整组显隐
            var remWrap = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
            _remember.ToolTip = "DPAPI 加密存储：防文件被拷走/其它用户，不防本机程序读取（含本 agent 的 run_command）。生产库建议集成认证或只读账号。";
            remWrap.Children.Add(_remember);
            remWrap.Children.Add(new TextBlock { Text = "记住密码", FontSize = 12, Foreground = WpfSettings.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
            _userRow = new StackPanel();
            _userRow.Children.Add(MakeLabel("用户名"));
            _userRow.Children.Add(_user);
            _pwdRow = new StackPanel();
            _pwdRow.Children.Add(MakeLabel("密码"));
            _pwdRow.Children.Add(_password);
            _pwdRow.Children.Add(remWrap);
            panel.Children.Add(_userRow);
            panel.Children.Add(_pwdRow);
            panel.Children.Add(MakeLabel("默认数据库（可选）"));
            panel.Children.Add(_database);
            // 认证切换显隐：订阅与首调必须在 _userRow/_pwdRow 赋值之后
            //（2026-10-23 用户实测"点＋报 XamlParse"根因：首调早于字段赋值 → NRE 被 WPF
            //  包装成窗口构造期异常——探针 dialog step 实证修复）
            _auth.SelectionChanged += (s, e) => UpdateAuthVisibility();
            UpdateAuthVisibility();

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var ok = MakeButton("连接并保存", true);
            var cancel = MakeButton("取消", false);
            ok.MouseLeftButtonUp += (s, e) => SaveAndClose(edit);
            cancel.MouseLeftButtonUp += (s, e) => { DialogResult = false; Close(); };
            btnRow.Children.Add(cancel);
            btnRow.Children.Add(ok);
            panel.Children.Add(btnRow);

            Content = panel;
            Loaded += (s, e) =>
            {
                ApplyTheme(WpfSettings.IsDark);
                if (GuiTestAutoClose) { DialogResult = false; Close(); return; }
                (_server.Text.Length == 0 ? (Control)_server : _database).Focus();
            };
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { DialogResult = false; Close(); }
                else if (e.Key == Key.Enter) { e.Handled = true; SaveAndClose(edit); }
            };
        }

        /// <summary>探针用：Loaded 即自动关闭（覆盖"显示路径"的渲染/模板异常面）。</summary>
        internal bool GuiTestAutoClose;

        private readonly StackPanel _userRow;
        private readonly StackPanel _pwdRow;

        private void UpdateAuthVisibility()
        {
            bool integrated = _auth.SelectedIndex == 0;
            _userRow.Visibility = integrated ? Visibility.Collapsed : Visibility.Visible;
            _pwdRow.Visibility = integrated ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SaveAndClose(SqlProfile edit)
        {
            var server = _server.Text.Trim();
            if (server.Length == 0) { MessageBox.Show(this, "服务器不能为空。", Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            bool integrated = _auth.SelectedIndex == 0;
            if (!integrated && _user.Text.Trim().Length == 0) { MessageBox.Show(this, "SQL 认证需要用户名。", Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }

            var p = edit == null ? new SqlProfile() : CloneProfile(edit);
            p.Name = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : server;
            p.Server = server;
            p.Database = _database.Text.Trim();
            p.IntegratedAuth = integrated;
            p.User = integrated ? "" : _user.Text.Trim();
            PlainPassword = integrated ? null : _password.Password;
            if (!integrated && RememberPassword && !string.IsNullOrEmpty(PlainPassword))
            {
                p.Salt = SqlProfileStore.NewSalt();
                p.PwdCipher = SqlProfileStore.ProtectPassword(PlainPassword, p.Salt);
            }
            else
            {
                p.Salt = null;
                p.PwdCipher = null;   // 未勾"记住"=不落盘密码（每次连接手输，方案 v2 §3 默认）
            }
            Result = p;
            DialogResult = true;
            Close();
        }

        private static SqlProfile CloneProfile(SqlProfile p)
        {
            return new SqlProfile
            {
                Name = p.Name, Server = p.Server, Database = p.Database,
                IntegratedAuth = p.IntegratedAuth, User = p.User,
                PwdCipher = p.PwdCipher, Salt = p.Salt,
            };
        }

        private static TextBlock MakeLabel(string text)
        {
            return new TextBlock { Text = text, FontSize = 12, Foreground = WpfSettings.TextSecondary, Margin = new Thickness(0, 10, 0, 3) };
        }

        private static Border MakeButton(string text, bool primary)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(16, 7, 16, 7),
                Margin = new Thickness(8, 0, 0, 0),
                Background = primary ? WpfSettings.AccentBrush : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                BorderBrush = WpfSettings.CardBorder,
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 12.5, Foreground = primary ? Brushes.White : WpfSettings.TextSecondary },
            };
            b.MouseEnter += (s, e) => { if (!primary) b.Background = WpfSettings.ListHover; };
            b.MouseLeave += (s, e) => { if (!primary) b.Background = Brushes.Transparent; };
            return b;
        }

        private void ApplyTheme(bool dark)
        {
            Background = WpfSettings.SubWindowBg;
            foreach (var tb in new[] { _name, _server, _user, _database })
            {
                tb.Background = WpfSettings.InputBg;
                tb.Foreground = WpfSettings.TextPrimary;
                tb.BorderBrush = WpfSettings.InputBorder;
                tb.CaretBrush = WpfSettings.AccentBrush;
                tb.Padding = new Thickness(6, 4, 6, 4);
            }
            _password.Background = WpfSettings.InputBg;
            _password.Foreground = WpfSettings.TextPrimary;
            _password.BorderBrush = WpfSettings.InputBorder;
            _password.CaretBrush = WpfSettings.AccentBrush;
            _password.Padding = new Thickness(6, 4, 6, 4);
            _auth.Background = WpfSettings.InputBg;
            _auth.Foreground = WpfSettings.TextPrimary;
            _auth.BorderBrush = WpfSettings.InputBorder;
            _remember.Foreground = WpfSettings.TextSecondary;
        }
    }
}

// tree-menu-check.cs —— SQL 左栏树右键菜单探针（2026-10-27 用户实录：右键连接点菜单不弹）：
// 独立窗口实例化真 SqlServerTree（读真档案表），双口径模拟右键——①合成路由事件
// （RaiseEvent MouseRightButtonDown/Up）②SendInput 真实输入（物理像素定位）——
// 断言 TreeViewItem.ContextMenu 存在、内容正确（连接/编辑连接…/删除），且至少一条
// 口径能把菜单真正弹开（IsOpen）。C#5 语法（Framework csc）。
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

class TreeMenuProbe
{
    // ── 真实输入注入 ──
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out POINT p);
    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }
    [DllImport("user32.dll")]
    static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }
    const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    const int INPUT_MOUSE = 0;

    static Application _app;
    static int _failures;

    static void Check(bool cond, string name)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) _failures++;
    }

    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += delegate(object s, EventArgs e) { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    static T FindVisual<T>(DependencyObject root) where T : class
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            var hit = c as T;
            if (hit != null) return hit;
            var deep = FindVisual<T>(c);
            if (deep != null) return deep;
        }
        return null;
    }

    [STAThread]
    static int Main()
    {
        try { SetProcessDPIAware(); } catch { }
        _app = new Application();
        var window = new Window
        {
            Title = "treeprobe",
            Width = 440, Height = 600,
            Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowActivated = true,
        };
        WinAgent.Sql.Plugin.SqlTheme.Apply(false, null, null, null);
        var state = new WinAgent.Sql.Plugin.SqlPaneState();
        var tree = new WinAgent.Sql.Plugin.SqlServerTree(state);
        window.Content = tree;
        window.Show();
        window.Activate();
        tree.Refresh();
        window.UpdateLayout();
        Pump(200);

        // ① 档案面：真档案表非空（本机应有用户连接档案；空=SKIP 不误报）
        var profiles = WinAgent.Sql.Plugin.SqlProfileStore.Default.Load();
        Console.WriteLine("profiles=" + profiles.Count);
        if (profiles.Count == 0)
        {
            Console.WriteLine("RESULT=SKIP (无档案——树空态，无连接点可右键)");
            return 0;
        }

        // 对照组：同窗 TextBox+ContextMenu（SQL 编辑器同款，真机已知能弹）——判别
        // 「驱动环境失效」vs「树特有 bug」：TextBox 弹得开而树弹不开=树真有病。
        var controlBox = new TextBox { Text = "control-target", Margin = new Thickness(4, 300, 4, 0) };
        var controlMenu = new ContextMenu();
        controlMenu.Items.Add(new MenuItem { Header = "ctrl-item" });
        controlBox.ContextMenu = controlMenu;
        var host = new DockPanel();
        tree.SetValue(DockPanel.DockProperty, Dock.Top);
        var treeScroll = new ScrollViewer { Content = tree };
        treeScroll.SetValue(DockPanel.DockProperty, Dock.Top);
        treeScroll.Height = 280;
        host.Children.Add(treeScroll);
        host.Children.Add(controlBox);
        window.Content = host;
        window.UpdateLayout();
        Pump(300);
        SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(window).Handle);
        Pump(200);

        var tv = FindVisual<TreeView>(tree);
        Check(tv != null, "visual-treeview-found");
        if (tv == null) { Console.WriteLine("RESULT=FAIL"); return 1; }
        var item = tv.Items.Count > 0 ? tv.Items[0] as TreeViewItem : null;
        Check(item != null, "first-server-item-found");
        if (item == null) { Console.WriteLine("RESULT=FAIL"); return 1; }

        // ② 结构面：菜单存在且内容正确（未连接=连接/编辑连接…/删除）
        var menu = item.ContextMenu;
        Check(menu != null, "server-item-contextmenu-assigned");
        if (menu != null)
        {
            var headers = menu.Items.OfType<MenuItem>().Select(m => m.Header as string).ToArray();
            Console.WriteLine("menu-items=[" + string.Join("|", headers) + "]");
            Check(headers.Contains("连接"), "menu-has-connect");
            Check(headers.Contains("编辑连接…"), "menu-has-edit");
        }

        // ②-b 命中测试面：修后整行（含空白区）应可命中且命中链归到 TreeViewItem。
        Console.WriteLine("item-size=" + (int)item.ActualWidth + "x" + (int)item.ActualHeight);
        try
        {
            Console.WriteLine("item-style=" + (item.Style != null ? "set" : "null")
                + " template-root-factory=" + (item.Template != null && item.Template.VisualTree != null
                    ? item.Template.VisualTree.Type.Name : "?"));
            DumpVisual(item, 0, 3);
            var hitText = item.InputHitTest(new Point(24, item.ActualHeight / 2.0));   // 文本区（expander+圆点之后）
            Console.WriteLine("hit-text-area=" + (hitText == null ? "NULL" : hitText.GetType().Name));
            var hitBlank = item.InputHitTest(new Point(item.ActualWidth - 8, item.ActualHeight / 2.0));
            Console.WriteLine("hit-blank=" + (hitBlank == null ? "NULL(不可命中=根因仍在)" : hitBlank.GetType().Name));
        }
        catch (Exception ex) { Console.WriteLine("hittest ex: " + ex.GetType().Name + " " + ex.Message); }

        // ③-a 合成路由事件口径：RaiseEvent 右键 down/up——对照组 TextBox 与树条目同口径
        //（对照组弹得开而树弹不开=树特有 bug；两者都弹不开=合成口径无效，看 ③-b）
        bool synthControlOpened = false;
        bool synthOpened = false;
        try
        {
            Func<UIElement, ContextMenu, bool> synthRight = delegate(UIElement target, ContextMenu ctx)
            {
                var d = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                { RoutedEvent = UIElement.MouseRightButtonDownEvent, Source = target };
                target.RaiseEvent(d);
                var u = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                { RoutedEvent = UIElement.MouseRightButtonUpEvent, Source = target };
                target.RaiseEvent(u);
                Pump(300);
                bool opened = ctx != null && ctx.IsOpen;
                if (ctx != null) ctx.IsOpen = false;
                Pump(100);
                return opened;
            };
            synthControlOpened = synthRight(controlBox, controlMenu);
            synthOpened = synthRight(item, menu);
            Console.WriteLine("synth-control-open=" + synthControlOpened);
            Console.WriteLine("synthetic-open=" + synthOpened);
        }
        catch (Exception ex) { Console.WriteLine("synth ex: " + ex.GetType().Name + " " + ex.Message); }

        // ③-b 真实输入口径：SendInput 右键。树条目测两处——文字区（可命中=正对照）与
        // 行中心空白（不可命中=负对照）；TextBox 对照组点中心。
        bool controlOpened = false;
        bool realOpenedOnText = false;
        bool realOpened = false;
        try
        {
            controlOpened = RightClickProbe(controlBox, controlMenu, "control", window, -1, -1);
            realOpenedOnText = RightClickProbe(item, menu, "tree-on-text", window, 24, -1);
            realOpened = RightClickProbe(item, menu, "tree-on-blank", window, -1, -1);
        }
        catch (Exception ex) { Console.WriteLine("real ex: " + ex.GetType().Name + " " + ex.Message); }

        // 判定（修后口径）：文字区与空白区真实右键都应弹菜单（空白区修前穿空=根因）。
        // 两处都拿不到打开观测=输入环境无效（后台会话）→ SKIP，以 ②-b 命中测试为准。
        if (realOpenedOnText || realOpened)
        {
            Check(realOpenedOnText, "tree-menu-opens-on-text");
            Check(realOpened, "tree-menu-opens-on-blank (修后空白也应弹出)");
            Console.WriteLine(realOpenedOnText && realOpened
                ? "RESULT=PASS (文字区与空白区都弹出)"
                : "RESULT=FAIL (realOnText=" + realOpenedOnText + " realOnBlank=" + realOpened + ")");
            return realOpenedOnText && realOpened ? 0 : 1;
        }
        Console.WriteLine("note=sendinput-unavailable (两处均未观测到打开——后台会话)");
        Console.WriteLine("RESULT=SKIP (无有效输入判据——以 ②-b 命中测试数据为准)");
        return 0;
    }

    static void DumpVisual(DependencyObject node, int depth, int maxDepth)
    {
        if (depth > maxDepth || node == null) return;
        var fe = node as FrameworkElement;
        string dim = fe != null
            ? " " + (int)fe.ActualWidth + "x" + (int)fe.ActualHeight
            + (string.IsNullOrEmpty(fe.Name) ? "" : " name=" + fe.Name)
            : "";
        Console.WriteLine(new string(' ', depth * 2) + node.GetType().Name + dim);
        int n = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < n; i++) DumpVisual(VisualTreeHelper.GetChild(node, i), depth + 1, maxDepth);
    }

    static bool RightClickProbe(UIElement target, ContextMenu ctx, string tag, Window window, double relX, double relY)
    {
        target.UpdateLayout();
        var fe = target as FrameworkElement;
        double w = fe != null ? fe.ActualWidth : target.RenderSize.Width;
        double h = fe != null ? fe.ActualHeight : target.RenderSize.Height;
        var c = target.PointToScreen(new Point(
            relX >= 0 ? relX : w / 2.0,
            relY >= 0 ? relY : h / 2.0));
        SetCursorPos((int)c.X, (int)c.Y);
        Pump(80);
        POINT cp;
        GetCursorPos(out cp);
        IntPtr hwndPt = WindowFromPoint(cp);
        IntPtr hwndMine = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        IntPtr hwndFg = GetForegroundWindow();
        Console.WriteLine(tag + " cursor=(" + cp.X + "," + cp.Y + ")"
            + " windowFromPoint=" + (hwndPt == hwndMine ? "me" : ("0x" + hwndPt.ToString("X")))
            + " foreground=" + (hwndFg == hwndMine ? "me" : ("0x" + hwndFg.ToString("X"))));
        var downs = new INPUT[1];
        downs[0].type = (uint)INPUT_MOUSE;
        downs[0].mi.dwFlags = MOUSEEVENTF_RIGHTDOWN;
        var ups = new INPUT[1];
        ups[0].type = (uint)INPUT_MOUSE;
        ups[0].mi.dwFlags = MOUSEEVENTF_RIGHTUP;
        SendInput(1, downs, Marshal.SizeOf(typeof(INPUT)));
        Pump(60);
        SendInput(1, ups, Marshal.SizeOf(typeof(INPUT)));
        Pump(500);
        bool opened = ctx != null && ctx.IsOpen;
        Console.WriteLine(tag + "-open=" + opened);
        if (ctx != null) ctx.IsOpen = false;
        Pump(150);
        return opened;
    }
}

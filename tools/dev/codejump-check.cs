// codejump-check.cs —— 断言驱动：会话界面点击 code 卡文字不得引起列表滚动（修复验收）
// 方案/协议：docs/plans/2026-10-07-code-card-click-jump-fix.md §5（先红后绿：未修复时
// C1-C4/C8 应 FAIL、C5-C7 应 PASS；修复后全 PASS）。
//
// 环境限制：本机无交互桌面（GetForegroundWindow=0，PostMessage 合成鼠标进不了 WPF
// 输入管线，已实证），故全部用程序化刺激：Keyboard.Focus / Focus() 与鼠标点击的
// 获焦效果等价（FrameworkElement.OnGotFocus→BringIntoView 与获焦方式无关）。
// Pump 用 Background 级 DispatcherTimer——ApplicationIdle 级操作（如
// ScrollToEndAfterFinalize 末腿）不会执行，断言不依赖 idle 级工作；需要时用 PumpIdle。
//
// 探针设计（评审 C）：viewer 级 handledEventsToo:true 的 bring 日志仅诊断输出——
// Handled 不终止路由，修复后它仍会看到事件，做断言必误报。二元断言信号 =
// 被测 ChatMessageView 实例上的 handledEventsToo:false 探针（修复前可见转发事件、
// 修复后不可见）+ dV==0 + 无 ScrollChanged。
// 编译运行口径同 run-driver.ps1（Framework csc，C#5 语法：禁 $"", ?., out var）。
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;
using WinAgent.Core.Services;

class CodeJumpCheck
{
    static int failures;
    static void Check(bool cond, string name, string detail)
    {
        if (cond) Console.WriteLine("PASS " + name + (detail == null ? "" : "  " + detail));
        else { Console.WriteLine("FAIL " + name + (detail == null ? "" : "  " + detail)); failures++; }
    }
    static string F(double v) { return v.ToString("F1"); }

    static Window _win;
    static ChatHostControl _host;
    static ScrollViewer _viewer;
    static Button _focusHelper;   // 场景间承接焦点的隐形按钮（见 Defocus）

    // ── 探针状态 ──
    static int _bringFires;      // ChatMessageView 实例探针（handledEventsToo:false）命中数
    static int _scrollFires;     // viewer ScrollChanged（带实际位移/Extent 变化）计数
    static double _dVMax;        // 单场景最大竖向位移
    static int _diagBringLogs;   // viewer 级诊断日志（不断言）
    static readonly List<string> _diag = new List<string>();

    static void ResetProbes()
    {
        _bringFires = 0; _scrollFires = 0; _dVMax = 0; _diagBringLogs = 0; _diag.Clear();
    }

    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer(DispatcherPriority.Background);
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.Tick += delegate { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    static void PumpIdle()
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
        t.Interval = TimeSpan.FromMilliseconds(120);
        t.Tick += delegate { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    static ScrollViewer FindScrollViewer(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            var sv = child as ScrollViewer;
            if (sv != null) return sv;
            var deep = FindScrollViewer(child);
            if (deep != null) return deep;
        }
        return null;
    }

    static ListBox FindListBox(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            var lb = child as ListBox;
            if (lb != null) return lb;
            var deep = FindListBox(child);
            if (deep != null) return deep;
        }
        return null;
    }

    static T FindByText<T>(DependencyObject root, Func<T, string> text, string needle) where T : class
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            var asT = child as T;
            if (asT != null && (text(asT) ?? string.Empty).Contains(needle)) return asT;
            var deep = FindByText<T>(child, text, needle);
            if (deep != null) return deep;
        }
        return null;
    }

    // 自 editor 向上找消息根（ChatMessageView，internal 类型按名匹配，避免反射）。
    // 用 DependencyObject 走链：BlockUIContainer 内嵌元素的视觉链会经过 RTB 内部
    // 非 FrameworkElement 的 Visual 节点，强转 FrameworkElement 会断链。
    static FrameworkElement FindMessageRoot(FrameworkElement el)
    {
        DependencyObject cur = el;
        while (cur != null)
        {
            if (cur.GetType().Name == "ChatMessageView") return cur as FrameworkElement;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    // 场景间把焦点移到隐形辅助按钮，保证下一场景是真实的焦点迁移。Keyboard.Focus(null)
    // 只清键盘焦点、逻辑焦点(IsFocused)仍在原编辑器上，再聚焦不触发 GotFocus→
    // BringIntoView，断言退化为假通过；Focus(窗口) 又会被 FocusManager 弹回原元素。
    // 辅助按钮必须真实可聚焦且在消息列表之外。
    static void Defocus()
    {
        Keyboard.Focus(_focusHelper);
        Pump(150);
    }

    // 元素在 viewer 坐标系（可视区）的矩形：Y<0 = 在视口上方之外
    static Rect RectInViewer(FrameworkElement el)
    {
        var p = el.TransformToAncestor(_viewer).Transform(new Point(0, 0));
        return new Rect(p.X, p.Y, el.ActualWidth, el.ActualHeight);
    }

    static void OnViewerScroll(object s, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.VerticalChange) > 0.05 || Math.Abs(e.HorizontalChange) > 0.05
            || Math.Abs(e.ExtentHeightChange) > 0.05)
        {
            _scrollFires++;
            _dVMax = Math.Max(_dVMax, Math.Abs(e.VerticalChange));
        }
    }

    static void OnViewerBringDiag(object s, RequestBringIntoViewEventArgs e)
    {
        if (_diagBringLogs < 4)
        {
            _diagBringLogs++;
            _diag.Add(string.Format("viewer saw bring: target={0} rect={1}",
                e.TargetObject == null ? "null" : e.TargetObject.GetType().Name,
                e.TargetRect.IsEmpty ? "empty" : e.TargetRect.ToString()));
        }
    }

    // 统一聚焦场景：setup 完成并 pump 后调用；断言聚焦成功 + 消息根探针零命中 + 零滚动
    static void FocusAndAssert(string name, FrameworkElement editor)
    {
        var msgRoot = FindMessageRoot(editor);
        Check(msgRoot != null, name + ":msgroot-found", msgRoot == null ? "ChatMessageView ancestor not found" : null);

        ResetProbes();
        // 二元探针：挂在消息根实例上、handledEventsToo=false——抑制处理器在构造器先注册，
        // 事件被其置 Handled 后本探针不可见（修复后=0）；修复前转发的"幻影矩形"事件未被
        // 处理、必经此节点（修复前>0）。
        RoutedEventHandler probe = null;
        if (msgRoot != null)
        {
            probe = delegate { _bringFires++; };
            msgRoot.AddHandler(FrameworkElement.RequestBringIntoViewEvent, probe, false);
        }

        double v0 = _viewer.VerticalOffset;
        bool focusedBefore = editor is TextBoxBase && ((TextBoxBase)(object)editor).IsKeyboardFocused;
        bool focusOk = false;
        var fe = editor as TextBoxBase;
        if (fe != null) focusOk = fe.Focus(); else focusOk = ((FrameworkElement)editor).Focus();
        Keyboard.Focus((IInputElement)editor);
        Pump(700);

        bool focused = editor is TextBoxBase && ((TextBoxBase)(object)editor).IsKeyboardFocused;
        Check(focused, name + ":focused",
            focused ? (focusedBefore ? "note:already-focused-before" : null)
                    : string.Format("focus not established (Focus()={0}, FocusedElement={1}, IsVisible={2}, Focusable={3})",
                        focusOk,
                        Keyboard.FocusedElement == null ? "null" : Keyboard.FocusedElement.GetType().Name,
                        ((UIElement)editor).IsVisible, ((UIElement)editor).Focusable));
        Check(_bringFires == 0, name + ":bring-suppressed",
            "messageRoot probe fires=" + _bringFires);
        Check(_scrollFires == 0 && Math.Abs(_viewer.VerticalOffset - v0) < 0.05,
            name + ":no-list-scroll",
            string.Format("dV={0} scrollEvents={1} dVmax={2}", F(_viewer.VerticalOffset - v0), _scrollFires, F(_dVMax)));
        foreach (var d in _diag) Console.WriteLine("    diag: " + d);

        if (msgRoot != null && probe != null)
            msgRoot.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent, probe);
    }

    // 滚到"目标下缘被视口裁切"：卡顶露出 peekPx，其余在视口下方。返回是否达成。
    static bool ClipBottom(FrameworkElement el, double peekPx)
    {
        var r = RectInViewer(el);
        double target = r.Y - (_viewer.ViewportHeight - peekPx);   // 卡顶需上移量
        _viewer.ScrollToVerticalOffset(_viewer.VerticalOffset + target);
        Pump(400);
        var r2 = RectInViewer(el);
        return r2.Y >= -0.5 && r2.Y < _viewer.ViewportHeight && r2.Bottom > _viewer.ViewportHeight + 2;
    }

    static string LongMd()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 8; i++)
            sb.AppendLine("这是代码块之前的第 " + (i + 1) + " 段说明文字，用来把内容撑出视口高度。");
        sb.AppendLine();
        sb.AppendLine("```csharp");
        sb.AppendLine("public static void Main()");
        sb.AppendLine("{");
        sb.AppendLine("    Console.WriteLine(\"hello world\");");
        sb.AppendLine("    for (int i = 0; i < 100; i++)");
        sb.AppendLine("    {");
        sb.AppendLine("        Console.WriteLine(\"line \" + i);");
        sb.AppendLine("        Console.WriteLine(\"more \" + i);");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine("```");
        sb.AppendLine();
        for (int i = 0; i < 3; i++)
            sb.AppendLine("这是代码块之后的第 " + (i + 1) + " 段收尾文字。");
        return sb.ToString();
    }

    static string ToolResult(int lines)
    {
        var sb = new System.Text.StringBuilder("TOOLRESULT-MARKER 首行");
        for (int i = 0; i < lines; i++)
            sb.AppendLine().Append("结果第 ").Append(i + 1).Append(" 行：一些工具输出内容，占位高度用。");
        return sb.ToString();
    }

    [STAThread]
    static int Main()
    {
        if (Application.Current == null) new Application();
        AppLogger.UseCustomLogPath(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "codejump-check.log"));

        _host = new ChatHostControl { AttachStickyCollapse = true };
        _host.ApplyAppearance(new ChatAppearanceSettings());
        _focusHelper = new Button { Focusable = true, Width = 1, Height = 1, Opacity = 0.01 };
        var rootGrid = new Grid();
        rootGrid.Children.Add(_host);
        rootGrid.Children.Add(_focusHelper);
        _win = new Window
        {
            Title = "codejump-check",
            Width = 760,
            Height = 460,
            Content = rootGrid,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 80, Top = 80
        };

        try
        {
            _win.Show();
            Pump(700);

            // ══ 基础会话（定稿：RTB + BlockUIContainer 嵌套 TextBox 代码卡）══
            _host.AddMessage(new MessageItem { Role = MessageRole.User, RawMarkdown = "给个示例代码" });
            _host.AddMessage(new MessageItem { Role = MessageRole.Assistant, RawMarkdown = LongMd() });
            _host.FinalizeLastMessage();
            Pump(700);
            PumpIdle();

            _viewer = FindScrollViewer(_host);
            var lb = FindListBox(_host);
            Check(_viewer != null, "setup:viewer-found", null);
            Check(lb != null, "setup:listbox-found", null);
            if (_viewer == null || lb == null) return 1;

            // viewer 常驻探针（诊断 + 滚动计数）
            _viewer.AddHandler(FrameworkElement.RequestBringIntoViewEvent,
                new RequestBringIntoViewEventHandler(OnViewerBringDiag), true);
            _viewer.ScrollChanged += OnViewerScroll;

            var codeBox = FindByText<TextBox>(_host, delegate(TextBox b) { return b.Text; }, "Console.WriteLine");
            var userRtb = FindByText<RichTextBox>(_host,
                delegate(RichTextBox r)
                {
                    return r.Document == null ? "" : new System.Windows.Documents.TextRange(
                        r.Document.ContentStart, r.Document.ContentEnd).Text;
                }, "给个示例代码");
            Check(codeBox != null, "setup:codebox-found", null);
            Check(userRtb != null, "setup:userrtb-found", null);
            if (codeBox == null || userRtb == null) return 1;

            Check(_viewer.ScrollableHeight > 10, "setup:scrollable",
                "scrollable=" + F(_viewer.ScrollableHeight) + "（内容不足会让后续断言恒真）");

            // ── C1 定稿代码卡（Wrap 态）贴底聚焦 ──
            _viewer.ScrollToEnd();
            Pump(400);
            Defocus();
            FocusAndAssert("C1-code-focus-bottom-wrap", codeBox);

            // ── C2 同卡下缘裁切位聚焦（几何前置断言）──
            bool clipped = ClipBottom(codeBox, 60);
            Check(clipped, "C2-setup:card-clipped",
                string.Format("rect={0} viewportH={1}", RectInViewer(codeBox), F(_viewer.ViewportHeight)));
            if (clipped) { Defocus(); FocusAndAssert("C2-code-focus-clipped-wrap", codeBox); }

            // ── C2b NoWrap 态（查因同形态）裁切位聚焦 ──
            codeBox.TextWrapping = TextWrapping.NoWrap;
            Pump(300);
            clipped = ClipBottom(codeBox, 60);
            Check(clipped, "C2b-setup:card-clipped-nowrap", null);
            if (clipped) { Defocus(); FocusAndAssert("C2b-code-focus-clipped-nowrap", codeBox); }
            codeBox.TextWrapping = TextWrapping.Wrap;
            Pump(300);

            // ── C3 用户消息 RTB 滚出视口上方后聚焦（原 dV=-68.8 路径）──
            _viewer.ScrollToEnd();
            Pump(400);
            var ur = RectInViewer(userRtb);
            Check(ur.Bottom < -0.5, "C3-setup:userrtb-above-viewport",
                string.Format("rect={0}（须整体在视口上方之外）", ur));
            if (ur.Bottom < -0.5) { Defocus(); FocusAndAssert("C3-userrtb-focus-above-viewport", userRtb); }

            // ── C8 缩放 1.25 贴底聚焦（坐标变换最敏感变体）──
            _host.SetZoom(1.25);
            Pump(500);
            Check(_viewer.ScrollableHeight > 10, "C8-setup:scrollable-zoom",
                "scrollable=" + F(_viewer.ScrollableHeight));
            // 缩放/滚动过程中消息子树可能被重建（实测旧引用 IsVisible=False），重查新鲜引用
            var codeBoxZ = FindByText<TextBox>(_host, delegate(TextBox b) { return b.Text; }, "Console.WriteLine");
            Check(codeBoxZ != null, "C8-setup:codebox-refound", null);
            _viewer.ScrollToEnd();
            Pump(400);
            Defocus();
            if (codeBoxZ != null) FocusAndAssert("C8-code-focus-bottom-zoom125", codeBoxZ);
            _host.SetZoom(1.0);
            Pump(400);
            // 后续场景一律重查（缩放复位后子树又可能重建）
            codeBox = FindByText<TextBox>(_host, delegate(TextBox b) { return b.Text; }, "Console.WriteLine");

            // ── C5 合法滚动守卫：直调滚动必须仍工作；ScrollIntoView（ListBoxItem 层请求）不得被误吞 ──
            ResetProbes();
            _viewer.ScrollToVerticalOffset(30);
            Pump(300);
            Check(_scrollFires > 0, "C5:direct-scroll-works",
                "scrollEvents=" + _scrollFires + "（ScrollToVerticalOffset 应触发 ScrollChanged）");

            _viewer.ScrollToEnd();
            Pump(300);
            var firstContainer = lb.ItemContainerGenerator.ContainerFromItem(lb.Items[0]) as FrameworkElement;
            Check(firstContainer != null, "C5:container-found", null);
            if (firstContainer != null)
            {
                double vBefore = _viewer.VerticalOffset;
                lb.SelectedItem = lb.Items[0];
                lb.ScrollIntoView(lb.Items[0]);
                Pump(600);
                var fc = RectInViewer(firstContainer);
                Check(_viewer.VerticalOffset < vBefore - 1 || fc.Y > -1.0,
                    "C5:scrollintoview-not-suppressed",
                    string.Format("V {0}->{1} firstItemY={2}（列表级滚入视口必须仍生效）",
                        F(vBefore), F(_viewer.VerticalOffset), F(fc.Y)));
            }

            // ── C6 代码卡 TextBox IsTabStop == false ──
            Check(!codeBox.IsTabStop, "C6:codebox-not-tabstop",
                "IsTabStop=" + codeBox.IsTabStop + "（对齐其余只读编辑器，封死 Tab 聚焦无滚入死角）");

            // ══ C4 工具卡场景（Timeline 工具卡结果 TextBox，expanded 外观）══
            // 构造前置（评审 C）：ToolCardExpandMode=expanded（collapsed 折叠态不建正文）+
            // CollapseWorkProcess=false（防过程块折进折叠行）+ 工具调用先于 Finalize。
            var toolAppearance = new ChatAppearanceSettings
            {
                ToolCardExpandMode = "expanded",
                CollapseWorkProcess = false
            };
            _host.ClearMessages();
            Pump(300);
            _host.AddMessage(new MessageItem { Role = MessageRole.User, RawMarkdown = "读一下文件" });
            _host.AddMessage(new MessageItem { Role = MessageRole.Assistant, RawMarkdown = "" });
            _host.ApplyAppearance(toolAppearance);
            Pump(300);
            _host.AppendTimelineTool("call-c4", "fs_read_file", "{\"path\":\"a.txt\"}");
            Pump(500);
            _host.UpdateLastTimelineTool(ToolResult(30), false);
            Pump(900);   // UpdateLastTimelineTool 内部 ScrollToEnd，落定后再重定位

            var toolBox = FindByText<TextBox>(_host, delegate(TextBox b) { return b.Text; }, "TOOLRESULT-MARKER");
            Check(toolBox != null, "C4-setup:toolbox-found",
                toolBox == null ? "工具卡结果 TextBox 未建成（expanded 外观/时序前置失效）" : null);
            if (toolBox != null)
            {
                Check(_viewer.ScrollableHeight > 10, "C4-setup:scrollable",
                    "scrollable=" + F(_viewer.ScrollableHeight));
                bool clip4 = ClipBottom(toolBox, 50);
                Check(clip4, "C4-setup:toolbox-clipped",
                    string.Format("rect={0}", RectInViewer(toolBox)));
                if (clip4) { Defocus(); FocusAndAssert("C4-toolbox-focus-clipped", toolBox); }
            }

            Console.WriteLine(failures == 0 ? "CODEJUMP-ALL-PASS" : "CODEJUMP-FAILURES=" + failures);
            return failures == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("CODEJUMP-ERROR: " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
            return 1;
        }
    }
}

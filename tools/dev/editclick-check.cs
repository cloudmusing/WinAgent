// editclick-check.cs —— 断言驱动：ZCode 式编辑条目标题行点击 = 右侧显示该文件的变化（2026-10-07）
// 交互定稿：edit/write 富标题行接管点击（DiffPane 优先；本驱动不注册 DiffPane 宿主，走
// 回落形态 DiffWindow 浮窗，即断言对象）；折叠/展开仍由 chevron 承担；read 不接管
// （点击保持折叠/展开）。
// 先红后绿（实测）：未实现时 E1×3/E2/E5 + chevron 连锁（E3:expand/E4:link/E3:collapse）
// 共 8 项 FAIL（点标题=旧折叠/展开：不弹窗且误展开正文），E6 PASS；实现后全 PASS。
// 环境限制同 codejump-check：无交互桌面，合成鼠标进不了 WPF 输入管线——改用 RaiseEvent
// 直发目标元素（MouseLeftButtonUpEvent 处理器经 CLR 事件包装注册在元素自身，可被触发；
// chevron 为 Button.Click += 接线，RaiseEvent(ButtonBase.ClickEvent) 同理）。
// 定位要点：富标题 TextBlock 程序化加 Inlines 不会同步 Text 属性（Text 是独立 DP）——
// 按 Run 拼接文本定位，不能用 .Text；默认 UiCulture=en 标签是 "Edit"，故按文件名定位
// （折叠态正文不在树上，标题行唯一含文件名）；「查看改动 ▸」链接为硬编码中文，按其定位。
// 时序照 codejump-check C4 定稿：消息就位后再次 ApplyAppearance 强制全量重建（否则首帧
// live view 未建，增量追加路径在无头泵送下不落盘）+ 逐卡 Pump 间隔 + CollapseWorkProcess=false。
// ToolCardExpandMode 用默认 collapsed：建卡即折叠（正文不在树上），即本断言的前提态。
// Application.Windows 按 z 序（激活序）枚举而非创建序——断言"新出现的窗"用前后集合差集。
// 编译运行口径同 run-driver.ps1（Framework csc，C#5 语法：禁 $"", ?., out var）。
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinAgent.ChatWpf.UI;
using WinAgent.Core.Models;
using WinAgent.Core.Services;

class EditClickCheck
{
    static int failures;
    static void Check(bool cond, string name, string detail)
    {
        if (cond) Console.WriteLine("PASS " + name + (detail == null ? "" : "  " + detail));
        else { Console.WriteLine("FAIL " + name + (detail == null ? "" : "  " + detail)); failures++; }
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

    static ChatHostControl _host;

    // TextBlock.Text 不反映程序化 Inlines（独立 DP）：文本定位统一走 Run 拼接
    static string InlineText(TextBlock tb)
    {
        if (tb == null) return "";
        if (tb.Inlines == null || tb.Inlines.Count == 0) return tb.Text ?? "";
        var sb = new System.Text.StringBuilder();
        foreach (var inl in tb.Inlines)
        {
            var r = inl as Run;
            if (r != null) sb.Append(r.Text);
        }
        return sb.ToString();
    }

    // 深度优先找第一个满足谓词的指定类型可视树元素
    static T FirstWhere<T>(DependencyObject root, Func<T, bool> match) where T : class
    {
        if (root == null) return null;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            var hit = child as T;
            if (hit != null && match(hit)) return hit;
            var deep = FirstWhere<T>(child, match);
            if (deep != null) return deep;
        }
        return null;
    }

    static TextBlock FindText(DependencyObject root, string needle)
    {
        return FirstWhere<TextBlock>(root, delegate(TextBlock tb) { return InlineText(tb).Contains(needle); });
    }
    static TextBox FindResultBox(DependencyObject root, string needle)
    {
        return FirstWhere<TextBox>(root, delegate(TextBox tb) { return tb.Text != null && tb.Text.Contains(needle); });
    }

    // 从标题 TextBlock 上溯第一个 Cursor=Hand 的 Border 祖先 = 卡片头部 chip
    // （titleWrap 是 DockPanel 不匹配；中间无其它 Hand Border）
    static Border FindChipAncestor(DependencyObject from)
    {
        var node = VisualTreeHelper.GetParent(from);
        while (node != null)
        {
            var b = node as Border;
            if (b != null && b.Cursor == Cursors.Hand) return b;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    static List<Window> DiffWindows()
    {
        var list = new List<Window>();
        foreach (Window w in Application.Current.Windows)
            if (w is WinAgent.DiffWindow) list.Add(w);
        return list;
    }

    // Application.Windows 按 z 序（激活序）枚举而非创建序，新弹激活窗会排最前——
    // 断言"新出现的窗"必须用前后集合差集，不能按下标取。
    static List<Window> NewDiffWindows(List<Window> before)
    {
        var fresh = new List<Window>();
        foreach (var w in DiffWindows())
            if (!before.Contains(w)) fresh.Add(w);
        return fresh;
    }

    static void ClickChip(UIElement el)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left);
        args.RoutedEvent = UIElement.MouseLeftButtonUpEvent;
        el.RaiseEvent(args);
    }
    static void ClickButton(ButtonBase b)
    {
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    [STAThread]
    static int Main()
    {
        if (Application.Current == null) new Application();
        AppLogger.UseCustomLogPath(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "editclick-check.log"));
        Application.Current.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
        {
            Console.WriteLine("    UNHANDLED-UI-EX: " + e.Exception);
            e.Handled = true;
        };

        _host = new ChatHostControl { AttachStickyCollapse = true };
        _host.ApplyAppearance(new ChatAppearanceSettings());
        var win = new Window
        {
            Title = "editclick-check",
            Width = 760,
            Height = 460,
            Content = _host,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 80, Top = 80
        };

        try
        {
            win.Show();
            Pump(700);

            // 会话：user → assistant(空) → 三张文件卡（edit/write/read 异名不合并）。
            // 结果文本各带唯一标记，供正文出现/消失判定。
            var appearance = new ChatAppearanceSettings { CollapseWorkProcess = false };
            _host.AddMessage(new MessageItem { Role = MessageRole.User, RawMarkdown = "改几个文件" });
            _host.AddMessage(new MessageItem { Role = MessageRole.Assistant, RawMarkdown = "" });
            _host.ApplyAppearance(appearance);
            Pump(300);
            _host.AppendTimelineTool("call-e1", "fs_edit_file",
                "{\"path\":\"edit1.txt\",\"oldString\":\"old-a\\nold-b\",\"newString\":\"new-a\\nnew-b\\nnew-c\"}");
            Pump(500);
            _host.UpdateLastTimelineTool("E1-RESULT ok", false);
            Pump(300);
            _host.AppendTimelineTool("call-e5", "fs_write_file",
                "{\"path\":\"write1.txt\",\"content\":\"line-1\\nline-2\"}");
            Pump(500);
            _host.UpdateLastTimelineTool("E5-RESULT ok", false);
            Pump(300);
            _host.AppendTimelineTool("call-e6", "fs_read_file",
                "{\"path\":\"read1.txt\",\"startLine\":1}");
            Pump(500);
            _host.UpdateLastTimelineTool("E6-RESULT ok", false);
            Pump(900);

            var tEdit = FindText(_host, "edit1.txt");
            Check(tEdit != null, "setup:edit-title-found", null);
            var tWrite = FindText(_host, "write1.txt");
            Check(tWrite != null, "setup:write-title-found", null);
            var tRead = FindText(_host, "read1.txt");
            Check(tRead != null, "setup:read-title-found", null);
            if (tEdit == null || tWrite == null || tRead == null) return 1;

            var chipEdit = FindChipAncestor(tEdit);
            var chipWrite = FindChipAncestor(tWrite);
            var chipRead = FindChipAncestor(tRead);
            Check(chipEdit != null && chipWrite != null && chipRead != null, "setup:chips-found", null);
            if (chipEdit == null || chipWrite == null || chipRead == null) return 1;

            // 默认 ToolCardExpandMode=collapsed：完成态正文不在树上（前置断言，防止恒真）
            Check(FindResultBox(_host, "E1-RESULT") == null, "setup:edit-collapsed", null);
            int baseWindows = DiffWindows().Count;
            Check(baseWindows == 0, "setup:no-diffwin", "count=" + baseWindows);

            // ── E1 点 edit 标题行 → 回落形态 DiffWindow「本次编辑改动 — edit1.txt」──
            var pre1 = DiffWindows();
            ClickChip(chipEdit);
            Pump(400);
            var fresh1 = NewDiffWindows(pre1);
            Check(fresh1.Count == 1, "E1:diffwin-opened", "count=" + fresh1.Count);
            Check(fresh1.Count == 1 && fresh1[0].Title != null && fresh1[0].Title.Contains("本次编辑改动")
                && fresh1[0].Title.Contains("edit1.txt"), "E1:diffwin-title",
                fresh1.Count == 1 ? fresh1[0].Title : "n/a");
            Check(chipEdit.ToolTip != null, "E1:chip-tooltip", "" + chipEdit.ToolTip);

            // ── E2 点标题不折叠/展开：正文仍不在树上（旧行为点标题=展开，此处先红后绿）──
            Check(FindResultBox(_host, "E1-RESULT") == null, "E2:still-collapsed", null);

            // ── E3 chevron 仍承担折叠/展开：点开 → 结果框出现；再点 → 收回 ──
            var chevEdit = FirstWhere<ButtonBase>(chipEdit, delegate(ButtonBase b) { return true; });
            Check(chevEdit != null, "E3:chevron-found", null);
            if (chevEdit != null)
            {
                ClickButton(chevEdit);
                Pump(400);
                Check(FindResultBox(_host, "E1-RESULT") != null, "E3:expand-by-chevron", null);
                // ── E4 展开态「查看改动 ▸」链接回归（共用 OpenFileEditDiff 后不破）──
                var link = FindText(_host, "查看改动");
                Check(link != null, "E4:link-found", null);
                if (link != null)
                {
                    var pre4 = DiffWindows();
                    ClickChip(link);
                    Pump(400);
                    var fresh4 = NewDiffWindows(pre4);
                    Check(fresh4.Count == 1 && fresh4[0].Title.Contains("本次编辑改动"), "E4:link-second-diffwin",
                        "count=" + fresh4.Count);
                }
                ClickButton(chevEdit);
                Pump(400);
                Check(FindResultBox(_host, "E1-RESULT") == null, "E3:collapse-by-chevron", null);
            }

            // ── E5 点 write 标题行 → 「文件内容 — write1.txt」──
            var pre5 = DiffWindows();
            ClickChip(chipWrite);
            Pump(400);
            var fresh5 = NewDiffWindows(pre5);
            Check(fresh5.Count == 1 && fresh5[0].Title != null && fresh5[0].Title.Contains("文件内容")
                && fresh5[0].Title.Contains("write1.txt"), "E5:write-diffwin",
                fresh5.Count == 1 ? fresh5[0].Title : "count=" + fresh5.Count);

            // ── E6 read 不接管：点标题无新浮窗，且仍是折叠/展开（点开正文出现）──
            Check(FindResultBox(_host, "E6-RESULT") == null, "E6:read-pre-collapsed", null);
            var pre6 = DiffWindows();
            ClickChip(chipRead);
            Pump(400);
            Check(NewDiffWindows(pre6).Count == 0, "E6:read-no-diffwin", "total=" + DiffWindows().Count);
            Check(FindResultBox(_host, "E6-RESULT") != null, "E6:read-still-toggles", null);
        }
        catch (Exception ex)
        {
            Check(false, "exception", ex.ToString());
        }
        finally
        {
            try { if (win != null) win.Close(); } catch { }
            foreach (var w in DiffWindows().ToArray()) try { w.Close(); } catch { }
        }

        Console.WriteLine(failures == 0 ? "RESULT=PASS" : "RESULT=FAIL (" + failures + " failures)");
        return failures == 0 ? 0 : 1;
    }
}

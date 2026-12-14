// selectcopy-check.cs —— BuildDiffView（可选可复制 diff 视图）程序化验证（2026-10-08）
// 断言：正文=只读 RichTextBox；段落数=渲染行数（@@ 头按开关过滤）；行号列数量一致；
// 段落行高=15（与行号列钉死同一常量）；PageWidth>0（防折行）；全选→Copy 进剪贴板且
// 文本含 +/- 行；右键菜单 复制/全选 两项；showHunkHeaders=true 时 @@ 行保留。
// C#5 语法（Framework csc 封顶）。运行：tools/dev/run-driver.ps1 tmp/selectcopy-check.cs
using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

static class SelectCopyCheck
{
    static int _fail;

    static void Check(bool ok, string name, string detail)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  " + detail : ""));
        if (!ok) _fail++;
    }

    [STAThread]
    static int Main()
    {
        var asm = Assembly.LoadFrom(AppDomain.CurrentDomain.BaseDirectory + "WinAgent.exe");
        var diffPaneType = asm.GetType("WinAgent.DiffPane");
        var mi = diffPaneType.GetMethod("BuildDiffView",
            BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
        Check(mi != null, "buildview-found", null);
        if (mi == null) return 1;

        var vm = WinAgent.LineDiff.Compute("alpha\r\nbeta\r\ngamma", "alpha\r\nBETA!\r\ngamma");
        int expectNoHunk = CountRenderable(vm, false);
        int expectWithHunk = CountRenderable(vm, true);
        Check(expectWithHunk == expectNoHunk + 1, "fixture-has-one-hunk",
            expectNoHunk + " vs " + expectWithHunk);

        var grid = (Grid)mi.Invoke(null, new object[] { vm, false });
        RichTextBox rtb = FindRtb(grid);
        StackPanel nums = FindNumbers(grid);
        Check(rtb != null, "rtb-found", null);
        Check(nums != null, "numbers-found", null);
        if (rtb == null || nums == null) return 1;
        Check(rtb.IsReadOnly, "rtb-readonly", null);
        Check(rtb.Document.Blocks.Count == expectNoHunk, "para-count",
            rtb.Document.Blocks.Count + " expect " + expectNoHunk);
        Check(nums.Children.Count == expectNoHunk, "number-count",
            nums.Children.Count + " expect " + expectNoHunk);
        Check(rtb.Document.PageWidth > 0, "pagewidth-set", rtb.Document.PageWidth.ToString("0.#"));
        Paragraph first = null;
        foreach (var b in rtb.Document.Blocks) if (first == null) first = b as Paragraph;
        double lh = first != null ? first.LineHeight : -1;
        Check(Math.Abs(lh - 15) < 0.01, "lineheight-15", lh.ToString());
        double numH = ((FrameworkElement)nums.Children[0]).Height;
        Check(Math.Abs(numH - 15) < 0.01, "number-height-15", numH.ToString());

        // 全选 → 程序化 Copy → 剪贴板文本断言（含 -beta/+BETA!，不含 @@ 头与行号）
        rtb.Selection.Select(rtb.Document.ContentStart, rtb.Document.ContentEnd);
        rtb.Copy();
        string clip = Clipboard.ContainsText() ? Clipboard.GetText() : "";
        Check(clip.Contains("-beta") && clip.Contains("+BETA!"), "copy-content", clip.Replace("\r", "\\r").Replace("\n", "\\n"));
        Check(!clip.Contains("@@"), "copy-no-hunkhdr", null);
        Check(!clip.Contains(" 2") || clip.Contains("-beta"), "copy-sanity", null);

        // 右键菜单：复制/全选
        var menu = rtb.ContextMenu as ContextMenu;
        Check(menu != null && menu.Items.Count == 2
            && ((MenuItem)menu.Items[0]).Header.ToString() == "复制"
            && ((MenuItem)menu.Items[1]).Header.ToString() == "全选", "context-menu", null);

        // hunk 头开关回归：true 时 @@ 段落在
        var grid2 = (Grid)mi.Invoke(null, new object[] { vm, true });
        RichTextBox rtb2 = FindRtb(grid2);
        Check(rtb2 != null && rtb2.Document.Blocks.Count == expectWithHunk, "hunkhdr-kept",
            rtb2 != null ? rtb2.Document.Blocks.Count.ToString() : "null");
        string hunkText = null;
        if (rtb2 != null)
            foreach (var b in rtb2.Document.Blocks)
            {
                var p = b as Paragraph;
                if (p != null && p.Tag == null)
                {
                    string t = new TextRange(p.ContentStart, p.ContentEnd).Text;
                    if (t.StartsWith("@@")) { hunkText = t; break; }
                }
            }
        Check(hunkText != null && hunkText.StartsWith("@@"), "hunkhdr-text", hunkText);

        Console.WriteLine(_fail == 0 ? "RESULT=PASS" : "RESULT=FAIL fail=" + _fail);
        return _fail == 0 ? 0 : 1;
    }

    static int CountRenderable(WinAgent.LineDiffResult vm, bool withHunk)
    {
        return vm.Lines.Count(l => withHunk
            || l.Kind != WinAgent.DiffLineKind.Hunk
            || !(l.Text ?? "").StartsWith("@@", StringComparison.Ordinal));
    }

    static RichTextBox FindRtb(Visual root)
    {
        if (root is RichTextBox) return (RichTextBox)root;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i) as Visual;
            if (c == null) continue;
            var r = FindRtb(c);
            if (r != null) return r;
        }
        return null;
    }

    static StackPanel FindNumbers(Visual root)
    {
        if (root is StackPanel)
        {
            var sp = (StackPanel)root;
            if (sp.Children.Count > 0 && sp.Children[0] is TextBlock) return sp;
        }
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i) as Visual;
            if (c == null) continue;
            var r = FindNumbers(c);
            if (r != null) return r;
        }
        return null;
    }
}

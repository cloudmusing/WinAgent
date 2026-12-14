// ghost-glue-repro.cs —— 幽灵"显示粘着但 Tab 落盘有空格"分叉取证驱动（2026-10-26 用户实录）：
// 真实 SqlPane + 真实 TextChanged/SelectionChanged 事件链 + fake ILlmCompletionHost，
// 逐步转储 pane._ghostText / overlay._ghostText / overlay._ghostAnchor / advisor 续显快照，
// 每步断言【显示串==将落盘串】且锚点==文末——分叉在哪一步、哪个字段当场现形。
// C#5 语法（Framework csc）。用法：run-driver.ps1 tools\dev\ghost-glue-repro.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

class GhostGlueRepro
{
    sealed class FakeChannel : WinAgent.Plugins.Abstractions.ILlmCompletionHost
    {
        public int Calls;
        public string Reply = "";
        public bool IsCompletionAvailable { get { return true; } }
        public System.Threading.Tasks.Task<WinAgent.Plugins.Abstractions.LlmCompletionResult> CompleteAsync(
            WinAgent.Plugins.Abstractions.LlmCompletionRequest request, CancellationToken ct)
        {
            Calls++;
            return System.Threading.Tasks.Task.FromResult(
                new WinAgent.Plugins.Abstractions.LlmCompletionResult { Text = Reply });
        }
        public List<WinAgent.Plugins.Abstractions.LlmModelInfo> ListModels()
        { return new List<WinAgent.Plugins.Abstractions.LlmModelInfo>(); }
    }

    static TextBox _ed;
    static object _pane, _overlay, _advisor;
    static int _failures;

    static void Check(bool cond, string name)
    {
        Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
        if (!cond) _failures++;
    }

    static void PumpOnce()
    {
        var f = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate { f.Continue = false; }));
        Dispatcher.PushFrame(f);
    }

    static bool PumpUntil(Func<bool> cond, double seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!cond())
        {
            if (DateTime.UtcNow > deadline) return false;
            PumpOnce();
            Thread.Sleep(15);
        }
        return true;
    }

    static TextBox FindTextBox(DependencyObject d)
    {
        var asTb = d as TextBox;
        if (asTb != null) return asTb;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var r = FindTextBox(VisualTreeHelper.GetChild(d, i));
            if (r != null) return r;
        }
        return null;
    }

    static F GetF<F>(object o, string name)
    {
        return (F)GetField(o, name).GetValue(o);
    }
    static FieldInfo GetField(object o, string name)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
        {
            var f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (f != null) return f;
        }
        throw new MissingFieldException(o.GetType().Name + "." + name);
    }

    /// 转储一步的完整幽灵状态；返回 overlay 显示串（空=无幽灵）。</summary>
    static string Dump(string tag)
    {
        string paneGhost = GetF<string>(_pane, "_ghostText");
        int paneAnchor = GetF<int>(_pane, "_ghostAnchorCaret");
        string ovGhost = "";
        int ovAnchor = -1;
        if (_overlay != null)
        {
            ovGhost = GetF<string>(_overlay, "_ghostText");
            ovAnchor = GetF<int>(_overlay, "_ghostAnchor");
        }
        string advGhost = "";
        string advLastText = "";
        int advLastCaret = -1;
        if (_advisor != null)
        {
            advGhost = (string)GetField(_advisor, "_lastGhostText").GetValue(_advisor) ?? "";
            advLastText = (string)GetField(_advisor, "_lastText").GetValue(_advisor) ?? "";
            advLastCaret = GetF<int>(_advisor, "_lastCaret");
        }
        Console.WriteLine(string.Format("  [{0}] text.len={1} caret={2} pane.ghost='{3}' pane.anchor={4} overlay.ghost='{5}' overlay.anchor={6} adv.lastGhost='{7}' adv.lastText.len={8} adv.lastCaret={9}",
            tag, _ed.Text.Length, _ed.CaretIndex, paneGhost, paneAnchor, ovGhost, ovAnchor, advGhost, advLastText.Length, advLastCaret));
        // 核心不变量：显示串==将落盘串（pane._ghostText 即 Tab 落盘串）；锚点==文末。
        bool same = ovGhost == paneGhost;
        bool anchorAtEnd = paneGhost.Length == 0 || ovAnchor == _ed.Text.Length;
        Check(same, tag + ".display-equals-insert");
        Check(anchorAtEnd, tag + ".anchor-at-text-end");
        return ovGhost;
    }

    static void RunScenario(string title, string startText, string reply, string typeTail, bool advanceCaret, string expectLand)
    {
        Console.WriteLine("== " + title + " ==");
        var fake = new FakeChannel { Reply = reply };
        WinAgent.Sql.Plugin.SqlWorkbench.SetLlmChannel(fake);
        WinAgent.Sql.Plugin.SqlTheme.Apply(false, null, null, null);
        var pane = new WinAgent.Sql.Plugin.SqlPane();
        _pane = pane;
        var win = new Window { Content = pane, Width = 1100, Height = 700 };
        win.Show();
        PumpOnce();
        GetField(pane, "_hostActivated").SetValue(pane, true);
        pane.Measure(new Size(1050, 650));
        pane.Arrange(new Rect(0, 0, 1050, 650));
        pane.UpdateLayout();
        _overlay = GetField(pane, "_overlay").GetValue(pane);
        _advisor = GetField(pane, "_advisor").GetValue(pane);
        _ed = FindTextBox(pane);
        if (_ed == null) { Console.WriteLine("FAIL no-editor"); _failures++; win.Close(); return; }

        _ed.Text = startText;
        _ed.CaretIndex = startText.Length;
        PumpUntil(delegate { return GetF<string>(_overlay, "_ghostText").Length > 0; }, 6);
        Dump("after-fire");

        if (advanceCaret) { _ed.Focus(); PumpOnce(); }   // 输入注入要求键盘焦点
        foreach (char ch in typeTail)
        {
            if (advanceCaret)
            {
                // 真实键盘路径：InputManager 注入 TextComposition——TextEditor 内部原子推进
                // 文本与光标，TextChanged 触发时光标已就位（与真键盘同源，此前 SelectedText
                // 模拟法实测光标滞留=时序失真）
                var comp = new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, _ed, ch.ToString());
                var args = new System.Windows.Input.TextCompositionEventArgs(
                    System.Windows.Input.InputManager.Current.PrimaryKeyboardDevice, comp);
                args.RoutedEvent = UIElement.PreviewTextInputEvent;
                System.Windows.Input.InputManager.Current.ProcessInput(args);
            }
            else
            {
                _ed.SelectedText = ch.ToString();   // 光标滞留（SelectedText 空选区不推进）——打字时序压力变体
            }
            PumpOnce(); PumpOnce();
            Dump("typed '" + ch + "'");
        }

        // 模拟 Tab：真实键链就是 AcceptGhost(pane._ghostText)（SqlPane.cs:995 同调用）
        string insertWill = GetF<string>(_pane, "_ghostText");
        string before = _ed.Text;
        if (insertWill.Length > 0)
        {
            for (var t = pane.GetType(); t != null; t = t.BaseType)
            {
                // AcceptGhost 是私有实例方法，参数 (string full, string rest=null)
                var mm = t.GetMethod("AcceptGhost", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
                    new Type[] { typeof(string), typeof(string) }, null);
                if (mm != null) { mm.Invoke(pane, new object[] { insertWill, null }); break; }
            }
            PumpOnce();
            Console.WriteLine("  [tab] inserted='" + insertWill + "'");
            Console.WriteLine("  [tab] landed :'" + _ed.Text.Substring(before.Length) + "'");
            Check(_ed.Text == before + insertWill, "tab-lands-exact-displayed-string");
            if (expectLand != null)
                Check(_ed.Text.Contains(expectLand), "tab-landed-expected: " + _ed.Text);
            else
                Check(_ed.Text.Contains(" WHERe a.fGoodsCode") || _ed.Text.Contains("WHERE a.fGoodsCode"),
                    "tab-landed-with-boundary-space: " + _ed.Text);
        }
        else Console.WriteLine("  [tab] no ghost at tab time");
        win.Close();
        WinAgent.Sql.Plugin.SqlWorkbench.SetLlmChannel(null);
    }

    [STAThread]
    static int Main()
    {
        var orig = WinAgent.Sql.Plugin.SqlPaneSettingsStore.Default.Load();
        WinAgent.Sql.Plugin.SqlPaneSettingsStore.Default.Save(
            new WinAgent.Sql.Plugin.SqlPaneSettings { AiSuggestions = true, CompletionEnabled = true });
        try
        {
            // 变体1：光标前是右括号（用户上一张截图场景），模型回带前导空格的 WHERE
            RunScenario("v1 paren-boundary reply=' WHERE a...'",
                "SELECT *\r\nFROM t_BOMM_GoodsMst a WITH(NOLOCK)",
                " WHERE a.fGoodsCode = 'G001'", " WHERe", false, null);
            // 变体2：打了空格后停顿拿到幽灵（无前导空格形态），再打 WHERe
            RunScenario("v2 space-typed reply='WHERE a...'",
                "SELECT *\r\nFROM t_BOMM_GoodsMst a WITH(NOLOCK) ",
                "WHERE a.fGoodsCode = 'G001'", "WHERe", false, null);
            // 变体3：打到 WHER 中途停顿发火（词中回声形态），再打 e
            RunScenario("v3 mid-word fire reply='E a...'",
                "SELECT *\r\nFROM t_BOMM_GoodsMst a WITH(NOLOCK) WHER",
                "E a.fGoodsCode = 'G001'", "e", false, null);
            // 变体4：真实键盘打字（光标随打随进）——v3 场景的完整续显链：词中发火→逐字消费→Tab 落盘
            RunScenario("v4 real-typing mid-word fire",
                "SELECT *\r\nFROM t_BOMM_GoodsMst a WITH(NOLOCK) WHER",
                "E a.fGoodsCode = 'G001'", "e", true, null);
            // 变体5（2026-10-26 用户实录 WITH(nolock)ON）：幽灵内部括号粘连——开头边界由已打
            // 空格提供，内部 )ON 模型漏空格，归一化后显示/落盘同时带空格
            RunScenario("v5 internal-paren-glue (user实录)",
                "SELECT *\r\nFROM t_BOMM_GoodsMst a WITH(nolock) ",
                "INNER JOIN t_BOMM_GoodsMst b WITH(nolock)ON a.fGoodsID = b.fStdGoodsID WHERE a.fIfVirtual = 1", "", false,
                "WITH(nolock) INNER JOIN t_BOMM_GoodsMst b WITH(nolock) ON a.fGoodsID");
            // 变体6：同款回声但开头无空格（已打文本尾是 )）——头部走收尾标点补空格+内部归一化双修
            RunScenario("v6 head+internal paren-glue",
                "SELECT *\r\nFROM t_BOMM_GoodsMst a WITH(nolock)",
                "INNER JOIN t_BOMM_GoodsMst b WITH(nolock)ON a.fGoodsID = b.fStdGoodsID WHERE a.fIfVirtual = 1", "", false,
                "a WITH(nolock) INNER JOIN t_BOMM_GoodsMst b WITH(nolock) ON a.fGoodsID");
        }
        finally
        {
            WinAgent.Sql.Plugin.SqlPaneSettingsStore.Default.Save(orig);
        }
        Console.WriteLine(_failures == 0 ? "RESULT=PASS" : "RESULT=FAIL");
        return _failures == 0 ? 0 : 1;
    }
}

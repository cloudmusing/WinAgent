using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace WinAgent.Sql.Plugin
{
    /// <summary>一个编辑器页签的对外视图（工具面定位/描述用；不含 UI 元素）。</summary>
    public sealed class SqlTabInfo
    {
        /// <summary>页签序号（1 基——tab 参数与 sql_get_state 同口径）。</summary>
        public int Index;
        public string Title;
        public SqlPaneState State;
        public bool Active;
    }

    /// <summary>
    /// 页签命令宿主（SqlPane 实现，2026-11-08 用户需求「页签新增和关闭、保存功能让 AI 可以调用」）：
    /// 工具以 RunsOffSta 在 worker 线程执行，建/关/存页签是 UI 亲缘操作——实现方必须自行
    /// marshal 到 UI 线程。session=目标页签会话（tab 参数经 Enter 解析后的 SqlPaneState），
    /// 宿主按会话对象反查页签（不按标题/序号猜——同名标题/改号会打错页签）。
    /// </summary>
    public interface ISqlTabHost
    {
        /// <summary>新建页签（inheritFrom=继承连接目标的页签会话；null=活动页签）。
        /// activate=false 时创建后切回原活动页签（不抢焦点）。返回工具面结果文本。</summary>
        string ToolNewTab(SqlPaneState inheritFrom, string title, string text, bool activate);

        /// <summary>关闭目标页签；force=false 时拒绝丢弃未保存内容。</summary>
        string ToolCloseTab(SqlPaneState session, bool force);

        /// <summary>保存目标页签到 path（空=写回页签源文件）；path 必须绝对路径。</summary>
        string ToolSaveTab(SqlPaneState session, string path, bool overwrite);

        /// <summary>目标页签一行描述（权限卡预览：序号/标题/字符数/保存状态/源文件）。</summary>
        string ToolDescribeTab(SqlPaneState session);
    }

    /// <summary>
    /// 页签连接注册表（2026-10-29 每页签独立连接，用户裁定「AI 与页签共享连接、可指定任一页签」）：
    /// UI 线程在页签增删/激活/连接状态变化时发布页签表；工具线程按 tab 参数解析目标
    /// （标题 / 1 基序号 / "active"，缺省=活动页签），经 SqlPaneState.Scope 把 Default 指到
    /// 该页签——sql_* 工具族全部"调用时读 Default"，零改动即打到目标连接上。
    /// 作用域只影响当前执行上下文（AsyncLocal），不改变 UI 的全局活动页签（不抢焦点）。
    /// 静态快照锁内替换；面板 Shutdown/Clear 时按 owner 撤下（测试多面板互不串）。
    /// </summary>
    public static class SqlTabRegistry
    {
        private static readonly object _lock = new object();
        private static object _owner;
        private static ISqlTabHost _host;
        private static List<SqlTabInfo> _tabs = new List<SqlTabInfo>();

        // Enter 命中的目标页签：与 DB 会话作用域同生命周期（AsyncLocal，随执行上下文流动）。
        // sql_get_state 据此报"实际执行目标是哪个页签"——此前按 UI 活动页签标注，模型传
        // tab="3" 命中 3 号页签时输出仍写「target tab: 页签 2」，等于给错误目标作证。
        private static readonly AsyncLocal<SqlTabInfo> _target = new AsyncLocal<SqlTabInfo>();
        private static readonly AsyncLocal<string> _targetArg = new AsyncLocal<string>();

        /// <summary>UI 线程发布页签表（全量快照）。owner=面板实例（防止旧面板 Shutdown 清掉新面板的表）。</summary>
        public static void Publish(object owner, IEnumerable<SqlTabInfo> tabs, int activeZeroBased)
        {
            var copy = new List<SqlTabInfo>();
            int i = 0;
            foreach (var t in tabs ?? Enumerable.Empty<SqlTabInfo>())
            {
                i++;
                copy.Add(new SqlTabInfo
                {
                    Index = i,
                    Title = t.Title ?? "",
                    State = t.State,
                    Active = (i - 1) == activeZeroBased,
                });
            }
            lock (_lock)
            {
                _owner = owner;
                _host = owner as ISqlTabHost;
                _tabs = copy;
            }
        }

        /// <summary>撤下页签表（同一面板才撤；面板关闭后工具返回可行动文案而不是打到僵尸连接）。</summary>
        public static void Clear(object owner)
        {
            if (owner == null) return;
            lock (_lock)
            {
                if (!ReferenceEquals(_owner, owner)) return;
                _owner = null;
                _host = null;
                _tabs = new List<SqlTabInfo>();
            }
        }

        /// <summary>页签命令宿主（面板未开/发布方不是 SqlPane=null——工具给可行动文案）。</summary>
        public static ISqlTabHost Host
        {
            get { lock (_lock) return _host; }
        }

        /// <summary>当前页签快照（副本）。</summary>
        public static IReadOnlyList<SqlTabInfo> Tabs
        {
            get { lock (_lock) return _tabs.ToList(); }
        }

        /// <summary>活动页签（无页签=null）。</summary>
        public static SqlTabInfo Active
        {
            get
            {
                lock (_lock)
                {
                    foreach (var t in _tabs)
                        if (t.Active) return t;
                    return null;
                }
            }
        }

        /// <summary>本执行上下文实际命中的目标页签（Enter 作用域内=tab 参数解析结果；
        /// 无作用域=活动页签）。工具输出用"真的打了谁"，不用 UI 活动页签冒充。</summary>
        public static SqlTabInfo Target
        {
            get { return _target.Value ?? Active; }
        }

        /// <summary>本执行上下文解析用的原始 tab 参数（缺省/"active"=null）。</summary>
        public static string TargetArgument
        {
            get { return _targetArg.Value; }
        }

        /// <summary>按 tab 参数解析页签：空/"active"/"当前"=活动页签；纯数字=1 基序号（越界时
        /// 再按标题兜底）；其余=标题精确匹配（忽略大小写）。失败经 error 给可行动文案。</summary>
        public static SqlTabInfo Resolve(string tabParam, out string error)
        {
            error = null;
            List<SqlTabInfo> tabs;
            lock (_lock) tabs = _tabs.ToList();
            if (tabs.Count == 0)
            {
                error = "ERROR: SQL 面板没有打开的查询页签（可能在右侧栏未打开）。请用户打开 SQL 页签后再试。";
                return null;
            }
            var p = (tabParam ?? "").Trim();
            if (p.Length == 0 || string.Equals(p, "active", StringComparison.OrdinalIgnoreCase)
                || p == "当前" || p == "活动")
            {
                var act = tabs.FirstOrDefault(t => t.Active) ?? tabs[0];
                return act;
            }
            int n;
            if (int.TryParse(p, out n) && n >= 1 && n <= tabs.Count) return tabs[n - 1];
            foreach (var t in tabs)
                if (string.Equals((t.Title ?? "").Trim(), p, StringComparison.OrdinalIgnoreCase)) return t;
            foreach (var t in tabs)
                if (!string.IsNullOrEmpty(t.Title) && t.Title.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) return t;
            error = "ERROR: 未找到页签 \"" + p + "\"。" + Describe();
            return null;
        }

        /// <summary>解析 tab 参数并把 Default 指向该页签（Dispose 还原）。缺省参数且无页签表
        /// （面板未开/启动早期）=不作用域，工具照旧打全局 Default；显式指定却解析失败=给
        /// error（不悄悄落到活动页签——审批目标漂移）。</summary>
        internal static IDisposable Enter(string tabParam, out string error)
        {
            error = null;
            var tabs = Tabs;
            if (tabs.Count == 0) return null;
            var p = (tabParam ?? "").Trim();
            bool defaultTarget = p.Length == 0 || string.Equals(p, "active", StringComparison.OrdinalIgnoreCase)
                || p == "当前" || p == "活动";
            SqlTabInfo hit;
            if (defaultTarget)
            {
                hit = Active ?? tabs[0];
            }
            else
            {
                hit = Resolve(tabParam, out error);
                if (hit == null) return null;
            }
            if (hit == null || hit.State == null) return null;
            return new TargetScope(SqlPaneState.Scope(hit.State), hit, defaultTarget ? null : p);
        }

        /// <summary>目标页签作用域：与 SqlPaneState.Scope 同生命周期，Dispose 一并还原
        /// Default 与本上下文的 Target/TargetArgument（支持嵌套）。</summary>
        private sealed class TargetScope : IDisposable
        {
            private readonly IDisposable _stateScope;
            private readonly SqlTabInfo _prevTarget;
            private readonly string _prevArg;
            private bool _disposed;

            public TargetScope(IDisposable stateScope, SqlTabInfo target, string arg)
            {
                _stateScope = stateScope;
                _prevTarget = _target.Value;
                _prevArg = _targetArg.Value;
                _target.Value = target;
                _targetArg.Value = arg;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try { if (_stateScope != null) _stateScope.Dispose(); }
                finally
                {
                    _target.Value = _prevTarget;
                    _targetArg.Value = _prevArg;
                }
            }
        }

        /// <summary>argsJson 的 tab 字段（缺省 null=活动页签）。</summary>
        public static string TabArg(string argsJson)
        {
            if (string.IsNullOrEmpty(argsJson)) return null;
            try
            {
                using (var doc = JsonDocument.Parse(argsJson))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("tab", out var v))
                    {
                        if (v.ValueKind == JsonValueKind.String) return v.GetString();
                        if (v.ValueKind == JsonValueKind.Number) return v.GetRawText();
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>页签清单（LLM 读；含连接态与活动标记）。</summary>
        public static string Describe()
        {
            List<SqlTabInfo> tabs;
            lock (_lock) tabs = _tabs.ToList();
            if (tabs.Count == 0) return "tabs: (none)";
            var sb = new StringBuilder();
            sb.Append("tabs:");
            foreach (var t in tabs)
            {
                var s = t.State != null ? t.State.Snapshot() : null;
                sb.Append(" [").Append(t.Index).Append("] ").Append(t.Title);
                if (t.Active) sb.Append(" (active)");
                if (s != null && s.Connected && !s.ConnectionBroken)
                    sb.Append(" connected=").Append(s.Server).Append("/").Append(s.Database)
                      .Append(string.IsNullOrEmpty(s.User) ? "" : " (" + s.User + ")");
                else if (s != null && s.Connected) sb.Append(" disconnected");
                else sb.Append(" unconnected");
                sb.Append(';');
            }
            return sb.ToString();
        }

        /// <summary>目标页签一行描述（权限卡/错误文案用）。</summary>
        public static string DescribeTarget(SqlTabInfo t)
        {
            if (t == null) return "(none)";
            return "页签 " + t.Index + "「" + t.Title + "」";
        }
    }
}

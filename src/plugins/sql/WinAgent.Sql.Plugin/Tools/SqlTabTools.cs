using System;
using System.Text;
using System.Text.Json;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 页签命令三工具（sql_tab_new / sql_tab_close / sql_tab_save，2026-11-08 用户需求
    /// 「sql 插件，添加页签新增和关闭、保存功能让 ai 可以调用」）：工具线程经
    /// SqlTabRegistry.Host 把建/关/存命令 marshal 到面板 UI 线程；目标页签 = AddTabScoping
    /// 解析出的会话对象（每页签独立连接），宿主按会话反查页签，不按标题/序号猜。
    /// 失败一律给可行动文案（面板未开/无页签/未保存/文件已存在/目录缺失）。
    /// </summary>
    public static class SqlTabTools
    {
        // ── 工具体（描述符适配器调用；worker 线程）──

        /// <summary>新建页签。tabArg 仅用于继承连接目标（缺省/active=活动页签）。</summary>
        public static string NewTab(string tabArg, string title, string text, bool activate)
        {
            var host = SqlTabRegistry.Host;
            if (host == null) return NoHostText();
            var target = ResolveTarget(tabArg, out var err);
            if (err != null) return err;   // 显式指定不存在的页签=不悄悄落到活动页签（目标漂移）
            return host.ToolNewTab(target != null ? target.State : null, title, text, activate);
        }

        public static string CloseTab(bool force)
        {
            var host = SqlTabRegistry.Host;
            if (host == null) return NoHostText();
            var target = SqlTabRegistry.Target;
            if (target == null) return NoTabText();
            return host.ToolCloseTab(target.State, force);
        }

        public static string SaveTab(string path, bool overwrite)
        {
            var host = SqlTabRegistry.Host;
            if (host == null) return NoHostText();
            var target = SqlTabRegistry.Target;
            if (target == null) return NoTabText();
            return host.ToolSaveTab(target.State, path, overwrite);
        }

        // ── 权限卡预览（宿主在弹卡前调用；此处自行解析 tab 参数——AddTabScoping 只包 Invoke）──

        public static string BuildClosePreview(string argsJson)
        {
            var desc = DescribeTarget(SqlTabRegistry.TabArg(argsJson), out var err);
            if (err != null) return err;
            if (desc == null) return "// SQL 面板没有打开的查询页签";
            var sb = new StringBuilder();
            sb.AppendLine("// 关闭 " + desc);
            sb.AppendLine("// 有未保存内容时默认拒绝（防 AI 静默丢弃用户 SQL）；只有 force=true 才允许丢弃。");
            return sb.ToString();
        }

        public static string BuildSavePreview(string argsJson)
        {
            var desc = DescribeTarget(SqlTabRegistry.TabArg(argsJson), out var err);
            if (err != null) return err;
            if (desc == null) return "// SQL 面板没有打开的查询页签";
            var path = StrArg(argsJson, "path");
            var overwrite = BoolArg(argsJson, "overwrite");
            var sb = new StringBuilder();
            sb.AppendLine("// 保存 " + desc);
            if (string.IsNullOrWhiteSpace(path))
                sb.AppendLine("// 未指定 path：写回该页签的现有源文件（无源文件则工具报错，由你补 path）。");
            else
                sb.AppendLine("// 目标文件: " + path.Trim() + (overwrite ? "（允许覆盖非源文件）" : ""));
            sb.AppendLine("// 编码=UTF-8 BOM（与面板 Ctrl+S 同口径）。");
            return sb.ToString();
        }

        // ── 内部 ──

        private static SqlTabInfo ResolveTarget(string tabArg, out string error)
        {
            error = null;
            var p = (tabArg ?? "").Trim();
            if (p.Length == 0 || string.Equals(p, "active", StringComparison.OrdinalIgnoreCase)
                || p == "当前" || p == "活动")
                return SqlTabRegistry.Active;
            return SqlTabRegistry.Resolve(p, out error);
        }

        private static string DescribeTarget(string tabArg, out string error)
        {
            var target = ResolveTarget(tabArg, out error);
            if (error != null) return null;
            if (target == null) return null;
            var host = SqlTabRegistry.Host;
            var desc = host != null && target.State != null ? host.ToolDescribeTab(target.State) : null;
            return string.IsNullOrEmpty(desc) || desc.StartsWith("ERROR", StringComparison.Ordinal)
                ? SqlTabRegistry.DescribeTarget(target)
                : desc;
        }

        private static string NoHostText()
        {
            return "ERROR: SQL 面板未打开（右侧栏没有活动的 SQL 页签）。请用户先打开右栏 SQL 页签后再试。";
        }

        private static string NoTabText()
        {
            return "ERROR: SQL 面板没有打开的查询页签（共 0 个）。可用 sql_tab_new 新建一个。";
        }

        private static string StrArg(string argsJson, string name)
        {
            try
            {
                using (var doc = JsonDocument.Parse(argsJson ?? "{}"))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty(name, out var v)
                        && v.ValueKind == JsonValueKind.String)
                        return v.GetString();
                }
            }
            catch { }
            return null;
        }

        private static bool BoolArg(string argsJson, string name)
        {
            try
            {
                using (var doc = JsonDocument.Parse(argsJson ?? "{}"))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty(name, out var v))
                    {
                        if (v.ValueKind == JsonValueKind.True) return true;
                        if (v.ValueKind == JsonValueKind.False) return false;
                        if (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b)) return b;
                    }
                }
            }
            catch { }
            return false;
        }
    }
}

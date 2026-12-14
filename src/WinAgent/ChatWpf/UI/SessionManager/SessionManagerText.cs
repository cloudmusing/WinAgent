using System;
using System.Collections.Generic;

namespace WinAgent.ChatWpf.UI.SessionManager
{
    /// <summary>
    /// 会话管理窗文案表（2026-09-26）。为什么自带一份而不是用 AddIn 的 Lang：引用方向不可达
    /// （Lang 在 旧插件工程，ChatWpf 不能反向依赖；同 SessionManagerTheme 令牌复制方案的历史决策）。
    /// 语言由宿主经 <see cref="Init"/> 注入（会话管理窗启动选项的 Culture）。
    /// 未注入时默认中文——测试与任何脱离宿主的用法保持现状。
    /// </summary>
    public static class SessionManagerText
    {
        public static bool IsEnglish { get; private set; }

        /// <summary>宿主注入语言（"en*" → 英文；其余含 null → 中文）。</summary>
        public static void Init(string culture)
        {
            IsEnglish = !string.IsNullOrEmpty(culture)
                && culture.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>取文案（缺失回落 key，便于开发期暴露漏配）。</summary>
        public static string T(string key)
        {
            var table = IsEnglish ? En : Zh;
            return table.TryGetValue(key, out var s) ? s : key;
        }

        /// <summary>带参数文案（模板用 {0}/{1}…）。</summary>
        public static string F(string key, params object[] args)
        {
            try { return string.Format(T(key), args); }
            catch { return T(key); }
        }

        private static readonly Dictionary<string, string> Zh = new Dictionary<string, string>
        {
            // 窗口 / 结构
            ["win.title"] = "会话管理",
            ["tab.chat"] = "会话",
            ["tab.trace"] = "轨迹",
            // 分组 / 会话行
            ["grp.unsaved"] = "(未保存簿)",
            ["grp.yesterday"] = "昨天",
            ["grp.showAll"] = "显示全部",
            ["sess.untitled"] = "(未命名会话)",
            ["time.justNow"] = "刚刚",
            ["time.minAgo"] = "{0} 分钟前",
            ["time.hourAgo"] = "{0} 小时前",
            ["time.dayAgo"] = "{0} 天前",
            // 搜索 / 过滤
            ["search.entry"] = "搜索",
            ["search.entryTip"] = "搜索会话（文字 + 时间）",
            ["search.clearTip"] = "清除搜索",
            ["search.clearFilter"] = "✕ 清除筛选",
            ["search.results"] = "{0} 条结果",
            ["search.searching"] = "搜索中…",
            ["search.empty"] = "无匹配会话——试试其它关键词，或切换/清除时间筛选",
            ["search.overflow"] = "已显示前 100 条，输入更精确关键词缩小范围",
            ["filter.active"] = "已筛选",
            ["time.all"] = "全部",
            ["time.custom"] = "自定义时间",
            ["time.apply"] = "应用",
            ["time.clear"] = "清除",
            // 复选 / 批量
            ["select.entry"] = "选择",
            ["select.exit"] = "取消选择",
            ["select.tip"] = "批量选择删除",
            ["batch.count"] = "已选 {0} 条",
            ["batch.selectAll"] = "全选",
            ["batch.unselectAll"] = "取消全选",
            // 删除
            ["menu.deleteSession"] = "删除会话",
            ["menu.deleteFile"] = "删除该文件的全部会话（{0} 条）",
            ["btn.delete"] = "删除",
            ["btn.cancel"] = "取消",
            ["del.blocked"] = "所选会话正在生成中，暂不能删除",
            ["del.failed"] = "删除失败（详见日志）",
            ["dlg.title"] = "删除会话",
            ["dlg.body"] = "将永久删除 {0} 条会话（含消息与轨迹），此操作不可恢复。",
            ["dlg.group"] = "• 整组删除：{0}（{1} 条）",
            ["dlg.checked"] = "• 勾选的 {0} 条会话",
            ["dlg.sentinel"] = "⚠ 含未保存工作簿组：将删除全部未保存簿的历史会话共 {0} 条。",
            ["dlg.skipped"] = "（{0} 条正在生成中的会话已跳过）",
            ["dlg.confirm"] = "我确认永久删除 {0} 条会话",
            // 会话头部 / 轨迹
            ["hdr.meta"] = "{0} · {1} 轮 · {2} 工具",
            ["hdr.errors"] = " · {0} 错误",
            ["hdr.tokens"] = " · {0} tok",
            ["trace.pick"] = "选择左侧会话查看轨迹",
            ["trace.turn"] = "第 {0} 轮",
            ["trace.head"] = "会话头部",
            ["trace.ok"] = "✓ 成功",
            ["trace.fail"] = "✗ 失败",
            ["trace.noContent"] = "无内容",
            // 轨迹 kind 胶囊
            ["kind.system"] = "系统",
            ["kind.user"] = "用户",
            ["kind.context"] = "上下文",
            ["kind.compacted"] = "已压缩",
            ["kind.tool"] = "工具",
            ["kind.subtool"] = "子工具",
            ["kind.assistant"] = "助手",
            // 步骤详情
            ["detail.pick"] = "点击左侧轨迹行查看详情",
            ["detail.empty"] = "（无内容）",
            ["sec.user"] = "用户输入",
            ["sec.thinking"] = "思考",
            ["sec.answer"] = "回答",
            ["sec.tool"] = "工具",
            ["sec.args"] = "参数",
            ["sec.result"] = "结果",
            ["sec.resultFail"] = "结果（失败）",
            ["sec.content"] = "内容",
        };

        private static readonly Dictionary<string, string> En = new Dictionary<string, string>
        {
            ["win.title"] = "Session Manager",
            ["tab.chat"] = "Chat",
            ["tab.trace"] = "Trace",
            ["grp.unsaved"] = "(Unsaved)",
            ["grp.yesterday"] = "Yesterday",
            ["grp.showAll"] = "Show all",
            ["sess.untitled"] = "(Untitled session)",
            ["time.justNow"] = "Just now",
            ["time.minAgo"] = "{0}m ago",
            ["time.hourAgo"] = "{0}h ago",
            ["time.dayAgo"] = "{0}d ago",
            ["search.entry"] = "Search",
            ["search.entryTip"] = "Search sessions (text + time)",
            ["search.clearTip"] = "Clear search",
            ["search.clearFilter"] = "✕ Clear filter",
            ["search.results"] = "{0} results",
            ["search.searching"] = "Searching…",
            ["search.empty"] = "No matching sessions — try another keyword, or adjust the time filter.",
            ["search.overflow"] = "Showing the first 100 — narrow with a more specific keyword.",
            ["filter.active"] = "Filtered",
            ["time.all"] = "All",
            ["time.custom"] = "Custom range",
            ["time.apply"] = "Apply",
            ["time.clear"] = "Clear",
            ["select.entry"] = "Select",
            ["select.exit"] = "Done",
            ["select.tip"] = "Select multiple to delete",
            ["batch.count"] = "{0} selected",
            ["batch.selectAll"] = "Select all",
            ["batch.unselectAll"] = "Clear selection",
            ["menu.deleteSession"] = "Delete session",
            ["menu.deleteFile"] = "Delete all sessions in this file ({0})",
            ["btn.delete"] = "Delete",
            ["btn.cancel"] = "Cancel",
            ["del.blocked"] = "Selected sessions are still generating and cannot be deleted.",
            ["del.failed"] = "Delete failed (see log)",
            ["dlg.title"] = "Delete sessions",
            ["dlg.body"] = "Permanently delete {0} session(s), including messages and traces. This cannot be undone.",
            ["dlg.group"] = "• Whole file: {0} ({1})",
            ["dlg.checked"] = "• {0} selected session(s)",
            ["dlg.sentinel"] = "⚠ Includes the unsaved-workbook group: all {0} unsaved-workbook sessions will be deleted.",
            ["dlg.skipped"] = "({0} running session(s) skipped)",
            ["dlg.confirm"] = "I confirm permanently deleting {0} session(s)",
            ["hdr.meta"] = "{0} · {1} turns · {2} tools",
            ["hdr.errors"] = " · {0} errors",
            ["hdr.tokens"] = " · {0} tok",
            ["trace.pick"] = "Select a session on the left to view its trace",
            ["trace.turn"] = "Turn {0}",
            ["trace.head"] = "Session head",
            ["trace.ok"] = "✓ OK",
            ["trace.fail"] = "✗ Failed",
            ["trace.noContent"] = "(empty)",
            ["kind.system"] = "System",
            ["kind.user"] = "User",
            ["kind.context"] = "Context",
            ["kind.compacted"] = "Compacted",
            ["kind.tool"] = "Tool",
            ["kind.subtool"] = "Sub-tool",
            ["kind.assistant"] = "Assistant",
            ["detail.pick"] = "Click a trace row on the left for details",
            ["detail.empty"] = "(empty)",
            ["sec.user"] = "User input",
            ["sec.thinking"] = "Thinking",
            ["sec.answer"] = "Answer",
            ["sec.tool"] = "Tool",
            ["sec.args"] = "Arguments",
            ["sec.result"] = "Result",
            ["sec.resultFail"] = "Result (failed)",
            ["sec.content"] = "Content",
        };
    }
}

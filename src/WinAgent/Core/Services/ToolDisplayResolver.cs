using System;
using System.Collections.Generic;
using System.Text.Json;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 工具名 → 显示名（中/英）映射。
    /// 注：excel_* 条目为 Excel 时代残留（WinAgent.Core 已无这些工具），保留不影响。
    /// </summary>
    public static class ToolDisplayResolver
    {
        private static readonly Dictionary<string, string> ZhCnTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["excel_add_comment"] = "添加批注",
            ["excel_add_conditional_format"] = "添加条件格式",
            ["excel_add_validation"] = "添加数据验证",
            ["excel_auto_fill"] = "自动填充",
            ["excel_clear_range"] = "清空单元格区域",
            ["term_read"] = "读取终端屏幕",
            ["term_send"] = "向终端输入（强审批）",
            ["excel_close_workbook"] = "关闭工作簿",
            ["excel_compile_project"] = "编译 VBA 工程",
            ["excel_copy_range"] = "复制单元格区域",
            ["excel_create_chart"] = "创建图表",
            ["excel_create_pivot_table"] = "创建数据透视表",
            ["excel_create_sheet"] = "创建工作表",
            ["excel_edit_cells"] = "插入/删除单元格·行列",
            ["excel_delete_sheet"] = "删除工作表",
            ["excel_describe_sheet"] = "分析工作表结构",
            ["excel_eval"] = "执行 Excel 表达式",
            ["excel_eval_vba"] = "执行 VBA 并取值",
            ["excel_export_all_vba"] = "导出全部 VBA 代码",
            ["excel_fill_down"] = "向下填充",
            ["excel_search"] = "搜索内容",
            ["excel_replace"] = "查找替换",
            ["excel_find_last_cell"] = "查找末尾单元格",
            ["excel_format_range"] = "设置单元格格式",
            ["excel_get_active_sheet"] = "获取当前工作表",
            ["excel_get_cell"] = "读取单元格",
            ["excel_get_comments"] = "读取批注",
            ["excel_get_current_region"] = "获取当前区域",
            ["excel_get_defined_names"] = "获取已定义名称",
            ["excel_get_list_objects"] = "获取表格对象",
            ["excel_get_macro_security_status"] = "获取宏安全环境状态",
            ["excel_get_suppressed_dialogs"] = "查询被抑制的弹窗留痕",
            ["depute_exploration"] = "委派只读探索子智能体",
            ["excel_depute_exploration"] = "委派只读探索子智能体",
            // ── 本 harness 闭集工具（2026-10-05 自 Program.cs InjectToolDisplayNames 迁入，
            //    单一真源；edit 按 ZCode 口径用短标签，终审定稿）──
            ["run_command"] = "运行命令",
            // 正名（2026-10-09 命名对齐：注册名即正名；旧名条目已随源码清理移除）
            ["read"] = "读取文件",
            ["ls"] = "列出目录",
            ["glob"] = "按模式查找文件",
            ["grep"] = "搜索文件内容",
            ["write"] = "写入文件",
            ["edit"] = "编辑",
            ["mkdir"] = "创建目录",
            ["delete"] = "删除文件/目录",
            ["git_status"] = "查看仓库状态",
            ["git_diff"] = "查看改动统计",
            ["git_log"] = "查看提交历史",
            ["todo_write"] = "更新任务清单",
            ["bg_run"] = "启动后台命令",
            ["bg_read"] = "读取后台输出",
            ["bg_kill"] = "终止后台命令",
            ["build_probe"] = "构建诊断",
            ["memory_write"] = "更新项目记忆",
            // ── OS 维护工具族（P1a 只读 ×11 + P2 系统域写 ×4，2026-10-07 本地化）──
            ["os_sysinfo"] = "查看系统信息",
            ["os_services"] = "查看服务列表",
            ["os_drivers_problem"] = "查看问题设备",
            ["os_eventlog"] = "读取事件日志",
            ["os_disks"] = "查看磁盘状态",
            ["os_hotfixes"] = "查看已装补丁",
            ["os_startup"] = "查看自启动项",
            ["os_network"] = "查看网络适配器",
            ["os_processes"] = "查看进程资源占用",
            ["os_programs"] = "查看已安装程序",
            ["os_reboot_pending"] = "检查待重启状态",
            ["os_service_set"] = "修改服务",
            ["os_task"] = "管理计划任务",
            ["os_reg_write"] = "写注册表(白名单)",
            ["os_restore_point"] = "创建系统还原点",
            ["excel_get_merged_cells"] = "获取合并单元格",
            ["excel_read_range_data"] = "读取区域原始数据(值/公式)",
            ["excel_get_selection"] = "获取当前选区",
            ["excel_get_unique_values"] = "提取唯一值",
            ["excel_get_used_range"] = "获取已用区域",
            ["excel_get_validation"] = "读取数据验证",
            ["excel_get_vba_code"] = "读取 VBA 代码",
            ["excel_search_vba_code"] = "搜索 VBA 代码",
            ["excel_import_all_vba"] = "导入全部 VBA 代码",
            ["excel_inspect_workbook"] = "巡检工作簿",
            ["excel_list_sheets"] = "列出工作表",
            ["excel_list_vba_modules"] = "列出 VBA 模块",
            ["excel_list_workbooks"] = "列出工作簿",
            ["excel_set_merge"] = "合并/取消合并单元格",
            ["excel_open_file"] = "打开 Excel 文件",
            ["excel_paste_special"] = "选择性粘贴",
            ["excel_protect_sheet"] = "保护工作表",
            ["excel_read_range"] = "读取单元格区域",
            ["excel_remove_duplicates"] = "删除重复项",
            ["excel_rename_sheet"] = "重命名工作表",
            ["excel_run_feature"] = "运行功能脚本",
            ["excel_run_javascript"] = "运行 JavaScript 脚本",
            ["excel_run_macro"] = "运行宏",
            ["excel_run_vba"] = "执行 VBA 代码",
            ["tool_search"] = "搜索可用工具",
            ["search_sessions"] = "搜索历史会话",
            ["read_session"] = "读取历史会话轨迹",
            ["web_search"] = "联网搜索",
            ["web_fetch"] = "读取网页",
            ["excel_replace_vba_code"] = "替换 VBA 代码片段",
            ["excel_restore_vba_code"] = "还原 VBA 代码",
            ["excel_append_vba_code"] = "追加 VBA 代码",
            ["excel_create_vba_module"] = "创建 VBA 模块",
            ["excel_remove_vba_module"] = "删除 VBA 模块",
            ["excel_save_workbook"] = "保存工作簿",
            ["excel_set_auto_filter"] = "设置自动筛选",
            ["excel_set_cell"] = "写入单元格",
            ["excel_set_vba_code"] = "写入 VBA 代码",
            ["excel_sort_range"] = "排序区域",
            ["excel_special_cells"] = "定位特殊单元格",
            ["excel_sync_vba_status"] = "同步 VBA 状态",
            ["excel_text_to_columns"] = "分列",
            ["excel_toggle_vbe_suppression"] = "切换 VBE 弹窗压制",
            ["excel_unprotect_sheet"] = "撤销工作表保护",
            ["excel_validate_formula"] = "校验公式",
            ["excel_write_range"] = "写入表格数据",
            ["read_skill_text"] = "读取技能说明",
            ["register_user_button"] = "创建自定义按钮",
            ["update_user_button"] = "更新自定义按钮",
            ["remove_user_button"] = "删除自定义按钮",
            ["list_user_buttons"] = "列出自定义按钮"
        };

        private static readonly Dictionary<string, string> EnTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["excel_add_comment"] = "Adding comment",
            ["excel_add_conditional_format"] = "Adding conditional formatting",
            ["excel_add_validation"] = "Adding data validation",
            ["excel_auto_fill"] = "Auto filling",
            ["excel_clear_range"] = "Clearing a cell range",
            ["excel_close_workbook"] = "Closing workbook",
            ["excel_compile_project"] = "Compiling VBA project",
            ["excel_copy_range"] = "Copying a cell range",
            ["excel_create_chart"] = "Creating chart",
            ["excel_create_pivot_table"] = "Creating pivot table",
            ["excel_create_sheet"] = "Creating worksheet",
            ["excel_edit_cells"] = "Inserting/deleting cells, rows, columns",
            ["excel_delete_sheet"] = "Deleting worksheet",
            ["excel_describe_sheet"] = "Inspecting worksheet structure",
            ["excel_eval"] = "Evaluating Excel expression",
            ["excel_eval_vba"] = "Evaluating VBA with result",
            ["excel_export_all_vba"] = "Exporting all VBA code",
            ["excel_fill_down"] = "Filling down",
            ["excel_search"] = "Searching content",
            ["excel_replace"] = "Find and replace",
            ["excel_find_last_cell"] = "Finding last cell",
            ["excel_format_range"] = "Formatting cells",
            ["excel_get_active_sheet"] = "Getting active sheet",
            ["excel_get_cell"] = "Reading a cell",
            ["excel_get_comments"] = "Reading comments",
            ["excel_get_current_region"] = "Getting current region",
            ["excel_get_defined_names"] = "Getting defined names",
            ["excel_get_list_objects"] = "Getting list objects",
            ["excel_get_macro_security_status"] = "Getting macro security status",
            ["excel_get_suppressed_dialogs"] = "Querying suppressed dialog log",
            ["depute_exploration"] = "Delegating read-only exploration sub-agent",
            ["excel_depute_exploration"] = "Delegating read-only exploration sub-agent",
            // ── 本 harness 闭集工具（2026-10-05 自 Program.cs InjectToolDisplayNames 迁入）──
            ["run_command"] = "Running command",
            // 正名（2026-10-09 命名对齐）
            ["read"] = "Reading file",
            ["ls"] = "Listing directory",
            ["glob"] = "Finding files by pattern",
            ["grep"] = "Searching file contents",
            ["write"] = "Writing file",
            ["edit"] = "Edit",
            ["mkdir"] = "Creating directory",
            ["delete"] = "Deleting file/directory",
            ["git_status"] = "Checking repository status",
            ["git_diff"] = "Inspecting changes",
            ["git_log"] = "Reading commit history",
            ["todo_write"] = "Updating task list",
            ["bg_run"] = "Starting background command",
            ["bg_read"] = "Reading background output",
            ["bg_kill"] = "Stopping background command",
            ["build_probe"] = "Probing build",
            ["memory_write"] = "Updating project memory",
            // ── OS maintenance tools (read-only ×11 + system-domain writes ×4) ──
            ["os_sysinfo"] = "Reading system info",
            ["os_services"] = "Listing services",
            ["os_drivers_problem"] = "Checking problem devices",
            ["os_eventlog"] = "Reading event log",
            ["os_disks"] = "Checking disks",
            ["os_hotfixes"] = "Listing installed updates",
            ["os_startup"] = "Listing autostart entries",
            ["os_network"] = "Listing network adapters",
            ["os_processes"] = "Inspecting processes",
            ["os_programs"] = "Listing installed programs",
            ["os_reboot_pending"] = "Checking pending reboot",
            ["os_service_set"] = "Modifying service",
            ["os_task"] = "Managing scheduled task",
            ["os_reg_write"] = "Writing registry (whitelist)",
            ["os_restore_point"] = "Creating restore point",
            ["excel_get_merged_cells"] = "Getting merged cells",
            ["excel_read_range_data"] = "Reading range data (values/formulas)",
            ["excel_get_selection"] = "Getting current selection",
            ["excel_get_unique_values"] = "Collecting unique values",
            ["excel_get_used_range"] = "Getting used range",
            ["excel_get_validation"] = "Reading data validation",
            ["excel_get_vba_code"] = "Reading VBA code",
            ["excel_search_vba_code"] = "Searching VBA code",
            ["excel_import_all_vba"] = "Importing all VBA code",
            ["excel_inspect_workbook"] = "Inspecting workbook",
            ["excel_list_sheets"] = "Listing worksheets",
            ["excel_list_vba_modules"] = "Listing VBA modules",
            ["excel_list_workbooks"] = "Listing workbooks",
            ["excel_set_merge"] = "Merging/unmerging cells",
            ["excel_open_file"] = "Opening Excel file",
            ["excel_paste_special"] = "Using paste special",
            ["excel_protect_sheet"] = "Protecting worksheet",
            ["excel_read_range"] = "Reading cell range",
            ["excel_remove_duplicates"] = "Removing duplicates",
            ["excel_rename_sheet"] = "Renaming worksheet",
            ["excel_run_feature"] = "Running feature script",
            ["excel_run_javascript"] = "Running JavaScript script",
            ["excel_run_macro"] = "Running macro",
            ["excel_run_vba"] = "Executing VBA code",
            ["tool_search"] = "Searching tools",
            ["search_sessions"] = "Search past sessions",
            ["read_session"] = "Read session trace",
            ["web_search"] = "Searching the web",
            ["web_fetch"] = "Reading web page",
            ["excel_replace_vba_code"] = "Replacing VBA code snippet",
            ["excel_restore_vba_code"] = "Restoring VBA code",
            ["excel_append_vba_code"] = "Appending VBA code",
            ["excel_create_vba_module"] = "Creating VBA module",
            ["excel_remove_vba_module"] = "Deleting VBA module",
            ["excel_save_workbook"] = "Saving workbook",
            ["excel_set_auto_filter"] = "Setting auto filter",
            ["excel_set_cell"] = "Writing to cell",
            ["excel_set_vba_code"] = "Writing VBA code",
            ["excel_sort_range"] = "Sorting range",
            ["excel_special_cells"] = "Locating special cells",
            ["excel_sync_vba_status"] = "Syncing VBA status",
            ["excel_text_to_columns"] = "Text to columns",
            ["excel_toggle_vbe_suppression"] = "Toggling VBE dialog suppression",
            ["excel_unprotect_sheet"] = "Unprotecting worksheet",
            ["excel_validate_formula"] = "Validating formula",
            ["excel_write_range"] = "Writing tabular data",
            ["read_skill_text"] = "Reading skill text",
            ["register_user_button"] = "Creating custom button",
            ["update_user_button"] = "Updating custom button",
            ["remove_user_button"] = "Removing custom button",
            ["list_user_buttons"] = "Listing custom buttons"
        };

        public static string ResolveToolTitle(string toolName, string culture)
        {
            if (string.IsNullOrWhiteSpace(toolName))
                return IsChinese(culture) ? "工具" : "Tool";

            var map = IsChinese(culture) ? ZhCnTitles : EnTitles;
            if (map.TryGetValue(toolName, out var title) && !string.IsNullOrWhiteSpace(title))
                return title;

            // v1.3 插件动态标题（DocumentPluginBridge 描述符经 RegisterDynamicTitle 灌入）
            var dyn = IsChinese(culture) ? _dynZh : _dynEn;
            if (dyn.TryGetValue(toolName, out var dynTitle) && !string.IsNullOrWhiteSpace(dynTitle))
                return dynTitle;

            return FallbackTitle(toolName, culture);
        }

        // ── v1.3 插件动态标题表 ──
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _dynZh =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _dynEn =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static void RegisterDynamicTitle(string toolName, string zh, string en)
        {
            if (string.IsNullOrEmpty(toolName)) return;
            if (!string.IsNullOrEmpty(zh)) _dynZh[toolName] = zh;
            if (!string.IsNullOrEmpty(en)) _dynEn[toolName] = en;
        }

        public static string ResolveToolDisplayLabel(string toolName, string argumentsJson, string culture)
        {
            var title = ResolveToolTitle(toolName, culture);
            var summary = BuildArgumentSummary(argumentsJson, culture);
            if (string.IsNullOrWhiteSpace(summary))
                return title;
            return $"{title}：{summary}";
        }

        public static string ResolveThinkingTitle(string culture)
        {
            return IsChinese(culture) ? "思考" : "Thinking";
        }

        private static bool IsChinese(string culture)
        {
            return !string.IsNullOrWhiteSpace(culture) &&
                   culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        private static string FallbackTitle(string toolName, string culture)
        {
            if (IsChinese(culture))
                return toolName;

            var text = toolName.Replace('_', ' ').Trim();
            if (text.StartsWith("excel ", StringComparison.OrdinalIgnoreCase))
                text = text.Substring("excel ".Length);
            if (text.Length == 0)
                return "Tool";
            return char.ToUpperInvariant(text[0]) + text.Substring(1);
        }

        private static string BuildArgumentSummary(string argumentsJson, string culture)
        {
            if (string.IsNullOrWhiteSpace(argumentsJson))
                return string.Empty;

            try
            {
                using var doc = JsonDocument.Parse(argumentsJson);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return CompactJson(argumentsJson);

                var parts = new List<string>();
                Append(parts, ReadNamedValue(root, "workbookName", "workbook", "workbookIndex", "filePath", "path"));
                Append(parts, ReadNamedValue(root, "sheetName", "sheet", "worksheetName", "name"));
                Append(parts, ReadNamedValue(root, "range", "address", "sourceRange", "targetRange", "fromRange", "toRange"));
                Append(parts, ReadNamedValue(root, "cell", "cellAddress", "startCell", "endCell"));
                Append(parts, ReadNamedValue(root, "macroName", "moduleName", "query", "formula"));

                if (parts.Count == 0)
                {
                    foreach (var prop in root.EnumerateObject())
                    {
                        var value = FormatElement(prop.Value);
                        if (string.IsNullOrWhiteSpace(value))
                            continue;
                        Append(parts, $"{prop.Name}={value}");
                        if (parts.Count >= 3)
                            break;
                    }
                }

                return string.Join(IsChinese(culture) ? "，" : ", ", parts);
            }
            catch
            {
                return CompactJson(argumentsJson);
            }
        }

        private static void Append(List<string> parts, string value)
        {
            if (!string.IsNullOrWhiteSpace(value) && !parts.Contains(value))
                parts.Add(value);
        }

        private static string ReadNamedValue(JsonElement root, params string[] names)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(root, name, out var value))
                {
                    var text = FormatElement(value);
                    if (!string.IsNullOrWhiteSpace(text))
                        return text;
                }
            }

            return null;
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement root, string name, out JsonElement value)
        {
            foreach (var prop in root.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        private static string FormatElement(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    return element.GetString();
                case JsonValueKind.Number:
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return element.ToString();
                case JsonValueKind.Array:
                    {
                        var values = new List<string>();
                        foreach (var item in element.EnumerateArray())
                        {
                            var text = FormatElement(item);
                            if (!string.IsNullOrWhiteSpace(text))
                                values.Add(text);
                            if (values.Count >= 3)
                                break;
                        }

                        return values.Count == 0 ? null : string.Join(", ", values);
                    }
                case JsonValueKind.Object:
                    {
                        var values = new List<string>();
                        foreach (var prop in element.EnumerateObject())
                        {
                            var text = FormatElement(prop.Value);
                            if (!string.IsNullOrWhiteSpace(text))
                                values.Add($"{prop.Name}={text}");
                            if (values.Count >= 2)
                                break;
                        }

                        return values.Count == 0 ? null : string.Join(", ", values);
                    }
                default:
                    return null;
            }
        }

        private static string CompactJson(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            text = text.Replace("\r", " ").Replace("\n", " ").Trim();
            return text.Length > 80 ? text.Substring(0, 80) + "..." : text;
        }
    }
}

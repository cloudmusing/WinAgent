using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using WinAgent.Core.Llm;

namespace WinAgent.Core.Tools
{
    public static class ToolSchemaGenerator
    {
        /// <summary>
        /// workbookIndex 保持 schema 可见的工具（按序号导航/操作工作簿本身的管理族）。
        /// 注：以下工具名为 Excel 时代残留学名（WinAgent.Core 已无此族），保留不影响。
        /// 其余工具集中隐藏该参数（B2）：模型跨工作簿定位用 workbookName 更稳（序号随开关顺序漂移）。
        /// </summary>
        private static readonly HashSet<string> WorkbookIndexVisibleTools = new HashSet<string>(StringComparer.Ordinal)
        {
            "excel_list_workbooks", "excel_open_file",
            "excel_close_workbook", "excel_save_workbook"
        };
        /// <summary>
        /// Build OpenAI function calling tool definitions from [AgentTool] methods.
        /// </summary>
        public static List<ToolDefinition> BuildTools()
        {
            return BuildTools(typeof(AgentToolAttribute).Assembly);
        }

        /// <summary>
        /// 扫描指定程序集生成工具 schema（WinAgent 等独立宿主注册自己的工具程序集用）。
        /// 与参数less版本同一套规则（含 workbookIndex 参数卫生——外部工具无该参数，天然不受影响）。
        /// </summary>
        public static List<ToolDefinition> BuildTools(params Assembly[] assemblies)
        {
            return BuildTools(null, assemblies);
        }

        /// <summary>
        /// 限定声明类型命名空间（精确相等）的扫描（闭集宿主用）：同一程序集里混编宿主自有
        /// 工具与 Core 工具面时，防止非预期工具泄进闭集。注意必须精确相等——前缀匹配会让
        /// "WinAgent" 把子命名空间 "WinAgent.Core.Tools" 一并吞进，工具集出现整组重复
        /// （2026-10-02 反射验证实测）。
        /// </summary>
        public static List<ToolDefinition> BuildTools(string typeNamespace, params Assembly[] assemblies)
        {
            var tools = new List<ToolDefinition>();
            foreach (var asm in assemblies)
            foreach (var type in asm.GetTypes())
            {
                // 命名空间精确圈定（闭集装配的关键防线，见重载注释）；null = 不过滤（全量扫描语义）
                if (typeNamespace != null && !string.Equals(type.Namespace, typeNamespace, StringComparison.Ordinal)) continue;
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    var attr = method.GetCustomAttribute<AgentToolAttribute>();
                    if (attr == null) continue;

                    var paramSchema = new Dictionary<string, object>();
                    var required = new List<string>();

                    foreach (var p in method.GetParameters())
                    {
                        var pa = p.GetCustomAttribute<AgentParamAttribute>();
                        // B2 参数卫生：Hidden 参数不进 LLM schema（C# 签名保留，执行路径不变）；
                        // workbookIndex 除工作簿管理工具外集中隐藏——历史使用 ~9.6% 且有 workbookName 替代。
                        if (pa?.Hidden == true ||
                            (p.Name == "workbookIndex" && !WorkbookIndexVisibleTools.Contains(attr.Name)))
                            continue;

                        var prop = new Dictionary<string, object>
                        {
                            ["type"] = GetJsonType(p.ParameterType),
                            ["description"] = pa?.Description ?? ""
                        };

                        paramSchema[p.Name] = prop;

                        if (pa?.Required == true || !p.HasDefaultValue)
                            required.Add(p.Name);
                    }

                    tools.Add(new ToolDefinition
                    {
                        Type = "function",
                        Function = new FunctionDefinition
                        {
                            Name = attr.Name, // 命名对齐(2026-10-09):注册名即正名,零转换
                            Description = attr.Description,
                            Parameters = new
                            {
                                type = "object",
                                properties = paramSchema,
                                required = required,
                                additionalProperties = false
                            }
                        }
                    });
                }
            }
            return tools;
        }

        private static string GetJsonType(Type type)
        {
            // P2-2:展开 Nullable<T>,否则 int?/double? 不匹配上面的 typeof(int) 等比较,落入 return "string"。
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
                return "integer";
            if (type == typeof(double) || type == typeof(float) || type == typeof(decimal))
                return "number";
            if (type == typeof(bool))
                return "boolean";
            if (type == typeof(int[]) || type == typeof(string[]))
                return "array";
            return "string";
        }
    }
}

using System;
using System.Collections.Generic;
using System.Text.Json;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Llm
{
    /// <summary>
    /// 宿主 schema 工具（ToolDefinition）→ MEAI 原生 ChatOptions.Tools 表示（Phase 1 蓝图 §7，
    /// 评审 R1-1A/R1-2 定为 P0 缺口的修复）：插件侧只认 MEAI 原生 AIFunctionDeclaration，
    /// 消除"宿主类型经 AdditionalProperties 跨界转型静默失败 = 工具被丢弃"。
    /// 借助 MEAI 10 的声明式工具类型：AIFunctionDeclaration 属性全只读且构造受保护，
    /// 子类 override 携带真实 schema——插件按基类（MEAI 类型）读取，宿主子类零跨界。
    /// </summary>
    internal sealed class HostSchemaTool : MEAI.AIFunctionDeclaration
    {
        private readonly string _name;
        private readonly string _description;
        private readonly JsonElement _schema;

        public HostSchemaTool(string name, string description, JsonElement schema)
        {
            _name = name;
            _description = description;
            _schema = schema;
        }

        public override string Name => _name;
        public override string Description => _description;
        public override JsonElement JsonSchema => _schema;
    }

    /// <summary>宿主 ↔ MEAI 原生工具表示映射。</summary>
    public static class PluginToolMapper
    {
        /// <summary>
        /// 宿主 ToolDefinition → MEAI 原生 AITool（AIFunctionDeclaration 子类）。
        /// Parameters（object：匿名对象/字典/JsonElement 均可）统一序列化为 JsonElement schema。
        /// </summary>
        public static MEAI.AITool ToNativeTool(ToolDefinition tool)
        {
            var fn = tool?.Function;
            var schema = fn?.Parameters is JsonElement je && je.ValueKind == JsonValueKind.Object
                ? je
                : NormalizeSchema(JsonSerializer.SerializeToElement(fn?.Parameters ?? new { }));
            return new HostSchemaTool(
                fn?.Name ?? "",
                fn?.Description ?? "",
                schema);
        }

        public static List<MEAI.AITool> ToNativeTools(IEnumerable<ToolDefinition> tools)
        {
            var result = new List<MEAI.AITool>();
            if (tools == null) return result;
            foreach (var td in tools)
                if (td?.Function != null && !string.IsNullOrEmpty(td.Function.Name))
                    result.Add(ToNativeTool(td));
            return result;
        }

        /// <summary>schema 兜底整形：非对象形态（null/标量）落空对象 schema。</summary>
        private static JsonElement NormalizeSchema(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                // 缺 type 的对象补 {"type":"object"}（线格式普遍要求）
                if (!element.TryGetProperty("type", out _))
                {
                    var obj = new Dictionary<string, object>();
                    foreach (var p in element.EnumerateObject())
                        obj[p.Name] = JsonSerializer.SerializeToElement(p.Value.Clone());
                    obj["type"] = "object";
                    return JsonSerializer.SerializeToElement(obj);
                }
                return element;
            }
            return JsonDocument.Parse("{\"type\":\"object\"}").RootElement.Clone();
        }
    }
}

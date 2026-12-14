using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace WinAgent.Core.Services;

/// <summary>
/// A lightweight JSON serializer that does NOT trigger JIT/GC-related
/// AccessViolationException when used on a COM STA thread.
/// System.Text.Json 8.x on .NET Framework 4.7.2 uses reflection emit
/// which can corrupt the runtime when COM RCWs are on the stack.
/// </summary>
public static class SafeJson
{
    public static string Serialize(object obj, bool indent = true)
    {
        var sb = new StringBuilder();
        WriteValue(sb, obj, indent ? 0 : -1);
        return sb.ToString();
    }

    /// <summary>工具结果仍保留缩进排版的紧凑长度阈值（更小的结果优先 UI/调试可读性）。</summary>
    public const int AdaptiveKeepPrettyThreshold = 2000;

    /// <summary>
    /// 工具结果出口的自适应序列化（2026-09-14 工具输出优化 WS2）：先紧凑序列化，
    /// ≤threshold 的重排为缩进形态，否则返回紧凑。大 JSON 结果的缩进开销实测 40-55%
    /// （conv1940 describe：紧凑 134K vs pretty 305K）；字符串值内部内容（VBA code 的
    /// \r\n 等）两种形态下逐字节一致，仅 JSON 自身排版不同。
    /// 护栏：本方法会序列化两次，入参必须可重复枚举（物化集合/纯内存 Select 投影），
    /// 禁止传入一次性懒枚举。
    /// </summary>
    public static string SerializeAdaptive(object obj, int threshold = AdaptiveKeepPrettyThreshold)
    {
        var compact = Serialize(obj, indent: false);
        return compact.Length <= threshold ? Serialize(obj, indent: true) : compact;
    }

    private static void WriteValue(StringBuilder sb, object value, int indent)
    {
        if (value == null || value == DBNull.Value)
        {
            sb.Append("null");
            return;
        }

        var type = value.GetType();

        if (value is string s)
        {
            WriteString(sb, s);
        }
        else if (value is bool b)
        {
            sb.Append(b ? "true" : "false");
        }
        else if (value is int || value is long || value is double || value is float || value is decimal
                 || value is short || value is byte || value is uint || value is ulong)
        {
            sb.Append(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
        }
        else if (value is DateTime dt)
        {
            WriteString(sb, dt.ToString("o"));
        }
        else if (value is IDictionary dict)
        {
            WriteDict(sb, dict, indent);
        }
        else if (value is IEnumerable enumerable && !(value is string))
        {
            WriteArray(sb, enumerable, indent);
        }
        else if (type.IsClass || (type.IsValueType && !type.IsPrimitive))
        {
            WriteObject(sb, value, type, indent);
        }
        else
        {
            WriteString(sb, value.ToString());
        }
    }

    private static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    // Only escape control chars; JSON allows raw UTF-8 for >= 0x20.
                    // Escaping non-ASCII made copy/export unreadable (你好 etc).
                    if (c < 0x20)
                        sb.Append($"\\u{((int)c):X4}");
                    else
                        sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    private static void WriteArray(StringBuilder sb, IEnumerable items, int indent)
    {
        sb.Append('[');
        bool first = true;
        int childIndent = indent >= 0 ? indent + 1 : -1;
        foreach (var item in items)
        {
            if (!first) sb.Append(',');
            if (indent >= 0) { sb.AppendLine(); Indent(sb, childIndent); }
            WriteValue(sb, item, childIndent);
            first = false;
        }
        if (!first && indent >= 0) { sb.AppendLine(); Indent(sb, indent); }
        sb.Append(']');
    }

    private static void WriteDict(StringBuilder sb, IDictionary dict, int indent)
    {
        sb.Append('{');
        bool first = true;
        int childIndent = indent >= 0 ? indent + 1 : -1;
        foreach (DictionaryEntry entry in dict)
        {
            if (!first) sb.Append(',');
            if (indent >= 0) { sb.AppendLine(); Indent(sb, childIndent); }
            // 注意：Dictionary 的 key 原样输出，不做 ToCamelCase。
            // 与 WriteObject（C# 属性名，需转 camelCase）不同——Dictionary 的 key
            // 在本项目中可能是数据值而非属性名（如 report.aliases 的 key 是真实标识符
            // "G076-A1"/"CGDD..."）。对这些 key 做首字母小写化会污染别名映射表，
            // 导致后续还原时物料码/订单号首字母被错误地小写化（bug：G076-A1→g076-A1）。
            // 本项目所有 Dictionary<string,*> 的 key 都已显式写成小写 camelCase
            // （如 "sheetName"/"usedRange"），无需转换。
            WriteString(sb, entry.Key.ToString());
            sb.Append(indent >= 0 ? ": " : ":");
            WriteValue(sb, entry.Value, childIndent);
            first = false;
        }
        if (!first && indent >= 0) { sb.AppendLine(); Indent(sb, indent); }
        sb.Append('}');
    }

    private static void WriteObject(StringBuilder sb, object obj, Type type, int indent)
    {
        sb.Append('{');
        bool first = true;
        int childIndent = indent >= 0 ? indent + 1 : -1;

        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead) continue;
            object val;
            try { val = prop.GetValue(obj); }
            catch { continue; }

            if (!first) sb.Append(',');
            if (indent >= 0) { sb.AppendLine(); Indent(sb, childIndent); }
            WriteString(sb, ToCamelCase(prop.Name));
            sb.Append(indent >= 0 ? ": " : ":");
            WriteValue(sb, val, childIndent);
            first = false;
        }
        if (!first && indent >= 0) { sb.AppendLine(); Indent(sb, indent); }
        sb.Append('}');
    }

    private static string ToCamelCase(string name)
    {
        if (string.IsNullOrEmpty(name) || char.IsLower(name[0])) return name;
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    private static void Indent(StringBuilder sb, int level)
    {
        for (int i = 0; i < level; i++) sb.Append("  ");
    }
}

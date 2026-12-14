using System;
using System.Text.RegularExpressions;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 凭据脱敏（WS5，2026-08-31 会话复盘：数据库连接串密码随工具调用参数/临时 VBA 明文落盘）。
    /// 只在"落盘边界"使用——AppLogger 写入前、ConversationStore 持久化前、导出前；
    /// 不碰 AgentLoop 发给 LLM 的在线消息（当次执行需要真实值）。
    /// 保守策略：仅当字符串含连接串上下文标记（Provider=/Data Source=/Initial Catalog/Driver=）
    /// 时才替换 Password=.../Pwd=... 片段，避免误伤普通单元格文本里恰好含 "password=" 的内容。
    /// 已知不覆盖：分段拼接的连接串（密码与上下文标记不在同一字符串）、alias_map 中
    /// 密码单独成键且连接串标记不在同一 JSON 串内的情形。
    /// </summary>
    public static class CredentialRedactor
    {
        // 值边界：到 ; 引号 或 空白为止（字段级应用时真实换行即终止；序列化后文本的 \n 转义
        // 序列可能被并入匹配导致多掩——可接受的过度脱敏方向，不产生泄露）。
        private static readonly Regex PasswordSegment = new Regex(
            @"(?i)(?<key>password|pwd)\s*=\s*[^;""'\s]+",
            RegexOptions.Compiled);

        private static readonly Regex ContextMarker = new Regex(
            @"(?i)(provider|data\s+source|initial\s+catalog|driver)\s*=",
            RegexOptions.Compiled);

        public static string Redact(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;

            // 热路径预检：绝大多数日志/消息不含 '=' 或不含 password/pwd，直接跳过正则。
            var lower = input.ToLowerInvariant();
            if (lower.IndexOf('=') < 0) return input;
            if (lower.IndexOf("password") < 0 && lower.IndexOf("pwd") < 0) return input;
            if (!ContextMarker.IsMatch(input)) return input;

            return PasswordSegment.Replace(input, m => m.Groups["key"].Value + "=***");
        }
    }
}

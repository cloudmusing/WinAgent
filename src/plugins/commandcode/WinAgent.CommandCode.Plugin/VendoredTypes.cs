using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.Json;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.CommandCode.Plugin
{
    // ─────────────────────────────────────────────────────────────────────────────
    // vendored 宿主类型（蓝图 §7 迁移表：约 9 个宿主类型 vendor 复制进插件，
    // 与宿主侧实现逐行同源；改动须两处同步）。命名空间收进插件内，互不干扰。
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>LLM 层错误（vendored 自宿主 OpenAiClient.cs）。</summary>
    internal class LlmException : Exception
    {
        public LlmException(string message) : base(message) { }
    }

    /// <summary>可重试 HTTP 错误（vendored 自宿主 OpenAiClient.cs）。</summary>
    internal class RetryableHttpException : Exception
    {
        public int StatusCode { get; }
        public string ResponseBody { get; }
        public RetryableHttpException(int statusCode, string body)
            : base($"HTTP {statusCode}: {body}")
        {
            StatusCode = statusCode;
            ResponseBody = body;
        }
    }

    /// <summary>重试策略（vendored 自宿主 RetryPolicy.cs；JitterRangeMs 为 Phase 3 注入缝追加）。</summary>
    internal class RetryPolicy
    {
        public int MaxRetries { get; set; } = 8;
        public int InitialBackoffMs { get; set; } = 1000;
        public int MaxBackoffMs { get; set; } = 128000;
        /// <summary>退避抖动上限（默认 1000 与宿主同源；夹具注入 retryBackoffMs 时归零保确定性）。</summary>
        public int JitterRangeMs { get; set; } = 1000;

        private static readonly HashSet<int> RetryableStatusCodes = new HashSet<int>
        {
            408, 409, 429, 500, 502, 503, 504
        };

        public bool IsRetryableStatusCode(int statusCode) => RetryableStatusCodes.Contains(statusCode);

        public bool IsRetryableException(Exception ex)
        {
            return ex is WebException
                || ex is System.Net.Sockets.SocketException
                || ex is TimeoutException
                || ex is IOException;
        }

        public int GetBackoffMs(int attempt)
        {
            // Exponential: initialBackoff * 2^(attempt-1) + random jitter [0, JitterRangeMs)
            var baseDelay = InitialBackoffMs * (1 << Math.Min(attempt, 20));
            if (baseDelay < 0 || baseDelay > MaxBackoffMs)
                baseDelay = MaxBackoffMs;
            var jitter = JitterRangeMs > 0 ? _random.Next(0, JitterRangeMs) : 0;
            return Math.Min(baseDelay + jitter, MaxBackoffMs);
        }

        private static readonly Random _random = new Random();
    }

    /// <summary>流事件类型（vendored 自宿主 LlmTypes.cs，插件仅用 Retry）。</summary>
    internal enum StreamEventType
    {
        TextDelta,
        ToolCallDelta,
        ReasoningDelta,
        Done,
        Error,
        /// <summary>流被中途断开、即将重试。接收方应清空本轮已投递的半截内容，避免重试成功后内容重复。</summary>
        Retry
    }

    internal class StreamEvent
    {
        public StreamEventType Type { get; set; }
    }

    /// <summary>
    /// 宿主侧控制事件约定（vendored 自宿主 MeaiMapper 常量与 TryMapEvent 的 Retry 分支）。
    /// 注意：这两个键是宿主 AgentLoop 消费的线约定（旧版沿革命名），跨界不可改。
    /// </summary>
    internal static class ControlEvents
    {
        internal const string ControlEventKey = "winagent_control_event";

        /// <summary>Retry 事件 → MEAI 更新（与宿主 MeaiMapper.TryMapEvent Retry 分支同源）。</summary>
        public static bool TryMapRetryEvent(out MEAI.ChatResponseUpdate update)
        {
            update = new MEAI.ChatResponseUpdate
            {
                AdditionalProperties = new MEAI.AdditionalPropertiesDictionary
                {
                    [ControlEventKey] = "retry"
                }
            };
            return true;
        }
    }

    /// <summary>
    /// tool arguments JSON 解析（vendored 自宿主 MeaiMapper.ParseArgumentsToDict/JsonElementToObject，
    /// 与原实现逐分支同源）。
    /// </summary>
    internal static class ArgumentsUtil
    {
        public static IDictionary<string, object?> ParseArgumentsToDict(string json)
        {
            var result = new Dictionary<string, object?>();
            if (string.IsNullOrEmpty(json)) return result;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        result[prop.Name] = JsonElementToObject(prop.Value);
                }
            }
            catch { }
            return result;
        }

        private static object? JsonElementToObject(JsonElement el)
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.String: return el.GetString();
                case JsonValueKind.Number:
                    return el.TryGetInt64(out var l) ? l : el.GetDouble();
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Null: return null;
                case JsonValueKind.Array:
                {
                    var list = new List<object?>();
                    foreach (var item in el.EnumerateArray())
                        list.Add(JsonElementToObject(item));
                    return list;
                }
                case JsonValueKind.Object:
                {
                    var dict = new Dictionary<string, object?>();
                    foreach (var prop in el.EnumerateObject())
                        dict[prop.Name] = JsonElementToObject(prop.Value);
                    return dict;
                }
                default: return null;
            }
        }
    }
}

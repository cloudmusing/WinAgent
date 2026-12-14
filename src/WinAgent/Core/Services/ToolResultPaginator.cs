using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WinAgent.Core.Services
{
    /// <summary>
    /// 工具结果分页辅助(阶段3):对 JSON 结果里的指定数组字段做 offset/limit 分页,
    /// 保留所有其他字段,注入 shown/total/hasMore/offset/nextOffset 元数据。
    /// 用 JsonElement.WriteTo 做 raw-token 拷贝保数字精度(与 PrivacyPipeline.Truncate 同模式)。
    ///
    /// 适用:列表型工具(comments/search_vba_code/merged_cells 等)——proxy 返回全部,Core 层切片。
    /// 数据规模可控(comments/matches 通常几百),无需 proxy 层子范围。
    /// 二维型工具(read_range_data)不适用本方法,走 proxy 层子范围读取(2026-09-21 M3 并名后)。
    /// </summary>
    public static class ToolResultPaginator
    {
        private static readonly JsonWriterOptions PrettyOpts =
            new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private static readonly JsonWriterOptions CompactOpts =
            new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>
        /// 对 json 的 arrayField 数组分页。limit=null/&lt;=0 用 defaultLimit。
        /// 返回新 JSON:原数组替换为 [offset, offset+limit) 切片,其余字段原样,
        /// 追加 shown/total/hasMore/offset[/nextOffset] 元数据。
        /// json 非对象、无该数组字段、或解析失败时原样返回(不改动,交给截断引擎兜底)。
        /// </summary>
        public static string Paginate(string json, string arrayField, int offset, int? limit, int defaultLimit = 200)
        {
            if (offset < 0) offset = 0;
            int effLimit = (limit.HasValue && limit.Value > 0) ? limit.Value : defaultLimit;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return json;
                if (!root.TryGetProperty(arrayField, out var arr) || arr.ValueKind != JsonValueKind.Array)
                    return json;

                var all = new List<JsonElement>();
                foreach (var item in arr.EnumerateArray()) all.Add(item);
                int total = all.Count;
                int take = Math.Min(effLimit, Math.Max(0, total - offset));
                bool hasMore = offset + take < total;

                // WS2（2026-09-14）：分页器重写整个 JSON，此前固定 Indented=true——上游即便已
                // 紧凑也会被重新缩进化。改为先紧凑写，≤ SafeJson.AdaptiveKeepPrettyThreshold 才
                // 重排缩进（小结果保 UI 可读）。红线：本类只用 DOM raw-token API
                // （JsonElement.WriteTo/Utf8JsonWriter），不得引入 JsonSerializer.Serialize<T>
                //（反射发射在 COM STA 线程有崩溃风险，见 SafeJson 头注）。
                string Write(JsonWriterOptions opts)
                {
                    using var ms = new MemoryStream();
                    using (var writer = new Utf8JsonWriter(ms, opts))
                    {
                        writer.WriteStartObject();
                        foreach (var prop in root.EnumerateObject())
                        {
                            if (prop.Name == arrayField)
                            {
                                writer.WritePropertyName(arrayField);
                                writer.WriteStartArray();
                                for (int i = 0; i < take; i++) all[offset + i].WriteTo(writer);
                                writer.WriteEndArray();
                            }
                            else prop.WriteTo(writer);
                        }
                        writer.WritePropertyName("shown"); writer.WriteNumberValue(take);
                        writer.WritePropertyName("total"); writer.WriteNumberValue(total);
                        writer.WritePropertyName("hasMore"); writer.WriteBooleanValue(hasMore);
                        writer.WritePropertyName("offset"); writer.WriteNumberValue(offset);
                        if (hasMore)
                        {
                            writer.WritePropertyName("nextOffset"); writer.WriteNumberValue(offset + take);
                        }
                        writer.WriteEndObject();
                    }
                    return Encoding.UTF8.GetString(ms.ToArray());
                }

                var compact = Write(CompactOpts);
                return compact.Length <= SafeJson.AdaptiveKeepPrettyThreshold ? Write(PrettyOpts) : compact;
            }
            catch
            {
                return json;  // 解析失败原样返回(交给截断引擎兜底)
            }
        }
    }
}

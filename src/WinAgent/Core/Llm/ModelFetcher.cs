using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;

namespace WinAgent.Core.Llm
{
    /// <summary>从供应商拉取到的一条模型记录（参考 cc-switch FetchedModel）。</summary>
    public class FetchedModel
    {
        public string Id { get; set; }
        /// <summary>厂商/归属（OpenAI /v1/models 返回的 owned_by），可能为空。</summary>
        public string OwnedBy { get; set; }
    }

    /// <summary>
    /// 从供应商拉取可用模型列表（OpenAI 兼容 GET /models 端点）。
    /// 参考实现：cc-switch fetch_models_for_config。
    /// Phase 1 蓝图 §5.5（2026-10-07）：签名增 provider 参数——按名检测的插件供应商必须先问插件链
    /// （无 provider 名的旧签名对网关型插件永远拉不到目录，评审 R1-1E）。
    /// </summary>
    public static class ModelFetcher
    {
        /// <summary>
        /// 拉取模型列表。provider 为用户填的供应商名（插件链按名检测，可空）；
        /// baseUrl 为供应商根地址（如 https://api.deepseek.com）；apiKey 可空（Ollama 等本地端点无需鉴权）。
        /// </summary>
        public static List<FetchedModel> Fetch(string provider, string baseUrl, string apiKey)
        {
            // 插件链优先（蓝图 §5.5）：插件认领即用其目录；认领但不提供目录 → 报错，
            // 不回落通用 GET /models（网关型必 404 误导用户）；无插件认领 → 走原内置逻辑（零回归）
            var plugins = Core.Plugins.PluginLoader.EnsureInstanceLoaded();
            if (plugins.ActivePlugins.Count > 0)
            {
                var result = plugins.TryGetModelCatalog(new WinAgent.Plugins.Abstractions.HarnessProviderContext
                {
                    Provider = provider,
                    BaseUrl = baseUrl,
                    ApiKey = apiKey,
                    Properties = new Dictionary<string, string>(),
                });
                if (result != null)
                {
                    if (result.Catalog == null)
                        throw new ModelFetchException("pluginNoCatalog");
                    // 保留插件目录顺序（策划过的家族分组），仅做契约→UI 类型映射
                    return result.Catalog
                        .Select(m => new FetchedModel { Id = m.Id, OwnedBy = m.OwnedBy })
                        .ToList();
                }
            }

            if (string.IsNullOrWhiteSpace(baseUrl))
                throw new ModelFetchException("noBaseUrl");

            // Command Code（cmdc）目录——2026-10-07 用户裁定"先注释禁用"内置捷径：
            // cmdc 系供应商的目录一律经插件链（commandcode 插件 sidecar 85 条）；
            // 插件未启用时此处不再兜底（通用 GET /models 对网关型必 404，如实报错）。
            // if (baseUrl.IndexOf("commandcode.ai", StringComparison.OrdinalIgnoreCase) >= 0)
            //     return CommandCodeModelCatalog.Fetch();

            bool isOllama = ProviderAdapter.IsOllama(baseUrl);
            ServicePointManager.Expect100Continue = true;
            if (!isOllama)
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            // 候选端点：尝试 /v1/models 与 /models（兜底，部分供应商只暴露其一）
            var url = baseUrl.TrimEnd('/');
            var candidates = new List<string>();
            if (url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                candidates.Add(url + "/models");
            else
            {
                candidates.Add(url + "/v1/models");
                candidates.Add(url + "/models");
            }

            Exception lastError = null;
            foreach (var endpoint in candidates)
            {
                try
                {
                    return DoFetch(endpoint, apiKey, isOllama);
                }
                catch (ModelFetchException) { throw; } // 明确错误直接抛
                catch (WebException wex)
                {
                    lastError = wex;
                    var code = (wex.Response as HttpWebResponse)?.StatusCode;
                    // 404/405 → 试下一个候选端点
                    if (code == HttpStatusCode.NotFound || code == HttpStatusCode.MethodNotAllowed)
                        continue;
                    // 鉴权失败 / 其它 → 直接终止
                    throw new ModelFetchException(DescribeWebError(wex));
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    continue;
                }
            }

            throw new ModelFetchException("allCandidatesFailed");
        }

        private static List<FetchedModel> DoFetch(string endpoint, string apiKey, bool isOllama)
        {
            AppLogger.Info($"[ModelFetcher] GET {endpoint}");

            var httpReq = (HttpWebRequest)WebRequest.Create(endpoint);
            httpReq.Method = "GET";
            httpReq.Accept = "application/json";
            httpReq.Timeout = 20000;
            httpReq.ReadWriteTimeout = 20000;
            if (!string.IsNullOrEmpty(apiKey) && !isOllama)
                httpReq.Headers.Add("Authorization", "Bearer " + apiKey);

            HttpWebResponse httpResp;
            try
            {
                httpResp = (HttpWebResponse)httpReq.GetResponse();
            }
            catch (WebException wex)
            {
                // 包装成带状态码语义的错误，交由调用方翻译
                throw new WebException(DescribeWebError(wex), wex, wex.Status, wex.Response);
            }

            string body;
            using (var stream = httpResp.GetResponseStream())
                body = ReadStream(stream);

            return ParseModels(body);
        }

        // OpenAI /v1/models 返回 { "data": [ {"id","object","owned_by"}, ... ] }
        private static List<FetchedModel> ParseModels(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                throw new ModelFetchException("emptyBody");

            using (var doc = JsonDocument.Parse(body))
            {
                var result = new List<FetchedModel>();

                // 标准：根对象有 data 数组
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("data", out var dataEl) &&
                    dataEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in dataEl.EnumerateArray())
                    {
                        var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        var ownedBy = item.TryGetProperty("owned_by", out var obEl) ? obEl.GetString() : null;
                        result.Add(new FetchedModel { Id = id, OwnedBy = ownedBy });
                    }
                }
                // 兜底：根对象本身就是数组
                else if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        var ownedBy = item.TryGetProperty("owned_by", out var obEl) ? obEl.GetString() : null;
                        result.Add(new FetchedModel { Id = id, OwnedBy = ownedBy });
                    }
                }

                if (result.Count == 0)
                    throw new ModelFetchException("noModels");

                result.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
                return result;
            }
        }

        private static string DescribeWebError(WebException wex)
        {
            var code = (wex.Response as HttpWebResponse)?.StatusCode;
            if (code == HttpStatusCode.Unauthorized || code == HttpStatusCode.Forbidden)
                return "authFailed";
            if (code == HttpStatusCode.NotFound || code == HttpStatusCode.MethodNotAllowed)
                return "endpointNotFound";
            return "failed";
        }

        private static string ReadStream(Stream stream)
        {
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }
    }

    /// <summary>
    /// 模型拉取错误。Message 为错误键（noBaseUrl/authFailed/endpointNotFound/allCandidatesFailed/noModels/timeout/failed），
    /// 由 UI 层翻译成本地化提示。
    /// </summary>
    public class ModelFetchException : Exception
    {
        public ModelFetchException(string key) : base(key) { }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using WinAgent.Core.Services;

namespace WinAgent.Core.Configuration
{
    /// <summary>
    /// models.dev 模型元数据目录（opencode/pi 同源方案，2026-09-14 接入；同日 v2 富化）：
    /// https://models.dev/api.json 提供社区维护的每模型 limit.context/limit.output/cost/能力，
    /// 替代「UI 静态默认 32768/4096」——用户没填上下文大小时也能拿到真实窗口与输出上限。
    /// 缓存：%AppData%\WinAgent\models-dev.json，TTL 7 天；过期/缺失由后台线程刷新，
    /// 首次无缓存时当次解析降级（TryGetLimits 返回 false，行为与接入前完全一致）。
    ///
    /// 线程模型（2026-09-14 审核裁定）：
    /// - _index 为 volatile，发布后整个 CatalogIndex/CatalogModel 不可变（get-only），
    ///   读方法一次快照到局部变量，方法内不二次读静态字段；
    /// - 运行时 API（TryGetLimits/IsAvailable）保持懒加载（EnsureIndex 读盘+解析仅限后台线程）；
    /// - UI API（IsReady/SearchModels/TryGetModel）纯快照、绝不触发 EnsureIndex——
    ///   4.6MB 解析 1-3s 只许发生在 WarmUpAsync 或运行时链路；
    /// - 坏缓存负缓存（_cacheBrokenUntil）+ .bad 改名：修掉「离线+坏缓存时每次调用重复
    ///   4.6MB 读盘解析」的既有缺陷；WriteAtomic 带 PID + File.Replace 消除双进程实例并发空窗。
    ///
    /// 解析链位置（ModelConfig）：显式 ContextWindows[modelId] > 目录 > 条目顶层静态值。
    /// 匹配：全供应商扁平索引，id 忽略大小写；目录键与查询 id 均支持「厂商前缀/短名」容差。
    /// 聚合：同 id 多供应商——Context/Output/名称/日期取首遇（运行时语义逐字节不变），
    /// 价格 min~max 聚合（null=目录无价 不参与，0=免费 参与），ProviderCount 计数，
    /// AnyToolCallFalse=任一家显式 false（保守警示口径）。
    /// </summary>
    public static class ModelsDevCatalog
    {
        private const string ApiUrl = "https://models.dev/api.json";
        private static readonly TimeSpan CacheTtl = TimeSpan.FromDays(7);
        private static readonly TimeSpan FetchRetryBackoff = TimeSpan.FromMinutes(10);
        private static readonly object Gate = new object();

        private static volatile CatalogIndex _index;
        private static bool _fetchDispatched;
        private static DateTime _lastFetchAttemptUtc = DateTime.MinValue;
        private static DateTime _cacheBrokenUntil = DateTime.MinValue;
        private static string _cachePath;

        /// <summary>测试注入点：非 null 时完全替代缓存文件/网络（返回原始 JSON），NUnit 专用。</summary>
        internal static Func<string> TestJsonSource;

        /// <summary>测试注入点：非 null 时缓存读写指向该路径（不碰生产 %AppData%）。</summary>
        internal static string TestCachePathOverride;

        /// <summary>测试注入点：true 时禁止派发网络拉取（断言纯快照语义用）。</summary>
        internal static bool SuppressNetworkFetch;

        /// <summary>
        /// 目录是否已有可用数据（触发懒加载）。**仅限后台线程**（解析 4.6MB 需 1-3s）；
        /// UI 线程一律用 IsReady（纯快照）。
        /// </summary>
        public static bool IsAvailable
        {
            get
            {
                EnsureIndex();
                var idx = _index;
                return idx != null && idx.ById.Count > 0;
            }
        }

        /// <summary>纯快照就绪查询：只 peek 内存索引，不读盘、不解析、不派发网络。UI 专用。</summary>
        public static bool IsReady
        {
            get
            {
                var idx = _index;
                return idx != null && idx.ById.Count > 0;
            }
        }

        /// <summary>
        /// 查询模型限额（运行时解析链入口，后台线程）。命中返回 true 并给出目录的 context/output；
        /// 未收录/无缓存返回 false（调用方回落自身默认链）。
        /// </summary>
        public static bool TryGetLimits(string modelId, out int contextWindow, out int maxOutputTokens)
        {
            contextWindow = 0;
            maxOutputTokens = 0;
            if (string.IsNullOrEmpty(modelId)) return false;
            EnsureIndex();

            var idx = _index;
            if (idx == null || idx.ById.Count == 0) return false;
            if (!TryGetCore(idx, modelId, out var m)) return false;
            contextWindow = m.Context;
            maxOutputTokens = m.Output;
            return m.Context > 0 || m.Output > 0;
        }

        /// <summary>精确单查（UI 行内回显/对比用）：纯快照 + 大小写/厂商前缀容差（与 TryGetLimits 同规则）。</summary>
        public static bool TryGetModel(string modelId, out CatalogModel model)
        {
            model = null;
            if (string.IsNullOrEmpty(modelId)) return false;
            var idx = _index;
            if (idx == null || idx.ById.Count == 0) return false;
            return TryGetCore(idx, modelId, out model);
        }

        /// <summary>
        /// 模糊搜索（UI 建议下拉用）：纯快照。**单字符起即匹配**（2026-09-16 用户定稿：模型ID框
        /// 与供应商框一致的边输边滤）；query 空/null/空白或 topN&lt;=0 或未就绪 → 空表。
        /// 排序：id 前缀命中 &gt; id 包含 &gt; name 包含；同分保持索引构建序（稳定，防下拉闪烁）。
        /// 别名与全量键指向同一模型只出一项（Ordered 本身按模型去重，展示用 ShortId 裸键形态）。
        /// </summary>
        public static List<CatalogModel> SearchModels(string query, int topN = 10)
        {
            var result = new List<CatalogModel>();
            var q = query?.Trim();
            if (string.IsNullOrEmpty(q) || topN <= 0) return result;

            var idx = _index;
            if (idx == null || idx.ById.Count == 0) return result;

            var scored = new List<KeyValuePair<int, CatalogModel>>();
            foreach (var m in idx.Ordered)
            {
                int score;
                if ((m.ShortId != null && m.ShortId.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                    || m.Id.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                    score = 0;
                else if ((m.ShortId != null && m.ShortId.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    || m.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    score = 1;
                else if (!string.IsNullOrEmpty(m.Name) && m.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    score = 2;
                else
                    continue;
                scored.Add(new KeyValuePair<int, CatalogModel>(score, m));
            }

            foreach (var hit in scored.OrderBy(h => h.Key))
            {
                result.Add(hit.Value);
                if (result.Count >= topN) break;
            }
            return result;
        }

        /// <summary>
        /// 供应商模糊搜索（供应商下拉用）：纯快照。id/显示名 前缀 &gt; 包含；同分保持目录序。
        /// **单字符起即匹配**（2026-09-16 用户定稿：供应商框一边输入一边过滤，从第一个字符起出候选；
        /// 空查询由调用方自行走 TopProviders 热度列表）。
        /// **中文/品牌别名**（2026-09-16 用户实测：输入"智谱codingplan"/"kimi"零命中——目录全英文条目，
        /// 过滤下拉看似不存在）：别名与查询双向包含即命中（"智谱codingplan"含别名"智谱"→zhipuai 家族；
        /// "kimi"→moonshot 家族）。目标 id 不在目录时该别名自然无命中。query 空/null/空白 → 空表。
        /// </summary>
        public static List<CatalogProvider> SearchProviders(string query, int topN = 8)
        {
            var result = new List<CatalogProvider>();
            var q = query?.Trim();
            if (string.IsNullOrEmpty(q) || topN <= 0) return result;
            var idx = _index;
            if (idx == null || idx.ProvidersOrdered == null || idx.ProvidersOrdered.Count == 0) return result;

            var scored = new List<KeyValuePair<int, CatalogProvider>>();
            foreach (var p in idx.ProvidersOrdered)
            {
                if (p == null) continue;
                int score;
                if (p.Id.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(p.Name) && p.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)))
                    score = 0;
                else if (p.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || (!string.IsNullOrEmpty(p.Name) && p.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                    score = 1;
                else if ((score = AliasScore(q, p.Id)) < 0)
                    continue;
                scored.Add(new KeyValuePair<int, CatalogProvider>(score, p));
            }
            foreach (var hit in scored.OrderBy(h => h.Key))
            {
                result.Add(hit.Value);
                if (result.Count >= topN) break;
            }
            return result;
        }

        /// <summary>中文/品牌别名 → 目录供应商 id（id 均为 api.json 实测条目；仅作用于匹配不改目录数据）。
        /// internal 可变表：测试注入临时别名用。</summary>
        internal static readonly Dictionary<string, string[]> ProviderAliases = new Dictionary<string, string[]>
        {
            ["智谱"] = new[] { "zhipuai", "zhipuai-coding-plan" },
            ["zhipu"] = new[] { "zhipuai", "zhipuai-coding-plan" },
            ["kimi"] = new[] { "moonshotai", "moonshotai-cn", "kimi-for-coding" },
            ["月之暗面"] = new[] { "moonshotai", "moonshotai-cn", "kimi-for-coding" },
            ["月暗"] = new[] { "moonshotai", "moonshotai-cn", "kimi-for-coding" },
            ["深度求索"] = new[] { "deepseek" },
            ["通义"] = new[] { "alibaba", "alibaba-cn", "alibaba-coding-plan", "alibaba-coding-plan-cn", "alibaba-token-plan", "alibaba-token-plan-cn" },
            ["千问"] = new[] { "alibaba", "alibaba-cn", "alibaba-coding-plan", "alibaba-coding-plan-cn", "alibaba-token-plan", "alibaba-token-plan-cn" },
            ["阿里"] = new[] { "alibaba", "alibaba-cn", "alibaba-coding-plan", "alibaba-coding-plan-cn", "alibaba-token-plan", "alibaba-token-plan-cn" },
            ["qwen"] = new[] { "alibaba", "alibaba-cn", "alibaba-coding-plan", "alibaba-coding-plan-cn", "alibaba-token-plan", "alibaba-token-plan-cn" },
            ["豆包"] = new[] { "volcengine", "volcengine-coding-plan" },
            ["火山"] = new[] { "volcengine", "volcengine-coding-plan" },
            ["方舟"] = new[] { "volcengine", "volcengine-coding-plan" },
            ["硅基流动"] = new[] { "siliconflow", "siliconflow-cn" },
            ["海螺"] = new[] { "minimax", "minimax-cn", "minimax-coding-plan", "minimax-cn-coding-plan" },
            ["腾讯"] = new[] { "tencent-coding-plan", "tencent-token-plan", "tencent-tokenhub" },
            ["混元"] = new[] { "tencent-coding-plan", "tencent-token-plan", "tencent-tokenhub" },
            ["阶跃"] = new[] { "stepfun", "stepfun-ai", "stepfun-ai-step-plan", "stepfun-step-plan" },
            ["阶跃星辰"] = new[] { "stepfun", "stepfun-ai", "stepfun-ai-step-plan", "stepfun-step-plan" },
            ["谷歌"] = new[] { "google", "google-vertex" },
        };

        /// <summary>别名匹配得分：别名与查询任一方以另一方为前缀=0，互相包含=1；无命中 -1。</summary>
        private static int AliasScore(string q, string providerId)
        {
            foreach (var kv in ProviderAliases)
            {
                var targeted = false;
                foreach (var t in kv.Value)
                    if (string.Equals(t, providerId, StringComparison.OrdinalIgnoreCase)) { targeted = true; break; }
                if (!targeted) continue;
                var a = kv.Key;
                if (a.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                    || q.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                    return 0;
                if (a.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || q.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0)
                    return 1;
            }
            return -1;
        }

        /// <summary>
        /// 供应商热度前 N（2026-09-15 供应商下拉目录化：空文本/短文本点开下拉时的默认列表）：纯快照。
        /// 排序：ModelCount 降序（LINQ 稳定排序，同数保持目录序）。未就绪/topN&lt;=0 → 空表。
        /// </summary>
        public static List<CatalogProvider> TopProviders(int topN = 20)
        {
            var result = new List<CatalogProvider>();
            if (topN <= 0) return result;
            var idx = _index;
            if (idx == null || idx.ProvidersOrdered == null || idx.ProvidersOrdered.Count == 0) return result;
            foreach (var p in idx.ProvidersOrdered.OrderByDescending(p => p.ModelCount))
            {
                if (p == null) continue;
                result.Add(p);
                if (result.Count >= topN) break;
            }
            return result;
        }

        /// <summary>
        /// 某供应商在目录中供应的模型（模型ID下拉的供应商过滤视图，2026-09-16 用户定稿：
        /// 选定供应商后候选=该供应商供应的模型；拉取列表另论）：纯快照，按目录构建序。
        /// providerId 忽略大小写；未就绪/未知供应商/topN&lt;=0 → 空表。
        /// </summary>
        public static List<CatalogModel> ProviderModels(string providerId, int topN = 300)
        {
            var result = new List<CatalogModel>();
            if (string.IsNullOrEmpty(providerId) || topN <= 0) return result;
            var idx = _index;
            if (idx == null || idx.Ordered == null) return result;
            foreach (var m in idx.Ordered)
            {
                if (m == null || !m.HasProvider(providerId)) continue;
                result.Add(m);
                if (result.Count >= topN) break;
            }
            return result;
        }

        /// <summary>按 provider id（精确，忽略大小写）或显示名（精确，忽略大小写）查供应商。纯快照。</summary>
        public static bool TryGetProviderByIdOrName(string text, out CatalogProvider provider)
        {
            provider = null;
            var key = text?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(key)) return false;
            var idx = _index;
            if (idx == null || idx.Providers == null) return false;
            if (idx.Providers.TryGetValue(key, out provider)) return true;
            return idx.NamesLower != null && idx.NamesLower.TryGetValue(key, out var pid)
                && idx.Providers.TryGetValue(pid, out provider);
        }

        /// <summary>
        /// 按 BaseUrl 反查供应商（host 级匹配，端口保留/路径忽略）：纯快照。
        /// 实测 5/7 用户端点可命中；未收录（自建中转）返回 false，调用方退化为不过滤。
        /// </summary>
        public static bool TryGetProviderByBaseUrl(string baseUrl, out CatalogProvider provider)
        {
            provider = null;
            var url = baseUrl?.Trim();
            if (string.IsNullOrEmpty(url)) return false;
            var idx = _index;
            if (idx == null || idx.ApiHosts == null || idx.ApiHosts.Count == 0) return false;
            if (!TryExtractHost(url, out var host)) return false;
            return idx.ApiHosts.TryGetValue(host, out var pid)
                && idx.Providers.TryGetValue(pid, out provider);
        }
        /// <summary>
        /// 后台预热（UI 打开编辑视图时调用）：Task.Run(EnsureIndex)，可选完成回调
        /// （回调在后台线程触发，UI 需自行 Dispatcher.BeginInvoke 刷新）——解决
        /// 「用户比后台快」竞态下就绪翻转后 UI 停在"拉取中"。
        /// </summary>
        public static Task WarmUpAsync(Action onReady = null)
        {
            var t = Task.Run((Action)EnsureIndex);
            if (onReady != null)
                t = t.ContinueWith(_ => onReady(), TaskScheduler.Default);
            return t;
        }

        /// <summary>
        /// 丢弃内存索引与负缓存，下次访问重读缓存/重派拉取（测试与手动刷新入口）。
        /// 注意：不清 TestJsonSource（程序集级钉空协议由 fixture 自管）。
        /// </summary>
        public static void Reset()
        {
            lock (Gate)
            {
                _index = null;
                _fetchDispatched = false;
                _cacheBrokenUntil = DateTime.MinValue;
                _cachePath = null;
                TestCachePathOverride = null;
                SuppressNetworkFetch = false;
            }
        }

        private static string CachePath =>
            TestCachePathOverride ?? (_cachePath ?? (_cachePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "WinAgent", "models-dev.json")));

        private static bool TryGetCore(CatalogIndex idx, string modelId, out CatalogModel model)
        {
            var key = modelId.Trim().ToLowerInvariant();
            if (idx.ById.TryGetValue(key, out model)) return true;
            // 带厂商前缀的查询 id（"deepseek-ai/x"、"openai/x"）去前缀再匹配
            var slash = key.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < key.Length)
                return idx.ById.TryGetValue(key.Substring(slash + 1), out model);
            return false;
        }

        private static void EnsureIndex()
        {
            if (_index != null) return;
            lock (Gate)
            {
                if (_index != null) return;

                if (TestJsonSource != null)
                {
                    // 测试模式：绝不触网/读盘，索引只来自注入的 JSON
                    _index = ParseIndex(TestJsonSource());
                    return;
                }

                // 负缓存：坏缓存退避期内不再读盘（离线+坏缓存时防每次调用重复 4.6MB 读盘解析）
                if (DateTime.UtcNow >= _cacheBrokenUntil)
                {
                    try
                    {
                        if (File.Exists(CachePath))
                        {
                            var json = File.ReadAllText(CachePath);
                            var parsed = ParseIndex(json);
                            if (parsed != null && parsed.ById.Count > 0)
                            {
                                _index = parsed;
                                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(CachePath);
                                if (age < CacheTtl) return; // 缓存新鲜
                            }
                            else if (parsed == null)
                            {
                                QuarantineBrokenCache();
                                _cacheBrokenUntil = DateTime.UtcNow + FetchRetryBackoff;
                            }
                            // 解析成功但为空目录：视同缺失（无害小文件），不设负缓存
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"[ModelsDev] 读缓存失败，将尝试拉取： {ex.Message}");
                    }
                }

                DispatchBackgroundFetchLocked();
            }
        }

        private static void QuarantineBrokenCache()
        {
            try
            {
                if (!File.Exists(CachePath)) return;
                var bad = CachePath + ".bad";
                if (File.Exists(bad)) File.Delete(bad);
                File.Move(CachePath, bad);
                AppLogger.Warn($"[ModelsDev] 缓存解析失败（损坏 JSON），已改名保留现场： {bad}");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[ModelsDev] 坏缓存改名失败： {ex.Message}");
            }
        }

        private static void DispatchBackgroundFetchLocked()
        {
            if (SuppressNetworkFetch) return;
            if (_fetchDispatched) return;
            if (DateTime.UtcNow - _lastFetchAttemptUtc < FetchRetryBackoff) return;
            _fetchDispatched = true;
            _lastFetchAttemptUtc = DateTime.UtcNow;

            var capturedPath = CachePath;
            Task.Run(() =>
            {
                try
                {
                    var json = DownloadJson(ApiUrl);
                    var parsed = ParseIndex(json);
                    if (parsed == null || parsed.ById.Count == 0)
                    {
                        AppLogger.Warn("[ModelsDev] 拉取成功但解析为空，保留旧缓存");
                        return;
                    }
                    WriteAtomic(capturedPath, json);
                    _index = parsed;
                    AppLogger.Info($"[ModelsDev] 目录刷新成功：{parsed.ById.Count} 个模型条目 → {capturedPath}");
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"[ModelsDev] 拉取失败（降级用缓存/静态默认）： {ex.Message}");
                }
                finally
                {
                    lock (Gate) _fetchDispatched = false;
                }
            });
        }

        private static string DownloadJson(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 30000;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            // 中性浏览器 UA：旧值 "WinAgent-AddIn/1.0" 是产品族前身名，随请求发往 models.dev 会暴露客户端身份
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var reader = new StreamReader(stream))
            {
                return reader.ReadToEnd();
            }
        }

        /// <summary>
        /// 跨进程安全原子写：tmp 带 PID 防多实例互踩；File.Replace 消除 Delete 与 Move
        /// 之间的空窗（net472 无 Move(overwrite)）。
        /// </summary>
        private static void WriteAtomic(string path, string content)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + "." + Process.GetCurrentProcess().Id + ".tmp";
            File.WriteAllText(tmp, content);
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }

        /// <summary>
        /// 解析 api.json：{ "<provider>": { "models": { "<model-id>": { "limit": {...}, "cost": {...}, ... } } } }。
        /// **按身份聚合**（2026-09-15 修复）：同一模型在目录里有多种键形态（裸键 "x" 与
        /// "deepseek/x"、"openai/x" 等前缀键），按完整键聚合成多条记录会导致下拉出现重复项、
        /// 且徽章（前缀键记录）与警示条（裸键记录）读到不同聚合、能力结论自相矛盾
        /// （实测 deepseek-v4-flash：77 家供应 76 家 tool_call=true，唯 azure 一家 false）。
        /// 身份 = 键去最后一个 '/' 前缀。ById 同时收录全部完整键与身份键，都指向同一条记录。
        /// 返回 null 表示整体解析失败（调用方按无缓存/负缓存处理）。
        /// </summary>
        internal static CatalogIndex ParseIndex(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var raw = new Dictionary<string, List<RawModel>>();  // 身份 → 全部 listing
                var order = new List<string>();                       // 身份首遇序（搜索稳定排序）
                var keyToIdentity = new Dictionary<string, string>(); // 全部完整键 → 身份
                var providerMeta = new Dictionary<string, string[]>(); // providerId → [name, api, doc]
                var providerOrder = new List<string>();
                var providerModelCounts = new Dictionary<string, int>();

                using (var doc = JsonDocument.Parse(json))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return null;
                    foreach (var providerProp in root.EnumerateObject())
                    {
                        if (providerProp.Value.ValueKind != JsonValueKind.Object) continue;
                        if (!providerProp.Value.TryGetProperty("models", out var modelsEl)
                            || modelsEl.ValueKind != JsonValueKind.Object) continue;
                        var providerId = providerProp.Name.Trim().ToLowerInvariant();
                        if (string.IsNullOrEmpty(providerId)) continue;
                        if (!providerMeta.ContainsKey(providerId))
                        {
                            providerMeta[providerId] = new[]
                            {
                                ReadPlainString(providerProp.Value, "name"),
                                ReadPlainString(providerProp.Value, "api"),
                                ReadPlainString(providerProp.Value, "doc"),
                                ReadPlainString(providerProp.Value, "npm")
                            };
                            providerOrder.Add(providerId);
                            providerModelCounts[providerId] = 0;
                        }
                        foreach (var modelProp in modelsEl.EnumerateObject())
                        {
                            var fullKey = modelProp.Name?.Trim().ToLowerInvariant();
                            if (string.IsNullOrEmpty(fullKey)) continue;
                            if (modelProp.Value.ValueKind != JsonValueKind.Object) continue;
                            var rec = ReadRaw(modelProp.Value);
                            if (rec == null) continue; // 无 limit 字段不入索引（运行时语义，测试钉死）
                            rec.ProviderId = providerId;

                            var identity = IdentityOf(fullKey);
                            if (!raw.TryGetValue(identity, out var list))
                            {
                                list = new List<RawModel>();
                                raw[identity] = list;
                                order.Add(identity);
                            }
                            list.Add(rec);
                            keyToIdentity[fullKey] = identity;
                            providerModelCounts[providerId]++;
                        }
                    }
                }

                var byId = new Dictionary<string, CatalogModel>(keyToIdentity.Count + order.Count);
                var ordered = new List<CatalogModel>(order.Count);
                foreach (var identity in order)
                {
                    var m = Aggregate(identity, raw[identity]);
                    ordered.Add(m);
                    byId[identity] = m;
                }
                foreach (var kv in keyToIdentity)
                    byId[kv.Key] = byId[kv.Value]; // 每种完整键形态都指向身份记录

                // 供应商注册表：id/名称/host 三路索引（host 供 BaseUrl 反查）
                var providers = new Dictionary<string, CatalogProvider>(providerOrder.Count);
                var providersOrdered = new List<CatalogProvider>(providerOrder.Count);
                var apiHosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var namesLower = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pid in providerOrder)
                {
                    var meta = providerMeta[pid];
                    var cp = new CatalogProvider(pid,
                        name: meta[0],
                        apiUrl: meta[1],
                        docUrl: meta[2],
                        modelCount: providerModelCounts[pid],
                        npm: meta[3]);
                    providers[pid] = cp;
                    providersOrdered.Add(cp);
                    if (!string.IsNullOrEmpty(cp.ApiUrl) && TryExtractHost(cp.ApiUrl, out var host)
                        && !apiHosts.ContainsKey(host))
                        apiHosts[host] = pid;
                    if (!string.IsNullOrEmpty(cp.Name)
                        && !namesLower.ContainsKey(cp.Name.ToLowerInvariant()))
                        namesLower[cp.Name.ToLowerInvariant()] = pid;
                }
                return new CatalogIndex
                {
                    ById = byId,
                    Ordered = ordered,
                    Providers = providers,
                    ProvidersOrdered = providersOrdered,
                    ApiHosts = apiHosts,
                    NamesLower = namesLower
                };
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>键的身份：去最后一个厂商前缀（"deepseek/x" → "x"；无前缀原样）。</summary>
        private static string IdentityOf(string lowerKey)
        {
            var slash = lowerKey.LastIndexOf('/');
            return slash >= 0 && slash + 1 < lowerKey.Length ? lowerKey.Substring(slash + 1) : lowerKey;
        }

        private static RawModel ReadRaw(JsonElement el)
        {
            if (!el.TryGetProperty("limit", out var limitEl) || limitEl.ValueKind != JsonValueKind.Object)
                return null;
            var ctx = ReadInt(limitEl, "context");
            var output = ReadInt(limitEl, "output");
            if (ctx <= 0 && output <= 0) return null;

            var rec = new RawModel
            {
                Name = ReadString(el, "name"),
                Context = ctx,
                Output = output,
                ToolCall = ReadBool(el, "tool_call"),
                Reasoning = ReadBool(el, "reasoning") == true,
                Attachment = ReadBool(el, "attachment") == true,
                Knowledge = ReadString(el, "knowledge"),
                ReleaseDate = ReadString(el, "release_date"),
                Status = ReadString(el, "status"),
            };
            if (el.TryGetProperty("cost", out var costEl) && costEl.ValueKind == JsonValueKind.Object)
            {
                rec.CostIn = ReadDecimal(costEl, "input");
                rec.CostOut = ReadDecimal(costEl, "output");
            }
            // 思考形态（2026-09-15）：reasoning_options 中 type=effort 的 values 数组＝
            // 模型支持的离散思考档位（目录实测形态：effort / toggle / budget_tokens 及组合，
            // effort 值含 none/minimal/low/medium/high/xhigh/max 变体）
            if (el.TryGetProperty("reasoning_options", out var roEl) && roEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var opt in roEl.EnumerateArray())
                {
                    if (opt.ValueKind != JsonValueKind.Object) continue;
                    if (!string.Equals(ReadPlainString(opt, "type"), "effort", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (opt.TryGetProperty("values", out var valsEl) && valsEl.ValueKind == JsonValueKind.Array)
                    {
                        var list = new List<string>();
                        foreach (var v in valsEl.EnumerateArray())
                        {
                            if (v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()))
                                list.Add(v.GetString().Trim());
                        }
                        if (list.Count > 0) rec.ReasoningEfforts = list;
                    }
                    break;
                }
            }
            return rec;
        }

        private static CatalogModel Aggregate(string fullId, List<RawModel> list)
        {
            var first = list[0];
            decimal? inMin = null, inMax = null, outMin = null, outMax = null;
            foreach (var r in list)
            {
                if (r.CostIn.HasValue)
                {
                    if (!inMin.HasValue || r.CostIn.Value < inMin.Value) inMin = r.CostIn.Value;
                    if (!inMax.HasValue || r.CostIn.Value > inMax.Value) inMax = r.CostIn.Value;
                }
                if (r.CostOut.HasValue)
                {
                    if (!outMin.HasValue || r.CostOut.Value < outMin.Value) outMin = r.CostOut.Value;
                    if (!outMax.HasValue || r.CostOut.Value > outMax.Value) outMax = r.CostOut.Value;
                }
            }
            // 工具调用共识（2026-09-15 修复）：显式 false 多于显式 true 才定 false——
            // 单家中转脏数据不误伤（实测 deepseek-v4-flash 77 家里唯 azure 一家标 false）；
            // 平票或全部未标注默认 true（中转条目不下负面结论）。
            var tcTrue = list.Count(r => r.ToolCall == true);
            var tcFalse = list.Count(r => r.ToolCall == false);
            var listings = new List<ProviderListing>(list.Count);
            foreach (var r in list)
                listings.Add(new ProviderListing(r.ProviderId, r.Context, r.Output, r.CostIn, r.CostOut));
            return new CatalogModel(
                id: fullId,
                name: first.Name,
                context: first.Context,
                output: first.Output,
                toolCall: tcFalse <= tcTrue,
                reasoning: first.Reasoning,
                attachment: first.Attachment,
                knowledge: first.Knowledge,
                releaseDate: first.ReleaseDate,
                status: first.Status,
                costInMin: inMin, costInMax: inMax, costOutMin: outMin, costOutMax: outMax,
                providerCount: list.Count,
                anyToolCallFalse: list.Any(r => r.ToolCall == false),
                listings: listings,
                reasoningEfforts: first.ReasoningEfforts);
        }

        private static int ReadInt(JsonElement parent, string prop)
        {
            if (!parent.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Number) return 0;
            return el.TryGetInt64(out var v) && v > 0 && v <= int.MaxValue ? (int)v : 0;
        }

        private static decimal? ReadDecimal(JsonElement parent, string prop)
        {
            if (!parent.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Number) return null;
            try { return el.GetDecimal(); }
            catch { return null; }
        }

        private static bool? ReadBool(JsonElement parent, string prop)
        {
            if (!parent.TryGetProperty(prop, out var el)) return null;
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
            return null;
        }

        private static string ReadString(JsonElement parent, string prop)
        {
            if (!parent.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String) return null;
            var s = el.GetString();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        /// <summary>读 provider 层的普通字符串字段（api/doc 等；非字符串形态返回 null）。</summary>
        private static string ReadPlainString(JsonElement parent, string prop)
        {
            if (!parent.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String) return null;
            var s = el.GetString();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        /// <summary>提取 URL 的 host（小写，保留端口）。解析失败返回 false（原样串不参与 host 匹配）。</summary>
        private static bool TryExtractHost(string url, out string host)
        {
            host = null;
            if (string.IsNullOrEmpty(url)) return false;
            try
            {
                if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    url = "https://" + url;
                var uri = new Uri(url);
                var h = uri.Host;
                if (string.IsNullOrEmpty(h)) return false;
                host = uri.IsDefaultPort ? h.ToLowerInvariant() : (h + ":" + uri.Port).ToLowerInvariant();
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>解析中间态：单供应商视角的原始记录。</summary>
        private sealed class RawModel
        {
            public string ProviderId;
            public string Name;
            public int Context;
            public int Output;
            public bool? ToolCall;   // null=目录未标（中转条目常见，不下负面结论）
            public bool Reasoning;
            public bool Attachment;
            public string Knowledge;
            public string ReleaseDate;
            public string Status;
            public decimal? CostIn;  // null=目录无价（区别于 0=免费）
            public decimal? CostOut;
            public List<string> ReasoningEfforts; // effort型支持的档位（null=无effort型/仅toggle/budget_tokens）
        }
    }

    /// <summary>目录索引：ById 含全量键+别名（别名指向同一记录）；Ordered 按模型去重的构建序（搜索稳定排序用）；
    /// Providers 为供应商注册表（id/名称/api-host 三路索引）。</summary>
    internal sealed class CatalogIndex
    {
        public Dictionary<string, CatalogModel> ById;
        public List<CatalogModel> Ordered;
        public Dictionary<string, CatalogProvider> Providers;
        public List<CatalogProvider> ProvidersOrdered;
        public Dictionary<string, string> ApiHosts;    // host(lower) → providerId
        public Dictionary<string, string> NamesLower;  // 供应商显示名(lower) → providerId
    }

    /// <summary>
    /// models.dev 单模型记录（public+get-only：跨程序集给 AddIn 用，且无锁快照读要求发布后不可变）。
    /// </summary>
    public sealed class CatalogModel
    {
        public string Id { get; }              // 身份键（去厂商前缀的裸键，小写；与 ShortId 同值，保留双属性兼容调用方）
        public string ShortId { get; }         // 裸键形态（去厂商前缀，UI 展示/回写用）
        public string Name { get; }
        public int Context { get; }            // limit.context（0=目录未标）
        public int Output { get; }             // limit.output（0=目录未标）
        public bool ToolCall { get; }          // 共识：显式 false 多于 true 才 false；平票/未标默认 true
        public bool Reasoning { get; }
        public bool Attachment { get; }
        public string Knowledge { get; }       // 知识截止 YYYY-MM，可空
        public string ReleaseDate { get; }     // 可空
        public string Status { get; }          // alpha/beta/deprecated，可空
        public decimal? CostInMin { get; }     // $/Mtok 区间；null=目录无价（0=免费参与聚合）
        public decimal? CostInMax { get; }
        public decimal? CostOutMin { get; }
        public decimal? CostOutMax { get; }
        public int ProviderCount { get; }      // 同 id 供应商数
        public bool AnyToolCallFalse { get; }  // 任一供应商显式 false（保守警示口径）
        public IReadOnlyList<ProviderListing> Listings { get; } // 按供应商的挂牌明细（listing 顺序）
        public IReadOnlyList<string> ReasoningEfforts { get; } // 目录 effort 型支持的档位（空=无信息，UI 回退固定档位）

        /// <summary>该供应商是否供应此模型（忽略大小写）。</summary>
        public bool HasProvider(string providerId)
        {
            if (string.IsNullOrEmpty(providerId) || Listings == null) return false;
            for (int i = 0; i < Listings.Count; i++)
                if (string.Equals(Listings[i].ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>取该供应商的挂牌明细；未供应返回 null。</summary>
        public ProviderListing GetListing(string providerId)
        {
            if (string.IsNullOrEmpty(providerId) || Listings == null) return null;
            for (int i = 0; i < Listings.Count; i++)
                if (string.Equals(Listings[i].ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
                    return Listings[i];
            return null;
        }

        /// <summary>
        /// 目录思考档位映射为 WinAgent 键集（2026-09-15 下沉 Core，设置窗体与聊天模型弹窗共用）：
        /// off 恒在首位（禁思考普遍可达）；none→off；xhigh→max（WinAgent 词表外就近映射）；
        /// minimal/low/medium/high/max 原样；词表外的值丢弃。
        /// 无 effort 型信息（toggle/budget_tokens/未收录）返回 null——调用方回退固定档位。
        /// </summary>
        public string[] WinAgentEffortKeys()
        {
            if (ReasoningEfforts == null || ReasoningEfforts.Count == 0) return null;
            var list = new List<string> { "off" };
            foreach (var raw in ReasoningEfforts)
            {
                var k = raw?.Trim().ToLowerInvariant();
                if (k == "none" || k == "off") continue; // off 已在
                if (k == "xhigh") k = "max";
                if (k == "minimal" || k == "low" || k == "medium" || k == "high" || k == "max")
                    if (!list.Contains(k)) list.Add(k);
            }
            return list.ToArray();
        }

        public CatalogModel(string id, string name, int context, int output, bool toolCall,
            bool reasoning, bool attachment, string knowledge, string releaseDate, string status,
            decimal? costInMin, decimal? costInMax, decimal? costOutMin, decimal? costOutMax,
            int providerCount, bool anyToolCallFalse,
            List<ProviderListing> listings,
            List<string> reasoningEfforts = null)
        {
            Id = id ?? "";
            var slash = Id.LastIndexOf('/');
            ShortId = slash >= 0 && slash + 1 < Id.Length ? Id.Substring(slash + 1) : Id;
            Name = name;
            Context = context;
            Output = output;
            ToolCall = toolCall;
            Reasoning = reasoning;
            Attachment = attachment;
            Knowledge = knowledge;
            ReleaseDate = releaseDate;
            Status = status;
            CostInMin = costInMin;
            CostInMax = costInMax;
            CostOutMin = costOutMin;
            CostOutMax = costOutMax;
            ProviderCount = providerCount;
            AnyToolCallFalse = anyToolCallFalse;
            Listings = listings != null && listings.Count > 0
                ? (IReadOnlyList<ProviderListing>)listings.ToArray()
                : Array.Empty<ProviderListing>();
            ReasoningEfforts = reasoningEfforts != null && reasoningEfforts.Count > 0
                ? (IReadOnlyList<string>)reasoningEfforts.ToArray()
                : Array.Empty<string>();
        }
    }

    /// <summary>models.dev 供应商条目（public+get-only，2026-09-15 供应商优先流程）。
    /// ApiUrl 为目录 api 字段（187/213 家有——openai-compatible 直连类几乎全有，
    /// 官方 SDK 型 27 家为 null，UI 退化手填）；DocUrl 为文档链接；
    /// Npm 为 AI SDK 包名——**协议推导源**（目录的供应商条目本身绑定协议，
    /// 含 minimax 等以独立条目区分 Anthropic 端点的案例）。</summary>
    public sealed class CatalogProvider
    {
        public string Id { get; }       // provider slug（小写，如 "sensenova"）
        public string Name { get; }     // 显示名（可空，缺失回落 Id）
        public string ApiUrl { get; }   // api 基址（可空）
        public string DocUrl { get; }   // 文档链接（可空）
        public string Npm { get; }      // AI SDK 包名（协议推导源，可空）
        public int ModelCount { get; }  // 该供应商在目录中的模型数

        public string DisplayName => string.IsNullOrEmpty(Name) ? Id : Name;

        /// <summary>目录推导的 WinAgent 协议；映射不明确（azure/google/vertex 等原生 SDK 型）返回 null，调用方保持用户手选。</summary>
        public string SuggestedProtocol
        {
            get
            {
                if (string.IsNullOrEmpty(Npm)) return null;
                if (Npm.IndexOf("anthropic", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "anthropic";
                if (Npm.IndexOf("openai", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "openai-compatible"; // openai-compatible 与 openai 官方在 WinAgent 同走兼容协议
                return null;
            }
        }

        public CatalogProvider(string id, string name, string apiUrl, string docUrl, int modelCount, string npm)
        {
            Id = id ?? "";
            Name = name;
            ApiUrl = apiUrl;
            DocUrl = docUrl;
            ModelCount = modelCount;
            Npm = npm;
        }
    }

    /// <summary>某供应商对某模型的挂牌明细（上下文/输出/价格，0 与 null 语义同 CatalogModel）。</summary>
    public sealed class ProviderListing
    {
        public string ProviderId { get; }
        public int Context { get; }
        public int Output { get; }
        public decimal? CostIn { get; }
        public decimal? CostOut { get; }

        public ProviderListing(string providerId, int context, int output, decimal? costIn, decimal? costOut)
        {
            ProviderId = providerId ?? "";
            Context = context;
            Output = output;
            CostIn = costIn;
            CostOut = costOut;
        }
    }
}

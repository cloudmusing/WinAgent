using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using WinAgent.Core.Llm;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Core.Plugins
{
    /// <summary>
    /// 文档能力插件桥（契约 v1.1/v1.2 扩展面，2026-10-15）：插件激活成功后由 PluginLoader 探测
    /// IDocumentPlugin（可选 IPromptSectionProvider）并经此桥接入宿主——
    /// ① 工具注册与 LLM 可见：GetTools() 桥接进 ToolDispatcher 派发表（权限/超时语义无损构造）
    ///    **并产出 MEAI ToolDefinitions 供 HarnessToolSet.Build 合并**（三路审核 B2：只注册不进
    ///    主线工具表=模型"可执行不可见"）；
        /// ② 提示词段：IPromptSectionProvider.GetSystemPromptSection 汇集（CodingSystemPrompt 拼接）；
        /// ③ 退出清理：ShutdownAll（DetachPanel + Shutdown，幂等、逐个吞异常）；
        /// ④ 运行时撤出（2026-11-06 插件启停闭环）：Unregister(id) 整桶清工具/派发/提示词段/页签订记
        ///    （PluginLoader.Disable 调用；_entries 保留供退出 Shutdown），OnActivated 幂等重登记。
    ///
    /// 线程契约：OnActivated 在加载线程；ShutdownAll 在 UI 线程；工具 Invoke 由
    /// ToolDispatcher 编组到 UI/STA 线程。
    /// </summary>
    public static class DocumentPluginBridge
    {
        /// <summary>文档标题变更转发（插件 → 宿主 UI）。宿主订阅后自行编组到 UI 线程。</summary>
        public static event Action<string> DocumentTitleChanged;

        private sealed class Entry
        {
            public string Id;
            public IDocumentPlugin Doc;
            /// <summary>标题变更转发委托（2026-11-06 撤出机制：存 Entry 以便 Unregister 时 -= 摘除——
            /// 重复激活（重启用）每挂一个新匿名委托就多转发一跳，须可摘）。</summary>
            public EventHandler<string> TitleHandler;
        }

        /// <summary>
        /// 按插件 id 分桶的桥接面（2026-11-06 插件运行时撤出）：工具定义/派发注册/提示词段/
        /// 子代理排除名全记在桶里——Unregister(id) 整桶撤走，OnActivated 先清同 id 旧桶再加
        /// （幂等：停用→重启用不再重复注册，重激活时新版本工具变少也不残留）。
        /// </summary>
        private sealed class PluginBucket
        {
            public readonly List<ToolDefinition> ToolDefs = new List<ToolDefinition>();
            /// <summary>本插件注册过的全部工具名（派发注销 ToolDispatcher.UnregisterDynamic 用；
            /// 与 ToolDefs 同源——schema 解析失败的工具以无参注册派发但无 LLM 定义，也在此列）。</summary>
            public readonly List<string> ToolNames = new List<string>();
            /// <summary>提示词段（IPromptSectionProvider 单段；null=无）。</summary>
            public string PromptSection;
            public readonly List<string> SubAgentExcluded = new List<string>();
        }

        private static readonly object _lock = new object();
        private static readonly List<Entry> _entries = new List<Entry>();
        private static readonly Dictionary<string, PluginBucket> _buckets =
            new Dictionary<string, PluginBucket>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DocumentToolDescriptor> _descriptors =
            new Dictionary<string, DocumentToolDescriptor>(StringComparer.Ordinal);

        /// <summary>v1.3：页签插件登记事件（宿主 UI 层订阅——注册进 SidePaneRegistry；加载线程触发，
        /// 订阅方自行 marshal 到 UI）。竞态防线：激活可能早于宿主订阅——已登记项留档于
        /// GetRegisteredSidePanes 快照，订阅方订阅后立即排空补注册。</summary>
        public static event Action<string, ISidePanePlugin> SidePanePluginRegistered;

        /// <summary>2026-11-06 撤出机制：页签插件注销事件（宿主 UI 层订阅——SidePaneRegistry.Unregister
        /// ＋关闭已打开页签；调用方 marshal 到 UI）。</summary>
        public static event Action<string> SidePanePluginUnregistered;

        private static readonly List<System.Tuple<string, ISidePanePlugin>> _sidePanes =
            new List<System.Tuple<string, ISidePanePlugin>>();

        /// <summary>v1.3：已登记页签插件快照（宿主订阅事件后排空补注册——事件错过的不丢）。</summary>
        public static List<System.Tuple<string, ISidePanePlugin>> GetRegisteredSidePanes()
        {
            lock (_lock) return new List<System.Tuple<string, ISidePanePlugin>>(_sidePanes);
        }

        /// <summary>文档插件工具的 LLM 工具定义（HarnessToolSet.Build 尾部合并，McpRegistry 同款先例）。
        /// 按插件 id Ordinal 稳定排序输出——重启用/撤出后顺序不抖动（提示词/工具表前缀稳定，
        /// 供应商端 prompt cache 不因重排失效）。</summary>
        public static List<ToolDefinition> ToolDefinitions
        {
            get
            {
                lock (_lock)
                    return _buckets.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .SelectMany(kv => kv.Value.ToolDefs).ToList();
            }
        }

        /// <summary>领域纪律提示词段（CodingSystemPrompt.Build 末尾拼接；空表零变化）。
        /// 同 ToolDefinitions：按插件 id Ordinal 稳定排序。</summary>
        public static IReadOnlyList<string> PromptSections
        {
            get
            {
                lock (_lock)
                    return _buckets.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .Select(kv => kv.Value.PromptSection)
                        .Where(s => !string.IsNullOrEmpty(s))
                        .Select(s => s.Trim()).ToArray();
            }
        }

        /// <summary>v1.3：子代理闭集排除的插件工具名（HarnessToolSet.BuildSubToolSet 与静态名单并集）。</summary>
        public static List<string> SubAgentExcludedTools
        {
            get
            {
                lock (_lock)
                    return _buckets.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .SelectMany(kv => kv.Value.SubAgentExcluded).ToList();
            }
        }

        /// <summary>v1.3：按工具名取描述符（权限卡自定义预览/标签增强用；无=null）。</summary>
        public static DocumentToolDescriptor FindDescriptor(string toolName)
        {
            lock (_lock) return _descriptors.TryGetValue(toolName ?? "", out var d) ? d : null;
        }

        /// <summary>插件参数 schema（契约数组形 [{"name","type","description","required","default"}…]）
        /// → LLM function schema 对象形（与静态工具 ToolSchemaGenerator 同构：
        /// {type:"object", properties:{name:{type,description}}, required:[...], additionalProperties:false}）。
        /// 2026-10-24 修：此前数组被原样透传进 FunctionDefinition.Parameters——schema 非法，供应商
        /// 忽略参数面 → 模型以为工具无参、恒发 {}（用户实测 sql_set_editor 无法回写编辑器，
        /// 日志实证全部 Tool call 参数为空 + 模型缺参重试循环）。已是对象形的原样透传。</summary>
        internal static object ConvertParametersSchema(string schemaJson)
        {
            using var jd = JsonDocument.Parse(schemaJson);
            var root = jd.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
                return root.Clone();   // 已是 schema 对象（如插件自带完整 JSON Schema）
            if (root.ValueKind != JsonValueKind.Array)
                throw new JsonException("schema 须为参数数组或 JSON Schema 对象");

            var properties = new Dictionary<string, object>();
            var required = new List<string>();
            foreach (var el in root.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                string name = null, type = "string", description = "";
                bool isRequired = false;
                object defaultValue = null;
                bool hasDefault = false;
                foreach (var kv in el.EnumerateObject())
                {
                    switch (kv.Name)
                    {
                        case "name": name = kv.Value.GetString(); break;
                        case "type":
                            type = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() : "string";
                            break;
                        case "description":
                            if (kv.Value.ValueKind == JsonValueKind.String) description = kv.Value.GetString();
                            break;
                        case "required":
                            isRequired = kv.Value.ValueKind == JsonValueKind.True;
                            break;
                        case "default":
                            hasDefault = true;
                            defaultValue = kv.Value.ValueKind == JsonValueKind.Number
                                ? (object)kv.Value.GetDouble()
                                : (kv.Value.ValueKind == JsonValueKind.String ? (object)kv.Value.GetString() : null);
                            break;
                    }
                }
                if (string.IsNullOrEmpty(name)) continue;
                var prop = new Dictionary<string, object> { ["type"] = type, ["description"] = description };
                if (hasDefault) prop["default"] = defaultValue;
                properties[name] = prop;
                if (isRequired) required.Add(name);
            }
            return new
            {
                type = "object",
                properties,
                required,
                additionalProperties = false
            };
        }

        /// <summary>v1.3：权限卡自定义（预览+标签增强）。返回 false=无自定义（调用方走默认）。
        /// 防欺骗防线在宿主侧：自定义预览下方恒渲染原始 args。</summary>
        public static bool TryGetPermissionCustomization(string toolName, string argsJson,
            out string customPreview, out string labelEnrich)
        {
            customPreview = null;
            labelEnrich = null;
            var d = FindDescriptor(toolName);
            if (d == null) return false;
            try { if (d.PermissionPreviewBuilder != null) customPreview = d.PermissionPreviewBuilder(argsJson); } catch { }
            try { if (d.PermissionLabelEnricher != null) labelEnrich = d.PermissionLabelEnricher(); } catch { }
            return customPreview != null || labelEnrich != null;
        }

        /// <summary>
        /// 插件激活成功后调用（PluginLoader.TryActivate 尾部；2026-11-06 起 TryEnable「复用句柄」
        /// 分支也调——停用后重启用须整面恢复）。非文档插件零参与直接返回。
        /// GetTools 抛异常只放弃该插件工具面（记日志），不废插件本体。
        /// 幂等：先整桶撤走同 id 旧面（防重复注册；插件更新后工具变少也不残留），再重新登记。
        /// </summary>
        public static void OnActivated(string id, IHarnessPlugin plugin)
        {
            if (!(plugin is IDocumentPlugin doc)) return;

            // 幂等前置：同 id 旧桶整面撤走（重激活/重启用场景）。_entries 里的旧条目同时摘标题委托。
            Entry oldEntry = null;
            lock (_lock) _entries.RemoveAll(e =>
            {
                if (!string.Equals(e.Id, id, StringComparison.Ordinal)) return false;
                oldEntry = e; return true;
            });
            if (oldEntry != null)
            {
                try { doc.DocumentTitleChanged -= oldEntry.TitleHandler; } catch { }
            }
            Unregister(id);

            var bucket = new PluginBucket();
            lock (_lock) _buckets[id] = bucket;

            // 契约 v1.2：可选提示词段提供者（并列接口，Initialize 后反射探测同款纪律）
            if (plugin is IPromptSectionProvider psp)
            {
                try
                {
                    var section = psp.GetSystemPromptSection();
                    if (!string.IsNullOrWhiteSpace(section))
                    {
                        bucket.PromptSection = section.Trim();
                        AppLogger.Info($"[DocumentPluginBridge] {id}: 提示词段已登记 ({section.Trim().Length} chars)");
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"[DocumentPluginBridge] {id}: GetSystemPromptSection 失败（忽略）: {ex.Message}");
                }
            }

            var entry = new Entry { Id = id, Doc = doc };
            // v1.3：页签插件探测——宿主 UI 层订阅事件后注册进右栏容器
            if (plugin is ISidePanePlugin pane)
            {
                lock (_lock) _sidePanes.RemoveAll(t => string.Equals(t.Item1, id, StringComparison.Ordinal));
                lock (_lock) _sidePanes.Add(System.Tuple.Create(id, pane));
                var h = SidePanePluginRegistered;
                if (h != null) { try { h(id, pane); } catch (Exception ex) { AppLogger.Warn($"[DocumentPluginBridge] {id}: 页签登记事件异常: {ex.Message}"); } }
                else AppLogger.Info($"[DocumentPluginBridge] {id}: ISidePanePlugin 已留档（宿主未订阅则订阅后排空补注册）");
            }
            // 标题变更转发（八期）。宿主订阅方异常不得回灌插件 COM 事件 sink（审核契约#5）。
            // 委托存 Entry（重启用先 -= 摘旧再 += 挂新——匿名委托不可摘会逐次多转发一跳）。
            entry.TitleHandler = (s, title) =>
            {
                try
                {
                    var h = DocumentTitleChanged;
                    if (h != null && !string.IsNullOrEmpty(title)) h(title);
                }
                catch (Exception ex) { AppLogger.Warn($"[DocumentPluginBridge] {id}: 标题转发异常: {ex.Message}"); }
            };
            doc.DocumentTitleChanged += entry.TitleHandler;

            try
            {
                var tools = doc.GetTools();
                if (tools != null)
                {
                    foreach (var t in tools)
                    {
                        if (t == null || string.IsNullOrEmpty(t.Name) || t.Invoke == null) continue;
                        var attr = new AgentToolAttribute(t.Name, t.Description ?? "")
                        {
                            NeedsWrite = t.NeedsWrite,
                            Destructive = t.Destructive,
                            // v1.2：长操作（VBA 编译/JS 引擎冷启）声明独立分钟级预算，防全局 30s 掐断（审核 D2）
                            TimeoutSeconds = t.TimeoutSeconds,
                            TimeoutParamName = t.TimeoutParamName
                            // RunsOffSta 保持默认 false：文档工具触及 COM/UI 亲缘对象，必须走 STA 派发；
                            // v1.3：DB/网络型插件工具（SQL 等）经 RunsOffSta=true 走 worker 线程
                            , RunsOffSta = t.RunsOffSta
                            , StrongAsk = t.StrongAsk
                            , StrongAskCategory = t.StrongAskCategory
                        };
                        ToolDispatcher.RegisterDynamic(t.Name, attr, t.Invoke);
                        lock (_lock)
                        {
                            bucket.ToolNames.Add(t.Name);
                            _descriptors[t.Name] = t;   // v1.3：权限卡自定义/子代理排除的数据源
                            if (t.ExcludeFromSubAgents) bucket.SubAgentExcluded.Add(t.Name);
                        }
                        if (!string.IsNullOrEmpty(t.DisplayTitleZh) || !string.IsNullOrEmpty(t.DisplayTitleEn))
                            Services.ToolDisplayResolver.RegisterDynamicTitle(t.Name, t.DisplayTitleZh, t.DisplayTitleEn);   // v1.3：动态标题直落词典

                        // LLM 可见面（审核 B2）：名称/描述/参数 schema 一并进主线工具表
                        // （宿主自有 ToolDefinition{Type,Function{Name,Description,Parameters:object}}）
                        object parameters = null;
                        if (!string.IsNullOrEmpty(t.ParametersSchemaJson))
                        {
                            try
                            {
                                using var jd = JsonDocument.Parse(t.ParametersSchemaJson);
                                parameters = ConvertParametersSchema(t.ParametersSchemaJson);   // 数组形→schema 对象（2026-10-24 修透传 bug）
                            }
                            catch (Exception ex)
                            {
                                AppLogger.Warn($"[DocumentPluginBridge] {t.Name}: 参数 schema JSON 无效（以无参注册）: {ex.Message}");
                            }
                        }
                        lock (_lock) bucket.ToolDefs.Add(new ToolDefinition
                        {
                            Function = new FunctionDefinition
                            {
                                Name = t.Name,
                                Description = t.Description ?? "",
                                Parameters = parameters
                            }
                        });
                    }
                    AppLogger.Info($"[DocumentPluginBridge] {id}: 注册 {tools.Count} 个文档工具（派发+LLM 可见）");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[DocumentPluginBridge] {id}: GetTools 失败（工具面放弃，插件保留）: {ex.Message}");
            }

            lock (_lock) _entries.Add(entry);
        }

        /// <summary>
        /// 运行时撤出（2026-11-06 插件启停闭环）：清该插件的工具定义/派发注册/提示词段/子代理排除/
        /// 页签订记，发 SidePanePluginUnregistered 事件。**保留 _entries**（netfx 插件实例不可卸载，
        /// 退出时 ShutdownAll 仍须调其 Shutdown——Excel 类插件持有外部进程，摘掉 entry 会泄漏）。
        /// 工具表/提示词/技能均为每轮重建（HarnessToolSet.Build/CodingSystemPrompt.Build），撤出
        /// 自下一轮 LLM 请求生效，无需重启。PluginLoader.Disable 调用；OnActivated 幂等前置复用。
        /// </summary>
        public static void Unregister(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            List<string> toolNames;
            lock (_lock)
            {
                if (!_buckets.TryGetValue(id, out var bucket)) return;
                _buckets.Remove(id);
                toolNames = new List<string>(bucket.ToolNames);
                foreach (var n in toolNames) _descriptors.Remove(n);
            }
            foreach (var n in toolNames)
                ToolDispatcher.UnregisterDynamic(n);
            lock (_lock) _sidePanes.RemoveAll(t => string.Equals(t.Item1, id, StringComparison.Ordinal));
            var h = SidePanePluginUnregistered;
            if (h != null) { try { h(id); } catch (Exception ex) { AppLogger.Warn($"[DocumentPluginBridge] {id}: 页签注销事件异常: {ex.Message}"); } }
            AppLogger.Info($"[DocumentPluginBridge] {id}: 已撤出（工具 {toolNames.Count} 只/派发+LLM 可见面清空）");
        }

        /// <summary>
        /// 宿主退出清理：DetachPanel + Shutdown 逐个调用（幂等契约在实现方），全吞异常——
        /// 清理路径绝不允许反向阻断宿主退出。
        /// </summary>
        public static void ShutdownAll()
        {
            List<Entry> snapshot;
            lock (_lock) snapshot = new List<Entry>(_entries);
            foreach (var e in snapshot)
            {
                try { e.Doc.DetachPanel(); } catch (Exception ex) { AppLogger.Warn($"[DocumentPluginBridge] {e.Id}: DetachPanel 异常: {ex.Message}"); }
                try { e.Doc.Shutdown(); } catch (Exception ex) { AppLogger.Warn($"[DocumentPluginBridge] {e.Id}: Shutdown 异常: {ex.Message}"); }
            }
            lock (_lock)
            {
                _entries.Clear();
                _descriptors.Clear();
                _buckets.Clear();
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;

namespace WinAgent.Core.Tools
{
    public static class ToolDispatcher
    {
        private static readonly Dictionary<string, MethodInfo> _tools = new Dictionary<string, MethodInfo>();
        private static Dictionary<string, AgentToolAttribute> _attrs = new Dictionary<string, AgentToolAttribute>();

        /// <summary>动态工具（P3 MCP 执行桥）：name→(attr, invoke(argsJson, ct, progress))。
        /// 与反射表并行的第二注册面——GetAttribute/RunsOffSta/IsReadOnlyTool/GetTimeoutSeconds
        /// 读 _attrs 自动覆盖动态工具。</summary>
        public sealed class DynamicTool
        {
            public AgentToolAttribute Attr;
            public Func<string, CancellationToken, Action<string>, string> Invoke;
        }

        private static readonly object _dynamicLock = new object();
        private static Dictionary<string, DynamicTool> _dynamic = new Dictionary<string, DynamicTool>(StringComparer.Ordinal);

        /// <summary>注册动态工具（MCP mcp__* 等）。attr 必须携带权限语义（非 trust=AlwaysAsk、
        /// trust=NeedsWrite——禁止裸注册：无特性标记的动态工具在 IsReadOnly=>!Destructive&&!NeedsWrite
        /// 判定下会全档放行）。线程安全：lock + copy-on-write 整表替换（AgentLoop 读侧无锁——
        /// .NET Framework 并发读写普通 Dictionary 会抛 InvalidOperationException）。</summary>
        public static void RegisterDynamic(string name, AgentToolAttribute attr,
            Func<string, CancellationToken, Action<string>, string> invoke)
        {
            if (string.IsNullOrEmpty(name) || attr == null || invoke == null) return;
            lock (_dynamicLock)
            {
                var next = new Dictionary<string, DynamicTool>(_dynamic, StringComparer.Ordinal);
                next[name] = new DynamicTool { Attr = attr, Invoke = invoke };
                _dynamic = next;
                var nextAttrs = new Dictionary<string, AgentToolAttribute>(_attrs);
                nextAttrs[name] = attr;   // GetAttribute/RunsOffSta/IsReadOnlyTool/超时 全走此表
                _attrs = nextAttrs;
            }
            AppLogger.Info($"ToolDispatcher: registered dynamic tool {name}");
        }

        /// <summary>动态工具是否已注册（MCP 重连去重）。</summary>
        public static bool IsDynamicRegistered(string name)
        {
            return _dynamic.ContainsKey(name);
        }

        /// <summary>
        /// 注销动态工具（2026-11-06 插件运行时撤出：PluginLoader.Disable → DocumentPluginBridge.Unregister）。
        /// copy-on-write 同款纪律；_attrs 若存在同名**静态**工具须回填静态特性（RegisterDynamic 曾覆盖它——
        /// 直接删会使静态工具在 GetAttribute/RunsOffSta/超时判定上失明）。netfx 程序集不可卸载，
        /// 插件代码本体常驻到进程退出，此处的"撤出"仅撤派发表与 LLM 可见面。
        /// </summary>
        public static void UnregisterDynamic(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            lock (_dynamicLock)
            {
                if (!_dynamic.ContainsKey(name)) return;
                var next = new Dictionary<string, DynamicTool>(_dynamic, StringComparer.Ordinal);
                next.Remove(name);
                _dynamic = next;

                var nextAttrs = new Dictionary<string, AgentToolAttribute>(_attrs);
                nextAttrs.Remove(name);
                if (_tools.TryGetValue(name, out var method))   // 同名静态工具回源（动态曾遮蔽它）
                {
                    var staticAttr = method.GetCustomAttribute<AgentToolAttribute>();
                    if (staticAttr != null) nextAttrs[name] = staticAttr;
                }
                _attrs = nextAttrs;
            }
            AppLogger.Info($"ToolDispatcher: unregistered dynamic tool {name}");
        }

        // ── 内置能力组门控（2026-11-06 系统维护插件化）──────────────────────────────
        // Core 中性钩子：宿主启动时注入（Program.InitCommon → BuiltinPluginCatalog.IsToolBlocked）。
        // 默认 null＝零门控（Core 独立测试/开发脚本不受影响）。canonical 名入参。
        // 主门在 AgentLoop（存在性检查之后、权限卡之前——见 AgentLoop 停用门），此处仅兜底
        // 非 AgentLoop 路径（本地功能调用/测试直呼）。
        public static Func<string, bool> BuiltinToolGate;

        /// <summary>canonical 工具名是否被停用的内置组门控（钩子未挂＝永不拦）。</summary>
        public static bool IsToolBlockedByPlugin(string toolName)
        {
            var gate = BuiltinToolGate;
            return gate != null && !string.IsNullOrEmpty(toolName) && gate(toolName);
        }

        /// <summary>停用门统一报错文案（AgentLoop 主门与 InvokeOnStaAsync 兜底共用）。
        /// [ERROR] 前缀是 AgentLoop 失败判定（IsToolResultFailure）依赖——不能换成 {error=} JSON 形。</summary>
        public static string BuildPluginDisabledError(string toolName)
        {
            return $"[ERROR] Tool '{toolName}' is unavailable: the system-maintenance plugin is disabled — "
                + "os_* tools and win-* skills are hidden while it is off. "
                + "If this task genuinely needs OS maintenance, ask the user to enable the plugin "
                + "in the app's plugin pane (right pane \"插件\" tab) or Settings → Plugins; otherwise proceed without it.";
        }

        // ── 工具名对齐主流 harness 词根（命名对齐批，2026-10-09）──────────
        // 命名对齐（2026-10-09 全量清理）：注册名即正名（CodeTools 标注直接用 grep/read 等
        // 主流词根——conv 229 实证 fs_ 前缀是幻觉根因，模型会模仿读到的源码旧名，conv 238）。
        // 调用侧经 CanonicalizeToolName 在权限评估前归一（R5 清洗同一双落点）。

        /// <summary>软退役别名：调用名 → 注册名（注册名即正名，CodeTools 标注 2026-10-09 起直接
        /// 用正名）。fs_* 旧名兜住模型惯性/外部旧记忆（conv 238 实证 flash 模型会模仿上下文里的
        /// 旧名——代为执行并在结果头部提示新名，硬拒绝每轮皆废）；cat/find 为 pi 同款幻觉词根，
        /// 静默别名不提示。</summary>
        private static readonly Dictionary<string, string> ToolCallAliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["fs_read_file"] = "read",
            ["fs_write_file"] = "write",
            ["fs_edit_file"] = "edit",
            ["fs_grep"] = "grep",
            ["fs_glob"] = "glob",
            ["fs_list_dir"] = "ls",
            ["fs_mkdir"] = "mkdir",
            ["fs_delete"] = "delete",
            ["cat"] = "read",
            ["find"] = "glob",
        };

        /// <summary>调用名 → 注册名（未知名原样返回，交由存在性关卡按 R4 引导）。</summary>
        public static string CanonicalizeToolName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            return ToolCallAliases.TryGetValue(name, out var canon) ? canon : name;
        }

        /// <summary>是否为已退役的 fs_ 旧名（软退役 deprecated 提示用；cat/find 静默别名不算）。</summary>
        public static bool IsLegacyToolName(string name)
        {
            return !string.IsNullOrEmpty(name)
                && name.StartsWith("fs_", StringComparison.Ordinal)
                && ToolCallAliases.ContainsKey(name);
        }

        /// <summary>
        /// 全部已注册工具名（静态 + 动态合并、Ordinal 排序）。用途：AgentLoop 幻觉工具名
        /// 错误消息附清单引导模型一轮纠回（方案 R4，审核 C-M7/S-M2）。动态名来自 MCP 服务器
        /// tools/list——是外部可控内容而非宿主常量，输出会直通模型上下文，故一律按
        /// [A-Za-z0-9_.-] 过滤（防换行/伪标记注入）；白名单名域见 ToolNameSanitizer 同字符集。
        /// </summary>
        public static IReadOnlyList<string> RegisteredToolNames()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            lock (_dynamicLock)
                foreach (var n in _dynamic.Keys)
                    names.Add(n);
            foreach (var n in _tools.Keys)
                names.Add(n);
            var valid = new List<string>();
            foreach (var n in names)
            {
                if (string.IsNullOrEmpty(n)) continue;
                bool ok = true;
                foreach (var c in n)
                    if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                          || c == '_' || c == '.' || c == '-')) { ok = false; break; }
                if (ok) valid.Add(n);
            }
            valid.Sort(StringComparer.Ordinal);
            return valid;
        }

        static ToolDispatcher()
        {
            foreach (var type in typeof(AgentToolAttribute).Assembly.GetTypes())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    var attr = method.GetCustomAttribute<AgentToolAttribute>();
                    if (attr != null)
                    {
                        _tools[attr.Name] = method;
                        _attrs[attr.Name] = attr;
                    }
                }
            }
            AppLogger.Info($"ToolDispatcher: registered {_tools.Count} tools");
        }

        /// <summary>
        /// 外部宿主（WinAgent 等独立 harness）注册额外工具程序集：合并进反射注册表。
        /// 与 Core 条目重名时跳过（Core 条目权威）。幂等，可在任意时刻调用（静态构造已先扫 Core）。
        /// 注册后 ToolSchemaGenerator.BuildTools(assembly) 生成的 schema 才可被真正派发。
        /// </summary>
        public static void RegisterAssembly(System.Reflection.Assembly asm)
        {
            if (asm == null) return;
            int added = 0;
            foreach (var type in asm.GetTypes())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    var attr = method.GetCustomAttribute<AgentToolAttribute>();
                    if (attr == null) continue;
                    if (_tools.ContainsKey(attr.Name)) continue;
                    _tools[attr.Name] = method;
                    _attrs[attr.Name] = attr;
                    added++;
                }
            }
            if (added > 0)
                AppLogger.Info($"ToolDispatcher: registered {added} tools from external assembly {asm.GetName().Name}");
        }

        /// <summary>
        /// 判断工具是否为纯只读查询工具 (无副作用, 不修改工作簿)。
        /// 用于 AgentSession 过滤历史里过期的 READ 工具结果 (外部状态易变, 历史快照不可信)。
        /// 未知工具名保守返回 false (不过滤, 避免误删)。
        /// </summary>
        public static bool IsReadOnlyTool(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return false;
            return _attrs.TryGetValue(toolName, out var attr) && attr.IsReadOnly;
        }

        /// <summary>
        /// Parse JSON args into object[] for the tool method. Call on background thread.
        /// </summary>
        public static object[] ParseArgs(string toolName, string argsJson)
        {
            // 动态工具（MCP）：原文透传——调用方（InvokeOnStaAsync 动态分支）拿 args[0] 即原始 JSON。
            if (_dynamic.TryGetValue(toolName, out _))
            {
                using (JsonDocument.Parse(string.IsNullOrEmpty(argsJson) ? "{}" : argsJson));  // 校验可解析，坏 JSON 早抛
                return new object[] { string.IsNullOrEmpty(argsJson) ? "{}" : argsJson };
            }

            if (!_tools.TryGetValue(toolName, out var method))
                throw new Exception($"Unknown tool: {toolName}");

            var parameters = method.GetParameters();
            if (parameters.Length == 0) return new object[0];

            var args = new object[parameters.Length];
            using var doc = JsonDocument.Parse(argsJson);
            var root = doc.RootElement;

            // 参数键别名(永久):JSON 键含连字符等 C# 非法标识符时,权威参数名(如 grep 的 "-i")
            // 无法作为签名参数名——别名表把模型先验键映射到实际参数名,防静默忽略(语义相反类坑)。
            if (!ParamKeyAliases.TryGetValue(toolName, out var keyAliases))
                keyAliases = null;

            // 第一遍：先收集全部缺失的必填参数（两遍扫描——一遍混做会让"已提供参数的类型错"
            // 先于"缺失参数"抛出，空参数场景的报错焦点被带偏）。
            var missing = new List<string>();
            for (int i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                if (!TryGetParam(root, keyAliases, p.Name, out _) && !p.HasDefaultValue)
                    missing.Add(p.Name);
            }
            if (missing.Count > 0)
            {
                // 长上下文下个别服务商/模型会发出 arguments="{}" 的空参数调用（线上原始 chunk
                // 即空，StreamingState 有据），仅报参数名模型会连环空转（app.log 实录 30+ 次）。
                // 附上纠错指引 + 实际收到的键清单（区分"JSON 真空了"与"键名拼漂了"两种形态）；
                // 示例按首个缺失参数名生成，避免硬编码单一工具语境。
                var received = root.EnumerateObject().Select(p => p.Name).ToList();
                throw new Exception(
                    $"Missing required parameter(s) for {toolName}: {string.Join(", ", missing)}. " +
                    $"The arguments JSON arrived empty or incomplete (keys received: " +
                    $"{(received.Count == 0 ? "none" : string.Join(", ", received))}) — this usually means the arguments were not serialized " +
                    $"(often under very long conversations). Re-issue the SAME tool call with complete arguments JSON, " +
                    $"e.g. {{\"{missing[0]}\": ...}}. Do not abandon the task; retry with the parameters filled in.");
            }

            for (int i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                if (TryGetParam(root, keyAliases, p.Name, out var el))
                {
                    args[i] = ConvertValue(el, p.ParameterType);
                }
                else
                {
                    args[i] = p.DefaultValue;
                }
            }
            return args;
        }


        /// <summary>参数键别名(永久):权威工具参数名含 C# 非法字符(如 grep 的 "-i",
        /// ZCode/Claude 契约原文)时,把先验键映射到签名参数名——防"发了 -i 被静默忽略、
        /// 大小写敏感悄悄生效"这类与模型期望相反的隐性坑。</summary>
        private static readonly Dictionary<string, Dictionary<string, string>> ParamKeyAliases =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
        {
            ["grep"] = new Dictionary<string, string>(StringComparer.Ordinal)
                { ["ignoreCase"] = "-i" }, // 签名参数名 → JSON 先验别名键(方向与 TryGetParam 查找一致)
        };

        /// <summary>按签名参数名取 JSON 参数:新名直取,缺失回落别名键,最后回落规范化匹配。</summary>
        private static bool TryGetParam(JsonElement root, Dictionary<string, string> aliases, string paramName, out JsonElement el)
        {
            if (root.TryGetProperty(paramName, out el)) return true;
            if (aliases != null
                && aliases.TryGetValue(paramName, out var aliasKey)
                && root.TryGetProperty(aliasKey, out el)) return true;
            return TryGetParamNormalized(root, paramName, out el);
        }

        /// <summary>规范化回退（2026-10-28）：忽略大小写 + 忽略下划线匹配参数键。
        /// 长会话里模型偶发把 snake_case 签名名打成 camelCase（filePath→file_path、
        /// oldString→old_string、replaceAll→replace_all）——此前会被误判为"必填参数缺失"，
        /// 错误文案又指向"JSON 未序列化"，把重试方向带偏。精确名优先；规范化撞键时按
        /// JSON 文档序取首个，保持确定性。</summary>
        private static bool TryGetParamNormalized(JsonElement root, string paramName, out JsonElement el)
        {
            el = default;
            var want = NormalizeParamKey(paramName);
            if (want == null) return false;
            foreach (var prop in root.EnumerateObject())
            {
                if (NormalizeParamKey(prop.Name) == want)
                {
                    el = prop.Value;
                    return true;
                }
            }
            return false;
        }

        private static string NormalizeParamKey(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            return new string(s.Where(c => c != '_').ToArray()).ToLowerInvariant();
        }

        /// <summary>
        /// Invoke a tool after it has been marshalled to the UI/STA thread. Most tools complete
        /// synchronously; a small number may return Task&lt;string&gt; after scheduling resumable work.
        /// </summary>
        public static Task<string> InvokeOnStaAsync(string toolName, object[] args,
            CancellationToken cancellationToken, Action<string> progressReporter = null)
        {
            var config = ToolExecutionContext.Config;

            // 注:VBE 弹窗压制不再在此全局武装。改由 VBA 工具的 BeginVbaOperation() 守卫
            // 在"写代码/编译/跑 VBA"那一瞬间精确武装、Dispose 时还原,避免压制泄漏到会话
            // 结束后的 90 秒。非 VBA 工具完全不触发压制。

            // ── 停用门兜底（2026-11-06 内置能力组）：主门在 AgentLoop（权限卡之前），
            // 此处只拦不经 AgentLoop 的路径（本地功能/测试直呼）。[ERROR] 前缀见 BuildPluginDisabledError。
            if (IsToolBlockedByPlugin(toolName))
                return Task.FromResult(BuildPluginDisabledError(toolName));

            // ── 动态工具分支（P3 MCP 执行桥）：必须在反射表 Unknown 判定之前 ──
            if (_dynamic.TryGetValue(toolName, out var dyn))
            {
                // dyn.Attr 而非 _attrs[toolName]：注销（UnregisterDynamic）可能落在两次字典读之间，
                // _attrs 二次索引会抛 KeyNotFoundException；DynamicTool 自带 Attr 快照（注册时原子入表）
                var attrDyn = dyn.Attr;
                if (ToolExecutionContext.IsLocalExecution)
                {
                    if (attrDyn.Destructive && !config.EnableDestructiveOperations)
                        return Task.FromResult(SafeJson.Serialize(new { error = "Destructive operations are disabled." }));
                    if (attrDyn.NeedsWrite && !config.EnableWriteOperations)
                        return Task.FromResult(SafeJson.Serialize(new { error = "Write operations are disabled." }));
                }
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var swDyn = Stopwatch.StartNew();
                    using (ToolExecutionContext.PushExecution(cancellationToken, progressReporter))
                    {
                        var argsJson = args != null && args.Length > 0 ? args[0] as string : "{}";
                        var resultDyn = dyn.Invoke(argsJson ?? "{}", cancellationToken, progressReporter);
                        swDyn.Stop();
                        AppLogger.Info($"[ToolElapsed] {toolName} {swDyn.ElapsedMilliseconds}ms status=ok");
                        return Task.FromResult(resultDyn ?? "");
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exDyn)
                {
                    AppLogger.Error($"Tool {toolName} error: {exDyn.Message}");
                    return Task.FromResult(SafeJson.Serialize(new { error = exDyn.Message }));
                }
            }

            if (!_tools.TryGetValue(toolName, out var method))
                return Task.FromResult(SafeJson.Serialize(
                    new { error = $"Unknown tool: {toolName}" }));

            var attr = _attrs[toolName];

            // ── 权限关卡 ──
            // AI 路径(!IsLocalExecution)的权限决策已上移到 AgentLoop（支持异步内嵌卡片），
            // 此处不再处理 AI 路径，避免双重决策。
            // 本地功能(IsLocalExecution=true)不经 AgentLoop，走此处的旧布尔 fallback：
            //   危险/写工具在开关关时直接拒绝（本地功能不弹窗，开关关=不执行）。
            // 未注入 gate 的测试场景同理。
            if (ToolExecutionContext.IsLocalExecution)
            {
                if (attr.Destructive && !config.EnableDestructiveOperations)
                    return Task.FromResult(SafeJson.Serialize(new { error = "Destructive operations are disabled." }));
                if (attr.NeedsWrite && !config.EnableWriteOperations)
                    return Task.FromResult(SafeJson.Serialize(new { error = "Write operations are disabled." }));
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sw = Stopwatch.StartNew();
                using (ToolExecutionContext.PushExecution(cancellationToken, progressReporter))
                {
                    var result = method.Invoke(null, args);
                    if (result is Task<string> stringTask) return LogToolElapsedAsync(toolName, stringTask, sw);
                    if (result is Task task) return LogToolElapsedAsync(toolName, AwaitTask(task), sw);

                    sw.Stop();
                    AppLogger.Info($"[ToolElapsed] {toolName} {sw.ElapsedMilliseconds}ms status=ok");
                    return Task.FromResult(result?.ToString() ?? "");
                }
            }
            catch (TargetInvocationException tie)
            {
                var inner = tie.InnerException?.Message ?? tie.Message;
                AppLogger.Error($"Tool {toolName} error: {inner}");
                return Task.FromResult(SafeJson.Serialize(new { error = inner }));
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Tool {toolName} error: {ex.Message}");
                return Task.FromResult(SafeJson.Serialize(new { error = ex.Message }));
            }
        }

        public static string InvokeOnSta(string toolName, object[] args)
        {
            return InvokeOnStaAsync(toolName, args, CancellationToken.None).GetAwaiter().GetResult();
        }

        private static async Task<string> LogToolElapsedAsync(string toolName, Task<string> task, Stopwatch sw)
        {
            try
            {
                var result = await task.ConfigureAwait(false);
                sw.Stop();
                AppLogger.Info($"[ToolElapsed] {toolName} {sw.ElapsedMilliseconds}ms status=ok");
                return result;
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                AppLogger.Info($"[ToolElapsed] {toolName} {sw.ElapsedMilliseconds}ms status=canceled");
                throw;
            }
            catch (Exception)
            {
                sw.Stop();
                AppLogger.Info($"[ToolElapsed] {toolName} {sw.ElapsedMilliseconds}ms status=error");
                throw;
            }
        }

        private static async Task<string> AwaitTask(Task task)
        {
            await task.ConfigureAwait(false);
            return "";
        }

        public static bool IsRegistered(string toolName) => _tools.ContainsKey(toolName);

        /// <summary>工具是否声明为 off-STA 执行（在 agent worker 线程跑，不经 UI/STA 派发）。</summary>
        public static bool RunsOffSta(string toolName)
        {
            return _attrs.TryGetValue(toolName, out var attr) && attr.RunsOffSta;
        }

        /// <summary>工具执行超时秒数：attribute 覆盖优先（&gt;0 时），否则回落全局默认。</summary>
        public static int GetTimeoutSeconds(string toolName, int defaultSeconds)
        {
            if (_attrs.TryGetValue(toolName, out var attr) && attr.TimeoutSeconds > 0)
                return attr.TimeoutSeconds;
            return defaultSeconds;
        }

        /// <summary>
        /// 工具执行超时秒数（运行时参数联动版）：在 attribute/global 解析结果之上，声明了
        /// TimeoutParamName 的工具再读该 int 参数抬高预算。ParseArgs 已回填参数默认值，模型
        /// 省略参数时取到的即参数默认（excel_run_javascript=30 / excel_run_feature=60）——
        /// 外层预算与引擎侧预算由此恒一致。此前 timeoutSeconds 只进 Jint 引擎预算，外层
        /// AgentLoop 赛跑仍按全局 30s 掐断（2026-09-21 实证：模型传 110 被 30s 砍，困惑浪费轮次）。
        /// 钳 [5,120] 与引擎侧区间一致，只抬不降。
        /// </summary>
        public static int GetTimeoutSeconds(string toolName, object[] args, int defaultSeconds)
        {
            int seconds = GetTimeoutSeconds(toolName, defaultSeconds);
            if (args != null && _attrs.TryGetValue(toolName, out var attr) && !string.IsNullOrEmpty(attr.TimeoutParamName))
            {
                int requested = GetIntArg(toolName, args, attr.TimeoutParamName, 0);
                if (requested > 0)
                {
                    int clamped = Math.Min(Math.Max(requested, 5), 120);
                    if (clamped > seconds) seconds = clamped;
                }
            }
            return seconds;
        }

        /// <summary>
        /// 按参数名取已解析的 int 参数（depute 超时按 maxRounds 缩放用）；未找到/类型不符回落默认。
        /// </summary>
        public static int GetIntArg(string toolName, object[] args, string paramName, int fallback)
        {
            if (args == null || !_tools.TryGetValue(toolName, out var method)) return fallback;
            var ps = method.GetParameters();
            for (int i = 0; i < ps.Length && i < args.Length; i++)
                if (string.Equals(ps[i].Name, paramName, StringComparison.OrdinalIgnoreCase) && args[i] is int v)
                    return v;
            return fallback;
        }

        /// <summary>
        /// 在当前（非 STA）线程直接执行工具——RunsOffSta 工具的执行入口（2026-09-14 子智能体一期）。
        /// 执行核心与 InvokeOnStaAsync 完全一致（本地功能权限回退/PushExecution 上下文/耗时日志），
        /// 区别仅在调用方位置：本方法由 AgentLoop.ExecuteToolAsync 的 off-STA 分支在 worker 线程
        /// 直呼（不经 _uiMarshal 派发），而 InvokeOnStaAsync 在 marshal 到 STA 之后执行。
        /// </summary>
        public static Task<string> InvokeOffSta(string toolName, object[] args,
            CancellationToken cancellationToken, Action<string> progressReporter = null)
        {
            return InvokeOnStaAsync(toolName, args, cancellationToken, progressReporter);
        }

        /// <summary>获取工具的 attribute 元数据(供 AgentLoop 读 Destructive/NeedsWrite/IsReadOnly)。</summary>
        public static AgentToolAttribute GetAttribute(string toolName)
        {
            return _attrs.TryGetValue(toolName, out var attr) ? attr : null;
        }

        private static object ConvertValue(JsonElement el, Type targetType)
        {
            // P2-3:显式 null 传给非可空值类型参数时,旧代码会走到下面 el.GetInt32() 抛 InvalidOperationException。
            // 返回 Type.Missing 让反射用参数默认值兜底(工具方法参数几乎都有默认值)。
            if (el.ValueKind == JsonValueKind.Null)
                return Type.Missing;

            // Nullable<T> → 提取 T 处理，null/空字符串则返回 null
            Type actualType = targetType;
            if (targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(Nullable<>))
            {
                if (el.ValueKind == JsonValueKind.Null) return null;
                // 模型有时传空字符串 "" 表示"不传这个参数"，当作 null 处理
                if (el.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(el.GetString()))
                    return null;
                actualType = Nullable.GetUnderlyingType(targetType);
            }

            // 字符串值尝试转为目标数字类型
            if (el.ValueKind == JsonValueKind.String && actualType != typeof(string))
            {
                string s = el.GetString() ?? "";
                if (actualType == typeof(int) && int.TryParse(s, out var i)) return i;
                if (actualType == typeof(long) && long.TryParse(s, out var l)) return l;
                if (actualType == typeof(double) && double.TryParse(s, out var d)) return d;
                if (actualType == typeof(bool) && bool.TryParse(s, out var b)) return b;
            }

            // string 参数收到原生 Array/Object：透传原文（conv 255 实测 todo_write 的 todos
            // 按工具描述传 JSON 数组，GetString() 对 Array 抛 InvalidOperationException，
            // 模型被迫退化成双重编码字符串绕行——描述引导与绑定层口径自相矛盾）。
            // 工具侧（如 TodoTools）本就自行 JsonDocument.Parse 字符串内容，两种形式同收。
            if (actualType == typeof(string))
            {
                if (el.ValueKind == JsonValueKind.Array || el.ValueKind == JsonValueKind.Object)
                    return el.GetRawText();
                return el.GetString() ?? "";
            }
            if (actualType == typeof(int)) return el.GetInt32();
            if (actualType == typeof(long)) return el.GetInt64();
            if (actualType == typeof(double)) return el.GetDouble();
            if (actualType == typeof(float)) return (float)el.GetDouble();
            if (actualType == typeof(bool)) return el.GetBoolean();
            if (actualType == typeof(int[]))
                return el.EnumerateArray().Select(e => e.GetInt32()).ToArray();
            if (actualType == typeof(string[]))
                return el.EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
            return el.ToString();
        }
    }
}

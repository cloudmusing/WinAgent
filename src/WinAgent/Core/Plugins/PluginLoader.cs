using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;
using WinAgent.Plugins.Abstractions;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent.Core.Plugins
{
    /// <summary>
    /// 插件加载器 + 检测链路由（蓝图 §5）。启动扫描 plugins/ 下所有含 plugin.json 的子目录：
    /// 已启用（且凭据声明哈希未变化）的激活入链；其余登记为 installed-disabled / pending-confirm / rejected。
    /// 任何加载期问题（坏 JSON/Id 不符/契约不符/加载异常…）只记录跳过，绝不抛出（§9 验收）。
    ///
    /// 不变量（roadmap §2）：
    /// - 路由语义：插件链先于内置分派；链内排序 = priority（默认 100，小者先）+ Id 字典序；
    ///   禁用 = 断新客不杀在途；快照枚举零锁（volatile 数组整体替换，评审 P2）。
    /// - 单源清单：契约/MEAI/System.Text.Json/Bcl/Channels 一律解析到宿主副本，
    ///   AssemblyResolve 进程级常驻不摘钩（R1-1D/R1-2）。
    /// - 门槛 = ContractMajor + MEAI 主版本（MinHostVersion 已删除）。
    /// </summary>
    public sealed class PluginLoader
    {
        /// <summary>共享单源清单（不变量 2）：这些程序集一律用宿主副本（简单名 + 主版本校验，
        /// minor 漂移由宿主 bindingRedirect 吸收——R1-4C）。</summary>
        private static readonly HashSet<string> SharedSingleSource = new HashSet<string>(StringComparer.Ordinal)
        {
            "WinAgent.Plugins.Abstractions",
            "Microsoft.Extensions.AI.Abstractions",
            "Microsoft.Extensions.AI",
            "System.Text.Json",
            "Microsoft.Bcl.AsyncInterfaces",
            "System.Threading.Channels",
        };

        private readonly string _rootDir;
        private readonly IPluginStateStore _store;
        private readonly Version _hostVersion;

        private volatile InstalledPluginInfo[] _installed = new InstalledPluginInfo[0];
        private volatile PluginHandle[] _active = new PluginHandle[0];
        private volatile bool _scanned;
        private static int _resolverHooked;
        /// <summary>per-plugin 激活互斥（TryAdd），双击启用仅一次 Initialize（Phase 2 §2.4）。</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _activating =
            new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.Ordinal);

        private static PluginLoader _instance;

        /// <summary>生产单例：exe 同级 plugins/ + config.json 状态存储。</summary>
        public static PluginLoader Instance =>
            _instance ?? (_instance = new PluginLoader(DefaultRootDir(), new ConfigPluginStateStore()));

        /// <summary>取生产单例并确保已扫描（工厂/模型拉取入口的惰性防线：即使启动装配遗漏也不至于空链）。</summary>
        public static PluginLoader EnsureInstanceLoaded()
        {
            var loader = Instance;
            if (!loader._scanned) loader.LoadAll();
            return loader;
        }

        /// <summary>测试注入：替换生产单例（测试收尾置回 null 恢复）。</summary>
        internal static void SetInstanceForTest(PluginLoader loader) => _instance = loader;

        /// <summary>启停状态变更通知（2026-11-06 右栏「插件」页签/设置页刷新用；参数=插件 Id）。
        /// 仅 TryEnable 成功/Disable/自动禁用/凭据失配转待确认时发——其余扫描内部状态写不发，
        /// 防与设置页刷新→LoadAll 互相触发成环（转换只发生一次，环至多多跑一轮即收敛）。
        /// 订阅方自行 marshal 到 UI 线程。</summary>
        public event Action<string> StateChanged;

        private void FireStateChanged(string pluginId)
        {
            var h = StateChanged;
            if (h != null) { try { h(pluginId); } catch (Exception ex) { AppLogger.Warn($"[PluginLoader] StateChanged 订阅方异常({pluginId}): {ex.Message}"); } }
        }

        public static string DefaultRootDir() =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plugins");

        public PluginLoader(string rootDir, IPluginStateStore store, Version hostVersion = null)
        {
            _rootDir = rootDir;
            _store = store ?? new InMemoryPluginStateStore();
            _hostVersion = hostVersion ?? typeof(PluginLoader).Assembly.GetName().Version;
        }

        /// <summary>全部已发现插件（含拒载/未启用）。不可变快照。</summary>
        public IReadOnlyList<InstalledPluginInfo> Installed => _installed;

        /// <summary>插件链（已启用且未自动禁用，priority + Id 排序）。不可变快照，枚举零锁。</summary>
        public IReadOnlyList<PluginHandle> ActivePlugins => _active;

        public PluginHandle FindActive(string pluginId) =>
            _active.FirstOrDefault(h => string.Equals(h.Id, pluginId, StringComparison.Ordinal));

        // ─────────────────────────── 启动扫描（§5.1） ───────────────────────────

        /// <summary>扫描/激活全程锁（Phase 2 §2.4 并发防护补充）：LoadAll 可被启动装配、
        /// 设置页刷新、EnsureInstanceLoaded 惰性路径并发触发——串行化防双扫描双激活。</summary>
        private readonly object _loadLock = new object();

        /// <summary>扫描并激活已启用插件。可重入：已在链上的插件复用既有句柄（不重复 Initialize）。
        /// 启动序（Phase 2 §4.2）：removed 清理先行于扫描——删除失败保留标记下轮再删，绝不阻断启动。</summary>
        public void LoadAll()
        {
            lock (_loadLock)
            {
                LoadAllLocked();
            }
        }

        private void LoadAllLocked()
        {
            CleanupRemovedBeforeScan();

            var installed = new List<InstalledPluginInfo>();
            var active = new List<PluginHandle>(_active); // 复用链上句柄，禁用态由扫描逐个修正
            // 上一轮已装快照（2026-11-06）：ScanDirectory 继承已禁用插件的句柄用——重扫每插件
            // 新建 info 对象，丢句柄会让重启用走「重新激活」分支新建第二个实例（Initialize 二跑、
            // 契约静态事件双订阅——Excel 类插件在 Initialize 订阅 FileOpenRequested，双实例=双触发）。
            var prevInstalled = _installed;

            try
            {
                if (Directory.Exists(_rootDir))
                {
                    var dirs = new List<string>();
                    try { dirs.AddRange(Directory.EnumerateDirectories(_rootDir)); }
                    catch (Exception ex) { AppLogger.Warn($"[PluginLoader] 枚举插件根目录失败: {ex.Message}"); }

                    foreach (var dir in dirs.OrderBy(d => Path.GetFileName(d.TrimEnd('\\', '/')), StringComparer.Ordinal))
                    {
                        var info = ScanDirectory(dir, active, prevInstalled);
                        if (info == null) continue; // 无 plugin.json：非插件目录，静默忽略
                        installed.Add(info);
                    }
                }
                else
                {
                    AppLogger.Info($"[PluginLoader] 插件根目录不存在(空态正常): {_rootDir}");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[PluginLoader] 扫描失败: {ex}"); // 兜底：扫描器自身异常不崩宿主
            }

            active.RemoveAll(h => !h.IsActive || installed.All(i => i.Handle != h));
            active.Sort(CompareChain);
            _installed = installed.ToArray();
            _active = active.ToArray();
            _scanned = true;

            // 链上插件统一触发夹具校验（指纹缓存命中时零开销立即返回；文件变化/上次校验时
            // 安装未完成的 → 重验）。治"恢复目录拷到一半时校验抢跑出红、拷完后红卡死不自愈"
            // （复用路径原先不重验——2026-10-07 用户实测踩中）。
            foreach (var handle in _active)
                PluginValidation.ValidateInBackground(handle);

            AppLogger.Info($"[PluginLoader] 扫描完成: 发现 {installed.Count} 个插件，激活 {active.Count} 个" +
                (installed.Count > 0 ? "（" + string.Join(", ", installed.Select(i => $"{i.Id}={StatusText(i)}")) + "）" : ""));
        }

        private static string StatusText(InstalledPluginInfo i) =>
            i.Handle != null && i.Handle.IsActive ? "active" : (i.Issue ?? i.State ?? i.Status.ToString());

        private InstalledPluginInfo ScanDirectory(string dir, List<PluginHandle> activeChain,
            IReadOnlyList<InstalledPluginInfo> prevInstalled)
        {
            var jsonPath = Path.Combine(dir, PluginJson.FileName);
            if (!File.Exists(jsonPath)) return null;

            var dirname = Path.GetFileName(dir.TrimEnd('\\', '/'));
            var info = new InstalledPluginInfo { Id = dirname, Directory = dir };

            PluginManifestParseResult parsed;
            try { parsed = PluginJson.Parse(jsonPath); }
            catch (PluginJsonException ex)
            {
                return Rejected(info, ex.Kind, ex.Message);
            }
            catch (Exception ex)
            {
                return Rejected(info, "bad-json", ex.Message);
            }

            info.Manifest = parsed.Manifest;
            info.Assembly = parsed.Assembly;
            info.Priority = parsed.Priority;
            info.Id = parsed.Manifest.Id;

            if (!string.Equals(parsed.Manifest.Id, dirname, StringComparison.Ordinal))
                return Rejected(info, "id-mismatch", $"清单 id='{parsed.Manifest.Id}' ≠ 文件夹名 '{dirname}'");
            if (parsed.Manifest.ContractMajor != PluginContract.Major)
                return Rejected(info, "contract-incompatible",
                    $"契约主版本 {parsed.Manifest.ContractMajor} ≠ 宿主 {PluginContract.Major}");
            // 保留 id（2026-11-06 内置能力组）：内置组（os-maintenance 等）状态键与外装插件同住
            // AgentConfig.Plugins——同名外装插件会经下方状态门改写内置组记录。拒载须放在读/写
            // 状态记录**之前**（先于任何 PersistState）。
            if (BuiltinPluginCatalog.IsReservedId(parsed.Manifest.Id))
                return Rejected(info, "reserved-id",
                    $"id '{parsed.Manifest.Id}' 为内置能力组保留 id（不可被外装插件占用）");

            // 状态门（§5.1）：默认未启用；凭据声明变化 → 强制重新确认（R1-2）
            var record = _store.Get(parsed.Manifest.Id) ?? new PluginStateRecord { State = PluginStates.Disabled };
            if (record.State == PluginStates.Removed
                && File.Exists(Path.Combine(dir, UninstallMarkerFileName)))
                return null; // 卸载标记在：跳过（清理序删除失败，下轮再删）
            if (record.State == PluginStates.Removed)
            {
                // 无卸载标记 = 卸载后重装 → 清记录转 installed-disabled（Phase 2 §4.2）
                PersistState(parsed.Manifest.Id, r => { r.State = PluginStates.Disabled; r.UninstalledAtUtcTicks = 0; });
                record = _store.Get(parsed.Manifest.Id) ?? record;
                AppLogger.Info($"[PluginLoader] 卸载后重装，恢复可见: {parsed.Manifest.Id}");
            }
            var currentHash = ComputeCredsHash(parsed.Manifest.CredentialFiles);
            if (record.State == PluginStates.Enabled
                && !string.Equals(record.ConfirmedCredsHash, currentHash, StringComparison.Ordinal))
            {
                PersistState(parsed.Manifest.Id, r => r.State = PluginStates.PendingConfirm);
                record = _store.Get(parsed.Manifest.Id) ?? record;
                // 已在链上的插件（更新发生在会话中）→ 摘链停新客，在途实例自然结束；
                // 桥接面同步撤出（2026-11-06）：待确认=事实停用，工具/提示词段/页签下一轮即撤
                activeChain.RemoveAll(h => string.Equals(h.Id, parsed.Manifest.Id, StringComparison.Ordinal));
                DocumentPluginBridge.Unregister(parsed.Manifest.Id);
                FireStateChanged(parsed.Manifest.Id);
            }

            info.State = record?.State ?? PluginStates.Disabled;

            // 已在链上（重复扫描/启用后重扫）→ 复用句柄，不重复 Initialize
            var existing = activeChain.FirstOrDefault(h => string.Equals(h.Id, parsed.Manifest.Id, StringComparison.Ordinal));
            if (existing != null && existing.IsActive && record.State == PluginStates.Enabled)
            {
                info.Handle = existing;
                info.Status = PluginLoadStatus.Activated;
                return info;
            }

            // 句柄继承（2026-11-06）：已禁用/待确认/自动禁用但曾激活过（netfx 实例已加载、不可卸载）
            // → 从上一轮已装快照继承句柄。重启用由此恒走「复用句柄」分支（TryEnableCore），
            // 不再新建第二个实例（Initialize 二跑/契约静态事件双订阅防线上的一环）。
            if (info.Handle == null && prevInstalled != null)
            {
                var prev = prevInstalled.FirstOrDefault(i => string.Equals(i.Id, info.Id, StringComparison.Ordinal));
                if (prev?.Handle != null && string.Equals(prev.Directory, dir, StringComparison.OrdinalIgnoreCase))
                    info.Handle = prev.Handle;
            }

            if (record.State != PluginStates.Enabled)
            {
                info.Status = record.State == PluginStates.PendingConfirm
                    ? PluginLoadStatus.PendingConfirm
                    : PluginLoadStatus.InstalledDisabled;
                return info; // ← TryActivate 零调用：安装未启用 = 插件代码零执行（§9 锚点）
            }

            var handle = TryActivate(dir, parsed, info);
            if (handle != null)
            {
                info.Handle = handle;
                info.Status = PluginLoadStatus.Activated;
                activeChain.RemoveAll(h => string.Equals(h.Id, handle.Id, StringComparison.Ordinal));
                activeChain.Add(handle);
            }
            else
            {
                // 注意：Activated 是枚举默认值 0——激活失败必须显式置 Rejected（Issue 由 TryActivate 填）
                info.Status = PluginLoadStatus.Rejected;
            }
            return info;
        }

        private InstalledPluginInfo Rejected(InstalledPluginInfo info, string issue, string detail)
        {
            info.Status = PluginLoadStatus.Rejected;
            info.Issue = issue;
            AppLogger.Warn($"[PluginLoader] 插件拒载 {info.Directory}: {issue} ({detail})");
            return info;
        }

        // ─────────────────────────── 程序集激活（§5.2） ───────────────────────────

        private PluginHandle TryActivate(string dir, PluginManifestParseResult parsed, InstalledPluginInfo info)
        {
            try
            {
                EnsureResolverHooked(); // 进程级一次，常驻不摘钩

                var dllPath = Path.Combine(dir, parsed.Assembly);
                if (!File.Exists(dllPath))
                {
                    info.Issue = "assembly-missing";
                    AppLogger.Warn($"[PluginLoader] 插件程序集缺失: {dllPath}");
                    return null;
                }

                // 影子拷贝（R1-1G）：整目录流式复制到 %LOCALAPPDATA% 缓存再加载——解 netfx 文件锁 + MOTW
                var shadowDir = ShadowCopy(dir, parsed.Manifest.Id);
                var shadowDll = Path.Combine(shadowDir, parsed.Assembly);
                if (!File.Exists(shadowDll)) shadowDll = dllPath;

                var asm = Assembly.LoadFrom(shadowDll);

                // MEAI 主版本门槛（不变量 2：ContractMajor + MEAI 主版本；minor 由 bindingRedirect 吸收）
                var hostMeaiMajor = typeof(MEAI.IChatClient).Assembly.GetName().Version.Major;
                var meaiRef = asm.GetReferencedAssemblies()
                    .FirstOrDefault(a => string.Equals(a.Name, "Microsoft.Extensions.AI.Abstractions", StringComparison.Ordinal));
                if (meaiRef != null && meaiRef.Version.Major != hostMeaiMajor)
                {
                    info.Issue = "meai-major-mismatch";
                    AppLogger.Warn($"[PluginLoader] {parsed.Manifest.Id}: MEAI.Abstractions 主版本不符 " +
                        $"(插件 {meaiRef.Version.Major} vs 宿主 {hostMeaiMajor})");
                    return null;
                }

                // 契约类型在宿主侧先于插件就位（类型同一性双保险之第一层：同身份已加载 → 宿主副本恒赢）
                var pluginType = typeof(IHarnessPlugin);

                string pendingIssue = null;
                foreach (var type in SafeGetTypes(asm))
                {
                    if (type.IsAbstract || type.IsInterface) continue;
                    if (!pluginType.IsAssignableFrom(type)) continue; // 用宿主契约类型判断（类型同一性在此体现）
                    var ctor = type.GetConstructor(Type.EmptyTypes);
                    if (ctor == null || !ctor.IsPublic) continue;

                    var plugin = (IHarnessPlugin)Activator.CreateInstance(type);

                    var dataDir = Path.Combine(dir, "data");
                    Directory.CreateDirectory(dataDir); // 契约：DataDirectory 宿主保证存在
                    var gateway = new CredentialGateway(parsed.Manifest.Id, parsed.Manifest, dataDir, _hostVersion, LlmCompletionService.Instance);   // v1.4：LLM 单趟补全通道（SQL 编辑器 AI 建议）

                    // Initialize 预算 5s（Phase 2 §2.3）：挂起型插件在激活期即被拒（load-failed 不入链）；
                    // 迟到完成丢弃——"仅一次"承诺由激活状态机兜底（本实例放弃，不入链）
                    var initTask = Task.Run(() => plugin.Initialize(gateway));
                    if (!initTask.Wait(TimeSpan.FromMilliseconds(PluginGuard.MetaTimeoutMs)))
                    {
                        info.Issue = $"initialize-timeout (>{PluginGuard.MetaTimeoutMs}ms)";
                        AppLogger.Warn($"[PluginLoader] {parsed.Manifest.Id}: Initialize 超时，激活放弃（迟到完成丢弃）");
                        initTask.ContinueWith(t =>
                            AppLogger.Warn($"[PluginLoader] {parsed.Manifest.Id}: Initialize 超时后迟到完成（丢弃）"),
                            TaskContinuationOptions.ExecuteSynchronously);
                        return null;
                    }
                    // Initialize 同步抛出 → 外层 catch 记 load-failed（加载失败 ≠ 宿主崩溃）

                    var rt = plugin.Manifest;
                    if (!string.Equals(plugin.Id, parsed.Manifest.Id, StringComparison.Ordinal)
                        || rt == null
                        || !string.Equals(rt.Version, parsed.Manifest.Version, StringComparison.Ordinal)
                        || rt.ContractMajor != parsed.Manifest.ContractMajor)
                    {
                        pendingIssue = pendingIssue ?? "manifest-drift"; // 运行时清单与 plugin.json 必须一致
                        AppLogger.Warn($"[PluginLoader] {parsed.Manifest.Id}: 运行时清单漂移 " +
                            $"(id={plugin.Id} version={rt?.Version}/{rt?.ContractMajor})");
                        continue;
                    }

                    var handle = new PluginHandle(plugin, parsed.Manifest, parsed.Priority, dir, shadowDir);
                    AppLogger.Info($"[PluginLoader] 插件已激活: {parsed.Manifest.Id} v{parsed.Manifest.Version}" +
                        $" (priority={parsed.Priority}, shadow={shadowDir})");
                    // 文档能力扩展面（契约 v1.1）：可选实现 IDocumentPlugin——工具注册经桥接入，
                    // 面板挂载/退出清理由宿主 UI 与 Program 退出路径另行驱动（见 DocumentPluginBridge）
                    DocumentPluginBridge.OnActivated(parsed.Manifest.Id, plugin);
                    PluginValidation.ValidateInBackground(handle); // 后台夹具校验（Phase 3 §3.4，绝不同步跑）
                    return handle;
                }

                info.Issue = pendingIssue ?? "no-entry-point";
                AppLogger.Warn($"[PluginLoader] {parsed.Manifest.Id}: {info.Issue}");
                return null;
            }
            catch (Exception ex)
            {
                info.Issue = "load-failed: " + ex.Message;
                AppLogger.Warn($"[PluginLoader] {parsed.Manifest.Id} 加载失败: {ex}"); // 加载失败 ≠ 宿主崩溃
                return null;
            }
        }

        private static Type[] SafeGetTypes(Assembly asm)
        {
            try { return asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex)
            {
                // 类型加载失败明细（2026-10-15 excel 插件 no-entry-point 排查加：静默吞 LoaderExceptions
                // 会让缺依赖问题无从诊断——首版 dist 漏 Acornima 即此形态）
                foreach (var le in ex.LoaderExceptions.Take(3))
                    AppLogger.Warn($"[PluginLoader] {asm.GetName().Name} 类型加载失败: {le?.Message}");
                return ex.Types.Where(t => t != null).ToArray();
            }
            catch { return new Type[0]; }
        }

        // ─────────────── 单源解析器（进程级常驻，永不摘钩——R1-1D/R1-2/R2-3） ───────────────

        private static void EnsureResolverHooked()
        {
            if (Interlocked.Exchange(ref _resolverHooked, 1) == 1) return;
            // 依赖解析多数发生在首次 JIT 时：激活完就摘钩会让会话中途 FileNotFoundException
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            try
            {
                var requested = new AssemblyName(args.Name);
                var simpleName = requested.Name;
                if (string.IsNullOrEmpty(simpleName)) return null;

                if (SharedSingleSource.Contains(simpleName))
                {
                    var wantMajor = requested.Version?.Major;
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        var name = asm.GetName();
                        if (!string.Equals(name.Name, simpleName, StringComparison.Ordinal)) continue;
                        var gotMajor = name.Version?.Major;
                        if (wantMajor == null || gotMajor == null || gotMajor == wantMajor)
                            return asm; // 一律宿主副本（已加载副本优先）
                    }
                    // 宿主尚未加载（如 System.Threading.Channels 常晚于插件 JIT 到场）：
                    // 主动装载宿主目录的副本——仍是单源；主版本不符则不代答，让失败显式暴露
                    var hostCopy = LoadHostCopy(simpleName);
                    if (hostCopy != null && (wantMajor == null || hostCopy.GetName().Version?.Major == wantMajor))
                        return hostCopy;
                    return null;
                }

                // 插件私有依赖：请求方位于插件影子目录 → 探测该目录与 lib/ 子目录（R2-3）
                var requestPath = args.RequestingAssembly?.Location;
                if (string.IsNullOrEmpty(requestPath)) return null;
                var dir = Path.GetDirectoryName(requestPath);
                if (string.IsNullOrEmpty(dir)) return null;
                foreach (var candidate in new[]
                {
                    Path.Combine(dir, simpleName + ".dll"),
                    Path.Combine(dir, "lib", simpleName + ".dll"),
                })
                    if (File.Exists(candidate)) return Assembly.LoadFrom(candidate);
                return null;
            }
            catch { return null; } // 解析器自身异常绝不能杀加载线程
        }

        /// <summary>装载宿主输出目录下的程序集副本（单源解析器专用：共享名单成员未加载时）。</summary>
        private static Assembly LoadHostCopy(string simpleName)
        {
            try
            {
                var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, simpleName + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            }
            catch { return null; }
        }

        // ─────────────────────────── 影子拷贝（R1-1G） ───────────────────────────

        /// <summary>影子缓存根目录（%LOCALAPPDATA%\WinAgent\plugin-cache）。</summary>
        public static string ShadowCacheRoot() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinAgent", "plugin-cache");

        private static string ShadowCopy(string sourceDir, string pluginId)
        {
            var cacheRoot = ShadowCacheRoot();
            var target = Path.Combine(cacheRoot, pluginId);
            var staging = Path.Combine(cacheRoot, pluginId + ".__staging");
            var markerPath = Path.Combine(target, ".plugin-cache.json");

            var fingerprint = DirFingerprint(sourceDir);
            try
            {
                if (Directory.Exists(target)
                    && File.Exists(markerPath)
                    && File.ReadAllText(markerPath).Trim() == fingerprint)
                    return target; // 缓存命中（安装目录无变化）

                if (Directory.Exists(staging)) TryDeleteDir(staging);
                Directory.CreateDirectory(staging);
                CopyTreeStream(sourceDir, staging); // 流式复制：新文件不带 MOTW/低完整性标签
                File.WriteAllText(Path.Combine(staging, ".plugin-cache.json"),
                    fingerprint, new UTF8Encoding(false));

                try
                {
                    if (Directory.Exists(target)) TryDeleteDir(target);
                    Directory.Move(staging, target);
                    PruneOverflowSlots(cacheRoot, pluginId);   // 主槽刷新成功 → 历史溢出槽清掉（尽力）
                }
                catch (Exception lockedEx)
                {
                    // 旧缓存被已加载的 DLL 锁住（更新插件时旧宿主/旧探针进程还活着）：改走
                    // "指纹溢出槽" <id>.v<hash8>——每个插件版本一个专用目录，新进程加载新槽、
                    // 老进程继续用老槽，互不锁互不覆盖（旧单一槽方案在此只能"沿用旧副本"，
                    // 插件每改一轮、宿主不重启，探针就永远吃到旧 dll——2026-10-25 实证）。
                    AppLogger.Warn($"[PluginLoader] 影子缓存 {pluginId} 原地锁定，尝试指纹溢出槽: {lockedEx.Message}");
                    var overflow = Path.Combine(cacheRoot, pluginId + ".v" + FingerprintTag(fingerprint));
                    try
                    {
                        var overflowMarker = Path.Combine(overflow, ".plugin-cache.json");
                        if (Directory.Exists(overflow) && File.Exists(overflowMarker)
                            && File.ReadAllText(overflowMarker).Trim() == fingerprint)
                        {
                            TryDeleteDir(staging);   // 溢出槽已是本版本：复用
                        }
                        else
                        {
                            if (Directory.Exists(overflow)) TryDeleteDir(overflow);
                            Directory.Move(staging, overflow);   // marker 已在 staging 内
                        }
                        return overflow;
                    }
                    catch (Exception ex2)
                    {
                        AppLogger.Warn($"[PluginLoader] 溢出槽 {pluginId} 也不可用，沿用旧副本: {ex2.Message}");
                        TryDeleteDir(staging);
                        if (Directory.Exists(target)) return target;
                        throw;
                    }
                }
                return target;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[PluginLoader] 影子拷贝失败({pluginId})，直接加载安装目录: {ex.Message}");
                TryDeleteDir(staging);
                return sourceDir; // 兜底：功能不阻断（承担文件锁/MOTW 风险）
            }
        }

        /// <summary>目录指纹：全部文件（相对路径、长度、LastWriteTimeUtc）排序后哈希。更新换文件 → 指纹变 → 重拷/
        /// 夹具校验重跑。internal 供 PluginValidation 复用。</summary>
        internal static string DirFingerprint(string dir)
        {
            var sb = new StringBuilder();
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Select(p => new { Rel = p.Substring(dir.Length).TrimStart('\\', '/').ToLowerInvariant(), Full = p })
                .OrderBy(x => x.Rel, StringComparer.Ordinal))
            {
                var fi = new FileInfo(f.Full);
                sb.Append(f.Rel).Append('|').Append(fi.Length).Append('|')
                  .Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
            }
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
        }

        /// <summary>指纹短标签（溢出槽名用）：SHA256 前 8 个十六进制字符——路径安全、跨进程稳定。</summary>
        private static string FingerprintTag(string fingerprint)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(fingerprint ?? ""));
                var sb = new StringBuilder(8);
                for (int i = 0; i < 4; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>主槽刷新成功后清历史溢出槽（尽力而为：被锁的留着，下次再清）。</summary>
        private static void PruneOverflowSlots(string cacheRoot, string pluginId)
        {
            try
            {
                var prefix = pluginId + ".v";
                foreach (var dir in Directory.EnumerateDirectories(cacheRoot, prefix + "*"))
                    TryDeleteDir(dir);
            }
            catch { /* 清不掉不碍事 */ }
        }

        private static void CopyTreeStream(string sourceDir, string targetDir)
        {
            foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(sourceDir.Length).TrimStart('\\', '/');
                var dst = Path.Combine(targetDir, rel);
                var dstDir = Path.GetDirectoryName(dst);
                if (!Directory.Exists(dstDir)) Directory.CreateDirectory(dstDir);
                using (var src = File.OpenRead(file))
                using (var outFs = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
                    src.CopyTo(outFs); // 流复制：不复制 Zone.Identifier 等 ADS
            }
        }

        private static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch { /* 尽力而为：残留由下次 staging 覆盖 */ }
        }

        // ─────────────────────── 故障隔离与路由（§5.3/§5.5） ───────────────────────

        /// <summary>
        /// 元方法故障隔离包装（蓝图 §5.3 / Phase 2 §2.2-2.3）：
        /// - Task.Run + 限时 Wait：绝不持任何宿主锁执行插件代码（防孤儿线程永久占锁锁死加载器）
        /// - Initialize/Matches/CreateClient 预算 5s；GetModelCatalog 单列 15s（在线型目录内部超时
        ///   必须显著小于宿主预算——派生约束见契约注释）
        /// - 超时 → RecordFault(TimeoutException) + PluginTimeoutException；迟到完成一律丢弃
        ///   并记 late-completion 日志（不用 QueueUserWorkItem——netfx 未观察 Task 异常默认不崩进程）
        /// - 失败计故障，10 分钟内 ≥3 次自动禁用（摘链先行，落盘异步）
        /// - OperationCanceledException = 用户取消，不计故障（测试锚点）
        /// - 成功清零（clearOnSuccess）：仅 GetModelCatalog 等重活清——Matches/CreateClient 是
        ///   轻量纯函数，成功不清零，否则流式看门狗三振永远凑不齐（§2.1/§2.2 语义取舍，见回填）
        /// </summary>
        internal T Guarded<T>(PluginHandle handle, string operation, Func<IHarnessPlugin, T> op,
            bool clearOnSuccess = false)
        {
            if (!handle.IsActive)
                throw new PluginFaultException(handle.Id, operation,
                    new InvalidOperationException("插件不在链上（已禁用/自动禁用）"));

            var timeoutMs = operation == "GetModelCatalog" ? PluginGuard.CatalogTimeoutMs : PluginGuard.MetaTimeoutMs;
            var task = Task.Run(() => op(handle.Plugin));
            bool completed;
            try
            {
                // 注意：Wait(timeout) 对"已故障"任务同样抛 AggregateException——在此解包，
                // 计数逻辑只能见到插件原始异常（Phase 2 §2.3）。
                completed = task.Wait(TimeSpan.FromMilliseconds(timeoutMs));
            }
            catch (AggregateException aggr)
            {
                var inner = aggr.InnerException ?? aggr;
                if (inner is OperationCanceledException)
                    throw new PluginFaultException(handle.Id, operation, inner); // 用户取消不计故障
                RecordFaultAndMaybeDisable(handle, operation, inner);
                throw new PluginFaultException(handle.Id, operation, inner);
            }

            if (!completed)
            {
                var timeoutEx = new TimeoutException($"{operation} 超过 {timeoutMs}ms");
                RecordFaultAndMaybeDisable(handle, operation, timeoutEx);
                MarkIgnoredLate(handle, operation, task);
                throw new PluginTimeoutException(handle.Id, operation, timeoutMs);
            }

            if (clearOnSuccess)
                handle.ClearFaults(); // 重活成功才算健康证明（语义见方法注释）
            return task.Result;
        }

        /// <summary>计一次故障；达阈值（10 分钟 3 次）自动禁用：摘链先行（内存立即生效）+ 异步落盘。</summary>
        private void RecordFaultAndMaybeDisable(PluginHandle handle, string operation, Exception ex)
        {
            var thresholdHit = handle.RecordFault();
            if (thresholdHit)
            {
                handle.MarkAutoDisabled();
                OnGuardAutoDisable(handle,
                    $"{operation} 故障达到阈值(10 分钟 3 次)自动禁用，最后异常({ex.GetType().Name}): {ex.Message}");
            }
            else
            {
                AppLogger.Warn($"[plugin:{handle.Id}] {operation} 故障({handle.FaultCount}/3): {ex.Message}");
            }
        }

        /// <summary>自动禁用统一入口（Guarded 与 PluginClientGuard 共用）：摘链 + 状态落盘（auto-disabled，
        /// 并清空 ConfirmedCredsHash——重启用必须重新过权限确认，Phase 2 §4.2）+ 审计日志。
        /// 落盘异步（内存先行；ConfigStore.Save 已串行化）。</summary>
        internal void OnGuardAutoDisable(PluginHandle handle, string reason)
        {
            RemoveFromActive(handle.Id);
            // 桥接面同步撤出（2026-11-06）：自动禁用=事实停用，工具/提示词段/页签自下一轮撤走
            DocumentPluginBridge.Unregister(handle.Id);
            var pluginId = handle.Id;
            Task.Run(() =>
            {
                try
                {
                    PersistState(pluginId, r =>
                    {
                        r.State = PluginStates.AutoDisabled;
                        r.DisabledReason = reason;
                        r.ConfirmedCredsHash = ""; // 重启用须重新过权限确认
                    });
                }
                catch (Exception persistEx)
                {
                    AppLogger.Warn($"[PluginLoader] 自动禁用落盘失败({pluginId}，内存态已生效): {persistEx.Message}");
                }
            });
            AppLogger.Error($"[plugin:{pluginId}] auto-disabled after 3 faults ({reason})");
            FireStateChanged(pluginId);
        }

        /// <summary>迟到完成观察：记日志并观察异常（防未观察 Task 异常路径），结果一律丢弃不二次计数。</summary>
        private static void MarkIgnoredLate<T>(PluginHandle handle, string operation, Task<T> task)
        {
            var pluginId = handle.Id;
            task.ContinueWith(t =>
            {
                if (t.IsFaulted)
                    AppLogger.Warn($"[plugin:{pluginId}] {operation} 超时后迟到失败（丢弃，不二次计数）: {t.Exception?.GetBaseException()?.Message}");
                else
                    AppLogger.Warn($"[plugin:{pluginId}] {operation} 超时后迟到完成（结果丢弃）");
            }, TaskContinuationOptions.ExecuteSynchronously);
        }

        private void RemoveFromActive(string pluginId)
        {
            // 快照整体替换（枚举零锁）；在途客户端实例自然结束——禁用=断新客不杀在途（不变量 5）
            var remaining = _active.Where(h => !string.Equals(h.Id, pluginId, StringComparison.Ordinal)).ToArray();
            _active = remaining;
        }

        /// <summary>经注入的状态存储做读-改-写（保持 ConfirmedCredsHash 等未涉及字段），失败只记日志。</summary>
        private void PersistState(string pluginId, Action<PluginStateRecord> mutate)
        {
            try
            {
                var rec = _store.Get(pluginId) ?? new PluginStateRecord();
                mutate(rec);
                _store.Set(pluginId, rec);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[PluginLoader] 插件状态落盘失败({pluginId}): {ex.Message}");
            }
        }

        private static int CompareChain(PluginHandle a, PluginHandle b)
        {
            var byPriority = a.Priority.CompareTo(b.Priority);
            return byPriority != 0 ? byPriority : string.CompareOrdinal(a.Id, b.Id);
        }

        /// <summary>
        /// 工厂接入（§5.5）：插件链先于内置分派；首个 Matches 命中即由该插件接管。
        /// 返回 null = 无插件认领（走内置）；插件故障抛 PluginFaultException（已认领供应商不静默回落内置）。
        /// 返回的客户端一律包 PluginClientGuard（流式故障归因 + chunk 间空闲看门狗，Phase 2 §2.1）。
        /// </summary>
        public MEAI.IChatClient TryCreateClient(HarnessProviderContext ctx)
        {
            foreach (var handle in _active)
            {
                if (!handle.IsActive) continue;
                if (!Guarded(handle, "Matches", p => p.Matches(ctx))) continue;
                var client = Guarded(handle, "CreateClient", p => p.CreateClient(ctx));
                if (client == null) throw new PluginFaultException(handle.Id, "CreateClient",
                    new InvalidOperationException("CreateClient 返回 null"));
                return new PluginClientGuard(this, handle, client);
            }
            return null;
        }

        /// <summary>模型目录接入（§5.5）：返回 null = 无插件认领；Handle 非空 + Catalog null = 认领但不提供目录。</summary>
        public PluginCatalogResult TryGetModelCatalog(HarnessProviderContext ctx)
        {
            foreach (var handle in _active)
            {
                if (!handle.IsActive) continue;
                if (!Guarded(handle, "Matches", p => p.Matches(ctx))) continue;
                var catalog = Guarded(handle, "GetModelCatalog", p => p.GetModelCatalog(ctx), clearOnSuccess: true);
                return new PluginCatalogResult { Handle = handle, Catalog = catalog };
            }
            return null;
        }

        // ─────────────────────── 启用/禁用/确认/卸载（管理闭环） ───────────────────────

        /// <summary>记录启用确认（确认对话框 OK 后调用）：落 confirmedCredsHash。清单再变化 → 哈希失配 → 重新确认。</summary>
        public void MarkConfirmed(string pluginId)
        {
            var info = _installed.FirstOrDefault(i => string.Equals(i.Id, pluginId, StringComparison.Ordinal));
            var hash = ComputeCredsHash(info?.Manifest?.CredentialFiles);
            PersistState(pluginId, r => r.ConfirmedCredsHash = hash);
        }

        /// <summary>
        /// 启用并激活。前置：MarkConfirmed 已落且哈希仍匹配（否则拒绝——权限确认不可绕过；
        /// 自动禁用会清空哈希，重启用由此强制重新过权限确认，Phase 2 §4.2）。
        /// 激活失败（拒载）返回 false + error（状态不落 enabled）。
        /// 并发防护：per-plugin 激活状态机（TryAdd 互斥），双击重入直接拒绝——Initialize
        /// "仅一次"承诺由此保证（Phase 2 §2.4）。
        /// </summary>
        public bool TryEnable(string pluginId, out string error)
        {
            error = null;
            if (!_scanned) LoadAll();

            if (!_activating.TryAdd(pluginId, 1))
            {
                error = "激活进行中（防双击重入）";
                return false;
            }
            try
            {
                return TryEnableCore(pluginId, out error);
            }
            finally
            {
                _activating.TryRemove(pluginId, out _);
            }
        }

        private bool TryEnableCore(string pluginId, out string error)
        {
            error = null;
            var info = _installed.FirstOrDefault(i => string.Equals(i.Id, pluginId, StringComparison.Ordinal));
            if (info == null) { error = "插件不存在(未在 plugins/ 下发现)"; return false; }
            if (info.Status == PluginLoadStatus.Rejected) { error = "插件拒载: " + info.Issue; return false; }

            var record = _store.Get(pluginId);
            var currentHash = ComputeCredsHash(info.Manifest.CredentialFiles);
            if (record == null || string.IsNullOrEmpty(record.ConfirmedCredsHash)
                || !string.Equals(record.ConfirmedCredsHash, currentHash, StringComparison.Ordinal))
            {
                error = "凭据声明未确认(pending-confirm)——须先经权限确认(MarkConfirmed)";
                return false;
            }

            // 幂等：已在链上且有效
            var existing = FindActive(pluginId);
            if (existing != null && existing.IsActive) return true;

            PluginHandle handle;
            if (info.Handle != null)
            {
                // 曾激活后被禁用/自动禁用：复用已加载实例（netfx 不可卸载），清故障窗重新挂链
                info.Handle.ResetAutoDisabled();
                handle = info.Handle;
                PluginValidation.ValidateInBackground(handle); // 文件可能已变（更新后重验）
                // 2026-11-06 重桥接：Disable 时 DocumentPluginBridge.Unregister 撤走了工具/派发/
                // 提示词段/页签订记——重启用必须整面恢复（OnActivated 幂等：先清同 id 旧桶再加）。
                // 此前此分支不重桥接，停用→重启用后工具面/页签要重启进程才回来。
                DocumentPluginBridge.OnActivated(pluginId, handle.Plugin);
            }
            else
            {
                PluginManifestParseResult parsed;
                try { parsed = PluginJson.Parse(Path.Combine(info.Directory, PluginJson.FileName)); }
                catch (Exception ex) { error = "plugin.json 解析失败: " + ex.Message; return false; }
                var activateInfo = new InstalledPluginInfo { Id = pluginId, Directory = info.Directory };
                handle = TryActivate(info.Directory, parsed, activateInfo);
                if (handle == null)
                {
                    error = "激活失败: " + (activateInfo.Issue ?? "unknown");
                    return false;
                }
                info.Manifest = parsed.Manifest;
                info.Assembly = parsed.Assembly;
                info.Priority = parsed.Priority;
                info.Handle = handle;
            }

            PersistState(pluginId, r => { r.State = PluginStates.Enabled; r.DisabledReason = ""; });
            info.Status = PluginLoadStatus.Activated;
            info.State = PluginStates.Enabled;

            var chain = _active.Where(h => !string.Equals(h.Id, pluginId, StringComparison.Ordinal)).ToList();
            chain.Add(handle);
            chain.Sort(CompareChain);
            _active = chain.ToArray();
            AppLogger.Info($"[PluginLoader] 插件已启用入链: {pluginId} (链序 {chain.Count})");
            FireStateChanged(pluginId);
            return true;
        }

        /// <summary>禁用：停路由断新客，在途会话自然结束（netfx 不可热卸载，蓝图 §8）。
        /// 2026-11-06 补运行时撤出：桥接面（工具派发/LLM 可见/提示词段/页签订记）整面撤走——
        /// 工具表与提示词每轮重建，下一轮 LLM 请求即不含本插件；已打开页签由宿主 UI 层收
        /// SidePanePluginUnregistered 事件关闭。info.Handle 保留（重启用复用实例）。</summary>
        public void Disable(string pluginId)
        {
            PersistState(pluginId, r => { r.State = PluginStates.Disabled; r.DisabledReason = ""; });
            RemoveFromActive(pluginId);
            var info = _installed.FirstOrDefault(i => string.Equals(i.Id, pluginId, StringComparison.Ordinal));
            if (info != null)
            {
                info.State = PluginStates.Disabled;
                if (info.Status == PluginLoadStatus.Activated) info.Status = PluginLoadStatus.InstalledDisabled;
            }
            DocumentPluginBridge.Unregister(pluginId);
            AppLogger.Info($"[PluginLoader] 插件已禁用(停路由+撤桥接面): {pluginId}");
            FireStateChanged(pluginId);
        }

        /// <summary>卸载标记文件名（落进插件目录；清理序按它在不在决策——时间戳比对在负载下有竞态）。</summary>
        internal const string UninstallMarkerFileName = ".winagent-uninstalled";

        /// <summary>
        /// 卸载（Phase 2 §4.2）：禁用 + 状态 removed + 目录内落卸载标记文件；重启后启动序最前清理。
        /// 借壳边界（如实声明）：标记到重启之间插件代码仍在运行、技术上可改写其他插件目录——netfx 无法根除
        /// （含抹掉本标记文件，但那只会让清理序把目录当重装处理——不产生额外风险面）。
        /// </summary>
        public void Uninstall(string pluginId)
        {
            Disable(pluginId);
            PersistState(pluginId, r =>
            {
                r.State = PluginStates.Removed;
                r.DisabledReason = "uninstalled（重启后清理目录）";
                r.UninstalledAtUtcTicks = PluginGuard.Clock.UtcNow.Ticks;
            });
            try
            {
                var dir = Path.Combine(_rootDir, pluginId);
                if (Directory.Exists(dir))
                    File.WriteAllText(Path.Combine(dir, UninstallMarkerFileName),
                        PluginGuard.Clock.UtcNow.ToString("o"), new UTF8Encoding(false));
            }
            catch (Exception ex) { AppLogger.Warn($"[PluginLoader] 卸载标记写入失败({pluginId}): {ex.Message}"); }
            // 已加载的 DLL 常驻进程到退出（netfx 不可卸载）——目录删除留待下次启动清理序
            AppLogger.Info($"[PluginLoader] 插件已标记卸载(重启后清理目录): {pluginId}");
        }

        /// <summary>
        /// 启动清理序（LoadAll 最前，Phase 2 §4.2）：state==removed 的记录 →
        /// - 目录已不在 → 清记录（上次清理成功/用户手删）
        /// - 目录内有卸载标记 → 删除目录；成功清记录；失败（锁定）保留标记下轮再删
        /// - 目录在但无标记 → 卸载后重装 → 清记录转 installed-disabled（重装同 id 清除标记）
        /// 任何失败保留标记，绝不阻断启动。
        /// </summary>
        private void CleanupRemovedBeforeScan()
        {
            try
            {
                foreach (var kv in _store.GetAll())
                {
                    if (kv.Value?.State != PluginStates.Removed) continue;
                    var id = kv.Key;
                    var dir = Path.Combine(_rootDir, id);
                    try
                    {
                        if (!Directory.Exists(dir))
                        {
                            _store.Set(id, new PluginStateRecord { State = PluginStates.Disabled, UninstalledAtUtcTicks = 0 });
                            continue;
                        }
                        var markerPath = Path.Combine(dir, UninstallMarkerFileName);
                        if (File.Exists(markerPath))
                        {
                            TryDeleteDir(dir);
                            if (!Directory.Exists(dir))
                            {
                                _store.Set(id, new PluginStateRecord { State = PluginStates.Disabled, UninstalledAtUtcTicks = 0 });
                                AppLogger.Info($"[PluginLoader] 卸载清理完成: {dir}");
                            }
                            else
                            {
                                // 部分删除可能连标记一起删掉（锁定顺序任意）——补写保持"待删"语义不变式
                                try { File.WriteAllText(markerPath, PluginGuard.Clock.UtcNow.ToString("o"), new UTF8Encoding(false)); } catch { }
                                AppLogger.Warn($"[PluginLoader] 卸载清理失败(文件锁定?)，下轮再删: {dir}");
                            }
                        }
                        else
                        {
                            _store.Set(id, new PluginStateRecord { State = PluginStates.Disabled, UninstalledAtUtcTicks = 0 });
                            AppLogger.Info($"[PluginLoader] 检测到卸载后重装，清除 removed 标记: {id}");
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"[PluginLoader] 卸载清理异常(保留标记下轮再删) {id}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[PluginLoader] 清理序失败(不阻断启动): {ex.Message}");
            }
        }

        // ─────────────────────────── 映射与哈希 ───────────────────────────

        /// <summary>宿主 ModelConfig → 契约上下文（宿主负责双向映射，蓝图 §4）。
        /// sessionWorkDir 必填入 Properties（R1-1C：cmdc 信封 workingDir 与 x-project-slug 派生源）。</summary>
        public static HarnessProviderContext ToContext(ModelConfig config, string sessionWorkDir = null)
        {
            var props = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(sessionWorkDir)) props["sessionWorkDir"] = sessionWorkDir;
            return new HarnessProviderContext
            {
                Provider = config?.Provider,
                BaseUrl = config?.BaseUrl,
                ApiKey = config?.ApiKey,
                ModelId = config?.ModelId,
                Properties = props,
            };
        }

        /// <summary>凭据声明哈希：归一化路径排序后 SHA256（清单变化 → 哈希变 → 强制重新确认）。</summary>
        public static string ComputeCredsHash(IEnumerable<string> declaredPaths)
        {
            var joined = string.Join("\n",
                (declaredPaths ?? new string[0])
                    .Select(p => PluginJson.NormalizeDeclaredPath(p) ?? (p ?? ""))
                    .OrderBy(p => p, StringComparer.Ordinal));
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(joined)));
        }
    }
}

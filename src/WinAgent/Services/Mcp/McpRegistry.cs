using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using WinAgent.Core.Llm;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent.Services.Mcp
{
    /// <summary>
    /// MCP 注册表（P3）：启动后台 InitializeAsync（MainWindow Task.Run）逐 enabled server
    /// 握手 + tools/list → ToolDispatcher.RegisterDynamic 注册 `mcp__{srv}__{tool}`。
    /// HarnessToolSet.Build() 尾部 Concat(DynamicToolDefinitions)——Build 每轮新建，
    /// 静态注册表先就绪则下一轮可见（"启动后台初始化、自下一会话生效"）。
    /// 权限（评审 B M）：非 trust=合成 AlwaysAsk（任何模式必问）；trust=true=NeedsWrite
    /// （注意 auto-edit 档是 Ask 非放行——NeedsWrite≠FileEdit）。名称校验（M5）：server
    /// 名 ^[a-z0-9][a-z0-9-]{0,63}$、tool 名 ^[A-Za-z0-9][A-Za-z0-9_-]{0,127}$、终名撞名
    /// 且来源不同拒绝后注册者（防 __ 碰撞劫持）。
    /// </summary>
    public static class McpRegistry
    {
        private static readonly List<McpClient> _clients = new List<McpClient>();
        private static readonly object _sync = new object();
        private static volatile List<ToolDefinition> _definitions = new List<ToolDefinition>();
        private static readonly Dictionary<string, string> _toolOwners = new Dictionary<string, string>(StringComparer.Ordinal);
        private static bool _initialized;

        /// <summary>已注册的 MCP 工具定义（HarnessToolSet.Build 追加；未初始化=空表）。</summary>
        public static List<ToolDefinition> DynamicToolDefinitions
        {
            get { var d = _definitions; return d ?? new List<ToolDefinition>(); }
        }

        /// <summary>已接入的工具数/服务器数（UI 通知用）。</summary>
        public static int ToolCount { get { return DynamicToolDefinitions.Count; } }
        public static int ServerCount { get { lock (_sync) return _clients.Count; } }

        private static readonly Regex ServerNameRx = new Regex("^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.Compiled);
        private static readonly Regex ToolNameRx = new Regex("^[A-Za-z0-9][A-Za-z0-9_-]{0,127}$", RegexOptions.Compiled);

        /// <summary>后台初始化（幂等）：逐 server 握手注册，失败 server 日志跳过不拖累其它。</summary>
        public static void InitializeAsync(List<McpServerConfig> servers)
        {
            if (_initialized) return;
            _initialized = true;
            if (servers == null || servers.Count == 0) return;

            foreach (var cfg in servers)
            {
                if (cfg == null || !cfg.Enabled) continue;
                if (string.IsNullOrEmpty(cfg.Name) || !ServerNameRx.IsMatch(cfg.Name))
                {
                    AppLogger.Warn($"[Mcp] server 名不合法（需 ^[a-z0-9][a-z0-9-]{{0,63}}$），已禁用: {cfg.Name}");
                    continue;
                }
                if (string.Equals(cfg.Transport, "http", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(cfg.Url))
                {
                    AppLogger.Warn($"[Mcp] http server 缺 Url，已跳过: {cfg.Name}");
                    continue;
                }
                if (!string.Equals(cfg.Transport, "http", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(cfg.Command))
                {
                    AppLogger.Warn($"[Mcp] stdio server 缺 Command，已跳过: {cfg.Name}");
                    continue;
                }
                try
                {
                    var client = new McpClient(cfg);
                    client.Connect();
                    client.InitializeAsync().GetAwaiter().GetResult();
                    RegisterServerTools(cfg, client);
                    lock (_sync) _clients.Add(client);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"[Mcp] server {cfg.Name} 初始化失败（跳过）: {ex.Message}");
                }
            }
        }

        private static void RegisterServerTools(McpServerConfig cfg, McpClient client)
        {
            var listJson = client.ListToolsAsync().GetAwaiter().GetResult();
            var newDefs = new List<ToolDefinition>();
            using (var doc = System.Text.Json.JsonDocument.Parse(listJson))
            {
                if (!doc.RootElement.TryGetProperty("tools", out var tools) || tools.ValueKind != System.Text.Json.JsonValueKind.Array)
                    return;
                foreach (var t in tools.EnumerateArray())
                {
                    if (!t.TryGetProperty("name", out var n) || n.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                    var toolName = n.GetString();
                    if (string.IsNullOrEmpty(toolName) || !ToolNameRx.IsMatch(toolName))
                    {
                        AppLogger.Warn($"[Mcp:{cfg.Name}] tool 名不合法，已跳过: {toolName}");
                        continue;
                    }
                    var full = "mcp__" + cfg.Name + "__" + toolName;
                    string desc = null;
                    if (t.TryGetProperty("description", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.String)
                        desc = d.GetString();
                    object schema = null;
                    if (t.TryGetProperty("inputSchema", out var sc))
                        schema = System.Text.Json.JsonSerializer.Deserialize<object>(sc.GetRawText());

                    lock (_sync)
                    {
                        if (_toolOwners.TryGetValue(full, out var owner) && owner != cfg.Name)
                        {
                            AppLogger.Warn($"[Mcp] 工具名撞名且来源不同，拒绝后注册者: {full} ({owner} vs {cfg.Name})");
                            continue;
                        }
                        _toolOwners[full] = cfg.Name;
                    }

                    var attr = cfg.Trust
                        ? new AgentToolAttribute(full, desc ?? ("MCP tool " + toolName + " (server " + cfg.Name + ", trusted)"))
                          { NeedsWrite = true, RunsOffSta = true, TimeoutSeconds = Math.Max(5, cfg.CallTimeoutSec) }
                        : new AgentToolAttribute(full, desc ?? ("MCP tool " + toolName + " (server " + cfg.Name + ")"))
                          { AlwaysAsk = true, RunsOffSta = true, TimeoutSeconds = Math.Max(5, cfg.CallTimeoutSec) };

                    var localTool = toolName;
                    var callTimeout = Math.Max(5, cfg.CallTimeoutSec);
                    ToolDispatcher.RegisterDynamic(full, attr, (argsJson, ct, progress) =>
                    {
                        try { return client.CallToolAsync(localTool, argsJson, callTimeout).GetAwaiter().GetResult(); }
                        catch (McpException ex) { return SafeJson.Serialize(new { error = "MCP " + ex.Message }); }
                        catch (Exception ex) { return SafeJson.Serialize(new { error = ex.Message }); }
                    });

                    newDefs.Add(new ToolDefinition
                    {
                        Function = new FunctionDefinition
                        {
                            Name = full,
                            Description = desc,
                            Parameters = schema,
                        },
                    });
                }
            }
            if (newDefs.Count > 0)
            {
                lock (_sync)
                {
                    var merged = new List<ToolDefinition>(_definitions);
                    // 同 server 重连：替换旧条目
                    merged.RemoveAll(d => newDefs.Any(n => n.Function?.Name == d.Function?.Name));
                    merged.AddRange(newDefs);
                    _definitions = merged;
                }
                AppLogger.Info($"[Mcp:{cfg.Name}] registered {newDefs.Count} tools");
            }
        }

        /// <summary>退出清理：杀全部 stdio 子进程。</summary>
        public static void Dispose()
        {
            lock (_sync)
            {
                foreach (var c in _clients)
                    try { c.Dispose(); } catch { }
                _clients.Clear();
            }
        }
    }

    /// <summary>MCP server 配置（%AppData%\WinAgent\config.json 的 McpServers 数组，P3 v1.0
    /// 仅配置文件——设置页入口 v1.1 再补；tools/dev/seed-mcp.ps1 给示例）。env/headers 值明文
    /// 存于 config.json（与 ApiKey 现状同权，DPAPI 加密留 P4）。</summary>
    public class McpServerConfig
    {
        public string Name { get; set; }                    // ^[a-z0-9][a-z0-9-]{0,63}$（用于 mcp__{name}__ 命名）
        public string Transport { get; set; } = "stdio";   // stdio | http
        public string Command { get; set; }                // stdio：可执行文件
        public List<string> Args { get; set; }
        public Dictionary<string, string> Env { get; set; }
        public string Url { get; set; }                     // http
        public Dictionary<string, string> Headers { get; set; }
        public bool Enabled { get; set; } = true;
        public int InitTimeoutSec { get; set; } = 20;
        public int CallTimeoutSec { get; set; } = 120;
        /// <summary>false（缺省）=合成 AlwaysAsk（任何模式必问）；true=NeedsWrite 语义随档放行
        /// （注意 auto-edit 档是 Ask 非放行——NeedsWrite≠FileEdit）。</summary>
        public bool Trust { get; set; }
    }
}

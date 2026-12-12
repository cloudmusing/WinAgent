namespace WinAgent.Core.Configuration
{
    /// <summary>
    /// 运行时配置读取面（工具层/权限评估/系统提示词消费）。
    /// 由 AgentConfig 实现；本宿主经 ToolExecutionContext.Initialize 注入。
    /// </summary>
    public interface IConfigProvider
    {
        bool EnableWriteOperations { get; }
        bool EnableDestructiveOperations { get; }
        /// <summary>三态权限规则表(allow/ask/deny),见 PermissionEvaluator。</summary>
        PermissionConfig Permissions { get; }
        int MaxPreviewRows { get; }
        int MaxReadRows { get; }
        int MaxReadColumns { get; }
        string LogLanguage { get; }
        bool SuppressEmoji { get; }
        string PrivacyLevel { get; }
        /// <summary>B3 分层暴露：all=全量常驻；core+search=核心集+tool_search 按需展开。</summary>
        string ToolExposureMode { get; }
        /// <summary>联网搜索（web_search/web_fetch 工具）总开关，默认 true（Bing 免费引擎）。</summary>
        bool WebSearchEnabled { get; }
        /// <summary>联网搜索后端：bing（免费默认）/ zhipu / tavily。</summary>
        /// <summary>联网搜索后端：auto（免 Key 多引擎池，默认）/ bing / zhipu / tavily / exa / parallel /
        /// firecrawl / tinyfish（自用）。空白/未知按 auto 归一（v3 前向默认）。</summary>
        string WebSearchProvider { get; }
        /// <summary>工具执行超时（秒）——web_search auto 链预算锚（链预算=min(27s,外层−3s)）。</summary>
        int ToolExecutionTimeoutSeconds { get; }
        /// <summary>联网搜索 API Key（仅 zhipu/tavily）。</summary>
        string WebSearchApiKey { get; }
        /// <summary>智谱搜索引擎 search_std/search_pro，其余后端忽略。</summary>
        string WebSearchEngine { get; }
        /// <summary>web_fetch 抓取模式：auto（默认，智能抓取）/ direct（仅本机直连）。消费端 NormalizeFetchMode 归一。</summary>
        string WebFetchMode { get; }
        /// <summary>智能抓取（auto 模式）API Key，可选（免 Key 20 次/分/IP）。</summary>
        string WebFetchApiKey { get; }
    }
}

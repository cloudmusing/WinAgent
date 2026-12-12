using System;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 工作台跨组件服务台（C3/C4）：插件 Initialize 探测到的 LLM 通道存这里，
    /// SqlPane/GhostAdvisor 消费（探测不到=-null=AI 建议入口隐藏，老宿主降级）。
    /// 可见性由 Initialize→Wait 的 happens-before 保证（PluginLoader 同步等 Initialize 完成）。
    /// </summary>
    public static class SqlWorkbench
    {
        private static volatile ILlmCompletionHost _llm;

        public static ILlmCompletionHost LlmChannel { get { return _llm; } }

        public static void SetLlmChannel(ILlmCompletionHost channel)
        {
            _llm = channel;
        }

        /// <summary>通道就绪（非空且宿主报告可用；只读判定，不触网络）。</summary>
        public static bool LlmReady
        {
            get
            {
                var c = _llm;
                if (c == null) return false;
                try { return c.IsCompletionAvailable; } catch { return false; }
            }
        }
    }
}

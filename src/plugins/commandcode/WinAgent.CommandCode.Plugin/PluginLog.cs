using System;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.CommandCode.Plugin
{
    /// <summary>
    /// 插件侧日志桥：AppLogger 全部改 host.Log（蓝图 §7 迁移项）。客户端大量 static 方法用日志，
    /// 而 IPluginHost 引用在实例化后才有——经 CommandCodePlugin.Host 静态桥转发；
    /// 宿主未注入（单测直连内部方法）时静默丢弃。
    /// </summary>
    internal static class PluginLog
    {
        public static void Debug(string message) => Write(PluginLogLevel.Debug, message);
        public static void Info(string message) => Write(PluginLogLevel.Info, message);
        public static void Warn(string message) => Write(PluginLogLevel.Warn, message);
        public static void Error(string message) => Write(PluginLogLevel.Error, message);

        private static void Write(PluginLogLevel level, string message)
        {
            try { CommandCodePlugin.Host?.Log(level, message); }
            catch { /* 日志桥绝不反噬调用链 */ }
        }
    }
}

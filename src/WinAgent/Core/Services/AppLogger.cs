using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace WinAgent.Core.Services
{
    public static class AppLogger
    {
        public static event Action<string> OnLog;

        private static string _logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "WinAgent", "logs", "app.log");

        /// <summary>当前日志文件路径（测试隔离断言用）。</summary>
        public static string LogPath => _logPath;

        /// <summary>
        /// 单测日志隔离（WS0-F 项，2026-09-14 落地）：测试程序集经 SetUpFixture 调用，
        /// 后续日志改写 app.tests.log。背景：AppLogger 静态写文件，NUnit agent 进程里的
        /// 单测日志直接进生产 app.log（1000ms 看门狗/localhost test-model/模拟 500 "boom"），
        /// 曾连续两轮误导生产诊断（误判宿主重启、误判子智能体断流重试）。仅影响当前进程，
        /// 生产进程运行不受影响；首条日志前调用最稳，已写过也可切换（不迁移旧内容）。
        /// </summary>
        public static void UseIsolatedTestLog()
        {
            var dir = Path.GetDirectoryName(_logPath);
            _logPath = Path.Combine(string.IsNullOrEmpty(dir) ? "." : dir, "app.tests.log");
        }

        /// <summary>
        /// 外部宿主（WinAgent 等独立 harness）把日志切到自定义文件：
        /// 首条日志前调用最稳（已写过的内容不迁移，轮转计数同步清零）。
        /// </summary>
        public static void UseCustomLogPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            _logPath = path;
            _bytesSinceCheck = 0;
        }

        // ── 日志轮转（P0 证据设施，plan-vbe7-crash-hardening.md）──
        // app.log 单文件无上限已实测涨到 27MB；P0 的崩溃时序日志上线后增速更快，
        // 证据设施会淹没自己。20MB×5 滚动：app.log → app.log.1 → … → app.log.5。
        // 检查点按"自上次检查以来累计写入字节 > 阈值/4"触发（FileInfo 有 syscall 开销不能每行查；
        // 字节数触发不依赖写次数对齐，任何写入序列都会命中检查点）。
        private static long _rotationMaxBytes = 20L * 1024 * 1024;
        private const int RotationKeepFiles = 5;
        private static long _bytesSinceCheck;
        private static int _rotating;

        /// <summary>单测钩子：临时调小轮转阈值（InternalsVisibleTo）。</summary>
        internal static long RotationMaxBytesForTest { set { _rotationMaxBytes = value; _bytesSinceCheck = 0; } }

        /// <summary>单测钩子：把日志切到临时路径（轮转测试需独立文件，勿动生产 app.tests.log）。</summary>
        internal static void SetLogPathForTest(string path) { _logPath = path; _bytesSinceCheck = 0; }

        public static void Info(string message, [CallerFilePath] string source = "")
        {
            Write("INFO", message, source);
        }

        /// <summary>细粒度诊断（观测点专用，2026-10-06 流式参数污染溯源）：与 Info 同通道同落盘，
        /// 语义上区分"例行运行信息"与"低频证据信号"，便于现场日志按级别采集过滤。</summary>
        public static void Debug(string message, [CallerFilePath] string source = "")
        {
            Write("DEBUG", message, source);
        }

        public static void Warn(string message, [CallerFilePath] string source = "")
        {
            Write("WARN", message, source);
        }

        public static void Error(string message, [CallerFilePath] string source = "")
        {
            Write("ERROR", message, source);
        }

        /// <summary>
        /// 记录完整异常（含 InnerException 链和堆栈），用于诊断类型初始化/程序集加载等深层错误。
        /// </summary>
        public static void Error(Exception ex, string context = null, [CallerFilePath] string source = "")
        {
            Write("ERROR", FormatException(ex, context), source);
        }

        private static string FormatException(Exception ex, string context)
        {
            if (ex == null) return context ?? "(null exception)";
            var sb = new System.Text.StringBuilder();
            if (!string.IsNullOrEmpty(context))
                sb.Append(context).Append(": ");
            sb.Append(ex.GetType().FullName).Append(": ").Append(ex.Message);
            // 展开 InnerException 链（TypeInitializationException 的真因往往在里层）
            var inner = ex.InnerException;
            int depth = 0;
            while (inner != null && depth < 5)
            {
                depth++;
                sb.Append(" | Inner#").Append(depth).Append(": ")
                  .Append(inner.GetType().FullName).Append(": ").Append(inner.Message);
                inner = inner.InnerException;
            }
            if (!string.IsNullOrEmpty(ex.StackTrace))
                sb.Append(Environment.NewLine).Append(ex.StackTrace);
            return sb.ToString();
        }

        private static void Write(string level, string message, string source)
        {
            var shortSource = Path.GetFileNameWithoutExtension(source);
            // WS5 凭据脱敏：在 OnLog 订阅者（UI 日志面板）与文件写入两个漏点之前统一过滤，
            // 连接串密码落盘/上屏均为 ***。
            message = CredentialRedactor.Redact(message);
            string line = $"{DateTime.Now:HH:mm:ss} [{level}] {message}";
            // P2-14:OnLog 订阅者(UI 日志面板等)可能抛异常,单独 try/catch 包裹,
            // 否则会中断后续 File.AppendAllText,导致日志文件漏写。
            try { OnLog?.Invoke(line); }
            catch { }
            try
            {
                var dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                // 字节数触发的轮转检查：累计写入超过阈值/4 时查一次实际文件大小
                // （估算含编码误差，检查点提前无碍——真实判定以 FileInfo.Length 为准）。
                int lineBytes = System.Text.Encoding.UTF8.GetByteCount(line) + 2; // +CRLF
                if (System.Threading.Interlocked.Add(ref _bytesSinceCheck, lineBytes) > _rotationMaxBytes / 4)
                {
                    System.Threading.Interlocked.Exchange(ref _bytesSinceCheck, 0);
                    MaybeRotate();
                }
                File.AppendAllText(_logPath, line + Environment.NewLine, System.Text.Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>超过上限时滚动归档。CompareExchange 防并发双滚动；全程吞异常（日志永不抛）。</summary>
        private static void MaybeRotate()
        {
            if (System.Threading.Interlocked.CompareExchange(ref _rotating, 1, 0) != 0) return;
            try
            {
                var fi = new FileInfo(_logPath);
                if (!fi.Exists || fi.Length < _rotationMaxBytes) return;
                // app.log.4 → app.log.5 … app.log → app.log.1，最旧的随链尾消失
                for (int i = RotationKeepFiles - 1; i >= 1; i--)
                {
                    var src = _logPath + "." + i;
                    var dst = _logPath + "." + (i + 1);
                    try
                    {
                        if (File.Exists(dst)) File.Delete(dst);
                        if (File.Exists(src)) File.Move(src, dst);
                    }
                    catch { }
                }
                try
                {
                    var first = _logPath + ".1";
                    if (File.Exists(first)) File.Delete(first);
                    File.Move(_logPath, first);
                }
                catch { }
            }
            catch { }
            finally { System.Threading.Interlocked.Exchange(ref _rotating, 0); }
        }

        public static string T(string en, string zh)
        {
            var config = Agent.ToolExecutionContext.Config;
            return config?.LogLanguage == "zh" ? zh : en;
        }
    }
}

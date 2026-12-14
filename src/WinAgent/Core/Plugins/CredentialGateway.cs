using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WinAgent.Core.Services;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Core.Plugins
{
    /// <summary>
    /// 凭据网关（蓝图 §5.4 + Phase 2 §3 加固）：插件经 IPluginHost 拿到的宿主服务就是这个包装。
    /// ReadCredentialFile 只放行 manifest.CredentialFiles 声明过的 ~/ 相对路径的文本读取，
    /// 未声明一律 SecurityException——插件拿不到声明之外的任何文件。
    /// 契约 v1.4（2026-10-23）：增实现 ILlmCompletionHost（单趟 LLM 补全通道，SQL 编辑器 AI
    /// 建议）——委托 LlmCompletionService（无状态，并发安全）；服务未注入（null）恒 false/null。
    ///
    /// Phase 2 §3.2 读取语义：
    /// - 未声明 → SecurityException + 计一次故障（经 Guarded 计数）+ 审计 denied
    /// - 不存在 → null（不抛——不给探测信道；契约注释"可能返回 null"）
    /// - 超限（默认 64KB）→ CredentialFileTooLargeException + 审计 too-large
    ///   （截断返回半截 JSON 会让插件拿到坏凭据难排查，显式异常插件可捕获给用户明确报错）
    /// - FileShare.Read|ReadWrite 打开（与写方共存）+ 上限流式读（防 TOCTOU）
    /// - 审计不记内容：[plugin:{id}] credential-read {path} ok|denied|missing|too-large (+ 符号链接真实目标)
    ///
    /// 注意（如实披露，Phase 2 §2.5）：netfx 无代码沙箱，本网关是约定层防护。
    /// </summary>
    public sealed class CredentialGateway : IPluginHost, ILlmCompletionHost
    {
        private readonly string _id;
        private readonly HashSet<string> _declared;
        private readonly string _dataDir;
        private readonly Version _hostVersion;
        private readonly string _profileRoot;
        private readonly LlmCompletionService _llm;

        public CredentialGateway(string pluginId, PluginManifest manifest, string dataDirectory, Version hostVersion,
            LlmCompletionService llm = null)
        {
            _id = pluginId;
            _declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in manifest?.CredentialFiles ?? new List<string>())
            {
                var norm = PluginJson.NormalizeDeclaredPath(p);
                if (norm != null) _declared.Add(norm);
            }
            _dataDir = dataDirectory;
            _hostVersion = hostVersion;
            _llm = llm;
            _profileRoot = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        // ── ILlmCompletionHost（v1.4）：纯委托，无状态——Initialize 期调用也只碰服务内存判定 ──

        public bool IsCompletionAvailable { get { return _llm != null && _llm.IsAvailable; } }

        public Task<LlmCompletionResult> CompleteAsync(LlmCompletionRequest request, CancellationToken ct)
        {
            if (_llm == null) return Task.FromResult<LlmCompletionResult>(null);
            return _llm.CompleteAsync(_id, request, ct);
        }

        public System.Collections.Generic.List<LlmModelInfo> ListModels()
        {
            if (_llm == null) return new System.Collections.Generic.List<LlmModelInfo>();
            return _llm.ListModels();
        }

        /// <summary>插件数据目录（安装包内 data/ 的绝对路径），宿主保证存在（激活前 CreateDirectory）。</summary>
        public string DataDirectory => _dataDir;

        public string ReadCredentialFile(string declaredRelativePath)
        {
            var norm = PluginJson.NormalizeDeclaredPath(declaredRelativePath);
            if (norm == null || !_declared.Contains(norm))
            {
                Audit("denied", declaredRelativePath, null);
                throw new SecurityException("未声明的凭据路径: " + declaredRelativePath);
            }

            // ~/ → 用户目录展开；GetFullPath 后必须仍落在用户目录内（双保险，防任何残留逃逸）
            var abs = Path.GetFullPath(Path.Combine(_profileRoot, norm.Substring(2)));
            if (!abs.StartsWith(_profileRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                Audit("denied", declaredRelativePath, null);
                throw new SecurityException("凭据路径越界: " + declaredRelativePath);
            }

            if (!File.Exists(abs))
            {
                Audit("missing", norm, null);
                return null; // 契约：可能返回 null（不给探测信道）
            }

            var maxBytes = PluginGuard.CredentialFileMaxBytes;
            string content;
            try
            {
                // FileShare.Read|ReadWrite：与写方共存；上限流式读防 TOCTOU（文件在读期间被换大）
                using (var fs = new FileStream(abs, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.ReadWrite))
                {
                    if (fs.Length > maxBytes)
                    {
                        Audit("too-large", norm, null);
                        throw new CredentialFileTooLargeException(_id, abs, fs.Length);
                    }
                    using (var reader = new StreamReader(fs, Encoding.UTF8))
                        content = reader.ReadToEnd();
                }
            }
            catch (CredentialFileTooLargeException) { throw; }
            catch (IOException ex)
            {
                // 就地写/被占用：与"文件不存在"同语义（Phase 3 §2.3 读侧容错口径在凭据侧的对应物）
                Audit("missing", norm, "io: " + ex.Message);
                return null;
            }

            Audit("ok", norm, abs);
            return content;
        }

        public void Log(PluginLogLevel level, string message)
        {
            var line = "[plugin:" + _id + "] " + message;
            switch (level)
            {
                case PluginLogLevel.Debug: AppLogger.Debug(line); break;
                case PluginLogLevel.Info: AppLogger.Info(line); break;
                case PluginLogLevel.Warn: AppLogger.Warn(line); break;
                case PluginLogLevel.Error: AppLogger.Error(line); break;
            }
        }

        public Version HostVersion => _hostVersion;

        // ── 审计（不记内容；Phase 2 §3.3）──

        private void Audit(string outcome, string path, string absPath)
        {
            var realTarget = TryResolveLinkTarget(absPath); // symlink/junction：记录真实目标（事后取证不失真）
            var suffix = realTarget != null ? " -> " + realTarget : "";
            AppLogger.Info($"[plugin:{_id}] credential-read {path} {outcome}{suffix}");
        }

        /// <summary>符号链接/junction 真实目标解析（netfx 无 LinkTarget API，走 GetFinalPathNameByHandle；
        /// 尽力而为：非链接或失败返回 null）。</summary>
        private static string TryResolveLinkTarget(string absPath)
        {
            if (string.IsNullOrEmpty(absPath)) return null;
            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = CreateFileW(absPath, GenericRead, FileShareRead, IntPtr.Zero, OpenExisting,
                    FileFlagBackupSemantics, IntPtr.Zero);
                if (handle == InvalidHandleValue) return null;
                var sb = new StringBuilder(1024);
                var len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                if (len <= 0 || len >= sb.Capacity) return null;
                var final = sb.ToString();
                // \\?\C:\... 前缀剥掉（审计可读性）
                if (final.StartsWith(@"\\?\", StringComparison.Ordinal)) final = final.Substring(4);
                var full = Path.GetFullPath(absPath);
                return string.Equals(final, full, StringComparison.OrdinalIgnoreCase) ? null : final;
            }
            catch { return null; }
            finally
            {
                if (handle != IntPtr.Zero && handle != InvalidHandleValue) CloseHandle(handle);
            }
        }

        private const uint GenericRead = 0x80000000;
        private const uint FileShareRead = 0x00000001;
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandleW(IntPtr hFile, StringBuilder lpszFilePath,
            uint cchFilePath, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}

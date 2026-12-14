using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;

namespace WinAgent
{
    /// <summary>
    /// 纯代码 agent 的文件/命令工具集（Claude Code 风格，闭集，无 tool_search）。
    /// 路径规则：相对路径一律相对 WorkingRoot（启动时由 HarnessConfig 注入）。
    /// 编码：读取自动探测（BOM → UTF-8 严格 → 系统 ANSI）；写出默认 UTF-8（带 BOM 探测保持原样）。
    /// </summary>
    public static class CodeTools
    {
        public static string WorkingRoot { get; set; } = Environment.CurrentDirectory;

        /// <summary>路径解析/围栏实际使用的根（2026-10-05 多会话并发 A 阶段）：优先当前轮经
        /// AsyncLocal 注入的 SessionWorkingRoot（跨项目并发时每轮钉死自己的根，切项目不影响在跑轮），
        /// 无轮上下文（本地功能/UI 直调/dev 驱动）回退静态 WorkingRoot（SetActiveProject 维护）。</summary>
        public static string EffectiveRoot => Core.Agent.ToolExecutionContext.SessionWorkingRoot ?? WorkingRoot;

        /// <summary>应用数据根（%AppData%\WinAgent）：config.json/conversations.db/checkpoints 所在地，
        /// 对模型工具禁读禁写（围栏禁区，Program.InitCommon 注入；null=未注入，仅做 WorkingRoot 检查）。</summary>
        public static string DataRoot { get; set; }

        /// <summary>只读命令清单（run_command 描述与系统提示词权限句共用同源——OS 维护一期方案 §4.3
        /// 三处同步，防清单漂移）。与 ReadonlyPolicy 白名单口径一致，扩白名单必同步此常量。</summary>
        public const string ReadonlyCommandList =
            "dir, type, findstr, where, tasklist, netstat, git status/log/diff, wmic <alias> get, reg query, " +
            "driverquery, schtasks /query, wevtutil qe <log>, bcdedit /enum, chkdsk <drive>: (scan-only), " +
            "sfc /verifyonly, dism /online /get-* and /analyzecomponentstore, powercfg /query|/list|/a, " +
            "route print, net start (bare list), getmac, arp -a";

        /// <summary>run_command 描述里的 os_* 建议句（2026-11-06 系统维护插件化抽 const）：停用
        /// 「系统维护」内置组时由 HarnessToolSet.Build 从描述中整句剔除（替换不到不报错——防描述
        /// 措辞演进后静默漂移，此处保持单一事实源）。启用态描述含此句，逐字保留。</summary>
        public const string OsToolsHintSentence =
            "For OS state prefer the structured os_* tools (os_sysinfo/os_services/os_eventlog/…) over parsing command output. ";

        private const int MaxFileBytes = 10 * 1024 * 1024;       // 单文件读取上限 10MB
        // "packages" 不在此列（R1）：无条件剪枝曾把 pnpm monorepo 源码根整棵剪掉，
        // 改由 ShouldSkipDir → LooksLikeNuGetPackagesDir 布局探测决定。
        private static readonly string[] SkipDirs = { ".git", "node_modules", "bin", "obj", ".vs", "TestResults" };

        // ── 路径与编码基建 ──────────────────────────────────────────────

        private static string ResolvePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) path = ".";
            var full = Path.IsPathRooted(path)
                ? Path.GetFullPath(path)
                : Path.GetFullPath(Path.Combine(EffectiveRoot, path));
            return full;
        }

        // ── 写路径围栏（P0，评审 B）：fs 四写工具的目标必须位于 WorkingRoot 之内、
        //    且不得落入 DataRoot 禁区。比较前对最深已存在祖先做 GetFinalPathNameByHandle
        //    规范化——消解 8.3 短名（WINAGE~1）与 junction（Application Data → Roaming）
        //    两条静默绕过链。规范化失败保守拒绝。──

        // EffectiveRoot 会随项目切换/轮注入变化，不做规范化缓存——每次围栏
        // 检查实时规范化（一次 CreateFile 系统调用，写操作非热点路径）。
        private static string NormalizeExisting(string path)
        {
            try
            {
                var cur = Path.GetFullPath(path).TrimEnd('\\');
                var tail = "";
                while (!Directory.Exists(cur) && !File.Exists(cur))
                {
                    var i = cur.LastIndexOf('\\');
                    if (i <= 3) return null;   // 已到盘根仍不存在
                    tail = cur.Substring(i) + tail;
                    cur = cur.Substring(0, i);
                }
                using (var h = NativeMethods.CreateFileW(cur, 0, FileShare.ReadWrite, IntPtr.Zero,
                    NativeMethods.OPEN_EXISTING, NativeMethods.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    var sb = new System.Text.StringBuilder(1024);
                    int len = NativeMethods.GetFinalPathNameByHandleW(h, sb, sb.Capacity, 0);
                    if (len <= 0) return null;
                    if (len > sb.Capacity)
                    {
                        sb.Capacity = len;
                        len = NativeMethods.GetFinalPathNameByHandleW(h, sb, sb.Capacity, 0);
                        if (len <= 0) return null;
                    }
                    var final = sb.ToString();
                    if (final.StartsWith(@"\\?\")) final = final.Substring(4);
                    return final + tail;
                }
            }
            catch { return null; }
        }

        private static bool IsInside(string target, string root)
        {
            var t = target.TrimEnd('\\');
            var r = root.TrimEnd('\\');
            return string.Equals(t, r, StringComparison.OrdinalIgnoreCase)
                || t.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>写围栏：返回 null=放行；非 null=拒绝原因（结构化 error 文案）。</summary>
        private static string GuardWritable(string full)
        {
            var root = NormalizeExisting(EffectiveRoot);
            if (root == null) return "unable to verify the working directory (path normalization failed): " + EffectiveRoot;
            var target = NormalizeExisting(full);
            if (target == null) return "unable to verify the target path (path normalization failed): " + full;
            if (!IsInside(target, root))
                return "path is outside the working directory (file tools are restricted to it): " + full +
                       "\nWorking directory: " + root;
            if (DataRoot != null)
            {
                var dr = NormalizeExisting(DataRoot);
                if (dr != null && IsInside(target, dr))
                    // 不回显路径（app-data 路径含产品目录名，模型侧只需知道被拦）
                    return "path is inside the protected app-data directory (config/database/checkpoints — read and write are blocked)";
            }
            return null;
        }

        /// <summary>读围栏（评审 B M2）：读工具对 DataRoot 子树一律拒绝
        /// （config.json 明文 ApiKey / conversations.db / checkpoints 不对模型开放；
        /// read-only 档下与 run_command 的 evaluator-Deny 合成密钥不可达）。</summary>
        private static string GuardReadable(string full)
        {
            if (DataRoot == null) return null;
            var dr = NormalizeExisting(DataRoot);
            if (dr == null) return null;   // 禁区无法验证：读侧放行（写侧已保守拒绝）
            var target = NormalizeExisting(full);
            if (target == null) return null;
            if (IsInside(target, dr))
                // 不回显路径（app-data 路径含产品目录名，模型侧只需知道被拦）
                return "path is inside the protected app-data directory (config/database/checkpoints — read and write are blocked)";
            return null;
        }

        private static class NativeMethods
        {
            public const int OPEN_EXISTING = 3;
            public const int FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

            [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
            public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
                string lpFileName, int dwDesiredAccess, FileShare dwShareMode, IntPtr lpSecurityAttributes,
                int dwCreationDisposition, int dwFlagsAndAttributes, IntPtr hTemplateFile);

            [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
            public static extern int GetFinalPathNameByHandleW(
                Microsoft.Win32.SafeHandles.SafeFileHandle hFile, System.Text.StringBuilder lpszFilePath, int cchFilePath, int dwFlags);
        }

        private static string Err(string msg) => SafeJson.Serialize(new { error = msg });
        private static string Err(string msg, string hint) => SafeJson.Serialize(new { error = msg, hint });

        /// <summary>读文本：BOM 优先；无 BOM 时先按 UTF-8 严格解码，失败回落系统 ANSI（中文 Windows=GBK）。
        /// 公开给提示词侧复用（AGENTS.md 等指令文件同样需要编码探测）。</summary>
        public static string ReadTextSmart(string full, out Encoding encoding)
        {
            var bytes = File.ReadAllBytes(full);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = new UTF8Encoding(true);
                return encoding.GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = Encoding.Unicode;
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            try
            {
                var strict = new UTF8Encoding(false, true);
                var s = strict.GetString(bytes);
                encoding = new UTF8Encoding(false);
                return s;
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.Default;
                return encoding.GetString(bytes);
            }
        }

        // ── 读 ─────────────────────────────────────────────────────────

        [AgentTool("read",
            "Read a text file. Returns raw content (no line-number prefixes) plus startLine/endLine/totalLines for paging. " +
            "Encoding auto-detected (BOM/UTF-8/ANSI). Use offset+limit to page through large files. " +
            "Set lineNumbers=true to prefix each returned line with its 1-based line number (cat -n style) — " +
            "use that to map compiler/SQL error line numbers to source lines. Never copy numbered lines into edit old_string.",
            NeedsWrite = false, RunsOffSta = true)]
        public static string ReadFile(
            [AgentParam(Description = "File path (relative paths resolve against the working directory)", Required = true)] string file_path,
            [AgentParam(Description = "1-based first line to read (default 1)")] int offset = 1,
            [AgentParam(Description = "Max lines to return (default 1500, cap 5000)")] int limit = 1500,
            [AgentParam(Description = "Prefix each returned line with its line number (cat -n style), for mapping error line numbers")] bool lineNumbers = false)
        {
            try
            {
                var full = ResolvePath(file_path);
                var blocked = GuardReadable(full);
                if (blocked != null) return Err(blocked);
                if (!File.Exists(full)) return Err($"File not found: {full}");
                var fi = new FileInfo(full);
                if (fi.Length > MaxFileBytes) return Err($"File too large ({fi.Length / 1024 / 1024} MB > 10 MB limit): {full}");

                string text = ReadTextSmart(full, out _);
                var lines = text.Split('\n');
                int start = Math.Max(1, offset);
                int count = Math.Min(Math.Max(1, Math.Min(limit, 5000)), lines.Length - (start - 1));
                if (count <= 0) return Err($"offset {start} beyond end of file (total {lines.Length} lines)");
                var sliceLines = lines.Skip(start - 1).Take(count).ToArray();
                string slice;
                if (lineNumbers)
                {
                    // 行号前缀右对齐按 totalLines 位数定宽（cat -n 风格），Tab 分隔便于肉眼对位
                    int width = Math.Max(2, lines.Length.ToString().Length);
                    slice = string.Join("\n", sliceLines.Select((l, i) => (start + i).ToString().PadLeft(width) + "\t" + l));
                }
                else
                {
                    slice = string.Join("\n", sliceLines);
                }
                return SafeJson.Serialize(new
                {
                    path = full,
                    startLine = start,
                    endLine = start + count - 1,
                    totalLines = lines.Length,
                    content = slice
                });
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        [AgentTool("ls",
            "List directory entries (dirs first, then files, name-sorted) with type/size/lastWriteTime. " +
            "Non-recursive; use glob for recursive search.",
            NeedsWrite = false, RunsOffSta = true)]
        public static string ListDir(
            [AgentParam(Description = "Directory path (default = working directory)")] string path = ".",
            [AgentParam(Description = "Max entries (default 400; 0 = unlimited)")] int maxEntries = 400)
        {
            try
            {
                var full = ResolvePath(path);
                var blocked = GuardReadable(full);
                if (blocked != null) return Err(blocked);
                if (!Directory.Exists(full)) return Err($"Directory not found: {full}");
                var dirs = Directory.GetDirectories(full)
                    .Select(d => new { name = Path.GetFileName(d), type = "dir", bytes = (long?)null, lastWrite = Directory.GetLastWriteTime(d).ToString("yyyy-MM-dd HH:mm") })
                    .OrderBy(x => x.name, StringComparer.OrdinalIgnoreCase);
                var files = Directory.GetFiles(full)
                    .Select(f => new { name = Path.GetFileName(f), type = "file", bytes = (long?)new FileInfo(f).Length, lastWrite = File.GetLastWriteTime(f).ToString("yyyy-MM-dd HH:mm") })
                    .OrderBy(x => x.name, StringComparer.OrdinalIgnoreCase);
                var all = dirs.Concat(files).Take(maxEntries <= 0 ? int.MaxValue : Math.Max(1, maxEntries)).ToList();
                return SafeJson.Serialize(new { path = full, entries = all, total = dirs.Count() + files.Count(), truncated = dirs.Count() + files.Count() > all.Count });
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        // ── 写 ─────────────────────────────────────────────────────────

        [AgentTool("write",
            "Create or overwrite a text file with full content. Parent directories are created automatically. " +
            "Prefer edit for targeted changes; use this only for new files or full rewrites. " +
            "Existing files keep their original encoding (BOM preserved); new files are UTF-8 WITHOUT BOM " +
            "(BOM breaks .cmd first lines and Python re-reads — pass encoding=utf-8-bom only when a BOM is explicitly required).",
            NeedsWrite = true, FileEdit = true, RunsOffSta = true)]
        public static string WriteFile(
            [AgentParam(Description = "File path", Required = true)] string file_path,
            [AgentParam(Description = "Full file content", Required = true)] string content,
            [AgentParam(Description = "Encoding for new files: utf-8 (default, no BOM) | utf-8-bom | ansi")] string encoding = "utf-8")
        {
            try
            {
                var full = ResolvePath(file_path);
                var blocked = GuardWritable(full);
                if (blocked != null) return Err(blocked);
                var dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                Encoding enc;
                var existed = File.Exists(full);
                if (existed)
                {
                    // 保序：先按原编码读一遍（探测），再按同编码写回；覆盖前拍轮前快照
                    ReadTextSmart(full, out enc);
                    try { CheckpointStore.SnapshotFile(full); } catch { }
                }
                else
                {
                    if ("ansi".Equals(encoding, StringComparison.OrdinalIgnoreCase)) enc = Encoding.Default;
                    else if ("utf-8-bom".Equals(encoding, StringComparison.OrdinalIgnoreCase)
                          || "utf8bom".Equals(encoding, StringComparison.OrdinalIgnoreCase)) enc = new UTF8Encoding(true);
                    else enc = new UTF8Encoding(false);   // 2026-10-28：新文件默认无 BOM（BOM 吃 .cmd 首行/混入拼接内容）
                }
                File.WriteAllText(full, content ?? "", enc);
                if (!existed) { try { CheckpointStore.NoteCreated(full); } catch { } }
                return SafeJson.Serialize(new { path = full, bytesWritten = enc.GetByteCount(content ?? "") });
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        [AgentTool("edit",
            "Edit a file by exact string replacement (str_replace style). oldString must match the file content " +
            "character-for-character INCLUDING indentation and whitespace. Fails if not found, or if found " +
            "multiple times unless replaceAll=true. Line numbers are not affected semantics.",
            NeedsWrite = true, FileEdit = true, RunsOffSta = true)]
        public static string EditFile(
            [AgentParam(Description = "File path", Required = true)] string file_path,
            [AgentParam(Description = "Exact text to replace (must be unique unless replace_all)", Required = true)] string old_string,
            [AgentParam(Description = "Replacement text", Required = true)] string new_string,
            [AgentParam(Description = "Replace every occurrence (default false)")] bool replace_all = false)
        {
            try
            {
                var full = ResolvePath(file_path);
                var blocked = GuardWritable(full);
                if (blocked != null) return Err(blocked);
                if (!File.Exists(full)) return Err($"File not found: {full}");
                if (string.IsNullOrEmpty(old_string)) return Err("old_string must not be empty");
                if (old_string == new_string) return Err("old_string and new_string are identical");

                try { CheckpointStore.SnapshotFile(full); } catch { }
                var text = ReadTextSmart(full, out var enc);
                int count = CountOccurrences(text, old_string);
                if (count == 0)
                    return Err("oldString not found. Re-read the file (read) and copy the exact text including indentation.");
                if (count > 1 && !replace_all)
                    return Err($"old_string found {count} times. Include more surrounding context to make it unique, or set replace_all=true.");

                var updated = replace_all ? text.Replace(old_string, new_string) : ReplaceFirst(text, old_string, new_string);
                File.WriteAllText(full, updated, enc);
                return SafeJson.Serialize(new { path = full, replaced = replace_all ? count : 1 });
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        [AgentTool("mkdir", "Create a directory (including parents). No-op if it already exists.", NeedsWrite = true, FileEdit = true, RunsOffSta = true)]
        public static string Mkdir(
            [AgentParam(Description = "Directory path", Required = true)] string path)
        {
            try
            {
                var full = ResolvePath(path);
                var blocked = GuardWritable(full);
                if (blocked != null) return Err(blocked);
                Directory.CreateDirectory(full);
                return SafeJson.Serialize(new { path = full, created = true });
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        [AgentTool("delete",
            "Delete a file or a directory (RECURSIVELY, unrecoverable). Destructive — requires user confirmation. " +
            "Refuses to delete the working directory root or a drive root.",
            NeedsWrite = true, Destructive = true, AlwaysAsk = true, RunsOffSta = true)]   // AlwaysAsk：全自动模式也必问（GUI 语境；headless --mode auto 下按 FULL ACCESS 语义放行）
        public static string Delete(
            [AgentParam(Description = "Path to delete", Required = true)] string path)
        {
            try
            {
                var full = ResolvePath(path);
                var blocked = GuardWritable(full);
                if (blocked != null) return Err(blocked);
                var root = Path.GetFullPath(EffectiveRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if (string.Equals(full.TrimEnd('\\', '/'), Path.GetPathRoot(full)?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(full.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    return Err("Refusing to delete a drive root or the working directory itself.");

                if (File.Exists(full))
                {
                    try { CheckpointStore.SnapshotFile(full); } catch { }
                    File.Delete(full);
                    return SafeJson.Serialize(new { deleted = full, kind = "file" });
                }
                if (Directory.Exists(full))
                {
                    // 目录删除：逐文件拍轮前快照（封顶由 CheckpointStore.MaxFilesPerTurn 控制；
                    // 跳过 reparse point 防 junction 环）
                    try { SnapshotDirRecursive(full); } catch { }
                    Directory.Delete(full, true);
                    return SafeJson.Serialize(new { deleted = full, kind = "dir" });
                }
                return Err($"Path not found: {full}");
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        private static void SnapshotDirRecursive(string dir)
        {
            foreach (var f in Directory.EnumerateFiles(dir))
                CheckpointStore.SnapshotFile(f);
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                var attr = File.GetAttributes(d);
                if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                SnapshotDirRecursive(d);
            }
        }

        // ── 搜索 ───────────────────────────────────────────────────────

        [AgentTool("glob",
            "Find files/dirs by glob pattern, recursively. Pattern segments: ** = any depth, * = within one level, ? = single char. " +
            "** must be a whole segment (use '**/*.cs', not '**.cs'); 'a/**' matches entries under a, not a itself. " +
            "Common VCS/build dirs (.git, node_modules, bin, obj, .vs) are skipped; a 'packages' dir is skipped only when it looks like a NuGet cache layout.",
            NeedsWrite = false, RunsOffSta = true, TimeoutSeconds = 120)]
        public static string Glob(
            [AgentParam(Description = "Glob pattern, e.g. 'src/**/*.cs' or '*.json' (** must be a whole segment)", Required = true)] string pattern,
            [AgentParam(Description = "Root directory (default = working directory)")] string path = null,
            [AgentParam(Description = "Max results (default 200; 0 = unlimited)")] int maxResults = 200)
        {
            try
            {
                var root = ResolvePath(string.IsNullOrEmpty(path) ? "." : path);
                var blocked = GuardReadable(root);
                if (blocked != null) return Err(blocked);
                if (!Directory.Exists(root)) return Err($"Directory not found: {root}");

                var matcher = GlobMatcher(pattern);
                // 0=不限(grep head_limit 同语义);负数视作 1(C-M3:0/负数不得产生无标志的 0 结果假象)。
                // 上界粗截 ×2:多收一倍命中才能让 truncated 标志真实(命中超 cap 即可判定截断)。
                int cap = maxResults <= 0 ? int.MaxValue : Math.Max(1, maxResults);
                int hardStop = cap == int.MaxValue ? int.MaxValue : Math.Min(int.MaxValue / 2, cap) * 2;
                var hits = new List<string>();
                var stats = new WalkStats();
                Walk(root, "", fullRel =>
                {
                    if (matcher.IsMatch(fullRel))
                    {
                        hits.Add(Path.Combine(root, fullRel));
                        return hits.Count >= hardStop; // 返回 true=停止
                    }
                    return hits.Count >= hardStop;
                }, includeDirs: true, stats);

                var result = hits.Take(cap).ToList();
                // R3 hint：段内混合 **（如 **.cs）按普通段不递归——附顶层字段引导改写
                //（与结果数解耦，审核 C-M6；顶层字段防截断管道退化 head-cut，审核 R-M1）
                string hint = HasEmbeddedDoubleStar(pattern)
                    ? "pattern 中的 ** 需独立成段(用 '**/*.cs' 而非 '**.cs');或改用 grep 的 glob 过滤" : null;
                // R2 可观测性：取消不再静默（incomplete 仅对 cancelled，枚举错误为咨询性计数，
                // 恒输出——盘根必撞 System Volume Information 类必错目录，>0 即置位会报警疲劳，审核 C-Q1）
                bool incomplete = stats.Cancelled;
                return SafeJson.Serialize(new
                {
                    root,
                    pattern,
                    matches = result,
                    count = result.Count,
                    truncated = hits.Count > result.Count,
                    hint,
                    incomplete,
                    incompleteReason = incomplete ? "cancelled" : null,
                    note = incomplete ? "结果不完整(扫描被取消),勿据此下'不存在'结论" : null,
                    enumErrorDirs = stats.EnumErrorDirs,
                });
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        [AgentTool("grep",
            "Search file contents with a regular expression (ripgrep-style). pattern is ALWAYS a regex — escape metacharacters to search literally. " +
            "output_mode: 'files_with_matches' (default, file paths only) | 'content' (matching lines with line numbers) | 'count' (per-file match counts — for statistics, e.g. pattern \"$\" with count mode counts lines per file). " +
            "glob filter supports {a,b} brace alternation, e.g. '**/*.{cs,xaml}'; binary and oversized files are skipped. " +
            "head_limit caps returned entries (default 250, 0 = unlimited — use sparingly). Read full context with read.",
            NeedsWrite = false, RunsOffSta = true, TimeoutSeconds = 120)]
        public static string Grep(
            [AgentParam(Description = "Regular expression pattern (always regex; escape metacharacters like \\( to search them literally)", Required = true)] string pattern,
            [AgentParam(Description = "Root directory (default = working directory)")] string path = null,
            [AgentParam(Description = "Glob filter on relative path, e.g. '**/*.{cs,xaml}' (default all files)", Required = false)] string glob = null,
            [AgentParam(Description = "files_with_matches (default) | content | count")] string output_mode = "files_with_matches",
            [AgentParam(Description = "Limit returned entries (default 250; 0 = unlimited, use sparingly — large result sets waste context)")] int head_limit = 250,
            [AgentParam(Description = "Case-insensitive search (rg -i); default is case-sensitive like ripgrep")] bool ignoreCase = false)
        {
            try
            {
                if (string.IsNullOrEmpty(pattern)) return Err("pattern is required");
                var mode = output_mode ?? "files_with_matches";
                if (mode != "files_with_matches" && mode != "content" && mode != "count")
                    return Err("invalid output_mode", "valid: files_with_matches (default), content, count");
                var root = ResolvePath(string.IsNullOrEmpty(path) ? "." : path);
                var blocked = GuardReadable(root);
                if (blocked != null) return Err(blocked);
                if (!Directory.Exists(root)) return Err($"Directory not found: {root}");

                var filter = string.IsNullOrEmpty(glob) ? null : GlobMatcher(glob);
                // 命名对齐(ZCode/ripgrep 语义):pattern 恒为正则、默认大小写敏感;无效正则
                // 直接报错并引导转义(旧字面量默认+忽略大小写语义退役)。
                Regex rx;
                try
                {
                    rx = new Regex(pattern, RegexOptions.Compiled |
                        (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), TimeSpan.FromSeconds(3));
                }
                catch (ArgumentException ex)
                {
                    return Err("invalid regex: " + ex.Message,
                        "pattern is always a regex — escape metacharacters to search them literally (e.g. \\( for a literal parenthesis)");
                }

                // C-M3:head_limit 钳制(0=不限;负数视作 1,防 0 扫描无标志假象)
                int take = head_limit <= 0 ? int.MaxValue : Math.Max(1, head_limit);
                var stats = new WalkStats();
                var matches = new List<object>();      // content: {file,line,text}
                var filenames = new List<string>();   // files_with_matches
                var counts = new List<object>();      // count: {file,count}
                int scanned = 0, truncatedEntries = 0, totalMatches = 0;
                Walk(root, "", rel =>
                {
                    var full = Path.Combine(root, rel);
                    if (filter != null && !filter.IsMatch(rel)) return false;
                    var fi = new FileInfo(full);
                    if (fi.Length > 2 * 1024 * 1024) { stats.OversizedSkipped++; return false; } // 单文件 >2MB 跳过
                    scanned++;
                    string text;
                    try { text = ReadTextSmart(full, out _); }
                    catch { stats.ReadErrors++; return false; }
                    if (text.IndexOf('\0') >= 0) { stats.BinarySkipped++; return false; } // 二进制跳过
                    var lines = text.Split('\n');
                    int fileHits = 0;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (!rx.IsMatch(lines[i])) continue;
                        fileHits++;
                        totalMatches++;
                        if (mode == "content" && matches.Count < take)
                        {
                            var t = lines[i].Trim();
                            if (t.Length > 240) t = t.Substring(0, 240) + "…";
                            matches.Add(new { file = rel, line = i + 1, text = t });
                        }
                        else if (mode == "content") truncatedEntries++;
                    }
                    if (fileHits > 0 && mode == "files_with_matches")
                    {
                        if (filenames.Count < take) filenames.Add(rel);
                        else truncatedEntries++;
                    }
                    if (fileHits > 0 && mode == "count")
                    {
                        if (counts.Count < take) counts.Add(new { file = rel, count = fileHits });
                        else truncatedEntries++;
                    }
                    if (mode == "files_with_matches") return filenames.Count >= take;
                    if (mode == "count") return counts.Count >= take;
                    return matches.Count >= take;
                }, includeDirs: false, stats);

                // R2 可观测性(同 glob):incomplete 仅对 cancelled 置位;三类静默跳过
                // 与枚举错误为恒输出的咨询性计数(审核 C-M8/C-Q1)。三分支平铺(不嵌套 payload 层)。
                bool incomplete = stats.Cancelled;
                if (mode == "files_with_matches")
                    return SafeJson.Serialize(new
                    {
                        root, pattern, mode, numFiles = filenames.Count, filenames, truncated = truncatedEntries > 0,
                        filesScanned = scanned, incomplete,
                        incompleteReason = incomplete ? "cancelled" : null,
                        note = incomplete ? "结果不完整(扫描被取消),勿据此下'不存在'结论" : null,
                        enumErrorDirs = stats.EnumErrorDirs, oversizedSkipped = stats.OversizedSkipped,
                        binarySkipped = stats.BinarySkipped, readErrors = stats.ReadErrors,
                    });
                if (mode == "count")
                    return SafeJson.Serialize(new
                    {
                        root, pattern, mode, numFiles = counts.Count, totalMatches, files = counts, truncated = truncatedEntries > 0,
                        filesScanned = scanned, incomplete,
                        incompleteReason = incomplete ? "cancelled" : null,
                        note = incomplete ? "结果不完整(扫描被取消),勿据此下'不存在'结论" : null,
                        enumErrorDirs = stats.EnumErrorDirs, oversizedSkipped = stats.OversizedSkipped,
                        binarySkipped = stats.BinarySkipped, readErrors = stats.ReadErrors,
                    });
                return SafeJson.Serialize(new
                {
                    root, pattern, mode, numFiles = matches.Count, truncated = truncatedEntries > 0, matches,
                    filesScanned = scanned, incomplete,
                    incompleteReason = incomplete ? "cancelled" : null,
                    note = incomplete ? "结果不完整(扫描被取消),勿据此下'不存在'结论" : null,
                    enumErrorDirs = stats.EnumErrorDirs, oversizedSkipped = stats.OversizedSkipped,
                    binarySkipped = stats.BinarySkipped, readErrors = stats.ReadErrors,
                });
            }
            catch (Exception ex) { return Err(ex.Message); }
        }


        // ── 命令执行 ───────────────────────────────────────────────────

        [AgentTool("run_command",
            "Run a shell command via cmd.exe (/d /c), capture merged stdout/stderr (system ANSI codepage, e.g. GBK on zh-CN Windows) " +
            "and exit code. Timeout kills the process tree (taskkill /T /F). Commands must stay compatible with the OS " +
            "described in the environment section of the system prompt. " +
            "Read-only commands run without any approval prompt: cmd-native ones (" + ReadonlyCommandList + ") " +
            "and read-only powershell scripts (Get-*/Where-Object/Select-Object pipelines). " +
            OsToolsHintSentence +
            "Anything that writes, reaches the network, or cannot be statically judged shows an approval prompt to the user.",
            NeedsWrite = true, RunsOffSta = true, TimeoutSeconds = 615, TimeoutParamName = "timeoutSeconds")]
            // TimeoutSeconds=615（2026-10-01）：内部进程预算最长 600s + taskkill 后 5s 排空，
            // 外层此前被 depute 缩放误抬到 840s 掩盖了这层赛跑；缩放条件收紧后按真实最坏值留 15s 缓冲。
        public static string RunCommand(
            [AgentParam(Description = "Command line to execute (interpreted by cmd.exe)", Required = true)] string command,
            [AgentParam(Description = "Timeout in seconds (default 60, cap 600)")] int timeoutSeconds = 60,
            [AgentParam(Description = "Working directory (default = working directory)")] string workingDir = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(command)) return Err("command is required");
                var dir = ResolvePath(string.IsNullOrEmpty(workingDir) ? "." : workingDir);
                if (!Directory.Exists(dir)) return Err($"Working directory not found: {dir}");

                int timeoutMs = Math.Max(5, Math.Min(timeoutSeconds, 600)) * 1000;
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/d /c " + command,
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Default,   // 中文 Windows=GBK，与 cmd 输出一致
                    StandardErrorEncoding = Encoding.Default,
                };
                // 影子执行收敛（OS 维护一期，方案 §0.5）：cmd 对裸名命令先搜当前目录——工作目录里
                // 同名 defrag.bat/where.com 会顶替系统命令免审批执行。NoDefaultCurrentDirectoryInExePath
                // 让 cmd 跳过当前目录搜索（显式相对路径 .\x.cmd / tools\x.cmd 仍可用，裸名走 PATH）。
                psi.EnvironmentVariables["NoDefaultCurrentDirectoryInExePath"] = "1";

                var sw = Stopwatch.StartNew();
                using (var p = new Process { StartInfo = psi })
                {
                    var so = new StringBuilder();
                    var se = new StringBuilder();
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (so) so.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (se) se.AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();

                    bool timedOut = false;
                    if (!p.WaitForExit(timeoutMs))
                    {
                        timedOut = true;
                        try { KillProcessTree(p.Id); } catch { }
                        try { p.WaitForExit(5000); } catch { }
                    }
                    // 收尾让异步读管排空
                    try { p.WaitForExit(); } catch { }

                    string Cap(StringBuilder sb, int max)
                    {
                        var s = sb.ToString();
                        if (s.Length <= max) return s;
                        return s.Substring(0, max) + $"\n…[truncated, {s.Length} chars total]";
                    }
                    return SafeJson.Serialize(new
                    {
                        exitCode = timedOut ? null : (int?)p.ExitCode,
                        timedOut,
                        durationMs = sw.ElapsedMilliseconds,
                        workingDir = dir,
                        stdout = Cap(so, 60000),
                        stderr = Cap(se, 20000),
                    });
                }
            }
            catch (Exception ex) { return Err(ex.Message); }
        }

        // ── 私有基建 ───────────────────────────────────────────────────

        private static int CountOccurrences(string text, string needle)
        {
            int count = 0, idx = 0;
            while ((idx = text.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0) { count++; idx += needle.Length; }
            return count;
        }

        private static string ReplaceFirst(string text, string oldString, string newString)
        {
            int idx = text.IndexOf(oldString, StringComparison.Ordinal);
            if (idx < 0) return text;
            return text.Substring(0, idx) + newString + text.Substring(idx + oldString.Length);
        }

        private static void KillProcessTree(int pid)
        {
            // net472 无 Process.Kill(entireProcessTree)；taskkill /T /F 是 Win7 起就有的等价物
            using (var tk = Process.Start(new ProcessStartInfo
            {
                FileName = "taskkill",
                Arguments = "/pid " + pid + " /T /F",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }))
            {
                tk?.WaitForExit(5000);
            }
        }

        /// <summary>glob → regex：段分隔符统一 / 或 \；** = 任意深度（含空）；* = 段内任意；? = 单字符。
        /// ** 段的语义（方案 R3，审核 C-MAJOR 修订）：** 段自身在 i&gt;0 时发射前置 /，
        /// 展开为 (?:[^/]+/)*（自带段间分隔，故其后一段不再补 /）；** 为末段时额外补 [^/]*——
        /// 匹配任意深度的最后一个条目（文件/目录），否则 ^…(?:[^/]+/)*$ 只能匹配带尾斜杠的
        /// 路径，而 Walk 产出的相对路径无尾斜杠（glob:'**' 恒 0 结果的根因）。
        /// 钉死语义：a/** 不匹配 a 自身、不匹配兄弟 ab.cs（bash globstar 含自身，本实现不含，
        /// 与"Walk 产出条目而非 root"一致）；段内混合形式（如 **.cs）按普通段处理、不递归。</summary>
        private static Regex GlobMatcher(string pattern)
        {
            var segs = pattern.Replace('\\', '/').Split('/');
            var sb = new StringBuilder("^");
            for (int i = 0; i < segs.Length; i++)
            {
                var seg = segs[i];
                if (seg == "**")
                {
                    if (i > 0) sb.Append("/");
                    sb.Append("(?:[^/]+/)*");
                    if (i == segs.Length - 1) sb.Append("[^/]*");
                    continue;
                }
                if (i > 0 && segs[i - 1] != "**") sb.Append("/");
                AppendSegment(sb, seg);
            }
            sb.Append("$");
            return new Regex(sb.ToString(), RegexOptions.Compiled | RegexOptions.IgnoreCase);
        }

        /// <summary>段内通配翻译,支持 {a,b} 逗号 alternation(brace expansion,ZCode glob 描述
        /// 明确示例 *.{ts,tsx};bash 语义:{a}/{}/不平衡/无逗号=字面量;不支持 {1..5} 序列)。
        /// 嵌套 {a,{b,c}} 递归展开;正则 alternation 嵌入而非字符串展开——免疫多组 brace
        /// 的笛卡尔积爆炸。跨段候选(含 /)不支持——Split('/') 已先切碎,按字面处理。</summary>
        private static void AppendSegment(StringBuilder sb, string seg)
        {
            int i = 0;
            while (i < seg.Length)
            {
                var c = seg[i];
                if (c == '{')
                {
                    int end = FindMatchingBrace(seg, i);
                    if (end > i)
                    {
                        var parts = SplitTopLevelCommas(seg.Substring(i + 1, end - i - 1));
                        if (parts.Count >= 2) // 单元素/空体(无逗号)→ 字面量(bash 语义)
                        {
                            sb.Append("(?:");
                            for (int k = 0; k < parts.Count; k++)
                            {
                                if (k > 0) sb.Append("|");
                                AppendSegment(sb, parts[k]); // 候选内递归(嵌套 brace/通配)
                            }
                            sb.Append(")");
                            i = end + 1;
                            continue;
                        }
                    }
                    sb.Append(Regex.Escape("{"));
                    i++;
                    continue;
                }
                if (c == '}') { sb.Append(Regex.Escape("}")); i++; continue; } // 不匹配的 } 字面
                if (c == '*') sb.Append("[^/]*");
                else if (c == '?') sb.Append("[^/]");
                else sb.Append(Regex.Escape(c.ToString()));
                i++;
            }
        }

        /// <summary>平衡扫描配对 }(计内部 {} 嵌套深度);不平衡返回 -1。</summary>
        private static int FindMatchingBrace(string s, int open)
        {
            int depth = 0;
            for (int i = open; i < s.Length; i++)
            {
                if (s[i] == '{') depth++;
                else if (s[i] == '}' && --depth == 0) return i;
            }
            return -1;
        }

        /// <summary>按顶层(深度 0)逗号分割;空串返回单元素空串。</summary>
        private static List<string> SplitTopLevelCommas(string body)
        {
            var parts = new List<string>();
            var cur = new StringBuilder();
            int depth = 0;
            foreach (var c in body)
            {
                if (c == '{') depth++;
                else if (c == '}') depth--;
                if (c == ',' && depth == 0) { parts.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(c);
            }
            parts.Add(cur.ToString());
            return parts;
        }

        /// <summary>pattern 中存在"非独立成段"的 **（如 **.cs）——按普通段处理不递归，
        /// glob 输出附 hint 引导改写（与结果数解耦，审核 C-M6）。</summary>
        private static bool HasEmbeddedDoubleStar(string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return false;
            foreach (var seg in pattern.Replace('\\', '/').Split('/'))
                if (seg != "**" && seg.IndexOf("**", StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>递归遍历。visit(相对路径) 返回 true 表示命中即停止整个遍历。
        /// 每层目录检查 ToolExecutionContext.CancellationToken（经 AsyncLocal 流转到 worker 线程）——
        /// 外层超时/用户停止时不再白扫整棵树（off-STA 超时只是放弃等待，不杀线程，靠这里收尾）。
        /// R2（方案 2026-10-08-search-reliability）：取消与枚举异常不再静默——stats 记录后由
        /// 调用方输出 incomplete/计数，拒绝"假阴性以正常 JSON 面目出现"（conv 229 seq 1248
        /// 同 root 两次调用 filesScanned 1 vs 616 的间歇性整树丢失）。
        /// R1：packages 目录仅当呈 NuGet 缓存布局时跳过——SkipDirs 无条件剪枝曾把 pnpm
        /// monorepo 的源码根 packages/ 整棵剪掉（Zcode-CE 根扫恒 641 文件、packages 下 4871）。</summary>
        private sealed class WalkStats
        {
            public bool Cancelled;      // ct 触发（竞态窗口内仍能到达模型的路径）
            public int EnumErrorDirs;   // 目录枚举失败被跳过的层数（不取消也发生——R2 主阵地）
            public int OversizedSkipped; // Grep visit 内计数：>2MB
            public int BinarySkipped;   // Grep visit 内计数：含 \0
            public int ReadErrors;      // Grep visit 内计数：读取异常
        }

        private static void Walk(string root, string rel, Func<string, bool> visit, bool includeDirs, WalkStats stats)
        {
            var ct = ToolExecutionContext.CancellationToken;
            var stack = new Stack<string>();
            stack.Push(rel);
            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested) { if (stats != null) stats.Cancelled = true; return; }
                var cur = stack.Pop();
                var curFull = string.IsNullOrEmpty(cur) ? root : Path.Combine(root, cur);
                string[] subDirs, files;
                try
                {
                    subDirs = Directory.GetDirectories(curFull);
                    files = Directory.GetFiles(curFull);
                }
                catch
                {
                    if (stats != null) stats.EnumErrorDirs++;
                    AppLogger.Warn($"[grep/glob] directory enumeration failed, layer skipped: {curFull}");
                    continue; // 无权限等：跳过该层（R2 起计数外显，不再完全静默）
                }

                foreach (var d in subDirs)
                {
                    var name = Path.GetFileName(d);
                    if (ShouldSkipDir(d)) continue;
                    var dRel = string.IsNullOrEmpty(cur) ? name : cur + "/" + name;
                    if (includeDirs && visit(dRel)) return;
                    stack.Push(dRel);
                }
                foreach (var f in files)
                {
                    var fRel = string.IsNullOrEmpty(cur) ? Path.GetFileName(f) : cur + "/" + Path.GetFileName(f);
                    if (visit(fRel)) return;
                }
            }
        }

        /// <summary>目录剪枝判定（R1）：SkipDirs 成员照旧；packages 仅当呈 NuGet 缓存布局
        /// 才跳——monorepo 源码根 packages/ 正常递归。探测失败保守跳过（与旧行为一致，
        /// 不放大扫描面）。</summary>
        private static bool ShouldSkipDir(string dirFull)
        {
            var name = Path.GetFileName(dirFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.Equals(name, "packages", StringComparison.OrdinalIgnoreCase))
                return LooksLikeNuGetPackagesDir(dirFull);
            return SkipDirs.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>NuGet packages 缓存布局探测（R1，审核 C-M1/S-Q1）：
        /// a) repositories.config 存在；或 b) 前 8 个直接子目录（启发式探测上限，不依赖
        /// 枚举顺序语义）中存在 &lt;pkg&gt;/lib/ 目录或 &lt;pkg&gt;/ *.nuspec 文件
        /// （tools-only/analyzer 包无 lib 只有 tools/，nuspec 每个解包 NuGet 包必有）。
        /// pnpm monorepo 源码 packages/（services/shared/@scope 等）两者皆无 → 不跳。</summary>
        private static bool LooksLikeNuGetPackagesDir(string dirFull)
        {
            try
            {
                if (File.Exists(Path.Combine(dirFull, "repositories.config"))) return true;
                int probed = 0;
                foreach (var sub in Directory.EnumerateDirectories(dirFull))
                {
                    if (++probed > 8) break;
                    if (Directory.Exists(Path.Combine(sub, "lib"))) return true;
                    using (var e = Directory.EnumerateFiles(sub, "*.nuspec").GetEnumerator())
                        if (e.MoveNext()) return true;
                }
                return false;
            }
            catch { return true; } // 探测失败（无权限等）保守跳过
        }
    }
}

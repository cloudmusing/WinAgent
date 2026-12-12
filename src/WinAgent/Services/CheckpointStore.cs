using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;

namespace WinAgent
{
    /// <summary>
    /// 轮级 checkpoint 快照库（P0 安全底线）：模型工具每次变更文件前拍"轮前状态"字节副本，
    /// 轮结束固化 manifest（含 endSha1 脏检查基准），用户可从轨迹页打开 Diff/回滚窗口恢复。
    ///
    /// 语义边界（README「快照与回滚」同款口径，诚实呈现）：
    /// - 只覆盖 write/edit/delete（目录递归，≤MaxFilesPerTurn）触及的文件；
    ///   run_command、外部进程、手改文件不在快照内。
    /// - endSha1==null（进程强杀未走到 EndTurn）→ 一律按 dirty 呈现，标注"轮未正常结束"。
    /// - 回滚是字节级拷回；dirty 文件（当前 sha1≠endSha1）需用户逐文件确认（forceDirty）。
    /// - 并发实例写同一项目 = 最后写入者胜（无跨进程锁，v1 接受）。
    /// 无 WPF 依赖；线程模型 = worker 线程多工具并发 SnapshotFile + 轮末 EndTurn。
    /// </summary>
    public static class CheckpointStore
    {
        // ── 限额（internal 供 --difftest/外部驱动反射注入夹具值）──
        internal static long MaxGlobalBytes = 200L * 1024 * 1024;
        internal static int MaxTurnsPerSession = 60;
        internal static int MaxFileBytes = 10 * 1024 * 1024;
        internal static int MaxFilesPerTurn = 500;

        /// <summary>checkpoints 根覆盖（--difftest/驱动注入夹具目录，防污染真实 %AppData%）。</summary>
        internal static string RootOverride;

        private static readonly object _sync = new object();

        private sealed class ActiveTurn
        {
            public long ConversationId;
            public int TurnSeq;
            public string TurnDir;                       // ...\checkpoints\{conv}\t{n}
            public string FilesDir;                      // {TurnDir}\files
            public string Label;
            public DateTime Timestamp;
            public Dictionary<string, ManifestEntry> Entries =
                new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        }

        private static readonly Dictionary<long, ActiveTurn> _activeByConv =
            new Dictionary<long, ActiveTurn>();

        /// <summary>当前调用方所属的活动轮（多会话并发 A 阶段 2026-10-05）：轮内工具调用经
        /// ambient 会话 id（AgentLoop 注入的 SessionConversationId）路由到自己的槽；
        /// 无 ambient（本地功能/dev 驱动直调 CodeTools）时若恰只有一个活动槽则沿用（兼容
        /// 旧单轮行为），多槽并存且无 id 时不拍（宁缺快照不串快照）。调用方须持 _sync。</summary>
        private static ActiveTurn CurrentTurnLocked()
        {
            var id = ToolExecutionContext.SessionConversationId;
            if (id.HasValue) return _activeByConv.TryGetValue(id.Value, out var t) ? t : null;
            if (_activeByConv.Count == 1) { foreach (var v in _activeByConv.Values) return v; }
            return null;
        }

        // ── 持久化模型（manifest.json 直映）──
        public sealed class ManifestEntry
        {
            public string OrigPath { get; set; }
            public string BackupPath { get; set; }       // 相对 TurnDir；created/unrecoverable 为 null
            public string Sha1 { get; set; }             // 轮前快照哈希（created 条目为 null）
            public long Bytes { get; set; }
            public string EndSha1 { get; set; }          // EndTurn 重算的轮末哈希（脏检查基准）
            public bool Unrecoverable { get; set; }
            public bool Created { get; set; }            // 轮内新建（回滚 = 删除）
        }

        public sealed class Manifest
        {
            public long ConversationId { get; set; }
            public int TurnSeq { get; set; }
            public string Label { get; set; }
            public DateTime Timestamp { get; set; }
            public List<ManifestEntry> Files { get; set; } = new List<ManifestEntry>();
        }

        public sealed class RollbackResult
        {
            public string Path;
            public bool Restored;
            public bool Dirty;          // 跳过原因之一：轮末之后又被修改
            public bool Unrecoverable;
            public bool Created;
            public string Error;
        }

        private static string RootDir =>
            RootOverride ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent", "checkpoints");

        // ── 轮生命周期 ──────────────────────────────────────────────

        /// <summary>轮开始（MainWindow.StartTurn / headless 运行器，convId 已定、worker 启动前）。
        /// label = 用户输入前 60 字符（FindTurn 主匹配键的一部分）。</summary>
        public static void BeginTurn(long conversationId, string label)
        {
            try
            {
                lock (_sync)
                {
                    var turn = new ActiveTurn
                    {
                        ConversationId = conversationId,
                        Label = string.IsNullOrEmpty(label) ? "" :
                            (label.Length > 60 ? label.Substring(0, 60) : label),
                        Timestamp = DateTime.Now,
                    };
                    turn.TurnSeq = NextTurnSeqLocked(conversationId);
                    turn.TurnDir = Path.Combine(RootDir, conversationId.ToString(), "t" + turn.TurnSeq);
                    turn.FilesDir = Path.Combine(turn.TurnDir, "files");
                    _activeByConv[conversationId] = turn;   // 同会话重复 BeginTurn=新一轮覆盖（旧行为一致）
                    EnforceSessionCapLocked(conversationId);
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[Checkpoint] BeginTurn 失败（本轮快照停用）: {ex.Message}"); }
        }

        /// <summary>轮结束（worker 线程 finally，取消/异常路径也收口）：重算 endSha1、原子落盘 manifest。
        /// conversationId 参数（2026-10-05 多会话并发）：多轮并存时定位自己的槽。</summary>
        public static void EndTurn(long conversationId)
        {
            try
            {
                Manifest m;
                string turnDir;
                lock (_sync)
                {
                    if (!_activeByConv.TryGetValue(conversationId, out var turn) || turn == null) return;
                    if (turn.Entries.Count == 0) { _activeByConv.Remove(conversationId); return; }  // 无触碰文件：不留空目录
                    m = new Manifest
                    {
                        ConversationId = turn.ConversationId,
                        TurnSeq = turn.TurnSeq,
                        Label = turn.Label,
                        Timestamp = turn.Timestamp,
                        Files = turn.Entries.Values.ToList(),
                    };
                    turnDir = turn.TurnDir;
                    _activeByConv.Remove(conversationId);
                }

                foreach (var e in m.Files)
                {
                    // endSha1 = 轮末当前字节哈希；文件已不存在（轮内建后又被删）→ null（回滚侧按已消失处理）
                    e.EndSha1 = HashExistingFile(e.OrigPath);
                }

                Directory.CreateDirectory(turnDir);
                var json = JsonSerializer.Serialize(m, new JsonSerializerOptions { WriteIndented = true });
                var finalPath = Path.Combine(turnDir, "manifest.json");
                var tmpPath = finalPath + ".tmp";
                File.WriteAllText(tmpPath, json);
                if (File.Exists(finalPath)) File.Replace(tmpPath, finalPath, null);
                else File.Move(tmpPath, finalPath);
            }
            catch (Exception ex) { AppLogger.Warn($"[Checkpoint] EndTurn 失败: {ex.Message}"); }
        }

        /// <summary>会话切换时的清理：仅清目标会话自己的活动轮（在跑轮不受切走影响）。
        /// 多槽化后语义不变——按 conversationId 精确移除。</summary>
        public static void ResetForSession(long conversationId)
        {
            lock (_sync)
            {
                _activeByConv.Remove(conversationId);
            }
        }

        // ── 快照（CodeTools 变更前调用）──────────────────────────────

        /// <summary>拍轮前快照：同轮同文件只拍第一次；超限（单文件大小/轮文件数）标 unrecoverable。
        /// 任何失败静默降级为 unrecoverable 条目，不阻塞编辑本身。</summary>
        public static void SnapshotFile(string fullPath)
        {
            try
            {
                if (string.IsNullOrEmpty(fullPath)) return;
                lock (_sync)
                {
                    var turn = CurrentTurnLocked();
                    if (turn == null) return;
                    if (turn.Entries.ContainsKey(fullPath)) return;   // 首拍即轮前状态

                    var entry = new ManifestEntry { OrigPath = fullPath };
                    turn.Entries[fullPath] = entry;   // 先登记防并发重入
                    try
                    {
                        var fi = new FileInfo(fullPath);
                        if (!fi.Exists || fi.Length > MaxFileBytes || turn.Entries.Count > MaxFilesPerTurn)
                        {
                            entry.Unrecoverable = true;
                            entry.Bytes = fi.Exists ? fi.Length : 0;
                            return;
                        }
                        entry.Bytes = fi.Length;
                        Directory.CreateDirectory(turn.FilesDir);
                        entry.BackupPath = Path.Combine("files", PathHash(fullPath) + ".bin");
                        entry.Sha1 = CopyAndHash(fullPath, Path.Combine(turn.TurnDir, entry.BackupPath));
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"[Checkpoint] SnapshotFile 降级 unrecoverable {fullPath}: {ex.Message}");
                        entry.BackupPath = null;
                        entry.Sha1 = null;
                        entry.Unrecoverable = true;
                    }
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[Checkpoint] SnapshotFile 异常（忽略）: {ex.Message}"); }
        }

        /// <summary>登记"轮内新建"文件（write 新文件成功后调用）：零字节条目、无 backup，
        /// 回滚 = 当前 sha1==endSha1 时删除（评审 B M3）。</summary>
        public static void NoteCreated(string fullPath)
        {
            try
            {
                if (string.IsNullOrEmpty(fullPath)) return;
                lock (_sync)
                {
                    var turn = CurrentTurnLocked();
                    if (turn == null) return;
                    if (turn.Entries.ContainsKey(fullPath)) return;
                    turn.Entries[fullPath] = new ManifestEntry
                    {
                        OrigPath = fullPath,
                        Created = true,
                        Bytes = 0,
                    };
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[Checkpoint] NoteCreated 异常（忽略）: {ex.Message}"); }
        }

        // ── 查询 / Diff / 回滚 ──────────────────────────────────────

        public static List<Manifest> ListTurns(long conversationId)
        {
            var result = new List<Manifest>();
            try
            {
                var dir = Path.Combine(RootDir, conversationId.ToString());
                if (!Directory.Exists(dir)) return result;
                foreach (var td in Directory.GetDirectories(dir, "t*").OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var mf = Path.Combine(td, "manifest.json");
                    if (!File.Exists(mf)) continue;
                    try
                    {
                        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(mf));
                        if (m != null && m.Files != null) result.Add(m);
                    }
                    catch { /* 损坏 manifest：跳过（诚实少列，不崩） */ }
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[Checkpoint] ListTurns 失败: {ex.Message}"); }
            return result;
        }

        /// <summary>按轨迹行定位 manifest：label 前缀（主键）→ turnSeq 提示 → 最新一轮
        /// （turnSeq 与 TraceView 轮号系统性偏移：无写入轮不消耗序号，评审 A/D4）。</summary>
        public static Manifest FindTurn(long conversationId, int turnIndexHint, string userInputPrefix)
        {
            var turns = ListTurns(conversationId);
            if (turns.Count == 0) return null;
            Manifest best = null;
            if (!string.IsNullOrEmpty(userInputPrefix))
            {
                foreach (var t in turns)
                {
                    if (string.IsNullOrEmpty(t.Label)) continue;
                    if (userInputPrefix.Length < t.Label.Length) continue;
                    if (!userInputPrefix.StartsWith(t.Label, StringComparison.Ordinal)) continue;
                    if (best == null || t.Timestamp >= best.Timestamp) best = t;
                }
                if (best != null) return best;
            }
            best = turns.FirstOrDefault(t => t.TurnSeq == turnIndexHint);
            return best ?? turns.OrderBy(t => t.Timestamp).Last();
        }

        /// <summary>单文件 diff 预览：快照字节 vs 当前文件（纯展示层，不落库）。
        /// 解码后含 \0 视为二进制 → 占位单行（ReadTextSmart 恒有 GBK 回落不会抛，与 grep 同口径）。
        /// 快照缺失/当前文件不存在 → 占位说明行。</summary>
        public static LineDiffResult PreviewDiff(ManifestEntry entry, string turnDir)
        {
            string oldText = null, newText = null;
            try
            {
                var backup = entry.BackupPath == null ? null : Path.Combine(turnDir, entry.BackupPath);
                if (backup != null && File.Exists(backup)) oldText = CodeTools.ReadTextSmart(backup, out _);
                if (File.Exists(entry.OrigPath)) newText = CodeTools.ReadTextSmart(entry.OrigPath, out _);
            }
            catch (Exception ex)
            {
                return LineDiff.SummaryOnly("无法读取快照或文件：" + ex.Message);
            }
            bool bin = (oldText != null && oldText.IndexOf('\0') >= 0)
                    || (newText != null && newText.IndexOf('\0') >= 0);
            if (bin)
                return LineDiff.SummaryOnly(
                    "(binary) bytes " + entry.Bytes + " → " +
                    (File.Exists(entry.OrigPath) ? new FileInfo(entry.OrigPath).Length.ToString() : "(deleted)"));
            if (oldText == null && entry.Created)
                return LineDiff.SummaryOnly("（轮内新建文件，无轮前快照）");
            return LineDiff.Compute(oldText ?? "", newText ?? "");
        }

        /// <summary>回滚：字节级拷回 + created 条目删除。拷回前即时重算 sha1（TOCTOU 修）：
        /// 与 endSha1 不符且未 forceDirty → 跳过并标 Dirty；endSha1==null（轮未正常结束）同口径。</summary>
        public static List<RollbackResult> Rollback(Manifest m, IEnumerable<string> onlyPaths, bool forceDirty)
        {
            var wanted = new HashSet<string>(onlyPaths ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var results = new List<RollbackResult>();
            foreach (var e in m.Files)
            {
                if (wanted.Count > 0 && !wanted.Contains(e.OrigPath)) continue;
                var r = new RollbackResult { Path = e.OrigPath, Unrecoverable = e.Unrecoverable, Created = e.Created };
                try
                {
                    if (e.Unrecoverable) { r.Error = "unrecoverable（快照超限/失败，无字节副本）"; results.Add(r); continue; }

                    if (e.Created)
                    {
                        if (!File.Exists(e.OrigPath)) { r.Restored = true; r.Error = "文件已不存在（无需删除）"; results.Add(r); continue; }
                        var cur = HashExistingFile(e.OrigPath);
                        if (e.EndSha1 != null && cur != null && cur != e.EndSha1)
                        {
                            r.Dirty = true;
                            r.Error = forceDirty ? null : "轮末之后又被修改（需逐文件确认）";
                            if (!forceDirty) { results.Add(r); continue; }
                        }
                        File.Delete(e.OrigPath);
                        r.Restored = true;
                        results.Add(r);
                        continue;
                    }

                    var backup = e.BackupPath == null ? null : Path.Combine(TurnDir(m), e.BackupPath);
                    if (backup == null || !File.Exists(backup)) { r.Error = "快照字节副本缺失"; results.Add(r); continue; }

                    var curSha = HashExistingFile(e.OrigPath);
                    if (e.EndSha1 == null || (curSha != null && curSha != e.EndSha1))
                    {
                        r.Dirty = true;
                        r.Error = forceDirty ? null :
                            (e.EndSha1 == null ? "轮未正常结束，无法判断是否被后续修改（需逐文件确认）"
                                               : "已被后续修改（需逐文件确认）");
                        if (!forceDirty) { results.Add(r); continue; }
                    }
                    // 确认后即便 dirty 也恢复到轮前状态（用户显式选择覆盖后续修改）
                    var dir = Path.GetDirectoryName(e.OrigPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.Copy(backup, e.OrigPath, true);
                    r.Restored = true;
                }
                catch (Exception ex) { r.Error = ex.Message; }
                results.Add(r);
            }
            return results;
        }

        /// <summary>manifest 所属的轮目录（回滚/预览要拼 backup 相对路径）。</summary>
        public static string TurnDir(Manifest m) =>
            Path.Combine(RootDir, m.ConversationId.ToString(), "t" + m.TurnSeq);

        /// <summary>轮末脏检查：当前 sha1 是否偏离 endSha1（DiffWindow 徽标数据源）。</summary>
        public static bool IsDirty(ManifestEntry e)
        {
            if (e.EndSha1 == null) return true;   // 轮未正常结束：按 dirty 呈现（评审 A 缺口 A）
            var cur = HashExistingFile(e.OrigPath);
            return cur != e.EndSha1;
        }

        // ── 启动惰性清理（后台线程调用）──────────────────────────────

        public static void CleanupLazy()
        {
            try
            {
                var root = RootDir;
                if (!Directory.Exists(root)) return;
                // 全局字节预算：按会话目录 LastWriteTime 从旧到新删
                var sessions = Directory.GetDirectories(root)
                    .Select(d => new DirectoryInfo(d))
                    .OrderBy(d => d.LastWriteTimeUtc)
                    .ToList();
                long total = sessions.Sum(s => DirSize(s.FullName));
                foreach (var s in sessions)
                {
                    if (total <= MaxGlobalBytes) break;
                    long sz = DirSize(s.FullName);
                    try { s.Delete(recursive: true); total -= sz; }
                    catch (Exception ex) { AppLogger.Warn($"[Checkpoint] LRU 清理失败 {s.FullName}: {ex.Message}"); }
                }
            }
            catch (Exception ex) { AppLogger.Warn($"[Checkpoint] CleanupLazy 失败: {ex.Message}"); }
        }

        // ── 私有基建 ────────────────────────────────────────────────

        private static int NextTurnSeqLocked(long conversationId)
        {
            var dir = Path.Combine(RootDir, conversationId.ToString());
            if (!Directory.Exists(dir)) return 1;
            int max = 0;
            foreach (var d in Directory.GetDirectories(dir, "t*"))
            {
                var name = Path.GetFileName(d);
                if (name.Length > 1 && int.TryParse(name.Substring(1), out var n) && n > max) max = n;
            }
            return max + 1;
        }

        private static void EnforceSessionCapLocked(long conversationId)
        {
            var dir = Path.Combine(RootDir, conversationId.ToString());
            if (!Directory.Exists(dir)) return;
            var turns = Directory.GetDirectories(dir, "t*")
                .Select(d => new DirectoryInfo(d))
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            while (turns.Count >= MaxTurnsPerSession)
            {
                var oldest = turns[0];
                try { oldest.Delete(recursive: true); } catch { break; }
                turns.RemoveAt(0);
            }
        }

        private static string PathHash(string path)
        {
            using (var sha = SHA1.Create())
            {
                var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
                return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            }
        }

        private static string CopyAndHash(string src, string dst)
        {
            var buf = new byte[1024 * 1024];
            using (var sha = SHA1.Create())
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    sha.TransformBlock(buf, 0, n, null, 0);
                    output.Write(buf, 0, n);
                }
                sha.TransformFinalBlock(buf, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        private static string HashExistingFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var buf = new byte[1024 * 1024];
                using (var sha = SHA1.Create())
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int n;
                    while ((n = input.Read(buf, 0, buf.Length)) > 0) sha.TransformBlock(buf, 0, n, null, 0);
                    sha.TransformFinalBlock(buf, 0, 0);
                    return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                }
            }
            catch { return null; }
        }

        private static long DirSize(string dir)
        {
            long total = 0;
            try
            {
                foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(f).Length; } catch { }
                }
            }
            catch { }
            return total;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WinAgent.Services
{
    /// <summary>
    /// 项目文件索引：为输入面板的 @ 文件引用补全提供候选（2026-10-05，ZCode 式 composer）。
    /// 首次查询时枚举项目目录（跳过 .git/bin/obj/node_modules 等噪声目录），带 TTL 缓存——
    /// @ 是高频瞬时交互，每次全量枚举大目录会卡输入；TTL 内增量场景（刚建的文件）不可见，
    /// 属可接受的时效折衷。仅 UI 补全用；发送侧的 @ 解析走直接 File.Exists，不依赖本索引。
    /// </summary>
    public sealed class ProjectFileIndex
    {
        public sealed class Entry
        {
            /// <summary>相对项目根的路径（'/' 分隔，匹配插入用原样串）。</summary>
            public string RelativePath;
            /// <summary>绝对路径。</summary>
            public string FullPath;
            /// <summary>文件名部分。</summary>
            public string FileName;
            /// <summary>小写FullPath（含 '/'），匹配用。</summary>
            internal string LowerPath;
            /// <summary>小写文件名，匹配用。</summary>
            internal string LowerName;
        }

        private readonly string _root;
        private List<Entry> _entries;
        private DateTime _builtAt = DateTime.MinValue;
        private readonly object _lock = new object();

        private const int CacheTtlSeconds = 15;
        private const int MaxFiles = 8000;
        private const int MaxDepth = 12;
        // 噪声目录跳过（小写）：版本库/构建产物/依赖缓存/宿主工具目录。
        private static readonly HashSet<string> SkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".svn", ".hg", "bin", "obj", "node_modules", ".vs", "packages",
            "testresults", ".zcode", ".winagent", ".claude", ".idea", ".vscode", "venv", "__pycache__",
        };

        public ProjectFileIndex(string root)
        {
            _root = root;
        }

        /// <summary>按前缀/子串检索文件，rank 短路排序（文件名命中优于路径命中、浅路径优先）。
        /// query 为空时返回浅层优先的前 max 条。</summary>
        public IReadOnlyList<Entry> Search(string query, int max = 12)
        {
            EnsureIndex();
            List<Entry> source;
            lock (_lock) { source = _entries ?? new List<Entry>(); }

            if (source.Count == 0) return Array.Empty<Entry>();
            var q = (query ?? "").Trim().ToLowerInvariant().Replace('\\', '/');

            IEnumerable<Entry> ordered;
            if (q.Length == 0)
            {
                ordered = source.OrderBy(e => e.RelativePath.Count(c => c == '/')).ThenBy(e => e.LowerName);
            }
            else
            {
                ordered = source
                    .Select(e => new { e, rank = Rank(e, q) })
                    .Where(x => x.rank >= 0)
                    .OrderBy(x => x.rank)
                    .ThenBy(x => x.e.RelativePath.Length)
                    .Select(x => x.e);
            }
            return ordered.Take(max).ToList();
        }

        private static int Rank(Entry e, string q)
        {
            if (e.LowerName == q) return 0;
            if (e.LowerName.StartsWith(q, StringComparison.Ordinal)) return 1;
            if (e.LowerName.IndexOf(q, StringComparison.Ordinal) >= 0) return 2;
            if (e.LowerPath.IndexOf(q, StringComparison.Ordinal) >= 0) return 3;
            return -1;
        }

        private void EnsureIndex()
        {
            lock (_lock)
            {
                if (_entries != null && (DateTime.Now - _builtAt).TotalSeconds < CacheTtlSeconds) return;
            }
            if (string.IsNullOrEmpty(_root) || !Directory.Exists(_root)) return;

            var entries = new List<Entry>();
            try
            {
                var rootFull = Path.GetFullPath(_root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                Walk(new DirectoryInfo(_root), 0, rootFull, entries);
            }
            catch { /* 枚举失败（权限等）：返回已收集部分 */ }

            lock (_lock)
            {
                _entries = entries;
                _builtAt = DateTime.Now;
            }
        }

        private static void Walk(DirectoryInfo dir, int depth, string rootFull, List<Entry> result)
        {
            if (depth > MaxDepth || result.Count >= MaxFiles) return;
            FileSystemInfo[] children;
            try { children = dir.GetFileSystemInfos(); }
            catch (UnauthorizedAccessException) { return; }
            catch (IOException) { return; }

            foreach (var fsi in children)
            {
                if (result.Count >= MaxFiles) return;
                if ((fsi.Attributes & FileAttributes.Hidden) != 0) continue;
                if ((fsi.Attributes & FileAttributes.Directory) != 0)
                {
                    if (SkipDirs.Contains(fsi.Name)) continue;
                    Walk((DirectoryInfo)fsi, depth + 1, rootFull, result);
                }
                else
                {
                    var rel = fsi.FullName.Substring(rootFull.Length).Replace('\\', '/');
                    result.Add(new Entry
                    {
                        RelativePath = rel,
                        FullPath = fsi.FullName,
                        FileName = fsi.Name,
                        LowerPath = rel.ToLowerInvariant(),
                        LowerName = fsi.Name.ToLowerInvariant(),
                    });
                }
            }
        }
    }
}

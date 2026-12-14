using System;
using System.Collections.Generic;
using System.Linq;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 执行历史驱动的对象使用频度（2026-11-07 F2）：轻量扫描用户 SQL 里 FROM/JOIN/UPDATE/
    /// INSERT INTO/EXEC/EXECUTE 引用的对象，按时间衰减累积分数，归一化到 0..1000 供补全软加权。
    /// 只观察 User 来源且非取消的条目（Ai 工具批量查询不污染排序）；首次 Score 懒重建历史快照，
    /// 之后增量 Observe。线程安全；纯内存无 IO。
    /// </summary>
    public sealed class SqlUsageIndex
    {
        public static SqlUsageIndex Default { get; } = new SqlUsageIndex();

        private const int MaxScore = 1000;
        private const double HalfLifeDays = 14.0;
        private const double FailWeight = 0.4;

        private readonly object _lock = new object();
        private readonly Dictionary<string, double> _weights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private double _maxWeight;
        private bool _loaded;

        /// <summary>观察一条执行（扫描并累加引用对象）。success=false 记 0.4 权。Source/取消过滤
        /// 由调用方（历史服务）负责——本方法只管一条已采纳的 SQL。</summary>
        public void Observe(string sql, string server, string database, bool success)
        {
            ObserveAt(sql, server, database, success, DateTime.UtcNow);
        }

        /// <summary>按给定时刻观察（重建历史时按 entry.ExecutedAtUtc 做衰减）。</summary>
        public void ObserveAt(string sql, string server, string database, bool success, DateTime atUtc)
        {
            if (string.IsNullOrEmpty(sql)) return;
            var refs = ScanObjectRefs(sql);
            if (refs.Count == 0) return;
            double ageDays = Math.Max(0, (DateTime.UtcNow - atUtc).TotalDays);
            double weight = Math.Pow(0.5, ageDays / HalfLifeDays) * (success ? 1.0 : FailWeight);
            if (weight <= 0) return;
            lock (_lock)
            {
                foreach (var r in refs)
                {
                    var key = Key(server, database, r[0], r[1]);
                    double cur;
                    _weights.TryGetValue(key, out cur);
                    cur += weight;
                    _weights[key] = cur;
                    if (cur > _maxWeight) _maxWeight = cur;
                }
            }
        }

        /// <summary>查询对象频度（0..1000，全局最大值归一化）。schema 空返回 0。</summary>
        public int Score(string server, string database, string schema, string name)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(schema)) return 0;
            EnsureLoaded();
            lock (_lock)
            {
                if (_maxWeight <= 0) return 0;
                double w;
                if (!_weights.TryGetValue(Key(server, database, schema, name), out w)) return 0;
                int v = (int)Math.Round(w / _maxWeight * MaxScore);
                return v < 0 ? 0 : (v > MaxScore ? MaxScore : v);
            }
        }

        /// <summary>用一批历史条目重建（先清空；User 且非 Cancelled 才计入）。</summary>
        public void RebuildFrom(IEnumerable<SqlHistoryEntry> entries)
        {
            if (entries == null) return;
            lock (_lock)
            {
                _weights.Clear();
                _maxWeight = 0;
                _loaded = true;
            }
            foreach (var e in entries)
            {
                if (e == null || e.Source != SqlHistorySource.User || e.Status == SqlHistoryStatus.Cancelled) continue;
                ObserveAt(e.Sql, e.Server, e.Database, e.Status == SqlHistoryStatus.Ok,
                    e.ExecutedAtUtc == default(DateTime) ? DateTime.UtcNow : e.ExecutedAtUtc);
            }
        }

        /// <summary>测试专用：清空并标记已加载（防走真实历史懒重建）。</summary>
        public void ResetForTests()
        {
            lock (_lock)
            {
                _weights.Clear();
                _maxWeight = 0;
                _loaded = true;
            }
        }

        /// <summary>测试专用：注入条目（等价 RebuildFrom，但语义自明）。</summary>
        public void LoadForTests(IEnumerable<SqlHistoryEntry> entries)
        {
            RebuildFrom(entries);
        }

        private void EnsureLoaded()
        {
            lock (_lock)
            {
                if (_loaded) return;
                _loaded = true;
            }
            try { RebuildFrom(SqlHistoryService.Snapshot()); } catch { }
        }

        private static string Key(string server, string database, string schema, string name)
        {
            return (server ?? "") + "|" + (database ?? "") + "|" + (schema ?? "") + "." + (name ?? "");
        }

        // ── 轻量对象扫描（不跑 ScriptDom；4000 字符帽）──

        private static readonly HashSet<string> ObjectKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FROM", "JOIN", "UPDATE", "INTO", "EXEC", "EXECUTE",
        };

        /// <summary>扫描对象引用（返回 [schema, name] 列表；schema 未知=null）。跳过 CTE 定义/引用、
        /// #temp/@var/系统架构与字符串/注释内容。识别 1-3 段名，取末两段。</summary>
        internal static List<string[]> ScanObjectRefs(string sql)
        {
            var result = new List<string[]>();
            if (string.IsNullOrEmpty(sql)) return result;
            int n = Math.Min(sql.Length, 4000);
            var tokens = Tokenize(sql, n);
            var ctes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (!t.IsWord) continue;
                var w = t.Text;
                if (string.Equals(w, "WITH", StringComparison.OrdinalIgnoreCase))
                {
                    // CTE 定义名：WITH name AS (——表提示 WITH(NOLOCK) 下一 token 是 '(' 不算
                    if (i + 1 < tokens.Count && tokens[i + 1].IsWord) ctes.Add(tokens[i + 1].Text);
                    continue;
                }
                if (!ObjectKeywords.Contains(w)) continue;
                int j = i + 1;
                if (j >= tokens.Count) continue;
                if (tokens[j].Symbol == "(") continue;             // FROM (SELECT …) 派生表
                if (!tokens[j].IsWord) continue;
                var first = tokens[j].Text;
                if (first.StartsWith("#") || first.StartsWith("@") || first.StartsWith("$")) continue;
                // 关键字误收（FROM SELECT 之类残句）：跳过已知 SQL 关键字
                if (TSqlKeywords.Set.Contains(first)) continue;
                var segs = new List<string> { first };
                int k = j;
                while (k + 2 < tokens.Count && tokens[k + 1].Symbol == "." && tokens[k + 2].IsWord)
                {
                    segs.Add(tokens[k + 2].Text);
                    k += 2;
                    if (segs.Count >= 3) break;
                }
                if (segs.Count == 3 && !string.IsNullOrEmpty(segs[0])) segs.RemoveAt(0);   // db.schema.table → 末两段
                string schema = segs.Count >= 2 ? segs[segs.Count - 2] : null;
                string name = segs[segs.Count - 1];
                if (string.IsNullOrEmpty(name)) continue;
                if (string.Equals(name, "SELECT", StringComparison.OrdinalIgnoreCase)) continue;
                if (ctes.Contains(name)) continue;
                if (string.Equals(schema, "sys", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(schema, "INFORMATION_SCHEMA", StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(new[] { schema, name });
            }
            return result;
        }

        private struct Tok
        {
            public string Text;
            public bool IsWord;
            public string Symbol;
        }

        private static List<Tok> Tokenize(string s, int n)
        {
            var list = new List<Tok>();
            int i = 0;
            while (i < n)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '-' && i + 1 < n && s[i + 1] == '-')
                {
                    while (i < n && s[i] != '\n' && s[i] != '\r') i++;
                    continue;
                }
                if (c == '/' && i + 1 < n && s[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(s[i] == '*' && s[i + 1] == '/')) i++;
                    i = Math.Min(n, i + 2);
                    continue;
                }
                if (c == '\'')
                {
                    i++;
                    while (i < n)
                    {
                        if (s[i] == '\'')
                        {
                            if (i + 1 < n && s[i + 1] == '\'') { i += 2; continue; }
                            i++;
                            break;
                        }
                        i++;
                    }
                    continue;
                }
                if (c == '[')
                {
                    i++;
                    var sb = new System.Text.StringBuilder();
                    while (i < n)
                    {
                        if (s[i] == ']')
                        {
                            if (i + 1 < n && s[i + 1] == ']') { sb.Append(']'); i += 2; continue; }
                            i++;
                            break;
                        }
                        sb.Append(s[i++]);
                    }
                    list.Add(new Tok { Text = sb.ToString(), IsWord = true });
                    continue;
                }
                if (c == '"')
                {
                    i++;
                    var sb = new System.Text.StringBuilder();
                    while (i < n && s[i] != '"') sb.Append(s[i++]);
                    if (i < n) i++;
                    list.Add(new Tok { Text = sb.ToString(), IsWord = true });
                    continue;
                }
                if (char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$')
                {
                    int start = i;
                    while (i < n && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '@' || s[i] == '#' || s[i] == '$')) i++;
                    list.Add(new Tok { Text = s.Substring(start, i - start), IsWord = true });
                    continue;
                }
                list.Add(new Tok { Symbol = c.ToString() });
                i++;
            }
            return list;
        }
    }
}

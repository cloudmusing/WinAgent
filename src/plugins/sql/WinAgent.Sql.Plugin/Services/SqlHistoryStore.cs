using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinAgent.Sql.Plugin
{
    /// <summary>执行来源（2026-11-06 执行历史）：面板 F5/计划钮=User；sql_query/sql_execute/
    /// 计划类工具=Ai（列表行 sparkles 图标区分——AI 与用户共管线，只看调用方）。</summary>
    public enum SqlHistorySource { User, Ai }

    /// <summary>条目状态：成功/失败/用户取消（取消=灰 minus 图标，非错误）。</summary>
    public enum SqlHistoryStatus { Ok, Fail, Cancelled }

    /// <summary>一条执行历史（2026-11-06 用户需求：SQL 页签左栏下部「执行历史」）。
    /// Sql 落盘前截断（超长生成计划文本防 history.json 膨胀——同 tabs.json MaxTabPersistChars 哲学）。</summary>
    public sealed class SqlHistoryEntry
    {
        public long Id { get; set; }
        public string Sql { get; set; } = "";
        /// <summary>执行时刻（UTC 存储、序列化带 Z 后缀保 Kind；渲染层转本地）。</summary>
        public DateTime ExecutedAtUtc { get; set; }
        public SqlHistoryStatus Status { get; set; }
        public long ElapsedMs { get; set; }
        public string ErrorSummary { get; set; } = "";
        public string Server { get; set; } = "";
        public string Database { get; set; } = "";
        public SqlHistorySource Source { get; set; }
        /// <summary>受影响行数（批次累计，SqlDataReader.RecordsAffected 单次取值口径）。
        /// -1=无 DML/SET NOCOUNT ON（UI 不显示）；计划抓取路径无此信息记 0。</summary>
        public long RecordsAffected { get; set; }
    }

    /// <summary>历史文档（history.json）：条目新在前（列表直读）；NextId 单调发号（删除后不复用）。</summary>
    public sealed class SqlHistoryDoc
    {
        public int Version { get; set; } = 1;
        public long NextId { get; set; } = 1;
        public List<SqlHistoryEntry> Entries { get; set; } = new List<SqlHistoryEntry>();
    }

    /// <summary>
    /// 执行历史存取（2026-11-06）：与 tabs/settings/profiles 同目录 history.json；System.Text.Json
    /// （SQL 文本任意字符——转义交给真解析器，禁手写拼接）；覆盖写=临时文件+Replace（同 SqlTabsStore
    /// 防半写）。坏档/缺失=空文档。可注入路径（单测）。**写穿策略**：Add/Remove/Clear 即整档原子重写
    /// （最坏 500 条×4000 字符≈2MB 毫秒级；先例 SaveTabsNow 每次页签结构变化重写 tabs.json 更重）。
    /// 进程级共享（多开 SQL 页签同一份历史），全部方法线程安全——调用方在线程池结算线程。
    /// </summary>
    public sealed class SqlHistoryStore
    {
        public static SqlHistoryStore Default { get; } = new SqlHistoryStore();

        /// <summary>条目上限——超出滚动淘汰最旧（与结果 spills 滚留 20 个同哲学：上限显式、淘汰自动）。</summary>
        public const int MaxEntries = 500;
        /// <summary>单条语句文本截断（字符）。</summary>
        public const int MaxSqlChars = 4000;
        /// <summary>错误摘要截断（字符）。</summary>
        public const int MaxErrorChars = 200;

        private readonly string _path;
        private readonly object _lock = new object();
        private SqlHistoryDoc _doc;   // 懒加载（首访问 Load），此后内存态即真相源（写穿）

        public SqlHistoryStore()
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent");
            _path = Path.Combine(root, "sqlpane", "history.json");
        }

        public SqlHistoryStore(string filePath) { _path = filePath; }

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
        };

        private SqlHistoryDoc Doc
        {
            get
            {
                if (_doc == null) _doc = Load();
                return _doc;
            }
        }

        /// <summary>从磁盘读（坏档/缺失回落空文档；.tmp 残留天然不读——只认正名）。</summary>
        public SqlHistoryDoc Load()
        {
            try
            {
                if (File.Exists(_path))
                {
                    var json = File.ReadAllText(_path, System.Text.Encoding.UTF8);
                    var doc = JsonSerializer.Deserialize<SqlHistoryDoc>(json, JsonOpts);
                    if (doc != null && doc.Entries != null) return doc;
                }
            }
            catch { }
            return new SqlHistoryDoc();
        }

        /// <summary>条目快照（新在前；条目对象共享只读——调用方不得改写字段）。</summary>
        public List<SqlHistoryEntry> Snapshot()
        {
            lock (_lock) return new List<SqlHistoryEntry>(Doc.Entries);
        }

        /// <summary>入一条（发号 Id、插队首、滚动淘汰、落盘）。线程安全。</summary>
        public void Add(SqlHistoryEntry entry)
        {
            if (entry == null) return;
            lock (_lock)
            {
                var doc = Doc;
                entry.Id = doc.NextId++;
                doc.Entries.Insert(0, entry);
                if (doc.Entries.Count > MaxEntries)
                    doc.Entries.RemoveRange(MaxEntries, doc.Entries.Count - MaxEntries);
                Save(doc);
            }
        }

        /// <summary>删指定 Id（返回是否删到）。</summary>
        public bool Remove(long id)
        {
            lock (_lock)
            {
                var doc = Doc;
                var removed = doc.Entries.RemoveAll(e => e.Id == id) > 0;
                if (removed) Save(doc);
                return removed;
            }
        }

        /// <summary>清空。</summary>
        public void Clear()
        {
            lock (_lock)
            {
                var doc = Doc;
                if (doc.Entries.Count == 0) return;
                doc.Entries.Clear();
                Save(doc);
            }
        }

        /// <summary>整档原子落盘（锁内调用；写盘失败静默——历史是尽力而为，丢条不致命）。</summary>
        private void Save(SqlHistoryDoc doc)
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(doc ?? new SqlHistoryDoc(), JsonOpts);
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, json, System.Text.Encoding.UTF8);
                if (File.Exists(_path)) File.Replace(tmp, _path, null);
                else File.Move(tmp, _path);
            }
            catch { }
        }
    }

    /// <summary>
    /// 执行历史进程级服务（2026-11-06）：静态单例（多开 SQL 页签共享一份历史与通知）。采集层唯一
    /// 入口 RecordBatch/RecordPlan（RunBatchAsync/CapturePlanAsync 结算块在 lock 外调用——文件 I/O
    /// 绝不进会话 _lock）；内部全 try/catch 静默降级（历史写失败绝不影响执行结算路径）。Changed 事件
    /// 按 SqlPaneState.RaiseChanged 范式：拷 delegate、锁外逐订阅方 try/catch——订阅方只许
    /// Dispatcher.BeginInvoke 异步 marshal，禁止同步 Invoke（调用方是线程池结算线程）。
    /// </summary>
    public static class SqlHistoryService
    {
        private static readonly object _lock = new object();
        private static SqlHistoryStore _store = SqlHistoryStore.Default;

        /// <summary>条目增删清后触发（任意线程；无参——订阅方拉 Snapshot 刷新）。</summary>
        public static event Action Changed;

        /// <summary>当前条目快照（新在前；只读）。</summary>
        public static List<SqlHistoryEntry> Snapshot()
        {
            lock (_lock) return _store.Snapshot();
        }

        /// <summary>批次执行结算入口（RunBatchAsync finally 用）：sql/res/来源 + 结算时刻连接身份。
        /// RecordsAffected 直取 res（ExecuteCore 已按批次累计口径单次赋值）。</summary>
        public static void RecordBatch(string sql, SqlBatchResult res, string server, string database,
            SqlHistorySource source)
        {
            try
            {
                var e = BuildEntry(sql, res != null && res.Ok, res != null && res.Cancelled,
                    res != null ? res.ElapsedMs : 0, res != null ? res.Error : null,
                    server, database, source, res != null ? res.RecordsAffected : 0);
                Add(e);
            }
            catch { }
        }

        /// <summary>实际计划抓取结算入口（CapturePlanAsync finally 用，kind==Actual 才调）：元数据取
        /// SqlPlanCaptureResult（该路径 SqlBatchResult 无 ElapsedMs/RecordsAffected——行数记 0）。</summary>
        public static void RecordPlan(string sql, SqlPlanCaptureResult res, string server, string database,
            SqlHistorySource source)
        {
            try
            {
                var e = BuildEntry(sql, res != null && res.Ok, res != null && res.Cancelled,
                    res != null ? res.ElapsedMs : 0, res != null ? res.Error : null,
                    server, database, source, 0);
                Add(e);
            }
            catch { }
        }

        /// <summary>条目构造（纯函数——无库单测直测映射与截断口径）。</summary>
        internal static SqlHistoryEntry BuildEntry(string sql, bool ok, bool cancelled, long elapsedMs,
            string error, string server, string database, SqlHistorySource source, long recordsAffected)
        {
            var s = sql ?? "";
            if (s.Length > SqlHistoryStore.MaxSqlChars)
                s = s.Substring(0, SqlHistoryStore.MaxSqlChars) + "…(截断)";
            var err = cancelled ? "" : (error ?? "");
            if (err.Length > SqlHistoryStore.MaxErrorChars)
                err = err.Substring(0, SqlHistoryStore.MaxErrorChars) + "…";
            return new SqlHistoryEntry
            {
                Sql = s,
                ExecutedAtUtc = DateTime.UtcNow,
                Status = cancelled ? SqlHistoryStatus.Cancelled : (ok ? SqlHistoryStatus.Ok : SqlHistoryStatus.Fail),
                ElapsedMs = elapsedMs,
                ErrorSummary = err,
                Server = server ?? "",
                Database = database ?? "",
                Source = source,
                RecordsAffected = recordsAffected,
            };
        }

        /// <summary>删指定 Id（右键菜单「删除此条」）。</summary>
        public static void Remove(long id)
        {
            try { if (_store.Remove(id)) RaiseChanged(); } catch { }
        }

        /// <summary>清空（右键菜单「清空全部」，UI 层先确认）。</summary>
        public static void Clear()
        {
            try { _store.Clear(); RaiseChanged(); } catch { }
        }

        private static void Add(SqlHistoryEntry e)
        {
            lock (_lock) _store.Add(e);
            // 补全排序频度（2026-11-07 F2）：只观察面板用户执行且未取消的条目（Ai 来源不计，
            // 避免工具批量查询污染排序）；写失败绝不影响历史落盘路径
            try
            {
                if (e.Source == SqlHistorySource.User && e.Status != SqlHistoryStatus.Cancelled)
                    SqlUsageIndex.Default.ObserveAt(e.Sql, e.Server, e.Database,
                        e.Status == SqlHistoryStatus.Ok, e.ExecutedAtUtc);
            }
            catch { }
            RaiseChanged();
        }

        private static void RaiseChanged()
        {
            var h = Changed;
            if (h == null) return;
            foreach (var a in h.GetInvocationList())
            {
                var fn = a as Action;
                if (fn == null) continue;
                try { fn(); } catch { }
            }
        }

        // ── 测试缝（装配级隔离：既有用例的 TestMarkConnected+RunBatchAsync 会真走到结算块，
        //    不隔离会把测试条目写进用户真实 history.json——见 SqlExecHistoryTests AssemblySetUp）──

        /// <summary>测试专用：换 store（返回旧值供还原）。生产代码不调。</summary>
        internal static SqlHistoryStore SetStoreForTests(SqlHistoryStore store)
        {
            lock (_lock)
            {
                var prev = _store;
                _store = store ?? SqlHistoryStore.Default;
                return prev;
            }
        }
    }
}

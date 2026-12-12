using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace WinAgent.Sql.Plugin
{
    /// <summary>目录对象（补全/引擎用）。Kind ∈ table|view|synonym|proc|func|tvf|seq。</summary>
    public sealed class CatalogObject
    {
        public string Kind;
        public string Schema;
        public string Name;
    }

    /// <summary>列元数据：名字 + 完整类型串（varchar(10)/decimal(18,2)/nvarchar(max)）+
    /// 属性（NULL/NOT NULL、默认值定义、IDENTITY、主键）——2026-10-24 用户需求：列提示
    /// 显示数据类型与 null/default 等属性（参考 SQL Prompt 悬停全量/dbForge 行内紧凑）。</summary>
    public sealed class SqlColumnMeta
    {
        public string Name;
        public string Type;
        /// <summary>"NULL"/"NOT NULL"（未知=null：假造行/派生表）。</summary>
        public string Null;
        /// <summary>默认约束定义原文（如 ((0))——展示层负责剥外壳；无=null）。</summary>
        public string Default;
        public bool Identity;
        public bool Pk;
        /// <summary>计算列（悬停 F3：显示「计算列」；INSERT 列清单排除）。</summary>
        public bool Computed;
        /// <summary>MS_Description 列注释（悬停 F3；null=无）。</summary>
        public string Remarks;
    }

    /// <summary>外键列配对（复合键按 constraint_column_id 顺序）。</summary>
    public sealed class SqlForeignKeyPair
    {
        public string Column;
        public string RefColumn;
    }

    /// <summary>外键元数据（补全增强 F1；全库一趟查询后按表索引）。</summary>
    public sealed class SqlForeignKeyMeta
    {
        public string Name;
        public string Schema, Table, RefSchema, RefTable;
        /// <summary>NO_ACTION / CASCADE / SET_NULL / SET_DEFAULT（展示用原文）。</summary>
        public string OnDelete, OnUpdate;
        public bool Disabled;
        public List<SqlForeignKeyPair> Pairs = new List<SqlForeignKeyPair>();
    }

    /// <summary>过程/函数参数元数据（参数提示 S2，2026-10-27 §2.2）：名字（sys.parameters 带 @
    /// 前缀）+ 完整类型串 + OUT 标记；IsReturn=标量函数返回值行（parameter_id=0 且空名——
    /// 显示层跳过，call 位转「→ 返回 type」尾注）。默认值不查——sys.parameters 对 T-SQL 对象
    /// 恒空（微软文档：仅 CLR 维护；方案 §0.8）。</summary>
    public sealed class SqlParameterMeta
    {
        public string Name;
        public string Type;
        /// <summary>"OUT"=输出参数；null=输入。</summary>
        public string Out;
        public bool IsReturn;
    }

    /// <summary>
    /// 目录缓存（C1，实施方案 §1/§11.3）：每库对象快照（单趟 UNION ALL，7 组带 kind 标签）+
    /// 单表列懒缓存（ColumnsSql）。全链 OrdinalIgnoreCase（SQL Server 默认排序规则不敏感）；
    /// 单飞（并发 Ensure 只发一趟）；quiet 忙时即返下轮重试；#/@ 前缀对象负缓存（目录外）。
    /// 输入是 SqlBatchResult——单测可假造，无库可测。失效入口：连接/断开/切库 + 树四处刷新。
    /// </summary>
    public sealed class SqlCatalogCache
    {
        // v4 §4.2 评审 P0 修订：缓存随会话走——Default 转发到当前活动 state 的实例缓存
        //（旧实现绑死初始 state 实例且键只含 db 名：SwapDefault 后仍打旧连接、两服务器同名库串数据）。
        public static SqlCatalogCache Default { get { return SqlPaneState.Default.Catalog; } }

        private readonly SqlPaneState _state;
        private readonly object _lock = new object();
        private readonly Dictionary<string, DbCatalog> _dbs = new Dictionary<string, DbCatalog>(StringComparer.OrdinalIgnoreCase);

        public SqlCatalogCache(SqlPaneState state) { _state = state; }

        private sealed class DbCatalog
        {
            public bool ObjectsReady;
            public bool Loading;
            public bool Truncated;
            public List<CatalogObject> Objects = new List<CatalogObject>();
            public readonly Dictionary<string, List<SqlColumnMeta>> Columns = new Dictionary<string, List<SqlColumnMeta>>(StringComparer.OrdinalIgnoreCase);
            /// <summary>列查询失败负缓存（key → 解禁时刻）：短窗过期，忙碌/取消不入。</summary>
            public readonly Dictionary<string, DateTime> ColumnMissesUntil = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            /// <summary>过程/函数参数缓存（key = schema.name——与列同 key 口径）。成功 0 行也入
            /// 缓存（零参过程=正常成功态——列缓存「0 行≈不可能」的隐含假设对参数不成立，§2.2）。</summary>
            public readonly Dictionary<string, List<SqlParameterMeta>> Params = new Dictionary<string, List<SqlParameterMeta>>(StringComparer.OrdinalIgnoreCase);
            /// <summary>参数查询失败负缓存（key → 解禁时刻）。</summary>
            public readonly Dictionary<string, DateTime> ParamMissesUntil = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            /// <summary>最近一次对象快照查询的失败原因（null=无/成功）——提示行直读（2026-10-24 用户实测"目录加载中"卡死需要可观测面）。</summary>
            public string LastError;
            /// <summary>最近一次尝试时刻（UTC Tick）——失败节流用（防 400ms 重触发风暴反复撞串行闸挡住 F5）。</summary>
            public long LastAttemptTicks;
            // ── 全库外键（补全增强 F1，2026-11-07）：独立单飞/负缓存——**不得复用 Loading**，
            // 否则 FK 查询的 3-5s 窗口会把列加载全部挡在"连接忙"（审核 P0-1）──
            public bool FkReady;
            public bool FkLoading;
            public bool FkTruncated;
            public long FkLastAttemptTicks;
            public List<SqlForeignKeyMeta> ForeignKeys = new List<SqlForeignKeyMeta>();
            public readonly Dictionary<string, List<SqlForeignKeyMeta>> ForeignKeysByTable = new Dictionary<string, List<SqlForeignKeyMeta>>(StringComparer.OrdinalIgnoreCase);
            /// <summary>FK 查询失败负缓存解禁时刻（Busy/Cancelled 不写）。</summary>
            public DateTime FkMissUntil;
            /// <summary>行数估算缓存（悬停 F3；60s TTL，失败不缓存）。</summary>
            public readonly Dictionary<string, long> RowEstimates = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, DateTime> RowEstimateAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>目录物化行预算（每库每 kind 组）：旧的默认预览帽 1000 行（面板 2026-10-30 已放开、
        /// 工具/元数据仍走默认预览）不够用——2019 大库（DemoErp 类 ERP）表数上千，
        /// (schema,name) 排序第 1000 行之后的表整段被截=
        /// FROM 位补全缺表（2026-10-25 用户实录 t_bomm_goodsmst 不在候选）。元数据查询
        /// quiet 不进结果区，20000 行 × 7 组的字符串量级毫不足道。</summary>
        public const int CatalogMaxRows = 20000;

        /// <summary>目录分组查询清单（kind → SQL，全部 2005+ 兼容视图）。
        /// 2026-10-24 用户实测两连坑后的定稿口径：**按组拆查询**——①大 UNION 单趟受物化上限
        /// 连坐：快照按 kind 字母序（func&lt;proc&lt;…&lt;table&lt;view），函数/存储过程多的库
        /// （HR 库常态）把预算吃光，字母序靠后的表/视图整组被截没=FROM 位永远看不到表；
        /// ②2008 无 sys.sequences 时单条 208 全灭。按组后：每组独立享 CatalogMaxRows 行预算、
        /// 单组失败只缺该组不连坐（表组失败才算目录失败）。</summary>
        public static List<KeyValuePair<string, string>> CatalogGroups(string db)
        {
            var d = SqlPaneState.QuoteId(db);
            return new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("table",
                    "SELECT s.name, t.name FROM " + d + ".sys.tables t JOIN " + d + ".sys.schemas s ON s.schema_id = t.schema_id WHERE t.type = 'U' ORDER BY s.name, t.name"),
                new KeyValuePair<string, string>("view",
                    "SELECT s.name, v.name FROM " + d + ".sys.views v JOIN " + d + ".sys.schemas s ON s.schema_id = v.schema_id ORDER BY s.name, v.name"),
                new KeyValuePair<string, string>("synonym",
                    "SELECT s.name, sy.name FROM " + d + ".sys.synonyms sy JOIN " + d + ".sys.schemas s ON s.schema_id = sy.schema_id ORDER BY s.name, sy.name"),
                new KeyValuePair<string, string>("proc",
                    "SELECT s.name, o.name FROM " + d + ".sys.objects o JOIN " + d + ".sys.schemas s ON s.schema_id = o.schema_id WHERE o.type IN ('P','PC') ORDER BY s.name, o.name"),
                new KeyValuePair<string, string>("func",
                    "SELECT s.name, o.name FROM " + d + ".sys.objects o JOIN " + d + ".sys.schemas s ON s.schema_id = o.schema_id WHERE o.type IN ('FN','FS') ORDER BY s.name, o.name"),
                new KeyValuePair<string, string>("tvf",
                    "SELECT s.name, o.name FROM " + d + ".sys.objects o JOIN " + d + ".sys.schemas s ON s.schema_id = o.schema_id WHERE o.type IN ('IF','TF','FT') ORDER BY s.name, o.name"),
            };
        }

        /// <summary>序列组（2012+ 才有 sys.sequences）——单独查询、失败静默：老版本没有序列是正常态
        /// 不算目录失败；权限不足等其它失败同样只缺这一组（核心组不受连坐）。</summary>
        public static string CatalogSequencesSql(string db)
        {
            var d = SqlPaneState.QuoteId(db);
            return "SELECT s.name, q.name FROM " + d + ".sys.sequences q JOIN " + d + ".sys.schemas s ON s.schema_id = q.schema_id ORDER BY s.name, q.name";
        }

        /// <summary>系统架构组：当前实例 sys / INFORMATION_SCHEMA 架构下的全部系统对象
        /// （版本准确——服务器自己报的清单；行 = {schema, name, type}）。当前库上下文执行
        /// （目录视图每库可见，系统对象集同一实例各库一致）。</summary>
        public static string CatalogSystemObjectsSql()
        {
            return "SELECT s.name, o.name, o.type FROM sys.all_objects o JOIN sys.schemas s ON s.schema_id = o.schema_id"
                 + " WHERE s.name IN ('sys','INFORMATION_SCHEMA') ORDER BY s.name, o.name";
        }

        /// <summary>sys.all_objects.type → 补全 Kind（字幕展示用；补全行为只看名+架构）。</summary>
        internal static string SystemKindOf(string type)
        {
            switch ((type ?? "").Trim())   // char(2) 尾随空格防御（"S "→"S"）
            {
                case "V": return "view";
                case "SN": return "synonym";
                case "P": case "PC": case "X": return "proc";
                case "FN": case "FS": case "AF": return "func";
                case "TF": case "IF": case "FT": return "tvf";
                case "S": case "IT": case "SQ": case "U": return "table";
                default: return "view";
            }
        }

        /// <summary>失败重试节流窗口：一次失败后至少隔这么久才重试（默认 3s）。</summary>
        public static readonly TimeSpan RetryThrottle = TimeSpan.FromSeconds(3);

        /// <summary>后台预拉对象快照（fire-and-forget 安全；quiet 忙时即返——下轮触发重试）。幂等；
        /// 失败后经节流窗（防 400ms 补全重触发风暴反复撞串行闸——用户 F5 会被"连接忙"挡住）。</summary>
        public Task EnsureObjectsAsync(string db)
        {
            if (string.IsNullOrEmpty(db)) return Task.FromResult(false);
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                if (c.ObjectsReady || c.Loading) return Task.FromResult(false);
                if (c.LastError != null && DateTime.UtcNow.Ticks - c.LastAttemptTicks < RetryThrottle.Ticks) return Task.FromResult(false);
                c.Loading = true;
                c.LastAttemptTicks = DateTime.UtcNow.Ticks;
            }
            return LoadObjectsAsync(db);
        }

        /// <summary>目录加载失败原因（提示行直读；null=未失败/已就绪）。</summary>
        public string GetLoadError(string db)
        {
            if (string.IsNullOrEmpty(db)) return null;
            lock (_lock)
            {
                DbCatalog c;
                return _dbs.TryGetValue(db, out c) ? c.LastError : null;
            }
        }

        private async Task LoadObjectsAsync(string db)
        {
            try
            {
                var objects = new List<CatalogObject>();
                bool truncated = false;
                bool tablesLoaded = false;   // 表组成功=目录就绪（FROM 位补全的核心组）
                string tableGroupError = null;
                foreach (var g in CatalogGroups(db))
                {
                    SqlBatchResult res = null;
                    try { res = await _state.QueryAsync(g.Value, 30, CatalogMaxRows).ConfigureAwait(false); }
                    catch { }
                    if (res != null && res.Ok)
                    {
                        foreach (var set in res.Sets)
                        {
                            truncated |= set.Truncated;
                            foreach (var r in set.Rows)
                                if (r.Count >= 2) objects.Add(new CatalogObject { Kind = g.Key, Schema = r[0], Name = r[1] });
                        }
                        if (g.Key == "table") tablesLoaded = true;
                    }
                    else if (g.Key == "table")
                    {
                        // 表组失败=目录失败（提示行亮原因）；其它组失败只缺该组不连坐
                        tableGroupError = res == null ? "查询异常"
                            : res.Cancelled ? "已取消"
                            : (string.IsNullOrEmpty(res.Error) ? "连接忙（串行闸被占用）" : res.Error);
                    }
                }
                // 序列组尽力而为（2012+）：失败静默
                try
                {
                    var seqRes = await _state.QueryAsync(CatalogSequencesSql(db), 15, CatalogMaxRows).ConfigureAwait(false);
                    if (seqRes.Ok)
                        foreach (var set in seqRes.Sets)
                            foreach (var r in set.Rows)
                                if (r.Count >= 2) objects.Add(new CatalogObject { Kind = "seq", Schema = r[0], Name = r[1] });
                }
                catch { }
                // 系统架构组（2026-10-26 用户裁定：查库取真集——不同版本 sys 目录视图集合不同，
                // 内置清单只是兜底）：sys.all_objects 里 schema ∈ (sys, INFORMATION_SCHEMA) 的
                // 对象，服务器返回的就是当前版本的真实元数据（2008 无 sequences 系、2019+
                // 有 dm_ 系等）。失败静默（引擎内置清单兜底）。
                try
                {
                    var sysRes = await _state.QueryAsync(CatalogSystemObjectsSql(), 15, CatalogMaxRows).ConfigureAwait(false);
                    if (sysRes.Ok)
                        foreach (var set in sysRes.Sets)
                            foreach (var r in set.Rows)
                                if (r.Count >= 3) objects.Add(new CatalogObject { Kind = SystemKindOf(r[2]), Schema = r[0], Name = r[1] });
                }
                catch { }
                lock (_lock)
                {
                    DbCatalog c;
                    if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                    if (tablesLoaded)
                    {
                        c.Objects = objects;
                        c.Truncated = truncated;
                        c.ObjectsReady = true;
                        c.LastError = null;
                    }
                    else
                    {
                        c.LastError = tableGroupError ?? "目录加载失败";
                    }
                    c.Loading = false;
                }
            }
            catch
            {
                lock (_lock)
                {
                    DbCatalog c;
                    if (_dbs.TryGetValue(db, out c)) c.Loading = false;
                }
            }
        }

        /// <summary>对象快照（未就绪返回空——调用方降级只出关键字）。</summary>
        public List<CatalogObject> GetObjects(string db)
        {
            if (string.IsNullOrEmpty(db)) return new List<CatalogObject>();
            lock (_lock)
            {
                DbCatalog c;
                return _dbs.TryGetValue(db, out c) && c.ObjectsReady ? c.Objects.ToList() : new List<CatalogObject>();
            }
        }

        /// <summary>目录是否就绪（含超限标记——弹窗可提示"目录超 1000 行已截断"）。</summary>
        public bool IsReady(string db, out bool truncated)
        {
            truncated = false;
            if (string.IsNullOrEmpty(db)) return false;
            lock (_lock)
            {
                DbCatalog c;
                if (_dbs.TryGetValue(db, out c)) { truncated = c.Truncated; return c.ObjectsReady; }
            }
            return false;
        }

        /// <summary>列查询失败的负缓存过期窗（2026-10-24 用户实测"a."列名永不出现根因之一：
        /// 一次"连接忙"就被永久负缓存=视为表不存在，之后再不重查）。忙碌/取消不入负缓存。</summary>
        internal static TimeSpan ColumnMissExpiry = TimeSpan.FromSeconds(5);

        /// <summary>
        /// 单表列名（懒缓存；#/@ 前缀对象=目录外，直接空）。**忙碌/取消返回 null（可重试）**；
        /// 真失败入带过期的负缓存（同 key 过期窗内不再撞闸），成功缓存（类型元数据同缓存，
        /// 经 TryGetColumnTypes 取）。
        /// </summary>
        public async Task<List<string>> GetColumnsAsync(string db, string schema, string table)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(table)) return null;
            if (table.StartsWith("#") || table.StartsWith("@")) return new List<string>();   // 临时表/表变量列不可知
            var key = (schema ?? "") + "." + table;
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                List<SqlColumnMeta> metas;
                if (c.Columns.TryGetValue(key, out metas)) return NamesOf(metas);
                DateTime missUntil;
                if (c.ColumnMissesUntil.TryGetValue(key, out missUntil))
                {
                    if (DateTime.UtcNow < missUntil) return new List<string>();
                    c.ColumnMissesUntil.Remove(key);   // 过期——允许重查
                }
                if (c.Loading) return null;   // 串行闸被对象快照占用——下轮再试
            }
            var sql = SqlPaneState.ColumnsSql(db, schema ?? "dbo", table);
            var res = TestQuery != null ? TestQuery(sql, null)
                : await _state.QueryAsync(sql, 15, SqlCatalogCache.CatalogMaxRows).ConfigureAwait(false);
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                if (res.Ok)
                {
                    // 行 = {name, type, null, default, identity, pk, computed, remarks}（越列防假造行——
                    // 缺位=未知；新列只在尾部追加，前六位顺序与旧消费方一致）
                    var metas = res.Sets.SelectMany(s => s.Rows).Where(r => r.Count > 0)
                        .Select(r => new SqlColumnMeta
                        {
                            Name = r[0],
                            Type = r.Count > 1 ? r[1] : null,
                            Null = r.Count > 2 ? r[2] : null,
                            Default = r.Count > 3 ? r[3] : null,
                            Identity = r.Count > 4 && r[4] == "IDENTITY",
                            Pk = r.Count > 5 && r[5] == "PK",
                            Computed = r.Count > 6 && r[6] == "1",
                            Remarks = r.Count > 7 && !string.IsNullOrEmpty(r[7]) ? r[7] : null,
                        })
                        .ToList();
                    c.Columns[key] = metas;
                    return NamesOf(metas);
                }
                // 忙碌/取消：可重试（null），绝不污染负缓存
                if (res.Cancelled) return null;
                if (!string.IsNullOrEmpty(res.Error) && res.Error.StartsWith("连接忙", StringComparison.Ordinal)) return null;
                c.ColumnMissesUntil[key] = DateTime.UtcNow.Add(ColumnMissExpiry);   // 真失败：短窗负缓存防反复撞闸
                return new List<string>();
            }
        }

        private static List<string> NamesOf(List<SqlColumnMeta> metas)
        {
            var names = new List<string>(metas.Count);
            foreach (var m in metas) names.Add(m.Name);
            return names;
        }

        /// <summary>同步窥视列缓存（弹窗触发路径用）：命中返回列；未命中/未就绪返回 null
        /// （调用方应 PrefetchColumns 后择机重触发）。#/@ 前缀返回空清单（负缓存语义）。</summary>
        public List<string> TryGetColumns(string db, string schema, string table)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(table)) return null;
            if (table.StartsWith("#") || table.StartsWith("@")) return new List<string>();
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) return null;
                List<SqlColumnMeta> metas;
                return c.Columns.TryGetValue((schema ?? "") + "." + table, out metas) ? NamesOf(metas) : null;
            }
        }

        /// <summary>同步窥视列元数据缓存（弹窗副标题/悬停提示用）：命中返回列元数据清单（含
        /// 类型/NULL性/默认值/IDENTITY/主键）；未命中返回 null（与 TryGetColumns 同 key 同缓存）。</summary>
        public List<SqlColumnMeta> TryGetColumnMetas(string db, string schema, string table)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(table)) return null;
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) return null;
                List<SqlColumnMeta> metas;
                return c.Columns.TryGetValue((schema ?? "") + "." + table, out metas) ? metas : null;
            }
        }

        // ── 过程/函数参数缓存（参数提示 S2，2026-10-27 §2.2——列缓存同款三件套 + 三态纪律）──

        /// <summary>测试缝（无库回放）：非 null 时按 (sql, pars) 回放 SqlBatchResult（SqlMetaTools.TestQuery
        /// 先例——成功路径无真库可测，经它假造）。</summary>
        internal static Func<string, List<SqlParameter>, SqlBatchResult> TestQuery;

        /// <summary>同步窥视参数缓存（弹窗触发路径用）：**三态**——null=未就绪（调用方 Prefetch
        /// 后择机重评）；空清单=零参过程（弹「（无参数）」）；非空=正常构建签名。#/@ 前缀返回
        /// 空清单（负缓存语义，列款照抄）。</summary>
        public List<SqlParameterMeta> TryGetParameters(string db, string schema, string name)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(name)) return null;
            if (name.StartsWith("#") || name.StartsWith("@")) return new List<SqlParameterMeta>();
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) return null;
                List<SqlParameterMeta> metas;
                return c.Params.TryGetValue((schema ?? "") + "." + name, out metas) ? metas : null;
            }
        }

        /// <summary>拉参数进缓存（懒加载）。忙碌/取消返回 null（可重试）；真失败入 5s 负缓存并返回
        /// 空清单；**成功 0 行也写缓存**（零参过程——严禁 Count&gt;0 才写，否则零参永不入缓存=
        /// Prefetch 无限重发+「（无参数）」永不出现）。查询走 SqlPaneState.ParametersSql
        /// （OBJECT_ID(@p0) 参数化）。</summary>
        public async Task<List<SqlParameterMeta>> GetParametersAsync(string db, string schema, string name)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(name)) return null;
            if (name.StartsWith("#") || name.StartsWith("@")) return new List<SqlParameterMeta>();
            var key = (schema ?? "") + "." + name;
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                List<SqlParameterMeta> cached;
                if (c.Params.TryGetValue(key, out cached)) return cached;
                DateTime missUntil;
                if (c.ParamMissesUntil.TryGetValue(key, out missUntil))
                {
                    if (DateTime.UtcNow < missUntil) return new List<SqlParameterMeta>();
                    c.ParamMissesUntil.Remove(key);
                }
                if (c.Loading) return null;   // 串行闸被对象快照占用——下轮再试
            }
            var sql = SqlPaneState.ParametersSql(db);
            var pars = SqlPaneState.ParameterParams(schema, name);
            var res = TestQuery != null ? TestQuery(sql, pars)
                : await _state.QueryAsync(sql, 15, 512, pars).ConfigureAwait(false);
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                if (res.Ok)
                {
                    // 行 = {name, type, out, ret}（越列防假造行——缺位=未知）
                    var metas = res.Sets.SelectMany(s => s.Rows).Where(r => r.Count > 0)
                        .Select(r => new SqlParameterMeta
                        {
                            Name = r[0],
                            Type = r.Count > 1 ? r[1] : null,
                            Out = r.Count > 2 ? r[2] : null,
                            IsReturn = r.Count > 3 && r[3] == "RET",
                        })
                        .ToList();
                    c.Params[key] = metas;   // 零参（空清单）同样入缓存——三态纪律
                    return metas;
                }
                // 忙碌/取消：可重试（null），绝不污染负缓存（列款载重行照抄）
                if (res.Cancelled) return null;
                if (!string.IsNullOrEmpty(res.Error) && res.Error.StartsWith("连接忙", StringComparison.Ordinal)) return null;
                c.ParamMissesUntil[key] = DateTime.UtcNow.Add(ColumnMissExpiry);
                return new List<SqlParameterMeta>();
            }
        }

        /// <summary>预拉参数进缓存（fire-and-forget：失败静默）。</summary>
        public async void PrefetchParameters(string db, string schema, string name)
        {
            try { await GetParametersAsync(db, schema, name).ConfigureAwait(false); } catch { }
        }

        /// <summary>目录按名反查对象（参数提示 §1.3 免拷贝查找——GetObjects 每键 ToList 全量
        /// 拷贝的代价不得进参数链；ResolveSchema 同款锁内线性扫）。未就绪/未命中返回 null。</summary>
        public CatalogObject FindCatalogObject(string db, string name)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(name)) return null;
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c) || !c.ObjectsReady) return null;
                return c.Objects.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));
            }
        }

        /// <summary>目录反查对象真实架构（无架构限定的表名拉列时用——此前默认猜 dbo，
        /// 表在其它架构下 OBJECT_ID 落空=查空列表。OrdinalIgnoreCase）。未命中返回 null。</summary>
        public string ResolveSchema(string db, string table)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(table)) return null;
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c) || !c.ObjectsReady) return null;
                var hit = c.Objects.FirstOrDefault(o => string.Equals(o.Name, table, StringComparison.OrdinalIgnoreCase));
                return hit != null ? hit.Schema : null;
            }
        }

        /// <summary>预拉列进缓存（不等待结果语义：失败静默，下次按需重走懒拉/负缓存窗后重查）。</summary>
        public async void PrefetchColumns(string db, string schema, string table)
        {
            try { await GetColumnsAsync(db, schema, table).ConfigureAwait(false); } catch { }
        }

        // ── 全库外键（补全增强 F1，2026-11-07）──

        /// <summary>FK 失败负缓存窗口（Busy/Cancelled 不写——沿用列缓存口径）。</summary>
        internal static TimeSpan FkMissExpiry = TimeSpan.FromSeconds(5);

        /// <summary>后台预拉全库外键（懒加载：joinOn 评估/表悬停时触发）。独立单飞，
        /// 不占用对象/列共用的 Loading（否则 FK 窗口内列加载全返「连接忙」）。</summary>
        public Task EnsureForeignKeysAsync(string db)
        {
            if (string.IsNullOrEmpty(db)) return Task.FromResult(false);
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                if (c.FkReady || c.FkLoading) return Task.FromResult(false);
                if (c.FkMissUntil > DateTime.UtcNow) return Task.FromResult(false);
                c.FkLoading = true;
                c.FkLastAttemptTicks = DateTime.UtcNow.Ticks;
            }
            return LoadForeignKeysAsync(db);
        }

        private async Task LoadForeignKeysAsync(string db)
        {
            try
            {
                var sql = SqlPaneState.ForeignKeysAllSql(db);
                SqlBatchResult res = TestQuery != null ? TestQuery(sql, null)
                    : await _state.QueryAsync(sql, 5, CatalogMaxRows).ConfigureAwait(false);
                lock (_lock)
                {
                    DbCatalog c;
                    if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                    if (res.Ok)
                    {
                        bool truncated = res.Sets.Any(s => s.Truncated);
                        var rows = res.Sets.SelectMany(s => s.Rows).ToList();
                        var list = new List<SqlForeignKeyMeta>();
                        SqlForeignKeyMeta cur = null;
                        string curId = null;
                        foreach (var r in rows)
                        {
                            if (r.Count < 8) continue;
                            string id = r[0];
                            if (!string.Equals(id, curId, StringComparison.Ordinal))
                            {
                                cur = new SqlForeignKeyMeta
                                {
                                    Name = r[1], Schema = r[2], Table = r[3], RefSchema = r[4], RefTable = r[5],
                                    OnDelete = r.Count > 8 ? r[8] : null,
                                    OnUpdate = r.Count > 9 ? r[9] : null,
                                    Disabled = r.Count > 10 && r[10] == "1",
                                };
                                list.Add(cur);
                                curId = id;
                            }
                            cur.Pairs.Add(new SqlForeignKeyPair { Column = r[6], RefColumn = r[7] });
                        }
                        // 截断=末组可能缺列——整组丢弃（按 object_id 分组，不按 FK 名：名只在 schema 内唯一）
                        if (truncated && list.Count > 0) list.RemoveAt(list.Count - 1);
                        c.ForeignKeys = list;
                        c.ForeignKeysByTable.Clear();
                        foreach (var fk in list)
                        {
                            AddForeignKeyIndex(c, fk.Schema, fk.Table, fk);
                            if (!string.Equals(fk.Schema + "." + fk.Table, fk.RefSchema + "." + fk.RefTable, StringComparison.OrdinalIgnoreCase))
                                AddForeignKeyIndex(c, fk.RefSchema, fk.RefTable, fk);
                        }
                        c.FkTruncated = truncated;
                        c.FkReady = true;
                    }
                    else if (!res.Cancelled
                        && (string.IsNullOrEmpty(res.Error) || !res.Error.StartsWith("连接忙", StringComparison.Ordinal)))
                    {
                        c.FkMissUntil = DateTime.UtcNow.Add(FkMissExpiry);
                    }
                    c.FkLoading = false;
                }
            }
            catch
            {
                lock (_lock)
                {
                    DbCatalog c;
                    if (_dbs.TryGetValue(db, out c)) c.FkLoading = false;
                }
            }
        }

        private static void AddForeignKeyIndex(DbCatalog c, string schema, string table, SqlForeignKeyMeta fk)
        {
            var key = (schema ?? "") + "." + table;
            List<SqlForeignKeyMeta> lst;
            if (!c.ForeignKeysByTable.TryGetValue(key, out lst))
            {
                lst = new List<SqlForeignKeyMeta>();
                c.ForeignKeysByTable[key] = lst;
            }
            lst.Add(fk);
        }

        /// <summary>全库外键是否就绪（truncated=结果被行帽截断，末组已丢弃）。</summary>
        public bool IsForeignKeysReady(string db, out bool truncated)
        {
            truncated = false;
            if (string.IsNullOrEmpty(db)) return false;
            lock (_lock)
            {
                DbCatalog c;
                if (_dbs.TryGetValue(db, out c)) { truncated = c.FkTruncated; return c.FkReady; }
            }
            return false;
        }

        /// <summary>全库外键清单（未就绪=空；返回缓存引用——只整体替换不原地改，调用方只读）。</summary>
        public List<SqlForeignKeyMeta> GetForeignKeys(string db)
        {
            if (string.IsNullOrEmpty(db)) return new List<SqlForeignKeyMeta>();
            lock (_lock)
            {
                DbCatalog c;
                return _dbs.TryGetValue(db, out c) && c.FkReady ? c.ForeignKeys : new List<SqlForeignKeyMeta>();
            }
        }

        /// <summary>某表的全部外键（双向：子表/父表都在索引内）。schema 空时按表名扫描索引。</summary>
        public List<SqlForeignKeyMeta> GetForeignKeysFor(string db, string schema, string table)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(table)) return new List<SqlForeignKeyMeta>();
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c) || !c.FkReady) return new List<SqlForeignKeyMeta>();
                if (!string.IsNullOrEmpty(schema))
                {
                    List<SqlForeignKeyMeta> hit;
                    return c.ForeignKeysByTable.TryGetValue(schema + "." + table, out hit)
                        ? hit : new List<SqlForeignKeyMeta>();
                }
                foreach (var kv in c.ForeignKeysByTable)
                {
                    int dot = kv.Key.IndexOf('.');
                    if (dot >= 0 && string.Equals(kv.Key.Substring(dot + 1), table, StringComparison.OrdinalIgnoreCase))
                        return kv.Value;
                }
                return new List<SqlForeignKeyMeta>();
            }
        }

        // ── 行数估算（悬停 F3；内存缓存 60s，失败不缓存）──

        internal static TimeSpan RowEstimateTtl = TimeSpan.FromSeconds(60);

        /// <summary>同步窥视行数（TTL 内命中；未命中 null——调用方异步拉取）。</summary>
        public long? TryGetRowEstimate(string db, string schema, string table)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(table)) return null;
            var key = (schema ?? "") + "." + table;
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) return null;
                DateTime at;
                if (!c.RowEstimateAt.TryGetValue(key, out at) || DateTime.UtcNow - at > RowEstimateTtl) return null;
                long n;
                return c.RowEstimates.TryGetValue(key, out n) ? n : (long?)null;
            }
        }

        /// <summary>懒拉行数估算（超时 3s；Busy/失败返回 null 不缓存；仅悬停消费，不参与补全）。</summary>
        public async Task<long?> GetRowEstimateAsync(string db, string schema, string table)
        {
            if (string.IsNullOrEmpty(db) || string.IsNullOrEmpty(table)) return null;
            if (table.StartsWith("#") || table.StartsWith("@")) return null;
            var peek = TryGetRowEstimate(db, schema, table);
            if (peek.HasValue) return peek;
            var key = (schema ?? "") + "." + table;
            try
            {
                var sql = SqlPaneState.RowEstimateSql(db, schema ?? "dbo", table);
                SqlBatchResult res = TestQuery != null ? TestQuery(sql, null)
                    : await _state.QueryAsync(sql, 3, 8).ConfigureAwait(false);
                if (res.Ok)
                {
                    var v = res.Sets.SelectMany(s => s.Rows).Where(r => r.Count > 0).Select(r => r[0]).FirstOrDefault();
                    long n;
                    if (long.TryParse(v, out n))
                    {
                        lock (_lock)
                        {
                            DbCatalog c;
                            if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                            c.RowEstimates[key] = n;
                            c.RowEstimateAt[key] = DateTime.UtcNow;
                        }
                        return n;
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>全失效（连接/断开/切库/树刷新四处入口调用）。列缓存与负缓存一起清。</summary>
        public void InvalidateAll()
        {
            lock (_lock) _dbs.Clear();
        }

        // ── 测试钩子（无库灌入）──

        /// <summary>测试专用：直接灌对象快照（绕过查询）。</summary>
        internal void TestSeedObjects(string db, List<CatalogObject> objects, bool truncated = false)
        {
            lock (_lock)
            {
                var c = new DbCatalog { Objects = objects, ObjectsReady = true, Truncated = truncated };
                _dbs[db] = c;
            }
        }

        /// <summary>测试专用：直接灌列元数据（type 可 null=未知，走旧"表名 · 列"副标题）。</summary>
        internal void TestSeedColumns(string db, string schema, string table, List<SqlColumnMeta> cols)
        {
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                c.Columns[(schema ?? "") + "." + table] = cols;
            }
        }

        /// <summary>测试专用：直接灌参数元数据（参数提示三态断言用——空清单即「零参」态）。</summary>
        internal void TestSeedParameters(string db, string schema, string name, List<SqlParameterMeta> pars)
        {
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                c.Params[(schema ?? "") + "." + name] = pars;
            }
        }

        /// <summary>测试专用：直接灌全库外键（含按表索引，行为与查询加载一致）。</summary>
        internal void TestSeedForeignKeys(string db, List<SqlForeignKeyMeta> fks, bool truncated = false)
        {
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                c.ForeignKeys = fks ?? new List<SqlForeignKeyMeta>();
                c.ForeignKeysByTable.Clear();
                foreach (var fk in c.ForeignKeys)
                {
                    AddForeignKeyIndex(c, fk.Schema, fk.Table, fk);
                    if (!string.Equals(fk.Schema + "." + fk.Table, fk.RefSchema + "." + fk.RefTable, StringComparison.OrdinalIgnoreCase))
                        AddForeignKeyIndex(c, fk.RefSchema, fk.RefTable, fk);
                }
                c.FkReady = true;
                c.FkTruncated = truncated;
            }
        }

        /// <summary>测试专用：直接灌行数估算（悬停断言用）。</summary>
        internal void TestSeedRowEstimate(string db, string schema, string table, long rows)
        {
            lock (_lock)
            {
                DbCatalog c;
                if (!_dbs.TryGetValue(db, out c)) { c = new DbCatalog(); _dbs[db] = c; }
                var key = (schema ?? "") + "." + table;
                c.RowEstimates[key] = rows;
                c.RowEstimateAt[key] = DateTime.UtcNow;
            }
        }
    }
}

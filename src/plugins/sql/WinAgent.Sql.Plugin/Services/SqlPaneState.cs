using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WinAgent.Sql.Plugin
{
    /// <summary>一个结果集（已按面板上限物化）。字符串化格子，UI 与 LLM 格式化各自截断。
    /// SpillFile 非空=本集全量已单遍落盘 CSV（工具路径大结果泄洪——预览帽内存+全量文件，
    /// sql_result_page 按页读，2026-10-27）。</summary>
    public sealed class SqlResultSet
    {
        public List<string> Columns = new List<string>();
        public List<List<string>> Rows = new List<List<string>>();
        public bool Truncated;
        public long TotalRows;
        /// <summary>全量落盘文件（null=未落盘/小结果）。TotalRows 此时为精确全量行数。</summary>
        public string SpillFile;
    }

    /// <summary>一次批次执行的结果（面板与 sql_* 工具共用管道产出）。</summary>
    public sealed class SqlBatchResult
    {
        public bool Ok;
        public bool Cancelled;
        /// <summary>本批次是否回显到面板结果区（调用方 echo 参数；面板回显总闸仍须开——
        /// 回显=面板开关∧调用参数，2026-10-24 用户裁定界面与源头双控）。</summary>
        public bool Echo = true;
        public string Error;
        public List<SqlResultSet> Sets = new List<SqlResultSet>();
        public List<string> Messages = new List<string>();
        public long ElapsedMs;
        /// <summary>受影响行数（2026-11-06 执行历史）：SqlDataReader.RecordsAffected **批次累计值**，
        /// ExecuteCore 在 do/while 后单次赋值（"UPDATE a(3);UPDATE b(5)" 逐位读到 3、8——循环后取值
        /// 即全批总数 8，逐结果集累加会得 11 重复计数）。-1=纯 SELECT/SET NOCOUNT ON（无 DML 信息）。</summary>
        public long RecordsAffected;

        public static SqlBatchResult Fail(string error) { return new SqlBatchResult { Ok = false, Error = error }; }

        public static SqlBatchResult Busy(string busySummary, string sql)
        {
            var head = string.IsNullOrEmpty(sql) ? "" : FirstLine(sql, 80);
            var what = !string.IsNullOrEmpty(busySummary) ? busySummary
                : (head.Length > 0 ? head : "正在建立连接或执行其它操作");
            return new SqlBatchResult
            {
                Ok = false,
                Error = "连接忙：当前正在执行「" + what + "」——请先等待完成或取消，再重试。",
            };
        }

        internal static string FirstLine(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var t = s.Trim();
            var nl = t.IndexOfAny(new[] { '\r', '\n' });
            if (nl >= 0) t = t.Substring(0, nl);
            return t.Length <= max ? t : t.Substring(0, max) + "…";
        }
    }

    /// <summary>面板计划页渲染快照（v4 §2.1：专用 _planVersion 键控——与结果通道正交）。</summary>
    public sealed class SqlPlanView
    {
        public SqlPlanKind Kind;
        public string Sql;
        public long ElapsedMs;
        public List<string> PlanDocs = new List<string>();
        public bool Truncated;
    }

    /// <summary>连接请求（面板连接栏读取后构造）。</summary>
    public sealed class SqlConnectRequest
    {
        public string Server;
        public string Database;
        public bool IntegratedAuth;
        public string User;
        public string Password;
        public bool RememberPassword;
        /// <summary>发起连接的档案显示名（端点名，2026-10-30 用户裁定：路径栏显示它而非裸
        /// 服务器地址）。空=无档案的临时连接，面板回落显示 Server。</summary>
        public string ProfileName;
    }

    /// <summary>状态快照（锁内拷贝出的纯数据；工具线程只读它，不触任何 UI 对象）。</summary>
    public sealed class SqlPaneSnapshot
    {
        public bool PanelOpen;
        public bool Connected;
        public bool ConnectionBroken;
        public bool Busy;
        public string BusySummary = "";
        public string Server = "";
        public string Database = "";
        public string User = "";
        /// <summary>连接所来自档案的显示名（端点名）；空=临时连接，显示回落 Server。</summary>
        public string ProfileName = "";
        public bool IntegratedAuth;
        public string LastError = "";
        public string EditorText = "";
        public int SelStart, SelLength;
        public string LastSql = "";
        public bool LastOk;
        public string LastErrorSummary = "";
        public long LastElapsedMs;
        public int ResultVersion;
        /// <summary>计划页版本（v4 §2.1：独立单调键——面板按此拉 LastPlan，与 ResultVersion 正交）。</summary>
        public int PlanVersion;
    }

    /// <summary>
    /// SQL 工作台共享状态服务（方案 v2 §2.1）：SqlPane（UI 线程）与 sql_* 工具（agent worker
    /// 线程）之间唯一的交换面——全字段锁保护纯数据；事件锁外触发（先拷 handler，防订阅方
    /// 同步 marshal 回来死锁）。AI 与用户共享同一 SqlConnection 会话（#temp/会话 SET 双向
    /// 可见=卖点），同一连接不允许并发命令 → SemaphoreSlim(1,1) 串行闸，忙时立即返回不排队。
    /// 可实例化 + static Default 给生产用（测试 new 新实例互不污染）。
    /// 物化：面板手动执行不设行上限（UnlimitedRows，2026-10-30 用户裁定「结果不要有 1000 条上限」）；
    /// 工具/元数据查询默认 MaxRows=1000 行预览护栏（工具路径全量单遍落盘可翻页）；格帽 2000 字符。
    /// partial：计划抓取通道（CapturePlanAsync，三期 v3 §2）在 SqlPaneState.PlanCapture.cs。
    /// </summary>
    public sealed partial class SqlPaneState
    {
        /// <summary>默认行预算（工具/元数据查询的内存预览护栏）。面板手动执行传 UnlimitedRows。</summary>
        public const int MaxRows = 1000;
        /// <summary>不设行上限（面板 F5/执行：结果区全量物化，用户裁定 2026-10-30）。</summary>
        public const int UnlimitedRows = int.MaxValue;
        public const int MaxCellChars = 2000;
        /// <summary>格帽哨兵：整值回传面（对象定义/备注等经 meta 查询与「查看定义」装载）传此值，
        /// Materialize 不削格。此前传 SpillCellMaxChars(64KB) 仍是削——135K 字符的存储过程定义被
        /// 无声截成 65536+"…"=65537 字符进编辑器与落盘「全文」，后半段凭空消失（2026-10-29 用户实录：
        /// PKQ_ProcessDayReport 断在 M12，LLM 被迫 SUBSTRING 手工分块 8 趟补救）。</summary>
        public const int NoCellClamp = int.MaxValue;
        public const int ConnectTimeoutSeconds = 15;

        // 2026-10-29 每页签独立连接：Default = 全局当前会话（=活动页签，SwapDefault 维护）；
        // 工具可经 Scope() 在本执行上下文内临时指向任一页签（AI 指定 tab 执行/回写）。
        // 运行时全部"调用时读 Default"，作用域经 ExecutionContext 流进 Task.Run 续体。
        private static SqlPaneState _globalDefault = new SqlPaneState();
        private static readonly AsyncLocal<SqlPaneState> _scoped = new AsyncLocal<SqlPaneState>();

        /// <summary>当前会话：作用域覆盖优先（SqlTabRegistry 按 tab 参数设置），否则全局活动页签。
        /// SwapDefault 只换引用不动连接（每实例自持闸/连接）；页签切换=UI 线程换全局指向。</summary>
        public static SqlPaneState Default
        {
            get { var s = _scoped.Value; return s ?? _globalDefault; }
        }

        /// <summary>换全局当前会话（null 拒绝）。UI 线程调用（页签激活）；工具在 worker 读 Default。</summary>
        internal static void SwapDefault(SqlPaneState s)
        {
            if (s == null) return;
            _globalDefault = s;
        }

        /// <summary>把 Default 在本执行上下文（含 await/Task.Run 续体）内指向指定会话；
        /// Dispose 还原上一层（支持嵌套）。s==null=空操作。</summary>
        internal static IDisposable Scope(SqlPaneState s)
        {
            if (s == null) return EmptyScope.Instance;
            var prev = _scoped.Value;
            _scoped.Value = s;
            return new ScopeToken(prev);
        }

        private sealed class ScopeToken : IDisposable
        {
            private readonly SqlPaneState _prev;
            private bool _disposed;
            public ScopeToken(SqlPaneState prev) { _prev = prev; }
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _scoped.Value = _prev;
            }
        }

        private sealed class EmptyScope : IDisposable
        {
            public static readonly EmptyScope Instance = new EmptyScope();
            public void Dispose() { }
        }

        /// <summary>会话目录缓存（v4 §4.2 评审 P0：缓存随会话走——每实例自持，跨服务器同名库天然隔离；
        /// static SqlCatalogCache.Default 转发到这里）。</summary>
        public SqlCatalogCache Catalog { get; private set; }

        private readonly object _lock = new object();
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        private bool _panelOpen;
        private bool _connected;
        private bool _broken;
        private bool _busy;
        private string _busySummary = "";
        private string _server = "", _database = "", _user = "";
        private string _profileName = "";   // 端点名（路径栏显示；切库不清——同一端点）
        private bool _integrated;
        private string _lastError = "";
        private SqlConnection _conn;
        /// <summary>本会话自己的连接串（含凭据，仅内存；PersistSecurityInfo=false 只剥开连接后的
        /// 回显，不剥这里的原串）。供断线原样重连；Reset/Disconnect 清空。任何路径不回显。</summary>
        private string _connString;
        private SqlCommand _inFlight;
        private int _resultVersion;
        private string _editorText = "";
        private int _selStart, _selLength;
        private string _lastSql = "";
        private bool _lastOk;
        private string _lastErrorSummary = "";
        private long _lastElapsedMs;
        private SqlBatchResult _lastBatch;
        // 计划通道（v4 §2.1）：专用版本键——写入与结果结算同锁同闸（评审架构 P1：防 Reset 竞态僵尸计划）
        private SqlPlanView _lastPlan;
        private int _planVersion;

        /// <summary>状态变化（连接/结果/忙闲）。任意线程触发，锁外；订阅方自行 marshal。</summary>
        public event Action<SqlPaneSnapshot> Changed;
        /// <summary>工具写回编辑器（sql_set_editor）。任意线程触发，锁外。</summary>
        public event Action<string> EditorChanged;

        // ── 快照与面板生命周期 ──

        public SqlPaneState()
        {
            Catalog = new SqlCatalogCache(this);
        }

        public SqlPaneSnapshot Snapshot()
        {
            lock (_lock)
            {
                return new SqlPaneSnapshot
                {
                    PanelOpen = _panelOpen,
                    Connected = _connected,
                    ConnectionBroken = _broken,
                    Busy = _busy,
                    BusySummary = _busySummary,
                    Server = _server,
                    Database = _database,
                    User = _user,
                    ProfileName = _profileName,
                    IntegratedAuth = _integrated,
                    LastError = _lastError,
                    EditorText = _editorText,
                    SelStart = _selStart,
                    SelLength = _selLength,
                    LastSql = _lastSql,
                    LastOk = _lastOk,
                    LastErrorSummary = _lastErrorSummary,
                    LastElapsedMs = _lastElapsedMs,
                    ResultVersion = _resultVersion,
                    PlanVersion = _planVersion,
                };
            }
        }

        public void SetPanelOpen(bool open)
        {
            lock (_lock) _panelOpen = open;
            RaiseChanged();
        }

        /// <summary>面板关闭/窗口退出善后（幂等）：取消在途（版本作废所有在途回写）、断开连接、
        /// 清最近结果；编辑器文本保留（重开页签不丢用户草稿）。计划外调用（面板仍开着）不发生——
        /// 调用方是 SqlPane.Shutdown/CloseSideTab/Closed 善后。</summary>
        public void Reset()
        {
            lock (_lock)
            {
                _resultVersion++;   // 在途 RunBatch 收尾的版本校验全部失配 → 不再回写 LastResult
                var cmd = _inFlight;
                if (cmd != null) { try { cmd.Cancel(); } catch { } }
            }
            var conn = _conn;
            _conn = null;
            lock (_lock)
            {
                _connected = false;
                _broken = false;
                _busy = false;
                _busySummary = "";
                _server = ""; _database = ""; _user = "";
                _profileName = "";
                _integrated = false;
                _connString = null;
                _lastSql = ""; _lastOk = false; _lastErrorSummary = ""; _lastElapsedMs = 0; _lastBatch = null;
                _lastPlan = null; _planVersion++;   // 计划页作废（防僵尸计划刷进重开面板——评审架构 P1）
                _inFlight = null;
            }
            if (conn != null) { try { conn.Dispose(); } catch { } }
            RaiseChanged();
        }

        // ── 编辑器（UI 线程写快照；工具线程读快照——规避 TextBox 线程亲缘）──

        public void SetEditor(string text, int selStart, int selLength)
        {
            lock (_lock)
            {
                _editorText = text ?? "";
                _selStart = selStart;
                _selLength = selLength;
            }
        }

        /// <summary>sql_set_editor 写回（工具线程调用）：更新快照 + 锁外触发 EditorChanged
        /// （UI 订阅方 marshal 到 Dispatcher 做真替换与高亮）。面板未开也接受（草稿保留）。</summary>
        public void SetEditorFromTool(string text)
        {
            lock (_lock)
            {
                _editorText = text ?? "";
                _selStart = 0;
                _selLength = 0;
            }
            var h = EditorChanged;
            if (h != null) { try { h(_editorText); } catch { } }
        }

        /// <summary>sql_edit_editor 行级写回（工具线程调用，2026-10-28）：与 SetEditorFromTool 同构，
        /// 但选区落在编辑区域（快照/面板定位改动处）；面板未开也接受（草稿保留）。</summary>
        public void EditEditorFromTool(string text, int selStart, int selLength)
        {
            lock (_lock)
            {
                _editorText = text ?? "";
                _selStart = selStart;
                _selLength = selLength;
            }
            var h = EditorChanged;
            if (h != null) { try { h(_editorText); } catch { } }
        }

        // ── 连接 ──

        /// <summary>连接目标是否命中会话（身份 = 服务器 + 数据库 + 认证方式 [+ SQL 认证用户]；
        /// 档案库空 = 通配——不指定初始目录连的是服务器默认库，本身没有库身份）。数据库必须参与
        /// 身份比对：同服务器同用户连另一个库是新会话——旧逻辑只比服务器+用户，重连把已连的旧连接
        /// Dispose 顶掉，面板退化为单连接（2026-10-27 用户实录）。Windows 认证比 IntegratedAuth
        /// 标志而非用户串（快照 User=DOMAIN\我，档案无 User 字符串，直接比对恒不中）。</summary>
        internal static bool MatchesProfile(SqlPaneSnapshot snap, SqlProfile p)
        {
            if (p == null || !snap.Connected) return false;
            if (!string.Equals(snap.Server, p.Server ?? "", StringComparison.OrdinalIgnoreCase)) return false;
            var pDb = (p.Database ?? "").Trim();
            if (pDb.Length > 0 && !string.Equals(snap.Database ?? "", pDb, StringComparison.OrdinalIgnoreCase)) return false;
            if (p.IntegratedAuth) return snap.IntegratedAuth;
            return !snap.IntegratedAuth
                && string.Equals(snap.User ?? "", (p.User ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>建立连接（面板连接按钮；同走串行闸与后台线程——命名实例/Browser UDP 丢包时
        /// 真实等待可达 15–45s，不允许冻 UI）。成功后 _connected 置位；失败如实回错误文本。
        /// PersistSecurityInfo=false（Open 后 ConnectionString 剥密码）；Encrypt=false（TDS
        /// 登录包恒加密，这只是登录后数据不加密——方案 v2 §2.3 口径）。</summary>
        public async Task<SqlBatchResult> ConnectAsync(SqlConnectRequest req, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(req?.Server))
                return SqlBatchResult.Fail("服务器不能为空。");
            if (!await _gate.WaitAsync(0).ConfigureAwait(false))
                return SqlBatchResult.Busy(_busySummary, null);

            SqlConnection conn = null;
            try
            {
                var b = new SqlConnectionStringBuilder
                {
                    DataSource = req.Server.Trim(),
                    IntegratedSecurity = req.IntegratedAuth,
                    PersistSecurityInfo = false,
                    ConnectTimeout = ConnectTimeoutSeconds,
                    Encrypt = false,
                };
                if (!req.IntegratedAuth)
                {
                    // 用户名必填；密码允许留空（2026-10-23 用户裁定：数据库可能真没有密码——
                    // 空密码登录是合法场景，空白 Password 走 "Password=;" 连接串原样发送）
                    if (string.IsNullOrEmpty(req.User))
                        return SqlBatchResult.Fail("SQL 认证需要用户名（密码可留空）。");
                    b.UserID = req.User.Trim();
                    b.Password = req.Password ?? "";
                }
                if (!string.IsNullOrWhiteSpace(req.Database)) b.InitialCatalog = req.Database.Trim();

                conn = new SqlConnection(b.ConnectionString);
                await Task.Run(() => conn.Open(), ct).ConfigureAwait(false);

                // 换新连接：旧连接释放（若上一连接还活着）
                SqlConnection old;
                lock (_lock)
                {
                    old = _conn;
                    _conn = conn;
                    _connected = true;
                    _broken = false;
                    _lastError = "";
                    _server = req.Server.Trim();
                    _database = conn.Database ?? "";
                    _user = req.IntegratedAuth ? (Environment.UserDomainName + "\\" + Environment.UserName) : (req.User ?? "").Trim();
                    _profileName = (req.ProfileName ?? "").Trim();
                    _integrated = req.IntegratedAuth;
                    _connString = b.ConnectionString;
                }
                if (old != null && !ReferenceEquals(old, conn)) { try { old.Dispose(); } catch { } }
                RaiseChanged();
                return new SqlBatchResult { Ok = true };
            }
            catch (Exception ex)
            {
                if (conn != null) { try { conn.Dispose(); } catch { } }
                if (ct.IsCancellationRequested) return new SqlBatchResult { Cancelled = true };
                var msg = FormatSqlException(ex);
                lock (_lock) _lastError = msg;
                RaiseChanged();
                return SqlBatchResult.Fail(msg);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>断线原样重连（sql_reconnect 工具，2026-11-11）：只用本会话自己上次的连接串
        /// 与当前库——不读档案、不接受新目标，守住「工具永不自动连接档案」不变式。换新连接即
        /// 新服务器会话（#temp/会话 SET 丢失）。手动断开/面板善后已清连接串 → 返回可行动文案，
        /// 由用户在面板重连；任何路径不回显连接串。</summary>
        public async Task<SqlBatchResult> ReconnectAsync(CancellationToken ct)
        {
            string cs;
            lock (_lock)
            {
                if (!_connected || _connString == null)
                    return SqlBatchResult.Fail("没有可恢复的连接（面板未连接或已手动断开）。请用户在右栏 SQL 页签重新连接。");
                var b = new SqlConnectionStringBuilder(_connString);
                if (!string.IsNullOrEmpty(_database)) b.InitialCatalog = _database;
                cs = b.ConnectionString;
            }
            if (!await _gate.WaitAsync(0).ConfigureAwait(false))
                return SqlBatchResult.Busy(_busySummary, null);

            SqlConnection conn = null;
            try
            {
                conn = new SqlConnection(cs);
                await Task.Run(() => conn.Open(), ct).ConfigureAwait(false);
                SqlConnection old;
                lock (_lock)
                {
                    old = _conn;
                    _conn = conn;
                    _connected = true;
                    _broken = false;
                    _lastError = "";
                    _database = conn.Database ?? _database;
                    _connString = cs;
                }
                if (old != null && !ReferenceEquals(old, conn)) { try { old.Dispose(); } catch { } }
                Catalog.InvalidateAll();   // 新会话：目录/补全/悬停缓存全部失效
                RaiseChanged();
                return new SqlBatchResult { Ok = true };
            }
            catch (Exception ex)
            {
                if (conn != null) { try { conn.Dispose(); } catch { } }
                if (ct.IsCancellationRequested) return new SqlBatchResult { Cancelled = true };
                var msg = FormatSqlException(ex);
                lock (_lock) { _broken = true; _lastError = msg; }
                RaiseChanged();
                return SqlBatchResult.Fail(msg);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>断开（面板断开按钮）。执行中拒绝（先取消）。幂等。</summary>
        public string Disconnect()
        {
            if (!_gate.Wait(0))
                return "执行中，请先取消再断开。";
            try
            {
                lock (_lock)
                {
                    _resultVersion++;
                    var cmd = _inFlight;
                    if (cmd != null) { try { cmd.Cancel(); } catch { } }
                }
                var conn = _conn;
                _conn = null;
                lock (_lock)
                {
                    _connected = false;
                    _broken = false;
                    _server = ""; _database = ""; _user = "";
                    _profileName = "";
                    _connString = null;
                }
                if (conn != null) { try { conn.Dispose(); } catch { } }
                RaiseChanged();
                return null;
            }
            finally { _gate.Release(); }
        }

        /// <summary>切换当前数据库（面板数据库下拉）。Chang­eDatabase 走后台线程（可能触网）。</summary>
        public async Task<string> ChangeDatabaseAsync(string database)
        {
            SqlConnection conn;
            lock (_lock) conn = _conn;
            if (conn == null) return "未连接。";
            if (!await _gate.WaitAsync(0).ConfigureAwait(false))
                return "连接忙，请稍后再切换。";
            try
            {
                var err = await Task.Run<string>(() =>
                {
                    try { conn.ChangeDatabase(database); return null; }
                    catch (Exception ex) { return FormatSqlException(ex); }
                }).ConfigureAwait(false);
                if (err == null)
                {
                    lock (_lock) { _database = database; _broken = false; }
                    RaiseChanged();
                }
                return err;
            }
            finally { _gate.Release(); }
        }

        /// <summary>枚举服务器上的数据库（连接栏/树懒加载；quiet 走当前连接，不打扰结果区）。</summary>
        public async Task<List<string>> ListDatabasesAsync()
        {
            var res = await RunBatchAsync("SELECT name FROM sys.databases ORDER BY name", 15, CancellationToken.None, quiet: true).ConfigureAwait(false);
            if (!res.Ok) return new List<string>();
            return res.Sets.SelectMany(s => s.Rows).Select(r => r.Count > 0 ? r[0] : null).Where(x => !string.IsNullOrEmpty(x)).ToList();
        }

        // ── 树懒加载查询（VS Code mssql 式左栏，2026-10-23 用户裁定四组，2026-10-29 定序：表/视图/可编程性/同义词）──
        // 全部 3-part naming（[db].sys.*）——跨库查询不改变共享连接的会话数据库；
        // 标识符一律 QuoteId 括号转义（"]"→"]]"），OBJECT_ID 字面量同规则、无单引号注入面。

        /// <summary>SQL 标识符括号转义（"]"→"]]"）。</summary>
        public static string QuoteId(string id)
        {
            return "[" + (id ?? "").Replace("]", "]]") + "]";
        }

        /// <summary>OBJECT_ID 三段式字面量（转义安全）。</summary>
        private static string ObjId(string db, string schema, string table)
        {
            return "OBJECT_ID(N'" + QuoteId(db) + "." + QuoteId(schema) + "." + QuoteId(table) + "')";
        }

        /// <summary>通用 quiet 查询（树懒加载用：同闸同连接同取消链，不结算结果版本）。
        /// maxRows=物化行上限（目录快照等元数据查询用大预算——默认 MaxRows=1000 是结果区
        /// 渲染护栏，2019 大库（DemoErp 类 ERP）表数上千，默认预算按 (schema,name) 排序截掉
        /// 第 1000 行之后的表=FROM 位补全缺表，2026-10-25 用户实录）。
        /// parameters（三期 v3 §0.2 注入双轨）：字符串字面量上下文一律 SqlParameter 参数化——
        /// 工具入参（对象名/pattern/实体名）永不手拼 N'…'。
        /// maxCellChars（2026-10-29 三次根因修复）：meta 工具内部查询/查看定义传 NoCellClamp
        /// 完全不削格（定义/备注整值回传——2000 帽曾把定义削残致翻页空转，64KB 宽帽仍把 135K
        /// 存储过程削成 65537 字符进编辑器/落盘「全文」，后半段凭空消失）。</summary>
        public Task<SqlBatchResult> QueryAsync(string sql, int timeoutSeconds = 20, int maxRows = MaxRows, List<SqlParameter> parameters = null, int? maxCellChars = null)
        {
            return RunBatchAsync(sql, timeoutSeconds, System.Threading.CancellationToken.None, quiet: true, maxRows: maxRows, parameters: parameters, maxCellChars: maxCellChars);
        }

        public static string TablesSql(string db)
        {
            var d = QuoteId(db);
            return "SELECT s.name, t.name FROM " + d + ".sys.tables t JOIN " + d
                 + ".sys.schemas s ON s.schema_id = t.schema_id WHERE t.type = 'U' ORDER BY s.name, t.name";
        }

        public static string ViewsSql(string db)
        {
            var d = QuoteId(db);
            return "SELECT s.name, v.name FROM " + d + ".sys.views v JOIN " + d
                 + ".sys.schemas s ON s.schema_id = v.schema_id ORDER BY s.name, v.name";
        }

        /// <summary>行 = {schema, synonym, base_object_name}。</summary>
        public static string SynonymsSql(string db)
        {
            var d = QuoteId(db);
            return "SELECT s.name, sy.name, sy.base_object_name FROM " + d + ".sys.synonyms sy JOIN " + d
                 + ".sys.schemas s ON s.schema_id = sy.schema_id ORDER BY s.name, sy.name";
        }

        public static string ProcsSql(string db)
        {
            var d = QuoteId(db);
            return "SELECT s.name, o.name FROM " + d + ".sys.objects o JOIN " + d
                 + ".sys.schemas s ON s.schema_id = o.schema_id WHERE o.type IN ('P','PC') ORDER BY s.name, o.name";
        }

        /// <summary>标量函数（SQL/CLR）。行 = {schema, name}。</summary>
        public static string ScalarFuncsSql(string db)
        {
            var d = QuoteId(db);
            return "SELECT s.name, o.name FROM " + d + ".sys.objects o JOIN " + d
                 + ".sys.schemas s ON s.schema_id = o.schema_id WHERE o.type IN ('FN','FS') ORDER BY s.name, o.name";
        }

        /// <summary>表值函数（内联/多语句/CLR）。行 = {schema, name}。</summary>
        public static string TableFuncsSql(string db)
        {
            var d = QuoteId(db);
            return "SELECT s.name, o.name FROM " + d + ".sys.objects o JOIN " + d
                 + ".sys.schemas s ON s.schema_id = o.schema_id WHERE o.type IN ('IF','TF','FT') ORDER BY s.name, o.name";
        }

        public static string SequencesSql(string db)
        {
            var d = QuoteId(db);
            return "SELECT s.name, q.name FROM " + d + ".sys.sequences q JOIN " + d
                 + ".sys.schemas s ON s.schema_id = q.schema_id ORDER BY s.name, q.name";
        }

        /// <summary>表/视图的列。行 = {column, type, null, default, identity, pk, computed, remarks}——
        /// type 完整形如 varchar(10)/nvarchar(max)/decimal(18,2)（2026-10-24 用户需求：列提示显示
        /// 数据类型 + NULL/NOT NULL/默认值等属性，参考 SQL Prompt 悬停全量/dbForge 行内紧凑两式）；
        /// 视图全部 2005+ 兼容（2008 实测库安全），别名类型显示自身名。
        /// computed/remarks（2026-11-07 补全增强 F3 悬停）：**尾部追加，前六位顺序永不改**——
        /// 缓存与树均按位置解析，前置插列会让旧消费方整体错位（审核 P0-3）。computed 用
        /// '1'/NULL 字符串而非 bit（Convert.ToString(true)="True"，既有解析口径不认）。</summary>
        public static string ColumnsSql(string db, string schema, string table)
        {
            var d = QuoteId(db);
            return "SELECT c.name, tp.name + CASE "
                 + "WHEN tp.name IN ('varchar','char','varbinary','binary') THEN '(' + CASE WHEN c.max_length = -1 THEN 'max' ELSE CONVERT(varchar(10), c.max_length) END + ')' "
                 + "WHEN tp.name IN ('nvarchar','nchar') THEN '(' + CASE WHEN c.max_length = -1 THEN 'max' ELSE CONVERT(varchar(10), c.max_length / 2) END + ')' "
                 + "WHEN tp.name IN ('decimal','numeric') THEN '(' + CONVERT(varchar(10), c.precision) + ',' + CONVERT(varchar(10), c.scale) + ')' "
                 + "WHEN tp.name IN ('datetime2','time','datetimeoffset') THEN '(' + CONVERT(varchar(10), c.scale) + ')' "
                 + "ELSE '' END, "
                 + "CASE WHEN c.is_nullable = 1 THEN 'NULL' ELSE 'NOT NULL' END, "
                 + "dc.definition, "
                 + "CASE WHEN c.is_identity = 1 THEN 'IDENTITY' ELSE NULL END, "
                 + "CASE WHEN EXISTS (SELECT 1 FROM " + d + ".sys.index_columns ic "
                 + "JOIN " + d + ".sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id "
                 + "JOIN " + d + ".sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id AND kc.type = 'PK' "
                 + "WHERE ic.object_id = c.object_id AND ic.column_id = c.column_id) THEN 'PK' ELSE NULL END, "
                 + "CASE WHEN c.is_computed = 1 THEN '1' ELSE NULL END, "
                 + "CAST(ep.value AS nvarchar(4000)) "
                 + "FROM " + d + ".sys.columns c JOIN " + d + ".sys.types tp ON tp.user_type_id = c.user_type_id "
                 + "LEFT JOIN " + d + ".sys.default_constraints dc ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id "
                 + "LEFT JOIN " + d + ".sys.extended_properties ep ON ep.class = 1 AND ep.major_id = c.object_id "
                 + "AND ep.minor_id = c.column_id AND ep.name = 'MS_Description' "
                 + "WHERE c.object_id = " + ObjId(db, schema, table) + " ORDER BY c.column_id";
        }

        /// <summary>全库外键（补全增强 F1）：行 = {fk.object_id, fk.name, 子表schema, 子表, 父表schema,
        /// 父表, 子列, 父列, ON DELETE 动作, ON UPDATE 动作, disabled('1'/NULL)}。
        /// **按 fk.object_id + constraint_column_id 排序，消费端按 object_id 分组**——FK 名只在
        /// schema 内唯一，按名分组会把两张表的同名约束拼成假复合键（审核 P0-4）。</summary>
        public static string ForeignKeysAllSql(string db)
        {
            var d = QuoteId(db);
            return "SELECT fk.object_id, fk.name, ps.name, pt.name, rs.name, rt.name,"
                 + " pc.name, rc.name, fk.delete_referential_action_desc, fk.update_referential_action_desc,"
                 + " CASE WHEN fk.is_disabled = 1 THEN '1' ELSE NULL END"
                 + " FROM " + d + ".sys.foreign_keys fk"
                 + " JOIN " + d + ".sys.tables pt ON pt.object_id = fk.parent_object_id"
                 + " JOIN " + d + ".sys.schemas ps ON ps.schema_id = pt.schema_id"
                 + " JOIN " + d + ".sys.tables rt ON rt.object_id = fk.referenced_object_id"
                 + " JOIN " + d + ".sys.schemas rs ON rs.schema_id = rt.schema_id"
                 + " JOIN " + d + ".sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id"
                 + " JOIN " + d + ".sys.columns pc ON pc.object_id = pt.object_id AND pc.column_id = fkc.parent_column_id"
                 + " JOIN " + d + ".sys.columns rc ON rc.object_id = rt.object_id AND rc.column_id = fkc.referenced_column_id"
                 + " ORDER BY fk.object_id, fkc.constraint_column_id";
        }

        /// <summary>行数估算（悬停 F3；仅内存缓存 60s TTL）：sys.partitions 的堆/聚集索引行数和。
        /// 权限不足/视图按 0 行处理（显示层失败不显示行数行）。</summary>
        public static string RowEstimateSql(string db, string schema, string table)
        {
            var d = QuoteId(db);
            return "SELECT CONVERT(varchar(30), ISNULL(SUM(p.rows), 0)) FROM " + d + ".sys.partitions p"
                 + " WHERE p.object_id = " + ObjId(db, schema, table) + " AND p.index_id IN (0,1)";
        }

        /// <summary>过程/函数参数签名（参数提示 S2，2026-10-27 实施方案 §2.1）。行 = {name, type,
        /// out, ret}——ret='RET' 标记标量函数返回值行（parameter_id=0 且空名——微软文档口径），
        /// 显示层 exec/call 两态都跳过该行（call 位转「→ 返回 type」尾注）。**OBJECT_ID(@p0)
        /// 参数化**（评审 SQL P1-1：值经 SqlParameter 承载，含 ' 的标识符无害——ObjId 的 N'…'
        /// 字面量拼接对 [o'brien] 类名有注入缝，且 schema 可能来自目录反查值）。</summary>
        public static string ParametersSql(string db)
        {
            var d = QuoteId(db);
            return "SELECT p.name, tp.name + CASE"
                 + SqlMetaTools.TypeShapeCase("p")
                 + " END,"
                 + " CASE WHEN p.is_output = 1 THEN 'OUT' ELSE NULL END,"
                 + " CASE WHEN p.parameter_id = 0 AND p.name = '' THEN 'RET' ELSE NULL END"
                 + " FROM " + d + ".sys.parameters p JOIN " + d + ".sys.types tp ON tp.user_type_id = p.user_type_id"
                 + " WHERE p.object_id = OBJECT_ID(@p0) ORDER BY p.parameter_id";
        }

        /// <summary>ParametersSql 的 @p0 参数值（QuoteId 段拼接——含 ' 的标识符也安全；无架构=
        /// 一段名交服务器按默认架构解析，有架构=二段名精确）。</summary>
        public static List<SqlParameter> ParameterParams(string schema, string name)
        {
            var v = string.IsNullOrEmpty(schema) ? QuoteId(name) : QuoteId(schema) + "." + QuoteId(name);
            return new List<SqlParameter> { new SqlParameter("@p0", v) };
        }

        /// <summary>探测 @p0 参数值三段版（查看定义 §2，评审 P0-2/P1-5）：OBJECT_ID 标量按**会话
        /// 当前库**解析二段名——树跨库浏览（会话库≠节点库）时二段名必落空假「未找到」；恒 3-part
        /// 与会话库无关（同库也无害）。段逐个 QuoteId（含 ' 的标识符安全）；空段省略。</summary>
        public static List<SqlParameter> ParameterParams(string db, string schema, string name)
        {
            var sb = new System.Text.StringBuilder();
            if (!string.IsNullOrEmpty(db)) sb.Append(QuoteId(db)).Append('.');
            if (!string.IsNullOrEmpty(schema)) sb.Append(QuoteId(schema)).Append('.');
            sb.Append(QuoteId(name));
            return new List<SqlParameter> { new SqlParameter("@p0", sb.ToString()) };
        }

        /// <summary>主键/唯一键 + 外键合并。行 = {name, type_desc}。</summary>
        public static string KeysSql(string db, string schema, string table)
        {
            var d = QuoteId(db);
            var oid = ObjId(db, schema, table);
            return "SELECT kc.name, kc.type_desc FROM " + d + ".sys.key_constraints kc WHERE kc.parent_object_id = " + oid
                 + " AND kc.type IN ('PK','UQ') UNION ALL SELECT fk.name, 'FOREIGN KEY' FROM " + d
                 + ".sys.foreign_keys fk WHERE fk.parent_object_id = " + oid + " ORDER BY 1";
        }

        /// <summary>索引（不含堆 NULL 名）。行 = {name, type_desc}。</summary>
        public static string IndexesSql(string db, string schema, string table)
        {
            var d = QuoteId(db);
            return "SELECT i.name, i.type_desc FROM " + d + ".sys.indexes i WHERE i.object_id = "
                 + ObjId(db, schema, table) + " AND i.name IS NOT NULL ORDER BY i.name";
        }

        /// <summary>表级 DML 触发器。行 = {name, type_desc}。</summary>
        public static string TriggersSql(string db, string schema, string table)
        {
            var d = QuoteId(db);
            return "SELECT t.name, t.type_desc FROM " + d + ".sys.triggers t WHERE t.parent_id = "
                 + ObjId(db, schema, table) + " ORDER BY t.name";
        }

        /// <summary>枚举库下的用户表：行 = {schema, table}。</summary>
        public Task<SqlBatchResult> ListTablesAsync(string database)
        {
            return QueryAsync(TablesSql(database));
        }

        /// <summary>枚举表的列：行 = {column, type}。</summary>
        public Task<SqlBatchResult> ListColumnsAsync(string database, string schema, string table)
        {
            return QueryAsync(ColumnsSql(database, schema, table));
        }

        // ── 批次执行（面板 F5 与 sql_query/sql_execute 共用单一入口）──

        /// <summary>
        /// 执行一个 T-SQL 批次。timeoutSeconds=0 表示不限（面板手动执行；SqlCommand 语义 0=无限）。
        /// ct 统一映射 cmd.Cancel（面板取消按钮/工具超时同链）；取消后的 SqlException 与
        /// OperationCanceledException 都按"用户取消"收尾。收尾时版本校验（Reset/断开已发生 →
        /// 不回写 LastResult，防僵尸结果刷进重开的新面板）。
        /// quiet=true（树懒加载等辅助查询）：走同一串行闸/连接/取消链，但**不结算 LastBatch/
        /// 不推进结果版本**——展开树节点不会打掉用户结果区里刚跑出来的查询结果。
        /// echo=false（工具调用的源头控制，2026-10-24）：照常结算/推进版本（sql_get_state 可见），
        /// 但批次标记 Echo=false——面板渲染闸据此跳过本批（面板回显总闸仍须开：回显=总闸∧本参数）。
        /// 执行历史（2026-11-06）：quiet=false 且版本结算成功即记一条（来源 historySource——面板 F5
        /// 默认 User，sql_query/sql_execute 显式传 Ai）；本地预检失败（空语句/未连接/闸忙）不记。
        /// </summary>
        public async Task<SqlBatchResult> RunBatchAsync(string sql, int timeoutSeconds, CancellationToken ct, bool quiet = false, bool echo = true, int maxRows = MaxRows, List<SqlParameter> parameters = null, bool spill = false, int? maxCellChars = null, SqlHistorySource historySource = SqlHistorySource.User)
        {
            if (string.IsNullOrWhiteSpace(sql)) return SqlBatchResult.Fail("空语句。");
            if (!await _gate.WaitAsync(0).ConfigureAwait(false))
                return SqlBatchResult.Busy(_busySummary, sql);

            SqlConnection conn;
            int v0;
            lock (_lock)
            {
                conn = _conn;
                v0 = _resultVersion;
                if (!_connected || conn == null)
                {
                    _gate.Release();
                    return SqlBatchResult.Fail("SQL 面板未连接：请在右栏 SQL 页签建立连接后再执行。");
                }
                _busy = true;
                _busySummary = SqlBatchResult.FirstLine(sql, 80);
            }
            RaiseChanged();

            var res = new SqlBatchResult();
            var sw = Stopwatch.StartNew();
            var messages = new List<string>();
            try
            {
                await Task.Run(() => ExecuteCore(conn, sql, timeoutSeconds, ct, messages, res, maxRows, parameters, spill, maxCellChars), ct).ConfigureAwait(false);
                res.Ok = true;
            }
            catch (OperationCanceledException) { res.Cancelled = true; }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) { res.Cancelled = true; }   // Cancel() 引发的 SqlException 依取消收尾
                else
                {
                    res.Error = FormatSqlException(ex, sql);
                    // 后台元数据预拉（quiet）失败不置断线：机会性 I/O 的失败不代表会话已死
                    // （目录缓存有自己的节流/负缓存），真断链由下一条前台批确认。
                    if (!quiet && MarksConnectionBroken(ex, conn.State))
                    {
                        lock (_lock) { _broken = true; _lastError = res.Error; }
                    }
                }
            }
            finally
            {
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                bool recordHistory = false;
                string histServer = null, histDatabase = null;
                lock (_lock)
                {
                    _busy = false;
                    _busySummary = "";
                    if (!quiet && _resultVersion == v0)   // 版本未变才结算（Reset/断开在途发生 → 丢弃）
                    {
                        _lastSql = sql;
                        _lastOk = res.Ok;
                        _lastErrorSummary = res.Cancelled ? "" : (res.Error ?? "");
                        _lastElapsedMs = res.ElapsedMs;
                        res.Echo = echo;
                        _lastBatch = res;   // 面板渲染拉模型用（版本键控）
                        _resultVersion++;   // 2026-10-24 修：结算即推进版本——此前只在 Reset/断开变，
                                             // 面板的版本键控重渲染等不到新版本=工具执行结果从未真正
                                             // 同步进面板（手动 F5 直渲染掩盖了该 bug）
                        recordHistory = true;   // 执行历史（2026-11-06）：与结果结算同口径（版本未变才算真落地）
                        histServer = _server;
                        histDatabase = _database;
                    }
                }
                _gate.Release();
                // 执行历史埋点：必须处在 lock(_lock) 与 _gate 之外——SqlHistoryService 内部的写盘 I/O
                // 绝不能占会话锁（否则每条历史的落盘会卡住 Snapshot/CancelInFlight/在途批次收尾竞争者）；
                // Record 自身全 catch 静默降级（历史写失败不影响执行结算路径）。
                if (recordHistory)
                    SqlHistoryService.RecordBatch(sql, res, histServer, histDatabase, historySource);
            }
            RaiseChanged();
            return res;
        }

        /// <summary>最近一次批次完整结果（面板渲染工具执行的结果用；随版本结算/清空）。</summary>
        public SqlBatchResult LastBatch
        {
            get { lock (_lock) return _lastBatch; }
        }

        /// <summary>探针：模拟 RunBatchAsync 收尾结算（无连接路径——测试注入批次后切页签
        /// 重挂/版本键控断言用；LastBatch 落位+版本推进同口径）。不上报：BeginInvoke 排队的
        /// 渲染 action 会跨测试残留（后续用例 Pump 时操作已废弃的面板 → 逻辑树枚举中变更）。</summary>
        internal void GuiTestSettleBatch(SqlBatchResult res, string sql)
        {
            lock (_lock)
            {
                _lastSql = sql;
                _lastOk = res.Ok;
                _lastErrorSummary = res.Cancelled ? "" : (res.Error ?? "");
                _lastElapsedMs = res.ElapsedMs;
                res.Echo = true;
                _lastBatch = res;
                _resultVersion++;
            }
        }

        /// <summary>最近一次计划抓取（面板计划页拉取用；null=无）。随 _planVersion 键控结算/作废。</summary>
        public SqlPlanView LastPlan
        {
            get { lock (_lock) return _lastPlan; }
        }

        /// <summary>计划页版本（独立单调键——与 ResultVersion 正交，v4 §2.1）。</summary>
        public int PlanVersion
        {
            get { lock (_lock) return _planVersion; }
        }

        private void ExecuteCore(SqlConnection conn, string sql, int timeoutSeconds, CancellationToken ct,
            List<string> messages, SqlBatchResult res, int maxRows, List<SqlParameter> parameters = null, bool spill = false,
            int? maxCellChars = null)
        {
            var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeoutSeconds };
            if (parameters != null && parameters.Count > 0) cmd.Parameters.AddRange(parameters.ToArray());
            lock (_lock) _inFlight = cmd;
            var reg = ct.Register(() => { try { cmd.Cancel(); } catch { } });
            SqlInfoMessageEventHandler onInfo = (s, e) => { lock (messages) messages.Add(e.Message); };
            conn.InfoMessage += onInfo;
            try
            {
                using (var rd = cmd.ExecuteReader())
                {
                    int setIndex = 0;
                    bool anyAffected = false;
                    do
                    {
                        if (rd.FieldCount > 0)
                        {
                            setIndex++;
                            res.Sets.Add(Materialize(rd, setIndex, maxRows,
                                spill ? SqlResultSpill.NewPath("s" + setIndex) : null,
                                maxCellChars ?? MaxCellChars));
                        }
                        else
                        {
                            var n = rd.RecordsAffected;
                            if (n >= 0) { messages.Add("(" + n + " 行受影响)"); anyAffected = true; }
                        }
                    } while (rd.NextResult());
                    // 纯写批次（无结果集）个别驱动在关闭后才报 RecordsAffected
                    if (res.Sets.Count == 0 && !anyAffected && rd.RecordsAffected >= 0)
                        messages.Add("(" + rd.RecordsAffected + " 行受影响)");
                    // 受影响行数（执行历史）：批次累计口径——循环结束后单次赋值（见 SqlBatchResult.RecordsAffected 注）
                    res.RecordsAffected = rd.RecordsAffected;
                }
            }
            finally
            {
                reg.Dispose();
                conn.InfoMessage -= onInfo;
                lock (_lock) _inFlight = null;
            }
        }

        /// <summary>物化一个结果集（ IDataReader 入参可假造——单测无需真库；maxRows=行上限，
        /// 越限置 Truncated 并标注完整行数在服务器上）。</summary>
        internal static SqlResultSet Materialize(System.Data.IDataReader rd, int setIndex, int maxRows)
        {
            return Materialize(rd, setIndex, maxRows, null);
        }

        /// <summary>物化+可选单遍全量落盘（spillPath 非 null）：内存仍帽 maxRows×maxCellChars（预览），
        /// CSV 收全量行（SpillCellMaxChars 宽帽，DBNull→空串）；未超预览帽且无格被截的小结果落盘即删
        /// （SpillFile 留空）——超行帽或任一格被截（2026-10-27 根因修复：单行 14K 定义预览必截、
        /// 落盘即删，全量数据凭空消失）留 SpillFile=路径、TotalRows=精确全量。取值口径与预览一致
        /// （Convert.ToString 当前文化）。异常路径删半档不残留。
        /// maxCellChars（2026-10-29 三次根因修复）：格帽可调——meta 工具内部查询/查看定义传
        /// NoCellClamp 不削（int.MaxValue=永不进 Substring 分支），面板/工具预览维持 2000 格帽；
        /// 否则定义/备注在源头就被 2000 削掉，翻页逻辑全在残文本上空转（用户实录：「总行数 59」）。</summary>
        internal static SqlResultSet Materialize(System.Data.IDataReader rd, int setIndex, int maxRows, string spillPath, int maxCellChars = MaxCellChars)
        {
            var set = new SqlResultSet();
            bool anyCellClamped = false;
            for (int i = 0; i < rd.FieldCount; i++)
            {
                var name = rd.GetName(i);
                if (string.IsNullOrEmpty(name)) name = "(无列名)";
                // 重名列去重（DataTable/DataGrid 与多结果集会撞名）
                var baseName = name; int dup = 2;
                while (set.Columns.Contains(name)) { name = baseName + " (" + dup + ")"; dup++; }
                set.Columns.Add(name);
            }
            var spill = spillPath == null ? null : new SqlResultSpill.Writer(spillPath);
            try
            {
                if (spill != null) spill.WriteHeader(set.Columns);
                while (rd.Read())
                {
                    set.TotalRows++;
                    if (spill != null)
                    {
                        var full = new List<string>(rd.FieldCount);
                        for (int i = 0; i < rd.FieldCount; i++)
                            full.Add(rd.IsDBNull(i) ? "" : Convert.ToString(rd.GetValue(i)));
                        spill.WriteRow(full);
                    }
                    if (set.Rows.Count >= maxRows)
                    {
                        set.Truncated = true;
                        if (spill == null) break;   // 无落盘=到帽即停（面板路径不白读）
                        continue;                   // 落盘继续收全量——内存预览不再加行
                    }
                    var row = new List<string>(rd.FieldCount);
                    for (int i = 0; i < rd.FieldCount; i++)
                    {
                        var v = rd.IsDBNull(i) ? "NULL" : Convert.ToString(rd.GetValue(i));
                        if (v != null && v.Length > maxCellChars)
                        {
                            v = v.Substring(0, maxCellChars) + "…";
                            anyCellClamped = true;
                        }
                        row.Add(v);
                    }
                    set.Rows.Add(row);
                }
            }
            catch
            {
                if (spill != null) spill.Dispose();   // 半档删净再抛
                throw;
            }
            if (spill != null)
            {
                bool keep = set.TotalRows > maxRows || anyCellClamped;
                spill.Close(keep);
                if (keep) set.SpillFile = spill.Path_;
            }
            return set;
        }

        // ── 错误格式化（评审安全 P1-5：永不回显 ConnectionString / ex.ToString()）──

        /// <summary>SqlException 逐错误 Number/LineNumber/Message；其它异常只取 Message。
        /// 任何路径不外泄连接串（PersistSecurityInfo=false 下 Open 后本就剥密码）。</summary>
        public static string FormatSqlException(Exception ex)
        {
            return FormatSqlException(ex, null);
        }

        /// <summary>带批次行摘录版（2026-10-28）：批文本在手时，"(行 N)" 后附该行内容截断——
        /// "行 229 列名无效"直接能看到"行 229 是什么"，省一次回读定位。按行号去重、最多摘
        /// 2 行（多错误刷屏防护）；行号超出批文本范围不摘。</summary>
        public static string FormatSqlException(Exception ex, string batchSql)
        {
            var se = ex as SqlException;
            if (se == null) return ex.Message ?? ex.GetType().Name;
            var srcLines = string.IsNullOrEmpty(batchSql) ? null : batchSql.Replace("\r\n", "\n").Split('\n');
            var quotedLines = new HashSet<int>();
            var sb = new System.Text.StringBuilder();
            foreach (SqlError e in se.Errors)
            {
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append("SQL 错误 ").Append(e.Number);
                if (e.LineNumber > 0)
                {
                    sb.Append(" (行 ").Append(e.LineNumber).Append(")");
                    if (srcLines != null && e.LineNumber >= 1 && e.LineNumber <= srcLines.Length
                        && quotedLines.Count < 2 && quotedLines.Add(e.LineNumber))
                    {
                        var one = (srcLines[e.LineNumber - 1] ?? "").Trim();
                        if (one.Length > 80) one = one.Substring(0, 80) + "…";
                        if (one.Length > 0) sb.Append(" [").Append(e.LineNumber).Append("| ").Append(one).Append("]");
                    }
                }
                sb.Append(": ").Append(e.Message);
            }
            return sb.Length == 0 ? (se.Message ?? "SQL 异常") : sb.ToString();
        }

        /// <summary>致命连接错误族（网络断/登录失败——后续调用直接引导重连，不自动重试）。
        /// 注意 -2（Timeout expired）语义上是"命令超时"而非必然断链：是否置 _broken 还要看
        /// 连接对象状态，见 MarksConnectionBroken。</summary>
        public static bool IsFatal(SqlException ex)
        {
            if (ex.Class >= 20) return true;
            switch (ex.Number)
            {
                case 232: case 233: case 10053: case 10054: case 10060: case -2:   // 网络断/超时
                case 64: case 121:                                                  // 网络名不可用/信号灯超时（VPN/网卡切换常见）
                case 18456: case 4060:                                              // 登录失败/打不开库
                    return true;
                default: return false;
            }
        }

        /// <summary>该执行异常是否应把会话标记为断线。核心判据是连接对象自己的状态：SqlClient
        /// 认定连接已死时（网络断/协议层致命错误）State 会变 Broken/Closed；-2 只是命令超时，
        /// attention 正常收尾后连接仍 Open——不能因一次超时把整个页签打成"已断开"（2026-11-11
        /// 用户实录「有时候会断开数据库连接」：置位后所有工具拒跑且无法自愈，只能手动重连）。
        /// State 仍 Open 但错误号属于断网族时，仍按致命处理。</summary>
        internal static bool MarksConnectionBroken(Exception ex, System.Data.ConnectionState state)
        {
            if (state == System.Data.ConnectionState.Broken || state == System.Data.ConnectionState.Closed)
                return true;
            var se = ex as SqlException;
            if (se == null) return false;
            if (se.Number == -2) return false;   // 命令超时：连接仍 Open = 语句失败，不是会话断
            return IsFatal(se);
        }

        /// <summary>面板「取消」：直接取消在途命令（RunBatch 的 ct 注册与这里双保险）。</summary>
        public void CancelInFlight()
        {
            lock (_lock)
            {
                var cmd = _inFlight;
                if (cmd != null) { try { cmd.Cancel(); } catch { } }
            }
        }

        private void RaiseChanged()
        {
            var h = Changed;
            if (h == null) return;
            SqlPaneSnapshot snap = null;
            try { snap = Snapshot(); } catch { }
            if (snap != null) { try { h(snap); } catch { } }
        }

        // ── 测试钩子（SDK 单测无库验证闸/版本语义）──

        /// <summary>测试专用：占住串行闸（返回 null=已被占）。用完 Dispose 归还。</summary>
        internal IDisposable TestHoldGate()
        {
            if (!_gate.Wait(0)) return null;
            return new GateReleaser(_gate);
        }

        /// <summary>测试专用：版本推进（模拟 Reset 的版本作废语义）。</summary>
        internal void TestBumpVersion() { lock (_lock) _resultVersion++; }

        /// <summary>测试专用：伪装已连接（构造未 Open 的 SqlConnection——不触网；RunBatchAsync
        /// 会真跑到 ExecuteCore 的"连接未打开"异常路径，覆盖闸/结算/忙复位全链）。</summary>
        internal void TestMarkConnected(string server, string db, string user, string profileName = null)
        {
            lock (_lock)
            {
                _connected = true;
                _broken = false;
                _server = server;
                _database = db;
                _user = user;
                _profileName = profileName ?? "";
                if (_conn == null)
                    _conn = new SqlConnection(new SqlConnectionStringBuilder
                    {
                        DataSource = server,
                        IntegratedSecurity = true,
                        ConnectTimeout = 1,
                    }.ConnectionString);
            }
        }

        /// <summary>测试专用：模拟一次非 quiet 批结算（写 LastSql/_lastBatch 并推进版本——
        /// RunBatchAsync 真路径需连接；sql_result_read 无库直测用）。</summary>
        internal void TestSettleBatch(string sql, SqlBatchResult res)
        {
            lock (_lock)
            {
                _lastSql = sql ?? "";
                _lastOk = res.Ok;
                _lastErrorSummary = res.Cancelled ? "" : (res.Error ?? "");
                _lastElapsedMs = res.ElapsedMs;
                _lastBatch = res;
                _resultVersion++;
            }
        }

        /// <summary>测试专用：模拟计划通道结算（写 _lastPlan 并推进计划版本——
        /// CapturePlanAsync 真路径需连接；sql_plan_read 无库直测用）。</summary>
        internal void TestSettlePlan(SqlPlanView plan)
        {
            lock (_lock) { _lastPlan = plan; _planVersion++; }
        }

        private sealed class GateReleaser : IDisposable
        {
            private SemaphoreSlim _gate;
            public GateReleaser(SemaphoreSlim gate) { _gate = gate; }
            public void Dispose() { var g = _gate; _gate = null; if (g != null) g.Release(); }
        }
    }
}

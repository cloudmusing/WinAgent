using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WinAgent.Sql.Plugin
{
    /// <summary>计划抓取档（三期 v3 §2）：Estimated=SET SHOWPLAN_XML（只编译不执行）；Actual=SET STATISTICS XML（真执行，逐语句附计划）。</summary>
    public enum SqlPlanKind { Estimated, Actual }

    /// <summary>一次计划抓取的结果（三期 v3 §2.2）。PlanDocs 每文档一元素（多语句批多元素，勿拼接）；Sets 仅 Actual 档有值（用户语句的正常结果集）。</summary>
    public sealed class SqlPlanCaptureResult
    {
        public bool Ok;
        public bool Cancelled;
        /// <summary>串行闸被占（Error=忙文案；未进序列，未发任何批）。</summary>
        public bool Busy;
        public string Error;
        /// <summary>计划 XML 文档（完整整值收取——绕开 Materialize 的 2000 字符/格截断）。</summary>
        public List<string> PlanDocs = new List<string>();
        /// <summary>计划护栏触发（4MB/文档或 16MB/序列）——截断如实标注。</summary>
        public bool PlanDocsTruncated;
        /// <summary>Actual 档用户语句的正常结果集（正常物化：1000 行 × 2000 字符/格）。</summary>
        public List<SqlResultSet> Sets = new List<SqlResultSet>();
        public List<string> Messages = new List<string>();
        public long ElapsedMs;
        /// <summary>事后绊线（v3 §2.3）：Estimated 收到非计划形态结果集/行受影响消息，或 Actual 没收到任何计划集——模式可能未生效而语句已真执行，调用方必须显式警告。</summary>
        public bool PlanModeSuspect;
        /// <summary>finally-OFF 批两次尝试均失败（警示行已入 Messages；按连接死/活分支给了恢复指引）。</summary>
        public bool OffBatchFailed;
    }

    /// <summary>单批执行结果（计划抓取序列内部形态；探针校验/绊线判定所需列面信息在这里）。</summary>
    internal sealed class PlanBatchOutcome
    {
        public bool Ok;
        public bool Cancelled;
        public string Error;
        public List<string> PlanDocs = new List<string>();
        public bool PlanDocsTruncated;
        public bool SawPlanSet;
        public bool SawProbeColumn;
        public bool HasRowCountMessage;
        public List<SqlResultSet> Sets = new List<SqlResultSet>();
        public List<string> Messages = new List<string>();
        /// <summary>探针学习到的计划列名（2026-10-26 用户实录：实际计划探针被列名假设拦下——
        /// 探针批从真实返回形态学出计划列名，用户批按学习值分类，服务器任何命名都兼容）。</summary>
        public string LearnedPlanColumn;
        /// <summary>本批全部结果集列名（诊断用：探针失败文案附观测值）。</summary>
        public List<string> ObservedColumns = new List<string>();
    }

    // SqlPaneState 的计划抓取半边（三期 v3 §2，2026-10-26）。专法专用 CapturePlanAsync——
    // SET 生命周期（探针校验/finally-OFF）不外露给调用方：任何新调用点都是一次"忘 OFF=
    // 污染用户会话"的机会，不变式焊死在这一处（v2 §4.2 串行闸同哲学）。
    // 批序硬编码：SET … ON → SELECT TOP 1 1 AS probe（校验）→ 用户批 → finally SET … OFF（None
    // 调度——已取消令牌传给 Task.Run 会静默跳过委托，评审架构 P1）。
    public sealed partial class SqlPaneState
    {
        /// <summary>计划结果集列名标记（两档官方列名同源，含匹配防前后缀漂移）。</summary>
        internal const string PlanSetColumnMarker = "XML Showplan";
        /// <summary>单文档护栏（v3 §2.4：4MB/文档）。</summary>
        public const int PlanDocMaxChars = 4 * 1024 * 1024;
        /// <summary>全序列护栏（v3 §2.4：16MB/序列——多语句批 50 语句×4MB≈200MB LOH 压力，评审安全 P1）。</summary>
        public const int PlanSequenceMaxChars = 16 * 1024 * 1024;
        // TOP 1 不能省（2026-11-03 实库实录：SQL Server 2019 对无 TOP/WHERE 的纯常量
        // "SELECT 1 AS probe" 不产出 STATISTICS XML 计划集（同批/跨批皆然），探针误判失败；
        // TOP 1 强制走真实执行计划路径，实测 2005+ 双形态稳定返回）
        internal const string ProbeSql = "SELECT TOP 1 1 AS probe";

        /// <summary>测试缝（v3 §2.6 整批缝）：非 null 时逐批回放（只测状态机；整值收取由
        /// MaterializePlanDoc 直测）。签名=(sql, timeoutSeconds, ct)——真实路径同签名派发。</summary>
        internal Func<string, int, CancellationToken, PlanBatchOutcome> TestPlanBatch;

        private static string OnSql(SqlPlanKind kind)
        {
            return kind == SqlPlanKind.Estimated ? "SET SHOWPLAN_XML ON" : "SET STATISTICS XML ON";
        }

        private static string OffSql(SqlPlanKind kind)
        {
            return kind == SqlPlanKind.Estimated ? "SET SHOWPLAN_XML OFF" : "SET STATISTICS XML OFF";
        }

        /// <summary>
        /// 计划抓取统一入口（三期 v3 §2）。一次持闸跑完四批序列；任何路径（探针失败/用户批
        /// 抛错/取消/版本失配-连接已没）finally 都发独立 OFF 批（CancellationToken.None 调度 +
        /// 10s 预算 + 失败重试一次；版本失配=连接已被 Reset/断开带走，OFF 免发）。
        /// quiet 口径与 RunBatchAsync 完全一致（评审架构 P0）：quiet=true 不结算不推进版本；
        /// quiet=false 照常结算 LastSql/LastBatch（Echo=true——captureActualPlan 审计留痕）。
        /// 执行历史（2026-11-06）：Actual 档=用户语句真执行（Ctrl+M / captureActualPlan /
        /// explain_plan actual=true——后者 quiet:true 不结算结果但同样真执行），故入史判据只看
        /// kind==Actual 不看 quiet；Estimated 只编译不执行、永不入史。
        /// </summary>
        public async Task<SqlPlanCaptureResult> CapturePlanAsync(string sql, SqlPlanKind kind,
            int timeoutSeconds, CancellationToken ct, bool quiet, SqlHistorySource historySource = SqlHistorySource.User)
        {
            var res = new SqlPlanCaptureResult();
            if (string.IsNullOrWhiteSpace(sql)) { res.Error = "空语句。"; return res; }
            if (!await _gate.WaitAsync(0).ConfigureAwait(false))
            {
                res.Busy = true;
                res.Error = SqlBatchResult.Busy(_busySummary, sql).Error;
                return res;
            }

            var sw = Stopwatch.StartNew();
            SqlConnection conn;
            int v0;
            lock (_lock)
            {
                conn = _conn;
                v0 = _resultVersion;
                if (!_connected || conn == null)
                {
                    _gate.Release();
                    res.Error = "SQL 面板未连接：请在右栏 SQL 页签建立连接后再执行。";
                    return res;
                }
                _busy = true;
                _busySummary = "计划抓取:" + SqlBatchResult.FirstLine(sql, 60);
            }
            RaiseChanged();

            bool planOn = false;
            bool abortSessionReset = false;
            bool combinedMode = false;          // Actual 同批组合回退态（SET 与用户语句单批）
            string learnedMarker = null;        // 探针学习列名（标准/组合探针产出）
            try
            {
                // 每批发送前版本校验（v3 §2.2：Reset/断连在途发生 → 中止序列，OFF 免发——连接已没了）
                if (!VersionStillCurrent(v0)) { abortSessionReset = true; }
                else
                {
                    // 批1：SET ON（未结事务时 Estimated 在此报错——剧本五：不替用户收尾事务，如实转述）
                    var on = await RunPlanBatch(conn, OnSql(kind), 10, ct, planMode: false, v0).ConfigureAwait(false);
                    if (on == null) abortSessionReset = true;
                    else if (!on.Ok)
                    {
                        res.Cancelled = on.Cancelled;
                        res.Error = on.Error;
                        if (!on.Cancelled && kind == SqlPlanKind.Estimated)
                            res.Error = res.Error + "（提示：若会话有未结事务，SHOWPLAN_XML 无法开启——请在面板收尾事务后重试。）";
                    }
                    else
                    {
                        planOn = true;
                        // 批2：探针（防 ON 未生效跑真语句——v3 §2.3 T0 校验；2026-10-26 实录改学习制：
                        // 探针从真实返回形态学出计划列名（服务器/驱动命名非铁律——SO 实证 STATISTICS XML
                        // 列名可为 "XML Showplan" 等变体），用户批按学习值分类）
                        var probe = await RunPlanBatch(conn, ProbeSql, 10, ct, planMode: true, v0).ConfigureAwait(false);
                        // Estimated 合格=唯一结果集是计划形（无 probe 列）；Actual 合格=probe 列语句集+计划形并存
                        // Estimated：无 probe 列（计划集可能是官方列名进了 PlanDocs，也可能是学习态列名进了 Sets）
                        bool probeOk = probe != null && probe.Ok && probe.SawPlanSet
                            && (kind == SqlPlanKind.Estimated ? !probe.SawProbeColumn : probe.SawProbeColumn);
                        if (probe == null) abortSessionReset = true;
                        else if (!probe.Ok)
                        {
                            res.Cancelled = probe.Cancelled;
                            res.Error = probe.Error;
                        }
                        else if (!probeOk && kind == SqlPlanKind.Actual)
                        {
                            // 同批组合回退（2026-10-26 用户实录二连：观测列名=[probe]=计划集未随批返回。
                            // 官方口径 STATISTICS XML 允许与语句同批——SET 与用户语句拼单批执行，
                            // 彻底绕开跨批次 SET 附着的环境差异）
                            var combinedProbeSql = "SET STATISTICS XML ON;" + (char)10 + ProbeSql;
                            var combinedProbe = await RunPlanBatch(conn, combinedProbeSql, 10, ct, planMode: true, v0).ConfigureAwait(false);
                            bool combinedOk = combinedProbe != null && combinedProbe.Ok && combinedProbe.SawPlanSet && combinedProbe.SawProbeColumn;
                            if (combinedOk)
                            {
                                planOn = true;
                                combinedMode = true;
                                learnedMarker = combinedProbe.LearnedPlanColumn ?? PlanSetColumnMarker;
                            }
                            else if (combinedProbe == null) abortSessionReset = true;
                            else if (!combinedProbe.Ok) { res.Cancelled = combinedProbe.Cancelled; res.Error = combinedProbe.Error; }
                            else
                            {
                                res.Error = CombinedProbeFailText(probe, combinedProbe);
                            }
                        }
                        else if (!probeOk)
                        {
                            res.Error = ProbeFailText(probe, kind);
                        }
                        else
                        {
                            learnedMarker = probe.LearnedPlanColumn ?? PlanSetColumnMarker;
                        }

                        if (res.Error == null && !abortSessionReset && planOn)
                        {
                            // 批3：用户批——组合模式=SET 与语句拼单批；标准模式=独立批
                            var userSql = combinedMode ? "SET STATISTICS XML ON;" + (char)10 + sql : sql;
                            var user = await RunPlanBatch(conn, userSql, timeoutSeconds, ct, planMode: true, v0,
                                learnedMarker).ConfigureAwait(false);
                            if (user == null) abortSessionReset = true;
                            else
                            {
                                res.Ok = user.Ok;
                                res.Cancelled = user.Cancelled;
                                res.Error = user.Error;
                                res.PlanDocs.AddRange(user.PlanDocs);
                                res.PlanDocsTruncated = user.PlanDocsTruncated;
                                res.Sets = user.Sets;
                                res.Messages.AddRange(user.Messages);
                                // 事后绊线（v3 §2.3 T1 校验）：SHOWPLAN 模式的返回形态是强约束
                                if (res.Ok && kind == SqlPlanKind.Estimated && (user.Sets.Count > 0 || user.HasRowCountMessage))
                                    res.PlanModeSuspect = true;
                                if (res.Ok && kind == SqlPlanKind.Actual && user.PlanDocs.Count == 0)
                                    res.PlanModeSuspect = true;
                            }
                        }
                    }
                }
            }
            finally
            {
                // finally-OFF：版本失配=连接已被 Reset/断开带走 → 免发（会话随连接消失，无残留面）
                if (planOn && VersionStillCurrent(v0))
                {
                    var off1 = await RunPlanBatch(conn, OffSql(kind), 10, CancellationToken.None, planMode: false, v0).ConfigureAwait(false);
                    var offOk = off1 != null && off1.Ok;
                    if (!offOk)
                    {
                        var off2 = await RunPlanBatch(conn, OffSql(kind), 10, CancellationToken.None, planMode: false, v0).ConfigureAwait(false);
                        offOk = off2 != null && off2.Ok;
                    }
                    if (!offOk)
                    {
                        res.OffBatchFailed = true;
                        bool broken;
                        lock (_lock) broken = _broken;
                        res.Messages.Add(broken
                            ? "⚠ 计划捕获还原批（" + OffSql(kind) + "）发送失败且连接已断开——重连即复位会话，无需其它操作。"
                            : "⚠ 计划捕获还原批发送失败。若后续执行出现计划形态结果集或语句不执行，请在面板手动执行: " + OffSql(kind));
                    }
                }
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                bool recordHistory = false;
                string histServer = null, histDatabase = null;
                lock (_lock)
                {
                    _busy = false;
                    _busySummary = "";
                    // 计划通道（v4 §2.1）：抓到计划/绊线即写 LastPlan——与 quiet/echo 正交（专用键，
                    // 不打扰结果区版本）；与结果结算同锁同 _resultVersion 闸（评审架构 P1：防 Reset
                    // 竞态僵尸计划）
                    if (_resultVersion == v0 && (res.PlanDocs.Count > 0 || res.PlanModeSuspect))
                    {
                        _lastPlan = new SqlPlanView
                        {
                            Kind = kind,
                            Sql = sql,
                            ElapsedMs = res.ElapsedMs,
                            PlanDocs = new List<string>(res.PlanDocs),
                            Truncated = res.PlanDocsTruncated,
                        };
                        _planVersion++;
                    }
                    bool versionCurrent = _resultVersion == v0;   // 结果结算分支会自增版本——先取
                    if (!quiet && versionCurrent)
                    {
                        _lastSql = sql;
                        _lastOk = res.Ok;
                        _lastErrorSummary = res.Cancelled ? "" : (res.Error ?? "");
                        _lastElapsedMs = res.ElapsedMs;
                        _lastBatch = new SqlBatchResult
                        {
                            Ok = res.Ok,
                            Cancelled = res.Cancelled,
                            Error = res.Error,
                            Sets = res.Sets,
                            Messages = res.Messages,
                            Echo = true,
                        };
                        _resultVersion++;
                    }
                    // 执行历史（2026-11-06）：判据=kind==Actual ∧ 版本未变（连接未被 Reset 带走）；
                    // 不看 quiet——explain_plan actual=true 走 quiet:true 但语句真执行。
                    if (kind == SqlPlanKind.Actual && versionCurrent)
                    {
                        recordHistory = true;
                        histServer = _server;
                        histDatabase = _database;
                    }
                }
                _gate.Release();
                // 埋点在 lock 与 _gate 之外（同 RunBatchAsync：写盘 I/O 绝不占会话锁）
                if (recordHistory)
                    SqlHistoryService.RecordPlan(sql, res, histServer, histDatabase, historySource);
            }
            RaiseChanged();
            if (abortSessionReset && string.IsNullOrEmpty(res.Error))
                res.Error = "会话已重置（连接被关闭/断开），计划抓取序列中止。";
            return res;
        }

        /// <summary>探针失败文案（标准态）——附观测列名+面板自诊断指引（F5 肉眼验证服务器返回形态）。</summary>
        private static string ProbeFailText(PlanBatchOutcome probe, SqlPlanKind kind)
        {
            return "ERROR: 服务器未按预期进入计划捕获模式（探针校验失败：SELECT 1 未返回"
                + (kind == SqlPlanKind.Estimated ? "计划形态结果集" : "「结果集+计划」双形态")
                + "；观测列名=[" + string.Join("][", probe.ObservedColumns.ToArray()) + "]）"
                + "。已中止——你的语句未发送，还原批已执行。\n"
                + "自诊断：请在面板 F5 执行  SET STATISTICS XML ON; " + ProbeSql + "  ——"
                + "若结果区出现第二个结果集（单列计划），请把其列名反馈给开发者。";
        }

        /// <summary>组合探针也失败——环境两路皆不通，给出完整诊断与出路。</summary>
        private static string CombinedProbeFailText(PlanBatchOutcome probe, PlanBatchOutcome combined)
        {
            return "ERROR: 实际计划捕获两路探针均未观察到计划结果集（标准跨批: 观测列名=["
                + string.Join("][", probe.ObservedColumns.ToArray()) + "]；同批组合: 观测列名=["
                + string.Join("][", combined.ObservedColumns.ToArray()) + "]）。已中止——你的语句未发送，还原批已执行。\n"
                + "可能原因：①账号缺 SHOWPLAN 权限（但 SELECT 正常返回通常排除此项）；②服务器/中间层对 STATISTICS XML 有特殊处理。\n"
                + "自诊断：面板 F5 执行  SET STATISTICS XML ON; " + ProbeSql + "  观察结果区形态，并反馈列名给开发者。"
                + "预估计划不受影响（Ctrl+L 走 SHOWPLAN_XML 独立机制）。";
        }

        private bool VersionStillCurrent(int v0)
        {
            lock (_lock) return _resultVersion == v0 && _connected;
        }

        /// <summary>单批派发（真路径/测试缝同签名；发送前版本校验对两路同管——v3 §2.2）。
        /// 返回 null=版本失配（连接已被 Reset/断开带走），调用方中止序列。</summary>
        private async Task<PlanBatchOutcome> RunPlanBatch(SqlConnection conn, string sql, int timeoutSeconds,
            CancellationToken ct, bool planMode, int v0, string learnedMarker = null)
        {
            if (!VersionStillCurrent(v0)) return null;
            var exec = TestPlanBatch;
            if (exec != null)
                return await Task.Run(() => exec(sql, timeoutSeconds, ct), CancellationToken.None).ConfigureAwait(false);
            return await Task.Run(() => ExecutePlanBatchCore(conn, sql, timeoutSeconds, ct, planMode, learnedMarker),
                CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>单批执行真路径（复用 ExecuteCore 的取消注册/InfoMessage 挂接/_inFlight 发布模式；
        /// 每批发布/清理 _inFlight——抓取期间面板「取消」/关页签善后链全部有效，评审 UI P1）。</summary>
        private PlanBatchOutcome ExecutePlanBatchCore(SqlConnection conn, string sql, int timeoutSeconds,
            CancellationToken ct, bool planMode, string learnedMarker = null)
        {
            var outcome = new PlanBatchOutcome();
            var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeoutSeconds };
            lock (_lock) _inFlight = cmd;
            var reg = ct.Register(() => { try { cmd.Cancel(); } catch { } });
            SqlInfoMessageEventHandler onInfo = (s, e) => { lock (outcome.Messages) outcome.Messages.Add(e.Message); };
            conn.InfoMessage += onInfo;
            int planChars = 0;   // 序列内已收取计划字符数（16MB 总护栏用）
            try
            {
                using (var rd = cmd.ExecuteReader())
                {
                    int setIndex = 0;
                    do
                    {
                        if (rd.FieldCount > 0)
                        {
                            setIndex++;
                            if (planMode && IsPlanResultSet(rd, learnedMarker))
                            {
                                outcome.SawPlanSet = true;
                                string doc;
                                bool truncated;
                                // 双护栏：4MB/文档 ∧ 16MB/序列剩余（v3 §2.4，评审安全 P1）
                                var budget = Math.Min(PlanDocMaxChars, PlanSequenceMaxChars - planChars);
                                MaterializePlanDoc(rd, budget, out doc, out truncated);
                                planChars += doc.Length;
                                outcome.PlanDocs.Add(doc);
                                if (truncated || planChars >= PlanSequenceMaxChars) outcome.PlanDocsTruncated = true;
                            }
                            else
                            {
                                var rawColName = rd.GetName(0) ?? "";
                                var set = Materialize(rd, setIndex, MaxRows);
                                outcome.Sets.Add(set);
                                outcome.ObservedColumns.Add(rawColName.Length > 0 ? rawColName : "(无列名)");
                                if (set.Columns.Any(c => string.Equals(c, "probe", StringComparison.OrdinalIgnoreCase)))
                                    outcome.SawProbeColumn = true;
                                else if (planMode && learnedMarker == null && set.Columns.Count == 1)
                                {
                                    // 探针学习态：单列且非语句自身集（无 probe 列）→ 计划形（列名学习——
                                    // 取原始列名，空列名形态（部分驱动/版本）也兼容）
                                    outcome.SawPlanSet = true;
                                    if (outcome.LearnedPlanColumn == null) outcome.LearnedPlanColumn = rawColName;
                                }
                            }
                        }
                        else
                        {
                            var n = rd.RecordsAffected;
                            if (n >= 0)
                            {
                                outcome.Messages.Add("(" + n + " 行受影响)");
                                outcome.HasRowCountMessage = true;
                            }
                        }
                    } while (rd.NextResult());
                }
                outcome.Ok = true;
            }
            catch (OperationCanceledException)
            {
                outcome.Cancelled = true;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) outcome.Cancelled = true;
                else
                {
                    outcome.Error = FormatSqlException(ex);
                    if (MarksConnectionBroken(ex, conn.State))
                    {
                        lock (_lock) { _broken = true; _lastError = outcome.Error; }
                    }
                }
            }
            finally
            {
                reg.Dispose();
                conn.InfoMessage -= onInfo;
                lock (_lock) _inFlight = null;
            }
            return outcome;
        }

        /// <summary>计划结果集判定（学习制）：单列集——列名含官方标记/学习标记/或学习到空列名。
        /// marker==null=常量模式（探针批自身，不认空名——防误判语句单列集）；marker==""=学习到空列名。</summary>
        internal static bool IsPlanResultSet(System.Data.IDataReader rd, string marker = null)
        {
            if (rd.FieldCount != 1) return false;
            var name = rd.GetName(0);
            if (name == null) name = "";
            if (name.Trim().Length == 0)
                return marker != null && marker.Trim().Length == 0;
            if (string.IsNullOrWhiteSpace(marker)) return name.IndexOf(PlanSetColumnMarker, StringComparison.OrdinalIgnoreCase) >= 0;
            return string.Equals(name, marker, StringComparison.OrdinalIgnoreCase)
                || name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf(PlanSetColumnMarker, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>计划文档整值收取（v3 §2.4：绕开 Materialize 的 MaxCellChars=2000 截断）。
        /// IDataReader 入参可假造（Materialize 同款无库可测纪律）；单文档护栏 maxChars 截断如实
        /// 标注；多行值拼接（大 XML 防御性分行的兜底——正常单行单值）。</summary>
        internal static void MaterializePlanDoc(System.Data.IDataReader rd, int maxChars, out string doc, out bool truncated)
        {
            var sb = new StringBuilder();
            truncated = false;
            while (rd.Read())
            {
                var v = rd.IsDBNull(0) ? "" : Convert.ToString(rd.GetValue(0));
                if (v == null) v = "";
                if (sb.Length + v.Length > maxChars)
                {
                    var take = maxChars - sb.Length;
                    if (take > 0) sb.Append(v, 0, take);
                    truncated = true;
                    break;
                }
                sb.Append(v);
            }
            doc = sb.ToString();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Text;

namespace WinAgent.Sql.Plugin
{
    /// <summary>「查看定义」取数核心（2026-10-28 查看定义方案 §2）：探测恒跑（TypeProbeSql 一趟拿
    /// object_id+真 type 码——目录 kind 混 CLR 且无 object_id，不可替代探测）→ 按 type 分派：模块
    /// （P/V/FN/IF/TF/TR）=sql_modules 建对象原脚本直出（CREATE 原文，2026-10-28 用户裁定——
    /// 不做 ALTER 转换，mssql Go to Definition 同款）；表（U）=CREATE TABLE DDL 拼装（列全保真+
    /// PK/UQ/FK/CHECK 约束，方案 §9 P2）；同义词（SN）=跳基对象（≤3 跳，访问集防环）。探测候选恒 3-part
    /// （OBJECT_ID 标量按会话当前库解析二段名——树跨库浏览必假 notfound，评审 P0-2）。
    /// 注入双轨：参数 runner（服务层单测回放）+ 静态 TestQuery 缝（面板 STA/宿主探针全生产路径直通，
    /// SqlMetaTools.TestQuery 同款纪律；非 null 时优先于 runner）。</summary>
    internal static class SqlDefinitionService
    {
        /// <summary>测试缝（无库回放）：非 null 时按 (sql, pars) 回放 SqlBatchResult，忽略生产 runner。</summary>
        internal static Func<string, List<SqlParameter>, SqlBatchResult> TestQuery;

        internal delegate SqlBatchResult QueryRunner(string sql, List<SqlParameter> pars);

        /// <summary>失败态分类（测试断言用）；失败时 Error 恒带展示文案（面板直接 FlashStatus）。
        /// busy=并发占闸 broken=未连接/断线 clr=CLR 对象 noview=加密/缺权/刚删 notfound=对象不存在
        /// unsupported=类型或形态不支持（序列/链接服务器四段名/同义词链超限）。</summary>
        internal sealed class Result
        {
            public string Text;
            public string Title;
            public string Error;
            public string Status;
        }

        /// <summary>resolveSchema=目录反查（编辑器裸名候选收窄；null=无目录可用，跳过该候选）。</summary>
        internal static Result Open(SqlPaneSnapshot snap, string db, string schema, string name,
            string kindHint, QueryRunner run, Func<string, string, string> resolveSchema = null)
        {
            if (snap == null || !snap.Connected || snap.ConnectionBroken)
                return new Result { Status = "broken", Error = "当前没有连接（会话未连接或已断开）" };
            if (string.IsNullOrEmpty(name)) return new Result { Status = "notfound", Error = "对象名为空" };
            if (string.IsNullOrEmpty(db)) db = snap.Database;
            var asked = (string.IsNullOrEmpty(db) ? "" : db + ".") + (string.IsNullOrEmpty(schema) ? "" : schema + ".") + name;

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int hop = 0; ; hop++)
            {
                var key = (db ?? "") + "." + (schema ?? "") + "." + name;
                if (!visited.Add(key))
                    return new Result { Status = "unsupported", Error = "同义词环：跳转链回到已访问对象 " + key };
                if (hop > 3)
                    return new Result { Status = "unsupported", Error = "同义词链超过 3 跳（" + asked + "）——不支持跳转" };

                // ① 类型探测（恒跑，§0.11）：schema 给定=1 候选；裸名=目录反查→dbo→裸名（去重）
                string probeSql = SqlMetaTools.TypeProbeSql(db);
                ProbeHit hit = null;
                bool probeBusy = false;
                if (!string.IsNullOrEmpty(schema))
                {
                    hit = Probe(run, probeSql, SqlPaneState.ParameterParams(db, schema, name), out probeBusy);
                }
                else
                {
                    string resolved = null;
                    if (resolveSchema != null) { try { resolved = resolveSchema(db, name); } catch { } }
                    var cands = new List<string>();
                    if (!string.IsNullOrEmpty(resolved)) cands.Add(resolved);   // 反查命中优先
                    cands.Add("dbo");                                            // 默认架构次之
                    cands.Add(null);                                             // 裸名殿后
                    var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var sch in cands)
                    {
                        if (!tried.Add(sch ?? "")) continue;
                        var h = Probe(run, probeSql, SqlPaneState.ParameterParams(db, sch, name), out probeBusy);
                        if (probeBusy) break;   // 忙不是未命中——立即上抛
                        if (h != null) { hit = h; break; }
                    }
                }
                if (probeBusy) return new Result { Status = "busy", Error = "连接忙：探测被并发执行打断" };
                if (hit == null)
                    return new Result { Status = "notfound", Error = "对象未找到: " + asked + "（OBJECT_ID 解析失败——检查名字/架构）" };

                // ② 分派（真 type 码）
                string t = hit.Type;
                if (t == "P" || t == "V" || t == "FN" || t == "IF" || t == "TF" || t == "TR")
                {
                    var res = Run(run, SqlMetaTools.DefinitionSql(db), P(hit.ObjectId));
                    if (IsBusy(res)) return new Result { Status = "busy", Error = res.Error };
                    if (!res.Ok) return new Result { Status = "error", Error = "查询失败：" + SqlTools.Truncate(res.Error, 300) };
                    var row = res.Sets.SelectMany(s => s.Rows).FirstOrDefault(r => r.Count > 0);
                    var def = row == null ? null : row[0];
                    if (string.IsNullOrEmpty(def) || def == "NULL")
                        return new Result { Status = "noview", Error = "定义不可见：对象已加密（WITH ENCRYPTION）或缺少 VIEW DEFINITION 权限，或对象刚被删除（" + asked + "）" };
                    // 建对象原脚本直出（2026-10-28 用户裁定：查看定义=建立这个对象的脚本——
                    // sys.sql_modules 存的 CREATE 原文即是；不做 ALTER 转换，mssql Go to Definition 同款）
                    return new Result
                    {
                        Text = def,
                        Title = hit.Schema + "." + hit.Name,
                    };
                }
                if (t == "PC" || t == "FS" || t == "FT" || t == "TA" || t == "AF")
                    return new Result { Status = "clr", Error = "CLR 对象无 SQL 定义（需程序集）: " + asked };
                if (t == "U")
                {
                    var ddl = BuildTableDdl(run, db, hit);
                    if (ddl.Status != null) return ddl;
                    return new Result { Text = ddl.Text, Title = hit.Schema + "." + hit.Name };
                }
                if (t == "SN")
                {
                    var res = Run(run, SqlMetaTools.SynonymSql(db), P(hit.ObjectId));
                    if (IsBusy(res)) return new Result { Status = "busy", Error = res.Error };
                    if (!res.Ok) return new Result { Status = "error", Error = "查询失败：" + SqlTools.Truncate(res.Error, 300) };
                    var row = res.Sets.SelectMany(s => s.Rows).FirstOrDefault(r => r.Count > 0);
                    var baseName = row == null ? null : row[0];
                    if (string.IsNullOrEmpty(baseName) || baseName == "NULL")
                        return new Result { Status = "notfound", Error = "同义词基对象为空: " + asked };
                    string bdb, bSchema, bName;
                    if (!SqlObjectName.TryParse(baseName, out bdb, out bSchema, out bName))
                        return new Result { Status = "unsupported", Error = "基对象在链接服务器或名字不合法（" + baseName + "），不支持跳转" };
                    db = string.IsNullOrEmpty(bdb) ? db : bdb;   // 逐跳 db 替换（评审 P1-6）
                    schema = bSchema;
                    name = bName;
                    continue;
                }
                return new Result { Status = "unsupported", Error = "该对象类型不支持查看定义（type=" + t + "）: " + asked };
            }
        }

        private sealed class ProbeHit
        {
            public string ObjectId;
            public string Schema;
            public string Name;
            public string Type;
        }

        private static ProbeHit Probe(QueryRunner run, string sql, List<SqlParameter> pars, out bool busy)
        {
            busy = false;
            var res = Run(run, sql, pars);
            if (IsBusy(res)) { busy = true; return null; }
            if (!res.Ok) return null;   // 探测失败按未命中走（错误原文在定义/卡片查询暴露更有上下文）
            var r = res.Sets.SelectMany(s => s.Rows).FirstOrDefault(x => x.Count >= 7);
            if (r == null) return null;
            long oid;
            if (!long.TryParse((r[0] ?? "").Trim(), out oid)) return null;
            return new ProbeHit
            {
                ObjectId = oid.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Schema = r[1] ?? "",
                Name = r[2] ?? "",
                // sys.objects.type 是 char(2)——读回带尾随空格，客户端精确匹配被击穿（2026-10-27 实录）
                Type = (r[3] ?? "").Trim(),
            };
        }

        /// <summary>表建对象脚本（CREATE TABLE DDL，方案 §9 P2——2026-10-28 用户裁定「查看定义=
        /// 建对象的脚本」对表的落地）：列全保真（类型/NULL/IDENTITY 种子增量/计算列 PERSISTED/
        /// 默认约束名+定义）+ PK/UQ（聚集位+键列 ASC/DESC）+ FK（ON DELETE/UPDATE 动作）+ CHECK +
        /// 非约束索引（CREATE INDEX 段，含 UNIQUE/INCLUDE/过滤谓词——2026-10-28 用户需求「index
        /// 也带上」；PK/约束背书索引已在建表约束不重复出）。触发器是独立对象不入（树子组可看）。</summary>
        private static Result BuildTableDdl(QueryRunner run, string db, ProbeHit hit)
        {
            var lines = new List<string>();

            var cols = Run(run, SqlMetaTools.TableDdlColumnsSql(db), P(hit.ObjectId));
            if (IsBusy(cols)) return new Result { Status = "busy", Error = cols.Error };
            if (!cols.Ok) return new Result { Status = "error", Error = "查询失败：" + SqlTools.Truncate(cols.Error, 300) };
            var colRows = cols.Sets.SelectMany(s => s.Rows).ToList();
            if (colRows.Count == 0)
                return new Result { Status = "notfound", Error = "表无可见列（权限不足或对象刚被删除）: " + hit.Schema + "." + hit.Name };
            foreach (var r in colRows)
            {
                var computed = S(r, 7);
                string l;
                if (!string.IsNullOrEmpty(computed))
                    l = "    " + SqlPaneState.QuoteId(S(r, 0)) + " AS " + computed + (S(r, 8) == "PERSISTED" ? " PERSISTED" : "");
                else
                {
                    l = "    " + SqlPaneState.QuoteId(S(r, 0)) + " " + BracketType(S(r, 1));
                    if (S(r, 5) == "IDENTITY") l += " IDENTITY(" + (string.IsNullOrEmpty(S(r, 6)) ? "1,1" : S(r, 6)) + ")";
                    if (!string.IsNullOrEmpty(S(r, 2))) l += " " + S(r, 2);
                    var dDef = S(r, 4);
                    if (!string.IsNullOrEmpty(dDef))
                        l += string.IsNullOrEmpty(S(r, 3)) ? " DEFAULT " + dDef : " CONSTRAINT " + SqlPaneState.QuoteId(S(r, 3)) + " DEFAULT " + dDef;
                }
                lines.Add(l);
            }

            var keys = Run(run, SqlMetaTools.TableDdlKeysSql(db), P(hit.ObjectId));
            if (IsBusy(keys)) return new Result { Status = "busy", Error = keys.Error };
            if (!keys.Ok) return new Result { Status = "error", Error = "查询失败：" + SqlTools.Truncate(keys.Error, 300) };
            foreach (var r in keys.Sets.SelectMany(s => s.Rows))
            {
                if (string.IsNullOrEmpty(S(r, 1))) continue;
                lines.Add("    CONSTRAINT " + SqlPaneState.QuoteId(S(r, 1)) + " "
                    + (S(r, 0) == "PK" ? "PRIMARY KEY" : "UNIQUE") + " " + S(r, 2) + " (" + S(r, 3) + ")");
            }

            var fks = Run(run, SqlMetaTools.TableDdlForeignKeysSql(db), P(hit.ObjectId));
            if (IsBusy(fks)) return new Result { Status = "busy", Error = fks.Error };
            if (!fks.Ok) return new Result { Status = "error", Error = "查询失败：" + SqlTools.Truncate(fks.Error, 300) };
            foreach (var r in fks.Sets.SelectMany(s => s.Rows))
            {
                if (string.IsNullOrEmpty(S(r, 0))) continue;
                lines.Add("    CONSTRAINT " + SqlPaneState.QuoteId(S(r, 0)) + " FOREIGN KEY (" + S(r, 1) + ") REFERENCES "
                    + S(r, 2) + " (" + S(r, 3) + ")" + FkAction("ON DELETE", S(r, 4)) + FkAction("ON UPDATE", S(r, 5)));
            }

            var cons = Run(run, SqlMetaTools.ConstraintsSql(db), P(hit.ObjectId));
            if (IsBusy(cons)) return new Result { Status = "busy", Error = cons.Error };
            if (!cons.Ok) return new Result { Status = "error", Error = "查询失败：" + SqlTools.Truncate(cons.Error, 300) };
            foreach (var r in cons.Sets.SelectMany(s => s.Rows))
            {
                if (S(r, 0) != "CHECK" || string.IsNullOrEmpty(S(r, 1))) continue;
                lines.Add("    CONSTRAINT " + SqlPaneState.QuoteId(S(r, 1)) + " CHECK " + S(r, 2));
            }

            // 非约束索引（2026-10-28 用户需求「index 也带上」）：约束背书/主键索引已在建表约束里，
            // 查询侧排除。过滤谓词（2008+）走 IndexFilterSql 按名合并——**失败容忍**（2005 无该列
            // 整组连坐：该场景索引本就无过滤，缺 WHERE 重建语义仍正确）。
            var idx = Run(run, SqlMetaTools.TableDdlIndexesSql(db), P(hit.ObjectId));
            if (IsBusy(idx)) return new Result { Status = "busy", Error = idx.Error };
            if (!idx.Ok) return new Result { Status = "error", Error = "查询失败：" + SqlTools.Truncate(idx.Error, 300) };
            var filters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var flt = Run(run, SqlMetaTools.IndexFilterSql(db), P(hit.ObjectId));
            if (flt != null && flt.Ok && !IsBusy(flt))
                foreach (var r in flt.Sets.SelectMany(s => s.Rows))
                    if (!string.IsNullOrEmpty(S(r, 0)) && !string.IsNullOrEmpty(S(r, 1)))
                        filters[S(r, 0)] = S(r, 1);
            var idxStmts = new List<string>();
            foreach (var r in idx.Sets.SelectMany(s => s.Rows))
            {
                if (string.IsNullOrEmpty(S(r, 0)) || string.IsNullOrEmpty(S(r, 3))) continue;
                var stmt = "CREATE " + (S(r, 2) == "UNIQUE" ? "UNIQUE " : "") + S(r, 1)
                    + " INDEX " + SqlPaneState.QuoteId(S(r, 0))
                    + " ON " + SqlPaneState.QuoteId(hit.Schema) + "." + SqlPaneState.QuoteId(hit.Name)
                    + " (" + S(r, 3) + ")";
                if (!string.IsNullOrEmpty(S(r, 4))) stmt += " INCLUDE (" + S(r, 4) + ")";
                string fltDef;
                if (filters.TryGetValue(S(r, 0), out fltDef)) stmt += " WHERE " + fltDef;
                if (S(r, 5) == "DISABLED") stmt += "  -- 已禁用（当前态）";
                idxStmts.Add(stmt);
            }

            var sb = new System.Text.StringBuilder();
            sb.Append("CREATE TABLE ").Append(SqlPaneState.QuoteId(hit.Schema)).Append('.').Append(SqlPaneState.QuoteId(hit.Name)).Append("(\r\n");
            sb.Append(string.Join(",\r\n", lines.ToArray()));
            sb.Append("\r\n)");
            foreach (var stmt in idxStmts)
                sb.Append("\r\n\r\n").Append(stmt);
            sb.Append("\r\n");
            return new Result { Text = sb.ToString() };
        }

        /// <summary>类型串括号化（SSMS 式）：nvarchar(50)→[nvarchar](50)；int→[int]。</summary>
        private static string BracketType(string type)
        {
            if (string.IsNullOrEmpty(type)) return "[]";
            int p = type.IndexOf('(');
            return p < 0 ? SqlPaneState.QuoteId(type) : SqlPaneState.QuoteId(type.Substring(0, p)) + type.Substring(p);
        }

        /// <summary>FK 引用动作子句：NO_ACTION/空=省略；SET_NULL→" ON DELETE SET NULL"（desc 下划线换空格）。</summary>
        private static string FkAction(string clause, string desc)
        {
            if (string.IsNullOrEmpty(desc) || desc == "NO_ACTION") return "";
            return " " + clause + " " + desc.Replace('_', ' ');
        }

        private static SqlBatchResult Run(QueryRunner run, string sql, List<SqlParameter> pars)
        {
            var q = TestQuery;
            if (q != null) return q(sql, pars);
            return run(sql, pars);
        }

        private static bool IsBusy(SqlBatchResult res)
        {
            return !res.Ok && res.Error != null && res.Error.StartsWith("连接忙", StringComparison.Ordinal);
        }

        private static List<SqlParameter> P(string objectId)
        {
            return new List<SqlParameter> { new SqlParameter("@p0", objectId) };
        }

        private static string S(List<string> row, int i)
        {
            return row != null && row.Count > i ? (row[i] ?? "") : "";
        }
    }
}

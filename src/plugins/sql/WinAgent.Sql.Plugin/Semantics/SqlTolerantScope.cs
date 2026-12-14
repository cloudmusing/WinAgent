using System;
using System.Collections.Generic;
using System.Linq;
using MsParser = Microsoft.SqlServer.Management.SqlParser.Parser;
using SqlDom = Microsoft.SqlServer.Management.SqlParser.SqlCodeDom;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 容错解析通道（路线 B 切换，2026-10-25 试点 GO）：Microsoft.SqlServer.Management.SqlParser
    /// （VS/SSMS 编辑器智能感知同源）。残缺点被包成 Sql*Error 节点**继续解析不整树丢弃**——
    /// 半截语句/无 AS/CTE 缺尾巴不再需要修复阶梯猜补丁；节点 Location.Offset 直判光标帧；
    /// Batches 原生分批（分号/GO 穿界类问题不存在）。作为 SqlScopeAnalyzer.Analyze 的候选之一
    /// 参与既有竞争择优（天然灰度：容错模型贫瘠或异常时 ScriptDom 修复阶梯/Tok 兜底接管；
    /// 派生表/CTE 自备列等富语义仍由 ScriptDom 通道在竞争里胜出——容错通道只采表引用与 CTE 名）。
    /// Source 报 "ast"（同为 AST 通道，消费方契约不变）。Parser.Parse 线程安全未承诺——闸内串行。
    /// </summary>
    internal static class SqlTolerantScope
    {
        private static readonly object _gate = new object();

        /// <summary>容错解析并提取光标处作用域；无表/异常返回 null（调用方走既有链）。</summary>
        public static ScopeModel TryAnalyze(string text, int caret)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                MsParser.ParseResult result;
                lock (_gate) { result = MsParser.Parser.Parse(text); }
                if (result == null || result.Script == null) return null;

                var all = Descendants(result.Script).ToList();

                // CTE 名（批级兜底可见——与 ScriptDom 通道口径一致）。WITH-AS 形态 SqlParser 建
                // SqlCommonTableExpression（Name 属性）；**无 AS 手误形态不建节点**（tmp/cteprobe
                // 实证）——token 扫描补采
                var model = new ScopeModel();
                foreach (var cte in all.OfType<SqlDom.SqlCommonTableExpression>())
                {
                    var v = cte.Name;   // Name 属性（探针实证 WITH-AS 形态直接给名字）
                    var name = v == null ? null : v.ToString();
                    if (!string.IsNullOrEmpty(name))
                        model.Tables.Add(new ScopeTable { Name = name, Alias = name, Kind = "cte" });
                }
                if (!model.Tables.Any(t => t.Kind == "cte"))
                    foreach (var c in SqlScopeAnalyzer.ScanCtes(text))
                        if (!model.Tables.Any(t => t.Kind == "cte" && string.Equals(t.Name, c.Name, StringComparison.OrdinalIgnoreCase)))
                            model.Tables.Add(c);

                // 最深含光标的查询帧 + 祖先帧链（外层别名可见）；帧间子查询不串
                bool anyFrame = false;
                foreach (var frame in all.OfType<SqlDom.SqlCodeObject>()
                             .Where(IsQuerySpecification)
                             .OrderByDescending(SpecDepth))
                {
                    if (!ContainsOffset(frame, caret)) continue;
                    anyFrame = true;
                    for (var f = frame; f != null; f = f.Parent)
                    {
                        if (!IsQuerySpecification(f)) continue;
                        foreach (var t in DirectTableRefs(f))
                            AddTable(model, t);
                    }
                    break;
                }
                if (!anyFrame)
                    foreach (var t in all.Where(IsTableRef).Cast<SqlDom.SqlTableRefExpression>())
                        AddTable(model, t);   // 无帧（批边界/INSERT 目标等）——全树兜底

                if (model.Tables.Count == 0) return null;
                model.Source = "ast";
                model.RepairIndex = -1;
                model.CaretInFrame = anyFrame;
                model.Errors = result.Errors == null ? 0 : result.Errors.Count();
                return model;
            }
            catch
            {
                return null;   // 新引擎任何异常都不许炸补全——静默回退既有链
            }
        }

        /// <summary>帧直属表引用：t 到帧之间不得再隔其它查询规格（子查询不串）。</summary>
        private static IEnumerable<SqlDom.SqlTableRefExpression> DirectTableRefs(SqlDom.SqlCodeObject frame)
        {
            foreach (var t in Descendants(frame).Where(IsTableRef).Cast<SqlDom.SqlTableRefExpression>())
            {
                bool direct = true;
                for (var p = t.Parent; p != null && !ReferenceEquals(p, frame); p = p.Parent)
                    if (IsQuerySpecification(p)) { direct = false; break; }
                if (direct) yield return t;
            }
        }

        private static void AddTable(ScopeModel model, SqlDom.SqlTableRefExpression t)
        {
            try
            {
                // 名字段链：ObjectIdentifier → SqlIdentifier（Value 属性非 string，ToString 即文本）
                var parts = t.ObjectIdentifier == null
                    ? new List<string>()
                    : Descendants(t.ObjectIdentifier)
                        .OfType<SqlDom.SqlIdentifier>()
                        .Select(i => i.Value == null ? null : i.Value.ToString())
                        .Where(v => !string.IsNullOrEmpty(v))
                        .ToList();
                if (parts.Count == 0) return;
                string name = parts[parts.Count - 1];
                string schema = parts.Count >= 2 ? parts[parts.Count - 2] : null;
                string db = parts.Count >= 3 ? parts[parts.Count - 3] : null;   // 三段名=跨库（2026-10-26）
                // Alias 属性类型是 SqlIdentifier（ToString 即别名文本——Stage2 转储实证）
                var aliasId = t.Alias;
                string alias = aliasId == null ? null : aliasId.ToString();
                if (string.IsNullOrEmpty(alias)) alias = name;
                if (!model.Tables.Any(x => string.Equals(x.Alias, alias, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                    model.Tables.Add(new ScopeTable { Db = db, Schema = schema, Name = name, Alias = alias, Kind = "table" });
            }
            catch { }
        }

        private static string FirstIdentifierText(SqlDom.SqlCodeObject n)
        {
            var id = Descendants(n).OfType<SqlDom.SqlIdentifier>().FirstOrDefault();
            return id == null || id.Value == null ? null : id.Value.ToString();
        }

        private static bool IsQuerySpecification(SqlDom.SqlCodeObject n)
        {
            return n is SqlDom.SqlQuerySpecification;
        }

        private static bool IsTableRef(SqlDom.SqlCodeObject n)
        {
            return n is SqlDom.SqlTableRefExpression;
        }

        private static int SpecDepth(SqlDom.SqlCodeObject n)
        {
            int d = 0;
            for (var p = n.Parent; p != null; p = p.Parent) d++;
            return d;
        }

        private static bool ContainsOffset(SqlDom.SqlCodeObject n, int offset)
        {
            try
            {
                int so = n.StartLocation.Offset;
                int eo = n.EndLocation.Offset;
                return so >= 0 && eo >= so && offset >= so && offset <= eo;
            }
            catch { return false; }
        }

        private static IEnumerable<SqlDom.SqlCodeObject> Descendants(SqlDom.SqlCodeObject root)
        {
            yield return root;
            // 单节点 Children 枚举异常只跳过该节点的子树，绝不腰斩整棵遍历（2026-10-25 用户实录
            // 第二条 CTE x. 失灵根因：catch yield break 把后半棵树吞了——错误恢复节点的 Children
            // 枚举可能抛）。与 sqlparser-trial 的逐节点容错语义对齐。
            List<SqlDom.SqlCodeObject> children = null;
            try { children = root.Children == null ? null : root.Children.ToList(); }
            catch { }
            if (children == null) yield break;
            foreach (var c in children)
                foreach (var d in Descendants(c))
                    yield return d;
        }
    }
}

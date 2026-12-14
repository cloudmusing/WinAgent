using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// ShowPlanXML → LLM 友好算子树文本（三期 v3 §6）。两档输出：tree（默认，预算 20KB/60 算子，
    /// 超限按子树成本砍枝保贵+被砍计数）与 xml（原文 60KB 帽）。
    /// 解析纪律（评审 UI/安全 P2）：XmlReader 显式 DtdProcessing=Prohibit；**按 LocalName 匹配不按
    /// 命名空间**（ShowPlanXML 版本间前缀漂移防御）；逐文档 parse→格式化→释放（勿同时持多份
    /// XDocument）；解析失败降级原文前 2KB（护栏截断残文必抛 XmlException——降级不失败）。
    /// 计划文本（含 StatementText）是数据库侧可控内容——调用方须保 DataNotInstruction 尾句。
    /// </summary>
    public static class SqlPlanFormatter
    {
        // 预算帽（2026-10-27 调整：60/20KB 对真实 ERP 计划太小——用户实录并行计划仍被预算截断；
        // 放宽到 400 算子/48KB，超帽仍如实标注并给全量出路）
        public const int TreeMaxChars = 48 * 1024;
        public const int TreeMaxOperators = 400;
        public const int XmlMaxChars = 60 * 1024;
        private const int StatementTextExcerpt = 120;

        /// <summary>tree 档：逐文档解析为算子树缩进文本（多语句批逐语句小节拼接）。
        /// singleStmtOrdinal（2026-11-04「引用到会话」）：>0=只输出**每文档内**第 N 个 StmtSimple
        /// 的语句小节（多语句批混在一个 doc 时精准取单语句树；语句小节标题仍用全局拍平序
        /// stmt N——与不过滤时同号，可对回树文本页）。0=不过滤（默认，全量）。</summary>
        public static string Format(IList<string> planDocs, bool actual, int maxChars = TreeMaxChars, int maxOperators = TreeMaxOperators, int singleStmtOrdinal = 0)
        {
            if (planDocs == null || planDocs.Count == 0)
                return "// (no plan document returned)";
            var sb = new StringBuilder();
            int stmtIndex = 0;
            foreach (var doc in planDocs)
            {
                XDocument x;
                try { x = Parse(doc); }
                catch (Exception)
                {
                    sb.AppendLine("// 解析失败（非完整 XML——可能被护栏截断），原文如下:");
                    sb.AppendLine(Truncate(doc, 2048));
                    continue;
                }
                var stmts = DescByLocalName(x.Root, "StmtSimple").ToList();
                if (stmts.Count == 0)
                {
                    // 无 StmtSimple（异常形态）：直接把 QueryPlan 级 RelOp 当单语句树
                    stmtIndex++;
                    if (singleStmtOrdinal <= 1)
                        AppendStatement(sb, stmtIndex, null, x.Root, maxChars, maxOperators);
                    continue;
                }
                int docOrdinal = 0;
                foreach (var st in stmts)
                {
                    docOrdinal++;
                    stmtIndex++;
                    if (singleStmtOrdinal > 0 && docOrdinal != singleStmtOrdinal) continue;   // 单语句过滤（计数照加保全局序）
                    if (sb.Length >= maxChars) break;
                    AppendStatement(sb, stmtIndex, st, st, maxChars, maxOperators);
                }
                if (sb.Length >= maxChars)
                {
                    sb.AppendLine("…[已截断：输出超 " + maxChars + " 字符上限——可按语句拆开剖析，或 format=xml / 面板导出 .sqlplan 取全量]");
                    break;
                }
            }
            return sb.ToString();
        }

        /// <summary>xml 档：原文拼接 60KB 帽（完整原文走 P2 导出 .sqlplan）。</summary>
        public static string FormatXml(IList<string> planDocs, int maxChars = XmlMaxChars)
        {
            if (planDocs == null || planDocs.Count == 0) return "// (no plan document returned)";
            var sb = new StringBuilder();
            foreach (var d in planDocs)
            {
                if (sb.Length >= maxChars) break;
                if (sb.Length + d.Length > maxChars)
                {
                    sb.Append(d, 0, maxChars - sb.Length);
                    break;
                }
                sb.Append(d);
            }
            if (sb.Length >= maxChars) sb.Append("\n…[已截断：输出超 ").Append(maxChars).Append(" 字符上限——完整 XML 可走面板导出 .sqlplan（P2）]");
            return sb.ToString();
        }

        // ── 解析入口（DTD 显式禁；命名空间无关）──

        private static XDocument Parse(string doc)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
            };
            using (var reader = XmlReader.Create(new StringReader(doc), settings))
            {
                return XDocument.Load(reader);
            }
        }

        private static IEnumerable<XElement> DescByLocalName(XElement el, string localName)
        {
            foreach (var d in el.Descendants())
                if (d.Name.LocalName == localName) yield return d;
        }

        private static string Attr(XElement el, string name)
        {
            if (el == null) return null;
            var a = el.Attribute(name);
            return a == null ? null : a.Value;
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
            return s.Substring(0, max) + "…";
        }

        // ── 语句小节 ──

        private sealed class OpBudget
        {
            public int Remaining;
            public int Skipped;
            public OpBudget(int maxOps) { Remaining = maxOps; }
        }

        private static void AppendStatement(StringBuilder sb, int index, XElement stmt, XElement searchRoot,
            int maxChars, int maxOperators)
        {
            var budget = new OpBudget(maxOperators);
            var text = Attr(stmt, "StatementText");
            var type = Attr(stmt, "StatementType");
            var estRows = Attr(stmt, "StatementEstRows");
            var cost = Attr(stmt, "StatementSubTreeCost");

            sb.Append("## stmt ").Append(index);
            if (!string.IsNullOrEmpty(type)) sb.Append(" ").Append(type);
            var meta = new List<string>();
            if (!string.IsNullOrEmpty(estRows)) meta.Add("est_rows=" + estRows);
            if (!string.IsNullOrEmpty(cost)) meta.Add("cost=" + cost);
            if (meta.Count > 0) sb.Append("  ").Append(string.Join(" ", meta));
            sb.AppendLine();
            if (!string.IsNullOrEmpty(text))
                sb.AppendLine("   text: " + Truncate(text.Replace("\r", " ").Replace("\n", " "), StatementTextExcerpt));

            // 参数嗅探证据（ParameterList：CompiledValue vs RuntimeValue）
            foreach (var pl in DescByLocalName(searchRoot, "ParameterList").Take(1))
            {
                foreach (var cr in pl.Elements().Where(e => e.Name.LocalName == "ColumnReference"))
                {
                    var col = Attr(cr, "Column");
                    var compiled = Attr(cr, "ParameterCompiledValue");
                    var runtime = Attr(cr, "ParameterRuntimeValue");
                    if (col == null) continue;
                    sb.Append("   param ").Append(col)
                      .Append(" compiled=").Append(compiled ?? "?");
                    if (runtime != null) sb.Append(" runtime=").Append(runtime);
                    sb.AppendLine();
                }
            }
            // 内存授予
            foreach (var mg in DescByLocalName(searchRoot, "MemoryGrantInfo").Take(1))
            {
                var granted = Attr(mg, "GrantedMemory") ?? Attr(mg, "GrantMemory");
                if (granted != null) sb.AppendLine("   memory grant: " + granted + " KB");
            }
            // MissingIndexes 提炼（对 AI 优化建议是金料）
            foreach (var group in DescByLocalName(searchRoot, "MissingIndexGroup"))
            {
                var impact = Attr(group, "Impact");
                foreach (var mi in group.Elements().Where(e => e.Name.LocalName == "MissingIndex"))
                {
                    var eq = ColumnGroupText(mi, "EQUALITY");
                    var ine = ColumnGroupText(mi, "INEQUALITY");
                    var inc = ColumnGroupText(mi, "INCLUDE");
                    var cols = new List<string>();
                    if (eq != null) cols.Add("equality: " + eq);
                    if (ine != null) cols.Add("inequality: " + ine);
                    if (inc != null) cols.Add("include: " + inc);
                    sb.Append("   missing index");
                    if (impact != null) sb.Append(" (impact ").Append(impact).Append(")");
                    sb.Append(": ").Append(Attr(mi, "Database") ?? "").Append(Attr(mi, "Schema") ?? "")
                      .Append(Attr(mi, "Table") ?? "");
                    if (cols.Count > 0) sb.Append("  ").Append(string.Join("; ", cols));
                    sb.AppendLine();
                }
            }

            // 算子树（QueryPlan 级 RelOp 为根）
            var roots = DescByLocalName(searchRoot, "QueryPlan")
                .SelectMany(qp => qp.Elements().Where(e => e.Name.LocalName == "RelOp"))
                .ToList();
            if (roots.Count == 0 && stmt != null)
                roots = DescByLocalName(stmt, "RelOp").Where(r => !IsInsideRelOp(r)).ToList();
            double rootCost;
            double.TryParse(roots.Count > 0 ? Attr(roots[0], "TotalSubtreeCost") : null, out rootCost);
            foreach (var root in roots)
                AppendRelOp(sb, root, 0, rootCost, budget, maxChars);
            if (budget.Skipped > 0)
                sb.AppendLine("   …[" + budget.Skipped + " 算子因预算截断——按子树成本保序展示；完整计划可 format=xml 重取或面板「计划」页导出 .sqlplan]");
        }

        private static string ColumnGroupText(XElement missingIndex, string usage)
        {
            var cols = new List<string>();
            foreach (var cg in missingIndex.Elements().Where(e => e.Name.LocalName == "ColumnGroup" && Attr(e, "Usage") == usage))
                foreach (var c in cg.Elements().Where(e => e.Name.LocalName == "Column"))
                    cols.Add((Attr(c, "Name") ?? "").Trim('[', ']'));
            return cols.Count == 0 ? null : string.Join(", ", cols);
        }

        /// <summary>RelOp 是否被嵌套在另一个 RelOp 内（找语句级根用）。</summary>
        private static bool IsInsideRelOp(XElement relOp)
        {
            var a = relOp.Parent;
            while (a != null)
            {
                if (a.Name.LocalName == "RelOp") return true;
                a = a.Parent;
            }
            return false;
        }

        // ── 算子树递归 ──

        private static void AppendRelOp(StringBuilder sb, XElement relOp, int depth, double rootCost, OpBudget budget, int maxChars)
        {
            if (budget.Remaining <= 0 || sb.Length >= maxChars) { budget.Skipped++; return; }
            budget.Remaining--;

            var indent = new string(' ', 2 + depth * 2);
            var physical = Attr(relOp, "PhysicalOp") ?? Attr(relOp, "LogicalOp") ?? "?";
            var estRows = Attr(relOp, "EstimateRows");
            var subtreeCost = Attr(relOp, "TotalSubtreeCost");

            sb.Append(indent).Append(physical);
            if (!string.IsNullOrEmpty(estRows)) sb.Append(" rows=").Append(estRows);
            var actRows = ActualRows(relOp);
            if (actRows != null) sb.Append(" act=").Append(actRows);
            if (!string.IsNullOrEmpty(subtreeCost))
            {
                sb.Append(" cost=").Append(subtreeCost);
                double c;
                if (rootCost > 0 && double.TryParse(subtreeCost, out c))
                    sb.Append(" (").Append((c / rootCost * 100.0).ToString("0.0")).Append("%)");
            }
            var warnings = WarningsText(relOp);
            if (!string.IsNullOrEmpty(warnings)) sb.Append("  ⚠ ").Append(warnings);
            sb.AppendLine();

            // 子算子按子树成本降序（预算耗尽时砍的是便宜的——"砍枝保贵"）
            double cost;
            var children = ChildRelOps(relOp)
                .Select(r => new { R = r, C = double.TryParse(Attr(r, "TotalSubtreeCost"), out cost) ? cost : 0.0 })
                .OrderByDescending(x => x.C)
                .Select(x => x.R)
                .ToList();
            foreach (var child in children)
                AppendRelOp(sb, child, depth + 1, rootCost, budget, maxChars);
        }

        /// <summary>RelOp 的算子元素（其唯一非元数据子元素；OutputList/Warnings/RunTimeInformation 是兄弟元数据；
        /// 2014+ 另有 MemoryGrantInfo（内存密集算子，Sort/Hash 等）与并行 ThreadStat——同为兄弟元数据，
        /// 不跳过会把 MemoryGrantInfo 误当算子元素→子树在 Sort 处断头——2026-10-27 用户实录：树只剩 Parallelism→Sort）。</summary>
        private static XElement OperatorElement(XElement relOp)
        {
            foreach (var ch in relOp.Elements())
            {
                var n = ch.Name.LocalName;
                if (n == "OutputList" || n == "Warnings" || n == "RunTimeInformation"
                    || n == "MemoryGrantInfo" || n == "ThreadStat") continue;
                return ch;
            }
            return null;
        }

        /// <summary>RelOp 树意义上的直接子 RelOp（operator 元素内、且最近 RelOp 祖先是本 RelOp）。</summary>
        private static IEnumerable<XElement> ChildRelOps(XElement relOp)
        {
            var opEl = OperatorElement(relOp);
            if (opEl == null) yield break;
            foreach (var d in opEl.Descendants())
            {
                if (d.Name.LocalName != "RelOp") continue;
                var a = d.Parent;
                while (a != null && a.Name.LocalName != "RelOp") a = a.Parent;
                if (a != null && ReferenceEquals(a, relOp)) yield return d;
            }
        }

        private static string ActualRows(XElement relOp)
        {
            // 只统计本算子直属的 RunTimeInformation（嵌套子算子的计数属于它们自己的行）
            var rtis = relOp.Elements().Where(e => e.Name.LocalName == "RunTimeInformation").ToList();
            var opEl = OperatorElement(relOp);
            if (opEl != null) rtis.AddRange(opEl.Elements().Where(e => e.Name.LocalName == "RunTimeInformation"));
            long total = 0;
            var any = false;
            foreach (var rti in rtis)
                foreach (var rtc in rti.Elements().Where(e => e.Name.LocalName == "RunTimeCountersPerThread"))
                {
                    long v;
                    var raw = Attr(rtc, "ActualRows");
                    if (raw != null && long.TryParse(raw, out v)) { total += v; any = true; }
                }
            return any ? total.ToString() : null;
        }

        private static string WarningsText(XElement relOp)
        {
            var sources = relOp.Elements().Where(e => e.Name.LocalName == "Warnings").ToList();
            var opEl = OperatorElement(relOp);
            if (opEl != null) sources.AddRange(opEl.Elements().Where(e => e.Name.LocalName == "Warnings"));
            var names = new List<string>();
            foreach (var w in sources)
                foreach (var ch in w.Elements())
                    names.Add(ch.Name.LocalName);
            return names.Count == 0 ? null : string.Join(",", names.Distinct());
        }
    }
}

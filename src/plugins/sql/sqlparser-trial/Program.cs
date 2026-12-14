using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.SqlServer.Management.SqlParser.Parser;
using Microsoft.SqlServer.Management.SqlParser.SqlCodeDom;

namespace WinAgent.Sql.ParserTrial
{
    /// <summary>Stage 2：黄金矩阵——全部历史用户实录 + 极限断法，容错 AST 提取光标处作用域
    /// （别名→表/CTE），对照期望值断言；首例附 AST 形状转储。CaretMarker=唯一子串，其末尾即光标。</summary>
    internal static class Program
    {
        private sealed class Case
        {
            public string Name;
            public string Sql;
            public string CaretMarker;              // null=光标在文本末尾
            public string[] Expect;                 // "alias=Table"（| 分隔可接受备选）
        }

        private static readonly Case[] Matrix = new Case[]
        {
            new Case { Name = "replay1-where-trailing-dot", Sql = "select *\nfrom TPS_Employee a \nwhere a.", Expect = new[] { "a=TPS_Employee" } },
            new Case { Name = "replay2-midjoin-on-dot",
                Sql = "select * from TPS_Employee a INNER JOIN TKQ_CardData b on b.EmpAutoID=a.EmpAutoID INNER JOIN TPS_Employee c  on c. WHERE a.EmpNo='00030' and b.YYMMDD='20261023'",
                CaretMarker = "on c.", Expect = new[] { "a=TPS_Employee", "b=TKQ_CardData", "c=TPS_Employee" } },
            new Case { Name = "replay3-selectlist-before-from", Sql = "select a.\nFROM TPS_Employee a", CaretMarker = "select a.", Expect = new[] { "a=TPS_Employee" } },
            new Case { Name = "replay4-cte-body-where-dot", Sql = ";WITH xyz AS \n(\n\tselect *\n\tfrom TPS_Employee a\n\tWHERE a.\n)", CaretMarker = "WHERE a.", Expect = new[] { "a=TPS_Employee" } },
            new Case { Name = "replay5-cte-selectlist-cjk",
                Sql = ";WITH abc as (\n\tSELECT a.\n\tFROM  TPS_Employee a\n\tINNER JOIN TKQ_CardData b on b.EmpAutoID=a.EmpAutoID\n\tWHERE a.EmpNo ='00030' AND a.EmpName ='李海泉'\n)\nSELECT *\nFROM abc ",
                CaretMarker = "SELECT a.", Expect = new[] { "a=TPS_Employee", "b=TKQ_CardData" } },
            new Case { Name = "replay6-double-cte-sel",
                Sql = ";WITH abc(empno) as (\n\tSELECT a.EmpNo\n\tFROM TPS_Employee a\n)\nSELECT *\nFROM abc\n;\nWITH xyz(a,b,c) as (\nsel",
                Expect = new string[0] },
            new Case { Name = "replay7-from-prefix", Sql = "select * from tps_", Expect = new string[0] },
            new Case { Name = "replay8-hint-closed-connector", Sql = "select *\nfrom TPS_Employee WITH(NOLOCK)\nw", Expect = new string[0] },
            new Case { Name = "replay9-noas-cte", Sql = ";WITH xyz (\n\tSELECT *\n\tFROM TPS_Employee \n\tWHERE EmpNo ='00030'\n)\nSELECT *\nFROM x", Expect = new string[0] },
            new Case { Name = "replay10-bare-column-where", Sql = "select *\nfrom TPS_Employee \nWHERE emp", Expect = new[] { "a=TPS_Employee|TPS_Employee=TPS_Employee" } },
            new Case { Name = "extreme11-insert-columns", Sql = "INSERT INTO dbo.Orders (CustomerId, OrderDa", Expect = new string[0] },
            new Case { Name = "extreme12-subquery-in", Sql = "SELECT * FROM dbo.Big WHERE id IN (SELECT ref_id FROM dbo.Ref r WHERE r.", Expect = new[] { "r=Ref" } },
        };

        private static int Main(string[] args)
        {
            var outPath = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "sqlparser-trial-stage2.txt");
            if (args.Length > 1 && args[1] == "cteprobe")
            {
                using (var w2 = new StreamWriter(outPath, false, new System.Text.UTF8Encoding(true)))
                {
                    foreach (var sql in new[]
                    {
                        ";WITH xyz AS (\n\tSELECT * FROM TPS_Employee a\n)\nSELECT * FROM xyz",
                        ";WITH xyz (\n\tSELECT * FROM TPS_Employee a\n)\nSELECT * FROM xyz",
                        ";with abc as (\n select a.EmpNo\n from TPS_Employee a\n where a.EmpNo='00030' and\n)\nselect * from abc",
                        "WITH xyz(a,b,c) as (\nSELECT x.\nFROM TPS_Employee x",
                    })
                    {
                        w2.WriteLine("== " + sql.Substring(0, 20).Replace("\n", "\\n") + "…");
                        var r = Parser.Parse(sql);
                        w2.WriteLine("errors=" + r.Errors.Count());
                        foreach (var n in Descendants(r.Script))
                        {
                            var tn = n.GetType().Name;
                            if (tn.IndexOf("Cte", StringComparison.OrdinalIgnoreCase) >= 0
                                || tn.IndexOf("Common", StringComparison.OrdinalIgnoreCase) >= 0
                                || tn.IndexOf("WithClause", StringComparison.OrdinalIgnoreCase) >= 0
                                || tn.IndexOf("TableRef", StringComparison.OrdinalIgnoreCase) >= 0
                                || tn.IndexOf("QuerySpecification", StringComparison.OrdinalIgnoreCase) >= 0
                                || tn.IndexOf("FromClause", StringComparison.OrdinalIgnoreCase) >= 0)
                                w2.WriteLine("  [node] " + tn + " @" + Member(n.StartLocation, "Offset") + ".." + Member(n.EndLocation, "Offset")
                                    + (tn.IndexOf("TableRef", StringComparison.OrdinalIgnoreCase) >= 0 ? " members=" + DumpMembers(n) : ""));
                        }
                    }
                }
                Console.WriteLine("written: " + outPath);
                return 0;
            }
            using (var w = new StreamWriter(outPath, false, new System.Text.UTF8Encoding(true)))
            {
                int pass = 0, fail = 0;
                var asm = typeof(SqlScript).Assembly;
                w.WriteLine("dll=" + new FileInfo(asm.Location).Length + " bytes");
                foreach (var c in Matrix)
                {
                    w.WriteLine();
                    w.WriteLine("== " + c.Name + " ==");
                    try
                    {
                        var result = Parser.Parse(c.Sql);
                        int errs = result.Errors == null ? 0 : result.Errors.Count();
                        int caret = c.CaretMarker == null ? c.Sql.Length : c.Sql.IndexOf(c.CaretMarker, StringComparison.Ordinal) + c.CaretMarker.Length;
                        var scope = ExtractScope(result.Script, c.Sql, caret, w);
                        bool ok = true;
                        foreach (var exp in c.Expect)
                        {
                            var alts = exp.Split('|');
                            if (!alts.Any(a => Hit(scope, a))) { ok = false; w.WriteLine("  MISS: " + exp + " (scope=" + string.Join(";", scope.Select(kv => kv.Key + "=" + kv.Value)) + ")"); }
                        }
                        w.WriteLine((ok ? "  PASS" : "  FAIL") + " errors=" + errs);
                        if (ok) pass++; else fail++;
                    }
                    catch (Exception ex)
                    {
                        w.WriteLine("  EX: " + ex.GetType().Name + ": " + ex.Message);
                        fail++;
                    }
                }
                w.WriteLine();
                w.WriteLine("RESULT pass=" + pass + " fail=" + fail);
            }
            Console.WriteLine("written: " + outPath);
            return 0;
        }

        private static bool Hit(List<KeyValuePair<string, string>> scope, string exp)
        {
            var seg = exp.Split('=');
            return scope.Any(kv => string.Equals(kv.Key, seg[0], StringComparison.OrdinalIgnoreCase)
                && string.Equals(kv.Value, seg[1], StringComparison.OrdinalIgnoreCase));
        }

        private static List<KeyValuePair<string, string>> ExtractScope(SqlScript script, string sql, int caret, StreamWriter w)
        {
            var list = new List<KeyValuePair<string, string>>();
            _caretOffset = caret;
            var all = Descendants(script).ToList();
            if (!_dumped)
            {
                _dumped = true;
                w.WriteLine("  caret offset=" + caret + "，首例 AST 形状：");
                foreach (var n in all.Take(80))
                {
                    w.WriteLine("  [node] " + n.GetType().Name + " @" + Member(n.StartLocation, "Offset") + ".." + Member(n.EndLocation, "Offset"));
                    if (IsTableRef(n) || n.GetType().Name == "SqlIdentifier" || n.GetType().Name.Contains("ObjectIdentifier"))
                        w.WriteLine("      props=" + DumpMembers(n));
                }
            }
            foreach (var frame in all.Where(IsQueryFrame).OrderByDescending(f => DepthOf(f)))
            {
                if (!Contains(frame, 0, 0)) continue;   // 偏移量口径（_caretOffset）
                foreach (var t in Descendants(frame).Where(IsTableRef)) AddTable(list, t);
                break;   // 最深含光标的帧
            }
            if (list.Count == 0)
                foreach (var t in all.Where(IsTableRef)) AddTable(list, t);
            return list;
        }

        private static bool _dumped;

        private static IEnumerable<string> TableProps(SqlCodeObject t)
        {
            foreach (var p in t.GetType().GetProperties())
            {
                if (p.GetIndexParameters().Length > 0) continue;
                if (p.Name == "ObjectName" || p.Name == "TableName" || p.Name == "Name" || p.Name == "Alias")
                    yield return p.Name + "=" + SafeVal(t, p);
            }
        }

        private static string SafeVal(object o, PropertyInfo p)
        {
            try { var v = p.GetValue(o, null); return v == null ? "null" : v.ToString(); }
            catch { return "?"; }
        }

        private static int Member(object o, params string[] names)
        {
            try
            {
                var t = o.GetType();
                foreach (var name in names)
                {
                    var f = t.GetField(name); if (f != null) return Convert.ToInt32(f.GetValue(o));
                    var p = t.GetProperty(name); if (p != null) return Convert.ToInt32(p.GetValue(o, null));
                }
            }
            catch { }
            return -1;
        }

        private static string DumpMembers(object o)
        {
            try
            {
                var t = o.GetType();
                var parts = new List<string>();
                foreach (var f in t.GetFields()) parts.Add("f:" + f.Name + "=" + f.GetValue(o));
                foreach (var p in t.GetProperties())
                    if (p.GetIndexParameters().Length == 0)
                        try { parts.Add("p:" + p.Name + "=" + p.GetValue(o, null)); } catch { parts.Add("p:" + p.Name + "=?"); }
                return string.Join(" | ", parts);
            }
            catch { return "?"; }
        }

        private static string LocOf(SqlCodeObject n)
        {
            try { return Member(n.StartLocation, "Line", "iStartLine", "StartLine") + ":" + Member(n.StartLocation, "Column", "iStartColumn", "StartColumn") + "-" + Member(n.EndLocation, "Line", "iEndLine", "EndLine") + ":" + Member(n.EndLocation, "Column", "iEndColumn", "EndColumn"); }
            catch { return "?"; }
        }

        private static int DepthOf(SqlCodeObject n)
        {
            int d = 0;
            for (var p = n.Parent; p != null; p = p.Parent) d++;
            return d;
        }

        private static bool Contains(SqlCodeObject n, int line, int col)
        {
            try
            {
                // Location 真成员 = LineNumber/ColumnNumber/Offset（Stage2 转储实证）——直接用偏移量
                int so = Member(n.StartLocation, "Offset");
                int eo = Member(n.EndLocation, "Offset");
                if (so < 0 || eo < so) return false;
                int caret = _caretOffset;
                return caret >= so && caret <= eo;
            }
            catch { return false; }
        }

        private static int _caretOffset;

        private static IEnumerable<SqlCodeObject> Descendants(SqlCodeObject root)
        {
            yield return root;
            IReadOnlyList<SqlCodeObject> children;
            try { children = root.Children as IReadOnlyList<SqlCodeObject> ?? root.Children.ToList(); }
            catch { yield break; }
            foreach (var c in children)
                foreach (var d in Descendants(c))
                    yield return d;
        }

        private static bool IsQueryFrame(SqlCodeObject n)
        {
            var t = n.GetType().Name;
            return t.IndexOf("QuerySpecification", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsTableRef(SqlCodeObject n)
        {
            var t = n.GetType().Name;
            return t.IndexOf("TableRef", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void AddTable(List<KeyValuePair<string, string>> list, SqlCodeObject t)
        {
            try
            {
                // 名字在 ObjectIdentifier 子树（SqlTableRefExpression → …ObjectIdentifier → SqlIdentifier 段）；
                // 别名在 Alias 属性——不得把别名的标识符混进名字段
                var oid = Descendants(t).FirstOrDefault(d => d.GetType().Name.Contains("ObjectIdentifier"));
                SqlCodeObject nameSource = oid ?? t;
                var parts = Descendants(nameSource)
                    .Where(d => d.GetType().Name == "SqlIdentifier")
                    .Select(IdentText)
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToList();
                if (parts.Count == 0) return;
                var name = parts.Last();   // schema.table 取末段（与现有引擎口径一致）
                string alias = null;
                var ap = t.GetType().GetProperty("Alias");
                if (ap != null) { var v = ap.GetValue(t, null); if (v != null) alias = v.ToString(); }
                if (string.IsNullOrEmpty(alias)) alias = name;
                if (!list.Any(kv => string.Equals(kv.Key, alias, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new KeyValuePair<string, string>(alias, name));
            }
            catch { }
        }

        private static string IdentText(SqlCodeObject id)
        {
            foreach (var p in id.GetType().GetProperties())
            {
                if (p.GetIndexParameters().Length > 0) continue;
                var v = SafeVal(id, p);
                if (!string.IsNullOrEmpty(v) && v != "?" && !bool.TrueString.Equals(v, StringComparison.OrdinalIgnoreCase) && v.Length < 200
                    && (p.Name == "Value" || p.Name == "Name" || p.Name == "Text" || p.Name == "Identifier" || p.Name == "Sql"))
                    return v;
            }
            return null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WinAgent.Sql.Plugin
{
    public sealed class SqlSnippetDefinition
    {
        public string Id;
        public string Prefix;
        public string Title;
        public string Description;
        public string Body;   // \n 模板；Instantiate 按编辑器换行归一
    }

    /// <summary>Tab 停靠位（实例化后文本中的绝对偏移——会话按 diff 修正）。</summary>
    public sealed class SqlSnippetStop
    {
        public int Start;
        public int Length;
        public string Default;

        /// <summary>已被用户填值（会话推进时跳过；不参与相交判定）。</summary>
        public bool Consumed;
    }

    public sealed class SqlSnippetInstance
    {
        public string Text;
        public List<SqlSnippetStop> Stops = new List<SqlSnippetStop>();
        /// <summary>$0 最终光标（文本内偏移；只落光标不做选中停靠位）。</summary>
        public int FinalCaret;
    }

    /// <summary>
    /// SQL 代码片段（F5，2026-11-07）：内置 7 模板 + ${n:默认} 停靠位解析/实例化。
    /// 纯函数无 UI；CRLF 按调用方给的换行归一后再算停靠位（插入后调用方还会按实际
    /// 编辑器文本 Parse 复核——TextBox 可能把 LF 归一成 CRLF）。
    /// </summary>
    public static class SqlSnippetEngine
    {
        private static readonly List<SqlSnippetDefinition> Definitions = new List<SqlSnippetDefinition>
        {
            new SqlSnippetDefinition
            {
                Id = "ssf", Prefix = "ssf", Title = "SELECT * FROM",
                Description = "查询模板",
                Body = "SELECT *\nFROM ${1:dbo.Table}\nWHERE ${2:1 = 1}$0",
            },
            new SqlSnippetDefinition
            {
                Id = "sel", Prefix = "sel", Title = "SELECT 列清单",
                Description = "选择列查询",
                Body = "SELECT ${1:columns}\nFROM ${2:dbo.Table}\nWHERE ${3:1 = 1}$0",
            },
            new SqlSnippetDefinition
            {
                Id = "ins", Prefix = "ins", Title = "INSERT 插入行",
                Description = "插入语句",
                Body = "INSERT INTO ${1:dbo.Table} (${2:columns})\nVALUES (${3:values})$0",
            },
            new SqlSnippetDefinition
            {
                Id = "upd", Prefix = "upd", Title = "UPDATE 更新行",
                Description = "更新语句",
                Body = "UPDATE ${1:dbo.Table}\nSET ${2:column} = ${3:value}\nWHERE ${4:1 = 1}$0",
            },
            new SqlSnippetDefinition
            {
                Id = "del", Prefix = "del", Title = "DELETE 删除行",
                Description = "删除语句",
                Body = "DELETE FROM ${1:dbo.Table}\nWHERE ${2:1 = 1}$0",
            },
            new SqlSnippetDefinition
            {
                Id = "join", Prefix = "join", Title = "JOIN 两表连接",
                Description = "连接查询",
                Body = "SELECT ${1:a.columns}\nFROM ${2:dbo.TableA} a\nJOIN ${3:dbo.TableB} b ON b.${4:id} = a.${5:id}$0",
            },
            new SqlSnippetDefinition
            {
                Id = "cte", Prefix = "cte", Title = "CTE 公用表表达式",
                Description = "CTE 模板",
                Body = "WITH ${1:cte} AS (\n    SELECT ${2:*}\n    FROM ${3:dbo.Table}\n)\nSELECT *\nFROM ${1:cte}$0",
            },
        };

        public static IReadOnlyList<SqlSnippetDefinition> All { get { return Definitions; } }

        public static SqlSnippetDefinition Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var d in Definitions)
                if (string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }

        /// <summary>片段候选（只在 general 位、前缀长度 ≥2 且与触发词精确相等时出现；
        /// Title 带触发词（展示），MatchKey=触发词走弹窗过滤）。</summary>
        public static List<CompletionCandidate> Candidates(string prefix)
        {
            var list = new List<CompletionCandidate>();
            if (string.IsNullOrEmpty(prefix)) return list;
            var p = prefix.StartsWith("[", StringComparison.Ordinal) ? prefix.Substring(1) : prefix;
            if (p.Length < 2) return list;
            foreach (var d in Definitions)
            {
                if (!string.Equals(d.Prefix, p, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new CompletionCandidate
                {
                    Title = d.Prefix + "  " + d.Title,
                    Subtitle = d.Description,
                    Kind = "snippet",
                    InsertText = null,
                    MatchKey = d.Prefix,
                    SnippetId = d.Id,
                });
            }
            return list;
        }

        /// <summary>模板实例化：\n 先按 newLine 归一，再解析 ${n:默认}/$n/$0 停靠位。
        /// 重复编号（如 CTE 名）只在首个出现处生成停靠位，其余仅输出默认文本。</summary>
        public static SqlSnippetInstance Instantiate(SqlSnippetDefinition def, string newLine)
        {
            if (def == null) return null;
            return Parse(NormalizeNewLines(def.Body ?? "", newLine));
        }

        public static string NormalizeNewLines(string body, string newLine)
        {
            var nl = string.IsNullOrEmpty(newLine) ? "\r\n" : newLine;
            var s = (body ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            return s.Replace("\n", nl);
        }

        /// <summary>解析已实例化文本的停靠位（插入后按编辑器实际文本复核——WPF 归一换行时
        /// 偏移仍准确）。无占位符时 FinalCaret=文本末尾。</summary>
        public static SqlSnippetInstance Parse(string text)
        {
            var inst = new SqlSnippetInstance { Text = text ?? "", FinalCaret = -1 };
            if (string.IsNullOrEmpty(text)) return inst;
            var sb = new StringBuilder(text.Length);
            var seen = new HashSet<int>();
            int i = 0;
            while (i < text.Length)
            {
                if (text[i] == '$' && i + 1 < text.Length)
                {
                    if (text[i + 1] == '{')
                    {
                        int close = text.IndexOf('}', i + 2);
                        if (close > i)
                        {
                            string inner = text.Substring(i + 2, close - i - 2);
                            int colon = inner.IndexOf(':');
                            string num = colon >= 0 ? inner.Substring(0, colon) : inner;
                            string def = colon >= 0 ? inner.Substring(colon + 1) : "";
                            int n;
                            if (int.TryParse(num, out n) && n >= 0)
                            {
                                AppendStop(inst, sb, seen, n, def);
                                i = close + 1;
                                continue;
                            }
                        }
                    }
                    else if (char.IsDigit(text[i + 1]))
                    {
                        int j = i + 1;
                        while (j < text.Length && char.IsDigit(text[j])) j++;
                        int n;
                        if (int.TryParse(text.Substring(i + 1, j - i - 1), out n))
                        {
                            AppendStop(inst, sb, seen, n, "");
                            i = j;
                            continue;
                        }
                    }
                }
                sb.Append(text[i]);
                i++;
            }
            inst.Text = sb.ToString();
            if (inst.FinalCaret < 0) inst.FinalCaret = inst.Text.Length;
            return inst;
        }

        private static void AppendStop(SqlSnippetInstance inst, StringBuilder sb, HashSet<int> seen, int n, string def)
        {
            if (n == 0) { inst.FinalCaret = sb.Length; return; }   // $0：只记最终光标
            if (seen.Add(n))
                inst.Stops.Add(new SqlSnippetStop { Start = sb.Length, Length = def.Length, Default = def });
            sb.Append(def);
        }

        /// <summary>把实例化文本上的停靠位重定位到编辑器实际文本（WPF TextBox 会把 LF 归一成
        /// CRLF，实例化文本与落盘文本仅换行可能不同）。成功=改写 stops.Start 并给出最终光标；
        /// 失败=调用方放弃会话（不猜偏移）。</summary>
        public static bool TryRelocateStops(string expected, string actual, List<SqlSnippetStop> stops,
            int finalCaret, out int mappedFinalCaret)
        {
            mappedFinalCaret = 0;
            if (expected == null || actual == null || stops == null) return false;
            if (string.Equals(expected, actual, StringComparison.Ordinal))
            {
                mappedFinalCaret = Math.Max(0, finalCaret);
                return true;
            }
            var map = new int[expected.Length + 1];
            int i = 0, j = 0;
            while (i < expected.Length)
            {
                if (j >= actual.Length) return false;
                char e = expected[i], a = actual[j];
                if (e == a) { i++; j++; }
                else if (e == '\r' && i + 1 < expected.Length && expected[i + 1] == '\n' && a == '\n') { i += 2; j++; }
                else if (e == '\n' && a == '\r' && j + 1 < actual.Length && actual[j + 1] == '\n') { i++; j += 2; }
                else return false;
                map[i] = j;
            }
            if (j != actual.Length) return false;
            foreach (var st in stops)
            {
                if (st.Start < 0 || st.Start > expected.Length) return false;
                st.Start = map[st.Start];
            }
            mappedFinalCaret = finalCaret >= 0 && finalCaret <= expected.Length
                ? map[finalCaret] : actual.Length;
            return true;
        }

        /// <summary>片段说明（补全副标题/悬停）。</summary>
        public static string Describe(string id)
        {
            var d = Find(id);
            return d != null ? d.Description : null;
        }
    }
}

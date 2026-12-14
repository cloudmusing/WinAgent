using System;
using System.Collections.Generic;
using System.Linq;

namespace WinAgent.Sql.Plugin
{
    /// <summary>补全候选（引擎产出；弹窗只管展示）。</summary>
    public sealed class CompletionCandidate
    {
        public string Title;
        public string Subtitle;
        /// <summary>Kind ∈ keyword|table|view|synonym|proc|func|tvf|seq|column|schema</summary>
        public string Kind;
        /// <summary>实际插入文本（默认=Title；成员位列名等特例由构造方定）。</summary>
        public string InsertText;
        /// <summary>悬停完整提示（多行；null=无）——列项给全量属性（SQL Prompt 悬停式）。</summary>
        public string Tooltip;
        /// <summary>置顶档：主键/IDENTITY 列（或建基其上的连接条件）——排序在精确/前缀档之后、
        /// 其余列之前（2026-10-27 用户需求五：主键、identity 列排位优先）。</summary>
        public bool KeyFirst;
        /// <summary>历史使用频度软加权（0..1000，2026-11-07 F2）：只在对象组内、KeyFirst/join/
        /// KeywordTop 之后参与排序——不得压过关键字与键列；0=无信号（旧顺序等序）。</summary>
        public int RankBoost;
        /// <summary>片段会话 id（2026-11-07 F5）：非空=插入后启动 Tab 停靠位会话；null=普通候选。</summary>
        public string SnippetId;
        /// <summary>弹窗过滤键（2026-11-07 F5）：片段标题带触发词前缀展示，但过滤必须按
        /// 触发词本身精确匹配；null=用 Title。</summary>
        public string MatchKey;
    }

    /// <summary>
    /// 补全引擎（C1，纯逻辑无 UI，实施方案 §1/§4 + §11.3）：触发判定/词根区间/上下文位分类/
    /// 串注释内抑制/候选合并排序截断。输入只依赖字符串与目录快照——单测无库无 UI。
    /// </summary>
    public static class SqlCompletionEngine
    {
        public const int MaxItems = 200;

        // ── 系统目录视图内置清单（2026-10-25 用户实录：FROM sys. 不弹候选）──
        // 服务器级系统视图不在用户库目录快照里（快照查的是 sys.tables/sys.views 的用户对象），
        // schema 位补全在目录里找不到 sys 架构 → 空列表。内置常用 sys / INFORMATION_SCHEMA
        // 视图（2005+ 全兼容；dm_* 视图按视图对待，cross apply 的表值函数标 tvf）。
        private static readonly CatalogObject[] SystemSchemaObjects = BuildSystemSchemaObjects();

        private static CatalogObject[] BuildSystemSchemaObjects()
        {
            var list = new List<CatalogObject>();
            Action<string, string, string> add = (schema, name, kind) =>
                list.Add(new CatalogObject { Schema = schema, Name = name, Kind = kind });
            foreach (var n in new[]
            {
                "all_columns", "all_parameters", "all_views", "all_sql_modules", "allocation_units",
                "columns", "computed_columns", "database_principals", "database_permissions", "databases",
                "default_constraints", "check_constraints", "extended_properties", "filegroups", "files",
                "foreign_key_columns", "foreign_keys", "identity_columns", "index_columns", "indexes",
                "key_constraints", "objects", "parameters", "partition_functions", "partition_range_values",
                "partition_schemes", "partitions", "procedures", "schemas", "sequences", "sql_modules",
                "synonyms", "triggers", "types", "views",
                "dm_db_partition_stats", "dm_exec_connections", "dm_exec_query_stats", "dm_exec_requests",
                "dm_exec_sessions", "dm_os_sys_info", "dm_tran_locks",
            })
                add("sys", n, "view");
            foreach (var n in new[] { "dm_exec_sql_text", "dm_db_index_physical_stats" })
                add("sys", n, "tvf");
            foreach (var n in new[]
            {
                "CHECK_CONSTRAINTS", "COLUMNS", "COLUMN_DOMAIN_USAGE", "CONSTRAINT_COLUMN_USAGE",
                "CONSTRAINT_TABLE_USAGE", "KEY_COLUMN_USAGE", "PARAMETERS", "REFERENTIAL_CONSTRAINTS",
                "ROUTINES", "ROUTINE_COLUMNS", "SCHEMATA", "TABLES", "TABLE_CONSTRAINTS", "VIEWS",
                "VIEW_TABLE_USAGE",
            })
                add("INFORMATION_SCHEMA", n, "view");
            return list.ToArray();
        }

        /// <summary>系统架构判定（sys / INFORMATION_SCHEMA）——作用域表校验放行（目录里本来
        /// 就没有它们，不能因"不在目录"拦掉 sys.objects 别名的列补全）。</summary>
        internal static bool IsSystemSchema(string schema)
        {
            return string.Equals(schema, "sys", StringComparison.OrdinalIgnoreCase)
                || string.Equals(schema, "INFORMATION_SCHEMA", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>上下文位（决定候选集）。</summary>
        public sealed class Context
        {
            /// <summary>member（`别名.`/`schema.`/`表.` 点后）| objectAfterFrom（FROM/JOIN 后对象位）| general（关键字+对象）</summary>
            public string Mode;
            /// <summary>member 位：点号前的限定词（别名/schema/表名）。</summary>
            public string Qualifier;
            public string Prefix;         // 过滤词根（最后一个点之后的部分；可为空）
            public int ReplaceStart;      // 提交时替换区间起点
            public int ReplaceEnd;        // 提交时替换区间终点（=光标）
            /// <summary>joinOn 位：紧邻 ON 的词（刚 JOIN 表源的别名/表名，WITH(…) 提示段已跳；
            /// null/空=提取不到，刚 JOIN 表回退末位非 CTE 表）。</summary>
            public string JoinOnHead;
            /// <summary>EXEC/EXECUTE 位（含 @ret = 承接）——general 位收窄为只出过程/同义词
            ///（2026-10-27 情景式：那里要的是过程名，关键字/列名/表视图都是噪音）。</summary>
            public bool ExecPosition;
            /// <summary>targetColumns 位（DML 列位）：目标表裸名——INSERT INTO 表 ( 列清单位 /
            /// UPDATE 表 SET 位，只出该表列（2026-10-27 情景式收窄续）。</summary>
            public string TargetTable;
            /// <summary>general 位关键字白名单（子句位置门；null=不过滤）——2026-10-24 用户需求：
            /// FROM 表源后 w 只该出 WHERE 不该出 WHEN（语法位置预测，SSMS/SQL Prompt 同款折中）。</summary>
            public HashSet<string> KeywordGate;
        }

        /// <summary>输入刚敲的字符是否值得触发自动补全（'(' 触发后经 Classify 精判——
        /// WITH( 表提示位才弹，普通函数/IN 的 '(' 位 Classify 返 null 自然关）。</summary>
        public static bool ShouldAutoTrigger(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$' || c == '.' || c == '[' || c == ']' || c == '(';
        }

        /// <summary>光标是否落在字符串/注释内部（不弹窗——审核 R3-P1）。括号名 `[Or` 不算
        /// （未闭合括号名正是补全词根的合法形态，SSMS 同款）；字符串与注释必须抑制。
        /// 按**光标位置**判定：闭符在光标之后=光标仍在串/注释内（2026-11-07 用户实录
        /// 「两个单引号('')中输入文本内容时不应有补全提示」——旧实现前视到闭符即判闭合，
        /// 引号对内打字被误判为串外）。</summary>
        public static bool InsideStringOrComment(string text, int caret)
        {
            if (string.IsNullOrEmpty(text) || caret <= 0) return false;
            int i = 0, n = Math.Min(caret, text.Length);
            while (i < n)
            {
                char c = text[i];
                if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
                {
                    int j = i;
                    while (j < text.Length && text[j] != '\n') j++;
                    if (j >= n) return true;   // 行注释延续到光标
                    i = j + 1;
                }
                else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    int j = i + 2, cd = 1;
                    bool closed = false;
                    while (j < text.Length && cd > 0)
                    {
                        if (text[j] == '/' && j + 1 < text.Length && text[j + 1] == '*') { cd++; j += 2; }
                        else if (text[j] == '*' && j + 1 < text.Length && text[j + 1] == '/') { cd--; j += 2; if (cd == 0) closed = true; }
                        else j++;
                    }
                    if (!closed || caret < j) return true;   // 未闭合或闭符在光标之后=光标仍在注释内
                    i = j;
                }
                else if (c == '\'')
                {
                    int j = i + 1;
                    bool closed = false;
                    while (j < text.Length)
                    {
                        if (text[j] == '\'')
                        {
                            if (j + 1 < text.Length && text[j + 1] == '\'') { j += 2; continue; }
                            j++; closed = true; break;
                        }
                        j++;
                    }
                    if (!closed || caret < j) return true;   // 未闭合或闭引号在光标之后=光标仍在字面量内
                    i = j;
                }
                else i++;
            }
            return false;
        }

        // ── 查看定义：光标处对象引用解析（F12/右键菜单共用，2026-10-28 查看定义方案 §1）──

        /// <summary>光标所在的对象引用。Start..End=原文 span（含端点语义：caret==End 也算命中，
        /// 覆盖「双击选词/拖选后光标在活动端」常态）。</summary>
        public sealed class ObjectRef
        {
            public string Db, Schema, Name;
            public int Start, End;
        }

        /// <summary>提取光标所在的对象引用（1-3 段限定名；段间点两侧允许空白含换行，注释断链；
        /// 括号段 [..] 含 ]] 转义）。拒绝：字符串/注释内（自带跳过扫描，不依赖
        /// InsideStringOrComment）；4 段以上链（链接服务器
        /// 形态）；非括号段以 # 开头（临时表）；@ 变量；name（无 schema 时）或 schema 段命中
        /// T-SQL 关键字。返回 null=无可解析引用（F12 静默/菜单灰）。纯词法一次扫描。</summary>
        public static ObjectRef ResolveObjectReferenceAt(string text, int caret)
        {
            if (string.IsNullOrEmpty(text) || caret < 0 || caret > text.Length) return null;
            int i = 0, n = text.Length;
            while (i < n)
            {
                char c = text[i];
                if (c == '\'' || (c == '-' && i + 1 < n && text[i + 1] == '-') || (c == '/' && i + 1 < n && text[i + 1] == '*'))
                {
                    i = SkipStringOrComment(text, i);   // 串/注释整段跳过——光标落其内自然无链命中
                    continue;
                }
                if (char.IsLetter(c) || c == '_' || c == '#' || c == '$' || c == '[')
                {
                    // @ 变量尾词防护：'@' 不是段首字符，但其后的词字符会独立成链（@rc → rc）——
                    // 整词跳过（变量不是对象引用）
                    if (i > 0 && text[i - 1] == '@')
                    {
                        while (i < n && IsRefWordChar(text[i])) i++;
                        continue;
                    }
                    int end;
                    var rawSegs = ParseReferenceChain(text, i, out end);
                    if (rawSegs != null && rawSegs.Count > 0 && i <= caret && caret <= end)
                        return BuildObjectRef(rawSegs, i, end);
                    i = end > i ? end : i + 1;
                    continue;
                }
                i++;
            }
            return null;
        }

        /// <summary>跳过 i 处起始的字符串（'' 转义）/行注释/块注释（嵌套 /* */），返回段落之后的位置
        ///（未闭合=文本末尾）。</summary>
        private static int SkipStringOrComment(string text, int i)
        {
            int n = text.Length;
            char c = text[i];
            if (c == '\'')
            {
                int j = i + 1;
                while (j < n)
                {
                    if (text[j] == '\'')
                    {
                        if (j + 1 < n && text[j + 1] == '\'') { j += 2; continue; }
                        return j + 1;
                    }
                    j++;
                }
                return n;
            }
            if (c == '-')
            {
                int j = i;
                while (j < n && text[j] != '\n') j++;
                return j < n ? j + 1 : n;
            }
            // 块注释（嵌套——与 InsideStringOrComment 同口径）
            int k = i + 2, depth = 1;
            while (k < n && depth > 0)
            {
                if (k + 1 < n && text[k] == '/' && text[k + 1] == '*') { depth++; k += 2; }
                else if (k + 1 < n && text[k] == '*' && text[k + 1] == '/') { depth--; k += 2; }
                else k++;
            }
            return k;
        }

        /// <summary>从 from 起贪心解析整条限定名链（段=非括号词或 [..] 括号段；点两侧仅空白可穿越，
        /// 注释断链）。返回原始段串（含括号定界符，后续交 SqlObjectName.TryParse 拆段）；end=链尾后
        /// 一位。无段返回 null。</summary>
        private static List<string> ParseReferenceChain(string text, int from, out int end)
        {
            end = from;
            var segs = new List<string>();
            int i = from, n = text.Length;
            while (true)
            {
                int segEnd;
                string raw;
                if (!ParseReferenceSegment(text, i, out segEnd, out raw)) break;
                segs.Add(raw);
                i = segEnd;
                // 点两侧仅空白（含换行）；注释断链（方案 §1 裁定：点穿越注释即止）
                int j = i;
                while (j < n && char.IsWhiteSpace(text[j])) j++;
                if (j >= n || text[j] != '.') break;
                j++;
                while (j < n && char.IsWhiteSpace(text[j])) j++;
                // 下一段必须真起于合法段首字符，否则链止于点前
                if (j >= n) break;
                char nx = text[j];
                if (!(char.IsLetter(nx) || nx == '_' || nx == '#' || nx == '$' || nx == '[')) break;
                i = j;
            }
            if (segs.Count > 0) end = i;
            return segs.Count > 0 ? segs : null;
        }

        /// <summary>解析单个引用段：非括号=[A-Za-z0-9_#$] 连续串；括号=[..] 含 ]] 转义（未闭合=整链
        /// 无效）。段内容为空（“[]”）也无效。</summary>
        private static bool ParseReferenceSegment(string text, int i, out int segEnd, out string raw)
        {
            segEnd = i;
            raw = null;
            int n = text.Length;
            if (text[i] == '[')
            {
                int j = i + 1;
                var sb = new System.Text.StringBuilder().Append('[');
                bool closed = false;
                while (j < n)
                {
                    if (text[j] == ']')
                    {
                        if (j + 1 < n && text[j + 1] == ']') { sb.Append("]]"); j += 2; continue; }
                        sb.Append(']');
                        j++;
                        closed = true;
                        break;
                    }
                    sb.Append(text[j]);
                    j++;
                }
                if (!closed || j - i <= 2) return false;   // 未闭合 / “[]” 空段
                segEnd = j;
                raw = sb.ToString();
                return true;
            }
            // 非括号段：链首入口已保证首字符合法（字母/_/#/$）；此处只管连续性。
            // 首字符为 # 的段（临时表）解析允许、组装时拒绝（方案 §1 拒绝规则）。
            int k = i;
            while (k < n && IsRefWordChar(text[k])) k++;
            if (k == i) return false;
            segEnd = k;
            raw = text.Substring(i, k - i);
            return true;
        }

        private static bool IsRefWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '#' || c == '$';
        }

        /// <summary>链→ObjectRef 组装与拒绝规则：>3 段（四段名链接服务器形态）；非括号段以 # 开头；
        /// 关键字（name 无 schema 时 / schema 段）。SqlObjectName.TryParse 负责括号拆段。</summary>
        private static ObjectRef BuildObjectRef(List<string> rawSegs, int start, int end)
        {
            if (rawSegs.Count > 3) return null;
            foreach (var s in rawSegs)
                if (s[0] != '[' && (s[0] == '#' || char.IsDigit(s[0]))) return null;
            string db, schema, name;
            if (!SqlObjectName.TryParse(string.Join(".", rawSegs), out db, out schema, out name)) return null;
            if (string.IsNullOrEmpty(name)) return null;
            if (string.IsNullOrEmpty(schema))
            {
                if (TSqlKeywords.IsKeyword(name)) return null;
            }
            else if (TSqlKeywords.IsKeyword(schema)) return null;
            return new ObjectRef { Db = db, Schema = schema, Name = name, Start = start, End = end };
        }

        /// <summary>解析光标处的补全上下文（词根区间 + 上下文位 + 限定词）。无词根返回 null（不弹）。</summary>
        public static Context Classify(string text, int caret)
        {
            if (string.IsNullOrEmpty(text) || caret <= 0 || caret > text.Length) return null;
            int i = caret - 1;
            // 词根回扫：标识符字符 + . + 括号名（[Or 部分）
            while (i >= 0)
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$' || c == '.' || c == '[' || c == ']') i--;
                else break;
            }
            int start = i + 1;
            bool hasRoot = start < caret;
            // 表提示位（2026-10-24 用户需求：FROM/JOIN 表源的 WITH( 后应出 NOLOCK/TABLOCK）：
            // 向前找 [空白]'('[空白]WITH 且 WITH 处于表源刚结束位（关键字门判定——与 CTE WITH 区分）；
            // 无词根（紧跟 '(' 后）也弹
            if (IsTableHintOpen(text, hasRoot ? start : caret))
            {
                return new Context
                {
                    Mode = "tableHint",
                    Prefix = hasRoot ? text.Substring(start, caret - start) : "",
                    ReplaceStart = hasRoot ? start : caret,
                    ReplaceEnd = caret,
                };
            }
            if (!hasRoot)
            {
                // JOIN ON 条件位（2026-10-27 用户需求二）：ON 后条件首位——空词根经 Ctrl+Space
                // 强弹进入（普通触发字符落在空词根上的形态本就归 Classify 返 null）
                int onAt = JoinOnWordStart(text, caret);
                if (onAt >= 0)
                    return new Context { Mode = "joinOn", Prefix = "", ReplaceStart = caret, ReplaceEnd = caret, JoinOnHead = WordBeforeOn(text, onAt) };
                // DML 列清单位（'(' 触发字符即弹——insert into 表 ( 后直接出目标表列）
                string dml0;
                if (TryDmlColumnPosition(text, caret, out dml0))
                    return new Context { Mode = "targetColumns", Prefix = "", ReplaceStart = caret, ReplaceEnd = caret, TargetTable = dml0 };
                return null;   // 光标左侧无词根
            }
            string token = text.Substring(start, caret - start);
            if (string.IsNullOrEmpty(token)) return null;

            var ctx = new Context { ReplaceStart = start, ReplaceEnd = caret };

            // 成员位：token 以 '.' 结尾（含 "dbo." / "a." / "dbo.Or.."? 空段点结尾即成员）
            if (token.EndsWith(".", StringComparison.Ordinal))
            {
                ctx.Mode = "member";
                ctx.Qualifier = token.Substring(0, token.Length - 1);
                // 限定词里再含 '.'（如 "a.b"）→ 取整段按 schema.object 处理（一期：schema 位=末段）
                int lastDot = ctx.Qualifier.LastIndexOf('.');
                if (lastDot >= 0) ctx.Qualifier = ctx.Qualifier.Substring(lastDot + 1);
                ctx.Prefix = "";
                // 替换区间=点号之后（词根空）
                ctx.ReplaceStart = caret;
                MarkOnConditionMember(text, start, ctx);   // ON 条件首位的成员位（on a.）——连接条件并入
                return ctx;
            }

            // 过滤词根 = 最后一个点之后的段；替换区间同步缩到该段
            int dot = token.LastIndexOf('.');
            if (dot >= 0)
            {
                // 带点词根（a.w / dbo.Or）＝成员位续打：限定词=最后一个点之前的末段，前缀=点后段
                // （2026-10-24 用户实测：a. 出列名后续打 a.w 被归 general 位——列名不再续滤）。
                ctx.Prefix = token.Substring(dot + 1);
                ctx.ReplaceStart = start + dot + 1;
                var q = token.Substring(0, dot);
                int qDot = q.LastIndexOf('.');
                if (qDot >= 0) q = q.Substring(qDot + 1);
                if (IsPlausibleQualifier(q))
                {
                    ctx.Mode = "member";
                    ctx.Qualifier = q;
                    MarkOnConditionMember(text, start, ctx);   // ON 条件首位的成员位（on a.Em）——连接条件并入
                }
                else
                {
                    ctx.Mode = "general";   // 数字词根（1.5）等非限定词形态——不当成员位
                }
            }
            else
            {
                ctx.Prefix = token;
                ctx.Mode = "general";
                // JOIN ON 条件首位（2026-10-27 用户需求二）：dot-free 词根紧邻 ON 词后（打别名
                // 首字母）→ 整词连接条件位。带点词根（a. / a.Emp）不进——成员位列名续滤优先
                int onAt2 = JoinOnWordStart(text, start);
                if (onAt2 >= 0)
                {
                    ctx.Mode = "joinOn";
                    ctx.JoinOnHead = WordBeforeOn(text, onAt2);
                    return ctx;
                }
                // DML 列位（2026-10-27 情景式收窄续）：insert into 表 ( 列 / update 表 set 列
                // ——目标表列位（dot-free 词根；带点词根走成员位）
                string dml;
                if (TryDmlColumnPosition(text, start, out dml))
                {
                    ctx.Mode = "targetColumns";
                    ctx.TargetTable = dml;
                    return ctx;
                }
            }

            // FROM/JOIN 对象位回看（跳过空白/逗号；对象位只出表/视图/同义词/TVF）。
            // 带点限定词时不覆盖：FROM dbo.Or 走架构成员位（只列该架构对象）比全局对象位更准。
            // DML 目标位（UPDATE/MERGE/INSERT INTO——2026-10-27 情景式）同归对象位。
            if (dot < 0 && IsAfterFrom(text, start)) ctx.Mode = "objectAfterFrom";
            // general 位挂子句位置关键字门（member/objectAfterFrom 位不弹关键字清单）
            if (ctx.Mode == "general")
            {
                ctx.KeywordGate = SqlKeywordGate.AllowedAt(text, start);
                ctx.ExecPosition = IsAfterExecWord(text, start);
            }
            return ctx;
        }

        /// <summary>限定词形态判定：字母/_/@/#/[ 开头（防 1.5 数字词根被当成员位弹提示）。</summary>
        private static bool IsPlausibleQualifier(string q)
        {
            if (string.IsNullOrEmpty(q)) return false;
            char c = q[0];
            return char.IsLetter(c) || c == '_' || c == '@' || c == '#' || c == '[';
        }

        /// <summary>光标（pos=词根起点或光标）前是否为表提示 WITH(：[空白]'('[空白]WITH，
        /// 且 WITH 处于 FROM/JOIN 表源刚结束位（语句起点的 CTE WITH 不算）。</summary>
        private static bool IsTableHintOpen(string text, int pos)
        {
            int i = pos - 1;
            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            if (i < 0 || text[i] != '(') return false;
            i--;
            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            int end = i;
            while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i--;
            if (i >= end) return false;
            if (!string.Equals(text.Substring(i + 1, end - i), "WITH", StringComparison.OrdinalIgnoreCase)) return false;
            return SqlKeywordGate.IsAfterTableSourceAt(text, i + 1);
        }

        /// <summary>光标（pos=词根起点或光标）前是否为 JOIN ON 子句条件首位：[空白]ON 紧邻其前，
        /// 且 ON 处于 JOIN 表源刚结束位（含已带 WITH 提示——AfterTableSourceNoWith 同放行；
        /// 逗号多表等识别不了的形态不放行，语句起点 CTE 的 ON 位不存在）；或紧邻 AND/OR 且
        /// 处于 ON 谓词区（门=AfterOnExpr——WHERE 区的 and 不算；2026-10-27 用户需求六：
        /// on a.X=b.X and a. 续写条件同样弹）。返回 ON 词起点，非该位返回 -1。</summary>
        private static int JoinOnWordStart(string text, int pos)
        {
            int i = pos - 1;
            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            int end = i;
            while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i--;
            if (i >= end) return -1;
            string w = text.Substring(i + 1, end - i);
            if (string.Equals(w, "ON", StringComparison.OrdinalIgnoreCase))
            {
                var gate = SqlKeywordGate.AllowedAt(text, i + 1);
                return ReferenceEquals(gate, SqlKeywordGate.AfterTableSource)
                    || ReferenceEquals(gate, SqlKeywordGate.AfterTableSourceNoWith) ? i + 1 : -1;
            }
            if (string.Equals(w, "AND", StringComparison.OrdinalIgnoreCase)
                || string.Equals(w, "OR", StringComparison.OrdinalIgnoreCase))
            {
                if (ReferenceEquals(SqlKeywordGate.AllowedAt(text, i + 1), SqlKeywordGate.AfterOnExpr))
                    return OnWordStartBeforeConnective(text, i + 1);
            }
            return -1;
        }

        /// <summary>ON 谓词区 and/or 位回找本 ON 词起点：逐词回扫，跳字符串字面量（'' 转义）/
        /// 块注释/行注释/括号名（谓词里可有字面量与 [名]）；撞上其他子句锚词即弃（门已保证
        /// ON 区，防御式）。</summary>
        private static int OnWordStartBeforeConnective(string text, int from)
        {
            int i = from - 1;
            while (i >= 0)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c)) { i--; continue; }
                if (c == '/' && i - 1 >= 0 && text[i - 1] == '*')   // 块注释 */…/* 回跳
                {
                    i -= 2;
                    while (i >= 1 && !(text[i - 1] == '/' && text[i] == '*')) i--;
                    i -= 2;
                    continue;
                }
                if (c == '-' && i - 1 >= 0 && text[i - 1] == '-')   // 行注释 -- …（回扫只越过两杆——内容词照样读，注释不横跨换行）
                {
                    i -= 2;
                    continue;
                }
                if (c == '\'')   // 字符串 '…'——从闭引号回找配对开引号（'' 转义）
                {
                    int j = i - 1;
                    while (j >= 0)
                    {
                        if (text[j] == '\'')
                        {
                            if (j - 1 >= 0 && text[j - 1] == '\'') { j -= 2; continue; }
                            break;
                        }
                        j--;
                    }
                    i = j - 1;
                    continue;
                }
                if (char.IsLetterOrDigit(c) || c == '_')
                {
                    int e = i;
                    while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i--;
                    // 括号名内容 [on]——词尾右邻 ] 时整段是标识符，跳过（防 [on] 假命中）
                    if (e + 1 < text.Length && text[e + 1] == ']')
                    {
                        while (i >= 0 && text[i] != '[') i--;
                        i--;
                        continue;
                    }
                    string w = text.Substring(i + 1, e - i);
                    if (string.Equals(w, "ON", StringComparison.OrdinalIgnoreCase)) return i + 1;
                    if (IsOtherClauseAnchor(w)) return -1;
                    continue;
                }
                i--;   // 标点（. = ( ) , 等）
            }
            return -1;
        }

        /// <summary>回找 ON 途中的其他子句锚词（撞上=已越过本 ON——防御式弃）。</summary>
        private static bool IsOtherClauseAnchor(string w)
        {
            switch (w.ToUpperInvariant())
            {
                case "WHERE": case "GROUP": case "ORDER": case "HAVING": case "SELECT":
                case "FROM": case "JOIN": case "INNER": case "LEFT": case "RIGHT":
                case "FULL": case "CROSS": case "OUTER": case "APPLY": case "UNION":
                case "EXCEPT": case "INTERSECT": case "WHEN": case "THEN": case "ELSE":
                case "CASE": case "OPTION": case "SET": case "VALUES":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>DML 列位判定（2026-10-27 情景式收窄续）：①INSERT/MERGE INTO 目标( [列,]*
        /// 光标——目标表列清单位（回跳越列 token 序列 ident, ident … 到 '('）；②UPDATE 目标 SET
        /// 光标——目标表列位（纯词回看，赋值中段=10, 后不判）。返回目标表裸名（剥架构段与括号壳）。
        /// VALUES ( / 子查询 ( / 表提示 WITH( 等括号位回读不到 INTO/UPDATE 自然不命中。</summary>
        private static bool TryDmlColumnPosition(string text, int pos, out string target)
        {
            if (TryUpdateSetTarget(text, pos, out target)) return true;
            return TryInsertListTarget(text, pos, out target);
        }

        /// <summary>UPDATE 目标 SET 光标：SET ← [别名|[AS 别名]] ← 目标点连名 ← UPDATE
        ///（至多回看 4 token）。</summary>
        private static bool TryUpdateSetTarget(string text, int pos, out string target)
        {
            target = null;
            int w = SkipWsBack(text, pos - 1);
            string setWord = ReadWordBack(text, ref w);
            if (!string.Equals(setWord, "SET", StringComparison.OrdinalIgnoreCase)) return false;
            var toks = new List<string>(4);
            for (int t = 0; t < 4; t++)
            {
                int j2 = SkipWsBack(text, w);
                if (j2 < 0) break;
                string run = ReadIdentRunBack(text, ref j2);
                if (run.Length == 0) break;   // 标点（= / ( 等）——UPDATE 链断
                toks.Add(run);
                w = j2;
            }
            if (toks.Count < 2) return false;
            if (!string.Equals(toks[toks.Count - 1], "UPDATE", StringComparison.OrdinalIgnoreCase)) return false;
            string tgt = toks[toks.Count - 2];
            if (string.Equals(tgt, "AS", StringComparison.OrdinalIgnoreCase)) return false;
            return SqlObjectName.TryParse(tgt, out _, out _, out target) && target.Length > 0;
        }

        /// <summary>INSERT/MERGE INTO 目标( 列清单光标：回跳列 token 序列（ws/,/标识符串）到
        /// '('，再回读 [目标点连名] INTO INSERT/MERGE。VALUES ( / 函数 ( 等经 INTO 链校验天然
        /// 不命中。</summary>
        private static bool TryInsertListTarget(string text, int pos, out string target)
        {
            target = null;
            int i = pos - 1;
            while (i >= 0)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || c == ','
                    || char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '[' || c == ']') { i--; continue; }
                break;
            }
            if (i < 0 || text[i] != '(') return false;
            int j = SkipWsBack(text, i - 1);
            string run = ReadIdentRunBack(text, ref j);
            if (run.Length == 0) return false;
            j = SkipWsBack(text, j);
            string into = ReadWordBack(text, ref j);
            if (!string.Equals(into, "INTO", StringComparison.OrdinalIgnoreCase)) return false;
            j = SkipWsBack(text, j);
            string verb = ReadWordBack(text, ref j);
            if (!string.Equals(verb, "INSERT", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(verb, "MERGE", StringComparison.OrdinalIgnoreCase)) return false;
            return SqlObjectName.TryParse(run, out _, out _, out target) && target.Length > 0;
        }

        private static int SkipWsBack(string text, int from)
        {
            while (from >= 0 && char.IsWhiteSpace(text[from])) from--;
            return from;
        }

        /// <summary>回读一个纯词（字母/数字/_）——ref 移到词首前；读不到返回空串。</summary>
        private static string ReadWordBack(string text, ref int pos)
        {
            if (pos < 0) return "";
            int e = pos;
            while (pos >= 0 && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')) pos--;
            return pos >= e ? "" : text.Substring(pos + 1, e - pos);
        }

        /// <summary>回读一个点连标识符串（含括号名 [x] / [db].[sch].[obj]）——ref 移到串首前。</summary>
        private static string ReadIdentRunBack(string text, ref int pos)
        {
            if (pos < 0) return "";
            int e = pos;
            while (pos >= 0)
            {
                char c = text[pos];
                if (char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '[' || c == ']') pos--;
                else break;
            }
            return pos >= e ? "" : text.Substring(pos + 1, e - pos);
        }

        /// <summary>成员位若处于 ON 条件首位（词根整体紧邻 ON 后——on a. / on a.Em）标记
        /// JoinOnHead：Build 在列名之外并入整词连接条件。条件中段（= b. 前有 = 挡住回看）与
        /// 其他子句（where a. 回看词=WHERE）天然不标记。</summary>
        private static void MarkOnConditionMember(string text, int rootStart, Context ctx)
        {
            int onAt = JoinOnWordStart(text, rootStart);
            if (onAt >= 0) ctx.JoinOnHead = WordBeforeOn(text, onAt);
        }

        /// <summary>ON 词前紧邻的标识符（刚 JOIN 表源的别名/表名）：跳空白；若紧邻 ')' 则深度
        /// 配平回跳括号段并要求其前是 WITH（表提示），再取 WITH 前的词；括号名别名 [x] 剥壳。
        /// null=提取不到（形变——刚 JOIN 表回退作用域末位非 CTE 表）。</summary>
        private static string WordBeforeOn(string text, int onStart)
        {
            int i = onStart - 1;
            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            if (i < 0) return null;
            if (text[i] == ')')
            {
                int depth = 0, j = i;
                while (j >= 0)
                {
                    char c = text[j];
                    if (c == ')') depth++;
                    else if (c == '(') { depth--; if (depth == 0) break; }
                    j--;
                }
                if (j < 0) return null;
                i = j - 1;
                while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
                int e = i;
                while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i--;
                if (i >= e) return null;
                if (!string.Equals(text.Substring(i + 1, e - i), "WITH", StringComparison.OrdinalIgnoreCase)) return null;
                while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
                if (i < 0) return null;
            }
            if (text[i] == ']')
            {
                int j = i - 1;
                while (j >= 0 && text[j] != '[') j--;
                return j + 1 < i ? text.Substring(j + 1, i - j - 1) : null;
            }
            int end = i;
            while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i--;
            if (i >= end) return null;
            return text.Substring(i + 1, end - i);
        }

        // ── 参数提示（S1，实施方案 2026-10-27 §1——与候选补全（Classify）并列的独立判定链：
        //    有界窗口 + 正向词法，不是光标回扫——回扫定位不了参数中段的过程名（评审架构 P0-1））──

        /// <summary>参数提示词法窗口（光标前字符数；§1.1.1——512 连 20 参过程都不够，
        /// 作用域解析先例 16K，词法器单字符代价低一个量级，2048 保守够用）。</summary>
        public const int ParamWindow = 2048;

        /// <summary>参数提示上下文（ClassifyParamHint 产出；引擎只做词法——目录 Kind 校验/
        /// 跨库门在调用方，§1.3）。</summary>
        public sealed class ParamHintContext
        {
            /// <summary>"exec"（EXEC 语句位）| "call"（函数/TVF 括号位）。</summary>
            public string Mode;
            /// <summary>架构段（可空——无架构限定名交调用方目录反查）。</summary>
            public string Schema;
            /// <summary>对象裸名（剥壳后）。</summary>
            public string Name;
            /// <summary>三段名的库段（可空；≠当前库由调用方拦——§1.3 跨库门不弹不查）。</summary>
            public string DbPart;
            /// <summary>名字词首偏移（弹窗锚 + Esc 会话重开键的值）。</summary>
            public int NameStart;
            /// <summary>当前第几个参数（0 基，顶层逗号计数；显示层再滤返回值行）。</summary>
            public int ArgIndex;
            /// <summary>光标紧贴名字尾（刚敲完名字未打空格——主触发形态，§1.1.6）。</summary>
            public bool JustAfterName;
        }

        /// <summary>解析光标处的参数提示上下文（exec 位/call 位）。null=不提示。窗口内正向
        /// 词法（串/注释/括号名感知）：exec 位=最后语句边界（换行/;）后首词 EXEC/EXECUTE、
        /// 可选 @ret = 承接、名字（1~3 段）、参数区全合法且未越换行；call 位=包住光标的最内层
        /// ( 前紧贴非关键字标识符。字符串是参数区合法形态（含光标处未闭合一侧）——不照搬
        /// 候选位的 InsideStringOrComment 全局抑制（评审架构 P0-3）。</summary>
        public static ParamHintContext ClassifyParamHint(string text, int caret)
        {
            if (string.IsNullOrEmpty(text) || caret <= 0 || caret > text.Length) return null;
            int winStart = Math.Max(0, caret - ParamWindow);
            var toks = LexParamWindow(text, winStart, caret);
            if (toks.Count == 0) return null;

            // ── exec 位 ──
            int stmt = 0;   // 窗口内最后语句边界（换行/;）之后的首 token 位
            for (int i = toks.Count - 1; i >= 0; i--)
            {
                var b = toks[i];
                if (b.Kind == PhTok.Newline || (b.Kind == PhTok.Punct && b.Text == ";")) { stmt = i + 1; break; }
            }
            int p = stmt;
            SkipParamComments(toks, ref p);
            if (p < toks.Count && toks[p].Kind == PhTok.Word && IsExecWord(toks[p].Text))
            {
                p++;
                SkipParamComments(toks, ref p);
                // 可选返回变量承接：EXEC @ret = proc（§1.1.4）
                if (p + 1 < toks.Count && toks[p].Kind == PhTok.Word && StartsWithAt(toks[p].Text)
                    && toks[p + 1].Kind == PhTok.Punct && toks[p + 1].Text == "=")
                { p += 2; SkipParamComments(toks, ref p); }
                // 名字序列：word (. word)*，至多三段；@ 开头（漏 = 的变量承接形）与关键字不认
                if (p < toks.Count && toks[p].Kind == PhTok.Word && !StartsWithAt(toks[p].Text)
                    && !TSqlKeywords.IsKeyword(toks[p].Text))
                {
                    int nameTok = p;
                    int segs = 1;
                    p++;
                    while (p + 1 < toks.Count && segs < 3
                        && toks[p].Kind == PhTok.Punct && toks[p].Text == "."
                        && toks[p + 1].Kind == PhTok.Word && !StartsWithAt(toks[p + 1].Text))
                    { p += 2; segs++; }
                    int nameEnd = toks[p - 1].End;
                    int argIdx;
                    if (ValidateParamRegion(toks, p, out argIdx))
                    {
                        string dbPart, schema, name;
                        string raw = text.Substring(toks[nameTok].Start, nameEnd - toks[nameTok].Start);
                        if (SqlObjectName.TryParse(raw, out dbPart, out schema, out name))
                            return new ParamHintContext
                            {
                                Mode = "exec", Schema = schema, Name = name, DbPart = dbPart,
                                // 紧贴名字尾=名字 token 末就是光标（尾随空格不产 token——只看 p 越界会误判）
                                NameStart = toks[nameTok].Start, ArgIndex = argIdx,
                                JustAfterName = p >= toks.Count && toks[p - 1].End == caret,
                            };
                    }
                    return null;   // EXEC 语境已定但名字/参数区不成形（含换行已过）——不再试 call 位
                }
            }

            // ── call 位 ──：括号栈正向维护，自栈顶向外找第一个「( 前紧贴非关键字标识符」的调用括号
            //（最内层可能是子查询/表达式括号——`f(@x, (SELECT 1, 2|` 应提示 f 而非弃弹）
            var stack = new List<int>();
            for (int i = 0; i < toks.Count; i++)
            {
                var t = toks[i];
                if (t.Kind == PhTok.Punct && t.Text == "(") stack.Add(i);
                else if (t.Kind == PhTok.Punct && t.Text == ")" && stack.Count > 0) stack.RemoveAt(stack.Count - 1);
            }
            for (int s = stack.Count - 1; s >= 0; s--)
            {
                int open = stack[s];
                // ( 前紧贴 token 必须是词：非关键字（IN(/WITH( 不弹——continue 看外层）、非 @ 变量
                if (open == 0 || toks[open - 1].Kind != PhTok.Word) continue;
                string head = toks[open - 1].Text;
                if (TSqlKeywords.IsKeyword(head) || StartsWithAt(head)) continue;
                // 多段名回走：word (. word)*（至多三段）
                int nameEndTok = open - 1, nameStartTok = open - 1, segs2 = 1;
                while (nameStartTok >= 2 && segs2 < 3
                    && toks[nameStartTok - 1].Kind == PhTok.Punct && toks[nameStartTok - 1].Text == "."
                    && toks[nameStartTok - 2].Kind == PhTok.Word && !StartsWithAt(toks[nameStartTok - 2].Text))
                { nameStartTok -= 2; segs2++; }
                // 参数区逗号计数：open+1 起深度 0 的逗号（字符串/注释/更深括号天然不算——已 token 化）
                int commas = 0, depth = 0;
                for (int i = open + 1; i < toks.Count; i++)
                {
                    var t = toks[i];
                    if (t.Kind == PhTok.Punct && t.Text == "(") depth++;
                    else if (t.Kind == PhTok.Punct && t.Text == ")") { if (depth > 0) depth--; }
                    else if (t.Kind == PhTok.Punct && t.Text == "," && depth == 0) commas++;
                }
                string raw2 = text.Substring(toks[nameStartTok].Start, toks[nameEndTok].End - toks[nameStartTok].Start);
                string db2, sch2, nm2;
                if (!SqlObjectName.TryParse(raw2, out db2, out sch2, out nm2)) continue;
                return new ParamHintContext
                {
                    Mode = "call", Schema = sch2, Name = nm2, DbPart = db2,
                    NameStart = toks[nameStartTok].Start, ArgIndex = commas, JustAfterName = false,
                };
            }
            return null;
        }

        /// <summary>exec 位参数区验证（名字后到光标）：合法 token=词（含数字/NULL/OUTPUT 等
        /// 任意词——OUTPUT 关键字本身是合法参数修饰）/字符串（含未闭合一侧=进行中字面量）/
        /// 注释/普通符号；换行与 ; 即止（§0.7 单行限定）。argIdx=分隔逗号计数（目标深度：
        /// 区域以 ( 开头=1——EXEC proc(a,b 括号风格；否则 0——EXEC proc @a, @b）。</summary>
        private static bool ValidateParamRegion(List<PhTok> toks, int from, out int argIdx)
        {
            argIdx = 0;
            if (from >= toks.Count) return true;   // 紧贴名字尾
            int target = (toks[from].Kind == PhTok.Punct && toks[from].Text == "(") ? 1 : 0;
            int depth = 0;
            for (int i = from; i < toks.Count; i++)
            {
                var t = toks[i];
                if (t.Kind == PhTok.Newline) return false;
                if (t.Kind == PhTok.Punct)
                {
                    if (t.Text == ";") return false;
                    if (t.Text == "(") depth++;
                    else if (t.Text == ")") { if (depth > 0) depth--; }
                    else if (t.Text == "," && depth == target) argIdx++;
                }
            }
            return true;
        }

        private static bool IsExecWord(string w)
        {
            return string.Equals(w, "EXEC", StringComparison.OrdinalIgnoreCase)
                || string.Equals(w, "EXECUTE", StringComparison.OrdinalIgnoreCase);
        }

        private static bool StartsWithAt(string w)
        {
            return w != null && w.Length > 0 && w[0] == '@';
        }

        private static void SkipParamComments(List<PhTok> toks, ref int i)
        {
            while (i < toks.Count && toks[i].Kind == PhTok.Comment) i++;
        }

        /// <summary>参数窗口词法 token。</summary>
        private sealed class PhTok
        {
            public const int Word = 0, Str = 1, Comment = 2, Punct = 3, Newline = 4;
            public int Start, End;
            public int Kind;
            public string Text;
        }

        /// <summary>参数窗口正向词法器（§1.1.2 共享原语——'' 转义、嵌套块注释、[] 括号名（段内
        /// 空格/]] 合法）、@/#/$ 词字符；字符串/注释整段单 token（含未闭合截到窗口尾）——
        /// 括号深度/逗号计数靠它而非 InsideStringOrComment（后者只答终位布尔）。</summary>
        private static List<PhTok> LexParamWindow(string text, int start, int end)
        {
            var toks = new List<PhTok>(64);
            int i = start, n = end;
            while (i < n)
            {
                char c = text[i];
                if (c == '\r' || c == '\n')
                {
                    toks.Add(new PhTok { Kind = PhTok.Newline, Start = i, End = i + 1, Text = "\n" });
                    if (c == '\r' && i + 1 < n && text[i + 1] == '\n') i += 2; else i++;
                    continue;
                }
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '-' && i + 1 < n && text[i + 1] == '-')
                {
                    int j = i + 2;
                    while (j < n && text[j] != '\r' && text[j] != '\n') j++;
                    toks.Add(new PhTok { Kind = PhTok.Comment, Start = i, End = j, Text = text.Substring(i, j - i) });
                    i = j;   // 换行留给下一轮（行注释不含换行）
                    continue;
                }
                if (c == '/' && i + 1 < n && text[i + 1] == '*')
                {
                    int j = i + 2, depth = 1;
                    while (j < n && depth > 0)
                    {
                        if (text[j] == '/' && j + 1 < n && text[j + 1] == '*') { depth++; j += 2; }
                        else if (text[j] == '*' && j + 1 < n && text[j + 1] == '/') { depth--; j += 2; }
                        else j++;
                    }
                    int e1 = Math.Min(j, n);
                    toks.Add(new PhTok { Kind = PhTok.Comment, Start = i, End = e1, Text = text.Substring(i, e1 - i) });
                    i = e1;
                    continue;
                }
                if (c == '\'' || c == '"')
                {
                    char q = c;
                    int j = i + 1;
                    while (j < n)
                    {
                        if (text[j] == q) { if (j + 1 < n && text[j + 1] == q) { j += 2; continue; } j++; break; }
                        j++;
                    }
                    int e2 = Math.Min(j, n);
                    toks.Add(new PhTok { Kind = PhTok.Str, Start = i, End = e2, Text = text.Substring(i, e2 - i) });
                    i = e2;
                    continue;
                }
                if (c == '[')
                {
                    int j = i + 1;
                    while (j < n)
                    {
                        if (text[j] == ']') { if (j + 1 < n && text[j + 1] == ']') { j += 2; continue; } j++; break; }
                        j++;
                    }
                    int e3 = Math.Min(j, n);
                    toks.Add(new PhTok { Kind = PhTok.Word, Start = i, End = e3, Text = text.Substring(i, e3 - i) });
                    i = e3;
                    continue;
                }
                if (char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$')
                {
                    int j = i;
                    while (j < n && (char.IsLetterOrDigit(text[j]) || text[j] == '_' || text[j] == '@' || text[j] == '#' || text[j] == '$')) j++;
                    toks.Add(new PhTok { Kind = PhTok.Word, Start = i, End = j, Text = text.Substring(i, j - i) });
                    i = j;
                    continue;
                }
                toks.Add(new PhTok { Kind = PhTok.Punct, Start = i, End = i + 1, Text = c.ToString() });
                i++;
            }
            return toks;
        }

        private static bool IsAfterFrom(string text, int wordStart)
        {
            int i = wordStart - 1;
            while (i >= 0 && (char.IsWhiteSpace(text[i]) || text[i] == ',')) i--;
            if (i < 0) return false;
            // 回读一个词
            int end = i; int s = i;
            while (s >= 0 && (char.IsLetterOrDigit(text[s]) || text[s] == '_')) s--;
            string word = text.Substring(s + 1, end - s).ToUpperInvariant();
            if (word == "FROM" || word == "JOIN" || word == "APPLY") return true;
            // DML 目标位（2026-10-27 情景式收窄）：UPDATE/MERGE 直接跟表——对象位只出表/视图族
            if (word == "UPDATE" || word == "MERGE") return true;
            if (word == "INTO")
            {
                // INSERT INTO / MERGE INTO 目标位；SELECT … INTO 是新表目标不算（前词须 INSERT/MERGE）
                int s2 = s;
                s2--;
                while (s2 >= 0 && char.IsWhiteSpace(text[s2])) s2--;
                int e2 = s2;
                while (s2 >= 0 && (char.IsLetterOrDigit(text[s2]) || text[s2] == '_')) s2--;
                if (s2 >= e2) return false;
                string prev = text.Substring(s2 + 1, e2 - s2).ToUpperInvariant();
                return prev == "INSERT" || prev == "MERGE";
            }
            return false;
        }

        /// <summary>词根前是否 EXEC/EXECUTE 位（含 @ret = 承接）——该位要的是过程名（+同义词），
        /// 关键字/列名/表视图函数都是噪音（2026-10-27 情景式收窄）。</summary>
        private static bool IsAfterExecWord(string text, int rootStart)
        {
            int i = rootStart - 1;
            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            if (i < 0) return false;
            if (text[i] == '=')
            {
                // EXEC @ret = proc：越过「@变量 =」承接再回找 EXEC
                i--;
                while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
                int ev = i;
                while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '@')) i--;
                if (i >= ev || text[i + 1] != '@') return false;
                i--;
                while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
                if (i < 0) return false;
            }
            int end = i;
            while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i--;
            if (i >= end) return false;
            string w = text.Substring(i + 1, end - i);
            return string.Equals(w, "EXEC", StringComparison.OrdinalIgnoreCase)
                || string.Equals(w, "EXECUTE", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 构建候选集。columnsProvider(db,schema,table)→列清单（null=未就绪，调用方应异步预取后重触发）；
        /// catalogHit(schema,name)→目录校验（作用域表滤垃圾——审核 R3-P1）。db 为空=未连接（只出关键字）。
        /// columnMetas(db,schema,table)→列元数据清单（类型+NULL性+默认值+IDENTITY+主键；2026-10-24
        /// 用户需求：列提示显示属性，参考 SQL Prompt 悬停全量/dbForge 行内紧凑两式；可空——
        /// 派生表/CTE 列/旧调用方无元数据时副标题留空）。
        /// </summary>
        public static List<CompletionCandidate> Build(
            Context ctx,
            ScopeModel scope,
            List<CatalogObject> catalog,
            string db,
            Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas = null,
            Func<string, string, string, int> usageScore = null,
            IReadOnlyList<SqlForeignKeyMeta> foreignKeys = null,
            Func<string, string, string> resolveSchema = null)
        {
            var list = new List<CompletionCandidate>();
            if (ctx == null) return list;

            // 表提示位（FROM/JOIN 表源的 WITH( 内）：只出 NOLOCK/TABLOCK 等提示词
            if (ctx.Mode == "tableHint")
            {
                foreach (var h in TSqlKeywords.TableHints)
                    if (Match(h, ctx.Prefix))
                        list.Add(new CompletionCandidate { Title = h, Subtitle = "表提示", Kind = "keyword", InsertText = h });
                return OrderAndCap(list, ctx.Prefix);
            }

            // JOIN ON 条件位（2026-10-27 用户需求二）：刚 JOIN 的表与其余表按同名列配对生成
            // 整词连接条件（a.EmpAutoID = b.EmpAutoID——别名不同列名相同的作候选）；ON 谓词区
            // 关键字与作用域列照出——无同名配对/列未就绪时弹窗不空（列挂起由 provider 闭包负责重触发）
            if (ctx.Mode == "joinOn")
            {
                AppendJoinConditions(list, ctx, scope, db, columnsProvider, catalogHit, columnMetas,
                    foreignKeys, resolveSchema);
                AppendKeywords(list, ctx.Prefix, statementOnly: false, gate: SqlKeywordGate.AfterOnExpr);
                AppendScopeColumns(list, ctx, scope, db, columnsProvider, catalogHit, columnMetas);
                return OrderAndCap(list, ctx.Prefix);
            }

            // DML 列位（2026-10-27 情景式收窄续）：INSERT INTO 表 ( 列清单 / UPDATE 表 SET 列
            //——只出目标表列（键列置顶照用）；关键字/对象/其他表列不掺。目标表优先从作用域取
            //（分析器已把 DML 目标采集为孤儿表），不在作用域时直接按名走 provider（面板闭包
            // 会反查架构）。列未就绪（provider 返 null）空列表——挂起重触发由 provider 闭包负责。
            if (ctx.Mode == "targetColumns")
            {
                var t = FindByAliasOrName(scope, ctx.TargetTable);
                List<string> cols;
                List<SqlColumnMeta> metas = null;
                if (t != null)
                {
                    cols = ColumnsForPair(t, scope, db, columnsProvider, catalogHit);
                    metas = MetasFor(columnMetas, db, t);
                }
                else
                {
                    cols = columnsProvider != null ? columnsProvider(db, null, ctx.TargetTable) : null;
                    if (columnMetas != null) { try { metas = columnMetas(db, null, ctx.TargetTable); } catch { metas = null; } }
                }
                AppendColumnItems(list, cols ?? new List<string>(), ctx.Prefix, metas, ctx.TargetTable, null);
                return OrderAndCap(list, ctx.Prefix);
            }

            if (ctx.Mode == "member")
            {
                AppendMembers(list, ctx, scope, db, columnsProvider, catalogHit, catalog, columnMetas);
                // ON 条件首位的成员位（on a. / on a.Em——2026-10-27 用户需求四）：列名之外并入
                // 整词连接条件（置顶档排前；插入文本省已打出的左限定词）。限定词不对应作用域表
                //（schema 位等）不触发。
                if (!string.IsNullOrEmpty(ctx.JoinOnHead))
                {
                    var q = FindByAliasOrName(scope, ctx.Qualifier);
                    if (q != null)
                        AppendJoinConditions(list, ctx, scope, db, columnsProvider, catalogHit, columnMetas,
                            foreignKeys, resolveSchema, fixedLeft: q);
                }
            }
            else if (ctx.Mode == "objectAfterFrom")
            {
                // FROM 后对象位不出短语（includePhrases:false）：那里要的是表名/视图——
                // INNER JOIN 整词在表都还没写时不该抢风头（单词关键字照旧出，行为不变）
                AppendKeywords(list, ctx.Prefix, statementOnly: false, includePhrases: false);
                if (catalog != null)
                    foreach (var o in catalog)
                        if ((o.Kind == "table" || o.Kind == "view" || o.Kind == "synonym" || o.Kind == "tvf")
                            && !IsSystemSchema(o.Schema)   // 系统视图须 sys. 限定——裸名不混入用户表清单
                            // 双口径匹配：裸名 + schema.name 联串（2026-10-26 用户实录'from tps 没有
                            // 补全'：tps 是架构名前缀，裸名 Employee 不含 tps 匹配不到——联串才命中）
                            && (Match(o.Name, ctx.Prefix)
                                || (!string.IsNullOrEmpty(o.Schema) && Match(o.Schema + "." + o.Name, ctx.Prefix))))
                            list.Add(new CompletionCandidate { Title = o.Name, Subtitle = o.Schema + " · " + KindZh(o.Kind), Kind = o.Kind, RankBoost = Usage(usageScore, db, o.Schema, o.Name) });
                // 作用域内 CTE 名并入（2026-10-24 用户实录：WITH xyz (…) 定义后第二条语句 FROM 后应提示 xyz）
                if (scope != null)
                    foreach (var t in scope.Tables)
                        if (t.Kind == "cte" && !string.IsNullOrEmpty(t.Name) && Match(t.Name, ctx.Prefix))
                            list.Add(new CompletionCandidate { Title = t.Name, Subtitle = "CTE", Kind = "table", InsertText = t.Name });
            }
            else
            {
                // EXEC 位（2026-10-27 情景式收窄）：只出过程/同义词——关键字/作用域列/表视图函数
                // 不掺（该位填的就是过程名；参数清单由参数信息弹窗另管）
                if (!ctx.ExecPosition)
                    AppendKeywords(list, ctx.Prefix, statementOnly: false, gate: ctx.KeywordGate);
                // 表源刚结束的连接词位（含已带 WITH 提示）不出目录对象（2026-10-27 用户实录：
                // FROM t a WITH(NOLOCK) 后打 in——那里语法上只有连接词/WHERE，表是噪音且凭
                // 短名反超 INNER JOIN）；表达式位（SELECT 列表/谓词/别名点续写前缀）保持既有
                // 模糊对象匹配（dbo. 前缀起打等）
                bool suppressObjects = IsTableSourceGate(ctx.KeywordGate);
                if (catalog != null && !suppressObjects)
                    foreach (var o in catalog)
                    {
                        if (IsSystemSchema(o.Schema) || !Match(o.Name, ctx.Prefix)) continue;   // 系统视图不进普通位（须 sys. 限定）
                        if (ctx.ExecPosition && o.Kind != "proc" && o.Kind != "synonym") continue;
                        list.Add(new CompletionCandidate { Title = o.Name, Subtitle = o.Schema + " · " + KindZh(o.Kind), Kind = o.Kind, RankBoost = Usage(usageScore, db, o.Schema, o.Name) });
                    }
                // general 位并入作用域列名（单表全列、多 JOIN 混各表列；重名按名去重先到先得——
                // 内层别名优先于外层）。未就绪列（provider 返 null）跳过，挂起标记由 provider 闭包负责。
                // EXEC 位列名无意义——不并入
                if (!ctx.ExecPosition)
                    AppendScopeColumns(list, ctx, scope, db, columnsProvider, catalogHit, columnMetas);
            }
            return OrderAndCap(list, ctx.Prefix);
        }

        private static void AppendMembers(List<CompletionCandidate> list, Context ctx, ScopeModel scope,
            string db, Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit, List<CatalogObject> catalog,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas)
        {
            var q = ctx.Qualifier;
            if (string.IsNullOrEmpty(q)) return;
            // 优先级（§11.3）：别名 > 裸表名/CTE 名 > schema（OrdinalIgnoreCase）
            if (scope != null)
            {
                foreach (var t in scope.Tables)
                {
                    bool aliasHit = !string.IsNullOrEmpty(t.Alias) && string.Equals(t.Alias, q, StringComparison.OrdinalIgnoreCase);
                    if (!aliasHit) continue;
                    if (!ValidateScopeTable(t, catalogHit)) continue;
                    List<string> cols = ColumnsOf(t, db, columnsProvider);
                    AddColumns(list, cols, t, ctx.Prefix, MetasFor(columnMetas, db, t));
                    return;
                }
                foreach (var t in scope.Tables)
                {
                    if (!string.Equals(t.Name, q, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(t.Alias)) continue;
                    if (string.Equals(t.Alias, t.Name, StringComparison.OrdinalIgnoreCase) == false) continue;   // 起了别名裸表名出作用域
                    if (!ValidateScopeTable(t, catalogHit)) continue;
                    List<string> cols = ColumnsOf(t, db, columnsProvider);
                    AddColumns(list, cols, t, ctx.Prefix, MetasFor(columnMetas, db, t));
                    return;
                }
            }
            // schema 位：该 schema 下的对象清单
            if (catalog != null)
                foreach (var o in catalog)
                    if (string.Equals(o.Schema, q, StringComparison.OrdinalIgnoreCase))
                        list.Add(new CompletionCandidate { Title = o.Name, Subtitle = KindZh(o.Kind), Kind = o.Kind });
            // 系统架构内置清单兜底（2026-10-25 用户实录 FROM sys. 不弹；2026-10-26 用户裁定
            // 查库取真集：目录缓存已并入 sys.all_objects 系统对象（版本准确），内置清单只在
            // 目录未就绪/系统组查询失败时补位——与服务清单按名去重合并）。
            if (IsSystemSchema(q))
            {
                var seen = new HashSet<string>(list.Select(c => c.Title), StringComparer.OrdinalIgnoreCase);
                foreach (var o in SystemSchemaObjects)
                    if (o.Schema.Equals(q, StringComparison.OrdinalIgnoreCase) && seen.Add(o.Name))
                        list.Add(new CompletionCandidate { Title = o.Name, Subtitle = KindZh(o.Kind), Kind = o.Kind });
            }
        }

        /// <summary>作用域表目录校验（滤 Tok/AST 垃圾；#/@ 临时对象放行——目录外是合法行源；
        /// 系统架构（sys/INFORMATION_SCHEMA）放行——目录快照本就不含服务器级视图，列名走
        /// 服务器 OBJECT_ID 三段式解析，2026-10-25 用户实录 sys.objects 别名列补全）。</summary>
        private static bool ValidateScopeTable(ScopeTable t, Func<string, string, bool> catalogHit)
        {
            if (t.Kind == "derived" || t.Kind == "cte" || t.Kind == "values") return true;
            var name = t.Name ?? "";
            if (name.Length == 0 || name.StartsWith("#") || name.StartsWith("@")) return name.Length > 0;
            if (!IsPlainIdentifier(name)) return false;
            if (!string.IsNullOrEmpty(t.Db)) return true;   // 跨库表不在当前库目录——信任解析器，列按表属库取（2026-10-26）
            if (IsSystemSchema(t.Schema)) return true;
            if (catalogHit == null) return true;
            return catalogHit(t.Schema, name);
        }

        private static bool IsPlainIdentifier(string s)
        {
            foreach (var c in s)
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '$')) return false;
            return s.Length > 0 && !char.IsDigit(s[0]);
        }

        /// <summary>general 位并入作用域列名（单表全列、多 JOIN 混各表列；重名按名去重先到先得——
        /// 内层别名优先于外层）。未就绪列（provider 返 null）跳过，挂起标记由 provider 闭包负责。</summary>
        private static void AppendScopeColumns(List<CompletionCandidate> list, Context ctx, ScopeModel scope,
            string db, Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas)
        {
            if (scope == null) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in scope.Tables)
            {
                if (!ValidateScopeTable(t, catalogHit)) continue;
                List<string> cols = ColumnsOf(t, db, columnsProvider);
                if (cols == null) continue;
                AppendColumnItems(list, cols, ctx.Prefix, MetasFor(columnMetas, db, t), SrcOf(t), seen);
            }
        }

        /// <summary>取作用域表的列元数据（null 安全：无 columnMetas 委托/未命中返回 null）。</summary>
        internal static List<SqlColumnMeta> MetasFor(
            Func<string, string, string, List<SqlColumnMeta>> columnMetas, string db, ScopeTable t)
        {
            if (columnMetas == null) return null;
            try { return columnMetas(db, t.Schema, t.Name); }
            catch { return null; }
        }

        private static string SrcOf(ScopeTable t)
        {
            return string.IsNullOrEmpty(t.Schema) ? t.Name : t.Schema + "." + t.Name;
        }

        // ── JOIN ON 整词连接条件（2026-10-27 用户需求二）──

        /// <summary>ON 条件位整词连接条件候选。刚 JOIN 的表按 Classify 提取的「ON 前紧邻词」
        ///（别名/表名，WITH 提示段已跳）回查作用域——作用域平铺清单里 CTE 定义项与嵌套子查询
        /// 外帧表都追加在尾部，「取最后一个表」不可靠（探针实证）。配对侧=其余全部作用域表
        ///（子查询 ON 引用外层别名是合法的相关引用）。同名列（OrdinalIgnoreCase）配对生成
        /// 「左别名.列 = 右别名.列」。列未就绪（provider 返 null）跳过该侧——挂起标记由
        /// provider 闭包负责，就绪后重触发并入。
        /// fixedLeft 非空=成员位形态（on a.，2026-10-27 用户需求四）：限定词表固定为左侧，
        /// 对侧=刚 JOIN 表（限定词即刚 JOIN 表时=其余各表）；插入文本省掉已打出的左限定词。</summary>
        private static void AppendJoinConditions(List<CompletionCandidate> list, Context ctx, ScopeModel scope,
            string db, Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas,
            IReadOnlyList<SqlForeignKeyMeta> foreignKeys = null,
            Func<string, string, string> resolveSchema = null,
            ScopeTable fixedLeft = null)
        {
            if (scope == null || scope.Tables.Count < 2) return;
            var right = JustJoinedTable(ctx, scope);
            if (right == null) return;

            // FK 版先出（恒置顶）；同名列配对按规范化条件文本去重——同一条件只留外键版
            var fkSkip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in SqlJoinPlanner.BuildOnConditions(ctx, scope, db, columnsProvider, catalogHit,
                columnMetas, foreignKeys, resolveSchema, fixedLeft))
            {
                if (!fkSkip.Add(SqlJoinPlanner.Normalize(s.Title))) continue;
                list.Add(new CompletionCandidate
                {
                    Title = s.Title,
                    Subtitle = s.Subtitle,
                    Kind = "join",
                    InsertText = s.InsertText,
                    Tooltip = s.Tooltip,
                    KeyFirst = s.KeyFirst,
                });
            }

            if (fixedLeft != null)
            {
                if (ReferenceEquals(fixedLeft, right))
                {
                    // 限定词即刚 JOIN 表（on b.）：对侧=其余各表（b.X = a.X 形）
                    foreach (var t in scope.Tables)
                    {
                        if (ReferenceEquals(t, fixedLeft)) continue;
                        if (IsShadowedCteDef(scope, t)) continue;
                        EmitJoinPairs(list, ctx, fixedLeft, t, scope, db, columnsProvider, catalogHit, columnMetas, leftAlreadyTyped: true, skip: fkSkip);
                    }
                }
                else
                    EmitJoinPairs(list, ctx, fixedLeft, right, scope, db, columnsProvider, catalogHit, columnMetas, leftAlreadyTyped: true, skip: fkSkip);
                return;
            }

            foreach (var t in scope.Tables)
            {
                if (ReferenceEquals(t, right)) continue;
                if (IsShadowedCteDef(scope, t)) continue;   // CTE 定义项被同名引用项代表——不单独配对
                EmitJoinPairs(list, ctx, t, right, scope, db, columnsProvider, catalogHit, columnMetas, leftAlreadyTyped: false, skip: fkSkip);
            }
        }

        /// <summary>CTE 定义项是否被同名引用项代表（引用项带查询里的真别名，定义项不再单独配对）。</summary>
        internal static bool IsShadowedCteDef(ScopeModel scope, ScopeTable t)
        {
            if (t.Kind != "cte") return false;
            foreach (var x in scope.Tables)
                if (!ReferenceEquals(x, t) && x.Kind != "cte"
                    && string.Equals(x.Name, t.Name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>两侧表同名列配对产出整词条件。leftAlreadyTyped=成员位形态：标题仍显全条件
        ///（过滤/展示口径不变），插入文本省掉已打出的左限定词（on a. 提交 EmpAutoID = b.EmpAutoID
        /// ——替换区间在点后，带限定词会拼出 a.a.X）。</summary>
        private static void EmitJoinPairs(List<CompletionCandidate> list, Context ctx,
            ScopeTable left, ScopeTable right, ScopeModel scope, string db,
            Func<string, string, string, List<string>> columnsProvider,
            Func<string, string, bool> catalogHit,
            Func<string, string, string, List<SqlColumnMeta>> columnMetas, bool leftAlreadyTyped,
            HashSet<string> skip = null)
        {
            var lCols = ColumnsForPair(left, scope, db, columnsProvider, catalogHit);
            if (lCols == null || lCols.Count == 0) return;
            var rCols = ColumnsForPair(right, scope, db, columnsProvider, catalogHit);
            if (rCols == null || rCols.Count == 0) return;
            string lName = DisplayName(left), rName = DisplayName(right);
            var lMetas = MetasFor(columnMetas, db, left);
            var rMetas = MetasFor(columnMetas, db, right);
            foreach (var lc in lCols.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string rc = null;
                foreach (var c in rCols)
                    if (string.Equals(c, lc, StringComparison.OrdinalIgnoreCase)) { rc = c; break; }
                if (rc == null) continue;
                string title = lName + "." + lc + " = " + rName + "." + rc;
                if (skip != null && skip.Contains(SqlJoinPlanner.Normalize(title))) continue;   // 同条件 FK 版已出
                if (!Match(title, ctx.Prefix)) continue;   // 引擎侧早过滤（同列候选口径）
                var lm = MetaByName(lMetas, lc);
                var rm = MetaByName(rMetas, rc);
                list.Add(new CompletionCandidate
                {
                    Title = title,
                    Subtitle = "连接条件（同名列）",
                    Kind = "join",
                    InsertText = leftAlreadyTyped ? lc + " = " + rName + "." + rc : title,
                    Tooltip = JoinCondTooltip(lName, lc, lm, rName, rc, rm),
                    // 建基主键/IDENTITY 列的条件置顶（同名列里键列才是真连接键，压过 DeptCode 类同名巧合）
                    KeyFirst = (lm != null && (lm.Pk || lm.Identity)) || (rm != null && (rm.Pk || rm.Identity)),
                });
            }
        }

        /// <summary>按别名→名回查作用域表（OrdinalIgnoreCase；CTE 定义项不参与——引用项在前必
        /// 先命中）。找不到返回 null（无兜底——限定词必须真实对应表）。</summary>
        internal static ScopeTable FindByAliasOrName(ScopeModel scope, string name)
        {
            if (scope == null || string.IsNullOrEmpty(name)) return null;
            foreach (var t in scope.Tables)
                if (t.Kind != "cte" && string.Equals(t.Alias, name, StringComparison.OrdinalIgnoreCase))
                    return t;
            foreach (var t in scope.Tables)
                if (t.Kind != "cte" && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
                    return t;
            return null;
        }

        /// <summary>刚 JOIN 的表：ON 前紧邻词按别名→名回查（OrdinalIgnoreCase；CTE 定义项不
        /// 参与回查——引用项在前必先命中）；提取不到/回查失配时回退作用域最后一个非 CTE 表。</summary>
        internal static ScopeTable JustJoinedTable(Context ctx, ScopeModel scope)
        {
            var hit = FindByAliasOrName(scope, ctx.JoinOnHead);
            if (hit != null) return hit;
            for (int i = scope.Tables.Count - 1; i >= 0; i--)
                if (scope.Tables[i].Kind != "cte") return scope.Tables[i];
            return null;
        }

        /// <summary>配对用列清单：作用域表目录校验（滤垃圾）→ 内联列/provider；CTE 引用项
        ///（kind=table 但目录查无）回退同名 CTE 定义项的已知列（显示别名仍用引用项自己的）。</summary>
        internal static List<string> ColumnsForPair(ScopeTable t, ScopeModel scope, string db,
            Func<string, string, string, List<string>> columnsProvider, Func<string, string, bool> catalogHit)
        {
            if (!ValidateScopeTable(t, catalogHit))
            {
                ScopeTable def = null;
                if (scope != null)
                    foreach (var x in scope.Tables)
                        if (x.Kind == "cte" && x.ColumnsKnown
                            && string.Equals(x.Name, t.Name, StringComparison.OrdinalIgnoreCase)) { def = x; break; }
                return def != null ? def.Columns : null;
            }
            return ColumnsOf(t, db, columnsProvider);
        }

        /// <summary>作用域表列清单（内联已知列优先——派生表/CTE/VALUES；否则 provider）。</summary>
        private static List<string> ColumnsOf(ScopeTable t, string db,
            Func<string, string, string, List<string>> columnsProvider)
        {
            if (t.ColumnsKnown || t.Kind == "derived" || t.Kind == "cte" || t.Kind == "values") return t.Columns;
            return columnsProvider != null
                ? columnsProvider(!string.IsNullOrEmpty(t.Db) ? t.Db : db, t.Schema, t.Name) : null;
        }

        /// <summary>条件显示名：别名优先，无别名用表名/CTE 名。</summary>
        internal static string DisplayName(ScopeTable t)
        {
            return string.IsNullOrEmpty(t.Alias) ? t.Name : t.Alias;
        }

        /// <summary>连接条件悬停提示：两侧列名+类型（元数据可空——缺类型只出名字）。</summary>
        internal static string JoinCondTooltip(string lName, string lc, SqlColumnMeta lm,
            string rName, string rc, SqlColumnMeta rm)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(lName).Append('.').Append(lc);
            if (lm != null && !string.IsNullOrEmpty(lm.Type)) sb.Append(" : ").Append(lm.Type);
            sb.Append("\n").Append(rName).Append('.').Append(rc);
            if (rm != null && !string.IsNullOrEmpty(rm.Type)) sb.Append(" : ").Append(rm.Type);
            return sb.ToString();
        }

        internal static SqlColumnMeta MetaByName(List<SqlColumnMeta> metas, string name)
        {
            if (metas == null) return null;
            foreach (var m in metas)
                if (string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) return m;
            return null;
        }

        private static void AddColumns(List<CompletionCandidate> list, List<string> cols, ScopeTable t, string prefix,
            List<SqlColumnMeta> metas)
        {
            if (cols == null) return;
            AppendColumnItems(list, cols, prefix, metas, SrcOf(t), null);
        }

        /// <summary>列名→候选项（元数据副标题/悬停齐全；seen 非空时按名去重——多表混列防重）。</summary>
        private static void AppendColumnItems(List<CompletionCandidate> list, List<string> cols, string prefix,
            List<SqlColumnMeta> metas, string src, HashSet<string> seen)
        {
            var byName = metas == null ? null
                : metas.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                       .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var c in cols.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Match(c, prefix)) continue;   // 引擎侧早过滤（2026-10-24：a.w 续滤——万列宽表不塞满 200 上限）
                if (seen != null && !seen.Add(c)) continue;
                SqlColumnMeta m = null;
                if (byName != null && !byName.TryGetValue(c, out m)) m = null;
                list.Add(new CompletionCandidate
                {
                    Title = c,
                    Subtitle = m != null ? CompactSubtitle(m) : null,
                    Kind = "column",
                    Tooltip = m != null ? FullTooltip(m, src) : null,
                    KeyFirst = m != null && (m.Pk || m.Identity),   // 主键/IDENTITY 置顶档
                });
            }
        }

        /// <summary>行内紧凑副标题（dbForge 式）：类型 · NULL性 · PK · IDENTITY · 默认值。</summary>
        private static string CompactSubtitle(SqlColumnMeta m)
        {
            if (string.IsNullOrEmpty(m.Type)) return null;
            var parts = new List<string> { m.Type };
            if (!string.IsNullOrEmpty(m.Null)) parts.Add(m.Null);
            if (m.Pk) parts.Add("PK");
            if (m.Identity) parts.Add("IDENTITY");
            var def = TrimDefault(m.Default);
            if (def != null) parts.Add("默认 " + def);
            return string.Join(" · ", parts);
        }

        /// <summary>悬停全量提示（SQL Prompt 式）：逐行 列名/类型/可空/默认/IDENTITY/主键/所属表。</summary>
        private static string FullTooltip(SqlColumnMeta m, string src)
        {
            var lines = new List<string> { m.Name + (string.IsNullOrEmpty(m.Type) ? "" : " : " + m.Type) };
            if (!string.IsNullOrEmpty(m.Null)) lines.Add("可空 : " + m.Null);
            var def = TrimDefault(m.Default);
            if (def != null) lines.Add("默认 : " + def);
            if (m.Identity) lines.Add("IDENTITY 自增列");
            if (m.Pk) lines.Add("主键");
            if (!string.IsNullOrEmpty(src)) lines.Add("表 : " + src);
            return string.Join("\n", lines);
        }

        /// <summary>默认值定义剥最外一层括号（((0))→(0)；深度扫描确认外层确实包住全串才剥）。</summary>
        internal static string TrimDefault(string definition)
        {
            if (string.IsNullOrEmpty(definition)) return null;
            var d = definition.Trim();
            if (d.Length >= 2 && d[0] == '(' && d[d.Length - 1] == ')')
            {
                int depth = 0;
                for (int i = 0; i < d.Length; i++)
                {
                    if (d[i] == '(') depth++;
                    else if (d[i] == ')')
                    {
                        depth--;
                        if (depth == 0 && i < d.Length - 1) return d;   // 外层没包住全串（如 (0)+(1)）——原样
                    }
                }
                if (depth == 0) return d.Substring(1, d.Length - 2);
            }
            return d;
        }

        private static void AppendKeywords(List<CompletionCandidate> list, string prefix, bool statementOnly,
            HashSet<string> gate = null, bool includePhrases = true)
        {
            foreach (var k in TSqlKeywords.Set)
            {
                if (statementOnly && !IsStatementWord(k)) continue;
                if (gate != null && !gate.Contains(k)) continue;   // 子句位置门（语法预测）
                if (Match(k, prefix))
                {
                    // 单词被整词短语吸收（2026-10-27）：INNER 这类从不单用的词有「INNER JOIN」
                    // 命中当前前缀时不再单出——弹窗首项即整词，免得先 INNER 再手打 JOIN
                    if (includePhrases && ShadowedByPhrase(k, prefix, gate)) continue;
                    list.Add(new CompletionCandidate { Title = k, Subtitle = "关键字", Kind = "keyword", InsertText = k });
                }
            }
            if (!includePhrases) return;
            // 多词关键字整词候选（2026-10-27 用户需求）：按 PhraseAllowedAt 统一放行
            //（首词门 + JOIN 家族限连接位 + WITH( 表提示整词限表源刚结束位）
            foreach (var ph in TSqlKeywords.Phrases)
            {
                string head = PhraseHead(ph);
                if (statementOnly && !IsStatementWord(head)) continue;
                if (!PhraseAllowedAt(ph, head, gate)) continue;
                if (!Match(ph, prefix)) continue;
                list.Add(new CompletionCandidate { Title = ph, Subtitle = "关键字", Kind = "keyword", InsertText = ph });
            }
        }

        private static string PhraseHead(string phrase)
        {
            // 首词边界=空格或'('（表提示整词 WITH(NOLOCK) 首词是 WITH）
            int cut = phrase.Length;
            int sp = phrase.IndexOf(' ');
            if (sp >= 0 && sp < cut) cut = sp;
            int pa = phrase.IndexOf('(');
            if (pa >= 0 && pa < cut) cut = pa;
            return phrase.Substring(0, cut);
        }

        /// <summary>短语在当前门位是否放行：首词过子句位置门（首词合法位=短语合法位）；
        /// JOIN 家族首词限连接位（表源刚结束含已带提示/ON 谓词后可续链）；WITH( 表提示整词限
        /// 表源刚结束位（AfterTableSourceNoWith 经首词门天然拦截第二处 WITH(；语句起点 CTE 的
        /// WITH——Statement 门含 WITH——不是表提示位，不放行）。null 门（识别不了的位）不过滤
        /// 照放（保守兜底）。</summary>
        private static bool PhraseAllowedAt(string phrase, string head, HashSet<string> gate)
        {
            if (gate != null && !gate.Contains(head)) return false;
            if (TSqlKeywords.JoinPhraseHeads.Contains(head)) return gate == null || IsJoinContinuationGate(gate);
            if (TSqlKeywords.HintPhraseHeads.Contains(head)) return gate == null || ReferenceEquals(gate, SqlKeywordGate.AfterTableSource);
            return true;
        }

        /// <summary>短语首词 JOIN 家族的放行门：表源刚结束（含已带 WITH 提示）/ON 谓词后——
        /// JOIN 链可续的两个位置；null 门（识别不了的位）不过滤照放（保守兜底）。</summary>
        private static bool IsJoinContinuationGate(HashSet<string> gate)
        {
            return ReferenceEquals(gate, SqlKeywordGate.AfterTableSource)
                || ReferenceEquals(gate, SqlKeywordGate.AfterTableSourceNoWith)
                || ReferenceEquals(gate, SqlKeywordGate.AfterOnExpr);
        }

        /// <summary>FROM/JOIN 表源刚结束位（LEFT/RIGHT 在此被短语吸收——连接词头位）。</summary>
        private static bool IsTableSourceGate(HashSet<string> gate)
        {
            return ReferenceEquals(gate, SqlKeywordGate.AfterTableSource)
                || ReferenceEquals(gate, SqlKeywordGate.AfterTableSourceNoWith);
        }

        /// <summary>单词候选是否被整词短语吸收：恒吸收词（INNER/GROUP/WITH…从不单用——WITH 裸词
        /// 必须带 (）任意位；LEFT/RIGHT 仅表源位。条件=存在同首词短语在当前位放行
        ///（PhraseAllowedAt 同口径——短语被门滤掉时单词仍是该位唯一可选项，不吸收）且命中前缀。</summary>
        private static bool ShadowedByPhrase(string k, string prefix, HashSet<string> gate)
        {
            bool canShadow = TSqlKeywords.PhraseShadowAlways.Contains(k)
                || (IsTableSourceGate(gate) && TSqlKeywords.PhraseShadowFromSource.Contains(k));
            if (!canShadow) return false;
            foreach (var ph in TSqlKeywords.Phrases)
            {
                string head = PhraseHead(ph);
                if (!string.Equals(head, k, StringComparison.OrdinalIgnoreCase)) continue;
                if (!PhraseAllowedAt(ph, head, gate)) continue;
                if (Match(ph, prefix)) return true;
            }
            return false;
        }

        private static bool IsStatementWord(string k)
        {
            switch (k)
            {
                case "SELECT": case "WITH": case "INSERT": case "UPDATE": case "DELETE":
                case "DECLARE": case "EXEC": case "EXECUTE": case "CREATE": case "ALTER": case "DROP":
                    return true;
                default: return false;
            }
        }

        /// <summary>词内分隔符（匹配时透明剥除——两侧同剥；数字保留语义）。</summary>
        private static readonly char[] WordSeparators = { '_', '-', ' ', '.', '[', ']' };

        /// <summary>候选匹配（弹窗边输边滤同款单一口径）：精确前缀命中；否则分隔符透明模糊——
        /// 两侧剥掉 _ - 空格 . [ ] 后连续包含（2026-10-24 用户需求：tpse 应命中 TPS_Employee，
        /// 非字母分隔符不参与匹配；数字不透明：col1 不得命中 Col2；乱序不命中）。大小写不敏感。</summary>
        public static bool Match(string name, string prefix)
        {
            if (string.IsNullOrEmpty(prefix)) return true;
            var p = prefix.StartsWith("[", StringComparison.Ordinal) ? prefix.Substring(1) : prefix;
            if (name == null) return false;
            if (name.IndexOf(p, StringComparison.OrdinalIgnoreCase) == 0) return true;
            return StripSeparators(name).IndexOf(StripSeparators(p), StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static string StripSeparators(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (var c in s)
                if (Array.IndexOf(WordSeparators, c) < 0) sb.Append(c);
            return sb.ToString();
        }

        /// <summary>同前缀并列时的置顶档：SELECT（语句起点最高频）/WHERE（表源后最高频连接词）/
        /// WITH(NOLOCK)（表源后最高频表提示）/INNER JOIN（连接位打 in——INTERSECT 凭 9<10 短名
        /// 不得反超，2026-10-27 用户实录：WITH(NOLOCK) 后打 in 明显要的是 inner join）。</summary>
        private static bool KeywordTop(string title)
        {
            return string.Equals(title, "SELECT", StringComparison.OrdinalIgnoreCase)
                || string.Equals(title, "WHERE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(title, "WITH(NOLOCK)", StringComparison.Ordinal)
                || string.Equals(title, "INNER JOIN", StringComparison.Ordinal);
        }

        private static int Usage(Func<string, string, string, int> usageScore, string db, string schema, string name)
        {
            if (usageScore == null) return 0;
            try { return usageScore(db, schema, name); } catch { return 0; }
        }

        private static List<CompletionCandidate> OrderAndCap(List<CompletionCandidate> list, string prefix)
        {
            IEnumerable<CompletionCandidate> ordered = list;
            if (!string.IsNullOrEmpty(prefix))
            {
                var p = prefix.StartsWith("[", StringComparison.Ordinal) ? prefix.Substring(1) : prefix;
                ordered = list.OrderByDescending(c => string.Equals(c.Title, p, StringComparison.OrdinalIgnoreCase))
                              .ThenBy(c => c.Title != null && c.Title.StartsWith(p, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                              .ThenBy(c => c.KeyFirst ? 0 : 1)   // 主键/IDENTITY 置顶（2026-10-27 用户需求五：前缀并列时键列反超短名——e 前缀 EmpAutoID(PK) 压过 EmpNo）
                              .ThenBy(c => c.Kind == "join" ? 0 : 1)   // ON 条件位整词连接条件置顶（2026-10-27）
                              .ThenBy(c => c.Kind == "keyword" && KeywordTop(c.Title) ? 0 : 1)   // 同前缀并列 SELECT/WHERE 最前（语句/连接最高频词——2026-10-24 两轮用户裁定：se 要 SELECT、w 要 WHERE，短名优先的 SET 不得反超）
                              .ThenByDescending(c => c.Kind == "keyword" ? 0 : c.RankBoost)   // 历史频度只在对象组内软加权（2026-11-07 F2）：关键字档恒 0，不压关键字/键列/连接条件；全 0=旧顺序
                              .ThenBy(c => (c.Title ?? "").Length)   // 并列时短名优先（SELECT < SELECTX）
                              .ThenBy(c => c.Kind == "keyword" ? 1 : 0);
            }
            else
            {
                ordered = list.OrderBy(c => c.Kind == "join" ? 0 : (c.Kind == "keyword" ? 2 : 1))
                              .ThenBy(c => c.KeyFirst ? 0 : 1)   // 键列在同类内置顶（连接条件组内 PK 建基条件第一）
                              .ThenByDescending(c => c.Kind == "keyword" ? 0 : c.RankBoost)   // 无前缀分支同接历史频度（2026-11-07 F2）
                              .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase);
            }
            return ordered.Take(MaxItems).ToList();
        }

        /// <summary>Kind → 中文短标（弹窗副标题）。</summary>
        public static string KindZh(string kind)
        {
            switch (kind)
            {
                case "table": return "表";
                case "view": return "视图";
                case "synonym": return "同义词";
                case "proc": return "存储过程";
                case "func": return "函数";
                case "tvf": return "表值函数";
                case "seq": return "序列";
                case "column": return "列";
                case "schema": return "架构";
                case "keyword": return "关键字";
                case "join": return "连接条件";
                default: return kind;
            }
        }
    }
}

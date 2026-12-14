using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using WinAgent.Plugins.Abstractions;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 幽灵建议词块切块器（C4，用户裁定 2026-10-23 三批：右方向键逐词接受）。
    /// 块 = 一个词法单元：标识符（含 @@/## 双前缀整块）/[括号名]（]] 转义不切）/'串'（''
    /// 转义不切）/N'串'/数字（前导负号并块）/行注释整块/块注释整块/空白整段（换行+缩进一段，
    /// 便于逐行步进）/其余单字符（全角标点归此）。性质：全部块串接 === 原文（单测钉死）。
    /// </summary>
    public static class GhostChunker
    {
        /// <summary>取下一块；rest = 剩余文本。空文本返回 "" 且 rest=""。</summary>
        public static string NextChunk(string text, out string rest)
        {
            rest = "";
            if (string.IsNullOrEmpty(text)) return "";
            int n = text.Length;
            char c = text[0];
            int i = 1;

            if (char.IsWhiteSpace(c))
            {
                while (i < n && char.IsWhiteSpace(text[i])) i++;   // 空白整段（含换行缩进）
            }
            else if (c == '-' && i < n && text[i] == '-')
            {
                i = n;   // 行注释整块
            }
            else if (c == '/' && i < n && text[i] == '*')
            {
                i = 2;
                while (i < n)
                {
                    if (text[i] == '*' && i + 1 < n && text[i + 1] == '/') { i += 2; break; }
                    i++;
                }
                if (i > n) i = n;   // 未闭合也整块
            }
            else if (c == '\'' || ((c == 'N' || c == 'n') && i < n && text[i] == '\''))
            {
                if (c != '\'') i = 2;   // N 并入串块：跳过 N 与开引号（开引号不是闭引号）
                while (i < n)
                {
                    if (text[i] == '\'') { if (i + 1 < n && text[i + 1] == '\'') i += 2; else { i++; break; } }
                    else i++;
                }
            }
            else if (c == '[')
            {
                while (i < n)
                {
                    if (text[i] == ']') { if (i + 1 < n && text[i + 1] == ']') i += 2; else { i++; break; } }
                    else i++;
                }
            }
            else if (char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$')
            {
                while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '@' || text[i] == '#' || text[i] == '$')) i++;
            }
            else if (c == '-' && i < n && char.IsDigit(text[i]))
            {
                i = 2;   // 前导负号并块（-1 一步收）
                while (i < n && (char.IsDigit(text[i]) || text[i] == '.')) i++;
            }
            else
            {
                i = 1;   // 单标点/运算符（全角标点归此）
            }

            int len = Math.Min(Math.Max(i, 1), n);
            rest = text.Substring(len);
            return text.Substring(0, len);
        }

        /// <summary>性质自检（测试用）：全部块串接 === 原文。</summary>
        public static bool ConcatEquals(string text)
        {
            var sb = new StringBuilder();
            var cur = text ?? "";
            int guard = 0;
            while (cur.Length > 0 && guard++ < 10000)
            {
                var chunk = NextChunk(cur, out var rest);
                if (chunk.Length == 0) return false;   // 切块器防线：零长块即故障
                sb.Append(chunk);
                cur = rest;
            }
            return sb.ToString() == (text ?? "");
        }
    }

    /// <summary>
    /// AI 行内建议引擎（C4）：900ms 停顿防抖 + 单飞（新触发取消在途）+ 2s 冷却 + 4s 超时 +
    /// 静默失败。触发条件/提示词组装/结果校验是纯静态（无 UI 无计时器——单测直测）；
    /// 计时/网络编排在此类（UI 线程 DispatcherTimer——本仓泵纪律）。通道=v1.4 SqlWorkbench。
    /// </summary>
    public sealed class SqlGhostAdvisor : IDisposable
    {
        /// <summary>打字停顿防抖（2026-10-26 调研对齐：业界 45~75ms/Copilot 注册 0ms 交服务端
        /// 取消；900ms→350ms 保守起步，配合打字续显零网络复用，体感接近即时。降不到底的
        /// 原因：我们是远端 chat 模型单候选，无服务端 supersede 生态兜底）。</summary>
        public const int DebounceMs = 350;
        /// <summary>结果冷却（2026-10-26：2000→1000，接受后预取路径另行显式跳过）。</summary>
        public const int CooldownMs = 1000;
        /// <summary>超时 4s→8s（2026-10-26：思考模型 4s 全超时实录；禁思考后 128 token 一般
        /// 2-4s，慢模型/首连接仍有余量）。</summary>
        public const int TimeoutMs = 8000;
        public const int MaxGhostChars = 800;
        public const int MaxBeforeChars = 2400;
        public const int MaxAfterChars = 400;
        /// <summary>前文词元下限（P1-B；2026-10-26 用户实录校准 40→3）：40 照搬 Copilot 65 门槛
        /// 是口径错位——其 token 计数面向通用代码（标点/缩进全计），SQL 标识符信息密度高，
        /// "SELECT * FROM t a INNER JOIN t b on"仅 9 词元已是极佳续写点（用户实录被 40 门整句
        /// 误杀）。3=只拦"单词阶段"（SELECT/SE 打词时目录关键字弹窗主场），两条词起即放行。</summary>
        public const int MinContextTokens = 3;

        /// <summary>光标前词元计数（纯静态，P1-B）：MaxBeforeChars 窗口内连续词字符段数
        /// （标识符/数字各计一词；Copilot 按标点切词，SQL 场景按标识符计已够刻度）。</summary>
        internal static int CountPrefixTokens(string text, int caret)
        {
            if (string.IsNullOrEmpty(text) || caret <= 0) return 0;
            int end = Math.Min(caret, text.Length);
            int start = Math.Max(0, end - MaxBeforeChars);
            int count = 0;
            bool inToken = false;
            for (int i = start; i < end; i++)
            {
                bool word = IsWordChar(text[i]);
                if (word && !inToken) { count++; inToken = true; }
                else if (!word) inToken = false;
            }
            return count;
        }

        private readonly DispatcherTimer _debounce;
        private CancellationTokenSource _inFlight;
        private DateTime _cooldownUntil = DateTime.MinValue;
        private string _pendingText = "";
        private int _pendingCaret;
        private bool _disposed;
        // ── 打字续显（P0-A，2026-10-26 方案 v2）：幽灵显示后续打的字符与幽灵开头一致时
        // 直接裁剪复用（零网络，对标 Copilot startsWithAndExceeds）。lasts=幽灵与原文快照；
        // _reuseSatisfied=复用态（防 120ms 补全 tick 重启防抖把续显变成重发——审核⑦）。──
        private string _lastGhostText;
        private string _lastText;
        private int _lastCaret;
        private bool _reuseSatisfied;

        /// <summary>幽灵上屏（UI 线程回调；text 非空=显示，空=清除）。锚=触发时光标。</summary>
        public event Action<string> GhostChanged;

        /// <summary>状态上报（2026-10-26 用户需求：连接栏显示 AI 触发信息）：UI 线程回调，
        /// 值 ∈ req（请求中）/ ok（建议已出）/ empty（无建议）/ fail（失败/超时）/ cancel（取消）。</summary>
        public event Action<string> Status;

        public SqlGhostAdvisor()
        {
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DebounceMs) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); Fire(); };
        }

        // ── 纯逻辑（单测面）──

        /// <summary>触发条件评估（2026-10-26 用户裁定终版："只要不是弹出内置目录补全，都应该
        /// AI 补全"）。popupOpen 参数=**弹窗开着且弹的是目录项**（表/列/视图真名——归目录、AI
        /// 让位；只弹关键字如 WITH 不拦）。行尾字符白名单与空行拦截均废：任何位置停顿即触发
        /// （空行也续——上文完整语句+光标在下一空行正是续 WHERE/ORDER 的位置，2026-10-26
        /// 用户实录：FROM … WITH(NOLOCK) 后光标停第 3 行空行）；仅整篇空文档不触发（无从续）。</summary>
        public static bool ShouldTrigger(string text, int caret, bool aiEnabled, bool channelReady,
            bool imeComposing, bool popupOpen, bool executing, bool paneVisible)
        {
            if (!aiEnabled || !channelReady || imeComposing || executing || !paneVisible) return false;
            if (popupOpen) return false;   // 目录补全弹窗在弹真名——归目录
            if (string.IsNullOrEmpty(text) || caret <= 0) return false;   // 空文档无从续（空行不拦）
            // 字符串/注释内不发（2026-11-07 用户实录「两个单引号中输入文本内容时不应有补全提示」）：
            // 字面量内容由用户自由书写，AI 续写只会添乱。
            if (SqlCompletionEngine.InsideStringOrComment(text, caret)) return false;
            return true;
        }

        /// <summary>提示词组装（通盘 §5.4：ScriptDom 作用域表列清单反哺——与补全共享语义层）。</summary>
        public static string BuildPrompt(string database, string text, int caret, ScopeModel scope,
            Func<string, string, string, List<string>> columnsProvider, string fromCandidates = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("你是 SQL Server 查询编辑器的行内续写引擎。只输出紧接光标的续写文本，禁止任何解释、注释块标记或代码围栏。");
            if (!string.IsNullOrEmpty(database)) sb.AppendLine("当前数据库: " + database);
            if (!string.IsNullOrEmpty(fromCandidates))
                sb.AppendLine("光标正打在 FROM/JOIN 对象名上（词根未打完）。当前库真实候选对象（续写的对象名必须从中选，禁止编造不存在的库/表/视图）: " + fromCandidates);
            if (scope != null && scope.Tables.Count > 0)
            {
                sb.AppendLine("本语句 FROM 涉及对象的列（供引用，勿重复罗列）:");
                int shown = 0;
                foreach (var t in scope.Tables)
                {
                    if (shown >= 8) break;
                    List<string> cols = null;
                    var tdb = !string.IsNullOrEmpty(t.Db) ? t.Db : database;   // 三段名跨库表按表属库取列
                    if (t.ColumnsKnown && t.Columns.Count > 0) cols = t.Columns;
                    else if (columnsProvider != null) cols = columnsProvider(tdb, t.Schema, t.Name);
                    var display = string.IsNullOrEmpty(t.Schema) ? t.Name : t.Schema + "." + t.Name;
                    if (!string.IsNullOrEmpty(t.Db)) display = t.Db + "." + display;
                    if (cols != null && cols.Count > 0)
                    {
                        sb.AppendLine("  " + display + ": " + string.Join(", ", cols.Take(40)));
                        shown++;
                    }
                }
            }
            int beforeLen = Math.Min(caret, MaxBeforeChars);
            string before = text.Substring(caret - beforeLen, beforeLen);
            string after = text.Substring(caret, Math.Min(text.Length - caret, MaxAfterChars));
            sb.AppendLine("──光标前文本（末尾即光标处）──");
            sb.AppendLine(before);
            sb.AppendLine("──光标后文本──");
            sb.AppendLine(after);
            sb.Append("续写（只输出续写部分；输出直接从光标处接着写，严禁重复光标前已输入的最后一个词；若光标前是完整关键字（如 WHERE/INNER/ON），续写以空格开头）:");
            return sb.ToString();
        }

        /// <summary>结果校验：空/超长/错误特征头 → 弃（PiAi 静默错误文本插件侧兜底，审核 R2#8）。</summary>
        public static string Validate(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var t = text.TrimStart('\r', '\n');
            // 代码围栏剥离（2026-10-26：严格约束提示词下模型爱用 ```sql 包裹——旧逻辑直接弃
            // =整条建议消失，用户实录'没有 AI 补全'的候选根因之一）
            if (t.StartsWith("```", StringComparison.Ordinal))
            {
                int nl = t.IndexOfAny(new[] { '\r', '\n' });
                if (nl >= 0) t = t.Substring(nl).TrimStart('\r', '\n');
                int fenceEnd = t.LastIndexOf("```", StringComparison.Ordinal);
                if (fenceEnd >= 0) t = t.Substring(0, fenceEnd);
                t = t.TrimEnd('\r', '\n');
            }
            if (t.Length == 0 || t.Length > MaxGhostChars) return null;
            var head = t.Substring(0, Math.Min(60, t.Length));
            if (head.IndexOf("错误", StringComparison.Ordinal) >= 0
                || head.IndexOf("error:", StringComparison.OrdinalIgnoreCase) >= 0
                || head.IndexOf("```", StringComparison.Ordinal) >= 0)
                return null;
            return t;
        }

        /// <summary>FROM 对象位候选（2026-10-26 用户实录'哪里有跨库？'——用户只打了 from tps，
        /// 跨库三段名全是模型编的：此刻语句无完整表，作用域零元数据，模型只能瞎编对象名）。
        /// 纯静态可单测：当前库目录里前缀匹配的表/视图 → "schema.name, name…"（供提示词）。</summary>
        internal static string FromPositionCandidates(List<CatalogObject> objects, string prefix)
        {
            if (objects == null || string.IsNullOrEmpty(prefix)) return null;
            var hits = new List<string>();
            foreach (var o in objects)
            {
                if (o.Kind != "table" && o.Kind != "view") continue;
                // 匹配看"schema.name"联串与裸名双口径（引擎 Match 是包含语义且只看名字——
                // tps 作 schema 前缀时裸名 Employee 不含 tps，联串才命中）
                var disp = string.IsNullOrEmpty(o.Schema) || string.Equals(o.Schema, "dbo", StringComparison.OrdinalIgnoreCase)
                    ? o.Name : o.Schema + "." + o.Name;
                if (!SqlCompletionEngine.Match(o.Name, prefix) && !SqlCompletionEngine.Match(disp, prefix)) continue;
                if (!hits.Contains(disp)) hits.Add(disp);
                if (hits.Count >= 20) break;
            }
            return hits.Count == 0 ? null : string.Join(", ", hits);
        }

        /// <summary>回声/重叠剥离（2026-10-26 用户实录：输入 on 幽灵 onon…；二轮实录输入 tps
        /// 幽灵 tpsDemoHr… 显示成 tpstpsDemoHr——词没打完时模型把已敲词含在续写里）。统一规则：
        /// 幽灵以当前词开头（大小写不敏感）→ **一律剥掉该词**——幽灵的显示与 Tab 插入都发生在
        /// 光标处（当前词之后），已敲部分不能再出现在幽灵里：`on`+幽灵`on a.x`→` a.x`；
        /// `tps`+幽灵`tpsDemoHr.dbo…`→`DemoHr.dbo…`（合并后正好 tpsDemoHr…）；`Sel`+幽灵`SELECT 1`
        /// →`ECT 1`（词内补全同样成立）。幽灵恰=当前词→纯回声清空。纯静态可单测。</summary>
        internal static string StripEchoPrefix(string ghost, string text, int caret)
        {
            if (string.IsNullOrEmpty(ghost) || string.IsNullOrEmpty(text) || caret <= 0 || caret > text.Length) return ghost;
            int end = caret;
            int start = caret;
            while (start > 0 && IsWordChar(text[start - 1])) start--;
            if (start < end)
            {
                var word = text.Substring(start, end - start);
                if (word.Length > 0 && ghost.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                    return ghost.Substring(word.Length);   // 恰=当前词 → ""（纯回声清空）；否则剩余（含可能的前导空白）
            }
            // 括号收尾回声（2026-10-26 用户实录：…WITH(NOLOCK)| 幽灵 ")WHERE …"——词回声规则
            // 够不着（光标前非词字符），幽灵自带 ) 叠在已打 ) 上渲染、WHERE 紧贴=粘着假象，
            // Tab 还会插出双括号）。收尾括号字符只可能是回声（不存在"打了 ) 又紧跟预言 )"的
            // 合理续写——那种情况文本尾不是括号，走不进本分支）：取文本尾连续收尾括号串按
            // 书写序与幽灵开头比对（尾串 "])" 对幽灵 "])…"——序反了逐位比会错位），剥同串；
            // 剥后由 EnsureLeadingSpace 的收尾标点规则在 ) 边界补空格。引号开/闭歧义不剥。
            int run = 0;
            while (caret - 1 - run >= 0 && IsClosingBracket(text[caret - 1 - run])) run++;
            if (run > 0 && ghost.Length >= run && ghost.StartsWith(text.Substring(caret - run, run), StringComparison.Ordinal))
                return ghost.Substring(run);
            return ghost;
        }

        private static bool IsClosingBracket(char c)
        {
            return c == ')' || c == ']' || c == '}';
        }

        /// <summary>关键字边界补空格（2026-10-26 用户质证终版："必须考虑好与行末字母间是否
        /// 空格"）。三层判定（粘连=光标前是词字符且幽灵以词字符开头时）：
        /// ①前词是 SQL 关键字 → 补（WHERE+幽灵a.x）；②幽灵首 token 是关键字 → 补（别名a+WHERE）；
        /// ③双标识符粘连（AND b+幽灵fQty——①②都不中，旧规则粘成 bfQty 的漏网）：
        /// wordCanContinue 判定器（Fire 传：作用域别名/表名/列名+目录里存在**严格前缀**命中）——
        /// 前词是已知标识符的严格前缀（fGoo→fGoodsID/tps→tpsDemoHr）=词没打完→不补；
        /// 否则（别名 b/完整列名/未知词）=词已完整→补。无判定器（旧调用）保守不补。</summary>
        internal static string EnsureLeadingSpace(string ghost, string text, int caret, Func<string, bool> wordCanContinue = null)
        {
            if (string.IsNullOrEmpty(ghost) || caret <= 0 || caret > text.Length) return ghost;
            if (!IsWordChar(ghost[0])) return ghost;   // 幽灵已以空格/标点开头——无需补
            char prev = text[caret - 1];
            if (char.IsWhiteSpace(prev)) return ghost;
            // 开括号/限定符后紧贴词字符是正确形态：(SELECT、a.col、[name] 内续打——不补
            if (prev == '(' || prev == '[' || prev == '{' || prev == '.') return ghost;
            if (!IsWordChar(prev)) return " " + ghost;   // 收尾标点后紧跟词字符=粘连（)WHERE、*FROM、=AND）——必补（2026-10-26 用户实录 WITH(NOLOCK) 后接 WHERE）
            int start = caret;
            while (start > 0 && IsWordChar(text[start - 1])) start--;
            var prevWord = text.Substring(start, caret - start);
            if (prevWord.Length == 0) return ghost;
            if (TSqlKeywords.IsKeyword(prevWord)) return " " + ghost;   // 方向①：前词是完整关键字
            int head = 0;   // 方向②：幽灵首 token 是关键字（WHERE/JOIN/ON…开新子句）
            while (head < ghost.Length && IsWordChar(ghost[head])) head++;
            if (head > 0 && TSqlKeywords.IsKeyword(ghost.Substring(0, head))) return " " + ghost;
            // 方向②½：关键字词内续写（2026-10-26 取证驱动 v3 抓获）：前词是某关键字的严格前缀
            // 且幽灵词符头与之合并恰成关键字（WHER+E a…→WHERE / sel+ECT→SELECT）——模型在
            // 逐字补全关键字，属词内续写不补空格（旧实现漏到③被当完整词硬插成 "WHER E"）
            if (head > 0 && TSqlKeywords.IsKeyword(prevWord + ghost.Substring(0, head))) return ghost;
            // 方向③：双标识符粘连——已知标识符严格前缀判定
            if (wordCanContinue == null) return ghost;   // 无判定器：保守不补（兼容旧调用）
            return wordCanContinue(prevWord) ? ghost : " " + ghost;
        }

        /// <summary>幽灵内部粘连归一化。规则一（2026-10-26 首例：光标在 `…Mst ␣`，模型返回
        /// `bon a.fGoodsID…`——别名 b 与 on 焊死）：每个词符串以 on/where 结尾且前缀长 1..2
        /// （别名形态）→ 拆开补空格；不拆 and/or（band 误杀）、前缀&gt;2 不拆（person/region）。
        /// 规则二（2026-10-26 用户实录 `WITH(nolock)ON`/`)INNER`——模型自己生成的收尾括号后
        /// 漏空格，焊死在幽灵**内部**：回声剥离只管与已打文本的接缝、边界补空格只管幽灵开头，
        /// 内部无人管）：收尾括号字符（) ] }）后紧跟词字符 → 插空格。T-SQL 里 )]后紧跟
        /// 字母/数字/标识符不存在合法紧贴形态（(SELECT 是开括号不管，a,b/=1 是常规紧贴不碰）。
        /// chat 模型归一化器独有——FIM 训练目标（Copilot 路线）模型输出自带正确空白。</summary>
        internal static string NormalizeInternalGlue(string ghost)
        {
            if (string.IsNullOrEmpty(ghost)) return ghost;
            // 规则二先行：收尾括号+词字符 插空格（插出的空格自然隔断词串，规则一的
            // 词界判定不受影响——`nolock)on` 先变 `nolock) on`，on 独立成词 runLen=2 不触发拆分）
            var sb = new System.Text.StringBuilder(ghost.Length + 4);
            for (int k = 0; k < ghost.Length; k++)
            {
                sb.Append(ghost[k]);
                if (IsClosingBracket(ghost[k]) && k + 1 < ghost.Length && IsWordChar(ghost[k + 1]))
                    sb.Append(' ');
            }
            ghost = sb.ToString();
            sb = new System.Text.StringBuilder(ghost.Length + 4);
            int i = 0, n = ghost.Length;
            while (i < n)
            {
                if (!IsWordChar(ghost[i])) { sb.Append(ghost[i]); i++; continue; }
                int runStart = i;
                while (i < n && IsWordChar(ghost[i])) i++;
                int runLen = i - runStart;
                bool split = false;
                if (runLen >= 3 && runLen <= 2 + 6)   // 前缀1..2 + on(2)/where(5) 最长 2+5
                {
                    var run = ghost.Substring(runStart, runLen);
                    if (run.EndsWith("on", StringComparison.OrdinalIgnoreCase) && runLen >= 3 && runLen <= 4)
                        split = true;   // Xon/Xxon → X on
                    else if (run.EndsWith("where", StringComparison.OrdinalIgnoreCase) && runLen >= 6 && runLen <= 7)
                        split = true;   // Xwhere/Xxwhere → X where
                    if (split)
                        sb.Append(run.Substring(0, runLen - (run.EndsWith("where", StringComparison.OrdinalIgnoreCase) ? 5 : 2)))
                           .Append(' ')
                           .Append(run.Substring(runLen - (run.EndsWith("where", StringComparison.OrdinalIgnoreCase) ? 5 : 2)));
                    else sb.Append(run);
                }
                else sb.Append(ghost, runStart, runLen);
            }
            return sb.ToString();
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';   // $ 与 GhostChunker 词字符集统一（2026-10-26 审核⑦）
        }

        /// <summary>复读检测（P1-C，2026-10-26 审核⑤参数修正版）：GhostChunker 词块序列上找
        /// 周期 2..12 的重复——**两整段相同 + 第三段允许缺尾块**（循环单元的尾随空白块在末段
        /// 常缺失：`AND a.x=1 `×3 实际 23 块不是 24，三整段判定永远差一块——反射实测翻车教训）；
        /// 尾窗 32 块；周期单元须含 ≥1 个词/数字块（防 `)))` 嵌套闭合误报）。纯静态可单测。</summary>
        internal static bool IsRepetitive(string ghostText)
        {
            if (string.IsNullOrEmpty(ghostText)) return false;
            var blocks = new List<string>();
            var cur = ghostText;
            int guard = 0;
            while (cur.Length > 0 && guard++ < 4000)
            {
                var chunk = GhostChunker.NextChunk(cur, out var rest);
                if (chunk.Length == 0) return false;   // 切块器防线
                blocks.Add(chunk);
                cur = rest;
            }
            int n = blocks.Count;
            if (n < 5) return false;   // 至少装得下 2 整段 + 1 块（a a a = 5 块）
            int tailStart = Math.Max(0, n - 32);
            for (int p = 2; p <= 12; p++)
            {
                for (int i = tailStart; i + 2 * p < n; i++)
                {
                    bool same = true;
                    for (int k = 0; k < p && same; k++)
                        if (!string.Equals(blocks[i + k], blocks[i + p + k], StringComparison.Ordinal)) same = false;
                    if (!same) continue;
                    int thirdLen = Math.Min(p, n - i - 2 * p);   // 第三段允许缺尾块（尾随空白常缺）
                    if (thirdLen < Math.Max(1, p - 1)) continue;
                    bool thirdSame = true;
                    for (int k = 0; k < thirdLen && thirdSame; k++)
                        if (!string.Equals(blocks[i + k], blocks[i + 2 * p + k], StringComparison.Ordinal)) thirdSame = false;
                    if (!thirdSame) continue;
                    bool hasToken = false;   // 误报护栏：周期单元须含词/数字块
                    for (int k = 0; k < p; k++)
                        if (blocks[i + k].Any(ch => char.IsLetterOrDigit(ch))) { hasToken = true; break; }
                    if (hasToken) return true;
                }
            }
            return false;
        }

        // ── 模型解析（2026-10-26 加固②：跟随会话遇思考锁死自动降级——纯静态可单测）──

        /// <summary>续写模型解析结果：Key/Variant=null 表示跟随会话（且未触发降级）。</summary>
        internal sealed class GhostModelResolution
        {
            public string Key;
            public string Variant;
            /// <summary>跟随会话但活动模型思考锁死，自动降级到了清单第一个非锁死模型。</summary>
            public bool FallbackApplied;
            /// <summary>最终生效模型思考锁死（禁不了）——调用方应放大输出预算（思考与正文
            /// 共享 max_tokens：2026-10-26 用户实录 ok tokens=128 out=0=128 全被思考吃掉）。</summary>
            public bool Locked;
        }

        /// <summary>通道模型清单（老宿主/异常→null=不可知，不降级）。</summary>
        internal static List<LlmModelInfo> ListModelsSafe()
        {
            try
            {
                var c = SqlWorkbench.LlmChannel;
                return c == null ? null : c.ListModels();
            }
            catch { return null; }
        }

        /// <summary>解析逻辑（单测面）：专用模型照用（用户显式选择即使锁死也尊重——宿主侧
        /// 加固①会降强度不硬禁）；跟随会话时取 IsActive 行，活动模型思考锁死 → 自动降级
        /// 清单第一个非锁死模型（无清单/无非锁死模型→保持跟随）。Locked=最终生效模型是否
        /// 思考锁死（显式选锁死或全锁死无处降级时为 true）。</summary>
        internal static GhostModelResolution ResolveGhostModel(SqlPaneSettings cfg, List<LlmModelInfo> models)
        {
            var r = new GhostModelResolution { Key = cfg != null ? cfg.GhostModelKey : null, Variant = cfg != null ? cfg.GhostModelVariant : null };
            if (models == null || models.Count == 0)
            {
                // 清单不可知（老宿主）：无从判定锁死——按未锁死走（禁思考参数照发，宿主侧兜底）
                return r;
            }
            if (!string.IsNullOrEmpty(r.Key))
            {
                var hit = models.FirstOrDefault(x => string.Equals(x.Id, r.Key, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.ModelId ?? "", r.Variant ?? "", StringComparison.OrdinalIgnoreCase));
                r.Locked = hit != null && hit.ThinkingLocked;
                return r;   // 专用模型：用户选择优先
            }
            var active = models.FirstOrDefault(x => x.IsActive) ?? models[0];
            if (active == null) return r;
            if (!active.ThinkingLocked) return r;
            var fb = models.FirstOrDefault(x => !x.ThinkingLocked);
            if (fb == null || ReferenceEquals(fb, active))
            {
                r.Locked = true;   // 全锁死无处降——保持跟随但放大预算兜底
                return r;
            }
            r.Key = fb.Id;
            r.Variant = fb.ModelId;
            r.FallbackApplied = true;
            return r;
        }

        // ── 编排（UI 线程）──

        // ── 打字续显判定（P0-A 纯静态可单测）──

        internal enum GhostReuse { None, Trimmed, Exhausted }

        /// <summary>续显判定（对标 Copilot startssWithAndExceeds）：newText 以 oldText 为前缀
        /// 且只在原光标处有插入（光标前进）；插入串全为词字符/空格；幽灵以插入串开头（大小写
        /// 不敏感）→ 裁掉插入串：剩余非空=Trimmed（重显）；恰好吃完=Exhausted（隐式接受→预取）。
        /// 其余（打偏/删除/它处编辑/插入结构字符）=None 走正常防抖重发。</summary>
        internal static GhostReuse TryReuseGhost(string ghost, string oldText, int oldCaret,
            string newText, int newCaret, out string newGhost)
        {
            newGhost = ghost;
            if (string.IsNullOrEmpty(ghost) || string.IsNullOrEmpty(oldText) || string.IsNullOrEmpty(newText)) return GhostReuse.None;
            if (newText.Length <= oldText.Length) return GhostReuse.None;   // 删除或原地
            if (!newText.StartsWith(oldText, StringComparison.Ordinal)) return GhostReuse.None;   // 非前缀（它处编辑）
            if (newCaret < oldCaret || newCaret > newText.Length) return GhostReuse.None;   // 光标回退/越界
            var inserted = newText.Substring(oldCaret, newCaret - oldCaret);
            if (inserted.Length == 0) return GhostReuse.None;
            foreach (var ch in inserted)
                if (!IsWordChar(ch) && ch != ' ') return GhostReuse.None;   // 结构字符（括号/引号/换行…）不复用
            if (!ghost.StartsWith(inserted, StringComparison.OrdinalIgnoreCase)) return GhostReuse.None;   // 打偏
            var rest = ghost.Substring(inserted.Length);
            if (rest.Length == 0) { newGhost = ""; return GhostReuse.Exhausted; }
            newGhost = rest;
            return GhostReuse.Trimmed;
        }

        /// <summary>接受路径幽灵重锚（词收/外部重锚）：同步 lasts+pending+复用满足位并停防抖
        /// （接受中途 TextChanged 已上膛 350ms——到点再 Fire 会被单飞取消重发白烧，审核③）。</summary>
        public void OnGhostReanchored(string ghost, string text, int caret)
        {
            if (_disposed) return;
            _debounce.Stop();
            _lastGhostText = ghost;
            _lastText = text;
            _lastCaret = caret;
            _pendingText = text;
            _pendingCaret = caret;
            _reuseSatisfied = true;
        }

        /// <summary>编辑器状态变化通知（文本/光标/门旗）——重置防抖；不可触发时清幽灵；
        /// 打字与幽灵开头相容时**裁剪复用不发请求**（P0-A）。</summary>
        public void Notify(string text, int caret, bool aiEnabled, bool channelReady,
            bool imeComposing, bool popupOpen, bool executing, bool paneVisible)
        {
            if (_disposed) return;
            if (!ShouldTrigger(text, caret, aiEnabled, channelReady, imeComposing, popupOpen, executing, paneVisible))
            {
                _debounce.Stop();
                _reuseSatisfied = false;
                ClearGhost();
                return;
            }
            // 同输入短路：防抖活着（打字后的重复 Notify 不重置计时——120ms 补全 tick 否则把
            // 350ms 拖成 470ms+，审核⑦）或复用满足位（续显后不再上膛，新请求只在输入再变时发）。
            // 注意：Cancel 后防抖已死且复用位清零 → 短路不命中 → 120ms tick 正常重新上膛。
            if (text == _pendingText && caret == _pendingCaret && (_debounce.IsEnabled || _reuseSatisfied)) return;
            _reuseSatisfied = false;
            if (!string.IsNullOrEmpty(_lastGhostText))
            {
                var reuse = TryReuseGhost(_lastGhostText, _lastText, _lastCaret, text, caret, out var newGhost);
                if (reuse == GhostReuse.Trimmed)
                {
                    _lastGhostText = newGhost; _lastText = text; _lastCaret = caret;
                    _pendingText = text; _pendingCaret = caret;   // Ctrl+. 不打旧文本（审核⑦）
                    _reuseSatisfied = true;
                    RaiseGhost(newGhost);   // SqlPane 侧 OnGhostChanged 重锚（光标已推进）
                    return;
                }
                if (reuse == GhostReuse.Exhausted)
                {
                    // 打完整条幽灵 = 隐式接受 → 清显示 + 立即预取下一跳（跳过冷却，P1-A 语义）
                    _lastGhostText = null;
                    RaiseGhost("");
                    _pendingText = text; _pendingCaret = caret;
                    _cooldownUntil = DateTime.MinValue;
                    Fire();
                    return;
                }
                _lastGhostText = null;   // None=打偏：清记录走正常防抖重发
                RaiseGhost("");   // 显示同步清（2026-10-26 取证：旧实现只清快照留显示，靠随后
                                  // 的 SelectionChanged 扫尾——caret==锚点跳过等路径下幽灵带旧锚点
                                  // 残留，DrawGhost 从旧锚左缘画会把前导空格藏进已打字符=显示粘着）
            }
            _pendingText = text;
            _pendingCaret = caret;
            _debounce.Stop();
            _debounce.Start();
        }

        /// <summary>手动要一条（Ctrl+.）：跳过防抖与冷却，仍受单飞约束（取消旧请求）。</summary>
        public void RequestNow()
        {
            if (_disposed) return;
            _debounce.Stop();
            if (_pendingText.Length > 0) Fire();
        }

        private async void Fire()
        {
            if (_disposed) return;
            var channel = SqlWorkbench.LlmChannel;
            if (channel == null || !SqlWorkbench.LlmReady) { ClearGhost(); return; }
            if (DateTime.UtcNow < _cooldownUntil) return;
            var text = _pendingText;
            int caret = _pendingCaret;
            // 前文词元下限（P1-B，2026-10-26 审核④：放在 Scope/单飞/列预热**之前**早退——
            // 挂 BuildPrompt 后会白预热+白取消在飞请求；<MinContextTokens 的上下文模型只能
            // 瞎猜，不发网络不进冷却（空上下文不是模型错误））
            if (CountPrefixTokens(text, caret) < MinContextTokens)
            {
                RaiseStatus("empty");
                ClearGhost();
                return;
            }
            var scope = SqlScopeAnalyzer.Analyze(text, caret);   // 触发时解析（不逐键）
            var old = Interlocked.Exchange(ref _inFlight, new CancellationTokenSource());
            if (old != null) { try { old.Cancel(); } catch { } try { old.Dispose(); } catch { } }
            var cts = _inFlight;
            var snap = SqlPaneState.Default.Snapshot();
            var snapDb = snap.Database;
            // 列元数据预热（2026-10-26 用户实录"建议的列名都是错误的"根因之一：列提供器是
            // TryGetColumns 同步窥缓存，首用某表缓存为空→BuildPrompt 静默跳过该表→模型拿不到
            // 任何结构只能瞎编列名，且幽灵路径没有补全弹窗那套预取+重触发闭环。请求前对作用
            // 域内的库表/视图异步拉列（≤8 张；跨库表按表属库；#/@ 临时对象与派生表跳过），
            // 拉到即入缓存——本条请求就能带上真列名（慢一拍的下一条必然带上）。
            if (snap.Connected && !snap.ConnectionBroken && scope != null)
            {
                int warmed = 0;
                foreach (var t in scope.Tables)
                {
                    if (warmed >= 8 || cts.IsCancellationRequested) break;
                    if (t.Kind != "table" && t.Kind != "view") continue;
                    var n = t.Name ?? "";
                    if (n.Length == 0 || n.StartsWith("#") || n.StartsWith("@")) continue;
                    var tdb = !string.IsNullOrEmpty(t.Db) ? t.Db : snapDb;
                    try { await SqlCatalogCache.Default.GetColumnsAsync(tdb, t.Schema, t.Name).ConfigureAwait(false); warmed++; }
                    catch { }
                }
            }
            // FROM 对象位候选（2026-10-26 用户实录'哪里有跨库'：from tps 打到一半时语句无完整
            // 表、作用域零元数据，模型只能编对象名）——词根前缀匹配当前库目录，真名进提示词。
            string fromCandidates = null;
            try
            {
                var ctx = SqlCompletionEngine.Classify(text, caret);
                if (ctx != null && ctx.Mode == "objectAfterFrom" && !string.IsNullOrEmpty(ctx.Prefix) && !string.IsNullOrEmpty(snapDb))
                    fromCandidates = FromPositionCandidates(SqlCatalogCache.Default.GetObjects(snapDb), ctx.Prefix);
            }
            catch { }
            var prompt = BuildPrompt(snapDb, text, caret, scope,
                (db, sch, tbl) =>
                {
                    if (string.IsNullOrEmpty(sch)) sch = SqlCatalogCache.Default.ResolveSchema(db, tbl);   // 无架构限定表名反查真实架构（同补全列提供器）
                    return SqlCatalogCache.Default.TryGetColumns(db, sch, tbl);
                }, fromCandidates);
            var ghostCfg = SqlPaneSettingsStore.Default.Load();
            var resolved = ResolveGhostModel(ghostCfg, ListModelsSafe());
            var req = new LlmCompletionRequest
            {
                Prompt = prompt,
                // 输出预算（2026-10-26 用户裁定"思考模型也应该能补全"）：思考与正文共享
                // max_tokens——锁死模型 128 上限被思考独吞（实录 ok tokens=128 out=0），
                // 放大到 768 让正文有机会落地；非锁死（已禁思考）128 即够且更快。
                MaxOutputTokens = resolved.Locked ? 768 : 128,
                PurposeTag = "sql-editor-inline",
                TimeoutMs = TimeoutMs,
                ModelKey = resolved.Key,                        // v1.5 专用模型配置键（null=跟随会话/含自动降级）
                ModelVariantId = resolved.Variant,              // v1.5 具体型号（多型号配置逐 id 选）
                DisableThinking = ghostCfg.GhostDisableThinking, // v1.5 禁思考（默认开；锁死家族宿主降 effort=low）
            };
            // 已知标识符严格前缀判定器（EnsureLeadingSpace 方向③用，2026-10-26 用户质证
            // "必须考虑好与行末字母间空格"——AND b+幽灵fQty 双标识符粘连漏网）：
            // 前词是作用域别名/表名/列名/目录对象的**严格前缀**（更长的已知标识符存在）
            // =词没打完（fGoo→fGoodsID/tps→tpsDemoHr）；否则=词已完整（别名b/完整列名）→补空格。
            Func<string, bool> wordCanContinue = w =>
            {
                try
                {
                    if (string.IsNullOrEmpty(w)) return false;
                    if (scope != null)
                    {
                        foreach (var t in scope.Tables)
                        {
                            var alias = t.Alias ?? "";
                            var name = t.Name ?? "";
                            if (alias.Length > w.Length && alias.StartsWith(w, StringComparison.OrdinalIgnoreCase)) return true;
                            if (name.Length > w.Length && name.StartsWith(w, StringComparison.OrdinalIgnoreCase)) return true;
                            var cols = SqlCatalogCache.Default.TryGetColumns(snapDb, t.Schema, t.Name);
                            if (cols != null)
                                foreach (var c in cols)
                                    if (c != null && c.Length > w.Length && c.StartsWith(w, StringComparison.OrdinalIgnoreCase)) return true;
                        }
                    }
                    foreach (var o in SqlCatalogCache.Default.GetObjects(snapDb))
                        if (o.Name != null && o.Name.Length > w.Length && o.Name.StartsWith(w, StringComparison.OrdinalIgnoreCase)) return true;
                    return false;
                }
                catch { return false; }
            };
            try
            {
                RaiseStatus("req");
                var res = await Task.Run(() => channel.CompleteAsync(req, cts.Token), cts.Token).ConfigureAwait(true);
                if (_disposed || cts.IsCancellationRequested) { RaiseStatus("cancel"); return; }
                // 过期守卫（2026-10-26 用户实录"显示粘着但 Tab 落盘正常"取证链）：模型在飞期间
                // 用户又打了字（Notify 已更新 _pending*）——本条按旧文本归一化的幽灵若照常上屏
                // 会锚到新光标（串旧锚新=错位渲染/双回声），静默丢弃；新输入自己的防抖紧随其后
                if (_pendingText != text || _pendingCaret != caret) { RaiseStatus("stale"); return; }
                var ghost = res != null ? Validate(res.Text) : null;
                if (!string.IsNullOrEmpty(ghost))
                {
                    ghost = StripEchoPrefix(ghost, text, caret);
                    ghost = EnsureLeadingSpace(ghost, text, caret, wordCanContinue);
                    ghost = NormalizeInternalGlue(ghost);   // 幽灵内部粘连（b+on 焊死）——2026-10-26 用户实录
                    if (IsRepetitive(ghost)) ghost = null;   // P1-C：模型复读（子句循环拼接）→ 弃
                }
                _cooldownUntil = DateTime.UtcNow.AddMilliseconds(CooldownMs);
                // 打字续显快照（P0-A）：成功建议记 lasts 供后续打字裁剪复用；空结果清记录
                if (string.IsNullOrEmpty(ghost)) _lastGhostText = null;
                else { _lastGhostText = ghost; _lastText = text; _lastCaret = caret; }
                RaiseGhost(ghost ?? "");
                RaiseStatus(string.IsNullOrEmpty(ghost) ? "empty" : "ok");
            }
            catch (Exception)
            {
                if (!_disposed && !cts.IsCancellationRequested)
                {
                    _cooldownUntil = DateTime.UtcNow.AddMilliseconds(CooldownMs);
                    RaiseGhost("");
                    RaiseStatus("fail");
                }
            }
        }

        private void RaiseGhost(string text)
        {
            var h = GhostChanged;
            if (h != null) { try { h(text); } catch { } }
        }

        private void RaiseStatus(string s)
        {
            var h = Status;
            if (h != null) { try { h(s); } catch { } }
        }

        private void ClearGhost() { RaiseGhost(""); }

        public void Cancel()
        {
            if (_disposed) return;
            _debounce.Stop();
            _reuseSatisfied = false;
            _lastGhostText = null;   // 续显快照一并作废（光标移走/显式取消后再打不复用旧幽灵）
            var old = Interlocked.Exchange(ref _inFlight, null);
            if (old != null) { try { old.Cancel(); } catch { } try { old.Dispose(); } catch { } }
            ClearGhost();
        }

        /// <summary>接受后预取下一跳（P1-A）：Tab 整段收/词收耗尽/打完整条幽灵后由 SqlPane 调。
        /// 停防抖（接受中途 TextChanged 已上膛——到点再 Fire 会被单飞取消重发白烧，审核③）+
        /// 清冷却（预取语义）+ 全门旗重评估（弹窗开着/IME 中不预取，不烧 token）。</summary>
        public void NotifyNextAfterAccept(string text, int caret, bool aiEnabled, bool channelReady,
            bool imeComposing, bool popupOpen, bool executing, bool paneVisible)
        {
            if (_disposed) return;
            _debounce.Stop();
            _reuseSatisfied = false;
            _lastGhostText = null;
            if (!ShouldTrigger(text, caret, aiEnabled, channelReady, imeComposing, popupOpen, executing, paneVisible))
                return;
            _pendingText = text;
            _pendingCaret = caret;
            _cooldownUntil = DateTime.MinValue;
            Fire();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _debounce.Stop();
            var old = Interlocked.Exchange(ref _inFlight, null);
            if (old != null) { try { old.Cancel(); } catch { } }
        }
    }
}

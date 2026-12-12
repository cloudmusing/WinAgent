using System;
using System.Collections.Generic;

namespace WinAgent.Sql.Plugin
{
    /// <summary>着色 span 的 token 种类（渲染查色板用）。2026-11-04 起 SSMS 复刻分层：
    /// SysFunc=系统函数与 @@ 系统变量（品红）、SysObject=sys./INFORMATION_SCHEMA. 系统架构
    /// 与对象段（绿）、SysProc=sp_/xp_ 系统存储过程（栗）、Type=系统类型（SSMS 不着色→
    /// 正文色）、Op 含符号与逻辑词 AND/OR/NOT…（SSMS 深灰）。</summary>
    public enum SqlTokenKind
    {
        Keyword, Comment, String, Number, BracketId, Ident, Op, Whitespace,
        SysFunc, SysObject, SysProc, Type,
    }

    /// <summary>一个着色片段（行内字符区间）。</summary>
    public struct ColorSpan
    {
        public int Start;   // 行内起点
        public int Length;
        public SqlTokenKind Kind;
    }

    /// <summary>
    /// 行首延续状态（C2，审核 R3-P1）：T-SQL 的 '字符串'/'[括号名/'"双引号名' 都可跨行
    /// （未闭合跨行延续是打字常态）；块注释嵌套带深度。收敛比较 = 完整状态相等。
    /// </summary>
    public struct LineState : IEquatable<LineState>
    {
        public LineKind Kind;
        /// <summary>块注释嵌套深度（Kind=BlockComment 时有效）。</summary>
        public int CommentDepth;

        public bool Equals(LineState other)
        {
            return Kind == other.Kind && (Kind != LineKind.BlockComment || CommentDepth == other.CommentDepth);
        }

        public static LineState None { get { return new LineState { Kind = LineKind.None }; } }
    }

    public enum LineKind { None, BlockComment, String, BracketId, DQuoteId }

    /// <summary>
    /// 行级 T-SQL 分词着色器（C2）：单行进出状态机——输入行首状态，输出下一行行首状态；
    /// 相邻判定口径与只读闸 Tok 一致（不跨行前瞻：行尾 N + 下行 ' 不拼 N' 串）。
    /// spans 恒覆盖整行（长度和=行长度——性质由单测钉死）。
    /// </summary>
    public static class TSqlColorizer
    {
        public static List<ColorSpan> TokenizeLine(string line, ref LineState state)
        {
            var spans = new List<ColorSpan>();
            int i = 0, n = line == null ? 0 : line.Length;
            // 空行在延续态（块注释/串/括号名跨行）不清状态：空 spans、状态原样带过
            // （2026-11-05 用户实录：块注释里的空行把注释腰斩——非空行未闭合会提前 return
            //   保住状态，唯独空行两个循环都不进、掉到底部的无条件 state=None 清掉延续，
            //   空行之后整段注释全按代码着色）
            if (n == 0 && state.Kind != LineKind.None) return spans;
            // sys. 链判定状态（行内左→右，不跨行）：最近单词 token + 其后是否紧跟点号
            string lastWord = null;
            bool afterSysDot = false;

            // 延续态：整段着色直到闭合或行尾
            while (i < n && state.Kind != LineKind.None)
            {
                if (state.Kind == LineKind.BlockComment)
                {
                    int s = i;
                    while (i < n && state.CommentDepth > 0)
                    {
                        if (line[i] == '/' && i + 1 < n && line[i + 1] == '*') { state.CommentDepth++; i += 2; }
                        else if (line[i] == '*' && i + 1 < n && line[i + 1] == '/') { state.CommentDepth--; i += 2; }
                        else i++;
                    }
                    if (i > s) spans.Add(new ColorSpan { Start = s, Length = i - s, Kind = SqlTokenKind.Comment });
                    if (state.CommentDepth > 0) return spans;   // 跨行延续
                    state = LineState.None;
                }
                else
                {
                    char close = state.Kind == LineKind.String ? '\'' : (state.Kind == LineKind.BracketId ? ']' : '"');
                    var kind = state.Kind == LineKind.String ? SqlTokenKind.String : SqlTokenKind.BracketId;
                    int s = i;
                    bool closed = false;
                    while (i < n)
                    {
                        if (line[i] == close)
                        {
                            if (i + 1 < n && line[i + 1] == close) { i += 2; continue; }   // ''/]]/"" 转义
                            i++;
                            closed = true;
                            break;
                        }
                        i++;
                    }
                    spans.Add(new ColorSpan { Start = s, Length = i - s, Kind = kind });
                    if (!closed) return spans;   // 未闭合跨行
                    state = LineState.None;
                }
            }

            // 常规态
            while (i < n)
            {
                char c = line[i];
                if (c == '-' && i + 1 < n && line[i + 1] == '-')
                {
                    spans.Add(new ColorSpan { Start = i, Length = n - i, Kind = SqlTokenKind.Comment });
                    return spans;   // 行注释止于行尾
                }
                if (c == '/' && i + 1 < n && line[i + 1] == '*')
                {
                    int s = i;
                    i += 2;
                    state = new LineState { Kind = LineKind.BlockComment, CommentDepth = 1 };
                    while (i < n && state.CommentDepth > 0)
                    {
                        if (line[i] == '/' && i + 1 < n && line[i + 1] == '*') { state.CommentDepth++; i += 2; }
                        else if (line[i] == '*' && i + 1 < n && line[i + 1] == '/') { state.CommentDepth--; i += 2; }
                        else i++;
                    }
                    spans.Add(new ColorSpan { Start = s, Length = i - s, Kind = SqlTokenKind.Comment });
                    lastWord = null;
                    afterSysDot = false;
                    if (state.CommentDepth > 0) return spans;   // 跨行延续
                    state = LineState.None;
                    continue;
                }
                if (c == '\'' || ((c == 'N' || c == 'n') && i + 1 < n && line[i + 1] == '\'' && IsWordBoundary(line, i)))
                {
                    int s = i;
                    if (c != '\'') i++;   // N 前缀并入字符串段（段起点=N）
                    state = new LineState { Kind = LineKind.String };
                    i++;
                    bool closed = false;
                    while (i < n)
                    {
                        if (line[i] == '\'')
                        {
                            if (i + 1 < n && line[i + 1] == '\'') { i += 2; continue; }
                            i++;
                            closed = true;
                            break;
                        }
                        i++;
                    }
                    spans.Add(new ColorSpan { Start = s, Length = i - s, Kind = SqlTokenKind.String });
                    lastWord = null;
                    afterSysDot = false;
                    if (!closed) return spans;
                    state = LineState.None;
                    continue;
                }
                if (c == '[' || c == '"')
                {
                    char close = c == '[' ? ']' : '"';
                    int s = i;
                    state = new LineState { Kind = c == '[' ? LineKind.BracketId : LineKind.DQuoteId };
                    i++;
                    bool closed = false;
                    while (i < n)
                    {
                        if (line[i] == close)
                        {
                            if (i + 1 < n && line[i + 1] == close) { i += 2; continue; }
                            i++;
                            closed = true;
                            break;
                        }
                        i++;
                    }
                    spans.Add(new ColorSpan { Start = s, Length = i - s, Kind = SqlTokenKind.BracketId });
                    lastWord = null;
                    afterSysDot = false;
                    if (!closed) return spans;
                    state = LineState.None;
                    continue;
                }
                if (char.IsLetter(c) || c == '_' || c == '@' || c == '#')
                {
                    int s = i;
                    while (i < n && (char.IsLetterOrDigit(line[i]) || line[i] == '_' || line[i] == '@' || line[i] == '#' || line[i] == '$')) i++;
                    string word = line.Substring(s, i - s);
                    spans.Add(new ColorSpan { Start = s, Length = i - s, Kind = ClassifyWord(word, line, i, lastWord, afterSysDot) });
                    lastWord = word.ToLowerInvariant();
                    afterSysDot = false;
                    continue;
                }
                if (char.IsDigit(c))
                {
                    int s = i;
                    while (i < n && (char.IsDigit(line[i]) || line[i] == '.' || char.ToLowerInvariant(line[i]) == 'e'
                        || ((line[i] == '+' || line[i] == '-') && i > s && char.ToLowerInvariant(line[i - 1]) == 'e'))) i++;
                    spans.Add(new ColorSpan { Start = s, Length = i - s, Kind = SqlTokenKind.Number });
                    lastWord = null;
                    afterSysDot = false;
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    int s = i;
                    while (i < n && char.IsWhiteSpace(line[i])) i++;
                    spans.Add(new ColorSpan { Start = s, Length = i - s, Kind = SqlTokenKind.Whitespace });
                    continue;   // 空白不重置 sys. 链状态（sys . tables 同样成链）
                }
                // 单字符运算符：点号且其前单词是系统架构 → 置链旗标（sys. 后的对象段着绿）
                afterSysDot = c == '.' && TSqlKeywords.IsSysSchema(lastWord);
                spans.Add(new ColorSpan { Start = i, Length = 1, Kind = SqlTokenKind.Op });
                i++;
            }
            state = LineState.None;
            return spans;
        }

        /// <summary>单词分层判定（SSMS 复刻，2026-11-04）：@@ 系统变量=系统函数品红、
        /// @ 局部变量=默认；sys./INFORMATION_SCHEMA. 点号后对象段与架构词本身=系统对象绿；
        /// sp_/xp_ 裸词=系统存储过程栗；函数集命中=品红，其中双身份词（Functions∩Set：
        /// LEFT/RIGHT/MIN/MAX/YEAR… 身兼子句关键字）行内后随 ( 才按函数、否则关键字蓝；
        /// 逻辑词 AND/OR/NOT…=运算符灰；纯类型词=Type（SSMS 不着色）；其余 Set 命中=
        /// 关键字蓝，不命中=标识符。</summary>
        private static SqlTokenKind ClassifyWord(string word, string line, int end, string lastWord, bool afterSysDot)
        {
            if (word[0] == '@')
                return word.Length > 1 && word[1] == '@' ? SqlTokenKind.SysFunc : SqlTokenKind.Ident;
            if (afterSysDot)
                return SqlTokenKind.SysObject;
            if (TSqlKeywords.IsSysSchema(word))
                return SqlTokenKind.SysObject;
            if (TSqlKeywords.IsSysProcWord(word))
                return SqlTokenKind.SysProc;
            if (TSqlKeywords.Functions.Contains(word))
            {
                if (TSqlKeywords.Set.Contains(word) && !NextNonSpaceIs(line, end, '('))
                    return SqlTokenKind.Keyword;
                return SqlTokenKind.SysFunc;
            }
            if (TSqlKeywords.LogicalOps.Contains(word))
                return SqlTokenKind.Op;
            if (TSqlKeywords.Types.Contains(word))
                return SqlTokenKind.Type;
            return TSqlKeywords.IsKeyword(word) ? SqlTokenKind.Keyword : SqlTokenKind.Ident;
        }

        /// <summary>行内前瞻：跳过空白后下一字符是否为期望字符（双身份函数词的左括号门）。</summary>
        private static bool NextNonSpaceIs(string line, int end, char expected)
        {
            for (int j = end; j < line.Length; j++)
            {
                if (char.IsWhiteSpace(line[j])) continue;
                return line[j] == expected;
            }
            return false;
        }

        /// <summary>N 前缀字符串判定：N 是词首（前一字符不是标识符字符）——防 "VERSION'" 里
        /// 的 N 被误当 N' 前缀（相邻判定，不跨行前瞻）。</summary>
        private static bool IsWordBoundary(string line, int i)
        {
            return i == 0 || !(char.IsLetterOrDigit(line[i - 1]) || line[i - 1] == '_');
        }
    }

    /// <summary>
    /// 全文档增量着色缓存（C2）：行 spans + 行尾状态缓存。ApplyText 按行复用——
    /// 前缀相等行零成本沿用；尾部"文本相等且行首状态相等"的行逐行复用（嵌套块注释下
    /// 删 `*/` 会让状态失配、脏区正确延伸——审核 R3#11）。文本版本号供渲染缓存作键。
    /// </summary>
    public sealed class ColorizerDocument
    {
        private List<string> _lines = new List<string>();
        private List<List<ColorSpan>> _spans = new List<List<ColorSpan>>();
        private List<LineState> _endStates = new List<LineState>();   // 每行行尾状态 = 下行行首状态

        /// <summary>文本版本（每次变更 +1；渲染缓存键）。</summary>
        public int Version { get; private set; }

        public int LineCount { get { return _lines.Count; } }
        public string GetLine(int i) { return _lines[i]; }
        public List<ColorSpan> GetSpans(int i) { return _spans[i]; }

        public void SetText(string text)
        {
            var newLines = SplitLines(text);
            var lines = new List<string>(newLines.Count);
            var spans = new List<List<ColorSpan>>(newLines.Count);
            var states = new List<LineState>(newLines.Count);
            var st = LineState.None;
            foreach (var line in newLines)
            {
                lines.Add(line);
                spans.Add(TSqlColorizer.TokenizeLine(line, ref st));
                states.Add(st);
            }
            _lines = lines; _spans = spans; _endStates = states;
            Version++;
        }

        /// <summary>增量更新（TextBox TextChanged 不带 diff——按行等价复用自算）。</summary>
        public void ApplyText(string newText)
        {
            var newLines = SplitLines(newText);
            var lines = new List<string>(newLines.Count);
            var spans = new List<List<ColorSpan>>(newLines.Count);
            var states = new List<LineState>(newLines.Count);
            var st = LineState.None;
            bool identical = newLines.Count == _lines.Count;
            for (int i = 0; i < newLines.Count; i++)
            {
                bool same = i < _lines.Count && string.Equals(_lines[i], newLines[i], StringComparison.Ordinal);
                bool stateEqual = i == 0 ? st.Kind == LineKind.None
                    : (i - 1 < _endStates.Count && st.Equals(_endStates[i - 1]));
                // 复用条件：行文本相等 且 进入该行的状态与缓存一致（整行输出确定性地相同）
                if (same && (i == 0 || stateEqual) && i < _spans.Count)
                {
                    lines.Add(_lines[i]);
                    spans.Add(_spans[i]);
                    states.Add(_endStates[i]);
                    st = _endStates[i];
                }
                else
                {
                    identical = false;
                    lines.Add(newLines[i]);
                    spans.Add(TSqlColorizer.TokenizeLine(newLines[i], ref st));
                    states.Add(st);
                }
            }
            if (identical && newLines.Count == _lines.Count) return;   // 无实际变化（防抖动）
            _lines = lines; _spans = spans; _endStates = states;
            Version++;
        }

        private static List<string> SplitLines(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) { list.Add(""); return list; }
            int s = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    int end = i;
                    if (end > s && text[end - 1] == '\r') end--;
                    list.Add(text.Substring(s, end - s));
                    s = i + 1;
                }
            }
            list.Add(text.Substring(s));
            return list;
        }
    }
}

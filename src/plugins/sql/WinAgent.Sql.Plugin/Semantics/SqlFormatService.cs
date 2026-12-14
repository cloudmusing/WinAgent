using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 格式化（2026-11-08 用户需求「添加代码格式化功能」）：ScriptDom 词法流上的轻量美化器。
    /// 只做排版不改语义——字符串/注释/标识符原样保留，关键字统一大写；子句（SELECT/FROM/
    /// WHERE/GROUP BY/ORDER BY/HAVING/JOIN/ON/SET/VALUES/UNION…）各占一行，SELECT/FROM/
    /// GROUP BY/ORDER BY/SET 逗号分行，WHERE/HAVING/ON 的 AND/OR 分行缩进，子查询括号
    /// 内换行、右括号回退，BEGIN/END、CASE/WHEN/END、CTE、GO 分批按层级缩进。
    /// 幂等（格式化结果再格式化不变）、语法有错也不抛（词法层照样排版，ParseErrors 供 UI 提示）。
    /// </summary>
    public static class SqlFormatService
    {
        public const int IndentSize = 4;

        public sealed class Result
        {
            public string Text;       // 排版结果（异常时=原文）
            public int ParseErrors;   // ScriptDom 解析错误数（&gt;0 仍返回排版结果）

            public bool Changed(string original)
            {
                return !string.Equals(Text ?? "", original ?? "", StringComparison.Ordinal);
            }
        }

        public static Result Format(string sql)
        {
            return Format(sql, null);
        }

        /// <summary>defaultNewLine：片段没有换行时用的换行符（面板格式化选区时传文档风格，
        /// 防 CRLF 文档被选区片段混进裸 LF）。</summary>
        public static Result Format(string sql, string defaultNewLine)
        {
            sql = sql ?? "";
            if (sql.Trim().Length == 0) return new Result { Text = sql };
            IList<TSqlParserToken> tokens;
            IList<ParseError> errors;
            try
            {
                tokens = new TSql160Parser(true).GetTokenStream(new StringReader(sql), out errors);
            }
            catch
            {
                return new Result { Text = sql, ParseErrors = 1 };
            }
            string nl = sql.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n"
                : sql.IndexOf('\n') >= 0 ? "\n"
                : string.IsNullOrEmpty(defaultNewLine) ? "\n" : defaultNewLine;
            string formatted;
            try { formatted = new Printer(nl).Print(tokens); }
            catch { return new Result { Text = sql, ParseErrors = errors == null ? 1 : errors.Count }; }
            return new Result { Text = formatted, ParseErrors = errors == null ? 0 : errors.Count };
        }

        private sealed class Frame
        {
            public bool IsSubquery;
            public int BaseIndent;    // 子查询左括号所在子句缩进（右括号回退到这里）
            public int Indent;        // 语句子句缩进
            public int ClauseIndent;  // 当前子句行缩进（ON 比语句缩进多一级）
            public string Stmt = "";  // select/insert/update/delete/merge/with/…
            public string Clause = ""; // select/from/where/on/set/values/with/…
            public int Plain;         // 本语句内未跨语句的普通括号深度
            public bool Between;
            public bool Union;
        }

        private sealed class CaseFrame
        {
            public int WhenIndent;
            public int EndIndent;
        }

        private sealed class Printer
        {
            private readonly string _nl;
            private readonly List<string> _lines = new List<string>();
            private readonly StringBuilder _line = new StringBuilder();
            private readonly List<Frame> _frames = new List<Frame>();
            private readonly Stack<int> _blockIndents = new Stack<int>();
            private readonly Stack<int> _blockClauseIndents = new Stack<int>();
            private readonly Stack<CaseFrame> _cases = new Stack<CaseFrame>();

            private int _indent;
            private int _needBreak = -1;
            private int _prevLine = -1;
            private string _prevText = "";
            private bool _prevIdentLike;
            private bool _lastUnary;
            private bool _beginSpecial;
            private TSqlParserToken _curTok;

            public Printer(string nl)
            {
                _nl = nl;
                _frames.Add(new Frame());
            }

            private Frame Cur { get { return _frames[_frames.Count - 1]; } }

            public string Print(IList<TSqlParserToken> tokens)
            {
                var sig = new List<TSqlParserToken>();
                foreach (var t in tokens)
                    if (t.TokenType != TSqlTokenType.WhiteSpace && t.TokenType != TSqlTokenType.EndOfFile)
                        sig.Add(t);
                for (int i = 0; i < sig.Count; i++)
                {
                    Process(sig, i);
                    _prevLine = sig[i].Line + CountNewlines(sig[i].Text);
                }
                FlushLine();
                while (_lines.Count > 0 && _lines[_lines.Count - 1].Length == 0) _lines.RemoveAt(_lines.Count - 1);
                return string.Join(_nl, _lines);
            }

            private void Process(List<TSqlParserToken> sig, int i)
            {
                var t = sig[i];
                _curTok = t;
                string text = t.Text ?? "";
                string up = text.ToUpperInvariant();

                if (_needBreak >= 0) { Break(_needBreak); _needBreak = -1; }

                if (t.TokenType == TSqlTokenType.SingleLineComment
                    || t.TokenType == TSqlTokenType.MultilineComment)
                {
                    Comment(t);
                    return;
                }
                if (t.TokenType == TSqlTokenType.Go)
                {
                    Go(t);
                    return;
                }
                if (text == ";")
                {
                    Emit(";", false, false);
                    _needBreak = Cur.Indent;
                    Cur.Stmt = ""; Cur.Clause = ""; Cur.Between = false; Cur.Union = false;
                    _cases.Clear();
                    return;
                }
                if (text == "(") { OpenParen(sig, i); return; }
                if (text == ")") { CloseParen(); return; }
                if (text == ",")
                {
                    Emit(",", false, false);
                    CommaBreak();
                    return;
                }

                if (Cur.Plain == 0 && IsWord(text) && TryKeyword(up, sig, i)) return;

                EmitDefault(t);
            }

            // ── 子句/语句关键字 ──

            private bool TryKeyword(string up, List<TSqlParserToken> sig, int i)
            {
                var f = Cur;
                switch (up)
                {
                    case "SELECT":
                        Break(f.Indent);
                        Emit("SELECT", false, false);
                        f.Stmt = "select"; f.Clause = "select"; f.ClauseIndent = f.Indent;
                        f.Between = false; f.Union = false;
                        return true;

                    case "FROM":
                        if (f.Stmt == "delete" && f.Clause == "delete") Emit("FROM", true, false);
                        else { Break(f.Indent); Emit("FROM", false, false); }
                        f.Clause = "from"; f.ClauseIndent = f.Indent; f.Between = false;
                        return true;

                    case "WHERE":
                        Break(f.Indent); Emit("WHERE", false, false);
                        f.Clause = "where"; f.ClauseIndent = f.Indent; f.Between = false;
                        return true;

                    case "HAVING":
                        Break(f.Indent); Emit("HAVING", false, false);
                        f.Clause = "having"; f.ClauseIndent = f.Indent; f.Between = false;
                        return true;

                    case "GROUP":
                    case "ORDER":
                        Break(f.Indent); Emit(up, false, false);
                        f.Clause = up == "GROUP" ? "group" : "order";
                        f.ClauseIndent = f.Indent; f.Between = false;
                        return true;

                    case "UNION":
                    case "EXCEPT":
                    case "INTERSECT":
                        Break(f.Indent); Emit(up, false, false);
                        f.Clause = "union"; f.ClauseIndent = f.Indent;
                        f.Between = false; f.Union = true;
                        return true;

                    case "JOIN":
                        if (IsJoinQualifier(_prevText)) Emit("JOIN", true, false);
                        else { Break(f.Indent); Emit("JOIN", false, false); }
                        f.Clause = "join"; f.ClauseIndent = f.Indent; f.Between = false;
                        return true;

                    case "INNER":
                    case "LEFT":
                    case "RIGHT":
                    case "FULL":
                    case "CROSS":
                        if (IsJoinContext(f))
                        {
                            Break(f.Indent); Emit(up, false, false);
                            f.Clause = "from"; f.ClauseIndent = f.Indent;
                            return true;
                        }
                        return false;

                    case "OUTER":
                        Emit("OUTER", true, false);
                        return true;

                    case "APPLY":
                        if (_prevText == "OUTER" || _prevText == "CROSS") Emit("APPLY", true, false);
                        else { Break(f.Indent); Emit("APPLY", false, false); }
                        f.Clause = "join"; f.ClauseIndent = f.Indent;
                        return true;

                    case "ON":
                        if (f.Clause == "from" || f.Clause == "join" || f.Stmt == "merge")
                        {
                            Break(f.Indent + IndentSize);
                            Emit("ON", false, false);
                            f.Clause = "on"; f.ClauseIndent = f.Indent + IndentSize; f.Between = false;
                            return true;
                        }
                        return false;

                    case "AND":
                    case "OR":
                        if (f.Between)
                        {
                            f.Between = false;
                            Emit(up, true, false);
                            return true;
                        }
                        if ((f.Clause == "where" || f.Clause == "having" || f.Clause == "on")
                            && _cases.Count == 0)
                        {
                            Break(f.ClauseIndent + IndentSize);
                            Emit(up, false, false);
                        }
                        else Emit(up, true, false);
                        return true;

                    case "BETWEEN":
                        f.Between = true;
                        Emit("BETWEEN", true, false);
                        return true;

                    case "CASE":
                        _cases.Push(new CaseFrame
                        {
                            WhenIndent = f.ClauseIndent + IndentSize * 2,
                            EndIndent = f.ClauseIndent + IndentSize,
                        });
                        Emit("CASE", true, false);
                        return true;

                    case "WHEN":
                        if (_cases.Count > 0)
                        {
                            Break(_cases.Peek().WhenIndent);
                            Emit("WHEN", false, false);
                        }
                        else
                        {
                            Break(f.Indent);
                            Emit("WHEN", false, false);
                            f.Clause = "when"; f.ClauseIndent = f.Indent;
                        }
                        return true;

                    case "THEN":
                        Emit("THEN", true, false);
                        return true;

                    case "ELSE":
                        if (_cases.Count > 0)
                        {
                            Break(_cases.Peek().WhenIndent);
                            Emit("ELSE", false, false);
                        }
                        else
                        {
                            Break(f.Indent);
                            Emit("ELSE", false, false);
                        }
                        return true;

                    case "END":
                        if (_cases.Count > 0)
                        {
                            int indent = _cases.Pop().EndIndent;
                            Break(indent);
                            Emit("END", false, false);
                        }
                        else
                        {
                            if (_blockIndents.Count > 0)
                            {
                                f.Indent = _blockIndents.Pop();
                                f.ClauseIndent = _blockClauseIndents.Pop();
                            }
                            Break(f.Indent);
                            Emit("END", false, false);
                            f.Clause = ""; f.Between = false;
                        }
                        return true;

                    case "BEGIN":
                        return Begin(sig, i);

                    case "IF":
                    case "WHILE":
                    case "PRINT":
                    case "RETURN":
                    case "BREAK":
                    case "CONTINUE":
                    case "GOTO":
                    case "WAITFOR":
                    case "THROW":
                    case "RAISERROR":
                    case "DECLARE":
                    case "EXEC":
                    case "EXECUTE":
                    case "USE":
                    case "CREATE":
                    case "ALTER":
                    case "DROP":
                    case "TRUNCATE":
                    case "GRANT":
                    case "REVOKE":
                    case "DENY":
                    case "COMMIT":
                    case "ROLLBACK":
                    case "SAVE":
                        Break(f.Indent); Emit(up, false, false);
                        f.Stmt = up.ToLowerInvariant(); f.Clause = f.Stmt;
                        f.ClauseIndent = f.Indent; f.Between = false;
                        return true;

                    case "INSERT":
                    case "UPDATE":
                    case "DELETE":
                    case "MERGE":
                        if (f.Stmt == "merge" && up != "MERGE")
                        {
                            Break(f.Indent + IndentSize);
                            Emit(up, false, false);
                            f.Clause = up.ToLowerInvariant();
                            f.ClauseIndent = f.Indent + IndentSize;
                            f.Between = false;
                            return true;
                        }
                        Break(f.Indent); Emit(up, false, false);
                        f.Stmt = up.ToLowerInvariant(); f.Clause = f.Stmt;
                        f.ClauseIndent = f.Indent; f.Between = false; f.Union = false;
                        return true;

                    case "INTO":
                        if ((f.Stmt == "insert" || f.Stmt == "merge")
                            && (f.Clause == "insert" || f.Clause == "merge"))
                        {
                            Emit("INTO", true, false);
                            f.Clause = "into";
                            f.ClauseIndent = f.Indent;
                        }
                        else if (f.Stmt == "select")
                        {
                            Break(f.Indent); Emit("INTO", false, false);
                            f.Clause = "into"; f.ClauseIndent = f.Indent;
                        }
                        else Emit("INTO", true, false);
                        return true;

                    case "VALUES":
                        Break(f.ClauseIndent); Emit("VALUES", false, false);
                        f.Clause = "values"; f.Between = false;
                        return true;

                    case "SET":
                        if (f.Stmt == "merge" && (f.Clause == "update" || f.Clause == "set"))
                        {
                            if (f.Clause == "update")
                            {
                                Emit("SET", true, false);
                                f.Clause = "set";
                            }
                            else
                            {
                                Break(f.ClauseIndent + IndentSize);
                                Emit("SET", false, false);
                            }
                            f.Between = false;
                            return true;
                        }
                        Break(f.Indent); Emit("SET", false, false);
                        if (f.Stmt != "update" && f.Stmt != "merge") f.Stmt = "set";
                        f.Clause = "set"; f.ClauseIndent = f.Indent; f.Between = false;
                        return true;

                    case "OUTPUT":
                        Break(f.Indent); Emit("OUTPUT", false, false);
                        f.Clause = "output"; f.ClauseIndent = f.Indent; f.Between = false;
                        return true;

                    case "OPTION":
                        Break(f.Indent); Emit("OPTION", false, false);
                        f.Clause = "option"; f.ClauseIndent = f.Indent;
                        return true;

                    case "FOR":
                        if (f.Stmt == "select")
                        {
                            Break(f.Indent); Emit("FOR", false, false);
                            f.Clause = "for"; f.ClauseIndent = f.Indent;
                            return true;
                        }
                        return false;

                    case "USING":
                        if (f.Stmt == "merge")
                        {
                            Break(f.Indent); Emit("USING", false, false);
                            f.Clause = "using"; f.ClauseIndent = f.Indent;
                            return true;
                        }
                        return false;

                    case "WITH":
                        {
                            int next = NextCodeIndex(sig, i);
                            if (next >= 0 && (sig[next].Text ?? "") == "(")
                            {
                                Emit("WITH", true, false);   // 表提示 WITH (NOLOCK)
                                return true;
                            }
                            Break(f.Indent); Emit("WITH", false, false);
                            f.Stmt = "with"; f.Clause = "with";
                            f.ClauseIndent = f.Indent; f.Between = false;
                            return true;
                        }

                    case "TRY":
                    case "CATCH":
                        if (_beginSpecial)
                        {
                            _beginSpecial = false;
                            Emit(up, true, false);
                            _needBreak = f.Indent;
                            return true;
                        }
                        if (_prevText == "END") { Emit(up, true, false); return true; }
                        return false;

                    default:
                        return false;
                }
            }

            private bool Begin(List<TSqlParserToken> sig, int i)
            {
                var f = Cur;
                string next = NextWord(sig, i);
                bool tran = next == "TRAN" || next == "TRANSACTION" || next == "DISTRIBUTED"
                    || next == "DIALOG" || next == "CONVERSATION";
                Break(f.Indent);
                Emit("BEGIN", false, false);
                if (tran) return true;

                _blockIndents.Push(f.Indent);
                _blockClauseIndents.Push(f.ClauseIndent);
                f.Indent += IndentSize;
                f.ClauseIndent = f.Indent;
                f.Clause = "";
                f.Stmt = "";
                if (next == "TRY" || next == "CATCH") _beginSpecial = true;
                else _needBreak = f.Indent;
                return true;
            }

            private void Go(TSqlParserToken t)
            {
                Break(0, t);
                Emit("GO", false, false);
                _frames.Clear();
                _frames.Add(new Frame());
                _blockIndents.Clear();
                _blockClauseIndents.Clear();
                _cases.Clear();
                _beginSpecial = false;
                _needBreak = 0;
            }

            // ── 括号/逗号 ──

            private void OpenParen(List<TSqlParserToken> sig, int i)
            {
                int next = NextCodeIndex(sig, i);
                string nextUp = next >= 0 ? (sig[next].Text ?? "").ToUpperInvariant() : "";
                bool space = _line.Length > 0
                    && !(_prevIdentLike || TSqlKeywords.Functions.Contains(_prevText)
                         || _prevText == "PATH" || _prevText == "OPENJSON" || _prevText == "OPENXML")
                    && _prevText != "(" && _prevText != ".";
                if (Cur.Stmt == "insert" && Cur.Clause == "into" && Cur.Plain == 0) space = true;

                if (nextUp == "SELECT" || nextUp == "WITH")
                {
                    var outer = Cur;
                    Emit("(", space, false);
                    _frames.Add(new Frame
                    {
                        IsSubquery = true,
                        BaseIndent = outer.ClauseIndent,
                        Indent = outer.ClauseIndent + IndentSize,
                        ClauseIndent = outer.ClauseIndent + IndentSize,
                    });
                    _needBreak = Cur.Indent;
                    return;
                }
                Cur.Plain++;
                Emit("(", space, false);
            }

            private void CloseParen()
            {
                var f = Cur;
                if (f.IsSubquery && f.Plain == 0 && _frames.Count > 1)
                {
                    int back = f.BaseIndent;
                    _frames.RemoveAt(_frames.Count - 1);
                    Break(back);
                    Emit(")", false, true);
                    return;
                }
                if (f.Plain > 0) f.Plain--;
                Emit(")", false, true);
            }

            private void CommaBreak()
            {
                var f = Cur;
                if (f.Plain != 0) return;
                switch (f.Clause)
                {
                    case "select":
                    case "from":
                    case "group":
                    case "order":
                    case "set":
                    case "output":
                        _needBreak = f.ClauseIndent + IndentSize;
                        break;
                    case "with":
                    case "when":
                        _needBreak = f.ClauseIndent;
                        break;
                }
            }

            // ── 注释/普通 token ──

            private void Comment(TSqlParserToken t)
            {
                var f = Cur;
                string text = t.Text ?? "";
                bool inline = _line.Length > 0 && t.Line == _prevLine;
                int indent = f.Clause.Length == 0 ? f.Indent : f.ClauseIndent + IndentSize;
                var parts = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                int strip = CommonIndent(parts);
                if (!inline) Break(indent, t);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0 || !inline) Break(indent);
                    string part = parts[i].TrimEnd();
                    if (i > 0 && strip > 0 && part.Length >= strip) part = part.Substring(strip);
                    if (i == 0 && inline && _line.Length > 0) Emit(part, true, false);
                    else Emit(part, false, false);
                }
                _needBreak = indent;
            }

            private void EmitDefault(TSqlParserToken t)
            {
                string text = t.Text ?? "";
                bool identLike = t.TokenType == TSqlTokenType.Identifier
                    || t.TokenType == TSqlTokenType.QuotedIdentifier
                    || t.TokenType == TSqlTokenType.RightParenthesis;
                bool unary = (text == "+" || text == "-") && IsUnaryContext();
                string emit = identLike ? text : (IsWord(text) ? text.ToUpperInvariant() : text);
                Emit(emit, NeedSpace(text), identLike);
                if (text == "+" || text == "-") _lastUnary = unary;
            }

            private bool NeedSpace(string text)
            {
                if (_line.Length == 0) return false;
                if (text == "," || text == ";" || text == ")" || text == ".") return false;
                if (_prevText == "(" || _prevText == ".") return false;
                if (NoSpaceBetween(_prevText, text)) return false;
                if (_lastUnary) return false;
                return true;
            }

            private bool IsUnaryContext()
            {
                if (_line.Length == 0) return true;
                if (_prevText == "(" || _prevText == ",") return true;
                switch (_prevText)
                {
                    case "=": case "<": case ">": case "+": case "-": case "*": case "/":
                    case "%": case "&": case "|": case "^": case "~": case "!":
                        return true;
                }
                return TSqlKeywords.Set.Contains(_prevText);
            }

            // ── 输出缓冲 ──

            private void Emit(string text, bool space, bool identLike)
            {
                if (text.Length == 0) return;
                if (_line.Length == 0) _line.Append(' ', _indent);
                else if (space) _line.Append(' ');
                _line.Append(text);
                _prevText = text;
                _prevIdentLike = identLike;
                _lastUnary = false;
            }

            private void Break(int indent, TSqlParserToken tok = null)
            {
                bool hadContent = _line.Length > 0;
                FlushLine();
                tok = tok ?? _curTok;
                if (hadContent && tok != null && _prevLine >= 0 && tok.Line > _prevLine + 1
                    && _lines.Count > 0 && _lines[_lines.Count - 1].Length > 0)
                    _lines.Add("");
                _indent = indent;
            }

            private void FlushLine()
            {
                if (_line.Length == 0) return;
                _lines.Add(_line.ToString().TrimEnd());
                _line.Length = 0;
            }

            // ── 词法助手 ──

            private static int NextCodeIndex(List<TSqlParserToken> sig, int i)
            {
                for (int k = i + 1; k < sig.Count; k++)
                {
                    var tt = sig[k].TokenType;
                    if (tt != TSqlTokenType.SingleLineComment && tt != TSqlTokenType.MultilineComment)
                        return k;
                }
                return -1;
            }

            private static int CountNewlines(string text)
            {
                if (string.IsNullOrEmpty(text)) return 0;
                int n = 0;
                for (int i = 0; i < text.Length; i++) if (text[i] == '\n') n++;
                return n;
            }

            private static int CommonIndent(string[] parts)
            {
                int min = -1;
                for (int i = 1; i < parts.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(parts[i])) continue;
                    int n = 0;
                    while (n < parts[i].Length && parts[i][n] == ' ') n++;
                    if (min < 0 || n < min) min = n;
                }
                return min < 0 ? 0 : min;
            }

            private static string NextWord(List<TSqlParserToken> sig, int i)
            {
                int k = NextCodeIndex(sig, i);
                return k >= 0 ? (sig[k].Text ?? "").ToUpperInvariant() : "";
            }

            private static bool IsWord(string text)
            {
                if (string.IsNullOrEmpty(text)) return false;
                char c = text[0];
                if (!(char.IsLetter(c) || c == '_')) return false;
                for (int i = 1; i < text.Length; i++)
                {
                    c = text[i];
                    if (!(char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '#')) return false;
                }
                return true;
            }

            private static bool IsJoinQualifier(string text)
            {
                return text == "INNER" || text == "LEFT" || text == "RIGHT" || text == "FULL"
                    || text == "CROSS" || text == "OUTER";
            }

            private static bool IsJoinContext(Frame f)
            {
                return f.Clause == "from" || f.Clause == "join" || f.Clause == "into"
                    || f.Clause == "update" || f.Clause == "delete" || f.Clause == "merge";
            }

            private static bool NoSpaceBetween(string a, string b)
            {
                if ((a == "<" || a == ">" || a == "!") && b == "=") return true;
                if (a == "!" && (b == "<" || b == ">" || b == "=")) return true;
                if (a == "<" && b == ">") return true;
                if ((a == "<" && b == "<") || (a == ">" && b == ">")) return true;
                if ((a == "|" && b == "|") || (a == "&" && b == "&")) return true;
                if (a == "::" || b == "::") return true;
                return false;
            }
        }
    }
}

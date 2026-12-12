using System;
using System.Collections.Generic;
using System.Text;

namespace WinAgent.UI.Terminal
{
    /// <summary>单元格属性位（WideLead/WideTail 参与排版但不参与配色比较）。</summary>
    [Flags]
    public enum TermAttr : byte
    {
        None = 0,
        Bold = 1,
        Faint = 2,
        Italic = 4,
        Underline = 8,
        Strike = 16,
        Inverse = 32,
        WideLead = 64,
        WideTail = 128,
    }

    /// <summary>一个屏幕单元格：UTF-32 标量 + 前景/背景色 + 属性。</summary>
    public struct TermCell
    {
        public int Code;
        public int Fg;
        public int Bg;
        public TermAttr Attr;

        public static TermCell Blank
        {
            get { return new TermCell { Code = ' ', Fg = TermColor.Default, Bg = TermColor.Default, Attr = TermAttr.None }; }
        }

        public bool SameStyle(ref TermCell o)
        {
            return Fg == o.Fg && Bg == o.Bg
                && ((byte)(Attr & ~(TermAttr.WideLead | TermAttr.WideTail))
                    == (byte)(o.Attr & ~(TermAttr.WideLead | TermAttr.WideTail)));
        }

        public bool IsWideLead { get { return (Attr & TermAttr.WideLead) != 0; } }
        public bool IsWideTail { get { return (Attr & TermAttr.WideTail) != 0; } }
    }

    /// <summary>颜色编码工具：-1=默认 | 0..255=索引 | &gt;=0x01000000=RGB 打包。</summary>
    public static class TermColor
    {
        public const int Default = -1;
        private const int RgbFlag = 0x01000000;

        public static int Rgb(int r, int g, int b)
        {
            return RgbFlag | ((r & 0xFF) << 16) | ((g & 0xFF) << 8) | (b & 0xFF);
        }

        public static bool IsRgb(int c) { return c >= RgbFlag; }
        public static int R(int c) { return (c >> 16) & 0xFF; }
        public static int G(int c) { return (c >> 8) & 0xFF; }
        public static int B(int c) { return c & 0xFF; }
    }

    /// <summary>
    /// 终端屏幕模型 + VT 状态机解析器（增量、可跨分片）。
    /// 固定 cols×rows 单元格网格，支持滚动区、备用屏、SGR 颜色（16/256/真彩）、
    /// 光标移动/擦除/插删行、CJK 双宽、滚动回看。不含 UI 依赖，可单元测试。
    /// </summary>
    public sealed class VtScreen
    {
        public int Cols { get; private set; }
        public int Rows { get; private set; }

        private TermCell[] _grid;
        private TermCell[] _altGrid;
        private bool _altActive;
        private readonly List<TermCell[]> _scrollback = new List<TermCell[]>();
        private TermCell[] _blankRow;
        // 软换行标记（宽度自适应重排用）：_rowWrap[y]=true 表示主屏第 y 行内容因自动折行续到下一行；
        // _sbWrap 与 _scrollback 一一对应。Resize 时据此把物理行拼回逻辑行、按新宽重新折行。
        private bool[] _rowWrap;
        private readonly List<bool> _sbWrap = new List<bool>();

        /// <summary>最多保留的回看行数。</summary>
        public int ScrollbackLimit { get; set; } = 4000;

        private int _cx, _cy;
        private int _sx, _sy;
        private int _top, _bot;
        private bool _autoWrap = true;
        private bool _insertMode;
        private bool _wrapPending;
        private int _lastCode = ' ';

        private TermAttr _attr;
        private int _fg = TermColor.Default;
        private int _bg = TermColor.Default;

        public bool CursorVisible { get; private set; } = true;
        public bool BracketedPaste { get; private set; }
        public bool ApplicationCursorKeys { get; private set; }
        public bool IsAltScreen { get { return _altActive; } }
        public string Title { get; private set; } = "";
        public event Action TitleChanged;

        /// <summary>回看行超出上限被丢弃（参数=丢弃行数）：绝对行坐标随之整体左移，选区需要跟着修正。</summary>
        public event Action<int> ScrollbackTrimmed;

        /// <summary>重排（Resize/Reset）后绝对行坐标整体失效：选区必须清空。</summary>
        public event Action LayoutReset;

        /// <summary>需要回写给 shell 的响应（DSR/DA 等）。</summary>
        public event Action<string> Response;

        private enum St { Ground, Esc, Csi, Osc, OscEsc, Dcs, DcsEsc, Charset }
        private St _st = St.Ground;
        private readonly StringBuilder _pb = new StringBuilder();
        private readonly StringBuilder _ib = new StringBuilder();
        private readonly StringBuilder _ob = new StringBuilder();
        private char _priv;

        public VtScreen(int cols, int rows)
        {
            Cols = Math.Max(1, cols);
            Rows = Math.Max(1, rows);
            _grid = new TermCell[Cols * Rows];
            _altGrid = new TermCell[Cols * Rows];
            _blankRow = new TermCell[Cols];
            _rowWrap = new bool[Rows];
            _top = 0; _bot = Rows - 1;
            ClearAll();
        }

        // ── 渲染层读取 ──
        public int ScrollbackCount { get { return _scrollback.Count; } }
        public int TotalLines { get { return _scrollback.Count + Rows; } }
        public int CursorX { get { return _cx; } }
        public int CursorY { get { return _cy; } }
        public int MaxViewOffset { get { return _scrollback.Count; } }
        /// <summary>0=贴底（实时）；正值=向上回看行数。</summary>
        public int ViewOffset { get; set; }
        public bool IsAtBottom { get { return ViewOffset <= 0; } }

        public void ScrollToBottom() { ViewOffset = 0; }

        public void ScrollBy(int lines)
        {
            int v = ViewOffset + lines;
            if (v < 0) v = 0;
            if (v > MaxViewOffset) v = MaxViewOffset;
            ViewOffset = v;
        }

        /// <summary>取视口第 viewRow 行（0=视口顶）。</summary>
        public ArraySegment<TermCell> GetViewLine(int viewRow)
        {
            return GetLineByAbs(_scrollback.Count - ViewOffset + viewRow);
        }

        /// <summary>按绝对行号取行（0=滚动回看最旧一行）。</summary>
        public ArraySegment<TermCell> GetLineByAbs(int abs)
        {
            if (abs < 0 || abs >= TotalLines) return new ArraySegment<TermCell>(_blankRow, 0, Cols);
            if (abs < _scrollback.Count)
            {
                var l = _scrollback[abs];
                return new ArraySegment<TermCell>(l, 0, Math.Min(l.Length, Cols));
            }
            int r = abs - _scrollback.Count;
            return new ArraySegment<TermCell>(Active, r * Cols, Cols);
        }

        /// <summary>光标在视口中的行号（滚出或备用屏返回 -1）。</summary>
        public int CursorViewRow
        {
            get
            {
                if (_altActive) return -1;
                int v = _cy + ViewOffset;
                return (v >= 0 && v < Rows) ? v : -1;
            }
        }

        public TermCell CellAtView(int viewRow, int col)
        {
            var seg = GetViewLine(viewRow);
            if (col < 0 || col >= seg.Count) return TermCell.Blank;
            return seg.Array[seg.Offset + col];
        }

        public int AbsRowOfView(int viewRow) { return _scrollback.Count - ViewOffset + viewRow; }

        /// <summary>该绝对行是否因自动折行续到下一行（复制时据此决定是否插入换行）。</summary>
        public bool IsWrappedRow(int abs)
        {
            if (abs < 0) return false;
            if (abs < _scrollback.Count) return abs < _sbWrap.Count && _sbWrap[abs];
            int r = abs - _scrollback.Count;
            return _rowWrap != null && r >= 0 && r < _rowWrap.Length && _rowWrap[r];
        }

        /// <summary>末 N 行快照（v4 §4.4 term_read：逐物理行，行尾去空白；纯逻辑可测）。</summary>
        public string[] TailLines(int n)
        {
            if (n <= 0) return new string[0];
            var total = TotalLines;
            var start = Math.Max(0, total - n);
            var list = new List<string>();
            for (int r = start; r < total; r++)
                list.Add(GetText(r, 0, r, Math.Max(0, Cols - 1)) ?? "");
            return list.ToArray();
        }

        /// <summary>提取选区文本（按绝对行/列，行尾去空白）。</summary>
        public string GetText(int startAbsRow, int startCol, int endAbsRow, int endCol)
        {
            if (startAbsRow > endAbsRow || (startAbsRow == endAbsRow && startCol > endCol))
            {
                int t = startAbsRow; startAbsRow = endAbsRow; endAbsRow = t;
                int t2 = startCol; startCol = endCol; endCol = t2;
            }
            var sb = new StringBuilder();
            for (int r = startAbsRow; r <= endAbsRow; r++)
            {
                if (r < 0 || r >= TotalLines) continue;
                var seg = GetLineByAbs(r);
                int c0 = r == startAbsRow ? startCol : 0;
                int c1 = r == endAbsRow ? endCol - 1 : Cols - 1;
                if (c0 < 0) c0 = 0;
                if (c1 > Cols - 1) c1 = Cols - 1;
                var line = new StringBuilder();
                for (int c = c0; c <= c1 && c < seg.Count; c++)
                {
                    var cell = seg.Array[seg.Offset + c];
                    if (cell.IsWideTail) continue;
                    if (cell.Code == 0) line.Append(' ');
                    else if (cell.Code < 0x10000) line.Append((char)cell.Code);
                    else line.Append(char.ConvertFromUtf32(cell.Code));
                }
                // 软换行（自动折行续行）不断句、也不裁尾空白——否则复制的长命令/长路径会被凭空拆行。
                string text = line.ToString();
                if (!IsWrappedRow(r)) text = text.TrimEnd();
                sb.Append(text);
                if (r < endAbsRow && !IsWrappedRow(r)) sb.Append("\r\n");
            }
            return sb.ToString();
        }

        // ── 网格维护 ──
        private void ClearAll()
        {
            for (int i = 0; i < _grid.Length; i++) _grid[i] = TermCell.Blank;
            for (int i = 0; i < _altGrid.Length; i++) _altGrid[i] = TermCell.Blank;
            if (_rowWrap != null) for (int i = 0; i < _rowWrap.Length; i++) _rowWrap[i] = false;
            _cx = 0; _cy = 0; _wrapPending = false;
            _attr = TermAttr.None;
            _fg = TermColor.Default; _bg = TermColor.Default;
            _top = 0; _bot = Rows - 1;
        }

        private TermCell[] Active { get { return _altActive ? _altGrid : _grid; } }

        public void Reset()
        {
            _altActive = false;
            _clearWalkSnap = null;
            ClearAll();
            _scrollback.Clear();
            _sbWrap.Clear();
            ViewOffset = 0;
            CursorVisible = true;
            BracketedPaste = false;
            ApplicationCursorKeys = false;
            { var lr = LayoutReset; if (lr != null) lr(); }
            _insertMode = false;
        }

        /// <summary>
        /// 改变网格尺寸（宽度自适应）。主屏与回看内容按软换行标记“重排（reflow）”：
        /// 把被自动折行断开的物理行拼回逻辑行，再按新列宽重新折行；硬回车断开的行保持独立。
        /// 备用屏（vim/less 等）不重排（全屏程序收到 resize 后自行重绘）。
        /// 说明：ConPTY/conhost 只会在“变窄”时重绘可见视口，且**不会**重发回看，故宽度自适应
        /// 必须由本模型自己完成（否则拖宽后旧输出仍留旧断点）。
        /// </summary>
        public void Resize(int cols, int rows)
        {
            cols = Math.Max(1, cols);
            rows = Math.Max(1, rows);
            if (cols == Cols && rows == Rows) return;
            _clearWalkSnap = null;   // 重排期间快照作废

            int oldCols = Cols;
            int oldRows = Rows;

            // 备用屏：不重排，直接裁剪/补齐
            var freshAlt = new TermCell[cols * rows];
            for (int i = 0; i < freshAlt.Length; i++) freshAlt[i] = TermCell.Blank;
            {
                int copyC = Math.Min(cols, oldCols);
                int copyR = Math.Min(rows, oldRows);
                for (int y = 0; y < copyR; y++)
                    for (int x = 0; x < copyC; x++)
                        freshAlt[y * cols + x] = _altGrid[y * oldCols + x];
            }
            _altGrid = freshAlt;

            // 拼接 回看 + 主屏 成连续行列表（回看在前）
            int sbCount = _scrollback.Count;
            int total = sbCount + oldRows;
            var lines = new List<TermCell[]>(total);
            var wraps = new List<bool>(total);
            for (int i = 0; i < sbCount; i++)
            {
                lines.Add(_scrollback[i]);
                wraps.Add(i < _sbWrap.Count && _sbWrap[i]);
            }
            for (int y = 0; y < oldRows; y++)
            {
                var row = new TermCell[oldCols];
                Array.Copy(_grid, y * oldCols, row, 0, oldCols);
                lines.Add(row);
                wraps.Add(_rowWrap != null && y < _rowWrap.Length && _rowWrap[y]);
            }

            int cursorAbs = sbCount + _cy;
            int cursorCol = _cx;

            var outLines = new List<TermCell[]>(total);
            var outWraps = new List<bool>(total);
            int newCursorAbs = -1, newCursorCol = 0;

            int ci = 0;
            while (ci < total)
            {
                int end = ci;
                while (end < total - 1 && wraps[end]) end++;
                int logicalStartOut = outLines.Count;

                // 逻辑行 = 物理行 ci..end 拼接（末行去尾随空白填充）
                var cells = new List<TermCell>();
                for (int k = ci; k <= end; k++)
                {
                    var ln = lines[k];
                    int len = ln.Length;
                    if (k == end) while (len > 0 && IsBlankCell(ln[len - 1])) len--;
                    for (int x = 0; x < len; x++) cells.Add(ln[x]);
                }

                if (cells.Count == 0)
                {
                    outLines.Add(new TermCell[cols]);
                    outWraps.Add(false);
                }
                else if (end == ci && cells.Count > cols)
                {
                    // 硬行（由回车换行结束、未被自动折行拆开的行）比新宽度还长：典型来源是表格输出
                    // （ls / Get-ChildItem 的一条记录）。若像软换行那样拆成多行，表格最后一列会被
                    // 切成几段碎行、整张表散掉（用户实测否决：“只是挤压最后一列的输出结果”）。
                    // 此类行按经典终端语义裁掉右端：一条记录仍占一行，列对齐不被破坏。
                    var clipped = new TermCell[cols];
                    for (int x = 0; x < cols; x++) clipped[x] = cells[x];
                    outLines.Add(clipped);
                    outWraps.Add(false);
                }
                else
                {
                    int pos = 0;
                    while (pos < cells.Count)
                    {
                        int take = Math.Min(cols, cells.Count - pos);
                        // 不要把双宽字的“前导”留在行尾（其尾会掉到下一行）
                        // 注：只有软换行（end > ci）才走这里的拆分；超宽的硬行在上面的分支被裁断。
                        if (take < cells.Count - pos && cells[pos + take - 1].IsWideLead) take--;
                        if (take < 1) take = 1;
                        var row = new TermCell[cols];
                        for (int x = 0; x < cols; x++) row[x] = TermCell.Blank;
                        for (int x = 0; x < take; x++) row[x] = cells[pos + x];
                        outLines.Add(row);
                        outWraps.Add(pos + take < cells.Count);
                        pos += take;
                    }
                }

                // 光标落在本逻辑行 → 记录其在重排后行列表中的位置
                if (cursorAbs >= ci && cursorAbs <= end)
                {
                    int off = (cursorAbs - ci) * oldCols + cursorCol;
                    if (off > cells.Count) off = cells.Count;
                    if (off < 0) off = 0;
                    newCursorAbs = logicalStartOut + off / cols;
                    newCursorCol = off % cols;
                    // 硬行被裁断时 off 可能超过可用列宽，光标夹回行内
                    if (newCursorCol > cols - 1) newCursorCol = cols - 1;
                }

                ci = end + 1;
            }

            Cols = cols; Rows = rows;
            _blankRow = new TermCell[cols];

            // 回看 = 行列表前段；主屏 = 后段（见下面的上滚量规则）
            int newTotal = outLines.Count;
            // 2026-10-20 修「上部空行」：高度变化时 conhost **不会**把内容上滚——它只是把视口裁短/拉长，
            // 内容仍贴顶（实测 pty 70 行 → 39 行后，conhost 重绘的内容还在第 0 行）。
            // 旧实现无条件 newSb = total - rows：面板一变矮就把整屏内容推进回看、屏上全空，
            // 而 conhost 认为那些行还在屏上，只发增量重绘 → 模型与 conhost 永久失步，
            // 现象就是「上部整片空行、输出挤在底部」。正确规则：
            //   ① 内容不足一屏 → 不上滚（贴顶）；② 内容真超一屏 → 只上滚超出部分；
            //   ③ 光标会掉出视口 → 上滚到光标刚好可见。
            int lastContent = newTotal - 1;
            while (lastContent >= 0 && IsBlankRow(outLines[lastContent])) lastContent--;
            int contentOverflow = Math.Max(0, (lastContent + 1) - rows);
            int needVisible = newCursorAbs >= 0 ? Math.Max(0, newCursorAbs - (rows - 1)) : 0;
            int newSb = Math.Max(contentOverflow, needVisible);
            int maxSb = Math.Max(0, newTotal - rows);
            if (newSb > maxSb) newSb = maxSb;
            int present = Math.Min(rows, newTotal - newSb);

            _scrollback.Clear();
            _sbWrap.Clear();
            for (int i = 0; i < newSb; i++)
            {
                _scrollback.Add(outLines[i]);
                _sbWrap.Add(outWraps[i]);
            }

            _grid = new TermCell[cols * rows];
            for (int i = 0; i < _grid.Length; i++) _grid[i] = TermCell.Blank;
            _rowWrap = new bool[rows];
            for (int y = 0; y < present; y++)
            {
                Array.Copy(outLines[newSb + y], 0, _grid, y * cols, cols);
                _rowWrap[y] = outWraps[newSb + y];
            }

            _top = 0; _bot = Rows - 1;
            if (newCursorAbs >= 0)
            {
                _cy = Math.Max(0, Math.Min(rows - 1, newCursorAbs - newSb));
                _cx = Math.Max(0, Math.Min(cols - 1, newCursorCol));
            }
            else
            {
                if (_cy > rows - 1) _cy = rows - 1;
                if (_cx > cols - 1) _cx = cols - 1;
            }
            if (_sx >= Cols) _sx = Cols - 1;
            if (_sy >= Rows) _sy = Rows - 1;
            _wrapPending = false;
            if (ViewOffset > MaxViewOffset) ViewOffset = MaxViewOffset;
            // 重排后绝对行坐标全都换了位置：通知渲染层丢弃选区（否则高亮/复制会落到别的行上）。
            var lr = LayoutReset;
            if (lr != null) lr();
        }

        /// <summary>整行是否全空白（Resize 时判断"内容实际占了几行"，空行不该算进上滚量）。</summary>
        private static bool IsBlankRow(TermCell[] line)
        {
            if (line == null) return true;
            for (int i = 0; i < line.Length; i++) if (!IsBlankCell(line[i])) return false;
            return true;
        }

        private static bool IsBlankCell(TermCell c)
        {
            return (c.Code == ' ' || c.Code == 0) && !c.IsWideLead && !c.IsWideTail;
        }

        // ── 单元格读写 ──
        private void SetCellRaw(TermCell[] buf, int row, int col, int code, TermAttr extra, bool eraseFill = false)        {
            buf[row * Cols + col] = new TermCell
            {
                Code = code,
                Fg = _fg,
                Bg = eraseFill ? SanitizeEraseBg(_bg) : _bg,
                Attr = (_attr & ~(TermAttr.WideLead | TermAttr.WideTail)) | extra,
            };
        }

        /// <summary>亮色模式擦除底色净化（2026-10-21 用户：git lg 后滚轮回看，上方黑色区域）：
        /// 应用按「黑底终端」假设设了 0 号黑/近黑 RGB 底再整屏擦除（BCE 语义）——暗色下
        /// 0 号黑 ≈ 默认底不可见，亮色下就是黑带。亮色模式下此类擦除填充底映射回默认底。
        /// 只作用于擦除填充（EL/ED/滚屏补行），应用显式写的文字单元不受影响。</summary>
        public bool LightErase { get; set; }

        private int SanitizeEraseBg(int bg)
        {
            if (!LightErase) return bg;
            if (bg == 0) return TermColor.Default;
            if (TermColor.IsRgb(bg))
            {
                int r = TermColor.R(bg), g = TermColor.G(bg), b = TermColor.B(bg);
                if (r == g && g == b && r <= 0x20) return TermColor.Default;
            }
            return bg;
        }

        // ── 整屏走查擦除快照（2026-10-21 用户：滚轮回看应看到「PS …> git lg」等之前内容）──
        // conhost 在 less 崩溃退出等场景发 ESC[H + 逐行 ESC[K+LF 把整屏原地擦掉——屏上的
        // 命令行/提示符被销毁、从未进回看，滚上去只见空白。H 归位时快照屏面；若随后走查
        // 擦满近整屏且期间无文本（=整屏被清），把快照按回看规则入史（空行照折叠），滚回
        // 即见"之前的东西"。vim/htop 等重绘（归位后立即写文本、擦除不满屏）不满足条件，
        // 快照直接丢弃，不污染回看。
        private TermCell[][] _clearWalkSnap;
        private int _clearWalkErased;
        internal int DbgSnapBegin, DbgSnapCommit, DbgSnapDiscard, DbgSnapErasedMax;   // 探针诊断（--termgitprobe）

        private void BeginClearWalkSnapshot()
        {
            DbgSnapBegin++;
            _clearWalkSnap = new TermCell[Rows][];
            for (int y = 0; y < Rows; y++)
            {
                var row = new TermCell[Cols];
                Array.Copy(_grid, y * Cols, row, 0, Cols);
                _clearWalkSnap[y] = row;
            }
            _clearWalkErased = 0;
        }

        /// <summary>走查结束的裁决：擦满近整屏（≥Rows-2）=整屏被清，快照入史；否则丢弃。</summary>
        private void SettleClearWalkSnapshot()
        {
            if (_clearWalkSnap == null) return;
            if (_clearWalkErased > DbgSnapErasedMax) DbgSnapErasedMax = _clearWalkErased;
            if (_clearWalkErased >= Rows - 2) { DbgSnapCommit++; CommitClearWalkSnapshot(); }
            else { DbgSnapDiscard++; _clearWalkSnap = null; }
        }

        internal bool DbgSnapPending { get { return _clearWalkSnap != null; } }
        internal int DbgErasedNow { get { return _clearWalkErased; } }

        private void CommitClearWalkSnapshot()
        {
            var snap = _clearWalkSnap;
            _clearWalkSnap = null;
            if (snap == null) return;
            int trimmed = 0;
            for (int y = 0; y < snap.Length; y++)
            {
                var line = snap[y];
                if (!IsBlankRow(line) || _scrollback.Count == 0 || !IsBlankRow(_scrollback[_scrollback.Count - 1]))
                {
                    _scrollback.Add(line);
                    _sbWrap.Add(false);
                }
            }
            while (_scrollback.Count > ScrollbackLimit) { _scrollback.RemoveAt(0); if (_sbWrap.Count > 0) _sbWrap.RemoveAt(0); trimmed++; }
            if (trimmed > 0) { var e2 = ScrollbackTrimmed; if (e2 != null) e2(trimmed); }
        }

        private void PutCell(int row, int col, int code, TermAttr extra)
        {
            SetCellRaw(Active, row, col, code, extra);
        }

        private void EraseCellAt(int row, int col)
        {
            var buf = Active;
            int i = row * Cols + col;
            var c = buf[i];
            if (c.IsWideLead && col + 1 < Cols) SetCellRaw(buf, row, col + 1, ' ', TermAttr.None);
            else if (c.IsWideTail && col - 1 >= 0) SetCellRaw(buf, row, col - 1, ' ', TermAttr.None);
            SetCellRaw(buf, row, col, ' ', TermAttr.None);
        }

        private void FillRow(int row, int code, TermAttr extra)
        {
            if (!_altActive && _rowWrap != null && row >= 0 && row < _rowWrap.Length) _rowWrap[row] = false;
            int bgE = SanitizeEraseBg(_bg);   // 擦除填充底色净化（FillRow 全部调用方均为 EL/ED/滚屏补行）
            for (int x = 0; x < Cols; x++)
                Active[row * Cols + x] = new TermCell
                {
                    Code = code,
                    Fg = _fg,
                    Bg = bgE,
                    Attr = (_attr & ~(TermAttr.WideLead | TermAttr.WideTail)) | extra,
                };
        }

        private void ClampCursor()
        {
            if (_cx < 0) _cx = 0;
            if (_cx > Cols - 1) _cx = Cols - 1;
            if (_cy < 0) _cy = 0;
            if (_cy > Rows - 1) _cy = Rows - 1;
        }

        // ── 字符宽度 ──
        public static int CharWidth(int cp)
        {
            if (cp == 0) return 0;
            if (cp < 32 || (cp >= 0x7f && cp < 0xa0)) return 0;
            if (cp >= 0x0300 && cp <= 0x036f) return 0;
            if (cp >= 0x1ab0 && cp <= 0x1aff) return 0;
            if (cp >= 0x20d0 && cp <= 0x20ff) return 0;
            if (cp >= 0xfe20 && cp <= 0xfe2f) return 0;
            if (cp >= 0x1100 && cp <= 0x115f) return 2;
            if (cp == 0x2329 || cp == 0x232a) return 2;
            if (cp >= 0x2e80 && cp <= 0x303e) return 2;
            if (cp >= 0x3041 && cp <= 0x33ff) return 2;
            if (cp >= 0x3400 && cp <= 0x4dbf) return 2;
            if (cp >= 0x4e00 && cp <= 0x9fff) return 2;
            if (cp >= 0xa000 && cp <= 0xa4cf) return 2;
            if (cp >= 0xac00 && cp <= 0xd7a3) return 2;
            if (cp >= 0xf900 && cp <= 0xfaff) return 2;
            if (cp >= 0xfe30 && cp <= 0xfe6f) return 2;
            if (cp >= 0xff00 && cp <= 0xff60) return 2;
            if (cp >= 0xffe0 && cp <= 0xffe6) return 2;
            if (cp >= 0x1f300 && cp <= 0x1faff) return 2;
            if (cp >= 0x20000 && cp <= 0x3fffd) return 2;
            return 1;
        }

        // 自动折行产生的换行：把即将离开的物理行标记为“续到下一行”。
        private void WrapLineFeed()
        {
            if (!_altActive && _rowWrap != null) _rowWrap[_cy] = true;
            LineFeed();
            if (!_altActive && _rowWrap != null) _rowWrap[_cy] = false;
        }

        // 硬换行（回车/ESC D/ESC E 等）：该物理行是独立行，清除续行标记。
        private void HardLineFeed()
        {
            if (!_altActive && _rowWrap != null) _rowWrap[_cy] = false;
            LineFeed();
            if (!_altActive && _rowWrap != null) _rowWrap[_cy] = false;
        }

        private void PutCode(int cp)
        {
            int w = CharWidth(cp);
            if (w == 0) return;
            if (_clearWalkSnap != null) SettleClearWalkSnapshot();   // 走查期间来了文本：满屏=提交快照，不满=丢弃

            if (_wrapPending && _autoWrap)
            {
                _cx = 0;
                WrapLineFeed();
            }
            _wrapPending = false;

            if (w == 2 && _cx >= Cols - 1)
            {
                if (Cols < 2) return;
                if (_autoWrap) { _cx = 0; WrapLineFeed(); }
                else return;
            }

            if (_insertMode && w == 1) InsertChars(1);

            int row = _cy;
            EraseCellAt(row, _cx);
            if (w == 2) EraseCellAt(row, _cx + 1);

            PutCell(row, _cx, cp, w == 2 ? TermAttr.WideLead : TermAttr.None);
            if (w == 2) PutCell(row, _cx + 1, 0, TermAttr.WideTail);

            _lastCode = cp;
            _cx += w;
            if (_cx >= Cols) { _cx = Cols - 1; _wrapPending = true; }
        }

        // ── 滚动 ──
        private void ScrollUp(int n)
        {
            if (n < 1) n = 1;
            int height = _bot - _top + 1;
            if (n > height) n = height;
            var buf = Active;
            for (int k = 0; k < n; k++)
            {
                if (!_altActive && _top == 0)
                {
                    if (_clearWalkSnap != null) SettleClearWalkSnapshot();   // 走查后首个滚推：先入史快照再垫空行（顺序=快照在上）
                    var line = new TermCell[Cols];
                    Array.Copy(buf, _top * Cols, line, 0, Cols);
                    // 回看空行折叠（2026-10-21 用户：滚动后应显示之前的内容，而不是一堵空白墙）：
                    // less 崩溃退出等场景 conhost 整屏重擦除，几十行全空行被推过视口垫进回看，
                    // 滚轮回看只见空白。规则：全空行仅在回看末尾不是空行时才入史——连续空行
                    // 压成一行（应用输出的单行间隔保留）。
                    if (!IsBlankRow(line) || _scrollback.Count == 0 || !IsBlankRow(_scrollback[_scrollback.Count - 1]))
                    {
                        _scrollback.Add(line);
                        _sbWrap.Add(_rowWrap != null ? _rowWrap[_top] : false);
                    }
                    int trimmed = 0;
                    while (_scrollback.Count > ScrollbackLimit) { _scrollback.RemoveAt(0); if (_sbWrap.Count > 0) _sbWrap.RemoveAt(0); trimmed++; }
                    if (trimmed > 0) { var e2 = ScrollbackTrimmed; if (e2 != null) e2(trimmed); }
                    if (ViewOffset > 0) ViewOffset = Math.Min(ViewOffset + 1, MaxViewOffset);
                }
                for (int y = _top; y < _bot; y++)
                {
                    Array.Copy(buf, (y + 1) * Cols, buf, y * Cols, Cols);
                    if (!_altActive && _rowWrap != null) _rowWrap[y] = _rowWrap[y + 1];
                }
                FillRow(_bot, ' ', TermAttr.None);
            }
        }

        private void ScrollDown(int n)
        {
            if (n < 1) n = 1;
            int height = _bot - _top + 1;
            if (n > height) n = height;
            var buf = Active;
            for (int k = 0; k < n; k++)
            {
                for (int y = _bot; y > _top; y--)
                {
                    Array.Copy(buf, (y - 1) * Cols, buf, y * Cols, Cols);
                    if (!_altActive && _rowWrap != null) _rowWrap[y] = _rowWrap[y - 1];
                }
                FillRow(_top, ' ', TermAttr.None);
            }
        }

        private void LineFeed()
        {
            if (_cy == _bot) ScrollUp(1);
            else if (_cy < Rows - 1) _cy++;
        }

        private void ReverseIndex()
        {
            if (_cy == _top) ScrollDown(1);
            else if (_cy > 0) _cy--;
        }

        private void InsertChars(int n)
        {
            if (n < 1) return;
            var buf = Active;
            int row = _cy;
            int move = Cols - _cx - n;
            if (move > 0) Array.Copy(buf, row * Cols + _cx, buf, row * Cols + _cx + n, move);
            for (int x = 0; x < n && _cx + x < Cols; x++) SetCellRaw(buf, row, _cx + x, ' ', TermAttr.None);
        }

        private void DeleteChars(int n)
        {
            if (n < 1) return;
            var buf = Active;
            int row = _cy;
            if (_cx + n < Cols) Array.Copy(buf, row * Cols + _cx + n, buf, row * Cols + _cx, Cols - _cx - n);
            for (int x = Cols - n; x < Cols; x++) if (x >= 0) SetCellRaw(buf, row, x, ' ', TermAttr.None);
        }

        private void EraseChars(int n)
        {
            var buf = Active;
            for (int x = 0; x < n && _cx + x < Cols; x++) SetCellRaw(buf, _cy, _cx + x, ' ', TermAttr.None);
        }

        private void InsertLines(int n)
        {
            if (_cy < _top || _cy > _bot) return;
            if (n < 1) n = 1;
            var buf = Active;
            for (int k = 0; k < n; k++)
            {
                for (int y = _bot; y > _cy; y--)
                {
                    Array.Copy(buf, (y - 1) * Cols, buf, y * Cols, Cols);
                    if (!_altActive && _rowWrap != null) _rowWrap[y] = _rowWrap[y - 1];
                }
                FillRow(_cy, ' ', TermAttr.None);
            }
        }

        private void DeleteLines(int n)
        {
            if (_cy < _top || _cy > _bot) return;
            if (n < 1) n = 1;
            var buf = Active;
            for (int k = 0; k < n; k++)
            {
                for (int y = _cy; y < _bot; y++)
                {
                    Array.Copy(buf, (y + 1) * Cols, buf, y * Cols, Cols);
                    if (!_altActive && _rowWrap != null) _rowWrap[y] = _rowWrap[y + 1];
                }
                FillRow(_bot, ' ', TermAttr.None);
            }
        }

        private void EraseInDisplay(int mode)
        {
            // 走查挂起中遇 ED：满屏走查=提交快照保内容（与文本到达同裁决），不满屏=丢弃
            if (_clearWalkSnap != null) SettleClearWalkSnapshot();
            switch (mode)
            {
                case 0:
                    EraseInLine(0);
                    for (int y = _cy + 1; y < Rows; y++) FillRow(y, ' ', TermAttr.None);
                    break;
                case 1:
                    EraseInLine(1);
                    for (int y = 0; y < _cy; y++) FillRow(y, ' ', TermAttr.None);
                    break;
                case 2:
                    if (!_altActive) PushCurrentScreenToScrollback();   // 清屏前屏面入史（2026-10-21 用户裁定：应显示多屏）
                    for (int y = 0; y < Rows; y++) FillRow(y, ' ', TermAttr.None);
                    break;
                case 3:
                    // 2026-10-21 用户裁定（"应该显示多屏"）：不再清空回看——conhost 分页器收尾/
                    // 清屏链会发 3J 把全部历史抹成只剩一屏。屏面清空交给 2J/走查；历史一律保留。
                    ViewOffset = 0;
                    break;
            }
        }

        /// <summary>清屏（2J）前把当前主屏内容存入回看（空行照折叠）。与整屏走查快照同一策略：
        /// 清屏不应销毁历史（用户 2026-10-21 裁定「应显示多屏」）；备用屏应用自管屏面不入史。</summary>
        private void PushCurrentScreenToScrollback()
        {
            int trimmed = 0;
            for (int y = 0; y < Rows; y++)
            {
                var line = new TermCell[Cols];
                Array.Copy(_grid, y * Cols, line, 0, Cols);
                if (!IsBlankRow(line) || _scrollback.Count == 0 || !IsBlankRow(_scrollback[_scrollback.Count - 1]))
                {
                    _scrollback.Add(line);
                    _sbWrap.Add(_rowWrap != null ? _rowWrap[y] : false);
                }
            }
            while (_scrollback.Count > ScrollbackLimit) { _scrollback.RemoveAt(0); if (_sbWrap.Count > 0) _sbWrap.RemoveAt(0); trimmed++; }
            if (trimmed > 0) { var e2 = ScrollbackTrimmed; if (e2 != null) e2(trimmed); }
        }

        /// <summary>
        /// 直接追加回看行（Win7 回退控制台专用：一轮 burst 输出中滚出视口、从未在宿主屏面
        /// 显示过的历史行由代理从控制台缓冲区补回）。空行折叠/裁剪/选区位移与 ScrollUp 同规则。
        /// </summary>
        public void AppendScrollbackLines(IList<TermCell[]> lines)
        {
            if (lines == null || lines.Count == 0) return;
            int trimmed = 0, added = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                var src = lines[i];
                var line = new TermCell[Cols];
                int n = src != null ? Math.Min(Cols, src.Length) : 0;
                if (n > 0) Array.Copy(src, 0, line, 0, n);
                for (int x = n; x < Cols; x++) line[x] = TermCell.Blank;
                if (!IsBlankRow(line) || _scrollback.Count == 0 || !IsBlankRow(_scrollback[_scrollback.Count - 1]))
                {
                    _scrollback.Add(line);
                    _sbWrap.Add(false);
                    added++;
                }
            }
            while (_scrollback.Count > ScrollbackLimit) { _scrollback.RemoveAt(0); if (_sbWrap.Count > 0) _sbWrap.RemoveAt(0); trimmed++; }
            if (ViewOffset > 0 && added > 0) ViewOffset = Math.Min(ViewOffset + added, MaxViewOffset);
            if (trimmed > 0) { var e2 = ScrollbackTrimmed; if (e2 != null) e2(trimmed); }
        }

        private void EraseInLine(int mode)
        {
            var buf = Active;
            _clearWalkErased++;
            if (mode == 2)
            {
                FillRow(_cy, ' ', TermAttr.None);
                return;
            }
            if (mode == 0)
                for (int x = _cx; x < Cols; x++) SetCellRaw(buf, _cy, x, ' ', TermAttr.None, eraseFill: true);
            else if (mode == 1)
                for (int x = 0; x <= _cx && x < Cols; x++) SetCellRaw(buf, _cy, x, ' ', TermAttr.None, eraseFill: true);
        }

        // ── 解析 ──
        public void Process(string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];

                switch (_st)
                {
                    case St.Ground:
                        if (c == '\x1b') { _st = St.Esc; i++; }
                        else if (c < ' ') { Control(c); i++; }
                        else
                        {
                            int cp = c;
                            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                            {
                                cp = char.ConvertToUtf32(c, s[i + 1]);
                                i++;
                            }
                            PutCode(cp);
                            i++;
                        }
                        break;

                    case St.Esc:
                        _st = St.Ground;
                        switch (c)
                        {
                            case '[': _st = St.Csi; _pb.Clear(); _ib.Clear(); _priv = '\0'; break;
                            case ']': _st = St.Osc; _ob.Clear(); break;
                            case 'P': _st = St.Dcs; break;
                            case '(': case ')': case '*': case '+': case '-': _st = St.Charset; break;
                            case '7': _sx = _cx; _sy = _cy; break;
                            case '8': _cx = _sx; _cy = _sy; ClampCursor(); _wrapPending = false; break;
                            case 'D': HardLineFeed(); break;
                            case 'E': _cx = 0; HardLineFeed(); break;
                            case 'M': ReverseIndex(); break;
                            case 'c': Reset(); break;
                            default: break;
                        }
                        i++;
                        break;

                    case St.Charset:
                        _st = St.Ground;
                        i++;
                        break;

                    case St.Csi:
                        if ((c >= '0' && c <= '9') || c == ';' || c == ':') { _pb.Append(c); i++; }
                        else if (c >= ' ' && c <= '/') { _ib.Append(c); i++; }
                        else if (c == '?' || c == '>' || c == '<' || c == '=')
                        {
                            if (_pb.Length == 0 && _ib.Length == 0) _priv = c; else _pb.Append(c);
                            i++;
                        }
                        else if (c >= '@' && c <= '~')
                        {
                            DispatchCsi(c);
                            _st = St.Ground;
                            i++;
                        }
                        else { _st = St.Ground; i++; }
                        break;

                    case St.Osc:
                        if (c == '\x07') { FinishOsc(); _st = St.Ground; i++; }
                        else if (c == '\x1b') { _st = St.OscEsc; i++; }
                        else { _ob.Append(c); i++; }
                        break;

                    case St.OscEsc:
                        if (c == '\\') { FinishOsc(); _st = St.Ground; }
                        else { _ob.Append('\x1b'); _ob.Append(c); _st = St.Osc; }
                        i++;
                        break;

                    case St.Dcs:
                        if (c == '\x1b') _st = St.DcsEsc;
                        else if (c == '\x07') _st = St.Ground;
                        i++;
                        break;

                    case St.DcsEsc:
                        _st = (c == '\\') ? St.Ground : St.Dcs;
                        i++;
                        break;
                }
            }
        }

        private void Control(char c)
        {
            switch (c)
            {
                case '\x07': break;
                case '\x08': if (_cx > 0) _cx--; _wrapPending = false; break;
                case '\x09': NextTab(); break;
                case '\x0a': case '\x0b': case '\x0c': HardLineFeed(); break;
                case '\x0d': _cx = 0; _wrapPending = false; break;
                default: break;
            }
        }

        private void NextTab()
        {
            _cx = ((_cx / 8) + 1) * 8;
            if (_cx > Cols - 1) _cx = Cols - 1;
            _wrapPending = false;
        }

        private void FinishOsc()
        {
            var s = _ob.ToString();
            int sc = s.IndexOf(';');
            if (sc > 0)
            {
                var code = s.Substring(0, sc);
                if (code == "0" || code == "1" || code == "2")
                {
                    Title = s.Substring(sc + 1);
                    var h = TitleChanged;
                    if (h != null) h();
                }
            }
            _ob.Clear();
        }

        private int Param(int idx, int dflt)
        {
            if (_pb.Length == 0) return dflt;
            int cur = 0, n = 0;
            for (int i = 0; i <= _pb.Length; i++)
            {
                if (i == _pb.Length || _pb[i] == ';' || _pb[i] == ':')
                {
                    if (n == idx) return cur == 0 ? dflt : cur;
                    n++;
                    cur = 0;
                }
                else if (_pb[i] >= '0' && _pb[i] <= '9')
                {
                    cur = cur * 10 + (_pb[i] - '0');
                }
            }
            return dflt;
        }

        private int ParamCount()
        {
            if (_pb.Length == 0) return 0;
            int n = 1;
            for (int i = 0; i < _pb.Length; i++) if (_pb[i] == ';' || _pb[i] == ':') n++;
            return n;
        }

        private void DispatchCsi(char final)
        {
            if (_priv == '?')
            {
                if (final == 'h') { SetPrivateMode(true); return; }
                if (final == 'l') { SetPrivateMode(false); return; }
            }

            switch (final)
            {
                case 'A': _cy -= Param(0, 1); ClampCursor(); _wrapPending = false; break;
                case 'B': _cy += Param(0, 1); ClampCursor(); _wrapPending = false; break;
                case 'C': _cx += Param(0, 1); ClampCursor(); _wrapPending = false; break;
                case 'D': _cx -= Param(0, 1); ClampCursor(); _wrapPending = false; break;
                case 'E': _cy += Param(0, 1); _cx = 0; ClampCursor(); _wrapPending = false; break;
                case 'F': _cy -= Param(0, 1); _cx = 0; ClampCursor(); _wrapPending = false; break;
                case 'G': case '`': _cx = Param(0, 1) - 1; ClampCursor(); _wrapPending = false; break;
                case 'd': _cy = Param(0, 1) - 1; ClampCursor(); _wrapPending = false; break;
                case 'H': case 'f':
                    _cy = Param(0, 1) - 1; _cx = Param(1, 1) - 1;
                    ClampCursor(); _wrapPending = false;
                    // 走查挂起中再归位 = 同一场走查的收尾重归位（conhost 实测 [K..[H 后跳行写
                    // 文本），不重置快照/计数；否则计数被清零、文本到达时误判丢弃。
                    if (_cy == 0 && !_altActive && _clearWalkSnap == null) BeginClearWalkSnapshot();
                    break;
                case 'a': _cx += Param(0, 1); ClampCursor(); break;
                case 'e': _cy += Param(0, 1); ClampCursor(); break;
                case 'I':
                    for (int k = 0; k < Param(0, 1); k++) NextTab();
                    break;
                case 'Z':
                    for (int k = 0; k < Param(0, 1); k++) _cx = (Math.Max(0, _cx - 1) / 8) * 8;
                    ClampCursor();
                    break;
                case 'J': EraseInDisplay(Param(0, 0)); break;
                case 'K': EraseInLine(Param(0, 0)); break;
                case 'L': InsertLines(Param(0, 1)); break;
                case 'M': DeleteLines(Param(0, 1)); break;
                case 'P': DeleteChars(Param(0, 1)); break;
                case '@': InsertChars(Param(0, 1)); break;
                case 'X': EraseChars(Param(0, 1)); break;
                case 'S': ScrollUp(Param(0, 1)); break;
                case 'T': ScrollDown(Param(0, 1)); break;
                case 'b':
                    for (int k = 0; k < Param(0, 1); k++) PutCode(_lastCode);
                    break;
                case 'm': ApplySgr(); break;
                case 'r':
                    _top = Param(0, 1) - 1;
                    _bot = Param(1, Rows) - 1;
                    if (_top < 0) _top = 0;
                    if (_bot > Rows - 1) _bot = Rows - 1;
                    if (_top >= _bot) { _top = 0; _bot = Rows - 1; }
                    _cx = 0; _cy = _top; _wrapPending = false;
                    break;
                case 's': _sx = _cx; _sy = _cy; break;
                case 'u': _cx = _sx; _cy = _sy; ClampCursor(); _wrapPending = false; break;
                case 'n':
                    if (Param(0, 0) == 6) Respond("\x1b[" + (_cy + 1) + ";" + (_cx + 1) + "R");
                    else if (Param(0, 0) == 5) Respond("\x1b[0n");
                    break;
                case 'c':
                    Respond("\x1b[?1;2c");
                    break;
                default: break;
            }
        }

        private void Respond(string s)
        {
            var h = Response;
            if (h != null) h(s);
        }

        private void SetPrivateMode(bool on)
        {
            int n = ParamCount();
            if (n == 0) return;
            for (int k = 0; k < n; k++)
            {
                int m = Param(k, 0);
                switch (m)
                {
                    case 1: ApplicationCursorKeys = on; break;
                    case 7: _autoWrap = on; break;
                    case 25: CursorVisible = on; break;
                    case 1048:
                        if (on) { _sx = _cx; _sy = _cy; }
                        else { _cx = _sx; _cy = _sy; ClampCursor(); }
                        break;
                    case 47: case 1047: case 1049:
                        _clearWalkSnap = null;   // 备用屏切换：快照作废（alt 应用自管屏面）
                        if (on)
                        {
                            if (m == 1049) { _sx = _cx; _sy = _cy; }
                            _altActive = true;
                            for (int j = 0; j < _altGrid.Length; j++) _altGrid[j] = TermCell.Blank;
                            _top = 0; _bot = Rows - 1;
                            _cx = 0; _cy = 0; _wrapPending = false;
                        }
                        else
                        {
                            _altActive = false;
                            if (m == 1049) { _cx = _sx; _cy = _sy; ClampCursor(); }
                            _top = 0; _bot = Rows - 1;
                            _wrapPending = false;
                        }
                        break;
                    case 2004: BracketedPaste = on; break;
                    default: break;
                }
            }
        }

        private void ApplySgr()
        {
            if (ParamCount() == 0)
            {
                _attr = TermAttr.None; _fg = TermColor.Default; _bg = TermColor.Default;
                return;
            }
            int n = ParamCount();
            for (int k = 0; k < n; k++)
            {
                int v = Param(k, 0);
                switch (v)
                {
                    case 0: _attr = TermAttr.None; _fg = TermColor.Default; _bg = TermColor.Default; break;
                    case 1: _attr |= TermAttr.Bold; break;
                    case 2: _attr |= TermAttr.Faint; break;
                    case 3: _attr |= TermAttr.Italic; break;
                    case 4: _attr |= TermAttr.Underline; break;
                    case 7: _attr |= TermAttr.Inverse; break;
                    case 9: _attr |= TermAttr.Strike; break;
                    case 21: case 22: _attr &= ~(TermAttr.Bold | TermAttr.Faint); break;
                    case 23: _attr &= ~TermAttr.Italic; break;
                    case 24: _attr &= ~TermAttr.Underline; break;
                    case 27: _attr &= ~TermAttr.Inverse; break;
                    case 29: _attr &= ~TermAttr.Strike; break;
                    case 39: _fg = TermColor.Default; break;
                    case 49: _bg = TermColor.Default; break;
                    case 38: k = ExtColor(k, true); break;
                    case 48: k = ExtColor(k, false); break;
                    default:
                        if (v >= 30 && v <= 37) _fg = v - 30;
                        else if (v >= 40 && v <= 47) _bg = v - 40;
                        else if (v >= 90 && v <= 97) _fg = v - 90 + 8;
                        else if (v >= 100 && v <= 107) _bg = v - 100 + 8;
                        break;
                }
            }
        }

        private int ExtColor(int k, bool fg)
        {
            int mode = Param(k + 1, 0);
            if (mode == 5)
            {
                int idx = Param(k + 2, 0);
                if (idx < 0) idx = 0;
                if (idx > 255) idx = 255;
                if (fg) _fg = idx; else _bg = idx;
                return k + 2;
            }
            if (mode == 2)
            {
                int r = Param(k + 2, 0), g = Param(k + 3, 0), b = Param(k + 4, 0);
                int c = TermColor.Rgb(r, g, b);
                if (fg) _fg = c; else _bg = c;
                return k + 4;
            }
            return k + 1;
        }
    }
}

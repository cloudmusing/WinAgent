using System;
using System.Collections.Generic;
using System.Text;

namespace WinAgent.UI.Terminal
{
    /// <summary>控制台屏幕缓冲单元格（CHAR_INFO 的托管形态；Ch 为 UTF-16 码元）。</summary>
    public struct ConsoleCell
    {
        public ushort Ch;
        public ushort Attr;
    }

    /// <summary>控制台属性位（wingdi/wincon 的 COMMON_LVB_*）。</summary>
    public static class ConsoleAttr
    {
        public const ushort LeadingByte = 0x0100;    // 双宽字符前导格
        public const ushort TrailingByte = 0x0200;   // 双宽字符尾格
        public const ushort GridHorizontal = 0x0400;
        public const ushort GridLVertical = 0x0800;
        public const ushort GridRVertical = 0x1000;
        public const ushort ReverseVideo = 0x4000;
        public const ushort Underscore = 0x8000;

        public const ushort WidthMask = LeadingByte | TrailingByte;
        public const ushort DecorMask = ReverseVideo | Underscore;

        /// <summary>控制台 16 色序号 → ANSI 颜色序号（控制台 1=蓝 2=绿 4=红，ANSI 1=红 4=蓝）。</summary>
        private static readonly int[] AnsiIndex = { 0, 4, 2, 6, 1, 5, 3, 7 };

        /// <summary>
        /// 控制台属性 → TermCell 前景/背景。与首帧默认属性（0x07 灰字黑底）相同的分量映射为
        /// 「主题默认色」（TermColor.Default），这样普通输出跟随宿主明暗主题；其余显式给 0..15 索引。
        /// </summary>
        public static void ToTermColors(ushort attr, ushort baseAttr, out int fg, out int bg, out TermAttr extra)
        {
            int f = attr & 0x0F, b = (attr >> 4) & 0x0F;
            int bf = baseAttr & 0x0F, bb = (baseAttr >> 4) & 0x0F;
            // 控制台色序（1=蓝 4=红）≠ xterm 色板序号（1=红 4=蓝），回看行必须同口径换算
            fg = f == bf ? TermColor.Default : MapIndex(f);
            bg = b == bb ? TermColor.Default : MapIndex(b);
            extra = TermAttr.None;
            if ((attr & ReverseVideo) != 0) extra |= TermAttr.Inverse;
            if ((attr & Underscore) != 0) extra |= TermAttr.Underline;
        }

        private static int MapIndex(int consoleIndex)
        {
            return AnsiIndex[consoleIndex & 7] + (consoleIndex >= 8 ? 8 : 0);
        }

        /// <summary>SGR 片段（含复位；fg/bg 与 baseAttr 分量相同则用默认色）。</summary>
        internal static void AppendSgr(StringBuilder sb, ushort attr, ushort baseAttr)
        {
            int f = attr & 0x0F, b = (attr >> 4) & 0x0F;
            int bf = baseAttr & 0x0F, bb = (baseAttr >> 4) & 0x0F;
            sb.Append("\x1b[0");
            if (f != bf)
            {
                int a = AnsiIndex[f & 7];
                sb.Append(';').Append(f >= 8 ? 90 + a : 30 + a);
            }
            if (b != bb)
            {
                int a = AnsiIndex[b & 7];
                sb.Append(';').Append(b >= 8 ? 100 + a : 40 + a);
            }
            if ((attr & ReverseVideo) != 0) sb.Append(";7");
            if ((attr & Underscore) != 0) sb.Append(";4");
            sb.Append('m');
        }

        public static bool IsTail(ushort attr) { return (attr & TrailingByte) != 0; }
        public static bool IsLead(ushort attr) { return (attr & LeadingByte) != 0; }

        /// <summary>该格是否值得绘制（空白且背景/装饰等于默认 = 不用画）。</summary>
        internal static bool IsSignificant(ConsoleCell c, ushort baseAttr)
        {
            char ch = (char)c.Ch;
            if (ch != '\0' && ch != ' ') return true;
            int b = (c.Attr >> 4) & 0x0F, bb = (baseAttr >> 4) & 0x0F;
            if (b != bb) return true;
            return ((c.Attr ^ baseAttr) & (ReverseVideo | Underscore)) != 0;
        }

        /// <summary>把一行控制台单元格转换为 VtScreen 行（宽字符补 WideTail，代理对合成标量）。</summary>
        public static TermCell[] ToTermRow(ConsoleCell[] row, int cols, ushort baseAttr)
        {
            var result = new TermCell[cols];
            for (int x = 0; x < cols; x++)
            {
                ushort ch = row != null && x < row.Length ? row[x].Ch : (ushort)0;
                ushort attr = row != null && x < row.Length ? row[x].Attr : (ushort)0;
                int fg, bg; TermAttr extra;
                ToTermColors(attr, baseAttr, out fg, out bg, out extra);

                if ((attr & TrailingByte) != 0)
                {
                    // 尾格：颜色取自身，字符由前导宽字符覆盖
                    bool hasLead = x > 0 && (result[x - 1].Attr & TermAttr.WideLead) != 0;
                    result[x] = new TermCell
                    {
                        Code = hasLead ? 0 : ' ',
                        Fg = fg,
                        Bg = bg,
                        Attr = hasLead ? ((extra & ~TermAttr.WideLead) | TermAttr.WideTail) : extra,
                    };
                    continue;
                }

                var cell = new TermCell { Code = ch == 0 ? ' ' : ch, Fg = fg, Bg = bg, Attr = extra };

                if (ch != 0 && char.IsHighSurrogate((char)ch) && x + 1 < cols
                    && x + 1 < row.Length && char.IsLowSurrogate((char)row[x + 1].Ch))
                {
                    cell.Code = char.ConvertToUtf32((char)ch, (char)row[x + 1].Ch);
                    cell.Attr |= TermAttr.WideLead;
                    result[x] = cell;
                    x++;
                    result[x] = new TermCell { Code = 0, Fg = fg, Bg = bg, Attr = (extra & ~TermAttr.WideLead) | TermAttr.WideTail };
                    continue;
                }

                if ((attr & LeadingByte) != 0 || VtScreen.CharWidth(cell.Code) == 2)
                {
                    cell.Attr |= TermAttr.WideLead;
                    result[x] = cell;
                    if (x + 1 < cols)
                    {
                        x++;
                        ushort tattr = row != null && x < row.Length ? row[x].Attr : (ushort)0;
                        int tfg, tbg; TermAttr textra;
                        ToTermColors(tattr, baseAttr, out tfg, out tbg, out textra);
                        result[x] = new TermCell { Code = 0, Fg = tfg, Bg = tbg, Attr = (textra & ~TermAttr.WideLead) | TermAttr.WideTail };
                    }
                    continue;
                }

                result[x] = cell;
            }
            return result;
        }
    }

    public enum ConsoleFrameReset
    {
        None = 0,
        /// <summary>尺寸变化：整屏重绘（不清屏、不动回看）。</summary>
        Resize = 1,
        /// <summary>窗口顶回跳/切缓冲（cls、备用屏）：旧屏入回看后整屏重绘。</summary>
        ScreenReset = 2,
    }

    /// <summary>代理发来的一帧控制台快照。</summary>
    public sealed class ConsoleFrame
    {
        public int Cols;
        public int Rows;
        public ConsoleCell[] Cells;

        /// <summary>窗口内光标（0 基）；-1 = 不在窗口内。</summary>
        public int CursorX;
        public int CursorY;
        public bool CursorVisible;

        /// <summary>窗口顶（控制台缓冲区绝对行）比上一帧前进了多少行；0 = 没前进。</summary>
        public int ScrollDelta;

        public ConsoleFrameReset Reset;

        /// <summary>首帧的控制台默认属性（锚定主题默认色）。</summary>
        public ushort DefaultAttr;

        /// <summary>滚出视口、从未在宿主显示过的历史行（每行 Cols 格；可为 null）。</summary>
        public List<ConsoleCell[]> ExtraHistory;

        public ConsoleCell CellAt(int row, int col) { return Cells[row * Cols + col]; }
    }

    public sealed class ConsoleRenderResult
    {
        public string Vt;
        public List<TermCell[]> History;
    }

    /// <summary>
    /// 控制台快照 → VT 流（喂给 VtScreen）。回退终端（Win7）核心：
    ///   · 两次轮询之间滚出窗口的行由代理从控制台缓冲区取回（ExtraHistory），直接追加进回看；
    ///   · 窗口顶没动但内容整体上移（缓冲区写满后 conhost 原地滚动）时，用上一帧顶行补历史；
    ///   · 其余情况按行差分重绘；整屏重绘绝不发 ESC[2J（VtScreen 的 2J 会把当前屏推进回看 →
    ///     重复历史），只有「窗口顶回跳（cls/备用屏）」才显式 2J 保历史。
    /// </summary>
    public sealed class ConsolePtyRenderer
    {
        private ConsoleFrame _prev;
        private ushort _baseAttr = 0x07;
        private bool _haveBase;

        public ConsoleRenderResult Render(ConsoleFrame frame, int hostRows)
        {
            if (frame == null || frame.Cells == null) return new ConsoleRenderResult { Vt = "" };
            if (hostRows < frame.Rows) hostRows = frame.Rows;

            var sb = new StringBuilder(frame.Rows * frame.Cols + 256);
            var res = new ConsoleRenderResult();
            bool first = _prev == null;

            if (!_haveBase)
            {
                _baseAttr = frame.DefaultAttr != 0 ? frame.DefaultAttr : (ushort)0x0007;
                _haveBase = true;
            }

            bool full = first || frame.Reset != ConsoleFrameReset.None;

            if (!first && frame.Reset == ConsoleFrameReset.ScreenReset && HasVisibleContent(_prev))
                sb.Append("\x1b[2J");   // 清屏前屏面入史（与 ConPTY 的 cls 语义一致）

            if (!first && frame.Reset == ConsoleFrameReset.None)
            {
                if (frame.ScrollDelta > 0)
                {
                    // 窗口顶前进了：滚出的那些行由代理补回（上一帧可能压根没看到它们）
                    res.History = ConvertRows(frame.ExtraHistory, frame.Cols);
                    full = true;
                }
                else
                {
                    int shift = DetectShift(_prev, frame);
                    if (shift > 0)
                    {
                        // 缓冲区顶满后 conhost 原地滚动：上一帧的顶行就是刚滚出的历史
                        res.History = new List<TermCell[]>(shift);
                        for (int y = 0; y < shift && y < _prev.Rows; y++)
                            res.History.Add(ConsoleAttr.ToTermRow(RowOf(_prev, y), _prev.Cols, _baseAttr));
                        full = true;
                    }
                }
            }
            else if (frame.ExtraHistory != null && frame.ExtraHistory.Count > 0)
            {
                res.History = ConvertRows(frame.ExtraHistory, frame.Cols);
            }

            for (int y = 0; y < frame.Rows; y++)
            {
                bool same = !full && y < _prev.Rows && RowEquals(_prev, y, frame, y);
                if (!same) PaintRow(sb, frame, y);
            }
            // 宿主格比控制台窗口高的部分（控制台窗口被系统钳制）：整屏重绘时擦掉旧内容
            if (full)
            {
                for (int y = frame.Rows; y < hostRows; y++)
                    sb.Append("\x1b[").Append(y + 1).Append(";1H\x1b[0m\x1b[K");
            }

            if (frame.CursorVisible && frame.CursorX >= 0 && frame.CursorX < frame.Cols
                && frame.CursorY >= 0 && frame.CursorY < frame.Rows)
            {
                sb.Append("\x1b[").Append(frame.CursorY + 1).Append(';').Append(frame.CursorX + 1).Append('H');
                sb.Append("\x1b[?25h");
            }
            else
            {
                sb.Append("\x1b[?25l");
            }

            _prev = frame;
            res.Vt = sb.ToString();
            return res;
        }

        private List<TermCell[]> ConvertRows(List<ConsoleCell[]> rows, int cols)
        {
            if (rows == null || rows.Count == 0) return null;
            var list = new List<TermCell[]>(rows.Count);
            foreach (var row in rows) list.Add(ConsoleAttr.ToTermRow(row, cols, _baseAttr));
            return list;
        }

        private static ConsoleCell[] RowOf(ConsoleFrame f, int row)
        {
            var cells = new ConsoleCell[f.Cols];
            Array.Copy(f.Cells, row * f.Cols, cells, 0, f.Cols);
            return cells;
        }

        private static bool HasVisibleContent(ConsoleFrame f)
        {
            for (int i = 0; i < f.Cells.Length; i++)
            {
                char ch = (char)f.Cells[i].Ch;
                if (ch != 0 && ch != ' ') return true;
            }
            return false;
        }

        /// <summary>行内容与属性完全一致（尾格只比颜色位，字符是宽字符复制品）。</summary>
        private static bool RowEquals(ConsoleFrame a, int ra, ConsoleFrame b, int rb)
        {
            int ao = ra * a.Cols, bo = rb * b.Cols;
            for (int x = 0; x < a.Cols; x++)
            {
                var ca = a.Cells[ao + x];
                var cb = b.Cells[bo + x];
                bool ta = ConsoleAttr.IsTail(ca.Attr), tb = ConsoleAttr.IsTail(cb.Attr);
                if (ta != tb) return false;
                if (!ta && ca.Ch != cb.Ch) return false;
                if ((ca.Attr & ~ConsoleAttr.WidthMask) != (cb.Attr & ~ConsoleAttr.WidthMask)) return false;
                if (!ta && (ca.Attr & ConsoleAttr.LeadingByte) != (cb.Attr & ConsoleAttr.LeadingByte)) return false;
            }
            return true;
        }

        /// <summary>内容平移检测兜底（缓冲区顶满后 conhost 改为整块上移，窗口顶不再前进）。</summary>
        internal static int DetectShift(ConsoleFrame prev, ConsoleFrame cur)
        {
            if (prev.Cols != cur.Cols || prev.Rows != cur.Rows) return 0;
            int rows = cur.Rows;
            for (int k = 1; k < rows; k++)
            {
                bool all = true;
                for (int y = 0; y + k < rows; y++)
                {
                    if (!RowEquals(prev, y + k, cur, y)) { all = false; break; }
                }
                if (!all) continue;
                bool newContent = false;
                for (int y = rows - k; y < rows; y++)
                {
                    if (!RowEquals(prev, y, cur, y)) { newContent = true; break; }
                }
                if (!newContent) continue;
                return k;
            }
            return 0;
        }

        private void PaintRow(StringBuilder sb, ConsoleFrame f, int row)
        {
            sb.Append("\x1b[").Append(row + 1).Append(";1H");
            int off = row * f.Cols;
            int last = f.Cols - 1;
            while (last >= 0 && !ConsoleAttr.IsSignificant(f.Cells[off + last], _baseAttr)) last--;
            if (last < 0)
            {
                sb.Append("\x1b[0m\x1b[K");
                return;
            }

            ushort curAttr = 0xFFFF;
            bool lastWasWide = false;
            int lastPainted = -1;
            for (int x = 0; x <= last; x++)
            {
                var c = f.Cells[off + x];
                if (ConsoleAttr.IsTail(c.Attr)) continue;   // 尾格由前导宽字符覆盖
                string text;
                bool wide = false;
                if (c.Ch != 0 && char.IsHighSurrogate((char)c.Ch) && x + 1 < f.Cols
                    && char.IsLowSurrogate((char)f.Cells[off + x + 1].Ch))
                {
                    text = new string(new[] { (char)c.Ch, (char)f.Cells[off + x + 1].Ch });
                    wide = true;
                    x++;
                }
                else
                {
                    int code = c.Ch == 0 ? ' ' : c.Ch;
                    text = code < 0x10000 ? ((char)code).ToString() : char.ConvertFromUtf32(code);
                    wide = ConsoleAttr.IsLead(c.Attr) || VtScreen.CharWidth(code) == 2;
                }
                if (c.Attr != curAttr) { ConsoleAttr.AppendSgr(sb, c.Attr, _baseAttr); curAttr = c.Attr; }
                sb.Append(text);
                lastWasWide = wide;
                lastPainted = x;
            }

            // 行尾按默认底色擦除（宽字符占满最后两格时不能再擦——光标正压在尾格上）
            bool tailAtEnd = lastWasWide && lastPainted >= f.Cols - 2;
            if (last < f.Cols - 1 && !tailAtEnd) sb.Append("\x1b[0m\x1b[K");
        }
    }
}

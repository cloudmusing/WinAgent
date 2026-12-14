using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text;
using System.Windows.Forms;

namespace WinAgent.UI.Terminal
{
    /// <summary>
    /// 终端渲染 + 键盘输入控件（WinForms 自绘，双缓冲单元格网格）。
    /// 选择 WinForms 子 HWND 而非 HwndHost/DirectX：宿主里聊天输入框已证明 WinForms 键盘 100% 可靠；
    /// 自绘则拿到光标/擦除/选区的完全控制，且双缓冲无闪烁。
    ///
    /// 选择/复制（2026-10-20 补齐）：
    ///   拖选 · 双击选词 · 三击选行 · Shift+点击扩选 · 拖到框外自动滚动 ·
    ///   Ctrl+C / Ctrl+Shift+C / Ctrl+Insert 复制 · Ctrl+Shift+A 全选 · Esc 清除 ·
    ///   右键菜单（复制/粘贴/全选/清除）。复制成功在右下角闪一条「已复制 N 字符」提示。
    /// 选区用绝对行坐标（跨滚动回看稳定），回看被裁剪/重排时自动修正或清空。
    /// </summary>
    public sealed class TerminalCanvas : Control
    {
        // 明暗主题双套（2026-10-21 用户：填充色应匹配显示模式；ApplyTheme 切换）。
        // 暗色=既有一套；亮色=浅底深字。选区半透明色明暗通用。
        private Color BgDefault = Color.FromArgb(0x0C, 0x0C, 0x0C);
        private Color FgDefault = Color.FromArgb(0xCC, 0xCC, 0xCC);
        private Color CursorColor = Color.FromArgb(0xD7, 0xE0, 0xF0);
        private readonly Color SelectionFill = Color.FromArgb(0x5A, 0x60, 0x90, 0xD0);

        // 滚动条三态药丸色（2026-10-21 对齐 WPF 侧 ZCode 式：idle 10% / hover 45% / drag 62%
        // 前景 tint，随主题底色亮度自适应黑白）。ApplyTheme 里按 BgDefault 亮度重算。
        private Color _sbIdle = Color.FromArgb(0x1A, 0xCC, 0xCC, 0xCC);
        private Color _sbHover = Color.FromArgb(0x73, 0xCC, 0xCC, 0xCC);
        private Color _sbDrag = Color.FromArgb(0x9E, 0xCC, 0xCC, 0xCC);
        private bool _sbHot;        // 悬停槽内（宽度/色档切换）
        private bool _sbDragging;   // 拖动滑块中
        private float _sbGrabY;     // 按下时指针在滑块内的纵向偏移
        private const float SbGutterW = 14f;   // 命中槽宽（WPF 侧 gutter 16 同口径的抓握热区）
        private const float SbWIdle = 6f;      // idle 药丸宽
        private const float SbWHot = 10f;      // hover/drag 药丸宽
        private const float SbMinH = 40f;      // 最小滑块高（长输出不缩成一条线）

        /// <summary>终端配色跟随宿主明暗主题：默认前景/背景/光标 + 右键菜单 + 整面重绘。
        /// ANSI 索引色板（TermPalette）明暗通用不变。</summary>
        public void ApplyTheme(bool dark)
        {
            TermPalette.SetLight(!dark);   // ANSI 前 16 基本色换明暗套（亮黄等高亮度色在浅底上发白不可读）
            if (_screen != null) _screen.LightErase = !dark;   // 亮色模式：擦除填充的"黑底假设"底色净化
            BgDefault = dark ? Color.FromArgb(0x0C, 0x0C, 0x0C) : Color.FromArgb(0xFA, 0xFA, 0xFA);
            FgDefault = dark ? Color.FromArgb(0xCC, 0xCC, 0xCC) : Color.FromArgb(0x20, 0x20, 0x20);
            CursorColor = dark ? Color.FromArgb(0xD7, 0xE0, 0xF0) : Color.FromArgb(0x2E, 0x3A, 0x50);
            // 滚动条三态：底色亮度自适应 tint（暗底用白 tint、亮底用黑 tint），透明度 10%/45%/62%
            int sbTint = (BgDefault.R * 299 + BgDefault.G * 587 + BgDefault.B * 114) < 128000 ? 255 : 0;
            _sbIdle = Color.FromArgb(0x1A, sbTint, sbTint, sbTint);
            _sbHover = Color.FromArgb(0x73, sbTint, sbTint, sbTint);
            _sbDrag = Color.FromArgb(0x9E, sbTint, sbTint, sbTint);
            BackColor = BgDefault;
            if (_menu != null)
            {
                _menu.BackColor = dark ? Color.FromArgb(0x1E, 0x1E, 0x22) : SystemColors.Window;
                _menu.ForeColor = FgDefault;
                foreach (ToolStripItem it in _menu.Items) it.ForeColor = FgDefault;
            }
            Invalidate();
        }

        private VtScreen _screen;
        private Font _font;
        private Font _boldFont;
        private Font _italicFont;
        private readonly StringFormat _sf;
        private float _chW = 8f;
        private float _chH = 16f;
        private bool _measureValid;

        private enum SelUnit { Char, Word, Line }

        // ── 选区 ──
        // 锚点（按下的那端）与光标端都按“单元格含”记录，渲染/取文本时归一化成半开区间。
        private int _anchorAbs = -1, _anchorCol;
        private int _caretAbs, _caretCol;
        private SelUnit _selUnit = SelUnit.Char;
        private bool _mouseDown;
        private bool _dragMoved;
        private bool _shiftExtend;
        private int _clickCount;
        private int _lastClickAbs, _lastClickCol;
        private DateTime _lastClickAt = DateTime.MinValue;
        private int _lineRow;              // 三击选行的原始行
        private int _wordRow, _wordCol;    // 双击选词的原始单元格

        // 拖到控件外时按拍自动滚动
        private int _autoScrollDir;        // >0 向上看历史，<0 向下
        private int _autoScrollCol;
        private Timer _autoScrollTimer;

        // 复制提示（右下角小气泡，1.2s 消失）
        private Timer _hintTimer;
        private string _hintText;
        private DateTime _hintUntil = DateTime.MinValue;

        private ContextMenuStrip _menu;

        /// <summary>用户输入（原始字节，已按终端模式编码）→ 由宿主写入 ConPTY。</summary>
        public event Action<byte[]> Input;

        /// <summary>网格尺寸（列×行）变化 → 宿主同步 ConPTY 与屏幕模型。</summary>
        public event Action<int, int> GridResized;

        /// <summary>标题变化（OSC 0/1/2）。</summary>
        public event Action<string> TitleChanged;

        public TerminalCanvas()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                | ControlStyles.Selectable | ControlStyles.StandardClick
                | ControlStyles.StandardDoubleClick, true);
            BackColor = BgDefault;
            TabStop = true;
            Cursor = Cursors.IBeam;
            _sf = (StringFormat)StringFormat.GenericTypographic.Clone();
            _sf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
            _sf.Trimming = StringTrimming.None;

            _autoScrollTimer = new Timer { Interval = 55 };
            _autoScrollTimer.Tick += (s, e) => AutoScrollTick();
            _hintTimer = new Timer { Interval = 1200 };
            _hintTimer.Tick += (s, e) => { _hintTimer.Stop(); Invalidate(); };

            _menu = BuildContextMenu();
            ContextMenuStrip = _menu;

            BuildFonts(11f);
        }

        public VtScreen Screen
        {
            get { return _screen; }
            set
            {
                _screen = value;
                if (_screen != null)
                {
                    _screen.TitleChanged += () =>
                    {
                        var h = TitleChanged;
                        if (h != null) h(_screen.Title);
                    };
                    _screen.ScrollbackTrimmed += OnScrollbackTrimmed;
                    _screen.LayoutReset += ClearSelection;
                }
                ClearSelection();
                Invalidate();
            }
        }

        /// <summary>当前网格列数（按渲染字体实测）。</summary>
        public int Columns { get; private set; }
        public int RowsCount { get; private set; }

        public void SetFontSize(float size)
        {
            BuildFonts(size);
            RecalcGrid();
            Invalidate();
        }

        private void BuildFonts(float size)
        {
            var family = PickMonoFamily();
            _font?.Dispose();
            _boldFont?.Dispose();
            _italicFont?.Dispose();
            _font = new Font(family, size, FontStyle.Regular, GraphicsUnit.Point);
            _boldFont = new Font(family, size, FontStyle.Bold, GraphicsUnit.Point);
            _italicFont = new Font(family, size, FontStyle.Italic, GraphicsUnit.Point);
            _measureValid = false;
        }

        private static string PickMonoFamily()
        {
            var preferred = new[] { "Cascadia Mono", "Cascadia Code", "Consolas", "Lucida Console", "Courier New" };
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var f in FontFamily.Families) installed.Add(f.Name);
            }
            catch { }
            foreach (var p in preferred) if (installed.Contains(p)) return p;
            return FontFamily.GenericMonospace.Name;
        }

        public float CharWidth { get { EnsureMeasure(); return _chW; } }
        public float CharHeight { get { EnsureMeasure(); return _chH; } }

        private void EnsureMeasure()
        {
            if (_measureValid) return;
            using (var g = CreateGraphics())
            {
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                var sz = g.MeasureString("MMMMMMMMMM", _font, PointF.Empty, _sf);
                _chW = Math.Max(4f, sz.Width / 10f);
                _chH = Math.Max(8f, _font.GetHeight(g));
            }
            _measureValid = true;
        }

        public void RecalcGrid()
        {
            EnsureMeasure();
            int cols = Math.Max(20, (int)(ClientSize.Width / _chW));
            int rows = Math.Max(4, (int)(ClientSize.Height / _chH));
            if (cols == Columns && rows == RowsCount) return;
            Columns = cols;
            RowsCount = rows;
            var h = GridResized;
            if (h != null) h(cols, rows);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RecalcGrid();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (IsHandleCreated) RecalcGrid();
        }

        // ── 渲染 ──
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.FillRectangle(BrushCache.Get(BgDefault), ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BgDefault);
            g.SmoothingMode = SmoothingMode.None;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            var scr = _screen;
            if (scr == null || scr.Rows < 1) { DrawCursorOnly(g); DrawCopyHint(g); return; }

            EnsureMeasure();
            int rows = Math.Min(RowsCount, scr.Rows);
            int cols = Math.Min(Columns, scr.Cols);

            for (int y = 0; y < rows; y++)
            {
                float top = y * _chH;
                var seg = scr.GetViewLine(y);
                int abs = scr.AbsRowOfView(y);
                if (seg.Count == 0) { DrawSelectionRow(g, abs, cols, top); continue; }
                int x = 0;
                while (x < cols)
                {
                    var cell = CellAt(seg, x);
                    if (cell.IsWideTail) { x++; continue; }

                    bool sel = IsSelected(abs, x);
                    if (cell.IsWideLead) { DrawCell(g, cell, x, top, 2, sel || IsSelected(abs, x + 1), abs, y); x += 2; continue; }

                    // 合并同色连续普通字符为一个 run
                    int start = x;
                    int end = x + 1;
                    while (end < cols)
                    {
                        var c2 = CellAt(seg, end);
                        if (c2.IsWideLead || c2.IsWideTail) break;
                        if (!c2.SameStyle(ref cell)) break;
                        if (IsSelected(abs, end) != sel) break;
                        end++;
                    }
                    DrawRun(g, seg, start, end, abs, top, y, sel);
                    x = end;
                }
            }

            DrawScrollIndicator(g, scr);
            DrawCursorOnly(g);
            DrawCopyHint(g);
        }

        private static TermCell CellAt(ArraySegment<TermCell> seg, int i)
        {
            if (i < 0 || i >= seg.Count) return TermCell.Blank;
            return seg.Array[seg.Offset + i];
        }

        private void ResolveColors(ref TermCell cell, out Color fg, out Color bg)
        {
            bool inv = (cell.Attr & TermAttr.Inverse) != 0;
            fg = TermPalette.Resolve(cell.Fg, FgDefault);
            bg = TermPalette.Resolve(cell.Bg, BgDefault);
            if ((cell.Attr & TermAttr.Faint) != 0 && cell.Fg == TermColor.Default) fg = TermPalette.Dim(fg);
            if (inv) { var t = fg; fg = bg; bg = t; }
            // 亮色模式「黑底假设」空格净化（2026-10-21 用户：有些行显示黑色行）：conhost 除擦除外
            // 还会直接写入带黑底的空格文本单元（模型码原样保留），渲染层统一按主题底画——
            // 只作用于空格单元，真字符的黑底（应用显式画的色块）不动；回溯生效于全部历史内容。
            if (!inv && _screen != null && _screen.LightErase
                && (cell.Code == ' ' || cell.Code == 0)
                && (cell.Bg == 0
                    || (TermColor.IsRgb(cell.Bg)
                        && TermColor.R(cell.Bg) == TermColor.G(cell.Bg)
                        && TermColor.G(cell.Bg) == TermColor.B(cell.Bg)
                        && TermColor.R(cell.Bg) <= 0x20)))
            {
                bg = BgDefault;
            }
        }

        private void DrawRun(Graphics g, ArraySegment<TermCell> seg, int start, int end, int abs, float top, int viewRow, bool sel)
        {
            var c0 = CellAt(seg, start);
            Color fg, bg;
            ResolveColors(ref c0, out fg, out bg);

            float left = start * _chW;
            float width = (end - start) * _chW;
            g.FillRectangle(BrushCache.Get(bg), left, top, width, _chH);
            if (sel) g.FillRectangle(BrushCache.Get(SelectionFill), left, top, width, _chH);

            var sb = new StringBuilder();
            for (int i = start; i < end; i++)
            {
                var c = CellAt(seg, i);
                int code = c.Code == 0 ? ' ' : c.Code;
                if (code < 0x10000) sb.Append((char)code);
                else sb.Append(char.ConvertFromUtf32(code));
            }
            var font = PickFont(c0.Attr);
            g.DrawString(sb.ToString(), font, BrushCache.Get(fg), left, top, _sf);

            if ((c0.Attr & TermAttr.Underline) != 0)
                g.FillRectangle(BrushCache.Get(fg), left, top + _chH - 1.4f, width, 1f);
            if ((c0.Attr & TermAttr.Strike) != 0)
                g.FillRectangle(BrushCache.Get(fg), left, top + _chH / 2f, width, 1f);
        }

        private void DrawCell(Graphics g, TermCell cell, int col, float top, int widthCells, bool sel, int abs, int viewRow)
        {
            Color fg, bg;
            ResolveColors(ref cell, out fg, out bg);
            float left = col * _chW;
            float width = widthCells * _chW;
            g.FillRectangle(BrushCache.Get(bg), left, top, width, _chH);
            if (sel) g.FillRectangle(BrushCache.Get(SelectionFill), left, top, width, _chH);
            string s = cell.Code == 0 ? " " : char.ConvertFromUtf32(cell.Code);
            g.DrawString(s, PickFont(cell.Attr), BrushCache.Get(fg), left, top, _sf);
        }

        /// <summary>空行（无单元数据）也要画出选区底色，否则跨行选区中间会断开。</summary>
        private void DrawSelectionRow(Graphics g, int abs, int cols, float top)
        {
            if (!HasSelection) return;
            int r0, c0, r1, c1;
            GetSelRange(out r0, out c0, out r1, out c1);
            if (abs < r0 || abs > r1) return;
            int from = abs == r0 ? c0 : 0;
            int to = abs == r1 ? Math.Max(from, c1) : cols;
            if (to <= from) return;
            g.FillRectangle(BrushCache.Get(SelectionFill), from * _chW, top, (to - from) * _chW, _chH);
        }

        private Font PickFont(TermAttr attr)
        {
            if ((attr & TermAttr.Italic) != 0) return _italicFont;
            if ((attr & TermAttr.Bold) != 0) return _boldFont;
            return _font;
        }

        private void DrawCursorOnly(Graphics g)
        {
            var scr = _screen;
            if (scr == null || !scr.CursorVisible) return;
            int vrow = scr.CursorViewRow;
            if (vrow < 0 || vrow >= RowsCount) return;

            float left = scr.CursorX * _chW;
            float top = vrow * _chH;
            bool blocked = (scr.ViewOffset <= 0);

            if (Focused && blocked)
            {
                var cell = scr.CellAtView(vrow, scr.CursorX);
                Color fg, bg;
                ResolveColors(ref cell, out fg, out bg);
                using (var b = new SolidBrush(CursorColor))
                    g.FillRectangle(b, left, top, _chW, _chH);
                int code = cell.Code == 0 ? ' ' : cell.Code;
                string s = code < 0x10000 ? ((char)code).ToString() : char.ConvertFromUtf32(code);
                g.DrawString(s, PickFont(cell.Attr), BrushCache.Get(bg), left, top, _sf);
            }
            else
            {
                using (var p = new Pen(CursorColor, 1f))
                    g.DrawRectangle(p, left, top, _chW - 1, _chH - 1);
            }
        }

        // ── 滚动条（2026-10-21 对齐 WPF 侧 ZCode 式：idle 淡色常显药丸 / hover 色阶跃升+变粗 /
        // 拖动最深；全圆胶囊；槽宽命中不须精瞄；点槽跳转、按住拖拽；无可滚动内容不画）──
        private bool SbVisible(VtScreen scr) { return scr != null && scr.TotalLines > scr.Rows; }

        private RectangleF SbThumbRect(VtScreen scr)
        {
            int h = ClientSize.Height;
            float barH = Math.Max(SbMinH, (float)h * scr.Rows / scr.TotalLines);
            float max = scr.MaxViewOffset;
            float frac = max <= 0 ? 1f : (max - scr.ViewOffset) / max;
            float top = (h - barH) * frac;
            float w = (_sbHot || _sbDragging) ? SbWHot : SbWIdle;
            return new RectangleF(ClientSize.Width - w - 2f, top, w, barH);
        }

        private bool InSbGutter(Point p)
        {
            return _sbDragging || (SbVisible(_screen) && p.X >= ClientSize.Width - (int)SbGutterW);
        }

        private void SbScrollToThumbTop(float thumbTop)
        {
            var scr = _screen;
            if (scr == null || !SbVisible(scr)) return;
            int h = ClientSize.Height;
            float barH = Math.Max(SbMinH, (float)h * scr.Rows / scr.TotalLines);
            float range = h - barH;
            float frac = range <= 0 ? 0f : Math.Max(0f, Math.Min(1f, thumbTop / range));
            // 滑块顶部比例与绘制同口径取反：thumbTop=0(滑块在顶)↔ViewOffset=Max(最旧)，
            // thumbTop=range(底)↔0(实时)。首版直接 frac*max = 映射反转，拖一下镜像跳一下
            // （2026-10-21 用户：拖动时滚动条跳动）。
            scr.ViewOffset = (int)Math.Round((1f - frac) * scr.MaxViewOffset);
            Invalidate();
        }

        private void DrawScrollIndicator(Graphics g, VtScreen scr)
        {
            if (!SbVisible(scr)) return;
            var r = SbThumbRect(scr);
            var color = _sbDragging ? _sbDrag : (_sbHot ? _sbHover : _sbIdle);
            using (var b = new SolidBrush(color))
            using (var path = CapsulePath(r))
                g.FillPath(b, path);
        }

        /// <summary>全圆胶囊路径（端半径 = min(宽,高)/2）。</summary>
        private static GraphicsPath CapsulePath(RectangleF r)
        {
            var p = new GraphicsPath();
            float d = Math.Min(r.Width, r.Height);
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>复制成功后的短提示（右下角），让“复制了没有”有确定反馈。</summary>
        private void DrawCopyHint(Graphics g)
        {
            if (_hintText == null || DateTime.UtcNow > _hintUntil) return;
            var font = _italicFont ?? _font;
            var sz = g.MeasureString(_hintText, font, PointF.Empty, _sf);
            float pad = 6f;
            float w = sz.Width + pad * 2f;
            float h = sz.Height + pad;
            float x = Math.Max(4f, ClientSize.Width - w - 10f);
            float y = Math.Max(4f, ClientSize.Height - h - 8f);
            using (var b = new SolidBrush(Color.FromArgb(0xE8, 0x22, 0x24, 0x2C)))
            using (var p = new Pen(Color.FromArgb(0x90, 0x70, 0x80, 0xB0)))
            {
                g.FillRectangle(b, x, y, w, h);
                g.DrawRectangle(p, x, y, w, h);
            }
            g.DrawString(_hintText, font, BrushCache.Get(FgDefault), x + pad, y + pad / 2f, _sf);
        }

        // ── 选区 ──
        private void GetSelRange(out int r0, out int c0, out int r1, out int c1)
        {
            if (_anchorAbs < 0) { r0 = 0; c0 = 0; r1 = -1; c1 = 0; return; }
            if (_anchorAbs < _caretAbs || (_anchorAbs == _caretAbs && _anchorCol <= _caretCol))
            {
                r0 = _anchorAbs; c0 = _anchorCol;
                r1 = _caretAbs; c1 = _caretCol + 1;
            }
            else
            {
                r0 = _caretAbs; c0 = _caretCol;
                r1 = _anchorAbs; c1 = _anchorCol + 1;
            }
        }

        private bool IsSelected(int abs, int col)
        {
            if (_anchorAbs < 0) return false;
            int r0, c0, r1, c1;
            GetSelRange(out r0, out c0, out r1, out c1);
            if (r1 < r0 || abs < r0 || abs > r1) return false;
            if (r0 == r1) return col >= c0 && col < c1;
            if (abs == r0) return col >= c0;
            if (abs == r1) return col < c1;
            return true;
        }

        public bool HasSelection { get { return _anchorAbs >= 0; } }

        public void ClearSelection()
        {
            StopAutoScroll();
            bool had = _anchorAbs >= 0;
            _anchorAbs = -1;
            _anchorCol = 0;
            _caretAbs = 0;
            _caretCol = 0;
            if (had && IsHandleCreated) Invalidate();
        }

        public string GetSelectedText()
        {
            if (_screen == null || _anchorAbs < 0) return "";
            int r0, c0, r1, c1;
            GetSelRange(out r0, out c0, out r1, out c1);
            if (r1 < r0) return "";
            return _screen.GetText(r0, c0, r1, c1);
        }

        public void SelectAll()
        {
            if (_screen == null) return;
            _selUnit = SelUnit.Line;
            _anchorAbs = 0; _anchorCol = 0;
            // 末行落在最后一条有内容的行上（否则全选会把整屏空白也带进剪贴板）
            int last = Math.Max(0, _screen.TotalLines - 1);
            while (last > 0 && IsBlankLine(last)) last--;
            _caretAbs = last;
            _caretCol = Math.Max(0, _screen.Cols - 1);
            Invalidate();
        }

        private bool IsBlankLine(int abs)
        {
            var scr = _screen;
            if (scr == null) return true;
            var seg = scr.GetLineByAbs(abs);
            for (int i = 0; i < seg.Count; i++)
            {
                var c = seg.Array[seg.Offset + i];
                if (c.IsWideTail) continue;
                if (c.Code != 0 && c.Code != ' ') return false;
            }
            return true;
        }

        /// <summary>复制选区到剪贴板；返回是否真的复制到了内容。</summary>
        public bool CopySelection()
        {
            var t = GetSelectedText();
            if (string.IsNullOrEmpty(t)) return false;
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    Clipboard.SetText(t);
                    ShowHint("已复制 " + t.Length + " 字符");
                    return true;
                }
                catch { System.Threading.Thread.Sleep(25); }
            }
            ShowHint("复制失败：剪贴板被占用");
            return false;
        }

        private void ShowHint(string text)
        {
            _hintText = text;
            _hintUntil = DateTime.UtcNow.AddMilliseconds(1200);
            _hintTimer.Stop();
            _hintTimer.Interval = 1200;
            _hintTimer.Start();
            Invalidate();
        }

        public void Paste()
        {
            string t = null;
            try { if (Clipboard.ContainsText()) t = Clipboard.GetText(); } catch { }
            if (string.IsNullOrEmpty(t)) return;
            SendPaste(t);
        }

        private void SendPaste(string t)
        {
            t = t.Replace("\r\n", "\r").Replace("\n", "\r");
            var h = Input;
            if (h == null) return;
            bool bracketed = _screen != null && _screen.BracketedPaste;
            var sb = new StringBuilder();
            if (bracketed) sb.Append("\x1b[200~");
            sb.Append(t);
            if (bracketed) sb.Append("\x1b[201~");
            h(Encoding.UTF8.GetBytes(sb.ToString()));
        }

        // ── 右键菜单 ──
        private ContextMenuStrip BuildContextMenu()
        {
            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                RenderMode = ToolStripRenderMode.System,
                BackColor = Color.FromArgb(0x1E, 0x1E, 0x22),
                ForeColor = FgDefault,
                Font = SystemFonts.MenuFont,
            };
            var copy = new ToolStripMenuItem("复制") { ShortcutKeyDisplayString = "Ctrl+C", ForeColor = FgDefault };
            var paste = new ToolStripMenuItem("粘贴") { ShortcutKeyDisplayString = "Ctrl+V", ForeColor = FgDefault };
            var all = new ToolStripMenuItem("全选") { ShortcutKeyDisplayString = "Ctrl+Shift+A", ForeColor = FgDefault };
            var clear = new ToolStripMenuItem("清除选区") { ShortcutKeyDisplayString = "Esc", ForeColor = FgDefault };
            copy.Click += (s, e) => CopySelection();
            paste.Click += (s, e) => Paste();
            all.Click += (s, e) => SelectAll();
            clear.Click += (s, e) => ClearSelection();
            menu.Items.Add(copy);
            menu.Items.Add(paste);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(all);
            menu.Items.Add(clear);
            menu.Opening += (s, e) =>
            {
                bool has = HasSelection && !string.IsNullOrEmpty(GetSelectedText());
                copy.Enabled = has;
                clear.Enabled = has;
                paste.Enabled = ClipboardContainsText();
            };
            return menu;
        }

        private static bool ClipboardContainsText()
        {
            try { return Clipboard.ContainsText(); } catch { return false; }
        }

        // ── 鼠标 ──
        /// <summary>鼠标坐标 → 绝对行/列；outside：-1 指针在控件上方、1 在下方（自动滚动）。</summary>
        private void MapMouse(MouseEventArgs e, out int absRow, out int col, out int outside)
        {
            outside = 0;
            float cw = CharWidth;
            float chh = CharHeight;
            col = (int)(e.X / cw);
            int vrow = (int)(e.Y / chh);
            if (e.Y < 0) { vrow = 0; outside = -1; }
            else if (e.Y >= ClientSize.Height) { vrow = Math.Max(0, RowsCount - 1); outside = 1; }
            if (col < 0) col = 0;
            if (Columns > 0 && col > Columns - 1) col = Columns - 1;
            if (vrow < 0) vrow = 0;
            if (RowsCount > 0 && vrow > RowsCount - 1) vrow = RowsCount - 1;
            absRow = _screen != null ? _screen.AbsRowOfView(vrow) : 0;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left) return;
            var scr = _screen;
            if (scr == null) return;

            // 滚动条槽优先：按下即拖拽滑块（按在滑块上带抓握偏移；按在槽空白处先跳转再拖）
            if (InSbGutter(e.Location) && SbVisible(scr))
            {
                var tr = SbThumbRect(scr);
                _sbDragging = true;
                _sbHot = true;
                _sbGrabY = (e.Y >= tr.Top - 4 && e.Y <= tr.Bottom + 4) ? e.Y - tr.Top : tr.Height / 2f;
                if (e.Y < tr.Top - 4 || e.Y > tr.Bottom + 4) SbScrollToThumbTop(e.Y - _sbGrabY);
                Capture = true;
                Invalidate();
                return;
            }

            int abs, col, outside;
            MapMouse(e, out abs, out col, out outside);

            // 连击判定：双击由 WinForms 的 e.Clicks=2（WM_LBUTTONDBLCLK）权威给出；
            // Windows 没有“三击消息”，第 3 次仍以双击消息到达，故用“上一拍还在选词 + 同一格 + 500ms 内”识别三击。
            var now = DateTime.UtcNow;
            bool dbl = e.Clicks >= 2;
            bool triple = dbl && _selUnit == SelUnit.Word
                && (now - _lastClickAt).TotalMilliseconds <= 500
                && abs == _lastClickAbs && Math.Abs(col - _lastClickCol) <= 1;
            int clicks = triple ? 3 : (dbl ? 2 : 1);
            _lastClickAt = now;
            _lastClickAbs = abs;
            _lastClickCol = col;
            _clickCount = clicks;

            _mouseDown = true;
            _dragMoved = false;
            _shiftExtend = ((ModifierKeys & Keys.Shift) == Keys.Shift) && HasSelection;
            Capture = true;

            if (_shiftExtend)
            {
                // Shift+点击：锚点不动，光标端移到点击处（终端/编辑框惯例）
                _selUnit = SelUnit.Char;
                _caretAbs = abs;
                _caretCol = col;
            }
            else if (_clickCount == 3)
            {
                _selUnit = SelUnit.Line;
                _lineRow = abs;
                _anchorAbs = abs; _anchorCol = 0;
                _caretAbs = abs; _caretCol = Math.Max(0, scr.Cols - 1);
            }
            else if (_clickCount == 2)
            {
                _selUnit = SelUnit.Word;
                _wordRow = abs; _wordCol = col;
                int a, b;
                WordRange(abs, col, out a, out b);
                _anchorAbs = abs; _anchorCol = a;
                _caretAbs = abs; _caretCol = Math.Max(a, b - 1);
            }
            else
            {
                _selUnit = SelUnit.Char;
                _anchorAbs = abs; _anchorCol = col;
                _caretAbs = abs; _caretCol = col;
            }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            // 光标随区域切换（2026-10-21 用户：滚动条上是文字选择光标，难拖）：
            // 滚动条槽内=普通箭头，其余=文本选择 I-beam。拖拽滑块期间恒箭头。
            Cursor = (_sbDragging || InSbGutter(e.Location)) ? Cursors.Default : Cursors.IBeam;
            if (_sbDragging)
            {
                SbScrollToThumbTop(e.Y - _sbGrabY);
                return;
            }
            if (!_mouseDown)
            {
                // 悬停态跟踪：进出滚动条槽切宽度/色档（拖动选区等场景不扰动）
                bool hot = InSbGutter(e.Location);
                if (hot != _sbHot) { _sbHot = hot; Invalidate(); }
            }
            if (!_mouseDown || _screen == null) return;

            int abs, col, outside;
            MapMouse(e, out abs, out col, out outside);
            ExtendTo(abs, col);
            if (outside != 0) StartAutoScroll(outside, col); else StopAutoScroll();
            Invalidate();
        }

        private void ExtendTo(int abs, int col)
        {
            var scr = _screen;
            if (scr == null) return;
            if (_selUnit == SelUnit.Line)
            {
                int r0 = Math.Min(_lineRow, abs), r1 = Math.Max(_lineRow, abs);
                _anchorAbs = r0; _anchorCol = 0;
                _caretAbs = r1; _caretCol = Math.Max(0, scr.Cols - 1);
                _dragMoved = true;
                return;
            }
            if (_selUnit == SelUnit.Word)
            {
                int a0, b0, a1, b1;
                WordRange(_wordRow, _wordCol, out a0, out b0);
                WordRange(abs, col, out a1, out b1);
                if (abs < _wordRow || (abs == _wordRow && col < _wordCol))
                {
                    _anchorAbs = abs; _anchorCol = a1;
                    _caretAbs = _wordRow; _caretCol = Math.Max(a0, b0 - 1);
                }
                else
                {
                    _anchorAbs = _wordRow; _anchorCol = a0;
                    _caretAbs = abs; _caretCol = Math.Max(a1, b1 - 1);
                }
                _dragMoved = true;
                return;
            }
            if (abs != _caretAbs || col != _caretCol) _dragMoved = true;
            _caretAbs = abs;
            _caretCol = col;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (_sbDragging)
            {
                _sbDragging = false;
                _sbHot = InSbGutter(e.Location);
                Capture = false;
                Invalidate();
                return;
            }
            if (!_mouseDown) return;
            _mouseDown = false;
            Capture = false;
            StopAutoScroll();
            // 单击（没有拖动、不是 Shift 扩选）= 放弃选区，回归干净的实时屏
            if (!_dragMoved && !_shiftExtend && _clickCount == 1) ClearSelection();
            Invalidate();
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' || c == '/'
                || c == '\\' || c == ':' || c == '~' || c == '@' || c == '$';
        }

        /// <summary>取 abs 行 col 列所在“词”的区间 [start,end)（双击选词 / 拖拽扩选共用）。</summary>
        private void WordRange(int abs, int col, out int start, out int end)
        {
            start = col;
            end = col + 1;
            var scr = _screen;
            if (scr == null) return;
            var line = scr.GetLineByAbs(abs);

            Func<int, int> codeAt = i =>
            {
                if (i < 0 || i >= line.Count) return ' ';
                var c = line.Array[line.Offset + i];
                if (c.IsWideTail) return ' ';
                return c.Code == 0 ? ' ' : c.Code;
            };
            Func<int, bool> wordy = i =>
            {
                int code = codeAt(i);
                if (code == ' ' || code == 0) return false;
                if (code < 0x80) return IsWordChar((char)code);
                return true;   // CJK 等非 ASCII：整段当一个词
            };

            if (!wordy(col)) { if (col < scr.Cols) { start = col; end = col + 1; } return; }
            int a = col, b = col;
            while (a > 0 && wordy(a - 1)) a--;
            while (b < scr.Cols - 1 && wordy(b + 1)) b++;
            start = a;
            end = b + 1;
        }

        // ── 拖到框外自动滚动 ──
        private void StartAutoScroll(int dir, int col)
        {
            _autoScrollDir = dir;
            _autoScrollCol = col;
            if (_autoScrollTimer != null && !_autoScrollTimer.Enabled) _autoScrollTimer.Start();
        }

        private void StopAutoScroll()
        {
            _autoScrollDir = 0;
            if (_autoScrollTimer != null) _autoScrollTimer.Stop();
        }

        private void AutoScrollTick()
        {
            var scr = _screen;
            if (!_mouseDown || scr == null || _autoScrollDir == 0) { StopAutoScroll(); return; }
            int before = scr.ViewOffset;
            // 指针在上方(dir=-1) → 往历史看(Offset++)；在下方(dir=+1) → 往最新看(Offset--)
            scr.ScrollBy(_autoScrollDir > 0 ? -2 : 2);
            if (scr.ViewOffset == before) return;      // 已到最旧/最新
            int edge = _autoScrollDir > 0 ? Math.Max(0, RowsCount - 1) : 0;
            ExtendTo(scr.AbsRowOfView(edge), _autoScrollCol);
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            // 词选择已在 OnMouseDown 的连击计数里完成（不依赖 ControlStyles 的错序），这里只兜底。
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || _anchorAbs >= 0) return;
            var scr = _screen;
            if (scr == null) return;
            int abs, col, outside;
            MapMouse(e, out abs, out col, out outside);
            int a, b;
            WordRange(abs, col, out a, out b);
            _selUnit = SelUnit.Word;
            _wordRow = abs; _wordCol = col;
            _anchorAbs = abs; _anchorCol = a;
            _caretAbs = abs; _caretCol = Math.Max(a, b - 1);
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_screen == null) return;
            if (_screen.IsAltScreen)
            {
                // 备用屏（less/vim 等）没有滚动回看，滚轮转成方向键交给程序自己滚
                // （分页器放行后 less 在备用屏里，鼠标滚轮要能用；尊重应用光标键模式）
                var h = Input;
                if (h == null) return;
                string key = e.Delta > 0
                    ? (_screen.ApplicationCursorKeys ? "\x1bOA" : "\x1b[A")
                    : (_screen.ApplicationCursorKeys ? "\x1bOB" : "\x1b[B");
                var sb = new StringBuilder();
                for (int i = 0; i < 3; i++) sb.Append(key);
                h(Encoding.UTF8.GetBytes(sb.ToString()));
                return;
            }
            int lines = e.Delta > 0 ? 3 : -3;
            _screen.ScrollBy(lines);
            Invalidate();
        }

        /// <summary>测试钩子（--termgitprobe）：当前主题底色（黑块取证：模型单元 vs 主题背景谁在发黑）。</summary>
        internal System.Drawing.Color GuiTestThemeBg { get { return BgDefault; } }

        /// <summary>回看行被丢弃 → 绝对行坐标左移；整段选区滚没了就清掉。</summary>
        private void OnScrollbackTrimmed(int removed)
        {
            if (_anchorAbs < 0 || removed <= 0) return;
            _anchorAbs -= removed;
            _caretAbs -= removed;
            if (_anchorAbs < 0 || _caretAbs < 0) ClearSelection();
            else Invalidate();
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Focus(); }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_sbHot && !_sbDragging) { _sbHot = false; Invalidate(); }
        }

        // ── 键盘 ──
        private bool _suppressNextKeyPress;

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
                case Keys.Tab: case Keys.Escape: case Keys.Enter:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var scr = _screen;
            if (scr == null) return;
            var h = Input;
            if (h == null) return;

            // Esc：有选区先清选区（再按一次才把 ESC 发给 shell）
            if (e.KeyCode == Keys.Escape && HasSelection && !e.Control && !e.Alt && !e.Shift)
            {
                ClearSelection();
                e.Handled = true; e.SuppressKeyPress = true;
                return;
            }

            bool appCursor = scr.ApplicationCursorKeys;
            string s = null;

            switch (e.KeyCode)
            {
                case Keys.Enter: s = "\r"; break;
                case Keys.Back: s = "\x7f"; break;                       // PSReadLine 认 DEL 作退格
                case Keys.Tab: s = e.Shift ? "\x1b[Z" : "\t"; break;
                case Keys.Escape: s = "\x1b"; break;
                case Keys.Up: s = appCursor ? "\x1bOA" : "\x1b[A"; break;
                case Keys.Down: s = appCursor ? "\x1bOB" : "\x1b[B"; break;
                case Keys.Right: s = appCursor ? "\x1bOC" : "\x1b[C"; break;
                case Keys.Left: s = appCursor ? "\x1bOD" : "\x1b[D"; break;
                case Keys.Home: s = appCursor ? "\x1bOH" : "\x1b[H"; break;
                case Keys.End: s = appCursor ? "\x1bOF" : "\x1b[F"; break;
                case Keys.Delete: s = "\x1b[3~"; break;
                case Keys.Insert: s = "\x1b[2~"; break;
                case Keys.Prior: s = "\x1b[5~"; break;   // PageUp
                case Keys.Next: s = "\x1b[6~"; break;    // PageDown
                case Keys.F1: s = "\x1bOP"; break;
                case Keys.F2: s = "\x1bOQ"; break;
                case Keys.F3: s = "\x1bOR"; break;
                case Keys.F4: s = "\x1bOS"; break;
                case Keys.F5: s = "\x1b[15~"; break;
                case Keys.F6: s = "\x1b[17~"; break;
                case Keys.F7: s = "\x1b[18~"; break;
                case Keys.F8: s = "\x1b[19~"; break;
                case Keys.F9: s = "\x1b[20~"; break;
                case Keys.F10: s = "\x1b[21~"; break;
                case Keys.F11: s = "\x1b[23~"; break;
                case Keys.F12: s = "\x1b[24~"; break;
            }

            if (e.Control)
            {
                if (e.Shift && e.KeyCode == Keys.A) { SelectAll(); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (e.Shift && e.KeyCode == Keys.C) { CopySelection(); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (e.Shift && e.KeyCode == Keys.V) { Paste(); e.Handled = true; e.SuppressKeyPress = true; _suppressNextKeyPress = true; return; }
                // 有选区时 Ctrl+C 复制；没有选区就照旧把 ^C 发给 shell（中断）
                if (e.KeyCode == Keys.C && HasSelection) { CopySelection(); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Insert) { CopySelection(); e.Handled = true; e.SuppressKeyPress = true; return; }

                if (s == null)
                {
                    var ch = CtrlChar(e.KeyCode);
                    if (ch.HasValue)
                    {
                        s = ch.Value.ToString();
                        e.Handled = true; e.SuppressKeyPress = true;
                    }
                }
            }
            else if (e.Shift && e.KeyCode == Keys.Insert)
            {
                Paste();
                e.Handled = true; e.SuppressKeyPress = true; _suppressNextKeyPress = true;
                return;
            }

            if (s != null)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (HasSelection) ClearSelection();
                if (!scr.IsAtBottom) scr.ScrollToBottom();
                h(Encoding.UTF8.GetBytes(s));
                Invalidate();
            }
        }

        private static char? CtrlChar(Keys k)
        {
            if (k >= Keys.A && k <= Keys.Z) return (char)(k - Keys.A + 1);
            switch (k)
            {
                case Keys.Space: return '\0';
                case Keys.D2: return '\0';
                case Keys.OemOpenBrackets: return (char)27;   // Ctrl+[
                case Keys.OemBackslash: return (char)28;
                case Keys.OemCloseBrackets: return (char)29;
                case Keys.D6: return (char)30;
                case Keys.OemMinus: return (char)31;
            }
            return null;
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (_suppressNextKeyPress) { _suppressNextKeyPress = false; e.Handled = true; return; }
            var scr = _screen;
            var h = Input;
            if (scr == null || h == null) { e.Handled = true; return; }

            char c = e.KeyChar;
            if (c < 32 || c == 127) { e.Handled = true; return; }   // 控制字符已在 KeyDown 处理

            e.Handled = true;
            if (HasSelection) ClearSelection();
            if (!scr.IsAtBottom) scr.ScrollToBottom();
            h(Encoding.UTF8.GetBytes(c.ToString()));
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_SETFOCUS = 0x0007;
            const int WM_KILLFOCUS = 0x0008;
            base.WndProc(ref m);
            if (m.Msg == WM_SETFOCUS || m.Msg == WM_KILLFOCUS) Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_autoScrollTimer != null) { _autoScrollTimer.Stop(); _autoScrollTimer.Dispose(); _autoScrollTimer = null; }
                if (_hintTimer != null) { _hintTimer.Stop(); _hintTimer.Dispose(); _hintTimer = null; }
                if (_menu != null) { _menu.Dispose(); _menu = null; }
                _font?.Dispose(); _font = null;
                _boldFont?.Dispose(); _boldFont = null;
                _italicFont?.Dispose(); _italicFont = null;
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>SolidBrush 缓存（避免每帧分配）。</summary>
    internal static class BrushCache
    {
        private static readonly Dictionary<int, SolidBrush> Map = new Dictionary<int, SolidBrush>();

        public static SolidBrush Get(Color c)
        {
            int key = c.ToArgb();
            SolidBrush b;
            if (!Map.TryGetValue(key, out b))
            {
                b = new SolidBrush(c);
                Map[key] = b;
            }
            return b;
        }
    }
}

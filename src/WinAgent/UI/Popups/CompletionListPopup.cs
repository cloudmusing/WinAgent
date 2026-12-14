using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace WinAgent.UI
{
    /// <summary>补全条目的图标类型（决定行首矢量图标，2026-10-05 ZCode 式 composer）。</summary>
    public enum CompletionIcon
    {
        File,
        Skill,
        Command,
    }

    /// <summary>补全列表条目：@ 文件补全 / 技能选择器 / + 菜单共用。</summary>
    public sealed class CompletionItem
    {
        public string Title { get; set; }
        /// <summary>次级文字（目录/描述），可空；过长省略。</summary>
        public string Subtitle { get; set; }
        public CompletionIcon Icon { get; set; }
        /// <summary>提示行（无匹配/无技能等）：不可选、灰显。</summary>
        public bool IsHint { get; set; }
        /// <summary>分组标题（2026-10-05 用户定稿，ZCode 同款）：同组连续排列时组首插一行
        /// 不可选的组头（如「文件」「技能」「命令」）；null/空 = 不分组。</summary>
        public string Group { get; set; }
        /// <summary>随条目带回的数据（文件相对路径 / SkillManifest / + 菜单命令字）。</summary>
        public object Tag { get; set; }
    }

    /// <summary>
    /// 通用补全列表弹窗（ApplePopupBase 外壳）：@ 文件引用、/ 技能与命令、+ 引用菜单共用的
    /// 自绘行列表。不抢焦点（WS_EX_NOACTIVATE）——键盘由输入框持有，Up/Down/Enter/Tab/Esc 经
    /// ChatInputPanel 转发到 <see cref="MoveSelection"/>/<see cref="ChooseSelected"/>；
    /// 鼠标悬停即移动选中、单击提交。
    /// </summary>
    public sealed class CompletionListPopup : ApplePopupBase
    {
        public const int RowHeight = 34;
        /// <summary>组头行高（ZCode 分组标题：小灰字，不可选）。</summary>
        public const int HeaderHeight = 26;

        private const int RowPadH = 10;
        private const int IconSize = 16;
        private const int IconTitleGap = 9;
        private const int TitleSubGap = 8;

        // Lucide 同源线性图标（24 viewBox，走与输入面板 IconButton 相同的 WpfIconRenderer 管线）。
        private const string PathFile = "M14.5 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7.5L14.5 2z M14 2v6h6";
        private const string PathSkill = "M13 2 3 14h9l-1 8 10-12h-9l1-8z";
        private const string PathCommand = "M4 17l6-6-6-6 M12 19h8";

        private readonly List<CompletionRow> _rows = new List<CompletionRow>();
        private List<CompletionItem> _items = new List<CompletionItem>();
        private int _selectedIndex = -1;
        private int _width = 380;

        /// <summary>条目被提交（点击或 Enter/Tab）。参数为所选条目；提示行不会触发。</summary>
        public event Action<CompletionItem> ItemChosen;

        public CompletionListPopup()
        {
            PermissionPalette.Init();
        }

        /// <summary>当前内容高度（组头 + 条目行累加，至少一行）。宿主据此把弹窗底边锚到光标/按钮上方。</summary>
        public int ContentHeight => _contentHeight;
        private int _contentHeight = RowHeight;

        public bool HasSelectableItems => _items.Any(i => !i.IsHint);

        /// <summary>重建列表内容并按需调宽（首次调用完成外壳布局）。选中态重置到首个可选条目。</summary>
        public void SetItems(IReadOnlyList<CompletionItem> items, int width)
        {
            if (width > 0) _width = width;
            _items = items?.ToList() ?? new List<CompletionItem>();
            _selectedIndex = -1;

            foreach (var row in _rows) row.Dispose();
            _rows.Clear();
            Shell.Controls.Clear();

            // 分组渲染（2026-10-05 用户定稿，ZCode 同款）：Group 不同的连续段首插一行组头
            // （不可选、小灰字）；行高随类型（组头 26 / 条目 34），y 逐行累加。
            int y = 0;
            string prevGroup = null;
            foreach (var item in _items)
            {
                var group = item.IsHint ? null : (string.IsNullOrEmpty(item.Group) ? null : item.Group);
                if (group != null && group != prevGroup)
                {
                    var header = new CompletionRow(this, null, group) { Width = _width, Height = HeaderHeight, Left = 0, Top = y };
                    header.BindIndex(_rows.Count);
                    _rows.Add(header);
                    Shell.Controls.Add(header);
                    y += HeaderHeight;
                }
                prevGroup = group;

                var row = new CompletionRow(this, item, null) { Width = _width, Height = RowHeight, Left = 0, Top = y };
                var rowRef = row;   // 闭包按次捕获（foreach 变量在 C#5+ 本就按次，显式留档防误改）
                if (row.Selectable)
                {
                    row.MouseEnter += (s, e) => SelectRow(_rows.IndexOf(rowRef), fromMouse: true);
                    row.MouseClick += (s, e) =>
                    {
                        var idx = _rows.IndexOf(rowRef);
                        SelectRow(idx, fromMouse: true);
                        if (idx >= 0) Commit(rowRef.Item);
                    };
                }
                row.BindIndex(_rows.Count);
                _rows.Add(row);
                Shell.Controls.Add(row);
                y += RowHeight;
            }

            _contentHeight = Math.Max(RowHeight, y);
            Shell.Width = _width;
            Shell.Height = _contentHeight;
            FinishLayout();

            // 默认选中首个可选条目（ZCode：弹窗即有高亮，直接 Enter 即取第一条）。
            for (int i = 0; i < _rows.Count; i++)
                if (_rows[i].Selectable) { SelectRow(i, fromMouse: false); break; }
        }

        /// <summary>键盘上下移动（delta=±1，头尾循环）；组头/提示行跳过。</summary>
        public void MoveSelection(int delta)
        {
            int n = _rows.Count;
            if (n == 0) return;
            int i = _selectedIndex;
            for (int step = 0; step < n; step++)
            {
                i = (i + delta + n) % n;
                if (_rows[i].Selectable) { SelectRow(i, fromMouse: false); return; }
            }
        }

        /// <summary>提交当前选中条目（Enter/Tab）；无选中/组头/提示行为空操作。</summary>
        public void ChooseSelected()
        {
            if (_selectedIndex >= 0 && _selectedIndex < _rows.Count && _rows[_selectedIndex].Selectable)
                Commit(_rows[_selectedIndex].Item);
        }

        private void Commit(CompletionItem item)
        {
            SafeClose();
            ItemChosen?.Invoke(item);
        }

        private void SelectRow(int index, bool fromMouse)
        {
            if (index < 0 || index >= _rows.Count) return;
            _selectedIndex = index;
            foreach (var row in _rows) row.Invalidate();
        }

        internal bool IsRowSelected(int index) => index == _selectedIndex;

        // ── 类型配色（2026-10-05 用户定稿：补全列表/芯片用彩色类型图标）──
        // 文件按扩展名取色（600-700 中间调，明暗底都可见）；技能琥珀；命令跟主题 Accent。
        // 供补全行与输入面板附件芯片共用（同一视觉语言）。

        /// <summary>按文件名扩展名取类型色；未知扩展名取文档蓝。</summary>
        public static Color FileTypeColor(string fileName)
        {
            var ext = System.IO.Path.GetExtension(fileName ?? "").ToLowerInvariant();
            switch (ext)
            {
                case ".cs":
                case ".csproj":
                case ".sln":
                case ".xaml":
                    return Color.FromArgb(0x7C, 0x3A, 0xED);   // .NET 紫
                case ".md":
                    return Color.FromArgb(0x25, 0x63, 0xEB);   // 文档蓝
                case ".json":
                    return Color.FromArgb(0xD9, 0x77, 0x06);   // 琥珀
                case ".xml":
                case ".config":
                case ".props":
                case ".targets":
                    return Color.FromArgb(0xEA, 0x58, 0x0C);   // 橙
                case ".ts":
                    return Color.FromArgb(0x1D, 0x4E, 0xD8);   // TS 蓝
                case ".js":
                    return Color.FromArgb(0xB4, 0x53, 0x09);   // JS 棕黄
                case ".py":
                    return Color.FromArgb(0x0E, 0x74, 0x9E);   // Python 青
                case ".html":
                case ".htm":
                    return Color.FromArgb(0xC2, 0x41, 0x0C);
                case ".css":
                    return Color.FromArgb(0x1E, 0x6B, 0x52);
                case ".png":
                case ".jpg":
                case ".jpeg":
                case ".gif":
                case ".ico":
                case ".bmp":
                    return Color.FromArgb(0x9B, 0x2F, 0xBF);   // 图片紫
                case ".xlsx":
                case ".xls":
                    return Color.FromArgb(0x1D, 0x6F, 0x42);   // 电子表格绿
                case ".docx":
                case ".doc":
                    return Color.FromArgb(0x2B, 0x57, 0x9A);   // Word 蓝
                case ".pdf":
                    return Color.FromArgb(0xDC, 0x26, 0x26);   // PDF 红
                case ".txt":
                case ".log":
                    return Color.FromArgb(0x64, 0x72, 0x8B);   // 素文本灰蓝
                case ".exe":
                case ".dll":
                    return Color.FromArgb(0x47, 0x55, 0x69);
                case ".ps1":
                case ".sh":
                case ".cmd":
                case ".bat":
                    return Color.FromArgb(0x3A, 0x6E, 0x8A);   // 脚本青灰
                case ".db":
                case ".sqlite":
                    return Color.FromArgb(0x0F, 0x76, 0x8C);
                default:
                    return Color.FromArgb(0x25, 0x63, 0xEB);   // 缺省文档蓝
            }
        }

        /// <summary>技能图标色（琥珀；暗色主题取亮变体保证对比）。</summary>
        public static Color SkillIconColor(bool isDark)
            => isDark ? Color.FromArgb(0xF5, 0x9E, 0x0B) : Color.FromArgb(0xB4, 0x53, 0x09);

        /// <summary>命令图标色 = 主题 Accent（弹窗行内直接用 PermissionPalette）。</summary>
        public static Color CommandIconColor() => PermissionPalette.Accent;

        // ── 自绘行：组头（小灰字标题，不可选）或 条目行（图标 + 标题 + 次级文字，选中/悬停高亮）──
        private sealed class CompletionRow : Control
        {
            private readonly CompletionListPopup _owner;
            private readonly CompletionItem _item;
            private readonly string _groupTitle;
            private int _indexField = -1;   // 宿主 BindIndex 回填（绘制查选中态用）
            private bool _hover;
            private static readonly Font TitleFont = new Font("Microsoft YaHei UI", 9F);
            private static readonly Font SubFont = new Font("Microsoft YaHei UI", 8.25F);
            private static readonly Font GroupFont = new Font("Microsoft YaHei UI", 8.25F, FontStyle.Bold);

            /// <summary>条目行构造（item 非空）。</summary>
            public CompletionRow(CompletionListPopup owner, CompletionItem item, string groupTitle)
            {
                _owner = owner;
                _item = item;
                _groupTitle = groupTitle;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
                bool selectable = item != null && !item.IsHint;
                Cursor = selectable ? Cursors.Hand : Cursors.Default;
                TabStop = false;
                BackColor = PermissionPalette.CardBg;
            }

            /// <summary>组头行（_item=null）；提示行 IsHint；其余为可选条目行。</summary>
            public bool Selectable => _item != null && !_item.IsHint;

            public CompletionItem Item => _item;

            /// <summary>宿主在加入集合后回填行索引（绘制查选中态用）。</summary>
            public void BindIndex(int index) { _indexField = index; }

            protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                // 组头行：小灰粗体标题 + 底部细分隔线（ZCode 分组样式），不参与高亮。
                if (_item == null)
                {
                    var rect = new Rectangle(RowPadH + 1, 0, Width - RowPadH * 2, Height);
                    TextRenderer.DrawText(g, _groupTitle, GroupFont, rect, PermissionPalette.GroupedHeaderText,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    using (var pen = new Pen(PermissionPalette.GroupedSeparator, 1))
                        g.DrawLine(pen, RowPadH, Height - 1, Width - RowPadH, Height - 1);
                    return;
                }

                int idx = _indexField;
                bool selected = !_item.IsHint && _owner.IsRowSelected(idx);
                if (selected)
                {
                    using (var b = new SolidBrush(PermissionPalette.SelectedBg))
                        g.FillRectangle(b, 0, 1, Width, Height - 2);
                    // 左缘强调条（ZCode 选中行样式）。
                    using (var b = new SolidBrush(PermissionPalette.Accent))
                        g.FillRectangle(b, 0, 1, 3, Height - 2);
                }
                else if (_hover && !_item.IsHint)
                {
                    using (var b = new SolidBrush(PermissionPalette.GroupedHoverBg))
                        g.FillRectangle(b, 0, 1, Width, Height - 2);
                }

                // 行首图标（提示行不画图标，文字整体前移）。彩色类型图标（2026-10-05 用户定稿）：
                // 文件按扩展名、技能琥珀、命令 Accent；缓存 key 含颜色防串染。
                int x = RowPadH;
                if (!_item.IsHint)
                {
                    var iconClr = IconColorOf(_item);
                    var path = PathOf(_item.Icon);
                    var bmp = WpfIconRenderer.RenderCached(
                        "clp_" + path.GetHashCode().ToString() + iconClr.R + "," + iconClr.G + "," + iconClr.B,
                        path, iconClr, 1.6, new System.Windows.Size(24, 24), IconSize, wpsBackground: BackColor);
                    g.DrawImage(bmp, x, (Height - bmp.Height) / 2);
                    x += IconSize + IconTitleGap;
                }

                // 标题 + 次级文字（次级灰显；两者合并省略到行宽内）。
                var titleClr = _item.IsHint ? PermissionPalette.TextTertiary : PermissionPalette.TextRowLabel;
                var subClr = PermissionPalette.TextTertiary;
                var title = _item.Title ?? "";
                var sub = _item.Subtitle ?? "";
                var titleSize = TextRenderer.MeasureText(title, TitleFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
                int avail = Width - x - RowPadH;
                int subW = 0;
                if (sub.Length > 0)
                {
                    subW = Math.Min(TextRenderer.MeasureText(sub, SubFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width,
                                    Math.Max(0, avail - titleSize.Width - TitleSubGap));
                }
                int titleMax = Math.Max(0, avail - (subW > 0 ? TitleSubGap + subW : 0));
                var titleRect = new Rectangle(x, 0, titleMax, Height);
                TextRenderer.DrawText(g, title, TitleFont, titleRect, titleClr,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                if (subW > 0)
                {
                    var subRect = new Rectangle(x + titleSize.Width + TitleSubGap, 0, subW, Height);
                    TextRenderer.DrawText(g, sub, SubFont, subRect, subClr,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                }
            }

            /// <summary>条目类型色：文件按 Title（文件名）扩展名、技能琥珀、命令 Accent。</summary>
            private static Color IconColorOf(CompletionItem item)
            {
                switch (item.Icon)
                {
                    case CompletionIcon.File:
                        return FileTypeColor(item.Title ?? "");
                    case CompletionIcon.Skill:
                        return SkillIconColor(PermissionPalette.IsDark);
                    case CompletionIcon.Command:
                        return CommandIconColor();
                    default:
                        return PermissionPalette.TextSecondary;
                }
            }

            private static string PathOf(CompletionIcon icon)
            {
                switch (icon)
                {
                    case CompletionIcon.Skill: return PathSkill;
                    case CompletionIcon.Command: return PathCommand;
                    default: return PathFile;
                }
            }
        }
    }
}

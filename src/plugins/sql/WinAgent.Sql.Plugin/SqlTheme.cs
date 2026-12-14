using System;
using System.Windows.Media;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 插件主题令牌表（宿主 SettingsTheme 的插件侧等价面，容器化 B 期）：成员名/类型与
    /// 原 WpfSettings 别名一一对应——四个 UI 文件仅换别名目标（using WpfSettings = ...SqlTheme）
    /// 即完成解耦。Apply 由 ISidePanePlugin.OnThemeChanged 原语驱动。
    ///
    /// 亮色=显式常量表（2026-10-29 用户裁定：按 VS Code Light Modern 重排配色）。旧实现用
    /// Blend(bg, White, keep) 比例推导，宿主四个面板底都接近白，推导结果四档面板全部塌到
    /// #E8E8EA↔#FBFBFC 的 1~2 级差里——层级根本看不出来。亮色改为照抄 VS Code 官方
    /// theme-defaults 的固定值：灰壳 #F8F8F8 包白卡 #FFFFFF + #E5E5E5 发丝线，不再随宿主
    /// 面板底漂移（宿主亮色面板底也是白系统灰，替换与否视觉一致）。暗色仍按宿主原语比例
    /// 推导（暗色下推导结果层次分明，且要跟随宿主深色主题色）。
    /// </summary>
    public static class SqlTheme
    {
        public static bool IsDark { get; private set; }

        public static Color Accent { get; private set; }
        public static Color AccentSoft { get; private set; }
        public static Brush AccentBrush { get; private set; }

        public static Brush TextPrimary { get; private set; }
        public static Brush TextSecondary { get; private set; }
        public static Brush TextTertiary { get; private set; }

        public static Brush CardBg { get; private set; }
        public static Brush SubWindowBg { get; private set; }
        public static Brush LeftPanelBg { get; private set; }
        public static Brush InputBg { get; private set; }
        /// <summary>工具条带底（页签/执行图标所在长条）。亮=#F8F8F8 灰壳，与卡片白形成上下
        /// 两段；暗=宿主底掺 2.5% 白（#2B2B2B 档，须比卡片 #373737 深）。</summary>
        public static Brush TabStripBg { get; private set; }
        /// <summary>非激活页签悬停底。亮=纯白（从灰壳里浮出，与激活页签同色但无顶条）；
        /// 暗=条带↔卡片各掺半。</summary>
        public static Brush TabHoverBg { get; private set; }
        /// <summary>页签交汇处分隔线（1px）。亮=#E5E5E5 发丝线；暗=白 20%。</summary>
        public static Brush TabSeparator { get; private set; }
        /// <summary>激活页签顶部强调条（VS Code 页签顶条同款）。</summary>
        public static Brush TabActiveBorderTop { get; private set; }

        public static Brush Divider { get; private set; }
        public static Brush CardBorder { get; private set; }
        public static Brush InputBorder { get; private set; }
        public static Brush InputBorderStrong { get; private set; }
        public static Brush DangerRed { get; private set; }
        public static Brush SuccessGreen { get; private set; }
        /// <summary>静态检查警告色（F6：覆盖层虚线/Gutter 圆点）。亮=#B45309（琥珀深）；
        /// 暗=#F59E0B（Dark+ 橙）。</summary>
        public static Brush Warning { get; private set; }

        // ── 列表/表格交互态（2026-10-29 起从"强调色淡底"改为 VS Code 中性灰底：
        // 强调色只留给真正的主操作，选中/悬停用灰阶，界面不再到处泛蓝）──
        /// <summary>列表项悬停底。亮=#F2F2F2；暗=宿主底掺 12% 白。</summary>
        public static Brush ListHover { get; private set; }
        /// <summary>列表项选中底（无焦点也保持可见的实心灰）。亮=#E8E8E8；暗=掺 18% 白。</summary>
        public static Brush ListSelected { get; private set; }
        /// <summary>表格表头底。亮=#F2F2F2；暗=掺 10% 白。</summary>
        public static Brush TableHeaderBg { get; private set; }

        // ── 编辑器专属 ──
        /// <summary>编辑器当前行高亮带（画在文字下层）。亮=#F8F8F8；暗=卡片掺 2% 白。
        /// 2026-11-08 用户裁定「当鼠标点击某一行时，该行的填充色现在太灰了，应该更淡」：
        /// 亮色旧 #F2F2F2（与白底差 13 阶）减到 #F8F8F8（差 7 阶），暗色 4%→2% 白——
        /// 当前行只是位置提示，不能读成一整条灰色选中行。</summary>
        public static Brush LineHighlight { get; private set; }
        /// <summary>行号常规色（VS Code 同款低对比灰）。亮=#6E7681；暗=正文三级灰。</summary>
        public static Brush LineNumber { get; private set; }
        /// <summary>光标所在行号（VS Code 的深靛蓝，不用强调蓝——行号是位置提示不是操作）。</summary>
        public static Brush LineNumberActive { get; private set; }
        /// <summary>文本选中底（VS Code editor.selectionBackground）。亮=#ADD6FF；暗=#264F78。</summary>
        public static Brush SelectionBg { get; private set; }
        /// <summary>树/缩进引导线。亮=#D8D8D8；暗=三级灰掺卡片底。</summary>
        public static Brush GuideLine { get; private set; }

        // ── 语法高亮色板（2026-11-04 SSMS 复刻）：亮色=MS Learn《Color Coding in Query Editors》
        // 默认表（关键字蓝/注释绿/串暗红/系统函数品红/系统对象绿/系统存储过程栗/运算符深灰），
        // 暗色=同色相降饱和适配 Dark+ 底。SSMS 不单独着色数字/括号名/系统类型——三 token
        // 直接引用 TextPrimary（同一引用，渲染层跳过重复刷色，切主题随正文色走）──
        /// <summary>关键字。亮=#0000FF（SSMS Keyword 蓝）；暗=#569CD6（Dark+ 蓝）。</summary>
        public static Brush HighlightKeyword { get; private set; }
        /// <summary>注释。亮=#008000；暗=#6A9955。</summary>
        public static Brush HighlightComment { get; private set; }
        /// <summary>字符串。亮=#A31515（SSMS 暗红）；暗=#CE9178。</summary>
        public static Brush HighlightString { get; private set; }
        /// <summary>系统函数与 @@ 变量。亮=#FF00FF（SSMS 品红）；暗=#DC8AFF。</summary>
        public static Brush HighlightSysFunc { get; private set; }
        /// <summary>sys./INFORMATION_SCHEMA. 架构与对象段。亮=#008000（SSMS 绿）；暗=#57C785。</summary>
        public static Brush HighlightSysObject { get; private set; }
        /// <summary>sp_/xp_ 系统存储过程。亮=#800000（SSMS 栗）；暗=#D16969。</summary>
        public static Brush HighlightSysProc { get; private set; }
        /// <summary>运算符（符号与 AND/OR/NOT 等逻辑词）。亮=#808080（SSMS 深灰）；暗=#A6A6B0。</summary>
        public static Brush HighlightOp { get; private set; }
        /// <summary>数字。SSMS 不着色 → 正文色。</summary>
        public static Brush HighlightNumber { get; private set; }
        /// <summary>[括号名]/"双引号名"。SSMS 不着色 → 正文色。</summary>
        public static Brush HighlightBracketId { get; private set; }
        /// <summary>系统类型（INT/NVARCHAR…）。SSMS 不着色 → 正文色。</summary>
        public static Brush HighlightType { get; private set; }
        public static Brush GhostGray { get; private set; }

        /// <summary>首刷前不裸奔：默认即亮色表（字段初始化的替代——单一真源）。</summary>
        static SqlTheme() { ApplyLight(); }

        /// <summary>按宿主主题原语重算全部令牌（幂等；UI 线程）。</summary>
        public static void Apply(bool dark, string accentHex, string panelBgHex, string textPrimaryHex)
        {
            if (dark) ApplyDark(accentHex, panelBgHex, textPrimaryHex);
            else ApplyLight();
        }

        /// <summary>亮色显式表（VS Code Light Modern）——不读宿主原语，四档面板/发丝线固定。</summary>
        private static void ApplyLight()
        {
            IsDark = false;
            Accent = Color.FromRgb(0x00, 0x5F, 0xB8);
            AccentSoft = Color.FromArgb(0x1F, Accent.R, Accent.G, Accent.B);
            AccentBrush = B(Accent);
            TextPrimary = B(0x3B, 0x3B, 0x3B);
            TextSecondary = B(0x61, 0x61, 0x61);
            TextTertiary = B(0x76, 0x76, 0x76);
            CardBg = B(0xFF, 0xFF, 0xFF);
            SubWindowBg = B(0xF8, 0xF8, 0xF8);
            LeftPanelBg = B(0xF8, 0xF8, 0xF8);
            InputBg = B(0xFF, 0xFF, 0xFF);
            TabStripBg = B(0xF8, 0xF8, 0xF8);
            TabHoverBg = B(0xFF, 0xFF, 0xFF);
            TabSeparator = B(0xE5, 0xE5, 0xE5);
            TabActiveBorderTop = AccentBrush;
            Divider = B(0xE5, 0xE5, 0xE5);
            CardBorder = B(0xE5, 0xE5, 0xE5);
            InputBorder = B(0xCE, 0xCE, 0xCE);
            InputBorderStrong = B(0xCE, 0xCE, 0xCE);
            DangerRed = B(0xCD, 0x31, 0x31);
            SuccessGreen = B(0x1A, 0x7F, 0x37);
            Warning = B(0xB4, 0x53, 0x09);
            ListHover = B(0xF2, 0xF2, 0xF2);
            ListSelected = B(0xE8, 0xE8, 0xE8);
            TableHeaderBg = B(0xF2, 0xF2, 0xF2);
            LineHighlight = B(0xF8, 0xF8, 0xF8);
            LineNumber = B(0x6E, 0x76, 0x81);
            LineNumberActive = B(0x17, 0x11, 0x84);
            SelectionBg = B(0xAD, 0xD6, 0xFF);
            GuideLine = B(0xD8, 0xD8, 0xD8);
            HighlightKeyword = B(0x00, 0x00, 0xFF);
            HighlightComment = B(0x00, 0x80, 0x00);
            HighlightString = B(0xA3, 0x15, 0x15);
            HighlightSysFunc = B(0xFF, 0x00, 0xFF);
            HighlightSysObject = B(0x00, 0x80, 0x00);
            HighlightSysProc = B(0x80, 0x00, 0x00);
            HighlightOp = B(0x80, 0x80, 0x80);
            HighlightNumber = TextPrimary;
            HighlightBracketId = TextPrimary;
            HighlightType = TextPrimary;
            GhostGray = Freeze(new SolidColorBrush(Color.FromArgb(0x8A, 0x8A, 0x88, 0x86)));
        }

        /// <summary>暗色推导表（沿用既有比例式；层次在暗底下本就分明，并跟随宿主深色主题色）。</summary>
        private static void ApplyDark(string accentHex, string panelBgHex, string textPrimaryHex)
        {
            IsDark = true;
            var accent = Parse(accentHex) ?? Color.FromRgb(0x35, 0x84, 0xE4);
            var bg = Parse(panelBgHex) ?? Color.FromRgb(0x26, 0x26, 0x26);
            var text = Parse(textPrimaryHex) ?? Color.FromRgb(0xE8, 0xE8, 0xEC);

            Accent = accent;
            AccentSoft = Color.FromArgb(0x30, accent.R, accent.G, accent.B);
            AccentBrush = B(accent);
            TextPrimary = B(text);
            var secondary = Blend(text, bg, 0.62);
            var tertiary = Blend(text, bg, 0.45);
            TextSecondary = B(secondary);
            TextTertiary = B(tertiary);
            // 卡片=向面板底掺 8% 白（keep=底色保留比重——2026-10-25 用户实录暗黑下编辑/结果区
            // 近白：旧代码把掺白比例 0.08 传成 keep，底色只留 8%、白占 92% → #EEEEEE）
            var card = Blend(bg, Colors.White, 0.92);
            CardBg = B(card);
            SubWindowBg = B(bg);
            LeftPanelBg = B(Blend(bg, Colors.White, 0.95));
            InputBg = B(Blend(bg, Colors.White, 0.90));
            // 工具条带=底色掺 2.5% 白（#2B2B2B 档——卡片是掺 8% 白的 #373737，条带须比它深）；
            // 页签悬停底=条带↔卡片各掺半（#313131 档）
            var strip = Blend(bg, Colors.White, 0.975);
            TabStripBg = B(strip);
            TabHoverBg = B(Blend(strip, card, 0.5));
            TabSeparator = B(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
            TabActiveBorderTop = AccentBrush;
            Divider = B(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            CardBorder = B(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
            InputBorder = CardBorder;
            InputBorderStrong = B(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
            DangerRed = B(0xFF, 0x8A, 0x7A);
            SuccessGreen = B(0x3F, 0xB9, 0x50);
            Warning = B(0xF5, 0x9E, 0x0B);
            ListHover = B(Blend(bg, Colors.White, 0.88));
            ListSelected = B(Blend(bg, Colors.White, 0.82));
            TableHeaderBg = B(Blend(bg, Colors.White, 0.90));
            LineHighlight = B(Blend(card, Colors.White, 0.98));
            LineNumber = B(tertiary);
            LineNumberActive = B(text);
            SelectionBg = B(0x26, 0x4F, 0x78);
            GuideLine = B(Blend(card, tertiary, 0.45));

            // 语法高亮：SSMS 色相同相降饱和适配 Dark+ 底（蓝/绿/赭三主色沿用 Dark+ 官方值，
            // 新增四类=SSMS 品红/绿/栗/灰的暗底可读版；数字/括号名/类型仍=正文色）
            HighlightKeyword = B(0x56, 0x9C, 0xD6);
            HighlightComment = B(0x6A, 0x99, 0x55);
            HighlightString = B(0xCE, 0x91, 0x78);
            HighlightSysFunc = B(0xDC, 0x8A, 0xFF);
            HighlightSysObject = B(0x57, 0xC7, 0x85);
            HighlightSysProc = B(0xD1, 0x69, 0x69);
            HighlightOp = B(0xA6, 0xA6, 0xB0);
            HighlightNumber = TextPrimary;
            HighlightBracketId = TextPrimary;
            HighlightType = TextPrimary;
            GhostGray = Freeze(new SolidColorBrush(Color.FromArgb(0x90, 0x9A, 0xA8, 0xC0)));
        }

        private static Brush B(byte r, byte g, byte b) => B(Color.FromRgb(r, g, b));

        private static Brush B(Color c) => Freeze(new SolidColorBrush(c));

        private static Brush Freeze(Brush b)
        {
            if (b is SolidColorBrush scb && !scb.IsFrozen) scb.Freeze();
            return b;
        }

        private static Color? Parse(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return null;
            try
            {
                hex = hex.TrimStart('#');
                if (hex.Length == 6)
                    return Color.FromRgb(Convert.ToByte(hex.Substring(0, 2), 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16));
            }
            catch { }
            return null;
        }

        /// <summary>线性混合：keep=前色保留比重。</summary>
        private static Color Blend(Color front, Color back, double keep)
        {
            return Color.FromRgb(
                (byte)Math.Round(front.R * keep + back.R * (1 - keep)),
                (byte)Math.Round(front.G * keep + back.G * (1 - keep)),
                (byte)Math.Round(front.B * keep + back.B * (1 - keep)));
        }
    }
}

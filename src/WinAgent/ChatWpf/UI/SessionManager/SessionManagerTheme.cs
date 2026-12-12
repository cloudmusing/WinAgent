using System.Windows;
using System.Windows.Media;
using WinAgent.Core.Services;

namespace WinAgent.ChatWpf.UI.SessionManager
{
    /// <summary>
    /// 会话管理窗主题令牌（会话管理 P2）。精简令牌集复制方案（审核 A P1-3 允许的选项 b）：
    /// DialogTheme/SettingsTheme 在 旧插件工程 程序集，ChatWpf 引用方向不可达——本类为独立精简集，
    /// 深浅双套，Init 由宿主（ChatPane）按 ThemeUtils.IsDarkHex 结果注入；主题单源化列后续优化。
    /// kind 颜色对复刻 dsh TrajectoryTable 设计令牌（与退役前 WinForms 轨迹窗同款色值）。
    /// </summary>
    public static class SessionManagerTheme
    {
        public static bool IsDark { get; private set; }

        public static Brush Bg { get; private set; }
        public static Brush Panel { get; private set; }
        public static Brush Border { get; private set; }
        public static Brush Text1 { get; private set; }
        public static Brush Text2 { get; private set; }
        public static Brush Text3 { get; private set; }
        public static Brush Accent { get; private set; }
        public static Brush HoverBg { get; private set; }
        public static Brush Error { get; private set; }
        public static Brush TurnBadgeBg { get; private set; }
        public static Brush RowBorder { get; private set; }

        private static readonly System.Collections.Generic.Dictionary<TraceStepKind, Brush> KindFgMap
            = new System.Collections.Generic.Dictionary<TraceStepKind, Brush>();
        private static readonly System.Collections.Generic.Dictionary<TraceStepKind, Brush> KindBgMap
            = new System.Collections.Generic.Dictionary<TraceStepKind, Brush>();

        public static void Init(bool dark)
        {
            IsDark = dark;
            Bg = new SolidColorBrush(dark ? Color.FromRgb(0x26, 0x26, 0x2E) : Color.FromRgb(0xFF, 0xFF, 0xFF));
            Panel = new SolidColorBrush(dark ? Color.FromRgb(0x1F, 0x1F, 0x27) : Color.FromRgb(0xF7, 0xF8, 0xFA));
            Border = new SolidColorBrush(dark ? Color.FromRgb(0x3A, 0x3A, 0x44) : Color.FromRgb(0xDD, 0xDD, 0xE2));
            Text1 = new SolidColorBrush(dark ? Color.FromRgb(0xE8, 0xE8, 0xEC) : Color.FromRgb(0x1F, 0x23, 0x28));
            Text2 = new SolidColorBrush(dark ? Color.FromRgb(0xA8, 0xAD, 0xB5) : Color.FromRgb(0x57, 0x60, 0x6A));
            Text3 = new SolidColorBrush(dark ? Color.FromRgb(0x77, 0x7E, 0x88) : Color.FromRgb(0x8B, 0x93, 0x9C));
            Accent = new SolidColorBrush(dark ? Color.FromRgb(0x6C, 0x9B, 0xF2) : Color.FromRgb(0x41, 0x76, 0xE6));
            HoverBg = new SolidColorBrush(dark ? Color.FromRgb(0x31, 0x31, 0x3B) : Color.FromRgb(0xF0, 0xF2, 0xF6));
            Error = new SolidColorBrush(dark ? Color.FromRgb(0xFF, 0x6B, 0x66) : Color.FromRgb(0xEC, 0x13, 0x13));
            TurnBadgeBg = new SolidColorBrush(dark ? Color.FromRgb(0x2A, 0x2D, 0x33) : Color.FromRgb(0xEA, 0xEC, 0xF0));
            RowBorder = new SolidColorBrush(dark ? Color.FromRgb(0x33, 0x33, 0x3D) : Color.FromRgb(0xE9, 0xEB, 0xEF));

            KindFgMap.Clear();
            KindBgMap.Clear();
            void Add(TraceStepKind k, Color fg, Color bg)
            {
                KindFgMap[k] = new SolidColorBrush(fg);
                KindBgMap[k] = new SolidColorBrush(bg);
            }
            if (dark)
            {
                Add(TraceStepKind.User, Color.FromRgb(0x8A, 0xB4, 0xF8), Color.FromRgb(0x23, 0x2C, 0x42));
                Add(TraceStepKind.Context, Color.FromRgb(0x4A, 0xDE, 0x80), Color.FromRgb(0x14, 0x30, 0x1F));
                Add(TraceStepKind.Tool, Color.FromRgb(0xE8, 0xA4, 0x4E), Color.FromRgb(0x3A, 0x2E, 0x1C));
                Add(TraceStepKind.Subtool, Color.FromRgb(0xB9, 0x8F, 0x55), Color.FromRgb(0x2E, 0x27, 0x18));
                Add(TraceStepKind.Message, Color.FromRgb(0x9D, 0x8C, 0xFF), Color.FromRgb(0x2B, 0x27, 0x40));
                Add(TraceStepKind.System, Color.FromRgb(0x9A, 0xA4, 0xAF), Color.FromRgb(0x26, 0x28, 0x2C));
                Add(TraceStepKind.Compacted, Color.FromRgb(0x9A, 0xA4, 0xAF), Color.FromRgb(0x26, 0x28, 0x2C));
            }
            else
            {
                Add(TraceStepKind.User, Color.FromRgb(0x41, 0x76, 0xE6), Color.FromRgb(0xE4, 0xED, 0xFD));
                Add(TraceStepKind.Context, Color.FromRgb(0x16, 0xA3, 0x4A), Color.FromRgb(0xE6, 0xFA, 0xED));
                Add(TraceStepKind.Tool, Color.FromRgb(0xDD, 0x86, 0x29), Color.FromRgb(0xFE, 0xF5, 0xE7));
                Add(TraceStepKind.Subtool, Color.FromRgb(0xB0, 0x7E, 0x45), Color.FromRgb(0xFB, 0xF6, 0xEE));
                Add(TraceStepKind.Message, Color.FromRgb(0x6B, 0x5A, 0xE0), Color.FromRgb(0xEC, 0xEA, 0xFB));
                Add(TraceStepKind.System, Color.FromRgb(0x57, 0x60, 0x6A), Color.FromRgb(0xEB, 0xED, 0xF0));
                Add(TraceStepKind.Compacted, Color.FromRgb(0x57, 0x60, 0x6A), Color.FromRgb(0xEB, 0xED, 0xF0));
            }
            foreach (var b in new[] { Bg, Panel, Border, Text1, Text2, Text3, Accent, HoverBg, Error, TurnBadgeBg, RowBorder })
                b.Freeze();
            foreach (var b in KindFgMap.Values) b.Freeze();
            foreach (var b in KindBgMap.Values) b.Freeze();
        }

        public static Brush KindFg(TraceStepKind kind) => KindFgMap.TryGetValue(kind, out var b) ? b : Text2;
        public static Brush KindBg(TraceStepKind kind) => KindBgMap.TryGetValue(kind, out var b) ? b : Panel;
    }
}

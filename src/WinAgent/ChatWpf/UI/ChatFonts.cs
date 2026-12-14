using System;
using System.Windows.Media;

namespace WinAgent.ChatWpf.UI
{
    /// <summary>
    /// Centralised font definitions for the chat UI.
    ///
    /// WPF FontFamily accepts a comma-separated fallback list: when a glyph is
    /// missing in the first family, WPF walks the list and renders the character
    /// from the first family that has it. Listing <c>Segoe UI Emoji</c> and
    /// <c>Segoe UI Symbol</c> after <c>Microsoft YaHei</c> is what gives emoji
    /// and symbol characters (arrows, circled digits, etc.) real glyphs instead
    /// of "tofu" boxes.
    /// </summary>
    internal static class ChatFonts
    {
        /// <summary>
        /// Default UI font with emoji/symbol fallback. Use for body text and
        /// as the FlowDocument base font.
        /// </summary>
        public static readonly FontFamily Body = new FontFamily(
            "Microsoft YaHei, Segoe UI Emoji, Segoe UI Symbol, Segoe UI");

        /// <summary>
        /// Font for emoji/symbol runs. Segoe UI Emoji goes first so multi-char
        /// sequences like keycaps (1️⃣ = '1' + VS16 + combining keycap) get
        /// shaped by the font's own GSUB table. When the base FlowDocument
        /// font is YaHei, the keycap chars attach to a YaHei '1' which has no
        /// combining form, so the combining keycap renders as a tofu box.
        /// </summary>
        public static readonly FontFamily EmojiRun = new FontFamily(
            "Segoe UI Emoji, Segoe UI Symbol, Microsoft YaHei");

        /// <summary>
        /// Monospace font for code, with the same emoji/symbol fallback so
        /// symbols inside code blocks still render.
        /// 2026-10-04：改为内嵌组合字体 WinAgentCode.CompositeFont——原
        /// "Consolas, Segoe UI Symbol" 回退串的行距度量取首家族（Consolas
        /// LineSpacing=1.171em），工具/结果框里的中文行贴死（用户反馈"行文字
        /// 贴太紧"）。组合字体显式 LineSpacing=1.32（与正文雅黑一致）并把 CJK
        /// 映射到雅黑。TextBox 没有 LineHeight 属性，组合字体度量是唯一能放宽
        /// 这些框行距的机制。解析失败（资源缺失等）回落旧回退串，行为不变。
        /// </summary>
        public static readonly FontFamily Code = CreateCodeFont();

        private static FontFamily CreateCodeFont()
        {
            try
            {
                // 组合字体必须用 FontFamily(baseUri, "./#族名") 两参形式——单串
                // "uri#族名" 在 .NET Framework 4.8 下静默失败（字体不解析、度量回落
                // 默认值，2026-10-04 探针实证）。程序集限定（;component）保证测试
                // 驱动/独立宿主以别的 exe 为入口时也能命中资源。
                var f = new FontFamily(new Uri(
                    "pack://application:,,,/WinAgent;component/Resources/fonts/WinAgentCode.CompositeFont", UriKind.Absolute),
                    "./#WinAgent Code");
                // 提前触碰度量：pack URI/资源有问题在这里抛或回落默认度量，回落旧串。
                if (Math.Abs(f.LineSpacing - 1.32) > 0.01) throw new InvalidOperationException(
                    "composite font unresolved, LineSpacing=" + f.LineSpacing);
                return f;
            }
            catch
            {
                return new FontFamily("Consolas, Segoe UI Symbol");
            }
        }

        /// <summary>
        /// Excel brand green. Emoji are drawn monochrome on .NET Framework 4.x
        /// (no COLR support), so we tint them with this colour to look
        /// intentional instead of washed-out black/grey.
        /// Freeze（Tab化调研坑2）：static 共享笔刷需跨线程（会话管理窗独立 STA 线程复用渲染）。
        /// </summary>
        public static readonly Color EmojiColor = Color.FromRgb(0x21, 0x73, 0x46);

        public static readonly Brush EmojiBrush = CreateFrozen(EmojiColor);

        private static Brush CreateFrozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }
}


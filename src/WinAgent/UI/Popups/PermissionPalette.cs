using System;
using System.Drawing;


namespace WinAgent.UI
{
    /// <summary>
    /// 权限弹窗 / 历史会话 / 模型选择器 / 隐私级别 统一调色板（浅/暗双套）。
    /// 暗色判定口径与 <see cref="ApplePopupBase"/> 一致：按聊天面板底色(PanelBg)亮度。
    /// 各弹窗构造时调用 <see cref="Init"/>（幂等），之后按 IsDark 取对应色值。
    /// </summary>
    public static class PermissionPalette
    {
        public static bool IsDark { get; private set; }

        /// <summary>
        /// 读取配置判定暗色主题。每次调用都按当前配置重新判定——弹窗每次打开时构造，
        /// 用户在设置页切换明暗主题后无需重启应用，弹窗调色板即跟随（ConfigStore.Load
        /// 自带 JSON 缓存，重判开销可忽略）。曾有 _initialized 首次锁定缓存，导致
        /// 同会话内切换主题后弹窗卡在旧主题（外壳暗、内容白的混合态）。
        /// </summary>
        public static void Init()
        {
            try
            {
                var cfg = WinAgent.Configuration.ConfigStore.Load();
                IsDark = ThemeUtils.IsDarkHex(cfg?.PanelBg, Color.White);
            }
            catch { IsDark = false; }
        }

        // ── 顶栏 ──
        private static readonly Color LightHeaderBg = ColorTranslator.FromHtml("#1F2937");
        private static readonly Color DarkHeaderBg = ColorTranslator.FromHtml("#111827");
        public static Color HeaderBg => IsDark ? DarkHeaderBg : LightHeaderBg;
        public static readonly Color HeaderIcon = ColorTranslator.FromHtml("#60A5FA");

        // ── 卡片 ──
        private static readonly Color LightCardBg = Color.White;
        private static readonly Color DarkCardBg = ColorTranslator.FromHtml("#26262E");
        public static Color CardBg => IsDark ? DarkCardBg : LightCardBg;

        private static readonly Color LightCardBorder = ColorTranslator.FromHtml("#E2E8F0");
        private static readonly Color DarkCardBorder = ColorTranslator.FromHtml("#3A3A44");
        public static Color CardBorder => IsDark ? DarkCardBorder : LightCardBorder;

        // ── 文字 ──
        private static readonly Color LightTextPrimary = ColorTranslator.FromHtml("#111827");
        private static readonly Color DarkTextPrimary = ColorTranslator.FromHtml("#E8E8EC");
        public static Color TextPrimary => IsDark ? DarkTextPrimary : LightTextPrimary;

        private static readonly Color LightTextSecondary = ColorTranslator.FromHtml("#6B7280");
        private static readonly Color DarkTextSecondary = ColorTranslator.FromHtml("#A0A0A8");
        public static Color TextSecondary => IsDark ? DarkTextSecondary : LightTextSecondary;

        private static readonly Color LightTextRowLabel = ColorTranslator.FromHtml("#374151");
        private static readonly Color DarkTextRowLabel = ColorTranslator.FromHtml("#D0D0D6");
        public static Color TextRowLabel => IsDark ? DarkTextRowLabel : LightTextRowLabel;

        private static readonly Color LightTextTertiary = ColorTranslator.FromHtml("#9CA3AF");
        private static readonly Color DarkTextTertiary = ColorTranslator.FromHtml("#8A8A92");
        public static Color TextTertiary => IsDark ? DarkTextTertiary : LightTextTertiary;

        // ── 边框 / 分隔 ──
        private static readonly Color LightBorderDark = ColorTranslator.FromHtml("#CBD5E1");
        private static readonly Color DarkBorderDark = ColorTranslator.FromHtml("#4A4A54");
        public static Color BorderDark => IsDark ? DarkBorderDark : LightBorderDark;

        private static readonly Color LightBorderSoft = ColorTranslator.FromHtml("#D1D5DB");
        private static readonly Color DarkBorderSoft = ColorTranslator.FromHtml("#3A3A44");
        public static Color BorderSoft => IsDark ? DarkBorderSoft : LightBorderSoft;

        // ── 强调 / hover ──
        private static readonly Color LightAccent = ColorTranslator.FromHtml("#2563EB");
        private static readonly Color DarkAccent = ColorTranslator.FromHtml("#60A5FA");
        public static Color Accent => IsDark ? DarkAccent : LightAccent;

        private static readonly Color LightHoverBg = ColorTranslator.FromHtml("#E2E8F0");
        private static readonly Color DarkHoverBg = ColorTranslator.FromHtml("#33333D");
        public static Color HoverBg => IsDark ? DarkHoverBg : LightHoverBg;

        private static readonly Color LightHoverBar = ColorTranslator.FromHtml("#93C5FD");
        private static readonly Color DarkHoverBar = ColorTranslator.FromHtml("#60A5FA");
        public static Color HoverBar => IsDark ? DarkHoverBar : LightHoverBar;

        private static readonly Color LightSelectedBg = ColorTranslator.FromHtml("#E0F2FE");
        private static readonly Color DarkSelectedBg = ColorTranslator.FromHtml("#1E3A5F");
        public static Color SelectedBg => IsDark ? DarkSelectedBg : LightSelectedBg;

        private static readonly Color LightButtonHoverText = ColorTranslator.FromHtml("#1D4ED8");
        private static readonly Color DarkButtonHoverText = ColorTranslator.FromHtml("#60A5FA");
        public static Color ButtonHoverText => IsDark ? DarkButtonHoverText : LightButtonHoverText;

        // ── 其他 ──
        private static readonly Color LightCodeBg = Color.White;
        private static readonly Color DarkCodeBg = ColorTranslator.FromHtml("#1C1C22");
        public static Color CodeBg => IsDark ? DarkCodeBg : LightCodeBg;

        private static readonly Color LightTrackFooterBg = ColorTranslator.FromHtml("#E3E3E8");
        private static readonly Color DarkTrackFooterBg = ColorTranslator.FromHtml("#33333D");
        public static Color TrackFooterBg => IsDark ? DarkTrackFooterBg : LightTrackFooterBg;

        private static readonly Color LightTrackColor = ColorTranslator.FromHtml("#B8B8C2");
        private static readonly Color DarkTrackColor = ColorTranslator.FromHtml("#70707A");
        public static Color TrackColor => IsDark ? DarkTrackColor : LightTrackColor;

        public static Color CheckColor => Accent;

        public static readonly Color AccentSoft = ColorTranslator.FromHtml("#60A5FA");

        // ── iOS 分组列表（历史/模型弹窗 2026-09-28 改版：方案 02）──
        // systemGroupedBackground（弹窗底）+ secondarySystemGroupedBackground（卡片），
        // 暗色按 iOS 惯例用纯黑底 + #1C1C1E 卡片。
        private static readonly Color LightGroupedBg = ColorTranslator.FromHtml("#F2F2F7");
        private static readonly Color DarkGroupedBg = Color.Black;
        public static Color GroupedBg => IsDark ? DarkGroupedBg : LightGroupedBg;

        private static readonly Color LightGroupedCard = Color.White;
        private static readonly Color DarkGroupedCard = ColorTranslator.FromHtml("#1C1C1E");
        public static Color GroupedCardBg => IsDark ? DarkGroupedCard : LightGroupedCard;

        private static readonly Color LightGroupedHeader = ColorTranslator.FromHtml("#6D6D78");
        private static readonly Color DarkGroupedHeader = ColorTranslator.FromHtml("#8E8E93");
        public static Color GroupedHeaderText => IsDark ? DarkGroupedHeader : LightGroupedHeader;

        private static readonly Color LightGroupedSeparator = ColorTranslator.FromHtml("#E5E5EA");
        private static readonly Color DarkGroupedSeparator = ColorTranslator.FromHtml("#38383A");
        public static Color GroupedSeparator => IsDark ? DarkGroupedSeparator : LightGroupedSeparator;

        private static readonly Color LightGroupedHover = ColorTranslator.FromHtml("#E9E9EE");
        private static readonly Color DarkGroupedHover = ColorTranslator.FromHtml("#2C2C2E");
        public static Color GroupedHoverBg => IsDark ? DarkGroupedHover : LightGroupedHover;

        private static readonly Color LightGroupedTime = ColorTranslator.FromHtml("#8E8E93");
        private static readonly Color DarkGroupedTime = ColorTranslator.FromHtml("#98989E");
        public static Color GroupedTimeText => IsDark ? DarkGroupedTime : LightGroupedTime;

        private static readonly Color LightGroupedChevron = ColorTranslator.FromHtml("#C7C7CC");
        private static readonly Color DarkGroupedChevron = ColorTranslator.FromHtml("#48484A");
        public static Color GroupedChevron => IsDark ? DarkGroupedChevron : LightGroupedChevron;
    }
}

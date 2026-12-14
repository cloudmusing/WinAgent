using System;
using System.Drawing;

namespace WinAgent.UI
{
    /// <summary>
    /// 主题亮度工具：按背景色亮度判定暗色主题，供聊天消息区(WPF)与输入面板(WinForms)
    /// 统一选择明/暗文字色。与 ChatHostControl 滚动条滑块的 luminance 判定口径一致
    /// (0.299R+0.587G+0.114B &lt; 128 = 暗色)。
    /// </summary>
    internal static class ThemeUtils
    {
        public static double Luminance(Color c)
            => (c.R * 0.299) + (c.G * 0.587) + (c.B * 0.114);

        public static bool IsDark(Color c) => Luminance(c) < 128;

        /// <summary>解析 #RRGGBB（或 #AARRGGBB）为 Color；非法/空返回 fallback。</summary>
        public static Color ParseHex(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            try { return ColorTranslator.FromHtml(hex.Trim()); }
            catch { return fallback; }
        }

        public static bool IsDarkHex(string hex, Color fallback)
            => IsDark(ParseHex(hex, fallback));
    }
}

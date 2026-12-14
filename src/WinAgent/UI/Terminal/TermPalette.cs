using System;
using System.Drawing;

namespace WinAgent.UI.Terminal
{
    /// <summary>xterm 256 色板 + 颜色解析（默认色/索引色/真彩 + 变亮变暗）。
    /// 前 16 色明暗双套（2026-10-21 用户：亮色模式下 git 命令的亮黄 #FFFF90 在浅底上发白
    /// 看不清）——SetLight 切换；16-231 立方与 232-255 灰阶明暗通用（shell 输出几乎只用前 16）。</summary>
    public static class TermPalette
    {
        // 暗底一套（既有）+ 亮底一套（高亮度色整体压暗，参照主流浅色终端方案口径）。
        // 声明须在 Table 之前——静态字段按声明序初始化，Build() 引用 BasicDark。
        private static readonly int[][] BasicDark =
        {
            new[]{0x12,0x12,0x12}, new[]{0xE0,0x50,0x50}, new[]{0x50,0xD0,0x50}, new[]{0xE6,0xDC,0x5A},
            new[]{0x5A,0x96,0xF0}, new[]{0xDC,0x78,0xDC}, new[]{0x50,0xC8,0xC8}, new[]{0xCC,0xCC,0xCC},
            new[]{0x60,0x60,0x60}, new[]{0xFF,0x80,0x80}, new[]{0x70,0xFF,0x70}, new[]{0xFF,0xFF,0x90},
            new[]{0x80,0xB8,0xFF}, new[]{0xFF,0xA0,0xFF}, new[]{0x90,0xFF,0xFF}, new[]{0xFF,0xFF,0xFF},
        };
        private static readonly int[][] BasicLight =
        {
            new[]{0x26,0x26,0x26}, new[]{0xC5,0x2F,0x2A}, new[]{0x1A,0x7F,0x37}, new[]{0xB0,0x83,0x0A},
            new[]{0x05,0x51,0xA5}, new[]{0x8A,0x51,0xC2}, new[]{0x0E,0x8A,0xB8}, new[]{0x3F,0x3F,0x3F},
            new[]{0x76,0x76,0x76}, new[]{0xCD,0x31,0x31}, new[]{0x14,0x8A,0x14}, new[]{0xC4,0x91,0x0C},
            new[]{0x2F,0x6F,0xD0}, new[]{0xA0,0x55,0xD9}, new[]{0x0F,0x9E,0xB5}, new[]{0x26,0x26,0x26},
        };
        private static readonly Color[] Table = Build();

        /// <summary>切换前 16 基本色的明暗套（画布 ApplyTheme 调用；已有内容在下次重绘时按新表解析）。</summary>
        public static void SetLight(bool light)
        {
            var basic = light ? BasicLight : BasicDark;
            for (int i = 0; i < 16; i++)
                Table[i] = Color.FromArgb(0xFF, basic[i][0], basic[i][1], basic[i][2]);
        }

        public static Color Resolve(int code, Color fallback)
        {
            if (code == TermColor.Default || code < 0) return fallback;
            if (TermColor.IsRgb(code)) return Color.FromArgb(TermColor.R(code), TermColor.G(code), TermColor.B(code));
            if (code < 256) return Table[code];
            return fallback;
        }

        /// <summary>朝白/黑混合（用于 faint / 高亮微调）。</summary>
        public static Color Blend(Color c, Color target, double t)
        {
            if (t <= 0) return c;
            if (t > 1) t = 1;
            int r = (int)(c.R + (target.R - c.R) * t);
            int g = (int)(c.G + (target.G - c.G) * t);
            int b = (int)(c.B + (target.B - c.B) * t);
            return Color.FromArgb(Clamp(r), Clamp(g), Clamp(b));
        }

        public static Color Dim(Color c) { return Blend(c, Color.Black, 0.42); }

        private static int Clamp(int v) { return v < 0 ? 0 : (v > 255 ? 255 : v); }

        private static Color[] Build()
        {
            var t = new Color[256];
            // 0-15：初始按暗底表（SetLight 可换亮色套）
            var basic = BasicDark;
            for (int i = 0; i < 16; i++)
                t[i] = Color.FromArgb(0xFF, basic[i][0], basic[i][1], basic[i][2]);

            // 16-231：6×6×6 立方
            int[] lv = { 0, 95, 135, 175, 215, 255 };
            int idx = 16;
            for (int r = 0; r < 6; r++)
                for (int g = 0; g < 6; g++)
                    for (int b = 0; b < 6; b++)
                        t[idx++] = Color.FromArgb(0xFF, lv[r], lv[g], lv[b]);

            // 232-255：灰阶
            for (int i = 0; i < 24; i++)
            {
                int v = 8 + i * 10;
                t[232 + i] = Color.FromArgb(0xFF, v, v, v);
            }
            return t;
        }
    }
}

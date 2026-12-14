using System;

namespace WinAgent.Core.Configuration
{
    /// <summary>
    /// 上下文 token 数与「数字+K/M 单位」表单形态的互转（2026-09-15 修订）。
    /// 规则：整百万 → N M；≥1000 的一律 → N K（**非整千如目录常见的 1048576/262144/32768
    /// 也换算为 数字+K，向下取整**——窗口预算宁少勿超，损失 <1000 token）；
    /// <1000 保持原数无单位。副作用说明：编辑既有条目时 32768 显示为 32K，
    /// 原样保存会固化为 32000（<1% 保守漂移，可接受）。
    /// </summary>
    public static class ContextTokenFormat
    {
        public static void Split(int tokens, out int num, out string unit)
        {
            num = 0;
            unit = "";
            if (tokens <= 0) return;
            if (tokens >= 1000000 && tokens % 1000000 == 0)
            {
                num = tokens / 1000000;
                unit = "M";
            }
            else if (tokens >= 1000)
            {
                num = tokens / 1000; // 向下取整到 K
                unit = "K";
            }
            else
            {
                num = tokens;
            }
        }

        public static int Combine(int num, string unit)
        {
            if (num <= 0) return 0;
            var normalizedUnit = (unit ?? string.Empty).Trim().ToUpperInvariant();
            long tokens;
            if (normalizedUnit == "K") tokens = (long)num * 1000;
            else if (normalizedUnit == "M") tokens = (long)num * 1000000;
            else tokens = num;
            return tokens > int.MaxValue ? int.MaxValue : (int)tokens;
        }
    }
}

using System.Collections.Generic;
using System.Globalization;

namespace WinAgent.Core.Agent
{
    /// <summary>统计行标签集（跟随 UI 语言注入；默认英文。技术缩写 TTFT/t/s/K/M 不翻译）。</summary>
    public sealed class RunMetricsLabels
    {
        public string Ttft = "TTFT";
        public string Avg = "avg";
        public string Tools = "tools";
        public string Think = "think";
        public string Llm = "LLM";
        public string Miss = "miss";
        public string Hit = "hit";
        public string Out = "out";
        public string Total = "total";
        public string Prep = "prep";
        /// <summary>时长单位（跟随 UI 语言：zh 秒/分，en s/m）。</summary>
        public string SecUnit = "s";
        public string MinUnit = "m";
        public string Duration = "time";
        public string Rate = "rate";
    }

    /// <summary>
    /// 统计行的一段（字段）：Label 为粗体渲染部分（可空 → 纯数值段，如耗时/模型名），
    /// Value 为常规渲染部分。UI 按段拼 Label 控件，段间以常规字重"·"分隔。
    /// </summary>
    public sealed class StatSegment
    {
        public string Label;
        public string Value;
        public StatSegment(string label, string value) { Label = label; Value = value; }
    }

    /// <summary>
    /// 运行统计状态条文本格式化（纯函数，NUnit 直测；Tests 不引用 旧插件工程，故放 Core）。
    /// 两套出口、同一份段构建逻辑：
    ///   Segments(...) → List&lt;StatSegment&gt;：UI 逐段渲染（标签粗体、数值常规——方案 A）；
    ///   Streaming/Final(...) → 纯字符串：持久化（stats 块 text）与测试锚点，与段拼接严格一致。
    ///
    ///   流式中：平均63 t/s·模型10s·工具×1(1.2s)·思考×2·总204K·26s·首字4.1s·GLM-5.3-Flash
    ///   定稿：  平均63 t/s·模型10s·工具×1(1.2s)·思考×2·总204K·26s·未命中0.04K·命中19.8K(99.8%)
    ///           ·输出0.501K·首字4.1s·GLM-5.3-Flash
    ///
    /// token 单位：&lt;1000 显示 K 小数（0.04K/0.501K，最多三位去尾零）；1K~1M 一位小数；
    /// ≥1M M。命中率一位小数去尾零，部分命中封顶 99.9 防舍入造假。TPS ≥10 取整、&lt;10 一位小数。
    /// 时长段 &lt;10s 一位小数去尾零、&lt;60s 整秒、≥60s 1m20s。
    /// </summary>
    public static class RunMetricsText
    {
        // ── 段构建（唯一事实源；字符串出口由段拼接而来，保证两套出口永不分叉）──

        /// <summary>流式 tick 的段列表（token 三项要等流末 usage，流式不显示）。</summary>
        public static List<StatSegment> Segments(string modelId, RunMetricsSnapshot s, RunMetricsLabels labels = null)
        {
            if (s == null) return null;
            var l = labels ?? new RunMetricsLabels();
            if (s.IsPreparing)
                return new List<StatSegment> { new StatSegment(l.Prep, FmtLatency(s.PreparingMs) + l.SecUnit), new StatSegment(null, modelId) };
            // 首字实时计数只在未测到时显示（首轮或首轮重试）；后续轮的请求间等待走通用行。
            if (s.IsWaitingFirstToken && !s.HasTtft)
                return new List<StatSegment> { new StatSegment(l.Ttft, FmtLatency(s.WaitingMs) + l.SecUnit + "…"), new StatSegment(null, modelId) };

            var segs = new List<StatSegment>
            {
                new StatSegment(l.Avg, (s.RunningTps > 0 ? FmtTps(s.RunningTps) : "—") + " t/s")
            };
            if (s.LlmMs > 0) segs.Add(new StatSegment(l.Llm, FmtSegmentDuration(s.LlmMs, l)));
            if (s.ToolCalls > 0) segs.Add(new StatSegment(l.Tools, "×" + s.ToolCalls + "(" + FmtSegmentDuration(s.ToolMs, l) + ")"));
            if (s.ReasoningRounds > 0) segs.Add(new StatSegment(l.Think, "×" + s.ReasoningRounds));
            // 总 token（只有已入账轮才有，首轮流式中隐藏）与耗时成对；无总时耗时独显。
            long bankedTotal = (s.TotalInputTokens > 0 ? s.TotalInputTokens
                : (s.TotalPromptTokens > 0 ? s.TotalPromptTokens : s.LastPromptTokens)) + s.TotalCompletionTokens;
            if (bankedTotal > 0) segs.Add(new StatSegment(l.Total, FmtTokensCompact(bankedTotal)));
            if (s.ElapsedMs > 0) segs.Add(new StatSegment(null, FmtSegmentDuration(s.ElapsedMs, l)));
            if (s.HasTtft) segs.Add(new StatSegment(l.Ttft, FmtLatency(s.TtftMs) + l.SecUnit));
            segs.Add(new StatSegment(null, modelId));
            return segs;
        }

        /// <summary>定稿/重载的段列表（从持久化 TurnStats 重建，语言切换后旧记录同步变）。</summary>
        public static List<StatSegment> Segments(TurnStats t, RunMetricsLabels labels = null)
        {
            if (t == null) return null;
            var l = labels ?? new RunMetricsLabels();
            var segs = new List<StatSegment>
            {
                new StatSegment(l.Avg, (t.TokensPerSecond > 0 ? FmtTps(t.TokensPerSecond) : "—") + " t/s")
            };
            if (t.LlmMs > 0) segs.Add(new StatSegment(l.Llm, FmtSegmentDuration(t.LlmMs, l)));
            if (t.ToolCalls > 0) segs.Add(new StatSegment(l.Tools, "×" + t.ToolCalls + "(" + FmtSegmentDuration(t.ToolMs, l) + ")"));
            if (t.ReasoningRounds > 0) segs.Add(new StatSegment(l.Think, "×" + t.ReasoningRounds));
            long billIn = BillInput(t), billHit = BillCacheHit(t);
            long total = billIn + t.CompletionTokens;
            if (total > 0) segs.Add(new StatSegment(l.Total, FmtTokensCompact(total)));
            if (t.DurationMs > 0) segs.Add(new StatSegment(null, FmtSegmentDuration(t.DurationMs, l)));
            if (billIn > 0)
            {
                segs.Add(new StatSegment(l.Miss, FmtTokensCompact(billIn - billHit)));
                segs.Add(new StatSegment(l.Hit, FmtTokensCompact(billHit) + "(" + FmtCachePercent(billHit, billIn) + ")"));
            }
            if (t.CompletionTokens > 0) segs.Add(new StatSegment(l.Out, FmtTokensCompact(t.CompletionTokens)));
            if (t.HasTtft) segs.Add(new StatSegment(l.Ttft, FmtLatency(t.TtftMs) + l.SecUnit));
            segs.Add(new StatSegment(null, t.Model ?? ""));
            return segs;
        }

        // ── 悬停账单卡片（方案3：标题+两列+汇总；标签跟随 UI 语言）──

        /// <summary>方案3 卡片行集：[0]=标题(模型名)，中间为标签/数值行，尾部为分隔行。IsDivider 标分隔线。</summary>
        public sealed class CardRow
        {
            public string Label;
            public string Value;
            public bool IsDivider;
            public CardRow(string label, string value) { Label = label; Value = value; }
            public static CardRow Divider() => new CardRow(null, null) { IsDivider = true };
        }

        /// <summary>卡片行标签（跟随 UI 语言，中文完整词，可读性优先——悬停不占聊天区空间）。</summary>
        public sealed class CardLabels
        {
            public string Title = "Model";
            public string Avg = "Avg speed";
            public string Duration = "Duration";
            public string Llm = "LLM time";
            public string Ttft = "TTFT";
            public string Tools = "Tools";
            public string Think = "Think";
            public string Miss = "Miss";
            public string Hit = "Hit";
            public string Rate = "Rate";
            public string ToolTimes = "calls";
            public string ThinkTimes = "rounds";
            public string Out = "Out";
            public string Total = "Total";
            public string SecUnit = "s";
            public string MinUnit = "m";
        }

        /// <summary>
        /// 计费口径选择：新数据用归一化累计输入（TotalInputTokens，GLM-coding 式 prompt 不含缓存的
        /// 上报已被 RunMetrics 归一化）；旧持久化（归一化与累计均=0）逐级回退最后一轮字段。
        /// </summary>
        private static long BillInput(TurnStats t)
        {
            if (t.TotalInputTokens > 0) return t.TotalInputTokens;
            if (t.TotalPromptTokens > 0) return t.TotalPromptTokens;
            return t.PromptTokens;
        }
        private static long BillCacheHit(TurnStats t) => t.TotalCacheHitTokens > 0 ? t.TotalCacheHitTokens : t.CacheHitTokens;

        /// <summary>CardLabels 的时长单位借壳成 RunMetricsLabels（FmtSegmentDuration 的单位来源）。</summary>
        private static RunMetricsLabels UnitsFrom(CardLabels cl) =>
            new RunMetricsLabels { SecUnit = cl.SecUnit, MinUnit = cl.MinUnit };

        public static System.Collections.Generic.List<CardRow> DetailCard(TurnStats t, CardLabels cl = null)
        {
            if (t == null) return null;
            cl = cl ?? new CardLabels();
            var rows = new System.Collections.Generic.List<CardRow>
            {
                new CardRow(cl.Title, t.Model ?? "")
            };
            long billIn = BillInput(t), billHit = BillCacheHit(t);
            long total = billIn + t.CompletionTokens;
            // 全零空数据（理论上不会）→ 只出标题。
            if (total <= 0 && t.DurationMs <= 0) return rows;
            rows.Add(CardRow.Divider());
            rows.Add(new CardRow(cl.Avg, (t.TokensPerSecond > 0 ? FmtTps(t.TokensPerSecond) : "—") + " t/s"));
            if (t.DurationMs > 0) rows.Add(new CardRow(cl.Duration, FmtSegmentDuration(t.DurationMs, UnitsFrom(cl))));
            if (t.LlmMs > 0) rows.Add(new CardRow(cl.Llm, FmtSegmentDuration(t.LlmMs, UnitsFrom(cl))));
            if (t.HasTtft) rows.Add(new CardRow(cl.Ttft, FmtLatency(t.TtftMs) + cl.SecUnit));
            if (t.ToolCalls > 0)
                rows.Add(new CardRow(cl.Tools, t.ToolCalls + " " + cl.ToolTimes + " (" + FmtSegmentDuration(t.ToolMs, UnitsFrom(cl)) + ")"));
            if (t.ReasoningRounds > 0)
                rows.Add(new CardRow(cl.Think, t.ReasoningRounds + " " + cl.ThinkTimes));
            if (billIn > 0)
            {
                rows.Add(CardRow.Divider());
                rows.Add(new CardRow(cl.Miss, FmtTokensCompact(billIn - billHit)));
                rows.Add(new CardRow(cl.Hit, FmtTokensCompact(billHit)));
                rows.Add(new CardRow(cl.Rate, FmtCachePercent(billHit, billIn)));
                if (t.CompletionTokens > 0) rows.Add(new CardRow(cl.Out, FmtTokensCompact(t.CompletionTokens)));
            }
            if (total > 0)
            {
                rows.Add(CardRow.Divider());
                rows.Add(new CardRow(cl.Total, FmtTokensCompact(total)));
            }
            return rows;
        }

        // ── 四值极简（产品定稿：状态条只显 速率·耗时·总量·命中率，其余进悬停 Detail）──

        /// <summary>流式四值：累计平均速率 · 耗时 · 总量(已入账或估算) · 命中率(无账时缺省)。</summary>
        public static List<StatSegment> Compact(string modelId, RunMetricsSnapshot s, RunMetricsLabels labels = null)
        {
            if (s == null) return null;
            var l = labels ?? new RunMetricsLabels();
            var segs = new List<StatSegment>();
            if (s.IsPreparing)
                return new List<StatSegment> { new StatSegment(null, l.Prep + FmtLatency(s.PreparingMs) + l.SecUnit), new StatSegment(null, modelId) };
            if (s.IsWaitingFirstToken && !s.HasTtft)
                return new List<StatSegment> { new StatSegment(null, l.Ttft + FmtLatency(s.WaitingMs) + l.SecUnit + "…"), new StatSegment(null, modelId) };

            // 文案（产品定稿）：标签(值)，k 小写——平均(352t/s) 耗时(1分26秒) 总Token(41.2k) 命中率(49.4%)
            segs.Add(new StatSegment(l.Avg + "(", (s.RunningTps > 0 ? FmtTps(s.RunningTps) : "—") + "t/s)"));
            if (s.ElapsedMs > 0) segs.Add(new StatSegment(l.Duration + "(", FmtSegmentDuration(s.ElapsedMs, l) + ")"));
            long billIn = s.TotalInputTokens > 0 ? s.TotalInputTokens
                : (s.TotalPromptTokens > 0 ? s.TotalPromptTokens : s.LastPromptTokens);
            long billHit = s.TotalInputTokens > 0 ? s.TotalCacheHitTokens
                : (s.TotalPromptTokens > 0 ? s.TotalCacheHitTokens : s.LastCacheHitTokens);
            long bankedTotal = billIn + s.TotalCompletionTokens;
            long total = bankedTotal > 0 ? bankedTotal : s.EstimatedTokens;
            if (bankedTotal > 0 || s.EstimatedTokens > 0)
                segs.Add(new StatSegment(l.Total + "(", (bankedTotal > 0 ? "" : "~") + FmtTokensCompact(total).ToLowerInvariant() + ")"));
            if (bankedTotal > 0 && billIn > 0)
                segs.Add(new StatSegment(l.Rate + "(", FmtCachePercent(billHit, billIn) + ")"));
            return segs;
        }

        /// <summary>定稿四值（重载同用）。</summary>
        public static List<StatSegment> Compact(TurnStats t, RunMetricsLabels labels = null)
        {
            if (t == null) return null;
            var l = labels ?? new RunMetricsLabels();
            var segs = new List<StatSegment>();
            segs.Add(new StatSegment(l.Avg + "(", (t.TokensPerSecond > 0 ? FmtTps(t.TokensPerSecond) : "—") + "t/s)"));
            if (t.DurationMs > 0) segs.Add(new StatSegment(l.Duration + "(", FmtSegmentDuration(t.DurationMs, l) + ")"));
            segs.Add(new StatSegment(l.Total + "(", FmtTokensCompact(BillInput(t) + t.CompletionTokens).ToLowerInvariant() + ")"));
            if (BillInput(t) > 0)
                segs.Add(new StatSegment(l.Rate + "(", FmtCachePercent(BillCacheHit(t), BillInput(t)) + ")"));
            return segs;
        }

        /// <summary>段拼接为纯文本：段间紧排"·"（与历史格式逐字符一致）。</summary>
        private static string Join(IReadOnlyList<StatSegment> segs)
        {
            if (segs == null || segs.Count == 0) return null;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < segs.Count; i++)
            {
                if (i > 0) sb.Append('·');
                sb.Append(segs[i].Label ?? "").Append(segs[i].Value);
            }
            return sb.ToString();
        }

        // ── 字符串出口（持久化 stats 块 text / 测试锚点）──

        public static string Streaming(string modelId, RunMetricsSnapshot s, RunMetricsLabels labels = null)
        {
            return Join(Segments(modelId, s, labels));
        }

        public static string Final(string modelId, RunMetricsSnapshot s, RunMetricsLabels labels = null)
        {
            if (s == null) return null;
            return FinalCore(modelId, s.AvgTps,
                s.LlmMs, s.ToolCalls, s.ToolMs, s.ReasoningRounds,
                s.LastPromptTokens, s.LastCacheHitTokens, s.TotalCompletionTokens,
                s.ElapsedMs, s.HasTtft, s.TtftMs, labels);
        }

        /// <summary>重载历史时从持久化 TurnStats 用当前语言重新格式化（语言切换后旧记录同步变）。</summary>
        public static string Final(TurnStats t, RunMetricsLabels labels = null)
        {
            if (t == null) return null;
            return FinalCore(t.Model, t.TokensPerSecond,
                t.LlmMs, t.ToolCalls, t.ToolMs, t.ReasoningRounds,
                t.PromptTokens, t.CacheHitTokens, t.CompletionTokens,
                t.DurationMs, t.HasTtft, t.TtftMs, labels);
        }

        private static string FinalCore(string modelId, double avgTps,
            double llmMs, int toolCalls, double toolMs, int reasoningRounds,
            int promptTokens, int cacheHitTokens, int completionTokens,
            long durationMs, bool hasTtft, long ttftMs, RunMetricsLabels labels)
        {
            // 定稿段走 TurnStats 路径（含 token 三项）；快照段是流式语义（无三项），不能复用。
            var t = new TurnStats
            {
                Model = modelId,
                TokensPerSecond = avgTps,
                LlmMs = llmMs,
                ToolCalls = toolCalls,
                ToolMs = toolMs,
                ReasoningRounds = reasoningRounds,
                PromptTokens = promptTokens,
                CacheHitTokens = cacheHitTokens,
                CompletionTokens = completionTokens,
                DurationMs = durationMs,
                HasTtft = hasTtft,
                TtftMs = ttftMs
            };
            return Join(Segments(t, labels));
        }

        /// <summary>缓存命中百分比：一位小数去尾零，部分命中封顶 99.9 防舍入造假，全命中 100。
        /// 会话统计 P1 起 public：主窗口状态行手动拼段与统计条同源复用，防口径漂移。</summary>
        public static string FmtCachePercent(long hit, long prompt)
        {
            if (prompt <= 0) return "0%";
            if (hit >= prompt) return "100%";
            double pct = hit * 100.0 / prompt;
            if (pct >= 99.95) return "99.9%";
            double r = System.Math.Round(pct * 10) / 10;
            return r % 1 == 0
                ? r.ToString("0", CultureInfo.InvariantCulture) + "%"
                : r.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        }

        // ── 格式化原语（精度规则对齐 deepseek-harness）──

        /// <summary>秒值：&lt;10s 一位小数，≥10s 整数，不带单位（TTFT/等待）。
        /// 会话统计 Tip 起 public（同 FmtTps/FmtCachePercent：状态行侧同源拼段）。</summary>
        public static string FmtLatency(long ms)
        {
            double s = ms / 1000.0;
            if (s < 0) s = 0;
            return s < 10
                ? (System.Math.Round(s * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture)
                : System.Math.Round(s).ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 行内时间段：&lt;10s 一位小数（去尾零）、&lt;60s 半进位整秒、≥60s 1m20s / 1h05m（单位跟随 UI 语言）。
        /// 会话轨迹 P2 起 public：历史列表副行/轨迹弹窗/轨迹导出与统计条同源复用，防口径漂移。
        /// hours 分支为本阶段新增（会话级总时长跨小时，统计条原最长 59m59s 不够用）。
        /// </summary>
        public static string FmtSegmentDuration(double ms, RunMetricsLabels l = null)
        {
            var sec = l != null ? l.SecUnit : "s";
            var min = l != null ? l.MinUnit : "m";
            if (ms < 0) ms = 0;
            double s = ms / 1000.0;
            if (s < 10)
            {
                double v = System.Math.Round(s * 10) / 10;
                return (v % 1 == 0
                    ? v.ToString("0", CultureInfo.InvariantCulture)
                    : v.ToString("0.0", CultureInfo.InvariantCulture)) + sec;
            }
            if (s < 60) return System.Math.Floor(s + 0.5).ToString("0", CultureInfo.InvariantCulture) + sec;
            if (s < 3600)
            {
                long total = (long)s;
                return (total / 60) + min + (total % 60).ToString("00", CultureInfo.InvariantCulture) + sec;
            }
            long tot = (long)s;
            return (tot / 3600) + "h" + ((tot % 3600) / 60).ToString("00", CultureInfo.InvariantCulture) + min;
        }

        /// <summary>TPS：≥10 取整，&lt;10 一位小数。会话统计 P1 起 public（同 FmtCachePercent）。</summary>
        public static string FmtTps(double tps)
        {
            if (tps < 0) tps = 0;
            return tps >= 10
                ? System.Math.Round(tps).ToString("0", CultureInfo.InvariantCulture)
                : (System.Math.Round(tps * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// token 紧凑 K/M 英文简写（产品定稿）：
        /// &lt;1000 → K 小数最多三位去尾零（0.04K / 0.501K / 0.83K）；
        /// 1K~1M → 一位小数去尾零（1K / 1.8K / 19.8K / 204K）；≥1M → M。
        /// 会话轨迹 P2 起 public：历史列表副行与统计条同源复用。
        /// </summary>
        public static string FmtTokensCompact(long value)
        {
            if (value <= 0) return "0";
            if (value < 1000)
                return (value / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + "K";
            if (value < 1000000)
                return CompactScaled(value / 1000.0) + "K";
            return CompactScaled(value / 1000000.0) + "M";
        }

        /// <summary>紧凑数值：≥100 半进位取整，否则一位小数（去尾零：1.0 → 1）。</summary>
        private static string CompactScaled(double v)
        {
            if (v >= 100)
                return System.Math.Floor(v + 0.5).ToString("0", CultureInfo.InvariantCulture);
            double r = System.Math.Round(v * 10) / 10;
            return r % 1 == 0
                ? r.ToString("0", CultureInfo.InvariantCulture)
                : r.ToString("0.0", CultureInfo.InvariantCulture);
        }
    }
}

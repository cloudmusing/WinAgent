using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WinAgent
{
    public enum DiffLineKind { Equal, Added, Removed, Hunk }

    public sealed class DiffLine
    {
        public DiffLineKind Kind { get; set; }
        public string Text { get; set; }
    }

    public sealed class LineDiffResult
    {
        /// <summary>D 超闸降级：Lines 只含摘要行（无逐行 diff）。</summary>
        public bool Degraded;
        public List<DiffLine> Lines = new List<DiffLine>();
        public int Added;
        public int Removed;
        public int HunkCount;
        public bool Truncated;
    }

    /// <summary>
    /// 行级 diff（P0）：经典 Myers O(ND) 贪心前向 + 回溯。
    /// 内存安全（评审 C 修订）：回溯快照按步长 d 裁剪为 int[2d+1]（Σ=(D+1)² 个 int，
    /// D=5000 时 ≈100MB）——禁全宽快照（int[2(N+M)+1]×D 在 4 万行时 1.6GB 必 OOM）。
    /// 时间安全：耦合预算 D_max = min(5000, 2 亿步/(N+M))。公共前/后缀裁剪恒启用。
    /// </summary>
    public static class LineDiff
    {
        private const int HardD = 5000;
        private const long WorkBudget = 200_000_000;   // (N+M)·D 步数预算
        private const int ContextLines = 3;
        private const int MaxResultLines = 3000;

        public static LineDiffResult Compute(string oldText, string newText)
        {
            var a = SplitLines(oldText ?? "");
            var b = SplitLines(newText ?? "");
            var res = new LineDiffResult();

            // ── 公共前/后缀裁剪（恒启用）──
            int pre = 0;
            while (pre < a.Count && pre < b.Count && string.Equals(a[pre], b[pre], StringComparison.Ordinal)) pre++;
            int suf = 0;
            while (suf < a.Count - pre && suf < b.Count - pre
                   && string.Equals(a[a.Count - 1 - suf], b[b.Count - 1 - suf], StringComparison.Ordinal)) suf++;

            var midA = a.Skip(pre).Take(a.Count - pre - suf).ToList();
            var midB = b.Skip(pre).Take(b.Count - pre - suf).ToList();

            int n = midA.Count, m = midB.Count;
            var trace = new List<int[]>();
            bool found = false;
            int dFound = 0;

            if (n == 0 && m == 0)
            {
                // 完全相同
            }
            else
            {
                int dMax = (int)Math.Min(HardD, WorkBudget / Math.Max(1, n + m));
                // V 覆盖 k ∈ [-d, d]，偏移 HardD 保守上界避免负索引
                int off = HardD + 1;
                var v = new int[2 * (HardD + 1) + 2];
                for (int d = 0; d <= dMax; d++)
                {
                    for (int k = -d; k <= d; k += 2)
                    {
                        int x;
                        if (k == -d || (k != d && v[off + k - 1] < v[off + k + 1])) x = v[off + k + 1];
                        else x = v[off + k - 1] + 1;
                        int y = x - k;
                        while (x < n && y < m && string.Equals(midA[x], midB[y], StringComparison.Ordinal)) { x++; y++; }
                        v[off + k] = x;
                        if (x >= n && y >= m)
                        {
                            found = true; dFound = d;
                            break;
                        }
                    }
                    // 按 d 裁剪的快照：k ∈ [-d, d]（评审 C：内存界 O(D²)）——
                    // trace[d] = V_d（步骤 d 完成后的状态；回溯读 trace[d-1] = V_{d-1}）
                    var snap = new int[2 * d + 1];
                    Array.Copy(v, off - d, snap, 0, 2 * d + 1);
                    trace.Add(snap);
                    if (found) break;   // 终点已达成：d 循环必须在此收束（丢了它 dFound 会被后续轮覆盖）
                }
            }

            if (n + m > 0 && !found)
            {
                return new LineDiffResult
                {
                    Degraded = true,
                    Added = m,
                    Removed = n,
                    Lines = new List<DiffLine>
                    {
                        new DiffLine { Kind = DiffLineKind.Removed, Text = "--- " + a.Count + " lines" },
                        new DiffLine { Kind = DiffLineKind.Added, Text = "+++ " + b.Count + " lines (edit distance over budget — line diff degraded)" },
                    },
                };
            }

            // ── 回溯（中段编辑脚本，逆序收集）──
            var script = new List<DiffLine>(n + m);
            if (found)
            {
                int x = n, y = m;
                for (int d = dFound; d > 0; d--)
                {
                    var vPrev = trace[d - 1];          // = V_{d-1}，覆盖 k ∈ [-(d-1), d-1]，索引 k+(d-1)
                    int k = x - y;
                    int prevK = (k == -d || (k != d && vPrev[k - 1 + (d - 1)] < vPrev[k + 1 + (d - 1)])) ? k + 1 : k - 1;
                    int prevX = vPrev[prevK + (d - 1)];
                    int prevY = prevX - prevK;
                    while (x > prevX && y > prevY) { script.Add(new DiffLine { Kind = DiffLineKind.Equal, Text = midA[x - 1] }); x--; y--; }
                    if (x != prevX) { script.Add(new DiffLine { Kind = DiffLineKind.Removed, Text = midA[x - 1] }); x--; }
                    else { script.Add(new DiffLine { Kind = DiffLineKind.Added, Text = midB[y - 1] }); y--; }
                }
                // d=0 起点：纯蛇行回到原点
                while (x > 0 && y > 0) { script.Add(new DiffLine { Kind = DiffLineKind.Equal, Text = midA[x - 1] }); x--; y--; }
                while (x > 0) { script.Add(new DiffLine { Kind = DiffLineKind.Removed, Text = midA[x - 1] }); x--; }
                while (y > 0) { script.Add(new DiffLine { Kind = DiffLineKind.Added, Text = midB[y - 1] }); y--; }
                script.Reverse();
            }

            // ── 组装统一 diff（前缀 + 中段 hunk 化 + 后缀）──
            var all = new List<DiffLine>(pre + script.Count + suf);
            for (int i = 0; i < pre; i++) all.Add(new DiffLine { Kind = DiffLineKind.Equal, Text = a[i] });
            AppendHunks(all, script);
            for (int i = 0; i < suf; i++) all.Add(new DiffLine { Kind = DiffLineKind.Equal, Text = a[a.Count - suf + i] });

            if (all.Count > MaxResultLines)
            {
                var keep = all.Take(MaxResultLines).ToList();
                keep.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = "…[diff truncated: " + all.Count + " lines total]" });
                all = keep;
                res.Truncated = true;
            }
            res.Lines = all;
            res.Added = script.Count(l => l.Kind == DiffLineKind.Added);
            res.Removed = script.Count(l => l.Kind == DiffLineKind.Removed);
            res.HunkCount = all.Count(l => l.Kind == DiffLineKind.Hunk && l.Text != null && l.Text.StartsWith("@@", StringComparison.Ordinal));
            return res;
        }

        /// <summary>降级/占位单行结果（binary、新建文件、读取失败）。</summary>
        public static LineDiffResult SummaryOnly(string message)
        {
            return new LineDiffResult
            {
                Degraded = true,
                Lines = new List<DiffLine> { new DiffLine { Kind = DiffLineKind.Hunk, Text = message } },
            };
        }

        private static void AppendHunks(List<DiffLine> target, List<DiffLine> script)
        {
            int i = 0;
            while (i < script.Count)
            {
                if (script[i].Kind == DiffLineKind.Equal) { i++; continue; }
                // hunk 起点：往前退 Context 行
                int start = Math.Max(0, i - ContextLines);
                // hunk 终点：从变更处向后，直到出现 >2*Context 的纯相等间隔
                int j = i;
                int lastChange = i;
                while (j < script.Count)
                {
                    if (script[j].Kind != DiffLineKind.Equal) lastChange = j;
                    else if (j - lastChange > 2 * ContextLines) break;
                    j++;
                }
                int end = Math.Min(script.Count, lastChange + 1 + ContextLines);

                int oldStart = 1, newStart = 1, oldCount = 0, newCount = 0;
                // 行号计算需要从头数（脚本只含中段，行号偏移由调用方前缀补——此处以 hunk 内部相对计）
                for (int q = 0; q < start; q++)
                {
                    if (script[q].Kind != DiffLineKind.Added) oldStart++;
                    if (script[q].Kind != DiffLineKind.Removed) newStart++;
                }
                for (int q = start; q < end; q++)
                {
                    if (script[q].Kind == DiffLineKind.Removed) oldCount++;
                    if (script[q].Kind == DiffLineKind.Added) newCount++;
                    if (script[q].Kind == DiffLineKind.Equal) { oldCount++; newCount++; }
                }
                target.Add(new DiffLine
                {
                    Kind = DiffLineKind.Hunk,
                    Text = "@@ -" + oldStart + "," + oldCount + " +" + newStart + "," + newCount + " @@",
                });
                for (int q = start; q < end; q++) target.Add(script[q]);
                i = end;
            }
        }

        private static List<string> SplitLines(string text)
        {
            // 与 CodeTools.ReadFile 口径一致：\n 切分并去 \r
            var raw = text.Split('\n');
            var lines = new List<string>(raw.Length);
            foreach (var l in raw)
            {
                lines.Add(l.EndsWith("\r") ? l.Substring(0, l.Length - 1) : l);
            }
            // 末尾空行是 split 伪影（文本以 \n 结尾时）：保留 Split 语义与 ReadFile 一致，不去除
            return lines;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Text;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// Tab / Shift+Tab 缩进（2026-11-08 用户裁定「要把 \t 的距离长度在编辑器中变成 4 个空格
    /// 那么长，而不是替换」）：纯文本变换，不碰 UI（单测直测）。Tab 插入**一个真正的 \t**
    /// （文档里保留制表符；编辑器把它画成 4 个空格宽，见 SqlEditorMetrics/SqlEditorOverlay）；
    /// 跨行选区=逐行在行首加/删 \t（空行不碰，免得留尾随空白）。Shift+Tab 删 1 个 \t 或
    /// 最多 4 个前导空格（兼容外部脚本的旧式空格缩进）。选区按编辑量映射还原。
    /// </summary>
    public static class SqlTabIndent
    {
        /// <summary>视觉缩进单位（4 个空格宽——仅用于反缩进空格兼容与文档口径）。</summary>
        public const int IndentSize = 4;
        /// <summary>Tab 实际写入文档的字符（保留 \t，宽度由编辑器自绘层负责）。</summary>
        public const string IndentText = "\t";

        public sealed class Result
        {
            public int SelStart;
            public int SelLength;
            public List<SqlTextEdit> Edits;   // 按 Start 升序；UI 倒序应用
        }

        public static Result Indent(string text, int selStart, int selLength)
        {
            text = text ?? "";
            Clamp(text, ref selStart, ref selLength);
            int selEnd = selStart + selLength;
            int[] starts = LineStarts(text);
            int first = LineOf(starts, selStart);
            int last = LineOf(starts, selEnd);
            if (selLength > 0 && last > first && starts[last] == selEnd) last--;

            if (first == last)
            {
                // 单行/无选区：Tab 插入 1 个制表符（视觉 4 空格宽）；有选区则以 \t 替换之
                var one = new List<SqlTextEdit> { new SqlTextEdit(selStart, selLength, IndentText) };
                return new Result { SelStart = selStart + IndentText.Length, SelLength = 0, Edits = one };
            }

            var edits = new List<SqlTextEdit>();
            for (int i = first; i <= last; i++)
                if (ContentEnd(text, starts, i) > starts[i])
                    edits.Add(new SqlTextEdit(starts[i], 0, IndentText));
            if (edits.Count == 0) return null;

            int ns = MapOffset(selStart, edits);
            int ne = MapOffset(selEnd, edits);
            return new Result { SelStart = ns, SelLength = Math.Max(0, ne - ns), Edits = edits };
        }

        public static Result Outdent(string text, int selStart, int selLength)
        {
            text = text ?? "";
            Clamp(text, ref selStart, ref selLength);
            int selEnd = selStart + selLength;
            int[] starts = LineStarts(text);
            int first = LineOf(starts, selStart);
            int last = LineOf(starts, selEnd);
            if (selLength > 0 && last > first && starts[last] == selEnd) last--;

            var edits = new List<SqlTextEdit>();
            for (int i = first; i <= last; i++)
            {
                int end = ContentEnd(text, starts, i);
                int remove = RemovableIndent(text, starts[i], end);
                if (remove > 0) edits.Add(new SqlTextEdit(starts[i], remove, ""));
            }
            if (edits.Count == 0) return null;

            int ns = MapOffset(selStart, edits);
            int ne = MapOffset(selEnd, edits);
            return new Result { SelStart = ns, SelLength = Math.Max(0, ne - ns), Edits = edits };
        }

        /// <summary>把 edits 依次套到原文本（单测/诊断用；UI 直接对 TextBox 逐条应用）。</summary>
        public static string Apply(string text, List<SqlTextEdit> edits)
        {
            text = text ?? "";
            if (edits == null || edits.Count == 0) return text;
            var sb = new StringBuilder(text.Length + edits.Count * IndentSize);
            int prev = 0;
            foreach (var e in edits)
            {
                sb.Append(text, prev, e.Start - prev);
                sb.Append(e.Text ?? "");
                prev = e.Start + e.Length;
            }
            sb.Append(text, prev, text.Length - prev);
            return sb.ToString();
        }

        private static void Clamp(string text, ref int selStart, ref int selLength)
        {
            if (selStart < 0) selStart = 0;
            if (selStart > text.Length) selStart = text.Length;
            if (selLength < 0) selLength = 0;
            if (selStart + selLength > text.Length) selLength = text.Length - selStart;
        }

        private static int[] LineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') starts.Add(i + 1);
            return starts.ToArray();
        }

        /// <summary>行内容末尾（去掉 \r\n 与行尾空白——纯空白行按空行处理，不缩进免得留尾随空白）。</summary>
        private static int ContentEnd(string text, int[] starts, int line)
        {
            int end = line + 1 < starts.Length ? starts[line + 1] : text.Length;
            while (end > starts[line])
            {
                char c = text[end - 1];
                if (c != '\n' && c != '\r' && c != ' ' && c != '\t') break;
                end--;
            }
            return end;
        }

        private static int LineOf(int[] starts, int offset)
        {
            int lo = 0, hi = starts.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (starts[mid] <= offset) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        /// <summary>一个缩进单位=1 个制表符，或最多 4 个前导空格。</summary>
        private static int RemovableIndent(string text, int start, int end)
        {
            if (start >= end) return 0;
            if (text[start] == '\t') return 1;
            int n = 0;
            while (start + n < end && n < IndentSize && text[start + n] == ' ') n++;
            return n;
        }

        /// <summary>原偏移 → 编辑后偏移；落在被删区间内=贴到删除起点。</summary>
        private static int MapOffset(int offset, List<SqlTextEdit> edits)
        {
            int shift = 0;
            foreach (var e in edits)
            {
                if (offset <= e.Start) break;
                if (offset < e.Start + e.Length) return e.Start + shift;
                shift += (e.Text ?? "").Length - e.Length;
            }
            return offset + shift;
        }
    }
}

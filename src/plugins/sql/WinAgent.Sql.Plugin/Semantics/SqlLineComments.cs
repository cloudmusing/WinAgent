using System;
using System.Collections.Generic;
using System.Text;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 行注释切换（Ctrl+/，SSMS / VS Code 同款）：纯文本变换，不碰 UI（单测直测）。
    /// 目标行=光标所在行；有选区=选区覆盖的整行（选区终点恰在行首时不含该行）。
    /// 全部非空行已 "--" 开头=反注释（去掉 "--" 和一个紧随空格），否则逐行在首个
    /// 非空白列插 "--"（缩进保留；空行/纯空白行不碰）。选区与光标按插入/删除量还原。
    /// 输出按行的插入/删除清单（不自建全文）：UI 在 TextBox 里原位逐条应用，长脚本
    /// 注释时视图与 undo 都不受整篇替换波及。
    /// </summary>
    public static class SqlLineComments
    {
        private const string Token = "--";

        public sealed class Edit
        {
            public int Pos;            // 行内首个非空白列（插入/删除起点）
            public int Removed;        // 0=加注释；2 或 3=反注释（"--" 或 "-- "）
            public int Inserted;       // 插入字符数（0=反注释）
            public string InsertedText;   // 插入内容（null=反注释）
        }

        public sealed class Result
        {
            public int SelStart;
            public int SelLength;
            public List<Edit> Edits;   // 自上而下（UI 需从后往前应用，前面偏移才不失效）
        }

        public static Result Toggle(string text, int selStart, int selLength)
        {
            text = text ?? "";
            if (selStart < 0) selStart = 0;
            if (selStart > text.Length) selStart = text.Length;
            if (selLength < 0) selLength = 0;
            if (selStart + selLength > text.Length) selLength = text.Length - selStart;
            int selEnd = selStart + selLength;

            int[] starts = LineStarts(text);
            int first = LineOf(starts, selStart);
            int last = LineOf(starts, selEnd);
            if (selLength > 0 && last > first && starts[last] == selEnd) last--;

            var lines = new List<LineSpan>(last - first + 1);
            bool anyContent = false, allCommented = true;
            for (int i = first; i <= last; i++)
            {
                int contentStart = SkipIndent(text, starts[i], ContentEnd(text, starts, i));
                var span = new LineSpan { Pos = contentStart, End = ContentEnd(text, starts, i) };
                lines.Add(span);
                if (span.Pos >= span.End) continue;
                anyContent = true;
                if (!StartsWithToken(text, span.Pos, span.End)) allCommented = false;
            }
            if (!anyContent) return null;

            bool uncomment = allCommented;
            var edits = new List<Edit>(lines.Count);
            foreach (var ln in lines)
            {
                if (ln.Pos >= ln.End) continue;
                int remove = 0, insert = 0;
                if (uncomment)
                {
                    remove = Token.Length;
                    if (ln.Pos + remove < ln.End && text[ln.Pos + remove] == ' ') remove++;
                }
                else insert = Token.Length;
                edits.Add(new Edit
                {
                    Pos = ln.Pos,
                    Removed = remove,
                    Inserted = insert,
                    InsertedText = insert > 0 ? Token : null,
                });
            }

            int newStart = MapOffset(selStart, edits);
            int newEnd = MapOffset(selEnd, edits);
            return new Result
            {
                SelStart = newStart,
                SelLength = Math.Max(0, newEnd - newStart),
                Edits = edits,
            };
        }

        /// <summary>把 edits 依次套到原文本（单测/诊断用；UI 直接对 TextBox 逐条应用）。</summary>
        public static string Apply(string text, List<Edit> edits)
        {
            text = text ?? "";
            var sb = new StringBuilder(text.Length + edits.Count * Token.Length);
            int prev = 0;
            foreach (var e in edits)
            {
                sb.Append(text, prev, e.Pos - prev);
                if (e.InsertedText != null) sb.Append(e.InsertedText);
                prev = e.Pos + e.Removed;
            }
            sb.Append(text, prev, text.Length - prev);
            return sb.ToString();
        }

        private static int[] LineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') starts.Add(i + 1);
            return starts.ToArray();
        }

        /// <summary>行内容末尾（不含 \r\n）。</summary>
        private static int ContentEnd(string text, int[] starts, int line)
        {
            int end = line + 1 < starts.Length ? starts[line + 1] : text.Length;
            if (end > starts[line] && text[end - 1] == '\n') end--;
            if (end > starts[line] && text[end - 1] == '\r') end--;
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

        private static int SkipIndent(string text, int start, int end)
        {
            while (start < end && (text[start] == ' ' || text[start] == '\t')) start++;
            return start;
        }

        private static bool StartsWithToken(string text, int start, int end)
        {
            return start + Token.Length <= end && text[start] == '-' && text[start + 1] == '-';
        }

        /// <summary>原偏移 → 编辑后偏移（落在被删掉的 "--" 里=贴到注释符起点）。</summary>
        private static int MapOffset(int offset, List<Edit> edits)
        {
            int shift = 0;
            foreach (var e in edits)
            {
                if (offset < e.Pos) break;
                if (offset < e.Pos + e.Removed) return e.Pos + shift;
                shift += e.Inserted - e.Removed;
            }
            return offset + shift;
        }

        private struct LineSpan { public int Pos; public int End; }
    }
}

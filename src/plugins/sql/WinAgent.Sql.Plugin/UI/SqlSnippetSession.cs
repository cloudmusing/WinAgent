using System;
using System.Collections.Generic;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 片段 Tab 停靠位会话（F5，2026-11-07）：纯逻辑状态机（无 WPF 依赖）。
    /// 文本变化用公共前/后缀求编辑区间修正停靠位；编辑非当前停靠位=错位→结束。
    /// 当前停靠位被填值=消费（不再回选），Tab 继续下一个；末尾→Ended 并落 FinalCaret。
    /// </summary>
    public sealed class SqlSnippetSession
    {
        public string Text { get; private set; }
        public List<SqlSnippetStop> Stops { get; private set; }
        public int FinalCaret { get; private set; }
        /// <summary>当前停靠位下标（可指向已消费项；Current 返回 null）。</summary>
        public int Index { get; private set; }
        public bool Ended { get; private set; }

        public static SqlSnippetSession Start(string text, List<SqlSnippetStop> stops, int finalCaret)
        {
            var s = new SqlSnippetSession
            {
                Text = text ?? "",
                Stops = stops ?? new List<SqlSnippetStop>(),
                FinalCaret = Math.Max(0, finalCaret),
                Index = 0,
            };
            if (s.Stops.Count == 0) { s.Ended = true; s.Index = -1; }
            return s;
        }

        public SqlSnippetStop Current
        {
            get
            {
                if (Ended || Index < 0 || Index >= Stops.Count) return null;
                var st = Stops[Index];
                return st.Consumed ? null : st;
            }
        }

        /// <summary>Tab：下一个未消费停靠位；没有→Ended（调用方落 FinalCaret）。</summary>
        public SqlSnippetStop MoveNext()
        {
            if (Ended) return null;
            int i = Index + 1;
            while (i < Stops.Count && Stops[i].Consumed) i++;
            if (i < Stops.Count) { Index = i; return Stops[i]; }
            Ended = true;
            return null;
        }

        /// <summary>Shift+Tab：上一个未消费停靠位；已在首个=原地（返回 Current）。</summary>
        public SqlSnippetStop MovePrevious()
        {
            if (Ended) return null;
            int i = Index - 1;
            while (i >= 0 && Stops[i].Consumed) i--;
            if (i >= 0) { Index = i; return Stops[i]; }
            return Current;
        }

        /// <summary>文本变化修正。返回 false=会话结束（编辑与未消费停靠位相交=可能已错位）。</summary>
        public bool AcknowledgeEdit(string newText)
        {
            if (Ended) return false;
            if (newText == null) { Ended = true; return false; }
            if (string.Equals(newText, Text, StringComparison.Ordinal)) return true;

            int oldLen = Text.Length, newLen = newText.Length;
            int p = 0;
            while (p < oldLen && p < newLen && Text[p] == newText[p]) p++;
            int suffix = 0;
            while (suffix < oldLen - p && suffix < newLen - p
                && Text[oldLen - 1 - suffix] == newText[newLen - 1 - suffix]) suffix++;
            int editStart = p;
            int oldEnd = oldLen - suffix;
            int newEnd = newLen - suffix;
            int delta = newEnd - oldEnd;

            var cur = Current;
            for (int i = 0; i < Stops.Count; i++)
            {
                var st = Stops[i];
                if (st.Consumed) continue;
                bool hit = editStart == oldEnd
                    ? st.Start <= editStart && editStart <= st.Start + st.Length
                    : editStart < st.Start + st.Length && st.Start < oldEnd;
                if (hit)
                {
                    if (!ReferenceEquals(st, cur))
                    {
                        Ended = true;   // 非当前停靠位被改=错位，直接结束防后续乱选
                        return false;
                    }
                    // 当前停靠位被填值：消费（后续 Tab 跳过）
                    st.Consumed = true;
                    st.Start = newEnd;
                    st.Length = 0;
                    continue;
                }
                if (st.Start >= oldEnd) st.Start += delta;
            }
            if (FinalCaret >= oldEnd) FinalCaret += delta;
            Text = newText;
            return true;
        }
    }
}

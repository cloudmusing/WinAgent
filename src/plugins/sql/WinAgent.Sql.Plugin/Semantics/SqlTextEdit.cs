using System.Collections.Generic;

namespace WinAgent.Sql.Plugin
{
    /// <summary>文本编辑项（补全增强公共面）：Start/Length 为原文本区间（UTF-16 偏移），
    /// Text 为替换文本（空串=删除）。所有编辑按 Start 升序应用（面板倒序执行防偏移失效）。</summary>
    public sealed class SqlTextEdit
    {
        public int Start;
        public int Length;
        public string Text;

        public SqlTextEdit() { }

        public SqlTextEdit(int start, int length, string text)
        {
            Start = start;
            Length = length;
            Text = text;
        }

        /// <summary>按 Start 升序排序（同起点按 Length 升序——外层区间先占位，内层不再乱序）。</summary>
        public static void SortByStart(List<SqlTextEdit> edits)
        {
            if (edits == null) return;
            edits.Sort((a, b) =>
            {
                int c = a.Start.CompareTo(b.Start);
                return c != 0 ? c : a.Length.CompareTo(b.Length);
            });
        }
    }
}

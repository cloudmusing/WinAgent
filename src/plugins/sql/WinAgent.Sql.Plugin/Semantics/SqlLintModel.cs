using System.Collections.Generic;

namespace WinAgent.Sql.Plugin
{
    /// <summary>静态检查严重级（2026-11-07 F6）：默认只显示 Info/Warning 两条规则；Error 留给严格档。</summary>
    public enum SqlLintSeverity { Info, Warning, Error }

    /// <summary>一条静态检查发现（纯数据；悬停/覆盖层/快速修复共用）。</summary>
    public sealed class SqlLintFinding
    {
        public string RuleId;
        public SqlLintSeverity Severity;
        public string Message;
        /// <summary>文本区间（0 基；Length 可 0=插入点）。</summary>
        public int Start;
        public int Length;
        /// <summary>存在自动修复（Alt+Enter 菜单显示）。</summary>
        public bool HasFix;
        public string FixTitle;
        /// <summary>修复文本编辑（HasFix 时非空；应用经 SqlPane.ApplyEdits 单 undo）。</summary>
        public List<SqlTextEdit> FixEdits;
    }
}

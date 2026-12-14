using System.Windows;
using System.Windows.Controls;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// 结果网格外壳（2026-11-03 起只承载网格）：快速筛选/行数/清除全部/chips/CSV/XLSX 与执行状态
    /// 全部上移到结果区固定条 <see cref="SqlResultStatusBar"/>——状态条常驻，快速筛选只在结果页显示。
    /// </summary>
    public sealed class SqlResultFrame : Grid
    {
        private readonly SqlResultGrid _grid;
        private readonly SqlResultStatusBar _bar;

        internal SqlResultFrame(SqlResultGrid grid, SqlResultStatusBar bar, SqlResultSet set)
        {
            _grid = grid;
            _bar = bar;
            Set = set;
            Children.Add(grid);
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _grid.AttachFrame(this);   // Ctrl+Shift+L 聚焦/主题转发仍从网格回到固定状态条
        }

        internal SqlResultGrid Grid { get { return _grid; } }

        /// <summary>本页对应的结果集（状态条 CSV/XLSX 导出随活动页签取用）。</summary>
        internal SqlResultSet Set { get; private set; }

        /// <summary>主题转发（网格 ApplyTheme 经壳刷状态条）。</summary>
        internal void ApplyTheme() { _bar.ApplyTheme(); }

        /// <summary>Ctrl+Shift+L 聚焦快速筛选框（实际输入框在固定状态条里）。</summary>
        internal void FocusQuickBox() { _bar.FocusQuickBox(); }
    }
}

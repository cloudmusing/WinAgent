using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using WinAgent.Core.Services;
using WinAgent.ChatWpf.UI;
using WinAgent.ChatWpf.UI.SessionManager;

namespace WinAgent
{
    /// <summary>
    /// 会话区右侧 diff 详情栏（2026-10-03 三轮：视觉对齐轨迹页右栏——SessionManagerTheme
    /// 令牌、【节标签】小节、无框只读正文、底部发丝线详情块；与 TraceView.CompactDetailPanel
    /// 同一视觉语言）。承接工具卡「查看改动/查看内容」（自由 diff）与轨迹页「查看本轮改动」
    /// （文件列表+逐文件 diff+勾选回滚）。静态宿主解耦调用方——MainWindow 订阅并挂载；
    /// 无宿主时调用方回落 DiffWindow 浮窗。
    /// </summary>
    public class DiffPane : UserControl
    {
        // ── 静态宿主：调用方（ChatMessageView/MainWindow）→ 面板宿主（MainWindow）──
        private static Action<string, LineDiffResult, string> _freeHandler;
        private static Action<CheckpointStore.Manifest, Action<long, int, List<CheckpointStore.RollbackResult>>> _manifestHandler;

        /// <summary>自由 diff 打开请求：返回 true=已由面板处理；false=无宿主，调用方回落浮窗。</summary>
        internal static bool TryOpenFree(string title, LineDiffResult diff, string openablePath)
        {
            var h = _freeHandler;
            if (h == null) return false;
            h(title, diff, openablePath);
            return true;
        }

        /// <summary>轮 manifest 打开请求（diff 浏览 + 回滚）：返回 false=无宿主。</summary>
        internal static bool TryShowManifest(CheckpointStore.Manifest manifest,
            Action<long, int, List<CheckpointStore.RollbackResult>> onRolledBack)
        {
            var h = _manifestHandler;
            if (h == null) return false;
            h(manifest, onRolledBack);
            return true;
        }

        /// <summary>注册面板宿主。openPane=内容就绪后把宿主的右栏列打开——工具卡入口
        /// （TryOpenFree）不像轨迹页入口那样由 MainWindow 显式 SetDiffPaneOpen，没有这一步
        /// 内容会加载进宽度为 0 的收起栏里"看不见"（用户实测踩中，2026-10-03）。</summary>
        internal static void Register(DiffPane pane, Action openPane)
        {
            _freeHandler = (t, d, p) => pane.Dispatcher.Invoke(() =>
            {
                pane.ShowFree(t, d, p);
                try { openPane?.Invoke(); } catch { }
            });
            _manifestHandler = (m, cb) => pane.Dispatcher.Invoke(() =>
            {
                pane.ShowManifest(m, cb);
                try { openPane?.Invoke(); } catch { }
            });
        }

        internal static void Unregister()
        {
            _freeHandler = null;
            _manifestHandler = null;
        }

        // ── 面板本体 ──
        private readonly TextBlock _titleText;
        private readonly TextBlock _openFileLink;
        private readonly StackPanel _body;

        private CheckpointStore.Manifest _manifest;
        private Action<long, int, List<CheckpointStore.RollbackResult>> _onRolledBack;
        private readonly List<CheckBox> _fileChecks = new List<CheckBox>();
        private readonly List<CheckpointStore.ManifestEntry> _fileEntries = new List<CheckpointStore.ManifestEntry>();
        private CheckpointStore.ManifestEntry _shownEntry;
        private string _lastFreeTitle;
        private LineDiffResult _lastFreeDiff;
        private string _lastFreePath;
        private string _currentOpenPath;

        // GuiTest 断言口
        internal int InternalFileCount { get; private set; }
        internal int InternalAddedLines { get; private set; }
        internal int InternalRemovedLines { get; private set; }
        internal int InternalHunkCount { get; private set; }

        public DiffPane()
        {
            SessionManagerTheme.Init(AppDarkByPanelBg());
            Background = SessionManagerTheme.Panel;   // 填充色分区（六轮）：轨迹左栏同款灰底；竖分隔线由宿主壳画（MainWindow._diffPaneHost，2026-10-08）

            var rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 头部：标题 + 打开文件 + 关闭（轨迹详情头部同族的小号排版）
            var header = new Grid { Height = 36 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _titleText = new TextBlock
            {
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = SessionManagerTheme.Text1,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 6, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(_titleText, 0);
            header.Children.Add(_titleText);
            _openFileLink = new TextBlock
            {
                Text = "打开文件 ▸",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = SessionManagerTheme.Accent,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
            };
            _openFileLink.MouseLeftButtonUp += (s, e) => OpenCurrentFile();
            Grid.SetColumn(_openFileLink, 1);
            header.Children.Add(_openFileLink);
            var close = new TextBlock
            {
                Text = "✕",
                FontSize = 12.5,
                Foreground = SessionManagerTheme.Text3,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 12, 0),
            };
            close.MouseLeftButtonUp += (s, e) => CloseRequested?.Invoke();
            close.MouseEnter += (s, e) => close.Foreground = SessionManagerTheme.Text1;
            close.MouseLeave += (s, e) => close.Foreground = SessionManagerTheme.Text3;
            Grid.SetColumn(close, 2);
            header.Children.Add(close);
            Grid.SetRow(header, 0);
            rootGrid.Children.Add(header);
            var hairline = new Border { Height = 1, Background = SessionManagerTheme.Border };
            hairline.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetRow(hairline, 0);
            rootGrid.Children.Add(hairline);

            _body = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _body,
                Background = Brushes.Transparent,
            };
            ChatHostControl.InstallSubtleScrollBarStyle(scroll, SessionManagerTheme.Panel);
            Grid.SetRow(scroll, 1);
            rootGrid.Children.Add(scroll);

            Content = rootGrid;
        }

        /// <summary>宿主（MainWindow）请求关闭面板。</summary>
        internal event Action CloseRequested;

        /// <summary>明暗真源＝聊天 PanelBg 颜色亮度（MainWindow.ApplyTheme 同款判定）——
        /// 不是 Config.DarkTheme 布尔（其默认 true 与 PanelBg 默认 #FFFFFF 可长期不一致）。</summary>
        private static bool AppDarkByPanelBg()
        {
            try
            {
                return WinAgent.UI.ThemeUtils.IsDarkHex(
                    Program.Config?.Agent?.PanelBg, System.Drawing.Color.White);
            }
            catch { return false; }
        }

        /// <summary>运行时换肤（ApplyTheme 调用）：重初始化令牌并按最后状态重渲染。</summary>
        internal void RefreshTheme()
        {
            SessionManagerTheme.Init(AppDarkByPanelBg());
            Background = SessionManagerTheme.Panel;   // 填充色分区（六轮）：轨迹左栏同款灰底；竖分隔线由宿主壳画（MainWindow._diffPaneHost，2026-10-08）
            if (_manifest != null) ShowManifest(_manifest, _onRolledBack);
            else if (_lastFreeDiff != null) ShowFree(_lastFreeTitle, _lastFreeDiff, _lastFreePath);
        }

        private void OpenCurrentFile()
        {
            try
            {
                if (!string.IsNullOrEmpty(_currentOpenPath) && System.IO.File.Exists(_currentOpenPath))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    { FileName = _currentOpenPath, UseShellExecute = true });
            }
            catch (Exception ex) { AppLogger.Warn("[DiffPane] 打开文件失败: " + ex.Message); }
        }

        // ── 轨迹详情块小件（CompactDetailPanel 同款：【节标签】+ 无框正文 + 底部发丝线）──

        private static TextBlock SectionLabel(string label, bool error = false)
        {
            return new TextBlock
            {
                Text = "【" + label + "】",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = error ? SessionManagerTheme.Error : SessionManagerTheme.Accent,
                Margin = new Thickness(8, 6, 8, 1),
            };
        }

        private static TextBox SectionText(string text, bool mono, bool error = false)
        {
            return new TextBox
            {
                Text = text,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                Margin = new Thickness(8, 0, 8, 4),
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                FontSize = mono ? 11 : 12,
                FontFamily = mono ? new FontFamily("Consolas") : new FontFamily("Microsoft YaHei UI, Microsoft YaHei"),
                Foreground = error ? SessionManagerTheme.Error : SessionManagerTheme.Text1,
            };
        }

        private static Border DetailBlock(params UIElement[] children)
        {
            var sp = new StackPanel();
            foreach (var c in children) sp.Children.Add(c);
            return new Border
            {
                Child = sp,
                BorderBrush = SessionManagerTheme.RowBorder,
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(6, 0, 6, 4),
                Padding = new Thickness(0, 0, 0, 4),
            };
        }

        private static TextBlock AccentLink(string label)
        {
            return new TextBlock
            {
                Text = label + " ▸",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = SessionManagerTheme.Accent,
                Cursor = Cursors.Hand,
                Margin = new Thickness(8, 0, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
        }

        // ── 模式 A：自由 diff（工具卡「查看改动/查看内容」）──
        internal void ShowFree(string title, LineDiffResult diff, string openablePath)
        {
            _lastFreeTitle = title; _lastFreeDiff = diff; _lastFreePath = openablePath;
            _manifest = null;
            _onRolledBack = null;
            _currentOpenPath = openablePath;
            _titleText.Text = title;
            _titleText.ToolTip = title;
            _openFileLink.Visibility = string.IsNullOrEmpty(openablePath) ? Visibility.Collapsed : Visibility.Visible;
            InternalFileCount = 0;
            InternalAddedLines = diff.Added;
            InternalRemovedLines = diff.Removed;
            InternalHunkCount = diff.HunkCount;

            _body.Children.Clear();
            // 2026-10-08 用户反馈：原「【改动】小节标签 + @@ hunk 头」整条冗余（标题已点名文件、
            // 统计行已概述增删）——diff 行直接跟在统计行之后，同块共用底部发丝线。
            var block = DetailBlock(
                SectionText("+" + diff.Added + " −" + diff.Removed + " · " + diff.HunkCount + " hunk(s)" +
                            (diff.Degraded ? "  [降级视图]" : "") + (diff.Truncated ? "  [已截断]" : ""), mono: false));
            ((StackPanel)block.Child).Children.Add(BuildDiffView(diff, showHunkHeaders: false));
            _body.Children.Add(block);
        }

        // ── 模式 B：轮 manifest（轨迹页「查看本轮改动」：文件列表 + diff + 勾选回滚）──
        internal void ShowManifest(CheckpointStore.Manifest manifest,
            Action<long, int, List<CheckpointStore.RollbackResult>> onRolledBack)
        {
            _manifest = manifest;
            _onRolledBack = onRolledBack;
            _lastFreeDiff = null;
            _currentOpenPath = null;
            var turnDir = CheckpointStore.TurnDir(manifest);
            _titleText.Text = "第 " + manifest.TurnSeq + " 轮改动 · " + manifest.Files.Count + " 个文件";
            _titleText.ToolTip = manifest.Label;
            _openFileLink.Visibility = Visibility.Collapsed;
            InternalFileCount = manifest.Files.Count;

            _body.Children.Clear();
            _fileChecks.Clear();
            _fileEntries.Clear();

            var listBlock = DetailBlock(SectionLabel("文件"));
            var listPanel = (StackPanel)listBlock.Child;
            foreach (var e in manifest.Files)
            {
                var dirty = CheckpointStore.IsDirty(e);
                _fileEntries.Add(e);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 3, 8, 0) };
                var cb = new CheckBox
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0),
                    IsChecked = !dirty && !e.Unrecoverable,
                };
                _fileChecks.Add(cb);
                row.Children.Add(cb);
                row.Children.Add(new TextBlock
                {
                    Text = System.IO.Path.GetFileName(e.OrigPath),
                    FontSize = 12,
                    Foreground = SessionManagerTheme.Text1,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = e.OrigPath,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 150,
                });
                var badge = new TextBlock { FontSize = 10.5, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                if (e.Unrecoverable) { badge.Text = "✕ 不可恢复"; badge.Foreground = SessionManagerTheme.Error; }
                else if (e.Created) { badge.Text = dirty ? "⚠ 新建·被改" : "+ 轮内新建"; badge.Foreground = dirty ? SessionManagerTheme.Error : SessionManagerTheme.Accent; }
                else if (dirty) { badge.Text = e.EndSha1 == null ? "⚠ 轮未正常结束" : "⚠ 已被后续修改"; badge.Foreground = SessionManagerTheme.Error; }
                else { badge.Foreground = SessionManagerTheme.Text3; }
                row.Children.Add(badge);
                var viewLink = new TextBlock
                {
                    Text = "diff ▸",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = SessionManagerTheme.Accent,
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                viewLink.MouseLeftButtonUp += (s, ev) => ShowEntryDiff(e, turnDir);
                row.Children.Add(viewLink);
                listPanel.Children.Add(row);
            }
            var rollbackLink = AccentLink("回滚选中文件…");
            rollbackLink.MouseLeftButtonUp += (s, e) => DoRollback();
            listPanel.Children.Add(rollbackLink);
            listPanel.Children.Add(new TextBlock
            {
                Text = "run_command 与外部进程的修改不在快照内；⚠ 徽标文件恢复会覆盖后续改动。",
                FontSize = 10.5,
                Foreground = SessionManagerTheme.Text3,
                Margin = new Thickness(8, 2, 8, 4),
                TextWrapping = TextWrapping.Wrap,
            });
            _body.Children.Add(listBlock);

            if (manifest.Files.Count > 0) ShowEntryDiff(manifest.Files[0], turnDir);
        }

        private void ShowEntryDiff(CheckpointStore.ManifestEntry e, string turnDir)
        {
            var diff = CheckpointStore.PreviewDiff(e, turnDir);
            InternalAddedLines = diff.Added;
            InternalRemovedLines = diff.Removed;
            InternalHunkCount = diff.HunkCount;
            _shownEntry = e;
            _currentOpenPath = e.OrigPath;
            _openFileLink.Visibility = System.IO.File.Exists(e.OrigPath) ? Visibility.Visible : Visibility.Collapsed;

            for (int i = _body.Children.Count - 1; i >= 0; i--)
                if (_body.Children[i] is Border b && ReferenceEquals(b.Tag, DiffSectionTag)) _body.Children.RemoveAt(i);
            var block = new Border
            {
                Tag = DiffSectionTag,
                Child = new StackPanel(),
                BorderBrush = SessionManagerTheme.RowBorder,
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(6, 0, 6, 4),
                Padding = new Thickness(0, 0, 0, 4),
            };
            var sp = (StackPanel)block.Child;
            sp.Children.Add(SectionLabel("改动 · " + System.IO.Path.GetFileName(e.OrigPath)));
            sp.Children.Add(new TextBlock
            {
                Text = e.OrigPath,
                FontSize = 10.5,
                Foreground = SessionManagerTheme.Text3,
                Margin = new Thickness(8, 0, 8, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = e.OrigPath,
            });
            sp.Children.Add(BuildDiffView(diff));
            _body.Children.Add(block);
        }

        private static readonly object DiffSectionTag = new object();

        /// <summary>GuiTest 自检入口：全选回滚（等价按钮路径的 store 调用 + 完成回调，
        /// 绕过确认弹窗）。</summary>
        internal System.Collections.Generic.List<CheckpointStore.RollbackResult> InternalRollbackAll()
        {
            var selected = _fileEntries.Select(e => e.OrigPath).ToList();
            var results = CheckpointStore.Rollback(_manifest, selected, forceDirty: true);
            try { _onRolledBack?.Invoke(_manifest.ConversationId, _manifest.TurnSeq, results); }
            catch (Exception ex) { AppLogger.Warn("[DiffPane] rollback callback: " + ex.Message); }
            return results;
        }

        private void DoRollback()
        {
            var selected = new List<string>();
            for (int i = 0; i < _fileEntries.Count && i < _fileChecks.Count; i++)
                if (_fileChecks[i].IsChecked == true) selected.Add(_fileEntries[i].OrigPath);
            if (selected.Count == 0)
            {
                MessageBox.Show("请先勾选要回滚的文件。", "回滚", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var unrecoverable = _fileEntries.Count(f => selected.Contains(f.OrigPath) && f.Unrecoverable);
            var msg = "将把 " + (selected.Count - unrecoverable) + " 个文件恢复到第 " + _manifest.TurnSeq + " 轮开始前的状态（勾选项中含 ⚠ 徽标的会覆盖后续改动）。此操作不可撤销。确定？";
            if (MessageBox.Show(msg, "回滚确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            var results = CheckpointStore.Rollback(_manifest, selected, forceDirty: true);
            var ok = results.Count(r => r.Restored);
            if (_manifest != null) ShowManifest(_manifest, _onRolledBack);
            else return;
            _onRolledBack?.Invoke(_manifest.ConversationId, _manifest.TurnSeq, results);
            _ = ok;
        }

        // ── 行级 diff 视图（左行号列 + 右只读 RichTextBox 正文；+/- 底色与 hunk 强调保留 diff 语义）。
        // 2026-10-08 可选可复制：TextBlock 不可选中——正文整块换成只读 RichTextBox（鼠标跨行
        // 选择、Ctrl+C / 右键 复制/全选），行号列留在文档外（复制不带行号）。两侧同字体同
        // 行高常量钉死对齐（TextBlock 与段落行高各自取字体度量，长 diff 累积漂移不可控）。
        //    共享给 DiffWindow（浮窗回落路径）——SessionManagerTheme 未初始化时兜底 Init
        //    （按 PanelBg 亮度，与面板同口径），防独立宿主（--difftest 直构 DiffWindow）拿到 null 刷子。──
        // showHunkHeaders=false（自由 diff 视图）隐藏 @@ hunk 头：Hunk 行还承载「…[已截断]」
        // 与降级提示等标记行，只过滤 "@@" 开头的真 hunk 头，标记行保留。──
        private const double DiffLineHeight = 15;   // 11px Consolas 的安全行高（正文段落与行号列共用）

        internal static System.Windows.Controls.Grid BuildDiffView(LineDiffResult vm, bool showHunkHeaders = true)
        {
            if (SessionManagerTheme.Text1 == null) SessionManagerTheme.Init(AppDarkByPanelBg());
            var mono = new FontFamily("Consolas, Global Monospace");
            var grid = new System.Windows.Controls.Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // 行号（不随复制）
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Margin = new Thickness(8, 0, 8, 2);

            var numbers = new StackPanel();
            var doc = new FlowDocument { PagePadding = new Thickness(0) };
            var typeface = new Typeface(mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double maxLineW = 0;
            int oldLn = 0, newLn = 0;
            foreach (var line in vm.Lines)
            {
                if (!showHunkHeaders && line.Kind == DiffLineKind.Hunk &&
                    (line.Text ?? "").StartsWith("@@", StringComparison.Ordinal)) continue;
                string no = "";
                switch (line.Kind)
                {
                    case DiffLineKind.Removed: oldLn++; no = "  " + oldLn; break;
                    case DiffLineKind.Added: newLn++; no = "  " + newLn; break;
                    case DiffLineKind.Hunk: no = ""; break;
                    default: oldLn++; newLn++; break;
                }
                numbers.Children.Add(new TextBlock
                {
                    Text = no,
                    FontFamily = mono,
                    FontSize = 11,
                    Foreground = SessionManagerTheme.Text3,
                    Margin = new Thickness(2, 0, 6, 0),
                    Height = DiffLineHeight,
                });

                Brush bg = null; Brush fg = SessionManagerTheme.Text1; var text = line.Text ?? "";
                if (line.Kind == DiffLineKind.Added) { text = "+" + text; bg = AlphaBrush(Brushes.MediumSeaGreen, 0.16); }
                else if (line.Kind == DiffLineKind.Removed) { text = "-" + text; bg = AlphaBrush(Brushes.IndianRed, 0.16); }
                else if (line.Kind == DiffLineKind.Hunk) { text = line.Text; fg = SessionManagerTheme.Accent; }
                text = text.Replace("\t", "    ");

                var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, 11, Brushes.Black);
                if (ft.Width > maxLineW) maxLineW = ft.Width;

                var p = new Paragraph
                {
                    Margin = new Thickness(0),
                    Padding = new Thickness(2, 0, 8, 0),
                    Background = bg,
                    LineHeight = DiffLineHeight,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                };
                p.Inlines.Add(new Run(text) { Foreground = fg });
                doc.Blocks.Add(p);
            }
            Grid.SetColumn(numbers, 0);
            grid.Children.Add(numbers);
            if (doc.Blocks.Count == 0) return grid;   // 空 diff：不出正文控件（空文档自带一个空白段落）

            // RichTextBox 无 NoWrap——按最宽行钉 PageWidth 防折行（折行会让行号列错位），
            // 视口更窄时内部横向滚动；+20 = 段落左右 Padding 与字体回退（CJK 等）量测余量。
            doc.PageWidth = Math.Ceiling(maxLineW) + 20;

            var rtb = new RichTextBox
            {
                IsReadOnly = true,               // 只读但可选中复制
                IsUndoEnabled = false,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontFamily = mono,
                FontSize = 11,
                Padding = new Thickness(0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,   // 高度随内容（外层滚动由宿主提供）
                Document = doc,
            };
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = "复制", Command = ApplicationCommands.Copy });
            menu.Items.Add(new MenuItem { Header = "全选", Command = ApplicationCommands.SelectAll });
            rtb.ContextMenu = menu;
            Grid.SetColumn(rtb, 1);
            grid.Children.Add(rtb);
            return grid;
        }

        private static Brush AlphaBrush(Brush baseBrush, double alpha)
        {
            if (baseBrush is SolidColorBrush sc)
            {
                var c = sc.Color;
                return new SolidColorBrush(Color.FromArgb((byte)(255 * alpha), c.R, c.G, c.B));
            }
            return baseBrush;
        }
    }
}

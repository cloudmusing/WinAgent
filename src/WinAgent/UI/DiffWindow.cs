using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinAgent.UI.Wpf;

namespace WinAgent
{
    /// <summary>
    /// 快照 diff / 回滚窗口（P0）：左文件列表 + 右统一 diff 视图（等宽、+/-/hunk 着色）。
    /// 回滚模式在文件行上加 CheckBox 与状态徽标（已被后续修改/不可恢复/轮内新建），
    /// 底部「回滚选中文件」→ 二次确认 → CheckpointStore.Rollback → 结果摘要。
    /// GuiTest 断言口：InternalAddedLines/InternalRemovedLines/InternalHunkCount/InternalFileCount
    /// （程序化计数，不靠人眼）。构造函数自调 DialogTheme.Init（现零调用者，不 Init 全是
    /// null 画刷——评审 D）。
    /// </summary>
    public class DiffWindow : Window
    {
        private readonly CheckpointStore.Manifest _manifest;
        private readonly bool _rollbackMode;
        private readonly Action<long, int, List<CheckpointStore.RollbackResult>> _onRolledBack;

        private sealed class FileVm
        {
            public CheckpointStore.ManifestEntry Entry;
            public LineDiffResult Diff;
            public bool Dirty;
        }

        private readonly List<FileVm> _files = new List<FileVm>();
        private ListBox _fileList;
        private ScrollViewer _diffPane;
        private StackPanel _diffContent;
        private TextBlock _statusLine;

        // GuiTest 断言口
        internal int InternalFileCount => _files.Count;
        internal int InternalAddedLines { get; private set; }
        internal int InternalRemovedLines { get; private set; }
        internal int InternalHunkCount { get; private set; }

        public DiffWindow(CheckpointStore.Manifest manifest, bool rollbackMode,
            Action<long, int, List<CheckpointStore.RollbackResult>> onRolledBack = null)
        {
            _manifest = manifest;
            _rollbackMode = rollbackMode;
            _onRolledBack = onRolledBack;

            DialogTheme.Init(AppConfigDark());
            BuildUi();
            LoadFiles();
            if (_files.Count > 0) SelectFile(0);
        }

        /// <summary>自由 diff 模式（2026-10-03 工具卡「查看改动」入口）：单份 diff 结果直显，
        /// 不依赖 checkpoint manifest——标题 + 统一 diff 视图 + 「打开文件」按钮。
        /// isAllAdded=true 时（write 内容视图）头部注明"新文件/全文为新增"。</summary>
        public DiffWindow(string title, LineDiffResult diff, string openablePath, bool isAllAdded = false)
        {
            DialogTheme.Init(AppConfigDark());
            Title = title;
            Width = 860; Height = 560;
            MinWidth = 640; MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = DialogTheme.WindowBg;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            root.Children.Add(new TextBlock
            {
                Text = title + (isAllAdded ? "（全文视图）" : "") + "   +" + diff.Added + " −" + diff.Removed +
                       (diff.Degraded ? "  [降级视图]" : "") + (diff.Truncated ? "  [已截断]" : ""),
                Foreground = DialogTheme.Text2,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 10, 12, 6),
            });

            var scroll = new ScrollViewer
            {
                Background = DialogTheme.WindowBg,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            scroll.Content = BuildDiffView(diff, showHunkHeaders: false);   // 与右侧栏面板同观感：不显示 @@ hunk 头（2026-10-08）
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 8, 12, 10) };
            _statusLine = new TextBlock
            {
                Text = "+" + diff.Added + " −" + diff.Removed + " · " + diff.HunkCount + " hunk(s)",
                Foreground = DialogTheme.Text2,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            bottom.Children.Add(_statusLine);
            if (!string.IsNullOrEmpty(openablePath))
            {
                var openBtn = new Button
                {
                    Content = "打开文件",
                    Style = DialogTheme.MakeSecondaryButtonStyle(),
                    Margin = new Thickness(12, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                openBtn.Click += (s, e) =>
                {
                    try
                    {
                        if (System.IO.File.Exists(openablePath))
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            { FileName = openablePath, UseShellExecute = true });
                    }
                    catch (Exception ex) { WinAgent.Core.Services.AppLogger.Warn("[DiffWindow] 打开文件失败: " + ex.Message); }
                };
                bottom.Children.Add(openBtn);
            }
            var closeBtn = new Button
            {
                Content = "关闭",
                Style = DialogTheme.MakeSecondaryButtonStyle(),
                Margin = new Thickness(8, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            closeBtn.Click += (s, e) => Close();
            bottom.Children.Add(closeBtn);
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);

            Content = root;
        }

        /// <summary>统一 diff 行级视图：行绘制抽共享 DiffPane.BuildDiffView
        /// （右侧栏面板与浮窗同源，2026-10-03；2026-10-08 起正文可选可复制）。</summary>
        private System.Windows.Controls.Grid BuildDiffView(LineDiffResult vm, bool showHunkHeaders = true)
            => DiffPane.BuildDiffView(vm, showHunkHeaders);

        private static bool AppConfigDark()
        {
            // 明暗真源＝聊天 PanelBg 亮度（与 MainWindow.ApplyTheme/DiffPane 同口径）；
            // Config.DarkTheme 布尔可与实际配色不一致（用户实测填充色不跟主题，2026-10-03）
            try
            {
                return WinAgent.UI.ThemeUtils.IsDarkHex(
                    Program.Config?.Agent?.PanelBg, System.Drawing.Color.White);
            }
            catch { return false; }
        }

        private void BuildUi()
        {
            Title = (_rollbackMode ? "回滚确认" : "本轮改动") +
                " — 第 " + _manifest.TurnSeq + " 轮 · " + _manifest.Files.Count + " 个文件" +
                (_manifest.Label != "" ? " · " + _manifest.Label : "");
            Width = 980; Height = 640;
            MinWidth = 720; MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = DialogTheme.WindowBg;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 头部说明行
            var head = new TextBlock
            {
                Text = _rollbackMode
                    ? "勾选要恢复到轮前状态的文件。徽标含义：⚠ 已被后续修改（恢复会覆盖后续改动） · ✕ 不可恢复（快照超限） · + 轮内新建（回滚=删除）。"
                    : "快照（轮前字节）vs 当前文件。run_command 与外部进程的修改不在快照覆盖内。",
                Foreground = DialogTheme.Text2,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(14, 10, 14, 6),
            };
            Grid.SetRow(head, 0);
            root.Children.Add(head);

            // 主区：左文件列表 + 右 diff
            var main = new Grid();
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300, GridUnitType.Pixel) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(main, 1);
            root.Children.Add(main);

            _fileList = new ListBox
            {
                Background = DialogTheme.CardBg,
                BorderBrush = DialogTheme.Hairline,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Margin = new Thickness(0, 0, 0, 0),
            };
            Grid.SetColumn(_fileList, 0);
            main.Children.Add(_fileList);
            _fileList.SelectionChanged += (s, e) =>
            {
                if (_fileList.SelectedIndex >= 0 && _fileList.SelectedIndex < _files.Count)
                    SelectFile(_fileList.SelectedIndex);
            };

            _diffPane = new ScrollViewer
            {
                Background = DialogTheme.WindowBg,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            _diffContent = new StackPanel();
            _diffPane.Content = _diffContent;
            Grid.SetColumn(_diffPane, 1);
            main.Children.Add(_diffPane);

            // 底部：状态行 + （回滚模式）按钮
            var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 8, 14, 10) };
            _statusLine = new TextBlock
            {
                Foreground = DialogTheme.Text2,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            bottom.Children.Add(_statusLine);
            if (_rollbackMode)
            {
                var btn = new Button
                {
                    Content = "回滚选中文件…",
                    Style = DialogTheme.MakePrimaryButtonStyle(),
                    Margin = new Thickness(0, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                btn.Click += (s, e) => DoRollback();
                bottom.Children.Add(btn);
            }
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);

            Content = root;
        }

        private void LoadFiles()
        {
            var turnDir = CheckpointStore.TurnDir(_manifest);
            foreach (var e in _manifest.Files)
            {
                var vm = new FileVm
                {
                    Entry = e,
                    Diff = CheckpointStore.PreviewDiff(e, turnDir),
                    Dirty = CheckpointStore.IsDirty(e),
                };
                _files.Add(vm);

                var item = new ListBoxItem { Padding = new Thickness(8, 5, 8, 5) };
                var row = new StackPanel { Orientation = Orientation.Horizontal };

                if (_rollbackMode)
                {
                    var cb = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), IsChecked = !vm.Dirty && !e.Unrecoverable };
                    row.Children.Add(cb);
                }

                var name = new TextBlock
                {
                    Text = System.IO.Path.GetFileName(e.OrigPath),
                    Foreground = DialogTheme.Text1,
                    FontSize = 12.5,
                    ToolTip = e.OrigPath,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 180,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                row.Children.Add(name);

                var badge = new TextBlock
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 10.5,
                    Margin = new Thickness(6, 0, 0, 0),
                };
                if (e.Unrecoverable) { badge.Text = "✕ 不可恢复"; badge.Foreground = Brushes.OrangeRed; }
                else if (e.Created) { badge.Text = vm.Dirty ? "⚠ 新建·被改" : "+ 轮内新建"; badge.Foreground = vm.Dirty ? Brushes.OrangeRed : DialogTheme.Accent; }
                else if (vm.Dirty) { badge.Text = e.EndSha1 == null ? "⚠ 轮未正常结束" : "⚠ 已被后续修改"; badge.Foreground = Brushes.OrangeRed; }
                else { badge.Text = "+" + vm.Diff.Added + " −" + vm.Diff.Removed; badge.Foreground = DialogTheme.Text3; }
                row.Children.Add(badge);

                item.Content = row;
                _fileList.Items.Add(item);
            }
        }

        private void SelectFile(int index)
        {
            var vm = _files[index];
            _diffContent.Children.Clear();
            InternalAddedLines = vm.Diff.Added;
            InternalRemovedLines = vm.Diff.Removed;
            InternalHunkCount = vm.Diff.HunkCount;

            // 文件头
            _diffContent.Children.Add(new TextBlock
            {
                Text = vm.Entry.OrigPath + "   (+" + vm.Diff.Added + " −" + vm.Diff.Removed + ")" +
                       (vm.Diff.Degraded ? "  [降级视图]" : "") + (vm.Diff.Truncated ? "  [已截断]" : ""),
                Foreground = DialogTheme.Text2,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 8, 10, 6),
            });

            // 行级视图抽共享 DiffPane.BuildDiffView（2026-10-08：与右侧栏面板/自由模式同源，
            // 正文可选可复制；原先此处另维护一套逐行 TextBlock 绘制，刷子口径还不一致）
            _diffContent.Children.Add(DiffPane.BuildDiffView(vm.Diff));

            _statusLine.Text = "文件 " + (index + 1) + "/" + _files.Count +
                " · +" + vm.Diff.Added + " −" + vm.Diff.Removed + " · " + vm.Diff.HunkCount + " hunk(s)";
        }

        private void DoRollback()
        {
            var selected = new List<string>();
            for (int i = 0; i < _files.Count; i++)
            {
                if (!(_fileList.Items[i] is ListBoxItem item) || !(item.Content is StackPanel row)) continue;
                var cb = row.Children.OfType<CheckBox>().FirstOrDefault();
                if (cb?.IsChecked == true) selected.Add(_files[i].Entry.OrigPath);
            }
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "请先勾选要回滚的文件。", "回滚", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dirtySelected = _files.Where(f => selected.Contains(f.Entry.OrigPath) && f.Dirty && !f.Entry.Unrecoverable).ToList();
            var unrecoverable = _files.Count(f => selected.Contains(f.Entry.OrigPath) && f.Entry.Unrecoverable);
            var msg = "将把 " + (selected.Count - unrecoverable) + " 个文件恢复到第 " + _manifest.TurnSeq + " 轮开始前的状态";
            if (dirtySelected.Count > 0)
                msg += "；其中 " + dirtySelected.Count + " 个已被后续修改，恢复将覆盖这些后续改动";
            msg += "。此操作不可撤销（但新的轮快照会继续保护之后的编辑）。确定？";
            if (MessageBox.Show(this, msg, "回滚确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            // dirty 文件用户已在勾选+确认两层显式同意 → forceDirty=true（§1.1 TOCTOU 口径：
            // Rollback 内部仍即时重算 sha1，与 endSha1 不符即标 Dirty 跳过非强制路径）
            var results = CheckpointStore.Rollback(_manifest, selected, forceDirty: true);
            var ok = results.Count(r => r.Restored);
            var skipped = results.Count(r => !r.Restored && string.IsNullOrEmpty(r.Error));
            _statusLine.Text = "已回滚 " + ok + " 个文件" + (skipped > 0 ? "，" + skipped + " 个跳过" : "") + "。";

            // 轮内新建文件删除后：从列表移除并刷新徽标
            for (int i = _files.Count - 1; i >= 0; i--)
            {
                if (selected.Contains(_files[i].Entry.OrigPath) && results.First(r => r.Path == _files[i].Entry.OrigPath).Restored)
                {
                    if (_files[i].Entry.Created)
                    {
                        _files.RemoveAt(i);
                        _fileList.Items.RemoveAt(i);
                    }
                    else
                    {
                        _files[i].Dirty = false;
                    }
                }
            }
            if (_files.Count > 0) SelectFile(Math.Min(0, _files.Count - 1));
            else { _diffContent.Children.Clear(); }

            _onRolledBack?.Invoke(_manifest.ConversationId, _manifest.TurnSeq, results);
        }

        /// <summary>GuiTest 自检入口：全选回滚（等价按钮路径的 store 调用 + 完成回调，
        /// 绕过确认弹窗——弹窗交互本身不在确定性自检面内）。</summary>
        internal System.Collections.Generic.List<CheckpointStore.RollbackResult> InternalRollbackAll()
        {
            var selected = _files.Select(f => f.Entry.OrigPath).ToList();
            var results = CheckpointStore.Rollback(_manifest, selected, forceDirty: true);
            var ok = results.Count(r => r.Restored);
            var skipped = results.Count(r => !r.Restored);
            try
            {
                _onRolledBack?.Invoke(_manifest.ConversationId, _manifest.TurnSeq, results);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
            _statusLine.Text = "已回滚 " + ok + " 个文件" + (skipped > 0 ? "，" + skipped + " 个跳过" : "") + "。";
            return results;
        }

    }
}

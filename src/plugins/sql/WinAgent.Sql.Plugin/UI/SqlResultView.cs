using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WpfSettings = WinAgent.Sql.Plugin.SqlTheme;

namespace WinAgent.Sql.Plugin
{
    /// <summary>
    /// SQL 结果区（方案 v2 §2.5）：多结果集子页签（结果1..N）+ 消息页签，手工页签行
    ///（终端页签同款 Border 自绘，避免 TabControl 整套重模板）。DataGrid 落地策略：
    /// **禁 Auto 列宽**（反虚拟化）——按物化字符串采样算显式像素宽（MaxWidth=380+省略号），
    /// RowHeight=24 钉死、Recycling、外层不包 ScrollViewer；重名列已在物化层去重。
    /// </summary>
    public sealed class SqlResultView : Grid
    {
        private readonly StackPanel _tabRow = new StackPanel { Orientation = Orientation.Horizontal };
        // 空结果区也得是白卡（2026-10-31 用户实录"无结果时填充色和左侧数据树连成一片"）：
        // 面板底色是灰的，内容层不铺白时整片结果区与左树同色，分不清边界
        private readonly Grid _content = new Grid { Background = WpfSettings.CardBg };
        private readonly List<Border> _tabs = new List<Border>();
        private readonly List<Border> _tabUnderlines = new List<Border>();   // 页签底缘激活直线（与 _tabs 对齐）
        private readonly List<FrameworkElement> _pages = new List<FrameworkElement>();
        private int _active = -1;
        private Border _tabHost;          // 页签行宿主（分隔线随主题重刷）
        private TextBox _msgBox;          // 消息页（前景随主题重刷——构建时按 Ok/错误取色）
        private bool _msgOk;
        private Border _maxBtn;           // 最大化/还原（2026-10-26 用户需求：结果区右上 ⛶/✕）
        private Border _closeBtn;         // 关闭（隐藏结果区——与工具行"结果"开关联动）
        // 计划页（v4 §2.2）：Show() 全量重建不销毁计划页——_planView 缓存+重建后重挂不激活
        //（评审 UI P0 裁定=保留）；导出按钮在计划页内容区右上（页签头是固定 TextBlock，评审 UI P2）
        private SqlPlanView _planView;
        private TextBox _planBox;
        private TextBlock _planStatus;
        private SqlPlanGraphControl _planGraph;     // 图形档（v4 §4.3：SSMS 参考右→左布局）
        private Border _planToggle;                 // 树/图形切换
        private FrameworkElement _planTreeHost;     // 树文本宿主（切换显隐）
        private readonly SqlResultStatusBar _statusBar;   // 固定状态条（2026-11-05 起可外挂：SqlPane 注入=提为右列常驻行；自建=挂本 view 第三行）
        // 导出落盘后的瞬态提示（2026-10-30 用户需求：CSV/XLSX 保存完毕必须弹提示）：
        // 结果区右下角覆盖层，2.6s 自动淡出；不挡命中，不占布局
        private readonly Border _toast;
        private readonly TextBlock _toastText;
        private readonly System.Windows.Threading.DispatcherTimer _toastTimer;
        private bool _toastError;
        private int _toastGen;   // 淡出动画期间再弹新提示：旧动画 Completed 不得把新提示藏掉
        /// <summary>提示停留时长（单测调小验证自动淡出；生产 2.6s）。</summary>
        internal static int ToastHoldMs = 2600;

        /// <summary>最大化/还原切换请求（宿主 SqlPane 持有行布局，本控件只发请求）。</summary>
        public event Action ToggleMaximizeRequested;
        /// <summary>图形计划推荐脚本送编辑器请求（缺失索引 CREATE INDEX——mssql "打开脚本" 同款，2026-10-26）。</summary>
        public event Action<string> PlanScriptRequested;
        /// <summary>关闭（隐藏结果区）请求。</summary>
        public event Action CloseRequested;

        /// <summary>激活页签变化（2026-11-05 各页签独立）：用户手点/新结果默认激活/切编辑器
        /// 页签恢复，全都经此上报——SqlPane 落到活动编辑器页签上记账。</summary>
        internal event Action<int> ActiveTabChanged;

        /// <summary>externalBar=宿主外挂状态条（2026-11-05 用户裁定「状态栏一直在显示」：SqlPane
        /// 把状态条提为右列固定行——注入时不挂进本 view（只建 页签条/内容 两行），Bind/SetStatus/
        /// ApplyTheme 走字段引用作用于外挂条；不注入=自建挂第三行（直建测试旧口径不变）。
        /// internal：SqlResultStatusBar 是 internal 类型，public 构造带不了它（调用方全在本程序集）。</summary>
        internal SqlResultView(SqlResultStatusBar externalBar = null)
        {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            if (externalBar == null) RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
            _maxBtn = MakeHeaderButton("⛶", "最大化结果区（编辑器收起）");
            _maxBtn.MouseLeftButtonUp += (s, e) => { var h = ToggleMaximizeRequested; if (h != null) h(); };
            _closeBtn = MakeHeaderButton("✕", "关闭结果区（工具行「结果」图标可重开）");
            _closeBtn.MouseLeftButtonUp += (s, e) => { var h = CloseRequested; if (h != null) h(); };
            var headBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            headBtns.Children.Add(_maxBtn);
            headBtns.Children.Add(_closeBtn);
            var head = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(headBtns, Dock.Right);
            DockPanel.SetDock(_tabRow, Dock.Left);
            head.Children.Add(headBtns);
            head.Children.Add(_tabRow);   // LastChildFill：页签吃余宽（超宽截断由外层容器处理）
            var row0 = new Border
            {
                Child = head,
                BorderThickness = new Thickness(0),   // 底线退役（2026-10-29 用户裁定：区域不再用框线）,
                BorderBrush = WpfSettings.Divider,
                Padding = new Thickness(8, 4, 4, 4),
                // 页签条灰壳（2026-10-29 新配色：与工具行同一 #F8F8F8，结果区页签从灰壳里浮出）
                Background = WpfSettings.SubWindowBg,
            };
            _tabHost = row0;
            SetRow(row0, 0);
            Children.Add(row0);
            SetRow(_content, 1);
            Children.Add(_content);
            _statusBar = externalBar ?? new SqlResultStatusBar();
            if (externalBar == null)
            {
                SetRow(_statusBar, 2);
                Children.Add(_statusBar);
            }
            // 导出提示浮层：挂在根网格（ClearAll 只清 _content，浮层不能被重建冲掉），
            // 右下角、不占布局、不吃命中（IsHitTestVisible=false 让点击穿到网格）
            _toastText = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            _toast = new Border
            {
                Child = _toastText,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 16, 40),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
            };
            ApplyToastTheme();
            SetRow(_toast, 1);
            SetZIndex(_toast, 10);
            Children.Add(_toast);
            _toastTimer = new System.Windows.Threading.DispatcherTimer();
            _toastTimer.Tick += (s, e) => FadeOutToast();
        }

        /// <summary>最大化视觉态切换（⛶=可最大化/▣=可还原——宿主在切换布局后回写）。</summary>
        public void SetMaximizedVisual(bool maximized)
        {
            var t = _maxBtn.Child as TextBlock;
            if (t != null)
            {
                t.Text = maximized ? "▣" : "⛶";
                t.Foreground = maximized ? WpfSettings.AccentBrush : WpfSettings.TextSecondary;
            }
            _maxBtn.ToolTip = maximized ? "还原结果区（编辑器回来）" : "最大化结果区（编辑器收起）";
        }

        /// <summary>结果区右上小按钮（页签行内嵌，16px 紧凑款——MakeToolButton 的半号）。</summary>
        private static Border MakeHeaderButton(string glyph, string tip)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(2, 0, 0, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                BorderBrush = WpfSettings.CardBorder,
                Cursor = Cursors.Hand,
                ToolTip = tip,
                Child = new TextBlock { Text = glyph, FontSize = 11, Foreground = WpfSettings.TextSecondary },
            };
            b.MouseEnter += (s, e) => b.Background = WpfSettings.ListHover;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            return b;
        }

        /// <summary>展示一次批次结果（工具与面板执行共用——面板直接调，事件链版本键控去重）。</summary>
        public void Show(SqlBatchResult res, string sql)
        {
            ClearAll();
            int tabIndex = 0;
            foreach (var set in res.Sets)
            {
                tabIndex++;
                AddTab("结果" + tabIndex, BuildResultPage(set));
            }
            // 消息页签：耗时/受影响行数/PRINT/错误
            var msg = new System.Text.StringBuilder();
            msg.AppendLine("耗时 " + res.ElapsedMs + "ms"
                + (string.IsNullOrEmpty(sql) ? "" : " · " + SqlBatchResult.FirstLine(sql, 60)));
            foreach (var m in res.Messages) msg.AppendLine(m);
            if (res.Cancelled) msg.AppendLine("[已取消]");
            if (!res.Ok && !string.IsNullOrEmpty(res.Error)) msg.AppendLine("[错误] " + res.Error);
            var msgBox = new TextBox
            {
                Text = msg.ToString(),
                IsReadOnly = true,
                IsReadOnlyCaretVisible = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = res.Ok ? WpfSettings.TextSecondary : WpfSettings.DangerRed,
                FontSize = 12,
                Padding = new Thickness(8, 6, 8, 6),
            };
            _msgBox = msgBox;
            _msgOk = res.Ok;
            // 消息页右键（2026-11-07 手动 AI 撤销后只剩复制）
            var msgMenu = new ContextMenu();
            var miCopyMsg = new MenuItem { Header = "复制消息" };
            miCopyMsg.Click += (s, e) => { try { Clipboard.SetText(msgBox.Text ?? ""); } catch { } };
            msgMenu.Items.Add(miCopyMsg);
            msgBox.ContextMenu = msgMenu;
            SqlSubtleScrollBar.InstallEditor(msgBox);   // 滚动条同编辑器款（2026-10-29 用户裁定）
            AddTab("消息", msgBox);
            // 计划页保留裁定（v4 §2.2）：Show 重建后重挂缓存的计划页（不激活——默认激活逻辑不变）
            if (_planView != null) MountPlanTab(activate: false);
            // 默认激活：有错误→消息页；否则首个结果页
            Activate(res.Ok ? 0 : _tabs.Count - 1);
        }

        /// <summary>底部固定状态条的右端执行状态（完成 Xms/失败/已取消——2026-11-03 用户裁定
        /// 从命令栏结果图标右侧迁入；消息/计划页也保留）。</summary>
        public void SetStatus(string text)
        {
            _statusBar.SetStatusText(text);
        }

        /// <summary>展示/更新计划页（v4 §2.2）：缓存+挂页签+激活。档位切换（预估↔实际）重置回
        /// 默认图形视图——2026-11-03「实际执行计划默认也要显示图形视图」。</summary>
        public void ShowPlan(SqlPlanView plan)
        {
            if (plan == null) return;
            bool kindChanged = _planView == null || _planView.Kind != plan.Kind;
            _planView = plan;
            MountPlanTab(activate: true, forceGraph: kindChanged);
        }

        private void MountPlanTab(bool activate, bool forceGraph = false)
        {
            // 已有计划页=原位更新（防重判页根：_pages 存的是页根，_planBox 只是页内子元素永不命中——
            // 修复前每次预估点击都新建一个「计划」页签，越点越多）
            if (_planPage != null && _pages.Contains(_planPage))
            {
                FillPlanBox();
                if (forceGraph) SetPlanGraphMode(true);
                else if (_planGraph != null && _planGraph.Visibility == Visibility.Visible)
                    _planGraph.SetModel(BuildPlanModel(), CurrentTabTitle());   // 图形档同步新计划
                if (activate) Activate(_pages.IndexOf(_planPage));
                return;
            }
            var page = BuildPlanPage();
            _planPage = page;
            AddTab("计划", page);
            if (activate) Activate(_tabs.Count - 1);
        }

        private FrameworkElement _planPage;

        private FrameworkElement BuildPlanPage()
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var head = new DockPanel { Margin = new Thickness(8, 4, 4, 2), LastChildFill = true };
            _planStatus = new TextBlock
            {
                FontSize = 11,
                Foreground = WpfSettings.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var exportBtn = MakeHeaderButton("⤓ .sqlplan", "导出计划原文（SSMS 可打开；多语句批将拆为多个文件）");
            exportBtn.MouseLeftButtonUp += (s, e) => ExportPlan();
            DockPanel.SetDock(exportBtn, Dock.Left);   // 左移（2026-11-03：让出右上给图标竖条浮层）
            _planToggle = MakeHeaderButton("◧ 图形", "切换 树文本 / 图形计划（mssql 复刻：根在左、SELECT 语句根节点、80×80 图标节点、log 行数边宽、tooltip/属性面板/查找节点/高亮最贵/缩放）");
            _planToggle.MouseLeftButtonUp += (s, e) => TogglePlanGraph();
            DockPanel.SetDock(_planToggle, Dock.Left);
            head.Children.Add(exportBtn);
            head.Children.Add(_planToggle);
            head.Children.Add(_planStatus);
            SetRow(head, 0);
            root.Children.Add(head);
            _planTreeHost = new Grid();   // 树文本宿主（图形切换时整组显隐）
            _planBox = new TextBox
            {
                IsReadOnly = true,
                IsReadOnlyCaretVisible = true,
                FontFamily = new FontFamily("Consolas, Courier New"),   // 树形 │├└ 对齐（评审 UI P2）
                FontSize = 12,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = WpfSettings.TextPrimary,
                Padding = new Thickness(8, 6, 8, 6),
            };
            (_planTreeHost as Grid).Children.Add(_planBox);
            SqlSubtleScrollBar.InstallEditor(_planBox);   // 滚动条同编辑器款
            // 树文本档右键（2026-11-04「引用到会话」裁定 0.13）：整体替换 TextBox 默认菜单
            //（保留 复制/全选 编辑项）+ 本语句/全部执行计划引用项（与图形档同源同管线）。
            // 引用项在 Opened 时按当前 _planView 重建——计划更新后菜单不陈旧；「语句 N」按
            // 拍平语句序（一个 doc 可含多 StmtSimple，与图形模型 Statements 同口径）。
            var miPlanCopy = new MenuItem { Header = "复制", InputGestureText = "Ctrl+C" };
            miPlanCopy.Click += (s, e) => _planBox.Copy();
            var miPlanAll = new MenuItem { Header = "全选", InputGestureText = "Ctrl+A" };
            miPlanAll.Click += (s, e) => _planBox.SelectAll();
            var planMenu = new ContextMenu();
            planMenu.Items.Add(miPlanCopy);
            planMenu.Items.Add(miPlanAll);
            planMenu.Items.Add(new Separator());
            planMenu.Opened += (s, e) =>
            {
                miPlanCopy.IsEnabled = _planBox.SelectionLength > 0;
                RebuildPlanBoxQuoteItems(planMenu);
            };
            _planBox.ContextMenu = planMenu;
            SetRow(_planTreeHost, 1);
            root.Children.Add(_planTreeHost);
            FillPlanBox();
            SetPlanGraphMode(true);   // 默认图形视图（2026-11-03 用户裁定「默认显示图」；mssql 计划即图形形态）
                                      // 用显式设置而非切换：Show 重建计划页时旧图形控件仍是可见态，切换会翻成树文本
            return root;
        }

        /// <summary>树 ↔ 图形切换（图形档=mssql 复刻：根在左/SELECT 语句根节点/React-Flow 形态；首次点开懒建控件）。</summary>
        private void TogglePlanGraph()
        {
            SetPlanGraphMode(_planGraph == null || _planGraph.Visibility != Visibility.Visible);
        }

        /// <summary>显式设置树/图形档（幂等；计划页重建后图形控件摘离旧页挂回新页，缩放/属性面板状态不丢）。</summary>
        private void SetPlanGraphMode(bool toGraph)
        {
            if (_planGraph == null)
            {
                _planGraph = new SqlPlanGraphControl();
                // 引用到会话回告（2026-11-04）：图控件右键引用的 flash 落计划页状态行（导出回告同位）
                _planGraph.QuoteFlash = m => { if (_planStatus != null) _planStatus.Text = m; };
                _planGraph.OpenScriptRequested += script => { var h = PlanScriptRequested; if (h != null) h(script); };
                // 图标条 Save Plan/Open XML/Open Query（mssql reactFlowIconMenu 同款入口）
                _planGraph.SavePlanRequested += ExportPlan;
                _planGraph.ShowXmlRequested += () =>
                {
                    if (_planToggle == null) return;
                    bool toTree = _planGraph.Visibility == Visibility.Visible;
                    if (toTree) TogglePlanGraph();   // 切回树文本页（就是计划 XML 原文）
                };
                _planGraph.ShowQueryRequested += q => { var h = PlanScriptRequested; if (h != null) h(q); };
                _planGraph.Visibility = Visibility.Collapsed;
            }
            var host = _planTreeHost.Parent as Grid;   // 计划页重建后 _planTreeHost 是新页里的宿主
            if (host != null && !ReferenceEquals(_planGraph.Parent, host))
            {
                var old = _planGraph.Parent as Panel;
                if (old != null) old.Children.Remove(_planGraph);
                SetRow(_planGraph, 1);
                host.Children.Add(_planGraph);
            }
            _planGraph.Visibility = toGraph ? Visibility.Visible : Visibility.Collapsed;
            _planTreeHost.Visibility = toGraph ? Visibility.Collapsed : Visibility.Visible;
            if (_planToggle != null)
            {
                var t = _planToggle.Child as TextBlock;
                if (t != null) t.Text = toGraph ? "▤ 树" : "◧ 图形";
            }
            if (toGraph)
                _planGraph.SetModel(BuildPlanModel(), CurrentTabTitle());   // 切换/重建时重喂（计划可能已更新）
        }

        /// <summary>计划引用 Title 前缀的活动页签名（ShowPlan 路径均为活动页签场景；无页签=null）。</summary>
        private static string CurrentTabTitle()
        {
            var t = SqlTabRegistry.Active;
            return t != null ? t.Title : null;
        }

        /// <summary>当前计划 → 图形模型（Kind 决定行数口径：实际计划=ActualRows——mssql 复刻口径）。</summary>
        private SqlPlanGraphModel BuildPlanModel()
        {
            if (_planView == null) return null;
            return SqlPlanGraphModel.Build(_planView.PlanDocs, _planView.Kind == SqlPlanKind.Actual);
        }

        private void FillPlanBox()
        {
            if (_planBox == null || _planView == null) return;
            var v = _planView;
            var head = "// plan " + (v.Kind == SqlPlanKind.Actual ? "actual" : "estimated")
                + "  elapsed=" + v.ElapsedMs + "ms  statements=" + v.PlanDocs.Count
                + (v.Truncated ? "  ⚠ 截断" : "")
                + (string.IsNullOrEmpty(v.Sql) ? "" : "  · " + SqlBatchResult.FirstLine(v.Sql, 60));
            _planBox.Text = head + "\n" + SqlPlanFormatter.Format(v.PlanDocs, v.Kind == SqlPlanKind.Actual);
            if (_planStatus != null) _planStatus.Text = "执行计划（" + (v.Kind == SqlPlanKind.Actual ? "实际" : "预估") + "）";
        }

        private void ExportPlan()
        {
            var v = _planView;
            if (v == null || v.PlanDocs.Count == 0) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = v.PlanDocs.Count > 1 ? "导出执行计划（将保存 " + v.PlanDocs.Count + " 个文件——SSMS 单文件单根，不拼接）" : "导出执行计划",
                Filter = "SQL Server 执行计划 (*.sqlplan)|*.sqlplan|所有文件 (*.*)|*.*",
                FileName = "plan_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".sqlplan",
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                var files = BuildPlanExportFiles(dlg.FileName, v.PlanDocs);
                foreach (var f in files)
                    System.IO.File.WriteAllText(f.Key, f.Value, new System.Text.UTF8Encoding(false));
                if (_planStatus != null)
                    _planStatus.Text = "已导出 " + files.Count + " 个文件: " + files[0].Key + (files.Count > 1 ? " …" : "");
            }
            catch (Exception ex)
            {
                if (_planStatus != null) _planStatus.Text = "导出失败: " + ex.Message;
            }
        }

        /// <summary>导出纯逻辑（无库可测）：单文档=原路径；多文档=..._N.sqlplan 逐文档（SSMS 单文件
        /// 单根——拼接非合法 XML，不拼接，v4 §2.4）。</summary>
        internal static List<KeyValuePair<string, string>> BuildPlanExportFiles(string basePath, List<string> docs)
        {
            var files = new List<KeyValuePair<string, string>>();
            if (docs == null || docs.Count == 0) return files;
            if (docs.Count == 1)
            {
                files.Add(new KeyValuePair<string, string>(basePath, docs[0]));
                return files;
            }
            var dir = System.IO.Path.GetDirectoryName(basePath) ?? "";
            var name = System.IO.Path.GetFileNameWithoutExtension(basePath);
            for (int i = 0; i < docs.Count; i++)
                files.Add(new KeyValuePair<string, string>(System.IO.Path.Combine(dir, name + "_" + (i + 1) + ".sqlplan"), docs[i]));
            return files;
        }

        // ──「引用到会话」（2026-11-04）：树文本档菜单触发体（图形档在 SqlPlanGraphControl）──

        /// <summary>树文本档菜单引用项重建（Opened/探针共用）：清旧引用项（保留 复制/全选/分隔
        /// 前 3 项）后按当前 _planView 拍平语句重建——计划更新后菜单不陈旧。</summary>
        private void RebuildPlanBoxQuoteItems(ContextMenu planMenu)
        {
            for (int i = planMenu.Items.Count - 1; i >= 3; i--) planMenu.Items.RemoveAt(i);
            var v = _planView;
            if (v == null || v.PlanDocs.Count == 0) return;
            var model = SqlPlanGraphModel.Build(v.PlanDocs, v.Kind == SqlPlanKind.Actual);
            if (model.Statements.Count <= 1)
            {
                var sg0 = model.Statements.Count == 1 ? model.Statements[0] : null;
                var mi1 = new MenuItem { Header = "引用本语句执行计划到会话" };
                mi1.Click += (s2, e2) => DoPlanQuote(sg0, v);
                planMenu.Items.Add(mi1);
                return;
            }
            foreach (var sg in model.Statements)
            {
                var miN = new MenuItem { Header = "引用语句 " + sg.Index + " 执行计划到会话（" + QuoteSummary(sg.QueryText, 24) + "）" };
                miN.Click += (s2, e2) => DoPlanQuote(sg, v);
                planMenu.Items.Add(miN);
            }
            var miAll = new MenuItem { Header = "引用全部执行计划到会话" };
            miAll.Click += (s2, e2) => DoPlanQuoteAll(v);
            planMenu.Items.Add(miAll);
        }

        /// <summary>引用一条语句计划（sg=null 且单语句时由调用方传 Statements[0]；此重载兜底单语句）。</summary>
        private void DoPlanQuote(SqlPlanStatementGraph sg, SqlPlanView v)
        {
            if (v == null) return;
            if (sg == null) { DoPlanQuoteAll(v); return; }
            SqlSessionQuote.Send(
                SqlSessionQuote.BuildPlanStatement(CurrentTabTitle(), sg, v.Kind == SqlPlanKind.Actual),
                m => { if (_planStatus != null) _planStatus.Text = m; });
        }

        private void DoPlanQuoteAll(SqlPlanView v)
        {
            if (v == null || v.PlanDocs.Count == 0) return;
            SqlSessionQuote.Send(
                SqlSessionQuote.BuildPlanAll(CurrentTabTitle(), v.PlanDocs, v.Kind == SqlPlanKind.Actual),
                m => { if (_planStatus != null) _planStatus.Text = m; });
        }

        /// <summary>菜单项括注的语句首行摘要（SqlPlanGraphControl.QuoteHeadLine 同款；截 max）。</summary>
        internal static string QuoteSummary(string s, int max)
        {
            var t = (s ?? "").Trim();
            var nl = t.IndexOfAny(new[] { '\r', '\n' });
            if (nl >= 0) t = t.Substring(0, nl);
            return t.Length <= max ? t : t.Substring(0, max) + "…";
        }

        /// <summary>探针：树文本档右键菜单项文本（钉引用项在场；复制/全选/分隔+引用项）。</summary>
        internal List<string> GuiTestPlanTreeMenuItems()
        {
            var menu = _planBox != null ? _planBox.ContextMenu : null;
            if (menu == null) return new List<string>();
            RebuildPlanBoxQuoteItems(menu);
            var list = new List<string>();
            foreach (var it in menu.Items)
            {
                var mi = it as MenuItem;
                list.Add(mi != null ? Convert.ToString(mi.Header) : "-");
            }
            return list;
        }

        /// <summary>探针：透传图形档节点右键引用菜单项文本（图形档未建/无此节点=空表）。</summary>
        internal List<string> GuiTestQuoteNodeMenuItems(int nodeId)
        {
            return _planGraph != null ? _planGraph.GuiTestQuoteNodeMenuItems(nodeId) : new List<string>();
        }

        /// <summary>探针：透传图形档空白右键菜单项文本。</summary>
        internal List<string> GuiTestQuoteBlankMenuItems(int viewIdx)
        {
            return _planGraph != null ? _planGraph.GuiTestQuoteBlankMenuItems(viewIdx) : new List<string>();
        }

        /// <summary>探针：透传模拟点击节点引用菜单项（GuiTestInvokeNodeQuote 冒烟）。</summary>
        internal string GuiTestInvokeNodeQuote(int nodeId, int itemIdx)
        {
            return _planGraph != null ? _planGraph.GuiTestInvokeNodeQuote(nodeId, itemIdx) : "no-graph";
        }

        private void AddTab(string title, FrameworkElement page)
        {
            int idx = _tabs.Count;
            // 激活下划线=页签底缘直线（2026-10-29 用户裁定：蓝线要直的、不许随圆角弯）——
            // 不用 Border 边框画（边框会贴着圆角走弧），改成底对齐的独立 2px 条；圆角只
            // 圆顶部（底部方角=线两端垂直收口），半径也按"不用这么圆"降到 3
            var underline = new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = Brushes.Transparent,
            };
            var label = new TextBlock { Text = title, FontSize = 12, Margin = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
            var inner = new Grid();
            inner.Children.Add(label);
            inner.Children.Add(underline);
            var tab = new Border
            {
                CornerRadius = new CornerRadius(3, 3, 0, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = inner,
            };
            tab.MouseLeftButtonUp += (s, e) => Activate(idx);
            _tabRow.Children.Add(tab);
            _tabs.Add(tab);
            _tabUnderlines.Add(underline);
            _pages.Add(page);
            _content.Children.Add(page);
            page.Visibility = Visibility.Collapsed;
        }

        /// <summary>结果页构建（2026-10-30）：网格外包一层 SqlResultFrame；快速筛选/行数/chips/
        /// CSV/XLSX 已上移到结果区固定状态条（2026-11-03），导出动作随活动页签绑定。</summary>
        private FrameworkElement BuildResultPage(SqlResultSet set)
        {
            var grid = (SqlResultGrid)BuildGrid(set);
            return new SqlResultFrame(grid, _statusBar, set);
        }

        private void ExportCsv(SqlResultSet set)
        {
            if (set == null || set.Columns.Count == 0) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出 CSV",
                Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
                FileName = "result_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv",
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                System.IO.File.WriteAllText(dlg.FileName, SqlCsv.Export(set), new System.Text.UTF8Encoding(true));
                AppendMessageLine("已导出 CSV: " + dlg.FileName + "（" + set.Rows.Count + " 行）");
                AppendMessageLine(SqlCsv.InjectionWarning);
                bool cut = set.Truncated || set.TotalRows > set.Rows.Count;
                ShowToast("已保存 CSV：" + ShortPath(dlg.FileName, 64)
                    + "（" + set.Rows.Count + " 行" + (cut ? " · 有截断，详见消息页" : "") + "）", false);
            }
            catch (Exception ex)
            {
                AppendMessageLine("CSV 导出失败: " + ex.Message);
                ShowToast("CSV 保存失败：" + ex.Message, true);
            }
        }

        /// <summary>导出当前结果集为 .xlsx（SqlXlsx 手写最小 OOXML 包）。截断情形逐项告白：
        /// 物化帽（内存里就没有全量）/ Excel 行·列上限 / 单格 32767 字符帽。</summary>
        private void ExportXlsx(SqlResultSet set)
        {
            if (set == null || set.Columns.Count == 0) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出 Excel",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx|所有文件 (*.*)|*.*",
                FileName = "result_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".xlsx",
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                SqlXlsxInfo info;
                using (var fs = new System.IO.FileStream(dlg.FileName, System.IO.FileMode.Create, System.IO.FileAccess.Write))
                    info = SqlXlsx.Write(set, fs);
                var line = "已导出 Excel: " + dlg.FileName + "（" + info.DataRows + " 行 × " + info.Columns + " 列）";
                if (info.RowsTruncated)
                    line += "（结果集已被截断：仅导出 " + info.DataRows + " / " + info.TotalRows + " 行）";
                if (info.RowLimitHit)
                    line += "（超出 Excel 单表 " + (SqlXlsx.MaxRows - 1) + " 行上限的部分未写入——更大范围请改用 CSV）";
                if (info.ColumnLimitHit)
                    line += "（超出 Excel " + SqlXlsx.MaxColumns + " 列上限的列未写入）";
                if (info.CellsClamped > 0)
                    line += "（" + info.CellsClamped + " 个单元格超过 " + SqlXlsx.MaxCellChars + " 字符被截断）";
                AppendMessageLine(line);
                bool cut = info.RowsTruncated || info.RowLimitHit || info.ColumnLimitHit || info.CellsClamped > 0;
                ShowToast("已保存 Excel：" + ShortPath(dlg.FileName, 64)
                    + "（" + info.DataRows + " 行 × " + info.Columns + " 列"
                    + (cut ? " · 有截断，详见消息页" : "") + "）", false);
            }
            catch (Exception ex)
            {
                try { System.IO.File.Delete(dlg.FileName); } catch { }
                AppendMessageLine("Excel 导出失败: " + ex.Message);
                ShowToast("Excel 保存失败：" + ex.Message, true);
            }
        }

        /// <summary>向消息页追加一行（无消息页则追加到计划状态行——诚实可观测优先）。</summary>
        private void AppendMessageLine(string line)
        {
            if (_msgBox != null)
            {
                _msgBox.AppendText(line + "\n");
                return;
            }
            if (_planStatus != null) _planStatus.Text = line;
        }

        private void Activate(int idx)
        {
            if (idx < 0 || idx >= _tabs.Count) return;
            _active = idx;
            for (int i = 0; i < _tabs.Count; i++)
            {
                bool act = i == idx;
                // 激活=透明底 + 底缘 2px 强调直线（2026-10-29 用户二轮裁定：直线、两端方口）；
                // 旧版激活=AccentSoft 蓝底方块，和选中语义抢色
                _tabs[i].Background = Brushes.Transparent;
                _tabUnderlines[i].Background = act ? WpfSettings.AccentBrush : Brushes.Transparent;
                var t = TabLabelOf(_tabs[i]);
                if (t != null) t.Foreground = act ? WpfSettings.TextPrimary : WpfSettings.TextSecondary;
                _pages[i].Visibility = act ? Visibility.Visible : Visibility.Collapsed;
            }
            // 固定状态条随活动页签绑定：结果页=快速筛选/行数/chips/导出；消息/计划页=只留执行状态
            var frame = idx >= 0 && idx < _pages.Count ? _pages[idx] as SqlResultFrame : null;
            if (frame != null)
                _statusBar.Bind(frame.Grid, () => ExportCsv(frame.Set), () => ExportXlsx(frame.Set));
            else
                _statusBar.Unbind();
            var h = ActiveTabChanged;
            if (h != null) h(idx);
        }

        /// <summary>当前激活页签序号（-1=无页签）。各编辑器页签独立记忆用。</summary>
        internal int ActiveTabIdx { get { return _active; } }

        /// <summary>恢复记忆的激活页签（编辑器页签切回重挂后调用；越界静默忽略）。</summary>
        internal void RestoreActiveTab(int idx) { Activate(idx); }

        /// <summary>页签文字块（tabs[i].Child=Grid{文字, 底缘直线}）。</summary>
        private static TextBlock TabLabelOf(Border tab)
        {
            var g = tab.Child as Grid;
            return g == null ? null : g.Children.OfType<TextBlock>().FirstOrDefault();
        }

        private void ClearAll()
        {
            _statusBar.Unbind();   // 旧页签网格即将重建：先解绑筛选事件（状态文本保留）
            _tabRow.Children.Clear();
            _content.Children.Clear();
            _tabs.Clear();
            _tabUnderlines.Clear();
            _pages.Clear();
            _active = -1;
        }

        /// <summary>清空结果区（页签切换：该页签无结果时不残留别页签的内容；计划/消息页一并撤）。</summary>
        public void Clear()
        {
            ClearAll();
            _msgBox = null;
            _planView = null;
            _planPage = null;
            _planBox = null;
            _planStatus = null;
            _planGraph = null;
            _planTreeHost = null;
            _statusBar.SetStatusText("");
        }

        /// <summary>DataGrid 构建（2026-10-30：网格能力收进 SqlResultGrid——行 hover/行号/
        /// 区域选择复制/全选/列过滤器）。仍负责 DataTable 物化 + 显式像素列宽采样
        /// （前 100 行，44+maxLen*7.2，clamp [60,380]）。整行绑定+转换器对任意列名通吃。</summary>
        internal static DataGrid BuildGrid(SqlResultSet set)
        {
            var dt = new DataTable();
            foreach (var c in set.Columns) dt.Columns.Add(c, typeof(string));
            foreach (var r in set.Rows) dt.Rows.Add(r.Cast<object>().ToArray());

            var grid = new SqlResultGrid(dt);
            for (int i = 0; i < set.Columns.Count; i++)
            {
                string col = set.Columns[i];
                int maxLen = col.Length;
                for (int r = 0; r < Math.Min(100, set.Rows.Count); r++)
                {
                    var v = set.Rows[r][i];
                    if (v != null && v.Length > maxLen) maxLen = v.Length;
                }
                double w = Math.Max(60, Math.Min(380, 44 + maxLen * 7.2));
                grid.AddResultColumn(col, w);
            }
            SqlSubtleScrollBar.InstallGrid(grid);   // 滚动条同编辑器款（2026-10-29 用户裁定）
            return grid;
        }

        /// <summary>整行 → 列值转换器（绑定 DataRowView 本体 + ConverterParameter=列名，
        /// 绕开 PropertyPath 索引器语法——任意列名（含括号/点/空格/中文）通吃）。</summary>
        public sealed class RowColumnConverter : System.Windows.Data.IValueConverter
        {
            public static readonly RowColumnConverter Instance = new RowColumnConverter();

            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                var row = value as DataRowView;
                var col = parameter as string;
                if (row == null || string.IsNullOrEmpty(col)) return null;
                if (!row.Row.Table.Columns.Contains(col)) return null;
                var v = row[col];
                return v is DBNull ? null : v;
            }

            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                return System.Windows.Data.Binding.DoNothing;
            }
        }

        public void ApplyTheme(bool dark)
        {
            // 结果网格样式（表头/行底 hover·选中/单元格发丝线·选区蓝/行号头/全选角钮）由
            // SqlResultGrid 自持并逐网格重刷（2026-10-30：行底改自绘模板，隐式资源不再够用）
            _tabHost.BorderBrush = WpfSettings.Divider;
            _tabHost.Background = WpfSettings.SubWindowBg;   // 页签条灰壳随主题
            _content.Background = WpfSettings.CardBg;        // 空结果区白卡随主题（与左树灰底分区）
            _statusBar.ApplyTheme();                         // 固定状态条（筛选框/行数/导出/执行状态）
            // 既有网格重刷（2026-10-25 用户实录暗黑下结果区仍白）：BuildGrid 把画刷烙成本地值，
            // 主题切换后旧网格若不逐一重赋，行底/正文停在旧主题画刷
            foreach (var page in _pages)
            {
                var g = PageGrid(page);
                if (g == null) continue;
                g.Background = WpfSettings.CardBg;
                g.Foreground = WpfSettings.TextPrimary;
                var rg = g as SqlResultGrid;
                if (rg != null) rg.ApplyTheme();
            }
            if (_msgBox != null)
            {
                _msgBox.Foreground = _msgOk ? WpfSettings.TextSecondary : WpfSettings.DangerRed;
                SqlSubtleScrollBar.Refresh(_msgBox);   // 消息页滚动条药丸 tint 随主题重烙
            }
            if (_planBox != null)
            {
                _planBox.Foreground = WpfSettings.TextPrimary;   // 计划页正文随主题（v4 §2.2）
                SqlSubtleScrollBar.Refresh(_planBox);            // 计划页滚动条药丸 tint 随主题重烙
            }
            if (_planStatus != null)
                _planStatus.Foreground = WpfSettings.TextSecondary;
            for (int i = 0; i < _tabs.Count; i++)
            {
                var t = TabLabelOf(_tabs[i]);
                if (t != null) t.Foreground = i == _active ? WpfSettings.TextPrimary : WpfSettings.TextSecondary;
                // 底缘激活直线随主题重刷（激活=新 AccentBrush，非激活=透明）
                _tabUnderlines[i].Background = i == _active ? WpfSettings.AccentBrush : Brushes.Transparent;
            }
            // 右上 ⛶/✕ 头行按钮随主题重刷（构建时烙的画刷——最大化态还须保强调色）
            foreach (var b in new[] { _maxBtn, _closeBtn })
            {
                if (b == null) continue;
                b.BorderBrush = WpfSettings.CardBorder;
                var t = b.Child as TextBlock;
                if (t != null && !ReferenceEquals(b, _maxBtn)) t.Foreground = WpfSettings.TextSecondary;
            }
            var mt = _maxBtn != null ? _maxBtn.Child as TextBlock : null;
            bool maxed = mt != null && mt.Text == "▣";
            if (mt != null) mt.Foreground = maxed ? WpfSettings.AccentBrush : WpfSettings.TextSecondary;
            ApplyToastTheme();   // 浮层若正显示，必须换到新主题令牌
        }

        // ── 导出提示浮层（CSV/XLSX 保存完毕必须可见，2026-10-30 用户需求）──

        /// <summary>弹一条瞬态提示（右下角，ToastHoldMs 后自动淡出）。error=true 走危险红。</summary>
        internal void ShowToast(string text, bool error)
        {
            _toastError = error;
            _toastText.Text = text ?? "";
            ApplyToastTheme();
            // 宽度随结果区（窄面板自动收窄；TextTrimming 只作兜底——路径尾巴已由 ShortPath 保住）
            _toast.MaxWidth = Math.Max(300, ActualWidth - 32);
            _toastGen++;
            _toast.BeginAnimation(UIElement.OpacityProperty, null);
            _toast.Opacity = 1;
            _toast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromMilliseconds(ToastHoldMs);
            _toastTimer.Start();
        }

        /// <summary>浮层配色：成功=反色胶囊（正文色底、卡片色字），失败=危险红底白字。</summary>
        private void ApplyToastTheme()
        {
            _toast.Background = _toastError ? WpfSettings.DangerRed : WpfSettings.TextPrimary;
            _toastText.Foreground = _toastError ? Brushes.White : WpfSettings.CardBg;
        }

        private void FadeOutToast()
        {
            _toastTimer.Stop();
            int gen = _toastGen;
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
            fade.FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop;
            fade.Completed += (s, e) =>
            {
                if (gen != _toastGen) return;   // 淡出途中又弹了新提示，别把新的藏掉
                _toast.Visibility = Visibility.Collapsed;
                _toast.BeginAnimation(UIElement.OpacityProperty, null);
                _toast.Opacity = 1;
            };
            _toast.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>过长路径头省略（提示里最要紧的是尾段文件名）。</summary>
        internal static string ShortPath(string path, int max)
        {
            if (string.IsNullOrEmpty(path) || max <= 1 || path.Length <= max) return path;
            return "…" + path.Substring(path.Length - (max - 1));
        }

        // ── GuiTest 探针（SqlThemeTests 暗黑重主题回归）──

        /// <summary>探针：首个结果网格（结果页=SqlResultFrame 壳——解包取内嵌 DataGrid；无=null）。</summary>
        internal DataGrid GuiTestFirstGrid
        {
            get { return _pages.Select(PageGrid).FirstOrDefault(g => g != null); }
        }

        /// <summary>探针：首个结果页的筛选壳（网格外壳；状态条已上移到视图固定条）。</summary>
        internal SqlResultFrame GuiTestFirstFrame
        {
            get { return _pages.OfType<SqlResultFrame>().FirstOrDefault(); }
        }

        /// <summary>探针：底部固定状态条（快速筛选/行数/执行状态/导出）。</summary>
        internal SqlResultStatusBar GuiTestStatusBar { get { return _statusBar; } }

        /// <summary>探针：状态条在结果区根网格中的行号（固定第 3 行：页签/内容/状态条）。</summary>
        internal int GuiTestStatusBarRow { get { return GetRow(_statusBar); } }

        /// <summary>探针：激活第 i 个页签（页签切换后状态条显隐回归）。</summary>
        internal void GuiTestActivateTab(int i) { Activate(i); }

        /// <summary>结果页（SqlResultFrame / 历史 wrap Grid）→ 内嵌 DataGrid；裸 DataGrid 页直接返回。</summary>
        private static DataGrid PageGrid(FrameworkElement page)
        {
            var g = page as DataGrid;
            if (g != null) return g;
            var wrap = page as Grid;
            if (wrap != null) return wrap.Children.OfType<DataGrid>().FirstOrDefault();
            return null;
        }

        /// <summary>探针：消息页文本框（无=null）。</summary>
        internal TextBox GuiTestMsgBox { get { return _msgBox; } }

        /// <summary>探针：当前页签总数与标题（0 基；重复挂签回归用）。</summary>
        internal int GuiTestTabCount { get { return _tabs.Count; } }
        internal string GuiTestTabTitle(int i) { return 0 <= i && i < _tabs.Count ? ((TextBlock)((Grid)_tabs[i].Child).Children[0]).Text : null; }

        /// <summary>探针：页签行宿主边框画刷（分隔线随主题断言）。</summary>
        internal Brush GuiTestTabHostBorder { get { return _tabHost.BorderBrush; } }

        /// <summary>探针：第 i 个结果页签的底缘激活直线（越界=null）。</summary>
        internal Border GuiTestTabUnderline(int i)
        {
            return i >= 0 && i < _tabUnderlines.Count ? _tabUnderlines[i] : null;
        }

        /// <summary>探针：第 i 个结果页签容器（圆角断言用）。</summary>
        internal Border GuiTestResultTab(int i)
        {
            return i >= 0 && i < _tabs.Count ? _tabs[i] : null;
        }

        /// <summary>探针：导出提示浮层（可见性/文字/配色断言）。</summary>
        internal Border GuiTestToast { get { return _toast; } }
        internal bool GuiTestToastVisible { get { return _toast.Visibility == Visibility.Visible; } }
        internal string GuiTestToastText { get { return _toastText.Text; } }
        internal Brush GuiTestToastBackground { get { return _toast.Background; } }
        internal Brush GuiTestToastForeground { get { return _toastText.Foreground; } }

        // ── GuiTest 探针（计划页默认图形档回归）──

        /// <summary>探针：计划页图形档可见（2026-11-03「实际执行计划默认也要显示图形视图」）。</summary>
        internal bool GuiTestPlanGraphVisible { get { return _planGraph != null && _planGraph.Visibility == Visibility.Visible; } }

        /// <summary>探针：计划页树文本档可见。</summary>
        internal bool GuiTestPlanTreeVisible { get { return _planTreeHost != null && _planTreeHost.Visibility == Visibility.Visible; } }

        /// <summary>探针：图形档节点元素数（0=空模型）。</summary>
        internal int GuiTestPlanGraphNodeCount { get { return _planGraph != null ? _planGraph.GuiTestChildCount : 0; } }

        /// <summary>探针：树/图形切换钮文案（「▤ 树」=图形档，「◧ 图形」=树文本档）。</summary>
        internal string GuiTestPlanToggleText
        {
            get { var t = _planToggle != null ? _planToggle.Child as TextBlock : null; return t != null ? t.Text : null; }
        }

        /// <summary>探针：图形控件是否挂在当前计划页（Show 重建后旧页孤立检测）。</summary>
        internal bool GuiTestPlanGraphAttached
        {
            get
            {
                if (_planGraph == null || _planTreeHost == null) return false;
                return ReferenceEquals(_planGraph.Parent, _planTreeHost.Parent);
            }
        }

        internal void GuiTestSetPlanGraphMode(bool graph) { SetPlanGraphMode(graph); }
    }
}

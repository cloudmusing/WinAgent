using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using WinAgent.Core.Configuration;
using WinAgent.Services;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WinAgent.UI
{
    /// <summary>
    /// 输入栏模型选择器弹出菜单（2026-10-12 改版：ZCode 风格——顶部通栏搜索框过滤模型/供应商，
    /// 白底扁平分组列表 + 发丝线分隔，模型行带上下文/思考能力徽标，选中行蓝圆底白勾）。
    /// 2026-10-13 交互改版：顶部加标题行 + 关闭按钮；点选模型不再关闭弹窗（勾随点移动，
    /// 推理力度滑轨随所点模型联动），仅点关闭按钮或弹窗外区域才收起并落盘选择。
    /// 页脚保留「模型管理」按钮 + 推理力度滑轨（控件与逻辑未动）。
    /// 外壳（阴影/圆角/淡入/关闭/不抢焦点）由 <see cref="ApplePopupBase"/> 提供，
    /// 分组口径复用 <see cref="ModelGrouping"/>（与设置页一致）。
    /// </summary>
    public class ModelPopupPanel : ApplePopupBase
    {
        // ── Results ──
        public string SelectedModelKey { get; private set; }
        public string SelectedModelId { get; private set; }
        public string SelectedEffortLevel { get; private set; }
        public bool ModelChanged { get; private set; }
        public bool EffortChanged { get; private set; }

        /// <summary>
        /// 点击 footer"模型管理"内嵌按钮时触发（弹窗已同步 Close 完、FormClosed 落盘已跑完）。
        /// 宿主（MainWindow）在此直接打开设置窗模型页（OpenSettings(1)，供应商中心）——
        /// 不可依赖宿主在 FormClosed 里读本事件置的标志：FormClosed 在 Close() 内同步先执行，
        /// 标志来不及置位（2026-10-13 修复的时序反转 bug）。
        /// </summary>
        public event Action ManageModelsRequested = delegate { };

        // 固定宽度（2026-10-12 用户定稿：不再对齐输入框宽，取合适定值）
        private const int FixedContentWidth = 420;
        private const int MaxBodyHeight = 384;
        private const int TitleBarHeight = 40;    // 顶部标题行（2026-10-13：标题 + 右侧关闭按钮）
        private const int FooterHeight = 46;
        private const int ModelRowHeight = 36;    // ZCode 紧凑行高
        private const int ModelSidePad = 14;      // 卡片距弹窗左右边缘
        private const int ModelSectionHeight = 22;// 分组标题行
        private const int ModelSectionGap = 10;   // 组间距（标题上方）
        private const int ModelCardGap = 12;      // 卡片下方留白
        private const int ModelCardRadius = 11;

        private readonly AgentConfig _config;
        private readonly int _contentWidth;
        private readonly string _initialModelKey;
        private readonly string _initialEffort;
        private string _currentEffort;
        // 弹窗内当前选中（2026-10-13 选择后不关闭）：勾随点移动；RefreshModels 重建列表时保持
        private string _currentModelKey;
        private string _currentModelId;
        // 点击模型行时待转移的滑轨档位：关闭时把滑轨当前显示值写给所点模型（所见即所得），
        // 否则切模型会静默沿用该模型旧记忆档位，与用户在弹窗里看到的滑轨不一致。
        private bool _effortTransferPending;
        private EffortTrackControl _effortTrack;
        private ModelListControl _modelList;   // RefreshModels 重建替换
        private Panel _footerPanel;            // 列表高度变化时同步 Top

        // ── Colors：统一调色板（PermissionPalette，浅/暗双套）──
        private static Color PopupBg => PermissionPalette.CardBg;
        private static Color PopupBorder => PermissionPalette.CardBorder;
        private static Color HoverBg => PermissionPalette.HoverBg;
        private static Color ActiveBg => PermissionPalette.SelectedBg;
        private static Color HeaderBg => PermissionPalette.HeaderBg;
        private static Color Separator => PermissionPalette.BorderSoft;
        private static Color TextPrimary => PermissionPalette.TextPrimary;
        private static Color TextSecondary => PermissionPalette.TextSecondary;
        private static Color TextTertiary => PermissionPalette.TextTertiary;
        private static Color CheckColor => PermissionPalette.CheckColor;

        // ── iOS 分组列表套色（方案 02，2026-09-28）──
        private static Color GroupedBg => PermissionPalette.GroupedBg;
        private static Color GroupedCardBg => PermissionPalette.GroupedCardBg;
        private static Color GroupedHeaderText => PermissionPalette.GroupedHeaderText;
        private static Color GroupedSeparator => PermissionPalette.GroupedSeparator;
        private static Color GroupedHoverBg => PermissionPalette.GroupedHoverBg;

        // 字体（与权限弹窗统一：微软雅黑 + GDI 绘制；节标题加粗黑字，2026-09-29 用户定稿）。
        // 字号较原版 +1pt：低分屏（100% DPI）上分层窗口灰阶抗锯齿下小字发虚（2026-09-30）
        private static readonly Font FontTitle = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold);
        private static readonly Font FontSans9 = new Font("Microsoft YaHei UI", 10F);
        private static readonly Font FontSansBold9 = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        private static readonly Font FontGroup = new Font("Microsoft YaHei UI", 9.5F);   // 分组标题：灰色常规（ZCode 配色 2026-10-12）
        private static readonly Font FontChip = new Font("Microsoft YaHei UI", 8F);        // 能力徽标
        private static Color ChipBg => PermissionPalette.IsDark ? Color.FromArgb(0x2A, 0x2A, 0x32) : Color.FromArgb(0xF0, 0xF0, 0xF5);
        private static Color ChipText => PermissionPalette.TextSecondary;

        // ── 搜索（ZCode 改版 2026-10-12）──

        public ModelPopupPanel(AgentConfig config, string activeModelKey, string currentEffort, int preferredTotalWidth = 0)
        {
            _config = config;
            _contentWidth = FixedContentWidth;   // 固定宽，不再对齐输入框（preferredTotalWidth 参数保留兼容调用方）
            _initialModelKey = activeModelKey;
            _initialEffort = currentEffort ?? "low";
            _currentEffort = _initialEffort;
            SelectedEffortLevel = _currentEffort;
            _currentModelKey = activeModelKey;
            _currentModelId = GetActiveModelId(activeModelKey);

            PermissionPalette.Init();   // 判定浅/暗主题
            OuterRadius = 8;            // 圆角对齐权限弹窗
            InnerRadius = 6;
            base.PopupBorder = PermissionPalette.CardBorder;

            Shell.Width = _contentWidth;
            Shell.BackColor = PopupBg;     // ZCode 白底（暗色随令牌）
            Shell.SuspendLayout();
            SuspendLayout();


            var footerPanel = _footerPanel = new Panel
            {
                Left = 0,
                Height = FooterHeight,
                Width = _contentWidth,
                BackColor = PopupBg,
                Padding = new Padding(8, 2, 8, 8)
            };

            Shell.Controls.Add(footerPanel);

            // 顶部标题行（2026-10-13 用户需求）：左侧粗体标题 + 底缘发丝线，右侧关闭按钮。
            var titleBar = new TitleBarControl(Lang.T("modelPopup.title"))
            {
                Left = 0,
                Top = 0,
                Width = _contentWidth,
                Height = TitleBarHeight
            };
            Shell.Controls.Add(titleBar);

            var closeButton = new CloseIconButton
            {
                Left = _contentWidth - 34,
                Top = (TitleBarHeight - 28) / 2,
                Size = new Size(28, 28)
            };
            closeButton.Click += (s, e) => SafeClose();   // 走 OnBeforeClose 回填结果，再落盘
            Shell.Controls.Add(closeButton);
            // z-order：后 Add 的控件沉底，透明的 TitleBarControl 会截走按钮区的鼠标命中，
            // 必须 BringToFront（与 footer 里 manageButton 压过透明 track 同理）。
            closeButton.BringToFront();

            // 列表区：自绘滚动列表（与历史菜单同一套机制：自绘每一行 + 内部虚拟滚动 +
            // hover 变宽的滚动条 + 贴右边框），取代旧的"移动子控件 Location"滚动。
            _modelList = BuildModelList(out int bodyHeight);
            Shell.Controls.Add(_modelList);
            footerPanel.Top = TitleBarHeight + bodyHeight;

            _effortTrack = new EffortTrackControl
            {
                Left = 8,
                Top = 4,
                Width = _contentWidth - 16,
                Height = 36
            };
            _effortTrack.SetEffort(_currentEffort);
            // 目录档位联动（2026-09-15）：当前活动模型有目录档位信息时，滑轨键集按目录生成
            _effortTrack.SetValues(EffortKeysOfModel(ModelIdOf(_initialModelKey)));
            _effortTrack.EffortChanged += (val) =>
            {
                _currentEffort = val;
                SelectedEffortLevel = val;
            };
            footerPanel.Controls.Add(_effortTrack);

            // "模型管理"内嵌按钮：占据 footer 左侧（推理力度文字原来的位置；文字已右移紧贴滑块胶囊）。
            // 注意 z-order：_effortTrack 是透明控件，WinForms 透明只重绘父级背景、不透出底层兄弟，
            // 故必须 BringToFront 把按钮顶到透明 track 之上，否则按钮被透明 track 盖住不可见。
            var manageButton = new FooterPillButton
            {
                Left = 14,
                Text = Lang.T("modelPopup.manage"),
                Height = 24
            };
            manageButton.AdjustWidth();
            manageButton.Top = _effortTrack.Top + (_effortTrack.Height - manageButton.Height) / 2;
            manageButton.Click += (s, e) =>
            {
                // 同步 Close：FormClosed 中 ChatPane 会先落盘本次未确认的推理力度变更，
                // 之后再触发事件打开模态窗体，避免模态消息循环与弹窗关闭时序交错。
                EffortChanged = _effortTransferPending || _currentEffort != _initialEffort;
                Close();
                ManageModelsRequested?.Invoke();
            };
            footerPanel.Controls.Add(manageButton);
            manageButton.BringToFront();

            Shell.Height = TitleBarHeight + bodyHeight + FooterHeight;

            FinishLayout();

            Shell.ResumeLayout(false);
            ResumeLayout(false);
        }

        // ── 构建列表控件（构造与 RefreshModels 共用）：按当前 _config 重建 items 并算出 bodyHeight ──
        private ModelListControl BuildModelList(out int bodyHeight)
        {
            var items = BuildFlatModelItems(_currentModelKey, _currentModelId);
            int contentHeight = items.Count == 0 ? 40 : items[items.Count - 1].Bottom;
            bodyHeight = Math.Min(contentHeight, MaxBodyHeight);
            var list = new ModelListControl(items, _contentWidth, bodyHeight,
                PopupBg, HoverBg, ActiveBg, Separator, TextPrimary, TextTertiary, CheckColor)
            {
                Left = 0,
                Top = TitleBarHeight,
                Width = _contentWidth,
                Height = bodyHeight
            };
            list.ModelChosen += (configKey, modelId) =>
            {
                SelectedModelKey = configKey;
                SelectedModelId = modelId;
                ModelChanged = true;
                _effortTransferPending = true;
                // 弹窗保持打开（2026-10-13 用户需求）：勾随点移动到新行，结果延后到关闭时落盘
                _currentModelKey = configKey;
                _currentModelId = modelId;
                list.SetActive(configKey, modelId);
                // 目录档位联动（2026-09-15）：滑轨当前值将随所见即所得转移给所点模型——
                // 若不在该模型支持档位内，就近吸附到支持档（否则存下不被端点支持的档位是静默失效）
                var supported = EffortKeysOfModel(modelId);
                if (supported != null && !supported.Contains(_currentEffort))
                {
                    _currentEffort = NearestSupportedEffort(_currentEffort, supported);
                    SelectedEffortLevel = _currentEffort;
                }
                // 键集随所点模型刷新（null 回退固定五档；SetValues 保留仍在集内的当前档）
                _effortTrack.SetValues(supported);
                EffortChanged = _effortTransferPending || _currentEffort != _initialEffort;
            };
            return list;
        }

        // ── 目录档位联动辅助 ──

        /// <summary>模型的目录档位键集（无信息返回 null，调用方回退固定五档）。纯快照不触发加载。</summary>
        private static string[] EffortKeysOfModel(string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return null;
            return ModelsDevCatalog.TryGetModel(modelId, out var m) ? m.WinAgentEffortKeys() : null;
        }

        private string ModelIdOf(string configKey)
        {
            if (string.IsNullOrEmpty(configKey) || _config?.Models == null) return null;
            return _config.Models.TryGetValue(configKey, out var cfg) ? cfg.ModelId : null;
        }

        private static readonly string[] EffortRankOrder = { "off", "minimal", "low", "medium", "high", "max" };

        /// <summary>就近吸附：按档位强度序，取支持集中与当前档距离最近的键。</summary>
        private static string NearestSupportedEffort(string effort, string[] supported)
        {
            var r = Array.IndexOf(EffortRankOrder, effort);
            if (r < 0) r = 2;
            var best = supported[0];
            var bestDist = int.MaxValue;
            foreach (var s in supported)
            {
                var sr = Array.IndexOf(EffortRankOrder, s);
                if (sr < 0) continue;
                var d = Math.Abs(sr - r);
                if (d < bestDist) { bestDist = d; best = s; }
            }
            return best;
        }

        /// <summary>
        /// 用当前 _config 重建模型列表（OpenCode Zen 免费模型后台并入本实例后调用，
        /// 弹窗保持打开状态下就地刷出新模型行）。高度随内容重算，越出屏幕工作区底部则整体上移。
        /// </summary>
        public void RefreshModels()
        {
            if (IsDisposed || !Visible) return;

            Shell.SuspendLayout();
            SuspendLayout();
            try
            {
                RelayoutModelList();
                var wa = Screen.FromControl(this).WorkingArea;
                if (Bottom > wa.Bottom)
                    Top = Math.Max(wa.Top, wa.Bottom - Height);
            }
            finally
            {
                Shell.ResumeLayout(false);
                ResumeLayout(false);
            }
        }

        /// <summary>按当前 _config 重建列表并重排高度（RefreshModels 就地刷新共用）。</summary>
        private void RelayoutModelList()
        {
            var newList = BuildModelList(out int bodyHeight);
            if (_modelList != null)
            {
                Shell.Controls.Remove(_modelList);
                _modelList.Dispose();
            }
            _modelList = newList;
            Shell.Controls.Add(_modelList);
            if (_footerPanel != null)
                _footerPanel.Top = TitleBarHeight + bodyHeight;
            Shell.Height = TitleBarHeight + bodyHeight + FooterHeight;
            // 重算 ClientSize/圆角 Region；OnSizeChanged 会同步底层阴影位图
            FinishLayout();
        }

        // 关闭前回填 EffortChanged（供 ChatPane 判定是否需要保存）。
        protected override void OnBeforeClose()
        {
            EffortChanged = _effortTransferPending || _currentEffort != _initialEffort;
        }

        // ── 按供应商分组，拍平成自绘列表的绘制项列表（header + row 混排，预计算 Top/Height） ──
        private List<ModelListItem> BuildFlatModelItems(string activeModelKey, string activeModelId)
        {
            var result = new List<ModelListItem>();
            var byGroup = BuildModelGroups(includeDisabled: false);
            if (byGroup.Count == 0)
                byGroup = BuildModelGroups(includeDisabled: true);

            var order = ModelGrouping.Order.ToList();
            foreach (var gk in byGroup.Keys)
                if (!order.Contains(gk)) order.Add(gk);

            int y = 6;
            bool firstGroup = true;
            foreach (var gk in order)
            {
                if (!byGroup.TryGetValue(gk, out var groupItems) || groupItems.Count == 0) continue;


                if (!firstGroup) y += ModelSectionGap;
                firstGroup = false;

                var headerItem = new ModelGroupHeader
                {
                    Top = y,
                    Height = ModelSectionHeight,
                    Label = ModelGrouping.Label(gk)
                };
                result.Add(headerItem);
                y += ModelSectionHeight;

                headerItem.CardTop = y;
                for (int i = 0; i < groupItems.Count; i++)
                {
                    var it = groupItems[i];
                    bool isActive = string.Equals(it.ConfigKey, activeModelKey, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(activeModelId, it.ModelId, StringComparison.OrdinalIgnoreCase);
                    result.Add(new ModelListRow
                    {
                        Top = y,
                        Height = ModelRowHeight,
                        ConfigKey = it.ConfigKey,
                        ModelId = it.ModelId,
                        IsActive = isActive,
                        ContextBadge = FormatContextBadge(it.Model.GetContextWindow(it.ModelId)),
                        ThinkBadge = it.Model.EffortLevels != null
                            && it.Model.EffortLevels.TryGetValue(it.ModelId, out var ev)
                            && !string.IsNullOrEmpty(ev) && ev != "off"
                    });
                    y += ModelRowHeight;
                }
                headerItem.CardBottom = y;
                y += ModelCardGap;
            }

            return result;
        }

        private Dictionary<string, List<ModelItem>> BuildModelGroups(bool includeDisabled)
        {
            var byGroup = new Dictionary<string, List<ModelItem>>();
            if (_config?.Models == null)
                return byGroup;

            foreach (var kv in _config.Models)
            {
                var m = kv.Value;
                if (m == null) continue;
                if (!includeDisabled && !m.Enabled) continue;

                var ids = m.ModelIds != null && m.ModelIds.Count > 0
                    ? m.ModelIds
                    : new List<string> { m.ModelId ?? string.Empty };

                foreach (var mid in ids)
                {
                    if (string.IsNullOrWhiteSpace(mid)) continue;
                    var gk = ModelGrouping.GroupKey(m);
                    if (!byGroup.ContainsKey(gk))
                        byGroup[gk] = new List<ModelItem>();
                    byGroup[gk].Add(new ModelItem { ConfigKey = kv.Key, Model = m, ModelId = mid.Trim() });
                }
            }

            return byGroup;
        }

        private string GetActiveModelId(string activeModelKey)
        {
            if (string.IsNullOrEmpty(activeModelKey) || _config.Models == null)
                return string.Empty;
            if (!_config.Models.TryGetValue(activeModelKey, out var model) || model == null)
                return string.Empty;
            if (!string.IsNullOrEmpty(model.ModelId))
                return model.ModelId;
            if (model.ModelIds != null && model.ModelIds.Count > 0)
                return model.ModelIds[0];
            return string.Empty;
        }

        /// <summary>灰底圆角能力徽标（名称右侧依次排布；text 空跳过）。x 前进到 chip 右缘+6。</summary>
        private static void DrawChip(Graphics g, ref int x, int y, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var size = TextRenderer.MeasureText(g, text, FontChip, new Size(int.MaxValue, 18), TextFormatFlags.NoPadding);
            var rect = new Rectangle(x, y, size.Width + 10, 18);
            using (var path = BuildRoundRectPath(rect, 9))
            using (var brush = new SolidBrush(ChipBg))
                g.FillPath(brush, path);
            TextRenderer.DrawText(g, text, FontChip, rect, ChipText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            x = rect.Right + 6;
        }

        /// <summary>上下文 token 数 → 徽标（≥1M→xM / ≥1K→xK，1024 进位；无值 null 不画）。</summary>
        private static string FormatContextBadge(int tokens)
        {
            if (tokens <= 0) return null;
            if (tokens >= 990000) return Math.Max(1, (int)Math.Round(tokens / 1048576.0)) + "M";
            if (tokens >= 1024) return (int)Math.Round(tokens / 1024.0) + "K";
            return null;
        }


        /// <summary>单个模型条目（用于分组缓存）。</summary>
        private class ModelItem
        {
            public string ConfigKey = string.Empty;
            public ModelConfig Model = new ModelConfig();
            public string ModelId = string.Empty;
        }

        // ── 自绘列表的绘制项类型（分组标题 + 模型行混排，预计算 Top/Height） ──
        private abstract class ModelListItem
        {
            public int Top;
            public int Height;
            public int Bottom => Top + Height;
        }

        private sealed class ModelGroupHeader : ModelListItem
        {
            public string Label;
            public int CardTop;      // 本组卡片范围（内容坐标）
            public int CardBottom;
        }

        private sealed class ModelListRow : ModelListItem
        {
            public string ConfigKey;
            public string ModelId;
            public bool IsActive;
            public string ContextBadge;   // 1M / 128K（GetContextWindow 换算）
            public bool ThinkBadge;       // EffortLevels 命中且非 off
        }

        /// <summary>
        /// 自绘滚动模型列表（与历史菜单 HistoryListControl 同一套机制：自绘每一行 + 内部虚拟滚动
        /// + hover 变宽的滚动条 + 贴右边框）。支持分组的绘制项（分组标题/分隔线 + 模型行）。
        /// </summary>
        private sealed class ModelListControl : Control
        {
            private const int ThumbWidthIdle = 8;
            private const int ThumbWidthHot = 13;
            private const int ThumbMargin = 1;
            private const int ScrollStep = 44;
            private const int ThumbMinHeight = 28;
            private const int ThumbHitWidth = 24;    // 抓握/hover 命中区宽度（含左侧热区，便于抓握）

            private readonly List<ModelListItem> _items;
            private readonly Color _bg;
            private readonly Color _hoverBg;
            private readonly Color _activeBg;
            private readonly Color _separator;
            private readonly Color _textPrimary;
            private readonly Color _textTertiary;
            private readonly Color _checkColor;
            private readonly int _viewportHeight;

            private ModelListRow _hoverRow;
            private int _scrollOffset;
            private bool _draggingThumb;
            private int _dragStartY;
            private int _dragStartOffset;
            private Rectangle _thumbRect = Rectangle.Empty;
            private bool _thumbHot;

            public event Action<string, string> ModelChosen = delegate { };

            public ModelListControl(List<ModelListItem> items, int width, int height,
                Color bg, Color hoverBg, Color activeBg, Color separator,
                Color textPrimary, Color textTertiary, Color checkColor)
            {
                _items = items ?? new List<ModelListItem>();
                _bg = bg;
                _hoverBg = hoverBg;
                _activeBg = activeBg;
                _separator = separator;
                _textPrimary = textPrimary;
                _textTertiary = textTertiary;
                _checkColor = checkColor;
                _viewportHeight = height;

                SetStyle(ControlStyles.UserPaint |
                         ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false); // 不可聚焦：避免点击抢走宿主窗口焦点
                DoubleBuffered = true;
                BackColor = bg;
                Cursor = _items.Count > 0 ? Cursors.Hand : Cursors.Default;
                Width = Math.Max(0, width);
                Height = Math.Max(0, height);
                UpdateThumbRect();
            }

            protected override void OnPaintBackground(PaintEventArgs pevent)
            {
                using (var brush = new SolidBrush(BackColor))
                    pevent.Graphics.FillRectangle(brush, ClientRectangle);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                if (_items.Count == 0)
                {
                    TextRenderer.DrawText(g, Lang.T("chat.noModels"), FontSans9, new Point(18, 12), _textTertiary);
                    return;
                }

                int contentWidth = GetContentWidth();
                var oldClip = g.Clip;
                g.SetClip(new Rectangle(0, 0, Width, Height));

                ModelGroupHeader curHeader = null;
                int groupIdx = 0;
                foreach (var item in _items)
                {
                    // 先登记本组 header（即使标题行已被视口裁掉，其下行仍需要卡片范围）
                    if (item is ModelGroupHeader h) { curHeader = h; }

                    int top = item.Top - _scrollOffset;
                    if (top + item.Height < 0 || top > Height)
                        continue;

                    if (item is ModelGroupHeader header)
                    {
                        curHeader = header;
                        // 分组分隔线（2026-10-12 用户定稿：灰色线条分隔 provider，不分隔组内模型）
                        if (groupIdx++ > 0)
                            using (var pen = new Pen(_separator, 1))
                                g.DrawLine(pen, ModelSidePad, top - ModelSectionGap / 2 - 1, Width - ModelSidePad, top - ModelSectionGap / 2 - 1);

                        var labelRect = new Rectangle(ModelSidePad + 2, top, contentWidth - ModelSidePad * 2, header.Height);
                        TextRenderer.DrawText(g, header.Label, FontGroup, labelRect, _textTertiary,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                    }
                    else if (item is ModelListRow row && curHeader != null)
                    {
                        int cardW = contentWidth - ModelSidePad * 2;
                        var rect = new Rectangle(ModelSidePad, top, cardW, row.Height);

                        // ZCode 扁平行（2026-10-12）：无卡片无裁剪，hover 内缩圆角灰底、发丝线组内分隔
                        if (ReferenceEquals(row, _hoverRow))
                        {
                            var hoverRect = new Rectangle(rect.Left + 4, rect.Top + 1, rect.Width - 8, rect.Height - 2);
                            using (var brush = new SolidBrush(_hoverBg))
                            using (var hoverPath = BuildRoundRectPath(hoverRect, 6))
                                g.FillPath(brush, hoverPath);
                        }
                        var font = row.IsActive ? FontSansBold9 : FontSans9;
                        int rightReserve = row.IsActive ? 44 : 20;
                        var titleRect = new Rectangle(rect.Left + 14, rect.Top, rect.Width - 14 - rightReserve, rect.Height);
                        var name = ModelGrouping.DisplayModelName(row.ModelId);
                        TextRenderer.DrawText(g, name, font, titleRect, _textPrimary,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                        // 能力徽标：上下文（1M/128K）+ 思考——名称右侧灰底圆角 chip（超出截断区则跳过）
                        var nameSize = TextRenderer.MeasureText(g, name, font, titleRect.Size,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                        int bx = titleRect.Left + Math.Min(nameSize.Width + 8, Math.Max(0, titleRect.Width - 30));
                        int by = top + (row.Height - 18) / 2;
                        DrawChip(g, ref bx, by, row.ContextBadge);
                        if (row.ThinkBadge) DrawChip(g, ref bx, by, "思考");

                        // 对勾：朴素深色 ✓ 无圆底（ZCode 配色 2026-10-12，替代 iOS 蓝圆白勾）
                        if (row.IsActive)
                        {
                            int cx = rect.Right - 20;
                            int cy = top + row.Height / 2;
                            using (var pen = new Pen(_textPrimary, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            {
                                g.DrawLines(pen, new PointF[] {
                                    new PointF(cx - 4.5f, cy + 0.5f),
                                    new PointF(cx - 1f, cy + 4f),
                                    new PointF(cx + 5f, cy - 4f)
                                });
                            }
                        }

                    }
                }

                g.Clip = oldClip;

                if (NeedsScrollbar())
                {
                    int alpha = _draggingThumb ? 0xA0 : (_thumbHot ? 0xB8 : 0xD0);
                    // 浅色浅灰 thumb / 暗色深灰 thumb（暗底上浅灰会刺眼）
                    using (var brush = new SolidBrush(Color.FromArgb(alpha, IsDark ? 0x4A : 0xD0, IsDark ? 0x4A : 0xD0, IsDark ? 0x55 : 0xD6)))
                    using (var path = BuildRoundRect(_thumbRect, _thumbRect.Width / 2))
                        g.FillPath(brush, path);
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (_draggingThumb)
                {
                    int maxScroll = GetMaxScroll();
                    int travel = Math.Max(1, Height - 8 - _thumbRect.Height);
                    int dy = e.Y - _dragStartY;
                    float scrollPerPixel = maxScroll / (float)travel;
                    SetScrollOffset(_dragStartOffset + (int)Math.Round(dy * scrollPerPixel));
                    return;
                }

                // 滚动条 hover：变宽 + 加深
                if (NeedsScrollbar())
                {
                    bool hot = e.X >= Width - ThumbMargin - ThumbHitWidth && e.X <= Width - ThumbMargin;
                    if (hot != _thumbHot)
                    {
                        _thumbHot = hot;
                        UpdateThumbRect();
                        Invalidate();
                    }
                }

                ModelListRow next = _thumbHot ? null : HitTestRow(e.Location);
                if (!ReferenceEquals(next, _hoverRow))
                {
                    _hoverRow = next;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                bool changed = false;
                if (_thumbHot)
                {
                    _thumbHot = false;
                    UpdateThumbRect();
                    changed = true;
                }
                if (_hoverRow != null)
                {
                    _hoverRow = null;
                    changed = true;
                }
                if (changed)
                    Invalidate();
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button != MouseButtons.Left)
                    return;

                // 轨道列（含滑块本身）：点击用于翻页/拖动，不触发模型选择
                if (NeedsScrollbar() && e.X >= Width - ThumbMargin - ThumbHitWidth)
                    return;

                var row = HitTestRow(e.Location);
                if (row != null)
                    ModelChosen(row.ConfigKey, row.ModelId);
            }

            /// <summary>更新选中行（弹窗保持打开期间点选新模型：勾随点移动到新行）。</summary>
            public void SetActive(string configKey, string modelId)
            {
                bool changed = false;
                foreach (var item in _items)
                {
                    if (!(item is ModelListRow row)) continue;
                    bool active = string.Equals(row.ConfigKey, configKey, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(row.ModelId, modelId, StringComparison.OrdinalIgnoreCase);
                    if (row.IsActive != active) { row.IsActive = active; changed = true; }
                }
                if (changed) Invalidate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left)
                    return;

                // 抓握命中区：以 hot 宽度为准向左扩展到 ThumbHitWidth（含左侧热区，便于抓握）
                var grabRect = new Rectangle(Width - ThumbMargin - ThumbHitWidth, _thumbRect.Y, ThumbHitWidth, _thumbRect.Height);
                if (grabRect.Contains(e.Location))
                {
                    _draggingThumb = true;
                    _thumbHot = true;
                    _dragStartY = e.Y;
                    _dragStartOffset = _scrollOffset;
                    Capture = true;
                    UpdateThumbRect();
                    Invalidate();
                    return;
                }

                // 轨道空白（thumb 上方/下方）→ 朝点击方向翻一屏（与系统标准滚动条一致）
                bool inTrackColumn = e.X >= Width - ThumbMargin - ThumbHitWidth && e.X <= Width - ThumbMargin;
                if (inTrackColumn && NeedsScrollbar())
                {
                    int page = _viewportHeight;
                    SetScrollOffset(e.Y < _thumbRect.Top ? _scrollOffset - page : _scrollOffset + page);
                    return;
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (!_draggingThumb)
                    return;

                _draggingThumb = false;
                Capture = false;
                _thumbHot = e.X >= Width - ThumbMargin - ThumbHitWidth && e.X <= Width - ThumbMargin;
                UpdateThumbRect();
                Invalidate();
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                SetScrollOffset(_scrollOffset - Math.Sign(e.Delta) * ScrollStep);
            }

            private ModelListRow HitTestRow(Point p)
            {
                int contentWidth = GetContentWidth();
                foreach (var item in _items)
                {
                    if (!(item is ModelListRow row))
                        continue;
                    int top = item.Top - _scrollOffset;
                    var rect = new Rectangle(ModelSidePad, top, contentWidth - ModelSidePad * 2, row.Height);
                    if (rect.Contains(p))
                        return row;
                }
                return null;
            }

            private int GetContentHeight()
            {
                return _items.Count == 0 ? 40 : _items[_items.Count - 1].Bottom;
            }

            private int GetContentWidth()
            {
                // overlay 滚动条：滑块悬浮在卡片右缘之上，不再预留宽度带——
                // 卡片右缘与左缘同宽（各 14px），与历史弹窗同口径（用户定稿 2026-09-28）。
                return Width;
            }

            private bool NeedsScrollbar()
            {
                return GetContentHeight() > _viewportHeight;
            }

            private int GetMaxScroll()
            {
                return Math.Max(0, GetContentHeight() - _viewportHeight);
            }

            private void SetScrollOffset(int value)
            {
                int clamped = Math.Max(0, Math.Min(GetMaxScroll(), value));
                if (clamped == _scrollOffset)
                    return;

                _scrollOffset = clamped;
                UpdateThumbRect();
                Invalidate();
            }

            private void UpdateThumbRect()
            {
                if (!NeedsScrollbar())
                {
                    _thumbRect = Rectangle.Empty;
                    return;
                }

                int trackHeight = Height - 8;
                int contentHeight = GetContentHeight();
                int thumbHeight = Math.Max(ThumbMinHeight, (int)Math.Round(trackHeight * (Height / (float)contentHeight)));
                thumbHeight = Math.Min(trackHeight, thumbHeight);
                int maxScroll = GetMaxScroll();
                int travel = Math.Max(0, trackHeight - thumbHeight);
                int top = 4 + (travel == 0 ? 0 : (int)Math.Round((_scrollOffset / (float)maxScroll) * travel));
                int width = (_thumbHot || _draggingThumb) ? ThumbWidthHot : ThumbWidthIdle;
                _thumbRect = new Rectangle(Width - ThumbMargin - width, top, width, thumbHeight);
            }

            private static GraphicsPath BuildRoundRect(Rectangle rect, int radius)
            {
                var path = new GraphicsPath();
                int d = radius * 2;
                if (d > rect.Width) d = rect.Width;
                if (d > rect.Height) d = rect.Height;
                path.AddArc(rect.X, rect.Y, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }

            // 顶栏下方柔和投影：多层半透明黑横条（与弹窗身体阴影同款风格），压在列表视口顶部。
            private void DrawHeaderShadow(Graphics g)
            {
                int[] alphas = { 30, 18, 10, 5 };
                int w = Math.Max(0, ClientRectangle.Width);
                for (int i = 0; i < alphas.Length; i++)
                {
                    using (var brush = new SolidBrush(Color.FromArgb(alphas[i], 0, 0, 0)))
                        g.FillRectangle(brush, 0, i, w, 1);
                }
            }

        }

        private class EffortTrackControl : Control
        {
            // 配色统一走 PermissionPalette（浅/暗双套）
            private static Color TrackColor => PermissionPalette.TrackColor;
            private static Color FooterBg => PermissionPalette.TrackFooterBg;
            private static Color KnobColor => PermissionPalette.Accent;
            private static readonly string[] LabelKeys = { "modelEdit.effortOff", "modelEdit.effortLow", "modelEdit.effortMed", "modelEdit.effortHigh", "modelEdit.effortMax" };
            private static readonly string[] DefaultValues = { "off", "low", "medium", "high", "max" };
            private static readonly Font FontSansBold9 = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);

            // 动态键集（2026-09-15 目录联动）：默认固定五档；当前模型有目录档位信息时
            // 由外部 SetValues 注入（如 deepseek-v4-flash → off/low/high/max）。
            private string[] _values = DefaultValues;
            private int _selectedIndex = 2;

            public event Action<string> EffortChanged = delegate { };

            /// <summary>当前档位键（越界钳制后）。</summary>
            public string CurrentEffort =>
                _values[Math.Max(0, Math.Min(_selectedIndex, _values.Length - 1))];

            /// <summary>切换键集（null/空回退固定五档）。当前档位仍在键集内则保留，否则回落 low（再退首档）。</summary>
            public void SetValues(string[] keys)
            {
                var prev = CurrentEffort;
                _values = (keys != null && keys.Length > 0) ? keys : DefaultValues;
                SetEffort(prev);
                Invalidate();
            }

            public EffortTrackControl()
            {
                // 补 ResizeRedraw：尺寸变化时整体重绘，避免残留旧帧。
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
                SetStyle(ControlStyles.Selectable, false);
                Cursor = Cursors.Hand;
                // 透明背景：底色由父级 footerPanel（同为 CardBg）负责铺。
                // 这里若再 FillRectangle 同色底，在窗体淡入（Opacity<1）或非 100% 缩放时，
                // 子控件矩形边界会合成出一条 1px 灰线，看起来像"输入框边框"（时而出现）。
                BackColor = Color.Transparent;
            }

            // 保留默认 OnPaintBackground：BackColor=Transparent 时它才是"请求父级 footerPanel
            // 重绘背景"的唯一入口（PaintTransparentBackground）。这里若置空，谁都不画这块底色，
            // 窗体淡入（Opacity<1 分层窗口）时未画像素露出黑色底层表面，即黑色背景回归。
            // 全部内容（文字+胶囊）仍由 OnPaint 绘制，底色由父级透出，无矩形边界、无合成边缘。

            public void SetEffort(string level)
            {
                var k = level == "med" ? "medium" : level;
                var idx = Array.IndexOf(_values, k);
                if (idx < 0) idx = Array.IndexOf(_values, "low");
                if (idx < 0) idx = 0;
                _selectedIndex = idx;
                Invalidate();
            }

            private static GraphicsPath BuildRoundRect(Rectangle rect, int radius)
            {
                var path = new GraphicsPath();
                int d = radius * 2;
                path.AddArc(rect.X, rect.Y, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }

            private string FormatEffortLabel(int index)
            {
                var key = (index >= 0 && index < _values.Length) ? _values[index] : "";
                return Lang.T("settings.effort.title") + " (" + EffortLabelOfKey(key) + ")";
            }

            /// <summary>档位键→本地化文案（词表外键原样显示，如 minimal）。</summary>
            private static string EffortLabelOfKey(string key)
            {
                var langKey = key switch
                {
                    "off" => LabelKeys[0],
                    "low" => LabelKeys[1],
                    "medium" => LabelKeys[2],
                    "high" => LabelKeys[3],
                    "max" => LabelKeys[4],
                    _ => null
                };
                return langKey != null ? Lang.T(langKey) : key;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                // 不再铺整体底色：父级 footerPanel 已是 CardBg，透出即可。
                // 此处若再 FillRectangle(CardBg, ClientRectangle)，子控件矩形边界在
                // 窗体淡入/非整数缩放时会合成出 1px 灰线（"输入框边框"伪影）。

                int pillWidth = 92;
                int pillHeight = 22;
                int pillLeft = Width - 14 - pillWidth;
                int pillTop = (Height - pillHeight) / 2;

                // 文字右对齐、紧贴滑块胶囊左侧；footer 左侧空间让给"模型管理"按钮。
                var textRect = new Rectangle(0, 0, Math.Max(40, pillLeft - 8), Height);
                TextRenderer.DrawText(g, FormatEffortLabel(_selectedIndex), FontSansBold9, textRect,
                    PermissionPalette.TextPrimary,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.Right);
                var pillRect = new Rectangle(pillLeft, pillTop, pillWidth, pillHeight);
                int radius = pillHeight / 2;

                // 刻度点等距分布在 pill 两端圆角圆心之间 [pillLeft+radius, pillRight-radius]。
                // 这样最低档时旋钮中心 = 左圆角圆心，蓝色 = pill 左半圆（显示为一个圆）；
                // 最高档时旋钮中心 = 右圆角圆心，蓝色 = 长方形 + 左半圆 + 右半圆（又一个圆头）。
                int dotStart = pillLeft + radius;
                int dotEnd = pillLeft + pillWidth - radius;
                float spacing = (dotEnd - dotStart) / (_values.Length - 1f);
                int trackY = pillTop + pillHeight / 2;
                int knobCx = dotStart + (int)(_selectedIndex * spacing);

                // pill 灰色底（与 footer 底色形成层次）
                using (var pillPath = BuildRoundRect(pillRect, pillHeight / 2))
                using (var brush = new SolidBrush(FooterBg))
                    g.FillPath(brush, pillPath);

                // 进度填充：以独立的两端圆角胶囊直接 FillPath（而非 FillRectangle + 硬裁剪），
                // FillPath 边缘走抗锯齿路径，避免 SetClip 的像素级硬裁所产生的锯齿。
                // 两端圆角矩形的圆角圆心位于 rect.Right - radius，故宽度取 knobCx - pillLeft + radius，
                // 使右端圆角圆心精确落在旋钮中心：低档时宽度=2*radius 即一个完整圆（与 pill 左半圆重合）；
                // 最高档时宽度=pillWidth 填满 pill（长方形+左半圆+右半圆）；中间档右端半圆与旋钮贴合无空隙。
                int progressWidth = knobCx - pillLeft + radius;
                var progressRect = new Rectangle(pillLeft, pillTop, progressWidth, pillHeight);
                using (var progressPath = BuildRoundRect(progressRect, radius))
                using (var brush = new SolidBrush(KnobColor))
                    g.FillPath(brush, progressPath);

                // 刻度圆点：旋钮左侧（进度内）画白色，其余画灰色 TrackColor
                int dotR = 2;
                for (int i = 0; i < _values.Length; i++)
                {
                    int cx = dotStart + (int)(i * spacing);
                    using (var brush = new SolidBrush(i < _selectedIndex ? Color.White : TrackColor))
                        g.FillEllipse(brush, cx - dotR, trackY - dotR, dotR * 2, dotR * 2);
                }

                // 旋钮：直径取 pillHeight（= 圆角直径），与胶囊左右圆弧尺寸一致
                int knobR = pillHeight / 2;
                using (var brush = new SolidBrush(KnobColor))
                    g.FillEllipse(brush, knobCx - knobR, trackY - knobR, knobR * 2, knobR * 2);
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                int pillWidth = 92;
                int pillHeight = 22;
                int pillLeft = Width - 14 - pillWidth;
                int pillTop = (Height - pillHeight) / 2;

                // 只有点击落在胶囊内才改变档位；点击标签文字区域不触发变化。
                var pillRect = new Rectangle(pillLeft, pillTop, pillWidth, pillHeight);
                if (!pillRect.Contains(e.Location))
                    return;

            int radius = pillHeight / 2;
            int dotStart = pillLeft + radius;
            int dotEnd = pillLeft + pillWidth - radius;
            float spacing = (dotEnd - dotStart) / (_values.Length - 1f);

            int closest = 0;
            float minDist = float.MaxValue;
            for (int i = 0; i < _values.Length; i++)
                {
                    int cx = dotStart + (int)(i * spacing);
                    float dist = Math.Abs(e.X - cx);
                    if (dist < minDist) { minDist = dist; closest = i; }
                }

                if (closest != _selectedIndex)
                {
                    _selectedIndex = closest;
                    EffortChanged?.Invoke(_values[closest]);
                    Invalidate();
                }
            }
        }

        /// <summary>
        /// 顶部标题行（2026-10-13 用户需求）：左侧粗体标题 + 底缘发丝线（整行宽）。
        /// 透明背景（底色由 Shell 透出），只自绘文字与分隔线——与 FooterPillButton 同口径，
        /// 避免淡入期子控件矩形边界合成出灰线。
        /// </summary>
        private sealed class TitleBarControl : Control
        {
            private static readonly Font FontHeader = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold);

            public TitleBarControl(string title)
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                SetStyle(ControlStyles.Selectable, false);   // 不抢宿主窗口焦点
                BackColor = Color.Transparent;
                Text = title ?? string.Empty;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                var textRect = new Rectangle(14, 0, Math.Max(40, Width - 14 - 36), Height);
                TextRenderer.DrawText(g, Text, FontHeader, textRect, PermissionPalette.TextPrimary,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                using (var pen = new Pen(PermissionPalette.BorderSoft, 1))
                    g.DrawLine(pen, 0, Height - 1, Width - 1, Height - 1);
            }
        }

        /// <summary>
        /// 标题行右侧关闭按钮：× 线条图标，hover 铺灰底圆角胶囊（与 footer 胶囊/输入栏
        /// 工具图标同 hover 色系）并提亮图标。点击由宿主 SafeClose()（经 OnBeforeClose 回填结果）。
        /// </summary>
        private sealed class CloseIconButton : Control
        {
            private bool _hot;

            public CloseIconButton()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                SetStyle(ControlStyles.Selectable, false);   // 不抢宿主窗口焦点
                BackColor = Color.Transparent;
                Cursor = Cursors.Hand;
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                base.OnMouseEnter(e);
                _hot = true;
                Invalidate();
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                _hot = false;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                if (_hot)
                {
                    Color hoverFill = IsDark
                        ? Color.FromArgb(0x3A, 0x3A, 0x44)
                        : Color.FromArgb(0xE8, 0xE8, 0xED);
                    var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                    using (var path = BuildRoundRect(rect, 6.5f))
                    using (var brush = new SolidBrush(hoverFill))
                        g.FillPath(brush, path);
                }

                int cx = Width / 2, cy = Height / 2, r = 4;
                using (var pen = new Pen(_hot ? PermissionPalette.TextPrimary : PermissionPalette.TextSecondary, 1.6f)
                       { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, cx - r, cy - r, cx + r, cy + r);
                    g.DrawLine(pen, cx + r, cy - r, cx - r, cy + r);
                }
            }

            private static GraphicsPath BuildRoundRect(Rectangle rect, float radius)
            {
                var path = new GraphicsPath();
                if (radius <= 0)
                {
                    path.AddRectangle(rect);
                    return path;
                }
                float d = radius * 2;
                if (d > rect.Width) d = rect.Width;
                if (d > rect.Height) d = rect.Height;
                path.AddArc(rect.X, rect.Y, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }
        }

        /// <summary>
        /// footer 内嵌胶囊按钮（"模型管理"入口）：灰底胶囊与推理力度滑块底色同源（TrackFooterBg）
        /// 形成层次，hover 加深底色并提亮文字。透明背景（底色由父级 footerPanel 透出），
        /// 只自绘胶囊与文字——与 EffortTrackControl 同一口径，避免淡入期合成出矩形边界灰线。
        /// </summary>
        private sealed class FooterPillButton : Control
        {
            private static readonly Font FontBtn = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            private bool _hot;

            public FooterPillButton()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                SetStyle(ControlStyles.Selectable, false);   // 不抢宿主窗口焦点
                BackColor = Color.Transparent;
                Cursor = Cursors.Hand;
            }

            /// <summary>按文字量宽（左右各留 8px 呼吸位）。设置 Text 后调用。</summary>
            public void AdjustWidth()
            {
                var size = TextRenderer.MeasureText(Text, FontBtn,
                    new Size(int.MaxValue, Height), TextFormatFlags.NoPadding);
                Width = size.Width + 16;
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                base.OnMouseEnter(e);
                _hot = true;
                Invalidate();
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                _hot = false;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                // 默认无底色（仅次要灰文字，融入 footer 白底）；hover 时才铺灰色下沉底 + 主色文字。
                // hover 底色/圆角与聊天输入框工具图标(IconButton)一致：浅色 #E8E8ED / 暗色 #3A3A44，圆角 6.5。
                if (_hot)
                {
                    Color hoverFill = IsDark
                        ? Color.FromArgb(0x3A, 0x3A, 0x44)
                        : Color.FromArgb(0xE8, 0xE8, 0xED);
                    using (var path = BuildRoundRect(rect, 6.5f))
                    using (var brush = new SolidBrush(hoverFill))
                        g.FillPath(brush, path);
                }
                TextRenderer.DrawText(g, Text, FontBtn, rect,
                    PermissionPalette.TextPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            }

            private static GraphicsPath BuildRoundRect(Rectangle rect, float radius)
            {
                var path = new GraphicsPath();
                if (radius <= 0)
                {
                    path.AddRectangle(rect);
                    return path;
                }
                float d = radius * 2;
                if (d > rect.Width) d = rect.Width;
                if (d > rect.Height) d = rect.Height;
                path.AddArc(rect.X, rect.Y, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }
        }
    }
}

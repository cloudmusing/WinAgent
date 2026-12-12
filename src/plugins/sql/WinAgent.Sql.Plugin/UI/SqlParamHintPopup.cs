using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace WinAgent.Sql.Plugin
{
    /// <summary>参数信息弹窗展示模型（SqlPane 构建字符串，弹窗只管渲染——候选弹窗
    /// CompletionCandidate 同款分工）。Params 已滤返回值行；Current=-1=无当前参
    /// （零参/越界）。</summary>
    public sealed class SqlParamHintModel
    {
        /// <summary>首行开头名（如 dbo.usp_demo）。</summary>
        public string Name;
        /// <summary>参数显示串（"@p int"/"@p varchar(50) OUT"——sys.parameters 名自带 @）。</summary>
        public List<string> Params = new List<string>();
        /// <summary>当前参数下标（加粗+强调色；-1=不粗）。</summary>
        public int Current = -1;
        /// <summary>第二行元信息（"存储过程 · dbo · 3 参数"（call 位标量函数追加 → 返回 int））。</summary>
        public string Meta;
    }

    /// <summary>
    /// SQL 编辑器参数信息弹窗（S3，2026-10-27 实施方案 §3）。非列表——单行签名 Run[]（当前参
    /// 加粗+强调色）+ 第二行元信息；**纯代码构建 Run[]，不用 DataTemplate/Binding**（锁死
    /// SqlCompletionPopup 字段绑定坑教训）。Popup 骨架照抄 SqlCompletionPopup 防坑：StaysOpen=true、
    /// Focusable=false、AllowsTransparency、关闭全部宿主手动驱动；Child Background 非空（不透明底=
    /// 点击弹窗被吞不穿透——静默无事，SSMS 同款）。位置：锚过程名/函数名**词首矩形上方**
    /// `rect.Top - (h+2)`（先排后开：约束宽=封顶宽 Measure 取 h）；上方空间不足翻下方——屏幕
    /// 工作区坐标 + PointToScreen + DPI 折算判定（RelativePoint 对屏幕边是贴边 clamp 不是翻向，
    /// Win7 125% DPI 物理像素/DIP 混用会系统性偏差）。长签名构建期窗口化降级：超宽改
    /// 「…, 前邻参, **当前参**, 后邻参, …」——当前参恒可见（截断从尾部吃会吃掉加粗当前参=本
    /// 功能唯一信息）。
    /// </summary>
    public sealed class SqlParamHintPopup
    {
        private const double MaxWidth = 760;
        private const double PadX = 12;

        private readonly System.Windows.Controls.Primitives.Popup _popup = new System.Windows.Controls.Primitives.Popup
        {
            StaysOpen = true,
            Focusable = false,
            AllowsTransparency = true,
            Placement = PlacementMode.RelativePoint,
            PopupAnimation = PopupAnimation.Fade,
        };
        private readonly Border _shell;
        private readonly TextBlock _line1 = new TextBlock { Focusable = false, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _line2 = new TextBlock { Focusable = false };
        private readonly TextBlock _measure = new TextBlock();   // 宽度预算暂存（离树 Measure 先例 SqlEditorChromeTests）

        private SqlParamHintModel _model;
        private List<RunSpec> _specs = new List<RunSpec>();

        private struct RunSpec
        {
            public string Text;
            public bool Bold;   // 当前参
        }

        public SqlParamHintPopup()
        {
            var font = new FontFamily("Consolas, Microsoft YaHei UI");   // 复合字体：中文（（无参数）等）走回退字体防行高跳变
            _line1.FontFamily = font;
            _line1.FontSize = 12.5;
            _line2.FontFamily = font;
            _line2.FontSize = 10.5;
            _measure.FontFamily = font;
            _measure.FontSize = 12.5;
            _shell = new Border
            {
                Focusable = false,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Background = Brushes.White,       // 必须非空：不透明底吃点击（防穿透到编辑器）
                BorderBrush = Brushes.Black,
                Padding = new Thickness(PadX, 5, PadX, 5),
                Margin = new Thickness(0, 0, 4, 6),   // 自绘双描边近似阴影（Popup AllowsTransparency 免 DropShadow 命中区坑——候选弹窗同款）
                Child = new StackPanel
                {
                    Focusable = false,
                    Children = { _line1, _line2 },
                },
            };
            _popup.Child = _shell;
            ApplyThemeColors();
        }

        public bool IsOpen { get { return _popup.IsOpen; } }

        /// <summary>显示/更新（锚=名字词首矩形，控件坐标）。幂等由调用方保证（同上下文不重排）。</summary>
        public void Show(UIElement placementTarget, Rect nameRect, SqlParamHintModel model)
        {
            _model = model;
            BuildSpecs(model);
            RenderRuns();
            _popup.PlacementTarget = placementTarget;
            _popup.Placement = PlacementMode.RelativePoint;
            // 先排后开（§3 Measure 配方）：约束宽必须=封顶宽（防换行依赖约束）→ 取 h → 定偏移 → 开
            _shell.Measure(new Size(MaxWidth, double.PositiveInfinity));
            double h = _shell.DesiredSize.Height;
            bool above = ShouldPlaceAbove(placementTarget, nameRect, h);
            _popup.HorizontalOffset = nameRect.X;
            _popup.VerticalOffset = above ? nameRect.Top - (h + 2) : nameRect.Bottom + 2;
            _popup.IsOpen = true;
        }

        public void Close()
        {
            _popup.IsOpen = false;
            _model = null;
            _specs = new List<RunSpec>();
        }

        /// <summary>主题应用（SqlPane.ApplyTheme 顺带刷）。Run 前景是构建时快照——重建而非
        /// 遍历改色（ApplyTheme 时弹窗多在关态，_model 空即只刷壳）。</summary>
        public void ApplyTheme()
        {
            ApplyThemeColors();
            if (_model != null) RenderRuns();
        }

        /// <summary>上方空间判定（§3 翻向判定式）：词首屏幕物理 Y - 工作区顶 = 可用物理像素，
        /// 除以 TransformToDevice.M22 折回 DIP 与 h+2 比较；取不到 PresentationSource 时保守上方。</summary>
        private static bool ShouldPlaceAbove(UIElement target, Rect nameRect, double h)
        {
            try
            {
                var px = target.PointToScreen(new Point(nameRect.X, nameRect.Top));
                double availPx = px.Y - SystemParameters.WorkArea.Top;
                var src = PresentationSource.FromVisual(target);
                if (src == null || src.CompositionTarget == null) return true;
                double dip = availPx / src.CompositionTarget.TransformToDevice.M22;
                return dip >= h + 2;
            }
            catch { return true; }
        }

        private void ApplyThemeColors()
        {
            _shell.Background = SqlTheme.CardBg;
            _shell.BorderBrush = SqlTheme.InputBorderStrong;
            _line2.Foreground = SqlTheme.TextTertiary;
            _measure.Foreground = SqlTheme.TextPrimary;
        }

        /// <summary>构建 Run 规格：全量预算超宽 → 窗口化（当前参±1 邻居 + … 省略，当前参恒可见）。</summary>
        private void BuildSpecs(SqlParamHintModel m)
        {
            _specs = new List<RunSpec>();
            if (m.Params.Count == 0)
            {
                _specs.Add(new RunSpec { Text = (m.Name ?? "") + " （无参数）" });
                return;
            }
            var full = new List<RunSpec>();
            full.Add(new RunSpec { Text = m.Name + " " });
            for (int i = 0; i < m.Params.Count; i++)
            {
                if (i > 0) full.Add(new RunSpec { Text = ", " });
                full.Add(new RunSpec { Text = m.Params[i], Bold = i == m.Current });
            }
            if (MeasureWidth(full) <= MaxWidth - 2 * PadX)
            {
                _specs = full;
                return;
            }
            // 窗口化：…, 前邻参, **当前参**, 后邻参, …（Current 无效时取 0）
            int cur = Math.Max(0, Math.Min(m.Current, m.Params.Count - 1));
            _specs.Add(new RunSpec { Text = m.Name + " " });
            if (cur > 0) _specs.Add(new RunSpec { Text = "…, " });
            if (cur - 1 >= 0) _specs.Add(new RunSpec { Text = m.Params[cur - 1] + ", " });
            _specs.Add(new RunSpec { Text = m.Params[cur], Bold = true });
            if (cur + 1 < m.Params.Count) _specs.Add(new RunSpec { Text = ", " + m.Params[cur + 1] });
            if (cur + 2 < m.Params.Count) _specs.Add(new RunSpec { Text = ", …" });
        }

        private double MeasureWidth(List<RunSpec> specs)
        {
            _measure.Inlines.Clear();
            foreach (var s in specs)
            {
                var r = new Run(s.Text);
                if (s.Bold) r.FontWeight = FontWeights.Bold;
                _measure.Inlines.Add(r);
            }
            _measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return _measure.DesiredSize.Width;
        }

        private void RenderRuns()
        {
            _line1.Inlines.Clear();
            foreach (var s in _specs)
            {
                var r = new Run(s.Text)
                {
                    Foreground = s.Bold ? SqlTheme.AccentBrush : SqlTheme.TextPrimary,
                };
                if (s.Bold) r.FontWeight = FontWeights.Bold;
                _line1.Inlines.Add(r);
            }
            _line2.Text = _model != null ? (_model.Meta ?? "") : "";
        }

        // ── 探针（无窗数据模型级——Inline 文本+权重直接断言，比渲染级探针便宜）──

        /// <summary>探针：首行 Run 文本序列（当前参包裹 **…**——数据级断言当前参加粗）。</summary>
        internal string GuiTestHintTexts
        {
            get
            {
                var sb = new System.Text.StringBuilder();
                foreach (var s in _specs)
                {
                    if (s.Bold) sb.Append("**");
                    sb.Append(s.Text);
                    if (s.Bold) sb.Append("**");
                }
                return sb.ToString();
            }
        }

        /// <summary>探针：第二行元信息文本。</summary>
        internal string GuiTestHintMeta { get { return _line2.Text ?? ""; } }
    }
}

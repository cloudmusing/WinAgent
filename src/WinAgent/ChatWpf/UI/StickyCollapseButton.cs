using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace WinAgent.ChatWpf.UI
{
    // ── Sticky-bottom collapse button ──────────────────────────────────────
    //
    // 对齐 WebClawCode 前端的 `.tool-collapse-btn { position: sticky; bottom: 8px }`：
    // 折叠按钮跟随聊天 ScrollViewer 整体滚动，当卡片底部被滚出可视区时，
    // 按钮钉在视口底部(距底 8px)；当卡片底部进入可视区时，按钮回到卡片物理底部。
    //
    // WPF 没有 CSS 那种"相对最近可滚动祖先"的 position:sticky，这里用 Adorner
    // 模拟：Adorner 装饰聊天 ScrollViewer，每次布局/滚动重算可见的"最后一个
    // 展开卡片"的位置，在视口底部画一个浮动折叠按钮。
    //
    // 用法：
    //   1. 卡片展开前，StickyCollapseButton.CaptureExpandOffset() 记录当前画面
    //   2. 卡片展开时，StickyCollapseButton.Register(cardBody, onCollapse, brushes)
    //      (Register 会用第 1 步捕获的偏移作为"展开前画面")
    //   3. 卡片折叠时，StickyCollapseButton.Unregister(cardBody)
    //   4. ChatHostControl 在 ScrollViewer 就绪后 StickyCollapseButton.Attach(viewer)
    // -------------------------------------------------------------------------

    internal static class StickyCollapseButton
    {
        // 已注册的展开卡片：(bodyCard → 折叠回调 + 配色 + 展开前画面偏移)
        private static readonly Dictionary<DependencyObject, Registration> _regs =
            new Dictionary<DependencyObject, Registration>();

        // 最近一次"展开前"捕获的滚动偏移(展开动作发生前一刻的画面)。
        // Register 用它作为该卡片的恢复目标。
        private static double _pendingExpandOffset = -1;

        private static ScrollViewer? _viewer;
        private static StickyCollapseAdorner? _adorner;

        // ── 线程守卫（2026-09-24 15:48 EXCEL 进程终止定罪：会话管理窗线程的消息卡 Register
        // 触碰 Excel 线程创建的 _adorner/_btn → Dispatcher.VerifyAccess 抛 InvalidOperationException，
        // 未处理异常杀死进程）。本类全部状态归 _viewer 所属线程；其它线程（会话管理窗只读回放，
        // 其 ChatHostControl 置 AttachStickyCollapse=false，本就没有贴底浮钮）一律 no-op——
        // 跳过即正确语义，同时杜绝 _regs 跨线程读写。
        private static bool CallerOwnsViewer()
        {
            var v = _viewer;
            return v != null && v.Dispatcher.CheckAccess();
        }

        public static void Attach(ScrollViewer viewer)
        {
            if (_viewer == viewer) return;
            if (_adorner != null)
            {
                _adorner.Detach();
                _adorner = null;
            }
            _viewer = viewer;
            if (_viewer != null)
            {
                var layer = AdornerLayer.GetAdornerLayer(_viewer);
                if (layer != null)
                {
                    _adorner = new StickyCollapseAdorner(_viewer, layer);
                    layer.Add(_adorner);
                }
            }
        }

        public static void Detach()
        {
            if (_adorner != null)
            {
                _adorner.Detach();
                _adorner = null;
            }
            _viewer = null;
        }

        // 在展开动作发生"前一刻"调用，记录当前画面，供 Register 取用。
        // 应在 onToggle(true) 之前调用(ChatMessageView 的展开按钮点击处)。
        public static void CaptureExpandOffset()
        {
            if (!CallerOwnsViewer()) return;
            _pendingExpandOffset = _viewer?.VerticalOffset ?? -1;
        }

        public static void Register(
            FrameworkElement cardBody,
            Action onCollapse,
            Brush background,
            Brush hoverBackground,
            Brush foreground)
        {
            if (!CallerOwnsViewer()) return;
            // 取展开前捕获的画面偏移(若没捕获过则用当前偏移兜底)。
            double expandOffset = _pendingExpandOffset >= 0 ? _pendingExpandOffset : (_viewer?.VerticalOffset ?? 0);
            _pendingExpandOffset = -1;  // 消费掉，避免串到下一张卡片
            _regs[cardBody] = new Registration(onCollapse, background, hoverBackground, foreground, expandOffset);
            _adorner?.OnRegistered();
            _adorner?.InvalidateVisual();
        }

        public static void Unregister(FrameworkElement cardBody)
        {
            if (!CallerOwnsViewer()) return;
            _regs.Remove(cardBody);
            // 注册表空了 → 解绑全局 LayoutUpdated，恢复零开销(面板首屏/大量布局时不受影响)。
            if (_regs.Count == 0) _adorner?.OnAllUnregistered();
            _adorner?.InvalidateVisual();
        }

        // 选择当前视口内"最底部可见的展开卡片"，返回它和它进入视口的可见度。
        // 顺带清理已不在可视树的死引用(关闭/卸载时 Unregister 可能没及时跑)。
        private static FrameworkElement? PickVisibleCard(Rect viewport)
        {
            FrameworkElement? best = null;
            double bestOverlap = 0;
            // 先快判：没有注册卡片直接返回
            if (_regs.Count == 0) return null;

            var dead = new List<DependencyObject>();
            foreach (var kvp in _regs)
            {
                if (!(kvp.Key is FrameworkElement fe))
                {
                    dead.Add(kvp.Key);
                    continue;
                }
                // 已不在可视树(IsVisible=false)→ 标记清理，跳过
                if (!fe.IsVisible)
                {
                    dead.Add(kvp.Key);
                    continue;
                }
                // 卡片相对视口(屏幕坐标)的位置
                var card = new Rect(
                    fe.PointToScreen(new Point(0, 0)),
                    fe.PointToScreen(new Point(fe.ActualWidth, fe.ActualHeight)));
                // 与视口(同样是屏幕坐标)的交集高度
                double top = Math.Max(card.Top, viewport.Top);
                double bottom = Math.Min(card.Bottom, viewport.Bottom);
                double overlap = bottom - top;
                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    best = fe;
                }
            }
            // 清掉本轮发现的死引用，防止注册表无限增长拖慢后续遍历
            if (dead.Count > 0)
            {
                foreach (var d in dead) _regs.Remove(d);
            }
            return best;
        }

        private struct Registration
        {
            public readonly Action OnCollapse;
            public readonly Brush Background;
            public readonly Brush HoverBackground;
            public readonly Brush Foreground;
            public readonly double ExpandOffset;  // 展开时刻的滚动偏移，折叠时恢复
            public Registration(Action onCollapse, Brush bg, Brush hbg, Brush fg, double expandOffset)
            { OnCollapse = onCollapse; Background = bg; HoverBackground = hbg; Foreground = fg; ExpandOffset = expandOffset; }
        }

        // ── Adorner：在 ScrollViewer 之上的装饰层里画按钮 ──
        private sealed class StickyCollapseAdorner : Adorner
        {
            private readonly ScrollViewer _sv;
            private readonly AdornerLayer _layer;
            private readonly Button _btn;
            private FrameworkElement? _activeCard;   // 当前为之显示按钮的卡片
            private Registration _activeReg;
            // LayoutUpdated 是全局事件(整棵 visual tree 任何布局变化都触发)，
            // 而 Reposition 要做 PointToScreen/遍历注册表，直接挂会拖慢关闭/布局。
            // 用节流：LayoutUpdated 只标记脏，下一空闲帧合并跑一次 Reposition。
            private readonly System.Windows.Threading.DispatcherTimer _repositionThrottle;

            private const double BtnSize = 22;       // 按钮命中区
            private const double StickyBottom = 8;   // 对齐 WebClawCode bottom:8px

            public StickyCollapseAdorner(ScrollViewer sv, AdornerLayer layer) : base(sv)
            {
                _sv = sv;
                _layer = layer;
                _btn = BuildButton();
                _btn.PreviewMouseLeftButtonDown += OnCollapseClick;
                AddVisualChild(_btn);
                Focusable = false;
                IsHitTestVisible = true;

                _repositionThrottle = new System.Windows.Threading.DispatcherTimer(
                    TimeSpan.FromMilliseconds(16),  // ~60fps 上限，合并连发布局
                    System.Windows.Threading.DispatcherPriority.Background,
                    (_, __) => { _repositionThrottle.Stop(); Reposition(); },
                    _sv.Dispatcher);
                _repositionThrottle.Stop();

                _sv.ScrollChanged += OnScrollOrSizeChanged;
                _sv.SizeChanged += OnScrollOrSizeChanged;
                // LayoutUpdated 不在构造时挂 —— 它是全局事件，首屏海量布局会高频触发，
                // 即使回调里早返回，事件派发本身也有开销，拖慢面板首次打开。
                // 改为按需：Register(有展开卡片)时挂，Unregister 到空时解绑。
            }

            private void OnCollapseClick(object sender, MouseButtonEventArgs e)
            {
                e.Handled = true;
                // 折叠时恢复到展开时刻记录的画面位置
                double restoreOffset = _activeReg.ExpandOffset;
                _activeReg.OnCollapse?.Invoke();
                RestoreOffset(restoreOffset);
            }

            private void OnScrollOrSizeChanged(object? sender, EventArgs e)
            {
                // 没有展开卡片时直接跳过 —— 首次打开/大量布局时 ScrollChanged 触发频繁，
                // 全量 Reposition(含 PointToScreen)会拖慢面板打开。按钮也用不着。
                if (_regs.Count == 0) { _btn.Visibility = Visibility.Collapsed; return; }
                Reposition();
            }

            // LayoutUpdated 全局高频触发，节流到下一帧合并执行，避免拖慢关闭/布局。
            private void OnLayoutUpdated(object? sender, EventArgs e)
            {
                // 没有展开卡片时连 timer 都不启动，零开销。
                if (_regs.Count == 0) return;
                if (!_repositionThrottle.IsEnabled) _repositionThrottle.Start();
            }

            public void Detach()
            {
                // 用命名方法引用解绑(用 lambda 解绑永远解不掉，会泄漏并累积)。
                _sv.ScrollChanged -= OnScrollOrSizeChanged;
                _sv.SizeChanged -= OnScrollOrSizeChanged;
                _sv.LayoutUpdated -= OnLayoutUpdated;
                _repositionThrottle.Stop();
                _btn.PreviewMouseLeftButtonDown -= OnCollapseClick;
                RemoveVisualChild(_btn);
            }

            // 有展开卡片注册时 → 挂上全局 LayoutUpdated(此时才需要跟着布局重定位)。
            public void OnRegistered()
            {
                _sv.LayoutUpdated -= OnLayoutUpdated;  // 幂等，防重复挂
                _sv.LayoutUpdated += OnLayoutUpdated;
            }

            // 所有卡片都折叠/卸载了 → 解绑 LayoutUpdated，恢复零开销。
            public void OnAllUnregistered()
            {
                _sv.LayoutUpdated -= OnLayoutUpdated;
                _repositionThrottle.Stop();
                _btn.Visibility = Visibility.Collapsed;
            }

            public void InvalidateVisual() => Reposition();

            protected override int VisualChildrenCount => 1;
            protected override Visual GetVisualChild(int index) => _btn;

            protected override Size MeasureOverride(Size availableSize)
            {
                _btn.Measure(new Size(BtnSize, BtnSize));
                return availableSize;
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                Reposition();
                return finalSize;
            }

            private void Reposition()
            {
                if (_sv == null) return;
                // PointToScreen/PointFromScreen/PointToScreen 在控件脱树(尚未布局或已从可视树移除)时
                // 抛 InvalidOperationException。Reposition 由 LayoutUpdated/ScrollChanged/SizeChanged/Arrange
                // 等多处触发，控件脱树期间被回调时静默跳过即可——回到树中后下一次布局会重新定位。
                try
                {
                    // 没有展开卡片时直接隐藏按钮，避免无谓的 PointToScreen(关闭/布局高频触发)。
                    if (_regs.Count == 0)
                    {
                        _btn.Visibility = Visibility.Collapsed;
                        return;
                    }

                    // 视口屏幕坐标
                    var vpTop = _sv.PointToScreen(new Point(0, 0));
                    var vpBot = _sv.PointToScreen(new Point(0, _sv.ViewportHeight));
                    var viewport = new Rect(vpTop, vpBot);

                    var card = PickVisibleCard(viewport);
                    if (card == null)
                    {
                        _btn.Visibility = Visibility.Collapsed;
                        return;
                    }

                    _activeCard = card;
                    _regs.TryGetValue(card, out _activeReg);
                    ApplyCardBrushes(_btn);

                    // 卡片底部(屏幕坐标)
                    var cardBottomScreen = card.PointToScreen(new Point(0, card.ActualHeight));
                    // 视口底部(屏幕坐标) - StickyBottom
                    var vpBottomSticky = viewport.Bottom - StickyBottom;

                    // 卡片底部已在视口内 → 内联折叠按钮可见，隐藏浮动按钮避免重复
                    if (cardBottomScreen.Y <= vpBottomSticky)
                    {
                        _btn.Visibility = Visibility.Collapsed;
                        return;
                    }

                    // 卡片底部在视口外(被遮挡) → 浮动按钮钉视口底部左侧
                    double topInAdorner = _sv.ViewportHeight - BtnSize - StickyBottom;

                    // 横向：三角中心与标题行展开三角、内容卡片内联折叠三角水平对齐。
                    // 三者中心都应在 host x=17：内联按钮中心 = bodyCard left margin(8)+gapWrap/2(9)=17，
                    // sticky 中心也需 = 17 = bodyCard-left(8) + stickyOffset → stickyOffset=9，
                    // 故 sticky 左边 = 9 - BtnSize/2(11) = -2(相对卡片左边框内 2px)。
                    var cardLeftScreen = card.PointToScreen(new Point(0, 0));
                    var cardLeftLocal = _sv.PointFromScreen(new Point(cardLeftScreen.X, 0));
                    double left = cardLeftLocal.X - 2;

                    _btn.Visibility = Visibility.Visible;
                    _btn.Arrange(new Rect(left, topInAdorner, BtnSize, BtnSize));
                    _layer.InvalidateVisual();
                }
                catch (InvalidOperationException)
                {
                    // 控件脱树/尚未布局：PointToScreen 等不可用，静默跳过。
                    _btn.Visibility = Visibility.Collapsed;
                }
            }

            // 折叠后恢复到展开时刻记录的滚动位置，让用户回到展开前的画面。
            // 折叠会让卡片塌缩、整条列表高度变化，直接滚回"内容绝对偏移"会不准；
            // 这里在折叠后用 dispatcher 延一帧(等布局稳定)再恢复到记录的偏移。
            private void RestoreOffset(double offset)
            {
                if (_sv == null) return;
                _sv.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (offset < 0) offset = 0;
                    _sv.ScrollToVerticalOffset(offset);
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }

            private Button BuildButton()
            {
                // 折叠三角 ∧ 与卡片标题行展开三角、内联折叠三角视觉一致：
                // 同样的字形(M 3 4 L 6 7 L 9 4)、描边(1.5)，旋转180°指向上作"收起"。
                // 命中区沿用 BtnSize(22×22) 便于点击，字形居中。
                const string chevron = "M 3 4 L 6 7 L 9 4";
                var glyph = new Path
                {
                    Data = Geometry.Parse(chevron),
                    StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = 12,
                    Height = 10,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransform = new RotateTransform(180),
                    RenderTransformOrigin = new Point(0.5, 0.5)
                    // 不 Fill(只描边)，还原 DrawLines 的两条线段
                };
                glyph.SetBinding(Shape.StrokeProperty,
                    new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });

                var btn = new Button
                {
                    Width = BtnSize,
                    Height = BtnSize,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0),
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    FocusVisualStyle = null,
                    Content = glyph,
                    Background = Brushes.Transparent,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
                    ToolTip = "收起"
                };
                btn.Template = MakeTransparentTemplate();
                return btn;
            }

            // 透明模板，仅渲染 Content（无 hover）。
            // 模板根必须是绑定了 Background 的 Border：否则裸 ContentPresenter 不参与命中，
            // 点击区只剩字形描边的细线条，必须精确点中三角才能触发。
            private static ControlTemplate MakeTransparentTemplate()
            {
                var tpl = new ControlTemplate(typeof(Button));
                var border = new FrameworkElementFactory(typeof(Border));
                border.SetBinding(Border.BackgroundProperty,
                    new System.Windows.Data.Binding("Background")
                    { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                border.SetValue(Border.BorderThicknessProperty, new Thickness(0));
                border.SetValue(Border.PaddingProperty, new Thickness(0));

                var content = new FrameworkElementFactory(typeof(ContentPresenter));
                content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                border.AppendChild(content);

                tpl.VisualTree = border;
                return tpl;
            }

            // 刷新按钮外观：浮动时背景透明(只显示描边三角)，避免不透明底板遮挡卡片左框线。
            // 三角前景用注册的主题色(浅色主题为深灰、暗色主题为亮灰)，保证卡片底色上可读。
            internal void ApplyCardBrushes(Button btn)
            {
                btn.Background = Brushes.Transparent;
                btn.Foreground = _activeReg.Foreground;
            }
        }
    }
}

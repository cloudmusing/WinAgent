using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WinAgent.UI.Wpf
{
    /// <summary>
    /// ComboBox 暗色化辅助：系统 ComboBox chrome（Aero/Luna 主题）的显示框与 Popup 是
    /// 主题固定浅色，不受 Background 属性控制；自绘模板又会破坏输入契约（之前导致全黑回归）。
    /// 这里不改模板，而是在 Loaded + DropDownOpened 时遍历可视化树，把 chrome 的浅色
    /// Border 背景与箭头 Shape 改为暗色。功能弹窗(FeatureView)与模型编辑窗(ModelEditView)共用。
    /// </summary>
    internal static class ComboThemeHelper
    {
        /// <summary>对单个 ComboBox 注册暗色化钩子：Loaded 处理收起态显示框，DropDownOpened 处理 Popup。</summary>
        public static void Apply(ComboBox cb)
        {
            if (cb == null) return;
            DarkenCollapsedChrome(cb);
            cb.Loaded += (s, e) =>
            {
                DarkenCollapsedChrome(cb);
                // 延一帧：chrome 在 Loaded 后可能还需一帧才完全构建。
                cb.Dispatcher.BeginInvoke(new System.Action(() => DarkenCollapsedChrome(cb)),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            };
            cb.DropDownOpened += (s, e) =>
            {
                // Popup 内容在展开时才生成，延一帧确保可视化树就绪。
                cb.Dispatcher.BeginInvoke(new System.Action(() => DarkenPopup(cb)),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            };
        }

        /// <summary>对一棵可视化子树内所有 ComboBox 注册暗色化钩子（功能弹窗 Loaded 后遍历用）。</summary>
        public static void ApplyToAll(DependencyObject root)
        {
            if (root == null) return;
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var d = queue.Dequeue();
                if (d is ComboBox cb) Apply(cb);
                int cnt = VisualTreeHelper.GetChildrenCount(d);
                for (int i = 0; i < cnt; i++)
                {
                    var child = VisualTreeHelper.GetChild(d, i);
                    if (child != null) queue.Enqueue(child);
                }
            }
        }

        /// <summary>收起态显示框：暗色把 chrome 的 Border 背景强制改暗色；两种主题都把
        /// 系统下拉箭头放大——Aero2 的 Arrow Path 本机只按 ~5×3 渲染（用户观感"没有三角"），
        /// 直接换 Path 几何数据为 1.5 倍，原生位置/点击行为/悬停高亮全保留（2026-10-12 定稿，
        /// 替代外挂 ▾ 的正道方案）。</summary>
        private static void DarkenCollapsedChrome(ComboBox cb)
        {
            try
            {
                bool dark = SettingsTheme.IsDark;
                var queue = new Queue<(Visual node, int depth)>();
                queue.Enqueue((cb, 0));
                while (queue.Count > 0)
                {
                    var (v, depth) = queue.Dequeue();
                    if (depth > 8) continue;
                    // Border 一律设暗色（chrome 浅色无论何种形式都覆盖）；跳过 ComboBoxItem。仅暗色。
                    if (dark && v is Border bd && !(v is ComboBoxItem))
                        bd.Background = SettingsTheme.CardBg;
                    if (v is System.Windows.Shapes.Path arrow && arrow.Name == "Arrow")
                    {
                        try { arrow.Data = Geometry.Parse("M 0,0 L 5.25,6 L 10.5,0 Z"); } catch { }
                        if (dark)
                        {
                            arrow.Fill = SettingsTheme.TextPrimary;
                            arrow.Stroke = SettingsTheme.TextPrimary;
                        }
                    }
                    int cnt = VisualTreeHelper.GetChildrenCount(v);
                    for (int i = 0; i < cnt; i++)
                        if (VisualTreeHelper.GetChild(v, i) is Visual child)
                            queue.Enqueue((child, depth + 1));
                }
            }
            catch { }
        }

        /// <summary>展开态 Popup：把 Popup 子树里透明/系统亮色背景改为暗色卡片底。</summary>
        private static void DarkenPopup(ComboBox cb)
        {
            try
            {
                if (!SettingsTheme.IsDark) return;
                var popup = cb.Template?.FindName("PART_Popup", cb) as Popup;
                if (popup?.Child is Visual root) DarkenSubtree(root, 8);
            }
            catch { }
        }

        /// <summary>递归把"透明/系统亮色"背景改为暗色卡片底（保留已设暗色/hover/主题色）。</summary>
        private static void DarkenSubtree(Visual root, int maxDepth)
        {
            var queue = new Queue<(Visual node, int depth)>();
            queue.Enqueue((root, 0));
            while (queue.Count > 0)
            {
                var (v, depth) = queue.Dequeue();
                if (depth > maxDepth) continue;
                if (IsLightOrTransparent(v is Border b ? b.Background : null) && v is Border bd)
                    bd.Background = SettingsTheme.CardBg;
                if (v is Panel p && IsLightOrTransparent(p.Background))
                    p.Background = SettingsTheme.CardBg;
                if (v is ScrollViewer sv && IsLightOrTransparent(sv.Background))
                    sv.Background = SettingsTheme.CardBg;
                if (v is ComboBoxItem ci && IsLightOrTransparent(ci.Background))
                    ci.Background = SettingsTheme.CardBg;
                int cnt = VisualTreeHelper.GetChildrenCount(v);
                for (int i = 0; i < cnt; i++)
                    if (VisualTreeHelper.GetChild(v, i) is Visual child)
                        queue.Enqueue((child, depth + 1));
            }
        }

        private static bool IsLightOrTransparent(Brush b)
            => b == null || b == Brushes.Transparent
               || b == SystemColors.WindowBrush
               || b == SystemColors.ControlLightBrush
               || b == SystemColors.ControlBrush;
    }
}

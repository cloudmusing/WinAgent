using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using WinAgent.Services;
using WinAgent.UI.Sidebar;

namespace WinAgent.ChatWpf.UI
{
    /// <summary>
    /// 聊天面板消息区右键菜单卡（复制 / 复制对话 / 导出对话，2026-10-27，
    /// 参考 源工程 ChatPane 消息区 ContextMenuStrip）。外壳与侧栏 SessionContextMenu
    /// 同构（dsh 菜单卡：ElevatedFill + 半径 10 + 描边 + 阴影，MenuActionItem 复用）；
    /// MousePoint 定位在光标处，点外部关闭（StaysOpen=false）。
    /// 「复制」作用于消息区当前选中文本（canCopySelection=false 置灰不可点）；
    /// 分隔线之下是会话级动作。文案走 lang 表（chat.copy / chat.copyChat / chat.exportChat
    /// ——资源早于功能就位）。
    /// </summary>
    internal sealed class ChatPaneContextMenu : Popup
    {
        public ChatPaneContextMenu(Func<bool> canCopySelection, Action onCopySelection,
            Action onCopyChat, Action onExportChat)
        {
            StaysOpen = false;
            AllowsTransparency = true;
            PopupAnimation = PopupAnimation.Fade;
            Placement = PlacementMode.MousePoint;

            var panel = new StackPanel { Margin = new Thickness(6) };
            panel.Children.Add(new MenuActionItem(Lang.T("chat.copy"), onCopySelection,
                enabled: canCopySelection?.Invoke() ?? false));
            panel.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(6, 4, 6, 4),
                Background = SidebarPalette.BorderL3
            });
            panel.Children.Add(new MenuActionItem(Lang.T("chat.copyChat"), onCopyChat));
            panel.Children.Add(new MenuActionItem(Lang.T("chat.exportChat"), onExportChat));

            Child = new Border
            {
                Background = SidebarPalette.ElevatedFill,
                BorderBrush = SidebarPalette.BorderL3,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                MinWidth = 132,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 18,
                    ShadowDepth = 2,
                    Direction = 270,
                    Opacity = 0.28,
                    Color = Colors.Black
                },
                Child = panel
            };
        }
    }
}

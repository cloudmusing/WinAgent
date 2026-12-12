using System;
using System.Windows.Media;
using WinAgent.Core.Configuration;

namespace WinAgent.ChatWpf.UI
{
    /// <summary>
    /// 聊天外观工厂（Tab化 T3 抽取）：AgentConfig → ChatAppearanceSettings 的镜像组装。
    /// 此前内联在 WpfChatMessageSurfaceHost.ApplyConfig——会话管理窗"会话"Tab 复用同一套外观，
    /// 抽 ChatWpf 单源；两个宿主（Excel 面板 ElementHost / 会话管理独立线程）都在各自线程调用，
    /// BrushConverter 逐线程新建实例笔刷（未冻结 Freezable 线程亲和规避，调研坑2 配套）。
    /// </summary>
    public static class ChatAppearanceFactory
    {
        public static ChatAppearanceSettings Create(AgentConfig config, string culture, bool isDark)
        {
            return new ChatAppearanceSettings
            {
                IsDark = isDark,
                UserBubbleBrush = CreateBrush(config.UserBg, "#F4F4F4"),
                AssistantBubbleBrush = CreateBrush(config.AiBg, "#FFFFFF"),
                ThinkingBrush = CreateBrush(config.ThinkBg, "#F9F9F9"),
                ToolBrush = CreateBrush(config.ToolBg, "#F9F9F9"),
                ToolErrorBrush = CreateBrush(config.ToolErr, "#FCE8E8"),
                PanelBrush = CreateBrush(config.PanelBg, "#FFFFFF"),
                BorderBrush = CreateBrush(config.BorderClr, "#E5E5E5"),
                MetaBrush = CreateBrush(isDark ? "#9A9AA3" : "#8E8E93", "#8E8E93"),
                TextBrush = CreateBrush(isDark ? "#E8E8EC" : "#1D1D1F", "#1D1D1F"),
                // 编辑条目统计 +N/−N 前景（2026-10-05）：暗色亮绿/亮红，浅色压暗保对比度
                EditStatAddedBrush = CreateBrush(isDark ? "#4CAF50" : "#2E7D32", "#4CAF50"),
                EditStatRemovedBrush = CreateBrush(isDark ? "#E57373" : "#B3403A", "#E57373"),
                EmojiBrush = CreateBrush(config.EmojiColor, "#3B82F6"),
                UiCulture = culture,
                ShowEmoji = config.ShowEmoji && !config.SuppressEmoji,
                ShowThinkingCards = config.ShowThinkingCards,
                ShowToolCards = config.ShowToolCards,
                CollapseWorkProcess = config.CollapseWorkProcess,
                ThinkingCardExpandMode = config.ThinkingCardExpandMode,
                ToolCardExpandMode = config.ToolCardExpandMode,
                ShowMessageHeader = config.ShowMessageHeader,
                ShowRunStats = config.ShowRunStats,
                UserMessageRight = config.UserMessageRight,
                AiMessageRight = config.AiMessageRight,
                FullWidthToolHeaders = config.FullWidthToolHeaders,
                CardGapPx = config.CardGapPx,
                HeaderContentGapPx = config.HeaderContentGapPx,
                CardTextGapPx = config.CardTextGapPx,
                ChatStreamRefreshIntervalMs = config.ChatStreamRefreshIntervalMs,
                LineHeightMultiplier = config.ChatLineHeight > 1.0 ? config.ChatLineHeight : 1.0,
                UserBubbleFillBrush = CreateOptionalBrush(config.UserBubbleFillColor),
                UserBubbleBorderBrush = CreateBrush(config.UserBubbleBorderColor, "#E5E5E5"),
                UserBubbleBorderWidth = config.UserBubbleBorderWidth,
                UserBubbleCornerRadius = config.UserBubbleCornerRadius,
                AiBubbleFillBrush = CreateOptionalBrush(config.AiBubbleFillColor),
                AiBubbleBorderBrush = CreateBrush(config.AiBubbleBorderColor, "#E5E5E5"),
                AiBubbleBorderWidth = config.AiBubbleBorderWidth,
                AiBubbleCornerRadius = config.AiBubbleCornerRadius,
                AiMainTextFillBrush = CreateOptionalBrush(config.AiMainTextFillColor),
                AiMainTextBorderBrush = CreateBrush(config.AiMainTextBorderColor, "#C8C8C8"),
                AiMainTextBorderWidth = config.AiMainTextBorderWidth,
                AiMainTextCornerRadius = config.AiMainTextCornerRadius,
                ToolCardFillBrush = CreateOptionalBrush(config.ToolCardFillColor),
                ToolCardFontFamily = string.IsNullOrWhiteSpace(config.ToolCardFontFamily) ? null : config.ToolCardFontFamily,
                ToolCardFontSize = config.ToolCardFontSize,
                ToolCardBorderBrush = CreateBrush(config.ToolCardBorderColor, "#E5E5E5"),
                ToolCardBorderWidth = config.ToolCardBorderWidth,
                ToolCardCornerRadius = config.ToolCardCornerRadius,
                ToolHeaderFillBrush = CreateOptionalBrush(config.ToolHeaderFillColor),
                ToolHeaderTextBrush = CreateOptionalBrush(config.ToolHeaderTextColor),
                ToolHeaderTextBold = config.ToolHeaderTextBold,
                ToolHeaderFontWeight = string.IsNullOrWhiteSpace(config.ToolHeaderFontWeight)
                    ? (config.ToolHeaderTextBold ? "bold" : "normal")
                    : config.ToolHeaderFontWeight,
                ToolContentFontWeight = string.IsNullOrWhiteSpace(config.ToolContentFontWeight)
                    ? "normal" : config.ToolContentFontWeight,
                ToolHeaderFontFamily = string.IsNullOrWhiteSpace(config.ToolHeaderFontFamily) ? null : config.ToolHeaderFontFamily,
                ToolHeaderFontSize = config.ToolHeaderFontSize,
                ToolHeaderCollapseLeft = config.ToolHeaderCollapseLeft,
                ToolHeaderShowEmoji = config.ToolHeaderShowEmoji,
                ToolCollapseButtonLineThreshold = config.ToolCollapseButtonLineThreshold,
                ToolHeaderBorderBrush = CreateBrush(config.ToolHeaderBorderColor, "#E5E5E5"),
                ToolHeaderBorderWidth = config.ToolHeaderBorderWidth,
                ToolHeaderCornerRadius = config.ToolHeaderCornerRadius,
                TableHeaderFillBrush = CreateBrush(config.TableHeaderFillColor, "#E2EAFC"),
                TableBorderBrush = CreateBrush(config.TableBorderColor, "#BFBFBF"),
                TableBorderWidth = Math.Max(0.5, config.TableBorderWidth)
            };
        }

        private static SolidColorBrush CreateBrush(string hex, string fallback)
        {
            var converter = new BrushConverter();
            var value = string.IsNullOrWhiteSpace(hex) ? fallback : hex;
            return (SolidColorBrush)converter.ConvertFromString(value);
        }

        // 空/非法 hex → null（表示回退到原有派生色，向后兼容）。
        private static SolidColorBrush CreateOptionalBrush(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex.Trim()); }
            catch { return null; }
        }
    }
}

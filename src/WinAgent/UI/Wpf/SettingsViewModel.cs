using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using WinAgent.Core.Configuration;
using WinAgent.Core.Agent;
using WinAgent.Configuration;
using WinAgent.Services;

namespace WinAgent.UI.Wpf
{
    public sealed class AppearancePresetDefinition
    {
        public string Name { get; set; } = string.Empty;
        public string[] Hexes { get; set; } = Array.Empty<string>();
        public bool ShowThinkingCards { get; set; }
        public bool ShowToolCards { get; set; }
        public bool ShowEmoji { get; set; }
        public bool ShowMessageHeader { get; set; }
        public bool UserMessageRight { get; set; }
        public bool AiMessageRight { get; set; }
        public bool FullWidthToolHeaders { get; set; }
        public int ChatStreamRefreshIntervalMs { get; set; }
        public int ChatStreamBatchIntervalMs { get; set; }
        public float ChatLineHeight { get; set; }
        public int CardGapPx { get; set; }
        public int HeaderContentGapPx { get; set; }
        public int CardTextGapPx { get; set; }
        public float UiScale { get; set; }
        public string UserBg { get; set; } = string.Empty;
        public string AiBg { get; set; } = string.Empty;
        public string ToolBg { get; set; } = string.Empty;
        public string ToolErr { get; set; } = string.Empty;
        public string ThinkBg { get; set; } = string.Empty;
        public string PanelBg { get; set; } = string.Empty;
        public string InputBg { get; set; } = string.Empty;
        public string BorderClr { get; set; } = string.Empty;
        public string UserBubbleFillColor { get; set; } = string.Empty;
        public string UserBubbleBorderColor { get; set; } = string.Empty;
        public int UserBubbleBorderWidth { get; set; }
        public int UserBubbleCornerRadius { get; set; }
        public string AiBubbleFillColor { get; set; } = string.Empty;
        public string AiBubbleBorderColor { get; set; } = string.Empty;
        public int AiBubbleBorderWidth { get; set; }
        public int AiBubbleCornerRadius { get; set; }
        public string AiMainTextFillColor { get; set; } = string.Empty;
        public string AiMainTextBorderColor { get; set; } = string.Empty;
        public int AiMainTextBorderWidth { get; set; }
        public int AiMainTextCornerRadius { get; set; }
        public string ToolCardFillColor { get; set; } = string.Empty;
        public string ToolCardFontFamily { get; set; } = string.Empty;
        public int ToolCardFontSize { get; set; }
        public string ToolCardBorderColor { get; set; } = string.Empty;
        public int ToolCardBorderWidth { get; set; }
        public int ToolCardCornerRadius { get; set; }
        public string ToolHeaderFillColor { get; set; } = string.Empty;
        public string ToolHeaderTextColor { get; set; } = string.Empty;
        public bool ToolHeaderTextBold { get; set; }
        public string ToolHeaderFontWeight { get; set; } = "bold";
        public string ToolContentFontWeight { get; set; } = "normal";
        public string ToolHeaderFontFamily { get; set; } = string.Empty;
        public int ToolHeaderFontSize { get; set; }
        public bool ToolHeaderCollapseLeft { get; set; }
        public bool ToolHeaderShowEmoji { get; set; }
        public int ToolCollapseButtonLineThreshold { get; set; }
        public string ToolHeaderBorderColor { get; set; } = string.Empty;
        public int ToolHeaderBorderWidth { get; set; }
        public int ToolHeaderCornerRadius { get; set; }
        public string TableHeaderFillColor { get; set; } = string.Empty;
        public string TableBorderColor { get; set; } = string.Empty;
        public double TableBorderWidth { get; set; }

        public void ApplyTo(AgentConfig config)
        {
            config.ShowThinkingCards = ShowThinkingCards;
            config.ShowToolCards = ShowToolCards;
            config.ShowEmoji = ShowEmoji;
            config.ShowMessageHeader = ShowMessageHeader;
            config.UserMessageRight = UserMessageRight;
            config.AiMessageRight = AiMessageRight;
            config.FullWidthToolHeaders = FullWidthToolHeaders;
            config.ChatStreamRefreshIntervalMs = ChatStreamRefreshIntervalMs;
            config.ChatStreamBatchIntervalMs = ChatStreamBatchIntervalMs;
            config.ChatLineHeight = ChatLineHeight;
            config.CardGapPx = CardGapPx;
            config.HeaderContentGapPx = HeaderContentGapPx;
            config.CardTextGapPx = CardTextGapPx;
            config.UiScale = UiScale;
            config.UserBg = UserBg;
            config.AiBg = AiBg;
            config.ToolBg = ToolBg;
            config.ToolErr = ToolErr;
            config.ThinkBg = ThinkBg;
            config.PanelBg = PanelBg;
            config.InputBg = InputBg;
            config.BorderClr = BorderClr;
            config.UserBubbleFillColor = UserBubbleFillColor;
            config.UserBubbleBorderColor = UserBubbleBorderColor;
            config.UserBubbleBorderWidth = UserBubbleBorderWidth;
            config.UserBubbleCornerRadius = UserBubbleCornerRadius;
            config.AiBubbleFillColor = AiBubbleFillColor;
            config.AiBubbleBorderColor = AiBubbleBorderColor;
            config.AiBubbleBorderWidth = AiBubbleBorderWidth;
            config.AiBubbleCornerRadius = AiBubbleCornerRadius;
            config.AiMainTextFillColor = AiMainTextFillColor;
            config.AiMainTextBorderColor = AiMainTextBorderColor;
            config.AiMainTextBorderWidth = AiMainTextBorderWidth;
            config.AiMainTextCornerRadius = AiMainTextCornerRadius;
            config.ToolCardFillColor = ToolCardFillColor;
            config.ToolCardFontFamily = ToolCardFontFamily;
            config.ToolCardFontSize = ToolCardFontSize;
            config.ToolCardBorderColor = ToolCardBorderColor;
            config.ToolCardBorderWidth = ToolCardBorderWidth;
            config.ToolCardCornerRadius = ToolCardCornerRadius;
            config.ToolHeaderFillColor = ToolHeaderFillColor;
            config.ToolHeaderTextColor = ToolHeaderTextColor;
            config.ToolHeaderTextBold = ToolHeaderTextBold;
            config.ToolHeaderFontWeight = string.IsNullOrEmpty(ToolHeaderFontWeight) ? (ToolHeaderTextBold ? "bold" : "normal") : ToolHeaderFontWeight;
            config.ToolContentFontWeight = string.IsNullOrEmpty(ToolContentFontWeight) ? "normal" : ToolContentFontWeight;
            ToolHeaderTextBold = config.ToolHeaderFontWeight == "bold";
            config.ToolHeaderFontFamily = ToolHeaderFontFamily;
            config.ToolHeaderFontSize = ToolHeaderFontSize;
            config.ToolHeaderCollapseLeft = ToolHeaderCollapseLeft;
            config.ToolHeaderShowEmoji = ToolHeaderShowEmoji;
            config.ToolCollapseButtonLineThreshold = ToolCollapseButtonLineThreshold;
            config.ToolHeaderBorderColor = ToolHeaderBorderColor;
            config.ToolHeaderBorderWidth = ToolHeaderBorderWidth;
            config.ToolHeaderCornerRadius = ToolHeaderCornerRadius;
            config.TableHeaderFillColor = TableHeaderFillColor;
            config.TableBorderColor = TableBorderColor;
            config.TableBorderWidth = TableBorderWidth;
        }

        public bool Matches(AgentConfig config)
        {
            return config.ShowThinkingCards == ShowThinkingCards
                && config.ShowToolCards == ShowToolCards
                && config.ShowEmoji == ShowEmoji
                && config.ShowMessageHeader == ShowMessageHeader
                && config.UserMessageRight == UserMessageRight
                && config.AiMessageRight == AiMessageRight
                && config.FullWidthToolHeaders == FullWidthToolHeaders
                && config.ChatStreamRefreshIntervalMs == ChatStreamRefreshIntervalMs
                && config.ChatStreamBatchIntervalMs == ChatStreamBatchIntervalMs
                && Math.Abs(config.ChatLineHeight - ChatLineHeight) < 0.001f
                && config.CardGapPx == CardGapPx
                && config.HeaderContentGapPx == HeaderContentGapPx
                && config.CardTextGapPx == CardTextGapPx
                && Math.Abs(config.UiScale - UiScale) < 0.001f
                && Same(config.UserBg, UserBg)
                && Same(config.AiBg, AiBg)
                && Same(config.ToolBg, ToolBg)
                && Same(config.ToolErr, ToolErr)
                && Same(config.ThinkBg, ThinkBg)
                && Same(config.PanelBg, PanelBg)
                && Same(config.InputBg, InputBg)
                && Same(config.BorderClr, BorderClr)
                && Same(config.UserBubbleFillColor, UserBubbleFillColor)
                && Same(config.UserBubbleBorderColor, UserBubbleBorderColor)
                && config.UserBubbleBorderWidth == UserBubbleBorderWidth
                && config.UserBubbleCornerRadius == UserBubbleCornerRadius
                && Same(config.AiBubbleFillColor, AiBubbleFillColor)
                && Same(config.AiBubbleBorderColor, AiBubbleBorderColor)
                && config.AiBubbleBorderWidth == AiBubbleBorderWidth
                && config.AiBubbleCornerRadius == AiBubbleCornerRadius
                && Same(config.AiMainTextFillColor, AiMainTextFillColor)
                && Same(config.AiMainTextBorderColor, AiMainTextBorderColor)
                && config.AiMainTextBorderWidth == AiMainTextBorderWidth
                && config.AiMainTextCornerRadius == AiMainTextCornerRadius
                && Same(config.ToolCardFillColor, ToolCardFillColor)
                && Same(config.ToolCardFontFamily, ToolCardFontFamily)
                && config.ToolCardFontSize == ToolCardFontSize
                && Same(config.ToolCardBorderColor, ToolCardBorderColor)
                && config.ToolCardBorderWidth == ToolCardBorderWidth
                && config.ToolCardCornerRadius == ToolCardCornerRadius
                && Same(config.ToolHeaderFillColor, ToolHeaderFillColor)
                && Same(config.ToolHeaderTextColor, ToolHeaderTextColor)
                && config.ToolHeaderTextBold == ToolHeaderTextBold
                && (config.ToolHeaderFontWeight ?? "") == (ToolHeaderFontWeight ?? "")
                && (config.ToolContentFontWeight ?? "") == (ToolContentFontWeight ?? "")
                && Same(config.ToolHeaderFontFamily, ToolHeaderFontFamily)
                && config.ToolHeaderFontSize == ToolHeaderFontSize
                && config.ToolHeaderCollapseLeft == ToolHeaderCollapseLeft
                && config.ToolHeaderShowEmoji == ToolHeaderShowEmoji
                && config.ToolCollapseButtonLineThreshold == ToolCollapseButtonLineThreshold
                && Same(config.ToolHeaderBorderColor, ToolHeaderBorderColor)
                && config.ToolHeaderBorderWidth == ToolHeaderBorderWidth
                && config.ToolHeaderCornerRadius == ToolHeaderCornerRadius
                && Same(config.TableHeaderFillColor, TableHeaderFillColor)
                && Same(config.TableBorderColor, TableBorderColor)
                && Math.Abs(config.TableBorderWidth - TableBorderWidth) < 0.001;
        }

        private static bool Same(string left, string right)
        {
            return string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 设置窗口数据中枢。实现 INotifyPropertyChanged（AgentConfig 本身没有）。
    /// 每个属性的 setter 写盘到 ConfigStore，保持自动保存语义。
    /// </summary>
    public class SettingsViewModel : INotifyPropertyChanged
    {
        private readonly AgentConfig _config;

        // ── 写盘防抖 ──
        // 用 DispatcherTimer（Tick 在 UI 线程触发）合并连续写盘。拖动滑块/调色时原本
        // 每移动一像素触发一次完整序列化 + 磁盘写，现在静止后 300ms 合并一次。
        // 关键：序列化与写盘都串行在 UI 线程，后台线程完全不碰 _config 对象图，
        // 根除"ThreadPool 线程序列化正在被 UI 修改的对象"的并发崩溃。
        private readonly System.Windows.Threading.DispatcherTimer _saveTimer;
        private bool _dirty;
        // 供 ModelRow 持久化 enabled 切换使用（内部可见）。
        internal AgentConfig Config => _config;

        // ── 主题色预设 ──
        public static readonly string[] PresetHexColors =
        {
            "#3B82F6", "#8B5CF6", "#6366F1", "#14B8A6",
            "#10B981", "#F43F5E", "#EC4899", "#F97316"
        };

        public static readonly AppearancePresetDefinition[] AppearancePresets =
        {
            CreateAppearancePreset("明亮模式", new[] { "#FFFFFF", "#FFFFFF", "#EBEBEB", "#FCE8E8", "#EBEBEB", "#F8F9FA", "#FFFFFF", "#E5E5E5" }),
            CreateAppearancePreset("暗黑模式", new[] { "#2B4C7E", "#2A2A32", "#26262E", "#4A2530", "#26262E", "#1E1E24", "#26262E", "#3A3A44" }),
        };

        public ObservableCollection<ModelRow> Models { get; } = new ObservableCollection<ModelRow>();

        static SettingsViewModel()
        {
            ApplyPresetOneDefinition();
            ApplyPresetTwoDefinition();
        }

        public SettingsViewModel()
        {
            _config = ConfigStore.Load();
            ReloadModels();

            // 防抖 timer：SettingsViewModel 在 UI 线程构造，DispatcherTimer 默认绑定当前
            // 线程的 Dispatcher，Tick 回调在 UI 线程执行。
            _saveTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(300)
            };
            _saveTimer.Tick += (_, __) =>
            {
                _saveTimer.Stop();
                if (_dirty)
                {
                    _dirty = false;
                    ConfigStore.Save(_config);
                }
            };

            // 计算当前选中的配色预设索引
            ComputeSelectedPreset();
        }

        private void MarkDirty()
        {
            _dirty = true;
            _saveTimer.Stop();   // 重置计时：连续改动只保留最后一次 300ms 后触发
            _saveTimer.Start();
        }

        /// <summary>强制把待写立即落盘。窗口关闭时调用，防丢数据。</summary>
        internal void FlushPendingSave()
        {
            _saveTimer.Stop();
            if (_dirty)
            {
                _dirty = false;
                ConfigStore.Save(_config);
            }
        }

        private static void ApplyPresetOneDefinition()
        {
            // 2026-10-01 用户定稿：明亮预设 = 当时的用户配置快照（此后调预设请同步更新此处）
            if (AppearancePresets.Length < 1 || AppearancePresets[0] == null)
                return;

            var preset = AppearancePresets[0];
            preset.Hexes = new[] { "#FFFFFF", "#FFFFFF", "#EBEBEB", "#FCE8E8", "#EBEBEB", "#F8F9FA", "#FFFFFF", "#E5E5E5" };
            preset.ShowThinkingCards = true;
            preset.ShowToolCards = true;
            preset.ShowEmoji = true;
            preset.ShowMessageHeader = false;
            preset.UserMessageRight = true;
            preset.AiMessageRight = false;
            preset.FullWidthToolHeaders = true;
            preset.ChatStreamRefreshIntervalMs = 30;
            preset.ChatStreamBatchIntervalMs = 30;
            // 2026-10-04 用户定稿快照：行间距 1.2、工具卡内容字重 normal（其余与上一版一致）
            preset.ChatLineHeight = 1.2f;
            preset.CardGapPx = 4;
            preset.HeaderContentGapPx = 2;
            preset.CardTextGapPx = 8;
            preset.UiScale = 0.9f;

            preset.UserBg = "#FFFFFF";
            preset.AiBg = "#FFFFFF";
            preset.ToolBg = "#EBEBEB";
            preset.ToolErr = "#FCE8E8";
            preset.ThinkBg = "#EBEBEB";
            preset.PanelBg = "#F8F9FA";
            preset.InputBg = "#FFFFFF";
            preset.BorderClr = "#E5E5E5";

            preset.UserBubbleFillColor = "#E8F0FE";
            preset.UserBubbleBorderColor = "#FFFFFF";
            preset.UserBubbleBorderWidth = 0;
            preset.UserBubbleCornerRadius = 2;

            preset.AiBubbleFillColor = "#F8F9FA";
            preset.AiBubbleBorderColor = "#C8C8C8";
            preset.AiBubbleBorderWidth = 0;
            preset.AiBubbleCornerRadius = 18;
            preset.AiMainTextFillColor = "#F8F9FA";
            preset.AiMainTextBorderColor = "#F8F9FA";
            preset.AiMainTextBorderWidth = 0;
            preset.AiMainTextCornerRadius = 2;

            preset.ToolCardFillColor = "#F8F9FA";
            preset.ToolCardFontFamily = "";
            preset.ToolCardFontSize = 13;
            preset.ToolCardBorderColor = "#EEEEEE";
            preset.ToolCardBorderWidth = 1;
            preset.ToolCardCornerRadius = 4;

            preset.ToolHeaderFillColor = "#F8F9FA";
            preset.ToolHeaderTextColor = "#1D1D1F";  // 与正文同色（2026-10-01 用户定稿；浅色正文 #1D1D1F）
            preset.ToolHeaderTextBold = false;
            preset.ToolHeaderFontWeight = "light";
            preset.ToolContentFontWeight = "normal";
            preset.ToolHeaderFontFamily = "";
            preset.ToolHeaderFontSize = 13;
            preset.ToolHeaderCollapseLeft = false;
            preset.ToolHeaderShowEmoji = false;
            preset.ToolCollapseButtonLineThreshold = 10;
            preset.ToolHeaderBorderColor = "#F8F9FA";
            preset.ToolHeaderBorderWidth = 0;
            preset.ToolHeaderCornerRadius = 11;

            preset.TableHeaderFillColor = "#E8F3FF";
            preset.TableBorderColor = "#000000";
            preset.TableBorderWidth = 0.5;
        }

        private static void ApplyPresetTwoDefinition()
        {
            if (AppearancePresets.Length < 2 || AppearancePresets[1] == null)
                return;

            // ── 方案二 = 暗黑模式 ──
            // 背景用深灰蓝系，文字由渲染层按 PanelBg 亮度自动切亮色；输入面板
            // (ChatInputPanel) 同样按 PanelBg 亮度切暗色底，与消息区视觉统一。
            var preset = AppearancePresets[1];
            // 配色 2026-10-01 定稿：对齐 ZCode 暗黑——主底 neutral-900 #171717、卡片 #262626、
            // 用户气泡 surface #232323、边框 10%白 #2E2E2E、思考/工具标题强调 #A78BFA(trajectory-reasoning)。
            // 2026-10-01 用户定稿：暗黑预设 = ZCode 暗黑色板 + 内容填充同底色 + 标题正文同色，
            // 由当前 config 快照生成（此后调整请同步更新此处或让助手重拍快照）。
            // 2026-10-04 用户定稿快照：正文卡底取消 12% 强制提亮（同底色后卡片无轮廓），
            // 工具卡边框宽度 0→2 描出卡片边界（其余字段与上一版快照一致，探针全字段命中）。
            preset.Hexes = new[] { "#232323", "#171717", "#171717", "#362020", "#171717", "#171717", "#262626", "#2E2E2E" };
            preset.ShowThinkingCards = true;
            preset.ShowToolCards = true;
            preset.ShowEmoji = true;
            preset.ShowMessageHeader = false;
            preset.UserMessageRight = true;
            preset.AiMessageRight = false;
            preset.FullWidthToolHeaders = true;
            preset.ChatStreamRefreshIntervalMs = 30;
            preset.ChatStreamBatchIntervalMs = 30;
            // 2026-10-04 用户定稿：暗黑行距默认与明亮同值 1.2
            preset.ChatLineHeight = 1.2f;
            preset.CardGapPx = 4;
            preset.HeaderContentGapPx = 2;
            preset.CardTextGapPx = 8;
            preset.UiScale = 0.9f;

            preset.UserBg = "#232323";
            preset.AiBg = "#171717";
            preset.ToolBg = "#171717";
            preset.ToolErr = "#362020";
            preset.ThinkBg = "#171717";
            preset.PanelBg = "#171717";
            preset.InputBg = "#262626";
            preset.BorderClr = "#2E2E2E";

            preset.UserBubbleFillColor = "#232323";
            preset.UserBubbleBorderColor = "#2E2E2E";
            preset.UserBubbleBorderWidth = 0;
            preset.UserBubbleCornerRadius = 2;

            preset.AiBubbleFillColor = "#171717";
            preset.AiBubbleBorderColor = "#2E2E2E";
            preset.AiBubbleBorderWidth = 0;
            preset.AiBubbleCornerRadius = 18;
            preset.AiMainTextFillColor = "#171717";
            preset.AiMainTextBorderColor = "#171717";
            preset.AiMainTextBorderWidth = 0;
            preset.AiMainTextCornerRadius = 2;

            preset.ToolCardFillColor = "#171717";
            preset.ToolCardFontFamily = "";
            preset.ToolCardFontSize = 13;
            preset.ToolCardBorderColor = "#2E2E2E";
            preset.ToolCardBorderWidth = 2;
            preset.ToolCardCornerRadius = 4;

            preset.ToolHeaderFillColor = "#171717";
            preset.ToolHeaderTextColor = "#E8E8EC";
            preset.ToolHeaderTextBold = false;
            preset.ToolHeaderFontWeight = "light";
            preset.ToolContentFontWeight = "light";
            preset.ToolHeaderFontFamily = "";
            preset.ToolHeaderFontSize = 13;
            preset.ToolHeaderCollapseLeft = false;
            preset.ToolHeaderShowEmoji = false;
            preset.ToolCollapseButtonLineThreshold = 10;
            preset.ToolHeaderBorderColor = "#171717";
            preset.ToolHeaderBorderWidth = 0;
            preset.ToolHeaderCornerRadius = 11;

            preset.TableHeaderFillColor = "#2E2E2E";
            preset.TableBorderColor = "#4A4A55";
            preset.TableBorderWidth = 0.5;
        }

        // ── 通用页：语言 ──
        public string UICulture => _config.UICulture ?? "";

        /// <summary>设置语言并触发重开（调用方处理 DialogResult.Retry）。</summary>
        public Action<string> OnLanguageChanged { get; set; }

        public void SetLanguage(string culture)
        {
            _config.UICulture = string.IsNullOrEmpty(culture) ? null : culture;
            // 语言切换会立即触发窗口重建（RequestClose.Retry），必须即时落盘，
            // 否则新窗口 Load 会读到旧语言。
            ConfigStore.Save(_config);
            var newCulture = string.IsNullOrEmpty(culture)
                ? Lang.ResolveCulture(System.Globalization.CultureInfo.CurrentUICulture.Name)
                : culture;
            Lang.LoadLanguage(newCulture);
            OnLanguageChanged?.Invoke(culture);
        }

        // ── 聊天显示页 ──
        private static AppearancePresetDefinition CreateAppearancePreset(string name, string[] hexes)
        {
            var defaults = new AgentConfig();
            return new AppearancePresetDefinition
            {
                Name = name,
                Hexes = hexes,
                ShowThinkingCards = defaults.ShowThinkingCards,
                ShowToolCards = defaults.ShowToolCards,
                ShowEmoji = defaults.ShowEmoji,
                ShowMessageHeader = defaults.ShowMessageHeader,
                UserMessageRight = defaults.UserMessageRight,
                AiMessageRight = defaults.AiMessageRight,
                FullWidthToolHeaders = defaults.FullWidthToolHeaders,
                ChatStreamRefreshIntervalMs = defaults.ChatStreamRefreshIntervalMs,
                ChatStreamBatchIntervalMs = defaults.ChatStreamBatchIntervalMs,
                ChatLineHeight = defaults.ChatLineHeight,
                CardGapPx = defaults.CardGapPx,
                HeaderContentGapPx = defaults.HeaderContentGapPx,
                CardTextGapPx = defaults.CardTextGapPx,
                UiScale = defaults.UiScale,
                UserBg = hexes[0],
                AiBg = hexes[1],
                ToolBg = hexes[2],
                ToolErr = hexes[3],
                ThinkBg = hexes[4],
                PanelBg = hexes[5],
                InputBg = hexes[6],
                BorderClr = hexes[7],
                UserBubbleFillColor = defaults.UserBubbleFillColor,
                UserBubbleBorderColor = defaults.UserBubbleBorderColor,
                UserBubbleBorderWidth = defaults.UserBubbleBorderWidth,
                UserBubbleCornerRadius = defaults.UserBubbleCornerRadius,
                AiBubbleFillColor = defaults.AiBubbleFillColor,
                AiBubbleBorderColor = defaults.AiBubbleBorderColor,
                AiBubbleBorderWidth = defaults.AiBubbleBorderWidth,
                AiBubbleCornerRadius = defaults.AiBubbleCornerRadius,
                AiMainTextFillColor = defaults.AiMainTextFillColor,
                AiMainTextBorderColor = defaults.AiMainTextBorderColor,
                AiMainTextBorderWidth = defaults.AiMainTextBorderWidth,
                AiMainTextCornerRadius = defaults.AiMainTextCornerRadius,
                ToolCardFillColor = defaults.ToolCardFillColor,
                ToolCardFontFamily = defaults.ToolCardFontFamily,
                ToolCardFontSize = defaults.ToolCardFontSize,
                ToolCardBorderColor = defaults.ToolCardBorderColor,
                ToolCardBorderWidth = defaults.ToolCardBorderWidth,
                ToolCardCornerRadius = defaults.ToolCardCornerRadius,
                ToolHeaderFillColor = defaults.ToolHeaderFillColor,
                ToolHeaderTextColor = defaults.ToolHeaderTextColor,
                ToolHeaderTextBold = defaults.ToolHeaderTextBold,
                ToolHeaderFontWeight = defaults.ToolHeaderFontWeight,
                ToolContentFontWeight = defaults.ToolContentFontWeight,
                ToolHeaderFontFamily = defaults.ToolHeaderFontFamily,
                ToolHeaderFontSize = defaults.ToolHeaderFontSize,
                ToolHeaderCollapseLeft = defaults.ToolHeaderCollapseLeft,
                ToolHeaderShowEmoji = defaults.ToolHeaderShowEmoji,
                ToolCollapseButtonLineThreshold = defaults.ToolCollapseButtonLineThreshold,
                ToolHeaderBorderColor = defaults.ToolHeaderBorderColor,
                ToolHeaderBorderWidth = defaults.ToolHeaderBorderWidth,
                ToolHeaderCornerRadius = defaults.ToolHeaderCornerRadius,
                TableHeaderFillColor = defaults.TableHeaderFillColor,
                TableBorderColor = defaults.TableBorderColor,
                TableBorderWidth = defaults.TableBorderWidth
            };
        }

        public bool ShowThinkingCards
        {
            get => _config.ShowThinkingCards;
            set { _config.ShowThinkingCards = value; MarkDirty(); }
        }
        public bool ShowToolCards
        {
            get => _config.ShowToolCards;
            set { _config.ShowToolCards = value; MarkDirty(); }
        }
        /// <summary>thinking 卡片展开三态：auto=输出时展开结束折叠(默认)/always=始终展开/collapsed=始终折叠。不参与外观预设 ApplyTo/Matches，切预设不重置。</summary>
        public string ThinkingCardExpandMode
        {
            get => _config.ThinkingCardExpandMode;
            set { _config.ThinkingCardExpandMode = value; MarkDirty(); }
        }
        /// <summary>tool 卡片展开三态：collapsed=始终折叠(默认)/auto=执行时展开完成折叠/expanded=始终展开。不参与外观预设 ApplyTo/Matches，切预设不重置。</summary>
        public string ToolCardExpandMode
        {
            get => _config.ToolCardExpandMode;
            set { _config.ToolCardExpandMode = value; MarkDirty(); }
        }
        /// <summary>定稿后把本轮工具/思考/中间文字折进"已工作 X"折叠块（ZCode 式），仅显示
        /// 轮末最终回答；流式过程不受影响。不参与外观预设 ApplyTo/Matches，切预设不重置。</summary>
        public bool CollapseWorkProcess
        {
            get => _config.CollapseWorkProcess;
            set { _config.CollapseWorkProcess = value; MarkDirty(); }
        }
        public bool ShowEmoji
        {
            get => _config.ShowEmoji;
            set { _config.ShowEmoji = value; MarkDirty(); }
        }
        public bool SuppressEmoji
        {
            get => _config.SuppressEmoji;
            set { _config.SuppressEmoji = value; MarkDirty(); }
        }

        // ── 聊天显示页：布局 ──
        public bool ShowMessageHeader
        {
            get => _config.ShowMessageHeader;
            set { _config.ShowMessageHeader = value; MarkDirty(); }
        }
        public bool ShowRunStats
        {
            get => _config.ShowRunStats;
            set { _config.ShowRunStats = value; MarkDirty(); }
        }
        public bool UserMessageRight
        {
            get => _config.UserMessageRight;
            set { _config.UserMessageRight = value; MarkDirty(); }
        }
        public bool AiMessageRight
        {
            get => _config.AiMessageRight;
            set { _config.AiMessageRight = value; MarkDirty(); }
        }
        public bool FullWidthToolHeaders
        {
            get => _config.FullWidthToolHeaders;
            set { _config.FullWidthToolHeaders = value; MarkDirty(); }
        }
        public int ChatStreamRefreshIntervalMs
        {
            get => _config.ChatStreamRefreshIntervalMs;
            set
            {
                _config.ChatStreamRefreshIntervalMs = Math.Max(0, Math.Min(500, value));
                MarkDirty();
            }
        }
        public int ChatStreamBatchIntervalMs
        {
            get => _config.ChatStreamBatchIntervalMs;
            set
            {
                _config.ChatStreamBatchIntervalMs = Math.Max(0, Math.Min(500, value));
                MarkDirty();
            }
        }
        // 正文行间距倍数（1.0=默认；只放宽不收紧，见 MarkdownFlowDocumentBuilder）。
        public double ChatLineHeight
        {
            get => _config.ChatLineHeight;
            set
            {
                _config.ChatLineHeight = (float)Math.Max(1.0, Math.Min(2.5, Math.Round(value, 2)));
                MarkDirty();
            }
        }
        public string PanelBg
        {
            get => _config.PanelBg;
            set { _config.PanelBg = value; MarkDirty(); }
        }

        // ── 卡片样式：用户消息气泡 ──
        public string UserBubbleFillColor
        {
            get => _config.UserBubbleFillColor;
            set { _config.UserBubbleFillColor = value; MarkDirty(); }
        }
        public string UserBubbleBorderColor
        {
            get => _config.UserBubbleBorderColor;
            set { _config.UserBubbleBorderColor = value; MarkDirty(); }
        }
        public int UserBubbleBorderWidth
        {
            get => _config.UserBubbleBorderWidth;
            set { _config.UserBubbleBorderWidth = value; MarkDirty(); }
        }
        public int UserBubbleCornerRadius
        {
            get => _config.UserBubbleCornerRadius;
            set { _config.UserBubbleCornerRadius = value; MarkDirty(); }
        }
        // ── AI 消息气泡 ──
        public string AiBubbleFillColor
        {
            get => _config.AiBubbleFillColor;
            set { _config.AiBubbleFillColor = value; MarkDirty(); }
        }
        public string AiBubbleBorderColor
        {
            get => _config.AiBubbleBorderColor;
            set { _config.AiBubbleBorderColor = value; MarkDirty(); }
        }
        public int AiBubbleBorderWidth
        {
            get => _config.AiBubbleBorderWidth;
            set { _config.AiBubbleBorderWidth = value; MarkDirty(); }
        }
        public int AiBubbleCornerRadius
        {
            get => _config.AiBubbleCornerRadius;
            set { _config.AiBubbleCornerRadius = value; MarkDirty(); }
        }
        public string AiMainTextFillColor
        {
            get => _config.AiMainTextFillColor;
            set { _config.AiMainTextFillColor = value; MarkDirty(); }
        }
        public string AiMainTextBorderColor
        {
            get => _config.AiMainTextBorderColor;
            set { _config.AiMainTextBorderColor = value; MarkDirty(); }
        }
        public int AiMainTextBorderWidth
        {
            get => _config.AiMainTextBorderWidth;
            set { _config.AiMainTextBorderWidth = value; MarkDirty(); }
        }
        public int AiMainTextCornerRadius
        {
            get => _config.AiMainTextCornerRadius;
            set { _config.AiMainTextCornerRadius = value; MarkDirty(); }
        }
        // ── thinking / tool 内容卡片 ──
        public string ToolCardFillColor
        {
            get => _config.ToolCardFillColor;
            set { _config.ToolCardFillColor = value; MarkDirty(); }
        }
        public string ToolCardFontFamily
        {
            get => _config.ToolCardFontFamily;
            set { _config.ToolCardFontFamily = value; MarkDirty(); }
        }
        public int ToolCardFontSize
        {
            get => _config.ToolCardFontSize;
            set { _config.ToolCardFontSize = value; MarkDirty(); }
        }
        public string ToolCardBorderColor
        {
            get => _config.ToolCardBorderColor;
            set { _config.ToolCardBorderColor = value; MarkDirty(); }
        }
        public int ToolCardBorderWidth
        {
            get => _config.ToolCardBorderWidth;
            set { _config.ToolCardBorderWidth = value; MarkDirty(); }
        }
        public int ToolCardCornerRadius
        {
            get => _config.ToolCardCornerRadius;
            set { _config.ToolCardCornerRadius = value; MarkDirty(); }
        }
        // ── thinking / tool 标题行 chip ──
        public string ToolHeaderFillColor
        {
            get => _config.ToolHeaderFillColor;
            set { _config.ToolHeaderFillColor = value; MarkDirty(); }
        }
        public string ToolHeaderTextColor
        {
            get => _config.ToolHeaderTextColor;
            set { _config.ToolHeaderTextColor = value; MarkDirty(); }
        }
        public bool ToolHeaderTextBold
        {
            get => _config.ToolHeaderTextBold;
            set { _config.ToolHeaderTextBold = value; MarkDirty(); }
        }

        /// <summary>卡片内容字重三态（2026-10-01）：light=变淡(常规字重+60%透明) / normal=常规 / bold=加粗。</summary>
        public string ToolContentFontWeight
        {
            get => string.IsNullOrWhiteSpace(_config.ToolContentFontWeight) ? "normal" : _config.ToolContentFontWeight;
            set { _config.ToolContentFontWeight = value == "light" || value == "bold" ? value : "normal"; MarkDirty(); }
        }

        /// <summary>标题行字重三态（2026-09-30）：light=变淡 / normal=常规 / bold=加粗。
        /// 读：优先新字段，空串回退旧布尔；写：双写保持旧字段兼容。</summary>
        public string ToolHeaderFontWeight
        {
            get => string.IsNullOrWhiteSpace(_config.ToolHeaderFontWeight)
                ? (_config.ToolHeaderTextBold ? "bold" : "normal")
                : _config.ToolHeaderFontWeight;
            set
            {
                var v = value == "light" ? "light" : value == "bold" ? "bold" : "normal";
                _config.ToolHeaderFontWeight = v;
                _config.ToolHeaderTextBold = v == "bold";
                MarkDirty();
            }
        }
        public string ToolHeaderFontFamily
        {
            get => _config.ToolHeaderFontFamily;
            set { _config.ToolHeaderFontFamily = value; MarkDirty(); }
        }
        public int ToolHeaderFontSize
        {
            get => _config.ToolHeaderFontSize;
            set { _config.ToolHeaderFontSize = value; MarkDirty(); }
        }
        public bool ToolHeaderCollapseLeft
        {
            get => _config.ToolHeaderCollapseLeft;
            set { _config.ToolHeaderCollapseLeft = value; MarkDirty(); }
        }
        public bool ToolHeaderShowEmoji
        {
            get => _config.ToolHeaderShowEmoji;
            set { _config.ToolHeaderShowEmoji = value; MarkDirty(); }
        }
        public int ToolCollapseButtonLineThreshold
        {
            get => _config.ToolCollapseButtonLineThreshold;
            set { _config.ToolCollapseButtonLineThreshold = Math.Max(0, value); MarkDirty(); }
        }
        public string ToolHeaderBorderColor
        {
            get => _config.ToolHeaderBorderColor;
            set { _config.ToolHeaderBorderColor = value; MarkDirty(); }
        }
        public int ToolHeaderBorderWidth
        {
            get => _config.ToolHeaderBorderWidth;
            set { _config.ToolHeaderBorderWidth = value; MarkDirty(); }
        }
        public int ToolHeaderCornerRadius
        {
            get => _config.ToolHeaderCornerRadius;
            set { _config.ToolHeaderCornerRadius = value; MarkDirty(); }
        }
        public string TableHeaderFillColor
        {
            get => _config.TableHeaderFillColor;
            set { _config.TableHeaderFillColor = value; MarkDirty(); }
        }
        public string TableBorderColor
        {
            get => _config.TableBorderColor;
            set { _config.TableBorderColor = value; MarkDirty(); }
        }
        public double TableBorderWidth
        {
            get => _config.TableBorderWidth;
            set
            {
                _config.TableBorderWidth = Math.Max(0.5, Math.Round(value * 2, MidpointRounding.AwayFromZero) / 2.0);
                MarkDirty();
            }
        }

        // ── 高级页 ──
        public bool DebugMode
        {
            get => _config.DebugMode;
            set { _config.DebugMode = value; MarkDirty(); }
        }
        /// <summary>允许 AI 执行写操作(写入/格式化/保存等)。关闭后每次写操作会弹窗询问用户。改动即时同步到运行时。</summary>
        public bool EnableWriteOperations
        {
            get => _config.EnableWriteOperations;
            set { _config.EnableWriteOperations = value; MarkDirty(); ToolExecutionContext.UpdateConfig(_config); }
        }
        /// <summary>允许 AI 执行危险操作(删除/覆盖/运行宏等)。关闭后每次危险操作会弹窗询问用户。改动即时同步到运行时。</summary>
        public bool EnableDestructiveOperations
        {
            get => _config.EnableDestructiveOperations;
            set { _config.EnableDestructiveOperations = value; MarkDirty(); ToolExecutionContext.UpdateConfig(_config); }
        }
        /// <summary>插件侧联网搜索（web_search/web_fetch 工具）总开关。改动即时同步运行时（工具热读 ToolExecutionContext.Config）。</summary>
        public bool WebSearchEnabled
        {
            get => _config.WebSearchEnabled;
            set { _config.WebSearchEnabled = value; MarkDirty(); ToolExecutionContext.UpdateConfig(_config); }
        }
        /// <summary>联网搜索后端 bing/zhipu/tavily。空值归一为 bing。改动即时同步运行时。</summary>
        public string WebSearchProvider
        {
            get => string.IsNullOrWhiteSpace(_config.WebSearchProvider) ? "auto" : _config.WebSearchProvider;
            set { _config.WebSearchProvider = string.IsNullOrWhiteSpace(value) ? "auto" : value; MarkDirty(); ToolExecutionContext.UpdateConfig(_config); }
        }
        /// <summary>联网搜索 API Key（仅智谱/Tavily 需要；Bing 免Key）。改动即时同步运行时。</summary>
        public string WebSearchApiKey
        {
            get => _config.WebSearchApiKey ?? "";
            set { _config.WebSearchApiKey = value ?? ""; MarkDirty(); ToolExecutionContext.UpdateConfig(_config); }
        }
        /// <summary>智谱搜索引擎 search_std/search_pro，其余后端忽略。改动即时同步运行时。</summary>
        public string WebSearchEngine
        {
            get => string.IsNullOrWhiteSpace(_config.WebSearchEngine) ? "search_std" : _config.WebSearchEngine;
            set { _config.WebSearchEngine = string.IsNullOrWhiteSpace(value) ? "search_std" : value; MarkDirty(); ToolExecutionContext.UpdateConfig(_config); }
        }
        /// <summary>web_fetch 抓取模式：auto=智能抓取（默认，v3 定稿——Jina Reader 优先失败转直连）/
        /// direct=仅本机直连（隐私模式，URL 仅发往目标主机）。归一以消费端 WebSearchClient.NormalizeFetchMode 为权威，VM 直传。改动即时同步运行时。</summary>
        public string WebFetchMode
        {
            get => _config.WebFetchMode;
            set { _config.WebFetchMode = value; MarkDirty(); ToolExecutionContext.UpdateConfig(_config); }
        }
        /// <summary>智能抓取（auto 模式）API Key，可选（免 Key 20 次/分/IP，填 Key 提限额）。改动即时同步运行时。</summary>
        public string WebFetchApiKey
        {
            get => _config.WebFetchApiKey ?? "";
            set { _config.WebFetchApiKey = value ?? ""; MarkDirty(); ToolExecutionContext.UpdateConfig(_config); }
        }
        public string ConfigPath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent", "config.json");
        public int MaxToolResultKB => _config.MaxToolResultSize / 1024;
        public int MaxReadRows => _config.MaxReadRows;
        public int ToolTimeout => _config.ToolExecutionTimeoutSeconds;
        /// <summary>单次对话允许的最大工具调用轮次（1-200）。改动经 MarkDirty 防抖自动落盘，下一轮对话生效。</summary>
        public int MaxToolIterations
        {
            get => _config.MaxToolIterations;
            set { _config.MaxToolIterations = Math.Max(1, Math.Min(200, value)); MarkDirty(); }
        }

        // ── 外观页：主题色 ──
        public string EmojiColor
        {
            get => _config.EmojiColor ?? "#8B5CF6";
            set { _config.EmojiColor = value; MarkDirty(); OnPropertyChanged(); }
        }

        // ── 外观页：配色预设 ──
        /// <summary>切换配色预设（显示模式）并触发重开（调用方处理 DialogResult.Retry）。</summary>
        public Action OnAppearanceChanged { get; set; }

        private int _selectedPreset = -1;
        public int SelectedPreset
        {
            get => _selectedPreset;
            set
            {
                _selectedPreset = value;
                OnPropertyChanged();
                if (value >= 0 && value < AppearancePresets.Length)
                {
                    AppearancePresets[value].ApplyTo(_config);
                    MarkDirty();
                    // 显示模式切换立即触发窗口重建（Retry），必须即时落盘，
                    // 否则新窗口 Load 会读到旧配色（同 SetLanguage 的理由）。
                    FlushPendingSave();
                    OnAppearanceChanged?.Invoke();
                }
            }
        }

        private void ComputeSelectedPreset()
        {
            for (int pi = 0; pi < AppearancePresets.Length; pi++)
            {
                if (AppearancePresets[pi].Matches(_config))
                {
                    _selectedPreset = pi;
                    OnPropertyChanged(nameof(SelectedPreset));
                    return;
                }
            }
            _selectedPreset = -1;
        }

        // ── 外观页：缩放/间距 ──
        public double UiScale
        {
            get => _config.UiScale;
            set { _config.UiScale = (float)Math.Round(value, 1); MarkDirty(); OnPropertyChanged(); }
        }
        public int CardGapPx
        {
            get => _config.CardGapPx;
            set { _config.CardGapPx = value; MarkDirty(); }
        }
        public int HeaderContentGapPx
        {
            get => _config.HeaderContentGapPx;
            set { _config.HeaderContentGapPx = value; MarkDirty(); }
        }
        public int CardTextGapPx
        {
            get => _config.CardTextGapPx;
            set { _config.CardTextGapPx = value; MarkDirty(); }
        }
        // 输入框圆角：独立于外观预设，不参与 ApplyTo/Matches。
        public int InputCardCornerRadius
        {
            get => _config.InputCardCornerRadius;
            set { _config.InputCardCornerRadius = value; MarkDirty(); }
        }

        // ── 模型 CRUD ──

        /// <summary>供应商视图（ZCode 供应商中心 2026-10-12 方案 P1）：左栏一行一供应商，
        /// 聚合口径在 ProviderAggregator（纯逻辑，NUnit 直测）。与 Models 同步刷新——
        /// P2 起模型页消费此表，旧 ModelRow 列表在过渡期保留（右栏暂留旧卡片，方案 R8）。</summary>
        public ObservableCollection<ProviderRow> Providers { get; } = new ObservableCollection<ProviderRow>();

        public void ReloadModels()
        {
            Models.Clear();
            foreach (var kv in _config.Models)
            {
                Models.Add(new ModelRow(kv.Value, kv.Key, kv.Key == _config.ActiveModelId, this));
            }
            ReloadProviders();
            ComputeSelectedPreset();
        }

        private void ReloadProviders()
        {
            Providers.Clear();
            foreach (var p in ProviderAggregator.Build(_config))
                Providers.Add(p);
        }

        /// <summary>按行标识重取供应商行（D3 规则 3：SaveAndReload 会整体换实例，
        /// UI 持有的行引用即刻陈旧，任何 Mutate 后必须按 Id 重解析）。</summary>
        public ProviderRow ResolveProvider(string rowId)
        {
            return ProviderAggregator.Build(_config).FirstOrDefault(p => string.Equals(p.Id, rowId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>进入供应商详情即合并（方案 D4）：同组多 Entry 一次性并入承载条目+删多余+
        /// ActiveModelId 重映射。返回合并后（或原样）的承载条目键。调用方随后须按行 Id 重解析行。</summary>
        public string MergeProviderEntries(ProviderRow row)
        {
            if (row == null || !row.NeedsMerge) return row?.CarrierKey;
            var carrierKey = ProviderAggregator.MergeGroup(_config, row);
            SaveAndReload();
            return carrierKey;
        }

        /// <summary>就地新建供应商草稿（2026-10-12 用户定稿：添加不弹窗）：Enabled=true
        /// （2026-12-14 用户定稿：新建即默认启用，填完 URL/Key/模型行即可直接用，无需再拨开关；
        /// 草稿尚无模型 ID，快切弹窗按空 ID 跳过，不会出现空行），Provider/URL
        /// 全空 → 聚合落在「自定义供应商/未命名供应商」行，命名后即时生效自动归位。
        /// 返回草稿条目键。</summary>
        public string CreateDraftProvider()
        {
            var draft = new ModelConfig
            {
                Name = "未命名供应商",
                ModelId = null,
                Enabled = true,
                Protocol = "openai-compatible"
            };
            var key = GenerateKey(draft);
            _config.Models[key] = draft;
            SaveAndReload();
            return key;
        }

        /// <summary>D3 即时生效写回原语（方案 P4）：clone-modify-replace——构造新 ModelConfig 整体替换
        /// 字典条目（在跑轮的 LLM 客户端持旧对象引用继续用旧值，新值下一轮生效），随即 SaveAndReload。
        /// 注意：SaveAndReload 会整体换 ModelRow 实例（规则 3），调用方写回后不得再用旧 Entry 引用。</summary>
        public void UpdateModelClone(string key, Action<ModelConfig> mutate)
        {
            if (string.IsNullOrEmpty(key) || mutate == null) return;
            if (!_config.Models.TryGetValue(key, out var existing)) return;
            var clone = new ModelConfig
            {
                Name = existing.Name,
                ModelId = existing.ModelId,
                BaseUrl = existing.BaseUrl,
                Provider = existing.Provider,
                Protocol = existing.Protocol,
                Engine = existing.Engine,
                ApiKey = existing.ApiKey,
                ContextWindow = existing.ContextWindow,
                MaxTokens = existing.MaxTokens,
                Temperature = existing.Temperature,
                Enabled = existing.Enabled,
                ModelIds = new List<string>(existing.ModelIds ?? new List<string>()),
                ContextWindows = new Dictionary<string, int>(existing.ContextWindows ?? new Dictionary<string, int>()),
                EffortLevels = new Dictionary<string, string>(existing.EffortLevels ?? new Dictionary<string, string>()),
            };
            clone.EffortLevel = existing.EffortLevel;   // 标量兜底档位（不序列化）
            mutate(clone);
            _config.Models[key] = clone;
            SaveAndReload();
        }

        /// <summary>Entry 级启停 + 激活模型被禁用时自动重选（ToggleModelEnabled L1012 同款语义的
        /// 即时生效版——禁用激活条不重选会是假开关，评审 P1-5）。clone-replace 写回。</summary>
        public void SetModelEnabledWithReselect(string key, bool enabled)
        {
            UpdateModelClone(key, m => m.Enabled = enabled);
            if (enabled) return;
            if (_config.ActiveModelId != key) return;
            var next = _config.Models.FirstOrDefault(kv => kv.Value.Enabled && kv.Key != key);
            _config.ActiveModelId = next.Key;   // 无可用模型时为 null
            SaveAndReload();
        }

        private void SaveAndReload()
        {
            // 模型增删改是低频操作，且需立即刷新模型列表，保留即时写盘。
            ConfigStore.Save(_config);
            ReloadModels();
        }

        public void AddModel(ModelConfig model)
        {
            var key = GenerateKey(model);
            _config.Models[key] = model;
            if (model.Enabled)
                _config.ActiveModelId = key;
            SaveAndReload();
        }

        public void UpdateModel(string key, ModelConfig model)
        {
            if (model.ApiKey == null && _config.Models.TryGetValue(key, out var existing))
                model.ApiKey = existing.ApiKey;
            _config.Models[key] = model;
            SaveAndReload();
        }

        public void DeleteModel(string key)
        {
            _config.Models.Remove(key);
            // 激活回退语义纯函数化（方案 P1）：原内联循环 = 首个 Enabled 条目，无则 null。
            _config.ActiveModelId = ProviderAggregator.PickActiveAfterRemoval(_config.Models, key, _config.ActiveModelId);
            SaveAndReload();
        }

        /// <summary>整行删除（内嵌详情「移除供应商」）：删承载键所属供应商行的全部条目。
        /// 聚合行承载键只是组内一条，只删它会换下一条继续顶着行——用户表现为"删不掉"。</summary>
        public void DeleteProviderOf(string carrierKey)
        {
            if (string.IsNullOrEmpty(carrierKey)) return;
            var keys = ProviderAggregator.KeysOfProviderRow(_config, carrierKey);
            var active = _config.ActiveModelId;
            foreach (var k in keys)
                _config.Models.Remove(k);
            if (!string.IsNullOrEmpty(active) && keys.Contains(active))
                _config.ActiveModelId = ProviderAggregator.PickActiveAfterRemoval(_config.Models, active, active);
            SaveAndReload();
        }

        public void ActivateModel(string key)
        {
            _config.ActiveModelId = key;
            SaveAndReload();
        }

        /// <summary>切换某模型的启用/禁用。若禁用的是当前激活模型，自动改选另一个已启用模型（没有则置空）。</summary>
        public void ToggleModelEnabled(ModelRow row)
        {
            row.Model.Enabled = !row.Model.Enabled;

            // 禁用了激活模型 → 必须重选，否则会用到已禁用的模型。
            if (!row.Model.Enabled && _config.ActiveModelId == row.Key)
            {
                var next = _config.Models.FirstOrDefault(kv => kv.Value.Enabled && kv.Key != row.Key);
                _config.ActiveModelId = next.Key; // 无可用模型时为 null
            }

            // 模型启用切换是低频操作且需立即刷新列表，保留即时写盘。
            ConfigStore.Save(_config);
            // 刷新整个模型列表（激活态药丸/按钮灰化都会变）。
            ReloadModels();
        }

        private string GenerateKey(ModelConfig model)
        {
            var firstId = model.ModelIds != null && model.ModelIds.Count > 0 ? model.ModelIds[0] : model.ModelId;
            var baseKey = (firstId ?? model.Name ?? "model").ToLowerInvariant()
                .Replace(" ", "-").Replace(".", "-").Replace("/", "-");
            var key = baseKey;
            int i = 1;
            while (_config.Models.ContainsKey(key))
                key = baseKey + "-" + i++;
            return key;
        }

        // ── INPC ──
        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>模型列表的一行。</summary>
    public class ModelRow : INotifyPropertyChanged
    {
        public ModelConfig Model { get; }
        public string Key { get; }
        public string Name => Model.ModelId ?? Model.Name ?? "?";
        public string Ids => Model.ModelIds != null && Model.ModelIds.Count > 0
            ? string.Join(", ", Model.ModelIds) : (Model.ModelId ?? "");
        public string Url => string.IsNullOrEmpty(Model.BaseUrl) ? "" : Model.BaseUrl;

        private readonly SettingsViewModel _vm;
        public SettingsViewModel VM => _vm;

        public ModelRow(ModelConfig m, string key, bool isActive, SettingsViewModel vm)
        {
            Model = m; Key = key; IsActive = isActive; _vm = vm;
        }

        private bool _isActive;
        public bool IsActive
        {
            get => _isActive;
            set { _isActive = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusText)); }
        }

        // 鐘舵€佽嵂涓瑰彧琛ㄨ揪鈥滃惎鐢/绂佺敤鈥濊繖涓€缁村害锛堜笌 Model.Enabled 瀵瑰簲锛夛紝涓庢縺娲绘寜閽氨鍒嗗伐銆?
        public string StatusText => Model.Enabled
            ? Lang.T("settings.enabled")
            : Lang.T("settings.disabled");

        // 鑻ヤ綆涓旀墽鐢?鈫? 榛戣壊鏂囧瓧锛涘惎鐢?鈫? 涓昏壊銆備緵杩欓绾㈣壊鐢ㄤ簬鈥滄縺娲烩€濇寜閽殑寮鸿皟銆?
        public bool StatusPositive => Model.Enabled;

        /// <summary>切换启用/禁用。转交 vm 处理激活模型被禁用时的重选逻辑。</summary>
        public void ToggleEnabled()
        {
            _vm.ToggleModelEnabled(this);
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusPositive));
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using WinAgent.Core.Agent;
using WinAgent.Core.Configuration;
using WinAgent.Core.Services;
using WinAgent.Services;


namespace WinAgent.UI
{
    /// <summary>
    /// WinForms 实现的聊天输入区。复刻原 WPF ChatInputBar 的视觉(圆角卡片、聚焦蓝色
    /// 边框+外发光、工具栏图标、浮层折叠/发送按钮)，但输入框用 WinForms TextBox —— 它
    /// 能在宿主界面里可靠持有键盘焦点(不像 WPF 经 ElementHost 会被宿主抢走)，
    /// 所以 Enter 发送稳定可用。
    ///
    /// 布局用绝对坐标(在 LayoutControls 里统一计算)，严格对齐 WPF ChatInputBar 规范：
    /// 卡片圆角 17、cardGrid Margin (12,7,12,0)、工具栏 31px、图标按钮 25x25、
    /// 发送键 22x22、lens 键 22x22。
    /// </summary>
    public sealed class ChatInputPanel : UserControl
    {
        // ── 颜色(与 WPF 版一致)。浅色为默认值；ApplyAppearance 按面板背景亮度
        // 切换明暗(暗色主题下输入区也变暗，与消息区视觉统一)。 ──
        private static readonly Color Accent = Color.FromArgb(0x00, 0x71, 0xE3);
        private static readonly Color StopColor = Color.FromArgb(0xE1, 0x3D, 0x3D);
        private static readonly Color LightPlaceholderClr = Color.FromArgb(0x8E, 0x8E, 0x93);
        private static readonly Color LightTextClr = Color.FromArgb(0x1D, 0x1D, 0x1F);
        private static readonly Color LightSeparatorClr = Color.FromArgb(0xF0, 0xF0, 0xF0);
        private static readonly Color LightIconGrey = Color.FromArgb(0x55, 0x55, 0x55);
        private static readonly Color LightHoverFill = Color.FromArgb(0xE8, 0xE8, 0xED);
        // 暗色主题配套色(与消息区暗色配色一致)。
        private static readonly Color DarkCardBg = Color.FromArgb(0x26, 0x26, 0x2E);
        private static readonly Color DarkTextClr = Color.FromArgb(0xE8, 0xE8, 0xEC);
        private static readonly Color DarkPlaceholderClr = Color.FromArgb(0x9A, 0x9A, 0xA3);
        private static readonly Color DarkSeparatorClr = Color.FromArgb(0x3A, 0x3A, 0x44);
        private static readonly Color DarkIconGrey = Color.FromArgb(0xC0, 0xC0, 0xC8);
        private static readonly Color DarkHoverFill = Color.FromArgb(0x3A, 0x3A, 0x44);

        // ── 主题色实例状态(浅色默认，ApplyAppearance 切换) ──
        private Color _cardBg = Color.White;
        /// <summary>本控件底色 = 宿主窗格底色（PanelBg）。本控件实心绘制：卡片圆角外的
        /// 四个小角与卡片边框外的一圈都画这个色，与四周窗格无缝（WPF 底层不再透出——
        /// 空域下 WPF 重绘会跳过宿主区域，切主题会留旧色）。</summary>
        private Color _paneBg = Color.White;
        private Color _textClr = LightTextClr;
        private Color _placeholderClr = LightPlaceholderClr;
        private Color _separatorClr = LightSeparatorClr;
        private Color _iconGrey = LightIconGrey;
        private Color _hoverFill = LightHoverFill;

        private const string PlaceholderText = "输入消息...";

        // ── 尺寸常量(对齐 ZCode composer：rounded-2xl=16 / p-3=12 / 编辑区 min-h-10=40) ──
        // 输入卡片圆角弧度。默认 16(ZCode rounded-2xl)，可由用户在设置中调整 → ApplyCornerRadius 覆盖。
        private int _cardCornerRadius = 16;
        // 卡片左右零内缩（2026-10-04 用户定稿：框线外不留额外区域）。曾有 20 内缩用于与
        // 消息列对齐，但 Region 在 WindowsFormsHost 空域下裁不住：权限模态期间框线外条带
        // 以亮色压在遮罩上（像渲染残留）。内缩归零后卡片即控件全宽，条带不复存在，
        // 权限弹窗的等宽对齐也只以框线为唯一基准。
        private const int CardMarginH = 0;
        private const int CardTop = 0;           // 卡片顶部
        private const int CardBottom = 0;        // 卡片底部外边距（留白在 WPF 层 Margin）
        private const int ContentPadH = 12;      // cardGrid 左右内边距 (ZCode p-3)
        private const int ContentPadTop = 12;    // cardGrid 顶部内边距 (ZCode p-3)
        private const int ToolbarHeight = 38;
        private const int SepGapTop = 10;        // 分隔线距文本框上方 (ZCode gap-3=12 量级)
        private const int IconBtnSize = 29;
        private const int IconSize = 16;
        private const int SendBtnSize = 28;
        private const int LensBtnSize = 26;
        private const int FloatRightPad = 12;    // 浮层距右框线
        private const int InputMinHeight = 40;   // 编辑区最小高 (ZCode min-h-10)
        private const int CardBottomInnerPad = 6;

        internal static int FloatingButtonSize => SendBtnSize;
        internal static int CollapseButtonSize => IconBtnSize;

        // ── 控件 ──
        private readonly BorderedRoundedPanel _inputCard;
        private readonly AutoHeightTextBox _inputBox;
        private readonly Panel _sep;
        private readonly Panel _toolbar;
        private readonly IconButton _modelBtn;
        private readonly IconButton _permBtn;
        private readonly IconButton _plusBtn;
        private readonly IconButton _sidebarBtn;
        private readonly Panel _attachRow;
        private readonly TriangleCollapseButton _lensRing;
        private readonly SendButton _sendButton;

        // ── 状态 ──
        private bool _isRunning;
        private bool _hasPlaceholder = true;
        private bool _isExpanded = true;
        private bool _isDarkTheme;                        // ApplyAppearance 同步：模式强调色按明暗取变体
        private string _permMode = "workspace-write";     // 当前权限模式(SetPermissionModeVisual 缓存，主题切换后重套色)
        private bool _sidebarMenuWanted;                  // 宿主意图：左栏已收起→显示左栏入口（实际可见还要过窄窗保护）
        private int _layoutHeight;   // LayoutControls 算出的应有高度（物理px，见 GetReservedBottomSpace）

        // ── 附件与补全（2026-10-05，ZCode 式 composer：+ 引用 / @ 文件补全 / / 技能）──
        /// <summary>当前附件（芯片）。发送时随 SendSubmitted 提交并清空。</summary>
        private readonly List<ComposerAttachment> _attachments = new List<ComposerAttachment>();
        /// <summary>@ / / 补全与 + 菜单共用的列表弹窗；同一时刻只有一种用途（_completionMode）。</summary>
        private CompletionListPopup _completionPopup;
        private enum CompletionMode { None, MentionFile, MentionSlash, PlusMenu, SkillPicker }
        private CompletionMode _completionMode;
        /// <summary>@/斜杠补全 token 的起始字符索引（'@' 或 '/' 所在位）；-1 = 无活动补全。</summary>
        private int _mentionStart = -1;
        /// <summary>当前项目目录（@ 补全的索引根与文件对话框初目录）；宿主经 SetHostContext 注入。</summary>
        private string _projectDir;
        /// <summary>弹窗宿主（主窗句柄包装），弹 WinForms 顶层弹窗用；宿主注入。</summary>
        private Func<System.Windows.Forms.IWin32Window> _popupOwner;
        /// <summary>项目文件索引（TTL 缓存）；随 SetHostContext 换项目时重建。</summary>
        private ProjectFileIndex _fileIndex;
        /// <summary>+ 菜单被外点关闭的时刻：随后的按钮 Click 属同轮点击，抑制重开（与模型菜单同款）。</summary>
        private DateTime _plusMenuOutsideClosedAt = DateTime.MinValue;

        // ── 图标 path(来自 WPF ChatInputBar) ──
        private const string PathNewChat = "M3 8h10 M8 3v10";
        private const string PathHistory = "M12 4a8 8 0 1 1 0 16a8 8 0 1 1 0-16z M12 12V7 M12 12l3.5 2";
        private const string PathSparkle = "M 12 3 L 13.6 10.4 L 21 12 L 13.6 13.6 L 12 21 L 10.4 13.6 L 3 12 L 10.4 10.4 Z";
        // 锁形(隐私级别)：锁体矩形(圆角) + 锁环。与 PathVbe 的盾牌明确区分，避免两个图标撞脸。
        // 来自 Lucide "lock"（描边风格，与同组图标一致）。
        private const string PathPrivacy = "M5 11h14a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2z M8 11V7a4 4 0 0 1 8 0v4";
        // 盾形+勾(权限模式，2026-10-02 dsh 同款：composer 旁常驻权限药丸)：Lucide "shield-check"。
        // 纯 shield 空描边太素；加勾表达"已授权"语义，与锁形隐私图标也区分得更明确。
        private const string PathShield = "M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z M9 12l2 2 4-4";
        // 「+」引用入口（ZCode composer：权限药丸左侧，点开 引用文件/技能 菜单）：Lucide "plus"。
        private const string PathPlus = "M12 5v14 M5 12h14";

        // ── 事件(对齐 WPF 版) ──
        /// <summary>发送（携带附件，2026-10-05）：text 为输入文本（可为空——纯附件发送），
        /// attachments 为 + 菜单/技能选择器附着的芯片（@ 内联引用不在其中，由宿主解析文本）。
        /// 取代旧 SendRequested（唯一订阅方 MainWindow 已切换）。</summary>
        public event Action<string, IReadOnlyList<ComposerAttachment>> SendSubmitted;
        public event Action StopRequested;
        public event Action<bool> ExpandedChanged;
        public event Action NewChatRequested;
        public event Action HistoryRequested;
        public event Action ModelMenuRequested;
        public event Action PrivacyMenuRequested;
        /// <summary>权限模式药丸点击（2026-10-02，dsh 同款：composer 工具栏常驻权限入口）。</summary>
        public event Action PermissionMenuRequested;
        /// <summary>左栏入口点击（2026-11-05：左栏收起时，在 composer 工具栏打开工作区/会话浮层）。</summary>
        public event Action SidebarMenuRequested;
        public event Action ReservedBottomSpaceChanged;

        public ChatInputPanel()
        {
            // BackColor 用实心色(不用 Transparent)：折叠 Visible 切换时 Transparent 会 fallback
            // 成黑色，产生黑色矩形闪烁。取宿主窗格底色（ApplyAppearance 里按 PanelBg 同步），
            // 这样卡片圆角外的四角与边框外那圈 1px 底色和四周窗格同色，边框不会被衬成粗细不一。
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = _paneBg;

            // 圆角弧度从用户配置读取(默认 17)。后续在 ChatPane.ReloadAppearance 里会再次同步。
            try { _cardCornerRadius = Math.Max(0, WinAgent.Configuration.ConfigStore.Load().InputCardCornerRadius); }
            catch { /* 读取失败保持默认值 */ }

            // ── 输入卡片(自绘圆角+聚焦动画) ──
            _inputCard = new BorderedRoundedPanel(_cardBg, Color.FromArgb(0xE5, 0xE5, 0xE5), _cardCornerRadius);

            // ── 文本框 ──
            _inputBox = new AutoHeightTextBox
            {
                Multiline = true,
                BorderStyle = BorderStyle.None,
                // WPF FontSize 13.5px ≈ WinForms 10.1pt (13.5/1.333)。用 10F。
                Font = new Font("Microsoft YaHei", 10F),
                ForeColor = _placeholderClr,
                BackColor = _cardBg,
                Text = PlaceholderText,
                ScrollBars = ScrollBars.None,
            };
            SetDoubleBuffered(_inputBox);
            _inputBox.GotFocus += (s, e) => { ClearPlaceholder(); _inputCard.SetFocusState(true); };
            _inputBox.LostFocus += (s, e) => { SetPlaceholder(); _inputCard.SetFocusState(false); };
            _inputBox.KeyDown += InputBox_KeyDown;
            _inputBox.TextChanged += (s, e) => { AdjustInputHeight(); UpdateMentionCompletion(); };
            BuildInputContextMenu();

            // 诊断用：WINAGENT_DEBUG_INPUT=1 时记录输入框的焦点/按键/文本事件，
            // 用于排查 WPS 下键盘输入被宿主路由的问题（外部探针无法看到 WinForms 内部）。
            if (string.Equals(Environment.GetEnvironmentVariable("WINAGENT_DEBUG_INPUT"), "1", StringComparison.OrdinalIgnoreCase))
            {
                var debugInput = new Action<string>(msg => WinAgent.Core.Services.AppLogger.Info("[InputDebug] " + msg));
                _inputBox.GotFocus += (s, e) => debugInput("GotFocus");
                _inputBox.LostFocus += (s, e) => debugInput("LostFocus");
                _inputBox.KeyDown += (s, e) => debugInput("KeyDown code=" + e.KeyCode + " data=" + e.KeyData);
                _inputBox.KeyPress += (s, e) => debugInput("KeyPress char='" + e.KeyChar + "'");
                _inputBox.TextChanged += (s, e) => debugInput("TextChanged text='" + _inputBox.Text + "'");
                debugInput("logger attached");
            }

            // ── 附件芯片行（ZCode composer：引用文件/技能以芯片列在输入框上方）──
            _attachRow = new Panel { BackColor = _cardBg, Height = 0 };
            SetDoubleBuffered(_attachRow);

            // ── 分隔线 ──
            _sep = new Panel
            {
                Height = 1,
                BackColor = _separatorClr,
            };

            // ── 工具栏 ──
            _toolbar = new Panel { Height = ToolbarHeight, BackColor = _cardBg };
            SetDoubleBuffered(_toolbar);

            _modelBtn = CreateIconButton(PathSparkle, "切换模型", 1.1);
            _modelBtn.Click += (s, e) => ModelMenuRequested?.Invoke();

            // 权限模式药丸（盾牌图标+模式名，dsh composer 同位）：点击由宿主弹四选一菜单；
            // 图标 1.3 倍（用户反馈要比模型药丸的更醒目）。
            // StrokeWidth 2.0：经 WpfIconRenderer 内容等比缩放后 ≈1.8px，对齐 Lucide 官方
            // stroke=2 的观感（原 1.4 下采样后仅 ~1.2px，细线发虚是"不精致"的主因）。
            // ShowChevron：文字尾部自绘下拉小三角，暗示可点开菜单。
            _permBtn = CreateIconButton(PathShield, "权限模式（点击切换）", 1.3);
            _permBtn.StrokeWidth = 2.0;
            _permBtn.ShowChevron = true;
            _permBtn.Click += (s, e) => PermissionMenuRequested?.Invoke();

            // 「+」引用入口（ZCode composer 同位，权限药丸左侧）：点开 引用文件/技能 菜单。
            // IconScale 1.0（2026-10-05 用户反馈 1.25 太大；与模型/权限图标同基准 16px）。
            _plusBtn = CreateIconButton(PathPlus, "引用文件 / 技能", 1.0);
            _plusBtn.StrokeWidth = 2.0;
            _plusBtn.Click += (s, e) => OnPlusClicked();

            // 左栏入口（2026-11-05 用户裁定）：左栏收起时替代左栏的「工作区/会话」浮层开关。
            // 常驻工具栏但默认隐藏（Visibility 由宿主按左栏开合同步）；选中感用 Business 强调色。
            // 图标＝时钟（PathHistory）：入口本质是「最近会话」，与标题栏讲布局的分栏键区分。
            _sidebarBtn = CreateIconButton(PathHistory, "工作区与会话（左栏已收起）", 1.0);
            _sidebarBtn.StrokeWidth = 2.0;
            _sidebarBtn.Click += (s, e) => SidebarMenuRequested?.Invoke();
            _sidebarBtn.Visible = false;   // 默认左栏是开着的，入口不出现（宿主按布局同步）

            _lensRing = new TriangleCollapseButton();
            _lensRing.Click += (s, e) => { };   // WinAgent：输入面板常驻，折叠功能禁用（WinAgent 靠外部按钮恢复展开，此处未移植）

            foreach (var b in new Control[] { _modelBtn, _permBtn, _plusBtn, _sidebarBtn })
                _toolbar.Controls.Add(b);

            _inputCard.Controls.Add(_attachRow);
            _inputCard.Controls.Add(_inputBox);
            _inputCard.Controls.Add(_sep);
            _inputCard.Controls.Add(_toolbar);

            // ── 浮层按钮(叠加在卡片右侧，直接加到本控件顶层) ──
            _sendButton = new SendButton();
            _sendButton.Click += (s, e) => OnSendOrStop();

            Controls.Add(_inputCard);
            Controls.Add(_lensRing);
            Controls.Add(_sendButton);
            _lensRing.Visible = false;   // WinAgent：折叠已禁用，按钮隐藏
            _lensRing.BringToFront();
            _sendButton.BringToFront();

            Resize += (s, e) => LayoutControls();
            Load += (s, e) => { LayoutControls(); ReservedBottomSpaceChanged?.Invoke(); };

            UpdateSendButtonState();
        }

        private static void SetDoubleBuffered(Control c)
            => typeof(Control).GetProperty("DoubleBuffered",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?.SetValue(c, true, null);

        private IconButton CreateIconButton(string pathData, string tooltip, double iconScale = 1.0)
            => new IconButton(pathData) { Size = new Size(IconBtnSize, IconBtnSize), TooltipText = tooltip, IconScale = iconScale };

        /// <summary>运行时更新输入卡片圆角弧度(px)。重裁卡片 Region 并重排布局。</summary>
        public void ApplyCornerRadius(int radius)
        {
            int r = Math.Max(0, radius);
            if (r == _cardCornerRadius) return;
            _cardCornerRadius = r;
            _inputCard.UpdateRadius(r);
            LayoutControls();   // 重算卡片尺寸/内部三段布局(高度随弧度微调)
        }

        /// <summary>
        /// 按面板背景亮度切换明暗主题色：暗色下卡片/输入框/工具栏变深色底、
        /// 文字/占位符/图标/分隔线/折叠按钮换亮色，与消息区暗色配色统一。
        /// ChatPane.ReloadAppearance 在配置加载/方案切换后调用。
        /// </summary>
        public void ApplyAppearance(AgentConfig config)
        {
            bool dark = ThemeUtils.IsDarkHex(config?.PanelBg, Color.White);
            _paneBg = ThemeUtils.ParseHex(config?.PanelBg, Color.White);
            BackColor = _paneBg;
            _cardBg = dark ? DarkCardBg : Color.White;
            _textClr = dark ? DarkTextClr : LightTextClr;
            _placeholderClr = dark ? DarkPlaceholderClr : LightPlaceholderClr;
            _separatorClr = dark ? DarkSeparatorClr : LightSeparatorClr;
            _iconGrey = dark ? DarkIconGrey : LightIconGrey;
            _hoverFill = dark ? DarkHoverFill : LightHoverFill;

            _inputCard.UpdateAppearance(_cardBg, Color.FromArgb(0xE5, 0xE5, 0xE5));
            _inputBox.BackColor = _cardBg;
            _inputBox.ForeColor = _hasPlaceholder ? _placeholderClr : _textClr;
            _sep.BackColor = _separatorClr;
            _toolbar.BackColor = _cardBg;

            _isDarkTheme = dark;   // 模式强调色(ApplyPermModeColor)按明暗取变体
            // 2026-10-02 修正：权限药丸此前漏在此循环里——暗色下图标仍深灰、四角露白块。
            foreach (var b in new Control[] { _modelBtn, _permBtn, _plusBtn, _sidebarBtn })
            {
                ((IconButton)b).SetThemeColors(_iconGrey, _hoverFill);
                b.BackColor = _cardBg; // 自绘圆角外的四角透卡片底色(默认浅灰角在暗色下突兀)
            }
            // 左栏入口常驻 Business 强调色（与左栏选中态同语言，提示这是替代入口）。
            _sidebarBtn.OverrideColor = dark
                ? Color.FromArgb(0x67, 0x9E, 0xFE)
                : Color.FromArgb(0x41, 0x76, 0xE6);
            _attachRow.BackColor = _cardBg;
            foreach (AttachChip chip in _attachRow.Controls) chip.ApplyTheme(_cardBg, _textClr, _iconGrey, _separatorClr, _isDarkTheme);
            ApplyPermModeColor();   // 主题切换后重套当前模式强调色(暗色下取更亮变体)
            _lensRing.SetThemeColors(_iconGrey, _hoverFill);
            // 发送/停止按钮：BackColor 跟随卡片底色，自绘圆角外的四角不露浅色。
            _sendButton.BackColor = _cardBg;

            Invalidate();
        }

        /// <summary>统一布局：卡片位置/大小、内部三段(文本框/分隔/工具栏)、工具栏图标横排、浮层按钮。</summary>
        private void LayoutControls()
        {
            if (Width <= 0) return;
            int w = Width;

            // 折叠态：ChatInputPanel 高度为 0(已在 SetExpanded 设置)，不画卡片，释放空间。
            // 展开按钮由 ChatPane 的独立浮层负责。
            if (!_isExpanded)
            {
                // 折叠态：由 SetExpanded 设 Visible=false 释放空间，这里不重算布局。
                ReservedBottomSpaceChanged?.Invoke();
                return;
            }

            // 卡片位置与尺寸：有边距的浮动布局(对齐 WPF 版)。
            int cardLeft = CardMarginH;
            int cardWidth = w - CardMarginH * 2;
            int cardTop = CardTop;

            // 卡片内部布局(绝对坐标，相对 _inputCard)
            int innerLeft = ContentPadH;
            int innerWidth = cardWidth - ContentPadH * 2;

            // 浮层按钮水平锚点(发送按钮与折叠按钮共用的右锚定基准)。先算因发送按钮
            // 叠加在卡片右侧。
            int floatX = w - CardMarginH - FloatRightPad - SendBtnSize;
            int lensX = floatX + (SendBtnSize - LensBtnSize) / 2;

            // 宽度必须先于高度计算就位：PreferredHeight 依赖 ClientSize.Width 做换行判断，
            // 若读到上一次布局遗留的旧宽度(面板变窄/首次显示宽度尚未稳定)，换行会偏少
            // → 算出的高度不足 → EM_SETRECT 格式化矩形装不下实际行数 → 多行 Edit 自动
            // 滚动把光标行(第二行)带入视口、第一行被顶出可视区而"消失"。设 Width 会同步
            // 触发 OnResize → ApplyFormatRect，格式化矩形宽度立即与新宽度对齐。
            // 附件芯片行（2026-10-05）：有附件时列在输入框上方，占据 chipsH 高度。
            int chipsH = LayoutChips(innerLeft, innerWidth);
            int inputTop = ContentPadTop + chipsH;
            _inputBox.Location = new Point(innerLeft, inputTop);
            // 输入框正文左右对称各留 ContentPadH（2026-11-05 用户裁定）：折叠三角在
            // WinAgent 已禁用并隐藏（见构造函数 Visible=false），原避让它的 33px 右侧
            // 槽位回收——窄中栏下正文区不再被无意义压缩。
            _inputBox.Width = innerWidth;

            // 文本框高度由内容决定。占位符状态下直接取单行最小高度——占位符只是灰色提示，
            // 不该撑高输入框；且占位符期 ClientSize.Width 可能尚未稳定，度量会假换行算高。
            int inputH = _hasPlaceholder ? InputMinHeight : Math.Max(InputMinHeight, _inputBox.PreferredHeight);
            // 卡片内容区：芯片行(chipsH) + 文本框(inputH) + 分隔线间距(SepGapTop+1) + 工具栏(ToolbarHeight) + 上下内边距
            int cardHeight = ContentPadTop + chipsH + inputH + SepGapTop + 1 + ToolbarHeight + CardBottomInnerPad;

            _inputCard.Visible = true;
            _inputCard.Location = new Point(cardLeft, cardTop);
            _inputCard.Size = new Size(cardWidth, cardHeight);

            _inputBox.Height = inputH;

            // 分隔线(左右缩进，避免矩形盖住卡片左右边框)
            _sep.Location = new Point(innerLeft, inputTop + inputH + SepGapTop);
            _sep.Width = innerWidth;

            // 工具栏
            int toolbarY = inputTop + inputH + SepGapTop + 1;
            // 工具栏左右缩进 ContentPadH，避免矩形白色背景盖住卡片左右边框线。
            _toolbar.Location = new Point(innerLeft, toolbarY);
            _toolbar.Width = innerWidth;

            // 发送按钮位置(相对本控件，叠加在卡片右侧)
            // send button: 直接对齐到工具栏垂直中线
            int sendY = cardTop + toolbarY + (int)Math.Round((ToolbarHeight - SendBtnSize) / 2.0, MidpointRounding.AwayFromZero) + 1;
            _sendButton.Location = new Point(floatX, sendY);

            // 折叠按钮：在发送按钮正上方，彼此水平居中对齐；在输入框区域中垂直居中（微调+2）
            int lensY = inputTop + (inputH - LensBtnSize) / 2 + 2;
            _lensRing.Location = new Point(lensX, lensY);

            // 工具栏按钮：左组(新建/历史/隐私)已剥除，仅模型药丸右置、紧贴发送按钮左侧。
            // 药丸宽度随文字(模型名)自适应，按实际 Width 排版而非固定 IconBtnSize。
            int BtnY(Control b) => (int)Math.Round((_toolbar.Height - b.Height) / 2.0, MidpointRounding.AwayFromZero) + 2;
            // 模型药丸右缘 = 发送按钮左缘 - 间距。发送按钮是面板级浮层(坐标相对本控件)，
            // 换算回工具栏内坐标需扣除工具栏在本控件中的左偏移(cardLeft+innerLeft)。
            const int ModelSendGap = 8;
            int modelRight = floatX - (cardLeft + innerLeft) - ModelSendGap;
            _modelBtn.Location = new Point(modelRight - _modelBtn.Width, BtnY(_modelBtn));
            // 「+」引用入口：工具栏最左侧（ZCode composer 同位）；左栏入口、权限药丸依次让位。
            _sidebarBtn.Visible = _sidebarMenuWanted && innerWidth >= 360;   // 窄窗放不下左簇时隐藏，避免压到模型药丸
            _plusBtn.Location = new Point(2, BtnY(_plusBtn));
            int leftX = _plusBtn.Right + 6;
            if (_sidebarBtn.Visible)
            {
                _sidebarBtn.Location = new Point(leftX, BtnY(_sidebarBtn));   // 权限胶囊之前
                leftX = _sidebarBtn.Right + 6;
            }
            _permBtn.Location = new Point(leftX, BtnY(_permBtn));

            // 本控件高度
            _layoutHeight = cardTop + cardHeight + CardBottom;
            Height = _layoutHeight;

            // 不再对本控件做圆角 Region 裁剪：四个圆角外的小角由本控件实心画 BackColor(_paneBg)
            // ——与四周窗格同色无缝。原先裁掉透出 WPF 窗口底色（旧版时代 BackColor 无法
            // 对齐窗格的对策），但 WPF 重绘会跳过 WinForms 宿主下方的空域，切主题后四个角
            // 留着旧底色不换肤（2026-10-11 像素取证：暗黑切明亮后四角仍 #171717）。
            // 本控件矩形=卡片矩形(CardMarginH/CardTop/CardBottom 均 0)，实心绘制不产生
            // 额外可见面；卡片自身的圆角形状由 BorderedRoundedPanel 的 Region/自绘负责。
            ReservedBottomSpaceChanged?.Invoke();
        }

        // ── 占位符 ──
        private void SetPlaceholder()
        {
            if (string.IsNullOrEmpty(_inputBox.Text))
            {
                _inputBox.Text = PlaceholderText;
                _inputBox.ForeColor = _placeholderClr;
                _hasPlaceholder = true;
                _inputBox.ParentHasPlaceholder = true;
            }
        }
        private void ClearPlaceholder()
        {
            if (_hasPlaceholder)
            {
                _inputBox.Text = "";
                _inputBox.ForeColor = _textClr;
                _hasPlaceholder = false;
                _inputBox.ParentHasPlaceholder = false;
            }
        }

        // ── Enter 逻辑(Enter 发送、Shift+Enter 换行、运行中忽略、Ctrl/Alt 放行) ──
        // 补全弹窗打开时：↑/↓ 移动选中、Enter/Tab 提交、Esc 关闭——先于发送语义处理。
        private void InputBox_KeyDown(object sender, KeyEventArgs e)
        {
            // 粘贴图片（2026-10-05 多模态）：剪贴板有图无文时 Ctrl+V 附着为图片芯片（截图工作流：
            // Win+Shift+S / 工具截图 → 直接 Ctrl+V）；有文本的剪贴板走默认文本粘贴不打扰。
            if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.V
                && Clipboard.ContainsImage() && !Clipboard.ContainsText())
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                PasteImageFromClipboard();
                return;
            }

            if (_completionPopup != null && _completionPopup.Visible)
            {
                if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
                {
                    _completionPopup.MoveSelection(e.KeyCode == Keys.Up ? -1 : 1);
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    return;
                }
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Return || e.KeyCode == Keys.Tab)
                {
                    if (!e.Shift && !e.Control && !e.Alt)
                    {
                        _completionPopup.ChooseSelected();
                        e.SuppressKeyPress = true;
                        e.Handled = true;
                        return;
                    }
                }
                if (e.KeyCode == Keys.Escape)
                {
                    CloseCompletion();
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    return;
                }
            }

            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Return)
            {
                if (e.Control || e.Alt) return;
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (e.Shift) { InsertLineBreak(); return; }
                if (_isRunning) return;
                OnSendOrStop();
            }
        }

        private void InsertLineBreak()
        {
            ClearPlaceholder();
            int sel = _inputBox.SelectionStart;
            _inputBox.SelectedText = Environment.NewLine;
            _inputBox.SelectionStart = sel + Environment.NewLine.Length;
            _inputBox.SelectionLength = 0;
        }

        /// <summary>剪贴板图片 → PNG 存 %AppData%\WinAgent\attachments → 附着为图片芯片。
        /// 存文件而非只存内存：跨轮重发（ToChatMessageForLlm 从磁盘还原）与会话回放都指向稳定路径。</summary>
        private void PasteImageFromClipboard()
        {
            try
            {
                var img = Clipboard.GetImage();
                if (img == null) return;
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "WinAgent", "attachments");
                Directory.CreateDirectory(dir);
                string name = "img_" + DateTime.Now.ToString("yyyyMMdd_HHmmssfff") + ".png";
                string path = Path.Combine(dir, name);
                img.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                AddAttachment(ComposerAttachment.Image(path, name));
            }
            catch (Exception ex)
            {
                AppLogger.Warn("[Composer] 粘贴图片失败: " + ex.Message);
            }
        }

        // ── 输入框右键菜单（2026-10-05）：系统 Edit 默认菜单只认文本（图片剪贴板时"粘贴"灰死），
        //    自建菜单让"粘贴"同时覆盖 文本粘贴 与 图片附着，并保留撤销/复制/剪切/全选标准项 ──
        private ContextMenuStrip _inputMenu;
        private ToolStripMenuItem _menuPaste;

        private void BuildInputContextMenu()
        {
            _inputMenu = new ContextMenuStrip();
            var undo = new ToolStripMenuItem("撤销(&U)", null, (s, e) => { try { _inputBox.Undo(); } catch { } });
            _inputMenu.Items.Add(undo);
            _inputMenu.Items.Add(new ToolStripSeparator());
            var cut = new ToolStripMenuItem("剪切(&T)", null, (s, e) => { try { _inputBox.Cut(); } catch { } });
            var copy = new ToolStripMenuItem("复制(&C)", null, (s, e) => { try { _inputBox.Copy(); } catch { } });
            _menuPaste = new ToolStripMenuItem("粘贴(&P)", null, (s, e) => PasteFromContextMenu());
            var del = new ToolStripMenuItem("删除(&D)", null, (s, e) =>
            {
                try { if (_inputBox.SelectionLength > 0) _inputBox.SelectedText = ""; } catch { }
            });
            _inputMenu.Items.AddRange(new ToolStripItem[] { cut, copy, _menuPaste, del });
            _inputMenu.Items.Add(new ToolStripSeparator());
            _inputMenu.Items.Add(new ToolStripMenuItem("全选(&A)", null, (s, e) => { ClearPlaceholder(); _inputBox.SelectAll(); }));

            // Opening 时按当前状态启停项（菜单对象复用，不重建）。
            _inputMenu.Opening += (s, e) =>
            {
                bool hasText = _inputBox.SelectionLength > 0;
                undo.Enabled = _inputBox.CanUndo;
                cut.Enabled = hasText;
                copy.Enabled = hasText;
                del.Enabled = hasText;
                bool imgOnly = false, hasClipText = false;
                try
                {
                    imgOnly = Clipboard.ContainsImage() && !Clipboard.ContainsText();
                    hasClipText = Clipboard.ContainsText();
                }
                catch { /* 剪贴板被占用：只按无内容处理 */ }
                _menuPaste.Enabled = imgOnly || hasClipText;
                // 图片剪贴板时菜单项明示行为（文本粘贴 vs 附着图片）。
                _menuPaste.Text = imgOnly ? "粘贴图片(&P)" : "粘贴(&P)";
            };
            _inputBox.ContextMenuStrip = _inputMenu;
        }

        /// <summary>右键菜单"粘贴"：图片剪贴板（无文本）→ 附着图片芯片；文本剪贴板 → 原位文本粘贴。
        /// 与 Ctrl+V 同一套判定（有文本的剪贴板优先按文本粘贴，不打扰复制代码的工作流）。</summary>
        private void PasteFromContextMenu()
        {
            try
            {
                if (Clipboard.ContainsImage() && !Clipboard.ContainsText())
                {
                    PasteImageFromClipboard();
                    return;
                }
                if (Clipboard.ContainsText())
                {
                    ClearPlaceholder();
                    _inputBox.Paste();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("[Composer] 右键粘贴失败: " + ex.Message);
            }
        }

        private void OnSendOrStop()
        {
            if (_isRunning) { StopRequested?.Invoke(); return; }
            CloseCompletion();
            ClearPlaceholder();
            var text = _inputBox.Text?.Trim() ?? string.Empty;
            IReadOnlyList<ComposerAttachment> attachments =
                _attachments.Count > 0 ? _attachments.ToList() : Array.Empty<ComposerAttachment>();
            // 纯附件可发送（ZCode：只拖文件不发字也成一轮）；文本与附件全空才拦。
            if (text.Length == 0 && attachments.Count == 0) return;
            _inputBox.Clear();
            if (_attachments.Count > 0)
            {
                _attachments.Clear();
                foreach (var c in _attachRow.Controls.Cast<AttachChip>().ToList()) c.Dispose();
                LayoutControls();
            }
            SendSubmitted?.Invoke(text, attachments);
        }

        private void AdjustInputHeight()
        {
            if (_hasPlaceholder) return;
            LayoutControls();
        }

        // ── 折叠/展开（WinAgent：面板常驻，折叠请求一律忽略）──
        // WinAgent 里折叠后由 ChatPane 的独立展开按钮恢复；WinAgent 未移植该按钮，
        // 一旦折叠输入面板就再也回不来——直接禁用折叠，面板在会话中/运行中永远可见。
        public bool IsExpanded => _isExpanded;
        private void ToggleExpanded() { }
        public void SetExpanded(bool expanded)
        {
            if (!expanded) return;   // 折叠请求忽略
            if (_isExpanded == expanded) return;
            _isExpanded = expanded;
            _lensRing.IsExpanded = expanded;
            if (expanded)
            {
                Visible = true; // 恢复可见(折叠时设了 Visible=false)
                _inputCard.Visible = true;
                _sendButton.Visible = true;
                LayoutControls(); // 恢复正常高度
                ExpandedChanged?.Invoke(expanded);
            }
            else
            {
                // 先触发事件(此时 lens ring 还在原位，ChatPane 能取到正确屏幕坐标定位独立按钮)，
                // 再隐藏释放空间。用 Visible=false 代替 Height=0，避免高度收缩过程的中间帧
                // (Region 变化/背景填充)产生黑色块闪烁。Dock=Bottom 控件 Visible=false 时
                // Fill(消息列表)自动占满释放的空间。
                ExpandedChanged?.Invoke(expanded);
                _inputCard.Visible = false;
                _sendButton.Visible = false;
                Visible = false;
            }
            ReservedBottomSpaceChanged?.Invoke();
            if (expanded) FocusInput();
        }

        // ── 对外接口 ──
        public void FocusInput() { if (_inputBox.Visible) _inputBox.Focus(); }
        public void SetPlaceholder(string text) { if (_hasPlaceholder) _inputBox.Text = text; }

        /// <summary>权限药丸显示的模式名（如"写入·审批"）；置空恢复纯图标。</summary>
        public void SetPermissionLabel(string label)
        {
            _permBtn.SetLabel(label);
            LayoutControls();   // 药丸宽度随文字变→左栏入口的锚点要跟着重排
        }

        /// <summary>左栏入口显隐（2026-11-05）：宿主在左栏开合时同步；仅当左栏收起才显示。</summary>
        public void SetSidebarMenuVisible(bool visible)
        {
            if (_sidebarMenuWanted == visible) return;
            _sidebarMenuWanted = visible;
            LayoutControls();
        }

        /// <summary>左栏入口当前是否真的可见（窄窗保护会把它藏掉，宿主自检用）。</summary>
        public bool IsSidebarMenuVisible => _sidebarBtn.Visible;

        /// <summary>自检用：工具栏 DrawToBitmap 落盘（图标/药丸/左栏键排位目检）。</summary>
        internal bool GuiTestSaveToolbarPng(string file)
        {
            try
            {
                if (_toolbar.Width <= 0 || _toolbar.Height <= 0) return false;
                using (var bmp = new Bitmap(_toolbar.Width, _toolbar.Height))
                {
                    _toolbar.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>自检用：整块输入面板 DrawToBitmap 落盘（正文行左右留白/卡片内边距目检）。</summary>
        internal bool GuiTestSavePanelPng(string file)
        {
            try
            {
                if (Width <= 0 || Height <= 0) return false;
                using (var bmp = new Bitmap(Width, Height))
                {
                    DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>自检用：正文行左右内边距读数（相对卡片，设备像素）——折叠钮槽位回收的
        /// 防回归口径（2026-11-05 用户裁定后左右应基本相等≈ContentPadH×DPI）。</summary>
        internal string GuiTestInputInsets()
        {
            try
            {
                return "left=" + (_inputBox.Left - _inputCard.Left)
                    + " right=" + (_inputCard.Right - _inputBox.Right)
                    + " cardW=" + _inputCard.Width + " boxW=" + _inputBox.Width;
            }
            catch { return "(null)"; }
        }

        /// <summary>权限模式 → 药丸强调色（2026-10-08 对齐 ZCode V4ComposerModeControls）：
        /// ZCode 权限胶囊 = ghost 无底 + text-foreground-subtle 主题灰；唯 yolo(完全访问)用
        /// text-warning（浅=yellow-600 #CA8A04 / 暗=yellow-500 #EAB308）。据此本侧只保留
        /// 完全访问=warning 黄，写入·审批/自动编辑/只读一律主题灰；文字/小三角由 IconButton 联动。</summary>
        public void SetPermissionModeVisual(string mode)
        {
            _permMode = mode;
            ApplyPermModeColor();
        }

        private void ApplyPermModeColor()
        {
            Color? clr;
            if (string.Equals(_permMode, "workspace-write", StringComparison.OrdinalIgnoreCase))
                clr = null;   // ZCode ghost：非 yolo 一律主题灰（2026-10-08 对齐）
            else if (string.Equals(_permMode, "auto-edit", StringComparison.OrdinalIgnoreCase))
                clr = null;   // ZCode ghost：非 yolo 一律主题灰（2026-10-08 对齐）
            else if (string.Equals(_permMode, "auto", StringComparison.OrdinalIgnoreCase))
                clr = _isDarkTheme ? Color.FromArgb(0xEA, 0xB3, 0x08) : Color.FromArgb(0xCA, 0x8A, 0x04);   // yolo=warning 黄（ZCode 同款）
            else
                clr = null;   // read-only / 未知：跟主题灰
            _permBtn.OverrideColor = clr;
        }

        /// <summary>权限药丸左上角的屏幕坐标（宿主 WPF 弹窗用它换算锚点，PointFromScreen 消 DPI）。</summary>
        public System.Drawing.Point GetPermissionButtonScreenPoint() => _permBtn.PointToScreen(Point.Empty);
        /// <summary>左栏入口左上角的屏幕坐标（宿主 WPF 浮层用它换算锚点）。</summary>
        public System.Drawing.Point GetSidebarButtonScreenPoint() => _sidebarBtn.PointToScreen(Point.Empty);
        public void SetRunning(bool running)
        {
            if (_isRunning == running) return;
            _isRunning = running;
            UpdateSendButtonState();
            // WinAgent：移除「运行中自动折叠输入面板」——会话进行中面板必须常驻可见
            ReservedBottomSpaceChanged?.Invoke();
        }
        private void UpdateSendButtonState() { _sendButton.IsRunning = _isRunning; _sendButton.Invalidate(); }
        public void SetPrivacyLevel(string level) { }   // WinAgent 移植：隐私按钮已剥除（接口保留）
        /// <summary>宿主高度基准：最近一次布局算出的面板应有高度（物理px）。
        /// 不能返回 Height——WindowsFormsHost 会把子控件拉伸到宿主当前高度，
        /// 用它自证会导致宿主高度卡死在旧值，卡片画到宿主外、盖住聊天内容（2026-09-30 实证）。</summary>
        public double GetReservedBottomSpace() => _isExpanded ? _layoutHeight : 0;
        public void SetModelName(string name, string tierColorHex)
        {
            // 模型名直接显示在按钮上(图标+文字药丸)，悬浮提示固定为"切换模型"。
            var display = string.IsNullOrEmpty(name) ? "大模型" : ShortenModelName(name);
            _modelBtn.SetLabel(display);
            LayoutControls();
        }
        private static string ShortenModelName(string id)
        {
            var s = id.Trim();
            var colon = s.IndexOf(':');
            if (colon > 0) s = s.Substring(0, colon);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"-\d{4}-\d{2}-\d{2}$", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"-\d{8}$", "");
            s = s.Replace('-', ' ').Replace('_', ' ');
            s = System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), @"\b\w", m => m.Value.ToUpper());
            return s.Length > 20 ? s.Substring(0, 19) + "..." : s;
        }

        // ── 按钮屏幕坐标(供 popup 定位) ──
        public Rectangle GetHistoryButtonBounds() => Rectangle.Empty;   // WinAgent：按钮已剥除
        public Rectangle GetModelButtonBounds() => ScreenRect(_modelBtn);
        public Rectangle GetPrivacyButtonBounds() => Rectangle.Empty;   // WinAgent：按钮已剥除
        public Rectangle GetPanelScreenBounds() => ScreenRect(this);
        public Rectangle GetInputCardScreenBounds() => ScreenRect(_inputCard);
        /// <summary>内部 lens ring(折叠按钮)的屏幕位置，供 ChatPane 定位独立展开按钮。</summary>
        public Rectangle GetLensRingScreenBounds() => ScreenRect(_lensRing);
        public Rectangle GetSendButtonScreenBounds() => ScreenRect(_sendButton);
        private Rectangle ScreenRect(Control c)
        {
            var p = c.PointToScreen(Point.Empty);
            return new Rectangle(p.X, p.Y, c.Width, c.Height);
        }

        // ── 附件与补全（2026-10-05，ZCode 式 composer：+ 引用 / @ 文件补全 / / 技能）──

        /// <summary>宿主注入项目目录与弹窗宿主句柄：@ 补全的索引根、文件对话框初目录、
        /// 弹窗 Owner。项目切换后调用（_fileIndex 随之重建，缓存失效）。</summary>
        public void SetHostContext(string projectDir, Func<System.Windows.Forms.IWin32Window> popupOwner)
        {
            _projectDir = projectDir;
            _popupOwner = popupOwner;
            if (_fileIndex == null || !string.Equals(_fileIndexRoot, projectDir, StringComparison.OrdinalIgnoreCase))
            {
                _fileIndex = string.IsNullOrEmpty(projectDir) ? null : new ProjectFileIndex(projectDir);
                _fileIndexRoot = projectDir;
            }
        }

        private string _fileIndexRoot;

        /// <summary>＋号点击：外点抑制（同轮点击只关不重开）后弹 引用文件/技能 二选一菜单。</summary>
        private void OnPlusClicked()
        {
            if ((DateTime.Now - _plusMenuOutsideClosedAt).TotalMilliseconds < 300) return;
            CloseCompletion();
            var popup = EnsurePopup();
            _completionMode = CompletionMode.PlusMenu;
            popup.SetItems(new List<CompletionItem>
            {
                new CompletionItem { Icon = CompletionIcon.File, Title = "引用文件…", Subtitle = "选择文件，内容注入本轮上下文", Tag = "file" },
                new CompletionItem { Icon = CompletionIcon.Skill, Title = "技能…", Subtitle = "把项目技能附着到输入", Tag = "skill" },
            }, 300);
            var anchor = _plusBtn.PointToScreen(Point.Empty);
            PositionPopupAbove(popup, new Point(anchor.X - 4, anchor.Y));
            ShowPopupIfHidden(popup);
        }

        /// <summary>技能选择器（＋菜单入口）：列出项目技能（与系统提示词 Skills 段同源同口径），
        /// 选择后附着为芯片；无技能时给一条灰提示行引导创建位置。</summary>
        private void OpenSkillPicker()
        {
            CloseCompletion();
            var items = new List<CompletionItem>();
            try
            {
                foreach (var s in SkillResolver.Discover(_projectDir))
                    items.Add(new CompletionItem { Icon = CompletionIcon.Skill, Title = s.Name, Subtitle = SkillItemSubtitle(s), Tag = s });
            }
            catch { /* 技能发现失败不阻塞：空列表走提示行 */ }
            if (items.Count == 0)
                items.Add(new CompletionItem { Title = Services.Lang.T("skill.emptyHint"), IsHint = true });

            var popup = EnsurePopup();
            _completionMode = CompletionMode.SkillPicker;
            popup.SetItems(items, 440);
            var anchor = _plusBtn.PointToScreen(Point.Empty);
            PositionPopupAbove(popup, new Point(anchor.X - 4, anchor.Y));
            ShowPopupIfHidden(popup);
        }

        /// <summary>＋菜单「引用文件…」：多选文件对话框；项目内文件显示相对路径，外部文件显示文件名。</summary>
        private void PromptAttachFiles()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "引用文件（内容注入本轮上下文）",
                Multiselect = true,
                CheckFileExists = true,
                InitialDirectory = Directory.Exists(_projectDir) ? _projectDir : "",
            })
            {
                if (dlg.ShowDialog(_popupOwner?.Invoke()) != DialogResult.OK) return;
                foreach (var f in dlg.FileNames)
                    AddAttachment(ComposerAttachment.File(f, RelDisplay(f)));
            }
            FocusInput();
        }

        /// <summary>条目提交分发（＋菜单/技能选择器/@ 文件// 斜杠）。</summary>
        private void OnCompletionChosen(CompletionItem item)
        {
            var mode = _completionMode;
            CloseCompletion();
            switch (mode)
            {
                case CompletionMode.PlusMenu:
                    if ("file".Equals(item.Tag)) PromptAttachFiles();
                    else if ("skill".Equals(item.Tag)) OpenSkillPicker();
                    break;
                case CompletionMode.SkillPicker:
                    if (item.Tag is SkillManifest sm) AddAttachment(ComposerAttachment.Skill(sm.Name));
                    break;
                case CompletionMode.MentionFile:
                    // @ 候选混排技能（2026-10-05 用户定稿）：技能条目 Tag=SkillManifest，选中=吃掉
                    // token 附着芯片（与 / 面板同效）；文件条目 Tag=相对路径字符串，插入 @路径。
                    if (item.Tag is SkillManifest smf)
                    {
                        InsertMentionText("");
                        AddAttachment(ComposerAttachment.Skill(smf.Name));
                    }
                    else
                        InsertMentionText("@" + (string)item.Tag + " ");
                    break;
                case CompletionMode.MentionSlash:
                    if (item.Tag is SkillManifest sm2)
                    {
                        // 技能：吃掉 "/token" 文本、附着芯片（发送时注入 SKILL.md 正文）。
                        InsertMentionText("");
                        AddAttachment(ComposerAttachment.Skill(sm2.Name));
                    }
                    else if (item.Tag is string cmd)
                    {
                        InsertMentionText(cmd + " ");
                    }
                    break;
            }
        }

        /// <summary>把 [_mentionStart, 光标) 的 token 替换为 insert（@ 文件→"@相对路径 "；
        /// 技能→空串只留芯片；命令→"/name "），并保持光标在插入尾部。</summary>
        private void InsertMentionText(string insert)
        {
            int start = Math.Max(0, _mentionStart);
            int end = Math.Min(_inputBox.SelectionStart, _inputBox.Text.Length);
            if (end < start) end = start;
            ClearPlaceholder();
            _inputBox.Select(start, end - start);
            _inputBox.SelectedText = insert;
            _inputBox.SelectionStart = start + insert.Length;
            _inputBox.SelectionLength = 0;
            FocusInput();
        }

        /// <summary>TextChanged 钩子：检测光标处未闭合的 @/斜杠 token，刷新/打开/关闭补全弹窗。</summary>
        private void UpdateMentionCompletion()
        {
            if (_hasPlaceholder || _isRunning) { CloseCompletion(); return; }
            var text = _inputBox.Text ?? "";
            int caret = Math.Min(_inputBox.SelectionStart, text.Length);

            // 先扫出 token 起点（连续的路径字符），再回看一格判定触发字符 @ 或 /。
            // '@' 需前邻空白或行首（避开邮箱等误触发）；'/' 只认整段文本的首字符（斜杠命令面）。
            int tokenBegin = caret;
            for (int i = caret - 1; i >= 0; i--)
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-' || c == '/' || c == '\\') { tokenBegin = i; continue; }
                break;
            }
            char trigger;
            if (tokenBegin == 0 && text.Length > 0 && text[0] == '/' && caret >= 1)
            {
                // '/' 本身是 token 字符（路径要用），整段以 / 开头时会被并进 token 扫到 0——
                // 不特判的话任何 / 命令都在这里 return，斜杠菜单永远弹不出来。
                // 特判补回触发语义：token 从 '/' 之后开始。
                trigger = '/';
                tokenBegin = 1;
            }
            else
            {
                if (tokenBegin == 0) { CloseCompletion(); return; }
                trigger = text[tokenBegin - 1];
            }
            if (trigger != '@' && trigger != '/') { CloseCompletion(); return; }
            if (trigger == '@' && tokenBegin > 1 && !char.IsWhiteSpace(text[tokenBegin - 2])) { CloseCompletion(); return; }
            if (trigger == '/' && tokenBegin - 1 != 0) { CloseCompletion(); return; }
            string token = text.Substring(tokenBegin, caret - tokenBegin);
            if (token.Length > 64) { CloseCompletion(); return; }

            _mentionStart = tokenBegin - 1;
            if (trigger == '@')
            {
                _completionMode = CompletionMode.MentionFile;
                var items = BuildFileItems(token);
                if (items.Count == 0) { CloseCompletion(); return; }
                ShowItemsAtCaret(items);
            }
            else
            {
                _completionMode = CompletionMode.MentionSlash;
                var items = BuildSlashItems(token);
                if (items.Count == 0) { CloseCompletion(); return; }
                ShowItemsAtCaret(items);
            }
        }

        private void ShowItemsAtCaret(List<CompletionItem> items)
        {
            var popup = EnsurePopup();
            popup.SetItems(items, 420);
            var caret = GetCaretScreenPoint();
            PositionPopupAbove(popup, new Point(caret.X, caret.Y + _inputBox.Font.Height + 2));
            ShowPopupIfHidden(popup);
        }

        /// <summary>技能条目次级文字：本地化描述（description-zh/en 回退链）+ 来源标签
        /// （global/install/builtin → 随语言；项目链不加标）。标签与描述均随应用语言。</summary>
        private static string SkillItemSubtitle(SkillManifest s)
        {
            var desc = SkillResolver.LocalizedDescription(s, Services.Lang.CurrentCulture) ?? "";
            switch (SkillResolver.SourceLabel(s))
            {
                case "global": return desc.Length > 0 ? desc + " · " + Services.Lang.T("skill.source.global") : Services.Lang.T("skill.source.globalOnly");
                case "install": return desc.Length > 0 ? desc + " · " + Services.Lang.T("skill.source.install") : Services.Lang.T("skill.source.installOnly");
                case "builtin": return desc.Length > 0 ? desc + " · " + Services.Lang.T("skill.source.builtin") : Services.Lang.T("skill.source.builtinOnly");
                default: return desc;
            }
        }

        private List<CompletionItem> BuildFileItems(string token)
        {
            var items = new List<CompletionItem>();
            if (string.IsNullOrEmpty(_projectDir))
                return items;   // 无项目上下文：不弹（等宿主注入）
            if (_fileIndex == null) _fileIndex = new ProjectFileIndex(_projectDir);
            // 分组呈现（2026-10-05 用户定稿，ZCode 同款）：「文件」组在前、「技能」组在后，
            // 组头由 CompletionListPopup 按 Group 字段自动插入。数量从宽：文件 8 + 技能 4。
            foreach (var e in _fileIndex.Search(token, 8))
            {
                var dir = Path.GetDirectoryName(e.RelativePath)?.Replace('\\', '/');
                items.Add(new CompletionItem { Icon = CompletionIcon.File, Title = e.FileName, Subtitle = dir, Tag = e.RelativePath, Group = Services.Lang.T("skill.group.files") });
            }
            try
            {
                foreach (var s in SkillResolver.Discover(_projectDir))
                {
                    if (items.Count >= 12) break;
                    if (token.Length > 0
                        && s.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0
                        && (s.Description ?? "").IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    items.Add(new CompletionItem { Icon = CompletionIcon.Skill, Title = s.Name, Subtitle = SkillItemSubtitle(s), Tag = s, Group = Services.Lang.T("skill.group.skills") });
                }
            }
            catch { /* 技能发现失败只影响技能条目 */ }
            return items;
        }

        private List<CompletionItem> BuildSlashItems(string token)
        {
            var items = new List<CompletionItem>();
            try
            {
                foreach (var s in SkillResolver.Discover(_projectDir))
                {
                    if (token.Length > 0 && s.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    items.Add(new CompletionItem { Icon = CompletionIcon.Skill, Title = s.Name, Subtitle = SkillItemSubtitle(s), Tag = s, Group = Services.Lang.T("skill.group.skills") });
                }
            }
            catch { /* 发现失败只影响技能条目，命令条目照常 */ }

            var cmds = new[]
            {
                new { Name = "help", Desc = Services.Lang.T("slash.help") },
                new { Name = "skills", Desc = Services.Lang.T("slash.skills") },
                new { Name = "clear", Desc = Services.Lang.T("slash.clear") },
                new { Name = "model", Desc = Services.Lang.T("slash.model") },
                new { Name = "reload", Desc = Services.Lang.T("slash.reload") },
                new { Name = "memory", Desc = Services.Lang.T("slash.memory") },
                new { Name = "init", Desc = Services.Lang.T("slash.init") },
            };
            foreach (var c in cmds)
                if (token.Length == 0 || c.Name.StartsWith(token, StringComparison.OrdinalIgnoreCase) || c.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    items.Add(new CompletionItem { Icon = CompletionIcon.Command, Title = "/" + c.Name, Subtitle = c.Desc, Tag = "/" + c.Name, Group = Services.Lang.T("skill.group.commands") });
            return items;
        }

        private CompletionListPopup EnsurePopup()
        {
            if (_completionPopup != null && !_completionPopup.IsDisposed) return _completionPopup;
            var popup = new CompletionListPopup();
            popup.ItemChosen += item =>
            {
                if (popup.ClosedByOutsideClick) return;
                OnCompletionChosen(item);
            };
            // 外点关闭时记录时刻（＋按钮同轮点击抑制重开；@ 补全无锚定按钮，不依赖此值）。
            popup.FormClosed += (s, e) =>
            {
                if (ReferenceEquals(_completionPopup, popup))
                {
                    if (popup.ClosedByOutsideClick && _completionMode == CompletionMode.PlusMenu)
                        _plusMenuOutsideClosedAt = DateTime.Now;
                    _completionPopup = null;
                    _completionMode = CompletionMode.None;
                    _mentionStart = -1;
                }
            };
            _completionPopup = popup;
            return popup;
        }

        private void CloseCompletion()
        {
            _completionMode = CompletionMode.None;
            _mentionStart = -1;
            var p = _completionPopup;
            _completionPopup = null;
            if (p == null || p.IsDisposed || p.Disposing) return;
            // 异步关闭：可能正从弹窗自身的事件（行点击→ItemChosen）里调用，同步 Close/Dispose
            // 会销毁正在分派消息的窗口。从未 Show 过（句柄未建）则直接 Dispose。
            try
            {
                p.BeginInvoke((Action)(() => { try { if (!p.IsDisposed) p.Close(); } catch { } }));
            }
            catch (InvalidOperationException) { try { p.Dispose(); } catch { } }
        }

        private void ShowPopupIfHidden(CompletionListPopup popup)
        {
            if (popup.Visible) return;
            var owner = _popupOwner?.Invoke();
            if (owner != null) popup.Show(owner);
            else popup.Show();
        }

        /// <summary>弹窗底边左角锚到 (bottomLeft)，优先向上展开；上方放不下翻到锚点下方。</summary>
        private static void PositionPopupAbove(CompletionListPopup popup, Point bottomLeft)
        {
            var screen = Screen.FromPoint(bottomLeft).WorkingArea;
            int x = Math.Max(screen.Left, Math.Min(bottomLeft.X, screen.Right - popup.Width));
            int y = bottomLeft.Y - popup.Height - 6;
            if (y < screen.Top)
                y = Math.Min(bottomLeft.Y + 40, Math.Max(screen.Top, screen.Bottom - popup.Height));
            popup.StartPosition = FormStartPosition.Manual;
            popup.Location = new Point(x, y);
        }

        /// <summary>光标字符的屏幕坐标（EM_POSFROMCHAR；失败退回输入框左上角）。</summary>
        private Point GetCaretScreenPoint()
        {
            try
            {
                int idx = Math.Max(0, _inputBox.SelectionStart - 1);
                var p = AutoHeightTextBox.PosFromChar(_inputBox.Handle, idx);
                if (p.X < 0 && p.Y < 0) p = Point.Empty;
                return _inputBox.PointToScreen(p);
            }
            catch { return _inputBox.PointToScreen(Point.Empty); }
        }

        // ── 附件芯片 ──

        /// <summary>附着附件（去重）；为它建芯片并重排。公开供宿主/测试预置。</summary>
        public void AddAttachment(ComposerAttachment attachment)
        {
            if (attachment == null || _attachments.Any(a => a.Key == attachment.Key)) return;
            _attachments.Add(attachment);
            var chip = new AttachChip(attachment);
            // 异步移除：不在芯片自身的 MouseUp 事件里同步 Dispose 它（销毁正在分派消息的窗口）。
            chip.RemoveRequested += c => BeginInvoke((Action)(() => RemoveAttachment(c)));
            // 点击主体=预览内容（2026-11-04「引用到会话」配套：引用芯片只有标题，发送前可展开确认）。
            // 同步调用（Remove 才需 BeginInvoke 防自毁——预览不销毁分派中的窗口）。
            chip.PreviewRequested += c => ShowAttachmentPreview(c.Attachment);
            _attachRow.Controls.Add(chip);
            chip.ApplyTheme(_cardBg, _textClr, _iconGrey, _separatorClr, _isDarkTheme);
            LayoutControls();
        }

        // ── 附件内容预览（芯片点击展开）──

        /// <summary>最近一次预览的标题（GuiTest 探针口径：Title|正文压平）。</summary>
        internal string GuiTestLastPreview;
        /// <summary>测试缝：抑制真弹窗（STA 单测无消息循环，只走记录/内容构造链）。</summary>
        internal bool TestSuppressPreviewForm;

        private void ShowAttachmentPreview(ComposerAttachment a)
        {
            var body = BuildPreviewText(a);
            GuiTestLastPreview = (a != null ? a.Display ?? "" : "") + "|" +
                System.Text.RegularExpressions.Regex.Replace(body ?? "", @"\s+", " ");
            if (TestSuppressPreviewForm) return;
            var popup = new AttachmentPreviewPopup(a != null ? a.Display ?? "" : "", body,
                _isDarkTheme, _textClr, _cardBg, _separatorClr);
            popup.ShowCentered(FindForm());
        }

        /// <summary>附件 → 预览正文（internal static：无 IO 依赖形态可直测）。File=文件内容前 32K
        /// 字符 + 截断/大小标注；Skill/Image=形态说明（正文发送时才注入，预览给元信息）。</summary>
        internal static string BuildPreviewText(ComposerAttachment a)
        {
            const int PreviewChars = 32 * 1024;
            if (a == null) return "(空附件)";
            if (a.Kind == ComposerAttachmentKind.File)
            {
                var p = a.FullPath;
                if (string.IsNullOrEmpty(p)) return "(无路径)";
                try
                {
                    if (!System.IO.File.Exists(p)) return "// 文件不存在（可能已被清理）: " + p;
                    long len;
                    try { len = new System.IO.FileInfo(p).Length; } catch { len = 0; }
                    using (var sr = new System.IO.StreamReader(p, new System.Text.UTF8Encoding(false), true))
                    {
                        var buf = new char[PreviewChars];
                        int n = sr.Read(buf, 0, buf.Length);
                        var text = n <= 0 ? "(空文件)" : new string(buf, 0, n);
                        text += n == buf.Length
                            ? "\n\n…[预览截断——显示前 32K 字符；文件共 " + len + " 字节，发送时按附件注入上限（单文件 48K 字符）进对话]"
                            : "\n\n// 共 " + len + " 字节";
                        return "// " + p + "\n\n" + text;
                    }
                }
                catch (Exception ex) { return "// 读取失败: " + ex.Message; }
            }
            if (a.Kind == ComposerAttachmentKind.Skill)
                return "⚡ 技能附件: " + (a.SkillName ?? a.Display ?? "")
                    + "\n（技能正文发送时现场读取 SKILL.md 注入对话——此处不预览正文）";
            var img = a.FullPath;
            if (!string.IsNullOrEmpty(img) && System.IO.File.Exists(img))
            {
                long len; try { len = new System.IO.FileInfo(img).Length; } catch { len = 0; }
                return "🖼 图片附件: " + img + "（" + len + " 字节）\n（图片以多模态 image part 随消息发送，无文本预览）";
            }
            return "🖼 图片附件: " + (img ?? "(路径缺失)");
        }

        private void RemoveAttachment(AttachChip chip)
        {
            _attachments.RemoveAll(a => a.Key == chip.Attachment.Key);
            _attachRow.Controls.Remove(chip);
            chip.Dispose();
            LayoutControls();
            FocusInput();
        }

        // ── 会话引用注入（2026-11-04 契约 v1.6「引用到会话」落点）──

        /// <summary>引用注入（插件 SessionQuoteRequested 落点，MainWindow 桥接调用）：
        /// filePath 非空=附件模式（挂 File 芯片并聚焦）；否则=文本模式（光标处插入围栏块并聚焦）。
        /// 文本模式先清占位符（InsertLineBreak 同款先清后插——占位符写在 _inputBox.Text 里，
        /// 不清会拼进占位符文本），插入后关补全弹窗（TextChanged→UpdateMentionCompletion 的
        /// @token 结尾边角）。形态由插件侧决定（小内容直插/大内容附件），宿主机械执行。</summary>
        public void QuoteToInput(string title, string text, string filePath)
        {
            if (!string.IsNullOrEmpty(filePath))
            {
                var display = "引用 · " + (string.IsNullOrEmpty(title) ? System.IO.Path.GetFileName(filePath) : title);
                AddAttachment(ComposerAttachment.File(filePath, display));
                FocusInput();
                return;
            }
            if (string.IsNullOrEmpty(text)) return;
            ClearPlaceholder();
            // 前导空行仅在有既有内容时加（空框引用不产生开头空行）；围栏尾部恒收一个换行。
            var lead = _inputBox.Text.Length > 0 ? Environment.NewLine : "";
            var block = lead + "引用 " + (title ?? "") + ":" + Environment.NewLine
                + "```" + Environment.NewLine + text + Environment.NewLine + "```" + Environment.NewLine;
            int sel = _inputBox.SelectionStart;
            _inputBox.SelectedText = block;   // 无选区=光标处插入（InsertLineBreak 同款姿势）
            _inputBox.SelectionStart = sel + block.Length;
            _inputBox.SelectionLength = 0;
            CloseCompletion();
            FocusInput();
        }

        // ── 测试缝（QuoteToInput STA 单测用；GuiTest 同哲学：只读快照，不暴露控件）──
        internal string TestInputText { get { return _inputBox.Text; } }
        internal bool TestHasPlaceholder { get { return _hasPlaceholder; } }
        internal System.Collections.Generic.IReadOnlyList<ComposerAttachment> TestAttachments { get { return _attachments; } }

        /// <summary>测试缝：触发第 i 个芯片的主体点击预览链（ClickPreviewForTest→事件→记录/弹窗）。
        /// 返回 ok / no-chip / no-preview。</summary>
        internal string TestChipPreview(int index)
        {
            var chip = index >= 0 && index < _attachRow.Controls.Count ? _attachRow.Controls[index] as AttachChip : null;
            if (chip == null) return "no-chip";
            chip.ClickPreviewForTest();
            return GuiTestLastPreview != null ? "ok" : "no-preview";
        }

        /// <summary>芯片行排版（流式换行）。返回占用高度（0=无附件）；并设置 _attachRow 边界。</summary>
        private int LayoutChips(int innerLeft, int innerWidth)
        {
            const int ChipH = 24, ChipGap = 6, RowGap = 4;
            if (_attachments.Count == 0)
            {
                _attachRow.SetBounds(innerLeft, ContentPadTop, innerWidth, 0);
                return 0;
            }
            int x = 0, y = 0;
            foreach (AttachChip chip in _attachRow.Controls)
            {
                if (x > 0 && x + chip.Width > innerWidth) { x = 0; y += ChipH + RowGap; }
                chip.Location = new Point(x, y);
                x += chip.Width + ChipGap;
            }
            int rows = y / (ChipH + RowGap) + 1;
            int h = rows * ChipH + (rows - 1) * RowGap;
            _attachRow.SetBounds(innerLeft, ContentPadTop, innerWidth, h);
            return h + 6;   // 芯片行与输入框之间的竖向间距
        }

        /// <summary>项目内文件显示相对路径；项目外文件退回文件名。</summary>
        private string RelDisplay(string fullPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(_projectDir))
                {
                    var root = Path.GetFullPath(_projectDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                    var full = Path.GetFullPath(fullPath);
                    if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        return full.Substring(root.Length).Replace('\\', '/');
                }
            }
            catch { /* 取相对失败退回文件名 */ }
            return Path.GetFileName(fullPath);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _completionPopup?.Close(); } catch { }
                try { _completionPopup?.Dispose(); } catch { }
                _completionPopup = null;
                _inputMenu?.Dispose();
                _modelBtn?.Dispose(); _sendButton?.Dispose(); _lensRing?.Dispose(); _plusBtn?.Dispose();
                _sidebarBtn?.Dispose();
            }
            base.Dispose(disposing);
        }

        // ── 自适应高度的 TextBox ──
        // 用 EM_SETRECT 精确控制文字渲染区(格式化矩形)，压缩 WinForms TextBox 默认的
        // 上下内边距(底部尤其大)，让文字在卡片内上下对称。
        private sealed class AutoHeightTextBox : TextBox
        {
            private const int EM_SETRECT = 0x00B3;
            private const int EM_GETLINECOUNT = 0x00BA;
            private const int EM_POSFROMCHAR = 0x00D6;
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            private struct RECT { public int Left, Top, Right, Bottom; }
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            private struct POINT { public int X, Y; }
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, ref RECT lParam);
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, ref POINT lParam);
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

            /// <summary>字符索引 → 客户区坐标（EM_POSFROMCHAR；@ 补全弹窗锚光标用）。
            /// 索引无效时返回 (-1,-1)——调用方按需回退。</summary>
            internal static Point PosFromChar(IntPtr handle, int charIndex)
            {
                var pt = new POINT();
                SendMessage(handle, EM_POSFROMCHAR, charIndex, ref pt);
                return new Point(pt.X, pt.Y);
            }

            public AutoHeightTextBox()
            {
                TextAlign = HorizontalAlignment.Left;
            }

            /// <summary>顶部内边距(文字到文本框顶)。</summary>
            public int PadTop { get; set; } = 4;
            /// <summary>底部内边距(文字到文本框底)。设小消除底部空白。</summary>
            public int PadBottom { get; set; } = 4;
            /// <summary>
            /// 外层占位符状态镜像：为 true 时当前 Text 是灰色提示"输入消息..."，不应参与高度度量。
            /// 由外层 ChatInputPanel 在 SetPlaceholder/ClearPlaceholder 时同步。
            /// </summary>
            public bool ParentHasPlaceholder { get; set; } = true;

            /// <summary>更新格式化矩形：让文字渲染区为 (左0, 顶PadTop, 右宽, 底高-PadBottom)。</summary>
            public void ApplyFormatRect()
            {
                if (!IsHandleCreated) return;
                var rc = new RECT { Left = 0, Top = PadTop, Right = ClientSize.Width, Bottom = ClientSize.Height - PadBottom };
                SendMessage(Handle, EM_SETRECT, 0, ref rc);
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                ApplyFormatRect();
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                ApplyFormatRect();
            }

            public int PreferredHeight
            {
                get
                {
                    // 空 Text 或占位符状态：取最小高度，不度量。
                    // 占位符("输入消息...")是单行提示，不该决定输入框高度；且占位符期
                    // ClientSize.Width 可能尚未稳定(布局前极小值)，度量会假换行算高。
                    if (string.IsNullOrEmpty(Text) || ParentHasPlaceholder) return InputMinHeight;
                    // 直接采用 Edit 自身的换行数(EM_GETLINECOUNT)——它反映当前 EM_SETRECT
                    // 格式化矩形宽度下的真实换行，与最终 GDI 渲染 100% 一致。绝不用 GDI+
                    // MeasureString：GDI+ 字宽/换行点与 Edit 的 GDI 渲染不一致(CJK 等宽字在
                    // 换行边界常差一字)，会把两行误判为一行 → 算出的高度只够一行 → 格式化
                    // 矩形装不下第二行 → 多行 Edit 自动滚动把光标行(第二行)带入视口、
                    // 第一行被顶出可视区而"消失"。+1/行余量吸收 Font.Height 与 Edit 实际
                    // 行高的亚像素差，避免临界处恰好差一像素仍触发滚动。
                    int lines = IsHandleCreated ? (int)SendMessage(Handle, EM_GETLINECOUNT, 0, 0) : 1;
                    if (lines < 1) lines = 1;
                    int lineH = Font.Height + 1;
                    return Math.Max(InputMinHeight, Math.Min(112, lines * lineH + PadTop + PadBottom));
                }
            }
        }

        // ── 工具图标按钮(自绘)：hover 灰底圆角 + WpfIconRenderer 渲染的图标 ──
        private sealed class IconButton : Control
        {
            private readonly string _pathData;
            private bool _hover;
            private Color? _overrideColor;
            private Color _iconClr;
            private Color _hoverClr;
            public string TooltipText { get; set; }
            private ToolTip _tip;

            public Color? OverrideColor { get => _overrideColor; set { _overrideColor = value; Invalidate(); } }
            /// <summary>图标缩放倍数(1.0=默认，>1 放大)。让不同图标视觉大小可微调。</summary>
            public double IconScale { get; set; } = 1.0;
            /// <summary>描边线宽(Lucide 基准=2.0@24px viewBox，默认 1.4)。计入渲染缓存 key。</summary>
            public double StrokeWidth { get; set; } = 1.4;
            /// <summary>药丸文字尾部自绘下拉小三角(暗示可点开菜单)。默认 false。</summary>
            public bool ShowChevron { get; set; }

            // ── 图标+文字药丸形态(隐私级别/模型名)：设 LabelText 后按钮自适应加宽 ──
            private const int LabelLeftPad = 7;   // 左边距(图标前)
            private const int LabelTextGap = 5;   // 图标与文字间距
            private const int LabelRightPad = 8;  // 右边距
            private const int ChevronW = 5;       // 下拉小三角宽(px)
            private const int ChevronGap = 4;     // 文字与三角间距(px)
            private string _labelText;
            private Font _labelFont;
            private Size _labelSize;

            /// <summary>
            /// 设置按钮文字标签(如当前隐私级别/模型名)。非空时按钮变为"图标+文字"药丸并按文字
            /// 自适应加宽，文字颜色跟随图标描边色(含 OverrideColor 强调态)；置空恢复纯图标方钮。
            /// </summary>
            public void SetLabel(string text)
            {
                var t = string.IsNullOrEmpty(text) ? null : text;
                if (_labelText == t) return;
                _labelText = t;
                if (t == null)
                {
                    Size = new Size(IconBtnSize, IconBtnSize);
                }
                else
                {
                    if (_labelFont == null) _labelFont = new Font("Microsoft YaHei UI", 9F);
                    _labelSize = TextRenderer.MeasureText(t, _labelFont,
                        new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
                    int iconW = (int)Math.Round(IconSize * IconScale);
                    int w = LabelLeftPad + iconW + LabelTextGap + _labelSize.Width
                            + (ShowChevron ? ChevronGap + ChevronW : 0) + LabelRightPad;
                    Size = new Size(Math.Max(IconBtnSize, w), IconBtnSize);
                }
                Invalidate();
            }

            /// <summary>切换主题色(图标描边 + hover 底色)。暗色主题下图标/底色换亮色。</summary>
            public void SetThemeColors(Color iconClr, Color hoverClr)
            {
                _iconClr = iconClr;
                _hoverClr = hoverClr;
                Invalidate();
            }

            public IconButton(string pathData)
            {
                _pathData = pathData;
                // 初始取外层当前主题色（外层创建按钮后再经 SetThemeColors 同步）。
                _iconClr = LightIconGrey;
                _hoverClr = LightHoverFill;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
                TabStop = false;
                // 自绘圆角外的四角铺此底色：初始白(浅色主题)，ApplyAppearance 后跟卡片底色。
                BackColor = Color.White;
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                _hover = true; Invalidate();
                ShowTipAbove();
                base.OnMouseEnter(e);
            }
            protected override void OnMouseLeave(EventArgs e)
            {
                _hover = false; Invalidate();
                HideTip();
                base.OnMouseLeave(e);
            }

            /// <summary>
            /// tooltip 显示在按钮正上方并水平居中、鼠标进入即显：WinForms ToolTip 不支持
            /// 指定方位与零延迟的自动模式，改手动 Show(text, ctrl, x, y) 定位——y 为负即升到
            /// 按钮顶边之上，x 按文字度量近似居中(扣 tooltip 内边距)；离开时 Hide，
            /// 持续悬停则到时自动消失(文案很短，1s 够读且不滞留，移出再进可重现)。
            /// </summary>
            private const int TipAutoHideMs = 1000;

            private void ShowTipAbove()
            {
                if (string.IsNullOrEmpty(TooltipText)) return;
                if (_tip == null)
                {
                    _tip = new ToolTip();
                    _tip.InitialDelay = 0;
                    _tip.ReshowDelay = 0;
                }
                var sz = TextRenderer.MeasureText(TooltipText, SystemFonts.MessageBoxFont);
                int tx = (Width - sz.Width) / 2 - 3;   // 扣 tooltip 内边距，近似居中
                int ty = -sz.Height - 8;               // 按钮顶边上方留 8px 空隙
                _tip.Show(TooltipText, this, tx, ty, TipAutoHideMs);
            }

            private void HideTip() => _tip?.Hide(this);

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                bool hasLabel = !string.IsNullOrEmpty(_labelText);
                var strokeClr = _overrideColor ?? _iconClr;
                if (hasLabel && _hover)
                {
                    // 2026-10-08 对齐 ZCode ghost 胶囊：去掉常驻淡色 chip 底，静默态无填充
                    // （图标/文字/小三角直接浮于卡片底上）；hover 才给描边色 ~16% 的全圆角
                    // 胶囊反馈（替代原整钮灰底）。
                    const int ChipH = 22;
                    var chipRect = new Rectangle(2, (Height - ChipH) / 2, Math.Max(Width - 4, ChipH), ChipH);
                    using (var b = new SolidBrush(Color.FromArgb(42, strokeClr.R, strokeClr.G, strokeClr.B)))
                    using (var chip = RoundedRect(chipRect, ChipH / 2f))
                        g.FillPath(b, chip);
                }
                else if (_hover)
                {
                    using (var b = new SolidBrush(_hoverClr))
                    using (var path = RoundedRect(ClientRectangle, 6.5f))
                        g.FillPath(b, path);
                }
                int renderSize = (int)Math.Round(IconSize * IconScale);
                // key 纳入铺底色(BackColor)与线宽(StrokeWidth)：不同线宽/底色的位图不可混用，
                // 否则先渲染者定色导致串扰。
                var key = _pathData + "|" + strokeClr.R + "," + strokeClr.G + "," + strokeClr.B
                         + "|" + renderSize + "|sw=" + StrokeWidth.ToString("0.##")
                         + "|bg=" + BackColor.R + "," + BackColor.G + "," + BackColor.B;
                var bmp = WpfIconRenderer.RenderCached(key, _pathData, strokeClr, StrokeWidth,
                    new System.Windows.Size(24, 24), renderSize, wpsBackground: BackColor);
                // 药丸形态：图标固定靠左，文字跟在其后；纯图标：整体水平居中。
                int x = hasLabel ? LabelLeftPad + (renderSize - bmp.Width) / 2 : (Width - bmp.Width) / 2;
                int y = (Height - bmp.Height) / 2;
                g.DrawImage(bmp, x, y);
                if (hasLabel)
                {
                    // 文字颜色跟随图标描边色：模式强调色下文字与图标同步变色。
                    var textRect = new Rectangle(x + bmp.Width + LabelTextGap, 0, _labelSize.Width + 2, Height);
                    TextRenderer.DrawText(g, _labelText, _labelFont, textRect, strokeClr,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    if (ShowChevron)
                    {
                        // 文字尾部下拉小三角(自绘，不依赖字体字形覆盖)；颜色同描边色。
                        int cx = textRect.X + _labelSize.Width + ChevronGap + 1;
                        int cy = Height / 2 + 1;
                        using (var tp = new GraphicsPath())
                        {
                            tp.AddLine(cx, cy - 2, cx + ChevronW, cy - 2);
                            tp.AddLine(cx + ChevronW, cy - 2, cx + ChevronW / 2, cy + 1);
                            tp.AddLine(cx + ChevronW / 2, cy + 1, cx, cy - 2);
                            tp.CloseFigure();
                            using (var b = new SolidBrush(strokeClr))
                                g.FillPath(b, tp);
                        }
                    }
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _tip?.Dispose();
                    _labelFont?.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private static GraphicsPath RoundedRect(Rectangle r, float radius)
        {
            var path = new GraphicsPath();
            // radius<=0 退化：直接画直角矩形，避免 AddArc 对 0 尺寸抛 ArgumentException。
            if (radius <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            float d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // ── 发送/停止按钮(自绘圆形)：Accent 蓝底白箭头 / 运行中红底白方块 ──
        internal sealed class SendButton : Control
        {
            public new const int DefaultSize = SendBtnSize;
            private bool _pressed;
            private bool _isRunning;
            public bool IsRunning
            {
                get => _isRunning;
                set
                {
                    if (_isRunning == value) return;
                    _isRunning = value;
                    Invalidate();
                }
            }

            public SendButton()
            {
                base.Size = new Size(DefaultSize, DefaultSize);
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
                TabStop = false;
                // 自绘圆角 plate 外的四角铺此底色：初始白(浅色主题)，ApplyAppearance 后跟卡片底色。
                BackColor = Color.White;
            }

            protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                // 先铺满 BackColor(主题卡片底色)：自绘只画圆角 plate，圆角外的四角若不
                // 填充会露出控件 BackColor 默认浅色，暗色主题下呈四个白色角。
                using (var bgFill = new SolidBrush(BackColor))
                    g.FillRectangle(bgFill, ClientRectangle);
                float buttonSize = Math.Min(Width, Height);
                float bgScale = _pressed ? 0.94f : 1f;
                float bgSize = buttonSize * bgScale;
                float bgOffset = (buttonSize - bgSize) / 2f;
                var bgRect = new RectangleF(bgOffset, bgOffset, bgSize, bgSize);
                var glyphRect = new RectangleF((Width - buttonSize) / 2f, (Height - buttonSize) / 2f, buttonSize, buttonSize);
                var bg = _isRunning ? StopColor : Accent;
                using (var b = new SolidBrush(bg))
                using (var plate = RoundedRect(Rectangle.Round(bgRect), 8f))
                {
                    g.FillPath(b, plate);
                }

                if (_isRunning)
                {
                    DrawStopGlyph(g, glyphRect);
                }
                else
                {
                    DrawSendGlyph(g, glyphRect);
                }
            }

            private static void DrawSendGlyph(Graphics g, RectangleF buttonRect)
            {
                // transparent: plate（圆角蓝底）是 OnPaint 里 g.FillPath 自绘的，glyph 位图必须透明，
                // 否则 WPS 下 WpfIconRenderer 会铺一层不透明浅灰底，盖住圆角 plate 退化为方块。
                var bmp = WpfIconRenderer.RenderCachedExact(
                    "send_arrow_exact_lg",
                    "M 1.5 5 L 5 1.5 L 8.5 5 M 5 1.5 L 5 8.5",
                    Color.White,
                    2.4,
                    new System.Windows.Size(12, 12),
                    12,
                    transparent: true);
                DrawGlyphCentered(g, buttonRect, bmp);
            }

            private static void DrawStopGlyph(Graphics g, RectangleF buttonRect)
            {
                // 同 DrawSendGlyph：自绘红 plate 之上需透明 glyph。
                var bmp = WpfIconRenderer.RenderCachedExact(
                    "send_stop_exact_lg",
                    "M 1 1 L 1 7 L 7 7 L 7 1 Z",
                    Color.White,
                    2.1,
                    new System.Windows.Size(9, 9),
                    8,
                    Color.White,
                    transparent: true);
                DrawGlyphCentered(g, buttonRect, bmp);
            }

            private static void DrawGlyphCentered(Graphics g, RectangleF buttonRect, Bitmap bmp)
            {
                var visibleBounds = GetVisibleBounds(bmp);
                var glyphCenter = new PointF(
                    buttonRect.X + buttonRect.Width / 2f,
                    buttonRect.Y + buttonRect.Height / 2f);
                var drawPoint = new Point(
                    (int)Math.Round(glyphCenter.X - (visibleBounds.Left + visibleBounds.Width / 2f), MidpointRounding.AwayFromZero),
                    (int)Math.Round(glyphCenter.Y - (visibleBounds.Top + visibleBounds.Height / 2f), MidpointRounding.AwayFromZero));
                g.DrawImageUnscaled(bmp, drawPoint);
            }

            private static Rectangle GetVisibleBounds(Bitmap bmp)
            {
                int minX = bmp.Width;
                int minY = bmp.Height;
                int maxX = -1;
                int maxY = -1;

                for (int y = 0; y < bmp.Height; y++)
                {
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        if (bmp.GetPixel(x, y).A <= 8) continue;
                        if (x < minX) minX = x;
                        if (y < minY) minY = y;
                        if (x > maxX) maxX = x;
                        if (y > maxY) maxY = y;
                    }
                }

                if (maxX < minX || maxY < minY)
                    return new Rectangle(0, 0, bmp.Width, bmp.Height);

                return Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
            }
        }

        // ── 三角形折叠按钮(自绘，对齐 WPF lensRing 的 ▽ 旋转) ──
        internal sealed class TriangleCollapseButton : Control
        {
            private const int BtnSize = LensBtnSize;
            private bool _hover, _pressed;
            private bool _expanded = true;
            private bool _isDragging;
            private Point _dragStartPoint;
            private bool _wasDragged; // 标记是否发生了实际拖动
            private Color _iconClr = LightIconGrey;
            private Color _hoverClr = LightHoverFill;
            private bool _isDark;
            public bool RenderBackground { get; set; } = true;
            public bool EnableDragging { get; set; } = false;

            // 拖动完成事件（只在用户手动拖动完成后触发）
            public event EventHandler DragCompleted;

            public bool IsExpanded
            {
                get => _expanded;
                set { _expanded = value; Invalidate(); }
            }

            /// <summary>切换主题色(三角描边 + hover 底色 + 三态底色)。暗色主题下换亮色/深底。</summary>
            public void SetThemeColors(Color iconClr, Color hoverClr)
            {
                _iconClr = iconClr;
                _hoverClr = hoverClr;
                _isDark = iconClr == DarkIconGrey;
                Invalidate();
            }

            public TriangleCollapseButton()
            {
                base.Size = new Size(BtnSize, BtnSize);
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                Cursor = Cursors.Hand;
                TabStop = false;
                BackColor = Color.Transparent;
            }

            protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                _pressed = true;
                if (EnableDragging && e.Button == MouseButtons.Left)
                {
                    // 进入拖动态，重置标记
                    _isDragging = true;
                    _wasDragged = false;
                    _dragStartPoint = e.Location; // 鼠标在控件内的偏移
                    Cursor = Cursors.SizeAll;
                }
                Invalidate();
                base.OnMouseDown(e); // 保留 base 调用以维持鼠标捕获等标准行为
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (_isDragging && EnableDragging && Parent != null)
                {
                    // 获取鼠标在屏幕上的位置，再转换为父容器坐标
                    Point screenPoint = this.PointToScreen(e.Location);
                    Point parentPoint = Parent.PointToClient(screenPoint);

                    // 新位置 = 鼠标在父容器中的位置 - 按下时的偏移
                    int newX = parentPoint.X - _dragStartPoint.X;
                    int newY = parentPoint.Y - _dragStartPoint.Y;

                    // 限制在父容器范围内
                    newX = Math.Max(0, Math.Min(Parent.ClientSize.Width - Width, newX));
                    newY = Math.Max(0, Math.Min(Parent.ClientSize.Height - Height, newY));

                    Point newLocation = new Point(newX, newY);

                    // 真正移动了才更新位置并标记拖动
                    if (this.Location != newLocation)
                    {
                        this.Location = newLocation;
                        _wasDragged = true;
                    }
                }
                else
                {
                    base.OnMouseMove(e);
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                _pressed = false;
                if (_isDragging)
                {
                    _isDragging = false;
                    Cursor = Cursors.Hand;
                    Invalidate();

                    // 拖动完成后触发回调，保存自定义位置
                    if (_wasDragged)
                    {
                        DragCompleted?.Invoke(this, EventArgs.Empty);
                    }
                    // 注意：不在此重置 _wasDragged，留给 OnClick 检查（WinForms 先 OnMouseUp 后 OnClick）
                }
                else
                {
                    Invalidate();
                }
                base.OnMouseUp(e);
            }

            // 关键：WinForms 的 Click 事件由消息泵 WmMouseUp 独立调用 OnClick 触发，
            // 与 OnMouseUp 是否调用 base 无关。必须在此拦截。
            protected override void OnClick(EventArgs e)
            {
                if (_wasDragged)
                {
                    _wasDragged = false; // 消费标记，下次手势重置
                    return; // 拖动后不触发 Click
                }
                base.OnClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                // 折叠按钮（展开态）始终显示白色底板，展开按钮（折叠态）仅 hover/pressed 显示底板。
                // 暗色主题下三态底色换深色系，与输入卡片底色协调。
                if (RenderBackground && (!_expanded || _hover || _pressed))
                {
                    Color fill;
                    if (_pressed)
                        fill = _isDark ? Color.FromArgb(0x46, 0x46, 0x52) : Color.FromArgb(0xDE, 0xDE, 0xE4);
                    else if (_hover)
                        fill = _hoverClr;
                    else if (_expanded)
                        fill = _isDark ? Color.FromArgb(0x32, 0x32, 0x3C) : Color.White; // 折叠按钮常规状态
                    else
                        fill = _isDark ? Color.FromArgb(0x2E, 0x2E, 0x38) : Color.FromArgb(0xF3, 0xF3, 0xF5); // 展开按钮常规状态
                    using (var b = new SolidBrush(fill))
                    using (var path = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 6.5f))
                        g.FillPath(b, path);
                }

                float centerX = Width / 2f;
                float centerY = Height / 2f;
                float chevronWidth = 11f;
                float chevronHeight = 5f;
                var triPts = _expanded
                    ? new[]
                    {
                        new PointF(centerX - chevronWidth / 2f, centerY + chevronHeight / 2f),
                        new PointF(centerX, centerY - chevronHeight / 2f),
                        new PointF(centerX + chevronWidth / 2f, centerY + chevronHeight / 2f)
                    }
                    : new[]
                    {
                        new PointF(centerX - chevronWidth / 2f, centerY - chevronHeight / 2f),
                        new PointF(centerX, centerY + chevronHeight / 2f),
                        new PointF(centerX + chevronWidth / 2f, centerY - chevronHeight / 2f)
                    };
            using (var pen = new Pen(_iconClr, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, triPts);
        }
    }

        // ── 附件芯片（自绘胶囊）：图标 + 显示名 + ×移除；悬停 × 高亮，点击移除 ──
        internal sealed class AttachChip : Control
        {
            public readonly ComposerAttachment Attachment;
            /// <summary>× 被点击（宿主移除附件并重排）。</summary>
            public event Action<AttachChip> RemoveRequested;
            /// <summary>芯片主体被点击（非 × 区——2026-11-04：弹内容预览，发送前可确认引用了什么）。</summary>
            public event Action<AttachChip> PreviewRequested;

            private const int ChipHeight = 24;
            private const int PadLeft = 8, IconSize = 12, IconGap = 6, TextCloseGap = 7, CloseW = 12, PadRight = 6;
            private const int MaxTextWidth = 240;

            private bool _hover;
            private bool _hoverClose;
            private bool _isDark;
            private Color _fg = LightTextClr;
            private Color _dim = LightIconGrey;
            private Color _chipBg = Color.FromArgb(24, LightIconGrey);
            private static readonly Font TextFont = new Font("Microsoft YaHei UI", 8.5F);
            private ToolTip _tip;

            // 与 CompletionListPopup 同源图标（文件=文档形 / 技能=闪电 / 图片=山形画框）。
            private const string PathFile = "M14.5 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7.5L14.5 2z M14 2v6h6";
            private const string PathSkill = "M13 2 3 14h9l-1 8 10-12h-9l1-8z";
            private const string PathImage = "M3 5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5z M8.5 10a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3z M21 15l-5-5L5 21";

            public AttachChip(ComposerAttachment attachment)
            {
                Attachment = attachment;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
                TabStop = false;
                BackColor = Color.White;

                var text = attachment.Display ?? "";
                var textW = Math.Min(MaxTextWidth, TextRenderer.MeasureText(text, TextFont,
                    new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width);
                Width = PadLeft + IconSize + IconGap + textW + TextCloseGap + CloseW + PadRight;
                Height = ChipHeight;
            }

            /// <summary>主题色（卡片底/文字/灰/分隔线 + 明暗），随 ApplyAppearance 与建片时同步。</summary>
            public void ApplyTheme(Color cardBg, Color textClr, Color iconGrey, Color separatorClr, bool isDark)
            {
                BackColor = cardBg;
                _fg = textClr;
                _dim = iconGrey;
                _isDark = isDark;
                _chipBg = Color.FromArgb(26, iconGrey);
                Invalidate();
            }

            private bool InCloseZone(Point p) => p.X >= Width - PadRight - CloseW - 1;

            protected override void OnMouseEnter(EventArgs e)
            {
                _hover = true;
                Invalidate();
                if (_tip == null)
                {
                    _tip = new ToolTip { InitialDelay = 400 };
                    _tip.SetToolTip(this, (Attachment.Kind == ComposerAttachmentKind.Skill
                        ? "技能：" + Attachment.SkillName : Attachment.FullPath)
                        + "\n（点击预览内容；× 移除）");
                }
                base.OnMouseEnter(e);
            }
            protected override void OnMouseLeave(EventArgs e)
            {
                _hover = false; _hoverClose = false;
                Invalidate();
                base.OnMouseLeave(e);
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                bool over = InCloseZone(e.Location);
                if (over != _hoverClose) { _hoverClose = over; Invalidate(); }
                base.OnMouseMove(e);
            }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (InCloseZone(e.Location)) RemoveRequested?.Invoke(this);
                    else PreviewRequested?.Invoke(this);   // 点击主体=预览内容（Cursor=Hand 的既有暗示兑现）
                }
                base.OnMouseUp(e);
            }

            /// <summary>测试缝：等价于点击芯片主体（物理 MouseUp 分派不进单测）。</summary>
            internal void ClickPreviewForTest() { PreviewRequested?.Invoke(this); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(_hover ? Color.FromArgb(40, _dim) : _chipBg))
                using (var path = RoundedRect(new Rectangle(0, 1, Width - 1, Height - 2), (Height - 2) / 2f))
                    g.FillPath(b, path);

                int x = PadLeft;
                var iconPath = Attachment.Kind == ComposerAttachmentKind.Skill ? PathSkill
                             : Attachment.Kind == ComposerAttachmentKind.Image ? PathImage
                             : PathFile;
                // 彩色类型图标（2026-10-05 用户定稿）：文件按扩展名、技能琥珀、图片=png 紫
                // （FileTypeColor 按 Display 扩展名取色，img_*.png 自然命中）——与补全弹窗同语言。
                var iconClr = Attachment.Kind == ComposerAttachmentKind.Skill
                    ? CompletionListPopup.SkillIconColor(_isDark)
                    : CompletionListPopup.FileTypeColor(Attachment.Display ?? "");
                var bmp = WpfIconRenderer.RenderCached(
                    "chip_" + iconPath.GetHashCode() + iconClr.R + "," + iconClr.G + "," + iconClr.B,
                    iconPath, iconClr, 1.8, new System.Windows.Size(24, 24), IconSize, wpsBackground: BackColor);
                g.DrawImage(bmp, x, (Height - bmp.Height) / 2);
                x += IconSize + IconGap;

                var textRect = new Rectangle(x, 0, Width - x - PadRight - CloseW - TextCloseGap, Height);
                TextRenderer.DrawText(g, Attachment.Display ?? "", TextFont, textRect, _fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

                // ×（悬停加粗高亮；自绘两笔，不依赖字体字形）。
                int cx = Width - PadRight - CloseW + 1, cy = Height / 2;
                using (var pen = new Pen(_hoverClose ? _fg : _dim, _hoverClose ? 1.8f : 1.4f)
                       { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, cx, cy - 3, cx + 5, cy + 3);
                    g.DrawLine(pen, cx + 5, cy - 3, cx, cy + 3);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _tip?.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}

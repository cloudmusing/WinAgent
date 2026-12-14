<div align="center">

# WinAgent

[English](README.en.md) | 中文

**给老 Windows 的本地运维 agent：在 Win7 SP1 / Server 2008 R2 SP1 上直接跑。系统体检、排障、清理、修复，顺手也能改代码。**

[![License](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Windows 7 SP1 / Server 2008 R2 SP1 · Windows 10 / 11 · .NET Framework 4.7.2 · x64

[它是什么](#它是什么) · [界面](#界面) · [为什么是它](#为什么是它) · [系统维护](#主要用途系统维护) · [代码能力](#顺手的代码能力) · [工作方式](#工作方式) · [模型与协议](#模型与协议) · [工具](#工具与能力) · [构建](#构建) · [配置与数据](#配置与数据) · [插件](#插件) · [安全](#安全模型) · [参与贡献](#参与贡献)

</div>

## 它是什么

WinAgent 是一个本地运行的图形界面 agent harness，**主要用途是 Windows 系统维护**：体检、定位、
清理、修复、受控写操作与回滚。代码编辑与命令执行是它顺手具备的能力，不是主要用途。

它不依赖 Node / Python / Electron，直接跑在 .NET Framework 4.7.2 上，所以能在
**Win7 SP1 / Server 2008 R2 SP1** 这类老系统上工作；Win10 / Win11 同样可用。

窗口按「**项目 = 目录**」组织，日常使用集中在一个窗口里：

1. **左侧栏**：项目与会话列表，支持搜索、置顶、归档；点「+」在当前项目下开新会话。
2. **中间聊天流**：模型流式输出、思考块、工具卡（参数 / 结果 / 耗时）、编辑卡（行级 `+N/−N`）。
3. **轨迹页**：用户输入 → 思考 → 每次工具调用 → 错误 → 轮次汇总，运行中实时追加，历史自动回填。
4. **底部输入面板**：Enter 发送；`+` 引用文件与技能；`@` 补全项目文件；`/` 打开技能与命令面板；
   支持粘贴图片与附件。
5. **工作过程折叠**：一轮定稿后，中间过程收进一行「已工作 X 分 X 秒」，只保留最终回答。

## 界面

![WinAgent 主界面：项目与会话、最终体检结论](assets/screenshots/main.png)

*主界面：一轮结束后只保留最终回答；下面是展开同一轮的工作过程——思考与 `os_*` 工具调用。*

![展开的工作过程：思考、os_disks/os_startup/os_eventlog/os_hotfixes 调用与最终结论](assets/screenshots/tool-loop.png)

## 为什么是它

现代 agent 工具几乎都建立在 Node / Electron / 新版 Python 之上，而这条运行时链已经陆续放弃 Win7；
偏偏现场维护经常只能在老系统上做：工业设备、老 ERP / MES、隔离内网、不允许升级的业务机、
还在跑的 Server 2008 R2。

WinAgent 换了一条路：**.NET Framework 4.7.2 + WPF/WinForms，单个 x64 程序，xcopy 即可部署**。
它不是「顺便兼容老系统」，而是**为老系统维护而设计**——工具、技能、审批与回滚都围绕
「在现场把机器修好」组织；写代码是顺手能力，不是主要用途。

| | 现代 agent 工具链 | WinAgent |
|---|---|---|
| Win7 SP1 / Server 2008 R2 SP1 | 多数已不支持 | ✅ 原生支持 |
| 运行时依赖 | Node / Electron / 新版 Python | 仅 .NET Framework 4.7.2 |
| 部署方式 | 安装包 / 包管理器 / 容器 | xcopy 一个目录 |
| 系统维护能力 | 通常没有 | 15 个 `os_*` 工具 + 11 个维护技能 |
| 写操作控制 | 视实现而定 | 逐次审批 + 文件快照回滚 |
| 代码编辑 | ✅ | ✅（次要用途） |

## 主要用途：系统维护

内置 11 个 Windows 维护技能，按现场问题自动选用，也可以用 `/` 手动挂载：

| 现场问题 | 技能（配合的工具） |
|---|---|
| 电脑慢、卡、弹窗、流氓软件 | `win-junk-audit` + `os_processes` / `os_startup` / `os_services` |
| 蓝屏、死机、自动重启 | `win-bsod-analysis` + `os_eventlog` / `os_drivers_problem` |
| 开机慢、启动项异常 | `win-boot-triage` + `os_startup` / `os_services` |
| C 盘满、空间不足 | `win-disk-space` + `os_disks` |
| 上不了网、DNS / 代理异常 | `win-network-repair` + `os_network` |
| Windows Update 失败 / 卡住 | `win-update-repair` + `os_hotfixes` |
| HTTPS 连不上、证书 / TLS 错误 | `win-tls-roots-fix`（Win7 专用修复路径） |
| 睡眠失效、自动唤醒、掉电快 | `win-power-sleep` |
| 安全基线自查 | `win-security-check` |
| 不知道从哪查起 | `win-health-check`（综合体检，默认入口） |

需要改注册表、装服务、建计划任务或创建还原点时，`os_reg_write` / `os_service_set` / `os_task` /
`os_restore_point` 会先弹审批卡，显示目标与完整参数；文件类改动每轮有快照，可查看 diff 并回滚。

## 顺手的代码能力

系统维护之外，同一套工具也能直接用来改代码、写脚本、看日志：

- **文件**：`fs_grep` / `fs_glob` / `fs_read_file` / `fs_edit_file` / `fs_write_file` / `fs_delete` / `fs_mkdir`，
  编辑卡显示行级 `+N/−N`。
- **命令与终端**：`run_command`；终端支持 ConPTY（Win10+）、winpty（Win7+）、console 回退，多页签。
- **长任务**：`bg_run` / `bg_kill` 后台进程；`todo_write` 维护清单。
- **Git**：`git_status` / `git_diff` / `git_log`。
- **拆解任务**：`depute_exploration` 子智能体，同轮最多并行 3 个。
- **联网**：`web_search` / `web_fetch`；外部工具可经 MCP（stdio / HTTP-SSE）接入。

## 工作方式

- **项目即目录**：激活项目决定新会话归属、文件工具与命令的默认工作目录。
- **会话**：按项目分组，存在本地 SQLite；支持标题搜索、按轮次分页、附件与图片消息。
- **权限分级**：`read-only`（只读）、`workspace-write`（限工作区写）、`auto-edit`（自动改文件）、
  `auto`（自动）。写操作逐次审批，审批卡显示目标与完整参数。
- **围栏**：文件写入必须落在当前工作目录内，且不得进入应用数据目录；路径比较前做规范化，
  防止 8.3 短名与 junction 绕过。
- **诚实的快照边界**：只覆盖 `fs_write_file` / `fs_edit_file` / `fs_delete` 触及的文件；
  `run_command` 与外部进程的改动不在快照内，界面会如实说明。

## 模型与协议

模型在「设置 → 模型」里自行添加，不预置任何 ApiKey。

| 项 | 说明 |
|---|---|
| 引擎 | `pi`（默认，PiAiCs）；`legacy`（内置客户端，逃生舱） |
| 协议 | OpenAI 兼容、Anthropic Messages、OpenAI Responses |
| 每模型可配 | 名称、ModelId、BaseUrl、ApiKey、上下文窗口、最大输出、思考档位、启用状态 |
| 供应商插件 | 已启用插件可以接管特定供应商（如 commandcode），插件故障时显式报错，不静默回落 |

PiAiCs 已作为内置 dll 随仓库提供，公开检出后可直接编译；如需联调其源码，把 PiAiCs 检出到
**同级目录**，构建会自动改用工程引用。

## 工具与能力

| 组 | 工具 |
|---|---|
| Windows 系统 | `os_sysinfo` `os_disks` `os_eventlog` `os_services` `os_startup` `os_hotfixes` `os_network` `os_processes` `os_programs` `os_drivers_problem` `os_reboot_pending` `os_reg_write` `os_service_set` `os_task` `os_restore_point` |
| 文件 | `fs_read_file` `fs_write_file` `fs_edit_file` `fs_delete` `fs_mkdir` `fs_list_dir` `fs_glob` `fs_grep` `fs_search` |
| 命令 / 进程 | `run_command` `bg_run` `bg_kill` `term_send` |
| Git | `git_status` `git_diff` `git_log` |
| 记忆 / 待办 | `memory_write` `todo_write` |
| 会话 | `search_sessions` `read_session` |
| 联网 | `web_search` `web_fetch` |
| 派发 / 插件 | `depute_exploration` `read_skill_text`；MCP 工具以 `mcp__<server>__<tool>` 注入 |
| SQL（插件） | `sql_query` `sql_get_state` `sql_editor_read` `sql_edit_editor` `sql_set_editor` `sql_execute` `sql_explain_plan` `sql_plan_read` `sql_plan_history` `sql_dependencies` `sql_object_detail` `sql_modules` `sql_search_objects` `sql_result_read` `sql_result_page` `sql_tab_new` `sql_tab_close` `sql_tab_save` `sql_reconnect` |

## 构建

**开发环境**：Windows + Visual Studio 2017 以上（MSBuild / vstest）+ .NET Framework 4.7.2 目标包，x64。

仓库根目录的 `build.cmd` 是唯一入口：

```bat
build.cmd             :: 编 Debug 宿主（默认）
build.cmd release     :: 编 Release 宿主
build.cmd test        :: 编 Release 测试工程并跑全部单测
build.cmd plugins     :: 编两个插件并铺进 bin\Debug\plugins\
build.cmd all         :: Debug 宿主 + 插件 + 单测
build.cmd run         :: 编 Debug 宿主并启动
build.cmd deploy      :: 只做「运行中产物让位 + 从 obj 补拷」
build.cmd clean       :: 清理编译产物
```

- 宿主开着也能编：脚本会把 `bin\Debug` 里被占用的 exe / dll 改名为 `*.prev` 让位，下次启动即新版。
- 任何模式后加 `-v` 显示编译器警告；完整日志在 `tmp\build\`。
- 产物：`src\WinAgent\bin\Debug\WinAgent.exe`。

手工编译等价于：

```bash
msbuild WinAgent.sln -t:Build -p:Configuration=Debug
# 强制使用内置 PiAiCs dll（不依赖同级工程）：
msbuild WinAgent.sln -t:Build -p:Configuration=Debug -p:UseVendoredPiAiCs=true
```

**部署到 Win7 SP1 / Server 2008 R2 SP1**：.NET Framework ≥ 4.7.2；启用 TLS 1.2（必要时补
KB3140245 并更新根证书）；xcopy `bin` 目录即可（x64 程序，32 位系统不可运行；部署时可排除 `*.pdb`）。
落地自检：`WinAgent.exe --smoke`（无头）或 `--guitest`（开窗跑一轮）。

## 配置与数据

| 路径 | 内容 |
|---|---|
| `%AppData%\WinAgent\config.json` | 模型表、项目列表、权限与界面偏好、MCP 配置 |
| `%AppData%\WinAgent\conversations.db` | 会话与消息（SQLite） |
| `%AppData%\WinAgent\checkpoints\` | 每轮文件快照，用于 diff / 回滚 |
| `%AppData%\WinAgent\sqlpane\` | SQL 页签、连接与设置 |
| `%AppData%\WinAgent\skills\`、`attachments\`、`logs\` | 全局技能、附件、日志 |
| `%LocalAppData%\WinAgent\` | 插件影子缓存、终端引导脚本 |
| `<项目>\.winagent\memory.md` | 项目级记忆，随仓库走 |

首次启动时模型列表为空，需要自己在设置里添加；已有配置只补缺、不覆盖。
界面语言支持中文 / English，主题支持明亮 / 暗色预设。

## 插件

插件是一个目录：`plugin.json` + 程序集 + 依赖。清单声明 `id`、`version`、`contract_major`、
`assembly`、权限与供应商提示；契约程序集为 `WinAgent.Plugins.Abstractions`。

- 内置插件：`sql`（SQL Server 工作台，**发布版默认禁用**，在 设置 → 插件 中手动启用）、`commandcode`（把模型请求接到自定义网关，并按目标服务的
  客户端约定封装，便于路由与配额）。
- 插件模板：见 **[plugin-template/](plugin-template/)**，自带契约引用与 Echo 示例，不依赖宿主源码树。
- 插件运行前会做夹具校验；插件故障不会拖垮宿主，已启用但认领失败的供应商会显式报错，不会静默错路由。

## 安全模型

- **默认最小权限**：权限从只读起步，写操作逐次审批；审批卡显示目标、路径与完整参数。
- **路径围栏**：文件写入限制在当前工作目录内，应用数据目录为禁区。
- **凭据脱敏**：日志与工具结果中的 `Password=…` / `Pwd=…` 片段会被替换；API Key 只保存在本机配置。
- **本地优先**：没有遥测；数据只落在本机。网络请求只发往你配置的模型、搜索 / 抓取服务与 MCP 服务。
- **可回滚**：文件类改动每轮有快照；`run_command` 与外部程序的副作用不在快照内。

## 无头与自检

```bat
WinAgent.exe --run "检查这台机器的磁盘、事件日志和待重启状态" --mode read-only
WinAgent.exe --smoke          :: 无头自检
WinAgent.exe --guitest        :: 开窗跑一轮真实对话 + 设置窗
WinAgent.exe --prompttest     :: 打印系统提示词
```

## 参与贡献

采用 **fork + Pull Request**：任何人可以 fork 后提交 PR，`main` 由维护者审核合并。
提交前请确保 `build.cmd all` 全绿（宿主 + 插件 + 全部单测），并且不要提交真实数据库连接串、
客户数据、内网地址或个人路径。详细约定见 [CONTRIBUTING.md](CONTRIBUTING.md)。

## 关键词

Windows 7 运维、老系统维护、系统体检、蓝屏排查、磁盘清理、Windows Update 修复、legacy Windows agent。

## 许可

[MIT](LICENSE) © 2026 cloudmusing。

第三方组件（winpty、SQLite、Jint、Markdig、PiAiCs 等）遵循其各自发行物的许可证；
PiAiCs 的许可见 `src/WinAgent/lib/PiAiCs.LICENSE`。

<div align="center">

# WinAgent

English | [中文](README.md)

**A local ops agent for old Windows: runs natively on Win7 SP1 / Server 2008 R2 SP1. Health checks, triage, cleanup and repair — and it can edit code too.**

[![License](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Windows 7 SP1 / Server 2008 R2 SP1 · Windows 10 / 11 · .NET Framework 4.7.2 · x64

[What it is](#what-it-is) · [Screenshots](#screenshots) · [Why it exists](#why-it-exists) · [System maintenance](#primary-use-system-maintenance) · [Coding](#coding-when-needed) · [How it works](#how-it-works) · [Models](#models-and-protocols) · [Tools](#tools-and-capabilities) · [Build](#build) · [Data](#configuration-and-data) · [Plugins](#plugins) · [Security](#security-model) · [Contributing](#contributing)

</div>

## What it is

WinAgent is a local, GUI-based agent harness whose **primary job is Windows system maintenance**:
health checks, triage, cleanup, repair, controlled writes and rollback. Code editing and command
execution are capabilities it happens to have, not the main purpose.

It has no Node / Python / Electron dependency — it runs directly on .NET Framework 4.7.2, so it works
on older systems such as **Win7 SP1 / Server 2008 R2 SP1**, as well as Windows 10 and 11.

The window is organized around **projects = directories**:

1. **Left sidebar**: projects and sessions with search, pinning and archiving; the “+” button starts a
   new session in the active project.
2. **Chat stream**: streaming output, thinking blocks, tool cards (arguments / result / duration) and
   edit cards with line-level `+N/−N`.
3. **Trace tab**: user input → thinking → every tool call → errors → turn summary, appended live and
   rebuilt from history.
4. **Composer**: Enter to send; `+` to quote files and skills; `@` for project file completion; `/` for
   the skill and command palette; pasted images and attachments are supported.
5. **Work folding**: a finalized turn collapses its intermediate steps into a single
   “worked for Xm Ys” line, leaving only the final answer.

## Screenshots

![WinAgent main window: projects, sessions and the final health-check summary](assets/screenshots/main.png)

*Main window: only the final answer remains after a turn; below is the same turn with its work process expanded.*

![Expanded work process: thinking, os_disks/os_startup/os_eventlog/os_hotfixes calls and the final summary](assets/screenshots/tool-loop.png)

## Why it exists

Modern agent tooling is built almost entirely on Node / Electron / recent Python — and that runtime
chain has been dropping Windows 7 for years. Yet field maintenance often has to happen on exactly
those old machines: industrial equipment, legacy ERP / MES, air-gapped networks, business boxes that
cannot be upgraded, and Server 2008 R2 still in service.

WinAgent takes a different path: **.NET Framework 4.7.2 + WPF/WinForms, one x64 executable,
deployable by xcopy**. It is not “legacy-compatible as an afterthought” — it is **designed for
maintaining old systems**: the tools, skills, approvals and rollback all revolve around fixing a
machine on site. Coding is a capability it happens to have, not the main purpose.

| | Modern agent toolchains | WinAgent |
|---|---|---|
| Win7 SP1 / Server 2008 R2 SP1 | mostly unsupported | ✅ native |
| Runtime dependencies | Node / Electron / modern Python | .NET Framework 4.7.2 only |
| Deployment | installers / package managers / containers | xcopy one directory |
| System maintenance | usually absent | 15 `os_*` tools + 11 maintenance skills |
| Write control | varies | per-action approval + file snapshot rollback |
| Code editing | ✅ | ✅ (secondary) |

## Primary use: system maintenance

Eleven built-in Windows maintenance skills are selected automatically from the symptoms, or attached
manually with `/`:

| Symptom on site | Skill (with tools) |
|---|---|
| Slow PC, pop-ups, junk software | `win-junk-audit` + `os_processes` / `os_startup` / `os_services` |
| BSOD, freezes, spontaneous reboots | `win-bsod-analysis` + `os_eventlog` / `os_drivers_problem` |
| Slow boot, abnormal startup items | `win-boot-triage` + `os_startup` / `os_services` |
| Full C: drive | `win-disk-space` + `os_disks` |
| No network, DNS / proxy problems | `win-network-repair` + `os_network` |
| Windows Update fails or hangs | `win-update-repair` + `os_hotfixes` |
| HTTPS fails, certificate / TLS errors | `win-tls-roots-fix` (Win7-specific repair path) |
| Sleep broken, wakes by itself, fast battery drain | `win-power-sleep` |
| Security baseline self-check | `win-security-check` |
| No idea where to start | `win-health-check` (overall check, default entry) |

Writes such as registry edits, service changes, scheduled tasks or restore points go through approval
cards first (`os_reg_write` / `os_service_set` / `os_task` / `os_restore_point`) that show the target
and full arguments. File changes are snapshotted per turn with diffs and rollback.

## Coding when needed

Beyond maintenance, the same toolset edits code, writes scripts and reads logs:

- **Files**: `fs_grep` / `fs_glob` / `fs_read_file` / `fs_edit_file` / `fs_write_file` / `fs_delete` /
  `fs_mkdir`, with line-level `+N/−N` edit cards.
- **Commands and terminal**: `run_command`; terminal with ConPTY (Win10+), winpty (Win7+) or console
  fallback, multi-tab.
- **Long tasks**: `bg_run` / `bg_kill` background processes; `todo_write` for task lists.
- **Git**: `git_status` / `git_diff` / `git_log`.
- **Delegation**: `depute_exploration` subagents, up to 3 in parallel per turn.
- **Web**: `web_search` / `web_fetch`; external tools via MCP (stdio / HTTP-SSE).

## How it works

- **A project is a directory**: the active project determines session ownership and the default working
  directory for file tools and commands.
- **Sessions**: grouped by project and stored in local SQLite; title search, turn paging, attachments
  and image messages.
- **Permission levels**: `read-only`, `workspace-write`, `auto-edit` and `auto`. Writes require
  per-action approval, and the card shows the target and full arguments.
- **Fencing**: file writes must stay inside the current working directory and must not enter the
  application data directory; paths are normalized before comparison to defeat 8.3 short names and
  junctions.
- **Honest snapshot boundary**: only files touched by `fs_write_file` / `fs_edit_file` / `fs_delete` are
  snapshotted. Changes made by `run_command` or external processes are not covered, and the UI says so.

## Models and protocols

Add models yourself under **Settings → Models**; no API key is bundled.

| Item | Details |
|---|---|
| Engine | `pi` (default, PiAiCs) or `legacy` (built-in clients, escape hatch) |
| Protocols | OpenAI-compatible, Anthropic Messages, OpenAI Responses |
| Per model | Name, ModelId, BaseUrl, ApiKey, context window, max output, thinking level, enabled flag |
| Provider plugins | Enabled plugins may claim a provider (e.g. commandcode); plugin failures are reported explicitly and never silently fall back |

PiAiCs ships as a bundled DLL, so a fresh checkout builds out of the box. To work on PiAiCs sources,
check it out in a **sibling directory** and the build switches to a `ProjectReference` automatically.

## Tools and capabilities

| Group | Tools |
|---|---|
| Windows system | `os_sysinfo` `os_disks` `os_eventlog` `os_services` `os_startup` `os_hotfixes` `os_network` `os_processes` `os_programs` `os_drivers_problem` `os_reboot_pending` `os_reg_write` `os_service_set` `os_task` `os_restore_point` |
| Files | `fs_read_file` `fs_write_file` `fs_edit_file` `fs_delete` `fs_mkdir` `fs_list_dir` `fs_glob` `fs_grep` `fs_search` |
| Commands / processes | `run_command` `bg_run` `bg_kill` `term_send` |
| Git | `git_status` `git_diff` `git_log` |
| Memory / todos | `memory_write` `todo_write` |
| Sessions | `search_sessions` `read_session` |
| Web | `web_search` `web_fetch` |
| Delegation / plugins | `depute_exploration` `read_skill_text`; MCP tools are exposed as `mcp__<server>__<tool>` |
| SQL (plugin) | `sql_query` `sql_get_state` `sql_editor_read` `sql_edit_editor` `sql_set_editor` `sql_execute` `sql_explain_plan` `sql_plan_read` `sql_plan_history` `sql_dependencies` `sql_object_detail` `sql_modules` `sql_search_objects` `sql_result_read` `sql_result_page` `sql_tab_new` `sql_tab_close` `sql_tab_save` `sql_reconnect` |

## Build

**Prerequisites**: Windows + Visual Studio 2017 or later (MSBuild / vstest) + the .NET Framework 4.7.2
targeting pack, x64.

`build.cmd` in the repository root is the only entry point:

```bat
build.cmd             :: Debug host (default)
build.cmd release     :: Release host
build.cmd test        :: Release test project + all unit tests
build.cmd plugins     :: build both plugins into bin\Debug\plugins\
build.cmd all         :: Debug host + plugins + tests
build.cmd run         :: build Debug host and launch it
build.cmd deploy      :: unlock running artifacts and copy from obj
build.cmd clean       :: clean build outputs
```

- You can build while the host is running: the script renames locked exe/dll files in `bin\Debug` to
  `*.prev` so the new build can land; the next launch picks it up.
- Append `-v` to any mode to show compiler warnings; full logs go to `tmp\build\`.
- Output: `src\WinAgent\bin\Debug\WinAgent.exe`.

Equivalent manual build:

```bash
msbuild WinAgent.sln -t:Build -p:Configuration=Debug
# Force the bundled PiAiCs DLL (no sibling project required):
msbuild WinAgent.sln -t:Build -p:Configuration=Debug -p:UseVendoredPiAiCs=true
```

**Deploying to Win7 SP1 / Server 2008 R2 SP1**: .NET Framework ≥ 4.7.2; enable TLS 1.2 (apply
KB3140245 and update root certificates if needed); xcopy the `bin` directory (x64 only — 32-bit systems
cannot run it; exclude `*.pdb` when packaging). Smoke-test with `WinAgent.exe --smoke` (headless) or
`--guitest` (opens the window and runs a turn).

## Configuration and data

| Path | Contents |
|---|---|
| `%AppData%\WinAgent\config.json` | Model table, project list, permissions, UI preferences, MCP config |
| `%AppData%\WinAgent\conversations.db` | Sessions and messages (SQLite) |
| `%AppData%\WinAgent\checkpoints\` | Per-turn file snapshots for diff / rollback |
| `%AppData%\WinAgent\sqlpane\` | SQL tabs, connections and settings |
| `%AppData%\WinAgent\skills\`, `attachments\`, `logs\` | Global skills, attachments, logs |
| `%LocalAppData%\WinAgent\` | Plugin shadow cache and terminal bootstrap scripts |
| `<project>\.winagent\memory.md` | Per-project memory that travels with the repository |

The model list is empty on first launch; add models in Settings. Existing configuration is only
patched with missing keys, never overwritten. The UI supports Chinese / English and light / dark presets.

## Plugins

A plugin is a directory: `plugin.json` + assembly + dependencies. The manifest declares `id`, `version`,
`contract_major`, `assembly`, permissions and provider hints; the contract assembly is
`WinAgent.Plugins.Abstractions`.

- Built-in plugins: `sql` (SQL Server workbench; **disabled by default in release — enable it under Settings → Plugins**) and `commandcode` (routes model requests through a
  custom gateway and wraps them the way the target client expects, for routing and quotas).
- Plugin template: see **[plugin-template/](plugin-template/)** — it carries the contract references and
  an Echo example and does not need the host source tree.
- Plugins are fixture-validated before use; a faulty plugin never takes down the host, and a provider
  claimed by a broken plugin fails loudly instead of being silently re-routed.

## Security model

- **Least privilege by default**: permissions start read-only; writes require per-action approval,
  and the approval card shows the target, path and full arguments.
- **Path fencing**: file writes are confined to the current working directory; the application data
  directory is off limits.
- **Credential redaction**: `Password=…` / `Pwd=…` fragments in logs and tool results are masked; API
  keys live only in the local configuration.
- **Local first**: no telemetry; data stays on the machine. Network requests go only to the model,
  search / reader services and MCP servers you configure.
- **Rollback**: file changes are snapshotted per turn; side effects of `run_command` and external
  programs are outside the snapshot.

## Headless and self-checks

```bat
WinAgent.exe --run "check disks, event log and pending reboot on this machine" --mode read-only
WinAgent.exe --smoke          :: headless self-check
WinAgent.exe --guitest        :: open the window and run a real turn + settings window
WinAgent.exe --prompttest     :: print the system prompt
```

## Contributing

We use **fork + Pull Request**: fork the repository, make changes on a branch and open a PR; `main` is
merged by the maintainer after review. Before submitting, make sure `build.cmd all` is green (host +
plugins + all unit tests), and never commit real connection strings, customer data, internal hostnames
or personal paths. See [CONTRIBUTING.md](CONTRIBUTING.md) for details.

## License

[MIT](LICENSE) © 2026 cloudmusing.

Third-party components (winpty, SQLite, Jint, Markdig, PiAiCs and others) keep their own licenses;
the PiAiCs license is at `src/WinAgent/lib/PiAiCs.LICENSE`.

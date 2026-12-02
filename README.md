# AI Engine Tools

A Claude Code framework (plugins, skills, agents, path rules and deterministic hooks) plus a Windows app, worker and
CLI that keep every registered project on the same versioned setup, audit them and track what is still open.

![Overview page of the desktop app in dark mode: project count, P1 pending items, average health, project list and recent activity](docs/images/overview-dark.png)

## What it does

- **One framework, many projects.** 11 plugins with 73 skills, 50 agents and 17 path rules. Each project gets only
  what its profile and detected stack need (a .NET API does not load React rules), so the starting context stays small.
- **Versioned sync.** The framework is published to a preview channel, promoted to stable and synced to every project
  with a backup. A file you edited in a project is kept, not overwritten. Rollback works per project or globally.
- **Guardrails that do not depend on the model.** A Node hook blocks force push, recursive deletes, deploys, secret
  reads and privileged installs until you reply `APPROVE` in the session. Another hook stops Claude from finishing
  when code was edited and no build, test or lint ran afterwards, unless the answer says "NOT RUN" with a reason.
- **Audits with evidence.** Incremental or deep audits per project (security, tests, dependencies, architecture,
  docs, performance) with a health score; findings become items in the project's `PENDING.md`.
- **Usage and context.** Reads Claude Code transcripts to show tokens, sessions, theoretical cost and what fills
  the initial context (skills, MCP tools), so you can cut what is not used.
- **Desktop app.** Overview, projects, pending items, audits, approvals, a framework browser with editor and
  validation, usage and settings. English and Portuguese, dark and light themes.

![Pending page in light mode: items filtered by project and priority, with problem, evidence and a resolve form](docs/images/pending-light.png)

## Quick start

Requirements: Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/download), Node.js 20+, Git and
[Claude Code](https://docs.anthropic.com/en/docs/claude-code).

```powershell
git clone https://github.com/luangrezende/ai-engine-tools.git
cd ai-engine-tools
run.cmd                                    # builds app, worker and CLI into artifacts\app and opens the app
artifacts\app\aet.exe release              # publishes the framework to the preview channel
artifacts\app\aet.exe promote 1.0.0        # promotes it to stable
artifacts\app\aet.exe bootstrap --dry-run  # shows what changes in your Claude Code setup; run again without --dry-run
artifacts\app\aet.exe init C:\src\my-api   # registers a project, detects the stack and syncs it
```

Open Claude Code in `C:\src\my-api`: the plugins, path rules and hooks are active. `installer\install.ps1` does a
per-user install (no administrator) with a Start menu shortcut and, optionally, the worker at Windows startup.

## How it works

```mermaid
flowchart LR
  F["framework/<br/>plugins, rules, profiles, hooks"] -->|aet release| P[preview channel]
  P -->|aet promote| S[stable channel]
  S -->|aet sync| A["project A<br/>.claude/ + CLAUDE.md block"]
  S -->|aet sync| B["project B"]
  W[worker] -->|scheduled sync check, audits, usage| A
  W --> B
  A -->|PENDING.md, metrics| H[(SQLite hub)]
  B --> H
  H --> D[desktop app and aet CLI]
```

- **Profiles** (`framework/profiles/*.json`) map a stack to plugins, rules and MCP servers. Sync writes only the
  managed parts of a project (`.claude/rules/ai-engine/`, `.claude/settings.json` plugins, a marked block in
  `CLAUDE.md`) and records a hash per file, so local edits are detected and kept.
- **Hooks** are plain Node scripts with no dependencies (`framework/plugins/engineering-core/hooks`). The guard
  decides from the command text alone; an approval is valid once, for that exact action, for 15 minutes.
- **The worker** is a per-user background process with a SQLite queue (WAL, leases), so a job interrupted by a
  restart goes back to the queue. It backs off when the machine is busy.
- **Secrets** for MCP servers are stored with Windows DPAPI and passed only to the server's child process
  (`aet mcp run`); they never go into settings files or logs.

More detail: [architecture](docs/ARCHITECTURE.md), [sync](docs/SYNC.md), [hooks](docs/HOOKS.md),
[security](docs/SECURITY.md), [audits](docs/AUDITS.md), [MCP](docs/MCP.md), [installation](docs/INSTALLATION.md),
[troubleshooting](docs/TROUBLESHOOTING.md).

![Framework page in dark mode: skill list with plugin and trigger type, the selected skill in the editor and its status in the project](docs/images/framework-dark.png)

## Configuration

All environment variables are optional.

| Variable | Default | Effect |
|---|---|---|
| `AIET_HOME` | `%LOCALAPPDATA%\AIEngineTools` | Hub data folder (database, logs, settings, project catalog). A custom value also gives the worker its own pipe and mutex, so a test sandbox never talks to the real worker. |
| `AIET_REPO` | `repository` in `settings.json`, else searched from the executable and the current folder | Path of this repository's clone. |
| `AIET_CLAUDE_BIN` | `claude` | Claude Code executable used for plugins and diagnostics. |
| `AIET_NO_WORKER` | empty | `1` keeps the desktop app from starting the worker. |

## Project structure

| Folder | Contents |
|---|---|
| `framework/` | The marketplace: plugins, path rules, profiles, policies, MCP catalog, templates |
| `src/AIEngineTools.Core` | Pure rules: stack detection, profiles, pending file format, health score, schedule |
| `src/AIEngineTools.Application` | Engine: registry, sync, releases, audits, scheduler, usage, bootstrap |
| `src/AIEngineTools.Infrastructure` | SQLite, processes, resource monitor, DPAPI, named-pipe IPC, notifications |
| `src/AIEngineTools.Worker`, `Cli`, `Desktop` | Background worker, `aet`, Avalonia app |
| `installer/` | Per-user install and uninstall |
| `tests/` | xUnit (unit, integration, security, architecture) and headless rendering of every desktop page |

## What it does not do

- Windows only: the worker, DPAPI, notifications and the installer use Windows APIs. The framework itself is plain
  files and works in Claude Code on any OS, but sync and audits need the tools.
- The guard reads commands, not intent. It can ask for approval on a safe command (see [PENDING.md](PENDING.md)) and
  it is not a sandbox: it complements Claude Code permissions, it does not replace them.
- Audits are static checks plus the tools a stack already has (`dotnet list package --vulnerable`, `npm audit`);
  there is no SAST/DAST engine.

## Development

```powershell
dotnet build AIEngineTools.slnx
dotnet test AIEngineTools.slnx                                       # .NET tests and desktop render tests
node --test "framework/plugins/engineering-core/tests/*.test.mjs"    # hook tests
dotnet run --project src/AIEngineTools.Cli -- validate               # framework validation
```

A framework change bumps `VERSION`, every `plugin.json` and [CHANGELOG.md](CHANGELOG.md) together. Desktop text is
English through `Loc`; a Portuguese entry in `src/AIEngineTools.Desktop/Localization/pt-BR.json` is required
(a test fails otherwise).

## License

[MIT](LICENSE)

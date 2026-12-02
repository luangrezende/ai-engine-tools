# AI Engine Tools

[![CI](https://github.com/luangrezende/ai-engine-tools/actions/workflows/ci.yml/badge.svg)](https://github.com/luangrezende/ai-engine-tools/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Version](https://img.shields.io/github/v/tag/luangrezende/ai-engine-tools?label=version)](CHANGELOG.md)

A Claude Code framework (plugins, skills, agents, path rules and hooks) plus a Windows app and CLI that keep every
project on the same versioned setup, block risky commands until you approve them, and track what is still open.

![Overview page of the desktop app in dark mode: project count, P1 pending items, average health, project list and recent activity](docs/images/overview-dark.png)

## What it does

- **Shared framework:** 11 plugins with 73 skills, 50 agents and 17 path rules. Each project gets only what its stack
  needs: a .NET project starts a session with about 5.2k tokens of framework context.
- **Guard hook:** blocks force push, recursive deletes, deploys, secret reads and privileged installs until you reply
  `APPROVE` in the session. Plain Node, no dependencies, 39 ms per call.
- **Validation check:** stops Claude from finishing when code changed and no build, test or lint ran afterwards.
- **Versioned sync:** preview and stable channels, backups and rollback. Files you edited in a project are kept.
- **Desktop app:** projects, pending items, audits, approvals, usage and a skill editor. English and Portuguese, dark
  and light themes.

## Quick start

Requirements: Windows 10 or 11, [.NET 10 SDK](https://dotnet.microsoft.com/download), Node.js 20+, Git and
[Claude Code](https://docs.anthropic.com/en/docs/claude-code).

```powershell
git clone https://github.com/luangrezende/ai-engine-tools.git
cd ai-engine-tools
run.cmd                                    # builds into artifacts\app and opens the app
artifacts\app\aet.exe release              # publishes the framework to the preview channel
artifacts\app\aet.exe promote 1.0.0        # promotes it to stable
artifacts\app\aet.exe bootstrap --dry-run  # shows what would change in ~/.claude; run again without --dry-run
artifacts\app\aet.exe init C:\src\my-api   # registers a project and syncs it
```

Open Claude Code in `C:\src\my-api`: the plugins, path rules and hooks are active. For a per-user install with a Start
menu shortcut, run `installer\install.ps1`.

## How it works

```mermaid
flowchart LR
  F[framework/] -->|aet release| P[preview]
  P -->|aet promote| S[stable]
  S -->|aet sync| A[project A]
  S -->|aet sync| B[project B]
  A & B -->|PENDING.md, usage| H[(SQLite hub)]
  H --> D[app and aet CLI]
```

- **Profiles** map a stack to plugins and rules. Sync writes only managed parts (`.claude/rules/ai-engine/`, the plugin
  list in `.claude/settings.json`, a marked block in `CLAUDE.md`) and stores a hash per file to detect local edits.
- **The guard** decides from the command text. An approval comes only from your own message and is valid once, for
  that exact command, for 15 minutes.
- **The worker** runs scheduled sync checks, audits and usage collection from a SQLite queue that survives restarts.

Details: [architecture](docs/ARCHITECTURE.md), [sync](docs/SYNC.md), [hooks](docs/HOOKS.md),
[security](docs/SECURITY.md), [audits](docs/AUDITS.md), [MCP](docs/MCP.md), [performance](docs/PERFORMANCE.md),
[troubleshooting](docs/TROUBLESHOOTING.md).

## Configuration

All optional.

| Variable | Default | Effect |
|---|---|---|
| `AIET_HOME` | `%LOCALAPPDATA%\AIEngineTools` | Hub data: database, logs, settings, project catalog |
| `AIET_REPO` | found from the executable or current folder | Path of this repository |
| `AIET_CLAUDE_BIN` | `claude` | Claude Code executable |
| `AIET_NO_WORKER` | empty | `1` keeps the app from starting the worker |

## Project structure

```text
framework/     plugins, path rules, profiles, hooks, MCP catalog
src/           Core, Application, Infrastructure, Worker, Cli (aet), Desktop (Avalonia)
installer/     per-user install and uninstall
tests/         xUnit and headless rendering of every app page
docs/          architecture, sync, hooks, security and the rest
```

## What it does not do

- Windows only for the app, worker and CLI. The framework files work in Claude Code on any OS.
- The guard reads commands, not intent. It complements Claude Code permissions and can ask about a safe command
  (see [PENDING.md](PENDING.md)).
- Audits are static checks plus the stack's own tools (`dotnet list package --vulnerable`, `npm audit`), not SAST/DAST.

## Development

```powershell
dotnet build AIEngineTools.slnx
dotnet test AIEngineTools.slnx                                     # unit, integration and render tests
node --test "framework/plugins/engineering-core/tests/*.test.mjs"  # hook tests
dotnet run --project src/AIEngineTools.Cli -- validate             # framework validation
```

A framework change bumps `VERSION`, every `plugin.json` and [CHANGELOG.md](CHANGELOG.md) together. App text goes
through `Loc` and needs a Portuguese entry in `src/AIEngineTools.Desktop/Localization/pt-BR.json`.

## License

[MIT](LICENSE)

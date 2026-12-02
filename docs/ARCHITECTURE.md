# Architecture

```
Core (pure, net10.0) <- Application (engine + ports) <- Infrastructure (SQLite/Dapper, processes, DPAPI, IPC, monitor)
                                                     <- Worker (background, per user) · Cli (aet) · Desktop (Avalonia)
framework/ (Git, single source)  ->  immutable releases in %LOCALAPPDATA%\AIEngineTools\releases\<version>
                                 ->  channels (channels.json + one marketplace directory per channel)
                                 ->  projects (CLAUDE.md block, settings with plugins, path rules, manifest with hashes)
Claude Code: marketplace `ai-engine-tools` (directory) -> plugins enabled per project -> Node hooks of engineering-core
```

- **Operational state**: SQLite in WAL mode (`hub.db`): activity, project state, job queue (lease + idempotency key),
  schedule, audits and findings, health, performance samples, token usage, key/value.
- **Versioned resources**: Git (`framework/`). The project catalog (`projects.json`), the machine-local registry
  (`registry.local.json`: path roots and the per-machine enable/disable of each project, see `aet project disable/enable`)
  and the database live in the data directory (`%LOCALAPPDATA%\AIEngineTools`), outside Git. Schema: `registry/schema.json`.
- **Pending items**: each project's `PENDING.md` is the source of truth; the hub only indexes it and writes through a file
  lock. Lookup order: `PENDING.md`, `docs/PENDING.md`, `PENDENCIAS.md`, `docs/PENDENCIAS.md` (the last two are legacy names).
- **Worker**: ordinary user process (no service, no admin). Queue with a 3 h lease; an interrupted job returns to the
  queue. The schedule works in windows (`hourly/daily/weekly/monthly`) and a missed run executes once. A resource gate
  (CPU, RAM, GPU) defers heavy jobs. A failing job backs off exponentially, up to 2 h between retries.
- **IPC**: named pipe with `PipeOptions.CurrentUserOnly` (Ping, Status, Enqueue, Cancel, Wake).
- **Desktop**: Avalonia with MVVM (CommunityToolkit.Mvvm), tray icon. Long actions go to the worker; closing the window
  hides it in the tray.
- **Hooks**: dependency-free Node scripts that run on every tool call (about 60 ms startup). See [HOOKS.md](HOOKS.md).
- **Decisions**: .NET for the engine; Node only where Claude Code executes code on each call; no HTTP server, no
  container.

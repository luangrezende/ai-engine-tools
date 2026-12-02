# Audits

- `aet audit [--project id | --all] [--deep] [--security|--performance|--ux|--dependencies|--ai] [--no-fix] [--no-backlog]`.
- Incremental: per-file cache of size, timestamp and hash. Only changed files are scanned and findings for unchanged
  files are reused. Dependency checks run only when the manifest changed or 7 days have passed. `--deep` scans everything.
- Deterministic collectors: documentation and integration, secrets and credential files, quality (large files,
  TODO/FIXME, duplicates, CI), tests (file ratio), dependencies (`npm outdated/audit`, `dotnet list --outdated/--vulnerable`,
  `go list -m -u`), architecture (.NET: domain referencing an outer layer), Dockerfile, performance regression (history of
  `aet perf record`).
- UI/UX, accessibility and architecture/AI review come from agents that supply evidence (`aet audit import`). Without
  imported findings these categories are reported as NOT MEASURED.
- Finding classes: AUTO-FIX (applied in an isolated worktree only when the project's tests pass; never merged), BACKLOG
  (P1-P3 are written to the project's `PENDING.md`) and AUTHORIZATION (recorded; does not block the run).
- Health score: a penalty per finding inside each measured category; the weight of a category that does not apply is
  redistributed; unmeasured categories do not count; coverage below 50% produces no score.
- Related commands: `aet audit compare`, `aet audit retry <run-id>`, `aet audit runs`, `aet health`, `aet report`.

# Changelog

All notable changes to this project are listed here. Versions follow [Semantic Versioning](https://semver.org/);
the framework (`VERSION`, every `plugin.json` and the marketplace) and the .NET tools share one version.

## 1.0.0 — 2026-12-02

First public release.

### Framework (Claude Code marketplace)
- 11 plugins with 73 skills, 50 agents and 17 path rules. `engineering-core` holds the operating modes (auto, quick,
  deep, audit), review, QA, pending items and the framework skills; the other plugins cover backend, frontend,
  design, database, security, QA, DevOps, AI engineering and product work.
- 18 profiles (dotnet, react, python, desktop, infra and others). Each project gets only the plugins, rules and MCP
  servers its profile and detected stack need.
- Deterministic Node hooks with no dependencies: `guard` blocks critical operations (force push, recursive delete,
  deploy, secrets, privileged installs) until the owner replies APPROVE in the session; it also records metrics, runs
  the formatter and checks that a session does not claim "done" without running validation.
- MCP catalog with pinned versions and per-server risk; credentials stay in Windows DPAPI and reach only the child
  process (`aet mcp run`).

### Tools (.NET 10)
- `aet` CLI: register projects, sync them to a release channel (preview, stable) with backups and rollback,
  validate the framework, run incremental or deep audits with evidence, track pending items, usage and context
  efficiency. `--json` on every command.
- Worker: scheduled sync checks, audits, usage ingest and maintenance, with a SQLite queue that survives restarts.
- Desktop app (Avalonia): overview, projects, pending items, audits, approvals, framework browser and editor, usage
  and settings. English and Portuguese (Brazil), dark and light themes.

### Compatibility
- Pending items live in `PENDING.md`; a legacy `PENDENCIAS.md` is still read and keeps its Portuguese labels.
- `AUTORIZO` is accepted as an alias of `APPROVE`, and the Portuguese final-answer block is still recognized.

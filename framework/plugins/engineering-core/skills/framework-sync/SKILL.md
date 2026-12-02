---
name: framework-sync
description: "Syncs the project (or all of them) to the configured channel version, keeping local customizations. Use when the project is outdated or the owner asks to sync."
argument-hint: [--all | --project id] [--dry-run]
allowed-tools: Bash(aet *), Read
---

1. No argument: `aet sync --path .`; with `--all`: `aet sync`.
2. A project busy in another session is postponed (do not force without a reason).
3. A managed file edited locally is kept and listed.
4. Report the result in one line per project.

Validation: `aet sync --status` shows installed = target.

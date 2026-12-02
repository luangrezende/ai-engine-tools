---
name: framework-rollback
description: "Reverts a project's last sync, or the global channel, to the previous version. Use only when the owner asks to go back a version or when a sync broke the project."
argument-hint: --project id [--backup id] | --global
allowed-tools: Bash(aet *), Read
---

1. Project: `aet rollback --project <id>` restores the backup of the last sync (created files are removed).
2. Global: `aet rollback --global` moves the stable channel to the previous version; then `aet sync`.
3. Confirm with `aet sync --status`.

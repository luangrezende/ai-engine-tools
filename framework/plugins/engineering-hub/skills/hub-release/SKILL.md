---
name: hub-release
description: "Framework version release - validation, preview release with sandbox, promotion to stable and global rollback. Use only when the owner asks to publish a framework version."
argument-hint: [promote <version> | rollback]
allowed-tools: Bash(aet *), Read
---

1. Bump `VERSION`, the plugin.json versions and the CHANGELOG; `aet validate`.
2. `aet release` (preview: validation + hook tests + idempotent sandbox).
3. `aet sync --dry-run`, then `aet promote <version>`.
4. On a problem: `aet rollback --global` and `aet sync`.

---
name: framework-init
description: "Registers the current project in AI Engine Tools and applies the resources that match the detected stack. Use when the owner asks to install or enable the framework in a project that is not registered yet."
argument-hint: [folder] [--profile a,b]
allowed-tools: Bash(aet *), Read
---

Connects the project to the hub once; after that it gets everything through sync.

1. Run `aet init $ARGUMENTS` at the project root (current folder if empty).
2. Read the output: detected profiles, files created (CLAUDE.md with the managed block, `.claude/settings.json`, path rules, PENDING.md, .gitignore).
3. Confirm with `aet sync --status` that the project shows as synced.
4. Professional/confidential project: use `--confidentiality professional` (local-only record).

Validation: `aet sync --project <id> --dry-run` lists no changes after init.

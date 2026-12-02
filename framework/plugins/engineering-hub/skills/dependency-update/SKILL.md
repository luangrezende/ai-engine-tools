---
name: dependency-update
description: "Safe dependency updates and modernization - patch/minor in a worktree with tests, breaking-change analysis for majors. Use when the owner asks for package updates or an audit flags an outdated or vulnerable package."
argument-hint: --project id
allowed-tools: Bash(aet *), Read
---

1. `aet audit --project <id> --dependencies --no-fix` for the real list.
2. Patch/minor: `aet project set <id> audit.autoUpdate patch` + `audit.autoFix worktree` and `commands.test`; run the audit (applies in a worktree, tests, does not merge).
3. Major or deprecated framework: delegate the breaking-change analysis to `dependency-maintainer` and record BACKLOG.

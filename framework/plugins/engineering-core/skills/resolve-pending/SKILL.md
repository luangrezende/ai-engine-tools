---
name: resolve-pending
description: "Resolves a pending item: fixes it, validates and marks it resolved with evidence. Use when the owner asks to resolve pending items or when one can be closed quickly."
argument-hint: PEND-NNN
allowed-tools: Bash(aet *), Read
---

1. Read the item ($ARGUMENTS) and confirm it still applies in the code.
2. Fix it as a normal task (with tests).
3. `aet pending resolve --project <id> $ARGUMENTS --evidence "<command/test/commit>"`.

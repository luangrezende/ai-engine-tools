---
name: pending
description: "Records an out-of-scope pending item in PENDING.md with safe writes and deduplication. Use when you find something out of scope that cannot be fixed quickly."
argument-hint: --title t --priority P1..P4 --local l --problem p
allowed-tools: Bash(aet *), Read
---

`aet pending add --project <id> --title "..." --priority P3 --local "file" --problem "..." --evidence "..." --origin "task X"`.
With no registered project, edit PENDING.md in the framework format (### PEND-NNN — Title). A duplicate is updated, not repeated.

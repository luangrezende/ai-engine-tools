---
name: hub-sync
description: "Global sync of all registered projects with their channels. Use when the owner asks to sync all projects."
argument-hint: [--dry-run]
allowed-tools: Bash(aet *), Read
---

`aet sync $ARGUMENTS`. Projects busy in another session are deferred; incompatible ones stay on the last version with a pending item recorded.

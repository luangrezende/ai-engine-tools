---
name: framework-update
description: "Updates the hub (optional git pull) and brings registered projects to the channel version. Use when the owner asks to update the framework or all projects."
argument-hint: [--pull]
allowed-tools: Bash(aet *), Read
---

1. `aet update $ARGUMENTS`.
2. If the output says VERSION has no stable release, publishing is `aet release` + `aet promote <version>` (release-manager step).
3. A skill/agent change applies in the next Claude Code session; do not interrupt a running session.

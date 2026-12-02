---
name: framework-doctor
description: "Diagnoses the installation: tools, framework, releases, Claude Code integration, context and worker. Use when an AI Engine Tools hook, plugin, sync or worker does not behave as expected."
allowed-tools: Bash(aet *), Read
---

Run `aet doctor`. For each FAIL/WARN, state the cause and the smallest action that fixes it. Do not change the user's configuration unless asked.

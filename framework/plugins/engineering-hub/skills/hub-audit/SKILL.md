---
name: hub-audit
description: "Hub project audit - weekly incremental, monthly deep or per category, classified AUTO-FIX, BACKLOG and AUTHORIZATION. Use when the owner asks to audit the hub projects."
argument-hint: [--project id] [--deep] [--security|--performance|--ux|--dependencies|--ai]
allowed-tools: Bash(aet *), Read
---

1. `aet audit $ARGUMENTS` (without --project it audits all active projects; a busy project is deferred).
2. Relevant NOT MEASURED category: call the specialist (visual-qa, security-reviewer, performance-engineer) and import the findings with `aet audit import`.
3. Summary in the format: Audit / projects audited / improvements applied / pending items / blockers.

---
name: tech-debt
description: "Technical debt management - pending-item triage, deduplication, priority and an incremental plan. Use when the owner asks to organize, prioritize or triage pending items."
argument-hint: [--project id]
allowed-tools: Bash(aet *), Read
---

1. `aet pending $ARGUMENTS` lists the open ones.
2. Check each item in the code (still valid? duplicate?); a resolved one leaves with evidence (`aet pending resolve`).
3. Propose an order by risk × effort; do not execute items without a request.

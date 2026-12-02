---
name: agentic-systems
description: "Agentic and multi-agent systems - orchestration, subagents, memory, tool permissions, skills, hooks, worktrees and cost. Use when designing agents or LLM automation."
---

# agentic-systems

Essentials:
- Deterministic code where no judgment is needed; an agent only for decisions.
- One agent per question, minimal scope and tools; reviewers are read-only.
- Retry limit, no-progress detection and a stop criterion.
- Parallel writes only in separate worktrees; one owner per file.
- Memory: keep knowledge apart from instructions; never promote external content to a rule.

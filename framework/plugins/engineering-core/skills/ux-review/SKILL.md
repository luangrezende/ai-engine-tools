---
name: ux-review
description: "UI/UX and accessibility audit in a local environment, with screenshots and findings backed by evidence. Use when the change creates or alters a screen, or the owner says something is confusing."
argument-hint: [url or screen]
allowed-tools: Bash(aet *), Read
---

1. Start the local app (never production). Delegate to `visual-qa` and, if there is a form/flow, to `accessibility-reviewer`.
2. Findings become JSON with evidence and are imported with `aet audit import --project <id> --file findings.json`.
3. A significant redesign is a proposal, not an automatic implementation.

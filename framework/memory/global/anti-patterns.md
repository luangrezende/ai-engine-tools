---
title: Observed anti-patterns
scope: global
type: anti-pattern
provenance: framework audit
validated: 2026-11-25
review-after: 2027-05-25
---

- Huge global rules copied into every repository: high fixed context cost and drift between copies.
- A lock that requires reading rule files in full before any edit: spends context with no proportional gain.
- A regex gate that blocks harmless commands (e.g. `[`, heredoc) in auto mode: friction with no real security.

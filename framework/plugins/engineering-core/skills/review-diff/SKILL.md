---
name: review-diff
description: "Reviews the current diff against the request and the Definition of Done before finishing. Use before the final summary of every non-trivial code change."
argument-hint: [base]
allowed-tools: Bash(aet *), Read
---

1. `git diff ${ARGUMENTS:-HEAD}` (filter generated files).
2. Check request × diff, tests run after the last edit, secrets, dead code, duplication.
3. High risk (money, security, data, concurrency): delegate to `final-reviewer`.
4. Output: blockers (fix now) and pending items (P1–P4).

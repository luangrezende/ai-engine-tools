---
name: perf-check
description: "Performance analysis with before and after measurement (backend, frontend or desktop). Use when something is slow or the change touches a hot path."
argument-hint: [metric]
allowed-tools: Bash(aet *), Read
---

1. Define the metric and measure the baseline; record it with `aet perf record --project <id> --metric <m> --value <v> --unit ms`.
2. Delegate to `performance-engineer` (backend/desktop) or `frontend-performance-engineer` (web).
3. Measure again under the same conditions; with no number, do not claim an improvement.

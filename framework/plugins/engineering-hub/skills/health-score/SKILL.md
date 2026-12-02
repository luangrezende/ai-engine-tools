---
name: health-score
description: "Project health score with coverage, trend and unmeasured categories. Use when asked about project health."
argument-hint: [--project id]
allowed-tools: Bash(aet *), Read
---

`aet health $ARGUMENTS`. NOT MEASURED never becomes a score; coverage below 30% produces no score.

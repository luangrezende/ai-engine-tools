---
name: regression-check
description: "Health and performance regression detection with historical evidence. Use after a relevant change to compare health and performance with history."
argument-hint: [--project id]
allowed-tools: Bash(aet *), Read
---

`aet health $ARGUMENTS` and `aet perf record`/history. A regression needs values and dates; an unmeasured category does not count.

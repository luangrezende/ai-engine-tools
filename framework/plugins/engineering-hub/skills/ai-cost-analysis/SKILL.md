---
name: ai-cost-analysis
description: "Analysis of AI tokens and cost per project and model, model comparison and caching/routing opportunities. Use when asked about spend, tokens or the cheapest model."
argument-hint: [--days 30]
allowed-tools: Bash(aet *), Read
---

1. `aet usage --ingest $ARGUMENTS` (measured from local Claude Code logs).
2. Theoretical cost only with configured prices; a subscription is not a real charge.
3. Model comparison: `ai-evaluation-specialist` with a fixed set (quality, cost, latency).

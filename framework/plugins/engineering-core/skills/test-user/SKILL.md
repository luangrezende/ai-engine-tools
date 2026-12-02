---
name: test-user
description: "Simulates a real user in a test environment with a fictional account and records difficulties as pending items. Use when a new screen or flow must be proven as a real user would use it."
argument-hint: [mission]
allowed-tools: Bash(aet *), Read
---

1. Confirm a local/test environment and fictional data; no paid service or real account.
2. Delegate to `real-user-simulator` with the mission ($ARGUMENTS).
3. Turn each concrete difficulty into a pending item with steps and a screenshot.

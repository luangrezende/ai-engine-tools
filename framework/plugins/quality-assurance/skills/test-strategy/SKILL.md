---
name: test-strategy
description: "Test strategy - unit, integration, E2E, API, performance, test data, failure scenarios, mutation and flaky tests. Use when deciding which tests a change needs."
---

# test-strategy

Essentials:
- List how the rule can fail; each way gets a test at the cheapest level that catches it.
- Unit tests for pure rules; integration for database/queue/HTTP; E2E only for critical flows.
- Test data created by the test itself and disposable.
- Flaky tests: investigate the cause (timing, order, network); blind retry is forbidden.
- Mutation testing only on critical core code, once the suite is already fast.

References (open only what you need):
- [failure scenarios](references/failure-scenarios.md)

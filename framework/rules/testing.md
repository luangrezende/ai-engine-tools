---
paths:
  - "**/*test*/**"
  - "**/*.test.*"
  - "**/*.spec.*"
  - "**/*Tests.cs"
  - "**/*_test.go"
  - "**/tests/**"
---

# Tests
- One behavior per test; the name says scenario and result.
- A new test must fail without the code it protects.
- No fixed sleep, no order dependence; a flaky test gets investigated.
- Never disable, skip or weaken a test to make it pass.

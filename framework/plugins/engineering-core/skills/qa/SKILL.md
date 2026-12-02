---
name: qa
description: "Runs the quality validation that fits the change: tests, lint, build and E2E when there is a screen. Use before declaring a code change done."
allowed-tools: Bash(aet *), Read
---

1. Find the commands in the project's CLAUDE.md (Commands) or the stack manifest.
2. Run lint/typecheck, affected tests and build. With a screen: E2E or a browser check (`e2e-test-specialist`).
3. Report PASS/FAIL/NOT RUN with the command for each.

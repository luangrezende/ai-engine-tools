---
name: engineering-practices
description: "General engineering practices: clean code, SOLID, KISS, YAGNI, refactoring, patterns, debugging and root cause, code review, technical debt, Git, TDD and spec-driven. Use when implementing, refactoring or reviewing code in any stack."
---

# Engineering practices

Essentials (always):
- Smallest change that solves it correctly; no abstraction for a single use; no preparing for a future nobody asked for.
- A name that explains; a function does one thing; handle an error where there is something to do about it.
- Bug: reproduce, find the cause, prove with a test that fails before and passes after.
- Comment only the non-obvious why; no history in the code.

References (open only the one the task uses):
- [Clean code, SOLID and refactoring](references/clean-code.md)
- [Debugging and root cause](references/debugging.md)
- [Code review](references/code-review.md)
- [Git and commits](references/git.md)
- [TDD and spec-driven](references/tdd-spec.md)

Validation: build and affected tests run after the last edit.

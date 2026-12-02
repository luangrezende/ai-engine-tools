# Clean code, SOLID and refactoring
- SRP: one reason to change per class/module; extract when the current change asks for it, not before.
- OCP/DIP with a limit: an interface only with 2+ real implementations or a test/infrastructure boundary.
- KISS/YAGNI: the simplest thing that passes the tests; make configurable only what really varies.
- Safe refactoring: green tests first, small steps, one kind of change per commit.
- Smells: long function, boolean parameter that changes behavior, real duplication (3rd occurrence), conditional on type.
- Useful patterns: Strategy (algorithm variation), Adapter (integration), Decorator (cross-cutting), Result (expected error).

---
name: typescript
description: "TypeScript: strict types, type modeling, narrowing, generics and project configuration. Use when writing or reviewing TypeScript."
---

# typescript

Essentials:
- strict: true; no new any (use unknown + narrowing).
- Domain types as discriminated unions instead of optional flags.
- Validate external data at runtime (schema) before trusting the type.
- satisfies to check an object without losing the literal.

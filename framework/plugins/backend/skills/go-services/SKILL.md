---
name: go-services
description: "Idiomatic Go: goroutines, channels, context, concurrency, pprof, testing, APIs and services. Use when writing or reviewing Go."
---

# go-services

Essentials:
- Every goroutine has an owner and ends via context; errgroup for groups.
- Wrap errors with %w and context; no panic in normal flow.
- Small interfaces on the consumer side.
- go test -race and go vet before finishing.

References (open only what you need):
- [concurrency](references/concurrency.md)
- [profiling testing](references/profiling-testing.md)

Validation: go vet clean and go test -race on the changed package.

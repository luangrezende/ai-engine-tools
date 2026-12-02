# Profiling and testing
- pprof (CPU, heap, goroutine) via net/http/pprof in dev; benchmarks with b.ReportAllocs.
- Table-driven tests; httptest for handlers; testcontainers-go for integration.

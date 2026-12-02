# .NET performance
- Measure first: BenchmarkDotNet (micro), dotnet-counters/trace (process), PerfView/dotMemory (memory).
- Allocation: Span/Memory, ArrayPool, StringBuilder; avoid LINQ in hot loops and boxing.
- GC: Server GC for services; prefer short-lived objects; avoid repeated LOH (> 85 KB) allocations.
- Thread pool: nothing blocking in async code (sync-over-async causes starvation).
- Native AOT: smaller startup and memory; requires code without dynamic reflection (source generators, JSON source gen).
- Regex: GeneratedRegex; JSON: System.Text.Json with source generation on hot paths.

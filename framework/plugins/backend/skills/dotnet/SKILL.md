---
name: dotnet
description: "Modern C# and .NET: ASP.NET Core, Minimal APIs, EF Core, LINQ, async and CancellationToken, DI, workers, architecture (Clean, Vertical Slice, DDD, CQRS), performance, testing and security. Use when writing or reviewing .NET code."
---

# dotnet

Essentials:
- Follow the repository's pattern; complex architecture only if the project already uses it or the problem demands it.
- async all the way to the edge; never .Result/.Wait(); pass the received CancellationToken on.
- Nullable and TreatWarningsAsErrors on; fix a new warning, don't suppress it.
- DI: Scoped for the unit of work, Singleton only without mutable state; no service locator.
- Validate at the edge; ProblemDetails for HTTP errors; no exceptions for expected flow.

References (open only what you need):
- [aspnetcore minimal apis](references/aspnetcore-minimal-apis.md)
- [efcore linq](references/efcore-linq.md)
- [architecture](references/architecture.md)
- [async di workers](references/async-di-workers.md)
- [performance](references/performance.md)
- [testing](references/testing.md)
- [resilience observability security](references/resilience-observability-security.md)

Validation: dotnet build with no new warnings and the affected tests passing.

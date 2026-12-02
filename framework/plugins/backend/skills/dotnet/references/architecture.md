# .NET architecture
- Simple (CRUD): single project with folders per feature; no generic repository over EF.
- Vertical Slice: request + handler + endpoint per use case; good for small teams.
- Clean Architecture: Domain with no dependencies; Application with ports; Infrastructure implements them. Use when there is rich business logic and several integrations.
- Tactical DDD (aggregates, value objects) only for a complex domain; CQRS only when reads and writes really diverge.
- Domain/Core never references Infrastructure (the hub audit flags it).

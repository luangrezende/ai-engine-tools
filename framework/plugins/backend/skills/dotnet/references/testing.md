# .NET testing
- xUnit: one behavior per test; the name states scenario and result.
- Integration with a real database via Testcontainers (Postgres/SQL Server) or SQLite in a temp file.
- WebApplicationFactory for API tests; replace only the external boundary.
- Time: TimeProvider/FakeTimeProvider; never Thread.Sleep in tests.

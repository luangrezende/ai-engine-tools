# EF Core and LINQ
- Reads: AsNoTracking and projection (Select) to a DTO; never load the whole entity to read 2 fields.
- N+1: Include/projection or a single query; enable SQL logging in dev to check.
- AsSplitQuery on graphs with several collections; keyset pagination on large lists.
- SaveChanges once per unit of work; explicit transaction only when there is more than one SaveChanges.
- Optimistic concurrency with rowversion/xmin on contended entities.
- Migrations: review the generated SQL (`dotnet ef migrations script`); concurrent index on large tables.
- Compiled queries only on a measured hot path.

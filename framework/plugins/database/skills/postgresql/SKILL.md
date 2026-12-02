---
name: postgresql
description: "PostgreSQL: indexes, EXPLAIN ANALYZE, transactions, isolation levels, locks, pooling, backup and restore. Use when modeling, querying or tuning PostgreSQL."
---

# postgresql

Essentials:
- EXPLAIN (ANALYZE, BUFFERS) only on a local database/copy; compare before and after.
- Index for the real filter + sort; partial/composite when the pattern calls for it; remove redundant ones.
- Short transactions; READ COMMITTED by default; SERIALIZABLE with retry when the rule requires it.
- Size the pool (PgBouncer/Npgsql); statement_timeout on user queries.
- Backups tested with a restore; never DROP/TRUNCATE in production without APPROVE.

References (open only what you need):
- [indexes plans](references/indexes-plans.md)
- [locks transactions](references/locks-transactions.md)

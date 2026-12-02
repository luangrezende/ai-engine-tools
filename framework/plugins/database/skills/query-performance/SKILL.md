---
name: query-performance
description: "Query performance: N+1, projection, pagination, indexes and cache, for any ORM or SQL. Use when a slow screen or endpoint depends on the database."
---

# query-performance

Essentials:
- Count queries per request (ORM log); turn N+1 into a single query or batch loading.
- Project only the columns used; keyset pagination on large lists.
- Measure the plan before and after; cache only for expensive, repeated reads, with invalidation.

# Indexes and plans
- Seq Scan on a large table with a selective filter = missing index.
- Column order in a composite: equality first, then range/sort.
- CREATE INDEX CONCURRENTLY in production; check for an invalid index afterwards.
- pg_stat_statements to find the costliest queries.

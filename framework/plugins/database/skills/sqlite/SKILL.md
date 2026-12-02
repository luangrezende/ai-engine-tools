---
name: sqlite
description: "SQLite in local apps: WAL, busy_timeout, transactions, migrations and cross-process concurrency. Use in a desktop app or CLI with SQLite."
---

# sqlite

Essentials:
- journal_mode=WAL and busy_timeout for multiple processes.
- Write inside a transaction; BEGIN IMMEDIATE when read-then-write must be atomic.
- Dates as UTC ISO so they compare as text; indexes on filter columns.

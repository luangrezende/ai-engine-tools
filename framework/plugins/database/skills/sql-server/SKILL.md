---
name: sql-server
description: "SQL Server: execution plans, indexes, isolation (RCSI), locks and maintenance. Use when working with SQL Server."
---

# sql-server

Essentials:
- Actual plan (SET STATISTICS IO, TIME ON) for comparison.
- READ_COMMITTED_SNAPSHOT to reduce read blocking.
- Indexes with INCLUDE to cover hot queries; avoid functions on WHERE columns.

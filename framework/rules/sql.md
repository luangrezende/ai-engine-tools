---
paths:
  - "**/*.sql"
  - "**/Migrations/**"
  - "**/migrations/**"
  - "**/prisma/schema.prisma"
---

# SQL and migrations
- A destructive migration needs an Approval needed block and a verified backup.
- Expand/contract; concurrent index on a large table; rollback tested on a copy.
- Parameterized queries; EXPLAIN only on a local database.

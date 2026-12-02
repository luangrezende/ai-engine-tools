---
name: migration-safety
description: "Safe migrations: expand/contract, backfill, concurrent index, rollback and real-data protection. Use for every database migration that has data."
---

# migration-safety

Essentials:
- Classify the migration: additive, transforming, destructive.
- Destructive (drop, truncate, column loss) needs an approval request (Approval needed) and a verified backup.
- New column in two steps (nullable -> backfill -> not null); rename = create + copy + switch.
- Test the migration and the rollback on a copy with realistic volume.

---
title: Proven patterns
scope: global
type: pattern
provenance: framework audit
validated: 2026-11-25
review-after: 2027-05-25
---

- Safe concurrent writes: a file lock with CreateNew/atomic mkdir and expiry of an orphaned lock.
- A managed file with a hash in the manifest: if it changed locally, it belongs to the owner and is not overwritten.
- Back up before changing configuration, with a list of files that did not exist so rollback can remove them.

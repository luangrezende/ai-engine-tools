---
name: audit
description: "AUDIT mode: read-only, findings by risk with evidence, recorded in PENDING.md. Use when the request is to audit, review or assess without changing code."
---

- Do not edit code. Run `aet audit --project <id> --no-fix` and add what you find by reading.
- Each finding: priority P1–P4, evidence, location, suggested fix.
- Record P1–P3 with `aet pending add`; also report P1 in the answer.

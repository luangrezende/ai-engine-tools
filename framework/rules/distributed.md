---
paths:
  - "**/*Consumer*"
  - "**/*Producer*"
  - "**/*Handler*"
  - "**/*Saga*"
  - "**/*Outbox*"
  - "**/messaging/**"
---

# Messaging
- Idempotent consumer; outbox to publish with the transaction; DLQ with an alert.
- Timeout, retry with backoff only for idempotent calls, trace id propagated.

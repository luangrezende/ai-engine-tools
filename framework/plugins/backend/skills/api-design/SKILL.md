---
name: api-design
description: "API and integration design: REST, errors, versioning, pagination, idempotency, webhooks and API security. Use when creating or changing an endpoint consumed by another system."
---

# api-design

Essentials:
- Plural resource names, correct HTTP verb, consistent status (201, 204, 409, 422).
- Errors as application/problem+json with type, title, detail and correlation id.
- Cursor pagination for large lists; explicit filters.
- POST with side effects accepts Idempotency-Key.
- Webhooks: HMAC signature, timestamp against replay, fast response, async processing.
- Breaking change = new version; compatible change = additive only.

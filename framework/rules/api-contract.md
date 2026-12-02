---
paths:
  - "**/*Controller*"
  - "**/*Endpoints*"
  - "**/routes/**"
  - "**/api/**"
  - "**/*.openapi.*"
  - "**/openapi*.json"
---

# API contract
- An incompatible change = a new version; errors in problem+json; Idempotency-Key on a POST with side effects.
- List the contract's consumers before changing it.

---
paths:
  - "**/*Tenant*"
  - "**/*tenant*"
  - "**/*Billing*"
  - "**/*billing*"
  - "**/*Subscription*"
---

# Multi-tenancy and billing
- Tenant resolved on the server; filter on every query; test for leakage between tenants.
- Idempotent payment webhook; plan limits enforced on the server.

---
paths:
  - "**/Dockerfile*"
  - "**/docker-compose*.yml"
  - "**/compose*.yml"
  - ".github/workflows/**"
  - "**/*.tf"
  - "**/k8s/**"
  - "**/charts/**"
---

# Containers, CI and IaC
- Pinned tag, non-root user, HEALTHCHECK.
- Actions pinned by SHA and minimal permissions.
- apply/deploy in a real environment only with APPROVE; plan/dry run first.

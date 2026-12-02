---
name: containers-ci
description: "Containers and CI/CD - Docker, Compose, Kubernetes and GitHub Actions with reproducible, secure builds. Use when touching a Dockerfile, compose file, manifest or workflow."
---

# containers-ci

Essentials:
- Base image with a pinned tag (or digest), multi-stage, non-root user, HEALTHCHECK.
- Compose for local dev with healthchecks and named volumes.
- Actions pinned by SHA; minimal permissions; secrets only via secrets.
- Dependency cache; a failing test blocks the merge.

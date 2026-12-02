# Supply chain and secrets
- Versioned lockfile; a single, mapped package source (nuget.config with packageSourceMapping).
- Pinned versions in CI, MCPs and GitHub Actions (by SHA).
- Secret scanner in pre-commit/CI; a leaked secret must be rotated, not just erased from history.

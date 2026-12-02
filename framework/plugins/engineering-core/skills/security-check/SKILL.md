---
name: security-check
description: "Security check of the change and the project: secrets, vulnerable dependencies and an OWASP review of the diff. Use when the change touches authentication, permissions, secrets, external input or dependencies."
allowed-tools: Bash(aet *), Read
---

1. `aet audit --project <id> --security --dependencies --no-fix`.
2. A diff that touches auth, permissions, personal data, upload, webhook or an LLM with external content: `security-reviewer`.
3. Secret found: do not reproduce the value; treat it as an APPROVAL (rotation) and P1.

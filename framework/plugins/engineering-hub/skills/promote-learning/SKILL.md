---
name: promote-learning
description: "Promotion of a sanitized project learning to the framework. Use only when the owner approves taking a learning to the framework."
argument-hint: <id>
allowed-tools: Bash(aet *), Read
---

1. `aet learn review <id>`; fix whatever sanitization rejects.
2. `aet learn promote <id> [--target framework/plugins/<p>/skills/<s>/references/<f>.md]`.
3. Publish with `aet release`; policies, hooks and permissions never change through this.

---
name: validate-external-skill
description: "Validation of an external skill, plugin or MCP before adopting it - origin, license, maintenance, permissions, supply chain and context cost. Use before installing a third-party skill, plugin or MCP."
argument-hint: <url or folder>
allowed-tools: Bash(aet *), Read
---

1. Read all content (SKILL.md, scripts, hooks) before copying anything.
2. Check a compatible license, last commit, maintainer, dependencies and requested permissions.
3. Run `aet validate` after copying to a test folder; a skill with a hook, binary or remote installer is rejected.
4. Record in `framework/mcp/catalog.json` or `docs/EXTERNAL.md` with a pinned version/commit.

# MCP

The verified catalog is `framework/mcp/catalog.json` (`aet mcp list`). Statuses: approved (may be enabled per project),
plugin (use the official plugin), optional, evaluate, rejected. Templates live in `framework/mcp/templates/`.

- approved: Playwright MCP 0.0.86 (`--isolated --headless`), Chrome DevTools MCP 1.14.0 (`--isolated --no-usage-statistics
  --no-performance-crux`), Microsoft Learn (remote, read-only).
- plugin: Context7 (official plugin).
- optional: GitHub (prefer `gh`; if used, minimal PAT and `--read-only`), Sentry (read-only tools), Figma, AWS docs,
  Discord (your own bot, built from an audited commit; see [MCP-DISCORD.md](MCP-DISCORD.md)).
- evaluate: Postgres MCP Pro (no releases since 2025-05; use only `--access-mode=restricted` with a read-only role). The
  reference server `@modelcontextprotocol/server-postgres` is archived.
- rejected: Azure MCP (beta only), Sequential Thinking (duplicates native reasoning).
- Enable one for a project with `aet project set <id> mcp <mcp-id>`. Profiles enable MCPs by stack; no MCP is on in every
  session.
- Credentials are stored with DPAPI. `aet mcp run <id> -- <command>` starts a stdio MCP with the credential `mcp:<id>` in
  the child process only; `aet mcp headers <id>` prints headers for an HTTP MCP; `aet mcp test <id>` does a real handshake.

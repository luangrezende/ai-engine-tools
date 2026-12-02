# External resources

Verified 2026-11-25, reviewed 2026-11-26. This list records what was evaluated and the decision; none of these projects is
bundled with the framework.

| Resource | Source | License | Version | Decision |
|---|---|---|---|---|
| Official plugins (code-review, security-guidance, pr-review-toolkit, feature-dev, hookify, plugin-dev, skill-creator, commit-commands, claude-md-management, LSPs) | github.com/anthropics/claude-plugins-official | see each plugin | official marketplace | Use from the official marketplace when useful; do not copy |
| frontend-design, superpowers, code-review | claude-plugins-official | see plugin | enabled at user level | Keep as they are (outside this framework) |
| anthropics/skills (docx, pdf, pptx, xlsx, mcp-builder, webapp-testing, ...) | github.com/anthropics/skills | Apache-2.0 (docx, pdf checked) | commit of 2026-11-16 | Do not copy; use on demand |
| Context7 | upstash/context7 | MIT | 4.8.0 | Official plugin (MCP catalog: plugin) |
| Playwright MCP | microsoft/playwright-mcp | Apache-2.0 | 0.0.86 | Approved with `--isolated` |
| Chrome DevTools MCP | ChromeDevTools/chrome-devtools-mcp | Apache-2.0 | 1.14.0 | Approved without usage statistics |
| GitHub MCP | github/github-mcp-server | MIT | 2.3.0 | Optional; prefer `gh` |
| Microsoft Learn MCP | MicrosoftDocs/mcp | CC-BY-4.0/MIT | remote | Approved (read-only) |
| Sentry MCP | getsentry/sentry-mcp | FSL-1.1-ALv2 | remote | Optional, read-only |
| Discord MCP | SaseQ/discord-mcp | MIT | commit e134c03 (2026-10-23), audited 2026-11-28 | Optional, built from source by `framework/mcp/discord/install.ps1`. Talks only to the Discord API; no process execution. barryyip0625/mcp-discord (MIT) rejected: no moderation, invites or emojis. Composio rejected because it is hosted; discp because it uses a user token |
| Postgres MCP Pro | crystaldba/postgres-mcp | MIT | 0.3.0 | Evaluate (slow maintenance) |
| Azure MCP | microsoft/mcp | MIT | 4.0.0-beta.10 | Rejected for now |
| Sequential Thinking | modelcontextprotocol/servers | MIT | 2.2.0 | Rejected (no measured benefit) |
| obra/superpowers | github.com/obra/superpowers | MIT | v7.0.2 (commit 22f0b46), verified 2026-11-26 | Not incorporated. It has a SessionStart hook that injects a large text into every session and overlaps the TDD, debugging and review skills of engineering-core. Keeping or disabling it is the user's decision |
| microsoft/skills | github.com/microsoft/skills | MIT | no release; commit 47eb388 (2026-11-26) | Rejected as a default: Azure SDK focus, no release to pin, and it ships its own hook (`hooks/continual-learning`) that would run code in every session. If an Azure project needs it, install per project, pin the commit and audit the hook first |
| CI actions | actions/checkout, setup-dotnet, setup-node | MIT | v7.0.1, v6.1.0, v7.1.0 | Pinned by SHA in `.github/workflows/ci.yml` (2026-11-26) |
| design-taste-frontend (tasteskill 2.5.0) | github.com/Leonxlnx/taste-skill | MIT | tree 5743b6e, verified 2026-11-27 | Not copied. Installed globally by the user; its long description adds context to every session. Update with `npx skills` |
| find-skills | github.com/vercel-labs/skills | MIT | tree 76a98a2 (2026-11-06), verified 2026-11-27 | Not copied. Global; anything it suggests installing goes through `validate-external-skill` first |
| use-railway | github.com/railwayapp/railway-skills (`plugins/railway/skills/use-railway`) | MIT | no version in SKILL.md; local copy of 2026-11-18 | Not copied. Global. Note: it suggests `railway up -y`, which deploys without asking; the guard still requires `APPROVE` for deploys |
| graphify | github.com/safishamsi/graphify | Apache-2.0 | 0.9.92 local; upstream v0.9.121, verified 2026-11-27 | Not copied. Global |
| impeccable | github.com/pbakaus/impeccable | Apache-2.0 | 4.10.0 local; upstream skill-v4.11.1, verified 2026-11-27 | Not copied. Installed per project |
| copywriting, cro | github.com/coreyhaines31/marketingskills | MIT | trees ce3f78a and 702d682 (2026-11-06) | Listed in a skill lock file but not installed; nothing loads. Reinstall or clean the lock at the user's discretion |
| logo-creator, nanobanana | github.com/ReScienceLab/opc-skills | Apache-2.0 | trees 8e3706d and 875f8e5 (2026-11-25) | Installed only for other agents; Claude Code does not load them. Not incorporated |

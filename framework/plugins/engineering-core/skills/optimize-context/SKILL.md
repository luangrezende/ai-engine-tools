---
name: optimize-context
description: "Measures initial context, MCP, skills, agents and hooks from the real logs and proposes cuts. Use when a session starts heavy or the initial context goes over the target."
argument-hint: [--days 7 | --since yyyy-mm-dd] [--path folder]
allowed-tools: Bash(aet *), Read
---

Input: period and project folder (default: registered projects, 14 days). Output: findings by impact with evidence and
the proposed cut. Does not change configuration until the owner chooses.

1. `aet efficiency $ARGUMENTS` — measured: tokens per response, initial context p50/p95, prompt per request; estimated
   (chars/3.6): skill listing, agents, MCP names and instructions, hook text. The system prompt and schemas do not
   appear in the log. `aet context` only estimates what the framework installs.
2. Levers confirmed in the documentation (code.claude.com/docs), per project, in `.claude/settings.json`:
   - Unused MCP: `deniedMcpServers` (`[{"serverName": "x"}]`); claude.ai connectors: `disableClaudeAiConnectors: true`.
   - Rare skill: `skillOverrides` `{"name": "user-invocable-only"}` (disappears from the listing, `/name` still works) or
     `disable-model-invocation: true` in the skill itself; stack skill: `paths:` in the frontmatter.
   - Stack rule: `paths:` in the frontmatter of `.claude/rules/*.md`.
   - Agents: every description always loads; shorten the text or install only by profile.
3. Before and after: `aet efficiency --save` before the change and again after a few sessions; `aet efficiency compare`.
   A small sample is a hint, not proof; state the N. Tokens per approved task stay NOT MEASURED without a benchmark.
4. Do not propose a cut that removes a security control, approval or the Definition of Done.

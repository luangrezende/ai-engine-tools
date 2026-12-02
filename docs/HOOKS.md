# Hooks

`framework/plugins/engineering-core/hooks/hooks.json` (`aet hook list` prints it):

| Event | Script | Purpose | Timeout |
|---|---|---|---|
| PreToolUse (Bash, PowerShell, Monitor, Edit, Write, MultiEdit, NotebookEdit, mcp__*) | guard.mjs | block critical actions, open approval requests | 10 s |
| PreToolUse (all tools) | godmode.mjs | allow everything while GODMODE is on for the session | 5 s |
| UserPromptSubmit | events.mjs prompt | record `APPROVE` / revocation from the user | 10 s |
| SessionStart | events.mjs session-start | status, quick sync, checkpoint after compaction | 10 s |
| PreCompact | events.mjs pre-compact | snapshot of files and git status | 10 s |
| PostToolUse (Edit, Write, MultiEdit) | format.mjs | format edited files | 8 s |
| PostToolUse / PostToolUseFailure (write tools, shell, Agent, Skill, MCP) | events.mjs post-tool | metrics without content, edit and validation tracking | 10 s |
| Stop | events.mjs stop | ask for validation once when code was edited without a test | 10 s |

- Measured overhead: the guard has a median of 39 ms per call, including Node startup (latency test, see [PERFORMANCE.md](PERFORMANCE.md)).
- Critical hooks (guard, prompt) cannot be turned off from the UI. The Stop check can be turned off per project
  (`stopCheck: false`).
- Tests: `framework/plugins/engineering-core/tests/*.test.mjs` (rules, approval in a real process, fail-safe behavior,
  events, latency). Run them with `node --test "framework/plugins/engineering-core/tests/*.test.mjs"`.
- The Hooks page of the desktop app runs the real guard in a sandbox with ready-made cases.

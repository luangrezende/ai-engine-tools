# Pending

## Open

### PEND-062 — Guard treats apt-get inside docker run as a privileged install on the host
- Priority: P4
- Category: quality
- Date: 2026-11-27
- Location: framework/plugins/engineering-core/lib/rules.mjs (privileged-install)
- Problem: `docker run --rm IMAGE sh -c 'apt-get install ...'` installs only inside a throwaway container, but the guard asks for APPROVE as if it were a privileged install on the host.
- Impact: an extra approval prompt for a safe command; no unsafe command gets through.
- Evidence: reproduced while testing a container build of an MCP server.
- Suggested fix: treat a command inside `docker run --rm` without a host system volume as isolated; add hook tests for both the isolated case and `-v /:/host`.
- Source: guard review

### PEND-064 — Same approved command gets a new request when Claude Code strips its leading cd
- Priority: P3
- Category: quality
- Date: 2026-12-02
- Location: framework/plugins/engineering-core/hooks/guard.mjs (grantFingerprint, pinsFolder)
- Problem: `cd <abs> && git push origin v1.0.0` is fingerprinted as (whole text, no folder) when the shell is elsewhere, but Claude Code strips the `cd <abs> &&` when the shell is already in that folder, so the same retry arrives as (`git push origin v1.0.0`, folder) and does not match the approval.
- Impact: the owner is asked twice for one action; nothing unsafe gets through (fails closed).
- Evidence: 2026-12-02, approval A-D997D6 did not cover the retry, which opened A-E6C005; repeated from another folder, it matched.
- Suggested fix: normalize a pinned `cd <abs> &&` into (rest of the command, that folder) before fingerprinting; hook tests for both forms.
- Source: publication of 1.0.0

### PEND-065 — Sync never disables plugins it enabled that left the profile or the catalog
- Priority: P4
- Category: quality
- Date: 2026-12-02
- Location: src/AIEngineTools.Application/Sync/ProjectInstaller.cs (enabledPlugins)
- Problem: sync adds `<plugin>@ai-engine-tools` keys but never removes them; a plugin removed from the marketplace (career-intelligence) or from the project's profile stays enabled in `.claude/settings.json`.
- Impact: Claude Code tries to load a plugin that no longer exists; the owner cleans it by hand.
- Evidence: job-copilot-agents kept `career-intelligence@ai-engine-tools: true` after the 1.0.0 sync.
- Suggested fix: record in the manifest which keys sync added and remove those (only those) when the plugin is no longer wanted; test with an owner-written key that must stay.
- Source: publication of 1.0.0

## Resolved

### PEND-063 — run.cmd could not replace binaries held open by aet mcp run
- Priority: P3
- Category: quality
- Date: 2026-12-01
- Location: run.cmd
- Problem: a Claude Code session with an aet MCP server keeps aet.exe and the shared DLLs open; robocopy failed with ERROR 32 and artifacts\app ended up with old and new DLLs mixed.
- Suggested fix: rename the old binaries to .old before copying (Windows allows renaming a file in use) and remove them on the next run.
- Status: resolved
- Resolved: 2026-12-02 — run.cmd renames every old .exe/.dll before robocopy and restores them if the copy fails; checked with a running copy of an exe held open during two consecutive copies.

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

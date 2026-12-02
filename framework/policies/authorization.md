# Critical approval

Ask for APPROVE only for: production/deploy, deleting real data, destructive migration, force push, protected branch,
push, sending private code or data to a third party, credentials and permissions, turning off a security control,
unplanned spend, privileged or untrusted software, an irreversible external operation, an out-of-scope change with large impact.

Technical control (`guard` hook):
- Blocks by deterministic rule (`plugins/engineering-core/lib/rules.mjs`) and records the request with id `A-XXXXXX`.
- APPROVE (alias AUTORIZO) counts when it opens a line of the user's own message. Without an id it releases every open
  request of the session; with one or more ids (`APPROVE A-XXXXXX A-YYYYYY`), only those.
  Pasted text (pasted_content), messages relayed from agents, notifications and quotes do not count.
- It releases a single run of what the block shows under Next (the critical part plus the folder or variable change
  that comes before it), in the same project and session, for 15 minutes; the harmless rest of a compound command may change.
  A secret in a command, file or MCP stays tied to the whole call.
- `DO NOT APPROVE`, `REVOKE`, `STOP` (aliases `NÃO AUTORIZO`, `REVOGAR`, `NEGO`, `PARAR`) clear the session's requests and releases.
- The ledger lives outside the project (`~/.ai-engine-tools/state` or the plugin's data) and the guard blocks access to it.
- The native Claude Code prompt still applies after the release.

GODMODE (`plugins/engineering-core/lib/godmode.mjs`):
- Turns on with the user's own line `APPROVE GODMODE` (alias `AUTORIZO GODMODE`; same filters as APPROVE); lasts for the session only.
- Turns off with `GODMODE OFF`, `REVOKE`, `STOP`, `DO NOT APPROVE` (aliases `DESLIGAR GODMODE`, `REVOGAR`, `NEGO`, `PARAR`, `NÃO AUTORIZO`) or on resume (`resume`).
- The guard does not block critical rules; the `godmode.mjs` hook answers `allow` to every tool, with no native prompt.
- The floor that stays denied: `guard-state`, `transcript-write`, `settings-write`, `secret-in-command`,
  `secret-content`, `secret-egress` and the commit policy (Co-Authored-By).
- Ledger in `<state>/godmode`, checked against the transcript on every use: a record without the user's line does not count.
- Stop holds once if open pending items rose during GODMODE.
- An `ask`/`deny` hook from another plugin or the project still applies (it wins over `allow`), as do a
  `permissions.deny` rule and the auto-mode classifier.

Limits: the guard reads the command text; code that builds a command at run time is not detected.
Hooks are not a sandbox; also use `permissions.deny` and the native permission mode.

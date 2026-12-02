# Security

- **Guard** (PreToolUse): deterministic blocking of force push, push, protected branches, history discard, recursive
  delete outside a disposable folder, executing a downloaded script, uploading local data, destructive SQL, database
  reset, deploy/infrastructure, package publishing, turning off a security check, privileged or global installs,
  credential reads, writes to credential files, secrets in content, writes outside the project, destructive MCP calls,
  write SQL through MCP, changes to settings or manifest, and access to the approval record.
- **APPROVE**: accepted only from the user's own message, at the start of a line (`AUTORIZO` works as an alias). Pasted
  text, agent messages, notifications and quotes do not count. An approval is valid once, for the exact command, in the
  same project and session, for 15 minutes. The record is stored outside the project. A request older than 30 minutes
  must be approved again by id. `APPROVE` with ids (`APPROVE A-1 A-2`) releases only those requests.
- **GODMODE**: `APPROVE GODMODE` from the user pre-approves actions for the rest of the session. Forging approval,
  editing settings or hooks, secrets and AI co-author trailers stay blocked.
- Guard failure: it denies only when the input looks critical (fail-safe without blocking everything else).
- Hooks are not a sandbox: a command assembled at run time escapes text inspection. Also use `permissions.deny` (baseline
  in `framework/config/permissions-baseline.json`, merged into projects) and the native permission mode.
- Secrets: DPAPI (current user) for app and MCP credentials. Secret scanning runs in the validator, the audit, memory
  and learning promotion. Secrets never appear in reports.
- Isolation: a learning that contains a project name, path, e-mail or private URL fails review. Policies, hooks and
  permissions never change through a learning.
- Supply chain: `nuget.config` with a single source and package source mapping; MCP versions pinned; hooks have no
  dependencies.
- Telemetry: none sent externally. Local metrics contain no command content.

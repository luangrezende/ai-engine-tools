# Sync and versions

- Release: `aet release` validates the framework, runs the hook tests, applies it twice to a sandbox project (idempotency
  is required) and writes `releases/<version>` with a manifest (per-file hashes, added/changed/removed, compatibility,
  evidence, changelog excerpt). The same version with different content is refused.
- Channels: `preview` receives the release; `aet promote <v>` moves it to `stable` after checking hashes; `development`
  reads the repository directly. A channel directory is swapped by rename (staging to current).
- Global rollback: `aet rollback --global` returns the channel to the previously promoted version. Per-project rollback
  (`aet rollback --project id`) restores the backup of the last sync and removes files that sync created.
- Sync: per project, from the channel. It writes only managed files. A managed file edited locally is preserved (the hash
  ignores CRLF/LF, so a checkout with `core.autocrlf` on another machine does not count as an edit). A resource removed
  from the profile deletes only the untouched managed copy. A project with another active session
  (recent `.claude/session/state-*`) or an `index.lock` is deferred. A failure leaves the project on the previous version
  and records a pending item.
- Triggers: session start (hook, at most every 30 min), schedule (`sync-check` hourly, `framework-update` daily), before
  each audit, the UI and the CLI.
- Claude Code plugins: the installed cache per scope does not follow the channel by itself. `aet promote`, `aet sync`
  (without `--auto`/`--quiet`), `aet plugins` and Promote in the UI run `claude plugin marketplace update` and
  `claude plugin update --scope <scope>` for each outdated installation; `aet plugins --dry-run` shows the plan. A
  project installation in a folder that no longer exists is only listed. A plugin enabled in the user's settings (the
  bootstrap enables engineering-core) but not installed at user scope is installed with `claude plugin install --scope
  user`; on a new machine this works only after Claude Code has been restarted once so it registers the marketplace.
- Open sessions: loaded plugins do not change; new rules apply on new reads; new skills and agents apply from the next
  session.

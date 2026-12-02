# engineering-core

Hooks (`hooks/hooks.json`, Node, no dependencies):
- `guard.mjs` (PreToolUse): blocks critical operations and emits the "Approval needed" block; fails closed only when the input looks critical.
- `events.mjs prompt` (UserPromptSubmit): the user's own `APPROVE` (alias `AUTORIZO`) releases the pending action once; pasted or relayed text does not count.
  `APPROVE GODMODE` (alias `AUTORIZO GODMODE`) turns on session GODMODE (`lib/godmode.mjs`); `GODMODE OFF`, `REVOKE` or `STOP` (aliases `REVOGAR`, `PARAR`) turn it off.
- `godmode.mjs` (PreToolUse, all tools): with GODMODE active and confirmed in the transcript, answers `allow`;
  the guard's `deny` for the floor (`FLOOR`) wins.
- `events.mjs session-start`: status line, checkpoint after compaction/resume and a quick project sync.
- `events.mjs pre-compact`: snapshot of edited files and git status.
- `events.mjs post-tool`/`post-tool-failure`: local metrics without content.
- `events.mjs stop`: blocks once when code was edited without validation afterwards.

Pending file lookup (`lib/pending.mjs`): `PENDING.md`, `docs/PENDING.md`, then the legacy `PENDENCIAS.md`, `docs/PENDENCIAS.md`.

Tests: `node --test plugins/engineering-core/tests`.

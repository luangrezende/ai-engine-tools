# Memory

- Global (framework): `framework/memory/global/*.md` (preferences, patterns, anti-patterns) and
  `framework/memory/lessons/` (promoted lessons), with front matter for scope, provenance, date and `review-after`.
- Project: Claude Code's native auto memory (`~/.claude/projects/<project>/memory`) and the project's `CLAUDE.md`.
- Session: `.claude/session/checkpoint.md` and the automatic snapshot taken at compaction.
- `aet memory` and the Memory page of the app list everything with warnings (secret, injection pattern, overdue review)
  and allow editing.
- Learning: `aet learn add` (stays local) -> `learn review` (sanitization) -> `learn promote` (lesson plus skill
  reference) -> `aet release`. `learn reject <id> --reason r` discards a candidate. Protected targets (policies, hooks,
  permissions, marketplace) are refused.

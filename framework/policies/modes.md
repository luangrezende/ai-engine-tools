# Operating modes

| Mode | Use | Behavior |
|---|---|---|
| AUTO (default) | any task | full autonomy, a specialist only if it adds value, minimal communication |
| FAST (`/engineering-core:quick`) | small task | minimal context, no delegation, nearest test |
| DEEP (`/engineering-core:deep`) | complex problem | criteria and risks first, specialists, final-reviewer |
| AUDIT (`/engineering-core:audit`) | audit | read-only, P1–P4 findings with evidence, pending items |
| PLAN | only when asked | Claude Code's native plan mode |

Recommended native permission mode: `auto` (set only in `~/.claude/settings.json`, via `aet bootstrap --auto-mode`).
`bypassPermissions` is never the default.

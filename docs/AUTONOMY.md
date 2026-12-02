# Autonomy

- The core policy (`framework/policies/CORE.md`, about 1,100 words) is merged into the user's `CLAUDE.md` by the
  bootstrap. It sets AUTO as the default mode: run through to validation, no permission requests for local and reversible
  engineering, approval only for critical actions, out-of-scope findings go to the pending file, and a 3-6 line final
  summary (`Done / Partial / Blocked` plus `Pending:`).
- Modes: AUTO, FAST (`/engineering-core:quick`; `/fast` is a native command), DEEP, AUDIT. PLAN is the native Claude Code
  mode.
- Native permission mode: `aet bootstrap --auto-mode` sets the auto default mode only in the user's settings (Claude Code
  ignores that value in project settings). The mode that skips all permission checks is never written, and `aet doctor`
  fails if it is present.
- Routing: `framework/policies/routing.json` maps intent to mode, agents and skills. Trivial tasks are not delegated.
- Definition of Done: `framework/policies/definition-of-done.md`. The Stop hook asks for validation when code was edited
  without a build, test or lint afterwards (once per edit, no loop).
- Checkpoint: `.claude/session/checkpoint.md` (written by the agent) and `checkpoint.auto.json` (PreCompact hook).
  SessionStart re-injects it after compaction or resume.
- Approval keyword: `APPROVE` (the alias `AUTORIZO` is also accepted). See [SECURITY.md](SECURITY.md).

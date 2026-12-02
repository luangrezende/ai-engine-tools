# ai-engine-tools — Claude Code instructions

Windows app (.NET 10, Avalonia) plus a Claude Code framework (`framework/`).

## Commands
- Build: `dotnet build AIEngineTools.slnx`
- .NET tests: `dotnet test AIEngineTools.slnx` (includes headless rendering of the desktop app)
- Hook tests: `node --test "framework/plugins/engineering-core/tests/*.test.mjs"`
- Validate the framework: `aet validate` (or `dotnet run --project src/AIEngineTools.Cli -- validate`)
- Open the app: `run.cmd` (builds into build-temp and copies to artifacts\app)

## Repository rules
- Layers: Core (pure) ← Application (ports and engine) ← Infrastructure ← Worker/Cli/Desktop. The architecture test fails on an inverted dependency.
- A change in `framework/` goes through `aet validate`; publishing only through `aet release` (preview) and `aet promote` (stable).
- When the framework changes, bump `VERSION`, the `plugin.json` versions and `CHANGELOG.md` together.
- Tests that write state use a temporary folder (`TestHub`), never `%LOCALAPPDATA%\AIEngineTools` or `~/.claude`.
- Node hooks have no external dependency; every new hook has a `timeout` and a test in `framework/plugins/engineering-core/tests`.
- Desktop text is English and goes through `Loc` (`{l:T '...'}` in XAML); add the Portuguese entry to `Localization/pt-BR.json` (LocalizationTests fails otherwise).
- Comments only for the non-obvious why, with no dates or history.
- Pending items for this repository: `PENDING.md` at the root (framework format).

<!-- BEGIN:ai-engine-tools -->
## AI Engine Tools
Hub (stable). Profiles: minimal, dotnet, desktop, infra. Stack: csharp, dotnet-desktop.
Core rules live in the user's CLAUDE.md; path rules in `.claude/rules/ai-engine/` load only when a matching file is touched.
Pending items: `aet pending add`. Long-task checkpoint: `.claude/session/checkpoint.md`.
Business rules, decisions and commands for this project go outside this block.
<!-- END:ai-engine-tools -->

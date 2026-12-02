# Installation

Requirements: Windows 10/11, .NET 10 SDK (to build), Node.js 20+ (hooks), Git, and Claude Code for the integration.

```powershell
installer\install.ps1                         # app in %LOCALAPPDATA%\Programs\AIEngineTools\app, Start menu shortcut
installer\install.ps1 -StartWithWindows       # worker at Windows login (HKCU\Run, no administrator)
installer\install.ps1 -IntegrateClaude        # also runs aet bootstrap (needs a stable release)
installer\uninstall.ps1                       # removes app, shortcut and autostart; data is kept
installer\uninstall.ps1 -RemoveData -RemoveClaudeIntegration
```

Development: `run.cmd` builds the app, worker and CLI into `build-temp\run` and opens `artifacts\app\AIEngineTools.exe`.

First use:
1. `aet release` and `aet promote <version>` publish the framework to the stable channel. `<version>` is the content of
   the `VERSION` file at the repository root (`aet releases` lists published ones; `aet update` warns when `VERSION` has no
   stable release yet).
2. `aet bootstrap --channel stable --auto-mode` integrates with the user's Claude Code. The backup goes to
   `~/.claude/backups/ai-engine-tools`; undo with `aet bootstrap rollback` or `aet bootstrap remove`.
3. Restart Claude Code (it registers the marketplace), then run `aet plugins` to install engineering-core at user scope.
   Without it the guard only runs in projects where the plugin was installed.
4. `aet init <folder>` for each project (or Projects > Add folder in the app).

Updating: the app and the framework are independent. App: run the installer again (data is preserved). Framework: edit
`framework/`, bump `VERSION`, run `aet release` and `aet promote <v>`; projects receive it on the next sync (session
start, schedule or `aet sync`).

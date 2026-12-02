# Troubleshooting

- **"stable channel has no published release"**: run `aet release` and `aet promote <version>`, or use `--channel development`.
- **Sync "deferred"**: another Claude Code session wrote to the project in the last 10 minutes, or there is an
  `index.lock`. Wait, or run `aet sync --force`.
- **Sync "incompatible"**: a profile or rule does not exist. See the pending item created in the project and `aet doctor`.
- **Dependencies NOT MEASURED in .NET**: `dotnet list` needs a restore. Run `dotnet restore` in the project.
- **Worker stopped**: open the app (it starts the worker) or run `AIEngineTools.Worker.exe`. Queued jobs wait.
- **Double blocking**: if hooks from an older setup are still active, they and the guard act together; `aet doctor` warns.
- **Release refused because of tests**: `node --test "framework/plugins/engineering-core/tests/*.test.mjs"`.
- **Undo the integration**: `aet bootstrap rollback` (latest backup) or `aet bootstrap remove`.

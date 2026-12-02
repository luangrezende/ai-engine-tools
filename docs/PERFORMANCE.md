# Performance

Measured 2026-12-02 on Windows 11 with version 1.0.0, in a sandbox `AIET_HOME` with three registered projects (a
.NET, a React and a Python stub) and the worker off. Rerun the commands to refresh the figures.

| Measure | Result | How |
|---|---|---|
| Own initial context (estimate, chars/3.6) | minimal profile 3,409 tokens; dotnet 5,189; fullstack 6,300; whole catalog 8,746. The core policy is 1,996 of each total. | `aet context` |
| Context does not grow with the catalog | adding 20 automatic skills in a disabled plugin and 20 manual ones leaves the project total unchanged | test `Context_does_not_grow_with_catalog_for_a_given_project` |
| Guard per call, including Node start | median 39 ms, max 40 ms | test `guard latency per call` (10 runs) |
| Desktop startup to first screen with data | Release median 967 ms (965–1,029); Debug median 979 ms (960–1,031). Five warm starts each. | `logs/desktop-startup.log` |
| Idle desktop CPU | 0.02–0.08% (10 s average, 5 s after startup) | `Process.TotalProcessorTime` |
| Desktop memory | 167–172 MB working set | `Process.WorkingSet64` |
| Incremental audit of a small project | 1.1 s (3 runs: 1,167, 1,135, 1,122 ms) | `aet audit --project api --no-fix --no-backlog` |

Context figures are estimates of what a session pays up front: the core policy, the name and description of every
automatic skill and agent in the enabled plugins, and the SessionStart line. Skill bodies, references and path rules
load only when used. Real per-session consumption comes from `aet usage --ingest` (Claude Code logs) and
`aet efficiency`.

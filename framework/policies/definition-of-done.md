# Definition of Done

| Claim | Required proof | Not enough |
|---|---|---|
| Tests pass | command output with 0 failures, after the last edit | "should pass", an old run |
| Build passes | build run, exit 0 | green lint |
| Bug fixed | the step that reproduced the symptom redone without it | code changed |
| Test catches the defect | seen failing without the fix | passing once |
| Screen works | seen rendered in the affected states | XAML/JSX read |
| Subagent did it | diff checked | the subagent's report |
| Request met | request reread item by item against the diff | green tests |

Declared level: implemented → compiled → tested → validated in the app → E2E.
Did not run: `NOT RUN (reason)`. Failed: the real output. Never turn off a test, hook or validation to make it pass.
Limit of 3 equivalent attempts; with no progress, change strategy or declare the blocker.

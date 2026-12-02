---
name: learn
description: "Records a candidate lesson for the framework (stays local until sanitized and promoted). Use when the owner corrects a way of working that applies to other projects."
argument-hint: --title t --body b --evidence e
allowed-tools: Bash(aet *), Read
---

1. Only a proven (measured or reproduced defect) and reusable lesson.
2. `aet learn add --project <id> --title "..." --scope dotnet --body "..." --evidence "..."`.
3. `aet learn review <id>`; promotion (`aet learn promote`) and release belong to the release-manager.

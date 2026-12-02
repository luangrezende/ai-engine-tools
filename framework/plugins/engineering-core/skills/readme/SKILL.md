---
name: readme
description: "Repository README standard (based on standard-readme and makeareadme): title, one-sentence summary, visual at the top, Quick start, How it works, Development and License, with a checker. Use when creating, rewriting or reviewing a README.md, or standardizing the READMEs of a portfolio."
---

# readme

Target reader: someone who arrived from GitHub and decides in 30 seconds whether the project fits. Write in English;
a Portuguese version, if any, goes in `README.pt-BR.md`, with a link between the two at the top.

## Structure (in this order)
1. `# Name` and, if there is a translated version, a "Português" link to `README.pt-BR.md` right below (and "English" back).
2. Badges: at most 4, only informative ones (CI, license, release, live demo). No language badge.
3. Summary: one or two sentences saying what the project does and for whom, with no decorative adjectives.
4. Visual: a GIF or screenshot of the running app; with no screen (API, library, CLI), a ` ```mermaid ` diagram or a
   real output sample in ` ```console ` before the first section. A badge does not count as a visual.
5. `## What it does`: short list of concrete capabilities, with measured numbers when there are any.
6. `## Quick start`: the shortest copyable path from clone to seeing it work. Requirements on one line before it.
7. Domain sections, only the ones the project needs: `## Usage`, `## API`, `## Configuration`, `## How it works`
   (diagram or flow and the decisions that are not obvious), `## Project structure` (short tree, only folders that matter).
8. Optional sections that are worth a lot when real: `## Why not X?` (the obvious alternative and why it did not fit) and
   `## What it does not do` (honest limits).
9. `## Development`: tests, lint and build, with the commands that exist in the repository.
10. `## License` last, with the link to `LICENSE`.

## Rules
- Headings in sentence case ("How it works", not "How It Works"); canonical section names above, no synonyms
  ("Getting started", "Run it", "Setup" become "Quick start"). In `README.pt-BR.md`: "Início rápido" and "Licença".
- No `Overview`, `Key characteristics`, generic `Acknowledgements` or table of contents in a short README: the summary is the overview.
- Document only what exists: command, port, variable, endpoint and path checked against the code. State a known
  limitation explicitly. No "production-ready", "blazing fast", "robust".
- Images in the repository's own `docs/images/` (or `assets/`), with `alt` text that describes what shows.
- Live demo or release: link in the summary or a badge, not hidden at the end.

A profile README (repository named after the user) is a showcase, not a project: it is outside this standard.

## Validation
`node <plugin>/skills/readme/scripts/check-readme.mjs README.md [README.pt-BR.md]`: an error fails (no title,
summary, visual, Quick start, License, broken local link, translation without a link); a warning points to a style
deviation (Title Case, section synonym, too many badges, a section that adds nothing). Fix every error; a warning stays only with a reason.

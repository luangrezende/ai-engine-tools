---
name: python-services
description: "Modern Python: uv, ruff, pytest, typing, venv, services and scripts. Use when writing or reviewing Python."
---

# python-services

Essentials:
- Isolated environment with uv/venv; pinned, versioned dependencies.
- ruff check and ruff format; types on public functions.
- Specific exceptions; no bare `except:`; network I/O with a timeout.
- Secrets from environment variables, never in code.
- pytest with fixtures; one test per behavior.

Validation: ruff clean and pytest on the changed module.

---
paths:
  - "**/*.py"
  - "**/pyproject.toml"
  - "**/requirements*.txt"
---

# Python
- Isolated environment (uv/venv); dependencies locked in `uv.lock` or `requirements` with versions.
- `ruff check` and `ruff format`; types at public boundaries and `mypy`/`pyright` when configured.
- `pytest` on the changed module; fixtures instead of global state.
- A secret only through an environment variable or a vault, never in the code or the repository.
- No bare `except:`, no `eval`/`exec` on external input; I/O with a timeout.

# Known limitations

- Integration with a live Claude Code session (plugin loaded, skill triggered by the model) is not covered by automated
  tests. Restart Claude Code after the bootstrap.
- Desktop startup was measured above the 1 s target (Debug build).
- UI/UX, accessibility, architecture review and AI quality depend on agents. The deterministic audit marks these
  categories NOT MEASURED when no findings were imported.
- Audits through Claude (`claude -p`) are off by default (zero budget).
- Cost in USD is shown only when a price is configured. Usage covered by a subscription is not a real charge.
- Scheduling is done by the worker (optional HKCU\Run entry), not by Windows Task Scheduler. Nothing runs while the
  worker is stopped; a missed run executes once when it comes back.
- The guard reads command text. It is not a sandbox.
- App, worker and CLI are Windows-only. The Node hooks are portable.
- Open gaps are tracked in the repository's pending file.

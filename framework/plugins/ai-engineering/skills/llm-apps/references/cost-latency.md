# Cost and latency
- Prompt caching for a stable prefix; track cache reads/writes.
- Stream long responses; deliver the first useful part early.
- Batch non-interactive work; remove redundant calls with result caching.
- Per-call telemetry: model, tokens, latency, cost, error.

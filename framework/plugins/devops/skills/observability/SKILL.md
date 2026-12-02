---
name: observability
description: "Observability - structured logs, metrics, OpenTelemetry tracing, health checks, SLOs and alerts. Use when creating a service or investigating missing visibility."
---

# observability

Essentials:
- Structured logs with correlation/trace id; no personal data or secrets.
- RED (rate, errors, duration) per endpoint; USE for resources.
- Live/ready health; alert on symptoms tied to an SLO, with a runbook.
- External telemetry off by default until the owner decides.

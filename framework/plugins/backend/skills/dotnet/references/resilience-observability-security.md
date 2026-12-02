# Resilience, observability and security
- Microsoft.Extensions.Http.Resilience (Polly v8): timeout, retry with jitter only for idempotent calls, circuit breaker.
- OpenTelemetry: traces + metrics + logs; propagate the trace id; no personal data in attributes.
- Secrets: user-secrets in dev, vault/environment variable in production, DPAPI on Windows desktop.
- Antiforgery on forms; validate uploads (size, type, name); parameterized SQL only.

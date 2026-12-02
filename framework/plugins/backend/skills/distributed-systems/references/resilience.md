# Resilience
- Timeout on every remote call; retry only on transient errors and idempotent operations; exponential backoff with jitter.
- Circuit breaker for unstable dependencies; bulkhead to isolate resources.
- Rate limiting: token bucket per client/tenant; 429 response with Retry-After.

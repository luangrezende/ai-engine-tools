# ASP.NET Core and Minimal APIs
- Group endpoints with MapGroup; filters for validation; TypedResults for an explicit contract.
- Authorize by policy, never scattered manual checks; [Authorize] by default on groups.
- Rate limiting (AddRateLimiter) on public endpoints; restrictive CORS.
- Idempotency: Idempotency-Key header + table of processed keys for POST with side effects.
- Health checks: /health/live (process) and /health/ready (dependencies).
- Options pattern with ValidateOnStart for required configuration.

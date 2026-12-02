# Failure scenarios
- Edges: empty, null, one item, maximum limit, Unicode, time zone, leap year.
- Concurrency: two identical requests, reversed order, retry after timeout.
- Dependency: slow, down, invalid response, 429.
- Security: user from another tenant, role without permission, malicious input.

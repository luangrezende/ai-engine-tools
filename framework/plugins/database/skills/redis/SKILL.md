---
name: redis
description: "Redis: cache, TTL, invalidation, data structures, rate limiting, locks and queues. Use when introducing or debugging Redis."
---

# redis

Essentials:
- Cache-aside with TTL; invalidate on write; fallback when Redis is down.
- No KEYS in production (SCAN); small values; the right structure (hash, zset, stream).
- Rate limit with INCR+EXPIRE or an atomic script; lock with SET NX PX and a token.

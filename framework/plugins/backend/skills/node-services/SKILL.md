---
name: node-services
description: "Server-side Node.js and TypeScript: APIs, validation, event loop, streams, queues and testing. Use when writing Node backends."
---

# node-services

Essentials:
- Strict TypeScript; validate input at the edge (schema).
- Never block the event loop (sync I/O, huge JSON, sync crypto) on a hot path.
- Always handle promises; timeouts on external calls (AbortSignal.timeout).
- Streams for large files; respect backpressure.

Validation: typecheck and the affected tests passing.

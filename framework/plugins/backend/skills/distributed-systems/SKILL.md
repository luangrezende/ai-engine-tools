---
name: distributed-systems
description: "Distributed systems: microservices, events, Kafka, RabbitMQ, SQS, outbox, inbox, saga, retry, circuit breaker, locks, eventual consistency, DLQ, rate limiting, tracing and contract testing. Use when a queue, an event or more than one service is involved."
---

# distributed-systems

Essentials:
- Don't introduce a microservice or queue without proven need; modular monolith first.
- Delivery is at-least-once: every consumer is idempotent (message key + inbox).
- Publish together with the transaction: outbox; never dual write.
- Every queue has a DLQ, an alert and a reprocessing path.
- Trace id propagated in messages and calls.

References (open only what you need):
- [messaging](references/messaging.md)
- [consistency](references/consistency.md)
- [resilience](references/resilience.md)
- [contracts tracing](references/contracts-tracing.md)

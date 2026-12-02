# Consistency
- Outbox: write the event in the same transaction; a separate publisher retries and marks it published.
- Inbox: table of processed ids with a unique constraint; discards duplicates.
- Saga: orchestrated (explicit coordinator) for long flows; define a compensation for every step.
- Distributed lock: only with TTL and a fencing token; prefer a unique constraint in the database.

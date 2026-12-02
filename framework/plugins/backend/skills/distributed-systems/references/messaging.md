# Messaging
- Kafka: ordering per partition (key = aggregate); consumer group; commit offset after processing.
- RabbitMQ: manual ack after processing; limited prefetch; quorum queues; DLX for failures.
- SQS: visibility timeout > processing time; FIFO with MessageGroupId when order matters; redrive to DLQ.
- Small message with id, type, schema version, timestamp and correlation id.

# ADR-0012: Kafka event streaming alongside RabbitMQ

- Status: Accepted
- Date: 2026-11-07
- Builds on: ADR-0006 (JSON contracts), ADR-0011 (outbox, inbox)

## Context
RabbitMQ carries the order workflow: commands with one owner, retried and dead-lettered per message. Some data is better as a **stream**: an ordered, replayable history that any number of consumers read at their own pace. That covers an order's lifecycle, the courier's journey and GPS telemetry. Phase 6 (live tracking) and future read models need to rebuild state from that history.

## Decisions

### Two transports, one programming model
- A contract with `Topic = "…"` on its `[Message]` is a **stream event**; everything else stays on RabbitMQ. Only events can be streamed (the registry enforces it).
- Handlers are the same `IIntegrationMessageHandler<T>` for both transports. Both go through the shared `InboxProcessor`, so a handler's effects, its outbox messages and the inbox record commit in one transaction whichever transport delivered the message.

### Topics (created explicitly; broker auto-creation is off)
| Topic | Key | Producer | Contents | Retention |
|---|---|---|---|---|
| `order-events` | order id | Ordering (outbox) | `OrderPlaced`, `OrderStatusChanged` | default (7 days) |
| `shipment-events` | order id | Shipping (outbox) | `ShipmentStatusChanged` (Created → PickedUp → InTransit → Delivered) | default |
| `shipment-locations` | order id | Shipping (direct) | `CourierLocationUpdated` GPS | 1 day |

- **Partition key = order id** for all three. Every event about one order lands on one partition, so consumers see it in order. One consumer can also join an order's lifecycle with its courier positions.
- Partition count (default 6, `Kafka:DefaultPartitions`) is set by `KafkaTopicProvisioner`, never by broker defaults. Per-topic overrides live in `Kafka:Topics`.

### Producing
- **Durable events go through the outbox** (`IMessageOutbox.Stream(event, key)`), in the same transaction as the change.
  - `KafkaOutboxRelay` produces with an idempotent producer (`acks=all`) and stops a batch at the first failure, so one key's events are never reordered.
  - The RabbitMQ relay skips rows that have a topic.
- **Telemetry goes direct** (`IStreamPublisher`): GPS points skip the outbox. One row per point would be expensive, and a lost point is harmless because the next one supersedes it. Points are published only after the tick that produced them commits.

### Envelope
The record value is JSON: `{messageId, type, occurredAt, correlationId, causationId, traceParent, payload}`. `type` carries the version (`….v1`), and a `type` header duplicates it for tools. Readers ignore unknown fields.

### Consuming (consumer group = service name)
- `EnableAutoCommit=false`. The offset is committed **only after** the event's transaction commits (or after it is dead-lettered). A crash re-reads the event; the inbox makes the re-read harmless.
- A failing event is retried **in place**, `Kafka:RetryAttempts` times with linear backoff. This holds its partition, which preserves per-key order. After the last retry it goes to `{topic}.dlt` with `x-exception`, `x-consumer-group` and `x-original-offset` headers, and the partition moves on.
- Topics are shared, so event types a service doesn't handle are skipped (and committed).
- `AutoOffsetReset=Earliest`: a new consumer group replays the topic from the start. That is how a projection is rebuilt (covered by a test).

### Delivery
The saga ends when the order ships (ADR-0011). **Delivery happens after the saga**, so Ordering learns of it from the `shipment-events` stream: `MarkOrderDelivered` moves a Shipped order to Delivered.
- A `Delivered` event can overtake the saga's `ShipmentCreated`, because the two travel on different transports. When that happens the handler throws, and the in-place retry waits until the order is Shipped.

### Courier simulator (Shipping)
- `CourierSimulatorWorker` ticks `AdvanceCouriers` (`Shipping:Courier:*`): parcels wait `PickupDelay`, then move `1/StepsToDeliver` of the route per tick.
- The route runs from the Cairo warehouse to a destination 3–15 km away, derived from a hash of the address.
- Status changes are domain events, streamed through the outbox; positions are streamed directly.

## Consequences
- Ordering and Shipping now need Kafka (`ConnectionStrings:Kafka`). HTTP-only test hosts set `Kafka:Enabled=false`.
- **Holding a partition during retries delays everything behind the failing event.** That is acceptable with seconds of backoff. Long outages should instead rely on the DLT and a replay tool (Phase 9).
- Outbox rows for streams are never cleaned up (same Phase 9 item as ADR-0011).

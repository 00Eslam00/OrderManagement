# ADR-0011: RabbitMQ messaging (outbox, inbox, retries) and the order fulfillment saga

- Status: Accepted
- Date: 2026-11-07
- Builds on: ADR-0003 (raw RabbitMQ.Client), ADR-0006 (JSON contracts)

## Context
Placing an order now spans four services: Ordering, Inventory, Payment and Shipping. Each owns its own database, so there is no distributed transaction. The workflow must survive crashes, broker restarts, redelivery and services that stop answering, and must never oversell, double-charge or leave stock held for a dead order.

## Decisions

### Contracts
- `src/Contracts` holds versioned records marked with `[Message("inventory.reserve-stock", MessageKind.Command)]`. The wire name is `{name}.v{version}`, independent of the CLR type name.
- The project depends only on `BuildingBlocks.Contracts` (the attribute). Architecture tests enforce that.
- A Verify snapshot of every message's schema fails CI on accidental breaking changes.

### Topology
- Commands go to the direct exchange `oms.commands`; events go to the topic exchange `oms.events`. The routing key is the wire name.
- Each service has one durable queue named after itself, bound to exactly the messages it has handlers for.
- Retry tiers `{service}.retry.{n}` hold a failed message for a TTL (1 s, 5 s, 30 s), then dead-letter it back onto the service queue.
- After the last tier the message goes to `{service}.dlq` with `x-exception` and `x-dead-letter-reason` headers, for inspection and replay.
- Unknown types and undeserializable payloads go straight to the DLQ, because retrying can't fix them.

### Envelope
AMQP properties carry `MessageId`, `Type` (wire name) and `CorrelationId` (the order id). Headers carry `causation-id`, `traceparent` (for Phase 7) and `occurred-at`. The body is the camelCase JSON payload.

### Transactional outbox
- `IMessageOutbox.Send/Publish` writes an `OutboxMessages` row into the service's DbContext, so the message commits or rolls back with the business change.
- `OutboxRelay` polls pending rows (100 ms in tests, 500 ms by default) and publishes with **publisher confirms**.
- Commands are published *mandatory*: if the target queue doesn't exist yet, the publish fails and the row stays pending until it does.
- Delivery is at-least-once.

### Inbox and exactly-once effects
- The consumer handles each delivery in **one SQL transaction**: inbox check → handler → the handler's outbox replies → inbox record → commit.
- A redelivered message finds its inbox row and is acknowledged without running the handler.
- A failed attempt rolls everything back, including rows written by the handler.
- The pipeline now also **discards a failed command's tracked changes**, so a consumer that saves after a business failure never commits half-applied state (e.g. a partial multi-line reservation).

### Orchestrated saga
`OrderFulfillmentSaga` (Ordering.Application) is a pure, persisted state machine, stored in `ordering.OrderFulfillments` with a `Version` concurrency token:

```
AwaitingStock --StockReserved--> AwaitingPayment --PaymentAuthorized--> AwaitingShipment --ShipmentCreated--> Completed
     |                                |                                      |
StockReservationFailed           PaymentDeclined                        (timeout)
     v                                v  + ReleaseStock                      v  + ReleaseStock + RefundPayment
   Failed                           Failed                                 Failed (order Cancelled)
Customer cancel at any running step -> Cancelled + ReleaseStock (+ RefundPayment once paid)
```

- **Starting:** the saga starts in the same transaction that places the order (an `OrderPlaced` domain event handler). Customer cancellation compensates in the same transaction (an `OrderStatusChanged` handler).
- **Timeouts:** every step has a deadline (`Ordering:Fulfillment:StepTimeout`, default 2 min). A worker times out stalled sagas and compensates.
- **At-least-once replies:**
  - Duplicates never move the saga backwards.
  - A `StockReserved` arriving after failure or cancellation triggers `ReleaseStock`.
  - A `PaymentAuthorized` arriving after failure or cancellation triggers `RefundPayment`.
- **Idempotent participants:** reserve and release are idempotent per order (Phase 2). Payment and Shipping have a unique `OrderId` and replay the recorded outcome.

Orchestration was chosen over choreography because the workflow has a clear owner (the order), and one place to read, test and time it out beats behaviour spread across four services.

## Consequences
- Every participating DbContext calls `modelBuilder.AddMessagingTables()` and has a migration for them.
- HTTP-only integration tests set `RabbitMq:Enabled=false`. The `EndToEnd.Tests` project runs all four services against real SQL Server and RabbitMQ.
- **Not yet handled:** a shipment created after the order was cancelled by timeout is only logged; it needs a `CancelShipment` command. Processed outbox and inbox rows are never deleted. Both are tracked for Phase 9.
- Outbox relay instances don't coordinate. Running several relays can double-publish, which the inbox absorbs.

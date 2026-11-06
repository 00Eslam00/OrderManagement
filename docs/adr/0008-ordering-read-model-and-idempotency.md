# ADR-0008: Ordering read model, domain event dispatch and idempotent order placement

- Status: Accepted
- Date: 2026-11-07

## Context
Phase 1 builds the Ordering service with CQRS. Queries need a list view ("my orders") that doesn't load aggregates, and clients retrying `POST /orders` (timeouts, flaky networks) must not create duplicate orders.

## Decisions

### Domain events are dispatched in-process, before commit
`OrderingDbContext.SaveChangesAsync` collects domain events from tracked aggregates, clears them, and dispatches them through `IDomainEventDispatcher` (in `BuildingBlocks.Application`, independent of MediatR). It repeats until no events remain, then commits once.

### The list view is a projection updated in the same transaction
`OrderSummaryProjection` handles `OrderPlaced` and `OrderStatusChanged` and writes the `ordering.OrderSummaries` table. Because it runs inside the same `SaveChanges`, the read model is always consistent with the write model, so there's no eventual-consistency lag yet.
- `GET /orders?customerId=` reads only `OrderSummaries`.
- `GET /orders/{id}` loads the aggregate with no tracking and maps it to a DTO. A detail view per order doesn't justify a second projection yet.

In Phase 3 the same dispatch point also writes integration events to the transactional outbox.

### Idempotency-Key on order placement
- `PlaceOrder` accepts an optional `Idempotency-Key` header, scoped per customer (`place-order:{customerId}:{key}`).
- The first request stores `(key, SHA-256 of the request body, orderId)` in `ordering.IdempotencyRecords`, in the same transaction as the order.
- A retry with the same key and body returns the original order id (201, same Location).
- The same key with a different body returns 409 `Idempotency.KeyReused`.
- Two concurrent first requests race on the primary key. The loser gets 409 `Concurrency.Duplicate`, and its retry returns the stored result.

### Optimistic concurrency
`Orders.RowVersion` (`rowversion`) detects lost updates. A stale write raises `DbUpdateConcurrencyException`, which the API maps to 409 `Concurrency.Conflict`.

## Consequences
- Simple and strongly consistent for now. If projections later become expensive or move to another store, they switch to consuming outbox or Kafka events. The handler code stays the same; only how it's triggered changes.
- Idempotency records grow forever. Phase 9 adds a cleanup job (e.g. delete records older than 24 hours).
- Until Identity (Phase 5), `customerId` comes from the request. Until Catalog (Phase 2), prices come from the request.

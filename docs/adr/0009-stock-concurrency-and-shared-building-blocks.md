# ADR-0009: Stock concurrency, retries, and shared persistence/web building blocks

- Status: Accepted
- Date: 2026-11-07

## Context
Inventory must never oversell: many orders can try to reserve the last units of a product at the same moment. With a second and third service arriving, Ordering's DbContext and API plumbing were also about to be copied twice.

## Decisions

### Optimistic concurrency on the aggregate root, with a Version token
- `StockItem.Version` is incremented on every state change and configured as the EF Core concurrency token.
- A plain `rowversion` is not enough here. Adding a reservation inserts only a `StockReservations` child row, so without a token that changes on the parent, two concurrent reservations would both commit.
- We verified this with a mutation test: removing the token makes the 50-parallel-reservations test fail.

### Retry stale writes from scratch
- `ConcurrencyRetryBehavior` (MediatR pipeline, between Validation and UnitOfWork) handles commands marked `IRetryOnConcurrencyConflict`.
- On `ConcurrencyConflictException` it discards tracked changes and re-runs handler + save. The handler re-reads current stock and re-applies the business rules, so a loser either succeeds against fresh data or fails with `Stock.Insufficient`.
- Defaults: 10 attempts, linear backoff of 15 ms × attempt plus jitter.
- Only idempotent, re-runnable commands opt in: reserve, release, fulfill, restock, expire, cancel order, and the Catalog update and deactivate commands. Commands with side effects outside the unit of work must not opt in.

Rejected: pessimistic `UPDLOCK` reads. They need explicit transactions spanning the read, which conflicts with the retrying execution strategy, and they serialize all access to hot products. If retry storms appear under real load (Phase 9 load tests), revisit with row-level locking for `ReserveStock` only.

### Reservations are idempotent per order and expire
- Same order and same quantity: no-op.
- Same order with a different quantity: 409.
- Release of an unknown reservation: no-op. Compensations can be retried safely.
- Reservations carry `ExpiresAt` (default TTL 15 minutes, `Inventory:ReservationTtl`). `ReservationExpiryWorker` runs `ExpireReservations` every 30 s in batches. It is safe on several instances because conflicts retry or become no-ops.

### Shared building blocks
- **`BuildingBlocks.Persistence`:** `ServiceDbContext` (domain event dispatch before commit, `DiscardChanges`, translation of `DbUpdateConcurrencyException` and SQL unique violations into `ConcurrencyConflictException` and `UniqueConstraintViolationException`), `AddServiceDbContext`, `MigrateDatabaseAsync`.
- **`BuildingBlocks.Web`:** `ToProblem`/`Match` for results, `GlobalExceptionHandler`, `AddServiceDefaults`/`UseServiceDefaults` (ProblemDetails, OpenAPI + Scalar, health).
- Application layers know only the Application-level exceptions. Architecture tests forbid them from referencing EF Core, SqlClient, Persistence or Web.

## Consequences
- Contention on a single very hot product costs retries (latency) rather than correctness.
- `GlobalExceptionHandler` now also maps model-binding `BadHttpRequestException` to 400. Previously, malformed JSON in Development surfaced as 500.

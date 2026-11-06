# Distributed Order Management System

Microservices on ASP.NET Core (.NET 9) using Clean Architecture and CQRS. RabbitMQ runs the
order workflows, Kafka streams events, and SignalR provides live tracking. Everything is built
test-first.

- Plan and phases: [docs/PLAN.md](docs/PLAN.md)
- Architecture decisions: [docs/adr](docs/adr)

## Prerequisites

- .NET SDK 9.0.3xx (pinned in `global.json`)
- Docker Desktop (local infrastructure and Testcontainers-based integration tests)

## Run the tests

```bash
dotnet test
```

## Start local infrastructure

```bash
docker compose -f deploy/docker-compose/docker-compose.infra.yml up -d
```

| Component | Address |
|---|---|
| SQL Server | `localhost,1433` (user `sa`, password from `.env`, default `Dev_Passw0rd!`) |
| RabbitMQ | AMQP `localhost:5672`, UI http://localhost:15672 (`oms` / `oms`) |
| Kafka | `localhost:9092`; UI http://localhost:8085 |
| Redis | `localhost:6379` |
| Jaeger | http://localhost:16686 (OTLP on 4317/4318) |
| Seq | http://localhost:5341 |

## Repository layout

```
src/BuildingBlocks/   shared kernel: Domain, Application (CQRS pipeline), Persistence (EF Core), Web (HTTP conventions)
src/Services/         Ordering, Inventory (Clean Architecture), Catalog (vertical slices)
tests/                unit, integration, architecture and end-to-end tests
deploy/               docker-compose, later Helm charts
docs/                 plan and ADRs
```

## Building blocks (Phase 0)

- `Entity<TId>`, `AggregateRoot<TId>` (collects domain events), `ValueObject`, `DomainEvent`
- `Result` / `Result<T>` with typed `Error`s (`Validation`, `NotFound`, `Conflict`, `Failure`) for expected failures. Exceptions are reserved for bugs and infrastructure faults.
- CQRS via MediatR: `ICommand`, `ICommand<T>`, `IQuery<T>` and their handlers
- Pipeline, registered with `services.AddCqrs(assembly)`: **Logging → Validation → ConcurrencyRetry (opt-in) → UnitOfWork (commands only) → Handler**
- `IDomainEventDispatcher` / `IDomainEventHandler<T>` for in-process domain events (used for read-model projections)
- `PagedResult<T>`
- **Persistence** (Phase 2): `ServiceDbContext` dispatches domain events before commit and translates EF/SQL errors into `ConcurrencyConflictException` / `UniqueConstraintViolationException`. `AddServiceDbContext<T>()` and `MigrateDatabaseAsync<T>()`.
- **Web** (Phase 2): `AddServiceDefaults()` / `UseServiceDefaults()` (problem details, exception handler, OpenAPI + Scalar, `/health`), plus `result.Match(...)` and `error.ToProblem()`.
- Architecture tests enforce the dependency rule for every service

## Ordering service (Phase 1)

Clean Architecture: `Ordering.Domain` → `Ordering.Application` → `Ordering.Infrastructure` → `Ordering.Api`.

- **Domain:** the `Order` aggregate with `OrderLine`, and the value objects `Money`, `Quantity` and `Address`, plus strongly typed ids. The state machine is `Pending → StockReserved → Paid → Shipped → Delivered`, with `Cancelled` and `Failed` branches. Every invalid transition is rejected.
- **Application:** the commands `PlaceOrder` (with idempotency) and `CancelOrder`; the queries `GetOrderById` and `GetCustomerOrders`.
- **Infrastructure:** EF Core 9 on SQL Server, schema `ordering`, with `rowversion` optimistic concurrency. The `OrderSummaries` read model is projected from domain events in the same transaction ([ADR-0008](docs/adr/0008-ordering-read-model-and-idempotency.md)).
- **API:** Minimal APIs under `/api/v1/orders`, RFC 9457 problem details with an error `code`, OpenAPI + Scalar UI, and `/health`.

### Run it

```bash
docker compose -f deploy/docker-compose/docker-compose.infra.yml up -d sqlserver
```

```bash
dotnet run --project src/Services/Ordering/Ordering.Api --launch-profile http
```

In Development, the database and its migrations are created on startup.

- API reference / try-it UI: http://localhost:5101/scalar/v1
- OpenAPI document: http://localhost:5101/openapi/v1.json
- Sample requests: [Ordering.Api.http](src/Services/Ordering/Ordering.Api/Ordering.Api.http)

| Method | Route | Result |
|---|---|---|
| POST | `/api/v1/orders` (optional `Idempotency-Key` header) | 201 + `Location`; 400 validation or domain rule; 409 key reused |
| GET | `/api/v1/orders/{id}` | 200 order with lines; 404 |
| GET | `/api/v1/orders?customerId=&page=&pageSize=` | 200 paged summaries, newest first |
| POST | `/api/v1/orders/{id}/cancel` `{ "reason": "..." }` | 204; 404; 409 invalid transition |

Interim shortcuts: `customerId` and prices still come from the request. Identity arrives in Phase 5. Catalog exists now, but Ordering is fed Catalog data in Phases 3–4.

## Inventory service (Phase 2)

Clean Architecture, like Ordering. `StockItem` holds on-hand stock and per-order reservations.

- **Never oversells:** a `Version` concurrency token plus automatic retry of stale writes. A test fires 50 parallel reservations at 10 units and expects exactly 10 to succeed ([ADR-0009](docs/adr/0009-stock-concurrency-and-shared-building-blocks.md)).
- **Idempotent reservations:** reservations are all-or-nothing across an order's lines, idempotent per order, and expire after `Inventory:ReservationTtl` (default 15 min). A background worker releases expired ones.

| Method | Route | Result |
|---|---|---|
| POST | `/api/v1/stock` `{ productId, initialQuantity }` | 201; 409 exists |
| GET | `/api/v1/stock/{productId}` | 200 on hand / reserved / available + reservations; 404 |
| POST | `/api/v1/stock/{productId}/restock` `{ quantity }` | 204; 404 |
| POST | `/api/v1/reservations` `{ orderId, items: [{ productId, quantity }] }` | 204; 404 unknown product; 409 `Stock.Insufficient` |
| DELETE | `/api/v1/reservations/{orderId}` | 204 (idempotent release) |
| POST | `/api/v1/reservations/{orderId}/fulfill` | 204; 404 no reservations |

## Catalog service (Phase 2)

A single project of vertical slices: `Features/Products/*.cs`, each with its request, validator, handler and endpoint. Product reads use `HybridCache` (in-process L1 + Redis L2). Writes commit first, then evict ([ADR-0010](docs/adr/0010-catalog-vertical-slices-and-hybrid-cache.md)).

| Method | Route | Result |
|---|---|---|
| POST | `/api/v1/products` `{ sku, name, description?, price, currency }` | 201; 400; 409 duplicate SKU |
| GET | `/api/v1/products/{id}` | 200 (cached); 404 |
| GET | `/api/v1/products?search=&includeInactive=&page=&pageSize=` | 200 paged, by name |
| PUT | `/api/v1/products/{id}` | 204; 404 |
| DELETE | `/api/v1/products/{id}` | 204 (soft delete) |

## Running the services

```bash
docker compose -f deploy/docker-compose/docker-compose.infra.yml up -d sqlserver redis
```

Each service runs in its own terminal:

```bash
dotnet run --project src/Services/Ordering/Ordering.Api --launch-profile http
```

```bash
dotnet run --project src/Services/Catalog/Catalog.Api --launch-profile http
```

```bash
dotnet run --project src/Services/Inventory/Inventory.Api --launch-profile http
```

| Service | Scalar UI | Requests file |
|---|---|---|
| Ordering | http://localhost:5101/scalar/v1 | [Ordering.Api.http](src/Services/Ordering/Ordering.Api/Ordering.Api.http) |
| Catalog | http://localhost:5102/scalar/v1 | [Catalog.Api.http](src/Services/Catalog/Catalog.Api/Catalog.Api.http) |
| Inventory | http://localhost:5103/scalar/v1 | [Inventory.Api.http](src/Services/Inventory/Inventory.Api/Inventory.Api.http) |

In Development each service creates its database (`Ordering`, `Catalog`, `Inventory`) and applies migrations on startup.

## Migrations

```bash
dotnet tool restore
```

Ordering (Inventory is the same with `Inventory` in the paths):

```bash
dotnet ef migrations add <Name> --project src/Services/Ordering/Ordering.Infrastructure --startup-project src/Services/Ordering/Ordering.Api --output-dir Persistence/Migrations
```

Catalog:

```bash
dotnet ef migrations add <Name> --project src/Services/Catalog/Catalog.Api --output-dir Data/Migrations
```

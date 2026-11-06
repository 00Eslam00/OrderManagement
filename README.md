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
src/BuildingBlocks/   shared kernel: Domain primitives, CQRS pipeline (MediatR)
src/Services/         one folder per microservice (from Phase 1)
tests/                unit, integration, architecture and end-to-end tests
deploy/               docker-compose, later Helm charts
docs/                 plan and ADRs
```

## Building blocks (Phase 0)

- `Entity<TId>`, `AggregateRoot<TId>` (collects domain events), `ValueObject`, `DomainEvent`
- `Result` / `Result<T>` with typed `Error`s (`Validation`, `NotFound`, `Conflict`, `Failure`) for expected failures. Exceptions are reserved for bugs and infrastructure faults.
- CQRS via MediatR: `ICommand`, `ICommand<T>`, `IQuery<T>` and their handlers
- Pipeline, registered with `services.AddCqrs(assembly)`: **Logging → Validation → UnitOfWork (commands only) → Handler**
- `IDomainEventDispatcher` / `IDomainEventHandler<T>` for in-process domain events (used for read-model projections)
- `PagedResult<T>`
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

Interim shortcuts: `customerId` and prices come from the request until Identity (Phase 5) and Catalog (Phase 2) exist.

### Migrations

```bash
dotnet tool restore
```

```bash
dotnet ef migrations add <Name> --project src/Services/Ordering/Ordering.Infrastructure --startup-project src/Services/Ordering/Ordering.Api --output-dir Persistence/Migrations
```

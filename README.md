# Distributed Order Management System

Microservices on ASP.NET Core (.NET 9) using Clean Architecture and CQRS. RabbitMQ runs the
order workflows, Kafka streams events, and SignalR provides live tracking. Everything is built
test-first.

- Plan and phases: [docs/PLAN.md](docs/PLAN.md)
- Architecture (C4 diagrams, order workflow): [docs/architecture.md](docs/architecture.md)
- Architecture decisions: [docs/adr](docs/adr)
- Operating it (alerts, deploy, rollback, replay): [docs/runbook.md](docs/runbook.md)

## Prerequisites

- .NET SDK 9.0.3xx (pinned in `global.json`)
- Docker Desktop (the whole system in compose, and Testcontainers-based integration tests)

## Run the tests

```bash
dotnet test
```

Docker must be running: integration and end-to-end tests start their own SQL Server, Redis, RabbitMQ and Kafka containers.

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
| OpenTelemetry Collector | OTLP `localhost:4317` (gRPC) / `4318` (HTTP): services export here |
| Jaeger (traces) | http://localhost:16686 |
| Prometheus (metrics) | http://localhost:9090 |
| Grafana (dashboards) | http://localhost:3000 ("OMS overview", no login locally) |
| Seq (logs) | http://localhost:5341 |

## Repository layout

```
src/BuildingBlocks/   shared kernel: Domain, Application (CQRS), Persistence (EF Core, outbox/inbox), Messaging (RabbitMQ), Streaming (Kafka), Web, Contracts (message attribute)
src/Contracts/        versioned integration messages shared by the services
src/Services/         Ordering, Inventory (Clean Architecture); Catalog, Payment, Shipping, Identity, Tracking (single project)
src/Gateway/          YARP gateway: the single entry point
src/Tools/Oms.Ops/    operator CLI: list and replay dead letters (image oms/ops)
requests/             walkthrough.http: the whole flow through the gateway
web/console/          OMS Console: the web frontend for customers, support and admins (React)
tests/                unit, integration, architecture and end-to-end tests; SystemTests (deployed system + chaos)
tests/load/           k6 smoke and load tests
deploy/docker/        container images: one Dockerfile for every .NET service, one for the UI (nginx)
deploy/docker-compose/ infra compose, and the whole system in compose (plus the ops tool, profile "tools")
deploy/observability/ OpenTelemetry Collector, Prometheus (+ alert rules) and Grafana configs, mounted by compose
.github/workflows/    ci.yml (pull requests), delivery.yml (publish, then verify the published images in compose)
docs/                 plan, architecture, runbook and ADRs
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
- **Messaging** (Phase 3): `IMessageOutbox` (transactional outbox), `IIntegrationMessageHandler<T>`, and `AddRabbitMqMessaging<TContext>()`, which wires the outbox relay and an inbox-backed consumer with retry tiers and a dead-letter queue.
- **Streaming** (Phase 4): `IMessageOutbox.Stream(event, key)` for durable stream events, `IStreamPublisher` for telemetry, and `AddKafkaStreaming<TContext>()`: outbox relay, plus a consumer that commits offsets only after processing, retries in place and dead-letters to `{topic}.dlt`.
- **Security** (Phase 5): `AddServiceDefaults()` validates JWTs and requires authentication by default; `admin` and `staff` policies; `ICurrentUser` for ownership rules in handlers.
- Architecture tests enforce the dependency rule for every service

## Ordering service (Phase 1)

Clean Architecture: `Ordering.Domain` → `Ordering.Application` → `Ordering.Infrastructure` → `Ordering.Api`.

- **Domain:** the `Order` aggregate with `OrderLine`, and the value objects `Money`, `Quantity` and `Address`, plus strongly typed ids. The state machine is `Pending → StockReserved → Paid → Shipped → Delivered`, with `Cancelled` and `Failed` branches. Every invalid transition is rejected.
- **Application:** the commands `PlaceOrder` (with idempotency) and `CancelOrder`; the queries `GetOrderById` and `GetCustomerOrders`.
- **Infrastructure:** EF Core 9 on SQL Server, schema `ordering`, with `rowversion` optimistic concurrency. The `OrderSummaries` read model is projected from domain events in the same transaction ([ADR-0008](docs/adr/0008-ordering-read-model-and-idempotency.md)).
- **API:** Minimal APIs under `/api/v1/orders`, RFC 9457 problem details with an error `code`, OpenAPI + Scalar UI, and `/health`.

Run it as described in [Running the services](#running-the-services).

| Method | Route | Result |
|---|---|---|
| POST | `/api/v1/orders` (optional `Idempotency-Key` header) | 201 + `Location`; 400 validation or domain rule; 409 key reused |
| GET | `/api/v1/orders/{id}` | 200 order with lines; 404 |
| GET | `/api/v1/orders?customerId=&page=&pageSize=` | 200 paged summaries, newest first |
| POST | `/api/v1/orders/{id}/cancel` `{ "reason": "..." }` | 204; 404; 409 invalid transition |

The customer is the caller (JWT `sub`). Customers see only their own orders; staff pass `?customerId=` to list anyone's.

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

## Order workflow over RabbitMQ (Phase 3)

Placing an order starts an orchestrated **saga** in Ordering. It drives Inventory, Payment and Shipping through RabbitMQ commands and replies, and compensates on failure ([ADR-0011](docs/adr/0011-rabbitmq-messaging-and-order-saga.md)):

```
PlaceOrder ─► ReserveStock ─► AuthorizePayment ─► CreateShipment ─► FulfillStock      order: Shipped
                 │ fails          │ declined          │ no reply in time
                 ▼                ▼                   ▼
              Failed      Failed + ReleaseStock   Cancelled + ReleaseStock + RefundPayment
Customer cancel at any step ─► ReleaseStock (+ RefundPayment once paid)
```

- **Reliable delivery:**
  - A transactional outbox with publisher confirms gets every message out.
  - An inbox gives exactly-once effects: the handler, its replies and the inbox record commit in one transaction.
  - Failures move through retry tiers (1 s / 5 s / 30 s), then into `{service}.dlq`.
- **Safe under duplicates and races:**
  - Late or duplicate replies are ignored, or compensated if they land after the order gave up.
  - Every step has a timeout (`Ordering:Fulfillment:StepTimeout`, default 2 min).
- **Payment** (`:5104`) uses a simulated gateway. It declines totals above `Payment:Gateway:DeclineAmountsAbove` (5000 by default) and customers listed in `DeclinedCustomerIds`. `GET /api/v1/payments/{orderId}` shows the outcome.
- **Shipping** (`:5105`) creates a shipment with a tracking number. `GET /api/v1/shipments/{orderId}`.
- **Broker UI:** RabbitMQ management at http://localhost:15672 (`oms` / `oms`). Each service has a queue, `.retry.N` queues and a `.dlq`.

## Event streaming over Kafka (Phase 4)

Kafka carries ordered, replayable **streams**, keyed by order id, so each order's events stay in order ([ADR-0012](docs/adr/0012-kafka-event-streaming.md)):

| Topic | Producer | Events |
|---|---|---|
| `order-events` | Ordering, via the outbox | `OrderPlaced`, then every `OrderStatusChanged` (StockReserved, Paid, Shipped, Delivered, Failed, Cancelled) |
| `shipment-events` | Shipping, via the outbox | `ShipmentStatusChanged`: Created, PickedUp, InTransit, Delivered |
| `shipment-locations` | Shipping, direct | `CourierLocationUpdated`: GPS position and progress (1-day retention) |

- **Courier simulator:** Shipping moves each parcel from the warehouse to its address. It waits `Shipping:Courier:PickupDelay`, then moves `1/StepsToDeliver` of the route every `TickInterval`. `GET /api/v1/shipments/{orderId}` shows status, progress and position.
- **Delivery:** Ordering consumes `shipment-events` and marks the order **Delivered**. The full lifecycle is now Pending, StockReserved, Paid, Shipped, Delivered.
- **Safe consumption:**
  - Offsets are committed only after an event's effects commit.
  - Failures are retried in place, then sent to `{topic}.dlt`.
  - A new consumer group replays from the beginning.
- **Kafka UI:** http://localhost:8085 lets you browse topics, partitions and messages.

## Identity and gateway (Phase 5)

All traffic goes through the **gateway** at `http://localhost:5100` ([ADR-0013](docs/adr/0013-identity-tokens-and-gateway.md)). Walk through the whole system with [requests/walkthrough.http](requests/walkthrough.http).

**Identity** (`:5106`):

| Method | Route | |
|---|---|---|
| POST | `/api/v1/auth/register` `{ email, password, fullName }` | 201; 400 weak password; 409 duplicate |
| POST | `/api/v1/auth/login` `{ email, password }` | 200 `{ accessToken, refreshToken, … }`; 401; 403 locked out (5 failures) |
| POST | `/api/v1/auth/refresh` `{ refreshToken }` | 200 rotated pair; 401 (reuse revokes the whole session) |
| POST | `/api/v1/auth/logout` `{ refreshToken }` | 204 |
| GET | `/api/v1/users/me` | 200 profile and roles |
| POST | `/api/v1/users/{id}/roles` `{ role }` | 204 (admin only) |

Access tokens are RS256 JWTs (15 min) verified by every service via the JWKS at `/.well-known/jwks.json`. In Development an admin is seeded: `admin@oms.local` / `Admin_Passw0rd!`.

**Who may do what:**

| | Anonymous | Customer | Support | Admin |
|---|---|---|---|---|
| Browse products | ✓ | ✓ | ✓ | ✓ |
| Change products, stock | | | | ✓ |
| Place orders | | ✓ | ✓ | ✓ |
| See or cancel an order, see its payment or shipment | | own only (others return 404) | any | any |

**Gateway:**
- Routes each `/api/v1/*` prefix to its service.
- Rate limits: 100 requests per minute per user, and 10 per minute per IP on auth routes (429 with `Retry-After`).
- Adds and forwards `X-Correlation-Id`.

## Live tracking with SignalR (Phase 6)

**Tracking** (`:5107`) consumes the three Kafka streams into a per-order projection and pushes changes to browsers over **SignalR** ([ADR-0014](docs/adr/0014-live-tracking-with-signalr.md)).

- **Hub:** `/hubs/tracking`, reached through the gateway with WebSockets. Call `Track(orderId)` to get a snapshot and then live pushes:
  - `OrderStatusChanged`
  - `ShipmentStatusChanged`
  - `CourierMoved` (throttled to one per second per order; the arrival always gets through)
- **Access:** customers track only their own orders; staff can track any.
- **Snapshot over HTTP:** `GET /api/v1/tracking/{orderId}`.
- **Scale-out:** several Tracking instances share a Redis backplane, so a push reaches the browser whichever instance consumed the event.
- **UI:** the [OMS Console](#web-console) follows every order live: status, timeline, progress and the courier on a map.

> **Security:** SignalR's Redis backplane is pinned to 9.0.23 for CVE-2026-114147. Hosts also need the **ASP.NET Core 9.0.23+ runtime** (or .NET 10.0.15+); see ADR-0014.

## Observability and resilience (Phase 7)

Every service exports traces, metrics and logs over **OpenTelemetry** to a collector, which fans them out to Jaeger,
Prometheus/Grafana and Seq ([ADR-0015](docs/adr/0015-observability-with-opentelemetry.md)).

- **One trace per order, across brokers:** the outbox stores the `traceparent`, relays send it as a producer span,
  and consumers continue it. Jaeger shows gateway → ordering → RabbitMQ → inventory → payment → shipping → Kafka →
  tracking, with the SQL of each step.
- **Dashboard:** Grafana's **OMS overview** shows:
  - HTTP rate, errors and p95 per service;
  - messages handled by outcome (succeeded, duplicate, retried, dead-lettered) and handling time per type;
  - outbox send failures, rate limiting, and runtime (memory, CPU, GC, thread pool, connections).
- **Logs:** Seq has every service's logs with `TraceId`, so you can jump between a trace and its logs.

Resilience and shutdown ([ADR-0016](docs/adr/0016-health-resilience-and-graceful-shutdown.md)):

- **Probes:**
  - `/health/live` checks nothing; it fails only if the process itself is wedged.
  - `/health/ready` checks the database, RabbitMQ consumer, Kafka consumer and shutdown, with a JSON report.
- **Gateway:** probes each service's readiness. When a service is unready or down it answers **503** at once
  instead of timing out.
- **Payment → card processor:** retry, circuit breaker and timeout (Polly). Authorization is idempotent per order,
  so retries never double-charge. To see it work:

  ```powershell
  $env:Payment__Gateway__TransientFailureRate = "0.3"; dotnet run --project src/Services/Payment/Payment.Api --launch-profile http
  ```

- **Graceful shutdown:** on stop, consumers take no new messages, let in-flight ones finish and ack or commit
  (within `Shutdown:Timeout`, 30 s), and requeue only what can't finish in time.

## Docker (Phase 8)

The whole system runs from container images with docker compose ([ADR-0017](docs/adr/0017-containers-and-kubernetes.md);
Kubernetes was removed later, [ADR-0019](docs/adr/0019-remove-kubernetes.md)).

- **Images:**
  - .NET services use chiseled Ubuntu: no shell, non-root, read-only binaries, about 175 MB.
  - The UI runs on unprivileged nginx. It proxies `/api` and `/hubs` to the gateway and sends security headers.
- **Migrations** run on startup in compose (`Database:ApplyMigrationsOnStartup`). A release can run them as a
  one-off step instead, from the same image with `--Database:MigrateAndExit=true`.
- **Probes and shutdown:** `/health/live` and `/health/ready` on every service; the gateway's active health checks
  take unready instances out of rotation, and a stop drains in-flight messages.

Stop the IDE-run services first (same ports), then:

```powershell
docker compose -f deploy/docker-compose/docker-compose.yml up -d --build
```

- UI: http://localhost:5173
- API: http://localhost:5100
- Grafana, Jaeger, Seq, Prometheus, RabbitMQ and Kafka UI on the ports in [Start local infrastructure](#start-local-infrastructure).

Stop it, keeping the data (add `-v` to wipe the databases, queues and logs):

```powershell
docker compose -f deploy/docker-compose/docker-compose.yml down
```

## Hardening (Phase 9)

How the deployed system is verified and operated ([ADR-0018](docs/adr/0018-hardening-verification-and-operations.md)).

**System tests and chaos experiments** run against the compose stack: the journeys and access rules through the
gateway, then five experiments that break the system with `docker compose kill/stop` (crashed services, broker
outages, Identity down) and check that no order is lost, stuck or duplicated. Without the environment variables they
skip.

```powershell
$env:OMS_SYSTEM_URL = "http://localhost:5100"; $env:OMS_COMPOSE_FILE = "$PWD/deploy/docker-compose/docker-compose.yml"; dotnet test tests/SystemTests
```

**Load tests** (k6, in Docker). The smoke test works with the normal rate limits. The load test needs them lifted
first:

```powershell
docker run --rm -v ${PWD}/tests/load:/scripts -e BASE_URL=http://host.docker.internal:5100 grafana/k6:1.4.2 run /scripts/smoke.js
```

```powershell
$env:GATEWAY_PER_USER_LIMIT = 1000000; $env:GATEWAY_AUTH_LIMIT = 100000; docker compose -f deploy/docker-compose/docker-compose.yml up -d gateway
```

```powershell
docker run --rm -v ${PWD}/tests/load:/scripts -e BASE_URL=http://host.docker.internal:5100 grafana/k6:1.4.2 run /scripts/load.js
```

Restore the limits afterwards:

```powershell
Remove-Item Env:GATEWAY_PER_USER_LIMIT, Env:GATEWAY_AUTH_LIMIT; docker compose -f deploy/docker-compose/docker-compose.yml up -d gateway
```

**Dead letters:** list them and replay them once the cause is fixed. The `ops` tool runs as a one-off container on
the compose network (profile `tools`, so `up` never starts it; the first `run` builds it):

```powershell
docker compose -f deploy/docker-compose/docker-compose.yml run --rm ops dlq list payment
```

```powershell
docker compose -f deploy/docker-compose/docker-compose.yml run --rm ops dlq replay payment
```

```powershell
docker compose -f deploy/docker-compose/docker-compose.yml run --rm ops dlt replay order-events
```

**Alerts:** Prometheus rules for errors, latency, dead letters, outbox failures and silent services, each linked to
its section in [the runbook](docs/runbook.md). Locally, see http://localhost:9090/alerts.

**Delivery** (`.github/workflows/delivery.yml`, on main and `v*` tags):

1. Publish every image to GHCR with an SBOM, provenance and a signed attestation; fail on fixable critical
   vulnerabilities (Trivy).
2. Run exactly those images with docker compose on the runner, then the system tests, the chaos experiments and the
   k6 smoke test against them.

## Web console

The **OMS Console** ([web/console](web/console), [ADR-0020](docs/adr/0020-oms-console.md)) is the frontend for the
whole system. It talks only to the gateway. What it calls, and what the backend doesn't offer yet:
[docs/frontend-integration-plan.md](docs/frontend-integration-plan.md).

- **Customers:** register, browse products, place orders, follow each one live to delivery, and cancel before it ships.
- **Support:** look up any customer's orders by order or customer id, and cancel them.
- **Admins:** also manage the catalog and stock, and grant roles.

With the backend running (compose, or the services from the IDE):

```bash
cd web/console && npm install && npm run dev
```

Open http://localhost:5173 and sign in as `admin@oms.local` / `Admin_Passw0rd!`, or register a customer. In compose
the same app is served by the `web` container on the same port. `npm run lint`, `npm test` and `npm run build`
are what CI and the image run.

## Running the services

```bash
docker compose -f deploy/docker-compose/docker-compose.infra.yml up -d
```

That includes the observability stack. The launch profiles point `OTEL_EXPORTER_OTLP_ENDPOINT` at the collector.
Without it (e.g. `docker compose ... up -d sqlserver redis rabbitmq kafka`) services simply export nothing.

Each service runs in its own terminal:

```bash
dotnet run --project src/Services/Identity/Identity.Api --launch-profile http
```

```bash
dotnet run --project src/Gateway/Gateway.Api --launch-profile http
```

```bash
dotnet run --project src/Services/Ordering/Ordering.Api --launch-profile http
```

```bash
dotnet run --project src/Services/Catalog/Catalog.Api --launch-profile http
```

```bash
dotnet run --project src/Services/Inventory/Inventory.Api --launch-profile http
```

```bash
dotnet run --project src/Services/Payment/Payment.Api --launch-profile http
```

```bash
dotnet run --project src/Services/Shipping/Shipping.Api --launch-profile http
```

```bash
dotnet run --project src/Services/Tracking/Tracking.Api --launch-profile http
```

| Service | Scalar UI | Requests file |
|---|---|---|
| Gateway | n/a (http://localhost:5100 fronts everything) | [walkthrough.http](requests/walkthrough.http) |
| Identity | http://localhost:5106/scalar/v1 | see walkthrough |
| Ordering | http://localhost:5101/scalar/v1 | [Ordering.Api.http](src/Services/Ordering/Ordering.Api/Ordering.Api.http) |
| Catalog | http://localhost:5102/scalar/v1 | [Catalog.Api.http](src/Services/Catalog/Catalog.Api/Catalog.Api.http) |
| Inventory | http://localhost:5103/scalar/v1 | [Inventory.Api.http](src/Services/Inventory/Inventory.Api/Inventory.Api.http) |
| Payment | http://localhost:5104/scalar/v1 | n/a (message-driven; one read endpoint) |
| Shipping | http://localhost:5105/scalar/v1 | n/a (message-driven; one read endpoint) |
| Tracking | http://localhost:5107/scalar/v1 | [web/console](web/console) (live) |

Start Identity first: the other services fetch its signing keys. In Development each service creates its database (`Identity`, `Ordering`, `Catalog`, `Inventory`, `Payment`, `Shipping`, `Tracking`) and applies migrations on startup.

To watch a whole order flow: stock a product in Inventory, place an order for it in Ordering, then poll `GET /api/v1/orders/{id}`. It reaches `Shipped` within about a second and `Delivered` once the courier arrives (about 25 seconds with the default courier settings).

## Migrations

```bash
dotnet tool restore
```

Ordering (Inventory is the same with `Inventory` in the paths):

```bash
dotnet ef migrations add <Name> --project src/Services/Ordering/Ordering.Infrastructure --startup-project src/Services/Ordering/Ordering.Api --output-dir Persistence/Migrations
```

Catalog, Payment, Shipping, Identity and Tracking (swap the service name):

```bash
dotnet ef migrations add <Name> --project src/Services/Catalog/Catalog.Api --output-dir Data/Migrations
```

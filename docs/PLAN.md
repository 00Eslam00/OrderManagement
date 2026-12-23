# Distributed Order Management System — Project Plan

Microservices with ASP.NET Core and Docker. RabbitMQ carries reliable workflows,
Kafka carries real-time event streams, SignalR pushes live tracking. Services use Clean
Architecture and CQRS. Everything is built test-first (see [TDD approach](#tdd-approach)).

Decisions are recorded as ADRs in [`docs/adr`](adr).

## Tech stack

| Area | Choice |
|---|---|
| Runtime | .NET 9, ASP.NET Core Minimal APIs ([ADR-0001](adr/0001-dotnet-9.md)) |
| Persistence | SQL Server, EF Core 9, one database per service ([ADR-0002](adr/0002-sql-server.md)) |
| CQRS | MediatR 12.x with pipeline behaviors ([ADR-0004](adr/0004-mediatr.md)) |
| Workflow messaging | RabbitMQ via `RabbitMQ.Client`; own outbox, inbox and saga ([ADR-0003](adr/0003-raw-rabbitmq-client.md)) |
| Event streaming | Kafka (KRaft) via `Confluent.Kafka`, JSON envelope ([ADR-0006](adr/0006-json-message-schemas.md)) |
| Cache / backplane | Redis |
| Identity | Custom Identity service on ASP.NET Core Identity issuing JWTs ([ADR-0005](adr/0005-custom-identity.md)) |
| Gateway | YARP |
| Live tracking | SignalR + Redis backplane, React UI |
| Observability | OpenTelemetry → Collector → Jaeger (traces), Prometheus/Grafana (metrics), Seq (logs) ([ADR-0015](adr/0015-observability-with-opentelemetry.md)) |
| Containers | Docker images for SQL Server, Redis, RabbitMQ, Kafka (local: Docker Desktop) |
| Orchestration | Docker Compose (Kubernetes was added in Phase 8 and removed later, ADR-0019) |
| CI/CD | GitHub Actions |
| Tests | xUnit, Shouldly, NSubstitute, Bogus, Testcontainers, WebApplicationFactory, NetArchTest, Verify, k6 |

## Services

| Service | Responsibility | Style |
|---|---|---|
| Ordering | Order lifecycle, order saga orchestrator | Full Clean Architecture + CQRS |
| Inventory | Stock reservation and release, concurrency | Full Clean Architecture + CQRS |
| Payment | Mock payment gateway, refunds | Clean Architecture (lighter) |
| Shipping | Shipments, courier GPS simulator | Clean Architecture (lighter) |
| Catalog | Products and prices | Vertical slices |
| Identity | Users, roles, JWT issuing | ASP.NET Core Identity |
| Tracking | Kafka → SignalR | Thin infrastructure service |
| Gateway | Routing, auth, rate limiting, WebSockets | YARP |

**RabbitMQ** carries commands and workflow steps (`ReserveStock`, `AuthorizePayment`,
`CreateShipment`, compensations) where per-message acks, retries and dead-lettering matter.
**Kafka** carries facts (`order-events`, `shipment-locations`) keyed by aggregate id, so each
order's events stay ordered and can be replayed by any consumer group.

## TDD approach

Outside-in, double loop: a failing acceptance test first, then red-green-refactor unit tests
until it passes. Domain tests are pure, handler tests use fakes, infrastructure tests use
Testcontainers, APIs use WebApplicationFactory. No production code without a failing test.

Definition of Done per phase: CI green, architecture tests pass, ≥85% coverage on Domain and
Application, ADRs for significant decisions, README updated.

## Phases

| # | Phase | Outcome |
|---|---|---|
| 0 ✅ | Foundations | Repo, building blocks, MediatR pipeline, architecture tests, docker-compose infra, CI |
| 1 ✅ | Ordering core | Order aggregate + state machine, commands/queries, EF Core on SQL Server, read model, idempotent API |
| 2 ✅ | Catalog & Inventory | Catalog with Redis caching; Inventory reservations with optimistic concurrency |
| 3 ✅ | RabbitMQ workflows | Contracts, outbox/inbox, retries + DLQ, order saga with compensation, Payment & Shipping services |
| 4 ✅ | Kafka streaming | Topic design, envelope, outbox → Kafka, courier simulator, manual offset commits, replay |
| 5 ✅ | Identity & Gateway | Custom Identity service (JWT + refresh tokens), YARP, policies, rate limiting |
| 6 ✅ | SignalR tracking | Tracking hub, per-order groups, Redis backplane, reconnect snapshots, React UI |
| 7 ✅ | Observability & resilience | Traces across HTTP/RabbitMQ/Kafka, dashboards, health probes, Polly, graceful shutdown |
| 8 ✅ | Docker & Kubernetes | Hardened images, whole system in compose; Helm charts and a local cluster (removed later, ADR-0019) |
| 9 ✅ | Hardening | System tests on the deployed cluster, chaos experiments, k6 load tests, DLQ/DLT replay tool, alerts + runbook, delivery pipeline (GHCR, SBOM, provenance, Trivy, system tests on the published images), C4 docs |

The Analytics consumer was dropped from scope.

# Architecture (C4)

The system at four zoom levels, from [C4](https://c4model.com): context, containers, components and deployment.
The order workflow follows as a sequence diagram. The decisions behind each part are in `docs/adr`. Operating it
is covered in [the runbook](runbook.md).

## 1. System context

```mermaid
C4Context
  title System context: Order Management System
  Person(customer, "Customer", "Browses the catalog, places orders, follows the delivery live")
  Person(staff, "Back office", "Manages products and stock, sees every order")
  Person(oncall, "On call", "Watches alerts, replays dead letters, deploys")
  System(oms, "Order Management System", "Takes orders and reserves stock, charges, ships and tracks them")
  System_Ext(psp, "Payment provider", "Authorizes and refunds payments (simulated in this repository)")
  System_Ext(obs, "Observability backends", "Traces, metrics, logs and alerts (Jaeger, Prometheus, Grafana, Seq)")

  Rel(customer, oms, "Uses", "HTTPS, WebSocket")
  Rel(staff, oms, "Manages", "HTTPS")
  Rel(oms, psp, "Authorizes, refunds")
  Rel(oms, obs, "Exports telemetry", "OTLP")
  Rel(oncall, obs, "Investigates")
  Rel(oncall, oms, "Operates", "docker compose, oms-ops")
```

## 2. Containers

Every service owns its schema and talks to the others only through messages. The gateway is the only way in.

```mermaid
C4Container
  title Containers
  Person(customer, "Customer / back office")
  System_Boundary(oms, "Order Management System") {
    Container(web, "OMS Console", "React, Vite, nginx", "Orders, live tracking, catalog, stock, roles")
    Container(gateway, "API gateway", "ASP.NET Core, YARP", "Routing, rate limits, correlation ids, health-aware load balancing")
    Container(identity, "Identity", "ASP.NET Core Identity", "Accounts; issues RS256 JWTs and rotating refresh tokens; JWKS")
    Container(catalog, "Catalog", "ASP.NET Core, vertical slices", "Products; hybrid cache (memory + Redis)")
    Container(ordering, "Ordering", "Clean Architecture, CQRS", "Orders, idempotent placement, fulfillment saga")
    Container(inventory, "Inventory", "Clean Architecture", "Stock, reservations with optimistic concurrency")
    Container(payment, "Payment", "ASP.NET Core", "Authorizations and refunds")
    Container(shipping, "Shipping", "ASP.NET Core", "Shipments; simulated courier")
    Container(tracking, "Tracking", "ASP.NET Core, SignalR", "Order and courier projection; live updates")
    ContainerDb(sql, "SQL Server", "One database per service", "State + outbox + inbox tables")
    ContainerQueue(rabbit, "RabbitMQ", "Commands and events", "Saga workflow; retry tiers and DLQ per service")
    ContainerQueue(kafka, "Kafka", "Event streams", "order-events, shipment-events, shipment-locations; DLT per topic")
    ContainerDb(redis, "Redis", "Cache, backplane", "Catalog L2 cache; SignalR backplane")
  }

  Rel(customer, web, "Uses", "HTTPS")
  Rel(web, gateway, "/api, /hubs", "HTTP, WebSocket")
  Rel(gateway, identity, "Routes")
  Rel(gateway, catalog, "Routes")
  Rel(gateway, ordering, "Routes")
  Rel(gateway, tracking, "Routes", "WebSocket")
  Rel(ordering, rabbit, "Saga commands / events", "AMQP")
  Rel(inventory, rabbit, "", "AMQP")
  Rel(payment, rabbit, "", "AMQP")
  Rel(shipping, rabbit, "", "AMQP")
  Rel(ordering, kafka, "Order events; reads shipment events")
  Rel(shipping, kafka, "Shipment status, courier positions")
  Rel(tracking, kafka, "Reads every stream")
  Rel(catalog, redis, "L2 cache")
  Rel(tracking, redis, "Backplane")
  UpdateLayoutConfig($c4ShapeInRow="4", $c4BoundaryInRow="1")
```

Not drawn: every service writes to its own database in SQL Server and validates tokens with Identity's JWKS. The
gateway also routes `/api/v1/stock`, `/payments` and `/shipments` to Inventory, Payment and Shipping.

## 3. Components: Ordering

Ordering is the most involved service: Clean Architecture layers, CQRS through MediatR, and the saga. The other
services use the same building blocks with fewer layers.

```mermaid
C4Component
  title Components: Ordering
  Container(gateway, "API gateway")
  ContainerQueue(rabbit, "RabbitMQ")
  ContainerQueue(kafka, "Kafka")
  ContainerDb(db, "Ordering database")
  Container_Boundary(ordering, "Ordering") {
    Component(api, "Endpoints", "Minimal APIs", "Place, get and list orders; Idempotency-Key")
    Component(app, "Application", "MediatR commands/queries", "Validation, logging and transaction behaviours")
    Component(domain, "Domain", "Order aggregate", "Status transitions, invariants, domain events")
    Component(saga, "Fulfillment saga", "Integration handlers", "Reserve, then pay, then ship; compensates on failure")
    Component(outbox, "Outbox relays", "Hosted services", "Publish stored messages to RabbitMQ / Kafka with confirms")
    Component(consumers, "Consumers + inbox", "Hosted services", "Retry tiers, dead-lettering, dedup by message id")
  }
  Rel(gateway, api, "HTTP")
  Rel(api, app, "Sends")
  Rel(app, domain, "Uses")
  Rel(app, db, "Saves state + outbox in one transaction", "EF Core")
  Rel(consumers, saga, "Dispatches")
  Rel(saga, db, "Saga state + outbox")
  Rel(outbox, db, "Reads pending")
  Rel(outbox, rabbit, "Commands")
  Rel(outbox, kafka, "Order events")
  Rel(rabbit, consumers, "Events")
  Rel(kafka, consumers, "Shipment events")
```

The architecture tests (`tests/Architecture.Tests`) enforce the dependency rule: Domain depends on nothing, and
Application doesn't depend on Infrastructure.

## 4. Order workflow

Placing an order is a database write. Everything after it is asynchronous and survives any single component
restarting. The chaos tests (ADR-0018) check that.

```mermaid
sequenceDiagram
  autonumber
  actor C as Customer
  participant G as Gateway
  participant O as Ordering
  participant I as Inventory
  participant P as Payment
  participant S as Shipping
  participant K as Kafka
  participant T as Tracking

  C->>G: POST /api/v1/orders (Idempotency-Key)
  G->>O: forward (JWT, X-Correlation-Id)
  O->>O: save Order(Pending) + saga + outbox
  O-->>C: 201 Created
  O->>K: order-placed
  O->>I: reserve-stock (RabbitMQ)
  alt in stock
    I-->>O: stock-reserved
    O->>P: authorize-payment
    alt authorized
      P-->>O: payment-authorized
      O->>S: create-shipment
      S-->>O: shipment-created
      O->>I: fulfill-stock
      S->>K: courier-location-updated (stream of positions)
      S->>K: shipment-status-changed (Delivered)
      K->>O: Delivered
    else declined
      P-->>O: payment-declined
      O->>I: release-stock (compensation)
    end
  else out of stock
    I-->>O: stock-reservation-failed
  end
  O->>K: order-status-changed (each step)
  K->>T: order and shipment events, positions
  T-->>C: SignalR: OrderStatusChanged, CourierMoved
```

Every arrow between services goes through an outbox (sender) and an inbox (receiver). Messages are published at
least once and processed effectively once.

## 5. Deployment

```mermaid
C4Deployment
  title Deployment: docker compose (locally, and on the CI runner against the published images)
  Deployment_Node(host, "Docker host", "compose project oms, one network") {
    Deployment_Node(edge, "Published ports", "localhost") {
      Container(webp, "web", "nginx-unprivileged", "5173 -> 8080")
      Container(gwp, "gateway", "YARP", "5100 -> 8080")
    }
    Deployment_Node(apps, "Services", "docker-compose.yml, oms/<name> images") {
      Container(svc, "identity, catalog, ordering, inventory, payment, shipping, tracking", "chiseled .NET images, non-root", "migrations on startup; /health/live, /health/ready")
    }
    Deployment_Node(infra, "Infrastructure", "docker-compose.infra.yml") {
      ContainerDb(sqlp, "sqlserver", "volume")
      ContainerQueue(rabbitp, "rabbitmq", "volume")
      ContainerQueue(kafkap, "kafka", "KRaft, volume")
      ContainerDb(redisp, "redis")
      Container(otel, "otel-collector, prometheus, grafana, jaeger, seq", "Observability", "configs in deploy/observability")
    }
  }
  Rel(gwp, svc, "HTTP, by service name")
  Rel(svc, sqlp, "TDS")
  Rel(svc, rabbitp, "AMQP")
  Rel(svc, kafkap, "Kafka protocol")
  Rel(svc, otel, "OTLP")
```

Only the gateway and the UI publish ports; everything else is reachable by name on the compose network. A
production host would keep the same images and swap the infrastructure stack for managed services (SQL Server,
RabbitMQ, Kafka, Redis): the services only need their addresses and credentials, as environment variables (ADR-0019).

## Quality attributes and where they are verified

| Attribute | Mechanism | Verified by |
|---|---|---|
| No lost or duplicated orders | Outbox, inbox, idempotency keys, saga compensation | Integration tests per service; `SystemTests` journeys; chaos tests |
| Survives a crashed service or broker | Durable queues, retry tiers, Degraded broker health, readiness | `ChaosTests` on compose (payment and ordering crashes, RabbitMQ and Kafka outages, Identity down) |
| Latency under load | Hybrid cache, async workflow, scalable stateless services | k6 `tests/load/load.js` thresholds |
| Security | JWT (RS256, JWKS), per-service authorization, rate limits, non-root chiseled images, only the gateway exposed | `AccessTests`, gateway and identity integration tests, `Deploy.Tests` |
| Operability | OpenTelemetry, alerts with runbook links, DLQ/DLT replay | `Deploy.Tests` (`OperationsTests`), replay integration tests |

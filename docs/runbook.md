# OMS runbook

For whoever is on call. Each alert in `deploy/observability/alerts.yml` links to its section here (a test keeps
them in step). The procedures after the alerts cover routine operations.

The system runs with docker compose (ADR-0019). Commands assume a shell at the repository root with the compose
file selected once, so plain `docker compose` addresses the system:

```powershell
$env:COMPOSE_FILE = "deploy/docker-compose/docker-compose.yml"
```

## Where to look

| Question | Tool | Locally |
|---|---|---|
| Is something wrong, and since when? | Grafana, dashboard "OMS overview" | http://localhost:3000 |
| Which alerts are firing? | Prometheus, `/alerts` | http://localhost:9090/alerts |
| Where did one request go? | Jaeger: search by service, or by the `X-Correlation-Id` from the response | http://localhost:16686 |
| What did the services log? | Seq: filter `CorrelationId = '…'` or `@Level = 'Error'` | http://localhost:5341 |
| What is queued or dead-lettered? | RabbitMQ management, Queues tab (`*.dlq`) | http://localhost:15672 |
| What is in a dead-letter queue, and why? | `docker compose run --rm ops dlq list <service>` | |
| Which containers run, and how healthy? | `docker compose ps -a`, `docker compose logs --tail 200 <service>`, `docker compose events` | |

Every response carries `X-Correlation-Id`. The same id is on the request's trace, on every log line, and on every
message the request caused, saga steps included.

Severity: **page** means act now (orders are failing, or will be lost from view). **ticket** means look at it
today.

## Alerts

### OmsHighErrorRate

More than 5% of a service's requests (health probes excluded) returned 5xx for 5 minutes.

1. Find the failing service: Grafana "OMS overview", panel "Error rate (5xx) by service". Then Jaeger: that
   service, tag `error=true`.
2. Open one failing trace. The red span shows whether the service itself failed or a dependency did (SQL, Redis,
   another service through the gateway).
3. Read the problem details: Seq, filter `@Level = 'Error' and @Resource.service.name = '<service>'`. The
   response's `traceId` is the trace.
4. Check the cause and fix it:
   - **A dependency is down.** `docker compose ps -a`. Readiness (`/health/ready`) takes an instance out of the
     gateway's rotation only when *its own* database is unreachable. A broker outage only shows as Degraded (see
     [Broker outages](#broker-outages)).
   - **A bad release.** If it started with a new version, roll back (see [Deploy and roll back](#deploy-and-roll-back)).
   - **The gateway returns 502/503 for a service.** The gateway can't reach it, or has marked it unhealthy. Check
     that service's container and logs. After a restart, the gateway re-admits it at its next active health probe
     (about 10–20 s).

### OmsSlowRequests

A service's p95 latency has been above 1 s for 10 minutes.

1. Grafana "OMS overview": "Slowest routes (p95)". Is it every route, or one? Did "Request rate by service" rise at
   the same time?
2. Jaeger: sort that service's traces by duration. The long span is the bottleneck: usually SQL (missing index,
   lock waits) or a slow downstream call.
3. **Every route is slow, and CPU is high** (`docker stats`). Scale out (see [Scale](#scale)).
4. **Every route is slow, but CPU is low.** Look for thread pool starvation
   ([OmsThreadPoolStarvation](#omsthreadpoolstarvation)) or a slow database.

### OmsRateLimitingSpike

The gateway has rejected more than 5 requests/s with 429 for 10 minutes. The limits are 100/min per user and
10 logins/min per client address.

1. Prometheus: `sum by (aspnetcore_rate_limiting_policy) (rate(aspnetcore_rate_limiting_requests_total{aspnetcore_rate_limiting_result!="acquired"}[5m]))`.
   It shows which policy is rejecting.
2. **The auth policy.** Credential stuffing, or every client sharing one address. The second means the gateway
   sees the proxy's address, not the client's: check `Gateway:TrustedProxies` against the proxy's network
   (ADR-0017).
3. **The per-user policy.** Seq shows which user (`sub`) is rejected. A misbehaving client should be contacted. If
   the limit is wrong, raise it: `GATEWAY_PER_USER_LIMIT` / `GATEWAY_AUTH_LIMIT` in compose, then
   `docker compose up -d gateway`.
4. Rejections are cheap: this alert is about users being blocked, not about load on the system.

### OmsMessagesDeadLettered

A service gave up on a message (ADR-0011, ADR-0012). A saga step didn't happen, so an order is stuck until
someone acts.

1. See what failed, and why:

   ```powershell
   docker compose run --rm ops dlq list <service>      # RabbitMQ: reason, exception, retry count, body
   ```

   For Kafka, look at the `{topic}.dlt` topic in the Kafka UI (http://localhost:8085). Its headers `x-exception`,
   `x-consumer-group` and `x-original-offset` say who failed and where.
2. Classify each message:
   - **Transient:** the database or a downstream service was down for longer than the retry tiers (seconds to
     minutes). Fixed already.
   - **A bug:** the same exception every time. Fix and deploy first, or the replay fails again.
   - **Poison:** `Unknown message type` or `Payload could not be deserialized`. A producer sent something this
     version can't read (a contract mismatch, ADR-0006). Deploy the consumer that understands it.
3. Replay once the cause is gone ([Replay dead letters](#replay-dead-letters)).
4. Check that the affected orders have moved on: `GET /api/v1/orders/{id}` as an admin, using the order id in the
   message body.

### OmsMessageRetriesHigh

More than 20% of a service's messages need a retry. Retries cover short outages, so this is an early warning
before messages start being dead-lettered.

1. Seq: `@Message like 'Handling % failed%' and @Resource.service.name = '<service>'`. The exception names the
   dependency. Grafana's "Retries and dead letters by type" shows which messages.
2. A dependency that is slow or flapping (SQL, Redis, Identity's JWKS) is the usual cause. Fix that.
3. Optimistic concurrency conflicts on stock (`DbUpdateConcurrencyException` in Inventory) are expected under
   contention on one product. They are retried and resolve on their own. Only act if they keep growing.

### OmsOutboxPublishFailing

A service can't hand messages to RabbitMQ or Kafka. Its requests still succeed, because the outbox stores the
messages in the same transaction (ADR-0011). Nothing is lost, but nothing moves: orders wait in their current
status.

1. Prometheus `messaging_system` says which broker. Then see [Broker outages](#broker-outages).
2. Once the broker is back, the relay catches up by itself, oldest first. Watch
   `oms_messaging_published_total{oms_outcome="published"}` rise.
3. If one message is stuck (the same message id fails every time), look for it in Seq (`OutboxRelay`). Payloads are
   bounded, so a message the broker rejects is a bug.

### OmsServiceStoppedReporting

A service sent telemetry 10 minutes ago and has sent nothing since. Either it is down, or its exporter is.

1. `docker compose ps -a <service>`.
2. **Exited or restarting.**
   - `docker compose logs --tail 200 <service>` shows why it stopped. Migrations run at startup, so a failed
     migration shows there too and stops the service.
   - Roll back if a release caused it.
3. **Running.** The collector or the network to it is the problem: see
   [OmsTelemetryPipelineDown](#omstelemetrypipelinedown).
4. **The service was removed or renamed on purpose.** The alert clears by itself after 10 minutes.

### OmsThreadPoolStarvation

More than 100 work items have been queued on a service's thread pool for 5 minutes. Requests wait for a thread
instead of running.

1. This almost always means blocking calls (`.Result`, `.Wait()`, sync I/O) in a hot path. Capture the stacks with
   `dotnet-stack` or `dotnet-dump`. The images have no shell, so run the tools from a container that shares the
   service's process namespace:
   `docker run --rm -it --pid container:oms-<service>-1 mcr.microsoft.com/dotnet/sdk:9.0 bash`.
2. Short term: scale out (see [Scale](#scale)) to share the load.
3. File the blocking call as a bug, with the stack that shows it.

### OmsTelemetryPipelineDown

Prometheus can't scrape the OpenTelemetry Collector. **Every other alert is blind** while this one fires.

1. `docker compose ps -a otel-collector`; `docker compose logs --tail 200 otel-collector`.
2. A config error shows in the logs at startup. The config is `deploy/observability/otel-collector.yaml`.
3. Services buffer and drop telemetry while the collector is gone. Requests are not affected.

## Procedures

### Deploy and roll back

The delivery workflow publishes every image to GHCR, tagged with the commit (and the version for `v*` tags), after
the system and chaos tests pass against exactly those images. Tags are immutable: never reuse one.

- **Deploy a change locally:** `docker compose up -d --build <service>` (or without a service, everything that
  changed). Migrations run at startup.
- **Run a published version:** compose runs `oms/<service>:dev`, so point that name at the published image and
  start it without building:

  ```powershell
  docker pull ghcr.io/<owner>/oms/ordering:<commit>; docker tag ghcr.io/<owner>/oms/ordering:<commit> oms/ordering:dev
  docker compose up -d --no-build ordering
  ```

- **Roll back:** the same, with the previous commit's tag (or check out the previous commit and
  `docker compose up -d --build`).
- Migrations are not reverted, so they stay backward compatible for one release: expand first, contract in the
  next. A rollback then runs old code against the new schema. To migrate as a separate step before the new version
  serves: `docker compose run --rm <service> --Database:MigrateAndExit=true`.

### Scale

- Every service except the gateway and the UI can run several instances:
  `docker compose up -d --no-recreate --scale catalog=3`. Only the gateway and the UI publish ports, and the gateway
  reaches services by name, which Docker's DNS spreads across instances.
- **Tracking** never usefully has more instances than its topics have partitions; SignalR fans out over the Redis
  backplane, so it needs no sticky sessions.
- **Inventory, Payment and Shipping** compete on their RabbitMQ queue: more instances drain a backlog faster.

### Replay dead letters

Fix the cause first. A replayed message that fails again is dead-lettered again after its retries (once: replay
takes only what was in the queue when it started).

```powershell
docker compose run --rm ops dlq list payment                # what is there and why
docker compose run --rm ops dlq replay payment --max 50     # back to the "payment" queue, fresh retry count
docker compose run --rm ops dlt replay order-events         # Kafka: order-events.dlt onto order-events
```

- The tool (`src/Tools/Oms.Ops`, image `oms/ops`) runs as a one-off container on the compose network, with the
  brokers' in-network addresses. It is in the `tools` profile, so `up` never starts it; the first `run` builds it.
- Replays are safe to repeat. Every consumer has an inbox keyed by message id, so a message that was handled
  already is acknowledged and dropped.
- A Kafka replay goes to **every** consumer group of that topic. The groups that handled it the first time drop it
  in their inbox. The replay remembers where it stopped (consumer group `oms-replay.<topic>`).
- **Poison messages** (`Unknown message type`) only succeed after deploying a consumer that knows the type. Until
  then, leave them in the queue.

### Broker outages

The outbox decouples requests from the brokers (ADR-0011, ADR-0018), and the chaos tests prove it.

- **RabbitMQ down.**
  - Orders are still accepted, and stay `Pending`.
  - Readiness reports `Degraded`, not `Unhealthy`, so instances stay in the gateway's rotation.
  - When RabbitMQ is back (`docker compose start rabbitmq`), consumers reconnect and the outboxes drain.
  - Check: `docker compose ps rabbitmq`; `GET /health/ready` on any service shows the `rabbitmq` entry as
    Degraded.
- **Kafka down.**
  - Delivery updates and live tracking pause, and the order stays `Shipped`.
  - Shipping keeps writing courier positions to its outbox. Kafka consumers resume from their committed offsets.
  - Nothing is lost.
- **SQL Server down.** This one does take services out of rotation: each service needs its own database. Restore
  SQL Server first; every other component recovers by itself.
- **Identity down.**
  - Signed-in users keep working: services validate tokens with the signing keys they cached.
  - Sign-in and refresh fail fast (within the gateway's 2 s connect timeout) with 502, 503 or 504.

### Rotate the token signing key

Identity signs access tokens with one RSA key. Its `kid` is derived from the public key, and services fetch it
from `/.well-known/jwks.json` (ADR-0013).

1. Provide the new key:
   - **Outside Development** it comes from `Identity__SigningKey__PrivateKeyPem` (a secret store in production):
     set the new PEM and restart Identity.
   - **In compose (Development)** Identity generates a key into the `identity-keys` volume when none exists. Delete
     it and restart:
     `docker run --rm -v oms_identity-keys:/keys busybox rm /keys/identity-signing.pem`, then
     `docker compose restart identity`.
2. Effect: access tokens signed with the old key fail validation (401). Clients use their refresh token, which
   Identity stores and which doesn't depend on the key. Sign-in is not needed. Services re-fetch the JWKS when
   they see an unknown `kid`.
3. Do it outside peak hours: every client refreshes once. Access tokens last 15 minutes, so after that no old
   token is left anyway.

### Rebuild a read model

The tracking projection, and any other Kafka-fed read model, can be rebuilt from the stream (ADR-0012):

1. Stop the consumer (`docker compose stop tracking`), empty its projection tables and its inbox, and reset its
   group (named after the service, e.g. `tracking`) to the start:
   `docker compose exec kafka /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server localhost:9092 --group tracking --all-topics --reset-offsets --to-earliest --execute`.
2. Start it again (`docker compose start tracking`). It reads every topic from the earliest retained offset and
   rebuilds the same state (a test covers this with a brand-new group). The inbox must be emptied with the
   projection, or it skips every event as already handled.

### Load and chaos testing

These run against the compose stack, locally and in the delivery workflow.

```powershell
$env:OMS_SYSTEM_URL = "http://localhost:5100"; $env:OMS_COMPOSE_FILE = "$PWD/deploy/docker-compose/docker-compose.yml"
dotnet test tests/SystemTests                                                          # journeys + chaos
$env:GATEWAY_PER_USER_LIMIT = 1000000; $env:GATEWAY_AUTH_LIMIT = 100000; docker compose up -d gateway
docker run --rm -v ${PWD}/tests/load:/scripts -e BASE_URL=http://host.docker.internal:5100 grafana/k6:1.4.2 run /scripts/load.js
Remove-Item Env:GATEWAY_PER_USER_LIMIT, Env:GATEWAY_AUTH_LIMIT; docker compose up -d gateway   # limits back
```

The load test's thresholds are the service levels this runbook defends:

- fewer than 1% failed requests;
- p95 under 300 ms for a catalog search and under 500 ms to place an order;
- every order shipped, with p95 under 10 s from placement to shipped.

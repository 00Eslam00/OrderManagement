# OMS runbook

For whoever is on call. Each alert in `deploy/helm/oms-infra/files/observability/alerts.yml` links to its section
here (a test keeps them in step). The procedures after the alerts cover routine operations.

Commands assume the `oms` namespace and a shell at the repository root. In a real cluster, use its tools in place
of `port-forward.ps1`.

## Where to look

| Question | Tool | Locally |
|---|---|---|
| Is something wrong, and since when? | Grafana, dashboard "OMS overview" | `./deploy/k8s/port-forward.ps1`, then http://localhost:3000 |
| Which alerts are firing? | Prometheus, `/alerts` | http://localhost:9090/alerts |
| Where did one request go? | Jaeger: search by service, or by the `X-Correlation-Id` from the response | http://localhost:16686 |
| What did the services log? | Seq: filter `CorrelationId = '…'` or `@Level = 'Error'` | http://localhost:5341 |
| What is queued or dead-lettered? | RabbitMQ management, Queues tab (`*.dlq`) | http://localhost:15672 |
| What is in a dead-letter queue, and why? | `./deploy/k8s/replay.ps1 dlq list <service>` | |
| Pods, restarts, events | `kubectl -n oms get pods`, `kubectl -n oms describe pod <pod>`, `kubectl -n oms get events --sort-by=.lastTimestamp` | |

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
   - **A dependency is down.** `kubectl -n oms get pods`. Readiness (`/health/ready`) takes a pod out of rotation
     only when *its own* database is unreachable. A broker outage only shows as Degraded (see
     [Broker outages](#broker-outages)).
   - **A bad release.** If it started with a rollout (`kubectl -n oms rollout history deploy/<service>`), roll
     back (see [Deploy and roll back](#deploy-and-roll-back)).
   - **The gateway returns 502/503 for a service.** The gateway can't reach it, or has marked it unhealthy. Check
     that service's pods and readiness.

### OmsSlowRequests

A service's p95 latency has been above 1 s for 10 minutes.

1. Grafana "OMS overview": "Slowest routes (p95)". Is it every route, or one? Did "Request rate by service" rise at
   the same time?
2. Jaeger: sort that service's traces by duration. The long span is the bottleneck: usually SQL (missing index,
   lock waits) or a slow downstream call.
3. **Every route is slow, and CPU is high.** Scale out (see [Scale](#scale)). Check the HPA:
   `kubectl -n oms get hpa`.
4. **Every route is slow, but CPU is low.** Look for thread pool starvation
   ([OmsThreadPoolStarvation](#omsthreadpoolstarvation)) or a slow database.

### OmsRateLimitingSpike

The gateway has rejected more than 5 requests/s with 429 for 10 minutes. The limits are 100/min per user and
10 logins/min per client address.

1. Prometheus: `sum by (aspnetcore_rate_limiting_policy) (rate(aspnetcore_rate_limiting_requests_total{aspnetcore_rate_limiting_result!="acquired"}[5m]))`.
   It shows which policy is rejecting.
2. **The auth policy.** Credential stuffing, or every client sharing one address. The second means the gateway
   sees the proxy's address, not the client's: check `Gateway:TrustedProxies` against the load balancer's range
   (ADR-0017).
3. **The per-user policy.** Seq shows which user (`sub`) is rejected. A misbehaving client should be contacted. If
   the limit is wrong, raise it: `gateway.rateLimits` in the chart.
4. Rejections are cheap: this alert is about users being blocked, not about load on the system.

### OmsMessagesDeadLettered

A service gave up on a message (ADR-0011, ADR-0012). A saga step didn't happen, so an order is stuck until
someone acts.

1. See what failed, and why:

   ```powershell
   ./deploy/k8s/replay.ps1 dlq list <service>          # RabbitMQ: reason, exception, retry count, body
   ```

   For Kafka, look at the `{topic}.dlt` topic. Its headers `x-exception`, `x-consumer-group` and
   `x-original-offset` say who failed and where.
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

1. `kubectl -n oms get pods -l app.kubernetes.io/name=<service>`.
2. **No pods, or CrashLoopBackOff.**
   - `kubectl -n oms logs <pod> --previous` shows why it crashed.
   - `kubectl -n oms logs <pod> -c migrate` shows a failed migration. The init container runs migrations, so a
     failed migration blocks the pod.
   - Roll back if a release caused it.
3. **Pods running and ready.** The collector or the network to it is the problem: see
   [OmsTelemetryPipelineDown](#omstelemetrypipelinedown).
4. **The service was removed or renamed on purpose.** The alert clears by itself after 10 minutes.

### OmsThreadPoolStarvation

More than 100 work items have been queued on a service's thread pool for 5 minutes. Requests wait for a thread
instead of running.

1. This almost always means blocking calls (`.Result`, `.Wait()`, sync I/O) in a hot path. Capture the stacks:
   `dotnet-stack` or `dotnet-dump` from an ephemeral debug container:
   `kubectl -n oms debug -it <pod> --image=mcr.microsoft.com/dotnet/sdk:9.0 --target=<service>`.
2. Short term: scale out (see [Scale](#scale)) to share the load.
3. File the blocking call as a bug, with the stack that shows it.

### OmsTelemetryPipelineDown

Prometheus can't scrape the OpenTelemetry Collector. **Every other alert is blind** while this one fires.

1. `kubectl -n oms get pods -l app.kubernetes.io/name=otel-collector`; `kubectl -n oms logs deploy/otel-collector`.
2. A config error shows in the logs at startup. The config is `deploy/helm/oms-infra/files/observability/otel-collector.yaml`,
   shared with compose.
3. Services buffer and drop telemetry while the collector is gone. Requests are not affected.

## Procedures

### Deploy and roll back

Images are tagged with the version or commit and are immutable. Never reuse a tag.

```powershell
./deploy/k8s/build-images.ps1 -Tag 1.4.2                   # or let the delivery workflow publish to GHCR
./deploy/k8s/deploy.ps1 -Tag 1.4.2 -SkipInfra
```

- The rollout waits for readiness, with `maxUnavailable: 0`. Each pod migrates its database in an init container
  before it starts. Migrations must stay backward compatible for one release: expand first, contract in the next
  release. A rollback then runs old code against the new schema.
- **Roll back:**

  ```powershell
  helm -n oms history oms
  helm -n oms rollback oms <revision> --wait
  ```

  Migrations are not reverted. That is why they are expand-only.
- In CI, `delivery.yml` deploys to staging only after the system tests and the chaos tests pass against the same
  images in a kind cluster.

### Scale

- **Gateway, Catalog and Ordering** scale on CPU (HPA, 2–6 replicas): `kubectl -n oms get hpa`. To set the
  range, change `services.<name>.autoscaling` in the chart.
- **Inventory, Payment and Shipping** (RabbitMQ queue length) **and Tracking** (Kafka lag) scale with KEDA when
  `keda.enabled=true`. Tracking never has more pods than its topic has partitions, so add partitions first.
- To scale by hand in an emergency: `kubectl -n oms scale deploy/<name> --replicas=N`. The next `deploy.ps1`
  restores the chart's value (`--force-conflicts`).
- The gateway is stateless. SignalR fans out over the Redis backplane, so Tracking pods need no sticky sessions.

### Replay dead letters

Fix the cause first. A replayed message that fails again is dead-lettered again after its retries (once: replay
takes only what was in the queue when it started).

```powershell
./deploy/k8s/replay.ps1 dlq list payment                   # what is there and why
./deploy/k8s/replay.ps1 dlq replay payment --max 50        # back to the "payment" queue, fresh retry count
./deploy/k8s/replay.ps1 dlt replay order-events            # Kafka: order-events.dlt onto order-events
```

- The tool runs in the cluster as a one-off pod (image `oms/ops`, pass `-Image` and `-PullPolicy` to pick a
  tag), with the same RabbitMQ Secret as the services.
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
  - Readiness reports `Degraded`, not `Unhealthy`, so pods stay in rotation.
  - When RabbitMQ is back, consumers reconnect and the outboxes drain.
  - Check: `kubectl -n oms get pods rabbitmq-0`; `GET /health/ready` on any service shows the `rabbitmq` entry as
    Degraded.
- **Kafka down.**
  - Delivery updates and live tracking pause, and the order stays `Shipped`.
  - Shipping keeps writing courier positions to its outbox. Kafka consumers resume from their committed offsets.
  - Nothing is lost.
- **SQL Server down.** This one does take services out of rotation: each service needs its own database. Restore
  SQL Server first; every other component recovers by itself.
- **Identity down.**
  - Signed-in users keep working: services validate tokens with the signing keys they cached.
  - Sign-in and refresh fail fast with 503 from the gateway.

### Rotate the token signing key

Identity signs access tokens with one RSA key. Its `kid` is derived from the public key, and services fetch it
from `/.well-known/jwks.json` (ADR-0013).

1. Create the new key as a Secret with the key `private-key.pem`, for example
   `kubectl -n oms create secret generic oms-identity-signing-key-2027 --from-file=private-key.pem=./new-key.pem`.
2. Deploy with `--set identity.signingKey.existingSecret=oms-identity-signing-key-2027`.
3. Effect: access tokens signed with the old key fail validation (401). Clients use their refresh token, which
   Identity stores and which doesn't depend on the key. Sign-in is not needed. Services re-fetch the JWKS when
   they see an unknown `kid`.
4. Do it outside peak hours: every client refreshes once. Access tokens last 15 minutes, so after that no old
   token is left anyway.
5. Delete the old Secret once the rollout is done. The generated one, `oms-identity-signing-key`, is kept on
   uninstall by design.

### Rebuild a read model

The tracking projection, and any other Kafka-fed read model, can be rebuilt from the stream (ADR-0012):

1. Scale the consumer to 0, empty its projection tables, and reset its group (named after the service, e.g.
   `tracking`) to the start:
   `kubectl -n oms exec kafka-0 -- /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server localhost:9092 --group tracking --all-topics --reset-offsets --to-earliest --execute`.
2. Scale it back up. It reads every topic from the earliest retained offset and rebuilds the same state (a test
   covers this with a brand-new group). Its inbox must be emptied with the projection, or it skips every event as
   already handled.

### Load and chaos testing

These run against a deployed system: Docker Desktop locally, kind in the delivery workflow.

```powershell
$env:OMS_SYSTEM_URL = "http://localhost:5100"; $env:OMS_K8S_NAMESPACE = "oms"
dotnet test tests/SystemTests                                                          # journeys + chaos
./deploy/k8s/deploy.ps1 -Tag rc1 -SkipInfra -Values deploy/helm/oms/values-loadtest.yaml
docker run --rm -v ${PWD}/tests/load:/scripts -e BASE_URL=http://host.docker.internal:5100 grafana/k6:1.4.2 run /scripts/load.js
```

The load test's thresholds are the service levels this runbook defends:

- fewer than 1% failed requests;
- p95 under 300 ms for a catalog search and under 500 ms to place an order;
- every order shipped, with p95 under 10 s from placement to shipped.

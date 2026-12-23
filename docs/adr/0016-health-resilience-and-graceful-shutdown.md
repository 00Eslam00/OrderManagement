# ADR-0016: Health probes, resilience and graceful shutdown

- Status: Accepted, amended by ADR-0018 (broker checks report Degraded) and ADR-0019 (no Kubernetes: the gateway's
  active health checks are what use readiness)
- Date: 2026-12-03

## Context

Phase 8 moves the services to Kubernetes, where probes decide restarts and traffic, and pods are stopped all the
time (deploys, scale-in, node drains). Today:

- there is one `/health` that also checks the database, so an outage would restart every pod;
- a stop cancels in-flight messages;
- the gateway forwards to dead services and waits for connect timeouts;
- the payment processor call has no timeout, retry or breaker.

## Decision

### Probes (`BuildingBlocks.Web/HealthProbes.cs`)

| Path | Checks | Used for |
|---|---|---|
| `/health/live` | none (the process answers) | liveness: restart only a wedged process |
| `/health/ready` | database, `rabbitmq`, `kafka`, `shutdown` | readiness: route traffic only to instances that can do the work |
| `/health` | same as ready | kept for scripts and older docs |

- `rabbitmq` is healthy once the service queue is consumed over an open connection. ~~It is unready while the
  client recovers a lost connection.~~ **Amended (ADR-0018):** without a connection it reports **Degraded**, which
  keeps the instance ready. The chaos tests showed that pulling every pod out of rotation during a RabbitMQ outage
  turned a delay into an outage, although the outbox could have accepted the work.
- `kafka` is healthy once the consumer has its partitions, and Degraded while it waits for them (amended the same
  way). A later broker outage doesn't flip it: consumption just pauses and resumes from committed offsets.
- `shutdown` goes unhealthy as soon as shutdown starts.
- The ready response is JSON with each check's status and description.

### Resilience

- **Payment → card processor** (the one call to a system outside our control), with Polly v8
  (`Payment:Gateway:Resilience`):
  - **retry**: 3 attempts, exponential backoff with jitter;
  - **circuit breaker**: opens at 50% failures over at least 10 calls in 30 s, for 30 s;
  - **attempt timeout**: 5 s.
  - Only "no answer" failures count (processor unavailable, timeout, HTTP errors). A decline is an answer.
  - Retrying is safe because authorization is **idempotent per order**: the port now takes the order id as the
    idempotency key, and the simulator returns the first answer for a repeat.
  - When the breaker is open the handler fails fast. The message moves through the RabbitMQ retry tiers instead
    of hammering the processor, and the saga's payment timeout eventually fails the order with compensation.
  - The simulator has chaos switches (`TransientFailureRate`, `Latency`) to demonstrate this.
- **Gateway (YARP):**
  - Active health checks probe each cluster's `/health/ready` every 10 s; 2 consecutive failures mark it
    unhealthy. Passive checks track transport failures.
  - `AvailableDestinationsPolicy: HealthyAndUnknown`: when no destination is ready the gateway answers **503
    immediately** instead of YARP's default "panic" mode, which forwards anyway.
  - In Kubernetes the gateway targets Services, and kube readiness handles individual pods.
- **Already in place and unchanged:**
  - EF Core retrying execution strategy for transient SQL errors;
  - RabbitMQ connect retry and automatic recovery;
  - librdkafka reconnects;
  - message retry tiers, DLQ and DLT.

Polly.Core is used directly. `Microsoft.Extensions.Resilience` / `Http.Resilience` 10+/11 would drag
Microsoft.Extensions 10/11 onto net9.

### Graceful shutdown

`HostOptions.ShutdownTimeout` is 30 s by default, set by `Shutdown:Timeout`.

- **RabbitMQ consumer:**
  1. On stop it cancels its subscription (no new deliveries) and nacks anything already prefetched back to the
     queue.
  2. It waits for in-flight messages to finish and ack.
  3. Only if the shutdown timeout runs out are handlers interrupted; those messages are nacked with requeue.
- **Kafka consumer:**
  1. On stop it stops consuming and stops in-place retries.
  2. The event in hand finishes and **commits its offset**.
  3. If the timeout runs out it is interrupted and left uncommitted for the partition's next owner.
- **Readiness** turns unhealthy at the start of shutdown. In Kubernetes a short `preStop` delay (5 s, ADR-0017) gives
  endpoints time to update before the process stops accepting work.

## Consequences

- A database outage makes instances unready (no traffic) instead of restarting them in a loop. A broker outage
  only shows as Degraded (ADR-0018).
- Deploys don't redo work: in-flight messages complete. Nothing is lost either way, because the inbox and
  at-least-once delivery already guaranteed that.
- Tuning note: under a long processor outage the RabbitMQ retry tiers (1 s, 5 s, 30 s) can be used up while the
  breaker is still open (30 s). The message is then dead-lettered and the saga times the order out.
  - We accept this for now: a fast, explicit failure with compensation.
  - Longer tiers, or a parking-lot queue that is replayed later, are options if payments must survive longer
    outages.
- With a single destination per cluster (local dev), a service restart makes the gateway answer 503 for up to
  about 20 s after the service is back, until the next successful probe.

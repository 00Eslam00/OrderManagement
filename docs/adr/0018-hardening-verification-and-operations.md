# ADR-0018: Hardening: system tests, chaos, load, delivery and operations

- Status: Accepted, amended by ADR-0019: the chaos experiments, the replay tool and the delivery workflow's
  verification now run on docker compose, and the Helm-based staging job is gone.
- Date: 2026-12-04

## Context

By Phase 8 every service was tested in isolation (unit tests, Testcontainers integration tests), and the whole
system ran in Kubernetes. Several things were still unproven:

- that the deployed system, every real hop included, does what the tests of its parts say;
- that it survives the failures the design claims to tolerate: crashed services, broker outages, retried requests;
- how fast it is under load, and what it promises;
- that a commit reaches an environment the same way every time, with images we can trace and trust;
- that someone on call knows what to do when an alert fires, and can recover dead-lettered messages, which
  ADR-0011 and ADR-0012 left to "a replay tool".

## Decision

### System tests against the deployed system (`tests/SystemTests`)

- An xUnit project that talks only HTTP and WebSocket to the gateway (`OMS_SYSTEM_URL`). It doesn't reference any
  service, so it tests the deployment, not the code.
- **Journeys:**
  - happy path to Delivered (payment, shipment and stock checked);
  - out of stock;
  - declined payment with compensation;
  - idempotent retries;
  - live tracking over one SignalR WebSocket.
- **Access:** anonymous browsing, missing or forged tokens, roles, order ownership (404, not 403), correlation ids.
- Without `OMS_SYSTEM_URL` the tests skip, so `dotnet test` stays green on a laptop with nothing deployed.
- The client handles the gateway's real rate limits: it waits out a 429's `Retry-After` and polls lists instead of
  one order at a time. The limits stay on in every test environment except the load test.

### Chaos experiments (`ChaosTests`, needs `OMS_K8S_NAMESPACE`)

- Each experiment states a steady state, breaks something real with `kubectl`, and checks that afterwards no order
  is lost, stuck or duplicated, and that stock and payments add up.
- The experiments run alone (a non-parallel collection). Each one starts by waiting for the previous fault to be
  fully healed: every pod ready, and every service answering through the gateway.

| Experiment | Hypothesis |
|---|---|
| Payment pod killed (SIGKILL) during 10 orders | All delivered, each charged once, 10 units fulfilled |
| RabbitMQ scaled to 0 | Orders are still **accepted** (Pending); all complete after it returns |
| Kafka broker killed after Shipped | Delivery reaches Ordering and Tracking late, but it arrives |
| Ordering pod killed while clients retry with idempotency keys | Exactly one order per key, 10 units fulfilled |
| Identity scaled to 0 | Signed-in users keep ordering; sign-in fails fast (503 in < 5 s) |

**What the first run found.**

1. *A broker outage took the API down.*
   - The RabbitMQ health check was part of readiness. When RabbitMQ went away, every Ordering pod became unready
     and the gateway answered 503.
   - The outbox exists precisely so that placing an order doesn't need the broker. Readiness undid that.
   - **Broker checks now report `Degraded`**, which keeps the pod ready. The probe maps Degraded to 200, and the
     report still shows the problem.
   - Readiness still fails for the service's own database, which it really can't work without. ADR-0016 is
     amended.
2. *The gateway re-admits a recovered service only after its next active probe* (up to about 20 s, ADR-0016).
   Experiments wait for steady state rather than for pod readiness alone.
3. *Test clients that poll each order hit the per-user rate limit,* exactly as a misbehaving real client would.

### Load tests (`tests/load`, k6)

- **`smoke.js`:** 1 user, 3 full orders, zero errors allowed. It runs in the delivery pipeline.
- **`load.js`:** browsing (30/s) and checkout (5/s) at a constant arrival rate. Its thresholds are the service
  levels:
  - fewer than 1% failed requests;
  - p95 under 300 ms for a catalog search and under 500 ms to place an order;
  - every order shipped, with p95 under 10 s from placement to shipped.
- Load runs need `values-loadtest.yaml`, which lifts the gateway's rate limits.
- Local result on Docker Desktop (2 minutes): 6,167 requests and 0 failures. p95 was 5.6 ms for a search and 42 ms
  to place an order. Placement to shipped took 2.0 s at p95.
- **The first load run found a chart bug.** Helm renders large numbers as floats, so `1000000` became `1e+06`,
  which the gateway can't bind to an `int`: every request returned 500. The template now converts with `int64`,
  and a chart test renders the load-test values.

### Dead-letter replay (`oms-ops`, image `oms/ops`)

- **RabbitMQ** (`DeadLetterQueueReplay`):
  - `list` reads `{service}.dlq` without consuming it (unacked gets, returned when the channel closes);
  - `replay` publishes each message to the service queue through the default exchange. It removes the retry count
    and failure headers, so the message gets a fresh set of retries, and adds `x-replayed-at`.
  - Each message is published with confirms and mandatory routing, and only then acked: at-least-once, and the
    inbox makes it effectively once.
  - **Replay only takes the messages that were queued when it started.** A message that fails again comes back
    once, instead of looping.
- **Kafka** (`DeadLetterTopicReplay`):
  - republishes `{topic}.dlt` onto `{topic}` with the same key (same partition) and value (same envelope and
    message id), without the dead-letter headers, adding `x-replayed-from`;
  - every consumer group reads it again: the one that failed handles it, and the others drop it in their inbox;
  - progress is committed per record by the group `oms-replay.{topic}`, so the next replay only takes new dead
    letters.
- The CLI is thin over these two classes. Both are covered by Testcontainers tests: fresh retries, listing without
  consuming, no loops, limits, Kafka idempotence and remembered progress.
- **It runs in the cluster** (`deploy/k8s/replay.ps1`) as a hardened one-off pod. It uses the same RabbitMQ
  Secret as the services, and Kafka only advertises its in-cluster address. The script runs the pod, waits for it,
  then reads its logs; attaching races a short-lived container and loses its output.

### Alerts and runbook

- **Prometheus rules (`alerts.yml`)** use only the signals the services already export (ADR-0015):
  - HTTP error rate, latency and rate limiting;
  - dead letters, retry ratio and failing outbox publishes;
  - services that stopped reporting, thread pool starvation, and the telemetry pipeline itself.
  - Compose and the infra chart mount the same file.
- **Every alert has a severity** (page or ticket) and a `runbook_url` to its section in `docs/runbook.md`.
- **`Deploy.Tests` enforces this:**
  - every alert has a runbook section;
  - every alert has a severity and a summary;
  - both environments load the same rules.
- **The runbook** also covers deploy and rollback, scaling, replay, broker outages, signing-key rotation, rebuilding
  a read model, and load and chaos testing.
- **Verified locally:** Prometheus loaded all 9 rules. A poison message sent to Payment fired
  `OmsMessagesDeadLettered`.

### Delivery pipeline (`.github/workflows/delivery.yml`)

`ci.yml` stays the pull-request gate: build, all tests, UI, and every image built. On `main` and `v*` tags,
delivery runs three jobs.

1. **publish** (one job per image):
   - push to GHCR as `ghcr.io/<owner>/oms/<name>`, tagged with the commit (and the version for tags). Tags are
     never reused.
   - BuildKit attaches an SPDX **SBOM** and **SLSA provenance** (`mode=max`), plus a signed GitHub build
     attestation (`gh attestation verify`).
   - **Trivy** reports to code scanning, and fails the build on any *fixable* critical vulnerability.
2. **verify:**
   - loads exactly those images into a **kind** cluster and installs both charts (`values-ci.yaml`: no
     LoadBalancer, a throwaway admin);
   - port-forwards the gateway, then runs the system tests, the chaos experiments and the k6 smoke test;
   - on failure, uploads pod logs and events.
3. **staging:**
   - opt-in with `vars.STAGING_ENABLED`, gated by the `staging` environment's protection rules;
   - deploys the same commit tag with `values-staging.yaml` (pull secret, production defaults, no seeded
     credentials);
   - smoke-checks through the edge, and rolls back on failure.

A test keeps the image lists of the build script, `ci.yml` and `delivery.yml` identical.

### Smaller fixes this phase needed

- `deploy.ps1` and `build-images.ps1` no longer use `$ErrorActionPreference = "Stop"`. In Windows PowerShell it
  turns docker and helm progress on stderr into failures. Exit codes are checked instead.
- Helm 4 applies server-side. A `kubectl scale`, by hand or by an experiment, takes ownership of `spec.replicas`
  and the next upgrade fails. `deploy.ps1` passes `--force-conflicts`, which hands the field back to the release.
- `deploy.ps1 -Values` layers extra values files, for example the load-test limits.

## Consequences

- "It works" now means: the deployed images passed the journeys, five failure experiments and a smoke load. That
  happens on every merge to main, before staging sees them.
- Failure handling is tested by breaking things, not inferred from code. The first run found a real availability
  flaw that every lower-level test had missed.
- Operators have one documented path from alert to cause to recovery. Replaying dead letters is safe to repeat.
- **Costs:**
  - the verify job takes about 20–30 minutes, and the kind cluster needs most of a standard runner's memory;
  - chaos runs alone, which serializes it.
- **Not done, deliberately:**
  - **Alertmanager routing** (pager or chat): it depends on the organization. The rules carry `severity` for it.
  - **Long soak and spike tests:** `load.js` takes `DURATION`, `ORDER_RATE` and `BROWSE_RATE` for that.
  - **Image signing with cosign:** the GitHub attestations cover provenance. An admission policy (Kyverno,
    Ratify) to enforce them belongs with the production cluster.
  - **Network-level faults** (latency, partitions) need a mesh or Chaos Mesh. The experiments here use what
    plain Kubernetes offers.

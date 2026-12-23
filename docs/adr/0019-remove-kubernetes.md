# ADR-0019: Remove Kubernetes; run and verify the system with docker compose

- Status: Accepted. Supersedes the Kubernetes parts of ADR-0017; amends ADR-0016 and ADR-0018.
- Date: 2026-12-23

## Context

Phase 8 added two ways to run the whole system from the same images: docker compose and Kubernetes (Helm charts,
Docker Desktop's cluster, kind in CI). Phase 9 built the system tests, chaos experiments, replay tool and delivery
pipeline on the Kubernetes path.

Keeping both has a cost we no longer want to pay:

- two deployment descriptions to keep in step (compose files and two charts, values files per environment);
- a heavy local setup: the cluster and the test containers together exhausted Docker Desktop;
- tooling only Kubernetes needs (Helm in CI and in the tests, kubectl, kind);
- no Kubernetes environment to deploy to: staging was opt-in and never configured.

Compose already runs everything the system needs, and it is what the project is run with day to day.

## Decision

**Compose is the one way to run the whole system**, locally and in CI. Removed:

- `deploy/helm` (the `oms` and `oms-infra` charts, all values files) and `deploy/k8s` (build, deploy,
  port-forward and replay scripts);
- the chart tests in `Deploy.Tests` and their Helm helper;
- kind, Helm and kubectl from the workflows, and the Helm-based staging job.

Kept, and moved where they belong:

| What | Before | Now |
|---|---|---|
| OpenTelemetry Collector, Prometheus (+ alert rules), Grafana configs | `deploy/helm/oms-infra/files/observability` | `deploy/observability`, mounted by compose |
| Chaos experiments (same five, same assertions) | `kubectl delete pod` / `scale` | `docker compose kill` / `stop` / `start`, enabled by `OMS_COMPOSE_FILE` |
| Dead-letter replay | `deploy/k8s/replay.ps1` (one-off pod) | `docker compose run --rm ops ...` (service `ops`, profile `tools`) |
| Load-test rate limits | `values-loadtest.yaml` | `GATEWAY_PER_USER_LIMIT` / `GATEWAY_AUTH_LIMIT`, defaulting to the production values |
| Verification of published images | kind cluster | compose on the runner, with the GHCR images retagged as `oms/<name>:dev` |

Unchanged, because they were never Kubernetes-specific:

- the images (chiseled, non-root, read-only binaries) and their recipes;
- `/health/live` and `/health/ready`, and the Degraded broker checks (the gateway's active health checks use them);
- graceful shutdown and the drain;
- `Database:MigrateAndExit`, now described as a release's one-off migration step
  (`docker compose run --rm <service> --Database:MigrateAndExit=true`);
- `Gateway:TrustedProxies` (the UI's nginx is a proxy in compose too);
- WebSocket-only SignalR without negotiate (any load balancer in front of several Tracking instances needs it).

`Deploy.Tests` now checks the compose stack instead of the charts:

- the system includes the infrastructure stack;
- the observability configs are mounted from `deploy/observability`;
- every .NET service is built from the shared recipe, and its project exists;
- the gateway routes every cluster in its `appsettings.json` to a compose service of that name;
- the rate-limit defaults equal the production values;
- the ops tool is never started by `up`;
- plus the existing image, alert and runbook checks, and the image list of `ci.yml` and `delivery.yml`, now taken
  from compose.

### What the first compose chaos run found

With Identity stopped, a sign-in took **11 s** to fail; in the cluster it failed at once.

- In Kubernetes the Service's address outlives its pods, so connecting is refused immediately.
- In compose the stopped container's name disappears from Docker's DNS. Docker Desktop forwards the unknown name to
  the Windows host resolver, and the lookup took 3.9–7.9 s (measured with `getent` on the compose network). On a
  Linux host, the CI runner included, the same NXDOMAIN takes milliseconds.

Two changes came out of it:

- **The gateway has a connect timeout** (`Gateway:ConnectTimeout`, 2 s; YARP's default is 15 s). Services sit next
  to the gateway, so a healthy one connects in milliseconds. A gateway integration test routes to an address that
  drops packets, and requires a 502/504 within 5 s (it took 15 s before).
  - It can't shorten a slow name lookup: .NET doesn't abandon a blocking `getaddrinfo`, so the timeout only fires
    when the lookup returns.
- **The chaos experiment checks what users see:** Bob keeps ordering, and once the gateway's health checks take
  Identity out of rotation (within about 20 s), every sign-in gets 503 in under a second. The first attempts may
  wait for the lookup, as described above.

## Consequences

- One deployment description, and a much lighter local setup.
- The chaos experiments still break real containers and check that no order is lost, stuck or duplicated. They
  differ from the cluster in two ways:
  - Docker doesn't restart a killed container, so an experiment restarts it itself, where Kubernetes would have;
  - one instance per service, so a crash is an outage of that service until it is back. The idempotency
    experiment retries for up to a minute, covering the restart and the gateway re-admitting the service.
- **Given up:**
  - rolling updates with zero downtime (compose recreates a container in place);
  - autoscaling (HPA, KEDA): scaling is manual, `docker compose up -d --scale <service>=N`;
  - pod-level hardening the charts added (read-only root filesystem, dropped capabilities, network policies).
    The images stay non-root and chiseled, and only the gateway and the UI publish ports;
  - a deployment target: the delivery workflow publishes and verifies immutable images, and deploying them is left
    to whichever platform runs them.
- Reintroducing an orchestrator later means writing its manifests again. The images, probes, configuration through
  environment variables and the migration step are ready for it.

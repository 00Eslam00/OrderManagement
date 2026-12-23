# ADR-0017: Container images and Kubernetes deployment

- Status: Accepted; the Kubernetes parts (charts, local cluster, scaling, network policies) are superseded by
  ADR-0019. The images and the migration modes still apply.
- Date: 2026-12-04

## Context

Until now the services ran from the IDE against infrastructure in docker compose. To run the system the way it would
run in production, we need:

- images that are small, run as non-root and carry no development secrets;
- a repeatable deployment that applies migrations safely, keeps the probe and drain contract from ADR-0016, scales,
  and limits who can talk to whom;
- a local cluster to prove it (Docker Desktop's Kubernetes).

## Decision

### Images (`deploy/docker`)

- **One Dockerfile for all .NET services** (`service.Dockerfile`, `--build-arg PROJECT=...`).
  - It is multi-stage: SDK build, then the **Ubuntu chiseled** ASP.NET runtime (`9.0-noble-chiseled-extra`). That
    image has no shell and no package manager, and runs as uid 1654. `extra` adds ICU and tzdata.
  - The binaries are owned by root and read-only to the app user.
  - The app host is renamed `oms-service`, so every image has the same entrypoint.
  - NuGet packages sit in a locked BuildKit cache mount.
  - Workstation GC: many small pods use far less memory than with server GC.
- **UI** (`web.Dockerfile`): the Vite build runs, with its tests, in Node. The output is served by
  `nginx-unprivileged` (uid 101, port 8080).
  - nginx proxies `/api` and `/hubs` to `gateway:8080`, so the browser sees one origin.
  - It sends security headers, including a CSP, on every location. Assets are cached as immutable; `index.html` is
    always revalidated.
- `.dockerignore` keeps `appsettings.Development.json`, `keys/`, `.env`, tests and docs out of the build context.
- The same images run in compose (`deploy/docker-compose/docker-compose.yml`, the whole system with one command)
  and in Kubernetes.

### Migrations: an init container, not a startup side effect

`ServiceRunner.RunServiceAsync` decides how a process starts:

| Setting | Behaviour | Used by |
|---|---|---|
| `Database:MigrateAndExit=true` | migrate (and seed), exit 0; a failure exits non-zero | the Kubernetes init container |
| `Database:ApplyMigrationsOnStartup=true` | migrate, then serve | IDE and compose |
| neither | serve | — |

- Each pod runs the **same image** as an init container `migrate` with `--Database:MigrateAndExit=true`. The API
  container only starts against an up-to-date schema.
- EF Core 9 takes a database lock while migrating, so replicas starting together don't race.
- We rejected a Helm pre-install hook Job: hooks run before the release's Secrets exist, and they hide failures from
  `kubectl get pods`.
- The seed admin password is passed to the init container only, never to the long-running one.

### Charts (`deploy/helm`)

- **`oms-infra`** (development only): SQL Server, RabbitMQ, Kafka (KRaft), Redis, and the observability stack
  (collector, Jaeger, Prometheus, Grafana, Seq).
  - Single replicas with PVCs.
  - The collector, Prometheus and Grafana configs live in the chart (`files/observability`), and **compose mounts the
    same files**: one source.
  - Production would use managed services or operators (Strimzi, the RabbitMQ Cluster Operator, Azure SQL). The app
    chart only needs their addresses and Secret names.
- **`oms`**: the eight .NET workloads come from one `services:` map merged over `defaults:`, plus the UI.
  - **Configuration:** everything comes through environment variables.
    - Connection strings are composed with Kubernetes `$(VAR)` expansion from `secretKeyRef`s. Passwords never
      appear in rendered manifests.
    - The gateway's YARP destinations point at Service DNS names (`http://ordering:8080/`).
    - A test checks that every cluster in the gateway's `appsettings.json` has a destination, so they can't drift
      apart.
  - **Identity signing key:** generated once by Helm (`genPrivateKey`), reused through `lookup` and kept on
    uninstall (`resource-policy: keep`), or supplied with `identity.signingKey.existingSecret`.
  - **Hardening** (on every pod):
    - `runAsNonRoot`, seccomp `RuntimeDefault`;
    - read-only root filesystem with an `emptyDir` on `/tmp`;
    - no privilege escalation, all capabilities dropped;
    - no service-account token.
    - Memory limits but **no CPU limits**: throttling hurts latency more than it protects neighbours.
  - **Probes and shutdown** (ADR-0016):
    - startup and liveness probes on `/health/live`; readiness on `/health/ready`;
    - `preStop: sleep 5` (the native sleep action: chiseled images have no shell) while endpoints drop the pod;
    - then a drain of up to `Shutdown__Timeout`;
    - `terminationGracePeriodSeconds` = preStop + timeout + 10 s.
    - Rollouts use `maxUnavailable: 0`.
  - **Scaling:**
    - HPAs on CPU for the request-driven services (gateway, catalog, ordering);
    - **KEDA** ScaledObjects for the message-driven ones: RabbitMQ queue length for inventory, payment and
      shipping, and Kafka consumer lag for tracking (never more pods than partitions). Their load shows up as
      backlog before CPU.
    - A service never has both an HPA and a ScaledObject. When either is used, the Deployment omits `replicas`.
    - KEDA is opt-in (`keda.enabled`).
  - **Availability:** a PDB with `maxUnavailable: 1` per workload; topology spread across nodes.
  - **NetworkPolicy:** ingress is denied by default.
    - The gateway and UI accept traffic from anywhere.
    - Every other service accepts traffic only from the gateway.
    - Identity also accepts every OMS pod, which fetches its signing keys (JWKS).
    - Egress stays open, because infrastructure may live outside the cluster.
  - **Exposure:**
    - `ClusterIP` only by default;
    - `expose.loadBalancer` publishes the gateway (5100) and UI (5173); Docker Desktop maps them to localhost;
    - `expose.gatewayApi` renders a `Gateway` and an `HTTPRoute`: `/api` and `/hubs` go to the YARP gateway,
      everything else to the UI.
    - YARP stays the API gateway (rate limits, correlation ids, health-aware routing). Gateway API is only the
      cluster's edge.

### Cross-cutting fixes this phase needed

- **Client address behind proxies.** In a cluster every request reaches the gateway through nginx or a load
  balancer, so per-address login limits would be shared by all users. The gateway now honours `X-Forwarded-For`,
  but only from `Gateway:TrustedProxies` (CIDRs). Nothing is trusted by default, and a spoofed header from anyone
  else is ignored. Both cases are tested.
- **SignalR across pods.** With several Tracking pods behind a Service, the negotiate request and the WebSocket
  could land on different pods. The UI now connects with WebSockets only and `skipNegotiation`: one request, no
  sticky sessions. The Redis backplane already fans messages out across pods.

### Local cluster

Docker Desktop's Kubernetes in **kubeadm** mode, which runs the images from the local Docker engine
(`image.pullPolicy: Never` in `values-local.yaml`).

- Its kind mode isolates the node's containerd from the host's images. Pulling from a local registry failed there.
- `deploy/k8s/build-images.ps1` builds the images (`-Registry/-Tag/-Push` for a real registry).
- `deploy.ps1` installs both charts and waits.
- `port-forward.ps1` opens Grafana, Jaeger, Seq, Prometheus and RabbitMQ on their compose ports.

## Verification (Docker Desktop, kubeadm, Kubernetes 1.36)

- Both charts installed with `deploy.ps1`: 18 pods ready, and every migration init container succeeded.
- An order placed through `localhost:5100` went Pending → StockReserved → Paid → Shipped → Delivered.
- The UI on `localhost:5173` tracked it live with **two Tracking pods** (WebSocket only, through nginx and the
  gateway).
- A rolling restart of the gateway and Catalog under steady traffic: **96 of 96 requests succeeded**.
- Jaeger shows one trace of 97 spans across six services, tagged with `k8s.pod.name` and `k8s.namespace.name`.
  Prometheus has messaging metrics from every consumer.
- Two fixes came out of the live run:
  - RabbitMQ's node name: `rabbit@rabbitmq` resolved to the Service, so epmd timed out; it is now
    `rabbit@localhost`;
  - the parallel image builds share the NuGet cache, so the cache mount is now locked.

## Consequences

- One `docker compose up` or one `deploy.ps1` runs the whole system from the same images.
- `Deploy.Tests` renders the charts with Helm and enforces these rules on every build:
  - hardening, probes and the grace period;
  - migrations, secrets by reference, gateway routes;
  - the HPA/KEDA exclusivity, network policies, exposure;
  - the shared observability config;
  - the image recipes.
- CI installs Helm for those tests and builds every image. Publishing images and deploying belong to Phase 9.
- Known gaps, for later:
  - services connect to SQL Server as `sa`; production needs a login per database;
  - TLS stops at the edge, with plain HTTP inside the cluster (a service mesh or mTLS is an option);
  - Docker Desktop has no metrics-server or KEDA, so the HPAs only enforce their minimum there.

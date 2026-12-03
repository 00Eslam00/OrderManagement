# ADR-0015: Observability with OpenTelemetry and a collector

- Status: Accepted
- Date: 2026-12-03

## Context

An order crosses seven services, two brokers and seven databases. Before this phase each service logged to its own
console and nothing linked a request to the messages it caused. We need to:

- follow one order end to end, across HTTP, RabbitMQ and Kafka;
- see rate, errors and duration per service, and message throughput, retries and dead letters;
- read the logs of one request across services.

## Decision

**OpenTelemetry everywhere, one collector in front of the backends.**

- `AddServiceDefaults` calls `AddServiceTelemetry` (`BuildingBlocks.Web/Telemetry.cs`). It sets up:
  - **Traces:** ASP.NET Core (health probes filtered out), HttpClient, SqlClient, and our own `OMS.Messaging` source.
  - **Metrics:** ASP.NET Core and Kestrel, HttpClient, .NET runtime (`System.Runtime`), SignalR connections, rate
    limiting, and `OMS.Messaging`.
  - **Logs:** through the OpenTelemetry logger provider, so every log record carries the trace and span id.
- The resource identifies the service: `service.name` (`ordering`, `gateway`, … derived from the application name or
  set with `OTEL_SERVICE_NAME`), `service.namespace=oms` and `deployment.environment.name`.
- Export is OTLP, switched on only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. The launch profiles set it to
  `http://localhost:4317`. Tests and bare runs export nothing.
- The **OpenTelemetry Collector** (compose) is the only endpoint services know. It fans out:
  - traces go to **Jaeger**;
  - metrics are exposed to **Prometheus**, which **Grafana** reads (a provisioned "OMS overview" dashboard);
  - logs go to **Seq**.

  Swapping a backend (Tempo, Loki, a vendor) is a collector change, not a code change.

### Tracing across brokers

`MessagingTelemetry` (Application layer, plain `System.Diagnostics`, no OpenTelemetry dependency) defines the spans
and metrics for both transports:

1. The outbox row stores `Activity.Current.Id` (W3C `traceparent`) when the business transaction writes it.
2. The relay starts a **producer** span `send {type}` parented to that stored context. It puts the *producer span's*
   traceparent on the wire: the AMQP `traceparent` header for RabbitMQ, the envelope and a record header for Kafka.
3. The consumer starts a **consumer** span `process {type}` as that producer span's child. The handler runs inside
   it, so anything it writes to the outbox records the consumer span, and the chain continues.

A single trace therefore shows gateway → ordering → `send inventory.reserve-stock.v1` → `process …` in inventory →
its SQL → its reply → ordering → payment → shipping → tracking. The span name uses the message type (bounded
cardinality, readable in Jaeger). The destination (exchange, queue or topic) is a tag.

Messaging metrics:

| Metric | Labels |
|---|---|
| `oms.messaging.published` | system, type, outcome `succeeded` / `failed` |
| `oms.messaging.processed` | system, type, outcome `succeeded` / `duplicate` / `retried` / `dead_lettered` |
| `oms.messaging.process.duration` (s) | system, type, outcome |

Duplicates come from the inbox (`InboxProcessor.ProcessAsync` now returns whether the message was new).

## Consequences

- One click from a slow request to every span it caused, including the asynchronous ones. Logs in Seq carry the same
  `TraceId`.
- The outbox polling interval is visible in traces as the gap between a commit and its `send` span. That is
  intended; it is the latency cost of the outbox.
- Health probe requests are excluded from traces but still counted in HTTP metrics. Dashboards filter
  `http_route!~"/health.*"`.
- Package choice: OpenTelemetry **1.20.x** is the newest line that still targets `net9.0` (1.21 drops it), and
  everything up to 1.15.2 has open advisories (GHSA-g94r-2vxg-569j, GHSA-4625-4j76-fww9, GHSA-mr8r-92fq-pj8p,
  GHSA-q834-8qmm-v933). Moving to .NET 10 lifts the cap.
- The collector runs with a memory limiter and batching. Sampling is "always on" for now. Phase 8/9 adds
  tail-based sampling in the collector if volume needs it.
- A test-only lesson: IdentityModel's process-wide `CryptoProviderFactory.Default` could dispose the shared test
  signing key while many test hosts came and went. `TestTokens` now signs through its own factory and exports its
  PEMs once.

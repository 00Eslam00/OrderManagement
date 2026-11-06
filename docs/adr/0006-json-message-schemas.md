# ADR-0006: JSON messages with a versioned envelope

- Status: Accepted
- Date: 2026-11-06

## Decision
All RabbitMQ and Kafka messages are JSON (System.Text.Json) wrapped in an envelope:
`messageId`, `type`, `version`, `occurredAt`, `correlationId`, `causationId`, `traceParent`, `payload`.

Evolution rules: only additive changes within a version; a breaking change creates a new `version` and consumers support both until producers migrate. Contracts are snapshot-tested with Verify so accidental breaking changes fail CI.

## Consequences
No Schema Registry. Compatibility is enforced by tests instead.

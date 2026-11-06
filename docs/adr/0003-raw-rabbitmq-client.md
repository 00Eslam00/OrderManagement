# ADR-0003: Use RabbitMQ.Client directly, with our own outbox, inbox and saga

- Status: Accepted
- Date: 2026-11-06

## Context
MassTransit v9 requires a commercial license, and Wolverine would hide the mechanics we want to learn and own.

## Decision
Use the official `RabbitMQ.Client` (v7, async API) behind an `IEventBus` / `ICommandSender` port in `BuildingBlocks.Messaging`. We implement:
- Transactional outbox (EF Core table + background relay with publisher confirms)
- Inbox for idempotent consumers (processed message ids)
- Retry with exponential backoff via delayed retry queues, then a dead-letter exchange
- Order placement saga as a persisted state machine in Ordering

## Consequences
- More code to write and test, but full control and no license exposure.
- Every piece is built test-first, with Testcontainers integration tests against a real broker.

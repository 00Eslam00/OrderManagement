# ADR-0007: Testing stack and TDD workflow

- Status: Accepted
- Date: 2026-11-06

## Decision
xUnit, Shouldly (assertions), NSubstitute (doubles), Bogus (data), Testcontainers (SQL Server, RabbitMQ, Kafka, Redis), WebApplicationFactory (API tests), NetArchTest (architecture rules), Verify (contract snapshots), k6 (load).

FluentAssertions 8+ is commercially licensed, so it is not used.

Workflow: outside-in double-loop TDD. Test projects mirror source projects (`X.Tests` for unit, `X.IntegrationTests` for infrastructure).

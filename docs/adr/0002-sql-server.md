# ADR-0002: SQL Server with EF Core 9, one database per service

- Status: Accepted
- Date: 2026-11-06

## Decision
Each service owns its own SQL Server database (separate catalog on a shared container locally, separate instances optional in Kubernetes). No service reads another service's database. EF Core 9 handles persistence; optimistic concurrency uses `rowversion` columns.

## Consequences
- Integration tests run against a real SQL Server through Testcontainers (`mcr.microsoft.com/mssql/server:2022-latest`), so tests need Docker.
- Cross-service data flows through messages only.

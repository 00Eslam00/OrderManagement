# ADR-0004: MediatR for CQRS dispatch, pinned to 12.x

- Status: Accepted
- Date: 2026-11-06

## Decision
Use MediatR for in-process command and query dispatch, with pipeline behaviors for logging, validation (FluentValidation) and unit-of-work. Commands and queries are marked with `ICommand<T>` / `IQuery<T>` marker interfaces from `BuildingBlocks.Application`, so behaviors can target commands only.

Pin MediatR to **12.x**, the last Apache-2.0 release. Versions 13 and later use a commercial license (with a free community tier subject to eligibility). Upgrading requires a license review.

## Consequences
- Handlers depend on MediatR interfaces in the Application layer. That is an accepted dependency.

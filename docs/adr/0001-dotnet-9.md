# ADR-0001: Target .NET 9

- Status: Accepted
- Date: 2026-11-06

## Context
The project needs a stable ASP.NET Core baseline. .NET 10 (LTS) and .NET 9 (STS) are both installed.

## Decision
Target `net9.0` with EF Core 9 for now. The SDK is pinned in `global.json`, and the target framework is set once in `Directory.Build.props`.

## Consequences
- .NET 9 is a Standard Term Support release and reaches end of support on 2026-11-10. After that date it gets no security patches.
- Because the target framework lives in one property and package versions are centrally managed, moving to .NET 10 means editing `global.json`, `Directory.Build.props` and `Directory.Packages.props`. Plan to do this before Phase 8, when the system first runs in a cluster.

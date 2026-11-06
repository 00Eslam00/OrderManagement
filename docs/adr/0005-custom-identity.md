# ADR-0005: Custom Identity service on ASP.NET Core Identity

- Status: Accepted
- Date: 2026-11-06

## Decision
Build an Identity service using ASP.NET Core Identity (SQL Server store). It issues signed JWT access tokens (short-lived) and rotating refresh tokens. Roles: `customer`, `admin`, `support`. Other services validate tokens with the shared signing key material (asymmetric RSA keys, public key distributed to services).

## Consequences
- We own password hashing configuration, lockout, refresh-token rotation and revocation, and key rotation. Each gets tests.
- No OIDC provider features (consent, federation) unless added later.

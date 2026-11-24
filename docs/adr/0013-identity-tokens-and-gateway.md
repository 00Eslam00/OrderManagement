# ADR-0013: Identity tokens, service-side authorization, and the YARP gateway

- Status: Accepted
- Date: 2026-11-24
- Builds on: ADR-0005 (custom identity)

## Context
Until now any caller could act as any customer: `customerId` came from the request body, and every endpoint was open. The system also had six separate front doors.

## Decisions

### Identity service (`Identity.Api`, port 5106)
- ASP.NET Core Identity on SQL Server (schema `identity`). Passwords need 8+ characters plus the default complexity rules. Accounts **lock for 5 minutes after 5 failed logins**.
- **Login errors don't reveal accounts:** an unknown email and a wrong password get the same 401 `Identity.InvalidCredentials`.
- **Access tokens:** RS256 JWTs, 15 minutes.
  - Claims: `sub` (user id), `email`, `name`, `role` (one or more of `customer`, `support`, `admin`), `jti`.
  - Issuer `oms-identity`, audience `oms-api`.
  - Roles live in the token, so a role change applies at the next login or refresh.
- **Refresh tokens:** 256 random bits, stored only as SHA-256 hashes, 14 days.
  - Each login starts a family, and each refresh rotates the token within it.
  - **Presenting a token that was already rotated revokes the whole family**, because someone else has a copy.
  - Logout revokes the family. A `rowversion` stops two parallel refreshes both rotating the same token.
- **Keys:** only the public key is published, at `/.well-known/jwks.json`, with `/.well-known/openid-configuration` alongside.
  - The `kid` is derived from the public key, so rotating keys changes it and verifiers pick the right one.
  - The private key comes from configuration (a secret store in production). Development generates `keys/identity-signing.pem`, which is gitignored.
- **Seeding:** roles are seeded at startup, plus an admin when `Identity:SeedAdmin` is configured (Development: `admin@oms.local`).

### Every service authenticates and authorizes for itself (defence in depth)
- `AddServiceDefaults()` adds JWT bearer validation and a **fallback policy that requires an authenticated user**: new endpoints are secure unless they opt out (`AllowAnonymous`). Health and API docs are anonymous.
- Services trust Identity either through `Auth:Authority` (OIDC discovery + JWKS, cached) or through a configured `Auth:PublicKeyPem` (tests, air-gapped setups). Claim names are kept as issued (`MapInboundClaims = false`).
- **Policies:** `admin`, and `staff` (admin or support).
- **Ownership rules live in Application handlers**, through `ICurrentUser`:
  - **Orders:** the customer is the token's `sub`; there is no `customerId` in the request.
    - `GET /orders/{id}` and cancel: another customer's order returns **404**, not 403, so ids can't be probed.
    - `GET /orders`: a customer gets their own orders; `?customerId=` for someone else returns 403. Staff must pass `customerId`.
  - **Payments and shipments:** visible to their owner or to staff; otherwise 404.
  - **Catalog:** reads are public; writes require admin.
  - **Inventory:** admin only. Customers never touch stock directly; the saga does, over RabbitMQ.
- Message consumers and workers run without a user. They act on behalf of the system and aren't subject to ownership checks.

### Gateway (`Gateway.Api`, YARP, port 5100)
- **Single entry point:** routes `/api/v1/{auth,users}` to Identity, `orders` to Ordering, `products` to Catalog, `stock` and `reservations` to Inventory, `payments` to Payment, and `shipments` to Shipping. Routes live in `appsettings.json`.
- **It does not authorize.** Routes are `anonymous` at the gateway. It *authenticates* only to partition rate limits by user; the services decide what's allowed.
  - Consequence: a request that bypasses the gateway gets no more access than one that goes through it.
- **Rate limits** (fixed window, no queueing):
  - API traffic: 100 per minute **per user** (validated `sub`; anonymous callers go by client address).
  - Login, registration and refresh: 10 per minute **per client address**, against credential stuffing.
  - A rejected request gets 429 problem details with `code: RateLimit.Exceeded` and a `Retry-After` header.
- **`X-Correlation-Id`:** the caller's value is kept if well-formed (`[A-Za-z0-9._-]{1,64}`); otherwise a new GUID is used, so arbitrary input never reaches logs. It is forwarded to the service and returned to the caller.
- **Forwarded headers:** YARP adds `X-Forwarded-For` and `X-Forwarded-Proto`. WebSockets pass through, ready for SignalR in Phase 6.

## Consequences
- All service tests authenticate with `TestSupport.TestTokens`: same algorithm, issuer, audience and claims, but a throwaway key that the hosts under test are configured to trust.
- An access token stays valid for up to 15 minutes after its roles change or its refresh family is revoked. That is the usual trade-off of stateless tokens; shorten the lifetime if it matters.
- Rate limits are per gateway instance (in-memory). Several gateway instances would need a distributed limiter (e.g. Redis) or sticky partitioning. That is noted for Phase 8.
- Not in scope: email confirmation, password reset, external identity providers, and multi-factor authentication.

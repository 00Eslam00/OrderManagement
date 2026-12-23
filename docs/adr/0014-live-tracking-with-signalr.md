# ADR-0014: Live tracking with SignalR

- Status: Accepted
- Date: 2026-12-03
- Builds on: ADR-0012 (Kafka streams), ADR-0013 (tokens and gateway)

## Context
Customers should watch an order move: status changes, the parcel's journey and the courier's position, live in the browser. The facts already exist as Kafka streams (`order-events`, `shipment-events`, `shipment-locations`).

## Decisions

### A Tracking service owns a read model built from the streams
- `Tracking.Api` (port 5107) consumes all three topics as consumer group `tracking` (inbox, exactly-once effects) into a `TrackedOrder` projection in SQL Server (schema `tracking`). The projection holds the current status, the shipment status and tracking number, the last position, and a timeline.
- **Out of order across topics:** each topic is ordered per order, but three topics are consumed concurrently, so a GPS point can arrive before `OrderPlaced`.
  - Every fact is applied only if it is newer than what the projection holds.
  - Older facts still fill in the timeline, which is always returned in event-time order.
  - Unknown orders are created on first sight; the owner is filled in when an order event arrives.
- A `Version` concurrency token makes two instances that update the same order from different topics take turns.

### SignalR hub `/hubs/tracking`
- Authenticated by the same JWTs as everything else.
  - Browsers can't put headers on a WebSocket, so the token may arrive as `?access_token=`.
  - That is **accepted on `/hubs/*` only**, to keep tokens out of other URLs, which end up in logs.
- `Track(orderId)` **joins the order's group first, then reads the snapshot**, so an update landing in between is never lost. Clients may see it twice; that is harmless, see below.
  - Customers may track only their own orders; staff may track any.
  - Anything else, including an order the projection hasn't seen yet, is "Order not found".
- **Typed client methods:** `OrderStatusChanged`, `ShipmentStatusChanged`, `CourierMoved`. Every update carries its event time.
- **Courier pushes are throttled per order** (`Tracking:MinLocationPushInterval`, default 1 s). The arrival always goes out, and the projection still records every point.
- **Delivery semantics:** pushes happen inside the inbox transaction, before it commits. A rolled-back event is retried and pushed again, so pushes are **at-least-once**. Clients apply them by event time, which makes duplicates and late arrivals harmless. This is enforced on both sides: in `TrackedOrder` and in the UI's `tracking.ts`.
- **Reconnects:** clients call `Track` again after reconnecting and start from a fresh snapshot (the same snapshot is available at `GET /api/v1/tracking/{orderId}`).

### Scale-out with the Redis backplane
With several Tracking instances, a browser is connected to one instance while its order's events may be consumed by another. The SignalR Redis backplane (`ConnectionStrings:Redis`, channel prefix `oms-tracking`) relays group messages between instances. An integration test sends from instance B to a client connected to A. Without Redis, a single instance works in-process.

**Security note:** the backplane package `Microsoft.AspNetCore.SignalR.StackExchangeRedis` ≤ 9.0.22 and the ASP.NET Core 9.0 runtime ≤ 9.0.22 are affected by CVE-2026-114147 (high, denial of service). The package is pinned to **9.0.23**, along with the `Microsoft.Extensions.*` packages it requires. **Hosts must also run ASP.NET Core runtime ≥ 9.0.23.** Moving to .NET 10 (10.0.15+) also fixes it, and .NET 9 itself went out of support on 2026-11-10.

### Gateway
- `/hubs/tracking/**` is proxied with WebSockets and **without a rate-limit policy**: long polling and reconnects make many requests that shouldn't use up the user's API budget.
- `/api/v1/tracking/**` uses the normal per-user limit.

### React UI (`web/tracking-ui`, since replaced by the OMS Console: see ADR-0020)
- Vite, React 18, TypeScript, `@microsoft/signalr` and Leaflet with OpenStreetMap tiles.
- Login, "your orders", then a live view: status badge, progress bar, map with the courier's route, and the timeline.
- Talks only to the gateway; the dev server proxies `/api` and `/hubs`, so there's one origin and no CORS.
- The token is kept in memory only. Unit tests cover the update-merging rules; CI runs them and the build.

## Consequences
- Each GPS point writes an inbox row and updates the projection. That's fine at simulator volumes. At real courier volumes, positions would bypass the inbox (latest-wins writes to Redis). That is noted for Phase 9.
- An order can't be tracked for the moment between placing it and Tracking consuming `OrderPlaced`; the UI retries.
- Access tokens expire after 15 minutes. The UI signs the user out on 401 rather than refreshing silently; refresh support is a possible UI follow-up.

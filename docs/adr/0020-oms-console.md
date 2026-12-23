# ADR-0020: The OMS Console replaces the tracking UI

- Status: Accepted. Supersedes the "React UI" section of ADR-0014.
- Date: 2026-12-23

## Context

The only web frontend was `web/tracking-ui`: a customer page to sign in, list your orders and follow one on a map.
Everything else (placing orders, the catalog, stock, roles, any staff work) was possible only through the API
(`requests/walkthrough.http`). The system needed one frontend for customers, support and administrators.

## Decision

A new app, `web/console` (the OMS Console), replaces `web/tracking-ui`. It covers every operation the gateway exposes
to people, and no others. The full API mapping is in [frontend-integration-plan.md](../frontend-integration-plan.md).

- **Stack:** React 19, TypeScript, Vite, Tailwind CSS v4 with design tokens, Radix primitives, TanStack Query and Table,
  React Hook Form with Zod, Recharts, SignalR and Leaflet. Pages, charts, maps and the SignalR client load on demand.
- **One origin:** the browser talks only to the gateway, through the Vite proxy in development and nginx in the image.
  `VITE_API_BASE_URL` can point elsewhere; nothing secret is bundled.
- **Sessions:** the access token stays in memory and is renewed 60 s before it expires. A 401 triggers one shared
  refresh and a retry. The refresh token is in `sessionStorage`, so a reload keeps the tab signed in and closing the
  tab ends the session. Identity offers no HttpOnly-cookie flow; adding one would let the token leave script reach
  entirely. Rotation and reuse detection limit what a stolen copy is worth.
- **Live data:** one SignalR connection per session, with reference-counted `Track`/`Untrack` per order. Table rows
  and the order page update from pushes. Snapshots (on subscribe and after a reconnect) also correct the cached
  order, because an order can change before the subscription exists. Without the hub, unfinished orders poll.
- **Business rules mirrored, not enforced:** the UI offers Cancel only in the states Ordering allows and validates
  forms with the backend's own limits. The server stays the authority; its 400, 404 and 409 answers are shown as they
  come.
- **No invented capability.** Where the backend has no endpoint, the UI has no feature. The dashboard computes from
  the user's own orders and says so. Staff look orders up by order or customer id, because there is no staff listing.
  The gaps are listed in the integration plan.
- **The image stays the same:** `deploy/docker/web.Dockerfile` builds the console (lint, tests, build) and serves it
  from unprivileged nginx with the same CSP. Fonts are self-hosted and never inlined, because the CSP refuses `data:`.

## Consequences

- The tracking logic (`tracking.ts`, event-time merging) and its tests moved over unchanged.
- Each backend gap in the plan (staff order listing, server-side order filters, aggregates, a stock listing, a user
  directory) needs a backend change before the console can offer it.
- Customer and staff screens share one bundle, guarded by role. The server enforces access regardless.

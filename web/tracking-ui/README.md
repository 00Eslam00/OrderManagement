# Tracking UI

A small React app for customers to follow their orders live: status timeline, delivery progress, and the courier on a
map. It talks only to the gateway (`/api` for REST, `/hubs/tracking` for SignalR), which the Vite dev server proxies.

```bash
npm install
```

```bash
npm run dev
```

Open http://localhost:5173. The backend (Identity, gateway, Ordering, Tracking, and the rest) must be running; see the
root README. Set `OMS_GATEWAY` to proxy to a gateway other than `http://localhost:5100`.

| Command | |
|---|---|
| `npm test` | Unit tests for the tracking state (Vitest) |
| `npm run build` | Type-check and production build to `dist/` |

Design notes:
- Updates are applied by event time (`src/tracking.ts`): late pushes only fill in the timeline, and repeats change
  nothing. The server pushes at-least-once, so this is required, not cosmetic.
- After any reconnect the app calls `Track` again and starts from a fresh snapshot, so nothing missed while offline
  is lost.
- The access token lives in memory only (signing out = reload). For WebSockets SignalR sends it as `?access_token=`,
  which the services accept on `/hubs/*` paths only.

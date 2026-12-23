# OMS Console

The web frontend of the Order Management System, for customers, support and administrators. It talks only to the API
gateway. Every screen maps to a real endpoint; [docs/frontend-integration-plan.md](../../docs/frontend-integration-plan.md)
lists them, plus what the backend doesn't offer yet. The decision record is [ADR-0020](../../docs/adr/0020-oms-console.md).

## Run it

The backend must be running (the whole system in compose, or the services from the IDE; see the root README).

```bash
npm install
npm run dev
```

Open http://localhost:5173. Sign in as the development admin `admin@oms.local` / `Admin_Passw0rd!`, or register a
customer.

In compose, the `web` container serves the production build on the same port. Stop it first, or run the dev server
on another port: `PORT=5174 npm run dev`.

## Configuration

Copy `.env.example` to `.env.local` to override anything. Only `VITE_*` variables reach the browser, and none is a
secret.

| Variable | Default | |
|---|---|---|
| `VITE_API_BASE_URL` | empty (same origin) | The gateway as the browser sees it. Empty means `/api` and `/hubs` go through the dev proxy (or nginx in the image), so no CORS is needed |
| `VITE_API_TIMEOUT_MS` | `15000` | REST request timeout |
| `OMS_GATEWAY` | `http://localhost:5100` | Dev server only: where Vite proxies `/api` and `/hubs` |

## Scripts

| Command | |
|---|---|
| `npm run dev` | Dev server with the gateway proxy |
| `npm run lint` | ESLint, including the React Compiler hook rules |
| `npm run typecheck` | TypeScript, strict |
| `npm test` | Vitest: API client (refresh and retry, problem details, timeouts), tracking merge rules, status rules, dashboard maths, redirect guard |
| `npm run build` | Type-check and production build to `dist/` |

CI and the container image run lint, tests and build.

## Structure

```
src/app/         providers, router (lazy pages, breadcrumbs), query client
src/config/      env, role-filtered navigation
src/services/    api/ (the single HTTP client), one service per backend domain, realtime/ (SignalR hub)
src/features/    auth, dashboard, orders, catalog, inventory, access, account
src/components/  ui/ (Radix-based primitives), layout/ (shell, sidebar, top bar, ⌘K), shared/ (table, states, …)
src/lib/         formatting, theme, utilities
src/types/       DTOs mirroring the backend records
```

## Conventions

- **API access:** only through `services/*`, which uses `services/api/client.ts`. Errors arrive as `ApiError`; show them
  with `describeError`, which never exposes server internals.
- **Server state:** TanStack Query, with key factories in each feature's `queries.ts`. Gateway rate limits are 100
  requests per minute per user, so keep `staleTime` and avoid per-row fan-out on large pages.
- **Forms:** React Hook Form with Zod schemas that copy the backend validators. Map server validation errors with
  `toFieldPath`.
- **Buttons:** `Button` defaults to `type="button"`. A submit button must say `type="submit"`.
- **Styling:** use the design tokens in `src/index.css` (`bg-surface`, `text-muted-foreground`, …), not raw colours,
  so dark mode stays consistent.
- **CSP:** the image sends `default-src 'self'`. No inline scripts, no third-party origins except map tiles, and
  fonts are bundled files.

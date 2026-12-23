# Frontend integration plan: OMS Console

The OMS Console (`web/console`) is the web frontend for the whole system. It replaces the customer-only
`web/tracking-ui`; that app's live-tracking state logic and its tests moved into the console unchanged.

## 1. What the backend offers

Everything goes through the **YARP gateway** (`http://localhost:5100` locally, `gateway:8080` in compose). The browser
never calls a service directly. In development Vite proxies `/api` and `/hubs` to the gateway. In the image, nginx does
the same. The browser therefore sees one origin, needs no CORS, and the SignalR WebSocket is proxied like any request.

**Auth:** Identity issues RS256 JWT access tokens (15 min) and rotating refresh tokens (14 days, in the JSON body; no
cookies). Reusing a rotated refresh token revokes the whole session family. Roles are `customer`, `support` and
`admin`; "staff" means support or admin.

**Errors:** RFC 9457 problem details carry a machine-readable `code` (for example `Order.InvalidTransition`).
Validation errors add `errors: { "Lines[0].Quantity": ["…"] }`, keyed by PascalCase property paths.

**Paging:** `PagedResult<T>` is `{ items, page, pageSize, totalCount, totalPages, hasNextPage }`, with `pageSize` from 1
to 100.

**Gateway limits:** 100 requests per minute per user, and 10 per minute per IP on `/api/v1/auth/*`. A refusal is a
429 with `Retry-After`. An unready service returns 503 at once.

### API integration matrix

| Feature | Service | Method | Endpoint | Request | Response | Auth |
|---|---|---|---|---|---|---|
| Register | Identity | POST | `/api/v1/auth/register` | `{ email, password, fullName }` | 201 `{ id }` | anonymous |
| Sign in | Identity | POST | `/api/v1/auth/login` | `{ email, password }` | `TokenPair` | anonymous |
| Refresh | Identity | POST | `/api/v1/auth/refresh` | `{ refreshToken }` | `TokenPair` (rotated) | anonymous |
| Sign out | Identity | POST | `/api/v1/auth/logout` | `{ refreshToken }` | 204 | anonymous |
| Profile | Identity | GET | `/api/v1/users/me` | | `{ id, email, fullName, roles[] }` | signed in |
| Grant role | Identity | POST | `/api/v1/users/{id}/roles` | `{ role }` | 204 | admin |
| Place order | Ordering | POST | `/api/v1/orders` (+ `Idempotency-Key`) | `{ shippingAddress{street,city,postalCode,country}, lines[{productId,productName,unitPrice,currency,quantity}] }` | 201 `{ id }` | signed in |
| Order details | Ordering | GET | `/api/v1/orders/{id}` | | `OrderDetailsDto` | owner or staff |
| List orders | Ordering | GET | `/api/v1/orders?customerId=&page=&pageSize=` | | `PagedResult<OrderSummaryDto>`, newest first | own; staff must pass `customerId` |
| Cancel order | Ordering | POST | `/api/v1/orders/{id}/cancel` | `{ reason }` (1–500 chars) | 204; 409 invalid transition | owner or staff |
| List products | Catalog | GET | `/api/v1/products?search=&includeInactive=&page=&pageSize=` | | `PagedResult<ProductDto>`, by name | anonymous |
| Product | Catalog | GET | `/api/v1/products/{id}` | | `ProductDto` | anonymous |
| Create product | Catalog | POST | `/api/v1/products` | `{ sku, name, description?, price, currency }` | 201 `{ id }`; 409 duplicate SKU | admin |
| Update product | Catalog | PUT | `/api/v1/products/{id}` | `{ name, description?, price, currency }` | 204 | admin |
| Deactivate product | Catalog | DELETE | `/api/v1/products/{id}` | | 204 (soft delete) | admin |
| Stock level | Inventory | GET | `/api/v1/stock/{productId}` | | `StockItemDto` (on hand, reserved, available, reservations) | admin |
| Start tracking stock | Inventory | POST | `/api/v1/stock` | `{ productId, initialQuantity }` (0–1,000,000) | 201; 409 exists | admin |
| Restock | Inventory | POST | `/api/v1/stock/{productId}/restock` | `{ quantity }` (1–1,000,000) | 204 | admin |
| Payment | Payment | GET | `/api/v1/payments/{orderId}` | | `PaymentDto` (Authorized, Declined, Refunded) | owner or staff |
| Shipment | Shipping | GET | `/api/v1/shipments/{orderId}` | | `ShipmentDto` (Created, PickedUp, InTransit, Delivered) | owner or staff |
| Tracking snapshot | Tracking | GET | `/api/v1/tracking/{orderId}` | | `TrackingSnapshot` with timeline | owner or staff |
| Live tracking | Tracking | WS | `/hubs/tracking`: `Track(orderId)`, `Untrack(orderId)`; pushes `OrderStatusChanged`, `ShipmentStatusChanged`, `CourierMoved` | | snapshot, then pushes | owner or staff (`?access_token=`) |

The console deliberately does **not** expose the reservation endpoints (`POST /reservations`, `DELETE
/reservations/{id}`, `POST /reservations/{id}/fulfill`). The order saga drives them, and calling them by hand would
desynchronise it from the orders it serves.

### Business rules the UI mirrors

- **Order lifecycle:** `Pending → StockReserved → Paid → Shipped → Delivered`, with `Failed` (from Pending or
  StockReserved) and `Cancelled` (from Pending, StockReserved or Paid). The saga moves orders forward. A user can only
  **cancel**, and only before shipping, with a reason. The UI offers Cancel only in those three states. The server
  still decides: a 409 because the saga moved on first is shown, and the order is refetched.
- **Placing an order:** 1 to 50 lines, one currency, each product once, quantity 1 to 1000. The client sends the
  catalog's name and price as a snapshot. An `Idempotency-Key` per draft makes retries and double clicks safe.
- **Visibility:** another customer's order returns 404, exactly like a missing one.

## 2. Pages and navigation

| Section | Page | Route | Who |
|---|---|---|---|
| Overview | Dashboard | `/` | signed in |
| Orders | Orders list | `/orders` (`?customer=&page=&size=`) | signed in (staff choose a customer) |
| | Order details, live | `/orders/:id` | owner or staff |
| | New order | `/orders/new` | signed in |
| Catalog | Products | `/products` (`?q=&inactive=&page=&size=`) | signed in |
| | Product details | `/products/:id` | signed in (stock panel: admin) |
| Operations | Inventory | `/inventory` | admin |
| Administration | Access and roles | `/access` | admin |
| Account | Profile and preferences | `/account` | signed in |
| | Sign in, register | `/login`, `/register` | anonymous |

The sidebar is built from `src/config/navigation.ts`, filtered by role, so nobody sees an entry the API would refuse.

## 3. Architecture

React 19, TypeScript, Vite, Tailwind CSS v4, Radix primitives (shadcn-style components in `components/ui`), TanStack
Query and Table, React Hook Form with Zod, Recharts, Lucide, Sonner, SignalR and Leaflet.

```
src/app/         providers, router, query client
src/config/      env, navigation
src/services/    api client, one service per backend domain, realtime hub
src/features/    auth, dashboard, orders, catalog, inventory, access, account
src/components/  ui (primitives), layout (shell), shared (page header, data table, states, …)
src/lib/         formatting, utils, hooks
src/types/       DTOs that mirror the backend records
```

- **One API client** (`services/api/client.ts`): base URL from `VITE_API_BASE_URL`, bearer header, timeout plus caller
  cancellation, one shared refresh on a 401 followed by a single retry, problem details parsed into `ApiError`, and
  429 and 503 surfaced with useful messages.
- **Tokens:** the access token stays in memory. The refresh token sits in `sessionStorage`, so a reload keeps the tab
  signed in while closing the tab ends the session. The CSP (`script-src 'self'`) limits the XSS exposure. The backend
  offers no HttpOnly cookie flow; that would be the next step. The session refreshes 60 s before the access token
  expires.
- **Realtime:** one SignalR connection per session, with reference-counted `Track`/`Untrack` per order. On reconnect
  every tracked order is re-subscribed from a fresh snapshot. The orders table updates its rows live, and the details
  page applies pushes by event time (`tracking.ts`, unit-tested). When the hub is offline, unfinished orders poll every
  10 s.
- **Rate-limit budget:** staleTime 30 s, no retries on 4xx, a stock lookup only for visible rows, and the dashboard
  stats fetched once at page size 100.

## 4. Capabilities the backend does not have

The UI does not invent these. Each is listed here as a candidate backend change:

1. **No "all orders" listing for staff.** `GET /orders` requires `customerId` for staff, and there is no user
   directory. Staff work from an order id or a customer id; an order's page links to "all orders from this customer".
2. **No server-side order search, status filter, date filter or sorting.** The list is newest first and paged; the UI
   offers no filters that would only filter one page.
3. **No aggregates or reporting.** Dashboard metrics cover the signed-in user's own orders, computed from their full
   order list (capped at 500 most recent and labelled when capped). There are no platform-wide revenue or volume figures.
4. **No list of stock items.** Inventory shows the catalog's products and looks up stock for each visible row.
5. **No user listing, profile editing, password change or role removal.** Admins can only grant a role, by user id.
6. **No order history API** beyond the Tracking projection's timeline, which is what the details page shows.
7. **No notifications, no product reactivation, no editing an order after placement.**

## 5. Verification

Checked against the real system (docker compose, through the gateway), in the dev server and in the production
nginx image with its CSP:

- **Sign-in:** wrong password, then sign-in; reload keeps the session; sign-out; `?next=` returns to the requested page.
  Registration enforces Identity's password rules and signs the new customer in.
- **Catalog:** create a product (field validation, duplicate SKU → 409 on the field), edit the price, deactivate it.
  Stock: start tracking, restock, low-stock state.
- **Orders, happy path:** order from a product page; the status moves Pending → Delivered by push alone, with the
  payment, the shipment, the courier on the map and the timeline.
- **Orders, failure:** an out-of-stock order shows Failed with the backend's reason.
- **Cancel:** with Payment stopped, the order holds at Stock reserved; cancel requires a reason and records it.
- **Access:** a customer sees only their own orders (another user's returns not found) and no admin pages. Staff list a
  customer's orders by id. An admin grants a role.
- **Layouts:** dark mode, mobile layout with slide-over navigation, ⌘K search.
- **Production image:** zero console errors under the CSP, with fonts, map tiles and the WebSocket through nginx.

Automated: `npm run lint`, `npm test` (29 tests), `npm run build`, and `tests/Deploy.Tests` (image rules).

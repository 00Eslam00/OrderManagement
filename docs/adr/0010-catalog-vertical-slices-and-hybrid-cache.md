# ADR-0010: Catalog as vertical slices with HybridCache over Redis

- Status: Accepted
- Date: 2026-11-07

## Context
Catalog is read-heavy CRUD: create, read, list, update and deactivate products. Splitting it into four Clean Architecture projects would add ceremony without protecting any complex rules.

## Decisions

### Vertical slices in one project
- `Catalog.Api/Features/Products/<Feature>.cs` holds each feature's request, validator, handler and endpoint.
- `Product` is a small entity with its own validation in `Domain/`.
- Handlers use `CatalogDbContext` directly; there are no repositories.
- It still uses the shared MediatR pipeline (logging, validation, concurrency retry, unit of work) and the shared web conventions. Architecture tests apply the same "handlers are internal sealed" and "domain types are sealed" rules.

### Cache-aside with HybridCache
- `GET /products/{id}` goes through `HybridCache` (`Microsoft.Extensions.Caching.Hybrid`). The in-process L1 lasts 30 s, the Redis L2 lasts 10 min, and stampede protection gives one database call per key.
- Misses are evicted immediately, so "not found" is never cached.
- Writes **commit first, then evict**. Evicting before the commit would let a concurrent read re-cache the old row.
- Another instance's L1 can serve a stale product for up to 30 s after an update. That is acceptable for catalog data: orders store their own price snapshot. If it becomes a problem, Phase 4 can broadcast evictions over Kafka.
- Listings are not cached because they vary by search and page.

### Soft delete
`DELETE` deactivates the product. It stays readable by id (history, links) and drops out of default listings (`includeInactive=true` shows it).

## Consequences
- Catalog prices are not yet used by Ordering. Ordering still accepts a client-supplied price snapshot. Phase 3/4 will feed Ordering from Catalog events instead of trusting the client.

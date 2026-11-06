using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Events;
using BuildingBlocks.Domain;
using Microsoft.EntityFrameworkCore;
using Ordering.Application.Abstractions;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.ReadModel;

namespace Ordering.Infrastructure.Persistence;

public sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options, IDomainEventDispatcher dispatcher)
    : DbContext(options), IUnitOfWork
{
    public const string Schema = "ordering";

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderSummary> OrderSummaries => Set<OrderSummary>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    /// <summary>
    /// Dispatches domain events before committing, so read-model projections are written in the same
    /// transaction as the aggregate change. Handlers may raise further events; we loop until none remain.
    /// </summary>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            var aggregates = ChangeTracker.Entries<IAggregateRoot>()
                .Select(e => e.Entity)
                .Where(a => a.DomainEvents.Count != 0)
                .ToList();

            if (aggregates.Count == 0)
            {
                break;
            }

            var events = aggregates.SelectMany(a => a.DomainEvents).OrderBy(e => e.OccurredAt).ToList();
            aggregates.ForEach(a => a.ClearDomainEvents());
            await dispatcher.DispatchAsync(events, cancellationToken).ConfigureAwait(false);
        }

        return await base.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrderingDbContext).Assembly);
    }
}

using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Events;
using BuildingBlocks.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Persistence;

/// <summary>
/// Base DbContext for every service. It is the service's <see cref="IUnitOfWork"/>:
/// <list type="bullet">
/// <item>Dispatches domain events before committing, so in-process handlers (projections, later the outbox)
/// write in the same transaction. Handlers may raise more events; it loops until none remain.</item>
/// <item>Translates provider exceptions into Application-level ones, so upper layers stay database-agnostic.</item>
/// </list>
/// </summary>
public abstract class ServiceDbContext(DbContextOptions options, IDomainEventDispatcher dispatcher)
    : DbContext(options), IUnitOfWork
{
    // SQL Server: 2627 = unique constraint, 2601 = unique index.
    private static readonly int[] UniqueViolationNumbers = [2627, 2601];

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await DispatchDomainEventsAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return await base.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException("The data was changed by another transaction.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException sql && UniqueViolationNumbers.Contains(sql.Number))
        {
            throw new UniqueConstraintViolationException("A row with the same unique key already exists.", ex);
        }
    }

    public void DiscardChanges() => ChangeTracker.Clear();

    private async Task DispatchDomainEventsAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var aggregates = ChangeTracker.Entries<IAggregateRoot>()
                .Select(e => e.Entity)
                .Where(a => a.DomainEvents.Count != 0)
                .ToList();

            if (aggregates.Count == 0)
            {
                return;
            }

            var events = aggregates.SelectMany(a => a.DomainEvents).OrderBy(e => e.OccurredAt).ToList();
            aggregates.ForEach(a => a.ClearDomainEvents());
            await dispatcher.DispatchAsync(events, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>For design-time tooling (`dotnet ef`) where no handlers exist.</summary>
public sealed class NullDomainEventDispatcher : IDomainEventDispatcher
{
    public static readonly NullDomainEventDispatcher Instance = new();

    public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

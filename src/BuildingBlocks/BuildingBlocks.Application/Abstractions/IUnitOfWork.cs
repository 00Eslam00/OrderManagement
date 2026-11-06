namespace BuildingBlocks.Application.Abstractions;

/// <summary>Commits all changes made while handling a command in a single transaction.</summary>
public interface IUnitOfWork
{
    /// <exception cref="ConcurrencyConflictException">Another transaction changed the same data first.</exception>
    /// <exception cref="UniqueConstraintViolationException">A concurrent transaction inserted the same unique key.</exception>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Forgets all pending, uncommitted changes so a command can be retried against fresh data.</summary>
    void DiscardChanges();
}

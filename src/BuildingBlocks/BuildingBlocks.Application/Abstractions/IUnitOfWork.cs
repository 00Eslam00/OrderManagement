namespace BuildingBlocks.Application.Abstractions;

/// <summary>Commits all changes made while handling a command in a single transaction.</summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

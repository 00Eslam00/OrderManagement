using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using MediatR;

namespace BuildingBlocks.Application.Behaviors;

public sealed class ConcurrencyRetryOptions
{
    /// <summary>Total attempts, including the first.</summary>
    public int MaxAttempts { get; init; } = 10;

    /// <summary>Backoff grows linearly per attempt, plus up to one BaseDelay of random jitter to spread out retries.</summary>
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(15);
}

/// <summary>
/// Sits outside <see cref="UnitOfWorkBehavior{TRequest,TResponse}"/>: on a concurrency conflict it discards the stale
/// tracked state and re-runs handler + save, so the handler re-reads current data and re-checks the business rules.
/// </summary>
public sealed class ConcurrencyRetryBehavior<TRequest, TResponse>(IUnitOfWork unitOfWork, ConcurrencyRetryOptions options)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRetryOnConcurrencyConflict
    where TResponse : Result
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await next(cancellationToken).ConfigureAwait(false);
            }
            catch (ConcurrencyConflictException) when (attempt < options.MaxAttempts)
            {
                unitOfWork.DiscardChanges();
                await Task.Delay(Backoff(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private TimeSpan Backoff(int attempt)
    {
        if (options.BaseDelay <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

#pragma warning disable CA5394 // Jitter, not security.
        var jitter = Random.Shared.NextDouble();
#pragma warning restore CA5394
        return options.BaseDelay * (attempt + jitter);
    }
}

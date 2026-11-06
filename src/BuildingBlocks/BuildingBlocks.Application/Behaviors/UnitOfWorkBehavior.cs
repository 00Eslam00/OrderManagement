using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using MediatR;

namespace BuildingBlocks.Application.Behaviors;

/// <summary>
/// Commits the unit of work after a command succeeds. A failed command's tracked changes are discarded, so a later
/// save in the same scope can't persist them half-applied. Queries never commit.
/// </summary>
public sealed class UnitOfWorkBehavior<TRequest, TResponse>(IUnitOfWork unitOfWork)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IBaseCommand
    where TResponse : Result
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var response = await next(cancellationToken).ConfigureAwait(false);

        if (response.IsSuccess)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            unitOfWork.DiscardChanges();
        }

        return response;
    }
}

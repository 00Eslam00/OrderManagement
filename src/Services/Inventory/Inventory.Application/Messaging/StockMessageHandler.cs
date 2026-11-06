using BuildingBlocks.Application.Messaging.Integration;
using MediatR;
using Microsoft.Extensions.Logging;
using App = Inventory.Application.Stock;
using Messages = Contracts.Inventory;

namespace Inventory.Application.Messaging;

/// <summary>
/// Inventory's side of the order saga: translates commands from Ordering into the existing application commands
/// (same validation, retries and rules as the HTTP API) and replies with the outcome.
/// </summary>
internal sealed partial class StockMessageHandler(ISender sender, IMessageOutbox outbox, ILogger<StockMessageHandler> logger)
    : IIntegrationMessageHandler<Messages.ReserveStock>,
      IIntegrationMessageHandler<Messages.ReleaseStock>,
      IIntegrationMessageHandler<Messages.FulfillStock>
{
    public async Task Handle(Messages.ReserveStock message, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var result = await sender.Send(
            new App.ReserveStock(message.OrderId, [.. message.Lines.Select(l => new App.ReserveStockLine(l.ProductId, l.Quantity))]),
            cancellationToken).ConfigureAwait(false);

        // A failed command has already discarded its partial changes, so only the reply is committed.
        if (result.IsSuccess)
        {
            outbox.Publish(new Messages.StockReserved(message.OrderId));
        }
        else
        {
            outbox.Publish(new Messages.StockReservationFailed(message.OrderId, result.Error.Code, result.Error.Description));
        }
    }

    public async Task Handle(Messages.ReleaseStock message, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        await sender.Send(new App.ReleaseStock(message.OrderId), cancellationToken).ConfigureAwait(false);
    }

    public async Task Handle(Messages.FulfillStock message, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var result = await sender.Send(new App.FulfillStock(message.OrderId), cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            // E.g. the reservation expired before shipping. The goods already left, so don't block the queue:
            // flag it for a stock count instead.
            LogFulfillFailed(logger, message.OrderId, result.Error.Code, result.Error.Description);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not fulfill stock for shipped order {OrderId}: {Code} {Reason}")]
    private static partial void LogFulfillFailed(ILogger logger, Guid orderId, string code, string reason);
}

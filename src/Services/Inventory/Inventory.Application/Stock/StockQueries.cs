using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using Inventory.Application.Abstractions;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock;

public sealed record ReservationDto(Guid OrderId, int Quantity, DateTimeOffset ReservedAt, DateTimeOffset ExpiresAt);

public sealed record StockItemDto(
    Guid ProductId,
    int QuantityOnHand,
    int QuantityReserved,
    int QuantityAvailable,
    IReadOnlyList<ReservationDto> Reservations,
    DateTimeOffset UpdatedAt);

public sealed record GetStockItem(Guid ProductId) : IQuery<StockItemDto>;

internal sealed class GetStockItemHandler(IStockQueries queries) : IQueryHandler<GetStockItem, StockItemDto>
{
    public async Task<Result<StockItemDto>> Handle(GetStockItem request, CancellationToken cancellationToken)
    {
        var item = await queries.GetAsync(request.ProductId, cancellationToken).ConfigureAwait(false);
        return item is null ? StockErrors.NotFound(new ProductId(request.ProductId)) : item;
    }
}

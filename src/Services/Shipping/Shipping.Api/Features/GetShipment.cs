using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Web;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Shipping.Api.Data;
using Shipping.Api.Domain;

namespace Shipping.Api.Features;

public sealed record ShipmentItemDto(Guid ProductId, string ProductName, int Quantity);

public sealed record ShipmentDto(
    Guid Id,
    Guid OrderId,
    string TrackingNumber,
    string Status,
    double Progress,
    double CurrentLatitude,
    double CurrentLongitude,
    string City,
    string Country,
    IReadOnlyList<ShipmentItemDto> Items,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeliveredAt);

public sealed record GetShipment(Guid OrderId) : IQuery<ShipmentDto>;

/// <summary>Customers track their own shipments only; others look missing. Staff see all.</summary>
internal sealed class GetShipmentHandler(ShippingDbContext db, ICurrentUser user) : IQueryHandler<GetShipment, ShipmentDto>
{
    public async Task<Result<ShipmentDto>> Handle(GetShipment request, CancellationToken cancellationToken)
    {
        var shipment = await db.Shipments.AsNoTracking().FirstOrDefaultAsync(s => s.OrderId == request.OrderId, cancellationToken);

        return shipment is null || !user.CanAccess(shipment.CustomerId)
            ? ShipmentErrors.NotFound(request.OrderId)
            : new ShipmentDto(
                shipment.Id,
                shipment.OrderId,
                shipment.TrackingNumber,
                shipment.Status.ToString(),
                Math.Round(shipment.Progress, 4),
                shipment.CurrentLatitude,
                shipment.CurrentLongitude,
                shipment.Address.City,
                shipment.Address.Country,
                [.. shipment.Items.Select(i => new ShipmentItemDto(i.ProductId, i.ProductName, i.Quantity))],
                shipment.CreatedAt,
                shipment.DeliveredAt);
    }
}

internal static class ShipmentEndpoints
{
    public static IEndpointRouteBuilder MapShipmentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/shipments/{orderId:guid}", async (Guid orderId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetShipment(orderId), ct)).Match(Results.Ok))
            .WithTags("Shipments")
            .WithName(nameof(GetShipment))
            .WithSummary("The shipment for an order: tracking number, courier status, progress and position")
            .Produces<ShipmentDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}

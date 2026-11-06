using BuildingBlocks.Application.Messaging.Integration;
using Contracts.Shipping;
using Microsoft.EntityFrameworkCore;
using Shipping.Api.Data;
using Shipping.Api.Domain;

namespace Shipping.Api.Messaging;

/// <summary>Shipping's side of the order saga. Idempotent per order: a repeat reports the existing shipment.</summary>
internal sealed class ShipmentMessageHandler(ShippingDbContext db, IMessageOutbox outbox, TimeProvider clock)
    : IIntegrationMessageHandler<CreateShipment>
{
    public async Task Handle(CreateShipment message, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var shipment = await db.Shipments.FirstOrDefaultAsync(s => s.OrderId == message.OrderId, cancellationToken);
        if (shipment is null)
        {
            var now = clock.GetUtcNow();
            var address = message.Address;
            var created = Shipment.Create(
                message.OrderId,
                message.CustomerId,
                new DeliveryAddress(address.Street, address.City, address.PostalCode, address.Country),
                [.. message.Lines.Select(l => new ShipmentItem(l.ProductId, l.ProductName, l.Quantity))],
                TrackingNumbers.New(now),
                now);

            if (created.IsFailure)
            {
                // A command we can never fulfil: fail loudly so it lands in the dead-letter queue.
                throw new InvalidOperationException($"Cannot create shipment for order {message.OrderId}: {created.Error.Description}");
            }

            shipment = created.Value;
            db.Shipments.Add(shipment);
        }

        outbox.Publish(new ShipmentCreated(message.OrderId, shipment.Id, shipment.TrackingNumber));
    }
}

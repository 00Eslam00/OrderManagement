using BuildingBlocks.Application.Events;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shipping.Api.Data;
using Shipping.Api.Domain;
using Shipping.Api.Domain.Events;
using ShipmentStream = Contracts.Shipping;

namespace Shipping.Api.Courier;

/// <summary>Bound from "Shipping:Courier". Drives the simulated couriers.</summary>
public sealed class CourierOptions
{
    public const string Section = "Shipping:Courier";

    public bool Enabled { get; set; } = true;

    public TimeSpan TickInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a new parcel waits at the warehouse before pickup.</summary>
    public TimeSpan PickupDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Ticks from pickup to the door.</summary>
    public int StepsToDeliver { get; set; } = 10;
}

public sealed record CourierPosition(Guid OrderId, Guid ShipmentId, double Latitude, double Longitude, double Progress, DateTimeOffset RecordedAt);

/// <summary>
/// One simulation tick for every parcel on the road: pick up parcels that have waited long enough, move the rest
/// one step. Status changes commit with the tick (and stream via the outbox); returns the positions to broadcast.
/// </summary>
public sealed record AdvanceCouriers(int BatchSize = 100) : ICommand<IReadOnlyList<CourierPosition>>, IRetryOnConcurrencyConflict;

internal sealed class AdvanceCouriersHandler(ShippingDbContext db, TimeProvider clock, IOptions<CourierOptions> options)
    : ICommandHandler<AdvanceCouriers, IReadOnlyList<CourierPosition>>
{
    public async Task<Result<IReadOnlyList<CourierPosition>>> Handle(AdvanceCouriers request, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var step = 1.0 / Math.Max(1, settings.StepsToDeliver);

        var active = await db.Shipments
            .Where(s => s.Status != ShipmentStatus.Delivered)
            .OrderBy(s => s.CreatedAt)
            .Take(request.BatchSize)
            .ToListAsync(cancellationToken);

        var moved = new List<CourierPosition>();
        foreach (var shipment in active)
        {
            var result = shipment.Status == ShipmentStatus.Created
                ? (now - shipment.CreatedAt >= settings.PickupDelay ? shipment.PickUp(now) : null)
                : shipment.Advance(step, now);

            if (result is { IsSuccess: true })
            {
                moved.Add(new CourierPosition(shipment.OrderId, shipment.Id, shipment.CurrentLatitude, shipment.CurrentLongitude, Math.Round(shipment.Progress, 4), now));
            }
        }

        return moved;
    }
}

/// <summary>Appends shipment status changes to <c>shipment-events</c> via the outbox, in the same transaction.</summary>
internal sealed class StreamShipmentEvents(IMessageOutbox outbox) : IDomainEventHandler<ShipmentStatusChanged>
{
    public Task Handle(ShipmentStatusChanged domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        outbox.Stream(
            new ShipmentStream.ShipmentStatusChanged(
                domainEvent.OrderId, domainEvent.ShipmentId, domainEvent.TrackingNumber, domainEvent.Status.ToString(), domainEvent.ChangedAt),
            domainEvent.OrderId.ToString(),
            domainEvent.OrderId);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Ticks the simulation and broadcasts each moved courier's GPS position straight to Kafka. Positions are published
/// only after the tick commits, and a lost point is harmless (the next tick sends a newer one).
/// </summary>
internal sealed partial class CourierSimulatorWorker(
    IServiceScopeFactory scopes,
    IStreamPublisher stream,
    IOptions<CourierOptions> options,
    ILogger<CourierSimulatorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Value.TickInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                IReadOnlyList<CourierPosition> positions;
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new AdvanceCouriers(), stoppingToken);
                    positions = result.IsSuccess ? result.Value : [];
                }

                foreach (var p in positions)
                {
                    await stream.PublishAsync(
                        new ShipmentStream.CourierLocationUpdated(p.OrderId, p.ShipmentId, p.Latitude, p.Longitude, p.Progress, p.RecordedAt),
                        p.OrderId.ToString(),
                        stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTickFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Courier simulation tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);
}

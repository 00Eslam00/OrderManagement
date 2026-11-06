using BuildingBlocks.Application.Events;
using Ordering.Domain.Orders.Events;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.ReadModel;

/// <summary>Denormalized row for order lists. Written only by <see cref="OrderSummaryProjection"/>.</summary>
public sealed class OrderSummary
{
    public Guid OrderId { get; set; }

    public Guid CustomerId { get; set; }

    public string Status { get; set; } = string.Empty;

    public decimal TotalAmount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public int ItemCount { get; set; }

    public DateTimeOffset PlacedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Keeps <see cref="OrderSummary"/> in step with the Order aggregate, inside the same transaction.</summary>
internal sealed class OrderSummaryProjection(OrderingDbContext db)
    : IDomainEventHandler<OrderPlaced>, IDomainEventHandler<OrderStatusChanged>
{
    public Task Handle(OrderPlaced domainEvent, CancellationToken cancellationToken)
    {
        db.OrderSummaries.Add(new OrderSummary
        {
            OrderId = domainEvent.OrderId.Value,
            CustomerId = domainEvent.CustomerId.Value,
            Status = "Pending",
            TotalAmount = domainEvent.TotalAmount,
            Currency = domainEvent.Currency,
            ItemCount = domainEvent.ItemCount,
            PlacedAt = domainEvent.PlacedAt,
            UpdatedAt = domainEvent.PlacedAt,
        });

        return Task.CompletedTask;
    }

    public async Task Handle(OrderStatusChanged domainEvent, CancellationToken cancellationToken)
    {
        // FindAsync also sees a summary added earlier in this same unit of work.
        var summary = await db.OrderSummaries.FindAsync([domainEvent.OrderId.Value], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Read model is missing order {domainEvent.OrderId}.");

        summary.Status = domainEvent.To.ToString();
        summary.UpdatedAt = domainEvent.ChangedAt;
    }
}

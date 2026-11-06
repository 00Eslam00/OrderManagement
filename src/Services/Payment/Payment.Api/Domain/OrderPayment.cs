using BuildingBlocks.Domain;

namespace Payment.Api.Domain;

public enum PaymentStatus
{
    Authorized,
    Declined,
    Refunded,
}

public static class PaymentErrors
{
    public static readonly Error NotRefundable = Error.Conflict("Payment.NotRefundable", "Only an authorized payment can be refunded.");

    public static Error NotFound(Guid orderId) => Error.NotFound("Payment.NotFound", $"Order '{orderId}' has no payment.");
}

/// <summary>The outcome of charging one order. At most one per order (unique), which makes authorization idempotent.</summary>
public sealed class OrderPayment : AggregateRoot<Guid>
{
    private OrderPayment(Guid orderId, Guid customerId, decimal amount, string currency, DateTimeOffset now)
        : base(Guid.CreateVersion7())
    {
        OrderId = orderId;
        CustomerId = customerId;
        Amount = amount;
        Currency = currency;
        CreatedAt = now;
        UpdatedAt = now;
    }

    // For EF Core materialization.
    private OrderPayment()
        : base(Guid.Empty)
    {
    }

    public Guid OrderId { get; private set; }

    public Guid CustomerId { get; private set; }

    public decimal Amount { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public PaymentStatus Status { get; private set; }

    /// <summary>The gateway's id for the charge, needed to refund it.</summary>
    public string? GatewayReference { get; private set; }

    public string? DeclineReason { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static OrderPayment Authorized(Guid orderId, Guid customerId, decimal amount, string currency, string gatewayReference, DateTimeOffset now) =>
        new(orderId, customerId, amount, currency, now) { Status = PaymentStatus.Authorized, GatewayReference = gatewayReference };

    public static OrderPayment Declined(Guid orderId, Guid customerId, decimal amount, string currency, string reason, DateTimeOffset now) =>
        new(orderId, customerId, amount, currency, now) { Status = PaymentStatus.Declined, DeclineReason = reason };

    /// <summary>Idempotent: refunding twice succeeds without changing anything the second time.</summary>
    public Result Refund(DateTimeOffset now)
    {
        switch (Status)
        {
            case PaymentStatus.Refunded:
                return Result.Success();
            case PaymentStatus.Authorized:
                Status = PaymentStatus.Refunded;
                UpdatedAt = now;
                return Result.Success();
            default:
                return PaymentErrors.NotRefundable;
        }
    }
}

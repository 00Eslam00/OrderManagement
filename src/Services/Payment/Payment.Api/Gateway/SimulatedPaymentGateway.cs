using Microsoft.Extensions.Options;

namespace Payment.Api.Gateway;

public sealed record GatewayResult(bool Approved, string? Reference, string? DeclineReason)
{
    public static GatewayResult Approve(string reference) => new(true, reference, null);

    public static GatewayResult Decline(string reason) => new(false, null, reason);
}

/// <summary>The card processor. Only the simulator exists; a real provider would implement this behind the same port.</summary>
public interface IPaymentGateway
{
    Task<GatewayResult> AuthorizeAsync(Guid customerId, decimal amount, string currency, CancellationToken cancellationToken);

    Task RefundAsync(string reference, CancellationToken cancellationToken);
}

/// <summary>Bound from "Payment:Gateway". Lets tests and demos trigger declines deterministically.</summary>
public sealed class PaymentGatewayOptions
{
    public const string Section = "Payment:Gateway";

    public decimal DeclineAmountsAbove { get; set; } = 5000m;

    public IReadOnlyList<Guid> DeclinedCustomerIds { get; set; } = [];
}

/// <summary>Deterministic stand-in for a card processor: declines over a limit or for blocked customers.</summary>
public sealed class SimulatedPaymentGateway(IOptions<PaymentGatewayOptions> options) : IPaymentGateway
{
    public Task<GatewayResult> AuthorizeAsync(Guid customerId, decimal amount, string currency, CancellationToken cancellationToken)
    {
        var settings = options.Value;

        var result = settings.DeclinedCustomerIds.Contains(customerId) ? GatewayResult.Decline("Card declined by issuer")
            : amount > settings.DeclineAmountsAbove ? GatewayResult.Decline("Amount exceeds the card limit")
            : GatewayResult.Approve($"SIM-{Guid.NewGuid():N}"[..16].ToUpperInvariant());

        return Task.FromResult(result);
    }

    public Task RefundAsync(string reference, CancellationToken cancellationToken) => Task.CompletedTask;
}

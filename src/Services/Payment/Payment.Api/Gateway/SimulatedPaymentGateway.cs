using System.Collections.Concurrent;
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
    /// <summary>
    /// Authorizes a charge. <paramref name="orderId"/> is the idempotency key: asking again for the same order returns
    /// the first answer, so a retry after a timeout (the processor may have charged) never charges twice.
    /// </summary>
    Task<GatewayResult> AuthorizeAsync(Guid orderId, Guid customerId, decimal amount, string currency, CancellationToken cancellationToken);

    Task RefundAsync(string reference, CancellationToken cancellationToken);
}

/// <summary>The processor could not be reached or answered with a server error: worth retrying.</summary>
public sealed class PaymentGatewayUnavailableException : Exception
{
    public PaymentGatewayUnavailableException()
    {
    }

    public PaymentGatewayUnavailableException(string message)
        : base(message)
    {
    }

    public PaymentGatewayUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Bound from "Payment:Gateway". Lets tests and demos trigger declines, outages and slowness deterministically.</summary>
public sealed class PaymentGatewayOptions
{
    public const string Section = "Payment:Gateway";

    public decimal DeclineAmountsAbove { get; set; } = 5000m;

    public IReadOnlyList<Guid> DeclinedCustomerIds { get; set; } = [];

    /// <summary>Chaos: share of calls (0 to 1) that fail as if the processor were down.</summary>
    public double TransientFailureRate { get; set; }

    /// <summary>Chaos: added to every call, to exercise the attempt timeout.</summary>
    public TimeSpan Latency { get; set; } = TimeSpan.Zero;

    public PaymentGatewayResilienceOptions Resilience { get; set; } = new();
}

/// <summary>
/// Deterministic stand-in for a card processor: declines over a limit or for blocked customers, remembers answers
/// per order (idempotency key), and can be made slow or flaky for resilience demos.
/// </summary>
public sealed class SimulatedPaymentGateway(IOptions<PaymentGatewayOptions> options, TimeProvider? clock = null) : IPaymentGateway
{
    private readonly ConcurrentDictionary<Guid, GatewayResult> _answers = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<GatewayResult> AuthorizeAsync(Guid orderId, Guid customerId, decimal amount, string currency, CancellationToken cancellationToken)
    {
        await SimulateNetworkAsync(cancellationToken).ConfigureAwait(false);

        var settings = options.Value;
        return _answers.GetOrAdd(orderId, _ =>
            settings.DeclinedCustomerIds.Contains(customerId) ? GatewayResult.Decline("Card declined by issuer")
            : amount > settings.DeclineAmountsAbove ? GatewayResult.Decline("Amount exceeds the card limit")
            : GatewayResult.Approve($"SIM-{Guid.NewGuid():N}"[..16].ToUpperInvariant()));
    }

    public Task RefundAsync(string reference, CancellationToken cancellationToken) => SimulateNetworkAsync(cancellationToken);

    private async Task SimulateNetworkAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (settings.Latency > TimeSpan.Zero)
        {
            await Task.Delay(settings.Latency, _clock, cancellationToken).ConfigureAwait(false);
        }

#pragma warning disable CA5394 // Not security sensitive: chaos injection only.
        if (settings.TransientFailureRate > 0 && Random.Shared.NextDouble() < settings.TransientFailureRate)
#pragma warning restore CA5394
        {
            throw new PaymentGatewayUnavailableException("Simulated processor outage (503)");
        }
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Payment.Api.Gateway;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Payment.Tests;

/// <summary>A scripted card processor: each call takes the next behaviour from the queue (the last one repeats).</summary>
internal sealed class ScriptedGateway(params Func<CancellationToken, Task<GatewayResult>>[] script) : IPaymentGateway
{
    public int Calls { get; private set; }

    public static Func<CancellationToken, Task<GatewayResult>> Unavailable =>
        _ => throw new PaymentGatewayUnavailableException("503 from the processor");

    public static Func<CancellationToken, Task<GatewayResult>> Approved =>
        _ => Task.FromResult(GatewayResult.Approve("REF-1"));

    public static Func<CancellationToken, Task<GatewayResult>> Declined =>
        _ => Task.FromResult(GatewayResult.Decline("Card declined by issuer"));

    public static Func<CancellationToken, Task<GatewayResult>> Hangs =>
        async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        };

    public Task<GatewayResult> AuthorizeAsync(Guid orderId, Guid customerId, decimal amount, string currency, CancellationToken cancellationToken) =>
        script[Math.Min(Calls++, script.Length - 1)](cancellationToken);

    public Task RefundAsync(string reference, CancellationToken cancellationToken) =>
        script[Math.Min(Calls++, script.Length - 1)](cancellationToken);
}

public sealed class GatewayResilienceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PaymentGatewayResilienceOptions Settings(int retries = 2, int breakerThroughput = 100) => new()
    {
        RetryAttempts = retries,
        RetryDelay = TimeSpan.Zero,
        AttemptTimeout = TimeSpan.FromSeconds(5),
        BreakerMinimumThroughput = breakerThroughput,
        BreakerFailureRatio = 0.5,
        BreakDuration = TimeSpan.FromSeconds(30),
    };

    private static ResilientPaymentGateway Resilient(IPaymentGateway inner, PaymentGatewayResilienceOptions settings, TimeProvider? time = null) =>
        new(inner, PaymentGatewayResilience.Build(settings, time ?? TimeProvider.System, NullLogger.Instance));

    private static Task<GatewayResult> Authorize(ResilientPaymentGateway gateway) =>
        gateway.AuthorizeAsync(Guid.NewGuid(), Guid.NewGuid(), 10m, "USD", Ct);

    [Fact]
    public async Task A_transient_processor_failure_is_retried()
    {
        var processor = new ScriptedGateway(ScriptedGateway.Unavailable, ScriptedGateway.Approved);

        var result = await Authorize(Resilient(processor, Settings()));

        result.Approved.ShouldBeTrue();
        processor.Calls.ShouldBe(2);
    }

    [Fact]
    public async Task A_decline_is_an_answer_not_a_failure_and_is_not_retried()
    {
        var processor = new ScriptedGateway(ScriptedGateway.Declined);

        var result = await Authorize(Resilient(processor, Settings()));

        result.Approved.ShouldBeFalse();
        processor.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task When_retries_run_out_the_failure_surfaces_for_the_message_retry_tiers()
    {
        var processor = new ScriptedGateway(ScriptedGateway.Unavailable);

        await Should.ThrowAsync<PaymentGatewayUnavailableException>(() => Authorize(Resilient(processor, Settings(retries: 2))));

        processor.Calls.ShouldBe(3);
    }

    [Fact]
    public async Task A_processor_that_keeps_failing_trips_the_breaker_and_later_calls_fail_fast()
    {
        var processor = new ScriptedGateway(ScriptedGateway.Unavailable);
        var gateway = Resilient(processor, Settings(retries: 0, breakerThroughput: 4));

        for (var i = 0; i < 4; i++)
        {
            await Should.ThrowAsync<PaymentGatewayUnavailableException>(() => Authorize(gateway));
        }

        await Should.ThrowAsync<BrokenCircuitException>(() => Authorize(gateway));
        processor.Calls.ShouldBe(4); // the open breaker never called the processor
    }

    [Fact]
    public async Task The_breaker_lets_a_trial_call_through_after_the_break()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var processor = new ScriptedGateway(
            ScriptedGateway.Unavailable, ScriptedGateway.Unavailable, ScriptedGateway.Unavailable, ScriptedGateway.Unavailable, ScriptedGateway.Approved);
        var gateway = Resilient(processor, Settings(retries: 0, breakerThroughput: 4), time);
        for (var i = 0; i < 4; i++)
        {
            await Should.ThrowAsync<PaymentGatewayUnavailableException>(() => Authorize(gateway));
        }

        time.Advance(TimeSpan.FromSeconds(31));

        (await Authorize(gateway)).Approved.ShouldBeTrue();
    }

    [Fact]
    public async Task A_hung_processor_call_is_abandoned_after_the_attempt_timeout()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var processor = new ScriptedGateway(ScriptedGateway.Hangs);
        var call = Authorize(Resilient(processor, Settings(retries: 0), time));

        time.Advance(TimeSpan.FromSeconds(6));

        await Should.ThrowAsync<TimeoutRejectedException>(() => call);
    }
}

public sealed class SimulatedGatewayChaosTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Authorizing_the_same_order_twice_returns_the_first_answer_so_retries_never_charge_twice()
    {
        var gateway = new SimulatedPaymentGateway(Options.Create(new PaymentGatewayOptions()));
        var orderId = Guid.NewGuid();

        var first = await gateway.AuthorizeAsync(orderId, Guid.NewGuid(), 10m, "USD", Ct);
        var again = await gateway.AuthorizeAsync(orderId, Guid.NewGuid(), 10m, "USD", Ct);

        again.ShouldBe(first);
    }

    [Fact]
    public async Task It_can_be_told_to_fail_like_an_unavailable_processor()
    {
        var gateway = new SimulatedPaymentGateway(Options.Create(new PaymentGatewayOptions { TransientFailureRate = 1 }));

        await Should.ThrowAsync<PaymentGatewayUnavailableException>(
            () => gateway.AuthorizeAsync(Guid.NewGuid(), Guid.NewGuid(), 10m, "USD", Ct));
    }

    [Fact]
    public void Resilience_settings_bind_from_configuration()
    {
        var options = new PaymentGatewayOptions();

        options.Resilience.RetryAttempts.ShouldBe(3);
        options.Resilience.AttemptTimeout.ShouldBe(TimeSpan.FromSeconds(5));
        options.Resilience.BreakDuration.ShouldBe(TimeSpan.FromSeconds(30));
    }
}

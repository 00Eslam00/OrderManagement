using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace Payment.Api.Gateway;

/// <summary>Bound from "Payment:Gateway:Resilience".</summary>
public sealed class PaymentGatewayResilienceOptions
{
    /// <summary>Quick in-process retries for blips; longer outages fall through to the RabbitMQ retry tiers.</summary>
    public int RetryAttempts { get; set; } = 3;

    /// <summary>Base delay; grows exponentially with jitter.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Per call to the processor. A hung call is abandoned (and retried) instead of holding the message.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public double BreakerFailureRatio { get; set; } = 0.5;

    public int BreakerMinimumThroughput { get; set; } = 10;

    public TimeSpan BreakerSamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long calls fail fast once the breaker opens, before a trial call is let through.</summary>
    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Retry (exponential + jitter) → circuit breaker → per-attempt timeout around the card processor (ADR-0016).
/// Only failures to get an answer are handled; a decline is an answer. Safe to retry because authorization is
/// idempotent per order. When the breaker is open the call fails fast with <see cref="BrokenCircuitException"/>,
/// the handler throws, and the message moves through the RabbitMQ retry tiers instead of hammering the processor.
/// </summary>
public static partial class PaymentGatewayResilience
{
    public static ResiliencePipeline Build(PaymentGatewayResilienceOptions settings, TimeProvider timeProvider, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var transient = new PredicateBuilder()
            .Handle<PaymentGatewayUnavailableException>()
            .Handle<TimeoutRejectedException>()
            .Handle<HttpRequestException>();

        var builder = new ResiliencePipelineBuilder { TimeProvider = timeProvider };

        if (settings.RetryAttempts > 0)
        {
            builder.AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = transient,
                MaxRetryAttempts = settings.RetryAttempts,
                Delay = settings.RetryDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                OnRetry = args =>
                {
                    LogRetry(logger, args.Outcome.Exception, args.AttemptNumber + 1, args.RetryDelay);
                    return default;
                },
            });
        }

        return builder
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                ShouldHandle = transient,
                FailureRatio = settings.BreakerFailureRatio,
                MinimumThroughput = settings.BreakerMinimumThroughput,
                SamplingDuration = settings.BreakerSamplingDuration,
                BreakDuration = settings.BreakDuration,
                OnOpened = args =>
                {
                    LogOpened(logger, args.Outcome.Exception, args.BreakDuration);
                    return default;
                },
                OnClosed = _ =>
                {
                    LogClosed(logger);
                    return default;
                },
            })
            .AddTimeout(settings.AttemptTimeout)
            .Build();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payment processor call failed; retry {Attempt} in {Delay}")]
    private static partial void LogRetry(ILogger logger, Exception? exception, int attempt, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Error, Message = "Payment processor circuit opened for {BreakDuration}; calls fail fast")]
    private static partial void LogOpened(ILogger logger, Exception? exception, TimeSpan breakDuration);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payment processor circuit closed; calls flow again")]
    private static partial void LogClosed(ILogger logger);
}

/// <summary>Runs every processor call through the resilience pipeline. One instance (and so one breaker) per process.</summary>
public sealed class ResilientPaymentGateway(IPaymentGateway inner, ResiliencePipeline pipeline) : IPaymentGateway
{
    public Task<GatewayResult> AuthorizeAsync(Guid orderId, Guid customerId, decimal amount, string currency, CancellationToken cancellationToken) =>
        pipeline.ExecuteAsync(
            static async (state, ct) => await state.inner.AuthorizeAsync(state.orderId, state.customerId, state.amount, state.currency, ct).ConfigureAwait(false),
            (inner, orderId, customerId, amount, currency),
            cancellationToken).AsTask();

    public Task RefundAsync(string reference, CancellationToken cancellationToken) =>
        pipeline.ExecuteAsync(
            static async (state, ct) => await state.inner.RefundAsync(state.reference, ct).ConfigureAwait(false),
            (inner, reference),
            cancellationToken).AsTask();
}

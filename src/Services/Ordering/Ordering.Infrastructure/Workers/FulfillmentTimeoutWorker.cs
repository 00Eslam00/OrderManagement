using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ordering.Application.Fulfillment;

namespace Ordering.Infrastructure.Workers;

/// <summary>Bound from "Ordering:FulfillmentTimeouts".</summary>
public sealed class FulfillmentTimeoutWorkerOptions
{
    public const string Section = "Ordering:FulfillmentTimeouts";

    public bool Enabled { get; set; } = true;

    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(15);
}

/// <summary>Schedules <see cref="TimeOutStalledFulfillments"/>, so an order never waits forever on a silent service.</summary>
internal sealed partial class FulfillmentTimeoutWorker(
    IServiceScopeFactory scopes,
    IOptions<FulfillmentTimeoutWorkerOptions> options,
    ILogger<FulfillmentTimeoutWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Value.Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                    .Send(new TimeOutStalledFulfillments(), stoppingToken).ConfigureAwait(false);
                if (result.IsSuccess && result.Value > 0)
                {
                    LogTimedOut(logger, result.Value);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Timed out {Count} stalled order fulfillments")]
    private static partial void LogTimedOut(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Fulfillment timeout run failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

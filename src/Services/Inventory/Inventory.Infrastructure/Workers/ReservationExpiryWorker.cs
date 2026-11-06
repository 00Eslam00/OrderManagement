using Inventory.Application.Stock;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Inventory.Infrastructure.Workers;

/// <summary>Bound from "Inventory:ExpiryWorker".</summary>
public sealed class ReservationExpiryWorkerOptions
{
    public const string Section = "Inventory:ExpiryWorker";

    public bool Enabled { get; set; } = true;

    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    public int BatchSize { get; set; } = 100;
}

/// <summary>
/// Periodically releases reservations whose time-to-live has passed, so stock held for abandoned orders goes
/// back on sale. The work itself is the <see cref="ExpireReservations"/> command; this class only schedules it.
/// Safe to run on several instances: conflicting expiries are retried or become no-ops.
/// </summary>
internal sealed partial class ReservationExpiryWorker(
    IServiceScopeFactory scopes,
    IOptions<ReservationExpiryWorkerOptions> options,
    ILogger<ReservationExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(settings.Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                int expired;
                do
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                        .Send(new ExpireReservations(settings.BatchSize), stoppingToken)
                        .ConfigureAwait(false);
                    expired = result.IsSuccess ? result.Value : 0;
                    if (expired > 0)
                    {
                        LogExpired(logger, expired);
                    }
                }
                while (expired >= settings.BatchSize);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep the worker alive; the next tick tries again.
                LogFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Expired {Count} stock reservations")]
    private static partial void LogExpired(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Reservation expiry run failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

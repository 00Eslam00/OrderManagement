using System.Globalization;
using System.Text;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace BuildingBlocks.Messaging;

/// <summary>
/// Delivers committed RabbitMQ-bound outbox messages (no Kafka topic) with publisher confirms, then marks them processed.
/// At-least-once: a crash between confirm and marking re-sends the message, which the receiving inbox ignores.
/// Commands are published as mandatory, so a command whose queue doesn't exist yet stays in the outbox and is retried.
/// </summary>
public sealed partial class OutboxRelay<TContext>(
    IServiceScopeFactory scopes,
    RabbitMqConnection connection,
    IOptions<RabbitMqOptions> options,
    TimeProvider clock,
    ILogger<OutboxRelay<TContext>> logger) : BackgroundService
    where TContext : ServiceDbContext
{
    private const int MaxErrorLength = 2000;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        var amqp = await connection.GetAsync(stoppingToken).ConfigureAwait(false);
        await using var channel = await amqp.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            stoppingToken).ConfigureAwait(false);
        await RabbitMqTopology.DeclareExchangesAsync(channel, stoppingToken).ConfigureAwait(false);

        using var timer = new PeriodicTimer(settings.OutboxPollingInterval);
        do
        {
            try
            {
                await RelayBatchAsync(channel, settings.OutboxBatchSize, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRelayFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task RelayBatchAsync(IChannel channel, int batchSize, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();

        var pending = await db.Set<OutboxMessage>()
            .Where(m => m.ProcessedAt == null && m.Topic == null)
            .OrderBy(m => m.OccurredAt)
            .Take(batchSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (pending.Count == 0)
        {
            return;
        }

        foreach (var message in pending)
        {
            using var activity = MessagingTelemetry.StartSend(
                RabbitMqTelemetry.System, RabbitMqTopology.ExchangeFor(message.Kind), message.Type, message.Id, message.TraceParent);
            try
            {
                await PublishAsync(channel, message, MessagingTelemetry.TraceParentToSend(activity, message.TraceParent), cancellationToken)
                    .ConfigureAwait(false);
                message.ProcessedAt = clock.GetUtcNow();
                MessagingTelemetry.RecordPublished(RabbitMqTelemetry.System, message.Type, succeeded: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MessagingTelemetry.Failed(activity, ex);
                MessagingTelemetry.RecordPublished(RabbitMqTelemetry.System, message.Type, succeeded: false);
                message.Attempts++;
                message.LastError = ex.Message.Length > MaxErrorLength ? ex.Message[..MaxErrorLength] : ex.Message;
                LogPublishFailed(logger, ex, message.Type, message.Id, message.Attempts);
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task PublishAsync(IChannel channel, OutboxMessage message, string? traceParent, CancellationToken cancellationToken)
    {
        var properties = new BasicProperties
        {
            MessageId = message.Id.ToString(),
            Type = message.Type,
            CorrelationId = message.CorrelationId?.ToString(),
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            Timestamp = new AmqpTimestamp(message.OccurredAt.ToUnixTimeSeconds()),
            Headers = new Dictionary<string, object?>
            {
                [MessageHeaders.CausationId] = message.CausationId?.ToString(),
                [MessageHeaders.TraceParent] = traceParent,
                [MessageHeaders.OccurredAt] = message.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
            },
        };

        // Awaits the broker's confirm; throws if the broker nacks, or returns an unroutable mandatory command.
        await channel.BasicPublishAsync(
            RabbitMqTopology.ExchangeFor(message.Kind),
            message.Type,
            mandatory: message.Kind == Contracts.MessageKind.Command,
            properties,
            Encoding.UTF8.GetBytes(message.Payload),
            cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing outbox message {Type} {MessageId} failed (attempt {Attempts})")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception, string type, Guid messageId, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox relay run failed")]
    private static partial void LogRelayFailed(ILogger logger, Exception exception);
}

using System.Text;
using System.Text.Json;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Streaming;

/// <summary>
/// Appends committed stream events (outbox rows with a topic) to Kafka, keyed by their partition key, waiting for
/// acks=all before marking them processed. Stops a batch at the first failure so events for a key are never
/// reordered. At-least-once; consumers de-duplicate through their inbox.
/// </summary>
public sealed partial class KafkaOutboxRelay<TContext>(
    IServiceScopeFactory scopes,
    KafkaProducer producer,
    KafkaTopicProvisioner topics,
    IOptions<KafkaOptions> options,
    TimeProvider clock,
    ILogger<KafkaOutboxRelay<TContext>> logger) : BackgroundService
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

        using var timer = new PeriodicTimer(settings.OutboxPollingInterval);
        do
        {
            try
            {
                await RelayBatchAsync(settings.OutboxBatchSize, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRelayFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task RelayBatchAsync(int batchSize, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();

        var pending = await db.Set<OutboxMessage>()
            .Where(m => m.ProcessedAt == null && m.Topic != null)
            .OrderBy(m => m.OccurredAt)
            .Take(batchSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (pending.Count == 0)
        {
            return;
        }

        await topics.EnsureAsync(pending.Select(m => m.Topic!)).ConfigureAwait(false);

        foreach (var message in pending)
        {
            using var activity = MessagingTelemetry.StartSend(KafkaTelemetry.System, message.Topic!, message.Type, message.Id, message.TraceParent);
            try
            {
                var record = ToRecord(message, MessagingTelemetry.TraceParentToSend(activity, message.TraceParent));
                await producer.Producer.ProduceAsync(message.Topic!, record, cancellationToken).ConfigureAwait(false);
                message.ProcessedAt = clock.GetUtcNow();
                MessagingTelemetry.RecordPublished(KafkaTelemetry.System, message.Type, succeeded: true);
            }
            catch (Exception ex) when (ex is ProduceException<string, byte[]> or KafkaException or JsonException)
            {
                MessagingTelemetry.Failed(activity, ex);
                MessagingTelemetry.RecordPublished(KafkaTelemetry.System, message.Type, succeeded: false);
                message.Attempts++;
                message.LastError = ex.Message.Length > MaxErrorLength ? ex.Message[..MaxErrorLength] : ex.Message;
                LogProduceFailed(logger, ex, message.Type, message.Id, message.Attempts);
                break; // keep per-key order: later events wait for this one
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static Message<string, byte[]> ToRecord(OutboxMessage message, string? traceParent)
    {
        var headers = new Headers { { "type", Encoding.UTF8.GetBytes(message.Type) } };
        if (traceParent is not null)
        {
            // Also as a header, so tools that read Kafka headers (not our envelope) can join the trace.
            headers.Add(KafkaTelemetry.TraceParentHeader, Encoding.UTF8.GetBytes(traceParent));
        }

        return new Message<string, byte[]>
        {
            Key = message.PartitionKey!,
            Value = StreamEnvelope.Create(
                message.Id, message.Type, message.OccurredAt, message.CorrelationId, message.CausationId, traceParent, message.Payload).ToBytes(),
            Headers = headers,
        };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Producing outbox event {Type} {MessageId} failed (attempt {Attempts})")]
    private static partial void LogProduceFailed(ILogger logger, Exception exception, string type, Guid messageId, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Kafka outbox relay run failed")]
    private static partial void LogRelayFailed(ILogger logger, Exception exception);
}

/// <summary>Direct, non-transactional appends for telemetry (see <see cref="IStreamPublisher"/>).</summary>
public sealed class KafkaStreamPublisher(
    KafkaProducer producer,
    KafkaTopicProvisioner topics,
    MessageTypeRegistry registry,
    TimeProvider clock) : IStreamPublisher
{
    public async Task PublishAsync<TEvent>(TEvent message, string partitionKey, CancellationToken cancellationToken = default)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(message);

        var descriptor = registry.Describe(message.GetType());
        var topic = descriptor.Topic ?? throw new InvalidOperationException($"{descriptor.Name} has no topic.");
        await topics.EnsureAsync([topic]).ConfigureAwait(false);

        var envelope = StreamEnvelope.Create(
            Guid.CreateVersion7(),
            descriptor.Name,
            clock.GetUtcNow(),
            correlationId: null,
            causationId: null,
            System.Diagnostics.Activity.Current?.Id,
            JsonSerializer.Serialize(message, message.GetType(), MessageSerializer.Options));

        await producer.Producer.ProduceAsync(
            topic,
            new Message<string, byte[]>
            {
                Key = partitionKey,
                Value = envelope.ToBytes(),
                Headers = new Headers { { "type", Encoding.UTF8.GetBytes(descriptor.Name) } },
            },
            cancellationToken).ConfigureAwait(false);
    }
}

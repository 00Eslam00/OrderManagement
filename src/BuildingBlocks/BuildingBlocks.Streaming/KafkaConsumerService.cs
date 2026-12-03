using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Streaming;

/// <summary>The stream events this service handles; the consumer subscribes to their topics.</summary>
public sealed record HandledStreamTypes(IReadOnlyCollection<MessageDescriptor> Messages);

/// <summary>Completes once the consumer has its partitions (or immediately if the service consumes nothing).</summary>
public sealed class KafkaReadiness
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Ready => _ready.Task;

    internal void MarkReady() => _ready.TrySetResult();
}

/// <summary>
/// Consumes the topics of the stream events this service handles, as consumer group <c>{service}</c>.
/// <list type="bullet">
/// <item>Offsets are committed manually, only after an event's effects commit (via the inbox): a crash or a failing
/// handler means the event is read again, never skipped.</item>
/// <item>A failing event is retried in place with backoff (holding its partition, which preserves per-key order),
/// then written to <c>{topic}.dlt</c> so one bad event can't stall the stream.</item>
/// <item>Topics are shared streams: event types this service doesn't handle are skipped and committed.</item>
/// </list>
/// </summary>
public sealed partial class KafkaConsumerService<TContext>(
    InboxProcessor<TContext> inbox,
    KafkaConnection connection,
    KafkaProducer producer,
    KafkaTopicProvisioner topics,
    MessageTypeRegistry registry,
    HandledStreamTypes handled,
    KafkaReadiness readiness,
    IOptions<KafkaOptions> options,
    ILogger<KafkaConsumerService<TContext>> logger) : BackgroundService
    where TContext : ServiceDbContext
{
    private const int MaxHeaderLength = 1000;

    // Cancelled only when the host's shutdown timeout runs out, so a stop lets the event in hand finish and commit.
    private readonly CancellationTokenSource _abort = new();

    private KafkaOptions Settings => options.Value;

    /// <summary>
    /// Graceful shutdown: stop consuming (and stop in-place retries), but let the event being handled finish and
    /// commit its offset. Only when the host's shutdown timeout runs out is it interrupted, leaving it uncommitted for
    /// the partition's next owner.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        using (cancellationToken.Register(_abort.Cancel))
        {
            await base.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override void Dispose()
    {
        _abort.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Settings.Enabled || handled.Messages.Count == 0)
        {
            readiness.MarkReady();
            return;
        }

        var subscriptions = handled.Messages.Select(m => m.Topic!).Distinct().ToList();
        await topics.EnsureAsync(subscriptions).ConfigureAwait(false);

        // Consume() blocks, so the loop gets its own thread.
        await Task.Factory.StartNew(
            () => ConsumeLoopAsync(subscriptions, stoppingToken),
            stoppingToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap().ConfigureAwait(false);
    }

    private async Task ConsumeLoopAsync(IReadOnlyList<string> subscriptions, CancellationToken stoppingToken)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = connection.BootstrapServers,
            GroupId = Settings.ServiceName,
            ClientId = $"{Settings.ServiceName}-{Environment.MachineName}",
            EnableAutoCommit = false,
            AutoOffsetReset = AutoOffsetReset.Earliest, // a new group (e.g. a rebuilt projection) replays history
        })
            .SetPartitionsAssignedHandler((_, partitions) =>
            {
                LogAssigned(logger, string.Join(", ", partitions));
                readiness.MarkReady();
            })
            .SetPartitionsRevokedHandler((_, partitions) => LogRevoked(logger, string.Join(", ", partitions)))
            .SetErrorHandler((_, error) => LogKafkaError(logger, error.Reason))
            .Build();

        consumer.Subscribe(subscriptions);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var record = consumer.Consume(stoppingToken);
                if (record?.Message is null)
                {
                    continue;
                }

                await HandleAsync(record, stoppingToken).ConfigureAwait(false);

                // Only now is the event's effect durable (or dead-lettered): move the group past it.
                consumer.Commit(record);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down; the uncommitted event (if any) is re-read by whoever owns the partition next.
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task HandleAsync(ConsumeResult<string, byte[]> record, CancellationToken cancellationToken)
    {
        StreamEnvelope envelope;
        object? message;
        Type messageType;
        try
        {
            envelope = StreamEnvelope.Parse(record.Message.Value);
            if (!registry.TryResolve(envelope.Type, out messageType) || !handled.Messages.Any(m => m.Type == messageType))
            {
                return; // another service's event on a shared topic
            }

            message = envelope.Payload.Deserialize(messageType, MessageSerializer.Options);
        }
        catch (JsonException ex)
        {
            await DeadLetterAsync(record, "Unreadable event", ex).ConfigureAwait(false);
            Record(TypeHeader(record), ProcessingOutcome.DeadLettered, Stopwatch.GetTimestamp());
            return;
        }

        if (message is null)
        {
            await DeadLetterAsync(record, "Empty payload", exception: null).ConfigureAwait(false);
            Record(envelope.Type, ProcessingOutcome.DeadLettered, Stopwatch.GetTimestamp());
            return;
        }

        var context = new MessageContext(envelope.MessageId, envelope.CorrelationId, envelope.CausationId);
        for (var attempt = 1; ; attempt++)
        {
            // One consumer span per attempt, so a retried event shows each failure in its trace.
            using var activity = MessagingTelemetry.StartProcess(KafkaTelemetry.System, record.Topic, envelope.Type, envelope.MessageId, envelope.TraceParent);
            activity?.SetTag("messaging.kafka.offset", record.Offset.Value).SetTag("messaging.destination.partition.id", record.Partition.Value.ToString(CultureInfo.InvariantCulture));
            var started = Stopwatch.GetTimestamp();
            try
            {
                var handledNow = await inbox.ProcessAsync(messageType, envelope.Type, message, context, _abort.Token).ConfigureAwait(false);
                Record(envelope.Type, handledNow ? ProcessingOutcome.Succeeded : ProcessingOutcome.Duplicate, started);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MessagingTelemetry.Failed(activity, ex);
                if (attempt > Settings.RetryAttempts)
                {
                    await DeadLetterAsync(record, "Retries exhausted", ex).ConfigureAwait(false);
                    Record(envelope.Type, ProcessingOutcome.DeadLettered, started);
                    return;
                }

                Record(envelope.Type, ProcessingOutcome.Retried, started);
                LogRetrying(logger, ex, envelope.Type, record.TopicPartitionOffset.ToString(), attempt);
                await Task.Delay(Settings.RetryBackoff * attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void Record(string type, ProcessingOutcome outcome, long started) =>
        MessagingTelemetry.RecordProcessed(KafkaTelemetry.System, type, outcome, Stopwatch.GetElapsedTime(started));

    private static string TypeHeader(ConsumeResult<string, byte[]> record) =>
        record.Message.Headers?.TryGetLastBytes("type", out var bytes) == true ? Encoding.UTF8.GetString(bytes) : "unknown";

    private async Task DeadLetterAsync(ConsumeResult<string, byte[]> record, string reason, Exception? exception)
    {
        var deadLetterTopic = $"{record.Topic}.dlt";
        LogDeadLettered(logger, exception, record.TopicPartitionOffset.ToString(), reason);
        await topics.EnsureAsync([deadLetterTopic]).ConfigureAwait(false);

        var headers = new Headers();
        foreach (var header in record.Message.Headers ?? [])
        {
            headers.Add(header.Key, header.GetValueBytes());
        }

        headers.Add("x-dead-letter-reason", Encoding.UTF8.GetBytes(reason));
        headers.Add("x-consumer-group", Encoding.UTF8.GetBytes(Settings.ServiceName));
        headers.Add("x-original-offset", Encoding.UTF8.GetBytes(record.TopicPartitionOffset.ToString()));
        headers.Add("x-dead-lettered-at", Encoding.UTF8.GetBytes(DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)));
        if (exception is not null)
        {
            var text = $"{exception.GetType().Name}: {exception.Message}";
            headers.Add("x-exception", Encoding.UTF8.GetBytes(text.Length > MaxHeaderLength ? text[..MaxHeaderLength] : text));
        }

        await producer.Producer.ProduceAsync(
            deadLetterTopic,
            new Message<string, byte[]> { Key = record.Message.Key, Value = record.Message.Value, Headers = headers }).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Kafka partitions assigned: {Partitions}")]
    private static partial void LogAssigned(ILogger logger, string partitions);

    [LoggerMessage(Level = LogLevel.Information, Message = "Kafka partitions revoked: {Partitions}")]
    private static partial void LogRevoked(ILogger logger, string partitions);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kafka error: {Reason}")]
    private static partial void LogKafkaError(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Handling {Type} at {Offset} failed; retry {Attempt}")]
    private static partial void LogRetrying(ILogger logger, Exception exception, string type, string offset, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dead-lettering event at {Offset}: {Reason}")]
    private static partial void LogDeadLettered(ILogger logger, Exception? exception, string offset, string reason);
}

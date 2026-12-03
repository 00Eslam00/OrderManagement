using System.Diagnostics;
using System.Text.Json;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace BuildingBlocks.Messaging;

/// <summary>The message types this service has handlers for; its queue is bound to exactly these.</summary>
public sealed record HandledMessageTypes(IReadOnlyCollection<Type> Types);

/// <summary>Completes once the service queue is declared and being consumed (used by tests and health checks).</summary>
public sealed class RabbitMqReadiness
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Ready => _ready.Task;

    internal void MarkReady() => _ready.TrySetResult();
}

/// <summary>
/// Consumes the service queue. Each delivery goes through <see cref="InboxProcessor{TContext}"/>, so a message's
/// effects, replies and inbox record commit together and happen exactly once even though delivery is at-least-once. Failures move through the retry tiers, then to the dead-letter queue; messages that
/// can't be understood (unknown type, bad JSON) go straight to the dead-letter queue.
/// </summary>
public sealed partial class RabbitMqConsumer<TContext>(
    InboxProcessor<TContext> inbox,
    RabbitMqConnection connection,
    MessageTypeRegistry registry,
    HandledMessageTypes handled,
    RabbitMqReadiness readiness,
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqConsumer<TContext>> logger) : BackgroundService
    where TContext : ServiceDbContext
{
    private const int MaxHeaderLength = 1000;

    private static readonly TimeSpan AbortGrace = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _publishGate = new(1, 1);

    // Cancelled only when the host's shutdown timeout runs out: in-flight handlers are not interrupted by a stop.
    private readonly CancellationTokenSource _abort = new();
    private IChannel _consumeChannel = null!;
    private IChannel _publishChannel = null!;
    private string? _consumerTag;
    private int _inFlight;
    private volatile bool _stopping;

    private RabbitMqOptions Settings => options.Value;

    public override void Dispose()
    {
        _publishGate.Dispose();
        _abort.Dispose();
        base.Dispose();
    }

    /// <summary>
    /// Graceful shutdown: cancel the subscription (no new deliveries), let in-flight messages finish and ack, and only
    /// when the host's shutdown timeout expires interrupt what's left, which is nacked back to the queue.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;
        using (cancellationToken.Register(_abort.Cancel))
        {
            if (_consumerTag is not null && _consumeChannel is { IsOpen: true })
            {
                try
                {
                    await _consumeChannel.BasicCancelAsync(_consumerTag, noWait: false, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is AlreadyClosedException or OperationInterruptedException)
                {
                    // The connection is going away anyway; unacked deliveries return to the queue.
                }
            }

            await WaitForInFlightAsync(cancellationToken).ConfigureAwait(false);
        }

        if (Volatile.Read(ref _inFlight) > 0)
        {
            // Interrupted handlers nack their message; give them a moment to do so before the channels close.
            using var grace = new CancellationTokenSource(AbortGrace);
            await WaitForInFlightAsync(grace.Token).ConfigureAwait(false);
        }

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task WaitForInFlightAsync(CancellationToken cancellationToken)
    {
        while (Volatile.Read(ref _inFlight) > 0 && !cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(25, CancellationToken.None).ConfigureAwait(false);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Settings.Enabled)
        {
            return;
        }

        var amqp = await connection.GetAsync(stoppingToken).ConfigureAwait(false);
        await using var consumeChannel = await amqp.CreateChannelAsync(cancellationToken: stoppingToken).ConfigureAwait(false);
        await using var publishChannel = await amqp.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            stoppingToken).ConfigureAwait(false);
        _consumeChannel = consumeChannel;
        _publishChannel = publishChannel;

        await RabbitMqTopology.DeclareServiceQueuesAsync(
            consumeChannel,
            Settings.ServiceName,
            Settings.RetryDelays,
            handled.Types.Select(registry.Describe),
            stoppingToken).ConfigureAwait(false);
        await consumeChannel.BasicQosAsync(0, Settings.PrefetchCount, global: false, stoppingToken).ConfigureAwait(false);

        var consumer = new AsyncEventingBasicConsumer(consumeChannel);
        consumer.ReceivedAsync += (_, delivery) => OnReceivedAsync(delivery);
        _consumerTag = await consumeChannel.BasicConsumeAsync(Settings.ServiceName, autoAck: false, consumer, stoppingToken).ConfigureAwait(false);
        readiness.MarkReady();

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private async Task OnReceivedAsync(BasicDeliverEventArgs delivery)
    {
        if (_stopping)
        {
            // Prefetched before the subscription was cancelled: leave it for another instance.
            await _consumeChannel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        Interlocked.Increment(ref _inFlight);
        try
        {
            await ProcessDeliveryAsync(delivery, _abort.Token).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    private async Task ProcessDeliveryAsync(BasicDeliverEventArgs delivery, CancellationToken abortToken)
    {
        var properties = delivery.BasicProperties;
        var typeName = properties.Type ?? string.Empty;
        var messageId = Guid.TryParse(properties.MessageId, out var id) ? id : Guid.CreateVersion7();
        using var activity = MessagingTelemetry.StartProcess(
            RabbitMqTelemetry.System, Settings.ServiceName, typeName, messageId, MessageHeaders.GetString(properties.Headers, MessageHeaders.TraceParent));
        var started = Stopwatch.GetTimestamp();

        ProcessingOutcome outcome;
        try
        {
            outcome = await HandleAsync(delivery, typeName, messageId, abortToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (abortToken.IsCancellationRequested)
        {
            // The shutdown timeout ran out mid-message: hand it back to the broker for another consumer.
            await _consumeChannel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            MessagingTelemetry.Failed(activity, ex);
            outcome = await RetryOrDeadLetterAsync(delivery, ex).ConfigureAwait(false);
        }

        MessagingTelemetry.RecordProcessed(RabbitMqTelemetry.System, typeName, outcome, Stopwatch.GetElapsedTime(started));
        await _consumeChannel.BasicAckAsync(delivery.DeliveryTag, multiple: false, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<ProcessingOutcome> HandleAsync(BasicDeliverEventArgs delivery, string typeName, Guid messageId, CancellationToken cancellationToken)
    {
        var properties = delivery.BasicProperties;
        if (!registry.TryResolve(typeName, out var messageType) || !handled.Types.Contains(messageType))
        {
            return await DeadLetterAsync(delivery, $"Unknown message type '{typeName}'", exception: null).ConfigureAwait(false);
        }

        object? message;
        try
        {
            message = JsonSerializer.Deserialize(delivery.Body.Span, messageType, MessageSerializer.Options);
        }
        catch (JsonException ex)
        {
            return await DeadLetterAsync(delivery, "Payload could not be deserialized", ex).ConfigureAwait(false);
        }

        if (message is null)
        {
            return await DeadLetterAsync(delivery, "Payload could not be deserialized", exception: null).ConfigureAwait(false);
        }

        var context = new MessageContext(
            messageId,
            Guid.TryParse(properties.CorrelationId, out var correlationId) ? correlationId : null,
            Guid.TryParse(MessageHeaders.GetString(properties.Headers, MessageHeaders.CausationId), out var causationId) ? causationId : null);

        return await inbox.ProcessAsync(messageType, typeName, message, context, cancellationToken).ConfigureAwait(false)
            ? ProcessingOutcome.Succeeded
            : ProcessingOutcome.Duplicate;
    }

    private async Task<ProcessingOutcome> RetryOrDeadLetterAsync(BasicDeliverEventArgs delivery, Exception exception)
    {
        var attempt = MessageHeaders.GetInt(delivery.BasicProperties.Headers, MessageHeaders.RetryCount);
        if (attempt >= Settings.RetryDelays.Length)
        {
            return await DeadLetterAsync(delivery, "Retries exhausted", exception).ConfigureAwait(false);
        }

        LogRetrying(logger, exception, delivery.BasicProperties.Type, attempt + 1);
        await RepublishAsync(
            delivery,
            RabbitMqTopology.RetryQueue(Settings.ServiceName, attempt + 1),
            headers =>
            {
                headers[MessageHeaders.RetryCount] = attempt + 1;
                headers[MessageHeaders.Exception] = Describe(exception);
            }).ConfigureAwait(false);
        return ProcessingOutcome.Retried;
    }

    private async Task<ProcessingOutcome> DeadLetterAsync(BasicDeliverEventArgs delivery, string reason, Exception? exception)
    {
        LogDeadLettered(logger, exception, delivery.BasicProperties.Type, reason);
        Activity.Current?.SetStatus(ActivityStatusCode.Error, reason);
        await RepublishAsync(
            delivery,
            RabbitMqTopology.DeadLetterQueue(Settings.ServiceName),
            headers =>
            {
                headers[MessageHeaders.DeadLetterReason] = reason;
                if (exception is not null)
                {
                    headers[MessageHeaders.Exception] = Describe(exception);
                }
            }).ConfigureAwait(false);
        return ProcessingOutcome.DeadLettered;
    }

    private async Task RepublishAsync(BasicDeliverEventArgs delivery, string queue, Action<IDictionary<string, object?>> editHeaders)
    {
        var properties = new BasicProperties(delivery.BasicProperties)
        {
            Headers = new Dictionary<string, object?>(delivery.BasicProperties.Headers ?? new Dictionary<string, object?>()),
        };
        editHeaders(properties.Headers);

        await _publishGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Default exchange routes straight to the named queue; waits for the broker's confirm before we ack.
            await _publishChannel.BasicPublishAsync(string.Empty, queue, mandatory: true, properties, delivery.Body).ConfigureAwait(false);
        }
        finally
        {
            _publishGate.Release();
        }
    }

    private static string Describe(Exception exception)
    {
        var text = $"{exception.GetType().Name}: {exception.Message}";
        return text.Length > MaxHeaderLength ? text[..MaxHeaderLength] : text;
    }


    [LoggerMessage(Level = LogLevel.Warning, Message = "Handling {Type} failed; scheduling retry {Attempt}")]
    private static partial void LogRetrying(ILogger logger, Exception exception, string? type, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dead-lettering {Type}: {Reason}")]
    private static partial void LogDeadLettered(ILogger logger, Exception? exception, string? type, string reason);
}

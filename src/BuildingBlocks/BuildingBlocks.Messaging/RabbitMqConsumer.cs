using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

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
/// Consumes the service queue. Each delivery runs in one database transaction: inbox check, handler, the handler's
/// outbox replies, and the inbox record commit together, so a message's effects happen exactly once even though
/// delivery is at-least-once. Failures move through the retry tiers, then to the dead-letter queue; messages that
/// can't be understood (unknown type, bad JSON) go straight to the dead-letter queue.
/// </summary>
public sealed partial class RabbitMqConsumer<TContext>(
    IServiceScopeFactory scopes,
    RabbitMqConnection connection,
    MessageTypeRegistry registry,
    HandledMessageTypes handled,
    RabbitMqReadiness readiness,
    IOptions<RabbitMqOptions> options,
    TimeProvider clock,
    ILogger<RabbitMqConsumer<TContext>> logger) : BackgroundService
    where TContext : ServiceDbContext
{
    private const int MaxHeaderLength = 1000;

    private readonly SemaphoreSlim _publishGate = new(1, 1);
    private IChannel _consumeChannel = null!;
    private IChannel _publishChannel = null!;

    private RabbitMqOptions Settings => options.Value;

    public override void Dispose()
    {
        _publishGate.Dispose();
        base.Dispose();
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
        consumer.ReceivedAsync += (_, delivery) => OnReceivedAsync(delivery, stoppingToken);
        await consumeChannel.BasicConsumeAsync(Settings.ServiceName, autoAck: false, consumer, stoppingToken).ConfigureAwait(false);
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

    private async Task OnReceivedAsync(BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        var properties = delivery.BasicProperties;
        var typeName = properties.Type ?? string.Empty;

        try
        {
            if (!registry.TryResolve(typeName, out var messageType) || !handled.Types.Contains(messageType))
            {
                await DeadLetterAsync(delivery, $"Unknown message type '{typeName}'", exception: null).ConfigureAwait(false);
                return;
            }

            object? message;
            try
            {
                message = JsonSerializer.Deserialize(delivery.Body.Span, messageType, MessageSerializer.Options);
            }
            catch (JsonException ex)
            {
                await DeadLetterAsync(delivery, "Payload could not be deserialized", ex).ConfigureAwait(false);
                return;
            }

            if (message is null)
            {
                await DeadLetterAsync(delivery, "Payload could not be deserialized", exception: null).ConfigureAwait(false);
                return;
            }

            var context = new MessageContext(
                Guid.TryParse(properties.MessageId, out var messageId) ? messageId : Guid.CreateVersion7(),
                Guid.TryParse(properties.CorrelationId, out var correlationId) ? correlationId : null,
                Guid.TryParse(MessageHeaders.GetString(properties.Headers, MessageHeaders.CausationId), out var causationId) ? causationId : null);

            await HandleInTransactionAsync(messageType, typeName, message, context, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down mid-message: hand it back to the broker for another consumer.
            await _consumeChannel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            await RetryOrDeadLetterAsync(delivery, ex).ConfigureAwait(false);
        }

        await _consumeChannel.BasicAckAsync(delivery.DeliveryTag, multiple: false, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task HandleInTransactionAsync(Type messageType, string typeName, object message, MessageContext context, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<IMessageContextAccessor>().Current = context;
        var db = services.GetRequiredService<TContext>();

        // The retrying execution strategy re-runs the whole transaction on transient SQL errors.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

                if (await db.Set<InboxMessage>().AsNoTracking().AnyAsync(m => m.MessageId == context.MessageId, ct).ConfigureAwait(false))
                {
                    LogDuplicate(logger, typeName, context.MessageId);
                    return;
                }

                await HandlerInvoker.InvokeAsync(services, messageType, message, context, ct).ConfigureAwait(false);

                db.Set<InboxMessage>().Add(new InboxMessage { MessageId = context.MessageId, Type = typeName, ProcessedAt = clock.GetUtcNow() });
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task RetryOrDeadLetterAsync(BasicDeliverEventArgs delivery, Exception exception)
    {
        var attempt = MessageHeaders.GetInt(delivery.BasicProperties.Headers, MessageHeaders.RetryCount);
        if (attempt >= Settings.RetryDelays.Length)
        {
            await DeadLetterAsync(delivery, "Retries exhausted", exception).ConfigureAwait(false);
            return;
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
    }

    private async Task DeadLetterAsync(BasicDeliverEventArgs delivery, string reason, Exception? exception)
    {
        LogDeadLettered(logger, exception, delivery.BasicProperties.Type, reason);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipping duplicate {Type} {MessageId}")]
    private static partial void LogDuplicate(ILogger logger, string type, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Handling {Type} failed; scheduling retry {Attempt}")]
    private static partial void LogRetrying(ILogger logger, Exception exception, string? type, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dead-lettering {Type}: {Reason}")]
    private static partial void LogDeadLettered(ILogger logger, Exception? exception, string? type, string reason);
}

/// <summary>Calls the <see cref="IIntegrationMessageHandler{TMessage}"/> for a runtime message type.</summary>
internal static class HandlerInvoker
{
    private static readonly ConcurrentDictionary<Type, Func<IServiceProvider, object, MessageContext, CancellationToken, Task>> Invokers = new();

    public static Task InvokeAsync(IServiceProvider services, Type messageType, object message, MessageContext context, CancellationToken cancellationToken) =>
        Invokers.GetOrAdd(messageType, Build)(services, message, context, cancellationToken);

    private static Func<IServiceProvider, object, MessageContext, CancellationToken, Task> Build(Type messageType) =>
        typeof(HandlerInvoker)
            .GetMethod(nameof(Invoke), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(messageType)
            .CreateDelegate<Func<IServiceProvider, object, MessageContext, CancellationToken, Task>>();

    private static Task Invoke<TMessage>(IServiceProvider services, object message, MessageContext context, CancellationToken cancellationToken)
        where TMessage : class =>
        services.GetRequiredService<IIntegrationMessageHandler<TMessage>>().Handle((TMessage)message, context, cancellationToken);
}

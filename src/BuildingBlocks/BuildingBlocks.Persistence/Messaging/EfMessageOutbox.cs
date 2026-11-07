using System.Diagnostics;
using System.Text.Json;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Contracts;

namespace BuildingBlocks.Persistence.Messaging;

/// <summary>
/// Adds outgoing messages to the service's DbContext, so they commit (or roll back) with the business change.
/// Inside a message handler, replies inherit the incoming correlation id and record it as their cause.
/// Rows with a <see cref="OutboxMessage.Topic"/> are relayed to Kafka; the rest to RabbitMQ.
/// </summary>
public sealed class EfMessageOutbox(
    ServiceDbContext db,
    MessageTypeRegistry registry,
    IMessageContextAccessor context,
    TimeProvider clock) : IMessageOutbox
{
    public void Publish<TEvent>(TEvent message, Guid? correlationId = null)
        where TEvent : class => Enqueue(Broker(message, MessageKind.Event), message, correlationId, partitionKey: null);

    public void Send<TCommand>(TCommand message, Guid? correlationId = null)
        where TCommand : class => Enqueue(Broker(message, MessageKind.Command), message, correlationId, partitionKey: null);

    public void Stream<TEvent>(TEvent message, string partitionKey, Guid? correlationId = null)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionKey);

        var descriptor = registry.Describe(message.GetType());
        if (!descriptor.IsStream)
        {
            throw new InvalidOperationException($"{descriptor.Name} has no topic; use {nameof(Publish)} or {nameof(Send)} for RabbitMQ messages.");
        }

        Enqueue(descriptor, message, correlationId, partitionKey);
    }

    private MessageDescriptor Broker(object message, MessageKind expectedKind)
    {
        ArgumentNullException.ThrowIfNull(message);

        var descriptor = registry.Describe(message.GetType());
        if (descriptor.IsStream)
        {
            throw new InvalidOperationException($"{descriptor.Name} is a stream event on topic '{descriptor.Topic}'; use {nameof(Stream)}.");
        }

        if (descriptor.Kind != expectedKind)
        {
            throw new InvalidOperationException(
                $"{descriptor.Name} is a {descriptor.Kind}; use {(descriptor.Kind == MessageKind.Event ? nameof(Publish) : nameof(Send))}.");
        }

        return descriptor;
    }

    private void Enqueue(MessageDescriptor descriptor, object message, Guid? correlationId, string? partitionKey)
    {
        var incoming = context.Current;
        db.Set<OutboxMessage>().Add(new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            Type = descriptor.Name,
            Kind = descriptor.Kind,
            Topic = descriptor.Topic,
            PartitionKey = partitionKey,
            Payload = JsonSerializer.Serialize(message, message.GetType(), MessageSerializer.Options),
            CorrelationId = correlationId ?? incoming?.CorrelationId,
            CausationId = incoming?.MessageId,
            TraceParent = Activity.Current?.Id,
            OccurredAt = clock.GetUtcNow(),
        });
    }
}

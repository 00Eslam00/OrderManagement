using System.Diagnostics;
using System.Text.Json;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Contracts;

namespace BuildingBlocks.Persistence.Messaging;

/// <summary>
/// Adds outgoing messages to the service's DbContext, so they commit (or roll back) with the business change.
/// Inside a message handler, replies inherit the incoming correlation id and record it as their cause.
/// </summary>
public sealed class EfMessageOutbox(
    ServiceDbContext db,
    MessageTypeRegistry registry,
    IMessageContextAccessor context,
    TimeProvider clock) : IMessageOutbox
{
    public void Publish<TEvent>(TEvent message, Guid? correlationId = null)
        where TEvent : class => Enqueue(message, MessageKind.Event, correlationId);

    public void Send<TCommand>(TCommand message, Guid? correlationId = null)
        where TCommand : class => Enqueue(message, MessageKind.Command, correlationId);

    private void Enqueue(object message, MessageKind expectedKind, Guid? correlationId)
    {
        ArgumentNullException.ThrowIfNull(message);

        var descriptor = registry.Describe(message.GetType());
        if (descriptor.Kind != expectedKind)
        {
            throw new InvalidOperationException(
                $"{descriptor.Name} is a {descriptor.Kind}; use {(descriptor.Kind == MessageKind.Event ? nameof(Publish) : nameof(Send))}.");
        }

        var incoming = context.Current;
        db.Set<OutboxMessage>().Add(new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            Type = descriptor.Name,
            Kind = descriptor.Kind,
            Payload = JsonSerializer.Serialize(message, message.GetType(), MessageSerializer.Options),
            CorrelationId = correlationId ?? incoming?.CorrelationId,
            CausationId = incoming?.MessageId,
            TraceParent = Activity.Current?.Id,
            OccurredAt = clock.GetUtcNow(),
        });
    }
}

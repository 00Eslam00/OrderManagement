namespace BuildingBlocks.Application.Messaging.Integration;

/// <summary>Who and what a message is, for correlation and idempotency.</summary>
/// <param name="MessageId">Unique per message; the inbox de-duplicates on it.</param>
/// <param name="CorrelationId">Ties every message of one business flow together (the order id in the saga).</param>
/// <param name="CausationId">The message that caused this one, if any.</param>
public sealed record MessageContext(Guid MessageId, Guid? CorrelationId, Guid? CausationId);

/// <summary>
/// Records outgoing messages in the current unit of work (transactional outbox). Nothing is sent until the
/// transaction commits; a relay then delivers them at least once.
/// </summary>
public interface IMessageOutbox
{
    /// <summary>Publishes an event to every subscriber.</summary>
    void Publish<TEvent>(TEvent message, Guid? correlationId = null)
        where TEvent : class;

    /// <summary>Sends a command to the one service that handles it.</summary>
    void Send<TCommand>(TCommand message, Guid? correlationId = null)
        where TCommand : class;

    /// <summary>
    /// Appends a stream event to its Kafka topic. Events with the same <paramref name="partitionKey"/> keep their
    /// order for every consumer.
    /// </summary>
    void Stream<TEvent>(TEvent message, string partitionKey, Guid? correlationId = null)
        where TEvent : class;
}

/// <summary>
/// Handles one integration message type. Runs inside a database transaction together with the inbox record and
/// any outbox messages it produces, so its effects and replies commit exactly once. Throw only for unexpected or
/// transient failures (the message is retried, then dead-lettered); report business failures as reply events.
/// </summary>
public interface IIntegrationMessageHandler<in TMessage>
    where TMessage : class
{
    Task Handle(TMessage message, MessageContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Appends a stream event straight to Kafka, outside any transaction. For high-volume telemetry (e.g. courier GPS)
/// where an occasional lost point is acceptable and an outbox row per point is not. Use
/// <see cref="IMessageOutbox.Stream{TEvent}"/> for events that must not be lost.
/// </summary>
public interface IStreamPublisher
{
    Task PublishAsync<TEvent>(TEvent message, string partitionKey, CancellationToken cancellationToken = default)
        where TEvent : class;
}

/// <summary>The message currently being handled in this scope, so replies inherit its correlation and causation.</summary>
public interface IMessageContextAccessor
{
    MessageContext? Current { get; set; }
}

public sealed class MessageContextAccessor : IMessageContextAccessor
{
    public MessageContext? Current { get; set; }
}

using System.Globalization;
using System.Text;
using RabbitMQ.Client;

namespace BuildingBlocks.Messaging;

/// <summary>A message waiting in a service's dead-letter queue, as an operator needs to see it.</summary>
public sealed record DeadLetteredMessage(string? Type, string? MessageId, string? CorrelationId, string? Reason, string? Exception, int RetryCount, string Body);

/// <summary>
/// Inspects and replays <c>{service}.dlq</c> (ADR-0012, ADR-0018). Replay sends each message back to the service
/// queue through the default exchange, without its retry count and failure headers, so it gets a fresh set of
/// retries. It is at-least-once (published and confirmed, then acked), which the services' inboxes make safe.
/// </summary>
public static class DeadLetterQueueReplay
{
    public const string ReplayedAt = "x-replayed-at";

    private static readonly string[] FailureHeaders = [MessageHeaders.RetryCount, MessageHeaders.DeadLetterReason, MessageHeaders.Exception];

    /// <summary>Lists up to <paramref name="max"/> dead letters without removing them.</summary>
    public static async Task<IReadOnlyList<DeadLetteredMessage>> PeekAsync(IConnection connection, string service, int max, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var listed = new List<DeadLetteredMessage>();

        // Unacked gets go back to the queue, in order, when the channel closes.
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        while (listed.Count < max
               && await channel.BasicGetAsync(RabbitMqTopology.DeadLetterQueue(service), autoAck: false, cancellationToken).ConfigureAwait(false) is { } message)
        {
            var p = message.BasicProperties;
            listed.Add(new DeadLetteredMessage(
                p.Type,
                p.MessageId,
                p.CorrelationId,
                MessageHeaders.GetString(p.Headers, MessageHeaders.DeadLetterReason),
                MessageHeaders.GetString(p.Headers, MessageHeaders.Exception),
                MessageHeaders.GetInt(p.Headers, MessageHeaders.RetryCount),
                Encoding.UTF8.GetString(message.Body.Span)));
        }

        await channel.CloseAsync(cancellationToken).ConfigureAwait(false);
        return listed;
    }

    /// <summary>
    /// Moves up to <paramref name="max"/> dead letters back to the service queue and returns how many moved. Only
    /// the messages there when it starts are taken: one that fails again comes back to the queue once, not in a loop.
    /// </summary>
    public static async Task<int> ReplayAsync(IConnection connection, string service, int max, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var deadLetterQueue = RabbitMqTopology.DeadLetterQueue(service);

        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken).ConfigureAwait(false);
        var waiting = (await channel.QueueDeclarePassiveAsync(deadLetterQueue, cancellationToken).ConfigureAwait(false)).MessageCount;
        var limit = (int)Math.Min(waiting, (uint)Math.Max(max, 0));

        var replayed = 0;
        while (replayed < limit
               && await channel.BasicGetAsync(deadLetterQueue, autoAck: false, cancellationToken).ConfigureAwait(false) is { } message)
        {
            var headers = new Dictionary<string, object?>(message.BasicProperties.Headers ?? new Dictionary<string, object?>());
            foreach (var name in FailureHeaders)
            {
                headers.Remove(name);
            }

            headers[ReplayedAt] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var properties = new BasicProperties(message.BasicProperties) { Headers = headers };

            // Confirmed by the broker (and routable: mandatory) before the dead letter is acked away.
            await channel.BasicPublishAsync(string.Empty, service, mandatory: true, properties, message.Body, cancellationToken).ConfigureAwait(false);
            await channel.BasicAckAsync(message.DeliveryTag, multiple: false, cancellationToken).ConfigureAwait(false);
            replayed++;
        }

        await channel.CloseAsync(cancellationToken).ConfigureAwait(false);
        return replayed;
    }
}

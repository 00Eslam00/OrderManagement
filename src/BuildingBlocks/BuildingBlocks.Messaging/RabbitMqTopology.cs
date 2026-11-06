using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Contracts;
using RabbitMQ.Client;

namespace BuildingBlocks.Messaging;

/// <summary>
/// The broker layout (ADR-0011).
/// <list type="bullet">
/// <item>Commands go to the direct exchange <c>oms.commands</c>; events go to the topic exchange <c>oms.events</c>.
/// The routing key is the message's wire name.</item>
/// <item>Each service owns one durable queue (named after the service), bound to the commands and events it handles.</item>
/// <item>Retry tier <c>{service}.retry.{n}</c> holds a failed message for its TTL, then dead-letters it back onto the
/// service queue. <c>{service}.dlq</c> keeps messages that failed every tier, for inspection and replay.</item>
/// </list>
/// </summary>
public static class RabbitMqTopology
{
    public const string CommandsExchange = "oms.commands";
    public const string EventsExchange = "oms.events";

    public static string ExchangeFor(MessageKind kind) => kind == MessageKind.Command ? CommandsExchange : EventsExchange;

    public static string RetryQueue(string service, int tier) => $"{service}.retry.{tier}";

    public static string DeadLetterQueue(string service) => $"{service}.dlq";

    public static async Task DeclareExchangesAsync(IChannel channel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channel);
        await channel.ExchangeDeclareAsync(CommandsExchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        await channel.ExchangeDeclareAsync(EventsExchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public static async Task DeclareServiceQueuesAsync(
        IChannel channel,
        string service,
        IReadOnlyList<TimeSpan> retryDelays,
        IEnumerable<MessageDescriptor> handledMessages,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(retryDelays);
        ArgumentNullException.ThrowIfNull(handledMessages);

        await DeclareExchangesAsync(channel, cancellationToken).ConfigureAwait(false);
        await DeclareDurableQueue(channel, service, arguments: null, cancellationToken).ConfigureAwait(false);
        await DeclareDurableQueue(channel, DeadLetterQueue(service), arguments: null, cancellationToken).ConfigureAwait(false);

        for (var tier = 1; tier <= retryDelays.Count; tier++)
        {
            await DeclareDurableQueue(channel, RetryQueue(service, tier), new Dictionary<string, object?>
            {
                ["x-message-ttl"] = (long)retryDelays[tier - 1].TotalMilliseconds,
                ["x-dead-letter-exchange"] = string.Empty,
                ["x-dead-letter-routing-key"] = service,
            }, cancellationToken).ConfigureAwait(false);
        }

        foreach (var message in handledMessages)
        {
            await channel.QueueBindAsync(service, ExchangeFor(message.Kind), message.Name, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task<QueueDeclareOk> DeclareDurableQueue(IChannel channel, string name, IDictionary<string, object?>? arguments, CancellationToken cancellationToken) =>
        channel.QueueDeclareAsync(name, durable: true, exclusive: false, autoDelete: false, arguments: arguments, cancellationToken: cancellationToken);
}

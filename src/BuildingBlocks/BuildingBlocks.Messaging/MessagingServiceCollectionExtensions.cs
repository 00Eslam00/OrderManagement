using System.Reflection;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Messaging;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

public static class MessagingServiceCollectionExtensions
{
    private static readonly TimeSpan[] DefaultRetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    /// <summary>
    /// Wires a service into RabbitMQ: transactional outbox (<see cref="IMessageOutbox"/>), outbox relay, and a consumer
    /// for every <see cref="IIntegrationMessageHandler{TMessage}"/> found in <paramref name="handlerAssemblies"/>.
    /// The service's DbContext must call <c>modelBuilder.AddMessagingTables()</c>.
    /// </summary>
    public static IServiceCollection AddRabbitMqMessaging<TContext>(
        this IServiceCollection services,
        string serviceName,
        Assembly[] contractAssemblies,
        Assembly[] handlerAssemblies)
        where TContext : ServiceDbContext
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        services.TryAddSingleton(new MessageTypeRegistry(contractAssemblies));
        var registry = (MessageTypeRegistry)services.Single(d => d.ServiceType == typeof(MessageTypeRegistry)).ImplementationInstance!;

        // Stream events (with a Kafka topic) are consumed by the Kafka transport, not bound to RabbitMQ.
        var handled = services.AddIntegrationMessageHandlers(registry, handlerAssemblies)
            .Where(d => !d.IsStream)
            .Select(d => d.Type)
            .ToList();
        services.TryAddSingleton<InboxProcessor<TContext>>();

        services.AddSingleton(new HandledMessageTypes(handled));
        services.AddOptions<RabbitMqOptions>()
            .BindConfiguration(RabbitMqOptions.Section)
            .PostConfigure(o =>
            {
                o.ServiceName = serviceName;
                if (o.RetryDelays.Length == 0)
                {
                    o.RetryDelays = DefaultRetryDelays;
                }
            });

        services.TryAddSingleton<RabbitMqConnection>();
        services.TryAddSingleton<RabbitMqReadiness>();
        services.AddHealthChecks().AddCheck<RabbitMqHealthCheck>("rabbitmq");
        services.AddHostedService<OutboxRelay<TContext>>();
        services.AddHostedService<RabbitMqConsumer<TContext>>();
        return services;
    }
}

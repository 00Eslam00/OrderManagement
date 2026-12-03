using System.Reflection;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using BuildingBlocks.Streaming;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

public static class StreamingServiceCollectionExtensions
{
    /// <summary>
    /// Wires a service into Kafka: stream events written with <see cref="IMessageOutbox.Stream{TEvent}"/> are relayed
    /// to their topics, <see cref="IStreamPublisher"/> appends telemetry directly, and every
    /// <see cref="IIntegrationMessageHandler{TMessage}"/> for a stream event is consumed as group <paramref name="serviceName"/>.
    /// Works alongside <c>AddRabbitMqMessaging</c>; both share the registry, handlers, outbox and inbox.
    /// </summary>
    public static IServiceCollection AddKafkaStreaming<TContext>(
        this IServiceCollection services,
        string serviceName,
        Assembly[] contractAssemblies,
        Assembly[] handlerAssemblies)
        where TContext : ServiceDbContext
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        services.TryAddSingleton(new MessageTypeRegistry(contractAssemblies));
        var registry = (MessageTypeRegistry)services.Single(d => d.ServiceType == typeof(MessageTypeRegistry)).ImplementationInstance!;

        var streams = services.AddIntegrationMessageHandlers(registry, handlerAssemblies).Where(d => d.IsStream).ToList();
        services.AddSingleton(new HandledStreamTypes(streams));
        services.TryAddSingleton<InboxProcessor<TContext>>();

        services.AddOptions<KafkaOptions>()
            .BindConfiguration(KafkaOptions.Section)
            .PostConfigure(o => o.ServiceName = serviceName);

        services.TryAddSingleton<KafkaConnection>();
        services.TryAddSingleton<KafkaTopicProvisioner>();
        services.TryAddSingleton<KafkaProducer>();
        services.TryAddSingleton<KafkaReadiness>();
        services.AddHealthChecks().AddCheck<KafkaHealthCheck>("kafka");
        services.TryAddSingleton<IStreamPublisher, KafkaStreamPublisher>();
        services.AddHostedService<KafkaOutboxRelay<TContext>>();
        services.AddHostedService<KafkaConsumerService<TContext>>();
        return services;
    }
}

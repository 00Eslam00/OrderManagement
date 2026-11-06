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

        var registry = new MessageTypeRegistry(contractAssemblies);
        services.TryAddSingleton(registry);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IMessageContextAccessor, MessageContextAccessor>();
        services.TryAddScoped<IMessageOutbox, EfMessageOutbox>();

        var handled = new List<Type>();
        var registrations =
            from type in handlerAssemblies.SelectMany(a => a.DefinedTypes)
            where type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }
            from contract in type.ImplementedInterfaces
            where contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IIntegrationMessageHandler<>)
            select (contract, type);

        foreach (var (contract, implementation) in registrations)
        {
            var messageType = contract.GetGenericArguments()[0];
            registry.Describe(messageType); // fail fast at startup if the type isn't a [Message]
            services.AddScoped(contract, implementation);
            handled.Add(messageType);
        }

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
        services.AddHostedService<OutboxRelay<TContext>>();
        services.AddHostedService<RabbitMqConsumer<TContext>>();
        return services;
    }
}

using System.Collections.Concurrent;
using System.Reflection;
using BuildingBlocks.Application.Messaging.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Persistence.Messaging;

/// <summary>
/// Transport-independent "exactly-once effects" for incoming messages (RabbitMQ and Kafka alike): in one database
/// transaction it checks the inbox, runs the handler, and commits the handler's changes, its outbox messages and
/// the inbox record together. A duplicate is skipped; a failure rolls everything back for the transport to retry.
/// </summary>
public sealed partial class InboxProcessor<TContext>(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<InboxProcessor<TContext>> logger)
    where TContext : ServiceDbContext
{
    /// <returns><see langword="false"/> if the message had already been handled (a duplicate), else <see langword="true"/>.</returns>
    public async Task<bool> ProcessAsync(Type messageType, string typeName, object message, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<IMessageContextAccessor>().Current = context;
        var db = services.GetRequiredService<TContext>();

        // The retrying execution strategy re-runs the whole transaction on transient SQL errors.
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

                if (await db.Set<InboxMessage>().AsNoTracking().AnyAsync(m => m.MessageId == context.MessageId, ct).ConfigureAwait(false))
                {
                    LogDuplicate(logger, typeName, context.MessageId);
                    return false;
                }

                await HandlerInvoker.InvokeAsync(services, messageType, message, context, ct).ConfigureAwait(false);

                db.Set<InboxMessage>().Add(new InboxMessage { MessageId = context.MessageId, Type = typeName, ProcessedAt = clock.GetUtcNow() });
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipping duplicate {Type} {MessageId}")]
    private static partial void LogDuplicate(ILogger logger, string type, Guid messageId);
}

public static class MessageHandlerRegistration
{
    /// <summary>
    /// Registers every <see cref="IIntegrationMessageHandler{TMessage}"/> in <paramref name="assemblies"/> (once, even if
    /// several transports scan the same assemblies) and returns the message types handled. Fails fast at startup if a
    /// handled type isn't a registered [Message].
    /// </summary>
    public static IReadOnlyList<MessageDescriptor> AddIntegrationMessageHandlers(
        this IServiceCollection services,
        MessageTypeRegistry registry,
        IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var registrations =
            from type in assemblies.Distinct().SelectMany(a => a.DefinedTypes)
            where type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }
            from contract in type.ImplementedInterfaces
            where contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IIntegrationMessageHandler<>)
            select (contract, type);

        var handled = new List<MessageDescriptor>();
        foreach (var (contract, implementation) in registrations)
        {
            handled.Add(registry.Describe(contract.GetGenericArguments()[0]));
            services.TryAdd(ServiceDescriptor.Scoped(contract, implementation));
        }

        services.TryAddScoped<IMessageContextAccessor, MessageContextAccessor>();
        services.TryAddScoped<IMessageOutbox, EfMessageOutbox>();
        services.TryAddSingleton(TimeProvider.System);
        return handled;
    }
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

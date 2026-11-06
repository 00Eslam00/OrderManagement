using System.Reflection;
using BuildingBlocks.Application.Behaviors;
using BuildingBlocks.Application.Events;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

public static class CqrsServiceCollectionExtensions
{
    /// <summary>
    /// Registers, from <paramref name="assemblies"/>: MediatR handlers, validators and domain event handlers,
    /// plus the pipeline, outermost first: Logging, Validation, ConcurrencyRetry (opt-in commands),
    /// UnitOfWork (commands only), Handler.
    /// </summary>
    public static IServiceCollection AddCqrs(this IServiceCollection services, params Assembly[] assemblies)
    {
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblies(assemblies);
            cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
            cfg.AddOpenBehavior(typeof(ConcurrencyRetryBehavior<,>));
            cfg.AddOpenBehavior(typeof(UnitOfWorkBehavior<,>));
        });

        services.TryAddSingleton(new ConcurrencyRetryOptions());

        services.AddValidatorsFromAssemblies(assemblies, includeInternalTypes: true);
        services.TryAddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        services.AddDomainEventHandlers(assemblies);
        return services;
    }

    /// <summary>
    /// Registers <see cref="IDomainEventHandler{TEvent}"/> implementations, e.g. read-model projections that live in
    /// Infrastructure. Safe to call more than once.
    /// </summary>
    public static IServiceCollection AddDomainEventHandlers(this IServiceCollection services, params Assembly[] assemblies)
    {
        var registrations =
            from type in assemblies.SelectMany(a => a.DefinedTypes)
            where type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }
            from contract in type.ImplementedInterfaces
            where contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IDomainEventHandler<>)
            select (contract, type);

        foreach (var (contract, implementation) in registrations)
        {
            services.TryAddEnumerable(ServiceDescriptor.Scoped(contract, implementation));
        }

        return services;
    }
}

using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Abstractions;
using Ordering.Application.Fulfillment;
using Ordering.Infrastructure.Persistence;
using Ordering.Infrastructure.Workers;

namespace Ordering.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Ordering";
    public const string ServiceName = "ordering";

    public static IServiceCollection AddOrderingInfrastructure(this IServiceCollection services)
    {
        services.AddServiceDbContext<OrderingDbContext>(ConnectionStringName, OrderingDbContext.Schema);
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IIdempotencyStore, IdempotencyStore>();
        services.AddScoped<IOrderQueries, OrderQueries>();
        services.AddScoped<IFulfillmentSagaRepository, FulfillmentSagaRepository>();
        services.AddDomainEventHandlers(typeof(DependencyInjection).Assembly);

        services.AddRabbitMqMessaging<OrderingDbContext>(
            ServiceName,
            contractAssemblies: [typeof(Contracts.Inventory.ReserveStock).Assembly],
            handlerAssemblies: [typeof(Application.DependencyInjection).Assembly]);

        // Kafka: appends order-events (via the outbox) and consumes shipment-events to mark orders Delivered.
        services.AddKafkaStreaming<OrderingDbContext>(
            ServiceName,
            contractAssemblies: [typeof(Contracts.Inventory.ReserveStock).Assembly],
            handlerAssemblies: [typeof(Application.DependencyInjection).Assembly]);

        services.AddOptions<FulfillmentOptions>().BindConfiguration(FulfillmentOptions.Section);
        services.AddOptions<FulfillmentTimeoutWorkerOptions>().BindConfiguration(FulfillmentTimeoutWorkerOptions.Section);
        services.AddHostedService<FulfillmentTimeoutWorker>();
        return services;
    }

    public static Task MigrateOrderingDatabaseAsync(this IServiceProvider services) =>
        services.MigrateDatabaseAsync<OrderingDbContext>();
}

/// <summary>Lets `dotnet ef` build the model without starting the API or reaching a database.</summary>
internal sealed class DesignTimeOrderingDbContextFactory : IDesignTimeDbContextFactory<OrderingDbContext>
{
    public OrderingDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer("Server=design-time;Database=Ordering", sql => sql.ConfigureServiceDefaults(OrderingDbContext.Schema))
            .Options,
        NullDomainEventDispatcher.Instance);
}

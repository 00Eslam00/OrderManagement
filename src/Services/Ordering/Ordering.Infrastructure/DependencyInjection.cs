using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Abstractions;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Ordering";

    public static IServiceCollection AddOrderingInfrastructure(this IServiceCollection services)
    {
        services.AddServiceDbContext<OrderingDbContext>(ConnectionStringName, OrderingDbContext.Schema);
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IIdempotencyStore, IdempotencyStore>();
        services.AddScoped<IOrderQueries, OrderQueries>();
        services.AddDomainEventHandlers(typeof(DependencyInjection).Assembly);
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

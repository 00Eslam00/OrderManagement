using BuildingBlocks.Persistence;
using Inventory.Application.Abstractions;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Inventory";
    public const string ServiceName = "inventory";

    public static IServiceCollection AddInventoryInfrastructure(this IServiceCollection services)
    {
        services.AddServiceDbContext<InventoryDbContext>(ConnectionStringName, InventoryDbContext.Schema);
        services.AddScoped<IStockItemRepository, StockItemRepository>();
        services.AddScoped<IStockQueries, StockQueries>();

        services.AddRabbitMqMessaging<InventoryDbContext>(
            ServiceName,
            contractAssemblies: [typeof(Contracts.Inventory.ReserveStock).Assembly],
            handlerAssemblies: [typeof(Application.DependencyInjection).Assembly]);

        services.AddOptions<InventoryOptions>().BindConfiguration(InventoryOptions.Section);
        services.AddOptions<ReservationExpiryWorkerOptions>().BindConfiguration(ReservationExpiryWorkerOptions.Section);
        services.AddHostedService<ReservationExpiryWorker>();
        return services;
    }

    public static Task MigrateInventoryDatabaseAsync(this IServiceProvider services) =>
        services.MigrateDatabaseAsync<InventoryDbContext>();
}

/// <summary>Lets `dotnet ef` build the model without starting the API or reaching a database.</summary>
internal sealed class DesignTimeInventoryDbContextFactory : IDesignTimeDbContextFactory<InventoryDbContext>
{
    public InventoryDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<InventoryDbContext>()
            .UseSqlServer("Server=design-time;Database=Inventory", sql => sql.ConfigureServiceDefaults(InventoryDbContext.Schema))
            .Options,
        NullDomainEventDispatcher.Instance);
}

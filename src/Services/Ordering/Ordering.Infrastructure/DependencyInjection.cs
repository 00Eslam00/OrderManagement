using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Events;
using BuildingBlocks.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Abstractions;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Ordering";

    public static IServiceCollection AddOrderingInfrastructure(this IServiceCollection services)
    {
        // Connection string is read when the context is created, so test hosts can override configuration.
        services.AddDbContext<OrderingDbContext>((sp, options) =>
        {
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException($"Connection string '{ConnectionStringName}' is not configured.");

            options.UseSqlServer(connectionString, sql =>
            {
                sql.MigrationsHistoryTable("__EFMigrationsHistory", OrderingDbContext.Schema);
                sql.EnableRetryOnFailure();
            });
        });

        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<OrderingDbContext>());
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IIdempotencyStore, IdempotencyStore>();
        services.AddScoped<IOrderQueries, OrderQueries>();
        services.AddDomainEventHandlers(typeof(DependencyInjection).Assembly);

        services.AddHealthChecks().AddDbContextCheck<OrderingDbContext>("ordering-db");
        return services;
    }

    public static async Task MigrateOrderingDatabaseAsync(this IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        await db.Database.MigrateAsync().ConfigureAwait(false);
    }
}

/// <summary>Lets `dotnet ef` build the model without starting the API or reaching a database.</summary>
internal sealed class DesignTimeOrderingDbContextFactory : IDesignTimeDbContextFactory<OrderingDbContext>
{
    public OrderingDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer("Server=design-time;Database=Ordering", sql =>
                sql.MigrationsHistoryTable("__EFMigrationsHistory", OrderingDbContext.Schema))
            .Options;

        return new OrderingDbContext(options, new NoDomainEvents());
    }

    private sealed class NoDomainEvents : IDomainEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

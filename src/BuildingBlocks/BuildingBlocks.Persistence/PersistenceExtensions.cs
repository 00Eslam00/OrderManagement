using BuildingBlocks.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Persistence;

public static class PersistenceExtensions
{
    /// <summary>
    /// Registers a service's SQL Server DbContext as its <see cref="IUnitOfWork"/>, with migrations history in the
    /// service's schema, transient-fault retries and a health check. The connection string is read when the
    /// context is created, so test hosts can override configuration.
    /// </summary>
    public static IServiceCollection AddServiceDbContext<TContext>(this IServiceCollection services, string connectionStringName, string schema)
        where TContext : ServiceDbContext
    {
        services.AddDbContext<TContext>((sp, options) =>
        {
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(connectionStringName)
                ?? throw new InvalidOperationException($"Connection string '{connectionStringName}' is not configured.");

            options.UseSqlServer(connectionString, sql => sql.ConfigureServiceDefaults(schema));
        });

        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<TContext>());
        services.AddScoped<ServiceDbContext>(sp => sp.GetRequiredService<TContext>());
        services.AddHealthChecks().AddDbContextCheck<TContext>($"{schema}-db");
        return services;
    }

    public static SqlServerDbContextOptionsBuilder ConfigureServiceDefaults(this SqlServerDbContextOptionsBuilder sql, string schema)
    {
        ArgumentNullException.ThrowIfNull(sql);
        sql.MigrationsHistoryTable("__EFMigrationsHistory", schema);
        sql.EnableRetryOnFailure();
        return sql;
    }

    public static async Task MigrateDatabaseAsync<TContext>(this IServiceProvider services)
        where TContext : DbContext
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TContext>().Database.MigrateAsync().ConfigureAwait(false);
    }
}

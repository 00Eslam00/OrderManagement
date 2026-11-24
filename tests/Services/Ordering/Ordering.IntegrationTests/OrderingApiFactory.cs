using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Persistence;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(Ordering.IntegrationTests.OrderingApiFactory))]

namespace Ordering.IntegrationTests;

/// <summary>
/// Hosts the real Ordering API against a throwaway SQL Server container, shared by every test in the assembly.
/// Tests isolate themselves by using fresh customer and order ids, so no database reset is needed.
/// </summary>
public sealed class OrderingApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder()
        .WithImage("mcr.microsoft.com/mssql/server:2022-latest")
        .Build();

    private string ConnectionString => new SqlConnectionStringBuilder(_sqlServer.GetConnectionString())
    {
        InitialCatalog = "Ordering",
    }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        await _sqlServer.StartAsync();

        // Building the server runs startup, which applies migrations.
        _ = Server;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _sqlServer.DisposeAsync();
    }

    /// <summary>A DbContext in its own scope, for arranging and asserting on persisted state.</summary>
    public AsyncServiceScope CreateScope(out OrderingDbContext db)
    {
        var scope = Services.CreateAsyncScope();
        db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        return scope;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Ordering", ConnectionString);
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");

        // HTTP and persistence only: no broker here (cross-service flows are covered by EndToEnd.Tests).
        builder.UseSetting("RabbitMq:Enabled", "false");
        builder.UseSetting("Kafka:Enabled", "false");
        builder.UseSetting("Ordering:FulfillmentTimeouts:Enabled", "false");

        // Trust tokens minted by TestTokens, exactly as the services trust the Identity service.
        foreach (var (key, value) in TestSupport.TestTokens.Instance.ServiceSettings)
        {
            builder.UseSetting(key, value);
        }
    }
}

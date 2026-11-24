using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(Identity.IntegrationTests.IdentityApiFactory))]

namespace Identity.IntegrationTests;

public sealed class IdentityApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminEmail = "admin@oms.test";
    public const string AdminPassword = "Admin_Passw0rd!";

    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder().WithImage("mcr.microsoft.com/mssql/server:2022-latest").Build();
    private readonly RSA _signingKey = RSA.Create(2048);

    public async ValueTask InitializeAsync()
    {
        await _sqlServer.StartAsync();
        _ = Server;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _sqlServer.DisposeAsync();
        _signingKey.Dispose();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Identity", new SqlConnectionStringBuilder(_sqlServer.GetConnectionString()) { InitialCatalog = "Identity" }.ConnectionString);
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");
        builder.UseSetting("Identity:SigningKey:PrivateKeyPem", _signingKey.ExportPkcs8PrivateKeyPem());
        builder.UseSetting("Identity:SeedAdmin:Email", AdminEmail);
        builder.UseSetting("Identity:SeedAdmin:Password", AdminPassword);
    }
}

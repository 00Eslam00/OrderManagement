using BuildingBlocks.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TestSupport;

namespace BuildingBlocks.Web.Tests;

/// <summary>
/// In Kubernetes each pod's init container runs the same image with <c>Database:MigrateAndExit=true</c>: it applies
/// migrations (and seed data) and exits, so the API container only starts against an up-to-date schema (ADR-0017).
/// </summary>
public sealed class ServiceRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WebApplication App(params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(TestTokens.Instance.ServiceSettings);
        builder.Configuration.AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value)));
        builder.AddServiceDefaults();
        var app = builder.Build();
        app.UseServiceDefaults("Test API");
        return app;
    }

    [Fact]
    public async Task Migrate_and_exit_runs_the_migrations_and_returns_without_serving()
    {
        await using var app = App(("Database:MigrateAndExit", "true"));
        var migrated = 0;

        await app.RunServiceAsync(_ => { migrated++; return Task.CompletedTask; }).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        migrated.ShouldBe(1);
        app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested.ShouldBeFalse("the server never started");
    }

    [Fact]
    public async Task A_failed_migration_fails_the_run_so_the_init_container_is_retried()
    {
        await using var app = App(("Database:MigrateAndExit", "true"));

        await Should.ThrowAsync<InvalidOperationException>(
            () => app.RunServiceAsync(_ => throw new InvalidOperationException("Cannot open database")));
    }

    [Fact]
    public async Task Migrate_and_exit_without_a_database_is_a_configuration_error()
    {
        await using var app = App(("Database:MigrateAndExit", "true"));

        var error = await Should.ThrowAsync<InvalidOperationException>(() => app.RunServiceAsync());

        error.Message.ShouldContain("no database");
    }

    [Fact]
    public async Task Apply_on_startup_migrates_and_then_serves()
    {
        await using var app = App(("Database:ApplyMigrationsOnStartup", "true"));
        var migrated = 0;
        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        lifetime.ApplicationStarted.Register(lifetime.StopApplication);

        await app.RunServiceAsync(_ => { migrated++; return Task.CompletedTask; }).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        migrated.ShouldBe(1);
        lifetime.ApplicationStarted.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task By_default_it_serves_without_touching_the_schema()
    {
        await using var app = App();
        var migrated = 0;
        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        lifetime.ApplicationStarted.Register(lifetime.StopApplication);

        await app.RunServiceAsync(_ => { migrated++; return Task.CompletedTask; }).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        migrated.ShouldBe(0);
        lifetime.ApplicationStarted.IsCancellationRequested.ShouldBeTrue();
    }
}
